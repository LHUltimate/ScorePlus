using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Scoreboard.Core;

// Stage 4 — Touchline: coaches and analysts on a tablet, online or offline.
// Everything here is plain data and file logic (no WPF), so the desktop remote server,
// the tablet review client and the core tests all use the same rules.

/// <summary>Which surface the browser review client is showing: the existing live remote,
/// the review library client, or the simplified coach view.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ReviewClientMode
{
    LiveControl,
    Review,
    Coach
}

/// <summary>One older body of a frame note, kept when another client saved a later edit.</summary>
public sealed class NoteRevision
{
    public string Body { get; set; } = "";
    public string Author { get; set; } = "";
    public DateTimeOffset SavedUtc { get; set; } = DateTimeOffset.UtcNow;

    public NoteRevision Copy() => new() { Body = Body, Author = Author, SavedUtc = SavedUtc };

    public void Normalize()
    {
        Body = (Body ?? "").Trim();
        if (Body.Length > 4000) Body = Body[..4000];
        Author = (Author ?? "").Trim();
        if (Author.Length > 80) Author = Author[..80];
        if (SavedUtc == default) SavedUtc = DateTimeOffset.UtcNow;
    }
}

/// <summary>A comment anchored to one play and one frame, with replies, mentions and read state.</summary>
public sealed class FrameNote
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string GameId { get; set; } = "";
    public string PlayId { get; set; } = "";
    /// <summary>Zero-based frame inside the play. Replies usually point at the same frame.</summary>
    public int Frame { get; set; }
    /// <summary>Empty for a top-level note; the parent note id for a threaded reply.</summary>
    public string ParentId { get; set; } = "";
    public string Body { get; set; } = "";
    public string Author { get; set; } = "";
    public List<string> Mentions { get; set; } = [];
    public List<string> ReadBy { get; set; } = [];
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public bool Deleted { get; set; }
    /// <summary>True when this note was added by a coach to mark the play for review on the desk.</summary>
    public bool ReviewRequest { get; set; }
    public List<NoteRevision> Revisions { get; set; } = [];

    [JsonIgnore] public bool IsReply => !string.IsNullOrWhiteSpace(ParentId);
    [JsonIgnore] public bool IsRoot => string.IsNullOrWhiteSpace(ParentId);

    public void Normalize()
    {
        Id = string.IsNullOrWhiteSpace(Id) ? Guid.NewGuid().ToString("N") : Id.Trim();
        if (Id.Length > 80) Id = Id[..80];
        GameId = Clean(GameId, 120);
        PlayId = Clean(PlayId, 120);
        ParentId = Clean(ParentId, 80);
        if (string.Equals(ParentId, Id, StringComparison.OrdinalIgnoreCase)) ParentId = "";
        Frame = Math.Clamp(Frame, 0, 9_999_999);
        Body = (Body ?? "").Trim();
        if (Body.Length > 4000) Body = Body[..4000];
        Author = Clean(Author, 80);
        Mentions = CleanList(Mentions, 24, 80);
        ReadBy = CleanList(ReadBy, 200, 80);
        if (CreatedUtc == default) CreatedUtc = UpdatedUtc == default ? DateTimeOffset.UtcNow : UpdatedUtc;
        if (UpdatedUtc == default) UpdatedUtc = CreatedUtc;
        if (Deleted) { Mentions = []; }
        Revisions = (Revisions ?? []).Where(revision => revision is not null)
            .Select(revision => { revision.Normalize(); return revision; })
            .Where(revision => revision.Body.Length > 0)
            .OrderBy(revision => revision.SavedUtc)
            .TakeLast(20).ToList();
    }

    public FrameNote Copy()
    {
        Normalize();
        return new FrameNote
        {
            Id = Id, GameId = GameId, PlayId = PlayId, Frame = Frame, ParentId = ParentId,
            Body = Body, Author = Author, Mentions = Mentions.ToList(), ReadBy = ReadBy.ToList(),
            CreatedUtc = CreatedUtc, UpdatedUtc = UpdatedUtc, Deleted = Deleted, ReviewRequest = ReviewRequest,
            Revisions = Revisions.Select(revision => revision.Copy()).ToList()
        };
    }

    public override string ToString() => Deleted ? "[deleted note]" : Body;

    static string Clean(string? value, int max)
    {
        var text = (value ?? "").Trim();
        return text.Length <= max ? text : text[..max];
    }

    static List<string> CleanList(IEnumerable<string>? values, int maxItems, int maxLength)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in values ?? [])
        {
            var text = Clean(raw, maxLength).TrimStart('@').Trim();
            if (text.Length == 0 || !seen.Add(text)) continue;
            list.Add(text);
            if (list.Count >= maxItems) break;
        }
        return list;
    }
}

/// <summary>Rules for frame notes: mentions, "notes on me", read state and conflict-free merging.</summary>
public static class FrameNotes
{
    static readonly Regex MentionPattern = new(
        "(?<![\\w@])@(?:\"([^\"]{1,80})\"|([A-Za-z0-9_.\\-]{1,80}))",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Names mentioned with @name or @"First Last" in a note body, in order and unique.</summary>
    public static List<string> ParseMentions(string? body)
    {
        var found = new List<string>();
        if (string.IsNullOrEmpty(body)) return found;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in MentionPattern.Matches(body))
        {
            var name = (match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value).Trim();
            if (name.Length == 0 || !seen.Add(name)) continue;
            found.Add(name);
            if (found.Count >= 24) break;
        }
        return found;
    }

    /// <summary>True when the note mentions the given person, or their name is addressed with @.</summary>
    public static bool IsOnMe(FrameNote? note, string? person)
    {
        if (note is null || note.Deleted || string.IsNullOrWhiteSpace(person)) return false;
        var name = person.Trim().TrimStart('@').Trim();
        if (name.Length == 0) return false;
        if (note.Mentions.Any(mention => string.Equals(mention.TrimStart('@'), name, StringComparison.OrdinalIgnoreCase)))
            return true;
        return note.Body.Contains("@" + name, StringComparison.OrdinalIgnoreCase);
    }

