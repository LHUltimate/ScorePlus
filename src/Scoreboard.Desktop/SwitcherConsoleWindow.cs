using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// The production switcher operator surface: a working on-screen panel built from the selected
/// profile (Blackmagic ATEM, Grass Valley, generic MIDI, keyboard), live hardware connections via
/// <see cref="SwitcherConsoleService"/>, and a per-control binding editor. Every button and fader
/// runs through the same router as attached hardware, so the on-screen panel is also a way to test
/// a mapping. The host owns the service so the console keeps running when the window is closed.
/// </summary>
public sealed class SwitcherConsoleWindow : Window
{
    readonly SwitcherConsoleService _service;
    readonly SwitcherConsoleActions _actions;
    readonly string _theme;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(450) };

    readonly TextBlock _summary = new() { FontSize = 16, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _status = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _connection = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _profileHint = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    readonly TextBlock _consoleTitle = new() { FontSize = 12, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 6) };
    readonly TextBlock _editorTitle = new() { FontSize = 12, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 6) };

    readonly ComboBox _profileBox = new() { MinHeight = 30, MinWidth = 300, Margin = new Thickness(0, 0, 8, 6) };
    readonly CheckBox _midiToggle = new() { Content = "MIDI input", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 6) };
    readonly ComboBox _midiDeviceBox = new()
    {
        MinWidth = 200, MinHeight = 28, Margin = new Thickness(0, 0, 10, 6), VerticalContentAlignment = VerticalAlignment.Center,
        ToolTip = "All MIDI inputs listens to every MIDI controller on this machine at the same time. Pick one device to ignore the rest."
    };
    readonly CheckBox _networkToggle = new() { Content = "Network port", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 6) };
    readonly TextBox _networkPortBox = new() { Width = 64, MinHeight = 28, Margin = new Thickness(0, 0, 10, 6), VerticalContentAlignment = VerticalAlignment.Center };
    readonly ComboBox _nativeDeviceBox = new()
    {
        MinWidth = 170, MinHeight = 28, Margin = new Thickness(0, 0, 8, 6), VerticalContentAlignment = VerticalAlignment.Center,
        ToolTip = "Native network control: connect to a Blackmagic ATEM, a Grass Valley GVG-100 switcher, or a Grass Valley K-Frame / X-Frame / XP-Frame over CPL on TCP 5000. K-Frame commands also drive the frame from bindings."
    };
    readonly TextBox _nativeHostBox = new()
    {
        Width = 120, MinHeight = 28, Margin = new Thickness(0, 0, 4, 6), VerticalContentAlignment = VerticalAlignment.Center,
        ToolTip = "IP address or host name of the ATEM, Grass Valley or K-Frame frame"
    };
    readonly TextBox _nativePortBox = new()
    {
        Width = 64, MinHeight = 28, Margin = new Thickness(0, 0, 10, 6), VerticalContentAlignment = VerticalAlignment.Center,
        ToolTip = "Native network port (0 uses the protocol default: 9910 for ATEM, 12345 for Grass Valley, 5000 for K-Frame CPL)"
    };
    readonly CheckBox _serialToggle = new() { Content = "Serial", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 6) };
    readonly TextBox _serialPortBox = new() { Width = 78, MinHeight = 28, Margin = new Thickness(0, 0, 4, 6), VerticalContentAlignment = VerticalAlignment.Center };
    readonly TextBox _serialBaudBox = new() { Width = 64, MinHeight = 28, Margin = new Thickness(0, 0, 10, 6), VerticalContentAlignment = VerticalAlignment.Center };
    readonly CheckBox _labelOutputToggle = new()
    {
        Content = "LED labels to hardware", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 6),
        ToolTip = "Send every LED label to the connected hardware: LABEL lines to line-protocol and serial panels, input source names to an ATEM switcher, and key screens on Stream Deck panels."
    };
    readonly CheckBox _streamDeckToggle = new()
    {
        Content = "Stream Deck USB", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 6),
        ToolTip = "Use connected Elgato Stream Deck panels directly over USB: keys run bindings and their screens show the LED labels. No Stream Deck software is needed; apply connections again after plugging one in."
    };
    readonly CheckBox _loupDeckToggle = new()
    {
        Content = "Loupedeck USB", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 6),
        ToolTip = "Use connected Loupedeck Live/Live S/CT or Razer Stream Controller panels directly over USB: buttons, touch zones and dial turns run bindings, the touch screens (including the CT wheel screen) show the zone LED labels and the RGB LEDs light for the active cameras. Brightness, vibration and an old 0.1.x network panel can be set beside this box. No vendor software is needed; apply connections again after plugging one in."
    };
    readonly TextBox _loupHostBox = new()
    {
        Width = 110, MinHeight = 28, Margin = new Thickness(0, 0, 6, 6), VerticalContentAlignment = VerticalAlignment.Center,
        ToolTip = "Optional network address for a Loupedeck on old 0.1.x network firmware (for example 100.127.1.1 or ws://host:port). Leave empty to find panels automatically over USB."
    };
    readonly ComboBox _loupBrightnessBox = new()
    {
        MinWidth = 96, MinHeight = 28, Margin = new Thickness(0, 0, 6, 6), VerticalContentAlignment = VerticalAlignment.Center,
        ItemsSource = new[] { "100%", "90%", "80%", "70%", "60%", "50%", "40%", "30%", "20%", "10%", "0%" },
        SelectedIndex = 0,
        ToolTip = "Screen brightness for connected Loupedeck panels. 0% turns the screens off."
    };
    readonly CheckBox _loupVibrationToggle = new()
    {
        Content = "Loupedeck vibration", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 6),
        ToolTip = "Vibrate the Loupedeck when a button is pressed."
    };
    readonly CheckBox _usbHidToggle = new()
    {
        Content = "USB HID panels", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 6),
        ToolTip = "Use connected generic USB HID button boxes, foot pedals, gamepads, joysticks and HOTAS controllers: buttons become hid:btn:<n> and axes hid:axis:<n>. Pick the Generic USB HID controller profile for switching or the USB HID replay controller profile for replay transport and jog/scrub. The Replay Booth also reads a gamepad directly while open. Apply connections again after plugging one in."
    };
    readonly CheckBox _globalKeysToggle = new()
    {
        Content = "Global keys", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 6),
        ToolTip = "Catch the bound key: controls from any ScorePlus window in front (not only the console), so an X-Keys style USB keypad or macro pad works while ScorePlus is focused. Keys typed in other apps and text fields are ignored."
    };
    readonly CheckBox _midiLabelToggle = new()
    {
        Content = "MIDI labels", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 6),
        ToolTip = "Send every LED label to the LCD strips of a MIDI console (X-Touch/X-Touch Extender in Xctl mode, or Mackie MCU). Turn LED labels to hardware on and pick the output device."
    };
    readonly ComboBox _midiLabelDeviceBox = new()
    {
        MinWidth = 200, MinHeight = 28, Margin = new Thickness(0, 0, 8, 6), VerticalContentAlignment = VerticalAlignment.Center,
        ToolTip = "MIDI output device whose LCD strips show the LED labels. Off turns MIDI label output off."
    };
    readonly ComboBox _midiLabelFormatBox = new()
    {
        MinWidth = 130, MinHeight = 28, Margin = new Thickness(0, 0, 10, 6), VerticalContentAlignment = VerticalAlignment.Center,
        ToolTip = "MIDI display protocol: Auto uses X-Touch Xctl for X-Touch/Behringer devices and Mackie MCU for everything else."
    };
    readonly CheckBox _midiLightsToggle = new()
    {
        Content = "MIDI lights", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 6),
        ToolTip = "Light the pad and button LEDs on a MIDI panel for the active cameras and layout, so a Launchpad, APC Mini, nanoKONTROL or X-Touch Mini is not dark. Best effort; some boards have no LED output."
    };
    readonly ComboBox _midiLightsDeviceBox = new()
    {
        MinWidth = 190, MinHeight = 28, Margin = new Thickness(0, 0, 10, 6), VerticalContentAlignment = VerticalAlignment.Center,
        ToolTip = "MIDI output device that receives pad/button LED feedback. Auto uses the MIDI label device when set, otherwise the first MIDI output."
    };
    readonly Button _applyConnections = new() { Content = "Apply connections", MinHeight = 28, Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 6, 6) };
    readonly Button _learnButton = new() { Content = "Learn…", MinHeight = 28, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 6) };
    readonly Button _resetButton = new() { Content = "Reset defaults", MinHeight = 28, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 6) };

    readonly WrapPanel _consoleRows = new() { Orientation = Orientation.Vertical };
    readonly StackPanel _quickStrip = new() { Margin = new Thickness(0, 0, 0, 8) };
    readonly StackPanel _bindingPanel = new();
    readonly ComboBox _bindingFilter = new() { Width = 150, MinHeight = 26, FontSize = 11, Margin = new Thickness(0, 0, 8, 4) };
    readonly TextBox _bindingSearch = new() { Width = 220, MinHeight = 26, FontSize = 11, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 4), ToolTip = "Filter bindings by control name, LED label, command or target" };
    readonly TextBlock _bindingCount = new() { FontSize = 10, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 4) };
    readonly Dictionary<string, TextBlock> _ledDisplays = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, SwitcherFader> _faders = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _extraControlIds = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<Key> _keysDown = [];
    readonly Brush _accent;
    bool _building;

    public SwitcherConsoleWindow(SwitcherConsoleService service, SwitcherConsoleActions actions, string theme = "Dark")
    {
        _service = service;
        _actions = actions;
        _theme = theme;
        var palette = ThemeManager.ChromeColors(theme);
        try
        {
            var preferences = PreferencesStore.Load();
            _accent = new SolidColorBrush(UiPalette.Accent(preferences));
            _accent.Freeze();
        }
        catch
        {
            _accent = new SolidColorBrush(Color.FromRgb(0x38, 0xD7, 0xA3));
            _accent.Freeze();
        }

        Title = "ScorePlus — Production Switcher";
        Width = 1460;
        Height = 900;
        MinWidth = 1080;
        MinHeight = 660;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Segoe UI");
        WindowOwnerGuard.Attach(this);

        var root = new Grid { Margin = new Thickness(14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // ---- header ----
        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 10) };
        // The scoreboard controller hardware desk shares the main toolbar's 🕹 icon and now lives
        // here in the Production Switcher too, so the operator can reach the controller settings
        // without leaving the switching window.
        var hardwareButton = new Button
        {
            Content = "🕹 Hardware", MinHeight = 30, FontSize = 11, FontWeight = FontWeights.SemiBold,
            Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 0, 0),
            ToolTip = "Hardware — connect a scoreboard controller and monitor its data"
        };
        hardwareButton.SetResourceReference(Control.BackgroundProperty, "OperatorSurfaceBrush");
        hardwareButton.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        hardwareButton.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
        hardwareButton.Click += (_, _) =>
        {
            if (_actions.OpenHardware is null) { _status.Text = "Hardware settings are not attached."; return; }
            _actions.OpenHardware.Invoke();
        };
        var headerActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        headerActions.Children.Add(hardwareButton);
        DockPanel.SetDock(headerActions, Dock.Right);
        header.Children.Add(headerActions);
        var titleStack = new StackPanel();
        titleStack.Children.Add(new TextBlock { Text = "PRODUCTION SWITCHER", FontSize = 20, FontWeight = FontWeights.Bold });
        titleStack.Children.Add(new TextBlock
        {
            Text = "Run the whole show from one board: buttons, faders and the T-bar can be bound to cameras, layouts, transitions, individual macros, talkback, lighting, venue moments, wayfinding playlists, takeovers, media and any Control Room window. Preview first, or turn on direct mode to skip preview.",
            FontSize = 10, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0), Opacity = 0.8
        });
        DockPanel.SetDock(titleStack, Dock.Left);
        header.Children.Add(titleStack);
        root.Children.Add(header);

        // ---- profile + connections ----
        var top = new StackPanel();
        var profileRow = new WrapPanel();
        profileRow.Children.Add(Caption("PANEL"));
        _profileBox.ItemsSource = SwitcherProfiles.All;
        _profileBox.SelectionChanged += ProfileBox_Changed;
        profileRow.Children.Add(_profileBox);
        _learnButton.Click += (_, _) => ToggleLearn();
        _resetButton.Click += (_, _) => ResetDefaults();
        profileRow.Children.Add(_learnButton);
        profileRow.Children.Add(_resetButton);
        top.Children.Add(profileRow);
        var connectionRow = new WrapPanel();
        connectionRow.Children.Add(Caption("INPUTS"));
        connectionRow.Children.Add(_midiToggle);
        connectionRow.Children.Add(_midiDeviceBox);
        _midiDeviceBox.SelectionChanged += (_, _) => MidiDeviceChanged();
        connectionRow.Children.Add(_networkToggle);
        connectionRow.Children.Add(_networkPortBox);
        connectionRow.Children.Add(Caption("NATIVE"));
        _nativeDeviceBox.ItemsSource = new[]
        {
            new NativeDeviceChoice(SwitcherNativeDevice.None, "None"),
            new NativeDeviceChoice(SwitcherNativeDevice.BlackmagicAtem, "Blackmagic ATEM"),
            new NativeDeviceChoice(SwitcherNativeDevice.GrassValley, "Grass Valley GVG-100"),
            new NativeDeviceChoice(SwitcherNativeDevice.KFrame, "Grass Valley K-Frame (CPL)")
        };
        _nativeDeviceBox.SelectedIndex = 0;
        connectionRow.Children.Add(_nativeDeviceBox);
        connectionRow.Children.Add(_nativeHostBox);
        connectionRow.Children.Add(_nativePortBox);
        connectionRow.Children.Add(_serialToggle);
        connectionRow.Children.Add(_serialPortBox);
        connectionRow.Children.Add(Caption("BAUD"));
        connectionRow.Children.Add(_serialBaudBox);
        connectionRow.Children.Add(_streamDeckToggle);
        connectionRow.Children.Add(_loupDeckToggle);
        connectionRow.Children.Add(_loupHostBox);
        connectionRow.Children.Add(_loupBrightnessBox);
        connectionRow.Children.Add(_loupVibrationToggle);
        connectionRow.Children.Add(_usbHidToggle);
        connectionRow.Children.Add(_globalKeysToggle);
        connectionRow.Children.Add(_labelOutputToggle);
        _midiLabelFormatBox.ItemsSource = new[]
        {
            new MidiLabelFormatChoice(SwitcherMidiLabelFormat.Auto, "Auto"),
            new MidiLabelFormatChoice(SwitcherMidiLabelFormat.XTouchXctl, "X-Touch Xctl"),
            new MidiLabelFormatChoice(SwitcherMidiLabelFormat.MackieMcu, "Mackie MCU")
        };
        _midiLabelFormatBox.SelectedIndex = 0;
        connectionRow.Children.Add(_midiLabelToggle);
        connectionRow.Children.Add(_midiLabelDeviceBox);
        connectionRow.Children.Add(_midiLabelFormatBox);
        connectionRow.Children.Add(_midiLightsToggle);
        connectionRow.Children.Add(_midiLightsDeviceBox);
        _applyConnections.Click += (_, _) => ApplyConnections();
        connectionRow.Children.Add(_applyConnections);
        top.Children.Add(connectionRow);
        top.Children.Add(_connection);
        Grid.SetRow(top, 1);
        root.Children.Add(top);

        // ---- monitors ----
        var monitors = new Border
        {
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 6, 0, 10),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1)
        };
        monitors.SetResourceReference(Border.BackgroundProperty, "OperatorSurfaceBrush");
        monitors.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        var monitorStack = new StackPanel();
        monitorStack.Children.Add(_summary);
        monitorStack.Children.Add(_status);
        monitors.Child = monitorStack;
        Grid.SetRow(monitors, 2);
        // The body uses row 2; the monitor strip shares the top of the body area through a wrapper.
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(440) });

        var left = new Grid();
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition());
        left.Children.Add(monitors);
        var consoleBorder = new Border
        {
            Padding = new Thickness(12), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1)
        };
        consoleBorder.SetResourceReference(Border.BackgroundProperty, "OperatorPanelBrush");
        consoleBorder.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        var consoleStack = new StackPanel();
        consoleStack.Children.Add(_consoleTitle);
        consoleStack.Children.Add(_profileHint);
        var consoleContent = new StackPanel();
        consoleContent.Children.Add(_quickStrip);
        consoleContent.Children.Add(_consoleRows);
        var consoleScroll = new ScrollViewer
        {
            Content = consoleContent,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var consoleLayout = new Grid();
        consoleLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        consoleLayout.RowDefinitions.Add(new RowDefinition());
        consoleLayout.Children.Add(consoleStack);
        Grid.SetRow(consoleScroll, 1);
        consoleLayout.Children.Add(consoleScroll);
        consoleBorder.Child = consoleLayout;
        Grid.SetRow(consoleBorder, 1);
        left.Children.Add(consoleBorder);
        body.Children.Add(left);

        var editorBorder = new Border
        {
            Padding = new Thickness(10), Margin = new Thickness(10, 0, 0, 0), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1)
        };
        editorBorder.SetResourceReference(Border.BackgroundProperty, "OperatorPanelBrush");
        editorBorder.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        var editorHeader = new StackPanel();
        editorHeader.Children.Add(_editorTitle);
        editorHeader.Children.Add(new TextBlock
        {
            Text = "Every control of the panel and every learned control is listed here. Pick a command, a specific target, the LED label above the button, and Direct to skip preview. The list scrolls; use the filter and search to find any binding.",
            FontSize = 10, TextWrapping = TextWrapping.Wrap, Opacity = 0.8, Margin = new Thickness(0, 0, 0, 8)
        });
        _bindingFilter.ItemsSource = new[] { "All controls", "Bound only", "Unbound only" };
        _bindingFilter.SelectedIndex = 0;
        _bindingFilter.SelectionChanged += (_, _) => { if (!_building) RebuildBindings(); };
        _bindingSearch.TextChanged += (_, _) => { if (!_building) RebuildBindings(); };
        var filterRow = new WrapPanel();
        filterRow.Children.Add(_bindingFilter);
        filterRow.Children.Add(_bindingSearch);
        filterRow.Children.Add(_bindingCount);
        editorHeader.Children.Add(filterRow);
        var editorLayout = new Grid();
        editorLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        editorLayout.RowDefinitions.Add(new RowDefinition());
        editorLayout.Children.Add(editorHeader);
        var bindingScroll = new ScrollViewer
        {
            Content = _bindingPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(bindingScroll, 1);
        editorLayout.Children.Add(bindingScroll);
        editorBorder.Child = editorLayout;
        Grid.SetColumn(editorBorder, 1);
        body.Children.Add(editorBorder);

        Grid.SetRow(body, 2);
        root.Children.Add(body);

        // Footer hint.
        var footer = new TextBlock
        {
            Text = "Line protocol on the network/serial input: BUTTON <control> [0|1] · PAD <control> · FADER <control> <0..1> · KEY <name> · NOTE <n> [velocity] · CC <n> <0..127>. Native network connects to a Blackmagic ATEM or Grass Valley switcher over its own protocol so its program, preview and T-bar changes drive learnable controls. USB HID gamepads and joysticks are shared with the Replay Booth; use the USB HID replay controller profile or bind hid:btn:<n> / hid:axis:<n> to replay commands. Learned CC and HID axis faders can sweep with Continuous sweep and Sweep max. A T-bar or fader bound to a layout take is a live crossfade while the transition is Fade: both layouts blend with the lever, and at the top the take completes and live and preview swap. Other take faders fire once past the halfway point.",
            FontSize = 10, TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 8, 0, 0)
        };
        Grid.SetRow(footer, 3);
        root.Children.Add(footer);

        Content = root;
        ThemeManager.Apply(this, theme);

        _service.LastEventChanged += OnLastEvent;
        _service.DocumentChanged += OnDocumentChanged;
        _service.StatusChanged += OnServiceStatus;
        _service.ControlObserved += OnControlObserved;
        PreviewKeyDown += OnWindowKeyDown;
        PreviewKeyUp += OnWindowKeyUp;
        _timer.Tick += (_, _) => RefreshMonitors();
        Loaded += (_, _) =>
        {
            RefreshConnectionFields();
            RebuildProfile();
            RebuildConsole();
            RebuildBindings();
            RefreshMonitors();
            _timer.Start();
            Focus();
        };
        Closed += (_, _) =>
        {
            _timer.Stop();
            _service.LearnMode = false;
            _service.LastEventChanged -= OnLastEvent;
            _service.DocumentChanged -= OnDocumentChanged;
            _service.StatusChanged -= OnServiceStatus;
            _service.ControlObserved -= OnControlObserved;
            PreviewKeyDown -= OnWindowKeyDown;
            PreviewKeyUp -= OnWindowKeyUp;
        };
    }

    static TextBlock Caption(string text) => new()
    {
        Text = text, FontSize = 10, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 6, 6), Opacity = 0.75
    };

    void OnLastEvent(string text) => Dispatcher.BeginInvoke(() => { _status.Text = text; RefreshMonitors(); });
    void OnServiceStatus(string text) => Dispatcher.BeginInvoke(() => { _connection.Text = text; });

    void OnDocumentChanged() => Dispatcher.BeginInvoke(() =>
    {
        RefreshConnectionFields();
        RebuildProfile();
        RebuildConsole();
        RebuildBindings();
    });

    void RefreshMonitors()
    {
        if (_summary is null) return;
        try { _summary.Text = _actions.Summary?.Invoke() ?? "Program ready"; }
        catch { _summary.Text = "Program summary unavailable"; }
        // When a connected K-Frame sends its source names, refresh the LED plates that show them.
        var version = _service.KFrameNamesVersion;
        if (version != _kframeNamesVersion)
        {
            _kframeNamesVersion = version;
            foreach (var controlId in _ledDisplays.Keys.ToArray()) UpdateLed(controlId);
        }
    }

    void RefreshConnectionFields()
    {
        _building = true;
        try
        {
            _profileBox.SelectedItem = SwitcherProfiles.Find(_service.Document.ActiveProfileId);
            _midiToggle.IsChecked = _service.Document.EnableMidi;
            RefreshMidiDevices();
            RefreshMidiLabelDevices();
            _networkToggle.IsChecked = _service.Document.EnableNetwork;
            _networkPortBox.Text = _service.Document.NetworkPort.ToString(CultureInfo.InvariantCulture);
            var nativeChoices = _nativeDeviceBox.ItemsSource as IEnumerable<NativeDeviceChoice>;
            _nativeDeviceBox.SelectedItem = nativeChoices?.FirstOrDefault(choice => choice.Device == _service.Document.NativeDevice)
                ?? nativeChoices?.FirstOrDefault();
            _nativeHostBox.Text = _service.Document.NativeHost ?? "";
            _nativePortBox.Text = _service.Document.NativePort.ToString(CultureInfo.InvariantCulture);
            _serialToggle.IsChecked = _service.Document.EnableSerial;
            _serialPortBox.Text = _service.Document.SerialPort;
            _serialBaudBox.Text = _service.Document.BaudRate.ToString(CultureInfo.InvariantCulture);
            _labelOutputToggle.IsChecked = _service.Document.LabelOutput;
            _streamDeckToggle.IsChecked = _service.Document.EnableStreamDeck;
            _loupDeckToggle.IsChecked = _service.Document.EnableLoupedeck;
            _loupHostBox.Text = _service.Document.LoupedeckHost ?? "";
            var loupPercent = (int)Math.Round(Math.Clamp(_service.Document.LoupedeckBrightness, 0, 1) * 10) * 10;
            var loupBrightnessItems = _loupBrightnessBox.ItemsSource as IEnumerable<string>;
            _loupBrightnessBox.SelectedItem = loupBrightnessItems?.FirstOrDefault(item => item == $"{loupPercent}%") ?? "100%";
            _loupVibrationToggle.IsChecked = _service.Document.LoupedeckVibration;
            _usbHidToggle.IsChecked = _service.Document.EnableUsbHid;
            _globalKeysToggle.IsChecked = _service.Document.EnableGlobalKeys;
            _midiLabelToggle.IsChecked = _service.Document.MidiLabelDeviceIndex >= 0;
            _midiLightsToggle.IsChecked = _service.Document.EnableMidiLights;
            RefreshMidiLightsDevices();
            var labelFormats = _midiLabelFormatBox.ItemsSource as IEnumerable<MidiLabelFormatChoice>;
            _midiLabelFormatBox.SelectedItem = labelFormats?.FirstOrDefault(choice => choice.Format == _service.Document.MidiLabelFormat)
                ?? labelFormats?.FirstOrDefault();
            _connection.Text = _service.ConnectionText;
        }
        finally { _building = false; }
    }

    void RebuildProfile()
    {
        var profile = _service.Document.Profile;
        _profileHint.Text = profile.Description;
        _editorTitle.Text = $"BINDINGS · {profile.Name}";
    }

    void ProfileBox_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_building || _profileBox.SelectedItem is not SwitcherProfile profile) return;
        if (string.Equals(profile.Id, _service.Document.ActiveProfileId, StringComparison.OrdinalIgnoreCase)) return;
        var document = _service.Document.Copy();
        document.ActiveProfileId = profile.Id;
        document.Bindings = SwitcherProfiles.DefaultBindingsFor(profile.Id);
        _extraControlIds.Clear();
        _service.ApplyDocument(document);
    }

    sealed record MidiDeviceChoice(int Index, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record NativeDeviceChoice(SwitcherNativeDevice Device, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record MidiLabelDeviceChoice(int Index, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record MidiLabelFormatChoice(SwitcherMidiLabelFormat Format, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record MidiLightsDeviceChoice(int Index, string Label)
    {
        public override string ToString() => Label;
    }

    /// <summary>Fills the MIDI device picker from the winmm device list, always offering All MIDI inputs.</summary>
    void RefreshMidiDevices()
    {
        var choices = new List<MidiDeviceChoice> { new(-1, "All MIDI inputs") };
        foreach (var device in DeviceHub.MidiInputDevices())
            choices.Add(new MidiDeviceChoice(device.Index, $"{device.Index}: {device.Name}"));
        var wanted = _service.Document.MidiDeviceIndex;
        var selected = choices.FirstOrDefault(choice => choice.Index == wanted);
        if (selected is null && wanted >= 0)
        {
            // The saved device is not plugged in right now; keep it listed so the choice is not lost.
            selected = new MidiDeviceChoice(wanted, $"{wanted}: Device not connected");
            choices.Add(selected);
        }
        _midiDeviceBox.ItemsSource = null;
        _midiDeviceBox.ItemsSource = choices;
        _midiDeviceBox.SelectedItem = selected ?? choices[0];
    }

    /// <summary>Fills the MIDI label output list, always offering Off and keeping a missing saved device listed.</summary>
    void RefreshMidiLabelDevices()
    {
        var choices = new List<MidiLabelDeviceChoice> { new(-1, "Off") };
        foreach (var device in DeviceHub.MidiOutputDevices())
            choices.Add(new MidiLabelDeviceChoice(device.Index, $"{device.Index}: {device.Name}"));
        var wanted = _service.Document.MidiLabelDeviceIndex;
        var selected = choices.FirstOrDefault(choice => choice.Index == wanted);
        if (selected is null)
        {
            selected = new MidiLabelDeviceChoice(wanted, $"{wanted}: Device not connected");
            choices.Add(selected);
        }
        _midiLabelDeviceBox.ItemsSource = null;
        _midiLabelDeviceBox.ItemsSource = choices;
        _midiLabelDeviceBox.SelectedItem = selected;
    }

    /// <summary>Fills the MIDI lights output list: Auto first, then every MIDI output; keeps a missing saved device listed.</summary>
    void RefreshMidiLightsDevices()
    {
        var choices = new List<MidiLightsDeviceChoice> { new(-1, "Auto (MIDI out)") };
        foreach (var device in DeviceHub.MidiOutputDevices())
            choices.Add(new MidiLightsDeviceChoice(device.Index, $"{device.Index}: {device.Name}"));
        var wanted = _service.Document.MidiLedDeviceIndex;
        var selected = choices.FirstOrDefault(choice => choice.Index == wanted);
        if (selected is null && wanted >= 0)
        {
            selected = new MidiLightsDeviceChoice(wanted, $"{wanted}: Device not connected");
            choices.Add(selected);
        }
        _midiLightsDeviceBox.ItemsSource = null;
        _midiLightsDeviceBox.ItemsSource = choices;
        _midiLightsDeviceBox.SelectedItem = selected ?? choices[0];
    }

    void MidiDeviceChanged()
    {
        if (_building || _midiDeviceBox.SelectedItem is not MidiDeviceChoice choice) return;
        if (choice.Index == _service.Document.MidiDeviceIndex) return;
        var document = _service.Document.Copy();
        document.MidiDeviceIndex = choice.Index;
        _service.ApplyDocument(document);
    }

    void ApplyConnections()
    {
        var document = _service.Document.Copy();
        document.EnableMidi = _midiToggle.IsChecked == true;
        document.MidiDeviceIndex = (_midiDeviceBox.SelectedItem as MidiDeviceChoice)?.Index ?? -1;
        document.EnableNetwork = _networkToggle.IsChecked == true;
        document.NetworkPort = int.TryParse(_networkPortBox.Text.Trim(), out var port) ? Math.Clamp(port, 1, 65535) : 8795;
        document.NativeDevice = (_nativeDeviceBox.SelectedItem as NativeDeviceChoice)?.Device ?? SwitcherNativeDevice.None;
        document.NativeHost = _nativeHostBox.Text.Trim();
        document.NativePort = int.TryParse(_nativePortBox.Text.Trim(), out var nativePort) ? Math.Clamp(nativePort, 0, 65535) : 0;
        document.EnableSerial = _serialToggle.IsChecked == true;
        document.SerialPort = _serialPortBox.Text.Trim();
        document.BaudRate = int.TryParse(_serialBaudBox.Text.Trim(), out var baud) ? Math.Clamp(baud, 300, 921600) : 9600;
        document.LabelOutput = _labelOutputToggle.IsChecked == true;
        document.EnableStreamDeck = _streamDeckToggle.IsChecked == true;
        document.EnableLoupedeck = _loupDeckToggle.IsChecked == true;
        document.LoupedeckHost = _loupHostBox.Text.Trim();
        document.LoupedeckBrightness = int.TryParse((_loupBrightnessBox.SelectedItem as string ?? "100%").TrimEnd('%'), out var loupBrightness)
            ? Math.Clamp(loupBrightness, 0, 100) / 100.0 : 1.0;
        document.LoupedeckVibration = _loupVibrationToggle.IsChecked == true;
        document.EnableUsbHid = _usbHidToggle.IsChecked == true;
        document.EnableGlobalKeys = _globalKeysToggle.IsChecked == true;
        document.MidiLabelDeviceIndex = _midiLabelToggle.IsChecked == true
            ? (_midiLabelDeviceBox.SelectedItem as MidiLabelDeviceChoice)?.Index ?? -1
            : -1;
        document.MidiLabelFormat = (_midiLabelFormatBox.SelectedItem as MidiLabelFormatChoice)?.Format ?? SwitcherMidiLabelFormat.Auto;
        document.EnableMidiLights = _midiLightsToggle.IsChecked == true;
        document.MidiLedDeviceIndex = (_midiLightsDeviceBox.SelectedItem as MidiLightsDeviceChoice)?.Index ?? -1;
        RefreshMidiLabelDevices();
        _midiLabelToggle.IsChecked = document.MidiLabelDeviceIndex >= 0;
        RefreshMidiLightsDevices();
        _midiLightsToggle.IsChecked = document.EnableMidiLights;
        _service.ApplyDocument(document);
    }

    void ResetDefaults()
    {
        var document = _service.Document.Copy();
        document.Bindings = SwitcherProfiles.DefaultBindingsFor(document.ActiveProfileId);
        _extraControlIds.Clear();
        _service.ApplyDocument(document);
        _status.Text = "Bindings reset to the panel defaults.";
    }

    void ToggleLearn()
    {
        _service.LearnMode = !_service.LearnMode;
        _learnButton.Content = _service.LearnMode ? "Listening…" : "Learn…";
        _status.Text = _service.LearnMode
            ? "Learn is on: press a button or move a fader on the panel (or the on-screen console) to add it to the binding list."
            : "Learn off.";
    }

    void OnControlObserved(string controlId, double value, string source)
    {
        if (!_service.LearnMode) return;
        // Wait for a press or a real fader movement, not the release tail.
        if (value < 0.05) return;
        Dispatcher.BeginInvoke(() =>
        {
            _service.LearnMode = false;
            _learnButton.Content = "Learn…";
            if (_service.Document.BindingFor(controlId) is null)
            {
                var binding = _service.Document.Bind(controlId);
                binding.Command = SwitcherCommandKind.PreviewCamera;
                _extraControlIds.Add(controlId);
                _service.SaveDocument();
                RebuildBindings();
            }
            _status.Text = $"Learned {controlId} ({source}). Choose its command in the binding list.";
            RebuildBindings();
        });
    }

    // ---------------- on-screen console ----------------

    static readonly Brush LedInk = Frozen(Color.FromRgb(0xFF, 0xC4, 0x5C));
    static readonly Brush LedPlate = Frozen(Color.FromRgb(0x06, 0x07, 0x08));
    static readonly Brush LedEdge = Frozen(Color.FromRgb(0x33, 0x33, 0x33));

    static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>The small LED/LCD display above a panel button: black plate, amber text.</summary>
    static Border BuildLedPlate(TextBlock text)
    {
        text.FontSize = 9;
        text.FontWeight = FontWeights.Bold;
        text.Foreground = LedInk;
        text.TextAlignment = TextAlignment.Center;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.FontFamily = new FontFamily("Consolas, Segoe UI");
        var plate = new Border
        {
            Background = LedPlate,
            BorderBrush = LedEdge,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(4, 1, 4, 1),
            MinWidth = 64,
            Margin = new Thickness(0, 0, 0, 3),
            Child = text
        };
        return plate;
    }

    string LedText(string controlId, string fallback)
    {
        var binding = _service.Document.BindingFor(controlId);
        if (binding is { LedLabel.Length: > 0 }) return binding.LedLabel;
        // A K-Frame crosspoint button shows the frame's own source name when the binding has no LED label.
        if (binding?.Command == SwitcherCommandKind.KFrameCrosspoint
            && KFrameCpl.TryReadNumber(binding.Target, 1, 850, out var frameSource))
        {
            var frameName = _service.KFrameSourceLabel(frameSource);
            if (frameName.Length > 0) return frameName;
        }
        return fallback;
    }

    int _kframeNamesVersion = -1;

    void UpdateLed(string controlId)
    {
        if (!_ledDisplays.TryGetValue(controlId, out var block)) return;
        var fallback = _service.Document.Profile.Control(controlId)?.Label ?? controlId;
        block.Text = LedText(controlId, fallback);
    }

    void BuildQuickStrip()
    {
        _quickStrip.Children.Clear();
        var macros = SafeList(_actions.Macros);
        var talkback = _actions.TalkbackToggle is not null;
        var takeover = _actions.VenueTakeover is not null;
        var lights = _actions.LightingBlackout is not null;
        if (macros.Count == 0 && !talkback && !takeover && !lights) return;
        _quickStrip.Children.Add(new TextBlock
        {
            Text = "SHOW BOARD · run the whole show from here", FontSize = 9, FontWeight = FontWeights.Bold,
            Opacity = 0.7, Margin = new Thickness(0, 0, 0, 4)
        });
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var macro in macros)
        {
            var raw = macro.Trim();
            if (raw.Length == 0) continue;
            var head = raw.Split('·')[0].Trim();
            var target = int.TryParse(head, out _) ? head : raw;
            var label = raw.Contains('·') ? raw[(raw.IndexOf('·') + 1)..].Trim() : raw;
            if (label.Length == 0) label = raw;
            var led = new TextBlock { Text = $"MACRO {target}" };
            var button = new Button
            {
                Content = label, MinHeight = 34, MinWidth = 86, MaxWidth = 140, Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0), ToolTip = $"Run macro {raw}"
            };
            button.Click += (_, _) =>
            {
                _service.RunRequest(new SwitcherActionRequest
                {
                    Command = SwitcherCommandKind.RunMacro, Target = target, ControlId = "screen:quick-macro:" + target, Source = "screen"
                });
            };
            var stack = new StackPanel { Margin = new Thickness(0, 0, 6, 6) };
            stack.Children.Add(BuildLedPlate(led));
            stack.Children.Add(button);
            row.Children.Add(stack);
        }
        void Quick(string ledText, string caption, SwitcherActionRequest request, string tip)
        {
            var led = new TextBlock { Text = ledText };
            var button = new Button
            {
                Content = caption, MinHeight = 34, MinWidth = 86, MaxWidth = 140, Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0), ToolTip = tip
            };
            button.Click += (_, _) => _service.RunRequest(request);
            var stack = new StackPanel { Margin = new Thickness(0, 0, 6, 6) };
            stack.Children.Add(BuildLedPlate(led));
            stack.Children.Add(button);
            row.Children.Add(stack);
        }
        if (talkback)
            Quick("TALKBACK", "Talk 1", new SwitcherActionRequest { Command = SwitcherCommandKind.TalkbackToggle, Target = "1", ControlId = "screen:quick-talkback", Source = "screen" }, "Toggle talkback line 1");
        if (takeover)
        {
            Quick("TAKEOVER", "Take over", new SwitcherActionRequest { Command = SwitcherCommandKind.VenueTakeover, Target = "", ControlId = "screen:quick-takeover", Source = "screen" }, "Start the venue takeover");
            Quick("RELEASE", "Release", new SwitcherActionRequest { Command = SwitcherCommandKind.VenueReleaseTakeover, ControlId = "screen:quick-release", Source = "screen" }, "Release the venue takeover");
        }
        if (lights)
        {
            Quick("LIGHTS", "Blackout", new SwitcherActionRequest { Command = SwitcherCommandKind.LightingBlackout, ControlId = "screen:quick-blackout", Source = "screen" }, "Turn every venue light off");
            Quick("LIGHT CUE", "Next cue", new SwitcherActionRequest { Command = SwitcherCommandKind.FireLightCue, Target = "1", ControlId = "screen:quick-light", Source = "screen" }, "Fire light cue 1");
        }
        _quickStrip.Children.Add(row);
    }

    void RebuildConsole()
    {
        _faders.Clear();
        _ledDisplays.Clear();
        _consoleRows.Children.Clear();
        var profile = _service.Document.Profile;
        _consoleTitle.Text = $"ON-SCREEN CONSOLE · {profile.Name}";
        BuildQuickStrip();
        var rows = profile.Controls.GroupBy(control => control.Row).OrderBy(group => group.Key);
        foreach (var row in rows)
        {
            var panel = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            foreach (var control in row.OrderBy(item => item.Column))
            {
                if (control.Kind == SwitcherControlKind.Fader)
                    panel.Children.Add(BuildFader(control));
                else
                    panel.Children.Add(BuildButton(control));
            }
            _consoleRows.Children.Add(panel);
        }
        // Always give the operator a big working T-bar take even on a profile without a fader.
        if (!profile.Controls.Any(control => control.Kind == SwitcherControlKind.Fader))
        {
            var takeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            var cut = new Button { Content = "CUT (direct)", MinHeight = 44, MinWidth = 120, Margin = new Thickness(0, 0, 6, 0) };
            cut.Click += (_, _) =>
            {
                if (_service.Document.BindingFor("screen:cut") is null)
                {
                    var temporary = _service.Document.Copy();
                    var binding = temporary.Bind("screen:cut");
                    binding.Command = SwitcherCommandKind.CutCamera;
                    binding.BypassPreview = true;
                    _service.ApplyDocument(temporary);
                }
                _service.ProcessControl("screen:cut", 1, "screen");
                _service.ProcessControl("screen:cut", 0, "screen");
            };
            takeRow.Children.Add(cut);
            _consoleRows.Children.Add(takeRow);
        }
    }

    UIElement BuildButton(SwitcherControl control)
    {
        var led = new TextBlock { Text = LedText(control.Id, control.Label) };
        _ledDisplays[control.Id] = led;
        var button = new Button
        {
            Content = control.Label,
            MinHeight = 44,
            MinWidth = 92,
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(0, 0, 0, 0),
            ToolTip = $"{control.Id}{(control.Hint.Length > 0 ? " — " + control.Hint : "")}"
        };
        button.Click += (_, _) =>
        {
            _service.ProcessControl(control.Id, 1, "screen");
            _service.ProcessControl(control.Id, 0, "screen");
        };
        var stack = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0, 0, 6, 6) };
        stack.Children.Add(BuildLedPlate(led));
        stack.Children.Add(button);
        return stack;
    }

    UIElement BuildFader(SwitcherControl control)
    {
        var stack = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0, 0, 8, 6) };
        var led = new TextBlock { Text = LedText(control.Id, control.Label) };
        _ledDisplays[control.Id] = led;
        var fader = new SwitcherFader(_theme, _accent)
        {
            Width = 78,
            Height = 140,
            ToolTip = $"{control.Id} — drag the lever ({(control.Hint.Length > 0 ? control.Hint : "fader")})"
        };
        fader.ValueChanged += value => _service.ProcessControl(control.Id, value, "screen");
        _faders[control.Id] = fader;
        stack.Children.Add(BuildLedPlate(led));
        stack.Children.Add(fader);
        stack.Children.Add(new TextBlock
        {
            Text = control.Label, FontSize = 9, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0)
        });
        return stack;
    }

    // ---------------- binding editor ----------------

    void RebuildBindings()
    {
        _building = true;
        try
        {
            _bindingPanel.Children.Clear();
            var profile = _service.Document.Profile;
            var controls = profile.Controls.ToList();
            var seen = new HashSet<string>(controls.Select(control => control.Id), StringComparer.OrdinalIgnoreCase);
            // Learned controls that are not in the selected profile still need a row to edit them.
            foreach (var binding in _service.Document.Bindings)
            {
                if (!seen.Add(binding.ControlId)) continue;
                controls.Add(new SwitcherControl
                {
                    Id = binding.ControlId,
                    Label = binding.LedLabel.Length > 0 ? binding.LedLabel : binding.ControlId,
                    Kind = binding.ControlId.StartsWith("midi:cc:", StringComparison.OrdinalIgnoreCase)
                        || binding.ControlId.StartsWith("hid:axis:", StringComparison.OrdinalIgnoreCase)
                        || binding.ControlId.Contains("fader", StringComparison.OrdinalIgnoreCase) || binding.ControlId.Contains("tbar", StringComparison.OrdinalIgnoreCase)
                        ? SwitcherControlKind.Fader : SwitcherControlKind.Button,
                    Hint = "Learned control"
                });
            }
            var query = (_bindingSearch.Text ?? "").Trim();
            var filter = _bindingFilter.SelectedIndex;
            var shown = 0;
            foreach (var control in controls)
            {
                var binding = _service.Document.BindingFor(control.Id);
                var bound = binding is not null && binding.Command != SwitcherCommandKind.None;
                if (filter == 1 && !bound) continue;
                if (filter == 2 && bound) continue;
                if (query.Length > 0)
                {
                    var haystack = $"{control.Label} {control.Id} {binding?.LedLabel} {binding?.Command} {binding?.Target} {binding?.Target2} {(binding is null ? "not bound" : SwitcherCommands.Describe(binding))}";
                    if (haystack.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
                }
                _bindingPanel.Children.Add(BuildBindingCard(control));
                shown++;
            }
            _bindingCount.Text = $"Showing {shown} of {controls.Count} controls";
        }
        finally { _building = false; }
    }

    FrameworkElement BuildBindingCard(SwitcherControl control)
    {
        var binding = _service.Document.BindingFor(control.Id);
        var card = new Border
        {
            Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1)
        };
        card.SetResourceReference(Border.BackgroundProperty, "OperatorSurfaceBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        var stack = new StackPanel();
        var heading = new DockPanel();
        var kindText = new TextBlock
        {
            Text = control.Kind == SwitcherControlKind.Fader ? "FADER" : control.Kind == SwitcherControlKind.Encoder ? "ENCODER" : "BUTTON",
            FontSize = 9, Opacity = 0.65, VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(kindText, Dock.Right);
        heading.Children.Add(kindText);
        heading.Children.Add(new TextBlock
        {
            Text = $"{control.Label}  ·  {control.Id}", FontSize = 11, FontWeight = FontWeights.Bold,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        stack.Children.Add(heading);

        // LED label: the text on the small LED/LCD display above the button (source mnemonic).
        var ledPanel = new DockPanel { Margin = new Thickness(0, 5, 0, 0) };
        var ledCaption = new TextBlock
        {
            Text = "LED label", FontSize = 10, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0), Opacity = 0.75
        };
        DockPanel.SetDock(ledCaption, Dock.Left);
        ledPanel.Children.Add(ledCaption);
        var ledBox = new TextBox
        {
            MaxLength = 24, MinHeight = 26, FontSize = 11, VerticalContentAlignment = VerticalAlignment.Center,
            Text = binding?.LedLabel ?? "",
            ToolTip = "The text on the small LED/LCD display above this button (source mnemonic) and the label sent to connected hardware (LINE protocol, serial, ATEM input name, MIDI LCD strips, Stream Deck keys). Empty shows the panel label."
        };
        ledPanel.Children.Add(ledBox);
        stack.Children.Add(ledPanel);
        ledBox.TextChanged += (_, _) =>
        {
            if (_building) return;
            var target = EnsureBinding(control.Id);
            var text = (ledBox.Text ?? "").Trim();
            if (text.Length > 24) text = text[..24];
            if (target.LedLabel == text) return;
            target.LedLabel = text;
            target.Normalize();
            _service.SaveDocument();
            UpdateLed(control.Id);
            _status.Text = $"{control.Label}: LED label \"{(text.Length > 0 ? text : control.Label)}\"";
        };

        // Command picker.
        var commandBox = new ComboBox
        {
            ItemsSource = SwitcherCommands.All,
            DisplayMemberPath = "Label",
            MinHeight = 28, FontSize = 11, Margin = new Thickness(0, 5, 0, 4)
        };
        commandBox.SelectedItem = SwitcherCommands.Info(binding?.Command ?? SwitcherCommandKind.None);
        stack.Children.Add(commandBox);

        // Target row (editable combo so any id, name or number works).
        var targetPanel = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var targetLabel = new TextBlock { Text = "Target", FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), Opacity = 0.75 };
        DockPanel.SetDock(targetLabel, Dock.Left);
        targetPanel.Children.Add(targetLabel);
        var targetBox = new ComboBox
        {
            IsEditable = true, MinHeight = 28, FontSize = 11,
            ToolTip = "Camera number or name, layout number/id/name, macro number/id/label, transition name or signed step"
        };
        targetPanel.Children.Add(targetBox);
        stack.Children.Add(targetPanel);

        // Optional second target (a fill for the camera commands, or a layout for the state command).
        var target2Panel = new DockPanel { Margin = new Thickness(0, 0, 0, 4), Visibility = Visibility.Collapsed };
        var target2Label = new TextBlock
        {
            Text = "Second target", FontSize = 10, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0), Opacity = 0.75
        };
        DockPanel.SetDock(target2Label, Dock.Left);
        target2Panel.Children.Add(target2Label);
        var target2Box = new ComboBox { IsEditable = true, MinHeight = 28, FontSize = 11 };
        target2Panel.Children.Add(target2Box);
        stack.Children.Add(target2Panel);

        // Bypass / invert / sweep row.
        var options = new WrapPanel();
        var bypass = new CheckBox
        {
            Content = "Direct — skip preview", FontSize = 10, Margin = new Thickness(0, 0, 12, 4),
            IsChecked = binding?.BypassPreview == true,
            ToolTip = "Preview becomes Cut: the press publishes straight away without staging in preview."
        };
        var invert = new CheckBox
        {
            Content = "Invert", FontSize = 10, Margin = new Thickness(0, 0, 12, 4),
            IsChecked = binding?.Invert == true,
            ToolTip = "Flip the lever or button direction."
        };
        options.Children.Add(bypass);
        options.Children.Add(invert);
        var isFaderControl = control.Kind == SwitcherControlKind.Fader
            || control.Id.StartsWith("midi:cc:", StringComparison.OrdinalIgnoreCase)
            || control.Id.StartsWith("hid:axis:", StringComparison.OrdinalIgnoreCase);
        var continuousBox = new CheckBox
        {
            Content = "Continuous sweep", FontSize = 10, Margin = new Thickness(0, 0, 12, 4),
            IsChecked = binding?.Continuous == true,
            ToolTip = "Fire on every fader movement instead of once past halfway, so the lever sweeps the command with its CC value.",
            Visibility = isFaderControl ? Visibility.Visible : Visibility.Collapsed
        };
        var sweepCaption = new TextBlock { Text = "Sweep max", FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 4), Opacity = 0.75 };
        var sweepBox = new TextBox
        {
            Width = 46, MinHeight = 24, FontSize = 10, Margin = new Thickness(0, 0, 12, 4),
            Text = (binding?.ScaleMax ?? 0).ToString("0.##", CultureInfo.InvariantCulture),
            ToolTip = "For Set transition seconds: the fader sweeps from the fixed value up to this many seconds"
        };
        sweepBox.TextChanged += (_, _) =>
        {
            if (_building) return;
            var target = EnsureBinding(control.Id);
            target.ScaleMax = double.TryParse(sweepBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var scale)
                ? Math.Clamp(scale, 0, 3600) : 0;
            _service.SaveDocument();
        };
        options.Children.Add(continuousBox);
        options.Children.Add(sweepCaption);
        options.Children.Add(sweepBox);
        stack.Children.Add(options);
        void UpdateSweepVisibility(SwitcherCommandKind command)
        {
            var showSweep = isFaderControl || command is SwitcherCommandKind.SetTransitionSeconds
                or SwitcherCommandKind.SetDeviceLevel or SwitcherCommandKind.ReplayJog;
            sweepCaption.Visibility = sweepBox.Visibility = showSweep ? Visibility.Visible : Visibility.Collapsed;
            continuousBox.Visibility = isFaderControl || showSweep ? Visibility.Visible : Visibility.Collapsed;
            if (isFaderControl) continuousBox.IsEnabled = true;
            sweepBox.ToolTip = command == SwitcherCommandKind.ReplayJog
                ? "Seconds of replay movement at full jog deflection (center of the axis is still)"
                : "For Set transition seconds: the fader sweeps from the fixed value up to this many seconds";
        }

        // Populate targets by command kind.
        void FillTargets()
        {
            var wasBuilding = _building;
            _building = true;
            try
            {
                var current = _service.Document.BindingFor(control.Id);
                var command = current?.Command ?? SwitcherCommandKind.None;
                var info = SwitcherCommands.Info(command);
                IReadOnlyList<string> items = info.TargetKind switch
                {
                    "kframe-sources" => SafeList(_actions.KFrameSources),
                    "kframe-macros" => SafeList(_actions.KFrameMacros),
                    "kframe-transitions" => KFrameCpl.TransitionTargets,
                    "kframe-aux" => KFrameCpl.AuxTargets,
                    "cameras" => SafeList(_actions.Cameras),
                    "layouts" => SafeList(_actions.Layouts),
                    "macros" => SafeList(_actions.Macros),
                    "transitions" => SafeList(_actions.Transitions),
                    "steps" => ["+1", "-1", "+2", "-2"],
                    "seconds" => ["0.25", "0.5", "1", "2", "3", "5"],
                    "talkback" => SafeList(_actions.TalkbackLines),
                    "lights" => SafeList(_actions.Lights),
                    "moments" => SafeList(_actions.Moments),
                    "playlists" => SafeList(_actions.Playlists),
                    "windows" => SafeList(_actions.Windows),
                    "devices" => SafeList(_actions.Devices),
                    "clips" => SafeList(_actions.Clips),
                    "takeovers" => SafeList(_actions.Takeovers),
                    "layout-states" => SafeList(_actions.LayoutStates),
                    _ => []
                };
                targetBox.ItemsSource = items;
                targetBox.Text = current?.Target ?? "";
                targetBox.IsEnabled = info.TargetKind.Length > 0 || command is SwitcherCommandKind.RunMacro or SwitcherCommandKind.SetTransition or SwitcherCommandKind.SetTransitionSeconds or SwitcherCommandKind.SetDeviceLevel
                    or SwitcherCommandKind.KFrameEMem or SwitcherCommandKind.KFramePanelMem;
                targetBox.ToolTip = info.Hint;
                var secondKind = info.Target2Kind ?? "";
                IReadOnlyList<string> secondItems = secondKind switch
                {
                    "kframe-buses" => KFrameCpl.CrosspointTargets,
                    "kframe-sources" => SafeList(_actions.KFrameSources),
                    "replay-fills" => SafeList(_actions.ReplayFills),
                    "camera-fills" => SafeList(_actions.CameraSwitchFills),
                    "layouts" => SafeList(_actions.Layouts),
                    _ => []
                };
                if (secondItems.Count == 0 && secondKind is "replay-fills" or "camera-fills")
                    secondItems = ["A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L"];
                target2Panel.Visibility = secondKind.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                target2Label.Text = secondKind switch
                {
                    "replay-fills" or "camera-fills" => "Fill",
                    "layouts" => "Layout",
                    "layout-states" => "State",
                    "kframe-buses" => "Bus / keyer",
                    "kframe-sources" => "Source",
                    _ => "Second target"
                };
                target2Box.ItemsSource = secondItems;
                target2Box.Text = current?.Target2 ?? "";
                target2Box.IsEnabled = secondKind.Length > 0;
                target2Box.ToolTip = secondKind switch
                {
                    "replay-fills" or "camera-fills" => "Fill letter A–L to load the camera into (empty uses the selected fill)",
                    "layouts" => "Layout id, name or number (empty uses the preview layout)",
                    "kframe-buses" => "K-Frame target bus or keyer: PGM-A, ME1-B, ME2-K1 (empty uses PGM-A)",
                    "kframe-sources" => "K-Frame source number or name",
                    _ => "Optional second target"
                };
                UpdateSweepVisibility(command);
            }
            finally { _building = wasBuilding; }
        }
        FillTargets();

        void ApplyBinding(Action<SwitcherBinding> change)
        {
            if (_building) return;
            var target = EnsureBinding(control.Id);
            change(target);
            target.Normalize();
            _service.SaveDocument();
            // Keep on-screen faders/badges in step with edits; rebuild only labels that changed.
            _status.Text = $"{control.Label}: {(target.Command == SwitcherCommandKind.None ? "not bound" : SwitcherCommands.Describe(target))}";
        }

        commandBox.SelectionChanged += (_, _) =>
        {
            if (_building || commandBox.SelectedItem is not SwitcherCommandChoice choice) return;
            ApplyBinding(target => target.Command = choice.Kind);
            FillTargets();
        };
        targetBox.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) =>
        {
            if (_building) return;
            var text = targetBox.Text ?? "";
            if ((_service.Document.BindingFor(control.Id)?.Target ?? "") == text) return;
            ApplyBinding(target => target.Target = text);
        }));
        targetBox.SelectionChanged += (_, _) =>
        {
            if (_building) return;
            ApplyBinding(target => target.Target = targetBox.Text ?? "");
        };
        target2Box.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) =>
        {
            if (_building) return;
            var text = target2Box.Text ?? "";
            if ((_service.Document.BindingFor(control.Id)?.Target2 ?? "") == text) return;
            ApplyBinding(target => target.Target2 = text);
        }));
        target2Box.SelectionChanged += (_, _) =>
        {
            if (_building) return;
            ApplyBinding(target => target.Target2 = target2Box.Text ?? "");
        };
        continuousBox.Checked += (_, _) => ApplyBinding(target => target.Continuous = true);
        continuousBox.Unchecked += (_, _) => ApplyBinding(target => target.Continuous = false);
        bypass.Checked += (_, _) => ApplyBinding(target => target.BypassPreview = true);
        bypass.Unchecked += (_, _) => ApplyBinding(target => target.BypassPreview = false);
        invert.Checked += (_, _) => ApplyBinding(target => target.Invert = true);
        invert.Unchecked += (_, _) => ApplyBinding(target => target.Invert = false);

        card.Child = stack;
        return card;
    }

    SwitcherBinding EnsureBinding(string controlId)
    {
        var binding = _service.Document.BindingFor(controlId);
        if (binding is not null) return binding;
        binding = _service.Document.Bind(controlId);
        return binding;
    }

    static IReadOnlyList<string> SafeList(Func<IReadOnlyList<string>>? source)
    {
        try { return source?.Invoke() ?? []; }
        catch { return []; }
    }

    // ---------------- keyboard console ----------------

    void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBoxBase || Keyboard.FocusedElement is ComboBox) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var id = "key:" + key;
        if (_keysDown.Contains(key)) return;
        // Only consume keys that actually have a binding, so normal window shortcuts still work.
        if (_service.Document.BindingFor(id) is null && _service.Document.Profile.Control(id) is null) return;
        if (_service.ProcessControl(id, 1, "key"))
        {
            _keysDown.Add(key);
            e.Handled = true;
        }
    }

    void OnWindowKeyUp(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (!_keysDown.Remove(key)) return;
        _service.ProcessControl("key:" + key, 0, "key");
    }
}

