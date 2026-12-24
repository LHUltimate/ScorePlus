using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Scoreboard.Core;

/// <summary>
/// Native network listener for Blackmagic Design ATEM and Grass Valley switchers. It turns the
/// hardware's own program/preview/T-bar changes into switcher control ids so every hardware button
/// and lever can be learned and bound to a ScorePlus action:
/// <list type="bullet">
/// <item>ATEM (UDP 9910): <c>atem:prog:&lt;n&gt;</c>, <c>atem:prev:&lt;n&gt;</c>, <c>atem:tbar</c> (0..1),
/// <c>atem:key:&lt;me&gt;:&lt;keyer&gt;</c>, <c>atem:dsk:&lt;n&gt;</c>, <c>atem:ftb</c> (or <c>atem:ftb:&lt;me&gt;</c>),
/// <c>atem:trpreview:&lt;me&gt;</c> and <c>atem:intransition:&lt;me&gt;</c> from the switcher's key,
/// downstream-key, fade-to-black and transition-preview state blocks.</item>
/// <item>Grass Valley GVG-100 editor protocol (TCP 12345): <c>gv:prog:&lt;n&gt;</c>, <c>gv:prev:&lt;n&gt;</c>
/// and <c>gv:tbar</c> (0..1) from status-update frames when the switcher sends them.</item>
/// </list>
/// The class never throws out of Start or its background loops, retries a missing device quietly
/// and stops cleanly. It is safe to call Stop/Dispose repeatedly.
/// </summary>
public sealed class SwitcherNativeNetwork : IDisposable
{
    public const int DefaultAtemPort = 9910;
    public const int DefaultGrassValleyPort = 12345;
    public const int DefaultKFramePort = 5000;

    readonly SwitcherNativeDevice _device;
    readonly string _host;
    readonly int _port;
    readonly object _gate = new();
    readonly object _sendGate = new();
    readonly KFrameState _kframeState = new();
    NetworkStream? _kframeStream;
    ushort _kframeMessageId = 0x1000;
    volatile bool _kframeReady;
    readonly Dictionary<int, (string Long, string Short)> _inputNames = new();
    readonly HashSet<int> _sentNames = new();
    CancellationTokenSource? _cancel;
    Task? _worker;
    volatile bool _disposed;
    volatile bool _connected;
    volatile string _status = "Not started.";

    /// <summary>Raised on a background thread with a control id and a 0..1 value.</summary>
    public event Action<string, double>? Control;

    public SwitcherNativeNetwork(SwitcherNativeDevice device, string host, int port)
    {
        _device = Enum.IsDefined(device) ? device : SwitcherNativeDevice.None;
        _host = (host ?? "").Trim();
        _port = port is > 0 and <= 65535
            ? port
            : device == SwitcherNativeDevice.BlackmagicAtem ? DefaultAtemPort
            : device == SwitcherNativeDevice.GrassValley ? DefaultGrassValleyPort
            : device == SwitcherNativeDevice.KFrame ? DefaultKFramePort : 0;
    }

    public bool IsConnected => _connected;

    public string Status => _status;

    /// <summary>Source names, macro names, bus and keyer sources read from a connected K-Frame.</summary>
    public KFrameState KFrameState => _kframeState;

    /// <summary>Sends a K-Frame crosspoint (source to a bus/keyer such as PGM-A or ME1-K2).</summary>
    public string SendKFrameCrosspoint(string bus, int source)
    {
        if (!KFrameCpl.TryParseCrosspointTarget(bus, out _, out _)) return $"K-Frame: unknown bus '{bus}'.";
        if (source is < 1 or > 809) return "K-Frame: source must be 1-809.";
        return SendKFrame(id => KFrameCpl.BuildCrosspoint(id, bus, source),
            $"K-Frame crosspoint {(bus.Length == 0 ? "PGM-A" : bus.Trim().ToUpperInvariant())} → {source}");
    }

    /// <summary>Sends a K-Frame CUT or AUTO transition to PGM, an M/E or a keyer.</summary>
    public string SendKFrameTransition(string target, bool auto)
    {
        if (!KFrameCpl.TryParseTransitionTarget(target, out _)) return $"K-Frame: unknown transition target '{target}'.";
        return SendKFrame(id => KFrameCpl.BuildTransition(id, target, auto),
            $"K-Frame {(auto ? "AUTO" : "CUT")} {(target.Length == 0 ? "PGM" : target.Trim().ToUpperInvariant())}");
    }

    public string SendKFrameMacro(int macro, bool stop = false)
    {
        if (macro is < 1 or > 999) return "K-Frame: macro must be 1-999.";
        return SendKFrame(id => KFrameCpl.BuildMacroPlay(id, macro, stop),
            $"K-Frame macro {macro} {(stop ? "stop" : "play")}");
    }

    public string SendKFrameMacroStopAll() =>
        SendKFrame(KFrameCpl.BuildMacroStopAll, "K-Frame macros stopped");

