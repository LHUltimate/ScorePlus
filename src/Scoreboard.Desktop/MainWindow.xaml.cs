using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

public partial class MainWindow : Window, IControlPanelHost, IRemoteDisplayHost
{
    readonly GameEngine _engine = new();
    readonly GameEngine _publishedEngine = new();
    readonly ScorebugCatalog _scorebug = new();
    // Stage 8: operators, audit, failover, backups, rollouts and rehearsal live in one document.
    readonly OperationsStore _operations = new();
    // Stage 3 league operations: officiating, data overlay, highlights, federation and compliance.
    readonly LeagueOpsStore _leagueOps = new();
    // Node rules run against the published state unless a rule explicitly bypasses Update Output.
    readonly AutomationRuntime _automation;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    readonly DispatcherTimer _redundancyTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    // Every fifteen seconds, not five: a recovery point that overwrites the newest file within the
    // minute gains nothing from being written three times as often, and each write is a stall.
    readonly DispatcherTimer _autosave = new() { Interval = TimeSpan.FromSeconds(15) };
    // The rail's peak meter, redrawn a few times a second; the level itself is shared by every window.
    readonly DispatcherTimer _meterTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    readonly Border[] _meterBars = new Border[22];
    int _meterLit = -1;
    readonly List<GameControlWindow> _controlPanels = [];
    readonly ControlPanelView _panel;
    // This window's own display choice and staged layouts. Another panel can stage a different
    // display at the same time; only Update Output sends anything to an audience.
    readonly ProgramSelection _program;
    readonly MediaSession _session;
    readonly ReplayBoothController _booth;
    readonly HardwareService _hardware;
    readonly ScoreboardOutputService _boards = new();
    readonly VenueEngine _venue;
    readonly VenueControlRuntime _venueControl;
    readonly NodeService _nodes;
    readonly CollabLink _collab;
    readonly DataDock _dataDock;
    LeagueCloudService? _leagueCloud;
    bool _displaySync;
    readonly MediaPlayback _playback;
    // Every audience window ever opened this session. Opening the output again adds another one
    // instead of focusing the old window, so a show can spread the graphic over several displays.
    readonly List<OutputWindow> _outputs = [];
    // One ink board per display, shared by every output window for that display. The pen then shows
    // on the projector and on the operator's copy rather than existing inside a single window.
    readonly Dictionary<string, AnnotationBoard> _annotationBoards = new(StringComparer.OrdinalIgnoreCase);
    EventLogWindow? _log;
    ControlRoomWindow? _controlRoom;
    readonly List<MultiviewWindow> _multiviews = [];
    bool _wallSyncHooked;
    ShowWindow? _showWindow;
    CutupsWindow? _cutupsWindow;
    VenueWindow? _venueWindow;
    VenueControlWindow? _venueControlWindow;
    RemoteControlServer? _remote;
    // What /watch is showing, one frame per display, and a counter the page watches so a wall
    // screen only fetches a picture when the graphic changed.
    readonly Dictionary<string,(string Signature, byte[]? Png, long Version)> _watchFrames = new(StringComparer.Ordinal);
    // A display with a camera routed to it is a live picture, not a layout: the browser wall gets
    // that camera's newest frame, refreshed on a short bucket so phones do not re-render every poll.
    readonly Dictionary<string,(long Bucket, byte[] Png)> _watchCameraFrames = new(StringComparer.Ordinal);
    long _watchVersion;
    ScorebugCanvasView? _preview;
    AudiencePreview? _audience;
    // The assignable quick media and quick layout buttons above the rail's meter.
    QuickMediaBar? _quickMedia;
    QuickLayoutBar? _quickLayouts;
    int _eventCount = -1;
    readonly UserPreferences _preferences = LoadPreferences();

    /// <summary>Reads preferences and arms the Next down preview before the console can use it.</summary>
    static UserPreferences LoadPreferences()
    {
        var prefs = PreferencesStore.Load();
        GameEngine.DownPreviewEnabled = prefs.NextDownPreview;
        GameEngine.NewSeriesLiveEnabled = prefs.NewSeriesLive;
        return prefs;
    }
    string? _projectPath;
    bool _initializing = true;
    bool _liveScoreClock = true;
    // The desk can be locked over the top of a live game. The overlay and the remote both read this.
    bool _operatorLocked;
    bool _workspaceEnabled = true;
    // Set while the sport picker is being filled in for the operator, so syncing the control cannot
    // be mistaken for the operator choosing a sport (which starts a new game).
    bool _sportSync;
    bool _gameNameSync;
    // The next autosave starts a fresh recoverable point instead of updating the newest one. Set
    // when a new game starts or a game is loaded, so the previous game keeps its own autosave.
    bool _startNewAutosavePoint = true;
    DateTime _lastAutosaveAt;
    // The game state and the design as they were the last time they went into a .spg file (or
    // started fresh), so a changed layout counts as an unsaved change too.
    string? _savedStateJson;
    string? _savedDesignJson;
    bool _closingAfterPrompt;
    int _lastGameClock = -1;
    int _lastPlayClock = -1;
    bool _lastGameClockRunning;
    bool _lastPlayClockRunning;
    bool _autoHornReady;
    GameControlWindow.ConsoleTab _tab = GameControlWindow.ConsoleTab.Control;
    MacroDock? _macroDock;
    MacroAutomation? _macroAutomation;
    // Production switcher console: buttons and faders on hardware panels or the on-screen console.
    SwitcherConsoleService? _switcherConsole;
    SwitcherConsoleWindow? _switcherWindow;
    MediaEntry? _switcherPreviewCamera;
    LayoutTransition _switcherTransition = LayoutTransition.Fade;
    MotionClip? _switcherTransitionClip;
    VideoTransition? _switcherTransitionVideo;
    double _switcherTransitionSeconds = 0.5;
    bool _switcherDirectMode;
    // T-bar crossfade: the live layout and the staged preview layout blend while the fader is
    // moved, and the take completes at the top of the throw.
    bool _switcherCrossfadeActive;
    double _switcherCrossfadeProgress;
    bool _switcherFaderTakeFired;

    /// <summary>
    /// The exit prompt is on for operators. The UI checks turn it off because they create and close
    /// windows deliberately, and a modal prompt would stall an unattended run.
    /// </summary>
    public static bool PromptOnExit { get; set; } = true;

    // True once the launch box has actually started or opened a game. While it is false the window
    // is still the empty workspace behind the launcher, so closing must never ask to save.
    bool _gameStarted;

    /// <summary>Runs the replacement of the whole show without treating the loaded/new layout as an
    /// operator hand-over. The first rebuild must not play a layout transition video.</summary>
    void WithoutLayoutTransitions(Action action)
    {
        var previous = ScorebugCanvasView.SuppressTransitions;
        ScorebugCanvasView.SuppressTransitions = true;
        try { action(); }
        finally { ScorebugCanvasView.SuppressTransitions = previous; }
    }

    bool WithoutLayoutTransitions(Func<bool> action)
    {
        var previous = ScorebugCanvasView.SuppressTransitions;
        ScorebugCanvasView.SuppressTransitions = true;
        try { return action(); }
        finally { ScorebugCanvasView.SuppressTransitions = previous; }
    }

    /// <summary>Lets unattended checks create windows without opening a network update dialog.</summary>
    public static bool CheckForUpdatesOnLoad { get; set; } = true;

    /// <summary>
    /// Warns before a sport switch clears the old sport's values. The checks turn it off because they
    /// change sports while driving the console, and a modal warning would stall an unattended run.
    /// </summary>
    public static bool WarnOnSportSwitch { get; set; } = true;

    /// <param name="mode">How the app was started: <see cref="LaunchMode.New"/> skips the autosave,
    /// <see cref="LaunchMode.Open"/> loads <paramref name="gamePath"/>. Null keeps the legacy
    /// behaviour of restoring the last autosave, which the tests rely on.</param>
    /// <param name="waitForLaunch">True when the launcher box opens on top of this window: no game
    /// is started or restored until the operator chooses one, and the workspace stays locked.</param>
    public MainWindow(LaunchMode? mode = null, string? gamePath = null, bool waitForLaunch = false)
    {
        InitializeComponent();
        // A 720p laptop or a portrait panel must still be able to open the window. The console
        // reflows and scrolls when it is short; this keeps the outer frame from insisting on a
        // minimum height the monitor does not have.
        var work = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, Math.Max(720, work.Width - 24));
        MinHeight = Math.Min(MinHeight, Math.Max(520, work.Height - 48));
        // Follow the window onto portrait monitors and laptops at 150% scaling instead of hanging
        // the console off the screen; the console itself is reflowable down to its minimum width.
        ScreenFit.Track(this);
        _session = new MediaSession(_preferences);
        // Every media action already reports a clear status line; mirror those into the event log
        // so playing, stopping, retagging and quick-media presses are part of the show record.
        _session.Status += message =>
        {
            // Media events can arrive from a decoder thread, so the log is written on the UI thread.
            if (Dispatcher.CheckAccess()) _engine.RecordEvent("Media", message);
            else Dispatcher.BeginInvoke(new Action(() => _engine.RecordEvent("Media", message)));
        };
        CameraFeed.ReplayWindowSeconds = Math.Clamp(_preferences.ReplaySeconds, 10, 900);
        _booth = new ReplayBoothController(_session, _engine, _preferences);
        ReviewHub.Attach(_engine, _session);
        _playback = _session.Playback;
        _hardware = new HardwareService(_engine);
        _hardware.Snapshot += snapshot => Dispatcher.BeginInvoke(new Action(() => ApplyHardware(snapshot)));
        _hardware.Status += message => Dispatcher.BeginInvoke(new Action(() => StatusText.Text = message));
        _boards.Status += message => Dispatcher.BeginInvoke(new Action(() => StatusText.Text = message));
        ThemeManager.Apply(this, _preferences.Theme);
        BuildSoundMeter();
        _meterTimer.Tick += (_, _) => UpdateSoundMeter();
        _meterTimer.Start();
        DisplayTiming.Apply(_preferences);
        _quickMedia = new QuickMediaBar(_session, _preferences.Theme);
        _quickMedia.Status += message => StatusText.Text = message;
        QuickMediaHost.Content = _quickMedia;
        _quickLayouts = new QuickLayoutBar(_scorebug, _engine, _preferences.Theme);
        _quickLayouts.Status += message => StatusText.Text = message;
        QuickLayoutsHost.Content = _quickLayouts;
        SportSelector.SelectedValuePath = "Id";
        RefreshSports();
        SportSelector.SelectedValue = _engine.State.SportId;

        _engine.Changed += Refresh;
        _engine.Changed += EngineChanged;
        // Generic boards are sent their field only when it changes, so this is cheap on every tick.
        _engine.Changed += () => _boards.Publish(_engine.State);
        _leagueCloud = new LeagueCloudService(_engine, _preferences);
        _leagueCloud.Status += message => Dispatcher.BeginInvoke(new Action(() => StatusText.Text = message));
        _engine.Changed += () => _leagueCloud?.MarkDirty();
        // The venue runs in this same process, so a one-machine show needs no second service. The
        // same engine drives a larger venue's displays when the operator adds targets from Venue.
        _venue = new VenueEngine(_scorebug, _engine);
        _venue.MediaPlayer = item =>
        {
            var media = _session.Library.FirstOrDefault(entry =>
                string.Equals(entry.Path, item.MediaPath, StringComparison.OrdinalIgnoreCase));
            if (media is null) return false;
            _session.Play(media);
            return true;
        };
        // The show writes its own audit trail, and rehearsal withholds every publish. Both are the
        // same objects the Operations window edits, so a switch there takes effect immediately.
        _engine.Audit = _operations.Audit;
        DataOverlayEngine.Active = _leagueOps.State.Overlay;
        _leagueOps.Saved += OnLeagueOpsSaved;
        _scorebug.Rehearsal = _operations.State.Rehearsal;
        _venueControl = new VenueControlRuntime(_scorebug, _engine, _session, _venue);
        _venueControl.Status += message => Dispatcher.BeginInvoke(new Action(() => StatusText.Text = message));
        // Stage 2 venue services: the game-day data bridge and the redundancy monitor run with
        // the show when the venue enables them.
        try { GameDayBridgeWindow.EnsureStarted(_venue.Store, _engine); } catch { }
        try { VenueRedundancyWindow.EnsureStarted(_venue.Store, _scorebug); } catch { }
        _venue.Status += message => Dispatcher.BeginInvoke(new Action(() => StatusText.Text = message));
        _venue.Changed += () => Dispatcher.BeginInvoke(new Action(() => RefreshLayoutIndicators()));
        // Stage 5 is optional infrastructure: with no nodes this service is inert and the console
        // keeps rendering every display in-process. A node only joins when the operator adds one.
        _nodes = new NodeService(_venue, _engine, _scorebug, Dispatcher)
        {
            MediaLibrary = () => _session.Library
        };
        _nodes.Changed += NodesChanged;
        // Content sync: a layout, brand, storyboard or venue edit reaches every connected node as a
        // new package without the operator pressing Send package again.
        _scorebug.Changed += _nodes.ContentChanged;
        _venue.Store.Saved += _nodes.ContentChanged;
        // Work Together: other control machines share this show over a LAN, Tailscale or a VPN.
        _collab = new CollabLink(_operations.State.Collaboration, Dispatcher, CollabSnapshot, ApplyCollabSection,
            AppPaths.Combine("collab-state.json"));
        _operations.Saved += EnsureCollaboration;
        // Review audit entries, cutup archives and failover marks join the live operations store.
        ReviewAuditWiring.Attach(_operations);
        // Send every local edit the moment it is made: game values, graphics, venue, media,
        // camera routes and preview staging all notify the Work Together link directly.
        _engine.Changed += _collab.NotifyLocalChange;
        _scorebug.Changed += _collab.NotifyLocalChange;
        _venue.Changed += _collab.NotifyLocalChange;
        _venue.Store.Saved += _collab.NotifyLocalChange;
        _session.StateChanged += _collab.NotifyLocalChange;
        CameraRouting.Changed += _collab.NotifyLocalChange;
        PreviewSync.Changed += _collab.NotifyLocalChange;
        WindowSync.Changed += _collab.NotifyLocalChange;
        // Review edits, media file manifests and newly arrived peer files use the same link.
        HookReviewHub(ReviewHub.Current);
        TouchlineRemote.Changed += OnTouchlineChanged;
        Closed += (_, _) => TouchlineRemote.Changed -= OnTouchlineChanged;
        _collab.FileResolver = key => CollabFiles.TryResolveKey(key, out var filePath) ? filePath : null;
        _collab.PeerFilesReceived += PeerFilesReceived;
        _dataDock = new DataDock(_engine, _preferences.Theme, _leagueCloud)
        {
            OpenLeagueCloudRequested = () => LeagueCloud_Click(this, new RoutedEventArgs()),
            OpenTickerRequested = () => Ticker_Click(this, new RoutedEventArgs())
        };
        DataHost.Content = _dataDock;
        _timer.Tick += (_, _) =>
        {
            _engine.Tick();
            _venue.Tick(DateTimeOffset.Now);
            _venueControl.Tick(DateTimeOffset.Now);
            _collab.Tick(DateTimeOffset.Now);
        };
        _timer.Start();
        // Stage 2 venue redundancy monitor runs once a second with the show, even when its window
        // is closed, so automatic output failover and processor health stay live.
        _redundancyTimer.Tick += (_, _) => VenueRedundancyRuntime.Current?.Tick(DateTimeOffset.Now);
        _redundancyTimer.Start();
        SyncHistory();
        _autosave.Tick += (_, _) => AutoSave();
        _autosave.Start();

        _automation = new AutomationRuntime(_scorebug, _publishedEngine, _engine)
        {
            // A conditional can run a macro or put a media piece on or off air, not only repaint an
            // element. The runtime owns the artwork; the show owns these two.
            RunCommand = RunAutomationCommand
        };
        // The status bar reads the show spine once a second, from the same heartbeat the rules use
        // instead of a timer of its own.
        ShowHeartbeat.Shared.Tick += BeatShowHealth;
        ShowHeartbeat.Shared.Start();
        Closed += (_, _) => ShowHeartbeat.Shared.Tick -= BeatShowHealth;
        Closed += (_, _) =>
        {
            _operations.Saved -= EnsureCollaboration;
            _leagueOps.Saved -= OnLeagueOpsSaved;
            _engine.Changed -= _collab.NotifyLocalChange;
            _scorebug.Changed -= _collab.NotifyLocalChange;
            _venue.Changed -= _collab.NotifyLocalChange;
            _venue.Store.Saved -= _collab.NotifyLocalChange;
            _session.StateChanged -= _collab.NotifyLocalChange;
            CameraRouting.Changed -= _collab.NotifyLocalChange;
            PreviewSync.Changed -= _collab.NotifyLocalChange;
            WindowSync.Changed -= _collab.NotifyLocalChange;
            _program.Changed -= _collab.NotifyLocalChange;
            ReviewAuditWiring.Attach(null);
            _collab.PeerFilesReceived -= PeerFilesReceived;
            _collab.FileResolver = null;
            _collab.Dispose();
        };
        _program = new ProgramSelection(_scorebug);
        _program.Changed += ProgramChanged;
        _program.Changed += _collab.NotifyLocalChange;
        CameraRouting.Changed += RefreshSwitcherLights;
        Closed += (_, _) => CameraRouting.Changed -= RefreshSwitcherLights;
        // A drag or resize in the Display Studio moves the artwork before it is saved. The preview
        // follows the box under the mouse instead of waiting for the mouse button to come up.
        _scorebug.LivePreview += PreviewLiveEdit;
        // The preview is the staging desk: it must show the values the operator is about to put on
        // air, including the Yards/Goal/PAT choice, while the monitor below stays on the published
        // copy. Reading the published engine here made the preview lag one Update Output behind.
        _preview = new ScorebugCanvasView(_scorebug, _engine, stateProvider: () => _engine.State, playback: _playback, layoutProvider: () => _program.Layout, displayId: _program.DisplayId, automation: _automation, liveValues: true);
        PreviewHost.Content = _preview;
        // The monitor reads the published engine and the published layout, so it is a real
        // reflection of the audience window rather than another staged preview.
        _audience = new AudiencePreview(_scorebug, _publishedEngine, _playback, _program.OutputDisplayId, _automation);
        AudienceHost.Content = _audience;
        PreviewSync.Changed += ApplySharedPreview;
        Closed += (_, _) => PreviewSync.Changed -= ApplySharedPreview;
        if (!string.IsNullOrWhiteSpace(PreviewSync.Shared.MainDisplayId) || PreviewSync.Shared.MainStaged.Count > 0)
            ApplySharedPreview();
        else
            PreviewSync.Update(() => PreviewSync.CaptureMain(_program));
        RefreshEndGameButton();
        SyncDisplayPicker();
        RefreshLayoutIndicators();
        ApplyOperatorRole();
        RemoteControlServer.ActionAllowed = action => OperatorCanScore(_preferences.OperatorRole) || !ScoreChanging(action);
        // The theme pass repaints every button when the window loads, which used to wipe the green
        // outline off the already-selected tab until another tab was clicked.
        Loaded += (_, _) =>
        {
            _collab.ApplySettings(_operations.State.Collaboration);
            ApplyTabVisuals();
            // The referee booth is only useful if the cameras were already rolling when the play
            // happened. Keep the replay buffers alive with the console, even when neither the booth
            // nor its browser page is open; its own timer picks up cameras added later.
            _booth.Activate();
            // The remote and the update check belong to a live window, not to the launch sequence.
            if (!waitForLaunch) { StartRemote(); StartHardware(); _leagueCloud?.Start(); if (CheckForUpdatesOnLoad) _ = CheckForUpdatesAsync(); }
        };

        _panel = new ControlPanelView(_engine, this);
        _panel.VenueAction = HandleVenueAction;
        _panel.MacroAction = RunMacroById;
        ControlHost.Content = _panel;
        _panel.SetHintVisibility(_preferences.ShowHeadingHints);

