using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// One media library and one transport for the whole session. The main window and every detached
/// control panel host their own <see cref="MediaDock"/> against this same object, so a clip cued on
/// one panel is exactly what the other panels and the scorebug see.
/// Clips live in folders, route to the scorebug by tag, loop individually, and can be collected
/// into playlists that run one after another.
/// </summary>
public sealed class MediaSession
{
    readonly UserPreferences _preferences;
    readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    static readonly JsonSerializerOptions PlaybackJsonOptions = new() { PropertyNameCaseInsensitive = true };
    // ScrubbingEnabled is what makes Position stick while the clip is paused; without it the
    // transport can only be watched from the beginning.
    readonly MediaPlayer _player = new() { ScrubbingEnabled = true };
    // A second player for audio that stays on air while the picture moves to a video or live source.
    readonly MediaPlayer _background = new() { ScrubbingEnabled = true };
    MediaEntry? _backgroundAudio;
    bool _backgroundPlaying;
    // True while the bed's sound is carried by its own speaker stream rather than the player.
    bool BedRouted => _backgroundAudio is { } bed
        && _clipRouters.TryGetValue(ClipKey(bed), out var routed) && routed.Router.IsPlaying;
    double _backgroundDuration;
    double? _backgroundPendingSeek;
    // Advertisement-log run state for the transport player and the background audio bed.
    ActiveAdRun? _mainAdRun;
    ActiveAdRun? _backgroundAdRun;

    sealed class ActiveAdRun
    {
        public Guid Id { get; set; }
        public string Path { get; set; } = "";
        public double ClipSeconds { get; set; }
        public double BasePlayed { get; set; }
        public double SegmentStart { get; set; }
        public double PlayedAt(double playerPosition) => BasePlayed + Math.Max(0, playerPosition - SegmentStart);
    }
    readonly DispatcherTimer _transport = new() { Interval = TimeSpan.FromMilliseconds(200) };
    // Scrub bursts are coalesced into a single seek: pause/seek/play on every pixel of a drag is
    // what made seeking feel laggy.
    readonly DispatcherTimer _seekApply = new() { Interval = TimeSpan.FromMilliseconds(80) };
    // One router per cue that is on air on a chosen speaker. Every cue keeps its own stream, so two
    // videos on two tags are heard together on the same bus instead of the newer one cutting the
    // older one off; WASAPI mixes the streams on the device. The key is the cue's tag and path.
    readonly Dictionary<string, (AudioRouter Router, string? Device)> _clipRouters = new(StringComparer.OrdinalIgnoreCase);
    CameraFeed? _camera;
    // The live microphone, if one is cued. Like the camera it owns a capture device while on air.
    MicrophoneFeed? _microphone;
    // Every live source that is on air at once. A show can run a wide camera, a tight camera and
    // two commentary microphones together; each keeps its own capture and its own output.
    readonly List<MediaEntry> _liveCameras = [];
    readonly List<MediaEntry> _liveMicrophones = [];
    // The recorded clips a replay is travelling through, newest last, and the point inside them.
    readonly List<CameraSegment> _replayBuffer = [];
    // A second decoder and buffer let the operator prepare a new replay while the first one keeps
    // playing to the audience. Only the previews see this one until Start replay promotes it.
    readonly List<CameraSegment> _previewReplayBuffer = [];
    int _replayIndex = -1;
    int _previewReplayIndex = -1;
    // False while the replay is only in the preview; true once Start replay put it on air.
    bool _replayOnAir;
    bool _previewReplayPlaying;
    MediaEntry? _onAirReplayEntry;
    MediaEntry? _onAirReplayCamera;
    MediaEntry? _previewReplayEntry;
    MediaEntry? _previewReplayCamera;
    double _replayBack, _replayDepth;
    double _previewReplayBack, _previewReplayDepth;
    int _replayCue;
    int _previewReplayCue;
    int _replayCueSequence;
    readonly Dictionary<string, ImageSource> _thumbs = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _pendingThumbs = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, int> _thumbAttempts = new(StringComparer.OrdinalIgnoreCase);
    // Device enumeration reaches the capture stack and is not free. The multiview and Live Clips
    // ask for cameras several times a second, so a short cache keeps a plugged-in camera visible
    // without probing the machine on every paint.
    IReadOnlyList<CameraDevice>? _cameraDeviceCache;
    DateTime _cameraDeviceCacheAt;
    readonly List<string> _folders = [];

    bool _playing;
    bool _scrubbing;
    string _deferredSharedPlayback = "";
    bool _applyingSharedPlayback;
    // A peer's shared playhead, kept in the snapshot until this machine's decoder catches up so a
    // slow seek never reports the old position back and pulls the peer backwards.
    double? _sharedSeekTarget;
    DateTime _sharedSeekUntil;
    const double SharedSeekTolerance = 0.5;
    // A peer's original media path for a file that landed in this machine's media folder. It keeps
    // the shared on-air cue and file manifest stable across machines with different user folders.
    readonly Dictionary<string, string> _sharedPathAliases = new(StringComparer.OrdinalIgnoreCase);
    string _annotationClipKey = "";
    double _annotationFrameRate = 60;
    double _duration;
    // A seek asked for before the decoder opened is replayed as soon as it does.
    double? _pendingSeek;
    double _seekTarget;
    MediaPlaylist? _playlist;
    int _playlistIndex = -1;

    // Replay decodes the recorded camera clips itself: they are MJPG AVI, and a MediaElement shows
    // those as a single still frame (or nothing) where an MJPEG decoder is missing.
    ReplayFeed _replay;
    ReplayFeed? _previewReplay;
    // The operator chose a playhead (scrub, take position or Go To TC). Start replay must respect
    // that moment instead of stepping the replay back from the live edge on its own.
    bool _replaySeeked;
    bool _previewReplaySeeked;

    public MediaSession(UserPreferences preferences)
    {
        _preferences = preferences;
        CameraFeed.AnyHealthChanged += OnCameraHealthChanged;
        Playback = new MediaPlayback();
        _replay = new ReplayFeed(_ui) { Speed = ReplaySpeed };
        BindPrimaryReplay(_replay);
        Playback.AttachReplay(_replay);
        foreach (var entry in preferences.Media)
            if (!string.IsNullOrWhiteSpace(entry.Path) && !Library.Any(m => string.Equals(m.Path, entry.Path, StringComparison.OrdinalIgnoreCase)))
                Library.Add(entry with { Tag = MediaLibrary.NormalizeTag(entry.Tag), Folder = MediaLibrary.NormalizeFolder(entry.Folder) });
        foreach (var playlist in preferences.Playlists)
            if (!string.IsNullOrWhiteSpace(playlist.Name))
                Playlists.Add(new MediaPlaylist { Name = playlist.Name.Trim(), Loop = playlist.Loop, Paths = playlist.Paths.ToList() });
        foreach (var folder in preferences.MediaFolders)
        {
            var normalized = MediaLibrary.NormalizeFolder(folder);
            if (normalized.Length > 0 && !_folders.Contains(normalized, StringComparer.OrdinalIgnoreCase)) _folders.Add(normalized);
        }
        // Player media lives on the roster, not in preferences. Rebuild its tiles whenever the
        // roster library changes so a clip assigned in Rosters is visible in MEDIA straight away.
        RefreshPlayerMedia(notify: false, save: false);
        RosterStore.Changed += () => RefreshPlayerMedia();


        // The meter asks this on every read, so a speaker switched off silences it at once even when
        // the rest of the machine is playing something else.
        SoundLevelMeter.AudibleGate = () => !HasSpeakerBuses || Library.Any(entry => entry.IsSpeaker && !entry.SpeakerMuted);
        // The meter above the program preview is the master: it reads every bus the show uses.
        SoundLevelMeter.MasterDevices = () => AudioDevicesInUse;

        _player.MediaOpened += (_, _) =>
        {
            _duration = _player.NaturalDuration.HasTimeSpan ? Math.Max(0, _player.NaturalDuration.TimeSpan.TotalSeconds) : 0;
            // The clip's length belongs in the advertisement log: remembering it here means the log
            // can show how long a spot runs without counting an extra impression for opening it.
            if (Current is { IsCamera: false, IsMicrophone: false, IsSpeaker: false } logged)
                Scoreboard.Core.AdLogStore.RememberLength(logged.Path, logged.Label, _duration);
            if (_mainAdRun is { } run && _duration > 0)
            {
                run.ClipSeconds = _duration;
                Scoreboard.Core.AdLogStore.SetRunLength(run.Path, run.Id, _duration);
            }
            if (_pendingSeek is double pending)
            {
                _pendingSeek = null;
                try { _player.Position = TimeSpan.FromSeconds(Math.Clamp(pending, 0, Math.Max(0, _duration))); } catch { }
            }
            TransportChanged?.Invoke();
            if (_playing) _player.Play();
        };
        _player.MediaEnded += (_, _) => HandleClipEnded();
        _player.MediaFailed += (_, e) =>
        {
            FinishMainAdRun(completed: false);
            SetTransportPlaying(false);
            Status?.Invoke($"MEDIA ERROR · {e.ErrorException?.Message ?? "this machine cannot decode that file"}");
        };
        _background.MediaOpened += (_, _) =>
        {
            _backgroundDuration = _background.NaturalDuration.HasTimeSpan
                ? Math.Max(0, _background.NaturalDuration.TimeSpan.TotalSeconds) : 0;
            if (_backgroundAudio is { IsCamera: false, IsMicrophone: false, IsSpeaker: false, IsScreen: false } logged && _backgroundDuration > 0)
            {
                Scoreboard.Core.AdLogStore.RememberLength(logged.Path, logged.Label, _backgroundDuration);
                if (_backgroundAdRun is { } run)
                {
                    run.ClipSeconds = _backgroundDuration;
                    Scoreboard.Core.AdLogStore.SetRunLength(run.Path, run.Id, _backgroundDuration);
                }
            }
            if (_backgroundPendingSeek is double pending)
            {
                _backgroundPendingSeek = null;
                try { _background.Position = TimeSpan.FromSeconds(Math.Clamp(pending, 0, Math.Max(0, _backgroundDuration))); } catch { }
            }
            TransportChanged?.Invoke();
        };
        _background.MediaEnded += (_, _) =>
        {
            FinishBackgroundAdRun(completed: true);
            if (_backgroundAudio is { Loop: true } looping)
            {
                try
                {
                    _background.Position = TimeSpan.Zero;
                    _background.Play();
                    BeginBackgroundAdRun(looping, 0);
                    return;
                }
                catch { }
            }
            StopBackgroundAudio(silent: true);
        };
        _background.MediaFailed += (_, e) =>
        {
            StopBackgroundAudio(silent: true);
            Status?.Invoke($"AUDIO ERROR · {e.ErrorException?.Message ?? "this machine cannot decode that file"}");
        };
        _transport.Tick += (_, _) =>
        {
            // Keep the shared playhead current so a rebuilt scorebug surface picks the clip up
            // where it is instead of restarting it from the first frame.
            if (Current is { IsCamera: false } && _player.Source is not null)
                Playback.ReportPosition(RoutedRouterFor(Current) is { IsPlaying: true } routed ? routed.Position : Position);
            if (HasReplayPreview) TrackPreviewReplay(_previewReplay?.Position ?? 0);
            else if (IsReplaying) TrackPrimaryReplay();
            SyncClipAnnotations();
            if (_scrubbing) return;
            TransportChanged?.Invoke();
        };
        _transport.Start();
        _seekApply.Tick += (_, _) => { _seekApply.Stop(); ApplySeek(); };
    }

    /// <summary>Subscribes one decoder as the on-air (or solo preview) replay. A feed that has been
    /// replaced during promotion ignores its old callbacks.</summary>
    void BindPrimaryReplay(ReplayFeed feed)
    {
        feed.PositionChanged += seconds =>
        {
            if (!ReferenceEquals(_replay, feed)) return;
            Playback.ReportPosition(seconds);
            if (IsReplaying) TrackPrimaryReplay();
            TransportChanged?.Invoke();
        };
        feed.Ended += () =>
        {
            if (ReferenceEquals(_replay, feed) && IsReplaying) AdvancePrimaryReplay();
        };
        feed.Failed += message =>
        {
            if (!ReferenceEquals(_replay, feed)) return;
            Status?.Invoke($"REPLAY ERROR · {message}");
        };
    }

    /// <summary>Subscribes the separate decoder used while another replay remains on air.</summary>
    void BindPreviewReplay(ReplayFeed feed)
    {
        feed.PositionChanged += seconds =>
        {
            if (!ReferenceEquals(_previewReplay, feed)) return;
            TrackPreviewReplay(seconds);
            TransportChanged?.Invoke();
        };
        feed.Ended += () =>
        {
            if (ReferenceEquals(_previewReplay, feed)) AdvancePreviewReplay();
        };
        feed.Failed += message =>
        {
            if (!ReferenceEquals(_previewReplay, feed)) return;
            Status?.Invoke($"REPLAY PREVIEW ERROR · {message}");
        };
    }

    /// <summary>Clips in the library, in import order. Shared by every dock.</summary>
    public ObservableCollection<MediaEntry> Library { get; } = [];

