using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// Stage 2 game-day data bridge desk: scoreboard and shot-clock inputs over serial, TCP, UDP and
/// GPIO line protocols, plus the venue timecode and shot clock that every screen can show.
/// Built in code with the operator theme brushes.
/// </summary>
public sealed class GameDayBridgeWindow : Window
{
    static readonly string[] Formats = ["keyvalue", "csv", "json", "gpio"];

    readonly VenueStore _store;
    readonly GameEngine _engine;
    readonly string _theme;
    readonly GameDayBridgeRuntime _runtime;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    readonly ListBox _inputList = new();
    readonly TextBox _name = InputBox("Input name");
    readonly ComboBox _kind = ThemedCombo("Serial, TCP, UDP or GPIO input");
    readonly CheckBox _enabled = new() { Content = "Enabled", VerticalAlignment = VerticalAlignment.Center };
    readonly TextBox _serialPort = InputBox("COM port, for example COM3");
    readonly TextBox _baud = InputBox("Baud rate, for example 9600");
    readonly TextBox _host = InputBox("Bind or listen address; 0.0.0.0 means every adapter");
    readonly TextBox _port = InputBox("TCP or UDP port, for example 7801");
    readonly TextBox _gpioPin = InputBox("GPIO pin number 1–64");
    readonly ComboBox _gpioAction = ThemedCombo("Action fired when the GPIO contact makes");
    readonly ComboBox _format = ThemedCombo("Line format");
    readonly TextBlock _endpointText = Text("", 10, muted: true);
    readonly TextBlock _lastSeenText = Text("", 10, muted: true);
    readonly StackPanel _serialRow = new() { Orientation = Orientation.Horizontal };
    readonly StackPanel _networkRow = new() { Orientation = Orientation.Horizontal };
    readonly StackPanel _gpioRow = new() { Orientation = Orientation.Horizontal };

    readonly TextBox _testLine = InputBox("Line to parse, for example HOME=21,AWAY=14,CLOCK=12:34,PERIOD=2,SHOT=24 or GPIO 1 1");
    readonly TextBlock _testResult = Text("", 10, muted: true);
    readonly CheckBox _shotEverywhere = new() { Content = "Show shot clock on every screen" };
    readonly CheckBox _timecodeEverywhere = new() { Content = "Show venue timecode on every screen" };
    readonly TextBlock _readout = Text("", 12, bold: true);

    readonly TextBlock _status = new();
    readonly TextBlock _runtimeStatus = Text("", 10, muted: true);
    bool _syncing;
    bool _closed;

    public GameDayBridgeWindow(VenueStore store, GameEngine engine, string theme = "Dark")
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _theme = theme;

        _runtime = GameDayBridgeRuntime.Current ?? new GameDayBridgeRuntime(engine, () => _store.State.GameDay);
        GameDayBridgeRuntime.Current = _runtime;
        if (_store.State.GameDay.Enabled && !_runtime.IsRunning) _runtime.Start();
        _runtime.Status += OnRuntimeStatus;
        _runtime.SnapshotApplied += OnSnapshotApplied;

        Title = "ScorePlus — Game Day Bridge";
        Width = 1080;
        Height = 780;
        MinWidth = 900;
        MinHeight = 640;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Segoe UI");
        SetResourceReference(BackgroundProperty, "OperatorPanelBrush");
        SetResourceReference(ForegroundProperty, "OperatorTextBrush");

        BuildFields();
        Content = BuildRoot();
        ThemeManager.Apply(this, theme);
        LoadSettings();
        RefreshInputs(selectIndex: 0);

