using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scoreboard.Core;

/// <summary>Where a highlight candidate sits in the review-and-approve queue.</summary>
public enum HighlightStatus { Pending, Approved, Rejected, Published }

/// <summary>Where an approved highlight can be exported.</summary>
public enum HighlightExportTarget { Social, Stream, Archive }

/// <summary>Rights state of a highlight after its rights tags are checked.</summary>
public enum HighlightRightsState { Cleared, Review, Blocked }

/// <summary>A rights rule for a tag, for example "Embargo" or "BroadcastOnly".</summary>
public sealed class HighlightRightsTag
{
    public string Name { get; set; } = "";
    public bool Blocked { get; set; }
    public bool RequiresApproval { get; set; } = true;
    public DateTimeOffset? ClearedUntil { get; set; }

    public void Normalize()
    {
        Name = (Name ?? "").Trim();
        if (Name.Length > 80) Name = Name[..80];
    }

    public HighlightRightsTag Copy()
    {
        Normalize();
        return new HighlightRightsTag
        {
            Name = Name, Blocked = Blocked, RequiresApproval = RequiresApproval, ClearedUntil = ClearedUntil
        };
    }

    public override string ToString()
    {
        var state = Blocked ? "BLOCKED" : RequiresApproval ? "needs approval" : "cleared";
        return $"{Name} · {state}" + (ClearedUntil is { } until ? $" · until {until.LocalDateTime:yyyy-MM-dd HH:mm}" : "");
    }
}

/// <summary>One automatic or manually submitted highlight, before and after approval.</summary>
public sealed class HighlightCandidate
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public string PlayId { get; set; } = "";
    public string Label { get; set; } = "";
    public string ClipPath { get; set; } = "";
    /// <summary>Play, PGM, Replay or another event name.</summary>
    public string EventType { get; set; } = "Play";
    public string PeriodLabel { get; set; } = "";
    public string GameClock { get; set; } = "";
    public string Team { get; set; } = "";
    public string Player { get; set; } = "";
    /// <summary>Replay mark-in, seconds back from the live edge.</summary>
    public double StartBack { get; set; }
    /// <summary>Replay mark-out, seconds back from the live edge.</summary>
    public double EndBack { get; set; }
    public List<string> Tags { get; set; } = [];
    public List<string> RightsTags { get; set; } = [];
    public HighlightRightsState Rights { get; set; } = HighlightRightsState.Review;
    public HighlightStatus Status { get; set; } = HighlightStatus.Pending;
    public string ApprovedBy { get; set; } = "";
    public DateTimeOffset? ApprovedAt { get; set; }
    public string RejectReason { get; set; } = "";
    public DateTimeOffset DetectedAt { get; set; } = DateTimeOffset.Now;
    public int Priority { get; set; } = 3;
    public string Note { get; set; } = "";

    [JsonIgnore]
    public double Duration => Math.Abs(StartBack - EndBack);

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N"); else Id = Id.Trim();
        GameId = Clean(GameId);
        GameName = Clean(GameName);
        PlayId = Clean(PlayId);
        Label = Clean(Label);
        if (Label.Length == 0) Label = "Highlight";
        if (Label.Length > 160) Label = Label[..160];
        ClipPath = Clean(ClipPath);
        EventType = Clean(EventType);
        if (EventType.Length == 0) EventType = "Play";
        if (EventType.Length > 40) EventType = EventType[..40];
        PeriodLabel = Clean(PeriodLabel);
        if (PeriodLabel.Length > 40) PeriodLabel = PeriodLabel[..40];
        GameClock = Clean(GameClock);
        if (GameClock.Length > 40) GameClock = GameClock[..40];
        Team = Clean(Team);
        if (Team.Length > 80) Team = Team[..80];
        Player = Clean(Player);
        if (Player.Length > 120) Player = Player[..120];
        StartBack = double.IsFinite(StartBack) ? Math.Max(0, StartBack) : 0;
        EndBack = double.IsFinite(EndBack) ? Math.Max(0, EndBack) : 0;
        Tags = CleanList(Tags, 24);
        RightsTags = CleanList(RightsTags, 24);
        if (!Enum.IsDefined(Rights)) Rights = HighlightRightsState.Review;
        if (!Enum.IsDefined(Status)) Status = HighlightStatus.Pending;
        ApprovedBy = Clean(ApprovedBy);
        RejectReason = Clean(RejectReason);
        if (RejectReason.Length > 240) RejectReason = RejectReason[..240];
        if (DetectedAt == default) DetectedAt = DateTimeOffset.Now;
        Priority = Math.Clamp(Priority, 1, 5);
        Note = Clean(Note);
        if (Note.Length > 500) Note = Note[..500];
    }

    public HighlightCandidate Copy()
    {
        Normalize();
        return new HighlightCandidate
        {
            Id = Id, GameId = GameId, GameName = GameName, PlayId = PlayId, Label = Label,
            ClipPath = ClipPath, EventType = EventType, PeriodLabel = PeriodLabel,
            GameClock = GameClock, Team = Team, Player = Player, StartBack = StartBack,
            EndBack = EndBack, Tags = [.. Tags], RightsTags = [.. RightsTags], Rights = Rights,
            Status = Status, ApprovedBy = ApprovedBy, ApprovedAt = ApprovedAt,
            RejectReason = RejectReason, DetectedAt = DetectedAt, Priority = Priority, Note = Note
        };
    }

    public override string ToString()
    {
        var state = Status switch
        {
            HighlightStatus.Published => "PUBLISHED",
            HighlightStatus.Approved => "APPROVED",
            HighlightStatus.Rejected => "REJECTED",
            _ => "PENDING"
        };
        var clip = string.IsNullOrWhiteSpace(ClipPath) ? "no clip" : Path.GetFileName(ClipPath);
        var where = string.Join(" · ", new[] { PeriodLabel, GameClock }.Where(part => part.Length > 0));
        return $"{Label}" + (where.Length > 0 ? $" · {where}" : "") + $" · {EventType} · {clip} · {state} · rights {Rights}";
    }

    internal static string Clean(string? text) => (text ?? "").Trim();

    internal static List<string> CleanList(IEnumerable<string>? values, int cap) =>
        (values ?? []).Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(cap).ToList();
}