    public string SendKFrameAux(int aux, int source, int transition = 0)
    {
        if (aux is < 1 or > 96) return "K-Frame: AUX must be 1-96.";
        if (source is < 1 or > 850) return "K-Frame: AUX source must be 1-850.";
        return SendKFrame(id => KFrameCpl.BuildAuxRoute(id, aux, source, transition),
            $"K-Frame AUX {aux} → {source}");
    }

    public string SendKFrameEMem(int register)
    {
        if (register is < 0 or > 999) return "K-Frame: E-MEM register must be 0-999.";
        return SendKFrame(id => KFrameCpl.BuildEMemRecall(id, register), $"K-Frame E-MEM {register}");
    }

    public string SendKFramePanelMem(int register)
    {
        if (register is < 1 or > 99) return "K-Frame: panel memory register must be 1-99.";
        return SendKFrame(id => KFrameCpl.BuildPanelMemRecall(id, register), $"K-Frame panel memory {register}");
    }

    string SendKFrame(Func<ushort, byte[]> build, string success)
    {
        if (_device != SwitcherNativeDevice.KFrame) return "Native device is not K-Frame.";
        if (!_kframeReady) return "K-Frame is not connected.";
        try
        {
            lock (_sendGate)
            {
                var stream = _kframeStream;
                if (stream is null) return "K-Frame is not connected.";
                var msgId = ++_kframeMessageId;
                // CPL commands carry a 4-byte UDP DATA header; on TCP the session wraps the body only.
                var packet = build(msgId);
                var session = KFrameCpl.BuildSessionFrame(packet.AsSpan(4).ToArray());
                stream.Write(session, 0, session.Length);
            }
            return success;
        }
        catch (Exception ex)
        {
            _status = $"Native K-Frame: send failed ({ex.Message}).";
            return $"K-Frame send failed: {ex.Message}";
        }
    }

    /// <summary>Sets the ATEM source name (long and short) for one input, for example from a binding's
    /// LED label. Stored and sent as soon as the session is ready, and sent again after a reconnect.</summary>
    public void SetInputName(int source, string longName, string shortName)
    {
        if (_device != SwitcherNativeDevice.BlackmagicAtem || source is < 1 or > 20) return;
        lock (_gate)
        {
            _inputNames[source] = (SwitcherLabels.AtemName(longName), SwitcherLabels.AtemShortName(shortName));
            _sentNames.Remove(source);
        }
    }

    /// <summary>The ATEM CInL command block that names one input: long name 20 bytes, short name 4 bytes.</summary>
    public static byte[] AtemInputNameBlock(int source, string longName, string shortName)
    {
        const int bodyLength = 32;
        var block = new byte[8 + bodyLength];
        block[0] = (byte)(block.Length >> 8);
        block[1] = (byte)block.Length;
        Encoding.ASCII.GetBytes("CInL", 0, 4, block, 4);
        const int body = 8;
        block[body] = 0x03; // set the long name and the short name
        block[body + 2] = (byte)(source >> 8);
        block[body + 3] = (byte)source;
        var longBytes = Encoding.ASCII.GetBytes(SwitcherLabels.AtemName(longName));
        Array.Copy(longBytes, 0, block, body + 4, Math.Min(20, longBytes.Length));
        var shortBytes = Encoding.ASCII.GetBytes(SwitcherLabels.AtemShortName(shortName));
        Array.Copy(shortBytes, 0, block, body + 24, Math.Min(4, shortBytes.Length));
        return block;
    }

    /// <summary>Starts the background connect/listen loop and returns a one-line connection summary.</summary>
    public string Start()
    {
        if (_disposed) return _status = "Native network is closed.";
        if (_device == SwitcherNativeDevice.None)
        {
            _status = "Native network: not chosen.";
            return _status;
        }
        if (_host.Length == 0)
        {
            _status = $"Native network ({DeviceLabel()}): no host address set.";
            return _status;
        }
        if (_worker is not null) return _status;
        lock (_gate)
        {
            if (_worker is not null) return _status;
            _cancel = new CancellationTokenSource();
            var token = _cancel.Token;
            _status = $"Connecting to {DeviceLabel()} at {_host}:{_port}…";
            _worker = Task.Run(() => Run(token), CancellationToken.None);
        }
        return _status;
    }

    public void Stop()
    {
        CancellationTokenSource? cancel;
        Task? worker;
        lock (_gate)
        {
            cancel = _cancel;
            worker = _worker;
            _cancel = null;
            _worker = null;
        }
        try { cancel?.Cancel(); } catch { }
        // The socket receive loops use short timeouts, so the worker ends on its own; never block
        // the caller (the UI thread) for long waiting for it.
        try { worker?.Wait(400); } catch { }
        try { cancel?.Dispose(); } catch { }
        _connected = false;
        if (_device != SwitcherNativeDevice.None)
            _status = $"Native network ({DeviceLabel()}) stopped.";
    }

