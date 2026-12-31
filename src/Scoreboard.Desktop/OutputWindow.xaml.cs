using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using Scoreboard.Core;
namespace Scoreboard.Desktop;
public partial class OutputWindow : Window
{
    readonly GameEngine _engine;
    readonly ScorebugCatalog _catalog;
    GameState _displayState;
    readonly ScorebugCanvasView _scorebugView;
    // Which display this window is the audience output for. Only that display's published layout
    // is ever drawn here, so two screens can be on air with completely different designs.
    readonly string _displayId;
    readonly AnnotationBoard _annotationBoard;
    readonly MediaPlayback? _playback;
    readonly VenueStore? _venue;
    readonly string? _channelId;
    readonly VenueCanvasPresenter _canvasPresenter;
    string _broadcastTheme;
    // Annotation tools live above the graphic, so a pen stroke never edits or moves the layout.
    // Camera Switch can send one camera straight to this display. The picture sits above the
    // published layout and below the annotation ink, and follows that camera's capture feed.
    readonly Image _routedCamera = new() { Stretch = Stretch.UniformToFill, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    (CameraFeed? Feed, Action<BitmapSource>? Handler) _routedFeed;
    int _routedCameraIndex = -1;
    Grid? _annotationLayer;
    InkCanvas? _ink;
    // The ink sits in the scorebug's design space inside its own uniform Viewbox, so it lines up
    // with the artwork instead of filling the whole window and spilling into the letterbox bars.
    Viewbox? _annotationViewbox;
    Grid? _annotationSurface;
    Border? _annotationToolbar;
    Border? _annotationColorSwatch;
    Border? _annotationShadowSwatch;
    Button? _annotationShadowButton;
    TextBox? _annotationShadowSizeBox;
    bool _settingAnnotationShadowSize;
    TextBox? _annotationWidthBox;
    ComboBox? _annotationFadePicker;
    Button? _penToolButton, _highlighterToolButton, _lineToolButton, _rectangleToolButton, _ellipseToolButton, _eraserToolButton;
    Button? _diamondToolButton, _zoneToolButton, _spotToolButton, _arrowEndButton;
    // Filled area marks cannot be a Stroke (a stroke is one color along a line), so they live on a
    // canvas of their own under the ink and are shared through the same board as the strokes.
    Canvas? _zoneCanvas;
    // The ink and the area marks fade together, so the opacity animation runs on this host.
    Grid? _inkHost;
    // Frame-anchored drawings saved beside a clip or replay are drawn over the output picture.
    Grid? _clipAnnotationLayer;
    Viewbox? _clipAnnotationViewbox;
    ClipAnnotationHost? _clipAnnotationHost;
    DispatcherTimer? _clipAnnotationTimer;
    int _clipAnnotationFrame = -1;
    DispatcherTimer? _annotationFadeTimer;
    // Layout dimensions only change when the catalog or published layout changes. Reading the
    // published composite on every clock tick allocated a new composite layout once a second.
    bool _layoutDirty = true;
    // The pixel size the window was last fitted to. A canvas or display size change while the
    // audience window is open refits it to the new pixel size, more or fewer pixels.
    int _rasterWidth, _rasterHeight;
    string _backgroundKey = "";
    bool _annotationEffectsAttached;
    bool _highlighter;
    bool _eraser;
    // The arrow-end toggle is a setting, not a tool: it stays on across brush changes and adds a
    // head to whatever the operator draws next.
    bool _arrowEnds;
    bool _drawingZone;
    bool _lastWasZone;
    Point _zoneStart;
    AnnotationToolMode _annotationMode = AnnotationToolMode.Freehand;
    Color _annotationColor = Color.FromRgb(255, 230, 0);
    double _annotationWidth = 3;
    bool _annotationFading;
    bool _settingAnnotationWidth;
    bool _settingAnnotationFade;
    bool _drawingStroke;
    Stroke? _activeStroke;
    Point _shapeStart;
    Point _lastAnnotationPoint;
    const double AnnotationFadeMilliseconds = AnnotationBoard.ClearFadeMilliseconds;

    enum AnnotationToolMode { Freehand, Line, Arrow, Rectangle, Ellipse, Diamond, Wedge, Spot }

    /// <summary>True while the picked tool fills an area instead of drawing a line.</summary>
    bool IsAreaTool => _annotationMode is AnnotationToolMode.Wedge or AnnotationToolMode.Spot;
    public OutputWindow(GameEngine engine, ScorebugCatalog catalog,string broadcastTheme="Dark",MediaPlayback? playback=null,string? displayId=null, AutomationRuntime? automation=null, bool annotations=false, AnnotationBoard? annotationBoard=null, VenueStore? venue=null, string? channelId=null)
    {
        InitializeComponent(); _broadcastTheme=broadcastTheme; _engine = engine; _catalog=catalog; _playback = playback; _displayState=engine.CloneState();
        _displayId=(catalog.FindDisplay(displayId)??catalog.Displays[0]).Id;
        _venue = venue;
        _channelId = string.IsNullOrWhiteSpace(channelId) ? null : channelId.Trim();
        var saved = PreferencesStore.Load();
        PenShadowSettings.Apply(saved);
        _annotationWidth = Math.Clamp(double.IsFinite(saved.AnnotationWidth) ? saved.AnnotationWidth : 3, 1, 24);
        _annotationBoard = annotationBoard ?? new AnnotationBoard(AnnotationHoldFromSeconds(saved.AnnotationFadeSeconds));
        Title = $"ScorePlus — {DisplayName} Audience Output";
        // The audience only ever sees the layout that was published, never the one being designed.
        _scorebugView=new ScorebugCanvasView(catalog,engine,()=>_displayState,playback,muteVideo:false,layoutProvider:()=>_catalog.PublishedCompositeOf(_displayId),displayId:_displayId,automation:automation);
        // The venue canvas wraps the live view so rotation, pixel aspect, size, tiles and mapping
        // reach the real output picture; with no canvas it is plain pass-through.
        var canvas = ResolveVenueCanvas();
        _canvasPresenter = new VenueCanvasPresenter(_scorebugView, () =>
        {
            var layout = _scorebugView.Layout;
            return new Size(Math.Max(1, layout.Width), Math.Max(1, layout.Height));
        }, canvas is null ? null : VenueCanvasRules.Geometry(canvas));
        ScorebugHost.Children.Add(_canvasPresenter);
        if (_venue is not null) _venue.Saved += VenueCanvasChanged;
        _engine.Changed+=Update; _catalog.Changed+=CatalogChanged; Update();
        BuildRoutedCameraLayer();
        BuildClipAnnotationLayer();
        ApplyRoutedCamera();
        CameraRouting.Changed += ApplyRoutedCamera;
        if (_playback is not null) _playback.Changed += PlaybackChanged;
        PreviewSync.Changed += SharedPreviewChanged;
        PenShadowSettings.Changed += PenShadowChanged;
        Closed += (_, _) =>
        {
            CameraRouting.Changed -= ApplyRoutedCamera;
            if (_playback is not null) _playback.Changed -= PlaybackChanged;
            PreviewSync.Changed -= SharedPreviewChanged;
            if (_venue is not null) _venue.Saved -= VenueCanvasChanged;
            _canvasPresenter.Dispose();
            _clipAnnotationTimer?.Stop();
            _catalog.Changed -= CatalogChanged;
            _engine.Changed -= Update;
            DetachRoutedCamera();
        };
        BuildAnnotationLayer();
        if(annotations)OpenAnnotationTools();
    }

    /// <summary>The enabled venue canvas that shapes this output, if any.</summary>
    VenueCanvas? ResolveVenueCanvas()
    {
        if (_venue is null) return null;
        return !string.IsNullOrWhiteSpace(_channelId)
            ? VenueCanvasRules.CanvasForChannel(_venue.State, _channelId)
            : VenueCanvasRules.CanvasForDisplay(_venue.State, _displayId);
    }

    /// <summary>Re-reads the venue canvas and applies its geometry to the output picture.</summary>
    public void ApplyVenueCanvas()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(ApplyVenueCanvas)); return; }
        var canvas = ResolveVenueCanvas();
        _canvasPresenter.SetGeometry(canvas is null ? null : VenueCanvasRules.Geometry(canvas));
        if (IsLoaded && RasterSizeChanged()) FitToDisplayRaster(force: true);
    }

    void VenueCanvasChanged() => ApplyVenueCanvas();

    /// <summary>The real pixel raster this window fits: the canvas output when a canvas is bound.</summary>
    (int Width, int Height) OutputRasterSize()
    {
        if (_canvasPresenter.HasCanvas)
            return (_canvasPresenter.OutputPixelWidth, _canvasPresenter.OutputPixelHeight);
        var display=_catalog.FindDisplay(_displayId);
        var layout=_catalog.PublishedCompositeOf(_displayId);
        return BroadcastStandards.FrameSize(display?.Broadcast,layout);
    }

    /// <summary>The display this window shows.</summary>
    public string DisplayId => _displayId;

    /// <summary>True while the pen/highlighter toolbar is available on this window.</summary>
    public bool AnnotationToolsOpen => _annotationToolbar?.Visibility == Visibility.Visible;

    /// <summary>Shows the annotation toolbar over the live audience picture.</summary>
    public void OpenAnnotationTools()
    {
        BuildAnnotationLayer();
        if (_annotationLayer is null) return;
        // The Telestrator is the audience window with the pen over it. Opening the pen must never
        // hide, minimise or replace that window: restore it if it was minimised or hidden, and
        // leave F11 fullscreen exactly as the operator set it.
        if (IsLoaded && !IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        _annotationBoard.Open();
        _annotationLayer.Visibility = Visibility.Visible;
        if (_annotationToolbar is not null) _annotationToolbar.Visibility = Visibility.Visible;
        SetPictureInset(true);
        SetAnnotationTool(highlighter: false);
        SyncAnnotationWidthBox();
        SyncAnnotationFadePicker();
        SyncAnnotationShadowControls();
        ApplyAnnotationShadow();
        UpdateAnnotationTitle();
    }

    /// <summary>
    /// Shows the same ink on an audience window without putting the drawing toolbar on the projector.
    /// MainWindow calls this for every other output on the display when the operator starts drawing.
    /// </summary>
    public void ShowAudienceInk()
    {
        BuildAnnotationLayer();
        if (_annotationLayer is null) return;
        _annotationLayer.Visibility = Visibility.Visible;
        if (_annotationToolbar is not null) _annotationToolbar.Visibility = Visibility.Collapsed;
        SetPictureInset(false);
        SyncAnnotationEffects();
        UpdateAnnotationTitle();
    }

    /// <summary>Insets the display box while the drawing tools are open so the picture sits smaller above the bigger bar.</summary>
    void SetPictureInset(bool toolsOpen) =>
        PictureHost.Margin = toolsOpen ? new Thickness(18, 14, 18, 10) : new Thickness(0);

    public void CloseAnnotationTools()
    {
        FinishLiveStroke();
        if (_annotationBoard.IsOpen || _annotationBoard.HasMarks) _annotationBoard.Dismiss();
        if (_annotationLayer?.Visibility == Visibility.Visible
            || _annotationToolbar?.Visibility == Visibility.Visible) HideAnnotationLayer();
    }

    void HideAnnotationLayer()
    {
        if (_annotationLayer is not null) _annotationLayer.Visibility = Visibility.Collapsed;
        if (_annotationToolbar is not null) _annotationToolbar.Visibility = Visibility.Collapsed;
        SetPictureInset(false);
        ClearAnnotationsImmediately();
        SyncAnnotationEffects();
        UpdateAnnotationTitle();
    }

    /// <summary>The pen width shown in the toolbar; also lets the checks verify typing a width.</summary>
    public double AnnotationWidth => _annotationWidth;

    /// <summary>The broadcast pen shadow shown in the toolbar; shared by every pen surface.</summary>
    public bool AnnotationShadowEnabled => PenShadowSettings.Enabled;
    public string AnnotationShadowColor => PenShadowSettings.Hex;
    public double AnnotationShadowSize => PenShadowSettings.Size;

    /// <summary>The design space the pen draws in; it follows the on-air layout.</summary>
    public Size AnnotationSurfaceSize => _annotationSurface is null
        ? Size.Empty
        : new Size(_annotationSurface.Width, _annotationSurface.Height);

    /// <summary>How long ink stays before the quick fade; zero means permanent.</summary>
    public TimeSpan AnnotationFadeDelay => _annotationBoard.Hold;

    /// <summary>Adds the routed-camera picture above the graphic; ink is added after it, on top.</summary>
    void BuildRoutedCameraLayer()
    {
        // Picture-only layers join PictureHost so they cover the artwork, never the toolbar row.
        Panel.SetZIndex(_routedCamera, 1);
        if (!PictureHost.Children.Contains(_routedCamera)) PictureHost.Children.Add(_routedCamera);
    }

    /// <summary>Builds the transparent layer that shows a saved clip's frame-anchored drawing.</summary>
    void BuildClipAnnotationLayer()
    {
        if (_clipAnnotationLayer is not null) return;
        _clipAnnotationHost = new ClipAnnotationHost
        {
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        _clipAnnotationViewbox = new Viewbox
        {
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false,
            Child = _clipAnnotationHost
        };
        _clipAnnotationLayer = new Grid { Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        _clipAnnotationLayer.Children.Add(_clipAnnotationViewbox);
        // The routed camera sits above the layout, the saved drawing above both, and live ink above that.
        Panel.SetZIndex(_clipAnnotationLayer, 2);
        PictureHost.Children.Add(_clipAnnotationLayer);
        // Polling is only needed while a saved clip drawing is actually on air. Starting this
        // 80 ms timer for every output made every window do 12.5 refreshes a second forever.
        _clipAnnotationTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        _clipAnnotationTimer.Tick += (_, _) => RefreshClipAnnotation();
        _layoutDirty = true;
        RefreshClipAnnotation();
    }

    void PlaybackChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(PlaybackChanged); return; }
        RefreshClipAnnotation();
    }

    void SharedPreviewChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(SharedPreviewChanged); return; }
        // Live Switch staging and takes do not change the audience layout; catalog.Changed handles
        // the actual publish, so only a main preview change needs this extra refresh.
        if (PreviewSync.LastChange == PreviewChange.Live) return;
        _layoutDirty = true;
        SyncLayoutSurfaces();
        RefreshClipAnnotation();
        Update();
        _scorebugView.Refresh();
    }

    /// <summary>Redraws the saved drawing for the current playback frame, or hides it when no clip has a drawing.</summary>
    void RefreshClipAnnotation()
    {
        if (_clipAnnotationLayer is null || _clipAnnotationHost is null) return;
        var document = _playback?.CurrentAnnotations;
        var clipPath = _playback?.AnnotationClipPath ?? "";
        var nowPath = _playback?.NowPlaying?.Path ?? "";
        var active = document is not null && _playback is not null
            && (string.IsNullOrWhiteSpace(clipPath)
                || string.Equals(clipPath, nowPath, StringComparison.OrdinalIgnoreCase));
        // An audience window only shows a saved drawing while the clip is on air; a preview surface
        // passes the staged cue through the same playback object and gets the same marks.
        if (document is not null && string.IsNullOrWhiteSpace(clipPath) && string.IsNullOrWhiteSpace(nowPath)) active = true;
        if (!active || document is null || _playback is null)
        {
            var changed = _clipAnnotationLayer.Visibility != Visibility.Collapsed
                || _clipAnnotationFrame != -1
                || _clipAnnotationHost.Document is not null;
            if (_clipAnnotationLayer.Visibility != Visibility.Collapsed)
                _clipAnnotationLayer.Visibility = Visibility.Collapsed;
            _clipAnnotationFrame = -1;
            _clipAnnotationHost.Document = null;
            if (changed || _clipAnnotationHost.NeedsRefresh) _clipAnnotationHost.Refresh();
            SetClipAnnotationTimer(false);
            return;
        }
        SyncLayoutSurfaces();
        SetClipAnnotationTimer(true);
        var rate = _playback.AnnotationFrameRate > 0 ? _playback.AnnotationFrameRate : 60;
        var seconds = _playback.LivePosition > 0.001 ? _playback.LivePosition : _playback.Position;
        if (!double.IsFinite(seconds) || seconds < 0) seconds = 0;
        var frame = Math.Max(0, (int)Math.Floor(seconds * rate + 0.0001));
        _clipAnnotationHost.Document = document;
        _clipAnnotationHost.Frame = frame;
        if (_clipAnnotationFrame != frame || _clipAnnotationLayer.Visibility != Visibility.Visible
            || _clipAnnotationHost.NeedsRefresh)
        {
            _clipAnnotationFrame = frame;
            _clipAnnotationLayer.Visibility = Visibility.Visible;
            _clipAnnotationHost.Refresh();
        }
    }

    void SetClipAnnotationTimer(bool running)
    {
        if (_clipAnnotationTimer is null) return;
        if (running)
        {
            if (!_clipAnnotationTimer.IsEnabled) _clipAnnotationTimer.Start();
        }
        else if (_clipAnnotationTimer.IsEnabled) _clipAnnotationTimer.Stop();
    }

    /// <summary>Keeps the live ink and saved drawings on the published design size.</summary>
    void SyncLayoutSurfaces()
    {
        if (!_layoutDirty) return;
        var layout = _scorebugView.Layout;
        var width = Math.Max(1, layout.Width);
        var height = Math.Max(1, layout.Height);
        if (_annotationSurface is not null
            && (Math.Abs(_annotationSurface.Width - width) >= 0.5
                || Math.Abs(_annotationSurface.Height - height) >= 0.5))
        {
            _annotationSurface.Width = width;
            _annotationSurface.Height = height;
            ApplyAnnotationDrawingAttributes();
        }
        if (_clipAnnotationHost is not null
            && (Math.Abs(_clipAnnotationHost.Width - width) >= 0.5
                || Math.Abs(_clipAnnotationHost.Height - height) >= 0.5))
        {
            _clipAnnotationHost.Width = width;
            _clipAnnotationHost.Height = height;
            _clipAnnotationHost.Refresh();
        }
        _layoutDirty = false;
    }

    /// <summary>
    /// Shows the camera the Camera Switch routed to this display, or returns to the published
    /// layout when the routing is cleared.
    /// </summary>
    void ApplyRoutedCamera()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(ApplyRoutedCamera); return; }
        var index = CameraRouting.CameraFor(_displayId);
        if (index == _routedCameraIndex) return;
        _routedCameraIndex = index ?? -1;
        DetachRoutedCamera();
        if (index is null)
        {
            _routedCamera.Source = null;
            _routedCamera.Visibility = Visibility.Collapsed;
            return;
        }
        var feed = CameraFeed.Get(index.Value);
        Action<BitmapSource> frame = source =>
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => _routedCamera.Source = source); return; }
            _routedCamera.Source = source;
        };
        feed.FrameReady += frame;
        try { feed.Start(); } catch { }
        _routedFeed = (feed, frame);
        if (feed.LastFrame is { } last) _routedCamera.Source = last;
        _routedCamera.Visibility = Visibility.Visible;
    }

    void DetachRoutedCamera()
    {
        if (_routedFeed.Handler is { } handler) _routedFeed.Feed?.FrameReady -= handler;
        _routedFeed = default;
    }

    void BuildAnnotationLayer()
    {
        if (_annotationLayer is not null) return;
        _annotationLayer = new Grid { Visibility = Visibility.Collapsed };
        // The ink is arranged in the scorebug's design space and stretched by a Viewbox of its own,
        // so a stroke lands on the graphic on every output however the window is shaped. A
        // window-sized canvas drew the pen in the black bars above the artwork on a tall monitor.
        _annotationSurface = new Grid { Width = 1280, Height = 720 };
        _annotationViewbox = new Viewbox { Stretch = Stretch.Uniform, Child = _annotationSurface };
        _annotationViewbox.SizeChanged += (_, _) => ApplyAnnotationDrawingAttributes();
        _annotationLayer.Children.Add(_annotationViewbox);
        // Pen and highlighter are drawn by this window rather than by InkCanvas's private dynamic
        // layer. The growing Stroke is added to the shared collection on mouse-down, so every
        // audience window sees each point immediately instead of waiting for mouse-up.
        _ink = new InkCanvas
        {
            Background = Brushes.Transparent,
            EditingMode = InkCanvasEditingMode.None,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        // The tinted zones sit under the ink, so a pen stroke always reads on top of a tint.
        _zoneCanvas = new Canvas { IsHitTestVisible = false };
        _inkHost = new Grid();
        _inkHost.Children.Add(_zoneCanvas);
        _inkHost.Children.Add(_ink);
        _annotationSurface.Children.Add(_inkHost);
        // Broadcast pen look: a crisp configurable shadow sits under the colored ink.
        ApplyAnnotationShadow();
        _annotationBoard.ZonesChanged += RenderZones;
        RenderZones();
        // The board owns the stroke collection, so every audience window for this display draws the
        // same ink instead of each window having its own invisible copy.
        _ink.Strokes = _annotationBoard.Strokes;
        _ink.StrokeCollected += (_, _) => RestartAnnotationHold();
        _ink.Strokes.StrokesChanged += (_, _) =>
        {
            // A stroke under the hand is not finished: its hold starts only on mouse-up.
            if (!_annotationFading && !_annotationBoard.IsDrawing) RestartAnnotationHold();
            SyncAnnotationEffects();
        };
        _ink.PreviewMouseDown += (_, _) => CancelAnnotationFade();
        _ink.PreviewStylusDown += (_, _) => CancelAnnotationFade();
        // handledEventsToo: InkCanvas still sees the pointer even with its own editing mode off, and
        // must not be able to swallow the press before the live stroke starts.
        _ink.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent,
            new MouseButtonEventHandler(Ink_PreviewMouseLeftButtonDown), handledEventsToo: true);
        _ink.AddHandler(UIElement.PreviewMouseMoveEvent,
            new MouseEventHandler(Ink_PreviewMouseMove), handledEventsToo: true);
        _ink.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent,
            new MouseButtonEventHandler(Ink_PreviewMouseLeftButtonUp), handledEventsToo: true);
        _ink.LostMouseCapture += (_, _) => FinishLiveStroke();
        _annotationBoard.HoldChanged += AnnotationBoard_HoldChanged;
        _annotationBoard.Dismissed += HideAnnotationLayer;
        _annotationBoard.StrokeStarted += CancelAnnotationFade;
        _annotationBoard.StrokeFinished += RestartAnnotationHold;
        _annotationBoard.ClearRequested += AnnotationBoard_ClearRequested;
        _annotationBoard.ClearCancelled += AnnotationBoard_ClearCancelled;
        _annotationBoard.Cleared += AnnotationBoard_Cleared;

        _annotationFadeTimer = new DispatcherTimer { Interval = _annotationBoard.Hold };
        _annotationFadeTimer.Tick += (_, _) => BeginAnnotationFade();

        var bar = new Border
        {
            // A fresh audience window has no toolbar until the operator asks for one. Without this,
            // its default Visible state made every output report AnnotationToolsOpen = true.
            Visibility = Visibility.Collapsed,
            Background = new SolidColorBrush(Color.FromArgb(232, 15, 24, 34)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(58, 69, 82)),
            BorderThickness = new Thickness(0, 2, 0, 0),
            CornerRadius = new CornerRadius(0),
            // A taller, roomier bar under the display so every tool is easy to see and press.
            Padding = new Thickness(12, 10, 12, 10),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            // The drawing tools live in their own row below the picture, so opening the pen never
            // covers any part of the audience display.
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0)
        };
        _annotationToolbar = bar;
        // A wrap panel keeps every tool reachable on a small window: the row folds onto a second
        // line instead of pushing the last tools off the edge.
        var panel = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        bar.Child = panel;
        bar.SizeChanged += (_, _) => panel.MaxWidth = Math.Max(320, bar.ActualWidth - 40);
        _penToolButton = ToolbarButton("Pen", (_, _) => SetAnnotationTool(highlighter: false), "Freehand pen");
        _highlighterToolButton = ToolbarButton("Highlighter", (_, _) => SetAnnotationTool(highlighter: true), "Wide see-through highlighter");
        _lineToolButton = ToolbarButton("Line", (_, _) => SetAnnotationShape(AnnotationToolMode.Line), "Straight line");
        _arrowEndButton = ToolbarButton("Arrow End", (_, _) => ToggleArrowEnds(), "Adds an arrowhead to every stroke, whatever brush is picked");
        _rectangleToolButton = ToolbarButton("Box", (_, _) => SetAnnotationShape(AnnotationToolMode.Rectangle), "Rectangle outline");
        _ellipseToolButton = ToolbarButton("Ellipse", (_, _) => SetAnnotationShape(AnnotationToolMode.Ellipse), "Ellipse outline");
        _diamondToolButton = ToolbarButton("Diamond", (_, _) => SetAnnotationShape(AnnotationToolMode.Diamond), "Diamond outline for marking a spot");
        _zoneToolButton = ToolbarButton("Zone", (_, _) => SetAnnotationArea(AnnotationZoneKind.Wedge), "Press one point and drag: a tinted cone with full-color ends");
        _spotToolButton = ToolbarButton("Spot", (_, _) => SetAnnotationArea(AnnotationZoneKind.Spot), "Press one point and drag: a tinted ring that marks a player");
        _eraserToolButton = ToolbarButton("Eraser", (_, _) => SetAnnotationEraser(), "Rub out a stroke");
        panel.Children.Add(_penToolButton);
        panel.Children.Add(_highlighterToolButton);
        panel.Children.Add(_lineToolButton);
        panel.Children.Add(_rectangleToolButton);
        panel.Children.Add(_ellipseToolButton);
        panel.Children.Add(_diamondToolButton);
        panel.Children.Add(_zoneToolButton);
        panel.Children.Add(_spotToolButton);
        panel.Children.Add(_eraserToolButton);
        panel.Children.Add(ToolbarSeparator());

        var color = ToolbarButton("Color", (_, _) => ChooseAnnotationColor());
        _annotationColorSwatch = new Border
        {
            Width = 18, Height = 18, CornerRadius = new CornerRadius(9),
            Background = new SolidColorBrush(_annotationColor),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 3, 0)
        };
        color.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { _annotationColorSwatch, new TextBlock { Text = "Color", VerticalAlignment = VerticalAlignment.Center } }
        };
        panel.Children.Add(color);
        // The arrowhead lives beside the color it draws with: it is a stroke setting, not a tool.
        panel.Children.Add(_arrowEndButton);
        panel.Children.Add(ToolbarButton("−", (_, _) => ChangeAnnotationWidth(-1)));
        _annotationWidthBox = new TextBox
        {
            Text = _annotationWidth.ToString("0.#", CultureInfo.InvariantCulture),
            Width = 60, MinWidth = 60, MaxWidth = 60, Height = 40,
            FontSize = 15, Padding = new Thickness(2, 0, 2, 0),
            Margin = new Thickness(3, 3, 3, 3), TextAlignment = TextAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.FromRgb(11, 17, 24)),
            Foreground = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(58, 69, 82)),
            ToolTip = "Pen width — type 1–24 or use − / +"
        };
        _annotationWidthBox.TextChanged += (_, _) =>
        {
            if (_settingAnnotationWidth) return;
            if (!double.TryParse(_annotationWidthBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var width)
                || width < 1 || width > 24) return;
            _annotationWidth = width;
            ApplyAnnotationDrawingAttributes();
            RefreshToolButtonSelection();
            SaveAnnotationPreferences();
        };
        _annotationWidthBox.LostFocus += (_, _) => CommitAnnotationWidth();
        _annotationWidthBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            CommitAnnotationWidth();
            e.Handled = true;
        };
        panel.Children.Add(_annotationWidthBox);
        panel.Children.Add(ToolbarButton("+", (_, _) => ChangeAnnotationWidth(1)));
        panel.Children.Add(ToolbarSeparator());
        // Broadcast pen shadow controls: on/off, color and size. Every pen surface follows
        // these settings, so the same look reaches the review desks and burn-in export.
        _annotationShadowButton = ToolbarButton(PenShadowSettings.Enabled ? "Shadow: On" : "Shadow: Off",
            (_, _) => ToggleAnnotationShadow(), "Broadcast shadow behind every pen mark (Shared by every pen surface)");
        panel.Children.Add(_annotationShadowButton);
        _annotationShadowSwatch = new Border
        {
            Width = 18, Height = 18, CornerRadius = new CornerRadius(9),
            Background = new SolidColorBrush(PenShadowSettings.Color),
            BorderBrush = new SolidColorBrush(Color.FromRgb(147, 160, 178)), BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 3, 0)
        };
        var shadowColor = ToolbarButton("Shadow Color", (_, _) => ChooseAnnotationShadowColor(),
            "Choose the shadow color behind every pen mark");
        shadowColor.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { _annotationShadowSwatch, new TextBlock { Text = "Shadow Color", VerticalAlignment = VerticalAlignment.Center } }
        };
        panel.Children.Add(shadowColor);
        panel.Children.Add(new TextBlock
        {
            Text = "Shadow size", Foreground = new SolidColorBrush(Color.FromRgb(147, 160, 178)),
            FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 4, 0)
        });
        _annotationShadowSizeBox = new TextBox
        {
            Text = PenShadowSettings.Size.ToString("0.#", CultureInfo.InvariantCulture),
            Width = 50, MinWidth = 50, MaxWidth = 50, Height = 40,
            FontSize = 15, Padding = new Thickness(2, 0, 2, 0),
            Margin = new Thickness(3, 3, 3, 3), TextAlignment = TextAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.FromRgb(11, 17, 24)),
            Foreground = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(58, 69, 82)),
            ToolTip = "Shadow size 0–10 (0 turns it off); follows every pen mark"
        };
        _annotationShadowSizeBox.TextChanged += (_, _) =>
        {
            if (_settingAnnotationShadowSize) return;
            if (!double.TryParse(_annotationShadowSizeBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var size)
                || size < 0 || size > 10) return;
            PenShadowSettings.Update(PenShadowSettings.Enabled, PenShadowSettings.Color, size);
            ApplyAnnotationShadow();
            SaveAnnotationPreferences();
        };
        _annotationShadowSizeBox.LostFocus += (_, _) => CommitAnnotationShadowSize();
        _annotationShadowSizeBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            CommitAnnotationShadowSize();
            e.Handled = true;
        };
        panel.Children.Add(_annotationShadowSizeBox);
        panel.Children.Add(ToolbarSeparator());
        panel.Children.Add(new TextBlock
        {
            Text = "Fade", Foreground = new SolidColorBrush(Color.FromRgb(147, 160, 178)),
            FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 4, 0)
        });
        _annotationFadePicker = new ComboBox
        {
            Width = 106, Height = 40, MinHeight = 40, FontSize = 13,
            Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(3, 3, 3, 3),
            VerticalContentAlignment = VerticalAlignment.Center,
            ItemsSource = new[] { "0.5 s", "1 s", "1.5 s", "2 s", "3 s", "5 s", "10 s", "Permanent" },
            SelectedItem = FadeLabel(_annotationBoard.Hold),
            ToolTip = "How long ink stays before it fades; Permanent keeps it until Clear"
        };
        _annotationFadePicker.SelectionChanged += (_, _) =>
        {
            if (_settingAnnotationFade || _annotationFadePicker.SelectedItem is not string label) return;
            var hold = label == "Permanent"
                ? TimeSpan.Zero
                : TimeSpan.FromSeconds(double.TryParse(label.Split(' ')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
                    ? seconds : 1);
            _annotationBoard.SetHold(hold);
            SaveAnnotationPreferences();
        };
        panel.Children.Add(_annotationFadePicker);
        panel.Children.Add(ToolbarSeparator());
        panel.Children.Add(ToolbarButton("Undo", (_, _) => UndoAnnotation()));
        // Clear is the button an operator reaches for in a hurry: red, bold and larger than the tools.
        var clearButton = ToolbarButton("Clear", (_, _) => ClearAnnotations(), "Clear all marks on every output");
        clearButton.MinWidth = 120;
        clearButton.MinHeight = 46;
        clearButton.FontSize = 16;
        clearButton.FontWeight = FontWeights.Bold;
        clearButton.Padding = new Thickness(20, 6, 20, 6);
        clearButton.Margin = new Thickness(8, 3, 3, 3);
        clearButton.Background = new SolidColorBrush(Color.FromRgb(0xB5, 0x2B, 0x32));
        clearButton.BorderBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x7A, 0x7A));
        clearButton.BorderThickness = new Thickness(2);
        clearButton.Foreground = Brushes.White;
        panel.Children.Add(clearButton);
        // No Done button: the draw tools close with Escape or the window's close box, which is the
        // usual way out of a full-screen overlay and keeps the bar clear of a stray click.

        RefreshToolButtonSelection();
        // The bar is row 1 of the window, below the picture (row 0, PictureHost).
        if (Content is Grid root)
        {
            Grid.SetRow(bar, 1);
            root.Children.Add(bar);
        }
        else
        {
            _annotationLayer.Children.Add(bar);
        }
        _layoutDirty = true;
        SyncLayoutSurfaces();
        SyncAnnotationEffects();
        // Live ink sits above the routed camera and any saved clip drawing, inside the picture only.
        Panel.SetZIndex(_annotationLayer, 3);
        PictureHost.Children.Add(_annotationLayer);
    }

    Button ToolbarButton(string text, RoutedEventHandler click, string? tip = null)
    {
        var button = new Button
        {
            ToolTip = tip,
            Content = text, FontSize = 15, FontWeight = FontWeights.SemiBold,
            MinWidth = 44, MinHeight = 44, Padding = new Thickness(14, 6, 14, 6),
            Margin = new Thickness(4, 3, 4, 3),
            Background = new SolidColorBrush(Color.FromRgb(25, 34, 46)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(58, 69, 82)),
            BorderThickness = new Thickness(1), Foreground = new SolidColorBrush(Color.FromRgb(226, 233, 242))
        };
        button.Click += click;
        return button;
    }

    /// <summary>Highlights the tool that will draw the next stroke, and dims the others.</summary>
    void RefreshToolButtonSelection()
    {
        void Set(Button? button, bool selected)
        {
            if (button is null) return;
            button.Background = new SolidColorBrush(selected
                ? Color.FromRgb(11, 107, 80)
                : Color.FromRgb(25, 34, 46));
            button.BorderBrush = new SolidColorBrush(selected
                ? Color.FromRgb(56, 215, 163)
                : Color.FromRgb(58, 69, 82));
            // Keep the border width and weight fixed so selecting a tool never shifts the toolbar.
            button.BorderThickness = new Thickness(1);
            button.FontWeight = FontWeights.SemiBold;
        }
        Set(_penToolButton, !_eraser && !_highlighter && _annotationMode == AnnotationToolMode.Freehand);
        Set(_highlighterToolButton, !_eraser && _highlighter && _annotationMode == AnnotationToolMode.Freehand);
        Set(_lineToolButton, !_eraser && _annotationMode == AnnotationToolMode.Line);
        Set(_rectangleToolButton, !_eraser && _annotationMode == AnnotationToolMode.Rectangle);
        Set(_ellipseToolButton, !_eraser && _annotationMode == AnnotationToolMode.Ellipse);
        Set(_diamondToolButton, !_eraser && _annotationMode == AnnotationToolMode.Diamond);
        Set(_zoneToolButton, !_eraser && _annotationMode == AnnotationToolMode.Wedge);
        Set(_spotToolButton, !_eraser && _annotationMode == AnnotationToolMode.Spot);
        // The arrow-end toggle shows its own state, so it is lit beside the tool, not instead of it.
        Set(_arrowEndButton, _arrowEnds);
        Set(_eraserToolButton, _eraser);
    }

    /// <summary>
    /// Turns the arrowhead on or off for every brush. It is deliberately not a tool: the operator
    /// keeps the pen, highlighter or line they were using and only the stroke's end changes.
    /// </summary>
    void ToggleArrowEnds()
    {
        _arrowEnds = !_arrowEnds;
        RefreshToolButtonSelection();
    }

    Border ToolbarSeparator() => new()
    {
        Width = 1, Background = new SolidColorBrush(Color.FromRgb(58, 69, 82)),
        Margin = new Thickness(4, 2, 4, 2)
    };

    void SetAnnotationTool(bool highlighter, bool eraser = false)
    {
        if (_ink is null) return;
        if (_drawingStroke) FinishLiveStroke();
        _highlighter = highlighter;
        _eraser = eraser;
        _annotationMode = AnnotationToolMode.Freehand;
        // Custom strokes keep the shared collection live. The eraser still uses InkCanvas hit-testing.
        _ink.EditingMode = eraser ? InkCanvasEditingMode.EraseByStroke : InkCanvasEditingMode.None;
        if (!eraser) ApplyAnnotationDrawingAttributes();
        RefreshToolButtonSelection();
    }

    void Ink_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!AnnotationToolsOpen || _eraser || _ink is null) return;
        var point = e.GetPosition(_ink);
        if (point.X < 0 || point.Y < 0 || point.X > _ink.ActualWidth || point.Y > _ink.ActualHeight) return;
        if (_drawingStroke) FinishLiveStroke();
        _annotationBoard.BeginStroke();
        CancelAnnotationFade();
        _shapeStart = point;
        _lastAnnotationPoint = point;
        _drawingStroke = true;
        _drawingZone = IsAreaTool;
        if (_drawingZone)
        {
            // An area mark is a filled shape, not a stroke. It goes on the shared zone layer, so
            // every audience window shows the same tint while the hand is still moving.
            _zoneStart = point;
            _annotationBoard.AddZone(ZoneOf(point, point));
        }
        else
        {
            var stroke = new Stroke(new StylusPointCollection { new StylusPoint(point.X, point.Y) },
                _ink.DefaultDrawingAttributes.Clone());
            _activeStroke = stroke;
            _ink.Strokes.Add(stroke);
        }
        _ink.CaptureMouse();
        // Cache the graphic while ink is under the hand: the scorebug stops redrawing on every
        // pointer move, so the pen follows the mouse instead of lagging behind it.
        if (_scorebugView is not null) _scorebugView.CacheMode = new BitmapCache();
        e.Handled = true;
    }

    void Ink_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_drawingStroke || _ink is null) return;
        var point = e.GetPosition(_ink);
        if (_drawingZone)
        {
            _annotationBoard.ReplaceLastZone(ZoneOf(_zoneStart, point));
            e.Handled = true;
            return;
        }
        if (_activeStroke is null) return;
        // The arrow follows the hand like the pen, so a curve or a corner is allowed. Only the
        // line, box, ellipse and diamond are two-point shapes.
        if (_annotationMode is not (AnnotationToolMode.Freehand or AnnotationToolMode.Arrow))
        {
            // A Stroke's attached StylusPointCollection must never be emptied: WPF throws
            // "StylusPointCollection cannot be empty when attached to a stroke". The live shape
            // already starts with its anchor point, so add the moving end once and then replace it.
            if (_annotationMode is AnnotationToolMode.Rectangle or AnnotationToolMode.Ellipse or AnnotationToolMode.Diamond)
            {
                // Boxes, ellipses and diamonds are drawn while the mouse moves, so the operator
                // sees the shape they will get instead of a diagonal preview line.
                _activeStroke.StylusPoints = ShapePoints(_annotationMode, _shapeStart, point);
            }
            else if (_activeStroke.StylusPoints.Count < 2)
                _activeStroke.StylusPoints.Add(new StylusPoint(point.X, point.Y));
            else
                _activeStroke.StylusPoints[1] = new StylusPoint(point.X, point.Y);
            _lastAnnotationPoint = point;
            e.Handled = true;
            return;
        }
        if ((point - _lastAnnotationPoint).Length < 0.75) return;
        _activeStroke.StylusPoints.Add(new StylusPoint(point.X, point.Y));
        _lastAnnotationPoint = point;
        e.Handled = true;
    }

    void Ink_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_drawingStroke) return;
        var point = e.GetPosition(_ink);
        _lastWasZone = _drawingZone;
        if (_drawingZone)
            FinishZone(point);
        else if (_annotationMode == AnnotationToolMode.Arrow)
            FinishArrowStroke();
        else if (_annotationMode != AnnotationToolMode.Freehand && _activeStroke is not null && _ink is not null)
            FinishShape(point);
        else if (_arrowEnds && _activeStroke is not null)
            // The toggle adds the same head the Arrow tool draws, sized to the brush that was used:
            // a highlighter stroke is several times wider than the pen.
            FinishArrowStroke(_activeStroke.DrawingAttributes.Width * AnnotationScale);
        FinishLiveStroke();
        e.Handled = true;
    }

    /// <summary>
    /// Ends an area mark. A tap with no drag leaves nothing behind, like a click with the line tool.
    /// </summary>
    void FinishZone(Point end)
    {
        if ((end - _zoneStart).Length < 3)
        {
            _annotationBoard.RemoveLastZone();
            return;
        }
        _annotationBoard.ReplaceLastZone(ZoneOf(_zoneStart, end));
    }

    /// <summary>The area mark between the press point and the current point, in design space.</summary>
    AnnotationZone ZoneOf(Point start, Point end) => new(
        _annotationMode == AnnotationToolMode.Spot ? AnnotationZoneKind.Spot : AnnotationZoneKind.Wedge,
        start, end, _annotationColor, Math.Max(1, _annotationWidth / Math.Max(AnnotationScale, 0.01)));

    void FinishLiveStroke()
    {
        if (!_drawingStroke) return;
        _drawingStroke = false;
        _drawingZone = false;
        _activeStroke = null;
        if (_ink?.IsMouseCaptured == true) _ink.ReleaseMouseCapture();
        _annotationBoard.EndStroke();
        // The pen is up: let the graphic draw live again.
        if (_scorebugView is not null) _scorebugView.CacheMode = null;
        RestartAnnotationHold();
        // Keep the chosen tool active: the operator usually draws several lines or arrows in a row.
    }

    /// <summary>
    /// Replaces the two preview points with the finished line. The arrowhead is part of the same
    /// stroke, so it scales, fades and travels to every audience window with the line.
    /// </summary>
    void FinishShape(Point end)
    {
        if (_activeStroke is null) return;
        var dx = end.X - _shapeStart.X;
        var dy = end.Y - _shapeStart.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 2)
        {
            // A click with the line or arrow tool should leave no invisible empty stroke behind.
            _ink?.Strokes.Remove(_activeStroke);
            _activeStroke = null;
            return;
        }
        if (_annotationMode is AnnotationToolMode.Rectangle or AnnotationToolMode.Ellipse or AnnotationToolMode.Diamond)
        {
            // A box, ellipse or diamond is a closed stroke, so it erases, fades and travels to
            // every audience window exactly like a drawn line.
            if (Math.Abs(end.X - _shapeStart.X) < 3 && Math.Abs(end.Y - _shapeStart.Y) < 3)
            {
                _ink?.Strokes.Remove(_activeStroke);
                _activeStroke = null;
                return;
            }
            _activeStroke.StylusPoints = ShapePoints(_annotationMode, _shapeStart, end);
            return;
        }
        var points = new StylusPointCollection
        {
            new StylusPoint(_shapeStart.X, _shapeStart.Y),
            new StylusPoint(end.X, end.Y)
        };
        if (_annotationMode == AnnotationToolMode.Arrow || _arrowEnds)
        {
            // The toggle follows the brush that was used, so a fat highlighter line does not end in
            // a pin head. With the pen the two widths are the same and the Arrow tool is unchanged.
            var width = Math.Max(_annotationWidth, _activeStroke.DrawingAttributes.Width * AnnotationScale);
            var head = Math.Clamp(width * 4.5, 10, 48);
            head = Math.Min(head, length * 0.65);
            var ux = dx / length;
            var uy = dy / length;
            var baseX = end.X - ux * head;
            var baseY = end.Y - uy * head;
            var half = head * 0.42;
            points.Add(new StylusPoint(baseX - uy * half, baseY + ux * half));
            points.Add(new StylusPoint(end.X, end.Y));
            points.Add(new StylusPoint(baseX + uy * half, baseY - ux * half));
        }
        _activeStroke.StylusPoints = points;
    }

    /// <summary>
    /// Adds the arrowhead to the end of a hand-drawn stroke. The head points along the last part of
    /// the stroke, not along a straight line from where the drag started, so a curved or angled
    /// arrow ends where the hand was going. The head is part of the same stroke, so it scales,
    /// fades and travels to every audience window with the line. Set the Arrow tool, draw any
    /// shape, and let go: the head is added at the end.
    /// </summary>
    void FinishArrowStroke(double? headWidth = null)
    {
        if (_activeStroke is null || _ink is null) return;
        var points = _activeStroke.StylusPoints;
        if (points.Count < 2)
        {
            _ink.Strokes.Remove(_activeStroke);
            _activeStroke = null;
            return;
        }
        var tip = new Point(points[^1].X, points[^1].Y);
        // Walk back along the stroke until the span is wide enough to give a stable angle. A very
        // short flick would otherwise turn the head with one stray point.
        var span = Math.Max(_annotationWidth * 3, 8);
        var from = new Point(points[0].X, points[0].Y);
        for (var step = 2; step <= points.Count; step++)
        {
            from = new Point(points[^(step)].X, points[^(step)].Y);
            if ((tip - from).Length >= span) break;
        }
        var dx = tip.X - from.X;
        var dy = tip.Y - from.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 2)
        {
            // A tap with the arrow tool leaves no invisible stroke behind.
            _ink.Strokes.Remove(_activeStroke);
            _activeStroke = null;
            return;
        }
        var ux = dx / length;
        var uy = dy / length;
        var head = Math.Clamp((headWidth ?? _annotationWidth) * 4.5, 10, 48);
        head = Math.Min(head, length * 0.65);
        var baseX = tip.X - ux * head;
        var baseY = tip.Y - uy * head;
        var half = head * 0.42;
        var finished = new StylusPointCollection();
        foreach (var p in points) finished.Add(new StylusPoint(p.X, p.Y));
        finished.Add(new StylusPoint(baseX - uy * half, baseY + ux * half));
        finished.Add(new StylusPoint(tip.X, tip.Y));
        finished.Add(new StylusPoint(baseX + uy * half, baseY - ux * half));
        _activeStroke.StylusPoints = finished;
    }

    /// <summary>The outline of a box or an ellipse between two corners, as one closed stroke.</summary>
    static StylusPointCollection ShapePoints(AnnotationToolMode mode, Point start, Point end)
    {
        var x0 = Math.Min(start.X, end.X); var x1 = Math.Max(start.X, end.X);
        var y0 = Math.Min(start.Y, end.Y); var y1 = Math.Max(start.Y, end.Y);
        var points = new StylusPointCollection();
        if (mode == AnnotationToolMode.Diamond)
        {
            // A diamond marks a spot without covering it: four points, closed like the box.
            var midX = (x0 + x1) / 2; var midY = (y0 + y1) / 2;
            points.Add(new StylusPoint(midX, y0));
            points.Add(new StylusPoint(x1, midY));
            points.Add(new StylusPoint(midX, y1));
            points.Add(new StylusPoint(x0, midY));
            points.Add(new StylusPoint(midX, y0));
            return points;
        }
        if (mode == AnnotationToolMode.Rectangle)
        {
            points.Add(new StylusPoint(x0, y0));
            points.Add(new StylusPoint(x1, y0));
            points.Add(new StylusPoint(x1, y1));
            points.Add(new StylusPoint(x0, y1));
            points.Add(new StylusPoint(x0, y0));
            return points;
        }
        var centreX = (x0 + x1) / 2; var centreY = (y0 + y1) / 2;
        var radiusX = (x1 - x0) / 2; var radiusY = (y1 - y0) / 2;
        for (var step = 0; step <= 48; step++)
        {
            var angle = Math.PI * 2 * step / 48;
            points.Add(new StylusPoint(centreX + radiusX * Math.Cos(angle), centreY + radiusY * Math.Sin(angle)));
        }
        return points;
    }

    void ApplyAnnotationDrawingAttributes()
    {
        if (_ink is null) return;
        var scale = AnnotationScale;
        var pen = _annotationWidth / scale;
        var color = _highlighter ? Color.FromArgb(0x66, _annotationColor.R, _annotationColor.G, _annotationColor.B) : _annotationColor;
        _ink.DefaultDrawingAttributes = new DrawingAttributes
        {
            Color = color,
            Width = _highlighter ? Math.Max(12 / scale, pen * 5) : pen,
            Height = _highlighter ? Math.Max(12 / scale, pen * 5) : pen,
            StylusTip = StylusTip.Ellipse,
            // Re-fitting a growing stroke to a curve made the line visibly wiggle and shift under
            // the pen. Raw points keep every already-drawn segment still while the stroke grows.
            FitToCurve = false,
            // Pressure changed the width mid-stroke on some tablets, which read as a second wobble.
            IgnorePressure = true
        };
    }


    /// <summary>How many screen pixels one design unit covers in this window.</summary>
    double AnnotationScale
    {
        get
        {
            if (_annotationViewbox is null || _annotationSurface is null) return 1;
            var scale = Math.Min(
                _annotationViewbox.ActualWidth / Math.Max(1, _annotationSurface.Width),
                _annotationViewbox.ActualHeight / Math.Max(1, _annotationSurface.Height));
            return double.IsFinite(scale) && scale > 0.01 ? scale : 1;
        }
    }

    static TimeSpan AnnotationHoldFromSeconds(double seconds) =>
        !double.IsFinite(seconds) || seconds <= 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(Math.Clamp(seconds, 0.5, 10));

    static string FadeLabel(TimeSpan hold) => hold <= TimeSpan.Zero
        ? "Permanent"
        : $"{hold.TotalSeconds:0.#} s";

    void SyncAnnotationFadePicker()
    {
        if (_annotationFadePicker is null) return;
        _settingAnnotationFade = true;
        try { _annotationFadePicker.SelectedItem = FadeLabel(_annotationBoard.Hold); }
        finally { _settingAnnotationFade = false; }
    }

    void AnnotationBoard_HoldChanged()
    {
        if (_annotationFadeTimer is not null) _annotationFadeTimer.Interval = _annotationBoard.Hold;
        SyncAnnotationFadePicker();
        RestartAnnotationHold();
        RefreshToolButtonSelection();
    }

    void SaveAnnotationPreferences()
    {
        try
        {
            var preferences = PreferencesStore.Load();
            preferences.AnnotationWidth = _annotationWidth;
            preferences.AnnotationFadeSeconds = _annotationBoard.Hold <= TimeSpan.Zero
                ? 0
                : _annotationBoard.Hold.TotalSeconds;
            preferences.AnnotationShadowEnabled = PenShadowSettings.Enabled;
            preferences.AnnotationShadowColor = PenShadowSettings.Hex;
            preferences.AnnotationShadowSize = PenShadowSettings.Size;
            PreferencesStore.Save(preferences);
        }
        catch { /* the drawing toolbar must keep working even if preferences cannot be written */ }
    }

    /// <summary>Applies the shared broadcast shadow to the live ink and the filled area marks.</summary>
    void ApplyAnnotationShadow() => SyncAnnotationEffects(force: true);

    /// <summary>
    /// A DropShadowEffect on an empty full-screen InkCanvas makes Windows render the whole
    /// annotation surface through the effect even when there is nothing to draw. Only attach the
    /// effect while the layer is visible and there are real marks; detach it again when idle.
    /// </summary>
    void SyncAnnotationEffects(bool force = false)
    {
        var wants = PenShadowSettings.Enabled && PenShadowSettings.Size > 0
            && _annotationLayer?.Visibility == Visibility.Visible
            && ((_ink?.Strokes.Count ?? 0) > 0 || _annotationBoard.HasMarks);
        if (!force && wants == _annotationEffectsAttached) return;
        if (!wants)
        {
            if (_ink is not null && _ink.Effect is not null) _ink.Effect = null;
            if (_zoneCanvas is not null && _zoneCanvas.Effect is not null) _zoneCanvas.Effect = null;
            _annotationEffectsAttached = false;
            return;
        }
        var size = PenShadowSettings.Size;
        DropShadowEffect MakeShadow() => new()
        {
            Color = PenShadowSettings.Color,
            BlurRadius = Math.Max(1.5, size * 1.8),
            ShadowDepth = Math.Max(1, size * 1.25),
            Direction = 315,
            Opacity = 1.0,
            RenderingBias = RenderingBias.Performance
        };
        if (_ink is not null) _ink.Effect = MakeShadow();
        if (_zoneCanvas is not null) _zoneCanvas.Effect = MakeShadow();
        _annotationEffectsAttached = true;
    }

    void PenShadowChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(PenShadowChanged)); return; }
        ApplyAnnotationShadow();
        SyncAnnotationShadowControls();
        if (_clipAnnotationHost is not null)
        {
            _clipAnnotationHost.Refresh();
            if (_clipAnnotationLayer?.Visibility == Visibility.Visible) RefreshClipAnnotation();
        }
    }

    void SyncAnnotationShadowControls()
    {
        if (_annotationShadowButton is not null)
            _annotationShadowButton.Content = PenShadowSettings.Enabled ? "Shadow: On" : "Shadow: Off";
        if (_annotationShadowSwatch is not null)
            _annotationShadowSwatch.Background = new SolidColorBrush(PenShadowSettings.Color);
        if (_annotationShadowSizeBox is not null && !_annotationShadowSizeBox.IsKeyboardFocused)
        {
            _settingAnnotationShadowSize = true;
            try { _annotationShadowSizeBox.Text = PenShadowSettings.Size.ToString("0.#", CultureInfo.InvariantCulture); }
            finally { _settingAnnotationShadowSize = false; }
        }
    }

    void ToggleAnnotationShadow()
    {
        var next = !PenShadowSettings.Enabled;
        var size = PenShadowSettings.Size;
        if (next && size <= 0.01) size = 2.5;
        PenShadowSettings.Update(next, PenShadowSettings.Color, size);
        ApplyAnnotationShadow();
        SyncAnnotationShadowControls();
        SaveAnnotationPreferences();
    }

    void ChooseAnnotationShadowColor()
    {
        var current = PenShadowSettings.Color;
        var chosen = ColorPickerWindow.Pick(this, $"#{current.A:X2}{current.R:X2}{current.G:X2}{current.B:X2}");
        if (chosen is null) return;
        try
        {
            if (ColorConverter.ConvertFromString(chosen) is Color color)
                PenShadowSettings.Update(PenShadowSettings.Enabled, color, PenShadowSettings.Size);
        }
        catch { return; }
        ApplyAnnotationShadow();
        SyncAnnotationShadowControls();
        SaveAnnotationPreferences();
    }

    void CommitAnnotationShadowSize()
    {
        if (_annotationShadowSizeBox is null) return;
        if (double.TryParse(_annotationShadowSizeBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var size))
        {
            size = Math.Clamp(size, 0, 10);
            PenShadowSettings.Update(PenShadowSettings.Enabled, PenShadowSettings.Color, size);
            SaveAnnotationPreferences();
        }
        _settingAnnotationShadowSize = true;
        try { _annotationShadowSizeBox.Text = PenShadowSettings.Size.ToString("0.#", CultureInfo.InvariantCulture); }
        finally { _settingAnnotationShadowSize = false; }
        ApplyAnnotationShadow();
        SyncAnnotationShadowControls();
    }

    void SetAnnotationEraser() => SetAnnotationTool(highlighter: false, eraser: true);

    /// <summary>Draws a straight line, or a line with an arrowhead at the tip.</summary>
    void SetAnnotationShape(AnnotationToolMode mode)
    {
        if (_ink is null) return;
        SetAnnotationTool(highlighter: false);
        _annotationMode = mode;
        RefreshToolButtonSelection();
    }

    /// <summary>Picks a tool that fills an area: the tinted zone or the spotlight ring.</summary>
    void SetAnnotationArea(AnnotationZoneKind kind)
    {
        if (_ink is null) return;
        SetAnnotationTool(highlighter: false);
        _annotationMode = kind == AnnotationZoneKind.Spot ? AnnotationToolMode.Spot : AnnotationToolMode.Wedge;
        RefreshToolButtonSelection();
    }

    /// <summary>Redraws every area mark the board holds, for this window's own picture.</summary>
    void RenderZones()
    {
        if (_zoneCanvas is null) return;
        _zoneCanvas.Children.Clear();
        foreach (var zone in _annotationBoard.Zones)
            if (ZoneElement(zone) is { } element) _zoneCanvas.Children.Add(element);
        SyncAnnotationEffects();
    }

    /// <summary>
    /// Draws one area mark in the scorebug's design space. A zone is a cone from the press point to
    /// the drag point: both ends carry the full color and the middle only a tint of it, so the eye
    /// reads the direction and the picture underneath stays readable. A spot is the same idea as a
    /// ring: full color at the rim, a tint in the middle.
    /// </summary>
    Shape? ZoneElement(AnnotationZone zone)
    {
        var dx = zone.End.X - zone.Start.X;
        var dy = zone.End.Y - zone.Start.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 1) return null;
        var full = Color.FromArgb((byte)Math.Round(zone.Color.A * 0.85), zone.Color.R, zone.Color.G, zone.Color.B);
        var tint = Color.FromArgb((byte)Math.Round(zone.Color.A * 0.22), zone.Color.R, zone.Color.G, zone.Color.B);
        var edge = new SolidColorBrush(full);
        var thickness = Math.Max(1, zone.Width);
        if (zone.Kind == AnnotationZoneKind.Wedge)
        {
            var ux = dx / length;
            var uy = dy / length;
            var half = length * 0.45;
            // The gradient runs along the drag, so the press point and the wide end are the solid
            // ends and the middle of the cone is the tint.
            var brush = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = zone.Start, EndPoint = zone.End };
            brush.GradientStops.Add(new GradientStop(full, 0));
            brush.GradientStops.Add(new GradientStop(tint, 0.5));
            brush.GradientStops.Add(new GradientStop(full, 1));
            brush.Freeze();
            return new Polygon
            {
                Points = new PointCollection
                {
                    zone.Start,
                    new Point(zone.End.X - uy * half, zone.End.Y + ux * half),
                    new Point(zone.End.X + uy * half, zone.End.Y - ux * half)
                },
                Fill = brush, Stroke = edge, StrokeThickness = thickness
            };
        }
        var radius = Math.Max(1, length);
        // The ellipse is placed by Canvas.Left/Top, so its own space starts at 0,0: the ring is
        // centred on its own middle, not on the canvas point it was drawn from.
        var ring = new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            Center = new Point(radius, radius), GradientOrigin = new Point(radius, radius),
            RadiusX = radius, RadiusY = radius
        };
        ring.GradientStops.Add(new GradientStop(tint, 0));
        ring.GradientStops.Add(new GradientStop(full, 1));
        ring.Freeze();
        var spot = new Ellipse { Width = radius * 2, Height = radius * 2, Fill = ring, Stroke = edge, StrokeThickness = thickness };
        Canvas.SetLeft(spot, zone.Start.X - radius);
        Canvas.SetTop(spot, zone.Start.Y - radius);
        return spot;
    }

    /// <summary>The ink and its area marks, faded as one picture.</summary>
    FrameworkElement? InkSurface => (FrameworkElement?)_inkHost ?? _ink;

    void ChooseAnnotationColor()
    {
        var chosen = ColorPickerWindow.Pick(this, $"#{_annotationColor.A:X2}{_annotationColor.R:X2}{_annotationColor.G:X2}{_annotationColor.B:X2}");
        if (chosen is null) return;
        try
        {
            if (ColorConverter.ConvertFromString(chosen) is Color color)
            {
                _annotationColor = color;
                if (_annotationColorSwatch is not null) _annotationColorSwatch.Background = new SolidColorBrush(color);
                // The color is a setting, not a tool change: keep Line or Arrow selected.
                ApplyAnnotationDrawingAttributes();
                RefreshToolButtonSelection();
            }
        }
        catch { }
    }

    void ChangeAnnotationWidth(double delta)
    {
        _annotationWidth = Math.Clamp(_annotationWidth + delta, 1, 24);
        SyncAnnotationWidthBox();
        ApplyAnnotationDrawingAttributes();
        RefreshToolButtonSelection();
        SaveAnnotationPreferences();
    }

    void CommitAnnotationWidth()
    {
        if (_annotationWidthBox is null) return;
        if (double.TryParse(_annotationWidthBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var width))
            _annotationWidth = Math.Clamp(width, 1, 24);
        SyncAnnotationWidthBox();
        ApplyAnnotationDrawingAttributes();
        RefreshToolButtonSelection();
        SaveAnnotationPreferences();
    }

    void SyncAnnotationWidthBox()
    {
        if (_annotationWidthBox is null) return;
        _settingAnnotationWidth = true;
        try { _annotationWidthBox.Text = _annotationWidth.ToString("0.#", CultureInfo.InvariantCulture); }
        finally { _settingAnnotationWidth = false; }
    }

    /// <summary>The Clear button fades the ink out on every output, just like the end of the hold timer.</summary>
    void ClearAnnotations()
    {
        if (_ink is null || !_annotationBoard.HasMarks) return;
        _annotationBoard.RequestClear();
    }

    /// <summary>Used when the drawing layer is closing: there is nothing left to watch fade.</summary>
    void ClearAnnotationsImmediately()
    {
        _annotationBoard.CancelClear();
        _annotationFadeTimer?.Stop();
        _annotationFading = true;
        try
        {
            _ink?.Strokes.Clear();
            _annotationBoard.ClearZones();
        }
        finally { _annotationFading = false; }
        if (InkSurface is { } surface)
        {
            surface.BeginAnimation(OpacityProperty, null);
            surface.Opacity = 1;
        }
        SyncAnnotationEffects();
    }

    void CancelAnnotationFade()
    {
        _annotationFadeTimer?.Stop();
        if (InkSurface is not { } surface) return;
        surface.BeginAnimation(OpacityProperty, null);
        surface.Opacity = 1;
        _annotationFading = false;
    }

    void RestartAnnotationHold()
    {
        if (_ink is null || !_annotationBoard.HasMarks)
        {
            _annotationFadeTimer?.Stop();
            return;
        }
        if (_annotationBoard.Hold <= TimeSpan.Zero)
        {
            _annotationFadeTimer?.Stop();
            if (InkSurface is { } surface)
            {
                surface.BeginAnimation(OpacityProperty, null);
                surface.Opacity = 1;
            }
            return;
        }
        if (_annotationFadeTimer is null) return;
        _annotationFadeTimer.Stop();
        _annotationFadeTimer.Interval = _annotationBoard.Hold;
        _annotationFadeTimer.Start();
    }

    void BeginAnnotationFade()
    {
        _annotationFadeTimer?.Stop();
        if (_ink is null || !_annotationBoard.HasMarks) return;
        // One shared request fades every window together; the board clears the marks once.
        _annotationBoard.RequestClear();
    }

    /// <summary>Runs the same fade on this window whenever any window clears the display.</summary>
    void AnnotationBoard_ClearRequested()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(AnnotationBoard_ClearRequested)); return; }
        if (_ink is null || InkSurface is not { } surface) return;
        _annotationFadeTimer?.Stop();
        _annotationFading = true;
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(AnnotationFadeMilliseconds))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.HoldEnd
        };
        surface.BeginAnimation(OpacityProperty, fade);
    }

    void AnnotationBoard_ClearCancelled()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(AnnotationBoard_ClearCancelled)); return; }
        ResetAnnotationFadeVisual();
    }

    void AnnotationBoard_Cleared()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(AnnotationBoard_Cleared)); return; }
        ResetAnnotationFadeVisual();
    }

    void ResetAnnotationFadeVisual()
    {
        _annotationFading = false;
        _annotationFadeTimer?.Stop();
        if (InkSurface is { } surface)
        {
            surface.BeginAnimation(OpacityProperty, null);
            surface.Opacity = 1;
        }
        SyncAnnotationEffects();
    }

    void UndoAnnotation()
    {
        if (_ink is null) return;
        // Undo takes back the mark that was drawn last, whether it was a stroke or an area mark.
        if (_lastWasZone && _annotationBoard.RemoveLastZone())
        {
            RestartAnnotationHold();
            return;
        }
        if (_ink.Strokes.Count == 0) return;
        _ink.Strokes.RemoveAt(_ink.Strokes.Count - 1);
        RestartAnnotationHold();
    }

    /// <summary>The display's name, for the window title and the chooser.</summary>
    public string DisplayName => _catalog.FindDisplay(_displayId)?.Name ?? "Program";

    void UpdateAnnotationTitle() => Title = AnnotationToolsOpen
        ? $"Telestrator Window — {DisplayName}"
        : $"ScorePlus — {DisplayName} Audience Output";
    public void Publish(){_displayState=_engine.CloneState();Update();_scorebugView.Refresh();}
    /// <summary>A design or layer publish already rebuilt the view; only the operator labels need a repaint.</summary>
    void CatalogChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(CatalogChanged)); return; }
        _layoutDirty=true;
        // Resizing the canvas/display while the audience or telestrator window is open must change
        // its real pixel size to match, in both directions.
        if (IsLoaded && RasterSizeChanged()) FitToDisplayRaster(force:true);
        Update();
    }
    bool RasterSizeChanged()
    {
        var (pixelWidth,pixelHeight)=OutputRasterSize();
        return pixelWidth!=_rasterWidth||pixelHeight!=_rasterHeight;
    }
    /// <summary>Opens a staged layout's hand-over video before the layout is sent to air.</summary>
    public void PrepareTransition(ScorebugLayout layout)=>_scorebugView.PrepareTransition(layout);
    /// <summary>Re-creates the on-air visuals; used when a new game replaces everything.</summary>
    public void Rebuild(){_layoutDirty=true;Update();_scorebugView.Rebuild();}
    /// <summary>Copies controller-owned game values to the audience without staging them.</summary>
    public void UpdateLiveController(GameState source)
    {
        _displayState.HomeScore=source.HomeScore;_displayState.AwayScore=source.AwayScore;
        _displayState.LastScoreAmount=source.LastScoreAmount;_displayState.LastScoreHome=source.LastScoreHome;_displayState.LastScoreSequence=source.LastScoreSequence;
        _displayState.ClockSeconds=source.ClockSeconds;_displayState.ClockRunning=source.ClockRunning;
        _displayState.Period=source.Period;_displayState.HomeTimeouts=source.HomeTimeouts;
        _displayState.AwayTimeouts=source.AwayTimeouts;_displayState.HomePossession=source.HomePossession;
        _displayState.Down=source.Down;_displayState.YardsToGo=source.YardsToGo;_displayState.DownPending=source.DownPending;
        _displayState.FootballDownMode=source.FootballDownMode;_displayState.ClockMessage=source.ClockMessage;
        // Team marks are part of the live picture: without these the audience kept the old crest.
        _displayState.HomeLogoPath=source.HomeLogoPath;_displayState.AwayLogoPath=source.AwayLogoPath;
        _displayState.HomeMascot=source.HomeMascot;_displayState.AwayMascot=source.AwayMascot;
        _displayState.HomeRecord=source.HomeRecord;_displayState.AwayRecord=source.AwayRecord;
        _displayState.HomeDivisionRecord=source.HomeDivisionRecord;_displayState.AwayDivisionRecord=source.AwayDivisionRecord;
        _displayState.HomeRanking=source.HomeRanking;_displayState.AwayRanking=source.AwayRanking;
        _displayState.HomePrimaryColor=source.HomePrimaryColor;_displayState.AwayPrimaryColor=source.AwayPrimaryColor;
        _displayState.HomeSecondaryColor=source.HomeSecondaryColor;_displayState.AwaySecondaryColor=source.AwaySecondaryColor;
        _displayState.YardsToGoal=source.YardsToGoal;_displayState.BallOnHomeSide=source.BallOnHomeSide;
        _displayState.ShotClockSeconds=source.ShotClockSeconds;_displayState.ShotClockRunning=source.ShotClockRunning;
        _displayState.StoppageSeconds=source.StoppageSeconds;_displayState.StoppageRunning=source.StoppageRunning;
        _displayState.PlayClockSeconds=source.PlayClockSeconds;_displayState.PlayClockRunning=source.PlayClockRunning;
        _displayState.TimeoutClockSeconds=source.TimeoutClockSeconds;_displayState.TimeoutClockRunning=source.TimeoutClockRunning;
        _displayState.HomeFouls=source.HomeFouls;_displayState.AwayFouls=source.AwayFouls;
        _displayState.Balls=source.Balls;_displayState.Strikes=source.Strikes;_displayState.Outs=source.Outs;
        Update();_scorebugView.Refresh();
    }

    public void UpdateLiveScoreClock(GameState source)
    {
        var shown=_displayState;
        var nonClockChanged=
            shown.HomeScore!=source.HomeScore || shown.AwayScore!=source.AwayScore
            || shown.LastScoreAmount!=source.LastScoreAmount || shown.LastScoreHome!=source.LastScoreHome
            || shown.LastScoreSequence!=source.LastScoreSequence
            || shown.HomeTeam!=source.HomeTeam || shown.AwayTeam!=source.AwayTeam
            || shown.HomeAbbreviation!=source.HomeAbbreviation || shown.AwayAbbreviation!=source.AwayAbbreviation
            || shown.HomeLogoPath!=source.HomeLogoPath || shown.AwayLogoPath!=source.AwayLogoPath
            || shown.HomeMascot!=source.HomeMascot || shown.AwayMascot!=source.AwayMascot
            || shown.HomeRecord!=source.HomeRecord || shown.AwayRecord!=source.AwayRecord
            || shown.HomeDivisionRecord!=source.HomeDivisionRecord || shown.AwayDivisionRecord!=source.AwayDivisionRecord
            || shown.HomeRanking!=source.HomeRanking || shown.AwayRanking!=source.AwayRanking
            || shown.HomePrimaryColor!=source.HomePrimaryColor || shown.AwayPrimaryColor!=source.AwayPrimaryColor
            || shown.HomeSecondaryColor!=source.HomeSecondaryColor || shown.AwaySecondaryColor!=source.AwaySecondaryColor
            || (source.DownPending && (shown.Down!=source.Down || !shown.DownPending))
            || shown.ClockMessage!=source.ClockMessage
            || shown.HomePlayerCleared!=source.HomePlayerCleared || shown.AwayPlayerCleared!=source.AwayPlayerCleared
            || !Equals(shown.HomePlayer,source.HomePlayer) || !Equals(shown.AwayPlayer,source.AwayPlayer);
        var clockChanged=
            shown.ClockSeconds!=source.ClockSeconds || shown.ClockRunning!=source.ClockRunning
            || shown.ClockCountsUp!=source.ClockCountsUp
            || shown.ShotClockSeconds!=source.ShotClockSeconds || shown.ShotClockRunning!=source.ShotClockRunning
            || shown.StoppageSeconds!=source.StoppageSeconds || shown.StoppageRunning!=source.StoppageRunning
            || shown.PlayClockSeconds!=source.PlayClockSeconds || shown.PlayClockRunning!=source.PlayClockRunning
            || shown.TimeoutClockSeconds!=source.TimeoutClockSeconds || shown.TimeoutClockRunning!=source.TimeoutClockRunning;
        _displayState.HomeScore=source.HomeScore;_displayState.AwayScore=source.AwayScore;
        _displayState.LastScoreAmount=source.LastScoreAmount;_displayState.LastScoreHome=source.LastScoreHome;_displayState.LastScoreSequence=source.LastScoreSequence;
        _displayState.HomeTeam=source.HomeTeam;_displayState.AwayTeam=source.AwayTeam;
        _displayState.HomeAbbreviation=source.HomeAbbreviation;_displayState.AwayAbbreviation=source.AwayAbbreviation;
        _displayState.HomeLogoPath=source.HomeLogoPath;_displayState.AwayLogoPath=source.AwayLogoPath;
        _displayState.HomeMascot=source.HomeMascot;_displayState.AwayMascot=source.AwayMascot;
        _displayState.HomeRecord=source.HomeRecord;_displayState.AwayRecord=source.AwayRecord;
        _displayState.HomeDivisionRecord=source.HomeDivisionRecord;_displayState.AwayDivisionRecord=source.AwayDivisionRecord;
        _displayState.HomeRanking=source.HomeRanking;_displayState.AwayRanking=source.AwayRanking;
        _displayState.HomePrimaryColor=source.HomePrimaryColor;_displayState.AwayPrimaryColor=source.AwayPrimaryColor;
        _displayState.HomeSecondaryColor=source.HomeSecondaryColor;_displayState.AwaySecondaryColor=source.AwaySecondaryColor;
        // The new down goes up as soon as it changes, but the distance stays as it was until the
        // operator publishes. Keep the pending flag on air until Publish() reloads the whole state,
        // so typing the distance does not put a half-updated "2nd & 10" on screen.
        if(source.DownPending){_displayState.Down=source.Down;_displayState.DownPending=true;}
        // The Yards/Goal/PAT choice belongs to the staged down-and-distance line, not the live down.
        _displayState.ClockMessage=source.ClockMessage;
        _displayState.ClockSeconds=source.ClockSeconds;_displayState.ClockRunning=source.ClockRunning;_displayState.ClockCountsUp=source.ClockCountsUp;
        _displayState.ShotClockSeconds=source.ShotClockSeconds;_displayState.ShotClockRunning=source.ShotClockRunning;
        _displayState.StoppageSeconds=source.StoppageSeconds;_displayState.StoppageRunning=source.StoppageRunning;
        _displayState.PlayClockSeconds=source.PlayClockSeconds;_displayState.PlayClockRunning=source.PlayClockRunning;
        _displayState.TimeoutClockSeconds=source.TimeoutClockSeconds;_displayState.TimeoutClockRunning=source.TimeoutClockRunning;
        // Player data goes live with the score, so a substitution prints on air immediately.
        _displayState.HomePlayerCleared=source.HomePlayerCleared;_displayState.AwayPlayerCleared=source.AwayPlayerCleared;
        _displayState.HomePlayer=source.HomePlayer;_displayState.AwayPlayer=source.AwayPlayer;
        // The published engine's Changed event already ran Update() and the view's clock path before
        // this call. Re-running the full update for an ordinary clock tick doubled the work on air.
        if(!nonClockChanged && !clockChanged) return;
        Update();_scorebugView.Refresh();
    }
    public void RefreshDisplay(){Update();_scorebugView.Refresh();}
    /// <summary>Prints the newest values at once, used when the value switch delay changes.</summary>
    public void RefreshGraphic(){Update();_scorebugView.ApplyNow();}
    // The audience window is intentionally never restyled by ThemeManager: a theme change must not recolor on-air graphics.
    public void SetBroadcastTheme(string theme){_broadcastTheme=theme;Update();}
    void Window_Loaded(object sender,RoutedEventArgs e)
    {
        FitToDisplayRaster();
        Update();
        _scorebugView.Refresh();
    }

    /// <summary>
    /// Opens the audience or telestrator window at the layout's own pixel size, up to 4K, instead
    /// of a fixed 1280 × 720 box. The window is fitted to the monitor's work area so it still fits
    /// on screen; the artwork itself is vector-scaled by the canvas, so a 4K display gets the full
    /// detail and a smaller canvas gets fewer pixels. When the size changes while open, the window
    /// refits to the new pixel size.
    /// </summary>
    void FitToDisplayRaster(bool force=false)
    {
        var (pixelWidth, pixelHeight) = OutputRasterSize();
        var changed = pixelWidth != _rasterWidth || pixelHeight != _rasterHeight;
        _rasterWidth = pixelWidth;
        _rasterHeight = pixelHeight;
        if (WindowState != WindowState.Normal) return;
        // An operator or a caller that already chose a size keeps it; only the default 1280 × 720
        // window is grown to the display's raster, unless the display size itself changed.
        if (!force && (!double.IsFinite(Width) || !double.IsFinite(Height)
            || Math.Abs(Width - 1280) > 1 || Math.Abs(Height - 720) > 1)) return;
        if (force && !changed) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var work = SystemParameters.WorkArea;
        var naturalWidth = pixelWidth / Math.Max(0.1, dpi.DpiScaleX);
        var naturalHeight = pixelHeight / Math.Max(0.1, dpi.DpiScaleY);
        var scale = Math.Min(1, Math.Min(work.Width / naturalWidth, work.Height / naturalHeight));
        Width = Math.Max(MinWidth, Math.Round(naturalWidth * scale));
        Height = Math.Max(MinHeight, Math.Round(naturalHeight * scale));
    }
    void Update()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(Update); return; }
        SyncLayoutSurfaces();
        var s = _displayState;
        var backgroundKey=ThemeManager.Resolve(_broadcastTheme)=="Light"?"#FFF3F5F8":"#FF000000";
        if(_backgroundKey!=backgroundKey){_backgroundKey=backgroundKey;Background=ColorBrush(backgroundKey);}
        HomeLabel.Text = s.HomeTeam; AwayLabel.Text = s.AwayTeam;
        HomeScore.Text = s.HomeScore.ToString(); AwayScore.Text = s.AwayScore.ToString();
        Period.Text = PeriodDisplay.Format(s).ToUpperInvariant(); Clock.Text = s.GameClockText;
        HomeExtraLabel.Text = AwayExtraLabel.Text = "TIMEOUTS";
        HomeExtraPanel.Visibility = AwayExtraPanel.Visibility = Visibility.Visible;
        HomeTimeouts.Text = Dots(s.HomeTimeouts); AwayTimeouts.Text = Dots(s.AwayTimeouts);
        Possession.Visibility = s.SportId is "basketball" or "football" ? Visibility.Visible : Visibility.Collapsed;
        Possession.Text = $"●  {(s.HomePossession ? s.HomeTeam : s.AwayTeam)} POSSESSION";
        if(s.SportId=="football")
        {
            var down=s.DownDistanceDisplay;
            Period.Text=string.IsNullOrWhiteSpace(down)
                ? PeriodDisplay.Format(s).ToUpperInvariant()
                : $"{PeriodDisplay.Format(s).ToUpperInvariant()} · {down}";
            Possession.Text=$"●  {(s.HomePossession?s.HomeTeam:s.AwayTeam)} POSSESSION   ·   PLAY CLOCK {s.PlayClockSeconds}   ·   TIMEOUT CLOCK {GameEngine.FormatClock(s.TimeoutClockSeconds)}";
        }
        if(s.SportId=="soccer")
        {
            HomeExtraLabel.Text = AwayExtraLabel.Text = "CARDS · SHOTS · CORNERS";
            HomeTimeouts.Text=$"🟨 {s.HomeYellowCards}   🟥 {s.HomeRedCards}   ⚽ {s.HomeShots}   ◆ {s.HomeCorners}";
            AwayTimeouts.Text=$"🟨 {s.AwayYellowCards}   🟥 {s.AwayRedCards}   ⚽ {s.AwayShots}   ◆ {s.AwayCorners}";
            Possession.Visibility=Visibility.Collapsed;
        }
        else if(s.SportId=="basketball")
        {
            HomeExtraLabel.Text=AwayExtraLabel.Text="FOULS";HomeTimeouts.Text=$"{s.HomeFouls} fouls";AwayTimeouts.Text=$"{s.AwayFouls} fouls";
            Possession.Text=$"●  {(s.HomePossession?s.HomeTeam:s.AwayTeam)} POSSESSION   ·   SHOT CLOCK {s.ShotClockSeconds}";
        }
        else if(s.SportId=="baseball")
        {
            HomeExtraLabel.Text=AwayExtraLabel.Text="HITS · COUNT";HomeTimeouts.Text=$"{s.HomeHits} hits   ·   {s.Balls} balls / {s.Strikes} strikes";AwayTimeouts.Text=$"{s.AwayHits} hits   ·   {s.Outs} outs";Possession.Visibility=Visibility.Collapsed;
        }
        else if(s.SportId=="football")
        {
            HomeExtraLabel.Text=AwayExtraLabel.Text="YARDS · TURNOVERS";HomeTimeouts.Text=$"{s.HomeYards} yards   ·   {s.HomeTurnovers} turnovers";AwayTimeouts.Text=$"{s.AwayYards} yards   ·   {s.AwayTurnovers} turnovers";
        }
    }
    static System.Windows.Media.Brush ColorBrush(string value)=>(System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(value)!;
    static string Dots(int count) => string.Join(" ", Enumerable.Repeat("●", count));
    static string OrdinalSuffix(int value)=>value switch{1=>"st",2=>"nd",3=>"rd",_=>"th"};
    /// <summary>True while this window is filling its screen.</summary>
    public bool IsFullscreen => WindowFullscreen.IsFullscreen(this);

    public void ToggleFullscreen() => WindowFullscreen.Toggle(this);

    /// <summary>
    /// F11 on the audience window is the same as Broadcast Fullscreen from the main menu: the
    /// graphic fills the screen. Escape gives the window back.
    /// </summary>
    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.F11)
        {
            ToggleFullscreen();
            e.Handled = true;
            return;
        }
        if (e.Key == System.Windows.Input.Key.Escape && AnnotationToolsOpen)
        {
            CloseAnnotationTools();
            e.Handled = true;
            return;
        }
        if (e.Key == System.Windows.Input.Key.Escape && IsFullscreen)
        {
            WindowFullscreen.Exit(this);
            e.Handled = true;
            return;
        }
        if (AnnotationToolsOpen && Keyboard.FocusedElement is not TextBox && Keyboard.FocusedElement is not ComboBox)
        {
            if (e.Key == System.Windows.Input.Key.P) { SetAnnotationTool(false); e.Handled = true; return; }
            if (e.Key == System.Windows.Input.Key.H) { SetAnnotationTool(true); e.Handled = true; return; }
            if (e.Key == System.Windows.Input.Key.E) { SetAnnotationEraser(); e.Handled = true; return; }
        }
        base.OnPreviewKeyDown(e);
    }
    protected override void OnClosed(EventArgs e)
    {
        PenShadowSettings.Changed -= PenShadowChanged;
        FinishLiveStroke();
        _annotationFadeTimer?.Stop();
        if (AnnotationToolsOpen) _annotationBoard.Dismiss();
        _annotationBoard.HoldChanged -= AnnotationBoard_HoldChanged;
        _annotationBoard.Dismissed -= HideAnnotationLayer;
        _annotationBoard.StrokeStarted -= CancelAnnotationFade;
        _annotationBoard.StrokeFinished -= RestartAnnotationHold;
        _annotationBoard.ClearRequested -= AnnotationBoard_ClearRequested;
        _annotationBoard.ClearCancelled -= AnnotationBoard_ClearCancelled;
        _annotationBoard.Cleared -= AnnotationBoard_Cleared;
        _annotationBoard.ZonesChanged -= RenderZones;
        InkSurface?.BeginAnimation(OpacityProperty,null);
        _engine.Changed-=Update;
        _catalog.Changed-=CatalogChanged;
        _scorebugView.Dispose();
        base.OnClosed(e);
    }

    /// <summary>Draws the saved clip drawing as vectors in the output's own coordinate space.</summary>
    sealed class ClipAnnotationHost : FrameworkElement
    {
        AnnotationDocument? _document;
        int _frame;
        int _cameraIndex = -1;
        bool _dirty = true;

        public AnnotationDocument? Document
        {
            get => _document;
            set { if (!ReferenceEquals(_document, value)) { _document = value; _dirty = true; } }
        }

        public int Frame
        {
            get => _frame;
            set { if (_frame != value) { _frame = value; _dirty = true; } }
        }

        public int CameraIndex
        {
            get => _cameraIndex;
            set { if (_cameraIndex != value) { _cameraIndex = value; _dirty = true; } }
        }

        public bool NeedsRefresh => _dirty;

        public void Refresh()
        {
            _dirty = false;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            _dirty = false;
            if (_document is null || ActualWidth <= 0 || ActualHeight <= 0) return;
            AnnotationRenderer.Draw(dc, _document, _frame, _cameraIndex, ActualWidth, ActualHeight,
                includeShadow: true, backdrop: null);
        }
    }
}
