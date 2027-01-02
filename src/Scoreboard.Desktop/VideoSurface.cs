using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// The picture inside a scorebug video element. It watches <see cref="MediaPlayback"/> and only
/// shows the clip when the clip's tag matches the element's tag, so an "Ads" element stays empty
/// while a highlight reel is cued and vice versa. While cued it loops like a stadium screen, and it
/// freezes on the current frame whenever the operator pauses the transport.
/// </summary>
public sealed class VideoSurface : Grid
{
    ScorebugElement _item;
    readonly MediaPlayback? _playback;
    readonly MediaPlayer _player;
    // A VideoDrawing is drawn as WPF content rather than handed to the media overlay. That is what
    // lets a shader effect see the decoded pixels; an effect on a MediaElement is bypassed whenever
    // the player uses the hardware overlay, which is why the chroma key looked "off" on real video.
    readonly VideoDrawing _videoDrawing;
    readonly DrawingBrush _videoBrush;
    readonly Rectangle _video;
    readonly TextBlock? _placeholder = null;
    readonly RectangleGeometry _clip = new();
    // Live camera frames are drawn on this image instead of the video player.
    readonly Image _live = new() { Stretch = Stretch.UniformToFill, Visibility = Visibility.Collapsed };
    // Decoded replay frames are drawn here for the same reason: no media player is involved, so a
    // recorded clip can never come out black or stuck on its first frame.
    readonly Image _replay = new() { Stretch = Stretch.UniformToFill, Visibility = Visibility.Collapsed };
    // The three picture layers travel together inside one grid, so a multi-key picture can be
    // wrapped in a chain of effect hosts without disturbing camera, replay or file drawing.
    readonly Grid _pictures = new();
    // The outermost element holding the picture: the grid itself when nothing is keyed, or the
    // first of the stacked key Borders.
    FrameworkElement? _keyHost;
    ReplayFeed? _replayFeed;
    readonly bool _mute;
    // True for a surface that is showing what the audience gets, even when it is muted. The
    // audience-view monitor is one: silent, but it must never show a replay the audience cannot.
    readonly bool _onAir;
    // A camera and a captured desktop behave the same way here: frames arrive, and the element
    // paints the newest one. Keeping one field for both means a screen is a media piece with no
    // special case in the scorebug's drawing code.
    ILiveSource? _feed;
    string _liveKey = "";
    // The last raw picture from each live source, kept so a crop change can re-cut a paused frame
    // immediately instead of waiting for the next camera/replay update.
    ImageSource? _liveFrame;
    ImageSource? _replayFrame;
    // The cue currently on screen, used to run the clip's own switch animation only on a real cut.
    string? _cueKey;
    /// <summary>Raised when this surface first has a visible picture after being empty or switching
    /// source. The full-display master layers use it to hold the outgoing master until the new
    /// channel has decoded a frame, so switching MASTER A to MASTER B never dips to black.</summary>
    public event Action? PictureChanged;
    bool _notifiedPicture;
    bool _videoReady;
    EventHandler? _videoPresentHandler;
    int _videoPresentFrames;
    /// <summary>True when this surface has an actual picture to show (live frame, replay frame or
    /// a media file that has painted its first frames), not only an empty host.</summary>
    public bool HasPicture => (_live.Visibility == Visibility.Visible && _live.Source is not null)
        || (_replay.Visibility == Visibility.Visible && _replay.Source is not null)
        || (_videoReady && _video.Visibility == Visibility.Visible);
    void NotifyPictureChanged()
    {
        var has = HasPicture;
        if (has == _notifiedPicture) return;
        _notifiedPicture = has;
        try { PictureChanged?.Invoke(); } catch { }
    }
    void ResetVideoReady()
    {
        if (_videoPresentHandler is not null)
        {
            CompositionTarget.Rendering -= _videoPresentHandler;
            _videoPresentHandler = null;
        }
        _videoPresentFrames = 0;
        if (!_videoReady) return;
        _videoReady = false;
        NotifyPictureChanged();
    }
    void WaitForVideoPresent()
    {
        ResetVideoReady();
        _videoPresentFrames = 0;
        EventHandler handler = null!;
        handler = (_, _) =>
        {
            if (_videoPresentHandler != handler) return;
            if (++_videoPresentFrames < 2) return;
            CompositionTarget.Rendering -= handler;
            _videoPresentHandler = null;
            _videoReady = true;
            NotifyPictureChanged();
        };
        _videoPresentHandler = handler;
        CompositionTarget.Rendering += handler;
    }
    FrameworkElement? _switchOverlay;
    Action? _cancelSwitchOverlay;
    int _switchToken;
    string? _loadedPath;
    bool _playing;
    int _appliedSeek;
    // True once the decoder has opened the file, so a re-attached surface knows it already has
    // media loaded and should resume rather than treat itself as brand new.
    bool _opened;
    // A seek while playing pauses the picture and resumes it on the next dispatcher turn; the
    // queued resume owns Play() so this method does not start it inside the same tick.
    bool _resumeQueued;
    // Identifies the cue a queued freeze belongs to, so a timer left over from the previous clip
    // can never pause the new one.
    int _freezeToken;
    // Per-element audio. When this element names a speaker, its clip plays through that output
    // here, so two video boxes can carry two clips to two different speakers.
    AudioRouter? _router;
    string? _routedPath;
    string? _routedDevice;

