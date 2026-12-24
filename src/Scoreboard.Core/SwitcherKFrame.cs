using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Scoreboard.Core;

/// <summary>One control change read from a K-Frame frame, ready to learn or bind.</summary>
public sealed record KFrameEvent(string ControlId, double Value);

/// <summary>
/// State read from a Grass Valley K-Frame over CPL: source names, macro names, bus and keyer
/// sources and macro run status. The byte layouts follow the MIT companion module
/// grassvalley-kframe protocol reference (V16+/V18 TCP session framing, CPL commands and
/// subscription responses).</summary>
public sealed class KFrameState
{
    readonly object _gate = new();
    readonly Dictionary<int, string> _sourceNames = new();
    readonly Dictionary<int, string> _macroNames = new();
    readonly Dictionary<int, int> _aux = new();
    readonly Dictionary<string, int> _buses = new();
    readonly Dictionary<string, int> _keyers = new();
    readonly Dictionary<int, int> _macroStatus = new();
    int _labelsVersion;

    /// <summary>Increments when the frame sends a source or macro name.</summary>
    public int LabelsVersion { get { lock (_gate) return _labelsVersion; } }

    public IReadOnlyDictionary<int, string> SourceNames
    {
        get { lock (_gate) return new Dictionary<int, string>(_sourceNames); }
    }

    public IReadOnlyDictionary<int, string> MacroNames
    {
        get { lock (_gate) return new Dictionary<int, string>(_macroNames); }
    }

    public string SourceName(int source)
    {
        lock (_gate) return _sourceNames.TryGetValue(source, out var name) ? name : "";
    }

    public string MacroName(int macro)
    {
        lock (_gate) return _macroNames.TryGetValue(macro, out var name) ? name : "";
    }

    public int BusSource(string target)
    {
        lock (_gate) return _buses.TryGetValue(target, out var source) ? source : 0;
    }

    public int MacroStatus(int macro)
    {
        lock (_gate) return _macroStatus.TryGetValue(macro, out var status) ? status : 0;
    }

    /// <summary>Target picker entries for frame sources: "1 · CAM 1" (number alone when unnamed).</summary>
    public IReadOnlyList<string> SourceChoices(int count = 850)
    {
        lock (_gate)
        {
            return Enumerable.Range(1, count)
                .Select(source => _sourceNames.TryGetValue(source, out var name) && name.Length > 0
                    ? $"{source.ToString(CultureInfo.InvariantCulture)} · {name}"
                    : source.ToString(CultureInfo.InvariantCulture))
                .ToList();
        }
    }

    /// <summary>Target picker entries for frame macros: "1 · OPEN" or the number alone.</summary>
    public IReadOnlyList<string> MacroChoices()
    {
        lock (_gate)
        {
            if (_macroNames.Count == 0)
                return Enumerable.Range(1, 32).Select(number => number.ToString(CultureInfo.InvariantCulture)).ToList();
            var known = _macroNames.Keys.Concat(Enumerable.Range(1, 32)).Distinct().OrderBy(number => number);
            return known.Select(number => _macroNames.TryGetValue(number, out var name) && name.Length > 0
                ? $"{number.ToString(CultureInfo.InvariantCulture)} · {name}"
                : number.ToString(CultureInfo.InvariantCulture)).ToList();
        }
    }

    internal void MergeSourceDefinition(int source, string engineering)
    {
        lock (_gate)
        {
            if (source <= 0 || engineering.Length == 0) return;
            if ((!_sourceNames.TryGetValue(source, out var existing) || existing.Length == 0)
                && !string.Equals(existing, engineering, StringComparison.Ordinal))
            {
                _sourceNames[source] = engineering;
                _labelsVersion++;
            }
        }
    }

    internal void SetSourceNames(int source, string oled, string shortName, string engineering, string panel, string menu)
    {
        lock (_gate)
        {
            var name = FirstNonEmpty(panel, oled, menu, shortName, engineering);
            if (source > 0 && name.Length > 0)
            {
                _sourceNames[source] = name;
                _labelsVersion++;
            }
        }
    }

    internal void SetMacroName(int macro, string oled, string panel, string comment)
    {
        lock (_gate)
        {
            if (macro < 1 || macro > 999) return;
            var name = FirstNonEmpty(panel, oled, comment);
            if (name.Length > 0) _macroNames[macro] = name;
            else _macroNames.Remove(macro);
            _labelsVersion++;
        }
    }

