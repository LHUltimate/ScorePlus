using System.IO;
using System.IO.Ports;
using System.Net.NetworkInformation;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Scoreboard.Desktop;

/// <summary>
/// Direct USB control of Loupedeck-type control surfaces with no vendor software: Loupedeck Live,
/// Loupedeck Live S, Loupedeck CT, Razer Stream Controller and Razer Stream Controller X.
/// <para>
/// Despite the historical "HID" name in this class, current firmware (0.2.x) presents these panels
/// as a USB CDC serial port (not a HID collection). The host opens the COM port at 256000 or 9600
/// baud (whichever answers first), sends a short HTTP WebSocket upgrade request and then exchanges
/// WebSocket-style binary frames:
/// host frames are masked with a zero mask, device frames are unmasked and begin with 0x82 and a
/// length byte. Inside each frame the message is [length][command][transaction][data...].
/// Press and release events arrive as command 0x00 with data [button id, state] (state 0 = press),
/// dial turns as command 0x01 with data [dial id, signed delta], and touchscreen touches as
/// commands 0x4d/0x6d (0x52/0x72 on the CT wheel) with [x hi/lo, y hi/lo, finger id].
/// Button LEDs are set with command 0x02 and data [led id, red, green, blue].
/// Touchscreens are drawn with command 0x10 (framebuffer: screen id, x, y, width, height as big-endian
/// 16-bit fields, then little-endian RGB565 pixels) followed by command 0x0f (show the screen).
/// Two label APIs exist: <see cref="SetLabels"/> places one label per touch zone and
/// <see cref="SetScreenText"/> draws wrapped, centred text on a whole screen.
/// </para>
/// <para>
/// Pictures and text are sent as little-endian RGB565 framebuffers on every screen except the
/// CT's round touch-wheel display (<c>W</c>, 240x240), which takes big-endian pixels; use
/// <see cref="WheelScreenIndex"/> with <see cref="SetScreenText"/> or <see cref="SetLabels"/> to
/// draw on it. Screen brightness uses command 0x09 with a level 0..10 (<see cref="SetBrightness"/>)
/// and vibration uses command 0x1B with one haptic pattern (<see cref="Vibrate"/>; the Razer
/// Stream Controller X has no motor). Firmware 0.1.x panels appear as a USB network adapter
/// (this PC gets an address like 100.127.x.2 and the panel answers on 100.127.x.1) and speak the
/// same messages over a plain WebSocket (<c>ws://host</c>, binary messages, no serial framing);
/// <see cref="Discover"/> connects to them automatically or to the host passed to it.
/// </para>
/// <para>
/// Protocol details come from public community reverse engineering (foxxyz/loupedeck constants,
/// connections and device handling, scottlaird/loupedeck display and input handling, and the
/// Razer Stream Controller protocol notes from ShoelessTim/RazerStream). Nothing in this class has
/// been tested on real hardware; every method is defensive and a missing, unplugged or foreign
/// device simply does nothing.
/// </para>
/// </summary>
public sealed class LoupedeckHid : IDisposable
{
    enum PanelKind { Live, LiveS, Ct, Rsc, RscX }

    /// <summary>
    /// One supported model. <c>LedCount</c> is the number of RGB buttons (the eight buttons below the
    /// display on Live/CT/RSC, four on Live S, none on RSC X). <c>ButtonCount</c> is the number of
    /// 0-based button indices reported by <see cref="ButtonChanged"/>: the LED buttons first, then the
    /// named CT keys (if any), then the pressable dials. <c>TouchZones</c> is the number of 0-based
    /// touchscreen zones reported by <see cref="TouchChanged"/> and drawn by <see cref="SetLabels"/>.
    /// <c>Unified</c> is true when all displays are one 480x270 panel (Live S, RSC X and newer CT);
    /// otherwise the left (60x270), main (360x270) and right (60x270) screens are separate.
    /// </summary>
    sealed record ModelInfo(string Name, ushort VendorId, ushort ProductId, PanelKind Kind, int LedCount,
        int ButtonCount, int TouchZones, bool Unified);

    static readonly ModelInfo[] Models =
    [
        new("Loupedeck Live", 0x2EC2, 0x0004, PanelKind.Live, 8, 14, 14, false),
        new("Loupedeck Live S", 0x2EC2, 0x0006, PanelKind.LiveS, 4, 10, 15, true),
        new("Loupedeck CT", 0x2EC2, 0x0003, PanelKind.Ct, 8, 26, 15, false),
        new("Loupedeck CT", 0x2EC2, 0x0007, PanelKind.Ct, 8, 26, 16, true),
        new("Razer Stream Controller", 0x1532, 0x0D06, PanelKind.Rsc, 8, 14, 14, false),
        new("Razer Stream Controller X", 0x1532, 0x0D09, PanelKind.RscX, 0, 15, 15, true)
    ];

    /// <summary>Short vibration pulse (the default for <see cref="Vibrate"/>).</summary>
    public const byte HapticShort = 0x01;
    /// <summary>Medium vibration pulse.</summary>
    public const byte HapticMedium = 0x0A;
    /// <summary>Long vibration pulse.</summary>
    public const byte HapticLong = 0x0F;

    const byte CommandButton = 0x00;
    const byte CommandKnob = 0x01;
    const byte CommandSetColor = 0x02;
    const byte CommandBrightness = 0x09;
    const byte CommandDraw = 0x0F;
    const byte CommandFramebuffer = 0x10;
    const byte CommandVibration = 0x1B;
    const byte CommandTouch = 0x4D;
    const byte CommandTouchCt = 0x52;
    const byte CommandTouchEnd = 0x6D;
    const byte CommandTouchEndCt = 0x72;
    // Baud rates tried in order during the handshake: the protocol notes disagree (256000 on
    // Live/CT, 9600 on the Razer Stream Controller) and USB CDC ignores the rate on the wire, so
    // the first rate the device answers the upgrade request on wins.
    static readonly int[] BaudRates = [256000, 9600];