    /// <param name="showPlaceholder">True only in the studio. The audience output and the preview
    /// stay blank while nothing is cued, so an off-air "VIDEO · GENERAL" label can never go out.</param>
    public VideoSurface(ScorebugElement item, MediaPlayback? playback, bool mute, bool showPlaceholder = true, bool onAir = false)
    {
        _item = item;
        _playback = playback;
        _mute = mute;
        _onAir = onAir;
        ClipToBounds = true;
        // The decoded picture can paint past its layout slot when the aspect ratios differ, so the
        // picture is clipped to the element box explicitly instead of relying on layout only.
        Clip = _clip;
        SizeChanged += (_, _) => SyncClip();

        _player = new MediaPlayer
        {
            IsMuted = mute,
            Volume = mute ? 0 : 1,
            // Scrubbing is only on while paused, where it draws the frame at a seek position. During
            // playback it makes the decoder serve every frame twice and is the main cause of the
            // audience feed's stutter, so Play() switches it back off.
            ScrubbingEnabled = false
        };
        // The drawing's rect is the picture's own shape. Drawing a clip into a 1x1 unit square
        // squashed it before the brush ever saw it, so a preserved-aspect box still squeezed the
        // picture and a fill box cropped the wrong edges. 16:9 stands in until MediaOpened reports
        // the real frame size.
        _videoDrawing = new VideoDrawing { Player = _player, Rect = new Rect(0, 0, 16, 9) };
        _videoBrush = new DrawingBrush(_videoDrawing)
        {
            Stretch = item.PreserveVideoAspect ? Stretch.Uniform : Stretch.UniformToFill,
            AlignmentX = AlignmentX.Center,
            AlignmentY = AlignmentY.Center,
            // The viewbox is the crop: the video keeps painting its decoded frame, and the brush
            // shows only the selected fraction of it.
            ViewboxUnits = BrushMappingMode.RelativeToBoundingBox
        };
        _video = new Rectangle
        {
            Fill = _videoBrush,
            Stretch = Stretch.Fill,
            IsHitTestVisible = false
        };
        // A camera or replay frame arrives at the sensor's native size (often 4K). High-quality
        // filtering keeps a box in the scorebug or a downscaled studio preview sharp instead of
        // turning fine detail into shimmer when the picture is reduced.
        RenderOptions.SetBitmapScalingMode(_live, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(_replay, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(_video, BitmapScalingMode.HighQuality);
        // A surface built from an already-cropped element must start cropped, not wait for the
        // first property edit to call SetElement.
        ApplyCrop();
        ApplyStretch();

        // Re-apply once the picture is in the tree so Play() is honoured. A surface that is
        // re-attached (the studio rebuilt its canvas) picks the picture up where the transport is
        // instead of clearing its source and restarting from frame one.
        _video.Loaded += (_, _) =>
        {
            if (_opened && _playback is { LivePosition: > 0.05 } transport)
            {
                try { _player.Position = TimeSpan.FromSeconds(transport.LivePosition); } catch { }
                _appliedSeek = _playback.SeekVersion;
                _playing = false;
            }
            Apply();
        };
        // A newly opened clip starts from the top; a paused cue holds its very first frame.
        _player.MediaOpened += (_, _) =>
        {
            _opened = true;
            WaitForVideoPresent();
            SyncNaturalSize();
            // Open where the clip actually is: a rebuilt scorebug resumes the picture instead of
            // restarting it, and a fresh cue still starts from the operator's last seek.
            var resume = _playback?.LivePosition ?? 0;
            if (!double.IsFinite(resume) || resume <= 0.05) resume = _playback?.Position ?? 0;
            // Never ask for a point past the end of the clip: seeking beyond a short replay clip
            // left the box black until the transport moved the playhead again.
            if (_player.NaturalDuration.HasTimeSpan && _player.NaturalDuration.TimeSpan.TotalSeconds > 0)
                resume = Math.Min(resume, Math.Max(0, _player.NaturalDuration.TimeSpan.TotalSeconds - 0.1));
            try { _player.Position = TimeSpan.FromSeconds(Math.Max(0, resume)); } catch { }
            _appliedSeek = _playback?.SeekVersion ?? 0;
            if (!CuePlaying() && !_playing)
            {
                // A paused cue opens on the frame at the playhead. The old code rolled the decoder
                // for 240 ms to warm it up, which made opening the multiview look like the clip was
                // playing from the start to the paused point. Scrubbing lets a paused MediaPlayer
                // paint the seek frame without ever going into play.
                var token = ++_freezeToken;
                try
                {
                    _player.ScrubbingEnabled = true;
                    _player.Position = TimeSpan.FromSeconds(Math.Max(0, resume));
                    _player.Pause();
                }
                catch { }
                _playing = false;
                // The first seek can land before the decoder has a frame ready. Nudge it once more
                // while remaining paused, then put the live cover away.
                var settle = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
                settle.Tick += (_, _) =>
                {
                    settle.Stop();
                    if (token != _freezeToken) return;
                    if (CuePlaying())
                    {
                        try { _player.ScrubbingEnabled = false; _player.Play(); } catch { }
                        _playing = true;
                        return;
                    }
                    try
                    {
                        _player.ScrubbingEnabled = true;
                        _player.Position = TimeSpan.FromSeconds(Math.Max(0, resume));
                        _player.Pause();
                    }
                    catch { }
                    if (_live.Source is not null) _live.Visibility = Visibility.Collapsed;
                };
                settle.Start();
                return;
            }
            // The live frame only covered the decoder while it opened the file; the clip is
            // drawing now, so put it away so nothing stale shows through.
            if (_live.Source is not null) _live.Visibility = Visibility.Collapsed;
            Apply();
        };
        _player.MediaEnded += (_, _) => Loop();
        // A decoder that fails mid-seek raises MediaFailed; unhandled, it takes the whole process
        // down. Catch it and blank the element instead, so the show keeps running.
        _player.MediaFailed += (_, _) => Fail();
        _pictures.Children.Add(_video);
        _pictures.Children.Add(_live);
        _pictures.Children.Add(_replay);
        Children.Add(_pictures);

        if (showPlaceholder)
        {
            _placeholder = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(item.MediaTag) ? "VIDEO" : $"VIDEO · {item.MediaTag.ToUpperInvariant()}",
                Foreground = Brushes.White,
                FontSize = Math.Max(9, item.FontSize * 0.6),
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0.55,
                IsHitTestVisible = false
            };
            Children.Add(_placeholder);
        }

        UpdateChromaKey();
        if (_playback is not null) _playback.Changed += Apply;
        Apply();
    }

    /// <summary>
    /// Points an existing surface at a freshly edited element. Reusing the surface is what keeps a
    /// playing clip running when anything else in the studio changes; rebuilding it restarted the
    /// picture from frame one.
    /// </summary>
    public void SetElement(ScorebugElement item)
    {
        _item = item;
        ApplyCrop();
        ApplyStretch();
        if (_placeholder is not null)
            _placeholder.Text = string.IsNullOrWhiteSpace(item.MediaTag) ? "VIDEO" : $"VIDEO · {item.MediaTag.ToUpperInvariant()}";
        UpdateChromaKey();
        Apply();
    }

    /// <summary>
    /// Points the three picture layers at the element's chroma key, or clears the effect when the
    /// key is off. Applying it per layer leaves the studio's placeholder and the element's plate
    /// untouched; only camera, replay and file pictures are keyed.
    /// </summary>
    void UpdateChromaKey()
    {
        // Detach the current host chain (or the bare picture grid) before rebuilding it. Zero
        // tolerance is the off switch: ChromaKeyStack.Active skips that row, and the shader used to
        // key the exact color even at zero, which blanked a picture the operator had un-keyed.
        if (_keyHost is not null && Children.Contains(_keyHost)) Children.Remove(_keyHost);
        // The picture grid is either the child of the innermost key Border, or still a child of
        // this surface when no key is on. Either parent has to let go before it can be inserted
        // again: a Visual that already has a parent cannot be added a second time.
        switch (_pictures.Parent)
        {
            case Border owner: owner.Child = null; break;
            case Panel panel: panel.Children.Remove(_pictures); break;
        }
        _keyHost = null;
        // Fold the single legacy color in as a key, so a picture set before multiple keys existed
        // still renders keyed even before the layout is renormalized.
        var stacked = ChromaKeyStack.Wrap(_pictures, ChromaKeySpec.NormalizeAll(
            _item.ChromaKeys, _item.ChromaKeyColor, _item.ChromaKeyTolerance));
        _keyHost = stacked;
        Children.Insert(0, stacked);
    }

    void SyncClip()
    {
        _clip.Rect = new Rect(0, 0, Math.Max(0, ActualWidth), Math.Max(0, ActualHeight));
        // The source may be much larger than the box (downscaled multiview tile or studio
        // preview). Keep the same high-quality filter after layout so a resize does not drop it.
        RenderOptions.SetBitmapScalingMode(_live, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(_replay, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(_video, BitmapScalingMode.HighQuality);
    }

    /// <summary>The source rectangle selected by the element's four crop percentages.</summary>
    Rect CropRect()
    {
        var left = Math.Clamp(_item.VideoCropLeft, 0, 0.49);
        var top = Math.Clamp(_item.VideoCropTop, 0, 0.49);
        var right = Math.Clamp(_item.VideoCropRight, 0, 0.49);
        var bottom = Math.Clamp(_item.VideoCropBottom, 0, 0.49);
        if (left + right > 0.9) right = Math.Max(0, 0.9 - left);
        if (top + bottom > 0.9) bottom = Math.Max(0, 0.9 - top);
        return new Rect(left, top, Math.Max(0.02, 1 - left - right), Math.Max(0.02, 1 - top - bottom));
    }

    bool IsCropped()
    {
        var crop = CropRect();
        return Math.Abs(crop.X) > 0.0001 || Math.Abs(crop.Y) > 0.0001
            || Math.Abs(crop.Width - 1) > 0.0001 || Math.Abs(crop.Height - 1) > 0.0001;
    }

    /// <summary>
    /// A cropped picture fills its box without distorting the remaining pixels. Cropping is a
    /// source cut, so the selected region is scaled proportionally until it covers the whole box;
    /// any small overflow is hidden by the element's clip. With no crop, Preserve still means
    /// uniform letterboxing.
    /// </summary>
    void ApplyStretch()
    {
        var stretch = IsCropped()
            ? Stretch.UniformToFill
            : _item.PreserveVideoAspect ? Stretch.Uniform : Stretch.UniformToFill;
        _videoBrush.Stretch = stretch;
        _live.Stretch = stretch;
        _replay.Stretch = stretch;
    }

    void ApplyCrop()
    {
        _videoBrush.ViewboxUnits = BrushMappingMode.RelativeToBoundingBox;
        _videoBrush.Viewbox = CropRect();
        // Camera and replay frames are real bitmaps, not a DrawingBrush. Re-cut the last one so a
        // paused replay (and the studio's live preview) changes with the crop fields immediately.
        if (_liveFrame is not null) _live.Source = CropFrame(_liveFrame);
        if (_replayFrame is not null) _replay.Source = CropFrame(_replayFrame);
    }

    /// <summary>Crops a live or replay bitmap to the chosen source region.</summary>
    ImageSource CropFrame(ImageSource source)
    {
        var crop = CropRect();
        if (Math.Abs(crop.X) < 0.0001 && Math.Abs(crop.Y) < 0.0001
            && Math.Abs(crop.Width - 1) < 0.0001 && Math.Abs(crop.Height - 1) < 0.0001) return source;
        if (source is not BitmapSource bitmap) return source;
        try
        {
            var x = Math.Clamp((int)Math.Round(bitmap.PixelWidth * crop.X), 0, bitmap.PixelWidth - 1);
            var y = Math.Clamp((int)Math.Round(bitmap.PixelHeight * crop.Y), 0, bitmap.PixelHeight - 1);
            var width = Math.Clamp((int)Math.Round(bitmap.PixelWidth * crop.Width), 1, bitmap.PixelWidth - x);
            var height = Math.Clamp((int)Math.Round(bitmap.PixelHeight * crop.Height), 1, bitmap.PixelHeight - y);
            var cropped = new CroppedBitmap(bitmap, new Int32Rect(x, y, width, height));
            cropped.Freeze();
            return cropped;
        }
        catch { return source; }
    }

    /// <summary>
    /// The clip this surface should be showing. A muted surface is a preview (studio, program
    /// thumbnail), and only previews see a replay that has been opened but not started.
    /// </summary>
    MediaEntry? Cue() => _mute && !_onAir
        ? _playback?.PreviewFor(_item.MediaTag)
        : _playback?.ActiveFor(_item.MediaTag);

    /// <summary>The clip this surface resolves right now, exposed so a check can prove a monitor and
    /// a preview disagree about a staged replay.</summary>
    public MediaEntry? CurrentCue => Cue();

    /// <summary>
    /// A clip that loops behaves like a stadium screen: rewind and keep rolling. A clip with its
    /// loop switched off holds its last frame and lets the session move to the next playlist item.
    /// </summary>
    void Loop()
    {
        if (_loadedPath is null) { _playing = false; return; }
        var entry = Cue();
        if (entry is null || !entry.Loop || _playback is { IsPlaying: false }) { _playing = false; return; }
        try
        {
            _player.Position = TimeSpan.Zero;
            _player.ScrubbingEnabled = false;
            _player.Play();
            _playing = true;
        }
        catch { _playing = false; }
    }

    void Apply()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(Apply); return; }
        SyncClip();
        try { NotifyPictureChanged(); } catch { }
        var entry = Cue();
        // A cut to another clip or camera can carry its own transition. Snapshot the outgoing
        // picture before any layer is switched, then let it leave over the incoming source.
        var cueKey = entry is null ? ""
            : entry.IsCamera ? $"camera:{entry.CameraIndex}"
            : entry.IsScreen ? $"screen:{entry.ScreenIndex}"
            : $"file:{entry.Path}:{entry.ReplayCue}";
        if (_cueKey is not null && !string.Equals(_cueKey, cueKey, StringComparison.OrdinalIgnoreCase))
            BeginSwitchAnimation(entry);
        _cueKey = cueKey;

        // A replay is decoded to frames by the session, not opened as a media file: the recorded
        // clips are MJPG AVI, which WPF shows as one still frame on a machine without an MJPEG
        // decoder. Every surface shows the session's decoded picture, exactly like a camera.
        if (ShowReplayFrames(entry)) return;

        // A live camera has no file to open: its frames replace the video player until the
        // operator cuts to an instant replay or another clip.
        if (entry is { IsCamera: true } or { IsScreen: true })
        {
            // A live feed has no file for the router to open. Stop the player even when the same
            // camera index is already selected: a surface that previously held a file must never
            // keep its soundtrack playing underneath the camera.
            StopRouting();
            ResetVideoReady();
            try { _player.Stop(); _player.Close(); } catch { }
            _loadedPath = null;
            _opened = false;
            _playing = false;
            ShowLiveSource(entry);
            if (_placeholder is not null) _placeholder.Visibility = Visibility.Collapsed;
            return;
        }
        HideLiveCamera();

        var matches = entry is not null && File.Exists(entry.Path);

        if (!matches)
        {
            StopRouting();
            ResetVideoReady();
            _live.Visibility = Visibility.Collapsed;
            if (_loadedPath is not null)
            {
                // Stop, Close and then clear the player. A player that is only stopped can keep
                // painting its last frame, so the picture is taken out of the visual entirely.
                try { _player.Stop(); _player.Close(); } catch { }
                _loadedPath = null;
                _opened = false;
            }
            _playing = false;
            // Nothing is cued, so the box shows the artwork behind it, not the last video frame.
            _video.Visibility = Visibility.Collapsed;
            if (_placeholder is not null) _placeholder.Visibility = Visibility.Visible;
            return;
        }

        _video.Visibility = Visibility.Visible;
        if (_placeholder is not null) _placeholder.Visibility = Visibility.Collapsed;

        // Each clip carries its own level, and a clip routed to a chosen speaker (on the clip or on
        // this element) is muted here so its sound never comes out of two places at once.
        try
        {
            // Routing is judged for this cue, not for the newest cue on the show: a video on
            // another tag keeps its own sound while a second video is routed to a speaker. A
            // speaker that could not be opened leaves the box silent instead of jumping to
            // whichever other speaker is switched on.
            _player.IsMuted = _mute || !string.IsNullOrWhiteSpace(_item.AudioDevice)
                || (_playback?.RoutedToDeviceFor(entry) ?? false)
                || (_playback?.AudioFailedFor(entry) ?? false);
            // The clip's own level, through the bus that carries its tag.
            var level = (_playback?.VolumeFor(entry) ?? entry.Volume) * (_playback?.GainFor(entry) ?? 1);
            _player.Volume = Math.Clamp(level, 0, 1);
        }
        catch { }
        SyncRouting(entry!);

        if (_loadedPath != entry!.Path)
        {
            ResetVideoReady();
            // A queued freeze from the previous cue must not touch this one.
            _freezeToken++;
            // Opening a file takes a few frames, during which the player is black. Hold the last
            // live picture over it so the scorebug never blinks out between live and replay.
            if (_live.Source is not null) _live.Visibility = Visibility.Visible;
            try
            {
                _player.Close();
                _player.ScrubbingEnabled = false;
                _player.Open(new Uri(entry.Path));
                _loadedPath = entry.Path;
                _playing = false;
                _appliedSeek = _playback?.SeekVersion ?? 0;
                if (CuePlaying()) { _player.Play(); _playing = true; }
            }
            catch
            {
                _loadedPath = null;
                _playing = false;
                if (_placeholder is not null) _placeholder.Visibility = Visibility.Visible;
            }
            return;
        }

        // Same clip already loaded: follow the transport instead of restarting the picture.
        // Scrubbing is enabled for this paused seek so the new frame draws; it is switched off
        // again when playback resumes.
        var isTransportClip = _playback?.NowPlaying is { } transport
            && string.Equals(transport.Path, entry.Path, StringComparison.OrdinalIgnoreCase);
        if (isTransportClip && _playback is not null && _playback.SeekVersion != _appliedSeek)
        {
            _appliedSeek = _playback.SeekVersion;
            _router?.Seek(_playback.Position);
            var resume = _playing && CuePlaying();
            try
            {
                if (resume) { _player.Pause(); _playing = false; }
                _player.ScrubbingEnabled = true;
                _player.Position = TimeSpan.FromSeconds(Math.Max(0, _playback.Position));
                if (resume)
                {
                    // Resume on the next dispatcher turn. Calling Play() in the same tick as
                    // Position is what some decoders do not survive (the seek that closed the app).
                    _resumeQueued = true;
                    Dispatcher.BeginInvoke(() =>
                    {
                        _resumeQueued = false;
                        if (!CuePlaying()) return;
                        try { _player.ScrubbingEnabled = false; _player.Play(); _playing = true; } catch { }
                    });
                    return;
                }
            }
            catch { }
        }

        var desired = CuePlaying();
        if (desired == _playing || _resumeQueued) return;
        try
        {
            if (desired)
            {
                _player.ScrubbingEnabled = false;
                _player.Play();
                _playing = true;
                // The clip is drawing again; the last live frame was only a cover while it opened.
                if (_live.Source is not null) _live.Visibility = Visibility.Collapsed;
            }
            else
            {
                _player.Pause();
                _player.ScrubbingEnabled = true;
                _playing = false;
            }
        }
        catch { }
        if (desired) _router?.Resume(); else _router?.Pause();
    }

    /// <summary>
    /// Whether this element's own cue is rolling. Reading one flag for the whole show meant a camera
    /// take resumed a video the operator had paused on another tag.
    /// </summary>
    bool CuePlaying()
    {
        if (_playback is null) return true;
        var cue = _playback.ActiveFor(_item.MediaTag) ?? _playback.NowPlaying;
        return _playback.IsPlayingFor(cue);
    }

    /// <summary>
    /// Points the drawing rect at the decoded frame's real size. That is what lets the brush's
    /// Stretch letterbox a whole picture (Uniform) or fill the box by cropping evenly
    /// (UniformToFill); with a fixed unit rect both modes worked on a square and the clip came out
    /// cropped or squashed.
    /// </summary>
    void SyncNaturalSize()
    {
        var width = _player.NaturalVideoWidth;
        var height = _player.NaturalVideoHeight;
        if (width <= 0 || height <= 0) return;
        if (Math.Abs(_videoDrawing.Rect.Width - width) < 0.5 && Math.Abs(_videoDrawing.Rect.Height - height) < 0.5) return;
        _videoDrawing.Rect = new Rect(0, 0, width, height);
        ApplyCrop();
    }

    /// <summary>
    /// Plays (or pauses, seeks) this element's clip on its own speaker. Doing nothing when the
    /// element has no speaker is deliberate: that case keeps the player's sound.
    /// </summary>
    void SyncRouting(MediaEntry entry)
    {
        // Only a surface that is actually on an audience output plays sound. Otherwise the studio
        // and every preview would open their own copy of the same speaker and triple the audio.
        if (_mute)
        {
            StopRouting();
            return;
        }
        var device = _item.AudioDevice;
        if (string.IsNullOrWhiteSpace(device))
        {
            StopRouting();
            return;
        }
        _router ??= new AudioRouter();
        if (!string.Equals(_routedPath, entry.Path, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(_routedDevice, device, StringComparison.OrdinalIgnoreCase))
        {
            // Start at the transport's point so joining a running clip stays in sync.
            var start = _playback?.Position ?? 0;
            _router.Play(entry.Path, device,
                Math.Clamp((_playback?.VolumeFor(entry) ?? entry.Volume) * (_playback?.GainFor(entry) ?? 1), 0, 1), start);
            _routedPath = entry.Path;
            _routedDevice = device;
        }
        if (!CuePlaying()) _router.Pause(); else _router.Resume();
        if (_playback is not null)
            _router.SetVolume(Math.Clamp(_playback.VolumeFor(entry) * _playback.GainFor(entry), 0, 1));
    }

    void StopRouting()
    {
        if (_router is null) return;
        _router.Stop();
        _routedPath = null;
        _routedDevice = null;
    }

    void ShowLiveSource(MediaEntry entry)
    {
        var key = entry.IsScreen ? $"screen:{entry.ScreenIndex}" : $"camera:{entry.CameraIndex}";
        if (!string.Equals(_liveKey, key, StringComparison.OrdinalIgnoreCase))
        {
            // Keep the outgoing camera's last picture visible while the new feed opens. The
            // default unsubscribe hides it, which is right when leaving camera for a file, but
            // wrong for a cut between two cameras: that briefly showed an empty video box.
            UnsubscribeLive(keepPicture: true);
            _liveKey = key;
            if (_loadedPath is not null)
            {
                try { _player.Stop(); _player.Close(); } catch { }
                _loadedPath = null;
                _opened = false;
                _playing = false;
            }
            _feed = entry.IsScreen
                ? ScreenFeed.Get(entry.ScreenIndex)
                : CameraFeed.Get(entry.CameraIndex);
            _feed.FrameReady += OnCameraFrame;
            _feed.Start();
            if (_feed.LastFrame is { } existing && _live.Source is null)
            {
                _liveFrame = existing;
                _live.Source = CropFrame(existing);
            }
        }
        // The last frame stays in the image: cutting between cameras, or back from a replay, shows
        // a picture instantly instead of a blank box until the next frame arrives.
        _live.Visibility = Visibility.Visible;
        NotifyPictureChanged();
        _video.Visibility = Visibility.Collapsed;
    }

    /// <summary>Stops listening to the feed; by default also hides its last frame.</summary>
    void UnsubscribeLive(bool keepPicture = false)
    {
        if (_feed is not null) _feed.FrameReady -= OnCameraFrame;
        _feed = null;
        _liveKey = "";
        if (keepPicture) return;
        _liveFrame = null;
        _live.Visibility = Visibility.Collapsed;
        _video.Visibility = Visibility.Visible;
    }

    void OnCameraFrame(ImageSource frame)
    {
        _liveFrame = frame;
        _live.Source = CropFrame(frame);
        NotifyPictureChanged();
    }


    void HideLiveCamera()
    {
        if (_liveKey.Length == 0) return;
        UnsubscribeLive();
    }

    /// <summary>Blanks the element after a decode failure instead of letting it crash the app.</summary>
    void Fail()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(Fail); return; }
        _playing = false;
        _opened = false;
        _loadedPath = null;
        ResetVideoReady();
        try { _player.Stop(); _player.Close(); } catch { }
        _video.Visibility = Visibility.Collapsed;
        _live.Visibility = Visibility.Collapsed;
        if (_placeholder is not null) _placeholder.Visibility = Visibility.Visible;
        NotifyPictureChanged();
    }