        _timer.Tick += (_, _) => RefreshLive();
        _timer.Start();
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
            _runtime.Status -= OnRuntimeStatus;
            _runtime.SnapshotApplied -= OnSnapshotApplied;
        };
    }

    /// <summary>Starts the shared game-day bridge from the main window when the venue enables it.</summary>
    public static void EnsureStarted(VenueStore store, GameEngine engine)
    {
        if (store is null || engine is null) return;
        if (GameDayBridgeRuntime.Current is null)
            GameDayBridgeRuntime.Current = new GameDayBridgeRuntime(engine, () => store.State.GameDay);
        var runtime = GameDayBridgeRuntime.Current;
        if (store.State.GameDay.Enabled && !runtime.IsRunning) runtime.Start();
    }

    public static string ControlRoomStatus(VenueStore store)
    {
        var settings = store.State.GameDay ?? new GameDayBridgeSettings();
        var enabled = settings.Inputs.Count(input => input.Enabled);
        var running = GameDayBridgeRuntime.Current?.IsRunning == true ? "running" : "stopped";
        return $"{enabled} of {settings.Inputs.Count} input{(settings.Inputs.Count == 1 ? "" : "s")} enabled · bridge {running}";
    }

    // ---------- helpers ----------

    static TextBlock Text(string text, double size = 11, bool bold = false, bool muted = false, bool wrap = true)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            Margin = new Thickness(0, 2, 0, 2)
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        if (muted) block.Opacity = 0.76;
        return block;
    }

    static TextBlock Caption(string text)
    {
        var block = Text(text, 10, bold: true, muted: true);
        block.Margin = new Thickness(0, 8, 0, 3);
        return block;
    }

    static TextBox InputBox(string tooltip, double width = 0)
    {
        var box = new TextBox
        {
            MinHeight = 28,
            ToolTip = tooltip,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        if (width > 0) box.Width = width;
        box.SetResourceReference(Control.BackgroundProperty, "OperatorInputBrush");
        box.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        box.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
        return box;
    }

    static ComboBox ThemedCombo(string tooltip)
    {
        var box = new ComboBox
        {
            MinHeight = 28,
            ToolTip = tooltip,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        box.SetResourceReference(Control.BackgroundProperty, "OperatorInputBrush");
        box.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        box.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
        return box;
    }

    static Button ActionButton(string text, RoutedEventHandler click, bool primary = false)
    {
        var button = new Button
        {
            Content = text,
            MinHeight = 28,
            Padding = new Thickness(10, 3, 10, 3),
            Margin = new Thickness(0, 0, 6, 0),
            FontSize = 11,
            FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal
        };
        button.Click += click;
        return button;
    }

    static Border Card(string title, string caption, UIElement content)
    {
        var stack = new StackPanel();
        stack.Children.Add(Text(title, 13, bold: true));
        if (caption.Length > 0)
        {
            var hint = Text(caption, 10, muted: true);
            hint.Margin = new Thickness(0, 0, 0, 6);
            stack.Children.Add(hint);
        }
        stack.Children.Add(content);
        var border = new Border
        {
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 10),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = stack
        };
        border.SetResourceReference(Border.BackgroundProperty, "OperatorSurfaceBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        return border;
    }

    void BuildFields()
    {
        _kind.ItemsSource = Enum.GetNames<GameDayInputKind>();
        _gpioAction.ItemsSource = Enum.GetNames<GameDayGpioAction>();
        _format.ItemsSource = Formats;
        _inputList.MinHeight = 160;
        _inputList.MaxHeight = 220;
        _inputList.SelectionChanged += (_, _) => { if (!_syncing) { CommitEditor(); LoadEditor(); } };
        _kind.SelectionChanged += (_, _) => { if (!_syncing) UpdateFieldVisibility(); };
        _format.SelectionChanged += (_, _) => { if (!_syncing) UpdateFieldVisibility(); };

        _serialRow.Children.Add(Text("PORT", 10, muted: true));
        _serialRow.Children.Add(_serialPort);
        _serialPort.Width = 90;
        _serialRow.Children.Add(Text("  BAUD", 10, muted: true));
        _serialRow.Children.Add(_baud);
        _baud.Width = 80;

        _networkRow.Children.Add(Text("HOST", 10, muted: true));
        _networkRow.Children.Add(_host);
        _host.Width = 150;
        _networkRow.Children.Add(Text("  PORT", 10, muted: true));
        _networkRow.Children.Add(_port);
        _port.Width = 70;

        _gpioRow.Children.Add(Text("PIN", 10, muted: true));
        _gpioRow.Children.Add(_gpioPin);
        _gpioPin.Width = 55;
        _gpioRow.Children.Add(Text("  ACTION", 10, muted: true));
        _gpioRow.Children.Add(_gpioAction);
        _gpioAction.Width = 160;

        _shotEverywhere.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        _timecodeEverywhere.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        _enabled.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        _shotEverywhere.Click += (_, _) => SaveFlags();
        _timecodeEverywhere.Click += (_, _) => SaveFlags();
    }

    UIElement BuildRoot()
    {
        var root = new Grid { Margin = new Thickness(14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 10) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        var restart = ActionButton("RESTART BRIDGE", (_, _) => { _runtime.Restart(); SetStatus("GAME-DAY BRIDGE restarted"); });
        restart.ToolTip = "Close every listener and open the enabled inputs again from the saved settings";
        var stop = ActionButton("STOP", (_, _) => { _runtime.Stop(); SetStatus("GAME-DAY BRIDGE stopped"); });
        buttons.Children.Add(restart);
        buttons.Children.Add(stop);
        DockPanel.SetDock(buttons, Dock.Right);
        header.Children.Add(buttons);
        var titles = new StackPanel();
        titles.Children.Add(new TextBlock { Text = "GAME-DAY DATA BRIDGE", FontSize = 20, FontWeight = FontWeights.Bold });
        titles.Children.Add(Text("Scoreboard and shot-clock inputs over serial, TCP, UDP and GPIO line protocols. Readings feed the game, so layouts and feeds follow the venue scoreboard.", 11, muted: true));
        header.Children.Add(titles);
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        var body = new StackPanel();
        body.Children.Add(BuildInputsCard());
        body.Children.Add(BuildReadoutCard());
        body.Children.Add(BuildTestCard());
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 8, 0),
            Content = body
        };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);

        var footer = new Border
        {
            Padding = new Thickness(11, 7, 11, 7),
            Margin = new Thickness(0, 8, 0, 0),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7)
        };
        footer.SetResourceReference(Border.BackgroundProperty, "OperatorSurfaceBrush");
        footer.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        var footerPanel = new DockPanel { LastChildFill = true };
        var footerNote = Text("Stage 2 game-day data bridge · listeners run until you stop them", 10, muted: true);
        DockPanel.SetDock(footerNote, Dock.Right);
        footerPanel.Children.Add(footerNote);
        _status.Text = "GAME-DAY BRIDGE READY";
        _status.FontSize = 10;
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        footerPanel.Children.Add(_status);
        footer.Child = footerPanel;
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);
        return root;
    }

    UIElement BuildInputsCard()
    {
        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var left = new DockPanel { Margin = new Thickness(0, 0, 10, 0) };
        var leftButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        leftButtons.Children.Add(ActionButton("ADD INPUT", (_, _) => AddInput(), primary: true));
        leftButtons.Children.Add(ActionButton("DELETE", (_, _) => DeleteInput()));
        DockPanel.SetDock(leftButtons, Dock.Bottom);
        left.Children.Add(leftButtons);
        left.Children.Add(_inputList);
        layout.Children.Add(left);

        var editor = new StackPanel();
        Grid.SetColumn(editor, 1);
        editor.Children.Add(Caption("NAME"));
        editor.Children.Add(_name);
        editor.Children.Add(_enabled);
        editor.Children.Add(Caption("KIND"));
        editor.Children.Add(_kind);
        editor.Children.Add(Caption("ENDPOINT"));
        editor.Children.Add(_serialRow);
        editor.Children.Add(_networkRow);
        editor.Children.Add(_gpioRow);
        editor.Children.Add(Caption("LINE FORMAT"));
        editor.Children.Add(_format);
        editor.Children.Add(Text("keyvalue: HOME=21,AWAY=14,CLOCK=12:34,PERIOD=2,SHOT=24 · csv: 21,14,12:34,2,24 · json: {\"home\":21,\"shotClockSeconds\":24} · gpio: GPIO <pin> 1", 10, muted: true));
        editor.Children.Add(_endpointText);
        editor.Children.Add(_lastSeenText);
        var save = ActionButton("SAVE INPUT", (_, _) => { CommitEditor(); SetStatus("GAME-DAY BRIDGE · input saved"); }, primary: true);
        save.Margin = new Thickness(0, 8, 0, 0);
        editor.Children.Add(save);
        layout.Children.Add(editor);

        var card = Card("INPUTS", "Each enabled input opens its own listener. The GPIO kind stores a pin and action map; send GPIO <pin> 1 lines through a gpio-format port or the TEST box.", layout);
        _inputList.MinHeight = 150;
        return card;
    }

    UIElement BuildReadoutCard()
    {
        var stack = new StackPanel();
        stack.Children.Add(_readout);
        stack.Children.Add(_shotEverywhere);
        stack.Children.Add(_timecodeEverywhere);
        stack.Children.Add(Text("Layouts can bind {{VENUE_TIMECODE}} for the venue clock and {{SHOT_CLOCK}} for the shot clock. The readout below shows the shared screen line.", 10, muted: true));
        return Card("EVERY SCREEN", "Venue timecode and shot clock that travel to every board and scorebug", stack);
    }

    UIElement BuildTestCard()
    {
        var stack = new StackPanel();
        var row = new DockPanel { LastChildFill = true };
        var test = ActionButton("TEST LINE", (_, _) => TestLine(), primary: true);
        DockPanel.SetDock(test, Dock.Right);
        row.Children.Add(test);
        row.Children.Add(_testLine);
        stack.Children.Add(row);
        stack.Children.Add(_testResult);
        stack.Children.Add(_runtimeStatus);
        return Card("TEST", "Parses the line with the selected input's format and delivers the reading", stack);
    }

    // ---------- state ----------

    void LoadSettings()
    {
        _syncing = true;
        var settings = _store.State.GameDay;
        _shotEverywhere.IsChecked = settings.ShotClockOnEveryScreen;
        _timecodeEverywhere.IsChecked = settings.VenueTimecodeOnEveryScreen;
        _syncing = false;
    }

    void SaveFlags()
    {
        var settings = _store.State.GameDay;
        settings.ShotClockOnEveryScreen = _shotEverywhere.IsChecked == true;
        settings.VenueTimecodeOnEveryScreen = _timecodeEverywhere.IsChecked == true;
        _store.Save();
        RefreshLive();
    }

    List<GameDayInput> Inputs => _store.State.GameDay.Inputs;

    void RefreshInputs(int? selectIndex = null)
    {
        _syncing = true;
        var previous = selectIndex ?? _inputList.SelectedIndex;
        var items = Inputs.Select(input =>
            $"{(input.Enabled ? "●" : "○")} {input.Name}\n   {input.Kind} · {input.EndpointText} · {input.Format}"
            + (input.LastError.Length > 0 ? $" · {input.LastError}" : "")).ToList();
        _inputList.ItemsSource = items;
        if (items.Count > 0) _inputList.SelectedIndex = Math.Clamp(previous, 0, items.Count - 1);
        _syncing = false;
        LoadEditor();
        RefreshLive();
    }

    GameDayInput? SelectedInput => _inputList.SelectedIndex >= 0 && _inputList.SelectedIndex < Inputs.Count
        ? Inputs[_inputList.SelectedIndex] : null;

    void LoadEditor()
    {
        _syncing = true;
        var input = SelectedInput;
        var has = input is not null;
        _name.IsEnabled = _kind.IsEnabled = _enabled.IsEnabled = _format.IsEnabled = has;
        _serialPort.IsEnabled = _baud.IsEnabled = _host.IsEnabled = _port.IsEnabled = has;
        _gpioPin.IsEnabled = _gpioAction.IsEnabled = has;
        if (input is not null)
        {
            _name.Text = input.Name;
            _kind.SelectedItem = input.Kind.ToString();
            _enabled.IsChecked = input.Enabled;
            _serialPort.Text = input.SerialPort;
            _baud.Text = input.BaudRate.ToString(CultureInfo.InvariantCulture);
            _host.Text = input.Host;
            _port.Text = input.Port.ToString(CultureInfo.InvariantCulture);
            _gpioPin.Text = input.GpioPin.ToString(CultureInfo.InvariantCulture);
            _gpioAction.SelectedItem = input.GpioAction.ToString();
            _format.SelectedItem = Formats.Contains(input.Format) ? input.Format : "keyvalue";
            _endpointText.Text = "Endpoint: " + input.EndpointText;
            _lastSeenText.Text = input.LastAt is { } at
                ? $"Last line {at.ToLocalTime():HH:mm:ss} · {input.LastLine}" + (input.LastError.Length > 0 ? " · " + input.LastError : "")
                : "No line received yet." + (input.LastError.Length > 0 ? " · " + input.LastError : "");
        }
        else
        {
            _name.Text = "";
            _endpointText.Text = "";
            _lastSeenText.Text = "Add an input to begin.";
        }
        UpdateFieldVisibility();
        _syncing = false;
    }

    void UpdateFieldVisibility()
    {
        var kind = Enum.TryParse<GameDayInputKind>(_kind.SelectedItem?.ToString(), out var parsed) ? parsed : GameDayInputKind.Serial;
        _serialRow.Visibility = kind == GameDayInputKind.Serial ? Visibility.Visible : Visibility.Collapsed;
        _networkRow.Visibility = kind is GameDayInputKind.Tcp or GameDayInputKind.Udp ? Visibility.Visible : Visibility.Collapsed;
        _gpioRow.Visibility = kind == GameDayInputKind.Gpio ? Visibility.Visible : Visibility.Collapsed;
        if (kind == GameDayInputKind.Gpio && _format.SelectedItem?.ToString() != "gpio")
            _format.SelectedItem = "gpio";
        if (kind != GameDayInputKind.Gpio && _format.SelectedItem?.ToString() == "gpio")
            _format.SelectedItem = "keyvalue";
    }

    void CommitEditor()
    {
        var input = SelectedInput;
        if (input is null) return;
        input.Name = _name.Text.Trim();
        if (input.Name.Length == 0) input.Name = "Scoreboard input";
        if (Enum.TryParse<GameDayInputKind>(_kind.SelectedItem?.ToString(), out var kind)) input.Kind = kind;
        input.Enabled = _enabled.IsChecked == true;
        input.SerialPort = _serialPort.Text.Trim();
        if (int.TryParse(_baud.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var baud))
            input.BaudRate = baud;
        input.Host = _host.Text.Trim();
        if (int.TryParse(_port.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port))
            input.Port = port;
        if (int.TryParse(_gpioPin.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pin))
            input.GpioPin = pin;
        if (Enum.TryParse<GameDayGpioAction>(_gpioAction.SelectedItem?.ToString(), out var action))
            input.GpioAction = action;
        input.Format = _format.SelectedItem?.ToString() ?? "keyvalue";
        input.Normalize();
        _store.Save();
        var index = _inputList.SelectedIndex;
        // Refresh the row text without moving the selection or interrupting typing.
        _syncing = true;
        var items = Inputs.Select(item =>
            $"{(item.Enabled ? "●" : "○")} {item.Name}\n   {item.Kind} · {item.EndpointText} · {item.Format}"
            + (item.LastError.Length > 0 ? $" · {item.LastError}" : "")).ToList();
        _inputList.ItemsSource = items;
        if (items.Count > 0) _inputList.SelectedIndex = Math.Clamp(index, 0, items.Count - 1);
        _syncing = false;
    }

    void AddInput()
    {
        CommitEditor();
        var settings = _store.State.GameDay;
        var input = new GameDayInput
        {
            Name = $"Input {settings.Inputs.Count + 1}",
            Kind = GameDayInputKind.Tcp,
            Host = "0.0.0.0",
            Port = 7801 + settings.Inputs.Count,
            Format = "keyvalue"
        };
        input.Normalize();
        settings.Inputs.Add(input);
        _store.Save();
        _runtime.Restart();
        RefreshInputs(settings.Inputs.Count - 1);
        SetStatus("GAME-DAY BRIDGE · input added");
    }

    void DeleteInput()
    {
        var input = SelectedInput;
        if (input is null) { SetStatus("GAME-DAY BRIDGE · select an input to delete"); return; }
        var index = _inputList.SelectedIndex;
        _store.State.GameDay.Inputs.Remove(input);
        _store.Save();
        _runtime.Restart();
        RefreshInputs(Math.Max(0, index - 1));
        SetStatus("GAME-DAY BRIDGE · input removed");
    }

    void TestLine()
    {
        var line = _testLine.Text.Trim();
        if (line.Length == 0) { SetStatus("GAME-DAY BRIDGE · type a line to test"); return; }
        var input = SelectedInput;
        if (input is not null) CommitEditor();
        var probe = input ?? new GameDayInput { Name = "Test line", Format = _format.SelectedItem?.ToString() ?? "keyvalue" };
        var parsed = GameDayBridgeRules.ParseLine(line, probe.Format, probe);
        _testResult.Text = parsed is null ? "Unrecognized line for this format."
            : parsed.HasValues
                ? $"Parsed · HOME {parsed.HomeScore?.ToString() ?? "–"} · AWAY {parsed.AwayScore?.ToString() ?? "–"} "
                  + $"· CLOCK {parsed.ClockSeconds?.ToString() ?? "–"} · PERIOD {parsed.Period?.ToString() ?? "–"} · SHOT {parsed.ShotClockSeconds?.ToString() ?? "–"}"
                : "No value change (contact released or action not mapped).";
        _runtime.HandleLine(probe, line);
    }

    void OnRuntimeStatus(string message)
    {
        if (_closed) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _runtimeStatus.Text = message;
            SetStatus(message);
        }));
    }

    void OnSnapshotApplied(DeviceSnapshot snapshot)
    {
        if (_closed) return;
        Dispatcher.BeginInvoke(new Action(() => SetStatus("GAME-DAY BRIDGE · reading applied · " + snapshot.Source)));
    }

    void RefreshLive()
    {
        if (_closed) return;
        var tc = VenueControlRuntime.Current?.State.Timecode ?? new TimecodeSettings();
        var clock = VenueControlRuntime.Current?.Timecode;
        var settings = _store.State.GameDay;
        _readout.Text = GameDayBridgeRules.ScreenReadout(_engine.State, tc, clock, DateTimeOffset.Now,
            settings.ShotClockOnEveryScreen, settings.VenueTimecodeOnEveryScreen);
        var selected = SelectedInput;
        if (selected is not null && selected.LastAt is { } at)
            _lastSeenText.Text = $"Last line {at.ToLocalTime():HH:mm:ss} · {selected.LastLine}"
                + (selected.LastError.Length > 0 ? " · " + selected.LastError : "");
        if (selected is not null) _endpointText.Text = "Endpoint: " + selected.EndpointText;
    }

    void SetStatus(string message)
    {
        _status.Text = message.ToUpperInvariant();
    }
}
