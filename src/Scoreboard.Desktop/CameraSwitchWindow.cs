using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// The camera-only Live Switch. It follows the same grammar as <see cref="LiveSwitchWindow"/> —
/// an eight-box multiview, programme and preview monitors, a source strip and a take/cut panel —
/// but every source is a capture device instead of a layout. A camera is loaded into Fill A or
/// Fill B; the take panel puts that fill on air and publishes the same picture through
/// <see cref="LiveClipsBus"/> for the Show page monitors.
/// </summary>
public sealed class CameraSwitchWindow : Window
{
    /// <summary>Raised after a local fill or page change so Work Together sends it at once.</summary>
    public static event Action? SharedChanged;
    bool _applyingShared;

    /// <summary>The fill values Work Together shares for Camera Switch: loaded cameras, target,
    /// current page and how many pages are open.</summary>
    public sealed class CameraSwitchSharedState
    {
        public int Target { get; set; }
        public int FillPage { get; set; }
        public int PageCount { get; set; }
        public List<string> Entries { get; set; } = [];
        public List<string> Labels { get; set; } = [];
    }

    readonly MediaSession? _session;
    readonly MediaPlayback? _playback;
    readonly ScorebugCatalog? _catalog;
    readonly VenueStore? _venue;
    readonly UserPreferences _preferences;
    readonly UniformGrid _multiview = new() { Rows = 2, Columns = 4 };
    readonly WrapPanel _cameraPanel = new() { Margin = new Thickness(0, 2, 0, 0) };
    readonly TextBlock _status = new() { FontSize = 11, Foreground = Solid("#B8C4D4"), TextWrapping = TextWrapping.Wrap };
    public const int FillCount = 12;
    public const int FillsPerPage = 2;
    public const int MaxPages = FillCount / FillsPerPage;
    /// <summary>Maximum fill pages (A..L = six pairs). Kept for older callers that expect the old constant.</summary>
    public const int FillPages = MaxPages;
    int _fillPageCount = 1;
    static string FillLetter(int fill) => ((char)('A' + Math.Clamp(fill, 0, FillCount - 1))).ToString();
    readonly TextBlock[] _fillStates = Enumerable.Range(0, FillCount)
        .Select(_ => new TextBlock { FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Solid("#8DEBCB"), TextTrimming = TextTrimming.CharacterEllipsis }).ToArray();
    readonly DispatcherTimer _timecodeWatch = new() { Interval = TimeSpan.FromMilliseconds(50) };
    // The venue timecode box at the top of the window, updated with the fill timecode lines.
    readonly TextBlock _topTimecode = new()
    {
        Text = VenueControlRuntime.TimecodeFor(), FontFamily = new FontFamily("Consolas"), FontSize = 16, FontWeight = FontWeights.Bold,
        Foreground = Solid("#8DEBCB"), VerticalAlignment = VerticalAlignment.Center,
        ToolTip = "The current venue timecode"
    };
    readonly TextBlock[] _fillTimecodes = Enumerable.Range(0, FillCount)
        .Select(_ => new TextBlock
        {
            Text = VenueControlRuntime.TimecodeFor(), FontFamily = new FontFamily("Consolas"), FontSize = 13, FontWeight = FontWeights.Bold,
            Foreground = Solid("#8DEBCB"), Margin = new Thickness(0, 2, 0, 0),
            ToolTip = "The venue timecode of the camera frame this fill is showing, or the current venue timecode when no camera is loaded"
        }).ToArray();
    readonly TextBlock[] _fillTagTimecodes = Enumerable.Range(0, FillCount)
        .Select(_ => new TextBlock
        {
            Text = VenueControlRuntime.TimecodeFor(), FontFamily = new FontFamily("Consolas"), FontSize = 11, FontWeight = FontWeights.Bold,
            Foreground = Solid("#8DEBCB"), Margin = new Thickness(2, -3, 0, 6),
            ToolTip = "The venue timecode of the camera frame this fill is showing, or the current venue timecode when no camera is loaded"
        }).ToArray();
    readonly TextBlock _onAir = new() { FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Solid("#FF9B9B") };
    readonly TextBlock _multiviewPage = new() { FontSize = 10, Foreground = Solid("#7C8A9C"), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _routeLabel = new() { FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Solid("#8DEBCB"), TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _routeSummary = new() { FontSize = 10, Foreground = Solid("#8C9AAC"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
    readonly Image[] _fillImages = Enumerable.Range(0, FillCount)
        .Select(_ => new Image { Stretch = Stretch.Uniform }).ToArray();
    readonly Border[] _fillCards = new Border[FillCount];
    readonly Border[] _targetBorders = new Border[FillCount];
    readonly Button[] _takeButtons = new Button[FillCount];
    readonly Grid _fillMonitors = new() { Margin = new Thickness(0, 0, 0, 8) };
    readonly WrapPanel _fillPageStrip = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
    readonly Button _restoreHiddenButton = new()
    {
        Content = "RESTORE HIDDEN", MinHeight = 24, FontSize = 9, Margin = new Thickness(0, 4, 0, 0),
        ToolTip = "Put every removed camera source back on the Camera Switch wall"
    };
    int _fillPage;
    readonly List<(CameraFeed Feed, Action<BitmapSource> Handler)> _wallHandlers = [];
    readonly List<TileState> _tileStates = [];
    readonly List<SourceItem> _sourceOrder = [];
    readonly string?[] _fillSources = new string?[FillCount];
    readonly StackPanel _slotPanel = new();
    readonly TextBlock _pageLabel = new() { FontSize = 9, Foreground = Solid("#7C8A9C"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 3, 0) };
    int _page;
    int _selectedSlot;
    bool _assigningSlot;
    readonly (CameraFeed? Feed, Action<BitmapSource>? Handler)[] _fillFeeds =
        new (CameraFeed? Feed, Action<BitmapSource>? Handler)[FillCount];
    readonly MediaEntry?[] _entries = new MediaEntry?[FillCount];
    int _target;
    int _onAirFill = -1;
    // Each fill carries its own output tag, independent of the camera loaded into it: Fill A
    // can feed one scorebug video box and Fill B another, and either choice survives a new camera.
    readonly ComboBox[] _fillTagBoxes = Enumerable.Range(0, FillCount)
        .Select(_ => new ComboBox { MinHeight = 26, Margin = new Thickness(0, 0, 0, 6), FontSize = 10 }).ToArray();
    bool _tagLoading;
    string _cameraSignature = "\u0000";
    // The hand-over a take plays over the camera cut. It offers the same clips as the layout live
    // switch, video hand-overs included, so one transition library drives both live surfaces.
    readonly ComboBox _transitionBox = new() { MinHeight = 26, Margin = new Thickness(0, 0, 0, 6), FontSize = 10 };
    Grid? _fxLayer;
    DispatcherTimer? _fxTimer;
    MediaElement? _fxElement;

    sealed record CameraTransition(string Label, LayoutTransition Kind, MotionClip? Clip = null, VideoTransition? Video = null)
    {
        public override string ToString() => Label;
    }

    const string OwnSwitch = "Camera's own switch";
    sealed record SourceItem(string Source, string Token, MediaEntry? Entry)
    {
        public bool IsCamera => Entry?.IsCamera == true;
        public string Label => Entry?.Label ?? Source;
    }
    sealed record TileState(SourceItem Item, Border ABadge, Border BBadge, Button RouteButton);
    sealed record SlotChoice(string Path, string Label) { public override string ToString() => Label; }
    /// <summary>One direct destination row: a Feed Manager feed or a source name. Value is the
    /// source/tag the camera is taken to; master feeds map to their MASTER A/B channel.</summary>
    sealed record DestinationChoice(string Value, string Label) { public override string ToString() => Label; }

    static Brush Solid(string hex) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));

    public CameraSwitchWindow(MediaSession? session, MediaPlayback? playback, ScorebugCatalog? catalog = null,
        VenueStore? venue = null, UserPreferences? preferences = null)
    {
        _session = session;
        _playback = playback;
        _catalog = catalog;
        _venue = venue;
        _preferences = preferences ?? PreferencesStore.Load();
        Title = "ScorePlus — Live Camera Switch";
        Width = 1360;
        Height = 900;
        MinWidth = 1080;
        MinHeight = 700;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        // Match Live Clips and the rest of the workspace: neutral black, not the old blue-black
        // operator panels. The camera wall and switch bays are all built from this palette.
        Background = Solid("#050505");
        Foreground = Solid("#F4F7FB");
        FontFamily = new FontFamily("Segoe UI");
        WindowOwnerGuard.Attach(this);

        var root = new Grid { Margin = new Thickness(14), Background = Solid("#050505") };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new DockPanel { Margin = new Thickness(2, 0, 2, 10), LastChildFill = true };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var timecodeBox = new Border
        {
            Background = Solid("#0A0A0A"), BorderBrush = Solid("#2A2A2A"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(9, 3, 9, 3), Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center, Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = "TIMECODE", FontSize = 8, FontWeight = FontWeights.Bold, Foreground = Solid("#7C8A9C") },
                    _topTimecode
                }
            }
        };
        ThemeManager.SetSkipTheme(timecodeBox, true);
        actions.Children.Add(timecodeBox);
        var returnLive = new Button { Content = "RETURN TO LIVE", MinHeight = 32, MinWidth = 126, Margin = new Thickness(0, 0, 6, 0) };
        returnLive.Click += (_, _) => ReturnToLive();
        var clear = new Button { Content = "CLEAR TARGET", MinHeight = 32, MinWidth = 110, Margin = new Thickness(0, 0, 6, 0) };
        clear.Click += (_, _) => Clear(_target);
        var clearAll = new Button
        {
            Content = "CLEAR ALL", MinHeight = 32, MinWidth = 96,
            ToolTip = "Clear every clip, image, replay, audio, camera and microphone from all live outputs"
        };
        clearAll.Click += (_, _) => ClearAllLiveOutputs();
        actions.Children.Add(returnLive);
        actions.Children.Add(clear);
        actions.Children.Add(clearAll);
        DockPanel.SetDock(actions, Dock.Right);
        header.Children.Add(actions);
        var titles = new StackPanel();
        titles.Children.Add(new TextBlock { Text = "LIVE CAMERA SWITCH", FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Solid("#F4F7FB") });
        titles.Children.Add(new TextBlock
        {
            Text = "Camera switching · eight cameras per page · Fill A/B preview · TAKE a camera directly to a chosen feed or source. Cameras can still route to displays and venue channels. Click to load the target fill; double-click to load and take.",
            FontSize = 10, Foreground = Solid("#8C9AAC"), Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap
        });
        header.Children.Add(titles);
        root.Children.Add(header);

        for (var fill = 0; fill < FillCount; fill++)
            (_fillCards[fill], _targetBorders[fill], _takeButtons[fill]) = BuildFillCard(fill);
        for (var fill = 0; fill < FillCount; fill++)
        {
            var index = fill;
            _fillTagBoxes[index].Tag = "output-tag";
            _fillTagBoxes[index].SelectionChanged += (_, _) => FillTagChanged(index, _fillTagBoxes[index]);
        }
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(302) });
        body.Children.Add(BuildStage());
        var side = BuildSwitchPanel();
        Grid.SetColumn(side, 1);
        body.Children.Add(side);
        Grid.SetRow(body, 1);
        root.Children.Add(body);

        var footer = new DockPanel { Margin = new Thickness(2, 8, 2, 0), LastChildFill = true };
        // _onAir belongs to the programme card in the switch panel. Adding it to the footer as
        // well gave it a second logical parent and stopped the window from opening.
        footer.Children.Add(_status);
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);
        Content = root;
        ThemeManager.SetSkipTheme(this, true);
        // Every fill action is on the keyboard too, and each one can be rebound in Settings · Keybinds.
        WindowKeybinds.Attach(this, WindowKeys.CameraSwitch, RunShortcut);
        _timecodeWatch.Tick += (_, _) => UpdateTimecodes();
        _timecodeWatch.Start();

        _onAir.Text = "PROGRAMME · layout";
        _session?.StateChanged += SessionChanged;
        PreviewSync.Changed += SharedPreviewChanged;
        // Feed Manager may change sources while this window sits behind it; pick up the new
        // source wall and fill dropdowns as soon as the operator returns to this window.
        Activated += (_, _) =>
        {
            RefreshCameras();
            RefreshOutputTags();
        };
        // A video hand-over made while this window is open joins the list without a restart.
        if (_catalog is not null) _catalog.Changed += CatalogChanged;
        if (_venue is not null) _venue.Saved += VenueChanged;
        Loaded += (_, _) =>
        {
            // Keep the neutral black window surface even if another window's theme pass has
            // already run in this process.
            Background = Solid("#050505");
            ShowFillPage(_fillPage, false);
            SelectTarget(_target);
            RefreshCameras();
            RefreshFillChrome();
        };
        Closed += (_, _) => Shutdown();
        RefreshCameras();
        RefreshCameraTransitions();
        ShowFillPage(0, false);
        SelectTarget(0);
        ApplySavedSharedState();
    }

    void NotifyShared()
    {
        if (_applyingShared) return;
        try { SharedChanged?.Invoke(); } catch { }
    }

    public ComboBox OutputTagBox => _fillTagBoxes[Math.Clamp(_target, 0, FillCount - 1)];
    public ComboBox FillATagBox => _fillTagBoxes[0];
    public ComboBox FillBTagBox => _fillTagBoxes[1];
    public ComboBox FillCTagBox => _fillTagBoxes[2];
    public ComboBox FillDTagBox => _fillTagBoxes[3];
    public ComboBox FillTagBoxFor(int fill) => _fillTagBoxes[Math.Clamp(fill, 0, FillCount - 1)];
    public ComboBox TransitionBox => _transitionBox;
    public int CameraTileCount => _sourceOrder.Count;
    public int MultiviewTileCount => _multiview.Children.Count;
    public string? TargetChannel => FillLetter(_target);
    public string? FillALabel => _entries[0]?.Label;
    public string? FillBLabel => _entries[1]?.Label;
    public string? FillCLabel => _entries[2]?.Label;
    public string? FillDLabel => _entries[3]?.Label;
    public string? FillLabelFor(int fill) => _entries[Math.Clamp(fill, 0, FillCount - 1)]?.Label;
    public int FillPageNumber => _fillPage + 1;
    public int FillPageCount => _fillPageCount;

    /// <summary>Shows another open pair of fills (A/B, C/D, ...). Nothing is taken or cleared.</summary>
    public void SelectFillPage(int page)
    {
        var next = Math.Clamp(page, 0, _fillPageCount - 1);
        if (next == _fillPage) return;
        ShowFillPage(next, true);
        NotifyShared();
        _status.Text = $"FILL PAGE {_fillPage + 1} · {FillLetter(_fillPage * FillsPerPage)}/{FillLetter(_fillPage * FillsPerPage + 1)} on the desk · nothing went to air";
    }

    /// <summary>Opens the next fill pair (up to 12 = A..L) and shows it. Nothing is taken or cleared.</summary>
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

    void ShowFillPage(int page, bool selectTarget)
    {
        _fillPage = Math.Clamp(page, 0, _fillPageCount - 1);
        var first = _fillPage * FillsPerPage;
        _fillMonitors.Children.Clear();
        _fillCards[first].Margin = new Thickness(0, 0, 5, 0);
        _fillCards[first + 1].Margin = new Thickness(5, 0, 0, 0);
        Grid.SetColumn(_fillCards[first], 0);
        Grid.SetColumn(_fillCards[first + 1], 1);
        _fillMonitors.Children.Add(_fillCards[first]);
        _fillMonitors.Children.Add(_fillCards[first + 1]);
        RebuildFillPageStrip();
        if (selectTarget || _target / FillsPerPage != _fillPage) _target = first;
        RefreshFillChrome();
        RefreshOutputTags();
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
        // '+' opens the next fill pair (C/D, then E/F, ... up to K/L = 12 fills).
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

    UIElement BuildFillPageStrip()
    {
        // Keep the FILLS strip clear of the camera wall: the extra top margin drops it below
        // the last camera row so tile content cannot visually touch or clip into its buttons.
        var row = new DockPanel { Margin = new Thickness(0, 14, 0, 6) };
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
    public int PageNumber => _page + 1;
    public string PageLabel => _pageLabel.Text;
    public IReadOnlyList<string> SourceSlots => _preferences.CameraSlots;

    UIElement BuildStage()
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
        var title = new StackPanel();
        title.Children.Add(Section("CAMERA MULTIVIEW"));
        title.Children.Add(new TextBlock { Text = "Eight cameras per page · red = programme · green = target fill", FontSize = 10, Foreground = Solid("#7C8A9C") });
        head.Children.Add(title);
        var nav = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var up = new Button { Content = "↑", MinWidth = 26, Padding = new Thickness(6, 2, 6, 2), ToolTip = "Move the selected camera earlier" };
        up.Click += (_, _) => MoveSlot(-1);
        var down = new Button { Content = "↓", MinWidth = 26, Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(2, 0, 8, 0), ToolTip = "Move the selected camera later" };
        down.Click += (_, _) => MoveSlot(1);
        var prev = new Button { Content = "‹", MinWidth = 26, Padding = new Thickness(6, 2, 6, 2), ToolTip = "Previous page of cameras" };
        prev.Click += (_, _) => ChangePage(-1);
        var next = new Button { Content = "›", MinWidth = 26, Padding = new Thickness(6, 2, 6, 2), ToolTip = "Next page of cameras" };
        next.Click += (_, _) => ChangePage(1);
        nav.Children.Add(up);
        nav.Children.Add(down);
        nav.Children.Add(prev);
        nav.Children.Add(_pageLabel);
        nav.Children.Add(next);
        DockPanel.SetDock(_multiviewPage, Dock.Right);
        nav.Children.Add(_multiviewPage);
        DockPanel.SetDock(nav, Dock.Right);
        head.Children.Add(nav);
        stack.Children.Add(head);

        _multiview.Height = 286;
        _multiview.Margin = new Thickness(0, 0, 0, 10);
        _multiview.ClipToBounds = true;
        var wall = new Border
        {
            Background = Solid("#050505"), BorderBrush = Solid("#2A2A2A"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(4), ClipToBounds = true, Child = _multiview
        };
        stack.Children.Add(wall);

        stack.Children.Add(BuildFillPageStrip());
        _fillMonitors.ColumnDefinitions.Add(new ColumnDefinition());
        _fillMonitors.ColumnDefinitions.Add(new ColumnDefinition());
        stack.Children.Add(_fillMonitors);

        // The strip of camera thumbnails under the fills is gone: the multiview above and the
        // source slots on the switch panel already list every input, and the third copy of the
        // same tiles only took height from the two fill monitors.
        return stack;
    }

    UIElement BuildSwitchPanel()
    {
        var card = new Border
        {
            Background = Solid("#101010"), BorderBrush = Solid("#2A2A2A"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(12)
        };
        var stack = new StackPanel();
        stack.Children.Add(Section("SWITCH"));
        stack.Children.Add(new TextBlock { Text = "TARGET FILL", FontSize = 9, FontWeight = FontWeights.Bold, Foreground = Solid("#7C8A9C") });
        var targetButtons = new UniformGrid { Columns = 2, Margin = new Thickness(0, 4, 0, 10) };
        var a = new Button { Content = "FILL A", MinHeight = 30, Margin = new Thickness(0, 0, 3, 0) };
        var b = new Button { Content = "FILL B", MinHeight = 30, Margin = new Thickness(3, 0, 0, 0) };
        a.Click += (_, _) => SelectTarget(0);
        b.Click += (_, _) => SelectTarget(1);
        targetButtons.Children.Add(a);
        targetButtons.Children.Add(b);
        stack.Children.Add(targetButtons);
        // Each fill owns its source/feed destination, and that picker lives inside its own fill
        // card so TAKE, CUT and CLEAR are beside it.
        stack.Children.Add(new TextBlock
        {
            Text = "TRANSITION", FontSize = 9, FontWeight = FontWeights.Bold,
            Foreground = Solid("#7C8A9C"), Margin = new Thickness(0, 0, 0, 3)
        });
        _transitionBox.Tag = "camera-transition";
        _transitionBox.ToolTip = "The hand-over played over the cut. A video transition draws its own box on air.";
        stack.Children.Add(_transitionBox);

        var take = new Button
        {
            Content = "TAKE TARGET → PROGRAMME", MinHeight = 42, FontWeight = FontWeights.Bold,
            Background = Solid("#12352C"), Foreground = Solid("#8DEBCB"), BorderBrush = Solid("#2E6F5D"),
            Margin = new Thickness(0, 0, 0, 6)
        };
        take.Click += (_, _) => Take(_target);
        stack.Children.Add(take);
        var cut = new Button { Content = "CUT TARGET → PROGRAMME", MinHeight = 32, Margin = new Thickness(0, 0, 0, 10) };
        cut.Click += (_, _) => Take(_target, cut: true);
        stack.Children.Add(cut);

        // The A/B take buttons live inside their fill cards. Re-adding them here gave them a
        // second logical parent and made the window fail to open.
        stack.Children.Add(Section("PROGRAMME"));
        stack.Children.Add(new Border
        {
            Background = Solid("#0A0A0A"), BorderBrush = Solid("#2A2A2A"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5), Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 8),
            Child = _onAir
        });
        stack.Children.Add(new TextBlock
        {
            Text = "The programme monitor follows the fill on air. Returning to Live releases the source and restores the published layout.",
            FontSize = 10, Foreground = Solid("#7C8A9C"), TextWrapping = TextWrapping.Wrap
        });
        stack.Children.Add(new Separator { Margin = new Thickness(0, 12, 0, 10), Opacity = 0.3 });
        stack.Children.Add(Section("CAMERA SLOTS"));
        stack.Children.Add(new TextBlock
        {
            Text = "Choose which camera sits in each of the eight slots. ↑/↓ reorders the selected camera; ‹ › page the wall.",
            FontSize = 9, Foreground = Solid("#7C8A9C"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5)
        });
        stack.Children.Add(_slotPanel);
        _restoreHiddenButton.Click += (_, _) => RestoreHiddenCameras();
        _restoreHiddenButton.Visibility = Visibility.Collapsed;
        stack.Children.Add(_restoreHiddenButton);
        stack.Children.Add(new Separator { Margin = new Thickness(0, 12, 0, 10), Opacity = 0.3 });
        stack.Children.Add(Section("ROUTING · TARGET FILL"));
        stack.Children.Add(_routeLabel);
        stack.Children.Add(_routeSummary);
        var editRoute = new Button { Content = "EDIT ROUTING", MinHeight = 30, Margin = new Thickness(0, 7, 0, 0) };
        editRoute.ToolTip = "Choose any number of displays, venue channels and sources — or follow the programme default";
        editRoute.Click += (_, _) => EditRouteForTarget();
        stack.Children.Add(editRoute);
        var editProgramme = new Button { Content = "PROGRAMME ROUTING", MinHeight = 28, Margin = new Thickness(0, 4, 0, 0) };
        editProgramme.ToolTip = "The house displays and channels every camera follows unless it overrides them";
        editProgramme.Click += (_, _) => EditProgrammeRoute();
        stack.Children.Add(editProgramme);
        stack.Children.Add(new Separator { Margin = new Thickness(0, 12, 0, 10), Opacity = 0.3 });
        stack.Children.Add(Section("QUICK GUIDE"));
        stack.Children.Add(new TextBlock
        {
            Text = "1 · Pick Fill A or Fill B as the target.\n2 · Click a camera to load it into that fill.\n3 · Choose the fill's destination: a source or Feed Manager feed.\n4 · TAKE sends that camera directly to the chosen source or feed. GLOBAL plays in every video source and master feeds drive MASTER A/B.",
            FontSize = 10, Foreground = Solid("#8C9AAC"), TextWrapping = TextWrapping.Wrap, LineHeight = 18
        });
        card.Child = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        return card;
    }

    (Border Card, Border Target, Button Take) BuildFillCard(int fill)
    {
        var title = $"FILL {FillLetter(fill)}";
        var image = _fillImages[fill];
        var state = _fillStates[fill];
        var card = new Border
        {
            Background = Solid("#101010"), BorderBrush = Solid("#2A2A2A"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7), Padding = new Thickness(7), Cursor = System.Windows.Input.Cursors.Hand
        };
        var stack = new StackPanel();
        var head = new DockPanel { LastChildFill = true };
        var name = new TextBlock { Text = title, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Solid("#F4F7FB") };
        var target = new Border
        {
            Background = Solid("#18211C"), CornerRadius = new CornerRadius(3), Padding = new Thickness(5, 1, 5, 1),
            Child = new TextBlock { Text = "TARGET", FontSize = 8, FontWeight = FontWeights.Bold, Foreground = Solid("#8DEBCB") },
            Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Right
        };
        DockPanel.SetDock(target, Dock.Right);
        head.Children.Add(target);
        head.Children.Add(name);
        stack.Children.Add(head);
        var picture = new Border
        {
            Height = 188, Background = Brushes.Black, CornerRadius = new CornerRadius(4), ClipToBounds = true,
            Margin = new Thickness(0, 5, 0, 5), Child = new Viewbox
            {
                Stretch = Stretch.Uniform, StretchDirection = StretchDirection.Both,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Child = image
            }
        };
        stack.Children.Add(picture);
        state.Text = "No camera loaded";
        stack.Children.Add(state);
        stack.Children.Add(_fillTimecodes[fill]);
        stack.Children.Add(new TextBlock
        {
            Text = "SOURCE / FEED", FontSize = 9, FontWeight = FontWeights.Bold,
            Foreground = Solid("#7C8A9C"), Margin = new Thickness(0, 4, 0, 3)
        });
        _fillTagBoxes[fill].Margin = new Thickness(0, 0, 0, 2);
        stack.Children.Add(_fillTagBoxes[fill]);
        _fillTagTimecodes[fill].Margin = new Thickness(2, 0, 0, 2);
        stack.Children.Add(_fillTagTimecodes[fill]);
        var buttons = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        var take = new Button { Content = $"TAKE {FillLetter(fill)}", MinHeight = 30, Margin = new Thickness(0, 0, 3, 0) };
        take.Click += (_, _) => Take(fill);
        Grid.SetColumn(take, 0);
        buttons.Children.Add(take);
        var cut = new Button
        {
            Content = "CUT", MinHeight = 30, Margin = new Thickness(3, 0, 3, 0),
            ToolTip = "Cut this fill's camera to its source/feed with no transition"
        };
        cut.Click += (_, _) => Take(fill, cut: true);
        Grid.SetColumn(cut, 1);
        buttons.Children.Add(cut);
        var clear = new Button
        {
            Content = "CLEAR", MinHeight = 30, Margin = new Thickness(3, 0, 0, 0),
            ToolTip = "Clear this fill and stop its camera"
        };
        clear.Click += (_, _) => Clear(fill);
        Grid.SetColumn(clear, 2);
        buttons.Children.Add(clear);
        stack.Children.Add(buttons);
        card.Child = stack;
        card.MouseLeftButtonDown += (_, _) => SelectTarget(fill);
        return (card, target, take);
    }

    /// <summary>
    /// Runs one Camera Switch shortcut. The list matches the buttons: fills, takes, cuts, clear and
    /// return to live, plus stepping through the wall.
    /// </summary>
    bool RunShortcut(string action)
    {
        switch (action)
        {
            case "cswitch.targetA": SelectTarget(0); return true;
            case "cswitch.targetB": SelectTarget(1); return true;
            case "cswitch.targetC": SelectTarget(2); return true;
            case "cswitch.targetD": SelectTarget(3); return true;
            case "cswitch.targetE": SelectTarget(4); return true;
            case "cswitch.targetF": SelectTarget(5); return true;
            case "cswitch.targetG": SelectTarget(6); return true;
            case "cswitch.targetH": SelectTarget(7); return true;
            case "cswitch.targetI": SelectTarget(8); return true;
            case "cswitch.targetJ": SelectTarget(9); return true;
            case "cswitch.targetK": SelectTarget(10); return true;
            case "cswitch.targetL": SelectTarget(11); return true;
            case "cswitch.takeA": Take(0); return true;
            case "cswitch.cutA": Take(0, cut: true); return true;
            case "cswitch.takeB": Take(1); return true;
            case "cswitch.cutB": Take(1, cut: true); return true;
            case "cswitch.takeC": Take(2); return true;
            case "cswitch.cutC": Take(2, cut: true); return true;
            case "cswitch.takeD": Take(3); return true;
            case "cswitch.cutD": Take(3, cut: true); return true;
            case "cswitch.takeE": Take(4); return true;
            case "cswitch.cutE": Take(4, cut: true); return true;
            case "cswitch.takeF": Take(5); return true;
            case "cswitch.cutF": Take(5, cut: true); return true;
            case "cswitch.takeG": Take(6); return true;
            case "cswitch.cutG": Take(6, cut: true); return true;
            case "cswitch.takeH": Take(7); return true;
            case "cswitch.cutH": Take(7, cut: true); return true;
            case "cswitch.takeI": Take(8); return true;
            case "cswitch.cutI": Take(8, cut: true); return true;
            case "cswitch.takeJ": Take(9); return true;
            case "cswitch.cutJ": Take(9, cut: true); return true;
            case "cswitch.takeK": Take(10); return true;
            case "cswitch.cutK": Take(10, cut: true); return true;
            case "cswitch.takeL": Take(11); return true;
            case "cswitch.cutL": Take(11, cut: true); return true;
            case "cswitch.clearA": Clear(0); return true;
            case "cswitch.clearB": Clear(1); return true;
            case "cswitch.clearC": Clear(2); return true;
            case "cswitch.clearD": Clear(3); return true;
            case "cswitch.clearE": Clear(4); return true;
            case "cswitch.clearF": Clear(5); return true;
            case "cswitch.clearG": Clear(6); return true;
            case "cswitch.clearH": Clear(7); return true;
            case "cswitch.clearI": Clear(8); return true;
            case "cswitch.clearJ": Clear(9); return true;
            case "cswitch.clearK": Clear(10); return true;
            case "cswitch.clearL": Clear(11); return true;
            case "cswitch.nextcamera": StepCamera(1); return true;
            case "cswitch.previouscamera": StepCamera(-1); return true;
            case "cswitch.live": ReturnToLive(); return true;
            default: return false;
        }
    }

    /// <summary>Loads the next or previous source on the wall into the target fill.</summary>
    void StepCamera(int delta)
    {
        var sources = _sourceOrder.Where(item => item.Entry is not null).ToList();
        if (sources.Count == 0)
        {
            _status.Text = "No cameras on the wall yet. Add a camera in Media or connect one and reopen Camera Switch.";
            return;
        }
        var entry = _entries[_target];
        var current = entry is null ? -1 : sources.FindIndex(item => SamePath(item.Entry!, entry.Path));
        var next = current < 0 ? 0 : (current + delta + sources.Count) % sources.Count;
        Load(sources[next].Entry!, _target, sources[next].Source);
    }

    /// <summary>Puts the published layout back and releases every camera route.</summary>
    void ReturnToLive()
    {
        ClearCameraTransition();
        _session?.ReturnToLive();
        CameraRouting.Clear();
        _onAirFill = -1;
        _onAir.Text = "PROGRAMME · layout returned";
        LiveClipsBus.Shared.SetLive("Layout", null);
        _status.Text = "Returned the programme to the published layout.";
        RefreshFillChrome();
    }

    /// <summary>CLEAR ALL: takes every media source off every live output and resets this desk's on-air state.</summary>
    void ClearAllLiveOutputs()
    {
        ClearCameraTransition();
        _session?.ClearLiveOutputs();
        CameraRouting.Clear();
        _onAirFill = -1;
        _onAir.Text = "PROGRAMME · layout";
        LiveClipsBus.Shared.SetLive("Layout", null);
        _status.Text = "All live outputs cleared · every clip, image, replay, audio, camera and microphone is off the programme.";
        RefreshTileBadges();
        RefreshFillChrome();
        RefreshRouteSummary();
        RefreshOutputTags();
        NotifyShared();
    }

    void SelectTarget(int fill)
    {
        _target = Math.Clamp(fill, 0, FillCount - 1);
        if (_target / FillsPerPage >= _fillPageCount) _fillPageCount = Math.Min(MaxPages, _target / FillsPerPage + 1);
        if (_target / FillsPerPage != _fillPage) ShowFillPage(_target / FillsPerPage, false);
        RefreshFillChrome();
        RefreshRouteSummary();
        RefreshOutputTags();
        NotifyShared();
        _status.Text = $"Loading cameras into FILL {FillLetter(_target)}. Click a camera, or double-click to take it straight to its destination.";
    }

    /// <summary>Keeps every fill destination picker current: each shows a direct Feed Manager feed
    /// or source, defaulting to the loaded camera's own source until the operator picks another.</summary>
    void RefreshOutputTags()
    {
        _tagLoading = true;
        try
        {
            for (var fill = 0; fill < FillCount; fill++) FillFillTagBox(_fillTagBoxes[fill], _entries[fill], fill);
        }
        finally { _tagLoading = false; }
    }

    void FillFillTagBox(ComboBox box, MediaEntry? entry, int fill)
    {
        var current = EffectiveDestination(fill, entry);
        var choices = BuildDestinationChoices(current);
        box.ItemsSource = choices;
        box.IsEnabled = choices.Count > 0;
        box.SelectedItem = current is null
            ? choices.FirstOrDefault()
            : choices.FirstOrDefault(choice => string.Equals(choice.Value, current, StringComparison.OrdinalIgnoreCase)) ?? choices.FirstOrDefault();
        box.ToolTip = entry is null
            ? $"The source or Feed Manager feed Fill {FillLetter(fill)} takes its camera to. Choose a destination, then load a camera."
            : $"The source or Feed Manager feed Fill {FillLetter(fill)} sends {entry.Label} to directly. GLOBAL plays in every video source; master feeds drive MASTER A/B.";
    }

    /// <summary>The direct destination stored for a fill, or null when it follows the camera's own source.</summary>
    string? FillTag(int fill)
    {
        var raw = _preferences.GetCameraFillTag(fill) ?? "";
        return string.IsNullOrWhiteSpace(raw) ? null : MediaLibrary.NormalizeTag(raw);
    }

    void FillTagChanged(int fill, ComboBox box)
    {
        if (_tagLoading || box.SelectedItem is not DestinationChoice choice) return;
        var saved = ResolveOutputSource(choice.Value);
        _preferences.SetCameraFillTag(fill, saved);
        try { PreferencesStore.Save(_preferences); } catch { }
        var entry = _entries[fill];
        _status.Text = entry is null
            ? $"FILL {FillLetter(fill)} destination set to {choice.Label}. Load a camera to take this fill there."
            : $"{entry.Label} in FILL {FillLetter(fill)} will take directly to {saved} ({choice.Label}).";
        RefreshRouteSummary();
    }

    /// <summary>The direct destination for a fill: the saved pick, else the camera's own source name.</summary>
    string? EffectiveDestination(int fill, MediaEntry? entry)
    {
        var saved = FillTag(fill);
        if (!string.IsNullOrWhiteSpace(saved)) return ResolveOutputSource(saved);
        return entry is null ? null : ResolveOutputSource(CameraDestination(entry));
    }

    /// <summary>The camera's own direct source, never a multi-source route list.</summary>
    static string CameraDestination(MediaEntry entry)
    {
        var first = MediaLibrary.SplitTags(entry.Tag).FirstOrDefault();
        var name = string.IsNullOrWhiteSpace(first) ? MediaLibrary.NormalizeTag(entry.Tag) : MediaLibrary.NormalizeSource(first);
        if (name.Length == 0 || string.Equals(name, MediaLibrary.DefaultTag, StringComparison.OrdinalIgnoreCase))
            name = "Camera";
        return name;
    }

    /// <summary>Lists Feed Manager feeds and sources directly. Regular feeds use their feed name,
    /// master feeds map to MASTER A/B, GLOBAL stays GLOBAL and sources keep their own names.</summary>
    List<DestinationChoice> BuildDestinationChoices(string? current)
    {
        var choices = new List<DestinationChoice>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? value, string label)
        {
            var resolved = ResolveOutputSource(value);
            if (resolved.Length == 0 || !seen.Add(resolved)) return;
            choices.Add(new DestinationChoice(resolved, label.Replace("{value}", resolved, StringComparison.Ordinal)));
        }
        var store = FeedManagerStore.Load();
        store.Normalize();
        foreach (var feed in store.Feeds.Where(feed => feed.Kind != MediaFeedKind.Program))
        {
            if (feed.Kind == MediaFeedKind.Master)
            {
                var channel = ResolveOutputSource(feed.Name);
                Add(channel, $"FEED · {feed.Name} → {{value}}");
            }
            else
            {
                var name = MediaLibrary.NormalizeSource(feed.Name);
                if (name.Length > 0) Add(name, $"FEED · {name}");
            }
        }
        Add(MediaLibrary.AnyTag, $"{MediaLibrary.AnyTag} · every video source");
        foreach (var source in store.AllSourceNames(_session, _preferences, _catalog))
        {
            var normalized = MediaLibrary.NormalizeSource(source);
            if (normalized.Length == 0 || MediaLibrary.IsAnyTag(normalized)) continue;
            if (string.Equals(normalized, MediaLibrary.DefaultTag, StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalized, MediaLibrary.ReplayTagName, StringComparison.OrdinalIgnoreCase)) continue;
            Add(normalized, $"SOURCE · {normalized}");
        }
        foreach (var feed in store.Feeds.Where(feed => feed.Kind != MediaFeedKind.Program))
        {
            var input = MediaLibrary.NormalizeSource(feed.Source);
            if (input.Length == 0 || MediaLibrary.IsAnyTag(input)
                || string.Equals(input, MediaLibrary.DefaultTag, StringComparison.OrdinalIgnoreCase)) continue;
            Add(input, $"SOURCE · {input}");
        }
        if (!string.IsNullOrWhiteSpace(current)) Add(current, "SOURCE · {value} · current");
        return choices;
    }

    /// <summary>Maps a master feed name chosen as an override to the MASTER A/B channel it drives;
    /// GLOBAL and ordinary sources stay as chosen.</summary>
    static string ResolveOutputSource(string? source)
    {
        var normalized = MediaLibrary.NormalizeTag(source);
        var master = MediaLibrary.CanonicalMasterTag(normalized);
        if (master.Length > 0) return master;
        try
        {
            var feed = FeedManagerStore.Load().Feeds.FirstOrDefault(item => item.Kind == MediaFeedKind.Master
                && string.Equals(MediaLibrary.NormalizeSource(item.Name), MediaLibrary.NormalizeSource(normalized), StringComparison.OrdinalIgnoreCase));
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

    /// <summary>The capture cameras Camera Switch lists: the library's camera entries plus any
    /// device the session reports. No media clips and no Feed Manager sources are listed here.</summary>
    List<SourceItem> BuildCameraItems()
    {
        var entries = new List<MediaEntry>();
        void AddEntry(MediaEntry entry)
        {
            if (!entry.IsCamera) return;
            if (entries.Any(existing => existing.CameraIndex == entry.CameraIndex || SamePathText(existing.Path, entry.Path))) return;
            entries.Add(entry);
        }
        if (_session is not null)
        {
            foreach (var entry in _session.Library.Where(entry => entry.IsCamera).OrderBy(entry => entry.CameraIndex))
                AddEntry(entry);
            foreach (var device in _session.CameraDevices().OrderBy(device => device.Index))
            {
                if (entries.Any(existing => existing.CameraIndex == device.Index)) continue;
                var label = string.IsNullOrWhiteSpace(device.Label) ? CameraFeed.CameraName(device.Index) : device.Label;
                AddEntry(new MediaEntry(MediaLibrary.CameraPath(device.Index), "Camera", Name: label, CameraDevice: device.Index));
            }
        }
        return entries.OrderBy(entry => entry.CameraIndex).Select(entry =>
            new SourceItem(CameraDestination(entry), entry.Path, entry)).ToList();
    }

    /// <summary>Reads an old source token (source:Name, feed name, route source or tag) and returns
    /// the camera it used to resolve to so existing CameraSlots keep working.</summary>
    SourceItem? MigrateSlotToken(string? token, List<SourceItem> cameras)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        var raw = token.Trim();
        if (raw.StartsWith("source:", StringComparison.OrdinalIgnoreCase)) raw = raw[7..].Trim();
        if (raw.StartsWith("camera:", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(raw[7..], out var cameraNumber))
            return cameras.FirstOrDefault(item => item.Entry is not null && item.Entry.CameraIndex == cameraNumber);
        var wanted = MediaLibrary.NormalizeSource(raw);
        if (wanted.Length == 0) return null;
        foreach (var camera in cameras)
        {
            if (camera.Entry is not { } entry) continue;
            if (string.Equals(CameraDestination(entry), wanted, StringComparison.OrdinalIgnoreCase)
                || entry.TagList.Any(tag => MediaLibrary.SourceMatches(wanted, tag))) return camera;
        }
        try
        {
            var store = FeedManagerStore.Load();
            store.Normalize();
            var registered = store.Sources.FirstOrDefault(source =>
                string.Equals(MediaLibrary.NormalizeSource(source.Name), wanted, StringComparison.OrdinalIgnoreCase));
            if (registered is not null && !string.IsNullOrWhiteSpace(registered.Path))
            {
                if (MediaLibrary.CameraIndex(registered.Path) is int device)
                {
                    var match = cameras.FirstOrDefault(item => item.Entry is not null && item.Entry.CameraIndex == device);
                    if (match is not null) return match;
                }
                var byPath = cameras.FirstOrDefault(item => item.Entry is not null && SamePathText(item.Entry.Path, registered.Path));
                if (byPath is not null) return byPath;
            }
            foreach (var feed in store.Feeds.Where(feed => feed.Kind != MediaFeedKind.Program))
            {
                var feedName = MediaLibrary.NormalizeSource(feed.Name);
                if (!string.Equals(feedName, wanted, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(MediaLibrary.NormalizeSource(feed.Source), wanted, StringComparison.OrdinalIgnoreCase)) continue;
                var input = (feed.Source ?? "").Trim();
                if (input.Length == 0) continue;
                if (MediaLibrary.CameraIndex(input) is int inputDevice)
                {
                    var match = cameras.FirstOrDefault(item => item.Entry is not null && item.Entry.CameraIndex == inputDevice);
                    if (match is not null) return match;
                }
                var normalized = MediaLibrary.NormalizeSource(input);
                var byTag = cameras.FirstOrDefault(item => item.Entry is { } entry
                    && (string.Equals(CameraDestination(entry), normalized, StringComparison.OrdinalIgnoreCase)
                        || entry.TagList.Any(tag => MediaLibrary.SourceMatches(normalized, tag))));
                if (byTag is not null) return byTag;
            }
            var route = _preferences.CameraRoutes.FirstOrDefault(item => item is not null
                && MediaLibrary.SplitTags(item.TagOverride).Any(tag => MediaLibrary.SourceMatches(wanted, tag)));
            if (route is not null)
                return cameras.FirstOrDefault(item => item.Entry is not null && item.Entry.CameraIndex == route.CameraIndex);
        }
        catch { }
        return null;
    }

    bool IsHiddenToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        var clean = token.Trim();
        return (_preferences.CameraWallHidden ?? []).Any(hidden =>
            string.Equals(hidden, clean, StringComparison.OrdinalIgnoreCase)
            || SamePathText(hidden, clean));
    }

    bool IsHiddenSource(SourceItem item) =>
        IsHiddenToken(item.Token) || IsHiddenToken(item.Source)
        || (item.Entry is not null && IsHiddenToken(item.Entry.Path));

    void UpdateRestoreHiddenButton()
    {
        var count = (_preferences.CameraWallHidden ?? []).Count;
        _restoreHiddenButton.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _restoreHiddenButton.Content = count > 0 ? $"RESTORE {count} HIDDEN" : "RESTORE HIDDEN";
    }

    void RefreshCameras()
    {
        var available = BuildCameraItems();
        _preferences.CameraWallHidden ??= [];
        // The saved slots are the camera order: blank cells stay blank, and a camera that has never
        // been placed drops into the first free slot. New cameras beyond eight make another page.
        var slots = Slots();
        var dirty = false;
        for (var index = 0; index < slots.Count; index++)
        {
            if (string.IsNullOrWhiteSpace(slots[index])) continue;
            if (IsHiddenToken(slots[index]))
            {
                slots[index] = "";
                dirty = true;
                continue;
            }
            var current = available.FirstOrDefault(item => TokenMatches(item, slots[index]))
                ?? MigrateSlotToken(slots[index], available);
            if (current is null || IsHiddenSource(current)
                || slots.Skip(index + 1).Any(other => TokenMatches(current, other)))
            {
                slots[index] = "";
                dirty = true;
                continue;
            }
            if (!string.Equals(slots[index], current.Token, StringComparison.OrdinalIgnoreCase))
            {
                slots[index] = current.Token;
                dirty = true;
            }
        }
        foreach (var item in available)
        {
            if (IsHiddenSource(item)) continue;
            if (slots.Any(token => TokenMatches(item, token))) continue;
            var blank = slots.FindIndex(string.IsNullOrWhiteSpace);
            if (blank < 0) { slots.Add(item.Token); dirty = true; }
            else { slots[blank] = item.Token; dirty = true; }
        }
        _preferences.CameraSlots = slots;
        if (dirty) SaveSlots();
        _sourceOrder.Clear();
        foreach (var token in slots)
        {
            var item = available.FirstOrDefault(candidate => TokenMatches(candidate, token));
            if (item is not null && !IsHiddenSource(item)) _sourceOrder.Add(item);
        }
        UpdateRestoreHiddenButton();

        var pages = Math.Max(1, (slots.Count + 7) / 8);
        _page = Math.Clamp(_page, 0, pages - 1);
        var signature = string.Join("|", slots) + "#" + _page + "#"
            + string.Join("|", available.Select(item => $"{item.Source}:{item.Token}:{item.Entry?.Path ?? ""}:{item.Label}"));
        if (signature == _cameraSignature) return;
        _cameraSignature = signature;
        foreach (var (feed, handler) in _wallHandlers) feed.FrameReady -= handler;
        _wallHandlers.Clear();
        _tileStates.Clear();
        _multiview.Children.Clear();
        _cameraPanel.Children.Clear();
        for (var offset = 0; offset < 8; offset++)
        {
            var index = _page * 8 + offset;
            var token = index < slots.Count ? slots[index] : "";
            var item = _sourceOrder.FirstOrDefault(candidate => TokenMatches(candidate, token));
            if (item is not null) _multiview.Children.Add(SourceTile(item, compact: false));
            else _multiview.Children.Add(EmptyMultiviewCell(index));
        }
        _pageLabel.Text = $"{_page + 1} / {pages}";
        _multiviewPage.Text = $"{_sourceOrder.Count} CAMERA{(_sourceOrder.Count == 1 ? "" : "S")}";
        if (_sourceOrder.Count == 0)
        {
            _cameraPanel.Children.Add(new TextBlock
            {
                Text = "No cameras found. Add a camera in Media or connect one and reopen Camera Switch.",
                FontSize = 11, Foreground = Solid("#8A98AA"), Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap
            });
        }
        RefreshSlotPickers();
        RefreshTileBadges();
    }

    static bool TokenMatches(SourceItem item, string? token) =>
        !string.IsNullOrWhiteSpace(token)
        && (string.Equals(item.Token, token, StringComparison.OrdinalIgnoreCase)
            || string.Equals(item.Source, token, StringComparison.OrdinalIgnoreCase)
            || (item.Entry is not null && SamePathText(item.Entry.Path, token)));

    List<string> Slots()
    {
        var slots = _preferences.CameraSlots ??= [];
        while (slots.Count < 8) slots.Add(string.Empty);
        return slots;
    }

    void SaveSlots()
    {
        try { PreferencesStore.Save(_preferences); } catch { }
    }

    void RefreshSlotPickers()
    {
        _assigningSlot = true;
        try
        {
            _slotPanel.Children.Clear();
            var slots = Slots();
            for (var offset = 0; offset < 8; offset++)
            {
                var index = _page * 8 + offset;
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
                var number = new TextBlock
                {
                    Text = $"{(index + 1):00}", Width = 22, FontSize = 9, Foreground = Solid("#7C8A9C"),
                    VerticalAlignment = VerticalAlignment.Center
                };
                DockPanel.SetDock(number, Dock.Left);
                row.Children.Add(number);
                var box = new ComboBox { MinHeight = 24, FontSize = 10, Tag = index };
                var choices = new List<SlotChoice> { new("", "— empty —") };
                foreach (var item in _sourceOrder)
                    choices.Add(new SlotChoice(item.Token, item.Entry is null
                        ? item.Source
                        : $"{item.Entry.Label} · CAM {item.Entry.CameraIndex + 1}"));
                box.ItemsSource = choices;
                var current = index < slots.Count ? slots[index] : string.Empty;
                box.SelectedItem = choices.FirstOrDefault(choice => SamePathText(choice.Path, current)) ?? choices[0];
                box.SelectionChanged += (_, _) => SlotChanged(box);
                row.Children.Add(box);
                _slotPanel.Children.Add(row);
            }
        }
        finally { _assigningSlot = false; }
    }

    void SlotChanged(ComboBox box)
    {
        if (_assigningSlot || box.Tag is not int slot || box.SelectedItem is not SlotChoice choice) return;
        // Rebuilding the pickers from inside a picker's SelectionChanged removes the control that
        // is still raising the event; let the combo finish first.
        Dispatcher.BeginInvoke(() => AssignSlot(slot, choice.Path));
    }

    void AssignSlot(int slot, string? path)
    {
        var slots = Slots();
        while (slots.Count <= slot) slots.Add(string.Empty);
        var previous = slots[slot];
        if (string.IsNullOrWhiteSpace(path)) slots[slot] = string.Empty;
        else
        {
            var existing = slots.FindIndex(candidate => SamePathText(candidate, path));
            if (existing >= 0 && existing != slot) slots[existing] = previous;
            slots[slot] = path;
        }
        _preferences.CameraSlots = slots;
        if (!string.IsNullOrWhiteSpace(path))
        {
            var restored = (path ?? "").Trim();
            (_preferences.CameraWallHidden ??= []).RemoveAll(entry =>
                string.Equals(entry, restored, StringComparison.OrdinalIgnoreCase) || SamePathText(entry, restored));
        }
        _selectedSlot = slot;
        SaveSlots();
        _cameraSignature = "\u0000";
        RefreshCameras();
        _status.Text = string.IsNullOrWhiteSpace(path)
            ? $"CAMERA SLOT {slot + 1} cleared."
            : $"CAMERA SLOT {slot + 1} · {_sourceOrder.FirstOrDefault(item => TokenMatches(item, path))?.Label ?? path}";
    }

    void ChangePage(int delta)
    {
        var pages = Math.Max(1, (Slots().Count + 7) / 8);
        var next = Math.Clamp(_page + delta, 0, pages - 1);
        if (next == _page) return;
        _page = next;
        _cameraSignature = "\u0000";
        RefreshCameras();
    }

    void MoveSlot(int delta)
    {
        var slots = Slots();
        var source = _selectedSlot;
        if (source < 0 || source >= slots.Count || string.IsNullOrWhiteSpace(slots[source]))
        {
            _status.Text = "CAMERA ORDER · click a camera tile first.";
            return;
        }
        var target = source + delta;
        if (target < 0 || target >= slots.Count) return;
        (slots[source], slots[target]) = (slots[target], slots[source]);
        _preferences.CameraSlots = slots;
        _selectedSlot = target;
        _page = target / 8;
        SaveSlots();
        _cameraSignature = "\u0000";
        RefreshCameras();
        _status.Text = $"CAMERA ORDER · moved to slot {target + 1} of {slots.Count}.";
    }

    /// <summary>
    /// Removes one camera source from the wall: its slots are cleared and the camera is remembered
    /// as hidden so the next refresh does not place it again. RESTORE HIDDEN brings it back.
    /// </summary>
    public bool RemoveCameraSource(string? tokenOrLabel, out string message)
    {
        var clean = (tokenOrLabel ?? "").Trim();
        var available = _sourceOrder.Count > 0 ? _sourceOrder.ToList() : BuildCameraItems();
        SourceItem? found = null;
        if (clean.Length > 0)
            found = available.FirstOrDefault(item => TokenMatches(item, clean)
                || string.Equals(item.Token, clean, StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.Source, clean, StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.Label, clean, StringComparison.OrdinalIgnoreCase)
                || (item.Entry is not null && (SamePathText(item.Entry.Path, clean)
                    || string.Equals($"CAM {item.Entry.CameraIndex + 1}", clean, StringComparison.OrdinalIgnoreCase))));
        if (found is null)
        {
            message = $"CAMERA SOURCE · {tokenOrLabel} was not found on the Camera Switch wall";
            return false;
        }
        var key = found.Entry is { Path.Length: > 0 } entry ? entry.Path.Trim() : found.Token;
        var hidden = _preferences.CameraWallHidden ??= [];
        if (key.Length > 0 && !hidden.Any(entry => string.Equals(entry, key, StringComparison.OrdinalIgnoreCase)))
            hidden.Add(key);
        var slots = Slots();
        for (var index = 0; index < slots.Count; index++)
            if (TokenMatches(found, slots[index])
                || string.Equals(slots[index], found.Token, StringComparison.OrdinalIgnoreCase))
                slots[index] = string.Empty;
        _preferences.CameraSlots = slots;
        SaveSlots();
        _cameraSignature = "\u0000";
        RefreshCameras();
        NotifyShared();
        message = $"CAMERA SOURCE · removed {found.Label} from the wall";
        return true;
    }

    /// <summary>Puts every removed camera source back on the wall and lets RefreshCameras place it again.</summary>
    public void RestoreHiddenCameras()
    {
        _preferences.CameraWallHidden = [];
        SaveSlots();
        _cameraSignature = "\u0000";
        RefreshCameras();
        NotifyShared();
        _status.Text = "CAMERA SOURCES · restored removed cameras to the wall";
    }

    static bool SamePath(MediaEntry entry, string? path) => SamePathText(entry.Path, path);

    static bool SamePathText(string? left, string? right) =>
        !string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right)
        && string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

    UIElement EmptyMultiviewCell(int slot)
    {
        var picture = new Grid { Width = 320, Height = 180, Background = Solid("#0A0A0A") };
        picture.Children.Add(new TextBlock
        {
            Text = $"{slot + 1}  ·  NO CAMERA", FontSize = 9, Foreground = Solid("#3E4C5C"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        });
        return new Border
        {
            Background = Brushes.Transparent, Margin = new Thickness(3),
            Child = new Viewbox
            {
                Stretch = Stretch.Uniform, StretchDirection = StretchDirection.Both,
                Child = new Border
                {
                    Width = 320, Height = 180, BorderBrush = Solid("#2A2A2A"),
                    BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Child = picture
                }
            }
        };
    }

    UIElement SourceTile(SourceItem item, bool compact)
    {
        if (item.Entry is null) return UnassignedSourceTile(item, compact);
        return item.Entry.IsCamera ? CameraTile(item, compact) : MediaSourceTile(item, compact);
    }

    static Border TileFrame(UIElement content, double frameWidth, double frameHeight) => new()
    {
        Width = frameWidth, Height = frameHeight, Background = Solid("#0A0A0A"),
        BorderBrush = Solid("#2A2A2A"), BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(5), ClipToBounds = true, Child = content
    };

    static Border TileStrip(string tag, string label) => new()
    {
        Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x05, 0x08, 0x0C)),
        VerticalAlignment = VerticalAlignment.Bottom, Height = 23, Padding = new Thickness(6, 0, 6, 0),
        Child = new DockPanel
        {
            Children =
            {
                new TextBlock
                {
                    Text = tag, FontSize = 9, FontWeight = FontWeights.Bold,
                    Foreground = Solid("#7C8A9C"), Margin = new Thickness(0, 0, 6, 0),
                    MaxWidth = 120, TextTrimming = TextTrimming.CharacterEllipsis
                },
                new TextBlock { Text = label, FontSize = 10, TextTrimming = TextTrimming.CharacterEllipsis }
            }
        }
    };

    Button TileButton(UIElement framed, bool compact, string toolTip)
    {
        var button = new Button
        {
            Margin = new Thickness(3), Padding = new Thickness(0), Background = Brushes.Transparent,
            BorderThickness = new Thickness(0), Cursor = System.Windows.Input.Cursors.Hand,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Content = new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.Both, Child = framed },
            ToolTip = toolTip
        };
        if (compact)
        {
            button.Width = 198;
            button.Height = 112;
            button.Margin = new Thickness(0, 0, 6, 0);
        }
        ThemeManager.SetSkipTheme(button, true);
        return button;
    }

    UIElement UnassignedSourceTile(SourceItem item, bool compact)
    {
        var frameWidth = 320d;
        var frameHeight = 180d;
        var picture = new Grid { Width = frameWidth, Height = frameHeight, Background = Solid("#0A0A0A"), ClipToBounds = true };
        picture.Children.Add(new TextBlock
        {
            Text = $"NO MEDIA ASSIGNED\n{item.Source}", FontSize = 10, Foreground = Solid("#7C8A9C"),
            TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12)
        });
        var button = TileButton(TileFrame(picture, frameWidth, frameHeight), compact,
            $"{item.Source}\nNo media or camera is assigned to this source in Feed Manager.\nClick: select source");
        button.Click += (_, _) =>
        {
            SelectSlot(item);
            _status.Text = $"SOURCE {item.Source} · no media assigned. Assign a camera or clip to it in Feed Manager.";
        };
        return button;
    }

    UIElement MediaSourceTile(SourceItem item, bool compact)
    {
        var entry = item.Entry!;
        var frameWidth = 320d;
        var frameHeight = 180d;
        var picture = new Grid { Width = frameWidth, Height = frameHeight, Background = Brushes.Black, ClipToBounds = true };
        var image = new Image { Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        if (_session?.Thumbnail(entry) is { } thumb) image.Source = thumb;
        picture.Children.Add(image);
        var badges = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(4)
        };
        var aBadge = Badge("A", "#8DEBCB");
        var bBadge = Badge("B", "#8DEBCB");
        badges.Children.Add(aBadge);
        badges.Children.Add(bBadge);
        picture.Children.Add(badges);
        picture.Children.Add(TileStrip(item.Source, entry.Label));
        var button = TileButton(TileFrame(picture, frameWidth, frameHeight), compact,
            $"{entry.Label}\nSource: {item.Source}\n{entry.KindLabel} source\nClick: load into selected fill · double-click: load and take");
        _tileStates.Add(new TileState(item, aBadge, bBadge, new Button { Visibility = Visibility.Collapsed }));
        button.Click += (_, _) => { SelectSlot(item); Load(entry, _target, item.Source); };
        button.MouseDoubleClick += (_, _) => { Load(entry, _target, item.Source); Take(_target); };
        return button;
    }

    UIElement CameraTile(SourceItem item, bool compact)
    {
        var entry = item.Entry!;
        var frameWidth = 320d;
        var frameHeight = 180d;
        var picture = new Grid { Width = frameWidth, Height = frameHeight, Background = Brushes.Black, ClipToBounds = true };
        var image = new Image { Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        picture.Children.Add(image);
        var badges = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(4)
        };
        var aBadge = Badge("A", "#8DEBCB");
        var bBadge = Badge("B", "#8DEBCB");
        badges.Children.Add(aBadge);
        badges.Children.Add(bBadge);
        picture.Children.Add(badges);
        picture.Children.Add(TileStrip($"CAM {entry.CameraIndex + 1}", entry.Label));
        var framed = TileFrame(picture, frameWidth, frameHeight);
        var button = TileButton(framed, compact,
            $"{entry.Label}\nCAM {entry.CameraIndex + 1}\nRoute: {RouteSummaryText(entry)}\nClick: load into target fill · double-click: load and take");
        var feed = CameraFeed.Get(entry.CameraIndex);
        Action<BitmapSource> handler = frame =>
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => image.Source = frame); return; }
            image.Source = frame;
        };
        feed.FrameReady += handler;
        _wallHandlers.Add((feed, handler));
        try { feed.Start(); } catch { }
        if (feed.LastFrame is { } last) image.Source = last;
        var routeButton = new Button
        {
            Content = "⚙", FontSize = compact ? 8 : 9, Padding = new Thickness(0),
            Width = compact ? 18 : 20, Height = compact ? 16 : 18, MinHeight = 0, MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(compact ? 4 : 6), Background = Solid("#E6050505"),
            BorderBrush = Solid("#3E3E3E"), BorderThickness = new Thickness(1),
            Foreground = Solid("#B8C4D4"), ToolTip = $"Routing · {RouteSummaryText(entry)}"
        };
        ThemeManager.SetSkipTheme(routeButton, true);
        routeButton.Click += (_, e) => { e.Handled = true; EditRoute(entry); };
        _tileStates.Add(new TileState(item, aBadge, bBadge, routeButton));
        button.Click += (_, _) => { SelectSlot(item); Load(entry, _target, item.Source); };
        button.MouseDoubleClick += (_, _) => { Load(entry, _target, item.Source); Take(_target); };
        var removeButton = new Button
        {
            Content = "×", FontSize = compact ? 10 : 11, Padding = new Thickness(0),
            Width = compact ? 18 : 20, Height = compact ? 16 : 18, MinHeight = 0, MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(compact ? 4 : 6), Background = Solid("#E6050505"),
            BorderBrush = Solid("#3E3E3E"), BorderThickness = new Thickness(1),
            Foreground = Solid("#FF9B9B"), ToolTip = $"Remove {entry.Label} from the Camera Switch wall"
        };
        ThemeManager.SetSkipTheme(removeButton, true);
        removeButton.Click += (_, e) =>
        {
            e.Handled = true;
            if (RemoveCameraSource(item.Token, out var message)) _status.Text = message;
        };
        // The routing and remove buttons are siblings of the tile button, not its children: a
        // nested button would also fire the tile's click and load the camera.
        var cell = new Grid();
        cell.Children.Add(button);
        cell.Children.Add(routeButton);
        cell.Children.Add(removeButton);
        return cell;
    }

    static Border Badge(string text, string color) => new()
    {
        Background = Solid("#CC0A0A0A"), BorderBrush = Solid(color), BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(3), Padding = new Thickness(5, 1, 5, 1), Margin = new Thickness(3, 0, 0, 0),
        Visibility = Visibility.Collapsed,
        Child = new TextBlock { Text = text, FontSize = 9, FontWeight = FontWeights.Bold, Foreground = Solid(color) }
    };

    void Load(MediaEntry entry, int fill, string? source = null)
    {
        fill = Math.Clamp(fill, 0, FillCount - 1);
        DetachFill(fill);
        _entries[fill] = entry;
        _fillSources[fill] = string.IsNullOrWhiteSpace(source) ? CameraDestination(entry) : MediaLibrary.NormalizeSource(source);
        if (entry.IsCamera)
        {
            var feed = CameraFeed.Get(entry.CameraIndex);
            try { feed.Start(); } catch { }
            _fillStates[fill].Text = $"{entry.Label} · CAMERA · loaded";
            _fillStates[fill].Foreground = Solid("#8DEBCB");
            _fillFeeds[fill] = AttachFill(fill, _fillImages[fill], feed);
            _fillImages[fill].Source = feed.LastFrame;
            CameraSwitchBus.Shared.SetFill(fill, $"{entry.Label} · CAMERA", feed.LastFrame);
        }
        else
        {
            _fillStates[fill].Text = $"{entry.Label} · {entry.KindLabel} · loaded";
            _fillStates[fill].Foreground = Solid("#8DEBCB");
            _fillFeeds[fill] = default;
            var thumb = _session?.Thumbnail(entry);
            _fillImages[fill].Source = thumb;
            CameraSwitchBus.Shared.SetFill(fill, $"{entry.Label} · {entry.KindLabel}", thumb);
        }
        RefreshTileBadges();
        RefreshRouteSummary();
        RefreshOutputTags();
        NotifyShared();
        var destination = EffectiveDestination(fill, entry) ?? "Camera";
        _status.Text = $"FILL {FillLetter(fill)} · loaded {(entry.IsCamera ? "camera" : "item")} {entry.Label} · TAKE destination {destination} · press TAKE or double-click the tile.";
    }

    (CameraFeed Feed, Action<BitmapSource> Handler) AttachFill(int fill, Image image, CameraFeed feed)
    {
        Action<BitmapSource> handler = frame =>
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => { image.Source = frame; CameraSwitchBus.Shared.SetFillPicture(fill, frame); }); return; }
            image.Source = frame;
            CameraSwitchBus.Shared.SetFillPicture(fill, frame);
        };
        feed.FrameReady += handler;
        return (feed, handler);
    }

    void DetachFill(int fill)
    {
        if (fill < 0 || fill >= FillCount) return;
        var current = _fillFeeds[fill];
        if (current.Handler is { } handler) current.Feed?.FrameReady -= handler;
        _fillFeeds[fill] = default;
    }

    void Take(int fill, bool cut = false)
    {
        fill = Math.Clamp(fill, 0, FillCount - 1);
        var entry = _entries[fill];
        if (entry is null)
        {
            _status.Text = $"FILL {FillLetter(fill)} has no source loaded.";
            return;
        }
        // A new take replaces any overlay still running from the previous one (a Cut must clear
        // an earlier transition clip or video, not let it linger over the new source).
        ClearCameraTransition();
        var route = entry.IsCamera ? RouteFor(entry) : null;
        // Every fill goes straight to the destination chosen in its picker: a Feed Manager feed
        // (regular feed name or master channel), GLOBAL or a source name. No Default indirection.
        var destination = ResolveOutputSource(EffectiveDestination(fill, entry));
        if (destination.Length == 0)
        {
            _status.Text = $"FILL {FillLetter(fill)} has no destination chosen. Pick a source or feed in the fill's destination picker.";
            return;
        }
        var routed = entry with { Tag = destination };
        // A camera take wins over a replay, on air or waiting in the preview: the replay is cleared
        // before the camera is cued, so the programme is the live source at the live edge again.
        _session?.LeaveReplay();
        var chosen = cut ? null : _transitionBox.SelectedItem as CameraTransition;
        _session?.Play(Arrival(routed, chosen), destination);
        if (entry.IsCamera) RouteTake(entry, route);
        _onAirFill = fill;
        _onAir.Text = $"ON AIR · FILL {FillLetter(fill)} · {entry.Label} · destination {destination}";
        var frame = entry.IsCamera ? _fillFeeds[fill].Feed?.LastFrame : _fillImages[fill].Source;
        LiveClipsBus.Shared.SetLive($"{entry.Label} · {(entry.IsCamera ? "LIVE CAMERA" : entry.KindLabel)}", frame);
        if (chosen?.Clip is { IsEmpty: false } clip) PlayCameraTransition(clip);
        else if (chosen?.Video is { } video) PlayCameraTransition(video);
        _status.Text = $"{(cut ? "CUT" : "TAKEN")} · {(entry.IsCamera ? "camera" : "item")} {entry.Label} is live in fill {FillLetter(fill)} · destination {destination}"
            + (chosen is { } pick ? $" · {pick.Label}" : "")
            + (entry.IsCamera ? $" · {RouteSummaryText(entry)}." : "");
        RefreshFillChrome();
        RefreshRouteSummary();
        RefreshOutputTags();
    }

    /// <summary>
    /// The camera entry carrying this take's hand-over, so the programme surface animates the cut
    /// with the transition picked here. A plain Dissolve used to do nothing because only clip
    /// overlays were played. "Camera's own switch" keeps whatever the camera stores.
    /// </summary>
    MediaEntry Arrival(MediaEntry entry, CameraTransition? choice)
    {
        // A cut is a hard cut: no lingering switch video from an earlier cue or the camera.
        if (choice is null)
            return entry with
            {
                Transition = "Cut", TransitionSeconds = 0, SwitchVideoPath = null,
                SwitchVideoStartSeconds = 0, SwitchVideoCutSeconds = 0, SwitchVideoChromaKeys = []
            };
        if (string.Equals(choice.Label, OwnSwitch, StringComparison.Ordinal)) return entry;
        var seconds = choice.Clip is { IsEmpty: false } clip
            ? (clip.TotalSeconds > 0 ? clip.TotalSeconds : 0.5)
            : choice.Video is { } video
                ? (video.LengthSeconds > video.MarkInSeconds ? video.LengthSeconds - video.MarkInSeconds
                    : video.CutSeconds > 0 ? video.CutSeconds : 0.5)
                : MediaLibrary.DefaultTransitionSeconds;
        var name = choice.Kind switch
        {
            LayoutTransition.Cut => "Cut",
            LayoutTransition.SlideLeft or LayoutTransition.SlideRight or LayoutTransition.SlideUp or LayoutTransition.SlideDown => "Slide",
            LayoutTransition.Zoom => "Zoom",
            LayoutTransition.CrossFade => "CrossFade",
            LayoutTransition.DoorOpen => "DoorOpen",
            LayoutTransition.DoorClose => "DoorClose",
            LayoutTransition.Flip => "Flip",
            LayoutTransition.Wipe => "Wipe",
            _ => "Fade"
        };
        // A video hand-over travels on the cue so the audience surfaces play it too, not only the
        // local overlay in this window. Any other choice clears a switch video left on the entry.
        var switchVideo = choice.Video;
        return entry with
        {
            Transition = MediaLibrary.NormalizeTransition(name),
            TransitionSeconds = MediaLibrary.NormalizeTransitionSeconds(seconds),
            SwitchVideoPath = switchVideo?.Path,
            SwitchVideoStartSeconds = switchVideo?.MarkInSeconds ?? 0,
            SwitchVideoCutSeconds = switchVideo is null ? 0 : Math.Clamp(switchVideo.CutSeconds, 0, 30),
            SwitchVideoChromaKeys = switchVideo?.EffectiveKeys().Select(key => key.Copy()).ToList() ?? []
        };
    }

    /// <summary>
    /// The hand-over list: a plain cut and dissolve, then every clip the Transition Builder saved
    /// and every clip a layout owns. A video hand-over is named as one, so an operator knows the
    /// take carries a picture rather than only motion.
    /// </summary>
    void CatalogChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(CatalogChanged); return; }
        RefreshCameraTransitions();
        RefreshCameras();
        RefreshRouteSummary();
        RefreshOutputTags();
    }

    void VenueChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(VenueChanged); return; }
        RefreshRouteSummary();
    }

    void SharedPreviewChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(SharedPreviewChanged); return; }
        if (PreviewSync.LastChange == PreviewChange.Live) return;
        RefreshCameras();
        RefreshRouteSummary();
        RefreshOutputTags();
        if (CameraRouting.HasAny)
        {
            var camera = CameraRouting.Active.Values.FirstOrDefault();
            var found = Array.FindIndex(_entries, entry => entry is { IsCamera: true } && entry.CameraIndex == camera);
            if (found >= 0) _onAirFill = found;
            _onAir.Text = $"ON AIR · CAMERA {camera + 1} · live from another surface";
        }
        else if (_onAirFill >= 0 && _playback?.IsCamera != true)
        {
            _onAirFill = -1;
            _onAir.Text = "PROGRAMME · layout";
        }
        RefreshFillChrome();
    }

    void RefreshCameraTransitions()
    {
        var options = new List<CameraTransition>
        {
            new(OwnSwitch, LayoutTransition.Cut),
            new("Cut", LayoutTransition.Cut),
            new("Dissolve", LayoutTransition.Fade),
            new("Zoom", LayoutTransition.Zoom),
            new("Cross fade", LayoutTransition.CrossFade),
            new("Door opening", LayoutTransition.DoorOpen),
            new("Door closing", LayoutTransition.DoorClose),
            new("Flip", LayoutTransition.Flip),
            new("Wipe", LayoutTransition.Wipe)
        };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (_catalog is not null)
        {
            foreach (var clip in _catalog.Transitions.Where(clip => clip is not null && !clip.IsEmpty))
            {
                if (!seen.Add(clip.Id)) continue;
                options.Add(new CameraTransition($"Custom · {clip.Name}",
                    LayoutTransition.Fade, clip));
            }
            foreach (var layout in _catalog.Displays.SelectMany(display => display.Layouts))
            {
                if (layout.TransitionClip is not { Kind: MotionKind.Transition } clip || clip.IsEmpty) continue;
                if (!seen.Add(clip.Id)) continue;
                options.Add(new CameraTransition($"Layout · {layout.Name}",
                    LayoutTransition.Fade, clip));
            }
            foreach (var video in _catalog.VideoTransitions.Concat(_catalog.VideoAnimations))
            {
                if (video is null || string.IsNullOrWhiteSpace(video.Path)) continue;
                if (!seen.Add($"video:{video.Id}")) continue;
                var kind = _catalog.VideoAnimations.Any(item => string.Equals(item.Id, video.Id, StringComparison.OrdinalIgnoreCase))
                    ? "Video animation" : "Video";
                var attachment = VideoTransitionWindow.AttachmentLabel(video, _catalog);
                options.Add(new CameraTransition(
                    $"{kind} · {video.Name} · {attachment}",
                    LayoutTransition.Fade, null, video));
            }
        }
        var selected = _transitionBox.SelectedItem as CameraTransition;
        _transitionBox.ItemsSource = options;
        _transitionBox.SelectedItem = options.FirstOrDefault(option => option.Label == selected?.Label) ?? options[0];
    }

    /// <summary>
    /// Plays a transition over the cut: its text, logo and shape pieces are drawn in their authored
    /// places and its whole-graphic keys move the overlay, then everything is cleared. The camera
    /// underneath is already live, so the hand-over never hides the picture.
    /// </summary>
    void PlayCameraTransition(MotionClip clip)
    {
        if (Content is not Grid root) return;
        ClearCameraTransition();
        const double width = 1280;
        const double height = 720;
        var canvas = new Canvas { Width = width, Height = height, IsHitTestVisible = false };
        foreach (var piece in clip.Pieces)
            if (piece.TriggerAmount == 0)
                canvas.Children.Add(ScorebugRender.CreateMotionPieceHost(piece, null, _catalog));
        var layer = new Grid { IsHitTestVisible = false };
        layer.Children.Add(new Viewbox
        {
            Child = canvas, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.Both,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        });
        Panel.SetZIndex(layer, 9999);
        root.Children.Add(layer);
        _fxLayer = layer;
        MotionPlayback.PlayClip(canvas, clip, 1, ambient: false);
        // A cut has no length of its own; the clip's own length is how long its picture is up.
        var seconds = Math.Clamp(clip.TotalSeconds > 0 ? clip.TotalSeconds : 0.5, 0.15, 10);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        _fxTimer = timer;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (ReferenceEquals(_fxTimer, timer)) ClearCameraTransition();
        };
        timer.Start();
    }

    /// <summary>
    /// Plays a video hand-over made from a media clip over the camera cut: the file starts on the
    /// operator's mark in, its chroma keys paint the backdrop out and its own length clears it.
    /// </summary>
    void PlayCameraTransition(VideoTransition video)
    {
        if (Content is not Grid root || !System.IO.File.Exists(video.Path)) return;
        ClearCameraTransition();
        var element = new MediaElement
        {
            LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Manual,
            ScrubbingEnabled = true, IsMuted = true, Stretch = Stretch.UniformToFill,
            Width = 1280, Height = 720
        };
        var keyed = ChromaKeyStack.Wrap(element, video.EffectiveKeys());
        var layer = new Grid { IsHitTestVisible = false };
        layer.Children.Add(new Viewbox
        {
            Child = keyed, Stretch = Stretch.UniformToFill, StretchDirection = StretchDirection.Both,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        });
        Panel.SetZIndex(layer, 9999);
        root.Children.Add(layer);
        _fxLayer = layer;
        _fxElement = element;
        var start = TimeSpan.FromSeconds(Math.Clamp(video.MarkInSeconds, 0, 3600));
        element.MediaOpened += (_, _) =>
        {
            try { element.Position = start; element.Play(); } catch { }
        };
        element.MediaEnded += (_, _) => ClearCameraTransition();
        element.MediaFailed += (_, _) => ClearCameraTransition();
        try { element.Source = new Uri(video.Path); } catch { ClearCameraTransition(); return; }
        var seconds = video.LengthSeconds > video.MarkInSeconds
            ? video.LengthSeconds - video.MarkInSeconds
            : 5;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Clamp(seconds + 0.4, 0.5, 60)) };
        _fxTimer = timer;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (ReferenceEquals(_fxTimer, timer)) ClearCameraTransition();
        };
        timer.Start();
    }

    void ClearCameraTransition()
    {
        _fxTimer?.Stop();
        _fxTimer = null;
        if (_fxElement is { } element)
        {
            _fxElement = null;
            try { element.Stop(); element.Close(); element.Source = null; } catch { }
        }
        if (_fxLayer is null) return;
        MotionPlayback.Stop(_fxLayer);
        (Content as Grid)?.Children.Remove(_fxLayer);
        _fxLayer = null;
    }

    static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < count; index++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    void Clear(int fill)
    {
        fill = Math.Clamp(fill, 0, FillCount - 1);
        var previous = _entries[fill];
        if (_onAirFill == fill && previous is not null)
        {
            ClearCameraTransition();
            _session?.StopCue(previous);
        }
        DetachFill(fill);
        _entries[fill] = null;
        _fillSources[fill] = null;
        _fillStates[fill].Text = "No camera loaded";
        _fillStates[fill].Foreground = Solid("#8DEBCB");
        _fillImages[fill].Source = null;
        CameraSwitchBus.Shared.SetFill(fill, "", null);
        if (_onAirFill == fill)
        {
            _onAirFill = -1;
            CameraRouting.Clear();
            _onAir.Text = "PROGRAMME · layout";
        }
        RefreshTileBadges();
        RefreshFillChrome();
        RefreshRouteSummary();
        RefreshOutputTags();
        NotifyShared();
        _status.Text = $"FILL {FillLetter(fill)} cleared.";
    }

    void RefreshTileBadges()
    {
        var pageA = _fillPage * FillsPerPage;
        var pageB = pageA + 1;
        foreach (var tile in _tileStates)
        {
            var onA = TileOnFill(tile.Item, pageA);
            var onB = TileOnFill(tile.Item, pageB);
            tile.ABadge.Visibility = onA ? Visibility.Visible : Visibility.Collapsed;
            tile.BBadge.Visibility = onB ? Visibility.Visible : Visibility.Collapsed;
            tile.ABadge.Background = onA && _onAirFill == pageA ? Solid("#E6FF9B9B") : Solid("#CC0A0A0A");
            tile.BBadge.Background = onB && _onAirFill == pageB ? Solid("#E6FF9B9B") : Solid("#CC0A0A0A");
            if (tile.ABadge.Child is TextBlock aText) aText.Text = FillLetter(pageA);
            if (tile.BBadge.Child is TextBlock bText) bText.Text = FillLetter(pageB);
        }
    }

    bool TileOnFill(SourceItem tile, int fill)
    {
        var entry = _entries[fill];
        if (entry is null) return false;
        // Cameras share the "Camera" source tag, so match a camera tile by its camera path/index.
        if (tile.Entry is not null) return SameCamera(tile.Entry, entry);
        var source = _fillSources[fill];
        return !string.IsNullOrWhiteSpace(source)
            && string.Equals(tile.Source, source, StringComparison.OrdinalIgnoreCase);
    }

    CameraRoute? RouteFor(MediaEntry entry) =>
        entry.IsCamera
            ? _preferences.CameraRoutes.FirstOrDefault(route => route.CameraIndex == entry.CameraIndex)
            : null;

    void SelectSlot(SourceItem item)
    {
        var index = Slots().FindIndex(token => TokenMatches(item, token));
        if (index >= 0) _selectedSlot = index;
    }

    string RouteSummaryText(MediaEntry entry)
    {
        if (!entry.IsCamera) return "media item · TAKE destination uses the fill's destination picker";
        var route = RouteFor(entry) ?? new CameraRoute { CameraIndex = entry.CameraIndex };
        return route.Summary(_catalog?.Displays.Count ?? 0, _venue?.State.Channels.Count ?? 0, _preferences.ProgrammeRoute)
            .Replace("own tag", "own source", StringComparison.OrdinalIgnoreCase)
            .Replace("tags ", "sources ", StringComparison.OrdinalIgnoreCase);
    }

    void RefreshRouteSummary()
    {
        var entry = _entries[_target];
        _routeLabel.Text = entry is null ? "No camera in this fill"
            : entry.IsCamera ? $"{entry.Label} · CAM {entry.CameraIndex + 1}" : $"{entry.Label} · {entry.KindLabel}";
        _routeSummary.Text = entry is null
            ? "Load a camera, then choose its destination feed or source. Routing can also send it to displays and channels."
            : $"{RouteSummaryText(entry)} · TAKE destination {EffectiveDestination(_target, entry) ?? "not chosen"}";
    }

    void EditRouteForTarget()
    {
        var entry = _entries[_target];
        if (entry is null)
        {
            _status.Text = "Load a camera into the target fill before routing it.";
            return;
        }
        EditRoute(entry);
    }

    void EditRoute(MediaEntry entry)
    {
        if (!entry.IsCamera)
        {
            _status.Text = $"ROUTING · {entry.Label} is a media item; camera routing applies to cameras.";
            return;
        }
        var draft = RouteFor(entry)?.Copy() ?? new CameraRoute { CameraIndex = entry.CameraIndex };
        var dialog = new CameraRouteWindow(entry, draft, _catalog?.Displays.ToList() ?? [],
            _venue?.State.Channels.ToList() ?? [], _preferences.ProgrammeRoute) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result is not { } saved) return;
        _preferences.CameraRoutes.RemoveAll(route => route.CameraIndex == entry.CameraIndex);
        if (saved.IsConfigured) _preferences.CameraRoutes.Add(saved);
        try { PreferencesStore.Save(_preferences); } catch { }
        RefreshRouteSummary();
        RefreshOutputTags();
        foreach (var tile in _tileStates)
            if (tile.Item.Entry is { } tileEntry)
                tile.RouteButton.ToolTip = $"Routing · {RouteSummaryText(tileEntry)}";
        _status.Text = saved.IsConfigured
            ? $"ROUTING · {entry.Label} · {RouteSummaryText(entry)}"
            : $"ROUTING CLEARED · {entry.Label} keeps its own source";
    }

    void EditProgrammeRoute()
    {
        var dialog = new ProgrammeRouteWindow(_preferences.ProgrammeRoute.Copy(),
            _catalog?.Displays.ToList() ?? [], _venue?.State.Channels.ToList() ?? []) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result is not { } saved) return;
        _preferences.ProgrammeRoute = saved;
        try { PreferencesStore.Save(_preferences); } catch { }
        RefreshRouteSummary();
        foreach (var tile in _tileStates)
            if (tile.Item.Entry is { } tileEntry)
                tile.RouteButton.ToolTip = $"Routing · {RouteSummaryText(tileEntry)}";
        _status.Text = $"PROGRAMME ROUTING · {saved.Summary(_catalog?.Displays.Count ?? 0, _venue?.State.Channels.Count ?? 0)}";
    }

    /// <summary>Applies a camera's route when it is taken: display overlays and channel cameras.</summary>
    void RouteTake(MediaEntry entry, CameraRoute? route)
    {
        if (!entry.IsCamera) return;
        // A camera with no saved route is the pure default: programme displays and channels, and
        // its own library tag.
        route ??= new CameraRoute { CameraIndex = entry.CameraIndex };
        var programme = _preferences.ProgrammeRoute;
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

    static bool SameCamera(MediaEntry left, MediaEntry right) =>
        left.CameraIndex == right.CameraIndex
        || string.Equals(left.Path, right.Path, StringComparison.OrdinalIgnoreCase);

    void RefreshFillChrome()
    {
        for (var fill = 0; fill < FillCount; fill++)
        {
            _fillCards[fill].BorderBrush = _onAirFill == fill ? Solid("#FF9B9B")
                : _target == fill ? Solid("#8DEBCB") : Solid("#2A2A2A");
            _targetBorders[fill].Visibility = _target == fill ? Visibility.Visible : Visibility.Collapsed;
            var entry = _entries[fill];
            _fillStates[fill].Text = entry is null ? "No camera loaded"
                : _onAirFill == fill ? $"{entry.Label} · ON AIR" : $"{entry.Label} · {(entry.IsCamera ? "CAMERA" : entry.KindLabel)} · preview";
            _fillStates[fill].Foreground = _onAirFill == fill ? Solid("#FF9B9B") : Solid("#8DEBCB");
            _takeButtons[fill].Content = _onAirFill == fill ? $"ON AIR · {FillLetter(fill)}" : $"TAKE {FillLetter(fill)}";
        }
    }

    static string SharedStatePath => AppPaths.Combine("camera-switch.json");

    /// <summary>This window's own shared fill values as JSON.</summary>
    public string CaptureSharedWindowJson() => JsonSerializer.Serialize(new CameraSwitchSharedState
    {
        Target = _target,
        FillPage = _fillPage,
        PageCount = _fillPageCount,
        Entries = Enumerable.Range(0, FillCount).Select(fill => _entries[fill]?.Path ?? "").ToList(),
        Labels = Enumerable.Range(0, FillCount).Select(fill => _entries[fill]?.Label ?? "").ToList()
    });

    public static string CaptureSharedJson()
    {
        var open = Application.Current?.Windows.OfType<CameraSwitchWindow>().FirstOrDefault(window => window.IsLoaded)
            ?? Application.Current?.Windows.OfType<CameraSwitchWindow>().FirstOrDefault();
        if (open is not null) return open.CaptureSharedWindowJson();
        try { return File.Exists(SharedStatePath) ? File.ReadAllText(SharedStatePath) : ""; }
        catch { return ""; }
    }

    /// <summary>Applies shared Camera Switch values to every open window and saves them for the next one.</summary>
    public static bool ApplySharedJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        CameraSwitchSharedState? state;
        try { state = JsonSerializer.Deserialize<CameraSwitchSharedState>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }); }
        catch { return false; }
        if (state is null) return false;
        foreach (var window in Application.Current?.Windows.OfType<CameraSwitchWindow>().ToArray() ?? [])
            window.ApplySharedState(state);
        return WriteSharedState(json);
    }

    void ApplySavedSharedState()
    {
        try
        {
            if (!File.Exists(SharedStatePath)) return;
            var state = JsonSerializer.Deserialize<CameraSwitchSharedState>(File.ReadAllText(SharedStatePath),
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
            var folder = Path.GetDirectoryName(SharedStatePath);
            if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
            var temp = SharedStatePath + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, SharedStatePath, true);
            return true;
        }
        catch { return false; }
    }

    MediaEntry? ResolveSharedEntry(string path, string label)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var fromLibrary = _session?.Library.FirstOrDefault(entry => !entry.IsMicrophone && !entry.IsSpeaker
            && SamePathText(entry.Path, path));
        if (fromLibrary is not null) return fromLibrary;
        var fromOrder = _sourceOrder.Select(item => item.Entry).FirstOrDefault(entry =>
            entry is not null && SamePathText(entry.Path, path));
        if (fromOrder is not null) return fromOrder;
        if (path.StartsWith("camera:", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(path[7..], out var cameraIndex))
            return new MediaEntry(path, "Camera", Name: string.IsNullOrWhiteSpace(label) ? CameraFeed.CameraName(cameraIndex) : label,
                CameraDevice: cameraIndex);
        return null;
    }

    void ApplySharedState(CameraSwitchSharedState state)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => ApplySharedState(state))); return; }
        if (_applyingShared) return;
        _applyingShared = true;
        try
        {
            _fillPageCount = state.PageCount > 0 ? Math.Clamp(state.PageCount, 1, MaxPages) : 1;
            if (state.PageCount <= 0 && state.FillPage > 0) _fillPageCount = Math.Min(MaxPages, state.FillPage + 1);
            var page = Math.Clamp(state.FillPage, 0, _fillPageCount - 1);
            ShowFillPage(page, false);
            for (var fill = 0; fill < FillCount; fill++)
            {
                var path = fill < state.Entries.Count ? state.Entries[fill] ?? "" : "";
                var label = fill < state.Labels.Count ? state.Labels[fill] ?? "" : "";
                var currentPath = _entries[fill]?.Path ?? "";
                if (string.Equals(currentPath, path, StringComparison.OrdinalIgnoreCase)) continue;
                if (path.Length == 0)
                {
                    if (_entries[fill] is not null) Clear(fill);
                    continue;
                }
                var entry = ResolveSharedEntry(path, label);
                if (entry is not null) Load(entry, fill);
            }
            var target = Math.Clamp(state.Target, 0, _fillPageCount * FillsPerPage - 1);
            SelectTarget(target / FillsPerPage == _fillPage ? target : page * FillsPerPage);
            RefreshTileBadges();
            RefreshFillChrome();
            RefreshRouteSummary();
            RefreshOutputTags();
        }
        finally { _applyingShared = false; }
    }

    /// <summary>
    /// Loads a camera into a Camera Switch fill for the production switcher. The target is a camera
    /// number/name/label; the fill is A..L or 1..12 (empty uses the current target). Returns false
    /// when no camera or fill matches.
    /// </summary>
    public bool AssignCamera(string cameraTarget, string fillTarget = "")
    {
        var clean = (cameraTarget ?? "").Trim();
        var sources = _sourceOrder.Where(item => item.Entry is not null).ToList();
        if (sources.Count == 0 && _session is not null)
            sources = _session.Library.Where(entry => entry.IsCamera).OrderBy(entry => entry.CameraIndex)
                .Select(entry => new SourceItem(CameraDestination(entry), entry.Path, entry)).ToList();
        if (sources.Count == 0) return false;
        SourceItem? picked = null;
        if (clean.Length == 0)
        {
            picked = sources.FirstOrDefault(item => item.Entry is not null && _entries[_target] is { } current
                && SamePathText(item.Entry.Path, current.Path)) ?? sources[0];
        }
        else
        {
            picked = sources.FirstOrDefault(item =>
                string.Equals(item.Token, clean, StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.Source, clean, StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.Token, $"source:{MediaLibrary.NormalizeSource(clean)}", StringComparison.OrdinalIgnoreCase)
                || (item.Entry is not null && (string.Equals(item.Entry.Label, clean, StringComparison.OrdinalIgnoreCase)
                    || SamePathText(item.Entry.Path, clean)
                    || string.Equals($"CAM {item.Entry.CameraIndex + 1}", clean, StringComparison.OrdinalIgnoreCase))));
            if (picked is null)
            {
                var cameras = sources.Where(item => item.IsCamera).ToList();
                var first = clean.Split([' ', '·', '.', ':'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? clean;
                if (int.TryParse(first, out var number))
                {
                    if (number >= 1 && number <= cameras.Count) picked = cameras[number - 1];
                    picked ??= cameras.FirstOrDefault(item => item.Entry!.CameraIndex == Math.Max(0, number - 1));
                }
                picked ??= sources.FirstOrDefault(item => item.Entry is not null
                    && (item.Entry.Label.Contains(clean, StringComparison.OrdinalIgnoreCase)
                        || clean.Contains(item.Entry.Label, StringComparison.OrdinalIgnoreCase)));
            }
        }
        if (picked is null || picked.Entry is not { } entry) return false;
        var fill = _target;
        var fillText = (fillTarget ?? "").Trim();
        if (fillText.Length > 0)
        {
            if (fillText.Length == 1 && char.IsLetter(fillText[0])) fill = char.ToUpperInvariant(fillText[0]) - 'A';
            else if (int.TryParse(fillText, out var slot) && slot >= 1 && slot <= FillCount) fill = slot - 1;
            else return false;
            if (fill < 0 || fill >= FillCount) return false;
        }
        SelectTarget(fill);
        Load(entry, fill, picked.Source);
        return true;
    }

    void SessionChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(SessionChanged); return; }
        if (_onAirFill < 0) return;
        var entry = _entries[_onAirFill];
        var stillOnAir = entry is not null
            && (entry.IsCamera
                ? _playback?.IsCamera == true
                : _playback?.NowPlaying is { } playing && SamePathText(playing.Path, entry.Path));
        if (stillOnAir) return;
        _onAirFill = -1;
        CameraRouting.Clear();
        _onAir.Text = "PROGRAMME · no source on air";
        RefreshFillChrome();
    }

    /// <summary>Updates only the timecode lines, and only when a line's text changed.</summary>
    void UpdateTimecodes()
    {
        var now = VenueControlRuntime.TimecodeFor();
        if (!string.Equals(_topTimecode.Text, now, StringComparison.Ordinal)) _topTimecode.Text = now;
        for (var fill = 0; fill < FillCount; fill++)
        {
            if (!string.Equals(_fillTimecodes[fill].Text, now, StringComparison.Ordinal)) _fillTimecodes[fill].Text = now;
            if (!string.Equals(_fillTagTimecodes[fill].Text, now, StringComparison.Ordinal)) _fillTagTimecodes[fill].Text = now;
        }
    }

    void Shutdown()
    {
        _timecodeWatch.Stop();
        ClearCameraTransition();
        try { WriteSharedState(CaptureSharedWindowJson()); } catch { }
        NotifyShared();
        CameraSwitchBus.Shared.Clear();
        // Only a take made in this window belongs to this window. Closing it must not clear a
        // camera that another Work Together machine put on air.
        if (_onAirFill >= 0) CameraRouting.Clear();
        _session?.StateChanged -= SessionChanged;
        PreviewSync.Changed -= SharedPreviewChanged;
        if (_catalog is not null) _catalog.Changed -= CatalogChanged;
        if (_venue is not null) _venue.Saved -= VenueChanged;
        foreach (var (feed, handler) in _wallHandlers) feed.FrameReady -= handler;
        _wallHandlers.Clear();
        for (var fill = 0; fill < FillCount; fill++) DetachFill(fill);
    }

    static TextBlock Section(string text) => new()
    {
        Text = text, FontSize = 9, FontWeight = FontWeights.Bold, Foreground = Solid("#7C8A9C"),
        Margin = new Thickness(0, 0, 0, 4)
    };
}
