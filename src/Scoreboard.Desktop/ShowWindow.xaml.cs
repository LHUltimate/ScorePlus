using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// The live-book page: a compact macro grid and its output strip in their own window. The board is
/// owned by the main console and handed in, so the phone remote, detached panels and this window
/// all stay on the same macro list. The cue editor is deliberately hidden here; the console's own
/// cue tab remains the place for building a run of show.
/// </summary>
public partial class ShowWindow : Window
{
    readonly ScorebugCatalog _catalog;
    readonly GameEngine _engine;
    readonly string _theme;
    readonly ProgramSelection? _program;
    bool _pickerSync;
    Window? _ownerWindow;
    WindowState? _ownerState;


    public ShowWindow(ScorebugCatalog catalog, GameEngine engine, MacroDock showBoard, string theme = "Dark",
        ProgramSelection? program = null)
    {
        InitializeComponent();
        _catalog = catalog;
        _engine = engine;
        _theme = theme;
        _program = program;
        ShowBoard = showBoard;
        // The live book has its own fixed palette. Do not run the operator theme pass over it: it
        // repaints the designed dark panels to the generic window surface and makes the page look
        // like a different application.
        showBoard.SetCuePanelVisible(false);
        showBoard.Background = Frozen(Color.FromRgb(0x00, 0x00, 0x00));
        ShowHost.Content = showBoard;
        Loaded += (_, _) =>
        {
            _ownerWindow = Owner;
            _ownerState = _ownerWindow?.WindowState;
        };
        Closing += (_, e) =>
        {
            if (e.Cancel) return;
            Owner = null;
            showBoard.CommitPendingEdits();
            ShowHost.Content = null;
        };
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.FocusedElement is TextBox or ComboBox) return;
            if (ShowBoard.HandleTransportKey(e.Key)) e.Handled = true;
        };
        Background = Frozen(Color.FromRgb(0x00, 0x00, 0x00));
        _catalog.Changed += Changed;
        _engine.Changed += Changed;
        if (_program is not null) _program.Changed += Changed;
        Refresh();
        SyncDisplayPickers();
        Closed += (_, _) =>
        {
            _catalog.Changed -= Changed;
            _engine.Changed -= Changed;
            if (_program is not null) _program.Changed -= Changed;
            Dispatcher.BeginInvoke(new Action(RestoreOwnerIfMinimized));
        };
    }

    public MacroDock ShowBoard { get; }

    void RestoreOwnerIfMinimized()
    {
        if (_ownerWindow is not { WindowState: WindowState.Minimized }) return;
        if (_ownerState is null or WindowState.Minimized) return;
        _ownerWindow.WindowState = _ownerState.Value;
        App.ActivateQuiet(_ownerWindow);
    }

    void Changed()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(Changed); return; }
        Refresh();
    }

    void Refresh()
    {
        MacroBadge.Text = $"{_engine.State.Macros.Count} MACROS";
        StatusText.Text = $"SHOW READY · {_catalog.ActiveDisplay.Name} · {_engine.State.Macros.Count} macros";
        SyncDisplayPickers();
    }

    /// <summary>
    /// The two display choices the show page needs: which display the four monitors are looking at,
    /// and which display Update Output publishes. The output choice follows the viewed display until
    /// the operator pins it, so a second screen can be lined up behind the live one.
    /// </summary>
    void SyncDisplayPickers()
    {
        if (ViewDisplaySelector is null || OutputDisplaySelector is null) return;
        _pickerSync = true;
        try
        {
            var names = _catalog.Displays.Select((display, index) => $"{index + 1} · {display.Name}").ToArray();
            if (ViewDisplaySelector.ItemsSource is not IEnumerable<string> view || !view.SequenceEqual(names))
                ViewDisplaySelector.ItemsSource = names;
            if (OutputDisplaySelector.ItemsSource is not IEnumerable<string> output || !output.SequenceEqual(names))
                OutputDisplaySelector.ItemsSource = names;
            var viewIndex = _catalog.Displays.FindIndex(display =>
                string.Equals(display.Id, _catalog.ActiveDisplay.Id, StringComparison.OrdinalIgnoreCase));
            if (viewIndex >= 0 && ViewDisplaySelector.SelectedIndex != viewIndex) ViewDisplaySelector.SelectedIndex = viewIndex;
            var outputIndex = _program is null ? -1 : _catalog.Displays.FindIndex(display =>
                string.Equals(display.Id, _program.OutputDisplayId, StringComparison.OrdinalIgnoreCase));
            if (outputIndex >= 0 && OutputDisplaySelector.SelectedIndex != outputIndex) OutputDisplaySelector.SelectedIndex = outputIndex;
        }
        finally { _pickerSync = false; }
    }

    void ViewDisplay_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_pickerSync || ViewDisplaySelector.SelectedIndex < 0
            || ViewDisplaySelector.SelectedIndex >= _catalog.Displays.Count) return;
        _catalog.SelectDisplay(ViewDisplaySelector.SelectedIndex);
        SyncDisplayPickers();
    }

    void OutputDisplay_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_pickerSync || _program is null || OutputDisplaySelector.SelectedIndex < 0
            || OutputDisplaySelector.SelectedIndex >= _catalog.Displays.Count) return;
        _program.SelectOutputDisplay(_catalog.Displays[OutputDisplaySelector.SelectedIndex].Id);
        SyncDisplayPickers();
    }

    static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
