using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Windows.Threading;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// The console side of Stage 5. With no nodes configured this service is inert and the existing
/// single-machine output stays authoritative. Adding a node turns the same show into a small
/// distributed system: state is sequence-stamped, packages are versioned, and each node reports
/// its own frame health.
/// </summary>
public sealed class NodeService : IDisposable
{
    public const int DefaultNodePort = 8098;
    public const int DiscoveryPort = 45871;
    const string DiscoveryProbe = "SCOREPLUS_DISCOVER";
    // Assets travel as raw bytes after a small JSON manifest. The limit is a disk/transport guard,
    // not a memory limit; a real show video no longer has to fit in a base64 string.
    const long MaxPackageBytes = 8L * 1024 * 1024 * 1024;

    static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };
    // The catalog and venue stores read their files with the framework defaults, not the transport's
    // string-enum converter. A package must carry the on-disk shape or a node falls back to a
    // default catalog after a perfectly valid transfer.
    static readonly JsonSerializerOptions DocumentJsonOptions = new() { PropertyNameCaseInsensitive = true };

    readonly VenueEngine _venue;
    readonly GameEngine _engine;
    readonly ScorebugCatalog _catalog;
    readonly Dispatcher _dispatcher;
    readonly HttpClient _http = new() { Timeout = TimeSpan.FromMilliseconds(1200) };
    readonly HttpClient _packageHttp = new() { Timeout = TimeSpan.FromMinutes(30) };
    readonly CancellationTokenSource _stop = new();
    readonly object _gate = new();
    readonly string _epoch = Guid.NewGuid().ToString("N");
    // One debounced push for a burst of edits, so dragging a layout does not send a package per
    // keystroke. A second edit while a send is running queues exactly one more send.
    readonly DispatcherTimer _syncTimer = new() { Interval = TimeSpan.FromSeconds(2.5) };
    long _sequence;
    int _packageVersion = 1;
    int _syncInFlight;
    // The content that was last pushed. Selecting a layout is not a content change, so the timer
    // compares this instead of sending a package (and hashing every asset) for a preview click.
    string _lastSyncedContent = "";
    bool _disposed;

    public NodeService(VenueEngine venue, GameEngine engine, ScorebugCatalog catalog, Dispatcher dispatcher)
    {
        _venue = venue;
        _engine = engine;
        _catalog = catalog;
        _dispatcher = dispatcher;
        _syncTimer.Tick += async (_, _) =>
        {
            _syncTimer.Stop();
            var fingerprint = ContentFingerprint();
            if (string.Equals(fingerprint, _lastSyncedContent, StringComparison.Ordinal)) return;
            var result = await SyncContentAsync("auto").ConfigureAwait(true);
            _lastSyncedContent = result.Ok ? fingerprint : "";
        };
        _ = Task.Run(PollLoopAsync);
    }

    public event Action? Changed;

    /// <summary>True keeps every connected node holding this machine's layouts. A console with no
    /// nodes pays nothing: no timer runs and no package is built.</summary>
    public bool AutoSync { get; set; } = true;

    public string LastSyncSummary { get; private set; } = "";

    /// <summary>
    /// A digest of the content a node would receive, without reading any asset bytes. Runtime state
    /// is stripped first: which layout is on air, the proof-of-play log and the device heartbeat
    /// change constantly during a show and must not push a package on every turn.
    /// </summary>
    string ContentFingerprint()
    {
        try
        {
            var document = new ScorebugDocument
            {
                Displays = _catalog.Displays,
                ActiveDisplayIndex = _catalog.ActiveDisplayIndex,
                Transitions = _catalog.Transitions,
                Animations = _catalog.Animations,
                VideoTransitions = _catalog.VideoTransitions,
                VideoAnimations = _catalog.VideoAnimations,
                LayoutTransitions = _catalog.LayoutTransitions,
                Brand = _catalog.Brand,
                Storyboard = _catalog.Storyboard,
                Sponsors = _catalog.Sponsors
            };
            var catalog = JsonNode.Parse(JsonSerializer.Serialize(document, DocumentJsonOptions))!;
            if (catalog["Displays"] is JsonArray displays)
                foreach (var display in displays)
                {
                    if (display is not JsonObject screen) continue;
                    screen.Remove("PublishedIndex");
                    if (screen["Layouts"] is not JsonArray layouts) continue;
                    foreach (var layout in layouts)
                        if (layout is JsonObject artwork)
                        {
                            artwork.Remove("PublishedMotion");
                            artwork.Remove("PublishSerial");
                        }
                }
            var venue = JsonNode.Parse(JsonSerializer.Serialize(_venue.Store.State, DocumentJsonOptions))!;
            if (venue is JsonObject settings)
            {
                settings.Remove("Proof");
                settings.Remove("Priority");
                if (settings["Schedules"] is JsonArray schedules)
                    foreach (var schedule in schedules)
                        if (schedule is JsonObject slot) slot.Remove("LastRunAt");
                if (settings["Devices"] is JsonArray devices)
                    foreach (var device in devices)
                    {
                        if (device is not JsonObject unit) continue;
                        foreach (var key in new[] { "LastMessage", "LastSeenAt", "LastSentAt", "LastError", "Online" })
                            unit.Remove(key);
                    }
                if (settings["Emergency"] is JsonObject emergency) emergency.Remove("LastFiredAt");
                if (settings["Timecode"] is JsonObject timecode)
                {
                    timecode.Remove("LastFrameAt");
                    timecode.Remove("LastSource");
                }
            }
            var text = catalog.ToJsonString() + venue.ToJsonString();
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        }
        catch { return Guid.NewGuid().ToString("N"); }
    }

    /// <summary>Called whenever the show's content changes. Debounced; safe to call per keystroke.</summary>
    public void ContentChanged()
    {
        if (_disposed || !AutoSync) return;
        if (!Nodes.Any(node => node.Enabled)) return;
        _syncTimer.Stop();
        _syncTimer.Start();
    }

    /// <summary>Sends the current content now. One send runs at a time; a request that arrives
    /// while it runs is coalesced into the next one instead of racing it.</summary>
    public async Task<NodeSendResult> SyncContentAsync(string source)
    {
        if (_disposed) return new NodeSendResult { Source = source, Error = "the console is closing" };
        if (Interlocked.Exchange(ref _syncInFlight, 1) == 1)
        {
            ContentChanged();
            return new NodeSendResult { Source = source };
        }
        try
        {
            var result = await SendToAllAsync(source).ConfigureAwait(true);
            LastSyncSummary = result.Message;
            RaiseChanged();
            return result;
        }
        finally { Interlocked.Exchange(ref _syncInFlight, 0); }
    }

    /// <summary>The console's media library. The host wires this after the session exists; a node
    /// package includes every local file the library or the layouts refer to.</summary>
    public Func<IEnumerable<MediaEntry>>? MediaLibrary { get; set; }

    public IReadOnlyList<DisplayNode> Nodes => _venue.State.Nodes;
    public IReadOnlyList<SyncGroup> SyncGroups => _venue.State.SyncGroups;
    public bool IsLocalMode => Nodes.Count == 0;
    public int OnlineCount => Nodes.Count(node => node.Health.Online && !node.Health.Stale);
    public int StaleCount => Nodes.Count(node => node.Health.Stale || (!node.Health.Online && node.Enabled));
    public string Summary => IsLocalMode
        ? "LOCAL MODE · this PC renders every display"
        : $"{Nodes.Count} node{(Nodes.Count == 1 ? "" : "s")} · {OnlineCount} online · {StaleCount} stale";

    public DisplayNode AddNode(string? address = null, string? name = null)
    {
        var node = _venue.Store.AddNode(address, name);
        _venue.Store.Save();
        RaiseChanged();
        // A probe populates health. The first package is still an explicit Send package (or the
        // next saved edit, which the console pushes automatically): installing content while the
        // operator is still typing the address caused its own race with the first manual push.
        _ = RefreshHealthAsync(node);
        return node;
    }

    public void SaveNode(DisplayNode node)
    {
        node.Normalize();
        _venue.Store.Save();
    }

    public void RemoveNode(DisplayNode node)
    {
        _venue.State.Nodes.Remove(node);
        _venue.Store.Save();
        RaiseChanged();
    }

    public SyncGroup AddSyncGroup(string? name = null)
    {
        var group = _venue.Store.AddSyncGroup(name);
        _venue.Store.Save();
        RaiseChanged();
        return group;
    }

    public void SaveSyncGroup(SyncGroup group)
    {
        group.Normalize();
        _venue.Store.Save();
    }

    /// <summary>The current group for a node, or the first available group. Null means immediate
    /// local application, which is exactly the single-machine path.</summary>
    public SyncGroup? GroupFor(DisplayNode node) =>
        SyncGroups.FirstOrDefault(group => string.Equals(group.Id, node.SyncGroupId, StringComparison.OrdinalIgnoreCase))
        ?? SyncGroups.FirstOrDefault();

    /// <summary>Called by Update Output. Every enabled node gets one sequence; a sync group gets a
    /// shared ApplyAt so all of its screens change together. No nodes means no network work.</summary>
    public void Broadcast()
    {
        if (_disposed) return;
        var nodes = Nodes.Where(node => node.Enabled).ToArray();
        if (nodes.Length == 0) return;
        var sequence = Interlocked.Increment(ref _sequence);
        var now = DateTimeOffset.UtcNow;
        // One snapshot for every node in this broadcast: two screens must not disagree about the
        // score because the game changed halfway through the loop.
        var game = _engine.CloneState();
        foreach (var node in nodes)
        {
            var group = GroupFor(node);
            var applyAt = group is { Enabled: true } ? now.AddMilliseconds(group.LeadMilliseconds) : now;
            var message = new NodeStateMessage
            {
                Epoch = _epoch,
                Sequence = sequence,
                SentAt = now,
                ApplyAt = applyAt,
                DisplayId = node.DisplayId,
                SyncGroupId = group?.Id ?? "",
                Game = game,
                Output = node.Output.Copy(),
                Calibration = node.Calibration.Copy(),
                TestPattern = node.Output.TestPattern,
                MultiviewWall = _multiviewWall,
                // The console's own endpoints, so a node's operator can aim talkback back here.
                TalkbackDevices = TalkbackSharing.Local("console", Environment.MachineName, 0).AsJson()
            };
            _ = SendStateAsync(node, message);
        }
    }

    /// <summary>The multiview wall every node should show, as wall text. It rides on the state
    /// message so it costs no extra request, and survives a node that was offline for a moment.</summary>
    string _multiviewWall = "";

    /// <summary>
    /// Every machine's speakers and headphones, as last reported. Written to
    /// %LOCALAPPDATA%\ScorePlus\talkback-peers.json so the talkback window can list them without a
    /// handle on this service, exactly as the multiview wall is shared.
    /// </summary>
    readonly Dictionary<string, TalkbackDeviceShare> _peers = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<TalkbackDeviceShare> Peers
    {
        get { lock (_gate) return _peers.Values.ToArray(); }
    }

    /// <summary>Keeps a node's device list from this health report, and saves the whole set.</summary>
    void RecordDevices(DisplayNode node, NodeHealthReport report)
    {
        if (string.IsNullOrWhiteSpace(report.Devices)) return;
        TalkbackDeviceShare? share;
        try { share = JsonSerializer.Deserialize<TalkbackDeviceShare>(report.Devices, JsonOptions); }
        catch { return; }
        if (share is null) return;
        var filled = share with
        {
            NodeId = string.IsNullOrWhiteSpace(share.NodeId) ? node.Id : share.NodeId,
            Machine = string.IsNullOrWhiteSpace(share.Machine) ? node.Name : share.Machine,
            Address = node.Address,
            Port = node.Port
        };
        lock (_gate)
        {
            _peers[filled.NodeId] = filled;
            try
            {
                var folder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScorePlus");
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "talkback-peers.json"),
                    JsonSerializer.Serialize(_peers.Values.ToList(), JsonOptions));
            }
            catch { /* a read-only profile must not stop the show */ }
        }
    }

    /// <summary>Publishes a wall change to every enabled node with the next state broadcast.</summary>
    public void PublishWall(string wall)
    {
        if (_disposed || string.IsNullOrWhiteSpace(wall)) return;
        if (string.Equals(wall, _multiviewWall, StringComparison.Ordinal)) return;
        _multiviewWall = wall;
        Broadcast();
    }

    /// <summary>Pushes the current layouts, brand, storyboard, sponsors, venue rotation and every
    /// media file they reference as a versioned package.</summary>
    public async Task<bool> DeployAsync(DisplayNode node)
    {
        if (_disposed) return false;
        // A manual push owns the wire: the debounced auto-sync must not race its own package at it.
        _syncTimer.Stop();
        string? packagePath = null;
        try
        {
            var package = BuildPackage(_packageVersion++);
            (package, packagePath) = await BuildPackageFileAsync(package).ConfigureAwait(false);
            var ok = await SendPackageAsync(node, packagePath, package).ConfigureAwait(false);
            // One sequence for everyone, sent after the install, so two sync-group nodes cannot
            // report different sequence numbers just because their packages landed apart.
            if (ok) Broadcast();
            return ok;
        }
        catch (Exception ex)
        {
            MarkError(node, ex.Message);
            return false;
        }
        finally
        {
            TryDelete(packagePath);
        }
    }

    /// <summary>Sends one package to every enabled node. Used by the Send to nodes actions on
    /// layouts, selected media and content packs, so all three deploy the same snapshot.</summary>
    public async Task<NodeSendResult> SendToAllAsync(string source = "console", IEnumerable<string>? extraAssets = null)
    {
        var nodes = Nodes.Where(node => node.Enabled).ToArray();
        if (_disposed || nodes.Length == 0)
            return new NodeSendResult { Source = source, Error = _disposed ? "the console is closing" : "" };
        _syncTimer.Stop();
        try
        {
            var package = BuildPackage(_packageVersion++, extraAssets);
            string? packagePath = null;
            try
            {
                (package, packagePath) = await BuildPackageFileAsync(package).ConfigureAwait(false);
                var sent = 0;
                var failed = 0;
                foreach (var node in nodes)
                {
                    if (await SendPackageAsync(node, packagePath, package).ConfigureAwait(false)) sent++;
                    else failed++;
                }
                if (sent > 0) Broadcast();
                return new NodeSendResult
                {
                    PackageVersion = package.Version,
                    Sent = sent,
                    Failed = failed,
                    AssetCount = package.Assets.Count,
                    AssetBytes = package.Assets.Sum(asset => asset.Size),
                    Source = source
                };
            }
            finally
            {
                TryDelete(packagePath);
            }
        }
        catch (Exception ex)
        {
            return new NodeSendResult { Source = source, Error = ex.Message };
        }
    }

    /// <summary>Builds the same package the node would receive, without embedding file bytes, for
    /// the Venue Nodes preview.</summary>
    public NodePackagePreview PreviewPackage()
    {
        var package = BuildPackage(_packageVersion);
        return new NodePackagePreview
        {
            Version = package.Version,
            Summary = package.Summary,
            DisplayCount = _catalog.Displays.Count,
            LayoutCount = _catalog.Displays.Sum(display => display.Layouts.Count),
            AssetCount = package.Assets.Count,
            AssetBytes = package.Assets.Sum(asset => asset.Size),
            Assets = package.Assets,
            MissingAssets = package.MissingAssets
        };
    }

    public async Task<string> GetLogAsync(DisplayNode node)
    {
        try
        {
            using var response = await SendAsync(node, HttpMethod.Get, "/log", "").ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            return response.IsSuccessStatusCode ? text : $"Node returned {(int)response.StatusCode}.\n\n{text}";
        }
        catch (Exception ex)
        {
            MarkError(node, ex.Message);
            return $"Could not read the node log: {ex.Message}";
        }
    }

    async Task<bool> SendPackageAsync(DisplayNode node, string packagePath, NodePackage package)
    {
        try
        {
            var length = new FileInfo(packagePath).Length;
            if (length > MaxPackageBytes)
                throw new InvalidOperationException($"The content package is larger than the {MaxPackageBytes / 1024 / 1024 / 1024} GB node limit.");
            using var stream = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                1024 * 1024, FileOptions.SequentialScan);
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{node.Endpoint}/package");
            request.Headers.ExpectContinue = false;
            if (!string.IsNullOrWhiteSpace(node.Token)) request.Headers.Add("X-ScorePlus-Node-Token", node.Token);
            var content = new StreamContent(stream, 1024 * 1024);
            content.Headers.ContentType = new MediaTypeHeaderValue(NodePackageBinary.ContentType);
            content.Headers.ContentLength = stream.Length;
            request.Content = content;
            using var response = await _packageHttp.SendAsync(request, HttpCompletionOption.ResponseContentRead, _stop.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Node returned {(int)response.StatusCode}.");
            node.Health = node.Health with { PackageVersion = package.Version, Online = true, Error = "" };
            RaiseChanged();
            return true;
        }
        catch (Exception ex)
        {
            MarkError(node, ex.Message);
            return false;
        }
    }

    async Task<(NodePackage Package, string Path)> BuildPackageFileAsync(NodePackage package)
    {
        return await Task.Run(() =>
        {
            var assets = new List<NodePackageAsset>(package.Assets.Count);
            foreach (var asset in package.Assets)
            {
                using var stream = new FileStream(asset.SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    1024 * 1024, FileOptions.SequentialScan);
                var hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
                assets.Add(asset with { Size = stream.Length, Sha256 = hash });
            }
            var enriched = package with { Assets = assets };
            var path = Path.Combine(Path.GetTempPath(), $"scoreplus-node-package-{Guid.NewGuid():N}.spn");
            try
            {
                NodePackageBinary.Write(path, enriched);
                if (new FileInfo(path).Length > MaxPackageBytes)
                    throw new InvalidOperationException($"The content package is larger than the {MaxPackageBytes / 1024 / 1024 / 1024} GB node limit.");
                return (enriched, path);
            }
            catch
            {
                TryDelete(path);
                throw;
            }
        }).ConfigureAwait(false);
    }

    NodePackage BuildPackage(int version, IEnumerable<string>? extraAssets = null)
    {
        var document = new ScorebugDocument
        {
            Displays = _catalog.Displays,
            ActiveDisplayIndex = _catalog.ActiveDisplayIndex,
            Transitions = _catalog.Transitions,
            Animations = _catalog.Animations,
            VideoTransitions = _catalog.VideoTransitions,
            VideoAnimations = _catalog.VideoAnimations,
            LayoutTransitions = _catalog.LayoutTransitions,
            Brand = _catalog.Brand,
            Storyboard = _catalog.Storyboard,
            Sponsors = _catalog.Sponsors
        };
        var paths = AssetPaths(extraAssets).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var assets = new List<NodePackageAsset>(paths.Length);
        var missing = new List<string>();
        var index = 0;
        foreach (var path in paths)
        {
            if (!File.Exists(path))
            {
                missing.Add(path);
                continue;
            }
            try
            {
                var info = new FileInfo(path);
                var safeName = $"{++index:D3}_{SafeFileName(Path.GetFileName(path))}";
                assets.Add(new NodePackageAsset
                {
                    SourcePath = path,
                    FileName = safeName,
                    Size = info.Length
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                missing.Add($"{path} ({ex.Message})");
            }
        }
        var summary = $"{_catalog.Displays.Count} displays · {_catalog.Displays.Sum(display => display.Layouts.Count)} layouts"
            + $" · {assets.Count} asset{(assets.Count == 1 ? "" : "s")}"
            + (missing.Count > 0 ? $" · {missing.Count} missing" : "");
        return new NodePackage
        {
            Version = Math.Max(1, version),
            Summary = summary,
            CatalogJson = JsonSerializer.Serialize(document, DocumentJsonOptions),
            VenueJson = JsonSerializer.Serialize(_venue.Store.State, DocumentJsonOptions),
            Assets = assets,
            MissingAssets = missing
        };
    }

    static void TryDelete(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try { File.Delete(path); } catch { }
    }

    IEnumerable<string> AssetPaths(IEnumerable<string>? extraAssets)
    {
        if (!string.IsNullOrWhiteSpace(_catalog.Brand.LogoPath)) yield return _catalog.Brand.LogoPath;
        foreach (var display in _catalog.Displays)
        {
            foreach (var layout in display.Layouts)
            {
                if (!string.IsNullOrWhiteSpace(layout.TransitionVideoPath)) yield return layout.TransitionVideoPath;
                // A pair or storyboard take can name its own video. It is not in the layout's design
                // fields, so it needs its own entry or the node would receive a path it cannot open.
                if (!string.IsNullOrWhiteSpace(layout.PublishedMotion?.VideoPath)) yield return layout.PublishedMotion.VideoPath;
                // A take can carry a sound, so a node plays the same cue as the show machine.
                if (!string.IsNullOrWhiteSpace(layout.SwitchSoundPath)) yield return layout.SwitchSoundPath;
                foreach (var state in (layout.States ?? []).Append(layout.MainState))
                    if (state is not null && !string.IsNullOrWhiteSpace(state.SoundPath)) yield return state.SoundPath;
                foreach (var element in layout.Elements ?? [])
                    if (!string.IsNullOrWhiteSpace(element.LayerOffSoundPath)) yield return element.LayerOffSoundPath;
                if (!string.IsNullOrWhiteSpace(layout.TouchdownVideo?.Path)) yield return layout.TouchdownVideo.Path;
                if (!string.IsNullOrWhiteSpace(layout.FieldGoalVideo?.Path)) yield return layout.FieldGoalVideo.Path;
                foreach (var video in layout.ScoreVideos ?? [])
                    if (!string.IsNullOrWhiteSpace(video.Video?.Path)) yield return video.Video.Path;
                foreach (var element in layout.Elements ?? [])
                    if (!string.IsNullOrWhiteSpace(element.ImagePath)) yield return element.ImagePath;
            }
        }
        foreach (var sponsor in _catalog.Sponsors ?? [])
            if (!string.IsNullOrWhiteSpace(sponsor.AssetPath)) yield return sponsor.AssetPath;
        // A hand-over made from a media clip travels with the show, so the node can play it too.
        foreach (var video in _catalog.VideoTransitions.Concat(_catalog.VideoAnimations))
            if (!string.IsNullOrWhiteSpace(video.Path)) yield return video.Path;
        // A pair saved in the Transition Manager can point at a file that is not in the library.
        foreach (var rule in _catalog.LayoutTransitions)
            if (!string.IsNullOrWhiteSpace(rule.VideoPath)) yield return rule.VideoPath;
        foreach (var item in _venue.Store.State.Playlists.SelectMany(playlist => playlist.Items))
            if (!string.IsNullOrWhiteSpace(item.MediaPath)) yield return item.MediaPath;
        if (!string.IsNullOrWhiteSpace(_engine.State.HomeLogoPath)) yield return _engine.State.HomeLogoPath;
        if (!string.IsNullOrWhiteSpace(_engine.State.AwayLogoPath)) yield return _engine.State.AwayLogoPath;
        if (MediaLibrary is not null)
        {
            foreach (var entry in MediaLibrary())
            {
                if (entry.IsCamera || entry.IsMicrophone || entry.IsSpeaker || entry.IsScreen) continue;
                if (!string.IsNullOrWhiteSpace(entry.Path)) yield return entry.Path;
            }
        }
        foreach (var path in extraAssets ?? [])
            if (!string.IsNullOrWhiteSpace(path)) yield return path;
    }

    static string SafeFileName(string name)
    {
        var cleaned = new string(name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "asset.bin" : cleaned;
    }

    public async Task<bool> RollbackAsync(DisplayNode node)
    {
        try
        {
            using var response = await SendAsync(node, HttpMethod.Post, "/rollback", "{}").ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Node returned {(int)response.StatusCode}.");
            await RefreshHealthAsync(node).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            MarkError(node, ex.Message);
            return false;
        }
    }

    /// <summary>One node's answer to the sync check: what it holds and whether it matches here.</summary>
    public sealed record NodeSyncCheck(string Name, bool Online, bool InSync, string Detail);

    /// <summary>
    /// Asks every enabled node for its content signature and compares it with this machine's. It is
    /// the one-press proof that the layouts, the transition library and its files all arrived, before
    /// doors rather than during a take.
    /// </summary>
    public async Task<IReadOnlyList<NodeSyncCheck>> VerifySyncAsync()
    {
        var local = _catalog.ContentSignature();
        var localParts = _catalog.ContentSignatureParts()
            .ToDictionary(part => part.Section, part => part.Hash, StringComparer.OrdinalIgnoreCase);
        var results = new List<NodeSyncCheck>();
        foreach (var node in Nodes.Where(candidate => candidate.Enabled).ToArray())
        {
            try
            {
                using var response = await SendAsync(node, HttpMethod.Get, "/content", "{}").ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    throw new InvalidOperationException($"Node returned {(int)response.StatusCode}.");
                using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                using var json = await JsonDocument.ParseAsync(stream).ConfigureAwait(false);
                var signature = json.RootElement.TryGetProperty("signature", out var value) ? value.GetString() ?? "" : "";
                var summary = json.RootElement.TryGetProperty("summary", out var text) ? text.GetString() ?? "" : "";
                var inSync = string.Equals(signature, local, StringComparison.OrdinalIgnoreCase);
                // Name the sections that disagree, so an operator knows whether it is a layout, a
                // clip library or a sponsor slot before pressing Send package again.
                var differing = new List<string>();
                if (json.RootElement.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
                {
                    var remoteParts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var part in parts.EnumerateArray())
                    {
                        var section = part.TryGetProperty("section", out var name) ? name.GetString() ?? "" : "";
                        var hash = part.TryGetProperty("hash", out var digest) ? digest.GetString() ?? "" : "";
                        if (section.Length > 0) remoteParts[section] = hash;
                    }
                    differing.AddRange(localParts
                        .Where(pair => !remoteParts.TryGetValue(pair.Key, out var hash)
                            || !string.Equals(hash, pair.Value, StringComparison.OrdinalIgnoreCase))
                        .Select(pair => pair.Key));
                    differing.AddRange(remoteParts.Keys.Where(section => !localParts.ContainsKey(section)));
                }
                results.Add(new NodeSyncCheck(node.Name, true, inSync,
                    inSync
                        ? $"in sync · {summary}"
                        : differing.Count > 0
                            ? $"DIFFERS in {string.Join(", ", differing.Distinct())} · {summary}"
                            : $"DIFFERS · the node holds {summary}"));
            }
            catch (Exception ex)
            {
                results.Add(new NodeSyncCheck(node.Name, false, false, ex.Message));
            }
        }
        LastVerify = $"Checked {results.Count} node{(results.Count == 1 ? "" : "s")} · "
            + (results.Count == 0 ? "none connected" : results.All(check => check.InSync) ? "everything matches" : $"{results.Count(check => !check.InSync)} differ");
        RaiseChanged();
        return results;
    }

    /// <summary>The line the Nodes tab shows after the last verification.</summary>
    public string LastVerify { get; private set; } = "";

    public async Task<bool> SetTestPatternAsync(DisplayNode node, bool on)
    {
        try
        {
            using var response = await SendAsync(node, HttpMethod.Post, "/test", JsonSerializer.Serialize(new { on }, JsonOptions)).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Node returned {(int)response.StatusCode}.");
            node.Output.TestPattern = on;
            node.Health = node.Health with { TestPattern = on };
            SaveNode(node);
            return true;
        }
        catch (Exception ex)
        {
            MarkError(node, ex.Message);
            return false;
        }
    }

    async Task<bool> SendStateAsync(DisplayNode node, NodeStateMessage message)
    {
        try
        {
            var json = JsonSerializer.Serialize(message, JsonOptions);
            using var response = await SendAsync(node, HttpMethod.Post, "/state", json).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Node returned {(int)response.StatusCode}.");
            node.Health = node.Health with
            {
                Online = true, Stale = false, Sequence = message.Sequence,
                LastSeen = DateTimeOffset.UtcNow, Error = ""
            };
            return true;
        }
        catch (Exception ex)
        {
            MarkError(node, ex.Message);
            return false;
        }
    }

    async Task<HttpResponseMessage> SendAsync(DisplayNode node, HttpMethod method, string path, string json)
    {
        using var request = new HttpRequestMessage(method, $"{node.Endpoint}{path}");
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        if (!string.IsNullOrWhiteSpace(node.Token)) request.Headers.Add("X-ScorePlus-Node-Token", node.Token);
        return await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, _stop.Token).ConfigureAwait(false);
    }

    async Task PollLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                foreach (var node in Nodes.Where(node => node.Enabled).ToArray())
                    await RefreshHealthAsync(node).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch { /* a poll is best effort; the show must keep running */ }
            try { await Task.Delay(TimeSpan.FromSeconds(2), _stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    public async Task<bool> RefreshHealthAsync(DisplayNode node)
    {
        // A node that is busy unpacking a package can miss one 1.2-second health poll. That is not
        // the same as going offline: retry once before flipping the tally, or a healthy node under
        // load flickers offline in the Venue page and the smoke suite.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                using var response = await SendAsync(node, HttpMethod.Get, "/health", "").ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Node returned {(int)response.StatusCode}.");
                var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var report = JsonSerializer.Deserialize<NodeHealthReport>(json, JsonOptions)
                    ?? throw new InvalidOperationException("Node returned no health report.");
                var age = report.LastSeen == default ? TimeSpan.Zero : DateTimeOffset.UtcNow - report.LastSeen;
                node.Health = report with
                {
                    Online = true,
                    Stale = report.Stale || age > TimeSpan.FromSeconds(5),
                    LastSeen = DateTimeOffset.UtcNow,
                    Error = ""
                };
                RecordDevices(node, report);
                RaiseChanged();
                return true;
            }
            catch (Exception ex)
            {
                if (attempt == 0)
                {
                    try { await Task.Delay(250).ConfigureAwait(false); } catch { }
                    continue;
                }
                MarkError(node, ex.Message);
                return false;
            }
        }
        return false;
    }

    /// <summary>Finds agents on the LAN and on this PC. A venue with no network still works; this
    /// is a convenience for the first multi-machine setup.</summary>
    public async Task<IReadOnlyList<NodeDiscovery>> DiscoverAsync(int timeoutMs = 900)
    {
        var found = new List<NodeDiscovery>();
        try
        {
            using var udp = new UdpClient { EnableBroadcast = true };
            udp.Client.ReceiveTimeout = timeoutMs;
            var probe = Encoding.UTF8.GetBytes(DiscoveryProbe);
            await udp.SendAsync(probe.AsMemory(), new IPEndPoint(IPAddress.Broadcast, DiscoveryPort)).ConfigureAwait(false);
            var until = DateTimeOffset.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTimeOffset.UtcNow < until)
            {
                var receive = udp.ReceiveAsync();
                var completed = await Task.WhenAny(receive, Task.Delay(Math.Max(1, (int)(until - DateTimeOffset.UtcNow).TotalMilliseconds))).ConfigureAwait(false);
                if (!ReferenceEquals(completed, receive)) break;
                var packet = await receive.ConfigureAwait(false);
                var json = Encoding.UTF8.GetString(packet.Buffer);
                var item = JsonSerializer.Deserialize<NodeDiscovery>(json, JsonOptions);
                if (item is null || string.IsNullOrWhiteSpace(item.Address) || item.Port < 1024) continue;
                if (found.Any(existing => string.Equals(existing.NodeId, item.NodeId, StringComparison.OrdinalIgnoreCase))) continue;
                found.Add(item);
            }
        }
        catch (SocketException) { /* broadcast is optional */ }
        catch (ObjectDisposedException) { }
        catch (OperationCanceledException) { }
        return found;
    }

    public void RaiseChanged()
    {
        if (_disposed) return;
        void Publish() => Changed?.Invoke();
        if (_dispatcher.CheckAccess()) Publish();
        else _dispatcher.BeginInvoke(Publish);
    }

    void MarkError(DisplayNode node, string message)
    {
        node.Health = node.Health with
        {
            Online = false,
            Stale = true,
            Error = message,
            LastSeen = node.Health.LastSeen
        };
        RaiseChanged();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _syncTimer.Stop(); } catch { }
        try { _stop.Cancel(); } catch { }
        _http.Dispose();
        _packageHttp.Dispose();
        _stop.Dispose();
    }
}
