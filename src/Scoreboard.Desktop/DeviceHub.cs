using System.IO.Ports;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// The real wire layer for venue devices. Every transport here is one Windows already has: UDP
/// for OSC, Art-Net and sACN; HTTP for webhooks and relay boards; a serial port for relays, IR
/// blasters and LTC readers; and winmm for MIDI. No vendor SDK or driver is installed by ScorePlus.
/// </summary>
public sealed class DeviceHub : IDisposable
{
    public event Action<string>? Status;
    /// <summary>An inbound OSC or Art-Net value: the device it matched, the readable message and its value.</summary>
    public event Action<VenueDevice, string, double>? Inbound;
    /// <summary>Raw MIDI input (status, data 1, data 2), including MTC quarter frames.</summary>
    public event Action<int, int, int>? MidiMessage;
    /// <summary>One line from a serial device, for LTC readers and GPIO feedback.</summary>
    public event Action<VenueDevice, string>? SerialLine;
    /// <summary>A node found by an ArtPoll scan. The desk can turn this into a real output.</summary>
    public event Action<ArtNetNode>? ArtNetNodeFound;
    public sealed record ArtNetNode(string Address, string Name, int Universe);
    /// <summary>One MIDI input Windows lists for this machine: its winmm index and its driver name.</summary>
    public sealed record MidiInputDevice(int Index, string Name)
    {
        public override string ToString() => Name;
    }

    /// <summary>One MIDI output Windows lists for this machine: its winmm index and its driver name.</summary>
    public sealed record MidiOutputDevice(int Index, string Name)
    {
        public override string ToString() => Name;
    }

    readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(2) };
    readonly UdpClient _udp = new();
    readonly Dictionary<int, UdpClient> _listeners = new();
    readonly Dictionary<string, SerialPort> _serial = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<uint, IntPtr> _midiOuts = new();
    // MIDI short messages arrive from the MIDI input thread while the UI thread sends LED feedback,
    // so every open, send and close of an output handle goes through one lock.
    readonly object _midiOutGate = new();
    // One open handle per MIDI input device, keyed by its winmm index. Every device can be open at
    // once so a Stream Deck, a pad controller and a mixer all drive the show together.
    readonly Dictionary<uint, IntPtr> _midiIns = new();
    MidiInProc? _midiInProc;
    int _midiSelection = -2;
    int _sequence;
    bool _disposed;

    public bool MidiInputOpen => _midiIns.Count > 0;
    /// <summary>The device selection the open inputs were opened for: -1 all devices, 0..n one device.</summary>
    public int MidiInputSelection => _midiSelection;
    /// <summary>The driver names of the MIDI inputs that are open right now.</summary>
    public IReadOnlyList<string> OpenMidiInputNames { get; private set; } = [];
    public IReadOnlyCollection<int> ListeningPorts => _listeners.Keys;
    public bool DiscoverArtNet(out string message)
    {
        message = "";
        try
        {
            EnsureListeners([new VenueDevice { Protocol = ControlProtocol.ArtNet, Port = 6454, Listen = true }]);
            _udp.EnableBroadcast = true;
            var packet = ControlPackets.ArtPoll();
            _udp.Send(packet, packet.Length, "255.255.255.255", 6454);
            try { _udp.Send(packet, packet.Length, "2.255.255.255", 6454); } catch { }
            message = "Art-Net discovery packet sent.";
            return true;
        }
        catch (Exception ex)
        {
            message = $"Art-Net discovery failed: {ex.Message}";
            return false;
        }
    }

    /// <summary>Sends one value with the device's protocol. Returns false and a readable reason
    /// instead of throwing, so one unplugged node never stops a GO.</summary>
    public bool Send(VenueDevice device, double value, out string message)
    {
        message = "";
        if (_disposed) { message = "The device hub is closed."; return false; }
        if (!device.Enabled) { message = $"{device.Name} is switched off."; return false; }
        try
        {
            switch (device.Protocol)
            {
                case ControlProtocol.Osc:
                    return SendUdp(device.Address, device.Port, ControlPackets.Osc(device.Path, value), out message);
                case ControlProtocol.Midi:
                    return SendMidi(device, value, out message);
                case ControlProtocol.Serial:
                case ControlProtocol.Ir:
                    return SendSerial(device, value, out message);
                case ControlProtocol.Http:
                case ControlProtocol.Gpio:
                    return SendHttp(device, value, out message);
                case ControlProtocol.ArtNet:
                case ControlProtocol.Sacn:
                case ControlProtocol.DmxUsb:
                    // A bare device send writes a single slot, which is useful for testing a node
                    // before a fixture is patched to it.
                    var universe = new byte[512];
                    universe[Math.Clamp(device.Channel - 1, 0, 511)] = (byte)Math.Clamp((int)Math.Round(value), 0, 255);
                    return SendDmx(device, universe, out message);
                default:
                    message = $"{device.ProtocolLabel} cannot be sent.";
                    return false;
            }
        }
        catch (Exception ex)
        {
            message = $"{device.ProtocolLabel} send failed: {ex.Message}";
            return false;
        }
    }

    /// <summary>Sends a whole DMX universe to one Art-Net or sACN node.</summary>
    public bool SendDmx(VenueDevice device, IReadOnlyList<byte> universe, out string message)
    {
        message = "";
        try
        {
            if (device.Protocol == ControlProtocol.DmxUsb)
            {
                var serial = OpenSerial(device, out var serialError);
                if (serial is null) { message = serialError; return false; }
                var dmxPacket = ControlPackets.EnttecDmxUsbPro(universe);
                serial.Write(dmxPacket, 0, dmxPacket.Length);
                message = $"DMX USB · {device.Address} · 512 slots";
                return true;
            }
            var sequence = (byte)(Interlocked.Increment(ref _sequence) & 0xFF);
            var packet = device.Protocol == ControlProtocol.Sacn
                ? ControlPackets.Sacn(device.Universe, universe, SacnCid, sequence)
                : ControlPackets.ArtDmx(device.Universe, universe, sequence);
            var port = device.Port is 9000 or 1 ? (device.Protocol == ControlProtocol.Sacn ? 5568 : 6454) : device.Port;
            return SendUdp(device.Address, port, packet, out message);
        }
        catch (Exception ex)
        {
            message = $"DMX send failed: {ex.Message}";
            return false;
        }
    }

    bool SendUdp(string host, int port, byte[] packet, out string message)
    {
        message = "";
        if (string.IsNullOrWhiteSpace(host)) { message = "No address."; return false; }
        _udp.Send(packet, packet.Length, host, Math.Clamp(port, 1, 65535));
        return true;
    }

    bool SendMidi(VenueDevice device, double value, out string message)
    {
        message = "";
        var index = uint.TryParse(device.Path, out var parsed) ? parsed : 0;
        var channel = Math.Clamp(device.Channel, 1, 16);
        var bytes = device.Profile.Equals("cc", StringComparison.OrdinalIgnoreCase)
            ? ControlPackets.MidiController(device.Controller, (int)Math.Clamp(value, 0, 127), channel)
            : ControlPackets.MidiNote(device.Note, (int)Math.Clamp(value <= 0 ? 0 : value, 0, 127), channel);
        lock (_midiOutGate)
        {
            if (!_midiOuts.TryGetValue(index, out var handle))
            {
                var result = MidiOutOpen(out handle, index, IntPtr.Zero, IntPtr.Zero, 0);
                if (result != 0)
                {
                    message = $"MIDI output {index} could not be opened (code {result}).";
                    return false;
                }
                _midiOuts[index] = handle;
            }
            var packed = (uint)(bytes[0] | (bytes[1] << 8) | (bytes[2] << 16));
            var sent = MidiOutShortMsg(handle, packed);
            if (sent != 0) { message = $"MIDI send failed (code {sent})."; return false; }
        }
        return true;
    }

    /// <summary>
    /// Sends short MIDI messages (note on/off and controller changes) to one output device, for
    /// example pad LED feedback on a Launchpad or APC Mini. The handle is reused until closed with
    /// <see cref="CloseMidiOutput"/> or the hub is disposed. Never throws.
    /// </summary>
    public bool SendMidiShort(int deviceIndex, IReadOnlyList<(byte Status, byte Data1, byte Data2)> messages, out string message)
    {
        message = "";
        if (_disposed) { message = "The device hub is closed."; return false; }
        if (messages is null || messages.Count == 0) return true;
        try
        {
            var index = (uint)Math.Max(0, deviceIndex);
            lock (_midiOutGate)
            {
                if (!_midiOuts.TryGetValue(index, out var handle))
                {
                    var result = MidiOutOpen(out handle, index, IntPtr.Zero, IntPtr.Zero, 0);
                    if (result != 0)
                    {
                        message = $"MIDI output {index} could not be opened (code {result}).";
                        return false;
                    }
                    _midiOuts[index] = handle;
                }
                foreach (var (status, data1, data2) in messages)
                {
                    var packed = (uint)(status | (data1 << 8) | (data2 << 16));
                    var sent = MidiOutShortMsg(handle, packed);
                    if (sent != 0)
                    {
                        message = $"MIDI send failed (code {sent}).";
                        return false;
                    }
                }
            }
            return true;
        }
        catch (Exception ex)
        {
            message = $"MIDI send failed: {ex.Message}";
            return false;
        }
    }

    /// <summary>Closes and forgets one open MIDI output handle. Safe to call when it is not open.</summary>
    public void CloseMidiOutput(int deviceIndex)
    {
        var index = (uint)Math.Max(0, deviceIndex);
        lock (_midiOutGate)
        {
            if (!_midiOuts.Remove(index, out var handle)) return;
            try { MidiOutClose(handle); } catch { }
        }
    }

    /// <summary>
    /// Sends complete System Exclusive messages to one MIDI output device, for example the LCD
    /// strips on an X-Touch or a Mackie MCU. Never throws; returns false with a readable reason.
    /// </summary>
    public bool SendMidiSysEx(int deviceIndex, IReadOnlyList<byte[]> messages, out string message)
    {
        message = "";
        if (_disposed) { message = "The device hub is closed."; return false; }
        if (messages is null || messages.Count == 0) return true;
        try
        {
            var index = (uint)Math.Max(0, deviceIndex);
            IntPtr handle;
            lock (_midiOutGate)
            {
                if (!_midiOuts.TryGetValue(index, out handle))
                {
                    var result = MidiOutOpen(out handle, index, IntPtr.Zero, IntPtr.Zero, 0);
                    if (result != 0)
                    {
                        message = $"MIDI output {index} could not be opened (code {result}).";
                        return false;
                    }
                    _midiOuts[index] = handle;
                }
            }
            var headerSize = (uint)Marshal.SizeOf<MidiHeader>();
            foreach (var bytes in messages)
            {
                if (bytes is null || bytes.Length == 0) continue;
                var header = new MidiHeader
                {
                    lpData = Marshal.AllocHGlobal(bytes.Length),
                    dwBufferLength = (uint)bytes.Length,
                    dwReserved = new IntPtr[8]
                };
                try
                {
                    Marshal.Copy(bytes, 0, header.lpData, bytes.Length);
                    var prepare = MidiOutPrepareHeader(handle, ref header, headerSize);
                    if (prepare != 0)
                    {
                        message = $"MIDI SysEx prepare failed (code {prepare}).";
                        continue;
                    }
                    var sent = MidiOutLongMsg(handle, ref header, headerSize);
                    if (sent != 0)
                    {
                        message = $"MIDI SysEx send failed (code {sent}).";
                        MidiOutUnprepareHeader(handle, ref header, headerSize);
                        continue;
                    }
                    // Let the driver finish with the buffer before it is freed.
                    var spin = 0;
                    while ((header.dwFlags & 1) == 0 && spin++ < 200) Thread.Sleep(1);
                    MidiOutUnprepareHeader(handle, ref header, headerSize);
                }
                finally { Marshal.FreeHGlobal(header.lpData); }
            }
            return message.Length == 0;
        }
        catch (Exception ex)
        {
            message = $"MIDI SysEx send failed: {ex.Message}";
            return false;
        }
    }

    bool SendSerial(VenueDevice device, double value, out string message)
    {
        message = "";
        var port = OpenSerial(device, out var error);
        if (port is null) { message = error; return false; }
        var text = (device.Path ?? "").Trim();
        if (text.Length == 0) text = "{value}";
        text = text.Replace("{value}", value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("\\n", "\n", StringComparison.OrdinalIgnoreCase)
            .Replace("\\r", "\r", StringComparison.OrdinalIgnoreCase);
        port.Write(text);
        return true;
    }

    bool SendHttp(VenueDevice device, double value, out string message)
    {
        message = "";
        var path = (device.Path ?? "/").Trim();
        if (!path.StartsWith('/')) path = "/" + path;
        var url = $"http://{device.Address}:{device.Port}{path}";
        var payload = JsonSerializer.Serialize(new { value, device = device.Id, name = device.Name });
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var response = _http.PostAsync(url, content).GetAwaiter().GetResult();
        if (!response.IsSuccessStatusCode)
        {
            message = $"HTTP {device.Address} answered {(int)response.StatusCode}.";
            return false;
        }
        return true;
    }

    SerialPort? OpenSerial(VenueDevice device, out string error)
    {
        error = "";
        var name = (device.Address ?? "").Trim();
        if (name.Length == 0) { error = "No serial port chosen."; return null; }
        if (_serial.TryGetValue(name, out var existing) && existing.IsOpen) return existing;
        try
        {
            var port = new SerialPort(name, Math.Clamp(device.Baud, 300, 921600), Parity.None, 8, StopBits.One)
            {
                NewLine = "\n",
                ReadTimeout = 500
            };
            port.Open();
            _serial[name] = port;
            if (device.Listen)
            {
                var captured = device.Copy();
                port.DataReceived += (_, _) =>
                {
                    try
                    {
                        var line = port.ReadLine().Trim();
                        if (line.Length > 0) SerialLine?.Invoke(captured, line);
                    }
                    catch { }
                };
            }
            return port;
        }
        catch (Exception ex)
        {
            error = $"{name} could not be opened: {ex.Message}";
            return null;
        }
    }

    /// <summary>Binds each listening port once and starts its receive loop.</summary>
    public void EnsureListeners(IEnumerable<VenueDevice> devices)
    {
        foreach (var group in devices.Where(device => device.Enabled && device.Listen)
                     .GroupBy(device => device.Port > 0 ? device.Port : device.Protocol == ControlProtocol.ArtNet ? 6454 : 9000))
        {
            if (_listeners.ContainsKey(group.Key)) continue;
            try
            {
                var client = new UdpClient(group.Key);
                _listeners[group.Key] = client;
                _ = Task.Run(() => ReceiveLoop(client, group.Key));
                Status?.Invoke($"Listening on UDP {group.Key} for {group.First().ProtocolLabel}.");
            }
            catch (Exception ex)
            {
                Status?.Invoke($"Could not listen on UDP {group.Key}: {ex.Message}");
            }
        }
    }

    async Task ReceiveLoop(UdpClient client, int port)
    {
        while (!_disposed)
        {
            try
            {
                var packet = await client.ReceiveAsync();
                Parse(packet.Buffer, packet.RemoteEndPoint.Address.ToString(), port);
            }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { continue; }
            catch { }
        }
    }

    void Parse(byte[] data, string from, int port)
    {
        if (data.Length >= 18 && data[0] == (byte)'A' && Encoding.ASCII.GetString(data, 0, 8) == "Art-Net\0")
        {
            var opcode = (ushort)(data[8] | (data[9] << 8));
            if (opcode == 0x2100 && data.Length >= 44)
            {
                var name = Encoding.ASCII.GetString(data, 26, 18).TrimEnd('\0', ' ').Trim();
                var nodeAddress = data.Length >= 14 ? $"{data[10]}.{data[11]}.{data[12]}.{data[13]}" : from;
                var net = data.Length > 18 ? data[18] : 0;
                var sub = data.Length > 19 ? data[19] : 0;
                var outPort = data.Length > 190 ? data[190] : 0;
                var nodeUniverse = (net << 8) | ((sub & 0x0F) << 4) | (outPort & 0x0F);
                ArtNetNodeFound?.Invoke(new ArtNetNode(nodeAddress, name.Length > 0 ? name : nodeAddress, nodeUniverse));
                return;
            }
            if (opcode != 0x5000 || data.Length < 18) return;
            var universe = (data[14] << 8) | data[15];
            var length = Math.Clamp((data[16] << 8) | data[17], 1, Math.Min(512, data.Length - 18));
            var values = data.AsSpan(18, length).ToArray();
            Inbound?.Invoke(new VenueDevice { Protocol = ControlProtocol.ArtNet, Universe = universe, Address = from, Port = port },
                $"Art-Net U{universe} · {length} channels", values.Length > 0 ? values[0] : 0);
            return;
        }
        if (data.Length < 4) return;
        // OSC 1.0: a padded address, a padded type tag, then the arguments.
        var address = ReadOscString(data, 0, out var next);
        if (address.Length == 0 || next >= data.Length) return;
        var tags = ReadOscString(data, next, out next);
        double value = 0;
        if (tags.Contains('f') && next + 4 <= data.Length)
            value = System.Buffers.Binary.BinaryPrimitives.ReadSingleBigEndian(data.AsSpan(next));
        else if (tags.Contains('i') && next + 4 <= data.Length)
            value = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(next));
        Inbound?.Invoke(new VenueDevice { Protocol = ControlProtocol.Osc, Path = address, Address = from, Port = port },
            $"OSC {address} = {value:0.###}", value);
    }

    static string ReadOscString(byte[] data, int offset, out int next)
    {
        var end = offset;
        while (end < data.Length && data[end] != 0) end++;
        var text = Encoding.ASCII.GetString(data, offset, Math.Max(0, end - offset));
        next = Math.Min(data.Length, (end / 4 + 1) * 4);
        return text;
    }

    /// <summary>Every MIDI input Windows lists for this machine, in winmm order. Never throws.</summary>
    public static IReadOnlyList<MidiInputDevice> MidiInputDevices()
    {
        var devices = new List<MidiInputDevice>();
        try
        {
            var count = MidiInGetNumDevs();
            for (uint index = 0; index < count; index++)
            {
                var name = $"MIDI input {index}";
                try
                {
                    if (MidiInGetDevCaps(new UIntPtr(index), out var caps, (uint)Marshal.SizeOf<MidiInCaps>()) == 0
                        && !string.IsNullOrWhiteSpace(caps.szPname))
                        name = caps.szPname.Trim();
                }
                catch { }
                devices.Add(new MidiInputDevice((int)index, name));
            }
        }
        catch { }
        return devices;
    }

    /// <summary>Every MIDI output Windows lists for this machine, in winmm order. Never throws.</summary>
    public static IReadOnlyList<MidiOutputDevice> MidiOutputDevices()
    {
        var devices = new List<MidiOutputDevice>();
        try
        {
            var count = MidiOutGetNumDevs();
            for (uint index = 0; index < count; index++)
            {
                var name = $"MIDI output {index}";
                try
                {
                    if (MidiOutGetDevCaps(new UIntPtr(index), out var caps, (uint)Marshal.SizeOf<MidiOutCaps>()) == 0
                        && !string.IsNullOrWhiteSpace(caps.szPname))
                        name = caps.szPname.Trim();
                }
                catch { }
                devices.Add(new MidiOutputDevice((int)index, name));
            }
        }
        catch { }
        return devices;
    }

    /// <summary>Opens every MIDI input on this machine so MTC, pads and faders all work with no setup dialog.</summary>
    public bool TryOpenMidiInput(out string message) => TryOpenMidiInput(-1, out message);

    /// <summary>
    /// Opens the chosen MIDI input, or every input when <paramref name="deviceIndex"/> is -1. A device
    /// that will not open is skipped so the rest still work. Asking for the selection that is already
    /// open leaves it alone.
    /// </summary>
    public bool TryOpenMidiInput(int deviceIndex, out string message)
    {
        message = "";
        if (_disposed) { message = "The device hub is closed."; return false; }
        var selection = deviceIndex < 0 ? -1 : deviceIndex;
        if (_midiIns.Count > 0 && _midiSelection == selection) return true;
        CloseMidiInputs();
        var all = MidiInputDevices();
        var devices = selection < 0 ? all : all.Where(device => device.Index == selection).ToList();
        if (selection >= 0 && devices.Count == 0)
        {
            message = $"MIDI input {selection} is not connected.";
            return false;
        }
        if (devices.Count == 0)
        {
            message = "No MIDI input devices found.";
            return false;
        }
        _midiInProc ??= MidiInCallback;
        var opened = new List<string>();
        var errors = new List<int>();
        foreach (var device in devices)
        {
            var result = MidiInOpen(out var handle, (uint)device.Index, _midiInProc, IntPtr.Zero, 0);
            if (result != 0) { errors.Add(result); continue; }
            var started = MidiInStart(handle);
            if (started != 0)
            {
                try { MidiInClose(handle); } catch { }
                errors.Add(started);
                continue;
            }
            _midiIns[(uint)device.Index] = handle;
            opened.Add(device.Name);
        }
        if (_midiIns.Count == 0)
        {
            _midiSelection = -2;
            message = $"MIDI input{(devices.Count == 1 ? "" : "s")} could not be opened (code {(errors.Count > 0 ? errors[0] : -1)}).";
            return false;
        }
        _midiSelection = selection;
        OpenMidiInputNames = opened;
        message = opened.Count == 1
            ? $"MIDI input listening: {opened[0]}"
            : $"MIDI inputs listening: {opened.Count} ({string.Join(", ", opened)})";
        if (errors.Count > 0) message += $" · {errors.Count} could not open";
        return true;
    }

    /// <summary>Stops and closes every open MIDI input. Safe to call when none is open.</summary>
    public void CloseMidiInputs()
    {
        foreach (var handle in _midiIns.Values)
        {
            try { MidiInStop(handle); } catch { }
            try { MidiInReset(handle); } catch { }
            try { MidiInClose(handle); } catch { }
        }
        _midiIns.Clear();
        _midiSelection = -2;
        OpenMidiInputNames = [];
    }

    void MidiInCallback(IntPtr handle, uint message, IntPtr instance, IntPtr param1, IntPtr param2)
    {
        if (message != 0x3C3) return;
        var packed = (int)param1.ToInt64();
        var status = packed & 0xFF;
        var data1 = (packed >> 8) & 0xFF;
        var data2 = (packed >> 16) & 0xFF;
        MidiMessage?.Invoke(status, data1, data2);
    }

    static readonly Guid SacnCid = Guid.Parse("9a1c2f6e-4b3d-4f8a-9e21-7c5d0b1a2c34");

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var listener in _listeners.Values) { try { listener.Close(); listener.Dispose(); } catch { } }
        _listeners.Clear();
        foreach (var port in _serial.Values) { try { port.Close(); port.Dispose(); } catch { } }
        _serial.Clear();
        lock (_midiOutGate)
        {
            foreach (var handle in _midiOuts.Values) { try { MidiOutClose(handle); } catch { } }
            _midiOuts.Clear();
        }
        CloseMidiInputs();
        _udp.Dispose();
        _http.Dispose();
    }

    delegate void MidiInProc(IntPtr handle, uint message, IntPtr instance, IntPtr param1, IntPtr param2);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MidiInCaps
    {
        public ushort wMid;
        public ushort wPid;
        public uint vDriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szPname;
        public uint dwSupport;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MidiOutCaps
    {
        public ushort wMid;
        public ushort wPid;
        public uint vDriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szPname;
        public ushort wTechnology;
        public ushort wVoices;
        public ushort wNotes;
        public ushort wChannelMask;
        public uint dwSupport;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MidiHeader
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags;
        public IntPtr lpNext;
        public IntPtr reserved;
        public uint dwOffset;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public IntPtr[] dwReserved;
    }

    [DllImport("winmm.dll", EntryPoint = "midiOutGetNumDevs")]
    static extern uint MidiOutGetNumDevs();
    [DllImport("winmm.dll", EntryPoint = "midiOutGetDevCapsW", CharSet = CharSet.Unicode)]
    static extern int MidiOutGetDevCaps(UIntPtr deviceId, out MidiOutCaps caps, uint size);
    [DllImport("winmm.dll", EntryPoint = "midiOutPrepareHeader")]
    static extern int MidiOutPrepareHeader(IntPtr handle, ref MidiHeader header, uint size);
    [DllImport("winmm.dll", EntryPoint = "midiOutUnprepareHeader")]
    static extern int MidiOutUnprepareHeader(IntPtr handle, ref MidiHeader header, uint size);
    [DllImport("winmm.dll", EntryPoint = "midiOutLongMsg")]
    static extern int MidiOutLongMsg(IntPtr handle, ref MidiHeader header, uint size);
    [DllImport("winmm.dll", EntryPoint = "midiInGetNumDevs")]
    static extern uint MidiInGetNumDevs();
    [DllImport("winmm.dll", EntryPoint = "midiInGetDevCapsW", CharSet = CharSet.Unicode)]
    static extern int MidiInGetDevCaps(UIntPtr deviceId, out MidiInCaps caps, uint size);
    [DllImport("winmm.dll", EntryPoint = "midiOutOpen")]
    static extern int MidiOutOpen(out IntPtr handle, uint deviceId, IntPtr callback, IntPtr instance, uint flags);
    [DllImport("winmm.dll", EntryPoint = "midiOutShortMsg")]
    static extern int MidiOutShortMsg(IntPtr handle, uint message);
    [DllImport("winmm.dll", EntryPoint = "midiOutClose")]
    static extern int MidiOutClose(IntPtr handle);
    [DllImport("winmm.dll", EntryPoint = "midiInOpen")]
    static extern int MidiInOpen(out IntPtr handle, uint deviceId, MidiInProc callback, IntPtr instance, uint flags);
    [DllImport("winmm.dll", EntryPoint = "midiInStart")]
    static extern int MidiInStart(IntPtr handle);
    [DllImport("winmm.dll", EntryPoint = "midiInStop")]
    static extern int MidiInStop(IntPtr handle);
    [DllImport("winmm.dll", EntryPoint = "midiInReset")]
    static extern int MidiInReset(IntPtr handle);
    [DllImport("winmm.dll", EntryPoint = "midiInClose")]
    static extern int MidiInClose(IntPtr handle);
}