    public static List<FrameNote> Filter(IEnumerable<FrameNote>? notes, string? playId = null,
        int? frame = null, bool includeDeleted = false)
    {
        var query = (notes ?? []).Where(note => note is not null);
        if (!includeDeleted) query = query.Where(note => !note.Deleted);
        if (!string.IsNullOrWhiteSpace(playId))
        {
            var id = playId.Trim();
            query = query.Where(note => string.Equals(note.PlayId, id, StringComparison.OrdinalIgnoreCase));
        }
        if (frame is { } wanted) query = query.Where(note => note.Frame == wanted);
        return query.OrderBy(note => note.CreatedUtc).ThenBy(note => note.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static List<FrameNote> FilterOnMe(IEnumerable<FrameNote>? notes, string? person,
        string? playId = null, int? frame = null, bool includeDeleted = false) =>
        Filter(notes, playId, frame, includeDeleted).Where(note => IsOnMe(note, person)).ToList();

    /// <summary>Notes that mention a player or play, used by the player page.</summary>
    public static List<FrameNote> ForPlayer(IEnumerable<FrameNote>? notes, string? playerName,
        IEnumerable<string>? playIds = null)
    {
        var ids = (playIds ?? []).Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = (playerName ?? "").Trim();
        if (name.Length == 0 && ids.Count == 0) return [];
        return (notes ?? []).Where(note => note is not null && !note.Deleted)
            .Where(note => ids.Contains(note.PlayId) || IsOnMe(note, name)
                || note.Body.Contains(name, StringComparison.OrdinalIgnoreCase))
            .OrderBy(note => note.CreatedUtc).ToList();
    }

    public static bool MarkRead(FrameNote? note, string? person)
    {
        if (note is null || string.IsNullOrWhiteSpace(person)) return false;
        var name = person.Trim();
        if (note.ReadBy.Any(reader => string.Equals(reader, name, StringComparison.OrdinalIgnoreCase))) return false;
        note.ReadBy.Add(name);
        note.Normalize();
        return true;
    }

    public static bool MarkUnread(FrameNote? note, string? person)
    {
        if (note is null || string.IsNullOrWhiteSpace(person)) return false;
        return note.ReadBy.RemoveAll(reader => string.Equals(reader, person.Trim(), StringComparison.OrdinalIgnoreCase)) > 0;
    }

    public static bool IsReadBy(FrameNote? note, string? person) =>
        note is not null && !string.IsNullOrWhiteSpace(person)
        && note.ReadBy.Any(reader => string.Equals(reader, person.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Merges an edit from another client. The later edit (by UpdatedUtc) becomes the live body;
    /// the earlier body is kept as a revision, so two clients editing the same note never lose
    /// the later edit and the older one is still readable. Neither input is modified.
    /// </summary>
    public static FrameNote MergeEdit(FrameNote existing, FrameNote incoming)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(incoming);
        var oldCopy = existing.Copy();
        var newCopy = incoming.Copy();
        if (string.IsNullOrWhiteSpace(newCopy.Id)) newCopy.Id = oldCopy.Id;
        if (!string.Equals(newCopy.Id, oldCopy.Id, StringComparison.OrdinalIgnoreCase))
            newCopy.Id = oldCopy.Id;
        if (string.IsNullOrWhiteSpace(newCopy.GameId)) newCopy.GameId = oldCopy.GameId;
        if (string.IsNullOrWhiteSpace(newCopy.PlayId)) newCopy.PlayId = oldCopy.PlayId;
        if (newCopy.Frame == 0 && oldCopy.Frame != 0) newCopy.Frame = oldCopy.Frame;
        if (string.IsNullOrWhiteSpace(newCopy.ParentId)) newCopy.ParentId = oldCopy.ParentId;
        if (string.IsNullOrWhiteSpace(newCopy.Author)) newCopy.Author = oldCopy.Author;
        if (newCopy.UpdatedUtc == default) newCopy.UpdatedUtc = oldCopy.UpdatedUtc == default ? DateTimeOffset.UtcNow : oldCopy.UpdatedUtc;
        if (oldCopy.UpdatedUtc == default) oldCopy.UpdatedUtc = oldCopy.CreatedUtc;
        // Mentions are derived from the body so a client cannot upload stale or extra mentions.
        newCopy.Mentions = ParseMentions(newCopy.Body);
        oldCopy.Mentions = ParseMentions(oldCopy.Body);
        var incomingIsLater = newCopy.UpdatedUtc.UtcDateTime >= oldCopy.UpdatedUtc.UtcDateTime;
        var winner = incomingIsLater ? newCopy : oldCopy;
        var loser = incomingIsLater ? oldCopy : newCopy;
        var merged = winner.Copy();
        merged.Id = oldCopy.Id;
        merged.GameId = string.IsNullOrWhiteSpace(winner.GameId) ? oldCopy.GameId : winner.GameId;
        merged.PlayId = string.IsNullOrWhiteSpace(winner.PlayId) ? oldCopy.PlayId : winner.PlayId;
        merged.Frame = winner.Frame != 0 || oldCopy.Frame == 0 ? winner.Frame : oldCopy.Frame;
        merged.ParentId = string.IsNullOrWhiteSpace(winner.ParentId) ? oldCopy.ParentId : winner.ParentId;
        merged.CreatedUtc = oldCopy.CreatedUtc == default ? winner.CreatedUtc : oldCopy.CreatedUtc;
        merged.UpdatedUtc = winner.UpdatedUtc;
        merged.Deleted = winner.Deleted;
        merged.ReadBy = CleanRead(oldCopy.ReadBy.Concat(newCopy.ReadBy));
        var revisions = oldCopy.Revisions.Concat(newCopy.Revisions)
            .Where(revision => revision is not null)
            .Select(revision => revision.Copy())
            .Where(revision => revision.Body.Length > 0 && !string.Equals(revision.Body, merged.Body, StringComparison.Ordinal))
            .OrderBy(revision => revision.SavedUtc)
            .ToList();
        // Keep the previous primary body as a revision whenever the body changed. Even when the
        // stale incoming edit is older, its body is preserved for the history.
        AddRevision(revisions, oldCopy.Body, oldCopy.Author, oldCopy.UpdatedUtc, merged.Body);
        AddRevision(revisions, newCopy.Body, newCopy.Author, newCopy.UpdatedUtc, merged.Body);
        if (loser.Body.Length > 0 && !string.Equals(loser.Body, merged.Body, StringComparison.Ordinal))
            AddRevision(revisions, loser.Body, loser.Author, loser.UpdatedUtc, merged.Body);
        merged.Revisions = revisions
            .GroupBy(revision => revision.SavedUtc.UtcTicks + "|" + revision.Body, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderBy(revision => revision.SavedUtc)
            .TakeLast(20).ToList();
        merged.Normalize();
        return merged;
    }

    static void AddRevision(List<NoteRevision> revisions, string? body, string? author,
        DateTimeOffset savedUtc, string currentBody)
    {
        var text = (body ?? "").Trim();
        if (text.Length == 0 || string.Equals(text, currentBody, StringComparison.Ordinal)) return;
        revisions.Add(new NoteRevision
        {
            Body = text, Author = (author ?? "").Trim(),
            SavedUtc = savedUtc == default ? DateTimeOffset.UtcNow : savedUtc
        });
    }

    static List<string> CleanRead(IEnumerable<string> values)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        foreach (var value in values)
        {
            var clean = (value ?? "").Trim();
            if (clean.Length == 0 || clean.Length > 80 || !seen.Add(clean)) continue;
            list.Add(clean);
            if (list.Count >= 200) break;
        }
        return list;
    }
}

/// <summary>One participant following a shared review session.</summary>
public sealed class SessionParticipant
{
    public string ClientId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Role { get; set; } = "review";
    public DateTimeOffset JoinedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastSeenUtc { get; set; } = DateTimeOffset.UtcNow;
    public bool Online { get; set; } = true;

    public void Normalize()
    {
        ClientId = (ClientId ?? "").Trim();
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = ClientId.Length > 0 ? ClientId : "Guest";
        if (Name.Length > 80) Name = Name[..80];
        Role = string.IsNullOrWhiteSpace(Role) ? "review" : Role.Trim().ToLowerInvariant();
        if (Role.Length > 24) Role = Role[..24];
        if (ClientId.Length > 80) ClientId = ClientId[..80];
        if (JoinedUtc == default) JoinedUtc = DateTimeOffset.UtcNow;
        if (LastSeenUtc == default) LastSeenUtc = JoinedUtc;
    }

    public SessionParticipant Copy() => new()
    {
        ClientId = ClientId, Name = Name, Role = Role, JoinedUtc = JoinedUtc,
        LastSeenUtc = LastSeenUtc, Online = Online
    };

    public override string ToString() => Name;
}

/// <summary>The shared playhead and pointer for several people watching one cutup or play together.</summary>
public sealed class SharedReviewSession
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string GameId { get; set; } = "";
    public string CutupId { get; set; } = "";
    public string PlayId { get; set; } = "";
    public string PlayTitle { get; set; } = "";
    public int PlayIndex { get; set; }
    public int Frame { get; set; }
    public double PositionSeconds { get; set; }
    public bool Playing { get; set; }
    public string Driver { get; set; } = "";
    public double PointerX { get; set; } = 0.5;
    public double PointerY { get; set; } = 0.5;
    public bool PointerVisible { get; set; }
    public string PointerLabel { get; set; } = "";
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<SessionParticipant> Participants { get; set; } = [];

    public void Normalize()
    {
        Id = string.IsNullOrWhiteSpace(Id) ? Guid.NewGuid().ToString("N") : Id.Trim();
        if (Id.Length > 80) Id = Id[..80];
        GameId = (GameId ?? "").Trim();
        CutupId = (CutupId ?? "").Trim();
        PlayId = (PlayId ?? "").Trim();
        PlayTitle = (PlayTitle ?? "").Trim();
        if (PlayTitle.Length > 160) PlayTitle = PlayTitle[..160];
        PlayIndex = Math.Clamp(PlayIndex, 0, 100_000);
        Frame = Math.Clamp(Frame, 0, 9_999_999);
        PositionSeconds = double.IsFinite(PositionSeconds) ? Math.Clamp(PositionSeconds, 0, 86_400) : 0;
        Driver = (Driver ?? "").Trim();
        if (Driver.Length > 80) Driver = Driver[..80];
        PointerX = double.IsFinite(PointerX) ? Math.Clamp(PointerX, 0, 1) : 0.5;
        PointerY = double.IsFinite(PointerY) ? Math.Clamp(PointerY, 0, 1) : 0.5;
        PointerLabel = (PointerLabel ?? "").Trim();
        if (PointerLabel.Length > 80) PointerLabel = PointerLabel[..80];
        if (UpdatedUtc == default) UpdatedUtc = DateTimeOffset.UtcNow;
        Participants = (Participants ?? []).Where(participant => participant is not null)
            .Select(participant => { participant.Normalize(); return participant; })
            .GroupBy(participant => participant.ClientId.Length > 0 ? participant.ClientId : participant.Name,
                StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(participant => participant.LastSeenUtc).First())
            .Take(64).ToList();
    }

    public SharedReviewSession Copy()
    {
        Normalize();
        return new SharedReviewSession
        {
            Id = Id, GameId = GameId, CutupId = CutupId, PlayId = PlayId, PlayTitle = PlayTitle,
            PlayIndex = PlayIndex, Frame = Frame, PositionSeconds = PositionSeconds, Playing = Playing,
            Driver = Driver, PointerX = PointerX, PointerY = PointerY, PointerVisible = PointerVisible,
            PointerLabel = PointerLabel, UpdatedUtc = UpdatedUtc,
            Participants = Participants.Select(participant => participant.Copy()).ToList()
        };
    }

    public SessionParticipant Join(string? clientId, string? name, string? role = "review")
    {
        Normalize();
        var id = (clientId ?? "").Trim();
        var cleanName = (name ?? "").Trim();
        var participant = Participants.FirstOrDefault(item =>
            (id.Length > 0 && string.Equals(item.ClientId, id, StringComparison.OrdinalIgnoreCase))
            || (id.Length == 0 && string.Equals(item.Name, cleanName, StringComparison.OrdinalIgnoreCase)));
        if (participant is null)
        {
            participant = new SessionParticipant { ClientId = id, Name = cleanName, Role = role ?? "review" };
            Participants.Add(participant);
        }
        participant.Name = cleanName.Length > 0 ? cleanName : participant.Name;
        participant.Online = true;
        participant.LastSeenUtc = DateTimeOffset.UtcNow;
        if (!string.IsNullOrWhiteSpace(role)) participant.Role = role.Trim().ToLowerInvariant();
        Normalize();
        return participant;
    }

    public bool Leave(string? clientId)
    {
        var id = (clientId ?? "").Trim();
        if (id.Length == 0) return false;
        var participant = Participants.FirstOrDefault(item =>
            string.Equals(item.ClientId, id, StringComparison.OrdinalIgnoreCase));
        if (participant is null) return false;
        participant.Online = false;
        participant.LastSeenUtc = DateTimeOffset.UtcNow;
        return true;
    }
}

/// <summary>One play in a team playbook: a diagram built from the existing telestration marks,
/// assignments per position and links to logged plays or clips.</summary>
public sealed class PlaybookPlay
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "New play";
    public PlayType PlayType { get; set; } = PlayType.Other;
    public string Formation { get; set; } = "";
    public string Offense { get; set; } = "";
    public string Defense { get; set; } = "";
    public string AssignmentNotes { get; set; } = "";
    public Dictionary<string, string> Assignments { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<AnnotationMark> Diagram { get; set; } = [];
    public List<string> LinkedPlayIds { get; set; } = [];
    public List<string> LinkedClipPaths { get; set; } = [];
    public List<string> Tags { get; set; } = [];
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public void Normalize()
    {
        Id = string.IsNullOrWhiteSpace(Id) ? Guid.NewGuid().ToString("N") : Id.Trim();
        if (Id.Length > 80) Id = Id[..80];
        Name = Clean(Name, 120);
        if (Name.Length == 0) Name = "New play";
        if (!Enum.IsDefined(PlayType)) PlayType = PlayType.Other;
        Formation = Clean(Formation, 80);
        Offense = Clean(Offense, 80);
        Defense = Clean(Defense, 80);
        AssignmentNotes = (AssignmentNotes ?? "").Trim();
        if (AssignmentNotes.Length > 4000) AssignmentNotes = AssignmentNotes[..4000];
        var assignments = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in Assignments ?? [])
        {
            var key = Clean(pair.Key, 40);
            var value = Clean(pair.Value, 600);
            if (key.Length == 0) continue;
            assignments[key] = value;
        }
        Assignments = assignments;
        Diagram = (Diagram ?? []).Where(mark => mark is not null).Select(mark =>
        {
            mark.Normalize();
            return mark;
        }).Take(200).ToList();
        LinkedPlayIds = CleanList(LinkedPlayIds, 200, 120);
        LinkedClipPaths = CleanList(LinkedClipPaths, 100, 500);
        Tags = CleanList(Tags, 24, 60);
        if (CreatedUtc == default) CreatedUtc = UpdatedUtc == default ? DateTimeOffset.UtcNow : UpdatedUtc;
        if (UpdatedUtc == default) UpdatedUtc = CreatedUtc;
    }

    public PlaybookPlay Copy()
    {
        Normalize();
        return new PlaybookPlay
        {
            Id = Id, Name = Name, PlayType = PlayType, Formation = Formation, Offense = Offense,
            Defense = Defense, AssignmentNotes = AssignmentNotes,
            Assignments = new Dictionary<string, string>(Assignments, StringComparer.OrdinalIgnoreCase),
            Diagram = Diagram.Select(mark => mark.Copy()).ToList(),
            LinkedPlayIds = LinkedPlayIds.ToList(), LinkedClipPaths = LinkedClipPaths.ToList(),
            Tags = Tags.ToList(), CreatedUtc = CreatedUtc, UpdatedUtc = UpdatedUtc
        };
    }

    public override string ToString() => Name;

    static string Clean(string? value, int max)
    {
        var text = (value ?? "").Trim();
        return text.Length <= max ? text : text[..max];
    }

    static List<string> CleanList(IEnumerable<string>? values, int maxItems, int maxLength)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in values ?? [])
        {
            var clean = Clean(value, maxLength);
            if (clean.Length == 0 || !seen.Add(clean)) continue;
            list.Add(clean);
            if (list.Count >= maxItems) break;
        }
        return list;
    }
}

/// <summary>A team playbook that imports and exports as one `.spbook` file.</summary>
public sealed class PlaybookDocument
{
    public const string FormatName = "ScorePlus Playbook";
    public const int CurrentVersion = 1;
    public const string Extension = ".spbook";
    public const string FileFilter = "ScorePlus Playbook (*.spbook)|*.spbook";

