using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Markup;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// The replay-only Live Switch. It follows the camera switch's grammar — a wall of sources, two
/// fills, a target and a take panel — but every source is an angle from the replay booth's rolling
/// recordings. The operator picks a camera, rewinds it to the moment to show, then takes it: the
/// replay arrives on the transition that fill carries, so a replay can dissolve while a live camera
/// cuts.
/// </summary>
public sealed class ReplaySwitchWindow : Window
{
    /// <summary>Raised after a local page, fill or target change so Work Together sends it at once.</summary>
    public static event Action? SharedChanged;
    bool _applyingShared;
    ReplaySwitchSharedState? _pendingWindowState;

    /// <summary>The Replay Switch desk values Work Together shares: the saved pages and the target fill.</summary>
    public sealed class ReplaySwitchSharedState
    {
        public string Desk { get; set; } = "";
        public int Target { get; set; }
    }

    readonly MediaSession? _session;
    readonly ReplayBoothController? _booth;
    readonly ScorebugCatalog? _catalog;
    // The settings page writes a new file, so this copy is reloaded each time the window comes back
    // to the front: the update choice applies without reopening the window.
    UserPreferences _preferences;

    // Exactly eight source tiles (4 columns x 2 rows) fit on one source page. Source pages are
    // independent of fill pages, and every tile is clipped inside its own cell so thumbnails can
    // never spill into the fill area or the wall background.
    public const int SourcesPerPage = 8;
    const double WallTileHeight = 78;
    const double WallTileGap = 4;
    readonly Grid _wall = new() { Margin = new Thickness(0), ClipToBounds = true };
    readonly TextBlock _wallCount = new() { FontSize = 10, Foreground = Solid("#7C8A9C"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
    readonly TextBlock _sourcePageLabel = new() { FontSize = 10, Foreground = Solid("#B8C4D4"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) };
    Button? _sourcePrevButton;
    Button? _sourceNextButton;
    int _sourcePage;
    readonly TextBlock _status = new() { FontSize = 11, Foreground = Solid("#B8C4D4"), TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _onAir = new() { FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Solid("#FF9B9B") };
    readonly TextBlock _targetLabel = new() { FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Solid("#8DEBCB") };
    // The timecode box at the top of the window follows the target fill's replay frame and shows
    // which fill it belongs to and where that fill is in its card (live, scrubbed or on air).
    readonly TextBlock _headerTimecode = new()
    {
        Text = VenueControlRuntime.TimecodeFor(), FontFamily = new FontFamily("Consolas"), FontSize = 20,
        FontWeight = FontWeights.Bold, Foreground = Solid("#8DEBCB"), VerticalAlignment = VerticalAlignment.Center
    };
    readonly TextBlock _headerFillState = new()
    {
        FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Solid("#B8C4D4"),
        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0)
    };
    readonly List<Fill> _fills = [];
    readonly List<(CameraFeed Feed, Action<BitmapSource> Handler)> _wallHandlers = [];
    string _wallSignature = "\u0000";
    int _target;
    int _onAirFill = -1;
    ComboBox? _goToBox;
    readonly List<string> _goToHistory = [];
    bool _syncingGoTo;
    FillClipboard? _fillClipboard;
    DateTime _lastLoopAt;
    // Dragging a rewind bar reopens the fill's preview at the chosen moment. The timer runs while
    // the operator drags and applies the latest value at a steady rate, then stops after they let
    // go, so the picture follows the bar without one decoder reopen per pixel.
    readonly DispatcherTimer _rewindPreview = new() { Interval = TimeSpan.FromMilliseconds(100) };
    Fill? _rewinding;
    DateTime _rewindingChangedAt;
    // A marked range is written to the failover journal as it is made, debounced so dragging the
    // start bar keeps one journal entry for the settled moment instead of one per pixel.
    readonly DispatcherTimer _markJournal = new() { Interval = TimeSpan.FromMilliseconds(350) };
    Fill? _markJournalFill;
    // The desk watches a recording that is still being written, so the depth, the seconds back and
    // the pictures must keep moving without the operator touching anything. One timer paints the
    // fills and the depth labels ten times a second, the same rate the booth's own monitor runs.
    readonly DispatcherTimer _live = new() { Interval = TimeSpan.FromMilliseconds(100) };
    // The timecode readout under each fill's tag follows the frame at 50 ms and only touches the
    // text block whose value changed, so a rolling replay stays smooth.
    readonly DispatcherTimer _timecodeWatch = new() { Interval = TimeSpan.FromMilliseconds(50) };
    readonly List<(int Index, TextBlock Depth, string Prefix)> _tileDepths = [];
    // When the timed update is on, this is when the cameras were last read.
    DateTime _autoUpdateAt;
    bool _disposed;
    bool _loaded;
    // A shared reload that arrived while this desk's replay was on air waits for CLEAR or RETURN
    // TO LIVE, so the incoming pages never close the decoders under a picture on air.
    bool _pendingSharedReload;
    // The shared USB gamepad/joystick reader drives this desk while it is focused. "Accept any
    // controller" attaches here too, so a controller works with only the Replay Switch open.
    double _lastControllerJogAt;
    // Auto clip: save each replay from the frame it goes on air until it leaves the programme.
    readonly ReplayAutoClipper _autoClip;
    Button? _autoClipButton;
    bool _autoClipEnabled;
    bool _wasAutoClipOnAir;
    bool _inAutoClipTake;

    CutupsWindow? _reviewWindow;

    // Pages: two fills per page. The desk starts with one page (A/B) and '+' opens the next pair
    // (C/D, E/F, G/H, I/J, K/L) up to 12 fills. A page is only what is being prepared — switching
    // it never takes anything to air and never stops a replay that is already rolling.
    public const int FillCount = 12;
    public const int FillsPerPage = 2;
    public const int MaxPages = FillCount / FillsPerPage;
    /// <summary>Maximum fill pages (A..L = six pairs). Kept for older callers that expect the old constant.</summary>
    public const int FillPages = MaxPages;
    public int FillPageCount => Math.Max(1, _pages.Count);
    static string FillLetter(int fill) => ((char)('A' + Math.Clamp(fill, 0, FillCount - 1))).ToString();
    readonly List<SavedPage> _pages = [];
    // Source-wall state that is not in Feed Manager: names hidden with × and the operator's order.
    readonly List<string> _hiddenSources = [];
    readonly List<string> _sourceOrder = [];
    readonly WrapPanel _pageStrip = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly Grid _fillMonitors = new() { Margin = new Thickness(0, 10, 0, 0) };
    int _page;

    /// <summary>One Feed Manager source resolved to the camera its footage comes from. The source
    /// name is what the desk switches; OutputTag is the direct destination it lands in (a master
    /// feed's MASTER A/B channel for a master feed).</summary>
    sealed record ReplaySource(string Name, int CameraIndex, string CameraLabel, string OutputTag, bool IsMaster = false)
    {
        public override string ToString() => Name;
    }

    sealed record CameraChoice(int Index, string Label, string Path)
    {
        public override string ToString() => $"{Label} · CAM {Index + 1}";
    }

    sealed record SourceModeChoice(bool FromFeed, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record FeedSourceChoice(string Name, string Label)
    {
        public override string ToString() => Label;
    }

    /// <summary>One fill: the camera it holds, the moment it rewinds to, its tag and its hand-over.</summary>
    sealed class Fill
    {
        public required string Name { get; init; }
        public required int Index { get; init; }
        public required Border Card { get; init; }
        public required Border Badge { get; init; }
        public required TextBlock CameraName { get; init; }
        public required Image Preview { get; init; }
        public required Grid PictureHost { get; init; }
        public required Slider Rewind { get; init; }
        public required TextBlock RewindText { get; init; }
        public required TextBlock RewindValue { get; init; }
        public required Button Play { get; init; }
        // The second bar is the replay rate, not a second position bar: the start bar decides where
        // the replay begins and this one decides how fast it plays from there.
        public required Slider Speed { get; init; }
        public required TextBlock SpeedValue { get; init; }
        public required TextBlock TransportText { get; init; }
        public required ComboBox Transition { get; init; }
        public required ComboBox TagBox { get; init; }
        public required TextBlock Timecode { get; init; }
        public required Button Take { get; init; }
        public required Button Clear { get; init; }
        public required TextBlock State { get; init; }
        public Button? LoopButton { get; init; }
        public int CameraIndex { get; set; } = -1;
        public string CameraLabel { get; set; } = "";
        // The Feed Manager source the fill was loaded from (empty for a legacy raw-camera load).
        public string SourceName { get; set; } = "";
        // The direct source or Feed Manager feed destination chosen for this fill. A newly loaded
        // source fills this with its own direct destination; there is no indirect Default.
        public string Tag { get; set; } = "";
        public string TagSignature { get; set; } = "\u0000";
        // False: the fill follows the live camera. True once the operator touches the rewind bar
        // (or takes/rolls the replay): the fill holds the scrubbed replay until removed or taken.
        public bool ScrubLocked { get; set; }
        // Live camera subscription for an untouched fill. Detached while scrubbed so live frames
        // never overwrite the replay picture.
        public CameraFeed? LiveFeed { get; set; }
        public Action<BitmapSource>? LiveHandler { get; set; }
        public int LiveGeneration { get; set; }
        public double RewindSeconds { get; set; }
        public string TransitionKey { get; set; } = "Cut";
        public string TransitionText { get; set; } = "a cut";
        // The fill's own decoder: it shows this angle at this rewind point, so the fill shows the
        // replay itself instead of a still of the live camera. Two fills hold two moments.
        public ReplayFeed? Feed { get; set; }
        // A fill never rolls on its own: the operator presses play, or takes it. Adding a camera
        // starts on a held frame.
        public bool Playing { get; set; }
        // Loop this fill's replay from its start point back to the live edge when it reaches the end.
        public bool Loop { get; set; }
        // The real recording time of the moment the fill has backed up to. MomentAtStart is the
        // wall-clock time of the point OpenPreview opened, and FeedStartOffset the offset inside the
        // clip it opened at, so the moment follows the feed as it rolls.
        public DateTimeOffset? MomentAtStart { get; set; }
        public double FeedStartOffset { get; set; }

        public bool Ready => CameraIndex >= 0;
    }

    /// <summary>In-memory COPY/PASTE payload for one fill: camera, position, rate, source,
    /// hand-over, loop and scrub state.</summary>
    sealed class FillClipboard
    {
        public int CameraIndex { get; init; } = -1;
        public string CameraLabel { get; init; } = "";
        public string SourceName { get; init; } = "";
        public double Rewind { get; init; }
        public double Speed { get; init; } = 1;
        public string Tag { get; init; } = "";
        public string Transition { get; init; } = "Cut";
        public bool Loop { get; init; }
        public bool Scrubbed { get; init; }
    }

    sealed record TransitionChoice(string Key, string Label, VideoTransition? Video = null)
    {
        public override string ToString() => Label;
        public string Description => Key switch
        {
            "Fade" => "a dissolve",
            "CrossFade" => "a cross fade",
            "Slide" => "a slide",
            "Zoom" => "a zoom",
            "DoorOpen" => "a door opening",
            "DoorClose" => "a door closing",
            "Flip" => "a flip",
            "Wipe" => "a wipe",
            "Camera" => "the camera's own switch",
            _ when Video is not null => $"video transition ({Label})",
            _ => "a cut"
        };
    }

    /// <summary>The built-in hand-over rows in the order every fill lists them.</summary>
    static IReadOnlyList<TransitionChoice> BuiltInTransitions =>
    [
        new TransitionChoice("Cut", "Cut"),
        new TransitionChoice("Fade", "Dissolve"),
        new TransitionChoice("CrossFade", "Cross fade"),
        new TransitionChoice("Slide", "Slide"),
        new TransitionChoice("Zoom", "Zoom"),
        new TransitionChoice("DoorOpen", "Door opening"),
        new TransitionChoice("DoorClose", "Door closing"),
        new TransitionChoice("Flip", "Flip"),
        new TransitionChoice("Wipe", "Wipe"),
        new TransitionChoice("Camera", "Follow the camera's switch")
    ];

    /// <summary>Every hand-over a fill can pick: the built-ins plus every saved video transition and
    /// video animation in the show, each carrying its mark in, cut beat and chroma keys.</summary>
    IReadOnlyList<TransitionChoice> BuildTransitionChoices()
    {
        var choices = new List<TransitionChoice>(BuiltInTransitions);
        if (_catalog is null) return choices;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var video in _catalog.VideoTransitions.Concat(_catalog.VideoAnimations))
        {
            if (video is null || string.IsNullOrWhiteSpace(video.Path)) continue;
            if (!seen.Add(video.Id)) continue;
            var kind = _catalog.VideoAnimations.Any(item =>
                string.Equals(item.Id, video.Id, StringComparison.OrdinalIgnoreCase))
                ? "Video animation" : "Video";
            var attachment = VideoTransitionWindow.AttachmentLabel(video, _catalog);
            choices.Add(new TransitionChoice($"video:{video.Id}", $"{kind} · {video.Name} · {attachment}", video));
        }
        return choices;
    }

    /// <summary>One fill as a page remembers it: the angle, the start point, the tag and the rate.</summary>
    sealed class SavedFill
    {
        public int Camera { get; set; } = -1;
        public string Label { get; set; } = "";
        public string Source { get; set; } = "";
        public double Rewind { get; set; } = 6;
        public string Tag { get; set; } = "";
        public string Transition { get; set; } = "Cut";
        public double Speed { get; set; } = 1;
        public bool Scrubbed { get; set; }
        public bool Loop { get; set; }
    }

    /// <summary>One page of the desk: the two fills on that page and which one the wall loads into
    /// (0 = the page's first fill, 1 = its second). Older files stored the same two slots for A/B.</summary>
    sealed class SavedPage
    {
        public List<SavedFill> Fills { get; set; } = [];
        public int Target { get; set; }
    }

    /// <summary>The file the desk keeps its pages in, beside the other show files.</summary>
    sealed class SavedDesk
    {
        public int Page { get; set; }
        /// <summary>Which page of eight sources the wall is showing, independent of the fill page.</summary>
        public int SourcePage { get; set; }
        public List<SavedPage> Pages { get; set; } = [];
        public bool AutoClip { get; set; }
        /// <summary>Recent successful GO TO TC entries, newest first; old files simply have none.</summary>
        public List<string>? GoToHistory { get; set; } = [];
        /// <summary>Replay source names removed from the wall with × that Feed Manager still lists.</summary>
        public List<string>? HiddenSources { get; set; } = [];
        /// <summary>The operator's source-wall order, earliest first; names not listed follow in natural order.</summary>
        public List<string>? SourceOrder { get; set; } = [];
    }

    static string DeskPath => AppPaths.Combine("replay-switch.json");

    /// <summary>
    /// The rewind bar's own look: a rounded dark track, a filled part in the accent, and a round
    /// handle. The stock slider drew a system grey groove that read as a disabled control beside
    /// the flat panels of this window.
    /// </summary>
    static Style? _sliderStyle;
    static Style ReplaySliderStyle()
    {
        if (_sliderStyle is not null) return _sliderStyle;
        const string xaml = """
            <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                   xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Slider">
              <Setter Property="Template">
                <Setter.Value>
                  <ControlTemplate TargetType="Slider">
                    <Grid Margin="2,0">
                      <Border Height="8" CornerRadius="4" Background="#1E2430" VerticalAlignment="Center"/>
                      <Track x:Name="PART_Track">
                        <Track.DecreaseRepeatButton>
                          <RepeatButton Command="Slider.DecreaseLarge" Focusable="False" IsTabStop="False">
                            <RepeatButton.Template>
                              <ControlTemplate TargetType="RepeatButton">
                                <Border Height="8" CornerRadius="4" Background="#8DEBCB" VerticalAlignment="Center"/>
                              </ControlTemplate>
                            </RepeatButton.Template>
                          </RepeatButton>
                        </Track.DecreaseRepeatButton>
                        <Track.IncreaseRepeatButton>
                          <RepeatButton Command="Slider.IncreaseLarge" Focusable="False" IsTabStop="False">
                            <RepeatButton.Template>
                              <ControlTemplate TargetType="RepeatButton">
                                <Border Height="8" Background="Transparent" VerticalAlignment="Center"/>
                              </ControlTemplate>
                            </RepeatButton.Template>
                          </RepeatButton>
                        </Track.IncreaseRepeatButton>
                        <Track.Thumb>
                          <Thumb Width="16" Height="16" Cursor="Hand">
                            <Thumb.Template>
                              <ControlTemplate TargetType="Thumb">
                                <Ellipse Width="16" Height="16" Fill="#050505" Stroke="#8DEBCB" StrokeThickness="2"/>
                              </ControlTemplate>
                            </Thumb.Template>
                          </Thumb>
                        </Track.Thumb>
                      </Track>
                    </Grid>
                  </ControlTemplate>
                </Setter.Value>
              </Setter>
            </Style>
            """;
        try { _sliderStyle = XamlReader.Parse(xaml) as Style; }
        catch { _sliderStyle = null; }
        // A template that will not parse must not stop the desk opening: the stock look is a poor
        // slider, not a broken window.
        return _sliderStyle ?? new Style(typeof(Slider));
    }

    static Brush Solid(string hex) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));

    public ReplaySwitchWindow(MediaSession? session, MediaPlayback? playback,
        ReplayBoothController? booth = null, ScorebugCatalog? catalog = null, UserPreferences? preferences = null)
    {
        _session = session;
        _booth = booth;
        _catalog = catalog;
        _preferences = preferences ?? PreferencesStore.Load();
        _autoClip = new ReplayAutoClipper(_session, _booth, Dispatcher,
            message => { if (!_disposed) _status.Text = message; });
        if (_session is not null) _session.StateChanged += SessionAutoClipChanged;
        Title = "ScorePlus — Replay Switch";
        Width = 1360;
        Height = 900;
        MinWidth = 1180;
        MinHeight = 720;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        // The same neutral black as the camera switch, so the two desks read as one workspace.
        Background = Solid("#050505");
        Foreground = Solid("#F4F7FB");
        FontFamily = new FontFamily("Segoe UI");
        WindowOwnerGuard.Attach(this);

        var root = new Grid { Margin = new Thickness(14), Background = Solid("#050505") };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(BuildHeader());
        for (var fill = 0; fill < FillCount; fill++) BuildFillCard($"FILL {FillLetter(fill)}", fill);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        body.Children.Add(BuildStage());
        var side = BuildSwitchPanel();
        Grid.SetColumn(side, 1);
        body.Children.Add(side);
        Grid.SetRow(body, 1);
        root.Children.Add(body);

        var footer = new DockPanel { Margin = new Thickness(2, 8, 2, 0), LastChildFill = true };
        footer.Children.Add(_status);
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);
        Content = root;
        ThemeManager.SetSkipTheme(this, true);
        // The whole window is on the keyboard: fills, takes, rewind, refresh and return to live are
        // all bindable in Settings · Keybinds.
        WindowKeybinds.Attach(this, WindowKeys.ReplaySwitch, RunShortcut);
        PreviewSync.Changed += SharedPreviewChanged;
        ReplayLiveReload.Changed += OnReplayLiveReload;
        ReplayControllerInput.Shared.Attach(this, HandleControllerAction);
        Activated += (_, _) =>
        {
            _preferences = PreferencesStore.Load();
            // Feed Manager sources may have changed while another window was in front; rebuild
            // the wall when the source list or a source's assigned camera changed.
            RefreshWall();
            ReplayControllerInput.Shared.Activate(this);
            ReplayControllerInput.Shared.RefreshIfEmpty();
        };

