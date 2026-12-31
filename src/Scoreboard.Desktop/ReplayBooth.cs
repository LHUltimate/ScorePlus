using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>One camera as the Replay Booth presents it to the operator and the browser.</summary>
public sealed record ReplayBoothCamera(int Index, string Label, string Path = "");

/// <summary>
/// The review desk's own settings: the capture frame rate, and per-camera frame offsets and angle
/// roles. They are saved in their own file instead of the operator preferences, so lining up a
/// camera never rewrites the console's settings and a booth layout can be copied between machines.
/// </summary>
public sealed class ReplayBoothSettings
{
    /// <summary>Schema version of this file. Version 1 is the b1.3 shape; it only ever grows.</summary>
    public int SchemaVersion { get; set; } = 1;

    /// <summary>The capture rate every frame number and timecode is counted in.</summary>
    public double FrameRate { get; set; } = 60;

    /// <summary>Whole frames each camera is nudged by, keyed by camera index. Positive is later.</summary>
    public Dictionary<int, int> CameraOffsets { get; set; } = [];

    /// <summary>The angle's role (wide, tight, end zone…), keyed by camera index.</summary>
    public Dictionary<int, string> CameraRoles { get; set; } = [];

    /// <summary>The angle that was last on air, so the desk opens where the review left it.</summary>
    public string LastCameraPath { get; set; } = "";

    /// <summary>Step size in seconds for the coarse transport, remembered per sport.</summary>
    public Dictionary<string, int> SportSteps { get; set; } = [];

    /// <summary>The angle each sport was last reviewed on, by camera path.</summary>
    public Dictionary<string, string> SportCameras { get; set; } = [];

        /// <summary>The replay speed each sport was last reviewed at.</summary>
    public Dictionary<string, double> SportSpeeds { get; set; } = [];

    /// <summary>The annotation set last used for each camera, so a second look starts where the first stopped.</summary>
    public Dictionary<int, string> LastAnnotationSets { get; set; } = [];
}

/// <summary>
/// One cut in a replay sequence: which angle, the in and out points back from the live edge, the
/// speed of the segment, whether it holds on its last frame, and how it arrives. A sequence is the
/// whole replay, so it can be repeated, cued and exported instead of re-cut by hand.
/// </summary>
public sealed record ReplaySequenceStep(
    int CameraIndex,
    double MarkInBack,
    double MarkOutBack,
    double Speed,
    double HoldSeconds,
    string Transition);

/// <summary>A saved replay: an ordered list of cuts over the angles that cover it.</summary>
public sealed class ReplaySequence
{
    public string Name { get; set; } = "Replay";
    public List<ReplaySequenceStep> Steps { get; set; } = [];
    /// <summary>The switch animation or switch video the sequence arrives and leaves on.</summary>
    public string Sting { get; set; } = "Camera";
    public int SchemaVersion { get; set; } = 1;

    public double Length => Steps.Sum(step => Math.Max(0, step.MarkInBack - step.MarkOutBack) / Math.Max(0.1, step.Speed) + Math.Max(0, step.HoldSeconds));
}

/// <summary>Loads and saves the desk's replay sequences beside its other settings.</summary>
public static class ReplaySequenceStore
{
    static readonly object Gate = new();

    public static List<ReplaySequence> Load()
    {
        try
        {
            var path = AppPaths.Combine("replay-sequences.json");
            if (!File.Exists(path)) return [];
            var loaded = JsonSerializer.Deserialize<List<ReplaySequence>>(File.ReadAllText(path)) ?? [];
            foreach (var sequence in loaded)
            {
                sequence.Steps ??= [];
                sequence.Name = string.IsNullOrWhiteSpace(sequence.Name) ? "Replay" : sequence.Name.Trim();
            }
            return loaded;
        }
        catch { return []; }
    }

