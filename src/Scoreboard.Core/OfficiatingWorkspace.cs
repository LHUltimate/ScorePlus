using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scoreboard.Core;

/// <summary>Roles in the officiating review workspace. A role decides which review actions a
/// named reviewer may take. Roles are workspace records, not operating-system accounts.</summary>
public enum ReviewerRole
{
    Reviewer,
    SeniorReviewer,
    EvidenceCustodian,
    Coordinator
}

/// <summary>Capability rules for each reviewer role.</summary>
public static class ReviewerRoles
{
    public static bool CanMark(ReviewerRole role) => true;

    public static bool CanDecide(ReviewerRole role) =>
        role is ReviewerRole.SeniorReviewer or ReviewerRole.Coordinator;

    public static bool CanExportEvidence(ReviewerRole role) =>
        role is ReviewerRole.EvidenceCustodian or ReviewerRole.Coordinator;

    public static bool CanManage(ReviewerRole role) => role is ReviewerRole.Coordinator;

    public static bool CanGateway(ReviewerRole role) =>
        role is ReviewerRole.EvidenceCustodian or ReviewerRole.Coordinator;
}

/// <summary>One named reviewer and the role that reviewer holds.</summary>
public sealed class ReviewerIdentity
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public ReviewerRole Role { get; set; } = ReviewerRole.Reviewer;
    public bool Active { get; set; } = true;

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Id = Id.Trim();
        Name = Clean(Name);
        if (Name.Length == 0) Name = "Reviewer";
        if (Name.Length > 120) Name = Name[..120];
        if (!Enum.IsDefined(Role)) Role = ReviewerRole.Reviewer;
    }

    public ReviewerIdentity Copy()
    {
        Normalize();
        return new ReviewerIdentity { Id = Id, Name = Name, Role = Role, Active = Active };
    }

    public override string ToString() => $"{Name} · {Role}";

    internal static string Clean(string? value) => (value ?? "").Trim();
}

/// <summary>One frame-accurate mark on a review case: a drawing point on a camera at a frame.</summary>
public sealed class OfficiatingMark
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public int Frame { get; set; }
    public string Camera { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public string Tool { get; set; } = "pen";
    public string Color { get; set; } = "#FFFFD400";
    public string Note { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Id = Id.Trim();
        Frame = Math.Max(0, Frame);
        Camera = Clean(Camera);
        if (Camera.Length > 120) Camera = Camera[..120];
        X = double.IsFinite(X) ? X : 0;
        Y = double.IsFinite(Y) ? Y : 0;
        Tool = Clean(Tool);
        if (Tool.Length == 0) Tool = "pen";
        if (Tool.Length > 32) Tool = Tool[..32];
        Color = Clean(Color);
        if (Color.Length == 0) Color = "#FFFFD400";
        if (Color.Length > 32) Color = Color[..32];
        Note = Clean(Note);
        if (Note.Length > 1000) Note = Note[..1000];
        CreatedBy = Clean(CreatedBy);
        if (CreatedBy.Length == 0) CreatedBy = "Local operator";
        if (CreatedBy.Length > 120) CreatedBy = CreatedBy[..120];
        if (CreatedAt == default) CreatedAt = DateTimeOffset.Now;
    }

    public OfficiatingMark Copy()
    {
        Normalize();
        return new OfficiatingMark
        {
            Id = Id, Frame = Frame, Camera = Camera, X = X, Y = Y, Tool = Tool, Color = Color,
            Note = Note, CreatedBy = CreatedBy, CreatedAt = CreatedAt
        };
    }

    static string Clean(string? value) => (value ?? "").Trim();
}

