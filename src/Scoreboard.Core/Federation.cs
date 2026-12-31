using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scoreboard.Core;

/// <summary>One file in a shared show package: its path relative to the package folder, its
/// SHA-256 digest and its size, so another venue can verify it before opening the show.</summary>
public sealed class SharedPackageFile
{
    public string RelativePath { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Bytes { get; set; }

    public void Normalize()
    {
        RelativePath = NormalizeRelative(RelativePath);
        Sha256 = (Sha256 ?? "").Trim().ToLowerInvariant();
        if (Sha256.Length > 128) Sha256 = Sha256[..128];
        if (Bytes < 0) Bytes = 0;
    }

    internal static string NormalizeRelative(string? path)
    {
        var clean = (path ?? "").Trim().Replace('\\', '/');
        while (clean.StartsWith("./", StringComparison.Ordinal)) clean = clean[2..];
        clean = clean.TrimStart('/');
        if (clean.Length == 0) return "";
        if (clean.Length > 512) clean = clean[..512];
        if (clean.Split('/').Any(part => part is ".." or ".")) return "";
        if (clean.Any(char.IsControl)) return "";
        return clean;
    }

    public override string ToString() => $"{RelativePath} · {Bytes} byte{(Bytes == 1 ? "" : "s")}";
}

/// <summary>A show package shared between venues: the show files, their digests and the venue
/// that published it. The files stay in the package folder; the manifest carries the proof.</summary>
public sealed class SharedShowPackage
{
    public int Schema { get; set; } = 1;
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string VenueId { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public List<SharedPackageFile> Files { get; set; } = [];
    public List<string> MissingFiles { get; set; } = [];
    public string Digest { get; set; } = "";

    public void Normalize()
    {
        Schema = Math.Max(1, Schema);
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Id = Id.Trim();
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = "Show package";
        if (Name.Length > 160) Name = Name[..160];
        VenueId = (VenueId ?? "").Trim();
        CreatedBy = (CreatedBy ?? "").Trim();
        if (CreatedAt == default) CreatedAt = DateTimeOffset.Now;
        Files ??= [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<SharedPackageFile>();
        foreach (var file in Files.Where(file => file is not null))
        {
            file.Normalize();
            if (file.RelativePath.Length == 0 || !seen.Add(file.RelativePath)) continue;
            files.Add(file);
        }
        Files = files.OrderBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase).Take(512).ToList();
        MissingFiles = (MissingFiles ?? []).Select(SharedPackageFile.NormalizeRelative)
            .Where(path => path.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(512).ToList();
        Digest = (Digest ?? "").Trim().ToLowerInvariant();
        if (Digest.Length > 128) Digest = Digest[..128];
    }

    public SharedShowPackage Copy()
    {
        var copy = new SharedShowPackage
        {
            Schema = Schema, Id = Id, Name = Name, VenueId = VenueId, CreatedBy = CreatedBy,
            CreatedAt = CreatedAt, Digest = Digest,
            Files = Files.Select(file => new SharedPackageFile
            {
                RelativePath = file.RelativePath, Sha256 = file.Sha256, Bytes = file.Bytes
            }).ToList(),
            MissingFiles = MissingFiles.ToList()
        };
        copy.Normalize();
        return copy;
    }

    public override string ToString() => $"{Name} · {Files.Count} file{(Files.Count == 1 ? "" : "s")}";
}

/// <summary>Builds, verifies and writes shared show package manifests.</summary>
public static class SharedShowPackageBuilder
{
    static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public const string ManifestName = "show-package.json";

    public static SharedShowPackage Build(string packageName, string venueId, string createdBy,
        string rootFolder, IEnumerable<string> relativePaths, DateTimeOffset now)
    {
        var root = (rootFolder ?? "").Trim();
        if (root.Length == 0) throw new InvalidOperationException("Choose the show package folder.");
        if (!Directory.Exists(root)) throw new InvalidOperationException($"The show package folder is not there: {root}");
        var package = new SharedShowPackage
        {
            Name = packageName ?? "",
            VenueId = venueId ?? "",
            CreatedBy = createdBy ?? "",
            CreatedAt = now == default ? DateTimeOffset.Now : now
        };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in (relativePaths ?? []).Where(path => !string.IsNullOrWhiteSpace(path)))
        {
            var relative = SharedPackageFile.NormalizeRelative(raw);
            if (relative.Length == 0)
                throw new InvalidOperationException($"A package path must stay inside the package folder: {raw}");
            if (!seen.Add(relative)) continue;
            var full = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(full))
            {
                package.MissingFiles.Add(relative);
                continue;
            }
            var info = new FileInfo(full);
            var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(full))).ToLowerInvariant();
            package.Files.Add(new SharedPackageFile { RelativePath = relative, Sha256 = hash, Bytes = info.Length });
        }
        package.Normalize();
        package.Digest = ComputeDigest(package.Files);
        return package;
    }

    public static string ComputeDigest(IEnumerable<SharedPackageFile>? files)
    {
        var lines = (files ?? []).Where(file => file is not null)
            .OrderBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase)
            .Select(file => $"{file.RelativePath}:{file.Sha256}");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", lines)))).ToLowerInvariant();
    }

    public static bool Verify(SharedShowPackage package, string rootFolder, out string message)
    {
        message = "";
        if (package is null) { message = "No package to verify."; return false; }
        package.Normalize();
        var root = (rootFolder ?? "").Trim();
        if (root.Length == 0) { message = "Choose the package folder."; return false; }
        if (package.Files.Count == 0) { message = "The package has no files."; return false; }
        if (!Directory.Exists(root)) { message = $"The package folder is not there: {root}"; return false; }
        foreach (var file in package.Files)
        {
            var full = Path.Combine(root, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(full))
            {
                message = $"Missing file: {file.RelativePath}";
                return false;
            }
            var info = new FileInfo(full);
            if (file.Bytes > 0 && info.Length != file.Bytes)
            {
                message = $"Changed size: {file.RelativePath}";
                return false;
            }
            var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(full))).ToLowerInvariant();
            if (!string.Equals(hash, file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                message = $"Tampered file: {file.RelativePath}";
                return false;
            }
        }
        var expected = package.Digest.Length > 0 ? package.Digest : ComputeDigest(package.Files);
        if (!string.Equals(expected, ComputeDigest(package.Files), StringComparison.OrdinalIgnoreCase))
        {
            message = "The package digest does not match its file list.";
            return false;
        }
        message = $"Verified · {package.Files.Count} file{(package.Files.Count == 1 ? "" : "s")}"
            + (package.MissingFiles.Count > 0 ? $" · {package.MissingFiles.Count} missing at build" : "");
        return true;
    }

    public static string WriteManifest(string folder, SharedShowPackage package)
    {
        var root = (folder ?? "").Trim();
        if (root.Length == 0) throw new InvalidOperationException("Choose the package folder.");
        Directory.CreateDirectory(root);
        if (package is null) throw new InvalidOperationException("No package to write.");
        package.Normalize();
        if (package.Digest.Length == 0) package.Digest = ComputeDigest(package.Files);
        var path = Path.Combine(root, ManifestName);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(package, JsonOptions));
        File.Move(temp, path, true);
        return path;
    }

    public static SharedShowPackage? ReadManifest(string folder)
    {
        try
        {
            var path = Path.Combine((folder ?? "").Trim(), ManifestName);
            if (!File.Exists(path)) return null;
            var package = JsonSerializer.Deserialize<SharedShowPackage>(File.ReadAllText(path), JsonOptions);
            if (package is null) return null;
            package.Normalize();
            if (package.Digest.Length == 0) package.Digest = ComputeDigest(package.Files);
            return package;
        }
        catch { return null; }
    }
}

