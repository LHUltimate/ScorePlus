using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

public partial class LiveSwitchWindow : Window
{
    static readonly List<LiveSwitchWindow> OpenWindows = [];

    /// <summary>Extra window state Work Together shares beyond the preview section.</summary>
    public sealed class LiveSwitchSharedState
    {
        public int MultiviewPage { get; set; }
        public string Transition { get; set; } = "";
        public double TransitionSeconds { get; set; } = 0.5;
    }

    readonly ScorebugCatalog _catalog;
    readonly GameEngine _engine;
    readonly VenueStore _venue;
    readonly MediaSession? _session;
    readonly ReplayBoothController? _booth;
    readonly MediaPlayback? _playback;
    readonly AutomationRuntime? _automation;
    readonly BroadcastHeadend _headend = BroadcastHeadend.Shared;
    readonly DispatcherTimer _colorWatch = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer _visionWatch = new() { Interval = TimeSpan.FromMilliseconds(500) };
    // The timecode line under each layout tag follows the frame at 50 ms and only touches the
    // text block whose value changed, so a rolling replay stays smooth.
    readonly DispatcherTimer _timecodeWatch = new() { Interval = TimeSpan.FromMilliseconds(50) };
    readonly List<TextBlock> _tileTimecodes = [];
    // The program and preview monitors are built once per display and kept. Recreating them on
    // every click disposed each video and HTML surface and drew the new layout statically, which is
    // why a take never animated here and why selecting a layout took about a second.
    ScorebugCanvasView? _programView;
    ScorebugCanvasView? _previewView;
    ScorebugLayout? _programLayout;
    ScorebugLayout? _previewLayout;
    string _viewsDisplayId = "";
    // A thumbnail is a full render. Cached per layout signature, so paging the multiview or
    // re-taking a layout does not re-render every source each time.
    readonly Dictionary<string, ImageSource> _thumbnails = new(StringComparer.Ordinal);
    bool _refreshing;
    bool _refreshQueued;
    bool _captureAfterRefresh;
    bool _closed;
    int _previewIndex;
    int _multiviewPage;
    string? _displayId;
    // True once the operator picked a display in the SWITCH card. The local choice then stays put
    // across refreshes and shared preview updates from another window or machine; only the operator
    // changes it again.
    bool _displayPinned;
    string _colorSignature = "";
    bool _refreshingProfile;
    TextBlock? _broadcastStats;
    TextBlock? _profileSummary;
    TextBlock? _fillUrlText;
    TextBlock? _keyUrlText;
    TextBlock? _streamUrlText;
    ComboBox? _profileDisplayBox;
    ComboBox? _profileStandardBox;
    TextBox? _safeActionInput;
    TextBox? _safeTitleInput;
    CheckBox? _fillKeyCheck;
    CheckBox? _lowerThirdCheck;
    CheckBox? _tickerCheck;
    Slider? _masterSlider;
    ProgressBar? _masterMeter;
    TextBlock? _masterMeterText;
    LiveBookWindow? _liveBookWindow;
    CameraSwitchWindow? _cameraSwitchWindow;
    ReplaySwitchWindow? _replaySwitchWindow;
    GraphicsOutputWindow? _graphicsWindow;

    sealed record DisplayChoice(string Id, string Label) { public override string ToString() => Label; }
    sealed record TransitionChoice(LayoutTransition Kind, string Label, MotionClip? Clip = null, VideoTransition? Video = null)
    {
        public override string ToString() => Label;
    }
    sealed record LayoutPick(string Id, string Label) { public override string ToString() => Label; }
    sealed record StandardPick(string Key, string Label) { public override string ToString() => Label; }
    sealed record DisplayPick(string Id, string Label) { public override string ToString() => Label; }

    static readonly TransitionChoice[] Transitions =
    [
        new(LayoutTransition.Cut, "Cut"),
        new(LayoutTransition.Fade, "Dissolve"),
        new(LayoutTransition.SlideLeft, "Slide left"),
        new(LayoutTransition.SlideRight, "Slide right"),
        new(LayoutTransition.SlideUp, "Slide up"),
        new(LayoutTransition.SlideDown, "Slide down"),
        new(LayoutTransition.Zoom, "Zoom"),
        new(LayoutTransition.Move, "Move items")
    ];

    static readonly (string Background, string Border, string Foreground)[] TileColors =
    [
        ("#1D3C50", "#3D8FB8", "#BFE7FA"), ("#2C2440", "#8A6BC8", "#D9C9FF"),
        ("#163C32", "#38D7A3", "#9BF2D7"), ("#3F2E18", "#D9A441", "#FFE0A3"),
        ("#3C1B28", "#D45C86", "#FFC1D4"), ("#23313F", "#6E8BA5", "#D2E1EE")
    ];

    static readonly (string Name, string Hex)[] LayoutColorChoices =
    [
        ("Red", "#B52B32"), ("Blue", "#2467B3"), ("Purple", "#6842A8"),
        ("Green", "#24754F"), ("Gold", "#A56B16"), ("Pink", "#A43A68"),
        ("Slate", "#34495E"), ("Charcoal", "#2B2F36")
    ];

    public LiveSwitchWindow(ScorebugCatalog catalog, GameEngine engine, string theme = "Dark")
        : this(catalog, engine, theme, null, null, null)
    {
    }

    public LiveSwitchWindow(ScorebugCatalog catalog, GameEngine engine, string theme, VenueStore? venueStore)
        : this(catalog, engine, theme, venueStore, null, null)
    {
    }

    public LiveSwitchWindow(ScorebugCatalog catalog, GameEngine engine, string theme, VenueStore? venueStore,
        MediaSession? session, ReplayBoothController? booth, AutomationRuntime? automation = null)
    {
        InitializeComponent();
        OpenWindows.Add(this);
        _catalog = catalog;
        _engine = engine;
        _venue = venueStore ?? VenueStore.Load();
        _session = session;
        _booth = booth;
        _automation = automation;
        _playback = session?.Playback;
        ThemeManager.Apply(this, theme);
        _displayId = _catalog.ActiveDisplay.Id;
        _previewIndex = _catalog.ActiveDisplay.PublishedIndex;
        RefreshTransitions();
        _catalog.Changed += CatalogChanged;
        _engine.Changed += EngineChanged;
        if (_automation is not null) _automation.Changed += AutomationChanged;
        _colorWatch.Tick += (_, _) => RefreshColorsIfChanged();
        _colorWatch.Start();
        _visionWatch.Tick += (_, _) => RefreshProductionStatus();
        _visionWatch.Start();
        _timecodeWatch.Tick += (_, _) => UpdateTimecodes();
        _timecodeWatch.Start();
        WindowOwnerGuard.Attach(this);
        BuildProductionTabs();
        WindowKeybinds.Attach(this, WindowKeys.LiveSwitch, RunWindowShortcut);
        Refresh();
        ApplySavedSharedWindowState();
        PreviewSync.Changed += SharedPreviewChanged;
        if (!string.IsNullOrWhiteSpace(PreviewSync.Shared.LiveDisplayId) || PreviewSync.Shared.LiveLayers.Count > 0
            || PreviewSync.Shared.LiveStateId is not null)
            SharedPreviewChanged();
        else
            CaptureLivePreview();
        Closed += (_, _) =>
        {
            _closed = true;
            OpenWindows.Remove(this);
            WriteSharedWindowState(CaptureSharedWindowJson());
            PreviewSync.Changed -= SharedPreviewChanged;
            _catalog.Changed -= CatalogChanged;
            _engine.Changed -= EngineChanged;
            if (_automation is not null) _automation.Changed -= AutomationChanged;
            _colorWatch.Stop();
            _visionWatch.Stop();
            _timecodeWatch.Stop();
            DisposeViews();
        };
    }