/// <summary>One officiating review case: synced cameras, frame, marks, decision and rule reference.</summary>
public sealed class OfficiatingCase
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public string Title { get; set; } = "";
    public string Status { get; set; } = "Open";
    public DateTimeOffset OpenedAt { get; set; } = DateTimeOffset.Now;
    public string OpenedBy { get; set; } = "";
    public List<string> Cameras { get; set; } = [];
    public List<OfficiatingMark> Marks { get; set; } = [];
    public int SyncFrame { get; set; }
    public string SyncCamera { get; set; } = "";
    public string Decision { get; set; } = "";
    public string DecisionBy { get; set; } = "";
    public DateTimeOffset? DecidedAt { get; set; }
    public string RuleReference { get; set; } = "";

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Id = Id.Trim();
        GameId = Clean(GameId);
        GameName = Clean(GameName);
        Title = Clean(Title);
        if (Title.Length == 0) Title = GameName.Length > 0 ? $"{GameName} review" : "Review case";
        if (Title.Length > 160) Title = Title[..160];
        Status = Clean(Status).ToLowerInvariant() switch
        {
            "underreview" or "under review" or "in review" => "UnderReview",
            "decided" or "closed" => "Decided",
            _ => "Open"
        };
        if (OpenedAt == default) OpenedAt = DateTimeOffset.Now;
        OpenedBy = Clean(OpenedBy);
        if (OpenedBy.Length > 120) OpenedBy = OpenedBy[..120];
        Cameras = CleanList(Cameras, 32, 120);
        SyncFrame = Math.Max(0, SyncFrame);
        SyncCamera = Clean(SyncCamera);
        if (SyncCamera.Length > 120) SyncCamera = SyncCamera[..120];
        var marks = (Marks ?? []).Where(mark => mark is not null).Select(mark =>
        {
            mark.Normalize();
            return mark;
        }).GroupBy(mark => mark.Id, StringComparer.OrdinalIgnoreCase).Select(group => group.First())
            .Take(2000).ToList();
        Marks = marks;
        Decision = Clean(Decision);
        if (Decision.Length > 500) Decision = Decision[..500];
        DecisionBy = Clean(DecisionBy);
        if (DecisionBy.Length > 120) DecisionBy = DecisionBy[..120];
        RuleReference = Clean(RuleReference);
        if (RuleReference.Length > 240) RuleReference = RuleReference[..240];
        if (Status == "Decided" && DecidedAt is null) DecidedAt = DateTimeOffset.Now;
    }

    public OfficiatingCase Copy()
    {
        Normalize();
        return new OfficiatingCase
        {
            Id = Id, GameId = GameId, GameName = GameName, Title = Title, Status = Status,
            OpenedAt = OpenedAt, OpenedBy = OpenedBy, Cameras = [.. Cameras],
            Marks = Marks.Select(mark => mark.Copy()).ToList(), SyncFrame = SyncFrame,
            SyncCamera = SyncCamera, Decision = Decision, DecisionBy = DecisionBy,
            DecidedAt = DecidedAt, RuleReference = RuleReference
        };
    }

    public override string ToString() => $"{Title} · {Status}";

    static string Clean(string? value) => (value ?? "").Trim();

    static List<string> CleanList(List<string>? values, int cap, int maxLength) =>
        (values ?? []).Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value =>
            {
                var clean = value.Trim();
                return clean.Length > maxLength ? clean[..maxLength] : clean;
            })
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(cap).ToList();
}

/// <summary>One file in an evidence package, with its SHA-256 digest and length.</summary>
public sealed class EvidenceFile
{
    public string Path { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Bytes { get; set; }

    public void Normalize()
    {
        Path = (Path ?? "").Trim();
        Sha256 = (Sha256 ?? "").Trim().ToLowerInvariant();
        Bytes = Math.Max(0, Bytes);
    }
}

/// <summary>Protected export of a review case: manifest path, digest, protection and optional
/// signature.</summary>
public sealed class EvidencePackage
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string CaseId { get; set; } = "";
    public string GameId { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public string CreatedBy { get; set; } = "";
    public string ManifestPath { get; set; } = "";
    public List<EvidenceFile> Files { get; set; } = [];
    public string Digest { get; set; } = "";
    public string Protection { get; set; } = "";
    public string Signature { get; set; } = "";

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Id = Id.Trim();
        CaseId = (CaseId ?? "").Trim();
        GameId = (GameId ?? "").Trim();
        if (CreatedAt == default) CreatedAt = DateTimeOffset.Now;
        CreatedBy = (CreatedBy ?? "").Trim();
        if (CreatedBy.Length > 120) CreatedBy = CreatedBy[..120];
        ManifestPath = (ManifestPath ?? "").Trim();
        var files = (Files ?? []).Where(file => file is not null).Select(file =>
        {
            file.Normalize();
            return file;
        }).GroupBy(file => file.Path, StringComparer.OrdinalIgnoreCase).Select(group => group.First())
            .Take(512).ToList();
        Files = files;
        Digest = (Digest ?? "").Trim().ToLowerInvariant();
        Protection = (Protection ?? "").Trim();
        if (Protection.Length > 160) Protection = Protection[..160];
        Signature = (Signature ?? "").Trim();
    }