/// <summary>One export of an approved candidate to a social, stream or archive folder.</summary>
public sealed class HighlightExport
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string GameId { get; set; } = "";
    public string CandidateId { get; set; } = "";
    public HighlightExportTarget Target { get; set; }
    public string DestinationPath { get; set; } = "";
    public string ManifestPath { get; set; } = "";
    public string By { get; set; } = "";
    public DateTimeOffset At { get; set; } = DateTimeOffset.Now;
    public string Status { get; set; } = "Exported";
    public List<string> Outputs { get; set; } = [];
    public string Note { get; set; } = "";

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N"); else Id = Id.Trim();
        GameId = (GameId ?? "").Trim();
        CandidateId = (CandidateId ?? "").Trim();
        if (!Enum.IsDefined(Target)) Target = HighlightExportTarget.Archive;
        DestinationPath = (DestinationPath ?? "").Trim();
        ManifestPath = (ManifestPath ?? "").Trim();
        By = (By ?? "").Trim();
        if (At == default) At = DateTimeOffset.Now;
        Status = (Status ?? "").Trim();
        if (Status.Length == 0) Status = "Exported";
        Outputs = (Outputs ?? []).Where(path => !string.IsNullOrWhiteSpace(path)).Select(path => path.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Note = (Note ?? "").Trim();
        if (Note.Length > 500) Note = Note[..500];
    }

    public HighlightExport Copy()
    {
        Normalize();
        return new HighlightExport
        {
            Id = Id, GameId = GameId, CandidateId = CandidateId, Target = Target,
            DestinationPath = DestinationPath, ManifestPath = ManifestPath, By = By, At = At,
            Status = Status, Outputs = [.. Outputs], Note = Note
        };
    }

    public override string ToString() =>
        $"{Target} · {Path.GetFileName(ManifestPath)}" + (By.Length > 0 ? $" · {By}" : "") + $" · {Status}";
}

