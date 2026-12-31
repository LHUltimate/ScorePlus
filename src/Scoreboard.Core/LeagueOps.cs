using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scoreboard.Core;

/// <summary>
/// Stage 3 league operations document: officiating review workspace, data overlay engine, auto
/// highlights and publishing, federated multi-venue operations, and compliance and reporting, plus
/// the league-operations audit history. Stored in its own <c>league-ops.json</c> file and carried by
/// Work Together's <c>windows</c> section.
/// </summary>
public sealed class LeagueOpsState
{
    public int Schema { get; set; } = 1;
    public OfficiatingWorkspace Officiating { get; set; } = new();
    public DataOverlayEngine Overlay { get; set; } = new();
    public HighlightQueue Highlights { get; set; } = new();
    public MultiVenueCloudOps Federation { get; set; } = new();
    public ComplianceReportingState Compliance { get; set; } = new();
    public List<AuditEntry> History { get; set; } = [];

    public void Normalize()
    {
        if (Schema <= 0) Schema = 1;
        Officiating ??= new();
        Overlay ??= new();
        Highlights ??= new();
        Federation ??= new();
        Compliance ??= new();
        Officiating.Normalize();
        Overlay.Normalize();
        Highlights.Normalize();
        Federation.Normalize();
        Compliance.Normalize();
        History ??= [];
        History = History.Where(entry => entry is not null).ToList();
        foreach (var entry in History) entry.Normalize();
        History.Sort((left, right) => left.At.CompareTo(right.At));
        if (History.Count > HistoryCap) History.RemoveRange(0, History.Count - HistoryCap);
    }

    public const int HistoryCap = 2000;

    [JsonIgnore]
    public string Summary =>
        $"{Officiating.Summary} · {Overlay.Summary} · {Highlights.Summary} · {Federation.Summary} · {Compliance.Summary}";
}

/// <summary>
/// Persistence for the league operations document. Every save writes the file atomically and
/// keeps the previous version beside it as <c>.bak</c>; a damaged file recovers from the backup.
/// </summary>
public sealed class LeagueOpsStore
{
    static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    public string FilePath { get; }
    public LeagueOpsState State { get; private set; } = new();
    AuditTrail _history;
    /// <summary>Raised after the document is written, so open windows and the data overlay reload.</summary>
    public event Action? Saved;

    public LeagueOpsStore(string? filePath = null)
    {
        FilePath = filePath ?? AppPaths.Combine("league-ops.json");
        _history = new AuditTrail();
        Reload();
    }

    public static LeagueOpsStore Load(string? filePath = null) => new(filePath);

    void Reload()
    {
        LeagueOpsState? loaded = null;
        try
        {
            if (File.Exists(FilePath))
                loaded = JsonSerializer.Deserialize<LeagueOpsState>(File.ReadAllText(FilePath), JsonOptions);
        }
        catch { loaded = null; }
        if (loaded is null)
        {
            try
            {
                var backup = FilePath + ".bak";
                if (File.Exists(backup))
                    loaded = JsonSerializer.Deserialize<LeagueOpsState>(File.ReadAllText(backup), JsonOptions);
            }
            catch { loaded = null; }
        }
        State = loaded ?? new LeagueOpsState();
        State.Normalize();
        _history = new AuditTrail(State.History.ToList()) { Actor = "Local operator" };
    }

    /// <summary>Appends one league-operations action to the document's audit history.</summary>
    public AuditEntry Record(string action, string detail = "")
    {
        var entry = _history.Record(action, detail, "league-ops");
        State.History = _history.Entries.ToList();
        return entry;
    }

    public IReadOnlyList<AuditEntry> History => _history.Entries;

    public void Save()
    {
        try
        {
            State.History = _history.Entries.ToList();
            State.Normalize();
            HouseFiles.WriteJsonAtomic(FilePath, State, FilePath + ".bak");
        }
        catch { return; }
        try { Saved?.Invoke(); } catch { }
    }

    /// <summary>Serializes the document for Work Together's shared windows section.</summary>
    public string CaptureJson() => JsonSerializer.Serialize(State, JsonOptions);

    /// <summary>Applies a peer's shared league operations document in place and saves it.</summary>
    public bool ApplyJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        LeagueOpsState? incoming;
        try { incoming = JsonSerializer.Deserialize<LeagueOpsState>(json, JsonOptions); }
        catch { return false; }
        if (incoming is null) return false;
        incoming.Normalize();
        State = incoming;
        _history = new AuditTrail(State.History.ToList()) { Actor = "Local operator" };
        Save();
        return true;
    }
}