    public EvidencePackage Copy()
    {
        Normalize();
        return new EvidencePackage
        {
            Id = Id, CaseId = CaseId, GameId = GameId, CreatedAt = CreatedAt, CreatedBy = CreatedBy,
            ManifestPath = ManifestPath,
            Files = Files.Select(file => new EvidenceFile { Path = file.Path, Sha256 = file.Sha256, Bytes = file.Bytes }).ToList(),
            Digest = Digest, Protection = Protection, Signature = Signature
        };
    }

    public override string ToString() => $"{Id} · {Files.Count} file(s)";
}

/// <summary>One signed submission queued for a centralized replay center.</summary>
public sealed class GatewaySubmission
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string EvidenceId { get; set; } = "";
    public string CaseId { get; set; } = "";
    public string Endpoint { get; set; } = "";
    public string EnvelopeJson { get; set; } = "";
    public string Signature { get; set; } = "";
    public string Status { get; set; } = "Queued";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? SentAt { get; set; }
    public int Attempts { get; set; }
    public string LastError { get; set; } = "";

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Id = Id.Trim();
        EvidenceId = (EvidenceId ?? "").Trim();
        CaseId = (CaseId ?? "").Trim();
        Endpoint = (Endpoint ?? "").Trim();
        EnvelopeJson ??= "";
        Signature = (Signature ?? "").Trim();
        Status = string.Equals(Status, "Sent", StringComparison.OrdinalIgnoreCase) ? "Sent" : "Queued";
        if (CreatedAt == default) CreatedAt = DateTimeOffset.Now;
        Attempts = Math.Max(0, Attempts);
        LastError = (LastError ?? "").Trim();
        if (LastError.Length > 500) LastError = LastError[..500];
    }
}

/// <summary>Controlled gateway to a centralized replay center. Submissions are queued offline and
/// sealed with HMAC-SHA256 using the shared venue token.</summary>
public sealed class CentralReplayGateway
{
    public string Endpoint { get; set; } = "";
    public string VenueId { get; set; } = "";
    public string SharedToken { get; set; } = "";
    public bool Enabled { get; set; }
    public int RetrySeconds { get; set; } = 30;
    public List<GatewaySubmission> Outbox { get; set; } = [];

    public void Normalize()
    {
        Endpoint = (Endpoint ?? "").Trim();
        VenueId = (VenueId ?? "").Trim();
        SharedToken = (SharedToken ?? "").Trim();
        if (RetrySeconds <= 0) RetrySeconds = 30;
        RetrySeconds = Math.Clamp(RetrySeconds, 1, 3600);
        Outbox = (Outbox ?? []).Where(item => item is not null).Select(item =>
        {
            item.Normalize();
            return item;
        }).GroupBy(item => item.Id, StringComparer.OrdinalIgnoreCase).Select(group => group.First())
            .TakeLast(500).ToList();
    }

    [JsonIgnore]
    public IReadOnlyList<GatewaySubmission> Pending =>
        Outbox.Where(submission => !string.Equals(submission.Status, "Sent", StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>HMAC-SHA256 of the payload as lower-case hex. Empty token returns empty.</summary>
    public static string Sign(string payload, string token)
    {
        if (string.IsNullOrEmpty(token)) return "";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(token));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload ?? ""));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>Verifies a signature made by <see cref="Sign"/>. An empty token or signature fails.</summary>
    public static bool Verify(string payload, string signature, string token)
    {
        if (string.IsNullOrEmpty(token) || string.IsNullOrWhiteSpace(signature)) return false;
        var expected = Sign(payload, token);
        if (expected.Length == 0) return false;
        var actual = signature.Trim().ToLowerInvariant();
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var actualBytes = Encoding.UTF8.GetBytes(actual);
        if (expectedBytes.Length != actualBytes.Length) return false;
        return CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }
}

/// <summary>Stage 3 officiating review workspace: reviewers, review cases with synced camera and
/// frame marks, protected evidence exports and a controlled queue to a centralized replay center.</summary>
public sealed class OfficiatingWorkspace
{
    public List<ReviewerIdentity> Reviewers { get; set; } = [];
    public List<OfficiatingCase> Cases { get; set; } = [];
    public CentralReplayGateway Gateway { get; set; } = new();
    public int MaxMarksPerCase { get; set; } = 500;

