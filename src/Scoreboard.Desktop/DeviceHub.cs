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

    readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(2) };
    readonly UdpClient _udp = new();
    readonly Dictionary<int, UdpClient> _listeners = new();
    readonly Dictionary<string, SerialPort> _serial = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<uint, IntPtr> _midiOuts = new();
    MidiInProc? _midiInProc;
    IntPtr _midiIn;
    bool _midiInputOpen;
    int _sequence;
    bool _disposed;

    public bool MidiInputOpen => _midiInputOpen;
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
        var channel = Math.Clamp(device.Channel, 1, 16);
        var bytes = device.Profile.Equals("cc", StringComparison.OrdinalIgnoreCase)
            ? ControlPackets.MidiController(device.Controller, (int)Math.Clamp(value, 0, 127), channel)
            : ControlPackets.MidiNote(device.Note, (int)Math.Clamp(value <= 0 ? 0 : value, 0, 127), channel);
        var packed = (uint)(bytes[0] | (bytes[1] << 8) | (bytes[2] << 16));
        var sent = MidiOutShortMsg(handle, packed);
        if (sent != 0) { message = $"MIDI send failed (code {sent})."; return false; }
        return true;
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

    /// <summary>Opens the first MIDI input so MTC and inbound notes work without a setup dialog.</summary>
    public bool TryOpenMidiInput(out string message)
    {
        message = "";
        if (_midiInputOpen) return true;
        _midiInProc = MidiInCallback;
        var result = MidiInOpen(out _midiIn, 0, _midiInProc, IntPtr.Zero, 0);
        if (result != 0)
        {
            message = $"MIDI input 0 could not be opened (code {result}).";
            return false;
        }
        result = MidiInStart(_midiIn);
        if (result != 0)
        {
            MidiInClose(_midiIn);
            message = $"MIDI input could not start (code {result}).";
            return false;
        }
        _midiInputOpen = true;
        return true;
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
        foreach (var handle in _midiOuts.Values) { try { MidiOutClose(handle); } catch { } }
        _midiOuts.Clear();
        if (_midiInputOpen) { try { MidiInStop(_midiIn); MidiInReset(_midiIn); MidiInClose(_midiIn); } catch { } _midiInputOpen = false; }
        _udp.Dispose();
        _http.Dispose();
    }

    delegate void MidiInProc(IntPtr handle, uint message, IntPtr instance, IntPtr param1, IntPtr param2);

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