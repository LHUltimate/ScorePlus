using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Scoreboard.Desktop;

/// <summary>
/// The shortcut editor. It can show the console's game buttons or any one window's own list, so an
/// operator can bind Take in Live Clips and Delete in Display Studio without those keys following
/// them into a different window: every binding is stored per window and only that window runs it.
/// </summary>
public sealed class KeybindsWindow : Window
{
    readonly KeybindSettings _settings;
    readonly ListBox _actions = new() { Margin = new Thickness(8) };
    readonly TextBlock _current = new() { Text = "No key assigned", Margin = new Thickness(8) };
    readonly TextBlock _status = new() { Text = "", Margin = new Thickness(8), Foreground = new SolidColorBrush(Color.FromRgb(56, 215, 163)) };
    readonly TextBlock _header = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 0, 8, 8) };
    readonly ComboBox _window = new() { MinHeight = 30, Margin = new Thickness(8, 0, 8, 8) };
    readonly string? _sportId;
    readonly string? _sportName;
    readonly IEnumerable<int>? _scoringOptions;
    readonly IEnumerable<Scoreboard.Core.SportControl>? _controls;
    readonly IReadOnlyList<Scoreboard.Core.SavedMacro>? _macros;
    bool _capturing;

    /// <summary>Null for the console's own game buttons, else the window whose list is shown.</summary>
    string? _windowScope;

    public KeybindSettings Result => _settings;

    /// <param name="sportId">Only this sport's actions are listed, alongside the shared console.</param>
    /// <param name="sportName">Printed in the heading so the list is clearly about that game.</param>
    /// <param name="windowScope">Open straight to one window's own shortcuts (for that window's own button).</param>
    public KeybindsWindow(KeybindSettings settings, string? sportId = null, string? sportName = null,
        IEnumerable<int>? scoringOptions = null, IEnumerable<Scoreboard.Core.SportControl>? controls = null,
        string? windowScope = null, string theme = "Dark",
        IReadOnlyList<Scoreboard.Core.SavedMacro>? macros = null)
    {
        _settings = settings.Clone();
        _sportId = sportId;
        _sportName = sportName;
        _scoringOptions = scoringOptions;
        _controls = controls;
        _macros = macros;
        _windowScope = WindowKeys.Find(windowScope)?.Id;
        Title = "ScorePlus — Keybinds";
        Width = 640; Height = 700; MinWidth = 540; MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new DockPanel { Margin = new Thickness(12) };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var assign = new Button { Content = "Press a key to assign", Padding = new Thickness(12, 10, 12, 10) };
        var clear = new Button { Content = "Clear" };
        var defaults = new Button { Content = "Restore defaults" };
        var done = new Button { Content = "Save & close", IsDefault = true };
        buttons.Children.Add(assign); buttons.Children.Add(clear); buttons.Children.Add(defaults); buttons.Children.Add(done);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);

        var info = new StackPanel { Margin = new Thickness(8) };
        DockPanel.SetDock(info, Dock.Bottom);
        info.Children.Add(new TextBlock { Text = "SELECTED BUTTON", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 6, 0, 2) });
        info.Children.Add(_current);
        info.Children.Add(_status);
        root.Children.Add(info);

        var header = new StackPanel();
        DockPanel.SetDock(header, Dock.Top);
        header.Children.Add(_header);
        var windowRow = new DockPanel { Margin = new Thickness(8, 0, 8, 2) };
        var windowLabel = new TextBlock
        {
            Text = "SHORTCUTS FOR", FontWeight = FontWeights.Bold, FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0)
        };
        DockPanel.SetDock(windowLabel, Dock.Left);
        windowRow.Children.Add(windowLabel);
        windowRow.Children.Add(_window);
        header.Children.Add(windowRow);
        root.Children.Add(header);

        _window.ItemsSource = WindowChoices();
        _window.SelectedItem = _window.Items.OfType<WindowChoice>().FirstOrDefault(choice => choice.Scope == _windowScope);
        _window.SelectionChanged += (_, _) =>
        {
            if (_window.SelectedItem is not WindowChoice choice) return;
            _windowScope = choice.Scope;
            Rebuild();
        };

        BuildActions();
        root.Children.Add(_actions);
        Content = root;
        // This dialog is opened from the console and from the studio, so it paints its own theme
        // rather than sitting on the navy placeholder until a caller remembers to apply one.
        ThemeManager.Apply(this, theme);

        assign.Click += (_, _) => BeginCapture();
        clear.Click += (_, _) =>
        {
            if (Selected is { } item)
            {
                Target.Remove(item.Definition.Id);
                _status.Text = $"Cleared {item.Definition.Label}";
                ShowSelected();
            }
        };
        defaults.Click += (_, _) =>
        {
            if (_windowScope is { } window && WindowKeys.Defaults().TryGetValue(window, out var defaultsForWindow))
            {
                _settings.Windows[window] = new Dictionary<string, string>(defaultsForWindow, StringComparer.OrdinalIgnoreCase);
                _status.Text = $"Restored the default shortcuts for {WindowKeys.Find(window)?.Name}";
            }
            else
            {
                _settings.Bindings = KeybindStore.Defaults().Bindings;
                _status.Text = "Restored default shortcuts";
            }
            ShowSelected();
        };
        done.Click += (_, _) => { DialogResult = true; Close(); };
        Loaded += (_, _) => _actions.SelectedIndex = 0;
    }

    /// <summary>Console first, then each window that carries its own list.</summary>
    static IReadOnlyList<WindowChoice> WindowChoices() =>
        new[] { new WindowChoice(null, "Console · game buttons") }
            .Concat(WindowKeys.All.Select(scope => new WindowChoice(scope.Id, scope.Name)))
            .ToArray();

    sealed record WindowChoice(string? Scope, string Label) { public override string ToString() => Label; }

    IEnumerable<ActionItem> Items()
    {
        if (_windowScope is { } window && WindowKeys.Find(window) is { } scope)
            return scope.Actions.Select(action => new ActionItem(action.Id, action.Group, action.Label));
        var items = ControlActions.ForSport(_sportId, _scoringOptions, _controls)
            .Select(action => new ActionItem(action.Id, action.Group, action.Label))
            .ToList();
        if (_macros is not null)
        {
            foreach (var macro in _macros)
            {
                if (macro is null || string.IsNullOrWhiteSpace(macro.Id)) continue;
                var label = string.IsNullOrWhiteSpace(macro.Label) ? "Macro" : macro.Label.Trim();
                items.Add(new ActionItem($"macro:{macro.Id}", "Macros", $"Run macro · {label}"));
            }
        }
        return items;
    }

    /// <summary>The bindings the editor is currently writing: one window's, or the console's.</summary>
    Dictionary<string, string> Target => _windowScope is { } window ? _settings.ForWindow(window) : _settings.Bindings;

    void BuildActions() => _actions.ItemsSource = Items().ToArray();

    void Rebuild()
    {
        var scopeName = WindowKeys.Find(_windowScope)?.Name;
        _header.Text = scopeName is null
            ? $"Choose a {_sportName ?? "sport"} button, then press the key combination you want to use. " +
              "These keys work in the Control Panel, Replay Booth and Multiview."
            : $"{scopeName} shortcuts. Pick an action, then press the key combination you want. " +
              "These keys only work while that window is in front, so the same key can mean something else in another window.";
        BuildActions();
        _actions.SelectedIndex = 0;
        ShowSelected();
    }

    ActionItem? Selected => _actions.SelectedItem as ActionItem;

    void ShowSelected()
    {
        if (Selected is not { } item) { _current.Text = "No button selected"; return; }
        _current.Text = Target.TryGetValue(item.Definition.Id, out var gesture)
            ? $"{item.Definition.Label}  →  {gesture}"
            : $"{item.Definition.Label}  →  no key assigned";
    }

    void BeginCapture()
    {
        if (Selected is null) return;
        _capturing = true;
        _status.Text = $"Listening… press a key for {Selected!.Definition.Label} (Esc cancels)";
        Focus();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (!_capturing) { base.OnPreviewKeyDown(e); return; }
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        e.Handled = true;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) return;
        if (key == Key.Escape) { _capturing = false; _status.Text = "Cancelled"; return; }
        if (Selected is not { } item) return;
        var modifiers = Keyboard.Modifiers;
        var gesture = KeybindStore.ToText(key, modifiers);
        var target = Target;
        foreach (var existing in target.Where(b => b.Value == gesture && b.Key != item.Definition.Id).Select(b => b.Key).ToArray())
            target.Remove(existing);
        target[item.Definition.Id] = gesture;
        _capturing = false;
        _status.Text = $"Assigned {gesture} to {item.Definition.Label}";
        ShowSelected();
    }

    sealed class ActionItem(string id, string group, string label)
    {
        public Definition Definition { get; } = new(id, group, label);
        public override string ToString() => $"{Definition.Group}  ·  {Definition.Label}";
    }

    sealed record Definition(string Id, string Group, string Label);
}
