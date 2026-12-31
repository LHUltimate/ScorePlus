using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// Stage 2 safety and compliance desk: league-rules checklist before a board goes live, a safe
/// fallback card for every venue channel, sponsor rotation limits and the emergency override.
/// Built in code with the operator theme brushes.
/// </summary>
public sealed class VenueSafetyWindow : Window
{
    readonly VenueStore _store;
    readonly ScorebugCatalog _catalog;
    readonly VenueControlRuntime? _runtime;
    readonly string _theme;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    readonly ComboBox _leaguePicker = new();
    readonly StackPanel _checklistPanel = new();
    readonly CheckBox _requireChecklist = new();
    readonly ComboBox _fallbackPicker = new();
    readonly TextBox _fallbackText = new();
    readonly CheckBox _sponsorEnabled = new();
    readonly TextBox _sponsorSeconds = new();
    readonly TextBox _sponsorGap = new();
    readonly TextBlock _emergencyState = new();
    readonly Button _fireEmergency = new();
    readonly Button _releaseEmergency = new();
    readonly StackPanel _boardList = new();
    readonly TextBlock _boardSummary = new();
    readonly TextBlock _status = new();

    bool _syncing;
    bool _closed;

    sealed record FallbackChoice(string Id, string DisplayId, string Label)
    {
        public override string ToString() => Label;
    }

    public VenueSafetyWindow(VenueStore store, ScorebugCatalog catalog, VenueControlRuntime? runtime, string theme = "Dark")
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _runtime = runtime;
        _theme = theme;

        Title = "ScorePlus — Venue Safety & Compliance";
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
        LoadFromState();
        RefreshAll();

