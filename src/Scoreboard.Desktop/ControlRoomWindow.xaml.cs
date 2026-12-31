using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// The room behind the operator console: a map of the surfaces that make up a show. Display
/// Studio, Content Studio, Live Switch, Live Clips, Live Channel, the Replay Booth and the
/// Multiview open here; Show and Venue are launched from the same map instead of living as tabs,
/// so every surface keeps its own window and chrome.
/// </summary>
public partial class ControlRoomWindow : Window
{
    readonly ScorebugCatalog _catalog;
    readonly GameEngine _engine;
    readonly VenueEngine _venue;
    readonly MediaPlayback? _playback;
    readonly AutomationRuntime? _automation;
    readonly string _theme;
    readonly Action<Window>? _openShow;
    readonly Action<Window>? _openVenue;
    readonly NodeService? _nodes;
    readonly MediaSession? _session;
    readonly ReplayBoothController? _booth;
    readonly Action<Window>? _openMultiview;
    readonly Action? _openVenueControl;
    readonly OperationsStore? _operations;
    readonly Func<IReadOnlyList<string>>? _showFiles;
    readonly CollabLink? _collaboration;
    readonly Action? _openReviewLibrary;
    readonly Action? _openSwitcherConsole;
    readonly LeagueOpsStore? _leagueOps;
    readonly BroadcastHeadend _headend = BroadcastHeadend.Shared;
    ScorebugEditorWindow? _displayStudio;
    ContentStudioWindow? _contentStudio;
    LiveSwitchWindow? _liveSwitch;
    LiveClipsWindow? _liveClips;
    LiveChannelWindow? _liveChannel;
    LiveBookWindow? _liveBook;
    GraphicsOutputWindow? _graphics;
    CameraSwitchWindow? _cameraSwitch;
    ReplaySwitchWindow? _replaySwitch;
    FeedManagerWindow? _feedManager;
    MotionMakerWindow? _animationMaker;
    MotionMakerWindow? _transitionMaker;
    OperationsWindow? _operationsWindow;
    BroadcastCoreWindow? _broadcastCore;
    VenueCanvasWindow? _venueCanvas;
    ShowControlWindow? _showControl;
    GameDayBridgeWindow? _gameDayBridge;
    VenueSafetyWindow? _venueSafety;
    VenueRedundancyWindow? _venueRedundancy;
    LeagueOpsWindow? _leagueOpsWindow;
    Window? _ownerWindow;
    WindowState? _ownerState;

    public ControlRoomWindow(ScorebugCatalog catalog, GameEngine engine, MediaPlayback? playback = null,
        AutomationRuntime? automation = null, string theme = "Dark", VenueEngine? venue = null,
        Action<Window>? openShow = null, Action<Window>? openVenue = null, NodeService? nodes = null,
        MediaSession? session = null, ReplayBoothController? booth = null, Action<Window>? openMultiview = null,
        Action? openVenueControl = null, OperationsStore? operations = null,
        Func<IReadOnlyList<string>>? showFiles = null, CollabLink? collaboration = null,
        Action? openReviewLibrary = null, Action? openSwitcherConsole = null,
        LeagueOpsStore? leagueOps = null)
    {
        InitializeComponent();
        _catalog = catalog;
        _engine = engine;
        _playback = playback;
        _automation = automation;
        _theme = theme;
        _venue = venue ?? new VenueEngine(catalog, engine);
        _openShow = openShow;
        _openVenue = openVenue;
        _nodes = nodes;
        _session = session;
        _booth = booth;
        _openMultiview = openMultiview;
        _openVenueControl = openVenueControl;
        _operations = operations;
        _showFiles = showFiles;
        _collaboration = collaboration;
        _openReviewLibrary = openReviewLibrary;
        _openSwitcherConsole = openSwitcherConsole;
        _leagueOps = leagueOps;

        Loaded += (_, _) =>
        {
            _ownerWindow = Owner;
            _ownerState = _ownerWindow?.WindowState;
        };
        Closing += (_, e) => { if (!e.Cancel) Owner = null; };
        ThemeManager.Apply(this, theme);
        _catalog.Changed += Changed;
        _engine.Changed += Changed;
        _venue.Changed += Changed;
        PreviewSync.Changed += Changed;
        Refresh();
        Closed += (_, _) =>
        {
            PreviewSync.Changed -= Changed;
            _catalog.Changed -= Changed;
            _engine.Changed -= Changed;
            _venue.Changed -= Changed;
            _displayStudio?.Close();
            _contentStudio?.Close();
            _liveSwitch?.Close();
            _liveClips?.Close();
            _liveChannel?.Close();
            _liveBook?.Close();
            _graphics?.Close();
            _cameraSwitch?.Close();
            _replaySwitch?.Close();
            _feedManager?.Close();
            _animationMaker?.Close();
            _transitionMaker?.Close();
            _operationsWindow?.Close();
            _broadcastCore?.Close();
            _venueCanvas?.Close();
            _showControl?.Close();
            _gameDayBridge?.Close();
            _venueSafety?.Close();
            _venueRedundancy?.Close();
            _leagueOpsWindow?.Close();
            Dispatcher.BeginInvoke(new Action(RestoreOwnerIfMinimized));
        };
    }

