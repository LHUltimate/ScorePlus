using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scoreboard.Core;

/// <summary>The parts of a show a group of machines share. Work Together shares every part in
/// both directions, so any desk can run any part of the production.</summary>
public static class CollaborationSections
{
    public const string Game = "game";
    public const string Design = "design";
    public const string Venue = "venue";
    public const string Media = "media";
    public const string Camera = "camera";
    public const string Preview = "preview";
    public const string Review = "review";
    public const string Replay = "replay";
    public const string Playback = "playback";
    public const string Files = "files";
    public const string Windows = "windows";
    public static readonly string[] All = [Game, Design, Venue, Media, Camera, Preview, Review, Replay, Playback, Files, Windows];

    public static string Label(string? name) => (name ?? "").ToLowerInvariant() switch
    {
        Game => "game",
        Design => "graphics",
        Venue => "venue",
        Media => "media and camera routes",
        Camera => "live camera switch",
        Preview => "shared previews",
        Review => "review library",
        Replay => "replay desks",
        Playback => "media on air",
        Files => "media files",
        Windows => "window state",
        _ => name ?? ""
    };
}

/// <summary>Settings for Work Together: a group of control machines that keep one show in sync
/// over a LAN, Tailscale or any other VPN. Peer URLs are explicit, so no broadcast discovery is
/// needed across subnets.</summary>
public sealed class CollaborationSettings
{
    public const int DefaultPort = 8792;

    public bool Enabled { get; set; }
    public string MachineName { get; set; } = Environment.MachineName;
    /// <summary>A stable id for tie-breaking two edits that happen at the same logical time.</summary>
    public string MachineId { get; set; } = "";
    public int Port { get; set; } = DefaultPort;
    public string Token { get; set; } = "";
    /// <summary>One URL per line, comma or semicolon. A missing http:// is added on read.</summary>
    public string Peers { get; set; } = "";

    public void Normalize()
    {
        MachineName = (MachineName ?? "").Trim();
        if (MachineName.Length == 0) MachineName = Environment.MachineName;
        if (MachineName.Length > 60) MachineName = MachineName[..60];
        MachineId = (MachineId ?? "").Trim();
        if (MachineId.Length == 0) MachineId = Guid.NewGuid().ToString("N");
        if (MachineId.Length > 64) MachineId = MachineId[..64];
        Port = Math.Clamp(Port, 1024, 65535);
        Token = (Token ?? "").Trim();
        if (Token.Length > 160) Token = Token[..160];
        Peers = string.Join("\n", CollaborationRules.ParsePeers(Peers));
    }

    public IReadOnlyList<string> PeerUrls() => CollaborationRules.ParsePeers(Peers).ToList();

    /// <summary>Work Together shares everything. Every machine sends every part of the show.</summary>
    public bool Shares(string? section) =>
        CollaborationSections.All.Contains((section ?? "").Trim(), StringComparer.OrdinalIgnoreCase);

    public CollaborationSettings Copy()
    {
        Normalize();
        return new CollaborationSettings
        {
            Enabled = Enabled, MachineName = MachineName, MachineId = MachineId, Port = Port,
            Token = Token, Peers = Peers
        };
    }
}

/// <summary>One shared part of the show with its Lamport version, author and exact JSON.</summary>
public sealed class CollaborationSection
{
    public string Name { get; set; } = "";
    public long Version { get; set; }
    public string Origin { get; set; } = "";
    public string Hash { get; set; } = "";
    public string Data { get; set; } = "";

    public void Normalize()
    {
        Name = (Name ?? "").Trim().ToLowerInvariant();
        Origin = (Origin ?? "").Trim();
        Hash = (Hash ?? "").Trim().ToLowerInvariant();
        Data ??= "";
        if (Version < 0) Version = 0;
    }
}

/// <summary>One exchange of every shared part between two machines. The payload is sealed and
/// signed with the shared token before it goes on the wire.</summary>
public sealed class CollaborationExchange
{
    public string MachineId { get; set; } = "";
    public string MachineName { get; set; } = "";
    /// <summary>The sender's listen port, so a peer can fetch files from the socket's remote address.</summary>
    public int Port { get; set; }
    public long Clock { get; set; }
    public List<CollaborationSection> Sections { get; set; } = [];
    /// <summary>This machine's talkback endpoints as JSON (see TalkbackDeviceShare on the desktop).
    /// Carried on every exchange so each peer can list the other machine's microphones and
    /// speakers/headsets and send talkback audio between machines.</summary>
    public string TalkbackDevices { get; set; } = "";

