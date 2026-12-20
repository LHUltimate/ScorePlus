using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>One file a machine offers to its Work Together peers.</summary>
public sealed class CollabFileEntry
{
    public string Key { get; set; } = "";
    public string Path { get; set; } = "";
    public string Kind { get; set; } = "asset";
    public string ClipPath { get; set; } = "";
    public long Length { get; set; }
    public string Sha256 { get; set; } = "";
}

/// <summary>The file manifest carried in the shared "files" section.</summary>
public sealed class CollabFileManifest
{
    public string MachineId { get; set; } = "";
    public string MachineName { get; set; } = "";
    public List<CollabFileEntry> Files { get; set; } = [];
}

/// <summary>A local file the main window wants every peer to receive.</summary>
public sealed class CollabLocalFile
{
    /// <summary>The machine-independent path used in the manifest (may be a peer's original path).</summary>
    public string Path { get; set; } = "";
    /// <summary>The real local file this machine serves for the entry; empty uses Path.</summary>
    public string SourcePath { get; set; } = "";
    public string Kind { get; set; } = "asset";
    public string ClipPath { get; set; } = "";
}

/// <summary>
/// The Work Together file layer. Media, replay clips, drawings and show assets travel as a small
/// manifest in the sealed exchange, and the bytes move over an authenticated HTTP stream when a
/// peer is missing a file. Paths are never accepted from the wire for serving: a peer can only
/// fetch a key that is currently in this machine's manifest.
/// </summary>
public static class CollabFiles
{
    static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    static readonly HttpClient DownloadClient = new() { Timeout = Timeout.InfiniteTimeSpan };
    static readonly ConcurrentDictionary<string, HashCache> Hashes = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, byte> Hashing = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, string> ManifestPaths = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, byte> ActiveDownloads = new(StringComparer.OrdinalIgnoreCase);

    sealed class HashCache
    {
        public long Length { get; set; }
        public long LastWriteTicks { get; set; }
        public string Sha256 { get; set; } = "";
    }

