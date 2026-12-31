using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// The node editor for a display's automation rules. The graph is deliberately three columns:
/// a trigger on the left, conditions in the middle, and the actions they fire on the right.
/// Every edit is saved immediately and evaluated against the published state, so the audience
/// window is a live test bed while the operator works.
/// </summary>
public sealed class AutomationWindow : Window
{
    static readonly Brush PanelBrush = Frozen(Color.FromRgb(21, 29, 39));
    static readonly Brush PanelBrushSoft = Frozen(Color.FromRgb(17, 24, 33));
    static readonly Brush EdgeBrush = Frozen(Color.FromRgb(45, 57, 72));
    static readonly Brush TextBrush = Frozen(Color.FromRgb(223, 231, 240));
    static readonly Brush MutedBrush = Frozen(Color.FromRgb(147, 160, 178));
    static readonly Brush AccentBrush = Frozen(Color.FromRgb(56, 215, 163));
    static readonly Brush ConditionBrush = Frozen(Color.FromRgb(98, 168, 255));
    static readonly Brush ActionBrush = Frozen(Color.FromRgb(255, 184, 107));
    static readonly Brush DangerBrush = Frozen(Color.FromRgb(255, 91, 91));

    readonly ScorebugCatalog _catalog;
    readonly GameEngine _engine;
    readonly GameEngine? _liveEngine;
    readonly string _theme;
    readonly string _displayId;
    readonly string _layoutId;
    readonly AutomationRuntime? _runtime;
    readonly AutomationScope _scope = AutomationScope.Layout;

    /// <summary>True when a rule belongs on this page: same scope, and for a layout the same layout.</summary>
    bool Belongs(AutomationRule rule) => rule.Scope == _scope
        && (_scope != AutomationScope.Layout
            || string.Equals(rule.LayoutId, _layoutId, StringComparison.OrdinalIgnoreCase));
    readonly List<AutomationRule> _rules = [];
    readonly ListBox _ruleList = new();
    readonly Canvas _graph = new();
    readonly TextBlock _graphHint = new();
    readonly TextBlock _status = new();
    readonly TextBlock _displayLabel = new();
    readonly bool _embedded;
    AutomationRule? _selected;
    bool _building;
    bool _refreshingList;
    FrameworkElement? _detachedView;