    void CatalogChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(CatalogChanged); return; }
        if (_refreshing) return;
        // Let the audience views rebuild and start the hand-over first. Rebuilding all of Live
        // Switch inside the publish used to block the UI thread past the end of the transition,
        // which made a layer take look like a delayed snap instead of the selected motion.
        ScheduleRefresh();
    }

    void AutomationChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(AutomationChanged); return; }
        if (_refreshing) return;
        ScheduleRefresh();
    }

    /// <summary>Queues one Live Switch refresh after the dispatcher has rendered the take.</summary>
    void ScheduleRefresh(bool capturePreview = false)
    {
        if (_closed) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => ScheduleRefresh(capturePreview))); return; }
        _captureAfterRefresh |= capturePreview;
        if (_refreshQueued) return;
        _refreshQueued = true;
        Dispatcher.BeginInvoke(new Action(RunScheduledRefresh), DispatcherPriority.Background);
    }

    void RunScheduledRefresh()
    {
        _refreshQueued = false;
        if (_closed) return;
        Refresh();
        if (!_captureAfterRefresh) return;
        _captureAfterRefresh = false;
        CaptureLivePreview();
    }

    void EngineChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(EngineChanged); return; }
        UpdateClock();
        RefreshGameData();
    }

    void UpdateClock()
    {
        var state = _engine.State;
        ClockStatus.Text = $"{state.HomeAbbreviation} {state.HomeScore} – {state.AwayScore} {state.AwayAbbreviation}   ·   " +
            $"{GameEngine.FormatClock(state.ClockSeconds, ClockStyle.Padded)}   ·   {PeriodDisplay.Format(state)}";
    }

    void Refresh()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            var display = _catalog.FindDisplay(_displayId) ?? _catalog.ActiveDisplay;
            _displayId = display.Id;
            var layouts = display.Layouts;
            if (layouts.Count == 0) return;
            _previewIndex = Math.Clamp(_previewIndex, 0, layouts.Count - 1);
            var publishedIndex = Math.Clamp(display.PublishedIndex, 0, layouts.Count - 1);
            var preview = layouts[_previewIndex];
            var program = layouts[publishedIndex];
            // A state chip stages a look in the preview monitor only. The preview renders a
            // detached copy, so the programme keeps the published look until TAKE is pressed.
            if (_previewStateId is not null
                && (!string.Equals(preview.Id, _previewStateLayoutId, StringComparison.OrdinalIgnoreCase)
                    || preview.StateFor(_previewStateId) is null))
            {
                _previewStateId = null;
                _previewStateLayoutId = "";
            }
            var staged = _previewStateId is null ? null : preview.StateFor(_previewStateId);
            if (!string.Equals(_previewLayerLayoutId, preview.Id, StringComparison.OrdinalIgnoreCase))
            {
                _previewLayers.Clear();
                _previewLayerLayoutId = "";
            }
            if (!string.Equals(_previewObjectLayoutId, preview.Id, StringComparison.OrdinalIgnoreCase))
            {
                _previewObjects.Clear();
                _previewObjectLayoutId = "";
            }
            // A layer chip stages a visibility change in the same preview monitor as a state chip.
            // The copy draws the look on air with the staged layers, so nothing publishes early.
            var previewLook = StagedLook(preview, staged);

            DisplayBox.ItemsSource = _catalog.Displays.Select((item, index) => new DisplayChoice(item.Id, $"{index + 1} · {item.Name}")).ToArray();
            DisplayBox.SelectedItem = DisplayBox.Items.OfType<DisplayChoice>().FirstOrDefault(choice => choice.Id == display.Id);
            MultiviewDisplayName.Text = $"   {display.Name}";
            ProgramLabel.Text = $"PROGRAM · {program.Name}";
            var stagedParts = _previewLayers.Count + _previewObjects.Count;
            PreviewLabel.Text = staged is null
                ? stagedParts == 0 ? $"PREVIEW · {preview.Name}" : $"PREVIEW · {preview.Name} · {stagedParts} change{(stagedParts == 1 ? "" : "s")}"
                : $"PREVIEW · {preview.Name} · {staged.Name}";

            RefreshTransitions();
            EnsureViews(display, program, previewLook);
            // Rebuild compares the previous look, so the program monitor plays the take's hand-over
            // exactly as the audience output does instead of appearing to have no transition.
            _programView?.Rebuild();
            _previewView?.Rebuild();
            BuildMultiview(layouts, publishedIndex);
            UpdateTimecodes();
            BuildSources(layouts, publishedIndex);
            BuildLayers(preview);
            RefreshProfile();
            RefreshProductionStatus();
            UpdateClock();
            RefreshGameData();
            SwitchStatus.Text = staged is not null
                ? $"Previewing {staged.Name}. TAKE puts it on air."
                : stagedParts > 0
                    ? $"{stagedParts} change{(stagedParts == 1 ? "" : "s")} in preview. TAKE puts them on air."
                : publishedIndex == _previewIndex
                    ? $"{program.Name} is on air. Choose another source to preview."
                    : $"Next: {preview.Name}";
            StatusText.Text = $"LIVE SWITCH · {display.Name} · {layouts.Count} layouts · program {publishedIndex + 1} · preview {_previewIndex + 1}";
            _colorSignature = ColorSignature();
        }
        finally { _refreshing = false; }
    }

    string ColorSignature() => string.Join("|", _venue.State.LayoutColors
        .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
        .Select(pair => $"{pair.Key}={pair.Value}"));

    void RefreshColorsIfChanged()
    {
        if (_refreshing) return;
        var signature = ColorSignature();
        if (string.Equals(signature, _colorSignature, StringComparison.Ordinal)) return;
        _colorSignature = signature;
        Refresh();
    }

    /// <summary>Builds the two monitors for a display, or keeps the ones already showing it.</summary>
    void EnsureViews(ScorebugDisplay display, ScorebugLayout program, ScorebugLayout preview)
    {
        if (_programView is not null && _previewView is not null
            && string.Equals(_viewsDisplayId, display.Id, StringComparison.OrdinalIgnoreCase))
        {
            _programLayout = program;
            _previewLayout = preview;
            return;
        }
        DisposeViews();
        _viewsDisplayId = display.Id;
        _programLayout = program;
        _previewLayout = preview;
        _programView = new ScorebugCanvasView(_catalog, _engine, stateProvider: () => _engine.State,
            playback: _playback, layoutProvider: () => _programLayout ?? _catalog.PublishedLayout,
            displayId: display.Id, automation: _automation, liveValues: true)
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false
        };
        _previewView = new ScorebugCanvasView(_catalog, _engine, stateProvider: () => _engine.State,
            playback: _playback, layoutProvider: () => _previewLayout ?? _catalog.Layout,
            displayId: display.Id, automation: _automation, liveValues: true)
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false
        };
        _previewView.ShowAllLayers();
        ProgramHost.Content = _programView;
        PreviewHost.Content = _previewView;
    }

    void DisposeViews()
    {
        _programView?.Dispose();
        _previewView?.Dispose();
        _programView = null;
        _previewView = null;
        _programLayout = null;
        _previewLayout = null;
        _viewsDisplayId = "";
        _thumbnails.Clear();
        ProgramHost.Content = null;
        PreviewHost.Content = null;
    }

    // ---------- Vision production strip ----------

    void BuildProductionTabs()
    {
        VisionTabs.Items.Clear();
        // Clips and cameras moved to their own Live Clips window. Vision keeps the two surfaces an
        // operator needs while switching: the audio bus and this display's broadcast channel.
        var audioItem = new TabItem { Header = "AUDIO", Content = AudioTab() };
        var broadcastItem = new TabItem { Header = "BROADCAST", Content = BroadcastTab() };
        foreach (var item in new[] { audioItem, broadcastItem })
            item.SetResourceReference(StyleProperty, "VisionTabItem");
        VisionTabs.Items.Add(audioItem);
        VisionTabs.Items.Add(broadcastItem);
    }

    UIElement AudioTab()
    {
        var panel = new StackPanel { Margin = new Thickness(2) };
        var meterRow = new DockPanel { Margin = new Thickness(0, 0, 0, 5), LastChildFill = true };
        var meterLabel = new TextBlock { Text = "MASTER MIX", Width = 68, FontSize = 9, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(0x93, 0xA0, 0xB2)), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(meterLabel, Dock.Left);
        meterRow.Children.Add(meterLabel);
        _masterMeterText = new TextBlock { Text = "—", Width = 74, FontFamily = new FontFamily("Consolas"), FontSize = 9, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xD2, 0x66)) };
        DockPanel.SetDock(_masterMeterText, Dock.Right);
        meterRow.Children.Add(_masterMeterText);
        _masterMeter = new ProgressBar { Minimum = 0, Maximum = 100, Height = 9, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0), Foreground = new SolidColorBrush(Color.FromRgb(0x38, 0xD7, 0xA3)) };
        meterRow.Children.Add(_masterMeter);
        panel.Children.Add(meterRow);
        panel.Children.Add(AudioRow("MASTER", _session?.MasterVolume ?? 1, value => _session?.SetMasterVolume(value), null));
        panel.Children.Add(new TextBlock
        {
            Text = "Master drives the programme/cue bus. Clip A and B trims live with their channels in the Live Clips window; the venue mixer keeps its own camera and microphone buses.",
            FontSize = 9, Foreground = new SolidColorBrush(Color.FromRgb(0x7C, 0x8A, 0x9C)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 3, 0, 0)
        });
        // No ScrollViewer: the master fader, its meter and the explanation fit in the strip at
        // once. Audio used to be the one tab that scrolled, which hid the bottom of the fader.
        return panel;
    }

    UIElement AudioRow(string label, double initial, Action<double> setValue, Action<bool>? muteAction)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 2), LastChildFill = true };
        var name = new TextBlock { Text = label, Width = 68, FontSize = 9, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(0x93, 0xA0, 0xB2)), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(name, Dock.Left);
        row.Children.Add(name);
        // The fader stretches to the row instead of a fixed 260px that could fall outside a
        // narrow strip and look invisible. Its rail and thumb are drawn by VisionSlider.
        var slider = new Slider
        {
            Minimum = 0, Maximum = 100, Value = Math.Clamp(initial * 100, 0, 100),
            MinWidth = 180, Height = 26, IsMoveToPointEnabled = true,
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x3A, 0x48)),
            Foreground = new SolidColorBrush(Color.FromRgb(0x8D, 0xEB, 0xCB)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x3D, 0x50, 0x64))
        };
        // Use the same proven track as the Replay Booth scrubber. The hand-drawn VisionSlider
        // template collapsed to nothing under the tab's measured height, which left the master
        // fader invisible on some DPI scales.
        slider.SetResourceReference(StyleProperty, "ReplayTransportSlider");
        slider.MinWidth = 160;
        slider.Height = 28;
        slider.ToolTip = "Master programme / cue bus level";
        var valueText = new TextBlock { Width = 42, FontSize = 9, FontFamily = new FontFamily("Consolas"), Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xD2, 0x66)), VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right };
        valueText.Text = $"{slider.Value:0}%";
        slider.ValueChanged += (_, e) => { valueText.Text = $"{e.NewValue:0}%"; setValue(e.NewValue / 100); };
        DockPanel.SetDock(valueText, Dock.Right);
        row.Children.Add(valueText);
        if (muteAction is not null)
        {
            var mute = new CheckBox { Content = "MUTE", FontSize = 9, Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            mute.Checked += (_, _) => muteAction(true);
            mute.Unchecked += (_, _) => muteAction(false);
            DockPanel.SetDock(mute, Dock.Right);
            row.Children.Add(mute);
        }
        row.Children.Add(slider);
        if (label == "MASTER") _masterSlider = slider;
        return row;
    }

    UIElement BroadcastTab()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(360) });
        var left = new StackPanel { Margin = new Thickness(2) };
        left.Children.Add(FieldLabel("DISPLAY CHANNEL"));
        _profileDisplayBox = new ComboBox { MinHeight = 26, Margin = new Thickness(0, 0, 0, 3) };
        _profileDisplayBox.SelectionChanged += (_, _) => SyncProfile();
        left.Children.Add(_profileDisplayBox);
        left.Children.Add(new TextBlock
        {
            Text = "The channel follows this display's published layout. Switching artwork never re-points the output.",
            FontSize = 9, Foreground = new SolidColorBrush(Color.FromRgb(0x7C, 0x8A, 0x9C)),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5)
        });
        var standardRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 3) };
        _profileStandardBox = new ComboBox { Width = 188, MinHeight = 26, Margin = new Thickness(0, 0, 8, 0) };
        _profileStandardBox.ItemsSource = BroadcastStandards.All.Select(item => new StandardPick(item.Key, item.Label)).ToArray();
        standardRow.Children.Add(_profileStandardBox);
        _safeActionInput = new TextBox { Width = 52, MinHeight = 26, Text = "90", Margin = new Thickness(0, 0, 4, 0) };
        _safeTitleInput = new TextBox { Width = 52, MinHeight = 26, Text = "80", Margin = new Thickness(0, 0, 8, 0) };
        standardRow.Children.Add(new TextBlock { Text = "SAFE", FontSize = 9, VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb(0x93, 0xA0, 0xB2)), Margin = new Thickness(0, 0, 4, 0) });
        standardRow.Children.Add(_safeActionInput);
        standardRow.Children.Add(_safeTitleInput);
        left.Children.Add(standardRow);
        var checks = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 3) };
        _fillKeyCheck = new CheckBox { Content = "Fill + key", IsChecked = true, Margin = new Thickness(0, 0, 12, 0) };
        _lowerThirdCheck = new CheckBox { Content = "Lower third stack", IsChecked = true, Margin = new Thickness(0, 0, 12, 0) };
        _tickerCheck = new CheckBox { Content = "Ticker stack", IsChecked = true };
        checks.Children.Add(_fillKeyCheck);
        checks.Children.Add(_lowerThirdCheck);
        checks.Children.Add(_tickerCheck);
        left.Children.Add(checks);
        var apply = new Button { Content = "Apply profile", MinHeight = 28, MinWidth = 110, HorizontalAlignment = HorizontalAlignment.Left, ToolTip = "Save this display's standard, safe areas and graphic stacks" };
        apply.Click += (_, _) => ApplyProfile();
        var applyRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(apply, Dock.Right);
        applyRow.Children.Add(apply);
        _profileSummary = new TextBlock
        {
            FontSize = 9, Foreground = new SolidColorBrush(Color.FromRgb(0x7C, 0x8A, 0x9C)),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0),
            TextWrapping = TextWrapping.Wrap
        };
        applyRow.Children.Add(_profileSummary);
        left.Children.Add(applyRow);
        grid.Children.Add(left);
        var right = new StackPanel { Margin = new Thickness(2) };
        right.Children.Add(FieldLabel("LOCAL OUTPUTS"));
        _fillUrlText = UrlLine();
        _keyUrlText = UrlLine();
        _streamUrlText = UrlLine();
        right.Children.Add(UrlRow("FILL", _fillUrlText));
        right.Children.Add(UrlRow("KEY", _keyUrlText));
        right.Children.Add(UrlRow("STREAM", _streamUrlText));
        _broadcastStats = new TextBlock { FontSize = 9, FontFamily = new FontFamily("Consolas"), Foreground = new SolidColorBrush(Color.FromRgb(0x93, 0xA0, 0xB2)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        right.Children.Add(_broadcastStats);
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        // The profile and every local output URL fit in the strip together. Keeping this out of a
        // ScrollViewer is what makes the broadcast tab readable without scrolling.
        return grid;
    }

    static TextBlock FieldLabel(string text) => new()
    {
        Text = text, FontSize = 9, FontWeight = FontWeights.Bold,
        Foreground = new SolidColorBrush(Color.FromRgb(0x93, 0xA0, 0xB2)), Margin = new Thickness(0, 0, 0, 3)
    };

    static TextBlock UrlLine() => new()
    {
        FontFamily = new FontFamily("Consolas"), FontSize = 9, TextWrapping = TextWrapping.Wrap,
        Foreground = new SolidColorBrush(Color.FromRgb(0x7C, 0x8A, 0x9C)), Margin = new Thickness(0, 0, 0, 2)
    };

    static UIElement UrlRow(string label, TextBlock text)
    {
        var host = new StackPanel { Margin = new Thickness(0, 0, 0, 2) };
        host.Children.Add(new TextBlock { Text = label, FontSize = 8, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(0x5C, 0x6B, 0x7E)) });
        host.Children.Add(text);
        return host;
    }

    void ReturnProgram_Click(object sender, RoutedEventArgs e)
    {
        Refresh();
        StatusText.Text = "PROGRAM · layout returned";
    }

    void RefreshProfile()
    {
        if (_profileDisplayBox is null) return;
        var displays = _catalog.Displays.Select(display => new DisplayPick(display.Id, display.Name)).ToArray();
        var current = (_profileDisplayBox.SelectedItem as DisplayPick)?.Id;
        _refreshingProfile = true;
        try
        {
            _profileDisplayBox.ItemsSource = displays;
            _profileDisplayBox.SelectedItem = displays.FirstOrDefault(item => item.Id == current)
                ?? displays.FirstOrDefault(item => item.Id == _displayId)
                ?? displays.FirstOrDefault();
        }
        finally { _refreshingProfile = false; }
        SyncProfile();
    }

    void SyncProfile()
    {
        if (_refreshingProfile || _profileDisplayBox?.SelectedItem is not DisplayPick pick) return;
        var display = _catalog.FindDisplay(pick.Id);
        if (display is null) return;
        var profile = display.Broadcast ?? new BroadcastProfile();
        profile.Normalize();
        _profileStandardBox!.SelectedItem = (_profileStandardBox.ItemsSource as IEnumerable<StandardPick>)?
            .FirstOrDefault(item => item.Key == profile.Standard);
        if (_safeActionInput is not null && !_safeActionInput.IsKeyboardFocusWithin) _safeActionInput.Text = profile.SafeActionPercent.ToString("0");
        if (_safeTitleInput is not null && !_safeTitleInput.IsKeyboardFocusWithin) _safeTitleInput.Text = profile.SafeTitlePercent.ToString("0");
        if (_fillKeyCheck is not null) _fillKeyCheck.IsChecked = profile.FillKey;
        if (_lowerThirdCheck is not null) _lowerThirdCheck.IsChecked = profile.LowerThirdStack;
        if (_tickerCheck is not null) _tickerCheck.IsChecked = profile.TickerStack;
        if (_profileSummary is not null) _profileSummary.Text = profile.Summary;
    }

    void ApplyProfile()
    {
        if (_profileDisplayBox?.SelectedItem is not DisplayPick pick) return;
        var display = _catalog.FindDisplay(pick.Id);
        if (display is null) return;
        var action = double.TryParse(_safeActionInput?.Text, out var actionValue) ? actionValue : 90;
        var title = double.TryParse(_safeTitleInput?.Text, out var titleValue) ? titleValue : 80;
        var standard = (_profileStandardBox?.SelectedItem as StandardPick)?.Key ?? "1080p60";
        _catalog.UpdateDisplay(pick.Id, edit =>
        {
            edit.Broadcast = new BroadcastProfile
            {
                Standard = standard,
                SafeActionPercent = action,
                SafeTitlePercent = title,
                FillKey = _fillKeyCheck?.IsChecked != false,
                LowerThirdStack = _lowerThirdCheck?.IsChecked != false,
                TickerStack = _tickerCheck?.IsChecked != false
            };
            edit.Broadcast.Normalize();
        });
        // The destinations are channels of this display, not of whichever layout was on air when
        // they were created. Linking them here is what makes the display the unit that goes live.
        var settings = _venue.State.Broadcast;
        settings.Normalize();
        foreach (var destination in settings.Destinations) destination.DisplayId = pick.Id;
        _venue.Save();
        StatusText.Text = $"BROADCAST CHANNEL · {display.Name} · {standard}";
        RefreshProfile();
        RefreshProductionStatus();
    }

    void RefreshProductionStatus()
    {
        var settings = _venue.State.Broadcast;
        settings.Normalize();
        var fill = settings.Destinations.FirstOrDefault(item => item.Kind == BroadcastDestinationKind.FillKey);
        var stream = settings.Destinations.FirstOrDefault(item => item.Kind == BroadcastDestinationKind.Stream);
        if (_fillUrlText is not null) _fillUrlText.Text = fill is null ? "not configured" : _headend.FillUrl(fill.Id);
        if (_keyUrlText is not null) _keyUrlText.Text = fill is null ? "not configured" : _headend.KeyUrl(fill.Id);
        if (_streamUrlText is not null) _streamUrlText.Text = stream is null ? "not configured" : _headend.StreamUrl(stream.Id);
        if (_masterMeter is not null && VisionTabs.SelectedIndex == 0)
        {
            // This is the machine's real output meter, not a synthetic bar driven by the fader.
            var level = SoundLevelMeter.ReadMaster();
            _masterMeter.Value = Math.Clamp(level * 100, 0, 100);
            if (_masterMeterText is not null)
                _masterMeterText.Text = SoundLevelMeter.Available
                    ? (level <= 0 ? "−∞ dBFS" : $"{SoundLevelMeter.Decibels(level):0.0} dBFS")
                    : "NO DEVICE";
        }
        if (_broadcastStats is not null)
        {
            var display = _catalog.FindDisplay(_displayId) ?? _catalog.ActiveDisplay;
            var profile = display.Broadcast ?? new BroadcastProfile();
            profile.Normalize();
            var channels = string.Join("\n", settings.Destinations.Select(destination =>
            {
                _headend.RefreshDestination(destination);
                var linked = string.IsNullOrWhiteSpace(destination.DisplayId)
                    ? display.Name
                    : _catalog.FindDisplay(destination.DisplayId)?.Name ?? "missing display";
                return $"  {destination.Name} · {linked} · {destination.KindLabel} · {destination.StateLabel}";
            }));
            _broadcastStats.Text = $"{profile.Standard} · fill+key {(profile.FillKey ? "on" : "off")} · safe {profile.SafeActionPercent:0}/{profile.SafeTitlePercent:0}%\n"
                + $"headend {(_headend.IsRunning ? $"online :{_headend.Port}" : "idle — open Live Book")}\n"
                + $"channel {display.Name} · measured latency {_headend.LastRenderMilliseconds:0.0} ms · genlock {settings.GenlockSource}\n"
                + (channels.Length == 0 ? "  no destinations configured\n" : channels + "\n")
                + $"fill viewers {_headend.ViewerCount(fill?.Id ?? "router-fill-key")} · stream viewers {_headend.ViewerCount(stream?.Id ?? "stream-main")}";
        }
    }

    void LiveBook_Click(object sender, RoutedEventArgs e)
    {
        if (_liveBookWindow is { IsVisible: true }) { App.ActivateQuiet(_liveBookWindow); return; }
        // A hidden Stream Studio may still be pushing to a provider: reopen that one, never a second
        // stream.
        if (_liveBookWindow is { } kept) { kept.Show(); kept.Activate(); return; }
        NoticeWindow.Tell(this, "Stream Studio Disclaimer",
            "Stream Studio is very broken and should only be used for testing.", warning: true);
        _liveBookWindow = new LiveBookWindow(_catalog, _engine, _playback, _session, _venue, "Dark", OpenGraphicsWindow) { Owner = this };
        _liveBookWindow.Closed += (_, _) => _liveBookWindow = null;
        App.ShowQuiet(_liveBookWindow);
        StatusText.Text = "STREAM STUDIO opened · camera, channels and provider output";
    }

    void CameraSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_cameraSwitchWindow is { IsVisible: true }) { App.ActivateQuiet(_cameraSwitchWindow); return; }
        _cameraSwitchWindow = new CameraSwitchWindow(_session, _playback, _catalog, _venue) { Owner = this };
        _cameraSwitchWindow.Closed += (_, _) => _cameraSwitchWindow = null;
        App.ShowQuiet(_cameraSwitchWindow);
        StatusText.Text = "CAMERA SWITCH opened · camera-only Fill A / Fill B with take";
    }

    void ReplaySwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_replaySwitchWindow is { IsVisible: true }) { App.ActivateQuiet(_replaySwitchWindow); return; }
        // The booth is handed over, not created here: it is already recording every camera, and a
        // second controller would cut from a buffer the desk never sees.
        _replaySwitchWindow = new ReplaySwitchWindow(_session, _playback, _booth, _catalog) { Owner = this };
        _replaySwitchWindow.Closed += (_, _) => _replaySwitchWindow = null;
        App.ShowQuiet(_replaySwitchWindow);
        StatusText.Text = "REPLAY SWITCH opened · replay-only Fill A / Fill B, cut from the marked range";
    }

    void GraphicsOutput_Click(object sender, RoutedEventArgs e) => OpenGraphicsWindow();

    void OpenGraphicsWindow()
    {
        if (_graphicsWindow is { IsVisible: true }) { App.ActivateQuiet(_graphicsWindow); return; }
        _graphicsWindow = new GraphicsOutputWindow(_catalog, _engine, _playback, _venue, "Dark") { Owner = this };
        _graphicsWindow.Closed += (_, _) => _graphicsWindow = null;
        App.ShowQuiet(_graphicsWindow);
        StatusText.Text = "GRAPHICS OUTPUT opened · fill + key";
    }

    void BuildMultiview(IReadOnlyList<ScorebugLayout> layouts, int programIndex)
    {
        const int pageSize = 8;
        var pages = Math.Max(1, (layouts.Count + pageSize - 1) / pageSize);
        _multiviewPage = Math.Clamp(_multiviewPage, 0, pages - 1);
        MultiviewPageLabel.Text = $"{_multiviewPage + 1} / {pages}";
        MultiviewGrid.Children.Clear();
        _tileTimecodes.Clear();
        for (var offset = 0; offset < pageSize; offset++)
        {
            var index = _multiviewPage * pageSize + offset;
            if (index >= layouts.Count)
            {
                // A fixed 16:9 cell, scaled into the grid cell. Keeping the tile geometry fixed and
                // letting the Viewbox do the scaling is what keeps all eight boxes the same shape
                // when the window grows or shrinks; a stretched outer Border read as a long strip.
                var emptyGrid = new Grid { Width = 320, Height = 180, Background = new SolidColorBrush(Color.FromRgb(0x0A, 0x0F, 0x15)) };
                emptyGrid.Children.Add(new TextBlock
                {
                    Text = $"{index + 1}  ·  NO SOURCE", FontSize = 9, Foreground = new SolidColorBrush(Color.FromRgb(0x3E, 0x4C, 0x5C)),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                });
                var empty = new Border
                {
                    Background = Brushes.Transparent, Margin = new Thickness(3),
                    Child = new Viewbox
                    {
                        Stretch = Stretch.Uniform, StretchDirection = StretchDirection.Both,
                        Child = new Border
                        {
                            Width = 320, Height = 180, BorderBrush = new SolidColorBrush(Color.FromRgb(0x24, 0x30, 0x3D)),
                            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Child = emptyGrid
                        }
                    }
                };
                ThemeManager.SetSkipTheme(empty, true);
                MultiviewGrid.Children.Add(empty);
                continue;
            }
            var layout = layouts[index];
            var palette = PaletteFor(layout, index);
            var onProgram = index == programIndex;
            var onPreview = index == _previewIndex;
            var picture = new Grid { Width = 320, Height = 180, Background = new SolidColorBrush(Color.FromRgb(5, 8, 12)), ClipToBounds = true };
            var image = new Image { Source = Thumbnail(layout, 640, 360), Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            picture.Children.Add(image);
            var strip = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x05, 0x08, 0x0C)),
                VerticalAlignment = VerticalAlignment.Bottom, MinHeight = 23, Padding = new Thickness(5, 1, 5, 2)
            };
            var row = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
            var tally = new TextBlock
            {
                Text = onProgram ? "PGM" : onPreview ? "PVW" : $"{index + 1}",
                FontSize = 9, FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(onProgram ? Color.FromRgb(0xFF, 0x9B, 0x9B)
                    : onPreview ? Color.FromRgb(0x8D, 0xEB, 0xCB) : Color.FromRgb(0x7C, 0x8A, 0x9C)),
                Margin = new Thickness(0, 0, 6, 0)
            };
            DockPanel.SetDock(tally, Dock.Left);
            row.Children.Add(tally);
            row.Children.Add(new TextBlock { Text = layout.Name, FontSize = 10, TextTrimming = TextTrimming.CharacterEllipsis });
            var timecode = new TextBlock
            {
                Text = VenueControlRuntime.TimecodeFor(), FontFamily = new FontFamily("Consolas"), FontSize = 10,
                Foreground = new SolidColorBrush(Color.FromRgb(0x9F, 0xB3, 0xC8)), Margin = new Thickness(0, 1, 0, 0),
                ToolTip = "The venue timecode of the frame on screen: the on-air replay while a replay is on air, otherwise the live timecode"
            };
            _tileTimecodes.Add(timecode);
            var stripStack = new StackPanel();
            stripStack.Children.Add(row);
            stripStack.Children.Add(timecode);
            strip.Child = stripStack;
            picture.Children.Add(strip);
            var framed = new Border
            {
                Width = 320, Height = 180,
                Background = new SolidColorBrush(Color.FromRgb(0x0A, 0x0F, 0x15)),
                BorderThickness = new Thickness(onProgram || onPreview ? 3 : 1),
                BorderBrush = new SolidColorBrush(onProgram ? Color.FromRgb(0xE6, 0x3B, 0x3B)
                    : onPreview ? Color.FromRgb(0x38, 0xD7, 0xA3) : ParseColor(palette.Border)),
                CornerRadius = new CornerRadius(5), ClipToBounds = true, Child = picture
            };
            var tile = new Button
            {
                Margin = new Thickness(3), Padding = new Thickness(0), Background = Brushes.Transparent,
                BorderThickness = new Thickness(0), Cursor = Cursors.Hand, Tag = layout.Id,
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                Content = new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.Both, Child = framed },
                ToolTip = $"{index + 1}. {layout.Name}{(onProgram ? " · on air" : onPreview ? " · preview" : "")} · right-click for color"
            };
            ThemeManager.SetSkipTheme(tile, true);
            tile.ContextMenu = BuildLayoutColorMenu(layout);
            var target = index;
            tile.Click += (_, _) => { _previewIndex = target; Refresh(); CaptureLivePreview(); };
            tile.MouseDoubleClick += (_, _) => Take(target);
            MultiviewGrid.Children.Add(tile);
        }
    }

    /// <summary>Updates the top timecode box and the layout tile timecode lines, and only when the
    /// text changed.</summary>
    void UpdateTimecodes()
    {
        if (_closed) return;
        var text = CurrentTimecode();
        if (LiveTimecodeText is not null && !string.Equals(LiveTimecodeText.Text, text, StringComparison.Ordinal))
            LiveTimecodeText.Text = text;
        foreach (var block in _tileTimecodes)
        {
            if (!string.Equals(block.Text, text, StringComparison.Ordinal)) block.Text = text;
        }
    }

    /// <summary>The venue timecode of the frame showing: the on-air replay's recording moment
    /// while a replay is on air, otherwise the live venue timecode.</summary>
    string CurrentTimecode()
    {
        if (_session is { IsReplaying: true, ReplayOnAir: true } replaying
            && _booth is not null
            && replaying.OnAirReplayEntry is { } entry
            && _booth.MomentAt(entry.CameraIndex, Math.Max(0, replaying.ReplayBack)) is { } moment)
            return VenueControlRuntime.TimecodeFor(moment);
        return VenueControlRuntime.TimecodeFor();
    }

    void BuildSources(IReadOnlyList<ScorebugLayout> layouts, int programIndex)
    {
        SourcePanel.Children.Clear();
        for (var index = 0; index < layouts.Count; index++)
        {
            var layout = layouts[index];
            var palette = PaletteFor(layout, index);
            var onProgram = index == programIndex;
            var onPreview = index == _previewIndex;
            var button = new Button
            {
                Width = 154, Height = 36, Margin = new Thickness(0, 0, 5, 5), Padding = new Thickness(6, 2, 6, 2),
                FontSize = 10, FontWeight = FontWeights.SemiBold,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(palette.Background)),
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(palette.Foreground)),
                BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(onProgram ? "#E63B3B" : onPreview ? "#38D7A3" : palette.Border)),
                BorderThickness = new Thickness(onProgram || onPreview ? 2 : 1),
                Tag = layout.Id,
                ToolTip = $"{layout.Name}\nClick to preview · double-click to take · right-click for color"
            };
            ThemeManager.SetSkipTheme(button, true);
            button.ContextMenu = BuildLayoutColorMenu(layout);
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = $"{index + 1}  {layout.Name}", TextTrimming = TextTrimming.CharacterEllipsis });
            stack.Children.Add(new TextBlock
            {
                Text = onProgram ? "ON AIR" : onPreview ? "PREVIEW" : $"{layout.Width} × {layout.Height}",
                FontSize = 8, Opacity = 0.75
            });
            button.Content = stack;
            var target = index;
            button.Click += (_, _) => { _previewIndex = target; Refresh(); CaptureLivePreview(); };
            button.MouseDoubleClick += (_, _) => Take(target);
            SourcePanel.Children.Add(button);
        }
    }

    (string Background, string Border, string Foreground) PaletteFor(ScorebugLayout layout, int index)
    {
        if (_venue.State.LayoutColors.TryGetValue(layout.Id, out var custom) && TryColor(custom, out var color))
        {
            var border = UiPalette.Mix(color, Colors.White, 0.38);
            return (Hex(color), Hex(border), Hex(Readable(color)));
        }
        return TileColors[index % TileColors.Length];
    }

    static Color ParseColor(string text) => (Color)ColorConverter.ConvertFromString(text);

    static bool TryColor(string? text, out Color color)
    {
        color = Colors.Transparent;
        if (string.IsNullOrWhiteSpace(text)) return false;
        try
        {
            color = ParseColor(text);
            return true;
        }
        catch
        {
            return false;
        }
    }

    static Color Readable(Color background) =>
        (0.299 * background.R + 0.587 * background.G + 0.114 * background.B) / 255 > 0.6
            ? Color.FromRgb(24, 32, 43) : Colors.White;

    static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    ContextMenu BuildLayoutColorMenu(ScorebugLayout layout)
    {
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = "BUTTON COLOR", IsEnabled = false, FontWeight = FontWeights.Bold });
        var current = _venue.State.LayoutColors.TryGetValue(layout.Id, out var chosen) ? chosen : "";
        foreach (var (name, hex) in LayoutColorChoices)
        {
            var item = new MenuItem
            {
                Header = name,
                IsChecked = string.Equals(current, hex, StringComparison.OrdinalIgnoreCase),
                Icon = new Border
                {
                    Width = 13, Height = 13, CornerRadius = new CornerRadius(2),
                    Background = new SolidColorBrush(ParseColor(hex)),
                    BorderBrush = Brushes.Black, BorderThickness = new Thickness(1)
                }
            };
            item.Click += (_, _) => SetLayoutColor(layout.Id, hex);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var automatic = new MenuItem { Header = "Use automatic color", IsChecked = current.Length == 0 };
        automatic.Click += (_, _) => SetLayoutColor(layout.Id, null);
        menu.Items.Add(automatic);
        return menu;
    }

    void SetLayoutColor(string layoutId, string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) _venue.State.LayoutColors.Remove(layoutId);
        else _venue.State.LayoutColors[layoutId] = hex;
        _venue.Save();
        _colorSignature = "";
        Refresh();
    }

    string _stateLayoutId = "";
    // A state chosen here is staged in the preview, not applied, until TAKE publishes it.
    string? _previewStateId;
    string _previewStateLayoutId = "";
    // Layer chips are previewed the same way as state chips: the new visibility is held here and
    // TAKE is what puts it on the programme.
    readonly Dictionary<string, bool> _previewLayers = new(StringComparer.OrdinalIgnoreCase);
    string _previewLayerLayoutId = "";
    // A live layout object's chosen source layout is staged the same way: element id -> layout id.
    readonly Dictionary<string, string> _previewObjects = new(StringComparer.OrdinalIgnoreCase);
    string _previewObjectLayoutId = "";
    bool _buildingLiveLayouts;
    // The preview monitor gets a synthetic publish serial and hand-over for its staged look, so a
    // state or layer staged there animates just like the program take without touching the catalog.
    int _previewStageSerial;
    string _previewStageSignature = "";

    /// <summary>
    /// The picture the preview monitor draws: the look on air, with the staged state and the staged
    /// layers applied to a detached copy. The design and the programme stay untouched.
    /// </summary>
    ScorebugLayout StagedLook(ScorebugLayout preview, LayoutState? staged)
    {
        if (staged is null && _previewLayers.Count == 0 && _previewObjects.Count == 0)
        {
            _previewStageSignature = "";
            return preview;
        }
        var copy = _catalog.CopyLayoutWithState(preview.Id, staged?.Id ?? preview.ActiveStateId) ?? preview;
        foreach (var change in _previewLayers)
        {
            var element = copy.Elements.FirstOrDefault(item =>
                string.Equals(item.Id, change.Key, StringComparison.OrdinalIgnoreCase));
            if (element is not null) element.Visible = change.Value;
        }
        foreach (var change in _previewObjects)
        {
            var element = copy.Elements.FirstOrDefault(item =>
                string.Equals(item.Id, change.Key, StringComparison.OrdinalIgnoreCase)
                && item.Kind == ScorebugElementKind.Layout);
            if (element is not null) element.NestedLayoutId = change.Value;
        }
        var layerKey = string.Join(";", _previewLayers.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => $"{pair.Key}={pair.Value}"));
        var objectKey = string.Join(";", _previewObjects.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => $"{pair.Key}={pair.Value}"));
        var signature = $"{preview.Id}|{preview.ActiveStateId}|{staged?.Id ?? ""}|{layerKey}|{objectKey}";
        if (!string.Equals(signature, _previewStageSignature, StringComparison.Ordinal))
        {
            _previewStageSignature = signature;
            _previewStageSerial++;
        }
        var motion = PreviewStageMotion(preview, staged);
        if (motion is not null)
        {
            copy.PublishedMotion = motion;
            copy.Transition = motion.Clip is not null ? LayoutTransition.Fade : motion.Transition;
            copy.TransitionSeconds = motion.Clip is { } clip ? clip.TotalSeconds : motion.Seconds;
            copy.TransitionClip = motion.Clip?.Snapshot();
            // Keep the synthetic serial far above catalog serials so it never collides with a press.
            copy.PublishSerial = preview.PublishSerial + 500000 + _previewStageSerial;
        }
        return copy;
    }

    /// <summary>The hand-over a staged state or layer would use when it is taken for real.</summary>
    LayoutMotion? PreviewStageMotion(ScorebugLayout preview, LayoutState? staged)
    {
        if (staged is not null)
        {
            var pair = preview.StateTransitionRuleFor(preview.ActiveStateId, staged.Id)?.Clip;
            var clip = pair is { IsEmpty: false } pairClip ? pairClip.Snapshot()
                : staged.TransitionClip is { IsEmpty: false } stateClip ? stateClip.Snapshot() : null;
            if (clip is not null)
                return new LayoutMotion
                {
                    Transition = LayoutTransition.Fade,
                    Seconds = Math.Clamp(clip.TotalSeconds > 0.001 ? clip.TotalSeconds : staged.Seconds, 0, 5),
                    Clip = clip
                };
            return new LayoutMotion
            {
                Transition = staged.Transition,
                Seconds = Math.Clamp(staged.Seconds, 0, 5),
                Clip = null
            };
        }
        if (_previewLayers.Count > 0 || _previewObjects.Count > 0)
        {
            // PartOff is used when a staged chip takes a visible layer off; PartOn when it puts one
            // back. A mixed set still animates every changed item on one motion instead of snapping.
            var leaving = _previewLayers.Any(pair =>
            {
                var element = preview.Elements.FirstOrDefault(item =>
                    string.Equals(item.Id, pair.Key, StringComparison.OrdinalIgnoreCase));
                return element is { Visible: true } && !pair.Value;
            });
            var motion = (leaving ? preview.PartOff : preview.PartOn)?.Copy() ?? LayoutMotion.Cut();
            motion.Normalize();
            return motion;
        }
        return null;
    }

    void BuildLayers(ScorebugLayout layout)
    {
        _stateLayoutId = layout.Id;
        LayerPanel.Children.Clear();
        GroupPanel.Children.Clear();
        StatePanel.Children.Clear();
        LiveLayoutPanel.Children.Clear();
        RefreshPartMotions(layout);
        // Every layer of this layout gets a chip. The list used to stop at fourteen, so a layout with
        // more layers looked as if it had lost them, and its own on/off marks could not be reached.
        foreach (var element in Enumerable.Reverse(layout.Elements))
        {
            var item = element;
            var stagedNow = PendingVisibility(layout.Id, item.Id);
            var shown = stagedNow ?? item.Visible;
            var button = new Button
            {
                Content = stagedNow is null ? item.Name : $"PVW · {item.Name}", Opacity = shown ? 1 : 0.45,
                ToolTip = stagedNow is null
                    ? item.Visible ? $"{item.Name} is visible · click to preview hiding it" : $"{item.Name} is hidden · click to preview showing it"
                    : $"{item.Name} is staged {(shown ? "on" : "off")} · TAKE puts it on air · click to change it again"
            };
            button.SetResourceReference(StyleProperty, "LayerChip");
            button.Click += (_, _) =>
            {
                var id = item.Id;
                // A chip stages the change in the preview monitor. TAKE is what publishes it, so a
                // layer never leaves the programme on a stray click.
                var live = _catalog.FindLayout(layout.Id)?.Elements
                    .FirstOrDefault(candidate => candidate.Id == id)?.Visible ?? true;
                StageLayer(layout.Id, id, !Effective(layout.Id, id, live));
                StatusText.Text = $"LAYER · {item.Name} {(Effective(layout.Id, id, live) ? "on" : "off")} in preview · press TAKE to put it on air · {PartMotionLabel(!Effective(layout.Id, id, live))}";
                Refresh();
                CaptureLivePreview();
            };
            LayerPanel.Children.Add(button);
        }
        // Display Studio groups behave as layers: one chip shows or hides the whole group.
        foreach (var (groupId, name) in layout.Groups())
        {
            var id = groupId;
            var members = layout.Elements.Where(element => element.InGroup(id)).ToList();
            var visible = members.Count > 0 && members.All(element => element.Visible);
            var button = new Button
            {
                Content = name,
                Opacity = visible ? 1 : 0.45,
                ToolTip = visible
                    ? $"Group {name} is on · click to hide all {members.Count} layers"
                    : $"Group {name} is off · click to show all {members.Count} layers"
            };
            button.SetResourceReference(StyleProperty, "LayerChip");
            button.Click += (_, _) =>
            {
                // Same rule as one layer: the whole group is staged in the preview monitor.
                var live = _catalog.FindLayout(layout.Id);
                var liveMembers = live?.Elements.Where(element => element.InGroup(id)).ToList() ?? [];
                var groupOn = liveMembers.Count > 0 && liveMembers.All(element => element.Visible);
                var stagedGroupOn = liveMembers.Count > 0 && liveMembers.All(element =>
                    Effective(layout.Id, element.Id, element.Visible));
                var next = !stagedGroupOn;
                foreach (var member in liveMembers) StageLayer(layout.Id, member.Id, next);
                StatusText.Text = $"GROUP · {name} {(next ? "on" : "off")} in preview · press TAKE to put it on air · {PartMotionLabel(stagedGroupOn && !next)}";
                Refresh();
                CaptureLivePreview();
            };
            GroupPanel.Children.Add(button);
        }
        if (GroupPanel.Children.Count == 0)
            GroupPanel.Children.Add(new TextBlock
            {
                Text = "No groups — group layers in Display Studio to expose them here",
                FontSize = 9, Foreground = new SolidColorBrush(Color.FromRgb(0x5C, 0x6B, 0x7E)),
                VerticalAlignment = VerticalAlignment.Center
            });
        // Every live layout object on this layout gets a picker: choosing a layout stages it in the
        // preview monitor, and TAKE puts the chosen source on air.
        var liveChoices = new List<LayoutPick>();
        foreach (var display in _catalog.Displays)
            foreach (var candidate in display.Layouts)
                liveChoices.Add(new LayoutPick(candidate.Id, $"{display.Name} · {candidate.Name}"));
        foreach (var element in layout.Elements.Where(item => item.Kind == ScorebugElementKind.Layout))
        {
            var item = element;
            var staged = _previewObjects.TryGetValue(item.Id, out var stagedId)
                && string.Equals(_previewObjectLayoutId, layout.Id, StringComparison.OrdinalIgnoreCase)
                ? stagedId : null;
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 8, 4),
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(item.Name) ? "Live layout" : item.Name,
                FontSize = 9, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromRgb(0xBF, 0xE7, 0xFA)), Margin = new Thickness(0, 0, 5, 0)
            });
            var picker = new ComboBox
            {
                MinHeight = 24, Width = 172, FontSize = 9,
                ToolTip = $"Layout shown inside {item.Name}. Choosing one previews it; TAKE puts it on air."
            };
            _buildingLiveLayouts = true;
            try
            {
                picker.ItemsSource = liveChoices;
                picker.SelectedItem = liveChoices.FirstOrDefault(choice =>
                    string.Equals(choice.Id, staged ?? item.NestedLayoutId, StringComparison.OrdinalIgnoreCase));
            }
            finally { _buildingLiveLayouts = false; }
            picker.SelectionChanged += (_, _) =>
            {
                if (_buildingLiveLayouts || picker.SelectedItem is not LayoutPick picked) return;
                if (string.Equals(picked.Id, item.NestedLayoutId, StringComparison.OrdinalIgnoreCase))
                {
                    // Back to the layout the object already shows: drop the staged change.
                    if (string.Equals(_previewObjectLayoutId, layout.Id, StringComparison.OrdinalIgnoreCase))
                        _previewObjects.Remove(item.Id);
                }
                else
                {
                    if (!string.Equals(_previewObjectLayoutId, layout.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        _previewObjects.Clear();
                        _previewObjectLayoutId = layout.Id;
                    }
                    _previewObjects[item.Id] = picked.Id;
                }
                _previewStateId = null;
                _previewStateLayoutId = "";
                StatusText.Text = $"LIVE LAYOUT · {item.Name} → {picked.Label} in preview · press TAKE to put it on air";
                Refresh();
                CaptureLivePreview();
            };
            row.Children.Add(picker);
            LiveLayoutPanel.Children.Add(row);
        }
        if (LiveLayoutPanel.Children.Count == 0)
            LiveLayoutPanel.Children.Add(new TextBlock
            {
                Text = "No live layout objects — add a Layout element in Display Studio",
                FontSize = 9, Foreground = new SolidColorBrush(Color.FromRgb(0x5C, 0x6B, 0x7E)),
                VerticalAlignment = VerticalAlignment.Center
            });
        // Saved states are whole looks, made in Display Studio: Main is the designed look, then one
        // chip for every saved state. Taking one dissolves/animates to its layers and positions.
        var mainPair = layout.StateTransitionRuleFor(layout.ActiveStateId, ScorebugLayout.MainStateId)?.Clip;
        AddStateChip(layout, ScorebugLayout.MainStateId, "Main",
            mainPair is { } mainClip
                ? $"Take the designed look with the selected transition “{mainClip.Name}” over {mainClip.TotalSeconds:0.##}s"
                : layout.MainState is { } main
                    ? $"Take the designed look with its own {main.Transition} hand-over over {main.Seconds:0.##}s"
                    : "Take the layout as designed",
            mainPair?.Name ?? layout.MainState?.TransitionClip?.Name ?? layout.MainState?.Transition.ToString() ?? layout.Transition.ToString(),
            mainPair?.TotalSeconds ?? layout.MainState?.Seconds ?? layout.TransitionSeconds);
        foreach (var state in layout.States.Take(11))
        {
            var pair = layout.StateTransitionRuleFor(layout.ActiveStateId, state.Id)?.Clip;
            AddStateChip(layout, state.Id, state.Name,
                pair is { } pairClip
                    ? $"Take {state.Name} with the selected transition “{pairClip.Name}” over {pairClip.TotalSeconds:0.##}s"
                    : state.TransitionClip is { } custom
                        ? $"Take {state.Name} with its own custom animation “{custom.Name}” over {state.Seconds:0.##}s"
                        : $"Take {state.Name} with its own {state.Transition} hand-over over {state.Seconds:0.##}s",
                pair?.Name ?? state.TransitionClip?.Name ?? state.Transition.ToString(),
                pair?.TotalSeconds ?? state.Seconds);
        }
        if (layout.States.Count == 0 && layout.MainState is null)
            StatePanel.Children.Add(new TextBlock
            {
                Text = "No states yet — add looks and transitions in Display Studio",
                FontSize = 9, Foreground = new SolidColorBrush(Color.FromRgb(0x5C, 0x6B, 0x7E)),
                VerticalAlignment = VerticalAlignment.Center
            });
    }

    /// <summary>Collapses the state chips, leaving the layer and group rows in view.</summary>
    void StateCollapse_Click(object sender, RoutedEventArgs e)
    {
        if (StatePanel is null || StateChevron is null) return;
        var show = StatePanel.Visibility != Visibility.Visible;
        StatePanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        StateChevron.Text = show ? "▾" : "▸";
        StateCollapseButton.ToolTip = show ? "Collapse the layout states" : "Show the layout states";
    }

    bool _partMotionLoading;

    /// <summary>
    /// How a layer or group leaves and arrives. Every built-in hand-over is listed as a template,
    /// and every clip saved in the Transition Builder joins it, so a part can move exactly like a
    /// whole layout or a saved state.
    /// </summary>
    List<TransitionChoice> PartChoices()
    {
        var choices = new List<TransitionChoice>(Transitions);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var clip in _catalog.Transitions.Where(clip => clip is not null && !clip.IsEmpty))
        {
            if (!seen.Add(clip.Id)) continue;
            choices.Add(new TransitionChoice(LayoutTransition.Fade, $"Custom · {clip.Name}", clip));
        }
        return choices;
    }

    static TransitionChoice MatchPart(IReadOnlyList<TransitionChoice> choices, LayoutMotion? motion)
    {
        if (motion is null) return choices[0];
        var match = motion.Clip is { } clip
            ? choices.FirstOrDefault(choice => choice.Clip is not null
                && string.Equals(choice.Clip.Id, clip.Id, StringComparison.OrdinalIgnoreCase))
            : choices.FirstOrDefault(choice => choice.Clip is null && choice.Kind == motion.Transition);
        return match ?? choices[0];
    }

    /// <summary>Fills both part pickers and their lengths from the layout, without writing back.</summary>
    void RefreshPartMotions(ScorebugLayout layout)
    {
        if (PartOffBox is null || PartOnBox is null) return;
        var choices = PartChoices();
        _partMotionLoading = true;
        try
        {
            PartOffBox.ItemsSource = choices;
            PartOnBox.ItemsSource = choices;
            PartOffBox.SelectedItem = MatchPart(choices, layout.PartOff);
            PartOnBox.SelectedItem = MatchPart(choices, layout.PartOn);
            ShowPartSeconds(PartOffSecondsBox, layout.PartOff);
            ShowPartSeconds(PartOnSecondsBox, layout.PartOn);
        }
        finally { _partMotionLoading = false; }
        PartOffBox.ToolTip = $"How a part leaves the board · {(layout.PartOff?.Label ?? "Dissolve")}";
        PartOnBox.ToolTip = $"How a part arrives back · {(layout.PartOn?.Label ?? "Dissolve")}";
    }

    /// <summary>
    /// Shows one part motion's length. A preset takes whatever the operator types; a custom clip
    /// carries its own length, so its number is shown read-only rather than typed over.
    /// </summary>
    void ShowPartSeconds(TextBox? box, LayoutMotion? motion)
    {
        if (box is null) return;
        var clip = motion?.Clip is not null;
        var text = (motion?.Seconds ?? 0.3).ToString("0.##");
        if (!box.IsKeyboardFocusWithin && !string.Equals(box.Text, text, StringComparison.Ordinal))
            box.Text = text;
        box.IsEnabled = !clip;
        box.ToolTip = clip
            ? "A custom animation carries its own length"
            : "Seconds this part motion takes: 0 cuts, 5 is a slow dissolve";
    }

    /// <summary>The length typed beside a picker, or the motion's own value when it is not a number.</summary>
    static double PartSeconds(TextBox? box, double fallback) =>
        box is not null && double.TryParse(box.Text.Trim(), out var seconds)
            ? Math.Clamp(seconds, 0, 5)
            : Math.Clamp(double.IsFinite(fallback) ? fallback : 0.35, 0, 5);

    /// <summary>The motion a chip is about to use, for the status line.</summary>
    string PartMotionLabel(bool leave) =>
        ((leave ? PartOffBox : PartOnBox)?.SelectedItem as TransitionChoice)?.Label ?? "Dissolve";

    /// <summary>
    /// Choosing a part motion writes it to the layout, so the next layer chip uses it, every output
    /// follows it, and the show keeps it — a part motion is part of the design, not of one click.
    /// </summary>
    void PartMotion_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_partMotionLoading) return;
        if ((sender as ComboBox)?.SelectedItem is not TransitionChoice choice) return;
        if (_stateLayoutId.Length == 0 || _catalog.FindLayout(_stateLayoutId) is not { } layout) return;
        var leave = ReferenceEquals(sender, PartOffBox);
        var box = leave ? PartOffSecondsBox : PartOnSecondsBox;
        // A custom clip carries its own length; a preset takes the number typed beside the picker,
        // so a slow dissolve or a half-second slide never needs the layout opened.
        var seconds = choice.Clip is { } clip ? clip.TotalSeconds
            : choice.Kind == LayoutTransition.Cut ? 0
            : PartSeconds(box, (leave ? layout.PartOff : layout.PartOn)?.Seconds ?? 0.35);
        _catalog.SetPartMotion(layout.Id, leave, choice.Kind, seconds, choice.Clip);
        _partMotionLoading = true;
        try { ShowPartSeconds(box, leave ? layout.PartOff : layout.PartOn); }
        finally { _partMotionLoading = false; }
        StatusText.Text = $"PART {(leave ? "OFF" : "ON")} · {choice.Label} · {seconds:0.##}s · click a layer chip to try it";
    }

    /// <summary>
    /// Types the length of a part motion. The number is stored as it is typed; the box is tidied to
    /// the stored length when it loses focus, so 10 becomes 5 without fighting the keystroke.
    /// </summary>
    void PartMotionSeconds_Changed(object sender, TextChangedEventArgs e)
    {
        if (_partMotionLoading) return;
        if (sender is not TextBox box) return;
        if (_stateLayoutId.Length == 0 || _catalog.FindLayout(_stateLayoutId) is not { } layout) return;
        var leave = ReferenceEquals(box, PartOffSecondsBox);
        var motion = leave ? layout.PartOff : layout.PartOn;
        // A custom clip owns its length; a number typed beside it would argue with the clip.
        if (motion is null || motion.Clip is not null) return;
        if (!double.TryParse(box.Text.Trim(), out var seconds)) return;
        seconds = Math.Clamp(seconds, 0, 5);
        if (Math.Abs(motion.Seconds - seconds) < 0.0001) return;
        _catalog.SetPartMotion(layout.Id, leave, motion.Transition, seconds, motion.Clip);
        StatusText.Text = $"PART {(leave ? "OFF" : "ON")} · {motion.Label} · {seconds:0.##}s · click a layer chip to try it";
    }

    /// <summary>Puts the stored length back after a value outside 0–5, or a blank box.</summary>
    void PartMotionSeconds_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_partMotionLoading || sender is not TextBox box) return;
        if (_stateLayoutId.Length == 0 || _catalog.FindLayout(_stateLayoutId) is not { } layout) return;
        var motion = ReferenceEquals(box, PartOffSecondsBox) ? layout.PartOff : layout.PartOn;
        _partMotionLoading = true;
        try { box.Text = (motion?.Seconds ?? 0.3).ToString("0.##"); }
        finally { _partMotionLoading = false; }
    }

    /// <summary>One chip per look. The hand-over named in the tooltip is the one it arrives with.</summary>
    void AddStateChip(ScorebugLayout layout, string stateId, string name, string tip, string transition, double seconds)
    {
        var id = stateId;
        var label = name;
        var button = new Button { Content = label, ToolTip = tip, Opacity = 1 };
        button.SetResourceReference(StyleProperty, "LayerChip");
        button.Click += (_, _) =>
        {
            // Stage the look in the preview monitor. TAKE is what puts it on the programme bus,
            // matching the way every other source is previewed before it is taken.
            _previewStateId = id;
            _previewStateLayoutId = layout.Id;
            // Choosing a state plays its cue, so the operator hears it before the take goes to air.
            CueSounds.Play(layout.StateFor(id)?.SoundPath);
            StatusText.Text = $"STATE · {label} in preview · press TAKE to put it on air · {transition} {seconds:0.##}s";
            Refresh();
            CaptureLivePreview();
        };
        StatePanel.Children.Add(button);
    }

    ImageSource Thumbnail(ScorebugLayout layout, int width, int height)
    {
        // The signature covers the effective look (including conditional rules) and every visual
        // property a thumbnail depends on, so a rule turning a layer red makes a new still while an
        // untouched one is free after the first render.
        var displayId = _displayId ?? "";
        var effective = _automation?.Effective(displayId, layout) ?? layout;
        string key;
        try { key = $"{layout.Id}|{width}x{height}|{System.Text.Json.JsonSerializer.Serialize(effective)}"; }
        catch { key = $"{layout.Id}|{width}x{height}"; }
        if (_thumbnails.TryGetValue(key, out var cached)) return cached;
        try
        {
            var view = new ScorebugCanvasView(_catalog, _engine, stateProvider: () => _engine.State,
                playback: null, layoutProvider: () => layout, displayId: displayId, automation: _automation)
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
            if (_thumbnails.Count > 160) _thumbnails.Clear();
            _thumbnails[key] = bitmap;
            return bitmap;
        }
        catch { return new DrawingImage(); }
    }

    void MultiviewPrev_Click(object sender, RoutedEventArgs e)
    {
        _multiviewPage = Math.Max(0, _multiviewPage - 1);
        Refresh();
    }

    void MultiviewNext_Click(object sender, RoutedEventArgs e)
    {
        _multiviewPage++;
        Refresh();
    }

    void MoveLayoutUp_Click(object sender, RoutedEventArgs e) => MovePreview(-1);
    void MoveLayoutDown_Click(object sender, RoutedEventArgs e) => MovePreview(1);

    void MovePreview(int delta)
    {
        var display = _catalog.FindDisplay(_displayId) ?? _catalog.ActiveDisplay;
        var target = _previewIndex + delta;
        if (target < 0 || target >= display.Layouts.Count) return;
        var name = display.Layouts[_previewIndex].Name;
        if (!_catalog.MoveLayout(_previewIndex, target, display.Id)) return;
        _previewIndex = target;
        StatusText.Text = $"SWITCH ORDER · {name} moved to {target + 1} of {display.Layouts.Count}";
        Refresh();
        CaptureLivePreview();
    }

    void AddDisplay_Click(object sender, RoutedEventArgs e)
    {
        var index = _catalog.AddDisplay($"Display {_catalog.Displays.Count + 1}");
        _displayPinned = true;
        _displayId = _catalog.Displays[index].Id;
        _previewIndex = 0;
        _multiviewPage = 0;
        Refresh();
        CaptureLivePreview();
        StatusText.Text = $"LIVE SWITCH · added {_catalog.Displays[index].Name} · choose it from the display list to preview";
    }

    void RefreshGameData()
    {
        GameDataPanel.Children.Clear();
        var state = _engine.State;
        void Add(string label, string value)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var name = new TextBlock { Text = label, FontSize = 9, Foreground = new SolidColorBrush(Color.FromRgb(0x7C, 0x8A, 0x9C)) };
            var text = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(value) ? "—" : value, FontSize = 9,
                Foreground = new SolidColorBrush(Color.FromRgb(0xE6, 0xEE, 0xF7)), TextAlignment = TextAlignment.Right,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            DockPanel.SetDock(text, Dock.Right);
            row.Children.Add(text);
            row.Children.Add(name);
            GameDataPanel.Children.Add(row);
        }
        Add("Game", string.IsNullOrWhiteSpace(state.GameName) ? _engine.Sport.Name : state.GameName);
        Add("Matchup", $"{state.AwayTeam} @ {state.HomeTeam}");
        Add("Score", $"{state.AwayAbbreviation} {state.AwayScore} · {state.HomeAbbreviation} {state.HomeScore}");
        Add("Clock", $"{GameEngine.FormatClock(state.ClockSeconds, ClockStyle.Padded)} · {PeriodDisplay.Format(state)}");
        Add("Play clock", GameEngine.FormatClock(state.PlayClockSeconds));
        Add("Timeout clock", GameEngine.FormatClock(state.TimeoutClockSeconds));
        Add("Possession", state.HomePossession ? state.HomeTeam : state.AwayTeam);
        Add("Timeouts", $"{state.AwayAbbreviation} {state.AwayTimeouts} · {state.HomeAbbreviation} {state.HomeTimeouts}");
        Add("Records", $"{state.AwayAbbreviation} {state.AwayRecord} · {state.HomeAbbreviation} {state.HomeRecord}");
        Add("Rankings", $"{state.AwayAbbreviation} {state.AwayRanking} · {state.HomeAbbreviation} {state.HomeRanking}");
        if (state.SportId == "football")
        {
            Add("Down & distance", $"Down {state.Down} · {state.YardsToGo} to go");
            Add("Ball spot", $"{(state.BallOnHomeSide ? state.HomeAbbreviation : state.AwayAbbreviation)} {state.YardsToGoal}");
            Add("Yards", $"{state.AwayAbbreviation} {state.AwayYards} · {state.HomeAbbreviation} {state.HomeYards}");
            Add("Turnovers", $"{state.AwayAbbreviation} {state.AwayTurnovers} · {state.HomeAbbreviation} {state.HomeTurnovers}");
        }
        if (state.SportId == "basketball")
            Add("Fouls", $"{state.AwayAbbreviation} {state.AwayFouls} · {state.HomeAbbreviation} {state.HomeFouls}");
        if (state.SportId == "baseball")
            Add("Count", $"{state.Balls} balls · {state.Strikes} strikes · {state.Outs} outs");
        if (state.SportId == "baseball")
            Add("Hits", $"{state.AwayAbbreviation} {state.AwayHits} · {state.HomeAbbreviation} {state.HomeHits}");
        if (state.SportId == "soccer")
        {
            Add("Shots", $"{state.AwayAbbreviation} {state.AwayShots} · {state.HomeAbbreviation} {state.HomeShots}");
            Add("Corners", $"{state.AwayAbbreviation} {state.AwayCorners} · {state.HomeAbbreviation} {state.HomeCorners}");
            Add("Cards", $"Y {state.AwayYellowCards + state.HomeYellowCards} · R {state.AwayRedCards + state.HomeRedCards}");
        }
        Add("Penalty", state.PenaltyActive ? $"{state.PenaltyType} · {(state.PenaltyHome ? state.HomeAbbreviation : state.AwayAbbreviation)}" : "None");
        if (state.HomePlayer is { } home)
            Add("Home player", $"#{home.Number} {home.Name}" + (string.IsNullOrWhiteSpace(home.Position) ? "" : $" · {home.Position}"));
        if (state.AwayPlayer is { } away)
            Add("Away player", $"#{away.Number} {away.Name}" + (string.IsNullOrWhiteSpace(away.Position) ? "" : $" · {away.Position}"));
        foreach (var stat in state.Stats)
            Add(stat.Name, stat.Display);
        foreach (var control in state.Controls)
            Add(control.Label, control.Display(SportValues.Read(state, control.Id)));
    }

    void Display_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || DisplayBox.SelectedItem is not DisplayChoice choice) return;
        var index = _catalog.Displays.FindIndex(display => string.Equals(display.Id, choice.Id, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return;
        _displayPinned = true;
        _displayId = choice.Id;
        _previewIndex = _catalog.Displays[index].PublishedIndex;
        _multiviewPage = 0;
        Refresh();
        CaptureLivePreview();
        StatusText.Text = $"LIVE SWITCH · switching layouts on {_catalog.Displays[index].Name}";
    }

    /// <summary>
    /// The transition list is the built-in presets plus every hand-over saved in the Transition
    /// Builder, so a custom wipe is one pick away on the switcher rather than only on a layout.
    /// A hand-over saved on a layout is listed too, so it can be taken live without opening the
    /// studio.
    /// </summary>
    void RefreshTransitions()
    {
        var selected = TransitionBox.SelectedItem as TransitionChoice;
        var choices = new List<TransitionChoice>(Transitions);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string Label(MotionClip clip) => $"Custom · {clip.Name}";
        foreach (var clip in _catalog.Transitions.Where(clip => clip is not null && !clip.IsEmpty))
        {
            if (!seen.Add(clip.Id)) continue;
            choices.Add(new TransitionChoice(LayoutTransition.Fade, Label(clip), clip));
        }
        foreach (var layout in _catalog.Displays.SelectMany(display => display.Layouts))
        {
            if (layout.TransitionClip is not { Kind: MotionKind.Transition } clip || clip.IsEmpty) continue;
            if (!seen.Add(clip.Id)) continue;
            choices.Add(new TransitionChoice(LayoutTransition.Fade,
                $"Layout · {layout.Name}", clip));
        }
        // Video hand-overs made from a media clip. Choosing one takes the clip's own mark in, cut
        // beat and chroma keys with it, so the switcher needs no per-take setup.
        foreach (var video in _catalog.VideoTransitions.Concat(_catalog.VideoAnimations))
        {
            if (video is null || string.IsNullOrWhiteSpace(video.Path)) continue;
            if (!seen.Add($"video:{video.Id}")) continue;
            // The entry's tag is its own field, so the list can say which output it belongs to.
            var kind = _catalog.VideoAnimations.Any(item => string.Equals(item.Id, video.Id, StringComparison.OrdinalIgnoreCase))
                ? "Video animation" : "Video";
            var attachment = VideoTransitionWindow.AttachmentLabel(video, _catalog);
            var tag = string.IsNullOrWhiteSpace(video.Tag) || video.Attachment == VideoAttachmentKind.Tag ? "" : $" · tag {video.Tag}";
            choices.Add(new TransitionChoice(LayoutTransition.Fade,
                $"{kind} · {video.Name} · {attachment}{tag}",
                null, video));
        }
        var signature = string.Join("|", choices.Select(choice => choice.Label));
        if (signature == _transitionSignature && TransitionBox.Items.Count == choices.Count) return;
        _transitionSignature = signature;
        var wasRefreshing = _refreshing;
        _refreshing = true;
        try
        {
            TransitionBox.ItemsSource = choices;
            TransitionBox.SelectedItem = choices.FirstOrDefault(choice => choice.Label == selected?.Label)
                ?? choices[Math.Min(1, choices.Count - 1)];
        }
        finally { _refreshing = wasRefreshing; }
    }

    string _transitionSignature = "";

    void Transition_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing) SwitchStatus.Text = TransitionBox.SelectedItem switch
        {
            TransitionChoice { Video: { } video } => $"Video hand-over “{video.Name}” selected · starts at {video.MarkInSeconds:0.##}s. TAKE publishes the preview.",
            TransitionChoice { Clip: { } clip } => $"Custom transition “{clip.Name}” selected. TAKE publishes the preview.",
            _ => "Transition selected. TAKE publishes the preview."
        };
    }

    void Duration_Changed(object sender, TextChangedEventArgs e)
    {
        // Half-typed values are ignored; the button reads the field when it fires.
    }

    /// <summary>Stages one layer's new visibility in the preview monitor.</summary>
    void StageLayer(string layoutId, string elementId, bool visible)
    {
        _previewStateId = null;
        _previewStateLayoutId = "";
        if (!string.Equals(_previewLayerLayoutId, layoutId, StringComparison.OrdinalIgnoreCase))
        {
            _previewLayers.Clear();
            _previewLayerLayoutId = layoutId;
        }
        _previewLayers[elementId] = visible;
    }

    /// <summary>The visibility a layer is staged to have, or null when it was not touched.</summary>
    bool? PendingVisibility(string layoutId, string elementId) =>
        string.Equals(_previewLayerLayoutId, layoutId, StringComparison.OrdinalIgnoreCase)
        && _previewLayers.TryGetValue(elementId, out var staged) ? staged : null;

    /// <summary>What the preview monitor shows for one layer: staged value first.</summary>
    bool Effective(string layoutId, string elementId, bool stored) =>
        PendingVisibility(layoutId, elementId) ?? stored;

    /// <summary>
    /// Publishes every staged layer of this layout as one take, through the part motion, and plays
    /// the layer's own sound when it leaves. True when at least one layer changed.
    /// </summary>
    bool ApplyPreviewLayers(ScorebugLayout layout)
    {
        if (_previewLayers.Count == 0
            || !string.Equals(_previewLayerLayoutId, layout.Id, StringComparison.OrdinalIgnoreCase)) return false;
        var changes = _previewLayers.ToArray();
        _previewLayers.Clear();
        _previewLayerLayoutId = "";
        var current = _catalog.FindLayout(layout.Id);
        var leaving = new List<(string Id, string Sound)>();
        var arriving = new List<string>();
        foreach (var change in changes)
        {
            var target = current?.Elements.FirstOrDefault(item =>
                string.Equals(item.Id, change.Key, StringComparison.OrdinalIgnoreCase));
            if (target is null || target.Visible == change.Value) continue;
            if (target.Visible) leaving.Add((change.Key, target.LayerOffSoundPath ?? ""));
            else arriving.Add(change.Key);
        }
        if (leaving.Count == 0 && arriving.Count == 0) return false;
        // Every member of a group is one publish: one serial, one save and one hand-over instead
        // of a burst of rebuilds that cancel each other's animation.
        if (leaving.Count > 0) PublishPartGroup(layout.Id, true, leaving.Select(member => member.Id));
        // The sound belongs to the layer leaving the board, not to it coming back.
        foreach (var member in leaving) CueSounds.Play(member.Sound);
        if (arriving.Count > 0) PublishPartGroup(layout.Id, false, arriving);
        return true;
    }

    /// <summary>
    /// Publishes every staged live layout object change as one take: each layout object gets its
    /// chosen source layout through the layout's normal part motion. True when at least one
    /// layout object changed.
    /// </summary>
    bool ApplyPreviewLayoutObjects(ScorebugLayout layout)
    {
        if (_previewObjects.Count == 0
            || !string.Equals(_previewObjectLayoutId, layout.Id, StringComparison.OrdinalIgnoreCase)) return false;
        var changes = _previewObjects.ToArray();
        _previewObjects.Clear();
        _previewObjectLayoutId = "";
        var current = _catalog.FindLayout(layout.Id);
        var changed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var change in changes)
        {
            var target = current?.Elements.FirstOrDefault(item =>
                string.Equals(item.Id, change.Key, StringComparison.OrdinalIgnoreCase)
                && item.Kind == ScorebugElementKind.Layout);
            if (target is null) continue;
            if (string.Equals(target.NestedLayoutId, change.Value, StringComparison.OrdinalIgnoreCase)) continue;
            if (_catalog.FindLayout(change.Value) is null) continue;
            if (_catalog.WouldCreateLayoutCycle(layout.Id, change.Value)) continue;
            changed[change.Key] = change.Value;
        }
        if (changed.Count == 0) return false;
        void Edit(ScorebugLayout edit)
        {
            foreach (var item in edit.Elements.Where(candidate =>
                candidate.Kind == ScorebugElementKind.Layout && changed.ContainsKey(candidate.Id)))
                item.NestedLayoutId = changed[item.Id];
        }
        if (!_catalog.PublishPartChanges(layout.Id, false, Edit)) _catalog.UpdateLayout(layout.Id, Edit);
        return true;
    }

    void PublishPartGroup(string layoutId, bool leave, IEnumerable<string> elementIds)
    {
        var ids = new HashSet<string>(elementIds, StringComparer.OrdinalIgnoreCase);
        var wanted = !leave;
        void Edit(ScorebugLayout edit)
        {
            foreach (var item in edit.Elements.Where(candidate => ids.Contains(candidate.Id)))
                item.Visible = wanted;
        }
        if (!_catalog.PublishPartChanges(layoutId, leave, Edit)) _catalog.UpdateLayout(layoutId, Edit);
    }

    /// <summary>This window's own keys: take, cut, step the preview and update output.</summary>
    bool RunWindowShortcut(string action)
    {
        switch (action)
        {
            case "switch.take": Take(_previewIndex); return true;
            case "switch.cut": Publish(_previewIndex, cut: true); return true;
            case "switch.next": MovePreview(1); return true;
            case "switch.previous": MovePreview(-1); return true;
            case "switch.update": Take(_previewIndex); return true;
            default: return false;
        }
    }

    void Take_Click(object sender, RoutedEventArgs e) => Take(_previewIndex);
    void Cut_Click(object sender, RoutedEventArgs e) => Publish(_previewIndex, cut: true);
    void UpdateOutput_Click(object sender, RoutedEventArgs e) => Take(_previewIndex);
    void Clear_Click(object sender, RoutedEventArgs e) => Publish(0, cut: true);

    void Take(int index)
    {
        var display = _catalog.FindDisplay(_displayId) ?? _catalog.ActiveDisplay;
        var layout = index >= 0 && index < display.Layouts.Count ? display.Layouts[index] : null;
        // Staged layers and live layout objects are published first, so a state take that
        // follows still wins.
        var layersTaken = layout is not null && ApplyPreviewLayers(layout);
        var objectsTaken = layout is not null && ApplyPreviewLayoutObjects(layout);
        // A staged state is applied for real here, with its own saved hand-over, and published.
        if (_previewStateId is { } stateId)
        {
            var sound = layout?.StateFor(stateId)?.SoundPath;
            _previewStateId = null;
            _previewStateLayoutId = "";
            if (layout is not null && _catalog.ApplyLayoutState(layout.Id, stateId))
            {
                _previewIndex = index;
                // The state's hand-over clip and its sound both belong to this take.
                CueSounds.Play(sound);
                StatusText.Text = $"TAKEN · {display.Name} · {layout.Name} · state on air";
                ScheduleRefresh(capturePreview: true);
                return;
            }
        }
        if (layersTaken || objectsTaken)
        {
            _previewIndex = index;
            var what = layersTaken && objectsTaken ? "layer and layout" : layersTaken ? "layer" : "layout";
            StatusText.Text = $"TAKEN · {display.Name} · {layout?.Name} · {what} change on air";
            ScheduleRefresh(capturePreview: true);
            return;
        }
        Publish(index, cut: false);
    }

    void Publish(int index, bool cut)
    {
        _previewStateId = null;
        _previewStateLayoutId = "";
        _previewLayers.Clear();
        _previewLayerLayoutId = "";
        _previewObjects.Clear();
        _previewObjectLayoutId = "";
        var display = _catalog.FindDisplay(_displayId) ?? _catalog.ActiveDisplay;
        if (index < 0 || index >= display.Layouts.Count) return;
        var transition = cut
            ? new TransitionChoice(LayoutTransition.Cut, "Cut")
            : TransitionBox.SelectedItem as TransitionChoice ?? Transitions[1];
        // A custom hand-over carries its own length; the duration box is for the built-in presets.
        double seconds;
        if (cut) seconds = 0;
        else if (transition.Clip is { } custom) seconds = custom.TotalSeconds;
        else if (transition.Video is { } chosenVideo && chosenVideo.LengthSeconds > chosenVideo.MarkInSeconds)
            seconds = chosenVideo.LengthSeconds - chosenVideo.MarkInSeconds;
        else seconds = double.TryParse(DurationInput.Text, out var value) ? Math.Clamp(value, 0, 5) : 0.5;
        var scene = new StoryboardScene
        {
            Name = display.Layouts[index].Name, LayoutId = display.Layouts[index].Id,
            Transition = transition.Kind, TransitionSeconds = seconds, TransitionClip = transition.Clip,
            TransitionVideo = transition.Video, ClearTransitionVideo = transition.Video is null
        };
        if (!_catalog.PublishStoryboardScene(scene)) return;
        // The layout can carry the sound of its own arrival.
        CueSounds.Play(display.Layouts[index].SwitchSoundPath);
        _previewIndex = index;
        SwitchStatus.Text = $"{display.Layouts[index].Name} is on air ({transition.Label}{(cut ? "" : $" · {seconds:0.##}s")}).";
        StatusText.Text = $"TAKEN · {display.Name} · {display.Layouts[index].Name}";
        ScheduleRefresh(capturePreview: true);
    }

    /// <summary>Publishes this window's preview display, layout and staged changes to the shared preview.</summary>
    void CaptureLivePreview()
    {
        if (PreviewSync.Updating) return;
        var displayId = _displayId ?? "";
        var previewIndex = _previewIndex;
        var stateId = _previewStateId;
        var stateLayoutId = _previewStateLayoutId;
        var layerLayoutId = _previewLayerLayoutId;
        var layers = new Dictionary<string, bool>(_previewLayers, StringComparer.OrdinalIgnoreCase);
        var objectLayoutId = _previewObjectLayoutId;
        var objects = new Dictionary<string, string>(_previewObjects, StringComparer.OrdinalIgnoreCase);
        PreviewSync.Update(() =>
        {
            PreviewSync.Shared.LiveDisplayId = displayId;
            PreviewSync.Shared.LivePreviewIndex = previewIndex;
            PreviewSync.Shared.LiveStateId = stateId;
            PreviewSync.Shared.LiveStateLayoutId = stateLayoutId;
            PreviewSync.Shared.LiveLayerLayoutId = layerLayoutId;
            PreviewSync.Shared.LiveLayers = layers;
            PreviewSync.Shared.LiveObjectLayoutId = objectLayoutId;
            PreviewSync.Shared.LiveObjects = objects;
        });
    }

    /// <summary>The current window's shared values as JSON: tile page, hand-over choice and duration.</summary>
    public string CaptureSharedWindowJson()
    {
        var state = new LiveSwitchSharedState
        {
            MultiviewPage = _multiviewPage,
            Transition = (TransitionBox?.SelectedItem as TransitionChoice)?.Label ?? "",
            TransitionSeconds = double.TryParse(DurationInput?.Text, out var seconds) && double.IsFinite(seconds)
                ? Math.Clamp(seconds, 0, 5) : 0.5
        };
        return JsonSerializer.Serialize(state);
    }

    /// <summary>Applies shared window values to every open Live Switch window.</summary>
    public static bool ApplySharedJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        LiveSwitchSharedState? state;
        try { state = JsonSerializer.Deserialize<LiveSwitchSharedState>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }); }
        catch { return false; }
        if (state is null) return false;
        foreach (var window in OpenWindows.ToArray()) window.ApplySharedWindowState(state, writeFile: false);
        return WriteSharedWindowState(json);
    }

    /// <summary>Captures the first open window or the saved file, for Work Together.</summary>
    public static string CaptureSharedJson()
    {
        var open = OpenWindows.FirstOrDefault(window => window.IsLoaded) ?? OpenWindows.FirstOrDefault();
        if (open is not null) return open.CaptureSharedWindowJson();
        try
        {
            var path = AppPaths.Combine("live-switch.json");
            return File.Exists(path) ? File.ReadAllText(path) : "";
        }
        catch { return ""; }
    }

    void ApplySharedWindowState(LiveSwitchSharedState state, bool writeFile = false)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => ApplySharedWindowState(state, writeFile))); return; }
        if (_closed) return;
        _multiviewPage = Math.Max(0, state.MultiviewPage);
        Refresh();
        if (TransitionBox is not null && !string.IsNullOrWhiteSpace(state.Transition))
        {
            var choice = TransitionBox.Items.OfType<TransitionChoice>()
                .FirstOrDefault(item => string.Equals(item.Label, state.Transition, StringComparison.OrdinalIgnoreCase));
            if (choice is not null) TransitionBox.SelectedItem = choice;
        }
        if (DurationInput is not null && double.IsFinite(state.TransitionSeconds))
            DurationInput.Text = Math.Clamp(state.TransitionSeconds, 0, 5).ToString("0.##", CultureInfo.InvariantCulture);
        if (writeFile) WriteSharedWindowState(CaptureSharedWindowJson());
    }

    void ApplySavedSharedWindowState()
    {
        try
        {
            var path = AppPaths.Combine("live-switch.json");
            if (!File.Exists(path)) return;
            var state = JsonSerializer.Deserialize<LiveSwitchSharedState>(File.ReadAllText(path),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (state is not null) ApplySharedWindowState(state);
        }
        catch { }
    }

    static bool WriteSharedWindowState(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            var path = AppPaths.Combine("live-switch.json");
            var folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
            var temp = path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, path, true);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Applies the shared preview to this Live Switch window without echoing it back out.</summary>
    void SharedPreviewChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(SharedPreviewChanged); return; }
        if (PreviewSync.LastChange == PreviewChange.Main) return;
        if (_refreshing) return;
        var shared = PreviewSync.Shared.Copy();
        if (shared.LiveDisplayId.Length == 0 && shared.LivePreviewIndex == 0
            && shared.LiveStateId is null && shared.LiveLayers.Count == 0 && shared.LiveLayerLayoutId.Length == 0
            && shared.LiveObjects.Count == 0 && shared.LiveObjectLayoutId.Length == 0)
            return;
        var changed = false;
        var display = _catalog.FindDisplay(shared.LiveDisplayId);
        if (display is not null && !string.Equals(display.Id, _displayId, StringComparison.OrdinalIgnoreCase))
        {
            // The operator chose the display to switch in this window: another surface updating the
            // shared preview must not steal that choice back.
            if (_displayPinned) return;
            _displayId = display.Id;
            _multiviewPage = 0;
            changed = true;
        }
        var current = _catalog.FindDisplay(_displayId) ?? _catalog.ActiveDisplay;
        if (current.Layouts.Count > 0)
        {
            var index = Math.Clamp(shared.LivePreviewIndex, 0, current.Layouts.Count - 1);
            if (index != _previewIndex) { _previewIndex = index; changed = true; }
        }
        if (!string.IsNullOrWhiteSpace(shared.LiveStateId))
        {
            if (!string.Equals(_previewStateId, shared.LiveStateId, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(_previewStateLayoutId, shared.LiveStateLayoutId, StringComparison.OrdinalIgnoreCase))
            {
                _previewStateId = shared.LiveStateId;
                _previewStateLayoutId = shared.LiveStateLayoutId;
                _previewLayers.Clear();
                _previewLayerLayoutId = "";
                changed = true;
            }
        }
        else if (_previewStateId is not null)
        {
            _previewStateId = null;
            _previewStateLayoutId = "";
            changed = true;
        }
        if (!string.IsNullOrWhiteSpace(shared.LiveLayerLayoutId) || shared.LiveLayers.Count > 0)
        {
            var sameLayers = string.Equals(_previewLayerLayoutId, shared.LiveLayerLayoutId, StringComparison.OrdinalIgnoreCase)
                && _previewLayers.Count == shared.LiveLayers.Count
                && shared.LiveLayers.All(pair => _previewLayers.TryGetValue(pair.Key, out var visible) && visible == pair.Value);
            if (!sameLayers)
            {
                _previewLayerLayoutId = shared.LiveLayerLayoutId;
                _previewLayers.Clear();
                foreach (var pair in shared.LiveLayers) _previewLayers[pair.Key] = pair.Value;
                changed = true;
            }
        }
        else if (_previewLayers.Count > 0 || _previewLayerLayoutId.Length > 0)
        {
            _previewLayers.Clear();
            _previewLayerLayoutId = "";
            changed = true;
        }
        if (!string.IsNullOrWhiteSpace(shared.LiveObjectLayoutId) || shared.LiveObjects.Count > 0)
        {
            var sameObjects = string.Equals(_previewObjectLayoutId, shared.LiveObjectLayoutId, StringComparison.OrdinalIgnoreCase)
                && _previewObjects.Count == shared.LiveObjects.Count
                && shared.LiveObjects.All(pair => _previewObjects.TryGetValue(pair.Key, out var target)
                    && string.Equals(target, pair.Value, StringComparison.OrdinalIgnoreCase));
            if (!sameObjects)
            {
                _previewObjectLayoutId = shared.LiveObjectLayoutId;
                _previewObjects.Clear();
                foreach (var pair in shared.LiveObjects) _previewObjects[pair.Key] = pair.Value;
                changed = true;
            }
        }
        else if (_previewObjects.Count > 0 || _previewObjectLayoutId.Length > 0)
        {
            _previewObjects.Clear();
            _previewObjectLayoutId = "";
            changed = true;
        }
        if (changed) Refresh();
    }
}
