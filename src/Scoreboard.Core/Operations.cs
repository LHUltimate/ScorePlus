using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Scoreboard.Core;

// ── Roles ───────────────────────────────────────────────────────────────────────────────────

/// <summary>What an operator is allowed to do. The roles are the ones a venue actually staffs:
/// someone scores, someone runs graphics, someone runs the room, someone owns the machine.</summary>
public enum OperatorRole { Viewer, Scorekeeper, Graphics, Venue, Admin }

/// <summary>The actions a role can be granted. One list, so a permission check is never a special case.</summary>
public enum OperatorPermission { Score, Graphics, Cues, Video, Venue, Operations }

/// <summary>Who can do what. Kept in Core so the console, the phone remote and the venue API all
/// ask one function the same question.</summary>
public static class OperatorPermissions
{
    public static IReadOnlySet<OperatorPermission> For(OperatorRole role) => role switch
    {
        OperatorRole.Admin => Enum.GetValues<OperatorPermission>().ToHashSet(),
        OperatorRole.Scorekeeper => new HashSet<OperatorPermission> { OperatorPermission.Score, OperatorPermission.Cues },
        OperatorRole.Graphics => new HashSet<OperatorPermission>
            { OperatorPermission.Graphics, OperatorPermission.Cues, OperatorPermission.Video },
        OperatorRole.Venue => new HashSet<OperatorPermission>
            { OperatorPermission.Venue, OperatorPermission.Cues, OperatorPermission.Operations },
        _ => new HashSet<OperatorPermission>()
    };

    public static bool Allows(OperatorRole role, OperatorPermission permission) => For(role).Contains(permission);

    public static string Label(OperatorRole role) => role switch
    {
        OperatorRole.Scorekeeper => "Scorekeeper · score and cues",
        OperatorRole.Graphics => "Graphics · layouts, video and cues",
        OperatorRole.Venue => "Venue · room control and operations",
        OperatorRole.Admin => "Administrator · everything, including operations",
        _ => "Viewer · can watch, cannot change the show"
    };

    public static string ShortLabel(OperatorRole role) => role switch
    {
        OperatorRole.Scorekeeper => "SCORE",
        OperatorRole.Graphics => "GFX",
        OperatorRole.Venue => "VENUE",
        OperatorRole.Admin => "ADMIN",
        _ => "VIEW"
    };
}

/// <summary>One named operator. A PIN is optional: it is a guard against a stray scorekeeper
/// pressing GO, not a security boundary, and it is never written in clear text.</summary>
public sealed class OperatorAccount
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Operator";
    public OperatorRole Role { get; set; } = OperatorRole.Admin;
    public string PinHash { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public DateTimeOffset? LastSignedInAt { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string RoleLabel => OperatorPermissions.ShortLabel(Role);

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasPin => !string.IsNullOrWhiteSpace(PinHash);

    public bool CheckPin(string? pin) =>
        !HasPin || string.Equals(PinHash, PinHashOf(pin), StringComparison.OrdinalIgnoreCase);

    public void SetPin(string? pin) => PinHash = HasPin && string.IsNullOrWhiteSpace(pin)
        ? PinHash : PinHashOf(pin);

    /// <summary>A salted-free digest is deliberate: a four-digit show PIN is not a password, and
    /// storing it as a hash keeps it off a shared screen and out of a copied settings file.</summary>
    public static string PinHashOf(string? pin)
    {
        var text = (pin ?? "").Trim();
        if (text.Length == 0) return "";
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes("ScorePlus" + text));
        return Convert.ToHexString(bytes)[..16];
    }

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = "Operator";
        if (Name.Length > 60) Name = Name[..60];
        if (!Enum.IsDefined(Role)) Role = OperatorRole.Viewer;
        PinHash = (PinHash ?? "").Trim();
        if (PinHash.Length > 64) PinHash = PinHash[..64];
    }

    public override string ToString() => $"{Name} · {Role}";
}

/// <summary>Who is signed in right now, and what that person may do.</summary>
public sealed class OperatorSession
{
    public OperatorAccount? Account { get; private set; }
    /// <summary>Every session has an actor, even an unnamed one, so the audit trail is never blank.</summary>
    public string Name => Account?.Name ?? "Local operator";
    public OperatorRole Role => Account?.Role ?? OperatorRole.Admin;
    public bool SignedIn => Account is not null;

    public void SignIn(OperatorAccount? account)
    {
        Account = account;
        if (account is not null) account.LastSignedInAt = DateTimeOffset.Now;
    }

    public void SignOut() => Account = null;

    public bool Can(OperatorPermission permission) => OperatorPermissions.Allows(Role, permission);
    public string PermissionLine => SignedIn
        ? $"{Name} · {OperatorPermissions.Label(Role)}"
        : "No operator signed in · the console uses an unrestricted local operator";
}

// ── Audit ───────────────────────────────────────────────────────────────────────────────────

