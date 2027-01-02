using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NAudio.Wave;
using OpenCvSharp;
using Scoreboard.Core;
using Size = OpenCvSharp.Size;

namespace Scoreboard.Desktop;

/// <summary>One recorded camera clip on disk. Replay scrubs across a rolling list of these. Fps is
/// the rate the clip was actually written at, so a slow replay plays every recorded frame instead
/// of stretching a short clip. AudioPath is the matching sidecar WAV when audio-on-record is on,
/// and Sha256 is the verified digest of the clip file.</summary>
public sealed record CameraSegment(
    string Path,
    DateTimeOffset StartedAt,
    double Seconds,
    double Fps = 15,
    string? AudioPath = null,
    string? Sha256 = null)
{
    public DateTimeOffset EndsAt => StartedAt.AddSeconds(Seconds);
    public bool HasAudio => !string.IsNullOrWhiteSpace(AudioPath) && File.Exists(AudioPath);
}

/// <summary>A capture device as Windows lists it. The index is the one OpenCV/DirectShow opens.</summary>
public sealed record CameraDevice(int Index, string Name)
{
    public string Label => $"{Name}   ·   camera {Index + 1}";
}

/// <summary>
/// Per-camera capture settings. Zero means "use the device's own value", so a camera that has
/// never been configured behaves exactly as it did before. BufferSeconds of zero follows the
/// show-wide replay window.
/// </summary>
public sealed record CameraCaptureSettings
{
    public int Width { get; init; }
    public int Height { get; init; }
    public double FrameRate { get; init; }
    public bool ExposureLock { get; init; }
    public double Exposure { get; init; }
    public bool AudioOnRecord { get; init; }
    public double BufferSeconds { get; init; }
    public bool Reconnect { get; init; } = true;
    public double ClockOffsetSeconds { get; init; }
    /// <summary>Writes a second, video-only copy of every clip to <see cref="MirrorFolder"/>.</summary>
    public bool MirrorRecording { get; init; }
    public string MirrorFolder { get; init; } = "";

    public static CameraCaptureSettings Default { get; } = new();

    /// <summary>Clamps bad values into something a capture device can accept.</summary>
    public CameraCaptureSettings Normalized()
    {
        var width = Width <= 0 ? 0 : Math.Clamp(Width, 160, 7680);
        var height = Height <= 0 ? 0 : Math.Clamp(Height, 120, 4320);
        if (width == 0 || height == 0) { width = 0; height = 0; }
        var fps = FrameRate <= 0 || !double.IsFinite(FrameRate) ? 0 : Math.Clamp(FrameRate, 1, 240);
        var exposure = double.IsFinite(Exposure) ? Math.Clamp(Exposure, -13, 13) : 0;
        var buffer = BufferSeconds <= 0 || !double.IsFinite(BufferSeconds) ? 0 : Math.Clamp(BufferSeconds, 5, 3600);
        var offset = double.IsFinite(ClockOffsetSeconds) ? Math.Clamp(ClockOffsetSeconds, -3600, 3600) : 0;
        var mirrorFolder = (MirrorFolder ?? "").Trim();
        if (MirrorRecording && mirrorFolder.Length == 0)
            mirrorFolder = AppPaths.Combine("CameraClipsBackup");
        return this with
        {
            Width = width, Height = height, FrameRate = fps,
            Exposure = exposure, BufferSeconds = buffer, ClockOffsetSeconds = offset,
            MirrorFolder = mirrorFolder
        };
    }

    /// <summary>True when a change needs the capture device reopened.</summary>
    public bool NeedsReopen(CameraCaptureSettings other) =>
        Width != other.Width || Height != other.Height || Math.Abs(FrameRate - other.FrameRate) > 0.001
        || ExposureLock != other.ExposureLock || Math.Abs(Exposure - other.Exposure) > 0.001
        || Reconnect != other.Reconnect;

    public string Summary => Width > 0 && Height > 0
        ? $"{Width}×{Height}" + (FrameRate > 0 ? $" @ {FrameRate:0.#} fps" : "")
        : FrameRate > 0 ? $"Native @ {FrameRate:0.#} fps" : "Device default";
}

/// <summary>Stores per-camera settings in a versioned, atomically replaced JSON file.</summary>
public static class CameraCaptureSettingsStore
{
    const int CurrentVersion = 1;
    static readonly object Gate = new();
    static Dictionary<int, CameraCaptureSettings>? _cache;

    static string FilePath => AppPaths.Combine("camera-settings.json");

    public static CameraCaptureSettings For(int index)
    {
        lock (Gate)
        {
            Load();
            var key = Math.Max(0, index);
            return _cache!.TryGetValue(key, out var settings)
                ? settings.Normalized()
                : CameraCaptureSettings.Default;
        }
    }

    public static IReadOnlyDictionary<int, CameraCaptureSettings> All()
    {
        lock (Gate)
        {
            Load();
            return _cache!.ToDictionary(pair => pair.Key, pair => pair.Value.Normalized());
        }
    }

    public static void Save(int index, CameraCaptureSettings settings)
    {
        lock (Gate)
        {
            Load();
            var key = Math.Max(0, index);
            _cache![key] = settings.Normalized();
            Write();
        }
    }

    public static void Reload()
    {
        lock (Gate) _cache = null;
    }

    static void Load()
    {
        if (_cache is not null) return;
        _cache = [];
        try
        {
            if (!File.Exists(FilePath)) return;
            var document = JsonSerializer.Deserialize<Document>(File.ReadAllText(FilePath));
            if (document?.Cameras is null) return;
            foreach (var pair in document.Cameras)
                _cache[Math.Max(0, pair.Key)] = (pair.Value ?? CameraCaptureSettings.Default).Normalized();
        }
        catch { _cache = []; }
    }

    static void Write()
    {
        try
        {
            var path = FilePath;
            var folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
            var document = new Document { Version = CurrentVersion, Cameras = new(_cache ?? []) };
            var json = JsonSerializer.Serialize(document, new JsonSerializerOptions { WriteIndented = true });
            var temp = path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, path, true);
        }
        catch { }
    }

    sealed class Document
    {
        public int Version { get; set; } = CurrentVersion;
        public Dictionary<int, CameraCaptureSettings> Cameras { get; set; } = [];
    }
}

/// <summary>The health of one capture angle, written for the desk and the pre-show check.</summary>
public enum CameraCaptureState
{
    Stopped,
    Connecting,
    Live,
    Reconnecting,
    Degraded,
    Failed
}

/// <summary>A plain statement of what one camera is doing, what is wrong, and how much is buffered.</summary>
public sealed record CameraHealth(
    int CameraIndex,
    CameraCaptureState State,
    bool IsLive,
    bool IsDegraded,
    string Message,
    string? Detail,
    DateTimeOffset UpdatedAt,
    double MeasuredFps,
    int Width,
    int Height,
    int ReconnectCount,
    long DroppedFrames,
    long StaleFrames,
    long FramesCaptured,
    bool Recording,
    bool DiskFull,
    double BufferSeconds,
    double DiskFreeBytes,
    CameraCaptureSettings Settings,
    DateTimeOffset? LastFrameAt)
{
    public bool IsHealthy => State == CameraCaptureState.Live && !IsDegraded;
}

/// <summary>The primary clip folder and optional redundant backup folder for one camera.</summary>
public sealed record CameraRedundantStatus(
    int CameraIndex,
    bool PrimaryRecording,
    string PrimaryFolder,
    bool MirrorEnabled,
    bool MirrorRecording,
    string MirrorFolder,
    string? MirrorError)
{
    public bool MirrorHealthy => MirrorEnabled && MirrorRecording && string.IsNullOrWhiteSpace(MirrorError);

    public string Summary
    {
        get
        {
            if (!MirrorEnabled) return PrimaryRecording ? $"primary recording to {PrimaryFolder}" : "backup recording off";
            if (!string.IsNullOrWhiteSpace(MirrorError)) return $"backup error · {MirrorError}";
            if (MirrorRecording) return $"primary + backup recording to {MirrorFolder}";
            return PrimaryRecording ? $"primary recording · backup ready ({MirrorFolder})" : $"backup folder {MirrorFolder}";
        }
    }
}