    public AutomationWindow(ScorebugCatalog catalog, GameEngine engine, string theme, string? displayId,
        AutomationRuntime? runtime, GameEngine? liveEngine = null, bool embedded = false, string? layoutId = null,
        AutomationScope scope = AutomationScope.Layout)
    {
        _scope = scope;
        _embedded = embedded;
        _catalog = catalog;
        _engine = engine;
        _liveEngine = liveEngine;
        _theme = theme;
        _runtime = runtime;
        var display = catalog.FindDisplay(displayId) ?? catalog.ActiveDisplay;
        _displayId = display.Id;
        var layout = display.Layouts.FirstOrDefault(candidate =>
                         string.Equals(candidate.Id, layoutId, StringComparison.OrdinalIgnoreCase))
                     ?? display.Layouts.FirstOrDefault();
        _layoutId = layout?.Id ?? "";
        // Legacy rules had no layout scope. Adopt them into the layout whose editor is opened first,
        // then every layout keeps its own separate list from here on.
        var all = display.Automations;
        if (_scope == AutomationScope.Layout && all.Any(rule => rule.Scope == AutomationScope.Layout
                && string.IsNullOrWhiteSpace(rule.LayoutId)) && _layoutId.Length > 0)
        {
            foreach (var rule in all.Where(rule => rule.Scope == AutomationScope.Layout
                         && string.IsNullOrWhiteSpace(rule.LayoutId)))
                rule.LayoutId = _layoutId;
            catalog.UpdateAutomations(_displayId, all);
        }
        // Each page owns its own slice: a media rule is never listed on a layout's page, and a
        // layout's rules never appear beside the macro rules.
        _rules.AddRange(all.Where(Belongs).Select(rule => rule.Copy()));
        _selected = _rules.FirstOrDefault();

        Title = scope switch
        {
            AutomationScope.Media => "Media Conditionals",
            AutomationScope.Macro => "Macro Conditionals",
            _ => "Layout Conditionals"
        };
        Width = 1280;
        Height = 780;
        MinWidth = 900;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(12, 17, 23));
        FontFamily = new FontFamily("Segoe UI");
        Content = BuildRoot();
        ThemeManager.Apply(this, theme);
        Loaded += (_, _) =>
        {
            RefreshRuleList();
            RefreshGraph();
        };
    }

    /// <summary>The local draft graph, exposed so tests can add a rule without driving the list box.</summary>
    public IReadOnlyList<AutomationRule> Rules => _rules;

    /// <summary>
    /// Returns the editor as a normal element so the main window can host it in a tab. The window
    /// itself is never shown; its content keeps the same live graph and command handlers.
    /// </summary>
    public FrameworkElement DetachEditor()
    {
        var view = (FrameworkElement)Content;
        Content = null;
        _detachedView = view;
        RefreshEditor();
        // The graph lives inside a ScrollViewer template, which does not exist until the host
        // arranges the view. Repaint once it loads so the canvas and rebuilt cards pick up the
        // light theme instead of keeping their build-time navy.
        view.Loaded += (_, _) => ThemeManager.ApplyTo(view, _theme);
        return view;
    }

    /// <summary>Re-reads the display's rules after the tab is revealed or the game changed.</summary>
    public void RefreshEditor()
    {
        RefreshRuleList();
        RefreshGraph();
        // The tab host has no Window Loaded event to trigger ThemeManager's normal pass. Repaint
        // the detached editor, including graph cards rebuilt after an edit, with the saved theme.
        if (_embedded && _detachedView is not null) ThemeManager.ApplyTo(_detachedView, _theme);
    }

    public AutomationRule? SelectedRule => _selected;

    public string DisplayId => _displayId;

    Grid BuildRoot()
    {
        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(252) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var rail = new Border
        {
            Background = PanelBrushSoft,
            BorderBrush = EdgeBrush,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Padding = new Thickness(14, 16, 14, 12)
        };
        var railStack = new DockPanel();
        var header = new StackPanel();
        header.Children.Add(new TextBlock { Text = "CONDITIONALS", FontWeight = FontWeights.Bold, FontSize = 12, Foreground = AccentBrush });
        var display = _catalog.FindDisplay(_displayId);
        var layout = display?.Layouts.FirstOrDefault(candidate => string.Equals(candidate.Id, _layoutId, StringComparison.OrdinalIgnoreCase));
        _displayLabel.Text = display is null ? "Program" : $"{display.Name} · {layout?.Name ?? "Layout"}";
        _displayLabel.FontSize = 18;
        _displayLabel.FontWeight = FontWeights.Bold;
        _displayLabel.Foreground = TextBrush;
        _displayLabel.Margin = new Thickness(0, 3, 0, 3);
        header.Children.Add(_displayLabel);
        header.Children.Add(new TextBlock
        {
            Text = "Conditions decide when actions fire. A condition marked “Wait until” holds the rule after it matches, then its “After Wait” actions run.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 10,
            Foreground = MutedBrush,
            Margin = new Thickness(0, 0, 0, 12)
        });
        DockPanel.SetDock(header, Dock.Top);
        railStack.Children.Add(header);

        var io = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 4) };
        io.Children.Add(SmallButton("Export…", (_, _) => ExportRules()));
        io.Children.Add(SmallButton("Import…", (_, _) => ImportRules()));
        DockPanel.SetDock(io, Dock.Bottom);
        railStack.Children.Add(io);

        var buttons = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 8) };
        buttons.Children.Add(SmallButton("New", (_, _) => AddRule()));
        buttons.Children.Add(SmallButton("Copy", (_, _) => DuplicateRule()));
        buttons.Children.Add(SmallButton("Delete", (_, _) => DeleteRule()));
        DockPanel.SetDock(buttons, Dock.Bottom);
        railStack.Children.Add(buttons);

        var test = SmallButton("Test against current game", (_, _) => TestRules());
        test.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(test, Dock.Bottom);
        railStack.Children.Add(test);

        _ruleList.DisplayMemberPath = "Name";
        _ruleList.SelectionChanged += RuleList_SelectionChanged;
        _ruleList.Margin = new Thickness(0, 0, 0, 8);
        _ruleList.FontSize = 12;
        _ruleList.BorderBrush = EdgeBrush;
        _ruleList.Background = PanelBrush;
        _ruleList.PreviewMouseWheel += (_, e) =>
        {
            var viewer = FindScrollViewer(_ruleList);
            if (viewer is null) return;
            var canScroll = viewer.ScrollableHeight > 0.5
                && (e.Delta < 0 ? viewer.VerticalOffset < viewer.ScrollableHeight : viewer.VerticalOffset > 0);
            if (canScroll) return;
            e.Handled = true;
        };
        railStack.Children.Add(_ruleList);
        rail.Child = railStack;
        root.Children.Add(rail);

        var workspace = new Grid();
        workspace.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        workspace.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        workspace.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var toolbar = new DockPanel { Margin = new Thickness(16, 12, 16, 8) };
        var addButtons = new StackPanel { Orientation = Orientation.Horizontal };
        addButtons.Children.Add(ToolbarButton("+ Condition", (_, _) => AddCondition()));
        addButtons.Children.Add(ToolbarButton("+ Action", (_, _) => AddAction()));
        addButtons.Children.Add(ToolbarButton("+ Rule", (_, _) => AddRule()));
        toolbar.Children.Add(addButtons);
        var close = new Button
        {
            Content = "Done",
            MinHeight = 32,
            Padding = new Thickness(14, 4, 14, 4),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        close.Click += (_, _) => Close();
        close.Visibility = _embedded ? Visibility.Collapsed : Visibility.Visible;
        DockPanel.SetDock(close, Dock.Right);
        toolbar.Children.Add(close);
        workspace.Children.Add(toolbar);

        _graph.Width = 1040;
        _graph.Height = 560;
        _graph.Background = new SolidColorBrush(Color.FromRgb(10, 15, 21));
        _graph.ClipToBounds = false;
        var scroll = new ScrollViewer
        {
            Content = _graph,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(16, 0, 16, 0),
            // Let the themed window show around the graph; inheriting the build-time navy here
            // left a dark frame around a light-theme canvas.
            Background = Brushes.Transparent
        };
        Grid.SetRow(scroll, 1);
        workspace.Children.Add(scroll);

        var footer = new Border
        {
            Background = PanelBrushSoft,
            BorderBrush = EdgeBrush,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(16, 7, 16, 7)
        };
        _status.Text = "Every edit saves immediately. Rules run against the published values, not the staged preview.";
        _status.Foreground = MutedBrush;
        _status.FontSize = 10;
        footer.Child = _status;
        Grid.SetRow(footer, 2);
        workspace.Children.Add(footer);

        _graphHint.Text = "No rules yet. Select “+ Rule” to create one.";
        _graphHint.Foreground = MutedBrush;
        _graphHint.FontSize = 15;
        _graphHint.HorizontalAlignment = HorizontalAlignment.Center;
        _graphHint.VerticalAlignment = VerticalAlignment.Center;
        workspace.Children.Add(_graphHint);
        Grid.SetRow(_graphHint, 1);

        Grid.SetColumn(workspace, 1);
        root.Children.Add(workspace);
        return root;
    }

    static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is ScrollViewer viewer) return viewer;
            if (FindScrollViewer(child) is { } nested) return nested;
        }
        return null;
    }

    Button SmallButton(string text, RoutedEventHandler click)
    {
        var button = new Button { Content = text, FontSize = 10, Padding = new Thickness(5, 4, 5, 4), Margin = new Thickness(2) };
        button.Click += click;
        return button;
    }

    Button ToolbarButton(string text, RoutedEventHandler click)
    {
        var button = new Button { Content = text, FontSize = 11, MinHeight = 30, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 0) };
        button.Click += click;
        return button;
    }

    public AutomationRule AddRule() => CreateRule(withExample: true);

    AutomationRule CreateRule(bool withExample)
    {
        var rule = new AutomationRule { Name = $"Rule {_rules.Count + 1}", Scope = _scope };
        if (withExample)
        {
            rule.Conditions.Add(new AutomationCondition
            {
                Field = AutomationField.PlayClock,
                Operator = AutomationOperator.Less,
                Value = 5
            });
            // A new rule starts with the action its page is about: a color change on a layout,
            // a media cue on the media page, a macro on the macro page.
            if (_scope == AutomationScope.Media)
                rule.Actions.Add(new AutomationAction
                {
                    Kind = AutomationActionKind.MediaOnAir,
                    Value = PreferencesStore.Load().Media?.FirstOrDefault()?.Path ?? ""
                });
            else if (_scope == AutomationScope.Macro)
                rule.Actions.Add(new AutomationAction
                {
                    Kind = AutomationActionKind.RunMacro,
                    Value = _engine.State.Macros?.FirstOrDefault()?.Id ?? ""
                });
            else
            {
                var layout = _catalog.FindDisplay(_displayId)?.Layouts.FirstOrDefault(candidate => string.Equals(candidate.Id, _layoutId, StringComparison.OrdinalIgnoreCase));
                var target = layout?.Elements.FirstOrDefault(element => element.Kind == ScorebugElementKind.Text) ?? layout?.Elements.FirstOrDefault();
                rule.Actions.Add(new AutomationAction
                {
                    Kind = AutomationActionKind.SetTextColor,
                    LayoutId = layout?.Id ?? "",
                    ElementId = target?.Id ?? "",
                    Value = "#FFFF3B30"
                });
            }
        }
        _rules.Add(rule);
        _selected = rule;
        Persist();
        RefreshRuleList();
        RefreshGraph();
        return rule;
    }

    public void DuplicateRule()
    {
        if (_selected is null) return;
        var copy = _selected.Copy();
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Name = $"{_selected.Name} copy";
        _rules.Insert(_rules.IndexOf(_selected) + 1, copy);
        _selected = copy;
        Persist();
        RefreshRuleList();
        RefreshGraph();
    }

    public void DeleteRule()
    {
        if (_selected is null) return;
        var index = _rules.IndexOf(_selected);
        _rules.Remove(_selected);
        _selected = _rules.Count == 0 ? null : _rules[Math.Clamp(index, 0, _rules.Count - 1)];
        Persist();
        RefreshRuleList();
        RefreshGraph();
    }

    public void AddCondition()
    {
        if (_selected is null) CreateRule(withExample: false);
        if (_selected is null) return;
        _selected.Conditions.Add(new AutomationCondition { Field = AutomationField.PlayClock, Operator = AutomationOperator.Less, Value = 5 });
        Persist();
        RefreshGraph();
    }

    public void AddAction()
    {
        if (_selected is null) CreateRule(withExample: false);
        if (_selected is null) return;
        var layout = _catalog.FindDisplay(_displayId)?.Layouts.FirstOrDefault(candidate => string.Equals(candidate.Id, _layoutId, StringComparison.OrdinalIgnoreCase));
        var target = layout?.Elements.FirstOrDefault();
        _selected.Actions.Add(new AutomationAction
        {
            Kind = AutomationActionKind.SetTextColor,
            LayoutId = layout?.Id ?? "",
            ElementId = target?.Id ?? "",
            Value = "#FFFF3B30"
        });
        Persist();
        RefreshGraph();
    }

    void SaveSelected() => Persist();

    void ExportRules()
    {
        var display = _catalog.FindDisplay(_displayId);
        var dialog = new SaveFileDialog
        {
            Title = "Export conditionals",
            Filter = "ScorePlus Rule (*.spr)|*.spr",
            DefaultExt = RuleFiles.Extension,
            AddExtension = true,
            FileName = $"{SafeName(display?.Name ?? "Program")} rules"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            RuleFiles.Save(dialog.FileName, _rules);
            _status.Text = $"Exported {_rules.Count} rule{(_rules.Count == 1 ? "" : "s")} to {System.IO.Path.GetFileName(dialog.FileName)}.";
        }
        catch (Exception ex)
        {
            NoticeWindow.Tell(this, "Rules not exported", ex.Message, warning: true);
        }
    }

    void ImportRules()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import conditionals",
            Filter = "ScorePlus Rule (*.spr)|*.spr|All files (*.*)|*.*",
            DefaultExt = RuleFiles.Extension,
            CheckFileExists = true,
            Multiselect = true
        };
        if (dialog.ShowDialog(this) != true) return;

        var imported = new List<AutomationRule>();
        foreach (var path in dialog.FileNames)
        {
            var batch = RuleFiles.Load(path);
            if (batch is null) continue;
            foreach (var rule in batch)
            {
                // A second import must create independent rules, never overwrite an existing one.
                rule.Id = Guid.NewGuid().ToString("N");
                rule.LayoutId = _layoutId;
                _rules.Add(rule);
                imported.Add(rule);
            }
        }
        if (imported.Count == 0)
        {
            NoticeWindow.Tell(this, "No rules found", "Those files are not ScorePlus Rule (.spr) bundles, or they are damaged.", warning: true);
            return;
        }
        _selected = imported[0];
        Persist();
        RefreshRuleList();
        RefreshGraph();
        _status.Text = $"Imported {imported.Count} rule{(imported.Count == 1 ? "" : "s")}; saved with “{_catalog.FindDisplay(_displayId)?.Name}”.";
    }

    static string SafeName(string name)
    {
        foreach (var invalid in System.IO.Path.GetInvalidFileNameChars()) name = name.Replace(invalid, '-');
        return string.IsNullOrWhiteSpace(name) ? "Program" : name.Trim();
    }

    void Persist()
    {
        if (_building) return;
        // Keep every other page's rules intact: this editor owns one scope, and for a layout page
        // only that layout's slice of it.
        var display = _catalog.FindDisplay(_displayId);
        var merged = (display?.Automations ?? [])
            .Where(rule => !Belongs(rule))
            .Select(rule => rule.Copy())
            .ToList();
        foreach (var rule in _rules)
        {
            rule.Scope = _scope;
            rule.LayoutId = _scope == AutomationScope.Layout ? _layoutId : "";
        }
        merged.AddRange(_rules.Select(rule => rule.Copy()));
        _catalog.UpdateAutomations(_displayId, merged);
        _status.Text = $"{_rules.Count} rule{(_rules.Count == 1 ? "" : "s")} · {_catalog.FindDisplay(_displayId)?.Layouts.FirstOrDefault(layout => string.Equals(layout.Id, _layoutId, StringComparison.OrdinalIgnoreCase))?.Name} · {_runtime?.ActiveRuleCount ?? 0} active right now";
    }

    void RefreshRuleList()
    {
        _refreshingList = true;
        try
        {
            var selected = _selected;
            _ruleList.ItemsSource = null;
            _ruleList.ItemsSource = _rules.ToArray();
            _ruleList.SelectedItem = selected;
        }
        finally { _refreshingList = false; }
        _displayLabel.Text = _catalog.FindDisplay(_displayId)?.Name ?? "Display";
    }

    void RuleList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingList) return;
        if (_ruleList.SelectedItem is not AutomationRule rule) return;
        if (ReferenceEquals(rule, _selected)) return;
        _selected = rule;
        RefreshGraph();
    }

    void RefreshGraph()
    {
        if (_building) return;
        _building = true;
        try
        {
            _graph.Children.Clear();
            _graphHint.Visibility = _selected is null ? Visibility.Visible : Visibility.Collapsed;
            if (_selected is null) return;
            var layout = _catalog.FindDisplay(_displayId)?.Layouts.FirstOrDefault();
            var conditionHeight = 286;
            var actionHeight = 312;
            var top = 28;
            var triggerX = 26;
            var conditionX = 356;
            var actionX = 730;
            var triggerWidth = 270;
            var conditionWidth = 294;
            var actionWidth = 300;
            var conditionCenters = new List<double>();
            var actionCenters = new List<double>();
            var triggerCenter = top + 94;

            if (_selected.Conditions.Count == 0)
            {
                AddGraphLabel(triggerX + 14, top + 144, "No conditions: this rule always matches.", MutedBrush, 10);
            }

            for (var index = 0; index < _selected.Conditions.Count; index++)
            {
                var y = top + index * conditionHeight;
                var card = BuildConditionCard(_selected.Conditions[index], index);
                AddCard(card, conditionX, y, conditionWidth);
                conditionCenters.Add(y + 128);
            }
            for (var index = 0; index < _selected.Actions.Count; index++)
            {
                var y = top + index * actionHeight;
                var card = BuildActionCard(_selected.Actions[index], index);
                AddCard(card, actionX, y, actionWidth);
                actionCenters.Add(y + 138);
            }

            var trigger = BuildTriggerCard(_selected);
            AddCard(trigger, triggerX, top, triggerWidth);

            // Trigger to the condition bus. With no conditions the same bus feeds the actions.
            var conditionBus = conditionX - 28;
            if (conditionCenters.Count > 0)
            {
                DrawFan(triggerX + triggerWidth, triggerCenter, conditionBus, conditionX, conditionCenters, EdgeBrush);
                var actionBus = actionX - 26;
                DrawBus(conditionX + conditionWidth, conditionCenters, actionBus, actionX, actionCenters, ActionBrush);
            }
            else
            {
                DrawFan(triggerX + triggerWidth, triggerCenter, actionX - 30, actionX, actionCenters, ActionBrush);
            }

            if (_selected.Actions.Count == 0)
                AddGraphLabel(actionX + 30, top + 40, "No actions yet. Add one from the toolbar.", MutedBrush, 10);
            if (layout is not null && _selected.Actions.All(action => action.Kind != AutomationActionKind.SwitchLayout)
                && _selected.Actions.Count > 0)
                AddGraphLabel(actionX + 10, top + Math.Max(1, _selected.Actions.Count) * actionHeight + 12,
                    $"Display: {_catalog.FindDisplay(_displayId)?.Name} · current layout: {layout.Name}", MutedBrush, 10);

            _graph.Height = Math.Max(560, top + Math.Max(
                Math.Max(1, _selected.Conditions.Count) * conditionHeight,
                Math.Max(1, _selected.Actions.Count) * actionHeight) + 40);
        }
        finally { _building = false; }
    }

    Border BuildTriggerCard(AutomationRule rule)
    {
        var card = Card("TRIGGER", AccentBrush);
        var panel = (StackPanel)card.Child;
        var name = Box(rule.Name, 14, bold: true);
        name.TextChanged += (_, _) =>
        {
            if (_building) return;
            rule.Name = string.IsNullOrWhiteSpace(name.Text) ? "Untitled rule" : name.Text.Trim();
            SaveSelected();
            RefreshRuleList();
        };
        panel.Children.Add(name);
        var enabled = new CheckBox { Content = "Enabled", IsChecked = rule.Enabled, Foreground = TextBrush, FontSize = 11, Margin = new Thickness(0, 9, 0, 2) };
        enabled.Checked += (_, _) => { rule.Enabled = true; Persist(); };
        enabled.Unchecked += (_, _) => { rule.Enabled = false; Persist(); };
        panel.Children.Add(enabled);
        var bypass = new CheckBox
        {
            Content = "Bypass having to update output",
            IsChecked = rule.BypassOutputUpdate,
            Foreground = TextBrush,
            FontSize = 10,
            Margin = new Thickness(0, 1, 0, 2),
            ToolTip = "Use the live game state and apply this rule to the output immediately, without pressing Update Output."
        };
        bypass.Checked += (_, _) => { rule.BypassOutputUpdate = true; Persist(); RefreshGraph(); };
        bypass.Unchecked += (_, _) => { rule.BypassOutputUpdate = false; Persist(); RefreshGraph(); };
        panel.Children.Add(bypass);
        var any = new CheckBox
        {
            Content = rule.MatchAny ? "Match any condition" : "Match all conditions",
            IsChecked = rule.MatchAny,
            Foreground = MutedBrush,
            FontSize = 10,
            Margin = new Thickness(0, 3, 0, 6)
        };
        any.Checked += (_, _) => { rule.MatchAny = true; any.Content = "Match any condition"; Persist(); };
        any.Unchecked += (_, _) => { rule.MatchAny = false; any.Content = "Match all conditions"; Persist(); };
        panel.Children.Add(any);

        // A time of day is a trigger of its own: at 19:30 the rule fires even if nobody has touched
        // the console, which is how a show opens on its opening layout on the dot.
        panel.Children.Add(FieldLabel("Run at real-world time (optional)"));
        var atTime = Box(rule.AtTime, 11);
        atTime.ToolTip = "24-hour HH:mm or HH:mm:ss. HH:mm runs once during that minute; HH:mm:ss runs on that exact second. The actions run even if nobody touches the game. Leave it empty for a rule that only reacts to the game.";
        atTime.TextChanged += (_, _) =>
        {
            if (_building) return;
            rule.AtTime = AutomationRules.NormalizeTime(atTime.Text);
            Persist();
        };
        atTime.LostFocus += (_, _) =>
        {
            var normalized = AutomationRules.NormalizeTime(atTime.Text);
            if (normalized.Length > 0) atTime.Text = normalized;
        };
        panel.Children.Add(atTime);
        panel.Children.Add(new TextBlock
        {
            Text = "HH:mm for a minute, or HH:mm:ss for an exact second.",
            Foreground = MutedBrush, FontSize = 9, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 3, 0, 0)
        });
        var daily = new CheckBox
        {
            Content = "Run again every day",
            IsChecked = rule.AtTimeDaily,
            Foreground = MutedBrush,
            FontSize = 10,
            Margin = new Thickness(0, 2, 0, 0)
        };
        daily.Checked += (_, _) => { rule.AtTimeDaily = true; Persist(); };
        daily.Unchecked += (_, _) => { rule.AtTimeDaily = false; Persist(); };
        panel.Children.Add(daily);
        var active = MatchesNow(rule);
        panel.Children.Add(new TextBlock
        {
            Text = active ? "● active on the current game state" : "○ waiting for its conditions",
            Foreground = active ? AccentBrush : MutedBrush,
            FontSize = 10,
            Margin = new Thickness(0, 2, 0, 0)
        });
        var hasWait = rule.Conditions.Any(condition => condition.WaitUntil);
        panel.Children.Add(new TextBlock
        {
            Text = hasWait
                ? "When Matched actions run on the match. The rule then waits for its wait-until condition and runs After Wait actions; Else actions run while it is not matching."
                : rule.BypassOutputUpdate
                    ? "Reads the live game and applies immediately. It does not wait for Update Output."
                    : "Runs when the published game changes. Layout switches happen once per match, not every tick.",
            Foreground = MutedBrush,
            FontSize = 9,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0)
        });
        return card;
    }

    Border BuildConditionCard(AutomationCondition condition, int index)
    {
        var card = Card(condition.WaitUntil ? $"CONDITION {index + 1} · WAIT UNTIL" : $"CONDITION {index + 1}", ConditionBrush);
        var panel = (StackPanel)card.Child;
        var fieldChoices = AutomationRules.Fields.Select(option => new FieldChoice(option.Field, option.Label)).ToArray();
        var field = new ComboBox
        {
            ItemsSource = fieldChoices,
            DisplayMemberPath = "Label",
            SelectedItem = fieldChoices.FirstOrDefault(option => option.Field == condition.Field) ?? fieldChoices[0],
            FontSize = 11,
            MinHeight = 28,
            Margin = new Thickness(0, 0, 0, 5)
        };
        field.SelectionChanged += (_, _) =>
        {
            if (_building || field.SelectedItem is not FieldChoice choice) return;
            condition.Field = choice.Field;
            var allowed = AutomationRules.OperatorsFor(choice.Field);
            if (!allowed.Any(option => option.Operator == condition.Operator)) condition.Operator = allowed[0].Operator;
            if (choice.Field == AutomationField.ClockMessage)
                condition.Text = AutomationRules.ClockMessageLabel(AutomationRules.ParseClockMessage(condition.Text));
            Persist();
            RefreshGraph();
        };
        panel.Children.Add(field);

        var operatorChoices = AutomationRules.OperatorsFor(condition.Field)
            .Select(option => new OperatorChoice(option.Operator, option.Label)).ToArray();
        var op = new ComboBox
        {
            ItemsSource = operatorChoices,
            DisplayMemberPath = "Label",
            SelectedItem = operatorChoices.FirstOrDefault(option => option.Operator == condition.Operator) ?? operatorChoices[0],
            FontSize = 11,
            MinHeight = 28,
            Margin = new Thickness(0, 0, 0, 5)
        };
        op.SelectionChanged += (_, _) =>
        {
            if (_building || op.SelectedItem is not OperatorChoice choice) return;
            condition.Operator = choice.Operator;
            Persist();
        };
        panel.Children.Add(op);

        if (condition.Field == AutomationField.ObjectVisible)
        {
            // An object's on/off belongs to a layout, not to the game, so this condition asks
            // which object of the edited layout to watch instead of showing a number box.
            var layout = LayoutFor(_selected, _catalog.FindDisplay(_displayId));
            var objects = AutomationRules.ObjectChoices(layout);
            var choices = objects.Select(option => new ObjectChoice(option.Id, option.Name)).ToArray();
            panel.Children.Add(FieldLabel("Object to watch"));
            if (choices.Length == 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = "This layout has no layers or objects yet. Put objects in a group in the studio, or add one, then pick it here.",
                    Foreground = MutedBrush, FontSize = 9, TextWrapping = TextWrapping.Wrap
                });
            }
            else
            {
                var picker = new ComboBox
                {
                    ItemsSource = choices,
                    DisplayMemberPath = "Label",
                    // A rule saved with a name instead of an id still finds its object.
                    SelectedItem = choices.FirstOrDefault(choice =>
                        string.Equals(choice.Id, condition.Key, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(choice.Label, condition.Key, StringComparison.OrdinalIgnoreCase)),
                    FontSize = 11, MinHeight = 28,
                    Margin = new Thickness(0, 0, 0, 5)
                };
                picker.SelectionChanged += (_, _) =>
                {
                    if (_building || picker.SelectedItem is not ObjectChoice choice) return;
                    condition.Key = choice.Id;
                    Persist();
                };
                panel.Children.Add(picker);
                panel.Children.Add(new TextBlock
                {
                    Text = "Reads the same on/off the Live Switch chips set: on while any object of the layer is showing.",
                    Foreground = MutedBrush, FontSize = 9, TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 3, 0, 0)
                });
            }
        }
        else if (AutomationRules.IsTextField(condition.Field))
        {
            panel.Children.Add(FieldLabel(condition.Field == AutomationField.ClockMessage ? "Clock shows" : "Value"));
            var valueChoices = AutomationRules.ValueChoices(condition.Field);
            if (valueChoices.Count > 0)
            {
                var choices = valueChoices.ToArray();
                if (condition.Field == AutomationField.ClockMessage)
                    condition.Text = AutomationRules.ClockMessageLabel(AutomationRules.ParseClockMessage(condition.Text));
                var selectedText = choices.FirstOrDefault(value =>
                    string.Equals(value, condition.Text, StringComparison.OrdinalIgnoreCase))
                    ?? (condition.Field == AutomationField.ClockMessage ? AutomationRules.ClockMessageLabel(GameClockMessage.Clock) : choices[0]);
                condition.Text = selectedText;
                var picker = new ComboBox
                {
                    ItemsSource = choices,
                    SelectedItem = selectedText,
                    FontSize = 11,
                    MinHeight = 28,
                    Margin = new Thickness(0, 0, 0, 5)
                };
                picker.SelectionChanged += (_, _) =>
                {
                    if (_building || picker.SelectedItem is not string value) return;
                    condition.Text = value;
                    Persist();
                };
                panel.Children.Add(picker);
                if (condition.Field == AutomationField.ClockMessage)
                    panel.Children.Add(new TextBlock
                    {
                        Text = "Matches what the audience game clock prints: the time, Final, End of Reg. or Halftime.",
                        Foreground = MutedBrush, FontSize = 9, TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 3, 0, 0)
                    });
            }
            else
            {
                var text = Box(condition.Text, 11);
                text.TextChanged += (_, _) =>
                {
                    if (_building) return;
                    condition.Text = text.Text.Trim();
                    Persist();
                };
                panel.Children.Add(text);
            }
        }
        else if (AutomationRules.IsNumericField(condition.Field))
        {
            if (condition.Field == AutomationField.CustomStat)
            {
                panel.Children.Add(FieldLabel("Stat name"));
                var key = Box(condition.Key, 11);
                key.TextChanged += (_, _) =>
                {
                    if (_building) return;
                    condition.Key = key.Text.Trim();
                    Persist();
                };
                panel.Children.Add(key);
            }
            // A clock is read as MM:SS on air, so it is typed the same way here. The rule still
            // stores seconds, which keeps old saved rules and every comparison unchanged.
            var clockField = AutomationRules.IsClockField(condition.Field);
            panel.Children.Add(FieldLabel(clockField ? "Value (MM:SS)" : "Value"));
            var value = Box(clockField
                ? AutomationRules.FormatClockValue(condition.Value)
                : condition.Value.ToString("0.##"), 11);
            if (clockField)
            {
                value.ToolTip = "Type a clock as MM:SS, for example 00:59. It is compared with the clock in seconds.";
                value.TextChanged += (_, _) =>
                {
                    if (_building || !AutomationRules.TryParseClockValue(value.Text, out var seconds)) return;
                    condition.Value = seconds;
                    Persist();
                };
                value.LostFocus += (_, _) => value.Text = AutomationRules.FormatClockValue(condition.Value);
            }
            else
            {
                value.TextChanged += (_, _) =>
                {
                    if (_building || !double.TryParse(value.Text, out var number)) return;
                    condition.Value = number;
                    Persist();
                };
            }
            panel.Children.Add(value);
            if (clockField)
                panel.Children.Add(new TextBlock
                {
                    Text = "Minutes and seconds, for example 00:59. This compares against the clock, not a raw number.",
                    Foreground = MutedBrush, FontSize = 9, TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 3, 0, 0)
                });
        }
        else
        {
            panel.Children.Add(new TextBlock
            {
                Text = AutomationRules.BooleanHint(condition.Field),
                Foreground = MutedBrush,
                FontSize = 10,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            });
        }

        var waitUntil = new CheckBox
        {
            Content = "Wait until this is met",
            IsChecked = condition.WaitUntil,
            Foreground = TextBrush,
            FontSize = 10,
            Margin = new Thickness(0, 7, 0, 0),
            ToolTip = "Hold the rule after its trigger matches until this condition becomes true, then run the actions marked After Wait."
        };
        waitUntil.Checked += (_, _) => { condition.WaitUntil = true; Persist(); RefreshGraph(); };
        waitUntil.Unchecked += (_, _) => { condition.WaitUntil = false; Persist(); RefreshGraph(); };
        panel.Children.Add(waitUntil);
        if (condition.WaitUntil)
            panel.Children.Add(new TextBlock
            {
                Text = "The rule holds after its trigger until this becomes true.",
                Foreground = MutedBrush,
                FontSize = 9,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 0)
            });

        var remove = new Button { Content = "Remove condition", FontSize = 9, Padding = new Thickness(7, 2, 7, 2), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 7, 0, 0) };
        remove.Click += (_, _) =>
        {
            _selected?.Conditions.Remove(condition);
            Persist();
            RefreshGraph();
        };
        panel.Children.Add(remove);
        return card;
    }

    Border BuildActionCard(AutomationAction action, int index)
    {
        var card = Card($"ACTION {index + 1}", ActionBrush);
        var panel = (StackPanel)card.Child;
        var actionChoices = AutomationRules.Actions.Select(option => new ActionChoice(option.Kind, option.Label)).ToArray();
        var kind = new ComboBox
        {
            ItemsSource = actionChoices,
            DisplayMemberPath = "Label",
            SelectedItem = actionChoices.FirstOrDefault(option => option.Kind == action.Kind) ?? actionChoices[0],
            FontSize = 11,
            MinHeight = 28,
            Margin = new Thickness(0, 0, 0, 5)
        };
        kind.SelectionChanged += (_, _) =>
        {
            if (_building || kind.SelectedItem is not ActionChoice choice) return;
            action.Kind = choice.Kind;
            if (choice.Kind == AutomationActionKind.SetText
                && (string.IsNullOrWhiteSpace(action.Value) || action.Value.StartsWith('#')))
                action.Value = "NEW TEXT";
            if (choice.Kind == AutomationActionKind.SwitchLayout
                && string.IsNullOrWhiteSpace(action.LayoutId))
                action.LayoutId = _catalog.FindDisplay(_displayId)?.Layouts.FirstOrDefault()?.Id ?? "";
            // A group move names a layer in Value; a color or a text left over from the last
            // kind would read as a layer that does not exist, so clear it to "whole layout".
            if (choice.Kind == AutomationActionKind.MoveObjects)
            {
                var layers = AutomationRules.ObjectChoices(LayoutFor(_selected, _catalog.FindDisplay(_displayId)));
                if (!layers.Any(option => string.Equals(option.Id, action.Value, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(option.Name, action.Value, StringComparison.OrdinalIgnoreCase)))
                    action.Value = "";
                if (action.Number == 0 && action.Number2 == 0) action.Number = 40;
            }
            if (AutomationRules.IsStyleAction(choice.Kind))
            {
                // A style action reads Number as on or off, and picking it means "make it bold"
                // rather than "leave it exactly as it is".
                action.Number = 1;
            }
            if (choice.Kind == AutomationActionKind.SetClockDecimals)
            {
                // Decimals only exist on a clock, so never leave the action pointing at a score
                // or a down line just because that happened to be the previous target.
                var clocks = ClockElementChoices(_catalog.FindDisplay(_displayId));
                if (!clocks.Any(choice => string.Equals(choice.ElementId, action.ElementId, StringComparison.OrdinalIgnoreCase)))
                {
                    action.ElementId = clocks.FirstOrDefault()?.ElementId ?? "";
                    action.LayoutId = clocks.FirstOrDefault()?.LayoutId ?? action.LayoutId;
                }
            }
            if (choice.Kind == AutomationActionKind.ClockMessage)
                // The previous kind may have stored a color or path in Value; an unreadable value
                // means "show the time", so switching to this action starts from a clean word.
                action.Value = AutomationRules.ClockMessageLabel(AutomationRules.ParseClockMessage(action.Value));
            if (choice.Kind == AutomationActionKind.SetQuarterStyle)
                // An old color or text in Value is not a quarter style, so start from Quarter 1.
                action.Value = AutomationRules.IsQuarterStyle(action.Value)
                    ? AutomationRules.NormalizeQuarterStyle(action.Value) : "Full";
            if (choice.Kind == AutomationActionKind.SetLayoutObject)
            {
                // Only a layout object (a Layout element) can show another layout, and the previous
                // kind may have stored a color or a token in Value, so start from real choices.
                var objects = LayoutObjectElementChoices(_catalog.FindDisplay(_displayId));
                if (!objects.Any(option => string.Equals(option.ElementId, action.ElementId, StringComparison.OrdinalIgnoreCase)))
                {
                    action.ElementId = objects.FirstOrDefault()?.ElementId ?? "";
                    action.LayoutId = objects.FirstOrDefault()?.LayoutId ?? action.LayoutId;
                }
                var targets = AllLayoutChoices();
                if (!targets.Any(option => string.Equals(option.Id, action.Value, StringComparison.OrdinalIgnoreCase)))
                    action.Value = targets.FirstOrDefault()?.Id ?? "";
            }
            Persist();
            RefreshGraph();
        };
        panel.Children.Add(kind);

        var phaseChoices = AutomationRules.ActionPhases
            .Select(option => new PhaseChoice(option.Phase, option.Label)).ToArray();
        var phase = new ComboBox
        {
            ItemsSource = phaseChoices,
            DisplayMemberPath = "Label",
            SelectedItem = phaseChoices.FirstOrDefault(option => option.Phase == action.Phase) ?? phaseChoices[0],
            FontSize = 11,
            MinHeight = 28,
            Margin = new Thickness(0, 0, 0, 5),
            ToolTip = "When this action runs: on the match, after the wait-until step, or while the rule is not matching."
        };
        phase.SelectionChanged += (_, _) =>
        {
            if (_building || phase.SelectedItem is not PhaseChoice choice) return;
            action.Phase = choice.Phase;
            Persist();
        };
        panel.Children.Add(FieldLabel("When"));
        panel.Children.Add(phase);

        var display = _catalog.FindDisplay(_displayId);
        if (action.Kind == AutomationActionKind.ClockMessage)
        {
            var choices = AutomationRules.ClockMessageChoices;
            var current = AutomationRules.ClockMessageLabel(AutomationRules.ParseClockMessage(action.Value));
            action.Value = current;
            var picker = new ComboBox
            {
                ItemsSource = choices,
                SelectedItem = current,
                FontSize = 11, MinHeight = 28,
                Margin = new Thickness(0, 0, 0, 5)
            };
            picker.SelectionChanged += (_, _) =>
            {
                if (_building || picker.SelectedItem is not string value) return;
                action.Value = AutomationRules.ClockMessageLabel(AutomationRules.ParseClockMessage(value));
                Persist();
            };
            panel.Children.Add(FieldLabel("Clock shows"));
            panel.Children.Add(picker);
            panel.Children.Add(new TextBlock
            {
                Text = "Changes what the audience game clock prints instead of the time. The time underneath is kept.",
                Foreground = MutedBrush, FontSize = 9, TextWrapping = TextWrapping.Wrap
            });
        }
        else if (action.Kind == AutomationActionKind.SwitchLayout)
        {
            var targets = (display?.Layouts ?? []).Select(layout => new LayoutChoice(layout.Id, layout.Name)).ToArray();
            var target = new ComboBox
            {
                ItemsSource = targets,
                DisplayMemberPath = "Label",
                SelectedItem = targets.FirstOrDefault(choice => string.Equals(choice.Id, action.LayoutId, StringComparison.OrdinalIgnoreCase)),
                FontSize = 11,
                MinHeight = 28,
                Margin = new Thickness(0, 0, 0, 5)
            };
            target.SelectionChanged += (_, _) =>
            {
                if (_building || target.SelectedItem is not LayoutChoice choice) return;
                action.LayoutId = choice.Id;
                Persist();
            };
            panel.Children.Add(FieldLabel("Layout to switch to"));
            panel.Children.Add(target);
            panel.Children.Add(new TextBlock
            {
                Text = "This fires the first time the rule matches. It does not keep forcing the layout while the condition stays true.",
                Foreground = MutedBrush,
                FontSize = 9,
                TextWrapping = TextWrapping.Wrap
            });
        }
        else if (action.Kind == AutomationActionKind.RunMacro)
        {
            var macros = _engine.State.Macros?.ToArray() ?? [];
            panel.Children.Add(FieldLabel("Macro to run"));
            if (macros.Length == 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = "This game has no macros yet. Build one on the Macros tab, then come back and pick it here.",
                    Foreground = MutedBrush, FontSize = 9, TextWrapping = TextWrapping.Wrap
                });
            }
            else
            {
                var labels = macros.Select(macro => $"{macro.Label} · {macro.ActionCount} step{(macro.ActionCount == 1 ? "" : "s")}").ToArray();
                var picker = new ComboBox
                {
                    ItemsSource = labels, FontSize = 11, MinHeight = 28,
                    Margin = new Thickness(0, 0, 0, 5)
                };
                var current = Array.FindIndex(macros, macro =>
                    string.Equals(macro.Id, action.Value, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(macro.Label, action.Value, StringComparison.OrdinalIgnoreCase));
                picker.SelectedIndex = current < 0 ? 0 : current;
                if (current < 0) action.Value = macros[0].Id;
                picker.SelectionChanged += (_, _) =>
                {
                    if (_building || picker.SelectedIndex < 0 || picker.SelectedIndex >= macros.Length) return;
                    action.Value = macros[picker.SelectedIndex].Id;
                    Persist();
                };
                panel.Children.Add(picker);
                panel.Children.Add(new TextBlock
                {
                    Text = "The macro runs its steps top to bottom, exactly as pressing its button does.",
                    Foreground = MutedBrush, FontSize = 9, TextWrapping = TextWrapping.Wrap
                });
            }
        }
        else if (action.Kind is AutomationActionKind.MediaOnAir or AutomationActionKind.MediaOffAir)
        {
            var items = (PreferencesStore.Load().Media ?? [])
                .Where(item => !string.IsNullOrWhiteSpace(item.Path)).ToArray();
            panel.Children.Add(FieldLabel(action.Kind == AutomationActionKind.MediaOnAir
                ? "Item to put on air" : "Item to take off air"));
            if (items.Length == 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = "The media library is empty. Add a clip, camera, microphone, screen or speaker bus in the Media tab first.",
                    Foreground = MutedBrush, FontSize = 9, TextWrapping = TextWrapping.Wrap
                });
            }
            else
            {
                var labels = items.Select(item => $"{item.KindLabel} · {item.Label} · {item.Tag}").ToArray();
                var picker = new ComboBox
                {
                    ItemsSource = labels, FontSize = 11, MinHeight = 28,
                    Margin = new Thickness(0, 0, 0, 5)
                };
                var current = Array.FindIndex(items, item =>
                    string.Equals(item.Path, action.Value, StringComparison.OrdinalIgnoreCase));
                picker.SelectedIndex = current < 0 ? 0 : current;
                if (current < 0) action.Value = items[0].Path;
                picker.SelectionChanged += (_, _) =>
                {
                    if (_building || picker.SelectedIndex < 0 || picker.SelectedIndex >= items.Length) return;
                    action.Value = items[picker.SelectedIndex].Path;
                    Persist();
                };
                panel.Children.Add(picker);
                panel.Children.Add(new TextBlock
                {
                    Text = action.Kind == AutomationActionKind.MediaOnAir
                        ? "A clip restarts, a camera, microphone, screen or speaker bus simply goes on air."
                        : "Taking something already off air is not a failure; the rule just makes sure it is clear.",
                    Foreground = MutedBrush, FontSize = 9, TextWrapping = TextWrapping.Wrap
                });
            }
        }
        else if (action.Kind == AutomationActionKind.PlayMedia)
        {
            // A celebration or stinger fired by the rule itself: one clip, from a mark in, on a tag,
            // with a chroma key. It needs no layout video element of its own.
            var library = (PreferencesStore.Load().Media ?? [])
                .Where(item => !string.IsNullOrWhiteSpace(item.Path) && !item.IsCamera
                    && !item.IsMicrophone && !item.IsSpeaker)
                .ToArray();
            panel.Children.Add(FieldLabel("Clip to play"));
            if (library.Length == 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = "The media library has no clips. Add one in the Media tab first.",
                    Foreground = MutedBrush, FontSize = 9, TextWrapping = TextWrapping.Wrap
                });
            }
            else
            {
                var labels = library.Select(item => $"{item.Label} · {item.Tag}").ToArray();
                var picker = new ComboBox
                {
                    ItemsSource = labels, FontSize = 11, MinHeight = 28,
                    Margin = new Thickness(0, 0, 0, 5)
                };
                var current = Array.FindIndex(library, item =>
                    string.Equals(item.Path, action.Value, StringComparison.OrdinalIgnoreCase));
                picker.SelectedIndex = current < 0 ? 0 : current;
                if (current < 0) action.Value = library[0].Path;
                picker.SelectionChanged += (_, _) =>
                {
                    if (_building || picker.SelectedIndex < 0 || picker.SelectedIndex >= library.Length) return;
                    action.Value = library[picker.SelectedIndex].Path;
                    Persist();
                };
                panel.Children.Add(picker);
            }

            panel.Children.Add(FieldLabel("Start at (mark in)"));
            var markIn = new TextBox
            {
                Text = AutomationRules.FormatClockValue(action.MediaStartSeconds), FontSize = 11, MinHeight = 28,
                Margin = new Thickness(0, 0, 0, 5),
                ToolTip = "MM:SS, or a number of seconds. 00:00 starts at the head of the clip."
            };
            markIn.LostFocus += (_, _) =>
            {
                if (!AutomationRules.TryParseClockValue(markIn.Text, out var seconds))
                {
                    markIn.Text = AutomationRules.FormatClockValue(action.MediaStartSeconds);
                    return;
                }
                action.MediaStartSeconds = Math.Clamp(seconds, 0, 3600);
                markIn.Text = AutomationRules.FormatClockValue(action.MediaStartSeconds);
                Persist();
            };
            panel.Children.Add(markIn);

            panel.Children.Add(FieldLabel("Output source (blank uses the clip's own)"));
            var tagBox = new TextBox
            {
                Text = action.MediaTag, FontSize = 11, MinHeight = 28, Margin = new Thickness(0, 0, 0, 5),
                ToolTip = "The scorebug video box that shows this clip"
            };
            tagBox.LostFocus += (_, _) =>
            {
                action.MediaTag = (tagBox.Text ?? "").Trim();
                Persist();
            };
            panel.Children.Add(tagBox);

            panel.Children.Add(FieldLabel("Chroma key color"));
            var colorRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 5) };
            var clearKey = new Button
            {
                Content = "No key", FontSize = 9, Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(5, 0, 0, 0)
            };
            DockPanel.SetDock(clearKey, Dock.Right);
            clearKey.Click += (_, _) =>
            {
                action.MediaChromaColor = "";
                Persist();
                RefreshGraph();
            };
            colorRow.Children.Add(clearKey);
            var colorBox = new TextBox
            {
                Text = action.MediaChromaColor, FontSize = 11, MinHeight = 28,
                ToolTip = "For example #00B140. Leave it blank for no key."
            };
            colorBox.LostFocus += (_, _) =>
            {
                action.MediaChromaColor = (colorBox.Text ?? "").Trim();
                Persist();
            };
            colorRow.Children.Add(colorBox);
            panel.Children.Add(colorRow);

            panel.Children.Add(FieldLabel("Tolerance"));
            var toleranceBox = new TextBox
            {
                Text = action.MediaChromaTolerance.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture),
                FontSize = 11, MinHeight = 28, Margin = new Thickness(0, 0, 0, 5),
                ToolTip = "0 removes only the exact color; raise it if colored edges remain"
            };
            toleranceBox.LostFocus += (_, _) =>
            {
                if (double.TryParse(toleranceBox.Text, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.CurrentCulture, out var tolerance))
                    action.MediaChromaTolerance = Math.Clamp(tolerance, 0.01, 1);
                toleranceBox.Text = action.MediaChromaTolerance.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture);
                Persist();
            };
            panel.Children.Add(toleranceBox);
            panel.Children.Add(new TextBlock
            {
                Text = "Plays the clip on the programme output from the mark in. The key is put on the boxes showing that source while it plays and taken off again when it leaves the air.",
                Foreground = MutedBrush, FontSize = 9, TextWrapping = TextWrapping.Wrap
            });
        }
        else if (action.Kind == AutomationActionKind.SetClockDecimals)
        {
            // The decimal column belongs to the element, so the rule points at the element that
            // prints the clock. It is live only while the rule matches, and leaves again by itself.
            var clockElements = ClockElementChoices(display);
            if (clockElements.Length == 0)
            {
                panel.Children.Add(FieldLabel("Element whose clock prints the decimal"));
                panel.Children.Add(new TextBlock
                {
                    Text = "This display has no clock element. Add an element that prints {{GAME_CLOCK}}, {{PLAY_CLOCK}} or {{STOPPAGE}} in the studio first.",
                    Foreground = MutedBrush, FontSize = 9, TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 5)
                });
                panel.Children.Add(new TextBlock
                {
                    Text = "Decimals are a timing-clock readout. Scores, downs, periods and other whole numbers never show a decimal column.",
                    Foreground = MutedBrush, FontSize = 9, TextWrapping = TextWrapping.Wrap
                });
                var noClockRemove = new Button { Content = "Remove action", FontSize = 9, Padding = new Thickness(7, 2, 7, 2), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 7, 0, 0) };
                noClockRemove.Click += (_, _) =>
                {
                    _selected?.Actions.Remove(action);
                    Persist();
                    RefreshGraph();
                };
                panel.Children.Add(noClockRemove);
                return card;
            }
            if (!clockElements.Any(choice => string.Equals(choice.ElementId, action.ElementId, StringComparison.OrdinalIgnoreCase)))
            {
                action.ElementId = clockElements[0].ElementId;
                action.LayoutId = clockElements[0].LayoutId;
                // Repair a rule made before the target list was limited to clocks, after the graph
                // finishes rebuilding (Persist intentionally ignores edits during the build).
                Dispatcher.BeginInvoke(() => Persist());
            }
            var elementPicker = new ComboBox
            {
                ItemsSource = clockElements,
                DisplayMemberPath = "Label",
                SelectedItem = clockElements.FirstOrDefault(choice =>
                    string.Equals(choice.ElementId, action.ElementId, StringComparison.OrdinalIgnoreCase)),
                FontSize = 11, MinHeight = 28,
                Margin = new Thickness(0, 0, 0, 5)
            };
            elementPicker.SelectionChanged += (_, _) =>
            {
                if (_building || elementPicker.SelectedItem is not ElementChoice choice) return;
                action.ElementId = choice.ElementId;
                action.LayoutId = choice.LayoutId;
                Persist();
            };
            panel.Children.Add(FieldLabel("Element whose clock prints the decimal"));
            panel.Children.Add(elementPicker);
            var amounts = new[] { "No decimals · MM:SS", "One decimal · MM:SS.d", "Two decimals · MM:SS.dd" };
            var amountPicker = new ComboBox
            {
                ItemsSource = amounts, FontSize = 11, MinHeight = 28,
                SelectedIndex = Math.Clamp((int)Math.Round(action.Number), 0, 2),
                Margin = new Thickness(0, 0, 0, 5)
            };
            amountPicker.SelectionChanged += (_, _) =>
            {
                if (_building || amountPicker.SelectedIndex < 0) return;
                action.Number = amountPicker.SelectedIndex;
                Persist();
            };
            panel.Children.Add(FieldLabel("Decimal column"));
            panel.Children.Add(amountPicker);
            panel.Children.Add(new TextBlock
            {
                Text = "Set it to tenths with a condition that the game clock is below 60 and the decimal appears by itself for the last minute.",
                Foreground = MutedBrush, FontSize = 9, TextWrapping = TextWrapping.Wrap
            });
        }
        else if (action.Kind == AutomationActionKind.SetLayoutObject)
        {
            // A layout object placed on another layout shows a source layout. While the rule matches
            // it shows the chosen layout and goes back to its own source when the rule stops.
            var objects = LayoutObjectElementChoices(display);
            var targets = AllLayoutChoices();
            if (objects.Length == 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = "This display has no live layout object. Add a Layout element in Display Studio first.",
                    Foreground = MutedBrush, FontSize = 9, TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 5)
                });
                var noObjectRemove = new Button { Content = "Remove action", FontSize = 9, Padding = new Thickness(7, 2, 7, 2), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 7, 0, 0) };
                noObjectRemove.Click += (_, _) =>
                {
                    _selected?.Actions.Remove(action);
                    Persist();
                    RefreshGraph();
                };
                panel.Children.Add(noObjectRemove);
                return card;
            }
            if (!objects.Any(choice => string.Equals(choice.ElementId, action.ElementId, StringComparison.OrdinalIgnoreCase)))
            {
                action.ElementId = objects[0].ElementId;
                action.LayoutId = objects[0].LayoutId;
                Dispatcher.BeginInvoke(() => Persist());
            }
            if (!targets.Any(choice => string.Equals(choice.Id, action.Value, StringComparison.OrdinalIgnoreCase)))
            {
                action.Value = targets.FirstOrDefault()?.Id ?? "";
                Dispatcher.BeginInvoke(() => Persist());
            }
            var elementPicker = new ComboBox
            {
                ItemsSource = objects,
                DisplayMemberPath = "Label",
                SelectedItem = objects.FirstOrDefault(choice =>
                    string.Equals(choice.ElementId, action.ElementId, StringComparison.OrdinalIgnoreCase)),
                FontSize = 11, MinHeight = 28,
                Margin = new Thickness(0, 0, 0, 5)
            };
            elementPicker.SelectionChanged += (_, _) =>
            {
                if (_building || elementPicker.SelectedItem is not ElementChoice choice) return;
                action.ElementId = choice.ElementId;
                action.LayoutId = choice.LayoutId;
                Persist();
            };
            panel.Children.Add(FieldLabel("Live layout object"));
            panel.Children.Add(elementPicker);
            var targetPicker = new ComboBox
            {
                ItemsSource = targets,
                DisplayMemberPath = "Label",
                SelectedItem = targets.FirstOrDefault(choice =>
                    string.Equals(choice.Id, action.Value, StringComparison.OrdinalIgnoreCase)),
                FontSize = 11, MinHeight = 28,
                Margin = new Thickness(0, 0, 0, 5)
            };
            targetPicker.SelectionChanged += (_, _) =>
            {
                if (_building || targetPicker.SelectedItem is not LayoutTargetChoice choice) return;
                action.Value = choice.Id;
                Persist();
            };
            panel.Children.Add(FieldLabel("Layout to show inside it"));
            panel.Children.Add(targetPicker);
            panel.Children.Add(new TextBlock
            {
                Text = "While the rule matches, the layout object shows this layout; its own source layout returns when the rule stops matching.",
                Foreground = MutedBrush, FontSize = 9, TextWrapping = TextWrapping.Wrap
            });
        }
        else if (action.Kind == AutomationActionKind.MoveObjects)
        {
            // One press moves a whole layer: a plate and its labels travel together, which is what
            // the operator draws in the studio and expects from a condition.
            var layout = LayoutFor(_selected, display);
            var objects = AutomationRules.ObjectChoices(layout);
            var choices = new List<ObjectChoice> { new("", "Whole layout · every object") };
            choices.AddRange(objects.Select(option => new ObjectChoice(option.Id, option.Name)));
            var picker = new ComboBox
            {
                ItemsSource = choices,
                DisplayMemberPath = "Label",
                SelectedItem = choices.FirstOrDefault(choice =>
                    string.Equals(choice.Id, action.Value, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(choice.Label, action.Value, StringComparison.OrdinalIgnoreCase)) ?? choices[0],
                FontSize = 11, MinHeight = 28,
                Margin = new Thickness(0, 0, 0, 5)
            };
            picker.SelectionChanged += (_, _) =>
            {
                if (_building || picker.SelectedItem is not ObjectChoice choice) return;
                action.Value = choice.Id;
                Persist();
            };
            panel.Children.Add(FieldLabel("Objects to move"));
            panel.Children.Add(picker);
            panel.Children.Add(FieldLabel("X"));
            panel.Children.Add(NumberBox(action.Number, value => { action.Number = value; Persist(); }));
            panel.Children.Add(FieldLabel("Y"));
            panel.Children.Add(NumberBox(action.Number2, value => { action.Number2 = value; Persist(); }));
            panel.Children.Add(new TextBlock
            {
                Text = "Moves every object of the layer by the same amount while the rule matches, and puts them back when it stops.",
                Foreground = MutedBrush, FontSize = 9, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 0)
            });
        }
        else
        {
            var elements = ElementChoices(display);
            var target = new ComboBox
            {
                ItemsSource = elements,
                DisplayMemberPath = "Label",
                SelectedItem = elements.FirstOrDefault(choice => string.Equals(choice.ElementId, action.ElementId, StringComparison.OrdinalIgnoreCase)),
                FontSize = 11,
                MinHeight = 28,
                Margin = new Thickness(0, 0, 0, 5)
            };
            target.SelectionChanged += (_, _) =>
            {
                if (_building || target.SelectedItem is not ElementChoice choice) return;
                action.ElementId = choice.ElementId;
                action.LayoutId = choice.LayoutId;
                Persist();
            };
            panel.Children.Add(FieldLabel("Element"));
            panel.Children.Add(target);

            if (action.Kind is AutomationActionKind.SetTextColor or AutomationActionKind.SetBackgroundColor or AutomationActionKind.SetBorderColor)
            {
                var sourceChoices = AutomationRules.ColorSources
                    .Select(option => new ColorSourceChoice(option.Source, option.Label)).ToArray();
                var source = new ComboBox
                {
                    ItemsSource = sourceChoices,
                    DisplayMemberPath = "Label",
                    SelectedItem = sourceChoices.FirstOrDefault(choice => choice.Source == action.ColorSource) ?? sourceChoices[0],
                    FontSize = 10,
                    MinHeight = 28,
                    Margin = new Thickness(0, 0, 0, 5)
                };
                panel.Children.Add(FieldLabel("Color from"));
                source.SelectionChanged += (_, _) =>
                {
                    if (_building || source.SelectedItem is not ColorSourceChoice choice) return;
                    action.ColorSource = choice.Source;
                    Persist();
                    RefreshGraph();
                };
                panel.Children.Add(source);

                panel.Children.Add(FieldLabel("Color"));
                var row = new DockPanel();
                var resolved = AutomationRules.ResolveColor(action, _engine.State);
                var swatch = new Border
                {
                    Width = 22, Height = 22, CornerRadius = new CornerRadius(4),
                    Background = ColorBrush(resolved), BorderBrush = EdgeBrush,
                    BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 5, 0),
                    ToolTip = resolved
                };
                DockPanel.SetDock(swatch, Dock.Left);
                row.Children.Add(swatch);
                var choose = new Button
                {
                    Content = "Choose…", FontSize = 9, Padding = new Thickness(6, 2, 6, 2),
                    IsEnabled = action.ColorSource == ScorebugColorSource.Custom
                };
                DockPanel.SetDock(choose, Dock.Right);
                choose.Click += (_, _) =>
                {
                    var chosen = ColorPickerWindow.Pick(this, action.Value);
                    if (chosen is null) return;
                    action.Value = chosen;
                    action.ColorSource = ScorebugColorSource.Custom;
                    Persist();
                    RefreshGraph();
                };
                row.Children.Add(choose);
                var hex = Box(resolved, 11);
                hex.IsEnabled = action.ColorSource == ScorebugColorSource.Custom;
                hex.TextChanged += (_, _) =>
                {
                    if (_building || action.ColorSource != ScorebugColorSource.Custom) return;
                    action.Value = hex.Text.Trim();
                    swatch.Background = ColorBrush(action.Value);
                    swatch.ToolTip = action.Value;
                    Persist();
                };
                row.Children.Add(hex);
                panel.Children.Add(row);
                if (action.ColorSource != ScorebugColorSource.Custom)
                    panel.Children.Add(new TextBlock
                    {
                        Text = $"Follows {AutomationRules.ColorSources.First(choice => choice.Source == action.ColorSource).Label.ToLowerInvariant()} from the team colors.",
                        Foreground = MutedBrush, FontSize = 9, TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 3, 0, 0)
                    });
            }
            else if (action.Kind == AutomationActionKind.SetText)
            {
                panel.Children.Add(FieldLabel("Text or template"));
                var text = Box(action.Value, 11);
                text.TextChanged += (_, _) =>
                {
                    if (_building) return;
                    action.Value = text.Text;
                    Persist();
                };
                panel.Children.Add(text);
            }
            else if (action.Kind == AutomationActionKind.SetOpacity)
            {
                panel.Children.Add(FieldLabel("Opacity (0–1)"));
                var number = NumberBox(action.Number, value => { action.Number = value; Persist(); });
                panel.Children.Add(number);
            }
            else if (action.Kind is AutomationActionKind.MoveBy or AutomationActionKind.MoveTo)
            {
                panel.Children.Add(FieldLabel("X"));
                panel.Children.Add(NumberBox(action.Number, value => { action.Number = value; Persist(); }));
                panel.Children.Add(FieldLabel("Y"));
                panel.Children.Add(NumberBox(action.Number2, value => { action.Number2 = value; Persist(); }));
            }
            else if (AutomationRules.IsStyleAction(action.Kind))
            {
                // Bold and italic are read as on or off while the rule matches; the designed
                // style returns by itself when the condition stops matching.
                var states = new[] { "On", "Off" };
                var style = new ComboBox
                {
                    ItemsSource = states, FontSize = 11, MinHeight = 28,
                    SelectedIndex = action.Number >= 0.5 ? 0 : 1,
                    Margin = new Thickness(0, 0, 0, 5)
                };
                style.SelectionChanged += (_, _) =>
                {
                    if (_building || style.SelectedIndex < 0) return;
                    action.Number = style.SelectedIndex == 0 ? 1 : 0;
                    Persist();
                };
                panel.Children.Add(FieldLabel(action.Kind == AutomationActionKind.SetBold ? "Bold" : "Italic"));
                panel.Children.Add(style);
            }
            else if (action.Kind == AutomationActionKind.SetQuarterStyle)
            {
                var styles = AutomationRules.QuarterStyles
                    .Select(option => new QuarterStyleChoice(option.Key, option.Label)).ToArray();
                var current = AutomationRules.NormalizeQuarterStyle(action.Value);
                action.Value = current;
                var picker = new ComboBox
                {
                    ItemsSource = styles,
                    DisplayMemberPath = "Label",
                    SelectedItem = styles.FirstOrDefault(option => option.Key == current) ?? styles[0],
                    FontSize = 11, MinHeight = 28,
                    Margin = new Thickness(0, 0, 0, 5)
                };
                picker.SelectionChanged += (_, _) =>
                {
                    if (_building || picker.SelectedItem is not QuarterStyleChoice option) return;
                    action.Value = option.Key;
                    Persist();
                    RefreshGraph();
                };
                panel.Children.Add(FieldLabel("Quarter style"));
                panel.Children.Add(picker);
                panel.Children.Add(new TextBlock
                {
                    Text = "Quarter 1 prints Quarter 1, Quarter 2 and so on, and shows Overtime on overtime (OVERTIME unless the element's lowercase setting is on). The element's own style returns when the rule stops matching.",
                    Foreground = MutedBrush, FontSize = 9, TextWrapping = TextWrapping.Wrap
                });
            }
            else if (action.Kind == AutomationActionKind.Resize)
            {
                panel.Children.Add(FieldLabel("Width change (px)"));
                panel.Children.Add(NumberBox(action.Number, value => { action.Number = value; Persist(); }));
                panel.Children.Add(FieldLabel("Height change (px)"));
                panel.Children.Add(NumberBox(action.Number2, value => { action.Number2 = value; Persist(); }));
                var linked = new CheckBox
                {
                    Content = "Linked (keep proportions)", IsChecked = action.Linked,
                    Foreground = TextBrush, FontSize = 10, Margin = new Thickness(0, 4, 0, 2),
                    ToolTip = "Scale the other side with the change so the element keeps its shape instead of stretching."
                };
                linked.Checked += (_, _) => { action.Linked = true; Persist(); RefreshGraph(); };
                linked.Unchecked += (_, _) => { action.Linked = false; Persist(); RefreshGraph(); };
                panel.Children.Add(linked);
                panel.Children.Add(new TextBlock
                {
                    Text = "Adds or subtracts from the element's current width and height while the rule matches. Linked adjusts the other side too, so a height change of -5 shrinks the width by the same ratio.",
                    Foreground = MutedBrush, FontSize = 9, TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 3, 0, 0)
                });
            }
            else
            {
                panel.Children.Add(new TextBlock
                {
                    Text = action.Kind == AutomationActionKind.Show ? "Makes the element visible while the rule matches." : "Hides the element while the rule matches.",
                    Foreground = MutedBrush,
                    FontSize = 10,
                    TextWrapping = TextWrapping.Wrap
                });
            }
        }

        panel.Children.Add(new TextBlock
        {
            Text = AutomationRules.Describe(action, ElementName(display, action.ElementId)),
            Foreground = MutedBrush,
            FontSize = 9,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0)
        });
        var remove = new Button { Content = "Remove action", FontSize = 9, Padding = new Thickness(7, 2, 7, 2), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 7, 0, 0) };
        remove.Click += (_, _) =>
        {
            _selected?.Actions.Remove(action);
            Persist();
            RefreshGraph();
        };
        panel.Children.Add(remove);
        return card;
    }

    TextBox NumberBox(double value, Action<double> changed)
    {
        var box = Box(value.ToString("0.##"), 11);
        box.TextChanged += (_, _) =>
        {
            if (_building || !double.TryParse(box.Text, out var number)) return;
            changed(number);
        };
        return box;
    }

    static string ElementName(ScorebugDisplay? display, string elementId)
    {
        if (display is null || string.IsNullOrWhiteSpace(elementId)) return "element";
        foreach (var layout in display.Layouts)
        {
            var element = layout.Elements.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, elementId, StringComparison.OrdinalIgnoreCase));
            if (element is not null) return element.Name;
        }
        return "element";
    }

    /// <summary>
    /// The layout a rule belongs to. A layout rule names its own layout; anything else falls back
    /// to the layout on air, which is where a live-switch object's state is kept.
    /// </summary>
    static ScorebugLayout? LayoutFor(AutomationRule? rule, ScorebugDisplay? display)
    {
        if (display is null) return null;
        if (!string.IsNullOrWhiteSpace(rule?.LayoutId))
        {
            var named = display.Layouts.FirstOrDefault(layout =>
                string.Equals(layout.Id, rule.LayoutId, StringComparison.OrdinalIgnoreCase));
            if (named is not null) return named;
        }
        return display.Layouts.ElementAtOrDefault(display.PublishedIndex) ?? display.Layouts.FirstOrDefault();
    }

    static ElementChoice[] ElementChoices(ScorebugDisplay? display)
    {
        if (display is null) return [];
        return display.Layouts
            .SelectMany(layout => layout.Elements.Select(element => new ElementChoice(
                layout.Id, element.Id, $"{layout.Name} · {element.Name}")))
            .ToArray();
    }

    /// <summary>Only elements that print a timing clock can carry a decimal column.</summary>
    static ElementChoice[] ClockElementChoices(ScorebugDisplay? display)
    {
        if (display is null) return [];
        return display.Layouts
            .SelectMany(layout => layout.Elements
                .Where(element => AutomationRules.HasClockToken(element.Content))
                .Select(element => new ElementChoice(
                    layout.Id, element.Id, $"{layout.Name} · {element.Name}")))
            .ToArray();
    }

    /// <summary>Only a Layout-kind element (a live layout object) can show another layout.</summary>
    static ElementChoice[] LayoutObjectElementChoices(ScorebugDisplay? display)
    {
        if (display is null) return [];
        return display.Layouts
            .SelectMany(layout => layout.Elements
                .Where(element => element.Kind == ScorebugElementKind.Layout)
                .Select(element => new ElementChoice(
                    layout.Id, element.Id, $"{layout.Name} · {element.Name}")))
            .ToArray();
    }

    /// <summary>Every layout in the show, so a layout object can show one from any display.</summary>
    LayoutTargetChoice[] AllLayoutChoices() => _catalog.Displays
        .SelectMany(display => display.Layouts.Select(layout =>
            new LayoutTargetChoice(layout.Id, $"{display.Name} · {layout.Name}")))
        .ToArray();

    void AddCard(Border card, double x, double y, double width)
    {
        card.Width = width;
        Canvas.SetLeft(card, x);
        Canvas.SetTop(card, y);
        Panel.SetZIndex(card, 10);
        _graph.Children.Add(card);
    }

    void AddGraphLabel(double x, double y, string text, Brush brush, double size)
    {
        var label = new TextBlock { Text = text, Foreground = brush, FontSize = size, TextWrapping = TextWrapping.Wrap, Width = 280 };
        Canvas.SetLeft(label, x);
        Canvas.SetTop(label, y);
        _graph.Children.Add(label);
    }

    void DrawFan(double startX, double startY, double busX, double endX, IReadOnlyList<double> endYs, Brush brush)
    {
        if (endYs.Count == 0) return;
        DrawLine(startX, startY, busX, startY, brush);
        var min = Math.Min(startY, endYs.Min());
        var max = Math.Max(startY, endYs.Max());
        if (max - min > 0.5) DrawLine(busX, min, busX, max, brush);
        foreach (var y in endYs) DrawLine(busX, y, endX, y, brush);
    }

    void DrawBus(double startX, IReadOnlyList<double> startYs, double busX, double endX, IReadOnlyList<double> endYs, Brush brush)
    {
        if (startYs.Count == 0 || endYs.Count == 0) return;
        var min = Math.Min(startYs.Min(), endYs.Min());
        var max = Math.Max(startYs.Max(), endYs.Max());
        DrawLine(startX, startYs[0], busX, startYs[0], brush);
        if (startYs.Count > 1) DrawLine(startX, startYs[^1], busX, startYs[^1], brush);
        DrawLine(busX, min, busX, max, brush);
        foreach (var y in endYs) DrawLine(busX, y, endX, y, brush);
    }

    void DrawLine(double x1, double y1, double x2, double y2, Brush brush)
    {
        _graph.Children.Add(new Line
        {
            X1 = x1, Y1 = y1, X2 = x2, Y2 = y2,
            Stroke = brush, StrokeThickness = 1.6, IsHitTestVisible = false
        });
    }

    Border Card(string eyebrow, Brush accent)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = eyebrow, Foreground = accent, FontSize = 9, FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 5)
        });
        var card = new Border
        {
            Background = PanelBrush,
            BorderBrush = EdgeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(11, 10, 11, 10),
            Child = panel,
            MinHeight = 150
        };
        // The global theme pass repaints every Border with the window panel color. On the dark
        // graph that made these cards disappear into the canvas until a hover or a control forced
        // a repaint. Keep the card's own raised fill and edge intact.
        ThemeManager.SetSkipTheme(card, true);
        return card;
    }

    static TextBlock FieldLabel(string text) => new()
    {
        Text = text, Foreground = MutedBrush, FontSize = 9, Margin = new Thickness(0, 4, 0, 2)
    };

    TextBox Box(string text, double size, bool bold = false)
    {
        var box = new TextBox
        {
            Text = text,
            FontSize = size,
            FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
            Padding = new Thickness(5, 3, 5, 3),
            Margin = new Thickness(0, 0, 0, 2),
            Background = new SolidColorBrush(Color.FromRgb(11, 17, 24)),
            Foreground = TextBrush,
            BorderBrush = EdgeBrush
        };
        return box;
    }

    static Brush ColorBrush(string text)
    {
        try
        {
            if (ColorConverter.ConvertFromString(text) is Color color)
            {
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                return brush;
            }
        }
        catch { }
        return Brushes.Transparent;
    }

    bool MatchesNow(AutomationRule rule) =>
        rule.Enabled && rule.Matches(rule.BypassOutputUpdate ? _liveEngine?.State ?? _engine.State : _engine.State);

    void TestRules()
    {
        var matched = _rules.Count(MatchesNow);
        _status.Text = $"{matched} of {_rules.Count} rules match the current game state. Bypass rules use the live game; the others use the published copy.";
    }

    static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    // The custom ComboBox template draws SelectionBoxItem directly, so the records must print
    // their human label rather than the CLR type name.
    sealed record FieldChoice(AutomationField Field, string Label) { public override string ToString() => Label; }
    sealed record OperatorChoice(AutomationOperator Operator, string Label) { public override string ToString() => Label; }
    sealed record ActionChoice(AutomationActionKind Kind, string Label) { public override string ToString() => Label; }
    sealed record QuarterStyleChoice(string Key, string Label) { public override string ToString() => Label; }
    sealed record ElementChoice(string LayoutId, string ElementId, string Label) { public override string ToString() => Label; }
    sealed record LayoutTargetChoice(string Id, string Label) { public override string ToString() => Label; }
    sealed record ObjectChoice(string Id, string Label) { public override string ToString() => Label; }
    sealed record LayoutChoice(string Id, string Label) { public override string ToString() => Label; }
    sealed record PhaseChoice(AutomationActionPhase Phase, string Label) { public override string ToString() => Label; }
    sealed record ColorSourceChoice(ScorebugColorSource Source, string Label) { public override string ToString() => Label; }
}