    /// <summary>Closing the room must leave the console visible, not minimized behind it.</summary>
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
        var display = _catalog.ActiveDisplay;
        var program = display.Layouts.ElementAtOrDefault(Math.Clamp(display.PublishedIndex, 0, display.Layouts.Count - 1));
        var enabledChannels = _venue.State.Channels.Count(channel => channel.Enabled);
        EventBadge.Text = $"{_engine.State.Events.Count} EVENTS";
        OnAirBadge.Text = $"{enabledChannels} CHANNELS";
        DisplayStatus.Text = $"{display.Layouts.Count} layouts · editing {display.Name}";
        ContentStatus.Text = $"{_catalog.Brand.Name} · {_catalog.Storyboard.Scenes.Count} storyboard scenes";
        ShowStatus.Text = $"{_engine.State.Macros.Count} macros · {_engine.State.Cues.Count} cues";
        var channel = display.Broadcast ?? new BroadcastProfile();
        SwitchStatus.Text = $"{program?.Name ?? "nothing"} · {channel.Standard} channel";
        var fill = _venue.State.Broadcast.Destinations.FirstOrDefault(destination => destination.Kind == BroadcastDestinationKind.FillKey);
        var clips = _session?.Library.Count(entry => entry.IsVideo && !entry.IsCamera) ?? 0;
        var cameras = _session?.Library.Count(entry => entry.IsCamera) ?? 0;
        ClipsStatus.Text = $"{clips} clips · {cameras} cameras · fill+key {(fill is null ? "not configured" : _headend.ViewerCount(fill.Id) + " viewers")}";
        ReplayStatus.Text = _booth is null ? "no replay controller" : $"{_booth.Cameras.Count} replay cameras · mark in/out";
        ChannelStatus.Text = $"{enabledChannels} channels · {_engine.State.Events.Count} events";
        VenueStatus.Text = $"{_catalog.Displays.Count} displays · {_venue.State.Playlists.Count} playlists · {_venue.State.Schedules.Count} schedules";
        if (FindName("VenueControlStatus") is TextBlock venueControlStatus)
            venueControlStatus.Text = $"{_venue.State.Devices.Count} devices · {_venue.State.Moments.Count} moments · {_venue.State.Priority.Banner(DateTimeOffset.Now)}";
        var stream = _venue.State.Broadcast.Destinations.FirstOrDefault(destination => destination.Kind == BroadcastDestinationKind.Stream);
        GraphicsStatus.Text = fill is null ? "no fill + key destination" : $"{fill.Raster.Label} · {(fill.IsLive ? "live" : fill.StateLabel.ToLowerInvariant())}";
        StudioStatus.Text = stream is null ? "no stream destination"
            : $"{stream.Provider} · {(stream.DisplayId.Length > 0 ? _catalog.FindDisplay(stream.DisplayId)?.Name ?? "assigned display" : "venue programme")}";
        CameraSwitchStatus.Text = $"{cameras} cameras · Fill A / Fill B";
        ReplaySwitchStatus.Text = _booth is null ? "replay booth not open" : $"Fill A / Fill B · source per fill";
        if (FindName("FeedManagerStatus") is TextBlock feedStatus)
        {
            var feedStore = FeedManagerStore.Load();
            var sources = feedStore.AllSourceNames(_session, PreferencesStore.Load(), _catalog);
            feedStatus.Text = $"{feedStore.Feeds.Count} feeds · {sources.Count} sources · {(feedStore.ProgramOnAir && feedStore.ActiveProgramSource.Length > 0 ? $"PGM {feedStore.ActiveProgramSource}" : "PGM off")}";
        }
        MultiviewStatus.Text = $"{cameras} cameras · preview, audience, replay";
        AnimationStatus.Text = $"{_catalog.Animations.Count} saved animation{(_catalog.Animations.Count == 1 ? "" : "s")}";
        TransitionStatus.Text = $"{_catalog.Transitions.Count} saved transition{(_catalog.Transitions.Count == 1 ? "" : "s")}";
        if (FindName("OperationsStatus") is TextBlock operationsStatus)
            operationsStatus.Text = _operations is null ? "not attached"
                : _operations.State.Rehearsal.Enabled ? _operations.State.Rehearsal.Banner
                : FailoverRules.StateLabel(_operations.State.Cluster, _operations.State.Failover.MachineName,
                    DateTimeOffset.Now, _operations.State.Failover.Enabled)
                  + $" · {_operations.State.Rollouts.Count} rollouts";
        if (FindName("ReviewStatus") is TextBlock reviewStatus)
        {
            var review = ReviewHub.Current?.Snapshot();
            reviewStatus.Text = review is null ? "review hub not attached"
                : $"{review.Plays.Count} play{(review.Plays.Count == 1 ? "" : "s")} · "
                  + $"{review.Cutups.Count} cutup{(review.Cutups.Count == 1 ? "" : "s")} · "
                  + $"{review.Publishes.Count} publish{(review.Publishes.Count == 1 ? "" : "es")}";
        }
        if (FindName("SwitcherStatus") is TextBlock switcherStatus)
        {
            var switcher = SwitcherConsoleStore.Load();
            switcherStatus.Text = $"{SwitcherProfiles.Find(switcher.ActiveProfileId)?.Name ?? switcher.ActiveProfileId} · {switcher.Bindings.Count} bindings";
        }
        if (FindName("BroadcastCoreStatus") is TextBlock broadcastStatus)
            broadcastStatus.Text = BroadcastCoreWindow.ControlRoomStatus(_venue, _session);
        if (FindName("VenueCanvasStatus") is TextBlock canvasStatus)
            canvasStatus.Text = VenueCanvasWindow.ControlRoomStatus(_venue.Store);
        if (FindName("ShowControlStatus") is TextBlock showControlStatus)
            showControlStatus.Text = ShowControlWindow.ControlRoomStatus(_venue.Store);
        if (FindName("GameDayBridgeStatus") is TextBlock gameDayStatus)
            gameDayStatus.Text = GameDayBridgeWindow.ControlRoomStatus(_venue.Store);
        if (FindName("VenueSafetyStatus") is TextBlock safetyStatus)
            safetyStatus.Text = VenueSafetyWindow.ControlRoomStatus(_venue.Store, _catalog);
        if (FindName("VenueRedundancyStatus") is TextBlock redundancyStatus)
            redundancyStatus.Text = VenueRedundancyWindow.ControlRoomStatus(_venue.Store, _catalog);
        if (FindName("LeagueOpsStatus") is TextBlock leagueOpsStatus)
            leagueOpsStatus.Text = LeagueOpsWindow.ControlRoomStatus(_leagueOps);
        StatusText.Text = $"CONTROL ROOM READY · {display.Name} · {program?.Name ?? "no layout"}";
    }

    /// <summary>Opens the shared Review Library from the room map.</summary>
    void ReviewLibrary_Click(object sender, RoutedEventArgs e)
    {
        if (_openReviewLibrary is null)
        {
            StatusText.Text = "REVIEW LIBRARY · not attached to this Control Room";
            return;
        }
        _openReviewLibrary();
        StatusText.Text = "REVIEW LIBRARY opened · plays, cutups, reports and publishing";
    }

    /// <summary>The Stage 8 desk: operators, audit, failover, backups, monitoring, rollouts, rehearsal.</summary>
    void Operations_Click(object sender, RoutedEventArgs e)
    {
        if (_operations is null) { StatusText.Text = "OPERATIONS · no operations document attached"; return; }
        if (_operationsWindow is { IsVisible: true }) { App.ActivateQuiet(_operationsWindow); return; }
        _operationsWindow = new OperationsWindow(_catalog, _engine, _venue, _operations, _theme, _showFiles, _collaboration) { Owner = this };
        _operationsWindow.Closed += (_, _) => { _operationsWindow = null; Refresh(); };
        App.ShowQuiet(_operationsWindow);
        StatusText.Text = "OPERATIONS opened · operators, audit, failover, backups, monitoring, rollouts, rehearsal";
    }

    void DisplayStudio_Click(object sender, RoutedEventArgs e)
    {
        if (_displayStudio is { IsVisible: true }) { App.ActivateQuiet(_displayStudio); return; }
        _displayStudio = new ScorebugEditorWindow(_catalog, _engine, _playback, _theme, _automation, _nodes) { Owner = this };
        _displayStudio.Closed += (_, _) => { _displayStudio = null; Refresh(); };
        App.ShowQuiet(_displayStudio);
        StatusText.Text = "DISPLAY STUDIO opened in its own window.";
    }

    void ContentStudio_Click(object sender, RoutedEventArgs e)
    {
        if (_contentStudio is { IsVisible: true }) { App.ActivateQuiet(_contentStudio); return; }
        _contentStudio = new ContentStudioWindow(_catalog, _engine, _theme, _nodes) { Owner = this };
        _contentStudio.Closed += (_, _) => { _contentStudio = null; Refresh(); };
        App.ShowQuiet(_contentStudio);
        StatusText.Text = "CONTENT STUDIO opened in its own window.";
    }

    void Show_Click(object sender, RoutedEventArgs e)
    {
        if (_openShow is null) { StatusText.Text = "Open SHOW from the main console."; return; }
        _openShow(this);
        StatusText.Text = "SHOW opened in its own live-book window.";
    }

    void LiveSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_liveSwitch is { IsVisible: true }) { App.ActivateQuiet(_liveSwitch); return; }
        _liveSwitch = new LiveSwitchWindow(_catalog, _engine, _theme, _venue.Store, _session, _booth, _automation) { Owner = this };
        _liveSwitch.Closed += (_, _) => { _liveSwitch = null; Refresh(); };
        App.ShowQuiet(_liveSwitch);
        StatusText.Text = "LIVE SWITCH opened in its own window.";
    }

    void LiveClips_Click(object sender, RoutedEventArgs e)
    {
        if (_liveClips is { IsVisible: true }) { App.ActivateQuiet(_liveClips); return; }
        _liveClips = new LiveClipsWindow(_session, _playback, _venue.Store, _catalog, _engine) { Owner = this };
        _liveClips.Closed += (_, _) => { _liveClips = null; Refresh(); };
        App.ShowQuiet(_liveClips);
        StatusText.Text = "LIVE CLIPS opened in its own window.";
    }

    void ReplayBooth_Click(object sender, RoutedEventArgs e)
    {
        if (_booth is null)
        {
            StatusText.Text = "REPLAY BOOTH · no replay controller is attached";
            return;
        }
        var booth = new ReplayBoothWindow(_booth, PreferencesStore.Load()) { Owner = this };
        App.ShowQuiet(booth);
        StatusText.Text = "REPLAY BOOTH opened · mark in/out, rate and save";
    }

    void LiveBook_Click(object sender, RoutedEventArgs e)
    {
        if (_liveBook is { IsVisible: true }) { App.ActivateQuiet(_liveBook); return; }
        // A hidden Stream Studio may still be pushing to a provider: reopen that one, never a second
        // stream.
        if (_liveBook is { } kept) { kept.Show(); kept.Activate(); return; }
        NoticeWindow.Tell(this, "Stream Studio Disclaimer",
            "Stream Studio is very broken and should only be used for testing.", warning: true);
        _liveBook = new LiveBookWindow(_catalog, _engine, _playback, _session, _venue.Store, _theme, OpenGraphicsWindow) { Owner = this };
        _liveBook.Closed += (_, _) => { _liveBook = null; Refresh(); };
        App.ShowQuiet(_liveBook);
        StatusText.Text = "STREAM STUDIO opened · channels, displays and provider output";
    }

    void CameraSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_cameraSwitch is { IsVisible: true }) { App.ActivateQuiet(_cameraSwitch); return; }
        _cameraSwitch = new CameraSwitchWindow(_session, _playback, _catalog, _venue.Store) { Owner = this };
        _cameraSwitch.Closed += (_, _) => { _cameraSwitch = null; Refresh(); };
        App.ShowQuiet(_cameraSwitch);
        StatusText.Text = "CAMERA SWITCH opened · camera-only Fill A / Fill B";
    }

    void ReplaySwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_replaySwitch is { IsVisible: true }) { App.ActivateQuiet(_replaySwitch); return; }
        _replaySwitch = new ReplaySwitchWindow(_session, _playback, _booth, _catalog) { Owner = this };
        _replaySwitch.Closed += (_, _) => { _replaySwitch = null; Refresh(); };
        App.ShowQuiet(_replaySwitch);
        StatusText.Text = "REPLAY SWITCH opened · replay-only Fill A / Fill B";
    }

    void Multiview_Click(object sender, RoutedEventArgs e)
    {
        if (_openMultiview is null) { StatusText.Text = "Open MULTIVIEW from the main console."; return; }
        _openMultiview(this);
        StatusText.Text = "MULTIVIEW opened · every source on one wall";
    }

    void FeedManager_Click(object sender, RoutedEventArgs e)
    {
        if (_feedManager is { IsVisible: true }) { App.ActivateQuiet(_feedManager); return; }
        _feedManager = new FeedManagerWindow(_catalog, _session, _theme) { Owner = this };
        _feedManager.Closed += (_, _) => { _feedManager = null; Refresh(); };
        App.ShowQuiet(_feedManager);
        StatusText.Text = "FEED MANAGER opened · feeds, sources and PGM buses";
    }

    void SwitcherConsole_Click(object sender, RoutedEventArgs e)
    {
        if (_openSwitcherConsole is null) { StatusText.Text = "Open PRODUCTION SWITCHER from the main console."; return; }
        _openSwitcherConsole();
        StatusText.Text = "PRODUCTION SWITCHER opened · buttons, faders and bindings";
    }

    void BroadcastCore_Click(object sender, RoutedEventArgs e)
    {
        if (_broadcastCore is { IsVisible: true }) { App.ActivateQuiet(_broadcastCore); return; }
        _broadcastCore = new BroadcastCoreWindow(_catalog, _engine, _venue, _session, _theme) { Owner = this };
        _broadcastCore.Closed += (_, _) => { _broadcastCore = null; Refresh(); };
        App.ShowQuiet(_broadcastCore);
        StatusText.Text = "BROADCAST CORE opened · frame clock, genlock, latency, redundant recording and replay controllers";
    }

    void VenueCanvas_Click(object sender, RoutedEventArgs e)
    {
        if (_venueCanvas is { IsVisible: true }) { App.ActivateQuiet(_venueCanvas); return; }
        _venueCanvas = new VenueCanvasWindow(_venue.Store, _catalog, _theme) { Owner = this };
        _venueCanvas.Closed += (_, _) => { _venueCanvas = null; Refresh(); };
        App.ShowQuiet(_venueCanvas);
        StatusText.Text = "VENUE CANVAS opened · LED boards, ribbons, rotation, aspect and tiles";
    }

    void ShowControl_Click(object sender, RoutedEventArgs e)
    {
        if (_showControl is { IsVisible: true }) { App.ActivateQuiet(_showControl); return; }
        _showControl = new ShowControlWindow(_venue.Store, _catalog, _venue, _session, VenueControlRuntime.Current, _theme) { Owner = this };
        _showControl.Closed += (_, _) => { _showControl = null; Refresh(); };
        App.ShowQuiet(_showControl);
        StatusText.Text = "SHOW CONTROL opened · rundowns, preview and one-button GO";
    }

    void GameDayBridge_Click(object sender, RoutedEventArgs e)
    {
        if (_gameDayBridge is { IsVisible: true }) { App.ActivateQuiet(_gameDayBridge); return; }
        _gameDayBridge = new GameDayBridgeWindow(_venue.Store, _engine, _theme) { Owner = this };
        _gameDayBridge.Closed += (_, _) => { _gameDayBridge = null; Refresh(); };
        App.ShowQuiet(_gameDayBridge);
        StatusText.Text = "GAME-DAY BRIDGE opened · scoreboard and shot clock inputs";
    }

    void VenueSafety_Click(object sender, RoutedEventArgs e)
    {
        if (_venueSafety is { IsVisible: true }) { App.ActivateQuiet(_venueSafety); return; }
        _venueSafety = new VenueSafetyWindow(_venue.Store, _catalog, VenueControlRuntime.Current, _theme) { Owner = this };
        _venueSafety.Closed += (_, _) => { _venueSafety = null; Refresh(); };
        App.ShowQuiet(_venueSafety);
        StatusText.Text = "SAFETY & COMPLIANCE opened · fallback, sponsor limits, rules checklist";
    }

    void VenueRedundancy_Click(object sender, RoutedEventArgs e)
    {
        if (_venueRedundancy is { IsVisible: true }) { App.ActivateQuiet(_venueRedundancy); return; }
        _venueRedundancy = new VenueRedundancyWindow(_venue.Store, _catalog, _theme) { Owner = this };
        _venueRedundancy.Closed += (_, _) => { _venueRedundancy = null; Refresh(); };
        App.ShowQuiet(_venueRedundancy);
        StatusText.Text = "VENUE REDUNDANCY opened · failover, processor health and offline cache";
    }

    /// <summary>Stage 3: officiating review, data overlay, highlights, federation and compliance.</summary>
    void LeagueOps_Click(object sender, RoutedEventArgs e)
    {
        if (_leagueOps is null) { StatusText.Text = "LEAGUE OPERATIONS · no league operations document attached"; return; }
        if (_leagueOpsWindow is { IsVisible: true }) { App.ActivateQuiet(_leagueOpsWindow); return; }
        _leagueOpsWindow = new LeagueOpsWindow(_leagueOps, _operations, _catalog, _engine, _venue, _theme) { Owner = this };
        _leagueOpsWindow.Closed += (_, _) => { _leagueOpsWindow = null; Refresh(); };
        App.ShowQuiet(_leagueOpsWindow);
        StatusText.Text = "LEAGUE OPERATIONS opened · officiating, data overlay, highlights, federation, compliance";
    }

    void GraphicsOutput_Click(object sender, RoutedEventArgs e) => OpenGraphicsWindow();

    void OpenGraphicsWindow()
    {
        if (_graphics is { IsVisible: true }) { App.ActivateQuiet(_graphics); return; }
        _graphics = new GraphicsOutputWindow(_catalog, _engine, _playback, _venue.Store, _theme) { Owner = this };
        _graphics.Closed += (_, _) => { _graphics = null; Refresh(); };
        App.ShowQuiet(_graphics);
        StatusText.Text = "GRAPHICS OUTPUT opened · fill + key";
    }

    void AnimationMaker_Click(object sender, RoutedEventArgs e)
    {
        if (_animationMaker is { IsVisible: true }) { App.ActivateQuiet(_animationMaker); return; }
        _animationMaker = new MotionMakerWindow(MotionKind.Animation, _catalog, _engine, _theme,
            layoutId: _catalog.Layout.Id) { Owner = this };
        _animationMaker.Closed += (_, _) => { _animationMaker = null; Refresh(); };
        App.ShowQuiet(_animationMaker);
        StatusText.Text = "ANIMATION MAKER opened · keyframes, easing and the graph editor";
    }

    void TransitionMaker_Click(object sender, RoutedEventArgs e)
    {
        if (_transitionMaker is { IsVisible: true }) { App.ActivateQuiet(_transitionMaker); return; }
        _transitionMaker = new MotionMakerWindow(MotionKind.Transition, _catalog, _engine, _theme,
            layoutId: _catalog.Layout.Id) { Owner = this };
        _transitionMaker.Closed += (_, _) => { _transitionMaker = null; Refresh(); };
        App.ShowQuiet(_transitionMaker);
        StatusText.Text = "TRANSITION BUILDER opened · exit and enter legs on one timeline";
    }

    void LiveChannel_Click(object sender, RoutedEventArgs e)
    {
        if (_liveChannel is { IsVisible: true }) { App.ActivateQuiet(_liveChannel); return; }
        _liveChannel = new LiveChannelWindow(_catalog, _engine, _playback, _automation, _theme, _venue.Store) { Owner = this };
        _liveChannel.Closed += (_, _) => { _liveChannel = null; Refresh(); };
        App.ShowQuiet(_liveChannel);
        StatusText.Text = "LIVE CHANNEL opened in its own window.";
    }

    void VenueControl_Click(object sender, RoutedEventArgs e)
    {
        if (_openVenueControl is null) { StatusText.Text = "Open VENUE CONTROL from the main console."; return; }
        _openVenueControl();
        StatusText.Text = "VENUE CONTROL opened · devices, lighting, audio, moments and emergency";
    }

    void Venue_Click(object sender, RoutedEventArgs e)
    {
        if (_openVenue is null) { StatusText.Text = "Open VENUE from the main console."; return; }
        _openVenue(this);
        StatusText.Text = "VENUE opened in its own window.";
    }
}
