using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// The clip launcher: two independent fill channels with their own pictures, transport and takes,
/// one merged wall of clip and camera thumbnails, and preview/audience monitors for a display or
/// venue channel of the operator's choosing. It is deliberately not a tab inside Live Switch — a
/// replay operator keeps this window open while the director keeps Vision open.
/// </summary>
public sealed class LiveClipsWindow : Window
{
    static readonly List<LiveClipsWindow> OpenWindows = [];
    bool _applyingShared;
    /// <summary>Raised after a local fill, page or target change so Work Together sends it at once.</summary>
    public static event Action? SharedChanged;

    /// <summary>The fill values Work Together shares: loaded/staged clips, cameras, mark-in, selected fill
    /// and how many fill pages are open. The A/B fields stay for older peers; the indexed lists carry
    /// every fill (A..L) on every open page.</summary>
    public sealed class LiveClipsSharedState
    {
        public string EntryA { get; set; } = "";
        public string EntryB { get; set; } = "";
        public string StagedA { get; set; } = "";
        public string StagedB { get; set; } = "";
        public int? CameraA { get; set; }
        public int? CameraB { get; set; }
        public double MarkInA { get; set; }
        public double MarkInB { get; set; }
        public int Target { get; set; }
        public List<string> Entries { get; set; } = [];
        public List<string> Staged { get; set; } = [];
        public List<int?> Cameras { get; set; } = [];
        public List<double> MarkIns { get; set; } = [];
        public int FillPage { get; set; }
        /// <summary>Number of open fill pages (1 = A/B only, up to MaxPages = 6 for A..L). Zero in an older peer means infer.</summary>
        public int PageCount { get; set; }
    }

    public const int FillCount = 12;
    public const int FillsPerPage = 2;
    public const int MaxPages = FillCount / FillsPerPage;
    /// <summary>Maximum fill pages (A..L = six pairs). Kept for older callers that expect the old constant.</summary>
    public const int FillPages = MaxPages;
    int _fillPageCount = 1;
    static string FillLetter(int fill) => ((char)('A' + Math.Clamp(fill, 0, FillCount - 1))).ToString();

