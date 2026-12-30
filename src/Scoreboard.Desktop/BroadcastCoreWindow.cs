using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// Stage 1 Broadcast Core desk: the venue reference clock and genlock state, timecode drift
/// alarms, latency budgets for every output path, redundant recording status and the replay
/// controller profile with mapping validation. Built in code with the operator theme brushes.
/// </summary>
public sealed class BroadcastCoreWindow : Window
{
    static readonly string[] GenlockSources =
    [
        "System clock", "Venue timecode", "GPS / PTP reference", "Genlock / black burst"
    ];

    static readonly BroadcastLatencyPath[] LatencyPaths =
    [
        BroadcastLatencyPath.CameraToReplay,
        BroadcastLatencyPath.ReplayToPgm,
        BroadcastLatencyPath.PgmToStream,
        BroadcastLatencyPath.PgmToVideoboard
    ];

    readonly ScorebugCatalog _catalog;
    readonly GameEngine _engine;
    readonly VenueEngine _venue;
    readonly MediaSession? _session;
    readonly string _theme;
    // The full refresh rebuilds the clock, latency, redundant and controller lists; the timecode
    // itself ticks on a separate fast timer so the readout stays smooth instead of lagging
    // behind the venue clock between full refreshes.
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    readonly DispatcherTimer _timecodeTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };

    readonly TextBlock _timecodeText = new();
    readonly TextBlock _timecodeSourceText = new();
    readonly ComboBox _genlockSource = new() { IsEditable = true };
    readonly TextBox _warnMs = new();
    readonly TextBox _alarmMs = new();
    readonly TextBlock _genlockSummary = new();
    readonly TextBlock _frameClockText = new();
    readonly StackPanel _clockList = new();
    readonly StackPanel _alarmList = new();

    readonly TextBox _budgetCameraReplay = new();
    readonly TextBox _budgetReplayPgm = new();
    readonly TextBox _budgetPgmStream = new();
    readonly TextBox _budgetPgmBoard = new();
    readonly TextBlock _latencySummary = new();
    readonly TextBlock[] _latencyLines = [new(), new(), new(), new()];

    readonly StackPanel _redundantList = new();

    readonly ComboBox _profilePicker = new();

    /// <summary>The custom ComboBox template prints the selected item directly, so wrap each
    /// ReplayControllerProfile in an item whose ToString is the readable profile name.</summary>
    sealed record ProfileChoice(ReplayControllerProfile Profile)
    {
        public override string ToString() => string.IsNullOrWhiteSpace(Profile.Name) ? Profile.Id : Profile.Name;
    }
    readonly TextBlock _profileNotes = new();
    readonly TextBlock _mappingText = new();
    readonly TextBlock _deviceSummary = new();
    readonly TextBlock _validationText = new();

    readonly TextBlock _status = new();
    bool _syncing;
    bool _closed;

    public BroadcastCoreWindow(ScorebugCatalog catalog, GameEngine engine, VenueEngine venue,
        MediaSession? session, string theme = "Dark")
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _venue = venue ?? throw new ArgumentNullException(nameof(venue));
        _session = session;
        _theme = theme;

        Title = "ScorePlus — Broadcast Core";
        Width = 1080;
        Height = 780;
        MinWidth = 880;
        MinHeight = 620;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Segoe UI");
        SetResourceReference(BackgroundProperty, "OperatorPanelBrush");
        SetResourceReference(ForegroundProperty, "OperatorTextBrush");

        Content = BuildRoot();
        ThemeManager.Apply(this, theme);
        LoadSettingsFields();
        RefreshAll();

        _catalog.Changed += OnCatalogueChanged;
        _engine.Changed += OnCatalogueChanged;
        _venue.Changed += OnCatalogueChanged;
        CameraFeed.AnyHealthChanged += OnCameraHealth;
        ReplayControllerInput.Shared.StatusChanged += OnControllerStatus;
        _timer.Tick += (_, _) => RefreshAll();
        _timer.Start();
        _timecodeTimer.Tick += (_, _) => RefreshTimecode();
        _timecodeTimer.Start();
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
            _timecodeTimer.Stop();
            _catalog.Changed -= OnCatalogueChanged;
            _engine.Changed -= OnCatalogueChanged;
            _venue.Changed -= OnCatalogueChanged;
            CameraFeed.AnyHealthChanged -= OnCameraHealth;
            ReplayControllerInput.Shared.StatusChanged -= OnControllerStatus;
        };
    }

    // ---------- layout ----------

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

    UIElement BuildRoot()
    {
        var root = new Grid { Margin = new Thickness(14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 10) };
        var refresh = ActionButton("REFRESH", (_, _) => RefreshAll(), primary: false);
        refresh.ToolTip = "Read the camera, clock, output and replay controller state again";
        DockPanel.SetDock(refresh, Dock.Right);
        header.Children.Add(refresh);
        var titles = new StackPanel();
        titles.Children.Add(new TextBlock { Text = "BROADCAST CORE", FontSize = 20, FontWeight = FontWeights.Bold });
        titles.Children.Add(Text("Reference clock and genlock, timecode drift alarms, latency budgets for every output path, redundant recording paths and replay controller mappings.", 11, muted: true));
        header.Children.Add(titles);
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        var body = new StackPanel();
        body.Children.Add(BuildClockSection());
        body.Children.Add(BuildLatencySection());
        body.Children.Add(BuildRedundantSection());
        body.Children.Add(BuildControllerSection());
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
        var footerNote = Text("Stage 1 broadcast core · values refresh automatically", 10, muted: true);
        footerNote.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        DockPanel.SetDock(footerNote, Dock.Right);
        footerPanel.Children.Add(footerNote);
        _status.Text = "BROADCAST CORE READY";
        _status.FontSize = 10;
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        footerPanel.Children.Add(_status);
        footer.Child = footerPanel;
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);
        return root;
    }

    UIElement BuildClockSection()
    {
        var content = new StackPanel();

        var clockBox = new Border
        {
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 8),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6)
        };
        clockBox.SetResourceReference(Border.BackgroundProperty, "OperatorInputBrush");
        clockBox.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        var clockStack = new StackPanel();
        clockStack.Children.Add(Caption("VENUE TIMECODE NOW"));
        _timecodeText.FontFamily = new FontFamily("Consolas");
        _timecodeText.FontSize = 20;
        _timecodeText.FontWeight = FontWeights.Bold;
        _timecodeText.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        clockStack.Children.Add(_timecodeText);
        _timecodeSourceText.FontSize = 11;
        _timecodeSourceText.TextWrapping = TextWrapping.Wrap;
        _timecodeSourceText.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        clockStack.Children.Add(_timecodeSourceText);
        clockBox.Child = clockStack;
        content.Children.Add(clockBox);

        var sourceRow = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        sourceRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        sourceRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sourceRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var sourceLabel = Text("GENLOCK SOURCE", 10, bold: true, muted: true);
        sourceLabel.VerticalAlignment = VerticalAlignment.Center;
        sourceRow.Children.Add(sourceLabel);
        _genlockSource.ItemsSource = GenlockSources;
        _genlockSource.ToolTip = "The reference used to align cameras, replay and outputs";
        _genlockSource.SetResourceReference(Control.BackgroundProperty, "OperatorInputBrush");
        _genlockSource.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        _genlockSource.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
        Grid.SetColumn(_genlockSource, 1);
        sourceRow.Children.Add(_genlockSource);
        var applySource = ActionButton("APPLY", ApplyGenlock_Click, primary: true);
        applySource.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(applySource, 2);
        sourceRow.Children.Add(applySource);
        content.Children.Add(sourceRow);

        var driftRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        driftRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        driftRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        driftRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var driftLabel = Text("DRIFT ALARM THRESHOLDS", 10, bold: true, muted: true);
        driftLabel.VerticalAlignment = VerticalAlignment.Center;
        driftRow.Children.Add(driftLabel);
        var driftFields = new StackPanel { Orientation = Orientation.Horizontal };
        driftFields.Children.Add(Text("WARN ms", 10, muted: true));
        _warnMs.Width = 62;
        _warnMs.Margin = new Thickness(6, 0, 12, 0);
        _warnMs.ToolTip = "Camera clock drift that raises a genlock warning, in milliseconds";
        ThemeBox(_warnMs);
        driftFields.Children.Add(_warnMs);
        driftFields.Children.Add(Text("ALARM ms", 10, muted: true));
        _alarmMs.Width = 62;
        _alarmMs.Margin = new Thickness(6, 0, 0, 0);
        _alarmMs.ToolTip = "Camera clock drift that raises a genlock alarm, in milliseconds";
        ThemeBox(_alarmMs);
        driftFields.Children.Add(_alarmMs);
        Grid.SetColumn(driftFields, 1);
        driftRow.Children.Add(driftFields);
        var applyDrift = ActionButton("APPLY", ApplyGenlock_Click, primary: true);
        applyDrift.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(applyDrift, 2);
        driftRow.Children.Add(applyDrift);
        content.Children.Add(driftRow);

        _genlockSummary.FontSize = 11;
        _genlockSummary.FontWeight = FontWeights.SemiBold;
        _genlockSummary.TextWrapping = TextWrapping.Wrap;
        _genlockSummary.Margin = new Thickness(0, 4, 0, 6);
        _genlockSummary.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        content.Children.Add(_genlockSummary);

        _frameClockText.FontSize = 10;
        _frameClockText.TextWrapping = TextWrapping.Wrap;
        _frameClockText.Margin = new Thickness(0, 0, 0, 6);
        _frameClockText.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        content.Children.Add(_frameClockText);

        var columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var clockColumn = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
        clockColumn.Children.Add(Caption("CAMERA CLOCKS"));
        clockColumn.Children.Add(_clockList);
        Grid.SetColumn(clockColumn, 0);
        columns.Children.Add(clockColumn);
        var alarmColumn = new StackPanel();
        alarmColumn.Children.Add(Caption("DRIFT ALARMS"));
        alarmColumn.Children.Add(_alarmList);
        Grid.SetColumn(alarmColumn, 1);
        columns.Children.Add(alarmColumn);
        content.Children.Add(columns);

        return Card("REFERENCE CLOCK & GENLOCK",
            "The venue clock every camera, replay and output follows. Drift compares each camera's newest frame against the newest camera frame plus the camera's capture clock offset.", content);
    }

    static void ThemeBox(TextBox box)
    {
        box.MinHeight = 28;
        box.VerticalContentAlignment = VerticalAlignment.Center;
        box.SetResourceReference(Control.BackgroundProperty, "OperatorInputBrush");
        box.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        box.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
    }

    UIElement BuildLatencySection()
    {
        var content = new StackPanel();

        var budgetRow = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        var labels = new[] { "Camera → replay", "Replay → PGM", "PGM → stream", "PGM → videoboard" };
        var boxes = new[] { _budgetCameraReplay, _budgetReplayPgm, _budgetPgmStream, _budgetPgmBoard };
        var fields = new StackPanel { Orientation = Orientation.Horizontal };
        for (var i = 0; i < labels.Length; i++)
        {
            var block = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            block.Children.Add(Text(labels[i] + " · ms", 10, muted: true));
            boxes[i].Width = 74;
            boxes[i].MinHeight = 28;
            boxes[i].ToolTip = $"Target latency budget for {labels[i]}, in milliseconds";
            ThemeBox(boxes[i]);
            block.Children.Add(boxes[i]);
            fields.Children.Add(block);
        }
        budgetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        budgetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(fields, 0);
        budgetRow.Children.Add(fields);
        var apply = ActionButton("APPLY BUDGETS", ApplyBudgets_Click, primary: true);
        apply.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumn(apply, 1);
        budgetRow.Children.Add(apply);
        content.Children.Add(budgetRow);

        var note = Text("Measured values come from live capture age and the last graphics frame render time. A path with no sensor reading shows NOT MEASURED instead of a guessed number.", 10, muted: true);
        note.Margin = new Thickness(0, 0, 0, 4);
        content.Children.Add(note);

        _latencySummary.FontSize = 11;
        _latencySummary.FontWeight = FontWeights.SemiBold;
        _latencySummary.TextWrapping = TextWrapping.Wrap;
        _latencySummary.Margin = new Thickness(0, 4, 0, 4);
        _latencySummary.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        content.Children.Add(_latencySummary);

        for (var i = 0; i < _latencyLines.Length; i++)
        {
            _latencyLines[i].FontSize = 11;
            _latencyLines[i].FontFamily = new FontFamily("Consolas");
            _latencyLines[i].TextWrapping = TextWrapping.Wrap;
            _latencyLines[i].Margin = new Thickness(0, 2, 0, 2);
            _latencyLines[i].SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
            content.Children.Add(_latencyLines[i]);
        }

        return Card("LATENCY BUDGET",
            "Reference latency target for each output path, with the live measurement when the path reports one. PGM → videoboard needs an active venue channel or program output, and graphics-frame readings are marked as render proxies.", content);
    }

    UIElement BuildRedundantSection()
    {
        var content = new StackPanel();
        var hint = Text("Each camera records its rolling ring to the primary clips folder. Turn on mirror recording in Camera Settings to write a second copy at the same time.", 10, muted: true);
        hint.Margin = new Thickness(0, 0, 0, 4);
        content.Children.Add(hint);
        content.Children.Add(_redundantList);
        return Card("REDUNDANT RECORDING PATHS",
            "Primary and backup recording status for every capture camera.", content);
    }

    UIElement BuildControllerSection()
    {
        var content = new StackPanel();
        var profileRow = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        profileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        profileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var label = Text("REPLAY CONTROLLER PROFILE", 10, bold: true, muted: true);
        label.VerticalAlignment = VerticalAlignment.Center;
        profileRow.Children.Add(label);
        _profilePicker.MinHeight = 28;
        _profilePicker.ToolTip = "Button layout used by USB replay controllers";
        _profilePicker.SetResourceReference(Control.BackgroundProperty, "OperatorInputBrush");
        _profilePicker.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        _profilePicker.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
        _profilePicker.ItemsSource = ReplayControllerInput.Shared.Profiles
            .Select(profile => new ProfileChoice(profile))
            .ToList();
        _profilePicker.SelectionChanged += Profile_SelectionChanged;
        Grid.SetColumn(_profilePicker, 1);
        profileRow.Children.Add(_profilePicker);
        content.Children.Add(profileRow);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 4) };
        buttons.Children.Add(ActionButton("VALIDATE MAPPING", (_, _) => ValidateMapping(), primary: true));
        content.Children.Add(buttons);

        _profileNotes.FontSize = 10;
        _profileNotes.TextWrapping = TextWrapping.Wrap;
        _profileNotes.Margin = new Thickness(0, 2, 0, 2);
        _profileNotes.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        content.Children.Add(_profileNotes);

        _deviceSummary.FontSize = 11;
        _deviceSummary.TextWrapping = TextWrapping.Wrap;
        _deviceSummary.Margin = new Thickness(0, 2, 0, 4);
        _deviceSummary.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        content.Children.Add(_deviceSummary);

        content.Children.Add(Caption("BUTTON MAPPING"));
        _mappingText.FontSize = 10;
        _mappingText.FontFamily = new FontFamily("Consolas");
        _mappingText.TextWrapping = TextWrapping.Wrap;
        _mappingText.Margin = new Thickness(0, 0, 0, 4);
        _mappingText.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        content.Children.Add(_mappingText);

        content.Children.Add(Caption("MAPPING VALIDATION"));
        _validationText.FontSize = 10;
        _validationText.TextWrapping = TextWrapping.Wrap;
        _validationText.Margin = new Thickness(0, 0, 0, 2);
        _validationText.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        content.Children.Add(_validationText);

        return Card("REPLAY CONTROLLERS",
            "Vendor replay-controller button mappings for USB gamepads, joysticks and button boxes, with required-action and connected-device validation.", content);
    }

    // ---------- settings fields ----------

    void LoadSettingsFields()
    {
        var settings = _venue.State.Broadcast;
        _syncing = true;
        try
        {
            _genlockSource.Text = string.IsNullOrWhiteSpace(settings.GenlockSource) ? "System clock" : settings.GenlockSource;
            _warnMs.Text = settings.DriftWarnMs.ToString("0.#", CultureInfo.InvariantCulture);
            _alarmMs.Text = settings.DriftAlarmMs.ToString("0.#", CultureInfo.InvariantCulture);
            _budgetCameraReplay.Text = settings.LatencyBudgetCameraToReplayMs.ToString("0", CultureInfo.InvariantCulture);
            _budgetReplayPgm.Text = settings.LatencyBudgetReplayToPgmMs.ToString("0", CultureInfo.InvariantCulture);
            _budgetPgmStream.Text = settings.LatencyBudgetPgmToStreamMs.ToString("0", CultureInfo.InvariantCulture);
            _budgetPgmBoard.Text = settings.LatencyBudgetPgmToVideoboardMs.ToString("0", CultureInfo.InvariantCulture);
        }
        finally { _syncing = false; }
    }

    void ApplyGenlock_Click(object sender, RoutedEventArgs e)
    {
        var settings = _venue.State.Broadcast;
        var source = (_genlockSource.Text ?? "").Trim();
        if (source.Length == 0) source = "System clock";
        if (!TryParseNumber(_warnMs.Text, out var warn) || warn < 0 || warn > 5000)
        {
            SetStatus("GENLOCK · WARN ms must be a number from 0 to 5000");
            return;
        }
        if (!TryParseNumber(_alarmMs.Text, out var alarm) || alarm < 0 || alarm > 10000)
        {
            SetStatus("GENLOCK · ALARM ms must be a number from 0 to 10000");
            return;
        }
        if (alarm < warn)
        {
            SetStatus("GENLOCK · the alarm threshold must be at least the warning threshold");
            return;
        }
        settings.GenlockSource = source.Length > 80 ? source[..80] : source;
        settings.DriftWarnMs = warn;
        settings.DriftAlarmMs = alarm;
        settings.Normalize();
        try { _venue.Store.Save(); } catch { }
        LoadSettingsFields();
        RefreshAll();
        SetStatus($"GENLOCK · saved · source {settings.GenlockSource} · warn {settings.DriftWarnMs:0.#} ms · alarm {settings.DriftAlarmMs:0.#} ms");
    }

    void ApplyBudgets_Click(object sender, RoutedEventArgs e)
    {
        if (!TryParseNumber(_budgetCameraReplay.Text, out var cameraReplay) || cameraReplay < 1 || cameraReplay > 60000
            || !TryParseNumber(_budgetReplayPgm.Text, out var replayPgm) || replayPgm < 1 || replayPgm > 60000
            || !TryParseNumber(_budgetPgmStream.Text, out var pgmStream) || pgmStream < 1 || pgmStream > 60000
            || !TryParseNumber(_budgetPgmBoard.Text, out var pgmBoard) || pgmBoard < 1 || pgmBoard > 60000)
        {
            SetStatus("LATENCY · every budget must be a number from 1 to 60000 ms");
            return;
        }
        var settings = _venue.State.Broadcast;
        settings.LatencyBudgetCameraToReplayMs = cameraReplay;
        settings.LatencyBudgetReplayToPgmMs = replayPgm;
        settings.LatencyBudgetPgmToStreamMs = pgmStream;
        settings.LatencyBudgetPgmToVideoboardMs = pgmBoard;
        settings.Normalize();
        try { _venue.Store.Save(); } catch { }
        LoadSettingsFields();
        RefreshAll();
        SetStatus($"LATENCY · budgets saved · camera→replay {cameraReplay:0} ms · replay→PGM {replayPgm:0} ms · PGM→stream {pgmStream:0} ms · PGM→board {pgmBoard:0} ms");
    }

    static bool TryParseNumber(string? text, out double value)
    {
        var clean = (text ?? "").Trim();
        if (double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            || double.TryParse(clean, NumberStyles.Float, CultureInfo.CurrentCulture, out value))
            return double.IsFinite(value);
        value = 0;
        return false;
    }

    // ---------- refresh ----------

    void OnCatalogueChanged()
    {
        if (_closed) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(RefreshAll)); return; }
        RefreshAll();
    }

    void OnCameraHealth(CameraHealth health)
    {
        if (_closed) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(RefreshAll)); return; }
        RefreshAll();
    }

    void OnControllerStatus(string summary)
    {
        if (_closed) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(RefreshAll)); return; }
        RefreshAll();
    }

    void RefreshAll()
    {
        if (_closed) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(RefreshAll)); return; }
        try
        {
            RefreshClock();
            RefreshLatency();
            RefreshRedundant();
            RefreshController();
        }
        catch (Exception ex)
        {
            SetStatus("BROADCAST CORE · refresh failed · " + ex.Message);
        }
    }

    /// <summary>Fast, lightweight timecode tick: only the readout text changes here.</summary>
    void RefreshTimecode()
    {
        if (_closed) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(RefreshTimecode)); return; }
        try
        {
            var runtime = VenueControlRuntime.Current;
            var label = runtime is not null
                ? runtime.TimecodeAt()
                : VenueTimecode.LabelAt(_venue.State.Timecode, null, DateTimeOffset.Now);
            _timecodeText.Text = BroadcastTimecode(label);
        }
        catch
        {
            _timecodeText.Text = "--:--:--:--";
        }
    }

    /// <summary>
    /// Broadcast Core shows the venue timecode without the extra leading zero on a three-digit
    /// frame field: 00:00:00:005 becomes 00:00:00:05, while frames 100..239 keep three digits and
    /// the normal two-digit field stays as HH:MM:SS:FF. The core VenueTimecode.Format rules stay
    /// intact for recording and replay timecode.
    /// </summary>
    static string BroadcastTimecode(string label)
    {
        if (string.IsNullOrEmpty(label)) return label;
        var text = label;
        var suffix = "";
        if (text.EndsWith(" AM", StringComparison.Ordinal) || text.EndsWith(" PM", StringComparison.Ordinal))
        {
            suffix = text[^3..];
            text = text[..^3];
        }
        var colon = text.LastIndexOf(':');
        if (colon >= 0 && text.Length - colon - 1 == 3 && text[colon + 1] == '0')
            text = text[..(colon + 1)] + text[(colon + 2)..];
        return text + suffix;
    }

    void RefreshClock()
    {
        RefreshTimecode();
        var settings = _venue.State.Broadcast;
        var timecode = _venue.State.Timecode;
        var runtime = VenueControlRuntime.Current;
        var source = !timecode.Enabled
            ? "Timecode off"
            : timecode.WallClock ? "Wall clock"
            : timecode.Source switch { TimecodeSource.Mtc => "MTC", TimecodeSource.Ltc => "LTC", _ => "None" };
        if (!string.IsNullOrWhiteSpace(timecode.LastSource)) source += " · " + timecode.LastSource;
        source += $" · {timecode.Fps:0.##} fps";
        if (runtime is not null)
        {
            source += runtime.Timecode.Running
                ? $" · chase {(runtime.Timecode.Drift == TimeSpan.Zero ? "locked" : $"drift {runtime.Timecode.Drift.TotalMilliseconds:+0.#;-0.#;0} ms")}"
                : " · clock stopped";
        }
        _timecodeSourceText.Text = $"Source {source} · genlock reference {settings.GenlockSource}";

        var readings = BroadcastClockRules.Evaluate(
            ClockInputs(_session), settings.DriftWarnMs, settings.DriftAlarmMs, DateTimeOffset.Now);
        _genlockSummary.Text = readings.Count == 0
            ? "No cameras configured yet. Open Camera Settings from a camera to set its capture clock offset and mirror recording."
            : $"{BroadcastClockRules.Summary(readings)} · worst {BroadcastClockRules.Worst(readings)}";
        var enabledChannels = _venue.State.Channels.Count(channel => channel.Enabled);
        var outputPaths = settings.Destinations.Count(destination => destination.Enabled);
        var syncGroups = _venue.State.SyncGroups.Count(group => group.Enabled);
        _frameClockText.Text = $"Frame clock distribution · reference {settings.GenlockSource} · "
            + $"{outputPaths} output path{(outputPaths == 1 ? "" : "s")} · "
            + $"{enabledChannels} venue channel{(enabledChannels == 1 ? "" : "s")} · "
            + $"{syncGroups} sync group{(syncGroups == 1 ? "" : "s")}"
            + (outputPaths + enabledChannels == 0 ? " · no active outputs" : " · follows venue reference")
            + " · software reference only, no hardware pulse output";

        _clockList.Children.Clear();
        if (readings.Count == 0)
            _clockList.Children.Add(Text("No cameras are reporting frames.", 10, muted: true));
        foreach (var reading in readings)
        {
            var line = Text(reading.Line, 10);
            if (reading.State == GenlockState.Locked)
                line.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            else if (reading.NeedsAttention)
                line.FontWeight = FontWeights.SemiBold;
            _clockList.Children.Add(line);
        }

        _alarmList.Children.Clear();
        var alarms = readings.Where(reading => reading.NeedsAttention).ToList();
        if (alarms.Count == 0)
            _alarmList.Children.Add(Text("No drift alarms.", 10, muted: true));
        else
        {
            foreach (var reading in alarms)
            {
                var line = Text($"{reading.Name} · {reading.State} · {reading.Detail}", 10, bold: true);
                _alarmList.Children.Add(line);
            }
        }
    }

    void RefreshLatency()
    {
        var rows = LatencyReadings(_venue, _session);
        _latencySummary.Text = BroadcastLatencyRules.Summary(rows);
        for (var i = 0; i < _latencyLines.Length && i < rows.Count; i++)
        {
            _latencyLines[i].Text = rows[i].Line;
            _latencyLines[i].ToolTip = rows[i].Detail;
            _latencyLines[i].FontWeight = rows[i].State == BroadcastBudgetState.Pass ? FontWeights.Normal : FontWeights.SemiBold;
        }
    }

    void RefreshRedundant()
    {
        _redundantList.Children.Clear();
        var indexes = CameraIndexes(_session);
        if (indexes.Count == 0)
        {
            _redundantList.Children.Add(Text("No capture cameras configured yet.", 10, muted: true));
            return;
        }
        foreach (var index in indexes)
        {
            var status = CameraFeed.RedundantStatusFor(index);
            var health = CameraFeed.HealthFor(index);
            var row = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 3, 0, 3) };
            var settingsButton = ActionButton("Settings…", (_, _) =>
            {
                if (CameraSettingsWindow.Ask(this, index, _theme)) RefreshAll();
            });
            settingsButton.MinHeight = 24;
            settingsButton.Padding = new Thickness(8, 2, 8, 2);
            settingsButton.Margin = new Thickness(8, 0, 0, 0);
            settingsButton.ToolTip = "Camera capture settings including capture clock offset and mirror recording";
            DockPanel.SetDock(settingsButton, Dock.Right);
            row.Children.Add(settingsButton);

            var lines = new StackPanel();
            var primary = status.PrimaryRecording ? "RECORDING" : health.IsLive ? "starting" : "not recording";
            lines.Children.Add(Text(
                $"{CameraFeed.CameraName(index)} · {health.State} · {health.MeasuredFps:0.#} fps · primary {primary} · {status.PrimaryFolder}", 10));
            var mirror = !status.MirrorEnabled
                ? "Mirror off"
                : status.MirrorHealthy
                    ? $"Mirror recording · {status.MirrorFolder}"
                    : !string.IsNullOrWhiteSpace(status.MirrorError)
                        ? $"Mirror error · {status.MirrorError}"
                        : $"Mirror armed · {status.MirrorFolder}";
            var mirrorLine = Text("  " + mirror, 10, muted: true);
            if (!status.MirrorEnabled || status.MirrorHealthy)
                mirrorLine.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
            else
                mirrorLine.FontWeight = FontWeights.SemiBold;
            lines.Children.Add(mirrorLine);
            row.Children.Add(lines);
            _redundantList.Children.Add(row);
        }
    }

    void RefreshController()
    {
        var shared = ReplayControllerInput.Shared;
        var active = shared.ActiveProfile;
        _syncing = true;
        try
        {
            var selectedId = (_profilePicker.SelectedItem as ProfileChoice)?.Profile.Id ?? "";
            if (!string.Equals(selectedId, active.Id, StringComparison.OrdinalIgnoreCase))
            {
                var match = _profilePicker.Items.OfType<ProfileChoice>().FirstOrDefault(choice =>
                    string.Equals(choice.Profile.Id, active.Id, StringComparison.OrdinalIgnoreCase));
                if (match is not null) _profilePicker.SelectedItem = match;
            }
        }
        finally { _syncing = false; }

        var notes = new List<string>();
        if (!string.IsNullOrWhiteSpace(active.Vendor)) notes.Add(active.Vendor.Trim());
        if (!string.IsNullOrWhiteSpace(active.Notes)) notes.Add(active.Notes.Trim());
        if (!string.IsNullOrWhiteSpace(active.AxisText)) notes.Add(active.AxisText.Trim());
        _profileNotes.Text = notes.Count == 0 ? "No profile notes." : string.Join(" · ", notes);
        _mappingText.Text = string.IsNullOrWhiteSpace(shared.ActiveMappingText)
            ? active.ButtonMapText
            : shared.ActiveMappingText;
        _deviceSummary.Text = "Connected: " + shared.DeviceSummary;
        var validation = shared.ValidateActiveProfile();
        var lines = new List<string> { validation.Summary };
        lines.AddRange(validation.Errors.Select(error => "ERROR · " + error));
        lines.AddRange(validation.Warnings.Select(warning => "WARN · " + warning));
        _validationText.Text = string.Join(Environment.NewLine, lines);
        _validationText.FontWeight = validation.Ok ? FontWeights.Normal : FontWeights.SemiBold;
    }

    void Profile_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _profilePicker.SelectedItem is not ProfileChoice choice) return;
        var profile = choice.Profile;
        ReplayControllerInput.Shared.SelectProfile(profile.Id);
        RefreshController();
        SetStatus($"REPLAY CONTROLLERS · {profile.Name} selected");
    }

    void ValidateMapping()
    {
        RefreshController();
        var validation = ReplayControllerInput.Shared.ValidateActiveProfile();
        SetStatus("REPLAY CONTROLLERS · " + validation.Summary);
    }

    void SetStatus(string text)
    {
        _status.Text = text;
    }

    // ---------- shared measurements ----------

    static List<int> CameraIndexes(MediaSession? session)
    {
        var indexes = new SortedSet<int>();
        try
        {
            foreach (var health in CameraFeed.HealthSnapshot()) indexes.Add(health.CameraIndex);
            foreach (var key in CameraCaptureSettingsStore.All().Keys) indexes.Add(key);
            if (session is not null)
                foreach (var entry in session.Library)
                    if (entry.IsCamera && entry.CameraIndex >= 0) indexes.Add(entry.CameraIndex);
        }
        catch { }
        return indexes.ToList();
    }

    static List<BroadcastClockInput> ClockInputs(MediaSession? session)
    {
        var inputs = new List<BroadcastClockInput>();
        foreach (var index in CameraIndexes(session))
        {
            var health = CameraFeed.HealthFor(index);
            var settings = health.Settings ?? CameraCaptureSettingsStore.For(index);
            var target = settings.FrameRate > 0 ? settings.FrameRate : health.MeasuredFps;
            inputs.Add(new BroadcastClockInput
            {
                CameraIndex = index,
                Name = CameraFeed.CameraName(index),
                Online = health.IsLive,
                MeasuredFps = health.MeasuredFps,
                TargetFps = target,
                LastFrameAt = CameraFeed.CaptureTimeAt(index) ?? health.LastFrameAt,
                ConfiguredOffsetMs = settings.ClockOffsetSeconds * 1000
            });
        }
        return inputs;
    }

    static double? WorstCaptureAgeMs(MediaSession? session)
    {
        double? worst = null;
        foreach (var index in CameraIndexes(session))
        {
            try
            {
                if (CameraFeed.CaptureAgeMs(index) is not { } age || !double.IsFinite(age)) continue;
                age = Math.Max(0, age);
                worst = worst is null ? age : Math.Max(worst.Value, age);
            }
            catch { }
        }
        return worst;
    }

    static bool HasActiveVideoboard(VenueEngine venue)
    {
        var state = venue.State;
        if (state.Channels.Any(channel => channel.Enabled)) return true;
        if (state.Broadcast.Destinations.Any(destination => destination.Enabled
            && destination.Kind == BroadcastDestinationKind.Program)) return true;
        return BroadcastHeadend.Shared.Outputs.Any(output => output.Kind == BroadcastDestinationKind.Program);
    }

    static List<BroadcastLatencyReading> LatencyReadings(VenueEngine venue, MediaSession? session)
    {
        var settings = venue.State.Broadcast;
        var render = BroadcastHeadend.Shared.LastRenderMilliseconds;
        double? renderMeasured = double.IsFinite(render) && render > 0 ? render : null;
        var headendRunning = BroadcastHeadend.Shared.IsRunning;
        var boardActive = HasActiveVideoboard(venue);
        var measured = new Dictionary<BroadcastLatencyPath, double?>
        {
            [BroadcastLatencyPath.CameraToReplay] = WorstCaptureAgeMs(session),
            [BroadcastLatencyPath.ReplayToPgm] = session is { ReplayOnAir: true } ? renderMeasured : null,
            [BroadcastLatencyPath.PgmToStream] = headendRunning ? renderMeasured : null,
            [BroadcastLatencyPath.PgmToVideoboard] = boardActive && headendRunning ? renderMeasured : null
        };
        var budgets = new Dictionary<BroadcastLatencyPath, double>
        {
            [BroadcastLatencyPath.CameraToReplay] = settings.LatencyBudgetCameraToReplayMs,
            [BroadcastLatencyPath.ReplayToPgm] = settings.LatencyBudgetReplayToPgmMs,
            [BroadcastLatencyPath.PgmToStream] = settings.LatencyBudgetPgmToStreamMs,
            [BroadcastLatencyPath.PgmToVideoboard] = settings.LatencyBudgetPgmToVideoboardMs
        };
        var rows = new List<BroadcastLatencyReading>();
        foreach (var path in LatencyPaths)
        {
            // The headend's render timer is a graphics-frame measurement, not an encoder or
            // propagation sensor. Mark the paths that rely on it so the reading is honest.
            var usesRenderProxy = path is BroadcastLatencyPath.ReplayToPgm or BroadcastLatencyPath.PgmToStream
                or BroadcastLatencyPath.PgmToVideoboard;
            var label = BroadcastLatencyRules.DefaultLabel(path)
                + (usesRenderProxy && measured[path] is not null ? " (render proxy)" : "");
            rows.Add(BroadcastLatencyRules.Evaluate(path, label, measured[path], budgets[path]));
        }
        return rows;
    }

    /// <summary>Compact summary for the Control Room card.</summary>
    public static string ControlRoomStatus(VenueEngine venue, MediaSession? session)
    {
        try
        {
            var settings = venue.State.Broadcast;
            var readings = BroadcastClockRules.Evaluate(
                ClockInputs(session), settings.DriftWarnMs, settings.DriftAlarmMs, DateTimeOffset.Now);
            var online = readings.Count(reading => reading.Online);
            var genlock = BroadcastClockRules.Worst(readings);
            var latency = LatencyReadings(venue, session);
            var latencyState = latency.Any(row => row.State == BroadcastBudgetState.Fail) ? "budget FAIL"
                : latency.Any(row => row.State == BroadcastBudgetState.Warn) ? "budget WARN"
                : latency.All(row => row.State == BroadcastBudgetState.Pass) ? "budget PASS"
                : "budget —";
            return $"{online}/{readings.Count} cameras · genlock {genlock} · {latencyState}";
        }
        catch
        {
            return "broadcast core status unavailable";
        }
    }
}