    public string Format { get; set; } = FormatName;
    public int Version { get; set; } = CurrentVersion;
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Playbook";
    public string TeamId { get; set; } = "";
    public string TeamName { get; set; } = "";
    public string Description { get; set; } = "";
    public List<PlaybookPlay> Plays { get; set; } = [];
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public void Normalize()
    {
        Format = FormatName;
        if (Version < 1) Version = CurrentVersion;
        Id = string.IsNullOrWhiteSpace(Id) ? Guid.NewGuid().ToString("N") : Id.Trim();
        if (Id.Length > 80) Id = Id[..80];
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = "Playbook";
        if (Name.Length > 120) Name = Name[..120];
        TeamId = (TeamId ?? "").Trim();
        if (TeamId.Length > 80) TeamId = TeamId[..80];
        TeamName = (TeamName ?? "").Trim();
        if (TeamName.Length > 120) TeamName = TeamName[..120];
        Description = (Description ?? "").Trim();
        if (Description.Length > 2000) Description = Description[..2000];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Plays = (Plays ?? []).Where(play => play is not null).Select(play =>
        {
            play.Normalize();
            return play;
        }).Where(play => seen.Add(play.Id)).Take(500).ToList();
        if (CreatedUtc == default) CreatedUtc = UpdatedUtc == default ? DateTimeOffset.UtcNow : UpdatedUtc;
        if (UpdatedUtc == default) UpdatedUtc = CreatedUtc;
    }

    public PlaybookDocument Copy()
    {
        Normalize();
        return new PlaybookDocument
        {
            Format = Format, Version = Version, Id = Id, Name = Name, TeamId = TeamId,
            TeamName = TeamName, Description = Description, Plays = Plays.Select(play => play.Copy()).ToList(),
            CreatedUtc = CreatedUtc, UpdatedUtc = UpdatedUtc
        };
    }

    public PlaybookPlay? FindPlay(string? id) => Plays.FirstOrDefault(play =>
        string.Equals(play.Id, id, StringComparison.OrdinalIgnoreCase));