/// <summary>Strong authentication for federation requests: per-venue derived tokens, HMAC-SHA256
/// signed requests with a timestamp and a nonce the receiver may remember to stop replays.</summary>
public static class FederationAuth
{
    public static string DeriveVenueToken(string masterSecret, string venueId)
    {
        var key = Encoding.UTF8.GetBytes(masterSecret ?? "");
        var data = Encoding.UTF8.GetBytes((venueId ?? "").Trim());
        return Convert.ToHexString(HMACSHA256.HashData(key, data)).ToLowerInvariant();
    }

    public static string Sign(string method, string path, string body, string timestamp, string nonce, string secret)
    {
        var payload = Canonical(method, path, body, timestamp, nonce);
        return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret ?? ""), Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    }

    public static bool Verify(string method, string path, string body, string timestamp, string nonce, string secret,
        string signature, DateTimeOffset now, out string reason, ISet<string>? seenNonces = null, int maxSkewSeconds = 300)
    {
        reason = "";
        if (string.IsNullOrWhiteSpace(signature)) { reason = "No signature."; return false; }
        if (string.IsNullOrWhiteSpace(secret)) { reason = "No shared secret."; return false; }
        if (string.IsNullOrWhiteSpace(timestamp) || !long.TryParse(timestamp.Trim(), out var unix)) { reason = "Missing or invalid timestamp."; return false; }
        if (string.IsNullOrWhiteSpace(nonce)) { reason = "Missing nonce."; return false; }
        var at = DateTimeOffset.FromUnixTimeSeconds(unix);
        var skew = Math.Abs((now - at).TotalSeconds);
        if (skew > Math.Max(1, maxSkewSeconds))
        {
            reason = $"Request timestamp is {skew:0}s away from now; limit {maxSkewSeconds}s.";
            return false;
        }
        var expected = Sign(method, path, body, timestamp.Trim(), nonce.Trim(), secret);
        var given = signature.Trim().Trim('=');
        var left = Encoding.UTF8.GetBytes(expected);
        var right = Encoding.UTF8.GetBytes(given);
        if (left.Length != right.Length || !CryptographicOperations.FixedTimeEquals(left, right))
        {
            reason = "Signature does not match.";
            return false;
        }
        if (seenNonces is not null && !seenNonces.Add(nonce.Trim()))
        {
            reason = "Nonce was already used.";
            return false;
        }
        return true;
    }

    static string Canonical(string method, string path, string body, string timestamp, string nonce) =>
        $"{(method ?? "").Trim().ToUpperInvariant()}\n{(path ?? "").Trim()}\n{body ?? ""}\n{(timestamp ?? "").Trim()}\n{(nonce ?? "").Trim()}";
}