        RosterControl.Attach(_engine, PublishGameState, () => _liveScoreClock, SetLiveScoreClock);
        RosterControl.ApplyTheme(_preferences.Theme);
        RosterControl.SetHintVisibility(_preferences.ShowHeadingHints);
        // The show window and Control Room share this board, but the console owns it so the phone
        // remote and detached panels keep reading one cue list. compact turns it into the live-book
        // macro grid.
        _macroDock = new MacroDock(_engine, _session, _preferences.Theme, _panel.Execute, _scorebug, PublishGameState,
            () => _liveScoreClock, SetLiveScoreClock, () => OpenConditionals(AutomationScope.Macro), compact: true,
            venueControl: _venueControl);
        _macroDock.SetHintVisibility(_preferences.ShowHeadingHints);
        _macroDock.Status += message => StatusText.Text = message;
        _macroAutomation = new MacroAutomation(_scorebug, _engine, _session, _panel.Execute, PublishGameState,
            message =>
            {
                if (Dispatcher.CheckAccess()) StatusText.Text = message;
                else Dispatcher.BeginInvoke(new Action(() => StatusText.Text = message));
            });
        _switcherConsole = new SwitcherConsoleService(BuildSwitcherActions());
        _switcherConsole.StatusChanged += message =>
        {
            if (Dispatcher.CheckAccess()) StatusText.Text = message;
            else Dispatcher.BeginInvoke(() => StatusText.Text = message);
        };
        _switcherConsole.Start();
        ReplayControllerInput.Shared.UnhandledAction += OnReplayControllerUnhandled;
        RefreshSwitcherLights();
        Closed += (_, _) =>
        {
            try { _scorebug.SetLiveMix(null, 0); } catch { }
            ReplayControllerInput.Shared.UnhandledAction -= OnReplayControllerUnhandled;
            _macroAutomation?.Dispose();
            _macroAutomation = null;
            _switcherConsole?.Dispose();
            _switcherConsole = null;
            _switcherWindow = null;
        };
        MediaControl.Attach(_session);
        MediaControl.Nodes = _nodes;
        MediaControl.Catalog = _scorebug;
        MediaControl.OpenConditionals = () => OpenConditionals(AutomationScope.Media);
        MediaControl.ApplyTheme(_preferences.Theme);
        // The dock now lives in a full-width tab instead of a narrow rail, so its controls are the
        // same size as the console's.
        MediaControl.SetLargeMode(true);
        // The phone's Media and Roster tabs read and drive the same library and game as the desk.
        RemoteControlServer.MediaJson = MediaSnapshotJson;
        RemoteControlServer.MediaAction = MediaAction;
        RemoteControlServer.RosterJson = RosterSnapshotJson;
        RemoteControlServer.RosterAction = RosterAction;
        RemoteControlServer.PenaltyAction = PenaltyAction;
        // The phone's run-of-show strip drives the same cue transport as the desktop tab.
        RemoteControlServer.CueState = _macroDock.CueJson;
        RemoteControlServer.CueAction = _macroDock.RemoteCue;
        RemoteControlServer.LockState = () => _operatorLocked;
        // The remote page runs the operator's own keybinds, and a password change while the remote
        // is serving restarts it at once instead of waiting for the next launch.
        RemoteControlServer.KeybindJson = () => Dispatcher.Invoke(RemoteKeybindJson);
        RemoteControlServer.RestartRequested = () => Dispatcher.BeginInvoke(new Action(StartRemote));
        RemoteControlServer.CameraWallState = mode => Dispatcher.Invoke(() =>
        {
            var json = _booth.StateJson(mode);
            if (!string.Equals(mode, "multiview", StringComparison.OrdinalIgnoreCase)) return json;
            // The browser gets the saved wall itself, not only its cameras: program layouts,
            // audience pictures, replay and blanks stay in the same order the operator built.
            try
            {
                var node = JsonNode.Parse(json)?.AsObject();
                if (node is null) return json;
                node["tiles"] = JsonSerializer.SerializeToNode(
                    MultiviewWindow.BrowserTiles(_preferences, _scorebug, _session, _program)
                        .Select(tile => new
                        {
                            kind = tile.Kind,
                            label = tile.Label,
                            name = tile.Name,
                            display = tile.DisplayId,
                            layout = tile.LayoutId,
                            camera = tile.CameraIndex,
                            text = tile.Text,
                            textColor = tile.TextColor,
                            textSize = tile.TextSize,
                            textBold = tile.TextBold,
                            textBackground = tile.TextBackground,
                            textFont = tile.TextFont,
                            textBottom = tile.TextBottom,
                            textTimecode = tile.TextTimecode,
                            textTimecodeFormat = tile.TextTimecodeFormat,
                            showTimecode = tile.ShowTimecode,
                            textReplayFill = tile.TextReplayFill,
                            fillColor = tile.FillColor,
                            fillImage = MultiviewWindow.FillImageDataUrl(tile.FillImage)
                        }),
                    new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                // The multiview border look travels with the wall state so the browser wall matches
                // the desktop: gap thickness, colour behind the tiles, and a local photo as a data URL.
                node["multiviewLabelFont"] = MultiviewWindow.NormalizeFontName(FontCatalog.FamilyName(_preferences.MultiviewLabelFont));
                node["multiviewLabelSize"] = MultiviewWindow.NormalizeLabelSize(_preferences.MultiviewLabelSize);
                node["multiviewLabelPosition"] = MultiviewWindow.NormalizeLabelPosition(_preferences.MultiviewLabelPosition);
                node["multiviewBorderThickness"] = MultiviewWindow.NormalizeBorderThickness(_preferences.MultiviewBorderThickness);
                node["multiviewBorderColor"] = MultiviewWindow.NormalizeBorderColor(_preferences.MultiviewBorderColor);
                node["multiviewBorderImage"] = MultiviewWindow.BorderPhotoDataUrl(_preferences.MultiviewBorderImagePath);
                // Replay fill moments travel to the browser wall so a text tile that follows a
                // Replay Switch fill can print the recorded timecode the fill has rewound to.
                node["replayFills"] = JsonSerializer.SerializeToNode(
                    Enumerable.Range(0, ReplaySwitchBus.FillCount).Select(fill => new
                    {
                        moment = ReplaySwitchBus.Shared.MomentFor(fill)?.ToString("O"),
                        frameRate = ReplaySwitchBus.Shared.FrameRateFor(fill)
                    }),
                    new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                node["tilesVersion"] = _watchVersion;
                return node.ToJsonString();
            }
            catch { return json; }
        });
        RemoteControlServer.CameraWallFrame = (mode, camera, replay) => Dispatcher.Invoke(() => _booth.FrameJpeg(camera, replay));
        RemoteControlServer.CameraWallAction = (mode, form) => Dispatcher.Invoke(() => _booth.HandleAction(mode, form));
        _session.Status += message => StatusText.Text = message;
        ApplyHintVisibility();

        Refresh();
        _initializing = false;

        if (waitForLaunch)
        {
            // The main window is already up behind the launcher, with nothing to change yet.
            _savedStateJson = _engine.ExportJson();
            _savedDesignJson = DesignJson();
            SetWorkspaceEnabled(false);
            StatusText.Text = "WAITING · choose New Game or Open Game in the launch window";
            return;
        }

        // No recovery prompt: a "New Game" launch always starts clean, "Open Game" loads the chosen
        // file, and the window shows whatever the newest autosave holds only when no choice was made.
        if (mode == LaunchMode.New)
        {
            StartNewGame(string.IsNullOrWhiteSpace(_preferences.LastSport) ? "football" : _preferences.LastSport, announce: false);
            StatusText.Text = "NEW GAME · set the teams and you are live";
        }
        else if (mode == LaunchMode.Open && !string.IsNullOrWhiteSpace(gamePath))
        {
            LoadGame(gamePath);
        }
        else if (mode is null)
        {
            AutosaveStore.ImportLegacy();
            var newest = AutosaveStore.List().FirstOrDefault();
            if (newest is not null && LoadGame(newest.Path))
                StatusText.Text = $"AUTOSAVE RESTORED · {newest.WhenLabel} (New Game starts fresh)";
        }

        _savedStateJson ??= _engine.ExportJson();
        _savedDesignJson ??= DesignJson();
        _gameStarted = true;

        // Panels are opened deliberately with New Panel; starting a game never spawns a second window.
    }

    /// <summary>
    /// Applies the choice made in the launch box to the window that is already open behind it.
    /// </summary>
    public void StartFromLauncher(LaunchMode mode, string? path, string? sportId = null, string? gameName = null, string? templateId = null)
    {
        if (mode == LaunchMode.Open && !string.IsNullOrWhiteSpace(path) && LoadGame(path))
            StatusText.Text = $"GAME OPENED · {Path.GetFileNameWithoutExtension(path)}";
        else
        {
            StartNewGame(sportId ?? (string.IsNullOrWhiteSpace(_preferences.LastSport) ? "football" : _preferences.LastSport), announce: false, gameName: gameName, templateId: templateId);
            StatusText.Text = "NEW GAME · set the teams and you are live";
        }
        _savedStateJson = _engine.ExportJson();
        _savedDesignJson = DesignJson();
        _gameStarted = true;
        SetWorkspaceEnabled(true);
        App.ActivateQuiet(this);
        StartRemote();
        StartHardware();
        _leagueCloud?.Start();
        if (CheckForUpdatesOnLoad) _ = CheckForUpdatesAsync();
    }

    /// <summary>Locks or unlocks everything inside the window while the launch box is up.</summary>
    void SetWorkspaceEnabled(bool enabled)
    {
        _workspaceEnabled = enabled;
        Root.IsEnabled = enabled && !_operatorLocked;
        if (LockButton is not null) LockButton.IsEnabled = enabled && !_operatorLocked;
        // A locked window reads as dimmed, so nobody tries to type into a game that is not there.
        Root.Opacity = _operatorLocked ? 0.35 : enabled ? 1 : 0.55;
    }

    /// <summary>Locks the desk after asking for the password, so a passer-by cannot lock it by accident.</summary>
    void Lock_Click(object sender, RoutedEventArgs e)
    {
        if (_operatorLocked) return;
        if (string.IsNullOrWhiteSpace(_preferences.OperatorLockPasswordHash))
        {
            var created = OperatorLockWindow.Create(this, _preferences.Theme);
            if (created is null) return;
            _preferences.OperatorLockPasswordHash = OperatorLock.Hash(created);
            PreferencesStore.Save(_preferences);
            SetOperatorLocked(true);
            return;
        }
        if (!OperatorLockWindow.Confirm(this, _preferences.Theme, _preferences.OperatorLockPasswordHash,
                "LOCK SCOREPLUS", "Enter the operator lock password to lock the console, media, rosters and remote.")) return;
        SetOperatorLocked(true);
    }

    void Unlock_Click(object sender, RoutedEventArgs e)
    {
        if (!OperatorLock.Matches(UnlockPasswordInput.Password, _preferences.OperatorLockPasswordHash))
        {
            UnlockError.Text = "That password does not match the operator lock.";
            UnlockPasswordInput.SelectAll();
            UnlockPasswordInput.Focus();
            return;
        }
        SetOperatorLocked(false);
    }

    void UnlockPassword_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Unlock_Click(sender, e);
    }

    /// <summary>Disables the operator surface, and every detached control panel, behind the lock.</summary>
    void SetOperatorLocked(bool locked)
    {
        _operatorLocked = locked;
        Root.IsEnabled = _workspaceEnabled && !locked;
        LockButton.IsEnabled = _workspaceEnabled && !locked;
        Root.Opacity = locked ? 0.35 : _workspaceEnabled ? 1 : 0.55;
        LockOverlay.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
        LockButton.Content = locked ? "🔓" : "🔒";
        foreach (var panel in _controlPanels) panel.IsEnabled = !locked;
        if (locked)
        {
            UnlockPasswordInput.Clear();
            UnlockError.Text = string.Empty;
            Dispatcher.BeginInvoke(new Action(() => UnlockPasswordInput.Focus()));
        }
        else
        {
            UnlockPasswordInput.Clear();
            UnlockError.Text = string.Empty;
            _panel.Refresh();
        }
    }

    /// <summary>The live game, exposed so the operator surface (and the checks) can drive it.</summary>
    public GameEngine Engine => _engine;

    /// <summary>The copy currently on air (preview and audience output).</summary>
    public GameState PublishedState => _publishedEngine.State;

    /// <summary>The console embedded in this window, exposed for the checks.</summary>
    public ControlPanelView Panel => _panel;

    /// <summary>The monitor that mirrors what the audience is watching, exposed for the checks.</summary>
    public AudiencePreview? AudienceMonitor => _audience;

    /// <summary>The scorebug layouts and design, exposed so the checks can drive the layout arrows.</summary>
    public ScorebugCatalog Scorebug => _scorebug;

    /// <summary>The Stage 8 document, exposed so the checks can sign an operator in and read the trail.</summary>
    public OperationsStore Operations => _operations;

    // ---------- IControlPanelHost ----------
    public bool LiveScoreClock
    {
        get => _liveScoreClock;
        set => SetLiveScoreClock(value);
    }

    public bool HasStagedChanges => HasStagedGameState() || _program.HasStagedChanges;

    /// <summary>The layout the preview is showing: the one that Update Output will publish.</summary>
    public string LayoutLabel => _program.Label;

    public void OpenNewPanel() => OpenControlPanel();

    // The phone can preview any display and move that display's staged layout without taking the
    // desktop preview away from whatever the operator is working on.
    public IReadOnlyList<RemoteDisplayInfo> RemoteDisplays =>
        _scorebug.Displays.Select(display => new RemoteDisplayInfo(display.Id, display.Name)).ToArray();

    public string RemoteDisplayId => _program.DisplayId;

    public string RemoteLayoutLabel(string displayId) => _program.LabelFor(displayId);

    public void RemoteSelectDisplay(string displayId)
    {
        if (string.IsNullOrWhiteSpace(displayId)) return;
        _program.SelectDisplay(displayId);
        RebuildPreview();
        SyncDisplayPicker();
        RefreshLayoutIndicators();
        _panel.Refresh();
        foreach (var panel in _controlPanels.Where(p => p.IsVisible)) panel.Panel.Refresh();
    }

    public void RemoteShiftLayout(string displayId, int delta)
    {
        var target = string.IsNullOrWhiteSpace(displayId) ? _program.DisplayId : displayId;
        _program.ShiftFor(target, delta);
        RebuildPreview();
        RefreshLayoutIndicators();
        var display = _scorebug.FindDisplay(target);
        StatusText.Text = $"REMOTE LAYOUT · {display?.Name ?? "Display"} · {_program.LabelFor(target)} · preview only";
        _panel.Refresh();
        foreach (var panel in _controlPanels.Where(p => p.IsVisible)) panel.Panel.Refresh();
    }

    /// <summary>
    /// Sends the game data (score, clocks, down, stats) to the audience copies. It deliberately
    /// touches no layout, so a detached panel can publish its own display right after it.
    /// </summary>
    /// <summary>The library as the phone's Media tab lists it.</summary>
    string MediaSnapshotJson()
    {
        // Every independent source can be live at once — clips, cameras and microphones — so the
        // phone lists them all. A paused clip is reported as paused, not as live; speakers are a
        // separate on-air row because a speaker bus is a route, not a playing clip.
        var live = new List<string>();
        var paused = new List<string>();
        void Add(List<string> list, string? label)
        {
            if (!string.IsNullOrWhiteSpace(label) && !live.Contains(label) && !paused.Contains(label)) list.Add(label);
        }
        if (_session.IsCurrentPlaying) Add(live, _session.Current?.Label);
        else Add(paused, _session.Current?.Label);
        if (_session.IsBackgroundPlaying) Add(live, _session.BackgroundAudio?.Label);
        else Add(paused, _session.BackgroundAudio?.Label);
        if (_session.Playback.IsPlaying)
            foreach (var file in _session.Playback.ActiveFiles) Add(live, file.Label);
        else
            foreach (var file in _session.Playback.ActiveFiles) Add(paused, file.Label);
        foreach (var camera in _session.LiveCameras)
            if (!Same(_session.Current, camera)) Add(live, camera.Label);
        foreach (var microphone in _session.LiveMicrophones)
            if (!Same(_session.Current, microphone)) Add(live, microphone.Label);
        var speakers = _session.LiveSpeakers.Select(speaker => speaker.Label).ToList();
        static bool Same(MediaEntry? left, MediaEntry right) =>
            left is not null && string.Equals(left.Path, right.Path, StringComparison.OrdinalIgnoreCase);
        return JsonSerializer.Serialize(new
        {
            current = string.Join(" + ", live.Count > 0 ? live : paused),
            live,
            paused,
            speakers,
            clips = _session.Library.Select(entry => new
            {
                id = entry.Path,
                label = entry.Label,
                kind = entry.KindLabel,
                onAir = _session.IsOnAir(entry)
            }).ToList()
        });
    }

    /// <summary>The three media buttons a phone can reach: on air, play/pause, and back off air.</summary>
    bool MediaAction(string action, string id)
    {
        var entry = _session.Library.FirstOrDefault(item => string.Equals(item.Path, id, StringComparison.OrdinalIgnoreCase));
        switch (action)
        {
            case "toggle": _session.TogglePlayPause(); return true;
            case "play" when entry is not null: _session.Play(entry); return true;
            case "onair" when entry is not null: _session.ToggleOnAir(entry); return true;
            default: return false;
        }
    }

    /// <summary>Both rosters, their players and the library, as the phone's Roster tab lists them.</summary>
    string RosterSnapshotJson()
    {
        var s = _engine.State;
        object Side(bool home)
        {
            var rosterId = home ? s.HomeRosterId : s.AwayRosterId;
            var roster = RosterStore.Book.Find(rosterId);
            var selected = (home ? s.HomePlayer : s.AwayPlayer)?.PlayerId;
            return new
            {
                name = home ? s.HomeTeam : s.AwayTeam,
                rosterId,
                rosterName = roster?.Name ?? string.Empty,
                players = (roster?.Players ?? []).Select(player => new
                {
                    id = player.Id,
                    name = player.Name,
                    number = player.Number,
                    position = player.Position,
                    group = player.Group,
                    stats = player.Stats.Select(stat => new { name = stat.Name, value = stat.Value, display = stat.Display }).ToList(),
                    selected = string.Equals(player.Id, selected, StringComparison.OrdinalIgnoreCase)
                }).ToList()
            };
        }
        return JsonSerializer.Serialize(new
        {
            home = Side(true),
            away = Side(false),
            rosters = RosterStore.All().Select(roster => new { id = roster.Id, name = roster.Name }).ToList()
        });
    }

    /// <summary>Assigns a roster or puts one player on the graphic, from the phone.</summary>
    bool RosterAction(string action, string side, string id, string stat, string value)
    {
        var home = !string.Equals(side, "away", StringComparison.OrdinalIgnoreCase);
        switch (action)
        {
            case "roster": _engine.AssignRoster(home, string.IsNullOrWhiteSpace(id) ? null : id); return true;
            case "player":
                // No player id is the phone's off-air button: nobody on the graphic for that side.
                if (string.IsNullOrWhiteSpace(id)) _engine.ClearSelectedPlayer(home);
                else _engine.SelectPlayer(home, id);
                return true;
            case "clear": _engine.ClearSelectedPlayer(home); return true;
            case "stat":
            {
                if (string.IsNullOrWhiteSpace(stat) || !int.TryParse(value, out var number)) return false;
                var roster = RosterStore.Book.Find(home ? _engine.State.HomeRosterId : _engine.State.AwayRosterId);
                var player = roster?.Find(id);
                if (player is null) return false;
                player.SetStat(stat, number);
                RosterStore.Save();
                _engine.RecordEvent("Roster", $"{(home ? "Home" : "Visitors")} · {player.Record} · {stat} = {number} · remote");
                // The graphic prints a snapshot of the selected player, so an edit to the player on
                // air has to be re-resolved or the phone would change the number backstage only.
                // With automatic stat updates off it waits for Update Output, like the desk.
                _engine.ReloadSelectedPlayer(home, publish: _engine.PlayerStatsLive);
                return true;
            }
            default: return false;
        }
    }

    /// <summary>
    /// The phone's flag card. Choosing the type or the side leaves the flag exactly as it is, so a
    /// penalty can be corrected on air without the mark flickering off between two taps.
    /// </summary>
    bool PenaltyAction(string action, string type, string side)
    {
        var home = !string.Equals(side, "away", StringComparison.OrdinalIgnoreCase);
        var chosen = string.IsNullOrWhiteSpace(type) ? _engine.State.PenaltyType : type;
        switch (action)
        {
            case "flag": _engine.SetPenalty(!_engine.State.PenaltyActive, chosen, home); return true;
            case "clear": _engine.SetPenalty(false, chosen, home); return true;
            case "type":
            case "team": _engine.SetPenalty(_engine.State.PenaltyActive, chosen, home); return true;
            default: return false;
        }
    }

    public void PublishGameState()
    {
        // A quick-media item staged by its button goes on air with Update Output, like a layout.
        _session.PublishQuickMedia();
        // A staged player stat is part of what Update Output publishes.
        _engine.PublishStagedPlayers();
        // Update Output is the explicit release for a macro that held its live values back.
        _engine.ClearMacroOutputHold();
        // Remember the down going to air, so Last Down can put back the one before it.
        _engine.MarkPublished();
        _publishedEngine.LoadFromState(_engine.CloneState());
        _preview?.Refresh();
        // The monitor listens to the published engine itself, so the copy above already repaints it.
        foreach (var output in _outputs) output.Publish();
        // A no-node show does no network work. With nodes, Update Output is the one GO that
        // sequence-stamps the state for every player and sync group.
        _nodes.Broadcast();
    }