    string DeviceLabel() => _device switch
    {
        SwitcherNativeDevice.BlackmagicAtem => "Blackmagic ATEM",
        SwitcherNativeDevice.GrassValley => "Grass Valley GVG-100",
        SwitcherNativeDevice.KFrame => "Grass Valley K-Frame (CPL)",
        _ => "none"
    };

    void Run(CancellationToken cancel)
    {
        try
        {
            if (_device == SwitcherNativeDevice.BlackmagicAtem) RunAtem(cancel);
            else if (_device == SwitcherNativeDevice.GrassValley) RunGrassValley(cancel);
            else if (_device == SwitcherNativeDevice.KFrame) RunKFrame(cancel);
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
            _status = $"Native network ({DeviceLabel()}) stopped: {ex.Message}";
        }
        finally { _connected = false; }
    }

    void Raise(string controlId, double value)
    {
        if (_disposed) return;
        try { Control?.Invoke(controlId, value); } catch { }
    }

    // ---------------------------------------------------------------------------------------------
    // Blackmagic Design ATEM (UDP 9910)
    // ---------------------------------------------------------------------------------------------

    // Exact client hello used by ATEM Software Control panels: flag 0x02 (new session), length 20,
    // temporary session 0x53AB, payload status 0x01.
    static readonly byte[] AtemHello =
    [
        0x10, 0x14, 0x53, 0xAB, 0x00, 0x00, 0x00, 0x00, 0x00, 0x3A, 0x00, 0x00,
        0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00
    ];