/// <summary>
/// Automatic highlight queue, rights tagging, approval and export. Candidates come from the play
/// log (scoring plays, rated plays, clipped plays) or from replay/PGM events; approved candidates
/// export a copy of the clip and a manifest into the chosen target folder.
/// </summary>
public sealed class HighlightQueue
{
    public string GameId { get; set; } = "";
    public List<HighlightCandidate> Candidates { get; set; } = [];
    public List<HighlightExport> Exports { get; set; } = [];
    public List<HighlightRightsTag> Rights { get; set; } = [];

    [JsonIgnore] public string LastError { get; set; } = "";

    [JsonIgnore]
    public string Summary
    {
        get
        {
            var pending = Candidates.Count(candidate => candidate.Status == HighlightStatus.Pending);
            var approved = Candidates.Count(candidate => candidate.Status == HighlightStatus.Approved);
            var rejected = Candidates.Count(candidate => candidate.Status == HighlightStatus.Rejected);
            var published = Candidates.Count(candidate => candidate.Status == HighlightStatus.Published);
            return $"{Candidates.Count} candidate{(Candidates.Count == 1 ? "" : "s")} · {pending} pending · {approved} approved"
                + $" · {rejected} rejected · {published} published · {Exports.Count} export{(Exports.Count == 1 ? "" : "s")}";
        }
    }

    public void Normalize()
    {
        GameId = (GameId ?? "").Trim();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<HighlightCandidate>();
        foreach (var candidate in (Candidates ?? []).Where(candidate => candidate is not null))
        {
            candidate.Normalize();
            if (candidate.GameId.Length == 0) candidate.GameId = GameId;
            if (!ids.Add(candidate.Id)) continue;
            candidates.Add(candidate);
        }
        Candidates = candidates.OrderByDescending(candidate => candidate.DetectedAt).Take(1000).ToList();
        var exportIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Exports = (Exports ?? []).Where(item => item is not null).Select(item =>
        {
            item.Normalize();
            return item;
        }).Where(item => exportIds.Add(item.Id)).Take(500).ToList();
        var rightNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Rights = (Rights ?? []).Where(tag => tag is not null).Select(tag =>
        {
            tag.Normalize();
            return tag;
        }).Where(tag => tag.Name.Length > 0 && rightNames.Add(tag.Name)).Take(64).ToList();
    }

    /// <summary>
    /// Finds highlight candidates in the play log: clips/ranges, rated plays, tagged plays and
    /// scoring-type plays. A play already in the queue (same PlayId) is not added twice.
    /// </summary>
    public List<HighlightCandidate> DetectFromPlays(IEnumerable<PlayRecord>? plays, DateTimeOffset now)
    {
        Normalize();
        var added = new List<HighlightCandidate>();
        var known = new HashSet<string>(Candidates.Select(candidate => candidate.PlayId)
            .Where(id => id.Length > 0), StringComparer.OrdinalIgnoreCase);
        foreach (var play in (plays ?? []).Where(play => play is not null))
        {
            play.Normalize();
            var interesting = play.HasRange || play.HasClip || play.Rating >= 4 || play.Tags.Count > 0
                || play.PlayType != PlayType.Other;
            if (!interesting) continue;
            var playId = play.Id;
            if (playId.Length == 0 || !known.Add(playId)) continue;
            var tags = new List<string>(play.Tags) { "Auto" };
            if (play.PlayType != PlayType.Other) tags.Add(play.PlayType.ToString());
            if (play.Rating >= 4) tags.Add($"Rating {play.Rating}");
            var candidate = new HighlightCandidate
            {
                GameId = GameId.Length > 0 ? GameId : play.GameId,
                GameName = play.GameName,
                PlayId = playId,
                Label = play.TitleLine,
                ClipPath = play.ClipPath,
                EventType = "Play",
                PeriodLabel = play.PeriodLabel,
                GameClock = play.GameClock,
                Team = play.Team,
                Player = play.PlayerName,
                StartBack = play.MarkInBack,
                EndBack = play.MarkOutBack,
                Tags = tags,
                RightsTags = [.. play.Tags],
                Status = HighlightStatus.Pending,
                DetectedAt = now,
                Priority = Math.Clamp(play.Rating, 1, 5),
                Note = play.Notes
            };
            candidate.Normalize();
            candidate.Rights = EvaluateRights(candidate, now);
            Candidates.Add(candidate);
            added.Add(candidate);
        }
        Normalize();
        return added;
    }