/// <summary>One entry in the federation failover journal: who did what, when and on which
/// machine, numbered so two venues can merge their journals without losing an entry.</summary>
public sealed class FailoverJournalEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string VenueId { get; set; } = "";
    public long Sequence { get; set; }
    public DateTimeOffset At { get; set; } = DateTimeOffset.Now;
    public string Kind { get; set; } = "";
    public string Detail { get; set; } = "";
    public string Machine { get; set; } = "";

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Id = Id.Trim();
        VenueId = (VenueId ?? "").Trim();
        if (At == default) At = DateTimeOffset.Now;
        Kind = (Kind ?? "").Trim();
        if (Kind.Length > 80) Kind = Kind[..80];
        Detail = (Detail ?? "").Trim();
        if (Detail.Length > 500) Detail = Detail[..500];
        Machine = (Machine ?? "").Trim();
    }

    public FailoverJournalEntry Copy()
    {
        var copy = new FailoverJournalEntry
        {
            Id = Id, VenueId = VenueId, Sequence = Sequence, At = At, Kind = Kind, Detail = Detail, Machine = Machine
        };
        copy.Normalize();
        return copy;
    }

    public override string ToString() => $"#{Sequence} {At:HH:mm:ss} · {Kind} · {Detail}";
}

/// <summary>An append-only journal of venue failovers and shared handling. It is written offline
/// and merged by id, so a venue that was disconnected can rejoin without duplicating entries.</summary>
public sealed class FailoverJournal
{
    static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    public string VenueId { get; set; } = "";
    public string LocalMachine { get; set; } = "";
    public long NextSequence { get; set; } = 1;
    public List<FailoverJournalEntry> Entries { get; set; } = [];