    internal void ApplyMacroStatuses(IReadOnlyList<(int Macro, int Status)> entries, List<KFrameEvent> events)
    {
        lock (_gate)
        {
            var active = new Dictionary<int, int>();
            foreach (var group in entries.GroupBy(item => item.Macro))
            {
                var best = group.OrderByDescending(item => StatusRank(item.Status)).First();
                active[group.Key] = best.Status;
            }
            foreach (var macro in active.Keys.ToList())
            {
                var status = active[macro];
                var running = status is 1 or 7;
                _macroStatus.TryGetValue(macro, out var wasRunning);
                if (running) _macroStatus[macro] = status;
                else _macroStatus.Remove(macro);
                if (running != (wasRunning != 0))
                    events.Add(new KFrameEvent($"kframe:macro:{macro}", running ? 1 : 0));
            }
        }
    }

    internal List<KFrameEvent> ApplyBus(string busToken, int source)
    {
        var events = new List<KFrameEvent>();
        lock (_gate)
        {
            if (source <= 0) return events;
            if (!_buses.TryGetValue(busToken, out var previous))
            {
                _buses[busToken] = source;
                return events;
            }
            if (previous == source) return events;
            _buses[busToken] = source;
            events.Add(new KFrameEvent($"kframe:bus:{busToken}:{source}", 1));
            if (busToken == "PGM-A") events.Add(new KFrameEvent($"kframe:pgm:{source}", 1));
        }
        return events;
    }

    internal List<KFrameEvent> ApplyAux(int aux, int source)
    {
        var events = new List<KFrameEvent>();
        lock (_gate)
        {
            if (aux < 1 || aux > 96 || source <= 0) return events;
            if (!_aux.TryGetValue(aux, out var previous))
            {
                _aux[aux] = source;
                return events;
            }
            if (previous == source) return events;
            _aux[aux] = source;
            events.Add(new KFrameEvent($"kframe:aux:{aux}:{source}", 1));
        }
        return events;
    }

    internal List<KFrameEvent> ApplyKeyer(string keyerToken, int source)
    {
        var events = new List<KFrameEvent>();
        lock (_gate)
        {
            if (source <= 0) return events;
            if (!_keyers.TryGetValue(keyerToken, out var previous))
            {
                _keyers[keyerToken] = source;
                return events;
            }
            if (previous == source) return events;
            _keyers[keyerToken] = source;
            events.Add(new KFrameEvent($"kframe:key:{keyerToken}:{source}", 1));
        }
        return events;
    }

    static int StatusRank(int status) => status switch { 7 => 3, 1 or 6 => 2, 3 or 2 => 1, _ => 0 };