    public void Normalize()
    {
        MachineId = (MachineId ?? "").Trim();
        MachineName = (MachineName ?? "").Trim();
        if (Port < 0 || Port > 65535) Port = 0;
        if (Clock < 0) Clock = 0;
        TalkbackDevices ??= "";
        if (TalkbackDevices.Length > 32768) TalkbackDevices = TalkbackDevices[..32768];
        Sections ??= [];
        Sections = Sections.Where(section => section is not null)
            .Take(CollaborationSections.All.Length).ToList();
        foreach (var section in Sections) section.Normalize();
    }
}

/// <summary>Rules for merging shared sections. Higher logical version wins; equal versions use
/// the machine id as a stable tie-break so every machine picks the same winner.</summary>
public static class CollaborationRules
{
    public static IEnumerable<string> ParsePeers(string? text)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in (text ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var cleanLine = line;
            var comment = cleanLine.IndexOf('#');
            if (comment >= 0) cleanLine = cleanLine[..comment];
            foreach (var raw in cleanLine.Split([',', ';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
            {
                var clean = raw.Trim();
                if (clean.Length == 0) continue;
                if (!clean.Contains("://", StringComparison.Ordinal)) clean = "http://" + clean;
                clean = clean.TrimEnd('/');
                if (!clean.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    && !clean.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) continue;
                if (seen.Add(clean)) yield return clean;
            }
        }
    }

    public static bool IncomingWins(long incomingVersion, string? incomingOrigin, long localVersion, string? localOrigin)
    {
        if (incomingVersion != localVersion) return incomingVersion > localVersion;
        return string.CompareOrdinal(incomingOrigin ?? "", localOrigin ?? "") > 0;
    }

    public static string Digest(string? data) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data ?? ""))).ToLowerInvariant();

    /// <summary>Signature for a Work Together file download: binds the file key to the shared token.</summary>
    public static string FileSignature(string? token, string? key) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(token ?? ""),
            Encoding.UTF8.GetBytes("file:" + (key ?? "")))).ToLowerInvariant();

    static readonly JsonSerializerOptions GameJson = new() { Converters = { new JsonStringEnumConverter() } };

    /// <summary>True when the only difference between two game snapshots is a running clock ticking
    /// down. Machines receive the clock from the machine that owns it and must not send their own
    /// tick back as a new version.</summary>
    public static bool GameTickOnly(string? beforeJson, string? afterJson)
    {
        try
        {
            var before = JsonSerializer.Deserialize<GameState>(beforeJson ?? "", GameJson);
            var after = JsonSerializer.Deserialize<GameState>(afterJson ?? "", GameJson);
            if (before is null || after is null) return false;
            MaskClock(before);
            MaskClock(after);
            return string.Equals(JsonSerializer.Serialize(before, GameJson),
                JsonSerializer.Serialize(after, GameJson), StringComparison.Ordinal);
        }
        catch { return false; }
    }

    static void MaskClock(GameState state)
    {
        state.ClockSeconds = 0;
        state.StoppageSeconds = 0;
        state.ShotClockSeconds = 0;
        state.PlayClockSeconds = 0;
        state.TimeoutClockSeconds = 0;
        if (state.Stats is { Count: > 0 } stats)
            state.Stats = stats.Select(stat => stat.IsClock ? stat with { ClockSeconds = 0 } : stat).ToList();
    }

    /// <summary>Takes an incoming section when it is newer and carries data. Returns true when the
    /// local section changed so the caller knows the show needs to be applied.</summary>
    public static bool ApplyIncoming(CollaborationSection local, CollaborationSection incoming, out bool applied)
    {
        applied = false;
        if (local is null || incoming is null) return false;
        var name = (incoming.Name ?? "").Trim().ToLowerInvariant();
        if (name.Length == 0 || !string.Equals(local.Name, name, StringComparison.OrdinalIgnoreCase)) return false;
        incoming.Normalize();
        if (incoming.Hash.Length == 0) incoming.Hash = Digest(incoming.Data);
        if (string.Equals(local.Hash, incoming.Hash, StringComparison.OrdinalIgnoreCase)) return false;
        if (!IncomingWins(incoming.Version, incoming.Origin, local.Version, local.Origin)) return false;
        // A newer section without its payload cannot be applied. The next exchange carries it.
        if (incoming.Data.Length == 0) return false;
        local.Version = incoming.Version;
        local.Origin = incoming.Origin;
        local.Hash = incoming.Hash;
        local.Data = incoming.Data;
        applied = true;
        return true;
    }

    public static CollaborationSection CopyOf(CollaborationSection section)
    {
        section.Normalize();
        return new CollaborationSection
        {
            Name = section.Name, Version = section.Version, Origin = section.Origin,
            Hash = section.Hash.Length > 0 ? section.Hash : Digest(section.Data), Data = section.Data
        };
    }
}