    /// <summary>Builds the manifest and remembers which local path each key names for serving.</summary>
    public static string BuildManifestJson(IEnumerable<CollabLocalFile> files, string machineId = "", string machineName = "")
    {
        var manifest = new CollabFileManifest { MachineId = machineId ?? "", MachineName = machineName ?? "" };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var liveKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var offered in files ?? [])
        {
            if (offered is null || string.IsNullOrWhiteSpace(offered.Path)) continue;
            string canonical;
            string source;
            try
            {
                if (!System.IO.Path.IsPathRooted(offered.Path)) continue;
                canonical = System.IO.Path.GetFullPath(offered.Path.Trim());
                var actual = string.IsNullOrWhiteSpace(offered.SourcePath) ? offered.Path : offered.SourcePath;
                if (!System.IO.Path.IsPathRooted(actual)) continue;
                source = System.IO.Path.GetFullPath(actual.Trim());
            }
            catch { continue; }
            if (!IsTransferable(source) || !File.Exists(source)) continue;
            var kind = string.IsNullOrWhiteSpace(offered.Kind) ? "asset" : offered.Kind.Trim().ToLowerInvariant();
            var clip = string.IsNullOrWhiteSpace(offered.ClipPath) ? "" : SafeFullPath(offered.ClipPath);
            var key = KeyFor(canonical, kind, clip);
            if (!seen.Add(key)) continue;
            FileInfo info;
            try
            {
                info = new FileInfo(source);
                info.Refresh();
                if (!info.Exists) continue;
            }
            catch { continue; }
            var hash = CachedHash(source, info);
            if (hash.Length == 0) continue;
            liveKeys.Add(key);
            ManifestPaths[key] = source;
            manifest.Files.Add(new CollabFileEntry
            {
                Key = key, Path = canonical, Kind = kind, ClipPath = clip,
                Length = info.Length, Sha256 = hash
            });
            if (manifest.Files.Count >= 12000) break;
        }
        // A removed library entry stops being offered at once. Keys still hashing are kept so a
        // request that arrived during the build does not fail while the hash finishes.
        foreach (var key in ManifestPaths.Keys)
            if (!liveKeys.Contains(key) && !Hashing.ContainsKey(ManifestPaths[key]))
                ManifestPaths.TryRemove(key, out _);
        manifest.Files.Sort((left, right) => string.CompareOrdinal(left.Key, right.Key));
        return JsonSerializer.Serialize(manifest);
    }

    public static bool TryResolveKey(string? key, out string path)
    {
        path = "";
        if (string.IsNullOrWhiteSpace(key)) return false;
        if (!ManifestPaths.TryGetValue(key.Trim(), out var found)) return false;
        if (!IsTransferable(found) || !File.Exists(found)) return false;
        path = found;
        return true;
    }

    static bool IsTransferable(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        // Virtual media entries are device sources, never files on disk.
        if (path.StartsWith(MediaLibrary.CameraPrefix, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(MediaLibrary.MicrophonePrefix, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(MediaLibrary.SpeakerPrefix, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(MediaLibrary.ScreenPrefix, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    static string SafeFullPath(string path)
    {
        try { return System.IO.Path.GetFullPath(path.Trim()); }
        catch { return path.Trim(); }
    }

    static string KeyFor(string path, string kind, string clipPath)
    {
        var normalized = (path ?? "").Trim().ToLowerInvariant();
        var clip = (clipPath ?? "").Trim().ToLowerInvariant();
        var bytes = Encoding.UTF8.GetBytes($"{kind}|{normalized}|{clip}");
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    static string CachedHash(string path, FileInfo info)
    {
        var ticks = info.LastWriteTimeUtc.Ticks;
        if (Hashes.TryGetValue(path, out var cached)
            && cached.Length == info.Length && cached.LastWriteTicks == ticks
            && cached.Sha256.Length > 0)
            return cached.Sha256;
        if (!Hashing.TryAdd(path, 0)) return "";
        var length = info.Length;
        _ = Task.Run(() =>
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.SequentialScan);
                var hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
                Hashes[path] = new HashCache { Length = length, LastWriteTicks = ticks, Sha256 = hash };
            }
            catch
            {
                // A file that cannot be read is simply not offered; the next scan tries again.
            }
            finally { Hashing.TryRemove(path, out _); }
        });
        return "";
    }

    static string QuickHash(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.SequentialScan);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }
        catch { return ""; }
    }

    /// <summary>
    /// The local place for a media path that came from another machine. A path that points into
    /// this machine's own folders stays as it is; a path whose folder does not exist here lands in
    /// this machine's media folder under the same file name.
    /// </summary>
    public static string LocalMediaPath(string? remotePath)
    {
        var clean = (remotePath ?? "").Trim();
        if (clean.Length == 0 || !IsTransferable(clean)) return clean;
        if (!System.IO.Path.IsPathRooted(clean)) return clean;
        try
        {
            var full = System.IO.Path.GetFullPath(clean);
            var folder = System.IO.Path.GetDirectoryName(full) ?? "";
            if (File.Exists(full) || (folder.Length > 0 && Directory.Exists(folder))) return full;
            var name = System.IO.Path.GetFileName(full);
            if (name.Length == 0) return full;
            return AppPaths.Combine("media", name);
        }
        catch { return clean; }
    }

    static string LocalTargetPath(CollabFileEntry entry)
    {
        if (string.Equals(entry.Kind, "annotation", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(entry.ClipPath))
                return LocalMediaPath(entry.ClipPath) + AnnotationStore.Extension;
            var name = "";
            try { name = System.IO.Path.GetFileName(entry.Path); } catch { }
            if (name.Length == 0) return "";
            return AppPaths.Combine("annotations", name);
        }
        return LocalMediaPath(entry.Path);
    }

    /// <summary>
    /// Downloads every file this peer offers that is missing locally, verifies its size and
    /// SHA-256, then moves it into place atomically. Returns the local paths that arrived.
    /// </summary>
    public static IReadOnlyList<string> PullMissing(string peerUrl, string manifestJson, string token)
    {
        var changed = new List<string>();
        CollabFileManifest? manifest;
        try { manifest = JsonSerializer.Deserialize<CollabFileManifest>(manifestJson ?? "", JsonOptions); }
        catch { return changed; }
        if (manifest?.Files is not { Count: > 0 } || string.IsNullOrWhiteSpace(peerUrl)) return changed;
        var baseUrl = peerUrl.TrimEnd('/');
        foreach (var entry in manifest.Files)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Key) || string.IsNullOrWhiteSpace(entry.Path)) continue;
            if (entry.Sha256.Length == 0 || entry.Length < 0) continue;
            var target = LocalTargetPath(entry);
            if (target.Length == 0) continue;
            if (File.Exists(target))
            {
                try
                {
                    var info = new FileInfo(target);
                    if (info.Length == entry.Length
                        && string.Equals(QuickHash(target), entry.Sha256, StringComparison.OrdinalIgnoreCase))
                        continue;
                }
                catch { }
                // Never overwrite a different local file that sits outside ScorePlus's own folders.
                var root = AppPaths.Root.TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            }
            if (!ActiveDownloads.TryAdd(target, 0)) continue;
            var temp = target + ".collabpart";
            try
            {
                var folder = System.IO.Path.GetDirectoryName(target);
                if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
                using var request = new HttpRequestMessage(HttpMethod.Get,
                    $"{baseUrl}/collab/file?key={Uri.EscapeDataString(entry.Key)}");
                request.Headers.TryAddWithoutValidation("X-ScorePlus-Token", token ?? "");
                request.Headers.TryAddWithoutValidation("X-ScorePlus-Signature",
                    CollaborationRules.FileSignature(token, entry.Key));
                using var response = DownloadClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
                if (!response.IsSuccessStatusCode) continue;
                using (var remote = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                using (var local = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
                    remote.CopyToAsync(local).GetAwaiter().GetResult();
                var downloaded = new FileInfo(temp);
                if (downloaded.Length != entry.Length) { TryDelete(temp); continue; }
                if (!string.Equals(QuickHash(temp), entry.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    TryDelete(temp);
                    continue;
                }
                File.Move(temp, target, true);
                Hashes.TryRemove(target, out _);
                changed.Add(target);
            }
            catch
            {
                // One unavailable file must never stop the rest of the pack; the next exchange retries.
                TryDelete(temp);
            }
            finally { ActiveDownloads.TryRemove(target, out _); }
        }
        return changed;
    }

    static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}

/// <summary>The replay-only settings that travel with the replay desk files.</summary>
public sealed class CollabReplayPreferences
{
    public int ReplaySeconds { get; set; } = 120;
    public double ReplaySpeed { get; set; } = 1;
    public string ReplaySwitchVideo { get; set; } = "";
    public double ReplaySwitchVideoCutSeconds { get; set; }
    public string ReplaySwitchTransition { get; set; } = "Camera";
    public double ReplaySwitchTransitionSeconds { get; set; } = 0.45;
    public string ReplayTag { get; set; } = MediaLibrary.ReplayTagName;
    public int ReplayBoothColumns { get; set; }
    public List<string> ReplayBoothOrder { get; set; } = [];
    public List<string> ReplayBoothHidden { get; set; } = [];
    public bool ReplaySwitchAutoUpdate { get; set; }
    public int ReplaySwitchUpdateSeconds { get; set; } = 5;
}

/// <summary>Everything a peer needs to open the same replay desk: booth settings, sequences, pages and switch prefs.</summary>
public sealed class CollabReplayState
{
    public ReplayBoothSettings Booth { get; set; } = new();
    public List<ReplaySequence> Sequences { get; set; } = [];
    public string ReplaySwitchJson { get; set; } = "";
    public CollabReplayPreferences Preferences { get; set; } = new();
}

/// <summary>Reads and applies the shared replay desk files.</summary>
public static class CollabReplay
{
    static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    public static CollabReplayState Capture()
    {
        var deskPath = AppPaths.Combine("replay-switch.json");
        string desk = "";
        try { if (File.Exists(deskPath)) desk = File.ReadAllText(deskPath); } catch { }
        var preferences = PreferencesStore.Load();
        return new CollabReplayState
        {
            Booth = ReplayBoothSettingsStore.Load(),
            Sequences = ReplaySequenceStore.Load(),
            ReplaySwitchJson = desk,
            Preferences = new CollabReplayPreferences
            {
                ReplaySeconds = preferences.ReplaySeconds,
                ReplaySpeed = preferences.ReplaySpeed,
                ReplaySwitchVideo = preferences.ReplaySwitchVideo ?? "",
                ReplaySwitchVideoCutSeconds = preferences.ReplaySwitchVideoCutSeconds,
                ReplaySwitchTransition = preferences.ReplaySwitchTransition ?? "Camera",
                ReplaySwitchTransitionSeconds = preferences.ReplaySwitchTransitionSeconds,
                ReplayTag = preferences.ReplayTag ?? MediaLibrary.ReplayTagName,
                ReplayBoothColumns = preferences.ReplayBoothColumns,
                ReplayBoothOrder = [.. preferences.ReplayBoothOrder ?? []],
                ReplayBoothHidden = [.. preferences.ReplayBoothHidden ?? []],
                ReplaySwitchAutoUpdate = preferences.ReplaySwitchAutoUpdate,
                ReplaySwitchUpdateSeconds = preferences.ReplaySwitchUpdateSeconds
            }
        };
    }

    /// <summary>Writes the peer's replay files and replay preferences without touching other preferences.</summary>
    public static bool Apply(CollabReplayState? state, UserPreferences preferences)
    {
        if (state is null || preferences is null) return false;
        try
        {
            // These writes are the peer's data, not a local edit: keep the file watcher quiet so
            // the desks reload once from the explicit notification below.
            ReplayLiveReload.SuppressLocalWrites(TimeSpan.FromMilliseconds(700));
            WriteAtomic(AppPaths.Combine("replay-booth.json"),
                JsonSerializer.Serialize(state.Booth ?? new ReplayBoothSettings(), WriteOptions));
            WriteAtomic(AppPaths.Combine("replay-sequences.json"),
                JsonSerializer.Serialize(state.Sequences ?? [], WriteOptions));
            if (!string.IsNullOrWhiteSpace(state.ReplaySwitchJson))
            {
                // Only a real JSON desk file replaces the local one.
                using var parsed = JsonDocument.Parse(state.ReplaySwitchJson);
                WriteAtomic(AppPaths.Combine("replay-switch.json"), state.ReplaySwitchJson);
            }
            var incoming = state.Preferences ?? new CollabReplayPreferences();
            preferences.ReplaySeconds = Math.Clamp(incoming.ReplaySeconds, 10, 900);
            preferences.ReplaySpeed = Math.Clamp(double.IsFinite(incoming.ReplaySpeed) ? incoming.ReplaySpeed : 1, 0.1, 2.0);
            preferences.ReplaySwitchVideo = (incoming.ReplaySwitchVideo ?? "").Trim();
            preferences.ReplaySwitchVideoCutSeconds = Math.Clamp(
                double.IsFinite(incoming.ReplaySwitchVideoCutSeconds) ? incoming.ReplaySwitchVideoCutSeconds : 0, 0, 30);
            preferences.ReplaySwitchTransition = (incoming.ReplaySwitchTransition ?? "").Trim().ToLowerInvariant() switch
            {
                "cut" => "Cut", "fade" => "Fade", "slide" => "Slide", "zoom" => "Zoom", _ => "Camera"
            };
            preferences.ReplaySwitchTransitionSeconds = Math.Clamp(
                double.IsFinite(incoming.ReplaySwitchTransitionSeconds) ? incoming.ReplaySwitchTransitionSeconds : 0.45, 0, 5);
            preferences.ReplayTag = string.IsNullOrWhiteSpace(incoming.ReplayTag)
                ? MediaLibrary.ReplayTagName : incoming.ReplayTag.Trim();
            preferences.ReplayBoothColumns = Math.Clamp(incoming.ReplayBoothColumns, 0, 6);
            preferences.ReplayBoothOrder = [.. (incoming.ReplayBoothOrder ?? []).Where(item => !string.IsNullOrWhiteSpace(item))];
            preferences.ReplayBoothHidden = [.. (incoming.ReplayBoothHidden ?? []).Where(item => !string.IsNullOrWhiteSpace(item))];
            preferences.ReplaySwitchAutoUpdate = incoming.ReplaySwitchAutoUpdate;
            preferences.ReplaySwitchUpdateSeconds = Math.Clamp(
                incoming.ReplaySwitchUpdateSeconds <= 0 ? 5 : incoming.ReplaySwitchUpdateSeconds, 1, 60);
            try { PreferencesStore.Save(preferences); } catch { }
            // Open Replay Booth and Replay Switch windows reload their pages, settings, sequences
            // and prefs now, instead of waiting for the operator to close and reopen them.
            CollabReplay.Applied?.Invoke();
            ReplayLiveReload.NotifyPeerUpdate();
            return true;
        }
        catch { return false; }
    }

    /// <summary>Raised after <see cref="Apply"/> writes the peer's replay desk data.</summary>
    public static event Action? Applied;

    static void WriteAtomic(string path, string text)
    {
        var folder = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
        var temp = path + ".collab.tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, true);
    }
}