    void RunAtem(CancellationToken cancel)
    {
        IPEndPoint remote;
        try
        {
            var addresses = Dns.GetHostAddresses(_host);
            var address = addresses.FirstOrDefault(item => item.AddressFamily == AddressFamily.InterNetwork)
                ?? addresses.FirstOrDefault();
            if (address is null)
            {
                _status = $"Native ATEM: '{_host}' did not resolve.";
                return;
            }
            remote = new IPEndPoint(address, _port);
        }
        catch (Exception ex)
        {
            _status = $"Native ATEM: host '{_host}' is not valid ({ex.Message}).";
            return;
        }

        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.ReceiveTimeout = 250;
        socket.SendTimeout = 1000;
        try { socket.Connect(remote); }
        catch (Exception ex)
        {
            _status = $"Native ATEM: could not open UDP to {_host}:{_port} ({ex.Message}).";
            return;
        }

        var buffer = new byte[2048];
        var session = (ushort)0;
        var established = false;
        var initializing = true;
        var lastKeepAlive = DateTime.MinValue;
        var lastReceive = DateTime.UtcNow;
        var helloBackoff = TimeSpan.Zero;
        var nextHello = DateTime.UtcNow;
        var lastProgram = -1;
        var lastPreview = -1;
        var lastTbar = -1.0;
        // Extra ATEM state blocks are ToClient pushes of settled state, not button events, so a
        // press is detected as a change from the previous value. The initial state dump fills
        // these trackers without raising anything.
        var lastKeys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var lastDsk = new Dictionary<int, int>();
        var lastFtb = new Dictionary<int, int>();
        var lastTrPreview = new Dictionary<int, int>();
        var lastInTransition = new Dictionary<int, int>();
        var packetCounter = (ushort)0;

        while (!cancel.IsCancellationRequested && !_disposed)
        {
            var now = DateTime.UtcNow;
            if (!established && now >= nextHello)
            {
                try
                {
                    socket.Send(AtemHello);
                    _status = $"Native ATEM: waiting for {_host}:{_port} to answer…";
                }
                catch (Exception ex)
                {
                    _status = $"Native ATEM: send failed ({ex.Message}).";
                    nextHello = now.AddSeconds(2);
                    continue;
                }
                // Retry once a second while we have never heard the switcher, then back off.
                var unanswered = now - lastReceive;
                helloBackoff = unanswered < TimeSpan.FromSeconds(5) ? TimeSpan.FromSeconds(1)
                    : unanswered < TimeSpan.FromSeconds(15) ? TimeSpan.FromSeconds(2)
                    : unanswered < TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(4) : TimeSpan.FromSeconds(8);
                nextHello = now + helloBackoff;
            }
            else if (established && now - lastKeepAlive > TimeSpan.FromSeconds(1))
            {
                // An empty reliable packet keeps the switcher's five-second session timer alive.
                try { socket.Send(BuildAtemPacket(0x01, session, 0, 0, ++packetCounter, [])); } catch { }
                lastKeepAlive = now;
            }
            if (established && !initializing)
            {
                // Send the LED labels that became input source names since the last pass. The
                // names are kept for the whole session so a reconnect sends them again.
                var pending = new List<(int Source, string Long, string Short)>();
                lock (_gate)
                {
                    foreach (var (source, name) in _inputNames)
                        if (!_sentNames.Contains(source)) pending.Add((source, name.Long, name.Short));
                }
                foreach (var (source, longName, shortName) in pending)
                {
                    try
                    {
                        socket.Send(BuildAtemPacket(0x01, session, 0, 0, ++packetCounter,
                            AtemInputNameBlock(source, longName, shortName)));
                        lock (_gate) _sentNames.Add(source);
                    }
                    catch { break; }
                }
            }

            int received;
            try
            {
                received = socket.Receive(buffer);
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut
                || ex.SocketErrorCode == SocketError.WouldBlock)
            {
                if (established && now - lastReceive > TimeSpan.FromSeconds(5))
                {
                    established = false;
                    _connected = false;
                    session = 0;
                    nextHello = now;
                    _status = $"Native ATEM: no packets from {_host}:{_port}; reconnecting…";
                }
                continue;
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
            {
                // ICMP port unreachable on a connected UDP socket: nothing listens on that port.
                _status = $"Native ATEM: nothing listens on UDP {_port} at {_host}.";
                nextHello = now.AddSeconds(2);
                established = false;
                _connected = false;
                Thread.Sleep(200);
                continue;
            }
            catch (Exception) when (!cancel.IsCancellationRequested && !_disposed)
            {
                Thread.Sleep(200);
                continue;
            }
            if (received < 12) continue;
            lastReceive = now;

            var flags = buffer[0] >> 3;
            var lengthRaw = ((buffer[0] & 0x1F) << 8) | buffer[1];
            var packetLength = lengthRaw & 0x07FF;
            if (packetLength < 12 || packetLength > received) continue;
            var fromSession = (ushort)((buffer[2] << 8) | buffer[3]);
            var remotePacketId = (ushort)((buffer[10] << 8) | buffer[11]);

            if ((flags & 0x02) != 0)
            {
                // Switcher hello: payload byte 12 is 0x02 when accepted, 0x03 when all slots are full.
                var answer = packetLength > 12 ? buffer[12] : (byte)0x02;
                if (answer == 0x03 || answer == 0x04)
                {
                    _status = answer == 0x03
                        ? "Native ATEM: the switcher has no free control slot; retrying…"
                        : "Native ATEM: the switcher is restarting; retrying…";
                    established = false;
                    _connected = false;
                    nextHello = now.AddSeconds(5);
                    continue;
                }
                session = fromSession;
                established = true;
                _connected = true;
                initializing = true;
                lock (_gate) _sentNames.Clear();
                lastProgram = -1;
                lastPreview = -1;
                lastTbar = -1;
                lastKeys.Clear();
                lastDsk.Clear();
                lastFtb.Clear();
                lastTrPreview.Clear();
                lastInTransition.Clear();
                _status = $"Native ATEM connected at {_host}:{_port}";
                // Acknowledge the hello's packet id so the state dump starts at the next id.
                SendAck(socket, session, remotePacketId);
                continue;
            }

            if (session != 0 && fromSession != session && !initializing) continue;

            // Acknowledge every reliable datagram from the switcher, including repeats.
            if ((flags & 0x01) != 0 || packetLength > 12)
            {
                if ((flags & 0x10) == 0)
                    SendAck(socket, session, remotePacketId);
            }

            // Parse command blocks (8-byte header: length, pad, four ASCII letters).
            var offset = 12;
            while (offset + 8 <= packetLength)
            {
                var blockLength = (buffer[offset] << 8) | buffer[offset + 1];
                if (blockLength < 8 || offset + blockLength > packetLength) break;
                var name = Encoding.ASCII.GetString(buffer, offset + 4, 4);
                var bodyOffset = offset + 8;
                var bodyLength = blockLength - 8;
                switch (name)
                {
                    case "PrgI":
                    case "CPgI":
                        if (bodyLength >= 4)
                        {
                            var source = (buffer[bodyOffset + 2] << 8) | buffer[bodyOffset + 3];
                            if (initializing) lastProgram = source;
                            else if (source != lastProgram)
                            {
                                lastProgram = source;
                                Raise("atem:prog:" + source, 1);
                            }
                        }
                        break;
                    case "PrvI":
                    case "CPvI":
                        if (bodyLength >= 4)
                        {
                            var source = (buffer[bodyOffset + 2] << 8) | buffer[bodyOffset + 3];
                            if (initializing) lastPreview = source;
                            else if (source != lastPreview)
                            {
                                lastPreview = source;
                                Raise("atem:prev:" + source, 1);
                            }
                        }
                        break;
                    case "TrPs":
                        if (bodyLength >= 3)
                        {
                            var meIndex = buffer[bodyOffset];
                            var inTransition = buffer[bodyOffset + 1] != 0 ? 1 : 0;
                            if (initializing) lastInTransition[meIndex] = inTransition;
                            else if (!lastInTransition.TryGetValue(meIndex, out var previousTransition)
                                || previousTransition != inTransition)
                            {
                                lastInTransition[meIndex] = inTransition;
                                Raise($"atem:intransition:{meIndex + 1}", inTransition);
                            }
                        }
                        if (bodyLength >= 6)
                        {
                            var position = (buffer[bodyOffset + 4] << 8) | buffer[bodyOffset + 5];
                            var value = Math.Clamp(position / 10000.0, 0, 1);
                            if (initializing) lastTbar = value;
                            else if (Math.Abs(value - lastTbar) > 0.0005)
                            {
                                lastTbar = value;
                                Raise("atem:tbar", value);
                            }
                        }
                        break;
                    case "KeOn":
                        if (bodyLength >= 4)
                        {
                            // body: M/E index, keyer index, on-air bool, pad.
                            var id = $"atem:key:{buffer[bodyOffset] + 1}:{buffer[bodyOffset + 1] + 1}";
                            var onAir = buffer[bodyOffset + 2] != 0 ? 1 : 0;
                            if (initializing) lastKeys[id] = onAir;
                            else if (!lastKeys.TryGetValue(id, out var previousKey) || previousKey != onAir)
                            {
                                lastKeys[id] = onAir;
                                Raise(id, onAir);
                            }
                        }
                        break;
                    case "DskS":
                        if (bodyLength >= 8)
                        {
                            // body: DSK index, on-air bool, in-transition, is-auto, towards/remaining.
                            var index = buffer[bodyOffset];
                            var onAir = buffer[bodyOffset + 1] != 0 ? 1 : 0;
                            if (initializing) lastDsk[index] = onAir;
                            else if (!lastDsk.TryGetValue(index, out var previousDsk) || previousDsk != onAir)
                            {
                                lastDsk[index] = onAir;
                                Raise($"atem:dsk:{index + 1}", onAir);
                            }
                        }
                        break;
                    case "FtbS":
                        if (bodyLength >= 4)
                        {
                            // body: M/E index, fully-black bool, in-transition, remaining frames.
                            var meIndex = buffer[bodyOffset];
                            var black = buffer[bodyOffset + 1] != 0 ? 1 : 0;
                            if (initializing) lastFtb[meIndex] = black;
                            else if (!lastFtb.TryGetValue(meIndex, out var previousFtb) || previousFtb != black)
                            {
                                lastFtb[meIndex] = black;
                                Raise(meIndex == 0 ? "atem:ftb" : $"atem:ftb:{meIndex + 1}", black);
                            }
                        }
                        break;
                    case "TrPr":
                        if (bodyLength >= 4)
                        {
                            // body: M/E index, preview-transition bool, pad.
                            var meIndex = buffer[bodyOffset];
                            var preview = buffer[bodyOffset + 1] != 0 ? 1 : 0;
                            if (initializing) lastTrPreview[meIndex] = preview;
                            else if (!lastTrPreview.TryGetValue(meIndex, out var previousPreview)
                                || previousPreview != preview)
                            {
                                lastTrPreview[meIndex] = preview;
                                Raise($"atem:trpreview:{meIndex + 1}", preview);
                            }
                        }
                        break;
                    case "InCm":
                        if (initializing)
                        {
                            initializing = false;
                            _status = $"Native ATEM connected at {_host}:{_port} · listening for panel changes";
                        }
                        break;
                }
                offset += blockLength;
            }
        }
    }

    static void SendAck(Socket socket, ushort session, ushort ackedPacketId)
    {
        if (session == 0) return;
        try
        {
            // AckReply flag 0x10, length 12, session, acked id in bytes 4-5.
            var ack = new byte[12];
            ack[0] = 0x80;
            ack[1] = 0x0C;
            ack[2] = (byte)(session >> 8);
            ack[3] = (byte)session;
            ack[4] = (byte)(ackedPacketId >> 8);
            ack[5] = (byte)ackedPacketId;
            socket.Send(ack);
        }
        catch { }
    }

    static byte[] BuildAtemPacket(byte flagBits, ushort session, ushort ackedId, ushort retransmitId,
        ushort packetId, byte[] payload)
    {
        var length = 12 + payload.Length;
        var packet = new byte[length];
        var flagsAndLength = ((flagBits & 0x1F) << 11) | (length & 0x07FF);
        packet[0] = (byte)(flagsAndLength >> 8);
        packet[1] = (byte)flagsAndLength;
        packet[2] = (byte)(session >> 8);
        packet[3] = (byte)session;
        packet[4] = (byte)(ackedId >> 8);
        packet[5] = (byte)ackedId;
        packet[6] = (byte)(retransmitId >> 8);
        packet[7] = (byte)retransmitId;
        packet[10] = (byte)(packetId >> 8);
        packet[11] = (byte)packetId;
        Buffer.BlockCopy(payload, 0, packet, 12, payload.Length);
        return packet;
    }

    // ---------------------------------------------------------------------------------------------
    // Grass Valley GVG-100 editor protocol over TCP (default 12345)
    // ---------------------------------------------------------------------------------------------

    void RunGrassValley(CancellationToken cancel)
    {
        var retryDelay = TimeSpan.FromSeconds(2);
        while (!cancel.IsCancellationRequested && !_disposed)
        {
            using var client = new TcpClient();
            try
            {
                _status = $"Native Grass Valley GVG-100: connecting to {_host}:{_port}…";
                var connect = client.ConnectAsync(_host, _port, cancel).AsTask();
                try { connect.Wait(TimeSpan.FromSeconds(4), cancel); }
                catch (AggregateException ex) { throw ex.InnerException ?? ex; }
                if (!client.Connected) throw new SocketException((int)SocketError.TimedOut);
                client.NoDelay = true;
                client.ReceiveTimeout = 250;
                var stream = client.GetStream();
                // GVG-100 devices expect the address byte 0x30 after a break/start; on TCP the port
                // usually wakes on the first valid frame, so also poll the two crosspoint reads.
                try { stream.WriteByte(0x30); } catch { }
                // Enable Field Mode status updates (bit 1): the switcher then sends 09 EE frames
                // with program/preset, lever and fade-to-black state. Best effort: a switcher that
                // does not take this command simply keeps the crosspoint polling below.
                try
                {
                    var enableStatus = new byte[] { 0x03, 0x01, 0xED, 0x02 };
                    stream.Write(enableStatus, 0, enableStatus.Length);
                }
                catch { }
                _connected = true;
                _status = $"Native Grass Valley GVG-100 connected at {_host}:{_port}";
                retryDelay = TimeSpan.FromSeconds(2);

                var buffer = new List<byte>(256);
                var lastProgram = -1;
                var lastPreview = -1;
                var lastTbar = -1.0;
                var nextPoll = DateTime.UtcNow;
                var chunk = new byte[512];

                while (!cancel.IsCancellationRequested && !_disposed && client.Connected)
                {
                    var now = DateTime.UtcNow;
                    if (now >= nextPoll)
                    {
                        // Read program background (C1 / 0x41) and preset background (C2 / 0x42),
                        // M/E 1 effects address 0x01. The switcher answers in write-command form.
                        try
                        {
                            var readProgram = new byte[] { 0x02, 0x01, 0x41 };
                            var readPreset = new byte[] { 0x02, 0x01, 0x42 };
                            stream.Write(readProgram, 0, readProgram.Length);
                            stream.Write(readPreset, 0, readPreset.Length);
                        }
                        catch { break; }
                        nextPoll = now.AddMilliseconds(250);
                    }

                    int read;
                    try { read = stream.Read(chunk, 0, chunk.Length); }
                    catch (IOException ex) when (ex.InnerException is SocketException se
                        && se.SocketErrorCode == SocketError.TimedOut)
                    {
                        continue;
                    }
                    catch (IOException) { break; }
                    if (read <= 0) break;
                    for (var i = 0; i < read; i++) buffer.Add(chunk[i]);
                    ParseGrassValley(buffer, ref lastProgram, ref lastPreview, ref lastTbar);
                }
            }
            catch (OperationCanceledException) { break; }
            catch (SocketException ex)
            {
                _status = $"Native Grass Valley GVG-100: {_host}:{_port} not reachable ({ex.SocketErrorCode}); retrying…";
            }
            catch (Exception ex)
            {
                _status = $"Native Grass Valley GVG-100: {_host}:{_port} stopped ({ex.Message}); retrying…";
            }
            finally { _connected = false; }
            if (cancel.IsCancellationRequested || _disposed) break;
            try { Task.Delay(retryDelay, cancel).Wait(cancel); } catch { break; }
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Grass Valley K-Frame / X-Frame / XP-Frame over CPL on TCP 5000 (V16+/V18 session)
    // ---------------------------------------------------------------------------------------------

    void RunKFrame(CancellationToken cancel)
    {
        var retryDelay = TimeSpan.FromSeconds(2);
        while (!cancel.IsCancellationRequested && !_disposed)
        {
            using var client = new TcpClient();
            NetworkStream? stream = null;
            try
            {
                _status = $"Native K-Frame: connecting to {_host}:{_port}…";
                var connect = client.ConnectAsync(_host, _port, cancel).AsTask();
                try { connect.Wait(TimeSpan.FromSeconds(4), cancel); }
                catch (AggregateException ex) { throw ex.InnerException ?? ex; }
                if (!client.Connected) throw new SocketException((int)SocketError.TimedOut);
                client.NoDelay = true;
                client.ReceiveTimeout = 250;
                stream = client.GetStream();
                lock (_sendGate) _kframeStream = stream;

                // The K-Frame Menu waits about 1 s after TCP connect before AUTH seq 1.
                if (cancel.WaitHandle.WaitOne(1000)) break;
                WriteKFrame(stream, KFrameCpl.BuildAuthPayload(1, "ScorePlus"));
                if (!WaitForKFrameAuth(stream, cancel))
                    throw new IOException("no framed AUTH reply within 3 s");
                if (cancel.WaitHandle.WaitOne(500)) break;
                WriteKFrame(stream, KFrameCpl.BuildAuthPayload(3, "ScorePlus"));
                if (cancel.WaitHandle.WaitOne(500)) break;

                _status = $"Native K-Frame: registering with {_host}:{_port}…";
                WriteKFrame(stream, KFrameCpl.BuildSubscribePayload(0x0005,
                    HexBytes("0000000300010002000000"), HexBytes("11e5000022000000")));
                Thread.Sleep(100);
                WriteKFrame(stream, KFrameCpl.BuildSubscribePayload(0x0002,
                    HexBytes("00010003000300000000"), HexBytes("11a1000062000000")));
                Thread.Sleep(100);
                WriteKFrame(stream, KFrameCpl.BuildSubscribePayload(0x0002,
                    HexBytes("00000003000100000000"), HexBytes("11a5000062000000")));
                Thread.Sleep(100);
                WriteKFrame(stream, KFrameCpl.BuildSubscribePayload(0x0005,
                    HexBytes("00010003000300000000"), HexBytes("11e5000022000000")));
                Thread.Sleep(100);

                // Frame info subscriptions (sub id 0x01fe) and suite 1 selection.
                WriteKFrame(stream, KFrameCpl.BuildSubscribePayload(0x01FE,
                    HexBytes("00010004000200000000"), HexBytes("000800010100000f")));
                Thread.Sleep(100);
                WriteKFrame(stream, KFrameCpl.BuildSubscribePayload(0x01FE,
                    HexBytes("00020004000200000000"), HexBytes("0008000101000001")));
                WriteKFrame(stream, HexBytes("017c000200060000000c0000001417960200010000070000000a"));
                Thread.Sleep(100);
                WriteKFrame(stream, HexBytes("07a700020005000000090000001004b600000100000700"));

                // Macro catalog and macro status subscriptions over TCP.
                WriteKFrame(stream, KFrameCpl.BuildSubscribePayload(0x0208,
                    HexBytes("00010004000200000000"), HexBytes("0023000177000000")));
                WriteKFrame(stream, KFrameCpl.BuildSubscribePayload(0x0234,
                    HexBytes("00010004000200000000"), HexBytes("002f000077000000")));
                Thread.Sleep(200);
                if (cancel.IsCancellationRequested || _disposed) break;

                _kframeReady = true;
                _connected = true;
                _status = $"Native K-Frame connected at {_host}:{_port}";
                retryDelay = TimeSpan.FromSeconds(2);

                // Source name, AUX and M/E subscriptions are paced at 50 ms so the frame's
                // CPL scheduler is not overflowed; they are sent while the read loop runs.
                var queue = new Queue<byte[]>();
                ushort sequence = 1;
                ushort subId = 0x0100;
                queue.Enqueue(KFrameCpl.BuildSourceDefSubscription(sequence++));
                queue.Enqueue(KFrameCpl.BuildSourceNameSubscription(sequence++));
                for (var bus = 0; bus < 96; bus++)
                    queue.Enqueue(KFrameCpl.BuildAuxSubscription(sequence++, subId++, bus));
                for (var busCode = 0; busCode <= 3; busCode++)
                    for (var me = 0; me <= 4; me++)
                        queue.Enqueue(KFrameCpl.BuildMeBusSubscription(sequence++, subId++, (busCode << 4) | me));
                for (var key = 0; key < 6; key++)
                    for (var me = 0; me < 5; me++)
                        queue.Enqueue(KFrameCpl.BuildKeyerSubscription(sequence++, subId++, 0x08000000u + (uint)((key << 4) | me)));

                var sessionBuffer = Array.Empty<byte>();
                var chunk = new byte[4096];
                var nextSubscription = DateTime.UtcNow;
                var nextHeartbeat = DateTime.UtcNow.AddSeconds(8);
                var lastData = DateTime.UtcNow;
                while (!cancel.IsCancellationRequested && !_disposed && client.Connected)
                {
                    var now = DateTime.UtcNow;
                    if (queue.Count > 0 && now >= nextSubscription)
                    {
                        var packet = queue.Dequeue();
                        // DATA subscribe packets carry a 4-byte UDP header; TCP wraps the body.
                        WriteKFrame(stream, packet.AsSpan(4).ToArray());
                        nextSubscription = now.AddMilliseconds(50);
                    }
                    else if (now >= nextHeartbeat)
                    {
                        WriteKFrame(stream, KFrameCpl.BuildSubscribePayload(0x01FE,
                            HexBytes("00020004000200000000"), HexBytes("0008000101000001")));
                        nextHeartbeat = now.AddSeconds(8);
                    }
                    if (now - lastData > TimeSpan.FromSeconds(30))
                        throw new IOException("no data from frame for 30 s");

                    int read;
                    try { read = stream.Read(chunk, 0, chunk.Length); }
                    catch (IOException ex) when (ex.InnerException is SocketException se
                        && se.SocketErrorCode == SocketError.TimedOut)
                    {
                        continue;
                    }
                    catch (IOException) { break; }
                    if (read <= 0) break;
                    lastData = DateTime.UtcNow;
                    var merged = new byte[sessionBuffer.Length + read];
                    Buffer.BlockCopy(sessionBuffer, 0, merged, 0, sessionBuffer.Length);
                    Buffer.BlockCopy(chunk, 0, merged, sessionBuffer.Length, read);
                    sessionBuffer = merged;
                    foreach (var frame in KFrameCpl.ReadSessionFrames(ref sessionBuffer))
                    {
                        foreach (var change in KFrameCpl.ParsePayload(frame, _kframeState))
                            Raise(change.ControlId, change.Value);
                    }
                }
            }
            catch (OperationCanceledException) { break; }
            catch (SocketException ex)
            {
                _status = $"Native K-Frame: {_host}:{_port} not reachable ({ex.SocketErrorCode}); retrying…";
            }
            catch (Exception ex)
            {
                _status = $"Native K-Frame: {_host}:{_port} stopped ({ex.Message}); retrying…";
            }
            finally
            {
                _kframeReady = false;
                _connected = false;
                lock (_sendGate)
                {
                    if (ReferenceEquals(_kframeStream, stream)) _kframeStream = null;
                }
            }
            if (cancel.IsCancellationRequested || _disposed) break;
            try { Task.Delay(retryDelay, cancel).Wait(cancel); } catch { break; }
        }
    }

    void WriteKFrame(NetworkStream stream, byte[] payload)
    {
        lock (_sendGate)
        {
            var frame = KFrameCpl.BuildSessionFrame(payload);
            stream.Write(frame, 0, frame.Length);
        }
    }

    static bool WaitForKFrameAuth(NetworkStream stream, CancellationToken cancel)
    {
        var deadline = DateTime.UtcNow.AddSeconds(3);
        var buffer = Array.Empty<byte>();
        var chunk = new byte[2048];
        while (DateTime.UtcNow < deadline && !cancel.IsCancellationRequested)
        {
            try
            {
                var read = stream.Read(chunk, 0, chunk.Length);
                if (read <= 0) return false;
                var merged = new byte[buffer.Length + read];
                Buffer.BlockCopy(buffer, 0, merged, 0, buffer.Length);
                Buffer.BlockCopy(chunk, 0, merged, buffer.Length, read);
                buffer = merged;
                if (KFrameCpl.ReadSessionFrames(ref buffer).Count > 0) return true;
            }
            catch (IOException ex) when (ex.InnerException is SocketException se
                && se.SocketErrorCode == SocketError.TimedOut)
            {
                continue;
            }
            catch (IOException) { return false; }
        }
        return false;
    }

    static byte[] HexBytes(string hex)
    {
        var bytes = new byte[hex.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
            bytes[i] = byte.Parse(hex.AsSpan(i * 2, 2), System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture);
        return bytes;
    }

    /// <summary>
    /// Consumes GVG-100 frames: a byte count (1..127) followed by that many bytes. A write/read
    /// answer is byte count 3, effects address, C1 (program) or C2 (preset), then the crosspoint.
    /// A status-update frame is byte count 9, effects address, 0xEE, then seven status bytes
    /// (d0..d6). Status decoding is conservative and has not been tested on hardware.
    /// </summary>
    void ParseGrassValley(List<byte> buffer, ref int lastProgram, ref int lastPreview, ref double lastTbar)
    {
        while (buffer.Count > 0)
        {
            var count = buffer[0];
            if (count == 0 || count > 127)
            {
                buffer.RemoveAt(0);
                continue;
            }
            if (buffer.Count < count + 1) return;
            var effects = buffer[1];
            var command = buffer[2];
            if (count == 9 && command == 0xEE)
            {
                // Status update: bytes 3..9 are d0..d6. d0 holds two BCD crosspoints: the high
                // nibble is program and the low nibble is preset (0 = none, ignore it).
                var d0 = buffer[3];
                var program = (d0 >> 4) & 0x0F;
                var preset = d0 & 0x0F;
                if (program is >= 1 and <= 9 && program != lastProgram)
                {
                    lastProgram = program;
                    Raise("gv:prog:" + program, 1);
                }
                if (preset is >= 1 and <= 9 && preset != lastPreview)
                {
                    lastPreview = preset;
                    Raise("gv:prev:" + preset, 1);
                }
                // d2/d3 carry the 12-bit effects lever (d2 is the top 8 bits, the high nibble of
                // d3 the low 4). Map 0..4095 to 0..1 and report movement on M/E 1 or 2.
                if (effects is 1 or 2)
                {
                    var lever = ((buffer[5] & 0xFF) << 4) | ((buffer[6] >> 4) & 0x0F);
                    var value = Math.Clamp(lever / 4095.0, 0, 1);
                    if (Math.Abs(value - lastTbar) > 0.001)
                    {
                        lastTbar = value;
                        Raise("gv:tbar", value);
                    }
                }
            }
            else if (count >= 3 && effects is 1 or 2)
            {
                var crosspoint = buffer[3];
                if ((command == 0xC1 || command == 0x41) && crosspoint != lastProgram)
                {
                    lastProgram = crosspoint;
                    Raise("gv:prog:" + crosspoint, 1);
                }
                else if ((command == 0xC2 || command == 0x42) && crosspoint != lastPreview)
                {
                    lastPreview = crosspoint;
                    Raise("gv:prev:" + crosspoint, 1);
                }
            }
            buffer.RemoveRange(0, count + 1);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
