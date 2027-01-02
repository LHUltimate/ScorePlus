using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using System.Text.Json;
using System.Text.Json.Nodes;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

public sealed class ScorebugCanvasView : Grid
{
    readonly ScorebugCatalog _catalog;
    readonly GameEngine _engine;
    readonly Func<GameState> _stateProvider;
    readonly bool _live;
    // Which artwork this view draws. The audience output resolves it from its own display; the
    // window preview resolves it from that window's staged selection.
    readonly Func<ScorebugLayout> _layoutProvider;
    // The layouts above this feed, so a live-layout element cannot contain itself.
    readonly HashSet<string> _layoutChain;
    readonly Canvas _canvas = new() { Background = Brushes.Transparent, ClipToBounds = true };
    // The layout backdrop sits below the master video layers; the artwork canvas sits above them.
    // Keeping the master layers between the two means a layout hand-over only transforms the
    // artwork and backdrop, never the MASTER A/B video.
    readonly Border _backdrop = new() { IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    readonly Grid _masterHost = new() { IsHitTestVisible = false, ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    // A full-frame on-air image sits above all artwork and hand-overs: when a still is put on
    // air it is the whole picture until it is stopped, cleared or replaced.
    readonly Grid _imageHost = new() { IsHitTestVisible = false, ClipToBounds = true, Background = Brushes.Black, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    readonly Image _onAirImage = new() { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
    string _onAirImagePath = "";
    // Everything the view draws sits on this stage, so a layout hand-over can hold the outgoing
    // artwork on top of the incoming one while it slides or dissolves away.
    readonly Grid _stage = new() { ClipToBounds = true };
    // Which display this view is a feed of; null means the display being edited. A preview view
    // follows the operator's display picker, so this can change with SetDisplay without rebuilding
    // the whole window.
    string? _displayId;
    string? _drawnLayoutId;
    ScorebugLayout? _drawnLayout;
    // What the last audience build drew, so a studio-only change cannot replay its entrance
    // animations (the possession arrow slide in particular) on air.
    string? _drawnSignature;
    // The publish the drawn look arrived on. A layout can be taken again without changing identity
    // (a saved state, a layer toggled off), so the take is what decides whether to animate.
    int _drawnSerial;
    FrameworkElement? _swapOverlay;
    // Pieces that exist only while a hand-over runs, and the timer that ends an exit or a scoped
    // arrival. Both belong to the swap, not to the layout, so FinishSwap takes them down together.
    Canvas? _swapPieces;
    DispatcherTimer? _swapTimer;
    // Temporary pieces from a value-change animation. They live above the layout for the length
    // of that flourish and are removed on the next value change, rebuild or stop.
    Canvas? _valuePieces;
    DispatcherTimer? _valueTimer;
    // A touchdown or field goal plays over the whole graphic: every item takes its part of the
    // clip, temporary pieces sit above the layout, and both are cleared when the event ends.
    Canvas? _scorePieces;
    DispatcherTimer? _scoreTimer;
    // A score celebration can also be a full-frame video. The player is owned by this view so a
    // rebuild, a new score or closing the feed can stop it and release the decoder.
    MediaPlayer? _scoreVideoPlayer;
    FrameworkElement? _scoreVideoOverlay;
    DispatcherTimer? _scoreVideoTimer;
    // Whole-graphic tracks run once on the canvas, not once per item, so a scale or spin keeps
    // the scorebug together. The flag distinguishes that transform from the layout hand-over.
    bool _scoreCanvasAnimated;
    readonly List<(ScorebugElement Item, FrameworkElement Host)> _scoreAnimated = [];
    // The layers whose printed value changed on the current paint pass. A score motion is aimed at
    // these, so a plain key never fades every plate in the layout.
    readonly HashSet<string> _valueChanged = new(StringComparer.OrdinalIgnoreCase);
    // The layers a score motion owns this moment. The paint must leave their opacity and transform
    // alone: it used to snap the host back to its design level on the next clock tick, so a score
    // motion lasted one frame and the layer looked like it played its ordinary transition.
    readonly HashSet<string> _scoreAnimatedIds = new(StringComparer.OrdinalIgnoreCase);
    // The last scoring action this view has already celebrated.
    long _lastScoreSequence;
    // The hand-over video is drawn through a video brush so its chroma shader reaches the frames.
    MediaPlayer? _swapPlayer;
    // A staged layout's hand-over video is opened before Update Output, so the first frame is
    // already available when the cut actually starts.
    MediaPlayer? _preparedTransitionPlayer;
    string _preparedTransitionPath = "";
    // The mark in the prepared player is parked on, so a different take re-seeks it.
    double _preparedTransitionStart;
    // Hosts whose position is travelling from an outgoing layout's spot to the incoming spot.
    readonly List<(ScorebugElement Item,FrameworkElement Host,Transform Original)> _swapMoves = [];
    readonly MediaPlayback? _playback;
    // Optional node-rule runtime. When present, this view draws the runtime's temporary copy of
    // the layout (matched actions only); the saved design is never changed.
    readonly AutomationRuntime? _automation;
    readonly bool _muteVideo;
    // A silent monitor of the audience picture (not a preview), so it follows the on-air cue.
    readonly bool _onAirVideo;
    // A channel stream puts a camera behind the artwork; the layout's own backdrop would hide it.
    // A transparent live-layout element also clears its nested layout's backdrop without a rebuild.
    bool _transparentBackdrop;
    // A nested feed must follow every game value, not just the clocks a preview copies.
    readonly bool _liveValues;
    readonly bool _fillBox;
    // Live T-bar mix: the preview layout drawn over the live layout at progress 0..1.
    ScorebugCanvasView? _mixView;
    string _mixLayoutId = "";
    /// <summary>True on the mix overlay's own view so it never draws another mix inside itself.</summary>
    public bool SuppressLiveMix { get; set; }
    /// <summary>Set while a saved game or a new game replaces the show. The first layout rebuild
    /// must not look like an operator hand-over and play a transition video just because the
    /// loaded design changed.</summary>
    public static bool SuppressTransitions { get; set; }
    readonly Viewbox _viewbox;
    readonly Dictionary<string, (FrameworkElement Host, FrameworkElement Content)> _visuals = [];
    // Full-display video layers for the MASTER A and MASTER B tags. They sit in _masterHost, above
    // the layout backdrop and below the artwork canvas, so layout hand-overs never transform them.
    sealed class MasterLayer
    {
        public required Border Host { get; init; }
        public required VideoSurface Surface { get; init; }
        public Action? PictureHandler { get; set; }
        public int Order { get; set; }
    }
    readonly Dictionary<string, MasterLayer> _masterLayers = new(StringComparer.OrdinalIgnoreCase);
    // The master tag currently visible, so switching MASTER A to MASTER B can hold the old picture
    // over the cut until the new master surface has a decoded frame.
    string _masterShownTag = "";
    bool _syncingMasterLayers;
    // Hosts whose transform or opacity is owned by a running hand-over; the value painter must not
    // snap them back to the design pose during the take.
    readonly HashSet<string> _swapAnimatedIds = new(StringComparer.OrdinalIgnoreCase);
    // Keyed by element id so a rebuild can keep the surface (and the running picture) alive.
    readonly Dictionary<string, VideoSurface> _videoSurfaces = [];
    readonly Dictionary<string, HtmlSurface> _htmlSurfaces = [];
    readonly Dictionary<string, (ScorebugAnimation Animation, double Opacity, string Motion, double Rotation)> _animations = [];
    readonly Dictionary<string,string> _backgrounds = [];
    readonly Dictionary<string,bool> _transparentStates = [];
    readonly Dictionary<string,string> _borders = [];
    // The last time/date/timecode text written for each element, so a fast tick writes once a frame.
    readonly Dictionary<string,string> _wallText = [];
    // The last publish serial this view painted. A new take rebuilds every brush, so a material or
    // texture changed in the studio always reaches the audience output on the next publish.
    int _paintSerial = -1;
    // The game values (everything except the moving clocks) the last paint saw. When only the
    // clocks moved, the second tick updates the clock text and skips the whole artwork pass.
    string _clockValueSignature = "";
    // Value switch delay: what each element is currently printing, and the wait before a change
    // lands. The operator sets the delay in Preferences; 0 prints instantly.
    readonly Dictionary<string,string> _shownText = [];
    // Blended layers are composited into a bitmap because WPF has no blend modes. The overlay is
    // inserted at the layer's own child index, so it still sits in the right stack position.
    readonly Dictionary<string, Image> _blendOverlays = [];
    readonly DispatcherTimer _blendTimer = new() { Interval = TimeSpan.FromMilliseconds(140) };
    bool _blending;
    // The logic rule that was in force on each element last tick, so the exit action runs once when
    // a condition clears instead of every frame.
    readonly Dictionary<string, ElementLogicRule?> _logicRule = [];
    // The host transform each shaking element had before its logic Shake began, so clearing the
    // condition puts the element back exactly where it was.
    readonly Dictionary<string, Transform?> _logicShakeOriginal = [];
    readonly Dictionary<string,(string Target, System.Windows.Threading.DispatcherTimer Timer)> _pendingText = [];
    bool _flushDelay;
    // The game's replay counter as this view last drew it. A change means an action asked for its
    // animation again even though the words it prints did not change.
    int _seenAnimationPulse;
    bool _disposed;
    // Time-of-day text is not driven by the game clock, so it gets its own one-second pulse;
    // otherwise a layout with {{TIME}} freezes whenever no clock is running.
    readonly System.Windows.Threading.DispatcherTimer _wallClock = new() { Interval = TimeSpan.FromSeconds(1) };
    // Per-layer in/out points. The clock only runs while a layout actually has a timed layer, so
    // an ordinary scorebug pays nothing for the timeline feature.
    readonly System.Windows.Threading.DispatcherTimer _timelineClock = new() { Interval = TimeSpan.FromMilliseconds(100) };
    readonly Func<double>? _timelineProvider;
    double? _timelineOverride;
    bool _timelineSuppressed;

    /// <param name="publishedLayout">True for the audience output: it follows the layout that was
    /// actually published, not the one being designed in the preview.</param>
    /// <param name="publishedLayout">True for the audience output: it follows the layout that was
    /// actually published, not the one being designed in the preview.</param>
    /// <param name="layoutProvider">Draws exactly the layout this view belongs to (a specific
    /// display's on-air layout, or a window's staged one). Overrides <paramref name="publishedLayout"/>.</param>
    public ScorebugCanvasView(ScorebugCatalog catalog, GameEngine engine, Func<GameState>? stateProvider=null, MediaPlayback? playback=null, bool muteVideo=true, bool publishedLayout=false, Func<ScorebugLayout>? layoutProvider=null, bool onAirVideo=false, string? displayId=null, AutomationRuntime? automation=null,
        IReadOnlySet<string>? layoutChain=null, bool liveValues=false, bool fillBox=false, Func<double>? timelineProvider=null, bool transparentBackdrop=false)
    {
        _catalog=catalog;_engine=engine;_live=stateProvider is null;_automation=automation;
        _timelineProvider=timelineProvider;
        _liveValues=liveValues;
        _fillBox=fillBox;
        _layoutChain=layoutChain is null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(layoutChain,StringComparer.OrdinalIgnoreCase);
        _displayId=displayId;
        _layoutProvider = layoutProvider ?? (publishedLayout ? () => _catalog.PublishedLayout : () => _catalog.Layout);
        _stateProvider=stateProvider??(()=>_engine.State);
        _playback=playback;_muteVideo=muteVideo;_onAirVideo=onAirVideo;_transparentBackdrop=transparentBackdrop;
        _stage.Children.Add(_backdrop);
        _stage.Children.Add(_masterHost);
        _stage.Children.Add(_canvas);
        RenderOptions.SetBitmapScalingMode(_onAirImage, BitmapScalingMode.HighQuality);
        _imageHost.Children.Add(_onAirImage);
        _imageHost.Visibility = Visibility.Collapsed;
        Panel.SetZIndex(_imageHost, 100000);
        _stage.Children.Add(_imageHost);
        _viewbox=new Viewbox { Stretch=fillBox?Stretch.Fill:Stretch.Uniform, Child=_stage };
        // The whole artwork is drawn at design size and scaled by this Viewbox. High-quality bitmap
        // scaling keeps downscaled videos and stills clean in previews, multiview tiles and 4K -> HD.
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(_viewbox, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(_stage, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(_canvas, BitmapScalingMode.HighQuality);
        Children.Add(_viewbox);
        _catalog.Changed+=Rebuild;
        if(_automation is not null)_automation.Changed+=Rebuild;
        if(_playback is not null)_playback.Changed+=UpdateMasterOrder;
        // A roster edit changes what a specific-player binding prints, without touching the game.
        RosterStore.Changed+=UpdateValues;
        _engine.Changed+=UpdateEngineValues;
        // A decimal column ticks many times a second; only the clock text follows that event.
        _engine.FractionsChanged+=UpdateFractionValues;
        _blendTimer.Tick+=(_,_)=>{_blendTimer.Stop();ApplyBlending();};
                // A timecode changes at 25 frames a second, so it runs at 40 ms per tick; plain time and
        // date text still cost one tick a second. It used to tick every millisecond (1000 times a
        // second per view), which starved the dispatcher and made the studio lag.
        _wallClock.Tick+=(_,_) =>{
            SyncWallClockRate();
            // A timecode prints frames, but only the clock text changes, so only the clock text is
            // written, and only when its words actually changed.
            if(UsesTimecode()||UsesWallClock())UpdateWallClockText();};
        // Pick the rate straight away: a view built on a timecode layout must not wait a whole
        // second before its first 40 ms tick, or the timecode reads late after every layout change.
        SyncWallClockRate();
        _wallClock.Start();
        _timelineClock.Tick+=(_,_)=>ApplyTimelineToVisuals();
        _lastScoreSequence=_stateProvider().LastScoreSequence;
        _seenAnimationPulse=_stateProvider().AnimationPulse;
        Rebuild();
        ApplyElementLogic(_stateProvider());
        ScheduleBlending();
    }

    /// <summary>The artwork this view is drawing: the design being previewed, or the published one.</summary>
    public ScorebugLayout Layout => _automation?.Effective(_displayId,_layoutProvider()) ?? _layoutProvider();

    /// <summary>
    /// The live-layout loop guard for children of <paramref name="layout"/>: every ancestor layout
    /// plus this layout. Built fresh on each rebuild because the layout a view draws can change
    /// (a published take or the composite of pinned layers), and a stale chain used to make a
    /// layout that embeds the old on-air layout show a false "LAYOUT LOOP" on the audience output.
    /// </summary>
    IReadOnlySet<string> LayoutChainFor(ScorebugLayout layout)
    {
        var chain=new HashSet<string>(_layoutChain,StringComparer.OrdinalIgnoreCase);
        if(!string.IsNullOrWhiteSpace(layout.Id))chain.Add(layout.Id);
        return chain;
    }

    /// <summary>The display this feed belongs to, or null for the display being edited.</summary>
    public string? DisplayId => _displayId;

    /// <summary>
    /// Points a preview feed at another display without closing the window. The display owns the
    /// full-screen MASTER A/B switch and layout-conditionals scope, so a stale display id made the
    /// preview paint the wrong display's master layers. A display change is not a take: the redraw
    /// skips the hand-over animation and keeps the running video surfaces.
    /// </summary>
    public void SetDisplay(string? displayId)
    {
        displayId = string.IsNullOrWhiteSpace(displayId) ? null : displayId.Trim();
        if (string.Equals(_displayId, displayId, StringComparison.OrdinalIgnoreCase)) return;
        _displayId = displayId;
        RemoveLiveMixView();
        // Force the artwork pass even when the layout signature is unchanged, and clear the drawn
        // ids so Rebuild sees no hand-over to play for a plain display switch.
        _drawnLayoutId = null;
        _drawnLayout = null;
        _drawnSignature = null;
        _drawnSerial = -1;
        Rebuild();
    }

    /// <summary>
    /// Opens this layout's hand-over video ahead of time. Preloading takes the media stack's startup
    /// cost out of the cut, and the player prepared here is consumed by the next video swap.
    /// </summary>
    public void PrepareTransition(ScorebugLayout layout)
    {
        if (SuppressTransitions) return;
        if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(()=>PrepareTransition(layout));return;}
        PrepareTransition(layout.TransitionVideoPath,layout.TransitionVideoStartSeconds);
    }

    void PrepareTransition(string? path,double start)
    {
        path=(path??"").Trim();
        start=Math.Clamp(double.IsFinite(start)?start:0,0,3600);
        if(string.Equals(path,_preparedTransitionPath,StringComparison.OrdinalIgnoreCase)
            &&Math.Abs(start-_preparedTransitionStart)<0.001&&_preparedTransitionPlayer is not null)return;
        ReleasePreparedTransition();
        if(path.Length==0||!System.IO.File.Exists(path))return;
        var extension=System.IO.Path.GetExtension(path).ToLowerInvariant();
        if(extension is not (".mp4" or ".m4v" or ".wmv" or ".avi" or ".mov" or ".mkv" or ".webm"))return;
                var player=new MediaPlayer{IsMuted=true,ScrubbingEnabled=true};
        _preparedTransitionPlayer=player;
        _preparedTransitionPath=path;
        _preparedTransitionStart=start;
        player.MediaOpened+=(_,_) =>{
            if(!ReferenceEquals(_preparedTransitionPlayer,player))return;
            // Park on the operator's mark in while the layout waits on stage. The swap must not
            // seek again: that seek is what kept the video cold until after the cut.
            try{player.Position=TimeSpan.FromSeconds(start);player.Pause();}catch{}
        };
        player.MediaFailed+=(_,_)=>{
            if(ReferenceEquals(_preparedTransitionPlayer,player))ReleasePreparedTransition();
        };
        try{player.Open(new Uri(path));}catch{ReleasePreparedTransition();}
    }

    MediaPlayer? TakePreparedTransition(string path)
    {
        if(_preparedTransitionPlayer is null||!string.Equals(_preparedTransitionPath,path,StringComparison.OrdinalIgnoreCase))return null;
        var player=_preparedTransitionPlayer;
        _preparedTransitionPlayer=null;
        _preparedTransitionPath="";
        return player;
    }

    void ReleasePreparedTransition()
    {
        if(_preparedTransitionPlayer is not { } player)return;
        _preparedTransitionPlayer=null;
        _preparedTransitionPath="";
        try{player.Stop();player.Close();}catch{}
    }

    /// <summary>
    /// Keeps the full-display MASTER A / MASTER B video layers at the layout's design size. A clip
    /// carrying either tag fills the display with no tagged video box in the layout. The layers live
    /// between the layout backdrop and the artwork canvas, so layout hand-overs never transform them.
    /// </summary>
    void SyncMasterLayers(ScorebugLayout layout, List<UIElement> live)
    {
        if (_playback is null || _syncingMasterLayers) return;
        _syncingMasterLayers = true;
        try
        {
            // Each layout chooses whether MASTER A / MASTER B cover its whole screen. With the
            // toggle off, those clips only show inside layout video boxes tagged MASTER A/B.
            if (!layout.MasterFullFrame)
            {
                RemoveAllMasterLayers();
                return;
            }
            var width = Math.Max(1, layout.Width);
            var height = Math.Max(1, layout.Height);
            var orders = new int[MediaLibrary.MasterTags.Length];
            for (var index = 0; index < orders.Length; index++)
                orders[index] = _playback.MasterOrder(MediaLibrary.MasterTags[index], preview: _muteVideo && !_onAirVideo);
            // On a full-screen layout only the newest master channel stays on video: taking MASTER A
            // takes MASTER B off video, and the other way round. With the toggle off, layout boxes
            // tagged MASTER A and MASTER B can show both masters at the same time.
            var keep = ScorebugDisplay.FullFrameMasterIndex(layout.MasterFullFrame, orders);
            var targetTag = keep >= 0 && keep < MediaLibrary.MasterTags.Length ? MediaLibrary.MasterTags[keep] : "";
            var activeTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < MediaLibrary.MasterTags.Length; index++)
            {
                var tag = MediaLibrary.MasterTags[index];
                var order = orders[index];
                // Only build a full-display layer while a clip for that master channel is cued, so an
                // ordinary show keeps exactly the video surfaces its layout defines.
                if (order <= 0) continue;
                activeTags.Add(tag);
                var item = new ScorebugElement
                {
                    Name = tag,
                    Kind = ScorebugElementKind.Video,
                    MediaTag = tag,
                    X = 0, Y = 0, Width = width, Height = height,
                    // Fill the entire display (cover, cropping evenly) rather than letterboxing.
                    PreserveVideoAspect = false,
                    Opacity = 1,
                    Visible = true
                };
                if (!_masterLayers.TryGetValue(tag, out var layer))
                {
                    var surface = new VideoSurface(item, _playback, _muteVideo, showPlaceholder: false, onAir: _onAirVideo);
                    var host = new Border
                    {
                        Child = surface,
                        Background = Brushes.Transparent,
                        BorderThickness = new Thickness(0),
                        ClipToBounds = true,
                        IsHitTestVisible = false,
                        HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Top,
                        Width = width,
                        Height = height
                    };
                    layer = new MasterLayer { Host = host, Surface = surface };
                    layer.PictureHandler = () =>
                    {
                        if (_disposed) return;
                        // The incoming master has its first frame: swap the held outgoing picture
                        // out now, with no gap to black.
                        SyncMasterLayers(Layout, []);
                    };
                    surface.PictureChanged += layer.PictureHandler;
                    _masterLayers[tag] = layer;
                    _masterHost.Children.Add(host);
                }
                layer.Order = order;
                layer.Host.Width = width;
                layer.Host.Height = height;
                layer.Host.Visibility = Visibility.Collapsed;
                // Both surfaces stay alive while their channel is cued, so switching back to a
                // master that was just playing shows its running picture immediately.
                Panel.SetZIndex(layer.Host, index + Math.Clamp(order, 0, 99) * 2);
                RenderOptions.SetBitmapScalingMode(layer.Host, BitmapScalingMode.HighQuality);
                layer.Surface.SetElement(item);
            }

            if (targetTag.Length == 0)
            {
                _masterShownTag = "";
                DisposeInactiveMasterLayers(activeTags, "");
                return;
            }
            if (!_masterLayers.TryGetValue(targetTag, out var target))
            {
                _masterShownTag = "";
                DisposeInactiveMasterLayers(activeTags, "");
                return;
            }

            // Hold the previously visible master picture over the cut until the new master surface
            // has a real frame. This is what removes the black flash when switching A to B. The
            // previous channel may already have order 0 (its cue stopped as B started), so keep it
            // by name until B paints its first frame instead of requiring it to be active.
            var coverTag = "";
            if (!string.Equals(_masterShownTag, targetTag, StringComparison.OrdinalIgnoreCase)
                && _masterShownTag.Length > 0
                && _masterLayers.TryGetValue(_masterShownTag, out var previous)
                && previous.Surface.HasPicture)
                coverTag = _masterShownTag;

            if (target.Surface.HasPicture)
            {
                // The incoming master already has pixels: show it and hide every other layer.
                foreach (var pair in _masterLayers)
                    pair.Value.Host.Visibility = string.Equals(pair.Key, targetTag, StringComparison.OrdinalIgnoreCase)
                        ? Visibility.Visible : Visibility.Collapsed;
                _masterShownTag = targetTag;
                coverTag = "";
            }
            else if (coverTag.Length > 0)
            {
                // Show the outgoing master only; the incoming surface stays collapsed until its
                // PictureChanged event reports real pixels, then this method runs again.
                foreach (var pair in _masterLayers)
                    pair.Value.Host.Visibility = string.Equals(pair.Key, coverTag, StringComparison.OrdinalIgnoreCase)
                        ? Visibility.Visible : Visibility.Collapsed;
            }
            else
            {
                // First cue with no previous picture: let the surface show as soon as it can. It
                // has a transparent host, so a delayed decoder shows the layout, not a black plate.
                foreach (var pair in _masterLayers)
                    pair.Value.Host.Visibility = string.Equals(pair.Key, targetTag, StringComparison.OrdinalIgnoreCase)
                        ? Visibility.Visible : Visibility.Collapsed;
                _masterShownTag = targetTag;
            }
            DisposeInactiveMasterLayers(activeTags, coverTag);
        }
        finally
        {
            _syncingMasterLayers = false;
        }
    }

    void RemoveAllMasterLayers()
    {
        foreach (var layer in _masterLayers.Values)
        {
            if (layer.PictureHandler is not null) layer.Surface.PictureChanged -= layer.PictureHandler;
            _masterHost.Children.Remove(layer.Host);
            layer.Surface.Dispose();
        }
        _masterLayers.Clear();
        _masterShownTag = "";
    }

    void DisposeInactiveMasterLayers(HashSet<string> activeTags, string keepCover)
    {
        foreach (var pair in _masterLayers.ToArray())
        {
            if (activeTags.Contains(pair.Key)
                || string.Equals(pair.Key, keepCover, StringComparison.OrdinalIgnoreCase)) continue;
            if (pair.Value.PictureHandler is not null) pair.Value.Surface.PictureChanged -= pair.Value.PictureHandler;
            _masterHost.Children.Remove(pair.Value.Host);
            pair.Value.Surface.Dispose();
            _masterLayers.Remove(pair.Key);
        }
    }

    /// <summary>Keeps the newer master channel above the older one when both are on air.</summary>
    void UpdateMasterOrder()
    {
        if (_disposed || _playback is null) return;
        // Adds a master layer when its channel is cued, removes it when the cue ends, and keeps
        // the newer channel above the older one. The on-air still follows the same change event.
        SyncMasterLayers(Layout, []);
        SyncOnAirImage(Layout);
    }

    /// <summary>Shows an on-air still as the whole picture above the layout, or hides the layer
    /// when the still leaves the air or another cue replaces it.</summary>
    void SyncOnAirImage(ScorebugLayout layout)
    {
        if (_disposed) return;
        _imageHost.Width = Math.Max(1, layout.Width);
        _imageHost.Height = Math.Max(1, layout.Height);
        var image = _playback?.OnAirImage;
        if (image is null || !System.IO.File.Exists(image.Path))
        {
            _imageHost.Visibility = Visibility.Collapsed;
            if (_onAirImagePath.Length > 0)
            {
                _onAirImage.Source = null;
                _onAirImagePath = "";
            }
            return;
        }
        if (!string.Equals(_onAirImagePath, image.Path, StringComparison.OrdinalIgnoreCase))
        {
            _onAirImagePath = image.Path;
            _onAirImage.Source = Paint.TryImage(image.Path);
        }
        _imageHost.Visibility = _onAirImage.Source is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// Shows or updates the T-bar mix overlay. The live layout stays underneath; the preview
    /// layout sits over it at the fader's progress, so halfway is a blend of both layouts. The
    /// mix belongs to one display only: a canvas for another display, or for another layout on
    /// the same display, never fades to it.
    /// </summary>
    void UpdateLiveMix()
    {
        if (_disposed) { RemoveLiveMixView(); return; }
        var mixId = SuppressLiveMix ? null : _catalog.LiveMixLayoutId;
        var progress = mixId is null ? 0 : Math.Clamp(_catalog.LiveMixProgress, 0, 1);
        ScorebugLayout? mixLayout = null;
        if (!string.IsNullOrWhiteSpace(mixId) && progress > 0)
        {
            mixLayout = _catalog.FindLayout(mixId);
            if (mixLayout is not null)
            {
                var targetDisplay = _catalog.FindDisplayOfLayout(mixLayout.Id);
                if (targetDisplay is null || string.IsNullOrWhiteSpace(_displayId)
                    || !string.Equals(_displayId, targetDisplay.Id, StringComparison.OrdinalIgnoreCase))
                {
                    mixLayout = null;
                }
                else
                {
                    // Only the canvas drawing this display's live layout is blended; the preview
                    // canvas already draws the incoming layout and any third layout stays as is.
                    var liveId = targetDisplay.Layouts.ElementAtOrDefault(
                        Math.Clamp(targetDisplay.PublishedIndex, 0, Math.Max(0, targetDisplay.Layouts.Count - 1)))?.Id;
                    var drawnId = Layout.Id;
                    // A composite audience layout joins its published layer ids with '+'; it is
                    // still the live picture when one of those ids is the current live layout.
                    var drawingLive = string.Equals(drawnId, liveId, StringComparison.OrdinalIgnoreCase)
                        || (!string.IsNullOrWhiteSpace(liveId) && drawnId.Split('+').Any(part =>
                            string.Equals(part.Trim(), liveId, StringComparison.OrdinalIgnoreCase)));
                    if (string.IsNullOrWhiteSpace(liveId)
                        || !drawingLive
                        || string.Equals(mixLayout.Id, drawnId, StringComparison.OrdinalIgnoreCase))
                        mixLayout = null;
                }
            }
        }
        if (mixLayout is null) { RemoveLiveMixView(); return; }
        if (_mixView is null || !string.Equals(_mixLayoutId, mixLayout.Id, StringComparison.OrdinalIgnoreCase))
        {
            RemoveLiveMixView();
            var mixedId = mixLayout.Id;
            _mixLayoutId = mixedId;
            var view = new ScorebugCanvasView(_catalog, _engine, stateProvider: _stateProvider, playback: _playback,
                muteVideo: _muteVideo, publishedLayout: false,
                layoutProvider: () => _catalog.FindLayout(mixedId) ?? mixLayout,
                onAirVideo: _onAirVideo, displayId: _displayId, automation: _automation,
                layoutChain: LayoutChainFor(Layout), liveValues: _liveValues, fillBox: _fillBox,
                timelineProvider: _timelineProvider, transparentBackdrop: _transparentBackdrop)
            {
                SuppressLiveMix = true,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                IsHitTestVisible = false,
                Opacity = progress
            };
            _mixView = view;
            Children.Add(view);
        }
        _mixView!.Opacity = progress;
    }

    void RemoveLiveMixView()
    {
        if (_mixView is null) return;
        var view = _mixView;
        _mixView = null;
        _mixLayoutId = "";
        Children.Remove(view);
        view.Dispose();
    }

    public void Rebuild()
    {
        if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(Rebuild);return;}
        if(_disposed)return;
        UpdateLiveMix();
        // A new game or a rebuilt layout starts from the current score, never by replaying the
        // celebration that happened before it.
        ClearScoreAnimation();
        if (SuppressTransitions)
        {
            // A hand-over or a preloaded transition left over from the old game must not survive
            // the load and start playing over the newly opened show.
            FinishSwap();
            ReleasePreparedTransition();
        }
        _lastScoreSequence=_stateProvider().LastScoreSequence;
        // A different layout on the same feed is a hand-over: keep what is currently on screen as a
        // still, so the new layout can be revealed through it rather than snapping into place. Any
        // other rebuild (an edit, a palette change) must never trigger the animation.
        var incoming = Layout;
        // The look as it stood before this rebuild. A hand-over needs the outgoing artwork, not only
        // the outgoing id: taking a state moves the same layout object in place. Keeping the old
        // signature for every feed is what lets Move items and the smart hand-over diff a take; it
        // used to be overwritten before the swap compared it, so nothing ever looked changed.
        var previousSignature = _drawnSignature;
        var signature = JsonSerializer.Serialize(incoming);
        // Staging another layout or opening the studio raises catalog.Changed even when the artwork
        // this view draws has not moved. The audience views compare what they would draw and skip
        // the rebuild, so a preview-only change never replays an entrance animation on air.
        if (_displayId is not null && _drawnLayout is not null
            && string.Equals(previousSignature, signature, StringComparison.Ordinal))
            return;
        _drawnSignature = signature;
        var sameLayout = string.Equals(_drawnLayoutId, incoming.Id, StringComparison.OrdinalIgnoreCase);
        var serialChanged = _drawnSerial != incoming.PublishSerial;
        var swapping = !SuppressTransitions
            && _drawnLayoutId is not null
            && (!sameLayout || (serialChanged && incoming.PublishedMotion is not null));
        var outgoing = swapping ? CaptureCanvas() : null;
        // The layout the still was taken from, so a per-piece exit can be cropped out of it. A take
        // that keeps the layout edits the object this feed is already drawing, so the look as it
        // stood is rebuilt from the signature saved on the last draw.
        var outgoingLayout = swapping
            ? sameLayout ? SnapshotLayout(previousSignature) ?? _drawnLayout : _drawnLayout
            : null;
        // This take's own hand-over; null lets the layout's design decide, as every other take does.
        var handover = serialChanged ? incoming.PublishedMotion : null;
        var previousVideos=new Dictionary<string,VideoSurface>(_videoSurfaces);
        var previousHtml=new Dictionary<string,HtmlSurface>(_htmlSurfaces);
        var previousVisuals=new Dictionary<string,(FrameworkElement Host, FrameworkElement Content)>(_visuals);
        foreach(var (id,_) in _pendingText) CancelPending(id);
        _videoSurfaces.Clear();_htmlSurfaces.Clear();_visuals.Clear();_animations.Clear();_backgrounds.Clear();_transparentStates.Clear();_borders.Clear();_shownText.Clear();
        // The rebuilt hosts are new objects; let the logic pass apply its rules to them fresh
        // instead of believing the previous hosts already did.
        _logicRule.Clear();_logicShakeOriginal.Clear();
        SyncWallClockRate();
        var layout = incoming;
        // A layout that prints a decimal column needs the engine to wake the show ten times a
        // second; a show without one keeps the cheaper whole-second notifications.
        if (layout.Elements.Any(element => element.ClockDecimals > 0)) _engine.ClockDecimalsInUse = true;
        ClearValuePieces();
        _stage.Width=layout.Width;_stage.Height=layout.Height;
        _backdrop.Width=layout.Width;_backdrop.Height=layout.Height;
        _masterHost.Width=layout.Width;_masterHost.Height=layout.Height;
        _imageHost.Width=layout.Width;_imageHost.Height=layout.Height;
        _canvas.Width=layout.Width;_canvas.Height=layout.Height;
        // The artwork backdrop belongs to the layout, so a green-screen design and the studio agree.
        // It is a separate layer under the master host; the artwork canvas itself is transparent.
        _backdrop.Background=_transparentBackdrop?Brushes.Transparent:ScorebugRender.ParseBrush(layout.Background);
        _canvas.Background=Brushes.Transparent;
        var live=new List<UIElement>();
        var zIndex=0;
        foreach(var item in layout.Elements)
        {
            // A layout with full-frame MASTER A/B on already draws those channels on the master
            // layer behind the artwork. Its own video boxes tagged MASTER A/B would be a second
            // live surface showing the same cue, so two switch animations would cut into each
            // other. Leave them out while full-frame is on; turning it off brings the boxes back.
            if(layout.MasterFullFrame&&item.Kind==ScorebugElementKind.Video&&MediaLibrary.IsMasterTag(item.MediaTag))continue;
            // The preview and the audience screen stay empty when nothing is cued; the studio is
            // the only place the tag placeholder is drawn.
            // A video box that still exists keeps its live surface. Rebuilding it stopped the
            // decoder and re-opened the file, which is why editing the studio restarted playback.
            FrameworkElement content;
            if(previousVideos.TryGetValue(item.Id,out var surface)){surface.SetElement(item);content=surface;}
            else if(previousHtml.TryGetValue(item.Id,out var page)){page.Update(item);content=page;}
            else content=ScorebugRender.CreateContent(item,_stateProvider,_playback,_muteVideo,showVideoPlaceholder:false,onAirVideo:_onAirVideo,catalog:_catalog,engine:_engine,displayId:_displayId,layoutChain:LayoutChainFor(layout));
            if(content is VideoSurface video) _videoSurfaces[item.Id]=video;
            // An HTML element keeps its browser and its last frame across a rebuild, so editing the
            // graphic never blanks or restarts it.
            if(content is HtmlSurface htmlPage) _htmlSurfaces[item.Id]=htmlPage;
            // The printed value fades on its own; text sets this on itself, other artwork follows here.
            if(content is not ScorebugTextBlock) content.Opacity=Math.Clamp(item.TextOpacity,0,1);
            // The host border is reused as well. Moving a MediaElement to a new parent takes it out
            // of the visual tree, which stops the decoder and restarts the picture from frame one:
            // that is what made a video jump back to the start on every studio edit.
            var reused=previousVisuals.TryGetValue(item.Id,out var prior)&&ReferenceEquals(prior.Content,content);
            // A text item is allowed to leave its box while Jump Flip lifts it; clipping the host
            // cut the top of the glyphs off against the artwork background. Video and plate artwork
            // still clip so they cannot bleed over neighbouring elements.
            var clipContent=content is not ScorebugTextBlock;
            var host=reused?(Border)prior.Host:new Border{ClipToBounds=clipContent,Child=content};
            host.ClipToBounds=clipContent;
            if(!reused)host.Background=ScorebugRender.HostBackground(item,_stateProvider());
            host.Width=item.Width;host.Height=item.Height;host.Opacity=item.Opacity;
            host.Visibility=item.Visible?Visibility.Visible:Visibility.Collapsed;
            // Text rotates its own glyphs; a border or plate is not turned with it.
            MotionPlayback.SetDesignRotation(host,item.Kind==ScorebugElementKind.Text?0:item.Rotation);
            Canvas.SetLeft(host,item.X);Canvas.SetTop(host,item.Y);Panel.SetZIndex(host,zIndex++);
            _visuals[item.Id]=(host,content);
            // A rebuilt view starts from what it draws right now, so a delay never blanks the graphic.
            if(content is ScorebugTextBlock shown)
            {
                _shownText[item.Id]=shown.Text;
                shown.StateProvider=_stateProvider;
                var elementId=item.Id;
                shown.ValueMotionPlayed=(clip,before,after)=>PlayValuePieces(elementId,clip,before,after);
            }
            if(!_canvas.Children.Contains(host))_canvas.Children.Add(host);
            live.Add(host);
            ApplyAnimation(item,host);
            ApplyLayerEffect(item,host);
        }
        SyncMasterLayers(layout, live);
        SyncOnAirImage(layout);
        ApplyTimelineToVisuals();
        if (layout.Elements.Any(item => item.HasTimeline) && !_timelineSuppressed)
        {
            if (!_timelineClock.IsEnabled) _timelineClock.Start();
        }
        else _timelineClock.Stop();
        foreach(var child in _canvas.Children.OfType<UIElement>().ToList())
            if(!live.Contains(child))_canvas.Children.Remove(child);
        foreach(var (id,orphan) in previousVideos)
            if(!_videoSurfaces.ContainsKey(id))orphan.Dispose();
        foreach(var (id,orphan) in previousHtml)
            if(!_htmlSurfaces.ContainsKey(id))orphan.Dispose();
        foreach(var (id,prior) in previousVisuals)
            if((!_visuals.TryGetValue(id,out var current)||!ReferenceEquals(current.Content,prior.Content))
                &&prior.Content is ScorebugLayoutFeed oldFeed)
                oldFeed.Dispose();
        UpdateValues();
        _drawnLayoutId=layout.Id;
        _drawnLayout=layout;
        _drawnSerial=layout.PublishSerial;
        ApplyTimelineToVisuals();
        if(outgoing is not null) PlaySwap(outgoing,outgoingLayout,handover is null?incoming:WithHandover(incoming,handover));
    }

    /// <summary>The look as it stood when the signature was captured, or null when it cannot be read.</summary>
    static ScorebugLayout? SnapshotLayout(string? json)
    {
        if(string.IsNullOrWhiteSpace(json))return null;
        try{return JsonSerializer.Deserialize<ScorebugLayout>(json);}catch{return null;}
    }

    /// <summary>
    /// A copy of the incoming layout carrying this take's hand-over, so a saved state or a part
    /// taken off plays its own motion while the design keeps its transition for the next full take.
    /// </summary>
    static ScorebugLayout WithHandover(ScorebugLayout layout,LayoutMotion motion)
    {
        try
        {
            var copy=JsonSerializer.Deserialize<ScorebugLayout>(JsonSerializer.Serialize(layout));
            if(copy is null)return layout;
            copy.StateTake=motion.StateChange;
            copy.Transition=motion.Clip is not null?LayoutTransition.Fade:motion.Transition;
            copy.TransitionSeconds=motion.Clip is { } clip?clip.TotalSeconds:Math.Clamp(motion.Seconds,0,5);
            copy.TransitionClip=motion.Clip?.Snapshot();
            // A pair or storyboard video is a take property. Apply it to this copy only, so the
            // layout's own video stays available for the next take.
            copy.TransitionVideoPath=motion.VideoPath;
            copy.TransitionVideoStartSeconds=motion.VideoStartSeconds;
            copy.TransitionVideoCutSeconds=motion.VideoCutSeconds;
            copy.TransitionVideoChromaKeys=motion.VideoChromaKeys.Select(key=>key.Copy()).ToList();
            copy.TransitionVideoChromaKeyColor=motion.VideoChromaKeyColor;
            copy.TransitionVideoChromaKeyTolerance=motion.VideoChromaKeyTolerance;
            copy.TransitionVideoAttachment=motion.VideoAttachment;
            copy.TransitionVideoTargetLayoutId=motion.VideoTargetLayoutId;
            copy.TransitionVideoTargetElementId=motion.VideoTargetElementId;
            copy.TransitionVideoTargetTag=motion.VideoTargetTag;
            return copy;
        }
        catch{return layout;}
    }

    /// <summary>A still of the layout artwork only, used as the outgoing frame. The backdrop and the
    /// MASTER A/B layers are deliberately left out so a layout hand-over never moves the master
    /// video and never paints an opaque layout over it.</summary>
    RenderTargetBitmap? CaptureCanvas()
    {
        try
        {
            var width=Math.Max(1,(int)Math.Round(_canvas.Width));
            var height=Math.Max(1,(int)Math.Round(_canvas.Height));
            // Already laid out inside its Viewbox; rendering the tree as it stands avoids kicking
            // layout in the middle of a live feed.
            var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            bitmap.Render(_canvas);
            bitmap.Freeze();
            return bitmap;
        }
        catch { return null; }
    }

    /// <summary>
    /// Runs the incoming layout's own hand-over: the outgoing still dissolves, slides or swings away
    /// while the new artwork comes in from the other side. Duration 0 or Cut lands instantly.
    /// </summary>
    void PlaySwap(RenderTargetBitmap outgoing,ScorebugLayout? outgoingLayout,ScorebugLayout incoming)
    {
        // A state change switches the look of the same layout. Only the items whose look differs
        // animate; a backdrop plate or another text box that is identical in both states stays
        // still instead of moving or fading with the text that changed.
        var stateChange = incoming.StateTake
            || (outgoingLayout is not null
                && string.Equals(outgoingLayout.Id, incoming.Id, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(string.IsNullOrWhiteSpace(outgoingLayout.ActiveStateId) ? ScorebugLayout.MainStateId : outgoingLayout.ActiveStateId,
                    string.IsNullOrWhiteSpace(incoming.ActiveStateId) ? ScorebugLayout.MainStateId : incoming.ActiveStateId,
                    StringComparison.OrdinalIgnoreCase));
        // A video file chosen for this layout is the hand-over: it plays full-frame over the
        // outgoing still and ends with the new layout showing underneath.
        if(TryPlayVideoSwap(outgoing,incoming))return;
        // A hand-over built in the transition maker replaces the seven presets for this layout:
        // its exit keys run on the outgoing still and its enter keys (and color keys) on the new one.
        // A saved animation named by a state pair is also a hand-over; it has no exit leg, so its
        // phase plays as the arrival instead of the layout falling back to its default transition.
        if(incoming.TransitionClip is { IsEmpty: false } clip)
        {
            PlayClipSwap(outgoing,outgoingLayout,incoming,clip,stateChange);
            return;
        }
        if(stateChange&&outgoingLayout is not null)
        {
            if(!HasChangedElements(outgoingLayout,incoming)){FinishSwap();return;}
            PlaySmartSwap(outgoing,outgoingLayout,incoming);
            return;
        }
        // Position-morph: an item that exists on both layouts (a duplicate keeps its element names)
        // travels from its old spot to its new spot instead of every changed piece entering from
        // the edge. This is the hand-over for moving artwork between two similar layouts.
        if(incoming.Transition==LayoutTransition.Move&&outgoingLayout is not null
            &&PlayMoveSwap(outgoingLayout,incoming))
            return;
        // The smart mode keeps every unchanged item exactly where it is and animates only the
        // items that were added, removed or edited between the two layouts. When nothing changed
        // (the same take pressed again, or a state that only altered a color) it must fall
        // through to the full hand-over instead of returning early and appearing to do nothing.
        if(incoming.OnlyAnimateChanges&&outgoingLayout is not null
            &&HasChangedElements(outgoingLayout,incoming))
        {
            PlaySmartSwap(outgoing,outgoingLayout,incoming);
            return;
        }
        var transition=incoming.Transition;
        var seconds=Math.Clamp(incoming.TransitionSeconds,0,5);
        FinishSwap();
        if(transition==LayoutTransition.Cut||seconds<=0)return;
        var width=Math.Max(1,_canvas.Width);
        var height=Math.Max(1,_canvas.Height);
        var duration=TimeSpan.FromSeconds(seconds);
        var easing=new CubicEase{EasingMode=EasingMode.EaseInOut};
        // Door opening and door closing both split the outgoing artwork down the middle and move
        // the two leaves like doors. The master video host is outside the artwork canvas, so the
        // doors only ever cover or reveal layout artwork.
        if(transition is LayoutTransition.DoorOpen or LayoutTransition.DoorClose)
        {
            var pixelWidth=Math.Max(1,(int)Math.Round(width));
            var pixelHeight=Math.Max(1,(int)Math.Round(height));
            var half=Math.Max(1,pixelWidth/2);
            var right=Math.Max(1,pixelWidth-half);
            var leftHalf=new CroppedBitmap(outgoing,new Int32Rect(0,0,half,Math.Min(pixelHeight,outgoing.PixelHeight)));
            var rightHalf=new CroppedBitmap(outgoing,new Int32Rect(half,0,Math.Max(1,Math.Min(right,outgoing.PixelWidth-half)),Math.Min(pixelHeight,outgoing.PixelHeight)));
            leftHalf.Freeze();rightHalf.Freeze();
            var doors=new Canvas{Width=width,Height=height,IsHitTestVisible=false};
            var left=new Image{Source=leftHalf,Width=half,Height=height,Stretch=Stretch.Fill};
            var rightImage=new Image{Source=rightHalf,Width=right,Height=height,Stretch=Stretch.Fill};
            RenderOptions.SetBitmapScalingMode(left,BitmapScalingMode.HighQuality);
            RenderOptions.SetBitmapScalingMode(rightImage,BitmapScalingMode.HighQuality);
            Canvas.SetLeft(left,0);Canvas.SetLeft(rightImage,half);
            doors.Children.Add(left);doors.Children.Add(rightImage);
            var leftMove=new TranslateTransform();var rightMove=new TranslateTransform();
            left.RenderTransform=leftMove;rightImage.RenderTransform=rightMove;
            var leftFrom=transition==LayoutTransition.DoorOpen?0:(double)-half;
            var leftTo=transition==LayoutTransition.DoorOpen?(double)-half:0;
            var rightFrom=transition==LayoutTransition.DoorOpen?0:(double)half;
            var rightTo=transition==LayoutTransition.DoorOpen?(double)half:0;
            leftMove.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(leftFrom,leftTo,duration){EasingFunction=easing});
            rightMove.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(rightFrom,rightTo,duration){EasingFunction=easing});
            if(transition==LayoutTransition.DoorClose)
                doors.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(1,0,duration){EasingFunction=easing});
            _stage.Children.Add(doors);
            _swapOverlay=doors;
            StartSwapTimer(seconds,() => { if(ReferenceEquals(_swapOverlay,doors)) FinishSwap(); });
            return;
        }
        var overlay=new Image{Source=outgoing,Width=width,Height=height,Stretch=Stretch.Fill,IsHitTestVisible=false};
        RenderOptions.SetBitmapScalingMode(overlay,BitmapScalingMode.HighQuality);
        _stage.Children.Add(overlay);
        _swapOverlay=overlay;
        // A newer hand-over removes this overlay and starts its own; this callback must not then
        // tear that newer one down when its animation finishes in the background.
        void Finish(){ if(ReferenceEquals(_swapOverlay,overlay)) FinishSwap(); }
        if(transition==LayoutTransition.CrossFade)
        {
            // Both layouts fade at once instead of only the outgoing one dissolving away. The
            // backdrop fades with the artwork; the master host is not touched, so MASTER A/B keeps
            // playing without moving or fading.
            _backdrop.Opacity=0;
            _backdrop.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(0,1,duration){EasingFunction=easing});
            _canvas.Opacity=0;
            _canvas.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(0,1,duration){EasingFunction=easing});
            var crossFade=new DoubleAnimation(1,0,duration){EasingFunction=easing};
            crossFade.Completed+=(_,_)=>Finish();
            overlay.BeginAnimation(UIElement.OpacityProperty,crossFade);
            return;
        }
        if(transition==LayoutTransition.Flip)
        {
            overlay.RenderTransformOrigin=new Point(0.5,0.5);
            var flipOut=new ScaleTransform(1,1);
            overlay.RenderTransform=flipOut;
            var half=TimeSpan.FromSeconds(seconds/2);
            var turnOut=new DoubleAnimation(1,0,half){EasingFunction=easing};
            turnOut.Completed+=(_,_) =>
            {
                if(!ReferenceEquals(_swapOverlay,overlay))return;
                overlay.Opacity=0;
                _canvas.RenderTransformOrigin=new Point(0.5,0.5);
                var flipIn=new ScaleTransform(0,1);
                _canvas.RenderTransform=flipIn;
                flipIn.BeginAnimation(ScaleTransform.ScaleXProperty,new DoubleAnimation(0,1,half){EasingFunction=easing});
            };
            flipOut.BeginAnimation(ScaleTransform.ScaleXProperty,turnOut);
            StartSwapTimer(seconds,Finish);
            return;
        }
        if(transition==LayoutTransition.Wipe)
        {
            var wipeClip=new RectangleGeometry(new Rect(0,0,width,height));
            overlay.Clip=wipeClip;
            var reveal=new RectAnimation{From=new Rect(0,0,width,height),To=new Rect(width,0,0,height),Duration=duration,EasingFunction=easing};
            reveal.Completed+=(_,_)=>Finish();
            wipeClip.BeginAnimation(RectangleGeometry.RectProperty,reveal);
            return;
        }
        var leaving=new TranslateTransform();
        var arriving=new TranslateTransform();
        overlay.RenderTransform=leaving;
        _canvas.RenderTransform=arriving;
        // The new artwork moves in from the side the old one moves towards, so the two never overlap
        // in the same place for longer than a frame.
        var arrive=new DoubleAnimation(0,0,duration){EasingFunction=easing};
        switch(transition)
        {
            case LayoutTransition.SlideLeft:
                arrive=new DoubleAnimation(width,0,duration){EasingFunction=easing};
                leaving.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(0,-width,duration){EasingFunction=easing});
                break;
            case LayoutTransition.SlideRight:
                arrive=new DoubleAnimation(-width,0,duration){EasingFunction=easing};
                leaving.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(0,width,duration){EasingFunction=easing});
                break;
            case LayoutTransition.SlideUp:
                arrive=new DoubleAnimation(height,0,duration){EasingFunction=easing};
                leaving.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(0,-height,duration){EasingFunction=easing});
                break;
            case LayoutTransition.SlideDown:
                arrive=new DoubleAnimation(-height,0,duration){EasingFunction=easing};
                leaving.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(0,height,duration){EasingFunction=easing});
                break;
            case LayoutTransition.Zoom:
            {
                overlay.RenderTransformOrigin=new Point(0.5,0.5);
                _canvas.RenderTransformOrigin=new Point(0.5,0.5);
                var scaleOut=new ScaleTransform(1,1);
                var scaleIn=new ScaleTransform(0.92,0.92);
                overlay.RenderTransform=scaleOut;
                _canvas.RenderTransform=scaleIn;
                scaleOut.BeginAnimation(ScaleTransform.ScaleXProperty,new DoubleAnimation(1,1.14,duration){EasingFunction=easing});
                scaleOut.BeginAnimation(ScaleTransform.ScaleYProperty,new DoubleAnimation(1,1.14,duration){EasingFunction=easing});
                scaleIn.BeginAnimation(ScaleTransform.ScaleXProperty,new DoubleAnimation(0.92,1,duration){EasingFunction=easing});
                scaleIn.BeginAnimation(ScaleTransform.ScaleYProperty,new DoubleAnimation(0.92,1,duration){EasingFunction=easing});
                break;
            }
        }
        arriving.BeginAnimation(TranslateTransform.XProperty,arrive);
        var fade=new DoubleAnimation(1,0,duration){EasingFunction=easing};
        fade.Completed+=(_,_)=>Finish();
        overlay.BeginAnimation(UIElement.OpacityProperty,fade);
    }

    /// <summary>
    /// Animates a preset transition item by item. Unchanged artwork is left alone: adding a stat
    /// window therefore brings in only that window, while removing one lets only the removed
    /// artwork leave. The outgoing still is cropped to the changed items so unchanged pieces are
    /// never painted twice or covered by a moving background.
    /// </summary>
    void PlaySmartSwap(RenderTargetBitmap outgoing,ScorebugLayout outgoingLayout,ScorebugLayout incoming)
    {
        var changes=ChangedElements(outgoingLayout,incoming);
        var transition=incoming.Transition;
        var seconds=Math.Clamp(incoming.TransitionSeconds,0,5);
        FinishSwap();
        if(transition==LayoutTransition.Cut||seconds<=0)return;
        if(changes.Incoming.Count==0&&changes.Outgoing.Count==0)return;
        var width=Math.Max(1,_canvas.Width);
        var height=Math.Max(1,_canvas.Height);
        var duration=TimeSpan.FromSeconds(seconds);
        var easing=new CubicEase{EasingMode=EasingMode.EaseInOut};

        // The changed parts of the outgoing picture, with each crop at its old position.
        var overlay=new Canvas{Width=width,Height=height,IsHitTestVisible=false};
        var pixelWidth=Math.Max(1,outgoing.PixelWidth);
        var pixelHeight=Math.Max(1,outgoing.PixelHeight);
        foreach(var item in outgoingLayout.Elements.Where(element=>element.Visible&&changes.Outgoing.Contains(element.Id)))
        {
            var x=(int)Math.Clamp(item.X,0,Math.Max(0,pixelWidth-1));
            var y=(int)Math.Clamp(item.Y,0,Math.Max(0,pixelHeight-1));
            var w=(int)Math.Clamp(item.Width,1,pixelWidth-x);
            var h=(int)Math.Clamp(item.Height,1,pixelHeight-y);
            if(w<1||h<1)continue;
            var crop=new CroppedBitmap(outgoing,new Int32Rect(x,y,w,h));
            crop.Freeze();
            var image=new Image{Source=crop,Width=w,Height=h,Stretch=Stretch.Fill,IsHitTestVisible=false,Opacity=Math.Clamp(item.Opacity,0,1)};
            RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
            Canvas.SetLeft(image,item.X);Canvas.SetTop(image,item.Y);
            overlay.Children.Add(image);
        }
        var hasOutgoing=overlay.Children.Count>0;
        if(hasOutgoing){_stage.Children.Add(overlay);_swapOverlay=overlay;}

        var moving=new List<(ScorebugElement Item,FrameworkElement Host,Transform Original,double OriginalOpacity)>();
        foreach(var item in incoming.Elements.Where(element=>changes.Incoming.Contains(element.Id)))
        {
            if(!_visuals.TryGetValue(item.Id,out var visual))continue;
            var host=visual.Host;
            var original=host.RenderTransform??Transform.Identity;
            var originalOpacity=host.Opacity;
            _swapAnimatedIds.Add(item.Id);
            moving.Add((item,host,original,originalOpacity));
            if(transition is LayoutTransition.Fade or LayoutTransition.CrossFade)
            {
                // A fade keeps the incoming change invisible until its turn, then brings it up with
                // the same clock and easing as the outgoing crop, rather than popping in at the end.
                host.Opacity=0;
                host.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(0,originalOpacity,duration){EasingFunction=easing});
            }
            else if(transition is LayoutTransition.SlideLeft or LayoutTransition.SlideRight or LayoutTransition.SlideUp or LayoutTransition.SlideDown)
            {
                var fromX=transition==LayoutTransition.SlideLeft?width:transition==LayoutTransition.SlideRight?-width:0;
                var fromY=transition==LayoutTransition.SlideUp?height:transition==LayoutTransition.SlideDown?-height:0;
                AttachTranslate(host,original,fromX,fromY,0,0,duration,easing);
            }
            else if(transition==LayoutTransition.Zoom)
            {
                AttachScale(host,original,0.92,1,duration,easing);
            }
            else if(transition is LayoutTransition.DoorOpen or LayoutTransition.DoorClose)
            {
                AttachScale(host,original,transition==LayoutTransition.DoorOpen?0.86:1.1,1,duration,easing);
            }
            else if(transition==LayoutTransition.Flip)
            {
                AttachFlipX(host,original,0,1,duration,easing);
            }
            else if(transition==LayoutTransition.Wipe)
            {
                AttachTranslate(host,original,-width*0.15,0,0,0,duration,easing);
            }
        }

        if(hasOutgoing)
        {
            if(transition is LayoutTransition.SlideLeft or LayoutTransition.SlideRight or LayoutTransition.SlideUp or LayoutTransition.SlideDown)
            {
                var leaving=new TranslateTransform();
                overlay.RenderTransform=leaving;
                var toX=transition==LayoutTransition.SlideLeft?-width:transition==LayoutTransition.SlideRight?width:0;
                var toY=transition==LayoutTransition.SlideUp?-height:transition==LayoutTransition.SlideDown?height:0;
                leaving.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(0,toX,duration){EasingFunction=easing});
                leaving.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(0,toY,duration){EasingFunction=easing});
            }
            else if(transition==LayoutTransition.Zoom)
            {
                overlay.RenderTransformOrigin=new Point(0.5,0.5);
                var scale=new ScaleTransform(1,1);
                overlay.RenderTransform=scale;
                scale.BeginAnimation(ScaleTransform.ScaleXProperty,new DoubleAnimation(1,1.14,duration){EasingFunction=easing});
                scale.BeginAnimation(ScaleTransform.ScaleYProperty,new DoubleAnimation(1,1.14,duration){EasingFunction=easing});
            }
            else if(transition==LayoutTransition.Flip)
            {
                overlay.RenderTransformOrigin=new Point(0.5,0.5);
                var flip=new ScaleTransform(1,1);
                overlay.RenderTransform=flip;
                flip.BeginAnimation(ScaleTransform.ScaleXProperty,new DoubleAnimation(1,0,duration){EasingFunction=easing});
            }
            else if(transition is LayoutTransition.DoorOpen or LayoutTransition.DoorClose)
            {
                overlay.RenderTransformOrigin=new Point(0.5,0.5);
                var door=new ScaleTransform(1,1);
                overlay.RenderTransform=door;
                var from=transition==LayoutTransition.DoorOpen?1:1.08;
                var to=transition==LayoutTransition.DoorOpen?1.08:1;
                door.BeginAnimation(ScaleTransform.ScaleXProperty,new DoubleAnimation(from,to,duration){EasingFunction=easing});
                door.BeginAnimation(ScaleTransform.ScaleYProperty,new DoubleAnimation(from,to,duration){EasingFunction=easing});
            }
            else if(transition==LayoutTransition.Wipe)
            {
                var wipe=new TranslateTransform();
                overlay.RenderTransform=wipe;
                wipe.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(0,width*0.15,duration){EasingFunction=easing});
            }
            overlay.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(1,0,duration){EasingFunction=easing});
        }

        if(moving.Count==0&&!hasOutgoing)return;
        StartSwapTimer(seconds,() =>
        {
            if(!ReferenceEquals(_swapOverlay,overlay)&&hasOutgoing)return;
            if(hasOutgoing)
            {
                _stage.Children.Remove(overlay);
                _swapOverlay=null;
            }
            foreach(var (item,host,original,originalOpacity) in moving)
            {
                host.BeginAnimation(UIElement.OpacityProperty,null);
                host.Opacity=originalOpacity;
                host.RenderTransform=original;
                _swapAnimatedIds.Remove(item.Id);
                // The fade replaced any ambient pulse; let the normal painter put it back.
                _animations.Remove(item.Id);
                ApplyAnimation(item,host);
            }
        });
    }

    /// <summary>
    /// Slides every item that exists on both layouts from its old position to its new one. Items
    /// are paired by id, then by link, then by name: a duplicated layout gets fresh element ids but
    /// keeps the names, so moving a plate on the copy reads as that plate travelling.
    /// </summary>
    bool PlayMoveSwap(ScorebugLayout outgoingLayout,ScorebugLayout incoming)
    {
        FinishSwap();
        var seconds=Math.Clamp(incoming.TransitionSeconds,0,5);
        if(seconds<=0)return false;
        var matches=MatchElements(outgoingLayout,incoming);
        if(matches.Count==0)return false;
        var duration=TimeSpan.FromSeconds(seconds);
        var easing=new CubicEase{EasingMode=EasingMode.EaseInOut};
        foreach(var item in incoming.Elements)
        {
            if(!item.Visible||!_visuals.TryGetValue(item.Id,out var visual))continue;
            if(!matches.TryGetValue(item.Id,out var previous)||!previous.Visible)continue;
            var dx=previous.X-item.X; var dy=previous.Y-item.Y;
            if(Math.Abs(dx)<0.5&&Math.Abs(dy)<0.5)continue;
            var original=visual.Host.RenderTransform??Transform.Identity;
            AttachTranslate(visual.Host,original,dx,dy,0,0,duration,easing);
            _swapMoves.Add((item,visual.Host,original));
        }
        if(_swapMoves.Count==0)return false;
        StartSwapTimer(seconds,RestoreMovePieces);
        return true;
    }

    /// <summary>True when two looks differ in anything a hand-over can animate.</summary>
    bool HasChangedElements(ScorebugLayout outgoing,ScorebugLayout incoming)
    {
        var changes=ChangedElements(outgoing,incoming);
        return changes.Incoming.Count>0||changes.Outgoing.Count>0;
    }

    /// <summary>
    /// Pairs the items of two layouts one-for-one. Id is the direct match; LinkId survives copies
    /// that keep a linked part; the element name is what a normal layout duplicate retains.
    /// </summary>
    static Dictionary<string,ScorebugElement> MatchElements(ScorebugLayout outgoing,ScorebugLayout incoming)
    {
        var used=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var matches=new Dictionary<string,ScorebugElement>(StringComparer.OrdinalIgnoreCase);
        void Pair(ScorebugElement item,Func<ScorebugElement,bool> match)
        {
            if(matches.ContainsKey(item.Id))return;
            var previous=outgoing.Elements.FirstOrDefault(candidate=>!used.Contains(candidate.Id)&&match(candidate));
            if(previous is null)return;
            used.Add(previous.Id);
            matches[item.Id]=previous;
        }
        foreach(var item in incoming.Elements)
            Pair(item,candidate=>string.Equals(candidate.Id,item.Id,StringComparison.OrdinalIgnoreCase));
        foreach(var item in incoming.Elements.Where(item=>!string.IsNullOrWhiteSpace(item.LinkId)))
            Pair(item,candidate=>!string.IsNullOrWhiteSpace(candidate.LinkId)
                &&string.Equals(candidate.LinkId,item.LinkId,StringComparison.OrdinalIgnoreCase));
        foreach(var item in incoming.Elements.Where(item=>!string.IsNullOrWhiteSpace(item.Name)))
            Pair(item,candidate=>!string.IsNullOrWhiteSpace(candidate.Name)
                &&string.Equals(candidate.Name,item.Name,StringComparison.OrdinalIgnoreCase));
        return matches;
    }

    void RestoreMovePieces()
    {
        foreach(var (_,host,original) in _swapMoves)host.RenderTransform=original;
        _swapMoves.Clear();
    }

    /// <summary>Wraps an element's own transform with a translation that settles at zero.</summary>
    static void AttachTranslate(FrameworkElement host,Transform original,double fromX,double fromY,double toX,double toY,TimeSpan duration,IEasingFunction easing)
    {
        var translate=new TranslateTransform(fromX,fromY);
        var group=new TransformGroup();
        if(original is not null&&original!=Transform.Identity)group.Children.Add(original);
        group.Children.Add(translate);
        host.RenderTransform=group;
        translate.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(fromX,toX,duration){EasingFunction=easing});
        translate.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(fromY,toY,duration){EasingFunction=easing});
    }

    /// <summary>Wraps an element's own transform with a scale that settles at one.</summary>
    static void AttachScale(FrameworkElement host,Transform original,double from,double to,TimeSpan duration,IEasingFunction easing)
    {
        host.RenderTransformOrigin=new Point(0.5,0.5);
        var scale=new ScaleTransform(from,from);
        var group=new TransformGroup();
        if(original is not null&&original!=Transform.Identity)group.Children.Add(original);
        group.Children.Add(scale);
        host.RenderTransform=group;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty,new DoubleAnimation(from,to,duration){EasingFunction=easing});
        scale.BeginAnimation(ScaleTransform.ScaleYProperty,new DoubleAnimation(from,to,duration){EasingFunction=easing});
    }

    /// <summary>Wraps an element's own transform with a horizontal card flip that settles at full width.</summary>
    static void AttachFlipX(FrameworkElement host,Transform original,double from,double to,TimeSpan duration,IEasingFunction easing)
    {
        host.RenderTransformOrigin=new Point(0.5,0.5);
        var flip=new ScaleTransform(from,1);
        var group=new TransformGroup();
        if(original is not null&&original!=Transform.Identity)group.Children.Add(original);
        group.Children.Add(flip);
        host.RenderTransform=group;
        flip.BeginAnimation(ScaleTransform.ScaleXProperty,new DoubleAnimation(from,to,duration){EasingFunction=easing});
    }

    /// <summary>
    /// Runs a keyframed hand-over: the outgoing frame follows the clip's exit leg and the incoming
    /// artwork follows its enter leg, with the clip's color keys repainting the new graphic as it
    /// arrives. The outgoing frame is a still, so only its movement and opacity are animated.
    /// </summary>
    /// <summary>
    /// Plays an Animation clip chosen as a state, layer or part hand-over. Unlike a transition it
    /// has no Exit leg, so its motion phase is the take: changed arriving elements play it, any
    /// element the clip scopes keys to plays it even when its look did not change, and a layer
    /// being taken off plays the same motion on its outgoing still before it leaves. When the
    /// incoming look is identical (a state switch used only to trigger an animation) every visible
    /// element takes the motion instead of the take being dropped as "nothing changed".
    /// </summary>
    void PlayAnimationSwap(RenderTargetBitmap outgoing, ScorebugLayout? outgoingLayout, ScorebugLayout incoming, MotionClip clip, MotionPhase? motion, double width, double height, bool stateTake = false)
    {
        FinishSwap();
        if (motion is null || !motion.Enabled || motion.IsEmpty) return;
        var stationary = incoming.Handover?.Where(entry => !entry.Arrives)
            .Select(entry => entry.ElementId).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        var changes = outgoingLayout is null ? null : ChangedElements(outgoingLayout, incoming);
        var scoped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var phase in clip.Phases.Where(phase => phase.Enabled))
        {
            foreach (var track in phase.Tracks)
                if (!string.IsNullOrWhiteSpace(track.PieceId) && track.PieceId != MotionClip.CanvasPieceId)
                    scoped.Add(track.PieceId.Trim());
            foreach (var track in phase.Colors)
                if (!string.IsNullOrWhiteSpace(track.PieceId) && track.PieceId != MotionClip.CanvasPieceId)
                    scoped.Add(track.PieceId.Trim());
        }
        var incomingVisible = incoming.Elements.Where(item => item.Visible).ToList();
        var outgoingVisible = outgoingLayout?.Elements.Where(item => item.Visible).ToList() ?? [];

        string PairedId(ScorebugElement leaving)
        {
            var match = incoming.Elements.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, leaving.Id, StringComparison.OrdinalIgnoreCase))
                ?? incoming.Elements.FirstOrDefault(candidate => !string.IsNullOrWhiteSpace(candidate.Name)
                    && string.Equals(candidate.Name, leaving.Name, StringComparison.OrdinalIgnoreCase));
            return match?.Id ?? leaving.Id;
        }
        bool StaysVisible(ScorebugElement leaving)
        {
            var match = incoming.Elements.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, leaving.Id, StringComparison.OrdinalIgnoreCase))
                ?? incoming.Elements.FirstOrDefault(candidate => !string.IsNullOrWhiteSpace(candidate.Name)
                    && string.Equals(candidate.Name, leaving.Name, StringComparison.OrdinalIgnoreCase));
            return match is { Visible: true };
        }

        // A layer taken off leaves an outgoing still to animate; a layer put on arrives in the new
        // layout. An element that is visible on both sides is animated once, on the arriving host.
        var leaving = outgoingVisible.Where(item => changes is not null
            && changes.Outgoing.Contains(item.Id) && !StaysVisible(item)).ToList();
        // A part motion (PartOff/PartOn clip) owns only the layers the part take changed; a state
        // pair or other saved animation plays across the whole arriving graphic (clip-scoped
        // tracks still land only on their own element because TracksFor filters by piece id).
        var partClip = string.Equals(incoming.PartOff?.Clip?.Id, clip.Id, StringComparison.OrdinalIgnoreCase)
            || string.Equals(incoming.PartOn?.Clip?.Id, clip.Id, StringComparison.OrdinalIgnoreCase);
        var targets = new List<ScorebugElement>();
        if (partClip || stateTake)
        {
            if (changes is not null)
                foreach (var item in incomingVisible.Where(item => changes.Incoming.Contains(item.Id)))
                    if (!targets.Contains(item)) targets.Add(item);
            if (scoped.Count > 0)
                foreach (var item in incomingVisible.Where(item => scoped.Contains(item.Id)))
                    if (!targets.Contains(item)) targets.Add(item);
        }
        else
        {
            targets.AddRange(incomingVisible);
        }
        // If a part take changed only an element that is not on screen, let whole-graphic animated
        // artwork show the take rather than silently doing nothing. A state change animates only
        // what changed, so an identical look simply cuts instead of moving the whole graphic.
        if (!stateTake && targets.Count == 0 && leaving.Count == 0)
            targets.AddRange(incomingVisible);
        if (stateTake && targets.Count == 0 && leaving.Count == 0) return;

        // Outgoing crops for leaving parts, in the outgoing still's own pixels.
        Canvas? outgoingHost = null;
        var outgoingSteps = new List<(string Id, Action Play, Action? Hold)>();
        if (leaving.Count > 0)
        {
            var crops = new Canvas { Width = width, Height = height, IsHitTestVisible = false };
            var pixelWidth = Math.Max(1, outgoing.PixelWidth);
            var pixelHeight = Math.Max(1, outgoing.PixelHeight);
            foreach (var item in leaving)
            {
                var x = (int)Math.Clamp(item.X, 0, Math.Max(0, pixelWidth - 1));
                var y = (int)Math.Clamp(item.Y, 0, Math.Max(0, pixelHeight - 1));
                var w = (int)Math.Clamp(item.Width, 1, pixelWidth - x);
                var h = (int)Math.Clamp(item.Height, 1, pixelHeight - y);
                if (w < 1 || h < 1) continue;
                var crop = new CroppedBitmap(outgoing, new Int32Rect(x, y, w, h));
                crop.Freeze();
                var image = new Image { Source = crop, Width = w, Height = h, Stretch = Stretch.Fill, IsHitTestVisible = false };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                Canvas.SetLeft(image, item.X); Canvas.SetTop(image, item.Y);
                crops.Children.Add(image);
                var stepImage = image;
                var id = PairedId(item);
                var hold = Math.Clamp(item.Opacity, 0, 1);
                outgoingSteps.Add((id,
                    () => MotionPlayback.PlayPhase(stepImage, motion, hold, pieceId: id),
                    () => MotionPlayback.HoldAt(stepImage, motion, hold, id)));
            }
            if (crops.Children.Count > 0)
            {
                outgoingHost = crops;
                _stage.Children.Add(outgoingHost);
                _swapOverlay = outgoingHost;
            }
        }

        // Temporary pieces exist only while this animation runs.
        var temporary = new List<(FrameworkElement Host, MotionPiece Piece)>();
        Canvas? pieces = null;
        if (clip.Pieces.Count > 0)
        {
            pieces = new Canvas { Width = width, Height = height, IsHitTestVisible = false };
            foreach (var piece in clip.Pieces)
            {
                var host = BuildTemporaryPiece(piece);
                pieces.Children.Add(host);
                temporary.Add((host, piece));
            }
            _stage.Children.Add(pieces);
            _swapPieces = pieces;
        }

        var enterSteps = new List<(string Id, Action Play, Action? Hold)>();
        foreach (var item in targets)
        {
            if (stationary.Contains(item.Id) || !_visuals.TryGetValue(item.Id, out var visual)) continue;
            var host = visual.Host; var id = item.Id; var opacity = Math.Clamp(item.Opacity, 0, 1);
            _swapAnimatedIds.Add(id);
            enterSteps.Add((id,
                () => MotionPlayback.PlayPhase(host, motion, opacity, pieceId: id),
                () => MotionPlayback.HoldAt(host, motion, opacity, id)));
        }
        foreach (var (host, piece) in temporary)
        {
            var pieceId = piece.Id; var opacity = Math.Clamp(piece.Opacity, 0, 1);
            enterSteps.Add((pieceId,
                () => MotionPlayback.PlayPhase(host, motion, opacity, pieceId: pieceId),
                () => MotionPlayback.HoldAt(host, motion, opacity, pieceId)));
        }
        if (enterSteps.Count == 0 && outgoingSteps.Count == 0) return;
        PlayStaggered(enterSteps, motion.Seconds, clip);
        PlayStaggered(outgoingSteps, motion.Seconds, clip);
        var longest = Math.Max(StaggerFor(enterSteps, clip), StaggerFor(outgoingSteps, clip));
        void FinishAnimation()
        {
            if (outgoingHost is not null)
            {
                foreach (var child in outgoingHost.Children.OfType<FrameworkElement>()) MotionPlayback.Stop(child);
                _stage.Children.Remove(outgoingHost);
                if (ReferenceEquals(_swapOverlay, outgoingHost)) _swapOverlay = null;
            }
            FinishSwapRestoringMotion();
        }
        StartSwapTimer(motion.Seconds + longest, FinishAnimation);
    }

    /// <summary>
    /// Ends a hand-over and puts back any ambient animation of the elements that took part in it.
    /// A clip phase stops the element's own loop while it plays, so without this a layer with an
    /// idle motion (or the one just turned back on) went still after the first take.
    /// </summary>
    void FinishSwapRestoringMotion()
    {
        var ids = _swapAnimatedIds.ToArray();
        FinishSwap();
        if (ids.Length == 0 || _disposed) return;
        var layout = Layout;
        foreach (var id in ids)
        {
            if (!_visuals.TryGetValue(id, out var visual)) continue;
            var item = layout.Elements.FirstOrDefault(element =>
                string.Equals(element.Id, id, StringComparison.OrdinalIgnoreCase));
            if (item is null) continue;
            _animations.Remove(id);
            ApplyAnimation(item, visual.Host);
        }
    }

    void PlayClipSwap(RenderTargetBitmap outgoing, ScorebugLayout? outgoingLayout, ScorebugLayout incoming, MotionClip clip, bool stateTake = false)
    {
        FinishSwap();
        var width=Math.Max(1,_canvas.Width);
        var height=Math.Max(1,_canvas.Height);
        // A clip can carry a +6 take and a +3 take beside the untriggered one, so a touchdown and a
        // field goal hand over differently. The untriggered leg stays the fallback.
        var score=_stateProvider();
        var exit=clip.ExitPhaseFor(score.LastScoreAmount,score.LastScoreHome);
        var enter=clip.EnterPhaseFor(score.LastScoreAmount,score.LastScoreHome);
        // An Animation clip has a Motion/Value phase rather than Exit/Enter legs. Playing it as a
        // hand-over must not be filtered down to only the elements whose look differed: a state
        // pair that hides one layer changes only that hidden layer, so the filter used to animate
        // nothing visible. Animations run on every arriving element they key and on any layer that
        // is leaving the board; transitions keep their changed-item smart behaviour.
        var animationTake=clip.Kind==MotionKind.Animation
            ||(exit is null&&enter is not null
                &&!string.Equals(enter.Leg,"Enter",StringComparison.OrdinalIgnoreCase)
                &&!string.Equals(enter.Leg,"Exit",StringComparison.OrdinalIgnoreCase));
        if(animationTake)
        {
            PlayAnimationSwap(outgoing,outgoingLayout,incoming,clip,enter??exit,width,height,stateTake);
            return;
        }
        // Smart mode applies to custom clips too: the exit and arrival only run on the items that
        // differ between the two layouts, not on the whole canvas. A state change always uses it,
        // so unchanged artwork stays put while only the changed text animates.
        var smart=(incoming.OnlyAnimateChanges||stateTake)&&outgoingLayout is not null;
        var changes=smart?ChangedElements(outgoingLayout!,incoming):null;
        if(smart&&changes!.Incoming.Count==0&&changes.Outgoing.Count==0)return;
        // Items the operator unchecked in the transition maker stay put, and any key scoped to a
        // piece means the arrival runs on each item's own box rather than on the whole canvas.
        var stationary=incoming.Handover?.Where(entry=>!entry.Arrives).Select(entry=>entry.ElementId).ToHashSet(StringComparer.OrdinalIgnoreCase)??[];
        var pieceKeys=clip.Phases.Any(phase=>phase.Tracks.Any(track=>!string.IsNullOrWhiteSpace(track.PieceId))
            ||phase.Colors.Any(track=>!string.IsNullOrWhiteSpace(track.PieceId)));
        var exitScoped=outgoingLayout is not null&&exit is not null
            &&(exit.Tracks.Any(track=>!string.IsNullOrWhiteSpace(track.PieceId))
               ||exit.Colors.Any(track=>!string.IsNullOrWhiteSpace(track.PieceId)));
        var useCrops=exitScoped||smart;

        // The outgoing frame: the whole still, or one cropped still per item when the exit itself is
        // keyed piece by piece. The crops are exactly what was on screen, so a piece moves on its own.
        FrameworkElement outgoingHost;
        // One step per item: the timeline below decides the order they run in.
        var exitSteps=new List<(string Id,Action Play,Action? Hold)>();
        var enterSteps=new List<(string Id,Action Play,Action? Hold)>();
        if(useCrops)
        {
            var crops=new Canvas{Width=width,Height=height,IsHitTestVisible=false};
            // Crop against the outgoing still's own pixels: the two layouts may be different sizes.
            var pixelWidth=Math.Max(1,outgoing.PixelWidth);
            var pixelHeight=Math.Max(1,outgoing.PixelHeight);
            // Pieces are authored on the arriving layout. When the layout that is leaving has the
            // same named item, its exit keys belong to that item too, so match by name as a fallback.
            string PieceIdFor(ScorebugElement leaving)
            {
                if(clip.Phases.Any(phase=>phase.Tracks.Any(track=>string.Equals(track.PieceId,leaving.Id,StringComparison.OrdinalIgnoreCase))
                    ||phase.Colors.Any(track=>string.Equals(track.PieceId,leaving.Id,StringComparison.OrdinalIgnoreCase))))
                    return leaving.Id;
                var match=incoming.Elements.FirstOrDefault(candidate=>!string.IsNullOrWhiteSpace(candidate.Name)
                    &&string.Equals(candidate.Name,leaving.Name,StringComparison.OrdinalIgnoreCase));
                return match?.Id??leaving.Id;
            }
            foreach(var item in outgoingLayout!.Elements.Where(element=>element.Visible&&(!smart||changes!.Outgoing.Contains(element.Id))))
            {
                var x=(int)Math.Clamp(item.X,0,Math.Max(0,pixelWidth-1));
                var y=(int)Math.Clamp(item.Y,0,Math.Max(0,pixelHeight-1));
                var w=(int)Math.Clamp(item.Width,1,pixelWidth-x);
                var h=(int)Math.Clamp(item.Height,1,pixelHeight-y);
                if(w<1||h<1)continue;
                var crop=new CroppedBitmap(outgoing,new Int32Rect(x,y,w,h));
                crop.Freeze();
                var image=new Image{Source=crop,Width=w,Height=h,Stretch=Stretch.Fill,IsHitTestVisible=false};
                RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
                Canvas.SetLeft(image,item.X);Canvas.SetTop(image,item.Y);
                crops.Children.Add(image);
                var step=image;var id=PieceIdFor(item);
                var hold=Math.Clamp(item.Opacity,0,1);
                exitSteps.Add((id,()=>MotionPlayback.PlayPhase(step,exit,hold,pieceId:id),()=>MotionPlayback.HoldAt(step,exit,hold,id)));
            }
            outgoingHost=crops;
        }
        else
        {
            outgoingHost=new Image{Source=outgoing,Width=width,Height=height,Stretch=Stretch.Fill,IsHitTestVisible=false};
            RenderOptions.SetBitmapScalingMode(outgoingHost,BitmapScalingMode.HighQuality);
            if(exit is not null&&!exit.IsEmpty) MotionPlayback.PlayPhase(outgoingHost,exit,1);
        }
        _stage.Children.Add(outgoingHost);
        _swapOverlay=outgoingHost;

        // Temporary pieces live for the hand-over only; they are drawn above both layouts.
        var temporary=new List<(FrameworkElement Host, MotionPiece Piece)>();
        Canvas? pieces=null;
        if(clip.Pieces.Count>0)
        {
            pieces=new Canvas{Width=width,Height=height,IsHitTestVisible=false};
            foreach(var piece in clip.Pieces)
            {
                var host=BuildTemporaryPiece(piece);
                pieces.Children.Add(host);
                temporary.Add((host,piece));
            }
            _stage.Children.Add(pieces);
            _swapPieces=pieces;
        }
        // Extra pieces are part of the same timeline as the layout: they take their slot in the
        // exit and the arrival instead of all appearing on the first beat.
        if(exit is {Enabled:true,IsEmpty:false})
            foreach(var (host,piece) in temporary)
                exitSteps.Add((piece.Id,()=>MotionPlayback.PlayPhase(host,exit,Math.Clamp(piece.Opacity,0,1),pieceId:piece.Id),()=>MotionPlayback.HoldAt(host,exit,Math.Clamp(piece.Opacity,0,1),piece.Id)));
        PlayStaggered(exitSteps,exit?.Seconds??0,clip);

        bool Active()=>ReferenceEquals(_swapOverlay,outgoingHost)||(pieces is not null&&ReferenceEquals(_swapPieces,pieces));
        void ClearOutgoing()
        {
            if(!ReferenceEquals(_swapOverlay,outgoingHost))return;
            _stage.Children.Remove(outgoingHost);
            _swapOverlay=null;
            if(outgoingHost is Panel panel)
                foreach(var child in panel.Children.OfType<FrameworkElement>()) MotionPlayback.Stop(child);
            else MotionPlayback.Stop(outgoingHost);
        }
        void Arrive()
        {
            if(!Active())return;
            ClearOutgoing();
            if(enter is null||enter.IsEmpty){FinishSwap();return;}
            var perItem=smart||pieceKeys||stationary.Count>0||clip.Pieces.Count>0;
            if(!perItem)
            {
                MotionPlayback.PlayPhase(_canvas,enter,1,FinishSwap);
                return;
            }
            foreach(var item in incoming.Elements)
            {
                if(smart&&!changes!.Incoming.Contains(item.Id))continue;
                if(stationary.Contains(item.Id))continue;
                if(!_visuals.TryGetValue(item.Id,out var visual))continue;
                var host=visual.Host;var id=item.Id;var opacity=Math.Clamp(item.Opacity,0,1);
                _swapAnimatedIds.Add(id);
                enterSteps.Add((id,()=>MotionPlayback.PlayPhase(host,enter,opacity,pieceId:id),()=>MotionPlayback.HoldAt(host,enter,opacity,id)));
            }
            foreach(var (host,piece) in temporary)
                enterSteps.Add((piece.Id,()=>MotionPlayback.PlayPhase(host,enter,Math.Clamp(piece.Opacity,0,1),pieceId:piece.Id),()=>MotionPlayback.HoldAt(host,enter,Math.Clamp(piece.Opacity,0,1),piece.Id)));
            PlayStaggered(enterSteps,enter.Seconds,clip);
            // Scoped pieces finish individually; one timer ends the hand-over once the leg is over,
            // including the time the timeline spends spreading its items out.
            StartSwapTimer(enter.Seconds+StaggerFor(enterSteps,clip),FinishSwapRestoringMotion);
        }
        // When the exit runs on whole still (not crops) it always plays for the phase length. On
        // crops it only takes time when something is actually leaving: a layer arriving from
        // hidden has no outgoing crop, so waiting an empty exit phase just delayed its entrance.
        var exitPlaying=useCrops?exitSteps.Count>0:exit is {Enabled:true,IsEmpty:false};
        if(exitPlaying&&exit is {Enabled:true,IsEmpty:false}&&exit.Seconds>0.001)
            StartSwapTimer(exit.Seconds+StaggerFor(exitSteps,clip),Arrive);
        else Arrive();
    }

    /// <summary>Which items are new or edited between two layouts, matched by exact visual state.</summary>
    sealed record LayoutChanges(HashSet<string> Incoming, HashSet<string> Outgoing);

    /// <summary>
    /// Compares the two layouts by what each item draws, independent of its id and name. Matching
    /// equal items as unchanged is what lets a duplicated layout add one stat window without every
    /// other element sliding. Duplicate identical items are paired one-for-one.
    /// </summary>
    static LayoutChanges ChangedElements(ScorebugLayout outgoing,ScorebugLayout incoming)
    {
        var incomingChanged=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var outgoingChanged=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(outgoing.Width!=incoming.Width||outgoing.Height!=incoming.Height)
        {
            foreach(var item in incoming.Elements)incomingChanged.Add(item.Id);
            foreach(var item in outgoing.Elements)outgoingChanged.Add(item.Id);
            return new(incomingChanged,outgoingChanged);
        }
        var pool=new Dictionary<string,List<ScorebugElement>>(StringComparer.Ordinal);
        foreach(var item in outgoing.Elements)
        {
            var signature=VisualSignature(item);
            if(!pool.TryGetValue(signature,out var list))pool[signature]=list=[];
            list.Add(item);
        }
        foreach(var item in incoming.Elements)
        {
            var signature=VisualSignature(item);
            if(pool.TryGetValue(signature,out var list)&&list.Count>0)list.RemoveAt(list.Count-1);
            else incomingChanged.Add(item.Id);
        }
        foreach(var remaining in pool.Values.SelectMany(list=>list))outgoingChanged.Add(remaining.Id);
        return new(incomingChanged,outgoingChanged);
    }

    /// <summary>The visual properties of an item, with identity and labels removed.</summary>
    static string VisualSignature(ScorebugElement item)
    {
        var node=JsonSerializer.SerializeToNode(item)?.AsObject();
        if(node is null)return string.Empty;
        node.Remove(nameof(ScorebugElement.Id));
        node.Remove(nameof(ScorebugElement.Name));
        return node.ToJsonString();
    }

    FrameworkElement BuildTemporaryPiece(MotionPiece piece) =>
        ScorebugRender.CreateMotionPieceHost(piece,_stateProvider,_catalog,_engine);

    /// <summary>
    /// Runs each item's own part of a leg at exactly its timeline start: the row's own start time
    /// when it was dragged, otherwise its slot in the order times the gap. A clip with no order
    /// keeps its single, simultaneous beat. Items that have not started yet are parked on the
    /// phase's first frame, so a moved row really arrives (or leaves) on its own.
    /// </summary>
    void PlayStaggered(List<(string Id,Action Play,Action? Hold)> steps,double leg,MotionClip clip,double speed=1)
    {
        if(steps.Count==0)return;
        // A score-speed rule shortens (or lengthens) the whole take, so every item's start moves
        // with it instead of the last item spilling past the end of the celebration.
        speed=Math.Clamp(speed<=0?1:speed,0.001,1000);
        var ranks=Ranks(clip);
        // An item with its own start time keeps it; every other item follows the order and gap, so
        // a clip authored before per-item starts plays exactly as it used to.
        var ordered=steps
            .Select((step,index)=>(step.Id,step.Play,step.Hold,index,Delay:clip.StartFor(step.Id,
                ranks.TryGetValue(step.Id,out var rank)?rank:-1)))
            .OrderBy(step=>step.Delay).ThenBy(step=>step.index)
            .ToList();
        foreach(var step in ordered)
        {
            var play=step.Play;
            var delay=step.Delay/speed;
            if(delay<=0.001){play();continue;}
            // The item waits on its phase's own first frame. Waiting at rest made every item
            // appear (or leave) on the same beat, so dragging one row later looked like a no-op.
            step.Hold?.Invoke();
            var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(delay)};
            timer.Tick+=(_,_)=>{timer.Stop();play();};
            timer.Start();
        }
    }

    /// <summary>The clip's authored order as ranks, so <see cref="MotionClip.StartFor"/> can read it.</summary>
    static Dictionary<string,int> Ranks(MotionClip clip)
    {
        var ranks=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        if(clip.PieceOrder is not null)
            foreach(var id in clip.PieceOrder)
                if(!ranks.ContainsKey(id))ranks[id]=ranks.Count;
        return ranks;
    }

    /// <summary>
    /// How far past the phase's own length a leg keeps running: the longest real start among its
    /// items, whether that start came from the order or from a row dragged later on the timeline.
    /// Leaving per-item starts out of this ended the hand-over before a moved item's keys played,
    /// which is why a moved row still looked pinned to the rest of the layout.
    /// </summary>
    static double StaggerFor(List<(string Id,Action Play,Action? Hold)> steps,MotionClip clip)
    {
        if(steps.Count==0)return 0;
        var ranks=Ranks(clip);
        var longest=steps.Max(step=>clip.StartFor(step.Id,ranks.TryGetValue(step.Id,out var rank)?rank:-1));
        return longest<0.001?0:longest;
    }

    /// <summary>
    /// Value animations can carry temporary pieces of their own. They sit above the layout, are
    /// filtered by the score that was pressed, and disappear when the clip's take ends.
    /// </summary>
    void PlayValuePieces(string elementId,MotionClip clip,string before,string after)
    {
        var state=_stateProvider();
        var amount=state.LastScoreAmount;
        if(amount==0
            &&double.TryParse(before.Trim(),out var oldValue)
            &&double.TryParse(after.Trim(),out var newValue))
            amount=(int)Math.Round(newValue-oldValue);
        var pieces=clip.PiecesForTrigger(amount,state.LastScoreHome);
        if(pieces.Count==0)return;
        var phase=clip.ValuePhaseFor(amount,state.LastScoreHome);
        if(phase is null||!phase.Enabled)return;
        var speed=clip.SpeedForScore(amount,phase.Seconds);
        ClearValuePieces();
        var canvas=new Canvas{Width=Math.Max(1,_canvas.Width),Height=Math.Max(1,_canvas.Height),IsHitTestVisible=false};
        Panel.SetZIndex(canvas,10000);
        var steps=new List<(string Id,Action Play,Action? Hold)>();
        foreach(var piece in pieces)
        {
            var host=BuildTemporaryPiece(piece);
            canvas.Children.Add(host);
            var pieceId=piece.Id;
            var opacity=Math.Clamp(piece.Opacity,0,1);
            steps.Add((pieceId,()=>MotionPlayback.PlayPhase(host,phase,opacity,speed:speed,pieceId:pieceId),()=>MotionPlayback.HoldAt(host,phase,opacity,pieceId)));
        }
        PlayStaggered(steps,phase.Seconds,clip,speed);
        _stage.Children.Add(canvas);
        _valuePieces=canvas;
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(Math.Max(0.05,(phase.Seconds+StaggerFor(steps,clip))/speed))};
        _valueTimer=timer;
        timer.Tick+=(_,_) => { timer.Stop(); if(ReferenceEquals(_valueTimer,timer)) ClearValuePieces(); };
        timer.Start();
    }

    void ClearValuePieces()
    {
        _valueTimer?.Stop();
        _valueTimer=null;
        if(_valuePieces is null)return;
        foreach(var host in _valuePieces.Children.OfType<FrameworkElement>())
        {
            MotionPlayback.Stop(host);
        }
        _stage.Children.Remove(_valuePieces);
        _valuePieces=null;
    }

    void StartSwapTimer(double seconds,Action done)
    {
        _swapTimer?.Stop();
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(Math.Max(0.05,seconds))};
        _swapTimer=timer;
        timer.Tick+=(_,_)=>{timer.Stop();if(ReferenceEquals(_swapTimer,timer))_swapTimer=null;done();};
        timer.Start();
    }

    /// <summary>
    /// Plays a video file as this layout's hand-over. False when the layout has no usable clip, so
    /// the ordinary preset runs instead.
    /// </summary>
    bool TryPlayVideoSwap(RenderTargetBitmap outgoing,ScorebugLayout incoming)
    {
        var path=incoming.TransitionVideoPath;
        if(string.IsNullOrWhiteSpace(path)||!System.IO.File.Exists(path))return false;
        var extension=System.IO.Path.GetExtension(path).ToLowerInvariant();
        if(extension is not (".mp4" or ".m4v" or ".wmv" or ".avi" or ".mov" or ".mkv" or ".webm"))return false;
        FinishSwap();
        var width=Math.Max(1,_canvas.Width);
        var height=Math.Max(1,_canvas.Height);
        // An object or tag attachment plays inside its target box; whole frame keeps the full stage.
        Rect? targetRect=null;
        if(incoming.TransitionVideoAttachment==VideoAttachmentKind.Object)
        {
            var target=incoming.Elements.FirstOrDefault(element=>
                string.Equals(element.Id,incoming.TransitionVideoTargetElementId,StringComparison.OrdinalIgnoreCase));
            if(target is null)return false;
            targetRect=new Rect(target.X,target.Y,Math.Max(1,target.Width),Math.Max(1,target.Height));
        }
        else if(incoming.TransitionVideoAttachment==VideoAttachmentKind.Tag)
        {
            var tag=(incoming.TransitionVideoTargetTag??"").Trim();
            if(tag.Length==0)return false;
            var matches=incoming.Elements.Where(element=>element.Kind==ScorebugElementKind.Video
                &&(MediaLibrary.IsAnyTag(tag)
                    ||(!string.IsNullOrWhiteSpace(element.MediaTag)&&MediaLibrary.SourceMatches(element.MediaTag,tag)))).ToList();
            if(matches.Count==0)
            {
                matches=incoming.Elements.Where(element=>!string.IsNullOrWhiteSpace(element.MediaTag)
                    &&MediaLibrary.SourceMatches(element.MediaTag,tag)).ToList();
            }
            if(matches.Count==0)return false;
            var left=matches.Min(element=>element.X);
            var top=matches.Min(element=>element.Y);
            var right=matches.Max(element=>element.X+Math.Max(1,element.Width));
            var bottom=matches.Max(element=>element.Y+Math.Max(1,element.Height));
            targetRect=new Rect(left,top,Math.Max(1,right-left),Math.Max(1,bottom-top));
        }
        var videoX=0.0;
        var videoY=0.0;
        var videoWidth=width;
        var videoHeight=height;
        if(targetRect is { } rect)
        {
            videoX=Math.Clamp(rect.X,0,width-1);
            videoY=Math.Clamp(rect.Y,0,height-1);
            videoWidth=Math.Clamp(rect.Width,1,width-videoX);
            videoHeight=Math.Clamp(rect.Height,1,height-videoY);
        }
        var stack=new Grid{Width=width,Height=height,IsHitTestVisible=false};
        var still=new Image{Source=outgoing,Width=width,Height=height,Stretch=Stretch.Fill};
        RenderOptions.SetBitmapScalingMode(still,BitmapScalingMode.HighQuality);
        var prepared=TakePreparedTransition(path);
        var player=prepared??new MediaPlayer{IsMuted=true,ScrubbingEnabled=false};
        var startSeconds=Math.Clamp(incoming.TransitionVideoStartSeconds,0,3600);
        // The drawing rect is the clip's own shape. A unit square squashed the picture before the
        // brush stretched it, so the hand-over video covered the layout distorted.
        var drawing=new VideoDrawing{Player=player,Rect=new Rect(0,0,16,9)};
        var brush=new DrawingBrush(drawing){Stretch=Stretch.UniformToFill};
        void FitVideo(){var naturalWidth=player.NaturalVideoWidth;var naturalHeight=player.NaturalVideoHeight;if(naturalWidth>0&&naturalHeight>0)drawing.Rect=new Rect(0,0,naturalWidth,naturalHeight);}
        FitVideo();
        // A fresh decoder starts on the operator's mark in too; a prepared one is already parked
        // there, so only a different mark needs another seek.
        if(prepared is not null)
        {
            try{player.Position=TimeSpan.FromSeconds(startSeconds);}catch{}
        }
        else player.MediaOpened+=(_,_)=>{
            FitVideo();
            try{player.Position=TimeSpan.FromSeconds(startSeconds);}catch{}
        };
        var video=new Rectangle{Width=videoWidth,Height=videoHeight,Fill=brush,IsHitTestVisible=false};
        // The hand-over video can be shot against a green screen just like a camera or a replay.
        // The shader is the same one used by video elements, so the key color reaches the pixels.
        // Several keys stack as nested effect hosts, and a zero tolerance is the off switch: keying
        // the exact color still removed pixels.
        var keyedVideo=ChromaKeyStack.Wrap(video,ChromaKeySpec.NormalizeAll(
            incoming.TransitionVideoChromaKeys,incoming.TransitionVideoChromaKeyColor,incoming.TransitionVideoChromaKeyTolerance));
        if(targetRect is not null)
        {
            keyedVideo.HorizontalAlignment=HorizontalAlignment.Left;
            keyedVideo.VerticalAlignment=VerticalAlignment.Top;
            keyedVideo.Width=videoWidth;
            keyedVideo.Height=videoHeight;
            keyedVideo.Margin=new Thickness(videoX,videoY,0,0);
        }
        // The incoming layout is already underneath. Hold the outgoing still over it until the
        // video's first frame is ready, then until the operator's chosen cut beat. A keyed clip
        // needs this too: otherwise its transparent pixels reveal the new layout while the media
        // pipeline is still opening, which is the three-second early cut.
        var cutSeconds=Math.Clamp(incoming.TransitionVideoCutSeconds,0,30);
        stack.Children.Add(still);
        stack.Children.Add(keyedVideo);
        _stage.Children.Add(stack);
        _swapOverlay=stack;
        _swapPlayer=player;
        DispatcherTimer? cutTimer=null;
        DispatcherTimer? paintTimer=null;
        EventHandler? paintHandler=null;
        var cutDone=false;
        void StopPaintWait()
        {
            if(paintHandler is not null){CompositionTarget.Rendering-=paintHandler;paintHandler=null;}
            if(paintTimer is not null){paintTimer.Stop();paintTimer=null;}
        }
        void Cut()
        {
            if(cutDone)return;
            cutDone=true;
            cutTimer?.Stop();
            cutTimer=null;
            if(stack.Children.Contains(still))stack.Children.Remove(still);
        }
        void StartCut()
        {
            if(cutDone)return;
            StopPaintWait();
            // The fixed fallback that removes a stuck clip must not fire before a deliberately
            // late cut. Honor the chosen beat and the clip's own duration, with a ceiling that
            // still clears a hung media pipeline.
            var guardSeconds=cutSeconds;
            if(player.NaturalDuration.HasTimeSpan)
                guardSeconds=Math.Max(guardSeconds,player.NaturalDuration.TimeSpan.TotalSeconds);
            StartSwapTimer(Math.Clamp(guardSeconds+1,12,65),Finish);
            if(cutSeconds<=0.001){Cut();return;}
            cutTimer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(cutSeconds)};
            cutTimer.Tick+=(_,_) => {
                cutTimer?.Stop();
                cutTimer=null;
                if(ReferenceEquals(_swapOverlay,stack))Cut();
            };
            cutTimer.Start();
        }
        void WaitForFirstFrames()
        {
            if(cutDone||paintHandler is not null||!ReferenceEquals(_swapOverlay,stack))return;
            var frames=0;
            paintHandler=(_,_)=>{
                if(cutDone||!ReferenceEquals(_swapOverlay,stack)){StopPaintWait();return;}
                // Two composed frames prove the video brush is painting, not merely that the
                // media clock has opened. MediaOpened happens before the first visible frame.
                if(++frames<2||player.Position<=TimeSpan.Zero)return;
                StopPaintWait();
                StartCut();
            };
            CompositionTarget.Rendering+=paintHandler;
            // Never let a decoder that opens but never paints pin the old scoreboard forever.
            paintTimer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(5)};
            paintTimer.Tick+=(_,_)=>{
                StopPaintWait();
                if(!cutDone&&ReferenceEquals(_swapOverlay,stack))StartCut();
            };
            paintTimer.Start();
        }
        void BeginPlayback()
        {
            if(cutDone)return;
            try{player.Play();}catch{Finish();return;}
            WaitForFirstFrames();
        }
        void Finish()
        {
            if(!ReferenceEquals(_swapOverlay,stack))return;
            cutDone=true;
            StopPaintWait();
            cutTimer?.Stop();
            cutTimer=null;
            cutDone=true;
            try{player.Stop();player.Close();}catch{}
            if(ReferenceEquals(_swapPlayer,player))_swapPlayer=null;
            _stage.Children.Remove(stack);
            _swapOverlay=null;
        }
        player.MediaEnded+=(_,_)=>Finish();
        // A clip that cannot open on this machine must not leave the old picture over the new layout.
        player.MediaFailed+=(_,_)=>Finish();
        // A video that never opens must not leave the old still over the new layout. This is
        // replaced by the clip-aware guard once playback opens.
        StartSwapTimer(30,Finish);
        if(prepared is null)
        {
            try{player.Open(new Uri(path));}
            catch{Finish();return true;}
        }
        else player.ScrubbingEnabled=false;
        // A prepared player is already parked on its first frame at position zero. Play it without
        // seeking again, then hold the outgoing still until composed video frames actually land.
        BeginPlayback();
        return true;
    }

    /// <summary>Stops a hand-over in progress and leaves the new layout alone on the stage.</summary>
    void FinishSwap()
    {
        _swapTimer?.Stop();
        _swapTimer=null;
        RestoreMovePieces();
        _swapAnimatedIds.Clear();
        if(_swapPlayer is { } player)
        {
            try{player.Stop();player.Close();}catch{}
            _swapPlayer=null;
        }
        if(_swapOverlay is not null)
        {
            MotionPlayback.Stop(_swapOverlay);
            _stage.Children.Remove(_swapOverlay);
            _swapOverlay=null;
        }
        if(_swapPieces is not null)
        {
            foreach(var host in _swapPieces.Children.OfType<FrameworkElement>())
            {
                MotionPlayback.Stop(host);
            }
            _stage.Children.Remove(_swapPieces);
            _swapPieces=null;
        }
        MotionPlayback.Stop(_canvas);
        _canvas.BeginAnimation(UIElement.OpacityProperty,null);
        _canvas.Opacity=1;
        _canvas.RenderTransform=Transform.Identity;
        _canvas.RenderTransformOrigin=new Point(0.5,0.5);
        _backdrop.BeginAnimation(UIElement.OpacityProperty,null);
        _backdrop.Opacity=1;
        _backdrop.RenderTransform=Transform.Identity;
        _backdrop.RenderTransformOrigin=new Point(0.5,0.5);
    }

    /// <summary>
    /// Real-time layer effects from the CONTENT effects bank. The effect is set on every rebuild,
    /// so switching a layer back to None clears it without rebuilding the artwork.
    /// </summary>
    /// <summary>Shows every layer of the design, for authoring and still thumbnails.</summary>
    public void ShowAllLayers()
    {
        _timelineSuppressed = true;
        _timelineOverride = null;
        _timelineClock.Stop();
        ApplyTimelineToVisuals();
    }

    /// <summary>Plays the selected scene's layer timeline at an explicit time.</summary>
    public void SetTimeline(double seconds)
    {
        _timelineSuppressed = false;
        _timelineOverride = Math.Max(0, double.IsFinite(seconds) ? seconds : 0);
        ApplyTimelineToVisuals();
        if (_drawnLayout?.Elements.Any(item => item.HasTimeline) == true && !_timelineClock.IsEnabled)
            _timelineClock.Start();
    }

    void ApplyTimelineToVisuals()
    {
        if (_drawnLayout is null || _timelineSuppressed) return;
        var seconds = _timelineOverride ?? _timelineProvider?.Invoke() ?? _catalog.PublishedElapsedSeconds(_displayId);
        foreach (var item in _drawnLayout.Elements)
        {
            if (!_visuals.TryGetValue(item.Id, out var visual)) continue;
            var timed = !item.HasTimeline || (seconds >= item.TimelineIn && (item.TimelineOut <= 0 || seconds < item.TimelineOut));
            visual.Host.Visibility = item.Visible && timed ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    void ApplyLayerEffect(ScorebugElement item,FrameworkElement host)
    {
        var amount=Math.Clamp(item.EffectAmount,0,1);
        switch(item.Effect)
        {
            case LayerEffectKind.Blur when amount>0:
                host.Effect=new BlurEffect{Radius=amount*24,RenderingBias=RenderingBias.Performance};
                break;
            case LayerEffectKind.Glow when amount>0:
                host.Effect=new DropShadowEffect
                {
                    Color=TryParseColor(item.EffectColor,out var glow)?glow:Color.FromRgb(0x38,0xD7,0xA3),
                    BlurRadius=4+amount*40,
                    ShadowDepth=0,
                    Direction=0,
                    Opacity=Math.Clamp(0.35+amount*0.65,0,1),
                    RenderingBias=RenderingBias.Performance
                };
                break;
            default:
                host.Effect=null;
                break;
        }
    }

    void ApplyAnimation(ScorebugElement item,FrameworkElement host)
    {
        var motion=item.MotionAnimation is { UseOnValueChange:false, IsEmpty:false } clip?clip.Summary:"";
        if(_animations.TryGetValue(item.Id,out var applied)&&applied.Animation==item.Animation&&Math.Abs(applied.Opacity-item.Opacity)<0.0001&&applied.Motion==motion&&Math.Abs(applied.Rotation-item.Rotation)<0.001)return;
        var hostRotation=item.Kind==ScorebugElementKind.Text?0:item.Rotation;
        MotionPlayback.SetBaseRotation(host,hostRotation);
        // A clip from the animation maker owns the element's motion instead of the two presets.
        if(item.MotionAnimation is { UseOnValueChange:false, IsEmpty:false } loop)
        {
            MotionPlayback.Stop(host);
            host.Opacity=Math.Clamp(item.Opacity,0,1);
            MotionPlayback.PlayClip(host,loop,item.Opacity,ambient:true);
            _animations[item.Id]=(item.Animation,item.Opacity,motion,item.Rotation);
            return;
        }
        MotionPlayback.Stop(host);
        host.BeginAnimation(UIElement.OpacityProperty,null);
        host.Opacity=Math.Clamp(item.Opacity,0,1);
        if(host.RenderTransform is TranslateTransform previous)
        {
            previous.BeginAnimation(TranslateTransform.XProperty,null);
            previous.BeginAnimation(TranslateTransform.YProperty,null);
            host.RenderTransform=Transform.Identity;
        }
        MotionPlayback.SetDesignRotation(host,hostRotation);
        switch(item.Animation)
        {
            case ScorebugAnimation.Pulse:
                host.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(item.Opacity*0.68,item.Opacity,TimeSpan.FromSeconds(1)){AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever});
                break;
            case ScorebugAnimation.Drift:
                // The old code animated X on the host instead of on its transform, so drift did
                // nothing at all. Animate the transform itself, on two out-of-phase axes, and keep
                // the design angle around the whole motion.
                var drift=new TranslateTransform();
                if(Math.Abs(hostRotation)>0.001)
                {
                    var group=new TransformGroup();
                    group.Children.Add(drift);
                    group.Children.Add(new RotateTransform(hostRotation));
                    host.RenderTransform=group;
                }
                else host.RenderTransform=drift;
                drift.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(0,14,TimeSpan.FromSeconds(3.2)){AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever,EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut}});
                drift.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(0,7,TimeSpan.FromSeconds(2.1)){AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever,EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut}});
                break;
        }
        _animations[item.Id]=(item.Animation,item.Opacity,motion,item.Rotation);
    }

    static bool TryParseColor(string? text,out Color color)
    {
        color=default;
        var value=(text??"").Trim();
        if(value.Length<4||value[0]!='#')return false;
        try{return ColorConverter.ConvertFromString(value) is Color parsed&&(color=parsed).A>0;}catch{return false;}
    }

    /// <summary>True when any element prints the date or the time of day.</summary>
    bool UsesWallClock()
    {
        foreach(var item in Layout.Elements)
            if(item.Content.Contains("{{TIME}}",StringComparison.OrdinalIgnoreCase)||item.Content.Contains("{{DATE}}",StringComparison.OrdinalIgnoreCase)
                ||item.Content.Contains("{{TIMECODE}}",StringComparison.OrdinalIgnoreCase))return true;
        return false;
    }

    /// <summary>Writes the time, date and timecode text alone, without touching any other layer.</summary>
    void UpdateWallClockText()
    {
        var state=_stateProvider();
        var layout=Layout;
        foreach(var item in layout.Elements)
        {
            if(!item.Content.Contains("{{",StringComparison.Ordinal))continue;
            if(!item.Content.Contains("{{TIME}}",StringComparison.OrdinalIgnoreCase)
                &&!item.Content.Contains("{{DATE}}",StringComparison.OrdinalIgnoreCase)
                &&!item.Content.Contains("{{TIMECODE}}",StringComparison.OrdinalIgnoreCase))continue;
            if(!_visuals.TryGetValue(item.Id,out var visual))continue;
            var text=ScoreboardTemplates.Bind(item.Content,state,item.PeriodFormat,item.DownCaps,item.PlayClockColon,
                item.GameClockLeadingZero,item.ClockDecimals,item.RecordIncludesDivision,item.PlayClockLeadingZero,item.PeriodLowercase,item.TimecodeFormat,item.GameClockFinalStyle);
            // A 1 ms tick is cheap only because nothing is written when the words did not change;
            // a timecode changes at 25 frames a second, so the other 39 ticks do no work.
            if(_wallText.TryGetValue(item.Id,out var written)&&string.Equals(written,text,StringComparison.Ordinal))continue;
            _wallText[item.Id]=text;
            if(visual.Content is ScorebugTextBlock block)block.UpdateText(text,ScorebugTransition.Cut,0);
            else ScorebugRender.ApplyToContent(visual.Content,item,state,text);
        }
    }

    /// <summary>True when an element prints a timecode, which has to tick at the frame rate.</summary>
    void SyncWallClockRate()
    {
        var wanted=UsesTimecode()?TimeSpan.FromMilliseconds(40):TimeSpan.FromSeconds(1);
        if(Math.Abs((_wallClock.Interval-wanted).TotalMilliseconds)>0.5)_wallClock.Interval=wanted;
    }

    bool UsesTimecode()
    {
        foreach(var item in Layout.Elements)
            if(item.Content.Contains("{{TIMECODE}}",StringComparison.OrdinalIgnoreCase))return true;
        return false;
    }

    public void Refresh()=>UpdateValues();

    /// <summary>
    /// Moves and sizes what is already drawn to match an edit that is still under the mouse. The
    /// studio calls this while a drag or resize is in progress, so a preview shows the new box
    /// before the operator lets go, without rebuilding (and without restarting) any video.
    /// </summary>
    public void RefreshGeometry()
    {
        if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(RefreshGeometry);return;}
        if(_disposed)return;
        var state=_stateProvider();
        foreach(var item in Layout.Elements)
        {
            if(!_visuals.TryGetValue(item.Id,out var visual))continue;
            if(Math.Abs(visual.Host.Width-item.Width)>0.01)visual.Host.Width=item.Width;
            if(Math.Abs(visual.Host.Height-item.Height)>0.01)visual.Host.Height=item.Height;
            Canvas.SetLeft(visual.Host,item.X);
            Canvas.SetTop(visual.Host,item.Y);
            if(visual.Content is ScorebugTextBlock block)block.ApplyStyle(item,state);
            else if(visual.Content is ScorebugIconView icon)icon.Update();
        }
    }

    /// <summary>Switches a nested feed between filling its box and keeping the source's shape.</summary>
    public void SetFill(bool fill)=>_viewbox.Stretch=fill?Stretch.Fill:Stretch.Uniform;

    /// <summary>
    /// Shows or hides this layout's own backdrop without rebuilding the artwork. A live-layout
    /// element with a transparent background calls this so its source artwork sits directly on the
    /// host layout instead of painting the source layout's background.
    /// </summary>
    public void SetTransparentBackdrop(bool transparent)
    {
        if(_disposed)return;
        if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(new Action(()=>SetTransparentBackdrop(transparent)));return;}
        if(_transparentBackdrop==transparent)return;
        _transparentBackdrop=transparent;
        _backdrop.Background=_transparentBackdrop?Brushes.Transparent:ScorebugRender.ParseBrush(Layout.Background);
    }

    /// <summary>
    /// Prints the newest values at once, skipping the switch delay. Used when the delay itself is
    /// changed, so the new timing starts from what is actually on screen.
    /// </summary>
    public void ApplyNow()
    {
        if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(ApplyNow);return;}
        foreach(var id in _pendingText.Keys.ToArray()) CancelPending(id);
        _flushDelay=true;
        try { UpdateValues(); } finally { _flushDelay=false; }
    }

    /// <summary>
    /// Repaints only the clock text, for the decimal column. Everything else on the graphic — the
    /// score, the plates, the style brushes — is left exactly as it is, so a clock with decimals
    /// costs one string per clock element instead of a redraw of the whole show.
    /// </summary>
    void UpdateFractionValues()
    {
        if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(UpdateFractionValues);return;}
        if(_disposed)return;
        var state=_stateProvider();
        var layout=Layout;
        foreach(var item in layout.Elements)
        {
            if(!PrintsAClock(item.Content))continue;
            if(!_visuals.TryGetValue(item.Id,out var visual))continue;
            if(visual.Content is not ScorebugTextBlock block)continue;
            var text=ScoreboardTemplates.Bind(item.Content,state,item.PeriodFormat,item.DownCaps,item.PlayClockColon,item.GameClockLeadingZero,item.ClockDecimals,item.RecordIncludesDivision,item.PlayClockLeadingZero,item.PeriodLowercase,item.TimecodeFormat,item.GameClockFinalStyle);
            block.UpdateClockText(text);
            _shownText[item.Id]=text;
        }
    }

    /// <summary>True when an element prints the down-and-distance line, the words New Series resets.</summary>
    static bool PrintsDownLine(string content) =>
        content.Contains("{{DOWNS}}",StringComparison.OrdinalIgnoreCase)
        ||content.Contains("{{DOWN}}",StringComparison.OrdinalIgnoreCase)
        ||content.Contains("{{TO_GO}}",StringComparison.OrdinalIgnoreCase)
        ||content.Contains("{{YARDS_TO_GO}}",StringComparison.OrdinalIgnoreCase);

    /// <summary>True when this element prints a clock, so the fast path has something to update.</summary>
    static bool PrintsAClock(string content) =>
        content.Contains("{{GAME_CLOCK}}",StringComparison.OrdinalIgnoreCase)
        ||content.Contains("{{PLAY_CLOCK}}",StringComparison.OrdinalIgnoreCase)
        ||content.Contains("{{STOPPAGE}}",StringComparison.OrdinalIgnoreCase)
        ||content.Contains("{{TIMEOUT_CLOCK}}",StringComparison.OrdinalIgnoreCase)
        ||content.Contains("{{SHOT_CLOCK}}",StringComparison.OrdinalIgnoreCase);

    static bool HasBlendedLayers(ScorebugLayout layout) =>
        layout.Elements.Any(item => item.BlendMode is not (null or "" or "Normal")
            && item.Kind is not (ScorebugElementKind.Video or ScorebugElementKind.Html or ScorebugElementKind.Layout));

    void ScheduleBlending()
    {
        if(_disposed) return;
        // Most layouts have no blended layer at all. Starting the timer anyway made every value
        // update wake up 140 ms later and force a full visual-tree layout pass for nothing.
        if(!HasBlendedLayers(Layout)){_blendTimer.Stop();return;}
        _blendTimer.Stop();
        _blendTimer.Start();
    }

    /// <summary>
    /// Composites every layer whose BlendMode is not Normal. WPF's visual tree is source-over only,
    /// so the board beneath the layer is snapshotted, this layer is rendered on its own, and the
    /// two are mixed pixel by pixel. Live video and HTML stay on the normal path: a frame grab of a
    /// media surface is not a reliable picture to blend.
    /// </summary>
    void ApplyBlending()
    {
        if(_disposed || _blending) return;
        _blending = true;
        try
        {
            var layout = Layout;
            var blended = layout.Elements.Where(item => item.BlendMode is not (null or "" or "Normal")
                && item.Kind is not (ScorebugElementKind.Video or ScorebugElementKind.Html or ScorebugElementKind.Layout)).ToList();
            // No blended layer: keep the normal visual tree untouched unless an old blended
            // overlay still needs taking down.
            if(blended.Count == 0)
            {
                if(_blendOverlays.Count == 0) return;
                foreach(var overlay in _blendOverlays.Values)
                    if(_canvas.Children.Contains(overlay)) _canvas.Children.Remove(overlay);
                _blendOverlays.Clear();
                foreach(var item in layout.Elements)
                    if(_visuals.TryGetValue(item.Id, out var visual)) visual.Host.Visibility = item.Visible ? Visibility.Visible : Visibility.Collapsed;
                return;
            }
            // Every overlay is taken down before the new backdrop is captured, or the previous
            // blended result would be blended into itself on the next pass.
            foreach(var overlay in _blendOverlays.Values)
                if(_canvas.Children.Contains(overlay)) _canvas.Children.Remove(overlay);
            _blendOverlays.Clear();
            foreach(var item in layout.Elements)
                if(_visuals.TryGetValue(item.Id, out var visual)) visual.Host.Visibility = item.Visible ? Visibility.Visible : Visibility.Collapsed;
            // The backdrop is taken once, with the blended layers hidden, so each layer blends with
            // the same board beneath it rather than with the previous blended result.
            foreach(var item in blended)
                if(_visuals.TryGetValue(item.Id, out var visual)) visual.Host.Visibility = Visibility.Collapsed;
            _canvas.UpdateLayout();
            var backdrop = Snapshot(_canvas, Layout.Width, Layout.Height);
            if(backdrop is null) return;
            foreach(var item in blended)
            {
                if(!_visuals.TryGetValue(item.Id, out var visual)) continue;
                var host = visual.Host;
                var width = Math.Max(1, (int)Math.Round(host.Width > 0 ? host.Width : item.Width));
                var height = Math.Max(1, (int)Math.Round(host.Height > 0 ? host.Height : item.Height));
                host.Visibility = Visibility.Visible;
                var layer = Snapshot(host, width, height);
                host.Visibility = Visibility.Collapsed;
                if(layer is null) continue;
                var mixed = Mix(backdrop, layer, item, (int)Math.Round(item.X), (int)Math.Round(item.Y));
                if(mixed is null) continue;
                var image = new Image { Source = mixed, Width = width, Height = height, Stretch = Stretch.Fill, IsHitTestVisible = false };
                Canvas.SetLeft(image, item.X);
                Canvas.SetTop(image, item.Y);
                if(_blendOverlays.TryGetValue(item.Id, out var old) && _canvas.Children.Contains(old)) _canvas.Children.Remove(old);
                _blendOverlays[item.Id] = image;
                var index = _canvas.Children.IndexOf(host);
                if(index >= 0) _canvas.Children.Insert(index, image); else _canvas.Children.Add(image);
            }
        }
        finally { _blending = false; }
    }

    static BitmapSource? Snapshot(Visual visual, int width, int height)
    {
        if(width <= 0 || height <= 0) return null;
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        if(visual is UIElement element && element is not Canvas)
        {
            var brush = new VisualBrush(element) { Stretch = Stretch.Fill };
            var drawing = new DrawingVisual();
            using(var context = drawing.RenderOpen())
                context.DrawRectangle(brush, null, new Rect(0, 0, width, height));
            bitmap.Render(drawing);
        }
        else bitmap.Render(visual);
        var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        var stride = width * 4;
        var pixels = new byte[stride * height];
        converted.CopyPixels(pixels, stride, 0);
        return BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
    }

    static BitmapSource? Mix(BitmapSource backdrop, BitmapSource layer, ScorebugElement item, int x, int y)
    {
        var w = backdrop.PixelWidth;
        var h = backdrop.PixelHeight;
        var stride = w * 4;
        var output = new byte[stride * h];
        backdrop.CopyPixels(output, stride, 0);
        var lw = layer.PixelWidth;
        var lh = layer.PixelHeight;
        var lstride = lw * 4;
        var source = new byte[lstride * lh];
        layer.CopyPixels(source, lstride, 0);
        for(var row = 0; row < lh; row++)
        {
            var dy = y + row;
            if(dy < 0 || dy >= h) continue;
            for(var column = 0; column < lw; column++)
            {
                var dx = x + column;
                if(dx < 0 || dx >= w) continue;
                var si = row * lstride + column * 4;
                var alpha = source[si + 3] / 255.0 * Math.Clamp(item.Opacity, 0, 1);
                if(alpha <= 0) continue;
                var di = dy * stride + dx * 4;
                for(var channel = 0; channel < 3; channel++)
                {
                    var src = source[si + channel] / 255.0;
                    var dst = output[di + channel] / 255.0;
                    var blend = item.BlendMode switch
                    {
                        "Multiply" => src * dst,
                        "Screen" => 1 - (1 - src) * (1 - dst),
                        "Add" => Math.Min(1, src + dst),
                        "Overlay" => dst < 0.5 ? 2 * src * dst : 1 - 2 * (1 - src) * (1 - dst),
                        _ => src
                    };
                    output[di + channel] = (byte)Math.Clamp(Math.Round((blend * alpha + dst * (1 - alpha)) * 255), 0, 255);
                }
            }
        }
        return BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, output, stride);
    }

    /// <summary>
    /// Per-element logic: while a rule's conditions match, its enter action runs; when the last
    /// matching rule clears, its exit action runs once. Pulse and Flash loop only while matched.
    /// </summary>
    void ApplyElementLogic(GameState state)
    {
        if(_disposed) return;
        foreach(var item in Layout.Elements)
        {
            if(item.Logic is not { Count: > 0 } rules) continue;
            if(_swapAnimatedIds.Contains(item.Id)) continue;
            if(!_visuals.TryGetValue(item.Id, out var visual)) continue;
            var host = visual.Host;
            var matched = rules.FirstOrDefault(rule => rule.Matches(state));
            _logicRule.TryGetValue(item.Id, out var previous);
            if(ReferenceEquals(previous, matched))
            {
                if(matched is not null && matched.Enter is ElementLogicAction.Pulse or ElementLogicAction.Flash or ElementLogicAction.Shake) continue;
                if(matched is null) continue;
            }
            _logicRule[item.Id] = matched;
            var action = matched?.Enter ?? previous?.Exit ?? ElementLogicAction.None;
            host.BeginAnimation(OpacityProperty, null);
            host.Opacity = Math.Clamp(item.Opacity, 0, 1);
            // Any action other than a running Shake takes the shake off first, so an element that
            // stops matching really stops moving.
            StopLogicShake(item.Id, host);
            switch(action)
            {
                case ElementLogicAction.Hide:
                    host.Visibility = Visibility.Collapsed;
                    break;
                case ElementLogicAction.Show:
                    host.Visibility = item.Visible ? Visibility.Visible : Visibility.Collapsed;
                    break;
                case ElementLogicAction.Pulse:
                case ElementLogicAction.Flash:
                    host.Visibility = item.Visible ? Visibility.Visible : Visibility.Collapsed;
                    var low = action == ElementLogicAction.Flash ? 0.0 : 0.45;
                    var animation = new DoubleAnimation(low, 1, TimeSpan.FromSeconds(action == ElementLogicAction.Flash ? 0.35 : 0.8))
                    {
                        AutoReverse = true,
                        RepeatBehavior = RepeatBehavior.Forever
                    };
                    host.BeginAnimation(OpacityProperty, animation);
                    break;
                case ElementLogicAction.Shake:
                    host.Visibility = item.Visible ? Visibility.Visible : Visibility.Collapsed;
                    StartLogicShake(item.Id, host, item);
                    break;
                default:
                    host.Visibility = item.Visible ? Visibility.Visible : Visibility.Collapsed;
                    break;
            }
        }
    }

    /// <summary>Shakes an element left and right while its logic condition stays matched.</summary>
    void StartLogicShake(string id, FrameworkElement host, ScorebugElement item)
    {
        var original = host.RenderTransform;
        _logicShakeOriginal[id] = original;
        var translate = new TranslateTransform();
        var group = new TransformGroup();
        if (original is not null && original != Transform.Identity) group.Children.Add(original);
        group.Children.Add(translate);
        host.RenderTransformOrigin = new Point(0.5, 0.5);
        host.RenderTransform = group;
        // A small shake scaled to the element's own width reads on a score plate and on a label.
        var distance = Math.Clamp(Math.Max(item.Width, 40) * 0.03, 3, 14);
        var duration = TimeSpan.FromMilliseconds(110);
        var shake = new DoubleAnimationUsingKeyFrames { Duration = duration, RepeatBehavior = RepeatBehavior.Forever };
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(distance, KeyTime.FromPercent(0.25), new CubicEase { EasingMode = EasingMode.EaseOut }));
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(-distance, KeyTime.FromPercent(0.75), new CubicEase { EasingMode = EasingMode.EaseInOut }));
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1), new CubicEase { EasingMode = EasingMode.EaseIn }));
        translate.BeginAnimation(TranslateTransform.XProperty, shake);
    }

    /// <summary>Stops a logic shake and puts the element's own transform back.</summary>
    void StopLogicShake(string id, FrameworkElement host)
    {
        if (!_logicShakeOriginal.Remove(id, out var original)) return;
        host.RenderTransform = original ?? Transform.Identity;
    }

    void UpdateEngineValues()
    {
        if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(UpdateEngineValues);return;}
        if(_disposed)return;
        var state=_stateProvider();
        if(!ReferenceEquals(state,_engine.State))
        {
            // The audience output reads a published copy of the game; the engine's clock fields
            // are authoritative for it. Copying them here keeps the old clock handler's behaviour
            // while the non-clock signature decides whether the full artwork pass is needed.
            state.ClockSeconds=_engine.State.ClockSeconds;
            state.ClockFraction=_engine.State.ClockFraction;
            state.PlayClockFraction=_engine.State.PlayClockFraction;
            state.StoppageFraction=_engine.State.StoppageFraction;
            state.StoppageSeconds=_engine.State.StoppageSeconds;
            state.ShotClockSeconds=_engine.State.ShotClockSeconds;
            state.ClockRunning=_engine.State.ClockRunning;
            state.ShotClockRunning=_engine.State.ShotClockRunning;
            state.PlayClockSeconds=_engine.State.PlayClockSeconds;
            state.PlayClockRunning=_engine.State.PlayClockRunning;
            state.TimeoutClockSeconds=_engine.State.TimeoutClockSeconds;
            state.TimeoutClockRunning=_engine.State.TimeoutClockRunning;
        }
        if(TryFastClockUpdate(state))return;
        UpdateValues();
    }

    /// <summary>
    /// A running clock raises Changed once a second. If every other game value is the same as the
    /// last paint, only the clock text needs writing; skip styles, logic, blending and the full
    /// artwork pass on the main preview and every open output.
    /// </summary>
    bool TryFastClockUpdate(GameState state)
    {
        if(_swapOverlay is not null || _swapAnimatedIds.Count!=0 || _scoreAnimatedIds.Count!=0
            || state.LastScoreSequence!=_lastScoreSequence || state.AnimationPulse!=_seenAnimationPulse
            || _pendingText.Count!=0 || HasElementLogic() || HasTicker()) return false;
        if(!string.Equals(ScorebugRender.StateSignature(state),_clockValueSignature,StringComparison.Ordinal)) return false;
        UpdateClockTextOnly(state);
        return true;
    }

    bool HasElementLogic() =>
        Layout.Elements.Any(item => item.Logic is { Count: >0 });

    bool HasTicker() =>
        Layout.Elements.Any(item => item.Kind==ScorebugElementKind.Text && item.Ticker);

    /// <summary>Repaints only the elements that print a clock, using the normal value transition.</summary>
    void UpdateClockTextOnly(GameState state)
    {
        var changed=false;
        foreach(var item in Layout.Elements)
        {
            if(!PrintsAClock(item.Content))continue;
            if(!_visuals.TryGetValue(item.Id,out var visual))continue;
            if(visual.Content is not ScorebugTextBlock block)continue;
            var text=ScoreboardTemplates.Bind(item.Content,state,item.PeriodFormat,item.DownCaps,item.PlayClockColon,item.GameClockLeadingZero,item.ClockDecimals,item.RecordIncludesDivision,item.PlayClockLeadingZero,item.PeriodLowercase,item.TimecodeFormat,item.GameClockFinalStyle);
            block.ApplyStyle(item,state);
            if(string.Equals(text,_shownText.GetValueOrDefault(item.Id,""),StringComparison.Ordinal))continue;
            ShowValue(item,block,text,false);
            changed=true;
        }
        if(changed&&HasBlendedLayers(Layout))ScheduleBlending();
    }

    void UpdateValues()
    {
        if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(UpdateValues);return;}
        if(_disposed)return;
        var state=_stateProvider();
        _clockValueSignature=ScorebugRender.StateSignature(state);
        // Read the replay request once: every down-line element draws from the same counter, so
        // the whole line restarts together rather than one item per pass.
        var replayPulse=state.AnimationPulse!=_seenAnimationPulse;
        _seenAnimationPulse=state.AnimationPulse;
        ApplyElementLogic(state);
        ScheduleBlending();
        // A rule saved for this exact score change owns the layers it prints: the number lands
        // plainly and the rule's motion plays, instead of the layer's own transition running where
        // the motion should be and looking like "the default".
        var scoreRule=state.LastScoreSequence>_lastScoreSequence&&state.LastScoreAmount!=0
            ?Layout.ScoreMotionFor(state.LastScoreAmount):null;
        var layout=Layout;
        if(layout.PublishSerial!=_paintSerial)
        {
            _paintSerial=layout.PublishSerial;
            _backgrounds.Clear();_borders.Clear();_transparentStates.Clear();
        }
        // Which layers this pass really changed, so a score motion is aimed at the score that was
        // printed and not at every plate in the layout.
        _valueChanged.Clear();
        foreach(var item in layout.Elements)
        {
            if(!_visuals.TryGetValue(item.Id,out var visual))continue;
            var visibility=item.Visible?Visibility.Visible:Visibility.Collapsed;
            if(visual.Host.Visibility!=visibility)visual.Host.Visibility=visibility;
            var scoreOwned=_scoreAnimatedIds.Contains(item.Id);
            if(!scoreOwned&&!_swapAnimatedIds.Contains(item.Id)&&item.Animation!=ScorebugAnimation.Pulse&&item.MotionAnimation is not { UseOnValueChange:false }&&Math.Abs(visual.Host.Opacity-item.Opacity)>0.0001)visual.Host.Opacity=item.Opacity;
            if(visual.Host is Border hostBorder)
            {
                // Only touch the brush when the design or the palette changed; rebuilding brushes
                // every tick made the output stutter.
                var resolved=ScorebugRender.BackgroundSignature(item,state);
                if(!_backgrounds.TryGetValue(item.Id,out var applied)||applied!=resolved||_transparentStates.GetValueOrDefault(item.Id)!=item.TransparentBackground)
                {
                    hostBorder.Background=ScorebugRender.HostBackground(item,state);
                    _backgrounds[item.Id]=resolved;
                    _transparentStates[item.Id]=item.TransparentBackground;
                }
                // An outline is part of the artwork, so the audience sees exactly what the studio
                // designed; shape borders are drawn by the shape itself, its host stays clear.
                if(item.Kind!=ScorebugElementKind.Shape)
                {
                    var thickness=Math.Max(0,item.BorderThickness);
                    // The outline has its own opacity, so its signature includes it and the brush is
                    // built through the same paint path as everything else.
                    var resolvedBorder=$"{ScorebugRender.ResolveBorder(item,state)}|{item.BorderOpacity:0.###}";
                    if(!_borders.TryGetValue(item.Id,out var appliedBorder)||appliedBorder!=resolvedBorder)
                    {
                        hostBorder.BorderBrush=ScorebugRender.HostBorder(item,state);
                        _borders[item.Id]=resolvedBorder;
                    }
                    if(Math.Abs(hostBorder.BorderThickness.Left-thickness)>0.01)hostBorder.BorderThickness=new Thickness(thickness);
                }
            }
            if(visual.Content is ScorebugTextBlock block)
            {
                var text=ScoreboardTemplates.Bind(item.Content,state,item.PeriodFormat,item.DownCaps,item.PlayClockColon,item.GameClockLeadingZero,item.ClockDecimals,item.RecordIncludesDivision,item.PlayClockLeadingZero,item.PeriodLowercase,item.TimecodeFormat,item.GameClockFinalStyle);
                block.ApplyStyle(item,state);
                if(replayPulse&&PrintsDownLine(item.Content))
                {
                    // New Series at 1st & 10 prints the same line, so the ordinary update had
                    // nothing to animate. Cancel any delay and run the crossing on purpose.
                    CancelPending(item.Id);
                    block.Replay(text,item.Transition,item.TransitionSeconds);
                    _shownText[item.Id]=text;
                }
                else ShowValue(item,block,text,scoreRule is not null&&IsScoreContent(item.Content));
            }
            else if(visual.Content is ScorebugIconView icon)
            {
                icon.Update();
            }
            else if(visual.Content is VideoSurface videoSurface)
            {
                // A video keeps its decoder and playhead; only its box, tag and chroma key change.
                videoSurface.SetElement(item);
            }
            else
            {
                ScorebugRender.ApplyToContent(visual.Content,item,state);
            }
            if(!scoreOwned&&!_swapAnimatedIds.Contains(item.Id))ApplyAnimation(item,visual.Host);
        }
        TryPlayScoreAnimation(state);
    }

    /// <summary>
    /// Plays a score celebration video in its own 16:9 box with a tag plate, not as a full-screen
    /// takeover. The same chroma shader used by video boxes and hand-overs reaches the decoded
    /// frames, so a green-screen celebration shows the scorebug underneath instead of a solid
    /// backdrop.
    /// </summary>
    bool TryPlayScoreVideo(ScoreVideo video, string? tag = null)
    {
        var path=(video.Path??"").Trim();
        if(path.Length==0||!System.IO.File.Exists(path))return false;
        var extension=System.IO.Path.GetExtension(path).ToLowerInvariant();
        if(extension is not (".mp4" or ".m4v" or ".wmv" or ".avi" or ".mov" or ".mkv" or ".webm"))return false;
        ClearScoreAnimation();
        var width=Math.Max(1,_canvas.Width);
        var height=Math.Max(1,_canvas.Height);
        // A celebration is a video box laid over the layout, not the whole frame. Size it from the
        // graphic's width and keep a true 16:9 picture, capped so it still fits a short layout.
        var boxWidth=Math.Min(width*0.46,height*0.64*16/9);
        var boxHeight=boxWidth*9/16;
        var player=new MediaPlayer{IsMuted=true,ScrubbingEnabled=false};
        // Keep the celebration clip's own shape. The 16:9 box letterboxes a differently shaped
        // clip over its black frame instead of stretching or cropping it.
        var drawing=new VideoDrawing{Player=player,Rect=new Rect(0,0,16,9)};
        var brush=new DrawingBrush(drawing){Stretch=Stretch.Uniform};
        void FitVideo(){var videoWidth=player.NaturalVideoWidth;var videoHeight=player.NaturalVideoHeight;if(videoWidth>0&&videoHeight>0)drawing.Rect=new Rect(0,0,videoWidth,videoHeight);}
        FitVideo();
        player.MediaOpened+=(_,_)=>FitVideo();
        var picture=new Rectangle{Width=boxWidth,Height=boxHeight,Fill=brush,IsHitTestVisible=false};
        var keyedPicture=ChromaKeyStack.Wrap(picture,ChromaKeySpec.NormalizeAll(
            video.ChromaKeys,video.ChromaKeyColor,video.ChromaKeyTolerance));
        var box=new Grid{Width=boxWidth,Height=boxHeight,ClipToBounds=true,IsHitTestVisible=false};
        box.Children.Add(keyedPicture);
        if(!string.IsNullOrWhiteSpace(tag))
        {
            var plate=new Border
            {
                Background=new SolidColorBrush(Color.FromArgb(0xCC,0,0,0)),
                CornerRadius=new CornerRadius(0,0,6,6),
                Padding=new Thickness(10,3,10,3),
                HorizontalAlignment=HorizontalAlignment.Left,
                VerticalAlignment=VerticalAlignment.Bottom,
                Child=new TextBlock{Text=tag,FontSize=Math.Max(12,boxHeight*0.07),FontWeight=FontWeights.Bold,Foreground=Brushes.White}
            };
            box.Children.Add(plate);
        }
        var framed=new Border
        {
            Width=boxWidth,Height=boxHeight,Background=Brushes.Black,
            BorderBrush=new SolidColorBrush(Color.FromArgb(0xCC,0xFF,0xFF,0xFF)),BorderThickness=new Thickness(2),
            CornerRadius=new CornerRadius(8),ClipToBounds=true,
            HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,
            Child=box
        };
        var overlay=new Grid{Width=width,Height=height,IsHitTestVisible=false};
        overlay.Children.Add(framed);
        Panel.SetZIndex(overlay,12000);
        _canvas.Children.Add(overlay);
        _scoreVideoPlayer=player;
        _scoreVideoOverlay=overlay;
        var guard=new DispatcherTimer{Interval=TimeSpan.FromSeconds(30)};
        _scoreVideoTimer=guard;
        void Finish()
        {
            if(ReferenceEquals(_scoreVideoOverlay,overlay))ClearScoreAnimation();
        }
        guard.Tick+=(_,_)=>{
            guard.Stop();
            if(ReferenceEquals(_scoreVideoTimer,guard))Finish();
        };
        guard.Start();
        player.MediaOpened+=(_,_)=>{
            if(!ReferenceEquals(_scoreVideoPlayer,player))return;
            // A clip that opens successfully should run to its own end; the timer is only the
            // fallback for a decoder that opens but never reports the end of the file.
            if(player.NaturalDuration.HasTimeSpan)
            {
                var seconds=player.NaturalDuration.TimeSpan.TotalSeconds;
                if(seconds>0)guard.Interval=TimeSpan.FromSeconds(Math.Clamp(seconds+0.75,1,65));
            }
            try{player.Play();}catch{Finish();}
        };
        player.MediaEnded+=(_,_)=>Finish();
        player.MediaFailed+=(_,_)=>Finish();
        try{player.Open(new Uri(path));}catch{Finish();return false;}
        return true;
    }

    /// <summary>
    /// Plays the celebration assigned to the exact signed score change, for any sport. A +6 entry
    /// works for either team and a -6 entry handles a correction; the sequence, not the score
    /// itself, is the trigger, so a clock tick never replays a celebration. The old fixed
    /// touchdown/field-goal fields remain a fallback for layouts saved before value rules existed.
    /// </summary>
    /// <summary>The name of the score motion this view last started, or empty. Read by the smoke
    /// suite so a check can prove which rule a score press played instead of guessing.</summary>
    public string LastScoreMotionName { get; private set; } = "";

    void TryPlayScoreAnimation(GameState state)
    {
        var sequence=state.LastScoreSequence;
        if(sequence<=_lastScoreSequence){_lastScoreSequence=sequence;return;}
        _lastScoreSequence=sequence;
        // SetScore deliberately leaves the amount at zero (it is a correction, not a score press).
        if(state.LastScoreAmount==0)return;
        var amount=state.LastScoreAmount;
        // A score change plays a motion, never a video. A layout's own score animations answer
        // every value; the fixed football celebrations remain as an animation fallback for older
        // layouts that were saved before per-value rules existed.
        // A per-value rule is a layer motion: the score that changed moves, nothing else. The old
        // football celebrations were authored as whole-graphic takes, so they still play on the
        // canvas.
        var fromRule=false;
        MotionClip? clip=Layout.ScoreAnimationForAmount(amount);
        // A value that was not set up on its own plays the layout's default motion, so a +2 or a
        // correction still animates when only +3 and +6 were designed.
        if(clip is null&&Layout.DefaultScoreAnimation is { IsEmpty:false } fallback)clip=fallback;
        if(clip is not null)fromRule=true;
        if(clip is null&&string.Equals(state.SportId,"football",StringComparison.OrdinalIgnoreCase)&&amount>0)
        {
            if(amount is 6 or 7 or 8) clip=Layout.TouchdownAnimation;
            else if(amount==3) clip=Layout.FieldGoalAnimation;
        }
                if(clip is null||clip.IsEmpty)return;
        // The layer the operator aimed this motion at, or empty for the automatic choice. A rule
        // with a target moves that layer only; every other layer stays exactly where it is.
        var targetId=Layout.ScoreMotionTargetFor(amount);
        var targetElement=targetId.Length==0?null:Layout.Elements.FirstOrDefault(item=>
            string.Equals(item.Id,targetId,StringComparison.OrdinalIgnoreCase));
        // A target that prints only one side's score belongs to that side. A press on the other
        // side leaves both scores still instead of borrowing the other side's motion.
        bool? targetSide=null;
        if(targetElement is not null&&ScorebugLayout.IsScoreContent(targetElement.Content))
        {
            var printsHome=ScorebugLayout.PrintsScoreSide(targetElement.Content,true);
            var printsAway=ScorebugLayout.PrintsScoreSide(targetElement.Content,false);
            if(printsHome!=printsAway)targetSide=printsHome;
        }
        if(targetSide is { } aimedSide&&aimedSide!=state.LastScoreHome){ClearScoreAnimation();return;}
        LastScoreMotionName=clip.Name??"";
        // A score event has its own name, so it uses the clip's normal take. Triggered takes remain
        // available for per-value flourishes, but they cannot accidentally replace the event clip.
        var phase=clip.Phases.FirstOrDefault(candidate=>candidate.Enabled&&!candidate.IsEmpty&&!candidate.IsTriggered)
            ??clip.Phases.FirstOrDefault(candidate=>candidate.Enabled&&!candidate.IsEmpty);
        if(phase is null)return;
        // The row's own time wins over the clip's score-speed table: a +6 can finish twice as fast
        // as a +3 at the same authored length, and a minus can have its own timing.
        var speed=clip.SpeedForScore(amount,phase.Seconds,fromRule?Layout.ScoreAnimationSecondsFor(amount):null);
        ClearScoreAnimation();
        var steps=new List<(string Id,Action Play,Action? Hold)>();
        // A preset clip carries plain keys with no piece id. They belong on the layer whose value
        // changed, never on the canvas: the canvas-scoped keys are the ones that faded the whole
        // layout out and back in.
        var targets=ScoreTargets();
        if(targetId.Length>0)
        {
            var aimed=ScoreTargetsFor(targetId);
            if(aimed.Count>0)targets=aimed;
        }
        // A score clip never moves the other side's score layer, even when both live in the same
        // group. An explicit target picks the side; otherwise the side that scored does.
        var allowedSide=targetSide??state.LastScoreHome;
        targets.RemoveWhere(id=>
        {
            var element=Layout.Elements.FirstOrDefault(item=>string.Equals(item.Id,id,StringComparison.OrdinalIgnoreCase));
            if(element is null||!ScorebugLayout.IsScoreContent(element.Content))return false;
            var printsHome=ScorebugLayout.PrintsScoreSide(element.Content,true);
            var printsAway=ScorebugLayout.PrintsScoreSide(element.Content,false);
            if(printsHome&&printsAway)return false;
            return allowedSide?!printsHome:!printsAway;
        });
        // A motion aimed at one layer never runs on the canvas, or the whole graphic would move
        // with it and the target would read as "the default" again.
        var canvasPhase=fromRule||targetId.Length>0?null:ScoreCanvasPhase(phase);
        if(canvasPhase is not null)
        {
            _scoreCanvasAnimated=true;
            MotionPlayback.PlayPhaseRootOnly(_canvas,canvasPhase,1,speed:speed);
        }
        foreach(var item in Layout.Elements)
        {
            if(!item.Visible||!_visuals.TryGetValue(item.Id,out var visual))continue;
            // A target that was chosen in the studio owns the motion: the other layers keep still.
            if(targetId.Length>0&&!targets.Contains(item.Id))continue;
            var itemPhase=ScoreItemPhase(phase,item.Id,includePlain:targets.Contains(item.Id));
            if(itemPhase is null)continue;
            // The celebration takes over the host and can cancel a value transition before its
            // completion callback runs. Land the newest value now so the block is not left stuck
            // mid-transition, which used to stop every later score from printing.
            if(visual.Content is ScorebugTextBlock settling)settling.Settle();
            var host=visual.Host;var id=item.Id;var opacity=Math.Clamp(item.Opacity,0,1);
            // A score clip's pixel keys were authored on a full frame. The layer is smaller, so the
            // same 24px wheel reads as a twitch on it; scale the motion to the layer's own height.
            var space=Math.Clamp(Math.Max(item.Height,item.Width*0.5)/64,1,6);
            _scoreAnimated.Add((item,host));
            _scoreAnimatedIds.Add(id);
            steps.Add((id,()=>MotionPlayback.PlayPhase(host,itemPhase,opacity,speed:speed,pieceId:id,space:space),()=>MotionPlayback.HoldAt(host,itemPhase,opacity,id,space:space)));
        }
        Canvas? overlay=null;
        var pieces=clip.PiecesForTrigger(state.LastScoreAmount,state.LastScoreHome);
        if(pieces.Count>0)
        {
            overlay=new Canvas{Width=Math.Max(1,_canvas.Width),Height=Math.Max(1,_canvas.Height),IsHitTestVisible=false};
            Panel.SetZIndex(overlay,11000);
            foreach(var piece in pieces)
            {
                var host=BuildTemporaryPiece(piece);
                overlay.Children.Add(host);
                var piecePhase=ScoreItemPhase(phase,piece.Id);
                if(piecePhase is null)continue;
                var pieceId=piece.Id;var opacity=Math.Clamp(piece.Opacity,0,1);
                steps.Add((pieceId,()=>MotionPlayback.PlayPhase(host,piecePhase,opacity,speed:speed,pieceId:pieceId),()=>MotionPlayback.HoldAt(host,piecePhase,opacity,pieceId)));
            }
            // The overlay lives inside the animated canvas so a whole-graphic scale, spin or slide
            // carries the temporary card with it instead of leaving it behind.
            _canvas.Children.Add(overlay);
            _scorePieces=overlay;
        }
        if(canvasPhase is null&&steps.Count==0&&overlay is null)return;
        if(steps.Count>0)PlayStaggered(steps,phase.Seconds,clip,speed);
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(Math.Max(0.05,(phase.Seconds+StaggerFor(steps,clip))/speed))};
        _scoreTimer=timer;
        timer.Tick+=(_,_)=>{timer.Stop();if(ReferenceEquals(_scoreTimer,timer))ClearScoreAnimation();};
        timer.Start();
    }

    /// <summary>
    /// Whole-graphic motion belongs on the canvas once. Its background color paints the layout
    /// backdrop, not every item plate. Text and border colors stay item-scoped and are applied
    /// by <see cref="ScoreItemPhase"/> instead.
    /// </summary>
    static MotionPhase? ScoreCanvasPhase(MotionPhase phase)
    {
        var tracks=phase.Tracks
            .Where(track=>string.IsNullOrWhiteSpace(track.PieceId)&&IsCanvasMotion(track.Target))
            .ToList();
        var colors=phase.Colors
            .Where(track=>string.IsNullOrWhiteSpace(track.PieceId)&&track.Role==MotionColorRole.Background)
            .ToList();
        return tracks.Count==0&&colors.Count==0
            ? null
            : new MotionPhase(phase.Name,phase.Seconds){Tracks=tracks,Colors=colors,Enabled=true};
    }

    /// <summary>
    /// The keys a single item or temporary piece follows: whole-graphic keys that need to reach
    /// descendant content, plus keys authored for that piece. Whole-graphic motion is deliberately
    /// absent because it already runs on the canvas.
    /// </summary>
    static MotionPhase? ScoreItemPhase(MotionPhase phase,string pieceId,bool includePlain=false)
    {
        var tracks=phase.Tracks
            .Where(track=>string.Equals(track.PieceId,pieceId,StringComparison.OrdinalIgnoreCase)
                ||(includePlain&&string.IsNullOrWhiteSpace(track.PieceId))
                ||(string.IsNullOrWhiteSpace(track.PieceId)&&IsItemContent(track.Target)))
            .ToList();
        var colors=phase.Colors
            .Where(track=>string.Equals(track.PieceId,pieceId,StringComparison.OrdinalIgnoreCase)
                ||(string.IsNullOrWhiteSpace(track.PieceId)&&track.Role!=MotionColorRole.Background))
            .ToList();
        return tracks.Count==0&&colors.Count==0
            ? null
            : new MotionPhase(phase.Name,phase.Seconds){Tracks=tracks,Colors=colors,Enabled=true};
    }

    static bool IsCanvasMotion(MotionTarget target)=>target is
        MotionTarget.X or MotionTarget.Y or MotionTarget.Scale or MotionTarget.ScaleX or MotionTarget.ScaleY
        or MotionTarget.Rotate or MotionTarget.Opacity or MotionTarget.Blur or MotionTarget.SkewX or MotionTarget.SkewY
        or MotionTarget.Width or MotionTarget.Height;

    static bool IsItemContent(MotionTarget target)=>target is
        MotionTarget.TextOpacity or MotionTarget.BackgroundOpacity or MotionTarget.BorderOpacity
        or MotionTarget.FontSize or MotionTarget.BorderThickness;

    /// <summary>
    /// The layers a score motion runs on: the score that was just printed. If the painted values do
    /// not name a score, every visible score layer is used, and only after that the layers that
    /// changed at all.
    /// </summary>
    HashSet<string> ScoreTargets()
    {
        var ids=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var id in _valueChanged)
        {
            var element=Layout.Elements.FirstOrDefault(item=>string.Equals(item.Id,id,StringComparison.OrdinalIgnoreCase));
            if(element is not null&&IsScoreContent(element.Content))ids.Add(id);
        }
        if(ids.Count==0)
            foreach(var element in Layout.Elements.Where(item=>item.Visible&&IsScoreContent(item.Content)))
                ids.Add(element.Id);
        if(ids.Count==0)
            foreach(var id in _valueChanged)ids.Add(id);
        return ids;
    }

    /// <summary>
    /// The layers a chosen target covers: the element itself and every element in its groups, so a
    /// plate and its labels move together. Empty when the target is gone from the layout.
    /// </summary>
    HashSet<string> ScoreTargetsFor(string targetId)
    {
        var ids=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var chosen=Layout.Elements.FirstOrDefault(item=>
            string.Equals(item.Id,targetId,StringComparison.OrdinalIgnoreCase));
        if(chosen is null)return ids;
        ids.Add(chosen.Id);
        var groups=chosen.AllGroups.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(groups.Count>0)
            foreach(var item in Layout.Elements)
                if(item.AllGroups.Any(groups.Contains))ids.Add(item.Id);
        return ids;
    }

    static bool IsScoreContent(string? content)
    {
        var text=content??"";
        return text.Contains("{{HOME_SCORE}}",StringComparison.OrdinalIgnoreCase)
            ||text.Contains("{{AWAY_SCORE}}",StringComparison.OrdinalIgnoreCase);
    }

    void ClearScoreAnimation()
    {
        _scoreVideoTimer?.Stop();
        _scoreVideoTimer=null;
        if(_scoreVideoPlayer is { } videoPlayer)
        {
            _scoreVideoPlayer=null;
            try{videoPlayer.Stop();videoPlayer.Close();}catch{}
        }
        if(_scoreVideoOverlay is not null)
        {
            _canvas.Children.Remove(_scoreVideoOverlay);
            _scoreVideoOverlay=null;
        }
        _scoreTimer?.Stop();
        _scoreTimer=null;
        if(_scorePieces is not null)
        {
            foreach(var host in _scorePieces.Children.OfType<FrameworkElement>())
            {
                MotionPlayback.Stop(host);
            }
            _canvas.Children.Remove(_scorePieces);
            _scorePieces=null;
        }
        if(_scoreCanvasAnimated)
        {
            MotionPlayback.StopRootOnly(_canvas);
            _canvas.BeginAnimation(UIElement.OpacityProperty,null);
            _canvas.Opacity=1;
            _canvas.RenderTransform=Transform.Identity;
            _canvas.RenderTransformOrigin=new Point(0.5,0.5);
            _canvas.Effect=null;
            if(double.IsFinite(_stage.Width)&&_stage.Width>0)_canvas.Width=_stage.Width;
            if(double.IsFinite(_stage.Height)&&_stage.Height>0)_canvas.Height=_stage.Height;
            _scoreCanvasAnimated=false;
        }
        foreach(var (item,host) in _scoreAnimated)
        {
            MotionPlayback.Stop(host);
            // The celebration may have cancelled a value change on this item; settle it before
            // the next paint so the score keeps updating after the animation ends.
            if(_visuals.TryGetValue(item.Id,out var visual)&&visual.Content is ScorebugTextBlock settling)settling.Settle();
            _animations.Remove(item.Id);
            if(!_disposed)ApplyAnimation(item,host);
        }
        _scoreAnimated.Clear();
        _scoreAnimatedIds.Clear();
    }

    /// <summary>
    /// Prints a value, or holds it for the show's switch delay first. While a value waits, newer
    /// values replace the queued one, so the graphic always lands on the newest value in one step
    /// rather than replaying a burst of stale numbers.
    /// </summary>
    void ShowValue(ScorebugElement item,ScorebugTextBlock block,string text,bool plain=false)
    {
        // Recorded before any switch delay: the score that is about to print is the layer a score
        // motion belongs on, even when the number itself arrives a moment later.
        if(!string.Equals(text,_shownText.GetValueOrDefault(item.Id,""),StringComparison.Ordinal))
            _valueChanged.Add(item.Id);
        var delay=DisplayTiming.ValueSwitchDelay;
        if(_flushDelay||delay<=0||!double.IsFinite(delay))
        {
            CancelPending(item.Id);
            // A score rule prints the number with no transition of its own. The rule's motion is
            // the animation for this change, so the two never run on top of each other.
            if(plain)block.UpdateText(text,ScorebugTransition.Cut,0);
            else block.UpdateText(text,item.Transition,item.TransitionSeconds);
            _shownText[item.Id]=text;
            return;
        }
        var shown=_shownText.GetValueOrDefault(item.Id,"");
        if(text==shown){CancelPending(item.Id);return;}
        if(_pendingText.TryGetValue(item.Id,out var pending))
        {
            // Already waiting: keep the newest target, leave the timer alone.
            _pendingText[item.Id]=(text,pending.Timer);
            return;
        }
        var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(Math.Clamp(delay,0.05,10))};
        timer.Tick+=(_,_)=>{
            timer.Stop();
            var latest=_pendingText.TryGetValue(item.Id,out var queued)?queued.Target:text;
            _pendingText.Remove(item.Id);
            if(plain)block.UpdateText(latest,ScorebugTransition.Cut,0);
            else block.UpdateText(latest,item.Transition,item.TransitionSeconds);
            _shownText[item.Id]=latest;
        };
        _pendingText[item.Id]=(text,timer);
        timer.Start();
    }

    void CancelPending(string id)
    {
        if(_pendingText.Remove(id,out var pending))pending.Timer.Stop();
    }

    public void Dispose()
    {
        if(_disposed)return;
        _disposed=true;
        ClearValuePieces();
        ClearScoreAnimation();
        _wallClock.Stop();
        _timelineClock.Stop();
        foreach(var (id,_) in _pendingText.ToArray()) CancelPending(id);
        RemoveLiveMixView();
        _catalog.Changed-=Rebuild;
        if(_automation is not null)_automation.Changed-=Rebuild;
        if(_playback is not null)_playback.Changed-=UpdateMasterOrder;
        RosterStore.Changed-=UpdateValues;
        _engine.Changed-=UpdateEngineValues;
        _engine.FractionsChanged-=UpdateFractionValues;
        foreach(var visual in _visuals.Values)
            if(visual.Content is ScorebugLayoutFeed feed)feed.Dispose();
        foreach(var surface in _videoSurfaces.Values) surface.Dispose();
        _videoSurfaces.Clear();
        RemoveAllMasterLayers();
        _masterHost.Children.Clear();
        _onAirImage.Source = null;
        _onAirImagePath = "";
        _imageHost.Visibility = Visibility.Collapsed;
        _imageHost.Children.Clear();
        foreach(var page in _htmlSurfaces.Values) page.Dispose();
        _htmlSurfaces.Clear();
        ReleasePreparedTransition();
    }
}
