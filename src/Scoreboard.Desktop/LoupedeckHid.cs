using System.IO;
using System.IO.Ports;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Scoreboard.Desktop;

/// <summary>
/// Direct USB control of Loupedeck-type control surfaces with no vendor software: Loupedeck Live,
/// Loupedeck Live S, Loupedeck CT, Razer Stream Controller and Razer Stream Controller X.
/// <para>
/// Despite the historical "HID" name in this class, current firmware (0.2.x) presents these panels
/// as a USB CDC serial port (not a HID collection). The host opens the COM port at 256000 baud,
/// sends a short HTTP WebSocket upgrade request and then exchanges WebSocket-style binary frames:
/// host frames are masked with a zero mask, device frames are unmasked and begin with 0x82 and a
/// length byte. Inside each frame the message is [length][command][transaction][data...].
/// Press and release events arrive as command 0x00 with data [button id, state] (state 0 = press).
/// Button LEDs are set with command 0x02 and data [led id, red, green, blue].
/// </para>
/// <para>
/// Protocol details come from public community reverse engineering (foxxyz/loupedeck constants and
/// serial connection, and the Razer Stream Controller protocol notes from ShoelessTim/RazerStream).
/// Touch-screen tiles, the small text screens, knob rotation and firmware 0.1.x network WebSockets
/// are not handled here. Nothing in this class has been tested on real hardware; every method is
/// defensive and a missing, unplugged or foreign device simply does nothing.
/// </para>
/// </summary>
public sealed class LoupedeckHid : IDisposable
{
    enum PanelKind { Live, LiveS, Ct, Rsc, RscX }

    /// <summary>
    /// One supported model. <c>LedCount</c> is the number of RGB buttons (the eight buttons below the
    /// display on Live/CT/RSC, four on Live S, none on RSC X). <c>ButtonCount</c> is the number of
    /// 0-based button indices reported by <see cref="ButtonChanged"/>: the LED buttons first, then the
    /// named CT keys (if any), then the pressable dials.
    /// </summary>
    sealed record ModelInfo(string Name, ushort VendorId, ushort ProductId, PanelKind Kind, int LedCount, int ButtonCount);

    static readonly ModelInfo[] Models =
    [
        new("Loupedeck Live", 0x2EC2, 0x0004, PanelKind.Live, 8, 14),
        new("Loupedeck Live S", 0x2EC2, 0x0006, PanelKind.LiveS, 4, 10),
        new("Loupedeck CT", 0x2EC2, 0x0003, PanelKind.Ct, 8, 26),
        new("Loupedeck CT", 0x2EC2, 0x0007, PanelKind.Ct, 8, 26),
        new("Razer Stream Controller", 0x1532, 0x0D06, PanelKind.Rsc, 8, 14),
        new("Razer Stream Controller X", 0x1532, 0x0D09, PanelKind.RscX, 0, 15)
    ];

    const byte CommandButton = 0x00;
    const byte CommandSetColor = 0x02;
    const int BaudRate = 256000;

    readonly ModelInfo _model;
    readonly string _portName;
    readonly SerialPort _port;
    readonly object _writeLock = new();
    readonly object _colorLock = new();
    readonly Dictionary<int, int> _colors = new();
    readonly Thread _readThread;
    byte _transaction;
    volatile bool _open;
    volatile bool _disposed;

    LoupedeckHid(ModelInfo model, string portName, SerialPort port)
    {
        _model = model;
        _portName = portName;
        _port = port;
        _open = true;
        _readThread = new Thread(ReadLoop) { IsBackground = true, Name = $"Loupedeck {model.Name} input" };
        _readThread.Start();
    }

    /// <summary>The model name, for example "Loupedeck Live".</summary>
    public string Model => _model.Name;

    /// <summary>The COM port the panel is connected on.</summary>
    public string PortName => _portName;

    /// <summary>Number of 0-based button indices this panel reports: physical buttons, then named keys, then dials.</summary>
    public int ButtonCount => _model.ButtonCount;

    /// <summary>Number of RGB buttons this panel can colour (0 on the Razer Stream Controller X).</summary>
    public int LedCount => _model.LedCount;