    public void Normalize()
    {
        MaxMarksPerCase = Math.Clamp(MaxMarksPerCase <= 0 ? 500 : MaxMarksPerCase, 1, 5000);

        Reviewers = (Reviewers ?? []).Where(reviewer => reviewer is not null).Select(reviewer =>
        {
            reviewer.Normalize();
            return reviewer;
        }).GroupBy(reviewer => reviewer.Name, StringComparer.OrdinalIgnoreCase).Select(group => group.First())
            .Take(128).ToList();

        Cases = (Cases ?? []).Where(reviewCase => reviewCase is not null).Select(reviewCase =>
        {
            reviewCase.Normalize();
            if (reviewCase.Marks.Count > MaxMarksPerCase)
                reviewCase.Marks = reviewCase.Marks.TakeLast(MaxMarksPerCase).ToList();
            return reviewCase;
        }).GroupBy(reviewCase => reviewCase.Id, StringComparer.OrdinalIgnoreCase).Select(group => group.First())
            .Take(256).ToList();

        Gateway ??= new CentralReplayGateway();
        Gateway.Normalize();
    }

    public ReviewerIdentity EnsureReviewer(string name, ReviewerRole role)
    {
        var clean = (name ?? "").Trim();
        if (clean.Length == 0) clean = "Reviewer";
        if (clean.Length > 120) clean = clean[..120];
        if (!Enum.IsDefined(role)) role = ReviewerRole.Reviewer;
        Reviewers ??= [];
        var existing = FindReviewer(clean);
        if (existing is not null)
        {
            existing.Role = role;
            existing.Active = true;
            existing.Normalize();
            return existing;
        }
        var created = new ReviewerIdentity { Name = clean, Role = role, Active = true };
        created.Normalize();
        Reviewers.Add(created);
        if (Reviewers.Count > 128) Reviewers.RemoveRange(0, Reviewers.Count - 128);
        return created;
    }