    /// <summary>
    /// Mirrors every roster player's extra media into the library so the MEDIA tab lists it with
    /// clips, cameras and screens. Entries carry Source = Roster and are rebuilt from rosters.json,
    /// never written into the media preferences.
    /// </summary>
    public void RefreshPlayerMedia(bool notify = true, bool save = false)
    {
        if (!_ui.CheckAccess()) { _ui.BeginInvoke(() => RefreshPlayerMedia(notify, save)); return; }
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var roster in RosterStore.All())
        {
            foreach (var player in roster.Players)
            {
                foreach (var path in player.MediaPaths ?? [])
                {
                    if (string.IsNullOrWhiteSpace(path) || !wanted.Add(path)) continue;
                    var label = $"{player.Record} · {Path.GetFileName(path)}";
                    var existingIndex = Library.ToList().FindIndex(entry => entry.IsPlayerMedia
                        && string.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase));
                    var entry = new MediaEntry(path, "Roster", "Roster Media", Loop: MediaLibrary.IsVideoFile(path),
                        Name: label, Source: "Roster");
                    if (existingIndex < 0) Library.Add(entry);
                    else
                    {
                        var current = Library[existingIndex];
                        if (current.Name != label || current.Folder != "Roster Media" || current.Tag != "Roster")
                            Library[existingIndex] = entry;
                    }
                }
            }
        }
        for (var index = Library.Count - 1; index >= 0; index--)
            if (Library[index].IsPlayerMedia && !wanted.Contains(Library[index].Path)) Library.RemoveAt(index);
        if (save) Save();
        if (notify) StateChanged?.Invoke();
    }

    /// <summary>Saved playlists, shared by every dock.</summary>
    public ObservableCollection<MediaPlaylist> Playlists { get; } = [];

    /// <summary>The frame-anchored drawing for the clip or replay being played.</summary>
    public AnnotationDocument? CurrentAnnotations => Playback.CurrentAnnotations;

    /// <summary>Publishes or clears the saved drawing for a clip so every output can show it.</summary>
    public void SetClipAnnotations(AnnotationDocument? document, string? clipPath = null, double frameRate = 60)
    {
        if (!_ui.CheckAccess()) { _ui.BeginInvoke(() => SetClipAnnotations(document, clipPath, frameRate)); return; }
        if (document is not null) document.Normalize();
        var resolved = (clipPath ?? Current?.Path ?? Playback.NowPlaying?.Path ?? _annotationClipKey ?? "").Trim();
        _annotationClipKey = resolved;
        if (frameRate > 0 && double.IsFinite(frameRate)) _annotationFrameRate = frameRate;
        Playback.SetCurrentAnnotations(document, resolved, _annotationFrameRate);
    }

    /// <summary>Loads the saved drawing beside the clip that is now on air, and clears it when stopped.</summary>
    void SyncClipAnnotations()
    {
        var path = Current is { IsCamera: false, IsMicrophone: false, IsSpeaker: false, Path.Length: > 0 } current
            ? current.Path
            : Playback.NowPlaying?.Path ?? "";
        if (string.Equals(path, _annotationClipKey, StringComparison.OrdinalIgnoreCase)) return;
        _annotationClipKey = path;
        if (string.IsNullOrWhiteSpace(path))
        {
            Playback.SetCurrentAnnotations(null, "", _annotationFrameRate);
            return;
        }
        var document = AnnotationStore.Load(AnnotationStore.PathForClip(path));
        Playback.SetCurrentAnnotations(document, path, _annotationFrameRate);
    }

    /// <summary>The clip that scorebug video elements watch, including its paused/running state.</summary>
    public MediaPlayback Playback { get; }

    public MediaEntry? Selected { get; private set; }

    public MediaEntry? Current { get; private set; }

    /// <summary>The camera entry behind the live feed, so Replay can go back to it.</summary>
    public MediaEntry? CameraEntry { get; private set; }

    /// <summary>The microphone item currently cued, if any.</summary>
    public MediaEntry? MicrophoneEntry { get; private set; }

    /// <summary>True while an instant replay of a camera clip is open.</summary>
    public bool IsReplaying { get; private set; }

    /// <summary>True while a new replay is being prepared without interrupting the replay on air.</summary>
    public bool HasReplayPreview => _previewReplay is not null;

    /// <summary>True once Start replay put that replay on air; false while it is preview only.</summary>
    public bool ReplayOnAir => IsReplaying && _replayOnAir;

    /// <summary>True while the replay transport itself is rolling. Background audio beds do not
    /// count, so the Replay Switch Play button and its preview loop follow the replay only.</summary>
    public bool ReplayTransportPlaying => HasReplayPreview ? _previewReplayPlaying : IsReplaying && _playing;

    /// <summary>The replay currently on air, even while a newer one is waiting in the preview.</summary>
    public MediaEntry? OnAirReplayEntry => _onAirReplayEntry;

    /// <summary>The camera whose recording this replay is playing. It can be a camera that is only
    /// selected in the library, not the camera that happens to be on air behind the replay.</summary>
    public MediaEntry? ReplayCameraEntry => HasReplayPreview ? _previewReplayCamera : _onAirReplayCamera;

    /// <summary>The camera Replay will use next: the green-outlined camera when one is selected,
    /// otherwise the replay or prepared replay's camera, then the camera currently on air.</summary>
    public MediaEntry? ReplaySource => Selected is { IsCamera: true } selected
        ? selected
        : _previewReplayCamera ?? _onAirReplayCamera ?? CameraEntry;

    /// <summary>True while a live camera is cued.</summary>
    public bool IsCameraLive => Current?.IsCamera == true && _camera is not null;

    /// <summary>True while a live microphone is cued and being monitored.</summary>
    public bool IsMicrophoneLive => Current?.IsMicrophone == true && _microphone?.IsRunning == true;

    /// <summary>Every camera currently on air, in the order they were cued.</summary>
    public IReadOnlyList<MediaEntry> LiveCameras => _liveCameras;

    /// <summary>Every microphone currently on air.</summary>
    public IReadOnlyList<MediaEntry> LiveMicrophones => _liveMicrophones;

    /// <summary>The audio bed that keeps playing while a video or live source is on air.</summary>
    public MediaEntry? BackgroundAudio => _backgroundAudio;

    public bool IsCurrentPlaying => _playing;

    /// <summary>The replay playback rate, 0.1x to 2.0x, shared with the booth.</summary>
    public double ReplaySpeed => Math.Clamp(_preferences.ReplaySpeed, 0.1, 2.0);

    /// <summary>Changes the replay speed and applies it to both decoders without moving the playhead.</summary>
    /// <summary>Sets the frame rate used to resolve frame-anchored drawings for the current clip.</summary>
    public void SetClipAnnotationFrameRate(double frameRate)
    {
        _annotationFrameRate = frameRate > 0 && double.IsFinite(frameRate) ? frameRate : 60;
        if (Playback.CurrentAnnotations is not null)
            Playback.SetCurrentAnnotations(Playback.CurrentAnnotations, Playback.AnnotationClipPath, _annotationFrameRate);
    }

    public void SetReplaySpeed(double speed)
    {
        var clamped = Math.Clamp(double.IsFinite(speed) ? speed : 1, 0.1, 2.0);
        if (Math.Abs(_preferences.ReplaySpeed - clamped) > 0.0001)
        {
            _preferences.ReplaySpeed = clamped;
            PreferencesStore.Save(_preferences);
        }
        _replay.Speed = clamped;
        if (_previewReplay is not null) _previewReplay.Speed = clamped;
        StateChanged?.Invoke();
        Status?.Invoke($"REPLAY SPEED · {clamped:0.0}×");
        TransportChanged?.Invoke();
    }

    /// <summary>The tag every new replay carries, so a scorebug box can be set to show replays.</summary>
    /// <summary>The show's replay hand-over video, or empty when replays use the ordinary switch.</summary>
    public string ReplaySwitchVideo => _preferences.ReplaySwitchVideo ?? string.Empty;

    /// <summary>Seconds that video covers the replay before the picture is revealed.</summary>
    public double ReplaySwitchVideoCutSeconds => Math.Clamp(_preferences.ReplaySwitchVideoCutSeconds, 0, 30);

    /// <summary>The replay's own switch animation, or "Camera" to follow its camera.</summary>
    public string ReplaySwitchTransition => string.Equals(_preferences.ReplaySwitchTransition, "Camera",
        StringComparison.OrdinalIgnoreCase)
        ? "Camera"
        : MediaLibrary.NormalizeTransition(_preferences.ReplaySwitchTransition);

    /// <summary>Seconds the replay's own switch animation runs.</summary>
    public double ReplaySwitchTransitionSeconds =>
        MediaLibrary.NormalizeTransitionSeconds(_preferences.ReplaySwitchTransitionSeconds);

    // The Replay Switch desk picks a hand-over per fill. That choice is one take's worth, so it is
    // kept here instead of in preferences: a video transition carries its own file, mark in, cut
    // beat and chroma keys without changing what the main Replay button or the booth will use.
    bool _replayTakeVideoSet;
    string? _replayTakeVideoPath;
    double _replayTakeVideoStart;
    double _replayTakeVideoCut;
    List<ChromaKeySpec> _replayTakeVideoKeys = [];

    /// <summary>
    /// Sets the hand-over the next replay arrives on. A desk window keeps its own copy of the
    /// preferences, so saving that copy never reached this session: a fill set to a dissolve still
    /// cut, and CUT still dissolved. The window must call this instead.
    /// </summary>
    public void SetReplaySwitch(string? transition, double seconds)
    {
        var normalized = string.Equals((transition ?? "").Trim(), "Camera", StringComparison.OrdinalIgnoreCase)
            ? "Camera"
            : MediaLibrary.NormalizeTransition(transition);
        var clamped = MediaLibrary.NormalizeTransitionSeconds(seconds);
        // A desk that selects a plain preset must not inherit an earlier fill's video hand-over.
        _replayTakeVideoSet = false;
        _replayTakeVideoPath = null;
        _replayTakeVideoStart = 0;
        _replayTakeVideoCut = 0;
        _replayTakeVideoKeys = [];
        if (string.Equals(_preferences.ReplaySwitchTransition, normalized, StringComparison.OrdinalIgnoreCase)
            && Math.Abs(_preferences.ReplaySwitchTransitionSeconds - clamped) < 0.0005) return;
        _preferences.ReplaySwitchTransition = normalized;
        _preferences.ReplaySwitchTransitionSeconds = clamped;
        try { PreferencesStore.Save(_preferences); } catch { }
        StateChanged?.Invoke();
    }

    /// <summary>
    /// Sets the video hand-over for the next Replay Switch take. An empty path means the chosen
    /// transition has no video, so a Cut or a plain dissolve never plays a leftover switch clip.
    /// </summary>
    public void SetReplayTakeVideo(string? path, double startSeconds = 0, double cutSeconds = 0,
        IEnumerable<ChromaKeySpec>? chromaKeys = null)
    {
        _replayTakeVideoSet = true;
        _replayTakeVideoPath = string.IsNullOrWhiteSpace(path) ? null : path.Trim();
        _replayTakeVideoStart = Math.Clamp(double.IsFinite(startSeconds) ? startSeconds : 0, 0, 3600);
        _replayTakeVideoCut = Math.Clamp(double.IsFinite(cutSeconds) ? cutSeconds : 0, 0, 30);
        _replayTakeVideoKeys = ChromaKeySpec.NormalizeAll(chromaKeys, "", 0.16)
            .Select(key => key.Copy()).ToList();
        StateChanged?.Invoke();
    }

    public string ReplayTag => MediaLibrary.NormalizeTag(_preferences.ReplayTag);

    /// <summary>Changes the replay tag and moves the cue that is already open onto it.</summary>
    public void SetReplayTag(string tag)
    {
        var normalized = MediaLibrary.NormalizeTag(tag);
        if (string.Equals(_preferences.ReplayTag, normalized, StringComparison.OrdinalIgnoreCase)) return;
        _preferences.ReplayTag = normalized;
        PreferencesStore.Save(_preferences);
        if (_onAirReplayEntry is { } air)
        {
            var updated = air with { Tag = normalized };
            _onAirReplayEntry = updated;
            if (!HasReplayPreview)
            {
                Current = updated;
                // An on-air replay is swapped in place; a prepared one is re-staged, so the
                // preview picks up the new tag without another scrub.
                if (_replayOnAir) Playback.ShowOnAirReplay(updated);
                else Playback.Stage(updated);
            }
        }
        if (_previewReplayEntry is { } staged)
        {
            _previewReplayEntry = staged with { Tag = normalized };
            Playback.Stage(_previewReplayEntry);
        }
        StateChanged?.Invoke();
        Status?.Invoke($"REPLAY SOURCE · {normalized}");
    }

    public bool IsBackgroundPlaying => _backgroundPlaying;

    /// <summary>Every speaker bus that is switched on, so the remote can list it as on air.</summary>
    public IReadOnlyList<MediaEntry> LiveSpeakers => Library.Where(entry => entry.IsSpeakerOnAir).ToArray();

    public bool IsCameraOnAir(MediaEntry entry) =>
        _liveCameras.Any(camera => string.Equals(camera.Path, entry.Path, StringComparison.OrdinalIgnoreCase));

    public bool IsMicrophoneOnAir(MediaEntry entry) =>
        _liveMicrophones.Any(microphone => string.Equals(microphone.Path, entry.Path, StringComparison.OrdinalIgnoreCase));

    /// <summary>The capture device's last error, for the dock's status line.</summary>
    public string? Error => Current?.IsMicrophone == true ? _microphone?.Error : _camera?.Error;

    /// <summary>Capture health for every angle, for the desk and the pre-show check.</summary>
    public IReadOnlyList<CameraHealth> CameraHealthSnapshot() => CameraFeed.HealthSnapshot();

    void OnCameraHealthChanged(CameraHealth health)
    {
        if (!_ui.CheckAccess()) { _ui.BeginInvoke(() => CameraHealthChanged?.Invoke(health)); return; }
        CameraHealthChanged?.Invoke(health);
    }

    /// <summary>How far behind live the replay playhead is, in seconds. 0 is the live edge.</summary>
    public double ReplayBack => HasReplayPreview ? _previewReplayBack : _replayBack;

    /// <summary>How far behind its fixed live edge the on-air replay playhead is, even while a
    /// newer replay is being prepared in the preview. Auto Clip follows this, not the preview.</summary>
    public double OnAirReplayBack => _replayBack;

    /// <summary>How much recorded material the scrubber covers, in seconds (up to two minutes).</summary>
    public double ReplayDepth => HasReplayPreview ? _previewReplayDepth : _replayDepth;

    /// <summary>The playlist currently running, or null when a clip was cued on its own.</summary>
    public MediaPlaylist? ActivePlaylist => _playlist;

    public int PlaylistPosition => _playlistIndex;

    /// <summary>Folder shown in the docks; null means every folder. Shared so all panels agree.</summary>
    public string? FolderFilter { get; private set; }

    /// <summary>The clips the dock should show, honouring the folder filter.</summary>
    public IReadOnlyList<MediaEntry> VisibleLibrary =>
        FolderFilter is null
            ? Library.ToArray()
            : Library.Where(e => string.Equals(MediaLibrary.NormalizeFolder(e.Folder), FolderFilter, StringComparison.OrdinalIgnoreCase)).ToArray();

    /// <summary>Every folder on the shelf: ones that hold clips plus ones created empty.</summary>
    public IReadOnlyList<string> Folders => _folders.Concat(MediaLibrary.Folders(Library))
        .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();

    public bool IsPlaying => (HasReplayPreview ? _previewReplayPlaying : _playing) || _backgroundPlaying;

    public double Position
    {
        get
        {
            // A replay has no transport player: its playhead is the decoder's frame count.
            if (HasReplayPreview) return _previewReplay?.Position ?? 0;
            if (IsReplaying) return _replay.Position;
            if (Current is null && _backgroundAudio is not null)
            {
                if (RoutedRouterFor(_backgroundAudio) is { IsPlaying: true } routed) return routed.Position;
                try { return Math.Max(0, _background.Position.TotalSeconds); } catch { return 0; }
            }
            try { return Math.Max(0, _player.Position.TotalSeconds); } catch { return 0; }
        }
    }

    public double Duration => HasReplayPreview && _previewReplay?.Duration > 0 ? _previewReplay.Duration
        : IsReplaying && _replay.Duration > 0 ? _replay.Duration
        : Current is null && _backgroundAudio is not null ? _backgroundDuration : _duration;

    /// <summary>Raised when the library or the selection changes.</summary>
    public event Action? StateChanged;

    /// <summary>Raised as the playhead moves, so only the transport redraws on every tick.</summary>
    public event Action? TransportChanged;

    /// <summary>Raised when a thumbnail becomes available for the given path.</summary>
    public event Action<string>? ThumbnailReady;

    /// <summary>Raised on the UI thread whenever any camera's capture health changes.</summary>
    public event Action<CameraHealth>? CameraHealthChanged;

    /// <summary>Status-bar style message for whichever dock is active.</summary>
    public event Action<string>? Status;

    /// <summary>Lets a dock post a message without raising the event itself.</summary>
    public void Report(string message) => Status?.Invoke(message);

    public ImageSource? Thumbnail(MediaEntry entry)
    {
        if (_thumbs.TryGetValue(entry.Path, out var cached)) return cached;
        if (entry.IsImage && File.Exists(entry.Path))
        {
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 640;
                image.UriSource = new Uri(entry.Path);
                image.EndInit();
                image.Freeze();
                _thumbs[entry.Path] = image;
                return image;
            }
            catch { return null; }
        }
        QueueThumbnail(entry);
        return null;
    }

    public bool HasThumbnail(MediaEntry entry) => _thumbs.ContainsKey(entry.Path);

    public void BeginScrub() => _scrubbing = true;

    public void EndScrub() => _scrubbing = false;

    /// <summary>Adds a folder to the shelf even before anything is filed in it.</summary>
    public string CreateFolder(string? folder)
    {
        var normalized = MediaLibrary.NormalizeFolder(folder);
        if (normalized.Length == 0) return "";
        if (_folders.Contains(normalized, StringComparer.OrdinalIgnoreCase)) return normalized;
        _folders.Add(normalized);
        Save();
        StateChanged?.Invoke();
        Status?.Invoke($"FOLDER CREATED · {normalized}");
        return normalized;
    }

    /// <summary>
    /// Clears the organisation for a new game: no folders, no playlists, every clip unfiled. The
    /// imported media itself is kept — a new game is a blank slate for the production, not a reason
    /// to throw away the operator's asset library.
    /// </summary>
    public void ResetOrganization()
    {
        Stop(keepStatus: true);
        Playlists.Clear();
        _folders.Clear();
        for (var index = 0; index < Library.Count; index++)
            if (!Library[index].IsPlayerMedia && Library[index].Folder.Length > 0) Library[index] = Library[index] with { Folder = "" };
        RefreshPlayerMedia(notify: false, save: false);
        FolderFilter = null;
        Save();
        StateChanged?.Invoke();
        Status?.Invoke("MEDIA · new game · folders and playlists cleared");
    }

    public void SetFolderFilter(string? folder)
    {
        var normalized = folder is null ? null : MediaLibrary.NormalizeFolder(folder);
        if (string.Equals(FolderFilter, normalized, StringComparison.OrdinalIgnoreCase)) return;
        FolderFilter = normalized;
        StateChanged?.Invoke();
    }

    public void Seek(double seconds)
    {
        var target = Math.Max(0, seconds);            if (_duration > 0) target = Math.Min(target, _duration);
        _seekTarget = target;
        _seekApply.Stop();
        _seekApply.Start();
        TransportChanged?.Invoke();
    }

    /// <summary>
    /// Notes the last media operation in <c>logs\media-last-action.txt</c>. A decoder that dies
    /// natively leaves no managed traceback; this file says exactly which step it died on.
    /// </summary>
    static void Trace(string message)
    {
        try
        {
            var folder = AppPaths.Combine("logs");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "media-last-action.txt"), $"{DateTimeOffset.Now:O} {message}");
        }
        catch { /* tracing must never interfere with playback */ }
    }

    /// <summary>Applies the latest requested point once the drag has settled.</summary>
    void ApplySeek()
    {
        var target = _seekTarget;
        _pendingSeek = target;
        Trace($"seek {target:0.00}s · {Current?.Label ?? "no clip"} · transport start");
        if (_player.Source is not null)
        {
            try
            {
                // A seek is applied most reliably while paused, so the playing clip is briefly held.
                var resume = _playing;
                if (resume) _player.Pause();
                _player.Position = TimeSpan.FromSeconds(target);
                _pendingSeek = null;
                // Resume one turn later: Play() in the same tick as Position can kill the decoder.
                if (resume) _ui.BeginInvoke(() => { try { _player.Play(); } catch { } });
                Trace($"seek {target:0.00}s · transport moved");
            }
            catch { }
        }
        RoutedRouterFor(Current)?.Seek(target);
        // The picture the operator watches is the scorebug video, not this muted transport player.
        Trace($"seek {target:0.00}s · publishing to the scorebug ({Playback.NowPlaying?.Label ?? "nothing"})");
        Playback.Seek(target);
        TransportChanged?.Invoke();
        Trace($"seek {target:0.00}s · done");
    }

    public void Import(IEnumerable<string> paths, string tag, string? folder = null)
    {
        if (!_applyingSharedPlayback) _deferredSharedPlayback = "";
        var normalized = MediaLibrary.NormalizeTag(tag);
        var folderName = MediaLibrary.NormalizeFolder(folder);
        var added = 0;
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            if (Library.Any(m => string.Equals(m.Path, path, StringComparison.OrdinalIgnoreCase))) continue;
            // A video overlay loops like a stadium screen until the operator says otherwise.
            Library.Add(new MediaEntry(path, normalized, folderName, Loop: MediaLibrary.IsVideoFile(path)));
            added++;
        }
        Save();
        StateChanged?.Invoke();
        Status?.Invoke(added == 0
            ? "MEDIA · those clips are already in the library"
            : $"MEDIA · {Library.Count} clip{(Library.Count == 1 ? "" : "s")} · {added} new in {normalized}{(folderName.Length == 0 ? "" : $" / {folderName}")}");
    }

    /// <summary>
    /// Brings a replay saved by the booth into the same media library as every other clip. Its
    /// marked range, rating, tags and the clock at the in-point travel with it, so the clip can be
    /// searched later instead of becoming an unnamed file in a folder.
    /// </summary>
    public MediaEntry? ImportReplay(string path, ReplaySelection selection)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            Status?.Invoke("REPLAY SAVE · the exported clip was not written");
            return null;
        }
        selection ??= new ReplaySelection();
        selection.Normalize(Math.Max(selection.MarkInBack, selection.MarkOutBack));
        var existing = Library.ToList().FindIndex(entry => string.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase));
        var entry = new MediaEntry(path, MediaLibrary.ReplayTagName, "Replays", Loop: false,
            Name: Path.GetFileName(path))
        {
            ReplayRating = selection.Rating,
            ReplayTags = selection.TagsText,
            ReplayClock = selection.GameClock,
            ReplayPeriod = selection.Period,
            ReplayScore = selection.Score
        };
        if (existing >= 0) Library[existing] = entry;
        else Library.Add(entry);
        Selected = entry;
        Save();
        StateChanged?.Invoke();
        Status?.Invoke($"REPLAY SAVED · {entry.SearchLabel}");
        return entry;
    }

    /// <summary>
    /// Empties the media side of the show: the library, folders and playlists, and whatever is on
    /// air. Used by the dock's Clear button, which also blanks the last camera frame.
    /// </summary>
    public void ClearAll()
    {
        _pendingQuickMedia = null;
        Stop(keepStatus: true);
        Playlists.Clear();
        _folders.Clear();
        Library.Clear();
        // Player media is part of the roster, not the removable library, so it comes straight back.
        RefreshPlayerMedia(notify: false, save: false);
        FolderFilter = null;
        Selected = null;
        Current = null;
        CameraEntry = null;
        Save();
        StateChanged?.Invoke();
        Status?.Invoke("MEDIA CLEARED · library, folders, playlists and the screen are empty");
    }

    /// <summary>
    /// Takes every media cue off every live output at once: all file clips on every tag, images,
    /// replays on air or staged, background audio, live cameras and live microphones. Nothing in
    /// the library, its folders or the playlists is removed. The published layouts stay visible.
    /// </summary>
    public void ClearLiveOutputs() => ClearOffAir(
        "ALL LIVE MEDIA CLEARED · clips, images, replays, audio, cameras and microphones are off every output · library, folders and playlists kept");

    /// <summary>
    /// The Clear button's job: take the media side off air without touching the library. Every
    /// video overlay stops, the live cameras are released and every microphone is muted, so a
    /// camera holding its last frame cannot stay on the scorebug. Clips, folders and playlists stay.
    /// </summary>
    public void ClearOnAir() => ClearOffAir("MEDIA CLEARED OFF AIR · library, folders and playlists kept");

    /// <summary>Shared off-air reset for <see cref="ClearOnAir"/> and <see cref="ClearLiveOutputs"/>.</summary>
    void ClearOffAir(string status)
    {
        _pendingQuickMedia = null;
        // Stop closes the transport, background audio, clip routers, live cameras/microphones,
        // replay decoders and every tagged file cue, and clears the playback cue.
        Stop(keepStatus: true);
        // Clear preview, staged replay and any cue left in the playback layer as well, so nothing
        // waiting in a preview can reappear on a video box after the reset.
        Playback.ClearOnAir();
        Playback.CancelStage();
        Playback.SetPreview(null);
        Playback.Stop();
        StopLiveSources();
        Current = null;
        Selected = null;
        CameraEntry = null;
        MicrophoneEntry = null;
        _backgroundAudio = null;
        _backgroundPlaying = false;
        Save();
        StateChanged?.Invoke();
        Status?.Invoke(status);
    }

    /// <summary>True when the library entry can be removed without breaking a play, cutup or
    /// published cutup. When it is referenced, <paramref name="message"/> names the references.</summary>
    public bool CanRemove(MediaEntry? entry, out string message)
    {
        if (entry is null) { message = "No media selected."; return false; }
        if (entry.IsCamera || entry.IsMicrophone || entry.IsSpeaker || entry.IsScreen)
        {
            message = "";
            return true;
        }
        var clip = (entry.Path ?? "").Trim();
        if (!ReviewAuditWiring.CanDeleteMedia(clip, out message)) return false;
        try
        {
            var archived = ReviewAuditWiring.ArchivedCutups().FirstOrDefault(cutup =>
                cutup.ArchivedClips.Any(path => string.Equals((path ?? "").Trim(), clip, StringComparison.OrdinalIgnoreCase)));
            if (archived is not null)
            {
                message = $"Delete refused: published cutup \"{(string.IsNullOrWhiteSpace(archived.Name) ? archived.CutupId : archived.Name)}\" still references this clip. Remove it from that cutup or re-export it first.";
                return false;
            }
        }
        catch { }
        message = "No play, cutup or published cutup references this clip.";
        return true;
    }

    /// <summary>Removes a library entry. Returns false with a status message when a play, cutup
    /// or published cutup still references the clip, so deleting media cannot break a cutup.</summary>
    public bool Remove(MediaEntry entry)
    {
        if (!CanRemove(entry, out var refusal))
        {
            Status?.Invoke(refusal);
            return false;
        }
        var virtualEntry = entry.IsCamera || entry.IsMicrophone || entry.IsSpeaker || entry.IsScreen;
        Library.Remove(entry);
        foreach (var playlist in Playlists) playlist.Paths.RemoveAll(p => string.Equals(p, entry.Path, StringComparison.OrdinalIgnoreCase));
        if (ReferenceEquals(Selected, entry)) Selected = null;
        if (ReferenceEquals(Current, entry)) Stop();
        Save();
        StateChanged?.Invoke();
        if (!virtualEntry) ReviewAuditWiring.AuditMediaDeleted(entry.Path, entry.Label);
        Status?.Invoke($"REMOVED · {entry.Label}");
        return true;
    }

    public void Retag(MediaEntry entry, string? tag)
    {
        var normalized = MediaLibrary.NormalizeTag(tag);
        if (entry.Tag == normalized)
        {
            Selected = entry;
            StateChanged?.Invoke();
            return;
        }
        var updated = MediaLibrary.Retag(Library, entry, normalized);
        if (updated is null) return;
        ReplaceCurrent(entry, updated);
        Selected = updated;
        Save();
        // A different tag can mean a different speaker: follow it without stopping the clip.
        if (SameClip(Current, updated)) ApplySpeakerGains();
        StateChanged?.Invoke();
        Status?.Invoke($"SOURCE · {updated.Label} → {normalized}");
    }

    /// <summary>Moves the selected clip into a folder (or the unfiled bucket with an empty name).</summary>
    public void MoveToFolder(MediaEntry entry, string? folder)
    {
        var normalized = MediaLibrary.NormalizeFolder(folder);
        if (MediaLibrary.NormalizeFolder(entry.Folder) == normalized)
        {
            Selected = entry;
            StateChanged?.Invoke();
            return;
        }
        var updated = MediaLibrary.MoveToFolder(Library, entry, normalized);
        if (updated is null) return;
        ReplaceCurrent(entry, updated);
        Selected = updated;
        Save();
        StateChanged?.Invoke();
        Status?.Invoke($"FOLDER · {updated.Label} → {updated.FolderLabel}");
    }

    // ---------- a folder as a file ----------

    /// <summary>True when a folder path is this folder or lives somewhere under it.</summary>
    static bool InFolder(string path, string folder) =>
        folder.Length == 0
            ? path.Length == 0
            : string.Equals(path, folder, StringComparison.OrdinalIgnoreCase)
              || path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);

    /// <summary>The folder the operator would export right now, for the dock's button state.</summary>
    public bool CanExportFolder(string? folder)
    {
        var normalized = MediaLibrary.NormalizeFolder(folder);
        return Library.Any(entry => InFolder(MediaLibrary.NormalizeFolder(entry.Folder), normalized))
            || _folders.Any(name => InFolder(name, normalized));
    }

    /// <summary>
    /// Writes a folder, everything under it and the clips inside it to one ScorePlus Folder
    /// (.spf). It is a zip rather than a bare manifest, so the folder really carries its media with
    /// it and round-trips on another machine: nested folders, tags, loops, levels, speakers, cameras.
    /// </summary>
    public bool ExportFolder(string? folderPath, string destination)
    {
        try
        {
            var folder = MediaLibrary.NormalizeFolder(folderPath);
            var manifest = new MediaFolderManifest { Folder = folder };
            foreach (var name in Folders.Where(candidate => InFolder(candidate, folder)))
                if (!manifest.Folders.Contains(name, StringComparer.OrdinalIgnoreCase)) manifest.Folders.Add(name);
            if (folder.Length > 0 && !manifest.Folders.Contains(folder, StringComparer.OrdinalIgnoreCase)) manifest.Folders.Insert(0, folder);

            using (var stream = File.Create(destination))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                var index = 0;
                foreach (var entry in Library.Where(item => InFolder(MediaLibrary.NormalizeFolder(item.Folder), folder)).ToArray())
                {
                    var clip = new MediaFolderClip
                    {
                        Path = entry.IsCamera || entry.IsMicrophone ? entry.Path : "",
                        Tag = entry.Tag,
                        Folder = MediaLibrary.NormalizeFolder(entry.Folder),
                        Loop = entry.Loop,
                        Volume = entry.Volume,
                        AudioDevice = entry.AudioDevice,
                        Name = entry.Name,
                        CameraDevice = entry.CameraDevice,
                        MicrophoneDevice = entry.MicrophoneDevice,
                        Transition = entry.Transition,
                        TransitionSeconds = entry.TransitionSeconds
                    };
                    if (!entry.IsCamera && !entry.IsMicrophone && File.Exists(entry.Path))
                    {
                        clip.File = $"files/{index:000}-{Path.GetFileName(entry.Path)}";
                        var item = archive.CreateEntry(clip.File, CompressionLevel.Optimal);
                        using var target = item.Open();
                        using var source = File.OpenRead(entry.Path);
                        source.CopyTo(target);
                        index++;
                    }
                    manifest.Clips.Add(clip);
                }

                var json = archive.CreateEntry(MediaFolderManifest.FileName, CompressionLevel.Optimal);
                using var writer = new StreamWriter(json.Open());
                writer.Write(JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
            }

            Status?.Invoke($"FOLDER EXPORTED · {(folder.Length == 0 ? "unfiled" : folder)} · {manifest.Clips.Count} clip{(manifest.Clips.Count == 1 ? "" : "s")} → {Path.GetFileName(destination)}");
            return true;
        }
        catch (Exception ex)
        {
            Status?.Invoke($"FOLDER EXPORT FAILED · {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Brings a ScorePlus Folder (.spf) back in. Its clips are unpacked into the library's own
    /// media folder, never over an existing file, and every folder in the manifest is recreated —
    /// nested ones included — before the clips are filed into them.
    /// </summary>
    public bool ImportFolder(string source)
    {
        try
        {
            using var archive = ZipFile.OpenRead(source);
            var manifestEntry = archive.GetEntry(MediaFolderManifest.FileName);
            if (manifestEntry is null)
            {
                Status?.Invoke("FOLDER IMPORT · that file is not a ScorePlus Folder");
                return false;
            }

            MediaFolderManifest? manifest;
            using (var reader = new StreamReader(manifestEntry.Open()))
                manifest = JsonSerializer.Deserialize<MediaFolderManifest>(reader.ReadToEnd());
            if (manifest is null)
            {
                Status?.Invoke("FOLDER IMPORT · its manifest could not be read");
                return false;
            }

            var landing = AppPaths.Combine("media");
            Directory.CreateDirectory(landing);
            foreach (var name in manifest.Folders.Select(MediaLibrary.NormalizeFolder).Where(name => name.Length > 0))
                if (!_folders.Contains(name, StringComparer.OrdinalIgnoreCase)) _folders.Add(name);

            var added = 0;
            foreach (var clip in manifest.Clips)
            {
                var folder = MediaLibrary.NormalizeFolder(clip.Folder);
                if (folder.Length > 0 && !_folders.Contains(folder, StringComparer.OrdinalIgnoreCase)) _folders.Add(folder);

                if (MediaLibrary.CameraIndex(clip.Path) is not null || MediaLibrary.MicrophoneIndex(clip.Path) is not null)
                {
                    if (Library.Any(entry => string.Equals(entry.Path, clip.Path, StringComparison.OrdinalIgnoreCase))) continue;
                    Library.Add(new MediaEntry(clip.Path, MediaLibrary.NormalizeTag(clip.Tag), folder, clip.Loop,
                        Math.Clamp(clip.Volume, 0, 1), clip.AudioDevice, clip.Name, clip.CameraDevice, clip.MicrophoneDevice)
                    { Transition = MediaLibrary.NormalizeTransition(clip.Transition), TransitionSeconds = MediaLibrary.NormalizeTransitionSeconds(clip.TransitionSeconds) });
                    added++;
                    continue;
                }

                var zipEntry = string.IsNullOrWhiteSpace(clip.File) ? null : archive.GetEntry(clip.File);
                if (zipEntry is null) continue;
                var name = Path.GetFileName(zipEntry.FullName);
                if (string.IsNullOrWhiteSpace(name)) continue;
                var target = UniqueFile(landing, name);
                zipEntry.ExtractToFile(target, true);
                Library.Add(new MediaEntry(target, MediaLibrary.NormalizeTag(clip.Tag), folder, clip.Loop,
                    Math.Clamp(clip.Volume, 0, 1), clip.AudioDevice, clip.Name, clip.CameraDevice)
                { Transition = MediaLibrary.NormalizeTransition(clip.Transition), TransitionSeconds = MediaLibrary.NormalizeTransitionSeconds(clip.TransitionSeconds) });
                added++;
            }

            var landed = MediaLibrary.NormalizeFolder(manifest.Folder);
            if (landed.Length > 0) FolderFilter = landed;
            Save();
            StateChanged?.Invoke();
            Status?.Invoke(added == 0
                ? "FOLDER IMPORT · that folder is already in the library"
                : $"FOLDER IMPORTED · {(landed.Length == 0 ? "unfiled" : landed)} · {added} clip{(added == 1 ? "" : "s")}");
            return true;
        }
        catch (Exception ex)
        {
            Status?.Invoke($"FOLDER IMPORT FAILED · {ex.Message}");
            return false;
        }
    }

    /// <summary>A name in the media folder nothing else uses, so an import never overwrites a clip.</summary>
    static string UniqueFile(string directory, string name)
    {
        var target = Path.Combine(directory, name);
        if (!File.Exists(target)) return target;
        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        for (var attempt = 1; attempt < 1000; attempt++)
        {
            target = Path.Combine(directory, $"{stem}-{attempt}{extension}");
            if (!File.Exists(target)) return target;
        }
        return Path.Combine(directory, $"{Guid.NewGuid():N}{extension}");
    }

    /// <summary>Chooses the animation used when this clip or camera replaces the previous cue.</summary>
    public void SetClipTransition(MediaEntry entry, string? transition)
    {
        entry = Resolve(entry);
        var updated = entry with { Transition = MediaLibrary.NormalizeTransition(transition) };
        if (string.Equals(entry.Transition, updated.Transition, StringComparison.Ordinal)) return;
        var index = Library.IndexOf(entry);
        if (index < 0) index = Library.ToList().FindIndex(item => string.Equals(item.Path, entry.Path, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return;
        Library[index] = updated;
        if (SameClip(Current, updated)) Current = updated;
        if (SameClip(CameraEntry, updated)) CameraEntry = updated;
        if (SameClip(Selected, updated)) Selected = updated;
        Playback.UpdateEntry(updated);
        Save();
        StateChanged?.Invoke();
        Status?.Invoke($"SWITCH · {updated.Label} → {updated.Transition}");
    }

    /// <summary>
    /// Gives a library cue a video switch: the clip is already underneath, so the file plays over
    /// the picture and reveals it when it ends. Null or blank removes it and the preset comes back.
    /// </summary>
    public void SetClipSwitchVideo(MediaEntry entry, string? path, double cutSeconds = 0)
    {
        entry = Resolve(entry);
        if (entry.IsSpeaker || entry.IsMicrophone) return;
        var normalized = string.IsNullOrWhiteSpace(path) ? null : path.Trim();
        var cut = Math.Clamp(double.IsFinite(cutSeconds) ? cutSeconds : 0, 0, 30);
        if (string.Equals(entry.SwitchVideoPath, normalized, StringComparison.OrdinalIgnoreCase)
            && Math.Abs(entry.SwitchVideoCutSeconds - cut) < 0.001) return;
        var updated = entry with { SwitchVideoPath = normalized, SwitchVideoCutSeconds = cut };
        var index = Library.IndexOf(entry);
        if (index < 0) index = Library.ToList().FindIndex(item => string.Equals(item.Path, entry.Path, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return;
        Library[index] = updated;
        if (SameClip(Current, updated)) Current = updated;
        if (SameClip(CameraEntry, updated)) CameraEntry = updated;
        if (SameClip(Selected, updated)) Selected = updated;
        Playback.UpdateEntry(updated);
        Save();
        StateChanged?.Invoke();
        Status?.Invoke(normalized is null
            ? $"SWITCH · {updated.Label} → {updated.Transition}"
            : $"SWITCH · {updated.Label} → video {System.IO.Path.GetFileName(normalized)}");
    }

    /// <summary>Sets how long this clip's or camera's switch animation runs.</summary>
    public void SetClipTransitionSeconds(MediaEntry entry, double seconds)
    {
        entry = Resolve(entry);
        var duration = MediaLibrary.NormalizeTransitionSeconds(seconds);
        if (Math.Abs(entry.TransitionSeconds - duration) < 0.001) return;
        var updated = entry with { TransitionSeconds = duration };
        var index = Library.IndexOf(entry);
        if (index < 0) index = Library.ToList().FindIndex(item => string.Equals(item.Path, entry.Path, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return;
        Library[index] = updated;
        if (SameClip(Current, updated)) Current = updated;
        if (SameClip(CameraEntry, updated)) CameraEntry = updated;
        if (SameClip(Selected, updated)) Selected = updated;
        Playback.UpdateEntry(updated);
        Save();
        StateChanged?.Invoke();
        Status?.Invoke($"SWITCH · {updated.Label} → {updated.Transition} · {duration:0.##}s");
    }

    /// <summary>Turns this one clip's own loop on or off.</summary>
    public void SetClipLoop(MediaEntry entry, bool loop)
    {
        var updated = MediaLibrary.SetLoop(Library, entry, loop);
        if (updated is null) return;
        ReplaceCurrent(entry, updated);
        Selected = updated;
        Save();
        StateChanged?.Invoke();
        Status?.Invoke($"LOOP {(loop ? "ON" : "OFF")} · {updated.Label}");
    }

    /// <summary>
    /// The library's current record for this clip. A tile or a second panel can hold a stale copy
    /// after an edit; editing by path means the change always lands on the live record instead of
    /// silently doing nothing (which is what made a chosen speaker snap back to Default).
    /// </summary>
    MediaEntry Resolve(MediaEntry entry) =>
        Library.FirstOrDefault(m => string.Equals(m.Path, entry.Path, StringComparison.OrdinalIgnoreCase)) ?? entry;

    static bool SameClip(MediaEntry? a, MediaEntry b) =>
        a is not null && string.Equals(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);

    // A cue is on air by tag as well as path: the same file can appear in two video boxes under two
    // tags, and toggling one box must not stop the other.
    static bool SameAiringCue(MediaEntry? a, MediaEntry b) =>
        SameClip(a, b) && string.Equals(MediaLibrary.NormalizeTag(a!.Tag), MediaLibrary.NormalizeTag(b.Tag), StringComparison.OrdinalIgnoreCase);

    /// <summary>Turns this clip's own output level, in place, without restarting the picture.</summary>
    public void SetClipVolume(MediaEntry entry, double volume)
    {
        entry = Resolve(entry);
        var updated = MediaLibrary.SetVolume(Library, entry, volume);
        if (updated is null) return;
        // A level change must never move the playhead, so the record is swapped in place.
        if (SameClip(Current, updated)) Current = updated;
        if (SameClip(Selected, updated)) Selected = updated;
        Playback.UpdateEntry(updated);
        Save();
        // A level change moves the level only: no cue is restarted and no playhead moves.
        if (IsCueOnAir(updated)) SyncCueAudio(updated);
        // A live microphone is monitored by its feed, so its own level is set there.
        if (updated.IsMicrophone && SameClip(Current, updated)) _microphone?.SetVolume(updated.Volume * SpeakerGain(updated));
        // A speaker item is a bus: its slider is the house level for everything its tag carries.
        if (updated.IsSpeaker) ApplySpeakerGains();
        Playback.RefreshAudio();
        StateChanged?.Invoke();
        Status?.Invoke($"VOLUME {updated.VolumePercent}% · {updated.Label}");
    }

    /// <summary>Sends this clip's sound to a chosen speaker, or back to the Windows default.</summary>
    public void SetClipAudioDevice(MediaEntry entry, string? deviceId)
    {
        entry = Resolve(entry);
        var updated = MediaLibrary.SetAudioDevice(Library, entry, deviceId);
        if (updated is null) return;
        if (SameClip(Current, updated)) Current = updated;
        if (SameClip(Selected, updated)) Selected = updated;
        Playback.UpdateEntry(updated);
        Save();
        var (target, targetGain) = OutputFor(updated);
        if (SameClip(Current, updated) && updated.IsMicrophone)
        {
            // Moving a live mic to another output re-opens its monitor; the capture stays live.
            _microphone?.SetOutput(target);
            _microphone?.SetVolume(updated.Volume * targetGain);
            Playback.ReportAudio(target, targetGain);
            Status?.Invoke($"OUTPUT · {updated.Label} → {updated.AudioLabel}");
            return;
        }
        string? failure = null;
        if (IsCueOnAir(updated) && !updated.IsSpeaker && !updated.IsMicrophone)
        {
            // Picking another speaker moves the sound without touching the playhead. A speaker that
            // is not connected leaves this clip silent and says why, instead of playing it on
            // whichever other speaker happens to be switched on.
            StopClipRouter(updated);
            SyncCueAudio(updated);
            if (_clipRouters.TryGetValue(ClipKey(updated), out var moved)) failure = moved.Router.LastError;
        }
        Playback.RefreshAudio();
        StateChanged?.Invoke();
        Status?.Invoke(failure is not null
            ? $"OUTPUT ERROR · {failure}"
            : $"OUTPUT · {updated.Label} → {updated.AudioLabel}");
    }

    // ---------- live camera ----------

    /// <summary>Adds a capture device to the library once, tagged so a scorebug element can show it.</summary>
    public MediaEntry AddCamera(int index, string? tag = null)
    {
        var path = MediaLibrary.CameraPath(index);
        var existing = Library.FirstOrDefault(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            Selected = existing;
            StateChanged?.Invoke();
            Status?.Invoke($"{existing.Label} is already in the library · source {existing.Tag}");
            return existing;
        }
        var entry = new MediaEntry(path, MediaLibrary.NormalizeTag(string.IsNullOrWhiteSpace(tag) ? "Camera" : tag));
        Library.Add(entry);
        Selected = entry;
        Save();
        StateChanged?.Invoke();
        Status?.Invoke($"CAMERA ADDED · {entry.Label} · source {entry.Tag}");
        return entry;
    }

    /// <summary>
    /// Adds a microphone to the library. It behaves like a camera item — one entry, cued from the
    /// dock, with its own level and output — but it carries sound only, so no video box ever fills.
    /// </summary>
    public MediaEntry AddMicrophone(int index, string? tag = null)
    {
        var path = MediaLibrary.MicrophonePath(index);
        var existing = Library.FirstOrDefault(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            Selected = existing;
            StateChanged?.Invoke();
            Status?.Invoke($"{existing.Label} is already in the library");
            return existing;
        }
        Library.Add(new MediaEntry(path, MediaLibrary.NormalizeTag(string.IsNullOrWhiteSpace(tag) ? "Microphone" : tag)));
        var entry = Library[^1];
        Selected = entry;
        Save();
        StateChanged?.Invoke();
        Status?.Invoke($"MICROPHONE ADDED · {entry.Label}");
        return entry;
    }

    /// <summary>
    /// Adds a speaker bus to the library. A speaker item owns an output device and a level; every
    /// clip or microphone sent to that device is scaled by that level.
    /// </summary>
    public MediaEntry AddSpeaker(int index, string? tag = null)
    {
        var path = MediaLibrary.SpeakerPath(index);
        var existing = Library.FirstOrDefault(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            Selected = existing;
            StateChanged?.Invoke();
            Status?.Invoke($"{existing.Label} is already in the library");
            return existing;
        }
        var devices = AudioRouter.Devices();
        var device = index < devices.Count ? devices[index] : devices.FirstOrDefault();
        Library.Add(new MediaEntry(path, MediaLibrary.NormalizeTag(string.IsNullOrWhiteSpace(tag) ? "Speaker" : tag),
            Name: device?.Name, AudioDevice: device?.Id));
        var entry = Library[^1];
        Selected = entry;
        Save();
        StateChanged?.Invoke();
        Status?.Invoke($"SPEAKER ADDED · {entry.Label}");
        return entry;
    }

    /// <summary>
    /// Adds a desktop to the library as a media piece. It is a video source like a camera: it
    /// routes by tag, it goes on air like anything else, and a video element shows it.
    /// </summary>
    public MediaEntry AddScreen(int index, string? tag = null)
    {
        var path = MediaLibrary.ScreenPath(index);
        var existing = Library.FirstOrDefault(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            Selected = existing;
            StateChanged?.Invoke();
            Status?.Invoke($"{existing.Label} is already in the library");
            return existing;
        }
        var entry = new MediaEntry(path, MediaLibrary.NormalizeTag(string.IsNullOrWhiteSpace(tag) ? "Screen" : tag));
        Library.Add(entry);
        Selected = entry;
        // A screen only needs its capture running while something can show it.
        ScreenFeed.Get(entry.ScreenIndex).Start();
        Save();
        StateChanged?.Invoke();
        Status?.Invoke($"SCREEN ADDED · {entry.Label} · source {entry.Tag}");
        return entry;
    }

    /// <summary>The monitors a screen item can capture.</summary>
    public IReadOnlyList<ScreenDevice> Screens() => ScreenFeed.Screens();

    /// <summary>
    /// Renames any library item — a clip, a camera, a microphone, a speaker bus or a screen — so
    /// the multiview, the replay booth and the macro board all read the show's own words.
    /// </summary>
    public void Rename(MediaEntry entry, string? name)
    {
        entry = Resolve(entry);
        var updated = MediaLibrary.Rename(Library, entry, name);
        if (updated is null) return;
        if (SameClip(Selected, updated)) Selected = updated;
        if (SameClip(Current, updated)) Current = updated;
        Playback.UpdateEntry(updated);
        Save();
        StateChanged?.Invoke();
        Status?.Invoke($"RENAMED · {updated.Label}");
    }

    /// <summary>Names the microphone that carries a camera's sound, or clears it.</summary>
    public void SetCameraMicrophone(MediaEntry camera, string? microphonePath)
    {
        camera = Resolve(camera);
        var updated = MediaLibrary.SetMicrophoneLink(Library, camera, microphonePath);
        if (updated is null) return;
        if (SameClip(Selected, updated)) Selected = updated;
        Save();
        StateChanged?.Invoke();
        Status?.Invoke(string.IsNullOrWhiteSpace(updated.MicrophoneLink)
            ? $"CAMERA · {updated.Label} has no microphone"
            : $"CAMERA · {updated.Label} listens to {Library.FirstOrDefault(item => string.Equals(item.Path, updated.MicrophoneLink, StringComparison.OrdinalIgnoreCase))?.Label ?? updated.MicrophoneLink}");
    }

    /// <summary>The microphone item a camera names, or null.</summary>
    public MediaEntry? MicrophoneFor(MediaEntry camera) =>
        string.IsNullOrWhiteSpace(camera.MicrophoneLink)
            ? null
            : Library.FirstOrDefault(item => item.IsMicrophone
                && string.Equals(item.Path, camera.MicrophoneLink, StringComparison.OrdinalIgnoreCase));

    /// <summary>The show's master level, 0–1.</summary>
    public double MasterVolume => Math.Clamp(_preferences.MediaMasterVolume, 0, 1);

    /// <summary>
    /// One slider for the whole room: it scales every bus and every clip at once, while each bus
    /// keeps its own balance underneath it. Nothing restarts; only levels move.
    /// </summary>
    public void SetMasterVolume(double volume)
    {
        volume = Math.Clamp(double.IsFinite(volume) ? volume : 1, 0, 1);
        if (Math.Abs(_preferences.MediaMasterVolume - volume) < 0.0005) return;
        _preferences.MediaMasterVolume = volume;
        PreferencesStore.Save(_preferences);
        ApplySpeakerGains();
        StateChanged?.Invoke();
        Status?.Invoke($"MASTER VOLUME {Math.Round(volume * 100)}%");
    }

    /// <summary>
    /// The live level of one library item, 0–1. A speaker bus reads its own output device; a
    /// microphone reads its capture; a clip reads the speaker it is going to. The dock draws this
    /// beside the item and the program preview draws the master mix.
    /// </summary>
    public double LevelFor(MediaEntry entry)
    {
        // A speaker bus only shows what the show is sending through it. Its device loopback also
        // hears the rest of the machine, so an unmuted but idle bus would dance to unrelated sound;
        // a switched-off bus never shows anything at all.
        if (entry.IsSpeaker)
        {
            if (entry.SpeakerMuted) return 0;
            // Every cue on the bus counts, not only the newest: two videos can share one speaker.
            var carries = IsPlaying && OnAirCues().Any(cue => !cue.IsSpeaker && !cue.IsMicrophone
                && string.Equals(SpeakerBusFor(cue)?.Path, entry.Path, StringComparison.OrdinalIgnoreCase));
            return carries ? SoundLevelMeter.ReadDevice(entry.AudioDevice) : 0;
        }
        // A microphone is an input, not an output. A loopback capture of a capture device reads
        // silence, which is why a camera's sound bar never moved. The feed that listens to the
        // microphone already measures its true input level, so read that instead.
        if (entry.IsMicrophone) return MicrophoneFeed.Get(entry.MicrophoneIndex).ReadLevel();
        // A clip only has a level while it is playing. Reading its speaker's loopback when it is
        // idle showed the rest of the machine's sound, which made a paused clip look live.
        if (!IsOnAir(entry) || !IsPlaying) return 0;
        // A switched-off speaker, or one that could not be opened, makes this clip silent: its bar
        // must stay empty until that speaker is switched back on.
        if (Playback.GainFor(entry) <= 0 || Playback.AudioFailedFor(entry)) return 0;
        // A routed cue has its own stream, so its bar reads exactly its own samples and never the
        // other video that happens to share the speaker.
        if (RoutedRouterFor(entry) is { IsPlaying: true } routed) return Math.Clamp(routed.Level, 0, 1);
        // A cue still on the default output has no stream of its own. Measure that device only
        // while this cue is alone there; otherwise the bar would show another clip's sound.
        var sharingOutput = OnAirCues().Any(cue => !cue.IsSpeaker && !cue.IsMicrophone && !cue.IsCamera
            && !string.Equals(ClipKey(cue), ClipKey(entry), StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(OutputFor(cue).Device));
        return sharingOutput ? 0 : SoundLevelMeter.ReadDevice(entry.AudioDevice);
    }

    /// <summary>
    /// True when a library item is actually making sound, so the dock can show its bar. A clip whose
    /// speaker is switched off, or whose chosen speaker is not connected, shows no bar at all until
    /// that speaker is back on — the bar is not just a playback indicator.
    /// </summary>
    public bool ClipAudible(MediaEntry entry)
    {
        if (entry.IsSpeaker)
        {
            if (!IsOnAir(entry) || entry.SpeakerMuted) return false;
            // A bus only shows a bar while it is actually carrying one of the cues on air.
            return IsPlaying && OnAirCues().Any(cue => !cue.IsSpeaker && !cue.IsMicrophone
                && string.Equals(SpeakerBusFor(cue)?.Path, entry.Path, StringComparison.OrdinalIgnoreCase));
        }
        if (entry.IsMicrophone) return IsOnAir(entry);
        if (entry.IsCamera) return false;
        return IsOnAir(entry) && IsPlaying
            && Playback.GainFor(entry) > 0 && !Playback.AudioFailedFor(entry);
    }

    /// <summary>
    /// Mutes or unmutes one speaker bus without touching the level it keeps. A macro step uses
    /// this so a talkback or arena feed can be silenced and brought back at the same level.
    /// </summary>
    public bool SetSpeakerMuted(MediaEntry entry, bool muted)
    {
        entry = Resolve(entry);
        if (!entry.IsSpeaker) return false;
        if (entry.SpeakerMuted == muted) return true;
        var updated = MediaLibrary.SetSpeakerMuted(Library, entry, muted);
        if (updated is null) return false;
        Selected = updated;
        ApplySpeakerGains();
        Save();
        StateChanged?.Invoke();
        Status?.Invoke(updated.SpeakerMuted
            ? $"SPEAKER OFF · {updated.Label} · level kept at {updated.VolumePercent}%"
            : $"SPEAKER ON · {updated.Label} · {updated.VolumePercent}%");
        return true;
    }

    /// <summary>Every output device the show is using, for the master mix's own bar.</summary>
    public IReadOnlyList<string?> AudioDevicesInUse =>
        Library.Where(entry => entry.IsSpeaker || entry.IsMicrophone || !string.IsNullOrWhiteSpace(entry.AudioDevice))
            .Select(entry => entry.AudioDevice).Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>The output devices a speaker item can be routed to.</summary>
    public IReadOnlyList<AudioRouter.OutputDevice> SpeakerDevices() => AudioRouter.Devices();

    /// <summary>Renames a speaker bus and points it at another output device.</summary>
    public void SetSpeakerOutput(MediaEntry entry, string? name, string? deviceId)
    {
        entry = Resolve(entry);
        var updated = MediaLibrary.SetName(Library, entry, name);
        if (updated is null) return;
        updated = MediaLibrary.SetAudioDevice(Library, updated, deviceId);
        if (updated is null) return;
        if (SameClip(Selected, updated)) Selected = updated;
        Save();
        // Clips already playing on that bus follow it to its new device, or fall silent with it.
        ApplySpeakerGains();
        StateChanged?.Invoke();
        Status?.Invoke($"SPEAKER · {updated.Label} → {updated.AudioLabel}");
    }

    /// <summary>True when the library has output buses, so a clip's tag decides where it plays.</summary>
    public bool HasSpeakerBuses => Library.Any(entry => entry.IsSpeaker);

    /// <summary>
    /// The speaker bus that carries an item's sound: a bus tagged like the item (or ANY) that is on
    /// air. Null when no bus carries this tag at all, or when the only ones that do are switched off.
    /// </summary>
    public MediaEntry? SpeakerBusFor(MediaEntry entry)
    {
        if (entry.IsSpeaker) return null;
        var tag = MediaLibrary.NormalizeTag(entry.Tag);
        var carrying = Library.Where(bus => bus.IsSpeaker
            && (string.Equals(MediaLibrary.NormalizeTag(bus.Tag), tag, StringComparison.OrdinalIgnoreCase)
                || MediaLibrary.IsAnyTag(bus.Tag))).ToArray();
        if (carrying.Length == 0) return null;
        // More than one bus switched on means the show is running separate feeds. A bus then carries
        // only the clips that name it: an unassigned clip must not be picked up by whichever bus
        // happens to be first, which put the same audio through the wrong speaker.
        if (string.IsNullOrWhiteSpace(entry.AudioDevice)
            && Library.Count(bus => bus.IsSpeakerOnAir) > 1) return null;
        // A bus already pointed at the clip's own device wins, so two buses on one tag stay apart.
        return carrying.FirstOrDefault(bus => bus.IsSpeakerOnAir
                && string.Equals(bus.AudioDevice, entry.AudioDevice, StringComparison.OrdinalIgnoreCase))
            ?? carrying.FirstOrDefault(bus => bus.IsSpeakerOnAir);
    }

    /// <summary>
    /// The bus level an item must pass through: 0 when its speaker is off air or no bus carries its
    /// tag, and 1 when the library has no buses at all, so a show without speakers is unchanged.
    /// A clip that names its own speaker is not gated by another tag's bus.
    /// </summary>
    public double SpeakerGain(MediaEntry entry)
    {
        if (entry.IsSpeaker) return 0;
        // A clip's own speaker is a deliberate choice: it plays there whatever other tags' buses do.
        if (!string.IsNullOrWhiteSpace(entry.AudioDevice)) return MasterVolume;
        // The master scales everything: a show with no buses still has a master level to turn down.
        if (!HasSpeakerBuses) return MasterVolume;
        return SpeakerBusFor(entry) is { } bus ? Math.Clamp(bus.Volume, 0, 1) * MasterVolume : 0;
    }

    /// <summary>
    /// Where an item's sound comes out. The clip's own speaker wins; a bus only carries clips that
    /// do not name a device, so an ANY bus can no longer drag a clip off its chosen output.
    /// </summary>
    (string? Device, double Gain) OutputFor(MediaEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.AudioDevice)) return (entry.AudioDevice, SpeakerGain(entry));
        var bus = SpeakerBusFor(entry);
        return (string.IsNullOrWhiteSpace(bus?.AudioDevice) ? null : bus!.AudioDevice, SpeakerGain(entry));
    }

    /// <summary>Identifies one cue: the same file under two tags is two independent cues.</summary>
    static string ClipKey(MediaEntry entry) =>
        $"{MediaLibrary.NormalizeTag(entry.Tag)}|{entry.Path}".ToLowerInvariant();

    /// <summary>This cue's own speaker stream, when it has one that is playing.</summary>
    AudioRouter? RoutedRouterFor(MediaEntry? entry) =>
        entry is not null && _clipRouters.TryGetValue(ClipKey(entry), out var routed) ? routed.Router : null;

    void StopClipRouter(MediaEntry entry) => StopClipRouter(ClipKey(entry));

    void StopClipRouter(string key)
    {
        if (!_clipRouters.Remove(key, out var routed)) return;
        routed.Router.Stop();
    }

    /// <summary>Stops every speaker stream, for a full stop of the show.</summary>
    void StopAllClipRouters()
    {
        foreach (var routed in _clipRouters.Values) routed.Router.Stop();
        _clipRouters.Clear();
    }

    /// <summary>Every clip currently on air, each cue once: the transport clip, the audio bed and
    /// the tagged files that share the screen with them.</summary>
    IEnumerable<MediaEntry> OnAirCues()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<MediaEntry>();
        if (Current is { } current) candidates.Add(current);
        if (_backgroundAudio is { } bed) candidates.Add(bed);
        candidates.AddRange(Playback.ActiveFiles);
        foreach (var entry in candidates)
            if (!entry.IsCamera && !entry.IsSpeaker && !entry.IsMicrophone && !entry.IsScreen
                && !entry.IsImage && seen.Add(ClipKey(entry)))
                yield return entry;
    }

    bool IsCueOnAir(MediaEntry entry) =>
        OnAirCues().Any(cue => string.Equals(ClipKey(cue), ClipKey(entry), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Sends one cue's sound to a chosen device on its own stream. Several cues can be routed at
    /// once, so a second video on another tag is heard over the first instead of replacing it.
    /// </summary>
    void RouteClipAudio(MediaEntry entry, string device, double volume, double startSeconds = 0)
    {
        var key = ClipKey(entry);
        if (_clipRouters.TryGetValue(key, out var existing)
            && string.Equals(existing.Device, device, StringComparison.OrdinalIgnoreCase)
            && existing.Router.IsPlaying)
        {
            existing.Router.SetVolume(volume);
            return;
        }
        var router = existing.Router ?? new AudioRouter();
        router.Play(entry.Path, device, volume, startSeconds);
        _clipRouters[key] = (router, device);
    }

    /// <summary>
    /// Points one on-air cue's sound at its speaker without restarting the picture. Where it plays
    /// comes from <see cref="OutputFor"/>: the clip's own speaker when it names one, else the bus
    /// that carries its tag. With no speaker at all the cue stays on the player that owns it.
    /// </summary>
    void SyncCueAudio(MediaEntry entry, double? startSeconds = null)
    {
        if (!IsCueOnAir(entry)) return;
        var (device, gain) = OutputFor(entry);
        var volume = Math.Clamp(entry.Volume * gain, 0, 1);
        var isCurrent = Current is { } current && ClipKey(current) == ClipKey(entry);
        var isBed = _backgroundAudio is { } bed && ClipKey(bed) == ClipKey(entry);
        if (string.IsNullOrWhiteSpace(device))
        {
            StopClipRouter(entry);
            Playback.ReportCueAudio(entry, null, entry.Volume, gain);
            if (isCurrent) _player.Volume = entry.IsVideo ? 0 : (float)volume;
            if (isBed) _background.Volume = (float)volume;
            return;
        }
        // Start from where this cue actually is: the players know the transport clip, a routed
        // video on another tag is followed by its own stream.
        var from = startSeconds
            ?? (isCurrent ? Position : isBed ? BackgroundPosition : RoutedRouterFor(entry)?.Position)
            ?? 0;
        RouteClipAudio(entry, device, volume, from);
        var failed = _clipRouters.TryGetValue(ClipKey(entry), out var routed) && routed.Router.LastError is not null;
        Playback.ReportCueAudio(entry, device, entry.Volume, gain, failed);
        // A routed cue is silent in its player and video box; its stream is the sound.
        if (isCurrent) _player.Volume = 0;
        if (isBed) _background.Volume = 0;
    }

    double BackgroundPosition
    {
        get
        {
            try { return Math.Max(0, _background.Position.TotalSeconds); } catch { return 0; }
        }
    }

    /// <summary>
    /// Stops the stream of every cue that has left the air and forgets its mixer state. Runs after
    /// any cue change, so a replaced clip goes quiet while the other tags keep playing.
    /// </summary>
    void PruneClipRouters()
    {
        var onAir = OnAirCues().ToArray();
        var keys = onAir.Select(ClipKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var key in _clipRouters.Keys.Where(key => !keys.Contains(key)).ToArray()) StopClipRouter(key);
        Playback.KeepCueAudio(onAir);
    }

    /// <summary>
    /// Re-applies every speaker bus to what is already on air: a bus switched on opens its clips, a
    /// bus switched off takes them silent, and a moved bus follows to its new device.
    /// </summary>
    void ApplySpeakerGains()
    {
        // Every cue on air is re-pointed at its own speaker, so a bus switching on or off moves
        // only the clips that bus carries, in place, without restarting any of them.
        foreach (var entry in OnAirCues()) SyncCueAudio(entry);
        foreach (var live in _liveMicrophones)
        {
            var entry = Resolve(live);
            MicrophoneFeed.Get(entry.MicrophoneIndex).SetVolume(entry.Volume * SpeakerGain(entry));
        }
    }

    /// <summary>Every capture device the operator can add as a microphone, by Windows' name.</summary>
    public IReadOnlyList<MicrophoneDevice> MicrophoneDevices()
    {
        var found = MicrophoneFeed.NamedDevices().ToList();
        // A microphone that is already open cannot be probed, so the live one is always offered.
        if (_microphone is not null && !found.Any(device => device.Index == _microphone.Index))
            found.Add(new MicrophoneDevice(_microphone.Index, $"Microphone {_microphone.Index + 1}"));
        foreach (var entry in Library.Where(entry => entry.IsMicrophone))
            if (!found.Any(device => device.Index == entry.MicrophoneIndex))
                found.Add(new MicrophoneDevice(entry.MicrophoneIndex, $"Microphone {entry.MicrophoneIndex + 1}"));
        return found.DistinctBy(device => device.Index).OrderBy(device => device.Index).ToArray();
    }

    /// <summary>The capture devices a camera item can be routed to, with the names Windows gives
    /// them, for the routing menu.</summary>
    public IReadOnlyList<CameraDevice> CameraDevices()
    {
        if (_cameraDeviceCache is not null && (DateTime.UtcNow - _cameraDeviceCacheAt).TotalSeconds < 2)
            return _cameraDeviceCache;
        var found = CameraFeed.NamedDevices().ToList();
        // A camera that is already open cannot be probed, so the live one is always offered.
        if (_camera is not null && !found.Any(device => device.Index == _camera.CameraIndex))
            found.Add(new CameraDevice(_camera.CameraIndex, $"Camera {_camera.CameraIndex + 1}"));
        foreach (var entry in Library.Where(entry => entry.IsCamera))
            if (!found.Any(device => device.Index == entry.CameraIndex))
                found.Add(new CameraDevice(entry.CameraIndex, $"Camera {entry.CameraIndex + 1}"));
        var result = found.DistinctBy(device => device.Index).OrderBy(device => device.Index).ToArray();
        _cameraDeviceCache = result;
        _cameraDeviceCacheAt = DateTime.UtcNow;
        return result;
    }

    /// <summary>Renames a camera item; routing is by tag, so the name is purely for the operator.</summary>
    public void RenameCamera(MediaEntry entry, string? name)
    {
        entry = Resolve(entry);
        var updated = MediaLibrary.SetName(Library, entry, name);
        if (updated is null) return;
        if (string.Equals(Current?.Path, updated.Path, StringComparison.OrdinalIgnoreCase)) Current = updated;
        if (string.Equals(CameraEntry?.Path, updated.Path, StringComparison.OrdinalIgnoreCase)) CameraEntry = updated;
        Selected = updated;
        Save();
        StateChanged?.Invoke();
        Status?.Invoke($"CAMERA · {updated.Label}");
    }

    /// <summary>
    /// Sends a camera item to a different capture device. If that item is the one on air, the old
    /// device is released and the new one goes live immediately, so the scorebug keeps showing.
    /// </summary>
    public void RouteCamera(MediaEntry entry, int device)
    {
        entry = Resolve(entry);
        var wasLive = Current?.IsCamera == true && string.Equals(Current.Path, entry.Path, StringComparison.OrdinalIgnoreCase);
        var updated = MediaLibrary.SetCameraDevice(Library, entry, device);
        if (updated is null) return;
        Selected = updated;
        Save();
        if (wasLive)
        {
            StopCamera();
            PlayCamera(updated, null, -1);
        }
        else
        {
            StateChanged?.Invoke();
            Status?.Invoke($"CAMERA · {updated.Label} → device {device + 1}");
        }
    }

    /// <summary>Renames a microphone item without changing which capture device it listens to.</summary>
    public void RenameMicrophone(MediaEntry entry, string? name)
    {
        entry = Resolve(entry);
        var updated = MediaLibrary.SetName(Library, entry, name);
        if (updated is null) return;
        if (SameClip(Current, updated)) Current = updated;
        if (SameClip(MicrophoneEntry, updated)) MicrophoneEntry = updated;
        Selected = updated;
        Save();
        StateChanged?.Invoke();
        Status?.Invoke($"MICROPHONE · {updated.Label}");
    }

    /// <summary>
    /// Sends a microphone item to a different capture device. If that item is on air, the old device
    /// is released and the new one is opened immediately, so changing a commentary mic keeps it live.
    /// </summary>
    public void RouteMicrophone(MediaEntry entry, int device)
    {
        entry = Resolve(entry);
        var wasLive = Current?.IsMicrophone == true && SameClip(Current, entry);
        var updated = MediaLibrary.SetMicrophoneDevice(Library, entry, device);
        if (updated is null) return;
        Selected = updated;
        Save();
        if (wasLive)
        {
            StopMicrophone();
            PlayMicrophone(updated);
        }
        else
        {
            StateChanged?.Invoke();
            Status?.Invoke($"MICROPHONE · {updated.Label} → device {device + 1}");
        }
    }

    /// <summary>
    /// Cues a live camera. There is no file and no duration: the feed paints every scorebug video
    /// element watching this tag, and keeps recording the clips Replay scrubs through.
    /// </summary>
    /// <summary>
    /// Puts a monitor on air. It behaves like a camera cue: the tag decides which video element
    /// shows it, the transport is stopped (there is no clip to play), and the capture thread is
    /// started on the monitor the item points at.
    /// </summary>
    void PlayScreen(MediaEntry entry, MediaPlaylist? playlist, int index)
    {
        PreserveCurrentAudio();
        FinishMainAdRun(completed: false);
        try { _player.Stop(); _player.Close(); } catch { }
        _seekApply.Stop();
        _seekTarget = 0;
        _playlist = playlist;
        _playlistIndex = index;
        ResetReplaySessions();
        _duration = 0;
        _pendingSeek = null;
        Selected = entry;
        Current = entry;
        // A screen is a picture source like a camera: it retires a same-tag camera before taking
        // its own place, and Playback.Start retires same-tag files.
        RetireCamerasWithTag(entry.Tag);
        // Starting a picture source must not roll a video paused on another tag: only this cue's
        // state changes, and the transport flag follows the cue on air.
        Playback.Start(entry);
        Playback.ReportAudio(null, 1);
        StateChanged?.Invoke();
        Status?.Invoke($"SCREEN ON AIR · {entry.Label} · source {entry.Tag} · {ScreenFeed.ScreenName(entry.ScreenIndex)}");
    }

    /// <summary>Points a screen item at another monitor and restarts its capture.</summary>
    public void SetScreenMonitor(MediaEntry entry, int monitor)
    {
        entry = Resolve(entry);
        if (!entry.IsScreen) return;
        var wasOnAir = Playback.IsActive(entry);
        var previous = entry.ScreenIndex;
        var updated = MediaLibrary.SetScreenMonitor(Library, entry, monitor);
        if (updated is null) return;
        if (SameClip(Selected, updated)) Selected = updated;
        if (SameClip(Current, updated)) Current = updated;
        if (previous != updated.ScreenIndex) ScreenFeed.Get(previous).Stop();
        ScreenFeed.Get(updated.ScreenIndex).Start();
        Save();
        if (wasOnAir) Play(updated);
        else
        {
            StateChanged?.Invoke();
            Status?.Invoke($"SCREEN · {updated.Label} → {ScreenFeed.ScreenName(updated.ScreenIndex)}");
        }
    }

    void PlayCamera(MediaEntry entry, MediaPlaylist? playlist, int index)
    {
        _pendingQuickMedia = null;
        // One tag carries one picture. A camera cut over a video or screen wearing the same tag
        // takes that source off air, so the camera is what the audience sees.
        RetireFilesWithTag(entry.Tag);
        // Other live sources stay on air. A camera cue adds this feed rather than replacing the
        // others, so several cameras and microphones can run together.
        PreserveCurrentAudio();
        FinishMainAdRun(completed: false);
        try { _player.Stop(); _player.Close(); } catch { }
        _seekApply.Stop();
        _seekTarget = 0;
        _playlist = playlist;
        _playlistIndex = index;
        // The library selection is the operator's, not the cue's: taking it over made the tag,
        // loop and speaker in the dock jump back to defaults every time the camera went live.
        Current = entry;
        CameraEntry = entry;
        ResetReplaySessions();
        _duration = 0;
        _pendingSeek = null;
        var previous = _liveCameras.ToArray();
        var next = MediaLibrary.CueCamera(previous, entry);
        // Start the incoming feed before releasing the outgoing one. Surfaces keep the previous
        // frame in their image while the new camera opens, so a same-tag cut never shows an empty
        // box; stopping the old feed after the list swap gives the new picture somewhere to land.
        _camera = CameraFeed.Get(entry.CameraIndex);
        _camera.Start();
        _liveCameras.Clear();
        _liveCameras.AddRange(next);
        Playback.SetLiveCameras(_liveCameras);
        var liveDevices = _liveCameras.Select(camera => camera.CameraIndex).ToHashSet();
        foreach (var replaced in previous)
        {
            if (_liveCameras.Any(camera => string.Equals(camera.Path, replaced.Path, StringComparison.OrdinalIgnoreCase))) continue;
            if (liveDevices.Contains(replaced.CameraIndex)) continue;
            try { CameraFeed.Get(replaced.CameraIndex).Stop(); } catch { }
        }
        // The transport flag belongs to the file player, which has no clip here. Going through
        // SetTransportPlaying also moved the shared play state and resumed a video the operator had
        // paused on another tag, which is the bug the preview showed. Only this cue is marked below.
        _playing = true;
        Playback.Start(entry);
        Playback.SetPlayingFor(entry, true);
        StateChanged?.Invoke();
        Status?.Invoke($"LIVE · {entry.Label} · source {entry.Tag}");
    }

    /// <summary>
    /// Cuts to the camera's recording and opens a scrubber over the last two minutes. It starts a
    /// few seconds back, runs like any other clip (play, pause, scrub) and stays until Live is
    /// pressed or it catches up with the live edge. Calling it while a replay is already on air
    /// prepares a second replay in the preview; the audience keeps the first one until Start replay.
    /// </summary>
    public bool BeginReplay(bool keepDeskHandover = false)
    {
        // A one-take video hand-over from the Replay Switch desk belongs to that desk's take. Any
        // other replay (the main Replay button, a macro) goes back to the booth's own hand-over.
        if (!keepDeskHandover)
        {
            _replayTakeVideoSet = false;
            _replayTakeVideoPath = null;
            _replayTakeVideoStart = 0;
            _replayTakeVideoCut = 0;
            _replayTakeVideoKeys = [];
        }
        // The green-outlined tile is the source, not whichever camera happens to be on air. This
        // lets the operator prepare a replay of another camera without touching the current replay
        // or the audience. Replay-on-air falls back to its own camera before the live camera.
        var source = ReplaySource;
        if (source is null)
        {
            Status?.Invoke("REPLAY · select a camera or go live on one first");
            return false;
        }
        var feed = CameraFeed.Get(source.CameraIndex);
        var segments = feed.Snapshot();
        if (segments.Count == 0)
        {
            // A green camera that has never run has no past to replay. Start recording it here so
            // the next Replay press has something to work with; this does not put it on air.
            if (!feed.IsLive)
            {
                feed.Start();
                Status?.Invoke($"REPLAY · {source.Label} is recording now — press Replay again in a few seconds");
                return false;
            }
            Status?.Invoke($"REPLAY · {source.Label} has nothing recorded yet — open its multiview tile or put it on air for a few seconds");
            return false;
        }
        _playlist = null;
        _playlistIndex = -1;
        if (_replayOnAir)
        {
            StartPreviewReplay(segments, source);
            Status?.Invoke($"REPLAY PREVIEW · {source.Label} · the first replay stays on air · drag the bar, then Start replay to switch");
            return true;
        }
        ClosePreviewReplay();
        _replayBuffer.Clear();
        _replayBuffer.AddRange(segments);
        IsReplaying = true;
        _replayIndex = -1;
        _replayCue = ++_replayCueSequence;
        _replayDepth = Math.Min(feed.BufferSeconds, (_replayBuffer[^1].EndsAt - _replayBuffer[0].StartedAt).TotalSeconds);
        // Replay opens frozen on the newest frame and stays paused: the operator drags back to the
        // start of the play, then presses Start replay to run it. Nothing runs on its own, and the
        // audience keeps watching the live camera until it is started.
        _playing = false;
        _replayOnAir = false;
        _onAirReplayEntry = null;
        _onAirReplayCamera = source;
        _replay.Speed = ReplaySpeed;
        Playback.AttachReplay(_replay);
        Playback.AttachPreviewReplay(_replay);
        SeekPrimaryReplay(0);
        // Opening on the newest frame is the player's default, not an operator-chosen playhead.
        _replaySeeked = false;
        StateChanged?.Invoke();
        Status?.Invoke($"REPLAY READY · {source.Label} · in the preview only · drag the bar, then Start replay to go to air");
        return true;
    }

    /// <summary>Opens a second decoder for the preview while the first replay continues on air.</summary>
    void StartPreviewReplay(IReadOnlyList<CameraSegment> segments, MediaEntry camera)
    {
        ClosePreviewReplay();
        var feed = new ReplayFeed(_ui) { Speed = ReplaySpeed };
        _previewReplay = feed;
        BindPreviewReplay(feed);
        _previewReplayBuffer.Clear();
        _previewReplayBuffer.AddRange(segments);
        _previewReplayCamera = camera;
        _previewReplayIndex = -1;
        _previewReplayCue = ++_replayCueSequence;
        _previewReplayDepth = Math.Min(CameraFeed.Get(camera.CameraIndex).BufferSeconds, (_previewReplayBuffer[^1].EndsAt - _previewReplayBuffer[0].StartedAt).TotalSeconds);
        _previewReplayBack = 0;
        _previewReplayPlaying = false;
        _previewReplayEntry = null;
        IsReplaying = true;
        Playback.AttachPreviewReplay(feed);
        SeekPreviewReplay(0);
        _previewReplaySeeked = false;
        StateChanged?.Invoke();
    }

    /// <summary>Runs the replay from wherever the operator has scrubbed to.</summary>
    public bool PlayReplay()
    {
        if (!IsReplaying)
        {
            Status?.Invoke("START REPLAY · press Replay first");
            return false;
        }
        if (HasReplayPreview)
            return PromotePreviewReplay();
        // Start replay only puts the replay on air: it never changes whether it is rolling. A replay
        // the operator left paused goes out as a freeze frame at the frame they paused on, and one
        // they left playing keeps playing. Play/Pause remains the only thing that starts or stops it.
        // Replay opens on the newest frame, which is fifty milliseconds from the end of the newest
        // clip: going to air there would be a freeze frame at the end and, if it rolled, would finish
        // before a frame moved. Step back a few seconds first, but never move a playhead the operator
        // has scrubbed to on purpose.
        if (!_replayOnAir && !_replaySeeked && ReplayDepth > 2 && ReplayBack < 0.5)
            SeekReplay(Math.Min(ReplayDepth - 0.5, 6));
        if (!_replayOnAir)
        {
            _replayOnAir = true;
            _onAirReplayEntry = Current;
            _onAirReplayCamera ??= CameraEntry;
            Playback.AttachReplay(_replay);
            Playback.AttachPreviewReplay(_replay);
            if (!Playback.PromoteStage() && Current is { } current) Playback.Start(current, replayOnAir: true);
            SetTransportPlaying(_playing);
        }
        StateChanged?.Invoke();
        Status?.Invoke(_playing
            ? $"REPLAY ON AIR · playing · {Math.Round(ReplayBack)}s behind live"
            : $"REPLAY ON AIR · paused · press Play to roll it · {Math.Round(ReplayBack)}s behind live");
        return true;
    }

    /// <summary>Takes over the preview replay that is waiting while the older replay is still on air.</summary>
    bool PromotePreviewReplay()
    {
        if (!HasReplayPreview) return false;
        // As with any Start replay, if the operator has not scrubbed, step back from the live edge
        // so the first frame they see is not the end of the recording.
        if (!_previewReplaySeeked && _previewReplayDepth > 2 && _previewReplayBack < 0.5)
            SeekPreviewReplay(Math.Min(_previewReplayDepth - 0.5, 6));
        var incoming = _previewReplay!;
        var entry = _previewReplayEntry;
        var camera = _previewReplayCamera ?? _onAirReplayCamera ?? CameraEntry;
        var outgoing = _replay;
        var playing = _previewReplayPlaying;
        if (entry is null) return false;

        _replayBuffer.Clear();
        _replayBuffer.AddRange(_previewReplayBuffer);
        _replayIndex = _previewReplayIndex;
        _replayBack = _previewReplayBack;
        _replayDepth = _previewReplayDepth;
        _replayCue = _previewReplayCue;
        _playing = playing;
        _onAirReplayEntry = entry;
        _onAirReplayCamera = camera;
        IsReplaying = true;
        _replayOnAir = true;
        Current = entry;

        // Switch the shared audience feed to the prepared decoder before promoting the cue, so the
        // first on-air frame belongs to the new replay rather than the old recording.
        _replay = incoming;
        BindPrimaryReplay(incoming);
        _replaySeeked = _previewReplaySeeked;
        _previewReplaySeeked = false;
        _previewReplay = null;
        _previewReplayBuffer.Clear();
        _previewReplayIndex = -1;
        _previewReplayBack = 0;
        _previewReplayDepth = 0;
        _previewReplayPlaying = false;
        _previewReplayEntry = null;
        _previewReplayCamera = null;
        Playback.AttachReplay(incoming);
        Playback.AttachPreviewReplay(incoming);
        Playback.PromoteStage();
        Playback.Seek(Math.Max(0, incoming.Position));
        SetTransportPlaying(playing);
        try { outgoing.Close(); } catch { }
        try { outgoing.Dispose(); } catch { }
        StateChanged?.Invoke();
        Status?.Invoke(playing
            ? $"REPLAY ON AIR · switched to the new replay · {Math.Round(_replayBack)}s behind live"
            : $"REPLAY ON AIR · new replay paused · press Play to roll it · {Math.Round(_replayBack)}s behind live");
        return true;
    }

    /// <summary>Moves the replay playhead to a point measured back from the live edge.</summary>
    public void SeekReplay(double secondsBack)
    {
        if (!IsReplaying) return;
        if (HasReplayPreview) SeekPreviewReplay(secondsBack);
        else SeekPrimaryReplay(secondsBack);
    }

    /// <summary>Moves the replay playhead to a real recording time, clamped to what this replay
    /// holds. The Replay Switch uses this so a fill taken from the desk starts on the same moment
    /// its preview showed, even when the camera kept recording in the meantime.</summary>
    public bool SeekReplayToMoment(DateTimeOffset moment)
    {
        if (!IsReplaying) return false;
        var buffer = HasReplayPreview ? _previewReplayBuffer : _replayBuffer;
        if (buffer.Count == 0) return false;
        var oldest = buffer[0].StartedAt;
        var newest = buffer[^1].EndsAt;
        var target = moment < oldest ? oldest : moment > newest ? newest : moment;
        var depth = Math.Min(CameraFeed.ReplayWindowSeconds, Math.Max(0, (newest - oldest).TotalSeconds));
        SeekReplay(Math.Clamp((newest - target).TotalSeconds, 0, depth));
        return true;
    }

    void SeekPrimaryReplay(double secondsBack)
    {
        if (_replayBuffer.Count == 0) return;
        var back = Math.Clamp(double.IsFinite(secondsBack) ? secondsBack : 0, 0, _replayDepth);
        var target = _replayBuffer[^1].EndsAt.AddSeconds(-back);
        var index = _replayBuffer.FindIndex(segment => target < segment.EndsAt);
        if (index < 0) index = _replayBuffer.Count - 1;
        var segment = _replayBuffer[index];
        var offset = Math.Clamp((target - segment.StartedAt).TotalSeconds, 0, Math.Max(0, segment.Seconds - 0.05));
        _replayBack = back;
        _replaySeeked = true;
        OpenReplaySegment(index, offset, _playing);
        TransportChanged?.Invoke();
    }

    void SeekPreviewReplay(double secondsBack)
    {
        if (_previewReplayBuffer.Count == 0) return;
        var back = Math.Clamp(double.IsFinite(secondsBack) ? secondsBack : 0, 0, _previewReplayDepth);
        var target = _previewReplayBuffer[^1].EndsAt.AddSeconds(-back);
        var index = _previewReplayBuffer.FindIndex(segment => target < segment.EndsAt);
        if (index < 0) index = _previewReplayBuffer.Count - 1;
        var segment = _previewReplayBuffer[index];
        var offset = Math.Clamp((target - segment.StartedAt).TotalSeconds, 0, Math.Max(0, segment.Seconds - 0.05));
        _previewReplayBack = back;
        _previewReplaySeeked = true;
        OpenPreviewReplaySegment(index, offset, _previewReplayPlaying);
        TransportChanged?.Invoke();
    }

    /// <summary>The synthetic cue for one recorded segment. The replay arrives on its own switch
    /// animation, or follows the camera's when the booth is set to Follow camera. A Replay Switch
    /// fill can also send a saved video transition, with its own mark in, cut beat and chroma keys.</summary>
    MediaEntry CreateReplayEntry(CameraSegment segment, int cue, MediaEntry? camera)
    {
        // A replay can arrive on its own animation, set in the booth or on the fill, or follow the
        // camera it came from. All of it travels on the cue, so previews and the audience see the
        // same switch. A Cut is always a hard cut: no switch video and no fade hide it.
        var own = ReplaySwitchTransition;
        var followsCamera = string.Equals(own, "Camera", StringComparison.OrdinalIgnoreCase);
        var sourceCamera = camera ?? CameraEntry;
        var transition = followsCamera
            ? MediaLibrary.NormalizeTransition(sourceCamera?.Transition)
            : own;
        var seconds = followsCamera
            ? MediaLibrary.NormalizeTransitionSeconds(sourceCamera?.TransitionSeconds ?? MediaLibrary.DefaultTransitionSeconds)
            : ReplaySwitchTransitionSeconds;
        string? videoPath;
        double videoStart, videoCut;
        List<ChromaKeySpec> videoKeys;
        if (followsCamera)
        {
            videoPath = sourceCamera?.SwitchVideoPath;
            videoStart = sourceCamera?.SwitchVideoStartSeconds ?? 0;
            videoCut = sourceCamera?.SwitchVideoCutSeconds ?? 0;
            videoKeys = (sourceCamera?.SwitchVideoChromaKeys ?? []).Select(key => key.Copy()).ToList();
        }
        else if (_replayTakeVideoSet)
        {
            videoPath = _replayTakeVideoPath;
            videoStart = _replayTakeVideoStart;
            videoCut = _replayTakeVideoCut;
            videoKeys = _replayTakeVideoKeys.Select(key => key.Copy()).ToList();
        }
        else
        {
            videoPath = ReplaySwitchVideo;
            videoStart = 0;
            videoCut = ReplaySwitchVideoCutSeconds;
            videoKeys = [];
        }
        if (transition == "Cut")
        {
            videoPath = null;
            videoStart = 0;
            videoCut = 0;
            videoKeys = [];
        }
        if (string.IsNullOrWhiteSpace(videoPath)) videoPath = null;
        return new(segment.Path, ReplayTag)
        {
            Transition = transition,
            TransitionSeconds = seconds,
            SwitchVideoPath = videoPath,
            SwitchVideoStartSeconds = videoStart,
            SwitchVideoCutSeconds = videoCut,
            SwitchVideoChromaKeys = videoKeys,
            ReplayCue = cue
        };
    }

    /// <summary>Opens one recorded clip at a point inside it and points the scorebug at it.</summary>
    void OpenReplaySegment(int index, double offset, bool play)
    {
        var segment = _replayBuffer[Math.Clamp(index, 0, _replayBuffer.Count - 1)];
        _replayIndex = index;
        var entry = CreateReplayEntry(segment, _replayCue, _onAirReplayCamera);
        _onAirReplayEntry = entry;
        if (!HasReplayPreview) Current = entry;
        // The library selection stays where the operator left it: the replay is a synthetic cue,
        // and taking the selection over reset the tag, loop and speaker shown in the dock.
        _duration = segment.Seconds;
        _seekApply.Stop();
        _pendingSeek = null;
        // The clip is decoded to frames rather than handed to a media player. Any audio-on-record
        // sidecar stays beside the AVI for exports; the replay picture uses the decoded frames.
        _replay.Open(segment.Path, offset, play, segment.Sha256);
        // Before Start replay the cue is staged: only the previews pick it up. Once on air it stays
        // on air across every segment and scrub, even while a newer replay is being prepared.
        if (_replayOnAir)
        {
            if (HasReplayPreview) Playback.ShowOnAirReplay(entry);
            else { Playback.AttachPreviewReplay(_replay); Playback.Start(entry, replayOnAir: true); }
        }
        else
        {
            Playback.AttachPreviewReplay(_replay);
            Playback.Stage(entry);
        }
        if (!HasReplayPreview) Playback.Seek(offset);
        // After the cue, so a paused scrub stays paused on the scorebug: Start() marks a new cue
        // as playing, which would otherwise restart the picture the operator just paused.
        if (!HasReplayPreview) SetTransportPlaying(play);
    }

    /// <summary>Opens a segment in the second decoder without touching the audience transport.</summary>
    void OpenPreviewReplaySegment(int index, double offset, bool play)
    {
        var segment = _previewReplayBuffer[Math.Clamp(index, 0, _previewReplayBuffer.Count - 1)];
        _previewReplayIndex = index;
        var entry = CreateReplayEntry(segment, _previewReplayCue, _previewReplayCamera);
        _previewReplayEntry = entry;
        _previewReplayPlaying = play;
        Current = entry;
        _duration = segment.Seconds;
        // The library selection stays where the operator left it, exactly like the on-air replay.
        _previewReplay?.Open(segment.Path, offset, play, segment.Sha256);
        Playback.AttachPreviewReplay(_previewReplay);
        Playback.Stage(entry);
    }

    /// <summary>Moves to the next recorded clip as a replay runs out, or back to live at the end.</summary>
    void AdvancePrimaryReplay()
    {
        if (_replayIndex + 1 < _replayBuffer.Count)
        {
            OpenReplaySegment(_replayIndex + 1, 0, _playing);
            _replayBack = Math.Max(0, (_replayBuffer[^1].EndsAt - _replayBuffer[_replayIndex].StartedAt).TotalSeconds);
        }
        else if (HasReplayPreview)
        {
            // The first replay ended while a new one is being prepared. Hold its last frame on air
            // instead of cutting the audience to live and pulling the rug out from under the preview.
            _playing = false;
            _replayBack = 0;
            _replay.Pause();
            StateChanged?.Invoke();
            Status?.Invoke("REPLAY ENDED · first replay is holding its last frame · Start replay to switch");
        }
        else
        {
            // Do not cut to the camera by itself. The last frame stays on air until the operator
            // presses Jump to Live, so the replay can end without the picture jumping mid-sentence.
            _playing = false;
            _replayBack = 0;
            _replay.Pause();
            StateChanged?.Invoke();
            TransportChanged?.Invoke();
            Status?.Invoke("REPLAY ENDED · holding the last frame · Jump to Live returns to the camera");
        }
    }

    /// <summary>A preview ending must never take the audience with it.</summary>
    void AdvancePreviewReplay()
    {
        if (_previewReplayIndex + 1 < _previewReplayBuffer.Count)
        {
            OpenPreviewReplaySegment(_previewReplayIndex + 1, 0, _previewReplayPlaying);
            _previewReplayBack = Math.Max(0, (_previewReplayBuffer[^1].EndsAt - _previewReplayBuffer[_previewReplayIndex].StartedAt).TotalSeconds);
        }
        else
        {
            _previewReplayPlaying = false;
            _previewReplayBack = 0;
            _previewReplay?.Pause();
            StateChanged?.Invoke();
            TransportChanged?.Invoke();
            Status?.Invoke("REPLAY PREVIEW · reached the Live Edge · scrub back or press Start replay");
        }
    }

    /// <summary>Keeps the replay playhead honest as the clip plays, so the bar follows it.</summary>
    void TrackPrimaryReplay() => TrackPrimaryReplay(_replay.Position);

    void TrackPrimaryReplay(double seconds)
    {
        if (!IsReplaying || _replayIndex < 0 || _replayIndex >= _replayBuffer.Count) return;
        var segment = _replayBuffer[_replayIndex];
        var at = segment.StartedAt.AddSeconds(Math.Clamp(seconds, 0, segment.Seconds));
        _replayBack = Math.Clamp((_replayBuffer[^1].EndsAt - at).TotalSeconds, 0, Math.Max(0, _replayDepth));
    }

    /// <summary>Keeps the separate preview playhead in step with its own decoder.</summary>
    void TrackPreviewReplay(double seconds)
    {
        if (!HasReplayPreview || _previewReplayIndex < 0 || _previewReplayIndex >= _previewReplayBuffer.Count) return;
        var segment = _previewReplayBuffer[_previewReplayIndex];
        var at = segment.StartedAt.AddSeconds(Math.Clamp(seconds, 0, segment.Seconds));
        _previewReplayBack = Math.Clamp((_previewReplayBuffer[^1].EndsAt - at).TotalSeconds, 0, Math.Max(0, _previewReplayDepth));
    }

    /// <summary>
    /// Saves the replay from where the operator has scrubbed to, through to the live edge at the
    /// moment the button was pressed. The frames are re-encoded on a background thread.
    /// </summary>
    public bool SaveReplayClip(string path)
    {
        if (!IsReplaying || (!HasReplayPreview && _replayBuffer.Count == 0))
        {
            Status?.Invoke("SAVE REPLAY · open Replay first");
            return false;
        }
        var buffer = HasReplayPreview ? _previewReplayBuffer : _replayBuffer;
        if (buffer.Count == 0) return false;
        var live = buffer[^1].EndsAt;
        var from = live.AddSeconds(-ReplayBack);
        var segments = buffer.ToArray();
        var name = System.IO.Path.GetFileName(path);
        Status?.Invoke($"SAVING REPLAY · last {Stamp(ReplayBack)} → {name}");
        Task.Run(() =>
        {
            var ok = CameraFeed.Export(segments, from, live, path, out var error);
            string? digest = null;
            if (ok)
            {
                try
                {
                    digest = CameraFeed.ComputeSha256(path);
                    var sidecar = path + ".sha256";
                    var temp = sidecar + ".tmp";
                    File.WriteAllText(temp, $"{digest}  {name}{Environment.NewLine}");
                    File.Move(temp, sidecar, true);
                }
                catch (Exception ex) { error = $"saved, but the digest could not be written: {ex.Message}"; }
            }
            _ui.BeginInvoke(() => Status?.Invoke(ok
                ? $"REPLAY SAVED · {name}" + (digest is null ? $" · {error}" : $" · SHA-256 {digest[..12]}… verified")
                : $"REPLAY NOT SAVED · {error}"));
        });
        return true;
    }

    /// <summary>Cuts back to the live camera, at the live edge.</summary>
    public bool ReturnToLive()
    {
        // Normally Live returns to the camera that was live behind the replay. If the replay came
        // from a selected camera that was not on air, there is no previous live camera: use the
        // replay's own source rather than leaving the audience on a frozen replay.
        var camera = CameraEntry ?? _onAirReplayCamera;
        if (camera is null) return false;
        ResetReplaySessions();
        PlayCamera(camera, null, -1);
        StateChanged?.Invoke();
        Status?.Invoke($"LIVE · {camera.Label}");
        return true;
    }

    /// <summary>
    /// Takes the programme off any replay and leaves none prepared, without starting another
    /// source. A live camera take uses this first so a replay on air, or one waiting in the preview,
    /// cannot hold the picture or the hand-over that the live cut brings.
    /// </summary>
    public bool LeaveReplay()
    {
        if (!IsReplaying && !HasReplayPreview && !_replayOnAir) return false;
        ResetReplaySessions();
        StateChanged?.Invoke();
        Status?.Invoke("REPLAY CLEARED · a live source takes the programme");
        return true;
    }

    /// <summary>Drops both replay decoders and every replay-only field. The decoders stay reusable.</summary>
    void ResetReplaySessions()
    {
        if (!_applyingSharedPlayback) _deferredSharedPlayback = "";
        var preview = _previewReplay;
        _previewReplay = null;
        IsReplaying = false;
        _replayOnAir = false;
        _replayBuffer.Clear();
        _previewReplayBuffer.Clear();
        _replayIndex = -1;
        _previewReplayIndex = -1;
        _replayBack = 0;
        _previewReplayBack = 0;
        _replayDepth = 0;
        _previewReplayDepth = 0;
        _previewReplayPlaying = false;
        _playing = false;
        _replaySeeked = false;
        _previewReplaySeeked = false;
        _onAirReplayEntry = null;
        _onAirReplayCamera = null;
        _previewReplayEntry = null;
        _previewReplayCamera = null;
        Playback.AttachPreviewReplay(_replay);
        Playback.CancelStage();
        // The replay cue must also leave the programme itself. Dropping only the decoders left the
        // audience on the replay's last frame, which is why CLEAR looked dead.
        Playback.ClearOnAir();
        _replay.Close();
        if (preview is not null)
        {
            try { preview.Close(); } catch { }
            try { preview.Dispose(); } catch { }
        }
    }

    /// <summary>Drops a preview decoder, returning previews to the replay that is actually on air.</summary>
    void ClosePreviewReplay()
    {
        var preview = _previewReplay;
        if (preview is null) return;
        _previewReplay = null;
        _previewReplayBuffer.Clear();
        _previewReplayIndex = -1;
        _previewReplayBack = 0;
        _previewReplayDepth = 0;
        _previewReplayPlaying = false;
        _previewReplaySeeked = false;
        _previewReplayEntry = null;
        _previewReplayCamera = null;
        Playback.AttachPreviewReplay(_replay);
        Playback.CancelStage();
        if (_replayOnAir) Current = _onAirReplayEntry;
        try { preview.Close(); } catch { }
        try { preview.Dispose(); } catch { }
    }

    static string Stamp(double seconds) => $"{(int)(seconds / 60)}:{Math.Abs((int)seconds % 60):00}";

    void StopCamera()
    {
        _pendingQuickMedia = null;
        if (_camera is null) return;
        // Only this camera leaves the air; a second feed keeps running for its own element.
        _liveCameras.RemoveAll(camera => camera.CameraIndex == _camera.CameraIndex);
        _camera.Stop();
        _camera = null;
        Playback.SetLiveCameras(_liveCameras);
    }

    /// <summary>
    /// Takes every video or screen wearing a tag off air, so a camera cue can own that tag. Audio
    /// beds and the other tags keep playing.
    /// </summary>
    void RetireFilesWithTag(string? tag)
    {
        var normalized = MediaLibrary.NormalizeTag(tag);
        var retired = Playback.ActiveFiles
            .Where(file => string.Equals(MediaLibrary.NormalizeTag(file.Tag), normalized, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        foreach (var file in retired) Playback.Stop(file);
    }

    /// <summary>
    /// Takes every live camera wearing a tag off air, so a video or screen cue can own that tag.
    /// A capture device still used by a camera on another tag keeps running.
    /// </summary>
    void RetireCamerasWithTag(string? tag)
    {
        var normalized = MediaLibrary.NormalizeTag(tag);
        var retired = _liveCameras
            .Where(camera => string.Equals(MediaLibrary.NormalizeTag(camera.Tag), normalized, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (retired.Length == 0) return;
        _liveCameras.RemoveAll(camera => string.Equals(MediaLibrary.NormalizeTag(camera.Tag), normalized, StringComparison.OrdinalIgnoreCase));
        foreach (var camera in retired)
        {
            if (_liveCameras.Any(remaining => remaining.CameraIndex == camera.CameraIndex)) continue;
            if (_camera?.CameraIndex == camera.CameraIndex) _camera = null;
            try { CameraFeed.Get(camera.CameraIndex).Stop(); } catch { }
        }
        if (CameraEntry is { } currentCamera
            && string.Equals(MediaLibrary.NormalizeTag(currentCamera.Tag), normalized, StringComparison.OrdinalIgnoreCase))
            CameraEntry = _liveCameras.LastOrDefault();
        if (Current is { IsCamera: true } liveCamera
            && string.Equals(MediaLibrary.NormalizeTag(liveCamera.Tag), normalized, StringComparison.OrdinalIgnoreCase))
            Current = _liveCameras.LastOrDefault();
        Playback.SetLiveCameras(_liveCameras);
    }

    /// <summary>Takes one named camera off air without disturbing any other live source.</summary>
    void StopCameraEntry(MediaEntry entry)
    {
        if (!IsCameraOnAir(entry)) return;
        _liveCameras.RemoveAll(camera => string.Equals(camera.Path, entry.Path, StringComparison.OrdinalIgnoreCase));
        var deviceStillLive = _liveCameras.Any(camera => camera.CameraIndex == entry.CameraIndex);
        if (!deviceStillLive)
        {
            try { CameraFeed.Get(entry.CameraIndex).Stop(); } catch { }
            if (_camera?.CameraIndex == entry.CameraIndex) _camera = null;
        }
        if (SameClip(CameraEntry, entry)) CameraEntry = _liveCameras.LastOrDefault();
        if (SameClip(Current, entry)) Current = _liveCameras.LastOrDefault();
        if (Current is { IsCamera: true } next && _camera is null)
        {
            CameraEntry = next;
            _camera = CameraFeed.Get(next.CameraIndex);
            _camera.Start();
        }
        Playback.SetLiveCameras(_liveCameras);
        if (_liveCameras.Count == 0 && Current is null && Playback.ActiveFiles.Count == 0) Playback.Stop();
        StateChanged?.Invoke();
        Status?.Invoke($"OFF AIR · {entry.Label}");
    }

    /// <summary>Takes one named microphone off air without disturbing the other microphones.</summary>
    void StopMicrophoneEntry(MediaEntry entry)
    {
        if (!IsMicrophoneOnAir(entry)) return;
        _liveMicrophones.RemoveAll(microphone =>
            string.Equals(microphone.Path, entry.Path, StringComparison.OrdinalIgnoreCase));
        var deviceStillLive = _liveMicrophones.Any(microphone => microphone.MicrophoneIndex == entry.MicrophoneIndex);
        if (!deviceStillLive)
        {
            try { MicrophoneFeed.Get(entry.MicrophoneIndex).Stop(); } catch { }
            if (_microphone?.Index == entry.MicrophoneIndex) _microphone = null;
        }
        if (SameClip(MicrophoneEntry, entry)) MicrophoneEntry = _liveMicrophones.LastOrDefault();
        if (SameClip(Current, entry)) Current = _liveMicrophones.LastOrDefault();
        if (Current is { IsMicrophone: true } next && _microphone is null)
        {
            MicrophoneEntry = next;
            _microphone = MicrophoneFeed.Get(next.MicrophoneIndex);
            var (micOutput, micGain) = OutputFor(next);
            _microphone.SetVolume(next.Volume * micGain);
            _microphone.Start(micOutput);
        }
        Playback.SetLiveCameras(_liveCameras);
        if (_liveCameras.Count == 0 && Current is null && Playback.ActiveFiles.Count == 0) Playback.Stop();
        StateChanged?.Invoke();
        Status?.Invoke($"OFF AIR · {entry.Label}");
    }

    /// <summary>The camera items on air, so the dock can show one as live rather than merely selected.</summary>
    public IReadOnlyList<MediaEntry> CamerasOnAir => _liveCameras;

    /// <summary>The microphone items on air, one per capture device.</summary>
    public IReadOnlyList<MediaEntry> MicrophonesOnAir => _liveMicrophones;

    /// <summary>
    /// Takes every live camera and microphone off air at once. Cueing a file or stopping the show
    /// uses this; a single camera or mic is released by cueing its own item again or by Stop.
    /// </summary>
    public void StopLiveSources()
    {
        foreach (var camera in _liveCameras.Select(entry => entry.CameraIndex).Distinct().ToArray())
            try { CameraFeed.Get(camera).Stop(); } catch { }
        _liveCameras.Clear();
        _camera = null;
        CameraEntry = null;
        foreach (var microphone in _liveMicrophones.Select(entry => entry.MicrophoneIndex).Distinct().ToArray())
            try { MicrophoneFeed.Get(microphone).Stop(); } catch { }
        _liveMicrophones.Clear();
        _microphone = null;
        MicrophoneEntry = null;
        Playback.SetLiveCameras(_liveCameras);
        StateChanged?.Invoke();
    }

    /// <summary>
    /// Cues a live microphone: the device is opened and its sound is monitored on the item's own
    /// output. There is no file, no picture and no timeline — the mic simply goes live until the
    /// operator stops it or cues something else, and the transport player is closed so a previous
    /// clip cannot keep playing underneath it.
    /// </summary>
    void PlayMicrophone(MediaEntry entry)
    {
        _pendingQuickMedia = null;
        PreserveCurrentAudio();
        FinishMainAdRun(completed: false);
        try { _player.Stop(); _player.Close(); } catch { }
        _seekApply.Stop();
        _seekTarget = 0;
        _playlist = null;
        _playlistIndex = -1;
        ResetReplaySessions();
        _duration = 0;
        _pendingSeek = null;
        Current = entry;
        MicrophoneEntry = entry;
        // Each microphone is its own capture and its own speaker, so adding one never takes another
        // off air. The same device cued twice is the same feed, not a second capture.
        var (micOutput, micGain) = OutputFor(entry);
        _microphone = MicrophoneFeed.Get(entry.MicrophoneIndex);
        _microphone.SetVolume(entry.Volume * micGain);
        _microphone.Start(micOutput);
        Playback.ReportAudio(micOutput, micGain);
        if (!IsMicrophoneOnAir(entry)) _liveMicrophones.Add(entry);
        // A microphone sends no picture; live cameras keep rendering, and the transport clears only
        // when there is no camera to show.
        Playback.SetLiveCameras(_liveCameras);
        SetTransportPlaying(true);
        StateChanged?.Invoke();
        Status?.Invoke(_microphone.Error is { } failure
            ? $"MICROPHONE ERROR · {failure}"
            : $"LIVE · {entry.Label} → {entry.AudioLabel}");
    }

    void StopMicrophone()
    {
        if (_microphone is null) return;
        // Other microphones stay on air; each entry owns its own capture and speaker.
        _liveMicrophones.RemoveAll(entry => entry.MicrophoneIndex == _microphone.Index);
        _microphone.Stop();
        _microphone = null;
        MicrophoneEntry = null;
        StateChanged?.Invoke();
    }

    /// <summary>Keeps the cued clip pointing at the updated record after a tag/folder/loop edit.</summary>
    void ReplaceCurrent(MediaEntry before, MediaEntry after)
    {
        if (!ReferenceEquals(Current, before)) return;
        Current = after;
        if (after.IsImage)
        {
            Playback.Stop(before);
            Playback.Start(after);
            return;
        }
        if (!after.IsVideo) return;
        // Retagging or re-filing the clip that is on air must not restart it from frame one.
        var wasPlaying = Playback.IsPlaying;
        var position = Playback.Position;
        // The old tag is a separate cue: remove that one before adding the edited entry under its
        // new tag, so retagging does not leave the same file playing in both boxes.
        Playback.Stop(before);
        Playback.Start(after);
        if (position > 0) Playback.Seek(position);
        if (!wasPlaying) Playback.SetPlaying(false);
    }

    public void Select(MediaEntry entry)
    {
        Selected = entry;
        // The studio preview follows the green outline: clicking once shows what a second click
        // would put on air, without changing the audience cue.
        Playback.SetPreview(entry);
        StateChanged?.Invoke();
        Status?.Invoke($"{entry.KindLabel} · {entry.Label} · source {entry.Tag} · {entry.FolderLabel}");
    }

    // A quick-media press with the bypass preference off lands here: the item is previewed and
    // waits for Update Output, exactly like a staged quick layout.
    MediaEntry? _pendingQuickMedia;

    /// <summary>The quick-media item waiting for Update Output, if any.</summary>
    public MediaEntry? PendingQuickMedia => _pendingQuickMedia;

    /// <summary>True when this exact item is the one waiting for Update Output.</summary>
    public bool IsQuickMediaStaged(MediaEntry entry) =>
        _pendingQuickMedia is not null && SameQuickCue(_pendingQuickMedia, entry);

    static bool SameQuickCue(MediaEntry left, MediaEntry right) =>
        string.Equals(left.Path, right.Path, StringComparison.OrdinalIgnoreCase)
        && string.Equals(MediaLibrary.NormalizeTag(left.Tag), MediaLibrary.NormalizeTag(right.Tag), StringComparison.OrdinalIgnoreCase);

    /// <summary>Stages a quick-media item in the preview. Pressing the same item again clears it.</summary>
    public bool StageQuickMedia(MediaEntry entry)
    {
        entry = Resolve(entry);
        if (_pendingQuickMedia is not null && SameQuickCue(_pendingQuickMedia, entry))
        {
            _pendingQuickMedia = null;
            Playback.SetPreview(Selected);
            StateChanged?.Invoke();
            Status?.Invoke($"QUICK MEDIA · {entry.Label} no longer staged");
            return false;
        }
        _pendingQuickMedia = entry;
        Playback.SetPreview(entry);
        StateChanged?.Invoke();
        Status?.Invoke($"QUICK MEDIA · {entry.Label} staged in the preview · press Update Output to put it on air");
        return true;
    }

    /// <summary>Puts the staged quick-media item on air. Update Output calls this.</summary>
    public bool PublishQuickMedia()
    {
        var entry = _pendingQuickMedia;
        if (entry is null) return false;
        _pendingQuickMedia = null;
        var onAir = ToggleOnAir(entry);
        StateChanged?.Invoke();
        return onAir;
    }

    /// <summary>True when this exact library item is one of the sources currently on air.</summary>
    public bool IsOnAir(MediaEntry entry)
    {
        entry = Resolve(entry);
        if (entry.IsCamera) return IsCameraOnAir(entry);
        if (entry.IsMicrophone) return IsMicrophoneOnAir(entry);
        if (entry.IsSpeaker) return entry.IsSpeakerOnAir;
        if (entry.IsImage) return SameClip(Current, entry) || SameClip(Playback.OnAirImage, entry);
        return Playback.IsActive(entry) || SameAiringCue(Current, entry) || SameClip(_backgroundAudio, entry);
    }

    /// <summary>
    /// Puts one quick-media item on air, or takes that same item off air. Cameras and microphones
    /// are independent sources, so this never interrupts the other feeds. A speaker bus toggles its
    /// own output level without changing the level the operator already set.
    /// </summary>
    public bool ToggleOnAir(MediaEntry entry)
    {
        entry = Resolve(entry);
        if (entry.IsSpeaker) return ToggleSpeaker(entry);
        if (entry.IsCamera)
        {
            if (IsCameraOnAir(entry)) { StopCameraEntry(entry); return false; }
            PlayCamera(entry, null, -1);
            return true;
        }
        if (entry.IsMicrophone)
        {
            if (IsMicrophoneOnAir(entry)) { StopMicrophoneEntry(entry); return false; }
            PlayMicrophone(entry);
            return true;
        }
        if (SameClip(_backgroundAudio, entry)) { StopBackgroundAudio(); return false; }
        if (!SameAiringCue(Current, entry) && Playback.IsActive(entry))
        {
            Playback.Stop(entry);
            // Only that cue's stream stops; anything else on the same speaker keeps playing.
            PruneClipRouters();
            StateChanged?.Invoke();
            return false;
        }
        if (SameAiringCue(Current, entry) || (entry.IsImage && SameClip(Current, entry))) { StopFileOnly(); return false; }
        Play(entry);
        return true;
    }

    bool ToggleSpeaker(MediaEntry entry)
    {
        var updated = MediaLibrary.SetSpeakerMuted(Library, entry, !entry.SpeakerMuted);
        if (updated is null) return false;
        Selected = updated;
        ApplySpeakerGains();
        Save();
        StateChanged?.Invoke();
        Status?.Invoke(updated.SpeakerMuted
            ? $"SPEAKER OFF · {updated.Label} · level kept at {updated.VolumePercent}%"
            : $"SPEAKER ON · {updated.Label} · {updated.VolumePercent}%");
        return !updated.SpeakerMuted;
    }

    /// <summary>
    /// Keeps an audio clip on air when the picture moves to a video, camera or microphone. Audio
    /// already routed to a speaker bus stays on that router; otherwise it moves to the background
    /// player at the same point in the clip.
    /// </summary>
    bool PreserveCurrentAudio()
    {
        if (Current is not { IsVideo: false, IsCamera: false, IsMicrophone: false, IsSpeaker: false } audio) return false;
        if (!_playing) return false;
        if (RoutedRouterFor(audio) is { IsPlaying: true })
        {
            // Its sound is already coming out of a speaker bus. The stream simply keeps playing
            // while the picture moves on, so only the bed's label has to move over.
            if (_mainAdRun is { } carried)
            {
                _mainAdRun = null;
                var at = MainPlayerPosition();
                carried.BasePlayed = carried.PlayedAt(at);
                carried.SegmentStart = at;
                FinishBackgroundAdRun(completed: false);
                _backgroundAdRun = carried;
            }
            _backgroundAudio = audio;
            _backgroundPlaying = true;
            _backgroundDuration = 0;
            return true;
        }
        var resumeAt = Position;
        var run = _mainAdRun;
        if (run is not null)
        {
            _mainAdRun = null;
            run.BasePlayed = run.PlayedAt(resumeAt);
        }
        StartBackgroundAudio(audio, resumeAt, run);
        return false;
    }

    double MainPlayerPosition()
    {
        try { return Math.Max(0, _player.Position.TotalSeconds); } catch { return 0; }
    }

    double BackgroundPlayerPosition()
    {
        if (_backgroundAudio is { } bed && RoutedRouterFor(bed) is { } routed)
            return Math.Max(0, routed.Position);
        try { return Math.Max(0, _background.Position.TotalSeconds); } catch { return 0; }
    }

    void BeginMainAdRun(MediaEntry entry, double startSeconds)
    {
        if (entry.IsCamera || entry.IsMicrophone || entry.IsSpeaker || entry.IsScreen || entry.IsImage) return;
        var runId = AdLogStore.BeginRun(entry.Path, entry.Label, _duration);
        if (runId is not Guid id) return;
        _mainAdRun = new ActiveAdRun
        {
            Id = id, Path = entry.Path, ClipSeconds = _duration, SegmentStart = Math.Max(0, startSeconds)
        };
    }

    void BeginBackgroundAdRun(MediaEntry entry, double startSeconds)
    {
        if (entry.IsCamera || entry.IsMicrophone || entry.IsSpeaker || entry.IsScreen || entry.IsImage) return;
        var runId = AdLogStore.BeginRun(entry.Path, entry.Label, _backgroundDuration);
        if (runId is not Guid id) return;
        _backgroundAdRun = new ActiveAdRun
        {
            Id = id, Path = entry.Path, ClipSeconds = _backgroundDuration, SegmentStart = Math.Max(0, startSeconds)
        };
    }

    void FinishMainAdRun(bool completed, double? clipOverride = null)
    {
        var run = _mainAdRun;
        _mainAdRun = null;
        if (run is null) return;
        var clip = clipOverride ?? (run.ClipSeconds > 0 ? run.ClipSeconds : _duration);
        var position = MainPlayerPosition();
        if (completed && position <= run.SegmentStart + 0.001 && clip > run.SegmentStart + 0.001) position = clip;
        var played = run.PlayedAt(position);
        if (completed && played <= 0 && clip > 0) played = Math.Max(0, clip - run.SegmentStart);
        AdLogStore.FinishRun(run.Path, run.Id, played, completed, clip);
    }

    void FinishBackgroundAdRun(bool completed)
    {
        var run = _backgroundAdRun;
        _backgroundAdRun = null;
        if (run is null) return;
        var clip = run.ClipSeconds > 0 ? run.ClipSeconds : _backgroundDuration;
        var position = BackgroundPlayerPosition();
        if (completed && position <= run.SegmentStart + 0.001 && clip > run.SegmentStart + 0.001) position = clip;
        var played = run.PlayedAt(position);
        if (completed && played <= 0 && clip > 0) played = Math.Max(0, clip - run.SegmentStart);
        AdLogStore.FinishRun(run.Path, run.Id, played, completed, clip);
    }

    void StartBackgroundAudio(MediaEntry entry, double startSeconds = 0, ActiveAdRun? carried = null)
    {
        StopBackgroundAudio(silent: true);
        entry = Resolve(entry);
        _backgroundAudio = entry;
        _backgroundPlaying = true;
        _backgroundDuration = 0;
        _backgroundPendingSeek = startSeconds > 0.05 ? startSeconds : null;
        _background.Volume = (float)Math.Clamp(entry.Volume, 0, 1);
        var opened = false;
        try
        {
            _background.Open(new Uri(entry.Path));
            _background.Play();
            opened = true;
        }
        catch (Exception ex)
        {
            _backgroundAudio = null;
            _backgroundPlaying = false;
            if (carried is not null)
                AdLogStore.FinishRun(carried.Path, carried.Id, carried.BasePlayed, completed: false, carried.ClipSeconds);
            Status?.Invoke($"AUDIO ERROR · {ex.Message}");
        }
        if (opened)
        {
            if (carried is not null)
            {
                carried.SegmentStart = Math.Max(0, startSeconds);
                _backgroundAdRun = carried;
            }
            else BeginBackgroundAdRun(entry, startSeconds);
        }
        // The bed follows the same speaker rules as anything else, including a stream of its own
        // on a bus that already carries the picture's sound.
        if (_backgroundAudio is not null) SyncCueAudio(_backgroundAudio, startSeconds);
        StateChanged?.Invoke();
    }

    void StopBackgroundAudio(bool silent = false)
    {
        var label = _backgroundAudio?.Label;
        FinishBackgroundAdRun(completed: false);
        if (_backgroundAudio is { } bed)
        {
            StopClipRouter(bed);
            Playback.ForgetCueAudio(bed);
        }
        try { _background.Stop(); _background.Close(); } catch { }
        _backgroundAudio = null;
        _backgroundPlaying = false;
        _backgroundDuration = 0;
        _backgroundPendingSeek = null;
        StateChanged?.Invoke();
        TransportChanged?.Invoke();
        if (!silent) Status?.Invoke(label is null ? "AUDIO OFF" : $"AUDIO OFF · {label}");
    }

    /// <summary>
    /// Stops one specific cue from the programme (a clip, camera or replay fill) without disturbing
    /// the other tags or live sources still on air. Used by Live Clips STOP/CLEAR and the switcher.
    /// </summary>
    public bool StopCue(MediaEntry? entry)
    {
        if (entry is null) return false;
        if (entry.IsCamera)
        {
            if (!IsCameraOnAir(entry)) return false;
            StopCameraEntry(entry);
            return true;
        }
        if (entry.IsMicrophone)
        {
            if (!IsMicrophoneOnAir(entry)) return false;
            StopMicrophoneEntry(entry);
            return true;
        }
        if (entry.IsSpeaker) return false;
        var sameCurrent = SameClip(Current, entry) || (Current is not null && SameAiringCue(Current, entry));
        var active = Playback.ActiveFiles
            .Where(file => SameClip(file, entry) || SameAiringCue(file, entry)).ToList();
        if (!sameCurrent && active.Count == 0) return false;
        if (sameCurrent)
        {
            // StopFileOnly also resets any replay and marks the cue off air.
            StopFileOnly($"STOPPED · {entry.Label}");
            return true;
        }
        foreach (var file in active) Playback.Stop(file);
        PruneClipRouters();
        StateChanged?.Invoke();
        Status?.Invoke($"STOPPED · {entry.Label}");
        return true;
    }

    /// <summary>Stops the transport file but leaves every live camera and microphone alone.</summary>
    void StopFileOnly(string? status = null)
    {
        if (!_applyingSharedPlayback) _deferredSharedPlayback = "";
        FinishMainAdRun(completed: false);
        try { _player.Stop(); _player.Close(); } catch { }
        _seekApply.Stop();
        _seekTarget = 0;
        _duration = 0;
        _pendingSeek = null;
        _playlist = null;
        _playlistIndex = -1;
        ResetReplaySessions();
        var stopped = Current;
        Current = null;
        _playing = false;
        if (stopped is not null) Playback.Stop(stopped);
        PruneClipRouters();
        StateChanged?.Invoke();
        TransportChanged?.Invoke();
        Status?.Invoke(status ?? "FILE OFF AIR · live cameras and microphones stay on");
    }

    /// <summary>Cues a clip: opens it, plays it and tells every video element on the scorebug.</summary>
    public void Play(MediaEntry entry) => PlayClip(entry, null, -1);

    /// <summary>
    /// Cues a clip from an operator-chosen mark in: the fill's scrubber sets it, and the take starts
    /// there instead of at the head of the file.
    /// </summary>
    public void Play(MediaEntry entry, string? outputTag, double startSeconds) =>
        PlayClip(entry, null, -1, outputTag, startSeconds);

    /// <summary>
    /// Cues a clip or camera under an output tag chosen at the desk (Live Clips, Camera Switch).
    /// The tag applies to this take only; the library item keeps its own tag.
    /// </summary>
    public void Play(MediaEntry entry, string? outputTag) => PlayClip(entry, null, -1, outputTag);

    void PlayClip(MediaEntry entry, MediaPlaylist? playlist, int index, string? outputTag = null, double startSeconds = 0)
    {
        if (!_applyingSharedPlayback) _deferredSharedPlayback = "";
        startSeconds = Math.Clamp(double.IsFinite(startSeconds) ? startSeconds : 0, 0, 3600);
        // Any explicit cue replaces the item that was waiting for Update Output.
        _pendingQuickMedia = null;
        // A take may choose a different scorebug video box than the clip's own tag. The choice
        // belongs to this cue, and it has to be applied again after Resolve() below, otherwise the
        // refreshed library record put the clip back on its stored tag and a GLOBAL take never
        // reached the boxes it was meant for.
        var cueTag = string.IsNullOrWhiteSpace(outputTag) ? null : MediaLibrary.NormalizeTag(outputTag);
        // A speaker bus is a level/routing control, not a file. Selecting it and pressing play
        // should not report a missing media file.
        if (entry.IsSpeaker)
        {
            Selected = entry;
            StateChanged?.Invoke();
            Status?.Invoke($"SPEAKER BUS · {entry.Label} → {entry.AudioLabel} · use VOLUME to set its level");
            return;
        }
        if (entry.IsCamera)
        {
            PlayCamera(cueTag is null ? entry : entry with { Tag = cueTag }, playlist, index);
            return;
        }
        if (entry.IsMicrophone) { PlayMicrophone(entry); return; }
        if (entry.IsImage)
        {
            // A still is a full-frame picture, not a transport clip. It goes on air until it is
            // stopped, cleared or replaced by another cue, and never opens through the video player.
            PlayImage(entry, playlist, index, cueTag);
            return;
        }
        // A desktop has no file to open. It is a live source like a camera: the transport is put
        // away and a video element pulls its frames from the capture thread. Without this branch a
        // screen was turned away as a missing media file, so it never reached the audience.
        if (entry.IsScreen) { PlayScreen(entry, playlist, index); return; }
        entry = Resolve(entry);
        // Selection stays on the library record; the chosen output tag lives on this cue only, so
        // the dock's tag editor never shows the take's routing as the clip's stored tag.
        var libraryEntry = entry;
        if (cueTag is not null) entry = entry with { Tag = cueTag };
        if (!File.Exists(entry.Path))
        {
            Status?.Invoke("MEDIA FILE IS MISSING");
            return;
        }
        // Audio is a bed, not a replacement: while a video, camera or microphone is on air the
        // audio keeps playing underneath it instead of cutting off when the picture changes.
        var liveSourceOnAir = Current is { IsVideo: true } or { IsImage: true } or { IsCamera: true } or { IsMicrophone: true };
        if (!entry.IsVideo && liveSourceOnAir)
        {
            Selected = libraryEntry;
            StartBackgroundAudio(entry);
            Status?.Invoke($"PLAYING · AUDIO · {entry.Label} · alongside {Current!.Label}");
            return;
        }
        // A video takes the picture; audio already on air moves to the background player, or keeps
        // its own speaker stream when it already has one. A video on another tag is left alone:
        // both pictures stay on air, so both soundtracks have to stay audible.
        if (entry.IsVideo) PreserveCurrentAudio();
        if (!entry.IsVideo) StopBackgroundAudio(silent: true);
        ResetReplaySessions();
        _playlist = playlist;
        _playlistIndex = index;
        FinishMainAdRun(completed: false);
        try { _player.Close(); } catch { }
        // A seek queued for the previous clip must not land on this one.
        _seekApply.Stop();
        _seekTarget = 0;
        Selected = libraryEntry;
        Current = entry;
        _duration = 0;
        // A mark in from the fill's scrubber is applied the moment the decoder reports its length,
        // so the first frame on air is the chosen one and not a flash of the file's head.
        _pendingSeek = startSeconds > 0 ? startSeconds : null;
        // One impression and one run: this clip has now gone to air. Cued by hand, from a
        // playlist or from a quick-media button, it is the same play in the advertisement log.
        BeginMainAdRun(entry, startSeconds);
        // Video sound lives on the audience output; muting here avoids hearing it twice. A clip
        // carried by a speaker bus plays on that bus's device through the audio router instead.
        var (output, gain) = OutputFor(entry);
        _player.Volume = entry.IsVideo || !string.IsNullOrWhiteSpace(output)
            ? 0
            : (float)Math.Clamp(entry.Volume * gain, 0, 1);
        _player.Open(new Uri(entry.Path));
        _player.Play();
        SetTransportPlaying(true);
        // Audio-only clips must not fill a video overlay. They also must not clear a video that is
        // already on air under a different tag.
        if (entry.IsVideo)
        {
            // A video and a camera on the same tag used to both stay on air; the camera won the
            // picture, so the video never reached the audience. The tag now has one source.
            RetireCamerasWithTag(entry.Tag);
            Playback.Start(entry);
            if (startSeconds > 0) Playback.Seek(startSeconds);
        }
        // Routing comes after Start() so this cue is already on air when its speaker is picked.
        // Only this cue's stream is opened (or reused); every other tag keeps the one it had, so
        // two videos overlap on the same speaker instead of the newer one replacing the older.
        SyncCueAudio(entry);
        PruneClipRouters();
        StateChanged?.Invoke();
        var where = playlist is null ? "" : $" · {playlist.Name} {index + 1}/{playlist.Count}";
        Status?.Invoke($"PLAYING · {(entry.IsVideo ? "VIDEO" : "AUDIO")} · {entry.Label} · source {entry.Tag}{where}");
    }

    void PlayImage(MediaEntry entry, MediaPlaylist? playlist, int index, string? cueTag)
    {
        entry = Resolve(entry);
        var libraryEntry = entry;
        if (cueTag is not null) entry = entry with { Tag = cueTag };
        if (!File.Exists(entry.Path))
        {
            Status?.Invoke("MEDIA FILE IS MISSING");
            return;
        }
        // Keep an audio bed playing underneath the still; a video clip is replaced by the picture.
        PreserveCurrentAudio();
        FinishMainAdRun(completed: false);
        try { _player.Stop(); _player.Close(); } catch { }
        _seekApply.Stop();
        _seekTarget = 0;
        _playlist = playlist;
        _playlistIndex = index;
        ResetReplaySessions();
        _duration = 0;
        _pendingSeek = null;
        Selected = libraryEntry;
        Current = entry;
        // Drop any tagged video cues so the still is the whole picture; live cameras stay live
        // underneath and come back when the still leaves the air.
        Playback.Stop();
        Playback.Start(entry);
        SetTransportPlaying(true);
        PruneClipRouters();
        StateChanged?.Invoke();
        Status?.Invoke($"IMAGE ON AIR · {entry.Label} · full-frame until stopped or changed");
    }

    public void TogglePlayPause()
    {
        // A still has no playhead. It stays on the whole display until it is taken off air or
        // another cue replaces it; Play with another selection still switches to that selection.
        if (Current is { IsImage: true } image)
        {
            if (Selected is not null && !SameClip(Selected, image)) { Play(Selected); return; }
            if (!_playing) SetTransportPlaying(true);
            Status?.Invoke($"IMAGE ON AIR · {image.Label} · stays until stopped or changed");
            StateChanged?.Invoke();
            TransportChanged?.Invoke();
            return;
        }
        // A live microphone has no playhead: pause stops listening, play opens the device again.
        if (Current?.IsMicrophone == true)
        {
            if (_playing)
            {
                _microphone?.Stop();
                SetTransportPlaying(false);
                Status?.Invoke($"MICROPHONE PAUSED · {Current.Label}");
            }
            else
            {
                _microphone ??= MicrophoneFeed.Get(Current.MicrophoneIndex);
                _microphone.SetVolume(Current.Volume);
                _microphone.Start(Current.AudioDevice);
                SetTransportPlaying(true);
                Status?.Invoke($"LIVE · {Current.Label} → {Current.AudioLabel}");
            }
            return;
        }
        // A replay is paused and resumed like any clip, but never cued again from the top.
        // While another replay is on air, Play/Pause only auditions the preview; Start replay is
        // the deliberate transition that puts it on air.
        if (HasReplayPreview && _previewReplay is { } preview)
        {
            if (_previewReplayPlaying)
            {
                preview.Pause();
                _previewReplayPlaying = false;
                Status?.Invoke($"REPLAY PREVIEW PAUSED · {Math.Round(ReplayBack)}s behind live");
            }
            else
            {
                preview.Play();
                _previewReplayPlaying = true;
                Status?.Invoke($"REPLAY PREVIEW PLAYING · {Math.Round(ReplayBack)}s behind live");
            }
            StateChanged?.Invoke();
            TransportChanged?.Invoke();
            return;
        }
        if (IsReplaying)
        {
            if (_playing)
            {
                _replay.Pause();
                SetTransportPlaying(false);
                Status?.Invoke($"REPLAY PAUSED · {Math.Round(ReplayBack)}s behind live");
            }
            // Play resumes a paused replay where it was scrubbed to and leaves it in the preview.
            // Sending it to air is Start Replay's job: pressing Play to check a frame must never
            // cut the audience, and the replay used to arrive on air frozen by that promotion.
            else
            {
                _replay.Play();
                SetTransportPlaying(true);
                Status?.Invoke(_replayOnAir
                    ? $"REPLAY ON AIR · playing · {Math.Round(ReplayBack)}s behind live"
                    : $"REPLAY READY · playing in the preview · Start Replay sends it to air");
            }
            return;
        }
        if (_playing)
        {
            try { _player.Pause(); } catch { }
            foreach (var routed in _clipRouters.Values) routed.Router.Pause();
            SetTransportPlaying(false);
            Status?.Invoke($"PAUSED · {Current?.Label ?? "clip"} · scorebug video holds its frame");
            return;
        }
        if (Selected is not null && !ReferenceEquals(Selected, Current)) { Play(Selected); return; }
        if (Current is null && _backgroundAudio is not null)
        {
            if (BedRouted)
            {
                Status?.Invoke("AUDIO BED · routed to a speaker output · use its quick button to stop it");
                return;
            }
            if (_backgroundPlaying) { _background.Pause(); _backgroundPlaying = false; }
            else { _background.Play(); _backgroundPlaying = true; }
            StateChanged?.Invoke();
            TransportChanged?.Invoke();
            Status?.Invoke(_backgroundPlaying ? $"PLAYING · AUDIO · {_backgroundAudio.Label}" : $"PAUSED · AUDIO · {_backgroundAudio.Label}");
            return;
        }
        if (Current is null) { Status?.Invoke("SELECT A CLIP FIRST"); return; }
        // A video's sound comes from the scorebug element, never from this muted transport player;
        // an audio clip whose bus carries it is played by the router instead.
        var (resumeDevice, resumeGain) = OutputFor(Current);
        _player.Volume = Current.IsVideo || !string.IsNullOrWhiteSpace(resumeDevice)
            ? 0
            : (float)Math.Clamp(Current.Volume * resumeGain, 0, 1);
        try { _player.Play(); } catch { }
        foreach (var routed in _clipRouters.Values) routed.Router.Resume();
        SyncCueAudio(Current);
        SetTransportPlaying(true);
        if (Current.IsVideo) Playback.Start(Current);
        Status?.Invoke($"PLAYING · {(Current.IsVideo ? "VIDEO" : "AUDIO")} · {Current.Label}");
    }

    /// <summary>
    /// Holds every video box on its current frame without touching a staged preview. Live Clips
    /// pauses the fill it took, and the audience must see the same frozen picture as the desk —
    /// pausing the fill monitor alone only ever froze the preview.
    /// </summary>
    public bool PauseVideoBoxes()
    {
        if (!_playing || HasReplayPreview || IsReplaying || Current?.IsMicrophone == true || Current?.IsImage == true) return false;
        try { _player.Pause(); } catch { }
        foreach (var routed in _clipRouters.Values) routed.Router.Pause();
        SetTransportPlaying(false);
        Status?.Invoke($"PAUSED · {Current?.Label ?? "clip"} · the video boxes hold the same frame");
        return true;
    }

    /// <summary>Carries the same clip on from the frame it was held on, on every output.</summary>
    public bool ResumeVideoBoxes()
    {
        if (_playing || Current is null || HasReplayPreview || IsReplaying || Current.IsMicrophone || Current.IsImage) return false;
        var (resumeDevice, resumeGain) = OutputFor(Current);
        _player.Volume = Current.IsVideo || !string.IsNullOrWhiteSpace(resumeDevice)
            ? 0
            : (float)Math.Clamp(Current.Volume * resumeGain, 0, 1);
        try { _player.Play(); } catch { }
        foreach (var routed in _clipRouters.Values) routed.Router.Resume();
        SyncCueAudio(Current);
        SetTransportPlaying(true);
        if (Current.IsVideo) Playback.Start(Current);
        Status?.Invoke($"PLAYING · {Current.Label}");
        return true;
    }

    void SetTransportPlaying(bool playing)
    {
        _playing = playing;
        Playback.SetPlaying(playing);
        StateChanged?.Invoke();
        TransportChanged?.Invoke();
    }

    /// <summary>What happens when the current clip reaches its end.</summary>
    void HandleClipEnded()
    {
        if (Current is null)
        {
            SetTransportPlaying(false);
            return;
        }
        // A replay walks forward through the recorded clips and only cuts back to live at the end,
        // so a paused replay is never yanked away from the operator.
        if (IsReplaying)
        {
            AdvancePrimaryReplay();
            return;
        }
        // A playlist owns the order: clips run one after another whether or not they loop alone.
        if (_playlist is not null)
        {
            FinishMainAdRun(completed: true);
            var next = _playlistIndex + 1;
            if (next < _playlist.Count) { PlayPlaylistIndex(next); return; }
            if (_playlist.Loop) { PlayPlaylistIndex(0); return; }
            var playlistName = _playlist.Name;
            StopFileOnly($"PLAYLIST ENDED · {playlistName}");
            return;
        }
        if (Current.Loop)
        {
            var looping = Current;
            FinishMainAdRun(completed: true);
            try
            {
                _player.Position = TimeSpan.Zero;
                _player.Play();
                // A routed clip loops its speaker output as well as its picture.
                StopClipRouter(looping);
                SyncCueAudio(looping, 0);
            }
            catch { SetTransportPlaying(false); return; }
            Playback.Seek(0);
            SetTransportPlaying(true);
            BeginMainAdRun(looping, 0);
            return;
        }
        var label = Current.Label;
        FinishMainAdRun(completed: true);
        StopFileOnly($"CLIP ENDED · {label}");
    }

    void PlayPlaylistIndex(int index)
    {
        if (_playlist is null || _playlist.Count == 0) { StopFileOnly(); return; }
        // Skip over clips that have been removed from the library.
        for (var step = 0; step < _playlist.Count; step++)
        {
            var probe = (index + step) % _playlist.Count;
            var path = _playlist.Paths[probe];
            var entry = Library.FirstOrDefault(m => string.Equals(m.Path, path, StringComparison.OrdinalIgnoreCase));
            if (entry is not null) { PlayClip(entry, _playlist, probe); return; }
        }
        var emptyName = _playlist.Name;
        StopFileOnly($"PLAYLIST IS EMPTY · {emptyName}");
    }

    // ---------- playlists ----------

    public MediaPlaylist CreatePlaylist(string name)
    {
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0) trimmed = $"Playlist {Playlists.Count + 1}";
        var existing = Playlists.FirstOrDefault(p => string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            Status?.Invoke($"PLAYLIST EXISTS · {existing.Name}");
            return existing;
        }
        var playlist = new MediaPlaylist { Name = trimmed };
        Playlists.Add(playlist);
        Save();
        StateChanged?.Invoke();
        Status?.Invoke($"PLAYLIST CREATED · {playlist.Name}");
        return playlist;
    }

    public void DeletePlaylist(MediaPlaylist playlist)
    {
        if (ReferenceEquals(_playlist, playlist)) Stop(keepStatus: true);
        Playlists.Remove(playlist);
        Save();
        StateChanged?.Invoke();
        Status?.Invoke($"PLAYLIST REMOVED · {playlist.Name}");
    }

    public void AddToPlaylist(MediaPlaylist playlist, MediaEntry entry)
    {
        if (playlist.Paths.Any(p => string.Equals(p, entry.Path, StringComparison.OrdinalIgnoreCase)))
        {
            Status?.Invoke($"ALREADY IN {playlist.Name.ToUpperInvariant()} · {entry.Label}");
            return;
        }
        playlist.Paths.Add(entry.Path);
        Save();
        StateChanged?.Invoke();
        Status?.Invoke($"{playlist.Name.ToUpperInvariant()} · + {entry.Label} ({playlist.Count})");
    }

    public void RemoveFromPlaylist(MediaPlaylist playlist, MediaEntry entry)
    {
        var removed = playlist.Paths.RemoveAll(p => string.Equals(p, entry.Path, StringComparison.OrdinalIgnoreCase));
        if (removed == 0) return;
        Save();
        StateChanged?.Invoke();
        Status?.Invoke($"{playlist.Name.ToUpperInvariant()} · − {entry.Label}");
    }

    /// <summary>The playlist's clips in play order, skipping files that have left the library.</summary>
    public IReadOnlyList<MediaEntry> PlaylistEntries(MediaPlaylist playlist) =>
        playlist.Paths.Select(path => Library.FirstOrDefault(m => string.Equals(m.Path, path, StringComparison.OrdinalIgnoreCase)))
            .Where(entry => entry is not null).Select(entry => entry!).ToArray();

    public void ClearPlaylist(MediaPlaylist playlist)
    {
        playlist.Paths.Clear();
        Save();
        StateChanged?.Invoke();
    }

    public void SetPlaylistLoop(MediaPlaylist playlist, bool loop)
    {
        playlist.Loop = loop;
        Save();
        StateChanged?.Invoke();
        Status?.Invoke($"{playlist.Name.ToUpperInvariant()} · LOOP {(loop ? "ON" : "OFF")}");
    }

    /// <summary>Moves one clip to another position in the playlist's play order.</summary>
    public void MovePlaylistItem(MediaPlaylist playlist, int from, int to)
    {
        if (playlist is null || playlist.Paths.Count < 2) return;
        from = Math.Clamp(from, 0, playlist.Paths.Count - 1);
        to = Math.Clamp(to, 0, playlist.Paths.Count - 1);
        if (from == to) return;
        var path = playlist.Paths[from];
        playlist.Paths.RemoveAt(from);
        playlist.Paths.Insert(to, path);
        // Keep the playing position pointing at the same clip when the list is rearranged under it.
        if (ReferenceEquals(_playlist, playlist))
        {
            if (_playlistIndex == from) _playlistIndex = to;
            else if (from < _playlistIndex && to >= _playlistIndex) _playlistIndex--;
            else if (from > _playlistIndex && to <= _playlistIndex) _playlistIndex++;
        }
        Save();
        StateChanged?.Invoke();
        Status?.Invoke($"{playlist.Name.ToUpperInvariant()} · moved to {to + 1}");
    }

    /// <summary>Starts the playlist at one of its clips, used by double-clicking in an open list.</summary>
    public void PlayPlaylistFrom(MediaPlaylist playlist, int index)
    {
        if (playlist.Count == 0)
        {
            Status?.Invoke($"PLAYLIST IS EMPTY · {playlist.Name}");
            return;
        }
        _playlist = playlist;
        PlayPlaylistIndex(Math.Clamp(index, 0, playlist.Count - 1));
    }

    /// <summary>Starts the playlist from its first clip.</summary>
    public void PlayPlaylist(MediaPlaylist playlist)
    {
        if (playlist.Count == 0)
        {
            Status?.Invoke($"PLAYLIST IS EMPTY · {playlist.Name}");
            return;
        }
        _playlist = playlist;
        PlayPlaylistIndex(0);
    }

    /// <summary>Skips to the next clip, inside a playlist or through the library.</summary>
    public void NextClip()
    {
        if (_playlist is not null) { PlayPlaylistIndex((_playlistIndex + 1) % _playlist.Count); return; }
        var items = VisibleLibrary;
        if (items.Count == 0) return;
        var index = Current is null ? -1 : items.ToList().FindIndex(m => string.Equals(m.Path, Current.Path, StringComparison.OrdinalIgnoreCase));
        Play(items[(index + 1 + items.Count) % items.Count]);
    }

    public    void Stop(bool keepStatus = false)
    {
        if (!_applyingSharedPlayback) _deferredSharedPlayback = "";
        _pendingQuickMedia = null;
        FinishMainAdRun(completed: false);
        try { _player.Stop(); _player.Close(); } catch { }
        StopBackgroundAudio(silent: true);
        StopLiveSources();
        StopAllClipRouters();
        ResetReplaySessions();
        _seekApply.Stop();
        _seekTarget = 0;
        Current = null;
        _duration = 0;
        _pendingSeek = null;
        _playlist = null;
        _playlistIndex = -1;
        SetTransportPlaying(false);
        _player.Volume = 1;
        Playback.Stop();
        StateChanged?.Invoke();
        if (!keepStatus) Status?.Invoke("MEDIA STOPPED");
    }

    public void Save()
    {
        // Player media belongs to rosters.json and is mirrored into the library at load time.
        _preferences.Media = Library.Where(entry => !entry.IsPlayerMedia).ToList();
        _preferences.Playlists = Playlists.Select(p => new MediaPlaylist { Name = p.Name, Loop = p.Loop, Paths = p.Paths.ToList() }).ToList();
        _preferences.MediaFolders = _folders.ToList();
        try { PreferencesStore.Save(_preferences); } catch { }
    }

    /// <summary>The media library, playlists and camera routing, as one JSON part for Work Together.
    /// File paths are written back to the peer's original path when this machine stored the file in
    /// its own media folder, so the shared section is identical on both machines and does not
    /// flip-flop between their local paths.</summary>
    public string ProductionSnapshot() => JsonSerializer.Serialize(new MediaProductionState
    {
        Library = Library.Where(entry => !entry.IsPlayerMedia).Select(entry =>
        {
            var shared = entry with { Path = SharedPath(entry.Path) };
            if (!string.IsNullOrWhiteSpace(shared.SwitchVideoPath))
                shared = shared with { SwitchVideoPath = SharedPath(shared.SwitchVideoPath) };
            if (!string.IsNullOrWhiteSpace(shared.MicrophoneLink))
                shared = shared with { MicrophoneLink = SharedPath(shared.MicrophoneLink) };
            return shared;
        }).ToList(),
        Playlists = Playlists.Select(p => new MediaPlaylist
        {
            Name = p.Name, Loop = p.Loop, Paths = p.Paths.Select(SharedPath).ToList()
        }).ToList(),
        Folders = _folders.ToList(),
        MediaTags = new Dictionary<string, string>(_preferences.MediaTags ?? [], StringComparer.OrdinalIgnoreCase),
        CameraSlots = [.. (_preferences.CameraSlots ?? [])],
        CameraRoutes = (_preferences.CameraRoutes ?? []).Select(route => route.Copy()).ToList(),
        ProgrammeRoute = (_preferences.ProgrammeRoute ?? new ProgrammeRoute()).Copy(),
        QuickLayouts = (_preferences.QuickLayouts ?? []).Select(binding => new QuickLayoutBinding
        {
            Label = binding.Label, DisplayId = binding.DisplayId, LayoutId = binding.LayoutId
        }).ToList(),
        QuickMedia = (_preferences.QuickMedia ?? []).Select(binding => new QuickMediaBinding
        {
            Label = binding.Label, Path = SharedPath(binding.Path)
        }).ToList()
    });

    /// <summary>Applies the media library, playlists and camera routing from another machine.</summary>
    public bool ApplyProduction(string? json)
    {
        MediaProductionState? incoming;
        try { incoming = JsonSerializer.Deserialize<MediaProductionState>(json ?? ""); }
        catch { return false; }
        if (incoming is null) return false;
        if (!_ui.CheckAccess()) { _ui.BeginInvoke(() => ApplyProduction(json)); return true; }
        incoming.Library ??= [];
        incoming.Playlists ??= [];
        incoming.Folders ??= [];
        incoming.MediaTags ??= [];
        incoming.CameraSlots ??= [];
        incoming.CameraRoutes ??= [];
        incoming.ProgrammeRoute ??= new();
        incoming.QuickLayouts ??= [];
        incoming.QuickMedia ??= [];
        string MapPath(string? path)
        {
            var clean = (path ?? "").Trim();
            if (clean.Length == 0) return clean;
            var local = CollabFiles.LocalMediaPath(clean);
            if (!string.Equals(local, clean, StringComparison.OrdinalIgnoreCase))
                _sharedPathAliases[local] = clean;
            return local;
        }
        Library.Clear();
        foreach (var entry in incoming.Library.Where(entry => entry is not null && !entry.IsPlayerMedia
            && !string.IsNullOrWhiteSpace(entry.Path)))
        {
            var mapped = entry.IsCamera || entry.IsMicrophone || entry.IsSpeaker || entry.IsScreen
                ? entry : entry with { Path = MapPath(entry.Path) };
            if (!string.IsNullOrWhiteSpace(mapped.MicrophoneLink)) mapped = mapped with { MicrophoneLink = MapPath(mapped.MicrophoneLink) };
            if (!string.IsNullOrWhiteSpace(mapped.SwitchVideoPath)) mapped = mapped with { SwitchVideoPath = MapPath(mapped.SwitchVideoPath) };
            Library.Add(mapped);
        }
        Playlists.Clear();
        foreach (var playlist in incoming.Playlists.Where(playlist => playlist is not null
            && !string.IsNullOrWhiteSpace(playlist.Name)))
            Playlists.Add(new MediaPlaylist
            {
                Name = playlist.Name, Loop = playlist.Loop,
                Paths = (playlist.Paths ?? []).Select(MapPath).Where(path => path.Length > 0).ToList()
            });
        _folders.Clear();
        _folders.AddRange(incoming.Folders.Where(folder => !string.IsNullOrWhiteSpace(folder)));
        _preferences.Media = Library.ToList();
        _preferences.Playlists = Playlists.Select(p => new MediaPlaylist { Name = p.Name, Loop = p.Loop, Paths = p.Paths.ToList() }).ToList();
        _preferences.MediaFolders = _folders.ToList();
        _preferences.MediaTags = new Dictionary<string, string>(incoming.MediaTags, StringComparer.OrdinalIgnoreCase);
        _preferences.CameraSlots = [.. incoming.CameraSlots];
        _preferences.CameraRoutes = incoming.CameraRoutes.Select(route => route.Copy()).ToList();
        _preferences.ProgrammeRoute = incoming.ProgrammeRoute.Copy();
        _preferences.QuickLayouts = incoming.QuickLayouts.Select(binding => new QuickLayoutBinding
        {
            Label = binding.Label, DisplayId = binding.DisplayId, LayoutId = binding.LayoutId
        }).ToList();
        _preferences.QuickMedia = incoming.QuickMedia.Select(binding => new QuickMediaBinding
        {
            Label = binding.Label, Path = MapPath(binding.Path)
        }).ToList();
        try { PreferencesStore.Save(_preferences); } catch { }
        RefreshPlayerMedia(notify: false, save: false);
        _preferences.Media = Library.Where(entry => !entry.IsPlayerMedia).ToList();
        StateChanged?.Invoke();
        if (_deferredSharedPlayback is { Length: > 0 } pending) ApplySharedPlayback(pending);
        return true;
    }

    /// <summary>The machine-independent path for a media file, so shared cues and manifests stay
    /// stable when a peer stored the file in this machine's own media folder.</summary>
    public string SharedPath(string? localPath)
    {
        var clean = (localPath ?? "").Trim();
        if (clean.Length == 0) return clean;
        return _sharedPathAliases.TryGetValue(clean, out var original) ? original : clean;
    }

    /// <summary>The media cue currently on air, as one small shared state. Live camera, microphone,
    /// screen and live replay cues stay with their own camera/replay sections; saved replay clips
    /// and ordinary library files play the same on every machine.</summary>
    public string PlaybackSnapshot()
    {
        if (_deferredSharedPlayback.Length > 0) return _deferredSharedPlayback;
        var current = Current;
        var fileCue = current is not null && !IsReplaying && !_replayOnAir
            && !current.IsCamera && !current.IsMicrophone && !current.IsSpeaker && !current.IsScreen;
        var position = 0.0;
        if (fileCue)
        {
            position = Position;
            if (_sharedSeekTarget is double target)
            {
                if (Math.Abs(position - target) <= SharedSeekTolerance || DateTime.UtcNow > _sharedSeekUntil)
                    _sharedSeekTarget = null;
                else
                    position = target;
            }
        }
        return JsonSerializer.Serialize(new MediaPlaybackShare
        {
            CuePath = fileCue ? SharedPath(current!.Path) : "",
            CueTag = fileCue ? MediaLibrary.NormalizeTag(current!.Tag) : "",
            Playing = fileCue && _playing,
            PositionSeconds = fileCue ? QuantizeSharedPosition(position) : 0
        });
    }

    /// <summary>The playhead travels in half-second steps, so it reaches peers about twice a second
    /// while a clip is playing and stops sending at all when the transport is held or idle.</summary>
    static double QuantizeSharedPosition(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0) return 0;
        return Math.Round(seconds * 2, MidpointRounding.AwayFromZero) / 2;
    }

    /// <summary>Applies another machine's media cue. Missing files are held until their transfer finishes.</summary>
    public bool ApplySharedPlayback(string? json)
    {
        if (!_ui.CheckAccess()) { _ui.BeginInvoke(new Action(() => ApplySharedPlayback(json))); return false; }
        MediaPlaybackShare? incoming;
        try { incoming = JsonSerializer.Deserialize<MediaPlaybackShare>(json ?? "", PlaybackJsonOptions); }
        catch { return false; }
        if (incoming is null) return false;
        var desiredPath = (incoming.CuePath ?? "").Trim();
        if (desiredPath.Length == 0)
        {
            _deferredSharedPlayback = "";
            var live = Current;
            var fileCue = live is not null && !IsReplaying && !live.IsCamera && !live.IsMicrophone && !live.IsSpeaker && !live.IsScreen;
            if (!fileCue) return false;
            _applyingSharedPlayback = true;
            try { StopFileOnly("MEDIA OFF AIR · cleared from another machine"); }
            finally { _applyingSharedPlayback = false; }
            _deferredSharedPlayback = "";
            return true;
        }
        var desiredTag = MediaLibrary.NormalizeTag(string.IsNullOrWhiteSpace(incoming.CueTag)
            ? MediaLibrary.DefaultTag : incoming.CueTag);
        var mapped = CollabFiles.LocalMediaPath(desiredPath);
        MediaEntry? entry = Library.FirstOrDefault(item => !item.IsCamera && !item.IsMicrophone && !item.IsSpeaker && !item.IsScreen
            && (string.Equals(item.Path, desiredPath, StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.Path, mapped, StringComparison.OrdinalIgnoreCase)
                || string.Equals(SharedPath(item.Path), desiredPath, StringComparison.OrdinalIgnoreCase)));
        MediaPlaybackShare Held() => new()
        {
            CuePath = desiredPath, CueTag = desiredTag, Playing = incoming.Playing,
            PositionSeconds = incoming.PositionSeconds > 0 ? incoming.PositionSeconds : 0
        };
        if (entry is null || !File.Exists(entry.Path))
        {
            // Keep reporting the peer's cue while the library entry or file finishes arriving.
            _deferredSharedPlayback = JsonSerializer.Serialize(Held());
            return false;
        }
        var current = Current;
        var same = current is not null && !IsReplaying && !_replayOnAir
            && !current.IsCamera && !current.IsMicrophone && !current.IsSpeaker && !current.IsScreen
            && string.Equals(SharedPath(current.Path), desiredPath, StringComparison.OrdinalIgnoreCase)
            && string.Equals(MediaLibrary.NormalizeTag(current.Tag), desiredTag, StringComparison.OrdinalIgnoreCase);
        _applyingSharedPlayback = true;
        try
        {
            if (!same)
            {
                _deferredSharedPlayback = "";
                Play(entry, desiredTag);
                current = Current;
                if (current is null || current.IsCamera || current.IsMicrophone || current.IsSpeaker || current.IsScreen
                    || !string.Equals(SharedPath(current.Path), desiredPath, StringComparison.OrdinalIgnoreCase))
                {
                    _deferredSharedPlayback = JsonSerializer.Serialize(Held());
                    return false;
                }
            }
            if (incoming.Playing && !_playing) ResumeVideoBoxes();
            else if (!incoming.Playing && _playing) PauseVideoBoxes();
            var localPosition = Position;
            var wantedPosition = double.IsFinite(incoming.PositionSeconds) ? Math.Max(0, incoming.PositionSeconds) : 0;
            if (Math.Abs(localPosition - wantedPosition) > SharedSeekTolerance)
            {
                // Another machine moved the playhead or started this clip part-way in. Seek without
                // restarting the cue and hold the reported position until the decoder gets there.
                _sharedSeekTarget = wantedPosition;
                _sharedSeekUntil = DateTime.UtcNow.AddSeconds(2);
                Seek(wantedPosition);
            }
            else if (_sharedSeekTarget is not null)
            {
                _sharedSeekTarget = null;
            }
            _deferredSharedPlayback = "";
            return true;
        }
        finally { _applyingSharedPlayback = false; }
    }

    /// <summary>Another machine changed replay preferences; refresh local listeners that read them.</summary>
    public void NotifySharedSettingsChanged()
    {
        if (!_ui.CheckAccess()) { _ui.BeginInvoke(new Action(NotifySharedSettingsChanged)); return; }
        StateChanged?.Invoke();
    }

    /// <summary>Files arrived from a Work Together peer: reload the drawing beside the current clip and
    /// retry any media cue that was waiting for its file.</summary>
    public void ExternalFilesChanged()
    {
        if (!_ui.CheckAccess()) { _ui.BeginInvoke(new Action(ExternalFilesChanged)); return; }
        _annotationClipKey = "";
        SyncClipAnnotations();
        StateChanged?.Invoke();
        if (_deferredSharedPlayback is { Length: > 0 } pending) ApplySharedPlayback(pending);
    }

    // ---------- thumbnails ----------

    /// <summary>
    /// Grabs a frame a moment after the decoder opens the file. A MediaPlayer has no picture at
    /// MediaOpened yet, which is why a naive grab produced blank tiles; this seeks in, plays briefly,
    /// then renders. Failures (missing codec) fall back to the tile glyph.
    /// </summary>
    void QueueThumbnail(MediaEntry entry)
    {
        if (!entry.IsVideo || _thumbs.ContainsKey(entry.Path) || _pendingThumbs.Contains(entry.Path)) return;
        if (!File.Exists(entry.Path)) return;
        var attempt = _thumbAttempts.TryGetValue(entry.Path, out var count) ? count : 0;
        if (attempt >= 2) return;
        _thumbAttempts[entry.Path] = attempt + 1;
        _pendingThumbs.Add(entry.Path);

        var player = new MediaPlayer { Volume = 0, ScrubbingEnabled = true };
        var finished = false;
        var delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(420) };
        var guard = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };

        void Finish(bool captured)
        {
            if (finished) return;
            finished = true;
            delay.Stop();
            guard.Stop();
            try
            {
                if (captured)
                {
                    // 16:9 at the size the show page and the clip wall actually draw. A 240-wide
                    // frame was soft once the fill monitors grew.
                    const int width = 640, height = 360;
                    var visual = new DrawingVisual();
                    RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
                    using (var context = visual.RenderOpen())
                    {
                        context.DrawRectangle(Brushes.Black, null, new Rect(0, 0, width, height));
                        // DrawVideo stretches into its rect, so the rect has to carry the clip's own
                        // shape. A centred cover rect keeps a non-16:9 clip from looking squashed
                        // in every thumbnail tile that uses it.
                        var sourceWidth = (double)player.NaturalVideoWidth;
                        var sourceHeight = (double)player.NaturalVideoHeight;
                        if (sourceWidth <= 0 || sourceHeight <= 0) { sourceWidth = width; sourceHeight = height; }
                        var scale = Math.Max(width / sourceWidth, height / sourceHeight);
                        var drawWidth = sourceWidth * scale;
                        var drawHeight = sourceHeight * scale;
                        context.PushClip(new RectangleGeometry(new Rect(0, 0, width, height)));
                        context.DrawVideo(player, new Rect((width - drawWidth) / 2, (height - drawHeight) / 2, drawWidth, drawHeight));
                        context.Pop();
                    }
                    var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(visual);
                    bitmap.Freeze();
                    if (IsUsable(bitmap))
                    {
                        _thumbs[entry.Path] = bitmap;
                        ThumbnailReady?.Invoke(entry.Path);
                    }
                    else if (attempt + 1 < 2 && !_thumbs.ContainsKey(entry.Path))
                    {
                        _pendingThumbs.Remove(entry.Path);
                        QueueThumbnail(entry);
                    }
                }
            }
            catch { }
            finally
            {
                _pendingThumbs.Remove(entry.Path);
                try { player.Stop(); player.Close(); } catch { }
            }
        }

        player.MediaOpened += (_, _) =>
        {
            try
            {
                var total = player.NaturalDuration.HasTimeSpan ? player.NaturalDuration.TimeSpan : TimeSpan.FromSeconds(3);
                var at = total > TimeSpan.FromSeconds(1.5) ? TimeSpan.FromSeconds(Math.Min(2, total.TotalSeconds / 3)) : TimeSpan.Zero;
                player.Position = at;
                player.Play();
                player.Pause();
                player.Play();
                delay.Start();
            }
            catch { Finish(false); }
        };
        delay.Tick += (_, _) => { delay.Stop(); player.Pause(); Finish(true); };
        guard.Tick += (_, _) => Finish(false);
        player.MediaFailed += (_, _) => Finish(false);

        guard.Start();
        try { player.Open(new Uri(entry.Path)); } catch { Finish(false); }
    }

    /// <summary>A frame that is one flat color (usually black) means the decoder had nothing yet.</summary>
    static bool IsUsable(BitmapSource bitmap)
    {
        try
        {
            const int sample = 16;
            var stride = bitmap.PixelWidth * 4;
            var pixels = new byte[stride * bitmap.PixelHeight];
            bitmap.CopyPixels(pixels, stride, 0);
            var first = (pixels[0], pixels[1], pixels[2]);
            for (var y = 0; y < bitmap.PixelHeight; y += bitmap.PixelHeight / 4 + 1)
                for (var x = 0; x < bitmap.PixelWidth; x += sample)
                {
                    var i = y * stride + x * 4;
                    if (Math.Abs(pixels[i] - first.Item1) > 8 || Math.Abs(pixels[i + 1] - first.Item2) > 8 || Math.Abs(pixels[i + 2] - first.Item3) > 8)
                        return true;
                }
            return false;
        }
        catch { return false; }
    }

    public void Dispose()
    {
        CameraFeed.AnyHealthChanged -= OnCameraHealthChanged;
        _transport.Stop();
        _seekApply.Stop();
        ResetReplaySessions();
        try { _replay.Dispose(); } catch { }
        StopCamera();
        StopMicrophone();
        StopLiveSources();
        FinishMainAdRun(completed: false);
        StopBackgroundAudio(silent: true);
        foreach (var routed in _clipRouters.Values) routed.Router.Dispose();
        _clipRouters.Clear();
        try { _player.Close(); } catch { }
        try { _background.Close(); } catch { }
    }
}

/// <summary>The media cue on air, shared by Work Together so a play or stop reaches every machine.</summary>
public sealed class MediaPlaybackShare
{
    public string CuePath { get; set; } = "";
    public string CueTag { get; set; } = "";
    public bool Playing { get; set; }
    /// <summary>The playhead in seconds, rounded to half-second steps so Work Together carries it
    /// without sending a new version on every tick. Zero when no file cue is on air.</summary>
    public double PositionSeconds { get; set; }
}

/// <summary>The shared media and camera routing part of a Work Together show.</summary>
public sealed class MediaProductionState
{
    public List<MediaEntry> Library { get; set; } = [];
    public List<MediaPlaylist> Playlists { get; set; } = [];
    public List<string> Folders { get; set; } = [];
    public Dictionary<string, string> MediaTags { get; set; } = [];
    public List<string> CameraSlots { get; set; } = [];
    public List<CameraRoute> CameraRoutes { get; set; } = [];
    public ProgrammeRoute ProgrammeRoute { get; set; } = new();
    public List<QuickLayoutBinding> QuickLayouts { get; set; } = [];
    public List<QuickMediaBinding> QuickMedia { get; set; } = [];
}
