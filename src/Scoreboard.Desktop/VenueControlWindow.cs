using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// The venue control desk: every device, light, sound cue, moment, zone and timecode source in one
/// window instead of a set of ad-hoc buttons scattered through the console.
/// </summary>
public sealed class VenueControlWindow : Window
{
    readonly VenueControlRuntime _runtime;
    readonly ScorebugCatalog _catalog;
    readonly string _theme;
    readonly TextBlock _banner = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 6, 10, 6) };
    readonly TextBlock _status = new() { Margin = new Thickness(10, 4, 10, 4), Foreground = new SolidColorBrush(Color.FromRgb(150, 165, 184)) };
    // The timecode readout sits on its own near-black plate, so its text is white in both themes.
    readonly TextBlock _timecodeLine = new() { FontFamily = new FontFamily("Consolas"), FontSize = 16, Foreground = Brushes.White };
    readonly TextBlock _driftLine = new() { Foreground = new SolidColorBrush(Color.FromRgb(150, 165, 184)) };
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    // The timecode plate has a clock of its own, at the cadence of the show heartbeat. Reading it on
    // the 250ms window timer stepped six frames at a time at 25fps: the readout looked like it was
    // blinking and a frame rate change looked like it did nothing.
    readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(40) };
    // Made once. A new brush on every refresh re-renders the plate and the banner even when nothing
    // changed, which read as the timecode flashing.
    readonly Brush _driftOk = new SolidColorBrush(Color.FromRgb(150, 165, 184));
    readonly Brush _driftLate = new SolidColorBrush(Color.FromRgb(255, 150, 120));
    readonly Brush _bannerEmergency = new SolidColorBrush(Color.FromRgb(255, 112, 112));
    readonly Brush _bannerTakeover = new SolidColorBrush(Color.FromRgb(255, 196, 96));
    readonly Brush _bannerCue = new SolidColorBrush(Color.FromRgb(120, 200, 255));
    readonly Brush _bannerDefault = new SolidColorBrush(Color.FromRgb(120, 220, 168));
    string _timecodeShown = "";
    string _driftShown = "";
    bool _driftLateShown;

    ListBox _deviceList = new();
    TextBox _deviceName = new(), _deviceAddress = new(), _devicePath = new(), _devicePort = new(), _deviceUniverse = new(),
        _deviceChannel = new(), _deviceNote = new(), _deviceBaud = new();
    ComboBox _deviceProtocol = new();
    CheckBox _deviceEnabled = new() { Content = "Enabled" }, _deviceListen = new() { Content = "Listen / learn" };

    ListBox _fixtureList = new(), _lightingList = new();
    TextBox _fixtureName = new(), _fixtureUniverse = new(), _fixtureStart = new(), _fixtureChannels = new();
    ComboBox _fixtureProfile = new();
    ListBox _lightingFixtures = new() { Height = 92, SelectionMode = SelectionMode.Multiple };
    TextBox _lightingName = new(), _lightingIntensity = new(), _lightingRed = new(), _lightingGreen = new(),
        _lightingBlue = new(), _lightingWhite = new(), _lightingFade = new(), _lightingHold = new(), _lightingChase = new(),
        _lightingPan = new(), _lightingTilt = new(), _lightingStrobe = new();
    TextBox _dmxUniverse = new(), _dmxChannel = new(), _dmxValue = new();
    CheckBox _lightingEnabled = new() { Content = "Enabled" };
    readonly ProgressBar _lightPreview = new() { Height = 10, Minimum = 0, Maximum = 1 };
    // The live lighting desk: every patched fixture in reach, with its own level and color, so a
    // light can be aimed without building a cue first.
    readonly ListBox _liveFixtureList = new() { Height = 110 };
    readonly TextBox _liveIntensity = new(), _liveRed = new(), _liveGreen = new(), _liveBlue = new(),
        _liveWhite = new(), _livePan = new(), _liveTilt = new(), _liveStrobe = new();
    readonly CheckBox _liveFollowSelection = new() { Content = "Load the selected fixture's current values", IsChecked = true };

    ListBox _audioList = new();
    TextBox _audioName = new(), _audioPath = new(), _audioLevel = new(), _audioFade = new();
    ComboBox _audioAction = new();
    CheckBox _audioEnabled = new() { Content = "Enabled" };

    ListBox _momentList = new(), _momentDevices = new() { SelectionMode = SelectionMode.Multiple };
    TextBox _momentName = new(), _momentHold = new(), _momentHotkey = new(), _momentState = new();
    ComboBox _momentLayout = new(), _momentLighting = new(), _momentAudio = new();
    CheckBox _momentExclusive = new() { Content = "Exclusive" }, _momentEnabled = new() { Content = "Enabled" };

    ListBox _zoneList = new(), _zoneDisplays = new() { SelectionMode = SelectionMode.Multiple };
    TextBox _zoneName = new();
    ComboBox _takeoverLayout = new(), _takeoverZone = new();

    TextBox _emergencyName = new(), _emergencyMessage = new(), _emergencyHold = new();
    ComboBox _emergencyLayout = new();
    TextBox _emergencyOfflineText = new();
    CheckBox _emergencyOwnDisplay = new() { Content = "Own display (its card is still fired to every screen)" };
    CheckBox _emergencyEnabled = new() { Content = "Enabled" }, _emergencyRemote = new() { Content = "Phone remote may fire it" },
        _emergencyChannels = new() { Content = "Take every channel off air and show its offline card" };

    ListBox _boardList = new();
    TextBox _boardName = new(), _boardDirection = new(), _boardMinutes = new();
    ComboBox _boardDisplay = new(), _boardLayout = new();
    CheckBox _boardEnabled = new() { Content = "Enabled" };
    CheckBox _boardOwnDisplay = new() { Content = "Own display (publishing never changes a show screen)" };

    CheckBox _integrationEnabled = new() { Content = "Local API enabled" },
        _integrationCues = new() { Content = "Allow remote moments" },
        _integrationTakeover = new() { Content = "Allow remote takeover" },
        _integrationEmergency = new() { Content = "Allow remote emergency" };
    TextBox _integrationPort = new(), _integrationToken = new();
    readonly TextBlock _integrationState = new() { TextWrapping = TextWrapping.Wrap };
    readonly ListBox _commandList = new() { Height = 120 };

    ComboBox _timecodeSource = new();
    TextBox _timecodeFps = new(), _timecodeOffset = new();
    CheckBox _timecodeChase = new() { Content = "Chase incoming frames" };
    readonly CheckBox _timecodeWall = new() { Content = "Follow the real-world clock in a time zone" };
    readonly ComboBox _timecodeZone = new() { MinWidth = 320, Margin = new Thickness(0, 4, 0, 0) };

    bool _loading;
    string _deviceStateSignature = "";
    // The window carries its own colors so its buttons stay readable whatever theme is chosen.
    readonly bool _light;
    readonly Style _tabStyle;

    Brush Muted => new SolidColorBrush(_light ? Color.FromRgb(74, 86, 102) : Color.FromRgb(147, 160, 178));

    public VenueControlWindow(VenueControlRuntime runtime, ScorebugCatalog catalog, string theme = "Dark")
    {
        _runtime = runtime;
        _catalog = catalog;
        _theme = theme;
        _light = ThemeManager.Resolve(theme) == "Light";
        _status.Foreground = Muted;
        _tabStyle = Application.Current?.TryFindResource("VenueTabItem") as Style ?? new Style(typeof(TabItem));
        // The app styles every text box, picker and button, but not a list. An unstyled ListBox kept
        // the system white plate, so the device, fixture and cue lists were white blocks in a dark
        // window. The window-level style follows the same themed brushes as the rest of the chrome.
        var listStyle = new Style(typeof(ListBox));
        listStyle.Setters.Add(new Setter(BackgroundProperty, new DynamicResourceExtension("OperatorInputBrush")));
        listStyle.Setters.Add(new Setter(ForegroundProperty, new DynamicResourceExtension("OperatorTextBrush")));
        listStyle.Setters.Add(new Setter(BorderBrushProperty, new DynamicResourceExtension("OperatorBorderBrush")));
        listStyle.Setters.Add(new Setter(PaddingProperty, new Thickness(4)));
        Resources[typeof(ListBox)] = listStyle;
        Title = "ScorePlus — Venue Control";
        Width = 1120; Height = 780; MinWidth = 900; MinHeight = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(14, 18, 24));
        Foreground = Brushes.White;
        Content = Build();
        ThemeManager.Apply(this, theme);
        _runtime.Changed += Changed;
        Closed += (_, _) =>
        {
            _timer.Stop();
            _clock.Stop();
            _runtime.Changed -= Changed;
            // Everything edited in this window — devices, fixtures, cues, moments, zones, boards,
            // emergency, integration and timecode settings — is written on close as well, so a
            // change made and then closed is never left only in memory.
            try { Save(); } catch { }
        };
        Loaded += (_, _) => { RefreshAll(); _timer.Start(); _clock.Start(); };
        _timer.Tick += (_, _) => RefreshLive();
        _clock.Tick += (_, _) => { _runtime.RefreshWallClock(); RefreshTimecode(); };
    }

    /// <summary>A host can drive the same buttons a person would, so a smoke test checks the real path.</summary>
    public VenueControlRuntime Runtime => _runtime;

    void Changed()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(Changed); return; }
        RefreshLive();
    }

    UIElement Build()
    {
        var root = new DockPanel { Margin = new Thickness(10) };
        var header = new StackPanel();
        DockPanel.SetDock(header, Dock.Top);
        header.Children.Add(new TextBlock
        {
            Text = "VENUE CONTROL",
            FontSize = 22, FontWeight = FontWeights.Bold, Margin = new Thickness(10, 0, 10, 0)
        });
        header.Children.Add(_banner);
        var quick = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 10, 6) };
        // Running the room from here is the mistake this desk is fixing: the GO buttons live on the
        // venue's LIVE card, which is on screen with the schedule it interrupts. This window
        // configures and saves, and each page's own buttons act on the item selected there.
        quick.Children.Add(Button("SAVE VENUE", () => { _runtime.State.Integrations.Normalize(); _runtime.State.Timecode.Normalize(); _runtime.Hub.EnsureListeners(_runtime.State.Devices); Save(); }));
        quick.Children.Add(Button("EXPORT .SPV", ExportVenue));
        quick.Children.Add(Button("IMPORT .SPV", ImportVenue));
        header.Children.Add(quick);
        header.Children.Add(_status);
        root.Children.Add(header);

        var tabs = new TabControl { Margin = new Thickness(0, 6, 0, 0) };
        // Nine tabs overflow a narrow window. The stock TabPanel panel clipped the last one at the
        // right edge instead of moving it down, so the Timecode chip was half outside the window.
        var strip = new FrameworkElementFactory(typeof(WrapPanel));
        strip.SetValue(Panel.IsItemsHostProperty, true);
        tabs.ItemsPanel = new ItemsPanelTemplate(strip);
        tabs.Items.Add(Tab("Devices", BuildDevices()));
        tabs.Items.Add(Tab("Lighting", BuildLighting()));
        tabs.Items.Add(Tab("Audio", BuildAudio()));
        tabs.Items.Add(Tab("Moments", BuildMoments()));
        tabs.Items.Add(Tab("Zones & takeover", BuildTakeover()));
        tabs.Items.Add(Tab("Emergency", BuildEmergency()));
        tabs.Items.Add(Tab("Wayfinding", BuildWayfinding()));
        tabs.Items.Add(Tab("Integrations", BuildIntegrations()));
        tabs.Items.Add(Tab("Timecode", BuildTimecode()));
        root.Children.Add(tabs);
        _status.Text = _runtime.LastStatus;
        return root;
    }

    TabItem Tab(string header, UIElement content)
    {
        var tab = new TabItem { Header = header, Content = content, Style = _tabStyle };
        // The window paints itself and its content; the stock WPF tab template was a light chip
        // with the theme's white label on it, which read as an unlabelled white button.
        ThemeManager.SetSkipTheme(tab, true);
        return tab;
    }

    /// <summary>
    /// A venue action button. The colors are set here, not left to the theme pass, because this
    /// window used to fall back to a near-white button with inherited white text: the label was
    /// unreadable and the target was small. SkipTheme keeps the explicit pair through the pass.
    /// </summary>
    Button Button(string text, Action action, bool destructive = false)
    {
        var button = new Button
        {
            Content = text,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            MinHeight = 38,
            MinWidth = 96,
            Padding = new Thickness(14, 9, 14, 9),
            Margin = new Thickness(0, 0, 8, 0),
            Background = new SolidColorBrush(destructive
                ? Color.FromRgb(0xB3, 0x26, 0x1E)
                : _light ? Color.FromRgb(0xE4, 0xE9, 0xEF) : Color.FromRgb(0x1E, 0x26, 0x31)),
            Foreground = destructive || !_light
                ? Brushes.White
                : new SolidColorBrush(Color.FromRgb(0x12, 0x1A, 0x24)),
            BorderBrush = new SolidColorBrush(destructive
                ? Color.FromRgb(0xE0, 0x5A, 0x52)
                : _light ? Color.FromRgb(0xB9, 0xC3, 0xCE) : Color.FromRgb(0x3A, 0x47, 0x56))
        };
        ThemeManager.SetSkipTheme(button, true);
        button.Click += (_, _) => action();
        return button;
    }

    TextBlock Caption(string text) => new()
    {
        Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold,
        Foreground = Muted, Margin = new Thickness(0, 6, 0, 2)
    };

    StackPanel Form(params (string Label, UIElement Field)[] fields)
    {
        var panel = new StackPanel { Margin = new Thickness(4) };
        foreach (var (label, field) in fields)
        {
            panel.Children.Add(Caption(label));
            panel.Children.Add(field);
        }
        return panel;
    }

    static DockPanel Split(UIElement list, UIElement editor)
    {
        var panel = new DockPanel { Margin = new Thickness(6) };
        var left = new Border
        {
            Width = 330, Margin = new Thickness(0, 0, 10, 0),
            BorderBrush = new SolidColorBrush(Color.FromRgb(38, 48, 60)), BorderThickness = new Thickness(1),
            Child = list
        };
        DockPanel.SetDock(left, Dock.Left);
        panel.Children.Add(left);
        panel.Children.Add(new ScrollViewer { Content = editor, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        return panel;
    }

    static StackPanel Buttons(params UIElement[] items)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var item in items) row.Children.Add(item);
        return row;
    }

    // ── Devices ─────────────────────────────────────────────────────────────────────────────

    UIElement BuildDevices()
    {
        _deviceList.SelectionChanged += (_, _) => LoadDevice();
        _deviceProtocol.ItemsSource = Enum.GetValues<ControlProtocol>()
            .Select(protocol => new ProtocolPick(protocol, ProtocolLabel(protocol))).ToArray();
        _deviceProtocol.DisplayMemberPath = "Label";
        _deviceProtocol.SelectionChanged += (_, _) => SuggestPort();
        var editor = new StackPanel();
        editor.Children.Add(Form(
            ("Name", _deviceName),
            ("Protocol", _deviceProtocol),
            ("Host / COM port", _deviceAddress),
            ("Port", _devicePort),
            ("OSC address, HTTP path, MIDI device or serial command", _devicePath),
            ("Universe (Art-Net / sACN)", _deviceUniverse),
            ("Channel (DMX / MIDI channel / relay)", _deviceChannel),
            ("MIDI note", _deviceNote),
            ("Baud", _deviceBaud)));
        editor.Children.Add(_deviceEnabled);
        editor.Children.Add(_deviceListen);
        editor.Children.Add(Buttons(
            Button("Add device", AddDevice),
            Button("Find Art-Net nodes", async () => await DiscoverArtNet()),
            Button("Save device", SaveDevice),
            Button("Test send", () => _runtime.TestDevice(SelectedDevice()?.Id)),
            Button("Learn next message", () => _runtime.BeginLearn(SelectedDevice()?.Id)),
            Button("Remove", RemoveDevice)));
        var hint = new TextBlock
        {
            Text = "OSC and Art-Net listen on the port you give them. MIDI uses device 0 unless the path is a number. " +
                   "DMX USB speaks the Enttec Pro protocol on a COM port; Art-Net/sACN output uses a universe and channel. " +
                   "Find Art-Net nodes broadcasts an ArtPoll and patches every reply. A serial or IR device writes its command text, " +
                   "with {value} replaced by the level. GPIO relays use HTTP.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 14, 4, 4),
            Foreground = Muted
        };
        editor.Children.Add(hint);
        return Split(_deviceList, editor);
    }

    VenueDevice? SelectedDevice() => (_deviceList.SelectedItem as DeviceRow)?.Device;

    async Task DiscoverArtNet()
    {
        _status.Text = "Scanning the network for Art-Net nodes…";
        var added = await _runtime.DiscoverArtNetAsync();
        RefreshDevices();
        _status.Text = added > 0 ? $"ART-NET · added {added} node{(added == 1 ? "" : "s")}" : _runtime.LastStatus;
    }

    void AddDevice()
    {
        var device = new VenueDevice { Name = $"Device {_runtime.State.Devices.Count + 1}" };
        device.Normalize();
        _runtime.State.Devices.Add(device);
        _runtime.Hub.EnsureListeners(_runtime.State.Devices);
        Save();
        RefreshDevices();
        _deviceList.SelectedItem = _deviceList.Items.Cast<DeviceRow>().FirstOrDefault(row => row.Device == device);
    }

    void SaveDevice()
    {
        if (SelectedDevice() is not { } device) return;
        device.Name = _deviceName.Text;
        device.Protocol = (_deviceProtocol.SelectedItem as ProtocolPick)?.Protocol ?? ControlProtocol.Osc;
        device.Address = _deviceAddress.Text;
        device.Path = _devicePath.Text;
        device.Port = ParseInt(_devicePort.Text, device.Port);
        device.Universe = ParseInt(_deviceUniverse.Text, device.Universe);
        device.Channel = ParseInt(_deviceChannel.Text, device.Channel);
        device.Note = ParseInt(_deviceNote.Text, device.Note);
        device.Baud = ParseInt(_deviceBaud.Text, device.Baud);
        device.Enabled = _deviceEnabled.IsChecked == true;
        device.Listen = _deviceListen.IsChecked == true;
        device.Normalize();
        _runtime.Hub.EnsureListeners(_runtime.State.Devices);
        Save();
        RefreshDevices();
        _deviceList.SelectedItem = _deviceList.Items.Cast<DeviceRow>().FirstOrDefault(row => row.Device == device);
        _status.Text = $"DEVICE saved · {device.Name} · {device.AddressLabel}";
    }

    void RemoveDevice()
    {
        if (SelectedDevice() is not { } device) return;
        _runtime.State.Devices.Remove(device);
        Save();
        RefreshDevices();
    }

    void LoadDevice()
    {
        if (SelectedDevice() is not { } device) return;
        _loading = true;
        _deviceName.Text = device.Name;
        _deviceProtocol.SelectedItem = _deviceProtocol.Items.Cast<ProtocolPick>()
            .FirstOrDefault(pick => pick.Protocol == device.Protocol);
        _deviceAddress.Text = device.Address;
        _devicePath.Text = device.Path;
        _devicePort.Text = device.Port.ToString();
        _deviceUniverse.Text = device.Universe.ToString();
        _deviceChannel.Text = device.Channel.ToString();
        _deviceNote.Text = device.Note.ToString();
        _deviceBaud.Text = device.Baud.ToString();
        _deviceEnabled.IsChecked = device.Enabled;
        _deviceListen.IsChecked = device.Listen;
        _loading = false;
    }

    void SuggestPort()
    {
        if (_loading) return;
        var protocol = (_deviceProtocol.SelectedItem as ProtocolPick)?.Protocol ?? ControlProtocol.Osc;
        if (protocol == ControlProtocol.DmxUsb) _deviceBaud.Text = "57600";
        _devicePort.Text = protocol switch
        {
            ControlProtocol.ArtNet => "6454",
            ControlProtocol.Sacn => "5568",
            ControlProtocol.Midi => "0",
            ControlProtocol.Http or ControlProtocol.Gpio => "8080",
            ControlProtocol.DmxUsb => "1",
            _ => "9000"
        };
        if (protocol is ControlProtocol.Serial or ControlProtocol.Ir or ControlProtocol.DmxUsb) _deviceAddress.Text = "COM3";
        if (protocol == ControlProtocol.DmxUsb) _deviceBaud.Text = "57600";
    }

    static string ProtocolLabel(ControlProtocol protocol) => protocol switch
    {
        ControlProtocol.Osc => "OSC",
        ControlProtocol.Midi => "MIDI",
        ControlProtocol.ArtNet => "Art-Net",
        ControlProtocol.Sacn => "sACN (E1.31)",
        ControlProtocol.DmxUsb => "DMX USB — Enttec Pro",
        ControlProtocol.Gpio => "GPIO relay (HTTP)",
        ControlProtocol.Http => "HTTP webhook",
        ControlProtocol.Serial => "Serial command",
        _ => "IR blaster"
    };

    sealed record ProtocolPick(ControlProtocol Protocol, string Label)
    {
        public override string ToString() => Label;
    }

    void RefreshDevices()
    {
        _deviceList.ItemsSource = null;
        _deviceList.ItemsSource = _runtime.State.Devices.Select(device => new DeviceRow(device)).ToArray();
    }

    sealed class DeviceRow(VenueDevice device)
    {
        public VenueDevice Device { get; } = device;
        public override string ToString() => $"{Device.Name}\n{Device.ProtocolLabel} · {Device.AddressLabel}\n{Device.StateLabel}";
    }

    // ── Lighting ────────────────────────────────────────────────────────────────────────────

    UIElement BuildLighting()
    {
        _fixtureList.SelectionChanged += (_, _) => LoadFixture();
        _lightingList.SelectionChanged += (_, _) => LoadLighting();
        var fixtures = new StackPanel();
        fixtures.Children.Add(Caption("FIXTURES"));
        fixtures.Children.Add(Form(
            ("Name", _fixtureName),
            ("Universe", _fixtureUniverse),
            ("Start channel", _fixtureStart),
            ("Profile", _fixtureProfile),
            ("Channels (custom profile only)", _fixtureChannels)));
        fixtures.Children.Add(Buttons(
            Button("Add fixture", AddFixture),
            Button("Save fixture", SaveFixture),
            Button("Remove", RemoveFixture)));
        fixtures.Children.Add(new Separator { Margin = new Thickness(0, 12, 0, 6) });
        fixtures.Children.Add(Caption("CUES"));
        fixtures.Children.Add(Form(
            ("Name", _lightingName),
            ("Fixtures (leave all unselected to target every fixture)", _lightingFixtures),
            ("Intensity 0–100", _lightingIntensity),
            ("Red 0–255", _lightingRed),
            ("Green 0–255", _lightingGreen),
            ("Blue 0–255", _lightingBlue),
            ("White 0–255", _lightingWhite),
            ("Pan 0–255 (moving head)", _lightingPan),
            ("Tilt 0–255 (moving head)", _lightingTilt),
            ("Strobe Hz (0 steady)", _lightingStrobe),
            ("Fade seconds", _lightingFade),
            ("Hold seconds", _lightingHold),
            ("Chase seconds (0 holds)", _lightingChase)));
        fixtures.Children.Add(_lightingEnabled);
        fixtures.Children.Add(Buttons(
            Button("Add cue", AddLightingCue),
            Button("Save cue", SaveLightingCue),
            Button("FIRE", () => _runtime.StartLighting(SelectedLighting()?.Id), destructive: true),
            Button("GO NEXT CUE", () => _runtime.GoNextLighting()),
            Button("Stop", () => _runtime.StopLighting(SelectedLighting()?.Id)),
            Button("Remove", RemoveLightingCue)));
        fixtures.Children.Add(new Separator { Margin = new Thickness(0, 12, 0, 6) });
        fixtures.Children.Add(Caption("CONNECTED LIGHTS · LIVE CONTROL"));
        _liveFixtureList.SelectionChanged += (_, _) => LoadLiveFixture();
        fixtures.Children.Add(_liveFixtureList);
        fixtures.Children.Add(Form(
            ("Intensity 0–100", _liveIntensity),
            ("Red 0–255", _liveRed),
            ("Green 0–255", _liveGreen),
            ("Blue 0–255", _liveBlue),
            ("White 0–255", _liveWhite),
            ("Pan 0–255", _livePan),
            ("Tilt 0–255", _liveTilt),
            ("Strobe Hz (0 steady)", _liveStrobe)));
        fixtures.Children.Add(_liveFollowSelection);
        fixtures.Children.Add(Buttons(
            Button("Set light live", () => SetLiveLight()),
            Button("Black out light", () => BlackoutSelectedLight()),
            Button("Black out all", () => _runtime.BlackoutFixtures())));
        fixtures.Children.Add(new TextBlock
        {
            Text = "Every patched fixture is listed above. Pick one, set its level and color, then press Set light live: " +
                   "it holds until you change it, a light cue takes the fixture, or you black it out. " +
                   "A fixture shows LIVE once it has a level of its own.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 6, 4, 0), Foreground = Muted
        });
        fixtures.Children.Add(new Separator { Margin = new Thickness(0, 12, 0, 6) });
        fixtures.Children.Add(Caption("LIVE LEVEL"));
        fixtures.Children.Add(_lightPreview);
        fixtures.Children.Add(new Separator { Margin = new Thickness(0, 12, 0, 6) });
        fixtures.Children.Add(Caption("DMX PATCH TEST · REAL OUTPUT"));
        fixtures.Children.Add(Form(
            ("Universe", _dmxUniverse),
            ("Channel 1–512", _dmxChannel),
            ("Value 0–255", _dmxValue)));
        fixtures.Children.Add(Buttons(Button("Send test channel", SendDmxTest)));
        var left = new StackPanel();
        left.Children.Add(new TextBlock { Text = "Fixtures", FontWeight = FontWeights.Bold, Margin = new Thickness(4) });
        left.Children.Add(new Border { Height = 180, Child = _fixtureList });
        left.Children.Add(new TextBlock { Text = "Light cues", FontWeight = FontWeights.Bold, Margin = new Thickness(4, 10, 4, 4) });
        left.Children.Add(new Border { Height = 260, Child = _lightingList });
        return Split(new ScrollViewer { Content = left }, fixtures);
    }

    LightingFixture? SelectedFixture() => _fixtureList.SelectedItem as LightingFixture;
    LightingCue? SelectedLighting() => (_lightingList.SelectedItem as LightingRow)?.Cue;

    void AddFixture()
    {
        var fixture = new LightingFixture
        {
            Name = $"Fixture {_runtime.State.Fixtures.Count + 1}",
            Profile = LightingProfile.Rgbw, Channels = LightingFixture.ChannelsFor(LightingProfile.Rgbw)
        };
        fixture.Normalize();
        _runtime.State.Fixtures.Add(fixture);
        Save(); RefreshFixtures(); _fixtureList.SelectedItem = fixture;
    }

    void SaveFixture()
    {
        if (SelectedFixture() is not { } fixture) return;
        fixture.Name = _fixtureName.Text;
        fixture.Universe = ParseInt(_fixtureUniverse.Text, fixture.Universe);
        fixture.StartChannel = ParseInt(_fixtureStart.Text, fixture.StartChannel);
        fixture.Profile = (_fixtureProfile.SelectedItem as ProfilePick)?.Profile ?? fixture.Profile;
        if (fixture.Profile == LightingProfile.Custom)
            fixture.Channels = ParseInt(_fixtureChannels.Text, fixture.Channels);
        fixture.Normalize();
        Save(); RefreshFixtures(); RefreshLighting();
    }

    void RemoveFixture()
    {
        if (SelectedFixture() is not { } fixture) return;
        _runtime.State.Fixtures.Remove(fixture);
        Save(); RefreshFixtures(); RefreshLighting();
    }

    void LoadFixture()
    {
        if (SelectedFixture() is not { } fixture) return;
        _fixtureName.Text = fixture.Name; _fixtureUniverse.Text = fixture.Universe.ToString();
        _fixtureStart.Text = fixture.StartChannel.ToString(); _fixtureChannels.Text = fixture.Channels.ToString();
        _fixtureProfile.SelectedItem = _fixtureProfile.Items.Cast<ProfilePick>()
            .FirstOrDefault(pick => pick.Profile == fixture.Profile);
    }

    void AddLightingCue()
    {
        var cue = new LightingCue { Name = $"Light cue {_runtime.State.LightingCues.Count + 1}", FixtureId = SelectedFixture()?.Id ?? "" };
        cue.Normalize();
        _runtime.State.LightingCues.Add(cue);
        Save(); RefreshLighting(); _lightingList.SelectedItem = cue;
    }

    void SaveLightingCue()
    {
        if (SelectedLighting() is not { } cue) return;
        cue.Name = _lightingName.Text;
        var targets = _lightingFixtures.SelectedItems.Cast<LightingFixture>().Select(fixture => fixture.Id).ToList();
        cue.FixtureIds = targets;
        cue.FixtureId = targets.FirstOrDefault() ?? "";
        cue.Intensity = ParseDouble(_lightingIntensity.Text, cue.Intensity * 100) / 100;
        cue.Red = ParseInt(_lightingRed.Text, cue.Red);
        cue.Green = ParseInt(_lightingGreen.Text, cue.Green);
        cue.Blue = ParseInt(_lightingBlue.Text, cue.Blue);
        cue.White = ParseInt(_lightingWhite.Text, cue.White);
        cue.Pan = ParseInt(_lightingPan.Text, cue.Pan);
        cue.Tilt = ParseInt(_lightingTilt.Text, cue.Tilt);
        cue.StrobeHz = ParseDouble(_lightingStrobe.Text, cue.StrobeHz);
        cue.FadeSeconds = ParseDouble(_lightingFade.Text, cue.FadeSeconds);
        cue.HoldSeconds = ParseDouble(_lightingHold.Text, cue.HoldSeconds);
        cue.ChaseSeconds = ParseDouble(_lightingChase.Text, cue.ChaseSeconds);
        cue.Enabled = _lightingEnabled.IsChecked == true;
        cue.Normalize();
        Save(); RefreshLighting();
    }

    void RemoveLightingCue()
    {
        if (SelectedLighting() is not { } cue) return;
        _runtime.State.LightingCues.Remove(cue);
        _runtime.StopLighting(cue.Id);
        Save(); RefreshLighting();
    }

    void LoadLighting()
    {
        if (SelectedLighting() is not { } cue) return;
        _lightingName.Text = cue.Name;
        _lightingFixtures.SelectedItems.Clear();
        foreach (var item in _lightingFixtures.Items.Cast<LightingFixture>())
            if (cue.FixtureIds.Count == 0 || cue.Targets(item)) _lightingFixtures.SelectedItems.Add(item);
        _lightingIntensity.Text = (cue.Intensity * 100).ToString("0");
        _lightingRed.Text = cue.Red.ToString(); _lightingGreen.Text = cue.Green.ToString();
        _lightingBlue.Text = cue.Blue.ToString(); _lightingWhite.Text = cue.White.ToString();
        _lightingPan.Text = cue.Pan.ToString(); _lightingTilt.Text = cue.Tilt.ToString();
        _lightingStrobe.Text = cue.StrobeHz.ToString("0.##");
        _lightingFade.Text = cue.FadeSeconds.ToString("0.##"); _lightingHold.Text = cue.HoldSeconds.ToString("0.##");
        _lightingChase.Text = cue.ChaseSeconds.ToString("0.##");
        _lightingEnabled.IsChecked = cue.Enabled;
    }

    void RefreshFixtures()
    {
        var selectedLive = _liveFixtureList.SelectedItem as LightingFixture;
        _fixtureList.ItemsSource = null;
        _fixtureList.ItemsSource = _runtime.State.Fixtures.ToArray();
        _liveFixtureList.ItemsSource = null;
        _liveFixtureList.ItemsSource = _runtime.State.Fixtures
            .Select(fixture => new LiveFixtureRow(fixture, _runtime.IsFixtureLive(fixture.Id))).ToArray();
        if (selectedLive is not null)
            _liveFixtureList.SelectedItem = _liveFixtureList.Items.Cast<LiveFixtureRow>()
                .FirstOrDefault(row => row.Fixture == selectedLive);
        _lightingFixtures.ItemsSource = _runtime.State.Fixtures.ToArray();
        _lightingFixtures.DisplayMemberPath = "Label";
        _fixtureProfile.ItemsSource = Enum.GetValues<LightingProfile>()
            .Select(profile => new ProfilePick(profile, ProfileLabel(profile))).ToArray();
        _fixtureProfile.DisplayMemberPath = "Label";
    }

    string? _liveLoadedFixture;

    void LoadLiveFixture()
    {
        if (_liveFixtureList.SelectedItem is not LiveFixtureRow row) return;
        // Only a genuinely different fixture loads a fresh set of values. Refreshing the list after
        // Set light live used to fire this again and wipe the color the operator had just typed.
        if (string.Equals(_liveLoadedFixture, row.Fixture.Id, StringComparison.OrdinalIgnoreCase)) return;
        _liveLoadedFixture = row.Fixture.Id;
        _liveIntensity.Text = "100";
        _liveRed.Text = "255"; _liveGreen.Text = "255"; _liveBlue.Text = "255"; _liveWhite.Text = "0";
        _livePan.Text = "128"; _liveTilt.Text = "128"; _liveStrobe.Text = "0";
    }

    void SetLiveLight()
    {
        if (_liveFixtureList.SelectedItem is not LiveFixtureRow row)
        {
            _status.Text = "LIGHT · choose a fixture from the connected lights list first.";
            return;
        }
        var fixture = row.Fixture;
        var ok = _runtime.SetFixtureLive(fixture.Id, ParseDouble(_liveIntensity.Text, 100) / 100,
            ParseInt(_liveRed.Text, 255), ParseInt(_liveGreen.Text, 255), ParseInt(_liveBlue.Text, 255),
            ParseInt(_liveWhite.Text, 0), ParseInt(_livePan.Text, 128), ParseInt(_liveTilt.Text, 128),
            ParseDouble(_liveStrobe.Text, 0));
        _status.Text = _runtime.LastStatus;
        if (ok) RefreshFixtures();
    }

    void BlackoutSelectedLight()
    {
        if (_liveFixtureList.SelectedItem is not LiveFixtureRow row)
        {
            _status.Text = "LIGHT · choose a fixture from the connected lights list first.";
            return;
        }
        _runtime.ClearFixtureLive(row.Fixture.Id);
        _status.Text = _runtime.LastStatus;
        RefreshFixtures();
    }

    sealed class LiveFixtureRow(LightingFixture fixture, bool live)
    {
        public LightingFixture Fixture { get; } = fixture;
        public override string ToString() => (live ? "● LIVE · " : "○ ") + Fixture.Label;
    }

    static string ProfileLabel(LightingProfile profile) => profile switch
    {
        LightingProfile.Dimmer => "Dimmer — 1 channel",
        LightingProfile.Rgb => "RGB — 3 channels",
        LightingProfile.Rgbw => "RGBW — 4 channels",
        LightingProfile.Rgba => "RGBA — 4 channels",
        LightingProfile.MovingHead => "Moving head — dimmer, RGB, pan, tilt",
        _ => "Custom channel count"
    };

    void SendDmxTest()
    {
        if (_runtime.SendTestDmx(ParseInt(_dmxUniverse.Text, 0), ParseInt(_dmxChannel.Text, 1),
                ParseInt(_dmxValue.Text, 255)))
            _status.Text = _runtime.LastStatus;
    }

    void RefreshLighting()
    {
        var selected = SelectedLighting();
        _lightingList.ItemsSource = null;
        _lightingList.ItemsSource = _runtime.State.LightingCues.Select(cue => new LightingRow(cue)).ToArray();
        if (selected is not null)
            _lightingList.SelectedItem = _lightingList.Items.Cast<LightingRow>().FirstOrDefault(row => row.Cue == selected);
    }

    sealed record ProfilePick(LightingProfile Profile, string Label)
    {
        public override string ToString() => Label;
    }

    // ── Audio ───────────────────────────────────────────────────────────────────────────────

    UIElement BuildAudio()
    {
        _audioList.SelectionChanged += (_, _) => LoadAudio();
        _audioAction.ItemsSource = Enum.GetValues<AudioSceneAction>().Select(action => action.ToString()).ToArray();
        var editor = new StackPanel();
        editor.Children.Add(Form(
            ("Name", _audioName),
            ("Action", _audioAction),
            ("Media file or speaker source", _audioPath),
            ("Level 0–100", _audioLevel),
            ("Fade seconds", _audioFade)));
        editor.Children.Add(_audioEnabled);
        editor.Children.Add(Buttons(
            Button("Add cue", AddAudio),
            Button("Browse media", BrowseAudio),
            Button("Save cue", SaveAudio),
            Button("Run", () => _runtime.RunAudioCue(SelectedAudio()?.Id)),
            Button("Stop", () => _runtime.StopAudioCue(SelectedAudio()?.Id)),
            Button("Stop all", () => _runtime.StopAllAudio()),
            Button("Remove", RemoveAudio)));
        editor.Children.Add(new TextBlock
        {
            Text = "Play starts the clip at its level. Fade and Duck ramp to the level over the fade time. Restore returns it to full. " +
                   "A speaker source names a speaker bus such as HOUSE.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 12, 4, 4),
            Foreground = Muted
        });
        return Split(_audioList, editor);
    }

    AudioSceneCue? SelectedAudio() => (_audioList.SelectedItem as AudioCueRow)?.Cue;

    void AddAudio()
    {
        var cue = new AudioSceneCue { Name = $"Audio cue {_runtime.State.AudioCues.Count + 1}" };
        cue.Normalize();
        _runtime.State.AudioCues.Add(cue);
        Save(); RefreshAudio(); _audioList.SelectedItem = _audioList.Items.Cast<AudioCueRow>().FirstOrDefault(row => row.Cue == cue);
    }

    void SaveAudio()
    {
        if (SelectedAudio() is not { } cue) return;
        cue.Name = _audioName.Text;
        cue.Action = Enum.TryParse<AudioSceneAction>(_audioAction.SelectedItem?.ToString(), out var action) ? action : AudioSceneAction.Play;
        cue.MediaPath = _audioPath.Text;
        cue.Level = ParseDouble(_audioLevel.Text, cue.Level * 100) / 100;
        cue.FadeSeconds = ParseDouble(_audioFade.Text, cue.FadeSeconds);
        cue.Enabled = _audioEnabled.IsChecked == true;
        cue.Normalize();
        Save(); RefreshAudio();
    }

    void BrowseAudio()
    {
        var dialog = new OpenFileDialog { Filter = "Audio and video|*.mp3;*.wav;*.m4a;*.aac;*.mp4;*.mov|All files|*.*" };
        if (dialog.ShowDialog(this) == true) _audioPath.Text = dialog.FileName;
    }

    void RemoveAudio()
    {
        if (SelectedAudio() is not { } cue) return;
        _runtime.State.AudioCues.Remove(cue);
        Save(); RefreshAudio();
    }

    void LoadAudio()
    {
        if (SelectedAudio() is not { } cue) return;
        _audioName.Text = cue.Name; _audioAction.SelectedItem = cue.Action.ToString();
        _audioPath.Text = cue.MediaPath; _audioLevel.Text = (cue.Level * 100).ToString("0");
        _audioFade.Text = cue.FadeSeconds.ToString("0.##"); _audioEnabled.IsChecked = cue.Enabled;
    }

    void RefreshAudio()
    {
        _audioList.ItemsSource = null;
        _audioList.ItemsSource = _runtime.State.AudioCues.Select(cue => new AudioCueRow(cue)).ToArray();
    }

    sealed class AudioCueRow(AudioSceneCue cue)
    {
        public AudioSceneCue Cue { get; } = cue;
        public override string ToString() => $"{Cue.Name}\n{Cue.Summary}";
    }

    // ── Moments ─────────────────────────────────────────────────────────────────────────────

    UIElement BuildMoments()
    {
        _momentList.SelectionChanged += (_, _) => LoadMoment();
        var editor = new StackPanel();
        editor.Children.Add(Form(
            ("Name", _momentName),
            ("Graphic layout", _momentLayout),
            ("Layout state id (optional)", _momentState),
            ("Lighting cue", _momentLighting),
            ("Audio cue", _momentAudio),
            ("Hold seconds", _momentHold),
            ("Hotkey (midi:60 or osc:/cue/1)", _momentHotkey)));
        editor.Children.Add(Caption("DEVICES"));
        editor.Children.Add(new Border { Height = 110, Child = _momentDevices });
        editor.Children.Add(_momentExclusive);
        editor.Children.Add(_momentEnabled);
        editor.Children.Add(Buttons(
            Button("Add moment", AddMoment),
            Button("Save moment", SaveMoment),
            Button("FIRE MOMENT", () => _runtime.FireMoment(SelectedMoment()?.Id), destructive: true),
            Button("Remove", RemoveMoment)));
        editor.Children.Add(new TextBlock
        {
            Text = "One moment is one GO: it takes the graphic, starts the light cue, plays the sound and sends the chosen devices. " +
                   "An exclusive moment keeps ordinary cues off the screens until its hold ends. Run the saved moments " +
                   "from the venue's LIVE card; FIRE MOMENT above acts on the moment selected here.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 12, 4, 4),
            Foreground = Muted
        });
        return Split(_momentList, editor);
    }

    VenueMoment? SelectedMoment() => (_momentList.SelectedItem as MomentRow)?.Moment;

    void AddMoment()
    {
        var moment = new VenueMoment { Name = $"Moment {_runtime.State.Moments.Count + 1}" };
        moment.Normalize();
        _runtime.State.Moments.Add(moment);
        Save(); RefreshMoments(); _momentList.SelectedItem = _momentList.Items.Cast<MomentRow>().FirstOrDefault(row => row.Moment == moment);
    }

    void SaveMoment()
    {
        if (SelectedMoment() is not { } moment) return;
        moment.Name = _momentName.Text;
        moment.LayoutId = (_momentLayout.SelectedItem as LayoutPick)?.Id ?? "";
        moment.StateId = _momentState.Text.Trim();
        moment.LightingCueId = (_momentLighting.SelectedItem as CuePick)?.Id ?? "";
        moment.AudioCueId = (_momentAudio.SelectedItem as CuePick)?.Id ?? "";
        moment.HoldSeconds = ParseDouble(_momentHold.Text, moment.HoldSeconds);
        moment.Hotkey = _momentHotkey.Text.Trim();
        moment.Exclusive = _momentExclusive.IsChecked == true;
        moment.Enabled = _momentEnabled.IsChecked == true;
        moment.DeviceIds = _momentDevices.SelectedItems.Cast<DevicePick>().Select(pick => pick.Id).ToList();
        moment.Normalize();
        Save(); RefreshMoments();
    }

    void RemoveMoment()
    {
        if (SelectedMoment() is not { } moment) return;
        _runtime.State.Moments.Remove(moment);
        Save(); RefreshMoments();
    }

    void LoadMoment()
    {
        if (SelectedMoment() is not { } moment) return;
        _momentName.Text = moment.Name; _momentState.Text = moment.StateId; _momentHold.Text = moment.HoldSeconds.ToString("0.##");
        _momentHotkey.Text = moment.Hotkey; _momentExclusive.IsChecked = moment.Exclusive; _momentEnabled.IsChecked = moment.Enabled;
        _momentLayout.SelectedItem = _momentLayout.Items.Cast<LayoutPick>().FirstOrDefault(pick => pick.Id == moment.LayoutId);
        _momentLighting.SelectedItem = _momentLighting.Items.Cast<CuePick>().FirstOrDefault(pick => pick.Id == moment.LightingCueId);
        _momentAudio.SelectedItem = _momentAudio.Items.Cast<CuePick>().FirstOrDefault(pick => pick.Id == moment.AudioCueId);
        _momentDevices.SelectedItems.Clear();
        foreach (var pick in _momentDevices.Items.Cast<DevicePick>().Where(pick => moment.DeviceIds.Contains(pick.Id)))
            _momentDevices.SelectedItems.Add(pick);
    }

    void RefreshMoments()
    {
        _momentList.ItemsSource = null;
        _momentList.ItemsSource = _runtime.State.Moments.Select(moment => new MomentRow(moment)).ToArray();
        _momentLayout.ItemsSource = LayoutPicks();
        _momentLayout.DisplayMemberPath = "Label";
        _momentLighting.ItemsSource = new[] { new CuePick("", "No lighting") }
            .Concat(_runtime.State.LightingCues.Select(cue => new CuePick(cue.Id, cue.Name))).ToArray();
        _momentLighting.DisplayMemberPath = "Label";
        _momentAudio.ItemsSource = new[] { new CuePick("", "No audio") }
            .Concat(_runtime.State.AudioCues.Select(cue => new CuePick(cue.Id, cue.Name))).ToArray();
        _momentAudio.DisplayMemberPath = "Label";
        _momentDevices.ItemsSource = _runtime.State.Devices.Select(device => new DevicePick(device.Id, device.Name)).ToArray();
        _momentDevices.DisplayMemberPath = "Label";
    }

    sealed class MomentRow(VenueMoment moment)
    {
        public VenueMoment Moment { get; } = moment;
        public override string ToString() => $"{Moment.Name}\n{Moment.Summary}";
    }

    sealed record TimeZonePick(string Id, string Label) { public override string ToString() => Label; }
    sealed record LayoutPick(string Id, string Label) { public override string ToString() => Label; }
    sealed record CuePick(string Id, string Label) { public override string ToString() => Label; }
    sealed record DevicePick(string Id, string Label) { public override string ToString() => Label; }

    List<LayoutPick> LayoutPicks()
    {
        var picks = new List<LayoutPick> { new("", "Keep the published layout") };
        foreach (var display in _catalog.Displays)
            foreach (var layout in display.Layouts)
                picks.Add(new LayoutPick(layout.Id, $"{display.Name} · {layout.Name}"));
        return picks;
    }

    // ── Zones and takeover ──────────────────────────────────────────────────────────────────

    UIElement BuildTakeover()
    {
        _zoneList.SelectionChanged += (_, _) => LoadZone();
        var editor = new StackPanel();
        editor.Children.Add(Form(("Zone name", _zoneName)));
        editor.Children.Add(Caption("DISPLAYS IN THE ZONE (none means every display)"));
        editor.Children.Add(new Border { Height = 150, Child = _zoneDisplays });
        editor.Children.Add(Buttons(
            Button("Add zone", AddZone),
            Button("Save zone", SaveZone),
            Button("Remove", RemoveZone)));
        editor.Children.Add(new Separator { Margin = new Thickness(0, 14, 0, 8) });
        editor.Children.Add(Caption("TAKE OVER"));
        editor.Children.Add(Form(("Zone", _takeoverZone), ("Layout (empty freezes what is on air)", _takeoverLayout)));
        editor.Children.Add(Buttons(
            Button("TAKE THE SCREENS", () => Takeover(), destructive: true),
            Button("Release takeover", () => _runtime.ReleaseTakeover())));
        editor.Children.Add(new TextBlock
        {
            Text = "A takeover outranks schedules and cues, so an unattended timer cannot paint over a halftime look. " +
                   "Emergency still outranks the takeover. Releasing it resumes the playlist that was running. " +
                   "The zone and the TAKE/RELEASE controls are on the venue's LIVE card; the buttons above take the screens now.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 12, 4, 4),
            Foreground = Muted
        });
        return Split(_zoneList, editor);
    }

    void Takeover()
    {
        var zone = (_takeoverZone.SelectedItem as ZonePick)?.Id;
        var layout = (_takeoverLayout.SelectedItem as LayoutPick)?.Id;
        _runtime.Takeover(zone, string.IsNullOrWhiteSpace(layout) ? null : layout);
    }

    VenueZone? SelectedZone() => (_zoneList.SelectedItem as ZoneRow)?.Zone;

    void AddZone()
    {
        var zone = new VenueZone { Name = $"Zone {_runtime.State.Zones.Count + 1}" };
        zone.Normalize();
        _runtime.State.Zones.Add(zone);
        Save(); RefreshZones(); _zoneList.SelectedItem = _zoneList.Items.Cast<ZoneRow>().FirstOrDefault(row => row.Zone == zone);
    }

    void SaveZone()
    {
        if (SelectedZone() is not { } zone) return;
        zone.Name = _zoneName.Text;
        zone.DisplayIds = _zoneDisplays.SelectedItems.Cast<DisplayPick>().Select(pick => pick.Id).ToList();
        zone.Normalize();
        Save(); RefreshZones();
    }

    void RemoveZone()
    {
        if (SelectedZone() is not { } zone) return;
        _runtime.State.Zones.Remove(zone);
        Save(); RefreshZones();
    }

    void LoadZone()
    {
        if (SelectedZone() is not { } zone) return;
        _zoneName.Text = zone.Name;
        _zoneDisplays.SelectedItems.Clear();
        foreach (var pick in _zoneDisplays.Items.Cast<DisplayPick>().Where(pick => zone.DisplayIds.Contains(pick.Id)))
            _zoneDisplays.SelectedItems.Add(pick);
    }

    void RefreshZones()
    {
        _zoneList.ItemsSource = null;
        _zoneList.ItemsSource = _runtime.State.Zones.Select(zone => new ZoneRow(zone)).ToArray();
        _zoneDisplays.ItemsSource = _catalog.Displays.Select(display => new DisplayPick(display.Id, display.Name)).ToArray();
        _zoneDisplays.DisplayMemberPath = "Label";
        _takeoverZone.ItemsSource = new[] { new ZonePick("", "Every display") }
            .Concat(_runtime.State.Zones.Select(zone => new ZonePick(zone.Id, zone.Name))).ToArray();
        _takeoverZone.DisplayMemberPath = "Label";
        _takeoverZone.SelectedIndex = 0;
        _takeoverLayout.ItemsSource = LayoutPicks();
        _takeoverLayout.DisplayMemberPath = "Label";
        _takeoverLayout.SelectedIndex = 0;
    }

    sealed class ZoneRow(VenueZone zone)
    {
        public VenueZone Zone { get; } = zone;
        public override string ToString() => $"{Zone.Name}\n{(Zone.DisplayIds.Count == 0 ? "Every display" : $"{Zone.DisplayIds.Count} displays")}";
    }

    sealed record ZonePick(string Id, string Label) { public override string ToString() => Label; }
    sealed record DisplayPick(string Id, string Label) { public override string ToString() => Label; }

    // ── Emergency and wayfinding ────────────────────────────────────────────────────────────

    UIElement BuildEmergency()
    {
        var editor = new StackPanel();
        editor.Children.Add(Caption("EMERGENCY PRESET"));
        editor.Children.Add(Form(
            ("Name", _emergencyName),
            ("Message shown on every screen", _emergencyMessage),
            ("Layout (empty builds the full-frame emergency card)", _emergencyLayout),
            ("Hold seconds (0 keeps it until released)", _emergencyHold),
            ("Channel offline card text", _emergencyOfflineText)));
        editor.Children.Add(_emergencyOwnDisplay);
        editor.Children.Add(_emergencyEnabled);
        editor.Children.Add(_emergencyRemote);
        editor.Children.Add(_emergencyChannels);
        editor.Children.Add(Buttons(
            Button("Save preset", SaveEmergency),
            Button("FIRE ON EVERY SCREEN", () => _runtime.FireEmergency(), destructive: true),
            Button("Release", () => _runtime.ReleaseEmergency())));
        editor.Children.Add(new TextBlock
        {
            Text = "An emergency publishes to every display at once and cannot be overridden by a cue, a schedule, a moment or a takeover. " +
                   "With channel offline enabled, every venue channel leaves air and shows its own offline card while the displays keep the " +
                   "emergency message. Zero hold keeps it up until you press Release. FIRE and RELEASE are also on the venue's LIVE card, " +
                   "where they can be reached without opening this window.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 12, 4, 4),
            Foreground = new SolidColorBrush(_light ? Color.FromRgb(0xA3, 0x26, 0x26) : Color.FromRgb(255, 180, 180))
        });
        return new ScrollViewer { Content = editor, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    void SaveEmergency()
    {
        var preset = _runtime.State.Emergency;
        preset.Name = _emergencyName.Text;
        preset.Message = _emergencyMessage.Text;
        preset.OwnDisplay = _emergencyOwnDisplay.IsChecked == true;
        // Saving with its own display creates that screen now, so its card can be designed and
        // previewed before the first emergency rather than only appearing when one fires.
        if (preset.OwnDisplay)
        {
            var own = _catalog.EnsurePurposeDisplay(DisplayKind.Emergency, "EMERGENCY", preset.OwnDisplayId);
            preset.OwnDisplayId = own.Id;
            _emergencyLayout.ItemsSource = LayoutPicks();
            _emergencyLayout.DisplayMemberPath = "Label";
        }
        preset.LayoutId = (_emergencyLayout.SelectedItem as LayoutPick)?.Id ?? "";
        preset.HoldSeconds = ParseDouble(_emergencyHold.Text, preset.HoldSeconds);
        preset.ChannelsOffline = _emergencyChannels.IsChecked == true;
        preset.OfflineText = _emergencyOfflineText.Text;
        preset.Enabled = _emergencyEnabled.IsChecked == true;
        preset.FromRemote = _emergencyRemote.IsChecked == true;
        preset.Normalize();
        Save();
        _status.Text = $"EMERGENCY preset saved · {preset.Name}";
    }

    UIElement BuildWayfinding()
    {
        _boardList.SelectionChanged += (_, _) => LoadBoard();
        var editor = new StackPanel();
        editor.Children.Add(Form(
            ("Board name", _boardName),
            ("Display (used when the board is not its own screen)", _boardDisplay),
            ("Layout", _boardLayout),
            ("Direction", _boardDirection),
            ("Minutes", _boardMinutes)));
        editor.Children.Add(_boardOwnDisplay);
        _boardOwnDisplay.Checked += (_, _) => _boardDisplay.IsEnabled = false;
        _boardOwnDisplay.Unchecked += (_, _) => _boardDisplay.IsEnabled = true;
        editor.Children.Add(_boardEnabled);
        editor.Children.Add(Buttons(
            Button("Add board", AddBoard),
            Button("Save board", SaveBoard),
            Button("Publish board", () => _runtime.PublishWayfinding(SelectedBoard()?.Id)),
            Button("Remove", RemoveBoard)));
        editor.Children.Add(new TextBlock
        {
            Text = "A wayfinding board is a display with its own layout, direction and walking time. It is not a show graphic, " +
                   "so it can sit on a concourse screen while the arena runs its rotation. Every enabled board has its own " +
                   "button on the venue's LIVE card; Publish board above shows the board selected here.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 12, 4, 4),
            Foreground = Muted
        });
        return Split(_boardList, editor);
    }

    WayfindingBoard? SelectedBoard() => (_boardList.SelectedItem as BoardRow)?.Board;

    void AddBoard()
    {
        var board = new WayfindingBoard { Name = $"Board {_runtime.State.Wayfinding.Count + 1}", DisplayId = _catalog.ActiveDisplay.Id };
        board.Normalize();
        _runtime.State.Wayfinding.Add(board);
        Save(); RefreshBoards(); _boardList.SelectedItem = _boardList.Items.Cast<BoardRow>().FirstOrDefault(row => row.Board == board);
    }

    void SaveBoard()
    {
        if (SelectedBoard() is not { } board) return;
        board.Name = _boardName.Text;
        var own = _boardOwnDisplay.IsChecked == true;
        // Flipping a board onto its own screen drops the old show display, so the board builds a
        // fresh wayfinding display instead of capturing the one it used to borrow.
        if (own != board.OwnDisplay) board.DisplayId = "";
        board.OwnDisplay = own;
        if (!own) board.DisplayId = (_boardDisplay.SelectedItem as DisplayPick)?.Id ?? "";
        else
        {
            // Create the board's own screen on save, so it exists (and can be designed) before the
            // board is first published.
            var display = _catalog.EnsurePurposeDisplay(DisplayKind.Wayfinding, $"WAYFINDING · {board.Name}", board.DisplayId);
            board.DisplayId = display.Id;
            _boardLayout.ItemsSource = LayoutPicks();
            _boardLayout.DisplayMemberPath = "Label";
        }
        board.LayoutId = (_boardLayout.SelectedItem as LayoutPick)?.Id ?? "";
        board.Direction = _boardDirection.Text;
        board.Minutes = ParseInt(_boardMinutes.Text, board.Minutes);
        board.Enabled = _boardEnabled.IsChecked == true;
        board.Normalize();
        Save(); RefreshBoards();
    }

    void RemoveBoard()
    {
        if (SelectedBoard() is not { } board) return;
        _runtime.State.Wayfinding.Remove(board);
        Save(); RefreshBoards();
    }

    void LoadBoard()
    {
        if (SelectedBoard() is not { } board) return;
        _boardName.Text = board.Name; _boardDirection.Text = board.Direction;
        _boardMinutes.Text = board.Minutes.ToString(); _boardEnabled.IsChecked = board.Enabled;
        _boardOwnDisplay.IsChecked = board.OwnDisplay;
        _boardDisplay.IsEnabled = !board.OwnDisplay;
        _boardDisplay.SelectedItem = _boardDisplay.Items.Cast<DisplayPick>().FirstOrDefault(pick => pick.Id == board.DisplayId);
        _boardLayout.SelectedItem = _boardLayout.Items.Cast<LayoutPick>().FirstOrDefault(pick => pick.Id == board.LayoutId);
    }

    void RefreshBoards()
    {
        _boardList.ItemsSource = null;
        _boardList.ItemsSource = _runtime.State.Wayfinding.Select(board => new BoardRow(board)).ToArray();
        _boardDisplay.ItemsSource = _catalog.Displays.Select(display => new DisplayPick(display.Id, display.Name)).ToArray();
        _boardDisplay.DisplayMemberPath = "Label";
        _boardLayout.ItemsSource = LayoutPicks();
        _boardLayout.DisplayMemberPath = "Label";
    }

    sealed class BoardRow(WayfindingBoard board)
    {
        public WayfindingBoard Board { get; } = board;
        public override string ToString() => $"{Board.Name}\n{Board.Direction}";
    }

    // ── Integrations ────────────────────────────────────────────────────────────────────────

    UIElement BuildIntegrations()
    {
        var panel = new StackPanel { Margin = new Thickness(8) };
        panel.Children.Add(_integrationEnabled);
        panel.Children.Add(Form(("Port", _integrationPort), ("Token (sent as X-Venue-Token)", _integrationToken)));
        panel.Children.Add(_integrationCues);
        panel.Children.Add(_integrationTakeover);
        panel.Children.Add(_integrationEmergency);
        panel.Children.Add(Buttons(
            Button("Save settings", SaveIntegrations),
            Button("Start API", () => { if (_runtime.StartIntegrations(out var message)) _status.Text = message; else _status.Text = message; }),
            Button("Stop API", () => { _runtime.StopIntegrations(); RefreshLive(); })));
        panel.Children.Add(_integrationState);
        panel.Children.Add(Caption("COMMANDS"));
        _commandList.ItemsSource = VenueCommands.All.Select(command =>
            $"{command.Id} · {command.Label} · args: {(command.Arguments.Length == 0 ? "none" : command.Arguments)}{(command.Destructive ? " · needs confirm" : "")}").ToArray();
        panel.Children.Add(_commandList);
        panel.Children.Add(new TextBlock
        {
            Text = "POST http://localhost:PORT/command with {\"command\":\"moment\",\"args\":\"id\"}. " +
                   "Destructive commands also need {\"confirm\":\"takeover\"}. The API binds to localhost only, " +
                   "refuses a wrong token, and allows 120 calls a minute.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0),
            Foreground = Muted
        });
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    void SaveIntegrations()
    {
        var settings = _runtime.State.Integrations;
        settings.Enabled = _integrationEnabled.IsChecked == true;
        settings.Port = ParseInt(_integrationPort.Text, settings.Port);
        settings.Token = _integrationToken.Text;
        settings.AllowRemoteCues = _integrationCues.IsChecked == true;
        settings.AllowTakeover = _integrationTakeover.IsChecked == true;
        settings.AllowEmergency = _integrationEmergency.IsChecked == true;
        settings.Normalize();
        Save();
        RefreshLive();
        _status.Text = $"INTEGRATIONS saved · port {settings.Port}";
    }

    // ── Timecode ────────────────────────────────────────────────────────────────────────────

    UIElement BuildTimecode()
    {
        _timecodeSource.ItemsSource = Enum.GetValues<TimecodeSource>().Select(source => source.ToString()).ToArray();
        // A frame rate or offset applies when the operator leaves the field or presses Enter, not
        // only when the Save timecode button is found, so the readout follows the edit at once.
        _timecodeFps.LostFocus += (_, _) => SaveTimecode();
        _timecodeOffset.LostFocus += (_, _) => SaveTimecode();
        _timecodeFps.KeyDown += (_, e) => { if (e.Key != Key.Enter) return; e.Handled = true; SaveTimecode(); };
        _timecodeOffset.KeyDown += (_, e) => { if (e.Key != Key.Enter) return; e.Handled = true; SaveTimecode(); };
        _timecodeSource.DropDownClosed += (_, _) => SaveTimecode();
        _timecodeChase.Click += (_, _) => SaveTimecode();
        _timecodeWall.Click += (_, _) => SaveTimecode();
        _timecodeZone.DropDownClosed += (_, _) => SaveTimecode();
        _timecodeZone.DisplayMemberPath = "Label";
        // The whole list of system zones, plus "this computer" so the desk still works on a laptop
        // that travels between venues without pinning a zone that is wrong at the next show.
        _timecodeZone.ItemsSource = new[] { new TimeZonePick("", $"This computer · {WallClockTimecode.Label("")}") }
            .Concat(TimeZoneInfo.GetSystemTimeZones().Select(zone => new TimeZonePick(zone.Id, WallClockTimecode.Label(zone.Id))))
            .ToArray();
        _timecodeZone.SelectedIndex = 0;
        _timecodeZone.ToolTip = "The time zone whose real time of day the timecode plate shows";
        _timecodeFps.ToolTip = "Frames per second, 1–240. Frame numbers run 0 to fps−1, so 240 fps shows a three-digit field from 000 to 239.";
        var panel = new StackPanel { Margin = new Thickness(8), Width = 520, HorizontalAlignment = HorizontalAlignment.Left };
        panel.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(8, 11, 15)), Padding = new Thickness(16),
            CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 4, 0, 10),
            Child = new StackPanel { Children = { _timecodeLine, _driftLine } }
        });
        panel.Children.Add(Form(
            ("Source", _timecodeSource),
            ("Frames per second (1–240)", _timecodeFps),
            ("Offset seconds", _timecodeOffset)));
        panel.Children.Add(_timecodeChase);
        panel.Children.Add(new TextBlock
        {
            Text = "REAL-WORLD CLOCK", FontSize = 10, FontWeight = FontWeights.Bold,
            Opacity = 0.7, Margin = new Thickness(0, 10, 0, 3)
        });
        panel.Children.Add(_timecodeWall);
        panel.Children.Add(_timecodeZone);
        panel.Children.Add(Buttons(
            Button("Save timecode", SaveTimecode),
            Button("Re-chase now", () => _runtime.ReChaseTimecode()),
            Button("Stop", () => { _runtime.Timecode.Stop(); RefreshLive(); })));
        panel.Children.Add(new TextBlock
        {
            Text = "MTC arrives on MIDI input 0. LTC is read from a serial LTC reader that sends HH:MM:SS:FF lines. " +
                   "Frame rates from 1 to 240 fps are accepted; above 99 fps the frame field uses three digits (for 240 fps, " +
                   "frames 000–239). Drift is the incoming position minus where this clock expected to be; a growing drift is shown in red " +
                   "so a stopped source is never mistaken for a locked one. With the real-world clock on, the plate is " +
                   "the actual time of day in the chosen zone (plus the offset) and incoming frames are ignored until it " +
                   "is switched off.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0),
            Foreground = Muted
        });
        return panel;
    }

    void SaveTimecode()
    {
        var settings = _runtime.State.Timecode;
        var source = Enum.TryParse<TimecodeSource>(_timecodeSource.SelectedItem?.ToString(), out var parsed) ? parsed : TimecodeSource.None;
        var wall = _timecodeWall.IsChecked == true;
        settings.Fps = ParseDouble(_timecodeFps.Text, settings.Fps);
        settings.OffsetSeconds = ParseDouble(_timecodeOffset.Text, settings.OffsetSeconds);
        settings.Chase = _timecodeChase.IsChecked == true;
        settings.WallClock = wall;
        if (wall) settings.TimeZoneId = (_timecodeZone.SelectedItem as TimeZonePick)?.Id ?? "";
        settings.Normalize();
        _runtime.Timecode.SetFps(settings.Fps);
        if (wall) _runtime.SetWallClock(true, settings.TimeZoneId, out _);
        else _runtime.SetTimecodeSource(source);
        Save();
        // Write back what the clock now holds, so a clamped entry is visible instead of ignored, and
        // paint the readout at the new frame rate straight away.
        ShowTimecodeControls(settings);
        _timecodeFps.Text = settings.Fps.ToString("0.##");
        _timecodeOffset.Text = settings.OffsetSeconds.ToString("0.##");
        RefreshTimecode();
        _status.Text = settings.WallClock
            ? $"TIMECODE saved · real-world clock · {WallClockTimecode.Label(settings.TimeZoneId)}"
            : $"TIMECODE saved · {settings.Fps:0.##} fps · {(settings.Enabled ? settings.Source.ToString() : "off")}";
    }

    /// <summary>
    /// A frame source and a real-world clock are alternate masters: only the one in charge stays
    /// editable, so an operator cannot chase MTC while the plate is reading a zone's own time.
    /// </summary>
    void ShowTimecodeControls(TimecodeSettings settings)
    {
        _timecodeSource.IsEnabled = !settings.WallClock;
        _timecodeChase.IsEnabled = !settings.WallClock;
        _timecodeZone.IsEnabled = settings.WallClock;
        _timecodeZone.SelectedItem = _timecodeZone.Items.OfType<TimeZonePick>()
            .FirstOrDefault(pick => pick.Id == settings.TimeZoneId);
    }

    // ── Shared refresh and save ─────────────────────────────────────────────────────────────

    void RefreshAll()
    {
        RefreshDevices();
        RefreshFixtures();
        RefreshLighting();
        RefreshAudio();
        RefreshMoments();
        RefreshZones();
        RefreshBoards();
        SelectFirst(_deviceList);
        SelectFirst(_fixtureList);
        SelectFirst(_lightingList);
        SelectFirst(_audioList);
        SelectFirst(_momentList);
        SelectFirst(_zoneList);
        SelectFirst(_boardList);
        _emergencyName.Text = _runtime.State.Emergency.Name;
        _emergencyOwnDisplay.IsChecked = _runtime.State.Emergency.OwnDisplay;
        _emergencyMessage.Text = _runtime.State.Emergency.Message;
        _emergencyHold.Text = _runtime.State.Emergency.HoldSeconds.ToString("0.##");
        _emergencyChannels.IsChecked = _runtime.State.Emergency.ChannelsOffline;
        _emergencyOfflineText.Text = _runtime.State.Emergency.OfflineText;
        _emergencyEnabled.IsChecked = _runtime.State.Emergency.Enabled;
        _emergencyRemote.IsChecked = _runtime.State.Emergency.FromRemote;
        _emergencyLayout.ItemsSource = LayoutPicks();
        _emergencyLayout.DisplayMemberPath = "Label";
        _emergencyLayout.SelectedItem = _emergencyLayout.Items.Cast<LayoutPick>().FirstOrDefault(pick => pick.Id == _runtime.State.Emergency.LayoutId);
        var settings = _runtime.State.Integrations;
        _integrationEnabled.IsChecked = settings.Enabled;
        _integrationPort.Text = settings.Port.ToString();
        _integrationToken.Text = settings.Token;
        _integrationCues.IsChecked = settings.AllowRemoteCues;
        _integrationTakeover.IsChecked = settings.AllowTakeover;
        _integrationEmergency.IsChecked = settings.AllowEmergency;
        var timecode = _runtime.State.Timecode;
        _timecodeSource.SelectedItem = timecode.Source.ToString();
        _timecodeFps.Text = timecode.Fps.ToString("0.##");
        _timecodeOffset.Text = timecode.OffsetSeconds.ToString("0.##");
        _timecodeChase.IsChecked = timecode.Chase;
        _timecodeWall.IsChecked = timecode.WallClock;
        ShowTimecodeControls(timecode);
        RefreshLive();
    }

    void RefreshLive()
    {
        var priority = _runtime.Priority;
        var banner = priority.Banner(DateTimeOffset.Now);
        if (banner != _banner.Text) _banner.Text = banner;
        _banner.Foreground = priority.Level switch
        {
            VenuePriority.Emergency => _bannerEmergency,
            VenuePriority.Takeover => _bannerTakeover,
            VenuePriority.Cue => _bannerCue,
            _ => _bannerDefault
        };
        _status.Text = _runtime.LastStatus;
        RefreshTimecode();
        _lightPreview.Value = _runtime.State.LightingCues.Select(cue => _runtime.LightingLevel(cue.Id)).DefaultIfEmpty(0).Max();
        _integrationState.Text = _runtime.IntegrationsRunning
            ? $"API running on http://localhost:{_runtime.State.Integrations.Port}/"
            : "API stopped";
        // Rebuild the device rows only when their state text actually changed. Refreshing on every
        // 250ms tick made a selection flicker while an operator was editing a device.
        var signature = string.Join("|", _runtime.State.Devices.Select(device =>
            $"{device.Id}:{device.Online}:{device.LastMessage}:{device.LastError}:{device.LastSentAt?.Ticks}"));
        if (signature != _deviceStateSignature)
        {
            _deviceStateSignature = signature;
            var selected = SelectedDevice();
            RefreshDevices();
            if (selected is not null)
                _deviceList.SelectedItem = _deviceList.Items.Cast<DeviceRow>()
                    .FirstOrDefault(row => row.Device == selected);
        }
    }

    /// <summary>
    /// The plate under the source picker, painted from the running clock on the show's own cadence.
    /// Each string and brush is only written when it really changed, so a steady clock is a steady
    /// readout instead of one that flickers several times a second.
    /// </summary>
    public void RefreshTimecode()
    {
        var clock = _runtime.Timecode;
        var line = clock.Running ? clock.PositionLabel : "--:--:--:--";
        if (line != _timecodeShown)
        {
            _timecodeShown = line;
            _timecodeLine.Text = line;
        }
        var drift = clock.Drift.TotalSeconds;
        var wall = _runtime.State.Timecode.WallClock;
        var driftText = clock.Running
            ? wall
                ? $"real-world clock · {WallClockTimecode.Label(_runtime.State.Timecode.TimeZoneId)}"
                : $"drift {ShownDrift(drift)}s · {_runtime.State.Timecode.Source}"
            : $"{(_runtime.State.Timecode.Enabled ? "waiting for frames" : "timecode off")}";
        if (driftText != _driftShown)
        {
            _driftShown = driftText;
            _driftLine.Text = driftText;
        }
        // A drifting source is the warning; a real-world clock has no source to be late against.
        var late = !wall && clock.Running && Math.Abs(drift) > 0.25;
        if (late == _driftLateShown) return;
        _driftLateShown = late;
        _driftLine.Foreground = late ? _driftLate : _driftOk;
    }

    /// <summary>Drift to a tenth of a second with a steady sign. A source jittering around zero used
    /// to flip +0.001/-0.001 four times a second, which is flicker of its own.</summary>
    static string ShownDrift(double seconds)
    {
        if (!double.IsFinite(seconds) || Math.Abs(seconds) < 0.05) return "0.0";
        return Math.Round(seconds, 1).ToString("+0.0;-0.0;0.0");
    }

    void ExportVenue()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export venue settings", Filter = "ScorePlus Venue (*.spv)|*.spv",
            DefaultExt = ".spv", AddExtension = true, FileName = "venue.spv"
        };
        if (dialog.ShowDialog(this) != true) return;
        // Commit what is on the desk before writing the file: the export used to leave a device,
        // fixture, cue or timecode value that had been typed but not saved out of the .spv.
        Save();
        _runtime.ExportVenue(dialog.FileName);
        _status.Text = _runtime.LastStatus;
    }

    void ImportVenue()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import venue settings",
            Filter = "ScorePlus Venue (*.spv)|*.spv|All files (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) != true) return;
        if (!_runtime.ImportVenue(dialog.FileName)) { _status.Text = _runtime.LastStatus; return; }
        // The imported document replaces every list at once, so the whole window is rebuilt from it.
        _deviceStateSignature = "";
        RefreshAll();
        _status.Text = _runtime.LastStatus;
    }

    void Save()
    {
        _runtime.State.Priority.Normalize();
        _runtime.State.Emergency.Normalize();
        _runtime.State.Timecode.Normalize();
        _runtime.State.Integrations.Normalize();
        _runtime.Hub.EnsureListeners(_runtime.State.Devices);
        _runtime.Save();
    }

    static void SelectFirst(ListBox list)
    {
        if (list.SelectedItem is null && list.Items.Count > 0) list.SelectedIndex = 0;
    }

    static int ParseInt(string? text, int fallback) => int.TryParse((text ?? "").Trim(), out var value) ? value : fallback;
    static double ParseDouble(string? text, double fallback) => double.TryParse((text ?? "").Trim(), out var value) && double.IsFinite(value) ? value : fallback;

    sealed class LightingRow(LightingCue cue)
    {
        public LightingCue Cue { get; } = cue;
        public override string ToString() => $"{Cue.Name}\n{Cue.Summary}";
    }
}