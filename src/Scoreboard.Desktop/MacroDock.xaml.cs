using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// The Macros tab: a board of one-press buttons on the left, and the ordered step editor for the
/// selected button on the right. Macros live in the game state, so opening a saved game brings the
/// show's buttons back with it.
/// </summary>
public partial class MacroDock : UserControl
{
    // A firm threshold keeps a click on the edit handle from becoming a drag just because the
    // pointer moved a few pixels while the button went down. Dragging the whole card still works.
    const double MacroDragThreshold = 10;
    static readonly string[] MacroColors =
    [
        "#38D7A3", "#4C9AFF", "#FF6B6B", "#FFB86B",
        "#B98CFF", "#F1C40F", "#2ECC71", "#95A5A6"
    ];

    readonly GameEngine _engine;
    readonly MediaSession _session;
    readonly ScorebugCatalog? _catalog;
    string? _viewDisplayId;

    /// <summary>Which display this page's monitors look at. It is the page's own choice, separate
    /// from the console's output display, so lining up a second screen never moves the show.</summary>
    public string? ViewDisplayId => _viewDisplayId;

    public void SetViewDisplay(string? displayId)
    {
        _viewDisplayId = string.IsNullOrWhiteSpace(displayId) ? null : displayId;
        QueueShowMonitors();
    }

    /// <summary>Lets the Show window hand in its staged layout for any display, so the preview
    /// monitor shows the look Update Output would send rather than only the published one.</summary>
    public void SetPreviewLayoutProvider(Func<string, ScorebugLayout?>? provider)
    {
        _previewLayout = provider;
        QueueShowMonitors();
    }

    /// <summary>Repaints the show page monitors after a shared preview or staged look changed.</summary>
    public void RefreshMonitors() => QueueShowMonitors();

    ScorebugDisplay? ViewDisplay() => _catalog is null ? null
        : (_viewDisplayId is null ? null : _catalog.FindDisplay(_viewDisplayId)) ?? _catalog.ActiveDisplay;
    readonly MacroRunner _runner;
    readonly CueRunner _cues;
    readonly Action? _publishOutput;
    readonly Func<bool>? _liveState;
    readonly Action<bool>? _setLive;
    readonly Action? _openConditionals;
    readonly VenueControlRuntime? _venue;
    List<SavedMacro> _macros = [];
    SavedMacro? _draft;
    SavedMacro? _dragMacro;
    bool _dragging;
    Point _dragOrigin;
    bool _syncing;
    bool _dirty;
    bool _searchSync;
    bool _refreshingLayouts;
    string _macroSearch = "";
    // Every macro and step edit is a whole-board snapshot. Macros live in the game state, so one
    // JSON copy of the board plus the open draft is enough to step back and forward safely.
    readonly Stack<string> _historyUndo = new();
    readonly Stack<string> _historyRedo = new();
    sealed record MacroEditorState(string Macros, string Draft, bool Dirty);

    sealed record MacroDropTarget(int Row, int Column, bool NewRow);
    sealed record MacroPlacement(SavedMacro Macro, int Row, int Column);
    bool _editorVisible = true;
    readonly bool _compact;
    bool _engineHooked;
    bool _showHints;
    int _page;
    int _pageCount = 1;
    // Non-null while the board is showing one display output's dedicated macro section. Output
    // macros are stored with an OutputSlot, never with a page number, so they stay out of the
    // normal page list and out of Page 1/2/3 navigation.
    string? _outputSlot;
    int _cueSelection = -1;
    bool _cueSync;
    string _cueSignature = "";
    readonly PracticeTimer _practice = new();
    bool _pageNameSync;
    string? _previewMacroId;
    // The preview monitor follows the layout this window has staged for the display, so a preview
    // of a layout change looks the same here as it does in the multiview and the main preview.
    Func<string, ScorebugLayout?>? _previewLayout;
    readonly List<(string Slot, Image Image, TextBlock Caption)> _showMonitors = [];
    bool _monitorHooked;
    // Which Live Clips fill (0 = A … 11 = L) the Show page's two clip monitors show. They are
    // kept on the shared board so closing and reopening Show keeps the chosen fills.
    int _showClipFillA;
    int _showClipFillB = 1;