/// <summary>One recorded change: who, when, what and on which part of the show.</summary>
public sealed class AuditEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset At { get; set; } = DateTimeOffset.Now;
    public string Operator { get; set; } = "";
    public OperatorRole Role { get; set; } = OperatorRole.Admin;
    public string Category { get; set; } = "show";
    public string Action { get; set; } = "";
    public string Detail { get; set; } = "";

    public string Label => $"{At:HH:mm:ss} · {Action}{(Detail.Length == 0 ? "" : " · " + Detail)} · {Operator}";

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Operator = (Operator ?? "").Trim();
        if (Operator.Length == 0) Operator = "Local operator";
        Category = (Category ?? "").Trim();
        if (Category.Length == 0) Category = "show";
        Action = (Action ?? "").Trim();
        if (Action.Length == 0) Action = "Change";
        Detail = (Detail ?? "").Trim();
        if (Detail.Length > 240) Detail = Detail[..240];
        if (!Enum.IsDefined(Role)) Role = OperatorRole.Admin;
    }
}

/// <summary>
/// The answer to "who changed the score at 19:42". Entries are appended by the show itself, so the
/// same trail answers a question about a score, a layout, a device or an emergency.
/// </summary>
public sealed class AuditTrail
{
    readonly List<AuditEntry> _entries;
    public const int Cap = 5000;

    public AuditTrail(List<AuditEntry>? entries = null) => _entries = entries ?? [];

    /// <summary>Set by the signed-in session, so a caller never has to pass a name.</summary>
    public string Actor { get; set; } = "Local operator";
    public OperatorRole Role { get; set; } = OperatorRole.Admin;

    public IReadOnlyList<AuditEntry> Entries => _entries;

    public AuditEntry Record(string action, string detail = "", string category = "show")
    {
        var entry = new AuditEntry
        {
            At = DateTimeOffset.Now,
            Operator = Actor,
            Role = Role,
            Category = (category ?? "show").Trim(),
            Action = action ?? "",
            Detail = detail ?? ""
        };
        entry.Normalize();
        _entries.Add(entry);
        // The trail is a ring: a long show must never grow a file without a bound.
        if (_entries.Count > Cap) _entries.RemoveRange(0, _entries.Count - Cap);
        return entry;
    }

    public IReadOnlyList<AuditEntry> Between(DateTimeOffset from, DateTimeOffset to) =>
        _entries.Where(entry => entry.At >= from && entry.At <= to)
            .OrderBy(entry => entry.At).ToList();