    /// <summary>
    /// Draws a replay's decoded frames and reports false for every other cue, which also releases
    /// the subscription so a surface never keeps a picture from a clip it no longer shows.
    /// </summary>
    bool ShowReplayFrames(MediaEntry? entry)
    {
        var feed = _playback?.ReplayFramesFor(_mute && !_onAir);
        if (entry is null || feed is null || !feed.Contains(entry.Path))
        {
            StopReplayFrames();
            return false;
        }
        HideLiveCamera();
        StopRouting();
        if (!ReferenceEquals(_replayFeed, feed))
        {
            StopReplayFrames();
            _replayFeed = feed;
            feed.FrameReady += OnReplayFrame;
        }
        if (_loadedPath is not null)
        {
            // The file is never opened here, so nothing must stay on the player underneath.
            ResetVideoReady();
            try { _player.Stop(); _player.Close(); } catch { }
            _loadedPath = null;
            _opened = false;
        }
        _playing = false;
        _video.Visibility = Visibility.Collapsed;
        if (_placeholder is not null) _placeholder.Visibility = Visibility.Collapsed;
        if (feed.Frame is { } picture)
        {
            _replayFrame = picture;
            _replay.Source = CropFrame(picture);
        }
        _replay.Visibility = Visibility.Visible;
        NotifyPictureChanged();
        return true;
    }