    readonly ModelInfo _model;
    readonly string _portName;
    readonly SerialPort? _port;
    readonly ClientWebSocket? _socket;
    readonly CancellationTokenSource _socketCancel = new();
    readonly object _writeLock = new();
    readonly object _colorLock = new();
    readonly Dictionary<int, int> _colors = new();
    // Active touch zone by slot, so a sliding finger releases the old zone before pressing
    // the new one and a lifted finger always releases its zone.
    readonly Dictionary<int, int> _touches = new();
    readonly object _touchLock = new();
    // Whole-screen text labels (SetScreenText): newest text per screen, sent by a background task.
    readonly Dictionary<int, (string Text, string Background)> _pendingScreenTexts = new();
    readonly Dictionary<int, string> _sentScreenTexts = new();
    bool _screenTextWorker;
    // Touchscreen labels are drawn on a background worker: one pending list is coalesced so a
    // burst of label publishes sends only the newest set.
    readonly object _labelLock = new();
    List<string>? _pendingLabels;
    bool _labelWorker;
    string _labelSignature = "\u0000";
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

    LoupedeckHid(ModelInfo model, Uri uri, ClientWebSocket socket)
    {
        _model = model;
        _portName = uri.ToString();
        _socket = socket;
        _open = true;
        _readThread = new Thread(ReadSocketLoop) { IsBackground = true, Name = $"Loupedeck {model.Name} network input" };
        _readThread.Start();
    }

    /// <summary>The model name, for example "Loupedeck Live".</summary>
    public string Model => _model.Name;

    /// <summary>The COM port the panel is connected on, or the ws:// address for a network panel.</summary>
    public string PortName => _portName;

    /// <summary>True when the panel was reached over the network WebSocket transport (firmware 0.1.x)
    /// instead of a USB serial port.</summary>
    public bool IsNetwork => _socket is not null;

    /// <summary>Screen index of the CT's round touch-wheel display (240x240, big-endian RGB565);
    /// -1 on models with no wheel screen. It sits after the regular screens and is accepted by
    /// <see cref="SetScreenText"/> and <see cref="SetLabels"/> without changing <see cref="ScreenCount"/>.</summary>
    public int WheelScreenIndex => _model.Kind == PanelKind.Ct ? 3 : -1;

    /// <summary>Number of 0-based button indices this panel reports: physical buttons, then named keys, then dials.</summary>
    public int ButtonCount => _model.ButtonCount;

    /// <summary>Number of RGB buttons this panel can colour (0 on the Razer Stream Controller X).</summary>
    public int LedCount => _model.LedCount;

    /// <summary>True while the panel port is open and its input reader is running.</summary>
    public bool IsOpen => _open && !_disposed;

    /// <summary>Number of 0-based touchscreen zones this panel reports (0 when it has no touchscreen).</summary>
    public int TouchZoneCount => _model.TouchZones;

    /// <summary>Alias of <see cref="TouchZoneCount"/>: number of 0-based touch zones.</summary>
    public int TouchCount => _model.TouchZones;

    /// <summary>Number of separate displays on this panel: one unified 480x270 panel, or three
    /// screens. Screen 0 is the main/centre screen, 1 the left strip, 2 the right strip.</summary>
    public int ScreenCount => _model.Unified ? 1 : 3;

    /// <summary>Raised on the input reader thread: 0-based button index and whether it is now pressed.</summary>
    public event Action<int, bool>? ButtonChanged;

    /// <summary>Raised on the input reader thread when a dial turns: 0-based dial index (0..5 are the
    /// six outer dials left top/middle/bottom then right; 6 is the CT centre dial) and the signed
    /// delta (+1 clockwise, -1 counter-clockwise, or the raw step the panel sent).</summary>
    public event Action<int, int>? DialTurned;

    /// <summary>Raised on the input reader thread when a touchscreen zone is touched or released:
    /// 0-based zone index and true for press, false for release. Zone order matches
    /// <see cref="SetLabels"/>: on a three-screen panel zone 0 is the left screen, zone 1 the right
    /// screen and zones 2..13 the main screen grid left to right, top to bottom; on a unified panel
    /// the zones are a 5-column, 3-row grid over the 480x270 screen.</summary>
    public event Action<int, bool>? TouchChanged;