        _store.Saved += OnStoreChanged;
        _catalog.Changed += OnCatalogChanged;
        if (_runtime is not null) _runtime.Changed += OnCatalogChanged;
        _timer.Tick += (_, _) => RefreshBoardStatus();
        _timer.Start();
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
            _store.Saved -= OnStoreChanged;
            _catalog.Changed -= OnCatalogChanged;
            if (_runtime is not null) _runtime.Changed -= OnCatalogChanged;
        };
    }

    /// <summary>Compact line for the Control Room card.</summary>
    public static string ControlRoomStatus(VenueStore store, ScorebugCatalog catalog) =>
        VenueComplianceRules.Summary(store.State, catalog, DateTimeOffset.Now);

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

    static CheckBox ThemedCheck(string text, string tooltip = "")
    {
        var box = new CheckBox { Content = text, VerticalContentAlignment = VerticalAlignment.Center };
        box.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        if (tooltip.Length > 0) box.ToolTip = tooltip;
        box.Margin = new Thickness(0, 2, 0, 2);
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

    static void AddRow(Panel parent, string label, UIElement control)
    {
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2), LastChildFill = true };
        var caption = Text(label, 10, bold: true, muted: true, wrap: false);
        caption.Width = 190;
        DockPanel.SetDock(caption, Dock.Left);
        row.Children.Add(caption);
        row.Children.Add(control);
        parent.Children.Add(row);
    }

    UIElement BuildRoot()
    {
        var root = new Grid { Margin = new Thickness(14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 10) };
        var refresh = ActionButton("REFRESH", (_, _) => { LoadFromState(); RefreshAll(); SetStatus("Venue safety state refreshed."); });
        refresh.ToolTip = "Read the checklist, fallback, sponsor limits and board status again";
        DockPanel.SetDock(refresh, Dock.Right);
        header.Children.Add(refresh);
        var titles = new StackPanel();
        titles.Children.Add(new TextBlock { Text = "VENUE SAFETY & COMPLIANCE", FontSize = 20, FontWeight = FontWeights.Bold });
        titles.Children.Add(Text("League-rules checklist before a board goes live, safe fallback cards on every channel, sponsor rotation limits and the emergency override.", 11, muted: true));
        header.Children.Add(titles);
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        var body = new StackPanel();
        body.Children.Add(BuildComplianceSection());
        body.Children.Add(BuildFallbackSection());
        body.Children.Add(BuildSponsorSection());
        body.Children.Add(BuildEmergencySection());
        body.Children.Add(BuildBoardSection());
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
        var footerNote = Text("Stage 2 safety and compliance · checklist templates are not legal advice", 10, muted: true);
        DockPanel.SetDock(footerNote, Dock.Right);
        footerPanel.Children.Add(footerNote);
        _status.Text = "SAFETY DESK READY";
        _status.FontSize = 10;
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        footerPanel.Children.Add(_status);
        footer.Child = footerPanel;
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);
        return root;
    }

    UIElement BuildComplianceSection()
    {
        var panel = new StackPanel();
        AddRow(panel, "League rule profile", _leaguePicker);
        _leaguePicker.ToolTip = "Choose the league or venue rule checklist template";
        _leaguePicker.SelectionChanged += (_, _) =>
        {
            if (_syncing) return;
            var profile = _leaguePicker.SelectedItem as string;
            if (string.IsNullOrWhiteSpace(profile)) return;
            _store.State.Safety.LeagueProfile = profile;
            _store.Save();
            LoadFromState();
            RefreshAll();
            SetStatus($"League profile set to {_store.State.Safety.LeagueProfile} · rules updated.");
        };
        _requireChecklist.Content = "Require every required rule checked before a board goes live";
        _requireChecklist.Margin = new Thickness(0, 6, 0, 4);
        _requireChecklist.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        _requireChecklist.Checked += (_, _) => RequireChecklistChanged(true);
        _requireChecklist.Unchecked += (_, _) => RequireChecklistChanged(false);
        panel.Children.Add(_requireChecklist);
        panel.Children.Add(Caption("RULES CHECKLIST"));
        panel.Children.Add(_checklistPanel);
        return Card("LEAGUE RULES & COMPLIANCE GATE",
            "Rules come from the selected profile. Check each rule after it has been verified for this show. With the gate on, unchecked required rules block the board.", panel);
    }

    UIElement BuildFallbackSection()
    {
        var panel = new StackPanel();
        AddRow(panel, "Safe fallback layout", _fallbackPicker);
        _fallbackPicker.ToolTip = "Layout shown on held channels when the safe card is applied";
        _fallbackPicker.SelectionChanged += (_, _) =>
        {
            if (_syncing) return;
            if (_fallbackPicker.SelectedItem is not FallbackChoice choice) return;
            _store.State.Safety.SafeFallbackLayoutId = choice.Id;
            _store.Save();
            RefreshBoardStatus();
            SetStatus(choice.Id.Length == 0 ? "Safe fallback layout cleared." : $"Safe fallback layout set to {choice.Label}.");
        };
        AddRow(panel, "Safe card text", _fallbackText);
        _fallbackText.ToolTip = "Text used with the offline field on venue channels";
        _fallbackText.LostKeyboardFocus += (_, _) => CommitFallbackText();
        _fallbackText.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitFallbackText(); Keyboard.ClearFocus(); } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var apply = ActionButton("APPLY SAFE FALLBACK", (_, _) => ApplyFallback(), primary: true);
        apply.ToolTip = "Put every enabled venue channel on its offline safe card";
        var restore = ActionButton("RESTORE CHANNELS", (_, _) => RestoreChannels());
        restore.ToolTip = "Return every venue channel to its live output";
        buttons.Children.Add(apply);
        buttons.Children.Add(restore);
        panel.Children.Add(buttons);
        return Card("SAFE FALLBACK CONTENT",
            "The safe card holds every enabled channel until channels are restored or an emergency releases them.", panel);
    }

    UIElement BuildSponsorSection()
    {
        var panel = new StackPanel();
        _sponsorEnabled.Content = "Enforce sponsor rotation limits";
        _sponsorEnabled.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        _sponsorEnabled.Margin = new Thickness(0, 2, 0, 5);
        _sponsorEnabled.Checked += (_, _) => SponsorEnabledChanged(true);
        _sponsorEnabled.Unchecked += (_, _) => SponsorEnabledChanged(false);
        panel.Children.Add(_sponsorEnabled);
        _sponsorSeconds.MinWidth = 100;
        _sponsorSeconds.SetResourceReference(Control.BackgroundProperty, "OperatorInputBrush");
        _sponsorSeconds.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        _sponsorSeconds.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
        _sponsorSeconds.LostKeyboardFocus += (_, _) => CommitSponsorLimits();
        _sponsorSeconds.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitSponsorLimits(); Keyboard.ClearFocus(); } };
        AddRow(panel, "Max seconds per hour per sponsor", _sponsorSeconds);
        _sponsorGap.MinWidth = 100;
        _sponsorGap.SetResourceReference(Control.BackgroundProperty, "OperatorInputBrush");
        _sponsorGap.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        _sponsorGap.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
        _sponsorGap.LostKeyboardFocus += (_, _) => CommitSponsorLimits();
        _sponsorGap.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitSponsorLimits(); Keyboard.ClearFocus(); } };
        AddRow(panel, "Minimum gap between sponsor items (s)", _sponsorGap);
        panel.Children.Add(Text("An item over its hourly limit or inside its minimum gap is held by the venue engine and logged in proof of play with 0 seconds.", 10, muted: true));
        return Card("SPONSOR ROTATION LIMITS",
            "Limits apply per sponsor name from proof of play. Leave the switch off to keep the old unlimited rotation.", panel);
    }

    UIElement BuildEmergencySection()
    {
        var panel = new StackPanel();
        _emergencyState.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        _emergencyState.Margin = new Thickness(0, 2, 0, 8);
        panel.Children.Add(_emergencyState);
        _fireEmergency.Content = "FIRE EMERGENCY";
        _fireEmergency.MinHeight = 30;
        _fireEmergency.Padding = new Thickness(12, 4, 12, 4);
        _fireEmergency.Margin = new Thickness(0, 0, 6, 0);
        _fireEmergency.FontWeight = FontWeights.SemiBold;
        _fireEmergency.Click += (_, _) => FireEmergency();
        _releaseEmergency.Content = "RELEASE EMERGENCY";
        _releaseEmergency.MinHeight = 30;
        _releaseEmergency.Padding = new Thickness(12, 4, 12, 4);
        _releaseEmergency.Margin = new Thickness(0, 0, 6, 0);
        _releaseEmergency.Click += (_, _) => ReleaseEmergency();
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_fireEmergency);
        row.Children.Add(_releaseEmergency);
        panel.Children.Add(row);
        return Card("EMERGENCY OVERRIDE",
            "The emergency preset takes every screen and venue channel, and outranks schedules, cues and takeovers.", panel);
    }

    UIElement BuildBoardSection()
    {
        var panel = new StackPanel();
        _boardSummary.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        _boardSummary.FontWeight = FontWeights.SemiBold;
        _boardSummary.Margin = new Thickness(0, 0, 0, 6);
        panel.Children.Add(_boardSummary);
        panel.Children.Add(_boardList);
        _boardList.Children.Add(Text("No displays in this show yet.", 11, muted: true));
        return Card("BOARD GO-LIVE STATUS",
            "Each display shows whether its board is cleared to go live and which rule, emergency or fallback issue needs attention.", panel);
    }

    // ---------- state <-> controls ----------

    void LoadFromState()
    {
        _syncing = true;
        try
        {
            var safety = _store.State.Safety ?? new VenueSafetySettings();
            _store.State.Safety = safety;
            safety.Normalize();

            _leaguePicker.Items.Clear();
            foreach (var profile in LeagueRuleProfiles.Profiles) _leaguePicker.Items.Add(profile);
            _leaguePicker.SelectedItem = LeagueRuleProfiles.NormalizeProfile(safety.LeagueProfile);

            _requireChecklist.IsChecked = safety.RequireChecklist;

            _fallbackPicker.Items.Clear();
            _fallbackPicker.Items.Add(new FallbackChoice("", "", "None · keep each channel's own offline layout"));
            foreach (var display in _catalog.Displays)
            foreach (var layout in display.Layouts)
                _fallbackPicker.Items.Add(new FallbackChoice(layout.Id, display.Id, $"{display.Name} · {layout.Name}"));
            var selected = _fallbackPicker.Items.OfType<FallbackChoice>()
                .FirstOrDefault(choice => string.Equals(choice.Id, safety.SafeFallbackLayoutId, StringComparison.OrdinalIgnoreCase));
            _fallbackPicker.SelectedItem = selected ?? _fallbackPicker.Items[0];
            _fallbackText.Text = safety.SafeFallbackText;

            var limits = safety.SponsorLimits ?? new SponsorLimitSettings();
            safety.SponsorLimits = limits;
            limits.Normalize();
            _sponsorEnabled.IsChecked = limits.Enabled;
            _sponsorSeconds.Text = limits.MaxSecondsPerHourPerSponsor.ToString(CultureInfo.InvariantCulture);
            _sponsorGap.Text = limits.MinGapSeconds.ToString(CultureInfo.InvariantCulture);
            UpdateSponsorInputs();

            RebuildChecklist();
            RefreshEmergency();
        }
        finally { _syncing = false; }
    }

    void RebuildChecklist()
    {
        var wasSyncing = _syncing;
        _syncing = true;
        try
        {
            _checklistPanel.Children.Clear();
            foreach (var item in _store.State.Safety.Checklist)
            {
                var box = ThemedCheck(
                    item.Required ? item.Title : item.Title + " (optional)",
                    item.Required ? "Required rule for this league profile" : "Optional rule for this league profile");
                box.IsChecked = item.Checked;
                box.Tag = item;
                box.Margin = new Thickness(0, 3, 0, 3);
                var checkedItem = item;
                box.Checked += (_, _) => RuleToggled(checkedItem, true);
                box.Unchecked += (_, _) => RuleToggled(checkedItem, false);
                _checklistPanel.Children.Add(box);
            }
            if (_store.State.Safety.Checklist.Count == 0)
                _checklistPanel.Children.Add(Text("No checklist rules for this profile.", 11, muted: true));
        }
        finally { _syncing = wasSyncing; }
    }

    void RuleToggled(LeagueRuleItem item, bool anchored)
    {
        if (_syncing) return;
        item.Checked = anchored;
        item.CheckedAt = anchored ? DateTimeOffset.Now : null;
        _store.Save();
        RefreshBoardStatus();
        SetStatus($"Rule {(anchored ? "checked" : "unchecked")} · {item.Title}");
    }

    void RequireChecklistChanged(bool value)
    {
        if (_syncing) return;
        _store.State.Safety.RequireChecklist = value;
        _store.Save();
        RefreshBoardStatus();
        SetStatus(value ? "Checklist gate is on: required rules must be checked before a board goes live." : "Checklist gate is off: unchecked rules are warnings only.");
    }

    void CommitFallbackText()
    {
        if (_syncing) return;
        var value = (_fallbackText.Text ?? "").Trim();
        if (value.Length == 0) value = "SAFE CARD";
        if (value.Length > 120) value = value[..120];
        if (!string.Equals(_fallbackText.Text, value, StringComparison.Ordinal)) _fallbackText.Text = value;
        if (string.Equals(_store.State.Safety.SafeFallbackText, value, StringComparison.Ordinal)) return;
        _store.State.Safety.SafeFallbackText = value;
        _store.Save();
        SetStatus("Safe fallback text saved.");
    }

    void SponsorEnabledChanged(bool value)
    {
        if (_syncing) return;
        _store.State.Safety.SponsorLimits.Enabled = value;
        _store.State.Safety.SponsorLimits.Normalize();
        UpdateSponsorInputs();
        _store.Save();
        SetStatus($"Sponsor rotation limits · {_store.State.Safety.SponsorLimits.Summary}");
    }

    void UpdateSponsorInputs()
    {
        var enabled = _sponsorEnabled.IsChecked == true;
        _sponsorSeconds.IsEnabled = enabled;
        _sponsorGap.IsEnabled = enabled;
    }

    void CommitSponsorLimits()
    {
        if (_syncing) return;
        var limits = _store.State.Safety.SponsorLimits;
        if (int.TryParse(_sponsorSeconds.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
            limits.MaxSecondsPerHourPerSponsor = seconds;
        if (int.TryParse(_sponsorGap.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var gap))
            limits.MinGapSeconds = gap;
        limits.Normalize();
        _sponsorSeconds.Text = limits.MaxSecondsPerHourPerSponsor.ToString(CultureInfo.InvariantCulture);
        _sponsorGap.Text = limits.MinGapSeconds.ToString(CultureInfo.InvariantCulture);
        _store.Save();
        SetStatus($"Sponsor rotation limits · {limits.Summary}");
    }

    // ---------- actions ----------

    void ApplyFallback()
    {
        var changed = VenueComplianceRules.ApplySafeFallback(_store.State);
        SaveAll();
        RefreshBoardStatus();
        SetStatus(changed == 0
            ? "SAFE FALLBACK · no enabled venue channels to hold."
            : $"SAFE FALLBACK · {changed} channel{(changed == 1 ? "" : "s")} on the offline safe card.");
    }

    void RestoreChannels()
    {
        var changed = VenueComplianceRules.ClearSafeFallback(_store.State);
        SaveAll();
        RefreshBoardStatus();
        SetStatus(changed == 0
            ? "RESTORE · every channel was already live."
            : $"RESTORE · {changed} channel{(changed == 1 ? "" : "s")} back on live output.");
    }

    void FireEmergency()
    {
        if (_runtime is null) { SetStatus("EMERGENCY · venue control is not attached to this window."); return; }
        var ok = _runtime.FireEmergency();
        RefreshEmergency();
        RefreshBoardStatus();
        SetStatus(ok ? "EMERGENCY FIRED · " + _runtime.LastStatus : "EMERGENCY · " + _runtime.LastStatus);
    }

    void ReleaseEmergency()
    {
        if (_runtime is null) { SetStatus("EMERGENCY · venue control is not attached to this window."); return; }
        var ok = _runtime.ReleaseEmergency();
        RefreshEmergency();
        RefreshBoardStatus();
        SetStatus(ok ? "EMERGENCY RELEASED · " + _runtime.LastStatus : "EMERGENCY · " + _runtime.LastStatus);
    }

    void SaveAll()
    {
        if (_runtime is not null) _runtime.Save();
        else _store.Save();
    }

    // ---------- refresh ----------

    void RefreshAll()
    {
        RefreshEmergency();
        RefreshBoardStatus();
    }

    void RefreshEmergency()
    {
        if (_runtime is null)
        {
            _emergencyState.Text = "Emergency override needs the venue control runtime (open Venue Control first). Checklist, fallback and sponsor limits still save.";
            _emergencyState.Opacity = 0.8;
            _fireEmergency.IsEnabled = false;
            _releaseEmergency.IsEnabled = false;
            _fireEmergency.Opacity = 0.55;
            _releaseEmergency.Opacity = 0.55;
            return;
        }
        _emergencyState.Opacity = 1;
        _fireEmergency.IsEnabled = true;
        _releaseEmergency.IsEnabled = true;
        _fireEmergency.Opacity = 1;
        _releaseEmergency.Opacity = 1;
        var now = DateTimeOffset.Now;
        var priority = _runtime.Priority;
        _emergencyState.Text = _runtime.EmergencyActive
            ? $"EMERGENCY ACTIVE · {priority.Banner(now)}"
            : $"No emergency active · {priority.Banner(now)}";
    }

    void RefreshBoardStatus()
    {
        if (_closed) return;
        var checks = VenueComplianceRules.CheckAll(_store.State, _catalog, DateTimeOffset.Now);
        _boardSummary.Text = VenueComplianceRules.Summary(checks, _store.State.Safety.LeagueProfile)
            + $" · fallback {(string.IsNullOrWhiteSpace(_store.State.Safety.SafeFallbackLayoutId) ? "not set" : "set")}";
        _boardList.Children.Clear();
        if (checks.Count == 0)
        {
            _boardList.Children.Add(Text("No displays in this show yet.", 11, muted: true));
            return;
        }
        foreach (var check in checks)
        {
            var line = Text(check.Line, 11, bold: check.LiveAllowed);
            line.Margin = new Thickness(0, 3, 0, 3);
            _boardList.Children.Add(line);
        }
    }

    void OnStoreChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(OnStoreChanged)); return; }
        if (_closed) return;
        RefreshBoardStatus();
    }

    void OnCatalogChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(OnCatalogChanged)); return; }
        if (_closed) return;
        // Displays or layouts may have changed: rebuild the fallback layout picker but keep edits.
        var wasSyncing = _syncing;
        _syncing = true;
        try
        {
            var safety = _store.State.Safety;
            var selected = _fallbackPicker.SelectedItem as FallbackChoice;
            _fallbackPicker.Items.Clear();
            _fallbackPicker.Items.Add(new FallbackChoice("", "", "None · keep each channel's own offline layout"));
            foreach (var display in _catalog.Displays)
            foreach (var layout in display.Layouts)
                _fallbackPicker.Items.Add(new FallbackChoice(layout.Id, display.Id, $"{display.Name} · {layout.Name}"));
            _fallbackPicker.SelectedItem = _fallbackPicker.Items.OfType<FallbackChoice>()
                .FirstOrDefault(choice => string.Equals(choice.Id, safety.SafeFallbackLayoutId, StringComparison.OrdinalIgnoreCase))
                ?? _fallbackPicker.Items[0];
        }
        finally { _syncing = wasSyncing; }
        RefreshAll();
    }

    void SetStatus(string message)
    {
        if (_closed) return;
        _status.Text = message;
    }
}