    /// <summary>True while the panel port is open and its input reader is running.</summary>
    public bool IsOpen => _open && !_disposed;

    /// <summary>Raised on the input reader thread: 0-based button index and whether it is now pressed.</summary>
    public event Action<int, bool>? ButtonChanged;

    /// <summary>
    /// Finds every connected supported Loupedeck or Razer Stream Controller COM port, opens it and
    /// completes the WebSocket upgrade handshake. Never throws; panels that fail to open are skipped.
    /// The caller owns the returned devices and must dispose them.
    /// </summary>
    public static IReadOnlyList<LoupedeckHid> Discover()
    {
        var found = new List<LoupedeckHid>();
        var candidates = new List<(string Port, ModelInfo Model)>();
        try
        {
            foreach (var info in EnumeratePorts())
            {
                if (info.Model is null || string.IsNullOrWhiteSpace(info.Port)) continue;
                if (candidates.Any(c => string.Equals(c.Port, info.Port, StringComparison.OrdinalIgnoreCase))) continue;
                candidates.Add((info.Port, info.Model));
            }
        }
        catch { }
        foreach (var (port, model) in candidates)
        {
            SerialPort? serial = null;
            try
            {
                serial = new SerialPort(port, BaudRate, Parity.None, 8, StopBits.One)
                {
                    Handshake = System.IO.Ports.Handshake.None,
                    DtrEnable = true,
                    RtsEnable = true,
                    ReadTimeout = 250,
                    WriteTimeout = 500
                };
                serial.Open();
                serial.DiscardInBuffer();
                serial.DiscardOutBuffer();
                if (!Handshake(serial))
                {
                    try { serial.Close(); } catch { }
                    try { serial.Dispose(); } catch { }
                    continue;
                }
                found.Add(new LoupedeckHid(model, port, serial));
                serial = null;
            }
            catch
            {
                if (serial is not null)
                {
                    try { serial.Close(); } catch { }
                    try { serial.Dispose(); } catch { }
                }
            }
        }
        return found;
    }

    /// <summary>
    /// Sets one RGB button's LED. <paramref name="hex"/> is "#RRGGBB" or "#AARRGGBB" (alpha is
    /// ignored); null or empty turns the LED off. Safe from any thread; never throws.
    /// </summary>
    public void SetButtonColor(int index, string? hex)
    {
        try
        {
            if (_disposed || !_open || index < 0 || index >= _model.LedCount) return;
            if (!TryParseColor(hex, out var red, out var green, out var blue))
            {
                red = green = blue = 0;
            }
            var packed = (red << 16) | (green << 8) | blue;
            lock (_colorLock)
            {
                if (_colors.TryGetValue(index, out var last) && last == packed) return;
                _colors[index] = packed;
            }
            // The eight LED buttons use ids 0x07..0x0E; index 0 is 0x07. Data: [led id, r, g, b].
            Send(CommandSetColor, [(byte)(0x07 + index), (byte)red, (byte)green, (byte)blue]);
        }
        catch { }
    }

    /// <summary>Turns every button LED off. Never throws.</summary>
    public void SetAllOff()
    {
        try
        {
            for (var index = 0; index < _model.LedCount; index++) SetButtonColor(index, null);
        }
        catch { }
    }