/// <summary>
/// A live camera feed, shared by every scorebug video element watching it. Frames are captured on
/// a background thread and handed to the UI already frozen, so a 1080p preview never fights the
/// dispatcher. While the feed runs it records short clips to disk; <see cref="Snapshot"/> hands back
/// the last couple of minutes, which is what Replay scrubs through and what a saved replay is cut from.
/// </summary>
public sealed class CameraFeed : IDisposable, ILiveSource
{
    // One capture per device index: opening the same webcam twice fails on most drivers, and two
    // scorebug elements showing the camera should share the one feed.
    static readonly Dictionary<int, CameraFeed> Feeds = [];
    static readonly object FeedsGate = new();

    // One capture clock shared by every angle, so clips from different cameras line up on replay.
    static readonly DateTimeOffset ClockOrigin = DateTimeOffset.UtcNow;
    static readonly System.Diagnostics.Stopwatch ClockWatch = System.Diagnostics.Stopwatch.StartNew();

    // The capture device's own default resolution and its own frame rate are used on purpose:
    // forcing a size on a webcam that cannot do it makes the scorebug look frozen. The capture loop
    // never sleeps for a target rate, so every frame the camera delivers is shown and recorded; the
    // rate is measured from the frames that arrive and written into the clip, so a replay plays at
    // real speed and a slow replay has the camera's own frames to work with.
    const double FallbackFramesPerSecond = 15;
    static readonly TimeSpan SegmentLength = TimeSpan.FromSeconds(120);
    const long MinFreeBytes = 128L * 1024 * 1024;

    /// <summary>The replay window in Preferences defaults to two minutes.</summary>
    public const double DefaultReplaySeconds = 120;

    /// <summary>How far back Replay can reach, in seconds. Driven by the saved preference.</summary>
    public static double ReplayWindowSeconds { get; set; } = DefaultReplaySeconds;

    /// <summary>Raised on the UI dispatcher when any camera's health or recording state changes.</summary>
    public static event Action<CameraHealth>? AnyHealthChanged;

    readonly int _index;
    readonly Dispatcher _dispatcher;
    readonly object _gate = new();
    readonly object _healthGate = new();
    Thread? _thread;
    volatile bool _wanted;
    volatile bool _framePending;
    long _frameVersion;
    VideoWriter? _writer;
    VideoWriter? _mirrorWriter;
    string? _mirrorPath;
    volatile bool _mirrorWriting;
    volatile string? _mirrorError;
    string? _segmentPath;
    DateTimeOffset _segmentStarted;
    volatile bool _recordingFailed;
    volatile bool _diskFull;
    volatile bool _recording;
    volatile bool _audioUnavailable;
    volatile string? _error;
    volatile string? _recordingStoppedReason;
    CameraAudioRecorder? _audio;
    long _diskCheckFrame;
    DateTime _diskCheckedAt = DateTime.MinValue;
    // Clips that have been closed and can be read back. Newest last. A replay scrubs across these.
    readonly List<CameraSegment> _segments = [];
    // The rate the current clip is written at. It follows the frames the device really delivers, and
    // a clip is closed when the measured rate moves far enough to matter, so every clip on disk
    // plays back at the speed it was recorded.
    double _recordFps = FallbackFramesPerSecond;
    volatile int _frameWidth;
    volatile int _frameHeight;
    volatile int _reconnectCount;
    long _framesCaptured;
    long _droppedFrames;
    long _staleFrames;
    long _lastFrameTicks;
    long _lastFrameSignature;
    double _measuredFps;
    volatile CameraCaptureSettings _settings;
    CameraCaptureState _captureState = CameraCaptureState.Stopped;
    string _captureMessage = "";
    string? _captureDetail;
    bool _captureDegraded;
    CameraHealth _health;
    volatile string? _lastStatusKey;

    CameraFeed(int index, Dispatcher dispatcher)
    {
        _index = index;
        _dispatcher = dispatcher;
        _settings = CameraCaptureSettingsStore.For(index);
        _captureMessage = $"Camera {_index + 1} stopped";
        _health = BuildHealth();
    }

    static DateTimeOffset CaptureNow => ClockOrigin.Add(ClockWatch.Elapsed);

    public static CameraFeed Get(int index)
    {
        var key = Math.Max(0, index);
        lock (FeedsGate)
        {
            if (Feeds.TryGetValue(key, out var existing)) return existing;
            var feed = new CameraFeed(key, Dispatcher.CurrentDispatcher);
            Feeds[key] = feed;
            return feed;
        }
    }

    /// <summary>Raised on the UI dispatcher for every captured frame.</summary>
    public event Action<BitmapSource>? FrameReady;

    /// <summary>Raised on the UI dispatcher for every health change, for the desk and pre-show check.</summary>
    public event Action<CameraHealth>? HealthChanged;

    /// <summary>Raised on the UI dispatcher with a plain status line for the desk.</summary>
    public event Action<string>? Status;

    /// <summary>The last capture error, shown in the dock instead of a silent black box.</summary>
    public string? Error => _error;

    /// <summary>The newest frozen picture, shared with the Replay Booth and its browser wall.</summary>
    public BitmapSource? LastFrame { get; private set; }

    /// <summary>Increases with every published frame. The browser wall uses it as the image cache
    /// key, so selecting a camera does not make every tile download a fresh JPEG.</summary>
    public long FrameVersion => Interlocked.Read(ref _frameVersion);

    public bool IsLive => _wanted;

    /// <summary>Which capture device this feed opens.</summary>
    public int CameraIndex => _index;

    /// <summary>Test mode for the screenshot tool: one synthetic camera that never opens real hardware.</summary>
    public static bool SyntheticSource =>
        Environment.GetEnvironmentVariable("SCOREPLUS_SYNTHETIC_CAMERA") == "1";

    public bool CanRecord => !_recordingFailed && !_diskFull && _recording;

    /// <summary>Per-camera settings currently in force.</summary>
    public CameraCaptureSettings Settings => _settings;

    /// <summary>Current health, including a plain statement of any degradation.</summary>
    public CameraHealth Health
    {
        get { lock (_healthGate) return _health; }
    }

    /// <summary>The buffer length this camera keeps, from its own setting or the show-wide window.</summary>
    public double BufferSeconds => ResolveBufferSeconds(_settings);

    public string? RecordingStoppedReason => _recordingStoppedReason;

    static string PrimaryClipFolder => AppPaths.Combine("CameraClips");

    static string ResolveMirrorFolder(CameraCaptureSettings settings)
    {
        var folder = (settings.MirrorFolder ?? "").Trim();
        return folder.Length > 0 ? folder : AppPaths.Combine("CameraClipsBackup");
    }

    /// <summary>Current primary and backup recording state for this camera.</summary>
    public CameraRedundantStatus RedundantStatus
    {
        get
        {
            var settings = _settings;
            lock (_gate)
            {
                var primary = _recording && !_recordingFailed && !_diskFull;
                return new CameraRedundantStatus(_index, primary, PrimaryClipFolder,
                    settings.MirrorRecording, _mirrorWriting, ResolveMirrorFolder(settings), _mirrorError);
            }
        }
    }

    /// <summary>Backup status for one camera even when its feed has not been opened yet.</summary>
    public static CameraRedundantStatus RedundantStatusFor(int index)
    {
        var key = Math.Max(0, index);
        lock (FeedsGate)
            if (Feeds.TryGetValue(key, out var feed)) return feed.RedundantStatus;
        var settings = CameraCaptureSettingsStore.For(key);
        return new CameraRedundantStatus(key, false, PrimaryClipFolder,
            settings.MirrorRecording, false, ResolveMirrorFolder(settings), null);
    }

