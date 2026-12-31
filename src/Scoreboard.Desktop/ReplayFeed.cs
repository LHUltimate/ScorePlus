using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenCvSharp;

namespace Scoreboard.Desktop;

/// <summary>
/// Plays a recorded camera clip as decoded frames instead of handing the file to a media player.
/// The clips are MJPG AVI written by <see cref="CameraFeed"/>; a WPF MediaElement renders those as
/// one still frame or nothing at all on a machine without an MJPEG decoder, which is exactly what a
/// frozen replay looked like. OpenCV is the decoder that wrote the file, so it always reads it back,
/// and every surface shares the one decoded picture — the same way live camera frames are shared.
/// </summary>
public sealed class ReplayFeed : IDisposable
{
    const double FallbackFps = 15;
    readonly Dispatcher _ui;
    readonly object _gate = new();
    Thread? _thread;
    int _generation;
    bool _run;
    bool _playing;
    bool _restart;
    double _seekTo;
    string? _path;
    double _position;
    double _duration;
    bool _failed;
    string? _expectedSha256;
    bool _framePending;
    // The newest decoded frame, kept even while an earlier one is still on its way to the UI.
    // Without it a prepared replay's first frame could be dropped by the one-in-flight guard, and
    // the paused decoder had no next frame to send, so the preview stayed blank until a scrub.
    BitmapSource? _pendingPicture;
    double _speed = 1;

    public ReplayFeed(Dispatcher ui) => _ui = ui;

    /// <summary>Raised on the UI thread as the picture advances, in seconds into the clip.</summary>
    public event Action<double>? PositionChanged;

    /// <summary>Raised on the UI thread with each decoded frame, already frozen.</summary>
    public event Action<BitmapSource>? FrameReady;

    /// <summary>Raised on the UI thread when the clip reaches its last frame while playing.</summary>
    public event Action? Ended;

    /// <summary>Raised on the UI thread when the clip cannot be opened or fails its digest.</summary>
    public event Action<string>? Failed;

    /// <summary>The clip being decoded, or null when no replay is open.</summary>
    public string? Path { get; private set; }

    public bool IsPlaying => _playing;

    /// <summary>
    /// Playback rate, 0.1x to 2.0x. The decoder advances one recorded frame per step either way;
    /// the speed only changes how long it waits between frames.
    /// </summary>
    public double Speed
    {
        get => Volatile.Read(ref _speed);
        set => Volatile.Write(ref _speed, double.IsFinite(value) ? Math.Clamp(value, 0.1, 2.0) : 1);
    }

    public double Position => Volatile.Read(ref _position);

    public double Duration => _duration;

    /// <summary>The decoded clip's recorded frame rate, or 0 before the clip is opened.</summary>
    public double FrameRate { get; private set; }

    public bool HasFailed => _failed;

    /// <summary>Plain reason the clip failed to open, decode or verify.</summary>
    public string? Error { get; private set; }

    /// <summary>The frame last decoded, so a surface that attaches late still has a picture.</summary>
    public BitmapSource? Frame { get; private set; }

    /// <summary>True when this is the clip currently being decoded, so a surface can claim it.</summary>
    public bool Contains(string? path) => path is not null && string.Equals(Path, path, StringComparison.OrdinalIgnoreCase);

    /// <summary>Opens a clip at a point inside it. The same clip keeps its decoder and just seeks.</summary>
    public void Open(string path, double seconds, bool playing) => Open(path, seconds, playing, null);

    /// <summary>Opens a clip and checks its recorded digest before any frame is decoded.</summary>
    public void Open(string path, double seconds, bool playing, string? expectedSha256)
    {
        lock (_gate)
        {
            Path = path;
            _seekTo = Math.Max(0, seconds);
            _position = _seekTo;
            _restart = true;
            _playing = playing;
            _failed = false;
            Error = null;
            _expectedSha256 = string.IsNullOrWhiteSpace(expectedSha256) ? null : expectedSha256.Trim();
            _run = true;
            // Never hand a surface the previous replay's last picture while the new clip opens.
            Frame = null;
            _pendingPicture = null;
        }
        StartThread();
    }

    public void Play()
    {
        lock (_gate)
        {
            _playing = true;
            _run = true;
            if (_failed)
            {
                // A previous open failed (a missing clip, a transient read error). Retrying Play
                // opens the same path again at the last shown position instead of staying dead.
                _failed = false;
                Error = null;
                _seekTo = _position;
                _restart = true;
            }
        }
        StartThread();
    }

