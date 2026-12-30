using System.IO;
using System.Windows;
using System.Windows.Threading;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// Events raised by operator desks that do not publish through the layout catalog, such as a
/// Replay Switch hand-over. The automation service subscribes here so macro triggers see them too.
/// </summary>
public static class MacroTriggerBus
{
    public static event Action<string, string>? TransitionUsed;

    public static void NotifyTransition(string transition, string origin = "")
    {
        var handlers = TransitionUsed;
        if (handlers is null) return;
        foreach (var handler in handlers.GetInvocationList())
        {
            try { ((Action<string, string>)handler)(transition ?? "", origin ?? ""); }
            catch { /* one desk report must never break the take */ }
        }
    }
}

/// <summary>
/// Runs macros whose Automation triggers match a live event: a camera going on air on a feed,
/// source or PGM bus, or a transition being used on a layout take or desk hand-over.
/// </summary>
public sealed class MacroAutomation : IDisposable
{
    sealed record CameraSnap(string Path, int Index, string Label, string Tag);

    sealed record LayoutSnap(int PublishedIndex, DateTime PublishedAtUtc, string LayoutId, int PublishSerial);

    sealed record CameraEvent(int CameraIndex, string Label, HashSet<string> Outputs, bool IsProgramme);

    sealed record QueuedMacro(SavedMacro Macro, string Reason);

    readonly ScorebugCatalog _catalog;
    readonly GameEngine _engine;
    readonly MediaSession _session;
    readonly MacroRunner _runner;
    readonly Action<string>? _status;
    readonly Dispatcher _dispatcher;
    readonly Queue<QueuedMacro> _queue = new();
    readonly HashSet<string> _busy = new(StringComparer.OrdinalIgnoreCase);

    Dictionary<string, LayoutSnap> _lastLayouts = new(StringComparer.OrdinalIgnoreCase);
    List<CameraSnap> _lastCameras = [];
    bool _runningQueue;
    bool _suppress;
    bool _disposed;

    public MacroAutomation(ScorebugCatalog catalog, GameEngine engine, MediaSession session,
        Action<string>? executeControl, Action? publishOutput, Action<string>? status = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _status = status;
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        _runner = new MacroRunner(_engine, _session, executeControl, _catalog, publishOutput);

        // The first snapshot is the baseline. Opening the window must not look like a take.
        _lastCameras = CaptureCameras();
        _lastLayouts = CaptureLayoutSnapshots();

        _session.StateChanged += OnSessionStateChanged;
        _catalog.Changed += OnCatalogChanged;
        MacroTriggerBus.TransitionUsed += OnBusTransition;
    }

    // ---------- camera takes ----------

    void OnSessionStateChanged()
    {
        Dispatch(HandleSessionStateChanged);
    }

    void HandleSessionStateChanged()
    {
        if (_disposed) return;
        var before = _lastCameras;
        var current = CaptureCameras();
        _lastCameras = current;
        // Still update the baseline while an automatic macro runs, so its own camera changes do
        // not fire again after the macro ends.
        if (_suppress) return;
        var added = current.Where(camera => !before.Any(old => SameCamera(old, camera))).ToList();
        if (added.Count == 0) return;
        var store = FeedManagerStore.Load();
        foreach (var camera in added)
        {
            var ev = BuildCameraEvent(camera, store);
            EnqueueCameraMatches(ev);
        }
    }

