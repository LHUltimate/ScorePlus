using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// The Transition Manager: every hand-over in the show in one window. Layout transitions are saved
/// per pair (A → B) instead of only per layout, state transitions are saved per state pair, and the
/// saved video transitions (with their mark in, cut beat and chroma keys) are listed and edited
/// here too. Built in the operator theme so it reads as part of the same workspace.
/// </summary>
public sealed class TransitionManagerWindow : Window
{
    readonly ScorebugCatalog _catalog;

    // ---------- layout pair editor ----------
    readonly ComboBox _pairFrom = Combo();
    readonly ComboBox _pairTo = Combo();
    readonly ComboBox _pairTransition = Combo();
    readonly TextBox _pairSeconds = Field("0.5");
    readonly Button _pairSave;
    readonly Button _pairCancel;
    readonly StackPanel _pairRows = new();
    readonly StackPanel _layoutDefaultRows = new();
    bool _pairEditing;
    string _pairEditFrom = "";
    string _pairEditTo = "";

    // ---------- state pair editor ----------
    readonly ComboBox _stateLayout = Combo();
    readonly ComboBox _stateFrom = Combo();
    readonly ComboBox _stateTo = Combo();
    readonly ComboBox _stateClip = Combo();
    readonly Button _stateSave;
    readonly Button _stateCancel;
    readonly StackPanel _stateRows = new();
    readonly StackPanel _stateLookRows = new();
    bool _stateEditing;
    string _stateEditLayout = "";
    string _stateEditFrom = "";
    string _stateEditTo = "";

    // ---------- video library ----------
    readonly StackPanel _videoRows = new();