    /// <summary>Closes the port and stops the input reader. Safe to call more than once.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _open = false;
        try
        {
            // WebSocket close frame masked with a zero mask key (raw, not wrapped by Send).
            var close = new byte[] { 0x88, 0x80, 0x00, 0x00, 0x00, 0x00 };
            lock (_writeLock)
            {
                if (_port.IsOpen) _port.Write(close, 0, close.Length);
            }
        }
        catch { }
        try { if (_port.IsOpen) _port.Close(); } catch { }
        try { _port.Dispose(); } catch { }
        try { if (_readThread.IsAlive && Thread.CurrentThread != _readThread) _readThread.Join(700); } catch { }
    }

    // ---------------------------------------------------------------------------------------------
    // Protocol
    // ---------------------------------------------------------------------------------------------

    /// <summary>Sends the WebSocket upgrade request and waits for the HTTP 101 style reply.</summary>
    static bool Handshake(SerialPort port)
    {
        try
        {
            // The device expects bare LF line endings and the blank line at the end.
            var request = Encoding.ASCII.GetBytes(
                "GET /index.html\nHTTP/1.1\nConnection: Upgrade\nUpgrade: websocket\nSec-WebSocket-Key: 123abc\n\n");
            port.Write(request, 0, request.Length);
            var reply = new StringBuilder();
            var deadline = DateTime.UtcNow.AddMilliseconds(2000);
            var one = new byte[1];
            while (DateTime.UtcNow < deadline && reply.Length < 1024)
            {
                try
                {
                    var read = port.Read(one, 0, 1);
                    if (read <= 0) continue;
                    reply.Append((char)one[0]);
                }
                catch (TimeoutException) { continue; }
                var text = reply.ToString();
                if (text.Length >= 8 && !text.StartsWith("HTTP/1.1", StringComparison.Ordinal)) return false;
                if (text.StartsWith("HTTP/1.1", StringComparison.Ordinal)
                    && (text.EndsWith("\r\n\r\n", StringComparison.Ordinal) || text.EndsWith("\n\n", StringComparison.Ordinal)))
                    return true;
            }
            return reply.ToString().StartsWith("HTTP/1.1", StringComparison.Ordinal);
        }
        catch { return false; }
    }

    /// <summary>Sends one protocol message inside a masked WebSocket binary frame.</summary>
    void Send(byte command, byte[] data)
    {
        lock (_writeLock)
        {
            if (_disposed || !_open || !_port.IsOpen) return;
            var payload = new byte[3 + data.Length];
            payload[0] = (byte)Math.Min(3 + data.Length, 255);
            payload[1] = command;
            _transaction = (byte)((_transaction + 1) % 256);
            if (_transaction == 0) _transaction = 1;
            payload[2] = _transaction;
            if (data.Length > 0) Array.Copy(data, 0, payload, 3, data.Length);
            byte[] frame;
            if (payload.Length <= 255)
            {
                // [0x82][0x80 | length][four zero mask bytes][payload]
                frame = new byte[6 + payload.Length];
                frame[0] = 0x82;
                frame[1] = (byte)(0x80 + payload.Length);
                Array.Copy(payload, 0, frame, 6, payload.Length);
            }
            else
            {
                // 64-bit extended length: four zero bytes then a 32-bit big-endian length, then mask.
                frame = new byte[14 + payload.Length];
                frame[0] = 0x82;
                frame[1] = 0xFF;
                var length = (uint)payload.Length;
                frame[6] = (byte)(length >> 24);
                frame[7] = (byte)(length >> 16);
                frame[8] = (byte)(length >> 8);
                frame[9] = (byte)length;
                Array.Copy(payload, 0, frame, 14, payload.Length);
            }
            try { _port.Write(frame, 0, frame.Length); }
            catch { _open = false; }
        }
    }

    void ReadLoop()
    {
        var buffer = new byte[512];
        var pending = new List<byte>(1024);
        while (!_disposed && _open)
        {
            int count;
            try { count = _port.Read(buffer, 0, buffer.Length); }
            catch (TimeoutException) { continue; }
            catch { break; }
            if (count <= 0) continue;
            for (var index = 0; index < count; index++) pending.Add(buffer[index]);
            try { ParseFrames(pending); }
            catch { pending.Clear(); }
            if (pending.Count > 65536) pending.Clear();
        }
        _open = false;
    }

    /// <summary>
    /// Splits incoming bytes into unmasked binary frames: magic byte 0x82, a length byte, then that
    /// many payload bytes. Any bytes before the magic byte are dropped.
    /// </summary>
    void ParseFrames(List<byte> pending)
    {
        while (pending.Count > 0)
        {
            if (pending[0] != 0x82)
            {
                pending.RemoveAt(0);
                continue;
            }
            if (pending.Count < 2) return;
            var length = pending[1];
            // Device frames are short in practice; a high bit or an implausible length means this
            // was not a frame start, so skip the byte and look for the next magic byte.
            if (length == 0 || length > 250)
            {
                pending.RemoveAt(0);
                continue;
            }
            if (pending.Count < 2 + length) return;
            var payload = new byte[length];
            for (var index = 0; index < length; index++) payload[index] = pending[2 + index];
            pending.RemoveRange(0, 2 + length);
            HandleMessage(payload);
        }
    }

    void HandleMessage(byte[] payload)
    {
        if (payload.Length < 3) return;
        var messageLength = Math.Min(payload[0] == 0 ? payload.Length : payload[0], payload.Length);
        var command = payload[1];
        if (command != CommandButton || messageLength < 5) return;
        // Button/knob press data: [button id, state]. State 0 is press, nonzero is release.
        var id = payload[3];
        var pressed = payload[4] == 0x00;
        var index = MapButtonIndex(id);
        if (index < 0) return;
        try { ButtonChanged?.Invoke(index, pressed); } catch { }
    }

    /// <summary>
    /// Maps a protocol button id to the 0-based index the event reports. Physical LED buttons
    /// (0x07..0x0E) come first, then the named CT keys (0x0F..0x1A) and RSC X keys (0x1B..0x29),
    /// then the pressable dials (0x00..0x06). Returns -1 for ids this model does not have.
    /// </summary>
    int MapButtonIndex(byte id)
    {
        switch (_model.Kind)
        {
            case PanelKind.Live:
            case PanelKind.Rsc:
                if (id is >= 0x07 and <= 0x0E) return id - 0x07;
                if (id is >= 0x01 and <= 0x06) return 8 + (id - 0x01);
                return -1;
            case PanelKind.LiveS:
                if (id is >= 0x07 and <= 0x0E) return id - 0x07;
                // Only two dials: knobTL (id 1) and knobCL (id 2) on the left side.
                if (id is 0x01 or 0x02) return 8 + (id - 0x01);
                return -1;
            case PanelKind.Ct:
                if (id is >= 0x07 and <= 0x0E) return id - 0x07;
                if (id is >= 0x0F and <= 0x1A) return 8 + (id - 0x0F);
                if (id == 0x00) return 20; // center knob press
                if (id is >= 0x01 and <= 0x06) return 20 + id;
                return -1;
            case PanelKind.RscX:
                if (id is >= 0x1B and <= 0x29) return id - 0x1B;
                return -1;
            default:
                return -1;
        }
    }

    static bool TryParseColor(string? value, out int red, out int green, out int blue)
    {
        red = green = blue = 0;
        var text = (value ?? "").Trim();
        if (text.Length == 0) return false;
        var hex = text.TrimStart('#');
        if (hex.Length == 8) hex = hex[2..]; // #AARRGGBB -> RRGGBB
        if (hex.Length == 6 && int.TryParse(hex, System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out var packed))
        {
            red = (packed >> 16) & 0xFF;
            green = (packed >> 8) & 0xFF;
            blue = packed & 0xFF;
            return true;
        }
        switch (text.ToLowerInvariant())
        {
            case "red": red = 255; return true;
            case "green": green = 255; return true;
            case "blue": blue = 255; return true;
            case "white": red = green = blue = 255; return true;
            case "yellow": red = green = 255; return true;
            case "amber":
            case "orange": red = 255; green = 160; return true;
            case "cyan": green = blue = 255; return true;
            case "magenta":
            case "purple": red = blue = 255; return true;
            default: return false;
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Windows COM port discovery (SetupAPI Ports class)
    // ---------------------------------------------------------------------------------------------

    sealed record PortCandidate(string Port, ModelInfo? Model);

    static List<PortCandidate> EnumeratePorts()
    {
        var result = new List<PortCandidate>();
        IntPtr deviceInfoSet = IntPtr.Zero;
        try
        {
            var portsGuid = PortsClassGuid;
            deviceInfoSet = SetupDiGetClassDevsW(ref portsGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT);
            if (deviceInfoSet == IntPtr.Zero || deviceInfoSet == new IntPtr(-1)) return result;
            var data = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
            for (uint index = 0; SetupDiEnumDeviceInfo(deviceInfoSet, index, ref data); index++)
            {
                var hardwareIds = ReadProperty(deviceInfoSet, ref data, SPDRP_HARDWAREID);
                var friendly = ReadProperty(deviceInfoSet, ref data, SPDRP_FRIENDLYNAME).FirstOrDefault() ?? "";
                var port = ParseComPort(friendly) ?? ParseComPort(string.Join(" ", hardwareIds));
                var model = MatchModel(hardwareIds, friendly);
                if (model is null) continue;
                if (string.IsNullOrWhiteSpace(port)) continue;
                result.Add(new PortCandidate(port, model));
            }
        }
        catch { }
        finally
        {
            if (deviceInfoSet != IntPtr.Zero && deviceInfoSet != new IntPtr(-1)) SetupDiDestroyDeviceInfoList(deviceInfoSet);
        }
        return result;
    }

    static string? ParseComPort(string text)
    {
        var match = Regex.Match(text ?? "", @"\b(COM\d+)\b", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value.ToUpperInvariant() : null;
    }

    static ModelInfo? MatchModel(IReadOnlyList<string> hardwareIds, string friendlyName)
    {
        foreach (var id in hardwareIds)
        {
            var match = Regex.Match(id ?? "", @"VID_([0-9A-Fa-f]{4}).*?PID_([0-9A-Fa-f]{4})");
            if (!match.Success) continue;
            if (!ushort.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.HexNumber, null, out var vendor)) continue;
            if (!ushort.TryParse(match.Groups[2].Value, System.Globalization.NumberStyles.HexNumber, null, out var product)) continue;
            var byIds = Models.FirstOrDefault(model => model.VendorId == vendor && model.ProductId == product);
            if (byIds is not null) return byIds;
        }
        // Fallback for drivers that hide the hardware id: match the product name Windows shows.
        var name = friendlyName ?? "";
        if (name.Contains("Razer Stream Controller X", StringComparison.OrdinalIgnoreCase)) return Models.First(m => m.Kind == PanelKind.RscX);
        if (name.Contains("Razer Stream Controller", StringComparison.OrdinalIgnoreCase)) return Models.First(m => m.Kind == PanelKind.Rsc);
        if (name.Contains("Loupedeck Live S", StringComparison.OrdinalIgnoreCase)) return Models.First(m => m.Kind == PanelKind.LiveS);
        if (name.Contains("Loupedeck CT", StringComparison.OrdinalIgnoreCase)) return Models.First(m => m.Kind == PanelKind.Ct);
        if (name.Contains("Loupedeck Live", StringComparison.OrdinalIgnoreCase)) return Models.First(m => m.Kind == PanelKind.Live);
        return null;
    }

    static List<string> ReadProperty(IntPtr deviceInfoSet, ref SP_DEVINFO_DATA data, uint property)
    {
        var result = new List<string>();
        try
        {
            var buffer = new byte[2048];
            if (!SetupDiGetDeviceRegistryPropertyW(deviceInfoSet, ref data, property, out var type,
                    buffer, (uint)buffer.Length, out var required)) return result;
            if (required == 0) return result;
            var length = (int)Math.Min(required, (uint)buffer.Length);
            var text = Encoding.Unicode.GetString(buffer, 0, length);
            foreach (var part in text.Split('\0'))
            {
                var clean = part.Trim();
                if (clean.Length > 0) result.Add(clean);
            }
        }
        catch { }
        return result;
    }

    static readonly Guid PortsClassGuid = new("4d36e978-e325-11ce-bfc1-08002be10318");
    const uint DIGCF_PRESENT = 0x00000002;
    const uint SPDRP_HARDWAREID = 0x00000000;
    const uint SPDRP_FRIENDLYNAME = 0x0000000C;

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiEnumDeviceInfo(IntPtr deviceInfoSet, uint memberIndex, ref SP_DEVINFO_DATA deviceInfoData);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr deviceInfoSet, ref SP_DEVINFO_DATA deviceInfoData,
        uint property, out uint propertyRegDataType, byte[]? propertyBuffer, uint propertyBufferSize, out uint requiredSize);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);
}