    List<CameraSnap> CaptureCameras() => _session.CamerasOnAir
        .Where(entry => entry.IsCamera && entry.CameraIndex >= 0)
        .Select(entry => new CameraSnap(entry.Path ?? "", entry.CameraIndex, entry.Label ?? "", entry.Tag ?? ""))
        .OrderBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase)
        .ThenBy(entry => entry.Tag, StringComparer.OrdinalIgnoreCase)
        .ThenBy(entry => entry.Index)
        .ToList();

    static bool SameCamera(CameraSnap first, CameraSnap second) =>
        first.Index == second.Index
        && string.Equals(first.Path, second.Path, StringComparison.OrdinalIgnoreCase)
        && string.Equals(first.Tag, second.Tag, StringComparison.OrdinalIgnoreCase);

    CameraEvent BuildCameraEvent(CameraSnap camera, FeedManagerStore store)
    {
        var outputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AddSourceTokens(outputs, camera.Tag);
        var tagTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in MediaLibrary.SplitTags(camera.Tag)) AddToken(tagTokens, tag);
        AddToken(tagTokens, camera.Tag);

        var feeds = (store.Feeds ?? new List<MediaFeed>()).Where(feed => feed is not null).ToList();
        var activeFeed = feeds.FirstOrDefault(feed =>
            string.Equals(feed.Id, store.ActiveProgramFeedId, StringComparison.OrdinalIgnoreCase));

        var programme = tagTokens.Any(token => token is "PGM" or "PROGRAM" or "PROGRAMME" or "PGM1");
        if (store.ProgramOnAir)
        {
            var activeTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AddToken(activeTokens, store.ActiveProgramSource);
            if (activeFeed is not null)
            {
                AddToken(activeTokens, activeFeed.Name);
                AddToken(activeTokens, activeFeed.Source);
                AddToken(activeTokens, activeFeed.Channel);
                AddToken(activeTokens, activeFeed.Id);
            }
            if (tagTokens.Overlaps(activeTokens) || Key(camera.Tag) == Key(store.ActiveProgramSource))
                programme = true;
        }
        foreach (var feed in feeds.Where(feed => feed.Kind == MediaFeedKind.Program))
        {
            var feedTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AddToken(feedTokens, feed.Name);
            AddToken(feedTokens, feed.Source);
            AddToken(feedTokens, feed.Channel);
            if (tagTokens.Overlaps(feedTokens) || Key(camera.Tag) == Key(feed.Name))
                programme = true;
        }

        foreach (var feed in feeds)
        {
            var feedTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AddToken(feedTokens, feed.Name);
            AddToken(feedTokens, feed.Source);
            AddToken(feedTokens, feed.Channel);
            AddToken(feedTokens, feed.Id);
            if (tagTokens.Overlaps(feedTokens) || Key(camera.Tag) == Key(feed.Name))
            {
                foreach (var token in feedTokens) outputs.Add(token);
                // Send() records the feed name as ActiveProgramSource; a master feed puts its
                // MASTER tag on the take, so match the feed back to that PGM record.
                if (store.ProgramOnAir && string.Equals(Key(feed.Name), Key(store.ActiveProgramSource), StringComparison.Ordinal))
                    programme = true;
            }
        }

        if (programme)
        {
            foreach (var alias in new[] { "PGM", "PROGRAM", "PROGRAMME" }) AddToken(outputs, alias);
            AddToken(outputs, store.ActiveProgramSource);
            if (activeFeed is not null)
            {
                AddToken(outputs, activeFeed.Name);
                AddToken(outputs, activeFeed.Source);
                AddToken(outputs, activeFeed.Channel);
                AddToken(outputs, activeFeed.Id);
            }
            foreach (var feed in feeds.Where(feed => feed.Kind == MediaFeedKind.Program))
            {
                AddToken(outputs, feed.Name);
                AddToken(outputs, feed.Source);
                AddToken(outputs, feed.Channel);
            }
        }
        return new CameraEvent(camera.Index, camera.Label, outputs, programme);
    }

    void EnqueueCameraMatches(CameraEvent ev)
    {
        var macros = _engine.State.Macros;
        if (macros is null) return;
        foreach (var macro in macros.ToList())
        {
            if (macro is null || !macro.AutomationEnabled || macro.Triggers is null || macro.Triggers.Count == 0) continue;
            foreach (var trigger in macro.Triggers)
            {
                if (trigger is null || !trigger.Enabled || trigger.Kind != MacroTriggerKind.CameraTaken) continue;
                if (trigger.CameraIndex >= 0 && trigger.CameraIndex != ev.CameraIndex) continue;
                if (trigger.CameraIndex < 0 && !string.IsNullOrWhiteSpace(trigger.CameraLabel)
                    && !string.Equals(trigger.CameraLabel.Trim(), ev.Label, StringComparison.OrdinalIgnoreCase)) continue;
                if (!OutputMatches(trigger.Output, ev)) continue;
                var cameraName = string.IsNullOrWhiteSpace(ev.Label) ? $"camera {ev.CameraIndex + 1}" : ev.Label;
                var output = Clip(trigger.Output);
                var reason = $"camera {cameraName} taken"
                    + (output.Length > 0 && Key(output) != "ANY" ? $" on {output}" : "");
                Enqueue(macro, reason);
                break;
            }
        }
    }

    // ---------- transition usage ----------

    void OnCatalogChanged()
    {
        Dispatch(HandleCatalogChanged);
    }

    Dictionary<string, LayoutSnap> CaptureLayoutSnapshots()
    {
        var snapshots = new Dictionary<string, LayoutSnap>(StringComparer.OrdinalIgnoreCase);
        foreach (var display in _catalog.Displays.ToList())
        {
            if (display is null || string.IsNullOrWhiteSpace(display.Id) || display.Layouts.Count == 0) continue;
            var index = Math.Clamp(display.PublishedIndex, 0, display.Layouts.Count - 1);
            var layout = display.Layouts[index];
            snapshots[display.Id] = new LayoutSnap(index, display.PublishedAtUtc,
                layout?.Id ?? "", layout?.PublishSerial ?? 0);
        }
        return snapshots;
    }

    static bool IsNewPublish(LayoutSnap previous, LayoutSnap current) =>
        previous.PublishedAtUtc != current.PublishedAtUtc
        || previous.PublishSerial != current.PublishSerial
        || !string.Equals(previous.LayoutId, current.LayoutId, StringComparison.OrdinalIgnoreCase);

    void HandleCatalogChanged()
    {
        if (_disposed) return;
        var current = new Dictionary<string, LayoutSnap>(StringComparer.OrdinalIgnoreCase);
        var events = new List<HashSet<string>>();
        foreach (var display in _catalog.Displays.ToList())
        {
            if (display is null || string.IsNullOrWhiteSpace(display.Id) || display.Layouts.Count == 0) continue;
            var index = Math.Clamp(display.PublishedIndex, 0, display.Layouts.Count - 1);
            var layout = display.Layouts[index];
            var snap = new LayoutSnap(index, display.PublishedAtUtc, layout?.Id ?? "", layout?.PublishSerial ?? 0);
            current[display.Id] = snap;
            if (layout is null) continue;
            if (_lastLayouts.TryGetValue(display.Id, out var previous) && IsNewPublish(previous, snap))
                events.Add(BuildTransitionTokens(layout));
        }
        _lastLayouts = current;
        if (_suppress || events.Count == 0) return;
        EnqueueTransitionMatches(events, "transition used");
    }

    void OnBusTransition(string transition, string origin)
    {
        Dispatch(() => HandleBusTransition(transition, origin));
    }

    void HandleBusTransition(string transition, string origin)
    {
        if (_disposed || _suppress) return;
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var clean = (transition ?? "").Trim();
        AddTransitionName(tokens, clean);
        if (clean.StartsWith("video:", StringComparison.OrdinalIgnoreCase))
        {
            var id = clean["video:".Length..].Trim();
            var video = _catalog.VideoTransitions.Concat(_catalog.VideoAnimations)
                .FirstOrDefault(item => item is not null && string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
            if (video is not null)
            {
                AddToken(tokens, video.Name);
                if (!string.IsNullOrWhiteSpace(video.Path)) AddFileTokens(tokens, video.Path);
            }
        }
        if (tokens.Count == 0) return;
        var label = clean.StartsWith("video:", StringComparison.OrdinalIgnoreCase) ? "video transition" : clean;
        var reason = string.IsNullOrWhiteSpace(origin) ? $"transition {label}" : $"{origin} transition {label}";
        EnqueueTransitionMatches([tokens], reason);
    }

    static HashSet<string> BuildTransitionTokens(ScorebugLayout layout)
    {
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var motion = layout.PublishedMotion;
        if (motion is not null)
        {
            AddTransitionName(tokens, motion.Transition.ToString());
            if (!string.IsNullOrWhiteSpace(motion.Clip?.Name)) AddToken(tokens, motion.Clip.Name);
            if (!string.IsNullOrWhiteSpace(motion.VideoPath)) AddFileTokens(tokens, motion.VideoPath);
            else if (!string.IsNullOrWhiteSpace(layout.TransitionVideoPath)) AddFileTokens(tokens, layout.TransitionVideoPath);
        }
        else
        {
            AddTransitionName(tokens, layout.Transition.ToString());
            if (!string.IsNullOrWhiteSpace(layout.TransitionVideoPath)) AddFileTokens(tokens, layout.TransitionVideoPath);
        }
        return tokens;
    }

    void EnqueueTransitionMatches(List<HashSet<string>> events, string fallbackReason)
    {
        if (events.Count == 0) return;
        var macros = _engine.State.Macros;
        if (macros is null) return;
        foreach (var macro in macros.ToList())
        {
            if (macro is null || !macro.AutomationEnabled || macro.Triggers is null || macro.Triggers.Count == 0) continue;
            foreach (var trigger in macro.Triggers)
            {
                if (trigger is null || !trigger.Enabled || trigger.Kind != MacroTriggerKind.TransitionUsed) continue;
                if (!TransitionMatches(trigger.Transition, events)) continue;
                var wanted = Clip(trigger.Transition);
                var reason = wanted.Length > 0 && Key(wanted) != "ANY"
                    ? $"transition {wanted} used"
                    : fallbackReason;
                Enqueue(macro, reason);
                break;
            }
        }
    }

    static bool TransitionMatches(string? filter, List<HashSet<string>> events)
    {
        var clean = Clip(filter);
        if (clean.Length == 0 || Key(clean) == "ANY") return events.Count > 0;
        var wanted = Key(clean);
        return wanted.Length > 0 && events.Any(tokens => tokens.Contains(wanted));
    }

    // ---------- trigger matching helpers ----------

    static bool OutputMatches(string? filter, CameraEvent ev)
    {
        var clean = Clip(filter);
        if (clean.Length == 0 || Key(clean) == "ANY") return true;
        var key = Key(clean);
        if (key is "PGM" or "PROGRAM" or "PROGRAMME")
            return ev.IsProgramme || ev.Outputs.Contains(key);
        return key.Length > 0 && ev.Outputs.Contains(key);
    }

    static string Clip(string? value) =>
        string.Join(" ", (value ?? "").Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Comparison token that ignores case, spaces, underscores and punctuation.</summary>
    static string Key(string? value) => new string((value ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

    static void AddToken(HashSet<string> tokens, string? value)
    {
        var key = Key(value);
        if (key.Length > 0) tokens.Add(key);
    }

    static void AddSourceTokens(HashSet<string> tokens, string? raw)
    {
        AddToken(tokens, raw);
        foreach (var part in MediaLibrary.SplitTags(raw ?? "")) AddToken(tokens, part);
    }

    static void AddFileTokens(HashSet<string> tokens, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            AddToken(tokens, Path.GetFileName(path));
            AddToken(tokens, Path.GetFileNameWithoutExtension(path));
        }
        catch { AddToken(tokens, path); }
    }

    static void AddTransitionName(HashSet<string> tokens, string? name)
    {
        var clean = Clip(name);
        if (clean.Length == 0) return;
        AddToken(tokens, clean);
        switch (Key(clean).ToUpperInvariant())
        {
            case "FADE": AddToken(tokens, "Dissolve"); break;
            case "DISSOLVE": AddToken(tokens, "Fade"); break;
            case "CROSSFADE": AddToken(tokens, "Cross fade"); break;
            case "DOOROPEN": AddToken(tokens, "Door opening"); break;
            case "DOOROPENING": AddToken(tokens, "DoorOpen"); break;
            case "DOORCLOSE": AddToken(tokens, "Door closing"); break;
            case "DOORCLOSING": AddToken(tokens, "DoorClose"); break;
            case "MOVE": AddToken(tokens, "Move items"); break;
            case "MOVEITEMS": AddToken(tokens, "Move"); break;
            case "CAMERA": AddToken(tokens, "Follow the camera's switch"); break;
        }
    }

    // ---------- running matched macros ----------

    void Enqueue(SavedMacro macro, string reason)
    {
        if (_disposed || _suppress) return;
        var source = macro.Copy();
        if (string.IsNullOrWhiteSpace(source.Id)) source.Id = Guid.NewGuid().ToString("N");
        if (!_busy.Add(source.Id)) return;
        _queue.Enqueue(new QueuedMacro(source, reason));
        if (!_runningQueue) _ = PumpAsync();
    }

    async Task PumpAsync()
    {
        if (_runningQueue) return;
        _runningQueue = true;
        _suppress = true;
        try
        {
            while (!_disposed && _queue.Count > 0)
            {
                var item = _queue.Dequeue();
                try
                {
                    if (_disposed) break;
                    var live = _engine.State.Macros?.FirstOrDefault(macro =>
                        string.Equals(macro?.Id, item.Macro.Id, StringComparison.OrdinalIgnoreCase));
                    // The macro may have been deleted or switched off while it waited in the queue.
                    if (live is null || !live.AutomationEnabled) continue;
                    var result = await _runner.RunAsync(item.Macro.Copy());
                    if (!_disposed)
                        Report($"AUTO MACRO · {item.Macro.Label} · {item.Reason} · {result}");
                }
                catch (Exception ex)
                {
                    if (!_disposed) Report($"AUTO MACRO · {item.Macro.Label} · {ex.Message}");
                }
                finally
                {
                    _busy.Remove(item.Macro.Id);
                }
            }
        }
        finally
        {
            _runningQueue = false;
            _suppress = false;
        }
    }

    void Dispatch(Action action)
    {
        if (_disposed) return;
        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.BeginInvoke(action);
    }

    void Report(string message)
    {
        if (_status is null) return;
        try { _status(message); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _session.StateChanged -= OnSessionStateChanged; } catch { }
        try { _catalog.Changed -= OnCatalogChanged; } catch { }
        MacroTriggerBus.TransitionUsed -= OnBusTransition;
        _queue.Clear();
        _busy.Clear();
    }
}