    public IReadOnlyList<AuditEntry> Search(string? text, string? category = null)
    {
        var needle = (text ?? "").Trim();
        return _entries
            .Where(entry => category is null || string.Equals(entry.Category, category, StringComparison.OrdinalIgnoreCase))
            .Where(entry => needle.Length == 0
                || entry.Action.Contains(needle, StringComparison.OrdinalIgnoreCase)
                || entry.Detail.Contains(needle, StringComparison.OrdinalIgnoreCase)
                || entry.Operator.Contains(needle, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(entry => entry.At)
            .ToList();
    }

    /// <summary>The entry for a moment, nearest first inside a one-minute window. The window is
    /// what makes "at 19:42" answerable when the change landed at 19:42:37.</summary>
    public AuditEntry? At(DateTimeOffset at, string? category = null, TimeSpan? window = null)
    {
        var span = window ?? TimeSpan.FromMinutes(1);
        return _entries
            .Where(entry => category is null || string.Equals(entry.Category, category, StringComparison.OrdinalIgnoreCase))
            .Where(entry => entry.At >= at - span && entry.At <= at + span)
            .OrderBy(entry => Math.Abs((entry.At - at).TotalSeconds))
            .FirstOrDefault();
    }

    public string Answer(DateTimeOffset at, string? category = null)
    {
        var entry = At(at, category);
        if (entry is null)
            return $"No {(category ?? "show")} change was recorded around {at:HH:mm}.";
        var offset = (entry.At - at).TotalSeconds;
        var when = Math.Abs(offset) < 1 ? "at " + entry.At.ToString("HH:mm:ss", CultureInfo.InvariantCulture)
            : $"{entry.At:HH:mm:ss} ({Math.Abs(offset):0}s {(offset < 0 ? "before" : "after")} {at:HH:mm})";
        return $"{entry.Action}{(entry.Detail.Length == 0 ? "" : " · " + entry.Detail)} at {when} by {entry.Operator} ({OperatorPermissions.ShortLabel(entry.Role)})";
    }

    public void Normalize()
    {
        _entries.RemoveAll(entry => entry is null);
        foreach (var entry in _entries) entry.Normalize();
        _entries.Sort((left, right) => left.At.CompareTo(right.At));
        if (_entries.Count > Cap) _entries.RemoveRange(0, _entries.Count - Cap);
    }
}

// ── Failover ────────────────────────────────────────────────────────────────────────────────

/// <summary>Two machines, one show: the backup mirrors the console and takes over when the lease
/// the primary holds runs out.</summary>
public sealed class FailoverSettings
{
    public bool Enabled { get; set; }
    public string MachineName { get; set; } = Environment.MachineName;
    public string PeerUrl { get; set; } = "http://127.0.0.1:8791";
    public int Port { get; set; } = 8791;
    public string Token { get; set; } = "";
    /// <summary>How long a lease lasts. A backup waits this long after the last heartbeat before it
    /// promotes itself, so a brief network hiccup never flips the show.</summary>
    public double LeaseSeconds { get; set; } = 8;
    /// <summary>A backup promotes itself when the lease expires. Off means a human must press Claim.</summary>
    public bool AutoPromote { get; set; } = true;

    public void Normalize()
    {
        MachineName = (MachineName ?? "").Trim();
        if (MachineName.Length == 0) MachineName = Environment.MachineName;
        if (MachineName.Length > 60) MachineName = MachineName[..60];
        PeerUrl = (PeerUrl ?? "").Trim().TrimEnd('/');
        Port = Math.Clamp(Port, 1024, 65535);
        Token = (Token ?? "").Trim();
        if (Token.Length > 120) Token = Token[..120];
        LeaseSeconds = Math.Clamp(double.IsFinite(LeaseSeconds) ? LeaseSeconds : 8, 2, 120);
    }
}

/// <summary>Who owns the show right now. Replicated between the two machines.</summary>
public sealed class FailoverCluster
{
    public string PrimaryMachine { get; set; } = "";
    public string LeaseId { get; set; } = "";
    public DateTimeOffset? LeaseUntil { get; set; }
    public long Revision { get; set; }
    public DateTimeOffset? LastSyncAt { get; set; }
    /// <summary>A digest of the show file last replicated, so the console can say the backup holds
    /// exactly the show it just saved rather than guessing.</summary>
    public string LastSnapshotHash { get; set; } = "";
    public string LastSnapshotFrom { get; set; } = "";

    public void Normalize()
    {
        PrimaryMachine = (PrimaryMachine ?? "").Trim();
        LeaseId = (LeaseId ?? "").Trim();
        if (Revision < 0) Revision = 0;
        LastSnapshotHash = (LastSnapshotHash ?? "").Trim();
        LastSnapshotFrom = (LastSnapshotFrom ?? "").Trim();
    }
}

/// <summary>The lease rules. Both machines run the same code, so they cannot disagree about who is
/// live: the primary renews, and nobody else may claim until the lease has actually expired.</summary>
public static class FailoverRules
{
    public static bool HasLease(FailoverCluster cluster, DateTimeOffset now) =>
        cluster.LeaseUntil is { } until && until > now;

    public static bool IsLive(FailoverCluster cluster, string machine, DateTimeOffset now) =>
        HasLease(cluster, now)
        && string.Equals(cluster.PrimaryMachine, machine, StringComparison.OrdinalIgnoreCase);

    public static double LeaseLeft(FailoverCluster cluster, DateTimeOffset now) =>
        cluster.LeaseUntil is { } until ? Math.Max(0, (until - now).TotalSeconds) : 0;

    public static bool CanClaim(FailoverCluster cluster, string machine, DateTimeOffset now)
    {
        if (!HasLease(cluster, now)) return true;
        // A machine that already holds the lease renews it rather than claiming again.
        return string.Equals(cluster.PrimaryMachine, machine, StringComparison.OrdinalIgnoreCase);
    }

    public static FailoverCluster Claim(FailoverCluster cluster, string machine, DateTimeOffset now, double seconds)
    {
        cluster.PrimaryMachine = (machine ?? "").Trim();
        cluster.LeaseId = Guid.NewGuid().ToString("N");
        cluster.LeaseUntil = now.AddSeconds(Math.Clamp(seconds, 2, 120));
        cluster.Revision++;
        return cluster;
    }

    public static FailoverCluster Heartbeat(FailoverCluster cluster, string machine, DateTimeOffset now, double seconds)
    {
        // Only the holder renews. A backup that "heartbeats" must not keep a dead primary alive.
        if (!string.Equals(cluster.PrimaryMachine, machine, StringComparison.OrdinalIgnoreCase))
            return cluster;
        cluster.LeaseUntil = now.AddSeconds(Math.Clamp(seconds, 2, 120));
        cluster.Revision++;
        return cluster;
    }

    public static FailoverCluster Demote(FailoverCluster cluster, string machine, DateTimeOffset now)
    {
        if (!string.Equals(cluster.PrimaryMachine, machine, StringComparison.OrdinalIgnoreCase)) return cluster;
        cluster.PrimaryMachine = "";
        cluster.LeaseUntil = now;
        cluster.Revision++;
        return cluster;
    }

    public static string StateLabel(FailoverCluster cluster, string machine, DateTimeOffset now, bool enabled)
    {
        if (!enabled) return "OFF · single machine";
        if (IsLive(cluster, machine, now)) return $"PRIMARY · lease {LeaseLeft(cluster, now):0}s";
        if (HasLease(cluster, now)) return $"BACKUP · {cluster.PrimaryMachine} live";
        return "BACKUP · lease free · ready to take over";
    }

    /// <summary>The written procedure the console shows beside the failover status. A failover that
    /// has not been rehearsed is not a failover.</summary>
    public static IReadOnlyList<string> Procedure { get; } =
    [
        "1 · Both machines run ScorePlus with the same show file and the same failover token.",
        "2 · The primary holds the lease and sends the show file and audit trail to the backup every few seconds.",
        "3 · If the primary stops, the backup waits for the lease to expire (8s by default) and promotes itself.",
        "4 · The promoted machine publishes from the show it already holds; nothing is re-imported.",
        "5 · The old primary reopens as a backup: it signs in, takes the lease back only if the show is quiet.",
        "6 · Time the switch during a rehearsal and write the measured seconds down. If it is over 15s, shorten the lease."
    ];
}

// ── Backups ─────────────────────────────────────────────────────────────────────────────────

/// <summary>One file inside a backup point, with the digest that proves the copy is intact.</summary>
public sealed class BackupFile
{
    public string Name { get; set; } = "";
    public string OriginalPath { get; set; } = "";
    public long Bytes { get; set; }
    public string Sha256 { get; set; } = "";
}

/// <summary>A versioned restore point: what was copied, when, from which machine and how big.</summary>
public sealed class BackupPoint
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Label { get; set; } = "Backup";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public string Machine { get; set; } = Environment.MachineName;
    public List<BackupFile> Files { get; set; } = [];

    [System.Text.Json.Serialization.JsonIgnore]
    public long Bytes => Files.Sum(file => file.Bytes);

    public string Summary => $"{CreatedAt:yyyy-MM-dd HH:mm:ss} · {Label} · {Files.Count} file{(Files.Count == 1 ? "" : "s")} · {Bytes / 1024.0:0} KB";

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Label = (Label ?? "").Trim();
        if (Label.Length == 0) Label = "Backup";
        Machine = (Machine ?? "").Trim();
        Files ??= [];
        Files = Files.Where(file => file is not null).Take(256).ToList();
        foreach (var file in Files)
        {
            file.Name = (file.Name ?? "").Trim();
            file.OriginalPath = (file.OriginalPath ?? "").Trim();
            file.Sha256 = (file.Sha256 ?? "").Trim();
        }
    }
}