    void StopReplayFrames()
    {
        if (_replayFeed is not null) _replayFeed.FrameReady -= OnReplayFrame;
        _replayFeed = null;
        if (_replay.Visibility != Visibility.Collapsed) _replay.Visibility = Visibility.Collapsed;
        _replay.Source = null;
        _replayFrame = null;
    }

    void OnReplayFrame(System.Windows.Media.Imaging.BitmapSource frame)
    {
        if (_replayFeed is null) return;
        _replayFrame = frame;
        // A prepared replay opens paused, so this may be the only frame the decoder ever sends.
        // Draw it even if the surface was still on the live camera when it arrived; waiting for
        // the next transport change left the preview black until the operator moved the scrubber.
        _replay.Source = CropFrame(frame);
        _replay.Visibility = Visibility.Visible;
        _video.Visibility = Visibility.Collapsed;
        _live.Visibility = Visibility.Collapsed;
        if (_placeholder is not null) _placeholder.Visibility = Visibility.Collapsed;
        NotifyPictureChanged();
    }

    /// <summary>
    /// Takes down any switch overlay still on screen and stops the decoder/timers behind a video
    /// hand-over. Every new take calls this first, so an old fade or switch clip can never keep
    /// painting a second picture beside the incoming one.
    /// </summary>
    void ClearSwitchOverlay()
    {
        _switchToken++;
        var cancel = _cancelSwitchOverlay;
        _cancelSwitchOverlay = null;
        if (cancel is not null) { try { cancel(); } catch { } }
        if (_switchOverlay is not null)
        {
            if (Children.Contains(_switchOverlay)) Children.Remove(_switchOverlay);
            _switchOverlay = null;
        }
    }