    public PlaybookPlay SavePlay(PlaybookPlay play)
    {
        ArgumentNullException.ThrowIfNull(play);
        play.Normalize();
        var existing = Plays.FindIndex(item => string.Equals(item.Id, play.Id, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0)
        {
            play.CreatedUtc = Plays[existing].CreatedUtc;
            play.UpdatedUtc = DateTimeOffset.UtcNow;
            Plays[existing] = play;
        }
        else
        {
            Plays.Add(play);
        }
        UpdatedUtc = DateTimeOffset.UtcNow;
        return play;
    }

    public bool DeletePlay(string id) => Plays.RemoveAll(play =>
        string.Equals(play.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;

    public override string ToString() => Name;
}

/// <summary>Reads and writes the single-file playbook used to move a team's playbook between machines.</summary>
public static class PlaybookFiles
{
    static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Serialize(PlaybookDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        document.Normalize();
        return JsonSerializer.Serialize(document, JsonOptions);
    }

    public static PlaybookDocument? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var document = JsonSerializer.Deserialize<PlaybookDocument>(json, JsonOptions);
            if (document is null || !string.Equals(document.Format, PlaybookDocument.FormatName, StringComparison.OrdinalIgnoreCase))
                return null;
            if (document.Version > PlaybookDocument.CurrentVersion) return null;
            document.Normalize();
            return document;
        }
        catch { return null; }
    }

    public static void Save(string path, PlaybookDocument document)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(document);
        var folder = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
        var temp = path + ".tmp";
        try
        {
            File.WriteAllText(temp, Serialize(document), new UTF8Encoding(false));
            File.Move(temp, path, true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    public static PlaybookDocument? Load(string path)
    {
        try { return File.Exists(path) ? Parse(File.ReadAllText(path)) : null; }
        catch { return null; }
    }

    /// <summary>Imports a playbook from another path as a new id so importing the same file twice
    /// does not overwrite the copy already in the store.</summary>
    public static PlaybookDocument? Import(string path, bool newId = false)
    {
        var document = Load(path);
        if (document is null || !newId) return document;
        document.Id = Guid.NewGuid().ToString("N");
        document.Name = document.Name + " copy";
        document.Normalize();
        return document;
    }
}

/// <summary>One ordered segment of a practice script: a drill or play with a linked clip and time.</summary>
public sealed class PracticeScriptSegment
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Play";
    public string PlayId { get; set; } = "";
    public string PlaybookPlayId { get; set; } = "";
    public string ClipPath { get; set; } = "";
    public int Seconds { get; set; } = 300;
    public string Notes { get; set; } = "";

    public void Normalize()
    {
        Id = string.IsNullOrWhiteSpace(Id) ? Guid.NewGuid().ToString("N") : Id.Trim();
        if (Id.Length > 80) Id = Id[..80];
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = "Play";
        if (Name.Length > 80) Name = Name[..80];
        PlayId = (PlayId ?? "").Trim();
        if (PlayId.Length > 120) PlayId = PlayId[..120];
        PlaybookPlayId = (PlaybookPlayId ?? "").Trim();
        if (PlaybookPlayId.Length > 80) PlaybookPlayId = PlaybookPlayId[..80];
        ClipPath = (ClipPath ?? "").Trim();
        if (ClipPath.Length > 500) ClipPath = ClipPath[..500];
        Seconds = Math.Clamp(Seconds, 5, 3600);
        Notes = (Notes ?? "").Trim();
        if (Notes.Length > 2000) Notes = Notes[..2000];
    }

    public PracticeScriptSegment Copy()
    {
        Normalize();
        return new PracticeScriptSegment
        {
            Id = Id, Name = Name, PlayId = PlayId, PlaybookPlayId = PlaybookPlayId,
            ClipPath = ClipPath, Seconds = Seconds, Notes = Notes
        };
    }

    public override string ToString() => Name;
}

/// <summary>An ordered practice plan with next/previous navigation and a linked clip per play.</summary>
public sealed class PracticeScript
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Practice script";
    public string Notes { get; set; } = "";
    public List<PracticeScriptSegment> Segments { get; set; } = [];
    /// <summary>The segment currently selected. Never serialized to the browser as an index lock;
    /// each client keeps its own place locally, but the stored plan remembers where it was left.</summary>
    public int CurrentIndex { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public void Normalize()
    {
        Id = string.IsNullOrWhiteSpace(Id) ? Guid.NewGuid().ToString("N") : Id.Trim();
        if (Id.Length > 80) Id = Id[..80];
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = "Practice script";
        if (Name.Length > 120) Name = Name[..120];
        Notes = (Notes ?? "").Trim();
        if (Notes.Length > 2000) Notes = Notes[..2000];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Segments = (Segments ?? []).Where(segment => segment is not null).Select(segment =>
        {
            segment.Normalize();
            return segment;
        }).Where(segment => seen.Add(segment.Id)).Take(200).ToList();
        CurrentIndex = Math.Clamp(CurrentIndex, 0, Math.Max(0, Segments.Count - 1));
        if (CreatedUtc == default) CreatedUtc = UpdatedUtc == default ? DateTimeOffset.UtcNow : UpdatedUtc;
        if (UpdatedUtc == default) UpdatedUtc = CreatedUtc;
    }

    public PracticeScript Copy()
    {
        Normalize();
        return new PracticeScript
        {
            Id = Id, Name = Name, Notes = Notes, CurrentIndex = CurrentIndex,
            Segments = Segments.Select(segment => segment.Copy()).ToList(),
            CreatedUtc = CreatedUtc, UpdatedUtc = UpdatedUtc
        };
    }

    [JsonIgnore] public int Count => Segments.Count;
    [JsonIgnore] public int TotalSeconds => Segments.Sum(segment => Math.Max(0, segment.Seconds));
    [JsonIgnore] public PracticeScriptSegment? Current =>
        Segments.Count == 0 ? null : Segments[Math.Clamp(CurrentIndex, 0, Segments.Count - 1)];

    /// <summary>Moves to the next segment. Returns null at the end unless loop is true.</summary>
    public PracticeScriptSegment? Next(bool loop = false)
    {
        Normalize();
        if (Segments.Count == 0) return null;
        if (CurrentIndex + 1 < Segments.Count) { CurrentIndex++; return Current; }
        if (!loop) return null;
        CurrentIndex = 0;
        return Current;
    }

    /// <summary>Moves to the previous segment. Returns null at the start unless loop is true.</summary>
    public PracticeScriptSegment? Previous(bool loop = false)
    {
        Normalize();
        if (Segments.Count == 0) return null;
        if (CurrentIndex > 0) { CurrentIndex--; return Current; }
        if (!loop) return null;
        CurrentIndex = Segments.Count - 1;
        return Current;
    }

    public PracticeScriptSegment? MoveTo(int index)
    {
        Normalize();
        if (Segments.Count == 0) return null;
        CurrentIndex = Math.Clamp(index, 0, Segments.Count - 1);
        return Current;
    }

    public PracticeScriptSegment SaveSegment(PracticeScriptSegment segment)
    {
        ArgumentNullException.ThrowIfNull(segment);
        segment.Normalize();
        var existing = Segments.FindIndex(item => string.Equals(item.Id, segment.Id, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0) Segments[existing] = segment;
        else Segments.Add(segment);
        UpdatedUtc = DateTimeOffset.UtcNow;
        Normalize();
        return segment;
    }

    public bool DeleteSegment(string id) => Segments.RemoveAll(segment =>
        string.Equals(segment.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;

    public override string ToString() => Name;
}

/// <summary>One line of a player's tendencies shown on their page.</summary>
public sealed class PlayerTrendRow
{
    public string Label { get; set; } = "";
    public string Value { get; set; } = "";
    public int Count { get; set; }
    public double? Percentage { get; set; }
}

/// <summary>A player's plays, notes, drawings and simple tendencies in one shareable page.</summary>
public sealed class PlayerPage
{
    public string GameId { get; set; } = "";
    public string PlayerId { get; set; } = "";
    public string PlayerName { get; set; } = "";
    public string Team { get; set; } = "";
    public string Opponent { get; set; } = "";
    public List<PlayRecord> Plays { get; set; } = [];
    public List<FrameNote> Notes { get; set; } = [];
    public List<AnnotationMark> Drawings { get; set; } = [];
    public List<PlayerTrendRow> Tendencies { get; set; } = [];
    public DateTimeOffset GeneratedUtc { get; set; } = DateTimeOffset.UtcNow;

    public PlayerPage Copy()
    {
        return new PlayerPage
        {
            GameId = GameId, PlayerId = PlayerId, PlayerName = PlayerName, Team = Team, Opponent = Opponent,
            Plays = Plays.Select(play => play.Copy()).ToList(),
            Notes = Notes.Select(note => note.Copy()).ToList(),
            Drawings = Drawings.Select(mark => mark.Copy()).ToList(),
            Tendencies = Tendencies.Select(row => new PlayerTrendRow
            {
                Label = row.Label, Value = row.Value, Count = row.Count, Percentage = row.Percentage
            }).ToList(),
            GeneratedUtc = GeneratedUtc
        };
    }

    /// <summary>Builds a player page from the review library, touchline notes and optional drawings.</summary>
    public static PlayerPage Build(ReviewLibraryDocument library, TouchlineDocument? touchline,
        string? playerId, string? playerName, string? team = null,
        IEnumerable<AnnotationDocument>? drawings = null)
    {
        ArgumentNullException.ThrowIfNull(library);
        library.Normalize();
        var name = (playerName ?? "").Trim();
        var id = (playerId ?? "").Trim();
        var page = new PlayerPage
        {
            GameId = library.GameId, PlayerId = id, PlayerName = name, Team = (team ?? "").Trim(),
            GeneratedUtc = DateTimeOffset.UtcNow
        };
        bool Matches(PlayRecord play)
        {
            if (name.Length == 0) return false;
            return Contains(play.PlayerName, name) || Contains(play.SelectedPlayer, name)
                || play.Teammates.Any(teammate => Contains(teammate, name));
        }
        var plays = library.Plays.Where(Matches).OrderBy(play => play.Sequence).ToList();
        page.Plays = plays;
        page.Opponent = plays.Select(play => play.Opponent).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "";
        if (page.Team.Length == 0)
            page.Team = plays.Select(play => play.Team).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "";
        if (name.Length == 0 && plays.Count > 0)
            page.PlayerName = plays[0].PlayerName;
        var playIds = plays.Select(play => play.Id).ToList();
        if (touchline is not null)
        {
            touchline.Normalize();
            page.Notes = FrameNotes.ForPlayer(touchline.Notes, page.PlayerName, playIds);
        }
        else
        {
            page.Notes = [];
        }
        if (drawings is not null)
        {
            foreach (var document in drawings.Where(document => document is not null))
            {
                foreach (var set in document.Sets)
                {
                    if (string.Equals(set.Presenter, page.PlayerName, StringComparison.OrdinalIgnoreCase)
                        || set.Marks.Any(mark => mark.Presenter.Length > 0
                            && string.Equals(mark.Presenter, page.PlayerName, StringComparison.OrdinalIgnoreCase)))
                        page.Drawings.AddRange(set.Marks.Where(mark => mark.Presenter.Length == 0
                                || string.Equals(mark.Presenter, page.PlayerName, StringComparison.OrdinalIgnoreCase))
                            .Select(mark => mark.Copy()));
                }
            }
        }
        var total = plays.Count;
        if (total > 0)
        {
            foreach (var group in plays.GroupBy(play => play.PlayType).OrderByDescending(group => group.Count()))
            {
                var count = group.Count();
                page.Tendencies.Add(new PlayerTrendRow
                {
                    Label = "Play type", Value = group.Key.ToString(), Count = count,
                    Percentage = Math.Round(count * 100.0 / total, 1)
                });
            }
            foreach (var group in plays.GroupBy(play => string.IsNullOrWhiteSpace(play.Result) ? "(no result)" : play.Result.Trim())
                .OrderByDescending(group => group.Count()).Take(12))
            {
                var count = group.Count();
                page.Tendencies.Add(new PlayerTrendRow
                {
                    Label = "Result", Value = group.Key, Count = count,
                    Percentage = Math.Round(count * 100.0 / total, 1)
                });
            }
            var yards = plays.Sum(play => play.Yards);
            var success = plays.Count(play => play.Success);
            page.Tendencies.Add(new PlayerTrendRow
            {
                Label = "Total yards", Value = yards.ToString(), Count = total, Percentage = null
            });
            page.Tendencies.Add(new PlayerTrendRow
            {
                Label = "Success rate", Value = $"{success}/{total}", Count = success,
                Percentage = Math.Round(success * 100.0 / total, 1)
            });
            var clips = plays.Count(play => play.HasClip);
            page.Tendencies.Add(new PlayerTrendRow
            {
                Label = "Plays with clip", Value = $"{clips}/{total}", Count = clips,
                Percentage = Math.Round(clips * 100.0 / total, 1)
            });
        }
        return page;

        static bool Contains(string? haystack, string needle) =>
            !string.IsNullOrWhiteSpace(haystack) && haystack.Contains(needle, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>A read-only share link for a player page that expires. A read-only link may never upload.</summary>
public sealed class ShareLink
{
    public string Token { get; set; } = "";
    public string GameId { get; set; } = "";
    public string PlayerId { get; set; } = "";
    public string PlayerName { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresUtc { get; set; } = DateTimeOffset.UtcNow.AddDays(7);
    public bool ReadOnly { get; set; } = true;
    public bool Revoked { get; set; }
    public string Note { get; set; } = "";

    public bool IsExpired(DateTimeOffset now) => now.UtcDateTime >= ExpiresUtc.UtcDateTime;
    public bool IsUsable(DateTimeOffset now) =>
        !Revoked && !string.IsNullOrWhiteSpace(Token) && !IsExpired(now);

    public void Normalize()
    {
        Token = (Token ?? "").Trim();
        if (Token.Length > 120) Token = Token[..120];
        GameId = (GameId ?? "").Trim();
        PlayerId = (PlayerId ?? "").Trim();
        PlayerName = (PlayerName ?? "").Trim();
        CreatedBy = (CreatedBy ?? "").Trim();
        Note = (Note ?? "").Trim();
        if (Note.Length > 500) Note = Note[..500];
        if (CreatedUtc == default) CreatedUtc = DateTimeOffset.UtcNow;
        if (ExpiresUtc == default) ExpiresUtc = CreatedUtc.AddDays(7);
    }

    public ShareLink Copy()
    {
        Normalize();
        return new ShareLink
        {
            Token = Token, GameId = GameId, PlayerId = PlayerId, PlayerName = PlayerName,
            CreatedBy = CreatedBy, CreatedUtc = CreatedUtc, ExpiresUtc = ExpiresUtc,
            ReadOnly = ReadOnly, Revoked = Revoked, Note = Note
        };
    }
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TouchlineAction
{
    View,
    Upload,
    Edit,
    Delete,
    Publish
}

/// <summary>Token, expiry and upload permission rules for share links and the remote client.</summary>
public static class ShareLinkRules
{
    public static string NewToken() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();

    public static ShareLink Create(string? gameId, string? playerId, string? playerName, string? createdBy,
        TimeSpan? lifetime = null, DateTimeOffset? now = null, bool readOnly = true)
    {
        var at = now ?? DateTimeOffset.UtcNow;
        var link = new ShareLink
        {
            Token = NewToken(), GameId = (gameId ?? "").Trim(), PlayerId = (playerId ?? "").Trim(),
            PlayerName = (playerName ?? "").Trim(), CreatedBy = (createdBy ?? "").Trim(),
            CreatedUtc = at, ExpiresUtc = at + (lifetime is { } life && life > TimeSpan.Zero ? life : TimeSpan.FromDays(7)),
            ReadOnly = readOnly
        };
        link.Normalize();
        return link;
    }

    public static bool IsValid(ShareLink? link, DateTimeOffset? now = null) =>
        link is not null && link.IsUsable(now ?? DateTimeOffset.UtcNow);

    public static bool IsExpired(ShareLink? link, DateTimeOffset? now = null) =>
        link is not null && link.IsExpired(now ?? DateTimeOffset.UtcNow);

    /// <summary>Read-only or expired links can view nothing; a valid read-only link can never upload.
    /// Upload is only allowed for an authenticated operator (no link) or a non-read-only valid link.</summary>
    public static bool CanUpload(ShareLink? link, bool authenticatedOperator, DateTimeOffset now, out string reason)
    {
        if (link is not null)
        {
            if (link.Revoked) { reason = "This share link was revoked."; return false; }
            if (link.IsExpired(now)) { reason = "This share link has expired."; return false; }
            if (link.ReadOnly) { reason = "This is a read-only link. Notes and drawings cannot be uploaded through it."; return false; }
        }
        else if (!authenticatedOperator)
        {
            reason = "Sign in before uploading notes or drawings.";
            return false;
        }
        reason = "";
        return true;
    }

    public static bool CanView(ShareLink? link, bool authenticatedOperator, DateTimeOffset now, out string reason)
    {
        if (link is not null)
        {
            if (link.Revoked) { reason = "This share link was revoked."; return false; }
            if (link.IsExpired(now)) { reason = "This share link has expired."; return false; }
            reason = "";
            return true;
        }
        if (!authenticatedOperator)
        {
            reason = "Sign in first.";
            return false;
        }
        reason = "";
        return true;
    }

    public static bool CheckPermission(ShareLink? link, bool authenticatedOperator, TouchlineAction action,
        DateTimeOffset now, out string reason)
    {
        if (action == TouchlineAction.View) return CanView(link, authenticatedOperator, now, out reason);
        return CanUpload(link, authenticatedOperator, now, out reason);
    }

    public static bool Revoke(ShareLink? link)
    {
        if (link is null || link.Revoked) return false;
        link.Revoked = true;
        return true;
    }
}

/// <summary>Bundle-level permissions helper for the tablet client.</summary>
public static class TouchlinePermissions
{
    public static bool CanUpload(ShareLink? link, bool authenticatedOperator, DateTimeOffset now, out string reason) =>
        ShareLinkRules.CanUpload(link, authenticatedOperator, now, out reason);

    public static bool CanEdit(ShareLink? link, bool authenticatedOperator, DateTimeOffset now, out string reason) =>
        ShareLinkRules.CheckPermission(link, authenticatedOperator, TouchlineAction.Edit, now, out reason);

    public static bool CanPublish(ShareLink? link, bool authenticatedOperator, DateTimeOffset now, out string reason) =>
        ShareLinkRules.CheckPermission(link, authenticatedOperator, TouchlineAction.Publish, now, out reason);

    public static bool CanDelete(ShareLink? link, bool authenticatedOperator, DateTimeOffset now, out string reason) =>
        ShareLinkRules.CheckPermission(link, authenticatedOperator, TouchlineAction.Delete, now, out reason);
}

/// <summary>Quality choice for an offline pack's video files.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PackQuality
{
    Original,
    High1080,
    Medium720,
    Low480
}

/// <summary>One file in an offline pack with its digest and role.</summary>
public sealed class OfflinePackFile
{
    public string RelativePath { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Bytes { get; set; }
    /// <summary>play, notes, annotations, thumbnail, video, reference or data.</summary>
    public string Kind { get; set; } = "data";
    public string PlayId { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public double? DurationSeconds { get; set; }

    public void Normalize()
    {
        RelativePath = (RelativePath ?? "").Replace('\\', '/').TrimStart('/');
        Sha256 = (Sha256 ?? "").Trim().ToLowerInvariant();
        if (Bytes < 0) Bytes = 0;
        Kind = string.IsNullOrWhiteSpace(Kind) ? "data" : Kind.Trim().ToLowerInvariant();
        PlayId = (PlayId ?? "").Trim();
        SourcePath = (SourcePath ?? "").Trim();
    }

    public OfflinePackFile Copy()
    {
        Normalize();
        return new OfflinePackFile
        {
            RelativePath = RelativePath, Sha256 = Sha256, Bytes = Bytes, Kind = Kind,
            PlayId = PlayId, SourcePath = SourcePath, DurationSeconds = DurationSeconds
        };
    }
}

/// <summary>The verified manifest inside an offline pack. Every listed file carries its digest.</summary>
public sealed class OfflinePackManifest
{
    public const string FormatName = "ScorePlus Offline Pack";
    public const int CurrentVersion = 1;

    public string Format { get; set; } = FormatName;
    public int Version { get; set; } = CurrentVersion;
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string GameId { get; set; } = "";
    public string Name { get; set; } = "Offline pack";
    public string CutupId { get; set; } = "";
    public string FilterDescription { get; set; } = "";
    public PackQuality Quality { get; set; } = PackQuality.High1080;
    public List<string> PlayIds { get; set; } = [];
    public List<string> Tags { get; set; } = [];
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ExpiresUtc { get; set; }
    public bool Pinned { get; set; }
    public long TotalBytes { get; set; }
    public List<OfflinePackFile> Files { get; set; } = [];

    public bool IsExpired(DateTimeOffset now) =>
        ExpiresUtc is { } expiry && now.UtcDateTime >= expiry.UtcDateTime;

    public void Normalize()
    {
        Format = FormatName;
        if (Version < 1) Version = CurrentVersion;
        Id = string.IsNullOrWhiteSpace(Id) ? Guid.NewGuid().ToString("N") : Id.Trim();
        if (Id.Length > 80) Id = Id[..80];
        GameId = (GameId ?? "").Trim();
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = "Offline pack";
        if (Name.Length > 120) Name = Name[..120];
        CutupId = (CutupId ?? "").Trim();
        FilterDescription = (FilterDescription ?? "").Trim();
        if (FilterDescription.Length > 1000) FilterDescription = FilterDescription[..1000];
        if (!Enum.IsDefined(Quality)) Quality = PackQuality.High1080;
        var seenPlay = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        PlayIds = (PlayIds ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim())
            .Where(id => seenPlay.Add(id)).Take(1000).ToList();
        Tags = (Tags ?? []).Where(tag => !string.IsNullOrWhiteSpace(tag)).Select(tag => tag.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(50).ToList();
        if (CreatedUtc == default) CreatedUtc = DateTimeOffset.UtcNow;
        if (UpdatedUtc == default) UpdatedUtc = CreatedUtc;
        Files = (Files ?? []).Where(file => file is not null).Select(file =>
        {
            file.Normalize();
            return file;
        }).Where(file => file.RelativePath.Length > 0).GroupBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First()).Take(5000).ToList();
        TotalBytes = Files.Sum(file => Math.Max(0, file.Bytes));
    }

    public OfflinePackManifest Copy()
    {
        Normalize();
        return new OfflinePackManifest
        {
            Format = Format, Version = Version, Id = Id, GameId = GameId, Name = Name, CutupId = CutupId,
            FilterDescription = FilterDescription, Quality = Quality, PlayIds = PlayIds.ToList(),
            Tags = Tags.ToList(), CreatedUtc = CreatedUtc, UpdatedUtc = UpdatedUtc, ExpiresUtc = ExpiresUtc,
            Pinned = Pinned, TotalBytes = TotalBytes, Files = Files.Select(file => file.Copy()).ToList()
        };
    }

    public OfflinePackFile? FindFile(string? relativePath) => Files.FirstOrDefault(file =>
        string.Equals(file.RelativePath, (relativePath ?? "").Replace('\\', '/').TrimStart('/'),
            StringComparison.OrdinalIgnoreCase));

    public override string ToString() => Name;
}

/// <summary>Options for building an offline pack. Delegates let the desktop copy or transcode clips.</summary>
public sealed class OfflinePackOptions
{
    public string Name { get; set; } = "";
    public string CutupId { get; set; } = "";
    public string FilterDescription { get; set; } = "";
    public PackQuality Quality { get; set; } = PackQuality.High1080;
    public bool IncludeVideo { get; set; } = true;
    public bool IncludeNotes { get; set; } = true;
    public bool IncludeAnnotations { get; set; } = true;
    public bool IncludeThumbnails { get; set; } = true;
    public DateTimeOffset? ExpiresUtc { get; set; }
    public bool Pinned { get; set; }
    /// <summary>Free space kept on the destination drive after the pack is written.</summary>
    public long ReserveFreeBytes { get; set; } = 64L * 1024 * 1024;
    public string Author { get; set; } = "";
    /// <summary>Optional filter used when neither a cutup nor explicit play ids are given.</summary>
    public PlayFilter? Filter { get; set; }
    /// <summary>Returns the drawing sidecar for a play, or null to use AnnotationStore.PathForClip.</summary>
    public Func<PlayRecord, string?>? AnnotationPath { get; set; }
    /// <summary>Returns a thumbnail image file for a play, or null to skip thumbnails.</summary>
    public Func<PlayRecord, string?>? ThumbnailPath { get; set; }
    /// <summary>Returns a clip file to package at the chosen quality (for example a transcoded
    /// temp file). Null falls back to the play's ClipPath.</summary>
    public Func<PlayRecord, PackQuality, string?>? ClipFile { get; set; }
}

/// <summary>Data returned by a successful pack build.</summary>
public sealed class OfflinePackBuildResult
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public string ZipPath { get; set; } = "";
    public OfflinePackManifest Manifest { get; set; } = new();
    public List<string> Warnings { get; set; } = [];

    [JsonIgnore] public long TotalBytes => Manifest.TotalBytes;
}

/// <summary>Result of checking every digest in a pack before it opens.</summary>
public sealed class OfflinePackVerification
{
    public bool Ok { get; set; }
    /// <summary>The first file whose digest or size failed, or "manifest.json".</summary>
    public string BadFile { get; set; } = "";
    public List<string> MissingFiles { get; set; } = [];
    public string Detail { get; set; } = "";
    public int CheckedFiles { get; set; }
}

/// <summary>Size and download-time estimate shown before an offline pack is downloaded.</summary>
public sealed class OfflinePackEstimate
{
    public int PlayCount { get; set; }
    public int FileCount { get; set; }
    public long VideoBytes { get; set; }
    public long OtherBytes { get; set; }
    public long TotalBytes { get; set; }
    public double EstimatedDownloadSeconds { get; set; }
    public string Text { get; set; } = "";
}

/// <summary>Builds and verifies the offline pack used by the tablet client on a bus or plane.</summary>
public static class TouchlinePackBuilder
{
    const double EstimatedBytesPerSecond = 12.5 * 1024 * 1024;
    static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>Resolves the selected plays in cutup order, explicit-id order, filtered order or all plays.</summary>
    public static List<PlayRecord> ResolvePlays(ReviewLibraryDocument library, IEnumerable<string>? playIds = null,
        string? cutupId = null, PlayFilter? filter = null)
    {
        ArgumentNullException.ThrowIfNull(library);
        library.Normalize();
        if (!string.IsNullOrWhiteSpace(cutupId))
        {
            var cutup = library.Cutups.FirstOrDefault(item =>
                string.Equals(item.Id, cutupId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (cutup is not null)
            {
                var ordered = library.ResolveCutup(cutup, out _);
                var wanted = (playIds ?? []).Where(id => !string.IsNullOrWhiteSpace(id))
                    .Select(id => id.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                return wanted.Count == 0 ? ordered : ordered.Where(play => wanted.Contains(play.Id)).ToList();
            }
        }
        var ids = (playIds ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()).ToList();
        if (ids.Count > 0)
        {
            var byId = library.Plays.ToDictionary(play => play.Id, StringComparer.OrdinalIgnoreCase);
            return ids.Select(id => byId.TryGetValue(id, out var play) ? play : null)
                .Where(play => play is not null).Select(play => play!).ToList();
        }
        if (filter is not null && !filter.IsEmpty)
        {
            filter.Normalize();
            return library.Filter(filter);
        }
        return library.Plays.ToList();
    }

    public static OfflinePackEstimate Estimate(ReviewLibraryDocument library, IEnumerable<string>? playIds = null,
        OfflinePackOptions? options = null, string? cutupId = null, PlayFilter? filter = null)
    {
        options ??= new OfflinePackOptions();
        var plays = ResolvePlays(library, playIds, string.IsNullOrWhiteSpace(cutupId) ? options.CutupId : cutupId,
            filter ?? options.Filter);
        long video = 0, other = 0;
        var files = 2; // data/plays.json and manifest.json
        foreach (var play in plays)
        {
            var clip = string.IsNullOrWhiteSpace(play.ClipPath) ? "" : play.ClipPath;
            if (options.IncludeVideo && clip.Length > 0)
            {
                try
                {
                    if (File.Exists(clip))
                    {
                        video += new FileInfo(clip).Length;
                        files++;
                    }
                }
                catch { }
            }
            var annotation = AnnotationFileFor(play, options);
            if (options.IncludeAnnotations && annotation is not null)
            {
                try
                {
                    if (File.Exists(annotation)) { other += new FileInfo(annotation).Length; files++; }
                }
                catch { }
            }
            if (options.IncludeThumbnails)
            {
                var thumbnail = options.ThumbnailPath?.Invoke(play);
                if (!string.IsNullOrWhiteSpace(thumbnail))
                {
                    try
                    {
                        if (File.Exists(thumbnail)) { other += new FileInfo(thumbnail).Length; files++; }
                    }
                    catch { }
                }
            }
        }
        if (options.IncludeNotes) files++;
        var total = video + other;
        var seconds = total <= 0 ? 0 : Math.Max(1, Math.Round(total / EstimatedBytesPerSecond, 1));
        return new OfflinePackEstimate
        {
            PlayCount = plays.Count,
            FileCount = files,
            VideoBytes = video,
            OtherBytes = other,
            TotalBytes = total,
            EstimatedDownloadSeconds = seconds,
            Text = $"{plays.Count} play{(plays.Count == 1 ? "" : "s")} · {FormatBytes(total)} · about {FormatDuration(seconds)} on a 100 Mbps link"
        };
    }

    /// <summary>
    /// Builds one zip pack atomically. The manifest is written last and carries a SHA-256 digest
    /// and size for every file in the pack. The live review library is always used, so tags and
    /// play data in a rebuilt pack are current.
    /// </summary>
    public static OfflinePackBuildResult Build(ReviewLibraryDocument library, string outputZipPath,
        IEnumerable<string>? playIds = null, OfflinePackOptions? options = null,
        TouchlineDocument? touchline = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputZipPath);
        options ??= new OfflinePackOptions();
        library.Normalize();
        var result = new OfflinePackBuildResult { ZipPath = outputZipPath };
        var plays = ResolvePlays(library, playIds, options.CutupId, options.Filter);
        var manifest = new OfflinePackManifest
        {
            GameId = library.GameId,
            Name = string.IsNullOrWhiteSpace(options.Name) ? DefaultPackName(library, options) : options.Name.Trim(),
            CutupId = options.CutupId ?? "",
            FilterDescription = string.IsNullOrWhiteSpace(options.FilterDescription)
                ? (options.Filter is { IsEmpty: false } filter ? filter.Describe() : "")
                : options.FilterDescription.Trim(),
            Quality = options.Quality,
            PlayIds = plays.Select(play => play.Id).ToList(),
            Tags = plays.SelectMany(play => play.Tags ?? []).Where(tag => !string.IsNullOrWhiteSpace(tag))
                .Select(tag => tag.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(50).ToList(),
            CreatedUtc = DateTimeOffset.UtcNow,
            UpdatedUtc = DateTimeOffset.UtcNow,
            ExpiresUtc = options.ExpiresUtc,
            Pinned = options.Pinned
        };
        // Refuse before writing anything when the destination drive cannot hold the pack and
        // keep a safety reserve. The staging file is always beside the chosen output, never in
        // the system temp folder, so a pack export cannot fill the system drive.
        var requiredBytes = EstimateBuildBytes(plays, options);
        if (!EnsureDestinationSpace(outputZipPath, requiredBytes, options.ReserveFreeBytes, out var spaceError))
        {
            result.Ok = false;
            result.Message = spaceError;
            result.Manifest = manifest;
            result.Warnings.Add(spaceError);
            return result;
        }
        var files = new List<OfflinePackFile>();
        var unpackaged = new List<object>();
        string? tempPath = null;
        try
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(outputZipPath));
            if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
            tempPath = outputZipPath + ".tmp";
            using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false))
            {
                // Play data and notes.
                AddText(zip, "data/plays.json", JsonSerializer.Serialize(plays.Select(play => play.Copy()).ToList(), JsonOptions),
                    "data", "", files);
                var notes = options.IncludeNotes
                    ? (touchline?.Notes ?? []).Where(note => note is not null && !note.Deleted
                        && (note.GameId.Length == 0 || string.Equals(note.GameId, library.GameId, StringComparison.OrdinalIgnoreCase))
                        && manifest.PlayIds.Contains(note.PlayId, StringComparer.OrdinalIgnoreCase))
                        .Select(note => note.Copy()).ToList()
                    : [];
                AddText(zip, "data/notes.json", JsonSerializer.Serialize(notes, JsonOptions), "notes", "", files);

                foreach (var play in plays)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var safe = SafeName(play.Id, "play");
                    if (options.IncludeVideo)
                    {
                        var source = ResolveClip(play, options, result.Warnings);
                        if (source is not null)
                        {
                            var extension = Path.GetExtension(source);
                            if (string.IsNullOrWhiteSpace(extension)) extension = ".mp4";
                            var relative = $"video/{safe}{extension.ToLowerInvariant()}";
                            try
                            {
                                var info = AddFile(zip, relative, source, "video", play.Id, files, cancellationToken);
                                if (info is not null)
                                {
                                    info.SourcePath = source;
                                    if (play.HasRange) info.DurationSeconds = play.Duration;
                                }
                                else result.Warnings.Add($"Play {play.Label}: clip file could not be read ({source}).");
                            }
                            catch (Exception ex)
                            {
                                result.Warnings.Add($"Play {play.Label}: clip was skipped ({ex.Message}).");
                                unpackaged.Add(new { playId = play.Id, clipPath = source, reason = ex.Message });
                            }
                        }
                        else
                        {
                            unpackaged.Add(new { playId = play.Id, clipPath = play.ClipPath, reason = "no clip file" });
                        }
                    }
                    if (options.IncludeAnnotations)
                    {
                        var annotation = AnnotationFileFor(play, options);
                        if (annotation is not null && File.Exists(annotation))
                        {
                            var extension = Path.GetExtension(annotation);
                            if (string.IsNullOrWhiteSpace(extension)) extension = ".annotations.json";
                            try
                            {
                                AddFile(zip, $"annotations/{safe}{extension.ToLowerInvariant()}", annotation,
                                    "annotations", play.Id, files, cancellationToken);
                            }
                            catch (Exception ex)
                            {
                                result.Warnings.Add($"Play {play.Label}: drawing sidecar was skipped ({ex.Message}).");
                            }
                        }
                    }
                    if (options.IncludeThumbnails)
                    {
                        var thumbnail = options.ThumbnailPath?.Invoke(play);
                        if (!string.IsNullOrWhiteSpace(thumbnail) && File.Exists(thumbnail))
                        {
                            var extension = Path.GetExtension(thumbnail);
                            if (string.IsNullOrWhiteSpace(extension)) extension = ".jpg";
                            try
                            {
                                AddFile(zip, $"thumbnails/{safe}{extension.ToLowerInvariant()}", thumbnail,
                                    "thumbnail", play.Id, files, cancellationToken);
                            }
                            catch (Exception ex)
                            {
                                result.Warnings.Add($"Play {play.Label}: thumbnail was skipped ({ex.Message}).");
                            }
                        }
                    }
                }
                if (unpackaged.Count > 0)
                {
                    AddText(zip, "data/clip-references.json",
                        JsonSerializer.Serialize(new
                        {
                            message = "These plays have no packaged video file. Use the referenced path or transfer the clip separately.",
                            plays = unpackaged
                        }, JsonOptions), "reference", "", files);
                }
                manifest.Files = files.Select(file => file.Copy()).ToList();
                manifest.TotalBytes = manifest.Files.Sum(file => Math.Max(0, file.Bytes));
                manifest.Normalize();
                AddText(zip, "manifest.json", JsonSerializer.Serialize(manifest, JsonOptions), "manifest", "", null);
            }
            File.Move(tempPath, outputZipPath, true);
            tempPath = null;
            result.Ok = true;
            result.Manifest = manifest;
            result.Message = manifest.PlayIds.Count == 0
                ? "Offline pack built with no plays."
                : $"Offline pack built · {manifest.PlayIds.Count} play{(manifest.PlayIds.Count == 1 ? "" : "s")} · {FormatBytes(manifest.TotalBytes)}";
            if (options.Quality != PackQuality.Original && options.ClipFile is null)
                result.Warnings.Add($"{options.Quality} was requested but no transcoder was supplied; original clip files were packaged.");
            return result;
        }
        catch (Exception ex)
        {
            result.Ok = false;
            result.Message = IsDiskFull(ex)
                ? "Could not build offline pack: the destination drive ran out of space. The partial file was removed; free space or choose another output folder."
                : "Could not build offline pack: " + ex.Message;
            result.Manifest = manifest;
            result.Warnings.Add(ex.Message);
            return result;
        }
        finally
        {
            if (tempPath is not null)
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            }
        }
    }

    /// <summary>Builds a pack from an archived published cutup's recipe and archived clips, without
    /// needing the source game or its review library to be open.</summary>
    public static OfflinePackBuildResult BuildFromArchive(ArchivedCutup? archived, string outputZipPath,
        OfflinePackOptions? options = null, TouchlineDocument? touchline = null,
        CancellationToken cancellationToken = default, Func<string, string?>? clipResolver = null)
    {
        var result = new OfflinePackBuildResult { ZipPath = outputZipPath };
        if (archived is null)
        {
            result.Ok = false;
            result.Message = "That published cutup has no archive record.";
            return result;
        }
        var recipe = CutupArchiveRecipe.Parse(archived.RecipeJson);
        if (recipe is null)
        {
            result.Ok = false;
            result.Message = "This cutup was published before its recipe was archived; publish it once more to keep its recipe.";
            return result;
        }
        var missing = recipe.MissingClips(clipResolver);
        if (missing.Count > 0)
        {
            result.Ok = false;
            result.Message = "Re-export refused: archived clip" + (missing.Count == 1 ? " is" : "s are")
                + " missing for " + string.Join("; ", missing) + ".";
            return result;
        }
        var document = recipe.ToDocument(clipResolver);
        var packOptions = options ?? new OfflinePackOptions();
        packOptions.CutupId = recipe.Cutup.Id;
        packOptions.Name = string.IsNullOrWhiteSpace(packOptions.Name)
            ? (string.IsNullOrWhiteSpace(archived.Name) ? recipe.Cutup.Name : archived.Name)
            : packOptions.Name;
        return Build(document, outputZipPath, null, packOptions, touchline, cancellationToken);
    }

    /// <summary>Reads only manifest.json from a pack. Returns null when the file is missing or invalid.</summary>
    public static OfflinePackManifest? ReadManifest(string zipPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var entry = zip.GetEntry("manifest.json");
            if (entry is null) return null;
            using var stream = entry.Open();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var manifest = JsonSerializer.Deserialize<OfflinePackManifest>(reader.ReadToEnd(), JsonOptions);
            if (manifest is null || !string.Equals(manifest.Format, OfflinePackManifest.FormatName, StringComparison.OrdinalIgnoreCase))
                return null;
            if (manifest.Version > OfflinePackManifest.CurrentVersion) return null;
            manifest.Normalize();
            return manifest;
        }
        catch { return null; }
    }

    /// <summary>Checks every manifest digest and size before the pack is opened. Names the bad file.</summary>
    public static OfflinePackVerification Verify(string zipPath)
    {
        var result = new OfflinePackVerification();
        if (!File.Exists(zipPath))
        {
            result.BadFile = "manifest.json";
            result.Detail = "The pack file is missing.";
            return result;
        }
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var manifestEntry = zip.GetEntry("manifest.json");
            if (manifestEntry is null)
            {
                result.BadFile = "manifest.json";
                result.Detail = "The pack has no manifest.json.";
                return result;
            }
            OfflinePackManifest? manifest;
            using (var reader = new StreamReader(manifestEntry.Open(), Encoding.UTF8))
                manifest = JsonSerializer.Deserialize<OfflinePackManifest>(reader.ReadToEnd(), JsonOptions);
            if (manifest is null || !string.Equals(manifest.Format, OfflinePackManifest.FormatName, StringComparison.OrdinalIgnoreCase))
            {
                result.BadFile = "manifest.json";
                result.Detail = "manifest.json is not a ScorePlus Offline Pack manifest.";
                return result;
            }
            manifest.Normalize();
            foreach (var file in manifest.Files)
            {
                var entry = zip.GetEntry(file.RelativePath);
                if (entry is null)
                {
                    result.MissingFiles.Add(file.RelativePath);
                    if (result.BadFile.Length == 0) result.BadFile = file.RelativePath;
                    continue;
                }
                using var stream = entry.Open();
                var (hash, bytes) = HashStream(stream);
                result.CheckedFiles++;
                if (bytes != file.Bytes || !string.Equals(hash, file.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    result.BadFile = file.RelativePath;
                    result.Detail = bytes != file.Bytes
                        ? $"{file.RelativePath} is {bytes} bytes, expected {file.Bytes}."
                        : $"{file.RelativePath} failed its SHA-256 digest check.";
                    return result;
                }
            }
            if (result.MissingFiles.Count > 0)
            {
                result.Detail = "Missing file: " + result.MissingFiles[0];
                return result;
            }
            result.Ok = true;
            result.Detail = $"{result.CheckedFiles} file{(result.CheckedFiles == 1 ? "" : "s")} verified.";
            return result;
        }
        catch (Exception ex)
        {
            result.Ok = false;
            result.BadFile = result.BadFile.Length > 0 ? result.BadFile : "manifest.json";
            result.Detail = "The pack could not be opened: " + ex.Message;
            return result;
        }
    }

    public static List<string> ListFiles(string zipPath)
    {
        var names = new List<string>();
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            names.AddRange(zip.Entries.Select(entry => entry.FullName));
            names.Sort(StringComparer.OrdinalIgnoreCase);
        }
        catch { }
        return names;
    }

    /// <summary>Reads one file from a pack as bytes, or null when it is missing.</summary>
    public static byte[]? ReadEntry(string zipPath, string relativePath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var entry = zip.GetEntry((relativePath ?? "").Replace('\\', '/').TrimStart('/'));
            if (entry is null) return null;
            using var stream = entry.Open();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }
        catch { return null; }
    }

    static long EstimateBuildBytes(IEnumerable<PlayRecord> plays, OfflinePackOptions options)
    {
        long total = 0;
        long Size(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return 0;
            try { return File.Exists(path) ? new FileInfo(path).Length : 0; }
            catch { return 0; }
        }
        string? Thumbnail(PlayRecord play)
        {
            if (options.ThumbnailPath is null) return null;
            try { return options.ThumbnailPath(play); }
            catch { return null; }
        }
        foreach (var play in plays)
        {
            if (options.IncludeVideo) total += Size(play.ClipPath);
            if (options.IncludeAnnotations) total += Size(AnnotationFileFor(play, options));
            if (options.IncludeThumbnails) total += Size(Thumbnail(play));
        }
        return total + 1024L * 1024;
    }

    static bool EnsureDestinationSpace(string outputZipPath, long requiredBytes, long reserveBytes, out string error)
    {
        error = "";
        if (requiredBytes <= 0) return true;
        try
        {
            var full = Path.GetFullPath(outputZipPath);
            var root = Path.GetPathRoot(full);
            if (string.IsNullOrWhiteSpace(root)) return true;
            var drive = new DriveInfo(root);
            if (!drive.IsReady) return true;
            var reserve = Math.Max(0, reserveBytes);
            var needed = requiredBytes + reserve;
            if (drive.AvailableFreeSpace >= needed) return true;
            error = $"Not enough free disk space on {drive.Name}: the pack needs about {FormatBytes(requiredBytes)} "
                + $"plus a {FormatBytes(reserve)} reserve, and {FormatBytes(drive.AvailableFreeSpace)} is free. "
                + "Free space or choose another output folder.";
            return false;
        }
        catch { return true; }
    }

    static bool IsDiskFull(Exception ex) => ex is IOException
        && ((ex.HResult & 0xFFFF) == 112 || (ex.HResult & 0xFFFF) == 39);

    static string? ResolveClip(PlayRecord play, OfflinePackOptions options, List<string> warnings)
    {
        string? chosen = null;
        if (options.ClipFile is not null)
        {
            try { chosen = options.ClipFile(play, options.Quality); }
            catch (Exception ex) { warnings.Add($"Play {play.Label}: clip resolver failed ({ex.Message})."); }
        }
        if (string.IsNullOrWhiteSpace(chosen)) chosen = play.ClipPath;
        if (string.IsNullOrWhiteSpace(chosen)) return null;
        return File.Exists(chosen) ? chosen : null;
    }

    static string? AnnotationFileFor(PlayRecord play, OfflinePackOptions options)
    {
        if (options.AnnotationPath is not null)
        {
            try
            {
                var chosen = options.AnnotationPath(play);
                if (!string.IsNullOrWhiteSpace(chosen) && File.Exists(chosen)) return chosen;
            }
            catch { }
        }
        if (string.IsNullOrWhiteSpace(play.ClipPath)) return null;
        try
        {
            var path = AnnotationStore.PathForClip(play.ClipPath);
            return File.Exists(path) ? path : null;
        }
        catch { return null; }
    }

    static string DefaultPackName(ReviewLibraryDocument library, OfflinePackOptions options)
    {
        var game = string.IsNullOrWhiteSpace(library.GameId) ? "game" : library.GameId.Trim();
        if (!string.IsNullOrWhiteSpace(options.CutupId))
        {
            var cutup = library.Cutups.FirstOrDefault(item =>
                string.Equals(item.Id, options.CutupId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (cutup is not null) return $"{game} · {cutup.Name}";
        }
        return $"{game} · review pack";
    }

    static void AddText(ZipArchive zip, string relativePath, string text, string kind, string playId,
        List<OfflinePackFile>? files)
    {
        var bytes = Encoding.UTF8.GetBytes(text ?? "");
        var entry = zip.CreateEntry(relativePath, CompressionLevel.Optimal);
        using (var stream = entry.Open()) stream.Write(bytes, 0, bytes.Length);
        if (files is not null)
        {
            files.Add(new OfflinePackFile
            {
                RelativePath = relativePath, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                Bytes = bytes.Length, Kind = kind, PlayId = playId ?? ""
            });
        }
    }

    static OfflinePackFile? AddFile(ZipArchive zip, string relativePath, string sourcePath, string kind,
        string playId, List<OfflinePackFile> files, CancellationToken cancellationToken)
    {
        using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var entry = zip.CreateEntry(relativePath, CompressionLevel.NoCompression);
        using var output = entry.Open();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long bytes = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            output.Write(buffer, 0, read);
            hash.AppendData(buffer, 0, read);
            bytes += read;
        }
        var info = new OfflinePackFile
        {
            RelativePath = relativePath,
            Sha256 = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(),
            Bytes = bytes, Kind = kind, PlayId = playId
        };
        files.Add(info);
        return info;
    }

    static (string Hash, long Bytes) HashStream(Stream stream)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long bytes = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            bytes += read;
        }
        return (Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(), bytes);
    }

    static string SafeName(string? value, string fallback)
    {
        var text = (value ?? "").Trim();
        if (text.Length == 0) text = fallback;
        var builder = new StringBuilder(text.Length);
        foreach (var character in text)
            builder.Append(char.IsLetterOrDigit(character) || character is '-' or '_' ? character : '_');
        var result = builder.ToString().Trim('_');
        if (result.Length == 0) result = fallback;
        return result.Length > 80 ? result[..80] : result;
    }

    static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024 * 1024):0.##} GB";
        if (bytes >= 1024L * 1024) return $"{bytes / (1024.0 * 1024):0.#} MB";
        if (bytes >= 1024) return $"{bytes / 1024.0:0.#} KB";
        return $"{bytes} B";
    }

    static string FormatDuration(double seconds)
    {
        if (seconds <= 0) return "instant";
        if (seconds < 60) return $"{Math.Ceiling(seconds):0} s";
        return $"{seconds / 60:0.#} min";
    }
}

/// <summary>An offline note or drawing made on a tablet while disconnected, uploaded on reconnect.</summary>
public sealed class OfflineDrawingEdit
{
    public string PlayId { get; set; } = "";
    public string ClipPath { get; set; } = "";
    public string AnnotationPath { get; set; } = "";
    public AnnotationDocument Document { get; set; } = new();
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public string Author { get; set; } = "";
    public string ClientId { get; set; } = "";

    public void Normalize()
    {
        PlayId = (PlayId ?? "").Trim();
        ClipPath = (ClipPath ?? "").Trim();
        AnnotationPath = (AnnotationPath ?? "").Trim();
        Document ??= new AnnotationDocument();
        Document.Normalize();
        if (UpdatedUtc == default) UpdatedUtc = DateTimeOffset.UtcNow;
        Author = (Author ?? "").Trim();
        ClientId = (ClientId ?? "").Trim();
    }

    public OfflineDrawingEdit Copy()
    {
        Normalize();
        return new OfflineDrawingEdit
        {
            PlayId = PlayId, ClipPath = ClipPath, AnnotationPath = AnnotationPath,
            Document = JsonSerializer.Deserialize<AnnotationDocument>(JsonSerializer.Serialize(Document, new JsonSerializerOptions
            {
                Converters = { new JsonStringEnumConverter() }
            })) ?? new AnnotationDocument(),
            UpdatedUtc = UpdatedUtc, Author = Author, ClientId = ClientId
        };
    }
}

/// <summary>A batch of notes and drawings made offline and uploaded when the tablet reconnects.</summary>
public sealed class OfflineSyncBatch
{
    public string GameId { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string Author { get; set; } = "";
    public DateTimeOffset ClientTimeUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<FrameNote> Notes { get; set; } = [];
    public List<OfflineDrawingEdit> Drawings { get; set; } = [];

    public void Normalize()
    {
        GameId = (GameId ?? "").Trim();
        ClientId = (ClientId ?? "").Trim();
        Author = (Author ?? "").Trim();
        if (ClientTimeUtc == default) ClientTimeUtc = DateTimeOffset.UtcNow;
        Notes = (Notes ?? []).Where(note => note is not null).Select(note =>
        {
            note.Normalize();
            if (string.IsNullOrWhiteSpace(note.Author)) note.Author = Author;
            if (string.IsNullOrWhiteSpace(note.GameId)) note.GameId = GameId;
            return note;
        }).Take(1000).ToList();
        Drawings = (Drawings ?? []).Where(drawing => drawing is not null).Select(drawing =>
        {
            drawing.Normalize();
            if (string.IsNullOrWhiteSpace(drawing.Author)) drawing.Author = Author;
            if (string.IsNullOrWhiteSpace(drawing.ClientId)) drawing.ClientId = ClientId;
            return drawing;
        }).Take(200).ToList();
    }
}

/// <summary>What a batch upload changed and which drawing files the desktop must write.</summary>
public sealed class TouchlineSyncResult
{
    public int NotesAdded { get; set; }
    public int NotesUpdated { get; set; }
    public int NotesConflicted { get; set; }
    public int DrawingsAccepted { get; set; }
    public List<string> Warnings { get; set; } = [];
    public List<OfflineDrawingEdit> Drawings { get; set; } = [];
}

/// <summary>The game's Touchline data: frame notes, playbooks, practice scripts, share links,
/// shared review session and offline pack records. Saved per game under `review/`.</summary>
public sealed class TouchlineDocument
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string GameId { get; set; } = "";
    public List<FrameNote> Notes { get; set; } = [];
    public List<PlaybookDocument> Playbooks { get; set; } = [];
    public List<PracticeScript> Scripts { get; set; } = [];
    public List<ShareLink> ShareLinks { get; set; } = [];
    public SharedReviewSession? Session { get; set; }
    public List<OfflinePackManifest> Packs { get; set; } = [];
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public void Normalize()
    {
        if (SchemaVersion < CurrentSchemaVersion) SchemaVersion = CurrentSchemaVersion;
        GameId = (GameId ?? "").Trim();
        if (GameId.Length > 120) GameId = GameId[..120];
        Notes = (Notes ?? []).Where(note => note is not null).Select(note =>
        {
            note.Normalize();
            if (note.GameId.Length == 0) note.GameId = GameId;
            return note;
        }).GroupBy(note => note.Id, StringComparer.OrdinalIgnoreCase).Select(group => group.First())
            .OrderBy(note => note.CreatedUtc).ThenBy(note => note.Id, StringComparer.OrdinalIgnoreCase).Take(20_000).ToList();
        // Drop reply parents that no longer exist rather than leaving dangling threads.
        var knownNotes = Notes.Select(note => note.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var note in Notes)
            if (note.ParentId.Length > 0 && !knownNotes.Contains(note.ParentId)) note.ParentId = "";
        Playbooks = (Playbooks ?? []).Where(book => book is not null).Select(book =>
        {
            book.Normalize();
            return book;
        }).GroupBy(book => book.Id, StringComparer.OrdinalIgnoreCase).Select(group => group.First()).Take(200).ToList();
        Scripts = (Scripts ?? []).Where(script => script is not null).Select(script =>
        {
            script.Normalize();
            return script;
        }).GroupBy(script => script.Id, StringComparer.OrdinalIgnoreCase).Select(group => group.First()).Take(200).ToList();
        ShareLinks = (ShareLinks ?? []).Where(link => link is not null).Select(link =>
        {
            link.Normalize();
            return link;
        }).Where(link => link.Token.Length > 0)
            .GroupBy(link => link.Token, StringComparer.OrdinalIgnoreCase).Select(group => group.First()).Take(1000).ToList();
        if (Session is not null)
        {
            Session.Normalize();
            if (Session.GameId.Length == 0) Session.GameId = GameId;
        }
        Packs = (Packs ?? []).Where(pack => pack is not null).Select(pack =>
        {
            pack.Normalize();
            if (pack.GameId.Length == 0) pack.GameId = GameId;
            return pack;
        }).GroupBy(pack => pack.Id, StringComparer.OrdinalIgnoreCase).Select(group => group.First())
            .OrderByDescending(pack => pack.UpdatedUtc).Take(500).ToList();
        if (UpdatedUtc == default) UpdatedUtc = DateTimeOffset.UtcNow;
    }

    public TouchlineDocument Copy()
    {
        Normalize();
        return new TouchlineDocument
        {
            SchemaVersion = SchemaVersion, GameId = GameId,
            Notes = Notes.Select(note => note.Copy()).ToList(),
            Playbooks = Playbooks.Select(book => book.Copy()).ToList(),
            Scripts = Scripts.Select(script => script.Copy()).ToList(),
            ShareLinks = ShareLinks.Select(link => link.Copy()).ToList(),
            Session = Session?.Copy(),
            Packs = Packs.Select(pack => pack.Copy()).ToList(),
            UpdatedUtc = UpdatedUtc
        };
    }

    public FrameNote AddNote(FrameNote note)
    {
        ArgumentNullException.ThrowIfNull(note);
        note.Normalize();
        if (string.IsNullOrWhiteSpace(note.GameId)) note.GameId = GameId;
        note.Mentions = FrameNotes.ParseMentions(note.Body);
        var existing = Notes.FirstOrDefault(item => string.Equals(item.Id, note.Id, StringComparison.OrdinalIgnoreCase));
        if (existing is null) Notes.Add(note);
        else
        {
            var index = Notes.IndexOf(existing);
            Notes[index] = FrameNotes.MergeEdit(existing, note);
        }
        UpdatedUtc = DateTimeOffset.UtcNow;
        return Notes.First(item => string.Equals(item.Id, note.Id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Merges a note from a sync batch, keeping the later edit and older revisions.</summary>
    public (FrameNote Note, bool Added, bool Conflict) UpsertNote(FrameNote incoming)
    {
        ArgumentNullException.ThrowIfNull(incoming);
        incoming.Normalize();
        if (string.IsNullOrWhiteSpace(incoming.GameId)) incoming.GameId = GameId;
        incoming.Mentions = FrameNotes.ParseMentions(incoming.Body);
        var existing = Notes.FirstOrDefault(item => string.Equals(item.Id, incoming.Id, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            Notes.Add(incoming);
            UpdatedUtc = DateTimeOffset.UtcNow;
            return (incoming, true, false);
        }
        var oldBody = existing.Body;
        var oldUpdated = existing.UpdatedUtc;
        var merged = FrameNotes.MergeEdit(existing, incoming);
        var index = Notes.IndexOf(existing);
        Notes[index] = merged;
        UpdatedUtc = DateTimeOffset.UtcNow;
        var conflict = !string.Equals(oldBody, incoming.Body, StringComparison.Ordinal)
            && oldUpdated.UtcDateTime > incoming.UpdatedUtc.UtcDateTime;
        return (merged, false, conflict || merged.Revisions.Count > existing.Revisions.Count);
    }

    public bool DeleteNote(string noteId, string? author = null)
    {
        var note = Notes.FirstOrDefault(item => string.Equals(item.Id, noteId, StringComparison.OrdinalIgnoreCase));
        if (note is null) return false;
        if (!string.IsNullOrWhiteSpace(author) && note.Author.Length > 0
            && !string.Equals(note.Author, author.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
        if (note.Deleted) return false;
        note.Deleted = true;
        note.Mentions = [];
        note.UpdatedUtc = DateTimeOffset.UtcNow;
        // Soft delete only hides the note; keep the body in revisions so nothing is lost.
        if (note.Body.Length > 0)
        {
            note.Revisions.Add(new NoteRevision { Body = note.Body, Author = note.Author, SavedUtc = note.UpdatedUtc });
            note.Revisions = note.Revisions.TakeLast(20).ToList();
        }
        note.Body = "";
        UpdatedUtc = DateTimeOffset.UtcNow;
        return true;
    }

    public bool MarkNoteRead(string noteId, string? person)
    {
        var note = Notes.FirstOrDefault(item => string.Equals(item.Id, noteId, StringComparison.OrdinalIgnoreCase));
        if (!FrameNotes.MarkRead(note, person)) return false;
        UpdatedUtc = DateTimeOffset.UtcNow;
        return true;
    }

    public PlaybookDocument SavePlaybook(PlaybookDocument playbook)
    {
        ArgumentNullException.ThrowIfNull(playbook);
        playbook.Normalize();
        var index = Playbooks.FindIndex(item => string.Equals(item.Id, playbook.Id, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
        {
            playbook.CreatedUtc = Playbooks[index].CreatedUtc;
            playbook.UpdatedUtc = DateTimeOffset.UtcNow;
            Playbooks[index] = playbook;
        }
        else Playbooks.Add(playbook);
        UpdatedUtc = DateTimeOffset.UtcNow;
        return playbook;
    }

    public PlaybookDocument? FindPlaybook(string? id) => Playbooks.FirstOrDefault(item =>
        string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));

    public bool DeletePlaybook(string id) => Playbooks.RemoveAll(item =>
        string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;

    public PracticeScript SaveScript(PracticeScript script)
    {
        ArgumentNullException.ThrowIfNull(script);
        script.Normalize();
        var index = Scripts.FindIndex(item => string.Equals(item.Id, script.Id, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
        {
            script.CreatedUtc = Scripts[index].CreatedUtc;
            script.UpdatedUtc = DateTimeOffset.UtcNow;
            Scripts[index] = script;
        }
        else Scripts.Add(script);
        UpdatedUtc = DateTimeOffset.UtcNow;
        return script;
    }

    public PracticeScript? FindScript(string? id) => Scripts.FirstOrDefault(item =>
        string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));

    public bool DeleteScript(string id) => Scripts.RemoveAll(item =>
        string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;

    public ShareLink SaveShareLink(ShareLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        link.Normalize();
        if (link.Token.Length == 0) link.Token = ShareLinkRules.NewToken();
        if (link.GameId.Length == 0) link.GameId = GameId;
        var index = ShareLinks.FindIndex(item => string.Equals(item.Token, link.Token, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) ShareLinks[index] = link;
        else ShareLinks.Add(link);
        UpdatedUtc = DateTimeOffset.UtcNow;
        return link;
    }

    public ShareLink? FindShareLink(string? token) => ShareLinks.FirstOrDefault(item =>
        string.Equals(item.Token, (token ?? "").Trim(), StringComparison.OrdinalIgnoreCase));

    public bool RevokeShareLink(string? token)
    {
        var link = FindShareLink(token);
        if (link is null || link.Revoked) return false;
        link.Revoked = true;
        UpdatedUtc = DateTimeOffset.UtcNow;
        return true;
    }

    /// <summary>Resolves a share token and checks that it is usable at the given time.</summary>
    public ShareLink? ResolveShareLink(string? token, DateTimeOffset now, out string reason)
    {
        reason = "";
        if (string.IsNullOrWhiteSpace(token)) { reason = "No share token was given."; return null; }
        var link = FindShareLink(token);
        if (link is null) { reason = "That share link was not found."; return null; }
        if (!ShareLinkRules.CanView(link, false, now, out reason)) return null;
        return link;
    }

    public OfflinePackManifest RecordPack(OfflinePackManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        manifest.Normalize();
        if (manifest.GameId.Length == 0) manifest.GameId = GameId;
        var index = Packs.FindIndex(item => string.Equals(item.Id, manifest.Id, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) Packs[index] = manifest;
        else Packs.Add(manifest);
        UpdatedUtc = DateTimeOffset.UtcNow;
        return manifest;
    }

    public bool RemovePack(string packId) => Packs.RemoveAll(pack =>
        string.Equals(pack.Id, packId, StringComparison.OrdinalIgnoreCase)) > 0;

    /// <summary>Removes expired, unpinned packs. Pinned packs stay.</summary>
    public List<string> PruneExpiredPacks(DateTimeOffset now)
    {
        var removed = Packs.Where(pack => !pack.Pinned && pack.IsExpired(now)).Select(pack => pack.Id).ToList();
        if (removed.Count > 0)
        {
            Packs.RemoveAll(pack => removed.Contains(pack.Id, StringComparer.OrdinalIgnoreCase));
            UpdatedUtc = DateTimeOffset.UtcNow;
        }
        return removed;
    }

    public SharedReviewSession SaveSession(SharedReviewSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        session.Normalize();
        if (session.GameId.Length == 0) session.GameId = GameId;
        session.UpdatedUtc = DateTimeOffset.UtcNow;
        Session = session;
        UpdatedUtc = DateTimeOffset.UtcNow;
        return session;
    }

    public PlayerPage? BuildPlayerPage(ReviewLibraryDocument library, string? playerName,
        IEnumerable<AnnotationDocument>? drawings = null)
    {
        ArgumentNullException.ThrowIfNull(library);
        var page = PlayerPage.Build(library, this, null, playerName, drawings: drawings);
        return string.IsNullOrWhiteSpace(page.PlayerName) ? null : page;
    }

    /// <summary>Merges a batch of notes and drawings made offline. Notes with a later edit win;
    /// older edits are kept as revisions. Drawings are returned for the caller to save as sidecars.</summary>
    public TouchlineSyncResult ApplyOfflineSync(OfflineSyncBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        batch.Normalize();
        var result = new TouchlineSyncResult();
        if (batch.GameId.Length == 0) batch.GameId = GameId;
        foreach (var note in batch.Notes)
        {
            if (note.GameId.Length == 0) note.GameId = GameId;
            var (merged, added, conflict) = UpsertNote(note);
            if (added) result.NotesAdded++;
            else if (conflict) result.NotesConflicted++;
            else result.NotesUpdated++;
        }
        foreach (var drawing in batch.Drawings)
        {
            if (drawing.Document is null) { result.Warnings.Add("A drawing in the batch was empty."); continue; }
            drawing.Document.Normalize();
            // Keep the newest copy if the same clip arrives twice in one batch.
            var existing = result.Drawings.FindIndex(item =>
                string.Equals(item.AnnotationPath.Length > 0 ? item.AnnotationPath : item.PlayId,
                    drawing.AnnotationPath.Length > 0 ? drawing.AnnotationPath : drawing.PlayId,
                    StringComparison.OrdinalIgnoreCase));
            if (existing >= 0)
            {
                if (drawing.UpdatedUtc >= result.Drawings[existing].UpdatedUtc) result.Drawings[existing] = drawing;
            }
            else result.Drawings.Add(drawing);
        }
        result.DrawingsAccepted = result.Drawings.Count;
        if (result.NotesAdded + result.NotesUpdated + result.NotesConflicted > 0)
            UpdatedUtc = DateTimeOffset.UtcNow;
        return result;
    }
}

/// <summary>Atomic per-game storage for the Touchline document, with a last-good `.bak` copy.</summary>
public static class TouchlineStore
{
    static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };
    static readonly object Gate = new();

    public static string PathForGame(string? gameId)
    {
        var clean = (gameId ?? "").Trim();
        if (clean.Length == 0) clean = "game";
        var safe = new string(clean.Select(character =>
            char.IsLetterOrDigit(character) || character is '-' or '_' ? character : '_').ToArray());
        if (safe.Length > 80) safe = safe[..80];
        return AppPaths.Combine("review", "touchline-" + safe + ".json");
    }

    /// <summary>Folder where offline packs for a game are written by the desktop server.</summary>
    public static string PacksFolder => AppPaths.Combine("review", "packs");

    public static TouchlineDocument Load(string path, string? gameId = null)
    {
        lock (Gate)
        {
            var backup = path + ".bak";
            foreach (var candidate in new[] { path, backup })
            {
                if (!File.Exists(candidate)) continue;
                try
                {
                    var document = JsonSerializer.Deserialize<TouchlineDocument>(File.ReadAllText(candidate), JsonOptions);
                    if (document is null) continue;
                    if (string.IsNullOrWhiteSpace(document.GameId) && !string.IsNullOrWhiteSpace(gameId))
                        document.GameId = gameId.Trim();
                    document.Normalize();
                    if (candidate == backup)
                    {
                        try { WriteAtomic(path, document); } catch { }
                    }
                    return document;
                }
                catch { }
            }
            var fresh = new TouchlineDocument { GameId = gameId?.Trim() ?? "" };
            fresh.Normalize();
            return fresh;
        }
    }

    public static void Save(TouchlineDocument document, string path)
    {
        ArgumentNullException.ThrowIfNull(document);
        document.Normalize();
        lock (Gate)
        {
            var folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
            if (File.Exists(path))
            {
                try { File.Copy(path, path + ".bak", true); } catch { }
            }
            WriteAtomic(path, document);
            // The first save also leaves a good copy, so even a single-save file has a recovery
            // point if the main file is later damaged.
            if (!File.Exists(path + ".bak"))
            {
                try { File.Copy(path, path + ".bak", true); } catch { }
            }
        }
    }

    /// <summary>Serializes the document for the Work Together / remote client (camelCase-friendly,
    /// string enums).</summary>
    public static string Serialize(TouchlineDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        document.Normalize();
        return JsonSerializer.Serialize(document, JsonOptions);
    }

    public static TouchlineDocument? Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var document = JsonSerializer.Deserialize<TouchlineDocument>(json, JsonOptions);
            if (document is null) return null;
            document.Normalize();
            return document;
        }
        catch { return null; }
    }

    static void WriteAtomic(string path, TouchlineDocument document)
    {
        var temp = path + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(document, JsonOptions), new UTF8Encoding(false));
            File.Move(temp, path, true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }
}