    public void Pause()
    {
        lock (_gate) _playing = false;
    }

    /// <summary>Moves the playhead. A paused clip draws the frame at the new point.</summary>
    public void Seek(double seconds)
    {
        lock (_gate)
        {
            _seekTo = Math.Max(0, seconds);
            _position = _seekTo;
            _restart = true;
        }
    }

    /// <summary>Stops the decoder and forgets the clip, so the next replay opens cleanly.</summary>
    public void Close()
    {
        Thread? thread;
        lock (_gate)
        {
            _run = false;
            _playing = false;
            _restart = false;
            _pendingPicture = null;
            Path = null;
            _generation++;
            thread = _thread;
        }
        _thread = null;
        if (thread is not null && thread != Thread.CurrentThread)
            try { thread.Join(250); } catch { }
        Frame = null;
        Volatile.Write(ref _position, 0);
        _duration = 0;
    }

    void StartThread()
    {
        Thread thread;
        lock (_gate)
        {
            if (_thread is { IsAlive: true }) return;
            var generation = ++_generation;
            thread = new Thread(() => Loop(generation)) { IsBackground = true, Name = "Replay clip" };
            _thread = thread;
        }
        try { thread.Start(); }
        catch
        {
            lock (_gate) { if (ReferenceEquals(_thread, thread)) _thread = null; }
        }
    }

    /// <summary>
    /// Decodes the clip on its own thread, one frame at a time, at the rate it was recorded. Frames
    /// are handed to the UI already frozen, so a 1080p replay never fights the dispatcher.
    /// </summary>
    void Loop(int generation)
    {
        VideoCapture? capture = null;
        string? opened = null;
        using var frame = new Mat();
        var fps = FallbackFps;
        long index = 0;
        var clock = Stopwatch.StartNew();
        try
        {
            while (true)
            {
                string? path;
                bool playing;
                bool restart;
                double seekTo;
                lock (_gate)
                {
                    if (!_run || generation != _generation) break;
                    path = Path;
                    playing = _playing;
                    restart = _restart;
                    seekTo = _seekTo;
                    _restart = false;
                }
                if (path is null) break;

                if (opened is null || !string.Equals(opened, path, StringComparison.Ordinal))
                {
                    string? expected;
                    lock (_gate) expected = _expectedSha256;
                    if (!string.IsNullOrWhiteSpace(expected))
                    {
                        try
                        {
                            var actual = CameraFeed.ComputeSha256(path);
                            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                            {
                                Fail($"Clip digest mismatch: {System.IO.Path.GetFileName(path)}");
                                break;
                            }
                        }
                        catch (Exception ex)
                        {
                            Fail($"Clip could not be verified: {ex.Message}");
                            break;
                        }
                    }
                    try { capture?.Release(); capture?.Dispose(); } catch { }
                    capture = new VideoCapture(path);
                    if (!capture.IsOpened())
                    {
                        Fail($"Replay clip could not be opened: {System.IO.Path.GetFileName(path)}");
                        break;
                    }
                    opened = path;
                    fps = SafeFps(capture);
                    FrameRate = fps;
                    _duration = SafeDuration(capture, fps);
                    restart = true;
                }

                if (restart)
                {
                    // Draw the frame at the new point even while paused: a scrub has to show. The
                    // live edge can sit a frame past the last recorded frame, so walk back until
                    // there is a picture; the reported frame and the next read follow the frame
                    // actually shown, not the requested index.
                    var requested = (long)Math.Round(Math.Max(0d, seekTo) * fps);
                    long totalFrames = 0;
                    try { totalFrames = (long)Math.Round((double)capture.FrameCount); } catch { }
                    if (totalFrames > 0 && totalFrames < int.MaxValue)
                        requested = Math.Min(requested, Math.Max(0, totalFrames - 1));
                    var frameIndex = requested;
                    var read = false;
                    for (var attempt = 0; attempt < 48; attempt++)
                    {
                        try { capture.Set(VideoCaptureProperties.PosFrames, frameIndex); } catch { }
                        read = capture.Read(frame) && !frame.Empty();
                        if (read) break;
                        if (frameIndex <= 0) break;
                        frameIndex = Math.Max(0, frameIndex - 1);
                    }
                    if (read)
                    {
                        index = frameIndex + 1;
                        Publish(frame);
                        Report(frameIndex / fps);
                    }
                    else
                    {
                        index = requested;
                        Report(requested / fps);
                    }
                    clock.Restart();
                    continue;
                }

                if (!playing)
                {
                    Thread.Sleep(15);
                    clock.Restart();
                    continue;
                }

                var started = clock.Elapsed.TotalMilliseconds;
                var speed = Speed;
                if (!capture.Read(frame) || frame.Empty())
                {
                    // End of the clip: hold the last frame and let the session decide whether the
                    // next recorded clip runs. The thread parks here instead of exiting, so the
                    // next clip can take over without waiting for a thread to die.
                    var ended = false;
                    lock (_gate)
                    {
                        if (_playing && generation == _generation) { _playing = false; ended = true; }
                    }
                    if (ended) _ui.BeginInvoke(() => { try { Ended?.Invoke(); } catch { } });
                    continue;
                }
                Publish(frame);
                Report(index / fps);
                index++;
                var spent = clock.Elapsed.TotalMilliseconds - started;
                var wait = (1000.0 / fps / Math.Max(0.1, speed)) - spent;
                if (wait > 1) Thread.Sleep((int)Math.Round(wait));
            }
        }
        catch (Exception ex) { Fail(ex.Message); }
        finally
        {
            try { capture?.Release(); capture?.Dispose(); } catch { }
            bool restart = false;
            lock (_gate)
            {
                // An Open that arrived while this thread was failing or finishing set _run and
                // _restart again but StartThread saw the old thread still alive. Hand the work to a
                // fresh thread instead of leaving the decoder dead with the new frame never drawn.
                if (ReferenceEquals(_thread, Thread.CurrentThread))
                {
                    _thread = null;
                    if (generation == _generation && _run && _restart) restart = true;
                    else if (generation == _generation) _run = false;
                }
            }
            if (restart) StartThread();
        }
    }