    public void Normalize()
    {
        VenueId = (VenueId ?? "").Trim();
        LocalMachine = (LocalMachine ?? "").Trim();
        Entries ??= [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<FailoverJournalEntry>();
        foreach (var entry in Entries.Where(entry => entry is not null))
        {
            entry.Normalize();
            if (!seen.Add(entry.Id)) continue;
            entries.Add(entry);
        }
        Entries = entries.OrderBy(entry => entry.Sequence).ThenBy(entry => entry.At).Take(5000).ToList();
        var max = Entries.Count == 0 ? 0 : Entries.Max(entry => entry.Sequence);
        if (NextSequence <= max) NextSequence = max + 1;
        if (NextSequence < 1) NextSequence = 1;
    }

    public FailoverJournalEntry Append(string kind, string detail, string machine, DateTimeOffset now)
    {
        if (Entries is null) Entries = [];
        if (NextSequence < 1) NextSequence = 1;
        var entry = new FailoverJournalEntry
        {
            VenueId = VenueId,
            Sequence = NextSequence++,
            At = now == default ? DateTimeOffset.Now : now,
            Kind = kind ?? "",
            Detail = detail ?? "",
            Machine = machine ?? ""
        };
        entry.Normalize();
        Entries.Add(entry);
        if (Entries.Count > 5000) Entries.RemoveRange(0, Entries.Count - 5000);
        return entry;
    }

    public List<FailoverJournalEntry> Merge(FailoverJournal incoming)
    {
        var added = new List<FailoverJournalEntry>();
        if (incoming is null) return added;
        incoming.Normalize();
        Entries ??= [];
        var seen = new HashSet<string>(Entries.Where(entry => entry is not null).Select(entry => entry.Id),
            StringComparer.OrdinalIgnoreCase);
        foreach (var entry in incoming.Entries)
        {
            if (entry is null || !seen.Add(entry.Id)) continue;
            var copy = entry.Copy();
            if (copy.VenueId.Length == 0) copy.VenueId = incoming.VenueId;
            Entries.Add(copy);
            added.Add(copy);
        }
        Normalize();
        return added;
    }

    public string SnapshotJson()
    {
        Normalize();
        return JsonSerializer.Serialize(this, JsonOptions);
    }

    public static FailoverJournal? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var journal = JsonSerializer.Deserialize<FailoverJournal>(json, JsonOptions);
            if (journal is null) return null;
            journal.Normalize();
            return journal;
        }
        catch { return null; }
    }
}

/// <summary>Everything a venue needs to rebuild its shared state after a network or cloud loss:
/// the venue registry, shared package list and failover journal in one file.</summary>
public sealed class FederationRecoverySnapshot
{
    public string VenueId { get; set; } = "";
    public DateTimeOffset WrittenAt { get; set; } = DateTimeOffset.Now;
    public MultiVenueRegistry Registry { get; set; } = new();
    public List<SharedShowPackage> Packages { get; set; } = [];
    public FailoverJournal Journal { get; set; } = new();

    public void Normalize()
    {
        VenueId = (VenueId ?? "").Trim();
        if (WrittenAt == default) WrittenAt = DateTimeOffset.Now;
        Registry ??= new MultiVenueRegistry();
        Registry.Normalize();
        Packages ??= [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Packages = Packages.Where(package => package is not null).Select(package =>
        {
            package.Normalize();
            return package;
        }).Where(package => seen.Add(package.Id)).Take(128).ToList();
        Journal ??= new FailoverJournal();
        Journal.Normalize();
    }
}

/// <summary>Stage 3 multi-venue cloud operations: shared show packages, a signed venue registry
/// and failover journals that survive offline, with an offline recovery file per venue.</summary>
public sealed class MultiVenueCloudOps
{
    static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public MultiVenueRegistry Registry { get; set; } = new();
    public List<SharedShowPackage> Packages { get; set; } = [];
    public FailoverJournal Journal { get; set; } = new();
    public string RecoveryFolder { get; set; } = "";
    public DateTimeOffset? LastRecoveryAt { get; set; }

    [JsonIgnore] public string LastError { get; set; } = "";

    public void Normalize()
    {
        Registry ??= new MultiVenueRegistry();
        Registry.Normalize();
        Packages ??= [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Packages = Packages.Where(package => package is not null).Select(package =>
        {
            package.Normalize();
            return package;
        }).Where(package => seen.Add(package.Id)).Take(128).ToList();
        Journal ??= new FailoverJournal();
        Journal.Normalize();
        if (Journal.VenueId.Length == 0) Journal.VenueId = Registry.LocalVenueId;
        RecoveryFolder = (RecoveryFolder ?? "").Trim();
        LastError = "";
    }

    public SharedShowPackage? PublishPackage(string name, string rootFolder, IEnumerable<string> relativePaths,
        string by, string venueId, DateTimeOffset now)
    {
        LastError = "";
        try
        {
            var cleanName = (name ?? "").Trim();
            if (cleanName.Length == 0) throw new InvalidOperationException("Give the show package a name.");
            var files = (relativePaths ?? []).Where(path => !string.IsNullOrWhiteSpace(path)).ToList();
            if (files.Count == 0) throw new InvalidOperationException("Add at least one show file to the package.");
            var venue = (venueId ?? "").Trim();
            if (venue.Length == 0) venue = Registry.LocalVenueId;
            var package = SharedShowPackageBuilder.Build(cleanName, venue, by, rootFolder, files, now);
            if (package.Files.Count == 0)
                throw new InvalidOperationException("None of the chosen show files were found in that folder.");
            SharedShowPackageBuilder.WriteManifest((rootFolder ?? "").Trim(), package);
            Packages ??= [];
            var existing = Packages.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, package.Id, StringComparison.OrdinalIgnoreCase)
                || (string.Equals(candidate.Name, package.Name, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(candidate.VenueId, package.VenueId, StringComparison.OrdinalIgnoreCase)));
            if (existing is not null) Packages.Remove(existing);
            Packages.Add(package);
            if (Packages.Count > 128) Packages.RemoveRange(0, Packages.Count - 128);
            return package;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return null;
        }
    }