/// <summary>
/// A custom-drawn vertical lever: rounded track, accent fill and a round grip, drawn in the active
/// theme so it never falls back to a default grey slider. Drag or click to move it; the value is
/// sent to the switcher service on every movement.
/// </summary>
public sealed class SwitcherFader : FrameworkElement
{
    readonly Brush _track;
    readonly Brush _fill;
    readonly Brush _grip;
    readonly Brush _edge;
    double _value;

    public event Action<double>? ValueChanged;

    public SwitcherFader(string theme, Brush accent)
    {
        var palette = ThemeManager.ChromeColors(theme);
        _track = Frozen(palette.Surface);
        _fill = accent;
        _grip = Frozen(palette.Text);
        _edge = Frozen(palette.Border);
        Cursor = Cursors.SizeNS;
        Focusable = false;
    }

    public double Value
    {
        get => _value;
        set
        {
            var next = Math.Clamp(value, 0, 1);
            if (Math.Abs(next - _value) < 0.0001) return;
            _value = next;
            InvalidateVisual();
            ValueChanged?.Invoke(next);
        }
    }

    static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || height <= 0) return;
        var trackWidth = 12.0;
        var x = (width - trackWidth) / 2;
        const double top = 12;
        var bottom = height - 12;
        var trackHeight = Math.Max(1, bottom - top);
        // The track.
        dc.DrawRoundedRectangle(_track, new Pen(_edge, 1), new Rect(x, top, trackWidth, trackHeight), 6, 6);
        // Filled part rises from the bottom, like a real T-bar slot.
        var filled = trackHeight * _value;
        if (filled > 0.5)
            dc.DrawRoundedRectangle(_fill, null, new Rect(x + 1.5, bottom - filled, trackWidth - 3, Math.Max(2, filled)), 5, 5);
        // Grip.
        var gripY = bottom - trackHeight * _value;
        dc.DrawEllipse(_grip, new Pen(_edge, 1.5), new Point(width / 2, gripY), 13, 9);
        dc.DrawEllipse(_track, null, new Point(width / 2, gripY), 5, 3);
    }

    void SetFromPoint(Point point)
    {
        const double top = 12;
        var bottom = ActualHeight - 12;
        var span = Math.Max(1, bottom - top);
        Value = 1 - (point.Y - top) / span;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        CaptureMouse();
        SetFromPoint(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
        SetFromPoint(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (IsMouseCaptured) ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(Math.Min(78, double.IsInfinity(availableSize.Width) ? 78 : availableSize.Width),
            double.IsInfinity(availableSize.Height) ? 140 : availableSize.Height);
}
