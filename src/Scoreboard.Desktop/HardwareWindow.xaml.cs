using System.Globalization;
using System.IO.Ports;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

public partial class HardwareWindow : Window
{
    readonly UserPreferences _preferences;
    readonly HardwareService _service;
    readonly HardwareSettings _draft;
    readonly List<OutputRow> _outputRows = [];
    bool _loading = true;

    /// <summary>The controls of one generic board row, kept so Commit can read them back.</summary>
    sealed class OutputRow
    {
        public CheckBox Enabled = null!;
        public TextBox Name = null!;
        public TextBox Port = null!;
        public TextBox Baud = null!;
        public TextBox Digits = null!;
        public TextBox Prefix = null!;
        public TextBox Suffix = null!;
        public ComboBox Field = null!;
        public ComboBox End = null!;
    }

    public HardwareWindow(UserPreferences preferences, HardwareService service)
    {
        InitializeComponent();
        _preferences = preferences;
        _service = service;
        // Use the operator theme resources so no panel, field or log area stays navy in a light
        // theme. The theme pass also paints controls that are added after the window loads.
        ThemeManager.Apply(this, _preferences.Theme);
        _draft = preferences.Hardware.Clone();
        DeviceSelector.ItemsSource = HardwareDevices.All;
        TransportSelector.ItemsSource = HardwareTransports.All;
        RefreshPorts();
        LoadFields();
        BuildOutputRows();
        _service.Status += ServiceStatus;
        _service.Raw += ServiceRaw;
        Closed += (_, _) =>
        {
            _service.Status -= ServiceStatus;
            _service.Raw -= ServiceRaw;
        };
        StatusText.Text = _service.IsRunning ? "Connected. ScorePlus is following the controller." : "Not connected.";
    }

    void LoadFields()
    {
        _loading = true;
        try
        {
            DeviceSelector.SelectedItem = HardwareDevices.Find(_draft.DeviceId);
            TransportSelector.SelectedItem = HardwareTransports.All.FirstOrDefault(option =>
                string.Equals(option.Value, _draft.Transport, StringComparison.OrdinalIgnoreCase))
                ?? HardwareTransports.All[0];
            AutoConnectInput.IsChecked = _draft.AutoConnect;
            BaudInput.Text = _draft.BaudRate.ToString(CultureInfo.InvariantCulture);
            MqttHostInput.Text = _draft.MqttHost;
            MqttPortInput.Text = _draft.MqttPort.ToString(CultureInfo.InvariantCulture);
            MqttTlsInput.IsChecked = _draft.MqttTls;
            MqttTopicInput.Text = _draft.MqttTopic;
            MqttUserInput.Text = _draft.MqttUsername;
            MqttPasswordInput.Password = _draft.MqttPassword;
            WebSocketUrlInput.Text = _draft.WebSocketUrl;
            WebSocketTokenInput.Password = _draft.WebSocketToken;
            if (!string.IsNullOrWhiteSpace(_draft.SerialPort) && SerialPortSelector.Items.Contains(_draft.SerialPort))
                SerialPortSelector.SelectedItem = _draft.SerialPort;
            else if (SerialPortSelector.Items.Count > 0)
                SerialPortSelector.SelectedIndex = 0;
            UpdateNotes();
            UpdateVisibility();
        }
        finally { _loading = false; }
    }

    void UpdateNotes()
    {
        if (DeviceSelector.SelectedItem is not HardwareDeviceProfile profile) return;
        NotesText.Text = profile.Summary + "\n" + profile.Notes;
    }