    readonly MediaSession? _session;
    readonly MediaPlayback? _playback;
    readonly VenueStore _venue;
    readonly ScorebugCatalog? _catalog;
    readonly GameEngine? _engine;
    readonly BroadcastHeadend _headend = BroadcastHeadend.Shared;
    readonly ClipChannelPlayer[] _channels = Enumerable.Range(0, FillCount)
        .Select(index => new ClipChannelPlayer($"FILL {FillLetter(index)}")).ToArray();
    readonly Image[] _cameraImages = Enumerable.Range(0, FillCount)
        .Select(_ => new Image { Stretch = Stretch.UniformToFill, Visibility = Visibility.Collapsed }).ToArray();
    readonly WrapPanel _clipPanel = new();
    readonly WrapPanel _cameraPanel = new();
    readonly ScrollViewer _wallScroll;
    readonly TextBlock _status = new() { FontSize = 10, Foreground = Solid("#B0B0B0"), TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock[] _channelStatus = Enumerable.Range(0, FillCount)
        .Select(_ => new TextBlock { FontSize = 10, Foreground = Solid("#8DEBCB") }).ToArray();
    readonly TextBlock _onAir = new() { FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Solid("#FF9B9B") };
    readonly Border?[] _badges = new Border?[FillCount];
    readonly TextBlock?[] _badgeTexts = new TextBlock?[FillCount];
    readonly TextBlock _health = new() { FontSize = 9, FontFamily = new FontFamily("Consolas"), Foreground = Solid("#6C7A8C"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12, 0, 0, 0) };
    readonly Border[] _cards = new Border[FillCount];
    readonly WrapPanel _fillPageStrip = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
    readonly StackPanel _cardsHost = new();
    int _fillPage;
    readonly List<(CameraFeed Feed, Action<BitmapSource> Handler)> _cameraHandlers = [];
    readonly (CameraFeed? Feed, Action<BitmapSource>? Handler)[] _channelCameras =
        new (CameraFeed? Feed, Action<BitmapSource>? Handler)[FillCount];
    readonly Action[] _channelChangedHandlers = new Action[FillCount];
    readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(1) };
    // A light preview tick that copies each fill's picture to the shared bus so Multiview and the
    // Show page see the moving clip or camera, not only the still published when it was loaded.
    readonly DispatcherTimer _fillWatch = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly Grid?[] _pictureHosts = new Grid?[FillCount];
    readonly ContentControl _previewHost = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    readonly ContentControl _audienceHost = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    readonly TextBlock _previewLabel = new() { FontSize = 9, FontWeight = FontWeights.Bold, Foreground = Solid("#8DEBCB"), TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _audienceLabel = new() { FontSize = 9, FontWeight = FontWeights.Bold, Foreground = Solid("#FF9B9B"), TextTrimming = TextTrimming.CharacterEllipsis };
    readonly WrapPanel _outputChoices = new() { Margin = new Thickness(0, 6, 0, 0) };
    ScorebugCanvasView? _previewView;
    ScorebugCanvasView? _audienceView;
    string? _outputDisplayId;
    string? _outputChannelId;
    string _outputSignature = "";
    string _outputViewKey = "";
    string _clipSignature = "";
    string _cameraSignature = "";

    /// <summary>One Feed Manager source shown on the Live Clips wall, with its assigned media.</summary>
    sealed class LiveSourceInfo
    {
        public string Name { get; init; } = "";
        /// <summary>The source a take defaults to: a feed name or its master channel (MASTER A/B).</summary>
        public string OutputSource { get; init; } = "";
        public string Detail { get; init; } = "";
        public MediaEntry? Assigned { get; init; }
    }
    int _target;
    DateTime _lastSessionRefresh = DateTime.MinValue;
    DateTime _lastCameraScan = DateTime.MinValue;
    readonly int?[] _cameraIndex = new int?[FillCount];
    // True when the take entry was chosen from a source tile. A source tile already names the
    // assigned source, so the camera route tag must not silently override that default.
    readonly bool[] _sourcePicked = new bool[FillCount];
    readonly MediaEntry?[] _entries = new MediaEntry?[FillCount];
    // What a filled channel will take next. Loading a clip never disturbs a fill that is already
    // on air: the new clip waits here until TAKE.
    readonly MediaEntry?[] _staged = new MediaEntry?[FillCount];
    readonly Button?[] _pauseButtons = new Button?[FillCount];
    readonly UserPreferences _preferences;
    readonly ComboBox[] _tagBoxes = Enumerable.Range(0, FillCount)
        .Select(_ => new ComboBox { FontSize = 9, MinHeight = 24, Margin = new Thickness(0, 4, 0, 0) }).ToArray();
    bool _tagLoading;
    int _onAirFill = -1;
    // Where each fill's loaded clip starts when it goes on air. The scrubber sets it; loading a
    // different clip resets it to the head of the file.
    readonly double[] _markIn = new double[FillCount];
    readonly Slider?[] _markSlider = new Slider?[FillCount];
    readonly TextBlock?[] _markLabel = new TextBlock?[FillCount];
    readonly TextBlock?[] _markLength = new TextBlock?[FillCount];
    bool _markSyncing;

    // Stage 2: frame-anchored telestration over the preview monitor. The layer lives in a fixed
    // 16:9 stage, so a resize never moves a mark off the picture.
    const double DrawFps = 60;
    readonly TelestrationLayer _drawLayer = new()
    {
        Visibility = Visibility.Collapsed, DrawEnabled = false,
        HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch
    };
    readonly Image _stillImage = new()
    {
        Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed, IsHitTestVisible = false
    };
    readonly DispatcherTimer _drawWatch = new() { Interval = TimeSpan.FromMilliseconds(100) };
    TelestrationToolbar? _drawToolbar;
    MediaEntry? _drawEntry;
    MediaEntry? _stillEntry;
    BitmapSource? _stillBitmap;
    string _drawKey = "";
    string _drawPublished = "";
    string _drawAudited = "";
    int _drawFrame = -1;
    bool _drawOn;
    bool _drawLoading;
    bool _drawPublishedRemote;

    static Brush Solid(string hex) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));

    public LiveClipsWindow(MediaSession? session, MediaPlayback? playback, VenueStore venue,
        ScorebugCatalog? catalog = null, GameEngine? engine = null, UserPreferences? preferences = null)
    {
        _session = session;
        OpenWindows.Add(this);
        _playback = playback;
        _venue = venue;
        _catalog = catalog;
        _engine = engine;
        _preferences = preferences ?? PreferencesStore.Load();
        Title = "ScorePlus — Live Clips";
        Width = 1320;
        Height = 900;
        MinWidth = 1040;
        MinHeight = 720;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        // The rest of the operator workspace is neutral black, not navy. The old blue-black
        // background made Live Clips look like a different product beside Vision and the Show page.
        Background = Solid("#0B0B0B");
        Foreground = Solid("#F4F7FB");
        FontFamily = new FontFamily("Segoe UI");
        WindowOwnerGuard.Attach(this);
        WindowKeybinds.Attach(this, WindowKeys.LiveClips, RunWindowShortcut);

        _wallScroll = new ScrollViewer
        {
            Content = BuildWallSections(),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            // Only the clips and cameras wall scrolls; the preview and audience monitors above it
            // stay put. Smooth wheel panning makes a long clip library feel like one page.
            CanContentScroll = false,
            PanningMode = PanningMode.VerticalOnly,
            Focusable = false,
            VerticalAlignment = VerticalAlignment.Stretch
        };

        for (var fill = 0; fill < FillCount; fill++) _cards[fill] = ChannelCard(fill);
        Content = BuildChrome();
        ThemeManager.SetSkipTheme(this, true);
        Panel.SetZIndex(_drawLayer, 20);
        _drawLayer.Status += message => _status.Text = message;
        _drawLayer.Changed += DrawChanged;
        for (var fill = 0; fill < FillCount; fill++)
        {
            var index = fill;
            _channelChangedHandlers[index] = () => ChannelChanged(index);
            _channels[index].Changed += _channelChangedHandlers[index];
        }
        _session?.StateChanged += SessionChanged;
        _session?.ThumbnailReady += ThumbnailReady;
        if (_catalog is not null) _catalog.Changed += CatalogChanged;
        PreviewSync.Changed += SharedPreviewChanged;
        _drawWatch.Tick += (_, _) => UpdateDrawSurface();
        _drawWatch.Start();
        _watch.Tick += (_, _) => RefreshProduction();
        _watch.Start();
        _fillWatch.Tick += (_, _) => PublishFillPreviews();
        _fillWatch.Start();
        Loaded += (_, _) => { RefreshChoices(); ShowFillPage(_fillPage, false); SelectTarget(_target); UpdateOutputSection(); UpdateDrawSurface(); };
        Closed += (_, _) => Shutdown();
        RefreshChoices();
        ShowFillPage(0, false);
        SelectTarget(0);
        RefreshTagBoxes();
        ApplySavedSharedState();
    }

    public ClipChannelPlayer ChannelA => _channels[0];
    public ClipChannelPlayer ChannelB => _channels[1];
    public ClipChannelPlayer ChannelC => _channels[2];
    public ClipChannelPlayer ChannelD => _channels[3];
    public ClipChannelPlayer ChannelFor(int fill) => _channels[Math.Clamp(fill, 0, FillCount - 1)];
    /// <summary>The tag pickers on each fill card, exposed so a check can confirm every fill is offered.</summary>
    public ComboBox TagBoxA => _tagBoxes[0];
    public ComboBox TagBoxB => _tagBoxes[1];
    public ComboBox TagBoxFor(int fill) => _tagBoxes[Math.Clamp(fill, 0, FillCount - 1)];
    public int ClipTileCount => _clipPanel.Children.Count;
    public int CameraTileCount => _cameraPanel.Children.Count;
    public string? TargetChannel => FillLetter(_target);
    public int FillPageNumber => _fillPage + 1;
    public int FillPageCount => _fillPageCount;

    void NotifyShared()
    {
        if (_applyingShared) return;
        try { SharedChanged?.Invoke(); } catch { }
    }

    UIElement BuildFillPageStrip()
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var label = new TextBlock
        {
            Text = "FILLS", FontSize = 9, FontWeight = FontWeights.Bold, Foreground = Solid("#8DEBCB"),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0)
        };
        DockPanel.SetDock(label, Dock.Left);
        row.Children.Add(label);
        row.Children.Add(_fillPageStrip);
        return row;
    }

    void RebuildFillPageStrip()
    {
        _fillPageStrip.Children.Clear();
        for (var page = 0; page < _fillPageCount; page++)
        {
            var number = page;
            var first = page * FillsPerPage;
            var title = $"{page + 1} · {FillLetter(first)}/{FillLetter(first + 1)}";
            var button = new Button
            {
                Content = title, FontSize = 9, FontWeight = FontWeights.Bold, MinHeight = 26,
                Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 4, 0),
                Background = page == _fillPage ? Solid("#123C33") : Solid("#1A1A1A"),
                Foreground = page == _fillPage ? Solid("#8DEBCB") : Solid("#B0B0B0"),
                BorderBrush = page == _fillPage ? Solid("#38D7A3") : Solid("#383838"),
                ToolTip = $"Show fills {FillLetter(first)} and {FillLetter(first + 1)} · nothing goes to air"
            };
            ThemeManager.SetSkipTheme(button, true);
            button.Click += (_, _) => SelectFillPage(number);
            _fillPageStrip.Children.Add(button);
        }
        // The '+' opens the next fill pair (C/D, then E/F, ... up to K/L = 12 fills).
        var add = new Button
        {
            Content = "+", FontSize = 11, FontWeight = FontWeights.Bold, MinHeight = 26, MinWidth = 28,
            Padding = new Thickness(7, 1, 7, 1), Margin = new Thickness(0, 0, 4, 0),
            Background = Solid("#1A1A1A"), Foreground = Solid("#8DEBCB"), BorderBrush = Solid("#38D7A3"),
            IsEnabled = _fillPageCount < MaxPages,
            ToolTip = _fillPageCount < MaxPages
                ? $"Open the next fill pair ({FillLetter(_fillPageCount * FillsPerPage)}/{FillLetter(_fillPageCount * FillsPerPage + 1)})"
                : "All fill pairs A–L are open (maximum 12 fills)"
        };
        ThemeManager.SetSkipTheme(add, true);
        add.Click += (_, _) => AddFillPage();
        _fillPageStrip.Children.Add(add);
    }

    /// <summary>Adds the next pair of fills (up to 12 = A..L) and shows it. Nothing is taken or cleared.</summary>
    public void AddFillPage()
    {
        if (_fillPageCount >= MaxPages)
        {
            _status.Text = $"All {MaxPages} fill pairs are open · A through L (maximum {FillCount} fills)";
            return;
        }
        _fillPageCount++;
        ShowFillPage(_fillPageCount - 1, true);
        var first = _fillPage * FillsPerPage;
        _status.Text = $"FILL PAGE {_fillPage + 1} opened · {FillLetter(first)}/{FillLetter(first + 1)} ready · nothing went to air";
        NotifyShared();
    }

    /// <summary>Shows another open pair of fills (A/B, C/D, ...). Nothing is taken or cleared.</summary>
    public void SelectFillPage(int page)
    {
        var next = Math.Clamp(page, 0, _fillPageCount - 1);
        if (next == _fillPage) return;
        ShowFillPage(next, true);
        _status.Text = $"FILL PAGE {_fillPage + 1} · {FillLetter(_fillPage * FillsPerPage)}/{FillLetter(_fillPage * FillsPerPage + 1)} on the desk · nothing went to air";
        NotifyShared();
    }

    void ShowFillPage(int page, bool selectTarget)
    {
        _fillPage = Math.Clamp(page, 0, _fillPageCount - 1);
        _cardsHost.Children.Clear();
        _cardsHost.Children.Add(_cards[_fillPage * FillsPerPage]);
        _cardsHost.Children.Add(_cards[_fillPage * FillsPerPage + 1]);
        RebuildFillPageStrip();
        var first = _fillPage * FillsPerPage;
        if (selectTarget || _target / FillsPerPage != _fillPage) _target = first;
        HighlightTarget();
    }

    void HighlightTarget()
    {
        for (var fill = 0; fill < FillCount; fill++)
            _cards[fill].BorderBrush = fill == _target ? Solid("#38D7A3") : Brushes.Transparent;
    }

    UIElement BuildChrome()
    {
        var root = new Grid { Margin = new Thickness(12) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new DockPanel { Margin = new Thickness(2, 0, 2, 10), LastChildFill = true };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var returnLive = new Button { Content = "RETURN TO LIVE", MinHeight = 32, MinWidth = 128, Margin = new Thickness(0, 0, 6, 0) };
        returnLive.Click += (_, _) =>
        {
            _session?.ReturnToLive();
            CameraRouting.Clear();
            _onAirFill = -1;
            _onAir.Text = "PROGRAMME · layout returned";
            LiveClipsBus.Shared.SetLive("Layout", null);
            _status.Text = "PROGRAMME · returned to the published layout";
        };
        actions.Children.Add(returnLive);
        // CLEAR takes every clip and replay off the audience output and starts nothing in its place,
        // so the published layout is what the audience sees.
        var clear = new Button
        {
            Content = "CLEAR", MinHeight = 32, MinWidth = 84, Margin = new Thickness(0, 0, 6, 0),
            ToolTip = "Stop clips and replays on the audience output and leave the published layout on screen"
        };
        clear.Click += (_, _) =>
        {
            _session?.LeaveReplay();
            if (_onAirFill >= 0) StopCueForFill(_onAirFill);
            if (_session?.Current is { } currentCue && !currentCue.IsCamera) _session.StopCue(currentCue);
            for (var fill = 0; fill < FillCount; fill++)
            {
                if (FillIsLive(fill)) continue;
                SetBadge(fill, _entries[fill] is null ? "CLEAR" : "PREVIEW",
                    _entries[fill] is null ? "#93A0B2" : "#8DEBCB",
                    _entries[fill] is null ? "#0B0B0B" : "#10231D");
            }
            _onAirFill = -1;
            _onAir.Text = "PROGRAMME · layout";
            LiveClipsBus.Shared.SetLive("Layout", null);
            _playback?.SetPreview(null);
            _status.Text = "PROGRAMME · clips and replays cleared, published layout on screen";
        };
        actions.Children.Add(clear);
        var clearAll = new Button
        {
            Content = "CLEAR ALL", MinHeight = 32, MinWidth = 96, Margin = new Thickness(0, 0, 6, 0),
            ToolTip = "Clear every clip, image, replay, audio, camera and microphone from all live outputs"
        };
        clearAll.Click += (_, _) => ClearAllLiveOutputs();
        actions.Children.Add(clearAll);
        var close = new Button { Content = "Close", MinHeight = 32, MinWidth = 68 };
        close.Click += (_, _) => Close();
        actions.Children.Add(close);
        DockPanel.SetDock(actions, Dock.Right);
        header.Children.Add(actions);
        var title = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(new TextBlock { Text = "LIVE CLIPS", FontSize = 17, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
        header.Children.Add(title);
        root.Children.Add(header);

        var body = new Grid();
        // The body must give its wall a bounded height. Without this row the wall asked for all the
        // height its clip tiles wanted, so the tiles were clipped by the window and the scrollbar
        // never appeared.
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(286) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var channels = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        channels.Children.Add(BuildFillPageStrip());
        channels.Children.Add(_cardsHost);
        body.Children.Add(channels);

        var wall = new Border { Background = Solid("#141414"), CornerRadius = new CornerRadius(9), Padding = new Thickness(9) };
        Grid.SetColumn(wall, 2);
        var wallStack = new Grid();
        wallStack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        wallStack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        wallStack.Children.Add(BuildOutputMonitors());
        Grid.SetRow(_wallScroll, 1);
        wallStack.Children.Add(_wallScroll);
        wall.Child = wallStack;
        body.Children.Add(wall);
        Grid.SetRow(body, 1);
        root.Children.Add(body);

        var footer = new Border { Background = Solid("#141414"), CornerRadius = new CornerRadius(7), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 8, 0, 0) };
        var foot = new DockPanel();
        DockPanel.SetDock(_onAir, Dock.Right);
        _onAir.Margin = new Thickness(12, 0, 0, 0);
        foot.Children.Add(_onAir);
        DockPanel.SetDock(_health, Dock.Right);
        foot.Children.Add(_health);
        foot.Children.Add(_status);
        footer.Child = foot;
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);
        _status.Text = "LIVE CLIPS READY";
        return root;
    }

    /// <summary>Sources and cameras are one wall with a divider, not two modes. Each source tile
    /// loads the media or camera assigned to that Feed Manager source.</summary>
    UIElement BuildWallSections()
    {
        var stack = new StackPanel();
        stack.Children.Add(SectionHeader("SOURCES",
            "Feed Manager sources · click a source to load what it carries · GLOBAL plays in every ordinary source · a master feed drives MASTER A/B"));
        stack.Children.Add(_clipPanel);
        stack.Children.Add(new Border
        {
            Height = 1, Background = Solid("#383838"), Margin = new Thickness(0, 8, 0, 8)
        });
        stack.Children.Add(SectionHeader("CAMERAS"));
        stack.Children.Add(_cameraPanel);
        return stack;
    }

    static UIElement SectionHeader(string title, string? caption = null)
    {
        var panel = new StackPanel { Margin = new Thickness(2, 0, 2, 6) };
        panel.Children.Add(new TextBlock
        {
            Text = title, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Solid("#B0B0B0")
        });
        if (!string.IsNullOrWhiteSpace(caption))
            panel.Children.Add(new TextBlock
            {
                Text = caption, FontSize = 9, Foreground = Solid("#6C7A8C"),
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0)
            });
        return panel;
    }

    /// <summary>The chosen display or venue channel, shown twice: what the preview will look like
    /// and what the audience output is publishing right now.</summary>
    UIElement BuildOutputMonitors()
    {
        var section = new StackPanel { Margin = new Thickness(0, 0, 0, 9) };
        var head = new DockPanel { Margin = new Thickness(2, 0, 2, 5), LastChildFill = true };
        head.Children.Add(new TextBlock
        {
            Text = "PREVIEW + LIVE AUDIENCE", FontSize = 10, FontWeight = FontWeights.Bold,
            Foreground = Solid("#B0B0B0"), VerticalAlignment = VerticalAlignment.Center
        });
        head.Children.Add(new TextBlock
        {
            Text = "choose a display or channel below", FontSize = 9, Foreground = Solid("#6C7A8C"),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
        });
        section.Children.Add(head);
        var monitors = new UniformGrid { Columns = 2 };
        // The still picture and the shared drawing layer sit in the preview stage with the
        // scorebug preview, so a still or a drawing never disturbs the audience monitor.
        var stage = new Grid { Width = 320, Height = 180, Background = Brushes.Black };
        stage.Children.Add(_previewHost);
        stage.Children.Add(_stillImage);
        stage.Children.Add(_drawLayer);
        monitors.Children.Add(OutputMonitor(_previewLabel, stage, "#2B7A62"));
        monitors.Children.Add(OutputMonitor(_audienceLabel, _audienceHost, "#7A2B2B"));
        section.Children.Add(monitors);
        section.Children.Add(_outputChoices);
        return section;
    }

    static Border OutputMonitor(TextBlock label, UIElement host, string accent)
    {
        var picture = new Border
        {
            Background = Brushes.Black, BorderBrush = Solid(accent), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5), ClipToBounds = true,
            Child = new Viewbox { Stretch = Stretch.Uniform, Child = host }
        };
        var caption = new Border
        {
            Background = Solid("#0B0B0B"), CornerRadius = new CornerRadius(3),
            Padding = new Thickness(5, 2, 5, 2), Margin = new Thickness(0, 3, 0, 0),
            Child = label
        };
        // Keep the 16:9 picture and its caption in separate rows. A fixed-height stack clipped the
        // caption because the picture took the whole cell and pushed it past the bottom edge.
        var layout = new Grid { Margin = new Thickness(0, 0, 6, 0) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.Children.Add(picture);
        Grid.SetRow(caption, 1);
        layout.Children.Add(caption);
        return new Border { Margin = new Thickness(0, 0, 2, 0), Child = layout };
    }

    void UpdateOutputSection()
    {
        if (_catalog is null || _engine is null) return;
        var signature = string.Join("|", _catalog.Displays.Select(display => $"{display.Id}:{display.Name}:{display.PublishedIndex}"))
            + "||" + string.Join("|", _venue.State.Channels.Select(channel => $"{channel.Id}:{channel.Name}:{channel.DisplayId}:{channel.LayoutId}"));
        if (signature != _outputSignature)
        {
            _outputSignature = signature;
            RebuildOutputChoices();
            if (_outputDisplayId is null || _catalog.FindDisplay(_outputDisplayId) is null)
                _outputDisplayId = _catalog.ActiveDisplay.Id;
            if (_outputChannelId is not null && _venue.State.Channels.All(channel => channel.Id != _outputChannelId))
                _outputChannelId = null;
        }
        var viewKey = $"{_outputDisplayId}|{_outputChannelId}";
        if (viewKey != _outputViewKey)
        {
            _outputViewKey = viewKey;
            RebuildOutputViews();
        }
        _previewLabel.Text = "PREVIEW · " + OutputName(preview: true);
        _audienceLabel.Text = "AUDIENCE · " + OutputName(preview: false);
    }

    // ---------- Stage 2: telestration on clips, replays and stills ----------

    void SharedPreviewChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(SharedPreviewChanged); return; }
        if (PreviewSync.LastChange == PreviewChange.Live) return;
        _outputSignature = "";
        UpdateOutputSection();
        _previewView?.Rebuild();
        _audienceView?.Rebuild();
    }

    MediaEntry? CurrentDrawEntry()
    {
        if (_stillEntry is not null) return _stillEntry;
        var entry = _channels[_target].Entry ?? _entries[_target];
        if (entry is not null && !entry.IsCamera && !entry.IsMicrophone && !entry.IsSpeaker) return entry;
        if (_session?.Current is { } current && !current.IsCamera && !current.IsMicrophone && !current.IsSpeaker) return current;
        return _session?.Selected is { } selected && !selected.IsCamera && !selected.IsMicrophone && !selected.IsSpeaker ? selected : null;
    }

    static string DrawKeyFor(MediaEntry entry) => $"{entry.Path}|{(entry.IsCamera ? entry.CameraIndex : -1)}";

    static string DrawDocumentPath(MediaEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.Path) && !entry.IsCamera && !entry.IsMicrophone && !entry.IsSpeaker && !entry.IsScreen)
            return AnnotationStore.PathForClip(entry.Path);
        var kind = entry.IsCamera ? "camera" : entry.IsMicrophone ? "microphone" : entry.IsSpeaker ? "speaker" : "screen";
        return AppPaths.Combine("annotations", $"liveclips-{kind}-{entry.CameraIndex}.annotations.json");
    }

    void ToggleDraw()
    {
        UpdateDrawSurface();
        if (_drawEntry is null)
        {
            _status.Text = "TELESTRATION · load a clip, replay or still first";
            return;
        }
        _drawOn = !_drawOn;
        _drawLayer.DrawEnabled = _drawOn;
        if (_drawToolbar is not null) _drawToolbar.Visibility = _drawOn ? Visibility.Visible : Visibility.Collapsed;
        _status.Text = _drawOn
            ? $"TELESTRATION ON · {_drawEntry.Label} · frame {Math.Max(0, _drawFrame)} · draw over the picture"
            : "TELESTRATION OFF · marks stay on their frames";
        if (_drawOn) _drawLayer.Focus();
    }

    void ChooseStill()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose a still picture",
            Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.webp|All files|*.*"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(dialog.FileName);
            bitmap.EndInit();
            bitmap.Freeze();
            SaveDrawDocument();
            _stillBitmap = bitmap;
            _stillEntry = new MediaEntry(dialog.FileName, "General", Name: Path.GetFileName(dialog.FileName));
            _stillImage.Source = bitmap;
            _stillImage.Visibility = Visibility.Visible;
            _previewHost.Visibility = Visibility.Collapsed;
            _drawKey = "";
            UpdateDrawSurface();
            _status.Text = $"STILL · {Path.GetFileName(dialog.FileName)} · frame 0 · draw or export";
        }
        catch (Exception ex) { _status.Text = "STILL COULD NOT OPEN · " + ex.Message; }
    }

    void ClearStillPreview()
    {
        if (_stillEntry is null && _stillImage.Visibility != Visibility.Visible) return;
        SaveDrawDocument();
        _stillBitmap = null;
        _stillEntry = null;
        _stillImage.Source = null;
        _stillImage.Visibility = Visibility.Collapsed;
        _previewHost.Visibility = Visibility.Visible;
        _drawKey = "";
    }

    void UpdateDrawSurface()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(UpdateDrawSurface); return; }
        var entry = CurrentDrawEntry();
        if (entry is null)
        {
            if (_drawEntry is not null)
            {
                SaveDrawDocument();
                _drawEntry = null;
                _drawKey = "";
                _drawFrame = -1;
                _drawLayer.Visibility = Visibility.Collapsed;
                _drawLayer.DrawEnabled = false;
                if (_drawPublishedRemote) { AnnotationRemote.Clear(); _drawPublishedRemote = false; }
                _drawPublished = "";
            }
            return;
        }
        var key = DrawKeyFor(entry);
        if (!string.Equals(key, _drawKey, StringComparison.OrdinalIgnoreCase) || !ReferenceEquals(entry, _drawEntry))
        {
            SaveDrawDocument();
            _drawKey = key;
            _drawEntry = entry;
            _drawLoading = true;
            try
            {
                _drawLayer.CameraIndex = entry.IsCamera ? entry.CameraIndex : -1;
                _drawLayer.Load(DrawDocumentPath(entry));
                _drawLayer.Visibility = Visibility.Visible;
                _drawLayer.DrawEnabled = _drawOn;
            }
            finally { _drawLoading = false; }
            _drawFrame = -1;
            _drawPublished = "";
        }
        var frame = 0;
        var duration = 0.0;
        var fps = DrawFps;
        if (_stillEntry is null)
        {
            var player = _channels[_target];
            if (ReferenceEquals(player.Entry, entry))
            {
                duration = player.Duration;
                frame = (int)Math.Round(Math.Max(0, player.Position) * fps);
            }
            else if (_session?.Current is { } current && string.Equals(current.Path, entry.Path, StringComparison.OrdinalIgnoreCase))
            {
                duration = _session.Duration;
                if (_session.IsReplaying)
                {
                    var back = Math.Max(0, _session.ReplayBack);
                    frame = (int)Math.Round(Math.Max(0, _session.ReplayDepth - back) * fps);
                }
                else frame = (int)Math.Round(Math.Max(0, _session.Position) * fps);
            }
            else if (entry.IsVideo)
            {
                // The fill may not have reported its length yet; a loaded clip still anchors to 0.
                frame = 0;
            }
        }
        if (_stillEntry is null && entry.IsImage) frame = 0;
        if (_drawLayer.Frame != frame)
        {
            _drawLayer.Frame = frame;
            _drawFrame = frame;
        }
        PublishDrawRemote(entry, frame, duration, fps, force: false);
    }

    void DrawChanged()
    {
        if (_drawLoading || _drawEntry is null) return;
        PublishDrawRemote(_drawEntry, _drawLayer.Frame, CurrentDrawDuration(_drawEntry), DrawFps, force: true);
    }

    double CurrentDrawDuration(MediaEntry entry)
    {
        if (_stillEntry is not null || entry.IsImage) return 0;
        var player = _channels[_target];
        if (ReferenceEquals(player.Entry, entry) && player.Duration > 0) return player.Duration;
        if (_session?.Current is { } current && string.Equals(current.Path, entry.Path, StringComparison.OrdinalIgnoreCase))
            return _session.Duration;
        return 0;
    }

    void PublishDrawRemote(MediaEntry entry, int frame, double duration, double fps, bool force)
    {
        var presenterName = string.IsNullOrWhiteSpace(_drawLayer.Presenter) ? "Operator" : _drawLayer.Presenter.Trim();
        var presenter = new AnnotationPresenter { Name = presenterName, Color = _drawLayer.ColorHex };
        var signature = $"{entry.Path}|{frame}|{_drawLayer.ActiveSetId}|{_drawLayer.ActiveSet?.Marks.Count ?? 0}|{presenterName}|{_drawLayer.ColorHex}|{_drawLayer.Document.Sets.Sum(set => set.Marks.Count)}";
        if (!force && string.Equals(signature, _drawPublished, StringComparison.Ordinal)) return;
        _drawPublished = signature;
        AnnotationRemoteClip? clip = null;
        if (!entry.IsImage && !entry.IsCamera && !string.IsNullOrWhiteSpace(entry.Path) && File.Exists(entry.Path) && duration > 0.05)
            clip = new AnnotationRemoteClip
            {
                Path = entry.Path, Name = entry.Label, StartFrame = 0,
                EndFrame = Math.Max(1, (int)Math.Round(duration * fps)), FrameRate = fps, DurationSeconds = duration
            };
        byte[]? jpeg = null;
        if (_stillBitmap is { } still) jpeg = EncodeDrawFrame(still);
        else if (_session?.Thumbnail(entry) is BitmapSource thumb) jpeg = EncodeDrawFrame(thumb);
        AnnotationRemote.PublishDocument(_drawLayer.Document, frame, entry.IsCamera ? entry.CameraIndex : -1,
            entry.Label, _drawLayer.ActiveSetId, presenter, [presenter], jpeg, clip);
        _drawPublishedRemote = true;
    }

    static byte[]? EncodeDrawFrame(BitmapSource bitmap)
    {
        try
        {
            var encoder = new JpegBitmapEncoder { QualityLevel = 78 };
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var memory = new MemoryStream();
            encoder.Save(memory);
            return memory.ToArray();
        }
        catch { return null; }
    }

    void SaveDrawDocument()
    {
        if (_drawEntry is null || string.IsNullOrWhiteSpace(_drawLayer.DocumentPath)) return;
        if (_drawLayer.Document.Sets.All(set => set.Marks.Count == 0)) return;
        _drawLayer.Save();
        AuditDrawSaved(_drawEntry);
    }

    /// <summary>Adds one review audit entry for the drawing the operator saved on this clip. A
    /// repeated save of the same marks does not flood the trail.</summary>
    void AuditDrawSaved(MediaEntry entry)
    {
        var sets = _drawLayer.Document.Sets;
        var marks = sets.Sum(set => set.Marks.Count);
        if (marks <= 0) return;
        var points = sets.Sum(set => set.Marks.Sum(mark => mark.Points.Count));
        var signature = $"{entry.Path}|{_drawLayer.ActiveSetId}|{marks}|{points}";
        if (string.Equals(signature, _drawAudited, StringComparison.Ordinal)) return;
        _drawAudited = signature;
        ReviewAuditWiring.AuditDraw($"Live Clips drawing · {entry.Label} · {marks} mark{(marks == 1 ? "" : "s")}");
    }

    void ExportAnnotated()
    {
        UpdateDrawSurface();
        var entry = _drawEntry ?? CurrentDrawEntry();
        if (entry is null) { _status.Text = "EXPORT · load a clip, replay or still first"; return; }
        if (_stillEntry is not null || entry.IsImage)
        {
            BitmapSource? source = _stillBitmap;
            if (source is null && File.Exists(entry.Path))
            {
                try
                {
                    var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.UriSource = new Uri(entry.Path); bitmap.EndInit(); bitmap.Freeze(); source = bitmap;
                }
                catch { source = null; }
            }
            if (source is null) { _status.Text = "EXPORT · the still picture could not be read"; return; }
            var dialog = new SaveFileDialog
            {
                Title = "Export annotated still", Filter = "PNG picture|*.png",
                FileName = Path.GetFileNameWithoutExtension(entry.Path) + "-annotated.png"
            };
            if (dialog.ShowDialog(this) != true) return;
            var result = AnnotationExport.ExportStill(source, dialog.FileName, _drawLayer.Document, 0, -1);
            _status.Text = result.Message;
            if (result.Success)
            {
                _drawPublished = "";
                ReviewAuditWiring.AuditPublish($"Live Clips annotated still · {entry.Label} · {dialog.FileName}");
            }
            return;
        }
        if (!File.Exists(entry.Path)) { _status.Text = "EXPORT · the clip file was not found"; return; }
        var duration = CurrentDrawDuration(entry);
        if (duration <= 0.05) { _status.Text = "EXPORT · play or load the clip so its length is known"; return; }
        var clipDialog = new SaveFileDialog
        {
            Title = "Export annotated clip", Filter = "MP4 video|*.mp4",
            FileName = Path.GetFileNameWithoutExtension(entry.Path) + "-annotated.mp4"
        };
        if (clipDialog.ShowDialog(this) != true) return;
        var clipResult = AnnotationExport.ExportClip(entry.Path, clipDialog.FileName, _drawLayer.Document,
            0, 0, duration, DrawFps, entry.IsCamera ? entry.CameraIndex : -1);
        _status.Text = clipResult.Message;
        if (clipResult.Success)
            ReviewAuditWiring.AuditPublish($"Live Clips annotated clip · {entry.Label} · {clipDialog.FileName}");
    }

    string OutputName(bool preview)
    {
        if (_catalog is null) return "no display";
        var channel = _outputChannelId is null ? null : _venue.State.Channels.FirstOrDefault(candidate => candidate.Id == _outputChannelId);
        var display = channel is not null ? _catalog.FindDisplay(channel.DisplayId) : _catalog.FindDisplay(_outputDisplayId);
        display ??= _catalog.ActiveDisplay;
        var layout = OutputLayout(channel);
        return $"{display.Name}{(layout is null ? "" : " · " + layout.Name)}" + (channel is null ? "" : $" · {channel.Name}");
    }

    void RebuildOutputChoices()
    {
        _outputChoices.Children.Clear();
        if (_catalog is null) return;
        foreach (var display in _catalog.Displays)
        {
            var button = OutputChoiceButton($"DISPLAY · {display.Name}", _outputChannelId is null && display.Id == _outputDisplayId);
            var id = display.Id;
            button.Click += (_, _) =>
            {
                _outputDisplayId = id;
                _outputChannelId = null;
                _outputSignature = "";
                UpdateOutputSection();
            };
            _outputChoices.Children.Add(button);
        }
        foreach (var channel in _venue.State.Channels)
        {
            var button = OutputChoiceButton($"CHANNEL · {channel.Name}", channel.Id == _outputChannelId);
            var id = channel.Id;
            button.Click += (_, _) =>
            {
                _outputChannelId = id;
                var linked = _venue.State.Channels.FirstOrDefault(candidate => candidate.Id == id)?.DisplayId;
                if (!string.IsNullOrWhiteSpace(linked)) _outputDisplayId = linked;
                _outputSignature = "";
                UpdateOutputSection();
            };
            _outputChoices.Children.Add(button);
        }
    }

    static Button OutputChoiceButton(string text, bool selected)
    {
        var button = new Button
        {
            Content = text, FontSize = 9, FontWeight = FontWeights.Bold, MinHeight = 26,
            Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 4, 4),
            Background = selected ? Solid("#123C33") : Solid("#1A1A1A"),
            Foreground = selected ? Solid("#8DEBCB") : Solid("#B0B0B0"),
            BorderBrush = selected ? Solid("#38D7A3") : Solid("#383838")
        };
        ThemeManager.SetSkipTheme(button, true);
        return button;
    }

    void RebuildOutputViews()
    {
        if (_catalog is null || _engine is null) return;
        _previewView?.Dispose();
        _audienceView?.Dispose();
        _previewView = null;
        _audienceView = null;
        var channelId = _outputChannelId;
        _previewView = new ScorebugCanvasView(_catalog, _engine, stateProvider: () => _engine.State,
            playback: _playback, layoutProvider: () => OutputLayout(channelId is null ? null : _venue.State.Channels.FirstOrDefault(channel => channel.Id == channelId)) ?? _catalog.Layout,
            liveValues: true)
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false
        };
        // The audience monitor is the on-air picture, not another preview. Built as a preview it
        // followed the dock's highlighted tile, so a clip that was just taken never appeared in it
        // and the take looked like it had not reached the programme.
        _audienceView = new ScorebugCanvasView(_catalog, _engine, stateProvider: () => _engine.State,
            playback: _playback, muteVideo: true, onAirVideo: true,
            layoutProvider: () => OutputLayout(channelId is null ? null : _venue.State.Channels.FirstOrDefault(channel => channel.Id == channelId)) ?? _catalog.Layout,
            liveValues: true)
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false
        };
        _previewHost.Content = _previewView;
        _audienceHost.Content = _audienceView;
    }

    ScorebugLayout? OutputLayout(VenueChannel? channel)
    {
        if (_catalog is null) return null;
        // A venue channel shows its display, nothing different. Any stale channel layout id is
        // ignored so the preview and the audience monitor follow the display's published layout.
        var chosen = channel is not null
            ? _catalog.FindDisplay(channel.DisplayId) ?? _catalog.ActiveDisplay
            : _catalog.FindDisplay(_outputDisplayId) ?? _catalog.ActiveDisplay;
        if (channel?.Offline == true)
        {
            var offline = chosen.Layouts.FirstOrDefault(layout =>
                string.Equals(layout.Id, channel.OfflineLayoutId, StringComparison.OrdinalIgnoreCase))
                ?? chosen.Layouts.FirstOrDefault(layout =>
                    string.Equals(layout.Name, "OFFLINE", StringComparison.OrdinalIgnoreCase));
            if (offline is not null) return offline;
        }
        return chosen.Layouts.ElementAtOrDefault(Math.Clamp(chosen.PublishedIndex, 0, Math.Max(0, chosen.Layouts.Count - 1)));
    }

    Border ChannelCard(int channel)
    {
        var label = $"FILL {FillLetter(channel)}";
        var player = _channels[channel];
        var camera = _cameraImages[channel];
        var status = _channelStatus[channel];
        var card = new Border
        {
            Background = Solid("#141414"), CornerRadius = new CornerRadius(9),
            Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 8),
            BorderThickness = new Thickness(2), BorderBrush = Brushes.Transparent,
            Tag = channel
        };
        var stack = new StackPanel();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 4), LastChildFill = true };
        var title = new TextBlock { Text = label, FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Solid("#8DEBCB"), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(title, Dock.Left);
        head.Children.Add(title);
        var badgeText = new TextBlock
        {
            Text = "CLEAR", FontSize = 8, FontWeight = FontWeights.Bold, Foreground = Solid("#93A0B2")
        };
        var badge = new Border
        {
            Background = Solid("#0B0B0B"), BorderBrush = Solid("#383838"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3), Padding = new Thickness(5, 1, 5, 1),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            Child = badgeText
        };
        DockPanel.SetDock(badge, Dock.Right);
        head.Children.Add(badge);
        _badges[channel] = badge;
        _badgeTexts[channel] = badgeText;
        stack.Children.Add(head);
        // A 16:9 fill monitor; the old fixed 144-high picture in a 270-wide card was a squashed strip.
        var picture = new Grid { Background = Brushes.Black, ClipToBounds = true, Height = 152 };
        _pictureHosts[channel] = picture;
        picture.Children.Add(player.Visual);
        picture.Children.Add(camera);
        stack.Children.Add(new Border { CornerRadius = new CornerRadius(5), ClipToBounds = true, Child = picture });
        // The mark in scrubber sits on the fill itself, so a clip is trimmed before TAKE rather
        // than after it has already started on the programme. Dragging holds the frame at that
        // point; the take starts there for the fill, the boxes and every output.
        // The mark in scrubber sits in its own designed rail: a rounded dark lane, an accent fill
        // up to the mark and a round handle, so it reads as one transport control with the desk.
        var markRail = new Border
        {
            Background = Solid("#0D1218"), BorderBrush = Solid("#243040"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5), Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 5, 0, 0)
        };
        var markRow = new DockPanel { LastChildFill = true };
        var markLabel = new TextBlock
        {
            Text = "MARK IN 0:00", Width = 92, FontSize = 9, FontWeight = FontWeights.Bold,
            Foreground = Solid("#8DEBCB"), VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(markLabel, Dock.Left);
        markRow.Children.Add(markLabel);
        var markLength = new TextBlock
        {
            Text = "", FontSize = 9, FontFamily = new FontFamily("Consolas"),
            Foreground = Solid("#6C7A8C"), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0)
        };
        DockPanel.SetDock(markLength, Dock.Right);
        markRow.Children.Add(markLength);
        var mark = new Slider
        {
            // A staged clip may not be open in the monitor, so its length is unknown here. A wide
            // range still lets the operator mark a point; the take clamps it to the clip's length.
            Minimum = 0, Maximum = 7200, Value = 0, IsMoveToPointEnabled = true,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Mark in · the take starts here"
        };
        LiveClipScrubberStyle.For(mark);
        mark.ValueChanged += (_, _) =>
        {
            if (_markSyncing) return;
            _markIn[channel] = mark.Value;
            markLabel.Text = $"MARK IN {Stamp(mark.Value)}";
            player.PreviewAt(mark.Value);
        };
        markRow.Children.Add(mark);
        markRail.Child = markRow;
        _markSlider[channel] = mark;
        _markLabel[channel] = markLabel;
        _markLength[channel] = markLength;
        mark.ValueChanged += (_, _) => { if (!_markSyncing) NotifyShared(); };
        player.Changed += () =>
        {
            if (_markSyncing || player.Duration <= 0) return;
            if (mark.Maximum < player.Duration - 0.01) mark.Maximum = player.Duration;
            if (player.Duration > 0.1) markLength.Text = $"/ {Stamp(player.Duration)}";
        };
        stack.Children.Add(markRail);
        var transport = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
        // One transport button: it reads PAUSE while the clip is running and RESUME while it is
        // held, so an operator never has to work out which of two buttons applies.
        var pause = SmallButton("PAUSE", () =>
        {
            var cameraLoaded = _cameraIndex[channel] is not null;
            if (cameraLoaded)
            {
                _status.Text = $"FILL {FillLetter(channel)} · camera is already live";
                return;
            }
            if (player.Entry is null)
            {
                _status.Text = $"FILL {FillLetter(channel)} · nothing loaded";
                return;
            }
            // Stop used to wipe the fill's position. Pause holds the frame; resume picks the clip
            // up where it stopped, so a quick cut away and back does not restart the package.
            if (player.IsPlaying)
            {
                player.Pause();
                // The fill monitor is not the show. The taken clip is drawn by each video box from
                // the session transport, so pausing here must hold those frames as well.
                HoldOnAir(channel, hold: true);
                _status.Text = $"FILL {FillLetter(channel)} · paused {player.Entry.Label} · every output holds the frame";
            }
            else
            {
                player.Play();
                HoldOnAir(channel, hold: false);
                _status.Text = $"FILL {FillLetter(channel)} · resumed {player.Entry.Label} · outputs follow";
            }
            SyncTransport(channel);
        });
        _pauseButtons[channel] = pause;
        transport.Children.Add(pause);
        transport.Children.Add(SmallButton("STOP", () => StopFill(channel)));
        transport.Children.Add(SmallButton("TAKE", () => Take(channel)));
        transport.Children.Add(SmallButton("CLEAR", () => Clear(channel)));
        stack.Children.Add(transport);
        status.Margin = new Thickness(2, 4, 0, 0);
        status.Text = "No clip loaded";
        stack.Children.Add(status);
        // Which scorebug video box this fill takes to. Default follows the loaded clip or camera;
        // another tag sends the same picture to a different box without retagging the library.
        var tagRow = new DockPanel { Margin = new Thickness(2, 4, 0, 0) };
        var tagLabel = new TextBlock
        {
            Text = "SOURCE", Width = 48, FontSize = 9, FontWeight = FontWeights.Bold,
            Foreground = Solid("#7C8A9C"), VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(tagLabel, Dock.Left);
        tagRow.Children.Add(tagLabel);
        var tagBox = _tagBoxes[channel];
        tagBox.Tag = "output-tag";
        tagBox.SelectionChanged += (_, _) => TagChanged(channel);
        tagRow.Children.Add(tagBox);
        stack.Children.Add(tagRow);
        card.Child = stack;
        card.MouseLeftButtonDown += (_, _) => SelectTarget(channel);
        return card;
    }

    static Button SmallButton(string text, Action action)
    {
        var button = new Button
        {
            Content = text, FontSize = 9, FontWeight = FontWeights.Bold, MinHeight = 28, MinWidth = 48,
            Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(0, 0, 4, 0),
            Background = Solid("#1D2A38"), Foreground = Solid("#D2E1EE"), BorderBrush = Solid("#3D5064")
        };
        button.Click += (_, _) => action();
        return button;
    }

    ClipChannelPlayer Player(ClipChannelPlayer player, int channel, Image camera)
    {
        camera.Visibility = Visibility.Collapsed;
        player.Visual.Visibility = Visibility.Visible;
        return player;
    }

    static string Stamp(double seconds) => $"{(int)seconds / 60:0}:{(int)Math.Abs(seconds) % 60:00}";

    /// <summary>A newly loaded clip starts from its head; the mark belongs to the clip it was set on.</summary>
    void ResetMark(int channel, ClipChannelPlayer player)
    {
        _markIn[channel] = 0;
        if (_markSlider[channel] is not { } slider) return;
        _markSyncing = true;
        slider.Maximum = player.Duration > 0.1 ? player.Duration : 7200;
        slider.Value = 0;
        _markSyncing = false;
        if (_markLabel[channel] is { } label) label.Text = "MARK IN 0:00";
        if (_markLength[channel] is { } length) length.Text = player.Duration > 0.1 ? $"/ {Stamp(player.Duration)}" : "";
    }

    void SelectTarget(int channel)
    {
        _target = Math.Clamp(channel, 0, FillCount - 1);
        if (_target / FillsPerPage >= _fillPageCount) _fillPageCount = Math.Min(MaxPages, _target / FillsPerPage + 1);
        if (_target / FillsPerPage != _fillPage) ShowFillPage(_target / FillsPerPage, false);
        HighlightTarget();
        NotifyShared();
        _status.Text = $"FILL {FillLetter(_target)} selected";
    }

    void RefreshTagBoxes()
    {
        for (var fill = 0; fill < FillCount; fill++) RefreshTagBox(fill);
    }

    /// <summary>
    /// Keeps one fill's tag picker on the loaded clip or camera. The Default row names the tag the
    /// item already carries, so an operator can see where a take will land without opening the dock.
    /// </summary>
    void RefreshTagBox(int channel)
    {
        var entry = TakeEntry(channel);
        var box = _tagBoxes[channel];
        // A source-tile load already carries its assigned source on the entry. A raw camera from
        // the camera wall keeps the old route fallback. Changing the picker off Default always
        // overrides whichever source was assigned.
        var fallback = entry is { IsCamera: true } && !_sourcePicked[channel]
            ? MediaTagPicker.RouteTag(_preferences, entry.CameraIndex) : null;
        _tagLoading = true;
        try
        {
            MediaTagPicker.Fill(box, _session, MediaTagPicker.DefaultLabel(entry, fallback),
                MediaTagPicker.Saved(_preferences, entry));
            box.IsEnabled = entry is not null;
            box.ToolTip = entry is null
                ? "Load a source to choose the source it takes to"
                : $"Which scorebug video source this take lands in. Default uses {MediaLibrary.NormalizeTag(fallback ?? entry.Tag)}; choosing another source overrides it (GLOBAL plays in every source).";
        }
        finally { _tagLoading = false; }
    }

    void TagChanged(int channel)
    {
        if (_tagLoading) return;
        var entry = TakeEntry(channel);
        var box = _tagBoxes[channel];
        if (entry is null || box.SelectedItem is not MediaTagChoice choice) return;
        MediaTagPicker.Remember(_preferences, entry, choice.Tag);
        try { PreferencesStore.Save(_preferences); } catch { }
        var tag = MediaLibrary.NormalizeTag(Tagged(entry, channel).Tag);
        _status.Text = $"FILL {FillLetter(channel)} · {entry.Label} will take to source {tag}";
    }

    /// <summary>The item as it should go to air: its assigned source, or the source chosen in the
    /// fill's dropdown. Choosing a master feed in the picker still lands on MASTER A/B.</summary>
    MediaEntry Tagged(MediaEntry entry, int channel = -1)
    {
        var fromSource = channel >= 0 && _sourcePicked[channel];
        var fallback = entry.IsCamera && !fromSource
            ? MediaTagPicker.RouteTag(_preferences, entry.CameraIndex) : null;
        var tag = MediaTagPicker.Resolve(_preferences, entry, fallback);
        if (!string.IsNullOrWhiteSpace(tag)) tag = ResolveFeedOutputSource(tag);
        return tag is null ? entry : entry with { Tag = tag };
    }

    /// <summary>A master feed drives its MASTER A/B channel even when the source is chosen by the
    /// feed's own name rather than the built-in master channel.</summary>
    static string ResolveFeedOutputSource(string? source)
    {
        var normalized = MediaLibrary.NormalizeTag(source);
        var master = MediaLibrary.CanonicalMasterTag(normalized);
        if (master.Length > 0) return master;
        try
        {
            var store = FeedManagerStore.Load();
            var feed = store.Feeds.FirstOrDefault(item => item.Kind == MediaFeedKind.Master
                && string.Equals(MediaLibrary.NormalizeSource(item.Name), normalized, StringComparison.OrdinalIgnoreCase));
            if (feed is not null)
            {
                var channel = MediaLibrary.CanonicalMasterTag(feed.Channel);
                if (channel.Length == 0) channel = MediaLibrary.CanonicalMasterTag(feed.Name);
                if (channel.Length > 0) return channel;
            }
        }
        catch { }
        return normalized;
    }

    /// <summary>
    /// A camera taken from Live Clips follows the same route as Camera Switch: the displays and
    /// venue channels its route names, or the house pattern. Without this a camera could go live in
    /// the fill and never reach the venues that are supposed to show it.
    /// </summary>
    void RouteCameraTake(MediaEntry entry)
    {
        var route = _preferences.CameraRoutes.FirstOrDefault(item => item.CameraIndex == entry.CameraIndex)
            ?? new CameraRoute { CameraIndex = entry.CameraIndex };
        var programme = _preferences.ProgrammeRoute ?? new ProgrammeRoute();
        var displays = _catalog is null
            ? Array.Empty<string>()
            : _catalog.Displays.Where(display => route.RoutesDisplay(programme, display.Id))
                .Select(display => display.Id).ToArray();
        CameraRouting.Set(displays, entry.CameraIndex);
        if (_venue is null) return;
        var channels = _venue.State.Channels.Where(channel => route.RoutesChannel(programme, channel.Id)).ToArray();
        if (channels.Length == 0) return;
        foreach (var channel in channels) channel.CameraIndex = entry.CameraIndex;
        try { _venue.Save(); } catch { }
    }

    void SessionChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(SessionChanged); return; }
        // Playback raises StateChanged many times a second. Re-enumerating capture devices on every
        // tick made the two fill monitors and the clip wall stutter; a library refresh a second is
        // enough, while ThumbnailReady still forces an immediate rebuild.
        var now = DateTime.UtcNow;
        if ((now - _lastSessionRefresh).TotalMilliseconds < 800) return;
        _lastSessionRefresh = now;
        RefreshChoices();
    }

    void CatalogChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(CatalogChanged); return; }
        _outputSignature = "";
        RefreshChoices();
        _previewView?.Rebuild();
        _audienceView?.Rebuild();
    }

    void ThumbnailReady(string path)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => ThumbnailReady(path)); return; }
        // The signature only covers library paths, so a freshly decoded thumbnail would otherwise
        // leave the blank plate in place. Force the tiles to rebuild for the new picture.
        _clipSignature = "";
        RefreshChoices();
    }

    void RefreshChoices()
    {
        if (_session is null) return;
        var store = FeedManagerStore.Load();
        var sources = BuildLiveSources(store);
        var signature = string.Join("|", sources.Select(source =>
        {
            var entry = source.Assigned;
            return $"{source.Name}>{source.OutputSource}>{source.Detail}:"
                + (entry is null ? "-" : $"{entry.Path}:{entry.CameraIndex}:{entry.Tag}:{entry.Label}");
        }));
        if (signature != _clipSignature)
        {
            _clipSignature = signature;
            _clipPanel.Children.Clear();
            foreach (var source in sources) _clipPanel.Children.Add(SourceTile(source));
            if (sources.Count == 0)
                _clipPanel.Children.Add(new TextBlock
                {
                    Text = "No sources found in Feed Manager.",
                    FontSize = 10, Foreground = Solid("#8A98AA"), Margin = new Thickness(6), TextWrapping = TextWrapping.Wrap
                });
        }
        RefreshCameras();
        UpdateOutputSection();
    }

    /// <summary>Every Feed Manager source, with the media or camera assigned to it. A feed carries
    /// its input source; a master feed maps to MASTER A/B even when it has its own name.</summary>
    List<LiveSourceInfo> BuildLiveSources(FeedManagerStore store)
    {
        var result = new List<LiveSourceInfo>();
        foreach (var raw in store.AllSourceNames(_session, _preferences, _catalog))
        {
            var name = MediaLibrary.NormalizeSource(raw);
            if (name.Length == 0) continue;
            var feed = store.Feeds.FirstOrDefault(item => item.Kind != MediaFeedKind.Program
                && string.Equals(MediaLibrary.NormalizeSource(item.Name), name, StringComparison.OrdinalIgnoreCase));
            if (feed is { Kind: MediaFeedKind.Master })
            {
                var channel = MediaLibrary.CanonicalMasterTag(feed.Channel);
                if (channel.Length == 0) channel = MediaLibrary.CanonicalMasterTag(feed.Name);
                if (channel.Length == 0) channel = MediaLibrary.MasterATag;
                var input = string.IsNullOrWhiteSpace(feed.Source) ? name : MediaLibrary.NormalizeSource(feed.Source);
                var assigned = EntryForSource(store, input) ?? EntryForSource(store, channel);
                result.Add(new LiveSourceInfo
                {
                    Name = name,
                    OutputSource = channel,
                    Detail = $"MASTER FEED · drives {channel}" + (string.Equals(input, name, StringComparison.OrdinalIgnoreCase) ? "" : $" · input {input}"),
                    Assigned = assigned
                });
                continue;
            }
            if (feed is not null)
            {
                var input = string.IsNullOrWhiteSpace(feed.Source) ? name : MediaLibrary.NormalizeSource(feed.Source);
                var assigned = EntryForSource(store, input)
                    ?? (string.Equals(input, name, StringComparison.OrdinalIgnoreCase) ? null : EntryForSource(store, name));
                result.Add(new LiveSourceInfo
                {
                    Name = name,
                    OutputSource = name,
                    Detail = string.Equals(input, name, StringComparison.OrdinalIgnoreCase) ? "FEED" : $"FEED · input {input}",
                    Assigned = assigned
                });
                continue;
            }
            var master = MediaLibrary.CanonicalMasterTag(name);
            result.Add(new LiveSourceInfo
            {
                Name = name,
                OutputSource = name,
                Detail = master.Length > 0 ? $"MASTER · drives {master}"
                    : MediaLibrary.IsAnyTag(name) ? "SOURCE · plays in every ordinary source" : "SOURCE",
                Assigned = EntryForSource(store, name)
            });
        }
        return result;
    }

    /// <summary>Resolves the media or camera assigned to a source. GLOBAL deliberately matches
    /// only items tagged GLOBAL, not every item in the library (an output tagged GLOBAL already
    /// plays in every ordinary scorebug box).</summary>
    MediaEntry? EntryForSource(FeedManagerStore store, string? source)
    {
        if (_session is null || string.IsNullOrWhiteSpace(source)) return null;
        var wanted = MediaLibrary.NormalizeSource(source);
        var registered = store.Sources.FirstOrDefault(item =>
            string.Equals(MediaLibrary.NormalizeSource(item.Name), wanted, StringComparison.OrdinalIgnoreCase));
        if (registered is not null && !string.IsNullOrWhiteSpace(registered.Path))
        {
            var byPath = _session.Library.FirstOrDefault(entry =>
                string.Equals(entry.Path, registered.Path, StringComparison.OrdinalIgnoreCase));
            if (byPath is not null) return byPath;
        }
        var anyWanted = MediaLibrary.IsAnyTag(wanted);
        var matches = _session.Library.Where(entry => !entry.IsMicrophone && !entry.IsSpeaker
                && entry.TagList.Any(tag => anyWanted
                    ? MediaLibrary.IsAnyTag(tag)
                    : MediaLibrary.SourceMatches(wanted, tag)))
            .ToList();
        return matches.LastOrDefault(entry => entry.IsVideo)
            ?? matches.LastOrDefault(entry => entry.IsImage)
            ?? matches.LastOrDefault();
    }

    UIElement SourceTile(LiveSourceInfo source)
    {
        var entry = source.Assigned;
        var kind = entry is null ? "EMPTY"
            : entry.IsCamera ? $"CAMERA · LIVE"
            : source.Detail.StartsWith("MASTER", StringComparison.Ordinal) ? $"MASTER · {source.OutputSource}"
            : source.Detail.StartsWith("FEED", StringComparison.Ordinal) ? "FEED"
            : MediaLibrary.IsAnyTag(source.Name) ? "GLOBAL"
            : entry.KindLabel;
        var assigned = entry is null ? "No media or camera assigned"
            : $"{entry.Label}" + (string.Equals(source.OutputSource, source.Name, StringComparison.OrdinalIgnoreCase)
                ? "" : $" → {source.OutputSource}");
        var tile = new Border
        {
            Width = 190, Margin = new Thickness(0, 0, 8, 8), Background = Solid("#0A0A0A"),
            CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
            BorderBrush = Solid(entry is null ? "#2A2A2A" : "#383838"),
            Cursor = System.Windows.Input.Cursors.Hand, Tag = source,
            ToolTip = $"{source.Name}\n{source.Detail}\nAssigned: {assigned}\nDefault take source: {source.OutputSource}\nClick: load into fill {FillLetter(_target)} · double-click: take to air"
        };
        var stack = new StackPanel();
        var picture = new Grid { Height = 106, Background = Brushes.Black, ClipToBounds = true };
        if (entry is not null)
        {
            var thumb = new Image
            {
                Stretch = Stretch.UniformToFill,
                Source = entry.IsCamera
                    ? CameraFeed.Get(entry.CameraIndex).LastFrame
                    : _session?.Thumbnail(entry)
            };
            RenderOptions.SetBitmapScalingMode(thumb, BitmapScalingMode.HighQuality);
            picture.Children.Add(thumb);
        }
        else
        {
            picture.Children.Add(new TextBlock
            {
                Text = "NO MEDIA ASSIGNED", FontSize = 9, FontWeight = FontWeights.Bold,
                Foreground = Solid("#6C7A8C"), HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        picture.Children.Add(new Border
        {
            Background = Solid("#CC000000"), CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 1, 4, 1),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(4),
            Child = new TextBlock
            {
                Text = kind, FontSize = 8, FontWeight = FontWeights.Bold,
                Foreground = Solid(entry is null ? "#93A0B2" : source.Detail.StartsWith("MASTER", StringComparison.Ordinal) ? "#FFD27A" : "#BFE7FA")
            }
        });
        stack.Children.Add(picture);
        stack.Children.Add(new TextBlock
        {
            Text = source.Name, FontSize = 10, FontWeight = FontWeights.Bold,
            Margin = new Thickness(6, 4, 6, 0), TextTrimming = TextTrimming.CharacterEllipsis
        });
        stack.Children.Add(new TextBlock
        {
            Text = assigned, FontSize = 8, Foreground = Solid("#8A98AA"),
            Margin = new Thickness(6, 1, 6, 5), TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = $"{source.Detail} · default {source.OutputSource}"
        });
        tile.Child = stack;
        tile.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount >= 2)
            {
                if (LoadSource(source, _target)) Take(_target);
            }
            else LoadSource(source, _target);
        };
        return tile;
    }

    /// <summary>Loads the media or camera assigned to a source into a fill. The fill's source
    /// picker starts on Default, which shows the assigned source; changing it overrides this.</summary>
    bool LoadSource(LiveSourceInfo source, int channel)
    {
        if (source.Assigned is not { } assigned)
        {
            _status.Text = $"SOURCE {source.Name} · no media or camera assigned";
            return false;
        }
        var entry = assigned with { Tag = MediaLibrary.NormalizeTag(source.OutputSource) };
        if (entry.IsScreen)
        {
            _status.Text = $"SOURCE {source.Name} · screen sources are not loaded by Live Clips";
            return false;
        }
        if (entry.IsCamera) LoadCamera(entry, channel, fromSource: true);
        else if (entry.IsImage) LoadImage(entry, channel, fromSource: true);
        else LoadClip(entry, channel, fromSource: true);
        return true;
    }

    void RefreshCameras()
    {
        // Enumerate the capture devices themselves, not only cameras someone already added to the
        // media library. A camera plugged in this morning must appear here without first being put
        // on air or imported. The scan is cached briefly because device enumeration is expensive
        // enough to make the fill previews hitch when it runs on every media tick.
        if (_cameraPanel.Children.Count > 0 && (DateTime.UtcNow - _lastCameraScan).TotalSeconds < 3) return;
        _lastCameraScan = DateTime.UtcNow;
        var devices = _session?.CameraDevices() ?? CameraFeed.NamedDevices();
        var cameras = devices.Select(device =>
            _session?.Library.FirstOrDefault(entry => entry.IsCamera && entry.CameraIndex == device.Index)
            ?? new MediaEntry(MediaLibrary.CameraPath(device.Index), "Camera", Name: device.Label))
            .OrderBy(entry => entry.CameraIndex).ToList();
        if (cameras.Count == 0 && _session is not null)
            cameras.AddRange(_session.Library.Where(entry => entry.IsCamera)
                .GroupBy(entry => entry.CameraIndex).Select(group => group.First()).OrderBy(entry => entry.CameraIndex));
        var signature = string.Join("|", cameras.Select(entry => $"{entry.CameraIndex}:{entry.Label}"));
        if (signature == _cameraSignature) return;
        _cameraSignature = signature;
        // Playback fires StateChanged constantly. Rebuilding the camera wall on every transport
        // tick would restart every capture feed, so the tiles only follow a real library change.
        foreach (var (feed, handler) in _cameraHandlers) feed.FrameReady -= handler;
        _cameraHandlers.Clear();
        _cameraPanel.Children.Clear();
        if (cameras.Count == 0)
            _cameraPanel.Children.Add(new TextBlock
            {
                Text = "No capture devices found. Plug in a camera and it appears here immediately.",
                FontSize = 10, Foreground = Solid("#8A98AA"), Margin = new Thickness(6), TextWrapping = TextWrapping.Wrap
            });
        foreach (var entry in cameras) _cameraPanel.Children.Add(CameraTile(entry));
    }

    UIElement CameraTile(MediaEntry entry)
    {
        var tile = new Border
        {
            Width = 216, Margin = new Thickness(0, 0, 8, 8), Background = Solid("#0A0A0A"),
            CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), BorderBrush = Solid("#383838"),
            Cursor = System.Windows.Input.Cursors.Hand, Tag = entry,
            ToolTip = $"{entry.Label}\nClick: load into fill {FillLetter(_target)} · double-click: take to air"
        };
        var stack = new StackPanel();
        var picture = new Grid { Height = 122, Background = Brushes.Black, ClipToBounds = true };
        var image = new Image { Stretch = Stretch.UniformToFill };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        picture.Children.Add(image);
        picture.Children.Add(new Border
        {
            Background = Solid("#CC000000"), CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 1, 4, 1),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(4),
            Child = new TextBlock { Text = "LIVE", FontSize = 8, FontWeight = FontWeights.Bold, Foreground = Solid("#FF9B9B") }
        });
        stack.Children.Add(picture);
        stack.Children.Add(new TextBlock
        {
            Text = entry.Label, FontSize = 10, Margin = new Thickness(6, 4, 6, 5),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        tile.Child = stack;
        var feed = CameraFeed.Get(entry.CameraIndex);
        Action<BitmapSource> handler = frame =>
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => image.Source = frame); return; }
            image.Source = frame;
        };
        feed.FrameReady += handler;
        _cameraHandlers.Add((feed, handler));
        try { feed.Start(); } catch { }
        if (feed.LastFrame is { } last) image.Source = last;
        tile.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount >= 2) { LoadCamera(entry, _target); Take(_target); }
            else LoadCamera(entry, _target);
        };
        return tile;
    }

    void SetBadge(int channel, string text, string color, string background)
    {
        var badge = _badges[channel];
        var label = _badgeTexts[channel];
        if (badge is null || label is null) return;
        label.Text = text;
        label.Foreground = Solid(color);
        badge.BorderBrush = Solid(color);
        badge.Background = Solid(background);
    }

    /// <summary>The entry a take would use: the clip staged while the fill is on air, else the loaded one.</summary>
    MediaEntry? TakeEntry(int channel) => _staged[channel] ?? _entries[channel];

    /// <summary>True while this fill's picture is on the programme, whether it was taken here or
    /// by a macro, the media dock or a remote press.</summary>
    bool FillIsLive(int channel)
    {
        if (_onAirFill == channel) return true;
        var entry = _entries[channel];
        return entry is not null && _session?.IsOnAir(entry) == true;
    }

    /// <summary>
    /// Holds or rolls the clip this fill has on the programme. The session transport owns the
    /// audience picture, but it refuses to pause while a replay is staged or on air, and it only
    /// pauses the cue it calls current. Every video box reads the cue's own roll flag, so that flag
    /// is set here when the session cannot do it: the audience then holds the same frame as the desk.
    /// </summary>
    void HoldOnAir(int channel, bool hold)
    {
        if (!FillIsLive(channel)) return;
        var entry = TakeEntry(channel) ?? _channels[channel].Entry;
        if (entry is null) return;
        // Another source on another tag must never be frozen by this button.
        var current = _session?.Current;
        var mine = current is not null && string.Equals(current.Path, entry.Path, StringComparison.OrdinalIgnoreCase);
        if (mine && (hold ? _session!.PauseVideoBoxes() : _session!.ResumeVideoBoxes())) return;
        // The cue on air carries the tag the take chose, not the library tag, so the live cue is
        // looked up by path before its roll state is written.
        var cue = _playback?.ActiveFiles.FirstOrDefault(active =>
            string.Equals(active.Path, entry.Path, StringComparison.OrdinalIgnoreCase)) ?? entry;
        _playback?.SetPlayingFor(cue, !hold);
    }

    void SyncTransport(int channel)
    {
        var button = _pauseButtons[channel];
        var player = _channels[channel];
        if (button is null) return;
        var playing = player is { IsPlaying: true, Entry: not null };
        button.Content = playing ? "PAUSE" : "RESUME";
        button.ToolTip = playing
            ? "Hold the clip on its current frame"
            : "Carry the loaded clip on from where it stopped";
    }

    void LoadClip(MediaEntry entry, int channel, bool fromSource = false)
    {
        ClearStillPreview();
        _sourcePicked[channel] = fromSource;
        var player = _channels[channel];
        var camera = _cameraImages[channel];
        if (FillIsLive(channel))
        {
            // A fill that is already live keeps playing. The new clip is only staged, and TAKE
            // is what changes the picture, so loading the next package never cuts the programme.
            _staged[channel] = entry;
            SetBadge(channel, "NEXT", "#FFD27A", "#2A2212");
            RefreshTagBox(channel);
            NotifyShared();
            _status.Text = $"FILL {FillLetter(channel)} · {entry.Label} staged · press TAKE to cut to it";
            return;
        }
        camera.Visibility = Visibility.Collapsed;
        player.Visual.Visibility = Visibility.Visible;
        // A fill rolls the loaded clip in preview, the way a clip server does. Parked on a paused
        // decoder the monitor painted nothing at all, so there was no picture to check before TAKE.
        player.Open(entry, play: true);
        ResetMark(channel, player);
        player.SetMuted(false);
        // The preview monitors follow the loaded clip; the audience monitor keeps the live cue.
        // A peer apply restores the fill without changing this machine's shared preview cue.
        if (!_applyingShared) _playback?.SetPreview(entry);
        _entries[channel] = entry;
        _cameraIndex[channel] = null;
        _channelStatus[channel].Text = $"{entry.Label} · loaded";
        SetBadge(channel, "PREVIEW", "#8DEBCB", "#10231D");
        LiveClipsBus.Shared.SetChannel(channel, entry.Label, _session?.Thumbnail(entry));
        RefreshTagBox(channel);
        SyncTransport(channel);
        UpdateDrawSurface();
        NotifyShared();
        _status.Text = $"FILL {FillLetter(channel)} · loaded {entry.Label} · source {MediaLibrary.NormalizeTag(Tagged(entry, channel).Tag)} · press TAKE (or double-click) to go live";
    }

    void LoadCamera(MediaEntry entry, int channel, bool fromSource = false)
    {
        ClearStillPreview();
        _sourcePicked[channel] = fromSource;
        if (FillIsLive(channel))
        {
            // Same rule as a clip: the live picture stays until TAKE.
            _staged[channel] = entry;
            SetBadge(channel, "NEXT", "#FFD27A", "#2A2212");
            RefreshTagBox(channel);
            NotifyShared();
            _status.Text = $"FILL {FillLetter(channel)} · camera {entry.Label} staged · press TAKE to cut to it";
            return;
        }
        ApplyCamera(entry, channel);
    }

    void ApplyCamera(MediaEntry entry, int channel)
    {
        var player = _channels[channel];
        var camera = _cameraImages[channel];
        player.Pause();
        ResetMark(channel, player);
        player.Visual.Visibility = Visibility.Collapsed;
        camera.Visibility = Visibility.Visible;
        var feed = CameraFeed.Get(entry.CameraIndex);
        try { feed.Start(); } catch { }
        if (feed.LastFrame is { } last) camera.Source = last;
        // One handler per channel monitor, replaced rather than stacked when the operator loads a
        // different camera into the same fill.
        if (_channelCameras[channel].Handler is { } old) _channelCameras[channel].Feed?.FrameReady -= old;
        Action<BitmapSource> handler = frame =>
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => camera.Source = frame); return; }
            camera.Source = frame;
        };
        feed.FrameReady += handler;
        _channelCameras[channel] = (feed, handler);
        _entries[channel] = entry;
        _staged[channel] = null;
        _cameraIndex[channel] = entry.CameraIndex;
        _channelStatus[channel].Text = $"{entry.Label} · camera";
        SetBadge(channel, "PREVIEW", "#8DEBCB", "#10231D");
        LiveClipsBus.Shared.SetChannel(channel, entry.Label, feed.LastFrame is { } still ? still : null);
        RefreshTagBox(channel);
        NotifyShared();
        _status.Text = $"FILL {FillLetter(channel)} · camera {entry.Label} · source {MediaLibrary.NormalizeTag(Tagged(entry, channel).Tag)} · press TAKE to go live";
    }

    /// <summary>Loads an image assigned to a source into a fill monitor. The image stays as the
    /// fill picture and goes on air through the media session until it is stopped or replaced.</summary>
    void LoadImage(MediaEntry entry, int channel, bool fromSource = false)
    {
        ClearStillPreview();
        _sourcePicked[channel] = fromSource;
        if (FillIsLive(channel))
        {
            _staged[channel] = entry;
            SetBadge(channel, "NEXT", "#FFD27A", "#2A2212");
            RefreshTagBox(channel);
            NotifyShared();
            _status.Text = $"FILL {FillLetter(channel)} · image {entry.Label} staged · press TAKE to cut to it";
            return;
        }
        var player = _channels[channel];
        if (_channelCameras[channel].Handler is { } old)
        {
            _channelCameras[channel].Feed?.FrameReady -= old;
            _channelCameras[channel] = default;
        }
        player.Pause();
        player.Open(null);
        ResetMark(channel, player);
        player.Visual.Visibility = Visibility.Collapsed;
        var camera = _cameraImages[channel];
        camera.Source = LoadImageSource(entry);
        camera.Visibility = Visibility.Visible;
        _entries[channel] = entry;
        _staged[channel] = null;
        _cameraIndex[channel] = null;
        _channelStatus[channel].Text = $"{entry.Label} · image";
        SetBadge(channel, "PREVIEW", "#8DEBCB", "#10231D");
        LiveClipsBus.Shared.SetChannel(channel, entry.Label, camera.Source);
        RefreshTagBox(channel);
        SyncTransport(channel);
        UpdateDrawSurface();
        NotifyShared();
        _status.Text = $"FILL {FillLetter(channel)} · loaded image {entry.Label} · source {MediaLibrary.NormalizeTag(Tagged(entry, channel).Tag)} · press TAKE to put it on air";
    }

    static BitmapSource? LoadImageSource(MediaEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Path) || !File.Exists(entry.Path)) return null;
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(entry.Path);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch { return null; }
    }

    /// <summary>This window's own keys: take and clear each fill, so a clip can go to air without
    /// reaching for the mouse. Bound per window, so the same key does nothing in another window.</summary>
    bool RunWindowShortcut(string action)
    {
        switch (action)
        {
            case "clips.takeA": Take(0); return true;
            case "clips.clearA": Clear(0); return true;
            case "clips.takeB": Take(1); return true;
            case "clips.clearB": Clear(1); return true;
            default: return false;
        }
    }

    /// <summary>Stops whatever this fill put on the programme and clears its camera route.</summary>
    void StopCueForFill(int channel)
    {
        var entry = _entries[channel] ?? _channels[channel].Entry;
        if (entry is not null) _session?.StopCue(entry);
        if (_onAirFill == channel)
        {
            // A clip taken with no entry record (for example from a macro) still belongs to the
            // programme; make sure the transport stops instead of leaving its last frame up.
            if (entry is null && _session?.Current is { } current) _session.StopCue(current);
            CameraRouting.Clear();
            _onAirFill = -1;
            _onAir.Text = "PROGRAMME · layout";
            LiveClipsBus.Shared.SetLive("Layout", null);
        }
    }

    /// <summary>STOP stops the fill's preview clip and, if that fill is on air, stops its cue too.</summary>
    void StopFill(int channel)
    {
        ClearStillPreview();
        var player = _channels[channel];
        var wasLive = FillIsLive(channel) || _onAirFill == channel;
        if (wasLive) StopCueForFill(channel);
        if (_playback?.PreviewEntry is { } previewEntry && player.Entry is { } previewClip
            && SameClip(previewEntry, previewClip)) _playback.SetPreview(null);
        Player(player, channel, _cameraImages[channel]).Stop();
        // Stop the preview picture as well: the card holds a black frame at the start of the clip,
        // and the shared bus (Multiview) must stop showing the moving clip.
        if (_cameraIndex[channel] is null)
        {
            player.Pause();
            player.PreviewAt(0);
        }
        LiveClipsBus.Shared.SetChannelPicture(channel, null);
        SyncTransport(channel);
        NotifyShared();
        _status.Text = $"FILL {FillLetter(channel)} · stopped" + (wasLive ? " · removed from the programme" : "");
    }

    /// <summary>CLEAR ALL: takes every media source off every live output, keeping the loaded fills for reuse.</summary>
    void ClearAllLiveOutputs()
    {
        ClearStillPreview();
        _session?.ClearLiveOutputs();
        _playback?.SetPreview(null);
        CameraRouting.Clear();
        _onAirFill = -1;
        for (var fill = 0; fill < FillCount; fill++)
        {
            SetBadge(fill, _entries[fill] is null ? "CLEAR" : "PREVIEW",
                _entries[fill] is null ? "#93A0B2" : "#8DEBCB",
                _entries[fill] is null ? "#0B0B0B" : "#10231D");
        }
        _onAir.Text = "PROGRAMME · layout";
        LiveClipsBus.Shared.SetLive("Layout", null);
        _status.Text = "PROGRAMME · all live media cleared, published layout on screen";
        NotifyShared();
    }

    void Clear(int channel)
    {
        ClearStillPreview();
        var player = _channels[channel];
        var camera = _cameraImages[channel];
        var wasLive = FillIsLive(channel) || _onAirFill == channel;
        // CLEAR is not only a preview clear: a fill that is on air must stop its cue and let the
        // published layout show again.
        if (wasLive)
        {
            if (_session?.IsReplaying == true) _session.LeaveReplay();
            StopCueForFill(channel);
        }
        player.Open(null);
        player.Visual.Visibility = Visibility.Visible;
        camera.Visibility = Visibility.Collapsed;
        player.SetMuted(false);
        _entries[channel] = null;
        _staged[channel] = null;
        _cameraIndex[channel] = null;
        _sourcePicked[channel] = false;
        camera.Source = null;
        _channelStatus[channel].Text = "No clip loaded";
        SetBadge(channel, "CLEAR", "#93A0B2", "#0B0B0B");
        LiveClipsBus.Shared.SetChannel(channel, "", null);
        if (!_applyingShared) _playback?.SetPreview(null);
        RefreshTagBox(channel);
        if (_onAirFill == channel)
        {
            _onAirFill = -1;
            CameraRouting.Clear();
            _onAir.Text = "PROGRAMME · layout";
        }
        SyncTransport(channel);
        NotifyShared();
        _status.Text = $"FILL {FillLetter(channel)} · cleared" + (wasLive ? " · removed from the programme" : "");
    }

    void Take(int channel)
    {
        var player = _channels[channel];
        var entry = TakeEntry(channel);
        if (entry is null)
        {
            _status.Text = $"FILL {FillLetter(channel)} · nothing loaded";
            return;
        }
        var routed = Tagged(entry, channel);
        // The programme plays the clip through the media session; the fill's own monitor follows
        // it silently. Playing both unmuted was the same clip heard twice, from two decoders.
        // The mark is where the take starts. Clamp it to the clip when its length is known, and
        // keep the operator's value otherwise, so a staged clip no longer starts at 0:00.
        var mark = player.Duration > 0.1
            ? Math.Clamp(_markIn[channel], 0, player.Duration)
            : Math.Max(0, _markIn[channel]);
        if (entry.IsImage)
        {
            if (!ReferenceEquals(player.Entry, entry)) player.Open(null);
            player.Visual.Visibility = Visibility.Collapsed;
            var image = _cameraImages[channel];
            image.Source = LoadImageSource(entry) ?? _session?.Thumbnail(entry);
            image.Visibility = Visibility.Visible;
            _entries[channel] = entry;
            _staged[channel] = null;
            SyncTransport(channel);
        }
        else if (!entry.IsCamera)
        {
            if (!ReferenceEquals(player.Entry, entry)) player.Open(entry, play: false, startSeconds: mark);
            // The fill rolls in preview, so the take always returns to the mark: the picture on air
            // starts where the scrubber says, not wherever the monitor happened to be.
            player.SeekTo(mark);
            player.SetMuted(true);
            player.Play();
            _entries[channel] = entry;
            _staged[channel] = null;
            SyncTransport(channel);
        }
        else
        {
            if (!ReferenceEquals(player.Entry, entry)) ApplyCamera(entry, channel);
            player.Play();
        }
        // The chosen box goes with the take, not into the library: Default keeps the clip's own
        // tag, and another tag (GLOBAL included) only changes where this take lands.
        _session?.Play(entry, routed.Tag, mark);
        if (entry.IsCamera) RouteCameraTake(entry);
        // The take is the live picture now, so previews stop looking at the staged selection.
        _playback?.SetPreview(null);
        var onProgramme = entry.IsCamera
            || (_session?.Current is { IsImage: true } imageCue
                && string.Equals(imageCue.Path, entry.Path, StringComparison.OrdinalIgnoreCase))
            || (_session?.Playback.ActiveFiles.Any(active =>
                string.Equals(active.Path, entry.Path, StringComparison.OrdinalIgnoreCase)) ?? false);
        _onAirFill = channel;
        SetBadge(channel, "ON AIR", "#FF9B9B", "#2A1214");
        var other = channel ^ 1;
        SetBadge(other, _entries[other] is null ? "CLEAR" : "PREVIEW",
            _entries[other] is null ? "#93A0B2" : "#8DEBCB",
            _entries[other] is null ? "#0B0B0B" : "#10231D");
        _onAir.Text = onProgramme
            ? $"ON AIR · FILL {FillLetter(channel)} · {routed.Label} · source {routed.Tag}"
            : $"NOT ON AIR · FILL {FillLetter(channel)} · the programme refused {routed.Label}";
        LiveClipsBus.Shared.SetLive($"{routed.Label} · {routed.KindLabel}", _session?.Thumbnail(entry));
        NotifyShared();
        _status.Text = $"TAKEN · {routed.Label} · source {routed.Tag} · fill {FillLetter(channel)} is on the programme bus";
    }

    void ChannelChanged(int channel)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => ChannelChanged(channel)); return; }
        if (_entries[channel] is null) _channelStatus[channel].Text = _channels[channel].Error ?? "No clip loaded";
        SyncTransport(channel);
    }

    void PublishFillPreviews()
    {
        if (!IsVisible || !IsLoaded) return;
        PublishFillPicture(_fillPage * FillsPerPage);
        PublishFillPicture(_fillPage * FillsPerPage + 1);
    }

    void PublishFillPicture(int channel)
    {
        var host = _pictureHosts[channel];
        var player = _channels[channel];
        var entry = _entries[channel];
        if (host is null || host.ActualWidth <= 0 || host.ActualHeight <= 0) return;
        if (entry is null && player.Entry is null) return;
        try
        {
            const int width = 320, height = 180;
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, width, height));
                var brush = new VisualBrush(host)
                {
                    Stretch = Stretch.UniformToFill,
                    AlignmentX = AlignmentX.Center, AlignmentY = AlignmentY.Center
                };
                dc.DrawRectangle(brush, null, new Rect(0, 0, width, height));
            }
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            LiveClipsBus.Shared.SetChannelPicture(channel, bitmap);
        }
        catch
        {
            // A fill without a decoded frame yet keeps the last shared picture.
        }
    }

    void RefreshProduction()
    {
        if (!IsVisible) return;
        // Feed Manager saves to its own file; this keeps the source wall fresh when the operator
        // edits feeds or assigns media while Live Clips stays open.
        RefreshChoices();
        var settings = _venue.State.Broadcast;
        settings.Normalize();
        var fill = settings.Destinations.FirstOrDefault(item => item.Kind == BroadcastDestinationKind.FillKey);
        var stream = settings.Destinations.FirstOrDefault(item => item.Kind == BroadcastDestinationKind.Stream);
        var health = _headend.IsRunning ? $"headend :{_headend.Port}" : "headend idle";
        _health.Text = $"{health} · fill {_headend.ViewerCount(fill?.Id ?? "router-fill-key")} · stream {_headend.ViewerCount(stream?.Id ?? "stream-main")}";
        UpdateOutputSection();
    }

    /// <summary>This window's shared fill values as JSON.</summary>
    public string CaptureSharedWindowJson()
    {
        string PathOf(MediaEntry? entry) => entry is null || entry.IsCamera ? "" : _session?.SharedPath(entry.Path) ?? entry.Path;
        int? CameraOf(MediaEntry? entry, int? index) => entry is { IsCamera: true } ? entry.CameraIndex : index;
        return JsonSerializer.Serialize(new LiveClipsSharedState
        {
            EntryA = PathOf(_entries[0]), EntryB = PathOf(_entries[1]),
            StagedA = PathOf(_staged[0]), StagedB = PathOf(_staged[1]),
            CameraA = CameraOf(_entries[0], _cameraIndex[0]), CameraB = CameraOf(_entries[1], _cameraIndex[1]),
            MarkInA = _markIn[0], MarkInB = _markIn[1], Target = _target,
            Entries = Enumerable.Range(0, FillCount).Select(fill => PathOf(_entries[fill])).ToList(),
            Staged = Enumerable.Range(0, FillCount).Select(fill => PathOf(_staged[fill])).ToList(),
            Cameras = Enumerable.Range(0, FillCount).Select(fill => CameraOf(_entries[fill], _cameraIndex[fill])).ToList(),
            MarkIns = Enumerable.Range(0, FillCount).Select(fill => _markIn[fill]).ToList(),
            FillPage = _fillPage,
            PageCount = _fillPageCount
        });
    }

    public static string CaptureSharedJson()
    {
        var open = OpenWindows.FirstOrDefault(window => window.IsLoaded) ?? OpenWindows.FirstOrDefault();
        if (open is not null) return open.CaptureSharedWindowJson();
        try
        {
            var path = AppPaths.Combine("live-clips.json");
            return File.Exists(path) ? File.ReadAllText(path) : "";
        }
        catch { return ""; }
    }

    /// <summary>Applies shared fill values to every open window and saves them for the next one.</summary>
    public static bool ApplySharedJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        LiveClipsSharedState? state;
        try { state = JsonSerializer.Deserialize<LiveClipsSharedState>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }); }
        catch { return false; }
        if (state is null) return false;
        foreach (var window in OpenWindows.ToArray()) window.ApplySharedState(state);
        return WriteSharedState(json);
    }

    void ApplySavedSharedState()
    {
        try
        {
            var path = AppPaths.Combine("live-clips.json");
            if (!File.Exists(path)) return;
            var state = JsonSerializer.Deserialize<LiveClipsSharedState>(File.ReadAllText(path),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (state is not null) ApplySharedState(state);
        }
        catch { }
    }

    static bool WriteSharedState(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            var path = AppPaths.Combine("live-clips.json");
            var folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
            var temp = path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, path, true);
            return true;
        }
        catch { return false; }
    }

    void ApplySharedState(LiveClipsSharedState state)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => ApplySharedState(state))); return; }
        if (_applyingShared) return;
        _applyingShared = true;
        try
        {
            var indexed = state.Entries is { Count: > 0 };
            var pageCount = state.PageCount > 0 ? Math.Clamp(state.PageCount, 1, MaxPages) : 1;
            if (state.PageCount <= 0 && state.FillPage > 0) pageCount = Math.Min(MaxPages, state.FillPage + 1);
            _fillPageCount = pageCount;
            var page = indexed ? Math.Clamp(state.FillPage, 0, _fillPageCount - 1) : 0;
            ShowFillPage(page, false);
            var first = page * FillsPerPage;
            var target = indexed ? Math.Clamp(state.Target, 0, FillCount - 1) : (state.Target == 1 ? 1 : 0);
            if (target / FillsPerPage == page) SelectTarget(target);
            else SelectTarget(first);
            for (var fill = 0; fill < FillCount; fill++)
            {
                string Entry(int slot, string legacy) => indexed && slot < state.Entries.Count ? state.Entries[slot] ?? "" : legacy;
                string StagedAt(int slot, string legacy) => indexed && slot < state.Staged.Count ? state.Staged[slot] ?? "" : legacy;
                int? Camera(int slot, int? legacy) => indexed && slot < state.Cameras.Count ? state.Cameras[slot] : legacy;
                double Mark(int slot, double legacy) => indexed && slot < state.MarkIns.Count ? state.MarkIns[slot] : legacy;
                ApplyFill(fill,
                    Entry(fill, fill == 0 ? state.EntryA : fill == 1 ? state.EntryB : ""),
                    StagedAt(fill, fill == 0 ? state.StagedA : fill == 1 ? state.StagedB : ""),
                    Camera(fill, fill == 0 ? state.CameraA : fill == 1 ? state.CameraB : null),
                    Mark(fill, fill == 0 ? state.MarkInA : fill == 1 ? state.MarkInB : 0));
            }
        }
        finally { _applyingShared = false; }
    }

    void ApplyFill(int channel, string entryPath, string stagedPath, int? cameraIndex, double markIn)
    {
        var player = _channels[channel];
        var current = TakeEntry(channel);
        if (cameraIndex is int camera)
        {
            var cameraEntry = ResolveCameraEntry(camera);
            if (cameraEntry is not null && (!ReferenceEquals(current, cameraEntry) || current?.CameraIndex != camera))
                LoadCamera(cameraEntry, channel);
        }
        else if (!string.IsNullOrWhiteSpace(entryPath))
        {
            var entry = ResolveClipEntry(entryPath);
            if (entry is not null && !SameClip(current, entry)) LoadClip(entry, channel);
            var staged = ResolveClipEntry(stagedPath);
            if (staged is not null && !SameClip(_staged[channel], staged))
            {
                _staged[channel] = staged;
                RefreshTagBox(channel);
            }
            if (double.IsFinite(markIn) && markIn >= 0 && Math.Abs(_markIn[channel] - markIn) > 0.001)
            {
                _markIn[channel] = markIn;
                if (_markSlider[channel] is { } slider)
                {
                    _markSyncing = true;
                    slider.Maximum = player.Duration > 0.1 ? player.Duration : 7200;
                    slider.Value = Math.Min(markIn, slider.Maximum);
                    _markSyncing = false;
                }
                if (_markLabel[channel] is { } label) label.Text = $"MARK IN {Stamp(markIn)}";
            }
        }
        else if (current is not null && !FillIsLive(channel))
        {
            Clear(channel);
        }
    }

    MediaEntry? ResolveClipEntry(string? sharedPath)
    {
        if (_session is null || string.IsNullOrWhiteSpace(sharedPath)) return null;
        var remote = sharedPath.Trim();
        var local = CollabFiles.LocalMediaPath(remote);
        return _session.Library.FirstOrDefault(entry => entry is { IsCamera: false, IsMicrophone: false, IsScreen: false, IsSpeaker: false }
            && (string.Equals(entry.Path, remote, StringComparison.OrdinalIgnoreCase)
                || string.Equals(entry.Path, local, StringComparison.OrdinalIgnoreCase)
                || string.Equals(_session.SharedPath(entry.Path), remote, StringComparison.OrdinalIgnoreCase)));
    }

    MediaEntry? ResolveCameraEntry(int cameraIndex)
    {
        var fromLibrary = _session?.Library.FirstOrDefault(entry => entry.IsCamera && entry.CameraIndex == cameraIndex);
        if (fromLibrary is not null) return fromLibrary;
        var device = _session?.CameraDevices().FirstOrDefault(item => item.Index == cameraIndex);
        if (device is null && _session is not null) return null;
        var label = device?.Label ?? $"Camera {cameraIndex + 1}";
        return new MediaEntry(MediaLibrary.CameraPath(cameraIndex), "Camera", Name: label);
    }

    bool SameClip(MediaEntry? left, MediaEntry? right)
    {
        if (left is null || right is null) return ReferenceEquals(left, right);
        if (left.IsCamera || right.IsCamera) return left.IsCamera && right.IsCamera && left.CameraIndex == right.CameraIndex;
        var leftPath = _session?.SharedPath(left.Path) ?? left.Path;
        var rightPath = _session?.SharedPath(right.Path) ?? right.Path;
        return string.Equals(leftPath, rightPath, StringComparison.OrdinalIgnoreCase)
            || string.Equals(left.Path, right.Path, StringComparison.OrdinalIgnoreCase);
    }

    void Shutdown()
    {
        OpenWindows.Remove(this);
        WriteSharedState(CaptureSharedWindowJson());
        NotifyShared();
        _watch.Stop();
        _fillWatch.Stop();
        _drawWatch.Stop();
        SaveDrawDocument();
        if (_drawPublishedRemote) { AnnotationRemote.Clear(); _drawPublishedRemote = false; }
        PreviewSync.Changed -= SharedPreviewChanged;
        _drawLayer.Changed -= DrawChanged;
        foreach (var (feed, handler) in _cameraHandlers) feed.FrameReady -= handler;
        _cameraHandlers.Clear();
        for (var fill = 0; fill < FillCount; fill++)
        {
            if (_channelCameras[fill].Handler is { } handler) _channelCameras[fill].Feed?.FrameReady -= handler;
            _channels[fill].Changed -= _channelChangedHandlers[fill];
        }
        if (_catalog is not null) _catalog.Changed -= CatalogChanged;
        if (_session is not null)
        {
            _session.StateChanged -= SessionChanged;
            _session.ThumbnailReady -= ThumbnailReady;
        }
        _previewView?.Dispose();
        _audienceView?.Dispose();
        foreach (var channel in _channels) channel.Dispose();
    }
}

