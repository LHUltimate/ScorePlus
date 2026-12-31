using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// Stage 2 Show Control desk: cue lists (rundowns) that tie layouts, media, live video,
/// lighting, audio, venue devices, moments and wayfinding boards into one rundown. One cue sits
/// on standby (preview) and a single GO button performs it. Built in code with theme brushes.
/// </summary>
public sealed class ShowControlWindow : Window
{
    sealed record Choice(string Value, string Label)
    {
        public override string ToString() => Label;
    }

    readonly VenueStore _store;
    readonly ScorebugCatalog _catalog;
    readonly VenueEngine _venue;
    readonly MediaSession? _session;
    readonly VenueControlRuntime? _runtime;
    readonly string _theme;
    readonly ShowControlRunner _runner = new();
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };

    readonly ComboBox _rundownPicker = new();
    readonly TextBox _rundownName = new();
    readonly CheckBox _rundownLoop = new() { Content = "Loop at end" };
    readonly TextBlock _rundownSummary = new();
    readonly ListBox _cueList = new();
    readonly StackPanel _editorHost = new();
    readonly TextBlock _standbyTitle = new();
    readonly TextBlock _standbyDetail = new();
    readonly TextBlock _liveTitle = new();
    readonly TextBlock _liveDetail = new();
    readonly TextBlock _status = new();
    readonly Button _goButton = new();

    bool _syncing;
    bool _closed;
    string _performDetail = "";
    string _lastSignature = "";

    public ShowControlWindow(VenueStore store, ScorebugCatalog catalog, VenueEngine venue,
        MediaSession? session, VenueControlRuntime? runtime, string theme = "Dark")
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _venue = venue;
        _session = session;
        _runtime = runtime;
        _theme = theme;

        Title = "ScorePlus — Show Control";
        Width = 1220;
        Height = 820;
        MinWidth = 980;
        MinHeight = 640;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Segoe UI");
        SetResourceReference(BackgroundProperty, "OperatorPanelBrush");
        SetResourceReference(ForegroundProperty, "OperatorTextBrush");

        _runner.Perform = PerformCue;
        Content = BuildRoot();
        ThemeManager.Apply(this, theme);
        _runner.Changed += OnRunnerChanged;

        EnsureRundown();
        RefreshAll();

        _timer.Tick += (_, _) => OnTick();
        _timer.Start();
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
            _runner.Changed -= OnRunnerChanged;
        };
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

    static Grid Row(string label, UIElement control)
    {
        var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var caption = Text(label, 10, bold: true, muted: true);
        caption.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(caption);
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return grid;
    }

    // ---------- layout ----------

    UIElement BuildRoot()
    {
        var root = new Grid { Margin = new Thickness(14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Header with the one-button GO on the right.
        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 10) };
        _goButton.Content = "GO";
        _goButton.MinWidth = 138;
        _goButton.MinHeight = 46;
        _goButton.FontSize = 18;
        _goButton.FontWeight = FontWeights.Bold;
        _goButton.ToolTip = "Perform the standby cue";
        _goButton.Click += (_, _) => Go();
        DockPanel.SetDock(_goButton, Dock.Right);
        header.Children.Add(_goButton);
        var titles = new StackPanel();
        titles.Children.Add(new TextBlock { Text = "SHOW CONTROL", FontSize = 20, FontWeight = FontWeights.Bold });
        titles.Children.Add(Text("Rundown of layouts, media, live video, lighting, audio, venue devices, moments and wayfinding boards. Pick a cue on standby, then press GO.", 11, muted: true));
        header.Children.Add(titles);
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.05, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Left: rundown bar + cue list.
        var left = new DockPanel { LastChildFill = true };
        var rundownCard = Card("RUNDOWN", "Cue lists are saved in venue.json and travel with the venue.",
            BuildRundownBar());
        DockPanel.SetDock(rundownCard, Dock.Top);
        left.Children.Add(rundownCard);

        var listCard = new Border
        {
            Padding = new Thickness(10, 8, 10, 10),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8)
        };
        listCard.SetResourceReference(Border.BackgroundProperty, "OperatorSurfaceBrush");
        listCard.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        var listStack = new DockPanel { LastChildFill = true };
        var listHeader = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        listHeader.Children.Add(Text("CUES", 13, bold: true));
        listHeader.Children.Add(Text("Select a cue to put it on standby. The live cue is marked while it is on air.", 10, muted: true));
        DockPanel.SetDock(listHeader, Dock.Top);
        listStack.Children.Add(listHeader);
        _cueList.BorderThickness = new Thickness(0);
        _cueList.Background = Brushes.Transparent;
        _cueList.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        _cueList.SelectionChanged += CueList_SelectionChanged;
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _cueList
        };
        listStack.Children.Add(scroll);
        listCard.Child = listStack;
        left.Children.Add(listCard);
        Grid.SetColumn(left, 0);
        body.Children.Add(left);

        // Right: preview/live panel + cue editor.
        var rightStack = new StackPanel();
        rightStack.Children.Add(Card("OPERATOR PREVIEW", "The standby cue is staged here before GO. The live cue is what went out last.",
            BuildPreviewPanel()));

        var editorCardStack = new StackPanel();
        var editorButtons = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        editorButtons.Children.Add(ActionButton("+ ADD CUE", (_, _) => AddCue()));
        editorButtons.Children.Add(ActionButton("DUPLICATE", (_, _) => DuplicateCue()));
        editorButtons.Children.Add(ActionButton("↑ UP", (_, _) => MoveCue(-1)));
        editorButtons.Children.Add(ActionButton("↓ DOWN", (_, _) => MoveCue(1)));
        editorButtons.Children.Add(ActionButton("DELETE", (_, _) => DeleteCue()));
        editorCardStack.Children.Add(editorButtons);
        var editorScroll = new ScrollViewer
        {
            MaxHeight = 420,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _editorHost
        };
        editorCardStack.Children.Add(editorScroll);
        rightStack.Children.Add(Card("CUE EDITOR", "Select a cue on the left to edit it. Changes save to the venue.", editorCardStack));

        var bodyScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 8, 0),
            Content = rightStack
        };
        Grid.SetColumn(bodyScroll, 2);
        body.Children.Add(bodyScroll);

        Grid.SetRow(body, 1);
        root.Children.Add(body);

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
        var footerNote = Text("Stage 2 show control · cue changes save automatically", 10, muted: true);
        DockPanel.SetDock(footerNote, Dock.Right);
        footerPanel.Children.Add(footerNote);
        _status.Text = "SHOW CONTROL READY";
        _status.FontSize = 10;
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        footerPanel.Children.Add(_status);
        footer.Child = footerPanel;
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        return root;
    }

    UIElement BuildRundownBar()
    {
        var stack = new StackPanel();
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _rundownPicker.SetResourceReference(Control.BackgroundProperty, "OperatorInputBrush");
        _rundownPicker.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        _rundownPicker.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
        _rundownPicker.MinHeight = 28;
        _rundownPicker.ToolTip = "Pick the rundown (cue list) to run";
        _rundownPicker.SelectionChanged += RundownPicker_SelectionChanged;
        top.Children.Add(_rundownPicker);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0) };
        buttons.Children.Add(ActionButton("NEW", (_, _) => NewRundown()));
        buttons.Children.Add(ActionButton("DELETE", (_, _) => DeleteRundown()));
        Grid.SetColumn(buttons, 1);
        top.Children.Add(buttons);
        stack.Children.Add(top);

        var nameRow = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });
        nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var nameCaption = Text("NAME", 10, bold: true, muted: true);
        nameCaption.VerticalAlignment = VerticalAlignment.Center;
        nameRow.Children.Add(nameCaption);
        _rundownName.MinHeight = 28;
        _rundownName.ToolTip = "Rundown name";
        _rundownName.SetResourceReference(Control.BackgroundProperty, "OperatorInputBrush");
        _rundownName.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        _rundownName.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
        _rundownName.LostKeyboardFocus += (_, _) => CommitRundownName();
        _rundownName.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitRundownName(); Keyboard.ClearFocus(); } };
        Grid.SetColumn(_rundownName, 1);
        nameRow.Children.Add(_rundownName);
        stack.Children.Add(nameRow);

        var loopRow = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        _rundownLoop.VerticalAlignment = VerticalAlignment.Center;
        _rundownLoop.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        _rundownLoop.Checked += (_, _) => CommitRundownLoop();
        _rundownLoop.Unchecked += (_, _) => CommitRundownLoop();
        loopRow.Children.Add(_rundownLoop);
        _rundownSummary.FontSize = 10;
        _rundownSummary.Opacity = 0.76;
        _rundownSummary.Margin = new Thickness(10, 0, 0, 0);
        _rundownSummary.VerticalAlignment = VerticalAlignment.Center;
        _rundownSummary.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        loopRow.Children.Add(_rundownSummary);
        stack.Children.Add(loopRow);

        return stack;
    }

    UIElement BuildPreviewPanel()
    {
        var stack = new StackPanel();
        stack.Children.Add(Caption("STANDBY / PREVIEW"));
        _standbyTitle.FontSize = 14;
        _standbyTitle.FontWeight = FontWeights.Bold;
        _standbyTitle.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        stack.Children.Add(_standbyTitle);
        _standbyDetail.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        stack.Children.Add(_standbyDetail);

        stack.Children.Add(Caption("ON AIR / LAST CUE"));
        _liveTitle.FontSize = 13;
        _liveTitle.FontWeight = FontWeights.SemiBold;
        _liveTitle.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        stack.Children.Add(_liveTitle);
        _liveDetail.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        stack.Children.Add(_liveDetail);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ActionButton("◀ PREV", (_, _) => { _runner.Previous(); SyncSelection(); RebuildEditor(); RefreshPreview(); }, false));
        buttons.Children.Add(ActionButton("NEXT ▶", (_, _) => { _runner.Next(); SyncSelection(); RebuildEditor(); RefreshPreview(); }, false));
        buttons.Children.Add(ActionButton("RESET", (_, _) => { _runner.Reset(); SyncSelection(); RebuildEditor(); RefreshPreview(); RefreshStatus(); }, false));
        stack.Children.Add(buttons);
        return stack;
    }

    // ---------- data ----------

    ShowRundown? ActiveRundown()
    {
        var state = _store.State;
        if (state.ShowLists.Count == 0) return null;
        return state.ShowLists.FirstOrDefault(list =>
            string.Equals(list.Id, state.ActiveShowListId, StringComparison.OrdinalIgnoreCase))
            ?? state.ShowLists[0];
    }

    void EnsureRundown()
    {
        var state = _store.State;
        if (state.ShowLists.Count == 0)
        {
            var list = new ShowRundown { Name = "Show rundown" };
            list.Normalize();
            state.ShowLists.Add(list);
            state.ActiveShowListId = list.Id;
            _store.Save();
        }
        if (string.IsNullOrWhiteSpace(state.ActiveShowListId)
            || !state.ShowLists.Any(list => string.Equals(list.Id, state.ActiveShowListId, StringComparison.OrdinalIgnoreCase)))
            state.ActiveShowListId = state.ShowLists[0].Id;
        _runner.Load(ActiveRundown());
    }

    void ReloadActive()
    {
        var list = ActiveRundown();
        if (!string.Equals(_store.State.ActiveShowListId, list?.Id ?? "", StringComparison.OrdinalIgnoreCase))
            _store.State.ActiveShowListId = list?.Id ?? "";
        _runner.Load(list);
    }

    void RefreshAll()
    {
        RefreshRundownPicker();
        RefreshRundownFields();
        RefreshCueList();
        SyncSelection();
        RebuildEditor();
        RefreshPreview();
        RefreshStatus();
    }

    void RefreshRundownPicker()
    {
        _syncing = true;
        _rundownPicker.Items.Clear();
        foreach (var list in _store.State.ShowLists)
            _rundownPicker.Items.Add(new Choice(list.Id, list.Name));
        var active = ActiveRundown();
        if (active is not null)
        {
            var index = _store.State.ShowLists.FindIndex(list => list.Id == active.Id);
            _rundownPicker.SelectedIndex = Math.Clamp(index, 0, _rundownPicker.Items.Count - 1);
        }
        _syncing = false;
    }

    void RefreshRundownFields()
    {
        _syncing = true;
        var list = ActiveRundown();
        _rundownName.Text = list?.Name ?? "";
        _rundownLoop.IsChecked = list?.Loop == true;
        _rundownSummary.Text = list?.Summary ?? "no rundown";
        _syncing = false;
    }

    void RefreshCueList()
    {
        _syncing = true;
        var list = ActiveRundown();
        var selected = _runner.StandbyIndex;
        _cueList.Items.Clear();
        if (list is not null)
        {
            for (var index = 0; index < list.Cues.Count; index++)
            {
                var cue = list.Cues[index];
                var row = new Grid { Margin = new Thickness(2, 3, 2, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var number = Text($"{index + 1:00}", 11, bold: true, muted: true, wrap: false);
                number.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(number);
                var stack = new StackPanel();
                var marker = index == _runner.LiveIndex ? "● LIVE  "
                    : index == _runner.StandbyIndex ? "▶ STANDBY  " : "";
                var title = Text(marker + cue.Label + (cue.Enabled ? "" : "  (off)"), 12, bold: index == _runner.StandbyIndex, wrap: false);
                title.TextTrimming = TextTrimming.CharacterEllipsis;
                stack.Children.Add(title);
                var detail = Text($"{KindLabel(cue.Kind)} · {cue.ActionText}", 10, muted: true, wrap: false);
                detail.TextTrimming = TextTrimming.CharacterEllipsis;
                stack.Children.Add(detail);
                Grid.SetColumn(stack, 1);
                row.Children.Add(stack);
                _cueList.Items.Add(row);
            }
            if (selected >= 0 && selected < list.Cues.Count) _cueList.SelectedIndex = selected;
        }
        _syncing = false;
    }

    ShowRundownCue? SelectedCue()
    {
        var list = ActiveRundown();
        var index = _runner.StandbyIndex;
        return list is null || index < 0 || index >= list.Cues.Count ? null : list.Cues[index];
    }

    void SyncSelection()
    {
        _syncing = true;
        var index = _runner.StandbyIndex;
        if (index >= 0 && index < _cueList.Items.Count) _cueList.SelectedIndex = index;
        _syncing = false;
    }

    // ---------- rundown actions ----------

    void NewRundown()
    {
        var state = _store.State;
        var list = new ShowRundown { Name = $"Rundown {state.ShowLists.Count + 1}" };
        list.Normalize();
        state.ShowLists.Add(list);
        state.ActiveShowListId = list.Id;
        _store.Save();
        ReloadActive();
        RefreshAll();
        _status.Text = $"NEW RUNDOWN · {list.Name}";
    }

    void DeleteRundown()
    {
        var state = _store.State;
        var active = ActiveRundown();
        if (active is null) return;
        if (state.ShowLists.Count <= 1)
        {
            _status.Text = "SHOW CONTROL · keep at least one rundown";
            return;
        }
        state.ShowLists.Remove(active);
        state.ActiveShowListId = state.ShowLists[0].Id;
        _store.Save();
        ReloadActive();
        RefreshAll();
        _status.Text = $"DELETED RUNDOWN · {active.Name}";
    }

    void CommitRundownName()
    {
        if (_syncing) return;
        var list = ActiveRundown();
        if (list is null) return;
        var name = _rundownName.Text.Trim();
        if (name.Length == 0)
        {
            _rundownName.Text = list.Name;
            return;
        }
        if (string.Equals(list.Name, name, StringComparison.Ordinal)) return;
        list.Name = name;
        list.Normalize();
        _store.Save();
        RefreshRundownPicker();
        RefreshRundownFields();
        _status.Text = $"RUNDOWN · renamed to {list.Name}";
    }

    void CommitRundownLoop()
    {
        if (_syncing) return;
        var list = ActiveRundown();
        if (list is null) return;
        list.Loop = _rundownLoop.IsChecked == true;
        _store.Save();
        RefreshRundownFields();
    }

    void RundownPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        if (_rundownPicker.SelectedItem is not Choice choice) return;
        _store.State.ActiveShowListId = choice.Value;
        _store.Save();
        ReloadActive();
        RefreshAll();
        _status.Text = $"RUNDOWN · {ActiveRundown()?.Name ?? choice.Label}";
    }

    void CueList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        var index = _cueList.SelectedIndex;
        if (index < 0) return;
        _runner.Preview(index);
        RebuildEditor();
        RefreshPreview();
        RefreshStatus();
    }

    // ---------- cue actions ----------

    void SaveCues()
    {
        var list = ActiveRundown();
        if (list is null) return;
        list.Normalize();
        _store.Save();
        RefreshCueList();
        RefreshRundownFields();
        RefreshPreview();
        RefreshStatus();
    }

    void AddCue()
    {
        var list = ActiveRundown();
        if (list is null) return;
        var cue = new ShowRundownCue { Label = $"Cue {list.Cues.Count + 1}" };
        cue.Normalize();
        var insertAt = _runner.StandbyIndex >= 0 && _runner.StandbyIndex < list.Cues.Count
            ? _runner.StandbyIndex + 1 : list.Cues.Count;
        list.Cues.Insert(insertAt, cue);
        _store.Save();
        _runner.Load(list);
        _runner.Preview(insertAt);
        RefreshAll();
        _status.Text = $"ADDED CUE · {cue.Label}";
    }

    void DuplicateCue()
    {
        var list = ActiveRundown();
        var source = SelectedCue();
        if (list is null || source is null) return;
        var copy = source.Copy();
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Label = source.Label + " copy";
        copy.Normalize();
        var index = list.Cues.IndexOf(source);
        list.Cues.Insert(Math.Clamp(index + 1, 0, list.Cues.Count), copy);
        var standby = _runner.StandbyIndex;
        _store.Save();
        _runner.Load(list);
        _runner.Preview(Math.Clamp(index + 1, 0, Math.Max(0, list.Cues.Count - 1)));
        _ = standby;
        RefreshAll();
        _status.Text = $"DUPLICATED CUE · {copy.Label}";
    }

    void DeleteCue()
    {
        var list = ActiveRundown();
        var cue = SelectedCue();
        if (list is null || cue is null) return;
        var index = list.Cues.IndexOf(cue);
        if (index < 0) return;
        list.Cues.RemoveAt(index);
        _store.Save();
        _runner.Load(list);
        _runner.Preview(Math.Clamp(index, 0, Math.Max(0, list.Cues.Count - 1)));
        RefreshAll();
        _status.Text = $"DELETED CUE · {cue.Label}";
    }

    void MoveCue(int delta)
    {
        var list = ActiveRundown();
        var cue = SelectedCue();
        if (list is null || cue is null) return;
        var index = list.Cues.IndexOf(cue);
        var target = index + delta;
        if (index < 0 || target < 0 || target >= list.Cues.Count) return;
        list.Cues.RemoveAt(index);
        list.Cues.Insert(target, cue);
        _store.Save();
        _runner.Load(list);
        _runner.Preview(target);
        RefreshAll();
        _status.Text = $"MOVED CUE · {cue.Label}";
    }

    // ---------- editor ----------

    static string KindLabel(ShowRundownKind kind) => kind switch
    {
        ShowRundownKind.Layout => "Layout",
        ShowRundownKind.Media => "Media clip",
        ShowRundownKind.LiveVideo => "Live video",
        ShowRundownKind.Lighting => "Lighting",
        ShowRundownKind.Audio => "Audio",
        ShowRundownKind.VenueDevice => "Venue device",
        ShowRundownKind.Moment => "Moment",
        ShowRundownKind.Wayfinding => "Wayfinding",
        ShowRundownKind.Wait => "Wait",
        _ => kind.ToString()
    };

    static Choice[] KindChoices() =>
        Enum.GetValues<ShowRundownKind>().Select(kind => new Choice(kind.ToString(), KindLabel(kind))).ToArray();

    void RebuildEditor()
    {
        _editorHost.Children.Clear();
        var cue = SelectedCue();
        if (cue is null)
        {
            _editorHost.Children.Add(Text("Select or add a cue to edit it.", 11, muted: true));
            return;
        }
        _syncing = true;

        var labelBox = InputBox("Cue name shown in the rundown");
        labelBox.Text = cue.Label;
        labelBox.LostKeyboardFocus += (_, _) => CommitText(labelBox, value =>
        {
            cue.Label = value.Trim().Length == 0 ? cue.Label : value.Trim();
            cubeNormalize(cue);
        });
        labelBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            CommitText(labelBox, value =>
            {
                cue.Label = value.Trim().Length == 0 ? cue.Label : value.Trim();
                cubeNormalize(cue);
            });
            Keyboard.ClearFocus();
        };
        _editorHost.Children.Add(Row("LABEL", labelBox));

        var kindBox = ThemedCombo("What this cue does");
        foreach (var choice in KindChoices()) kindBox.Items.Add(choice);
        kindBox.SelectedItem = kindBox.Items.OfType<Choice>().FirstOrDefault(choice =>
            string.Equals(choice.Value, cue.Kind.ToString(), StringComparison.OrdinalIgnoreCase));
        kindBox.SelectionChanged += (_, _) =>
        {
            if (_syncing || kindBox.SelectedItem is not Choice choice) return;
            if (!Enum.TryParse<ShowRundownKind>(choice.Value, true, out var kind) || cue.Kind == kind) return;
            cue.Kind = kind;
            cue.Normalize();
            _store.Save();
            RebuildEditor();
            RefreshCueList();
            RefreshPreview();
            RefreshStatus();
        };
        _editorHost.Children.Add(Row("KIND", kindBox));

        switch (cue.Kind)
        {
            case ShowRundownKind.Layout:
                AddLayoutFields(cue);
                break;
            case ShowRundownKind.Media:
                AddMediaFields(cue);
                break;
            case ShowRundownKind.LiveVideo:
                AddLiveVideoFields(cue);
                break;
            case ShowRundownKind.Lighting:
                AddPicker("LIGHTING CUE", cue.LightingCueId, _store.State.LightingCues.Select(item => (item.Id, item.Name)),
                    value => { cue.LightingCueId = value; SaveCueEdit(cue, rebuildEditor: false); });
                break;
            case ShowRundownKind.Audio:
                AddPicker("AUDIO CUE", cue.AudioCueId, _store.State.AudioCues.Select(item => (item.Id, item.Name)),
                    value => { cue.AudioCueId = value; SaveCueEdit(cue, rebuildEditor: false); });
                break;
            case ShowRundownKind.Moment:
                AddPicker("MOMENT", cue.MomentId, _store.State.Moments.Select(item => (item.Id, item.Name)),
                    value => { cue.MomentId = value; SaveCueEdit(cue, rebuildEditor: false); });
                break;
            case ShowRundownKind.Wayfinding:
                AddPicker("WAYFINDING BOARD", cue.BoardId, _store.State.Wayfinding.Select(item => (item.Id, item.Name)),
                    value => { cue.BoardId = value; SaveCueEdit(cue, rebuildEditor: false); });
                break;
            case ShowRundownKind.VenueDevice:
                AddPicker("DEVICE", cue.DeviceId, _store.State.Devices.Select(item => (item.Id, item.Name)),
                    value => { cue.DeviceId = value; SaveCueEdit(cue, rebuildEditor: false); });
                var valueBox = InputBox("Value sent to the device (for example 1 = on, 0 = off)");
                valueBox.Text = cue.Value.ToString("0.##", CultureInfo.InvariantCulture);
                valueBox.LostKeyboardFocus += (_, _) => CommitText(valueBox, value =>
                {
                    if (double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                        cue.Value = number;
                    cubeNormalize(cue);
                });
                _editorHost.Children.Add(Row("VALUE", valueBox));
                break;
            case ShowRundownKind.Wait:
                var waitBox = InputBox("Seconds the rundown holds before moving to the next cue");
                waitBox.Text = cue.Seconds.ToString("0.#", CultureInfo.InvariantCulture);
                waitBox.LostKeyboardFocus += (_, _) => CommitText(waitBox, value =>
                {
                    if (double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
                        cue.Seconds = seconds;
                    cubeNormalize(cue);
                });
                _editorHost.Children.Add(Row("SECONDS", waitBox));
                break;
        }

        var enabled = new CheckBox { Content = "Cue enabled", IsChecked = cue.Enabled, Margin = new Thickness(0, 6, 0, 2) };
        enabled.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        enabled.Checked += (_, _) => CommitEnabled(cue, true);
        enabled.Unchecked += (_, _) => CommitEnabled(cue, false);
        _editorHost.Children.Add(enabled);

        var notesBox = InputBox("Operator notes for this cue");
        notesBox.AcceptsReturn = true;
        notesBox.TextWrapping = TextWrapping.Wrap;
        notesBox.MinHeight = 54;
        notesBox.Text = cue.Notes;
        notesBox.LostKeyboardFocus += (_, _) => CommitText(notesBox, value =>
        {
            cue.Notes = value.Trim();
            cubeNormalize(cue);
        });
        _editorHost.Children.Add(Row("NOTES", notesBox));

        _syncing = false;
    }

    void CommitText(TextBox box, Action<string> apply)
    {
        if (_syncing) return;
        apply(box.Text);
        var cue = SelectedCue();
        if (cue is null) return;
        _store.Save();
        RefreshCueList();
        RefreshPreview();
        RefreshStatus();
    }

    void CommitEnabled(ShowRundownCue cue, bool value)
    {
        if (_syncing) return;
        cue.Enabled = value;
        _store.Save();
        RefreshCueList();
        RefreshPreview();
        RefreshStatus();
    }

    void SaveCueEdit(ShowRundownCue cue, bool rebuildEditor)
    {
        if (_syncing) return;
        cubeNormalize(cue);
        _store.Save();
        RefreshCueList();
        RefreshPreview();
        RefreshStatus();
        if (rebuildEditor) RebuildEditor();
    }

    static void cubeNormalize(ShowRundownCue cue)
    {
        // Keep the chosen id stable while repairing the other fields.
        var id = cue.Id;
        cue.Normalize();
        cue.Id = id;
    }

    void AddLayoutFields(ShowRundownCue cue)
    {
        var displayBox = ThemedCombo("Display this layout is published on (empty = active display)");
        displayBox.Items.Add(new Choice("", "(active display)"));
        foreach (var display in _catalog.Displays)
            displayBox.Items.Add(new Choice(display.Id, display.Name));
        displayBox.SelectedItem = displayBox.Items.OfType<Choice>().FirstOrDefault(choice =>
            string.Equals(choice.Value, cue.DisplayId, StringComparison.OrdinalIgnoreCase));
        displayBox.SelectionChanged += (_, _) =>
        {
            if (_syncing || displayBox.SelectedItem is not Choice choice) return;
            cue.DisplayId = choice.Value;
            var display = _catalog.FindDisplay(cue.DisplayId) ?? _catalog.ActiveDisplay;
            if (!string.IsNullOrWhiteSpace(cue.LayoutId)
                && display.Layouts.All(layout => !string.Equals(layout.Id, cue.LayoutId, StringComparison.OrdinalIgnoreCase)))
                cue.LayoutId = "";
            _store.Save();
            RebuildEditor();
            RefreshCueList();
            RefreshPreview();
            RefreshStatus();
        };
        _editorHost.Children.Add(Row("DISPLAY", displayBox));

        var displayForLayouts = _catalog.FindDisplay(cue.DisplayId) ?? _catalog.ActiveDisplay;
        var layoutBox = ThemedCombo("Layout published when this cue goes");
        layoutBox.Items.Add(new Choice("", "(choose layout)"));
        foreach (var layout in displayForLayouts.Layouts)
            layoutBox.Items.Add(new Choice(layout.Id, layout.Name));
        layoutBox.SelectedItem = layoutBox.Items.OfType<Choice>().FirstOrDefault(choice =>
            string.Equals(choice.Value, cue.LayoutId, StringComparison.OrdinalIgnoreCase));
        layoutBox.SelectionChanged += (_, _) =>
        {
            if (_syncing || layoutBox.SelectedItem is not Choice choice) return;
            cue.LayoutId = choice.Value;
            SaveCueEdit(cue, rebuildEditor: false);
        };
        _editorHost.Children.Add(Row("LAYOUT", layoutBox));
    }

    void AddMediaFields(ShowRundownCue cue)
    {
        var pathBox = InputBox("Full path of a clip in the media library");
        pathBox.Text = cue.MediaPath;
        pathBox.LostKeyboardFocus += (_, _) => CommitText(pathBox, value =>
        {
            cue.MediaPath = value.Trim();
            cubeNormalize(cue);
        });
        _editorHost.Children.Add(Row("MEDIA PATH", pathBox));

        var picker = ThemedCombo("Pick a clip from the media library");
        picker.Items.Add(new Choice("", "(pick a library clip)"));
        if (_session is not null)
            foreach (var entry in _session.Library.Where(entry => !entry.IsCamera && !entry.IsMicrophone && !entry.IsSpeaker))
                picker.Items.Add(new Choice(entry.Path, $"{entry.Label} · {entry.KindLabel}"));
        picker.SelectedItem = picker.Items.OfType<Choice>().FirstOrDefault(choice =>
            string.Equals(choice.Value, cue.MediaPath, StringComparison.OrdinalIgnoreCase));
        picker.SelectionChanged += (_, _) =>
        {
            if (_syncing || picker.SelectedItem is not Choice choice || choice.Value.Length == 0) return;
            cue.MediaPath = choice.Value;
            _store.Save();
            RebuildEditor();
            RefreshCueList();
            RefreshPreview();
        };
        _editorHost.Children.Add(Row("LIBRARY", picker));
    }

    void AddLiveVideoFields(ShowRundownCue cue)
    {
        var cameraBox = ThemedCombo("Pick a live camera from the media library");
        cameraBox.Items.Add(new Choice("", "(choose camera)"));
        var cameras = _session?.Library.Where(entry => entry.IsCamera).OrderBy(entry => entry.CameraIndex).ToList();
        foreach (var entry in cameras ?? [])
            cameraBox.Items.Add(new Choice(entry.Path, entry.Label));
        var selected = cameraBox.Items.OfType<Choice>().FirstOrDefault(choice =>
            string.Equals(choice.Value, cue.SourceName, StringComparison.OrdinalIgnoreCase));
        if (selected is null && !string.IsNullOrWhiteSpace(cue.SourceName))
        {
            selected = new Choice(cue.SourceName, cue.SourceName + " (not in library)");
            cameraBox.Items.Add(selected);
        }
        cameraBox.SelectedItem = selected ?? cameraBox.Items[0];
        cameraBox.SelectionChanged += (_, _) =>
        {
            if (_syncing || cameraBox.SelectedItem is not Choice choice) return;
            cue.SourceName = choice.Value;
            _store.Save();
            RefreshCueList();
            RefreshPreview();
            RefreshStatus();
        };
        _editorHost.Children.Add(Row("CAMERA / SOURCE", cameraBox));

        var sourceBox = InputBox("Camera path or name (for example camera:0 or CAM 1)");
        sourceBox.Text = cue.SourceName;
        sourceBox.LostKeyboardFocus += (_, _) => CommitText(sourceBox, value =>
        {
            cue.SourceName = value.Trim();
            cubeNormalize(cue);
        });
        _editorHost.Children.Add(Row("SOURCE PATH", sourceBox));
    }

    void AddPicker(string label, string current, IEnumerable<(string Id, string Name)> options, Action<string> apply)
    {
        var box = ThemedCombo("Pick the target for this cue");
        box.Items.Add(new Choice("", "(choose)"));
        foreach (var (id, name) in options)
            box.Items.Add(new Choice(id, string.IsNullOrWhiteSpace(name) ? id : name));
        var selected = box.Items.OfType<Choice>().FirstOrDefault(choice =>
            string.Equals(choice.Value, current, StringComparison.OrdinalIgnoreCase));
        if (selected is null && !string.IsNullOrWhiteSpace(current))
        {
            selected = new Choice(current, current + " (not saved)");
            box.Items.Add(selected);
        }
        box.SelectedItem = selected ?? box.Items[0];
        box.SelectionChanged += (_, _) =>
        {
            if (_syncing || box.SelectedItem is not Choice choice) return;
            apply(choice.Value);
        };
        _editorHost.Children.Add(Row(label, box));
    }

    // ---------- preview, status, runner ----------

    void RefreshPreview()
    {
        var standby = _runner.StandbyCue;
        if (standby is null)
        {
            _standbyTitle.Text = "No cue on standby";
            _standbyDetail.Text = "Add a cue to the rundown.";
        }
        else
        {
            var index = _runner.StandbyIndex + 1;
            _standbyTitle.Text = $"{index:00} · {standby.Label}{(standby.Enabled ? "" : " (disabled)")}";
            var detail = $"{KindLabel(standby.Kind)} · {standby.ActionText}";
            if (TargetText(standby).Length > 0) detail += Environment.NewLine + TargetText(standby);
            if (standby.Notes.Length > 0) detail += Environment.NewLine + standby.Notes;
            _standbyDetail.Text = detail;
        }
        var live = _runner.LiveCue;
        if (live is null)
        {
            _liveTitle.Text = "Nothing fired yet";
            _liveDetail.Text = "Press GO to perform the standby cue.";
        }
        else
        {
            var index = _runner.LiveIndex + 1;
            _liveTitle.Text = $"{index:00} · {live.Label}";
            _liveDetail.Text = $"{KindLabel(live.Kind)} · {live.ActionText}"
                + (live.Notes.Length > 0 ? Environment.NewLine + live.Notes : "");
        }
    }

    string TargetText(ShowRundownCue cue)
    {
        var display = cue.DisplayId.Length > 0
            ? _catalog.FindDisplay(cue.DisplayId)?.Name ?? cue.DisplayId
            : _catalog.ActiveDisplay?.Name ?? "active display";
        return cue.Kind switch
        {
            ShowRundownKind.Layout => $"Display: {display}" + (cue.LayoutId.Length > 0 ? $" · layout {cue.LayoutId}" : ""),
            ShowRundownKind.Media => cue.MediaPath,
            ShowRundownKind.LiveVideo => cue.SourceName,
            ShowRundownKind.Lighting => $"Lighting cue {cue.LightingCueId}",
            ShowRundownKind.Audio => $"Audio cue {cue.AudioCueId}",
            ShowRundownKind.VenueDevice => $"Device {cue.DeviceId} = {cue.Value:0.##}",
            ShowRundownKind.Moment => $"Moment {cue.MomentId}",
            ShowRundownKind.Wayfinding => $"Board {cue.BoardId}",
            ShowRundownKind.Wait => $"Hold {cue.Seconds:0.#} s",
            _ => ""
        };
    }

    void RefreshStatus()
    {
        var text = _runner.LastMessage;
        if (_performDetail.Length > 0) text += " · " + _performDetail;
        if (_runner.IsWaiting) text += " · WAIT HOLD";
        _status.Text = text;
    }

    void OnRunnerChanged()
    {
        if (_closed) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(OnRunnerChanged)); return; }
        RefreshCueList();
        SyncSelection();
        RefreshPreview();
        RefreshStatus();
        _lastSignature = Signature();
    }

    string Signature() => $"{_runner.StandbyIndex}|{_runner.LiveIndex}|{_runner.IsWaiting}|{_runner.LastMessage}";

    void OnTick()
    {
        if (_closed) return;
        _runner.Tick(DateTimeOffset.Now);
        var signature = Signature();
        if (signature == _lastSignature) return;
        _lastSignature = signature;
        RefreshCueList();
        SyncSelection();
        RefreshPreview();
        RefreshStatus();
    }

    void Go()
    {
        _performDetail = "";
        var ok = _runner.Go(out var message);
        if (!ok && _performDetail.Length == 0) _performDetail = message;
        RefreshCueList();
        SyncSelection();
        RefreshPreview();
        RebuildEditor();
        RefreshStatus();
        _status.Text = message + (_performDetail.Length > 0 ? " · " + _performDetail : "");
    }

    /// <summary>Performs one cue. Returns false and reports why when the target is missing.</summary>
    bool PerformCue(ShowRundownCue cue)
    {
        _performDetail = "";
        bool Block(string reason)
        {
            _performDetail = reason;
            return false;
        }
        switch (cue.Kind)
        {
            case ShowRundownKind.Layout:
            {
                var display = cue.DisplayId.Length > 0 ? _catalog.FindDisplay(cue.DisplayId) : _catalog.ActiveDisplay;
                if (display is null) return Block("display not found");
                var layout = display.Layouts.FirstOrDefault(item =>
                    string.Equals(item.Id, cue.LayoutId, StringComparison.OrdinalIgnoreCase));
                if (layout is null) return Block("layout not found");
                var index = display.Layouts.IndexOf(layout);
                if (index < 0) return Block("layout not found");
                _catalog.PublishLayout(display.Id, index);
                _performDetail = $"{display.Name} · {layout.Name}";
                return true;
            }
            case ShowRundownKind.Media:
            {
                if (_session is null) return Block("no media session attached");
                var path = cue.MediaPath.Trim();
                if (path.Length == 0) return Block("no media path set");
                var entry = _session.Library.FirstOrDefault(item =>
                    string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(item.Label, path, StringComparison.OrdinalIgnoreCase));
                if (entry is null) return Block("clip not found in the media library");
                _session.Play(entry);
                _performDetail = entry.Label;
                return true;
            }
            case ShowRundownKind.LiveVideo:
            {
                if (_session is null) return Block("no media session attached");
                var source = cue.SourceName.Trim();
                if (source.Length == 0) return Block("no camera or source set");
                var entry = _session.Library.FirstOrDefault(item => item.IsCamera
                    && (string.Equals(item.Path, source, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(item.Label, source, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(item.CameraIndex.ToString(), source, StringComparison.OrdinalIgnoreCase)));
                if (entry is null) return Block("camera not found in the media library");
                _session.Play(entry);
                _performDetail = entry.Label;
                return true;
            }
            case ShowRundownKind.Lighting:
                if (_runtime is null) return Block("venue control is not open");
                if (cue.LightingCueId.Length == 0) return Block("no lighting cue set");
                return _runtime.StartLighting(cue.LightingCueId) || Block("lighting cue not found");
            case ShowRundownKind.Audio:
                if (_runtime is null) return Block("venue control is not open");
                if (cue.AudioCueId.Length == 0) return Block("no audio cue set");
                return _runtime.RunAudioCue(cue.AudioCueId) || Block("audio cue not found");
            case ShowRundownKind.VenueDevice:
                if (_runtime is null) return Block("venue control is not open");
                if (cue.DeviceId.Length == 0) return Block("no device set");
                return _runtime.SendDevice(cue.DeviceId, cue.Value) || Block("device not found");
            case ShowRundownKind.Moment:
                if (_runtime is null) return Block("venue control is not open");
                if (cue.MomentId.Length == 0) return Block("no moment set");
                return _runtime.FireMoment(cue.MomentId) || Block("moment not found");
            case ShowRundownKind.Wayfinding:
                if (_runtime is null) return Block("venue control is not open");
                if (cue.BoardId.Length == 0) return Block("no wayfinding board set");
                return _runtime.PublishWayfinding(cue.BoardId) || Block("board not found");
            case ShowRundownKind.Wait:
                return true;
            default:
                return Block("unsupported cue kind");
        }
    }

    /// <summary>Compact status for the Control Room card.</summary>
    public static string ControlRoomStatus(VenueStore store)
    {
        var state = store?.State;
        var lists = state?.ShowLists ?? [];
        if (lists.Count == 0) return "no rundowns";
        var active = lists.FirstOrDefault(list =>
            string.Equals(list.Id, state!.ActiveShowListId, StringComparison.OrdinalIgnoreCase)) ?? lists[0];
        return $"{lists.Count} rundown{(lists.Count == 1 ? "" : "s")} · {active.Name}: {active.Cues.Count} cue{(active.Cues.Count == 1 ? "" : "s")}";
    }
}