    /// <summary>Capture time of the newest frame, or null when the camera is not live.</summary>
    public static DateTimeOffset? CaptureTimeAt(int index)
    {
        var key = Math.Max(0, index);
        CameraFeed? feed = null;
        lock (FeedsGate) Feeds.TryGetValue(key, out feed);
        if (feed is null || !feed._wanted) return null;
        CameraCaptureState state;
        lock (feed._healthGate) state = feed._captureState;
        if (state is not (CameraCaptureState.Live or CameraCaptureState.Degraded)) return null;
        var ticks = Interlocked.Read(ref feed._lastFrameTicks);
        return ticks > 0 ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
    }

    /// <summary>Age in milliseconds of the newest captured frame, or null when the camera is not live.</summary>
    public static double? CaptureAgeMs(int index)
    {
        var key = Math.Max(0, index);
        CameraFeed? feed = null;
        lock (FeedsGate) Feeds.TryGetValue(key, out feed);
        if (feed is null || !feed._wanted) return null;
        CameraCaptureState state;
        lock (feed._healthGate) state = feed._captureState;
        if (state is not (CameraCaptureState.Live or CameraCaptureState.Degraded)) return null;
        var ticks = Interlocked.Read(ref feed._lastFrameTicks);
        if (ticks <= 0) return null;
        var age = (CaptureNow.UtcTicks - ticks) / (double)TimeSpan.TicksPerMillisecond;
        return double.IsFinite(age) && age >= 0 ? age : 0;
    }

    static double ResolveBufferSeconds(CameraCaptureSettings settings) =>
        settings.BufferSeconds > 0 ? settings.BufferSeconds : Math.Max(1, ReplayWindowSeconds);

    /// <summary>Updates settings, persists them, and restarts capture only if the device must reopen.</summary>
    public void Configure(CameraCaptureSettings settings, bool persist = true)
    {
        var normalized = settings.Normalized();
        var previous = _settings;
        _settings = normalized;
        if (persist) CameraCaptureSettingsStore.Save(_index, normalized);
        if (_wanted && previous.NeedsReopen(normalized))
        {
            Stop();
            Start();
        }
        else
        {
            // Audio-on-record and backup recording affect the next clip; close the current one so
            // the setting applies without bouncing the camera or losing the frames already buffered.
            var mirrorChanged = previous.MirrorRecording != normalized.MirrorRecording
                || !string.Equals(ResolveMirrorFolder(previous), ResolveMirrorFolder(normalized), StringComparison.OrdinalIgnoreCase);
            if (_wanted && (previous.AudioOnRecord != normalized.AudioOnRecord || mirrorChanged))
            {
                lock (_gate)
                {
                    CloseWriter();
                    if (!normalized.MirrorRecording) _mirrorError = null;
                }
            }
            else if (!normalized.MirrorRecording)
            {
                lock (_gate) _mirrorError = null;
            }
            RefreshHealth();
        }
    }

    /// <summary>Health of every feed created this session, for the desk and pre-show check.</summary>
    public static IReadOnlyList<CameraHealth> HealthSnapshot()
    {
        lock (FeedsGate) return Feeds.Values.Select(feed => feed.Health).ToArray();
    }

    /// <summary>Health of one camera even when its feed has not been opened yet.</summary>
    public static CameraHealth HealthFor(int index)
    {
        var key = Math.Max(0, index);
        lock (FeedsGate)
            if (Feeds.TryGetValue(key, out var feed)) return feed.Health;
        return new CameraHealth(key, CameraCaptureState.Stopped, false, false,
            $"Camera {key + 1} not started", null, CaptureNow, 0, 0, 0, 0, 0, 0, 0,
            false, false, ResolveBufferSeconds(CameraCaptureSettingsStore.For(key)),
            FreeDiskBytes(), CameraCaptureSettingsStore.For(key), null);
    }

    public void Start()
    {
        if (_wanted) return;
        _wanted = true;
        _error = null;
        _recordingFailed = false;
        _diskFull = false;
        _recordingStoppedReason = null;
        _audioUnavailable = false;
        _mirrorWriting = false;
        _mirrorError = null;
        _reconnectCount = 0;
        Interlocked.Exchange(ref _droppedFrames, 0);
        Interlocked.Exchange(ref _staleFrames, 0);
        Interlocked.Exchange(ref _lastFrameTicks, 0);
        _lastFrameSignature = 0;
        SetCaptureHealth(CameraCaptureState.Connecting, $"Camera {_index + 1} connecting…", null, false);
        _thread = new Thread(CaptureLoop) { IsBackground = true, Name = $"Camera {_index + 1}" };
        _thread.Start();
    }

    public void Stop()
    {
        _wanted = false;
        var thread = _thread;
        _thread = null;
        try { thread?.Join(1500); } catch { }
        lock (_gate) CloseWriter(keepSegment: true);
        _mirrorError = null;
        SetCaptureHealth(CameraCaptureState.Stopped, $"Camera {_index + 1} stopped", null, false);
    }

    /// <summary>
    /// Hands back the clips recorded so far, newest last, covering this camera's buffer window. The
    /// clip being written is closed first: it has to be finalised before anything can read it back,
    /// and the feed opens a fresh segment on its next frame. Empty means nothing was recorded.
    /// </summary>
    public IReadOnlyList<CameraSegment> Snapshot()
    {
        lock (_gate)
        {
            CloseWriter();
            if (_segments.Count == 0) return [];
            var newest = _segments[^1].EndsAt;
            var earliest = newest.AddSeconds(-BufferSeconds);
            return _segments.Where(segment => segment.EndsAt > earliest && File.Exists(segment.Path)).ToArray();
        }
    }

    void CloseWriter(bool keepSegment = true)
    {
        var path = _segmentPath;
        var started = _segmentStarted;
        var seconds = (CaptureNow - started).TotalSeconds;
        var audio = _audio;
        _audio = null;
        var writer = _writer;
        _writer = null;
        var mirrorWriter = _mirrorWriter;
        _mirrorWriter = null;
        var mirrorPath = _mirrorPath;
        _mirrorPath = null;
        _mirrorWriting = false;
        _segmentPath = null;
        _recording = false;
        string? audioPath = null;
        try { audioPath = audio?.Stop(); } catch { }
        try { writer?.Release(); } catch { }
        try { writer?.Dispose(); } catch { }
        try { mirrorWriter?.Release(); } catch { }
        try { mirrorWriter?.Dispose(); } catch { }
        // A clip shorter than half a second is not a replay; a finished one joins the buffer.
        if (keepSegment && path is not null && seconds >= 0.5 && File.Exists(path))
        {
            var alignedStart = started + TimeSpan.FromSeconds(_settings.ClockOffsetSeconds);
            var segment = new CameraSegment(path, alignedStart, seconds, _recordFps, audioPath, null);
            _segments.Add(segment);
            QueueDigest(segment);
        }
        else if (!keepSegment && path is not null)
        {
            try { File.Delete(path); } catch { }
            if (!string.IsNullOrWhiteSpace(audioPath)) try { File.Delete(audioPath); } catch { }
            if (!string.IsNullOrWhiteSpace(mirrorPath)) try { File.Delete(mirrorPath); } catch { }
        }
        PruneSegments();
    }

    void QueueDigest(CameraSegment segment)
    {
        _ = Task.Run(() =>
        {
            try
            {
                var hash = ComputeSha256(segment.Path);
                lock (_gate)
                {
                    var index = _segments.IndexOf(segment);
                    if (index >= 0) _segments[index] = segment with { Sha256 = hash };
                }
            }
            catch { }
        });
    }

    /// <summary>Keeps the replay window bounded: old clips beyond this camera's buffer are deleted.</summary>
    void PruneSegments()
    {
        var buffer = BufferSeconds + 20;
        while (_segments.Count > 1 && _segments[^1].EndsAt - _segments[0].EndsAt > TimeSpan.FromSeconds(buffer))
        {
            var oldest = _segments[0];
            _segments.RemoveAt(0);
            try { File.Delete(oldest.Path); } catch { }
            if (!string.IsNullOrWhiteSpace(oldest.AudioPath)) try { File.Delete(oldest.AudioPath); } catch { }
        }
    }