/// <summary>
/// Versioned backups of the files a show cannot be rebuilt without. The files live beside a
/// manifest, every copy carries its SHA-256, and a restore takes a backup of the current state
/// first — a restore is a change like any other, and it must be undoable.
/// </summary>
public sealed class BackupStore
{
    public string Folder { get; }
    public List<BackupPoint> Points { get; private set; } = [];

    public BackupStore(string? folder = null)
    {
        Folder = string.IsNullOrWhiteSpace(folder) ? AppPaths.Combine("backups") : folder!;
        Reload();
    }

    string ManifestPath => System.IO.Path.Combine(Folder, "backups.json");

    public void Reload()
    {
        try
        {
            if (System.IO.File.Exists(ManifestPath))
            {
                var loaded = JsonSerializer.Deserialize<List<BackupPoint>>(System.IO.File.ReadAllText(ManifestPath));
                if (loaded is not null) Points = loaded;
            }
        }
        catch { Points = []; }
        Normalize();
    }

    void Normalize()
    {
        Points ??= [];
        Points = Points.Where(point => point is not null).Take(200).ToList();
        foreach (var point in Points) point.Normalize();
        Points.Sort((left, right) => right.CreatedAt.CompareTo(left.CreatedAt));
    }

    /// <summary>Copies the current files into a new point. A missing file is recorded as missing
    /// rather than failing the whole backup, so one deleted clip cannot cost the operator a backup.</summary>
    public BackupPoint? Create(string label, IEnumerable<string>? paths)
    {
        var files = (paths ?? []).Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (files.Count == 0) return null;
        try { System.IO.Directory.CreateDirectory(Folder); } catch { return null; }
        var point = new BackupPoint { Label = (label ?? "").Trim(), Machine = Environment.MachineName };
        if (point.Label.Length == 0) point.Label = "Backup";
        var folder = System.IO.Path.Combine(Folder, point.Id);
        try { System.IO.Directory.CreateDirectory(folder); } catch { return null; }
        var index = 0;
        foreach (var path in files)
        {
            if (!System.IO.File.Exists(path)) continue;
            try
            {
                var name = System.IO.Path.GetFileName(path);
                var copy = System.IO.Path.Combine(folder, $"{index++}-{name}");
                System.IO.File.Copy(path, copy, true);
                var info = new System.IO.FileInfo(copy);
                point.Files.Add(new BackupFile
                {
                    Name = name,
                    OriginalPath = System.IO.Path.GetFullPath(path),
                    Bytes = info.Length,
                    Sha256 = HashFile(copy)
                });
            }
            catch { }
        }
        if (point.Files.Count == 0)
        {
            try { System.IO.Directory.Delete(folder, true); } catch { }
            return null;
        }
        point.Normalize();
        Points.Insert(0, point);
        Save();
        return point;
    }