    void NodesChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(NodesChanged); return; }
        _lastHealthSecond = -1;
        UpdateShowHealth();
    }

    /// <summary>
    /// Runs a conditional's show-level action: a saved macro from the board, or a library item on
    /// or off air. Element artwork is applied by the runtime itself, so it never reaches here.
    /// </summary>
    void RunAutomationCommand(AutomationAction action)
    {
        var runner = new MacroRunner(_engine, _session, _panel.Execute, _scorebug, PublishGameState);
        switch (action.Kind)
        {
            case AutomationActionKind.RunMacro:
                var macro = _engine.State.Macros.FirstOrDefault(item =>
                    string.Equals(item.Id, action.Value, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(item.Label, action.Value, StringComparison.OrdinalIgnoreCase));
                if (macro is not null) _ = runner.RunAsync(macro.Copy());
                break;
            case AutomationActionKind.MediaOnAir:
                runner.RunMediaStep(action.Value, onAir: true);
                break;
            case AutomationActionKind.MediaOffAir:
                runner.RunMediaStep(action.Value, onAir: false);
                break;
            case AutomationActionKind.PlayMedia:
                runner.RunConditionalMedia(action.Value, action.MediaTag, action.MediaStartSeconds,
                    action.MediaChromaColor, action.MediaChromaTolerance);
                break;
            case AutomationActionKind.ClockMessage:
                _engine.SetClockMessage(AutomationRules.ParseClockMessage(action.Value));
                PublishGameState();
                break;
        }
    }

    /// <summary>
    /// Opens this display's rule editor from the macro board or the media rail, so a conditional
    /// that runs a macro or puts a clip, camera or screen on air can be written without going into
    /// the studio first.
    /// </summary>
    void OpenConditionals(AutomationScope scope)
    {
        var window = new AutomationWindow(_scorebug, _engine, _preferences.Theme,
            _scorebug.ActiveDisplay.Id, _automation, _engine, scope: scope) { Owner = this };
        ThemeManager.Apply(window, _preferences.Theme);
        window.ShowDialog();
    }

    public void PublishOutput()
    {
        // The chosen layouts go on air with the game data: the preview and output still read
        // different copies, so the switch only happens here.
        PublishGameState();
        _program.PublishStaged();
        RefreshLayoutIndicators();
        // Name the display that actually received it: the output picker can differ from the preview.
        var sent = _program.OutputDisplay.Name.ToUpperInvariant();
        StatusText.Text = $"OUTPUT UPDATED · {sent} · {_program.LabelFor(_program.OutputDisplayId).ToUpperInvariant()} · {DateTime.Now:HH:mm:ss}";
        _panel.Refresh();
        foreach (var panel in _controlPanels.Where(p => p.IsVisible)) panel.Panel.Refresh();
    }

    /// <summary>Moves the previewed layout; nothing goes on air until Update Output is pressed.</summary>
    public void ShiftLayout(int delta)
    {
        _program.Shift(delta);
        RebuildPreview();
        RefreshLayoutIndicators();
        StatusText.Text = _program.HasStagedChanges
            ? _program.OutputFollowsPreview
                ? $"LAYOUT · {LayoutLabel} · preview only — press Update Output"
                : $"LAYOUT · {LayoutLabel} · staged for preview {_program.Display.Name} · OUTPUT stays on {_program.OutputDisplay.Name}"
            : $"LAYOUT · {LayoutLabel} · ON AIR";
        _panel.Refresh();
        foreach (var panel in _controlPanels.Where(p => p.IsVisible)) panel.Panel.Refresh();
    }

    /// <summary>
    /// Redraws the program preview with the display it is showing now. The view is built once, so
    /// its display id has to follow the preview picker; otherwise it kept painting the startup
    /// display's master layers and layout-data scope after the operator switched displays.
    /// </summary>
    void RebuildPreview()
    {
        if (_preview is null) return;
        _preview.SetDisplay(_program.DisplayId);
        _preview.Rebuild();
    }

    void ProgramChanged()
    {
        RefreshSwitcherLights();
        SyncDisplayPicker();
        // A deleted output display falls back to the preview, so the monitor follows it there.
        _audience?.SelectDisplay(_program.OutputDisplayId);
        RefreshLayoutIndicators();
        // Arm the hand-over video while the operator is still looking at the preview. If they wait
        // a beat before Update Output, the first frame is decoded and the cut does not start with a
        // three-second black gap. The preview is armed before its own rebuild so its swap can
        // consume the prepared player too.
        PrepareTransitionForStagedLayout();
        RebuildPreview();
        if (!PreviewSync.Updating && _preview is not null)
            PreviewSync.Update(() => PreviewSync.CaptureMain(_program));
    }

    /// <summary>Applies the shared preview selection to this window without echoing it back out.</summary>
    void ApplySharedPreview()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(ApplySharedPreview); return; }
        if (PreviewSync.LastChange == PreviewChange.Live) return;
        if (_program is null) return;
        var shared = PreviewSync.Shared.Copy();
        if (shared.MainDisplayId.Length == 0 && shared.MainOutputDisplayId.Length == 0 && shared.MainStaged.Count == 0) return;
        var beforeDisplay = _program.DisplayId;
        var beforeOutput = _program.OutputDisplayId;
        var beforeStaged = _program.ExportStagedLayouts();
        _program.ApplyPreviewState(shared.MainDisplayId, shared.MainOutputDisplayId, shared.MainStaged);
        var afterStaged = _program.ExportStagedLayouts();
        var changed = !string.Equals(beforeDisplay, _program.DisplayId, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(beforeOutput, _program.OutputDisplayId, StringComparison.OrdinalIgnoreCase)
            || beforeStaged.Count != afterStaged.Count
            || beforeStaged.Any(pair => !afterStaged.TryGetValue(pair.Key, out var value)
                || !string.Equals(value, pair.Value, StringComparison.OrdinalIgnoreCase));
        SyncDisplayPicker();
        if (!changed) return;
        _audience?.SelectDisplay(_program.OutputDisplayId);
        RefreshLayoutIndicators();
        PrepareTransitionForStagedLayout();
        RebuildPreview();
        _audience?.Refresh();
        _panel?.Refresh();
    }

    void PrepareTransitionForStagedLayout()
    {
        _preview?.PrepareTransition(_program.Layout);
        // A link stages more than the previewed display. Arm every visible output for the layout
        // it will actually publish, so a linked screen gets the same preloaded hand-over.
        foreach (var output in _outputs.Where(output => output.IsVisible))
            if (_program.LayoutFor(output.DisplayId) is { } layout)
                output.PrepareTransition(layout);
    }

    /// <summary>Fills the display picker without treating the sync as the operator's choice.</summary>
    void SyncDisplayPicker()
    {
        _displaySync = true;
        try
        {
            var names = _scorebug.Displays.Select((display, index) => $"{index + 1} · {display.Name}").ToArray();
            if (DisplaySelector.ItemsSource is not IEnumerable<string> existing || !existing.SequenceEqual(names))
                DisplaySelector.ItemsSource = names;
            var index = _scorebug.Displays.FindIndex(display => string.Equals(display.Id, _program.DisplayId, StringComparison.OrdinalIgnoreCase));
            if (index >= 0 && DisplaySelector.SelectedIndex != index) DisplaySelector.SelectedIndex = index;
        }
        finally { _displaySync = false; }
    }

    void Display_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_displaySync || DisplaySelector.SelectedIndex < 0 || DisplaySelector.SelectedIndex >= _scorebug.Displays.Count) return;
        _program.SelectDisplay(_scorebug.Displays[DisplaySelector.SelectedIndex].Id);
        RebuildPreview();
        SyncDisplayPicker();
        RefreshLayoutIndicators();
        StatusText.Text = _program.OutputFollowsPreview
            ? $"PREVIEW · {_program.Display.Name} · {LayoutLabel}"
            : $"PREVIEW · {_program.Display.Name} · OUTPUT {_program.OutputDisplay.Name} · {_program.LabelFor(_program.OutputDisplayId)}";
    }

    void RefreshLayoutIndicators()
    {
        PreviewLayoutLabel.Text = LayoutLabel;
        var count = _program.Display.Layouts.Count;
        LayoutPrevButton.IsEnabled = LayoutNextButton.IsEnabled = count > 1;
    }

    // ---------- tabs ----------

    /// <summary>Switches the operator surface between the console and the media desk.</summary>
    public void ShowMediaTab(bool media) => ShowTab(media ? GameControlWindow.ConsoleTab.Media : GameControlWindow.ConsoleTab.Control);

    void ControlTab_Click(object sender, RoutedEventArgs e) => ShowTab(GameControlWindow.ConsoleTab.Control);

    void MediaTab_Click(object sender, RoutedEventArgs e) => ShowTab(GameControlWindow.ConsoleTab.Media);

    void RosterTab_Click(object sender, RoutedEventArgs e) => ShowTab(GameControlWindow.ConsoleTab.Rosters);

    void DataTab_Click(object sender, RoutedEventArgs e) => ShowTab(GameControlWindow.ConsoleTab.Data);

    /// <summary>Switches the operator surface between the console, media, roster and data.</summary>
    void ShowTab(GameControlWindow.ConsoleTab tab)
    {
        // SHOW is the live-book window; the console does not host a second board.
        if (tab == GameControlWindow.ConsoleTab.Macros)
        {
            OpenShowWindow();
            return;
        }
        _tab = tab;
        ControlHost.Visibility = tab == GameControlWindow.ConsoleTab.Control ? Visibility.Visible : Visibility.Collapsed;
        MediaControl.Visibility = tab == GameControlWindow.ConsoleTab.Media ? Visibility.Visible : Visibility.Collapsed;
        RosterControl.Visibility = tab == GameControlWindow.ConsoleTab.Rosters ? Visibility.Visible : Visibility.Collapsed;
        DataHost.Visibility = tab == GameControlWindow.ConsoleTab.Data ? Visibility.Visible : Visibility.Collapsed;
        ApplyTabVisuals();
        if (tab == GameControlWindow.ConsoleTab.Media) MediaControl.RefreshView();
        if (tab == GameControlWindow.ConsoleTab.Rosters) RosterControl.RefreshView();
        if (tab == GameControlWindow.ConsoleTab.Data) _dataDock.RefreshView();
    }

    /// <summary>
    /// Paints the active tab. Split out because the theme pass repaints every button when the
    /// window loads, which silently erased the green outline on the tab that was already selected.
    /// </summary>
    void ApplyTabVisuals()
    {
        // Active-tab colors follow the operator's accent from Preferences and the active theme.
        var light = ThemeManager.Resolve(_preferences.Theme) == "Light";
        var accent = UiPalette.Accent(_preferences);
        var on = light
            ? UiPalette.Frozen(UiPalette.Mix(accent, Colors.White, 0.78))
            : UiPalette.Frozen(UiPalette.Soft(accent));
        var off = (Brush)new BrushConverter().ConvertFromString(light ? "#F3F5F8" : "#141A23")!;
        var onBorder = UiPalette.Frozen(accent);
        var offBorder = (Brush)new BrushConverter().ConvertFromString(light ? "#C9D2DC" : "#28323F")!;
        var muted = (Brush)new BrushConverter().ConvertFromString(light ? "#586576" : "#93A0B2")!;
        var onText = (Brush)new BrushConverter().ConvertFromString(light ? "#18202B" : "#F4F7FB")!;
        Button[] tabs = [ControlTab, MediaTab, RosterTab, DataTab];
        var active = _tab switch
        {
            GameControlWindow.ConsoleTab.Control => 0,
            GameControlWindow.ConsoleTab.Media => 1,
            GameControlWindow.ConsoleTab.Rosters => 2,
            GameControlWindow.ConsoleTab.Data => 3,
            _ => -1
        };
        for (var i = 0; i < tabs.Length; i++)
        {
            tabs[i].Background = i == active ? on : off;
            tabs[i].BorderBrush = i == active ? onBorder : offBorder;
            tabs[i].Foreground = i == active ? onText : muted;
        }
    }

    void LayoutPrev_Click(object sender, RoutedEventArgs e) => ShiftLayout(-1);

    void LayoutNext_Click(object sender, RoutedEventArgs e) => ShiftLayout(1);

    // ---------- window chrome ----------
    void Refresh()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(Refresh); return; }
        RefreshEndGameButton();
        var s = _engine.State;
        if (SportSelector.SelectedValue is not string selectedId || selectedId != s.SportId)
        {
            _sportSync = true;
            try { SportSelector.SelectedValue = s.SportId; }
            finally { _sportSync = false; }
        }
        // Follow a new or loaded game without overwriting a name the operator is currently typing.
        if (GameNameBox is not null && !GameNameBox.IsKeyboardFocusWithin && GameNameBox.Text != s.GameName)
        {
            _gameNameSync = true;
            try { GameNameBox.Text = s.GameName; }
            finally { _gameNameSync = false; }
        }
        _eventCount = s.Events.Count;
    }

    void RefreshSports() => SportSelector.ItemsSource = _engine.Sports.All;

    /// <summary>
    /// Builds the rail's peak meter once: a column of segments whose fills the tick only repaints.
    /// Green up to a healthy level, amber near the top, red at full scale.
    /// </summary>
    void BuildSoundMeter()
    {
        var unlit = new SolidColorBrush(Color.FromRgb(0x1B, 0x24, 0x30));
        unlit.Freeze();
        for (var index = 0; index < _meterBars.Length; index++)
        {
            var fraction = (index + 1) / (double)_meterBars.Length;
            var color = fraction > 0.92 ? Color.FromRgb(0xFF, 0x6B, 0x6B)
                : fraction > 0.78 ? Color.FromRgb(0xE8, 0xB2, 0x3A)
                : Color.FromRgb(0x38, 0xD7, 0xA3);
            var bar = new Border
            {
                Background = unlit,
                CornerRadius = new CornerRadius(1),
                Margin = new Thickness(1, 0, 1, 0),
                ToolTip = fraction > 0.92 ? "Full scale — the output is clipping" : null
            };
            bar.Tag = color;
            ThemeManager.SetSkipTheme(bar, true);
            _meterBars[index] = bar;
            SoundMeterSegments.Children.Add(bar);
        }
    }

    /// <summary>
    /// Repaints the rail's peak meter from the sound the machine is actually putting out.
    /// </summary>
    void UpdateSoundMeter()
    {
        if (_meterBars[0] is null) return;
        var level = SoundLevelMeter.Read();
        // A square-root scale so quiet speech still moves the bar, the way a real meter does.
        var lit = (int)Math.Round(Math.Sqrt(level) * _meterBars.Length);
        if (lit != _meterLit)
        {
            _meterLit = lit;
            var unlit = (Brush)new BrushConverter().ConvertFromString("#1B2430")!;
            for (var index = 0; index < _meterBars.Length; index++)
                _meterBars[index].Background = index < lit ? new SolidColorBrush((Color)_meterBars[index].Tag) : unlit;
        }
        // The reading beside the bar, in decibels, so the level is a number and not only a shape.
        SoundLevelText.Text = SoundLevelMeter.Suppressed
            ? "off"
            : level <= 0
                ? (SoundLevelMeter.Available ? "−∞ dB" : "no out")
                : $"{SoundLevelMeter.Decibels(level):0} dB";
    }

    void ApplyHintVisibility()
    {
        var visibility = _preferences.ShowHeadingHints ? Visibility.Visible : Visibility.Collapsed;
        SportHint.Visibility = PreviewAudienceHint.Visibility = visibility;
        MediaControl.SetHintVisibility(_preferences.ShowHeadingHints);
        RosterControl.SetHintVisibility(_preferences.ShowHeadingHints);
        _macroDock?.SetHintVisibility(_preferences.ShowHeadingHints);
        _log?.SetHintVisibility(_preferences.ShowHeadingHints);
    }

    long _lastHealthSecond = -1;

    /// <summary>Once a second, not on every beat: the health line is a summary, not an animation.</summary>
    void BeatShowHealth(TimeSpan elapsed)
    {
        var second = (long)elapsed.TotalSeconds;
        if (second == _lastHealthSecond) return;
        _lastHealthSecond = second;
        UpdateShowHealth();
    }

    /// <summary>Publishes the spine's own counters: events seen and rules matching right now.</summary>
    void UpdateShowHealth()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(UpdateShowHealth); return; }
        var events = ShowBus.Shared.Count;
        var live = _automation.ActiveRuleCount;
        var fabric = _nodes.IsLocalMode ? "LOCAL" : $"{_nodes.OnlineCount}/{_nodes.Nodes.Count} NODES";
        ShowHealth.Text = $"SPINE · {events} event{(events == 1 ? "" : "s")} · {live} live · {fabric}";
        var rehearsal = _operations.State.Rehearsal;
        OpsText.Text = rehearsal.Enabled
            ? $"REHEARSAL · {rehearsal.Held.Count} held · no audience output"
            : FailoverRules.StateLabel(_operations.State.Cluster, _operations.State.Failover.MachineName,
                DateTimeOffset.Now, _operations.State.Failover.Enabled);
        ShowHealth.ToolTip =
            $"Show spine: {events} events this session, {live} automation rule{(live == 1 ? "" : "s")} matching now.\n" +
            (_nodes.IsLocalMode
                ? "Fabric: local mode. This PC renders every display."
                : $"Fabric: {_nodes.Summary}. Open Venue → Nodes for roles, sync groups and packages.") + "\n" +
            "Open the Event Log and choose Triggers for the rule list and its last state.";
    }

    void EventLog_Click(object sender, RoutedEventArgs e)
    {
        if (_log is { IsVisible: true }) { App.ActivateQuiet(_log); return; }
        _log = new EventLogWindow(_engine, _preferences.Theme, _preferences.ShowHeadingHints, _scorebug, _automation) { Owner = this };
        _log.Closed += (_, _) => _log = null;
        App.ShowQuiet(_log);
    }

    void ControlRoom_Click(object sender, RoutedEventArgs e) => OpenControlRoom();

    /// <summary>Opens the shared Stage 3 review library on a chosen tab: 0 Plays, 1 Cutups, 2 Reports.</summary>
    void OpenCutupsWindow(int tabIndex = 0)
    {
        if (_cutupsWindow is { IsVisible: true })
        {
            if (_cutupsWindow.WindowState == WindowState.Minimized) _cutupsWindow.WindowState = WindowState.Normal;
            _cutupsWindow.SelectTab(tabIndex);
            App.ActivateQuiet(_cutupsWindow);
            return;
        }
        var hub = ReviewHub.Current ?? ReviewHub.Attach(_engine, _session);
        HookReviewHub(hub);
        _cutupsWindow = new CutupsWindow(hub, _preferences.Theme) { Owner = this };
        _cutupsWindow.SelectTab(tabIndex);
        _cutupsWindow.Closed += (_, _) => _cutupsWindow = null;
        App.ShowQuiet(_cutupsWindow);
    }

    /// <summary>Logs the live play with one key, keeping the Replay Booth range when it is marked.</summary>
    void LogLivePlay()
    {
        try
        {
            var hub = ReviewHub.Current;
            if (hub is null) { StatusText.Text = "PLAY NOT LOGGED · the review log is not ready"; return; }
            var play = hub.LogCurrent();
            StatusText.Text = $"PLAY LOGGED · {play.Label} · {play.TitleLine} · open the Review Library to edit or cut it";
        }
        catch (Exception ex) { StatusText.Text = "PLAY NOT LOGGED · " + ex.Message; }
    }

    /// <summary>The compact live-book board, shared with the Show window and phone remote.</summary>
    public MacroDock? ShowBoard => _macroDock;

    /// <summary>Opens the production switcher console beside the other operator windows.</summary>
    void OpenSwitcherConsoleWindow()
    {
        if (_switcherConsole is null) return;
        if (_switcherWindow is { IsVisible: true })
        {
            if (_switcherWindow.WindowState == WindowState.Minimized) _switcherWindow.WindowState = WindowState.Normal;
            App.ActivateQuiet(_switcherWindow);
            return;
        }
        _switcherWindow = new SwitcherConsoleWindow(_switcherConsole, _switcherConsole.Actions, _preferences.Theme) { Owner = this };
        _switcherWindow.Closed += (_, _) => _switcherWindow = null;
        App.ShowQuiet(_switcherWindow);
    }

    /// <summary>Every console action ends here: cameras, layouts, transitions, macros and output.</summary>
    SwitcherConsoleActions BuildSwitcherActions() => new()
    {
        PreviewCamera = SwitcherPreviewCamera,
        TakeCamera = bypass => SwitcherTakeCamera(_switcherPreviewCamera, bypass || _switcherDirectMode),
        CutCamera = target =>
        {
            var entry = target.Trim().Length == 0 ? _switcherPreviewCamera ?? NextSwitcherCamera() : FindSwitcherCamera(target);
            if (entry is not null) SwitcherTakeCamera(entry, direct: true);
            else StatusText.Text = "SWITCHER · no camera found for '" + target + "'";
        },
        PreviewLayout = SwitcherPreviewLayout,
        SelectLayoutPreview = SwitcherPreviewLayout,
        TakeLayout = bypass => SwitcherPublishLayout(null, bypass || _switcherDirectMode),
        CutLayout = target =>
        {
            var index = target.Trim().Length == 0 ? (int?)null : FindSwitcherLayout(target);
            SwitcherPublishLayout(index, direct: true);
        },
        StepLayoutPreview = delta => ShiftLayout(delta == 0 ? 1 : delta),
        ReplayStepBack = SwitcherReplayStepBack,
        ReplayStepForward = SwitcherReplayStepForward,
        ReplayPlayPause = () => SwitcherPerformReplay(ReplayControllerAction.PlayPause),
        ReplayReturnToLive = () => SwitcherPerformReplay(ReplayControllerAction.ReturnToLive),
        ReplayFrameBack = () => SwitcherPerformReplay(ReplayControllerAction.FrameBack),
        ReplayFrameForward = () => SwitcherPerformReplay(ReplayControllerAction.FrameForward),
        ReplayFieldBack = () => SwitcherPerformReplay(ReplayControllerAction.FieldBack),
        ReplayFieldForward = () => SwitcherPerformReplay(ReplayControllerAction.FieldForward),
        ReplayMarkIn = () => SwitcherPerformReplay(ReplayControllerAction.MarkIn),
        ReplayMarkOut = () => SwitcherPerformReplay(ReplayControllerAction.MarkOut),
        ReplayPreviousMark = () => SwitcherPerformReplay(ReplayControllerAction.JumpPreviousMark),
        ReplayNextMark = () => SwitcherPerformReplay(ReplayControllerAction.JumpNextMark),
        ReplayTake = SwitcherReplayTake,
        ReplayClear = SwitcherReplayClear,
        ReplayJog = SwitcherReplayJog,
        ReplayPreviousCamera = () => SwitcherPerformReplay(ReplayControllerAction.PreviousCamera),
        ReplayNextCamera = () => SwitcherPerformReplay(ReplayControllerAction.NextCamera),
        SetReplayCamera = SwitcherSetReplayCamera,
        SetCameraSwitchCamera = SwitcherSetCameraSwitchCamera,
        SetLayoutState = SwitcherSetLayoutState,
        CrossfadeLayout = SwitcherCrossfadeLayout,
        SetTransition = SwitcherSetTransition,
        SetTransitionSeconds = seconds =>
        {
            _switcherTransitionSeconds = Math.Clamp(seconds, 0, 30);
            StatusText.Text = $"SWITCHER · transition {_switcherTransitionSeconds:0.##} s";
        },
        RunMacro = SwitcherRunMacro,
        PublishOutput = PublishOutput,
        ClearPreview = () =>
        {
            _switcherPreviewCamera = null;
            _playback?.SetPreview(null);
            StatusText.Text = "SWITCHER · preview cleared";
            RefreshSwitcherLights();
        },
        ReturnToLive = () =>
        {
            CameraRouting.Clear();
            _session.LeaveReplay();
            StatusText.Text = "SWITCHER · returned to the layout";
            RefreshSwitcherLights();
        },
        TogglePreviewMode = () =>
        {
            _switcherDirectMode = !_switcherDirectMode;
            StatusText.Text = _switcherDirectMode ? "SWITCHER · direct mode on: takes bypass preview" : "SWITCHER · preview mode on: stage then take";
        },
        Summary = SwitcherSummary,
        Cameras = () => _session.Library.Where(entry => entry.IsCamera)
            .OrderBy(entry => entry.CameraIndex)
            .Select((entry, index) => $"{index + 1} · {entry.Label} · CAM {entry.CameraIndex + 1}").ToArray(),
        Layouts = () =>
        {
            var display = _program.Display;
            return display.Layouts.Select((layout, index) => $"{index + 1} · {layout.Name}").ToArray();
        },
        Macros = () => _engine.State.Macros.Select((macro, index) => $"{index + 1} · {macro.Label}").ToArray(),
        LayoutStates = SwitcherLayoutStates,
        ReplayFills = SwitcherFillNames,
        CameraSwitchFills = SwitcherFillNames,
        Transitions = () => SwitcherTransitionNames(),
        TalkbackToggle = target => TalkbackWindow.ToggleLine(SwitcherTalkbackLine(target)),
        TalkbackStart = target => TalkbackWindow.StartLine(SwitcherTalkbackLine(target)),
        TalkbackStop = _ => TalkbackWindow.StopLine(),
        FireLightCue = SwitcherFireLightCue,
        LightingBlackout = () => _venueControl.BlackoutFixtures(),
        SetDeviceLevel = SwitcherSetDeviceLevel,
        VenueTakeover = SwitcherVenueTakeover,
        VenueReleaseTakeover = () => _venueControl.ReleaseTakeover(),
        FireMoment = SwitcherFireMoment,
        PlayPlaylist = SwitcherPlayPlaylist,
        StopPlaylist = () => _venue.StopPlaylist(),
        OpenWindow = SwitcherOpenWindow,
        OpenHardware = () => OpenHardwareWindow(_switcherWindow),
        PlayClip = SwitcherPlayClip,
        StopMedia = () => _session.Stop(),
        StreamStart = () =>
        {
            var message = SwitcherStreamStart();
            StatusText.Text = "SWITCHER · " + message;
        },
        StreamStop = () =>
        {
            var message = SwitcherStreamStop();
            StatusText.Text = "SWITCHER · " + message;
        },
        TalkbackLines = () => ["1 · Line 1", "2 · Line 2", "3 · Line 3"],
        Lights = () => _venueControl.State.LightingCues.Select((cue, index) => $"{index + 1} · {cue.Name}").ToArray(),
        Moments = () => _venueControl.State.Moments.Select((moment, index) => $"{index + 1} · {moment.Name}").ToArray(),
        Playlists = () => _venue.Store.State.Playlists.Select((playlist, index) => $"{index + 1} · {playlist.Name}").ToArray(),
        Devices = () => _venueControl.State.Devices.Select((device, index) => $"{index + 1} · {device.Name}").ToArray(),
        Clips = () => _session.Library.Where(entry => !entry.IsCamera).Select((entry, index) => $"{index + 1} · {entry.Label}").ToArray(),
        Windows = () => ["display-studio", "content-studio", "show", "live-switch", "live-clips", "live-channel", "replay-booth", "replay-switch", "camera-switch", "multiview", "talkback", "venue", "venue-control", "graphics-output", "animation-maker", "transition-maker", "switcher", "control-room"],
        KFrameSources = () => _switcherConsole?.KFrameSourceChoices() ?? new KFrameState().SourceChoices(),
        KFrameMacros = () => _switcherConsole?.KFrameMacroChoices() ?? new KFrameState().MacroChoices(),
        KFrameCommand = request => _switcherConsole?.ExecuteKFrame(request) ?? "K-Frame not attached",
        Status = message => StatusText.Text = "SWITCHER · " + message
    };

    static int SwitcherTalkbackLine(string? target)
    {
        var clean = (target ?? "").Trim();
        if (int.TryParse(clean, out var number)) return Math.Clamp(number - 1, 0, 2);
        if (clean.Contains("3", StringComparison.Ordinal)) return 2;
        if (clean.Contains("2", StringComparison.Ordinal)) return 1;
        return 0;
    }

    void SwitcherFireLightCue(string target)
    {
        var cues = _venueControl.State.LightingCues;
        var clean = (target ?? "").Trim();
        LightingCue? cue = null;
        if (int.TryParse(clean, out var number) && number >= 1 && number <= cues.Count) cue = cues[number - 1];
        cue ??= cues.FirstOrDefault(item => string.Equals(item.Id, clean, StringComparison.OrdinalIgnoreCase)
            || string.Equals(item.Name, clean, StringComparison.OrdinalIgnoreCase));
        cue ??= cues.FirstOrDefault(item => item.Name.Contains(clean, StringComparison.OrdinalIgnoreCase));
        if (cue is null) { StatusText.Text = $"SWITCHER · light cue '{target}' not found"; return; }
        if (!_venueControl.StartLighting(cue.Id)) StatusText.Text = $"SWITCHER · light cue '{cue.Name}' did not start";
        else StatusText.Text = $"SWITCHER · LIGHT · {cue.Name}";
    }

    void SwitcherSetDeviceLevel(string target, double value)
    {
        var devices = _venueControl.State.Devices;
        var clean = (target ?? "").Trim();
        VenueDevice? device = null;
        if (int.TryParse(clean, out var number) && number >= 1 && number <= devices.Count) device = devices[number - 1];
        device ??= devices.FirstOrDefault(item => string.Equals(item.Id, clean, StringComparison.OrdinalIgnoreCase)
            || string.Equals(item.Name, clean, StringComparison.OrdinalIgnoreCase));
        if (device is null) { StatusText.Text = $"SWITCHER · device '{target}' not found"; return; }
        _venueControl.SendDevice(device.Id, Math.Clamp(value, 0, 1));
        StatusText.Text = $"SWITCHER · DEVICE · {device.Name} · {Math.Clamp(value, 0, 1):0.##}";
    }

    void SwitcherVenueTakeover(string target)
    {
        var clean = (target ?? "").Trim();
        string? layoutId = null;
        if (clean.Length > 0)
        {
            var layout = _scorebug.FindLayout(clean)
                ?? _scorebug.Displays.SelectMany(display => display.Layouts)
                    .FirstOrDefault(item => item.Name.Contains(clean, StringComparison.OrdinalIgnoreCase));
            layoutId = layout?.Id;
        }
        _venueControl.Takeover(null, layoutId, clean.Length > 0 ? clean : null);
        StatusText.Text = "SWITCHER · VENUE TAKEOVER" + (clean.Length > 0 ? $" · {clean}" : "");
    }

    void SwitcherFireMoment(string target)
    {
        var moments = _venueControl.State.Moments;
        var clean = (target ?? "").Trim();
        VenueMoment? moment = null;
        if (int.TryParse(clean, out var number) && number >= 1 && number <= moments.Count) moment = moments[number - 1];
        if (moment is null && clean.Length > 0)
            moment = moments.FirstOrDefault(item => string.Equals(item.Id, clean, StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.Name, clean, StringComparison.OrdinalIgnoreCase))
                ?? moments.FirstOrDefault(item => item.Name.Contains(clean, StringComparison.OrdinalIgnoreCase));
        moment ??= moments.FirstOrDefault(item => item.Enabled);
        if (moment is null) { StatusText.Text = $"SWITCHER · moment '{target}' not found"; return; }
        if (!_venueControl.FireMoment(moment.Id)) StatusText.Text = $"SWITCHER · moment '{moment.Name}' did not fire";
        else StatusText.Text = $"SWITCHER · MOMENT · {moment.Name}";
    }

    void SwitcherPlayPlaylist(string target)
    {
        var playlists = _venue.Store.State.Playlists;
        var clean = (target ?? "").Trim();
        VenuePlaylist? playlist = null;
        if (int.TryParse(clean, out var number) && number >= 1 && number <= playlists.Count) playlist = playlists[number - 1];
        if (playlist is null && clean.Length > 0)
            playlist = playlists.FirstOrDefault(item => string.Equals(item.Id, clean, StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.Name, clean, StringComparison.OrdinalIgnoreCase))
                ?? playlists.FirstOrDefault(item => item.Name.Contains(clean, StringComparison.OrdinalIgnoreCase));
        playlist ??= playlists.FirstOrDefault(item => item.Enabled);
        if (playlist is null) { StatusText.Text = $"SWITCHER · playlist '{target}' not found"; return; }
        if (_venue.BeginPlaylist(playlist.Id, DateTimeOffset.Now, "switcher"))
            StatusText.Text = $"SWITCHER · PLAYLIST · {playlist.Name}";
        else StatusText.Text = $"SWITCHER · playlist '{playlist.Name}' did not start";
    }

    void SwitcherPlayClip(string target)
    {
        var entries = _session.Library.Where(entry => !entry.IsCamera).ToList();
        var clean = (target ?? "").Trim();
        MediaEntry? entry = null;
        if (int.TryParse(clean, out var number) && number >= 1 && number <= entries.Count) entry = entries[number - 1];
        entry ??= _session.Library.FirstOrDefault(item => string.Equals(item.Label, clean, StringComparison.OrdinalIgnoreCase)
            || string.Equals(item.Path, clean, StringComparison.OrdinalIgnoreCase)
            || item.Label.Contains(clean, StringComparison.OrdinalIgnoreCase));
        if (entry is null) { StatusText.Text = $"SWITCHER · clip '{target}' not found"; return; }
        _session.Play(entry);
        StatusText.Text = $"SWITCHER · CLIP · {entry.Label}";
    }

    /// <summary>The fill names both the replay and camera switch desks offer: A through L (twelve fills).</summary>
    static IReadOnlyList<string> SwitcherFillNames() =>
        new[] { "A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L" };

    /// <summary>The states of the layout currently staged in the main preview (Main first).</summary>
    IReadOnlyList<string> SwitcherLayoutStates()
    {
        var names = new List<string> { "Main" };
        var layouts = _program.Display.Layouts;
        var layout = layouts.Count == 0 ? null : layouts[Math.Clamp(_program.LayoutIndex, 0, layouts.Count - 1)];
        if (layout?.States is { } states) names.AddRange(states.Select(state => state.Name));
        return names;
    }

    /// <summary>Finds an open Replay Switch desk or opens one, so a physical button works from cold.</summary>
    ReplaySwitchWindow EnsureReplaySwitchDesk()
    {
        if (Application.Current?.Windows.OfType<ReplaySwitchWindow>().FirstOrDefault() is { } existing)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            return existing;
        }
        var window = new ReplaySwitchWindow(_session, _playback, _booth, _scorebug) { Owner = this };
        App.ShowQuiet(window);
        return window;
    }

    /// <summary>Finds an open Camera Switch desk or opens one, so a physical button works from cold.</summary>
    CameraSwitchWindow EnsureCameraSwitchDesk()
    {
        if (Application.Current?.Windows.OfType<CameraSwitchWindow>().FirstOrDefault() is { } existing)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            return existing;
        }
        var window = new CameraSwitchWindow(_session, _playback, _scorebug, _venue.Store) { Owner = this };
        App.ShowQuiet(window);
        return window;
    }

    /// <summary>Finds an open Replay Booth or opens one, so a physical replay control works from cold.</summary>
    ReplayBoothWindow EnsureReplayBoothWindow()
    {
        if (Application.Current?.Windows.OfType<ReplayBoothWindow>().FirstOrDefault() is { } existing)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            return existing;
        }
        var window = new ReplayBoothWindow(_booth, PreferencesStore.Load()) { Owner = this };
        App.ShowQuiet(window);
        return window;
    }

    /// <summary>Runs one replay transport or navigation command through the Replay Booth window.</summary>
    void SwitcherPerformReplay(ReplayControllerAction action, double value = 0)
    {
        try
        {
            var window = EnsureReplayBoothWindow();
            var handled = window.PerformReplayAction(action, value);
            StatusText.Text = handled
                ? $"SWITCHER · replay {action}"
                : "SWITCHER · that action belongs to the Replay Switch desk";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"SWITCHER · replay {action} failed: {ex.Message}";
        }
    }

    /// <summary>Moves the replay toward live by a step (default five seconds).</summary>
    void SwitcherReplayStepForward(double seconds)
    {
        var step = double.IsFinite(seconds) && seconds > 0 ? seconds : 5;
        SwitcherPerformReplay(ReplayControllerAction.StepForward, step);
    }

    /// <summary>A continuous jog/scrub axis: positive moves toward live, negative moves back.</summary>
    void SwitcherReplayJog(double amount)
    {
        if (!double.IsFinite(amount) || Math.Abs(amount) < 0.0005) return;
        try
        {
            var window = Application.Current?.Windows.OfType<ReplayBoothWindow>().FirstOrDefault();
            var desk = Application.Current?.Windows.OfType<ReplaySwitchWindow>().FirstOrDefault(candidate => candidate.IsActive);
            if (window is not null)
            {
                window.SeekRelative(amount);
            }
            else if (desk is not null)
            {
                desk.JogTarget(amount);
            }
            else
            {
                _booth.RefreshBuffer();
                if (_booth.HasReplay)
                    _booth.Seek(Math.Clamp(_booth.Back - amount, 0, Math.Max(0, _booth.Depth)));
            }
            StatusText.Text = $"SWITCHER · replay jog {(amount > 0 ? "forward" : "back")} {Math.Abs(amount):0.##} s";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"SWITCHER · replay jog failed: {ex.Message}";
        }
    }

    /// <summary>Routes a gamepad Take/Clear pressed while the Replay Booth is focused to Replay Switch.</summary>
    void OnReplayControllerUnhandled(ReplayControllerAction action, double value)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => OnReplayControllerUnhandled(action, value))); return; }
        switch (action)
        {
            case ReplayControllerAction.Take:
                SwitcherReplayTake();
                break;
            case ReplayControllerAction.Clear:
                SwitcherReplayClear();
                break;
        }
    }

    /// <summary>Takes the Replay Switch target fill. The desk is owned elsewhere, so public takes
    /// are called by name to stay compatible with older or newer Replay Switch builds.</summary>
    void SwitcherReplayTake()
    {
        try
        {
            var desk = EnsureReplaySwitchDesk();
            if (TryInvokeReplaySwitchDesk(desk, out var message, out var matched,
                    ["TakeTarget", "TakeCurrent", "TakeTargetFill", "Take"]))
            {
                StatusText.Text = string.IsNullOrWhiteSpace(message) ? "SWITCHER · REPLAY TAKE" : $"SWITCHER · {message}";
                return;
            }
            StatusText.Text = matched
                ? "SWITCHER · Replay Switch TAKE failed"
                : "SWITCHER · this Replay Switch build has no public TAKE command";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"SWITCHER · replay take failed: {ex.Message}";
        }
    }

    /// <summary>Clears the Replay Switch replay/fill and returns the programme to the layout.</summary>
    void SwitcherReplayClear()
    {
        try
        {
            var desk = EnsureReplaySwitchDesk();
            if (TryInvokeReplaySwitchDesk(desk, out var message, out var matched,
                    ["ClearTargetFill", "ClearFill", "ClearReplay"]))
            {
                StatusText.Text = string.IsNullOrWhiteSpace(message) ? "SWITCHER · REPLAY CLEAR" : $"SWITCHER · {message}";
                return;
            }
            // Older Replay Switch builds keep CLEAR private. Invoke that one known method as a
            // fallback, without touching any other private member.
            var clear = desk.GetType().GetMethod("ClearReplay", BindingFlags.Instance | BindingFlags.NonPublic);
            if (clear is not null && clear.GetParameters().Length == 0)
            {
                clear.Invoke(desk, null);
                StatusText.Text = "SWITCHER · REPLAY CLEAR";
                return;
            }
            StatusText.Text = matched
                ? "SWITCHER · Replay Switch CLEAR failed"
                : "SWITCHER · this Replay Switch build has no CLEAR command";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"SWITCHER · replay clear failed: {ex.Message}";
        }
    }

    static bool TryInvokeReplaySwitchDesk(ReplaySwitchWindow desk, out string message, out bool matched, string[] names)
    {
        message = "";
        matched = false;
        foreach (var name in names)
        {
            foreach (var method in desk.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!string.Equals(method.Name, name, StringComparison.Ordinal)) continue;
                var parameters = method.GetParameters();
                if (parameters.Length > 0 && parameters.Any(parameter => !parameter.IsOptional)) continue;
                matched = true;
                try
                {
                    var arguments = parameters.Length == 0
                        ? null
                        : parameters.Select(parameter => parameter.DefaultValue).ToArray();
                    var result = method.Invoke(desk, arguments);
                    message = result?.ToString() ?? "";
                    return true;
                }
                catch (Exception ex)
                {
                    message = (ex as TargetInvocationException)?.InnerException?.Message ?? ex.Message;
                    return false;
                }
            }
        }
        return false;
    }

    /// <summary>Moves the replay start further back by one step (default five seconds) each press.</summary>
    void SwitcherReplayStepBack(double seconds)
    {
        var step = double.IsFinite(seconds) && seconds > 0 ? seconds : 5;
        try
        {
            var desk = EnsureReplaySwitchDesk();
            var message = desk.StepReplayBack(step);
            StatusText.Text = string.IsNullOrWhiteSpace(message) ? $"SWITCHER · replay {step:0.#} s back" : $"SWITCHER · {message}";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"SWITCHER · replay step failed: {ex.Message}";
        }
    }

    /// <summary>Loads a camera into a Replay Switch fill (empty fill uses the desk's current fill).</summary>
    void SwitcherSetReplayCamera(string cameraTarget, string fillTarget)
    {
        var camera = (cameraTarget ?? "").Trim();
        if (camera.Length == 0)
        {
            StatusText.Text = "SWITCHER · Replay camera needs a camera target";
            return;
        }
        try
        {
            var desk = EnsureReplaySwitchDesk();
            var fill = (fillTarget ?? "").Trim();
            if (desk.AssignCamera(camera, fill))
                StatusText.Text = $"SWITCHER · REPLAY CAMERA · {camera}" + (fill.Length > 0 ? $" · FILL {fill.ToUpperInvariant()}" : "");
            else
                StatusText.Text = $"SWITCHER · replay camera '{camera}' not found";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"SWITCHER · replay camera failed: {ex.Message}";
        }
    }

    /// <summary>Loads a camera into a Camera Switch fill (empty fill uses the desk's current fill).</summary>
    void SwitcherSetCameraSwitchCamera(string cameraTarget, string fillTarget)
    {
        var camera = (cameraTarget ?? "").Trim();
        if (camera.Length == 0)
        {
            StatusText.Text = "SWITCHER · Camera Switch camera needs a camera target";
            return;
        }
        try
        {
            var desk = EnsureCameraSwitchDesk();
            var fill = (fillTarget ?? "").Trim();
            if (desk.AssignCamera(camera, fill))
                StatusText.Text = $"SWITCHER · CAMERA SWITCH · {camera}" + (fill.Length > 0 ? $" · FILL {fill.ToUpperInvariant()}" : "");
            else
                StatusText.Text = $"SWITCHER · camera switch camera '{camera}' not found";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"SWITCHER · camera switch failed: {ex.Message}";
        }
    }

    /// <summary>Takes a layout state to air. Target is the state; Target2 is an optional layout name/number.</summary>
    void SwitcherSetLayoutState(string stateTarget, string layoutTarget)
    {
        var display = _program.Display;
        var layouts = display.Layouts;
        if (layouts.Count == 0)
        {
            StatusText.Text = $"SWITCHER · {display.Name} has no layouts";
            return;
        }
        var index = string.IsNullOrWhiteSpace(layoutTarget) ? _program.LayoutIndex : FindSwitcherLayout(layoutTarget) ?? _program.LayoutIndex;
        var layout = layouts[Math.Clamp(index, 0, layouts.Count - 1)];
        var stateId = ResolveSwitcherLayoutState(layout, stateTarget);
        if (stateId is null)
        {
            StatusText.Text = $"SWITCHER · layout state '{stateTarget}' not found in {layout.Name}";
            return;
        }
        if (!_scorebug.ApplyLayoutState(layout.Id, stateId))
        {
            StatusText.Text = $"SWITCHER · layout state '{stateTarget}' could not be taken";
            return;
        }
        var stateName = string.Equals(stateId, ScorebugLayout.MainStateId, StringComparison.OrdinalIgnoreCase)
            ? "Main"
            : layout.States.FirstOrDefault(state => string.Equals(state.Id, stateId, StringComparison.OrdinalIgnoreCase))?.Name ?? stateId;
        RebuildPreview();
        RefreshLayoutIndicators();
        _panel?.Refresh();
        foreach (var panel in _controlPanels.Where(panel => panel.IsVisible)) panel.Panel.Refresh();
        StatusText.Text = $"SWITCHER · STATE · {display.Name} · {layout.Name} · {stateName}";
    }

    /// <summary>Resolves a state by Main, id, name, "1 · Name" or 1-based state number.</summary>
    static string? ResolveSwitcherLayoutState(ScorebugLayout layout, string? target)
    {
        var clean = (target ?? "").Trim();
        if (clean.Length == 0) return ScorebugLayout.MainStateId;
        var tail = clean;
        var separator = clean.LastIndexOf(" · ", StringComparison.Ordinal);
        if (separator >= 0) tail = clean[(separator + 3)..].Trim();
        if (string.Equals(clean, "main", StringComparison.OrdinalIgnoreCase)
            || string.Equals(tail, "main", StringComparison.OrdinalIgnoreCase)
            || string.Equals(tail, "main state", StringComparison.OrdinalIgnoreCase)
            || string.Equals(clean, ScorebugLayout.MainStateId, StringComparison.OrdinalIgnoreCase))
            return ScorebugLayout.MainStateId;
        var head = clean.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        if (int.TryParse(head, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
            && number >= 1 && number <= layout.States.Count)
            return layout.States[number - 1].Id;
        var exact = layout.States.FirstOrDefault(state =>
            string.Equals(state.Id, clean, StringComparison.OrdinalIgnoreCase)
            || string.Equals(state.Id, tail, StringComparison.OrdinalIgnoreCase)
            || string.Equals(state.Name, clean, StringComparison.OrdinalIgnoreCase)
            || string.Equals(state.Name, tail, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact.Id;
        var partial = layout.States.FirstOrDefault(state =>
            state.Name.Contains(tail, StringComparison.OrdinalIgnoreCase));
        return partial?.Id;
    }

    void SwitcherOpenWindow(string target)
    {
        var key = (target ?? "").Trim().ToLowerInvariant().Replace(" ", "-").Replace("_", "-");
        var fresh = false;
        Window? window = null;
        switch (key)
        {
            case "display-studio" or "studio" or "display":
                window = new ScorebugEditorWindow(_scorebug, _engine, _playback, _preferences.Theme, _automation, _nodes); fresh = true; break;
            case "content-studio" or "content":
                window = new ContentStudioWindow(_scorebug, _engine, _preferences.Theme, _nodes); fresh = true; break;
            case "show" or "macros": OpenShowWindow(); return;
            case "live-switch" or "switch":
                window = new LiveSwitchWindow(_scorebug, _engine, _preferences.Theme, _venue.Store, _session, _booth, _automation); fresh = true; break;
            case "live-clips" or "clips":
                window = new LiveClipsWindow(_session, _playback, _venue.Store, _scorebug, _engine); fresh = true; break;
            case "live-channel" or "channel":
                window = new LiveChannelWindow(_scorebug, _engine, _playback, _automation, _preferences.Theme, _venue.Store); fresh = true; break;
            case "replay-booth" or "replay":
                if (_booth is not null) { window = new ReplayBoothWindow(_booth, PreferencesStore.Load()); fresh = true; }
                break;
            case "replay-switch":
                window = new ReplaySwitchWindow(_session, _playback, _booth, _scorebug); fresh = true; break;
            case "camera-switch" or "camera":
                window = new CameraSwitchWindow(_session, _playback, _scorebug, _venue.Store); fresh = true; break;
            case "multiview": OpenMultiviewWindow(); return;
            case "talkback":
                var talk = TalkbackWindow.Open();
                StatusText.Text = "SWITCHER · window talkback";
                return;
            case "venue": OpenVenueWindow(); return;
            case "venue-control": OpenVenueControlWindow(); return;
            case "graphics-output" or "graphics":
                window = new GraphicsOutputWindow(_scorebug, _engine, _playback, _venue.Store, _preferences.Theme); fresh = true; break;
            case "animation-maker" or "animation":
                window = new MotionMakerWindow(MotionKind.Animation, _scorebug, _engine, _preferences.Theme, layoutId: _scorebug.Layout.Id); fresh = true; break;
            case "transition-maker" or "transition":
                window = new MotionMakerWindow(MotionKind.Transition, _scorebug, _engine, _preferences.Theme, layoutId: _scorebug.Layout.Id); fresh = true; break;
            case "switcher": OpenSwitcherConsoleWindow(); return;
            case "control-room" or "control room":
                OpenControlRoom(); StatusText.Text = "SWITCHER · window control-room"; return;
            default:
                StatusText.Text = $"SWITCHER · window '{target}' not found";
                return;
        }
        if (window is null) { StatusText.Text = $"SWITCHER · window '{target}' is not available now"; return; }
        if (fresh)
        {
            window.Owner = this;
            App.ShowQuiet(window);
        }
        StatusText.Text = $"SWITCHER · window {key}";
    }

    /// <summary>Camera index a switcher binding target names, or null when it names no camera.</summary>
    int? SwitcherCameraTargetIndex(string? target)
    {
        var clean = (target ?? "").Trim();
        if (clean.Length == 0) return null;
        var cameras = _session.Library.Where(entry => entry.IsCamera).OrderBy(entry => entry.CameraIndex).ToList();
        if (cameras.Count == 0) return null;
        if (int.TryParse(clean, out var number))
        {
            if (number >= 1 && number <= cameras.Count) return cameras[number - 1].CameraIndex;
            var byIndex = cameras.FirstOrDefault(entry => entry.CameraIndex == Math.Max(0, number - 1));
            if (byIndex is not null) return byIndex.CameraIndex;
        }
        return cameras.FirstOrDefault(entry => string.Equals(entry.Label, clean, StringComparison.OrdinalIgnoreCase)
            || string.Equals(entry.Path, clean, StringComparison.OrdinalIgnoreCase))?.CameraIndex;
    }

    /// <summary>Tells the switcher service which panel buttons should be lit: the staged preview
    /// camera and layout, and the camera and layout on air. MIDI panels use this for LED feedback.</summary>
    void RefreshSwitcherLights()
    {
        var service = _switcherConsole;
        if (service is null) return;
        try
        {
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var display = _program.Display;
            var count = display.Layouts.Count;
            var liveLayout = Math.Clamp(display.PublishedIndex, 0, Math.Max(0, count - 1));
            var previewLayout = Math.Clamp(_program.LayoutIndex, 0, Math.Max(0, count - 1));
            var previewCamera = _switcherPreviewCamera?.CameraIndex;
            var programCamera = CameraRouting.HasAny ? CameraRouting.Active.Values.First() : (int?)null;
            foreach (var binding in service.Document.Bindings)
            {
                if (string.IsNullOrWhiteSpace(binding.ControlId)) continue;
                switch (binding.Command)
                {
                    case SwitcherCommandKind.PreviewCamera:
                        if (previewCamera is int pc && SwitcherCameraTargetIndex(binding.Target) == pc)
                            ids.Add(binding.ControlId);
                        break;
                    case SwitcherCommandKind.CutCamera:
                    case SwitcherCommandKind.TakeCamera when binding.BypassPreview:
                        if (programCamera is int gc && SwitcherCameraTargetIndex(binding.Target) == gc)
                            ids.Add(binding.ControlId);
                        break;
                    case SwitcherCommandKind.PreviewLayout:
                    case SwitcherCommandKind.SelectLayoutPreview:
                        if (count > 0 && binding.Target.Trim().Length > 0 && FindSwitcherLayout(binding.Target) == previewLayout)
                            ids.Add(binding.ControlId);
                        break;
                    case SwitcherCommandKind.CutLayout:
                        if (count > 0 && binding.Target.Trim().Length > 0 && FindSwitcherLayout(binding.Target) == liveLayout)
                            ids.Add(binding.ControlId);
                        break;
                }
            }
            service.SetActiveControls(ids);
        }
        catch { /* LED feedback must never stop a take */ }
    }

    /// <summary>
    /// Resolves the display and layout the Live Switch window is previewing. T-bar throws follow
    /// that preview; only when no Live Switch preview exists does this fall back to MainWindow's
    /// own staged preview.
    /// </summary>
    bool TryGetSwitcherPreview(out ScorebugDisplay display, out int liveIndex, out int previewIndex)
    {
        var sharedDisplay = _scorebug.FindDisplay(PreviewSync.Shared.LiveDisplayId);
        if (sharedDisplay is not null && sharedDisplay.Layouts.Count > 0)
        {
            display = sharedDisplay;
            liveIndex = Math.Clamp(display.PublishedIndex, 0, display.Layouts.Count - 1);
            previewIndex = Math.Clamp(PreviewSync.Shared.LivePreviewIndex, 0, display.Layouts.Count - 1);
            return true;
        }
        display = _program.Display;
        liveIndex = 0;
        previewIndex = 0;
        if (display.Layouts.Count == 0) return false;
        liveIndex = Math.Clamp(display.PublishedIndex, 0, display.Layouts.Count - 1);
        previewIndex = Math.Clamp(_program.LayoutIndex, 0, display.Layouts.Count - 1);
        return true;
    }

    string SwitcherSummary()
    {
        if (!TryGetSwitcherPreview(out var display, out var liveIndex, out var previewIndex))
            return $"ON AIR: none   |   PREVIEW: none   |   CAMERA: none   |   TRANSITION: {_switcherTransition}";
        var onAir = display.Layouts.ElementAtOrDefault(liveIndex)?.Name ?? "none";
        var previewCam = _switcherPreviewCamera is { } staged ? $"CAM {staged.CameraIndex + 1} {staged.Label}" : "none";
        var previewName = display.Layouts.ElementAtOrDefault(previewIndex)?.Name ?? "none";
        var previewLabel = $"{previewIndex + 1} · {previewName}"
            + (string.Equals(previewName, onAir, StringComparison.OrdinalIgnoreCase) ? " (on air)" : "");
        var onAirCam = CameraRouting.HasAny ? $"CAM {CameraRouting.Active.Values.First() + 1}" : onAir;
        var mix = _switcherCrossfadeActive
            ? $"   |   CROSSFADE: {Math.Round(_switcherCrossfadeProgress * 100):0}% · live {onAir} → preview {previewName}"
            : "";
        return $"ON AIR: {display.Name} · {onAirCam}   |   PREVIEW: {display.Name} · {previewLabel}   |   CAMERA: {previewCam}   |   TRANSITION: {_switcherTransition}{( _switcherTransition == LayoutTransition.Cut ? "" : $" {_switcherTransitionSeconds:0.##}s")}{mix}";
    }

    /// <summary>
    /// The T-bar/fader layout take. With the plain Fade transition the throw blends the live layout
    /// and the layout previewed in Live Switch using the fader position; reaching the top completes
    /// the take on the same display and swaps them, so the layout that was on air becomes the new
    /// Live Switch preview. Any other transition behaves like the Take layout button and fires once
    /// at the top of the throw. The lever must return to the bottom before it can throw again.
    /// </summary>
    void SwitcherCrossfadeLayout(double progress)
    {
        if (!double.IsFinite(progress)) progress = 0;
        progress = Math.Clamp(progress, 0, 1);
        if (progress <= 0.02)
        {
            var wasMixing = _switcherCrossfadeActive;
            var wasFired = _switcherFaderTakeFired;
            _switcherFaderTakeFired = false;
            _switcherCrossfadeActive = false;
            _switcherCrossfadeProgress = 0;
            if (_scorebug.LiveMixLayoutId is not null) _scorebug.SetLiveMix(null, 0);
            if (wasMixing) StatusText.Text = "SWITCHER · crossfade cancelled — the live layout stays on air";
            else if (wasFired) StatusText.Text = "SWITCHER · T-bar reset — ready for the next throw";
            return;
        }
        if (_switcherFaderTakeFired) return;
        if (!TryGetSwitcherPreview(out var display, out var liveIndex, out var previewIndex)) return;
        var fade = _switcherTransition == LayoutTransition.Fade
            && _switcherTransitionClip is null && _switcherTransitionVideo is null;
        if (previewIndex == liveIndex)
        {
            // The Live Switch preview is the layout already on air: there is no second layout to
            // blend into. Never guess a layout from another display.
            if (_switcherCrossfadeActive || _scorebug.LiveMixLayoutId is not null)
            {
                _scorebug.SetLiveMix(null, 0);
                _switcherCrossfadeActive = false;
                _switcherCrossfadeProgress = 0;
                StatusText.Text = "SWITCHER · crossfade cancelled — Live Switch preview matches the live layout";
            }
            else
            {
                StatusText.Text = "SWITCHER · nothing staged in Live Switch preview";
            }
            return;
        }
        if (!fade)
        {
            if (progress < 0.98) return;
            _switcherFaderTakeFired = true;
            _switcherCrossfadeActive = false;
            _switcherCrossfadeProgress = 0;
            if (_scorebug.LiveMixLayoutId is not null) _scorebug.SetLiveMix(null, 0);
            CompleteSwitcherThrow(display, liveIndex, previewIndex, directCut: false);
            return;
        }
        var liveName = display.Layouts[liveIndex].Name;
        var incoming = display.Layouts[previewIndex];
        if (progress >= 0.98)
        {
            _switcherFaderTakeFired = true;
            _switcherCrossfadeActive = false;
            _switcherCrossfadeProgress = 0;
            _scorebug.SetLiveMix(null, 0);
            CompleteSwitcherThrow(display, liveIndex, previewIndex, directCut: true);
            return;
        }
        _switcherCrossfadeActive = true;
        _switcherCrossfadeProgress = progress;
        _scorebug.SetLiveMix(incoming.Id, progress);
        StatusText.Text = $"SWITCHER · CROSSFADE {Math.Round(progress * 100):0}% · {display.Name} · live {liveName} → preview {incoming.Name}";
    }

    /// <summary>
    /// Completes one T-bar throw on the display Live Switch previewed. No links are followed, so
    /// no other display changes; a Fade throw completes as a direct Cut because the fader already
    /// painted the blend. The old live layout becomes the new preview on that same display.
    /// </summary>
    void CompleteSwitcherThrow(ScorebugDisplay display, int oldLiveIndex, int previewIndex, bool directCut)
    {
        var incoming = display.Layouts[previewIndex];
        var oldLive = display.Layouts[oldLiveIndex];
        var cut = directCut || _switcherTransition == LayoutTransition.Cut;
        var scene = new StoryboardScene
        {
            Name = incoming.Name,
            LayoutId = incoming.Id,
            Transition = cut ? LayoutTransition.Cut : _switcherTransition,
            TransitionSeconds = cut ? 0 : _switcherTransitionSeconds,
            TransitionClip = cut ? null : _switcherTransitionClip,
            // A non-null empty video keeps the Core pair rule from overriding a completed
            // crossfade's direct Cut; an empty path plays no video. Other transitions keep the
            // normal scene video (or pair rule) for their one-shot take.
            TransitionVideo = cut ? new VideoTransition { Path = "" } : _switcherTransitionVideo,
            ClearTransitionVideo = true
        };
        if (!_scorebug.PublishStoryboardScene(scene, followLinks: false))
        {
            // Rehearsal hold or a missing layout: never publish some other display's output as a
            // fallback. The live layout stays on air and the throw can be retried after reset.
            _scorebug.SetLiveMix(null, 0);
            StatusText.Text = $"SWITCHER · throw not taken — {display.Name} · {incoming.Name} stays in preview";
            return;
        }
        PublishGameState();
        CueSounds.Play(incoming.SwitchSoundPath);
        // Stage the old live layout on the same display, and publish the swapped preview to Live
        // Switch so both surfaces show the old live layout waiting as the new preview.
        _program.SelectLayoutForDisplay(display.Id, oldLiveIndex);
        PreviewSync.Update(() =>
        {
            PreviewSync.Shared.LiveDisplayId = display.Id;
            PreviewSync.Shared.LivePreviewIndex = oldLiveIndex;
            PreviewSync.Shared.LiveStateId = null;
            PreviewSync.Shared.LiveStateLayoutId = "";
            PreviewSync.Shared.LiveLayerLayoutId = "";
            PreviewSync.Shared.LiveLayers.Clear();
        });
        RefreshSwitcherLights();
        StatusText.Text = $"SWITCHER · CROSSFADE complete · ON AIR: {display.Name} · {incoming.Name} · PREVIEW: {oldLive.Name}";
    }

    /// <summary>Switcher Stream Start: pushes the configured provider stream through Stream Studio.</summary>
    string SwitcherStreamStart()
    {
        var studio = LiveBookWindow.Current;
        if (studio is null)
        {
            NoticeWindow.Tell(this, "Stream Studio Disclaimer",
                "Stream Studio is very broken and should only be used for testing.", warning: true);
            studio = new LiveBookWindow(_scorebug, _engine, _playback, _session, _venue.Store, _preferences.Theme) { Owner = this };
            App.ShowQuiet(studio);
        }
        else
        {
            if (!studio.IsVisible) App.ShowQuiet(studio);
            App.ActivateQuiet(studio);
        }
        return studio.StartProviderPush();
    }

    /// <summary>Switcher Stream Stop: stops the provider push if Stream Studio has one running.</summary>
    string SwitcherStreamStop()
    {
        var studio = LiveBookWindow.Current;
        return studio is null ? "STREAM · no provider push running" : studio.StopProviderPush();
    }

    IReadOnlyList<string> SwitcherTransitionNames()
    {
        var names = new List<string> { "Cut", "Dissolve", "Slide left", "Slide right", "Slide up", "Slide down", "Zoom", "Move items" };
        names.AddRange(_scorebug.Transitions.Where(clip => clip is not null && !clip.IsEmpty).Select(clip => $"Custom · {clip.Name}"));
        return names;
    }

    MediaEntry? FindSwitcherCamera(string target)
    {
        var cameras = _session.Library.Where(entry => entry.IsCamera).OrderBy(entry => entry.CameraIndex).ToList();
        if (cameras.Count == 0) return null;
        var clean = (target ?? "").Trim();
        if (clean.Length == 0) return null;
        if (int.TryParse(clean, out var number))
        {
            if (number >= 1 && number <= cameras.Count) return cameras[number - 1];
            var byIndex = cameras.FirstOrDefault(entry => entry.CameraIndex == Math.Max(0, number - 1));
            if (byIndex is not null) return byIndex;
        }
        return cameras.FirstOrDefault(entry => string.Equals(entry.Label, clean, StringComparison.OrdinalIgnoreCase)
                || string.Equals(entry.Path, clean, StringComparison.OrdinalIgnoreCase)
                || entry.Label.Contains(clean, StringComparison.OrdinalIgnoreCase))
            ?? cameras.FirstOrDefault();
    }

    MediaEntry? NextSwitcherCamera()
    {
        var cameras = _session.Library.Where(entry => entry.IsCamera).OrderBy(entry => entry.CameraIndex).ToList();
        if (cameras.Count == 0) return null;
        var activeCamera = CameraRouting.HasAny ? CameraRouting.Active.Values.First() : -1;
        var current = _switcherPreviewCamera?.CameraIndex ?? activeCamera;
        var index = cameras.FindIndex(entry => entry.CameraIndex == current);
        return cameras[(index + 1 + cameras.Count) % cameras.Count];
    }

    void SwitcherPreviewCamera(string target)
    {
        var entry = string.IsNullOrWhiteSpace(target) ? NextSwitcherCamera() : FindSwitcherCamera(target);
        if (entry is null) { StatusText.Text = "SWITCHER · no camera found for '" + target + "'"; return; }
        var feed = CameraFeed.Get(entry.CameraIndex);
        try { feed.Start(); } catch { }
        _playback?.SetPreview(entry);
        _switcherPreviewCamera = entry;
        StatusText.Text = $"SWITCHER · PREVIEW CAMERA {entry.CameraIndex + 1} · {entry.Label}";
        RefreshSwitcherLights();
    }

    void SwitcherTakeCamera(MediaEntry? entry, bool direct)
    {
        if (entry is null)
        {
            StatusText.Text = "SWITCHER · no camera in preview to take";
            return;
        }
        var route = _preferences.CameraRoutes.FirstOrDefault(item => item.CameraIndex == entry.CameraIndex);
        var tag = MediaLibrary.NormalizeTag(route?.TagOverride ?? entry.Tag);
        var feed = CameraFeed.Get(entry.CameraIndex);
        try { feed.Start(); } catch { }
        _session.LeaveReplay();
        _session.Play(entry, tag, 0);
        var programme = _preferences.ProgrammeRoute;
        var displays = _scorebug.Displays.Where(display =>
            (route ?? new CameraRoute { CameraIndex = entry.CameraIndex }).RoutesDisplay(programme, display.Id))
            .Select(display => display.Id).ToArray();
        CameraRouting.Set(displays, entry.CameraIndex);
        LiveClipsBus.Shared.SetLive($"{entry.Label} · LIVE CAMERA", feed.LastFrame);
        _playback?.SetPreview(null);
        StatusText.Text = $"SWITCHER · {(direct ? "CUT" : "TAKE")} CAMERA {entry.CameraIndex + 1} · {entry.Label} · tag {tag}";
        RefreshSwitcherLights();
    }

    int? FindSwitcherLayout(string target)
    {
        var layouts = _program.Display.Layouts;
        var clean = (target ?? "").Trim();
        if (int.TryParse(clean, out var number) && number >= 1 && number <= layouts.Count) return number - 1;
        var index = layouts.FindIndex(layout => string.Equals(layout.Id, clean, StringComparison.OrdinalIgnoreCase)
            || string.Equals(layout.Name, clean, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) return index;
        return layouts.FindIndex(layout => layout.Name.Contains(clean, StringComparison.OrdinalIgnoreCase));
    }

    void SwitcherPreviewLayout(string target)
    {
        var layouts = _program.Display.Layouts;
        if (layouts.Count == 0) return;
        int index;
        if (string.IsNullOrWhiteSpace(target)) index = (_program.LayoutIndex + 1) % layouts.Count;
        else index = FindSwitcherLayout(target) ?? _program.LayoutIndex;
        _program.SelectLayout(index);
        StatusText.Text = $"SWITCHER · PREVIEW LAYOUT {_program.LabelFor(_program.DisplayId)}";
    }

    void SwitcherPublishLayout(int? directIndex, bool direct)
    {
        var display = _program.Display;
        if (display.Layouts.Count == 0) return;
        // A normal take or cut cancels a T-bar blend that was left part-way through.
        if (_switcherCrossfadeActive) _scorebug.SetLiveMix(null, 0);
        _switcherCrossfadeActive = false;
        _switcherCrossfadeProgress = 0;
        _switcherFaderTakeFired = false;
        var index = directIndex ?? _program.LayoutIndex;
        index = Math.Clamp(index, 0, display.Layouts.Count - 1);
        if (!direct && _program.LayoutIndex != index) _program.SelectLayout(index);
        var cut = direct || _switcherTransition == LayoutTransition.Cut;
        var scene = new StoryboardScene
        {
            Name = display.Layouts[index].Name,
            LayoutId = display.Layouts[index].Id,
            Transition = cut ? LayoutTransition.Cut : _switcherTransition,
            TransitionSeconds = cut ? 0 : _switcherTransitionSeconds,
            TransitionClip = cut ? null : _switcherTransitionClip,
            TransitionVideo = cut ? null : _switcherTransitionVideo,
            ClearTransitionVideo = true
        };
        if (!_scorebug.PublishStoryboardScene(scene))
        {
            PublishOutput();
        }
        else
        {
            PublishGameState();
        }
        CueSounds.Play(display.Layouts[index].SwitchSoundPath);
        StatusText.Text = $"SWITCHER · {(direct ? "CUT" : "TAKE")} TO {display.Name} · {display.Layouts[index].Name}";
        RefreshSwitcherLights();
    }

    void SwitcherSetTransition(string target)
    {
        var clean = (target ?? "").Trim();
        _switcherTransitionClip = null;
        _switcherTransitionVideo = null;
        // A transition change abandons any T-bar blend that was left part-way through.
        if (_switcherCrossfadeActive) _scorebug.SetLiveMix(null, 0);
        _switcherCrossfadeActive = false;
        _switcherCrossfadeProgress = 0;
        _switcherFaderTakeFired = false;
        var custom = _scorebug.Transitions.FirstOrDefault(clip => clip is not null && !clip.IsEmpty
            && (string.Equals(clip.Name, clean, StringComparison.OrdinalIgnoreCase)
                || string.Equals("custom · " + clip.Name, clean, StringComparison.OrdinalIgnoreCase)
                || string.Equals(clip.Id, clean, StringComparison.OrdinalIgnoreCase)));
        if (custom is not null)
        {
            _switcherTransition = LayoutTransition.Fade;
            _switcherTransitionClip = custom;
            _switcherTransitionSeconds = custom.TotalSeconds > 0 ? custom.TotalSeconds : _switcherTransitionSeconds;
            StatusText.Text = $"SWITCHER · transition {custom.Name}";
            return;
        }
        _switcherTransition = clean.ToLowerInvariant() switch
        {
            "cut" or "cut 0" => LayoutTransition.Cut,
            "slide left" or "slideleft" => LayoutTransition.SlideLeft,
            "slide right" or "slideright" => LayoutTransition.SlideRight,
            "slide up" or "slideup" => LayoutTransition.SlideUp,
            "slide down" or "slidedown" => LayoutTransition.SlideDown,
            "zoom" => LayoutTransition.Zoom,
            "move items" or "move" => LayoutTransition.Move,
            _ => LayoutTransition.Fade
        };
        StatusText.Text = $"SWITCHER · transition {_switcherTransition}";
    }

    void SwitcherRunMacro(string target)
    {
        var macros = _engine.State.Macros;
        var clean = (target ?? "").Trim();
        SavedMacro? macro = null;
        if (int.TryParse(clean, out var number) && number >= 1 && number <= macros.Count) macro = macros[number - 1];
        macro ??= macros.FirstOrDefault(item => string.Equals(item.Id, clean, StringComparison.OrdinalIgnoreCase)
            || string.Equals(item.Label, clean, StringComparison.OrdinalIgnoreCase));
        macro ??= macros.FirstOrDefault(item => item.Label.Contains(clean, StringComparison.OrdinalIgnoreCase));
        if (macro is null) { StatusText.Text = $"SWITCHER · macro '{target}' not found"; return; }
        var runner = new MacroRunner(_engine, _session, _panel.Execute, _scorebug, PublishGameState);
        _ = runner.RunAsync(macro.Copy());
        StatusText.Text = $"SWITCHER · macro {macro.Label}";
    }

    /// <summary>Runs a saved macro from a keybind or remote macro action.</summary>
    async void RunMacroById(string target)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => RunMacroById(target))); return; }
        var clean = (target ?? "").Trim();
        if (clean.StartsWith("macro:", StringComparison.OrdinalIgnoreCase))
            clean = clean["macro:".Length..].Trim();
        if (clean.Length == 0) return;
        var macros = _engine.State.Macros;
        if (macros is null) return;
        var macro = macros.FirstOrDefault(item =>
                string.Equals(item.Id, clean, StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.Label, clean, StringComparison.OrdinalIgnoreCase))
            ?? macros.FirstOrDefault(item => item.Label.Contains(clean, StringComparison.OrdinalIgnoreCase));
        if (macro is null) { StatusText.Text = $"MACRO · '{target}' not found"; return; }
        var runner = new MacroRunner(_engine, _session, _panel.Execute, _scorebug, PublishGameState);
        StatusText.Text = $"MACRO · {macro.Label}";
        try
        {
            var result = await runner.RunAsync(macro.Copy());
            if (!string.IsNullOrWhiteSpace(result)) StatusText.Text = result;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"MACRO · {macro.Label} · {ex.Message}";
        }
    }

    /// <summary>One map for every surface. Show and Venue open from it as their own windows.</summary>
    void OpenControlRoom()
    {
        if (_controlRoom is { IsVisible: true })
        {
            if (_controlRoom.WindowState == WindowState.Minimized) _controlRoom.WindowState = WindowState.Normal;
            App.ActivateQuiet(_controlRoom);
            return;
        }
        _controlRoom = new ControlRoomWindow(_scorebug, _engine, _playback, _automation, _preferences.Theme,
            _venue, OpenShowWindow, OpenVenueWindow, _nodes, _session, _booth, OpenMultiviewWindow,
            OpenVenueControlWindow, _operations,
            () => _operations.ShowFiles(_projectPath, _scorebug.FilePath, _venue.Store.FilePath), _collab,
            openReviewLibrary: () => OpenCutupsWindow(0), openSwitcherConsole: OpenSwitcherConsoleWindow,
            leagueOps: _leagueOps) { Owner = this };
        _controlRoom.Closed += (_, _) => _controlRoom = null;
        App.ShowQuiet(_controlRoom);
    }

    static readonly JsonSerializerOptions CollabJson = new() { Converters = { new JsonStringEnumConverter() } };

    /// <summary>Keeps the live overlay engine on the saved document after a local or peer change.</summary>
    void OnLeagueOpsSaved()
    {
        DataOverlayEngine.Active = _leagueOps.State.Overlay;
        _collab.NotifyLocalChange();
    }

    void EnsureCollaboration()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(EnsureCollaboration)); return; }
        _collab.ApplySettings(_operations.State.Collaboration);
    }

    string CollabSnapshot(string section) => section switch
    {
        CollaborationSections.Game => JsonSerializer.Serialize(_engine.State, CollabJson),
        CollaborationSections.Design => JsonSerializer.Serialize(_scorebug.ExportDocument(), CollabJson),
        CollaborationSections.Venue => JsonSerializer.Serialize(_venue.Store.State, CollabJson),
        CollaborationSections.Media => _session.ProductionSnapshot(),
        CollaborationSections.Camera => JsonSerializer.Serialize(CameraRouting.Active),
        CollaborationSections.Preview => PreviewSync.Snapshot(),
        CollaborationSections.Review => ReviewSnapshot(),
        CollaborationSections.Replay => JsonSerializer.Serialize(CollabReplay.Capture(), CollabJson),
        CollaborationSections.Playback => _session.PlaybackSnapshot(),
        CollaborationSections.Files => CollabFiles.BuildManifestJson(CollabLocalFiles(),
            _operations.State.Collaboration.MachineId, _operations.State.Collaboration.MachineName),
        CollaborationSections.Windows => WindowSync.CaptureJson(_operations, _leagueOps),
        _ => ""
    };

    string ReviewSnapshot()
    {
        var document = ReviewHub.Current?.Snapshot() ?? new ReviewLibraryDocument();
        document.Normalize();
        return JsonSerializer.Serialize(document, CollabJson);
    }

    /// <summary>Every file Work Together should offer a peer: library clips, saved replays, their
    /// drawing sidecars, review outputs and the assets the show's artwork names.</summary>
    IReadOnlyList<CollabLocalFile> CollabLocalFiles()
    {
        var list = new List<CollabLocalFile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? localPath, string kind = "asset", string? clipPath = null)
        {
            var clean = (localPath ?? "").Trim();
            if (clean.Length == 0) return;
            try
            {
                clean = System.IO.Path.GetFullPath(clean);
                if (!System.IO.File.Exists(clean)) return;
            }
            catch { return; }
            var canonicalClip = string.IsNullOrWhiteSpace(clipPath) ? "" : _session.SharedPath(clipPath);
            var canonical = canonicalClip.Length > 0
                ? canonicalClip + AnnotationStore.Extension
                : _session.SharedPath(clean);
            if (!seen.Add(canonical)) return;
            list.Add(new CollabLocalFile
            {
                Path = canonical, SourcePath = clean, Kind = kind, ClipPath = canonicalClip
            });
        }

        foreach (var entry in _session.Library)
        {
            if (entry.IsCamera || entry.IsMicrophone || entry.IsSpeaker || entry.IsScreen) continue;
            if (string.IsNullOrWhiteSpace(entry.Path) || !System.IO.File.Exists(entry.Path)) continue;
            Add(entry.Path, "media");
            if (!string.IsNullOrWhiteSpace(entry.SwitchVideoPath)) Add(entry.SwitchVideoPath);
            var drawing = entry.Path + AnnotationStore.Extension;
            if (System.IO.File.Exists(drawing)) Add(drawing, "annotation", entry.Path);
        }
        try
        {
            var annotationFolder = AppPaths.Combine("annotations");
            if (Directory.Exists(annotationFolder))
                foreach (var file in Directory.EnumerateFiles(annotationFolder, "*.annotations.json"))
                    Add(file, "annotation");
        }
        catch { }

        if (ReviewHub.Current is { } reviewHub)
        {
            try
            {
                var document = reviewHub.Document;
                foreach (var play in document.Plays)
                {
                    if (!string.IsNullOrWhiteSpace(play.ClipPath))
                    {
                        Add(play.ClipPath, "media");
                        var drawing = play.ClipPath + AnnotationStore.Extension;
                        if (System.IO.File.Exists(drawing)) Add(drawing, "annotation", play.ClipPath);
                    }
                    if (!string.IsNullOrWhiteSpace(play.AnnotatedClipPath)) Add(play.AnnotatedClipPath, "review-output");
                }
                foreach (var publish in document.Publishes)
                    foreach (var output in publish.Outputs ?? [])
                        Add(output, "review-output");
            }
            catch { }
        }

        // Artwork assets and sound cues named by the show travel too, matching the asset list a
        // node receives with its content package.
        Add(_scorebug.Brand.LogoPath);
        foreach (var display in _scorebug.Displays)
            foreach (var layout in display.Layouts)
            {
                Add(layout.TransitionVideoPath);
                Add(layout.PublishedMotion?.VideoPath);
                Add(layout.SwitchSoundPath);
                foreach (var state in (layout.States ?? []).Append(layout.MainState))
                    if (state is not null) Add(state.SoundPath);
                if (layout.TouchdownVideo is { } touchdown) Add(touchdown.Path);
                if (layout.FieldGoalVideo is { } fieldGoal) Add(fieldGoal.Path);
                foreach (var rule in layout.ScoreVideos ?? [])
                    if (rule?.Video is { } clip) Add(clip.Path);
                foreach (var element in layout.Elements ?? [])
                {
                    Add(element.LayerOffSoundPath);
                    Add(element.ImagePath);
                }
            }
        foreach (var sponsor in _scorebug.Sponsors ?? [])
            Add(sponsor.AssetPath);
        foreach (var video in _scorebug.VideoTransitions.Concat(_scorebug.VideoAnimations))
            Add(video.Path);
        foreach (var rule in _scorebug.LayoutTransitions)
            Add(rule.VideoPath);
        Add(_engine.State.HomeLogoPath);
        Add(_engine.State.AwayLogoPath);
        Add(_preferences.ReplaySwitchVideo);
        foreach (var binding in _preferences.QuickMedia ?? [])
            Add(binding.Path);
        try
        {
            foreach (var playlist in _venue.Store.State.Playlists)
                foreach (var item in playlist.Items)
                    Add(item.MediaPath);
        }
        catch { }
        return list;
    }

    /// <summary>Applies a newer shared part from another machine on the UI thread.</summary>
    void ApplyCollabSection(string section, string json)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => ApplyCollabSection(section, json))); return; }
        switch (section)
        {
            case CollaborationSections.Game:
            {
                var state = JsonSerializer.Deserialize<GameState>(json, CollabJson);
                if (state is null) return;
                _engine.LoadFromState(state);
                _publishedEngine.LoadFromState(_engine.CloneState());
                _program.Sync();
                SyncDisplayPicker();
                RebuildPreview();
                _audience?.Refresh();
                foreach (var output in _outputs) { output.Publish(); output.Rebuild(); }
                _macroDock?.RefreshView(force: true);
                _panel.Refresh();
                PreviewSync.Broadcast();
                StatusText.Text = "WORK TOGETHER · game updated from another machine";
                break;
            }
            case CollaborationSections.Design:
            {
                var design = JsonSerializer.Deserialize<ScorebugDocument>(json, CollabJson);
                if (design is null) return;
                _scorebug.ApplyDocument(design);
                _program.Sync();
                SyncDisplayPicker();
                RebuildPreview();
                _audience?.Refresh();
                foreach (var output in _outputs) output.Rebuild();
                RefreshLayoutIndicators();
                _savedDesignJson = DesignJson();
                PreviewSync.Broadcast();
                StatusText.Text = "WORK TOGETHER · graphics updated from another machine";
                break;
            }
            case CollaborationSections.Venue:
            {
                var venue = JsonSerializer.Deserialize<VenueState>(json, CollabJson);
                if (venue is null) return;
                _venue.Store.Replace(venue);
                try { _venueControl.Hub.EnsureListeners(_venue.Store.State.Devices); } catch { }
                PreviewSync.Broadcast();
                StatusText.Text = "WORK TOGETHER · venue updated from another machine";
                break;
            }
            case CollaborationSections.Media:
            {
                if (!_session.ApplyProduction(json)) return;
                _quickMedia?.Refresh();
                _quickLayouts?.Refresh();
                _savedDesignJson = DesignJson();
                PreviewSync.Broadcast();
                StatusText.Text = "WORK TOGETHER · media and camera routes updated from another machine";
                break;
            }
            case CollaborationSections.Camera:
            {
                Dictionary<string, int>? active;
                try { active = JsonSerializer.Deserialize<Dictionary<string, int>>(json); }
                catch { return; }
                if (active is null) return;
                CameraRouting.Replace(active);
                PreviewSync.Broadcast();
                StatusText.Text = "WORK TOGETHER · live camera switch updated from another machine";
                break;
            }
            case CollaborationSections.Preview:
            {
                if (!PreviewSync.ApplySnapshot(json)) return;
                StatusText.Text = "WORK TOGETHER · preview updated from another machine";
                break;
            }
            case CollaborationSections.Review:
            {
                var document = JsonSerializer.Deserialize<ReviewLibraryDocument>(json, CollabJson);
                var hub = ReviewHub.Current ?? ReviewHub.Attach(_engine, _session);
                HookReviewHub(hub);
                if (document is null || hub is null) return;
                hub.ApplyRemote(document);
                StatusText.Text = "WORK TOGETHER · review library updated from another machine";
                break;
            }
            case CollaborationSections.Replay:
            {
                var state = JsonSerializer.Deserialize<CollabReplayState>(json, CollabJson);
                if (state is null || !CollabReplay.Apply(state, _preferences)) return;
                _session.NotifySharedSettingsChanged();
                StatusText.Text = "WORK TOGETHER · replay desks updated from another machine";
                break;
            }
            case CollaborationSections.Playback:
            {
                if (_session.ApplySharedPlayback(json))
                    StatusText.Text = "WORK TOGETHER · media on air updated from another machine";
                break;
            }
            case CollaborationSections.Files:
            {
                StatusText.Text = "WORK TOGETHER · media file list updated from another machine";
                break;
            }
            case CollaborationSections.Windows:
            {
                if (WindowSync.ApplyJson(json, _operations, _leagueOps))
                    StatusText.Text = "WORK TOGETHER · window state updated from another machine";
                break;
            }
        }
    }

    void HookReviewHub(ReviewHub? hub)
    {
        if (hub is null) return;
        hub.Changed -= _collab.NotifyLocalChange;
        hub.Changed += _collab.NotifyLocalChange;
        hub.Saved -= _collab.NotifyLocalChange;
        hub.Saved += _collab.NotifyLocalChange;
    }

    /// <summary>A note, drawing, review request or offline sync arrived from Touchline.</summary>
    void OnTouchlineChanged(string message)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => OnTouchlineChanged(message))); return; }
        if (!string.IsNullOrWhiteSpace(message)) StatusText.Text = message;
        try { _session.ExternalFilesChanged(); } catch { }
    }

    /// <summary>Pulls files a peer published in its manifest on a background thread, then tells the
    /// library, the current clip's drawing and any waiting media cue that new files are here.</summary>
    void PeerFilesReceived(string peerUrl, string manifestJson)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => PeerFilesReceived(peerUrl, manifestJson))); return; }
        var token = _operations.State.Collaboration.Token ?? "";
        _ = Task.Run(() =>
        {
            IReadOnlyList<string> arrived;
            try { arrived = CollabFiles.PullMissing(peerUrl, manifestJson, token); }
            catch (Exception ex)
            {
                Dispatcher.BeginInvoke(new Action(() => StatusText.Text = "WORK TOGETHER · file sync failed · " + ex.Message));
                return;
            }
            if (arrived.Count == 0) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _session.ExternalFilesChanged();
                StatusText.Text = $"WORK TOGETHER · received {arrived.Count} file{(arrived.Count == 1 ? "" : "s")} from another machine";
            }));
        });
    }

    /// <summary>
    /// Opens the live-book page in its own window. A Cues-role profile may ask for it before the
    /// console has finished building its board, so wait for the window and board to exist.
    /// </summary>
    /// <summary>Opens the Stage 7 venue desk: devices, lighting, audio, moments, takeover and timecode.</summary>
    void OpenVenueControlWindow()
    {
        if (_venueControlWindow is { IsVisible: true })
        {
            if (_venueControlWindow.WindowState == WindowState.Minimized) _venueControlWindow.WindowState = WindowState.Normal;
            App.ActivateQuiet(_venueControlWindow);
            return;
        }
        _venueControlWindow = new VenueControlWindow(_venueControl, _scorebug, _preferences.Theme) { Owner = this };
        _venueControlWindow.Closed += (_, _) => _venueControlWindow = null;
        App.ShowQuiet(_venueControlWindow);
    }

    /// <summary>Console, keybind, remote and macro venue actions all end here, so they cannot drift.</summary>
    void HandleVenueAction(string actionId)
    {
        switch (actionId)
        {
            case "venue.emergency": _venueControl.FireEmergency(); break;
            case "venue.emergency.clear": _venueControl.ReleaseEmergency(); break;
            case "venue.takeover": _venueControl.Takeover(null, null); break;
            case "venue.takeover.clear": _venueControl.ReleaseTakeover(); break;
            case "venue.window": OpenVenueControlWindow(); break;
            case var moment when moment.StartsWith("venue.moment.", StringComparison.Ordinal):
                _venueControl.FireMoment(moment["venue.moment.".Length..]); break;
            case var send when send.StartsWith("venue.send.", StringComparison.Ordinal):
                _venueControl.SendDevice(send["venue.send.".Length..], 1); break;
        }
    }

    void OpenShowWindow(Window? owner = null)
    {
        if (!IsLoaded || _macroDock is null)
        {
            Dispatcher.BeginInvoke(new Action(() => OpenShowWindow(owner)), DispatcherPriority.ApplicationIdle);
            return;
        }
        if (_showWindow is { IsVisible: true })
        {
            if (_showWindow.WindowState == WindowState.Minimized) _showWindow.WindowState = WindowState.Normal;
            App.ActivateQuiet(_showWindow);
            return;
        }
        _showWindow = new ShowWindow(_scorebug, _engine, _macroDock, _preferences.Theme, _program) { Owner = owner ?? this };
        _showWindow.Closed += (_, _) => _showWindow = null;
        App.ShowQuiet(_showWindow);
    }

    void OpenVenueWindow(Window? owner = null)
    {
        if (_venueWindow is { IsVisible: true })
        {
            if (_venueWindow.WindowState == WindowState.Minimized) _venueWindow.WindowState = WindowState.Normal;
            App.ActivateQuiet(_venueWindow);
            return;
        }
        // The venue desk carries the live surface card, so it needs the same control runtime the
        // console fires moments, takeovers and emergencies from.
        _venueWindow = new VenueWindow(_venue, _scorebug, _engine, _playback, _automation, _preferences.Theme, _nodes,
            _venueControl, _operations)
            { Owner = owner ?? this };
        _venueWindow.Closed += (_, _) => _venueWindow = null;
        App.ShowQuiet(_venueWindow);
    }

    void AdLog_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new AdLogWindow(_preferences.Theme) { Owner = this };
        dialog.ShowDialog();
    }

    void Hardware_Click(object sender, RoutedEventArgs e) => OpenHardwareWindow(this);

    /// <summary>Opens the scoreboard controller hardware desk, owned by the caller when it can be.</summary>
    void OpenHardwareWindow(Window? owner = null)
    {
        var dialog = new HardwareWindow(_preferences, _hardware)
        {
            Owner = owner is { IsLoaded: true } ? owner : this
        };
        dialog.ShowDialog();
        // Boards were edited in that window: reopen the ports with the saved settings.
        StartBoards();
    }

    /// <summary>Applies a controller reading and, when live publishing is on, sends it to air.</summary>
    void ApplyHardware(DeviceSnapshot snapshot)
    {
        var beforeDown = (_engine.State.Down, _engine.State.YardsToGo, _engine.State.YardsToGoal,
            _engine.State.BallOnHomeSide, _engine.State.HomePossession);
        var changed = _engine.ApplyHardwareSnapshot(snapshot);
        if (!_liveScoreClock) return;
        if (changed && !_publishedEngine.UpdateLiveController(_engine.State)) return;
        var afterDown = (_engine.State.Down, _engine.State.YardsToGo, _engine.State.YardsToGoal,
            _engine.State.BallOnHomeSide, _engine.State.HomePossession);
        // Hardware goes straight to air while live publishing is on, so record what went out for
        // Last Down just as Update Output does for the software console.
        if (!_engine.HasPublishedDown || beforeDown != afterDown) _engine.MarkPublished();
        if (!changed) return;
        _preview?.Refresh();
        foreach (var output in _outputs.Where(output => output.IsVisible)) output.UpdateLiveController(_engine.State);
    }

    /// <summary>Starts the controller saved in Preferences when the operator asked for it.</summary>
    void StartHardware()
    {
        StartBoards();
        if (!_preferences.Hardware.AutoConnect || _hardware.IsRunning) return;
        _hardware.Start(_preferences.Hardware);
    }

    /// <summary>Opens the generic scoreboard boards saved in Preferences. Independent of the input controller.</summary>
    void StartBoards()
    {
        try { _boards.Start(_preferences.Hardware.Outputs); }
        catch (Exception error) { StatusText.Text = $"Scoreboard output: {error.Message}"; }
    }

    void Info_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new AboutWindow(_preferences.Theme) { Owner = this };
        dialog.ShowDialog();
    }

    void Preferences_Click(object sender, RoutedEventArgs e)
    {
        // The desk's own Live switch is the running truth for automatic stat updates; put it on
        // this window's copy so the page opens showing what the operator is actually using.
        _preferences.RosterStatsLive = _engine.PlayerStatsLive;
        var dialog = new SettingsWindow(_preferences) { Owner = this };
        ThemeManager.Apply(dialog, _preferences.Theme);
        if (dialog.ShowDialog() != true) return; // Cancel discards: nothing is applied or saved.
        // The stats desk follows the new automatic-update choice without a restart.
        RosterControl.ApplyStatsPreference();
        ThemeManager.Apply(this, _preferences.Theme);
        _quickMedia?.ApplyTheme(_preferences.Theme);
        _quickLayouts?.ApplyTheme(_preferences.Theme);
        _leagueCloud?.ApplySettings();
        // The new theme paints buttons as it runs; put the active tab's outline back on top.
        ApplyTabVisuals();
        MediaControl.ApplyTheme(_preferences.Theme);
        RosterControl.ApplyTheme(_preferences.Theme);
        _macroDock?.ApplyTheme(_preferences.Theme);
        foreach (var panel in _controlPanels.Where(p => p.IsVisible)) panel.ApplyTheme(_preferences.Theme);
        foreach (var output in _outputs) output.SetBroadcastTheme(_preferences.Theme);
        ApplyHintVisibility();
        _panel.SetHintVisibility(_preferences.ShowHeadingHints);
        // A changed value delay reaches every graphic already on screen, in this window and out.
        DisplayTiming.Apply(_preferences);
        // A new replay window applies to camera buffers already rolling and to the next booth open.
        CameraFeed.ReplayWindowSeconds = Math.Clamp(_preferences.ReplaySeconds, 10, 900);
        // The quick buttons may have been switched between staging and publishing.
        _quickLayouts?.Refresh();
        _preview?.ApplyNow();
        foreach (var panel in _controlPanels.Where(p => p.IsVisible)) panel.RefreshPreview();
        foreach (var output in _outputs) output.RefreshGraphic();
        ApplyTabVisuals();
        // Turning the remote on or changing its password takes effect without a restart.
        RemoteControlServer.ActionAllowed = action => OperatorCanScore(_preferences.OperatorRole) || !ScoreChanging(action);
        ApplyOperatorRole();
        StartRemote();
    }

    /// <summary>
    /// Hides the desks an operator profile does not need, so a scorekeeper cannot open a layout
    /// editor and a graphics operator cannot change the score. Tab names stay on the bar for the
    /// roles that own them; the rest collapse instead of showing a locked, dead tab.
    /// </summary>
    void ApplyOperatorRole()
    {
        var role = (_preferences.OperatorRole ?? "").Trim();
        // An unknown or empty role used to hide every tab and leave a blank operator surface.
        // Anything the app does not recognise is treated as the full console, and the control
        // panel is always reachable so the score can never be locked away from the operator.
        if (role is not ("Full" or "Scorekeeper" or "Graphics" or "Cues")) role = "Full";
        // Every operator can reach every desk. Hiding a tab by role kept locking the scorekeeper
        // out of the stats they need, so the tabs stay on the bar and the role only names the job.
        var control = true;
        var media = true;
        var rosters = true;
        var cues = role is "Full" or "Graphics" or "Cues";
        var data = true;
        ControlTab.Visibility = control ? Visibility.Visible : Visibility.Collapsed;
        MediaTab.Visibility = media ? Visibility.Visible : Visibility.Collapsed;
        RosterTab.Visibility = rosters ? Visibility.Visible : Visibility.Collapsed;
        DataTab.Visibility = data ? Visibility.Visible : Visibility.Collapsed;
        var allowed = _tab switch
        {
            GameControlWindow.ConsoleTab.Control => control,
            GameControlWindow.ConsoleTab.Media => media,
            GameControlWindow.ConsoleTab.Rosters => rosters,
            GameControlWindow.ConsoleTab.Macros => cues,
            GameControlWindow.ConsoleTab.Data => data,
            _ => false
        };
        if (!allowed)
        {
            // The live book is opened on purpose, never as a side effect of starting the console: a
            // cues profile used to pop the SHOW window behind the launch box before a game existed.
            if (cues && _gameStarted && IsLoaded) { OpenShowWindow(); return; }
            if (control) { ShowTab(GameControlWindow.ConsoleTab.Control); return; }
            if (media) { ShowTab(GameControlWindow.ConsoleTab.Media); return; }
            ApplyTabVisuals();
        }
        else ApplyTabVisuals();
    }

    static bool OperatorCanScore(string role) => role is not ("Graphics" or "Cues");

    static bool ScoreChanging(string action) =>
        action.StartsWith("score.", StringComparison.Ordinal)
        || action.StartsWith("clock.", StringComparison.Ordinal)
        || action.StartsWith("playclock.", StringComparison.Ordinal)
        || action.StartsWith("shotclock.", StringComparison.Ordinal)
        || action.StartsWith("timeoutclock.", StringComparison.Ordinal)
        || action.StartsWith("football.", StringComparison.Ordinal)
        || action.StartsWith("sport.", StringComparison.Ordinal)
        || action.StartsWith("stat.", StringComparison.Ordinal)
        || action.StartsWith("period.", StringComparison.Ordinal)
        || action.StartsWith("team.", StringComparison.Ordinal);

    /// <summary>
    /// Starts (or restarts) the phone remote from the saved preferences. It is off unless enabled and
    /// protected by a password, so an unattended install never exposes a control surface.
    /// </summary>
    void StartRemote()
    {
        _remote?.Dispose();
        _remote = null;
        RemoteControlServer.WatchSource = null;
        RemoteControlServer.WatchImage = null;
        RemoteControlServer.WatchLayoutImage = null;
        RemoteControlServer.LockState = () => _operatorLocked;
        if (!_preferences.RemoteEnabled || string.IsNullOrWhiteSpace(_preferences.RemotePassword)) return;
        var server = new RemoteControlServer(_engine, this, id => { _panel.Execute(id); return true; }, Dispatcher, _preferences.RemotePort, _preferences.RemotePassword);
        // The audience feed draws the published program, on the UI thread: the program selection and
        // the published game belong to this window, and the server asks from a background thread.
        RemoteControlServer.WatchImage = (display, width) => Dispatcher.Invoke(() => WatchImageSnapshot(display, null, width));
        RemoteControlServer.WatchLayoutImage = (display, layout, width) => Dispatcher.Invoke(() => WatchImageSnapshot(display, layout, width));
        server.Status += message => Dispatcher.BeginInvoke(new Action(() => StatusText.Text = message));
        server.Start();
        _remote = server;
    }

    /// <summary>Draws an in-progress studio edit in the program preview, without saving anything.</summary>
    void PreviewLiveEdit()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(PreviewLiveEdit)); return; }
        _preview?.RefreshGeometry();
    }

    /// <summary>
    /// The operator's own keybinds as the phone remote reads them: gesture text, action id and a
    /// readable name from the console's action table. The remote page turns a keypress back into
    /// the same action its button would send, so one keybind works on the desk and on the phone.
    /// </summary>
    string RemoteKeybindJson()
    {
        try
        {
            var state = _engine.State;
            var actions = ControlActions.ForSport(state.SportId, state.ScoringOptions, state.Controls)
                .GroupBy(action => action.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First().Label, StringComparer.OrdinalIgnoreCase);
            if (state.Macros is not null)
                foreach (var macro in state.Macros)
                    if (macro is not null && !string.IsNullOrWhiteSpace(macro.Id))
                        actions[$"macro:{macro.Id}"] = $"Run macro · {macro.Label}";
            var list = KeybindStore.Load().Bindings
                .Where(pair => pair.Key.Length > 0 && pair.Value.Length > 0)
                .OrderBy(pair => pair.Value, StringComparer.OrdinalIgnoreCase)
                .Select(pair => new
                {
                    gesture = pair.Value,
                    action = pair.Key,
                    label = actions.TryGetValue(pair.Key, out var label) ? label : ControlActions.LabelFor(pair.Key)
                })
                .ToArray();
            return JsonSerializer.Serialize(list);
        }
        catch { return "[]"; }
    }

    /// <summary>What a browser watching /watch should see: the program layout and the published game.</summary>
    (ScorebugLayout Layout, GameState State)? WatchSnapshot() =>
        (_automation.Effective(_program.DisplayId, _scorebug.PublishedCompositeOf(_program.DisplayId)), _publishedEngine.State);

    /// <summary>
    /// The program graphic as a PNG, drawn by the same view the audience window draws. A wall board
    /// then gets the real fonts, palette colors, logos and made icons, and the page only downloads
    /// a new frame when the artwork or the published game changed.
    /// </summary>
    (byte[] Png, long Version)? WatchImageSnapshot(string? displayKey, string? layoutKey = null, int maxWidth = 0)
    {
        var display = ResolveWatchDisplay(displayKey);
        if (display is null) return null;
        // Camera Switch can route a camera straight to a display. The browser wall shows exactly
        // what the desktop audience window shows: that camera full-frame.
        if (CameraRouting.CameraFor(display.Id) is { } routedCamera
            && WatchCameraFrame(display.Id, routedCamera, maxWidth) is { } cameraFrame)
            return cameraFrame;
        // A multiview tile can name its own layout; otherwise show what the audience output is
        // actually sending, not the layout still being staged in the studio preview.
        var chosen = !string.IsNullOrWhiteSpace(layoutKey) ? _scorebug.FindLayout(layoutKey) : null;
        var layout = chosen is not null
            ? _automation.Effective(display.Id, chosen)
            : _automation.Effective(display.Id, _scorebug.PublishedCompositeOf(display.Id));
        var cacheKey = display.Id + "|" + (layoutKey ?? "") + "|" + Math.Max(0, maxWidth);
        var state = _publishedEngine.State;
        var signature = JsonSerializer.Serialize(layout) + "|" + GameEngine.StagedSignature(state);
        if (!_watchFrames.TryGetValue(cacheKey, out var cached) || !string.Equals(cached.Signature, signature, StringComparison.Ordinal))
        {
            _watchVersion++;
            cached = (signature, null, _watchVersion);
        }
        cached.Png ??= RenderProgramPng(layout, maxWidth);
        if (cached.Png is null) return null;
        _watchFrames[cacheKey] = cached;
        return (cached.Png, cached.Version);
    }

    /// <summary>The routed camera as a PNG for /watch, or null while it has no frame yet.</summary>
    (byte[] Png, long Version)? WatchCameraFrame(string displayId, int cameraIndex, int maxWidth)
    {
        if (CameraFeed.Get(cameraIndex).LastFrame is not { } frame) return null;
        var bucket = Environment.TickCount64 / 400;
        var key = $"{displayId}|{cameraIndex}|{Math.Max(0, maxWidth)}";
        if (_watchCameraFrames.TryGetValue(key, out var cached) && cached.Bucket == bucket)
            return (cached.Png, bucket * 100 + cameraIndex);
        try
        {
            BitmapSource source = frame;
            if (maxWidth > 0 && frame.PixelWidth > maxWidth)
            {
                var scale = (double)maxWidth / frame.PixelWidth;
                source = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
                source.Freeze();
            }
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var buffer = new MemoryStream();
            encoder.Save(buffer);
            var png = buffer.ToArray();
            _watchCameraFrames[key] = (bucket, png);
            return (png, bucket * 100 + cameraIndex);
        }
        catch { return null; }
    }

    /// <summary>Resolves /watch?display=2, a display id, or a display name; no key means this window's display.</summary>
    ScorebugDisplay? ResolveWatchDisplay(string? key)
    {
        if (_scorebug.Displays.Count == 0) return null;
        var fallback = _scorebug.FindDisplay(_program.DisplayId) ?? _scorebug.Displays[0];
        if (string.IsNullOrWhiteSpace(key)) return fallback;
        string clean;
        try { clean = Uri.UnescapeDataString(key).Trim(); }
        catch { clean = key.Trim(); }
        if (int.TryParse(clean, out var number) && number >= 1 && number <= _scorebug.Displays.Count)
            return _scorebug.Displays[number - 1];
        return _scorebug.FindDisplay(clean)
            ?? _scorebug.Displays.FirstOrDefault(display => string.Equals(display.Name, clean, StringComparison.OrdinalIgnoreCase))
            ?? fallback;
    }

    /// <summary>One off-screen render of the program layout, encoded as PNG for the browser.</summary>
    byte[]? RenderProgramPng(ScorebugLayout layout, int maxWidth = 0)
    {
        ScorebugCanvasView? view = null;
        try
        {
            // A 1280×720 layout rendered at 1280×720 looked soft on a wall board. Render at up to
            // three times the design size (capped at 4K wide), so the PNG has real pixels for a
            // large screen instead of a browser stretching the same small bitmap. Remote
            // multiview tiles ask for a small width: the phone renders them at tile size, and a
            // 4K PNG per tile every second was what made that wall lag.
            var scale = maxWidth > 0 ? 1 : Math.Clamp((int)Math.Ceiling(1920.0 / Math.Max(1, layout.Width)), 1, 3);
            if (layout.Width * scale > 3840) scale = 1;
            var width = Math.Max(1, layout.Width) * scale;
            var height = Math.Max(1, layout.Height) * scale;
            if (maxWidth > 0 && width > maxWidth)
            {
                height = Math.Max(1, (int)Math.Round(height * (double)maxWidth / width));
                width = maxWidth;
            }
            view = new ScorebugCanvasView(_scorebug, _engine,
                stateProvider: () => _publishedEngine.State, playback: null, layoutProvider: () => layout)
            {
                Width = width,
                Height = height
            };
            view.Measure(new Size(width, height));
            view.Arrange(new Rect(0, 0, width, height));
            view.UpdateLayout();
            RenderOptions.SetBitmapScalingMode(view, BitmapScalingMode.HighQuality);
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(view);
            bitmap.Freeze();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var buffer = new MemoryStream();
            encoder.Save(buffer);
            return buffer.ToArray();
        }
        catch { return null; }
        finally { view?.Dispose(); }
    }

    /// <summary>
    /// Looks for a newer installed build, then downloads, verifies and starts its installer. Only an
    /// installed copy checks; a folder build stays exactly as it is.
    /// </summary>
    async Task CheckForUpdatesAsync()
    {
        if (!_preferences.CheckForUpdates || !AppInfo.IsInstalled) return;
        var manifest = await UpdateChecker.CheckAsync(_preferences.UpdateFeedUrl);
        if (manifest is null) return;
        var shown = manifest.Label ?? manifest.Version;
        var detail = $"Version {shown} is ready (this build is {AppInfo.Release}). " +
                     (string.IsNullOrWhiteSpace(manifest.Notes) ? "Download and install it now?" : $"{manifest.Notes}\n\nDownload and install it now?");
        if (!ConfirmWindow.Ask(this, _preferences.Theme, "UPDATE AVAILABLE", detail, "Download and install")) return;
        StatusText.Text = $"UPDATING · downloading {shown}";
        var (path, error) = await UpdateChecker.DownloadAsync(manifest);
        if (path is null)
        {
            StatusText.Text = "UPDATE FAILED";
            NoticeWindow.Tell(this, "UPDATE FAILED", error ?? "The update could not be downloaded.", warning: true);
            return;
        }
        if (!UpdateChecker.Run(path))
        {
            StatusText.Text = "UPDATE COULD NOT START";
            NoticeWindow.Tell(this, "UPDATE COULD NOT START", $"The new version was downloaded to {path}, but Windows did not start the installer.", warning: true);
            return;
        }
        _closingAfterPrompt = true;
        Close();
    }

    void NewPanel_Click(object sender, RoutedEventArgs e) => OpenControlPanel();

    void Keybinds_Click(object sender, RoutedEventArgs e) => _panel.ShowKeybindsDialog();

    public void OpenControlPanel()
    {
        var panel = new GameControlWindow(_engine, _publishedEngine, _scorebug, PublishGameState, HasStagedGameState,
            SetLiveScoreClock, () => _liveScoreClock, _session, _preferences.Theme, _automation);
        panel.NewPanelRequested += OpenControlPanel;
        panel.Closed += (_, _) => _controlPanels.Remove(panel);
        panel.ApplyTheme(_preferences.Theme);
        panel.SetHintVisibility(_preferences.ShowHeadingHints);
        _controlPanels.Add(panel);
        App.ShowQuiet(panel);
    }

    /// <summary>True when the game data differs from what is on air, ignoring any layout choice.</summary>
    public bool HasStagedGameState() =>
        GameEngine.StagedSignature(_engine.State) != GameEngine.StagedSignature(_publishedEngine.State)
        || _session.PendingQuickMedia is not null;

    void SwapTeams_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new TeamSwitchWindow(_engine, _preferences.Theme) { Owner = this };
        ThemeManager.Apply(dialog, _preferences.Theme);
        dialog.ShowDialog();
    }

    void SportProfiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SportProfileWindow(_engine.Sports) { Owner = this };
        ThemeManager.Apply(dialog, _preferences.Theme);
        dialog.ShowDialog();
        var activeId = SportSelector.SelectedValue as string;
        _sportSync = true;
        try
        {
            RefreshSports();
            if (_engine.Sports.Find(activeId) is not null) SportSelector.SelectedValue = activeId;
        }
        finally { _sportSync = false; }
        if (!dialog.Changed) return;
        // The catalog was edited in place, so the console and any detached panel rebuild from it
        // now; only a new game re-reads the rules (timeouts, scoring buttons, period length).
        _panel.Refresh();
        foreach (var panel in _controlPanels.Where(p => p.IsVisible)) panel.Panel.Refresh();
        StatusText.Text = $"SPORT PROFILES SAVED · {_engine.Sport.Name} · start a new game to use the new rules";
    }

    void GameName_Changed(object sender, TextChangedEventArgs e)
    {
        if (_initializing || _gameNameSync) return;
        _engine.SetGameName(GameNameBox.Text);
    }

    void Sport_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || _sportSync || SportSelector.SelectedValue is not string id) return;
        // A sport switch starts a brand new game, so anything the old sport was tracking is about to
        // go. Say so plainly instead of deleting a period's worth of counts without a word.
        if (WarnOnSportSwitch && _engine.HasSportSpecificData())
        {
            var next = _engine.Sports.Find(id)?.Name ?? id;
            var detail = $"Switching to {next} starts a new game. The {_engine.Sport.Name} values this game is tracking — its counts, flags and figures — are cleared with it, along with the score, clocks and custom values. The roster library, sport profiles, media and your layouts stay.";
            if (!ConfirmWindow.Ask(this, _preferences.Theme, "SWITCH SPORT", detail, "Switch sport", destructive: true))
            {
                // Put the picker back on the sport being played; nothing has been touched yet.
                _sportSync = true;
                try { SportSelector.SelectedValue = _engine.State.SportId; }
                finally { _sportSync = false; }
                return;
            }
        }
        // A sport switch changes the sport, not the show: the artwork and the teams carry over.
        StartNewGame(id, announce: false, keepDesign: true);
        StatusText.Text = $"NEW {_engine.Sport.Name.ToUpperInvariant()} GAME";
    }

    /// <summary>
    /// The header's game button follows the game: End Game until the final, then Restart Game,
    /// which starts the same fixture over without losing the teams.
    /// </summary>
    void RefreshEndGameButton()
    {
        if (EndGameButton is null) return;
        // A clock-expired game can be final without its records being settled when automatic
        // records are off. Keep offering End Game in that state so the result can still be applied;
        // only a fully settled final becomes Restart Game.
        var final = _engine.State.GameEnded && _engine.State.RecordSettled;
        var content = final ? "Restart Game" : "End Game";
        if (!Equals(EndGameButton.Content, content)) EndGameButton.Content = content;
        EndGameButton.ToolTip = final
            ? "Start the same game over or undo the end: the score, clocks and game stats reset; the teams, their records and the design stay"
            : _engine.State.GameEnded
                ? "Add this final result to each team's record. A team with no record is left alone"
                : "Stop every clock, mark the game final and add the result to each team's record; Restart Game can undo an accidental end";
    }

    void NewGame_Click(object sender, RoutedEventArgs e)
    {
        // The sport and an optional fixture name are part of starting a game; the chooser also
        // states what a new game resets.
        var picker = new SportPickerWindow(_engine.Sports, _engine.State.SportId, _preferences.Theme) { Owner = this };
        if (picker.ShowDialog() != true || string.IsNullOrWhiteSpace(picker.SportId)) return;
        StartNewGame(picker.SportId, gameName: picker.GameName, templateId: picker.TemplateId);
    }

    /// <summary>
    /// Ends the game on command, for a game called before the clock expires. It stops every clock
    /// and adds the result to the records that are set; the confirmation says that plainly.
    /// </summary>
    void EndGame_Click(object sender, RoutedEventArgs e)
    {
        if (_engine.State.GameEnded && _engine.State.RecordSettled)
        {
            // A fully settled final restarts the same fixture instead of ending it a second time.
            // The score and clocks start over; the teams, their details and the design stay. The
            // secondary action undoes the final, so an accidental End Game is recoverable.
            var restart = ConfirmWindow.AskChoice(this, _preferences.Theme, "RESTART GAME",
                "Start the same game over, or undo the end and keep this final result. Undoing restores the score, clocks and records from just before End Game; starting fresh clears this game's score, clocks, period and stats while keeping the teams and design.",
                "Start fresh", "Undo end game");
            if (restart.SecondaryConfirmed)
            {
                // The end may have been recorded twice (the clock expiring, then the final record), so
                // this goes back to the last state where the game was still live rather than one step.
                if (_engine.UndoEndGame())
                {
                    StatusText.Text = "END GAME UNDONE · the clock, the down and the result are back";
                    AutoSave();
                }
                else StatusText.Text = "NOTHING TO UNDO · End Game could not be undone";
                return;
            }
            if (!restart.Confirmed) return;
            StartNewGame(_engine.State.SportId, announce: false, keepDesign: true, restart: true);
            StatusText.Text = "GAME RESTARTED · same teams, fresh score and clock";
            AutoSave();
            return;
        }
        // End Game is immediate: the Restart Game flow offers Undo for an accidental end.
        var homeRecord = _engine.State.HomeRecord;
        var awayRecord = _engine.State.AwayRecord;
        var wasSettled = _engine.State.RecordSettled;
        if (!_engine.EndGame())
        {
            StatusText.Text = "GAME ENDED · start a New Game to play again";
            return;
        }
        StatusText.Text = _engine.State.ClockMessage == GameClockMessage.EndOfRegulation
            ? "TIED · END OF REG. · advance to overtime, or choose a tie period in Preferences"
            : homeRecord != _engine.State.HomeRecord || awayRecord != _engine.State.AwayRecord
                ? "GAME ENDED · team records updated"
                : wasSettled ? "GAME ENDED · records were already updated" : "GAME ENDED · no team records were set";
        // Keep the final state in the recovery point immediately, not at the next autosave tick.
        AutoSave();
    }

    /// <summary>
    /// A new game resets every piece of game state and takes the audience output with it, so nothing
    /// from the previous game survives on air. Operator settings that are not part of a game — sport
    /// profiles, keybinds, preferences, the media library and the scorebug design — are untouched.
    /// </summary>
    public void StartNewGame(string sportId, bool announce = true, bool keepDesign = false, bool restart = false, string? gameName = null, string? templateId = null)
        => WithoutLayoutTransitions(() => StartNewGameCore(sportId, announce, keepDesign, restart, gameName, templateId));

    void StartNewGameCore(string sportId, bool announce = true, bool keepDesign = false, bool restart = false, string? gameName = null, string? templateId = null)
    {
        _autoHornReady = false;
        // keepDesign is the sport switch: the teams, their rosters and the scorebug layout stay.
        if (restart)
        {
            // A restart keeps the fixture and the design; only the game itself starts over.
            if (!_engine.RestartGame()) return;
            ReplayBoothHistory.Reset();
        }
        else
        {
            _engine.NewGame(sportId, keepTeamIdentity: keepDesign);
            ReplayBoothHistory.Reset();
            // New games carry the optional name typed in the sport picker. A restart keeps the
            // fixture's existing name; only a genuinely new game clears or replaces it.
            _engine.SetGameName(gameName);
        }
        ReplayBoothHistory.Sample(_engine.State);
        _projectPath = null;
        _startNewAutosavePoint = true;
        _savedStateJson = _engine.ExportJson();
        _preferences.LastSport = sportId;
        try { PreferencesStore.Save(_preferences); } catch { }
        // A new game really starts over: one factory layout and no folder/playlist organisation.
        // Imported media files stay in the library; the game's design and shelves begin blank.
        if (!keepDesign) _scorebug.ResetToDefault(templateId);
        _savedDesignJson = DesignJson();
        _program.Sync();
        SyncDisplayPicker();
        if (!restart) _session.ResetOrganization();
        if (!restart) MediaControl.ResetView();
        if (!restart) foreach (var panel in _controlPanels.Where(panel => panel.IsVisible)) panel.Media.ResetView();
        ResetOutputToCurrentGame();
        RefreshLayoutIndicators();
        _macroDock?.RefreshView(force: true);
        if (announce) StatusText.Text = $"NEW {_engine.Sport.Name.ToUpperInvariant()} GAME";
        try { _collab?.NotifyLocalChange(); } catch { }
    }

    /// <summary>
    /// Puts the published copy (preview and audience output) on the same fresh state and takes any
    /// cued clip off the scorebug, so a new game really is a blank slate on air.
    /// </summary>
    void ResetOutputToCurrentGame()
    {
        _publishedEngine.LoadFromState(_engine.CloneState());
        // Rebuild, not refresh: a new game gets brand-new visuals, so no score, down, possession
        // or last video frame can be carried over from the game before it.
        RebuildPreview();
        _audience?.Refresh();
        foreach (var output in _outputs) { output.Publish(); output.Rebuild(); }
        _panel.Refresh();
        // Take the cued clip off the scorebug last, so a media hiccup cannot block the game reset.
        _session.Stop();
    }

    bool LoadGame(string path) => WithoutLayoutTransitions(() => LoadGameCore(path));

    bool LoadGameCore(string path)
    {
        _autoHornReady = false;
        // Opening a game replaces the show: a clip or live source left over from the previous game
        // must not keep playing underneath the loaded one.
        _session.Stop();
        try
        {
            var design = _engine.Load(path, out var venue);
            // A file written by an older build has no design; the current scorebug then stays as it
            // is rather than being replaced by a factory layout.
            if (design is not null) _scorebug.ApplyDocument(design);
            // A current file carries the venue too. An older one has none, and then this desk's
            // venue is left exactly as the operator has it rather than being blanked.
            if (venue is not null)
            {
                _venue.Store.Replace(venue);
                try { _venueControl.Hub.EnsureListeners(_venue.Store.State.Devices); } catch { }
            }
            ApplySavedQuickButtons();
            _projectPath = path;
            _startNewAutosavePoint = true;
            // Point the picker at the loaded sport without letting that look like a sport change,
            // which would start a brand new game and throw the loaded one away.
            _sportSync = true;
            try
            {
                RefreshSports();
                SportSelector.SelectedValue = _engine.State.SportId;
            }
            finally { _sportSync = false; }
            _publishedEngine.LoadFromState(_engine.CloneState());
            _program.Sync();
            SyncDisplayPicker();
            // Rebuild, not refresh: visuals made before this game was read (for example a logo
            // element built while the teams had no crests) must take the loaded values.
            RebuildPreview();
            foreach (var output in _outputs) output.Rebuild();
            _macroDock?.RefreshView(force: true);
            _savedStateJson = _engine.ExportJson();
            _savedDesignJson = DesignJson();
            StatusText.Text = $"GAME LOADED · {System.IO.Path.GetFileName(path)}";
            // Opening/importing a game changes every shared part at once; send it to the peers now.
            try { _collab?.NotifyLocalChange(); } catch { }
            return true;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"COULD NOT OPEN GAME · {ex.Message}";
            return false;
        }
    }

    // ---------- output ----------
    void Output_Click(object sender, RoutedEventArgs e) => OpenOutputWindow();

    void Annotate_Click(object sender, RoutedEventArgs e) => OpenOutputWindow(annotations: true);

    AnnotationBoard BoardFor(string displayId)
    {
        if (_annotationBoards.TryGetValue(displayId, out var board)) return board;
        var seconds = PreferencesStore.Load().AnnotationFadeSeconds;
        var hold = seconds <= 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(Math.Clamp(seconds, 0.5, 10));
        board = new AnnotationBoard(hold);
        _annotationBoards[displayId] = board;
        return board;
    }

    /// <summary>
    /// Asks which display this audience window is for, then opens a brand-new window for it. With
    /// only one display there is nothing to ask, so the question is skipped. Annotation reuses an
    /// audience window already open for that display, and mirrors its strokes to every other output
    /// on the same display, so the pen is genuinely on the audience picture.
    /// </summary>
    public OutputWindow? OpenOutputWindow(string? displayId = null, bool annotations = false)
    {
        if (displayId is null)
        {
            if (_scorebug.Displays.Count == 1) displayId = _scorebug.Displays[0].Id;
            else
            {
                displayId = annotations
                    ? DisplayPickerWindow.Ask(this, _scorebug, _preferences.Theme, _program.DisplayId,
                        title: "Telestrator Window",
                        heading: "Which display are you drawing on?",
                        detail: "The pen and highlighter appear on this display's audience picture. Opening the Telestrator Window again reuses an output already showing that display.",
                        confirm: "Open Telestrator Window")
                    : DisplayPickerWindow.Ask(this, _scorebug, _preferences.Theme, _program.DisplayId);
                if (displayId is null) return null;
            }
        }
        var board = BoardFor(displayId);
        if (annotations)
        {
            // Reuse any audience output for this display, even if it was minimised or hidden, so
            // opening the Telestrator never replaces or closes the window on the projector.
            var existing = _outputs.FirstOrDefault(output =>
                string.Equals(output.DisplayId, displayId, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                board.Open();
                foreach (var other in _outputs.Where(output => !ReferenceEquals(output, existing)
                    && string.Equals(output.DisplayId, displayId, StringComparison.OrdinalIgnoreCase)))
                {
                    if (other.WindowState == WindowState.Minimized) other.WindowState = WindowState.Normal;
                    if (!other.IsVisible) other.Show();
                    other.ShowAudienceInk();
                }
                if (!existing.IsVisible) existing.Show();
                if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
                existing.OpenAnnotationTools();
                App.ActivateQuiet(existing);
                return existing;
            }
        }
        var output = new OutputWindow(_publishedEngine, _scorebug, _preferences.Theme, _playback, displayId, _automation, annotations, board, _venue.Store);
        _outputs.Add(output);
        output.Closed += (_, _) => _outputs.Remove(output);
        App.ShowQuiet(output);
        if (string.Equals(displayId, _program.DisplayId, StringComparison.OrdinalIgnoreCase))
            output.PrepareTransition(_program.Layout);
        if (annotations)
        {
            foreach (var other in _outputs.Where(candidate => !ReferenceEquals(candidate, output) && candidate.IsVisible
                && string.Equals(candidate.DisplayId, displayId, StringComparison.OrdinalIgnoreCase)))
                other.ShowAudienceInk();
        }
        else if (board.IsOpen)
        {
            output.ShowAudienceInk();
        }
        // Cascade each new window instead of stacking it exactly on top of the last one, so every
        // output opened this session stays visibly on screen. Position is only known after Show.
        var step = 32 * (_outputs.Count - 1);
        if (step > 0)
        {
            output.WindowStartupLocation = WindowStartupLocation.Manual;
            output.Left += step;
            output.Top += step;
        }
        App.ActivateQuiet(output);
        if (_liveScoreClock) output.UpdateLiveScoreClock(_engine.State);
        else output.RefreshDisplay();
        return output;
    }

    void SetLiveScoreClock(bool enabled)
    {
        _liveScoreClock = enabled;
        // One Live state for the whole show: the console switch, the stats desk and the saved
        // preference cannot drift apart, whichever one the operator presses.
        _engine.PlayerStatsLive = enabled;
        _preferences.RosterStatsLive = enabled;
        PreferencesStore.RosterStatsLive = enabled;
        // Save a fresh reading of the file, so a Live press never writes back an older copy of the
        // media or roster settings this window happens to hold.
        try { PreferencesStore.Save(PreferencesStore.Load()); } catch { }
        foreach (var panel in _controlPanels) panel.SyncLiveState(enabled);
        _panel.SyncLiveState(enabled);
        // The macro board mirrors the same switch, so a press on any panel relabels every copy.
        _macroDock?.SyncLiveState(enabled);
        if (enabled)
        {
            // Going live means "put what is waiting on air", including staged roster readings.
            _engine.PublishStagedPlayers();
            PublishLiveValues();
        }
    }

    void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (_engine.Undo())
        {
            StatusText.Text = "UNDONE · the last action was taken back";
            // A macro or roster edit is part of the same history, so the board and the stats desk
            // have to show the restored values rather than the ones they were holding.
            _macroDock?.RefreshView();
            RosterControl.RefreshView();
            AutoSave();
        }
        SyncHistory();
    }

    void Redo_Click(object sender, RoutedEventArgs e)
    {
        if (_engine.Redo())
        {
            StatusText.Text = "REDONE · the action was put back";
            _macroDock?.RefreshView();
            RosterControl.RefreshView();
            AutoSave();
        }
        SyncHistory();
    }

    /// <summary>Greys a history button out when there is nothing to step to.</summary>
    void SyncHistory()
    {
        UndoButton.IsEnabled = _engine.CanUndo;
        RedoButton.IsEnabled = _engine.CanRedo;
    }

    void EngineChanged()
    {
        SyncHistory();
        // The Replay Booth maps a recorded frame back to the game and play clocks that were showing
        // when it happened. Sample here, on the same UI thread as every clock tick and correction.
        ReplayBoothHistory.Sample(_engine.State);
        CheckAutoHorns();
        // New Series can ask to go on air by itself; publish the whole staged state in that case.
        var publishRequested = _engine.TakePublishRequest();
        // A macro step that did not bypass Update Output owns the output until the operator
        // publishes. Consume a queued publish request, but do not let it jump the hold.
        if (_engine.MacroOutputHold) return;
        if (publishRequested) { PublishGameState(); return; }
        if (_liveScoreClock) PublishLiveValues();
    }

    /// <summary>
    /// The clock ticks and the hardware feed both raise Changed. Arm each expiry only while its
    /// clock was running, so loading a game at 0:00 or typing 0 into a stopped clock is silent.
    /// </summary>
    void CheckAutoHorns()
    {
        var state = _engine.State;
        if (!_autoHornReady)
        {
            _autoHornReady = true;
            _lastGameClock = state.ClockSeconds;
            _lastPlayClock = state.PlayClockSeconds;
            _lastGameClockRunning = state.ClockRunning;
            _lastPlayClockRunning = state.PlayClockRunning;
            return;
        }

        var gameExpired = _preferences.HornOnGameClockZero
            && !state.ClockCountsUp
            && state.ClockSeconds == 0
            && _lastGameClock > 0
            && _lastGameClockRunning
            && !state.ClockRunning;
        var playExpired = _preferences.HornOnPlayClockZero
            && state.PlayClockSeconds == 0
            && _lastPlayClock > 0
            && _lastPlayClockRunning
            && !state.PlayClockRunning;
        if (gameExpired || playExpired)
            HornPlayer.Play(_preferences.HornSound, _preferences.HornCustomPath);

        _lastGameClock = state.ClockSeconds;
        _lastPlayClock = state.PlayClockSeconds;
        _lastGameClockRunning = state.ClockRunning;
        _lastPlayClockRunning = state.PlayClockRunning;
    }

    void PublishLiveValues()
    {
        if (_engine.MacroOutputHold) return;
        // A connected console owns down and distance as well as the score and clocks, so an
        // operator's recall of the console's last down has to ride the same live path as the
        // console's own frames. Without this the audience kept the wrong down.
        if (_engine.HardwareControlled)
        {
            _publishedEngine.UpdateLiveController(_engine.State);
            _publishedEngine.UpdateLiveScoreClock(_engine.State);
            _preview?.Refresh();
            foreach (var output in _outputs.Where(o => o.IsVisible))
            {
                output.UpdateLiveController(_engine.State);
                output.UpdateLiveScoreClock(_engine.State);
            }
            return;
        }
        if (!_publishedEngine.UpdateLiveScoreClock(_engine.State)) return;
        _preview?.Refresh();
        foreach (var output in _outputs.Where(o => o.IsVisible)) output.UpdateLiveScoreClock(_engine.State);
    }

    // Talkback: the click opens the window, and holding the top-row button talks to the room.
    // Letting go returns the programme mix at once, so there is no state to clear on air.
    void Talkback_Click(object sender, RoutedEventArgs e) => TalkbackWindow.Open();

    void Talkback_Down(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        TalkbackWindow.Push(true);
        TalkbackButton.CaptureMouse();
        e.Handled = true;
    }

    void Talkback_Up(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        TalkbackButton.ReleaseMouseCapture();
        TalkbackWindow.Push(false);
        e.Handled = true;
    }

    // LostMouseCapture carries a plain EventArgs on some elements; a separate overload keeps the
    // XAML binding valid without casting a mouse event that is not there.
    void Talkback_Up(object sender, EventArgs e) => TalkbackWindow.Push(false);

    void GameReport_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "HTML game report (*.html)|*.html", DefaultExt = "html", FileName = $"{_engine.State.HomeAbbreviation}-{_engine.State.AwayAbbreviation}-report" };
        if (dialog.ShowDialog() != true) return;
        // The report carries every player on every roster, including the ones who never touched the
        // ball, so a zero is printed rather than an empty table.
        File.WriteAllText(dialog.FileName, GameReport.Build(_engine.State, RosterStore.Book.Rosters));
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dialog.FileName) { UseShellExecute = true });
        StatusText.Text = "GAME REPORT EXPORTED";
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Filter = "ScorePlus Game (*.spg)|*.spg|JSON (*.json)|*.json",
            DefaultExt = "spg",
            FileName = GameFiles.SuggestedFileName(_engine.State.GameName)
        };
        if (dialog.ShowDialog() != true) return;
        SaveGameTo(dialog.FileName);
    }

    /// <summary>Copies the live quick buttons into the game state so they travel with the save.</summary>
    void CaptureQuickButtons()
    {
        // A macro edit is part of the game too. Commit the visible editor before writing the file,
        // otherwise a name, color or step added since the last Save macro would be left behind.
        _macroDock?.CommitPendingEdits();
        var preferences = PreferencesStore.Load();
        _engine.State.QuickLayouts = (preferences.QuickLayouts ?? []).Select(binding => new SavedQuickLayout
        {
            Label = binding.Label,
            DisplayId = binding.DisplayId,
            LayoutId = binding.LayoutId
        }).ToList();
        _engine.State.QuickMedia = (preferences.QuickMedia ?? []).Select(binding => new SavedQuickMedia
        {
            Label = binding.Label,
            Path = binding.Path
        }).ToList();
        _engine.State.QuickButtonsSaved = true;
    }

    /// <summary>Restores the quick buttons a loaded game carried, and refreshes both bars.</summary>
    void ApplySavedQuickButtons()
    {
        var layouts = _engine.State.QuickLayouts ?? [];
        var media = _engine.State.QuickMedia ?? [];
        // A save from before this feature carries neither list; keep the operator's current buttons.
        if (!_engine.State.QuickButtonsSaved && layouts.Count == 0 && media.Count == 0) return;
        var preferences = PreferencesStore.Load();
        preferences.QuickLayouts = layouts.Select(binding => new QuickLayoutBinding
        {
            Label = binding.Label,
            DisplayId = binding.DisplayId,
            LayoutId = binding.LayoutId
        }).ToList();
        preferences.QuickMedia = media.Select(binding => new QuickMediaBinding
        {
            Label = binding.Label,
            Path = binding.Path
        }).ToList();
        PreferencesStore.Save(preferences);
        _preferences.QuickLayouts = preferences.QuickLayouts;
        _preferences.QuickMedia = preferences.QuickMedia;
        _quickLayouts?.Refresh();
        _quickMedia?.Refresh();
    }

    /// <summary>Writes the game and remembers that this is now the saved state.</summary>
    bool SaveGameTo(string path)
    {
        try
        {
            // The game travels with its screens: every display, every layout and what each one has
            // on air, so opening the file puts the show back exactly where it was left.
            CaptureQuickButtons();
            // The venue is its own document, but a save should never leave half a show behind:
            // every device, fixture, light cue, moment and zone edited since the last save is
            // written at the same time as the game.
            try { _venueControl.Save(); } catch { }
            // The venue rides in the file as well, so opening this game on another machine brings
            // its devices, light and sound cues, moments, zones, boards, timecode and integrations.
            _engine.Save(path, _scorebug.ExportDocument(), _venue.Store.State);
            _projectPath = path;
            _savedStateJson = _engine.ExportJson();
            _savedDesignJson = DesignJson();
            StatusText.Text = $"GAME SAVED · {System.IO.Path.GetFileName(path)}";
            try { _collab?.NotifyLocalChange(); } catch { }
            return true;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"COULD NOT SAVE GAME · {ex.Message}";
            return false;
        }
    }

    bool HasUnsavedChanges() =>
        (_savedStateJson is not null && _savedStateJson != _engine.ExportJson())
        || (_savedDesignJson is not null && _savedDesignJson != DesignJson());

    /// <summary>A comparable snapshot of the design, for the unsaved-changes check.</summary>
    string DesignJson() => System.Text.Json.JsonSerializer.Serialize(_scorebug.ExportDocument());

    /// <summary>Saves to the game's own file, or asks for one when the game has never been saved.</summary>
    bool SaveBeforeClosing()
    {
        if (!string.IsNullOrWhiteSpace(_projectPath)) return SaveGameTo(_projectPath);
        var dialog = new SaveFileDialog
        {
            Filter = "ScorePlus Game (*.spg)|*.spg|JSON (*.json)|*.json",
            DefaultExt = "spg",
            FileName = GameFiles.SuggestedFileName(_engine.State.GameName)
        };
        return dialog.ShowDialog() == true && SaveGameTo(dialog.FileName);
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // Make pending macro edits visible to the unsaved-changes check. A close prompt can then
        // offer to save them instead of silently dropping the operator's last macro change.
        if (!_closingAfterPrompt) _macroDock?.CommitPendingEdits();
        if (PromptOnExit && _gameStarted && !_closingAfterPrompt && HasUnsavedChanges())
        {
            e.Cancel = true;
            var detail = "You have changes that are not in a saved game file. Autosave keeps a recovery point every few seconds, but the .spg on disk is out of date. Save it before closing?";
            var choice = UnsavedChangesWindow.Ask(this, _preferences.Theme, detail);
            if (choice == UnsavedChoice.Cancel) return;
            if (choice == UnsavedChoice.Save && !SaveBeforeClosing()) return;
            _closingAfterPrompt = true;
            // WPF forbids Close/ShowDialog while the closing event is still running. Re-post the
            // close once this cancellation has fully finished, so Discard really exits.
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Close));
            return;
        }
        base.OnClosing(e);
    }

    /// <summary>
    /// Opens a multiview wall from Control Room: every camera live, with the replay preview
    /// beside it. Each request opens its own wall, so an operator can keep one wall on previews
    /// and another on cameras at the same time. The room owns every wall and closes them all.
    /// </summary>
    void OpenMultiviewWindow(Window? owner = null)
    {
        // A wall change travels to the other machines through the node state message, which
        // carries the wall text. One subscription for every wall this room opens.
        if (!_wallSyncHooked)
        {
            _wallSyncHooked = true;
            MultiviewWindow.WallChanged += _nodes.PublishWall;
        }
        var wall = new MultiviewWindow(_session, _preferences, _scorebug, _engine, _publishedEngine, _program, _automation, _playback)
            { Owner = owner ?? this };
        _multiviews.Add(wall);
        wall.Closed += (_, _) => _multiviews.Remove(wall);
        App.ShowQuiet(wall);
    }

    void Open_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { DefaultExt = "spg", Filter = "ScorePlus Game (*.spg)|*.spg|Scoreboard Game (*.scoreboard;*.json)|*.scoreboard;*.json|All files (*.*)|*.*" };
        if (dialog.ShowDialog() != true) return;
        LoadGame(dialog.FileName);
    }

    // ---------- lifecycle ----------
    void AutoSave()
    {
        var minutes = _preferences.AutosaveMinutes;
        if (minutes <= 0)
        {
            AutosaveText.Text = "AUTOSAVE OFF";
            return;
        }

        var now = DateTime.Now;
        // A new game gets its own recovery point straight away. After that the operator's chosen
        // interval decides when the next point is written.
        if (!_startNewAutosavePoint && _lastAutosaveAt != default
            && now - _lastAutosaveAt < TimeSpan.FromMinutes(minutes)) return;

        try
        {
            CaptureQuickButtons();
            AutosaveStore.Save(_engine, _startNewAutosavePoint, _scorebug.ExportDocument());
            _startNewAutosavePoint = false;
            _lastAutosaveAt = now;
            AutosaveText.Text = $"AUTOSAVED {now:HH:mm:ss}";
        }
        catch (Exception ex) { StatusText.Text = $"AUTOSAVE WARNING · {ex.Message}"; }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        // A locked desk must not answer a keybind either: the overlay covers the console, but a
        // window-level shortcut would still change the game behind it while nobody is watching.
        if (_operatorLocked)
        {
            base.OnPreviewKeyDown(e);
            return;
        }
        // Enter settles whatever is being typed and leaves the window open. There is no default
        // button on this window, so without this an Enter in a field would do nothing at all.
        if (key == Key.Enter && Keyboard.FocusedElement is TextBox box && !box.AcceptsReturn)
        {
            Keyboard.ClearFocus();
            e.Handled = true;
            return;
        }
        if (_panel.TryHandleKey(key, Keyboard.Modifiers)) { e.Handled = true; return; }
        // One key logs the current live play from anywhere on the console, except while typing.
        if (key == Key.F9 && Keyboard.Modifiers == ModifierKeys.None && Keyboard.FocusedElement is not TextBox)
        {
            LogLivePlay();
            e.Handled = true;
            return;
        }
        base.OnPreviewKeyDown(e);
    }

    void LeagueCloud_Click(object sender, RoutedEventArgs e)
    {
        if (_leagueCloud is null) return;
        var dialog = new LeagueCloudWindow(_leagueCloud, _preferences, _scorebug, _program, _engine) { Owner = this };
        dialog.ShowDialog();
        _leagueCloud.ApplySettings();
    }

    void Ticker_Click(object sender, RoutedEventArgs e)
    {
        if (_leagueCloud is null) return;
        new TickerWindow(_engine, _leagueCloud) { Owner = this }.ShowDialog();
    }

    protected override void OnClosed(EventArgs e)
    {
        // Every timer belongs to this window. Leaving one running after the window is gone is a
        // common reason a WPF process stays in Task Manager, so stop them before tearing anything
        // else down.
        _timer.Stop();
        _autosave.Stop();
        _meterTimer.Stop();
        _redundancyTimer.Stop();
        _dataDock.Stop();
        try { if (_gameStarted) AutoSave(); } catch { }

        // Each cleanup is independent: one native media or capture component failing must not skip
        // the rest and leave the process behind.
        try { _engine.Changed -= Refresh; _engine.Changed -= EngineChanged; } catch { }
        try { _leagueCloud?.Dispose(); } catch { }
        try { _hardware.Dispose(); } catch { }
        try { GameDayBridgeRuntime.Current?.Dispose(); } catch { }
        try { VenueRedundancyRuntime.Current?.Dispose(); } catch { }
        try { _boards.Dispose(); } catch { }
        try { HornPlayer.Stop(); } catch { }
        try { _remote?.Dispose(); } catch { }
        try { _nodes.Dispose(); } catch { }
        try { _automation.Dispose(); } catch { }
        try { _booth.Dispose(); } catch { }
        try { _program.Dispose(); } catch { }
        try { _preview?.Dispose(); } catch { }
        try { if (ReviewHub.Current is { } reviewHub) ReviewHub.Detach(reviewHub); } catch { }
        try { _cutupsWindow?.Close(); } catch { }
        try { _session.Dispose(); } catch { }
        foreach (var panel in _controlPanels.ToArray()) try { panel.Close(); } catch { }
        foreach (var wall in _multiviews.ToArray()) try { wall.Close(); } catch { }
        if (_wallSyncHooked) try { MultiviewWindow.WallChanged -= _nodes.PublishWall; } catch { }
        foreach (var output in _outputs.ToArray()) try { output.Close(); } catch { }
        try { _log?.Close(); } catch { }
        _annotationBoards.Clear();
        base.OnClosed(e);
    }
}