/// <summary>
/// The clip desk's Mark In scrubber: a rounded dark lane, an accent fill and a round handle, the
/// same control language as the Replay Switch rewind bar, so trimming a clip reads as one action.
/// </summary>
internal static class LiveClipScrubberStyle
{
    static Style? _style;
    static bool _tried;

    public static Style? For(Slider slider)
    {
        if (!_tried)
        {
            _tried = true;
            const string xaml = """
                <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                       xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Slider">
                  <Setter Property="Height" Value="24"/>
                  <Setter Property="IsMoveToPointEnabled" Value="True"/>
                  <Setter Property="Template">
                    <Setter.Value>
                      <ControlTemplate TargetType="Slider">
                        <Grid VerticalAlignment="Center" Height="20" Margin="2,0">
                          <Border Height="6" CornerRadius="3" Background="#1E2430" VerticalAlignment="Center"/>
                          <Track x:Name="PART_Track" Orientation="Horizontal" Height="20" VerticalAlignment="Center">
                            <Track.DecreaseRepeatButton>
                              <RepeatButton Command="{x:Static Slider.DecreaseLarge}" Focusable="False">
                                <RepeatButton.Template>
                                  <ControlTemplate TargetType="RepeatButton">
                                    <Border Height="6" CornerRadius="3" Background="#8DEBCB"/>
                                  </ControlTemplate>
                                </RepeatButton.Template>
                              </RepeatButton>
                            </Track.DecreaseRepeatButton>
                            <Track.IncreaseRepeatButton>
                              <RepeatButton Command="{x:Static Slider.IncreaseLarge}" Focusable="False">
                                <RepeatButton.Template><ControlTemplate TargetType="RepeatButton"><Border Background="Transparent"/></ControlTemplate></RepeatButton.Template>
                              </RepeatButton>
                            </Track.IncreaseRepeatButton>
                            <Track.Thumb>
                              <Thumb Width="14" Height="14" Cursor="Hand">
                                <Thumb.Template>
                                  <ControlTemplate TargetType="Thumb">
                                    <Ellipse Width="14" Height="14" Fill="#050505" Stroke="#8DEBCB" StrokeThickness="2"/>
                                  </ControlTemplate>
                                </Thumb.Template>
                              </Thumb>
                            </Track.Thumb>
                          </Track>
                        </Grid>
                      </ControlTemplate>
                    </Setter.Value>
                  </Setter>
                </Style>
                """;
            try { _style = XamlReader.Parse(xaml) as Style; }
            catch { _style = null; }
        }
        if (_style is not null) slider.Style = _style;
        return _style;
    }
}