    /// <summary>
    /// Plays the cue's own switch video over this box. A replay is decoded frames, not a media
    /// player, so its switch cannot borrow the player: a clip is painted on top of the incoming
    /// picture through a VideoDrawing instead. False when the cue carries no usable clip, so the
    /// ordinary fade/slide/zoom (or a cut) runs as before.
    /// </summary>
    bool TryPlaySwitchVideo(MediaEntry? incoming)
    {
        if (incoming is null) return false;
        // A Cut is a hard cut, even when the cue still carries a switch video path.
        if (MediaLibrary.NormalizeTransition(incoming.Transition) == "Cut") return false;
        var path = incoming.SwitchVideoPath;
        if (string.IsNullOrWhiteSpace(path) || !IsLoaded) return false;
        if (System.IO.Path.GetExtension(path).ToLowerInvariant()
            is not (".mp4" or ".m4v" or ".wmv" or ".avi" or ".mov" or ".mkv" or ".webm")) return false;
        if (!File.Exists(path)) return false;
        var width = (int)Math.Round(ActualWidth);
        var height = (int)Math.Round(ActualHeight);
        if (width < 2 || height < 2) return false;
        var player = new MediaPlayer { IsMuted = true, ScrubbingEnabled = false };
        // Draw the hand-over clip at its own shape and cover the box with it, so a switch video
        // that is not 16:9 neither squashes nor letterboxes over the incoming replay.
        var drawing = new VideoDrawing { Player = player, Rect = new Rect(0, 0, 16, 9) };
        var brush = new DrawingBrush(drawing) { Stretch = Stretch.UniformToFill };
        void FitVideo()
        {
            var videoWidth = player.NaturalVideoWidth;
            var videoHeight = player.NaturalVideoHeight;
            if (videoWidth > 0 && videoHeight > 0) drawing.Rect = new Rect(0, 0, videoWidth, videoHeight);
        }
        FitVideo();
        var startSeconds = Math.Clamp(double.IsFinite(incoming.SwitchVideoStartSeconds) ? incoming.SwitchVideoStartSeconds : 0, 0, 3600);
        var cutSeconds = Math.Clamp(incoming.SwitchVideoCutSeconds, 0, 30);
        var cover = new Rectangle { Fill = brush, IsHitTestVisible = false };
        // A keyed switch clip paints its keyed colors out instead of covering the replay with a
        // solid rectangle. With no keys the cover stays the bare rectangle.
        var keys = ChromaKeySpec.NormalizeAll(incoming.SwitchVideoChromaKeys, "", 0.16);
        FrameworkElement overlay = ChromaKeyStack.Wrap(cover, keys);
        Panel.SetZIndex(overlay, 1001);
        Children.Add(overlay);
        _switchOverlay = overlay;
        var token = ++_switchToken;
        DispatcherTimer? cutTimer = null;
        DispatcherTimer? guardTimer = null;
        void StopTimers()
        {
            cutTimer?.Stop(); cutTimer = null;
            guardTimer?.Stop(); guardTimer = null;
        }
        void Cleanup()
        {
            StopTimers();
            if (ReferenceEquals(_switchOverlay, overlay))
            {
                if (Children.Contains(overlay)) Children.Remove(overlay);
                _switchOverlay = null;
            }
            if (ReferenceEquals(_cancelSwitchOverlay, Cleanup)) _cancelSwitchOverlay = null;
            try { player.Stop(); player.Close(); } catch { }
        }
        void Finish()
        {
            if (token != _switchToken || !ReferenceEquals(_switchOverlay, overlay)) return;
            Cleanup();
        }
        void StartGuard(double seconds)
        {
            guardTimer?.Stop();
            guardTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Clamp(seconds, 2, 125)) };
            guardTimer.Tick += (_, _) => { guardTimer?.Stop(); guardTimer = null; Finish(); };
            guardTimer.Start();
        }
        _cancelSwitchOverlay = Cleanup;
        player.MediaOpened += (_, _) =>
        {
            if (token != _switchToken || !ReferenceEquals(_switchOverlay, overlay)) return;
            FitVideo();
            if (startSeconds > 0.001)
            {
                try { player.Position = TimeSpan.FromSeconds(startSeconds); } catch { }
            }
            try { player.Play(); } catch { Finish(); return; }
            // The cut beat is measured from when the clip actually starts, not from the file open.
            guardTimer?.Stop(); guardTimer = null;
            if (cutSeconds > 0.001)
            {
                cutTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(cutSeconds) };
                cutTimer.Tick += (_, _) => { cutTimer?.Stop(); cutTimer = null; Finish(); };
                cutTimer.Start();
                StartGuard(cutSeconds + 2);
            }
            else if (player.NaturalDuration.HasTimeSpan)
                StartGuard(player.NaturalDuration.TimeSpan.TotalSeconds + 2);
            else StartGuard(30);
        };
        // A clip that never opens must never leave the replay covered in black.
        player.MediaFailed += (_, _) => Finish();
        player.MediaEnded += (_, _) => Finish();
        StartGuard(20);
        try { player.Open(new Uri(path)); }
        catch { Finish(); return false; }
        return true;
    }

    /// <summary>
    /// Holds a still of the outgoing picture over the new source and animates it away. The still is
    /// important for camera cuts: the old frame is already visible while the next camera opens, so
    /// a fade, slide or zoom reads as a deliberate switch rather than a flash of black.
    /// </summary>
    void BeginSwitchAnimation(MediaEntry? incoming)
    {
        var transition = MediaLibrary.NormalizeTransition(incoming?.Transition);
        var seconds = MediaLibrary.NormalizeTransitionSeconds(incoming?.TransitionSeconds ?? MediaLibrary.DefaultTransitionSeconds);
        // A new cut always replaces an animation that has not finished yet. A Cut then shows the
        // incoming source immediately instead of letting the old fade linger over it.
        ClearSwitchOverlay();
        // A replay can carry its own hand-over video; it covers the incoming picture until its cut
        // beat, so the ordinary still-over-still animation is not used for that cue. A Cut never
        // plays a switch video: it reveals the incoming picture at once.
        if (transition == "Cut" || seconds <= 0.02 || !IsLoaded) return;
        if (TryPlaySwitchVideo(incoming)) return;
        // The outgoing frame has to be captured after layout has settled. Calling Render on a box
        // that had only just been resized produced a blank still, so the switch looked like a cut
        // to black instead of a fade/slide/zoom.
        UpdateLayout();
        var width = (int)Math.Round(ActualWidth);
        var height = (int)Math.Round(ActualHeight);
        if (width < 2 || height < 2) return;
        RenderTargetBitmap snapshot;
        try
        {
            snapshot = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            snapshot.Render(this);
            snapshot.Freeze();
        }
        catch { return; }

        var token = ++_switchToken;
        var duration = TimeSpan.FromSeconds(seconds);
        var easing = new CubicEase { EasingMode = EasingMode.EaseInOut };
        void FinishOverlay(FrameworkElement element)
        {
            if (token != _switchToken || !ReferenceEquals(_switchOverlay, element)) return;
            Children.Remove(element);
            _switchOverlay = null;
        }
        void FinishAfter(FrameworkElement element)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(0.05, seconds)) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                FinishOverlay(element);
            };
            timer.Start();
        }

        // Door opening / closing: the outgoing still is cut down the middle and its two halves
        // move like door leaves. Opening spreads them off screen to reveal the incoming source;
        // closing brings them together while they fade, so the incoming picture takes over.
        if (transition is "DoorOpen" or "DoorClose")
        {
            var half = Math.Max(1, width / 2);
            var right = Math.Max(1, width - half);
            var leftHalf = new CroppedBitmap(snapshot, new Int32Rect(0, 0, half, height));
            var rightHalf = new CroppedBitmap(snapshot, new Int32Rect(half, 0, Math.Min(right, snapshot.PixelWidth - half), height));
            leftHalf.Freeze();
            rightHalf.Freeze();
            var doors = new Canvas { Width = width, Height = height, IsHitTestVisible = false };
            var left = new Image { Source = leftHalf, Width = half, Height = height, Stretch = Stretch.Fill };
            var rightImage = new Image { Source = rightHalf, Width = right, Height = height, Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(left, BitmapScalingMode.HighQuality);
            RenderOptions.SetBitmapScalingMode(rightImage, BitmapScalingMode.HighQuality);
            Canvas.SetLeft(left, 0);
            Canvas.SetLeft(rightImage, half);
            doors.Children.Add(left);
            doors.Children.Add(rightImage);
            var leftMove = new TranslateTransform();
            var rightMove = new TranslateTransform();
            left.RenderTransform = leftMove;
            rightImage.RenderTransform = rightMove;
            var leftFrom = transition == "DoorOpen" ? 0 : (double)-half;
            var leftTo = transition == "DoorOpen" ? (double)-half : 0;
            var rightFrom = transition == "DoorOpen" ? 0 : (double)half;
            var rightTo = transition == "DoorOpen" ? (double)half : 0;
            leftMove.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(leftFrom, leftTo, duration) { EasingFunction = easing });
            rightMove.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(rightFrom, rightTo, duration) { EasingFunction = easing });
            if (transition == "DoorClose")
                doors.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0, duration) { EasingFunction = easing });
            Panel.SetZIndex(doors, 1000);
            Children.Add(doors);
            _switchOverlay = doors;
            FinishAfter(doors);
            return;
        }

        var overlay = new Image
        {
            Source = snapshot,
            Width = width,
            Height = height,
            Stretch = Stretch.Fill,
            IsHitTestVisible = false,
            Opacity = 1
        };
        Panel.SetZIndex(overlay, 1000);
        Children.Add(overlay);
        _switchOverlay = overlay;
        if (transition == "Slide")
        {
            var slide = new TranslateTransform(0, 0);
            overlay.RenderTransform = slide;
            slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, width, duration) { EasingFunction = easing });
        }
        else if (transition == "Zoom")
        {
            overlay.RenderTransformOrigin = new Point(0.5, 0.5);
            var scale = new ScaleTransform(1, 1);
            overlay.RenderTransform = scale;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 1.14, duration) { EasingFunction = easing });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 1.14, duration) { EasingFunction = easing });
        }
        else if (transition == "Flip")
        {
            overlay.RenderTransformOrigin = new Point(0.5, 0.5);
            var flip = new ScaleTransform(1, 1);
            overlay.RenderTransform = flip;
            flip.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 0, duration) { EasingFunction = easing });
        }
        else if (transition == "Wipe")
        {
            var clip = new RectangleGeometry(new Rect(0, 0, width, height));
            overlay.Clip = clip;
            clip.BeginAnimation(RectangleGeometry.RectProperty,
                new RectAnimation { From = new Rect(0, 0, width, height), To = new Rect(width, 0, 0, height), Duration = duration, EasingFunction = easing });
        }
        // CrossFade and Fade use the same smooth outgoing dissolve; Fade keeps its old look.
        var fade = new DoubleAnimation(1, 0, duration) { EasingFunction = easing };
        if (transition is "Flip" or "Wipe")
        {
            FinishAfter(overlay);
            return;
        }
        fade.Completed += (_, _) => FinishOverlay(overlay);
        overlay.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    public void Dispose()
    {
        if (_playback is not null) _playback.Changed -= Apply;
        ResetVideoReady();
        StopReplayFrames();
        StopRouting();
        _router?.Dispose();
        _router = null;
        HideLiveCamera();
        _playing = false;
        _opened = false;
        ClearSwitchOverlay();
        try { _player.Stop(); _player.Close(); } catch { }
    }
}