    /// <summary>
    /// Finds every connected supported Loupedeck or Razer Stream Controller COM port, opens it and
    /// completes the WebSocket upgrade handshake. Also connects to firmware 0.1.x network panels:
    /// when <paramref name="networkHost"/> is set ("host", "host:port" or "ws://host[:port][/path]") it
    /// opens that address, otherwise it looks for the USB network adapter address (100.127.x.2 ->
    /// 100.127.x.1). A network panel is reported as a Loupedeck Live. Never throws; panels that
    /// fail to open are skipped. The caller owns the returned devices and must dispose them.
    /// </summary>
    public static IReadOnlyList<LoupedeckHid> Discover(string? networkHost = null)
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
                serial = OpenAndHandshake(port);
                if (serial is null) continue;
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
        try
        {
            var networkModel = Models.First(model => model.Kind == PanelKind.Live);
            foreach (var uri in NetworkPanelUris(networkHost))
            {
                ClientWebSocket? socket = null;
                try
                {
                    socket = ConnectSocket(uri);
                    if (socket is null) continue;
                    found.Add(new LoupedeckHid(networkModel, uri, socket));
                    socket = null;
                }
                catch
                {
                    if (socket is not null)
                    {
                        try { socket.Abort(); } catch { }
                        try { socket.Dispose(); } catch { }
                    }
                }
            }
        }
        catch { }
        return found;
    }

    /// <summary>Addresses of firmware 0.1.x network panels: the explicit host when given, else
    /// every 100.127.x.2 USB network adapter address with its last octet changed to .1.</summary>
    static List<Uri> NetworkPanelUris(string? networkHost)
    {
        var hosts = new List<string>();
        var explicitHost = (networkHost ?? "").Trim();
        if (explicitHost.Length > 0) hosts.Add(explicitHost);
        else
        {
            try
            {
                foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (adapter.OperationalStatus != OperationalStatus.Up) continue;
                    if (adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var unicast in adapter.GetIPProperties().UnicastAddresses)
                    {
                        if (unicast.Address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) continue;
                        var address = unicast.Address.ToString();
                        if (!address.StartsWith("100.127.", StringComparison.Ordinal)) continue;
                        if (!address.EndsWith(".2", StringComparison.Ordinal)) continue;
                        hosts.Add(address[..^2] + ".1");
                    }
                }
            }
            catch { }
        }
        var uris = new List<Uri>();
        foreach (var raw in hosts)
        {
            if (!TryNetworkUri(raw, out var uri)) continue;
            if (uris.Contains(uri)) continue;
            uris.Add(uri);
        }
        return uris;
    }

    static bool TryNetworkUri(string host, out Uri uri)
    {
        uri = null!;
        var text = (host ?? "").Trim();
        if (text.Length == 0) return false;
        if (!text.StartsWith("ws://", StringComparison.OrdinalIgnoreCase)) text = "ws://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var parsed)) return false;
        if (!string.Equals(parsed.Scheme, "ws", StringComparison.OrdinalIgnoreCase)) return false;
        uri = parsed;
        return true;
    }

    /// <summary>Opens one WebSocket to a firmware 0.1.x panel and completes the upgrade; returns
    /// null when the host does not answer within about 1.5 seconds.</summary>
    static ClientWebSocket? ConnectSocket(Uri uri)
    {
        ClientWebSocket? socket = null;
        try
        {
            socket = new ClientWebSocket();
            using var timeout = new CancellationTokenSource(1500);
            socket.ConnectAsync(uri, timeout.Token).GetAwaiter().GetResult();
            if (socket.State == WebSocketState.Open) return socket;
        }
        catch { }
        if (socket is not null)
        {
            try { socket.Abort(); } catch { }
            try { socket.Dispose(); } catch { }
        }
        return null;
    }

    /// <summary>Tries each known serial setting for the port and returns the open port once the
    /// WebSocket upgrade is answered; a long write timeout leaves room for a full framebuffer.</summary>
    static SerialPort? OpenAndHandshake(string port)
    {
        foreach (var baud in BaudRates)
        {
            SerialPort? serial = null;
            try
            {
                serial = new SerialPort(port, baud, Parity.None, 8, StopBits.One)
                {
                    Handshake = System.IO.Ports.Handshake.None,
                    DtrEnable = true,
                    RtsEnable = true,
                    ReadTimeout = 250,
                    WriteTimeout = 8000
                };
                serial.Open();
                serial.DiscardInBuffer();
                serial.DiscardOutBuffer();
                if (Handshake(serial)) return serial;
            }
            catch { }
            if (serial is not null)
            {
                try { serial.Close(); } catch { }
                try { serial.Dispose(); } catch { }
            }
        }
        return null;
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

    /// <summary>
    /// Sets the screen brightness, clamped from 0 (screens off) to 1 (full). Uses command 0x09 with
    /// a level from 0 to 10. Safe from any thread; never throws.
    /// </summary>
    public void SetBrightness(double brightness)
    {
        try
        {
            if (_disposed || !_open) return;
            if (!double.IsFinite(brightness)) brightness = 1.0;
            brightness = Math.Clamp(brightness, 0, 1);
            var level = (byte)Math.Round(brightness * 10);
            Send(CommandBrightness, [level]);
        }
        catch { }
    }

    /// <summary>
    /// Pulses the vibration motor with one haptic pattern (<see cref="HapticShort"/> by default,
    /// <see cref="HapticMedium"/>, <see cref="HapticLong"/> or any protocol pattern byte). Uses command
    /// 0x1B. The Razer Stream Controller X has no motor, so this does nothing on it. Never throws.
    /// </summary>
    public void Vibrate(byte pattern = HapticShort)
    {
        try
        {
            if (_disposed || !_open) return;
            if (_model.Kind == PanelKind.RscX) return;
            Send(CommandVibration, [pattern]);
        }
        catch { }
    }

    /// <summary>
    /// Draws short text labels on the touchscreen zones: entry <c>i</c> goes on zone <c>i</c>
    /// (see <see cref="TouchChanged"/>), empty or missing entries clear the zone. Labels are drawn
    /// white on black with a built-in 5x7 font on a background worker, so this returns at once and
    /// never blocks the caller; a newer call replaces an undrawn older one. Never throws.
    /// </summary>
    public void SetLabels(IReadOnlyList<string>? labels)
    {
        try
        {
            if (_disposed || _model.TouchZones <= 0) return;
            var copy = new List<string>();
            for (var index = 0; index < _model.TouchZones; index++)
                copy.Add(labels is not null && index < labels.Count ? CleanLabel(labels[index]) : "");
            lock (_labelLock)
            {
                _pendingLabels = copy;
                if (_labelWorker) return;
                _labelWorker = true;
            }
            Task.Run(LabelWorker);
        }
        catch { }
    }

    /// <summary>
    /// Draws wrapped, centred text on one whole screen (screen 0 = main/centre, 1 = left strip,
    /// 2 = right strip; see <see cref="ScreenCount"/>; on the CT also the wheel screen at
    /// <see cref="WheelScreenIndex"/>) with the built-in 5x7 bitmap font: white text on black or on
    /// <paramref name="backgroundHex"/>. Rendered and sent on a background task (framebuffer write
    /// 0x10 then draw 0x0f), so this returns at once and never throws. Returns false when the model
    /// has no such screen, the device is closed, or nothing changed for that screen.
    /// </summary>
    public bool SetScreenText(int screen, string? text, string? backgroundHex = null)
    {
        try
        {
            if (_disposed || !_open || screen < 0) return false;
            if (screen >= ScreenCount && screen != WheelScreenIndex) return false;
            var clean = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
            var background = TryParseColor(backgroundHex, out var red, out var green, out var blue)
                ? $"#{red:X2}{green:X2}{blue:X2}" : "#000000";
            var signature = clean + "\u0001" + background;
            lock (_labelLock)
            {
                if (_sentScreenTexts.TryGetValue(screen, out var sent) && sent == signature
                    && !_pendingScreenTexts.ContainsKey(screen)) return false;
                _pendingScreenTexts[screen] = (clean, background);
                if (_screenTextWorker) return true;
                _screenTextWorker = true;
            }
            Task.Run(ScreenTextWorker);
            return true;
        }
        catch { return false; }
    }

    void ScreenTextWorker()
    {
        while (true)
        {
            int screen;
            string text;
            string background;
            lock (_labelLock)
            {
                if (_disposed || _pendingScreenTexts.Count == 0)
                {
                    _screenTextWorker = false;
                    return;
                }
                var first = _pendingScreenTexts.First();
                screen = first.Key;
                (text, background) = first.Value;
                _pendingScreenTexts.Remove(screen);
            }
            try
            {
                if (_disposed || !_open) continue;
                if (!TryScreenSpec(screen, out var screenId, out var width, out var height, out var bigEndian)) continue;
                var pixels = RenderScreenText(width, height, text, background);
                if (bigEndian) SwapPixelBytes(pixels);
                SendScreen(screenId, width, height, pixels);
                lock (_labelLock) _sentScreenTexts[screen] = text + "\u0001" + background;
                Thread.Sleep(60);
            }
            catch { }
        }
    }

    /// <summary>Maps a screen index to its display id, size and pixel byte order. Non-unified
    /// panels have screen 0 main, 1 left and 2 right; the CT adds its wheel screen at index 3
    /// (display 'W', 240x240, big-endian RGB565).</summary>
    bool TryScreenSpec(int screen, out byte screenId, out int width, out int height, out bool bigEndian)
    {
        screenId = 0; width = 0; height = 0; bigEndian = false;
        if (_model.Unified)
        {
            if (screen != 0) return false;
            screenId = (byte)'M'; width = 480; height = 270;
            return true;
        }
        switch (screen)
        {
            case 0: screenId = (byte)'A'; width = 360; height = 270; return true;
            case 1: screenId = (byte)'L'; width = 60; height = 270; return true;
            case 2: screenId = (byte)'R'; width = 60; height = 270; return true;
            case 3 when _model.Kind == PanelKind.Ct:
                screenId = (byte)'W'; width = 240; height = 240; bigEndian = true;
                return true;
            default: return false;
        }
    }

    /// <summary>Reverses every two-byte RGB565 pixel in place: little-endian to big-endian and back.</summary>
    static void SwapPixelBytes(byte[] pixels)
    {
        for (var index = 0; index + 1 < pixels.Length; index += 2)
            (pixels[index], pixels[index + 1]) = (pixels[index + 1], pixels[index]);
    }

    /// <summary>Renders wrapped, centred white text on a background color into a little-endian
    /// RGB565 framebuffer using <see cref="LoupedeckBitmapFont"/>.</summary>
    static byte[] RenderScreenText(int width, int height, string text, string background)
    {
        var pixels = NewScreen(width, height);
        TryParseColor(background, out var br, out var bg, out var bb);
        var back = (ushort)(((br >> 3) << 11) | ((bg >> 2) << 5) | (bb >> 3));
        if (back != 0)
        {
            var low = (byte)(back & 0xFF);
            var high = (byte)(back >> 8);
            for (var index = 0; index + 1 < pixels.Length; index += 2)
            {
                pixels[index] = low;
                pixels[index + 1] = high;
            }
        }
        const int glyphW = LoupedeckBitmapFont.Width;
        const int glyphH = LoupedeckBitmapFont.Height;
        const int gap = 1;
        const int lineGap = 1;
        var marginX = width >= 240 ? 6 : 2;
        var marginY = 4;
        var clean = new string((text ?? "").Select(c => c == '\n' || c == '\t' || (c >= ' ' && c <= '~') ? c : '?').ToArray()).Replace('\t', ' ');
        var lines = new List<string>();
        var scale = 1;
        for (scale = 8; scale >= 1; scale--)
        {
            var maxChars = Math.Max(1, (width - 2 * marginX + gap * scale) / ((glyphW + gap) * scale));
            var wrapped = WrapText(clean, maxChars);
            var blockW = wrapped.Count == 0 ? 0 : wrapped.Max(line => line.Length) * (glyphW + gap) * scale - gap * scale;
            var blockH = wrapped.Count == 0 ? 0 : wrapped.Count * (glyphH + lineGap) * scale - lineGap * scale;
            if (blockW <= width - 2 * marginX && blockH <= height - 2 * marginY)
            {
                lines = wrapped;
                break;
            }
        }
        if (lines.Count == 0)
        {
            scale = 1;
            var maxChars = Math.Max(1, (width - 2 * marginX + gap) / (glyphW + gap));
            lines = WrapText(clean, maxChars);
            var maxLines = Math.Max(1, (height - 2 * marginY + lineGap) / (glyphH + lineGap));
            if (lines.Count > maxLines) lines = lines.Take(maxLines).ToList();
        }
        if (lines.Count == 0) return pixels;
        var textH = lines.Count * (glyphH + lineGap) * scale - lineGap * scale;
        var top = Math.Max(0, (height - textH) / 2);
        for (var rowIndex = 0; rowIndex < lines.Count; rowIndex++)
        {
            var line = lines[rowIndex];
            var lineW = line.Length * (glyphW + gap) * scale - gap * scale;
            var startX = Math.Max(0, (width - lineW) / 2);
            var startY = top + rowIndex * (glyphH + lineGap) * scale;
            for (var charIndex = 0; charIndex < line.Length; charIndex++)
            {
                var c = line[charIndex];
                if (c == ' ') continue;
                for (var gy = 0; gy < glyphH; gy++)
                for (var gx = 0; gx < glyphW; gx++)
                {
                    if (!LoupedeckBitmapFont.Pixel(c, gy, gx)) continue;
                    for (var sy = 0; sy < scale; sy++)
                    for (var sx = 0; sx < scale; sx++)
                        SetPixel(pixels, width,
                            startX + (charIndex * (glyphW + gap) + gx) * scale + sx,
                            startY + gy * scale + sy);
                }
            }
        }
        return pixels;
    }

    /// <summary>Word-wraps text to maxChars per line; newlines start a new line and long words split.</summary>
    static List<string> WrapText(string text, int maxChars)
    {
        var lines = new List<string>();
        maxChars = Math.Max(1, maxChars);
        foreach (var paragraph in (text ?? "").Split('\n'))
        {
            var current = new StringBuilder();
            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var remaining = word;
                while (remaining.Length > maxChars)
                {
                    if (current.Length > 0) { lines.Add(current.ToString()); current.Clear(); }
                    lines.Add(remaining[..maxChars]);
                    remaining = remaining[maxChars..];
                }
                if (remaining.Length == 0) continue;
                if (current.Length == 0) current.Append(remaining);
                else if (current.Length + 1 + remaining.Length <= maxChars) current.Append(' ').Append(remaining);
                else { lines.Add(current.ToString()); current.Clear(); current.Append(remaining); }
            }
            lines.Add(current.ToString());
            current.Clear();
        }
        return lines;
    }

    static string CleanLabel(string? text)
    {
        var builder = new StringBuilder(24);
        foreach (var raw in (text ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim())
        {
            if (builder.Length >= 24) break;
            builder.Append(raw is >= ' ' and <= '~' ? char.ToUpperInvariant(raw) : ' ');
        }
        return builder.ToString().Trim();
    }

    void LabelWorker()
    {
        while (true)
        {
            List<string> labels;
            lock (_labelLock)
            {
                if (_disposed || _pendingLabels is null)
                {
                    _labelWorker = false;
                    return;
                }
                labels = _pendingLabels;
                _pendingLabels = null;
            }
            try { DrawLabels(labels); } catch { }
        }
    }

    void DrawLabels(List<string> labels)
    {
        if (_disposed || !_open || labels.Count == 0) return;
        var signature = string.Join("|", labels);
        if (string.Equals(signature, _labelSignature, StringComparison.Ordinal)) return;
        if (_model.Unified)
        {
            // One 480x270 display (Live S, RSC X, newer CT): 5 columns x 3 rows of 96x90 zones.
            var screen = NewScreen(480, 270);
            for (var zone = 0; zone < _model.TouchZones && zone < labels.Count; zone++)
            {
                var col = zone % 5;
                var row = zone / 5;
                if (row >= 3) break;
                DrawLabel(screen, 480, col * 96, row * 90, 96, 90, labels[zone]);
            }
            SendScreen((byte)'M', 480, 270, screen);
        }
        else
        {
            // Three separate displays on Live / RSC / older CT: left 60x270 (zone 0), right 60x270
            // (zone 1), main 360x270 split into a 4x3 grid of 90x90 zones (zones 2..13).
            var left = NewScreen(60, 270);
            var right = NewScreen(60, 270);
            var main = NewScreen(360, 270);
            DrawLabel(left, 60, 0, 0, 60, 270, labels.Count > 0 ? labels[0] : "");
            if (labels.Count > 1) DrawLabel(right, 60, 0, 0, 60, 270, labels[1]);
            for (var slot = 0; slot < 12; slot++)
            {
                var zone = 2 + slot;
                if (zone >= _model.TouchZones || zone >= labels.Count) break;
                var col = slot % 4;
                var row = slot / 4;
                DrawLabel(main, 360, col * 90, row * 90, 90, 90, labels[zone]);
            }
            SendScreen((byte)'L', 60, 270, left);
            SendScreen((byte)'A', 360, 270, main);
            SendScreen((byte)'R', 60, 270, right);
        }
        if (WheelScreenIndex >= 0)
        {
            // The CT has a round touch wheel whose 240x240 screen uses big-endian RGB565. Its touch
            // zone is the last label; draw it centred on the wheel.
            var wheel = NewScreen(240, 240);
            var wheelZone = _model.TouchZones - 1;
            var wheelText = wheelZone >= 0 && wheelZone < labels.Count ? labels[wheelZone] : "";
            DrawLabel(wheel, 240, 0, 0, 240, 240, wheelText);
            SwapPixelBytes(wheel);
            SendScreen((byte)'W', 240, 240, wheel);
        }
        _labelSignature = signature;
    }

    static byte[] NewScreen(int width, int height) => new byte[width * height * 2];

    /// <summary>Writes one text label centred in a zone with a 5x7 bitmap font, white on black.</summary>
    static void DrawLabel(byte[] pixels, int screenWidth, int x, int y, int width, int height, string? text)
    {
        var clean = (text ?? "").Trim();
        if (clean.Length == 0) return;
        var columns = clean.Length * 6 - 1;
        var scale = Math.Max(1, Math.Min((width - 6) / Math.Max(1, columns), (height - 8) / 7));
        scale = Math.Min(scale, 6);
        var textWidth = columns * scale;
        var textHeight = 7 * scale;
        var startX = x + Math.Max(0, (width - textWidth) / 2);
        var startY = y + Math.Max(0, (height - textHeight) / 2);
        for (var letter = 0; letter < clean.Length; letter++)
        {
            var glyph = Glyph(clean[letter]);
            for (var row = 0; row < 7; row++)
            {
                var bits = glyph[row];
                for (var col = 0; col < 5; col++)
                {
                    if ((bits & (1 << (4 - col))) == 0) continue;
                    var pixelX = startX + (letter * 6 + col) * scale;
                    var pixelY = startY + row * scale;
                    for (var dy = 0; dy < scale; dy++)
                        for (var dx = 0; dx < scale; dx++)
                            SetPixel(pixels, screenWidth, pixelX + dx, pixelY + dy);
                }
            }
        }
    }

    /// <summary>Sets one white pixel in a little-endian RGB565 framebuffer (clipped).</summary>
    static void SetPixel(byte[] pixels, int screenWidth, int px, int py)
    {
        var height = pixels.Length / 2 / Math.Max(1, screenWidth);
        if (px < 0 || py < 0 || px >= screenWidth || py >= height) return;
        var index = (py * screenWidth + px) * 2;
        if (index < 0 || index + 1 >= pixels.Length) return;
        pixels[index] = 0xFF; // 0xFFFF = white; low byte first
        pixels[index + 1] = 0xFF;
    }

    /// <summary>Sends one whole screen: framebuffer write (0x10) then show (0x0f).</summary>
    void SendScreen(byte screenId, int width, int height, byte[] pixels)
    {
        if (_disposed || !_open) return;
        var data = new byte[10 + pixels.Length];
        data[0] = 0; data[1] = screenId;
        data[2] = 0; data[3] = 0;          // x
        data[4] = 0; data[5] = 0;          // y
        data[6] = (byte)(width >> 8); data[7] = (byte)width;
        data[8] = (byte)(height >> 8); data[9] = (byte)height;
        Array.Copy(pixels, 0, data, 10, pixels.Length);
        Send(CommandFramebuffer, data);
        Thread.Sleep(20);
        Send(CommandDraw, [0, screenId]);
    }

    // 5x7 bitmap font: seven rows per glyph, five bits per row (bit 4 = left column).
    // Lowercase letters are folded to uppercase by CleanLabel; unknown characters show '?'.
    static readonly Dictionary<char, byte[]> Font = new()
    {
        ['A'] = [0x0E, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11],
        ['B'] = [0x1E, 0x11, 0x11, 0x1E, 0x11, 0x11, 0x1E],
        ['C'] = [0x0E, 0x11, 0x10, 0x10, 0x10, 0x11, 0x0E],
        ['D'] = [0x1E, 0x11, 0x11, 0x11, 0x11, 0x11, 0x1E],
        ['E'] = [0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x1F],
        ['F'] = [0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x10],
        ['G'] = [0x0E, 0x11, 0x10, 0x17, 0x11, 0x11, 0x0E],
        ['H'] = [0x11, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11],
        ['I'] = [0x0E, 0x04, 0x04, 0x04, 0x04, 0x04, 0x0E],
        ['J'] = [0x07, 0x02, 0x02, 0x02, 0x02, 0x12, 0x0C],
        ['K'] = [0x11, 0x12, 0x14, 0x18, 0x14, 0x12, 0x11],
        ['L'] = [0x10, 0x10, 0x10, 0x10, 0x10, 0x10, 0x1F],
        ['M'] = [0x11, 0x1B, 0x15, 0x15, 0x11, 0x11, 0x11],
        ['N'] = [0x11, 0x19, 0x15, 0x13, 0x11, 0x11, 0x11],
        ['O'] = [0x0E, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E],
        ['P'] = [0x1E, 0x11, 0x11, 0x1E, 0x10, 0x10, 0x10],
        ['Q'] = [0x0E, 0x11, 0x11, 0x11, 0x15, 0x12, 0x0D],
        ['R'] = [0x1E, 0x11, 0x11, 0x1E, 0x14, 0x12, 0x11],
        ['S'] = [0x0F, 0x10, 0x10, 0x0E, 0x01, 0x01, 0x1E],
        ['T'] = [0x1F, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04],
        ['U'] = [0x11, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E],
        ['V'] = [0x11, 0x11, 0x11, 0x11, 0x11, 0x0A, 0x04],
        ['W'] = [0x11, 0x11, 0x11, 0x15, 0x15, 0x15, 0x0A],
        ['X'] = [0x11, 0x11, 0x0A, 0x04, 0x0A, 0x11, 0x11],
        ['Y'] = [0x11, 0x11, 0x0A, 0x04, 0x04, 0x04, 0x04],
        ['Z'] = [0x1F, 0x01, 0x02, 0x04, 0x08, 0x10, 0x1F],
        ['0'] = [0x0E, 0x11, 0x13, 0x15, 0x19, 0x11, 0x0E],
        ['1'] = [0x04, 0x0C, 0x04, 0x04, 0x04, 0x04, 0x0E],
        ['2'] = [0x0E, 0x11, 0x01, 0x02, 0x04, 0x08, 0x1F],
        ['3'] = [0x1E, 0x01, 0x01, 0x0E, 0x01, 0x01, 0x1E],
        ['4'] = [0x02, 0x06, 0x0A, 0x12, 0x1F, 0x02, 0x02],
        ['5'] = [0x1F, 0x10, 0x1E, 0x01, 0x01, 0x11, 0x0E],
        ['6'] = [0x06, 0x08, 0x10, 0x1E, 0x11, 0x11, 0x0E],
        ['7'] = [0x1F, 0x01, 0x02, 0x04, 0x08, 0x08, 0x08],
        ['8'] = [0x0E, 0x11, 0x11, 0x0E, 0x11, 0x11, 0x0E],
        ['9'] = [0x0E, 0x11, 0x11, 0x0F, 0x01, 0x02, 0x0C],
        [' '] = [0, 0, 0, 0, 0, 0, 0],
        ['-'] = [0, 0, 0, 0x1F, 0, 0, 0],
        ['.'] = [0, 0, 0, 0, 0, 0x06, 0x06],
        ['_'] = [0, 0, 0, 0, 0, 0, 0x1F],
        ['/'] = [0x01, 0x02, 0x02, 0x04, 0x08, 0x08, 0x10],
        [':'] = [0, 0x04, 0x04, 0, 0x04, 0x04, 0],
        ['+'] = [0, 0x04, 0x04, 0x1F, 0x04, 0x04, 0],
        ['='] = [0, 0, 0x1F, 0, 0x1F, 0, 0],
        ['\''] = [0x04, 0x04, 0x08, 0, 0, 0, 0],
        ['!'] = [0x04, 0x04, 0x04, 0x04, 0x04, 0, 0x04],
        ['?'] = [0x0E, 0x11, 0x01, 0x02, 0x04, 0, 0x04],
        ['#'] = [0x0A, 0x0A, 0x1F, 0x0A, 0x1F, 0x0A, 0x0A],
        ['&'] = [0x0C, 0x12, 0x14, 0x08, 0x15, 0x12, 0x0D],
        ['%'] = [0x18, 0x19, 0x02, 0x04, 0x08, 0x13, 0x03],
        ['*'] = [0, 0x04, 0x15, 0x0E, 0x15, 0x04, 0],
        ['<'] = [0x02, 0x04, 0x08, 0x10, 0x08, 0x04, 0x02],
        ['>'] = [0x08, 0x04, 0x02, 0x01, 0x02, 0x04, 0x08]
    };

    static byte[] Glyph(char character) => Font.TryGetValue(character, out var rows) ? rows : Font['?'];

    /// <summary>Closes the port and stops the input reader. Safe to call more than once.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _open = false;
        if (_socket is not null)
        {
            try
            {
                lock (_writeLock)
                {
                    if (_socket.State == WebSocketState.Open)
                    {
                        using var timeout = new CancellationTokenSource(400);
                        _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", timeout.Token).GetAwaiter().GetResult();
                    }
                }
            }
            catch { }
            try { _socketCancel.Cancel(); } catch { }
            try { _socket.Abort(); } catch { }
            try { _socket.Dispose(); } catch { }
        }
        if (_port is not null)
        {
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
        }
        try { if (_readThread.IsAlive && Thread.CurrentThread != _readThread) _readThread.Join(700); } catch { }
        try { _socketCancel.Dispose(); } catch { }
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

    /// <summary>Sends one protocol message: over a network panel the inner payload packet as one
    /// binary WebSocket message, over a serial panel inside a masked WebSocket binary frame.</summary>
    void Send(byte command, byte[] data)
    {
        lock (_writeLock)
        {
            if (_disposed || !_open) return;
            var payload = new byte[3 + data.Length];
            payload[0] = (byte)Math.Min(3 + data.Length, 255);
            payload[1] = command;
            _transaction = (byte)((_transaction + 1) % 256);
            if (_transaction == 0) _transaction = 1;
            payload[2] = _transaction;
            if (data.Length > 0) Array.Copy(data, 0, payload, 3, data.Length);
            if (_socket is not null)
            {
                try
                {
                    _socket.SendAsync(new ArraySegment<byte>(payload, 0, payload.Length), WebSocketMessageType.Binary, true, CancellationToken.None)
                        .GetAwaiter().GetResult();
                }
                catch { _open = false; }
                return;
            }
            var port = _port;
            if (port is null || !port.IsOpen) return;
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
            try
            {
                // A framebuffer write can be a few hundred kilobytes; give the serial port enough
                // time to drain it instead of the short timeout used for button messages.
                if (frame.Length > 2048) port.WriteTimeout = Math.Max(500, frame.Length / 32 + 2000);
                port.Write(frame, 0, frame.Length);
            }
            catch { _open = false; }
        }
    }

    void ReadLoop()
    {
        var port = _port;
        if (port is null) { _open = false; return; }
        var buffer = new byte[512];
        var pending = new List<byte>(1024);
        while (!_disposed && _open)
        {
            int count;
            try { count = port.Read(buffer, 0, buffer.Length); }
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

    /// <summary>Reads complete binary WebSocket messages from a network panel (firmware 0.1.x).
    /// Each message is the inner payload packet [length][command][transaction][data...] and goes
    /// straight to <see cref="HandleMessage"/>; there is no 0x82 serial framing here.</summary>
    void ReadSocketLoop()
    {
        var socket = _socket;
        if (socket is null) { _open = false; return; }
        var buffer = new byte[4096];
        var message = new List<byte>(1024);
        while (!_disposed && _open)
        {
            WebSocketReceiveResult result;
            try
            {
                result = socket.ReceiveAsync(new ArraySegment<byte>(buffer), _socketCancel.Token).GetAwaiter().GetResult();
            }
            catch { break; }
            if (result.MessageType == WebSocketMessageType.Close) break;
            if (result.MessageType != WebSocketMessageType.Binary)
            {
                message.Clear();
                continue;
            }
            for (var index = 0; index < result.Count; index++) message.Add(buffer[index]);
            if (message.Count > 65536)
            {
                message.Clear();
                continue;
            }
            if (!result.EndOfMessage) continue;
            if (message.Count > 0)
            {
                var payload = message.ToArray();
                try { HandleMessage(payload); } catch { }
            }
            message.Clear();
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
        if (command == CommandButton && messageLength >= 5)
        {
            // Button/knob press data: [button id, state]. State 0 is press, nonzero is release.
            var id = payload[3];
            var pressed = payload[4] == 0x00;
            var index = MapButtonIndex(id);
            if (index < 0) return;
            try { ButtonChanged?.Invoke(index, pressed); } catch { }
            return;
        }
        if (command == CommandKnob && messageLength >= 5)
        {
            // Dial turn data: [dial id, signed delta] (0xFF = -1 counter-clockwise).
            var dial = MapDialIndex(payload[3]);
            if (dial < 0) return;
            var delta = (sbyte)payload[4];
            if (delta == 0) return;
            try { DialTurned?.Invoke(dial, delta); } catch { }
            return;
        }
        if (command is CommandTouch or CommandTouchEnd or CommandTouchCt or CommandTouchEndCt)
        {
            if (messageLength < 9) return;
            // Data is [multitouch flag, x hi/lo, y hi/lo, pressure]. The last byte is pressure, not a
            // finger id, so one touch slot is tracked (a second finger moves the active zone).
            var x = (payload[4] << 8) | payload[5];
            var y = (payload[6] << 8) | payload[7];
            var press = command is CommandTouch or CommandTouchCt;
            HandleTouch(press, x, y, command is CommandTouchCt or CommandTouchEndCt);
        }
    }

    /// <summary>Turns a touchscreen point into a zone and raises press/release for it.</summary>
    void HandleTouch(bool press, int x, int y, bool dialWheel)
    {
        int zone;
        if (dialWheel)
        {
            // The CT has a round touch wheel below its centre dial: one extra zone after the screens
            // (zone 14 on the three-screen CT V1, zone 15 on the unified CT V2).
            if (_model.Kind != PanelKind.Ct) return;
            zone = _model.TouchZones - 1;
        }
        else if (_model.Unified)
        {
            // 5 columns x 3 rows over the 480x270 screen (Live S, RSC X, newer CT).
            var col = Math.Clamp(x * 5 / 480, 0, 4);
            var row = Math.Clamp(y * 3 / 270, 0, 2);
            zone = col + row * 5;
        }
        else
        {
            // Left 60 px strip (zone 0), right 60 px strip (zone 1), then a 4x3 grid of 90x90
            // zones across the 360 px main screen (zones 2..13).
            if (x < 60) zone = 0;
            else if (x >= 420) zone = 1;
            else
            {
                var col = Math.Clamp((x - 60) / 90, 0, 3);
                var row = Math.Clamp(y / 90, 0, 2);
                zone = 2 + col + row * 4;
            }
        }
        if (zone < 0 || zone >= _model.TouchZones) return;
        if (dialWheel)
        {
            // The wheel reports 3 columns x 2 rows across its 240x240 screen, but with one slot the
            // wheel stays a single pressable zone.
        }
        const int slot = 0;
        int? previous = null;
        lock (_touchLock)
        {
            if (press)
            {
                if (_touches.TryGetValue(slot, out var old) && old == zone) return;
                if (_touches.TryGetValue(slot, out var tracked)) previous = tracked;
                _touches[slot] = zone;
            }
            else
            {
                if (!_touches.TryGetValue(slot, out var tracked)) return;
                _touches.Remove(slot);
                previous = tracked;
            }
        }
        if (previous is int oldZone && oldZone != zone)
            try { TouchChanged?.Invoke(oldZone, false); } catch { }
        try { TouchChanged?.Invoke(zone, press); } catch { }
    }

    /// <summary>Maps a protocol dial id to the 0-based dial index shared by turns and presses.</summary>
    int MapDialIndex(byte id)
    {
        switch (_model.Kind)
        {
            case PanelKind.Live:
            case PanelKind.Rsc:
                return id is >= 1 and <= 6 ? id - 1 : -1;
            case PanelKind.LiveS:
                return id is 1 or 2 ? id - 1 : -1;
            case PanelKind.Ct:
                if (id == 0) return 6; // centre dial
                return id is >= 1 and <= 6 ? id - 1 : -1;
            default:
                return -1;
        }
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