    public string? WriteOfflineRecovery(string folder, DateTimeOffset now)
    {
        LastError = "";
        try
        {
            var root = (folder ?? "").Trim();
            if (root.Length == 0) root = RecoveryFolder;
            if (root.Length == 0) throw new InvalidOperationException("Choose the offline recovery folder.");
            Directory.CreateDirectory(root);
            Normalize();
            var snapshot = new FederationRecoverySnapshot
            {
                VenueId = Registry.LocalVenueId.Length > 0 ? Registry.LocalVenueId : "local",
                WrittenAt = now == default ? DateTimeOffset.Now : now,
                Registry = Registry,
                Packages = Packages.Select(package => package.Copy()).ToList(),
                Journal = Journal
            };
            snapshot.Normalize();
            var safe = new string(snapshot.VenueId.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) || char.IsWhiteSpace(ch) ? '-' : ch).ToArray());
            if (safe.Length == 0) safe = "local";
            var path = Path.Combine(root, $"recovery-{safe}.json");
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(snapshot, JsonOptions));
            File.Move(temp, path, true);
            RecoveryFolder = root;
            LastRecoveryAt = snapshot.WrittenAt;
            return path;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return null;
        }
    }

    public bool RecoverFromOffline(string file, DateTimeOffset now)
    {
        LastError = "";
        try
        {
            if (!File.Exists(file)) throw new InvalidOperationException("That recovery file is not there.");
            var snapshot = JsonSerializer.Deserialize<FederationRecoverySnapshot>(File.ReadAllText(file), JsonOptions);
            if (snapshot is null) throw new InvalidOperationException("That file is not a recovery snapshot.");
            snapshot.Normalize();
            Registry ??= new MultiVenueRegistry();
            Registry.Normalize();
            if (Registry.LocalVenueId.Length == 0) Registry.LocalVenueId = snapshot.Registry.LocalVenueId;
            if (Registry.LocalVenueName.Length == 0) Registry.LocalVenueName = snapshot.Registry.LocalVenueName;
            foreach (var venue in snapshot.Registry.Venues)
            {
                if (venue is null) continue;
                if (Registry.Find(venue.Id) is null && Registry.Find(venue.Name) is null)
                    Registry.Register(venue);
            }
            Packages ??= [];
            foreach (var package in snapshot.Packages)
            {
                if (package is null) continue;
                var exists = Packages.Any(candidate =>
                    string.Equals(candidate.Id, package.Id, StringComparison.OrdinalIgnoreCase)
                    || (package.Digest.Length > 0 && string.Equals(candidate.Digest, package.Digest, StringComparison.OrdinalIgnoreCase)));
                if (!exists) Packages.Add(package);
            }
            if (Packages.Count > 128) Packages.RemoveRange(0, Packages.Count - 128);
            Journal ??= new FailoverJournal();
            if (Journal.VenueId.Length == 0) Journal.VenueId = Registry.LocalVenueId;
            Journal.Merge(snapshot.Journal);
            LastRecoveryAt = now == default ? DateTimeOffset.Now : now;
            Normalize();
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }

    [JsonIgnore]
    public string Summary
    {
        get
        {
            var enabled = Registry?.EnabledVenues().Count ?? 0;
            var venues = Registry?.Venues.Count ?? 0;
            var pending = Journal?.Entries.Count ?? 0;
            return $"{venues} venue{(venues == 1 ? "" : "s")} · {enabled} enabled · {Packages?.Count ?? 0} package{((Packages?.Count ?? 0) == 1 ? "" : "s")} · {pending} journal entr{(pending == 1 ? "y" : "ies")}";
        }
    }
}