    /// <summary>Restores a point over the files it was taken from, after taking a "before restore"
    /// point so the restore itself can be undone.</summary>
    public bool Restore(string? id, out string message)
    {
        message = "";
        var point = Points.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, id, StringComparison.OrdinalIgnoreCase));
        if (point is null) { message = "That backup point no longer exists."; return false; }
        var current = point.Files.Select(file => file.OriginalPath).Where(path => path.Length > 0).ToList();
        if (current.Count > 0) Create("Before restore", current);
        var restored = 0;
        foreach (var (file, index) in point.Files.Select((file, index) => (file, index)))
        {
            var from = System.IO.Path.Combine(Folder, point.Id, $"{index}-{file.Name}");
            if (!System.IO.File.Exists(from) || file.OriginalPath.Length == 0) continue;
            try
            {
                var target = file.OriginalPath;
                var folder = System.IO.Path.GetDirectoryName(target);
                if (!string.IsNullOrWhiteSpace(folder)) System.IO.Directory.CreateDirectory(folder);
                // Write beside the target first: an interrupted restore must not leave half a show file.
                var temp = target + ".restore.tmp";
                System.IO.File.Copy(from, temp, true);
                System.IO.File.Move(temp, target, true);
                restored++;
            }
            catch (Exception ex) { message = $"Restore stopped on {file.Name}: {ex.Message}"; return false; }
        }
        message = $"Restored {restored} file{(restored == 1 ? "" : "s")} from {point.CreatedAt:HH:mm:ss}.";
        return restored > 0;
    }

    /// <summary>Keeps the newest N points and removes the rest, folders included.</summary>
    public int Prune(int keep)
    {
        var limit = Math.Clamp(keep, 1, 200);
        var removed = 0;
        foreach (var point in Points.Skip(limit).ToList())
        {
            try { System.IO.Directory.Delete(System.IO.Path.Combine(Folder, point.Id), true); } catch { }
            Points.Remove(point);
            removed++;
        }
        if (removed > 0) Save();
        return removed;
    }

    public void Save()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Folder);
            var json = JsonSerializer.Serialize(Points.Take(200).ToList(), new JsonSerializerOptions { WriteIndented = true });
            var temp = ManifestPath + ".tmp";
            System.IO.File.WriteAllText(temp, json);
            System.IO.File.Move(temp, ManifestPath, true);
        }
        catch { }
    }

    public static string HashFile(string path)
    {
        try
        {
            using var stream = System.IO.File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        catch { return ""; }
    }
}

// ── Rollouts ────────────────────────────────────────────────────────────────────────────────

/// <summary>Where one node is in a rollout.</summary>
public enum RolloutState { Pending, Staged, Applied, Failed, RolledBack }

/// <summary>One node in a rollout, with the result it reported.</summary>
public sealed class RolloutTarget
{
    public string NodeId { get; set; } = "";
    public string NodeName { get; set; } = "";
    public RolloutState State { get; set; } = RolloutState.Pending;
    public string Error { get; set; } = "";
    public DateTimeOffset? AppliedAt { get; set; }

    public string StateLabel => State switch
    {
        RolloutState.Staged => "staged",
        RolloutState.Applied => "applied",
        RolloutState.Failed => "FAILED",
        RolloutState.RolledBack => "rolled back",
        _ => "pending"
    };
}