    /// <summary>SHA-256 of a file, used for clip and export digests.</summary>
    public static string ComputeSha256(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(stream));
    }

    /// <summary>Reads a clip back and checks its digest, so a damaged buffer clip is reported.</summary>
    public static bool VerifySegment(CameraSegment segment, out string? error)
    {
        error = null;
        if (!File.Exists(segment.Path)) { error = $"Missing clip: {Path.GetFileName(segment.Path)}"; return false; }
        try
        {
            if (string.IsNullOrWhiteSpace(segment.Sha256)) return true;
            var actual = ComputeSha256(segment.Path);
            if (!string.Equals(actual, segment.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                error = $"Clip digest mismatch: {Path.GetFileName(segment.Path)}";
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Writes a clip covering [from, to] across the recorded segments. Runs off the UI thread; the
    /// frames are re-encoded, so a two-minute save takes a few seconds rather than being instant.
    /// The output is written to a temp file and moved into place only after a complete encode.
    /// </summary>
    public static bool Export(IReadOnlyList<CameraSegment> segments, DateTimeOffset from, DateTimeOffset to, string outputPath, out string? error)
    {
        error = null;
        VideoWriter? writer = null;
        var tempPath = "";
        var exportedAudio = false;
        try
        {
            if (string.IsNullOrWhiteSpace(outputPath)) { error = "No output file was chosen."; return false; }
            var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
            tempPath = Path.Combine(directory ?? "", $".{Path.GetFileNameWithoutExtension(outputPath)}.{Guid.NewGuid():N}.tmp{Path.GetExtension(outputPath)}");
            foreach (var segment in segments)
            {
                if (segment.EndsAt <= from || segment.StartedAt >= to) continue;
                if (!File.Exists(segment.Path)) continue;
                using var capture = new VideoCapture(segment.Path);
                if (!capture.IsOpened()) continue;
                using var frame = new Mat();
                // Each clip carries the rate it was written at. Using one fixed rate made a camera
                // recorded at 30 fps play its export at half speed.
                var fps = Math.Max(1, (int)Math.Round(segment.Fps > 1 ? segment.Fps : FallbackFramesPerSecond));
                var startOffset = Math.Max(0, (from - segment.StartedAt).TotalSeconds);
                var endOffset = Math.Min(segment.Seconds, (to - segment.StartedAt).TotalSeconds);
                var firstFrame = (int)Math.Round(startOffset * fps);
                var lastFrame = (int)Math.Round(endOffset * fps);
                if (lastFrame <= firstFrame) continue;
                capture.Set(VideoCaptureProperties.PosFrames, firstFrame);
                for (var index = firstFrame; index < lastFrame; index++)
                {
                    if (!capture.Read(frame) || frame.Empty()) break;
                    if (writer is null)
                    {
                        writer = new VideoWriter(tempPath, FourCC.MJPG, segment.Fps > 1 ? segment.Fps : FallbackFramesPerSecond,
                            new Size(Math.Max(2, frame.Width), Math.Max(2, frame.Height)));
                        if (!writer.IsOpened()) { error = "The clip file could not be written."; return false; }
                    }
                    writer.Write(frame);
                }
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            try { writer?.Release(); } catch { }
            try { writer?.Dispose(); } catch { }
        }
        if (writer is null)
        {
            error = "There was nothing recorded in that range.";
            try { if (!string.IsNullOrWhiteSpace(tempPath) && File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            return false;
        }
        try
        {
            File.Move(tempPath, outputPath, true);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            return false;
        }
        // When the segments carry an audio sidecar, export the matching track beside the clip
        // with the same time range. A failure to write audio must not discard a good picture.
        try
        {
            exportedAudio = ExportAudio(segments, from, to, Path.ChangeExtension(outputPath, ".wav"));
        }
        catch { exportedAudio = false; }
        _ = exportedAudio;
        return true;
    }

    static bool ExportAudio(IReadOnlyList<CameraSegment> segments, DateTimeOffset from, DateTimeOffset to, string outputPath)
    {
        var sources = segments
            .Where(segment => segment.EndsAt > from && segment.StartedAt < to && segment.HasAudio)
            .OrderBy(segment => segment.StartedAt)
            .ToList();
        if (sources.Count == 0) return false;
        var temp = outputPath + ".tmp";
        try
        {
            using (var writer = new WaveFileWriter(temp, new WaveFormat(48000, 16, 1)))
            {
                foreach (var segment in sources)
                {
                    using var reader = new WaveFileReader(segment.AudioPath!);
                    // The recorder writes 48 kHz 16-bit mono. Skip a sidecar with any other shape
                    // rather than writing bytes the WAV header cannot describe.
                    if (reader.WaveFormat.SampleRate != 48000
                        || reader.WaveFormat.Channels != 1
                        || reader.WaveFormat.BitsPerSample != 16) continue;
                    var start = Math.Max(0, (from - segment.StartedAt).TotalSeconds);
                    var end = Math.Min(segment.Seconds, (to - segment.StartedAt).TotalSeconds);
                    var bytesPerSecond = Math.Max(1, reader.WaveFormat.AverageBytesPerSecond);
                    var block = Math.Max(1, reader.WaveFormat.BlockAlign);
                    var startBytes = (long)(start * bytesPerSecond);
                    startBytes -= startBytes % block;
                    var lengthBytes = (long)((end - start) * bytesPerSecond);
                    lengthBytes -= lengthBytes % block;
                    if (lengthBytes <= 0) continue;
                    if (startBytes > 0) reader.Position = Math.Min(startBytes, reader.Length);
                    var buffer = new byte[64 * 1024];
                    var remaining = lengthBytes;
                    while (remaining > 0)
                    {
                        var read = reader.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                        if (read <= 0) break;
                        writer.Write(buffer, 0, read);
                        remaining -= read;
                    }
                }
            }
            if (new FileInfo(temp).Length <= 44) { try { File.Delete(temp); } catch { } return false; }
            File.Move(temp, outputPath, true);
            return true;
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            return false;
        }
    }

    /// <summary>
    /// The capture devices that can actually be opened, for the camera routing menu. Probed once
    /// and cached: opening a camera is slow, and a menu must not do it every time.
    /// </summary>
    public static IReadOnlyList<int> AvailableCameras()
    {
        if (AvailableCamerasCache is { } cached) return cached;
        var found = new List<int>();
        for (var index = 0; index < 6; index++)
        {
            VideoCapture? capture = null;
            try
            {
                capture = Open(index);
                if (capture is { } opened && opened.IsOpened()) found.Add(index);
            }
            catch { }
            finally { try { capture?.Release(); } catch { } try { capture?.Dispose(); } catch { } }
        }
        AvailableCamerasCache = found;
        return found;
    }

    static IReadOnlyList<int>? AvailableCamerasCache;

    static IReadOnlyList<CameraDevice>? _namedDevices;

    /// <summary>Drops the cached camera list, for a pre-show check after devices are plugged in.</summary>
    public static void RefreshDevices()
    {
        AvailableCamerasCache = null;
        _namedDevices = null;
        CameraCaptureSettingsStore.Reload();
    }

    /// <summary>The Windows name of one capture device, for a camera item that has no name of its own.</summary>
    public static string CameraName(int index) =>
        NamedDevices().FirstOrDefault(device => device.Index == index)?.Name ?? $"Camera {index + 1}";

    /// <summary>
    /// Every capture device Windows knows, with its real name ("ICSprIng Camera"), in the same
    /// order DirectShow hands them out — which is the order the device index opens.
    /// </summary>
    public static IReadOnlyList<CameraDevice> NamedDevices()
    {
        if (SyntheticSource) return [new CameraDevice(0, "ScorePlus Test Camera")];
        if (_namedDevices is { } cached) return cached;
        List<CameraDevice> devices = [];
        try { devices = EnumerateVideoInputs().Select((name, index) => new CameraDevice(index, name)).ToList(); }
        catch { devices = []; }
        if (devices.Count == 0)
        {
            // Enumeration is unavailable here; fall back to the devices that actually open, so the
            // menu is never empty, and call them by number.
            devices = AvailableCameras().Select(index => new CameraDevice(index, $"Camera {index + 1}")).ToList();
        }
        _namedDevices = devices;
        return devices;
    }

    // DirectShow's device enumerator: the same one OpenCV uses, which is why its order and the
    // device index line up. Only the friendly name is read from each moniker.
    [ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ICreateDevEnum
    {
        [PreserveSig] int CreateClassEnumerator(ref Guid deviceClass, out IEnumMoniker? enumMoniker, int flags);
    }

    [ComImport, Guid("62BE5D10-60EB-11D0-BD3B-00A0C911CE86")]
    class SystemDeviceEnum
    {
    }

    [ComImport, Guid("55272A00-42CB-11CE-8135-00AA004BB851"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyBag
    {
        [PreserveSig] int Read([MarshalAs(UnmanagedType.LPWStr)] string propertyName, out object? value, IntPtr errorLog);
    }

    static List<string> EnumerateVideoInputs()
    {
        var names = new List<string>();
        var category = new Guid("860BB310-5D01-11D0-BD3B-00A0C911CE86");
        ICreateDevEnum? deviceEnumerator = null;
        try
        {
            deviceEnumerator = (ICreateDevEnum)new SystemDeviceEnum();
            // S_FALSE (1) means the category exists but holds nothing.
            if (deviceEnumerator.CreateClassEnumerator(ref category, out var monikers, 0) != 0 || monikers is null) return names;
            try
            {
                var buffer = new IMoniker[1];
                while (monikers.Next(1, buffer, IntPtr.Zero) == 0)
                {
                    var moniker = buffer[0];
                    object? bag = null;
                    try
                    {
                        var bagId = typeof(IPropertyBag).GUID;
                        moniker.BindToStorage(null!, null!, ref bagId, out bag);
                        var name = bag is IPropertyBag properties && properties.Read("FriendlyName", out var value, IntPtr.Zero) >= 0
                            ? value as string
                            : null;
                        names.Add(string.IsNullOrWhiteSpace(name) ? $"Camera {names.Count + 1}" : name.Trim());
                    }
                    catch { names.Add($"Camera {names.Count + 1}"); }
                    finally
                    {
                        if (bag is not null) Marshal.ReleaseComObject(bag);
                        if (moniker is not null) Marshal.ReleaseComObject(moniker);
                    }
                }
            }
            finally { Marshal.ReleaseComObject(monikers); }
        }
        finally
        {
            if (deviceEnumerator is not null) Marshal.ReleaseComObject(deviceEnumerator);
        }
        return names;
    }

    void CaptureLoop()
    {
        if (SyntheticSource) { RunSyntheticCapture(); return; }
        VideoCapture? capture = null;
        var attempts = 0;
        try
        {
            while (_wanted)
            {
                var settings = _settings;
                capture = Open(_index, settings, out var openError);
                if (capture is null || !capture.IsOpened())
                {
                    try { capture?.Release(); capture?.Dispose(); } catch { }
                    capture = null;
                    _error = openError ?? $"Camera {_index + 1} is not available.";
                    if (!settings.Reconnect)
                    {
                        SetCaptureHealth(CameraCaptureState.Failed, $"Camera {_index + 1} unavailable — {_error}", _error, true);
                        return;
                    }
                    attempts++;
                    SetCaptureHealth(CameraCaptureState.Reconnecting,
                        $"Camera {_index + 1} unavailable — retrying (attempt {attempts})", _error, true);
                    SleepInterruptible(Backoff(attempts));
                    continue;
                }

                attempts = 0;
                _frameWidth = Math.Max(2, (int)Math.Round((double)capture.FrameWidth));
                _frameHeight = Math.Max(2, (int)Math.Round((double)capture.FrameHeight));
                var measured = capture.Fps;
                if (!double.IsFinite(measured) || measured < 1 || measured > 240)
                    measured = settings.FrameRate > 0 ? settings.FrameRate : FallbackFramesPerSecond;
                _recordFps = measured;
                lock (_healthGate) _measuredFps = measured;
                var degraded = new List<string>();
                if (settings.Width > 0 && settings.Height > 0
                    && (Math.Abs(_frameWidth - settings.Width) > 2 || Math.Abs(_frameHeight - settings.Height) > 2))
                    degraded.Add($"asked {settings.Width}×{settings.Height}, got {_frameWidth}×{_frameHeight}");
                if (settings.FrameRate > 0 && Math.Abs(measured - settings.FrameRate) > 1.5)
                    degraded.Add($"asked {settings.FrameRate:0.#} fps, got {measured:0.#}");
                _error = null;
                var detail = degraded.Count > 0 ? string.Join("; ", degraded) : null;
                SetCaptureHealth(degraded.Count > 0 ? CameraCaptureState.Degraded : CameraCaptureState.Live,
                    degraded.Count > 0 ? $"Camera {_index + 1} degraded — {detail}" : $"Camera {_index + 1} live",
                    detail, degraded.Count > 0);

                using var frame = new Mat();
                // The device paces this loop: Read blocks until it has the next frame. There is no sleep
                // and no target rate, so a 60 fps camera is captured and recorded at 60 fps instead of
                // being cut to 15 and then looking choppy when a replay slows it down.
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var frames = 0;
                var failures = 0;
                var failureStarted = System.Diagnostics.Stopwatch.StartNew();
                // A driver can hand back buffered frames from before a drop. Skip the first few frames
                // after a reconnect, and any frame identical to the last one before the signal went,
                // so stale pictures never enter the replay buffer.
                var skipAfterReconnect = _reconnectCount > 0 ? 3 : 0;
                var staleSkipped = 0;
                var lastSignature = _lastFrameSignature;
                while (_wanted)
                {
                    if (!capture.Read(frame) || frame.Empty())
                    {
                        failures++;
                        if (failures >= 5 || failureStarted.ElapsedMilliseconds > 1000)
                        {
                            _error = $"Camera {_index + 1} lost signal — reconnecting.";
                            SetCaptureHealth(CameraCaptureState.Reconnecting,
                                $"Camera {_index + 1} degraded — reconnecting after signal loss", _error, true);
                            break;
                        }
                        Thread.Sleep(20);
                        continue;
                    }
                    failures = 0;
                    failureStarted.Restart();
                    if (skipAfterReconnect > 0)
                    {
                        skipAfterReconnect--;
                        Interlocked.Increment(ref _staleFrames);
                        continue;
                    }
                    var signature = FrameSignature(frame);
                    if (lastSignature != 0 && signature == lastSignature && staleSkipped < 8)
                    {
                        staleSkipped++;
                        Interlocked.Increment(ref _staleFrames);
                        continue;
                    }
                    lastSignature = signature;
                    _lastFrameSignature = signature;
                    frames++;
                    Interlocked.Increment(ref _framesCaptured);
                    var now = CaptureNow;
                    var previousTicks = Interlocked.Read(ref _lastFrameTicks);
                    if (previousTicks > 0)
                    {
                        var gap = TimeSpan.FromTicks(now.UtcTicks - previousTicks).TotalSeconds;
                        var expected = 1.0 / Math.Max(1, _recordFps);
                        if (gap > expected * 2.5)
                            Interlocked.Add(ref _droppedFrames, Math.Max(0, (long)Math.Round(gap / expected) - 1));
                    }
                    Interlocked.Exchange(ref _lastFrameTicks, now.UtcTicks);
                    // A second of real frames sets the rate. When it drifts away from the rate the clip
                    // is being written at, the clip is closed so the next one carries the true rate.
                    if (clock.Elapsed.TotalSeconds >= 1)
                    {
                        var measuredNow = frames / clock.Elapsed.TotalSeconds;
                        clock.Restart();
                        frames = 0;
                        if (measuredNow >= 1)
                        {
                            lock (_healthGate) _measuredFps = measuredNow;
                            if (Math.Abs(measuredNow - _recordFps) > 2.5)
                            {
                                // Close the clip at the rate it was written at, then let the next clip use
                                // the newly measured rate.
                                lock (_gate) CloseWriter();
                                _recordFps = measuredNow;
                            }
                            RefreshHealth();
                        }
                    }
                    RecordFrame(frame);
                    PublishFrame(frame);
                }
                lock (_gate) CloseWriter();
                try { capture.Release(); capture.Dispose(); } catch { }
                capture = null;
                if (!_wanted) break;
                _reconnectCount++;
                SetCaptureHealth(CameraCaptureState.Reconnecting,
                    $"Camera {_index + 1} degraded — reconnecting (attempt {_reconnectCount})", _error, true);
                SleepInterruptible(Backoff(1));
            }
        }
        catch (Exception ex)
        {
            _error = $"Camera {_index + 1}: {ex.Message}";
            SetCaptureHealth(CameraCaptureState.Failed, $"Camera {_index + 1} failed — {ex.Message}", ex.Message, true);
        }
        finally
        {
            lock (_gate) CloseWriter();
            try { capture?.Release(); capture?.Dispose(); } catch { }
            _wanted = false;
            if (_captureState != CameraCaptureState.Failed)
                SetCaptureHealth(CameraCaptureState.Stopped, $"Camera {_index + 1} stopped", null, false);
        }
    }

    void RunSyntheticCapture()
    {
        const int width = 960, height = 540;
        _frameWidth = width;
        _frameHeight = height;
        _recordFps = FallbackFramesPerSecond;
        lock (_healthGate) _measuredFps = _recordFps;
        SetCaptureHealth(CameraCaptureState.Live, $"Camera {_index + 1} live — synthetic test signal", null, false);
        try
        {
            var tick = 0;
            while (_wanted)
            {
                using (var frame = SyntheticFrame(width, height, tick++))
                {
                    var now = CaptureNow;
                    Interlocked.Exchange(ref _lastFrameTicks, now.UtcTicks);
                    Interlocked.Increment(ref _framesCaptured);
                    RecordFrame(frame);
                    PublishFrame(frame);
                }
                SleepInterruptible(1000 / (int)Math.Round(FallbackFramesPerSecond));
            }
        }
        catch (Exception ex)
        {
            _error = $"Camera {_index + 1}: {ex.Message}";
            SetCaptureHealth(CameraCaptureState.Failed, $"Camera {_index + 1} failed — {ex.Message}", ex.Message, true);
        }
        finally
        {
            lock (_gate) CloseWriter();
            _wanted = false;
            if (_captureState != CameraCaptureState.Failed)
                SetCaptureHealth(CameraCaptureState.Stopped, $"Camera {_index + 1} stopped", null, false);
        }
    }

    static Mat SyntheticFrame(int width, int height, int tick)
    {
        var frame = new Mat(height, width, MatType.CV_8UC3, new Scalar(24, 17, 11));
        // BGR palette matching the app's dark theme and team colours.
        var edge = new Scalar(45, 58, 68);
        var orange = new Scalar(58, 107, 242);
        var teal = new Scalar(163, 215, 56);
        var white = new Scalar(240, 245, 250);
        var muted = new Scalar(150, 165, 182);
        Cv2.Rectangle(frame, new OpenCvSharp.Rect(0, 0, width, 64), new Scalar(31, 22, 14), -1);
        Cv2.Line(frame, new OpenCvSharp.Point(0, 64), new OpenCvSharp.Point(width, 64), edge, 1, LineTypes.AntiAlias);
        Cv2.Rectangle(frame, new OpenCvSharp.Rect(0, height - 58, width, 58), new Scalar(31, 22, 14), -1);
        Cv2.Line(frame, new OpenCvSharp.Point(0, height - 58), new OpenCvSharp.Point(width, height - 58), edge, 1, LineTypes.AntiAlias);
        Cv2.Rectangle(frame, new OpenCvSharp.Rect(0, 0, 10, height), orange, -1);
        Cv2.Rectangle(frame, new OpenCvSharp.Rect(width - 10, 0, 10, height), teal, -1);
        for (var x = 80; x < width - 60; x += 80)
            Cv2.Line(frame, new OpenCvSharp.Point(x, 80), new OpenCvSharp.Point(x, height - 76), new Scalar(34, 27, 21), 1);
        for (var y = 100; y < height - 70; y += 80)
            Cv2.Line(frame, new OpenCvSharp.Point(36, y), new OpenCvSharp.Point(width - 36, y), new Scalar(34, 27, 21), 1);
        Cv2.PutText(frame, "SCOREPLUS", new OpenCvSharp.Point(74, 43), HersheyFonts.HersheySimplex, 0.9, white, 2, LineTypes.AntiAlias);
        Cv2.PutText(frame, "LIVE PREVIEW", new OpenCvSharp.Point(width - 220, 42), HersheyFonts.HersheySimplex, 0.62, teal, 2, LineTypes.AntiAlias);
        Cv2.PutText(frame, "CAMERA 1", new OpenCvSharp.Point(80, 245), HersheyFonts.HersheySimplex, 2.2, white, 5, LineTypes.AntiAlias);
        Cv2.PutText(frame, "SYNTHETIC TEST SIGNAL", new OpenCvSharp.Point(84, 305), HersheyFonts.HersheySimplex, 0.85, muted, 2, LineTypes.AntiAlias);
        Cv2.PutText(frame, "NO CAPTURE HARDWARE IN USE", new OpenCvSharp.Point(84, 348), HersheyFonts.HersheySimplex, 0.55, muted, 1, LineTypes.AntiAlias);
        var markerX = 84 + (tick * 11) % Math.Max(1, width - 168);
        Cv2.Line(frame, new OpenCvSharp.Point(84, height - 28), new OpenCvSharp.Point(width - 84, height - 28), new Scalar(52, 44, 36), 3);
        Cv2.Circle(frame, new OpenCvSharp.Point(markerX, height - 28), 7, orange, -1, LineTypes.AntiAlias);
        Cv2.PutText(frame, "960 x 540  /  15 FPS", new OpenCvSharp.Point(84, height - 40), HersheyFonts.HersheySimplex, 0.5, muted, 1, LineTypes.AntiAlias);
        return frame;
    }

    static int Backoff(int attempt)
    {
        var exponent = Math.Clamp(attempt - 1, 0, 5);
        return (int)Math.Min(5000, 250 * (1 << exponent));
    }

    void SleepInterruptible(int milliseconds)
    {
        var remaining = Math.Max(0, milliseconds);
        while (remaining > 0 && _wanted)
        {
            var slice = Math.Min(50, remaining);
            Thread.Sleep(slice);
            remaining -= slice;
        }
    }

    static VideoCapture? Open(int index)
    {
        // DirectShow starts in well under a second, where Media Foundation can take several, and
        // its 15 fps at the camera's native size matches the recorder. Media Foundation is the
        // fallback for drivers that refuse DirectShow.
        try
        {
            var directShow = new VideoCapture(index, VideoCaptureAPIs.DSHOW);
            if (directShow.IsOpened()) return directShow;
            directShow.Dispose();
        }
        catch { }
        try { return new VideoCapture(index); } catch { return null; }
    }

    static VideoCapture? Open(int index, CameraCaptureSettings settings, out string? error)
    {
        error = null;
        var capture = Open(index);
        if (capture is null || !capture.IsOpened())
        {
            try { capture?.Release(); capture?.Dispose(); } catch { }
            error = $"Camera {index + 1} is not available.";
            return null;
        }
        try
        {
            if (settings.Width > 0 && settings.Height > 0)
            {
                capture.Set(VideoCaptureProperties.FrameWidth, settings.Width);
                capture.Set(VideoCaptureProperties.FrameHeight, settings.Height);
            }
            if (settings.FrameRate > 0) capture.Set(VideoCaptureProperties.Fps, settings.FrameRate);
            if (settings.ExposureLock)
            {
                // Drivers differ on whether manual exposure is 0.25 or 0.75; try manual and the
                // requested value, then report what the camera actually delivered if it ignored us.
                try { capture.Set(VideoCaptureProperties.AutoExposure, 0.25); } catch { }
                if (Math.Abs(settings.Exposure) > 0.001)
                    try { capture.Set(VideoCaptureProperties.Exposure, settings.Exposure); } catch { }
            }
        }
        catch { }
        return capture;
    }

    void RecordFrame(Mat frame)
    {
        if (_recordingFailed) return;
        var diskProblem = false;
        var diskMessage = "";
        var openFailed = false;
        var openError = "";
        var resumed = false;
        lock (_gate)
        {
            if (_writer is null)
            {
                if (_diskFull)
                {
                    // Poll the disk twice a second while waiting for space; checking the drive on
                    // every frame would add needless IO to the capture loop.
                    if ((DateTime.UtcNow - _diskCheckedAt).TotalSeconds < 2) return;
                    _diskCheckedAt = DateTime.UtcNow;
                    if (!HasDiskHeadroom(out _)) return;
                    _diskFull = false;
                    _recordingStoppedReason = null;
                    _error = null;
                    resumed = true;
                }
                if (!HasDiskHeadroom(out var free))
                {
                    diskProblem = true;
                    diskMessage = $"Disk almost full ({FormatBytes(free)} free) — recording stopped.";
                }
                else
                {
                    try
                    {
                        var folder = PrimaryClipFolder;
                        Directory.CreateDirectory(folder);
                        PruneFolder(folder, _index);
                        var path = Path.Combine(folder, $"camera-{_index + 1}-{DateTime.Now:yyyyMMdd-HHmmss-fff}.avi");
                        var fps = _recordFps > 1 ? _recordFps : FallbackFramesPerSecond;
                        var frameSize = new Size(Math.Max(2, frame.Width), Math.Max(2, frame.Height));
                        var writer = new VideoWriter(path, FourCC.MJPG, fps, frameSize);
                        if (!writer.IsOpened())
                        {
                            writer.Dispose();
                            openFailed = true;
                            openError = "The camera clip file could not be opened for recording.";
                        }
                        else
                        {
                            _writer = writer;
                            _mirrorWriter = null;
                            _mirrorPath = null;
                            _mirrorWriting = false;
                            _mirrorError = null;
                            _segmentPath = path;
                            _segmentStarted = CaptureNow;
                            _recording = true;
                            _diskCheckFrame = 0;
                            _diskCheckedAt = DateTime.UtcNow;
                            if (_settings.MirrorRecording)
                            {
                                // The backup copy is best effort: never let its folder or writer stop
                                // the primary recording that replay depends on.
                                try
                                {
                                    var primaryFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
                                    var mirrorFolder = ResolveMirrorFolder(_settings);
                                    var mirrorFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(mirrorFolder));
                                    if (string.Equals(primaryFull, mirrorFull, StringComparison.OrdinalIgnoreCase))
                                        throw new InvalidOperationException("the backup folder must be different from the camera clip folder.");
                                    Directory.CreateDirectory(mirrorFolder);
                                    PruneFolder(mirrorFolder, _index);
                                    var mirrorPath = Path.Combine(mirrorFolder, Path.GetFileName(path));
                                    var mirror = new VideoWriter(mirrorPath, FourCC.MJPG, fps, frameSize);
                                    if (!mirror.IsOpened())
                                    {
                                        mirror.Dispose();
                                        _mirrorError = "the backup clip file could not be opened.";
                                    }
                                    else
                                    {
                                        _mirrorWriter = mirror;
                                        _mirrorPath = mirrorPath;
                                        _mirrorWriting = true;
                                    }
                                }
                                catch (Exception ex)
                                {
                                    try { _mirrorWriter?.Dispose(); } catch { }
                                    _mirrorWriter = null;
                                    _mirrorPath = null;
                                    _mirrorWriting = false;
                                    _mirrorError = "backup recording failed: " + ex.Message;
                                }
                            }
                            if (_settings.AudioOnRecord)
                            {
                                var audioPath = Path.ChangeExtension(path, ".wav");
                                var recorder = new CameraAudioRecorder(audioPath);
                                if (recorder.Start()) _audio = recorder;
                                else { _audioUnavailable = true; recorder.Dispose(); }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        openFailed = true;
                        openError = $"Recording could not start: {ex.Message}";
                    }
                }
            }
            if (!diskProblem && !openFailed && _writer is not null)
            {
                try
                {
                    _writer.Write(frame);
                    if (_settings.MirrorRecording && _mirrorWriter is not null)
                    {
                        try { _mirrorWriter.Write(frame); }
                        catch (Exception ex)
                        {
                            // A failed backup copy is reported and closed; the primary clip keeps writing.
                            var failedWriter = _mirrorWriter;
                            var failedPath = _mirrorPath;
                            _mirrorWriter = null;
                            _mirrorPath = null;
                            _mirrorWriting = false;
                            _mirrorError = "backup recording stopped: " + ex.Message;
                            try { failedWriter?.Release(); } catch { }
                            try { failedWriter?.Dispose(); } catch { }
                            if (!string.IsNullOrWhiteSpace(failedPath)) try { File.Delete(failedPath); } catch { }
                        }
                    }
                    _diskCheckFrame++;
                    if ((_diskCheckFrame & 0x7F) == 0 && (DateTime.UtcNow - _diskCheckedAt).TotalSeconds >= 2)
                    {
                        _diskCheckedAt = DateTime.UtcNow;
                        if (!HasDiskHeadroom(out var free))
                        {
                            CloseWriter(keepSegment: true);
                            diskProblem = true;
                            diskMessage = $"Disk almost full ({FormatBytes(free)} free) — recording stopped.";
                        }
                    }
                    // Long shows would otherwise fill the disk with one endless file.
                    if (!diskProblem && _writer is not null && CaptureNow - _segmentStarted > SegmentLength) CloseWriter();
                }
                catch (Exception ex)
                {
                    CloseWriter(keepSegment: false);
                    if (IsDiskFullException(ex) || !HasDiskHeadroom(out var free))
                    {
                        diskProblem = true;
                        diskMessage = $"Disk almost full ({FormatBytes(FreeDiskBytes())} free) — recording stopped.";
                    }
                    else
                    {
                        openFailed = true;
                        openError = $"Recording stopped: {ex.Message}";
                    }
                }
            }
        }
        if (diskProblem)
        {
            _diskFull = true;
            _recordingStoppedReason = diskMessage;
            _error = diskMessage;
            RefreshHealth();
            NotifyStatus($"Camera {_index + 1}: {diskMessage}");
        }
        else if (openFailed)
        {
            _recordingFailed = true;
            _error = openError;
            RefreshHealth();
            NotifyStatus($"Camera {_index + 1}: {openError}");
        }
        else if (resumed)
        {
            RefreshHealth();
            NotifyStatus($"Camera {_index + 1}: recording resumed.");
        }
    }

    static bool IsDiskFullException(Exception ex)
    {
        const int ErrorDiskFull = 0x70;
        const int ErrorHandleDiskFull = 0x27;
        var code = ex.HResult & 0xFFFF;
        return code == ErrorDiskFull || code == ErrorHandleDiskFull
            || ex.Message.Contains("disk full", StringComparison.OrdinalIgnoreCase)
            || ex.Message.Contains("not enough space", StringComparison.OrdinalIgnoreCase);
    }

    static bool HasDiskHeadroom(out long freeBytes)
    {
        freeBytes = FreeDiskBytes();
        return freeBytes < 0 || freeBytes >= MinFreeBytes;
    }

    static long FreeDiskBytes()
    {
        try
        {
            var folder = AppPaths.Combine("CameraClips");
            var root = Path.GetPathRoot(Path.GetFullPath(folder));
            if (string.IsNullOrWhiteSpace(root)) return -1;
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch { return -1; }
    }

    static string FormatBytes(long bytes) => bytes < 0 ? "unknown space" : bytes >= 1024L * 1024 * 1024
        ? $"{bytes / (1024.0 * 1024 * 1024):0.#} GB"
        : $"{bytes / (1024.0 * 1024):0} MB";

    /// <summary>Keeps the newest camera clips on disk so replays never grow without limit.</summary>
    static void PruneFolder(string folder, int cameraIndex)
    {
        try
        {
            // One segment may be 120s; keep enough finished clips for the chosen window plus spares.
            var buffer = ResolveBufferSeconds(CameraCaptureSettingsStore.For(cameraIndex));
            var keep = (int)Math.Ceiling(Math.Max(1, buffer) / SegmentLength.TotalSeconds) + 3;
            var prefix = $"camera-{cameraIndex + 1}-";
            foreach (var stale in new DirectoryInfo(folder).GetFiles($"{prefix}*.avi")
                         .OrderByDescending(f => f.LastWriteTimeUtc).Skip(keep))
            {
                stale.Delete();
                try { File.Delete(Path.ChangeExtension(stale.FullName, ".wav")); } catch { }
            }
        }
        catch { }
    }

    /// <summary>A cheap 8×8 sample fingerprint, used only to spot a repeated buffered frame after reconnect.</summary>
    static long FrameSignature(Mat frame)
    {
        try
        {
            var width = frame.Width;
            var height = frame.Height;
            if (width < 2 || height < 2 || frame.Empty()) return 0;
            long hash = unchecked((long)1469598103934665603UL);
            var stepY = Math.Max(1, height / 8);
            var stepX = Math.Max(1, width / 8);
            for (var y = 0; y < height; y += stepY)
            for (var x = 0; x < width; x += stepX)
            {
                var pixel = frame.At<Vec3b>(y, x);
                hash = unchecked((hash ^ pixel.Item0) * 1099511628211L);
                hash = unchecked((hash ^ pixel.Item1) * 1099511628211L);
                hash = unchecked((hash ^ pixel.Item2) * 1099511628211L);
            }
            return hash;
        }
        catch { return 0; }
    }

    void PublishFrame(Mat frame)
    {
        if (_framePending) return;
        BitmapSource? bitmap = null;
        try
        {
            // Copy the raw BGR frame straight into a bitmap. Encoding every frame as JPEG and
            // decoding it again was the bottleneck: it capped the preview at about 12 fps.
            var stride = (int)frame.Step();
            var image = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgr24, null,
                frame.Data, stride * frame.Height, stride);
            image.Freeze();
            bitmap = image;
        }
        catch { return; }
        var picture = bitmap;
        _framePending = true;
        _dispatcher.BeginInvoke(() =>
        {
            _framePending = false;
            LastFrame = picture;
            Interlocked.Increment(ref _frameVersion);
            try { FrameReady?.Invoke(picture); } catch { }
        });
    }

    CameraHealth BuildHealth()
    {
        var state = _captureState;
        var message = _captureMessage;
        var degraded = _captureDegraded;
        var detail = _captureDetail;
        if (_diskFull && !string.IsNullOrWhiteSpace(_recordingStoppedReason))
        {
            state = CameraCaptureState.Degraded;
            degraded = true;
            message = $"Camera {_index + 1} degraded — {_recordingStoppedReason}";
            detail = _recordingStoppedReason;
        }
        else if (_recordingFailed && !string.IsNullOrWhiteSpace(_error))
        {
            state = CameraCaptureState.Degraded;
            degraded = true;
            message = $"Camera {_index + 1} degraded — {_error}";
            detail = _error;
        }
        else if (_audioUnavailable && state == CameraCaptureState.Live)
        {
            state = CameraCaptureState.Degraded;
            degraded = true;
            message = $"Camera {_index + 1} degraded — audio recording unavailable";
            detail = "Audio-on-record was requested but no input device could be opened.";
        }
        var live = state is CameraCaptureState.Live or CameraCaptureState.Degraded;
        var ticks = Interlocked.Read(ref _lastFrameTicks);
        DateTimeOffset? last = ticks > 0 ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
        return new CameraHealth(
            _index, state, live, degraded, message, detail, CaptureNow,
            _measuredFps, _frameWidth, _frameHeight, _reconnectCount,
            Interlocked.Read(ref _droppedFrames), Interlocked.Read(ref _staleFrames),
            Interlocked.Read(ref _framesCaptured), _recording, _diskFull,
            BufferSeconds, FreeDiskBytes(), _settings, last);
    }

    void SetCaptureHealth(CameraCaptureState state, string message, string? detail, bool degraded)
    {
        lock (_healthGate)
        {
            _captureState = state;
            _captureMessage = message;
            _captureDetail = detail;
            _captureDegraded = degraded;
        }
        RefreshHealth();
    }

    void RefreshHealth()
    {
        CameraHealth health;
        lock (_healthGate)
        {
            health = BuildHealth();
            _health = health;
        }
        RaiseHealth(health);
    }

    void RaiseHealth(CameraHealth health)
    {
        void Raise()
        {
            try { HealthChanged?.Invoke(health); } catch { }
            try { AnyHealthChanged?.Invoke(health); } catch { }
        }
        try
        {
            if (_dispatcher.CheckAccess()) Raise();
            else _dispatcher.BeginInvoke(Raise);
        }
        catch { }
        // Only put a line in the desk log when the plain statement actually changes, not on every
        // one-second metrics refresh.
        var key = $"{health.State}|{health.Message}|{health.Detail}";
        if (string.Equals(_lastStatusKey, key, StringComparison.Ordinal)) return;
        _lastStatusKey = key;
        if (!string.IsNullOrWhiteSpace(health.Message)) NotifyStatus(health.Message);
    }

    void NotifyStatus(string message)
    {
        try
        {
            if (_dispatcher.CheckAccess()) { try { Status?.Invoke(message); } catch { } }
            else _dispatcher.BeginInvoke(() => { try { Status?.Invoke(message); } catch { } });
        }
        catch { }
    }

    public void Dispose()
    {
        Stop();
        lock (FeedsGate) Feeds.Remove(_index);
    }

    /// <summary>Records the camera's audio into a sidecar WAV beside each AVI segment.</summary>
    sealed class CameraAudioRecorder : IDisposable
    {
        readonly string _path;
        readonly object _gate = new();
        WaveInEvent? _capture;
        WaveFileWriter? _writer;

        public CameraAudioRecorder(string path) => _path = path;

        public bool Start()
        {
            try
            {
                var capture = new WaveInEvent
                {
                    DeviceNumber = -1,
                    WaveFormat = new WaveFormat(48000, 16, 1),
                    BufferMilliseconds = 100
                };
                var writer = new WaveFileWriter(_path, capture.WaveFormat);
                capture.DataAvailable += (_, e) =>
                {
                    if (e.BytesRecorded <= 0) return;
                    lock (_gate)
                    {
                        try { _writer?.Write(e.Buffer, 0, e.BytesRecorded); } catch { }
                    }
                };
                _capture = capture;
                _writer = writer;
                capture.StartRecording();
                return true;
            }
            catch
            {
                Stop();
                return false;
            }
        }

        public string? Stop()
        {
            var capture = _capture;
            _capture = null;
            try { capture?.StopRecording(); } catch { }
            try { capture?.Dispose(); } catch { }
            lock (_gate)
            {
                try { _writer?.Flush(); _writer?.Dispose(); } catch { }
                _writer = null;
            }
            try { return File.Exists(_path) && new FileInfo(_path).Length > 44 ? _path : null; }
            catch { return null; }
        }

        public void Dispose() => Stop();
    }
}