    sealed record KindChoice(MacroActionKind Kind, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record PlayerChoice(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record SceneChoice(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record EffectElementChoice(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record CommandChoice(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record SportValueChoice(string Id, string Label, bool Flag)
    {
        public override string ToString() => Label;
    }

    sealed record CustomValueChoice(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record ValueSourceChoice(MacroValueSource Source)
    {
        public override string ToString() => Source.Label;
    }

    sealed record MediaChoice(string Path, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record LayoutChoice(string DisplayId, string LayoutId, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record LayoutDisplayChoice(string DisplayId, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record MacroTriggerKindChoice(MacroTriggerKind Kind, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record TriggerCameraChoice(int Index, string Label)
    {
        public override string ToString() => Index < 0 ? "Any camera" : $"Camera {Index + 1} · {Label}";
    }

    sealed record DataFieldChoice(string Token, string Label)
    {
        public override string ToString() => Label;
    }

    bool _layerChoicesIncludeAll;

    sealed record ClockChoice(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record MacroPick(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    public event Action<string>? Status;

    /// <summary>Repaints the board after a theme or accent change.</summary>
    public void ApplyTheme(string theme)
    {
        var light = ThemeManager.Resolve(theme) == "Light";
        // Neutral operator shades, not the old blue-tinted navy, so the macro editor belongs to
        // the rest of the workspace in dark mode as well as light.
        Set("MacroPanelBrush", light ? "#FFFFFF" : "#080808");
        Set("MacroSurfaceBrush", light ? "#E5EAF0" : "#141414");
        Set("MacroInputBrush", light ? "#FFFFFF" : "#050505");
        Set("MacroTextBrush", light ? "#18202B" : "#F4F7FB");
        Set("MacroMutedBrush", light ? "#586576" : "#B0B0B0");
        Set("MacroBorderBrush", light ? "#B9C3CE" : "#383838");
        Set("MacroHoverBrush", light ? "#D9E2EC" : "#2A2A2A");

        var accent = UiPalette.Accent(PreferencesStore.Load());
        var soft = light ? UiPalette.Mix(accent, Colors.White, 0.78) : UiPalette.Soft(accent);
        Set("MacroAccentBrush", accent);
        Set("MacroAccentSoftBrush", soft);
        // Text sits on the soft fill, not on the bright accent itself. Reading contrast from the
        // accent made dark-theme buttons print dark-on-dark.
        Set("MacroAccentTextBrush", Readable(soft));
        Set("MacroSelectionBrush", soft);
        // The selection tint is never the same value as the box behind it, so the ordinary text
        // color is the reliable readable choice here in both themes.
        Set("MacroSelectionTextBrush", light ? "#18202B" : "#F4F7FB");
        RenderMacros();
        UpdateColorPreview();
        UpdateColorChoiceHighlight();
    }

    void Set(string key, string hex) => Set(key, (Color)ColorConverter.ConvertFromString(hex));

    void Set(string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        Resources[key] = brush;
    }

    static Color Readable(Color background)
    {
        var luminance = (0.299 * background.R + 0.587 * background.G + 0.114 * background.B) / 255;
        return luminance > 0.6 ? Color.FromRgb(24, 32, 43) : Colors.White;
    }

    public MacroDock(GameEngine engine, MediaSession session, string? theme = null, Action<string>? executeControl = null,
        ScorebugCatalog? catalog = null, Action? publishOutput = null,
        Func<bool>? liveState = null, Action<bool>? setLive = null, Action? openConditionals = null,
        bool compact = false, VenueControlRuntime? venueControl = null)
    {
        _compact = compact;
        InitializeComponent();
        _openConditionals = openConditionals;
        // A host that cannot open the rule editor leaves the button out instead of showing a dead one.
        ConditionalsButton.Visibility = openConditionals is null ? Visibility.Collapsed : Visibility.Visible;
        _engine = engine;
        _session = session;
        _catalog = catalog;
        _publishOutput = publishOutput;
        _liveState = liveState;
        _setLive = setLive;
        _venue = venueControl;
        _runner = new MacroRunner(engine, session, executeControl, catalog, publishOutput, venueControl);
        _cues = new CueRunner(engine, _runner);
        _practice.Tick += RefreshPracticeStatus;
        AttachEngine();
        AttachThumbnails();
        // The compact show page is a grid of small macro boxes, like a live-book page. The step
        // editor is still one click away, but it must not eat the space the buttons need.
        Loaded += (_, _) => { AttachEngine(); AttachMonitors(); AttachThumbnails(); };
        Unloaded += (_, _) => { DetachEngine(); DetachMonitors(); DetachThumbnails(); };
        // The board paints itself from its own palette so generated cards, the step list and the
        // editor all follow the active theme. Opting out keeps the window-wide theme pass from
        // flattening the card hierarchy and its accent.
        ThemeManager.SetSkipTheme(this, true);
        _showHints = TipsEnabled();
        MacroButtons.SizeChanged += (_, _) => UpdateCardWidths();
        BuildColorChoices();
        BuildShowMonitors();
        ApplyTheme(theme ?? PreferencesStore.Load().Theme);
        KindBox.ItemsSource = new[]
        {
            new KindChoice(MacroActionKind.Score, "Score — add points to a side"),
            new KindChoice(MacroActionKind.SetDown, "Down — set the current down"),
            new KindChoice(MacroActionKind.SetTimeouts, "Timeouts — set a side's remaining count"),
            new KindChoice(MacroActionKind.SetGameClock, "Game Clock — set the clock"),
            new KindChoice(MacroActionKind.SetPlayClock, "Play clock — set the clock"),
            new KindChoice(MacroActionKind.SetTimeoutClock, "Timeout clock — set the clock"),
            new KindChoice(MacroActionKind.SetPeriod, "Period — set the current period"),
            new KindChoice(MacroActionKind.PutOnAir, "Media — take a clip, mic, speaker or camera on air"),
            new KindChoice(MacroActionKind.TakeOffAir, "Media — take a clip, mic, speaker or camera off air"),
            new KindChoice(MacroActionKind.SwitchLayout, "Display layout — switch a chosen display to another layout"),
            new KindChoice(MacroActionKind.StoryboardScene, "Storyboard scene — take a scene and its transition"),
            new KindChoice(MacroActionKind.LayerEffect, "Layer effect — set blur or glow on one layer"),
            new KindChoice(MacroActionKind.LayoutLayer, "Layer — show or hide one layer of a layout"),
            new KindChoice(MacroActionKind.LayoutGroup, "Group — show or hide a Display Studio group"),
            new KindChoice(MacroActionKind.LayoutState, "State — take a saved layout look"),
            new KindChoice(MacroActionKind.LayoutData, "Data layers — turn off every layer showing a data field"),
            new KindChoice(MacroActionKind.LayoutObject, "Layout object — change the layout shown inside a live layout object"),
            new KindChoice(MacroActionKind.PenaltyFlag, "Flag — put a flag down or clear it"),
            new KindChoice(MacroActionKind.RosterStat, "Roster stat — change any player's stat"),
            new KindChoice(MacroActionKind.PlayerOnAir, "Player — put a chosen player on air"),
            new KindChoice(MacroActionKind.Control, "Console button — run any control action"),
            new KindChoice(MacroActionKind.SportValue, "Sport value — set any counter or flag"),
            new KindChoice(MacroActionKind.SetFootballDistance, "Football — set distance to go"),
            new KindChoice(MacroActionKind.SetFootballBallSpot, "Football — set ball spot"),
            new KindChoice(MacroActionKind.SetPossession, "Possession — set the team with the ball"),
            new KindChoice(MacroActionKind.CustomValue, "Custom value — set a value on the console"),
            new KindChoice(MacroActionKind.CopyValue, "Custom value — copy a live game value into it"),
            new KindChoice(MacroActionKind.Wait, "Wait — pause before the next step"),
            new KindChoice(MacroActionKind.ClockControl, "Clock — start, stop, toggle or reset a clock"),
            new KindChoice(MacroActionKind.CustomClock, "Custom clock — start, stop, toggle or reset a custom value clock"),
            new KindChoice(MacroActionKind.ClockMessage, "Clock message — the time, Final, End of Reg. or Halftime"),
            new KindChoice(MacroActionKind.MediaVolume, "Level — set a clip's level, or mute a speaker bus"),
            new KindChoice(MacroActionKind.TickerNews, "Ticker — replace the news headlines"),
            new KindChoice(MacroActionKind.RunMacro, "Run macro — chain another macro's steps"),
            new KindChoice(MacroActionKind.Note, "Note — a heading in the step list"),
            new KindChoice(MacroActionKind.Replay, "Replay — speed, set up a replay, or start it"),
            new KindChoice(MacroActionKind.VenueMoment, "Venue — fire a saved moment"),
            new KindChoice(MacroActionKind.VenueSend, "Venue — send a value to one device")
        };
        KindBox.SelectedIndex = 0;
        ReplayActionBox.ItemsSource = new[]
        {
            "Set up a replay at a point",
            "Start Replay",
            "Play / pause the replay",
            "Return to Live",
            "Change the replay speed"
        };
        ReplayActionBox.SelectedIndex = 0;
        TriggerKindBox.ItemsSource = new[]
        {
            new MacroTriggerKindChoice(MacroTriggerKind.CameraTaken, "Camera taken on a feed, source or PGM"),
            new MacroTriggerKindChoice(MacroTriggerKind.TransitionUsed, "A transition is used")
        };
        TriggerKindBox.SelectedIndex = 0;
        PreviewKeyDown += MacroDock_PreviewKeyDown;
        UpdateHistoryButtons();
        SideBox.ItemsSource = new[] { "Home", "Visitors" };
        SideBox.SelectedIndex = 0;
        ClockBox.ItemsSource = new[]
        {
            new ClockChoice("game", "Game Clock"),
            new ClockChoice("play", "Play clock"),
            new ClockChoice("timeout", "Timeout clock"),
            new ClockChoice("shot", "Shot clock"),
            new ClockChoice("stoppage", "Stoppage clock")
        };
        ClockBox.SelectedIndex = 0;
        ClockActionBox.ItemsSource = new[] { "Start", "Stop", "Toggle", "Reset" };
        ClockActionBox.SelectedIndex = 0;
        CustomClockActionBox.ItemsSource = new[] { "Start", "Stop", "Toggle", "Reset" };
        CustomClockActionBox.SelectedIndex = 0;
        ClockMessageBox.ItemsSource = new[] { "The time", "Final", "End of regulation", "Halftime" };
        ClockMessageBox.SelectedIndex = 0;
        VolumeModeBox.ItemsSource = new[] { "Set level", "Mute", "Unmute" };
        VolumeModeBox.SelectedIndex = 0;
        UpdateOutputButton.IsEnabled = _publishOutput is not null;
        LiveButton.IsEnabled = _setLive is not null;
        RefreshLiveButton();
        RefreshView();
        RefreshPractice();
        RefreshCues(force: true);
        if (_compact)
        {
            SetEditorVisible(false);
            // The Show page is a live book first: a smaller cue strip leaves room for another
            // two rows of macro buttons while keeping the cue list editable.
            CueWorkspace.Height = 86;
        }
    }

    /// <summary>True for the small live-book grid used by Control Room.</summary>
    public bool Compact => _compact;

    /// <summary>Show hides the cue editor entirely; the console keeps it on its own tab.</summary>
    public void SetCuePanelVisible(bool visible) =>
        CuePanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Keeps the board subscribed while it is hosted, including after a tab rehosts it.</summary>
    void AttachEngine()
    {
        if (_engineHooked) return;
        _engine.Changed += CueChanged;
        _engine.Changed += PracticeChanged;
        _engineHooked = true;
    }

    void DetachEngine()
    {
        if (!_engineHooked) return;
        _engine.Changed -= CueChanged;
        _engine.Changed -= PracticeChanged;
        _practice.Stop();
        _engineHooked = false;
    }

    /// <summary>
    /// Commits a macro field being typed when the game is saved or the operator leaves the tab, so
    /// the board in the file is the one they can see rather than only the last explicit Save macro.
    /// </summary>
    public void CommitPendingEdits()
    {
        if (_dirty) SaveDraft(false);
    }

    /// <summary>Reloads the saved buttons and refreshes the editor when it is safe to do so.</summary>
    public void RefreshView(bool force = false)
    {
        if (force)
        {
            _draft = null;
            _dirty = false;
            ClearMacroSearch();
            // A different game's board is a different history.
            _historyUndo.Clear();
            _historyRedo.Clear();
            UpdateHistoryButtons();
        }
        var selectedId = _draft?.Id;
        _macros = _engine.State.Macros.Select(macro => macro.Copy()).ToList();
        _pageCount = Math.Clamp(_engine.State.MacroPages, 1, 99);
        var pageMacros = PageMacros.ToList();
        if (pageMacros.Count > 0)
            _pageCount = Math.Max(_pageCount, pageMacros.Max(macro => macro.Page) + 1);
        _page = Math.Clamp(_page, 0, _pageCount - 1);
        if (_draft is null || !_dirty)
        {
            var selected = MacrosOnPage.FirstOrDefault(macro => macro.Id == selectedId) ?? MacrosOnPage.FirstOrDefault();
            _draft = selected?.Copy();
        }
        RenderMacros();
        LoadEditor();
        RefreshCues();
    }

    // ---------- run of show ----------

    void CueChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => RefreshCues())); return; }
        RefreshCues();
    }

    /// <summary>
    /// Repaints the cue list when its content or marker moved. A signature keeps the one-second
    /// clock updates from rebuilding the list sixty times a second.
    /// </summary>
    void RefreshCues(bool force = false)
    {
        var cues = _engine.State.Cues;
        var signature = $"{_engine.State.CueIndex}|{cues.Count}|" + string.Join("|", cues.Select(cue =>
            $"{cue.Id}:{cue.Armed}:{cue.Name}:{cue.MacroId}:{cue.Notes}"));
        if (!force && signature == _cueSignature) return;
        _cueSignature = signature;
        _cueSelection = Math.Clamp(_engine.State.CueIndex, 0, Math.Max(0, cues.Count - 1));
        _cueSync = true;
        CueList.ItemsSource = cues.Select((cue, index) =>
        {
            var macro = _engine.State.Macros.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, cue.MacroId, StringComparison.OrdinalIgnoreCase));
            var notes = string.IsNullOrWhiteSpace(cue.Notes) ? "" : $"  ·  {cue.Notes}";
            return $"{(index == _engine.State.CueIndex ? "▶" : " ")} {index + 1:00} {(cue.Armed ? "●" : "○")} {cue.DisplayName}  [{macro?.Label ?? "missing macro"}]{notes}";
        }).ToArray();
        CueEmptyText.Visibility = cues.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CueStatus.Text = _cues.Summary;
        if (cues.Count == 0)
        {
            CueNameBox.Text = "";
            CueNotesBox.Text = "";
        }
        else
        {
            CueList.SelectedIndex = _cueSelection;
            CueNameBox.Text = cues[_cueSelection].Name;
            CueNotesBox.Text = cues[_cueSelection].Notes;
        }
        CueList.IsEnabled = cues.Count > 0;
        _cueSync = false;
    }

    async void CueGo_Click(object sender, RoutedEventArgs e) => await RunGoAsync();

    /// <summary>The cue strip on the phone: current cue, what comes next, and the armed flag.</summary>
    public string CueJson()
    {
        var cues = _engine.State.Cues;
        var index = Math.Clamp(_engine.State.CueIndex, 0, Math.Max(0, cues.Count - 1));
        var cue = cues.Count == 0 ? null : cues[index];
        var next = cues.Count == 0 ? null : cues.Skip(index + 1).FirstOrDefault(candidate => candidate.Armed);
        return JsonSerializer.Serialize(new
        {
            index,
            count = cues.Count,
            name = cue?.DisplayName ?? "",
            notes = cue?.Notes ?? "",
            armed = cue?.Armed ?? false,
            next = next?.DisplayName ?? ""
        });
    }

    /// <summary>Runs a cue-strip button from the phone on the UI thread.</summary>
    public bool RemoteCue(string action)
    {
        switch (action)
        {
            case "go": _ = RunGoAsync(); return true;
            case "prev": CuePrevious_Click(this, new RoutedEventArgs()); return true;
            case "next": CueNext_Click(this, new RoutedEventArgs()); return true;
            case "skip": CueSkip_Click(this, new RoutedEventArgs()); return true;
            case "arm": CueArm_Click(this, new RoutedEventArgs()); return true;
            default: return false;
        }
    }

    async Task RunGoAsync()
    {
        SaveDraft(false);
        var message = await _cues.GoAsync();
        CueStatus.Text = message;
        Status?.Invoke(message);
        RefreshCues(force: true);
    }

    void CuePrevious_Click(object sender, RoutedEventArgs e)
    {
        SaveDraft(false);
        var message = _cues.Previous();
        CueStatus.Text = message;
        Status?.Invoke(message);
        RefreshCues(force: true);
    }

    void CueNext_Click(object sender, RoutedEventArgs e)
    {
        SaveDraft(false);
        var message = _cues.Next();
        CueStatus.Text = message;
        Status?.Invoke(message);
        RefreshCues(force: true);
    }

    void CueSkip_Click(object sender, RoutedEventArgs e)
    {
        var message = _cues.Skip();
        CueStatus.Text = message;
        Status?.Invoke(message);
        RefreshCues(force: true);
    }

    void CueAdd_Click(object sender, RoutedEventArgs e)
    {
        SaveDraft(false);
        var macro = _draft ?? _engine.State.Macros.FirstOrDefault();
        if (macro is null)
        {
            Status?.Invoke("CUE · create a macro first, then add it as a cue");
            return;
        }
        var cues = _engine.State.Cues;
        var cue = new ShowCue
        {
            MacroId = macro.Id,
            Name = macro.Label,
            Section = macro.OutputSlot.Length > 0 ? OutputSlotName(macro.OutputSlot)
                : macro.Page == 0 ? "" : $"Page {macro.Page + 1}"
        };
        var at = cues.Count == 0 ? 0 : Math.Clamp(_engine.State.CueIndex + 1, 0, cues.Count);
        cues.Insert(at, cue);
        _engine.State.CueIndex = at;
        _engine.RecordEvent("Cue", $"Added cue {at + 1} · {cue.DisplayName}");
        RefreshCues(force: true);
        Status?.Invoke($"CUE · added {cue.DisplayName}");
    }

    void CueRemove_Click(object sender, RoutedEventArgs e)
    {
        var cues = _engine.State.Cues;
        if (cues.Count == 0) return;
        var index = Math.Clamp(_cueSelection, 0, cues.Count - 1);
        var removed = cues[index];
        cues.RemoveAt(index);
        _engine.State.CueIndex = Math.Clamp(index, 0, Math.Max(0, cues.Count - 1));
        _engine.RecordEvent("Cue", $"Removed cue · {removed.DisplayName}");
        RefreshCues(force: true);
    }

    void CueUp_Click(object sender, RoutedEventArgs e) => MoveCue(-1);
    void CueDown_Click(object sender, RoutedEventArgs e) => MoveCue(1);

    void MoveCue(int delta)
    {
        if (!_cues.Move(delta)) return;
        RefreshCues(force: true);
    }

    void CueArm_Click(object sender, RoutedEventArgs e)
    {
        if (_cues.ToggleArmed(_cueSelection)) RefreshCues(force: true);
    }

    void CueList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_cueSync || CueList.SelectedIndex < 0) return;
        _cueSelection = CueList.SelectedIndex;
        _cues.Jump(_cueSelection);
        RefreshCues(force: true);
    }

    async void CueList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (CueList.SelectedIndex < 0) return;
        _cues.Jump(CueList.SelectedIndex);
        await RunGoAsync();
    }

    void CueName_Changed(object sender, TextChangedEventArgs e)
    {
        if (_cueSync || _cueSelection < 0 || _cueSelection >= _engine.State.Cues.Count) return;
        _engine.State.Cues[_cueSelection].Name = CueNameBox.Text.Trim();
        _cueSignature = "";
        CueStatus.Text = _cues.Summary;
    }

    void CueNotes_Changed(object sender, TextChangedEventArgs e)
    {
        if (_cueSync || _cueSelection < 0 || _cueSelection >= _engine.State.Cues.Count) return;
        _engine.State.Cues[_cueSelection].Notes = CueNotesBox.Text.Trim();
        _cueSignature = "";
    }

    /// <summary>Space, Page Up and Page Down drive the cue list from anywhere on this tab.</summary>
    public bool HandleTransportKey(Key key)
    {
        if (Visibility != Visibility.Visible) return false;
        switch (key)
        {
            case Key.Space:
                _ = RunGoAsync();
                return true;
            case Key.PageUp:
                CuePrevious_Click(this, new RoutedEventArgs());
                return true;
            case Key.PageDown:
                CueNext_Click(this, new RoutedEventArgs());
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Mirrors the console's Live toggle on the macro board. The board can pause the live feed
    /// while a multi-step sequence is being lined up, then publish it with Update Output.
    /// </summary>
    public void SyncLiveState(bool live)
    {
        LiveButton.Content = live ? "Live: ON" : "Live: OFF";
        LiveButton.Foreground = live
            ? (Brush)Resources["MacroAccentBrush"]
            : (Brush)Resources["MacroMutedBrush"];
    }

    void RefreshLiveButton() => SyncLiveState(_liveState?.Invoke() ?? true);

    void Conditionals_Click(object sender, RoutedEventArgs e) => _openConditionals?.Invoke();

    void UpdateOutput_Click(object sender, RoutedEventArgs e)
    {
        if (_dirty) SaveDraft(false);
        _publishOutput?.Invoke();
        EditStatus.Text = "PUBLISHED";
        Status?.Invoke("MACRO · staged values published to air");
    }

    void Live_Click(object sender, RoutedEventArgs e)
    {
        if (_setLive is null) return;
        var next = !(_liveState?.Invoke() ?? true);
        _setLive(next);
        SyncLiveState(next);
        Status?.Invoke(next ? "MACRO · live feed resumed" : "MACRO · live feed paused · Update Output still publishes");
    }

    /// <summary>Turns the drag/click caption on and off with Preferences → Show heading tips.</summary>
    public void SetHintVisibility(bool show)
    {
        if (_showHints == show) return;
        _showHints = show;
        RenderMacros();
    }

    static bool TipsEnabled()
    {
        try { return PreferencesStore.Load().ShowHeadingHints; } catch { return false; }
    }

    void UpdatePageBar()
    {
        var output = _outputSlot is not null;
        PageLabel.Text = output ? $"OUTPUT · {OutputSlotName(_outputSlot!)}" : $"PAGE {_page + 1} / {_pageCount}";
        _pageNameSync = true;
        try { PageNameBox.Text = output ? "" : PageName(_page); }
        finally { _pageNameSync = false; }
        PageNameBox.IsEnabled = !output;
        RemovePageButton.IsEnabled = !output && _pageCount > 1;
        PrevPageButton.IsEnabled = !output && _page > 0;
        NextPageButton.IsEnabled = !output && _page < _pageCount - 1;
        AddPageButton.IsEnabled = !output && _pageCount < 99;
        OutputSectionBackButton.Visibility = output ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Shows the dedicated board for one display output monitor. It is a separate
    /// section, not a page: its macros never appear on the numbered pages and the page controls
    /// are disabled until the operator returns.</summary>
    void OpenOutputSection(string slot)
    {
        if (string.Equals(_outputSlot, slot, StringComparison.OrdinalIgnoreCase)) return;
        SaveDraft(false);
        ClearMacroSearch();
        _outputSlot = slot;
        _draft = MacrosOnPage.FirstOrDefault()?.Copy();
        _dirty = false;
        _previewMacroId = null;
        RenderMacros();
        LoadEditor();
        Status?.Invoke($"MACRO · {OutputSlotName(slot)} macros · separate from the show pages");
    }

    void OutputSectionBack_Click(object sender, RoutedEventArgs e) => CloseOutputSection();
    void OutputMacroA_Click(object sender, RoutedEventArgs e) => OpenOutputSection("A");
    void OutputMacroB_Click(object sender, RoutedEventArgs e) => OpenOutputSection("B");
    void OutputMacroLive_Click(object sender, RoutedEventArgs e) => OpenOutputSection("LIVE");
    void OutputMacroPreview_Click(object sender, RoutedEventArgs e) => OpenOutputSection("PREVIEW");

    void CloseOutputSection()
    {
        if (_outputSlot is null) return;
        SaveDraft(false);
        ClearMacroSearch();
        _outputSlot = null;
        _draft = MacrosOnPage.FirstOrDefault()?.Copy();
        _dirty = false;
        RenderMacros();
        LoadEditor();
        Status?.Invoke($"MACRO · Page {_page + 1} of {_pageCount}");
    }

    void PreviousPage_Click(object sender, RoutedEventArgs e) => SwitchPage(-1);
    void NextPage_Click(object sender, RoutedEventArgs e) => SwitchPage(1);

    void SwitchPage(int delta)
    {
        if (_outputSlot is not null) { CloseOutputSection(); return; }
        var target = Math.Clamp(_page + delta, 0, _pageCount - 1);
        if (target == _page) return;
        SaveDraft(false);
        ClearMacroSearch();
        _page = target;
        _draft = MacrosOnPage.FirstOrDefault()?.Copy();
        _dirty = false;
        RenderMacros();
        LoadEditor();
        Status?.Invoke($"MACRO · Page {_page + 1} of {_pageCount}");
    }

    string PageName(int page)
    {
        var names = _engine.State.MacroPageNames;
        return page >= 0 && page < names.Count ? names[page] : "";
    }

    void PageName_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_pageNameSync || _outputSlot is not null) return;
        var names = Enumerable.Range(0, _pageCount)
            .Select(index => index == _page ? PageNameBox.Text : PageName(index)).ToList();
        _engine.StorePageNames(names);
    }

    void RemovePage_Click(object sender, RoutedEventArgs e)
    {
        if (_outputSlot is not null || _pageCount <= 1) return;
        SaveDraft(false);
        _macros.RemoveAll(macro => string.IsNullOrEmpty(macro.OutputSlot) && macro.Page == _page);
        var names = Enumerable.Range(0, _pageCount).Where(index => index != _page).Select(PageName).ToList();
        foreach (var macro in _macros.Where(macro => macro.Page > _page)) macro.Page--;
        _pageCount--;
        _page = Math.Clamp(_page, 0, _pageCount - 1);
        _draft = MacrosOnPage.FirstOrDefault()?.Copy();
        _dirty = false;
        StoreBoard();
        _engine.StorePageNames(names);
        ClearMacroSearch();
        RenderMacros();
        LoadEditor();
        Status?.Invoke($"MACRO · Removed page · {_pageCount} left");
    }

    void AddPage_Click(object sender, RoutedEventArgs e)
    {
        if (_pageCount >= 99) return;
        if (_outputSlot is not null) CloseOutputSection();
        SaveDraft(false);
        _pageCount++;
        _page = _pageCount - 1;
        _draft = null;
        ClearMacroSearch();
        _dirty = false;
        StoreBoard();
        RenderMacros();
        LoadEditor();
        Status?.Invoke($"MACRO · Added blank page {_page + 1}");
    }

    public bool EditorVisible => _editorVisible;

    public void ToggleEditorVisibility() => SetEditorVisible(!_editorVisible);

    public void SetEditorVisible(bool visible)
    {
        _editorVisible = visible;
        MacroEditorColumn.Width = _editorVisible ? new GridLength(358) : new GridLength(0);
        MacroEditorSplitterColumn.Width = _editorVisible ? new GridLength(8) : new GridLength(0);
        MacroEditor.Visibility = _editorVisible ? Visibility.Visible : Visibility.Collapsed;
        MacroEditorSplitter.Visibility = _editorVisible ? Visibility.Visible : Visibility.Collapsed;
        EditorToggleButton.Content = _editorVisible ? "Hide editor" : "Show editor";
        // The board has not arranged at its new width yet; let layout settle, then fit the cards
        // so the chosen density uses the whole page instead of the old count.
        Dispatcher.BeginInvoke(new Action(RenderMacros), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    void ToggleEditor_Click(object sender, RoutedEventArgs e) => SetEditorVisible(!_editorVisible);

    double CardGap => _compact ? 4 : 8;

    // The grid uses fixed cell heights. With auto rows, a tile spanning two rows only grew
    // its own content box, so the tall and large size choices looked identical to 1 x 1.
    double MacroCellHeight => _compact ? 52 : 84;

    /// <summary>The tile span the operator chose. Media macros use the same size choices as every
    /// other macro; a poster adapts to a one-row card instead of forcing it to be tall.</summary>
    int EffectiveRowSpan(SavedMacro macro) => Math.Clamp(macro.RowSpan, 1, 2);

    // Any step that plays, queues, stops or sets the level of a clip carries that clip's path.
    static bool IsMediaAction(MacroAction action) => action.Kind is MacroActionKind.PlayVideo
        or MacroActionKind.PutOnAir or MacroActionKind.TakeOffAir or MacroActionKind.MediaVolume;

    static string MediaKey(string? path)
    {
        var clean = (path ?? "").Trim();
        if (clean.Length == 0) return "";
        try { return Path.GetFullPath(clean).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch { return clean; }
    }

    static bool SameMediaPath(string? left, string? right)
    {
        var a = MediaKey(left);
        var b = MediaKey(right);
        if (a.Length == 0 || b.Length == 0) return false;
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
        // Older shows and library entries sometimes store only the file name, so accept a
        // filename match when the full path is not written down.
        return string.Equals(Path.GetFileName(a), Path.GetFileName(b), StringComparison.OrdinalIgnoreCase)
            && (a.IndexOfAny(['\\', '/', ':']) < 0 || b.IndexOfAny(['\\', '/', ':']) < 0);
    }

    MediaEntry? FindLibraryMedia(string? path)
    {
        var wanted = MediaKey(path);
        if (wanted.Length == 0) return null;
        var library = _session.Library;
        var exact = library.FirstOrDefault(item =>
            string.Equals(MediaKey(item.Path), wanted, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;
        var fileName = Path.GetFileName(wanted);
        if (fileName.Length == 0) return null;
        var named = library.Where(item =>
            string.Equals(Path.GetFileName((item.Path ?? "").Trim()), fileName, StringComparison.OrdinalIgnoreCase)).ToList();
        if (named.Count != 0) return named[0];
        // A show copied to another machine can keep an old absolute path beside a library
        // entry stored relative to the media folder. Match the longest tail while still
        // requiring more than one path segment so two short names never collide.
        var tailMatch = library.FirstOrDefault(item =>
        {
            var candidate = MediaKey(item.Path);
            if (candidate.Length == 0) return false;
            var a = wanted.Replace('\\', '/');
            var b = candidate.Replace('\\', '/');
            return (a.EndsWith(b, StringComparison.OrdinalIgnoreCase) || b.EndsWith(a, StringComparison.OrdinalIgnoreCase))
                && Math.Min(a.Length, b.Length) > fileName.Length + 1;
        });
        return tailMatch;
    }

    MediaEntry? MediaFor(SavedMacro macro)
    {
        foreach (var action in macro.Actions)
        {
            if (!IsMediaAction(action)) continue;
            var path = (action.Path ?? "").Trim();
            if (path.Length == 0) continue;
            var entry = FindLibraryMedia(path);
            if (entry is not null) return entry;
            if (File.Exists(path)) return new MediaEntry(path, Name: action.Label);
        }
        return null;
    }

    ImageSource? MediaThumbnail(MediaEntry entry)
    {
        if (entry.IsCamera)
        {
            try { return CameraFeed.Get(entry.CameraIndex).LastFrame; } catch { return null; }
        }
        return _session.Thumbnail(entry);
    }

    double CardWidth()
    {
        var available = MacroButtons.ActualWidth;
        if (available <= 0) available = Math.Max(360, ActualWidth - (_editorVisible ? 380 : 16));
        // Every card carries a right margin, including the last one in the row, so the width must
        // leave room for all the gaps; subtracting only the spaces between cards made the last
        // card wrap.
        var columns = MacroColumns();
        // Leave a half-pixel of slack so layout rounding can never push the last card onto a
        // second row when the board is exactly wide enough.
        return Math.Max(24, (available - columns * CardGap - 0.5) / columns);
    }

    int MacroColumns() => _compact
        ? (_editorVisible ? 7 : 12)
        : (_editorVisible ? 5 : 9);

    void UpdateCardWidths()
    {
        var width = CardWidth();
        foreach (var card in MacroButtons.Children.OfType<Border>())
        {
            if (card.Tag is not SavedMacro macro) continue;
            if (macro.ColumnSpan > 1)
            {
                card.Width = double.NaN;
                card.HorizontalAlignment = HorizontalAlignment.Stretch;
            }
            else
            {
                card.Width = width;
                card.HorizontalAlignment = HorizontalAlignment.Left;
            }
        }
    }

    IEnumerable<SavedMacro> MacrosOnPage => _outputSlot is null
        ? _macros.Where(macro => string.IsNullOrEmpty(macro.OutputSlot) && macro.Page == _page)
        : _macros.Where(macro => string.Equals(macro.OutputSlot, _outputSlot, StringComparison.OrdinalIgnoreCase));

    IEnumerable<SavedMacro> PageMacros => _macros.Where(macro => string.IsNullOrEmpty(macro.OutputSlot));

    bool MacroMatchesSearch(SavedMacro macro) =>
        _macroSearch.Length == 0 || (macro.Label ?? "").Contains(_macroSearch, StringComparison.OrdinalIgnoreCase);

    void MacroSearch_Changed(object sender, TextChangedEventArgs e)
    {
        if (_searchSync) return;
        _macroSearch = (MacroSearchBox?.Text ?? "").Trim();
        RenderMacros();
    }

    void ClearMacroSearch()
    {
        _macroSearch = "";
        if (MacroSearchBox is null) return;
        if (MacroSearchBox.Text.Length == 0) return;
        _searchSync = true;
        try { MacroSearchBox.Text = ""; }
        finally { _searchSync = false; }
    }

    static string OutputSlotName(string slot) => slot switch
    {
        "A" => "CLIPS · FILL A",
        "B" => "CLIPS · FILL B",
        "LIVE" => "LIVE · PROGRAMME",
        "PREVIEW" => "PREVIEW · NEXT",
        _ => slot
    };

    void StoreBoard() => _engine.StoreMacros(_macros, _pageCount);

    /// <summary>The fill shown by the Show page's first clip monitor (0 = Fill A … 11 = Fill L).</summary>
    public int ShowClipFillA => _showClipFillA;

    /// <summary>The fill shown by the Show page's second clip monitor (0 = Fill A … 11 = Fill L).</summary>
    public int ShowClipFillB => _showClipFillB;

    /// <summary>Readable fill name, for example Fill A or Fill L.</summary>
    public static string ShowFillName(int fill) =>
        $"FILL {(char)('A' + Math.Clamp(fill, 0, LiveClipsBus.FillCount - 1))}";

    /// <summary>Chooses which fill the Show page clip monitor for slot A or B shows.</summary>
    public void SetShowClipFill(string slot, int fill)
    {
        fill = Math.Clamp(fill, 0, LiveClipsBus.FillCount - 1);
        if (string.Equals(slot, "B", StringComparison.OrdinalIgnoreCase))
        {
            if (_showClipFillB == fill) return;
            _showClipFillB = fill;
        }
        else
        {
            if (_showClipFillA == fill) return;
            _showClipFillA = fill;
        }
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(RefreshShowMonitors)); return; }
        RefreshShowMonitors();
    }

    string ShowMonitorHeading(string slot) => slot switch
    {
        "A" => $"CLIPS · {ShowFillName(_showClipFillA)}",
        "B" => $"CLIPS · {ShowFillName(_showClipFillB)}",
        _ => OutputSlotName(slot)
    };

    /// <summary>
    /// CLEAR ALL for the Show page: takes every clip, replay, camera and microphone off every live
    /// output and leaves the published layouts on screen. The library, folders and macros stay.
    /// </summary>
    public bool ClearLiveOutputs()
    {
        if (_session is null)
        {
            Status?.Invoke("CLEAR ALL · no media session is attached");
            return false;
        }
        _session.ClearLiveOutputs();
        _previewMacroId = null;
        LiveClipsBus.Shared.SetLive("Layout", null);
        LiveClipsBus.Shared.SetPreview("Nothing staged", null);
        Status?.Invoke("ALL LIVE OUTPUTS CLEARED · clips, replays, cameras and microphones are off air");
        RefreshShowMonitors();
        return true;
    }

    // ---------- show page monitors ----------

    void BuildShowMonitors()
    {
        ShowMonitors.Children.Clear();
        _showMonitors.Clear();
        ShowMonitors.Visibility = _compact ? Visibility.Visible : Visibility.Collapsed;
        OutputMacroBar.Visibility = _compact ? Visibility.Visible : Visibility.Collapsed;
        // The four pictures are 16:9 like every display, not short banners. The grid has four equal
        // columns, so its height is the cell width converted to 16:9.
        ShowMonitors.SizeChanged += (_, _) => SizeShowMonitors();
        AddMonitor("A", ShowMonitorHeading("A"), "#3D8FB8");
        AddMonitor("B", ShowMonitorHeading("B"), "#8A6BC8");
        AddMonitor("LIVE", "LIVE · PROGRAMME", "#E63B3B");
        AddMonitor("PREVIEW", "PREVIEW · NEXT", "#38D7A3");
        SizeShowMonitors();
        RefreshShowMonitors();
    }

    void SizeShowMonitors()
    {
        if (ShowMonitors.ActualWidth <= 0) return;
        // Four 16:9 pictures, but never taller than a preview strip: on a wide screen the old
        // uncapped height turned each fill monitor into a billboard and pushed the macro board
        // off the page.
        var wanted = Math.Clamp(Math.Round(ShowMonitors.ActualWidth / 4 * 9 / 16), 48, 112);
        if (Math.Abs(ShowMonitors.Height - wanted) > 0.5) ShowMonitors.Height = wanted;
    }

    void AddMonitor(string slot, string label, string accent)
    {
        var image = new Image { Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var caption = new TextBlock
        {
            Text = label, FontSize = 8, FontWeight = FontWeights.Bold, Foreground = Brushes.White,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(6, 3, 6, 3)
        };
        var plate = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xD8, 0, 0, 0)),
            CornerRadius = new CornerRadius(4), Margin = new Thickness(5),
            VerticalAlignment = VerticalAlignment.Bottom, Child = caption
        };
        var grid = new Grid { Background = Brushes.Black, ClipToBounds = true };
        grid.Children.Add(image);
        grid.Children.Add(plate);
        var card = new Border
        {
            Margin = new Thickness(0, 0, 6, 0), CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(2), BorderBrush = (Brush)new BrushConverter().ConvertFromString(accent)!,
            ClipToBounds = true, Child = grid, Cursor = Cursors.Hand,
            ToolTip = $"{label} · what this monitor is showing · click for this output's own macros"
        };
        ThemeManager.SetSkipTheme(card, true);
        card.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            OpenOutputSection(slot);
        };
        ShowMonitors.Children.Add(card);
        _showMonitors.Add((slot, image, caption));
    }

    void AttachMonitors()
    {
        if (_monitorHooked || !_compact) return;
        _monitorHooked = true;
        LiveClipsBus.Shared.Changed += QueueShowMonitors;
        LiveClipsBus.Shared.PictureChanged += RefreshFeedMonitors;
        if (_catalog is not null) _catalog.Changed += QueueShowMonitors;
        _engine.Changed += QueueShowMonitors;
        RefreshShowMonitors();
    }

    void DetachMonitors()
    {
        if (!_monitorHooked) return;
        _monitorHooked = false;
        LiveClipsBus.Shared.Changed -= QueueShowMonitors;
        LiveClipsBus.Shared.PictureChanged -= RefreshFeedMonitors;
        if (_catalog is not null) _catalog.Changed -= QueueShowMonitors;
        _engine.Changed -= QueueShowMonitors;
    }

    bool _thumbHooked;

    /// <summary>A macro that plays media shows its poster on the button. Decoded thumbnails arrive
    /// after the card is built, so the board repaints when the media session finishes one.</summary>
    void AttachThumbnails()
    {
        if (_thumbHooked) return;
        _thumbHooked = true;
        _session.ThumbnailReady += MacroThumbnailReady;
    }

    void DetachThumbnails()
    {
        if (!_thumbHooked) return;
        _thumbHooked = false;
        _session.ThumbnailReady -= MacroThumbnailReady;
    }

    void MacroThumbnailReady(string path)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => MacroThumbnailReady(path)); return; }
        if (_macros.Any(macro => macro.Actions.Any(action =>
                IsMediaAction(action) && SameMediaPath(action.Path, path))))
            RenderMacros();
    }

    bool _monitorQueued;

    /// <summary>
    /// A live composite takes a few milliseconds to draw. Catalog edits arrive in bursts (a node
    /// package, a layout drag), so the monitors coalesce into one background repaint instead of
    /// rendering the wall once per property change and stalling the dispatcher other services need.
    /// </summary>
    void QueueShowMonitors()
    {
        if (_monitorQueued) return;
        _monitorQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _monitorQueued = false;
            RefreshShowMonitors();
        }));
    }

    void RefreshShowMonitors()
    {
        if (!Dispatcher.CheckAccess()) { QueueShowMonitors(); return; }
        if (!_compact || _showMonitors.Count == 0 || !IsLoaded) return;
        var bus = LiveClipsBus.Shared;
        var viewed = ViewDisplay();
        var displayId = (viewed ?? _catalog!.ActiveDisplay).Id;
        var published = _catalog!.PublishedCompositeOf(displayId);
        // Both pictures read the working game, so a macro that changes a score or a clock shows
        // here at once even while MacroRunner holds the audience output on the published state.
        var live = LiveThumbnail(published);
        var staged = _previewLayout?.Invoke(displayId) ?? published;
        var previewPicture = string.Equals(staged.Id, published.Id, StringComparison.OrdinalIgnoreCase)
            ? live : LiveThumbnail(staged);
        var liveLabel = string.Equals(bus.LiveLabel, "Layout", StringComparison.OrdinalIgnoreCase)
            ? published.Name : bus.LiveLabel;
        var preview = _previewMacroId is null ? null
            : _macros.FirstOrDefault(macro => macro.Id == _previewMacroId)?.Label;
        SetMonitor("A", ShowMonitorHeading("A"), bus.FillPictureFor(_showClipFillA), bus.FillLabelFor(_showClipFillA));
        SetMonitor("B", ShowMonitorHeading("B"), bus.FillPictureFor(_showClipFillB), bus.FillLabelFor(_showClipFillB));
        SetMonitor("LIVE", "LIVE · PROGRAMME", live ?? bus.LivePicture, liveLabel);
        // The preview monitor is never blank: it shows the working program picture, and names
        // the macro that last changed it when there is one.
        SetMonitor("PREVIEW", "PREVIEW · NEXT", previewPicture ?? live ?? bus.PreviewPicture, preview ?? "Working state");
    }

    /// <summary>A live fill frame arrived: only the two fill monitors change, so the programme and
    /// preview composites are not re-rendered at video rate.</summary>
    void RefreshFeedMonitors()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(RefreshFeedMonitors); return; }
        if (!_compact || _showMonitors.Count == 0 || !IsLoaded) return;
        var bus = LiveClipsBus.Shared;
        SetMonitor("A", ShowMonitorHeading("A"), bus.FillPictureFor(_showClipFillA), bus.FillLabelFor(_showClipFillA));
        SetMonitor("B", ShowMonitorHeading("B"), bus.FillPictureFor(_showClipFillB), bus.FillLabelFor(_showClipFillB));
    }

    void SetMonitor(string slot, string heading, ImageSource? picture, string caption)
    {
        var monitor = _showMonitors.FirstOrDefault(item => item.Slot == slot);
        if (monitor.Image is null) return;
        monitor.Image.Source = picture;
        monitor.Caption.Text = $"{heading}  ·  {caption}";
    }

    /// <summary>A snapshot of one layout against the working game for the live and preview monitors.</summary>
    ImageSource? LiveThumbnail(ScorebugLayout? layout = null)
    {
        if (_catalog is null) return null;
        try
        {
            layout ??= _catalog.PublishedCompositeOf((ViewDisplay() ?? _catalog.ActiveDisplay).Id);
            // Render at twice the monitor's size so the live and preview pictures stay sharp when
            // the strip is on a wide screen; a 320-wide snapshot was visibly soft.
            const int width = 640, height = 360;
            var view = new ScorebugCanvasView(_catalog, _engine, stateProvider: () => _engine.State,
                playback: null, layoutProvider: () => layout)
            {
                Width = width, Height = height
            };
            view.ShowAllLayers();
            view.Measure(new Size(width, height));
            view.Arrange(new Rect(0, 0, width, height));
            view.UpdateLayout();
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(view);
            bitmap.Freeze();
            view.Dispose();
            return bitmap;
        }
        catch { return null; }
    }

    void RenderMacros()
    {
        MacroButtons.Children.Clear();
        MacroButtons.RowDefinitions.Clear();
        MacroButtons.ColumnDefinitions.Clear();
        var columns = MacroColumns();
        for (var column = 0; column < columns; column++)
            MacroButtons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var allPlacements = LayoutMacros(columns);
        var placements = _macroSearch.Length == 0
            ? allPlacements
            : allPlacements.Where(placement => MacroMatchesSearch(placement.Macro)).ToList();
        var pageHasMacros = MacrosOnPage.Any();
        EmptyText.Visibility = placements.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = pageHasMacros && _macroSearch.Length > 0 && placements.Count == 0
            ? $"No macros match “{_macroSearch}”. Clear FIND to see all macros on this page."
            : _outputSlot is not null
                ? $"{OutputSlotName(_outputSlot)} has no macros yet. Press + New macro to build this output's own section."
                : _pageCount > 1
                    ? $"Page {_page + 1} is empty. Press + New macro to put a button here, or use ◀ / ▶ to change pages."
                    : "No macros yet. Choose New macro, add a few steps, then press the macro card to run them together.";
        var rows = placements.Count == 0 ? 0 : placements.Max(placement => placement.Row + EffectiveRowSpan(placement.Macro));
        for (var row = 0; row < rows; row++)
            MacroButtons.RowDefinitions.Add(new RowDefinition { Height = new GridLength(MacroCellHeight) });
        // Empty rows in an explicit layout stay real drop targets instead of collapsing to zero
        // height. A hidden spacer makes the gap visible to hit testing without drawing a card.
        for (var row = 0; row < rows; row++)
        {
            if (placements.Any(placement => placement.Row <= row && row < placement.Row + EffectiveRowSpan(placement.Macro))) continue;
            var spacer = new Border
            {
                Height = MacroCellHeight,
                Background = Brushes.Transparent,
                IsHitTestVisible = false,
                Tag = "spacer"
            };
            Grid.SetRow(spacer, row);
            Grid.SetColumn(spacer, 0);
            Grid.SetColumnSpan(spacer, columns);
            MacroButtons.Children.Add(spacer);
        }
        foreach (var placement in placements)
        {
            var card = BuildMacroCard(placement.Macro);
            var columnSpan = Math.Clamp(placement.Macro.ColumnSpan, 1, Math.Min(2, columns));
            var rowSpan = EffectiveRowSpan(placement.Macro);
            // A spanning card stretches across its cells; an explicit width would overflow them.
            card.Width = columnSpan > 1 ? double.NaN : CardWidth();
            card.HorizontalAlignment = columnSpan > 1 ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
            Grid.SetRow(card, placement.Row);
            Grid.SetColumn(card, placement.Column);
            Grid.SetColumnSpan(card, columnSpan);
            Grid.SetRowSpan(card, rowSpan);
            MacroButtons.Children.Add(card);
        }
    }

    Border BuildMacroCard(SavedMacro macro)
    {
        var customColor = ParseColor(macro.Color);
        var card = new Border
        {
            Width = CardWidth(),
            Margin = new Thickness(0, 0, CardGap, CardGap),
            Padding = new Thickness(_compact ? 3 : 8),
            Background = (Brush)Resources["MacroSurfaceBrush"],
            BorderBrush = customColor is Color cardColor ? ColorBrush(cardColor) : (Brush)Resources["MacroBorderBrush"],
            BorderThickness = new Thickness(customColor is null ? 1 : 2),
            CornerRadius = new CornerRadius(_compact ? 5 : 9),
            Tag = macro
        };
        card.PreviewMouseLeftButtonDown += MacroCard_MouseDown;
        // Use the bubbling event here, not the preview event: the header's MouseUp needs to
        // arrive before the card clears the press, otherwise a header click never edits.
        card.MouseLeftButtonUp += MacroCard_MouseUp;
        // The card's child fills the whole cell. A StackPanel packed the header and the button at
        // the top and left the rest of the tinted card showing below it, so the card border read as
        // twice as thick along the bottom half of every button.
        var stack = new DockPanel { LastChildFill = true };
        // The handle is a real, always-visible drag surface. The old card-only preview handler
        // was swallowed by the run Button, which is why dragging a macro did nothing.
        var header = new Border
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(4, 3, 4, 5),
            MinHeight = 20,
            Cursor = Cursors.SizeAll,
            Tag = macro,
            ToolTip = "Drag to any cell · click or double-click to edit · right-click for Edit / Delete"
        };
        if (_compact)
        {
            // The tiny live-book button keeps the drag surface but gives the label every pixel.
            header.MinHeight = 6;
            header.Padding = new Thickness(0);
        }
        else if (_showHints)
        {
            header.Child = new TextBlock
            {
                Text = "⠿  DRAG · CLICK TO EDIT",
                FontSize = 9,
                FontWeight = FontWeights.Bold,
                Foreground = (Brush)Resources["MacroMutedBrush"]
            };
        }
        else
        {
            // Keep a thin, wordless handle so drag, click-to-edit and double-click still work;
            // only the tip text is hidden with the heading-tip preference.
            header.MinHeight = 8;
            header.Padding = new Thickness(0);
            header.ToolTip = null;
        }
        header.MouseLeftButtonDown += MacroHeader_MouseDown;
        header.MouseLeftButtonUp += MacroHeader_MouseUp;
        DockPanel.SetDock(header, Dock.Top);
        stack.Children.Add(header);
        var content = new StackPanel();
        var media = MediaFor(macro);
        var singleRow = EffectiveRowSpan(macro) == 1;
        UIElement runContent;
        if (media is not null && singleRow)
        {
            // A one-row card has no room for a poster above the label, so the clip picture fills
            // the button behind the name. Every tile size still shows a thumbnail.
            var picture = new Grid { ClipToBounds = true };
            picture.Children.Add(new Border
            {
                Background = (Brush)Resources["MacroInputBrush"],
                CornerRadius = new CornerRadius(3)
            });
            var thumb = MediaThumbnail(media);
            if (thumb is not null)
            {
                var image = new Image { Source = thumb, Stretch = Stretch.UniformToFill, IsHitTestVisible = false };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                picture.Children.Add(image);
            }
            else
            {
                picture.Children.Add(new TextBlock
                {
                    Text = "▶",
                    FontSize = _compact ? 10 : 13,
                    Foreground = (Brush)Resources["MacroMutedBrush"],
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Opacity = 0.7,
                    IsHitTestVisible = false
                });
            }
            picture.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)),
                CornerRadius = new CornerRadius(3),
                IsHitTestVisible = false
            });
            picture.Children.Add(new TextBlock
            {
                Text = macro.Label,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                Foreground = Brushes.White,
                FontWeight = FontWeights.SemiBold,
                FontSize = _compact ? 9 : 11,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(_compact ? 2 : 4, _compact ? 1 : 2, _compact ? 2 : 4, _compact ? 1 : 2),
                IsHitTestVisible = false
            });
            runContent = picture;
        }
        else
        {
            if (media is not null)
            {
                // A multi-row media card carries a poster above its name; the label button takes
                // whatever height the remaining cells give it.
                var picture = new Border
                {
                    Height = _compact ? 40 : 78,
                    CornerRadius = new CornerRadius(4),
                    ClipToBounds = true,
                    Background = (Brush)Resources["MacroInputBrush"],
                    Margin = new Thickness(0, 0, 0, 3)
                };
                var thumb = MediaThumbnail(media);
                if (thumb is not null)
                {
                    var image = new Image { Source = thumb, Stretch = Stretch.UniformToFill };
                    RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                    picture.Child = image;
                }
                else
                {
                    picture.Child = new TextBlock
                    {
                        Text = "▶",
                        FontSize = _compact ? 12 : 18,
                        Foreground = (Brush)Resources["MacroMutedBrush"],
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Opacity = 0.7
                    };
                }
                DockPanel.SetDock(picture, Dock.Top);
                stack.Children.Add(picture);
            }
            content.Children.Add(new TextBlock
            {
                Text = macro.Label,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = _compact ? TextAlignment.Center : TextAlignment.Left
            });
            runContent = content;
        }
        var tips = macro.Actions.Select(action => action.Summary).ToList();
        if (macro.AutomationEnabled && macro.Triggers.Count > 0)
            tips.Add("AUTO · " + string.Join("; ", macro.Triggers.Select(trigger => trigger.Summary)));
        var run = new Button
        {
            Style = (Style)Resources["MacroAccent"],
            Content = runContent,
            Tag = macro,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            ToolTip = string.Join(Environment.NewLine, tips)
        };
        if (_compact)
        {
            run.FontSize = 9;
            run.Padding = new Thickness(4, 3, 4, 4);
            run.MinHeight = 20;
            run.Margin = new Thickness(0);
        }
        else if (media is not null && singleRow)
        {
            run.Padding = new Thickness(4, 2, 4, 2);
            run.MinHeight = 0;
        }
        if (customColor is Color fill)
        {
            // A custom color owns the button itself, not just a tiny border stripe, so a
            // board full of macros can be read at a glance.
            run.Background = ColorBrush(fill);
            run.BorderBrush = ColorBrush(UiPalette.Mix(fill, Colors.Black, 0.25));
            run.Foreground = ColorBrush(Readable(fill));
        }
        run.Click += RunMacro_Click;
        run.VerticalAlignment = VerticalAlignment.Stretch;
        stack.Children.Add(run);
        card.Child = stack;
        AttachMacroMenu(card, macro);
        AttachMacroMenu(header, macro);
        AttachMacroMenu(run, macro);
        return card;
    }

    /// <summary>
    /// Places buttons into board cells. Explicit Row/Column values win; every other button fills
    /// the first free cell. Old saves without cells keep their StartNewRow layout, so a game made
    /// before the grid still opens where the operator left it.
    /// </summary>
    List<MacroPlacement> LayoutMacros(int columns)
    {
        columns = Math.Max(1, columns);
        var placements = new List<MacroPlacement>();
        var occupied = new HashSet<(int Row, int Column)>();
        var explicitCells = _macros.Any(macro => macro.Row >= 0 && macro.Column >= 0);
        var pending = new List<SavedMacro>();
        foreach (var macro in MacrosOnPage)
        {
            if (macro.Row >= 0 && macro.Column >= 0)
            {
                var row = macro.Row;
                var column = Math.Clamp(macro.Column, 0, columns - 1);
                var columnSpan = Math.Clamp(macro.ColumnSpan, 1, Math.Min(2, columns - column));
                var rowSpan = EffectiveRowSpan(macro);
                var cells = (from r in Enumerable.Range(row, rowSpan)
                             from c in Enumerable.Range(column, columnSpan)
                             select (r, c)).ToArray();
                if (cells.All(cell => !occupied.Contains(cell)))
                {
                    foreach (var cell in cells) occupied.Add(cell);
                    placements.Add(new MacroPlacement(macro, row, column));
                    continue;
                }
            }
            pending.Add(macro);
        }

        var nextRow = 0;
        var nextColumn = 0;
        void Advance()
        {
            nextColumn++;
            if (nextColumn < columns) return;
            nextColumn = 0;
            nextRow++;
        }
        bool Fits(int row, int column, int rowSpan, int columnSpan)
        {
            for (var r = row; r < row + rowSpan; r++)
            for (var c = column; c < column + columnSpan; c++)
                if (c >= columns || occupied.Contains((r, c))) return false;
            return true;
        }
        foreach (var macro in pending)
        {
            if (!explicitCells && macro.StartNewRow && occupied.Any(cell => cell.Row == nextRow))
            {
                nextRow++;
                nextColumn = 0;
            }
            var rowSpan = EffectiveRowSpan(macro);
            var columnSpan = Math.Clamp(macro.ColumnSpan, 1, Math.Min(2, columns));
            while (!Fits(nextRow, nextColumn, rowSpan, columnSpan)) Advance();
            for (var r = 0; r < rowSpan; r++)
            for (var c = 0; c < columnSpan; c++)
                occupied.Add((nextRow + r, nextColumn + c));
            placements.Add(new MacroPlacement(macro, nextRow, nextColumn));
            Advance();
        }
        return placements.OrderBy(placement => placement.Row).ThenBy(placement => placement.Column).ToList();
    }

    void LoadEditor()
    {
        _syncing = true;
        try
        {
            NameBox.Text = _draft?.Label ?? "";
            ColorBox.Text = _draft?.Color ?? "";
            TileSizeBox.SelectedIndex = _draft is null ? 0 : _draft.ColumnSpan > 1 && _draft.RowSpan > 1 ? 3
                : _draft.ColumnSpan > 1 ? 1 : _draft.RowSpan > 1 ? 2 : 0;
            StepList.ItemsSource = _draft?.Actions;
            SaveButton.IsEnabled = DeleteButton.IsEnabled = _draft is not null;
            DuplicateButton.IsEnabled = _draft is not null;
            AutomationEnabledBox.IsEnabled = _draft is not null;
            AutomationEnabledBox.IsChecked = _draft?.AutomationEnabled ?? true;
            RefreshTriggerChoices();
            RefreshTriggerList();
            UpdateTriggerFields();
            EditStatus.Text = _draft is null ? "NEW" : _dirty ? "UNSAVED" : "SAVED";
            if (_draft is not null && StepList.Items.Count > 0) StepList.SelectedIndex = 0;
            UpdateFields();
            UpdateColorPreview();
            UpdateColorChoiceHighlight();
            UpdatePageBar();
        }
        finally { _syncing = false; }
    }

    MacroActionKind SelectedKind => KindBox.SelectedItem is KindChoice choice
        ? choice.Kind
        // Legacy steps (the old PlayVideo media step) are no longer offered, but opening one
        // must keep its kind so editing another field cannot silently turn it into a score.
        : (StepList.SelectedItem as MacroAction)?.Kind ?? MacroActionKind.Score;

    void UpdateFields()
    {
        var kind = SelectedKind;
        SidePanel.Visibility = kind is MacroActionKind.Score or MacroActionKind.SetTimeouts
            or MacroActionKind.RosterStat or MacroActionKind.PlayerOnAir or MacroActionKind.SetPossession or MacroActionKind.PenaltyFlag
            ? Visibility.Visible : Visibility.Collapsed;
        AmountPanel.Visibility = kind is MacroActionKind.Score or MacroActionKind.ClockControl
            ? Visibility.Visible : Visibility.Collapsed;
        AmountLabel.Text = kind == MacroActionKind.ClockControl
            ? "RESET TO (SECONDS · 0 USES THE STANDARD)"
            : "POINTS TO ADD (CAN BE NEGATIVE)";
        ValuePanel.Visibility = kind is MacroActionKind.SetDown or MacroActionKind.SetTimeouts
            or MacroActionKind.SetGameClock or MacroActionKind.SetPlayClock
            or MacroActionKind.SetTimeoutClock or MacroActionKind.SetPeriod
            or MacroActionKind.RosterStat or MacroActionKind.SportValue or MacroActionKind.CustomValue
            or MacroActionKind.SetFootballDistance or MacroActionKind.SetFootballBallSpot
            ? Visibility.Visible : Visibility.Collapsed;
        WaitPanel.Visibility = kind == MacroActionKind.Wait ? Visibility.Visible : Visibility.Collapsed;
        RosterPanel.Visibility = kind is MacroActionKind.RosterStat or MacroActionKind.PlayerOnAir
            ? Visibility.Visible : Visibility.Collapsed;
        // A player-on-air step names a player but changes no stat, so the stat row is hidden.
        StatRow.Visibility = kind == MacroActionKind.RosterStat ? Visibility.Visible : Visibility.Collapsed;
        var mediaStep = kind is MacroActionKind.PlayVideo or MacroActionKind.PutOnAir or MacroActionKind.TakeOffAir;
        VideoPanel.Visibility = mediaStep ? Visibility.Visible : Visibility.Collapsed;
        FlagPanel.Visibility = kind == MacroActionKind.PenaltyFlag ? Visibility.Visible : Visibility.Collapsed;
        LayoutPanel.Visibility = kind == MacroActionKind.SwitchLayout ? Visibility.Visible : Visibility.Collapsed;
        ScenePanel.Visibility = kind == MacroActionKind.StoryboardScene ? Visibility.Visible : Visibility.Collapsed;
        EffectPanel.Visibility = kind == MacroActionKind.LayerEffect ? Visibility.Visible : Visibility.Collapsed;
        var layoutTarget = kind is MacroActionKind.LayoutLayer or MacroActionKind.LayoutGroup
            or MacroActionKind.LayoutState or MacroActionKind.LayoutData;
        LayoutTargetsPanel.Visibility = layoutTarget ? Visibility.Visible : Visibility.Collapsed;
        LayerElementRow.Visibility = kind == MacroActionKind.LayoutLayer ? Visibility.Visible : Visibility.Collapsed;
        LayerGroupRow.Visibility = kind == MacroActionKind.LayoutGroup ? Visibility.Visible : Visibility.Collapsed;
        LayerStateRow.Visibility = kind == MacroActionKind.LayoutState ? Visibility.Visible : Visibility.Collapsed;
        LayerDataRow.Visibility = kind == MacroActionKind.LayoutData ? Visibility.Visible : Visibility.Collapsed;
        LayerVisibleBox.Visibility = kind == MacroActionKind.LayoutState ? Visibility.Collapsed : Visibility.Visible;
        LayerGuardLayoutBox.Visibility = LayerOnlyOnLayoutBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (layoutTarget && (LayerLayoutBox.Items.Count == 0
            || _layerChoicesIncludeAll != (kind == MacroActionKind.LayoutData))) RefreshLayerTargets();
        if (kind == MacroActionKind.LayoutData) RefreshDataFields();
        LayoutObjectPanel.Visibility = kind == MacroActionKind.LayoutObject ? Visibility.Visible : Visibility.Collapsed;
        if (kind == MacroActionKind.LayoutObject) RefreshLayoutObjectTargets();
        CommandPanel.Visibility = kind == MacroActionKind.Control ? Visibility.Visible : Visibility.Collapsed;
        SportValuePanel.Visibility = kind == MacroActionKind.SportValue ? Visibility.Visible : Visibility.Collapsed;
        CustomValuePanel.Visibility = kind == MacroActionKind.CustomValue ? Visibility.Visible : Visibility.Collapsed;
        CopyValuePanel.Visibility = kind == MacroActionKind.CopyValue ? Visibility.Visible : Visibility.Collapsed;
        ClockPanel.Visibility = kind == MacroActionKind.ClockControl ? Visibility.Visible : Visibility.Collapsed;
        CustomClockPanel.Visibility = kind == MacroActionKind.CustomClock ? Visibility.Visible : Visibility.Collapsed;
        ClockMessagePanel.Visibility = kind == MacroActionKind.ClockMessage ? Visibility.Visible : Visibility.Collapsed;
        VolumePanel.Visibility = kind == MacroActionKind.MediaVolume ? Visibility.Visible : Visibility.Collapsed;
        TickerPanel.Visibility = kind == MacroActionKind.TickerNews ? Visibility.Visible : Visibility.Collapsed;
        RunMacroPanel.Visibility = kind == MacroActionKind.RunMacro ? Visibility.Visible : Visibility.Collapsed;
        NotePanel.Visibility = kind == MacroActionKind.Note ? Visibility.Visible : Visibility.Collapsed;
        ReplayPanel.Visibility = kind == MacroActionKind.Replay ? Visibility.Visible : Visibility.Collapsed;
        VenuePanel.Visibility = kind is MacroActionKind.VenueMoment or MacroActionKind.VenueSend
            ? Visibility.Visible : Visibility.Collapsed;
        if (kind is MacroActionKind.VenueMoment or MacroActionKind.VenueSend) RefreshVenueChoices();
        if (kind == MacroActionKind.VenueSend) ValuePanel.Visibility = Visibility.Visible;
        ReplaySecondsRow.Visibility = kind == MacroActionKind.Replay && ReplayActionBox.SelectedIndex == 0
            ? Visibility.Visible : Visibility.Collapsed;
        ReplaySpeedRow.Visibility = kind == MacroActionKind.Replay && ReplayActionBox.SelectedIndex is 0 or 4
            ? Visibility.Visible : Visibility.Collapsed;
        VolumePercentRow.Visibility = VolumeModeBox.SelectedIndex <= 0 ? Visibility.Visible : Visibility.Collapsed;
        ValueLabel.Text = kind switch
        {
            MacroActionKind.SetDown => "DOWN (1–4)",
            MacroActionKind.SetTimeouts => "TIMEOUTS REMAINING",
            MacroActionKind.SetGameClock => "GAME CLOCK (MM:SS)",
            MacroActionKind.SetPlayClock => "SECONDS",
            MacroActionKind.SetTimeoutClock => "SECONDS",
            MacroActionKind.SetPeriod => "PERIOD",
            MacroActionKind.RosterStat => "VALUE (OR AMOUNT TO ADD)",
            MacroActionKind.SportValue => "VALUE (OR AMOUNT TO ADD)",
            MacroActionKind.SetFootballDistance => "YARDS TO GO (1–99)",
            MacroActionKind.SetFootballBallSpot => "BALL SPOT (0–50)",
            MacroActionKind.CustomValue => "VALUE (OR AMOUNT TO ADD)",
            _ => "VALUE"
        };
        if (kind is MacroActionKind.RosterStat or MacroActionKind.PlayerOnAir) SyncRoster();
        if (kind is MacroActionKind.Control) RefreshCommandChoices();
        if (kind is MacroActionKind.SportValue) RefreshSportValueChoices();
        if (kind is MacroActionKind.CustomValue) RefreshCustomValueChoices();
        if (kind is MacroActionKind.CustomClock) RefreshCustomClockChoices();
        if (kind is MacroActionKind.CopyValue) RefreshCopyValueChoices();
        if (kind is MacroActionKind.PenaltyFlag) RefreshFlagChoices();
        if (kind is MacroActionKind.SwitchLayout) RefreshLayoutChoices();
        if (kind is MacroActionKind.StoryboardScene) RefreshSceneChoices();
        if (kind is MacroActionKind.LayerEffect) RefreshEffectLayoutChoices();
        if (kind is MacroActionKind.MediaVolume) RefreshVolumeChoices();
        if (kind is MacroActionKind.RunMacro) RefreshMacroChoices();
        if (mediaStep) RefreshMediaChoices();
        // Media, levels and layout switching are always direct: there is no staged playback, sound
        // or layout state to publish. A wait or a heading has no output at all. The checkbox
        // reflects that rather than offering an option that does nothing.
        var directStep = AlwaysDirect(kind);
        if (directStep) BypassOutputBox.IsChecked = true;
        else if (kind is not (MacroActionKind.Wait or MacroActionKind.Note)) BypassOutputBox.IsChecked = false;
        if (kind is MacroActionKind.Wait or MacroActionKind.Note) BypassOutputBox.IsChecked = false;
        BypassOutputBox.IsEnabled = !directStep && kind is not (MacroActionKind.Wait or MacroActionKind.Note);
    }

    /// <summary>Steps that act immediately, with no staged value waiting for Update Output.</summary>
    static bool AlwaysDirect(MacroActionKind kind) => kind is MacroActionKind.PlayVideo
        or MacroActionKind.PutOnAir or MacroActionKind.TakeOffAir or MacroActionKind.SwitchLayout
        or MacroActionKind.MediaVolume or MacroActionKind.Replay
        or MacroActionKind.StoryboardScene or MacroActionKind.LayerEffect
        or MacroActionKind.LayoutLayer or MacroActionKind.LayoutGroup or MacroActionKind.LayoutState
        or MacroActionKind.LayoutData or MacroActionKind.LayoutObject
        or MacroActionKind.VenueMoment or MacroActionKind.VenueSend or MacroActionKind.PlayerOnAir;

    /// <summary>The step path for each entry in the replay action picker.</summary>
    static string ReplayPath(int index) => Math.Clamp(index, 0, 4) switch
    {
        1 => "start",
        2 => "playpause",
        3 => "live",
        4 => "speed",
        _ => "prepare"
    };

    void ReplayAction_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        UpdateFields();
    }

    void VolumeMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (VolumePercentRow is null) return;
        VolumePercentRow.Visibility = VolumeModeBox.SelectedIndex <= 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The venue's saved moments and devices, so a macro can fire either without typing an id.</summary>
    void RefreshVenueChoices()
    {
        var selected = (VenueTargetBox.SelectedItem as VenuePick)?.Id;
        var choices = SelectedKind == MacroActionKind.VenueMoment
            ? _venue?.State.Moments.Where(moment => moment.Enabled).Select(moment => new VenuePick(moment.Id, moment.Name)).ToList() ?? []
            : _venue?.State.Devices.Select(device => new VenuePick(device.Id, $"{device.Name} · {device.ProtocolLabel}")).ToList() ?? [];
        VenueTargetBox.ItemsSource = choices;
        VenueTargetBox.DisplayMemberPath = "Label";
        VenueTargetBox.SelectedItem = choices.FirstOrDefault(choice => choice.Id == selected) ?? choices.FirstOrDefault();
    }

    sealed record VenuePick(string Id, string Label) { public override string ToString() => Label; }

    /// <summary>Lists every library item, so a level step can name a clip or a bus by its label.</summary>
    void RefreshVolumeChoices()
    {
        var selected = (VolumeMediaBox.SelectedItem as MediaChoice)?.Path;
        var choices = _session.Library
            .Select(entry => new MediaChoice(entry.Path, $"{entry.KindLabel} · {entry.Label} · source {entry.Tag}"))
            .ToList();
        VolumeMediaBox.ItemsSource = choices;
        VolumeMediaBox.SelectedItem = choices.FirstOrDefault(choice =>
            string.Equals(choice.Path, selected, StringComparison.OrdinalIgnoreCase)) ?? choices.FirstOrDefault();
    }

    /// <summary>The board's other macros, so one press can chain another.</summary>
    void RefreshMacroChoices()
    {
        var selected = (MacroChoiceBox.SelectedItem as MacroPick)?.Id;
        var choices = _engine.State.Macros
            .Select(macro => new MacroPick(macro.Id, $"{macro.Label} · {macro.ActionCount} step{(macro.ActionCount == 1 ? "" : "s")}"))
            .ToList();
        MacroChoiceBox.ItemsSource = choices;
        MacroChoiceBox.SelectedItem = choices.FirstOrDefault(choice =>
            string.Equals(choice.Id, selected, StringComparison.OrdinalIgnoreCase)) ?? choices.FirstOrDefault();
    }

    /// <summary>Lists every routeable library item, including live cameras and audio buses.</summary>
    void RefreshMediaChoices()
    {
        var selectedPath = (MediaBox.SelectedItem as MediaChoice)?.Path ?? VideoPathBox.Text.Trim();
        var choices = _session.Library
            .Select(entry => new MediaChoice(entry.Path, $"{entry.KindLabel} · {entry.Label} · source {entry.Tag}"))
            .ToList();
        MediaBox.ItemsSource = choices;
        MediaBox.SelectedItem = choices.FirstOrDefault(choice =>
            string.Equals(choice.Path, selectedPath, StringComparison.OrdinalIgnoreCase));
    }

    void Media_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || MediaBox.SelectedItem is not MediaChoice choice) return;
        VideoPathBox.Text = choice.Path;
    }

    void RefreshFlagChoices()
    {
        var selected = FlagTypeBox.SelectedItem as string;
        var types = GameEngine.PenaltyTypesFor(_engine.State.SportId);
        FlagTypeBox.ItemsSource = types;
        FlagTypeBox.SelectedItem = types.Contains(selected) ? selected : types.FirstOrDefault();
    }

    void RefreshLayoutChoices(string? preferredDisplayId = null, string? preferredLayoutId = null)
    {
        if (LayoutDisplayBox is null || LayoutBox is null) return;
        _refreshingLayouts = true;
        try
        {
            var currentDisplay = (LayoutDisplayBox.SelectedItem as LayoutDisplayChoice)?.DisplayId ?? "";
            var currentLayout = (LayoutBox.SelectedItem as LayoutChoice)?.LayoutId ?? "";
            var wantDisplay = preferredDisplayId ?? currentDisplay;
            var wantLayout = preferredLayoutId ?? currentLayout;
            var displays = new List<LayoutDisplayChoice>
            {
                new("", "Automatic · layout's own display")
            };
            if (_catalog is not null)
                foreach (var display in _catalog.Displays)
                    displays.Add(new LayoutDisplayChoice(display.Id, display.Name));
            LayoutDisplayBox.ItemsSource = displays;
            var chosenDisplay = displays.FirstOrDefault(choice =>
                    string.Equals(choice.DisplayId, wantDisplay, StringComparison.OrdinalIgnoreCase))
                ?? displays[0];
            LayoutDisplayBox.SelectedItem = chosenDisplay;
            var displayId = chosenDisplay.DisplayId;
            var layouts = _catalog?.Displays
                .Where(display => displayId.Length == 0
                    || string.Equals(display.Id, displayId, StringComparison.OrdinalIgnoreCase))
                .SelectMany(display => display.Layouts.Select(layout =>
                    new LayoutChoice(display.Id, layout.Id, $"{display.Name} · {layout.Name}")))
                .ToList() ?? [];
            LayoutBox.ItemsSource = layouts;
            LayoutBox.SelectedItem = layouts.FirstOrDefault(choice =>
                    string.Equals(choice.LayoutId, wantLayout, StringComparison.OrdinalIgnoreCase))
                ?? layouts.FirstOrDefault(choice =>
                    string.Equals(choice.DisplayId, wantDisplay, StringComparison.OrdinalIgnoreCase))
                ?? layouts.FirstOrDefault();
        }
        finally { _refreshingLayouts = false; }
    }

    void LayoutDisplay_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _refreshingLayouts) return;
        var displayId = (LayoutDisplayBox.SelectedItem as LayoutDisplayChoice)?.DisplayId ?? "";
        var layoutId = (LayoutBox.SelectedItem as LayoutChoice)?.LayoutId ?? "";
        RefreshLayoutChoices(displayId, layoutId);
    }

    // ---- automation triggers -------------------------------------------------------------

    void RefreshTriggerChoices()
    {
        if (TriggerCameraBox is null || TriggerOutputBox is null || TriggerTransitionBox is null) return;
        var selectedCamera = (TriggerCameraBox.SelectedItem as TriggerCameraChoice)?.Index ?? -1;
        var cameras = new List<TriggerCameraChoice> { new(-1, "Any camera") };
        if (_session is not null)
        {
            foreach (var entry in _session.Library.Where(entry => entry.IsCamera).OrderBy(entry => entry.CameraIndex))
            {
                if (entry.CameraIndex < 0) continue;
                if (cameras.Any(choice => choice.Index == entry.CameraIndex)) continue;
                cameras.Add(new TriggerCameraChoice(entry.CameraIndex, entry.Label));
            }
        }
        TriggerCameraBox.ItemsSource = cameras;
        TriggerCameraBox.SelectedItem = cameras.FirstOrDefault(choice => choice.Index == selectedCamera) ?? cameras[0];

        var outputText = (TriggerOutputBox.Text ?? "").Trim();
        var outputs = new List<string> { "Any output", "PGM" };
        void AddOutput(string? raw)
        {
            var clean = MediaLibrary.NormalizeSource(raw);
            if (clean.Length == 0) return;
            if (outputs.Any(item => string.Equals(item, clean, StringComparison.OrdinalIgnoreCase))) return;
            outputs.Add(clean);
        }
        foreach (var master in MediaLibrary.MasterTags) AddOutput(master);
        try
        {
            var store = FeedManagerStore.Load();
            foreach (var feed in store.Feeds)
            {
                if (feed.Kind == MediaFeedKind.Program) continue;
                AddOutput(feed.Name);
                AddOutput(feed.Source);
                if (feed.Kind == MediaFeedKind.Master) AddOutput(feed.Channel);
            }
            foreach (var source in store.Sources) AddOutput(source.Name);
        }
        catch { }
        if (_session is not null)
            foreach (var entry in _session.Library)
                foreach (var source in MediaLibrary.SplitTags(entry.Tag))
                    AddOutput(source);
        TriggerOutputBox.ItemsSource = outputs;
        TriggerOutputBox.Text = outputText.Length == 0 ? "Any output" : outputText;

        var transitionText = (TriggerTransitionBox.Text ?? "").Trim();
        var transitions = new List<string> { "Any transition" };
        void AddTransition(string? raw)
        {
            var clean = (raw ?? "").Trim();
            if (clean.Length == 0) return;
            if (transitions.Any(item => string.Equals(item, clean, StringComparison.OrdinalIgnoreCase))) return;
            transitions.Add(clean);
        }
        foreach (var name in Enum.GetNames<LayoutTransition>()) AddTransition(name);
        if (_catalog is not null)
        {
            foreach (var clip in _catalog.Transitions)
                if (clip is not null && !clip.IsEmpty) AddTransition(clip.Name);
            foreach (var video in _catalog.VideoTransitions.Concat(_catalog.VideoAnimations))
                if (video is not null) AddTransition(video.Name);
        }
        TriggerTransitionBox.ItemsSource = transitions;
        TriggerTransitionBox.Text = transitionText.Length == 0 ? "Any transition" : transitionText;
    }

    void RefreshTriggerList()
    {
        if (TriggerList is null) return;
        var selected = TriggerList.SelectedIndex;
        var summaries = (_draft?.Triggers ?? []).Select(trigger => trigger.Summary).ToList();
        TriggerList.ItemsSource = summaries;
        if (summaries.Count > 0 && selected >= 0 && selected < summaries.Count)
            TriggerList.SelectedIndex = selected;
        else
            TriggerList.SelectedIndex = -1;
        if (RemoveTriggerButton is not null)
            RemoveTriggerButton.IsEnabled = _draft is not null && TriggerList.SelectedIndex >= 0;
    }

    void UpdateTriggerFields()
    {
        if (TriggerKindBox is null || TriggerCameraPanel is null || TriggerTransitionPanel is null) return;
        var kind = (TriggerKindBox.SelectedItem as MacroTriggerKindChoice)?.Kind ?? MacroTriggerKind.CameraTaken;
        TriggerCameraPanel.Visibility = kind == MacroTriggerKind.CameraTaken ? Visibility.Visible : Visibility.Collapsed;
        TriggerTransitionPanel.Visibility = kind == MacroTriggerKind.TransitionUsed ? Visibility.Visible : Visibility.Collapsed;
        var hasDraft = _draft is not null;
        TriggerKindBox.IsEnabled = hasDraft;
        TriggerCameraBox.IsEnabled = hasDraft;
        TriggerOutputBox.IsEnabled = hasDraft;
        TriggerTransitionBox.IsEnabled = hasDraft;
    }

    void TriggerKind_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        UpdateTriggerFields();
    }

    void TriggerList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RemoveTriggerButton is not null)
            RemoveTriggerButton.IsEnabled = _draft is not null && TriggerList.SelectedIndex >= 0;
    }

    void AutomationEnabled_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing || _draft is null) return;
        _draft.AutomationEnabled = AutomationEnabledBox.IsChecked == true;
        _dirty = true;
        EditStatus.Text = "UNSAVED";
    }

    void AddTrigger_Click(object sender, RoutedEventArgs e)
    {
        if (_draft is null) return;
        _draft.Triggers ??= [];
        if (_draft.Triggers.Count >= 12)
        {
            Status?.Invoke("AUTOMATION · a macro can have up to 12 triggers");
            return;
        }
        var kind = (TriggerKindBox.SelectedItem as MacroTriggerKindChoice)?.Kind ?? MacroTriggerKind.CameraTaken;
        var trigger = new MacroAutomationTrigger { Kind = kind };
        if (kind == MacroTriggerKind.CameraTaken)
        {
            var camera = TriggerCameraBox.SelectedItem as TriggerCameraChoice;
            trigger.CameraIndex = camera?.Index ?? -1;
            trigger.CameraLabel = camera is { Index: >= 0 } ? camera.Label : "";
            trigger.Output = (TriggerOutputBox.Text ?? "").Trim();
        }
        else
        {
            trigger.Transition = (TriggerTransitionBox.Text ?? "").Trim();
        }
        trigger.Normalize();
        PushHistory();
        _draft.AutomationEnabled = AutomationEnabledBox.IsChecked == true;
        _draft.Triggers.Add(trigger);
        _dirty = true;
        RefreshTriggerList();
        TriggerList.SelectedIndex = _draft.Triggers.Count - 1;
        EditStatus.Text = "UNSAVED";
        Status?.Invoke($"AUTOMATION · added {trigger.Summary}");
    }

    void RemoveTrigger_Click(object sender, RoutedEventArgs e)
    {
        if (_draft is null || _draft.Triggers is null) return;
        var index = TriggerList.SelectedIndex;
        if (index < 0 || index >= _draft.Triggers.Count) return;
        PushHistory();
        var removed = _draft.Triggers[index];
        _draft.Triggers.RemoveAt(index);
        _dirty = true;
        RefreshTriggerList();
        EditStatus.Text = "UNSAVED";
        Status?.Invoke($"AUTOMATION · removed {removed.Summary}");
    }

    /// <summary>Every saved scene, so a cue can take the scene with its own transition.</summary>
    void RefreshSceneChoices()
    {
        var selected = (SceneBox.SelectedItem as SceneChoice)?.Id;
        var choices = _catalog?.Storyboard.Scenes
            .Select((scene, index) => new SceneChoice(scene.Id, $"{index + 1}. {scene.Name} · {scene.Transition}"))
            .ToList() ?? [];
        SceneBox.ItemsSource = choices;
        SceneBox.SelectedItem = choices.FirstOrDefault(choice =>
            string.Equals(choice.Id, selected, StringComparison.OrdinalIgnoreCase)) ?? choices.FirstOrDefault();
    }

    void RefreshEffectLayoutChoices()
    {
        var selectedDisplay = (EffectLayoutBox.SelectedItem as LayoutChoice)?.DisplayId;
        var selectedLayout = (EffectLayoutBox.SelectedItem as LayoutChoice)?.LayoutId;
        var choices = _catalog?.Displays
            .SelectMany(display => display.Layouts.Select(layout =>
                new LayoutChoice(display.Id, layout.Id, $"{display.Name} · {layout.Name}")))
            .ToList() ?? [];
        EffectLayoutBox.ItemsSource = choices;
        EffectLayoutBox.SelectedItem = choices.FirstOrDefault(choice =>
            string.Equals(choice.DisplayId, selectedDisplay, StringComparison.OrdinalIgnoreCase)
            && string.Equals(choice.LayoutId, selectedLayout, StringComparison.OrdinalIgnoreCase)) ?? choices.FirstOrDefault();
        RefreshEffectElements();
    }

    void RefreshEffectElements()
    {
        if (EffectLayoutBox.SelectedItem is not LayoutChoice choice)
        {
            EffectElementBox.ItemsSource = Array.Empty<EffectElementChoice>();
            return;
        }
        var selected = (EffectElementBox.SelectedItem as EffectElementChoice)?.Id;
        var layout = _catalog?.FindLayout(choice.DisplayId, choice.LayoutId);
        var choices = layout?.Elements.Select(element =>
            new EffectElementChoice(element.Id, $"{element.Name} · {element.Kind}")).ToList() ?? [];
        EffectElementBox.ItemsSource = choices;
        EffectElementBox.SelectedItem = choices.FirstOrDefault(element =>
            string.Equals(element.Id, selected, StringComparison.OrdinalIgnoreCase)) ?? choices.FirstOrDefault();
    }

    void EffectLayout_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncing) RefreshEffectElements();
    }

    /// <summary>Fills the layout picker for layer, group, state and data-layer steps.</summary>
    void RefreshLayerTargets()
    {
        var selectedDisplay = (LayerLayoutBox.SelectedItem as LayoutChoice)?.DisplayId;
        var selectedLayout = (LayerLayoutBox.SelectedItem as LayoutChoice)?.LayoutId;
        var includeAll = SelectedKind == MacroActionKind.LayoutData;
        _layerChoicesIncludeAll = includeAll;
        var choices = _catalog?.Displays
            .SelectMany(display => display.Layouts.Select(layout =>
                new LayoutChoice(display.Id, layout.Id, $"{display.Name} · {layout.Name}")))
            .ToList() ?? [];
        if (includeAll) choices.Insert(0, new LayoutChoice("", "", "All layouts"));
        LayerLayoutBox.ItemsSource = choices;
        LayerLayoutBox.SelectedItem = choices.FirstOrDefault(choice =>
            string.Equals(choice.DisplayId, selectedDisplay, StringComparison.OrdinalIgnoreCase)
            && string.Equals(choice.LayoutId, selectedLayout, StringComparison.OrdinalIgnoreCase))
            ?? choices.FirstOrDefault();

        var selectedGuard = (LayerGuardLayoutBox.SelectedItem as LayoutChoice)?.LayoutId;
        var guardChoices = _catalog?.Displays
            .SelectMany(display => display.Layouts.Select(layout =>
                new LayoutChoice(display.Id, layout.Id, $"{display.Name} · {layout.Name}")))
            .ToList() ?? [];
        LayerGuardLayoutBox.ItemsSource = guardChoices;
        LayerGuardLayoutBox.SelectedItem = guardChoices.FirstOrDefault(choice =>
            string.Equals(choice.LayoutId, selectedGuard, StringComparison.OrdinalIgnoreCase))
            ?? guardChoices.FirstOrDefault();
        RefreshLayerParts();
    }

    /// <summary>Lists the data fields a data-layer step can target, including tokens used by artwork.</summary>
    void RefreshDataFields()
    {
        var selected = (LayerDataBox.SelectedItem as DataFieldChoice)?.Token;
        var choices = new List<DataFieldChoice>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string token, string label)
        {
            token = (token ?? "").Trim();
            if (token.Length == 0 || !seen.Add(token)) return;
            choices.Add(new DataFieldChoice(token, string.IsNullOrWhiteSpace(label) ? DataFieldLabel(token) : label));
        }
        foreach (var source in MacroValueSources.Build(_engine.State)) Add(source.Token, source.Label);
        if (_catalog is not null)
        {
            var extra = new List<string>();
            foreach (var display in _catalog.Displays)
            foreach (var layout in display.Layouts)
            foreach (var element in layout.Elements)
            {
                foreach (var text in new[] { element.Content, element.IconToken })
                {
                    if (string.IsNullOrEmpty(text)) continue;
                    foreach (Match match in Regex.Matches(text, @"\{\{[^{}]+\}\}")) extra.Add(match.Value);
                }
            }
            foreach (var token in extra.OrderBy(item => item, StringComparer.OrdinalIgnoreCase)) Add(token, "");
        }
        LayerDataBox.ItemsSource = choices;
        LayerDataBox.SelectedItem = choices.FirstOrDefault(choice =>
            string.Equals(choice.Token, selected, StringComparison.OrdinalIgnoreCase))
            ?? choices.FirstOrDefault(choice => string.Equals(choice.Token, "{{PLAY_CLOCK}}", StringComparison.OrdinalIgnoreCase))
            ?? choices.FirstOrDefault();
    }

    static string DataFieldLabel(string token)
    {
        var label = MacroValueSources.LabelFor(token);
        return label.Length == 0 ? token : char.ToUpperInvariant(label[0]) + label[1..];
    }

    void RefreshLayerParts()
    {
        if (LayerLayoutBox.SelectedItem is not LayoutChoice choice)
        {
            LayerElementBox.ItemsSource = Array.Empty<EffectElementChoice>();
            LayerGroupBox.ItemsSource = Array.Empty<EffectElementChoice>();
            LayerStateBox.ItemsSource = Array.Empty<EffectElementChoice>();
            return;
        }
        var layout = _catalog?.FindLayout(choice.DisplayId, choice.LayoutId);
        var selectedElement = (LayerElementBox.SelectedItem as EffectElementChoice)?.Id;
        var selectedGroup = (LayerGroupBox.SelectedItem as EffectElementChoice)?.Id;
        var selectedState = (LayerStateBox.SelectedItem as EffectElementChoice)?.Id;
        var elements = layout?.Elements.Select(element =>
            new EffectElementChoice(element.Id, $"{element.Name} · {element.Kind}")).ToList() ?? [];
        var groups = layout?.Groups().Select(group =>
            new EffectElementChoice(group.Id, group.Name)).ToList() ?? [];
        var states = layout?.States.Select(state =>
            new EffectElementChoice(state.Id, $"{state.Name} · {state.Transition} {state.Seconds:0.##}s")).ToList() ?? [];
        LayerElementBox.ItemsSource = elements;
        LayerGroupBox.ItemsSource = groups;
        LayerStateBox.ItemsSource = states;
        LayerElementBox.SelectedItem = elements.FirstOrDefault(item =>
            string.Equals(item.Id, selectedElement, StringComparison.OrdinalIgnoreCase)) ?? elements.FirstOrDefault();
        LayerGroupBox.SelectedItem = groups.FirstOrDefault(item =>
            string.Equals(item.Id, selectedGroup, StringComparison.OrdinalIgnoreCase)) ?? groups.FirstOrDefault();
        LayerStateBox.SelectedItem = states.FirstOrDefault(item =>
            string.Equals(item.Id, selectedState, StringComparison.OrdinalIgnoreCase)) ?? states.FirstOrDefault();
    }

    void LayerLayout_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncing) RefreshLayerParts();
    }

    /// <summary>
    /// Fills the pickers for a layout-object step: the host layout, the live layout objects inside
    /// it, and the layout each object should show.
    /// </summary>
    void RefreshLayoutObjectTargets()
    {
        if (ObjectLayoutBox is null || ObjectElementBox is null || ObjectSourceBox is null) return;
        var selectedDisplay = (ObjectLayoutBox.SelectedItem as LayoutChoice)?.DisplayId;
        var selectedLayout = (ObjectLayoutBox.SelectedItem as LayoutChoice)?.LayoutId;
        var hostChoices = _catalog?.Displays
            .SelectMany(display => display.Layouts.Select(layout =>
                new LayoutChoice(display.Id, layout.Id, $"{display.Name} · {layout.Name}")))
            .ToList() ?? [];
        ObjectLayoutBox.ItemsSource = hostChoices;
        var host = hostChoices.FirstOrDefault(choice =>
                string.Equals(choice.DisplayId, selectedDisplay, StringComparison.OrdinalIgnoreCase)
                && string.Equals(choice.LayoutId, selectedLayout, StringComparison.OrdinalIgnoreCase))
            ?? hostChoices.FirstOrDefault();
        ObjectLayoutBox.SelectedItem = host;
        RefreshLayoutObjectElements();
        var selectedSource = (ObjectSourceBox.SelectedItem as LayoutChoice)?.LayoutId;
        var sourceChoices = _catalog?.Displays
            .SelectMany(display => display.Layouts.Select(layout =>
                new LayoutChoice(display.Id, layout.Id, $"{display.Name} · {layout.Name}")))
            .ToList() ?? [];
        ObjectSourceBox.ItemsSource = sourceChoices;
        ObjectSourceBox.SelectedItem = sourceChoices.FirstOrDefault(choice =>
                string.Equals(choice.LayoutId, selectedSource, StringComparison.OrdinalIgnoreCase))
            ?? sourceChoices.FirstOrDefault();
    }

    void RefreshLayoutObjectElements()
    {
        if (ObjectElementBox is null) return;
        if (ObjectLayoutBox?.SelectedItem is not LayoutChoice host)
        {
            ObjectElementBox.ItemsSource = Array.Empty<EffectElementChoice>();
            return;
        }
        var selected = (ObjectElementBox.SelectedItem as EffectElementChoice)?.Id;
        var layout = _catalog?.FindLayout(host.DisplayId, host.LayoutId);
        var choices = layout?.Elements
            .Where(element => element.Kind == ScorebugElementKind.Layout)
            .Select(element =>
            {
                var source = _catalog?.FindLayout(element.NestedLayoutId);
                return new EffectElementChoice(element.Id,
                    $"{element.Name} · currently {(source?.Name ?? "no layout")}");
            })
            .ToList() ?? [];
        ObjectElementBox.ItemsSource = choices;
        ObjectElementBox.SelectedItem = choices.FirstOrDefault(choice =>
            string.Equals(choice.Id, selected, StringComparison.OrdinalIgnoreCase)) ?? choices.FirstOrDefault();
    }

    void ObjectLayout_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncing) RefreshLayoutObjectElements();
    }

    void LayerOnlyOnLayout_Changed(object sender, RoutedEventArgs e)
    {
        if (LayerGuardLayoutBox is null) return;
        LayerGuardLayoutBox.Visibility = LayerOnlyOnLayoutBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    void SyncRoster()
    {
        var home = SideBox.SelectedIndex != 1;
        var rosterId = home ? _engine.State.HomeRosterId : _engine.State.AwayRosterId;
        var roster = RosterStore.Book.Find(rosterId);
        var previous = (PlayerBox.SelectedItem as PlayerChoice)?.Id;
        // An empty id is the on-air player: the step follows whoever the desk has live for that
        // side instead of naming one player that a substitution would leave behind. A player-on-air
        // step needs a real name, so its empty row asks for one instead.
        var choices = new List<PlayerChoice>
        {
            new("", SelectedKind == MacroActionKind.PlayerOnAir ? "Choose a player" : "On-air player")
        };
        choices.AddRange((roster?.Players ?? []).Select(player => new PlayerChoice(player.Id, player.Record)));
        PlayerBox.ItemsSource = choices;
        if (previous is not null) PlayerBox.SelectedItem = choices.FirstOrDefault(choice => choice.Id == previous);
        if (PlayerBox.SelectedItem is null && choices.Count > 0) PlayerBox.SelectedIndex = 0;
        var statName = StatBox.Text;
        var names = roster?.StatNames() ?? [];
        StatBox.ItemsSource = names;
        if (!string.IsNullOrWhiteSpace(statName)) StatBox.Text = statName;
        PlayerBox.IsEnabled = choices.Count > 0;
        StatBox.IsEnabled = names.Count > 0;
    }

    /// <summary>
    /// Every button the current sport's console can press, so a macro is not limited to the
    /// handful of fields that happen to have a dedicated step editor.
    /// </summary>
    void RefreshCommandChoices()
    {
        var selected = (CommandBox.SelectedItem as CommandChoice)?.Id;
        var choices = ControlActions.ForSport(_engine.State.SportId, _engine.State.ScoringOptions, _engine.State.Controls)
            // A .set action opens a dialog on the console; a macro must never stop halfway through
            // waiting for a window. Camera and replay navigation belong to their own windows, not
            // the console's Execute path, so they stay out of a console-button macro step.
            .Where(action => !action.Id.EndsWith(".set", StringComparison.OrdinalIgnoreCase)
                && !action.Id.StartsWith("camera.", StringComparison.OrdinalIgnoreCase)
                && !action.Id.StartsWith("replay.", StringComparison.OrdinalIgnoreCase))
            .Select(action => new CommandChoice(action.Id, $"{action.Group} · {action.Label}"))
            .ToList();
        CommandBox.ItemsSource = choices;
        var match = choices.FirstOrDefault(choice => string.Equals(choice.Id, selected, StringComparison.OrdinalIgnoreCase));
        CommandBox.SelectedItem = match ?? choices.FirstOrDefault();
    }

    void RefreshCustomValueChoices()
    {
        var selected = (CustomValueBox.SelectedItem as CustomValueChoice)?.Id;
        var choices = _engine.State.Stats
            .Select(stat => new CustomValueChoice(stat.Id, stat.Name))
            .ToList();
        CustomValueBox.ItemsSource = choices;
        var match = choices.FirstOrDefault(choice => string.Equals(choice.Id, selected, StringComparison.OrdinalIgnoreCase));
        CustomValueBox.SelectedItem = match ?? choices.FirstOrDefault();
    }

    /// <summary>Every custom value that runs as a clock, so a step can start or stop it.</summary>
    void RefreshCustomClockChoices()
    {
        var selected = (CustomClockBox.SelectedItem as CustomValueChoice)?.Id;
        var choices = _engine.State.Stats
            .Where(stat => stat.IsClock)
            .Select(stat => new CustomValueChoice(stat.Id, $"{stat.Name} · {stat.Display}"))
            .ToList();
        CustomClockBox.ItemsSource = choices;
        CustomClockBox.SelectedItem = choices.FirstOrDefault(choice =>
            string.Equals(choice.Id, selected, StringComparison.OrdinalIgnoreCase)) ?? choices.FirstOrDefault();
    }

    /// <summary>Target custom values and every live value the copy step can read.</summary>
    void RefreshCopyValueChoices()
    {
        var selectedTarget = (CopyTargetBox.SelectedItem as CustomValueChoice)?.Id;
        var targets = _engine.State.Stats
            .Select(stat => new CustomValueChoice(stat.Id, stat.Name))
            .ToList();
        CopyTargetBox.ItemsSource = targets;
        CopyTargetBox.SelectedItem = targets.FirstOrDefault(choice =>
            string.Equals(choice.Id, selectedTarget, StringComparison.OrdinalIgnoreCase)) ?? targets.FirstOrDefault();

        var selectedToken = (CopySourceBox.SelectedItem as ValueSourceChoice)?.Source.Token;
        var sources = MacroValueSources.Build(_engine.State)
            .Select(source => new ValueSourceChoice(source))
            .ToList();
        CopySourceBox.ItemsSource = sources;
        CopySourceBox.SelectedItem = sources.FirstOrDefault(choice =>
            string.Equals(choice.Source.Token, selectedToken, StringComparison.OrdinalIgnoreCase))
            ?? sources.FirstOrDefault(choice => choice.Source.Token == "{{GAME_CLOCK}}")
            ?? sources.FirstOrDefault();
    }

    void RefreshSportValueChoices()
    {
        var selected = (SportValueBox.SelectedItem as SportValueChoice)?.Id;
        var choices = _engine.State.Controls
            .Select(control => new SportValueChoice(control.Id, control.Label, control.Kind == SportControlKind.Flag))
            .ToList();
        SportValueBox.ItemsSource = choices;
        var match = choices.FirstOrDefault(choice => string.Equals(choice.Id, selected, StringComparison.OrdinalIgnoreCase));
        SportValueBox.SelectedItem = match ?? choices.FirstOrDefault();
    }

    async void RunMacro_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: SavedMacro macro }) return;
        // One press on the Show page runs the macro against the working game. MacroRunner holds
        // the non-direct steps for Update Output, so the program previews show the change at once
        // while the audience output stays on the published state until the operator publishes.
        if (_draft is not null && _draft.Id == macro.Id && _dirty) SaveDraft(false);
        var current = _macros.FirstOrDefault(item => item.Id == macro.Id);
        if (current is null) return;
        EditStatus.Text = "RUNNING";
        var message = await _runner.RunAsync(current);
        EditStatus.Text = "RAN";
        _previewMacroId = current.Id;
        var displayId = (ViewDisplay() ?? _catalog!.ActiveDisplay).Id;
        var live = LiveThumbnail();
        var staged = _previewLayout?.Invoke(displayId);
        var preview = staged is null ? live : LiveThumbnail(staged);
        LiveClipsBus.Shared.SetLive(current.Label, live ?? preview);
        LiveClipsBus.Shared.SetPreview(current.Label, preview ?? live);
        Status?.Invoke(message);
        RefreshShowMonitors();
    }

    void EditMacroCard(SavedMacro macro)
    {
        if (_draft is not null && _draft.Id == macro.Id) return;
        SaveDraft(false);
        _draft = macro.Copy();
        _dirty = false;
        LoadEditor();
    }

    void MoveMacroToNextEmpty(string id)
    {
        var columns = MacroColumns();
        var placements = LayoutMacros(columns);
        var source = placements.FirstOrDefault(placement => placement.Macro.Id == id);
        if (source is null) return;
        var occupied = placements.Select(placement => (placement.Row, placement.Column)).ToHashSet();
        var row = source.Row;
        var column = source.Column;
        while (true)
        {
            column++;
            if (column >= columns) { column = 0; row++; }
            if (!occupied.Contains((row, column))) break;
        }
        MoveMacroToTarget(id, new MacroDropTarget(row, column, false));
    }

    void DeleteMacroCard(SavedMacro macro)
    {
        if (_draft?.Id == macro.Id) { _draft = null; _dirty = false; }
        _macros.RemoveAll(item => item.Id == macro.Id);
        StoreBoard();
        if (_draft is null) _draft = MacrosOnPage.FirstOrDefault()?.Copy();
        RenderMacros();
        LoadEditor();
        Status?.Invoke($"MACRO · {macro.Label} deleted");
    }

    /// <summary>Right-click menu on a card: the edit and delete actions no longer take a row.</summary>
    void AttachMacroMenu(FrameworkElement element, SavedMacro macro)
    {
        var menu = new ContextMenu
        {
            Background = (Brush)Resources["MacroSurfaceBrush"],
            Foreground = (Brush)Resources["MacroTextBrush"],
            BorderBrush = (Brush)Resources["MacroBorderBrush"]
        };
        var edit = new MenuItem { Header = "Edit macro", Foreground = (Brush)Resources["MacroTextBrush"] };
        edit.Click += (_, _) => EditMacroCard(macro);
        var duplicate = new MenuItem { Header = "Duplicate macro", Foreground = (Brush)Resources["MacroTextBrush"] };
        duplicate.Click += (_, _) => DuplicateMacro(macro);
        var row = new MenuItem
        {
            Header = "Move to next empty cell",
            Foreground = (Brush)Resources["MacroTextBrush"]
        };
        row.Click += (_, _) => MoveMacroToNextEmpty(macro.Id);
        var delete = new MenuItem { Header = "Delete macro", Foreground = (Brush)Resources["MacroTextBrush"] };
        delete.Click += (_, _) => DeleteMacroCard(macro);
        menu.Items.Add(edit);
        menu.Items.Add(duplicate);
        menu.Items.Add(row);
        menu.Items.Add(delete);
        element.ContextMenu = menu;
        // Open it explicitly as well as relying on ContextMenuService. A captured mouse from a
        // macro card can keep the service from seeing the right-click, which made Edit / Delete
        // appear to be missing.
        element.PreviewMouseRightButtonDown += (_, e) =>
        {
            menu.PlacementTarget = element;
            menu.Placement = PlacementMode.MousePoint;
            menu.IsOpen = true;
            e.Handled = true;
        };
    }

    // ----- macro board ordering: drag the header onto another card to move it there -----

    void MacroHeader_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (sender is not FrameworkElement { Tag: SavedMacro macro } handle) return;
        if (e.ClickCount >= 2)
        {
            handle.ReleaseMouseCapture();
            _dragMacro = null;
            EditMacroCard(macro);
            e.Handled = true;
            return;
        }
        _dragMacro = macro;
        _dragOrigin = e.GetPosition(this);
        handle.CaptureMouse();
        e.Handled = true;
    }

    bool IsDragDistance(Point position) =>
        Math.Abs(position.X - _dragOrigin.X) >= MacroDragThreshold
        || Math.Abs(position.Y - _dragOrigin.Y) >= MacroDragThreshold;

    void MacroHeader_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragMacro is null) return;
        // The dock's preview release normally finishes a drag first. If the capture started on
        // this handle and the preview did not see the release, finish it here rather than editing.
        if (_dragging)
        {
            FinishMacroDrag(e.GetPosition(MacroButtons));
            return;
        }
        var macro = _dragMacro;
        _dragMacro = null;
        if (sender is UIElement handle) handle.ReleaseMouseCapture();
        // A click (as opposed to a drag, which clears _dragMacro at the dock level) selects this
        // card for editing. It also means the operator never has to discover the header's
        // double-click gesture before they can change a macro.
        if (e.ChangedButton == MouseButton.Left) EditMacroCard(macro);
    }

    /// <summary>
    /// Last-resort drag start for the whole dock. The header and card already start a drag, but a
    /// button inside the card can capture the mouse before the card sees the movement; this preview
    /// handler sits above every one of those controls and cannot be swallowed by them.
    /// </summary>
    void MacroDock_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragMacro is null || e.LeftButton != MouseButtonState.Pressed) return;
        if (!IsDragDistance(e.GetPosition(this))) return;
        if (_dragging) return;
        // Track the drag with a plain mouse capture instead of the OLE drag loop. Cards live in a
        // ScrollViewer and contain a Button, and the OLE loop was unreliable there: a drag could
        // start and then end with no drop. Capturing on the board makes the release deterministic.
        _dragging = true;
        if (Mouse.Captured is UIElement captured) captured.ReleaseMouseCapture();
        // Capture the board itself, not the whole dock: the drop is measured in board coordinates,
        // and the release is still previewed by this UserControl on its way to the captured board.
        MacroButtons.CaptureMouse();
    }

    void MacroDock_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        FinishMacroDrag(e.GetPosition(MacroButtons));
        e.Handled = true;
    }

    /// <summary>
    /// Completes a drag from any handler that saw the release. Keeping this in one place means a
    /// release that starts on the captured header or card can never clear the drag before the
    /// board gets its drop index.
    /// </summary>
    void FinishMacroDrag(Point dropPoint)
    {
        var macro = _dragMacro;
        _dragging = false;
        _dragMacro = null;
        if (Mouse.Captured is UIElement captured) captured.ReleaseMouseCapture();
        if (macro is null) return;
        var target = MacroDropTargetAt(dropPoint);
        if (target is not null) MoveMacroToTarget(macro.Id, target);
    }

    /// <summary>
    /// Maps a pointer position to an exact grid cell. The cell is derived from the board's column
    /// geometry, not from the cards present in a row, so empty cells can be targeted. A point below
    /// every row creates a new row at the chosen column.
    /// </summary>
    MacroDropTarget? MacroDropTargetAt(Point point)
    {
        var width = MacroButtons.ActualWidth;
        if (width <= 0) return null;
        if (point.X < -8 || point.X > width + 8 || point.Y < -8) return null;
        var columns = MacroColumns();
        var columnWidth = width / columns;
        var column = Math.Clamp((int)Math.Floor(point.X / columnWidth), 0, columns - 1);
        var placements = LayoutMacros(columns);
        if (placements.Count == 0) return new MacroDropTarget(0, column, true);
        var rows = placements.Max(placement => placement.Row + Math.Clamp(placement.Macro.RowSpan, 1, 2));
        // Rows are fixed cells, so map the pointer directly to its row. A card spanning two rows
        // must not make the whole spanned area look like the card's top row.
        // The row definitions are fixed cells; using the board's ActualHeight here would include
        // any stretch from its scroll host and make two-row cards look like they start in row 0.
        var rowHeight = MacroCellHeight;
        if (point.Y >= rows * rowHeight)
        {
            var extra = (int)Math.Floor(Math.Max(0, point.Y - rows * rowHeight) / rowHeight);
            return new MacroDropTarget(rows + extra, column, true);
        }
        return new MacroDropTarget(Math.Clamp((int)Math.Floor(point.Y / rowHeight), 0, rows - 1), column, false);
    }

    int? MacroDropIndexAt(Point point)
    {
        var target = MacroDropTargetAt(point);
        if (target is null) return null;
        var page = MacrosOnPage.ToList();
        var placement = LayoutMacros(MacroColumns()).FirstOrDefault(candidate =>
            candidate.Row == target.Row && candidate.Column == target.Column);
        return placement is null ? page.Count : page.FindIndex(macro => macro.Id == placement.Macro.Id);
    }

    void NewMacro_Click(object sender, RoutedEventArgs e)
    {
        PushHistory();
        SaveDraft(false);
        ClearMacroSearch();
        var macro = new SavedMacro
        {
            Label = $"Macro {MacrosOnPage.Count() + 1}",
            Page = _outputSlot is null ? _page : 0,
            OutputSlot = _outputSlot ?? ""
        };
        _macros.Add(macro);
        StoreBoard();
        _draft = macro.Copy();
        _dirty = false;
        RenderMacros();
        LoadEditor();
    }

    void Duplicate_Click(object sender, RoutedEventArgs e) => DuplicateMacro(_draft);

    void DuplicateMacro(SavedMacro? source)
    {
        if (source is null) return;
        PushHistory();
        if (_draft is not null && _dirty) SaveDraft(false);
        var original = _macros.FirstOrDefault(item => item.Id == source.Id) ?? source;
        var copy = original.Copy();
        copy.Id = Guid.NewGuid().ToString("N");
        var baseLabel = string.IsNullOrWhiteSpace(original.Label) ? "Macro" : original.Label.Trim();
        var label = $"{baseLabel} copy";
        var suffix = 2;
        while (_macros.Any(item => string.Equals(item.Label, label, StringComparison.OrdinalIgnoreCase)))
            label = $"{baseLabel} copy {suffix++}";
        copy.Label = label;
        // Let the board place the copy in the next free cell on this page; the copied steps and
        // automation triggers travel with it, but the card starts in an open cell.
        copy.Row = -1;
        copy.Column = -1;
        copy.StartNewRow = false;
        copy.Page = original.Page;
        copy.OutputSlot = original.OutputSlot;
        ClearMacroSearch();
        _macros.Add(copy);
        StoreBoard();
        _draft = copy.Copy();
        _dirty = false;
        RenderMacros();
        LoadEditor();
        Status?.Invoke($"MACRO · {copy.Label} duplicated");
    }

    void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_draft is null) return;
        PushHistory();
        _macros.RemoveAll(item => item.Id == _draft.Id);
        StoreBoard();
        _draft = MacrosOnPage.FirstOrDefault()?.Copy();
        _dirty = false;
        RenderMacros();
        LoadEditor();
    }

    void Save_Click(object sender, RoutedEventArgs e) => SaveDraft(true, history: true);

    void SaveDraft(bool announce, bool history = false)
    {
        if (history) PushHistory();
        if (_draft is null) return;
        _draft.Label = string.IsNullOrWhiteSpace(NameBox.Text) ? "Macro" : NameBox.Text.Trim();
        _draft.AutomationEnabled = AutomationEnabledBox.IsChecked == true;
        _draft.Triggers ??= [];
        (_draft.ColumnSpan, _draft.RowSpan) = TileSizeBox.SelectedIndex switch
        {
            1 => (2, 1),
            2 => (1, 2),
            3 => (2, 2),
            _ => (1, 1)
        };
        var existing = _macros.FirstOrDefault(item => item.Id == _draft.Id);
        if (existing is null)
        {
            _draft.Page = _outputSlot is null ? _page : 0;
            _draft.OutputSlot = _outputSlot ?? "";
            _macros.Add(_draft.Copy());
        }
        else
        {
            // Board cells belong to the board, not the editor. Keep the current cell while saving
            // a label or action so a drag or the cell menu is not undone by the next Save click.
            _draft.StartNewRow = existing.StartNewRow;
            _draft.Row = existing.Row;
            _draft.Column = existing.Column;
            _draft.Page = existing.Page;
            _draft.OutputSlot = existing.OutputSlot;
            var index = _macros.IndexOf(existing);
            _macros[index] = _draft.Copy();
        }
        StoreBoard();
        _dirty = false;
        if (NameBox.Text != _draft.Label)
        {
            _syncing = true;
            try { NameBox.Text = _draft.Label; }
            finally { _syncing = false; }
        }
        if (ColorBox.Text != _draft.Color)
        {
            _syncing = true;
            try { ColorBox.Text = _draft.Color; }
            finally { _syncing = false; }
        }
        RenderMacros();
        UpdateColorPreview();
        UpdateColorChoiceHighlight();
        EditStatus.Text = "SAVED";
        if (announce) Status?.Invoke($"MACRO · {_draft.Label} saved");
    }

    void PracticeChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(RefreshPracticeList)); return; }
        if (PracticeExpander.IsExpanded) RefreshPracticeList();
    }

    void PracticeExpander_Expanded(object sender, RoutedEventArgs e) => RefreshPractice();

    // ---------- practice timer ----------

    void RefreshPractice()
    {
        var segments = _engine.State.PracticeSegments;
        _practice.Load(segments, _engine.State.PracticeIndex);
        RefreshPracticeList();
        RefreshPracticeStatus();
    }

    void RefreshPracticeList()
    {
        var segments = _engine.State.PracticeSegments;
        var selected = _practice.Index;
        _syncing = true;
        try
        {
            PracticeList.ItemsSource = segments.Select((segment, index) =>
                $"{(index == selected ? "▶" : " ")} {index + 1:00}  {segment.Name}  ·  {PracticeTimer.Format(segment.Seconds)}").ToArray();
            PracticeList.SelectedIndex = segments.Count == 0 ? -1 : Math.Clamp(selected, 0, segments.Count - 1);
        }
        finally { _syncing = false; }
        PracticeStartButton.IsEnabled = segments.Count > 0;
        PracticeNextButton.IsEnabled = segments.Count > 1;
        PracticeResetButton.IsEnabled = segments.Count > 0;
    }

    void RefreshPracticeStatus()
    {
        var segments = _engine.State.PracticeSegments;
        if (segments.Count == 0)
        {
            PracticeStatus.Text = "No segments. Add one below: a name and a length in minutes.";
            PracticeStartButton.Content = "Start";
            return;
        }
        var index = Math.Clamp(_practice.Index, 0, segments.Count - 1);
        var segment = segments[index];
        PracticeStartButton.Content = _practice.Running ? "Pause" : "Start";
        PracticeStatus.Text = $"{(_practice.Running ? "▶" : _practice.Expired ? "■" : "■")} {PracticeTimer.Format(_practice.RemainingSeconds)} · {segment.Name} · segment {index + 1} of {segments.Count}";
    }

    void PracticeStart_Click(object sender, RoutedEventArgs e)
    {
        if (_engine.State.PracticeSegments.Count == 0) return;
        _practice.Toggle();
        RefreshPracticeStatus();
    }

    void PracticeNext_Click(object sender, RoutedEventArgs e)
    {
        _practice.Next();
        _engine.StorePractice(_engine.State.PracticeSegments, _practice.Index);
        RefreshPracticeList();
        RefreshPracticeStatus();
    }

    void PracticeReset_Click(object sender, RoutedEventArgs e)
    {
        _practice.Reset();
        RefreshPracticeStatus();
    }

    void PracticeList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || PracticeList.SelectedIndex < 0) return;
        _practice.Jump(PracticeList.SelectedIndex);
        _engine.StorePractice(_engine.State.PracticeSegments, _practice.Index);
        RefreshPracticeStatus();
    }

    void PracticeList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (PracticeList.SelectedIndex < 0) return;
        _practice.Jump(PracticeList.SelectedIndex);
        _practice.Start();
        RefreshPracticeStatus();
    }

    void PracticeAdd_Click(object sender, RoutedEventArgs e)
    {
        var name = (PracticeNameBox.Text ?? "").Trim();
        if (name.Length == 0) { Status?.Invoke("PRACTICE · Type a segment name first"); return; }
        if (!double.TryParse(PracticeMinutesBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var minutes)
            && !double.TryParse(PracticeMinutesBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out minutes))
            minutes = 5;
        var segment = new PracticeSegment { Name = name, Seconds = (int)Math.Round(Math.Clamp(minutes, 0.1, 60) * 60) };
        var segments = _engine.State.PracticeSegments.Select(item => item.Copy()).ToList();
        segments.Add(segment);
        _engine.StorePractice(segments, _practice.Index);
        PracticeNameBox.Text = "";
        PracticeMinutesBox.Text = "";
        RefreshPractice();
        Status?.Invoke($"PRACTICE · Added {segment.Name}");
    }

    void PracticeRemove_Click(object sender, RoutedEventArgs e)
    {
        var index = PracticeList.SelectedIndex;
        var segments = _engine.State.PracticeSegments;
        if (index < 0 || index >= segments.Count) return;
        var next = segments.Where((_, at) => at != index).Select(item => item.Copy()).ToList();
        _engine.StorePractice(next, Math.Min(index, Math.Max(0, next.Count - 1)));
        RefreshPractice();
        Status?.Invoke("PRACTICE · Removed segment");
    }

    void Name_Changed(object sender, TextChangedEventArgs e)
    {
        if (_syncing || _draft is null) return;
        _draft.Label = NameBox.Text;
        _dirty = true;
        EditStatus.Text = "UNSAVED";
    }

    /// <summary>Choosing a tile size resizes the card at once and saves it, without waiting for
    /// the Save macro button. The Save button still commits the same value.</summary>
    void TileSize_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _draft is null) return;
        (_draft.ColumnSpan, _draft.RowSpan) = TileSizeBox.SelectedIndex switch
        {
            1 => (2, 1),
            2 => (1, 2),
            3 => (2, 2),
            _ => (1, 1)
        };
        SaveDraft(false, history: true);
    }

    void BuildColorChoices()
    {
        ColorChoices.Children.Clear();
        AddColorChoice("", "Theme accent", 54);
        foreach (var color in MacroColors) AddColorChoice(color, color, 26);
    }

    void AddColorChoice(string value, string tip, double width)
    {
        var swatch = new Button
        {
            Width = width,
            Height = 26,
            MinHeight = 26,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 4, 4),
            Tag = value,
            ToolTip = tip
        };
        if (value.Length == 0)
        {
            swatch.Content = "THEME";
            swatch.FontSize = 9;
            swatch.Style = (Style)Resources["MacroAction"];
        }
        else if (ParseColor(value) is Color color)
        {
            swatch.Background = ColorBrush(color);
            swatch.BorderBrush = (Brush)Resources["MacroBorderBrush"];
        }
        swatch.Click += ColorChoice_Click;
        ColorChoices.Children.Add(swatch);
    }

    void ColorChoice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string color }) SetMacroColor(color);
    }

    void Color_Changed(object sender, TextChangedEventArgs e)
    {
        if (_syncing || _draft is null) return;
        var text = ColorBox.Text.Trim();
        if (text.Length == 0)
        {
            _draft.Color = "";
            _dirty = true;
            EditStatus.Text = "UNSAVED";
            UpdateColorPreview();
            UpdateColorChoiceHighlight();
            return;
        }
        if (!TryParseColor(text, out var color))
        {
            EditStatus.Text = "COLOR?";
            UpdateColorPreview();
            return;
        }
        _draft.Color = NormalizeColor(color);
        _dirty = true;
        EditStatus.Text = "UNSAVED";
        UpdateColorPreview();
        UpdateColorChoiceHighlight();
    }

    void Color_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_draft is null) return;
        _syncing = true;
        try { ColorBox.Text = _draft.Color; }
        finally { _syncing = false; }
        UpdateColorPreview();
        UpdateColorChoiceHighlight();
    }

    void SetMacroColor(string value)
    {
        if (_draft is null) return;
        if (value.Length == 0) _draft.Color = "";
        else if (ParseColor(value) is Color chosen) _draft.Color = NormalizeColor(chosen);
        else return;
        _dirty = true;
        _syncing = true;
        try { ColorBox.Text = _draft.Color; }
        finally { _syncing = false; }
        EditStatus.Text = "UNSAVED";
        UpdateColorPreview();
        UpdateColorChoiceHighlight();
    }

    void UpdateColorPreview()
    {
        var color = _draft is not null && ParseColor(_draft.Color) is Color custom
            ? custom
            : (Resources["MacroAccentSoftBrush"] as SolidColorBrush)?.Color ?? Color.FromRgb(0x12, 0x3C, 0x33);
        ColorPreview.Background = ColorBrush(color);
        ColorPreview.ToolTip = _draft is not null && ParseColor(_draft.Color) is not null
            ? _draft.Color
            : "Theme accent";
    }

    void UpdateColorChoiceHighlight()
    {
        var selected = _draft?.Color ?? "";
        foreach (var swatch in ColorChoices.Children.OfType<Button>())
        {
            var isSelected = string.Equals(swatch.Tag as string ?? "", selected, StringComparison.OrdinalIgnoreCase);
            swatch.BorderThickness = new Thickness(isSelected ? 3 : 1);
            swatch.BorderBrush = isSelected
                ? (Brush)Resources["MacroTextBrush"]
                : (Brush)Resources["MacroBorderBrush"];
        }
    }

    /// <summary>Reads the game-clock field as MM:SS. A plain number is still accepted as seconds so
    /// macros saved by an older build keep their value when they are opened.</summary>
    static bool TryParseClock(string? text, out int seconds)
    {
        seconds = 0;
        text = (text ?? "").Trim();
        if (text.Length == 0) return false;
        if (!text.Contains(':')) return int.TryParse(text, out seconds);
        var parts = text.Split(':');
        if (parts.Length != 2 || !int.TryParse(parts[0].Trim(), out var minutes)
            || !int.TryParse(parts[1].Trim(), out var remainder) || minutes < 0 || remainder is < 0 or > 59) return false;
        seconds = Math.Clamp(minutes * 60 + remainder, 0, 9999);
        return true;
    }

    static string ClockText(int seconds) => GameEngine.FormatClock(Math.Clamp(seconds, 0, 9999));

    static bool TryParseColor(string? text, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text) || text[0] != '#') return false;
        try
        {
            var parsed = (Color)ColorConverter.ConvertFromString(text)!;
            color = Color.FromRgb(parsed.R, parsed.G, parsed.B);
            return true;
        }
        catch { return false; }
    }

    static Color? ParseColor(string? text) => TryParseColor(text, out var color) ? color : null;

    static string NormalizeColor(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    static Brush ColorBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    void Kind_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        // The data-layer step is mainly used to turn a field off across layouts, so start with the
        // box unchecked and All layouts chosen when the operator switches to it. Selecting an
        // existing step restores its saved choice.
        if (SelectedKind == MacroActionKind.LayoutData)
        {
            LayerVisibleBox.IsChecked = false;
            _layerChoicesIncludeAll = false;
            UpdateFields();
            var all = LayerLayoutBox.Items.OfType<LayoutChoice>()
                .FirstOrDefault(choice => string.IsNullOrWhiteSpace(choice.LayoutId));
            if (all is not null) LayerLayoutBox.SelectedItem = all;
            return;
        }
        UpdateFields();
    }

    void Side_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncing && SelectedKind is MacroActionKind.RosterStat or MacroActionKind.PlayerOnAir) SyncRoster();
    }

    void BrowseVideo_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose a video for this macro step",
            Filter = "Video clips|*.mp4;*.mov;*.wmv;*.avi;*.mkv;*.webm;*.m4v|All files|*.*"
        };
        if (dialog.ShowDialog() == true) VideoPathBox.Text = dialog.FileName;
    }

    MacroAction ReadActionFromFields()
    {
        var kind = SelectedKind;
        var command = CommandBox.SelectedItem as CommandChoice;
        var sportValue = SportValueBox.SelectedItem as SportValueChoice;
        var customValue = CustomValueBox.SelectedItem as CustomValueChoice;
        var copyTarget = CopyTargetBox.SelectedItem as CustomValueChoice;
        var copySource = CopySourceBox.SelectedItem as ValueSourceChoice;
        var media = MediaBox.SelectedItem as MediaChoice;
        var volumeMedia = VolumeMediaBox.SelectedItem as MediaChoice;
        var chained = MacroChoiceBox.SelectedItem as MacroPick;
        var clock = ClockBox.SelectedItem as ClockChoice;
        var customClock = CustomClockBox.SelectedItem as CustomValueChoice;
        var flagType = FlagTypeBox.SelectedItem as string ?? "";
        var layout = LayoutBox.SelectedItem as LayoutChoice;
        var scene = SceneBox.SelectedItem as SceneChoice;
        var effectLayout = EffectLayoutBox.SelectedItem as LayoutChoice;
        var effectElement = EffectElementBox.SelectedItem as EffectElementChoice;
        var effectIndex = Math.Clamp(EffectBox.SelectedIndex, 0, 2);
        var effectAmount = Math.Clamp(int.TryParse(EffectAmountBox.Text, out var parsedEffect) ? parsedEffect : 50, 0, 100);
        var value = int.TryParse(ValueBox.Text, out var parsedValue) ? parsedValue : 0;
        if (kind == MacroActionKind.SetGameClock && TryParseClock(ValueBox.Text, out var clockSeconds)) value = clockSeconds;
        if (kind == MacroActionKind.PenaltyFlag) value = ClearFlagBox.IsChecked == true ? 0 : 1;
        if (kind == MacroActionKind.ClockControl) value = Math.Clamp(ClockActionBox.SelectedIndex, 0, 3);
        if (kind == MacroActionKind.CustomClock) value = Math.Clamp(CustomClockActionBox.SelectedIndex, 0, 3);
        if (kind == MacroActionKind.ClockMessage) value = Math.Clamp(ClockMessageBox.SelectedIndex, 0, 3);
        if (kind == MacroActionKind.MediaVolume)
            value = Math.Clamp(int.TryParse(VolumePercentBox.Text, out var percent) ? percent : 100, 0, 100);
        if (kind == MacroActionKind.LayerEffect) value = effectIndex;
        var layerLayout = LayerLayoutBox.SelectedItem as LayoutChoice;
        var layerElement = LayerElementBox.SelectedItem as EffectElementChoice;
        var layerGroup = LayerGroupBox.SelectedItem as EffectElementChoice;
        var layerState = LayerStateBox.SelectedItem as EffectElementChoice;
        var layerData = LayerDataBox.SelectedItem as DataFieldChoice;
        var objectLayout = ObjectLayoutBox.SelectedItem as LayoutChoice;
        var objectElement = ObjectElementBox.SelectedItem as EffectElementChoice;
        var objectSource = ObjectSourceBox.SelectedItem as LayoutChoice;
        var layerKind = kind is MacroActionKind.LayoutLayer or MacroActionKind.LayoutGroup
            or MacroActionKind.LayoutState or MacroActionKind.LayoutData;
        var replaySeconds = double.TryParse(ReplaySecondsBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var replayBack)
            ? Math.Clamp(replayBack, 0, 600) : 8;
        var replaySpeed = double.TryParse(ReplaySpeedBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var replayRate)
            ? Math.Clamp(replayRate, 0.1, 2) : 1;
        var volumeMode = kind == MacroActionKind.MediaVolume ? Math.Clamp(VolumeModeBox.SelectedIndex, 0, 2) : 0;
        var mediaStep = kind is MacroActionKind.PlayVideo or MacroActionKind.PutOnAir or MacroActionKind.TakeOffAir;
        var text = kind switch
        {
            MacroActionKind.TickerNews => TickerTextBox.Text.Trim(),
            MacroActionKind.Note => NoteTextBox.Text.Trim(),
            MacroActionKind.CopyValue => copySource?.Source.Token ?? "",
            MacroActionKind.LayerEffect => (EffectColorBox.Text ?? "").Trim(),
            MacroActionKind.LayoutObject => objectSource?.LayoutId ?? "",
            _ => ""
        };
        return new MacroAction
        {
            Kind = kind,
            Home = kind is MacroActionKind.LayoutLayer or MacroActionKind.LayoutGroup or MacroActionKind.LayoutData
                ? LayerVisibleBox.IsChecked == true
                : SideBox.SelectedIndex != 1,
            Amount = kind == MacroActionKind.LayerEffect
                ? effectAmount
                : int.TryParse(AmountBox.Text, out var amount) ? amount : 1,
            Value = value,
            Text = text,
            Mute = kind == MacroActionKind.MediaVolume && volumeMode != 0,
            Muted = volumeMode == 1,
            Path = kind switch
            {
                MacroActionKind.PlayVideo or MacroActionKind.PutOnAir or MacroActionKind.TakeOffAir => VideoPathBox.Text.Trim(),
                MacroActionKind.SwitchLayout => layout?.LayoutId ?? "",
                MacroActionKind.StoryboardScene => scene?.Id ?? "",
                MacroActionKind.LayerEffect => effectElement?.Id ?? "",
                MacroActionKind.LayoutLayer => layerElement?.Id ?? "",
                MacroActionKind.LayoutGroup => layerGroup?.Id ?? "",
                MacroActionKind.LayoutState => layerState?.Id ?? "",
                MacroActionKind.LayoutData => layerData?.Token ?? "",
                MacroActionKind.LayoutObject => objectElement?.Id ?? "",
                MacroActionKind.PenaltyFlag => flagType,
                MacroActionKind.Control => command?.Id ?? "",
                MacroActionKind.SportValue => sportValue?.Id ?? "",
                MacroActionKind.CustomValue => customValue?.Id ?? "",
                MacroActionKind.CopyValue => copyTarget?.Id ?? "",
                MacroActionKind.ClockControl => clock?.Id ?? "game",
                MacroActionKind.CustomClock => customClock?.Id ?? "",
                MacroActionKind.MediaVolume => volumeMedia?.Path ?? "",
                MacroActionKind.RunMacro => chained?.Id ?? "",
                MacroActionKind.Replay => ReplayPath(ReplayActionBox.SelectedIndex),
                MacroActionKind.VenueMoment or MacroActionKind.VenueSend => (VenueTargetBox.SelectedItem as VenuePick)?.Id ?? "",
                _ => ""
            },
            Label = kind == MacroActionKind.Control ? command?.Label ?? ""
                : kind == MacroActionKind.CustomClock ? customClock?.Label ?? ""
                : kind == MacroActionKind.SportValue ? sportValue?.Label ?? ""
                : kind == MacroActionKind.CustomValue ? customValue?.Label ?? ""
                : kind == MacroActionKind.CopyValue ? copyTarget?.Label ?? ""
                : kind == MacroActionKind.SwitchLayout ? layout?.Label ?? ""
                : kind == MacroActionKind.StoryboardScene ? scene?.Label ?? ""
                : kind == MacroActionKind.LayerEffect ? effectElement?.Label ?? ""
                : kind == MacroActionKind.LayoutLayer ? layerElement?.Label ?? ""
                : kind == MacroActionKind.LayoutGroup ? layerGroup?.Label ?? ""
                : kind == MacroActionKind.LayoutState ? layerState?.Label ?? ""
                : kind == MacroActionKind.LayoutData ? layerData?.Label ?? ""
                : kind == MacroActionKind.LayoutObject
                    ? $"{(objectElement is null ? "layout object" : StripObjectStatus(objectElement.Label))} → {(objectSource?.Label ?? "no layout")}"
                : kind == MacroActionKind.PenaltyFlag ? flagType
                : kind == MacroActionKind.MediaVolume ? volumeMedia?.Label ?? ""
                : kind == MacroActionKind.RunMacro ? chained?.Label ?? ""
                : kind is MacroActionKind.VenueMoment or MacroActionKind.VenueSend
                    ? (VenueTargetBox.SelectedItem as VenuePick)?.Label ?? ""
                : mediaStep && media is not null
                    && string.Equals(media.Path, VideoPathBox.Text.Trim(), StringComparison.OrdinalIgnoreCase)
                    ? media.Label
                    : "",
            DisplayId = kind == MacroActionKind.SwitchLayout
                    ? (LayoutDisplayBox.SelectedItem as LayoutDisplayChoice)?.DisplayId ?? ""
                : kind == MacroActionKind.LayerEffect ? effectLayout?.DisplayId ?? ""
                : kind == MacroActionKind.LayoutObject ? objectLayout?.DisplayId ?? ""
                : layerKind ? layerLayout?.DisplayId ?? "" : "",
            LayoutId = kind == MacroActionKind.LayerEffect ? effectLayout?.LayoutId ?? ""
                : kind == MacroActionKind.LayoutObject ? objectLayout?.LayoutId ?? ""
                : layerKind ? layerLayout?.LayoutId ?? "" : "",
            OnlyIfLayoutId = layerKind && LayerOnlyOnLayoutBox.IsChecked == true
                ? (LayerGuardLayoutBox.SelectedItem as LayoutChoice)?.LayoutId ?? ""
                : "",
            PlayerId = (PlayerBox.SelectedItem as PlayerChoice)?.Id ?? "",
            PlayerName = (PlayerBox.SelectedItem as PlayerChoice)?.Label ?? "",
            StatName = kind == MacroActionKind.RosterStat ? StatBox.Text.Trim() : "",
            BypassOutput = AlwaysDirect(kind) || BypassOutputBox.IsChecked == true,
            WaitSeconds = kind == MacroActionKind.Replay ? replaySeconds
                : double.TryParse(WaitSecondsBox.Text, out var waitSeconds) ? waitSeconds : 1,
            ReplaySpeed = kind == MacroActionKind.Replay ? replaySpeed : 0,
            Delta = kind == MacroActionKind.SportValue
                ? SportDeltaBox.IsChecked == true
                : kind == MacroActionKind.CustomValue
                    ? CustomDeltaBox.IsChecked == true
                    : DeltaBox.IsChecked == true
        };
    }

    /// <summary>Strips the “ · currently …” suffix from a layout-object label for a step summary.</summary>
    static string StripObjectStatus(string label)
    {
        var cut = label.IndexOf(" ·", StringComparison.Ordinal);
        return cut < 0 ? label : label[..cut];
    }

    void AddStep_Click(object sender, RoutedEventArgs e)
    {
        if (_draft is null) return;
        PushHistory();
        _draft.Actions.Add(ReadActionFromFields());
        _dirty = true;
        StepList.Items.Refresh();
        StepList.SelectedIndex = _draft.Actions.Count - 1;
        EditStatus.Text = "UNSAVED";
    }

    void UpdateStep_Click(object sender, RoutedEventArgs e)
    {
        if (_draft is null || StepList.SelectedItem is not MacroAction action) return;
        PushHistory();
        var replacement = ReadActionFromFields();
        action.Kind = replacement.Kind;
        action.Home = replacement.Home;
        action.Amount = replacement.Amount;
        action.Value = replacement.Value;
        action.Path = replacement.Path;
        action.DisplayId = replacement.DisplayId;
        action.LayoutId = replacement.LayoutId;
        action.OnlyIfLayoutId = replacement.OnlyIfLayoutId;
        action.Label = replacement.Label;
        action.PlayerId = replacement.PlayerId;
        action.PlayerName = replacement.PlayerName;
        action.StatName = replacement.StatName;
        action.Text = replacement.Text;
        action.Mute = replacement.Mute;
        action.Muted = replacement.Muted;
        action.Delta = replacement.Delta;
        action.BypassOutput = replacement.BypassOutput;
        action.WaitSeconds = replacement.WaitSeconds;
        action.ReplaySpeed = replacement.ReplaySpeed;
        _dirty = true;
        StepList.Items.Refresh();
        EditStatus.Text = "UNSAVED";
    }

    void Step_Selected(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || StepList.SelectedItem is not MacroAction action) return;
        _syncing = true;
        try
        {
            KindBox.SelectedItem = KindBox.Items.OfType<KindChoice>().FirstOrDefault(choice => choice.Kind == action.Kind);
            SideBox.SelectedIndex = action.Home ? 0 : 1;
            AmountBox.Text = action.Amount.ToString();
            ValueBox.Text = action.Kind == MacroActionKind.SetGameClock ? ClockText(action.Value) : action.Value.ToString();
            WaitSecondsBox.Text = Math.Clamp(action.WaitSeconds, 0, 60).ToString("0.##");
            BypassOutputBox.IsChecked = action.BypassOutput || action.Kind is MacroActionKind.PlayVideo
                or MacroActionKind.PutOnAir or MacroActionKind.TakeOffAir or MacroActionKind.SwitchLayout;
            VideoPathBox.Text = action.Path;
            RefreshMediaChoices();
            MediaBox.SelectedItem = MediaBox.Items.OfType<MediaChoice>()
                .FirstOrDefault(choice => string.Equals(choice.Path, action.Path, StringComparison.OrdinalIgnoreCase));
            DeltaBox.IsChecked = action.Delta;
            if (action.Kind is MacroActionKind.VenueMoment or MacroActionKind.VenueSend)
            {
                RefreshVenueChoices();
                VenueTargetBox.SelectedItem = VenueTargetBox.Items.OfType<VenuePick>()
                    .FirstOrDefault(choice => string.Equals(choice.Id, action.Path, StringComparison.OrdinalIgnoreCase));
                ValueBox.Text = action.Value.ToString();
            }
            if (action.Kind == MacroActionKind.Control)
            {
                RefreshCommandChoices();
                CommandBox.SelectedItem = CommandBox.Items.OfType<CommandChoice>()
                    .FirstOrDefault(choice => string.Equals(choice.Id, action.Path, StringComparison.OrdinalIgnoreCase));
            }
            if (action.Kind == MacroActionKind.SportValue)
            {
                RefreshSportValueChoices();
                SportValueBox.SelectedItem = SportValueBox.Items.OfType<SportValueChoice>()
                    .FirstOrDefault(choice => string.Equals(choice.Id, action.Path, StringComparison.OrdinalIgnoreCase));
                SportDeltaBox.IsChecked = action.Delta;
            }
            if (action.Kind == MacroActionKind.CustomValue)
            {
                RefreshCustomValueChoices();
                CustomValueBox.SelectedItem = CustomValueBox.Items.OfType<CustomValueChoice>()
                    .FirstOrDefault(choice => string.Equals(choice.Id, action.Path, StringComparison.OrdinalIgnoreCase));
                CustomDeltaBox.IsChecked = action.Delta;
            }
            if (action.Kind == MacroActionKind.CopyValue)
            {
                RefreshCopyValueChoices();
                CopyTargetBox.SelectedItem = CopyTargetBox.Items.OfType<CustomValueChoice>()
                    .FirstOrDefault(choice => string.Equals(choice.Id, action.Path, StringComparison.OrdinalIgnoreCase));
                CopySourceBox.SelectedItem = CopySourceBox.Items.OfType<ValueSourceChoice>()
                    .FirstOrDefault(choice => string.Equals(choice.Source.Token, action.Text, StringComparison.OrdinalIgnoreCase));
            }
            if (action.Kind is MacroActionKind.RosterStat or MacroActionKind.PlayerOnAir)
            {
                SyncRoster();
                PlayerBox.SelectedItem = PlayerBox.Items.OfType<PlayerChoice>().FirstOrDefault(choice => choice.Id == action.PlayerId);
                StatBox.Text = action.StatName;
            }
            if (action.Kind == MacroActionKind.PenaltyFlag)
            {
                RefreshFlagChoices();
                FlagTypeBox.SelectedItem = action.Path;
                ClearFlagBox.IsChecked = action.Value == 0;
            }
            if (action.Kind == MacroActionKind.SwitchLayout)
            {
                RefreshLayoutChoices(action.DisplayId, action.Path);
                if (LayoutBox.SelectedItem is null && !string.IsNullOrWhiteSpace(action.Path))
                    LayoutBox.SelectedItem = LayoutBox.Items.OfType<LayoutChoice>().FirstOrDefault(choice =>
                        string.Equals(choice.LayoutId, action.Path, StringComparison.OrdinalIgnoreCase));
            }
            if (action.Kind == MacroActionKind.StoryboardScene)
            {
                RefreshSceneChoices();
                SceneBox.SelectedItem = SceneBox.Items.OfType<SceneChoice>()
                    .FirstOrDefault(choice => string.Equals(choice.Id, action.Path, StringComparison.OrdinalIgnoreCase))
                    ?? SceneBox.Items.OfType<SceneChoice>().FirstOrDefault(choice =>
                        string.Equals(choice.Label, action.Label, StringComparison.OrdinalIgnoreCase));
            }
            if (action.Kind == MacroActionKind.LayerEffect)
            {
                RefreshEffectLayoutChoices();
                EffectLayoutBox.SelectedItem = EffectLayoutBox.Items.OfType<LayoutChoice>().FirstOrDefault(choice =>
                    string.Equals(choice.DisplayId, action.DisplayId, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(choice.LayoutId, action.LayoutId, StringComparison.OrdinalIgnoreCase));
                RefreshEffectElements();
                EffectElementBox.SelectedItem = EffectElementBox.Items.OfType<EffectElementChoice>()
                    .FirstOrDefault(choice => string.Equals(choice.Id, action.Path, StringComparison.OrdinalIgnoreCase));
                EffectBox.SelectedIndex = Math.Clamp(action.Value, 0, 2);
                EffectAmountBox.Text = Math.Clamp(action.Amount, 0, 100).ToString();
                EffectColorBox.Text = string.IsNullOrWhiteSpace(action.Text) ? "#FF38D7A3" : action.Text;
            }
            if (action.Kind is MacroActionKind.LayoutLayer or MacroActionKind.LayoutGroup
                or MacroActionKind.LayoutState or MacroActionKind.LayoutData)
            {
                RefreshLayerTargets();
                var layoutChoice = LayerLayoutBox.Items.OfType<LayoutChoice>().FirstOrDefault(choice =>
                    string.Equals(choice.DisplayId, action.DisplayId, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(choice.LayoutId, action.LayoutId, StringComparison.OrdinalIgnoreCase));
                if (action.Kind == MacroActionKind.LayoutData && string.IsNullOrWhiteSpace(action.LayoutId))
                    layoutChoice = LayerLayoutBox.Items.OfType<LayoutChoice>().FirstOrDefault(choice =>
                        string.IsNullOrWhiteSpace(choice.LayoutId));
                LayerLayoutBox.SelectedItem = layoutChoice ?? LayerLayoutBox.Items.OfType<LayoutChoice>().FirstOrDefault();
                RefreshLayerParts();
                if (action.Kind == MacroActionKind.LayoutData)
                {
                    RefreshDataFields();
                    LayerDataBox.SelectedItem = LayerDataBox.Items.OfType<DataFieldChoice>()
                        .FirstOrDefault(choice => string.Equals(choice.Token, action.Path, StringComparison.OrdinalIgnoreCase))
                        ?? LayerDataBox.Items.OfType<DataFieldChoice>().FirstOrDefault();
                }
                else
                {
                    var target = action.Kind switch
                    {
                        MacroActionKind.LayoutLayer => LayerElementBox,
                        MacroActionKind.LayoutGroup => LayerGroupBox,
                        _ => LayerStateBox
                    };
                    target.SelectedItem = target.Items.OfType<EffectElementChoice>()
                        .FirstOrDefault(choice => string.Equals(choice.Id, action.Path, StringComparison.OrdinalIgnoreCase))
                        ?? target.Items.OfType<EffectElementChoice>().FirstOrDefault();
                }
                LayerOnlyOnLayoutBox.IsChecked = !string.IsNullOrWhiteSpace(action.OnlyIfLayoutId);
                LayerGuardLayoutBox.SelectedItem = LayerGuardLayoutBox.Items.OfType<LayoutChoice>()
                    .FirstOrDefault(choice => string.Equals(choice.LayoutId, action.OnlyIfLayoutId, StringComparison.OrdinalIgnoreCase))
                    ?? LayerGuardLayoutBox.Items.OfType<LayoutChoice>().FirstOrDefault();
                LayerGuardLayoutBox.Visibility = LayerOnlyOnLayoutBox.IsChecked == true
                    ? Visibility.Visible : Visibility.Collapsed;
                LayerVisibleBox.IsChecked = action.Home;
            }
            if (action.Kind == MacroActionKind.LayoutObject)
            {
                RefreshLayoutObjectTargets();
                var hostChoice = ObjectLayoutBox.Items.OfType<LayoutChoice>().FirstOrDefault(choice =>
                    string.Equals(choice.DisplayId, action.DisplayId, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(choice.LayoutId, action.LayoutId, StringComparison.OrdinalIgnoreCase))
                    ?? ObjectLayoutBox.Items.OfType<LayoutChoice>().FirstOrDefault(choice =>
                        string.Equals(choice.LayoutId, action.LayoutId, StringComparison.OrdinalIgnoreCase));
                if (hostChoice is not null) ObjectLayoutBox.SelectedItem = hostChoice;
                RefreshLayoutObjectElements();
                ObjectElementBox.SelectedItem = ObjectElementBox.Items.OfType<EffectElementChoice>()
                    .FirstOrDefault(choice => string.Equals(choice.Id, action.Path, StringComparison.OrdinalIgnoreCase))
                    ?? ObjectElementBox.Items.OfType<EffectElementChoice>().FirstOrDefault();
                ObjectSourceBox.SelectedItem = ObjectSourceBox.Items.OfType<LayoutChoice>()
                    .FirstOrDefault(choice => string.Equals(choice.LayoutId, action.Text, StringComparison.OrdinalIgnoreCase))
                    ?? ObjectSourceBox.Items.OfType<LayoutChoice>().FirstOrDefault();
            }
            if (action.Kind == MacroActionKind.ClockControl)
            {
                var clocks = ClockBox.Items.OfType<ClockChoice>().ToList();
                ClockBox.SelectedItem = clocks.FirstOrDefault(choice =>
                    string.Equals(choice.Id, action.Path, StringComparison.OrdinalIgnoreCase)) ?? clocks.FirstOrDefault();
                ClockActionBox.SelectedIndex = Math.Clamp(action.Value, 0, 3);
            }
            if (action.Kind == MacroActionKind.CustomClock)
            {
                RefreshCustomClockChoices();
                var customClocks = CustomClockBox.Items.OfType<CustomValueChoice>().ToList();
                CustomClockBox.SelectedItem = customClocks.FirstOrDefault(choice =>
                    string.Equals(choice.Id, action.Path, StringComparison.OrdinalIgnoreCase)) ?? customClocks.FirstOrDefault();
                CustomClockActionBox.SelectedIndex = Math.Clamp(action.Value, 0, 3);
            }
            if (action.Kind == MacroActionKind.ClockMessage)
                ClockMessageBox.SelectedIndex = Math.Clamp(action.Value, 0, 3);
            if (action.Kind == MacroActionKind.MediaVolume)
            {
                RefreshVolumeChoices();
                VolumeMediaBox.SelectedItem = VolumeMediaBox.Items.OfType<MediaChoice>()
                    .FirstOrDefault(choice => string.Equals(choice.Path, action.Path, StringComparison.OrdinalIgnoreCase));
                VolumeModeBox.SelectedIndex = action.Mute ? (action.Muted ? 1 : 2) : 0;
                VolumePercentBox.Text = Math.Clamp(action.Value, 0, 100).ToString();
            }
            if (action.Kind == MacroActionKind.RunMacro)
            {
                RefreshMacroChoices();
                MacroChoiceBox.SelectedItem = MacroChoiceBox.Items.OfType<MacroPick>()
                    .FirstOrDefault(choice => string.Equals(choice.Id, action.Path, StringComparison.OrdinalIgnoreCase));
            }
            if (action.Kind == MacroActionKind.TickerNews) TickerTextBox.Text = action.Text;
            if (action.Kind == MacroActionKind.Note) NoteTextBox.Text = action.Text;
            if (action.Kind == MacroActionKind.Replay)
            {
                var index = (action.Path ?? "").Trim().ToLowerInvariant() switch
                {
                    "start" => 1,
                    "playpause" => 2,
                    "live" => 3,
                    "speed" => 4,
                    _ => 0
                };
                ReplayActionBox.SelectedIndex = index;
                ReplaySecondsBox.Text = Math.Clamp(action.WaitSeconds, 0, 600).ToString("0.##");
                ReplaySpeedBox.Text = (action.ReplaySpeed > 0 ? action.ReplaySpeed : 1).ToString("0.0");
            }
            UpdateFields();
            BypassOutputBox.IsChecked = action.BypassOutput || AlwaysDirect(action.Kind);
        }
        finally { _syncing = false; }
    }

    void StepUp_Click(object sender, RoutedEventArgs e) => MoveStep(-1);

    void StepDown_Click(object sender, RoutedEventArgs e) => MoveStep(1);

    void MoveStep(int delta)
    {
        if (_draft is null || StepList.SelectedItem is not MacroAction action) return;
        var index = _draft.Actions.IndexOf(action);
        var target = index + delta;
        if (index < 0 || target < 0 || target >= _draft.Actions.Count) return;
        PushHistory();
        _draft.Actions.RemoveAt(index);
        _draft.Actions.Insert(target, action);
        _dirty = true;
        StepList.Items.Refresh();
        StepList.SelectedIndex = target;
        EditStatus.Text = "UNSAVED";
    }

        void StepRemove_Click(object sender, RoutedEventArgs e)
    {
        if (_draft is null || StepList.SelectedItem is not MacroAction action) return;
        var index = _draft.Actions.IndexOf(action);
        if (index < 0) return;
        PushHistory();
        _draft.Actions.RemoveAt(index);
        _dirty = true;
        StepList.Items.Refresh();
        if (_draft.Actions.Count > 0) StepList.SelectedIndex = Math.Min(index, _draft.Actions.Count - 1);
        EditStatus.Text = "UNSAVED";
    }

    // ----- undo and redo: whole-board snapshots, including the open draft -----

    void MacroDock_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
        if (e.Key == Key.Z)
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) RedoEdit(); else UndoEdit();
            e.Handled = true;
        }
        else if (e.Key == Key.Y)
        {
            RedoEdit();
            e.Handled = true;
        }
    }

    void Undo_Click(object sender, RoutedEventArgs e) => UndoEdit();

    void Redo_Click(object sender, RoutedEventArgs e) => RedoEdit();

    void UndoEdit()
    {
        if (_historyUndo.Count == 0)
        {
            EditStatus.Text = "NOTHING TO UNDO";
            return;
        }
        _historyRedo.Push(SnapshotEditor());
        RestoreEditor(_historyUndo.Pop());
        EditStatus.Text = "UNDONE";
        Status?.Invoke("MACRO · undone");
        UpdateHistoryButtons();
    }

    void RedoEdit()
    {
        if (_historyRedo.Count == 0)
        {
            EditStatus.Text = "NOTHING TO REDO";
            return;
        }
        _historyUndo.Push(SnapshotEditor());
        RestoreEditor(_historyRedo.Pop());
        EditStatus.Text = "REDONE";
        Status?.Invoke("MACRO · redone");
        UpdateHistoryButtons();
    }

    string SnapshotEditor() => JsonSerializer.Serialize(new MacroEditorState(
        JsonSerializer.Serialize(_macros),
        _draft is null ? "" : JsonSerializer.Serialize(_draft),
        _dirty));

    void PushHistory()
    {
        _historyUndo.Push(SnapshotEditor());
        while (_historyUndo.Count > 80)
        {
            var keep = _historyUndo.Reverse().TakeLast(80).ToArray();
            _historyUndo.Clear();
            foreach (var item in keep) _historyUndo.Push(item);
        }
        _historyRedo.Clear();
        UpdateHistoryButtons();
    }

    void RestoreEditor(string json)
    {
        var state = JsonSerializer.Deserialize<MacroEditorState>(json);
        if (state is null) return;
        _macros = JsonSerializer.Deserialize<List<SavedMacro>>(state.Macros) ?? [];
        _draft = string.IsNullOrWhiteSpace(state.Draft)
            ? null
            : JsonSerializer.Deserialize<SavedMacro>(state.Draft);
        _dirty = state.Dirty;
        StoreBoard();
        RenderMacros();
        LoadEditor();
    }

    void UpdateHistoryButtons()
    {
        if (UndoButton is not null) UndoButton.IsEnabled = _historyUndo.Count > 0;
        if (RedoButton is not null) RedoButton.IsEnabled = _historyRedo.Count > 0;
    }

    // ----- macro board ordering: drag a card onto another card to move it there -----

    void MacroCard_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (sender is Border { Tag: SavedMacro macro })
        {
            _dragMacro = macro;
            _dragOrigin = e.GetPosition(this);
        }
    }

    void MacroCard_MouseUp(object sender, MouseButtonEventArgs e)
    {
        // While a drag is active, the dock's preview handler owns the release and the drop.
        // Clearing the drag here first would turn a real drag into a click that never moves.
        if (_dragging) FinishMacroDrag(e.GetPosition(MacroButtons));
        else _dragMacro = null;
    }

    void MoveMacro(string id, string? beforeId)
    {
        var page = MacrosOnPage.ToList();
        var from = page.FindIndex(macro => macro.Id == id);
        if (from < 0) return;
        var target = beforeId is null ? page.Count : page.FindIndex(macro => macro.Id == beforeId);
        if (target < 0 || target == from) return;
        PushHistory();
        var moved = page[from];
        page.RemoveAt(from);
        // A drop uses the target's original slot: dragging the first card onto the second puts it
        // in the second position, while dragging the second onto the first puts it before it.
        target = Math.Clamp(target, 0, page.Count);
        page.Insert(target, moved);
        // Put the reordered buttons back into the same slots they already occupied. A page or an
        // output section is a contiguous slice of the saved list, so this leaves every other board
        // untouched without assuming output sections have page numbers.
        var ids = page.Select(macro => macro.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var slots = _macros.Select((macro, index) => (macro, index))
            .Where(item => ids.Contains(item.macro.Id)).Select(item => item.index).ToList();
        for (var index = 0; index < slots.Count && index < page.Count; index++)
            _macros[slots[index]] = page[index];
        StoreBoard();
        RenderMacros();
        Status?.Invoke($"MACRO · {moved.Label} moved");
    }

    /// <summary>
    /// Moves a card to an exact board cell. Empty cells are real targets, so a board can have
    /// three buttons in the first column, a gap in the second and one in the third. Dropping on
    /// an occupied cell swaps the two buttons rather than shoving a whole row sideways.
    /// </summary>
    void MoveMacroToTarget(string id, MacroDropTarget target)
    {
        var columns = MacroColumns();
        var placements = LayoutMacros(columns);
        var source = placements.FirstOrDefault(placement => placement.Macro.Id == id);
        if (source is null) return;
        var targetRow = Math.Max(0, target.Row);
        var columnSpan = Math.Clamp(source.Macro.ColumnSpan, 1, 2);
        var targetColumn = Math.Clamp(target.Column, 0, Math.Max(0, columns - columnSpan));
        bool Covers(MacroPlacement placement, int row, int column) =>
            row >= placement.Row && row < placement.Row + Math.Clamp(placement.Macro.RowSpan, 1, 2)
            && column >= placement.Column && column < placement.Column + Math.Clamp(placement.Macro.ColumnSpan, 1, 2);
        // Dropping inside the card's own wide/tall footprint is not a move.
        if (Covers(source, targetRow, targetColumn)) return;

        PushHistory();
        // Materialise the current layout first. Without this, moving one card would make the
        // automatic buttons flow around it and the other cards would not stay in their cells.
        foreach (var placement in placements)
        {
            placement.Macro.Row = placement.Row;
            placement.Macro.Column = placement.Column;
        }
        // Find the card whose real footprint contains the target, not only an exact top-left
        // match. Dropping on the right cell of a 2-wide card must still be a swap.
        var occupant = placements.FirstOrDefault(placement => Covers(placement, targetRow, targetColumn));
        if (occupant is not null && !ReferenceEquals(occupant.Macro, source.Macro))
        {
            occupant.Macro.Row = source.Row;
            occupant.Macro.Column = source.Column;
        }
        source.Macro.Row = targetRow;
        source.Macro.Column = targetColumn;
        StoreBoard();
        RenderMacros();
        Status?.Invoke($"MACRO · {source.Macro.Label} moved");
    }
}