    void Publish(Mat image)
    {
        BitmapSource bitmap;
        try
        {
            var stride = (int)image.Step();
            var picture = BitmapSource.Create(image.Width, image.Height, 96, 96, PixelFormats.Bgr24, null,
                image.Data, stride * image.Height, stride);
            picture.Freeze();
            bitmap = picture;
        }
        catch { return; }
        // Keep only the newest picture. One post is in flight at a time so the UI is never flooded,
        // but a frame that arrives in the meantime replaces the waiting one instead of vanishing.
        bool post;
        lock (_gate)
        {
            _pendingPicture = bitmap;
            post = !_framePending;
            if (post) _framePending = true;
        }
        if (!post) return;
        _ui.BeginInvoke(() =>
        {
            BitmapSource? ready;
            lock (_gate)
            {
                ready = _pendingPicture;
                _pendingPicture = null;
                _framePending = false;
            }
            if (ready is null) return;
            Frame = ready;
            try { FrameReady?.Invoke(ready); } catch { }
        });
    }

    void Report(double seconds)
    {
        Volatile.Write(ref _position, Math.Max(0, seconds));
        var at = _position;
        _ui.BeginInvoke(() => { try { PositionChanged?.Invoke(at); } catch { } });
    }

    void Fail(string? error = null)
    {
        _failed = true;
        Error = string.IsNullOrWhiteSpace(error) ? "Replay clip could not be decoded." : error;
        lock (_gate) _playing = false;
        var message = Error;
        if (!string.IsNullOrWhiteSpace(message))
        {
            try { _ui.BeginInvoke(() => { try { Failed?.Invoke(message!); } catch { } }); }
            catch { }
        }
    }

    static double SafeFps(VideoCapture capture)
    {
        try
        {
            var fps = capture.Fps;
            // Cameras record up to 240 fps; a higher rate must keep its own frame numbering
            // instead of falling back to 15 fps and showing the wrong frame number.
            if (double.IsFinite(fps) && fps > 1 && fps <= 240) return fps;
        }
        catch { }
        return FallbackFps;
    }

    static double SafeDuration(VideoCapture capture, double fps)
    {
        try
        {
            var frames = capture.FrameCount;
            if (frames > 0 && frames < int.MaxValue) return frames / fps;
        }
        catch { }
        return 0;
    }

    public void Dispose() => Close();
}