    static string FirstNonEmpty(params string[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? "";
}

/// <summary>
/// CPL wire protocol helpers for a Grass Valley K-Frame / X-Frame / XP-Frame frame.
/// All multi-byte integers on the wire are big-endian. Session TCP port is 5000 (V16+/V18).
/// The V14 UDP fallback is not used; the client speaks the V18 TCP session.
/// </summary>
public static class KFrameCpl
{
    public const int DefaultPort = 5000;
    public static readonly byte[] SessionHeader = [0xB9, 0x91, 0x6F, 0x84];
    public static readonly byte[] SessionTrailer = [0x37, 0x62, 0xC5, 0xD9];

    /// <summary>Bus choices for crosspoint bindings: PGM/ME1..ME4 with bus A-D and keys K1-K6.</summary>
    public static IReadOnlyList<string> CrosspointTargets { get; } = BuildCrosspointTargets();

    /// <summary>Transition choices: PGM/ME1..ME4 primary and their keys K1-K6.</summary>
    public static IReadOnlyList<string> TransitionTargets { get; } = BuildTransitionTargets();

    public static IReadOnlyList<string> MacroTargets { get; } =
        Enumerable.Range(1, 64).Select(number => number.ToString(CultureInfo.InvariantCulture)).ToList();

    public static IReadOnlyList<string> AuxTargets { get; } =
        Enumerable.Range(1, 96).Select(number => number.ToString(CultureInfo.InvariantCulture)).ToList();

    static IReadOnlyList<string> BuildCrosspointTargets()
    {
        var list = new List<string>();
        foreach (var engine in new[] { "PGM", "ME1", "ME2", "ME3", "ME4" })
        {
            foreach (var bus in new[] { "A", "B", "C", "D" }) list.Add($"{engine}-{bus}");
            for (var key = 1; key <= 6; key++) list.Add($"{engine}-K{key}");
        }
        return list;
    }

    static IReadOnlyList<string> BuildTransitionTargets()
    {
        var list = new List<string>();
        foreach (var engine in new[] { "PGM", "ME1", "ME2", "ME3", "ME4" })
        {
            list.Add(engine);
            for (var key = 1; key <= 6; key++) list.Add($"{engine}-K{key}");
        }
        return list;
    }

    /// <summary>Engine index used by CPL: PGM=3, ME1=0, ME2=1, ME3=2, ME4=4.</summary>
    public static int EngineIndex(string? engine) => (engine ?? "").Trim().ToUpperInvariant() switch
    {
        "PGM" => 3,
        "ME1" => 0,
        "ME2" => 1,
        "ME3" => 2,
        "ME4" => 4,
        _ => -1
    };

    static string EngineName(int index) => index switch
    {
        0 => "ME1",
        1 => "ME2",
        2 => "ME3",
        3 => "PGM",
        4 => "ME4",
        _ => "ME" + (index + 1).ToString(CultureInfo.InvariantCulture)
    };

    /// <summary>Parses "PGM-A", "ME1-B" or "ME2-K3" to a CPL crosspoint PID and DID.</summary>
    public static bool TryParseCrosspointTarget(string? text, out ushort pid, out uint did)
    {
        pid = 0;
        did = 0;
        var clean = (text ?? "").Trim().ToUpperInvariant();
        if (clean.Length == 0) clean = "PGM-A";
        var dash = clean.IndexOf('-');
        if (dash <= 0 || dash >= clean.Length - 1) return false;
        var engine = EngineIndex(clean[..dash]);
        if (engine < 0) return false;
        var bus = clean[(dash + 1)..];
        if (bus.Length == 2 && bus[0] == 'K' && bus[1] is >= '1' and <= '6')
        {
            pid = 0x103A;
            did = 0x08000000u + (uint)((bus[1] - '1') * 0x10 + engine);
            return true;
        }
        if (bus.Length != 1 || bus[0] is < 'A' or > 'D') return false;
        pid = 0x104A;
        did = 0x04000000u + (uint)((bus[0] - 'A') * 0x10 + engine);
        return true;
    }

    /// <summary>Parses "PGM" or "ME2" or "ME3-K4" to the transition DID.</summary>
    public static bool TryParseTransitionTarget(string? text, out uint did)
    {
        did = 0;
        var clean = (text ?? "").Trim().ToUpperInvariant();
        if (clean.Length == 0) clean = "PGM";
        var dash = clean.IndexOf('-');
        var engineText = dash < 0 ? clean : clean[..dash];
        var engine = EngineIndex(engineText);
        if (engine < 0) return false;
        if (dash < 0)
        {
            did = 0x03000000u + (uint)engine;
            return true;
        }
        var suffix = clean[(dash + 1)..];
        if (suffix.Length == 2 && suffix[0] == 'K' && suffix[1] is >= '1' and <= '6')
        {
            did = 0x08000000u + (uint)((suffix[1] - '1') * 0x10 + engine);
            return true;
        }
        return false;
    }

    /// <summary>Reads the first whole number from a target such as "12", "12 · CAM 12" or "cam 12".</summary>
    public static bool TryReadNumber(string? text, int min, int max, out int value)
    {
        value = 0;
        var clean = (text ?? "").Trim();
        if (clean.Length == 0) return false;
        var digits = 0;
        while (digits < clean.Length && char.IsDigit(clean[digits])) digits++;
        if (digits == 0 || !int.TryParse(clean[..digits], NumberStyles.None, CultureInfo.InvariantCulture, out value))
            return false;
        return value >= min && value <= max;
    }

    public static byte[] BuildSessionFrame(byte[] payload)
    {
        var frame = new byte[4 + 2 + payload.Length + 4];
        SessionHeader.CopyTo(frame, 0);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4, 2), (ushort)payload.Length);
        payload.CopyTo(frame, 6);
        SessionTrailer.CopyTo(frame, 6 + payload.Length);
        return frame;
    }