/// <summary>
/// A signed package pushed to nodes in stages. The first failed node pauses the whole rollout, so a
/// bad build reaches one screen instead of the building.
/// </summary>
public sealed class RolloutPlan
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Node update";
    public string PackageVersion { get; set; } = "";
    public string PackageHash { get; set; } = "";
    public string Signature { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public List<RolloutTarget> Targets { get; set; } = [];
    public bool Paused { get; set; }
    public string PausedReason { get; set; } = "";

    public int AppliedCount => Targets.Count(target => target.State == RolloutState.Applied);
    public int FailedCount => Targets.Count(target => target.State == RolloutState.Failed);
    public int StagedCount => Targets.Count(target => target.State == RolloutState.Staged);
    public bool Complete => Targets.Count > 0 && Targets.All(target =>
        target.State is RolloutState.Applied or RolloutState.RolledBack);

    public string Summary => $"{Name} · {PackageVersion} · {AppliedCount}/{Targets.Count} applied"
        + (FailedCount > 0 ? $" · {FailedCount} failed" : "")
        + (Paused ? " · PAUSED" : "");

    public RolloutTarget? Target(string? nodeId) => Targets.FirstOrDefault(target =>
        string.Equals(target.NodeId, nodeId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Moves every pending node to staged: the package is ready, nothing is on air yet.</summary>
    public int Stage()
    {
        var staged = 0;
        foreach (var target in Targets.Where(target => target.State == RolloutState.Pending))
        {
            target.State = RolloutState.Staged;
            staged++;
        }
        return staged;
    }

    /// <summary>Records one node's result. A failure pauses the rollout and names the node.</summary>
    public bool Apply(string? nodeId, bool ok, string error = "")
    {
        var target = Target(nodeId);
        if (target is null) return false;
        if (ok)
        {
            target.State = RolloutState.Applied;
            target.Error = "";
            target.AppliedAt = DateTimeOffset.Now;
            return true;
        }
        target.State = RolloutState.Failed;
        target.Error = string.IsNullOrWhiteSpace(error) ? "The node refused the package." : error.Trim();
        Paused = true;
        PausedReason = $"{target.NodeName} failed: {target.Error}";
        return false;
    }

    public bool RollBack(string? nodeId)
    {
        var target = Target(nodeId);
        if (target is null) return false;
        // A rollout that has already been rolled back is not a failure to retry.
        if (target.State is RolloutState.Pending or RolloutState.RolledBack) return false;
        target.State = RolloutState.RolledBack;
        target.Error = "";
        target.AppliedAt = null;
        if (FailedCount == 0)
        {
            Paused = false;
            PausedReason = "";
        }
        return true;
    }

    /// <summary>The whole package out of the building: every node that took it goes back to the
    /// build it had before. A staged node was never installed, so it returns to pending.</summary>
    public int RollBackAll()
    {
        var count = 0;
        foreach (var target in Targets)
        {
            switch (target.State)
            {
                case RolloutState.Applied:
                case RolloutState.Failed:
                    target.State = RolloutState.RolledBack;
                    target.Error = "";
                    target.AppliedAt = null;
                    count++;
                    break;
                case RolloutState.Staged:
                    target.State = RolloutState.Pending;
                    break;
            }
        }
        Paused = false;
        PausedReason = "";
        return count;
    }

    public bool Resume()
    {
        if (!Paused) return false;
        Paused = false;
        PausedReason = "";
        return true;
    }

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = "Node update";
        PackageVersion = (PackageVersion ?? "").Trim();
        PackageHash = (PackageHash ?? "").Trim();
        Signature = (Signature ?? "").Trim();
        PausedReason = (PausedReason ?? "").Trim();
        Targets ??= [];
        Targets = Targets.Where(target => target is not null).Take(128).ToList();
        foreach (var target in Targets)
        {
            target.NodeId = (target.NodeId ?? "").Trim();
            target.NodeName = (target.NodeName ?? "").Trim();
            target.Error = (target.Error ?? "").Trim();
            if (!Enum.IsDefined(target.State)) target.State = RolloutState.Pending;
        }
    }
}

/// <summary>Package signatures: an HMAC over the package digest with the venue token, so a rollout
/// is refused if either the package or the token is not the one the venue staged.</summary>
public static class RolloutSignature
{
    public static string Sign(string? packageHash, string? token)
    {
        var key = Encoding.UTF8.GetBytes((token ?? "").Trim());
        var body = Encoding.UTF8.GetBytes((packageHash ?? "").Trim().ToUpperInvariant());
        return Convert.ToHexString(HMACSHA256.HashData(key, body)).ToLowerInvariant();
    }

    public static bool Verify(string? packageHash, string? signature, string? token)
    {
        var expected = Sign(packageHash, token);
        return expected.Length > 0 && string.Equals(expected, (signature ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
    }
}

// ── Rehearsal ───────────────────────────────────────────────────────────────────────────────

/// <summary>
/// Runs the show without publishing. Cues, macros and hand-overs all run; every publish is held and
/// listed, so the operator can rehearse a first show without a single frame reaching a screen.
/// </summary>
public sealed class RehearsalSession
{
    public bool Enabled { get; set; }
    public string StartedBy { get; set; } = "";
    public DateTimeOffset? StartedAt { get; set; }
    public List<string> Held { get; set; } = [];
    public const int Cap = 200;

    public void Start(string operatorName)
    {
        Enabled = true;
        StartedBy = (operatorName ?? "").Trim();
        StartedAt = DateTimeOffset.Now;
        Held.Clear();
    }

    public void Stop()
    {
        Enabled = false;
        StartedBy = "";
        StartedAt = null;
    }

    /// <summary>Records a publish that was held instead of sent to an audience output.</summary>
    public void Hold(string what)
    {
        Held.Add($"{DateTimeOffset.Now:HH:mm:ss} · {what}");
        if (Held.Count > Cap) Held.RemoveRange(0, Held.Count - Cap);
    }

    public string Banner => Enabled
        ? $"REHEARSAL · {Held.Count} publish{(Held.Count == 1 ? "" : "es")} held"
        : "LIVE · publishing";

    public void Normalize()
    {
        StartedBy = (StartedBy ?? "").Trim();
        Held ??= [];
        Held = Held.Take(Cap).ToList();
        if (!Enabled) { StartedBy = ""; StartedAt = null; }
    }
}

// ── Monitoring ─────────────────────────────────────────────────────────────────────────────

/// <summary>One machine, node or display as the monitoring page sees it.</summary>
public sealed record MonitoredSurface(string Kind, string Name, string Detail, string State, string Note)
{
    public bool NeedsAttention => State is "offline" or "stale" or "error";
}

/// <summary>One list of every computer, node and display with the states that mean something.</summary>
public static class MonitoringReport
{
    public static List<MonitoredSurface> Build(string? machineName, IEnumerable<ScorebugDisplay>? displays,
        IEnumerable<DisplayNode>? nodes, DateTimeOffset now, double staleSeconds = 10)
    {
        var rows = new List<MonitoredSurface>();
        rows.Add(new MonitoredSurface("Console", string.IsNullOrWhiteSpace(machineName) ? "This machine" : machineName,
            "Show console · the source of show state", "online", ""));
        foreach (var node in nodes ?? [])
        {
            if (node is null) continue;
            var health = node.Health ?? new NodeHealthReport();
            var age = health.LastSeen == default ? double.MaxValue : (now - health.LastSeen).TotalSeconds;
            var state = !node.Enabled ? "disabled"
                : health.Error.Length > 0 ? "error"
                : age > staleSeconds * 3 ? "offline"
                : health.Stale || age > staleSeconds ? "stale"
                : "online";
            var detail = $"{node.Role} · {node.Address}:{node.Port}"
                + (health.Version.Length > 0 ? $" · v{health.Version}" : "")
                + (health.Resolution.Length > 0 ? $" · {health.Resolution}" : "");
            var note = state switch
            {
                "disabled" => "switched off in the venue",
                "error" => health.Error,
                "offline" => age == double.MaxValue ? "never reported" : $"no report for {age:0}s",
                "stale" => $"last frame {age:0}s ago",
                _ => health.DriftMs > 0 ? $"drift {health.DriftMs:0}ms" : "rendering"
            };
            rows.Add(new MonitoredSurface("Node", node.Name, detail, state, note));
        }
        foreach (var display in displays ?? [])
        {
            if (display is null) continue;
            var layout = display.Layouts.ElementAtOrDefault(
                Math.Clamp(display.PublishedIndex, 0, Math.Max(0, display.Layouts.Count - 1)));
            var age = (now - display.PublishedAtUtc).TotalSeconds;
            var raster = display.Broadcast?.Raster?.Label;
            rows.Add(new MonitoredSurface("Display", display.Name,
                (layout?.Name ?? "no layout") + (string.IsNullOrWhiteSpace(raster) ? "" : $" · {raster}"),
                "on air", age < 1 ? "just taken" : $"on air {age:0}s"));
        }
        return rows;
    }

    public static string Summary(IReadOnlyList<MonitoredSurface> rows)
    {
        var trouble = rows.Count(row => row.NeedsAttention);
        var nodes = rows.Count(row => row.Kind == "Node");
        return trouble == 0
            ? $"{nodes} node{(nodes == 1 ? "" : "s")} healthy · every display on air"
            : $"{trouble} surface{(trouble == 1 ? "" : "s")} need attention";
    }
}

// ── The operations document ────────────────────────────────────────────────────────────────

/// <summary>
/// Everything Stage 8 adds, in one file: operators, the audit trail, the failover lease, rollouts,
/// rehearsal and where backups live. One document, so a show's operations travel with the venue.
/// </summary>
public sealed class OperationsState
{
    public int Schema { get; set; } = 1;
    public List<OperatorAccount> Operators { get; set; } = [];
    /// <summary>The account signed in when the file was last written; a show restarts signed in.</summary>
    public string SignedInId { get; set; } = "";
    public List<AuditEntry> Audit { get; set; } = [];
    public FailoverSettings Failover { get; set; } = new();
    public FailoverCluster Cluster { get; set; } = new();
    public List<RolloutPlan> Rollouts { get; set; } = [];
    public RehearsalSession Rehearsal { get; set; } = new();
    /// <summary>Empty means the default backups folder beside the show files.</summary>
    public string BackupFolder { get; set; } = "";
    public int BackupRetention { get; set; } = 20;
    public DateTimeOffset? LastBackupAt { get; set; }
    /// <summary>How long a full failover took the last time it was rehearsed, in seconds.</summary>
    public double LastFailoverSeconds { get; set; }

    public void Normalize()
    {
        Schema = Math.Max(1, Schema);
        Operators ??= [];
        Operators = Operators.Where(account => account is not null).Take(32).ToList();
        foreach (var account in Operators) account.Normalize();
        Operators = Operators.GroupBy(account => account.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First()).ToList();
        Audit ??= [];
        var trail = new AuditTrail(Audit);
        trail.Normalize();
        Audit = trail.Entries.ToList();
        Failover ??= new FailoverSettings();
        Failover.Normalize();
        Cluster ??= new FailoverCluster();
        Cluster.Normalize();
        Rollouts ??= [];
        Rollouts = Rollouts.Where(plan => plan is not null).Take(64).ToList();
        foreach (var plan in Rollouts) plan.Normalize();
        Rehearsal ??= new RehearsalSession();
        Rehearsal.Normalize();
        BackupFolder = (BackupFolder ?? "").Trim();
        BackupRetention = Math.Clamp(BackupRetention, 1, 200);
        if (!double.IsFinite(LastFailoverSeconds) || LastFailoverSeconds < 0) LastFailoverSeconds = 0;
        SignedInId = (SignedInId ?? "").Trim();
        if (Operators.All(account => !string.Equals(account.Id, SignedInId, StringComparison.OrdinalIgnoreCase)))
            SignedInId = "";
    }
}

/// <summary>
/// Persistence for the operations document. The audit trail and the signed-in operator are written
/// with it, so a restart keeps both the who and the what.
/// </summary>
public sealed class OperationsStore
{
    public string FilePath { get; }
    public OperationsState State { get; private set; } = new();
    public AuditTrail Audit { get; private set; }
    public OperatorSession Session { get; } = new();

    public OperationsStore(string? filePath = null)
    {
        FilePath = filePath ?? AppPaths.Combine("operations.json");
        Audit = new AuditTrail();
        Reload();
    }

    public static OperationsStore Load(string? filePath = null) => new(filePath);

    void Reload()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var loaded = JsonSerializer.Deserialize<OperationsState>(File.ReadAllText(FilePath));
                if (loaded is not null) State = loaded;
            }
        }
        catch { State = new OperationsState(); }
        State.Normalize();
        Audit = new AuditTrail(State.Audit);
        var account = State.Operators.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, State.SignedInId, StringComparison.OrdinalIgnoreCase));
        Session.SignIn(account);
        SyncActor();
    }

    /// <summary>Makes the audit trail name the signed-in operator on every later entry.</summary>
    public void SyncActor()
    {
        Audit.Actor = Session.Name;
        Audit.Role = Session.Role;
    }

    public bool SignIn(string? accountId, string? pin, out string message)
    {
        message = "";
        var account = State.Operators.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, accountId, StringComparison.OrdinalIgnoreCase));
        if (account is null) { message = "That operator no longer exists."; return false; }
        if (!account.Enabled) { message = $"{account.Name} is switched off."; return false; }
        if (!account.CheckPin(pin)) { message = "That PIN is not right."; return false; }
        Session.SignIn(account);
        State.SignedInId = account.Id;
        SyncActor();
        Audit.Record("Sign in", account.Role.ToString(), "operator");
        Save();
        message = $"{account.Name} signed in · {OperatorPermissions.ShortLabel(account.Role)}";
        return true;
    }

    public void SignOut()
    {
        var name = Session.Name;
        Session.SignOut();
        State.SignedInId = "";
        SyncActor();
        if (name.Length > 0) Audit.Record("Sign out", name, "operator");
        Save();
    }

    public OperatorAccount AddOperator(string name, OperatorRole role, string? pin = null)
    {
        var account = new OperatorAccount { Name = name, Role = role };
        account.SetPin(pin);
        account.Normalize();
        State.Operators.Add(account);
        Audit.Record("Operator added", $"{account.Name} · {account.Role}", "operator");
        Save();
        return account;
    }

    public bool RemoveOperator(string? id)
    {
        var account = State.Operators.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, id, StringComparison.OrdinalIgnoreCase));
        if (account is null) return false;
        State.Operators.Remove(account);
        if (string.Equals(State.SignedInId, account.Id, StringComparison.OrdinalIgnoreCase))
        {
            State.SignedInId = "";
            Session.SignOut();
            SyncActor();
        }
        Audit.Record("Operator removed", account.Name, "operator");
        Save();
        return true;
    }

    /// <summary>The files a show cannot be rebuilt without: the game, the displays, the venue and
    /// these operations settings. A node package is content, not the show.</summary>
    public List<string> ShowFiles(string? gamePath = null, string? catalogPath = null, string? venuePath = null) =>
        new[] { gamePath, catalogPath, venuePath, FilePath }
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path!)
            .ToList();

    public BackupStore BackupStore() => new(string.IsNullOrWhiteSpace(State.BackupFolder) ? null : State.BackupFolder);

    public BackupPoint? BackUp(string label, IEnumerable<string>? paths)
    {
        var store = BackupStore();
        var point = store.Create(label, paths);
        if (point is not null)
        {
            State.LastBackupAt = point.CreatedAt;
            Audit.Record("Backup", point.Summary, "backup");
            Save();
        }
        return point;
    }

    public RolloutPlan CreateRollout(string name, string packageVersion, string packageHash, string token,
        IEnumerable<DisplayNode>? nodes)
    {
        var plan = new RolloutPlan
        {
            Name = name,
            PackageVersion = packageVersion,
            PackageHash = packageHash,
            Signature = RolloutSignature.Sign(packageHash, token)
        };
        foreach (var node in nodes ?? [])
        {
            if (node is null || !node.Enabled) continue;
            plan.Targets.Add(new RolloutTarget { NodeId = node.Id, NodeName = node.Name });
        }
        plan.Normalize();
        State.Rollouts.Insert(0, plan);
        if (State.Rollouts.Count > 32) State.Rollouts = State.Rollouts.Take(32).ToList();
        Audit.Record("Rollout created", $"{name} · {packageVersion} · {plan.Targets.Count} node{(plan.Targets.Count == 1 ? "" : "s")}", "rollout");
        Save();
        return plan;
    }

    public void Save()
    {
        try
        {
            State.Audit = Audit.Entries.ToList();
            State.Normalize();
            var json = JsonSerializer.Serialize(State, new JsonSerializerOptions { WriteIndented = true });
            var folder = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, FilePath, true);
        }
        catch { }
    }
}
