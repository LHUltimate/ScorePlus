using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// Stage 2 venue redundancy desk: dual playback machines and automatic channel failover, LED
/// processor and channel health, and the offline content cache. Built in code with the operator
/// theme brushes.
/// </summary>
public sealed class VenueRedundancyWindow : Window
{
    sealed record MachineChoice(string Id, string Name)
    {
        public override string ToString() => Name;
    }

    sealed record ChannelChoice(string Id, string Name)
    {
        public override string ToString() => Name;
    }

    readonly VenueStore _store;
    readonly ScorebugCatalog _catalog;
    readonly string _theme;
    readonly VenueRedundancyRuntime _runtime;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(1000) };

    readonly StackPanel _machineRows = new();
    readonly StackPanel _processorRows = new();
    readonly StackPanel _channelRows = new();
    readonly StackPanel _healthList = new();
    readonly Dictionary<string, TextBlock> _machineHealth = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, TextBlock> _processorHealth = new(StringComparer.OrdinalIgnoreCase);

    readonly ComboBox _primaryPicker = new();
    readonly ComboBox _backupPicker = new();
    readonly CheckBox _autoFailover = new() { Content = "Auto failover to the backup machine" };
    readonly TextBox _failoverAfter = new();
    readonly TextBox _cacheFolder = new();
    readonly TextBlock _cacheInfo = new();
    readonly TextBlock _redundancySummary = new();
    readonly TextBlock _status = new();
    bool _syncing;
    bool _closed;

    public VenueRedundancyWindow(VenueStore store, ScorebugCatalog catalog, string theme = "Dark")
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _theme = theme;
        _runtime = VenueRedundancyRuntime.EnsureStarted(_store, _catalog);
        _store.State.Redundancy ??= new VenueRedundancySettings();
        _store.State.Redundancy.Normalize();

        Title = "ScorePlus — Venue Redundancy";
        Width = 1100;
        Height = 800;
        MinWidth = 900;
        MinHeight = 620;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Segoe UI");
        SetResourceReference(BackgroundProperty, "OperatorPanelBrush");
        SetResourceReference(ForegroundProperty, "OperatorTextBrush");

        Content = BuildRoot();
        ThemeManager.Apply(this, theme);
        RefreshEditors();
        RefreshDynamic();

        _runtime.Status += OnRuntimeStatus;
        _runtime.Changed += OnRuntimeChanged;
        _catalog.Changed += OnCatalogChanged;
        _timer.Tick += (_, _) =>
        {
            _runtime.Tick(DateTimeOffset.Now);
            RefreshDynamic();
        };
        _timer.Start();
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
            _runtime.Status -= OnRuntimeStatus;
            _runtime.Changed -= OnRuntimeChanged;
            _catalog.Changed -= OnCatalogChanged;
        };
    }

    /// <summary>Returns a short summary line for the Control Room card.</summary>
    public static string ControlRoomStatus(VenueStore store, ScorebugCatalog catalog)
    {
        if (store is null || catalog is null) return "redundancy not attached";
        var state = store.State;
        var settings = state.Redundancy ?? new VenueRedundancySettings();
        var summary = VenueRedundancyRules.Summary(state, catalog, DateTimeOffset.Now);
        var health = VenueRedundancyRules.Health(state, catalog, DateTimeOffset.Now,
            VenueRedundancyRuntime.Current?.ProcessorReach, VenueRedundancyRuntime.Current?.ChannelOutputs);
        var offline = health.Count(reading => reading.State == VenueHealthState.Offline);
        var cache = settings.CacheBuiltAt is null ? "cache not built"
            : settings.CacheComplete ? "cache ready" : "cache incomplete";
        return $"{settings.Machines.Count} machines · {settings.Processors.Count} processors · "
            + $"{state.Channels.Count} channels · {summary}"
            + (offline > 0 ? $" · {offline} offline" : "") + $" · {cache}";
    }

    public static void EnsureStarted(VenueStore store, ScorebugCatalog catalog) =>
        VenueRedundancyRuntime.EnsureStarted(store, catalog);

    VenueRedundancySettings Settings => _store.State.Redundancy ??= new VenueRedundancySettings();

    // ---------- layout helpers ----------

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

    static void ThemeBox(TextBox box)
    {
        box.MinHeight = 28;
        box.VerticalContentAlignment = VerticalAlignment.Center;
        box.SetResourceReference(Control.BackgroundProperty, "OperatorInputBrush");
        box.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        box.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
    }

    static void ThemeCombo(ComboBox box)
    {
        box.MinHeight = 28;
        box.VerticalContentAlignment = VerticalAlignment.Center;
        box.SetResourceReference(Control.BackgroundProperty, "OperatorInputBrush");
        box.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        box.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
    }

    static TextBox InputBox(string tooltip, double width = 0)
    {
        var box = new TextBox { ToolTip = tooltip };
        if (width > 0) box.Width = width;
        ThemeBox(box);
        return box;
    }

    static ComboBox ThemedCombo(string tooltip)
    {
        var box = new ComboBox { ToolTip = tooltip };
        ThemeCombo(box);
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

    static void CommitOnEnterOrFocus(TextBox box, Action commit)
    {
        box.LostKeyboardFocus += (_, _) => commit();
        box.KeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Enter) return;
            commit();
            e.Handled = true;
        };
    }

    static bool ParseDouble(string? text, out double value) =>
        double.TryParse((text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    // ---------- root ----------

    UIElement BuildRoot()
    {
        var root = new Grid { Margin = new Thickness(14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 10) };
        var refresh = ActionButton("REFRESH", (_, _) => { _runtime.Tick(DateTimeOffset.Now); RefreshEditors(); RefreshDynamic(); });
        refresh.ToolTip = "Read the machine, processor, channel and cache state again";
        DockPanel.SetDock(refresh, Dock.Right);
        header.Children.Add(refresh);
        var titles = new StackPanel();
        titles.Children.Add(new TextBlock { Text = "VENUE REDUNDANCY", FontSize = 20, FontWeight = FontWeights.Bold });
        titles.Children.Add(Text("Dual playback machines, automatic channel failover, health monitoring for LED processors and channels, and the offline content cache.", 11, muted: true));
        header.Children.Add(titles);
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        _redundancySummary.FontSize = 11;
        _redundancySummary.FontWeight = FontWeights.SemiBold;
        _redundancySummary.TextWrapping = TextWrapping.Wrap;
        _redundancySummary.Margin = new Thickness(0, 0, 0, 8);
        _redundancySummary.SetResourceReference(TextBlock.ForegroundProperty, "Accent");

        var body = new StackPanel();
        body.Children.Add(_redundancySummary);
        body.Children.Add(BuildMachinesSection());
        body.Children.Add(BuildProcessorsSection());
        body.Children.Add(BuildChannelsSection());
        body.Children.Add(BuildCacheSection());
        body.Children.Add(BuildHealthSection());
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
        var footerNote = Text("Stage 2 venue show control · health refreshes automatically", 10, muted: true);
        DockPanel.SetDock(footerNote, Dock.Right);
        footerPanel.Children.Add(footerNote);
        _status.Text = "VENUE REDUNDANCY READY";
        _status.FontSize = 10;
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.TextWrapping = TextWrapping.Wrap;
        _status.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        footerPanel.Children.Add(_status);
        footer.Child = footerPanel;
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);
        return root;
    }

    // ---------- machines ----------

    UIElement BuildMachinesSection()
    {
        var content = new StackPanel();
        content.Children.Add(Caption("PLAYBACK MACHINES"));
        content.Children.Add(_machineRows);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 6) };
        buttons.Children.Add(ActionButton("ADD MACHINE", (_, _) => AddMachine(), primary: true));
        content.Children.Add(buttons);

        var pickRow = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        pickRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        pickRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pickRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        pickRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var primaryLabel = Text("PRIMARY MACHINE", 10, bold: true, muted: true);
        primaryLabel.VerticalAlignment = VerticalAlignment.Center;
        pickRow.Children.Add(primaryLabel);
        ThemeCombo(_primaryPicker);
        _primaryPicker.ToolTip = "The playback machine every channel uses while it is healthy";
        _primaryPicker.Margin = new Thickness(0, 0, 12, 0);
        _primaryPicker.SelectionChanged += (_, _) =>
        {
            if (_syncing) return;
            Settings.PrimaryMachineId = (_primaryPicker.SelectedItem as MachineChoice)?.Id ?? "";
            _store.Save();
            SetStatus("Primary playback machine saved.");
        };
        Grid.SetColumn(_primaryPicker, 1);
        pickRow.Children.Add(_primaryPicker);
        var backupLabel = Text("BACKUP MACHINE", 10, bold: true, muted: true);
        backupLabel.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(backupLabel, 2);
        pickRow.Children.Add(backupLabel);
        ThemeCombo(_backupPicker);
        _backupPicker.ToolTip = "The playback machine that takes over when the primary is offline";
        _backupPicker.SelectionChanged += (_, _) =>
        {
            if (_syncing) return;
            Settings.BackupMachineId = (_backupPicker.SelectedItem as MachineChoice)?.Id ?? "";
            _store.Save();
            SetStatus("Backup playback machine saved.");
        };
        Grid.SetColumn(_backupPicker, 3);
        pickRow.Children.Add(_backupPicker);
        content.Children.Add(pickRow);

        var failRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        _autoFailover.ToolTip = "Move every channel to the backup machine when the primary misses its heartbeat";
        _autoFailover.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        _autoFailover.Click += (_, _) =>
        {
            if (_syncing) return;
            Settings.AutoFailover = _autoFailover.IsChecked == true;
            _store.Save();
            SetStatus(Settings.AutoFailover ? "Auto failover on." : "Auto failover off.");
        };
        failRow.Children.Add(_autoFailover);
        var afterLabel = Text("FAILOVER AFTER (s)", 10, muted: true);
        afterLabel.Margin = new Thickness(18, 0, 6, 0);
        afterLabel.VerticalAlignment = VerticalAlignment.Center;
        failRow.Children.Add(afterLabel);
        _failoverAfter.Width = 62;
        _failoverAfter.ToolTip = "Seconds without a primary heartbeat before the backup takes over";
        ThemeBox(_failoverAfter);
        CommitOnEnterOrFocus(_failoverAfter, () =>
        {
            if (_syncing) return;
            if (ParseDouble(_failoverAfter.Text, out var value))
            {
                Settings.FailoverAfterSeconds = Math.Clamp(value, 1, 300);
                _store.Save();
                _failoverAfter.Text = Settings.FailoverAfterSeconds.ToString("0.#", CultureInfo.InvariantCulture);
                SetStatus($"Failover after {Settings.FailoverAfterSeconds:0.#} s.");
            }
            else _failoverAfter.Text = Settings.FailoverAfterSeconds.ToString("0.#", CultureInfo.InvariantCulture);
        });
        failRow.Children.Add(_failoverAfter);
        content.Children.Add(failRow);

        return Card("PLAYBACK MACHINES & FAILOVER",
            "A machine at localhost is stamped with a heartbeat by this panel. A remote machine only reports healthy when it sends a heartbeat or an external monitor marks it reachable. Auto failover moves channels only when the primary misses its heartbeat for the set time and the backup is healthy.",
            content);
    }

    void AddMachine()
    {
        var settings = Settings;
        var primaryExists = settings.Machines.Any(machine => machine.Role == VenueMachineRole.Primary);
        var machine = new VenuePlaybackMachine
        {
            Name = $"Playback {(char)('A' + Math.Min(25, settings.Machines.Count))}",
            Role = primaryExists ? VenueMachineRole.Backup : VenueMachineRole.Primary,
            Address = "127.0.0.1",
            Enabled = true
        };
        machine.Normalize();
        settings.Machines.Add(machine);
        if (machine.Role == VenueMachineRole.Primary && settings.PrimaryMachineId.Length == 0)
            settings.PrimaryMachineId = machine.Id;
        if (machine.Role == VenueMachineRole.Backup && settings.BackupMachineId.Length == 0)
            settings.BackupMachineId = machine.Id;
        _store.Save();
        RefreshEditors();
        SetStatus($"Machine {machine.Name} added.");
    }

    void RefreshMachineRows()
    {
        _machineRows.Children.Clear();
        _machineHealth.Clear();
        var settings = Settings;
        if (settings.Machines.Count == 0)
        {
            _machineRows.Children.Add(Text("No playback machines yet. Add a primary and a backup to enable failover.", 10, muted: true));
            return;
        }
        foreach (var machine in settings.Machines)
        {
            var target = machine;
            var row = new Border
            {
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(0, 0, 0, 5),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6)
            };
            row.SetResourceReference(Border.BackgroundProperty, "OperatorInputBrush");
            row.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
            var stack = new StackPanel();

            var line = new StackPanel { Orientation = Orientation.Horizontal };
            var name = InputBox("Machine name", 150);
            name.Text = target.Name;
            CommitOnEnterOrFocus(name, () =>
            {
                target.Name = name.Text;
                target.Normalize();
                name.Text = target.Name;
                _store.Save();
            });
            line.Children.Add(FixedLabel("NAME"));
            line.Children.Add(name);

            var role = ThemedCombo("Primary or backup playback machine");
            role.Width = 100;
            role.Margin = new Thickness(8, 0, 0, 0);
            role.ItemsSource = Enum.GetValues<VenueMachineRole>();
            role.SelectedItem = target.Role;
            role.SelectionChanged += (_, _) =>
            {
                if (_syncing || role.SelectedItem is not VenueMachineRole picked) return;
                target.Role = picked;
                _store.Save();
            };
            line.Children.Add(FixedLabel("ROLE", 8));
            line.Children.Add(role);

            var address = InputBox("Machine address or host name", 150);
            address.Margin = new Thickness(8, 0, 0, 0);
            address.Text = target.Address;
            CommitOnEnterOrFocus(address, () =>
            {
                target.Address = address.Text;
                target.Normalize();
                address.Text = target.Address;
                _store.Save();
            });
            line.Children.Add(FixedLabel("ADDRESS", 8));
            line.Children.Add(address);

            var enabled = new CheckBox { Content = "On", IsChecked = target.Enabled, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            enabled.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
            enabled.Click += (_, _) =>
            {
                target.Enabled = enabled.IsChecked == true;
                _store.Save();
            };
            line.Children.Add(enabled);

            line.Children.Add(ActionButton("DELETE", (_, _) =>
            {
                settings.Machines.Remove(target);
                if (string.Equals(settings.PrimaryMachineId, target.Id, StringComparison.OrdinalIgnoreCase)) settings.PrimaryMachineId = "";
                if (string.Equals(settings.BackupMachineId, target.Id, StringComparison.OrdinalIgnoreCase)) settings.BackupMachineId = "";
                foreach (var key in settings.ChannelActiveMachine.Where(pair => string.Equals(pair.Value, target.Id, StringComparison.OrdinalIgnoreCase))
                    .Select(pair => pair.Key).ToList())
                    settings.ChannelActiveMachine.Remove(key);
                _store.Save();
                RefreshEditors();
                SetStatus($"Machine {target.Name} removed.");
            }));
            stack.Children.Add(line);

            var health = Text("", 10, muted: true);
            _machineHealth[target.Id] = health;
            stack.Children.Add(health);
            row.Child = stack;
            _machineRows.Children.Add(row);
        }
    }

    static TextBlock FixedLabel(string text, double left = 0)
    {
        var block = Text(text, 9, bold: true, muted: true);
        block.VerticalAlignment = VerticalAlignment.Center;
        block.Margin = new Thickness(left, 0, 5, 0);
        return block;
    }

    // ---------- processors ----------

    UIElement BuildProcessorsSection()
    {
        var content = new StackPanel();
        content.Children.Add(Caption("LED PROCESSORS"));
        content.Children.Add(_processorRows);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        buttons.Children.Add(ActionButton("ADD PROCESSOR", (_, _) => AddProcessor(), primary: true));
        buttons.Children.Add(ActionButton("CHECK NOW", async (_, _) =>
        {
            await _runtime.ProbeProcessorsAsync();
            RefreshDynamic();
            SetStatus("Processor probe finished.");
        }));
        content.Children.Add(buttons);
        return Card("LED PROCESSORS",
            "Processor addresses are probed with a short TCP connect every few seconds. An empty address shows UNKNOWN; a failed connect shows OFFLINE. Vendor protocols (Brompton Tessera, NovaStar) are labels for the processor kind, not a live vendor API check.",
            content);
    }

    void AddProcessor()
    {
        var settings = Settings;
        var processor = new LedProcessor
        {
            Name = $"LED processor {settings.Processors.Count + 1}",
            Kind = LedProcessorKind.Generic,
            Address = "",
            Port = 80,
            Enabled = true
        };
        processor.Normalize();
        settings.Processors.Add(processor);
        _store.Save();
        RefreshEditors();
        SetStatus($"Processor {processor.Name} added.");
    }

    void RefreshProcessorRows()
    {
        _processorRows.Children.Clear();
        _processorHealth.Clear();
        var settings = Settings;
        if (settings.Processors.Count == 0)
        {
            _processorRows.Children.Add(Text("No LED processors yet. Add one to monitor a Tessera, NovaStar or other processor by address.", 10, muted: true));
            return;
        }
        var channelChoices = new List<ChannelChoice> { new("", "All channels") };
        channelChoices.AddRange(_store.State.Channels.Select(channel => new ChannelChoice(channel.Id, channel.Name)));
        foreach (var processor in settings.Processors)
        {
            var target = processor;
            var row = new Border
            {
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(0, 0, 0, 5),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6)
            };
            row.SetResourceReference(Border.BackgroundProperty, "OperatorInputBrush");
            row.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
            var stack = new StackPanel();

            var line = new StackPanel { Orientation = Orientation.Horizontal };
            var name = InputBox("Processor name", 130);
            name.Text = target.Name;
            CommitOnEnterOrFocus(name, () =>
            {
                target.Name = name.Text;
                target.Normalize();
                name.Text = target.Name;
                _store.Save();
            });
            line.Children.Add(FixedLabel("NAME"));
            line.Children.Add(name);

            var kind = ThemedCombo("Processor kind");
            kind.Width = 130;
            kind.Margin = new Thickness(8, 0, 0, 0);
            kind.ItemsSource = Enum.GetValues<LedProcessorKind>();
            kind.SelectedItem = target.Kind;
            kind.SelectionChanged += (_, _) =>
            {
                if (_syncing || kind.SelectedItem is not LedProcessorKind picked) return;
                target.Kind = picked;
                _store.Save();
            };
            line.Children.Add(FixedLabel("KIND", 8));
            line.Children.Add(kind);

            var address = InputBox("Processor IP address or host name", 120);
            address.Margin = new Thickness(8, 0, 0, 0);
            address.Text = target.Address;
            CommitOnEnterOrFocus(address, () =>
            {
                target.Address = address.Text;
                target.Normalize();
                address.Text = target.Address;
                _store.Save();
            });
            line.Children.Add(FixedLabel("ADDRESS", 8));
            line.Children.Add(address);

            var port = InputBox("TCP port for the health connect", 54);
            port.Margin = new Thickness(8, 0, 0, 0);
            port.Text = target.Port.ToString(CultureInfo.InvariantCulture);
            CommitOnEnterOrFocus(port, () =>
            {
                if (int.TryParse(port.Text.Trim(), out var number))
                {
                    target.Port = Math.Clamp(number, 1, 65535);
                    _store.Save();
                }
                port.Text = target.Port.ToString(CultureInfo.InvariantCulture);
            });
            line.Children.Add(FixedLabel("PORT", 8));
            line.Children.Add(port);

            var channel = ThemedCombo("Venue channel driven by this processor");
            channel.Width = 140;
            channel.Margin = new Thickness(8, 0, 0, 0);
            channel.ItemsSource = channelChoices;
            channel.SelectedItem = channelChoices.FirstOrDefault(choice =>
                string.Equals(choice.Id, target.ChannelId, StringComparison.OrdinalIgnoreCase)) ?? channelChoices[0];
            channel.SelectionChanged += (_, _) =>
            {
                if (_syncing || channel.SelectedItem is not ChannelChoice picked) return;
                target.ChannelId = picked.Id;
                _store.Save();
            };
            line.Children.Add(FixedLabel("CHANNEL", 8));
            line.Children.Add(channel);

            var enabled = new CheckBox { Content = "On", IsChecked = target.Enabled, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            enabled.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
            enabled.Click += (_, _) =>
            {
                target.Enabled = enabled.IsChecked == true;
                _store.Save();
            };
            line.Children.Add(enabled);

            line.Children.Add(ActionButton("DELETE", (_, _) =>
            {
                settings.Processors.Remove(target);
                _store.Save();
                RefreshEditors();
                SetStatus($"Processor {target.Name} removed.");
            }));
            stack.Children.Add(line);

            var health = Text("", 10, muted: true);
            _processorHealth[target.Id] = health;
            stack.Children.Add(health);
            row.Child = stack;
            _processorRows.Children.Add(row);
        }
    }

    // ---------- channels ----------

    UIElement BuildChannelsSection()
    {
        var content = new StackPanel();
        content.Children.Add(Caption("CHANNEL OUTPUTS"));
        content.Children.Add(_channelRows);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        buttons.Children.Add(ActionButton("RUN FAILOVER NOW", (_, _) =>
        {
            var switched = VenueRedundancyRules.ApplyFailover(_store.State, DateTimeOffset.Now, out var message);
            if (switched > 0) _store.Save();
            SetStatus(message);
            RefreshDynamic();
        }, primary: true));
        content.Children.Add(buttons);
        return Card("CHANNEL OUTPUTS",
            "Each venue channel follows its assigned playback machine. RUN FAILOVER NOW applies the same rules as auto failover immediately.",
            content);
    }

    void RefreshChannelRows()
    {
        _channelRows.Children.Clear();
        var now = DateTimeOffset.Now;
        var channels = _store.State.Channels;
        if (channels.Count == 0)
        {
            _channelRows.Children.Add(Text("No venue channels are configured yet.", 10, muted: true));
            return;
        }
        var settings = Settings;
        var outputs = _runtime.ChannelOutputs;
        foreach (var channel in channels)
        {
            var machine = VenueRedundancyRules.ResolveMachine(settings, channel.Id, now, out var reason);
            var activeId = settings.ChannelActiveMachine.TryGetValue(channel.Id, out var stored) ? stored : machine?.Id ?? "";
            var activeName = settings.Machines.FirstOrDefault(item =>
                string.Equals(item.Id, activeId, StringComparison.OrdinalIgnoreCase))?.Name
                ?? (activeId.Length > 0 ? activeId : "none");
            DateTimeOffset? last = outputs.TryGetValue(channel.Id, out var at) ? at : null;
            var health = VenueRedundancyRules.EvaluateChannel(channel, _catalog, now, last);
            var line = Text($"{channel.Name} · machine {activeName} · {reason} · {health.Line}", 10);
            _channelRows.Children.Add(line);
        }
    }

    // ---------- offline cache ----------

    UIElement BuildCacheSection()
    {
        var content = new StackPanel();
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        row.Children.Add(FixedLabel("CACHE FOLDER"));
        _cacheFolder.Width = 460;
        _cacheFolder.ToolTip = "Folder that holds the cached show document and media. Empty uses the default ScorePlus offline-cache folder.";
        ThemeBox(_cacheFolder);
        CommitOnEnterOrFocus(_cacheFolder, () =>
        {
            Settings.OfflineCacheFolder = _cacheFolder.Text.Trim();
            _store.Save();
        });
        row.Children.Add(_cacheFolder);
        row.Children.Add(ActionButton("BUILD CACHE", (_, _) => BuildCache(), primary: true));
        row.Children.Add(ActionButton("VERIFY CACHE", (_, _) => VerifyCache()));
        content.Children.Add(row);
        _cacheInfo.FontSize = 10;
        _cacheInfo.TextWrapping = TextWrapping.Wrap;
        _cacheInfo.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        content.Children.Add(_cacheInfo);
        return Card("OFFLINE CONTENT CACHE",
            "BUILD CACHE writes the show document and copies every media file named by the venue playlists into the cache folder, so a playback machine can run the show with the network down.",
            content);
    }

    void BuildCache()
    {
        var settings = Settings;
        var folder = VenueOfflineCacheRules.ResolveFolder(_cacheFolder.Text);
        var mediaPaths = _store.State.Playlists
            .SelectMany(playlist => playlist.Items ?? [])
            .Select(item => (item.MediaPath ?? "").Trim())
            .Where(path => path.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        try
        {
            var manifest = VenueOfflineCacheRules.Build(_catalog, folder, mediaPaths, DateTimeOffset.Now, copyMedia: true);
            settings.OfflineCacheFolder = folder;
            settings.CacheBuiltAt = manifest.BuiltAt;
            settings.CacheLayoutCount = manifest.LayoutCount;
            settings.CacheMediaCount = manifest.MediaCount;
            settings.CacheComplete = manifest.Complete;
            _store.Save();
            RefreshCacheInfo(manifest);
            SetStatus(manifest.Complete
                ? $"Offline cache built · {manifest.LayoutCount} layouts · {manifest.MediaCount} media"
                : "Offline cache built but incomplete · check missing files");
        }
        catch (Exception error)
        {
            SetStatus("Offline cache failed · " + error.Message);
        }
    }

    void VerifyCache()
    {
        var settings = Settings;
        var folder = VenueOfflineCacheRules.ResolveFolder(_cacheFolder.Text);
        var manifest = VenueOfflineCacheRules.Verify(folder);
        settings.CacheComplete = manifest.Complete;
        if (manifest.BuiltAt != default) settings.CacheBuiltAt = manifest.BuiltAt;
        _store.Save();
        RefreshCacheInfo(manifest);
        SetStatus(manifest.Complete ? "Offline cache verified · every file is present."
            : "Offline cache incomplete · " + manifest.Files.Count(file => !file.Present) + " missing file(s)");
    }

    void RefreshCacheInfo(OfflineCacheManifest? manifest = null)
    {
        var settings = Settings;
        if (manifest is null)
        {
            if (settings.CacheBuiltAt is null)
            {
                _cacheInfo.Text = "Cache not built yet. Folder: " + VenueOfflineCacheRules.ResolveFolder(settings.OfflineCacheFolder);
                return;
            }
            _cacheInfo.Text = $"Built {settings.CacheBuiltAt:yyyy-MM-dd HH:mm:ss} · {settings.CacheLayoutCount} layouts · "
                + $"{settings.CacheMediaCount} media · folder {VenueOfflineCacheRules.ResolveFolder(settings.OfflineCacheFolder)} · "
                + (settings.CacheComplete ? "complete" : "INCOMPLETE");
            return;
        }
        var lines = new List<string>
        {
            $"Folder: {manifest.Folder}",
            manifest.BuiltAt == default
                ? "No cache manifest found in this folder."
                : $"Built {manifest.BuiltAt:yyyy-MM-dd HH:mm:ss} · {manifest.LayoutCount} layouts · {manifest.MediaCount} media · {(manifest.Complete ? "complete" : "INCOMPLETE")}"
        };
        var missing = manifest.Files.Where(file => !file.Present).Take(6).ToList();
        if (missing.Count > 0) lines.Add("Missing: " + string.Join("; ", missing.Select(file => file.Path)));
        _cacheInfo.Text = string.Join(Environment.NewLine, lines);
    }

    // ---------- health ----------

    UIElement BuildHealthSection()
    {
        var content = new StackPanel();
        content.Children.Add(_healthList);
        return Card("HEALTH MONITOR", "Machines, LED processors and venue channels in one list.", content);
    }

    // ---------- refresh ----------

    void RefreshEditors()
    {
        if (_closed) return;
        _syncing = true;
        try
        {
            var settings = Settings;
            RefreshMachineRows();
            RefreshProcessorRows();
            var choices = new List<MachineChoice> { new("", "Auto") };
            choices.AddRange(settings.Machines.Select(machine => new MachineChoice(machine.Id, machine.Name)));
            _primaryPicker.ItemsSource = choices.ToList();
            _primaryPicker.SelectedItem = choices.FirstOrDefault(choice =>
                string.Equals(choice.Id, settings.PrimaryMachineId, StringComparison.OrdinalIgnoreCase)) ?? choices[0];
            _backupPicker.ItemsSource = choices.ToList();
            _backupPicker.SelectedItem = choices.FirstOrDefault(choice =>
                string.Equals(choice.Id, settings.BackupMachineId, StringComparison.OrdinalIgnoreCase)) ?? choices[0];
            _autoFailover.IsChecked = settings.AutoFailover;
            _failoverAfter.Text = settings.FailoverAfterSeconds.ToString("0.#", CultureInfo.InvariantCulture);
            _cacheFolder.Text = settings.OfflineCacheFolder;
        }
        finally { _syncing = false; }
        RefreshCacheInfo();
    }

    void RefreshDynamic()
    {
        if (_closed) return;
        var now = DateTimeOffset.Now;
        var settings = Settings;
        var readings = VenueRedundancyRules.Health(_store.State, _catalog, now, _runtime.ProcessorReach, _runtime.ChannelOutputs);
        _redundancySummary.Text = "HEALTH · " + VenueRedundancyRules.Summary(_store.State, _catalog, now);
        foreach (var machine in settings.Machines)
        {
            if (!_machineHealth.TryGetValue(machine.Id, out var block)) continue;
            block.Text = VenueRedundancyRules.EvaluateMachine(machine, now).Line;
        }
        var reach = _runtime.ProcessorReach;
        foreach (var processor in settings.Processors)
        {
            if (!_processorHealth.TryGetValue(processor.Id, out var block)) continue;
            bool? reachable = reach.TryGetValue(processor.Id, out var value) ? value : null;
            block.Text = VenueRedundancyRules.EvaluateProcessor(processor, now, reachable: reachable).Line;
        }
        RefreshChannelRows();
        _healthList.Children.Clear();
        if (readings.Count == 0)
            _healthList.Children.Add(Text("No machines, processors or channels to monitor yet.", 10, muted: true));
        else
            foreach (var reading in readings)
                _healthList.Children.Add(Text($"{(reading.Kind.Length > 0 ? reading.Kind.ToUpperInvariant() + " · " : "")}{reading.Line}", 10));
    }

    void OnRuntimeChanged()
    {
        if (_closed) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(RefreshDynamic)); return; }
        RefreshDynamic();
    }

    void OnCatalogChanged()
    {
        if (_closed) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => { RefreshEditors(); RefreshDynamic(); })); return; }
        RefreshEditors();
        RefreshDynamic();
    }

    void OnRuntimeStatus(string message)
    {
        if (_closed) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => SetStatus(message))); return; }
        SetStatus(message);
    }

    void SetStatus(string message)
    {
        if (_closed) return;
        _status.Text = "VENUE REDUNDANCY · " + message;
    }
}