    /// <summary>Removes every complete session frame from the front of the buffer.</summary>
    public static List<byte[]> ReadSessionFrames(ref byte[] buffer)
    {
        var frames = new List<byte[]>();
        var at = 0;
        while (true)
        {
            var header = IndexOf(buffer, SessionHeader, at);
            if (header < 0)
            {
                at = Math.Max(at, buffer.Length - (SessionHeader.Length - 1));
                break;
            }
            at = header;
            if (buffer.Length < at + 6) break;
            var length = BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(at + 4, 2));
            var frameEnd = at + 6 + length + 4;
            if (buffer.Length < frameEnd) break;
            var trailer = buffer.AsSpan(frameEnd - 4, 4);
            if (!trailer.SequenceEqual(SessionTrailer))
            {
                at += 1;
                continue;
            }
            frames.Add(buffer.AsSpan(at + 6, length).ToArray());
            at = frameEnd;
        }
        if (at > 0)
        {
            var remaining = new byte[Math.Max(0, buffer.Length - at)];
            Buffer.BlockCopy(buffer, at, remaining, 0, remaining.Length);
            buffer = remaining;
        }
        return frames;
    }

    static int IndexOf(byte[] data, byte[] pattern, int start)
    {
        for (var i = Math.Max(0, start); i <= data.Length - pattern.Length; i++)
        {
            var match = true;
            for (var j = 0; j < pattern.Length; j++)
                if (data[i + j] != pattern[j]) { match = false; break; }
            if (match) return i;
        }
        return -1;
    }

    /// <summary>TCP AUTH payload: prefix 0x0002, command 0x001f, outer length, sequence, client id, name.</summary>
    public static byte[] BuildAuthPayload(int seq, string clientName)
    {
        var name = Encoding.ASCII.GetBytes((string.IsNullOrWhiteSpace(clientName) ? "ScorePlus" : clientName.Trim()) + "\0");
        var payload = new byte[16 + name.Length];
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(0), 0x0002);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(2), 0x001F);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(4), (uint)(4 + name.Length));
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(8), 0x0000002C);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(12), (ushort)seq);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(14), 0);
        name.CopyTo(payload, 16);
        return payload;
    }

    /// <summary>TCP subscribe (command 0x0008): 48-byte payload with sub id, flags and signature/params.</summary>
    public static byte[] BuildSubscribePayload(ushort subId, byte[] flags, byte[] sigParams)
    {
        var payload = new byte[48];
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(0), 0x0002);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(2), 0x0008);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(4), 0x00000024);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(8), 0x0000002E);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(28), subId);
        flags.AsSpan(0, Math.Min(flags.Length, 10)).CopyTo(payload.AsSpan(30));
        sigParams.AsSpan(0, Math.Min(sigParams.Length, 8)).CopyTo(payload.AsSpan(40));
        return payload;
    }

    /// <summary>UDP-style 52-byte DATA subscribe packet (used for AUX/ME/source-name subscriptions).</summary>
    public static byte[] BuildDataSubscribePacket(ushort seq, ushort subId, byte[] flags, byte[] sigParams)
    {
        var packet = new byte[52];
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(0), 0x0004);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), seq);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(4), 0x0002);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(6), 0x0008);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8), 0x00000024);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(12), 0x0000002E);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(32), subId);
        flags.AsSpan(0, Math.Min(flags.Length, 10)).CopyTo(packet.AsSpan(34));
        sigParams.AsSpan(0, Math.Min(sigParams.Length, 8)).CopyTo(packet.AsSpan(44));
        return packet;
    }

    /// <summary>CPL SetParam (0x0006): 4-byte UDP DATA header + 20-byte CPL header + data.</summary>
    public static byte[] BuildSetParam(ushort msgId, ushort pid, ushort typeFlags, uint did, byte[] data)
    {
        var outerLen = 8 + data.Length;
        var packet = new byte[24 + data.Length];
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(0), 0x0004);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), msgId);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(4), 0x0002);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(6), 0x0006);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8), (uint)outerLen);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(12), (uint)(outerLen + 8));
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(16), pid);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(18), typeFlags);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(20), did);
        data.CopyTo(packet, 24);
        return packet;
    }

    /// <summary>CPL SetEvent (0x0005): 4-byte UDP DATA header + 20-byte CPL header + data.</summary>
    public static byte[] BuildSetEvent(ushort msgId, ushort eid, uint did, byte[]? data = null)
    {
        data ??= [];
        var outerLen = 8 + data.Length;
        var packet = new byte[24 + data.Length];
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(0), 0x0004);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), msgId);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(4), 0x0002);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(6), 0x0005);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8), (uint)outerLen);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(12), (uint)(outerLen + 7));
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(16), eid);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(18), 0);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(20), did);
        data.CopyTo(packet, 24);
        return packet;
    }

    public static byte[] BuildCrosspoint(ushort msgId, string target, int source)
    {
        if (!TryParseCrosspointTarget(target, out var pid, out var did))
            throw new ArgumentException("Invalid K-Frame crosspoint target.", nameof(target));
        if (source is < 1 or > 809) throw new ArgumentOutOfRangeException(nameof(source));
        var data = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(data, (ushort)source);
        return BuildSetParam(msgId, pid, 0x0100, did, data);
    }

    public static byte[] BuildTransition(ushort msgId, string target, bool auto)
    {
        if (!TryParseTransitionTarget(target, out var did))
            throw new ArgumentException("Invalid K-Frame transition target.", nameof(target));
        return BuildSetEvent(msgId, auto ? (ushort)0x0043 : (ushort)0x0044, did);
    }

    public static byte[] BuildMacroPlay(ushort msgId, int macro, bool stop = false)
    {
        if (macro is < 1 or > 999) throw new ArgumentOutOfRangeException(nameof(macro));
        var data = new byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(data, (ushort)(macro - 1));
        // Macro commands keep the 0x03xx message-id page so the frame's macro ACK matches.
        var macroMessageId = (ushort)(0x0300 | (msgId & 0xFF));
        return BuildSetEvent(macroMessageId, stop ? (ushort)0x0003 : (ushort)0x0002, 0x77000000, data);
    }

    public static byte[] BuildMacroStopAll(ushort msgId)
    {
        var data = new byte[] { 0xFF, 0xFF, 0xFF, 0xFF };
        return BuildSetEvent(msgId, 0x0003, 0x77000000, data);
    }

    public static byte[] BuildAuxRoute(ushort msgId, int aux, int source, int transition = 0)
    {
        if (aux is < 1 or > 96) throw new ArgumentOutOfRangeException(nameof(aux));
        if (source is < 1 or > 850) throw new ArgumentOutOfRangeException(nameof(source));
        var data = new byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(data, (ushort)source);
        data[2] = (byte)Math.Clamp(transition, 0, 2);
        data[3] = 0x01;
        return BuildSetEvent(msgId, 0x007E, 0x19000100u + (uint)(aux - 1), data);
    }

    public static byte[] BuildEMemRecall(ushort msgId, int register)
    {
        if (register is < 0 or > 999) throw new ArgumentOutOfRangeException(nameof(register));
        var data = new byte[7];
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(4), (ushort)register);
        return BuildSetEvent(msgId, 0x0041, 0x35000001, data);
    }

    public static byte[] BuildPanelMemRecall(ushort msgId, int register)
    {
        if (register is < 1 or > 99) throw new ArgumentOutOfRangeException(nameof(register));
        var data = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(data, (ushort)register);
        return BuildSetParam(msgId, 0x14D2, 0x0300, 0x22000000, data);
    }

    public static byte[] BuildSourceDefSubscription(ushort seq) =>
        BuildDataSubscribePacket(seq, 0x0210, [0x00, 0x01, 0x00, 0x04, 0x00, 0x02],
            [0x00, 0x10, 0x00, 0x01, 0x62, 0x00, 0x00, 0x00]);

    public static byte[] BuildSourceNameSubscription(ushort seq) =>
        BuildDataSubscribePacket(seq, 0x020B, [0x00, 0x01, 0x00, 0x04, 0x00, 0x03],
            [0x00, 0x0C, 0x00, 0x01, 0x64, 0x1B, 0x00, 0x00]);

    public static byte[] BuildAuxSubscription(ushort seq, ushort subId, int busIndex)
    {
        var packet = BuildDataSubscribePacket(seq, subId, [0x00, 0x01, 0x00, 0x03, 0x00, 0x03],
            [0x10, 0x4A, 0x00, 0x00, 0x19, 0x00, 0x00, 0x00]);
        packet[51] = (byte)Math.Clamp(busIndex, 0, 95);
        return packet;
    }

    public static byte[] BuildMeBusSubscription(ushort seq, ushort subId, int address)
    {
        var packet = BuildDataSubscribePacket(seq, subId, [0x00, 0x01, 0x00, 0x03, 0x00, 0x03],
            [0x10, 0x4A, 0x00, 0x00, 0x04, 0x00, 0x00, 0x00]);
        packet[51] = (byte)address;
        return packet;
    }

    public static byte[] BuildKeyerSubscription(ushort seq, ushort subId, uint did)
    {
        var sig = new byte[8];
        BinaryPrimitives.WriteUInt16BigEndian(sig.AsSpan(0), 0x103A);
        BinaryPrimitives.WriteUInt32BigEndian(sig.AsSpan(4), did);
        return BuildDataSubscribePacket(seq, subId, [0x00, 0x01, 0x00, 0x03, 0x00, 0x03], sig);
    }

    /// <summary>
    /// Parses one incoming TCP session payload into state changes. The payload is the inside of
    /// a session frame; responses are packed with a 12-byte header (sub-command, type, payload
    /// length, secondary length) and type 0x0010 carries the subscription data.
    /// </summary>
    public static List<KFrameEvent> ParsePayload(byte[] payload, KFrameState state)
    {
        var events = new List<KFrameEvent>();
        if (payload.Length < 8) return events;
        var offset = 0;
        while (offset + 12 <= payload.Length)
        {
            var respType = BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(offset + 2, 2));
            var payLen = (int)BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(offset + 4, 4));
            if (payLen < 0 || offset + 12 + payLen > payload.Length) break;
            if (respType == 0x0010 && payLen >= 16)
                ParseResponse(payload, offset + 12, payLen, state, events);
            offset += 12 + payLen;
        }
        return events;
    }

    static void ParseResponse(byte[] msg, int pb, int payLen, KFrameState state, List<KFrameEvent> events)
    {
        var end = pb + payLen;
        var firstWord = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(pb, 2));
        if (firstWord == 0x0210) { ParseSourceDefinitions(msg, pb, end, state); return; }
        if (firstWord == 0x020B) { ParseSourceNames(msg, pb, end, state); return; }
        if (firstWord == 0x0208) { ParseMacroCatalog(msg, pb, end, state); return; }
        if (firstWord is 0x0234 or 0x0235) { ParseMacroStatus(msg, pb, end, state, events); return; }
        if (payLen < 22) return;
        var signature = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(pb + 8, 2));
        var marker = msg[pb + 12];
        if (signature == 0x104A && marker == 0x19)
        {
            var aux = msg[pb + 15] + 1;
            var source = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(pb + 20, 2));
            events.AddRange(state.ApplyAux(aux, source));
        }
        else if (signature == 0x104A && marker == 0x04)
        {
            var address = msg[pb + 15];
            var source = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(pb + 20, 2));
            var engineIndex = address & 0x0F;
            var bus = (address >> 4) & 0x0F;
            if (engineIndex > 4 || bus > 3) return;
            var token = $"{EngineName(engineIndex)}-{(char)('A' + bus)}";
            events.AddRange(state.ApplyBus(token, source));
        }
        else if (signature == 0x103A && marker == 0x08)
        {
            var did = BinaryPrimitives.ReadUInt32BigEndian(msg.AsSpan(pb + 12, 4));
            if (did < 0x08000000) return;
            var address = did - 0x08000000;
            var key = (int)(address >> 4);
            var engine = (int)(address & 0x0F);
            var source = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(pb + 20, 2));
            if (engine > 4 || key > 5 || source > 809) return;
            events.AddRange(state.ApplyKeyer($"{EngineName(engine)}-K{key + 1}", source));
        }
    }

    static void ParseSourceDefinitions(byte[] msg, int pb, int end, KFrameState state)
    {
        var pos = pb + 16;
        while (pos + 12 <= end)
        {
            var prefix = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(pos + 8, 2));
            var recLen = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(pos + 10, 2));
            pos += 12;
            if (prefix == 0x0000 && recLen == 0) continue;
            if (prefix == 0x0004 || recLen == 0 || pos + recLen > end) break;
            var recEnd = pos + recLen;
            if (recLen < 4) { pos = recEnd; continue; }
            var sourceId = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(pos, 2));
            var nameEnd = recEnd;
            while (nameEnd > pos + 2 && msg[nameEnd - 1] == 0) nameEnd--;
            var nameStart = nameEnd;
            while (nameStart > pos + 2 && msg[nameStart - 1] != 0) nameStart--;
            if (nameEnd > nameStart)
                state.MergeSourceDefinition(sourceId, Ascii(msg, nameStart, nameEnd - nameStart));
            pos = recEnd;
        }
    }

    static void ParseSourceNames(byte[] msg, int pb, int end, KFrameState state)
    {
        var pos = pb + 16;
        while (pos + 12 <= end)
        {
            var prefix = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(pos + 8, 2));
            var recLen = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(pos + 10, 2));
            pos += 12;
            if (prefix == 0x0000 && recLen == 0) continue;
            if (prefix == 0x0004 || recLen == 0 || pos + recLen > end) break;
            var recEnd = pos + recLen;
            if (recLen < 9) { pos = recEnd; continue; }
            var sourceId = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(pos, 2));
            var strPos = pos + 9;
            var strings = new string[6];
            for (var i = 0; i < 6 && strPos < recEnd; i++)
            {
                var nul = Array.IndexOf(msg, (byte)0, strPos, recEnd - strPos);
                var textEnd = nul >= 0 ? nul : recEnd;
                strings[i] = Ascii(msg, strPos, textEnd - strPos);
                strPos = textEnd + 1;
            }
            state.SetSourceNames(sourceId, strings[0], strings[1], strings[2], strings[3], strings[4]);
            pos = recEnd;
        }
    }

    static void ParseMacroCatalog(byte[] msg, int pb, int end, KFrameState state)
    {
        var len = end - pb;
        if (len < 10) return;
        // Require the macro catalog signature after the 0x0208 sub id marker.
        var sigAt = -1;
        for (var i = 0; i + 2 <= len; i++)
        {
            if (msg[pb + i] == 0x00 && msg[pb + i + 1] == 0x23) { sigAt = pb + i; break; }
        }
        if (sigAt < 0) return;
        var pos = sigAt + 8;
        while (pos + 12 <= end)
        {
            if (msg[pos] == 0x00 && msg[pos + 1] == 0x00)
            {
                var addr = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(pos + 2, 2));
                if (addr >= 0x1A8E)
                {
                    var hdr = pos + 4;
                    if (hdr + 8 > end) break;
                    var dataLen = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(hdr + 6, 2));
                    var dataStart = hdr + 8;
                    if (dataLen <= 500 && dataStart + dataLen <= end)
                    {
                        if (dataLen >= 2)
                        {
                            var macro = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(dataStart, 2));
                            var text = Ascii(msg, dataStart + 2, dataLen - 2);
                            var parts = text.Split('\0');
                            state.SetMacroName(macro, parts.ElementAtOrDefault(0) ?? "",
                                parts.ElementAtOrDefault(1) ?? "", parts.ElementAtOrDefault(2) ?? "");
                        }
                        pos = dataStart + dataLen;
                        continue;
                    }
                }
            }
            pos++;
        }
    }

    static void ParseMacroStatus(byte[] msg, int pb, int end, KFrameState state, List<KFrameEvent> events)
    {
        var entries = new List<(int Macro, int Status)>();
        var pos = pb + 16;
        while (pos + 12 <= end)
        {
            var dataLen = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(pos + 10, 2));
            var ds = pos + 12;
            if (ds + dataLen > end) break;
            if (dataLen >= 6)
            {
                var macro = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(ds + 2, 2)) + 1;
                var nul = Array.IndexOf(msg, (byte)0, ds + 4, ds + dataLen - (ds + 4));
                if (nul >= ds + 4 && nul + 3 <= ds + dataLen)
                {
                    var status = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(nul + 1, 2));
                    if (macro is >= 1 and <= 999 && status <= 8) entries.Add((macro, status));
                }
            }
            pos = ds + dataLen;
        }
        if (entries.Count == 0)
        {
            for (var j = pb; j + 15 <= end; j++)
            {
                if (msg[j] == 0x00 && (msg[j + 1] is 0x01 or 0x02) && msg[j + 2] == 0x00 && msg[j + 3] == 0x0E)
                {
                    var macro = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(j + 6, 2)) + 1;
                    var status = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(j + 13, 2));
                    if (macro is >= 1 and <= 999 && status <= 8) entries.Add((macro, status));
                }
            }
        }
        if (entries.Count > 0) state.ApplyMacroStatuses(entries, events);
    }

    static string Ascii(byte[] data, int offset, int length)
    {
        if (length <= 0) return "";
        return Encoding.ASCII.GetString(data, offset, length).TrimEnd('\0').Trim();
    }
}