    void UpdateVisibility()
    {
        var source = TransportSelector.SelectedItem is HardwareTransportOption option
            ? option.Value
            : nameof(HardwareTransport.DaktronicsRtd);
        SerialPanel.Visibility = source is nameof(HardwareTransport.DaktronicsRtd) or nameof(HardwareTransport.SerialCapture)
            ? Visibility.Visible : Visibility.Collapsed;
        MqttPanel.Visibility = source == nameof(HardwareTransport.SportzcastMqtt)
            ? Visibility.Visible : Visibility.Collapsed;
        WebSocketPanel.Visibility = source == nameof(HardwareTransport.ScorebirdWebSocket)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    void RefreshPorts()
    {
        var current = _draft.SerialPort;
        if (SerialPortSelector.SelectedItem is string selected) current = selected;
        string[] ports;
        try { ports = SerialPort.GetPortNames().OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray(); }
        catch { ports = []; }
        SerialPortSelector.ItemsSource = ports;
        if (!string.IsNullOrWhiteSpace(current) && ports.Contains(current, StringComparer.OrdinalIgnoreCase))
            SerialPortSelector.SelectedItem = ports.First(port => string.Equals(port, current, StringComparison.OrdinalIgnoreCase));
        else if (ports.Length > 0) SerialPortSelector.SelectedIndex = 0;
    }

    void Device_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || DeviceSelector.SelectedItem is not HardwareDeviceProfile profile) return;
        _draft.ApplyProfile(profile);
        LoadFields();
    }

    void Transport_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || TransportSelector.SelectedItem is not HardwareTransportOption option) return;
        _draft.Transport = option.Value;
        UpdateVisibility();
    }

    void RefreshPorts_Click(object sender, RoutedEventArgs e) => RefreshPorts();

    void Commit()
    {
        if (DeviceSelector.SelectedItem is HardwareDeviceProfile profile) _draft.DeviceId = profile.Id;
        if (TransportSelector.SelectedItem is HardwareTransportOption option) _draft.Transport = option.Value;
        _draft.SerialPort = SerialPortSelector.Text.Trim();
        if (int.TryParse(BaudInput.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var baud))
            _draft.BaudRate = Math.Clamp(baud, 300, 921600);
        _draft.AutoConnect = AutoConnectInput.IsChecked == true;
        _draft.MqttHost = MqttHostInput.Text.Trim();
        if (int.TryParse(MqttPortInput.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port))
            _draft.MqttPort = Math.Clamp(port, 1, 65535);
        _draft.MqttTls = MqttTlsInput.IsChecked == true;
        _draft.MqttTopic = MqttTopicInput.Text.Trim();
        _draft.MqttUsername = MqttUserInput.Text.Trim();
        _draft.MqttPassword = MqttPasswordInput.Password;
        _draft.WebSocketUrl = WebSocketUrlInput.Text.Trim();
        _draft.WebSocketToken = WebSocketTokenInput.Password;
        _draft.Outputs = _outputRows.Select(row =>
        {
            var output = new ScoreboardOutput
            {
                Enabled = row.Enabled.IsChecked == true,
                Name = row.Name.Text,
                Port = row.Port.Text,
                BaudRate = int.TryParse(row.Baud.Text.Trim(), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var baud) ? baud : 9600,
                Field = row.Field.SelectedValue as string ?? ScoreboardFields.PlayClock,
                Digits = int.TryParse(row.Digits.Text.Trim(), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var digits) ? digits : 2,
                Prefix = row.Prefix.Text,
                Suffix = row.Suffix.Text,
                LineEnding = row.End.SelectedItem as string ?? "CR"
            };
            output.Normalize();
            return output;
        }).ToList();
        _preferences.Hardware = _draft.Clone();
        PreferencesStore.Save(_preferences);
    }

    void Connect_Click(object sender, RoutedEventArgs e)
    {
        Commit();
        _service.Start(_preferences.Hardware);
        StatusText.Text = "Connecting…";
    }

    void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        _service.Stop();
        StatusText.Text = "Disconnected.";
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        Commit();
        StatusText.Text = "Hardware settings saved.";
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    // ---------- generic scoreboard outputs ----------

    void BuildOutputRows()
    {
        _outputRows.Clear();
        OutputPanel.Children.Clear();
        foreach (var output in _draft.Outputs) AddOutputRow(output.Copy());
    }

    void AddOutput_Click(object sender, RoutedEventArgs e)
    {
        AddOutputRow(new ScoreboardOutput
        {
            Name = _outputRows.Count == 0 ? "Play clock board" : $"Board {_outputRows.Count + 1}",
            Field = _outputRows.Count == 0 ? ScoreboardFields.PlayClock : ScoreboardFields.HomeScore,
            Digits = 2,
            Port = SerialPortSelector.Text.Trim()
        });
    }

    /// <summary>
    /// One board: the switch and the field it shows on the top line, then what the wire needs
    /// underneath. Prefix, suffix and line ending are here because plain boards disagree about them.
    /// </summary>
    void AddOutputRow(ScoreboardOutput output)
    {
        var row = new OutputRow();
        var card = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(7),
            Margin = new Thickness(4, 2, 4, 2)
        };
        card.SetResourceReference(Border.BackgroundProperty, "OperatorSurfaceBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        var body = new StackPanel();

        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Enabled = new CheckBox
        {
            Content = "On", IsChecked = output.Enabled, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0), ToolTip = "Drive this board while the game is live"
        };
        top.Children.Add(row.Enabled);
        row.Field = new ComboBox
        {
            ItemsSource = ScoreboardFields.All, DisplayMemberPath = "Name", SelectedValuePath = "Value",
            SelectedValue = output.Field, MinHeight = 28, Margin = new Thickness(0, 0, 8, 0)
        };
        Grid.SetColumn(row.Field, 1);
        top.Children.Add(row.Field);
        var remove = new Button { Content = "✕", MinWidth = 32, MinHeight = 28, ToolTip = "Remove this board" };
        remove.Click += (_, _) => { _outputRows.Remove(row); OutputPanel.Children.Remove(card); };
        Grid.SetColumn(remove, 2);
        top.Children.Add(remove);
        body.Children.Add(top);

        var fields = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
        row.Name = SmallBox(output.Name, 128);
        fields.Children.Add(Labelled("Name", row.Name));
        row.Port = SmallBox(output.Port, 78);
        fields.Children.Add(Labelled("Port", row.Port));
        row.Baud = SmallBox(output.BaudRate.ToString(CultureInfo.InvariantCulture), 66);
        fields.Children.Add(Labelled("Baud", row.Baud));
        row.Digits = SmallBox(output.Digits.ToString(CultureInfo.InvariantCulture), 46);
        fields.Children.Add(Labelled("Digits", row.Digits));
        row.Prefix = SmallBox(output.Prefix, 52);
        fields.Children.Add(Labelled("Prefix", row.Prefix));
        row.Suffix = SmallBox(output.Suffix, 52);
        fields.Children.Add(Labelled("Suffix", row.Suffix));
        row.End = new ComboBox
        {
            ItemsSource = ScoreboardOutput.LineEndings, SelectedItem = output.LineEnding,
            MinHeight = 26, Width = 78, FontSize = 11
        };
        fields.Children.Add(Labelled("Line end", row.End));
        body.Children.Add(fields);

        var example = new TextBlock
        {
            Text = "Example: digits 2 sends 40, 39, 38 … as text on the change — no polling, no extra traffic.",
            FontSize = 10, Margin = new Thickness(1, 5, 0, 0), Opacity = 0.7, TextWrapping = TextWrapping.Wrap
        };
        example.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        body.Children.Add(example);

        card.Child = body;
        OutputPanel.Children.Add(card);
        _outputRows.Add(row);
    }

    static TextBox SmallBox(string text, double width) => new()
    {
        Text = text, Width = width, MinHeight = 26, Padding = new Thickness(6, 3, 6, 3), FontSize = 11
    };

    static StackPanel Labelled(string label, FrameworkElement control)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        var caption = new TextBlock { Text = label, FontSize = 9, Opacity = 0.7 };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        stack.Children.Add(caption);
        stack.Children.Add(control);
        return stack;
    }

    void ServiceStatus(string message)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => StatusText.Text = message)); return; }
        StatusText.Text = message;
    }

    void ServiceRaw(string message)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => ServiceRaw(message))); return; }
        LogText.AppendText(message + Environment.NewLine);
        if (LogText.Text.Length > 24000) LogText.Text = LogText.Text[^20000..];
        LogText.ScrollToEnd();
    }
}