        Loaded += (_, _) =>
        {
            Background = Solid("#050505");
            _loaded = true;
            _pendingSharedReload = false;
            _preferences = PreferencesStore.Load();
            LoadDesk();
            RefreshWall();
            // The saved page is what the desk opens on, so the fills come back as they were left.
            LoadPage(_page);
            RebuildPageStrip();
            RefreshFills();
            if (_autoClipEnabled && _session is { ReplayOnAir: true } && !_autoClip.IsRecording)
                StartAutoClipForSession();
        };
        Closed += (_, _) =>
        {
            FinishAutoClip("desk closed");
            SaveDesk();
            _disposed = true;
            _loaded = false;
            if (_session is not null) _session.StateChanged -= SessionAutoClipChanged;
            ReplayLiveReload.Changed -= OnReplayLiveReload;
            PreviewSync.Changed -= SharedPreviewChanged;
            ReplayControllerInput.Shared.Detach(this);
            FlushMarkJournal();
            DetachWall();
            foreach (var fill in _fills) { DetachLive(fill); ClosePreview(fill); }
            ReplaySwitchBus.Shared.Clear();
            _rewindPreview.Stop();
            _markJournal.Stop();
            _live.Stop();
            _timecodeWatch.Stop();
            if (_catalog is not null) _catalog.Changed -= CatalogChanged;
        };
        _live.Tick += (_, _) => LiveTick();
        _live.Start();
        _timecodeWatch.Tick += (_, _) => UpdateTimecodes();
        _timecodeWatch.Start();
        _autoUpdateAt = DateTime.UtcNow;
        _rewindPreview.Tick += (_, _) =>
        {
            if (_rewinding is not { } fill)
            {
                _rewindPreview.Stop();
                return;
            }
            ShowRewound(fill);
            // Keep showing the latest point while the bar moves; stop shortly after the last change.
            if ((DateTime.UtcNow - _rewindingChangedAt).TotalMilliseconds >= 220)
            {
                _rewindPreview.Stop();
                if (ReferenceEquals(_rewinding, fill)) _rewinding = null;
            }
        };
        _markJournal.Tick += (_, _) => FlushMarkJournal();
        if (_catalog is not null) _catalog.Changed += CatalogChanged;
        RefreshWall();
        RefreshFills();
        SelectTarget(0);
    }

    public int WallTileCount => _wall.Children.Count;
    public int SourcePageNumber => _sourcePage + 1;
    public int SourcePageCount => Math.Max(1, (ReplaySources().Count + SourcesPerPage - 1) / SourcesPerPage);
    public string SourcePageLabel => $"{SourcePageNumber} / {SourcePageCount}";
    public IReadOnlyList<string> CameraLabels => _fills.Select(fill => fill.CameraLabel).ToArray();

    void NotifyShared()
    {
        if (_applyingShared) return;
        try { SharedChanged?.Invoke(); } catch { }
    }

    /// <summary>This window's shared desk state as JSON: its saved pages and target fill.</summary>
    public string CaptureSharedWindowJson()
    {
        SavePage(_page);
        var saved = new SavedDesk
        {
            Page = _page, SourcePage = _sourcePage, Pages = _pages, AutoClip = _autoClipEnabled,
            GoToHistory = _goToHistory.ToList(), HiddenSources = _hiddenSources.ToList(), SourceOrder = _sourceOrder.ToList()
        };
        return JsonSerializer.Serialize(new ReplaySwitchSharedState
        {
            Desk = JsonSerializer.Serialize(saved),
            Target = _target
        });
    }

    public static string CaptureSharedJson()
    {
        var open = Application.Current?.Windows.OfType<ReplaySwitchWindow>().FirstOrDefault(window => window.IsLoaded)
            ?? Application.Current?.Windows.OfType<ReplaySwitchWindow>().FirstOrDefault();
        if (open is not null) return open.CaptureSharedWindowJson();
        try
        {
            return File.Exists(DeskPath)
                ? JsonSerializer.Serialize(new ReplaySwitchSharedState { Desk = File.ReadAllText(DeskPath) })
                : "";
        }
        catch { return ""; }
    }

    /// <summary>Applies shared Replay Switch pages to every open window and saves them for the next one.</summary>
    public static bool ApplySharedJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        ReplaySwitchSharedState? state;
        try { state = JsonSerializer.Deserialize<ReplaySwitchSharedState>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }); }
        catch { return false; }
        if (state is null || string.IsNullOrWhiteSpace(state.Desk)) return false;
        var applied = false;
        foreach (var window in Application.Current?.Windows.OfType<ReplaySwitchWindow>().ToArray() ?? [])
            applied |= window.ApplySharedState(state);
        try
        {
            var saved = JsonSerializer.Deserialize<SavedDesk>(state.Desk);
            if (saved?.Pages is { Count: > 0 })
            {
                ReplayLiveReload.SuppressLocalWrites();
                Directory.CreateDirectory(Path.GetDirectoryName(DeskPath)!);
                File.WriteAllText(DeskPath, state.Desk);
                applied = true;
            }
        }
        catch { }
        return applied;
    }

    bool ApplySharedState(ReplaySwitchSharedState state)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => ApplySharedState(state))); return false; }
        if (_disposed || string.IsNullOrWhiteSpace(state.Desk)) return false;
        // Never replace the pages under a replay that is on air; apply when it is cleared.
        if (_loaded && ReplayOnAir)
        {
            _pendingWindowState = state;
            return true;
        }
        SavedDesk? saved;
        try { saved = JsonSerializer.Deserialize<SavedDesk>(state.Desk); }
        catch { return false; }
        if (saved?.Pages is not { Count: > 0 }) return false;
        _applyingShared = true;
        try
        {
            _pages.Clear();
            foreach (var stored in saved.Pages.Take(MaxPages))
            {
                if (stored is null) continue;
                stored.Fills ??= [];
                while (stored.Fills.Count < FillsPerPage) stored.Fills.Add(new SavedFill());
                _pages.Add(stored);
            }
            if (_pages.Count == 0) _pages.Add(NewPage());
            _page = Math.Clamp(saved.Page, 0, _pages.Count - 1);
            _sourcePage = Math.Max(0, saved.SourcePage);
            ApplySavedSourceState(saved.HiddenSources, saved.SourceOrder);
            _autoClipEnabled = saved.AutoClip;
            _autoClip.Enabled = _autoClipEnabled;
            LoadGoToHistory(saved.GoToHistory);
            UpdateAutoClipButton();
            _wasAutoClipOnAir = _session?.ReplayOnAir == true;
            RefreshWall();
            LoadPage(_page);
            RebuildPageStrip();
            RefreshFills();
            SavePage(_page);
            SaveDesk();
            _status.Text = "WORK TOGETHER · replay desk synced from another machine";
        }
        finally { _applyingShared = false; }
        return true;
    }

    ReplaySource? ResolveReplaySource(string sourceTarget)
    {
        var sources = ReplaySources();
        var clean = (sourceTarget ?? "").Trim();
        if (clean.Length == 0) return null;
        // A source name wins over numeric and camera-name matching, so the switcher can target
        // "Wide" or "PGM Out" exactly as the wall labels it.
        var byName = sources.FirstOrDefault(source =>
            string.Equals(MediaLibrary.NormalizeSource(source.Name), MediaLibrary.NormalizeSource(clean), StringComparison.OrdinalIgnoreCase));
        if (byName is not null) return byName;
        var first = clean.Split([' ', '·', '.', ':'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? clean;
        if (int.TryParse(first, out var number))
        {
            // Preserve the switcher's camera-number meaning: 1 is camera 0. Source order is only
            // a fallback when no source resolves to that camera index.
            var byIndex = sources.FirstOrDefault(source => source.CameraIndex == Math.Max(0, number - 1));
            if (byIndex is not null) return byIndex;
            if (number >= 1 && number <= sources.Count) return sources[number - 1];
        }
        var partial = sources.FirstOrDefault(source =>
            string.Equals(source.CameraLabel, clean, StringComparison.OrdinalIgnoreCase)
            || source.CameraLabel.Contains(clean, StringComparison.OrdinalIgnoreCase)
            || clean.Contains(source.CameraLabel, StringComparison.OrdinalIgnoreCase));
        if (partial is not null) return partial;
        return sources.Count == 1 ? sources[0] : null;
    }

    /// <summary>
    /// Loads a source (or a legacy camera number/name) into a Replay Switch fill for the production
    /// switcher. The fill is A..L or 1..12 (empty uses the current target).
    /// </summary>
    public bool AssignCamera(string cameraTarget, string fillTarget = "")
    {
        var fill = _target;
        var fillText = (fillTarget ?? "").Trim();
        if (fillText.Length > 0)
        {
            if (fillText.Length == 1 && char.IsLetter(fillText[0])) fill = char.ToUpperInvariant(fillText[0]) - 'A';
            else if (int.TryParse(fillText, out var slot) && slot >= 1 && slot <= FillCount) fill = slot - 1;
            else return false;
            if (fill < 0 || fill >= FillCount) return false;
        }
        var source = ResolveReplaySource(cameraTarget);
        if (source is null)
        {
            // Legacy callers can still name a raw booth camera that is not assigned to a source.
            var cameras = Cameras();
            if (cameras.Count == 0) return false;
            var clean = (cameraTarget ?? "").Trim();
            var first = clean.Split([' ', '·', '.', ':'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? clean;
            ReplayBoothCamera? camera = null;
            if (int.TryParse(first, out var number))
            {
                if (number >= 1 && number <= cameras.Count) camera = cameras[number - 1];
                else camera = cameras.FirstOrDefault(item => item.Index == Math.Max(0, number - 1));
            }
            camera ??= cameras.FirstOrDefault(item => string.Equals(item.Label, clean, StringComparison.OrdinalIgnoreCase)
                           || item.Label.Contains(clean, StringComparison.OrdinalIgnoreCase)
                           || clean.Contains(item.Label, StringComparison.OrdinalIgnoreCase));
            if (camera is null) return false;
            while (_pages.Count <= fill / FillsPerPage && _pages.Count < MaxPages) _pages.Add(NewPage());
            if (_pages.Count == 0) _pages.Add(NewPage());
            SelectTarget(fill);
            PickCamera(camera.Index, camera.Label);
            SavePage(_page);
            SaveDesk();
            return true;
        }
        while (_pages.Count <= fill / FillsPerPage && _pages.Count < MaxPages) _pages.Add(NewPage());
        if (_pages.Count == 0) _pages.Add(NewPage());
        SelectTarget(fill);
        LoadSource(source);
        SavePage(_page);
        SaveDesk();
        return true;
    }

    /// <summary>
    /// Steps the target fill's replay start further back from live by <paramref name="seconds"/>.
    /// Each press adds another step: 5 s, then 10 s, then 15 s, and so on (capped to the recorded
    /// depth). Returns a one-line status, or a message when the fill has no camera.
    /// </summary>
    public string StepReplayBack(double seconds = 5)
    {
        if (!double.IsFinite(seconds) || seconds <= 0) seconds = 5;
        var fill = _fills.ElementAtOrDefault(_target);
        if (fill is null || !fill.Ready)
        {
            var missing = $"FILL {FillLetter(_target)} · pick a replay camera first";
            _status.Text = missing;
            return missing;
        }
        var depth = Math.Max(1, Depth(fill.CameraIndex));
        _syncingFills = true;
        try
        {
            fill.Rewind.Maximum = Math.Max(fill.Rewind.Maximum, depth);
            fill.RewindSeconds = Math.Clamp(fill.RewindSeconds + seconds, 0, fill.Rewind.Maximum);
            fill.Rewind.Value = fill.RewindSeconds;
        }
        finally { _syncingFills = false; }
        fill.RewindText.Text = RewindLabel(fill);
        fill.RewindValue.Text = $"{fill.RewindSeconds:0.0}s back";
        ShowRewound(fill);
        SavePage(_page);
        SaveDesk();
        var status = $"FILL {fill.Name} · {fill.RewindSeconds:0.0}s back";
        _status.Text = status;
        return status;
    }

    /// <summary>Selects a fill as the target for hardware and switcher bindings.</summary>
    public void SelectTargetFill(int index) => SelectTarget(index);

    /// <summary>Presses the target fill's play/pause control.</summary>
    public void ToggleTargetPlayback()
    {
        if (_fills.ElementAtOrDefault(_target) is { } fill) ToggleTransport(fill);
    }

    /// <summary>Takes the target fill to air, the same as its TAKE or CUT button.</summary>
    public void TakeTarget(bool cut = false) => Take(_target, cut);

    /// <summary>Clears the target fill.</summary>
    public void ClearTargetFill() => ClearFill(_target);

    /// <summary>Moves the target fill's start point by a signed amount from a jog axis:
    /// positive moves toward live, negative moves further back.</summary>
    public void JogTarget(double secondsTowardLive)
    {
        if (!double.IsFinite(secondsTowardLive) || Math.Abs(secondsTowardLive) < 0.0005) return;
        Jog(secondsTowardLive);
    }

    /// <summary>Routes a USB gamepad or joystick action to the target fill. Returns false for
    /// actions this desk does not handle so the main window can route them.</summary>
    bool HandleControllerAction(ReplayControllerAction action, double value)
    {
        if (_disposed) return false;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => HandleControllerAction(action, value)));
            return true;
        }
        switch (action)
        {
            case ReplayControllerAction.PlayPause:
                ToggleTargetPlayback();
                return true;
            case ReplayControllerAction.ReturnToLive:
                ReturnToLive();
                return true;
            case ReplayControllerAction.FrameBack:
                Jog(OneFrameSeconds());
                return true;
            case ReplayControllerAction.FrameForward:
                Jog(-OneFrameSeconds());
                return true;
            case ReplayControllerAction.FieldBack:
                Jog(OneFrameSeconds() * 0.5);
                return true;
            case ReplayControllerAction.FieldForward:
                Jog(-OneFrameSeconds() * 0.5);
                return true;
            case ReplayControllerAction.StepBack:
                Jog(double.IsFinite(value) && value > 0 ? value : 5);
                return true;
            case ReplayControllerAction.StepForward:
                Jog(-(double.IsFinite(value) && value > 0 ? value : 5));
                return true;
            case ReplayControllerAction.PreviousCamera:
                LoadNextCamera(-1);
                return true;
            case ReplayControllerAction.NextCamera:
                LoadNextCamera(1);
                return true;
            case ReplayControllerAction.Take:
                TakeTarget(false);
                return true;
            case ReplayControllerAction.Clear:
                ClearTargetFill();
                return true;
            case ReplayControllerAction.Loop:
                ToggleTargetLoop();
                return true;
            case ReplayControllerAction.GoToTc:
                return FocusGoToTcBox();
            case ReplayControllerAction.Slower:
                StepTargetSpeed(-0.25);
                return true;
            case ReplayControllerAction.Faster:
                StepTargetSpeed(0.25);
                return true;
            case ReplayControllerAction.SpeedReset:
                SetTargetSpeed(1.0);
                return true;
            case ReplayControllerAction.Jog:
                HandleControllerJog(value);
                return true;
            default:
                return false;
        }
    }

    double OneFrameSeconds(Fill? fill = null)
    {
        fill ??= _fills.ElementAtOrDefault(_target);
        var fps = fill is { Ready: true } ? FillFrameRate(fill) : 0;
        return 1.0 / Math.Max(1, fps > 1 ? fps : 30);
    }

    void HandleControllerJog(double rate)
    {
        var fill = _fills.ElementAtOrDefault(_target);
        if (fill is null || !fill.Ready || !double.IsFinite(rate) || Math.Abs(rate) < 0.05)
        {
            _lastControllerJogAt = 0;
            return;
        }
        var now = Environment.TickCount64 / 1000.0;
        if (_lastControllerJogAt > 0 && now - _lastControllerJogAt < 0.07) return;
        var elapsed = _lastControllerJogAt <= 0 ? 0.04 : Math.Clamp(now - _lastControllerJogAt, 0.04, 0.2);
        _lastControllerJogAt = now;
        Jog(rate * elapsed);
    }

    /// <summary>
    /// Removes one fill's camera and replay. Its decoder is stopped, its live subscription is
    /// detached, its picture is cleared and the page is saved. If this fill is on air (or owns the
    /// preview transport), the replay is cleared safely so the output returns to the layout.
    /// </summary>
    public bool ClearFill(int index)
    {
        if (index < 0 || index >= FillCount || _fills.Count <= index) return false;
        var fill = _fills[index];
        var ownsSession = _onAirFill == index || _transportFill == index;
        if (ownsSession && _session is not null)
        {
            FinishAutoClip("fill cleared");
            _session.LeaveReplay();
            _onAirFill = -1;
            _transportFill = -1;
            _onAir.Text = "PROGRAMME · layout";
        }
        DetachLive(fill);
        ClosePreview(fill);
        _rewindPreview.Stop();
        if (ReferenceEquals(_rewinding, fill)) _rewinding = null;
        fill.Playing = false;
        fill.ScrubLocked = false;
        fill.CameraIndex = -1;
        fill.CameraLabel = "";
        fill.SourceName = "";
        fill.Tag = "";
        fill.TagSignature = "\u0000";
        fill.Loop = false;
        fill.RewindSeconds = 6;
        _syncingFills = true;
        try
        {
            fill.Rewind.Maximum = 60;
            fill.Rewind.Value = fill.RewindSeconds;
        }
        finally { _syncingFills = false; }
        fill.Preview.Source = null;
        SyncTagBox(fill);
        PublishFill(fill);
        SavePage(fill.Index / FillsPerPage);
        SaveDesk();
        RefreshFills();
        _status.Text = $"FILL {fill.Name} cleared · no camera loaded.";
        return true;
    }

    /// <summary>
    /// Work Together applied replay data or the shared replay files changed on disk. An open desk
    /// loads the new pages, prefs and wall now instead of waiting for the next activation.
    /// </summary>
    void OnReplayLiveReload(ReplayLiveReloadReason reason)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => OnReplayLiveReload(reason))); return; }
        if (_disposed) return;
        _preferences = PreferencesStore.Load();
        if (!_loaded) { _pendingSharedReload = true; return; }
        ReloadSharedFiles(reason);
    }

    /// <summary>Public entry point for the main window or a test to reload the open desk now.</summary>
    public void ReloadSharedState()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(ReloadSharedState)); return; }
        if (_disposed) return;
        _preferences = PreferencesStore.Load();
        if (!_loaded) { _pendingSharedReload = true; return; }
        ReloadSharedFiles(ReplayLiveReloadReason.FilesChanged, forceBoothReload: true);
    }

    void ReloadSharedFiles(ReplayLiveReloadReason reason, bool forceBoothReload = false)
    {
        // The booth controller refreshes the camera list and replay prefs first; its version guard
        // also makes this safe if this window was opened after the notification point.
        if (_booth is not null && (forceBoothReload || _booth.SharedVersion != ReplayLiveReload.Version))
            _booth.ReloadSharedState();
        _preferences = PreferencesStore.Load();
        if (ReplayOnAir)
        {
            // Keep the replay on air intact; load the new pages as soon as it is cleared.
            _pendingSharedReload = true;
            _status.Text = "WORK TOGETHER · replay desk updated · current replay stays on air";
            return;
        }
        _pendingSharedReload = false;
        LoadDesk();
        RefreshWall();
        LoadPage(_page);
        RebuildPageStrip();
        RefreshFills();
        _status.Text = reason == ReplayLiveReloadReason.PeerUpdate
            ? "WORK TOGETHER · replay desk updated from another machine"
            : "REPLAY SWITCH · replay files reloaded";
    }

    void ApplyPendingSharedReload()
    {
        if (!_pendingSharedReload || _disposed || ReplayOnAir) return;
        _pendingSharedReload = false;
        ReloadSharedFiles(ReplayLiveReloadReason.PeerUpdate);
    }

    UIElement BuildHeader()
    {
        var header = new DockPanel { Margin = new Thickness(2, 0, 2, 10), LastChildFill = true };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var logPlay = new Button
        {
            Content = "Log Play", MinHeight = 32, MinWidth = 88, Margin = new Thickness(0, 0, 6, 0),
            ToolTip = "Save the current game state and the target fill's replay range as a play in the Review Library"
        };
        logPlay.Click += (_, _) => LogPlay();
        actions.Children.Add(logPlay);
        var plays = new Button
        {
            Content = "Plays", MinHeight = 32, MinWidth = 72, Margin = new Thickness(0, 0, 6, 0),
            ToolTip = "Open the Review Library on Plays — filter the play log, edit plays and save views"
        };
        plays.Click += (_, _) => OpenReviewLibrary(0);
        actions.Children.Add(plays);
        var cutups = new Button
        {
            Content = "Cutups", MinHeight = 32, MinWidth = 76, Margin = new Thickness(0, 0, 6, 0),
            ToolTip = "Open the Review Library on Cutups — build, trim and publish cutups"
        };
        cutups.Click += (_, _) => OpenReviewLibrary(1);
        actions.Children.Add(cutups);
        var reports = new Button
        {
            Content = "Reports", MinHeight = 32, MinWidth = 82, Margin = new Thickness(0, 0, 6, 0),
            ToolTip = "Open the Review Library on Reports — analyst report and pre-game sheet"
        };
        reports.Click += (_, _) => OpenReviewLibrary(2);
        actions.Children.Add(reports);
        var clear = new Button
        {
            Content = "CLEAR", MinHeight = 32, MinWidth = 84, Margin = new Thickness(0, 0, 6, 0),
            ToolTip = "Take the replay off the audience output: the published layout stays on screen and no source starts"
        };
        clear.Click += (_, _) => ClearReplay();
        actions.Children.Add(clear);
        var clearAll = new Button
        {
            Content = "CLEAR ALL", MinHeight = 32, MinWidth = 96, Margin = new Thickness(0, 0, 6, 0),
            ToolTip = "Clear every clip, image, replay, audio, camera and microphone from all live outputs"
        };
        clearAll.Click += (_, _) => ClearAllLiveOutputs();
        actions.Children.Add(clearAll);
        var returnLive = new Button { Content = "RETURN TO LIVE", MinHeight = 32, MinWidth = 126, Margin = new Thickness(0, 0, 6, 0) };
        returnLive.Click += (_, _) => ReturnToLive();
        actions.Children.Add(returnLive);
        _autoClipButton = new Button
        {
            Content = "AUTO CLIP · OFF", MinHeight = 32, MinWidth = 122, Margin = new Thickness(0, 0, 6, 0),
            Background = Solid("#101010"), Foreground = Solid("#F4F7FB"), BorderBrush = Solid("#2A2A2A"),
            BorderThickness = new Thickness(1), FontSize = 12
        };
        _autoClipButton.Click += (_, _) => ToggleAutoClip();
        UpdateAutoClipButton();
        actions.Children.Add(_autoClipButton);
        DockPanel.SetDock(actions, Dock.Right);
        header.Children.Add(actions);
        var titles = new StackPanel();
        titles.Children.Add(new TextBlock { Text = "REPLAY SWITCH", FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Solid("#F4F7FB") });
        titles.Children.Add(new TextBlock
        {
            Text = "Every source on one wall · pick a source into a fill · rewind it to the moment · TAKE it on that fill's own transition",
            FontSize = 10, Foreground = Solid("#8C9AAC"), Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap
        });
        // The timecode box at the top of the desk: the target fill's replay timecode plus where
        // that fill is sitting in its card.
        var timecodeRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        timecodeRow.Children.Add(new TextBlock
        {
            Text = "TIMECODE", FontSize = 9, FontWeight = FontWeights.Bold, Foreground = Solid("#7C8A9C"),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0)
        });
        timecodeRow.Children.Add(_headerTimecode);
        timecodeRow.Children.Add(_headerFillState);
        var timecodeBox = new Border
        {
            Background = Solid("#101010"), BorderBrush = Solid("#2A2A2A"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 4, 12, 4), Margin = new Thickness(0, 6, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left, Child = timecodeRow,
            ToolTip = "The venue timecode of the replay frame the target fill is showing, and where that fill is: live, scrubbed back, or on air"
        };
        titles.Children.Add(timecodeBox);
        titles.Children.Add(BuildPageStrip());
        header.Children.Add(titles);
        Grid.SetRow(header, 0);
        return header;
    }

    UIElement BuildStage()
    {
        // A grid, not a stack: the source wall takes all free height above and always shows two
        // full rows of four tiles, while the fill cards sit pinned at the bottom of the window.
        // The fill cards can never squeeze or overlap the source rows.
        var stack = new Grid { Margin = new Thickness(0, 0, 10, 0) };
        stack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        stack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        stack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 2 * WallTileHeight + 2 * WallTileGap });
        stack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var head = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 2) };
        head.Children.Add(Section("REPLAY SOURCES"));
        var nav = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _sourcePrevButton = new Button { Content = "‹", MinWidth = 26, MinHeight = 24, Padding = new Thickness(6, 1, 6, 1), FontSize = 11, ToolTip = "Previous page of replay sources" };
        _sourcePrevButton.Click += (_, _) => ChangeSourcePage(-1);
        _sourceNextButton = new Button { Content = "›", MinWidth = 26, MinHeight = 24, Padding = new Thickness(6, 1, 6, 1), FontSize = 11, ToolTip = "Next page of replay sources" };
        _sourceNextButton.Click += (_, _) => ChangeSourcePage(1);
        var addSource = new Button
        {
            Content = "＋ ADD SOURCE", MinHeight = 24, MinWidth = 96, Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(6, 0, 0, 0), FontSize = 10, FontWeight = FontWeights.SemiBold,
            ToolTip = "Add a replay source: give it a name and choose the camera whose footage it switches"
        };
        addSource.SetResourceReference(Control.BackgroundProperty, "OperatorSurfaceBrush");
        addSource.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        addSource.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
        addSource.Click += (_, _) => AddSourceDialog();
        var refresh = new Button { Content = "REFRESH", MinHeight = 24, MinWidth = 72, Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(6, 0, 0, 0), FontSize = 10 };
        refresh.SetResourceReference(Control.BackgroundProperty, "OperatorSurfaceBrush");
        refresh.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        refresh.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
        refresh.Click += (_, _) =>
        {
            _booth?.RefreshCameras();
            _wallSignature = "\u0000";
            RefreshWall();
            RefreshFootage();
        };
        nav.Children.Add(_sourcePrevButton);
        nav.Children.Add(_sourcePageLabel);
        nav.Children.Add(_sourceNextButton);
        nav.Children.Add(addSource);
        nav.Children.Add(refresh);
        DockPanel.SetDock(nav, Dock.Right);
        head.Children.Add(nav);
        DockPanel.SetDock(_wallCount, Dock.Right);
        _wallCount.Margin = new Thickness(0, 0, 8, 0);
        head.Children.Add(_wallCount);
        stack.Children.Add(head);
        var hint = new TextBlock
        {
            Text = "Sources are shown 8 per page · click to load, double-click to take · ↑ ↓ reorder · × removes from the wall",
            FontSize = 9, Foreground = Solid("#7C8A9C"), Margin = new Thickness(0, 0, 0, 3), TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetRow(hint, 1);
        stack.Children.Add(hint);

        _wall.ColumnDefinitions.Clear();
        _wall.RowDefinitions.Clear();
        for (var column = 0; column < 4; column++)
            _wall.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var row = 0; row < 2; row++)
            _wall.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = WallTileHeight });
        _wall.Margin = new Thickness(0, 0, 0, 6);
        _wall.ClipToBounds = true;
        Grid.SetRow(_wall, 2);
        stack.Children.Add(_wall);

        _fillMonitors.ColumnDefinitions.Add(new ColumnDefinition());
        _fillMonitors.ColumnDefinitions.Add(new ColumnDefinition());
        _fillMonitors.Margin = new Thickness(0, 8, 0, 0);
        _fillMonitors.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetRow(_fillMonitors, 3);
        stack.Children.Add(_fillMonitors);
        ShowFillPage();
        return stack;
    }

    Fill BuildFillCard(string title, int index)
    {
        var card = new Border
        {
            Background = Solid("#101010"), BorderBrush = Solid("#2A2A2A"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7), Padding = new Thickness(8)
        };
        var stack = new StackPanel();
        var head = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 4) };
        var name = new TextBlock { Text = title, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Solid("#F4F7FB") };
        var badge = new Border
        {
            Background = Solid("#18211C"), CornerRadius = new CornerRadius(3), Padding = new Thickness(5, 1, 5, 1),
            Child = new TextBlock { Text = "TARGET", FontSize = 8, FontWeight = FontWeights.Bold, Foreground = Solid("#8DEBCB") },
            Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Right
        };
        DockPanel.SetDock(badge, Dock.Right);
        head.Children.Add(badge);
        head.Children.Add(name);
        stack.Children.Add(head);

        var camera = new TextBlock
        {
            Text = "NO CAMERA", FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Solid("#3E4C5C"),
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 4)
        };
        stack.Children.Add(camera);

        // The fill card is two compact columns so the source wall can show two full rows above it:
        // picture, start bar and transport on the left; hand-over, source, take and tools on the right.
        var columns = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        columns.ColumnDefinitions.Add(new ColumnDefinition());
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        columns.ColumnDefinitions.Add(new ColumnDefinition());
        var left = new StackPanel();
        var right = new StackPanel();
        Grid.SetColumn(left, 0);
        Grid.SetColumn(right, 2);
        columns.Children.Add(left);
        columns.Children.Add(right);
        stack.Children.Add(columns);

        // The picture of the chosen source at its rewind point, rolling: the operator confirms the
        // source and the action before rewinding it and taking it. A fixed 16:9 canvas inside a
        // Viewbox keeps the camera picture in its correct proportions and never crops it.
        var preview = new Image { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var pictureCanvas = new Grid { Width = 320, Height = 180, Background = Solid("#0B0B0B"), ClipToBounds = true };
        pictureCanvas.Children.Add(preview);
        var pictureHost = new Grid
        {
            Background = Solid("#0B0B0B"), Height = 112, Margin = new Thickness(0, 0, 0, 4), ClipToBounds = true
        };
        pictureHost.Children.Add(new Viewbox
        {
            Stretch = Stretch.Uniform, StretchDirection = StretchDirection.Both,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center,
            Child = pictureCanvas
        });
        // The card column width decides the preview height, always at 16:9, so the picture fills
        // the card width instead of sitting in a fixed-height box.
        pictureHost.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width <= 0) return;
            var wanted = Math.Round(e.NewSize.Width * 9 / 16);
            if (Math.Abs(pictureHost.Height - wanted) > 0.5) pictureHost.Height = wanted;
        };
        left.Children.Add(pictureHost);

        // A rewind is a tape position, so it reads left to right: live at the right, further back at
        // the left, with the value in its own pill under the bar.
        var rewindHead = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 6, 0, 2) };
        rewindHead.Children.Add(new TextBlock { Text = "REPLAY START", FontSize = 9, Foreground = Solid("#7C8A9C"), VerticalAlignment = VerticalAlignment.Center });
        var rewindValue = new Border
        {
            Background = Solid("#15251F"), CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 1, 6, 1),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var rewindValueText = new TextBlock { Text = "6.0s back", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Solid("#8DEBCB") };
        rewindValue.Child = rewindValueText;
        DockPanel.SetDock(rewindValue, Dock.Right);
        rewindHead.Children.Add(rewindValue);
        left.Children.Add(rewindHead);

        var rewind = new Slider
        {
            Minimum = 0, Maximum = 60, Value = 6, Height = 26, Margin = new Thickness(0, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center, IsMoveToPointEnabled = true,
            Style = ReplaySliderStyle(), ToolTip = "Drag left for an earlier moment, right for one closer to live"
        };
        left.Children.Add(rewind);
        var scale = new DockPanel { LastChildFill = false, Margin = new Thickness(2, 0, 2, 0) };
        scale.Children.Add(new TextBlock { Text = "live", FontSize = 8, Foreground = Solid("#5C6B7E"), HorizontalAlignment = HorizontalAlignment.Right });
        var scaleBack = new TextBlock { Text = "further back", FontSize = 8, Foreground = Solid("#5C6B7E") };
        DockPanel.SetDock(scaleBack, Dock.Left);
        scale.Children.Add(scaleBack);
        left.Children.Add(scale);
        var rewindText = new TextBlock { Text = "starts 6.0s back", FontSize = 10, Foreground = Solid("#8C9AAC"), Margin = new Thickness(0, 0, 0, 4) };
        left.Children.Add(rewindText);

        // The fill's transport: press play to roll it from the start point, press it again to hold it
        // on a frame, and drag the speed bar to replay it slower or faster. A take never starts it
        // on its own, so the operator decides when the picture moves.
        var speedHead = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 2, 0, 2) };
        var speedLabel = new TextBlock { Text = "SPEED", FontSize = 9, Foreground = Solid("#7C8A9C"), VerticalAlignment = VerticalAlignment.Center };
        speedHead.Children.Add(speedLabel);
        var speedValue = new Border
        {
            Background = Solid("#15251F"), CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 1, 6, 1),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var speedValueText = new TextBlock { Text = "1.0×", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Solid("#8DEBCB") };
        speedValue.Child = speedValueText;
        DockPanel.SetDock(speedValue, Dock.Right);
        speedHead.Children.Add(speedValue);
        left.Children.Add(speedHead);
        var transport = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 2) };
        var play = new Button
        {
            Content = "▶", MinWidth = 36, MinHeight = 28, FontSize = 11, FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 6, 0), ToolTip = "Play or pause this fill's replay from its start point"
        };
        DockPanel.SetDock(play, Dock.Left);
        transport.Children.Add(play);
        var stepBack = new Button
        {
            Content = "◀|", MinWidth = 30, MinHeight = 28, FontSize = 10, Margin = new Thickness(0, 0, 4, 0),
            ToolTip = "Step one recorded frame back"
        };
        DockPanel.SetDock(stepBack, Dock.Left);
        transport.Children.Add(stepBack);
        var stepForward = new Button
        {
            Content = "|▶", MinWidth = 30, MinHeight = 28, FontSize = 10, Margin = new Thickness(0, 0, 6, 0),
            ToolTip = "Step one recorded frame forward"
        };
        DockPanel.SetDock(stepForward, Dock.Left);
        transport.Children.Add(stepForward);
        var speed = new Slider
        {
            Minimum = 0.1, Maximum = 2, Value = 1, Height = 24, VerticalAlignment = VerticalAlignment.Center,
            IsMoveToPointEnabled = true, Style = ReplaySliderStyle(),
            ToolTip = "Replay speed: left is slow motion, right is double speed"
        };
        transport.Children.Add(speed);
        left.Children.Add(transport);
        var transportText = new TextBlock
        {
            Text = "Press ▶ to roll this fill's replay at the chosen speed", FontSize = 9, Foreground = Solid("#5C6B7E"),
            Margin = new Thickness(0, 0, 0, 4), TextTrimming = TextTrimming.CharacterEllipsis
        };
        left.Children.Add(transportText);
        var speedPresets = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
        var presetButtons = new List<(double Value, Button Button)>();
        foreach (var rate in new[] { 0.25, 0.5, 1.0, 2.0 })
        {
            var preset = rate;
            var presetButton = CardButton(preset == 1.0 ? "1×" : $"{preset:0.##}×",
                $"Set the replay speed to {preset:0.##}×", marginRight: 4);
            presetButton.MinHeight = 22;
            presetButton.Padding = new Thickness(7, 1, 7, 1);
            presetButtons.Add((preset, presetButton));
            speedPresets.Children.Add(presetButton);
        }
        left.Children.Add(speedPresets);

        var transition = new ComboBox { MinHeight = 26, FontSize = 10, Margin = new Thickness(0, 0, 0, 4), Tag = index, ToolTip = "The hand-over this fill arrives on: a preset, a saved video transition, or the camera's own switch" };
        transition.ItemsSource = BuildTransitionChoices();
        transition.SelectedIndex = 0;
        right.Children.Add(transition);

        // Direct destination: the fill goes straight to the chosen Feed Manager source or feed.
        var tag = new ComboBox { MinHeight = 26, FontSize = 10, Margin = new Thickness(0, 0, 0, 4), ToolTip = "The source or feed this replay goes out on directly. GLOBAL plays in every video source; MASTER A/B drive the full-display master layers." };
        right.Children.Add(tag);

        // The real clock time of the frame this fill is showing, right under the tag.
        var timecode = new TextBlock
        {
            Text = VenueControlRuntime.TimecodeFor(), FontFamily = new FontFamily("Consolas"), FontSize = 13, FontWeight = FontWeights.Bold,
            Foreground = Solid("#8DEBCB"), Margin = new Thickness(2, 0, 0, 6),
            ToolTip = "The venue timecode of the replay frame this fill is showing, or the current venue timecode when no camera is selected"
        };
        right.Children.Add(timecode);

        var buttons = new Grid();
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        var take = new Button { Content = "TAKE", MinHeight = 34, FontSize = 11, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 3, 0) };
        var cut = new Button { Content = "CUT", MinHeight = 34, FontSize = 10, Margin = new Thickness(3, 0, 0, 0) };
        Grid.SetColumn(cut, 1);
        buttons.Children.Add(take);
        buttons.Children.Add(cut);
        right.Children.Add(buttons);
        var clear = new Button
        {
            Content = "CLEAR FILL", MinHeight = 26, FontSize = 9, Margin = new Thickness(0, 4, 0, 0),
            ToolTip = "Remove this fill's camera and replay, stop its decoder and clear its preview"
        };
        clear.Click += (_, _) => ClearFill(index);
        right.Children.Add(clear);
        var tools = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        var loopButton = CardButton("LOOP · OFF", "Loop this fill's replay from its start point back to the live edge", marginRight: 4);
        var liveEdgeButton = CardButton("LIVE EDGE", "Jump this fill's replay start to the live edge", marginRight: 4);
        var copyButton = CardButton("COPY", "Copy this fill's camera, position, speed, source, hand-over and loop", marginRight: 4);
        var pasteButton = CardButton("PASTE", "Paste the copied fill settings into this fill", marginRight: 4);
        tools.Children.Add(loopButton);
        tools.Children.Add(liveEdgeButton);
        tools.Children.Add(copyButton);
        tools.Children.Add(pasteButton);
        right.Children.Add(tools);

        var state = new TextBlock { Text = "Pick a source from the wall", FontSize = 10, Foreground = Solid("#7C8A9C"), Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
        right.Children.Add(state);
        card.Child = stack;

        // The fill starts on the show's replay rate, so its SPEED bar matches what a take will play.
        speed.Value = _session?.ReplaySpeed ?? 1;
        speedValueText.Text = $"{speed.Value:0.0}×";
        var fill = new Fill
        {
            Name = FillLetter(index), Index = index, Card = card, Badge = badge, CameraName = camera, Preview = preview,
            PictureHost = pictureHost,
            Rewind = rewind, RewindText = rewindText, RewindValue = rewindValueText,
            Play = play, Speed = speed, SpeedValue = speedValueText, TransportText = transportText,
            Transition = transition, TagBox = tag, Timecode = timecode, Take = take, Clear = clear, State = state,
            LoopButton = loopButton
        };
        _fills.Add(fill);

        card.MouseLeftButtonDown += (_, _) => SelectTarget(index);
        rewind.PreviewMouseLeftButtonDown += (_, _) => LockFillToScrub(fill);
        rewind.ValueChanged += (_, _) =>
        {
            if (_syncingFills) return;
            fill.RewindSeconds = Math.Clamp(rewind.Value, 0, rewind.Maximum);
            rewindValueText.Text = $"{fill.RewindSeconds:0.0}s back";
            rewindText.Text = RewindLabel(fill);
            // Touching the scrub bar locks this fill to the replay: stop following the live camera
            // and show the scrubbed moment instead. The lock lasts until the fill is cleared or
            // taken.
            LockFillToScrub(fill);
        };
        transition.SelectionChanged += (_, _) =>
        {
            // A page load sets the list itself; that must not write the page's own choice back.
            if (_syncingFills) return;
            if (transition.SelectedItem is TransitionChoice choice)
            {
                fill.TransitionKey = choice.Key;
                fill.TransitionText = choice.Description;
                SavePage(_page);
                SaveDesk();
            }
        };
        tag.SelectionChanged += (_, _) =>
        {
            if (_syncingFills) return;
            if (tag.SelectedItem is MediaTagChoice choice && !string.IsNullOrWhiteSpace(choice.Tag))
            {
                // Every row is a direct source or feed destination; there is no indirect Default.
                fill.Tag = MediaLibrary.NormalizeTag(choice.Tag);
                SavePage(_page);
                SaveDesk();
                RefreshFills();
                _status.Text = $"FILL {fill.Name} · direct destination {EffectiveOutputTag(fill)}";
            }
        };
        play.Click += (_, _) => ToggleTransport(fill);
        stepBack.Click += (_, _) => StepFillFrame(fill, back: true);
        stepForward.Click += (_, _) => StepFillFrame(fill, back: false);
        foreach (var (value, button) in presetButtons)
        {
            var preset = value;
            button.Click += (_, _) => SetFillSpeed(fill, preset);
        }
        loopButton.Click += (_, _) => ToggleFillLoop(fill);
        liveEdgeButton.Click += (_, _) => JumpFillToLiveEdge(fill);
        copyButton.Click += (_, _) => CopyFill(fill);
        pasteButton.Click += (_, _) => PasteFill(fill);
        speed.ValueChanged += (_, _) =>
        {
            if (_syncingFills) return;
            speedValueText.Text = $"{speed.Value:0.0}×";
            // It is the show's replay rate, so every fill and the audience decoder move together.
            _session?.SetReplaySpeed(speed.Value);
            if (fill.Feed is { } feed) feed.Speed = speed.Value;
            SavePage(_page);
        };
        speed.LostMouseCapture += (_, _) => { if (!_syncingFills) SaveDesk(); };
        speed.LostKeyboardFocus += (_, _) => { if (!_syncingFills) SaveDesk(); };
        take.Click += (_, _) => Take(index);
        cut.Click += (_, _) => Take(index, cut: true);
        return fill;
    }

    UIElement BuildSwitchPanel()
    {
        var card = new Border
        {
            Background = Solid("#0B0B0B"), BorderBrush = Solid("#222222"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(12)
        };
        var stack = new StackPanel();
        stack.Children.Add(Section("REPLAY SWITCH"));
        stack.Children.Add(new TextBlock
        {
            Text = "Rewind holds the chosen angle back from the Live Edge. A take starts that replay there and brings it in on the fill's hand-over.",
            FontSize = 10, Foreground = Solid("#8C9AAC"), TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6)
        });
        stack.Children.Add(_onAir);
        stack.Children.Add(BuildGoToTcPanel());

        stack.Children.Add(new Separator { Margin = new Thickness(0, 12, 0, 10), Opacity = 0.3 });
        stack.Children.Add(Section("TARGET FILL"));
        stack.Children.Add(_targetLabel);
        var targetRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        var targetA = new Button { Content = "FILL A", MinHeight = 30, MinWidth = 92, Margin = new Thickness(0, 0, 6, 0) };
        var targetB = new Button { Content = "FILL B", MinHeight = 30, MinWidth = 92 };
        targetA.Click += (_, _) => SelectTarget(0);
        targetB.Click += (_, _) => SelectTarget(1);
        targetRow.Children.Add(targetA);
        targetRow.Children.Add(targetB);
        stack.Children.Add(targetRow);

        stack.Children.Add(new Separator { Margin = new Thickness(0, 12, 0, 10), Opacity = 0.3 });
        stack.Children.Add(Section("REWIND"));
        var jog = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var step in new[] { -5.0, -1.0, -0.5, 0.5, 1.0, 5.0 })
        {
            var value = step;
            var button = new Button
            {
                Content = value > 0 ? $"+{value:0.#}s" : $"{value:0.#}s", MinHeight = 28, MinWidth = 52,
                Margin = new Thickness(0, 0, 4, 4), FontSize = 10,
                ToolTip = value < 0 ? "Rewind further back from live" : "Move the start closer to live"
            };
            button.Click += (_, _) => Jog(value);
            jog.Children.Add(button);
        }
        stack.Children.Add(jog);
        stack.Children.Add(new TextBlock
        {
            Text = "RETURN TO LIVE takes the replay off air and puts the published layout back.",
            FontSize = 10, Foreground = Solid("#7C8A9C"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0)
        });
        stack.Children.Add(new Separator { Margin = new Thickness(0, 12, 0, 10), Opacity = 0.3 });
        stack.Children.Add(Section("QUICK GUIDE"));
        stack.Children.Add(new TextBlock
        {
            Text = "1 · Click a source from the wall.\n2 · Drag its rewind bar to the moment.\n"
                + "3 · Pick its hand-over and source.\n4 · TAKE sends that fill to programme.\n"
                + "Every action here has a key: Settings · Keybinds · Replay Switch.",
            FontSize = 10, Foreground = Solid("#8C9AAC"), TextWrapping = TextWrapping.Wrap, LineHeight = 18
        });
        card.Child = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        return card;
    }

    UIElement BuildGoToTcPanel()
    {
        var panel = new Border
        {
            Background = Solid("#101010"), BorderBrush = Solid("#2A2A2A"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(8), Margin = new Thickness(0, 10, 0, 0)
        };
        var stack = new StackPanel();
        stack.Children.Add(Section("GO TO TC"));
        var row = new DockPanel { LastChildFill = true };
        var apply = new Button
        {
            Content = "APPLY", MinHeight = 28, MinWidth = 58, Margin = new Thickness(6, 0, 0, 0), FontSize = 10,
            ToolTip = "Jump the target fill to this timecode or seconds-back value"
        };
        apply.Click += (_, _) => ApplyGoToTc();
        DockPanel.SetDock(apply, Dock.Right);
        row.Children.Add(apply);
        _goToBox = new ComboBox
        {
            IsEditable = true, IsTextSearchEnabled = false, StaysOpenOnEdit = true,
            MinHeight = 28, FontSize = 12, FontFamily = new FontFamily("Consolas"),
            ItemsSource = _goToHistory.ToArray(),
            ToolTip = "Type a venue timecode HH:MM:SS:FF, or seconds back from live (for example 12 or 12.5). Pick a recent entry from the list."
        };
        _goToBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            ApplyGoToTc();
            e.Handled = true;
        };
        _goToBox.SelectionChanged += (_, _) =>
        {
            if (_syncingGoTo) return;
            if (_goToBox?.SelectedItem is string value) _goToBox.Text = value;
        };
        row.Children.Add(_goToBox);
        stack.Children.Add(row);
        stack.Children.Add(new TextBlock
        {
            Text = "HH:MM:SS:FF or seconds back from live. Successful entries stay in the list.",
            FontSize = 9, Foreground = Solid("#7C8A9C"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0)
        });
        panel.Child = stack;
        return panel;
    }

    static Button CardButton(string content, string tip, double marginRight = 4) => new()
    {
        Content = content, MinHeight = 24, FontSize = 9, Padding = new Thickness(7, 1, 7, 1),
        Margin = new Thickness(0, 0, marginRight, 4), Background = Solid("#141414"), Foreground = Solid("#F4F7FB"),
        BorderBrush = Solid("#2A2A2A"), BorderThickness = new Thickness(1), ToolTip = tip
    };

    static TextBlock Section(string text)
    {
        var block = new TextBlock { Text = text, FontSize = 10, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 5) };
        block.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        return block;
    }

    void SelectTarget(int index)
    {
        var next = Math.Clamp(index, 0, FillCount - 1);
        // A fill on a page that is not open yet opens its page, up to the 12-fill cap.
        while (_pages.Count <= next / FillsPerPage && _pages.Count < MaxPages) _pages.Add(NewPage());
        if (_pages.Count == 0) _pages.Add(NewPage());
        if (next / FillsPerPage != _page && next / FillsPerPage < _pages.Count)
        {
            SavePage(_page);
            CloseOtherPagePreviews(next / FillsPerPage);
            _page = next / FillsPerPage;
            LoadPage(_page);
            RebuildPageStrip();
            SaveDesk();
        }
        _target = next;
        for (var step = 0; step < _fills.Count; step++)
            _fills[step].Badge.Visibility = step == _target ? Visibility.Visible : Visibility.Collapsed;
        _targetLabel.Text = $"Sources load into FILL {FillLetter(_target)}.";
        RefreshFills();
        NotifyShared();
    }

    /// <summary>Shows the two fill cards of the current page (A/B, C/D, E/F or G/H).</summary>
    void ShowFillPage()
    {
        var first = _page * FillsPerPage;
        _fillMonitors.Children.Clear();
        for (var slot = 0; slot < FillsPerPage; slot++)
        {
            if (first + slot >= _fills.Count) break;
            var card = _fills[first + slot].Card;
            card.Margin = slot == 0 ? new Thickness(0, 0, 5, 0) : new Thickness(5, 0, 0, 0);
            Grid.SetColumn(card, slot);
            _fillMonitors.Children.Add(card);
        }
    }

    /// <summary>Stops the decoders of fills that are no longer on the desk's page, unless one of
    /// them is on air. Their prepared state stays in memory and on disk.</summary>
    void CloseOtherPagePreviews(int keepPage)
    {
        foreach (var fill in _fills)
        {
            if (fill.Index / FillsPerPage == keepPage || fill.Index == _onAirFill) continue;
            DetachLive(fill);
            ClosePreview(fill);
            fill.Playing = false;
        }
    }

    void SharedPreviewChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(SharedPreviewChanged); return; }
        if (PreviewSync.LastChange == PreviewChange.Live) return;
        _wallSignature = "\\u0000";
        RefreshWall();
        RefreshFills();
    }

    /// <summary>
    /// The source list: every Feed Manager source that resolves to a camera, rebuilt only when the
    /// source names or their assigned cameras change so live pictures keep their handlers.
    /// </summary>
    void ChangeSourcePage(int delta)
    {
        var pages = Math.Max(1, (ReplaySources().Count + SourcesPerPage - 1) / SourcesPerPage);
        var next = Math.Clamp(_sourcePage + delta, 0, pages - 1);
        if (next == _sourcePage) return;
        _sourcePage = next;
        RefreshWall();
        SaveDesk();
    }

    void RefreshWall()
    {
        var sources = ReplaySources();
        var pageCount = Math.Max(1, (sources.Count + SourcesPerPage - 1) / SourcesPerPage);
        _sourcePage = Math.Clamp(_sourcePage, 0, pageCount - 1);
        _sourcePageLabel.Text = $"PAGE {_sourcePage + 1} / {pageCount}";
        _sourcePageLabel.ToolTip = $"Replay source page {_sourcePage + 1} of {pageCount} · separate from fill pages";
        if (_sourcePrevButton is not null) _sourcePrevButton.IsEnabled = _sourcePage > 0;
        if (_sourceNextButton is not null) _sourceNextButton.IsEnabled = _sourcePage + 1 < pageCount;
        var signature = $"{_sourcePage}/{pageCount}#" + string.Join("|", sources.Select(source =>
            $"{source.Name}:{source.CameraIndex}:{source.CameraLabel}:{source.OutputTag}:{source.IsMaster}"));
        if (signature == _wallSignature) return;
        _wallSignature = signature;
        DetachWall();
        _wall.Children.Clear();
        WallCountLabel(sources.Count);
        if (sources.Count == 0)
        {
            _wall.Children.Add(new TextBlock
            {
                Text = "No camera sources found. Assign a camera to a source in Feed Manager, or connect a camera and press REFRESH.",
                FontSize = 11, Foreground = Solid("#8A98AA"), Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap
            });
            return;
        }
        var start = _sourcePage * SourcesPerPage;
        for (var offset = 0; offset < SourcesPerPage && start + offset < sources.Count; offset++)
        {
            var tile = SourceTile(sources[start + offset]);
            Grid.SetColumn(tile, offset % 4);
            Grid.SetRow(tile, offset / 4);
            _wall.Children.Add(tile);
        }
    }

    void WallCountLabel(int count) => _wallCount.Text = $"{count} SOURCE{(count == 1 ? "" : "S")}";

    /// <summary>One wall tile: a source name, the camera its footage comes from and the rewind depth.</summary>
    UIElement SourceTile(ReplaySource source)
    {
        var card = new Border
        {
            MinHeight = WallTileHeight - WallTileGap, Margin = new Thickness(WallTileGap / 2), ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            CornerRadius = new CornerRadius(6), Background = Solid("#101010"), BorderBrush = Solid("#2A2A2A"),
            BorderThickness = new Thickness(1), Cursor = System.Windows.Input.Cursors.Hand, Tag = source.Name,
            ToolTip = $"{source.Name}\nCamera: {source.CameraLabel}\nDirect destination: {source.OutputTag}"
                + (source.IsMaster ? "\nMaster feed · drives its full-display master channel" : "")
                + "\n↑ ↓ move the source · × removes it from the wall"
        };
        var stack = new Grid { ClipToBounds = true };
        stack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        stack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        stack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        // A fixed 16:9 canvas inside a Viewbox draws the camera at its own proportions, uncropped
        // and centred on the tile's black background, whatever size the wall cell happens to be.
        var picture = new Image { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var pictureCanvas = new Grid { Width = 320, Height = 180, Background = Solid("#080808"), ClipToBounds = true };
        pictureCanvas.Children.Add(picture);
        var frame = new Border
        {
            Background = Solid("#080808"), MinHeight = 38, ClipToBounds = true,
            CornerRadius = new CornerRadius(4, 4, 0, 0),
            Child = new Viewbox
            {
                Stretch = Stretch.Uniform, StretchDirection = StretchDirection.Both,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Child = pictureCanvas
            }
        };
        Grid.SetRow(frame, 0);
        stack.Children.Add(frame);
        Button TileButton(string text, string tip, Action click)
        {
            var button = new Button
            {
                Content = text, Width = 20, Height = 18, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
                Margin = new Thickness(2, 0, 0, 0), FontSize = 9, FontWeight = FontWeights.Bold,
                Background = Solid("#E60A0A0A"), Foreground = Solid("#D5DEE8"),
                BorderBrush = Solid("#3E4E60"), BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand, ToolTip = tip
            };
            ThemeManager.SetSkipTheme(button, true);
            button.Click += (_, _) => click();
            return button;
        }
        var controls = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 3, 0)
        };
        controls.Children.Add(TileButton("↑", "Move this source earlier", () => MoveReplaySource(source.Name, -1, out _)));
        controls.Children.Add(TileButton("↓", "Move this source later", () => MoveReplaySource(source.Name, 1, out _)));
        controls.Children.Add(TileButton("×", "Remove this source from Replay Switch", () => RemoveReplaySource(source.Name, out _)));
        Grid.SetRow(controls, 0);
        stack.Children.Add(controls);
        var nameText = new TextBlock
        {
            Text = source.Name, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Solid("#F4F7FB"),
            Margin = new Thickness(6, 2, 6, 0), TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetRow(nameText, 1);
        stack.Children.Add(nameText);
        var prefix = source.IsMaster ? $"MASTER · {source.OutputTag}" : source.CameraLabel;
        var depth = _booth?.CameraDepth(source.CameraIndex) ?? 0;
        var depthText = new TextBlock
        {
            Text = depth > 0.5 ? $"{prefix} · {depth:0}s" : $"{prefix} · recording",
            FontSize = 9, Foreground = depth > 0.5 ? Solid("#8DEBCB") : Solid("#8C9AAC"),
            Margin = new Thickness(6, 0, 6, 1), TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = $"{source.CameraLabel} · rewindable footage"
        };
        Grid.SetRow(depthText, 2);
        stack.Children.Add(depthText);
        _tileDepths.Add((source.CameraIndex, depthText, prefix));
        card.Child = stack;

        var feed = CameraFeed.Get(source.CameraIndex);
        if (feed.LastFrame is { } latest) picture.Source = latest;
        Action<BitmapSource> handler = bitmap =>
        {
            if (Dispatcher.CheckAccess()) picture.Source = bitmap;
            else Dispatcher.BeginInvoke(() => picture.Source = bitmap);
        };
        feed.FrameReady += handler;
        _wallHandlers.Add((feed, handler));

        // One click loads the source; a second click on the same tile loads and takes it. The
        // tile's own ↑ ↓ × buttons must never load or take the source.
        card.MouseLeftButtonDown += (_, e) =>
        {
            if (IsInsideButton(e.OriginalSource)) return;
            LoadSource(source);
            if (e.ClickCount >= 2) Take(_target);
        };
        card.MouseRightButtonUp += (_, e) =>
        {
            if (IsInsideButton(e.OriginalSource)) return;
            LoadSource(source); Take(_target, cut: true);
        };
        return card;
    }

    /// <summary>True when a mouse event came from a button (or something inside one).</summary>
    static bool IsInsideButton(object? source) => FindButtonAncestor(source) is not null;

    static Button? FindButtonAncestor(object? source)
    {
        var current = source as DependencyObject;
        while (current is not null)
        {
            if (current is Button button) return button;
            current = current switch
            {
                Visual or System.Windows.Media.Media3D.Visual3D => VisualTreeHelper.GetParent(current),
                FrameworkContentElement content => content.Parent,
                _ => LogicalTreeHelper.GetParent(current)
            };
        }
        return null;
    }

    void DetachWall()
    {
        foreach (var (feed, handler) in _wallHandlers) feed.FrameReady -= handler;
        _wallHandlers.Clear();
        _tileDepths.Clear();
    }

    /// <summary>The angles the desk can replay: the booth's own list, else the session's cameras.</summary>
    IReadOnlyList<ReplayBoothCamera> Cameras()
    {
        if (_booth is not null)
        {
            var all = _booth.AllCameras;
            if (all.Count > 0) return all;
            if (_booth.Cameras.Count > 0) return _booth.Cameras;
        }
        return (_session?.CameraDevices() ?? [])
            .Select(device => new ReplayBoothCamera(device.Index, device.Label))
            .ToArray();
    }

    /// <summary>
    /// Every source the desk can switch that resolves to a replayable camera. Sources come from
    /// Feed Manager (built-ins, custom sources, feeds and camera route tags); a regular feed uses
    /// its input source, while a master feed Defaults to its MASTER A/B channel. When no source is
    /// assigned to any camera yet, the raw cameras remain as a fallback so the desk still works.
    /// </summary>
    IReadOnlyList<ReplaySource> ReplaySources()
    {
        var result = new List<ReplaySource>();
        if (_session is not null)
        {
            var store = FeedManagerStore.Load();
            store.Normalize();
            var names = store.AllSourceNames(_session, _preferences, _catalog);
            var feeds = store.Feeds.Where(feed => feed.Kind != MediaFeedKind.Program)
                .GroupBy(feed => FeedManagerStore.CleanName(feed.Name), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rawName in names)
            {
                var name = MediaLibrary.NormalizeSource(rawName);
                if (name.Length == 0 || !seen.Add(name)) continue;
                if (IsSourceHidden(name)) continue;
                feeds.TryGetValue(FeedManagerStore.CleanName(name), out var feed);
                var input = name;
                var output = name;
                var isMaster = false;
                if (feed is not null)
                {
                    if (feed.Kind == MediaFeedKind.Master)
                    {
                        isMaster = true;
                        output = MediaLibrary.CanonicalMasterTag(feed.Channel);
                        if (output.Length == 0) output = MediaLibrary.CanonicalMasterTag(feed.Name);
                        if (output.Length == 0) output = MediaLibrary.MasterATag;
                        input = string.IsNullOrWhiteSpace(feed.Source) ? feed.Name : MediaLibrary.NormalizeSource(feed.Source);
                    }
                    else
                    {
                        output = MediaLibrary.NormalizeSource(feed.Name);
                        input = string.IsNullOrWhiteSpace(feed.Source) ? feed.Name : MediaLibrary.NormalizeSource(feed.Source);
                    }
                }
                else if (MediaLibrary.CanonicalMasterTag(name) is { Length: > 0 } master)
                {
                    isMaster = true;
                    output = master;
                }
                var camera = FindSourceCamera(input, store);
                if (camera is null && !string.Equals(input, name, StringComparison.OrdinalIgnoreCase))
                    camera = FindSourceCamera(name, store);
                if (camera is null) continue;
                result.Add(new ReplaySource(name, camera.CameraIndex, camera.Label,
                    MediaLibrary.NormalizeTag(output), isMaster));
            }
        }
        if (result.Count > 0) return OrderSources(result, applyHidden: false);
        // No source resolves to a camera yet: keep the desk usable with the booth's cameras and
        // preserve the legacy REPLAY output source for a raw-camera take.
        var fallback = Cameras().Select(camera => new ReplaySource(
            string.IsNullOrWhiteSpace(camera.Label) ? $"Camera {camera.Index + 1}" : camera.Label,
            camera.Index,
            string.IsNullOrWhiteSpace(camera.Label) ? CameraFeed.CameraName(camera.Index) : camera.Label,
            ReplaySelection.DefaultTag)).ToList();
        return OrderSources(fallback.Where(source => !IsSourceHidden(source.Name)).ToList(), applyHidden: false);
    }

    bool IsSourceHidden(string? name)
    {
        var clean = MediaLibrary.NormalizeSource(name);
        if (clean.Length == 0) return false;
        return _hiddenSources.Any(item => string.Equals(MediaLibrary.NormalizeSource(item), clean, StringComparison.OrdinalIgnoreCase));
    }

    void UnhideSource(string? name)
    {
        var clean = MediaLibrary.NormalizeSource(name);
        if (clean.Length == 0) return;
        _hiddenSources.RemoveAll(item => string.Equals(MediaLibrary.NormalizeSource(item), clean, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Orders sources by the operator's saved source order; names not listed keep their natural order.</summary>
    List<ReplaySource> OrderSources(List<ReplaySource> sources, bool applyHidden = true)
    {
        var visible = applyHidden ? sources.Where(source => !IsSourceHidden(source.Name)).ToList() : sources;
        var ordered = new List<ReplaySource>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in _sourceOrder)
        {
            var wanted = MediaLibrary.NormalizeSource(name);
            var match = visible.FirstOrDefault(source =>
                string.Equals(MediaLibrary.NormalizeSource(source.Name), wanted, StringComparison.OrdinalIgnoreCase));
            if (match is not null && used.Add(match.Name)) ordered.Add(match);
        }
        foreach (var source in visible)
            if (used.Add(source.Name)) ordered.Add(source);
        return ordered;
    }

    /// <summary>Finds the camera assigned to one source: a registered source path, a camera's own
    /// source list, or a Camera Switch route tag that names the source.</summary>
    MediaEntry? FindSourceCamera(string source, FeedManagerStore store)
    {
        if (_session is null) return null;
        var wanted = MediaLibrary.NormalizeSource(source);
        if (wanted.Length == 0) return null;
        var registered = store.Sources.FirstOrDefault(item =>
            string.Equals(MediaLibrary.NormalizeSource(item.Name), wanted, StringComparison.OrdinalIgnoreCase));
        if (registered is not null && !string.IsNullOrWhiteSpace(registered.Path))
        {
            var byPath = _session.Library.FirstOrDefault(entry => entry.IsCamera
                && string.Equals(entry.Path, registered.Path, StringComparison.OrdinalIgnoreCase));
            if (byPath is not null) return byPath;
            if (MediaLibrary.CameraIndex(registered.Path) is int device)
            {
                var existing = _session.Library.FirstOrDefault(entry => entry.IsCamera && entry.CameraIndex == device);
                if (existing is not null) return existing;
                return new MediaEntry(MediaLibrary.CameraPath(device), wanted, Name: registered.Name, CameraDevice: device);
            }
        }
        // GLOBAL is an output tag, not a camera: only a camera explicitly tagged GLOBAL belongs to
        // it. SourceMatches(GLOBAL, tag) would otherwise match every non-master camera.
        var anyWanted = MediaLibrary.IsAnyTag(wanted);
        var matching = _session.Library.Where(entry => entry.IsCamera
            && entry.TagList.Any(tag => anyWanted
                ? MediaLibrary.IsAnyTag(tag)
                : MediaLibrary.SourceMatches(wanted, tag))).ToList();
        if (matching.Count > 0) return matching[^1];
        var route = _preferences.CameraRoutes.FirstOrDefault(item => item?.TagOverride is { Length: > 0 } tags
            && MediaLibrary.SplitTags(tags).Any(tag => MediaLibrary.SourceMatches(wanted, tag)));
        if (route is not null)
        {
            var byIndex = _session.Library.LastOrDefault(entry => entry.IsCamera && entry.CameraIndex == route.CameraIndex);
            if (byIndex is not null) return byIndex;
            return new MediaEntry(MediaLibrary.CameraPath(route.CameraIndex), wanted,
                Name: CameraFeed.CameraName(route.CameraIndex), CameraDevice: route.CameraIndex);
        }
        return null;
    }

    string CameraPathFor(int cameraIndex)
    {
        var entry = _session?.Library.FirstOrDefault(item => item.IsCamera && item.CameraIndex == cameraIndex);
        return entry is { Path.Length: > 0 } ? entry.Path : MediaLibrary.CameraPath(cameraIndex);
    }

    /// <summary>
    /// Creates or updates a replay source: a Feed Manager source whose path points at the chosen
    /// camera. The source is saved to feed-manager.json, so it survives a restart and resolves in
    /// <see cref="ReplaySources"/> like any other source.
    /// </summary>
    public bool AddReplaySource(string? sourceName, int cameraIndex, out string message)
    {
        var clean = FeedManagerStore.CleanName(sourceName);
        if (clean.Length == 0)
        {
            message = "REPLAY SOURCE · type a name for the source first";
            return false;
        }
        if (cameraIndex < 0)
        {
            message = "REPLAY SOURCE · choose a camera for the source";
            return false;
        }
        var path = CameraPathFor(cameraIndex);
        var store = FeedManagerStore.Load();
        store.Normalize();
        var existing = store.Sources.FirstOrDefault(source =>
            string.Equals(source.Name, clean, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            existing.Kind = "Camera";
            existing.Path = path;
            existing.Custom = true;
            message = $"REPLAY SOURCE · updated {clean} → CAM {cameraIndex + 1}";
        }
        else
        {
            var added = store.AddSource(clean, "Camera", path);
            if (added is null)
            {
                message = "REPLAY SOURCE · could not create the source";
                return false;
            }
            added.Kind = "Camera";
            added.Path = path;
            added.Custom = true;
            message = $"REPLAY SOURCE · added {clean} → CAM {cameraIndex + 1}";
        }
        if (!store.Save())
        {
            message = "REPLAY SOURCE · could not save feed-manager.json";
            return false;
        }
        UnhideSource(clean);
        _preferences = PreferencesStore.Load();
        var sources = ReplaySources();
        var index = sources.ToList().FindIndex(source =>
            string.Equals(source.Name, clean, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) _sourcePage = index / SourcesPerPage;
        _wallSignature = "\u0000";
        RefreshWall();
        RefreshFootage();
        SaveDesk();
        return true;
    }

    /// <summary>
    /// Removes a source from the Replay Switch wall. A custom Feed Manager source is deleted from
    /// feed-manager.json; built-in, feed, library and camera-route sources are hidden by name and
    /// the hidden list is saved with the desk, so they stay off the wall until added again.
    /// </summary>
    public bool RemoveReplaySource(string? sourceName, out string message)
    {
        var clean = FeedManagerStore.CleanName(sourceName);
        if (clean.Length == 0)
        {
            message = "REPLAY SOURCE · choose a source to remove";
            _status.Text = message;
            return false;
        }
        var wanted = MediaLibrary.NormalizeSource(clean);
        var before = ReplaySources();
        var match = before.FirstOrDefault(source =>
            string.Equals(MediaLibrary.NormalizeSource(source.Name), wanted, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            message = $"REPLAY SOURCE · {clean} is not on the replay wall";
            _status.Text = message;
            return false;
        }
        var displayName = MediaLibrary.NormalizeSource(match.Name);
        var store = FeedManagerStore.Load();
        store.Normalize();
        var custom = store.Sources.FirstOrDefault(source => source.Custom
            && string.Equals(MediaLibrary.NormalizeSource(source.Name), wanted, StringComparison.OrdinalIgnoreCase));
        if (custom is not null)
        {
            store.RemoveSource(custom.Name);
            if (!store.Save())
            {
                message = "REPLAY SOURCE · could not save feed-manager.json";
                _status.Text = message;
                return false;
            }
        }
        if (!IsSourceHidden(displayName)) _hiddenSources.Add(displayName);
        _sourceOrder.RemoveAll(name =>
            string.Equals(MediaLibrary.NormalizeSource(name), displayName, StringComparison.OrdinalIgnoreCase));
        _preferences = PreferencesStore.Load();
        _wallSignature = "\u0000";
        var sources = ReplaySources();
        var pages = Math.Max(1, (sources.Count + SourcesPerPage - 1) / SourcesPerPage);
        _sourcePage = Math.Clamp(_sourcePage, 0, pages - 1);
        RefreshWall();
        RefreshFootage();
        SaveDesk();
        message = $"REPLAY SOURCE · removed {displayName}";
        _status.Text = message;
        return true;
    }

    /// <summary>
    /// Adds an existing Feed Manager feed or source to the replay wall, if it resolves to a replay
    /// camera. The source is saved with the camera's path so it stays on the wall after a restart.
    /// </summary>
    public bool AddReplaySourceFromFeed(string? feedOrSourceName, out string message)
    {
        var clean = FeedManagerStore.CleanName(feedOrSourceName);
        if (clean.Length == 0)
        {
            message = "REPLAY SOURCE · choose a feed or source first";
            _status.Text = message;
            return false;
        }
        var store = FeedManagerStore.Load();
        store.Normalize();
        var name = MediaLibrary.NormalizeSource(clean);
        var feed = store.Feeds.FirstOrDefault(item => item.Kind != MediaFeedKind.Program
            && string.Equals(MediaLibrary.NormalizeSource(item.Name), name, StringComparison.OrdinalIgnoreCase));
        var input = feed is not null
            ? (string.IsNullOrWhiteSpace(feed.Source) ? MediaLibrary.NormalizeSource(feed.Name) : MediaLibrary.NormalizeSource(feed.Source))
            : name;
        var camera = FindSourceCamera(input, store);
        if (camera is null && !string.Equals(input, name, StringComparison.OrdinalIgnoreCase)) camera = FindSourceCamera(name, store);
        if (camera is null)
        {
            message = "REPLAY SOURCE · that feed/source has no replay camera assigned. Assign a camera to it in Feed Manager first.";
            _status.Text = message;
            return false;
        }
        var path = CameraPathFor(camera.CameraIndex);
        var kind = feed is not null ? "Feed" : "Source";
        var displayName = feed is not null ? MediaLibrary.NormalizeSource(feed.Name) : name;
        var existing = store.Sources.FirstOrDefault(item =>
            string.Equals(MediaLibrary.NormalizeSource(item.Name), displayName, StringComparison.OrdinalIgnoreCase));
        var created = existing is null;
        if (existing is not null)
        {
            existing.Kind = kind;
            existing.Path = path;
            existing.Custom = true;
        }
        else
        {
            var added = store.AddSource(displayName, kind, path);
            if (added is null)
            {
                message = "REPLAY SOURCE · could not create the source";
                _status.Text = message;
                return false;
            }
            added.Kind = kind;
            added.Path = path;
            added.Custom = true;
        }
        // A feed whose own input source does not resolve keeps working by following the registered
        // source that now carries its name and camera path.
        if (feed is not null && FindSourceCamera(input, store) is null)
            feed.Source = MediaLibrary.NormalizeSource(feed.Name);
        if (!store.Save())
        {
            message = "REPLAY SOURCE · could not save feed-manager.json";
            _status.Text = message;
            return false;
        }
        UnhideSource(displayName);
        _preferences = PreferencesStore.Load();
        var sources = ReplaySources();
        var index = sources.ToList().FindIndex(source =>
            string.Equals(MediaLibrary.NormalizeSource(source.Name), displayName, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) _sourcePage = index / SourcesPerPage;
        _wallSignature = "\u0000";
        RefreshWall();
        RefreshFootage();
        SaveDesk();
        var cameraLabel = string.IsNullOrWhiteSpace(camera.Label) ? CameraFeed.CameraName(camera.CameraIndex) : camera.Label;
        message = $"REPLAY SOURCE · {(created ? "added" : "updated")} {displayName} → {cameraLabel}";
        _status.Text = message;
        return true;
    }

    /// <summary>Moves one source one place earlier (delta -1) or later (delta +1) on the replay wall.</summary>
    public bool MoveReplaySource(string? sourceName, int delta, out string message)
    {
        var clean = MediaLibrary.NormalizeSource(sourceName);
        if (clean.Length == 0 || delta == 0)
        {
            message = "REPLAY SOURCE · choose a source to move";
            _status.Text = message;
            return false;
        }
        var names = ReplaySources().Select(source => MediaLibrary.NormalizeSource(source.Name)).ToList();
        var index = names.FindIndex(name => string.Equals(name, clean, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            message = $"REPLAY SOURCE · {clean} is not on the replay wall";
            _status.Text = message;
            return false;
        }
        var target = index + delta;
        if (target < 0 || target >= names.Count)
        {
            message = $"REPLAY SOURCE · {names[index]} cannot move further";
            _status.Text = message;
            return false;
        }
        var moved = names[index];
        (names[index], names[target]) = (names[target], names[index]);
        _sourceOrder.Clear();
        _sourceOrder.AddRange(names);
        _wallSignature = "\u0000";
        RefreshWall();
        SaveDesk();
        message = $"REPLAY SOURCE · moved {moved} ({index + 1} → {target + 1})";
        _status.Text = message;
        return true;
    }

    void AddSourceDialog()
    {
        var cameras = Cameras();
        var choices = cameras
            .GroupBy(camera => camera.Index)
            .Select(group =>
            {
                var camera = group.First();
                var label = string.IsNullOrWhiteSpace(camera.Label) ? CameraFeed.CameraName(camera.Index) : camera.Label;
                return new CameraChoice(camera.Index, label, CameraPathFor(camera.Index));
            })
            .OrderBy(choice => choice.Index)
            .ToList();
        var feedChoices = new List<FeedSourceChoice>();
        var seenFeed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var store = FeedManagerStore.Load();
            store.Normalize();
            foreach (var feed in store.Feeds.Where(item => item.Kind != MediaFeedKind.Program))
            {
                var name = MediaLibrary.NormalizeSource(feed.Name);
                if (name.Length == 0 || !seenFeed.Add(name)) continue;
                feedChoices.Add(new FeedSourceChoice(name, $"FEED · {name}"));
            }
            foreach (var raw in store.AllSourceNames(_session, _preferences, _catalog))
            {
                var name = MediaLibrary.NormalizeSource(raw);
                if (name.Length == 0 || !seenFeed.Add(name)) continue;
                if (string.Equals(name, MediaLibrary.DefaultTag, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, MediaLibrary.ReplayTagName, StringComparison.OrdinalIgnoreCase)
                    || MediaLibrary.IsAnyTag(name)) continue;
                feedChoices.Add(new FeedSourceChoice(name, $"SOURCE · {name}"));
            }
        }
        catch { }
        if (choices.Count == 0 && feedChoices.Count == 0)
        {
            _status.Text = "REPLAY SOURCE · no cameras or Feed Manager feeds/sources available. Connect a camera or add a feed/source in Feed Manager first.";
            return;
        }
        var dialog = new Window
        {
            Title = "Add replay source", Width = 460, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this, ShowInTaskbar = false, FontFamily = new FontFamily("Segoe UI"), FontSize = 12
        };
        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock { Text = "ADD REPLAY SOURCE", FontSize = 15, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 4) });
        root.Children.Add(new TextBlock
        {
            Text = "Choose a camera and name a new source, or pick an existing Feed Manager feed or source that already has a replay camera assigned.",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 0, 0, 12)
        });
        root.Children.Add(new TextBlock { Text = "Kind", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        var modeBox = new ComboBox
        {
            MinHeight = 32, Margin = new Thickness(0, 0, 0, 10),
            ToolTip = "Add a source around a camera, or add an existing Feed Manager feed/source to the replay wall"
        };
        modeBox.ItemsSource = new[]
        {
            new SourceModeChoice(false, "Camera · name a source and pick the camera"),
            new SourceModeChoice(true, "Feed / source · use an existing Feed Manager entry")
        };
        root.Children.Add(modeBox);

        var cameraPanel = new StackPanel();
        cameraPanel.Children.Add(new TextBlock { Text = "Source name", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        var nameBox = new TextBox
        {
            MinHeight = 32, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 0, 0, 10),
            ToolTip = "The name shown on the source wall and used as its direct destination"
        };
        cameraPanel.Children.Add(nameBox);
        cameraPanel.Children.Add(new TextBlock { Text = "Camera", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        var cameraBox = new ComboBox
        {
            MinHeight = 32, ItemsSource = choices, SelectedIndex = choices.Count > 0 ? 0 : -1, Margin = new Thickness(0, 0, 0, 10),
            ToolTip = "The camera whose replay footage this source switches"
        };
        cameraPanel.Children.Add(cameraBox);
        root.Children.Add(cameraPanel);

        var feedPanel = new StackPanel { Visibility = Visibility.Collapsed };
        feedPanel.Children.Add(new TextBlock { Text = "Feed / source", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        var feedBox = new ComboBox
        {
            MinHeight = 32, ItemsSource = feedChoices, SelectedIndex = feedChoices.Count > 0 ? 0 : -1, Margin = new Thickness(0, 0, 0, 10),
            ToolTip = "A Feed Manager feed or source. It appears on the replay wall when it resolves to a replay camera."
        };
        feedPanel.Children.Add(feedBox);
        feedPanel.Children.Add(new TextBlock
        {
            Text = "The feed/source must already have a camera assigned in Feed Manager (or through camera routing).",
            TextWrapping = TextWrapping.Wrap, FontSize = 10, Opacity = 0.7, Margin = new Thickness(0, 0, 0, 8)
        });
        root.Children.Add(feedPanel);

        var error = new TextBlock
        {
            Foreground = Solid("#FF9B9B"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8),
            Visibility = Visibility.Collapsed
        };
        root.Children.Add(error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button
        {
            Content = "CANCEL", MinWidth = 88, MinHeight = 32, Padding = new Thickness(12, 4, 12, 4),
            Margin = new Thickness(0, 0, 8, 0), IsCancel = true
        };
        var save = new Button
        {
            Content = "ADD SOURCE", MinWidth = 112, MinHeight = 32, Padding = new Thickness(12, 4, 12, 4),
            FontWeight = FontWeights.Bold, IsDefault = true
        };
        save.SetResourceReference(Control.BackgroundProperty, "Accent");
        save.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        save.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");

        bool FromFeed() => modeBox.SelectedItem is SourceModeChoice { FromFeed: true };
        void SyncMode()
        {
            var fromFeed = FromFeed();
            cameraPanel.Visibility = fromFeed ? Visibility.Collapsed : Visibility.Visible;
            feedPanel.Visibility = fromFeed ? Visibility.Visible : Visibility.Collapsed;
            error.Visibility = Visibility.Collapsed;
            save.Content = fromFeed ? "ADD FEED / SOURCE" : "ADD SOURCE";
        }
        modeBox.SelectionChanged += (_, _) => SyncMode();
        modeBox.SelectedIndex = choices.Count == 0 && feedChoices.Count > 0 ? 1 : 0;
        SyncMode();

        save.Click += (_, _) =>
        {
            error.Visibility = Visibility.Collapsed;
            if (FromFeed())
            {
                if (feedBox.SelectedItem is not FeedSourceChoice feedChoice)
                {
                    error.Text = "Choose a Feed Manager feed or source.";
                    error.Visibility = Visibility.Visible;
                    return;
                }
                if (!AddReplaySourceFromFeed(feedChoice.Name, out var feedMessage))
                {
                    error.Text = feedMessage.Replace("REPLAY SOURCE · ", "", StringComparison.Ordinal);
                    error.Visibility = Visibility.Visible;
                    return;
                }
                _status.Text = feedMessage;
                dialog.DialogResult = true;
                return;
            }
            var clean = FeedManagerStore.CleanName(nameBox.Text);
            if (clean.Length == 0)
            {
                error.Text = "Type a name for the replay source.";
                error.Visibility = Visibility.Visible;
                nameBox.Focus();
                return;
            }
            if (cameraBox.SelectedItem is not CameraChoice choice)
            {
                error.Text = "Choose a camera for the replay source.";
                error.Visibility = Visibility.Visible;
                return;
            }
            if (!AddReplaySource(clean, choice.Index, out var message))
            {
                error.Text = message;
                error.Visibility = Visibility.Visible;
                return;
            }
            _status.Text = message;
            dialog.DialogResult = true;
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        root.Children.Add(buttons);
        dialog.Content = root;
        ThemeManager.Apply(dialog, PreferencesStore.Load().Theme);
        dialog.Loaded += (_, _) => { if (FromFeed()) feedBox.Focus(); else nameBox.Focus(); };
        dialog.ShowDialog();
    }

    /// <summary>Loads one Feed Manager source into the target fill by its source name.</summary>
    public bool PickSource(string sourceName)
    {
        if (string.IsNullOrWhiteSpace(sourceName))
        {
            _status.Text = "SOURCE · choose a source first";
            return false;
        }
        var source = ReplaySources().FirstOrDefault(item =>
            string.Equals(item.Name, MediaLibrary.NormalizeSource(sourceName), StringComparison.OrdinalIgnoreCase));
        if (source is null)
        {
            _status.Text = $"SOURCE · {sourceName} has no replay camera assigned";
            return false;
        }
        LoadSource(source);
        return true;
    }

    /// <summary>Loads one source into the target fill and points the booth at its camera.</summary>
    void LoadSource(ReplaySource source)
    {
        var fill = _fills[_target];
        // Replacing a source in an occupied fill: stop its old live subscription and decoder first,
        // so stale frames from the previous camera can never overwrite the new picture.
        DetachLive(fill);
        ClosePreview(fill);
        fill.Playing = false;
        fill.ScrubLocked = false;
        fill.SourceName = source.Name;
        // A newly loaded source selects its own direct destination (a source, feed or master feed).
        fill.Tag = MediaLibrary.NormalizeTag(source.IsMaster ? source.Name : source.OutputTag);
        fill.TagSignature = "\u0000";
        fill.CameraIndex = source.CameraIndex;
        fill.CameraLabel = source.CameraLabel;
        fill.Preview.Source = null;
        if (CameraFeed.Get(source.CameraIndex).LastFrame is { } latest) fill.Preview.Source = latest;
        _booth?.SelectCamera(source.CameraIndex);
        // Read this camera's recordings again when a source is loaded, so a stale or empty preview
        // cache never becomes the fill's rewind window.
        _booth?.RefreshPreviewCamera(source.CameraIndex);
        var depth = Math.Max(1, Depth(source.CameraIndex));
        _syncingFills = true;
        try
        {
            fill.Rewind.Maximum = depth;
            fill.RewindSeconds = Math.Clamp(fill.RewindSeconds <= 0 ? Math.Min(6, depth) : fill.RewindSeconds, 0, depth);
            fill.Rewind.Value = fill.RewindSeconds;
        }
        finally { _syncingFills = false; }
        fill.RewindText.Text = RewindLabel(fill);
        fill.RewindValue.Text = $"{fill.RewindSeconds:0.0}s back";
        SyncTagBox(fill);
        // The untouched fill keeps playing the source's live camera as normal.
        EnsureLive(fill);
        if (fill.Preview.Source is null && CameraFeed.Get(source.CameraIndex).LastFrame is { } frame) fill.Preview.Source = frame;
        RefreshFills();
        PublishFill(fill);
        SavePage(_page);
        _status.Text = $"FILL {fill.Name} · {source.Name} · {source.CameraLabel} · destination {EffectiveOutputTag(fill)} · LIVE · touch the scrub bar to rewind it.";
        NotifyShared();
    }

    /// <summary>
    /// Loads one camera index into the target fill (legacy callers and switcher bindings). The fill
    /// follows that camera live until its scrub bar is touched; its direct destination starts on
    /// the legacy REPLAY source until the operator picks another source or feed.
    /// </summary>
    public void PickCamera(int cameraIndex, string label = "")
    {
        var camera = new ReplayBoothCamera(cameraIndex, string.IsNullOrWhiteSpace(label) ? CameraFeed.CameraName(cameraIndex) : label);
        var fill = _fills[_target];
        DetachLive(fill);
        ClosePreview(fill);
        fill.Playing = false;
        fill.ScrubLocked = false;
        fill.SourceName = "";
        fill.Tag = ReplaySelection.DefaultTag;
        fill.TagSignature = "\u0000";
        fill.CameraIndex = camera.Index;
        fill.CameraLabel = camera.Label;
        fill.Preview.Source = null;
        if (CameraFeed.Get(camera.Index).LastFrame is { } latest) fill.Preview.Source = latest;
        _booth?.SelectCamera(camera.Index);
        _booth?.RefreshPreviewCamera(camera.Index);
        var depth = Math.Max(1, Depth(camera.Index));
        _syncingFills = true;
        try
        {
            fill.Rewind.Maximum = depth;
            fill.RewindSeconds = Math.Clamp(fill.RewindSeconds <= 0 ? Math.Min(6, depth) : fill.RewindSeconds, 0, depth);
            fill.Rewind.Value = fill.RewindSeconds;
        }
        finally { _syncingFills = false; }
        fill.RewindText.Text = RewindLabel(fill);
        fill.RewindValue.Text = $"{fill.RewindSeconds:0.0}s back";
        SyncTagBox(fill);
        EnsureLive(fill);
        if (fill.Preview.Source is null && CameraFeed.Get(camera.Index).LastFrame is { } frame) fill.Preview.Source = frame;
        RefreshFills();
        PublishFill(fill);
        _status.Text = $"FILL {fill.Name} · {camera.Label} · LIVE · touch the scrub bar to rewind it.";
        NotifyShared();
    }

    /// <summary>
    /// Shows the chosen angle at the fill's rewind point. The fill has its own decoder, so the
    /// picture is the replay itself and not the live camera, and the booth's own playhead is left
    /// where its operator put it. Calling this also locks the fill to the scrubbed replay.
    /// </summary>
    /// <summary>Stops a fill following its live camera as soon as its scrub bar is touched, and
    /// opens the scrubbed replay at the current start point.</summary>
    void LockFillToScrub(Fill fill)
    {
        if (!fill.Ready) return;
        fill.ScrubLocked = true;
        DetachLive(fill);
        _rewinding = fill;
        _rewindingChangedAt = DateTime.UtcNow;
        if (!_rewindPreview.IsEnabled) _rewindPreview.Start();
        ScheduleMarkJournal(fill);
    }

    void ShowRewound(Fill? fill)
    {
        if (fill is null || !fill.Ready) return;
        fill.ScrubLocked = true;
        DetachLive(fill);
        if (OpenPreview(fill, fill.RewindSeconds, fill.Playing))
        {
            PublishFill(fill);
            return;
        }
        // A fill that is already on air keeps its replay picture; the audience decoder owns that
        // frame and must never be replaced by a live still.
        if (_onAirFill == fill.Index || (_transportFill == fill.Index && _session is { IsReplaying: true }))
        {
            if (_session?.Playback.ReplayFrames?.Frame is { } replayFrame) fill.Preview.Source = replayFrame;
            PublishFill(fill);
            return;
        }
        // No finished recording yet (the camera has just started): keep following the live camera
        // instead of freezing on one still. The next scrub retries once a clip exists.
        fill.ScrubLocked = false;
        fill.Playing = false;
        EnsureLive(fill);
        PublishFill(fill);
        _status.Text = $"FILL {fill.Name} · no finished recording yet · showing live camera";
    }

    /// <summary>
    /// Opens one fill's decoder at a moment back from its angle's live edge. Each fill decodes its
    /// own picture, so two fills can hold two different moments of two different cameras.
    /// </summary>
    bool OpenPreview(Fill fill, double secondsBack, bool playing)
    {
        if (_disposed) return false;
        var clip = _booth?.ClipAt(fill.CameraIndex, secondsBack);
        // A cached clip can be pruned by CameraFeed between the cache check and the open. Read the
        // camera once more and retry before treating the fill as having no footage.
        if (clip is not null && !File.Exists(clip.Value.Path))
        {
            _booth?.RefreshPreviewCamera(fill.CameraIndex);
            clip = _booth?.ClipAt(fill.CameraIndex, secondsBack);
        }
        if (clip is null)
        {
            ClosePreview(fill);
            fill.MomentAtStart = null;
            fill.FeedStartOffset = 0;
            fill.Playing = playing;
            return false;
        }
        fill.MomentAtStart = _booth?.MomentAt(fill.CameraIndex, secondsBack);
        fill.FeedStartOffset = clip.Value.Offset;
        fill.Feed ??= CreatePreviewFeed(fill);
        fill.Playing = playing;
        fill.Feed.Speed = _session?.ReplaySpeed ?? fill.Speed.Value;
        fill.Feed.Open(clip.Value.Path, clip.Value.Offset, playing);
        return true;
    }

    ReplayFeed CreatePreviewFeed(Fill fill)
    {
        var feed = new ReplayFeed(Dispatcher);
        var cameraIndex = fill.CameraIndex;
        feed.FrameReady += picture =>
        {
            if (_disposed || !ReferenceEquals(fill.Feed, feed) || fill.CameraIndex != cameraIndex || !fill.ScrubLocked) return;
            fill.Preview.Source = picture;
            PublishFill(fill);
        };
        // The preview loops: it reaches the live edge of its angle and starts again from the fill's
        // own moment, so the operator always sees the action rolling while they decide. A clip that
        // ends at once (the point it opens on is the last frame) would reopen in a tight loop, so a
        // restart is allowed once a second at most.
        var lastLoop = DateTime.MinValue;
        feed.Ended += () =>
        {
            if (_disposed || !ReferenceEquals(fill.Feed, feed) || fill.CameraIndex != cameraIndex || !fill.ScrubLocked) return;
            if ((DateTime.UtcNow - lastLoop).TotalSeconds < 1) return;
            lastLoop = DateTime.UtcNow;
            // A roll loops back to the fill's own moment. A held fill stays held. Only the replay
            // transport counts; a playing background audio bed must not roll a held preview.
            OpenPreview(fill, fill.RewindSeconds, fill.Playing && _session is { ReplayTransportPlaying: true });
        };
        feed.Failed += message =>
        {
            if (_disposed || !ReferenceEquals(fill.Feed, feed) || fill.CameraIndex != cameraIndex) return;
            _status.Text = $"FILL {fill.Name} · replay preview could not decode: {message}";
        };
        return feed;
    }

    void ClosePreview(Fill fill)
    {
        // Clear the slot before disposing: frames already queued by the old decoder then fail the
        // ReferenceEquals guard in the handler instead of painting over a new camera.
        var feed = fill.Feed;
        fill.Feed = null;
        fill.MomentAtStart = null;
        fill.FeedStartOffset = 0;
        try { feed?.Dispose(); } catch { }
    }

    bool ShouldFollowLive(Fill fill) =>
        fill.Ready && !fill.ScrubLocked && (fill.Index / FillsPerPage == _page || fill.Index == _onAirFill);

    /// <summary>Subscribes an untouched fill to its camera's live frames, so the picture keeps moving
    /// until the operator touches the scrub bar.</summary>
    void EnsureLive(Fill fill)
    {
        if (_disposed || !ShouldFollowLive(fill))
        {
            DetachLive(fill);
            return;
        }
        try
        {
            var feed = CameraFeed.Get(fill.CameraIndex);
            // Choosing a camera in the desk starts it when nothing else has: an untouched fill must
            // keep playing the live camera, not wait for another window to open the capture device.
            if (!feed.IsLive) { try { feed.Start(); } catch { } }
            if (fill.LiveFeed is not null && ReferenceEquals(fill.LiveFeed, feed) && fill.LiveHandler is not null) return;
            DetachLive(fill);
            var camera = fill.CameraIndex;
            var generation = fill.LiveGeneration;
            Action<BitmapSource> handler = frame =>
            {
                if (Dispatcher.CheckAccess()) OnLiveFrame(fill, camera, generation, frame);
                else Dispatcher.BeginInvoke(new Action(() => OnLiveFrame(fill, camera, generation, frame)));
            };
            fill.LiveFeed = feed;
            fill.LiveHandler = handler;
            feed.FrameReady += handler;
            if (feed.LastFrame is { } latest) fill.Preview.Source = latest;
        }
        catch { DetachLive(fill); }
    }

    void OnLiveFrame(Fill fill, int camera, int generation, BitmapSource frame)
    {
        if (_disposed || fill.CameraIndex != camera || fill.ScrubLocked || fill.LiveGeneration != generation) return;
        if (!ShouldFollowLive(fill)) { DetachLive(fill); return; }
        fill.Preview.Source = frame;
        PublishFill(fill);
    }

    void DetachLive(Fill fill)
    {
        fill.LiveGeneration++;
        if (fill.LiveFeed is { } feed && fill.LiveHandler is { } handler)
        {
            try { feed.FrameReady -= handler; } catch { }
        }
        fill.LiveFeed = null;
        fill.LiveHandler = null;
    }

    /// <summary>
    /// Keeps the desk live: depth labels, rewind limits, the seconds-back readout and the pictures
    /// all follow the recording as it grows.
    /// </summary>
    void LiveTick()
    {
        if (_disposed) return;
        if (_pendingSharedReload && !ReplayOnAir) ApplyPendingSharedReload();
        if (_pendingWindowState is { } pendingWindowState && !ReplayOnAir)
        {
            _pendingWindowState = null;
            ApplySharedState(pendingWindowState);
        }
        SyncAutoClipLive();
        // New footage arrives only when the operator asks for it. The timed update is a setting and
        // ships off, so the fills keep the footage they were given until REFRESH is pressed.
        if (_preferences.ReplaySwitchAutoUpdate)
        {
            var seconds = Math.Clamp(_preferences.ReplaySwitchUpdateSeconds, 1, 60);
            if ((DateTime.UtcNow - _autoUpdateAt).TotalSeconds >= seconds) RefreshFootage(reopen: false);
        }
        if (_session is null || !_session.IsReplaying) _transportFill = -1;
        foreach (var (index, text, prefix) in _tileDepths)
        {
            var depth = _booth?.CameraDepth(index) ?? 0;
            var next = depth > 0.5 ? $"{prefix} · {depth:0}s" : $"{prefix} · recording";
            if (!string.Equals(text.Text, next, StringComparison.Ordinal))
            {
                text.Text = next;
                text.Foreground = depth > 0.5 ? Solid("#8DEBCB") : Solid("#8C9AAC");
            }
        }

        foreach (var fill in _fills)
        {
            if (!fill.Ready)
            {
                DetachLive(fill);
                continue;
            }
            if (fill.ScrubLocked) DetachLive(fill);
            else EnsureLive(fill);
            var depth = Depth(fill.CameraIndex);
            if (depth > 0.5 && Math.Abs(fill.Rewind.Maximum - depth) > 0.25)
            {
                // Updating the range is not the operator touching the bar: guard the change so it
                // never locks a live fill into the scrubbed replay.
                _syncingFills = true;
                try
                {
                    fill.Rewind.Maximum = depth;
                    if (fill.Rewind.Value > depth) fill.Rewind.Value = depth;
                }
                finally { _syncingFills = false; }
                fill.RewindSeconds = Math.Min(fill.RewindSeconds, depth);
            }
            var label = RewindLabel(fill);
            if (!string.Equals(fill.RewindText.Text, label, StringComparison.Ordinal)) fill.RewindText.Text = label;
            var value = $"{fill.RewindSeconds:0.0}s back";
            if (!string.Equals(fill.RewindValue.Text, value, StringComparison.Ordinal)) fill.RewindValue.Text = value;

            // The transport follows the replay it opened, so a roll, a stop or a drag shows up here
            // as the tape moves, without the operator refreshing anything.
            fill.Play.IsEnabled = _session is not null;
            fill.Speed.IsEnabled = _session is not null;
            if (_session is { IsReplaying: true } replaying && _transportFill == fill.Index)
            {
                fill.Playing = replaying.ReplayTransportPlaying;
                var tape = Math.Max(0.1, replaying.ReplayDepth);
                var back = Math.Max(0, replaying.ReplayBack);
                // The rate is the show's replay rate, so a change made in another window shows here.
                if (!fill.Speed.IsMouseCaptureWithin && Math.Abs(fill.Speed.Value - replaying.ReplaySpeed) > 0.05)
                {
                    _syncingFills = true;
                    try { fill.Speed.Value = replaying.ReplaySpeed; }
                    finally { _syncingFills = false; }
                }
                fill.Play.Content = replaying.ReplayTransportPlaying ? "❚❚" : "▶";
                var transport = $"{(replaying.ReplayOnAir ? "ON AIR" : "PREVIEW")} · {back:0.0}s back · {tape:0}s recorded";
                if (!string.Equals(fill.TransportText.Text, transport, StringComparison.Ordinal)) fill.TransportText.Text = transport;
            }
            else
            {
                fill.Play.Content = "▶";
                const string idle = "Press ▶ to load this fill's replay, then scrub it";
                if (!string.Equals(fill.TransportText.Text, idle, StringComparison.Ordinal)) fill.TransportText.Text = idle;
            }
            // A missing frame never clears the picture: the fill's decoder can be between segments,
            // and an empty image reads as the fill being emptied. A scrubbed fill shows its own
            // replay frame; an untouched fill follows the live camera.
            if (fill.ScrubLocked)
            {
                if (fill.Feed?.Frame is { } picture)
                {
                    if (!ReferenceEquals(picture, fill.Preview.Source)) fill.Preview.Source = picture;
                }
                else if (fill.Preview.Source is null && CameraFeed.Get(fill.CameraIndex).LastFrame is { } live)
                {
                    fill.Preview.Source = live;
                }
            }
            else if (fill.Preview.Source is null && CameraFeed.Get(fill.CameraIndex).LastFrame is { } live)
            {
                fill.Preview.Source = live;
            }
            // Keep Multiview's replay preview tiles on the same picture this desk is preparing.
            PublishFill(fill);
        }
    }

    /// <summary>
    /// Publishes one fill's prepared picture and label for Multiview's replay preview tiles. The
    /// bus ignores a call that changes nothing, so the live tick can call this freely.
    /// </summary>
    void PublishFill(Fill fill)
    {
        if (_disposed) return;
        var name = FillDisplayName(fill);
        var label = !fill.Ready ? "No replay source"
            : _onAirFill == fill.Index ? $"{name} · ON AIR"
            : $"{name} · {fill.RewindSeconds:0.0}s back";
        ReplaySwitchBus.Shared.SetFill(fill.Index, label, fill.Preview.Source, FillMoment(fill), FillFrameRate(fill));
    }

    string FillDisplayName(Fill fill) =>
        !string.IsNullOrWhiteSpace(fill.SourceName) ? fill.SourceName : fill.CameraLabel;

    /// <summary>
    /// The real recording time of the moment one fill is showing. A replay that this fill took (or
    /// that its transport is rolling) follows the session's playhead; a prepared fill follows its
    /// own decoder's position from the moment it opened; a fill with no decoder yet shows its start
    /// point. Null when the camera has nothing recorded.
    /// </summary>
    DateTimeOffset? FillMoment(Fill fill)
    {
        if (!fill.Ready) return null;
        if (_session is { IsReplaying: true } replaying && _transportFill == fill.Index)
            return _booth?.MomentAt(fill.CameraIndex, Math.Max(0, replaying.ReplayBack));
        if (fill.MomentAtStart is { } start && fill.Feed is { } feed)
            return start.AddSeconds(Math.Max(0, feed.Position - fill.FeedStartOffset));
        // An untouched fill is live: its moment is the camera's live edge, not an old rewind
        // setting left in the box.
        return _booth?.MomentAt(fill.CameraIndex, fill.ScrubLocked ? fill.RewindSeconds : 0);
    }

    /// <summary>The recorded clip rate of the moment this fill shows, so replay timecode uses the
    /// real frame number. Zero when the rate is unknown.</summary>
    double FillFrameRate(Fill fill)
    {
        if (!fill.Ready) return 0;
        if (fill.Feed is { FrameRate: > 1 } feedFps) return feedFps.FrameRate;
        var back = _session is { IsReplaying: true } && _transportFill == fill.Index
            ? Math.Max(0, _session.ReplayBack)
            : fill.ScrubLocked ? fill.RewindSeconds : 0;
        return _booth?.FrameRateAt(fill.CameraIndex, back) ?? 0;
    }

    /// <summary>The rewind point the fill's displayed timecode currently represents. An untouched
    /// fill shows the live edge (0s back) even though its saved start bar is still the default.</summary>
    double CurrentFillRewind(Fill fill)
    {
        if (_session is { IsReplaying: true } && _transportFill == fill.Index)
            return Math.Max(0, _session.ReplayBack);
        return fill.ScrubLocked ? fill.RewindSeconds : 0;
    }

    /// <summary>
    /// REFRESH: read every camera's recordings again, then put each fill back on its own rewind
    /// point, so the footage recorded since the last read is in the fills and in their sliders.
    /// </summary>
    void RefreshFootage(bool reopen = true)
    {
        if (_session is null && _booth is null)
        {
            _status.Text = "Nothing to refresh: the replay booth is not open.";
            return;
        }
        _autoUpdateAt = DateTime.UtcNow;
        _booth?.RefreshPreviewClips();
        var live = 0;
        foreach (var fill in _fills)
        {
            if (!fill.Ready) { DetachLive(fill); continue; }
            var depth = Math.Max(1, Depth(fill.CameraIndex));
            _syncingFills = true;
            try
            {
                fill.Rewind.Maximum = depth;
                if (fill.Rewind.Value > depth) fill.Rewind.Value = depth;
            }
            finally { _syncingFills = false; }
            fill.RewindSeconds = Math.Clamp(fill.RewindSeconds, 0, depth);
            // Reopening the fill's decoder is what brings the new footage in: the same seconds back
            // now resolves to the newer recording, and the picture rolls from there. A timed update
            // leaves the running picture alone and only lengthens the tape it will roll next.
            if (reopen && (fill.Index / FillsPerPage == _page || fill.Index == _onAirFill))
            {
                if (fill.ScrubLocked) ShowRewound(fill);
                else EnsureLive(fill);
            }
            if (fill.Feed is not null) live++;
        }
        RefreshFills();
        if (!reopen) return;
        _status.Text = live > 0
            ? $"Refreshed · {live} fill{(live == 1 ? "" : "s")} now rolling the newest footage."
            : "Camera list refreshed from the capture devices. Pick a camera to load its replay.";
    }

    /// <summary>Updates only the timecode lines, and only when a line's text changed.</summary>
    void UpdateTimecodes()
    {
        if (_disposed) return;
        if (!_inAutoClipTake && _autoClip.IsRecording && _session is { ReplayOnAir: true }) _autoClip.Track();
        CheckReplayLoop();
        foreach (var fill in _fills)
        {
            var text = FillTimecode(fill);
            if (!string.Equals(fill.Timecode.Text, text, StringComparison.Ordinal)) fill.Timecode.Text = text;
        }
        UpdateHeaderTimecode();
    }

    /// <summary>Updates the top timecode box with the target fill's timecode and its place in the
    /// fill card (no camera, live, scrubbed back, or on air).</summary>
    void UpdateHeaderTimecode()
    {
        if (_disposed) return;
        var fill = _fills.ElementAtOrDefault(_target);
        var text = fill is null ? VenueControlRuntime.TimecodeFor() : FillTimecode(fill);
        if (!string.Equals(_headerTimecode.Text, text, StringComparison.Ordinal)) _headerTimecode.Text = text;
        var state = fill switch
        {
            null => $"FILL {FillLetter(_target)}",
            { Ready: false } => $"FILL {fill.Name} · NO CAMERA",
            _ when _onAirFill == fill.Index => $"FILL {fill.Name} · ON AIR · {fill.RewindSeconds:0.0}s back",
            _ when fill.ScrubLocked => $"FILL {fill.Name} · {fill.RewindSeconds:0.0}s back",
            _ => $"FILL {fill.Name} · LIVE"
        };
        if (!string.Equals(_headerFillState.Text, state, StringComparison.Ordinal)) _headerFillState.Text = state;
    }

    string FillTimecode(Fill fill)
    {
        // With no camera selected for the fill, show the venue's current timecode instead. A
        // replay frame uses its recorded clip's frame rate: at 60 fps, frame 51 shows :51.
        if (!fill.Ready) return VenueControlRuntime.TimecodeFor();
        if (FillMoment(fill) is not { } moment) return VenueControlRuntime.TimecodeFor();
        var fps = FillFrameRate(fill);
        return VenueControlRuntime.TimecodeFor(moment, fps > 1 ? fps : (double?)null);
    }

    double Depth(int cameraIndex) =>
        cameraIndex < 0 ? 0 : _booth?.CameraWindow(cameraIndex) ?? CameraFeed.ReplayWindowSeconds;

    void Jog(double seconds) => JogFill(_fills[_target], seconds);

    void JogFill(Fill fill, double seconds)
    {
        if (!fill.Ready) { _status.Text = "Pick a camera first: click one on the wall."; return; }
        fill.RewindSeconds = Math.Clamp(fill.RewindSeconds - seconds, 0, fill.Rewind.Maximum);
        _syncingFills = true;
        try { fill.Rewind.Value = fill.RewindSeconds; }
        finally { _syncingFills = false; }
        fill.RewindText.Text = RewindLabel(fill);
        fill.RewindValue.Text = $"{fill.RewindSeconds:0.0}s back";
        if (_session is { IsReplaying: true } && _transportFill == fill.Index)
            _session.SeekReplay(fill.RewindSeconds);
        // The picture follows the new start, so a jog shows the moment it moved to.
        ShowRewound(fill);
        NotifyShared();
        _status.Text = $"FILL {fill.Name} · {RewindLabel(fill)}";
    }

    /// <summary>Moves one fill to an explicit point back from live and saves the desk.</summary>
    void SetFillRewind(Fill fill, double secondsBack, bool show = true)
    {
        if (!fill.Ready) return;
        var depth = Math.Max(0, Depth(fill.CameraIndex));
        _syncingFills = true;
        try
        {
            fill.Rewind.Maximum = Math.Max(1, depth);
            fill.RewindSeconds = Math.Clamp(double.IsFinite(secondsBack) ? secondsBack : 0, 0, depth);
            fill.Rewind.Value = fill.RewindSeconds;
        }
        finally { _syncingFills = false; }
        fill.RewindText.Text = RewindLabel(fill);
        fill.RewindValue.Text = $"{fill.RewindSeconds:0.0}s back";
        if (_session is { IsReplaying: true } && _transportFill == fill.Index)
            _session.SeekReplay(fill.RewindSeconds);
        if (show) ShowRewound(fill);
        SavePage(fill.Index / FillsPerPage);
        SaveDesk();
        NotifyShared();
    }

    void StepFillFrame(Fill fill, bool back)
    {
        if (!fill.Ready) { _status.Text = "Pick a camera first: click one on the wall."; return; }
        var step = OneFrameSeconds(fill);
        JogFill(fill, back ? step : -step);
        SavePage(fill.Index / FillsPerPage);
        SaveDesk();
        _status.Text = $"FILL {fill.Name} · {(back ? "back" : "forward")} 1 frame · {fill.RewindSeconds:0.0}s back";
    }

    public void StepTargetFrameBack()
    {
        if (_fills.ElementAtOrDefault(_target) is { } fill) StepFillFrame(fill, back: true);
    }

    public void StepTargetFrameForward()
    {
        if (_fills.ElementAtOrDefault(_target) is { } fill) StepFillFrame(fill, back: false);
    }

    void SetFillSpeed(Fill fill, double speed)
    {
        var value = Math.Clamp(double.IsFinite(speed) ? Math.Round(speed, 2) : 1.0, 0.1, 2.0);
        _syncingFills = true;
        try { fill.Speed.Value = value; }
        finally { _syncingFills = false; }
        fill.SpeedValue.Text = $"{value:0.0}×";
        _session?.SetReplaySpeed(value);
        if (fill.Feed is { } feed) feed.Speed = value;
        SavePage(fill.Index / FillsPerPage);
        SaveDesk();
        _status.Text = $"FILL {fill.Name} · replay speed {value:0.0}×";
    }

    public void StepTargetSpeed(double delta)
    {
        if (_fills.ElementAtOrDefault(_target) is not { } fill) return;
        SetFillSpeed(fill, fill.Speed.Value + delta);
    }

    public void SetTargetSpeed(double speed)
    {
        if (_fills.ElementAtOrDefault(_target) is { } fill) SetFillSpeed(fill, speed);
    }

    void ToggleFillLoop(Fill fill)
    {
        if (!fill.Ready) { _status.Text = $"FILL {fill.Name} · pick a replay camera first"; return; }
        fill.Loop = !fill.Loop;
        RefreshFills();
        SavePage(fill.Index / FillsPerPage);
        SaveDesk();
        _status.Text = $"FILL {fill.Name} · LOOP {(fill.Loop ? "ON" : "OFF")}"
            + (fill.Loop ? $" · from {fill.RewindSeconds:0.0}s back to the live edge" : "");
    }

    public void ToggleTargetLoop()
    {
        if (_fills.ElementAtOrDefault(_target) is { } fill) ToggleFillLoop(fill);
    }

    void JumpFillToLiveEdge(Fill fill)
    {
        if (!fill.Ready) { _status.Text = "Pick a camera first: click one on the wall."; return; }
        SetFillRewind(fill, 0);
        _status.Text = $"FILL {fill.Name} · LIVE EDGE · 0.0s back";
    }

    public void JumpTargetToLiveEdge()
    {
        if (_fills.ElementAtOrDefault(_target) is { } fill) JumpFillToLiveEdge(fill);
    }

    void CopyFill(Fill fill)
    {
        if (!fill.Ready) { _status.Text = $"FILL {fill.Name} · pick a replay camera first"; return; }
        _fillClipboard = new FillClipboard
        {
            CameraIndex = fill.CameraIndex,
            CameraLabel = fill.CameraLabel,
            SourceName = fill.SourceName,
            Rewind = fill.RewindSeconds,
            Speed = fill.Speed.Value,
            Tag = fill.Tag,
            Transition = fill.TransitionKey,
            Loop = fill.Loop,
            Scrubbed = fill.ScrubLocked
        };
        _status.Text = $"FILL {fill.Name} copied · {FillDisplayName(fill)} · {fill.RewindSeconds:0.0}s back · {fill.Speed.Value:0.0}×";
    }

    void PasteFill(Fill fill)
    {
        if (_fillClipboard is not { } copy) { _status.Text = "PASTE · copy a fill first"; return; }
        var sourceAvailable = string.IsNullOrWhiteSpace(copy.SourceName)
            ? ReplaySources().Any(source => source.CameraIndex == copy.CameraIndex)
            : ReplaySources().Any(source => string.Equals(source.Name, copy.SourceName, StringComparison.OrdinalIgnoreCase));
        if (copy.CameraIndex < 0 || !sourceAvailable)
        {
            _status.Text = $"PASTE · source {(string.IsNullOrWhiteSpace(copy.SourceName) ? copy.CameraLabel : copy.SourceName)} is no longer available";
            return;
        }
        if (fill.Index == _onAirFill || (_transportFill == fill.Index && _session is { IsReplaying: true }))
        {
            _status.Text = $"PASTE · FILL {fill.Name} is on air or playing in preview; clear it before pasting";
            return;
        }
        DetachLive(fill);
        ClosePreview(fill);
        fill.Playing = false;
        var pastedSource = string.IsNullOrWhiteSpace(copy.SourceName) ? null
            : ReplaySources().FirstOrDefault(source => string.Equals(source.Name, copy.SourceName, StringComparison.OrdinalIgnoreCase));
        fill.SourceName = pastedSource?.Name ?? copy.SourceName;
        fill.CameraIndex = pastedSource?.CameraIndex ?? copy.CameraIndex;
        fill.CameraLabel = pastedSource?.CameraLabel ?? copy.CameraLabel;
        fill.Loop = copy.Loop;
        fill.ScrubLocked = copy.Scrubbed;
        var pastedDestination = !string.IsNullOrWhiteSpace(copy.Tag)
            ? MediaLibrary.NormalizeTag(copy.Tag)
            : pastedSource is not null
                ? MediaLibrary.NormalizeTag(pastedSource.IsMaster ? pastedSource.Name : pastedSource.OutputTag)
                : ReplaySelection.DefaultTag;
        fill.Tag = pastedDestination;
        fill.TagSignature = "\u0000";
        ApplyTransitionSelection(fill, copy.Transition);
        var depth = Math.Max(1, Depth(fill.CameraIndex));
        _syncingFills = true;
        try
        {
            fill.Rewind.Maximum = depth;
            fill.RewindSeconds = Math.Clamp(copy.Rewind, 0, depth);
            fill.Rewind.Value = fill.RewindSeconds;
            fill.RewindValue.Text = $"{fill.RewindSeconds:0.0}s back";
            fill.Speed.Value = Math.Clamp(copy.Speed <= 0 ? 1 : copy.Speed, 0.1, 2);
            fill.SpeedValue.Text = $"{fill.Speed.Value:0.0}×";
        }
        finally { _syncingFills = false; }
        fill.RewindText.Text = RewindLabel(fill);
        SyncTagBox(fill);
        fill.Preview.Source = CameraFeed.Get(fill.CameraIndex).LastFrame is { } latest ? latest : null;
        _booth?.SelectCamera(fill.CameraIndex);
        if (fill.ScrubLocked) ShowRewound(fill); else EnsureLive(fill);
        RefreshFills();
        SavePage(fill.Index / FillsPerPage);
        SaveDesk();
        _status.Text = $"FILL {fill.Name} pasted · {FillDisplayName(fill)} · {fill.RewindSeconds:0.0}s back · {fill.Speed.Value:0.0}×";
    }

    void CheckReplayLoop()
    {
        if (_disposed || _session is not { ReplayOnAir: true } || _session.HasReplayPreview) return;
        if ((DateTime.UtcNow - _lastLoopAt).TotalSeconds < 0.5) return;
        var fill = _onAirFill >= 0 ? _fills.ElementAtOrDefault(_onAirFill) : null;
        if (fill is not { Ready: true, Loop: true, Playing: true }) return;
        if (fill.RewindSeconds <= 0.05) return;
        if (_session.ReplayBack > 0.15) return;
        _lastLoopAt = DateTime.UtcNow;
        _session.SeekReplay(fill.RewindSeconds);
        if (!_session.IsCurrentPlaying) _session.TogglePlayPause();
        _status.Text = $"FILL {fill.Name} · LOOP · restarting at {fill.RewindSeconds:0.0}s back";
    }

    public bool FocusGoToTcBox()
    {
        if (_goToBox is null) return false;
        _goToBox.Focus();
        _goToBox.ApplyTemplate();
        if (_goToBox.Template?.FindName("PART_EditableTextBox", _goToBox) is TextBox edit)
        {
            edit.Focus();
            edit.SelectAll();
        }
        return true;
    }

    /// <summary>Jumps the target fill to a venue timecode (HH:MM:SS:FF) or a seconds-back value.</summary>
    public bool ApplyGoToTc(string? text = null)
    {
        var raw = (text ?? _goToBox?.Text ?? "").Trim();
        if (raw.Length == 0)
        {
            _status.Text = "GO TO TC · type a timecode (HH:MM:SS:FF) or seconds back from live";
            return false;
        }
        var fill = _fills.ElementAtOrDefault(_target);
        if (fill is null || !fill.Ready)
        {
            _status.Text = $"GO TO TC · FILL {FillLetter(_target)} has no camera. Pick a camera first.";
            return false;
        }
        if (FillMoment(fill) is null)
        {
            _status.Text = $"GO TO TC · {fill.CameraLabel} has no recorded footage yet";
            return false;
        }
        var depth = Math.Max(0, Depth(fill.CameraIndex));
        double targetBack;
        if (!raw.Contains(':'))
        {
            var number = raw.TrimEnd('s', 'S').Trim();
            if (!TryParseDouble(number, out var seconds) || !double.IsFinite(seconds) || seconds < 0)
            {
                _status.Text = "GO TO TC · use HH:MM:SS:FF or seconds back from live (for example 12.5)";
                return false;
            }
            if (seconds > depth + 0.05)
            {
                _status.Text = $"GO TO TC · {seconds:0.0}s back is outside the recorded {depth:0.#}s window";
                return false;
            }
            targetBack = Math.Clamp(seconds, 0, depth);
        }
        else
        {
            var rate = FillFrameRate(fill);
            if (rate <= 1) rate = VenueControlRuntime.Current?.State.Timecode.Fps ?? 25;
            rate = Math.Clamp(rate, 1, 240);
            if (!TryParseTimecodeSeconds(raw, rate, out var targetSeconds, out var parseError))
            {
                _status.Text = "GO TO TC · " + parseError;
                return false;
            }
            var currentText = FillTimecode(fill);
            if (!TryParseTimecodeSeconds(currentText, rate, out var currentSeconds, out _))
            {
                _status.Text = "GO TO TC · the current replay timecode could not be read";
                return false;
            }
            var delta = targetSeconds - currentSeconds;
            if (delta > 43200) delta -= 86400;
            else if (delta < -43200) delta += 86400;
            var next = CurrentFillRewind(fill) - delta;
            if (!double.IsFinite(next) || next < -0.05 || next > depth + 0.05)
            {
                _status.Text = $"GO TO TC · {raw} is outside the recorded {depth:0.#}s window for {fill.CameraLabel}";
                return false;
            }
            targetBack = Math.Clamp(next, 0, depth);
        }
        SetFillRewind(fill, targetBack);
        RememberGoTo(raw);
        SaveDesk();
        _status.Text = $"GO TO TC · FILL {fill.Name} · {targetBack:0.0}s back · {FillTimecode(fill)}";
        return true;
    }

    static bool TryParseDouble(string text, out double value)
    {
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return true;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
    }

    static bool TryParseTimecodeSeconds(string text, double rate, out double secondsOfDay, out string error)
    {
        secondsOfDay = 0;
        error = "";
        var pieces = (text ?? "").Trim().Split(':');
        if (pieces.Length != 4
            || !int.TryParse(pieces[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hours)
            || !int.TryParse(pieces[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)
            || !int.TryParse(pieces[2], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || !int.TryParse(pieces[3], NumberStyles.None, CultureInfo.InvariantCulture, out var frames))
        {
            error = "use HH:MM:SS:FF";
            return false;
        }
        if (hours is < 0 or > 23 || minutes is < 0 or > 59 || seconds is < 0 or > 59)
        {
            error = "hours 00–23, minutes and seconds 00–59";
            return false;
        }
        var maxFrame = Math.Max(0, (int)Math.Ceiling(rate) - 1);
        if (frames < 0 || frames > maxFrame)
        {
            var width = rate > 99 ? 3 : 2;
            error = $"frame must be 0–{maxFrame.ToString("D" + width, CultureInfo.InvariantCulture)} at {rate:0.##} fps";
            return false;
        }
        secondsOfDay = hours * 3600.0 + minutes * 60.0 + seconds + frames / rate;
        return true;
    }

    void RememberGoTo(string raw)
    {
        var clean = raw.Trim();
        if (clean.Length == 0) return;
        _goToHistory.RemoveAll(item => string.Equals(item, clean, StringComparison.OrdinalIgnoreCase));
        _goToHistory.Insert(0, clean);
        if (_goToHistory.Count > 6) _goToHistory.RemoveRange(6, _goToHistory.Count - 6);
        RefreshGoToHistory(clean);
    }

    void LoadGoToHistory(IEnumerable<string>? items)
    {
        _goToHistory.Clear();
        if (items is not null)
        {
            foreach (var item in items)
            {
                var clean = (item ?? "").Trim();
                if (clean.Length == 0
                    || _goToHistory.Any(existing => string.Equals(existing, clean, StringComparison.OrdinalIgnoreCase))) continue;
                _goToHistory.Add(clean);
                if (_goToHistory.Count >= 6) break;
            }
        }
        RefreshGoToHistory();
    }

    void RefreshGoToHistory(string? keepText = null)
    {
        if (_goToBox is null) return;
        var text = keepText ?? _goToBox.Text;
        _syncingGoTo = true;
        try
        {
            _goToBox.ItemsSource = _goToHistory.ToArray();
            _goToBox.SelectedIndex = -1;
            _goToBox.Text = text ?? "";
        }
        finally { _syncingGoTo = false; }
    }

    bool _syncingFills;

    string RewindLabel(Fill fill)
    {
        // The start point is what the operator set; the window is how far back this source reaches
        // now, so the readout keeps moving while the recording is still being written.
        var depth = Math.Max(0, Depth(fill.CameraIndex));
        return $"{fill.RewindSeconds:0.0}s back of {depth:0}s · {fill.TransitionText} · destination {EffectiveOutputTag(fill)}";
    }

    /// <summary>Fallback destination when a fill has no direct choice saved yet: the loaded source's
    /// own destination, or the legacy REPLAY source for a raw camera.</summary>
    string DefaultOutputTag(Fill fill)
    {
        if (!string.IsNullOrWhiteSpace(fill.SourceName))
        {
            var source = ReplaySources().FirstOrDefault(item =>
                string.Equals(item.Name, fill.SourceName, StringComparison.OrdinalIgnoreCase));
            if (source is not null) return MediaLibrary.NormalizeTag(source.OutputTag);
            return ResolveOutputTag(fill.SourceName);
        }
        return ReplaySelection.DefaultTag;
    }

    /// <summary>Maps a chosen source name to the source a replay cue must carry. GLOBAL stays
    /// GLOBAL (every video source); MASTER A/B and custom master feed names resolve to the master
    /// channel they drive so the full-display master layers work.</summary>
    string ResolveOutputTag(string? value)
    {
        var clean = MediaLibrary.NormalizeSource(value);
        if (string.IsNullOrWhiteSpace(clean)) return ReplaySelection.DefaultTag;
        var master = MediaLibrary.CanonicalMasterTag(clean);
        if (master.Length > 0) return master;
        var store = FeedManagerStore.Load();
        store.Normalize();
        var feed = store.Feeds.FirstOrDefault(item => item.Kind == MediaFeedKind.Master
            && string.Equals(MediaLibrary.NormalizeSource(item.Name), clean, StringComparison.OrdinalIgnoreCase));
        if (feed is not null)
        {
            var channel = MediaLibrary.CanonicalMasterTag(feed.Channel);
            if (channel.Length == 0) channel = MediaLibrary.CanonicalMasterTag(feed.Name);
            return channel.Length > 0 ? channel : MediaLibrary.MasterATag;
        }
        return MediaLibrary.NormalizeTag(clean);
    }

    string EffectiveOutputTag(Fill fill)
    {
        var chosen = (fill.Tag ?? "").Trim();
        return chosen.Length == 0 ? DefaultOutputTag(fill) : ResolveOutputTag(chosen);
    }

    IReadOnlyList<MediaTagChoice> BuildTagChoices(Fill fill)
    {
        // Direct destination rows: every Feed Manager feed and source. There is no Default row;
        // choosing a feed sends the replay straight to that feed (a master feed to its channel),
        // and choosing a source sends it straight to that source.
        var choices = new List<MediaTagChoice>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? raw, string? label = null)
        {
            var source = MediaLibrary.NormalizeSource(raw);
            if (source.Length == 0 || string.Equals(source, MediaLibrary.DefaultTag, StringComparison.OrdinalIgnoreCase)) return;
            if (!seen.Add(source)) return;
            var text = label ?? (MediaLibrary.IsAnyTag(source) ? $"{MediaLibrary.AnyTag} · every video source" : source);
            choices.Add(new MediaTagChoice(source, text));
        }
        try
        {
            var store = FeedManagerStore.Load();
            store.Normalize();
            foreach (var feed in store.Feeds.Where(item => item.Kind != MediaFeedKind.Program))
            {
                var name = MediaLibrary.NormalizeSource(feed.Name);
                if (feed.Kind == MediaFeedKind.Master)
                {
                    var channel = MediaLibrary.CanonicalMasterTag(feed.Channel);
                    if (channel.Length == 0) channel = MediaLibrary.CanonicalMasterTag(feed.Name);
                    if (channel.Length == 0) channel = MediaLibrary.MasterATag;
                    Add(feed.Name, $"MASTER FEED · {feed.Name} → {channel}");
                }
                else
                {
                    Add(feed.Name, $"FEED · {feed.Name}");
                }
            }
            foreach (var raw in store.AllSourceNames(_session, _preferences, _catalog)) Add(raw);
        }
        catch { }
        // Always include the destination this fill already holds, even after a rename.
        var wanted = (fill.Tag ?? "").Trim();
        if (wanted.Length == 0 && fill.Ready) wanted = DefaultOutputTag(fill);
        if (wanted.Length > 0)
        {
            var normalized = MediaLibrary.NormalizeTag(wanted);
            if (!choices.Any(choice => choice.Tag is not null
                    && (string.Equals(choice.Tag, normalized, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(MediaLibrary.NormalizeTag(choice.Tag), normalized, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(ResolveOutputTag(choice.Tag), ResolveOutputTag(normalized), StringComparison.OrdinalIgnoreCase))))
                choices.Insert(0, new MediaTagChoice(normalized, $"{normalized} · direct"));
        }
        if (choices.Count == 0) choices.Add(new MediaTagChoice(ReplaySelection.DefaultTag, ReplaySelection.DefaultTag));
        return choices;
    }

    /// <summary>Points one fill's hand-over list at the saved choice, rebuilding the list from the
    /// current catalog so a newly added video transition appears without reopening the desk.</summary>
    void ApplyTransitionSelection(Fill fill, string? key, bool rebuild = true)
    {
        if (rebuild || fill.Transition.ItemsSource is null) fill.Transition.ItemsSource = BuildTransitionChoices();
        var choices = (fill.Transition.ItemsSource as IEnumerable<TransitionChoice>)?.ToList() ?? [];
        var wanted = (key ?? "Cut").Trim();
        var choice = choices.FirstOrDefault(item => string.Equals(item.Key, wanted, StringComparison.OrdinalIgnoreCase))
            ?? choices.FirstOrDefault(item => string.Equals(item.Label, wanted, StringComparison.OrdinalIgnoreCase))
            ?? choices.FirstOrDefault(item => item.Key == "Cut");
        fill.Transition.SelectedItem = choice;
        fill.TransitionKey = choice?.Key ?? "Cut";
        fill.TransitionText = choice?.Description ?? "a cut";
    }

    void RefreshFills()
    {
        foreach (var fill in _fills)
        {
            fill.CameraName.Text = fill.Ready ? FillDisplayName(fill) : "NO SOURCE";
            fill.CameraName.Foreground = fill.Ready ? Solid("#F4F7FB") : Solid("#3E4C5C");
            fill.Take.IsEnabled = fill.Ready && _session is not null;
            fill.Clear.IsEnabled = fill.Ready;
            fill.State.Text = !fill.Ready
                ? (_booth is null ? "Replay booth is not open" : "Pick a source from the wall")
                : _onAirFill == fill.Index ? $"ON AIR · destination {EffectiveOutputTag(fill)}"
                : $"READY · destination {EffectiveOutputTag(fill)}";
            fill.Card.BorderBrush = _onAirFill == fill.Index ? Solid("#FF9B9B")
                : _target == fill.Index ? Solid("#8DEBCB") : Solid("#2A2A2A");
            fill.Card.BorderThickness = new Thickness(_onAirFill == fill.Index || _target == fill.Index ? 2 : 1);
            fill.RewindText.Text = RewindLabel(fill);
            fill.RewindValue.Text = $"{fill.RewindSeconds:0.0}s back";
            if (fill.LoopButton is { } loopButton)
            {
                loopButton.Content = fill.Loop ? "LOOP · ON" : "LOOP · OFF";
                loopButton.Foreground = fill.Loop ? Solid("#8DEBCB") : Solid("#F4F7FB");
                loopButton.BorderBrush = fill.Loop ? Solid("#8DEBCB") : Solid("#2A2A2A");
                loopButton.IsEnabled = fill.Ready;
            }
            RefreshTagBox(fill);
            PublishFill(fill);
        }
        UpdateHeaderTimecode();
    }

    /// <summary>
    /// The direct destination list: every Feed Manager source and feed. The list is rebuilt only
    /// when its rows change, so a live refresh never resets the operator's chosen destination.
    /// </summary>
    void RefreshTagBox(Fill fill)
    {
        var choices = BuildTagChoices(fill);
        var signature = string.Join("|", choices.Select(choice => $"{choice.Tag}\u001f{choice.Label}"));
        if (signature == fill.TagSignature) return;
        fill.TagSignature = signature;
        var wanted = (fill.Tag ?? "").Trim();
        if (wanted.Length == 0 && fill.Ready) wanted = DefaultOutputTag(fill);
        var selected = wanted.Length == 0
            ? choices.FirstOrDefault()
            : choices.FirstOrDefault(choice => choice.Tag is not null
                    && string.Equals(MediaLibrary.NormalizeSource(choice.Tag), MediaLibrary.NormalizeSource(wanted), StringComparison.OrdinalIgnoreCase))
                ?? choices.FirstOrDefault(choice => choice.Tag is not null
                    && string.Equals(ResolveOutputTag(choice.Tag), ResolveOutputTag(wanted), StringComparison.OrdinalIgnoreCase))
                ?? choices.FirstOrDefault();
        var previous = _syncingFills;
        _syncingFills = true;
        try
        {
            fill.TagBox.ItemsSource = choices;
            fill.TagBox.SelectedItem = selected;
        }
        finally { _syncingFills = previous; }
    }

    /// <summary>Points the tag list at the fill's saved source after a page load or source change.</summary>
    void SyncTagBox(Fill fill)
    {
        fill.TagSignature = "\u0000";
        RefreshTagBox(fill);
    }

    // ---- Pages -------------------------------------------------------------------------------

    /// <summary>The page strip: one button per fill pair (A/B, C/D, E/F, G/H). Switching it only
    /// changes which fills are on the desk; nothing goes to air and no replay is stopped.</summary>
    UIElement BuildPageStrip()
    {
        var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0), LastChildFill = true };
        var label = new TextBlock
        {
            Text = "PAGE", FontSize = 9, Foreground = Solid("#7C8A9C"),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0)
        };
        DockPanel.SetDock(label, Dock.Left);
        row.Children.Add(label);
        row.Children.Add(_pageStrip);
        RebuildPageStrip();
        return row;
    }

    void RebuildPageStrip()
    {
        _pageStrip.Children.Clear();
        var pages = Math.Max(1, _pages.Count);
        for (var index = 0; index < pages; index++)
        {
            var number = index;
            var first = index * FillsPerPage;
            var title = $"{index + 1} · {FillLetter(first)}/{FillLetter(first + 1)}";
            var button = new Button
            {
                Content = title, MinWidth = 54, MinHeight = 26, FontSize = 10, Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(0, 0, 4, 0),
                ToolTip = index == _page
                    ? $"Page {index + 1} is on the desk"
                    : $"Show fills {FillLetter(first)} and {FillLetter(first + 1)}: the fills change, nothing goes to air"
            };
            // The current page carries the accent, so the desk reads at a glance.
            button.SetResourceReference(Control.BackgroundProperty, index == _page ? "Accent" : "OperatorSurfaceBrush");
            button.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
            button.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
            button.Click += (_, _) => SwitchPage(number);
            _pageStrip.Children.Add(button);
        }
        // '+' opens the next fill pair (C/D, then E/F, ... up to K/L = 12 fills).
        var add = new Button
        {
            Content = "+", MinWidth = 30, MinHeight = 26, FontSize = 11, FontWeight = FontWeights.Bold,
            Padding = new Thickness(7, 1, 7, 1), Margin = new Thickness(0, 0, 4, 0),
            IsEnabled = pages < MaxPages,
            ToolTip = pages < MaxPages
                ? $"Open the next fill pair ({FillLetter(pages * FillsPerPage)}/{FillLetter(pages * FillsPerPage + 1)})"
                : "All fill pairs A–L are open (maximum 12 fills)"
        };
        add.SetResourceReference(Control.BackgroundProperty, "OperatorSurfaceBrush");
        add.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        add.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
        add.Click += (_, _) => AddPage();
        _pageStrip.Children.Add(add);
    }

    /// <summary>
    /// True while a replay this desk took is on air. A page switch would change the cards under a
    /// picture the audience is watching, so the desk asks for CLEAR or RETURN TO LIVE first and
    /// never stops the replay itself.
    /// </summary>
    bool ReplayOnAir => _onAirFill >= 0 && _session is { IsReplaying: true };

    void SwitchPage(int index)
    {
        if (index < 0 || index >= Math.Max(1, _pages.Count) || index == _page) return;
        SavePage(_page);
        // A replay already on air stays on air; only the pages being prepared change places.
        CloseOtherPagePreviews(index);
        _page = index;
        LoadPage(_page);
        RebuildPageStrip();
        SaveDesk();
        _status.Text = $"Page {_page + 1} on the desk · fills {FillLetter(_page * FillsPerPage)}/{FillLetter(_page * FillsPerPage + 1)} · nothing went to air.";
    }

    void AddPage()
    {
        if (_pages.Count >= MaxPages)
        {
            _status.Text = $"The desk holds {MaxPages} pages · fills A through L (maximum {FillCount} fills).";
            return;
        }
        if (ReplayOnAir)
        {
            _status.Text = "A replay is on air. CLEAR or RETURN TO LIVE before adding a page.";
            return;
        }
        SavePage(_page);
        _pages.Add(NewPage());
        _page = _pages.Count - 1;
        LoadPage(_page);
        RebuildPageStrip();
        SaveDesk();
        _status.Text = $"Page {_page + 1} added · it starts empty.";
    }

    void RemovePage()
    {
        if (_pages.Count <= 1)
        {
            _status.Text = "The desk keeps at least one page.";
            return;
        }
        if (ReplayOnAir)
        {
            _status.Text = "A replay is on air. CLEAR or RETURN TO LIVE before removing a page.";
            return;
        }
        _pages.RemoveAt(_page);
        // A removed page falls back to the first page, so the desk is never left with no page.
        _page = Math.Clamp(_page, 0, _pages.Count - 1);
        LoadPage(_page);
        RebuildPageStrip();
        SaveDesk();
        _status.Text = $"Page removed · page {_page + 1} is on the desk.";
    }

    static SavedPage NewPage() => new() { Fills = [new SavedFill(), new SavedFill()], Target = 0 };

    /// <summary>Copies the two fills of a page into that page's saved slot, so a switch keeps what was set.</summary>
    void SavePage(int index)
    {
        if (index < 0 || index >= Math.Max(1, _pages.Count) || _fills.Count == 0) return;
        while (_pages.Count <= index) _pages.Add(NewPage());
        var page = _pages[index];
        var first = index * FillsPerPage;
        SavedFill Snapshot(Fill fill) => new()
        {
            Camera = fill.CameraIndex,
            Label = fill.CameraLabel,
            Source = fill.SourceName,
            Rewind = fill.RewindSeconds,
            Tag = fill.Tag ?? "",
            Transition = fill.TransitionKey,
            Speed = fill.Speed.Value,
            Scrubbed = fill.ScrubLocked,
            Loop = fill.Loop
        };
        page.Fills = [Snapshot(_fills[first]), Snapshot(_fills[first + 1])];
        page.Target = Math.Clamp(_target - first, 0, FillsPerPage - 1);
    }

    /// <summary>
    /// Puts one page on the desk. Nothing is on air when this runs, so each fill's own decoder can
    /// be replaced with the page's angle; the session, the programme and the replay rate are left
    /// exactly as they were.
    /// </summary>
    void LoadPage(int index)
    {
        if (_pages.Count == 0) _pages.Add(NewPage());
        while (_pages.Count <= index && _pages.Count < MaxPages) _pages.Add(NewPage());
        index = Math.Clamp(index, 0, _pages.Count - 1);
        var page = _pages[index];
        var first = index * FillsPerPage;
        _syncingFills = true;
        try
        {
            for (var slot = 0; slot < FillsPerPage; slot++)
            {
                var fill = _fills[first + slot];
                var saved = slot < page.Fills.Count && page.Fills[slot] is { } stored ? stored : new SavedFill();
                DetachLive(fill);
                if (fill.Index != _onAirFill) ClosePreview(fill);
                if (fill.Index != _onAirFill) fill.Playing = false;
                fill.CameraIndex = saved.Camera;
                fill.CameraLabel = saved.Label ?? "";
                fill.SourceName = saved.Source ?? "";
                fill.Loop = saved.Loop;
                fill.ScrubLocked = fill.Index == _onAirFill ? fill.ScrubLocked : saved.Scrubbed;
                fill.RewindSeconds = Math.Max(0, saved.Rewind);
                // Every fill carries a direct source or feed destination. Older files with no tag
                // fall back to the loaded source's own destination (or REPLAY for a raw camera).
                var fallbackTag = ReplaySelection.DefaultTag;
                if (!string.IsNullOrWhiteSpace(fill.SourceName))
                {
                    var loaded = ReplaySources().FirstOrDefault(item =>
                        string.Equals(item.Name, fill.SourceName, StringComparison.OrdinalIgnoreCase));
                    fallbackTag = loaded is not null
                        ? (loaded.IsMaster ? loaded.Name : loaded.OutputTag)
                        : fill.SourceName;
                }
                var savedTag = (saved.Tag ?? "").Trim();
                fill.Tag = MediaLibrary.NormalizeTag(savedTag.Length == 0 ? fallbackTag : savedTag);
                fill.TagSignature = "\u0000";
                ApplyTransitionSelection(fill, saved.Transition);
                var depth = Math.Max(1, Depth(fill.CameraIndex));
                fill.Rewind.Maximum = depth;
                fill.RewindSeconds = Math.Clamp(fill.RewindSeconds, 0, depth);
                fill.Rewind.Value = fill.RewindSeconds;
                fill.RewindValue.Text = $"{fill.RewindSeconds:0.0}s back";
                fill.Speed.Value = Math.Clamp(saved.Speed <= 0 ? 1 : saved.Speed, 0.1, 2);
                fill.SpeedValue.Text = $"{fill.Speed.Value:0.0}×";
                SyncTagBox(fill);
                fill.Preview.Source = fill.Ready && CameraFeed.Get(fill.CameraIndex).LastFrame is { } live ? live : null;
            }
        }
        finally { _syncingFills = false; }
        // The session's replay was opened by the old page, so the next play opens this one's angle.
        _transportFill = -1;
        ShowFillPage();
        SelectTarget(first + Math.Clamp(page.Target, 0, FillsPerPage - 1));
        for (var slot = 0; slot < FillsPerPage; slot++)
        {
            var fill = _fills[first + slot];
            if (!fill.Ready) { DetachLive(fill); continue; }
            if (fill.ScrubLocked)
            {
                ShowRewound(fill);
            }
            else
            {
                // An untouched fill follows its camera live again when its page opens.
                EnsureLive(fill);
                if (fill.Preview.Source is null && CameraFeed.Get(fill.CameraIndex).LastFrame is { } live)
                    fill.Preview.Source = live;
            }
        }
        RefreshFills();
    }

    /// <summary>Loads the saved hidden-source list and source order from a desk file or shared state.</summary>
    void ApplySavedSourceState(List<string>? hidden, List<string>? order)
    {
        _hiddenSources.Clear();
        if (hidden is not null)
            foreach (var name in hidden)
            {
                var clean = MediaLibrary.NormalizeSource(name);
                if (clean.Length > 0 && !IsSourceHidden(clean)) _hiddenSources.Add(clean);
            }
        _sourceOrder.Clear();
        if (order is not null)
            foreach (var name in order)
            {
                var clean = MediaLibrary.NormalizeSource(name);
                if (clean.Length > 0 && !_sourceOrder.Any(item =>
                        string.Equals(MediaLibrary.NormalizeSource(item), clean, StringComparison.OrdinalIgnoreCase)))
                    _sourceOrder.Add(clean);
            }
    }

    void SaveDesk()
    {
        if (_fills.Count == 0 || _pages.Count == 0) return;
        SavePage(_page);
        try
        {
            ReplayLiveReload.SuppressLocalWrites();
            Directory.CreateDirectory(Path.GetDirectoryName(DeskPath)!);
            File.WriteAllText(DeskPath, JsonSerializer.Serialize(new SavedDesk
            {
                Page = _page, SourcePage = _sourcePage, Pages = _pages, AutoClip = _autoClipEnabled,
                GoToHistory = _goToHistory.ToList(), HiddenSources = _hiddenSources.ToList(), SourceOrder = _sourceOrder.ToList()
            }));
        }
        catch { }
        NotifyShared();
    }

    void LoadDesk()
    {
        _pages.Clear();
        var page = 0;
        var sourcePage = 0;
        var autoClip = false;
        List<string>? goToHistory = null;
        List<string>? hiddenSources = null;
        List<string>? sourceOrder = null;
        try
        {
            if (File.Exists(DeskPath))
            {
                var saved = JsonSerializer.Deserialize<SavedDesk>(File.ReadAllText(DeskPath));
                if (saved is not null)
                {
                    sourcePage = saved.SourcePage; autoClip = saved.AutoClip; goToHistory = saved.GoToHistory;
                    hiddenSources = saved.HiddenSources; sourceOrder = saved.SourceOrder;
                }
                if (saved?.Pages is { Count: > 0 })
                {
                    foreach (var stored in saved.Pages.Take(MaxPages))
                    {
                        if (stored is null) continue;
                        stored.Fills ??= [];
                        while (stored.Fills.Count < 2) stored.Fills.Add(new SavedFill());
                        _pages.Add(stored);
                    }
                    page = saved.Page;
                }
            }
        }
        catch { }
        // A new desk starts with only page 1 (A/B); old files keep however many pages they saved.
        if (_pages.Count == 0) _pages.Add(NewPage());
        // A file that names a page the desk no longer has falls back to the first page.
        _page = Math.Clamp(page, 0, _pages.Count - 1);
        _sourcePage = Math.Max(0, sourcePage);
        ApplySavedSourceState(hiddenSources, sourceOrder);
        _autoClipEnabled = autoClip;
        _autoClip.Enabled = _autoClipEnabled;
        LoadGoToHistory(goToHistory);
        UpdateAutoClipButton();
        _wasAutoClipOnAir = _session?.ReplayOnAir == true;
    }

    /// <summary>
    /// Takes one fill to air. The session's replay source is the chosen camera, the replay is rewound
    /// to the fill's moment, and it opens on the fill's own hand-over, so two fills can arrive
    /// differently from the same wall.
    /// </summary>
    void Take(int index, bool cut = false)
    {
        FlushMarkJournal();
        var fill = _fills.ElementAtOrDefault(index);
        if (fill is null) return;
        if (_session is null) { _status.Text = "No media session; this window needs the main show window."; return; }
        if (!fill.Ready) { _status.Text = $"FILL {fill.Name} has no source. Pick one from the wall first."; return; }

        // Remember the real moment the fill was showing before re-reading the camera, so the take
        // starts on that same moment even when the camera kept recording since the fill was loaded.
        var desiredMoment = fill.RewindSeconds > 0.05
            ? _booth?.MomentAt(fill.CameraIndex, fill.RewindSeconds)
            : null;
        _booth?.RefreshPreviewCamera(fill.CameraIndex);

        var entry = CameraEntry(fill.CameraIndex, fill.CameraLabel);
        // CUT ignores the fill's picker and always hard cuts. TAKE uses the fill's own choice: a
        // preset, a saved video transition, or the camera's own switch.
        var cutChoice = new TransitionChoice("Cut", "Cut");
        TransitionChoice choice;
        if (cut) choice = cutChoice;
        else if (fill.Transition.SelectedItem is TransitionChoice selected) choice = selected;
        else
        {
            var choices = fill.Transition.ItemsSource as IEnumerable<TransitionChoice>;
            choice = choices?.FirstOrDefault(item =>
                string.Equals(item.Key, fill.TransitionKey, StringComparison.OrdinalIgnoreCase)) ?? cutChoice;
        }
        var video = cut ? null : choice.Video;
        // A video hand-over arrives on the ordinary dissolve path underneath the clip; the plain
        // preset itself uses its own key. A Cut carries no video at all.
        var sessionTransition = video is not null ? "Fade" : choice.Key;
        var seconds = video is { } chosenVideo
            ? MediaLibrary.NormalizeTransitionSeconds(chosenVideo.LengthSeconds > chosenVideo.MarkInSeconds
                ? chosenVideo.LengthSeconds - chosenVideo.MarkInSeconds
                : Math.Max(chosenVideo.CutSeconds, MediaLibrary.DefaultTransitionSeconds))
            : MediaLibrary.NormalizeTransitionSeconds(_preferences.ReplaySwitchTransitionSeconds <= 0
                ? MediaLibrary.DefaultTransitionSeconds : _preferences.ReplaySwitchTransitionSeconds);
        // Remember where the outgoing auto clip ended before the session repoints its playhead at
        // the new replay. It is only finished once the new take really goes on air.
        var replacedAutoClipEnd = _autoClip.CurrentMoment();
        _inAutoClipTake = true;
        var takenOnAir = false;
        var outputTag = EffectiveOutputTag(fill);
        try
        {
            _session.SetReplayTag(outputTag);
            // The green camera is what Replay will use, so the take can come from an angle that is not on
            // air. Selecting it only previews it; the audience sees nothing until the replay starts.
            _session.Select(entry);
            // The session owns the hand-over it reads when it builds the replay cue. Set it before
            // BeginReplay so the synthetic replay entry carries it, and give the take its exact video
            // transition (or no video) so a Cut can never inherit a leftover switch clip.
            _session.SetReplaySwitch(sessionTransition, seconds);
            if (video is { } selectedVideo)
                _session.SetReplayTakeVideo(selectedVideo.Path, selectedVideo.MarkInSeconds,
                    selectedVideo.CutSeconds, selectedVideo.EffectiveKeys());
            else
                _session.SetReplayTakeVideo(null);
            // Preferences only store a known preset; the fill's own page file keeps the video choice.
            _preferences.ReplaySwitchTransition = sessionTransition;
            try { PreferencesStore.Save(_preferences); } catch { }

            if (!_session.BeginReplay(keepDeskHandover: true))
            {
                _status.Text = $"FILL {fill.Name} · {FillDisplayName(fill)} has nothing recorded yet. Open its camera for a few seconds, then take it again.";
                return;
            }
            // BeginReplay opens on the newest frame; the start bar is what the operator set, so seek
            // there before going to air. Use the recorded moment so the taken replay and the fill
            // preview agree even if the booth's window was older than this fresh snapshot. A take at
            // zero is the live edge: let Start replay step back from it on its own.
            _session.SetReplaySpeed(fill.Speed.Value);
            if (desiredMoment is { } moment) _session.SeekReplayToMoment(moment);
            else if (fill.RewindSeconds > 0.05) _session.SeekReplay(fill.RewindSeconds);
            // Nothing starts on its own. The send bar takes the fill to air on the frame it holds, and
            // ▶ is what rolls it from there, so a correction or a still frame goes out exactly as set.
            takenOnAir = _session.PlayReplay();
        }
        finally
        {
            _inAutoClipTake = false;
            _wasAutoClipOnAir = _session.ReplayOnAir;
        }
        if (takenOnAir)
        {
            if (_autoClip.IsRecording) _autoClip.Finish("taken off air", replacedAutoClipEnd, preferSession: false);
            if (_autoClipEnabled) StartAutoClipForFill(fill);
        }
        // A taken fill is locked to the replay: live updates must not overwrite the on-air
        // picture. The lock lasts until the replay is cleared or returned to live.
        fill.ScrubLocked = true;
        DetachLive(fill);
        if (takenOnAir && _session is not null)
        {
            // The session may have clamped the chosen moment or stepped back from the live edge.
            // Show the frame it actually holds in the fill card too, and keep Playing in step.
            SyncFillRewind(fill, Math.Max(0, _session.ReplayBack));
            fill.Playing = _session.ReplayTransportPlaying;
        }
        OpenPreview(fill, fill.RewindSeconds, fill.Playing);
        _transportFill = index;
        _onAirFill = index;
        SavePage(_page);
        _onAir.Text = $"PROGRAMME · FILL {fill.Name} · {FillDisplayName(fill)} · {fill.RewindSeconds:0.0}s back · source {outputTag}";
        var autoClipNote = _autoClip.IsRecording ? " · AUTO CLIP recording" : "";
        _status.Text = $"{(cut ? "CUT" : "TAKEN")} · {FillDisplayName(fill)} is replaying {fill.RewindSeconds:0.0}s back · "
            + $"{choice.Description} · source {outputTag}.{autoClipNote}";
        RefreshFills();
        NotifyShared();
        if (takenOnAir) MacroTriggerBus.NotifyTransition(choice.Key, "replay");
    }

    int _transportFill = -1;

    /// <summary>
    /// Opens one fill's camera as a replay in the preview, so its transport has something to roll.
    /// Nothing goes to air here: PLAY and the position bar only check the replay; TAKE sends it.
    /// </summary>
    bool EnsureTransport(Fill fill)
    {
        if (_session is null) { _status.Text = "No media session; this window needs the main show window."; return false; }
        if (!fill.Ready) { _status.Text = $"FILL {fill.Name} has no source. Pick one from the wall first."; return false; }
        if (_transportFill == fill.Index && _session.IsReplaying) return true;
        var desiredMoment = fill.RewindSeconds > 0.05
            ? _booth?.MomentAt(fill.CameraIndex, fill.RewindSeconds)
            : null;
        _booth?.RefreshPreviewCamera(fill.CameraIndex);
        _session.SetReplayTag(EffectiveOutputTag(fill));
        _session.Select(CameraEntry(fill.CameraIndex, fill.CameraLabel));
        // PLAY only stages a preview; do not carry an earlier take's one-take video hand-over
        // into it. TAKE sets its own hand-over again before BeginReplay.
        if (!_session.BeginReplay())
        {
            _status.Text = $"FILL {fill.Name} · {FillDisplayName(fill)} has nothing recorded yet. Open its camera for a few seconds, then press play again.";
            return false;
        }
        if (desiredMoment is { } moment) _session.SeekReplayToMoment(moment);
        else if (fill.RewindSeconds > 0.05) _session.SeekReplay(fill.RewindSeconds);
        _transportFill = fill.Index;
        SyncFillRewind(fill, Math.Max(0, _session.ReplayBack));
        return true;
    }

    /// <summary>Sets a fill's start point and bar to a seconds-back value without firing the scrub
    /// bar's change handler, and updates the depth readout from the current preview window.</summary>
    void SyncFillRewind(Fill fill, double secondsBack)
    {
        var depth = Depth(fill.CameraIndex);
        if (depth <= 0.05 && _session is not null) depth = _session.ReplayDepth;
        var maximum = Math.Max(1, depth);
        _syncingFills = true;
        try
        {
            fill.Rewind.Maximum = maximum;
            fill.RewindSeconds = Math.Clamp(double.IsFinite(secondsBack) ? secondsBack : 0, 0, maximum);
            fill.Rewind.Value = fill.RewindSeconds;
        }
        finally { _syncingFills = false; }
        fill.RewindText.Text = RewindLabel(fill);
        fill.RewindValue.Text = $"{fill.RewindSeconds:0.0}s back";
    }

    /// <summary>PLAY/STOP for one fill: it rolls the replay from the fill's start point and holds it again.</summary>
    void ToggleTransport(Fill fill)
    {
        if (_session is null) return;
        if (!_session.IsReplaying)
        {
            // Play opens this fill as a replay, but only in the preview: it does not go to air
            // until TAKE. The start bar's moment is kept.
            if (!EnsureTransport(fill)) return;
        }
        // Playing a fill is an explicit replay use; stop live updates while it is shown.
        fill.ScrubLocked = true;
        DetachLive(fill);
        var wasPlaying = _session.ReplayTransportPlaying;
        var playing = !wasPlaying;
        fill.Playing = playing;
        _session.SetReplaySpeed(fill.Speed.Value);
        if (playing)
        {
            // A roll always begins at the fill's start point, so the bar is the start of the replay.
            // At the exact live edge there is no next frame; step back like Start replay does so the
            // first Play press rolls footage instead of immediately hitting the end of the clip.
            if (fill.RewindSeconds < 0.5 && _session.ReplayDepth > 0.2)
                SyncFillRewind(fill, Math.Min(_session.ReplayDepth - 0.05, Math.Min(6, _session.ReplayDepth * 0.5)));
            _session.SeekReplay(fill.RewindSeconds);
            if (!_session.ReplayTransportPlaying) _session.TogglePlayPause();
        }
        else if (wasPlaying)
        {
            _session.TogglePlayPause();
        }
        fill.Playing = _session.ReplayTransportPlaying;
        // The fill's own picture follows the button, so ▶ and ❚❚ visibly roll and hold the footage.
        OpenPreview(fill, fill.Playing ? fill.RewindSeconds : Math.Max(0, _session.ReplayBack),
            fill.Playing);
        _status.Text = _session.ReplayTransportPlaying
            ? $"FILL {fill.Name} · replay rolling {fill.Speed.Value:0.0}× from {fill.RewindSeconds:0.0}s back."
            : $"FILL {fill.Name} · replay held on a frame at {Math.Max(0, _session.ReplayBack):0.0}s back.";
        RefreshFills();
    }

    /// <summary>Logs the target fill's angle and replay start as a play in the Review Library.</summary>
    void LogPlay()
    {
        try
        {
            var hub = ReviewHub.Current;
            if (hub is null)
            {
                _status.Text = "PLAY NOT LOGGED · the review log is not open yet";
                return;
            }
            var fill = _fills.ElementAtOrDefault(_target);
            var ready = fill is { Ready: true };
            var selection = new ReplaySelection
            {
                CameraIndex = ready ? fill!.CameraIndex : -1,
                MarkInBack = ready ? fill!.RewindSeconds : 0,
                MarkOutBack = 0,
                Rating = 3
            };
            selection.SetTags(fill is { Ready: true } readyFill ? EffectiveOutputTag(readyFill) : ReplaySelection.DefaultTag);
            var state = hub.Engine.State;
            selection.GameClock = state.GameClockText;
            selection.Period = PeriodDisplay.Format(state);
            selection.Score = $"{state.AwayAbbreviation} {state.AwayScore} – {state.HomeScore} {state.HomeAbbreviation}";
            var play = hub.LogCurrent(selection);
            var clipPath = ready ? _booth?.ClipAt(fill!.CameraIndex, fill.RewindSeconds)?.Path ?? "" : "";
            if (clipPath.Length > 0)
            {
                play.ClipPath = clipPath;
                hub.UpdatePlay(play);
            }
            _status.Text = $"PLAY LOGGED · {play.Label} · {play.TitleLine}";
        }
        catch (Exception ex)
        {
            _status.Text = "PLAY NOT LOGGED · " + ex.Message;
        }
    }

    /// <summary>Opens the shared Review Library on a chosen tab: 0 Plays, 1 Cutups, 2 Reports.</summary>
    void OpenReviewLibrary(int tabIndex = 0)
    {
        var hub = ReviewHub.Current;
        if (hub is null)
        {
            _status.Text = "REVIEW LIBRARY · the review log is not open yet";
            return;
        }
        if (_reviewWindow is { IsVisible: true })
        {
            if (_reviewWindow.WindowState == WindowState.Minimized) _reviewWindow.WindowState = WindowState.Normal;
            _reviewWindow.SelectTab(tabIndex);
            App.ActivateQuiet(_reviewWindow);
            return;
        }
        _reviewWindow = new CutupsWindow(hub, _preferences.Theme) { Owner = this };
        _reviewWindow.SelectTab(tabIndex);
        _reviewWindow.Closed += (_, _) => _reviewWindow = null;
        App.ShowQuiet(_reviewWindow);
    }

    void ScheduleMarkJournal(Fill fill)
    {
        if (_disposed || fill.CameraIndex < 0) return;
        _markJournalFill = fill;
        _markJournal.Stop();
        _markJournal.Start();
    }

    void FlushMarkJournal()
    {
        _markJournal.Stop();
        var fill = _markJournalFill;
        _markJournalFill = null;
        if (_disposed || fill is null || fill.CameraIndex < 0) return;
        var hub = ReviewHub.Current;
        if (hub is null) return;
        try
        {
            ReviewAuditWiring.RecordReviewMark(hub.GameId, "", fill.RewindSeconds, 0, fill.CameraIndex,
                note: $"Replay Switch fill {fill.Name} start bar");
        }
        catch { /* a journal write failure must never stop a take or log */ }
    }

    /// <summary>The library entry for one camera index, so the take carries that camera's settings.</summary>
    MediaEntry CameraEntry(int index, string label) =>
        _session?.Library.FirstOrDefault(entry => entry.IsCamera && entry.CameraIndex == index)
        ?? new MediaEntry(MediaLibrary.CameraPath(index), "Camera", Name: label, CameraDevice: index);

    /// <summary>
    /// Runs one Replay Switch shortcut. Every action in this window is on this list and every one of
    /// them can be rebound in Settings · Keybinds.
    /// </summary>
    bool RunShortcut(string action)
    {
        switch (action)
        {
            case "rswitch.targetA": SelectTarget(0); return true;
            case "rswitch.targetB": SelectTarget(1); return true;
            case "rswitch.targetC": SelectTarget(2); return true;
            case "rswitch.targetD": SelectTarget(3); return true;
            case "rswitch.targetE": SelectTarget(4); return true;
            case "rswitch.targetF": SelectTarget(5); return true;
            case "rswitch.targetG": SelectTarget(6); return true;
            case "rswitch.targetH": SelectTarget(7); return true;
            case "rswitch.targetI": SelectTarget(8); return true;
            case "rswitch.targetJ": SelectTarget(9); return true;
            case "rswitch.targetK": SelectTarget(10); return true;
            case "rswitch.targetL": SelectTarget(11); return true;
            case "rswitch.takeA": Take(0); return true;
            case "rswitch.cutA": Take(0, cut: true); return true;
            case "rswitch.takeB": Take(1); return true;
            case "rswitch.cutB": Take(1, cut: true); return true;
            case "rswitch.takeC": Take(2); return true;
            case "rswitch.cutC": Take(2, cut: true); return true;
            case "rswitch.takeD": Take(3); return true;
            case "rswitch.cutD": Take(3, cut: true); return true;
            case "rswitch.takeE": Take(4); return true;
            case "rswitch.cutE": Take(4, cut: true); return true;
            case "rswitch.takeF": Take(5); return true;
            case "rswitch.cutF": Take(5, cut: true); return true;
            case "rswitch.takeG": Take(6); return true;
            case "rswitch.cutG": Take(6, cut: true); return true;
            case "rswitch.takeH": Take(7); return true;
            case "rswitch.cutH": Take(7, cut: true); return true;
            case "rswitch.takeI": Take(8); return true;
            case "rswitch.cutI": Take(8, cut: true); return true;
            case "rswitch.takeJ": Take(9); return true;
            case "rswitch.cutJ": Take(9, cut: true); return true;
            case "rswitch.takeK": Take(10); return true;
            case "rswitch.cutK": Take(10, cut: true); return true;
            case "rswitch.takeL": Take(11); return true;
            case "rswitch.cutL": Take(11, cut: true); return true;
            case "rswitch.nextcamera": LoadNextCamera(1); return true;
            case "rswitch.previouscamera": LoadNextCamera(-1); return true;
            case "rswitch.playpause": ToggleTransport(_fills[_target]); return true;
            case "rswitch.rewindback": Jog(1); return true;
            case "rswitch.rewindforward": Jog(-1); return true;
            case "rswitch.gototc": return FocusGoToTcBox();
            case "rswitch.frameback": StepTargetFrameBack(); return true;
            case "rswitch.frameforward": StepTargetFrameForward(); return true;
            case "rswitch.loop": ToggleTargetLoop(); return true;
            case "rswitch.liveedge": JumpTargetToLiveEdge(); return true;
            case "rswitch.slower": StepTargetSpeed(-0.25); return true;
            case "rswitch.faster": StepTargetSpeed(0.25); return true;
            case "rswitch.speedreset": SetTargetSpeed(1.0); return true;
            case "rswitch.refresh": RefreshFootage(); return true;
            case "rswitch.clear": ClearReplay(); return true;
            case "rswitch.live": ReturnToLive(); return true;
            default: return false;
        }
    }

    /// <summary>Steps the wall and loads the next source into the target fill.</summary>
    void LoadNextCamera(int delta)
    {
        var sources = ReplaySources();
        if (sources.Count == 0) { _status.Text = "No camera sources found. Assign a camera in Feed Manager and press REFRESH."; return; }
        var fill = _fills[_target];
        var current = fill.SourceName.Length == 0 ? -1 : sources.ToList().FindIndex(source =>
            string.Equals(source.Name, fill.SourceName, StringComparison.OrdinalIgnoreCase));
        if (current < 0) current = sources.ToList().FindIndex(source => source.CameraIndex == fill.CameraIndex);
        var next = current < 0 ? 0 : (current + delta + sources.Count) % sources.Count;
        LoadSource(sources[next]);
    }

    /// <summary>
    /// CLEAR: takes the replay off the audience output and starts nothing in its place, so the
    /// published layout is what the audience sees. RETURN TO LIVE keeps the camera; this does not.
    /// </summary>
    void ClearReplay()
    {
        if (_session is null)
        {
            _status.Text = "No media session; this window needs the main show window.";
            return;
        }
        FinishAutoClip("replay cleared");
        _session.LeaveReplay();
        _onAirFill = -1;
        _transportFill = -1;
        _onAir.Text = "PROGRAMME · layout";
        ResumeFillsLive();
        _status.Text = "Replay cleared · the audience output is back on the published layout.";
        RefreshFills();
        ApplyPendingSharedReload();
    }

    /// <summary>CLEAR ALL: takes every media source off every live output and resets this desk's on-air state.</summary>
    void ClearAllLiveOutputs()
    {
        if (_session is null)
        {
            _status.Text = "No media session; this window needs the main show window.";
            return;
        }
        FinishAutoClip("all live outputs cleared");
        _session.ClearLiveOutputs();
        _onAirFill = -1;
        _transportFill = -1;
        _onAir.Text = "PROGRAMME · layout";
        LiveClipsBus.Shared.SetLive("Layout", null);
        ResumeFillsLive();
        RefreshFills();
        ApplyPendingSharedReload();
        _status.Text = "All live outputs cleared · every clip, image, replay, audio, camera and microphone is off the programme.";
    }

    void ReturnToLive()
    {
        // Finish the clip while the session still knows the on-air replay moment, then take the
        // programme back live. The fills themselves are kept: only their lock/decoder is reset, so
        // an early replay can return live, pick up the newest footage and be taken again.
        FinishAutoClip("returned to live");
        _session?.ReturnToLive();
        _onAirFill = -1;
        _transportFill = -1;
        _onAir.Text = "PROGRAMME · layout";
        ResumeFillsLive();
        SavePage(_page);
        // Re-read the recordings so the fills' rewind windows include the footage that arrived
        // while the replay was on air; this does not clear the loaded source or its settings.
        RefreshFootage();
        RefreshFills();
        _status.Text = "Returned to live · fills stay loaded on their sources and now follow the newest footage.";
        ApplyPendingSharedReload();
    }

    /// <summary>Returns every ready fill to its live source after a replay is cleared or the
    /// programme returns to live. This removes the scrub/playback lock and stops each fill's
    /// decoder, but deliberately keeps the loaded source, camera, rewind point, output source
    /// choice, speed, hand-over and loop so the fill is ready to replay again at once.</summary>
    void ResumeFillsLive()
    {
        foreach (var fill in _fills)
        {
            fill.Playing = false;
            fill.ScrubLocked = false;
            DetachLive(fill);
            ClosePreview(fill);
            if (!fill.Ready) continue;
            EnsureLive(fill);
            if (fill.Preview.Source is null && CameraFeed.Get(fill.CameraIndex).LastFrame is { } live)
                fill.Preview.Source = live;
        }
    }

    // ---- Auto clip ---------------------------------------------------------------------------

    /// <summary>Turns Auto Clip on or off from the header button. Turning it off finishes and saves
    /// the clip that is already running; turning it on during an on-air replay starts at once.</summary>
    void ToggleAutoClip() => SetAutoClipEnabled(!_autoClipEnabled, persist: true);

    void SetAutoClipEnabled(bool enabled, bool persist)
    {
        var changed = _autoClipEnabled != enabled;
        if (!enabled && changed) FinishAutoClip("auto clip switched off");
        _autoClipEnabled = enabled;
        _autoClip.Enabled = enabled;
        if (enabled && changed && _loaded && _session is { ReplayOnAir: true } && !_autoClip.IsRecording)
            StartAutoClipForSession();
        UpdateAutoClipButton();
        if (persist && _loaded) SaveDesk();
    }

    void UpdateAutoClipButton()
    {
        if (_autoClipButton is null) return;
        _autoClipButton.Content = _autoClipEnabled ? "AUTO CLIP · ON" : "AUTO CLIP · OFF";
        _autoClipButton.Foreground = _autoClipEnabled ? Solid("#8DEBCB") : Solid("#F4F7FB");
        _autoClipButton.BorderBrush = _autoClipEnabled ? Solid("#8DEBCB") : Solid("#2A2A2A");
        _autoClipButton.ToolTip = _autoClipEnabled
            ? "Auto Clip is on: each replay is saved from the moment it goes on air until it is cleared or taken off air. Click to turn it off."
            : "Auto Clip is off: click to save each replay from the moment it goes on air until it is cleared or taken off air.";
    }

    void StartAutoClipForFill(Fill fill)
    {
        if (!_autoClipEnabled || !fill.Ready || _session is not { ReplayOnAir: true }) return;
        _autoClip.Start(fill.CameraIndex, fill.CameraLabel);
    }

    void StartAutoClipForSession()
    {
        if (!_autoClipEnabled || _session is not { ReplayOnAir: true } || _autoClip.IsRecording) return;
        var fill = _onAirFill >= 0 ? _fills.ElementAtOrDefault(_onAirFill) : null;
        MediaEntry? camera;
        if (_session.HasReplayPreview && fill is { Ready: true })
            camera = CameraEntry(fill.CameraIndex, fill.CameraLabel);
        else
            camera = _session.ReplayCameraEntry ?? (fill is { Ready: true } ? CameraEntry(fill.CameraIndex, fill.CameraLabel) : null) ?? _session.CameraEntry;
        if (camera is null) return;
        _autoClip.Start(camera.CameraIndex, camera.Label);
    }

    void FinishAutoClip(string reason, DateTimeOffset? endMoment = null, bool preferSession = true)
    {
        if (!_autoClip.IsRecording) return;
        _autoClip.Finish(reason, endMoment, preferSession);
    }

    /// <summary>Keeps the auto clip in step with the session: starts for an on-air replay while the
    /// toggle is on, tracks the frame, finishes when the replay leaves, and splits a clip when
    /// another replay is promoted in its place.</summary>
    void SyncAutoClipLive()
    {
        if (_disposed || _inAutoClipTake || _session is null) return;
        if (_session.ReplayOnAir)
        {
            if (_autoClip.IsRecording && _autoClip.CueChanged())
            {
                _autoClip.Finish("taken off air", null, preferSession: false);
                if (_autoClipEnabled) StartAutoClipForSession();
            }
            else if (_autoClip.IsRecording)
            {
                _autoClip.Track();
            }
            else if (_autoClipEnabled && !_wasAutoClipOnAir)
            {
                StartAutoClipForSession();
            }
        }
        else if (_autoClip.IsRecording)
        {
            _autoClip.Finish("taken off air");
        }
        _wasAutoClipOnAir = _session.ReplayOnAir;
    }

    void SessionAutoClipChanged()
    {
        if (_disposed || _session is null) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(SessionAutoClipChanged)); return; }
        SyncAutoClipLive();
    }

    void CatalogChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(CatalogChanged); return; }
        _wallSignature = "\u0000";
        RefreshWall();
        // Saved video transitions may have been added, renamed or deleted: refresh every fill's
        // hand-over list while keeping the choice each fill already had.
        _syncingFills = true;
        try
        {
            foreach (var fill in _fills) ApplyTransitionSelection(fill, fill.TransitionKey);
        }
        finally { _syncingFills = false; }
        RefreshFills();
    }
}
