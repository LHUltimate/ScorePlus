using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// The referee's review room: every camera live in a wall, a selected camera in a large replay, and
/// the game/play/stoppage clocks belonging to that exact recording position. Arrow keys move the
/// selection, Enter enlarges a camera, and Escape returns to the wall.
/// </summary>
public sealed class ReplayBoothWindow : Window
{
    readonly ReplayBoothController _booth;
    readonly UserPreferences _preferences;
    readonly UniformGrid _wallTiles = new() { Margin = new Thickness(6) };
    readonly Grid _wall = new() { Background = Brushes.Black, ClipToBounds = true };
    readonly Grid _bigView = new() { Background = Brushes.Black };
    readonly Image _bigImage = new() { Stretch = Stretch.Uniform };
    // Compare mode: a second angle at the same frame, blended over the first.
    readonly Image _compareImage = new() { Stretch = Stretch.Uniform, Opacity = 0.5, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    // Zoom and pan belong to the held frame, so they scale the picture layer, never the window.
    readonly Grid _pictureLayer = new();
    readonly ScaleTransform _zoomScale = new(1, 1);
    readonly TranslateTransform _zoomPan = new(0, 0);
    readonly Border _loupe = new()
    {
        Width = 168,
        Height = 96,
        BorderThickness = new Thickness(1),
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(12),
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed
    };
    bool _panning;
    Point _panStart;
    double _panXStart;
    double _panYStart;
    readonly Button _compareButton = new() { Content = "Compare", MinWidth = 74, Margin = new Thickness(0, 0, 4, 0), ToolTip = "Show a second angle at the same frame (C)" };
    readonly ComboBox _compareBox = new() { Width = 128, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "The angle compared against the big view" };
    readonly Slider _compareBlend = new() { Minimum = 0, Maximum = 100, Value = 50, Width = 108, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Blend between the big view and the compare angle" };
    readonly ComboBox _zoomPresetBox = new() { Width = 120, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Jump the view to where the question usually is" };
    readonly TextBlock _seekLabel = new()
    {
        Text = "seek 0 ms",
        FontSize = 10,
        FontFamily = new FontFamily("Consolas"),
        Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB4)),
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(8, 0, 0, 0),
        MinWidth = 92,
        TextAlignment = TextAlignment.Right,
        ToolTip = "Measured cost of the last shared seek across every angle"
    };
    // Saved replays: cuts collected from the marks, played to air with a tally and a cancel.
    readonly ComboBox _sequenceBox = new() { Width = 168, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly Button _sequencePlay = new() { Content = "Play replay", MinWidth = 96, Margin = new Thickness(0, 0, 4, 0) };
    readonly Button _sequenceCancel = new() { Content = "Cancel on air", MinWidth = 104, Margin = new Thickness(0, 0, 4, 0), Visibility = Visibility.Collapsed };
    readonly Button _sequenceAdd = new() { Content = "Add this cut", MinWidth = 96, Margin = new Thickness(0, 0, 4, 0), ToolTip = "Add the current angle and marked range as the next cut" };
    readonly Button _sequenceSave = new() { Content = "Save cut list", MinWidth = 100, Margin = new Thickness(0, 0, 4, 0) };
    readonly TextBox _sequenceName = new() { Width = 132, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0), ToolTip = "Name for the saved replay" };
    readonly TextBlock _sequenceTally = new() { FontSize = 10, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xD2, 0x66)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
    readonly TextBlock _cutCount = new() { FontSize = 10, Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB4)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
    readonly List<ReplaySequenceStep> _pendingSteps = [];
    TimelineStrip? _bigTimeline;
    TimelineStrip? _wallTimeline;
    bool _updatingCompare;
    string _sequenceSignature = "";
    string _compareSignature = "";
    readonly Border _bigNamePlate = new()
    {
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Bottom,
        Background = new SolidColorBrush(Color.FromArgb(0xD8, 0, 0, 0)),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(10, 5, 10, 5),
        Margin = new Thickness(14)
    };
    readonly TextBlock _bigName = new() { FontSize = 13, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
    readonly TextBlock _bigMeta = new() { FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0xB8, 0xC4, 0xD2)), Margin = new Thickness(0, 2, 0, 0) };
    readonly TextBlock _bigHint = new()
    {
        Text = "Waiting for the camera to record its first replay window…",
        FontSize = 13,
        Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA8, 0xB8)),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(28)
    };
    readonly Slider _scrub = new() { Name = "BigScrub", Minimum = 0, Maximum = 120, Margin = new Thickness(0, 2, 10, 2) };
    // The wall page carries its own scrubber on the same shared playhead, so a replay can be pulled
    // back without enlarging a camera first. Two sliders, one playhead: neither writes back over the
    // other while it is being dragged.
    readonly Slider _wallScrub = new() { Name = "WallScrub", Minimum = 0, Maximum = 120, Margin = new Thickness(0, 2, 10, 2) };
    readonly TextBlock _wallTime = new() { Text = "LIVE EDGE", FontSize = 11, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xD2, 0x66)), VerticalAlignment = VerticalAlignment.Center, MinWidth = 104 };
    readonly TextBlock _wallWindow = new() { Text = "2 MIN", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB4)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
    bool _updatingWallScrub;
    readonly TextBlock _timeLabel = new() { FontSize = 11, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xD2, 0x66)), VerticalAlignment = VerticalAlignment.Center, MinWidth = 104 };
    // Frame truth: every transport surface reads the same frame number, timecode and distance back
    // from the live edge, so a review can name the exact frame everyone is looking at.
    readonly TextBlock _frameLabel = new()
    {
        Text = "f 0 · 00:00:00:00",
        FontSize = 11,
        FontWeight = FontWeights.Bold,
        FontFamily = new FontFamily("Consolas"),
        Foreground = new SolidColorBrush(Color.FromRgb(0xB8, 0xC4, 0xD2)),
        VerticalAlignment = VerticalAlignment.Center,
        TextAlignment = TextAlignment.Right,
        MinWidth = 250,
        Margin = new Thickness(10, 0, 0, 0)
    };
    readonly TextBlock _wallFrameLabel = new()
    {
        Text = "f 0 · 00:00:00:00",
        FontSize = 10,
        FontWeight = FontWeights.Bold,
        FontFamily = new FontFamily("Consolas"),
        Foreground = new SolidColorBrush(Color.FromRgb(0xB8, 0xC4, 0xD2)),
        VerticalAlignment = VerticalAlignment.Center,
        TextAlignment = TextAlignment.Right,
        MinWidth = 210,
        Margin = new Thickness(10, 0, 0, 0)
    };
    readonly ComboBox _frameRateBox = new() { Width = 96, Margin = new Thickness(0, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    bool _updatingFrameRate;
    // J/L shuttle: each press within the ramp window doubles the distance, so a long review can be
    // pulled back without the picture ever leaving a real frame.
    int _shuttleDirection;
    double _shuttleSeconds = 1;
    DateTime _lastShuttle = DateTime.MinValue;
    readonly TextBlock _windowLabel = new() { Text = "2 MIN", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB4)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
    readonly StackPanel _stoppagePanel = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
    readonly TextBlock _stoppageValue = new() { Text = "0:00", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xD2, 0x66)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 8, 0), MinWidth = 38 };
    // A fixed width, not a minimum: Start and Stop are different lengths, and an auto-sized button
    // moved every control beside it each time the clock changed state.
    readonly Button _stoppageToggle = new() { Content = "Start", Width = 78, Margin = new Thickness(0, 0, 4, 0) };
    readonly Button _stoppageReset = new() { Content = "Reset", MinWidth = 58, Margin = new Thickness(0, 0, 4, 0) };
    readonly Button _stoppageMinus = new() { Content = "−30s", MinWidth = 52, Margin = new Thickness(0, 0, 4, 0) };
    readonly Button _stoppagePlus = new() { Content = "+30s", MinWidth = 52, Margin = new Thickness(0, 0, 4, 0) };
    readonly Slider _speedSlider = new() { Minimum = 0.1, Maximum = 2.0, Value = 1, Width = 150, Margin = new Thickness(8, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _speedText = new() { Text = "1.0×", FontSize = 11, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xD2, 0x66)), VerticalAlignment = VerticalAlignment.Center, MinWidth = 40 };
    // The show's replay hand-over: a clip played over the replay box, cut away at the chosen beat.
    readonly Button _switchVideoButton = new() { Content = "Choose…", MinWidth = 70, Margin = new Thickness(0, 0, 4, 0), ToolTip = "Pick a video to play as the switch when a replay goes on air" };
    readonly Button _switchVideoClear = new() { Content = "Clear", MinWidth = 54, Margin = new Thickness(0, 0, 10, 0), ToolTip = "Use the ordinary fade, slide or zoom instead of a video" };
    readonly TextBox _switchVideoCut = new() { Width = 44, Margin = new Thickness(6, 0, 8, 0), TextAlignment = TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
    readonly TextBlock _switchVideoName = new() { FontSize = 10, Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA8, 0xB8)), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 340 };
    // The replay's own arrival, independent of the clip: follow the camera, or pick a preset.
    readonly ComboBox _switchAnimationBox = new() { Width = 126, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBox _switchAnimationSeconds = new() { Width = 44, TextAlignment = TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
    bool _syncingSwitch;
    readonly StackPanel _wallCameraList = new();
    readonly ComboBox _wallColumnsBox = new() { Width = 130, Margin = new Thickness(0, 0, 0, 6) };
    bool _updatingLayout;
    int _wallColumns = 2;
    readonly Button _playButton = new() { Content = "Play", Width = 78 };
    readonly Button _markInButton = new() { Content = "Mark IN", MinWidth = 66, Margin = new Thickness(0, 0, 4, 0) };
    readonly Button _markOutButton = new() { Content = "Mark OUT", MinWidth = 70, Margin = new Thickness(0, 0, 4, 0) };
    readonly Button _saveReplayButton = new() { Content = "Save replay", MinWidth = 92, Margin = new Thickness(0, 0, 4, 0) };
    readonly Button _playSavedButton = new() { Content = "Play again", MinWidth = 84, Visibility = Visibility.Collapsed };
    readonly Slider _ratingSlider = new() { Minimum = 1, Maximum = 5, Value = 3, Width = 94, TickFrequency = 1, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _ratingText = new() { Text = "★★★☆☆", FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xD2, 0x66)), VerticalAlignment = VerticalAlignment.Center, MinWidth = 58 };
    readonly TextBox _tagsBox = new() { Text = "REPLAY, HIGHLIGHT", MinWidth = 180, VerticalContentAlignment = VerticalAlignment.Center };
    readonly TextBlock _markStatus = new() { FontSize = 10, Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB4)), VerticalAlignment = VerticalAlignment.Center };
    double? _markIn;
    double? _markOut;
    string _lastSavedReplay = "";
    readonly Button _backButton = new() { Content = "◀ Wall", MinWidth = 76, Margin = new Thickness(0, 0, 6, 0), Visibility = Visibility.Collapsed };
    // The Edit icon steps out of the way after five still seconds so the review picture stays
    // clean, and returns on the first mouse move. Only the icon fades: the transport stays ready.
    readonly Button _editButton = new() { Content = "✎ Edit", MinWidth = 72, Margin = new Thickness(0, 0, 6, 0), ToolTip = "Edit the booth's labels and wall options" };
    readonly DispatcherTimer _editIdle = new() { Interval = TimeSpan.FromSeconds(5) };
    bool _editVisible = true;
    readonly CheckBox _labelsCheck = new() { Content = "Show camera names on the bottom corner", IsChecked = true };
    readonly Border _editor = new() { Visibility = Visibility.Collapsed, Padding = new Thickness(10, 7, 10, 7) };
    readonly Border _transportBar = new() { Padding = new Thickness(12, 8, 12, 10) };
    readonly TextBlock _status = new() { FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA8, 0xB8)), TextWrapping = TextWrapping.Wrap };
    // USB gamepad / joystick replay input. The shared reader is owned by ReplayControllerInput;
    // this window attaches while open and shows its toggle and device status in the header.
    readonly CheckBox _controllerToggle = new()
    {
        Content = "GAMEPAD", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0),
        ToolTip = ReplayControllerInput.MappingText
    };
    readonly TextBlock _controllerStatus = new()
    {
        Text = "Replay controller", FontSize = 10, VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 8, 0), MaxWidth = 240, TextTrimming = TextTrimming.CharacterEllipsis,
        Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB4))
    };
    bool _syncingController;
    double _lastControllerJogAt;
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(200) };
    int _selectedIndex = -2;
    readonly Dictionary<int, Image> _tileImages = [];
    readonly Dictionary<int, Border> _tileBorders = [];
    bool _expanded;
    bool _editing;
    bool _updatingScrub;
    string _cameraSignature = "";
    // Stage 2: frame-anchored telestration over the held/playing picture.
    readonly TelestrationLayer _telestration = new()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch,
        DrawEnabled = false
    };
    TelestrationToolbar? _telestrationToolbar;
    readonly Button _drawButton = new() { Content = "Draw", MinWidth = 74, Margin = new Thickness(0, 0, 6, 0), ToolTip = "Turn the telestration pointer on and off (the transport stays usable while drawing)" };
    readonly Button _exportAnnotatedButton = new() { Content = "Export annotated clip", MinWidth = 138, Margin = new Thickness(0, 0, 6, 0), ToolTip = "Burn the drawing into the saved replay clip and keep the drawing data beside it" };
    readonly Button _presenterAButton = new() { Content = "P1", MinWidth = 42, Margin = new Thickness(0, 0, 4, 0), ToolTip = "Draw as presenter 1" };
    readonly Button _presenterBButton = new() { Content = "P2", MinWidth = 42, Margin = new Thickness(0, 0, 4, 0), ToolTip = "Draw as presenter 2" };
    readonly TextBox _presenterANameBox = new() { Width = 84, Height = 32, MinHeight = 32, FontSize = 11, Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Presenter 1 name" };
    readonly TextBox _presenterBNameBox = new() { Width = 84, Height = 32, MinHeight = 32, FontSize = 11, Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Presenter 2 name" };
    string _activePresenter = "A";
    string _presenterAColor = "#FFFFD400";
    string _presenterBColor = "#FF22D3EE";
    string _annotationKey = "";
    string _activeAnnotationClip = "";
    AnnotationDocument? _remoteClipDocument;
    double _activeClipDuration;
    double _lastSavedMarkIn;
    double _lastSavedDuration;
    bool _syncingPresenters;
    bool _publishingAnnotations;

    /// <summary>One entry in the booth's switch-animation picker. "Camera" follows the source camera.</summary>
    sealed record SwitchAnimationOption(string Key, string Label)
    {
        public override string ToString() => Label;
    }

    public ReplayBoothWindow(ReplayBoothController booth, UserPreferences preferences)
    {
        _booth = booth;
        _preferences = preferences;
        PreviewSync.Changed += PreviewChanged;
        _telestration.Changed += OnTelestrationChanged;
        _telestration.StateChanged += OnTelestrationStateChanged;
        _telestration.Status += message => _status.Text = message;
        _presenterANameBox.Text = "Operator";
        _presenterBNameBox.Text = "Guest";
        _presenterANameBox.TextChanged += (_, _) => PresenterNameChanged();
        _presenterBNameBox.TextChanged += (_, _) => PresenterNameChanged();
        Title = "ScorePlus — Replay Booth";
        Width = 1340;
        Height = 860;
        MinWidth = 720;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Brushes.Black;
        Foreground = Brushes.White;
        ScreenFit.Track(this);

        _booth.Activate();
        ReplayLiveReload.Changed += OnReplayLiveReload;
        try
        {
            _scrub.Style = (Style)Application.Current.FindResource("ReplayTransportSlider");
            _scrub.Maximum = Math.Max(1, CameraFeed.ReplayWindowSeconds);
            _wallScrub.Style = (Style)Application.Current.FindResource("ReplayTransportSlider");
            _wallScrub.Maximum = Math.Max(1, CameraFeed.ReplayWindowSeconds);
        }
        catch { }
        _windowLabel.Text = WindowLabel();
        _wallWindow.Text = WindowLabel();
        _labelsCheck.IsChecked = _booth.ShowLabels;
        _labelsCheck.Checked += (_, _) => SetLabels(true);
        _labelsCheck.Unchecked += (_, _) => SetLabels(false);
        _speedSlider.Value = _booth.Speed;
        _speedText.Text = $"{_booth.Speed:0.0}×";
        _speedSlider.ValueChanged += (_, e) =>
        {
            _booth.Speed = e.NewValue;
            _speedText.Text = $"{_booth.Speed:0.0}×";
        };
        _syncingController = true;
        _controllerToggle.IsChecked = ReplayControllerInput.Shared.IsEnabled;
        _syncingController = false;
        _controllerToggle.Checked += (_, _) => ControllerToggleChanged();
        _controllerToggle.Unchecked += (_, _) => ControllerToggleChanged();
        _controllerToggle.ToolTip = ReplayControllerInput.MappingText;
        _controllerStatus.ToolTip = ReplayControllerInput.MappingText;
        ReplayControllerInput.Shared.StatusChanged += OnControllerStatus;
        OnControllerStatus(ReplayControllerInput.Shared.DeviceSummary);
        ReplayControllerInput.Shared.Attach(this, HandleControllerAction);
        Activated += (_, _) =>
        {
            ReplayControllerInput.Shared.Activate(this);
            ReplayControllerInput.Shared.RefreshIfEmpty();
            OnControllerStatus(ReplayControllerInput.Shared.DeviceSummary);
        };
        _switchVideoButton.Click += (_, _) => ChooseSwitchVideo();
        _switchVideoClear.Click += (_, _) => SetSwitchVideo(string.Empty);
        _switchVideoCut.LostFocus += (_, _) => CommitSwitchCut();
        _switchVideoCut.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            CommitSwitchCut();
            Keyboard.ClearFocus();
        };
        _switchAnimationBox.ItemsSource = new[]
        {
            new SwitchAnimationOption("Camera", "Follow camera"),
            new SwitchAnimationOption("Cut", "Cut"),
            new SwitchAnimationOption("Fade", "Dissolve"),
            new SwitchAnimationOption("CrossFade", "Cross fade"),
            new SwitchAnimationOption("Slide", "Slide"),
            new SwitchAnimationOption("Zoom", "Zoom"),
            new SwitchAnimationOption("DoorOpen", "Door opening"),
            new SwitchAnimationOption("DoorClose", "Door closing"),
            new SwitchAnimationOption("Flip", "Flip"),
            new SwitchAnimationOption("Wipe", "Wipe")
        };
        _switchAnimationBox.SelectionChanged += (_, _) =>
        {
            if (_syncingSwitch || _switchAnimationBox.SelectedItem is not SwitchAnimationOption option) return;
            _preferences.ReplaySwitchTransition = option.Key;
            SaveSwitchPreferences();
            _status.Text = option.Key == "Camera"
                ? "REPLAY SWITCH · follows the camera"
                : $"REPLAY SWITCH · {option.Label}";
        };
        _switchAnimationSeconds.LostFocus += (_, _) => CommitSwitchAnimationSeconds();
        _switchAnimationSeconds.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            CommitSwitchAnimationSeconds();
            Keyboard.ClearFocus();
        };
        SyncSwitchVideo();
        Content = BuildChrome();
        BuildBigView();
        _booth.RefreshCameras();
        RenderWall();
        ThemeManager.Apply(this, preferences.Theme);
        Palette();
        // A saved replay that ends or is cancelled says so once, and stops its tally.
        _booth.SequenceEnded += message =>
        {
            _status.Text = message;
            RefreshSequences();
            RefreshUi();
        };

        _tick.Tick += (_, _) => RefreshUi();
        _tick.Start();
        Closed += (_, _) =>
        {
            try { _telestration.Save(); } catch { }
            AnnotationRemote.Clear();
            ReplayLiveReload.Changed -= OnReplayLiveReload;
            PreviewSync.Changed -= PreviewChanged;
            _telestration.Changed -= OnTelestrationChanged;
            _telestration.StateChanged -= OnTelestrationStateChanged;
            ReplayControllerInput.Shared.StatusChanged -= OnControllerStatus;
            ReplayControllerInput.Shared.Detach(this);
            _tick.Stop();
            _editIdle.Stop();
        };
        // Any mouse movement over the booth wakes the Edit icon and restarts the still timer.
        PreviewMouseMove += (_, _) => WakeEditIcon();
        PreviewMouseDown += (_, _) => WakeEditIcon();
        _editIdle.Tick += (_, _) => FadeEditIcon(0);
        Loaded += (_, _) =>
        {
            Palette();
            Focus();
            RefreshUi();
            WakeEditIcon();
            ReplayControllerInput.Shared.RefreshIfEmpty();
            OnControllerStatus(ReplayControllerInput.Shared.DeviceSummary);
        };
    }

    UIElement BuildChrome()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new DockPanel { Margin = new Thickness(14, 11, 14, 7), LastChildFill = true };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _editButton.Click += (_, _) => ToggleEditing();
        var refresh = new Button { Content = "Refresh recordings", Margin = new Thickness(0, 0, 6, 0), ToolTip = "Pick up the newest recorded camera segments now" };
        refresh.Click += (_, _) =>
        {
            if (_booth.RefreshBuffer()) { _status.Text = "RECORDINGS REFRESHED · " + _booth.SelectedLabel; RefreshUi(); }
            else _status.Text = "STILL RECORDING · no finished camera clip yet";
        };
        _backButton.Click += (_, _) => ToggleExpanded(false);
        actions.Children.Add(_backButton);
        actions.Children.Add(_editButton);
        actions.Children.Add(_controllerStatus);
        actions.Children.Add(_controllerToggle);
        actions.Children.Add(refresh);
        actions.Children.Add(_stoppagePanel);
        DockPanel.SetDock(actions, Dock.Right);
        header.Children.Add(actions);
        var title = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(new TextBlock { Text = "REPLAY BOOTH", FontSize = 15, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
        title.Children.Add(new TextBlock
        {
            Text = "  ·  ARROWS SELECT  ·  ENTER ENLARGE  ·  ESC WALL",
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB4)),
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(title);

        var editorPanel = new DockPanel { LastChildFill = true };
        _editor.Child = editorPanel;
        var done = new Button { Content = "✓ Done", MinWidth = 70, Margin = new Thickness(8, 0, 0, 0) };
        done.Click += (_, _) => ToggleEditing();
        DockPanel.SetDock(done, Dock.Right);
        editorPanel.Children.Add(done);
        // The booth owns this layout, separately from the multiview wall: its own column count,
        // its own camera order, and its own set of hidden cameras.
        var editorStack = new StackPanel();
        editorStack.Children.Add(_labelsCheck);
        // The capture rate every frame number is counted in. It lives with the desk's own settings,
        // so changing it never rewrites the operator's preferences file.
        var rateRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 0) };
        rateRow.Children.Add(new TextBlock
        {
            Text = "FRAME RATE",
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB4)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        });
        _frameRateBox.ItemsSource = ReplayBoothController.FrameRates;
        _frameRateBox.SelectedItem = _booth.FrameRate;
        _frameRateBox.SelectionChanged += (_, _) =>
        {
            if (_updatingFrameRate || _frameRateBox.SelectedItem is not double rate) return;
            _booth.FrameRate = rate;
            RefreshUi();
            _status.Text = $"FRAME RATE · {_booth.FrameRate:0.###} fps · frame numbers and timecodes follow it";
        };
        rateRow.Children.Add(_frameRateBox);
        editorStack.Children.Add(rateRow);
        var columnsRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 0) };
        columnsRow.Children.Add(new TextBlock
        {
            Text = "WALL COLUMNS",
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB4)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        });
        columnsRow.Children.Add(_wallColumnsBox);
        editorStack.Children.Add(columnsRow);
        var switchRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        switchRow.Children.Add(new TextBlock
        {
            Text = "REPLAY SWITCH VIDEO",
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB4)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        });
        switchRow.Children.Add(_switchVideoButton);
        switchRow.Children.Add(_switchVideoClear);
        switchRow.Children.Add(new TextBlock
        {
            Text = "CUT AT (S)",
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB4)),
            VerticalAlignment = VerticalAlignment.Center
        });
        switchRow.Children.Add(_switchVideoCut);
        switchRow.Children.Add(_switchVideoName);
        editorStack.Children.Add(switchRow);
        var animationRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        animationRow.Children.Add(new TextBlock
        {
            Text = "REPLAY SWITCH ANIMATION",
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB4)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        });
        animationRow.Children.Add(_switchAnimationBox);
        animationRow.Children.Add(new TextBlock
        {
            Text = "TIME (S)",
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB4)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        });
        animationRow.Children.Add(_switchAnimationSeconds);
        editorStack.Children.Add(animationRow);
        editorStack.Children.Add(new TextBlock
        {
            Text = "CAMERAS ON THIS WALL · ↑ ↓ ORDER",
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB4)),
            Margin = new Thickness(0, 2, 0, 4)
        });
        var cameraScroll = new ScrollViewer
        {
            MaxHeight = 132,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _wallCameraList
        };
        editorStack.Children.Add(cameraScroll);
        editorPanel.Children.Add(editorStack);
        _wallColumnsBox.ItemsSource = new[] { "Auto", "1 column", "2 columns", "3 columns", "4 columns" };
        _wallColumnsBox.SelectedIndex = Math.Clamp(_booth.Columns, 0, 4);
        _wallColumnsBox.SelectionChanged += (_, _) => ApplyWallEditor();
        DockPanel.SetDock(_editor, Dock.Top);
        root.Children.Add(header);
        Grid.SetRow(_editor, 1);
        root.Children.Add(_editor);

        _wall.Children.Add(_wallTiles);
        _wall.Focusable = true;
        // The wall page is the booth's main page, so its transport sits under the tiles: the shared
        // playhead is scrubbable there without enlarging a camera.
        var wallRow = new Grid();
        wallRow.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        wallRow.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        wallRow.Children.Add(_wall);
        // A fixed grid keeps the whole scrubber row inside the wall transport at every window
        // height: the old DockPanel collapsed the last-child slider when the width tightened.
        var wallTransport = new Grid { Margin = new Thickness(14, 2, 14, 10) };
        wallTransport.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        wallTransport.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        wallTransport.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        wallTransport.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        wallTransport.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        wallTransport.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        wallTransport.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // The wall page gets the same buffer strip as the big view, so the whole desk reads one
        // timeline: click a bar to select that angle at that frame.
        _wallTimeline = new TimelineStrip(_booth, () => (_markIn, _markOut), PickFromTimeline)
        {
            Height = 40,
            Margin = new Thickness(0, 0, 0, 4)
        };
        Grid.SetColumnSpan(_wallTimeline, 5);
        wallTransport.Children.Add(_wallTimeline);
        var wallLive = new TextBlock
        {
            Text = "LIVE",
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x38, 0xD7, 0xA3)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        Grid.SetRow(wallLive, 1);
        Grid.SetColumn(wallLive, 0);
        wallTransport.Children.Add(wallLive);
        Grid.SetRow(_wallWindow, 1);
        Grid.SetColumn(_wallWindow, 1);
        wallTransport.Children.Add(_wallWindow);
        Grid.SetRow(_wallScrub, 1);
        Grid.SetColumn(_wallScrub, 2);
        _wallScrub.VerticalAlignment = VerticalAlignment.Center;
        _wallScrub.MinHeight = 28;
        _wallScrub.Margin = new Thickness(0, 2, 10, 2);
        wallTransport.Children.Add(_wallScrub);
        Grid.SetRow(_wallTime, 1);
        Grid.SetColumn(_wallTime, 3);
        _wallTime.Margin = new Thickness(8, 0, 0, 0);
        wallTransport.Children.Add(_wallTime);
        Grid.SetRow(_wallFrameLabel, 1);
        Grid.SetColumn(_wallFrameLabel, 4);
        wallTransport.Children.Add(_wallFrameLabel);
        Grid.SetRow(wallTransport, 1);
        wallRow.Children.Add(wallTransport);
        _wallScrub.ValueChanged += (_, e) =>
        {
            if (_updatingWallScrub || _expanded) return;
            if (Math.Abs(e.NewValue - _booth.Back) > 0.05) _booth.Seek(e.NewValue);
        };
        Grid.SetRow(wallRow, 2);
        root.Children.Add(wallRow);
        Grid.SetRow(_bigView, 2);
        root.Children.Add(_bigView);

        DockPanel.SetDock(_status, Dock.Bottom);
        Grid.SetRow(_status, 3);
        // The status sits under the picture without taking height from it while it is empty.
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _status.Margin = new Thickness(14, 0, 14, 8);
        root.Children.Add(_status);
        return root;
    }

    void BuildBigView()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        // The picture layer is clipped and transformed, so zooming a held frame never moves the
        // controls or the nameplate, and the picture always fills the same box.
        var picture = new Border
        {
            Margin = new Thickness(8, 0, 8, 0),
            Background = Brushes.Black,
            ClipToBounds = true
        };
        var pictureStack = new Grid();
        _pictureLayer.Children.Add(_bigImage);
        _pictureLayer.Children.Add(_compareImage);
        // The telestration overlay shares the picture layer's transform and coordinates, so a
        // drawing stays on the frame through zoom, pan and window resize.
        _pictureLayer.Children.Add(_telestration);
        var transform = new TransformGroup();
        transform.Children.Add(_zoomScale);
        transform.Children.Add(_zoomPan);
        _pictureLayer.RenderTransform = transform;
        _pictureLayer.RenderTransformOrigin = new Point(0.5, 0.5);
        pictureStack.Children.Add(_pictureLayer);
        pictureStack.Children.Add(_bigHint);
        _bigNamePlate.Child = _bigName;
        ThemeManager.SetSkipTheme(_bigNamePlate, true);
        pictureStack.Children.Add(_bigNamePlate);
        pictureStack.Children.Add(_loupe);
        picture.Child = pictureStack;
        picture.MouseWheel += (_, e) => { ZoomBy(e.Delta > 0 ? 1.2 : 1 / 1.2); e.Handled = true; };
        picture.MouseMove += (_, e) =>
        {
            if (_panning)
            {
                var point = e.GetPosition(picture);
                _booth.SetPan(_panXStart - (point.X - _panStart.X) / Math.Max(1, picture.ActualWidth),
                    _panYStart - (point.Y - _panStart.Y) / Math.Max(1, picture.ActualHeight));
                ApplyZoom();
                return;
            }
            UpdateLoupe(e.GetPosition(_bigImage));
        };
        picture.MouseLeftButtonDown += (_, e) => BeginPan(e.GetPosition(picture));
        picture.MouseLeftButtonUp += (_, _) => _panning = false;
        picture.MouseRightButtonDown += (_, e) => BeginPan(e.GetPosition(picture));
        picture.MouseRightButtonUp += (_, _) => _panning = false;
        picture.MouseLeave += (_, _) => { _panning = false; _loupe.Visibility = Visibility.Collapsed; };
        grid.Children.Add(picture);

        var controls = _transportBar;
        var stack = new StackPanel();
        var clockRow = new DockPanel { LastChildFill = true };
        var metaHost = new StackPanel();
        metaHost.Children.Add(_bigMeta);
        clockRow.Children.Add(_timeLabel);
        DockPanel.SetDock(_timeLabel, Dock.Right);
        clockRow.Children.Add(metaHost);
        stack.Children.Add(clockRow);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0) };
        var back15 = new Button { Content = "−15s", MinWidth = 56, Margin = new Thickness(0, 0, 5, 0) };
        var back5 = new Button { Content = "−5s", MinWidth = 52, Margin = new Thickness(0, 0, 5, 0) };
        var forward5 = new Button { Content = "+5s", MinWidth = 52, Margin = new Thickness(5, 0, 5, 0) };
        var forward15 = new Button { Content = "+15s", MinWidth = 56, Margin = new Thickness(0, 0, 5, 0) };
        var live = new Button { Content = "Live Edge", MinWidth = 76 };
        back15.Click += (_, _) => { _booth.RefreshBuffer(); _booth.Step(15); RefreshUi(); };
        back5.Click += (_, _) => { _booth.RefreshBuffer(); _booth.Step(5); RefreshUi(); };
        forward5.Click += (_, _) => { _booth.Step(-5); RefreshUi(); };
        forward15.Click += (_, _) => { _booth.Step(-15); RefreshUi(); };
        live.Click += (_, _) => { _booth.Seek(0); _booth.Pause(); RefreshUi(); };
        _playButton.Click += (_, _) => { _booth.TogglePlay(); RefreshUi(); };
        buttons.Children.Add(back15);
        buttons.Children.Add(back5);
        buttons.Children.Add(_playButton);
        buttons.Children.Add(forward5);
        buttons.Children.Add(forward15);
        buttons.Children.Add(live);
        stack.Children.Add(buttons);
        var scrubRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 4, 0, 0) };
        scrubRow.Children.Add(new TextBlock { Text = "LIVE", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(0x38, 0xD7, 0xA3)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        scrubRow.Children.Add(_windowLabel);
        DockPanel.SetDock(_frameLabel, Dock.Right);
        scrubRow.Children.Add(_frameLabel);
        scrubRow.Children.Add(_scrub);
        stack.Children.Add(scrubRow);
        // Frame transport sits under the scrub bar: one frame, one field, and the marks either side.
        stack.Children.Add(BuildFrameTransport());
        // The timeline strip draws what exists in the buffer before a scrub: one bar per angle,
        // the marks, the marked range and the live edge.
        _bigTimeline = new TimelineStrip(_booth, () => (_markIn, _markOut), PickFromTimeline);
        _bigTimeline.Height = 44;
        _bigTimeline.Margin = new Thickness(0, 4, 0, 0);
        stack.Children.Add(_bigTimeline);
        stack.Children.Add(BuildCompareRow());
        stack.Children.Add(BuildSequenceRow());
        stack.Children.Add(BuildClipRow());
        stack.Children.Add(BuildTelestrationRow());
        var speedRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0) };
        speedRow.Children.Add(new TextBlock
        {
            Text = "SPEED",
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB4)),
            VerticalAlignment = VerticalAlignment.Center
        });
        speedRow.Children.Add(_speedSlider);
        speedRow.Children.Add(_speedText);
        stack.Children.Add(speedRow);

        // Mark, rate and tag a replay range without leaving the transport. The range is measured
        // in seconds back from the live edge, the same units as the scrubber, and the saved clip is
        // imported into the media library with its metadata so it can be searched and played again.
        var markRow = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0) };
        _markInButton.Click += (_, _) => MarkIn();
        _markOutButton.Click += (_, _) => MarkOut();
        _saveReplayButton.Click += (_, _) => SaveReplay();
        _playSavedButton.Click += (_, _) => PlaySavedReplay();
        _ratingSlider.ValueChanged += (_, _) =>
        {
            _ratingText.Text = Stars((int)Math.Round(_ratingSlider.Value));
            PublishActiveSelection();
        };
        _tagsBox.TextChanged += (_, _) => PublishActiveSelection();
        _ratingText.Text = Stars(3);
        markRow.Children.Add(_markInButton);
        markRow.Children.Add(_markOutButton);
        markRow.Children.Add(_saveReplayButton);
        markRow.Children.Add(_playSavedButton);
        markRow.Children.Add(new TextBlock { Text = "  RATING", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB4)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) });
        markRow.Children.Add(_ratingSlider);
        markRow.Children.Add(_ratingText);
        markRow.Children.Add(new TextBlock { Text = "  TAGS", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB4)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) });
        markRow.Children.Add(_tagsBox);
        stack.Children.Add(markRow);
        _markStatus.Text = "Mark IN and OUT to cut a replay; rating and tags travel with the clip.";
        stack.Children.Add(_markStatus);

        // A compact added-time stopwatch beside the transport. It drives the live game engine, so
        // starting it here is exactly the same as pressing Stoppage on the console.
        _stoppageToggle.Click += (_, _) => { _booth.ToggleStoppage(); RefreshBigView(); };
        _stoppageReset.Click += (_, _) => { _booth.ResetStoppage(); RefreshBigView(); };
        _stoppagePlus.Click += (_, _) => { _booth.AdjustStoppage(30); RefreshBigView(); };
        _stoppageMinus.Click += (_, _) => { _booth.AdjustStoppage(-30); RefreshBigView(); };
        _stoppagePanel.Children.Add(new TextBlock
        {
            Text = "⏱ STOPPAGE",
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB4)),
            VerticalAlignment = VerticalAlignment.Center
        });
        _stoppagePanel.Children.Add(_stoppageValue);
        _stoppagePanel.Children.Add(_stoppageMinus);
        _stoppagePanel.Children.Add(_stoppagePlus);
        _stoppagePanel.Children.Add(_stoppageToggle);
        _stoppagePanel.Children.Add(_stoppageReset);
        controls.Child = stack;
        Grid.SetRow(controls, 1);
        grid.Children.Add(controls);
        _bigView.Children.Add(grid);
        _bigView.Visibility = Visibility.Collapsed;
        _scrub.ValueChanged += (_, e) =>
        {
            if (_updatingScrub || _editing) return;
            if (Math.Abs(e.NewValue - _booth.Back) > 0.05) _booth.Seek(e.NewValue);
        };
    }

    // ---------- compare, zoom and the buffer strip ----------

    /// <summary>The compare and zoom row: a second angle, a blend, and the region presets.</summary>
    StackPanel BuildCompareRow()
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0)
        };
        _compareButton.Click += (_, _) => ToggleCompare(!_booth.CompareEnabled);
        _compareBox.ItemsSource = AngleOptions();
        _compareBox.SelectionChanged += (_, _) =>
        {
            if (_updatingCompare || _compareBox.SelectedItem is not AngleOption option) return;
            _booth.CompareIndex = option.Index;
            _booth.CompareEnabled = true;
            RefreshCompare();
        };
        _compareBlend.ValueChanged += (_, e) =>
        {
            if (_updatingCompare) return;
            _booth.CompareBlend = Math.Clamp(e.NewValue / 100, 0, 1);
            RefreshCompare();
        };
        _zoomPresetBox.ItemsSource = new[] { "Reset view", "Goal line", "Sideline", "Net", "Plate" };
        _zoomPresetBox.SelectedIndex = 0;
        _zoomPresetBox.SelectionChanged += (_, _) =>
        {
            if (_zoomPresetBox.SelectedItem is not string preset || preset == "Reset view")
            {
                _booth.ResetView();
                ApplyZoom();
                _status.Text = "VIEW · whole frame";
                return;
            }
            _booth.ZoomPreset(preset);
            ApplyZoom();
            _status.Text = $"VIEW · {preset} · {_booth.Zoom:0.#}× · wheel to zoom, drag to pan";
        };
        row.Children.Add(new TextBlock
        {
            Text = "COMPARE",
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB4)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        });
        row.Children.Add(_compareButton);
        row.Children.Add(_compareBox);
        row.Children.Add(_compareBlend);
        row.Children.Add(new TextBlock
        {
            Text = "VIEW",
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB4)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 6, 0)
        });
        row.Children.Add(_zoomPresetBox);
        row.Children.Add(_seekLabel);
        return row;
    }

    /// <summary>The saved replays: collect cuts from the marks, play one to air, cancel it.</summary>
    StackPanel BuildSequenceRow()
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0)
        };
        _sequencePlay.Click += (_, _) => PlaySequence();
        _sequenceCancel.Click += (_, _) =>
        {
            _booth.CancelSequence();
            RefreshSequences();
            RefreshUi();
        };
        _sequenceAdd.Click += (_, _) => AddPendingCut();
        _sequenceSave.Click += (_, _) => SavePendingSequence();
        _sequenceBox.SelectionChanged += (_, _) => RefreshSequences();
        row.Children.Add(new TextBlock
        {
            Text = "SAVED REPLAY",
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB4)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        });
        row.Children.Add(_sequenceBox);
        row.Children.Add(_sequencePlay);
        row.Children.Add(_sequenceCancel);
        row.Children.Add(_sequenceAdd);
        row.Children.Add(_sequenceName);
        row.Children.Add(_sequenceSave);
        row.Children.Add(_cutCount);
        row.Children.Add(_sequenceTally);
        return row;
    }

    // The desk's own clip list: every saved replay in the library, playable without leaving the
    // review surface.
    readonly ComboBox _clipBox = new() { Width = 220, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Saved replays in the media library" };
    readonly Button _clipPlay = new() { Content = "Play clip", MinWidth = 84, Margin = new Thickness(0, 0, 4, 0) };
    readonly Button _clipRefresh = new() { Content = "List clips", MinWidth = 84 };
    string _clipSignature = "";

    StackPanel BuildClipRow()
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0)
        };
        _clipBox.DisplayMemberPath = nameof(MediaEntry.Label);
        _clipPlay.Click += (_, _) =>
        {
            if (_clipBox.SelectedItem is not MediaEntry entry) return;
            if (_booth.PlaySavedReplay(entry.Path))
            {
                EnterClipAnnotation(entry.Path, string.Equals(entry.Path, _lastSavedReplay, StringComparison.OrdinalIgnoreCase) ? _lastSavedDuration : 0);
                _status.Text = $"CLIP · {entry.Label} on the media bus · drawing travels with it";
            }
            else _status.Text = $"CLIP · {entry.Label} is no longer in the library";
        };
        _clipRefresh.Click += (_, _) => RefreshClips(force: true);
        row.Children.Add(new TextBlock
        {
            Text = "CLIPS",
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB4)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        });
        row.Children.Add(_clipBox);
        row.Children.Add(_clipPlay);
        row.Children.Add(_clipRefresh);
        return row;
    }

    void RefreshClips(bool force = false)
    {
        var clips = _booth.SavedReplays;
        var signature = string.Join("|", clips.Select(entry => $"{entry.Label}:{entry.Path}"));
        if (!force && signature == _clipSignature) return;
        _clipSignature = signature;
        var chosen = (_clipBox.SelectedItem as MediaEntry)?.Path;
        _clipBox.ItemsSource = clips;
        _clipBox.SelectedItem = clips.FirstOrDefault(entry => string.Equals(entry.Path, chosen, StringComparison.OrdinalIgnoreCase))
            ?? clips.FirstOrDefault();
        _clipPlay.IsEnabled = clips.Count > 0;
    }

    sealed record AngleOption(int Index, string Label)
    {
        public override string ToString() => Label;
    }

    List<AngleOption> AngleOptions() =>
        _booth.Cameras.Select(camera => new AngleOption(camera.Index, _booth.CameraTitle(camera.Index))).ToList();

    /// <summary>Switches compare mode, picking a sensible second angle the first time.</summary>
    void ToggleCompare(bool enabled)
    {
        if (enabled && _booth.CompareIndex < 0) _booth.CycleCompare(1);
        _booth.CompareEnabled = enabled && _booth.Cameras.Count > 1;
        if (enabled && _booth.Cameras.Count < 2)
            _status.Text = "COMPARE · two cameras are needed to compare angles";
        else _status.Text = _booth.CompareEnabled ? "COMPARE · two angles at one frame · blend to taste" : "COMPARE · off";
        RefreshCompare();
    }

    void RefreshCompare()
    {
        _updatingCompare = true;
        try
        {
            var options = AngleOptions();
            // Rebuilding the picker every tick would close it while the operator is choosing.
            var signature = string.Join("|", options.Select(option => $"{option.Index}:{option.Label}"));
            if (signature != _compareSignature)
            {
                _compareSignature = signature;
                _compareBox.ItemsSource = options;
            }
            var chosen = options.FirstOrDefault(option => option.Index == _booth.CompareIndex);
            if (_booth.CompareIndex < 0 && options.Count > 1)
            {
                _booth.CycleCompare(1);
                chosen = options.FirstOrDefault(option => option.Index == _booth.CompareIndex);
            }
            if (chosen is not null) _compareBox.SelectedItem = chosen;
            _compareBox.IsEnabled = options.Count > 1;
            _compareButton.Content = _booth.CompareEnabled ? "Compare on" : "Compare";
            _compareImage.Source = _booth.CompareFrame;
            _compareImage.Opacity = Math.Clamp(_booth.CompareBlend, 0, 1);
            _compareImage.Visibility = _booth.CompareEnabled && _booth.CompareFrame is not null
                ? Visibility.Visible
                : Visibility.Collapsed;
            _compareBlend.Value = Math.Clamp(_booth.CompareBlend * 100, 0, 100);
        }
        finally { _updatingCompare = false; }
    }

    void ZoomBy(double factor)
    {
        _booth.SetZoom(_booth.Zoom * factor);
        ApplyZoom();
        _status.Text = _booth.Zoom <= 1.01
            ? "VIEW · whole frame"
            : $"VIEW · {_booth.Zoom:0.#}× · drag to pan · wheel to zoom";
    }

    void BeginPan(Point point)
    {
        if (_booth.Zoom <= 1.01) return;
        _panning = true;
        _panStart = point;
        _panXStart = _booth.PanX;
        _panYStart = _booth.PanY;
    }

    /// <summary>Applies the desk's zoom and pan to the picture layer only.</summary>
    void ApplyZoom()
    {
        _zoomScale.ScaleX = _booth.Zoom;
        _zoomScale.ScaleY = _booth.Zoom;
        _zoomPan.X = -_booth.PanX * Math.Max(1, _pictureLayer.ActualWidth);
        _zoomPan.Y = -_booth.PanY * Math.Max(1, _pictureLayer.ActualHeight);
        if (_booth.Zoom <= 1.01) _loupe.Visibility = Visibility.Collapsed;
    }

    /// <summary>A loupe that shows the pointer's neighbourhood at a fixed magnification.</summary>
    void UpdateLoupe(Point point)
    {
        if (_booth.Zoom <= 1.01 || _booth.DisplayFrame is not { } frame)
        {
            _loupe.Visibility = Visibility.Collapsed;
            return;
        }
        var width = Math.Max(1, frame.PixelWidth);
        var height = Math.Max(1, frame.PixelHeight);
        var viewWidth = width / 6;
        var viewHeight = height / 6;
        var left = Math.Clamp(point.X - viewWidth / 2, 0, Math.Max(0, width - viewWidth));
        var top = Math.Clamp(point.Y - viewHeight / 2, 0, Math.Max(0, height - viewHeight));
        _loupe.Background = new VisualBrush(_bigImage)
        {
            Stretch = Stretch.Fill,
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(left, top, viewWidth, viewHeight)
        };
        _loupe.Visibility = Visibility.Visible;
    }

    /// <summary>Clicking the strip selects the angle and moves the shared playhead there.</summary>
    void PickFromTimeline(int cameraIndex)
    {
        _booth.SelectCamera(cameraIndex);
        UpdateSelection();
        RefreshUi();
    }

    /// <summary>Collects the current angle and marked range as the next cut of a saved replay.</summary>
    void AddPendingCut()
    {
        if (_markIn is null)
        {
            _status.Text = "SAVED REPLAY · mark IN and OUT first";
            return;
        }
        var from = _markIn.Value;
        var to = _markOut ?? 0;
        _booth.ClampToBuffer(ref from, ref to);
        var overrun = _booth.RangeOverrun(_markIn.Value);
        _pendingSteps.Add(new ReplaySequenceStep(
            _booth.SelectedCamera?.Index ?? 0,
            from,
            to,
            _booth.Speed,
            0.4,
            _preferences.ReplaySwitchTransition ?? "Cut"));
        _cutCount.Text = $"{_pendingSteps.Count} cut{(_pendingSteps.Count == 1 ? "" : "s")}";
        _status.Text = $"SAVED REPLAY · cut {_pendingSteps.Count} added · {_booth.CameraTitle(_booth.SelectedCamera?.Index ?? 0)} · {from - to:0.0}s"
            + (overrun > 0.1 ? $" · shortened {overrun:0.0}s to the oldest angle" : "");
    }

    void SavePendingSequence()
    {
        if (_pendingSteps.Count == 0)
        {
            _status.Text = "SAVED REPLAY · add at least one cut first";
            return;
        }
        var name = string.IsNullOrWhiteSpace(_sequenceName.Text) ? $"Replay {DateTime.Now:HHmmss}" : _sequenceName.Text.Trim();
        _booth.AddSequence(new ReplaySequence
        {
            Name = name,
            Steps = _pendingSteps.ToList(),
            Sting = _preferences.ReplaySwitchTransition ?? "Camera"
        });
        _pendingSteps.Clear();
        _cutCount.Text = "";
        _sequenceName.Text = "";
        RefreshSequences(select: name);
        _status.Text = $"SAVED REPLAY · {name} · saved with its cuts, speeds and holds";
    }

    void PlaySequence()
    {
        if (_sequenceBox.SelectedItem is not ReplaySequence sequence)
        {
            _status.Text = "SAVED REPLAY · save a cut list first";
            return;
        }
        if (_booth.StartSequence(sequence))
        {
            RefreshUi();
            _status.Text = $"SAVED REPLAY · {sequence.Name} on air · {sequence.Steps.Count} cut{(sequence.Steps.Count == 1 ? "" : "s")} · {sequence.Length:0.0}s";
        }
        else _status.Text = "SAVED REPLAY · no finished recording yet";
    }

    void RefreshSequences(string? select = null)
    {
        var current = select ?? (_sequenceBox.SelectedItem as ReplaySequence)?.Name;
        var sequences = _booth.Sequences.ToList();
        // Rebuilding the list while the picker is open would close it under the operator's hand.
        var signature = string.Join("|", sequences.Select(sequence => $"{sequence.Name}:{sequence.Steps.Count}"));
        if (!_sequenceBox.IsDropDownOpen && signature != _sequenceSignature)
        {
            _sequenceSignature = signature;
            _sequenceBox.ItemsSource = sequences;
            _sequenceBox.SelectedItem = sequences.FirstOrDefault(sequence => string.Equals(sequence.Name, current, StringComparison.OrdinalIgnoreCase))
                ?? sequences.FirstOrDefault();
        }
        else if (_sequenceBox.SelectedItem is null) _sequenceBox.SelectedItem = sequences.FirstOrDefault();
        _sequencePlay.IsEnabled = sequences.Count > 0;
        _sequenceCancel.Visibility = _booth.SequenceOnAir ? Visibility.Visible : Visibility.Collapsed;
        _sequenceTally.Text = _booth.SequenceOnAir ? _booth.SequenceTally : "";
        if (_pendingSteps.Count > 0) _cutCount.Text = $"{_pendingSteps.Count} cut{(_pendingSteps.Count == 1 ? "" : "s")}";
    }

    static string Stars(int rating) => new string('★', Math.Clamp(rating, 0, 5)) + new string('☆', 5 - Math.Clamp(rating, 0, 5));

    /// <summary>Shows the Edit icon and starts the five second still timer again.</summary>
    void WakeEditIcon()
    {
        if (!IsVisible) return;
        _editIdle.Stop();
        FadeEditIcon(1);
        _editIdle.Start();
    }

    /// <summary>Fades the Edit icon to <paramref name="target"/> and turns its clicks off when hidden.</summary>
    void FadeEditIcon(double target)
    {
        if (target <= 0.01) _editIdle.Stop();
        // A mouse move every few milliseconds must not restart the fade over and over.
        if (_editVisible == target > 0.01) return;
        _editVisible = target > 0.01;
        _editButton.IsHitTestVisible = target > 0.01;
        var fade = new DoubleAnimation(_editButton.Opacity, target, TimeSpan.FromMilliseconds(target > 0 ? 120 : 700));
        fade.Completed += (_, _) =>
        {
            _editButton.BeginAnimation(UIElement.OpacityProperty, null);
            _editButton.Opacity = target;
        };
        _editButton.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    void MarkIn()
    {
        _markIn = Math.Max(0, _booth.Back);
        // The range must fit the shallowest angle: a mark past it would cut a clip with a black tail.
        var limit = _booth.ShallowestDepth;
        if (limit > 0 && _markIn > limit)
        {
            _markIn = limit;
            _status.Text = $"MARK IN · clamped to the oldest angle · {limit:0.0}s back";
        }
        _markOut ??= 0;
        UpdateMarkStatus();
    }

    void MarkOut()
    {
        if (_markIn is null)
        {
            _markStatus.Text = "Mark IN first, then scrub to the out-point and mark OUT.";
            return;
        }
        _markOut = Math.Max(0, _booth.Back);
        var limit = _booth.ShallowestDepth;
        if (limit > 0 && _markOut > limit) _markOut = limit;
        if (_markOut > _markIn)
        {
            _markIn = _markOut;
            _markStatus.Text = "OUT is earlier than IN; move back and mark IN again for a longer clip.";
            return;
        }
        UpdateMarkStatus();
    }

    void UpdateMarkStatus()
    {
        if (_markIn is null)
        {
            _markStatus.Text = "Mark IN and OUT to cut a replay; rating and tags travel with the clip.";
            return;
        }
        var outBack = _markOut ?? 0;
        var length = Math.Max(0, _markIn.Value - outBack);
        var overrun = _booth.RangeOverrun(_markIn.Value);
        var warning = overrun > 0.1 ? $" · {overrun:0.0}s past the oldest angle, Save clamps it" : "";
        _markStatus.Text = $"MARKED IN {_markIn:0.0}s back · OUT {outBack:0.0}s back · {length:0.0}s · {Stars((int)Math.Round(_ratingSlider.Value))}{warning}";
        PublishActiveSelection();
    }

    /// <summary>The current angle and marked range, with the rating, tags and clock at the in-point.</summary>
    ReplaySelection CurrentSelection()
    {
        var from = _markIn ?? _booth.Back;
        var to = _markOut ?? 0;
        if (_markIn is not null) _booth.ClampToBuffer(ref from, ref to);
        var selection = new ReplaySelection
        {
            CameraIndex = _booth.SelectedCamera?.Index ?? 0,
            MarkInBack = from,
            MarkOutBack = to,
            Rating = (int)Math.Round(_ratingSlider.Value)
        };
        selection.SetTags(_tagsBox.Text);
        try
        {
            var live = _booth.ClockAtPlayhead;
            var state = ReviewHub.Current?.Engine.State;
            if (live?.GameClock is { Length: > 0 } clock) selection.GameClock = clock;
            if (live?.Period is { Length: > 0 } period) selection.Period = period;
            if (state is not null)
            {
                if (selection.GameClock.Length == 0) selection.GameClock = state.GameClockText;
                if (selection.Period.Length == 0) selection.Period = PeriodDisplay.Format(state);
                selection.Score = $"{state.AwayAbbreviation} {state.AwayScore} – {state.HomeScore} {state.HomeAbbreviation}";
            }
        }
        catch { }
        return selection;
    }

    void PublishActiveSelection()
    {
        if (ReviewHub.Current is { } hub) hub.ActiveSelection = CurrentSelection();
    }

    void SaveReplay()
    {
        if (_markIn is null)
        {
            _markStatus.Text = "Mark IN first, then Save replay.";
            return;
        }
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "ScorePlus Replays");
        try { Directory.CreateDirectory(folder); } catch { }
        var stem = string.Concat((_booth.SelectedLabel ?? "replay").Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '_' : character));
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Save marked replay",
            Filter = "Replay clip (*.avi)|*.avi",
            DefaultExt = ".avi",
            InitialDirectory = folder,
            FileName = $"{stem}-{DateTime.Now:yyyyMMdd-HHmmss}.avi"
        };
        if (dialog.ShowDialog(this) != true) return;
        // Clamp to the shallowest angle before the cut, so the file is whole and the operator is
        // told why the clip is shorter than the marks.
        var from = _markIn.Value;
        var to = _markOut ?? 0;
        _booth.ClampToBuffer(ref from, ref to);
        var selection = new ReplaySelection
        {
            CameraIndex = _booth.SelectedCamera?.Index ?? 0,
            MarkInBack = from,
            MarkOutBack = to,
            Rating = (int)Math.Round(_ratingSlider.Value)
        };
        selection.SetTags(_tagsBox.Text);
        _markStatus.Text = "SAVING REPLAY · cutting the marked range…";
        _booth.SaveMarkedReplay(selection, dialog.FileName, (ok, message) =>
        {
            _markStatus.Text = message;
            _status.Text = message;
            if (!ok) return;
            _lastSavedReplay = dialog.FileName;
            _lastSavedMarkIn = from;
            _lastSavedDuration = Math.Max(0.05, from - to);
            SaveAnnotationsBesideClip(dialog.FileName, from, _lastSavedDuration);
            _playSavedButton.Visibility = Visibility.Visible;
        });
    }

    void PlaySavedReplay()
    {
        if (_lastSavedReplay.Length == 0) return;
        if (_booth.PlaySavedReplay(_lastSavedReplay))
        {
            EnterClipAnnotation(_lastSavedReplay, _lastSavedDuration);
            _status.Text = "REPLAY · playing the saved clip on the media bus · drawing travels with it";
        }
        else _status.Text = "REPLAY · the saved clip is no longer in the library";
    }

    void Palette()
    {
        // The edit strip and transport bar are operator chrome, not artwork: follow the window's
        // theme instead of the old hard-coded navy so the booth matches the rest of ScorePlus.
        _editor.SetResourceReference(Border.BackgroundProperty, "OperatorPanelBrush");
        _transportBar.SetResourceReference(Border.BackgroundProperty, "OperatorPanelBrush");
        _labelsCheck.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        _bigName.Foreground = Brushes.White;
        _bigHint.Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA8, 0xB8));
        _timeLabel.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xD2, 0x66));
        _windowLabel.Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB4));
        _wallWindow.Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB4));
        _wallTime.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xD2, 0x66));
        _stoppageValue.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xD2, 0x66));
        _status.Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA8, 0xB8));
        _controllerToggle.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        _controllerStatus.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        _bigMeta.Foreground = new SolidColorBrush(Color.FromRgb(0xB8, 0xC4, 0xD2));
        _loupe.BorderBrush = new SolidColorBrush(Color.FromRgb(0x38, 0xD7, 0xA3));
        _seekLabel.Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB4));
    }

    void ToggleEditing()
    {
        _editing = !_editing;
        _editor.Visibility = _editing ? Visibility.Visible : Visibility.Collapsed;
        if (_editing)
        {
            BuildWallEditor();
            _labelsCheck.Focus();
            _status.Text = "EDIT · wall columns, camera order and names on the booth's own layout";
        }
        else
        {
            RenderWall();
            _wall.Focus();
            _status.Text = "Wall ready · arrows select · Enter enlarge";
        }
    }

    void SetLabels(bool show)
    {
        _booth.ShowLabels = show;
        foreach (var border in _tileBorders.Values)
        {
            if (border.Child is Grid grid && grid.Children.OfType<Border>().LastOrDefault() is { Tag: "label" } label)
                label.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }
        _bigNamePlate.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    void RenderWall()
    {
        var signature = string.Join("|", _booth.Cameras.Select(camera => $"{camera.Index}:{camera.Label}"));
        if (signature == _cameraSignature && _tileImages.Count == _booth.Cameras.Count) return;
        _cameraSignature = signature;
        _selectedIndex = -2;
        _wallTiles.Children.Clear();
        _tileImages.Clear();
        _tileBorders.Clear();
        if (_booth.Cameras.Count == 0)
        {
            _wallTiles.Children.Add(new TextBlock
            {
                Text = "No cameras in the media library.\nAdd a camera in the Media tab, then reopen the Replay Booth.",
                Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA8, 0xB8)),
                FontSize = 15,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(24)
            });
            return;
        }
        _wallColumns = _booth.Columns > 0 ? _booth.Columns : _booth.Cameras.Count <= 4 ? 2 : 3;
        _wallTiles.Columns = _wallColumns;
        foreach (var camera in _booth.Cameras)
        {
            var picture = new Image { Stretch = Stretch.Uniform };
            var body = new Grid();
            body.Children.Add(picture);
            var plate = new Border
            {
                Tag = "label",
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = new SolidColorBrush(Color.FromArgb(0xD8, 0, 0, 0)),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(8),
                Child = new TextBlock
                {
                    Text = _booth.CameraTitle(camera.Index),
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Foreground = Brushes.White,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 260
                },
                Visibility = _booth.ShowLabels ? Visibility.Visible : Visibility.Collapsed
            };
            ThemeManager.SetSkipTheme(plate, true);
            body.Children.Add(plate);
            // A camera that drops out holds its last frame and says so here, rather than freezing
            // the desk or turning the whole wall black.
            var drop = new TextBlock
            {
                Tag = "drop",
                Text = "NO SIGNAL",
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x8A)),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(8),
                Visibility = Visibility.Collapsed
            };
            ThemeManager.SetSkipTheme(drop, true);
            body.Children.Add(drop);
            var border = new Border
            {
                Margin = new Thickness(3),
                Background = Brushes.Black,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x38, 0x38, 0x38)),
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(6),
                Child = body,
                Tag = camera,
                Focusable = true
            };
            border.MouseLeftButtonDown += (_, _) => SelectCamera(camera, expand: false);
            border.MouseRightButtonDown += (_, _) => SelectCamera(camera, expand: true);
            _tileImages[camera.Index] = picture;
            _tileBorders[camera.Index] = border;
            _wallTiles.Children.Add(border);
        }
        UpdateSelection();
    }

    void SelectCamera(ReplayBoothCamera camera, bool expand)
    {
        _booth.SelectCamera(camera.Index);
        if (expand) ToggleExpanded(true);
        else
        {
            // The tile is a mouse target, not a focusable control, so a click used to leave keyboard
            // focus on the last toolbar button. Enter then activated that button instead of enlarging
            // the camera. Focusing the tile makes the wall own the keyboard after a click.
            _tileBorders.TryGetValue(camera.Index, out var border);
            if (border is null || !border.Focus()) _wall.Focus();
            UpdateSelection();
            // Do not repaint the wall here. The 120 ms timer already feeds each tile; touching every
            // Image on selection made the whole wall look as though it had dropped its picture.
        }
        _status.Text = $"CAMERA · {camera.Label} · {(expand ? "replay" : "selected")}";
    }

    void UpdateSelection()
    {
        var selected = _booth.SelectedCamera?.Index ?? -1;
        if (selected == _selectedIndex) return;
        _selectedIndex = selected;
        foreach (var (index, border) in _tileBorders)
            border.BorderBrush = index == selected
                ? new SolidColorBrush(Color.FromRgb(0x38, 0xD7, 0xA3))
                : new SolidColorBrush(Color.FromRgb(0x38, 0x38, 0x38));
    }

    void ToggleExpanded(bool expanded)
    {
        _expanded = expanded && _booth.SelectedCamera is not null;
        _wall.Visibility = _expanded ? Visibility.Collapsed : Visibility.Visible;
        _bigView.Visibility = _expanded ? Visibility.Visible : Visibility.Collapsed;
        _backButton.Visibility = _expanded ? Visibility.Visible : Visibility.Collapsed;
        if (_expanded)
        {
            _booth.RefreshBuffer();
            Focus();
            _status.Text = $"REPLAY · {_booth.SelectedLabel} · arrows change camera · Escape returns to the wall";
        }
        else
        {
            if (_telestration.DrawEnabled) SetTelestrationDrawing(false);
            AnnotationRemote.Clear();
            _status.Text = "Wall ready · arrows select · Enter enlarge";
            _wall.Focus();
        }
        RefreshUi();
    }

    void RefreshWallFrames()
    {
        // Every tile draws at the one shared playhead, so the wall is the same instant from every
        // angle: scrub once and the whole wall moves, whether or not a camera is expanded.
        foreach (var (index, image) in _tileImages)
        {
            if (_booth.FrameFor(index) is { } frame && !ReferenceEquals(image.Source, frame))
                image.Source = frame;
            if (_tileBorders.TryGetValue(index, out var border) && border.Child is Grid body
                && body.Children.OfType<TextBlock>().FirstOrDefault(child => (child.Tag as string) == "drop") is { } drop)
            {
                drop.Visibility = _booth.CameraUnavailable(index) ? Visibility.Visible : Visibility.Collapsed;
                drop.ToolTip = drop.Visibility == Visibility.Visible
                    ? "This angle stopped delivering: it holds its last frame while the others keep playing"
                    : null;
            }
        }
        RefreshWallScrub();
    }

    /// <summary>Keeps the wall's scrubber and its label on the shared playhead.</summary>
    void RefreshWallScrub()
    {
        _wallWindow.Text = WindowLabel();
        _wallTime.Text = !_booth.HasReplay ? "LIVE" : _booth.Back < 0.15 ? "LIVE EDGE" : $"{Math.Round(_booth.Back)}s BACK";
        _wallFrameLabel.Text = _booth.HasReplay ? _booth.PlayheadReadout : "f 0 · 00:00:00:00";
        _updatingWallScrub = true;
        try
        {
            _wallScrub.Maximum = Math.Max(1, Math.Min(CameraFeed.ReplayWindowSeconds, Math.Max(1, _booth.Depth)));
            _wallScrub.Value = Math.Clamp(_booth.Back, 0, _wallScrub.Maximum);
        }
        finally { _updatingWallScrub = false; }
    }

    void RefreshStoppage()
    {
        // The stoppage clock is part of the booth's top bar: it is there before a soccer match
        // has any added time and on every sport, so the operator can always reach it.
        _stoppagePanel.Visibility = Visibility.Visible;
        _stoppageValue.Text = _booth.StoppageText;
        _stoppageToggle.Content = _booth.StoppageRunning ? "Stop" : "Start";
    }

    // ---------- frame transport ----------

    /// <summary>The frame and field steps, and the mark jumps, as one row under the scrub bar.</summary>
    StackPanel BuildFrameTransport()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
        Button Make(string label, string tip, Action action)
        {
            var button = new Button { Content = label, MinWidth = label.Length <= 7 ? 62 : 76, Margin = new Thickness(0, 0, 4, 0) };
            button.ToolTip = tip;
            button.Click += (_, _) => action();
            return button;
        }
        row.Children.Add(Make("◀ Field", "Step back one Field, half a frame", () => StepField(1)));
        row.Children.Add(Make("◀ Frame", "Step back one Frame (comma)", () => StepFrame(1)));
        row.Children.Add(Make("Frame ▶", "Step forward one Frame (period)", () => StepFrame(-1)));
        row.Children.Add(Make("Field ▶", "Step forward one Field, half a frame", () => StepField(-1)));
        row.Children.Add(Make("◀ Mark", "Jump to the older Mark", () => JumpMark(1)));
        row.Children.Add(Make("Mark ▶", "Jump to the newer Mark", () => JumpMark(-1)));
        return row;
    }

    /// <summary>Steps whole frames. The readout and the wall follow, because every step is a seek.</summary>
    void StepFrame(int frames)
    {
        if (!_booth.HasReplay)
        {
            _booth.RefreshBuffer();
            RefreshUi();
            _status.Text = "FRAME · no finished recording yet";
            return;
        }
        _booth.StepFrames(frames);
        RefreshUi();
        _status.Text = $"FRAME · {(frames < 0 ? "forward" : "back")} one frame · {_booth.PlayheadReadout}";
    }

    /// <summary>Steps one field, which is half a frame on an interlaced camera.</summary>
    void StepField(int direction)
    {
        if (!_booth.HasReplay)
        {
            _booth.RefreshBuffer();
            RefreshUi();
            _status.Text = "FIELD · no finished recording yet";
            return;
        }
        _booth.StepField(direction);
        RefreshUi();
        _status.Text = $"FIELD · {(direction < 0 ? "forward" : "back")} half a frame · {_booth.PlayheadReadout}";
    }

    /// <summary>
    /// J and L shuttle along the recording. Each press inside the ramp window doubles the step, so the
    /// picture always lands on a real frame instead of running at a guessed rate.
    /// </summary>
    void Shuttle(int direction)
    {
        if (!_booth.HasReplay)
        {
            _booth.RefreshBuffer();
            RefreshUi();
            _status.Text = "SHUTTLE · no finished recording yet";
            return;
        }
        var now = DateTime.UtcNow;
        if (direction != _shuttleDirection || (now - _lastShuttle).TotalMilliseconds > 700)
        {
            _shuttleDirection = direction;
            _shuttleSeconds = 1;
        }
        else _shuttleSeconds = Math.Min(8, _shuttleSeconds * 2);
        _lastShuttle = now;
        _booth.Step(direction > 0 ? -_shuttleSeconds : _shuttleSeconds);
        RefreshUi();
        _status.Text = $"SHUTTLE · {(direction > 0 ? "forward" : "back")} {_shuttleSeconds:0.#}s · {_booth.PlayheadReadout}";
    }

    /// <summary>Jumps the playhead to the older (+1) or newer (-1) marked frame.</summary>
    void JumpMark(int direction)
    {
        var marks = new[] { _markIn, _markOut }.Where(mark => mark.HasValue).Select(mark => mark!.Value).ToArray();
        if (marks.Length == 0)
        {
            _status.Text = "MARKS · mark IN and OUT first";
            return;
        }
        _booth.Seek(direction > 0 ? marks.Max() : marks.Min());
        RefreshUi();
        _status.Text = $"MARK · {(direction > 0 ? "older" : "newer")} point · {_booth.PlayheadReadout}";
    }

    /// <summary>The saved offset as a short signed frame count.</summary>
    string OffsetText(int cameraIndex)
    {
        var frames = _booth.CameraOffset(cameraIndex);
        return frames == 0 ? "0f" : $"{frames:+0;-0}f";
    }

    /// <summary>The angle's drift from the reference, in milliseconds, flagged when it is too far.</summary>
    TextBlock DriftLabel(int cameraIndex)
    {
        var drift = _booth.CameraDrift(cameraIndex);
        return new TextBlock
        {
            Text = $"{drift:+0;-0;0} ms",
            Width = 62,
            FontSize = 10,
            FontFamily = new FontFamily("Consolas"),
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Right,
            Margin = new Thickness(0, 0, 6, 0),
            Foreground = Math.Abs(drift) > 40
                ? new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x8A))
                : new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB4)),
            ToolTip = Math.Abs(drift) > 40
                ? "This camera is over 40 ms from the reference; nudge its offset to line it up"
                : "Arrival time against the reference camera"
        };
    }

    /// <summary>A role or offset change renames the tiles, so the wall is rebuilt once.</summary>
    void RetitleCameras()
    {
        _cameraSignature = "";
        _selectedIndex = -2;
        RenderWall();
        RefreshUi();
    }

    /// <summary>Rebuilds the booth's own layout editor from the saved wall.</summary>
    void BuildWallEditor()
    {
        if (_wallCameraList is null) return;
        _updatingLayout = true;
        try
        {
            _wallColumnsBox.SelectedIndex = Math.Clamp(_booth.Columns, 0, 4);
            _updatingFrameRate = true;
            try { _frameRateBox.SelectedItem = _booth.FrameRate; }
            finally { _updatingFrameRate = false; }
            _wallCameraList.Children.Clear();
            var order = _booth.WallOrder.ToList();
            var hidden = new HashSet<string>(_booth.WallHidden, StringComparer.OrdinalIgnoreCase);
            var cameras = _booth.AllCameras
                .OrderBy(camera =>
                {
                    var index = order.FindIndex(path => string.Equals(path, camera.Path, StringComparison.OrdinalIgnoreCase));
                    return index < 0 ? int.MaxValue : index;
                })
                .ToList();
            foreach (var camera in cameras)
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 3), Tag = camera.Path };
                var up = new Button { Content = "↑", Width = 26, MinHeight = 22, Padding = new Thickness(0), Margin = new Thickness(3, 0, 0, 0) };
                var down = new Button { Content = "↓", Width = 26, MinHeight = 22, Padding = new Thickness(0), Margin = new Thickness(3, 0, 0, 0) };
                up.Click += (_, _) => MoveWallCamera(row, -1);
                down.Click += (_, _) => MoveWallCamera(row, 1);
                DockPanel.SetDock(up, Dock.Right);
                DockPanel.SetDock(down, Dock.Right);
                row.Children.Add(up);
                row.Children.Add(down);
                var check = new CheckBox
                {
                    Content = camera.Label,
                    IsChecked = !hidden.Contains(camera.Path),
                    Tag = camera.Path,
                    FontSize = 11,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    Foreground = _labelsCheck.Foreground
                };
                check.Checked += (_, _) => ApplyWallEditor();
                check.Unchecked += (_, _) => ApplyWallEditor();
                // Angle role, drift and frame offset live on the same row as the hide switch, so an
                // operator lines the wall up before the game without opening another surface.
                var roleBox = new ComboBox { Width = 104, FontSize = 11, Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                var roleChoices = new List<string> { "(no role)" };
                roleChoices.AddRange(ReplayBoothController.Roles);
                roleBox.ItemsSource = roleChoices;
                var role = _booth.CameraRole(camera.Index);
                roleBox.SelectedItem = role.Length == 0 ? "(no role)" : role;
                roleBox.SelectionChanged += (_, _) =>
                {
                    if (_updatingLayout) return;
                    var choice = roleBox.SelectedItem as string ?? "(no role)";
                    _booth.SetCameraRole(camera.Index, choice == "(no role)" ? string.Empty : choice);
                    RetitleCameras();
                };
                roleBox.ToolTip = "Name this angle's role; the wall, the big view and the remote read it";
                DockPanel.SetDock(roleBox, Dock.Right);
                row.Children.Add(roleBox);
                var plus = new Button { Content = "+", Width = 24, MinHeight = 22, Padding = new Thickness(0), Margin = new Thickness(4, 0, 0, 0), ToolTip = "Show this angle one frame later" };
                var zero = new Button { Content = "0", Width = 24, MinHeight = 22, Padding = new Thickness(0), Margin = new Thickness(4, 0, 0, 0), ToolTip = "Clear the offset and line this angle up with the reference" };
                var minus = new Button { Content = "−", Width = 24, MinHeight = 22, Padding = new Thickness(0), Margin = new Thickness(4, 0, 0, 0), ToolTip = "Show this angle one frame earlier" };
                var offset = new TextBlock
                {
                    Text = OffsetText(camera.Index),
                    Width = 38,
                    FontSize = 10,
                    FontFamily = new FontFamily("Consolas"),
                    TextAlignment = TextAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = _labelsCheck.Foreground
                };
                void ApplyOffset(int delta)
                {
                    _booth.SetCameraOffset(camera.Index, _booth.CameraOffset(camera.Index) + delta);
                    offset.Text = OffsetText(camera.Index);
                    RefreshUi();
                    _status.Text = $"OFFSET · {_booth.CameraTitle(camera.Index)} · {offset.Text}";
                }
                plus.Click += (_, _) => ApplyOffset(1);
                minus.Click += (_, _) => ApplyOffset(-1);
                zero.Click += (_, _) =>
                {
                    _booth.SetCameraOffset(camera.Index, 0);
                    offset.Text = OffsetText(camera.Index);
                    RefreshUi();
                    _status.Text = $"OFFSET · {_booth.CameraTitle(camera.Index)} · lined up";
                };
                var drift = DriftLabel(camera.Index);
                DockPanel.SetDock(drift, Dock.Right);
                row.Children.Add(drift);
                // How much buffer this angle actually holds: a short angle is the one to warn about.
                var depth = new TextBlock
                {
                    Text = $"{_booth.CameraDepth(camera.Index):0.0}s",
                    Width = 46,
                    FontSize = 10,
                    FontFamily = new FontFamily("Consolas"),
                    TextAlignment = TextAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = _labelsCheck.Foreground,
                    ToolTip = "Seconds of finished recording on this angle"
                };
                DockPanel.SetDock(depth, Dock.Right);
                row.Children.Add(depth);
                var lineUp = new Button { Content = "Line up…", MinWidth = 66, MinHeight = 22, Margin = new Thickness(4, 0, 0, 0), ToolTip = "Solve this angle's offset from a clap on both pictures" };
                lineUp.Click += (_, _) => LineUpCamera(camera);
                DockPanel.SetDock(lineUp, Dock.Right);
                row.Children.Add(lineUp);
                DockPanel.SetDock(plus, Dock.Right);
                DockPanel.SetDock(offset, Dock.Right);
                DockPanel.SetDock(zero, Dock.Right);
                DockPanel.SetDock(minus, Dock.Right);
                row.Children.Add(plus);
                row.Children.Add(offset);
                row.Children.Add(zero);
                row.Children.Add(minus);
                row.Children.Add(check);
                _wallCameraList.Children.Add(row);
            }
        }
        finally { _updatingLayout = false; }
    }

    /// <summary>
    /// Solves an angle's offset from a clap. The operator reads the reference frame and this
    /// angle's frame at the same clap; the difference is saved as the offset, so the two pictures
    /// agree at every playhead position instead of being nudged by eye.
    /// </summary>
    void LineUpCamera(ReplayBoothCamera camera)
    {
        var dialog = new Window
        {
            Title = "Line up on this frame",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 440,
            Height = 300,
            ResizeMode = ResizeMode.NoResize,
            Background = TryFindResource("OperatorPanelBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(0x1E, 0x23, 0x2B)),
            Foreground = Brushes.White
        };
        var stack = new StackPanel { Margin = new Thickness(16) };
        stack.Children.Add(new TextBlock
        {
            Text = $"Line up {_booth.CameraTitle(camera.Index)} on one clap.\nEnter the reference frame and the frame this angle shows at that same clap.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        });
        stack.Children.Add(new TextBlock { Text = "REFERENCE FRAME", FontSize = 10, FontWeight = FontWeights.Bold, Opacity = 0.7 });
        var referenceBox = new TextBox { Text = _booth.FrameAtPlayhead.ToString(), Margin = new Thickness(0, 3, 0, 8) };
        stack.Children.Add(referenceBox);
        stack.Children.Add(new TextBlock { Text = $"{_booth.CameraTitle(camera.Index).ToUpperInvariant()} FRAME", FontSize = 10, FontWeight = FontWeights.Bold, Opacity = 0.7 });
        var angleBox = new TextBox
        {
            Text = (_booth.FrameAtPlayhead + _booth.CameraOffset(camera.Index)).ToString(),
            Margin = new Thickness(0, 3, 0, 8)
        };
        stack.Children.Add(angleBox);
        stack.Children.Add(new TextBlock
        {
            Text = $"Current offset {OffsetText(camera.Index)} · frame numbers count back from the Live Edge at {_booth.FrameRate:0.###} fps.",
            FontSize = 10,
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap
        });
        var apply = new Button { Content = "Line up", IsDefault = true, MinWidth = 96, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        apply.Click += (_, _) =>
        {
            var reference = int.TryParse(referenceBox.Text.Trim(), out var parsedReference) ? parsedReference : _booth.FrameAtPlayhead;
            var angle = int.TryParse(angleBox.Text.Trim(), out var parsedAngle) ? parsedAngle : reference;
            _booth.SetCameraOffset(camera.Index, Math.Clamp(reference - angle, -300, 300));
            dialog.Close();
            RetitleCameras();
            _status.Text = $"LINE UP · {_booth.CameraTitle(camera.Index)} · offset {OffsetText(camera.Index)}";
        };
        stack.Children.Add(apply);
        dialog.Content = stack;
        dialog.ShowDialog();
    }

    void MoveWallCamera(DockPanel row, int delta)
    {
        if (_updatingLayout) return;
        var index = _wallCameraList.Children.IndexOf(row);
        var target = index + delta;
        if (index < 0 || target < 0 || target >= _wallCameraList.Children.Count) return;
        _updatingLayout = true;
        try
        {
            _wallCameraList.Children.RemoveAt(index);
            _wallCameraList.Children.Insert(target, row);
        }
        finally { _updatingLayout = false; }
        ApplyWallEditor();
    }

    /// <summary>Saves the booth's wall from the editor: order is the row order, unchecked rows are hidden.</summary>
    void ApplyWallEditor()
    {
        if (_updatingLayout) return;
        var order = new List<string>();
        var hidden = new List<string>();
        foreach (var child in _wallCameraList.Children)
        {
            if (child is not DockPanel row) continue;
            var path = row.Tag as string ?? "";
            if (path.Length == 0) continue;
            var check = row.Children.OfType<CheckBox>().FirstOrDefault();
            if (check?.IsChecked == true) order.Add(path); else hidden.Add(path);
        }
        _booth.SetWallLayout(order, hidden, _wallColumnsBox.SelectedIndex);
        // The column count and camera set are part of the wall's shape, so force the next render
        // to rebuild the tiles instead of returning on an unchanged camera signature.
        _cameraSignature = "";
        RenderWall();
        _status.Text = $"BOOTH LAYOUT · {order.Count} camera{(order.Count == 1 ? "" : "s")} · {(_booth.Columns == 0 ? "auto columns" : $"{_booth.Columns} column{(_booth.Columns == 1 ? "" : "s")}")}";
    }


    void ChooseSwitchVideo()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Replay switch video",
            Filter = "Video|*.mp4;*.m4v;*.wmv;*.avi;*.mov;*.mkv;*.webm|All files|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true) return;
        SetSwitchVideo(dialog.FileName);
    }

    /// <summary>The switch travels with every replay cue from then on, including the preview.</summary>
    void SetSwitchVideo(string path)
    {
        _preferences.ReplaySwitchVideo = path;
        SaveSwitchPreferences();
        _status.Text = string.IsNullOrWhiteSpace(path)
            ? "REPLAY SWITCH · ordinary fade, slide or zoom"
            : "REPLAY SWITCH · " + System.IO.Path.GetFileName(path);
    }

    void CommitSwitchCut()
    {
        var seconds = double.TryParse(_switchVideoCut.Text.Trim(), NumberStyles.Float,
            CultureInfo.CurrentCulture, out var parsed) ? parsed : 0;
        _preferences.ReplaySwitchVideoCutSeconds = Math.Clamp(seconds, 0, 30);
        SaveSwitchPreferences();
    }

    void CommitSwitchAnimationSeconds()
    {
        var seconds = double.TryParse(_switchAnimationSeconds.Text.Trim(), NumberStyles.Float,
            CultureInfo.CurrentCulture, out var parsed) ? parsed : 0.45;
        _preferences.ReplaySwitchTransitionSeconds = Math.Clamp(seconds, 0, 5);
        SaveSwitchPreferences();
    }

    void SaveSwitchPreferences()
    {
        try { PreferencesStore.Save(_preferences); } catch { }
        SyncSwitchVideo();
    }

    void SyncSwitchVideo()
    {
        if (_switchVideoCut.Text != _preferences.ReplaySwitchVideoCutSeconds.ToString("0.#", CultureInfo.CurrentCulture))
            _switchVideoCut.Text = _preferences.ReplaySwitchVideoCutSeconds.ToString("0.#", CultureInfo.CurrentCulture);
        _switchVideoCut.ToolTip = "Seconds the switch video covers before the replay is revealed. 0 plays the clip to its end.";
        var path = _preferences.ReplaySwitchVideo ?? string.Empty;
        var missing = path.Length > 0 && !System.IO.File.Exists(path);
        _switchVideoName.Text = path.Length == 0
            ? "None"
            : (missing ? "Missing: " : System.IO.Path.GetFileName(path));
        _switchVideoName.ToolTip = path;
        _switchVideoName.Foreground = missing
            ? new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x8A))
            : new SolidColorBrush(Color.FromRgb(0x9A, 0xA8, 0xB8));
        _syncingSwitch = true;
        try
        {
            var key = string.IsNullOrWhiteSpace(_preferences.ReplaySwitchTransition)
                ? "Camera"
                : _preferences.ReplaySwitchTransition;
            _switchAnimationBox.ToolTip = "How every replay arrives. Follow camera uses the camera's own switch.";
            _switchAnimationBox.SelectedItem = _switchAnimationBox.Items.OfType<SwitchAnimationOption>()
                .FirstOrDefault(option => string.Equals(option.Key, key, StringComparison.OrdinalIgnoreCase))
                ?? _switchAnimationBox.Items.OfType<SwitchAnimationOption>().FirstOrDefault();
            var secondsText = _preferences.ReplaySwitchTransitionSeconds.ToString("0.##", CultureInfo.CurrentCulture);
            if (_switchAnimationSeconds.Text != secondsText) _switchAnimationSeconds.Text = secondsText;
            _switchAnimationSeconds.ToolTip = "Seconds a replay's own switch animation takes (0–5).";
            _switchAnimationSeconds.IsEnabled = !string.Equals(key, "Camera", StringComparison.OrdinalIgnoreCase);
        }
        finally { _syncingSwitch = false; }
    }

    void OnReplayLiveReload(ReplayLiveReloadReason reason)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => OnReplayLiveReload(reason))); return; }
        ReloadSharedStateCore(reason, forceBoothReload: false);
    }

    /// <summary>Public entry point for the main window or a test to reload the open booth now.</summary>
    public void ReloadSharedState()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(ReloadSharedState)); return; }
        ReloadSharedStateCore(ReplayLiveReloadReason.FilesChanged, forceBoothReload: true);
    }

    void ReloadSharedStateCore(ReplayLiveReloadReason reason, bool forceBoothReload)
    {
        // The controller normally reloads first in the notification order. The version guard makes
        // this window safe if it opened after the controller subscribed.
        if (forceBoothReload || _booth.SharedVersion != ReplayLiveReload.Version) _booth.ReloadSharedState();
        ReplayLiveReload.CopySharedPreferences(_preferences);
        _labelsCheck.IsChecked = _booth.ShowLabels;
        var speed = _booth.Speed;
        if (Math.Abs(_speedSlider.Value - speed) > 0.001) _speedSlider.Value = speed;
        _speedText.Text = $"{speed:0.0}×";
        _windowLabel.Text = WindowLabel();
        _wallWindow.Text = WindowLabel();
        SyncSwitchVideo();
        if (_editing) BuildWallEditor();
        _cameraSignature = "";
        _selectedIndex = -2;
        _sequenceSignature = "";
        RenderWall();
        RefreshSequences();
        RefreshUi();
        _status.Text = reason == ReplayLiveReloadReason.PeerUpdate
            ? "WORK TOGETHER · replay desk updated from another machine"
            : "REPLAY BOOTH · replay files reloaded";
    }

    /// <summary>Updates the gamepad status text and mapping tooltip.</summary>
    void OnControllerStatus(string status)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => OnControllerStatus(status))); return; }
        _controllerStatus.Text = string.IsNullOrWhiteSpace(status) ? "Replay controller" : status;
        var enabled = ReplayControllerInput.Shared.IsEnabled;
        _controllerStatus.ToolTip = enabled
            ? ReplayControllerInput.MappingText
            : "USB replay controller is off. Tick GAMEPAD to scan for a joystick or gamepad.";
    }

    void ControllerToggleChanged()
    {
        if (_syncingController) return;
        var enabled = _controllerToggle.IsChecked == true;
        ReplayControllerInput.Shared.IsEnabled = enabled;
        if (enabled && !ReplayControllerInput.Shared.HasDevices) ReplayControllerInput.Shared.Refresh();
        OnControllerStatus(ReplayControllerInput.Shared.DeviceSummary);
        _status.Text = enabled
            ? "REPLAY CONTROLLER · scanning for a USB gamepad or joystick"
            : "REPLAY CONTROLLER · off";
    }

    /// <summary>Handles one gamepad/joystick action from the shared
    /// <see cref="ReplayControllerInput"/> or a production-switcher binding. Returns false for
    /// Replay Switch-only actions (Take/Clear) so the main window can route those.</summary>
    public bool PerformReplayAction(ReplayControllerAction action, double value = 0) => HandleControllerAction(action, value);

    /// <summary>Moves the replay playhead by a signed amount from a production-switcher jog axis:
    /// positive moves toward live, negative moves back.</summary>
    public void SeekRelative(double secondsTowardLive)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => SeekRelative(secondsTowardLive))); return; }
        if (!double.IsFinite(secondsTowardLive) || Math.Abs(secondsTowardLive) < 0.0005) return;
        if (!_booth.HasReplay) _booth.RefreshBuffer();
        if (!_booth.HasReplay) return;
        var depth = Math.Max(0, _booth.Depth);
        var next = Math.Clamp(_booth.Back - secondsTowardLive, 0, depth);
        if (Math.Abs(next - _booth.Back) < 0.0005) return;
        _booth.Seek(next);
        if (_expanded) RefreshBigView();
        else RefreshWallFrames();
        _bigTimeline?.InvalidateVisual();
        _wallTimeline?.InvalidateVisual();
    }

    bool HandleControllerAction(ReplayControllerAction action, double value)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => HandleControllerAction(action, value)));
            return true;
        }
        switch (action)
        {
            case ReplayControllerAction.PlayPause:
                _booth.RefreshBuffer();
                _booth.TogglePlay();
                RefreshUi();
                _status.Text = _booth.IsPlaying ? "CONTROLLER · replay playing" : "CONTROLLER · replay paused";
                return true;
            case ReplayControllerAction.ReturnToLive:
                _booth.Seek(0);
                _booth.Pause();
                RefreshUi();
                _status.Text = "CONTROLLER · live edge";
                return true;
            case ReplayControllerAction.FrameBack:
                StepFrame(1);
                return true;
            case ReplayControllerAction.FrameForward:
                StepFrame(-1);
                return true;
            case ReplayControllerAction.FieldBack:
                StepField(1);
                return true;
            case ReplayControllerAction.FieldForward:
                StepField(-1);
                return true;
            case ReplayControllerAction.MarkIn:
                MarkIn();
                RefreshUi();
                _status.Text = "CONTROLLER · MARK IN";
                return true;
            case ReplayControllerAction.MarkOut:
                MarkOut();
                RefreshUi();
                _status.Text = "CONTROLLER · MARK OUT";
                return true;
            case ReplayControllerAction.PreviousCamera:
                MoveSelection(-1, 0);
                RefreshUi();
                _status.Text = $"CONTROLLER · {_booth.SelectedLabel}";
                return true;
            case ReplayControllerAction.NextCamera:
                MoveSelection(1, 0);
                RefreshUi();
                _status.Text = $"CONTROLLER · {_booth.SelectedLabel}";
                return true;
            case ReplayControllerAction.JumpPreviousMark:
                JumpMark(1);
                return true;
            case ReplayControllerAction.JumpNextMark:
                JumpMark(-1);
                return true;
            case ReplayControllerAction.StepBack:
            {
                var seconds = double.IsFinite(value) && value > 0 ? value : 5;
                _booth.RefreshBuffer();
                _booth.Step(seconds);
                RefreshUi();
                _status.Text = $"CONTROLLER · back {seconds:0.#} s · {_booth.PlayheadReadout}";
                return true;
            }
            case ReplayControllerAction.StepForward:
            {
                var seconds = double.IsFinite(value) && value > 0 ? value : 5;
                _booth.Step(-seconds);
                RefreshUi();
                _status.Text = $"CONTROLLER · forward {seconds:0.#} s · {_booth.PlayheadReadout}";
                return true;
            }
            case ReplayControllerAction.Jog:
                HandleControllerJog(value);
                return true;
            default:
                // TAKE and CLEAR belong to Replay Switch; the main window routes them when this
                // booth is the focused replay window.
                return false;
        }
    }

    void HandleControllerJog(double rate)
    {
        if (!_booth.HasReplay)
        {
            _booth.RefreshBuffer();
            if (!_booth.HasReplay) return;
        }
        if (Math.Abs(rate) < 0.02)
        {
            _lastControllerJogAt = 0;
            return;
        }
        var now = Environment.TickCount64 / 1000.0;
        var elapsed = _lastControllerJogAt <= 0 ? 0.04 : Math.Clamp(now - _lastControllerJogAt, 0.005, 0.12);
        _lastControllerJogAt = now;
        var depth = Math.Max(0, _booth.Depth);
        var next = Math.Clamp(_booth.Back - rate * elapsed, 0, depth);
        if (Math.Abs(next - _booth.Back) < 0.002) return;
        // Seeking pauses the booth at the new spot, so the stick scrubs frame by frame.
        _booth.Seek(next);
        if (_expanded) RefreshBigView();
        else RefreshWallFrames();
        _bigTimeline?.InvalidateVisual();
        _wallTimeline?.InvalidateVisual();
    }

    void RefreshUi()
    {
        if (!IsVisible && !_expanded) return;
        RefreshStoppage();
        RenderWall();
        UpdateSelection();
        // The strip, the compare blend and the saved-replay tally all read the same desk state.
        RefreshCompare();
        RefreshSequences();
        RefreshClips();
        _seekLabel.Text = $"seek {_booth.SeekLatencyMs:0} ms";
        _bigTimeline?.InvalidateVisual();
        _wallTimeline?.InvalidateVisual();
        if (_expanded) RefreshBigView();
        else RefreshWallFrames();
    }

    string WindowLabel()
    {
        var seconds = Math.Max(1, (int)Math.Round(CameraFeed.ReplayWindowSeconds));
        return seconds % 60 == 0 ? $"{seconds / 60} MIN" : $"{seconds} SEC";
    }

    void RefreshBigView()
    {
        _bigName.Text = _booth.CameraTitle(_booth.SelectedCamera?.Index ?? -1);
        _bigNamePlate.Visibility = _booth.ShowLabels ? Visibility.Visible : Visibility.Collapsed;
        RefreshStoppage();
        _windowLabel.Text = WindowLabel();
        var frame = _booth.DisplayFrame;
        if (!ReferenceEquals(_bigImage.Source, frame)) _bigImage.Source = frame;
        _bigHint.Visibility = frame is null ? Visibility.Visible : Visibility.Collapsed;
        if (_booth.HasReplay)
        {
            _bigHint.Text = $"Waiting for the camera to record its first {WindowLabel().ToLowerInvariant()}…";
            var clock = _booth.ClockAtPlayhead;
            var parts = new List<string>();
            if (clock is not null)
            {
                parts.Add($"GAME {clock.GameClock}");
                parts.Add($"PLAY {clock.PlayClock}");
                if (_booth.ShowStoppage) parts.Add($"STOPPAGE {clock.Stoppage}");
                parts.Add(clock.Period.ToUpperInvariant());
            }
            // Drift belongs on screen with the frame, not only in the wall editor: a review that
            // names a frame must also say how far out the angle is.
            var cameraIndex = _booth.SelectedCamera?.Index ?? -1;
            if (cameraIndex >= 0)
            {
                var drift = _booth.CameraDrift(cameraIndex);
                parts.Add($"DRIFT {drift:+0;-0;0} ms");
            }
            _bigMeta.Text = string.Join("   ·   ", parts);
            _timeLabel.Text = _booth.Back < 0.15 ? "LIVE EDGE" : $"{Math.Round(_booth.Back)}s BACK";
            _frameLabel.Text = _booth.PlayheadReadout;
            _playButton.Content = _booth.IsPlaying ? "Pause" : "Play";
            _updatingScrub = true;
            try
            {
                _scrub.Maximum = Math.Max(1, Math.Min(CameraFeed.ReplayWindowSeconds, _booth.Depth));
                _scrub.Value = Math.Clamp(_booth.Back, 0, _scrub.Maximum);
            }
            finally { _updatingScrub = false; }
        }
        else
        {
            _bigMeta.Text = "Waiting for a finished recording clip";
            _timeLabel.Text = "LIVE";
            _frameLabel.Text = "f 0 · 00:00:00:00";
            _playButton.Content = "Play";
            _updatingScrub = true;
            try { _scrub.Value = 0; } finally { _updatingScrub = false; }
        }
        // Zoom and pan live on the picture layer, so they survive a frame update and a resize.
        ApplyZoom();
        UpdateTelestration();
    }

    /// <summary>Moves in the wall's real grid instead of treating Up as Left. The selected tile
    /// stays in its column, so Up and Down feel vertical even when the last row is incomplete.</summary>
    void MoveSelection(int dx, int dy)
    {
        var count = _booth.Cameras.Count;
        if (count == 0) return;
        var index = Math.Max(0, _booth.SelectedIndex);
        var columns = Math.Max(1, _wallColumns);
        if (dy != 0)
        {
            var row = Math.Clamp(index / columns + dy, 0, (count - 1) / columns);
            index = Math.Min(row * columns + index % columns, count - 1);
        }
        if (dx != 0)
        {
            var target = index + dx;
            if (target < 0 || target >= count) return;
            index = target;
        }
        _booth.Select(index);
        if (_expanded) ToggleExpanded(true);
        else UpdateSelection();
    }

    /// <summary>Runs a camera or replay action bound in Preferences → Keybinds.</summary>
    bool TryReplayAction(string actionId)
    {
        switch (actionId)
        {
            case "camera.left": MoveSelection(-1, 0); return true;
            case "camera.right": MoveSelection(1, 0); return true;
            case "camera.up": MoveSelection(0, -1); return true;
            case "camera.down": MoveSelection(0, 1); return true;
            case "camera.enter":
                if (_booth.SelectedCamera is null)
                {
                    // Enter with nothing selected is a useful gesture: take the first camera.
                    if (_booth.Cameras.Count > 0) _booth.Select(0);
                    UpdateSelection();
                    return true;
                }
                ToggleExpanded(!_expanded);
                return true;
            case "camera.back":
                if (_expanded) ToggleExpanded(false);
                return true;
            case "replay.back":
                _booth.RefreshBuffer();
                _booth.Step(2);
                RefreshUi();
                return true;
            case "replay.forward":
                _booth.Step(-2);
                RefreshUi();
                return true;
            case "replay.live":
                _booth.Seek(0);
                _booth.Pause();
                RefreshUi();
                return true;
            case "replay.start":
                _booth.RefreshBuffer();
                _booth.Seek(_booth.Depth);
                _booth.Pause();
                RefreshUi();
                return true;
            case "replay.playpause":
                _booth.TogglePlay();
                RefreshUi();
                return true;
            case "replay.frameback":
                StepFrame(1);
                return true;
            case "replay.frameforward":
                StepFrame(-1);
                return true;
            case "replay.fieldback":
                StepField(1);
                return true;
            case "replay.fieldforward":
                StepField(-1);
                return true;
            case "replay.prevmark":
                JumpMark(1);
                return true;
            case "replay.nextmark":
                JumpMark(-1);
                return true;
            case "replay.shuttleback":
                Shuttle(-1);
                return true;
            case "replay.shuttleforward":
                Shuttle(1);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// The buffer strip: one activity bar per angle, the marked range, both marks, the live edge and
    /// the shared playhead. It shows what exists in the buffer before a scrub, and a click seeks the
    /// playhead and selects the angle under the pointer, so the strip and the wall share a highlight.
    /// </summary>
    sealed class TimelineStrip : FrameworkElement
    {
        readonly ReplayBoothController _booth;
        readonly Func<(double? In, double? Out)> _marks;
        readonly Action<int> _pick;
        static readonly Brush Track = Frozen(Color.FromRgb(0x14, 0x18, 0x1E));
        static readonly Brush Bar = Frozen(Color.FromRgb(0x2F, 0x6D, 0x5C));
        static readonly Brush BarSelected = Frozen(Color.FromRgb(0x38, 0xD7, 0xA3));
        static readonly Brush Range = Frozen(Color.FromArgb(0x66, 0xFF, 0xD2, 0x66));
        static readonly Brush MarkBrush = Frozen(Color.FromRgb(0xFF, 0xD2, 0x66));
        static readonly Brush Edge = Frozen(Color.FromRgb(0x38, 0xD7, 0xA3));
        static readonly Brush Playhead = Frozen(Color.FromRgb(0xFF, 0xFF, 0xFF));

        static Brush Frozen(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        public TimelineStrip(ReplayBoothController booth, Func<(double? In, double? Out)> marks, Action<int> pick)
        {
            _booth = booth;
            _marks = marks;
            _pick = pick;
            Cursor = Cursors.Hand;
            SnapsToDevicePixels = true;
            ToolTip = "What is in the buffer: one bar per angle, the marks, the marked range and the Live Edge";
        }

        double Max => Math.Max(1, _booth.Depth);
        const double Top = 12;

        double X(double back) => ActualWidth * Math.Clamp(1 - back / Max, 0, 1);

        protected override void OnRender(DrawingContext dc)
        {
            var width = ActualWidth;
            var height = ActualHeight;
            if (width <= 1 || height <= 1) return;
            dc.DrawRoundedRectangle(Track, null, new Rect(0, 0, width, height), 4, 4);
            var (markIn, markOut) = _marks();
            if (markIn is { } inMark && markOut is { } outMark)
            {
                var a = X(inMark);
                var b = X(outMark);
                dc.DrawRectangle(Range, null, new Rect(Math.Min(a, b), 1, Math.Max(1, Math.Abs(a - b)), height - 2));
            }
            var cameras = _booth.Cameras;
            var rows = Math.Max(1, cameras.Count);
            var rowHeight = Math.Max(2.5, (height - Top - 3) / rows);
            for (var index = 0; index < cameras.Count; index++)
            {
                var camera = cameras[index];
                var y = Top + index * rowHeight;
                var selected = index == _booth.SelectedIndex;
                foreach (var (backStart, backEnd) in _booth.CameraActivity(camera.Index))
                {
                    var x1 = X(backEnd);
                    var x2 = X(backStart);
                    dc.DrawRectangle(selected ? BarSelected : Bar, null,
                        new Rect(Math.Min(x1, x2), y, Math.Max(1, Math.Abs(x2 - x1)), Math.Max(2, rowHeight - 1)));
                }
                // A camera that dropped out gets a red cap at the live end of its bar, so the desk
                // says which angle is stale instead of freezing the whole wall.
                if (_booth.CameraUnavailable(camera.Index))
                    dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x8A)), null,
                        new Rect(Math.Max(0, width - 5), y, 4, Math.Max(2, rowHeight - 1)));
            }
            if (markIn is { } inLine) dc.DrawRectangle(MarkBrush, null, new Rect(Math.Clamp(X(inLine) - 1, 0, width - 2), 0, 2, height));
            if (markOut is { } outLine) dc.DrawRectangle(MarkBrush, null, new Rect(Math.Clamp(X(outLine) - 1, 0, width - 2), 0, 2, height));
            dc.DrawRectangle(Edge, null, new Rect(Math.Max(0, width - 2), 0, 2, height));
            if (_booth.HasReplay)
                dc.DrawRectangle(Playhead, null, new Rect(Math.Clamp(X(_booth.Back), 0, width - 1.5), 0, 1.5, height));
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            var point = e.GetPosition(this);
            var width = Math.Max(1, ActualWidth);
            _booth.Seek(Math.Clamp((1 - point.X / width) * Max, 0, Max));
            var cameras = _booth.Cameras;
            if (cameras.Count > 0)
            {
                var rowHeight = Math.Max(2.5, (ActualHeight - Top - 3) / Math.Max(1, cameras.Count));
                var row = (int)Math.Clamp((point.Y - Top) / rowHeight, 0, cameras.Count - 1);
                _pick(cameras[row].Index);
            }
            e.Handled = true;
            InvalidateVisual();
        }
    }

    // ---------- Stage 2 telestration ----------

    int _lastTelestrationCamera = -2;

    StackPanel BuildTelestrationRow()
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0)
        };
        _drawButton.Click += (_, _) => ToggleTelestration();
        _exportAnnotatedButton.Click += (_, _) => ExportAnnotatedClip();
        _presenterAButton.Click += (_, _) => SelectPresenter("A");
        _presenterBButton.Click += (_, _) => SelectPresenter("B");
        row.Children.Add(_drawButton);
        row.Children.Add(_exportAnnotatedButton);
        row.Children.Add(new TextBlock
        {
            Text = "DRAW AS",
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB4)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 6, 0)
        });
        row.Children.Add(_presenterAButton);
        row.Children.Add(_presenterANameBox);
        row.Children.Add(_presenterBButton);
        row.Children.Add(_presenterBNameBox);
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0) };
        stack.Children.Add(row);
        _telestrationToolbar = new TelestrationToolbar(_telestration)
        {
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 3, 0, 0)
        };
        _telestrationToolbar.Status += message => _status.Text = message;
        stack.Children.Add(_telestrationToolbar);
        return stack;
    }

    void ToggleTelestration() => SetTelestrationDrawing(!_telestration.DrawEnabled);

    void SetTelestrationDrawing(bool on)
    {
        _telestration.DrawEnabled = on;
        if (_telestrationToolbar is not null)
            _telestrationToolbar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _drawButton.Content = on ? "Draw ON" : "Draw";
        if (on)
        {
            _telestration.Focus();
            _status.Text = "TELESTRATION · draw on the frame · 1–9 tools · Ctrl+Z undo · Esc leaves the frame";
        }
        else _status.Text = "TELESTRATION OFF · picture pan and zoom work again";
        UpdateTelestration();
    }

    void SelectPresenter(string slot)
    {
        _activePresenter = string.Equals(slot, "B", StringComparison.OrdinalIgnoreCase) ? "B" : "A";
        _syncingPresenters = true;
        try
        {
            _telestration.Presenter = _activePresenter == "A" ? PresenterName(_presenterANameBox.Text, "Operator") : PresenterName(_presenterBNameBox.Text, "Guest");
            _telestration.ColorHex = _activePresenter == "A" ? _presenterAColor : _presenterBColor;
        }
        finally { _syncingPresenters = false; }
        RefreshPresenterButtons();
        _status.Text = $"PRESENTER · {_telestration.Presenter} · drawing color {(_activePresenter == "A" ? _presenterAColor : _presenterBColor)}";
        PublishAnnotations();
    }

    void PresenterNameChanged()
    {
        if (_syncingPresenters) return;
        if (_activePresenter == "A") _telestration.Presenter = PresenterName(_presenterANameBox.Text, "Operator");
        else _telestration.Presenter = PresenterName(_presenterBNameBox.Text, "Guest");
        RefreshPresenterButtons();
        PublishAnnotations();
    }

    static string PresenterName(string? text, string fallback)
    {
        var clean = (text ?? "").Trim();
        return clean.Length == 0 ? fallback : clean;
    }

    void RefreshPresenterButtons()
    {
        _presenterAButton.Content = _activePresenter == "A" ? "P1 ON" : "P1";
        _presenterBButton.Content = _activePresenter == "B" ? "P2 ON" : "P2";
    }

    void OnTelestrationChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(OnTelestrationChanged); return; }
        RememberActiveAnnotationSet();
        PublishAnnotations();
    }

    void OnTelestrationStateChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(OnTelestrationStateChanged); return; }
        PublishAnnotations();
    }

    static string SafeAnnotationPart(string value)
    {
        var clean = string.IsNullOrWhiteSpace(value) ? "desk" : value.Trim();
        return string.Concat(clean.Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '_' : character));
    }

    void EnsureReviewAnnotationLoaded()
    {
        var key = "review:" + _booth.GameId;
        if (string.Equals(_annotationKey, key, StringComparison.OrdinalIgnoreCase)) return;
        _annotationKey = key;
        _lastTelestrationCamera = -2;
        var path = AppPaths.Combine("annotations", $"review-{SafeAnnotationPart(_booth.GameId)}.annotations.json");
        var loaded = AnnotationStore.Load(path);
        var document = loaded ?? new AnnotationDocument();
        _telestration.SetDocument(document, path);
        RestoreCameraAnnotationSet(force: true);
    }

    void RestoreCameraAnnotationSet(bool force = false)
    {
        var camera = _booth.SelectedCamera?.Index ?? -1;
        if (camera < 0) return;
        var remembered = _booth.LastAnnotationSet(camera);
        if (!string.IsNullOrWhiteSpace(remembered)
            && _telestration.Document.Sets.Any(set => string.Equals(set.Id, remembered, StringComparison.OrdinalIgnoreCase)))
        {
            _telestration.ActiveSetId = remembered;
            return;
        }
        if (force)
        {
            var active = _telestration.Document.ActiveSet;
            if (active is not null) _telestration.ActiveSetId = active.Id;
        }
    }

    void RememberActiveAnnotationSet()
    {
        var camera = _booth.SelectedCamera?.Index ?? -1;
        if (camera < 0) return;
        var setId = _telestration.ActiveSetId ?? _telestration.ActiveSet?.Id;
        if (!string.IsNullOrWhiteSpace(setId)) _booth.RememberAnnotationSet(camera, setId);
    }

    void EnterClipAnnotation(string path, double durationSeconds)
    {
        _activeAnnotationClip = (path ?? "").Trim();
        _activeClipDuration = durationSeconds;
        _remoteClipDocument = _activeAnnotationClip.Length > 0
            ? AnnotationStore.Load(AnnotationStore.PathForClip(_activeAnnotationClip))
            : null;
        PublishAnnotations();
    }

    void UpdateTelestration()
    {
        if (!_expanded)
        {
            if (_telestration.DrawEnabled) SetTelestrationDrawing(false);
            AnnotationRemote.Clear();
            return;
        }
        EnsureReviewAnnotationLoaded();
        var camera = _booth.SelectedCamera?.Index ?? -1;
        if (_lastTelestrationCamera != camera)
        {
            _lastTelestrationCamera = camera;
            _telestration.CameraIndex = camera;
            RestoreCameraAnnotationSet();
        }
        _telestration.Frame = _booth.FrameAtPlayhead;
        _telestration.Backdrop = _booth.DisplayFrame;
        RememberActiveAnnotationSet();
        PublishAnnotations();
    }

    void PublishAnnotations()
    {
        if (_publishingAnnotations) return;
        if (!_expanded)
        {
            AnnotationRemote.Clear();
            return;
        }
        _publishingAnnotations = true;
        try
        {
            var camera = _booth.SelectedCamera?.Index ?? -1;
            var document = _telestration.Document;
            document.Normalize();
            var setId = _telestration.ActiveSetId ?? document.ActiveSetId;
            var presenterA = new AnnotationPresenter { Name = PresenterName(_presenterANameBox.Text, "Operator"), Color = _presenterAColor };
            var presenterB = new AnnotationPresenter { Name = PresenterName(_presenterBNameBox.Text, "Guest"), Color = _presenterBColor };
            var activeName = PresenterName(_telestration.Presenter, _activePresenter == "A" ? presenterA.Name : presenterB.Name);
            var activeColor = string.Equals(activeName, presenterA.Name, StringComparison.OrdinalIgnoreCase) ? presenterA.Color
                : string.Equals(activeName, presenterB.Name, StringComparison.OrdinalIgnoreCase) ? presenterB.Color
                : _telestration.ColorHex;
            var presenters = new List<AnnotationPresenter> { presenterA, presenterB };
            if (presenters.All(item => !string.Equals(item.Name, activeName, StringComparison.OrdinalIgnoreCase)))
                presenters.Add(new AnnotationPresenter { Name = activeName, Color = activeColor });
            AnnotationRemoteClip? clip = null;
            if (_activeAnnotationClip.Length > 0 && File.Exists(_activeAnnotationClip))
            {
                var duration = _activeClipDuration > 0.05 ? _activeClipDuration : Math.Max(1, _booth.Depth);
                clip = new AnnotationRemoteClip
                {
                    Path = _activeAnnotationClip,
                    Name = Path.GetFileName(_activeAnnotationClip),
                    StartFrame = 0,
                    EndFrame = (int)Math.Round(duration * _booth.FrameRate),
                    FrameRate = _booth.FrameRate,
                    DurationSeconds = duration
                };
            }
            var frame = _booth.FrameAtPlayhead;
            var frameJpeg = _booth.FrameJpeg(camera, replay: true);
            var set = document.SetFor(camera, setId);
            var marks = document.MarksAt(frame, camera, set.Id).Select(mark => mark.Copy()).ToList();
            var clipSets = (_remoteClipDocument ?? new AnnotationDocument()).Sets.Select(item => item.Copy()).ToList();
            AnnotationRemote.Publish(new AnnotationRemoteSnapshot
            {
                Active = true,
                Frame = frame,
                CameraIndex = camera,
                CameraLabel = _booth.CameraTitle(camera),
                SetId = set.Id,
                SetName = set.Name,
                PresenterName = activeName,
                PresenterColor = activeColor,
                Presenters = presenters,
                Marks = marks,
                ClipSets = clipSets,
                Clip = clip
            }, frameJpeg);
        }
        finally { _publishingAnnotations = false; }
    }

    AnnotationDocument BuildClipDocument(double markInBack, double durationSeconds, string clipPath)
    {
        var document = _telestration.Document.Copy();
        var baseFrame = (int)Math.Round(Math.Max(0, markInBack) * _booth.FrameRate);
        var maxFrame = Math.Max(0, (int)Math.Round(Math.Max(0, durationSeconds) * _booth.FrameRate));
        foreach (var set in document.Sets)
            foreach (var mark in set.Marks)
                mark.Frame = Math.Clamp(baseFrame - mark.Frame, 0, maxFrame);
        document.ClipPath = clipPath;
        document.Normalize();
        return document;
    }

    /// <summary>Copies the review drawing beside the saved replay, mapped from review frames to clip-local frames.</summary>
    void SaveAnnotationsBesideClip(string clipPath, double markInBack, double durationSeconds)
    {
        try
        {
            var document = BuildClipDocument(markInBack, durationSeconds, clipPath);
            AnnotationStore.Save(document, AnnotationStore.PathForClip(clipPath));
        }
        catch { }
    }

    void ExportAnnotatedClip()
    {
        var source = _lastSavedReplay.Length > 0 && File.Exists(_lastSavedReplay) ? _lastSavedReplay
            : _activeAnnotationClip.Length > 0 && File.Exists(_activeAnnotationClip) ? _activeAnnotationClip : "";
        if (source.Length == 0)
        {
            _status.Text = "ANNOTATED EXPORT · save a replay first, then export its drawing";
            _markStatus.Text = "Save the marked replay, then press Export annotated clip.";
            return;
        }
        var duration = string.Equals(source, _lastSavedReplay, StringComparison.OrdinalIgnoreCase)
            ? _lastSavedDuration : _activeClipDuration;
        if (duration <= 0.05)
        {
            _status.Text = "ANNOTATED EXPORT · mark IN and OUT, save the replay, then export it";
            return;
        }
        AnnotationDocument? document;
        if (string.Equals(source, _lastSavedReplay, StringComparison.OrdinalIgnoreCase))
        {
            document = BuildClipDocument(_lastSavedMarkIn, duration, source);
            AnnotationStore.Save(document, AnnotationStore.PathForClip(source));
        }
        else document = AnnotationStore.Load(AnnotationStore.PathForClip(source));
        if (document is null || !document.Sets.Any(set => set.Marks.Count > 0))
        {
            _status.Text = "ANNOTATED EXPORT · this clip has no drawing yet";
            _markStatus.Text = "Draw on the clip or its review frames first, then export again.";
            return;
        }
        var folder = Path.GetDirectoryName(source) ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "ScorePlus Replays");
        var stem = Path.GetFileNameWithoutExtension(source);
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export annotated clip",
            Filter = "Annotated clip (*.mp4)|*.mp4",
            DefaultExt = ".mp4",
            InitialDirectory = folder,
            FileName = $"{stem}-annotated.mp4"
        };
        if (dialog.ShowDialog(this) != true) return;
        _status.Text = "ANNOTATED EXPORT · burning the drawing into the clip…";
        _markStatus.Text = "ANNOTATED EXPORT · rendering frames…";
        var camera = _booth.SelectedCamera?.Index ?? -1;
        var result = AnnotationExport.ExportClip(source, dialog.FileName, document, 0, 0, duration,
            _booth.FrameRate, camera);
        _status.Text = result.Message;
        _markStatus.Text = result.Message;
        if (result.Success) AnnotationRemote.Clear();
    }

    void PreviewChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(PreviewChanged); return; }
        if (PreviewSync.LastChange == PreviewChange.Live) return;
        if (_expanded) RefreshBigView();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        // Typing a replay name or a number must never trigger a review shortcut.
        if (Keyboard.FocusedElement is TextBox || Keyboard.FocusedElement is ComboBox)
        {
            base.OnPreviewKeyDown(e);
            return;
        }
        // Enter finishes the edit strip and returns to the wall. Previously the edit guard swallowed
        // it, so pressing Enter in that state felt as though the booth's keyboard had stopped working.
        if (_editing)
        {
            if (key is Key.Enter or Key.Escape)
            {
                ToggleEditing();
                e.Handled = true;
                return;
            }
            base.OnPreviewKeyDown(e);
            return;
        }
        if (_expanded && _telestration.DrawEnabled && _telestration.HandleKey(key, Keyboard.Modifiers))
        {
            e.Handled = true;
            return;
        }
        // Every arrow and the replay transport can be rebound. A binding wins over the built-in
        // gesture; the A/D/W/S and arrow fallbacks keep the booth usable before anything is bound.
        // This booth's own list first, then the console's camera and replay keys, so an existing
        // binding keeps working while a key can also be set for the booth alone.
        var keySettings = KeybindStore.Load();
        var bound = KeybindStore.Match(keySettings, WindowKeys.ReplayBooth, key, Keyboard.Modifiers)
            ?? KeybindStore.Match(keySettings, key, Keyboard.Modifiers);
        if (bound is not null && TryReplayAction(bound))
        {
            e.Handled = true;
            return;
        }
        // A bound console action is not this window's to consume. Falling through keeps Enter and
        // the arrow fallbacks working when a global binding happens to use one of those keys.
        switch (key)
        {
            case Key.Enter:
                if (_booth.SelectedCamera is null && _booth.Cameras.Count > 0)
                {
                    _booth.Select(0);
                    UpdateSelection();
                    e.Handled = true;
                    return;
                }
                if (_booth.SelectedCamera is not null)
                {
                    ToggleExpanded(!_expanded);
                    e.Handled = true;
                }
                return;
            case Key.Left: MoveSelection(-1, 0); e.Handled = true; return;
            case Key.Right: MoveSelection(1, 0); e.Handled = true; return;
            case Key.Up: MoveSelection(0, -1); e.Handled = true; return;
            case Key.Down: MoveSelection(0, 1); e.Handled = true; return;
            case Key.Escape:
                if (_expanded)
                {
                    ToggleExpanded(false);
                    e.Handled = true;
                }
                else if (_booth.HasSelection)
                {
                    // On the wall Escape is "stop pointing at a camera": the green outline goes and
                    // the pictures stay exactly where they are.
                    _booth.ClearSelection();
                    UpdateSelection();
                    _status.Text = "Wall ready · no camera selected · arrows pick one";
                    e.Handled = true;
                }
                return;
            case Key.A: if (TryReplayAction("replay.back")) e.Handled = true; return;
            case Key.D: if (TryReplayAction("replay.forward")) e.Handled = true; return;
            case Key.W: if (TryReplayAction("replay.live")) e.Handled = true; return;
            case Key.S: if (TryReplayAction("replay.start")) e.Handled = true; return;
            // J/K/L shuttle, comma and period for single frames, Space for play/pause: the standard
            // review keys, each of which can also be rebound in this window's keybind list.
            case Key.J: Shuttle(-1); e.Handled = true; return;
            case Key.K: _booth.Pause(); RefreshUi(); e.Handled = true; return;
            case Key.L: Shuttle(1); e.Handled = true; return;
            case Key.OemComma: StepFrame(1); e.Handled = true; return;
            case Key.OemPeriod: StepFrame(-1); e.Handled = true; return;
            case Key.Space: if (TryReplayAction("replay.playpause")) e.Handled = true; return;
            // Review extras: compare two angles, cycle the compare angle, and drop the zoom.
            case Key.C: ToggleCompare(!_booth.CompareEnabled); e.Handled = true; return;
            case Key.V: _booth.CycleCompare(1); RefreshCompare(); e.Handled = true; return;
            case Key.Z: _booth.ResetView(); ApplyZoom(); _status.Text = "VIEW · whole frame"; e.Handled = true; return;
        }
        base.OnPreviewKeyDown(e);
    }
}