    readonly TextBlock _status = new() { FontSize = 11, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
    string _transitionChoicesSignature = "";
    string _clipChoicesSignature = "";

    public TransitionManagerWindow(ScorebugCatalog catalog, GameEngine engine, string theme)
    {
        _catalog = catalog;
        _ = engine;
        _ = theme;

        Title = "ScorePlus — Transition Manager";
        Width = 980;
        Height = 820;
        MinWidth = 760;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Segoe UI");
        SetResourceReference(BackgroundProperty, "OperatorPanelBrush");
        SetResourceReference(ForegroundProperty, "OperatorTextBrush");

        var root = new DockPanel { Margin = new Thickness(16) };

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };
        DockPanel.SetDock(footer, Dock.Bottom);
        var close = ButtonAction("Close", (_, _) => Close());
        close.IsCancel = true;
        footer.Children.Add(close);
        root.Children.Add(footer);
        _status.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        _status.Opacity = 0.75;
        DockPanel.SetDock(_status, Dock.Top);
        root.Children.Add(_status);

        var body = new StackPanel();
        root.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = body
        });

        body.Children.Add(Heading("TRANSITION MANAGER"));
        body.Children.Add(Caption("Every hand-over in the show: a layout pair from A to B, a state pair from A to B, or a saved video transition with its mark in, cut beat and chroma keys. Edits save at once and travel with the show."));

        // ---------- layout transitions (A → B) ----------
        body.Children.Add(Section("LAYOUT TRANSITIONS — A → B"));
        body.Children.Add(Caption("A transition saved for a pair plays whenever that layout goes on air over the one named as From. It wins over the arriving layout's own Transition in strip."));
        var pairEditor = new Border { Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 8) };
        pairEditor.SetResourceReference(Border.BackgroundProperty, "OperatorSurfaceBrush");
        pairEditor.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        pairEditor.BorderThickness = new Thickness(1);
        pairEditor.CornerRadius = new CornerRadius(6);
        var pairGrid = new Grid();
        pairGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pairGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
        pairGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pairGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        pairGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        pairGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pairGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        pairGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _pairFrom.Margin = new Thickness(0, 0, 4, 0);
        _pairTo.Margin = new Thickness(0, 0, 4, 0);
        _pairTransition.Margin = new Thickness(0, 0, 4, 0);
        _pairSeconds.Margin = new Thickness(0, 0, 4, 0);
        _pairFrom.ToolTip = "The layout that is on air (A)";
        _pairTo.ToolTip = "The layout being taken (B)";
        _pairTransition.ToolTip = "A built-in transition, a saved clip or a saved video hand-over";
        _pairSeconds.ToolTip = "Seconds for a built-in transition. A clip uses its own length.";
        AddCell(pairGrid, Muted("FROM (A)"), 0, 0);
        AddCell(pairGrid, Muted(""), 1, 0);
        AddCell(pairGrid, Muted("TO (B)"), 2, 0);
        AddCell(pairGrid, Muted("TRANSITION"), 3, 0);
        AddCell(pairGrid, Muted("SECONDS"), 4, 0);
        AddCell(pairGrid, _pairFrom, 0, 1);
        AddCell(pairGrid, Muted("→"), 1, 1);
        AddCell(pairGrid, _pairTo, 2, 1);
        var pickRow = new DockPanel { Margin = new Thickness(0, 0, 4, 0) };
        pickRow.Children.Add(_pairTransition);
        Grid.SetColumnSpan(pickRow, 2);
        AddCell(pairGrid, pickRow, 3, 1, 2);
        AddCell(pairGrid, _pairSeconds, 5, 1);
        pairEditor.Child = pairGrid;
        var pairButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        _pairSave = ButtonAction("Create layout transition", SavePair_Click);
        _pairSave.IsDefault = false;
        _pairCancel = ButtonAction("Cancel", (_, _) => CancelPairEdit());
        _pairCancel.Visibility = Visibility.Collapsed;
        pairButtons.Children.Add(_pairSave);
        pairButtons.Children.Add(_pairCancel);
        var pairEditorHost = new StackPanel();
        pairEditorHost.Children.Add(pairEditor);
        pairEditorHost.Children.Add(pairButtons);
        body.Children.Add(pairEditorHost);
        body.Children.Add(_pairRows);
        body.Children.Add(Muted("Layout defaults (the Transition in strip in Display Studio):"));
        var defaultsHost = new Border { Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 4, 0, 12) };
        defaultsHost.SetResourceReference(Border.BackgroundProperty, "OperatorSurfaceBrush");
        defaultsHost.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        defaultsHost.BorderThickness = new Thickness(1);
        defaultsHost.CornerRadius = new CornerRadius(6);
        defaultsHost.Child = _layoutDefaultRows;
        body.Children.Add(defaultsHost);

        // ---------- state transitions (A → B) ----------
        body.Children.Add(Section("STATE TRANSITIONS — A → B"));
        body.Children.Add(Caption("A hand-over saved for a state pair plays when the From state is on air and the To state is taken. \"State's own hand-over\" removes the pair so the arriving state's own transition is used."));
        var stateEditor = new Border { Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 8) };
        stateEditor.SetResourceReference(Border.BackgroundProperty, "OperatorSurfaceBrush");
        stateEditor.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        stateEditor.BorderThickness = new Thickness(1);
        stateEditor.CornerRadius = new CornerRadius(6);
        var stateGrid = new Grid();
        stateGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        stateGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        stateGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        stateGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
        stateGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        stateGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _stateLayout.Margin = new Thickness(0, 0, 4, 0);
        _stateFrom.Margin = new Thickness(0, 0, 4, 0);
        _stateTo.Margin = new Thickness(0, 0, 4, 0);
        _stateLayout.ToolTip = "The layout whose states are being joined";
        _stateFrom.ToolTip = "The state on air (A)";
        _stateTo.ToolTip = "The state being taken (B)";
        _stateClip.ToolTip = "The animation this pair plays";
        AddCell(stateGrid, Muted("LAYOUT"), 0, 0);
        AddCell(stateGrid, Muted("FROM STATE (A)"), 1, 0);
        AddCell(stateGrid, Muted("TO STATE (B)"), 2, 0);
        AddCell(stateGrid, Muted("TRANSITION"), 3, 0);
        AddCell(stateGrid, _stateLayout, 0, 1);
        AddCell(stateGrid, _stateFrom, 1, 1);
        AddCell(stateGrid, _stateTo, 2, 1);
        AddCell(stateGrid, _stateClip, 3, 1);
        stateEditor.Child = stateGrid;
        var stateButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        _stateSave = ButtonAction("Create state transition", SaveState_Click);
        _stateCancel = ButtonAction("Cancel", (_, _) =>
        {
            _stateEditing = false;
            _stateCancel.Visibility = Visibility.Collapsed;
            _stateSave.Content = "Create state transition";
        });
        _stateCancel.Visibility = Visibility.Collapsed;
        stateButtons.Children.Add(_stateSave);
        stateButtons.Children.Add(_stateCancel);
        var stateEditorHost = new StackPanel();
        stateEditorHost.Children.Add(stateEditor);
        stateEditorHost.Children.Add(stateButtons);
        body.Children.Add(stateEditorHost);
        body.Children.Add(_stateRows);
        body.Children.Add(Muted("State looks and their own hand-overs (edited in Display Studio):"));
        var looksHost = new Border { Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 4, 0, 12) };
        looksHost.SetResourceReference(Border.BackgroundProperty, "OperatorSurfaceBrush");
        looksHost.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        looksHost.BorderThickness = new Thickness(1);
        looksHost.CornerRadius = new CornerRadius(6);
        looksHost.Child = _stateLookRows;
        body.Children.Add(looksHost);

        // ---------- video transitions ----------
        body.Children.Add(Section("VIDEO TRANSITIONS — MARK IN, CUT AND KEYS"));
        body.Children.Add(Caption("A video hand-over plays over the outgoing picture. Attach it to the whole frame, a specific object, or a source; edit its mark in, the beat the new layout cuts in underneath and its chroma keys in the video transition editor."));
        var videoButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        var newVideo = ButtonAction("New video transition…", (_, _) =>
        {
            if (VideoTransitionWindow.Create(this, _catalog)) RefreshRows();
        });
        videoButtons.Children.Add(newVideo);
        videoButtons.Children.Add(ButtonAction("New video animation…", (_, _) =>
        {
            if (VideoTransitionWindow.CreateAnimation(this, _catalog)) RefreshRows();
        }));
        body.Children.Add(videoButtons);
        body.Children.Add(_videoRows);

        Content = root;

        _pairFrom.ItemsSource = LayoutPicks();
        _pairTo.ItemsSource = LayoutPicks();
        _pairFrom.SelectedIndex = 0;
        _pairTo.SelectedIndex = Math.Min(1, _pairTo.Items.Count - 1);
        _stateLayout.ItemsSource = LayoutPicks();
        _stateLayout.SelectionChanged += (_, _) => FillStatePickers();
        RefreshChoiceLists(force: true);
        _stateLayout.SelectedIndex = 0;
        FillStatePickers();

        _catalog.Changed += OnCatalogChanged;
        Closed += (_, _) => _catalog.Changed -= OnCatalogChanged;
        RefreshRows();
    }

    void OnCatalogChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(RefreshRows); return; }
        if (!IsLoaded) return;
        RefreshChoiceLists(force: false);
        RefreshRows();
    }

    // ---------- pickers ----------

    List<LayoutPick> LayoutPicks()
    {
        var picks = new List<LayoutPick>();
        foreach (var display in _catalog.Displays)
            foreach (var layout in display.Layouts)
                picks.Add(new LayoutPick(layout.Id, $"{display.Name} · {layout.Name}"));
        return picks;
    }

    void RefreshChoiceLists(bool force)
    {
        var layoutSignature = string.Join("|", LayoutPicks().Select(pick => $"{pick.Id}:{pick.Label}"));
        if (force || !string.Equals(layoutSignature, _layoutPickerSignature))
        {
            _layoutPickerSignature = layoutSignature;
            var from = _pairFrom.SelectedItem as LayoutPick;
            var to = _pairTo.SelectedItem as LayoutPick;
            var stateLayout = _stateLayout.SelectedItem as LayoutPick;
            var layouts = LayoutPicks();
            _pairFrom.ItemsSource = layouts;
            _pairTo.ItemsSource = layouts.Select(pick => new LayoutPick(pick.Id, pick.Label)).ToList();
            _stateLayout.ItemsSource = layouts.Select(pick => new LayoutPick(pick.Id, pick.Label)).ToList();
            _pairFrom.SelectedItem = layouts.FirstOrDefault(pick => pick.Id == from?.Id) ?? layouts.FirstOrDefault();
            _pairTo.SelectedItem = _pairTo.Items.OfType<LayoutPick>().FirstOrDefault(pick => pick.Id == to?.Id)
                ?? _pairTo.Items.OfType<LayoutPick>().ElementAtOrDefault(Math.Min(1, _pairTo.Items.Count - 1));
            _stateLayout.SelectedItem = _stateLayout.Items.OfType<LayoutPick>().FirstOrDefault(pick => pick.Id == stateLayout?.Id)
                ?? _stateLayout.Items.OfType<LayoutPick>().FirstOrDefault();
        }

        var transitionSignature = string.Join("|", TransitionChoices().Select(pick => pick.Label));
        if (force || !string.Equals(transitionSignature, _transitionChoicesSignature))
        {
            _transitionChoicesSignature = transitionSignature;
            var selected = _pairTransition.SelectedItem as TransitionPick;
            var choices = TransitionChoices();
            _pairTransition.ItemsSource = choices;
            _pairTransition.SelectedItem = choices.FirstOrDefault(pick => pick.Label == selected?.Label)
                ?? choices.FirstOrDefault();
        }

        var clipSignature = string.Join("|", StateClipChoices().Select(pick => $"{pick.Label}:{pick.Clip?.Id}"));
        if (force || !string.Equals(clipSignature, _clipChoicesSignature))
        {
            _clipChoicesSignature = clipSignature;
            var selected = _stateClip.SelectedItem as StateClipChoice;
            var choices = StateClipChoices();
            _stateClip.ItemsSource = choices;
            _stateClip.SelectedItem = choices.FirstOrDefault(pick => pick.Label == selected?.Label)
                ?? choices.FirstOrDefault();
        }
    }

    string _layoutPickerSignature = "";

    List<TransitionPick> TransitionChoices()
    {
        var choices = new List<TransitionPick>();
        foreach (var transition in Enum.GetValues<LayoutTransition>())
            choices.Add(new TransitionPick(transition, null, null, LayoutMotion.PresetLabel(transition)));
        foreach (var clip in _catalog.Transitions)
            if (clip is { IsEmpty: false }) choices.Add(new TransitionPick(LayoutTransition.Fade, clip, null, $"Saved · {clip.Name}"));
        foreach (var video in _catalog.VideoTransitions)
            if (video is not null)
                choices.Add(new TransitionPick(LayoutTransition.Fade, null, video,
                    $"Video · {video.Name} · {VideoTransitionWindow.AttachmentLabel(video, _catalog)}"));
        foreach (var video in _catalog.VideoAnimations)
            if (video is not null)
                choices.Add(new TransitionPick(LayoutTransition.Fade, null, video,
                    $"Video animation · {video.Name} · {VideoTransitionWindow.AttachmentLabel(video, _catalog)}"));
        return choices;
    }

    List<StateClipChoice> StateClipChoices()
    {
        var choices = new List<StateClipChoice> { new("State's own hand-over", null) };
        foreach (var name in MotionClip.TransitionPresets)
            choices.Add(new StateClipChoice($"Preset · {name}", MotionClip.TransitionPreset(name)));
        foreach (var clip in _catalog.Transitions)
            if (clip is { IsEmpty: false }) choices.Add(new StateClipChoice($"Saved · {clip.Name}", clip.Snapshot()));
        foreach (var clip in _catalog.Animations)
            if (clip is { IsEmpty: false }) choices.Add(new StateClipChoice($"Animation · {clip.Name}", clip.Snapshot()));
        return choices;
    }

    void FillStatePickers()
    {
        if (_stateLayout is null) return;
        var layout = FindLayout((_stateLayout.SelectedItem as LayoutPick)?.Id);
        var picks = layout is null ? new List<StatePick>() : StatePicks(layout);
        var from = _stateFrom.SelectedItem as StatePick;
        var to = _stateTo.SelectedItem as StatePick;
        _stateFrom.ItemsSource = picks.Select(pick => new StatePick(pick.LayoutId, pick.Name, pick.Id)).ToList();
        _stateTo.ItemsSource = picks.Select(pick => new StatePick(pick.LayoutId, pick.Name, pick.Id)).ToList();
        _stateFrom.SelectedItem = _stateFrom.Items.OfType<StatePick>().FirstOrDefault(pick => pick.Id == from?.Id) ?? _stateFrom.Items.OfType<StatePick>().FirstOrDefault();
        _stateTo.SelectedItem = _stateTo.Items.OfType<StatePick>().FirstOrDefault(pick => pick.Id == to?.Id)
            ?? _stateTo.Items.OfType<StatePick>().ElementAtOrDefault(Math.Min(1, _stateTo.Items.Count - 1))
            ?? _stateTo.Items.OfType<StatePick>().FirstOrDefault();
    }

    static List<StatePick> StatePicks(ScorebugLayout layout)
    {
        var picks = new List<StatePick>
        {
            new(layout.Id, "Main", ScorebugLayout.MainStateId)
        };
        foreach (var state in layout.States)
            if (state is not null) picks.Add(new StatePick(layout.Id, state.Name, state.Id));
        return picks;
    }

    ScorebugLayout? FindLayout(string? id) => string.IsNullOrWhiteSpace(id)
        ? null
        : _catalog.Displays.SelectMany(display => display.Layouts)
            .FirstOrDefault(layout => string.Equals(layout.Id, id, StringComparison.OrdinalIgnoreCase));

    string LayoutName(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return "(removed layout)";
        foreach (var display in _catalog.Displays)
            foreach (var layout in display.Layouts)
                if (string.Equals(layout.Id, id, StringComparison.OrdinalIgnoreCase)) return $"{display.Name} · {layout.Name}";
        return "(removed layout)";
    }

    string PairAttachmentLabel(LayoutTransitionRule rule)
    {
        if (rule.VideoAttachment == VideoAttachmentKind.Tag && !string.IsNullOrWhiteSpace(rule.VideoTargetTag))
            return $" · source {rule.VideoTargetTag}";
        if (rule.VideoAttachment == VideoAttachmentKind.Object && !string.IsNullOrWhiteSpace(rule.VideoTargetElementId))
        {
            var layout = _catalog.FindLayout(rule.VideoTargetLayoutId);
            var element = layout?.Elements.FirstOrDefault(item =>
                string.Equals(item.Id, rule.VideoTargetElementId, StringComparison.OrdinalIgnoreCase));
            return $" · object {element?.Name ?? rule.VideoTargetElementId}";
        }
        return " · whole frame";
    }

    static string StateNameOf(ScorebugLayout layout, string? stateId)
    {
        if (string.IsNullOrWhiteSpace(stateId) || string.Equals(stateId, ScorebugLayout.MainStateId, StringComparison.OrdinalIgnoreCase))
            return "Main";
        return layout.States.FirstOrDefault(state => string.Equals(state.Id, stateId, StringComparison.OrdinalIgnoreCase))?.Name ?? "(removed state)";
    }

    // ---------- layout pair editor ----------

    void SavePair_Click(object sender, RoutedEventArgs e)
    {
        if (_pairFrom.SelectedItem is not LayoutPick from || _pairTo.SelectedItem is not LayoutPick to)
        {
            _status.Text = "Choose both the From layout and the To layout.";
            return;
        }
        if (!double.TryParse(_pairSeconds.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var seconds))
            seconds = 0.5;
        seconds = Math.Clamp(seconds, 0, 5);
        var pick = _pairTransition.SelectedItem as TransitionPick ?? new TransitionPick(LayoutTransition.Fade, null, null, "Fade");
        var rule = new LayoutTransitionRule
        {
            FromLayoutId = from.Id,
            ToLayoutId = to.Id,
            Transition = pick.Transition,
            Seconds = seconds
        };
        if (pick.Clip is { } clip)
        {
            rule.Transition = LayoutTransition.Fade;
            rule.Clip = clip.Snapshot();
        }
        else if (pick.Video is { } video)
        {
            rule.VideoPath = video.Path;
            rule.VideoStartSeconds = video.MarkInSeconds;
            rule.VideoCutSeconds = video.CutSeconds;
            rule.VideoChromaKeys = video.ChromaKeys.Select(key => key.Copy()).ToList();
            rule.VideoChromaKeyColor = video.ChromaKeyColor;
            rule.VideoChromaKeyTolerance = video.ChromaKeyTolerance;
            rule.VideoAttachment = video.Attachment;
            rule.VideoTargetLayoutId = video.TargetLayoutId;
            rule.VideoTargetElementId = video.TargetElementId;
            rule.VideoTargetTag = video.Tag;
        }
        if (_pairEditing && (!string.Equals(_pairEditFrom, from.Id, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(_pairEditTo, to.Id, StringComparison.OrdinalIgnoreCase)))
            _catalog.RemoveLayoutTransition(_pairEditFrom, _pairEditTo);
        _catalog.SaveLayoutTransition(rule);
        var label = pick.Clip is { } chosen ? chosen.Name : pick.Video is { } chosenVideo ? chosenVideo.Name : LayoutMotion.PresetLabel(rule.Transition);
        _status.Text = $"Saved {LayoutName(from.Id)} → {LayoutName(to.Id)} · {label}.";
        _pairEditing = false;
        _pairEditFrom = "";
        _pairEditTo = "";
        _pairSave.Content = "Create layout transition";
        _pairCancel.Visibility = Visibility.Collapsed;
        RefreshRows();
    }

    void CancelPairEdit()
    {
        _pairEditing = false;
        _pairEditFrom = "";
        _pairEditTo = "";
        _pairSave.Content = "Create layout transition";
        _pairCancel.Visibility = Visibility.Collapsed;
    }

    void EditPair(LayoutTransitionRule rule)
    {
        _pairEditing = true;
        _pairEditFrom = rule.FromLayoutId;
        _pairEditTo = rule.ToLayoutId;
        _pairFrom.SelectedItem = _pairFrom.Items.OfType<LayoutPick>().FirstOrDefault(pick => string.Equals(pick.Id, rule.FromLayoutId, StringComparison.OrdinalIgnoreCase));
        _pairTo.SelectedItem = _pairTo.Items.OfType<LayoutPick>().FirstOrDefault(pick => string.Equals(pick.Id, rule.ToLayoutId, StringComparison.OrdinalIgnoreCase));
        TransitionPick? match = null;
        if (rule.Clip is { } clip)
            match = _pairTransition.Items.OfType<TransitionPick>().FirstOrDefault(pick => pick.Clip is not null
                && (string.Equals(pick.Clip.Id, clip.Id, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(pick.Clip.Name, clip.Name, StringComparison.OrdinalIgnoreCase)));
        if (match is null && !string.IsNullOrWhiteSpace(rule.VideoPath))
            match = _pairTransition.Items.OfType<TransitionPick>().FirstOrDefault(pick => pick.Video is not null
                && string.Equals(pick.Video.Path, rule.VideoPath, StringComparison.OrdinalIgnoreCase));
        match ??= _pairTransition.Items.OfType<TransitionPick>().FirstOrDefault(pick => pick.Clip is null && pick.Video is null && pick.Transition == rule.Transition);
        _pairTransition.SelectedItem = match ?? _pairTransition.Items.OfType<TransitionPick>().FirstOrDefault();
        _pairSeconds.Text = rule.Seconds.ToString("0.##", CultureInfo.CurrentCulture);
        _pairSave.Content = "Save layout transition";
        _pairCancel.Visibility = Visibility.Visible;
        _status.Text = $"Editing {LayoutName(rule.FromLayoutId)} → {LayoutName(rule.ToLayoutId)}.";
    }

    void RefreshRows()
    {
        RefreshPairRows();
        RefreshLayoutDefaultRows();
        RefreshStateRows();
        RefreshStateLookRows();
        RefreshVideoRows();
    }

    void RefreshPairRows()
    {
        if (_pairRows is null) return;
        _pairRows.Children.Clear();
        var rules = _catalog.LayoutTransitions.Where(rule => rule is not null).ToArray();
        if (rules.Length == 0)
        {
            _pairRows.Children.Add(Muted("No layout pairs yet. Pick From (A), To (B) and a transition above, then Create layout transition."));
            return;
        }
        foreach (var rule in rules)
        {
            var label = rule.Clip is { } clip ? $"Saved · {clip.Name}"
                : !string.IsNullOrWhiteSpace(rule.VideoPath)
                    ? $"Video · {Path.GetFileName(rule.VideoPath)}" + PairAttachmentLabel(rule)
                    : LayoutMotion.PresetLabel(rule.Transition);
            var seconds = rule.Clip is { } timed ? timed.TotalSeconds : rule.Seconds;
            var captured = rule;
            _pairRows.Children.Add(Row(
                $"{LayoutName(rule.FromLayoutId)}  →  {LayoutName(rule.ToLayoutId)}",
                $"{label} · {seconds:0.##}s",
                ("Edit…", () => EditPair(captured)),
                ("Delete", () =>
                {
                    _catalog.RemoveLayoutTransition(captured.FromLayoutId, captured.ToLayoutId);
                    _status.Text = $"Removed {LayoutName(captured.FromLayoutId)} → {LayoutName(captured.ToLayoutId)}.";
                })));
        }
    }

    void RefreshLayoutDefaultRows()
    {
        if (_layoutDefaultRows is null) return;
        _layoutDefaultRows.Children.Clear();
        foreach (var display in _catalog.Displays)
            foreach (var layout in display.Layouts)
            {
                var label = layout.TransitionClip is { Kind: MotionKind.Transition, IsEmpty: false } clip
                    ? $"Saved · {clip.Name}"
                    : !string.IsNullOrWhiteSpace(layout.TransitionVideoPath)
                        ? $"Video · {Path.GetFileName(layout.TransitionVideoPath)}"
                        : LayoutMotion.PresetLabel(layout.Transition);
                var seconds = layout.TransitionClip is { IsEmpty: false } timed ? timed.TotalSeconds : layout.TransitionSeconds;
                _layoutDefaultRows.Children.Add(PlainLine($"{display.Name} · {layout.Name}  →  {label} · {seconds:0.##}s"));
            }
    }

    // ---------- state pair editor ----------

    void SaveState_Click(object sender, RoutedEventArgs e)
    {
        if (_stateLayout.SelectedItem is not LayoutPick layoutPick || FindLayout(layoutPick.Id) is not { } layout)
        {
            _status.Text = "Choose a layout first.";
            return;
        }
        if (_stateFrom.SelectedItem is not StatePick from || _stateTo.SelectedItem is not StatePick to)
        {
            _status.Text = "Choose both the From state and the To state.";
            return;
        }
        if (string.Equals(from.Id, to.Id, StringComparison.OrdinalIgnoreCase))
        {
            _status.Text = "Pick two different states for the pair.";
            return;
        }
        var choice = _stateClip.SelectedItem as StateClipChoice ?? new StateClipChoice("State's own hand-over", null);
        var clip = choice.Clip?.Snapshot();
        var editing = _stateEditing;
        var editLayout = _stateEditLayout;
        var editFrom = _stateEditFrom;
        var editTo = _stateEditTo;
        _catalog.UpdateLayout(layout.Id, target =>
        {
            if (editing && (string.Equals(editLayout, layout.Id, StringComparison.OrdinalIgnoreCase)
                && (!string.Equals(editFrom, from.Id, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(editTo, to.Id, StringComparison.OrdinalIgnoreCase))))
                target.SetStateTransition(editFrom, editTo, null);
            target.SetStateTransition(from.Id, to.Id, clip);
        });
        _status.Text = clip is null
            ? $"Removed {layout.Name} · {from.Name} → {to.Name}; it uses the arriving state's own hand-over."
            : $"Saved {layout.Name} · {from.Name} → {to.Name} · {clip.Name}.";
        _stateEditing = false;
        _stateEditLayout = "";
        _stateEditFrom = "";
        _stateEditTo = "";
        _stateSave.Content = "Create state transition";
        _stateCancel.Visibility = Visibility.Collapsed;
        RefreshRows();
    }

    void EditStatePair(ScorebugLayout layout, StateTransitionRule rule)
    {
        _stateEditing = true;
        _stateEditLayout = layout.Id;
        _stateEditFrom = rule.FromStateId;
        _stateEditTo = rule.ToStateId;
        _stateLayout.SelectedItem = _stateLayout.Items.OfType<LayoutPick>()
            .FirstOrDefault(pick => string.Equals(pick.Id, layout.Id, StringComparison.OrdinalIgnoreCase));
        FillStatePickers();
        _stateFrom.SelectedItem = _stateFrom.Items.OfType<StatePick>()
            .FirstOrDefault(pick => string.Equals(pick.Id, rule.FromStateId, StringComparison.OrdinalIgnoreCase));
        _stateTo.SelectedItem = _stateTo.Items.OfType<StatePick>()
            .FirstOrDefault(pick => string.Equals(pick.Id, rule.ToStateId, StringComparison.OrdinalIgnoreCase));
        StateClipChoice? match = null;
        if (rule.Clip is { } clip)
            match = _stateClip.Items.OfType<StateClipChoice>().FirstOrDefault(choice => choice.Clip is not null
                && (string.Equals(choice.Clip.Id, clip.Id, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(choice.Clip.Name, clip.Name, StringComparison.OrdinalIgnoreCase)));
        _stateClip.SelectedItem = match ?? _stateClip.Items.OfType<StateClipChoice>().FirstOrDefault();
        _stateSave.Content = "Save state transition";
        _stateCancel.Visibility = Visibility.Visible;
        _status.Text = $"Editing {layout.Name} · {StateNameOf(layout, rule.FromStateId)} → {StateNameOf(layout, rule.ToStateId)}.";
    }

    void RefreshStateRows()
    {
        if (_stateRows is null) return;
        _stateRows.Children.Clear();
        var found = 0;
        foreach (var display in _catalog.Displays)
            foreach (var layout in display.Layouts)
                foreach (var rule in layout.StateTransitions ?? [])
                {
                    if (rule is null) continue;
                    found++;
                    var layoutCaptured = layout;
                    var ruleCaptured = rule;
                    var label = rule.Clip is { } clip ? $"{clip.Name} · {rule.Seconds:0.##}s" : "State's own hand-over";
                    _stateRows.Children.Add(Row(
                        $"{display.Name} · {layout.Name}  ·  {StateNameOf(layout, rule.FromStateId)}  →  {StateNameOf(layout, rule.ToStateId)}",
                        label,
                        ("Edit…", () => EditStatePair(layoutCaptured, ruleCaptured)),
                        ("Delete", () =>
                        {
                            _catalog.UpdateLayout(layoutCaptured.Id, target => target.SetStateTransition(ruleCaptured.FromStateId, ruleCaptured.ToStateId, null));
                            _status.Text = $"Removed {layoutCaptured.Name} · {StateNameOf(layoutCaptured, ruleCaptured.FromStateId)} → {StateNameOf(layoutCaptured, ruleCaptured.ToStateId)}.";
                        })));
                }
        if (found == 0)
            _stateRows.Children.Add(Muted("No state pairs yet. Pick a layout, a From state, a To state and an animation above."));
    }

    void RefreshStateLookRows()
    {
        if (_stateLookRows is null) return;
        _stateLookRows.Children.Clear();
        foreach (var display in _catalog.Displays)
            foreach (var layout in display.Layouts)
            {
                foreach (var state in StatePicks(layout))
                {
                    string label;
                    if (string.Equals(state.Id, ScorebugLayout.MainStateId, StringComparison.OrdinalIgnoreCase))
                        label = layout.TransitionClip is { Kind: MotionKind.Transition, IsEmpty: false } mainClip
                            ? $"Main's own arrival (when no pair transition is selected): {mainClip.Name}"
                            : !string.IsNullOrWhiteSpace(layout.TransitionVideoPath)
                                ? $"Main's own arrival (when no pair transition is selected): video {Path.GetFileName(layout.TransitionVideoPath)}"
                                : $"Main's own arrival (when no pair transition is selected): {LayoutMotion.PresetLabel(layout.Transition)} · {layout.TransitionSeconds:0.##}s";
                    else
                    {
                        var look = layout.StateFor(state.Id);
                        label = look?.TransitionClip is { Kind: MotionKind.Transition, IsEmpty: false } stateClip
                            ? $"{state.Name}'s own arrival (when no pair transition is selected): {stateClip.Name}"
                            : $"{state.Name}'s own arrival (when no pair transition is selected): {LayoutMotion.PresetLabel(look?.Transition ?? LayoutTransition.Fade)} · {(look?.Seconds ?? 0.35):0.##}s";
                    }
                    _stateLookRows.Children.Add(PlainLine($"{display.Name} · {layout.Name}  ·  {label}"));
                }
            }
    }

    // ---------- video library ----------

    void RefreshVideoRows()
    {
        if (_videoRows is null) return;
        _videoRows.Children.Clear();
        var entries = _catalog.VideoTransitions.Where(entry => entry is not null).ToArray();
        if (entries.Length == 0)
        {
            _videoRows.Children.Add(Muted("No video transitions yet. Make one from a clip to set its mark in, cut beat and chroma keys."));
            return;
        }
        foreach (var entry in entries)
        {
            var captured = entry;
            var keys = entry.ChromaKeys?.Count(key => key is not null && key.IsKeyed) ?? 0;
            _videoRows.Children.Add(Row(
                captured.Name,
                $"{captured.FileLabel} · mark in {captured.MarkInSeconds:0.##}s · cut {captured.CutSeconds:0.##}s · {keys} chroma key{(keys == 1 ? "" : "s")} · {VideoTransitionWindow.AttachmentLabel(captured, _catalog)}",
                ("Edit mark in, cut, keys…", () =>
                {
                    if (VideoTransitionWindow.Create(this, _catalog, null, captured)) RefreshRows();
                }),
                ("Delete", () =>
                {
                    var answer = MessageBox.Show(this, $"Delete “{captured.Name}” from the transition library?", "Video transition",
                        MessageBoxButton.OKCancel, MessageBoxImage.Warning);
                    if (answer != MessageBoxResult.OK) return;
                    _catalog.RemoveVideoTransition(captured.Id);
                    RefreshRows();
                })));
        }
    }

    // ---------- small UI builders ----------

    FrameworkElement Row(string title, string detail, params (string Label, System.Action Click)[] actions)
    {
        var row = new Border
        {
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 0, 6)
        };
        row.SetResourceReference(Border.BackgroundProperty, "OperatorSurfaceBrush");
        row.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        var line = new DockPanel { LastChildFill = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(buttons, Dock.Right);
        line.Children.Add(buttons);
        foreach (var (label, click) in actions)
        {
            var button = ButtonAction(label, (_, _) => click());
            buttons.Children.Add(button);
        }
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeights.SemiBold };
        name.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        text.Children.Add(name);
        var info = new TextBlock { Text = detail, FontSize = 10, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis };
        info.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        text.Children.Add(info);
        line.Children.Add(text);
        row.Child = line;
        return row;
    }

    static TextBlock PlainLine(string text)
    {
        var block = new TextBlock
        {
            Text = text, FontSize = 11, Margin = new Thickness(0, 2, 0, 2), TextWrapping = TextWrapping.Wrap
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        block.Opacity = 0.85;
        return block;
    }

    static TextBlock Heading(string text)
    {
        var block = new TextBlock { Text = text, FontSize = 18, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 4) };
        block.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        return block;
    }

    static TextBlock Section(string text)
    {
        var block = new TextBlock
        {
            Text = text, FontSize = 11, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 8, 0, 4)
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        return block;
    }

    static TextBlock Caption(string text)
    {
        var block = new TextBlock
        {
            Text = text, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8)
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        block.Opacity = 0.75;
        return block;
    }

    static TextBlock Muted(string text)
    {
        var block = new TextBlock { Text = text, FontSize = 10, Opacity = 0.7, Margin = new Thickness(0, 2, 0, 2) };
        block.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        return block;
    }

    static ComboBox Combo()
    {
        var box = new ComboBox { MinHeight = 28, FontSize = 11, Margin = new Thickness(0, 0, 0, 0) };
        box.SetResourceReference(BackgroundProperty, "OperatorInputBrush");
        box.SetResourceReference(ForegroundProperty, "OperatorTextBrush");
        box.SetResourceReference(BorderBrushProperty, "OperatorBorderBrush");
        return box;
    }

    static TextBox Field(string text)
    {
        var box = new TextBox
        {
            Text = text, MinHeight = 28, Padding = new Thickness(6, 3, 6, 3), FontSize = 11
        };
        box.SetResourceReference(BackgroundProperty, "OperatorInputBrush");
        box.SetResourceReference(ForegroundProperty, "OperatorTextBrush");
        box.SetResourceReference(BorderBrushProperty, "OperatorBorderBrush");
        box.SetResourceReference(TextBoxBase.CaretBrushProperty, "OperatorTextBrush");
        return box;
    }

    static Button ButtonAction(string text, RoutedEventHandler click)
    {
        var button = new Button
        {
            Content = text, MinHeight = 28, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(6, 0, 0, 0),
            FontSize = 11, FontWeight = FontWeights.SemiBold, Cursor = Cursors.Hand
        };
        button.SetResourceReference(BackgroundProperty, "OperatorSurfaceBrush");
        button.SetResourceReference(ForegroundProperty, "OperatorTextBrush");
        button.SetResourceReference(BorderBrushProperty, "OperatorBorderBrush");
        button.Click += click;
        return button;
    }

    static void AddCell(Grid grid, FrameworkElement element, int column, int row, int span = 1)
    {
        Grid.SetColumn(element, column);
        Grid.SetRow(element, row);
        if (span > 1) Grid.SetColumnSpan(element, span);
        grid.Children.Add(element);
    }

    // ---------- picker records ----------

    sealed record LayoutPick(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record StatePick(string LayoutId, string Name, string Id)
    {
        public override string ToString() => Name;
    }

    sealed record TransitionPick(LayoutTransition Transition, MotionClip? Clip, VideoTransition? Video, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record StateClipChoice(string Label, MotionClip? Clip)
    {
        public override string ToString() => Label;
    }
}