    public static void Save(IEnumerable<ReplaySequence> sequences)
    {
        lock (Gate)
        {
            try
            {
                ReplayLiveReload.SuppressLocalWrites();
                File.WriteAllText(AppPaths.Combine("replay-sequences.json"),
                    JsonSerializer.Serialize(sequences.ToList(), new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }
    }
}

/// <summary>Loads and saves the review desk's settings beside the operator preferences.</summary>
public static class ReplayBoothSettingsStore
{
    static readonly object Gate = new();

    public static ReplayBoothSettings Load()
    {
        try
        {
            var path = AppPaths.Combine("replay-booth.json");
            if (!File.Exists(path)) return new();
            var loaded = JsonSerializer.Deserialize<ReplayBoothSettings>(File.ReadAllText(path)) ?? new();
            // Games and desks saved before a field existed open with sensible defaults, so a new
            // key never breaks an old settings file.
            loaded.CameraOffsets ??= [];
            loaded.CameraRoles ??= [];
            loaded.SportSteps ??= [];
            loaded.SportCameras ??= [];
            loaded.SportSpeeds ??= [];
            loaded.LastAnnotationSets ??= [];
            if (loaded.SchemaVersion < 1) loaded.SchemaVersion = 1;
            return loaded;
        }
        catch { return new(); }
    }

    public static void Save(ReplayBoothSettings settings)
    {
        lock (Gate)
        {
            try
            {
                ReplayLiveReload.SuppressLocalWrites();
                File.WriteAllText(AppPaths.Combine("replay-booth.json"),
                    JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }
    }
}

/// <summary>What the game clocks read at a point in the camera recording.</summary>
public sealed record ReplayBoothClock(
    DateTimeOffset At,
    string GameClock,
    int PlayClockSeconds,
    int StoppageSeconds,
    string Period)
{
    public string PlayClock => $":{Math.Clamp(PlayClockSeconds, 0, 99):00}";
    public string Stoppage => GameEngine.FormatClock(StoppageSeconds);
}

/// <summary>
/// A rolling history of the game clocks. Camera clips are stamped in UTC, so a replay can ask what
/// the game clock, play clock and stoppage clock read at the exact frame the referee is reviewing.
/// The sample is taken by the main window whenever the game changes, which covers every clock tick
/// and every operator correction; it survives opening the booth late in a period.
/// </summary>
public static class ReplayBoothHistory
{
    // Clocks must reach back as far as the longest replay the operator can configure.
    const double KeepSeconds = 900;
    static readonly object Gate = new();
    static readonly List<ReplayBoothClock> Samples = [];

    public static void Sample(GameState state)
    {
        var at = DateTimeOffset.UtcNow;
        var sample = new ReplayBoothClock(
            at,
            state.GameClockText,
            state.PlayClockSeconds,
            state.StoppageSeconds,
            PeriodDisplay.Format(state));
        lock (Gate)
        {
            // A clock tick is once a second. Collapse duplicate frames so a busy score change cannot
            // fill the whole window with samples from the same instant.
            if (Samples.Count > 0)
            {
                var last = Samples[^1];
                if ((at - last.At).TotalMilliseconds < 350
                    && last.GameClock == sample.GameClock
                    && last.PlayClockSeconds == sample.PlayClockSeconds
                    && last.StoppageSeconds == sample.StoppageSeconds
                    && last.Period == sample.Period)
                    return;
            }
            Samples.Add(sample);
            var cutoff = at.AddSeconds(-KeepSeconds);
            var remove = 0;
            while (remove < Samples.Count - 1 && Samples[remove].At < cutoff) remove++;
            if (remove > 0) Samples.RemoveRange(0, remove);
        }
    }

    /// <summary>The last reading at or before the requested recording time.</summary>
    public static ReplayBoothClock? At(DateTimeOffset at)
    {
        lock (Gate)
        {
            ReplayBoothClock? found = null;
            foreach (var sample in Samples)
            {
                if (sample.At > at) break;
                found = sample;
            }
            return found ?? Samples.FirstOrDefault();
        }
    }

    public static void Reset()
    {
        lock (Gate) Samples.Clear();
    }
}

/// <summary>
/// The camera wall and configurable-length replay engine shared by the desktop Replay Booth and the
/// browser pages. It keeps every library camera recording while active and decodes every one of
/// them, so the whole wall can be scrubbed as one: a seek or a play moves all the cameras to the
/// same instant, and selecting a different camera only changes which one fills the big view. That
/// is what a referee needs — the same moment from several angles — and it means the scrubber is
/// honest: the frame on the wall really is the same instant as the frame in the big picture.
/// </summary>
public sealed class ReplayBoothController : IDisposable
{
    readonly MediaSession _session;
    readonly GameEngine _engine;
    readonly UserPreferences _preferences;
    readonly Dispatcher _ui;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    readonly List<ReplayBoothCamera> _cameras = [];
    readonly List<ReplayBoothCamera> _allCameras = [];
    // One decoder per camera. They are opened together and seeked together, which is the whole
    // point of a shared playhead.
    readonly Dictionary<int, ReplayFeed> _feeds = [];
    readonly Dictionary<int, List<CameraSegment>> _segments = [];
    readonly Dictionary<int, (BitmapSource Frame, byte[] Data)> _liveJpegCache = [];
    ReplayBoothSettings _settings = ReplayBoothSettingsStore.Load();
    int _selected;
    bool _active;
    bool _prepared;
    bool _playing;
    double _back;
    double _depth;
    DateTime _lastSnapshot = DateTime.MinValue;
    DateTime? _playStartedAt;
    double _playStartedBack;
    // Drop-out detection: the frame version each camera last showed, and when it last changed.
    readonly Dictionary<int, long> _lastVersion = [];
    readonly Dictionary<int, DateTime> _lastVersionAt = [];
    // Replay sequences: the saved replays, and the one currently playing to air.
    List<ReplaySequence> _sequences = ReplaySequenceStore.Load();
    ReplaySequence? _sequenceOnAir;
    int _sequenceStepIndex;
    DateTime _sequenceStepStarted = DateTime.MinValue;
    DateTime _holdUntil = DateTime.MinValue;
    // The show's replay animation before a saved replay took over, put back when it ends.
    string _sequenceStingBefore = "";
    bool _sequenceStingApplied;

    public ReplayBoothController(MediaSession session, GameEngine engine, UserPreferences preferences)
    {
        _session = session;
        _engine = engine;
        _preferences = preferences;
        _ui = Dispatcher.CurrentDispatcher;
        _timer.Tick += (_, _) => Refresh();
        // Work Together replay updates and external replay file changes reach an open booth
        // controller even when neither Replay Booth nor Replay Switch is on screen yet.
        ReplayLiveReload.Changed += OnSharedFilesChanged;
    }

    /// <summary>Raised after the shared replay settings, sequences or prefs were reloaded.</summary>
    public event Action? SharedStateChanged;

    /// <summary>The shared-file revision this controller last loaded.</summary>
    public long SharedVersion { get; private set; }

    void OnSharedFilesChanged(ReplayLiveReloadReason reason)
    {
        if (_ui.CheckAccess()) ReloadSharedState();
        else _ui.BeginInvoke(new Action(ReloadSharedState));
    }

    /// <summary>
    /// Reloads the booth settings, saved sequences and replay preferences from disk and refreshes
    /// the camera list. Safe to call while a window is open; it does not write any files back.
    /// </summary>
    public void ReloadSharedState()
    {
        if (!_ui.CheckAccess()) { _ui.BeginInvoke(new Action(ReloadSharedState)); return; }
        SharedVersion = ReplayLiveReload.Version;
        ReplayLiveReload.CopySharedPreferences(_preferences);
        _settings = ReplayBoothSettingsStore.Load();
        _sequences = ReplaySequenceStore.Load();
        _previewClips.Clear();
        var previousIndex = SelectedCamera?.Index ?? -1;
        RefreshCameras();
        if (!SequenceOnAir && _cameras.Count > 0)
        {
            var sport = _engine.State.SportId ?? "";
            var preferred = _settings.SportCameras.TryGetValue(sport, out var bySport) && !string.IsNullOrWhiteSpace(bySport)
                ? bySport
                : _settings.LastCameraPath;
            var preferredIndex = _cameras.FindIndex(camera => string.Equals(camera.Path, preferred, StringComparison.OrdinalIgnoreCase));
            var keptIndex = _cameras.FindIndex(camera => camera.Index == previousIndex);
            _selected = preferredIndex >= 0 ? preferredIndex : keptIndex >= 0 ? keptIndex : _cameras.Count > 0 ? 0 : -1;
        }
        // An open replay keeps its playhead and decoder; only the settings and camera list changed.
        if (_active && _prepared) RefreshBuffer();
        SharedStateChanged?.Invoke();
    }

    public IReadOnlyList<ReplayBoothCamera> Cameras => _cameras;
    /// <summary>Every camera, including the ones the booth's layout hides, so the editor can list them.</summary>
    public IReadOnlyList<ReplayBoothCamera> AllCameras => _allCameras;
    public int SelectedIndex => _selected;
    public ReplayBoothCamera? SelectedCamera => _selected >= 0 && _selected < _cameras.Count ? _cameras[_selected] : null;
    public bool IsPlaying => _playing;
    public bool IsPrepared => _prepared;
    public double Depth => _depth;
    public double Back => _back;
    public bool HasReplay => _prepared && _segments.Values.Any(list => list.Count > 0);
    public bool HasSelection => _selected >= 0 && SelectedCamera is not null;
    public bool ShowStoppage => _engine.State.SportId == "soccer" || (ClockAtPlayhead?.StoppageSeconds ?? 0) > 0;
    public bool StoppageRunning => _engine.State.StoppageRunning;
    public string StoppageText => GameEngine.FormatClock(_engine.State.StoppageSeconds);
    public string SelectedLabel => SelectedCamera?.Label ?? "No camera";

    /// <summary>The game identity, used to keep desk annotations with the game they belong to.</summary>
    public string GameId => string.IsNullOrWhiteSpace(_engine.State.GameId) ? "desk" : _engine.State.GameId;

    /// <summary>The annotation set this camera was last reviewed with, if one was remembered.</summary>
    public string? LastAnnotationSet(int cameraIndex) =>
        _settings.LastAnnotationSets.TryGetValue(cameraIndex, out var setId) && !string.IsNullOrWhiteSpace(setId) ? setId : null;

    /// <summary>Remembers the active annotation set for one camera in the desk settings.</summary>
    public void RememberAnnotationSet(int cameraIndex, string? setId)
    {
        if (cameraIndex < 0) return;
        var clean = (setId ?? "").Trim();
        var current = _settings.LastAnnotationSets.TryGetValue(cameraIndex, out var existing) ? existing : "";
        if (string.Equals(current, clean, StringComparison.OrdinalIgnoreCase)) return;
        if (clean.Length == 0) _settings.LastAnnotationSets.Remove(cameraIndex);
        else _settings.LastAnnotationSets[cameraIndex] = clean;
        SaveSettings();
    }

    /// <summary>The booth wall's own column count, or zero for an automatic grid.</summary>
    public int Columns => Math.Clamp(_preferences.ReplayBoothColumns, 0, 6);

    /// <summary>The roles an angle can be given. The exports and the remote read these names.</summary>
    public static IReadOnlyList<string> Roles { get; } = ["Wide", "Tight", "End zone", "Bench", "Iso", "Goal", "Other"];

    /// <summary>The rates the desk offers. A rate outside these would make frame numbers meaningless.</summary>
    public static IReadOnlyList<double> FrameRates { get; } = [23.976, 24, 25, 29.97, 30, 50, 59.94, 60];

    /// <summary>
    /// The rate frame numbers are counted in. A malformed saved value falls back to 60, and the
    /// picker's own list is the only range the desk can be put in, so a hand-edited file cannot
    /// turn every frame step into a jump.
    /// </summary>
    public double FrameRate
    {
        get => FrameRates.Contains(Math.Round(_settings.FrameRate, 3)) ? Math.Round(_settings.FrameRate, 3) : 60;
        set
        {
            var next = Math.Round(FrameRates.OrderBy(rate => Math.Abs(rate - value)).First(), 3);
            if (Math.Abs(_settings.FrameRate - next) < 0.001) return;
            _settings.FrameRate = next;
            SaveSettings();
        }
    }

    /// <summary>Frames back from the live edge at the shared playhead.</summary>
    public int FrameAtPlayhead => (int)Math.Round(Math.Max(0, _back) * FrameRate);

    /// <summary>HH:MM:SS:FF for the playhead, counted from the oldest frame in the window.</summary>
    public string TimecodeAtPlayhead => FormatTimecode(FrameAtPlayhead);

    /// <summary>Frame number, timecode and time back from the live edge, all from one clock.</summary>
    public string PlayheadReadout => $"f {FrameAtPlayhead} · {TimecodeAtPlayhead} · {Math.Max(0, _back):0.00}s back";

    /// <summary>Turns a frame count into the broadcast form the desk, the exports and the remote read.</summary>
    public string FormatTimecode(int frames)
    {
        var rate = Math.Max(1, (int)Math.Round(FrameRate));
        var total = Math.Max(0, frames);
        var ff = total % rate;
        var seconds = total / rate;
        return $"{seconds / 3600:00}:{seconds / 60 % 60:00}:{seconds % 60:00}:{ff:00}";
    }

    /// <summary>Moves the shared playhead to a frame number back from the live edge.</summary>
    public bool SeekFrames(int framesBack) => Seek(Math.Max(0, framesBack) / FrameRate);

    /// <summary>
    /// Steps whole frames. Every step is a seek, so the wall and the big picture stay on the same
    /// playhead and the frame number on screen cannot drift away from the picture.
    /// </summary>
    public bool StepFrames(int frames) => Seek(_back + frames / FrameRate);

    /// <summary>Steps one field (half a frame), the smallest move an interlaced camera can show.</summary>
    public bool StepField(int direction) => Seek(_back + direction * 0.5 / FrameRate);

    /// <summary>Whole frames this camera is nudged by. Zero lines it up with the reference angle.</summary>
    public int CameraOffset(int cameraIndex) =>
        _settings.CameraOffsets.TryGetValue(cameraIndex, out var frames) ? Math.Clamp(frames, -300, 300) : 0;

    /// <summary>
    /// Nudges one angle against the reference camera. Positive shows a later moment, negative an
    /// earlier one; the feeds are reopened so the wall shows the new alignment at once.
    /// </summary>
    public void SetCameraOffset(int cameraIndex, int frames)
    {
        var next = Math.Clamp(frames, -300, 300);
        if (next == 0) _settings.CameraOffsets.Remove(cameraIndex);
        else _settings.CameraOffsets[cameraIndex] = next;
        SaveSettings();
        if (_prepared) OpenAll(_back, playing: _playing);
    }

    /// <summary>The angle's role, or an empty string when the operator has not named it yet.</summary>
    public string CameraRole(int cameraIndex) =>
        _settings.CameraRoles.TryGetValue(cameraIndex, out var role) && Roles.Contains(role) ? role : string.Empty;

    public void SetCameraRole(int cameraIndex, string role)
    {
        var next = Roles.FirstOrDefault(item => string.Equals(item, (role ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) ?? string.Empty;
        if (CameraRole(cameraIndex) == next) return;
        if (next.Length == 0) _settings.CameraRoles.Remove(cameraIndex);
        else _settings.CameraRoles[cameraIndex] = next;
        SaveSettings();
    }

    /// <summary>The angle's name as every surface shows it: its label and its role.</summary>
    public string CameraTitle(int cameraIndex)
    {
        var label = _cameras.FirstOrDefault(camera => camera.Index == cameraIndex)?.Label
            ?? _allCameras.FirstOrDefault(camera => camera.Index == cameraIndex)?.Label
            ?? $"Camera {cameraIndex + 1}";
        var role = CameraRole(cameraIndex);
        return role.Length == 0 ? label : $"{label} · {role}";
    }

    /// <summary>
    /// How far this camera's newest finished recording sits from the reference angle's, in
    /// milliseconds. A camera over 40 ms is the one to line up before the review starts.
    /// </summary>
    public int CameraDrift(int cameraIndex)
    {
        var reference = NewestEdge();
        var camera = SegmentsFor(cameraIndex).LastOrDefault()?.EndsAt;
        if (reference is null || camera is null) return 0;
        return (int)Math.Round((camera.Value - reference.Value).TotalMilliseconds);
    }

    void SaveSettings() => ReplayBoothSettingsStore.Save(_settings);

    /// <summary>The saved annotation file for a clip, or null when the clip has none.</summary>
    public string AnnotationPathForClip(string clipPath) =>
        string.IsNullOrWhiteSpace(clipPath) ? "" : AnnotationStore.PathForClip(clipPath);

    /// <summary>
    /// Seconds of finished recording one camera holds, capped by the rolling window. A camera that
    /// has only just started is shallow, and that is the limit a marked range must respect.
    /// </summary>
    public double CameraDepth(int cameraIndex)
    {
        var segments = SegmentsFor(cameraIndex);
        if (segments.Count == 0) return 0;
                var depth = (segments[^1].EndsAt - segments[0].StartedAt).TotalSeconds;
        return Math.Min(CameraFeed.ReplayWindowSeconds, Math.Max(0, depth));
    }

    // The Replay Switch decodes its own pictures, one per fill, so an angle it lists can be
    // replayed even when the booth's own wall hides it. These clips are kept between reads so the
    // picture does not jump while the operator works. An empty result is never kept (a camera that
    // has not finished its first clip yet must be retried), and cached clips whose files were
    // pruned by the camera's rolling buffer are dropped and replaced from a fresh snapshot.
    readonly Dictionary<int, List<CameraSegment>> _previewClips = [];
    readonly Dictionary<int, DateTime> _previewCheckedAt = [];
    readonly Dictionary<int, DateTime> _previewSnapshotAt = [];
    const double PreviewCheckSeconds = 0.75;
    const double PreviewRefreshSeconds = 1.0;
    // Longer than the half-second minimum clip CameraFeed needs, so retrying an empty camera does
    // not keep closing its writer before the first clip can finish.
    const double PreviewEmptyRetrySeconds = 1.25;

    IReadOnlyList<CameraSegment> PreviewSegments(int cameraIndex, bool force = false)
    {
        if (cameraIndex < 0) return [];
        var now = DateTime.UtcNow;
        var hasCache = _previewClips.TryGetValue(cameraIndex, out var cached) && cached is { Count: > 0 };
        if (!force && hasCache)
        {
            var checkedRecently = _previewCheckedAt.TryGetValue(cameraIndex, out var checkedAt)
                && now - checkedAt < TimeSpan.FromSeconds(PreviewCheckSeconds);
            if (checkedRecently) return cached!;
            _previewCheckedAt[cameraIndex] = now;
            // CameraFeed.PruneSegments deletes old clips as the rolling buffer advances. A cached
            // path that no longer exists must not keep failing the fill's decoder: read the camera
            // again (at most once a second) so ClipAt only returns files that can open.
            if (cached!.All(segment => File.Exists(segment.Path))) return cached;
        }
        var lastSnapshot = _previewSnapshotAt.TryGetValue(cameraIndex, out var at) ? at : DateTime.MinValue;
        var wait = hasCache ? PreviewRefreshSeconds : PreviewEmptyRetrySeconds;
        if (!force && now - lastSnapshot < TimeSpan.FromSeconds(wait))
            return hasCache ? _previewClips[cameraIndex] : [];
        try { CameraFeed.Get(cameraIndex).Start(); } catch { }
        var fresh = CameraFeed.Get(cameraIndex).Snapshot().ToList();
        _previewSnapshotAt[cameraIndex] = now;
        _previewCheckedAt[cameraIndex] = now;
        if (fresh.Count > 0)
        {
            _previewClips[cameraIndex] = fresh;
            return fresh;
        }
        _previewClips.Remove(cameraIndex);
        return [];
    }

    /// <summary>Reads one camera's recordings again right now, dropping its cached list. Used when a
    /// replay fill is loaded or taken so the fill and the session resolve the same live edge.</summary>
    public void RefreshPreviewCamera(int cameraIndex)
    {
        if (cameraIndex < 0) return;
        _previewClips.Remove(cameraIndex);
        _previewCheckedAt.Remove(cameraIndex);
        _previewSnapshotAt.Remove(cameraIndex);
        PreviewSegments(cameraIndex, force: true);
    }

    /// <summary>
    /// The segment, the offset inside it and the wall-clock time of the moment one camera holds
    /// <paramref name="secondsBack"/> back from its own live edge, or null when that camera has
    /// nothing finished yet. ClipAt and MomentAt both use this, so they can never disagree.
    /// </summary>
    (CameraSegment Segment, double Offset, DateTimeOffset Moment)? PointAt(int cameraIndex, double secondsBack)
    {
        if (cameraIndex < 0) return null;
        var segments = PreviewSegments(cameraIndex);
        if (segments.Count == 0) return null;
        var depth = Math.Min(CameraFeed.ReplayWindowSeconds,
            Math.Max(0, (segments[^1].EndsAt - segments[0].StartedAt).TotalSeconds));
        var target = segments[^1].EndsAt.AddSeconds(-Math.Clamp(secondsBack, 0, depth));
        var index = -1;
        for (var candidate = 0; candidate < segments.Count; candidate++)
            if (target < segments[candidate].EndsAt) { index = candidate; break; }
        if (index < 0) index = segments.Count - 1;
        var segment = segments[index];
        var offset = Math.Clamp((target - segment.StartedAt).TotalSeconds, 0, Math.Max(0, segment.Seconds - 0.05));
        return (segment, offset, target);
    }

    /// <summary>
    /// The clip and the offset inside it that one camera holds a moment back from its own live
    /// edge, or null when that camera has nothing finished yet.
    /// </summary>
    public (string Path, double Offset)? ClipAt(int cameraIndex, double secondsBack)
    {
        if (PointAt(cameraIndex, secondsBack) is not { } point) return null;
        return (point.Segment.Path, point.Offset);
    }

    /// <summary>
    /// The real recording time (time of day) of the moment one camera shows
    /// <paramref name="secondsBack"/> back from its own live edge, or null when nothing is recorded.
    /// It is the exact point ClipAt opens. Every camera records on the same clock, so the same
    /// moment has the same timecode on every angle.
    /// </summary>
    public DateTimeOffset? MomentAt(int cameraIndex, double secondsBack) =>
        PointAt(cameraIndex, secondsBack)?.Moment;

    /// <summary>The frame rate the camera clip at this point was recorded at, or 0 when nothing
    /// is recorded. Replay timecodes use it so the last field is the real frame number.</summary>
    public double FrameRateAt(int cameraIndex, double secondsBack)
    {
        if (PointAt(cameraIndex, secondsBack) is not { } point) return 0;
        var fps = point.Segment.Fps;
        return double.IsFinite(fps) && fps > 1 ? Math.Clamp(fps, 1, 240) : 0;
    }

    /// <summary>
    /// Reads every camera's recordings again, so a REFRESH brings the footage recorded since the
    /// last read into the replay windows. The booth's own clips are re-read as well, so its wall and
    /// its scrubber move with the same footage.
    /// </summary>
    public void RefreshPreviewClips()
    {
        _previewClips.Clear();
        _previewCheckedAt.Clear();
        _previewSnapshotAt.Clear();
        RefreshBuffer();
    }

    /// <summary>How far back one camera can be replayed, reading its clips when this desk needs them.</summary>
    public double CameraWindow(int cameraIndex)
    {
        if (cameraIndex < 0) return 0;
        var segments = PreviewSegments(cameraIndex);
        if (segments.Count == 0) return 0;
        return Math.Min(CameraFeed.ReplayWindowSeconds,
            Math.Max(0, (segments[^1].EndsAt - segments[0].StartedAt).TotalSeconds));
    }

    /// <summary>The shallowest angle that is actually recording. Zero when nothing is buffered.</summary>
    public double ShallowestDepth
    {
        get
        {
            var depths = _cameras.Select(camera => CameraDepth(camera.Index)).Where(depth => depth > 0).ToArray();
            return depths.Length == 0 ? 0 : depths.Min();
        }
    }

    /// <summary>How many seconds a mark reaches past the shallowest angle. Zero when it fits.</summary>
    public double RangeOverrun(double markInBack) => Math.Max(0, markInBack - ShallowestDepth);

    /// <summary>Clamps an in/out pair to the shallowest angle, so a clip never gets a black tail.</summary>
    public bool ClampToBuffer(ref double markInBack, ref double markOutBack)
    {
        var limit = ShallowestDepth;
        if (limit <= 0) return false;
        markInBack = Math.Clamp(markInBack, 0, limit);
        markOutBack = Math.Clamp(markOutBack, 0, markInBack);
        return true;
    }

    /// <summary>The recorded spans of one camera, measured back from its own newest edge.</summary>
    public IReadOnlyList<(double BackStart, double BackEnd)> CameraActivity(int cameraIndex)
    {
        var segments = SegmentsFor(cameraIndex);
        if (segments.Count == 0) return [];
        var newest = segments[^1].EndsAt;
        var bars = new List<(double BackStart, double BackEnd)>();
        foreach (var segment in segments)
        {
            var start = Math.Max(0, (newest - segment.EndsAt).TotalSeconds);
            var end = Math.Max(0, (newest - segment.StartedAt).TotalSeconds);
            bars.Add((start, end));
        }
        return bars;
    }

    /// <summary>True when this camera has not delivered a new frame for three seconds: it dropped out.</summary>
    public bool CameraStale(int cameraIndex) =>
        _lastVersionAt.TryGetValue(cameraIndex, out var at) && (DateTime.UtcNow - at).TotalSeconds > 3;

    /// <summary>
    /// True when an angle is not delivering: its replay decoder failed or its live picture stopped.
    /// The desk holds the last frame and says so, instead of freezing every angle.
    /// </summary>
    public bool CameraUnavailable(int cameraIndex) =>
        (_feeds.TryGetValue(cameraIndex, out var feed) && feed.HasFailed) || CameraStale(cameraIndex);

    /// <summary>The measured cost of the last shared seek, in milliseconds, printed in the status line.</summary>
    public double SeekLatencyMs { get; private set; }

    // ---------- compare mode ----------

    /// <summary>Compare mode: a second angle at the same frame, blended over the first.</summary>
    public bool CompareEnabled { get; set; }
    public int CompareIndex { get; set; } = -1;
    public double CompareBlend { get; set; } = 0.5;
    public ReplayBoothCamera? CompareCamera => _cameras.FirstOrDefault(camera => camera.Index == CompareIndex);
    public BitmapSource? CompareFrame => CompareEnabled && CompareIndex >= 0 ? FrameFor(CompareIndex) : null;

    /// <summary>Picks the other angle for compare mode, skipping the one in the big view.</summary>
    public void CycleCompare(int delta)
    {
        if (_cameras.Count < 2)
        {
            CompareEnabled = false;
            return;
        }
        var current = _cameras.FindIndex(camera => camera.Index == CompareIndex);
        var next = current < 0 ? 0 : (current + delta + _cameras.Count) % _cameras.Count;
        if (_cameras[next].Index == SelectedCamera?.Index)
            next = (next + (delta == 0 ? 1 : delta) + _cameras.Count) % _cameras.Count;
        CompareIndex = _cameras[next].Index;
        CompareEnabled = true;
    }

    // ---------- zoom and pan on a held frame ----------

    /// <summary>Zoom on the held frame, 1x to 8x around the pointer.</summary>
    public double Zoom { get; private set; } = 1;
    public double PanX { get; private set; }
    public double PanY { get; private set; }

    public void SetZoom(double zoom) => Zoom = Math.Clamp(double.IsFinite(zoom) ? zoom : 1, 1, 8);

    public void PanBy(double dx, double dy)
    {
        var limit = (Zoom - 1) / 2;
        PanX = Math.Clamp(PanX + dx, -limit, limit);
        PanY = Math.Clamp(PanY + dy, -limit, limit);
    }

    /// <summary>Places the view at an exact pan, in fractions of the picture. Used while dragging.</summary>
    public void SetPan(double x, double y)
    {
        var limit = (Zoom - 1) / 2;
        PanX = Math.Clamp(double.IsFinite(x) ? x : 0, -limit, limit);
        PanY = Math.Clamp(double.IsFinite(y) ? y : 0, -limit, limit);
    }

    public void ResetView()
    {
        Zoom = 1;
        PanX = 0;
        PanY = 0;
    }

    /// <summary>The places a review usually zooms to, as a zoom and a pan over the picture.</summary>
    public void ZoomPreset(string preset)
    {
        ResetView();
        switch ((preset ?? "").Trim().ToLowerInvariant())
        {
            case "goal line": SetZoom(3); PanX = -0.3; break;
            case "sideline": SetZoom(2.5); PanY = 0.3; break;
            case "net": SetZoom(3.5); PanX = 0.3; PanY = -0.2; break;
            case "plate": SetZoom(4); PanY = -0.3; break;
            default: break;
        }
    }

    // ---------- replay sequences ----------

    public IReadOnlyList<ReplaySequence> Sequences => _sequences;
    public bool SequenceOnAir => _sequenceOnAir is not null;
    /// <summary>Raised when a saved replay ends or is cancelled, so the desk can say so once.</summary>
    public event Action<string>? SequenceEnded;

    public void AddSequence(ReplaySequence sequence)
    {
        if (sequence is null || sequence.Steps.Count == 0) return;
        _sequences.RemoveAll(item => string.Equals(item.Name, sequence.Name, StringComparison.OrdinalIgnoreCase));
        _sequences.Add(sequence);
        ReplaySequenceStore.Save(_sequences);
    }

    public bool DeleteSequence(string name)
    {
        var removed = _sequences.RemoveAll(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)) > 0;
        if (removed) ReplaySequenceStore.Save(_sequences);
        return removed;
    }

    /// <summary>Plays a saved replay from the desk: each cut in order, at its own speed and hold.</summary>
    public bool StartSequence(ReplaySequence sequence)
    {
        if (sequence is null || sequence.Steps.Count == 0) return false;
        if (!EnsureBuffer()) return false;
        _sequenceOnAir = sequence;
        _sequenceStepIndex = 0;
        // A saved replay arrives on its own sting: the sequence names one of the show's clip
        // animations as its in and out, so the replay does not land with a hard cut.
        if (sequence.Sting is { Length: > 0 } sting
            && !string.Equals(_preferences.ReplaySwitchTransition, sting, StringComparison.OrdinalIgnoreCase))
        {
            _sequenceStingBefore = _preferences.ReplaySwitchTransition ?? "";
            _preferences.ReplaySwitchTransition = sting;
            _sequenceStingApplied = true;
            PreferencesStore.Save(_preferences);
        }
        return BeginSequenceStep();
    }

    bool BeginSequenceStep()
    {
        if (_sequenceOnAir is not { } sequence || _sequenceStepIndex < 0 || _sequenceStepIndex >= sequence.Steps.Count)
        {
            EndSequence("REPLAY SEQUENCE · finished");
            return false;
        }
        var step = sequence.Steps[_sequenceStepIndex];
        var camera = step.CameraIndex;
        if (_cameras.Count > 0 && _cameras.All(item => item.Index != camera)) camera = _cameras[0].Index;
        SelectCamera(camera);
        // A cut deeper than this angle reaches is shortened here, not played into a black tail.
        var limit = Math.Max(0, Math.Min(CameraDepth(camera), _depth));
        var from = Math.Clamp(step.MarkInBack, 0, limit);
        _sequenceStartBack = from;
        _back = from;
        _playing = true;
        _playStartedAt = DateTime.UtcNow;
        _playStartedBack = from;
        _holdUntil = DateTime.MinValue;
        _sequenceStepStarted = DateTime.UtcNow;
        foreach (var feed in _feeds.Values) feed.Speed = Math.Clamp(step.Speed, 0.1, 2.0);
        OpenAll(from, playing: true);
        return true;
    }

    double _sequenceStartBack;

    /// <summary>What the desk shows while a saved replay is on air: angle, cut and time left.</summary>
    public string SequenceTally
    {
        get
        {
            if (_sequenceOnAir is not { } sequence) return "";
            var total = sequence.Steps.Count;
            var index = Math.Min(_sequenceStepIndex + 1, total);
            if (_sequenceStepIndex >= total) return $"{sequence.Name} · finished";
            var step = sequence.Steps[_sequenceStepIndex];
            if (_holdUntil > DateTime.MinValue)
                return $"{sequence.Name} · HOLD · {index}/{total} · {Math.Max(0, (_holdUntil - DateTime.UtcNow).TotalSeconds):0.0}s";
            var left = Math.Max(0, _back - step.MarkOutBack) / Math.Max(0.1, step.Speed);
            return $"{sequence.Name} · {CameraTitle(step.CameraIndex)} · {index}/{total} · {left:0.0}s left";
        }
    }

    void EndSequence(string message)
    {
        _sequenceOnAir = null;
        _sequenceStepIndex = 0;
        _holdUntil = DateTime.MinValue;
        foreach (var feed in _feeds.Values) feed.Speed = Speed;
        // Put the show's own replay animation back after the saved replay's sting.
        if (_sequenceStingApplied)
        {
            _preferences.ReplaySwitchTransition = _sequenceStingBefore;
            _sequenceStingBefore = "";
            _sequenceStingApplied = false;
            PreferencesStore.Save(_preferences);
        }
        SequenceEnded?.Invoke(message);
    }

    /// <summary>Stops a saved replay and puts the program back on the layout at once.</summary>
    public void CancelSequence()
    {
        if (_sequenceOnAir is null) return;
        Pause();
        EndSequence("REPLAY SEQUENCE · cancelled · program back on the layout");
    }

    /// <summary>Replay playback rate, 0.1x to 2.0x, shared with the media rail.</summary>
    public double Speed
    {
        // The desk remembers the speed per sport, so a soccer review opens at the pace it was left
        // at without changing what the rest of the show uses for another sport.
        get
        {
            var sport = _engine.State.SportId ?? "";
            if (sport.Length > 0 && _settings.SportSpeeds.TryGetValue(sport, out var remembered))
                return Math.Clamp(remembered, 0.1, 2.0);
            return Math.Clamp(_preferences.ReplaySpeed, 0.1, 2.0);
        }
        set
        {
            var clamped = Math.Clamp(double.IsFinite(value) ? value : 1, 0.1, 2.0);
            var sport = _engine.State.SportId ?? "";
            if (sport.Length > 0) _settings.SportSpeeds[sport] = clamped;
            SaveSettings();
            if (Math.Abs(_preferences.ReplaySpeed - clamped) < 0.0001)
            {
                foreach (var feed in _feeds.Values) feed.Speed = clamped;
                return;
            }
            _preferences.ReplaySpeed = clamped;
            PreferencesStore.Save(_preferences);
            foreach (var feed in _feeds.Values) feed.Speed = clamped;
        }
    }

    /// <summary>
    /// The booth's own wall layout: which cameras are on it, in what order, and how many columns.
    /// It is stored separately from the multiview wall, so editing one never rearranges the other.
    /// </summary>
    public void SetWallLayout(IEnumerable<string> order, IEnumerable<string> hidden, int columns)
    {
        _preferences.ReplayBoothOrder = order.Where(path => !string.IsNullOrWhiteSpace(path)).ToList();
        _preferences.ReplayBoothHidden = hidden.Where(path => !string.IsNullOrWhiteSpace(path)).ToList();
        _preferences.ReplayBoothColumns = Math.Clamp(columns, 0, 6);
        PreferencesStore.Save(_preferences);
        // The cached camera list has to be rebuilt even if the library did not change.
        _cameras.Clear();
        RefreshCameras();
    }

    public IReadOnlyList<string> WallOrder => _preferences.ReplayBoothOrder;
    public IReadOnlyList<string> WallHidden => _preferences.ReplayBoothHidden;

    /// <summary>The live stoppage clock. It is a game clock, not a replay clock: starting it accrues
    /// added time in the same engine the console and the scorebug read.</summary>
    public void ToggleStoppage() => _engine.ToggleStoppageClock();
    public void ResetStoppage() => _engine.ResetStoppageClock();
    public void AdjustStoppage(int seconds) => _engine.AdjustStoppageClock(seconds);

    /// <summary>The frame shown in the big view: the selected camera, at the shared playhead.</summary>
    public BitmapSource? DisplayFrame => SelectedCamera is { } camera ? FrameFor(camera.Index) : null;

    /// <summary>
    /// The frame one camera shows at the shared playhead. Every tile draws through this, so the
    /// wall and the big picture can never disagree about the moment being reviewed.
    /// </summary>
    public BitmapSource? FrameFor(int cameraIndex)
    {
        if (_prepared && _feeds.TryGetValue(cameraIndex, out var feed) && feed.Frame is { } picture)
            return picture;
        return LiveFrame(cameraIndex);
    }

    /// <summary>The clock reading at the playhead (or the live clock when nothing is open).</summary>
    public ReplayBoothClock? ClockAtPlayhead
    {
        get
        {
            var newest = NewestEdge();
            if (newest is not { } edge) return ReplayBoothHistory.At(DateTimeOffset.UtcNow);
            var at = edge.AddSeconds(-Math.Clamp(_back, 0, _depth));
            return ReplayBoothHistory.At(at) ?? ReplayBoothHistory.At(DateTimeOffset.UtcNow);
        }
    }

    public string LabelsPreferenceName => "replay";
    public bool ShowLabels
    {
        get => _preferences.ReplayBoothShowLabels;
        set
        {
            if (_preferences.ReplayBoothShowLabels == value) return;
            _preferences.ReplayBoothShowLabels = value;
            PreferencesStore.Save(_preferences);
        }
    }

    /// <summary>Starts recording and decoding every library camera. Safe to call twice.</summary>
    public void Activate()
    {
        RefreshCameras();
        if (_active) return;
        _active = true;
        foreach (var camera in _cameras)
        {
            try { CameraFeed.Get(camera.Index).Start(); } catch { }
        }
        if (_selected < 0 && _cameras.Count > 0)
        {
            // Open on the angle the review last used for this sport, else the last angle on any
            // sport, else the first camera. Never assumed to be camera 1.
            var sport = _engine.State.SportId ?? "";
            var preferred = _settings.SportCameras.GetValueOrDefault(sport) is { Length: > 0 } bySport
                ? bySport
                : _settings.LastCameraPath;
            var index = _cameras.FindIndex(camera => string.Equals(camera.Path, preferred, StringComparison.OrdinalIgnoreCase));
            _selected = index >= 0 ? index : 0;
        }
        _timer.Start();
    }

    public void RefreshCameras()
    {
        var previousIndex = SelectedCamera?.Index ?? -1;
        var next = new List<ReplayBoothCamera>();
        var seen = new HashSet<int>();
        foreach (var entry in _session.Library.Where(entry => entry.IsCamera).OrderBy(entry => entry.CameraIndex))
        {
            if (!seen.Add(entry.CameraIndex)) continue;
            next.Add(new ReplayBoothCamera(entry.CameraIndex, entry.Label, entry.Path));
        }
        _allCameras.Clear();
        _allCameras.AddRange(next);
        // The booth's own order comes first; any camera added since the layout was saved follows
        // in library order rather than disappearing from the wall.
        var order = _preferences.ReplayBoothOrder;
        if (order.Count > 0)
        {
            var rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < order.Count; index++) rank[order[index]] = index;
            next = next.OrderBy(camera => rank.TryGetValue(camera.Path, out var position) ? position : int.MaxValue).ToList();
        }
        var hidden = new HashSet<string>(_preferences.ReplayBoothHidden, StringComparer.OrdinalIgnoreCase);
        if (hidden.Count > 0) next.RemoveAll(camera => hidden.Contains(camera.Path));
        var changed = next.Count != _cameras.Count
            || next.Where((camera, index) => camera.Index != _cameras[index].Index || camera.Label != _cameras[index].Label).Any();
        if (!changed) return;
        _cameras.Clear();
        _cameras.AddRange(next);
        _selected = previousIndex >= 0 ? _cameras.FindIndex(camera => camera.Index == previousIndex) : -1;
        if (_selected < 0) _selected = _cameras.Count > 0 ? 0 : -1;
        // A camera that left the library takes its decoder with it.
        foreach (var stale in _feeds.Keys.Where(index => _cameras.All(camera => camera.Index != index)).ToArray())
        {
            _feeds[stale].Dispose();
            _feeds.Remove(stale);
            _segments.Remove(stale);
        }
        if (_active)
        {
            foreach (var camera in _cameras)
                try { CameraFeed.Get(camera.Index).Start(); } catch { }
        }
    }

    /// <summary>Selecting a camera never moves the playhead: the wall is one moment, several angles.</summary>
    public void Select(int index)
    {
        if (_cameras.Count == 0) { _selected = -1; return; }
        _selected = Math.Clamp(index, 0, _cameras.Count - 1);
        if (SelectedCamera is { } camera)
        {
            try { CameraFeed.Get(camera.Index).Start(); } catch { }
            // The desk opens where the review left it: remember this angle beside the sport, so a
            // fresh booth on the next game night starts on the angle that was on air.
            _settings.LastCameraPath = camera.Path;
            var sport = _engine.State.SportId ?? "";
            if (sport.Length > 0) _settings.SportCameras[sport] = camera.Path;
            SaveSettings();
        }
    }

    /// <summary>Coarse step in seconds for the desk, remembered per sport like the angle.</summary>
    public int StepSeconds
    {
        get
        {
            var sport = _engine.State.SportId ?? "";
            return _settings.SportSteps.TryGetValue(sport, out var seconds) ? Math.Clamp(seconds, 1, 30) : 5;
        }
        set
        {
            var sport = _engine.State.SportId ?? "";
            _settings.SportSteps[sport] = Math.Clamp(value, 1, 30);
            SaveSettings();
        }
    }

    public void SelectDelta(int delta) => Select(_selected + delta);

    public void SelectCamera(int cameraIndex)
    {
        var index = _cameras.FindIndex(camera => camera.Index == cameraIndex);
        if (index >= 0) Select(index);
    }

    /// <summary>Escape on the wall: no camera is outlined, and nothing is paused by it.</summary>
    public void ClearSelection() => _selected = -1;

    /// <summary>Refreshes the wall and keeps every camera recording.</summary>
    public void Refresh()
    {
        if (!_active) return;
        RefreshCameras();
        foreach (var camera in _cameras)
        {
            try { CameraFeed.Get(camera.Index).Start(); } catch { }
            // Remember when each angle last delivered a new frame. A tile that has not moved for
            // three seconds is the one that dropped out, and the desk can say so instead of
            // freezing the whole wall.
            var version = CameraFeed.Get(camera.Index).FrameVersion;
            if (!_lastVersion.TryGetValue(camera.Index, out var seen) || seen != version)
            {
                _lastVersion[camera.Index] = version;
                _lastVersionAt[camera.Index] = DateTime.UtcNow;
            }
        }
        // The first finished clip on any camera is enough to make the scrubber useful, so the booth
        // does not wait for every camera to roll a full segment.
        if (!_prepared && (DateTime.UtcNow - _lastSnapshot).TotalSeconds >= 2)
            SnapshotAndOpen(reset: true);
        TrackPlaying();
        UpdateDepth();
    }

    void UpdateDepth()
    {
        if (NewestEdge() is not { } newest) return;
        var oldest = OldestEdge() ?? newest;
        _depth = Math.Min(CameraFeed.ReplayWindowSeconds, Math.Max(0, (newest - oldest).TotalSeconds));
        _back = Math.Clamp(_back, 0, Math.Max(0, _depth));
    }

    /// <summary>Moves the shared playhead back from the live edge. Zero is the newest recorded frame.</summary>
    public bool Seek(double secondsBack)
    {
        if (!EnsureBuffer()) return false;
        _playing = false;
        _playStartedAt = null;
        _back = Math.Clamp(double.IsFinite(secondsBack) ? secondsBack : 0, 0, Math.Max(0, _depth));
        OpenAll(_back, playing: false);
        return true;
    }

    /// <summary>Moves forward (negative delta) or backward (positive delta) on every camera.</summary>
    public bool Step(double delta) => Seek(_back + delta);

    public bool Play()
    {
        if (!EnsureBuffer()) return false;
        // Pressing Play at the live edge is the moment to pick up what has been recorded since the
        // booth opened; otherwise the replay would start behind the actual edge.
        if (_back <= 0.15) RefreshBuffer();
        if (_back <= 0.15 && _depth > 1) _back = Math.Min(5, _depth);
        _playing = true;
        _playStartedAt = DateTime.UtcNow;
        _playStartedBack = _back;
        OpenAll(_back, playing: true);
        return true;
    }

    public void Pause()
    {
        _playing = false;
        _playStartedAt = null;
        foreach (var feed in _feeds.Values) feed.Pause();
    }

    public bool TogglePlay() => _playing ? Play_Stop() : Play();

    bool Play_Stop()
    {
        Pause();
        return false;
    }

    /// <summary>Moves the shared playhead while the cameras are playing.</summary>
    void TrackPlaying()
    {
        // A sequence hold: the picture stays on the out-point for the saved seconds, then the next
        // cut begins. Nothing else moves while a hold is running.
        if (_holdUntil > DateTime.MinValue)
        {
            if (DateTime.UtcNow < _holdUntil) return;
            _holdUntil = DateTime.MinValue;
            if (_sequenceOnAir is not null)
            {
                _sequenceStepIndex++;
                BeginSequenceStep();
                return;
            }
        }
        if (!_playing || _playStartedAt is not { } started) return;
        // The playhead must move at the speed the picture is played at. Counting seconds at 1x was
        // why a replay at 0.5x or 2x drifted away from the frame on screen.
        var rate = SequenceOnAir && _sequenceOnAir is { } sequence && _sequenceStepIndex < sequence.Steps.Count
            ? Math.Clamp(sequence.Steps[_sequenceStepIndex].Speed, 0.1, 2.0)
            : Speed;
        var elapsed = (DateTime.UtcNow - started).TotalSeconds * rate;
        var back = _playStartedBack - Math.Max(0, elapsed);
        // A sequence cut ends at its own out-point: hold or cut, never play on into the next play.
        if (SequenceOnAir && _sequenceOnAir is { } saved && _sequenceStepIndex < saved.Steps.Count)
        {
            var step = saved.Steps[_sequenceStepIndex];
            var stopAt = Math.Clamp(step.MarkOutBack, 0, Math.Max(0, _depth));
            if (back <= stopAt)
            {
                _back = stopAt;
                Pause();
                if (step.HoldSeconds > 0.05) _holdUntil = DateTime.UtcNow.AddSeconds(step.HoldSeconds);
                else
                {
                    _sequenceStepIndex++;
                    BeginSequenceStep();
                }
                return;
            }
        }
        if (back <= 0)
        {
            // The playhead reached the live edge. Hold the last frame rather than wrapping.
            _back = 0;
            Pause();
            return;
        }
        _back = back;
    }

    /// <summary>Forces a fresh snapshot of every camera so a replay opened late reaches the live edge.</summary>
    public bool RefreshBuffer()
    {
        if (!EnsureBuffers()) return false;
        _prepared = true;
        UpdateDepth();
        OpenAll(_back, playing: _playing);
        return true;
    }

    bool EnsureBuffer() => _prepared && _segments.Values.Any(list => list.Count > 0) || SnapshotAndOpen(reset: true);

    /// <summary>Takes one clip snapshot per camera. It is the only expensive step, and it happens on
    /// opening a replay or an explicit refresh, never on a seek.</summary>
    bool EnsureBuffers()
    {
        var any = false;
        foreach (var camera in _cameras)
        {
            try { CameraFeed.Get(camera.Index).Start(); } catch { }
            var segments = CameraFeed.Get(camera.Index).Snapshot();
            _segments[camera.Index] = segments.ToList();
            if (segments.Count > 0) any = true;
        }
        _lastSnapshot = DateTime.UtcNow;
        return any;
    }

    bool SnapshotAndOpen(bool reset)
    {
        if (_cameras.Count == 0) return false;
        if (!EnsureBuffers())
        {
            _prepared = false;
            _depth = 0;
            _back = 0;
            return false;
        }
        if (reset)
        {
            _back = 0;
            _playing = false;
            _playStartedAt = null;
        }
        _prepared = true;
        UpdateDepth();
        OpenAll(_back, playing: _playing);
        return true;
    }

    /// <summary>
    /// Points every camera at the same instant and opens its decoder there. Each camera has its own
    /// recordings, so the instant is resolved against that camera's own segments; a camera with a
    /// shorter window simply holds its oldest frame instead of jumping out of step.
    /// </summary>
    void OpenAll(double secondsBack, bool playing)
    {
        // Frame-accurate seek costs money; measuring it is how the desk proves it stays inside one
        // frame at the wall's full size, instead of promising it.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        foreach (var camera in _cameras)
        {
            var feed = FeedFor(camera.Index);
            var segments = SegmentsFor(camera.Index);
            if (segments.Count == 0)
            {
                feed.Close();
                continue;
            }
            var target = segments[^1].EndsAt.AddSeconds(-Math.Clamp(secondsBack, 0, Math.Max(0, _depth)));
            // The angle's offset is applied here, the one place every seek passes through, so a
            // nudge lines the wall up at every playhead position instead of only the first one.
            if (CameraOffset(camera.Index) is var offsetFrames && offsetFrames != 0)
                target = target.AddSeconds(-offsetFrames / FrameRate);
            var index = -1;
            for (var candidate = 0; candidate < segments.Count; candidate++)
                if (target < segments[candidate].EndsAt) { index = candidate; break; }
            if (index < 0) index = segments.Count - 1;
            var segment = segments[index];
            var offset = Math.Clamp((target - segment.StartedAt).TotalSeconds, 0, Math.Max(0, segment.Seconds - 0.05));
            feed.Open(segment.Path, offset, playing);
        }
        SeekLatencyMs = watch.Elapsed.TotalMilliseconds;
    }

    ReplayFeed FeedFor(int cameraIndex)
    {
        if (_feeds.TryGetValue(cameraIndex, out var feed)) return feed;
        feed = new ReplayFeed(_ui) { Speed = Speed };
        _feeds[cameraIndex] = feed;
        return feed;
    }

    IReadOnlyList<CameraSegment> SegmentsFor(int cameraIndex) =>
        _segments.TryGetValue(cameraIndex, out var list) ? list : [];

    DateTimeOffset? NewestEdge()
    {
        // The playhead is measured from the camera the operator is watching, so the scrubber's
        // length matches the picture in the big view.
        var preferred = SelectedCamera is { } camera ? SegmentsFor(camera.Index) : [];
        if (preferred.Count > 0) return preferred[^1].EndsAt;
        var newest = _segments.Values.Where(list => list.Count > 0).Select(list => list[^1].EndsAt).ToArray();
        return newest.Length == 0 ? null : newest.Max();
    }

    DateTimeOffset? OldestEdge()
    {
        var oldest = _segments.Values.Where(list => list.Count > 0).Select(list => list[0].StartedAt).ToArray();
        return oldest.Length == 0 ? null : oldest.Min();
    }

    public BitmapSource? LiveFrame(int cameraIndex)
    {
        if (cameraIndex < 0) return null;
        try { return CameraFeed.Get(cameraIndex).LastFrame; } catch { return null; }
    }

    /// <summary>A JPEG snapshot for the browser wall, encoded from the same frame the desk sees.</summary>
    public byte[]? FrameJpeg(int cameraIndex, bool replay)
    {
        var frame = replay && _prepared ? FrameFor(cameraIndex) : LiveFrame(cameraIndex);
        if (frame is null) return null;
        // Several wall tiles can ask for the same camera between two captured frames. Reuse the
        // encoded bytes instead of recompressing the same picture for every tile and every client.
        if (_liveJpegCache.TryGetValue(cameraIndex, out var cached) && ReferenceEquals(cached.Frame, frame))
            return cached.Data;
        var data = EncodeJpeg(frame);
        if (data is not null) _liveJpegCache[cameraIndex] = (frame, data);
        return data;
    }

    static byte[]? EncodeJpeg(BitmapSource frame)
    {
        try
        {
            // The wall is a monitor, not the program output. Encoding a full 4K camera for a small
            // tile was the main cost behind the browser wall's lag; 960px keeps the picture sharp
            // while cutting the JPEG work by an order of magnitude on typical capture cards.
            BitmapSource source = frame;
            if (frame.PixelWidth > 960)
            {
                var scale = 960d / frame.PixelWidth;
                var resized = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
                resized.Freeze();
                source = resized;
            }
            using var stream = new MemoryStream();
            var encoder = new JpegBitmapEncoder { QualityLevel = 72 };
            encoder.Frames.Add(BitmapFrame.Create(source));
            encoder.Save(stream);
            return stream.ToArray();
        }
        catch { return null; }
    }

    /// <summary>
    /// Cuts the marked range out of the selected camera's rolling recordings, adds it to the media
    /// library and keeps its rating, tags and clock metadata. Exporting is asynchronous, but every
    /// UI callback returns on the booth's dispatcher.
    /// </summary>
    public bool SaveMarkedReplay(ReplaySelection selection, string path, Action<bool, string>? completed = null)
    {
        Activate();
        RefreshCameras();
        var cameraIndex = selection.CameraIndex >= 0 ? selection.CameraIndex : SelectedCamera?.Index ?? -1;
        var segments = SegmentsFor(cameraIndex);
        if (segments.Count == 0)
        {
            completed?.Invoke(false, "REPLAY SAVE · that camera has no finished recording yet");
            return false;
        }
        var depth = Math.Min(CameraFeed.ReplayWindowSeconds,
            Math.Max(0, (segments[^1].EndsAt - segments[0].StartedAt).TotalSeconds));
        selection.CameraIndex = cameraIndex;
        selection.Normalize(depth);
        var live = segments[^1].EndsAt;
        var from = live.AddSeconds(-selection.MarkInBack);
        var to = live.AddSeconds(-selection.MarkOutBack);
        if ((to - from).TotalSeconds < 0.1)
        {
            completed?.Invoke(false, "REPLAY SAVE · mark an in-point and an out-point first");
            return false;
        }
        var clock = ReplayBoothHistory.At(from) ?? ClockAtPlayhead;
        selection.GameClock = clock?.GameClock ?? GameEngine.FormatClock(_engine.State.ClockSeconds);
        selection.Period = clock?.Period ?? PeriodDisplay.Format(_engine.State);
        selection.Score = $"{_engine.State.AwayAbbreviation} {_engine.State.AwayScore} – {_engine.State.HomeScore} {_engine.State.HomeAbbreviation}";
        var requested = selection.Copy();
        var name = Path.GetFileName(path);
        Task.Run(() =>
        {
            var ok = CameraFeed.Export(segments, from, to, path, out var error);
            _ui.BeginInvoke(() =>
            {
                if (ok)
                {
                    _session.ImportReplay(path, requested);
                    completed?.Invoke(true, $"REPLAY SAVED · {name} · {requested.Duration:0.0}s · {requested.RatingStars}");
                }
                else completed?.Invoke(false, $"REPLAY NOT SAVED · {error}");
            });
        });
        return true;
    }

    /// <summary>
    /// The saved replays that sit in the media library, newest first. The desk lists them itself, so
    /// the clip list and the playhead are one surface instead of two windows to alt-tab between.
    /// </summary>
    public IReadOnlyList<MediaEntry> SavedReplays => _session.Library
        .Where(entry => !entry.IsCamera && entry.TagList.Any(tag => string.Equals(tag, "REPLAY", StringComparison.OrdinalIgnoreCase)))
        .Reverse()
        .ToList();

    /// <summary>Plays a saved replay through the main media bus, so it can be seen and heard again.</summary>
    public bool PlaySavedReplay(string path)
    {
        var entry = _session.Library.FirstOrDefault(item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return false;
        _session.Play(entry);
        return true;
    }

    public string StateJson(string mode)
    {
        Activate();
        RefreshCameras();
        var selected = SelectedCamera;
        var clock = ClockAtPlayhead;
        var showLabels = string.Equals(mode, "multiview", StringComparison.OrdinalIgnoreCase)
            ? _preferences.MultiviewShowLabels
            : _preferences.ReplayBoothShowLabels;
        var state = new
        {
            ok = true,
            mode,
            cameras = _cameras.Select((camera, index) => new
            {
                index = camera.Index,
                label = camera.Label,
                selected = index == _selected,
                frame = CameraFeed.Get(camera.Index).FrameVersion
            }),
            selected = selected?.Index ?? -1,
            selectedLabel = selected?.Label ?? "",
            depth = Math.Round(_depth, 2),
            back = Math.Round(_back, 2),
            // Frame truth travels to the remote page too: the same frame number, timecode and rate
            // the desk shows, so a phone and the review desk cannot disagree.
            frame = FrameAtPlayhead,
            frameRate = FrameRate,
            readout = PlayheadReadout,
            seekMs = Math.Round(SeekLatencyMs),
            compare = CompareEnabled,
            compareCamera = CompareIndex,
            sequence = _sequenceOnAir?.Name ?? "",
            tally = SequenceTally,
            shallowest = Math.Round(ShallowestDepth, 2),
            playing = _playing,
            hasReplay = HasReplay,
            windowSeconds = Math.Round(Math.Max(1, CameraFeed.ReplayWindowSeconds)),
            showLabels,
            stoppageRunning = StoppageRunning,
            bindings = KeybindStore.Load().Bindings
                .Where(pair => pair.Key.StartsWith("replay.", StringComparison.OrdinalIgnoreCase)
                    || pair.Key.StartsWith("camera.", StringComparison.OrdinalIgnoreCase))
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase),
            gameClock = clock?.GameClock ?? GameEngine.FormatClock(_engine.State.ClockSeconds),
            playClock = clock?.PlayClock ?? $":{Math.Clamp(_engine.State.PlayClockSeconds, 0, 99):00}",
            stoppage = clock?.Stoppage ?? GameEngine.FormatClock(_engine.State.StoppageSeconds),
            hasStoppage = _engine.State.SportId == "soccer" || (clock?.StoppageSeconds ?? 0) > 0,
            period = clock?.Period ?? PeriodDisplay.Format(_engine.State)
        };
        return JsonSerializer.Serialize(state);
    }

    /// <summary>Handles the browser's small command surface. Every command is a UI-thread call.</summary>
    public bool HandleAction(string mode, IReadOnlyDictionary<string, string> form)
    {
        Activate();
        var action = form.TryGetValue("a", out var raw) ? raw.Trim().ToLowerInvariant() : "";
        int Number(string key, int fallback) => int.TryParse(form.TryGetValue(key, out var value) ? value : "", out var parsed) ? parsed : fallback;
        double Decimal(string key, double fallback) => double.TryParse(form.TryGetValue(key, out var value) ? value : "",
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed)
            ? parsed : fallback;
        switch (action)
        {
            case "select":
                if (form.ContainsKey("index")) SelectCamera(Number("index", SelectedCamera?.Index ?? -1));
                else SelectDelta(Number("delta", 0));
                return true;
            case "seek":
                return Seek(Decimal("back", _back));
            case "step":
                return Step(Decimal("delta", 0));
            case "framestep":
                return StepFrames(Number("frames", 1));
            case "field":
                return StepField(Number("delta", 1));
            case "compare":
                if (form.TryGetValue("value", out var compareValue) && compareValue == "0") CompareEnabled = false;
                else CycleCompare(1);
                return true;
            case "sequence":
                var sequenceName = form.TryGetValue("name", out var requestedName) ? requestedName : "";
                var sequence = _sequences.FirstOrDefault(item => string.Equals(item.Name, sequenceName, StringComparison.OrdinalIgnoreCase))
                    ?? _sequences.FirstOrDefault();
                return sequence is not null && StartSequence(sequence);
            case "sequencecancel":
                CancelSequence();
                return true;
            case "play":
                return Play();
            case "pause":
                Pause();
                return true;
            case "toggle":
                TogglePlay();
                return true;
            case "clear":
                ClearSelection();
                return true;
            case "stoppage":
                var stoppage = form.TryGetValue("value", out var stoppageValue) ? stoppageValue : "toggle";
                if (string.Equals(stoppage, "reset", StringComparison.OrdinalIgnoreCase)) ResetStoppage();
                else if (string.Equals(stoppage, "plus30", StringComparison.OrdinalIgnoreCase)) AdjustStoppage(30);
                else if (string.Equals(stoppage, "minus30", StringComparison.OrdinalIgnoreCase)) AdjustStoppage(-30);
                else ToggleStoppage();
                return true;
            case "labels":
                var value = form.TryGetValue("value", out var labelValue) && string.Equals(labelValue, "1", StringComparison.Ordinal);
                if (string.Equals(mode, "multiview", StringComparison.OrdinalIgnoreCase))
                {
                    _preferences.MultiviewShowLabels = value;
                    PreferencesStore.Save(_preferences);
                }
                else ShowLabels = value;
                return true;
            default:
                return false;
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        ReplayLiveReload.Changed -= OnSharedFilesChanged;
        SharedStateChanged = null;
        foreach (var feed in _feeds.Values) feed.Dispose();
        _feeds.Clear();
        _segments.Clear();
    }
}
