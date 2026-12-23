using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// Stream Studio previews the configured display or channel and hands that composed output to a
/// third-party RTMP provider through ffmpeg. There is deliberately no camera monitor here: the
/// picture is exactly the display the venue is showing, plus its assigned overlay.
/// </summary>
public sealed class LiveBookWindow : Window
{
    readonly ScorebugCatalog _catalog;
    readonly GameEngine _engine;
    readonly MediaPlayback? _playback;
    readonly MediaSession? _session;
    readonly VenueStore _venue;
    readonly string _theme;
    readonly Action? _openGraphics;
    readonly BroadcastHeadend _headend = BroadcastHeadend.Shared;
    // The render timer follows the picture. While it is live or being pushed it runs at 30 frames a
    // second; idle it runs slower. Every frame is a full rasterise of the stage on the dispatcher, so
    // asking for sixty of them starved the audience output and the program preview, which share the
    // same thread. Thirty is smooth on a stream and leaves the show its own frames.
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(100) };
    // The live picture is paced by the compositor instead of by a timer. A DispatcherTimer that asks
    // for 16 ms drifts to 30 frames a second on a busy machine, because each late tick is delayed
    // behind whatever the window is doing; the render loop now runs on the frame clock, which is
    // what the delivered stream was missing.
    long _lastVsyncTicks;
    // Frames are still painted while the studio is idle at a sixth of the rate, so a page opened
    // before Go live shows the picture instead of sitting on CONNECTING TO THE PROGRAMME.
    int _idleTick;
    readonly Grid _stage = new() { Background = Brushes.Black, ClipToBounds = true };
    // The delivered picture is rendered into this one target, frame after frame.
    readonly FrameSurface _mainFrame = new();
    // The window paints this brush of the stage, so the stage itself can stay out of the window tree.
    System.Windows.Shapes.Rectangle? _previewFill;
    readonly TextBlock _displayBadge = new()
    {
        FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Brushes.White,
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(12), Padding = new Thickness(8, 3, 8, 3)
    };
    readonly TextBlock _displayCaption = new()
    {
        FontSize = 10, Foreground = new SolidColorBrush(Color.FromRgb(0xE6, 0xED, 0xF5)),
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(12), Padding = new Thickness(8, 4, 8, 4)
    };
    readonly ComboBox _sourceBox = new() { MinHeight = 30, Margin = new Thickness(0, 0, 0, 7) };
    readonly ComboBox _layoutBox = new() { MinHeight = 30, Margin = new Thickness(0, 0, 0, 7) };
    readonly ComboBox _providerBox = new() { MinHeight = 28, Margin = new Thickness(0, 0, 0, 5) };
    readonly TextBox _serverInput = new() { MinHeight = 27, Margin = new Thickness(0, 0, 0, 5), FontFamily = new FontFamily("Consolas"), FontSize = 10 };
    readonly TextBox _streamKeyInput = new() { MinHeight = 27, Margin = new Thickness(0, 0, 0, 5), FontFamily = new FontFamily("Consolas"), FontSize = 10 };
    readonly TextBlock _pushState = new() { FontSize = 9, Foreground = new SolidColorBrush(Color.FromRgb(0x93, 0xA0, 0xB2)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
    readonly Button _pushButton = new() { Content = "Push to provider", MinHeight = 28, Margin = new Thickness(0, 3, 0, 0) };
    readonly StreamPushService _push = new();
    // True while the picture must run at full rate: either the local stream is on air or a provider
    // push is sending it.
    bool Live => _running || _push.IsRunning;
    // Thirty pictures a second while live, ten while the studio is only watching. See _tick: sixty
    // full-HD rasterises a second were what made the program preview stutter.
    void SyncRenderRate() => _tick.Interval = TimeSpan.FromMilliseconds(Live ? 33 : 100);
    // One encoder task per stream at a time. A newer picture replaces an old one instead of queueing
    // behind it, so a slow encode costs a frame, not a growing delay.
    readonly object _encodeGate = new();
    readonly HashSet<string> _encoding = new(StringComparer.OrdinalIgnoreCase);
    long _encodeDropped;
    bool _lastLive;
    bool _ffmpegPrefetch;
    readonly UserPreferences _preferences = PreferencesStore.Load();
    readonly TextBlock _layoutInfo = new() { FontSize = 10, Foreground = new SolidColorBrush(Color.FromRgb(0x93, 0xA0, 0xB2)), TextWrapping = TextWrapping.Wrap };
    // A direct look at the chosen overlay, even before the camera picture arrives or while the
    // scorebug is switched off. Without this Live Book read as a camera monitor with no graphics.
    readonly Image _layoutThumb = new() { Height = 118, Stretch = Stretch.Uniform, Margin = new Thickness(0, 5, 0, 5) };
    // What the audience output shows when Camera Switch has taken a camera full-frame to this
    // display. It sits above the layout in the stage, so the provider stream and its preview carry
    // the same picture as the desktop audience window.
    readonly Image _routedCamera = new() { Stretch = Stretch.UniformToFill, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    (CameraFeed? Feed, Action<BitmapSource>? Handler) _routedFeed;
    int? _routedCameraIndex;
    readonly TextBlock _stats = new() { FontFamily = new FontFamily("Consolas"), FontSize = 10, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _status = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _streamUrl = new() { FontFamily = new FontFamily("Consolas"), FontSize = 10, TextWrapping = TextWrapping.Wrap };
    readonly Button _runButton = new() { Content = "Go live", MinHeight = 36, MinWidth = 94 };
    readonly Button _scorebugButton = new() { Content = "Scorebug ON", MinHeight = 30, MinWidth = 106 };
    readonly StackPanel _destinationPanel = new();
    readonly List<(BroadcastDestination Destination, TextBlock State, TextBlock Url)> _destinationRows = [];
    ScorebugCanvasView? _overlay;
    // Stream Studio used its own copy of the venue state. The audience output renders a clone that
    // follows the engine, and a paused clip's frame lives in that clone, so the studio now paints
    // from the same kind of state instead of the raw engine.
    GameState _displayState;
    // Extra streams, each with its own picture. A stream entry is an ordinary stream destination,
    // so the local headend already gives it its own URL, and its layout pin lives beside it.
    readonly StackPanel _streamsPanel = new();
    readonly Dictionary<string, ExtraFrame> _extraFrames = [];
    readonly Dictionary<string, string> _streamPins = LoadStreamPins();
    bool _running;
    bool _rendering;
    // The raster a provider push was started at, so a display/canvas size change restarts the
    // encoder at the new pixel size instead of keeping the old scale limit.
    int _pushWidth, _pushHeight;
    string _pushStreamId = "";
    string _pushFfmpeg = "";
    long _frames;
    long _dropped;
    double _renderMs;
    bool _refreshingSource;
    DateTime _lastRender = DateTime.UtcNow;

    static readonly (string Name, string Server)[] Providers =
    [
        ("Custom RTMP", ""),
        ("YouTube", "rtmp://a.rtmp.youtube.com/live2"),
        ("Twitch", "rtmp://live.twitch.tv/app"),
        ("Facebook", "rtmps://live-api-s.facebook.com:443/rtmp/"),
        ("Kick", "rtmps://fa723fc1b171.global-contribute.live-video.net/app")
    ];

    sealed record SourceChoice(string DisplayId, string LayoutId, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record CameraChoice(int Index, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record LayoutChoice(string? LayoutId, string Label)
    {
        public override string ToString() => Label;
    }

    readonly record struct ExtraFrame(Grid Stage, ScorebugCanvasView View, string Key, FrameSurface Surface);

    /// <summary>
    /// One render target, reused for every frame of one picture. Building a 1920 × 1080 or 4K
    /// <see cref="RenderTargetBitmap"/> for every frame meant allocating and clearing the whole
    /// target 30–60 times a second; the target is now rebuilt only when the raster changes.
    /// </summary>
    sealed class FrameSurface
    {
        RenderTargetBitmap? _bitmap;
        int _width, _height;

        public RenderTargetBitmap Take(int width, int height)
        {
            if (_bitmap is null || _width != width || _height != height)
            {
                _bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                _width = width;
                _height = height;
            }
            // Without this the previous picture would show through every transparent part of the
            // stage when it is rendered into the same target again.
            _bitmap.Clear();
            return _bitmap;
        }
    }

    static string StreamPinsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScorePlus", "streams.json");

    static Dictionary<string, string> LoadStreamPins()
    {
        try
        {
            if (!File.Exists(StreamPinsPath)) return new Dictionary<string, string>();
            return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(StreamPinsPath))
                ?? new Dictionary<string, string>();
        }
        catch { return new Dictionary<string, string>(); }
    }

    void SaveStreamPins()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StreamPinsPath)!);
            File.WriteAllText(StreamPinsPath, JsonSerializer.Serialize(_streamPins));
        }
        catch { }
    }

    public LiveBookWindow(ScorebugCatalog catalog, GameEngine engine, MediaPlayback? playback,
        MediaSession? session, VenueStore venue, string theme = "Dark", Action? openGraphics = null)
    {
        _catalog = catalog;
        _engine = engine;
        _displayState = engine.CloneState();
        _playback = playback;
        _session = session;
        _venue = venue;
        _theme = theme;
        _openGraphics = openGraphics;
        Current = this;
        Title = "ScorePlus — Stream Studio Disclaimer";
        Width = 1220;
        Height = 820;
        MinWidth = 940;
        MinHeight = 650;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(0x0E, 0x12, 0x18));
        Foreground = new SolidColorBrush(Color.FromRgb(0xF4, 0xF7, 0xFB));
        Content = BuildChrome();
        Panel.SetZIndex(_routedCamera, 20);
        _stage.Children.Add(_routedCamera);
        CameraRouting.Changed += ApplyRoutedCamera;
        ThemeManager.Apply(this, theme);
        WindowOwnerGuard.Attach(this);
        _runButton.Click += (_, _) => ToggleRunning();
        _scorebugButton.Click += (_, _) => ToggleScorebug();
        _layoutBox.SelectionChanged += (_, _) => SelectLayout();
        _sourceBox.SelectionChanged += (_, _) => SelectSource();
        _providerBox.SelectionChanged += (_, _) => ProviderChanged();
        _pushButton.Click += (_, _) => TogglePush();
        _engine.Changed += EngineChanged;
        _catalog.Changed += CatalogChanged;
        PreviewSync.Changed += SharedPreviewChanged;
        _tick.Tick += (_, _) => Render();
        CompositionTarget.Rendering += OnVsync;
        // A running push is not a property of this window. Closing the studio while it sends must
        // not drop the stream, so the window hides and keeps rendering; the same button brings it
        // back with the push already running.
        Closing += (_, e) =>
        {
            // Closing the whole program must close Stream Studio for real. Only the window's own X
            // keeps a running push alive in the background.
            if (App.IsShuttingDown || !_push.IsRunning) return;
            e.Cancel = true;
            Hide();
            _status.Text = "STREAM KEPT RUNNING · the provider push continues while Stream Studio is hidden. Open Stream Studio again to bring it back.";
        };
        Loaded += (_, _) =>
        {
            RefreshSources();
            RefreshLayouts();
            BindDestinations();
            BindStreams();
            RefreshProvider();
            _tick.Start();
        };
        Closed += (_, _) =>
        {
            if (ReferenceEquals(Current, this)) Current = null;
            _tick.Stop();
            CompositionTarget.Rendering -= OnVsync;
            CameraRouting.Changed -= ApplyRoutedCamera;
            DetachRoutedCamera();
            _engine.Changed -= EngineChanged;
            _catalog.Changed -= CatalogChanged;
            PreviewSync.Changed -= SharedPreviewChanged;
            foreach (var destination in _venue.State.Broadcast.Destinations.Where(item => item.Kind == BroadcastDestinationKind.Stream))
                _headend.Unregister(destination.Id);
            _push.Dispose();
            foreach (var extra in _extraFrames.Values) extra.View.Dispose();
            _extraFrames.Clear();
            _overlay?.Dispose();
        };
    }

    /// <summary>The open Stream Studio, if any. A hidden one keeps a provider push alive, so a
    /// switcher Stream Start reuses it instead of starting a second stream.</summary>
    public static LiveBookWindow? Current { get; private set; }

    public bool IsLive => _running;
    /// <summary>True while the provider push (ffmpeg) is sending the programme.</summary>
    public bool IsPushing => _push.IsRunning;
    public long RenderedFrames => _frames;
    public double LastRenderMilliseconds => _renderMs;
    public string StreamUrl => _headend.StreamUrl(FirstStreamDestination().Id);

    UIElement BuildChrome()
    {
        var root = new Grid { Margin = new Thickness(12) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new DockPanel { Margin = new Thickness(2, 0, 2, 10), LastChildFill = true };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _runButton.Margin = new Thickness(0, 0, 6, 0);
        actions.Children.Add(_runButton);
        var close = new Button { Content = "Close", MinHeight = 36, MinWidth = 70 };
        close.Click += (_, _) => Close();
        actions.Children.Add(close);
        DockPanel.SetDock(actions, Dock.Right);
        header.Children.Add(actions);
        var title = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x38, 0xD7, 0xA3)),
            CornerRadius = new CornerRadius(4), Padding = new Thickness(7, 4, 7, 4), Margin = new Thickness(0, 0, 9, 0),
            Child = new TextBlock { Text = "LIVE", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Brushes.Black }
        });
        title.Children.Add(new TextBlock { Text = "STREAM STUDIO DISCLAIMER · DISPLAY OUTPUT", FontSize = 17, FontWeight = FontWeights.Bold });
        title.Children.Add(new TextBlock
        {
            Text = "   configured display, channel and provider output", Foreground = new SolidColorBrush(Color.FromRgb(0x93, 0xA0, 0xB2)),
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(title);
        root.Children.Add(header);

        var disclaimer = new Border
        {
            Name = "StreamDisclaimer", Margin = new Thickness(2, 0, 2, 10), Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1)
        };
        disclaimer.SetResourceReference(Border.BackgroundProperty, "OperatorInputBrush");
        disclaimer.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        var disclaimerRow = new StackPanel { Orientation = Orientation.Horizontal };
        var warningBar = new Border
        {
            Width = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 10, 0),
            Background = new SolidColorBrush(Color.FromRgb(0xE0, 0x9A, 0x3C))
        };
        ThemeManager.SetSkipTheme(warningBar, true);
        disclaimerRow.Children.Add(warningBar);
        var disclaimerText = new TextBlock
        {
            Text = "STREAM STUDIO DISCLAIMER · Stream Studio is very broken and should only be used for testing.",
            FontSize = 12, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        disclaimerText.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        disclaimerRow.Children.Add(disclaimerText);
        disclaimer.Child = disclaimerRow;
        Grid.SetRow(disclaimer, 1);
        root.Children.Add(disclaimer);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        var stageFrame = new Grid { Background = Brushes.Black, ClipToBounds = true };
        // The stage is never a child of this window. It is laid out and rendered at the output
        // raster, and the preview shows it through a brush. While it was a child, the window's own
        // layout slot and clip moved and cut it, so a delivered frame carried the picture small in
        // the top-left of a black canvas.
        _previewFill = new System.Windows.Shapes.Rectangle
        {
            Fill = new VisualBrush(_stage) { Stretch = Stretch.Uniform },
            Stretch = Stretch.Uniform
        };
        stageFrame.Children.Add(_previewFill);
        stageFrame.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x05, 0x08, 0x0C)),
            CornerRadius = new CornerRadius(4), Padding = new Thickness(9, 4, 9, 4),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(12), Child = _displayBadge
        });
        stageFrame.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x05, 0x08, 0x0C)),
            CornerRadius = new CornerRadius(4), Padding = new Thickness(9, 5, 9, 5),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(12), Child = _displayCaption
        });
        var stageCard = new Border
        {
            Background = Brushes.Black, BorderBrush = new SolidColorBrush(Color.FromRgb(0x2B, 0x35, 0x42)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9), ClipToBounds = true,
            Child = stageFrame
        };
        body.Children.Add(stageCard);
        var side = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(12) };
        side.SetResourceReference(Border.BackgroundProperty, "OperatorPanelBrush");
        Grid.SetColumn(side, 2);
        var panel = new StackPanel();
        panel.Children.Add(Section("DISPLAY / CHANNEL ASSIGNMENT"));
        panel.Children.Add(_sourceBox);
        panel.Children.Add(Section("PROGRAMME LAYOUT"));
        panel.Children.Add(_layoutBox);
        panel.Children.Add(_layoutInfo);
        panel.Children.Add(new Border
        {
            Background = Brushes.Black, BorderBrush = new SolidColorBrush(Color.FromRgb(0x2B, 0x35, 0x42)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), ClipToBounds = true,
            Child = _layoutThumb
        });
        panel.Children.Add(_scorebugButton);
        panel.Children.Add(Section("LOCAL STREAM"));
        panel.Children.Add(_streamUrl);
        var copyStream = new Button { Content = "Copy stream URL", MinHeight = 30, Margin = new Thickness(0, 5, 0, 0) };
        copyStream.Click += (_, _) => Copy(_streamUrl.Text);
        panel.Children.Add(copyStream);
        var watch = new Button { Content = "Open browser player", MinHeight = 30, Margin = new Thickness(0, 3, 0, 0) };
        watch.ToolTip = "A letterboxed player page that never shows an endless transferring-data status";
        watch.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(_headend.PlayerUrl(FirstStreamDestination().Id)) { UseShellExecute = true }); }
            catch (Exception ex) { _status.Text = "PLAYER · could not open a browser: " + ex.Message; }
        };
        panel.Children.Add(watch);
        panel.Children.Add(Section("DESTINATIONS"));
        panel.Children.Add(_destinationPanel);
        panel.Children.Add(Section("STREAMS · ONE PICTURE EACH"));
        panel.Children.Add(_streamsPanel);
        var addStream = new Button { Content = "Add stream", MinHeight = 28, Margin = new Thickness(0, 2, 0, 0) };
        addStream.ToolTip = "Adds a second stream with its own URL and its own layout";
        addStream.Click += (_, _) => AddStream();
        panel.Children.Add(addStream);
        panel.Children.Add(Section("3RD-PARTY PROVIDER"));
        panel.Children.Add(_providerBox);
        panel.Children.Add(FieldLabel("INGEST URL"));
        panel.Children.Add(_serverInput);
        panel.Children.Add(FieldLabel("STREAM KEY"));
        panel.Children.Add(_streamKeyInput);
        var saveProvider = new Button { Content = "Save provider settings", MinHeight = 27, Margin = new Thickness(0, 2, 0, 0) };
        saveProvider.Click += (_, _) => ApplyProvider();
        panel.Children.Add(saveProvider);
        var locateFfmpeg = new Button { Content = "Locate ffmpeg…", MinHeight = 27, Margin = new Thickness(0, 2, 0, 0) };
        locateFfmpeg.ToolTip = "Point ScorePlus at ffmpeg.exe when it is in a custom folder";
        locateFfmpeg.Click += (_, _) => LocateFfmpeg();
        panel.Children.Add(locateFfmpeg);
        panel.Children.Add(_pushButton);
        panel.Children.Add(_pushState);
        panel.Children.Add(Section("FRAME HEALTH"));
        panel.Children.Add(_stats);
        side.Child = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        body.Children.Add(side);
        root.Children.Add(body);
        Grid.SetRow(body, 2);

        var footer = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x17, 0x1C, 0x25)),
            CornerRadius = new CornerRadius(7), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 10, 0, 0),
            Child = _status
        };
        Grid.SetRow(footer, 3);
        root.Children.Add(footer);
        _status.Text = "STREAM STUDIO READY · choose a channel or display, then Go live";
        return root;
    }

    static TextBlock FieldLabel(string text) => new()
    {
        Text = text, FontSize = 8, FontWeight = FontWeights.Bold,
        Foreground = new SolidColorBrush(Color.FromRgb(0x6F, 0x7E, 0x91)), Margin = new Thickness(0, 0, 0, 2)
    };

    static TextBlock Section(string text) => new()
    {
        Text = text, FontSize = 10, FontWeight = FontWeights.Bold,
        Foreground = new SolidColorBrush(Color.FromRgb(0x93, 0xA0, 0xB2)),
        Margin = new Thickness(0, 8, 0, 4)
    };

    /// <summary>
    /// The display the stream carries. It is read from the assigned layout first, then from the
    /// destination's display, then from the venue programme. Camera Switch routes a camera per
    /// display, so a wrong display here is why a take never reached the studio.
    /// </summary>
    string CurrentDisplayId()
    {
        if (_catalog.FindDisplayOfLayout(CurrentLayout().Id) is { } byLayout) return byLayout.Id;
        var destination = FirstStreamDestination();
        if (_catalog.FindDisplay(destination.DisplayId) is { } byDestination) return byDestination.Id;
        return _catalog.ActiveDisplay.Id;
    }

    void RefreshSources()
    {
        var stream = FirstStreamDestination();
        var choices = new List<SourceChoice>
        {
            new("", "", "Venue programme (published display)")
        };
        choices.AddRange(_catalog.Displays.Select(display => new SourceChoice(display.Id, "", $"DISPLAY · {display.Name}")));
        // A channel is a display mirror. Streaming it follows that display's published layout;
        // it never carries a private overlay of its own.
        choices.AddRange(_venue.State.Channels.Select(channel => new SourceChoice(
            channel.DisplayId, "", $"CHANNEL · {channel.Name}")));
        var pinned = _venue.State.Broadcast.StreamLayoutId;
        var selected = choices.FirstOrDefault(choice => !string.IsNullOrWhiteSpace(pinned)
                && string.Equals(choice.LayoutId, pinned, StringComparison.OrdinalIgnoreCase)
                && string.Equals(choice.DisplayId, stream.DisplayId, StringComparison.OrdinalIgnoreCase))
            ?? choices.FirstOrDefault(choice => string.IsNullOrWhiteSpace(pinned)
                && string.Equals(choice.DisplayId, stream.DisplayId, StringComparison.OrdinalIgnoreCase))
            ?? choices[0];
        _refreshingSource = true;
        try
        {
            _sourceBox.ItemsSource = choices;
            _sourceBox.SelectedItem = selected;
        }
        finally { _refreshingSource = false; }
    }

    void SelectSource()
    {
        if (_refreshingSource || _sourceBox.SelectedItem is not SourceChoice choice) return;
        var stream = FirstStreamDestination();
        stream.DisplayId = choice.DisplayId;
        _venue.State.Broadcast.StreamLayoutId = choice.LayoutId;
        // Keep the visible layout picker on the same choice as the channel assignment. Without
        // this the old picker selection kept winning in CurrentLayout when a channel carried a
        // pinned overlay.
        if (_layoutBox.ItemsSource is IEnumerable<LayoutChoice> layouts)
            _layoutBox.SelectedItem = layouts.FirstOrDefault(layout =>
                string.Equals(layout.LayoutId ?? "", choice.LayoutId, StringComparison.OrdinalIgnoreCase)) ?? layouts.FirstOrDefault();
        _venue.Save();
        RebuildOverlay();
        _status.Text = string.IsNullOrWhiteSpace(choice.DisplayId)
            ? "SOURCE · venue programme · follows the active display"
            : $"SOURCE · {choice.Label} · assigned to the stream";
    }

    void RefreshProvider()
    {
        var stream = FirstStreamDestination();
        _providerBox.ItemsSource = Providers.Select(provider => provider.Name).ToArray();
        _providerBox.SelectedItem = Providers.FirstOrDefault(provider =>
            string.Equals(provider.Name, stream.Provider, StringComparison.OrdinalIgnoreCase)).Name ?? "Custom RTMP";
        _serverInput.Text = stream.ServerUrl;
        _streamKeyInput.Text = stream.StreamKey;
        var ffmpeg = StreamPushService.FindFfmpeg(_preferences.FfmpegPath);
        if (ffmpeg is null && !_ffmpegPrefetch)
        {
            // Install in the background as soon as the studio opens, so the first push is instant.
            _ffmpegPrefetch = true;
            _ = Task.Run(async () =>
            {
                var installed = await StreamPushService.EnsureFfmpegAsync(_preferences.FfmpegPath).ConfigureAwait(false);
                if (installed is null) return;
                Dispatcher.BeginInvoke(new Action(() => _pushState.Text = $"ffmpeg ready · {installed}"));
            });
        }
        _pushState.Text = ffmpeg is null
            ? "ffmpeg not installed yet · it installs itself in the background"
            : $"ffmpeg ready · {ffmpeg}";
    }

    void LocateFfmpeg()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Locate ffmpeg.exe",
            Filter = "ffmpeg (ffmpeg.exe)|ffmpeg.exe|Programs (*.exe)|*.exe|All files (*.*)|*.*"
        };
        var current = StreamPushService.FindFfmpeg(_preferences.FfmpegPath);
        if (!string.IsNullOrWhiteSpace(current)) dialog.InitialDirectory = Path.GetDirectoryName(current);
        if (dialog.ShowDialog() != true) return;
        if (!string.Equals(Path.GetFileName(dialog.FileName), "ffmpeg.exe", StringComparison.OrdinalIgnoreCase))
        {
            _pushState.Text = "That is not ffmpeg.exe. Choose the encoder itself.";
            return;
        }
        _preferences.FfmpegPath = dialog.FileName;
        try { PreferencesStore.Save(_preferences); } catch { }
        RefreshProvider();
        _pushState.Text = $"ffmpeg ready · {dialog.FileName}";
    }

    void ProviderChanged()
    {
        if (_providerBox.SelectedItem is not string name) return;
        var provider = Providers.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.Ordinal));
        if (provider.Server.Length > 0 && string.IsNullOrWhiteSpace(_serverInput.Text)) _serverInput.Text = provider.Server;
    }

    void ApplyProvider()
    {
        var stream = FirstStreamDestination();
        stream.Provider = _providerBox.SelectedItem as string ?? "Custom RTMP";
        stream.ServerUrl = _serverInput.Text.Trim();
        stream.StreamKey = _streamKeyInput.Text.Trim();
        _venue.Save();
        _pushState.Text = string.IsNullOrWhiteSpace(stream.StreamKey)
            ? "Provider settings saved · add the stream key from the provider dashboard"
            : "Provider settings saved · press Push to provider";
    }

    void TogglePush()
    {
        if (_push.IsRunning) StopProviderPush();
        else StartProviderPush();
    }

    /// <summary>Starts the provider push and returns a one-line status, also shown in the studio.
    /// The switcher's Stream Start binding calls this, so a hardware button starts the same push
    /// as the Push to provider button.</summary>
    public string StartProviderPush()
    {
        if (_push.IsRunning)
        {
            _pushState.Text = "PUSHING · " + (string.IsNullOrWhiteSpace(_push.LastMessage) ? "ffmpeg active" : _push.LastMessage);
            return _pushState.Text;
        }
        // Save the provider fields only when the picker is populated. A studio opened for a
        // hardware start may not have laid out yet, and empty boxes must not wipe the saved keys.
        if (_providerBox.SelectedItem is string) ApplyProvider();
        var stream = FirstStreamDestination();
        if (!_running)
        {
            ToggleRunning();
            if (!_running)
            {
                _pushState.Text = "STREAM ERROR · " + (_headend.Error ?? "the local headend could not start");
                return _pushState.Text;
            }
        }
        // The app installs ffmpeg for itself the first time a push is asked for, so an operator
        // never has to find and install an encoder by hand.
        var ffmpeg = StreamPushService.FindFfmpeg(_preferences.FfmpegPath);
        if (ffmpeg is null)
        {
            _pushState.Text = "Installing ffmpeg (one time)…";
            ffmpeg = StreamPushService.EnsureFfmpeg(_preferences.FfmpegPath);
            if (ffmpeg is null)
            {
                _pushState.Text = "PUSH ERROR · " + (StreamPushService.InstallError ?? "ffmpeg could not be installed");
                return _pushState.Text;
            }
        }
        _pushState.Text = $"ffmpeg ready · {ffmpeg}";
        var pushLayout = CurrentLayout();
        var pushDisplay = _catalog.FindDisplayOfLayout(pushLayout.Id)?.Id ?? CurrentDisplayId();
        var (pushWidth, pushHeight) = StreamFrameSize(pushDisplay, pushLayout);
        if (_push.Start(_headend.LocalStreamUrl(stream.Id), _headend.LocalAudioUrl(stream.Id), stream.ServerUrl, stream.StreamKey, ffmpeg, pushWidth, pushHeight))
        {
            _pushStreamId = stream.Id;
            _pushWidth = pushWidth;
            _pushHeight = pushHeight;
            _pushFfmpeg = ffmpeg;
            _pushButton.Content = "Stop provider push";
            _pushState.Text = $"PUSHING · {stream.Provider} · programme audio · {pushWidth}×{pushHeight}";
        }
        else
        {
            _pushButton.Content = "Push to provider";
            _pushState.Text = "PUSH ERROR · " + (_push.Error ?? "unknown error");
        }
        return _pushState.Text;
    }

    /// <summary>Stops the provider push and returns a one-line status for the switcher.</summary>
    public string StopProviderPush()
    {
        if (!_push.IsRunning)
        {
            _pushState.Text = "Provider push is not running.";
            return "STREAM · no provider push running";
        }
        _push.Stop();
        _pushStreamId = "";
        _pushWidth = _pushHeight = 0;
        _pushButton.Content = "Push to provider";
        _pushState.Text = "Provider push stopped.";
        return "STREAM · provider push stopped";
    }

    /// <summary>
    /// Restarts a running provider push when the display or layout size changes, so the encoder
    /// follows the new pixel dimensions and bitrate instead of keeping its first raster.
    /// </summary>
    void SyncPushRaster()
    {
        if (!_push.IsRunning || _pushStreamId.Length == 0 || _pushWidth <= 0) return;
        var stream = _venue.State.Broadcast.Destinations.FirstOrDefault(item =>
            string.Equals(item.Id, _pushStreamId, StringComparison.OrdinalIgnoreCase));
        if (stream is null) return;
        var layout = CurrentLayout();
        var displayId = _catalog.FindDisplayOfLayout(layout.Id)?.Id ?? CurrentDisplayId();
        var (width, height) = StreamFrameSize(displayId, layout);
        if (width == _pushWidth && height == _pushHeight) return;
        if (string.IsNullOrWhiteSpace(_pushFfmpeg)) return;
        if (_push.Start(_headend.LocalStreamUrl(stream.Id), _headend.LocalAudioUrl(stream.Id), stream.ServerUrl, stream.StreamKey, _pushFfmpeg, width, height))
        {
            _pushWidth = width;
            _pushHeight = height;
            _pushState.Text = $"PUSHING · {stream.Provider} · programme audio · {width}×{height}";
        }
        else
        {
            _pushStreamId = "";
            _pushButton.Content = "Push to provider";
            _pushState.Text = "PUSH ERROR · " + (_push.Error ?? "unknown error");
        }
    }

    void RefreshPushState()
    {
        if (_push.IsRunning)
        {
            _pushState.Text = "PUSHING · " + (string.IsNullOrWhiteSpace(_push.LastMessage) ? "ffmpeg active" : _push.LastMessage);
            return;
        }
        if (!string.IsNullOrWhiteSpace(_push.Error))
        {
            _pushState.Text = "PUSH ERROR · " + _push.Error;
            _pushButton.Content = "Push to provider";
        }
    }

    void RefreshLayouts()
    {
        var previous = (_layoutBox.SelectedItem as LayoutChoice)?.LayoutId
            ?? (_venue.State.Broadcast.StreamLayoutId is { Length: > 0 } pinned ? pinned : null);
        var choices = new List<LayoutChoice> { new(null, "Venue programme (published)") };
        choices.AddRange(_catalog.Displays.SelectMany(display => display.Layouts)
            .Select(layout => new LayoutChoice(layout.Id, $"{layout.Name} · {layout.Id[..Math.Min(6, layout.Id.Length)]}")));
        _layoutBox.ItemsSource = choices;
        _layoutBox.SelectedItem = choices.FirstOrDefault(choice => string.Equals(choice.LayoutId, previous, StringComparison.OrdinalIgnoreCase)) ?? choices[0];
        RebuildOverlay();
    }

    void SelectLayout()
    {
        if (_layoutBox.SelectedItem is not LayoutChoice choice) return;
        _venue.State.Broadcast.StreamLayoutId = choice.LayoutId ?? "";
        _venue.Save();
        RebuildOverlay();
    }

    void ToggleScorebug()
    {
        _venue.State.Broadcast.StreamScorebug = !_venue.State.Broadcast.StreamScorebug;
        _venue.Save();
        _scorebugButton.Content = _venue.State.Broadcast.StreamScorebug ? "Scorebug ON" : "Scorebug OFF";
        // The monitor always shows the composed picture so the operator can see and position the
        // graphic. The ON/OFF switch only decides whether the stream itself includes it.
        RebuildOverlay();
    }

    ScorebugLayout CurrentLayout()
    {
        // The saved channel assignment is authoritative. The picker is kept in step by SelectSource,
        // but a stale picker must never silently override a channel's pinned overlay.
        if (_venue.State.Broadcast.StreamLayoutId is { Length: > 0 } assigned
            && _catalog.FindLayout(assigned) is { } assignedLayout)
            return assignedLayout;
        if (_layoutBox.SelectedItem is LayoutChoice { LayoutId: { Length: > 0 } pinned }
            && _catalog.FindLayout(pinned) is { } pinnedLayout)
            return pinnedLayout;
        var stream = FirstStreamDestination();
        // The audience window paints the display's published composite, which is every pinned layout
        // stacked in order. Reading only the first laid-out page left the stream a page behind.
        if (!string.IsNullOrWhiteSpace(stream.DisplayId) && _catalog.FindDisplay(stream.DisplayId) is { } display)
            return _catalog.PublishedCompositeOf(display.Id);
        return _catalog.PublishedCompositeOf(_catalog.ActiveDisplay.Id);
    }

    void RebuildOverlay()
    {
        if (_overlay is not null)
        {
            _stage.Children.Remove(_overlay);
            _overlay.Dispose();
            _overlay = null;
        }
        var layout = CurrentLayout();
        // Same inputs as the audience output: the display's state, the published composite, the
        // display id (so routing and per-display values match) and on-air video. That is what makes
        // a paused clip show the same thumbnail here as on the audience window.
        _overlay = new ScorebugCanvasView(_catalog, _engine,
            stateProvider: () => _displayState,
            playback: _playback,
            muteVideo: true,
            layoutProvider: CurrentLayout,
            onAirVideo: true,
            displayId: CurrentDisplayId(),
            liveValues: true,
            transparentBackdrop: true)
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        _overlay.ShowAllLayers();
        _overlay.Visibility = Visibility.Visible;
        // The composed scorebug belongs above the camera, never behind it. Without an explicit
        // z-order it could end up underneath the raw preview and look as if Live Book only showed
        // a camera.
        Panel.SetZIndex(_overlay, 10);
        _stage.Children.Add(_overlay);
        // The routed camera belongs above the scorebug in the stage, exactly as it sits above the
        // graphic in the audience window, so a camera take looks the same in both.
        Panel.SetZIndex(_routedCamera, 20);
        // The large monitor is the configured display, so its own backdrop is part of the picture.
        // A transparent layout would otherwise preview on black and hide the display's color.
        _stage.Background = StageBrush(layout.Background);
        _scorebugButton.Content = _venue.State.Broadcast.StreamScorebug ? "Scorebug ON" : "Scorebug OFF";
        var display = _catalog.FindDisplayOfLayout(layout.Id)?.Name ?? _catalog.ActiveDisplay.Name;
        _displayBadge.Text = $"DISPLAY · {display}";
        _displayCaption.Text = $"{layout.Name} · {layout.Width}×{layout.Height} · "
            + (string.IsNullOrWhiteSpace(_venue.State.Broadcast.StreamLayoutId) ? "follows venue programme" : "assigned to stream")
            + (_venue.State.Broadcast.StreamScorebug ? " · SCOREBUG ON" : " · SCOREBUG OFF");
        _layoutInfo.Text = $"{layout.Name} · {layout.Width}×{layout.Height} · "
            + (string.IsNullOrWhiteSpace(_venue.State.Broadcast.StreamLayoutId) ? "follows venue programme" : "pinned for the stream")
            + (_venue.State.Broadcast.StreamScorebug ? "" : " · SCOREBUG OFF");
        _layoutThumb.Source = Thumbnail(layout, 320, 180);
        _streamUrl.Text = _headend.StreamUrl(FirstStreamDestination().Id);
        ApplyRoutedCamera();
    }

    /// <summary>
    /// Mirrors Camera Switch's full-frame routing into the stream stage: when the selected
    /// display has a routed camera, the camera picture replaces the layout until the switch returns
    /// to live. The preview and the delivered frames are rendered from this same stage.
    /// </summary>
    void ApplyRoutedCamera()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(ApplyRoutedCamera); return; }
        var index = CameraRouting.CameraFor(CurrentDisplayId());
        if (index == _routedCameraIndex) return;
        DetachRoutedCamera();
        _routedCameraIndex = index;
        _routedCamera.Source = null;
        _routedCamera.Visibility = Visibility.Collapsed;
        if (index is null) return;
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
        _routedCameraIndex = null;
    }

    ImageSource Thumbnail(ScorebugLayout layout, int width, int height)
    {
        try
        {
            var view = new ScorebugCanvasView(_catalog, _engine, stateProvider: () => _engine.State,
                playback: null, layoutProvider: () => layout)
            {
                Width = width, Height = height
            };
            view.ShowAllLayers();
            view.Measure(new Size(width, height));
            view.Arrange(new Rect(0, 0, width, height));
            view.UpdateLayout();
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(view);
            bitmap.Freeze();
            view.Dispose();
            return bitmap;
        }
        catch { return new DrawingImage(); }
    }

    string DisplayNameFor(ScorebugLayout layout) =>
        _catalog.FindDisplayOfLayout(layout.Id)?.Name ?? _catalog.ActiveDisplay.Name;

    static Brush StageBrush(string hex)
    {
        try
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            if (color.A == 0) color = Color.FromRgb(0x05, 0x08, 0x0C);
            return new SolidColorBrush(color);
        }
        catch { return new SolidColorBrush(Color.FromRgb(0x05, 0x08, 0x0C)); }
    }

    BroadcastDestination FirstStreamDestination()
    {
        var settings = _venue.State.Broadcast;
        settings.Normalize();
        var stream = settings.Destinations.FirstOrDefault(item => item.Kind == BroadcastDestinationKind.Stream);
        if (stream is not null) return stream;
        stream = new BroadcastDestination { Name = "Stream Studio output", Kind = BroadcastDestinationKind.Stream, Standard = "720p60" };
        settings.Destinations.Add(stream);
        _venue.Save();
        return stream;
    }

    void BindDestinations()
    {
        _destinationPanel.Children.Clear();
        _destinationRows.Clear();
        var settings = _venue.State.Broadcast;
        settings.Normalize();
        foreach (var destination in settings.Destinations)
        {
            var row = new Border
            {
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 5)
            };
            ThemedCard(row);
            var stack = new StackPanel();
            var top = new DockPanel { LastChildFill = true };
            var enabled = new CheckBox { IsChecked = destination.Enabled, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            enabled.Checked += (_, _) => SetDestinationEnabled(destination, true);
            enabled.Unchecked += (_, _) => SetDestinationEnabled(destination, false);
            DockPanel.SetDock(enabled, Dock.Left);
            top.Children.Add(enabled);
            top.Children.Add(new TextBlock { Text = destination.Name, FontWeight = FontWeights.Bold, FontSize = 11 });
            stack.Children.Add(top);
            var state = new TextBlock { Text = destination.StateLabel, FontSize = 9, Foreground = new SolidColorBrush(Color.FromRgb(0x93, 0xA0, 0xB2)) };
            stack.Children.Add(state);
            var url = new TextBlock
            {
                Text = _headend.UrlsFor(destination).FirstOrDefault() ?? "",
                FontFamily = new FontFamily("Consolas"), FontSize = 9, TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(Color.FromRgb(0x7C, 0x8A, 0x9C)), Margin = new Thickness(0, 3, 0, 0)
            };
            stack.Children.Add(url);
            if (destination.Kind == BroadcastDestinationKind.FillKey)
            {
                var keyUrl = new TextBlock
                {
                    Text = _headend.KeyUrl(destination.Id), FontFamily = new FontFamily("Consolas"),
                    FontSize = 9, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(0x7C, 0x8A, 0x9C))
                };
                stack.Children.Add(keyUrl);
            }
            var copy = new Button { Content = "Copy", MinHeight = 24, MinWidth = 48, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 3, 0, 0) };
            copy.Click += (_, _) => Copy(string.Join(Environment.NewLine, _headend.UrlsFor(destination)));
            stack.Children.Add(copy);
            row.Child = stack;
            _destinationPanel.Children.Add(row);
            _destinationRows.Add((destination, state, url));
        }
    }

    void SetDestinationEnabled(BroadcastDestination destination, bool enabled)
    {
        destination.Enabled = enabled;
        _venue.Save();
        if (!enabled) _headend.Unregister(destination.Id);
        else if (_headend.IsRunning) _headend.Register(destination.Id, destination.Name, destination.Kind, CurrentLayout().Name, DisplayNameFor(CurrentLayout()));
    }

    void ToggleRunning()
    {
        _running = !_running;
        if (_running)
        {
            var settings = _venue.State.Broadcast;
            settings.Normalize();
            if (!_headend.Start(settings.PreferredPort))
            {
                _running = false;
                _status.Text = "STREAM ERROR · " + (_headend.Error ?? "the local headend could not start");
                _runButton.Content = "Go live";
                return;
            }
            var stream = FirstStreamDestination();
            stream.Enabled = true;
            _venue.Save();
            BindDestinations();
            foreach (var destination in settings.Destinations.Where(item => item.Enabled))
                _headend.Register(destination.Id, destination.Name, destination.Kind, CurrentLayout().Name, DisplayNameFor(CurrentLayout()));
            _runButton.Content = "Stop stream";
            _status.Text = "STREAM STUDIO ON AIR · " + _headend.StreamUrl(stream.Id) + " · local encoder source";
        }
        else
        {
            _push.Stop();
            _pushStreamId = "";
            _pushWidth = _pushHeight = 0;
            _pushButton.Content = "Push to provider";
            _runButton.Content = "Go live";
            _status.Text = "STREAM STUDIO STOPPED · the last delivered frame remains available until the next start";
        }
        _streamUrl.Text = _headend.StreamUrl(FirstStreamDestination().Id);
    }

    /// <summary>
    /// Renders one delivered frame per display refresh while the picture is live or being pushed.
    /// The floor of 12 ms keeps a 144 Hz monitor from flooding the encoder, and the render guard in
    /// <see cref="Render"/> drops a beat instead of queueing when a frame is slow.
    /// </summary>
    void OnVsync(object? sender, EventArgs e)
    {
        if (!Live) return;
        var now = Stopwatch.GetTimestamp();
        if (_lastVsyncTicks != 0)
        {
            var elapsedMs = (now - _lastVsyncTicks) * 1000.0 / Stopwatch.Frequency;
            // Thirty a second, matching the timer. Rendering every screen refresh at 60 Hz was the
            // other half of what starved the audience output and the program preview.
            if (elapsedMs < 32) return;
        }
        _lastVsyncTicks = now;
        Render();
    }

    void Render()
    {
        if (_rendering) return;
        _rendering = true;
        // The frame rate follows the picture: 60 Hz live or pushing, 30 Hz idle.
        if (Live != _lastLive) { _lastLive = Live; SyncRenderRate(); }
        var hideOverlayForStream = false;
        try
        {
            RefreshDestinationStates();
            RefreshPushState();
            if (Live || _idleTick++ % 6 == 0)
            {
                var clock = Stopwatch.StartNew();
                var layout = CurrentLayout();
                // The Display Studio already decided this display's output. Deliver that raster
                // instead of a hard-coded 1080p, so a QHD or 4K display keeps its detail and a
                // 720p display is never blown up into a soft 1080p frame.
                var mainDisplayId = _catalog.FindDisplayOfLayout(layout.Id)?.Id ?? CurrentDisplayId();
                var (width, height) = StreamFrameSize(mainDisplayId, layout);
                // View size, bitmap size and frame size are one number here: the stage is measured and
                // arranged at the raster, the bitmap is made at the raster, and it is that raster that
                // is sent, so nothing can land in a corner of a larger canvas.
                _stage.Measure(new Size(width, height));
                _stage.Arrange(new Rect(0, 0, width, height));
                _stage.UpdateLayout();
                // The preview keeps the scorebug visible, but a switched-off scorebug must not
                // reach the delivered stream frame.
                if (_overlay is not null)
                {
                    _overlay.Visibility = _venue.State.Broadcast.StreamScorebug ? Visibility.Visible : Visibility.Collapsed;
                    hideOverlayForStream = true;
                    _stage.UpdateLayout();
                }
                // One render target for the life of this raster: making a new one per frame at 4K
                // allocated and cleared a 33 MB surface every frame, which alone could cost more
                // than the encode.
                var bitmap = _mainFrame.Take(width, height);
                bitmap.Render(_stage);
                // Every destination is registered, so its page can ask for a frame at any time.
                // The stage above is the first stream. A second stream has its own picture, so it is
                // rendered from its own layout below instead of being overwritten with this one.
                var streams = StreamDestinations().Where(item => item.Enabled).ToList();
                if (streams.Count > 0) PublishFrame(streams[0].Id, bitmap, width, height);
                RenderExtraStreams(streams.Skip(1).ToList());
                SyncPushRaster();
                _frames++;
                var now = DateTime.UtcNow;
                var interval = Math.Max(0.001, (now - _lastRender).TotalSeconds);
                if (interval > 0.45) _dropped += Math.Max(0, (long)(interval / 0.2) - 1);
                _lastRender = now;
                _renderMs = Math.Round(clock.Elapsed.TotalMilliseconds, 1);
                _headend.NoteRender(_renderMs);
                // The wire picture follows the display's raster, including 4K. The operator asked
                // for the full picture even when it costs more processing, so there is no silent
                // 1080p cap here; the render time is reported instead.
                _stats.Text = $"{width}×{height} · {_renderMs:0.0} ms render\n"
                    + $"{_frames} display frames · {_dropped} dropped · {_encodeDropped} encode skips\n"
                    + $"display {_catalog.FindDisplayOfLayout(CurrentLayout().Id)?.Name ?? _catalog.ActiveDisplay.Name}\n"
                    + $"genlock {_venue.State.Broadcast.GenlockSource}\n"
                    + $"frame interval {interval * 1000:0} ms";
            }
            else
            {
                _stats.Text = "stream idle\n"
                    + $"display {_catalog.FindDisplayOfLayout(CurrentLayout().Id)?.Name ?? _catalog.ActiveDisplay.Name}\n"
                    + $"genlock {_venue.State.Broadcast.GenlockSource}";
            }
        }
        catch (Exception ex)
        {
            _status.Text = "STREAM ERROR · " + ex.Message;
        }
        finally
        {
            if (hideOverlayForStream && _overlay is not null) _overlay.Visibility = Visibility.Visible;
            // The preview is a brush of a stage that no longer has a layout slot of its own, so it
            // is asked to repaint with each delivered frame.
            _previewFill?.InvalidateVisual();
            _rendering = false;
        }
    }

    /// <summary>
    /// Hands one freshly rendered picture to a stream. The pixels are copied off the render target
    /// on this thread and the JPEG is encoded on a worker, so the dispatcher is free to draw the
    /// next frame while the previous one is encoded. That overlap is what lets the delivered stream
    /// run faster than one frame per encode.
    /// </summary>
    void PublishFrame(string id, RenderTargetBitmap source, int width, int height)
    {
        if (width < 2 || height < 2) return;
        // Claim the stream first: a frame that arrives while the previous one is still encoding is
        // dropped, which costs one frame instead of copying 8 MB for nothing.
        lock (_encodeGate)
        {
            if (!_encoding.Add(id)) { _encodeDropped++; return; }
        }
        var stride = width * 4;
        // One pooled buffer per frame, returned only when its encode finishes, so 60 frames a second
        // does not hand the garbage collector hundreds of megabytes a minute.
        var pixels = System.Buffers.ArrayPool<byte>.Shared.Rent(stride * height);
        try
        {
            source.CopyPixels(pixels, stride, 0);
            var picture = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            picture.Freeze();
            Task.Run(() =>
            {
                try
                {
                    // 92 keeps text and logos sharp on a television. The lower setting paid for
                    // sixty frames a second that the render loop can no longer ask for, and it was
                    // the reason a delivered picture looked soft and blocky on a big screen.
                    var encoder = new JpegBitmapEncoder { QualityLevel = 92 };
                    encoder.Frames.Add(BitmapFrame.Create(picture));
                    using var buffer = new MemoryStream();
                    encoder.Save(buffer);
                    _headend.SetFrames(id, new BroadcastRenderResult(buffer.ToArray(), [], [], width, height, _renderMs));
                }
                catch { }
                finally
                {
                    System.Buffers.ArrayPool<byte>.Shared.Return(pixels);
                    lock (_encodeGate) _encoding.Remove(id);
                }
            });
        }
        catch
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(pixels);
            lock (_encodeGate) _encoding.Remove(id);
        }
    }

    List<BroadcastDestination> StreamDestinations()
    {
        var settings = _venue.State.Broadcast;
        settings.Normalize();
        return settings.Destinations.Where(item => item.Kind == BroadcastDestinationKind.Stream).ToList();
    }

    /// <summary>Builds a row for every stream: its name, its layout, its URL and a remove button.</summary>
    void BindStreams()
    {
        _streamsPanel.Children.Clear();
        var streams = StreamDestinations();
        foreach (var stream in streams)
        {
            var card = new Border
            {
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 5)
            };
            ThemedCard(card);
            var stack = new StackPanel();
            var top = new DockPanel { LastChildFill = true };
            if (streams.Count > 1)
            {
                var remove = new Button { Content = "Remove", MinHeight = 22, MinWidth = 58, Margin = new Thickness(5, 0, 0, 0) };
                remove.Click += (_, _) => RemoveStream(stream);
                DockPanel.SetDock(remove, Dock.Right);
                top.Children.Add(remove);
            }
            top.Children.Add(new TextBlock { Text = stream.Name, FontWeight = FontWeights.Bold, FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
            stack.Children.Add(top);
            // A stream follows a channel, a display or one layout. The pin records which kind it is
            // ("channel:" / "display:" / "layout:" + id), so the picture is resolved by kind and a
            // camera route or a per-display value lands on the right display.
            var choices = new List<LayoutChoice> { new(null, "Follow the display's published layout") };
            choices.AddRange(_venue.State.Channels.Select(channel => new LayoutChoice(
                "channel:" + channel.DisplayId, $"CHANNEL · {channel.Name}")));
            choices.AddRange(_catalog.Displays.Select(display => new LayoutChoice(
                "display:" + display.Id, $"DISPLAY · {display.Name} · published layout")));
            choices.AddRange(_catalog.Displays.SelectMany(display => display.Layouts)
                .Select(layout => new LayoutChoice($"layout:{layout.Id}", $"LAYOUT · {layout.Name} · {displayName(layout)}")));
            var picker = new ComboBox { ItemsSource = choices, MinHeight = 26, Margin = new Thickness(0, 4, 0, 0) };
            var pinned = _streamPins.GetValueOrDefault(stream.Id) ?? "";
            picker.SelectedItem = choices.FirstOrDefault(choice => string.Equals(choice.LayoutId ?? "", pinned, StringComparison.OrdinalIgnoreCase)) ?? choices[0];
            picker.SelectionChanged += (_, _) =>
            {
                if (picker.SelectedItem is not LayoutChoice choice) return;
                if (string.IsNullOrWhiteSpace(choice.LayoutId)) _streamPins.Remove(stream.Id);
                else _streamPins[stream.Id] = choice.LayoutId;
                SaveStreamPins();
                _status.Text = $"STREAM · {stream.Name} · " + (string.IsNullOrWhiteSpace(choice.LayoutId) ? "follows the display" : choice.Label);
                _extraFrames.Remove(stream.Id, out var stale);
                stale.View?.Dispose();
                Render();
            };
            stack.Children.Add(picker);
            stack.Children.Add(new TextBlock
            {
                Text = _headend.StreamUrl(stream.Id), FontFamily = new FontFamily("Consolas"), FontSize = 9,
                TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(0x7C, 0x8A, 0x9C)),
                Margin = new Thickness(0, 3, 0, 0)
            });
            card.Child = stack;
            _streamsPanel.Children.Add(card);
        }
        return;

        string displayName(ScorebugLayout layout) => _catalog.FindDisplayOfLayout(layout.Id)?.Name ?? "";
    }

    void AddStream()
    {
        var settings = _venue.State.Broadcast;
        settings.Normalize();
        var count = StreamDestinations().Count + 1;
        var stream = new BroadcastDestination
        {
            Name = $"Stream {count}",
            Kind = BroadcastDestinationKind.Stream,
            Standard = "1080p60",
            DisplayId = CurrentDisplayId(),
            Enabled = true
        };
        settings.Destinations.Add(stream);
        _venue.Save();
        BindDestinations();
        BindStreams();
        if (_headend.IsRunning)
            _headend.Register(stream.Id, stream.Name, stream.Kind, CurrentLayout().Name, DisplayNameFor(CurrentLayout()));
        // Paint the first frame at once. Without this a page opened on the new stream sat on
        // CONNECTING TO THE PROGRAMME until the next live tick, and never at all while idle.
        Render();
        _status.Text = $"STREAM ADDED · {stream.Name} · " + _headend.PlayerUrl(stream.Id)
            + " · choose its channel, display or layout above";
    }

    void RemoveStream(BroadcastDestination stream)
    {
        if (StreamDestinations().Count <= 1) return;
        if (_extraFrames.Remove(stream.Id, out var frame)) frame.View.Dispose();
        _streamPins.Remove(stream.Id);
        SaveStreamPins();
        _headend.Unregister(stream.Id);
        _venue.State.Broadcast.Destinations.Remove(stream);
        _venue.Save();
        BindDestinations();
        BindStreams();
        _status.Text = "STREAM REMOVED · " + stream.Name;
    }

    /// <summary>
    /// Paints every stream after the first from its own layout, at that display's raster (up to 4K).
    /// A cached stage is reused until its layout changes, so a second stream costs one render a
    /// frame rather than a new visual tree.
    /// </summary>
    void RenderExtraStreams(List<BroadcastDestination> streams)
    {
        if (streams.Count == 0)
        {
            foreach (var stale in _extraFrames.Values) stale.View.Dispose();
            _extraFrames.Clear();
            return;
        }
        foreach (var stream in streams)
        {
            // One broken picture must not leave every other stream on CONNECTING, so each stream
            // is rendered and encoded in its own guard.
            try
            {
                var (layout, displayId) = ResolveStreamPicture(stream);
                // Each stream carries the pixel size of the layout it follows (or the display's
                // own canvas), so a stream changes pixels when that display is resized.
                var (width, height) = StreamFrameSize(displayId, layout);
                var key = layout.Id + "|" + displayId + "|" + width + "x" + height;
                if (!_extraFrames.TryGetValue(stream.Id, out var frame) || frame.Key != key)
                {
                    frame.View?.Dispose();
                    _extraFrames.Remove(stream.Id);
                    frame = BuildExtraFrame(layout, displayId, key);
                    _extraFrames[stream.Id] = frame;
                }
                frame.Stage.Measure(new Size(width, height));
                frame.Stage.Arrange(new Rect(0, 0, width, height));
                frame.Stage.UpdateLayout();
                var bitmap = frame.Surface.Take(width, height);
                bitmap.Render(frame.Stage);
                PublishFrame(stream.Id, bitmap, width, height);
            }
            catch (Exception ex)
            {
                _status.Text = $"STREAM · {stream.Name} · {ex.Message}";
            }
        }
    }

    /// <summary>
    /// The picture one stream carries, by the kind of thing it follows: a channel, a whole display
    /// (its published composite) or a single layout. Older saves hold a bare layout id, so that case
    /// is still read.
    /// </summary>
    (ScorebugLayout Layout, string DisplayId) ResolveStreamPicture(BroadcastDestination stream)
    {
        var pin = _streamPins.GetValueOrDefault(stream.Id) ?? "";
        var split = pin.IndexOf(':');
        var kind = split > 0 ? pin[..split] : "";
        var id = split > 0 ? pin[(split + 1)..] : pin;
        if (kind is "channel" or "display" && _catalog.FindDisplay(id) is { } display)
            return (_catalog.PublishedCompositeOf(display.Id), display.Id);
        if (kind == "layout" && _catalog.FindLayout(id) is { } pinned)
            return (pinned, _catalog.FindDisplayOfLayout(pinned.Id)?.Id ?? CurrentDisplayId());
        if (pin.Length > 0 && _catalog.FindLayout(pin) is { } legacy)
            return (legacy, _catalog.FindDisplayOfLayout(legacy.Id)?.Id ?? CurrentDisplayId());
        return (ResolveLayoutFor(stream), _catalog.FindDisplay(stream.DisplayId)?.Id ?? CurrentDisplayId());
    }

    /// <summary>
    /// The frame size one stream carries: the layout's own canvas pixels when a layout is given,
    /// so resizing the display to more or fewer pixels changes the real delivered stream size in
    /// both directions. Only a missing layout falls back to the display's chosen raster. Odd sizes
    /// are made even for the encoder.
    /// </summary>
    (int Width, int Height) StreamFrameSize(string? displayId, ScorebugLayout? layout = null)
    {
        var display = displayId is null ? _catalog.ActiveDisplay : _catalog.FindDisplay(displayId) ?? _catalog.ActiveDisplay;
        layout ??= display is null ? CurrentLayout() : _catalog.PublishedCompositeOf(display.Id);
        return BroadcastStandards.FrameSize(display?.Broadcast, layout);
    }

    /// <summary>Paints a card with the same brushes the rest of the operator chrome uses.</summary>
    static void ThemedCard(Border card)
    {
        card.SetResourceReference(Border.BackgroundProperty, "OperatorSurfaceBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
    }

    ScorebugLayout ResolveLayoutFor(BroadcastDestination stream)
    {
        if (_catalog.FindDisplay(stream.DisplayId) is { } display) return _catalog.PublishedCompositeOf(display.Id);
        return CurrentLayout();
    }

    ExtraFrame BuildExtraFrame(ScorebugLayout layout, string displayId, string key)
    {
        var stage = new Grid { Background = StageBrush(layout.Background), ClipToBounds = true };
        var view = new ScorebugCanvasView(_catalog, _engine,
            stateProvider: () => _displayState,
            playback: _playback,
            muteVideo: true,
            layoutProvider: () => layout,
            onAirVideo: true,
            displayId: displayId,
            liveValues: true)
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        view.ShowAllLayers();
        stage.Children.Add(view);
        return new ExtraFrame(stage, view, key, new FrameSurface());
    }

    void RefreshDestinationStates()
    {
        var settings = _venue.State.Broadcast;
        settings.Normalize();
        foreach (var (destination, state, url) in _destinationRows)
        {
            _headend.RefreshDestination(destination);
            state.Text = destination.StateLabel + " · " + destination.KindLabel;
            url.Text = _headend.UrlsFor(destination).FirstOrDefault() ?? "";
        }
    }

    static void Copy(string text)
    {
        try { Clipboard.SetText(string.IsNullOrWhiteSpace(text) ? "" : text); } catch { }
    }

    void EngineChanged()
    {
        // Keep the studio's copy of the game in step, the same way the audience window does, so a
        // paused clip and its frame read the same in both places.
        _displayState = _engine.CloneState();
    }

    void SharedPreviewChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(SharedPreviewChanged); return; }
        if (PreviewSync.LastChange == PreviewChange.Live) return;
        _overlay?.Rebuild();
        Render();
    }

    void CatalogChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(CatalogChanged); return; }
        if (_layoutBox.SelectedItem is null) RefreshLayouts();
        // A layout edit or a new on-air layout must reach the compositor immediately, not only after
        // the window is reopened.
        _overlay?.Rebuild();
    }
}