    /// <summary>Adds a candidate from a replay or PGM event (or another live trigger).</summary>
    public HighlightCandidate? SubmitEvent(string gameId, string gameName, string label,
        string clipPath, string eventType, IEnumerable<string>? tags, DateTimeOffset now)
    {
        Normalize();
        LastError = "";
        if (string.IsNullOrWhiteSpace(label)) { LastError = "A highlight needs a name."; return null; }
        var cleanTags = HighlightCandidate.CleanList(tags, 24);
        var candidate = new HighlightCandidate
        {
            GameId = string.IsNullOrWhiteSpace(gameId) ? GameId : gameId.Trim(),
            GameName = (gameName ?? "").Trim(),
            Label = label,
            ClipPath = clipPath,
            EventType = string.IsNullOrWhiteSpace(eventType) ? "PGM" : eventType.Trim(),
            Tags = cleanTags,
            RightsTags = [.. cleanTags],
            Status = HighlightStatus.Pending,
            DetectedAt = now,
            Priority = 3
        };
        candidate.Normalize();
        candidate.Rights = EvaluateRights(candidate, now);
        Candidates.Add(candidate);
        return candidate;
    }

    /// <summary>Checks the candidate's tags against the rights rules and updates its rights state.</summary>
    public HighlightRightsState EvaluateRights(HighlightCandidate candidate, DateTimeOffset now)
    {
        if (candidate is null) return HighlightRightsState.Blocked;
        Rights ??= [];
        var names = candidate.RightsTags.Concat(candidate.Tags)
            .Where(tag => !string.IsNullOrWhiteSpace(tag)).Select(tag => tag.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var matched = Rights.Where(rule => rule is not null && rule.Name.Length > 0 && names.Contains(rule.Name)).ToList();
        var state = HighlightRightsState.Cleared;
        if (matched.Any(rule => rule.Blocked)) state = HighlightRightsState.Blocked;
        else if (matched.Any(rule => rule.RequiresApproval && (rule.ClearedUntil is null || rule.ClearedUntil < now)))
            state = HighlightRightsState.Review;
        candidate.Rights = state;
        return state;
    }

    /// <summary>Approves a pending candidate. Blocked rights refuse the approval.</summary>
    public bool Approve(string id, string by, DateTimeOffset now)
    {
        Normalize();
        LastError = "";
        var candidate = Find(id);
        if (candidate is null) { LastError = "Highlight not found."; return false; }
        if (candidate.Status != HighlightStatus.Pending)
        {
            LastError = $"Only a pending highlight can be approved ({candidate.Status}).";
            return false;
        }
        if (EvaluateRights(candidate, now) == HighlightRightsState.Blocked)
        {
            LastError = "Rights tags block this highlight. Remove the blocked tag or clear the rule first.";
            return false;
        }
        candidate.Status = HighlightStatus.Approved;
        candidate.ApprovedBy = (by ?? "").Trim();
        candidate.ApprovedAt = now;
        candidate.RejectReason = "";
        return true;
    }

    public bool Reject(string id, string by, string reason, DateTimeOffset now)
    {
        Normalize();
        LastError = "";
        var candidate = Find(id);
        if (candidate is null) { LastError = "Highlight not found."; return false; }
        if (candidate.Status != HighlightStatus.Pending)
        {
            LastError = $"Only a pending highlight can be rejected ({candidate.Status}).";
            return false;
        }
        candidate.Status = HighlightStatus.Rejected;
        candidate.ApprovedBy = (by ?? "").Trim();
        candidate.ApprovedAt = now;
        candidate.RejectReason = (reason ?? "").Trim();
        if (candidate.RejectReason.Length > 240) candidate.RejectReason = candidate.RejectReason[..240];
        return true;
    }

    /// <summary>
    /// Exports one approved candidate: copies the clip into the target folder and writes a JSON
    /// manifest with the candidate, rights tags and export record. Returns null with LastError.
    /// </summary>
    public HighlightExport? Export(string id, HighlightExportTarget target, string destinationRoot, string by, DateTimeOffset now)
    {
        Normalize();
        LastError = "";
        var candidate = Find(id);
        if (candidate is null) { LastError = "Highlight not found."; return null; }
        if (candidate.Status != HighlightStatus.Approved)
        {
            LastError = $"Only an approved highlight can be exported ({candidate.Status}).";
            return null;
        }
        var clip = (candidate.ClipPath ?? "").Trim();
        if (clip.Length == 0 || !File.Exists(clip))
        {
            LastError = "The highlight clip is missing: " + (clip.Length == 0 ? "no clip path" : clip);
            return null;
        }
        var root = (destinationRoot ?? "").Trim();
        if (root.Length == 0) { LastError = "Choose a destination folder."; return null; }
        try
        {
            Directory.CreateDirectory(root);
            var folder = Path.Combine(root, target.ToString());
            Directory.CreateDirectory(folder);
            var extension = Path.GetExtension(clip);
            if (extension.Length == 0) extension = ".mp4";
            var copiedClip = Path.Combine(folder, $"highlight-{candidate.Id}{extension}");
            File.Copy(clip, copiedClip, overwrite: true);
            var manifestPath = Path.Combine(folder, $"highlight-{candidate.Id}.json");
            var export = new HighlightExport
            {
                GameId = candidate.GameId,
                CandidateId = candidate.Id,
                Target = target,
                DestinationPath = folder,
                ManifestPath = manifestPath,
                By = (by ?? "").Trim(),
                At = now,
                Status = "Exported",
                Outputs = [copiedClip, manifestPath],
                Note = $"Rights: {candidate.Rights}"
            };
            export.Normalize();
            var manifest = new
            {
                schema = 1,
                exportedAt = now,
                exportedBy = export.By,
                target = target.ToString(),
                candidate = candidate.Copy(),
                rightsTags = candidate.RightsTags.ToList(),
                clip = new { source = clip, exported = copiedClip, bytes = new FileInfo(copiedClip).Length },
                export
            };
            var options = new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNameCaseInsensitive = true,
                Converters = { new JsonStringEnumConverter() }
            };
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, options));
            candidate.Status = HighlightStatus.Published;
            if (candidate.ApprovedAt is null) candidate.ApprovedAt = now;
            Exports.Add(export);
            return export;
        }
        catch (Exception ex)
        {
            LastError = "Export failed: " + ex.Message;
            return null;
        }
    }

    /// <summary>Exports every approved candidate to one target folder.</summary>
    public List<HighlightExport> ExportApproved(HighlightExportTarget target, string destinationRoot, string by, DateTimeOffset now)
    {
        Normalize();
        var exports = new List<HighlightExport>();
        foreach (var candidate in Candidates.Where(candidate => candidate.Status == HighlightStatus.Approved).ToList())
            if (Export(candidate.Id, target, destinationRoot, by, now) is { } export) exports.Add(export);
        return exports;
    }

    public bool AddRightsTag(HighlightRightsTag tag)
    {
        Normalize();
        LastError = "";
        if (tag is null) return false;
        tag.Normalize();
        if (tag.Name.Length == 0) { LastError = "A rights tag needs a name."; return false; }
        var existing = Rights.FirstOrDefault(item => string.Equals(item.Name, tag.Name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            existing.Blocked = tag.Blocked;
            existing.RequiresApproval = tag.RequiresApproval;
            existing.ClearedUntil = tag.ClearedUntil;
        }
        else Rights.Add(tag.Copy());
        return true;
    }

    public bool RemoveRightsTag(string name)
    {
        Normalize();
        LastError = "";
        var clean = (name ?? "").Trim();
        if (clean.Length == 0) { LastError = "Choose a rights tag to remove."; return false; }
        var removed = Rights.RemoveAll(tag => string.Equals(tag.Name, clean, StringComparison.OrdinalIgnoreCase)) > 0;
        if (!removed) LastError = "Rights tag not found.";
        return removed;
    }

    HighlightCandidate? Find(string? id)
    {
        var key = (id ?? "").Trim();
        return Candidates.FirstOrDefault(candidate => string.Equals(candidate.Id, key, StringComparison.OrdinalIgnoreCase));
    }
}