    public ReviewerIdentity? FindReviewer(string? name)
    {
        var key = (name ?? "").Trim();
        if (key.Length == 0 || Reviewers is null) return null;
        return Reviewers.FirstOrDefault(reviewer => reviewer is not null
            && string.Equals(reviewer.Name, key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>True when the named active reviewer holds the capability: mark, decide, export,
    /// manage or gateway.</summary>
    public bool Can(string? reviewerName, string capability)
    {
        var reviewer = FindReviewer(reviewerName);
        if (reviewer is null || !reviewer.Active) return false;
        return (capability ?? "").Trim().ToLowerInvariant() switch
        {
            "mark" => ReviewerRoles.CanMark(reviewer.Role),
            "decide" => ReviewerRoles.CanDecide(reviewer.Role),
            "export" or "exportevidence" => ReviewerRoles.CanExportEvidence(reviewer.Role),
            "manage" => ReviewerRoles.CanManage(reviewer.Role),
            "gateway" => ReviewerRoles.CanGateway(reviewer.Role),
            _ => false
        };
    }

    public OfficiatingCase OpenCase(string gameId, string gameName, string title, string openedBy,
        IEnumerable<string>? cameras = null, DateTimeOffset? now = null)
    {
        var by = (openedBy ?? "").Trim();
        if (by.Length == 0) by = "Reviewer";
        if (FindReviewer(by) is null) EnsureReviewer(by, ReviewerRole.Reviewer);
        if (!Can(by, "mark"))
            throw new InvalidOperationException($"Reviewer '{by}' is not allowed to open a review case.");

        var cleanCameras = (cameras ?? []).Where(camera => !string.IsNullOrWhiteSpace(camera))
            .Select(camera => camera.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(32).ToList();
        var reviewCase = new OfficiatingCase
        {
            GameId = gameId ?? "",
            GameName = gameName ?? "",
            Title = title ?? "",
            Status = "Open",
            OpenedAt = now ?? DateTimeOffset.Now,
            OpenedBy = by,
            Cameras = cleanCameras,
            SyncCamera = cleanCameras.FirstOrDefault() ?? ""
        };
        reviewCase.Normalize();
        Cases ??= [];
        Cases.Add(reviewCase);
        if (Cases.Count > 256) Cases.RemoveRange(0, Cases.Count - 256);
        return reviewCase;
    }

    public OfficiatingCase? FindCase(string id)
    {
        var key = (id ?? "").Trim();
        if (key.Length == 0 || Cases is null) return null;
        return Cases.FirstOrDefault(reviewCase => reviewCase is not null
            && string.Equals(reviewCase.Id, key, StringComparison.OrdinalIgnoreCase));
    }

    public OfficiatingMark? AddMark(string caseId, int frame, string camera, double x, double y,
        string tool, string color, string note, string by, DateTimeOffset? now = null)
    {
        var reviewer = (by ?? "").Trim();
        if (!Can(reviewer, "mark")) return null;
        var reviewCase = FindCase(caseId);
        if (reviewCase is null) return null;
        if (MaxMarksPerCase <= 0) MaxMarksPerCase = 500;
        if (reviewCase.Marks.Count >= MaxMarksPerCase) return null;

        var mark = new OfficiatingMark
        {
            Frame = frame,
            Camera = camera ?? "",
            X = x,
            Y = y,
            Tool = tool ?? "pen",
            Color = color ?? "#FFFFD400",
            Note = note ?? "",
            CreatedBy = reviewer,
            CreatedAt = now ?? DateTimeOffset.Now
        };
        mark.Normalize();
        reviewCase.Marks.Add(mark);
        reviewCase.SyncFrame = mark.Frame;
        reviewCase.SyncCamera = mark.Camera;
        return mark;
    }

    public bool Sync(string caseId, int frame, string camera, string by)
    {
        if (!Can(by, "mark")) return false;
        var reviewCase = FindCase(caseId);
        if (reviewCase is null) return false;
        reviewCase.SyncFrame = Math.Max(0, frame);
        reviewCase.SyncCamera = (camera ?? "").Trim();
        if (reviewCase.SyncCamera.Length > 120) reviewCase.SyncCamera = reviewCase.SyncCamera[..120];
        return true;
    }

    public bool Decide(string caseId, string decision, string ruleReference, string by, DateTimeOffset? now = null)
    {
        var reviewer = (by ?? "").Trim();
        if (!Can(reviewer, "decide")) return false;
        var reviewCase = FindCase(caseId);
        if (reviewCase is null) return false;
        reviewCase.Decision = (decision ?? "").Trim();
        if (reviewCase.Decision.Length > 500) reviewCase.Decision = reviewCase.Decision[..500];
        reviewCase.RuleReference = (ruleReference ?? "").Trim();
        if (reviewCase.RuleReference.Length > 240) reviewCase.RuleReference = reviewCase.RuleReference[..240];
        reviewCase.DecisionBy = reviewer;
        reviewCase.DecidedAt = now ?? DateTimeOffset.Now;
        reviewCase.Status = "Decided";
        return true;
    }

    public EvidencePackage? ExportEvidence(string caseId, string folder, string by, DateTimeOffset? now = null)
    {
        var reviewer = (by ?? "").Trim();
        if (string.IsNullOrWhiteSpace(reviewer) || !Can(reviewer, "export"))
            throw new InvalidOperationException($"Reviewer '{reviewer}' is not allowed to export evidence.");
        var reviewCase = FindCase(caseId);
        if (reviewCase is null)
            throw new InvalidOperationException($"Review case '{caseId}' was not found.");
        var targetFolder = (folder ?? "").Trim();
        if (targetFolder.Length == 0)
            throw new InvalidOperationException("Choose a folder for the evidence export.");
        try { Directory.CreateDirectory(targetFolder); }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"The evidence folder could not be created: {ex.Message}", ex);
        }

        var exportAt = now ?? DateTimeOffset.Now;
        var token = (Gateway?.SharedToken ?? "").Trim();
        var protection = token.Length > 0 ? "SHA-256 digest + HMAC-SHA256" : "SHA-256 digest";
        var snapshot = reviewCase.Copy();
        var payload = new
        {
            caseSnapshot = snapshot,
            exportedBy = reviewer,
            exportedAt = exportAt,
            protection
        };
        var options = new JsonSerializerOptions { WriteIndented = true };
        var content = JsonSerializer.Serialize(payload, options);
        var bytes = Encoding.UTF8.GetBytes(content);
        var digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var signature = token.Length > 0 ? CentralReplayGateway.Sign(content, token) : "";

        var fileName = $"evidence-{SafeFileName(reviewCase.Id)}.json";
        var path = Path.Combine(targetFolder, fileName);
        try
        {
            var temp = path + ".tmp";
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, true);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"The evidence file could not be written: {ex.Message}", ex);
        }

        var package = new EvidencePackage
        {
            CaseId = reviewCase.Id,
            GameId = reviewCase.GameId,
            CreatedAt = exportAt,
            CreatedBy = reviewer,
            ManifestPath = path,
            Files = [new EvidenceFile { Path = path, Sha256 = digest, Bytes = bytes.Length }],
            Digest = digest,
            Protection = protection,
            Signature = signature
        };
        package.Normalize();
        return package;
    }

    public bool VerifyEvidence(EvidencePackage package)
    {
        if (package is null) return false;
        var path = (package.ManifestPath ?? "").Trim();
        if (path.Length == 0 || !File.Exists(path)) return false;
        try
        {
            var bytes = File.ReadAllBytes(path);
            var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(package.Digest)
                || !string.Equals(hash, package.Digest.Trim(), StringComparison.OrdinalIgnoreCase))
                return false;
            var entry = package.Files?.FirstOrDefault(file => file is not null
                && string.Equals(file.Path, path, StringComparison.OrdinalIgnoreCase));
            if (entry is null) return false;
            if (!string.Equals(hash, entry.Sha256, StringComparison.OrdinalIgnoreCase)) return false;
            if (entry.Bytes != bytes.Length) return false;
            return true;
        }
        catch { return false; }
    }

    public GatewaySubmission? SubmitToGateway(EvidencePackage package, DateTimeOffset? now = null)
    {
        Gateway ??= new CentralReplayGateway();
        if (!Gateway.Enabled || package is null) return null;
        var at = now ?? DateTimeOffset.Now;
        var snapshot = FindCase(package.CaseId) ?? new OfficiatingCase { Id = package.CaseId, GameId = package.GameId };
        var envelope = new
        {
            venueId = Gateway.VenueId,
            caseId = package.CaseId,
            evidenceId = package.Id,
            digest = package.Digest,
            exportedAt = package.CreatedAt,
            marks = snapshot.Marks.Select(mark => new
            {
                frame = mark.Frame,
                camera = mark.Camera,
                x = mark.X,
                y = mark.Y,
                tool = mark.Tool,
                color = mark.Color,
                note = mark.Note,
                by = mark.CreatedBy,
                at = mark.CreatedAt
            }).ToList()
        };
        var envelopeJson = JsonSerializer.Serialize(envelope);
        var submission = new GatewaySubmission
        {
            EvidenceId = package.Id,
            CaseId = package.CaseId,
            Endpoint = (Gateway.Endpoint ?? "").Trim(),
            EnvelopeJson = envelopeJson,
            Signature = CentralReplayGateway.Sign(envelopeJson, Gateway.SharedToken),
            Status = "Queued",
            CreatedAt = at
        };
        if (submission.Endpoint.Length == 0) submission.LastError = "no gateway endpoint";
        submission.Normalize();
        Gateway.Outbox ??= [];
        Gateway.Outbox.Add(submission);
        if (Gateway.Outbox.Count > 500) Gateway.Outbox.RemoveRange(0, Gateway.Outbox.Count - 500);
        return submission;
    }

    public bool MarkGatewaySent(string submissionId, DateTimeOffset now, string? error = null)
    {
        var key = (submissionId ?? "").Trim();
        if (key.Length == 0 || Gateway?.Outbox is null) return false;
        var submission = Gateway.Outbox.FirstOrDefault(item => item is not null
            && string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase));
        if (submission is null) return false;
        submission.Attempts = Math.Max(0, submission.Attempts) + 1;
        if (string.IsNullOrWhiteSpace(error))
        {
            submission.Status = "Sent";
            submission.SentAt = now;
            submission.LastError = "";
        }
        else
        {
            submission.Status = "Queued";
            submission.LastError = error.Trim();
            if (submission.LastError.Length > 500) submission.LastError = submission.LastError[..500];
        }
        return true;
    }

    public string Summary
    {
        get
        {
            var cases = Cases ?? [];
            var open = cases.Count(reviewCase => string.Equals(reviewCase.Status, "Open", StringComparison.OrdinalIgnoreCase));
            var decided = cases.Count(reviewCase => string.Equals(reviewCase.Status, "Decided", StringComparison.OrdinalIgnoreCase));
            var pending = Gateway?.Pending.Count ?? 0;
            var reviewers = Reviewers?.Count ?? 0;
            return $"{cases.Count} case{(cases.Count == 1 ? "" : "s")} · {open} open · {decided} decided · "
                + $"{reviewers} reviewer{(reviewers == 1 ? "" : "s")} · {pending} gateway queued";
        }
    }

    static string SafeFileName(string? value)
    {
        var clean = (value ?? "").Trim();
        if (clean.Length == 0) return "case";
        var invalid = Path.GetInvalidFileNameChars();
        var chars = clean.Select(ch => invalid.Contains(ch) ? '-' : ch).ToArray();
        var safe = new string(chars).Trim();
        return safe.Length == 0 ? "case" : safe;
    }
}
