using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Scoreboard.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Scoreboard.Desktop;

public sealed class UserPreferences
{
    /// <summary>Bumped when the shipped defaults change, so older files take the new defaults once.</summary>
    public int Schema { get; set; }

    /// <summary>"System" follows Windows' app theme; "Dark" and "Light" pin one.</summary>
    public string Theme { get; set; } = "System";

    /// <summary>
    /// Which desk this operator is allowed to use: Full, Scorekeeper, Graphics or Cues. Tabs outside
    /// the role are hidden, and the phone remote refuses score changes for the graphics role.
    /// </summary>
    public string OperatorRole { get; set; } = "Full";
    public bool ShowHeadingHints { get; set; }

    /// <summary>The operator interface's accent: tab outlines, selected rows, live badges.</summary>
    public string AccentColor { get; set; } = "#FF38D7A3";

    /// <summary>The filled actions — Update Output, confirm buttons, an on toggle.</summary>
    public string AccentColor2 { get; set; } = "#FF0B6B50";

    /// <summary>Off until the operator turns the phone remote on and gives it a password.</summary>
    public bool RemoteEnabled { get; set; }
    public int RemotePort { get; set; } = 8080;
    public string RemotePassword { get; set; } = "";

    /// <summary>
    /// A SHA-256 of the operator lock password, never the password itself. Empty means the lock
    /// button asks the operator to create one; a value means it asks to confirm before locking and
    /// to enter it again before the desk is released.
    /// </summary>
    public string OperatorLockPasswordHash { get; set; } = "";

    /// <summary>
    /// An optional override for where the installed app looks for releases. Empty means the
    /// built-in GitHub feed (prereleases included); a URL here points at a manifest on another host.
    /// </summary>
    public string UpdateFeedUrl { get; set; } = "";
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>
    /// Next down prints the new down alone ("2nd Down") until the distance is set, instead of
    /// showing the previous series' distance beside it.
    /// </summary>
    public bool NextDownPreview { get; set; }

    /// <summary>New Series goes straight to air instead of waiting for Update Output.</summary>
    public bool NewSeriesLive { get; set; }

    /// <summary>The pen width the operator last used, kept across shows.</summary>
    public double AnnotationWidth { get; set; } = 3;

    /// <summary>Seconds before annotation ink fades; zero keeps it until Clear.</summary>
    public double AnnotationFadeSeconds { get; set; } = 1;

    /// <summary>Broadcast pen shadow: on by default, black, with an adjustable size and color.</summary>
    public bool AnnotationShadowEnabled { get; set; } = true;
    public string AnnotationShadowColor { get; set; } = "#000000";
    public double AnnotationShadowSize { get; set; } = 2.5;

    /// <summary>
    /// How long the graphic holds an old value before printing the new one, in seconds. 0 is
    /// instant. This is a show-wide timing choice, not a property of one element.
    /// </summary>
    public double ValueSwitchDelay { get; set; }

    /// <summary>
    /// Minutes between recovery points. Five is the default, 0 turns autosave off, and every
    /// positive value is a whole number of minutes.
    /// </summary>
    public int AutosaveMinutes { get; set; } = 5;

    /// <summary>
    /// Off by default: when the final period or full time expires, add the result to each team's
    /// win-loss-tie record. A side with no record is left alone.
    /// </summary>
    public bool AutoUpdateRecord { get; set; }

    /// <summary>
    /// "PlayUntilWinner" holds a tie at End of Reg. and keeps overtime available indefinitely;
    /// "AllowTie" permits the game to finish level once <see cref="TieAllowPeriod"/> is reached.
    /// </summary>
    public string TieRule { get; set; } = "PlayUntilWinner";

    /// <summary>The last period that may end level and still be recorded as a tie.</summary>
    public int TieAllowPeriod { get; set; } = 4;

    /// <summary>The output tag Camera Switch Fill A sends to (empty follows the camera's own tag).</summary>
    public string CameraFillATag { get; set; } = "";

    /// <summary>The output tag Camera Switch Fill B sends to (empty follows the camera's own tag).</summary>
    public string CameraFillBTag { get; set; } = "";

    /// <summary>Output tags for Camera Switch fills C through L (empty follows the camera's own tag).</summary>
    public string CameraFillCTag { get; set; } = "";
    public string CameraFillDTag { get; set; } = "";
    public string CameraFillETag { get; set; } = "";
    public string CameraFillFTag { get; set; } = "";
    public string CameraFillGTag { get; set; } = "";
    public string CameraFillHTag { get; set; } = "";
    public string CameraFillITag { get; set; } = "";
    public string CameraFillJTag { get; set; } = "";
    public string CameraFillKTag { get; set; } = "";
    public string CameraFillLTag { get; set; } = "";

    /// <summary>The saved output tag for a Camera Switch fill 0..11 (A..L), or blank for Default.</summary>
    public string GetCameraFillTag(int fill) => Math.Clamp(fill, 0, 11) switch
    {
        0 => CameraFillATag, 1 => CameraFillBTag, 2 => CameraFillCTag, 3 => CameraFillDTag,
        4 => CameraFillETag, 5 => CameraFillFTag, 6 => CameraFillGTag, 7 => CameraFillHTag,
        8 => CameraFillITag, 9 => CameraFillJTag, 10 => CameraFillKTag, _ => CameraFillLTag
    };

    /// <summary>Stores the output tag for a Camera Switch fill 0..11 (A..L). Blank means Default.</summary>
    public void SetCameraFillTag(int fill, string value)
    {
        var tag = string.IsNullOrWhiteSpace(value) ? "" : MediaLibrary.NormalizeTag(value);
        switch (Math.Clamp(fill, 0, 11))
        {
            case 0: CameraFillATag = tag; break;
            case 1: CameraFillBTag = tag; break;
            case 2: CameraFillCTag = tag; break;
            case 3: CameraFillDTag = tag; break;
            case 4: CameraFillETag = tag; break;
            case 5: CameraFillFTag = tag; break;
            case 6: CameraFillGTag = tag; break;
            case 7: CameraFillHTag = tag; break;
            case 8: CameraFillITag = tag; break;
            case 9: CameraFillJTag = tag; break;
            case 10: CameraFillKTag = tag; break;
            default: CameraFillLTag = tag; break;
        }
    }

    /// <summary>Off until a league cloud endpoint is configured.</summary>
    public bool LeagueCloudEnabled { get; set; }
    /// <summary>POST endpoint for this game's live snapshot.</summary>
    public string LeagueCloudUploadUrl { get; set; } = "";
    /// <summary>GET endpoint for the league's current games; may contain {league}.</summary>
    public string LeagueCloudFeedUrl { get; set; } = "";
    public string LeagueCloudLeagueId { get; set; } = "default";
    /// <summary>Optional bearer token. It stays on this computer with the other preferences.</summary>
    public string LeagueCloudApiKey { get; set; } = "";
    public int LeagueCloudPollSeconds { get; set; } = 15;

    /// <summary>The sport the operator last ran, so a launcher "New Game" opens the game they expect.</summary>
    public string LastSport { get; set; } = "football";

    /// <summary>
    /// The four quick-layout buttons above the sound meter. Each one points at a layout on any
    /// display, so the operator can reach a scorebug, a lower third or a sponsor board in one press.
    /// </summary>
    public List<QuickLayoutBinding> QuickLayouts { get; set; } = [];

    /// <summary>Twelve quick-media buttons above the quick layouts. Each one points at a library path.</summary>
    public List<QuickMediaBinding> QuickMedia { get; set; } = [];

    /// <summary>The operator's own multiview tile layout: previews, audience displays, cameras or replay.</summary>
    public List<MultiviewTileBinding> MultiviewTiles { get; set; } = [];

    /// <summary>
    /// Per-camera routing for Camera Switch: the displays and venue channels a take reaches, plus
    /// the tags the camera carries so tagged scorebug video boxes show it.
    /// </summary>
    public List<CameraRoute> CameraRoutes { get; set; } = [];

    /// <summary>The house pattern every camera follows until it is given its own routing.</summary>
    public ProgrammeRoute ProgrammeRoute { get; set; } = new();

    /// <summary>
    /// Camera Switch's eight-or-more source slots, by media path. A blank entry is an empty cell,
    /// so an operator can park a camera on any slot and leave the rest free.
    /// </summary>
    public List<string> CameraSlots { get; set; } = [];

    /// <summary>
    /// Camera Switch sources the operator removed from the wall, by media path or token. A
    /// removed camera stays hidden until it is restored, so it is not auto-placed again.
    /// </summary>
    public List<string> CameraWallHidden { get; set; } = [];

    /// <summary>
    /// The output tag chosen for a clip or camera in Live Clips / Camera Switch, by library path.
    /// A missing path is the Default: the item keeps the tag it already carries.
    /// </summary>
    public Dictionary<string, string> MediaTags { get; set; } = [];

    /// <summary>Where the operator's ffmpeg.exe lives, when it is not on PATH or beside the app.</summary>
    public string FfmpegPath { get; set; } = "";

    /// <summary>Show the source name in each multiview tile's bottom corner.</summary>
    public bool MultiviewShowLabels { get; set; } = true;

    /// <summary>Font family source for the multiview tile name labels; empty uses Segoe UI.</summary>
    public string MultiviewLabelFont { get; set; } = "";

    /// <summary>Size in pixels of the multiview tile name labels (8–72, default 22).</summary>
    public double MultiviewLabelSize { get; set; } = 22;

    /// <summary>Where multiview tile names sit, inside or outside the tile (default BottomLeft).</summary>
    public string MultiviewLabelPosition { get; set; } = MultiviewWindow.DefaultLabelPosition;

    /// <summary>
    /// How many multiview tiles share a row. Zero sizes the wall automatically; 2 gives each
    /// source a quarter of the screen and 4 gives it a quarter of a quarter, which is how a
    /// director packs a full camera bank onto one monitor.
    /// </summary>
    public int MultiviewColumns { get; set; }

    /// <summary>Thickness in pixels of the border gap between multiview tiles (0–64).</summary>
    public int MultiviewBorderThickness { get; set; } = 4;

    /// <summary>Colour behind the multiview tiles that shows as the tile border; empty uses the theme border colour.</summary>
    public string MultiviewBorderColor { get; set; } = "";

    /// <summary>Optional photo behind the multiview tiles that shows through the tile gaps; empty is no photo.</summary>
    public string MultiviewBorderImagePath { get; set; } = "";

    /// <summary>Show the camera name in each Replay Booth tile's bottom corner.</summary>
    public bool ReplayBoothShowLabels { get; set; } = true;

    /// <summary>How far back the Replay Booth and its browser page can rewind, in seconds.</summary>
    public int ReplaySeconds { get; set; } = 120;

    /// <summary>Replay playback speed, 0.1x to 2.0x. One is real time.</summary>
    public double ReplaySpeed { get; set; } = 1;

    /// <summary>
    /// A video played over the replay box when a replay goes on air, so the switch reads as a
    /// produced hand-over instead of a cut. Empty means the ordinary fade/slide/zoom runs instead.
    /// </summary>
    public string ReplaySwitchVideo { get; set; } = string.Empty;

    /// <summary>
    /// Seconds the replay switch video covers the picture before the replay is revealed. Zero lets
    /// the clip play to its own end.
    /// </summary>
    public double ReplaySwitchVideoCutSeconds { get; set; }

    /// <summary>
    /// How a replay arrives when it has no switch video: "Camera" follows the replay's camera, or
    /// Cut/Fade/Slide/Zoom give replays an animation of their own.
    /// </summary>
    public string ReplaySwitchTransition { get; set; } = "Camera";

    /// <summary>Seconds the replay's own switch animation runs (0–5).</summary>
    public double ReplaySwitchTransitionSeconds { get; set; } = 0.45;

    /// <summary>
    /// The tag a replay carries. A scorebug video element tagged with this shows replays, so the
    /// operator can give replays their own box instead of reusing a camera's tag.
    /// </summary>
    public string ReplayTag { get; set; } = MediaLibrary.ReplayTagName;

    /// <summary>The Replay Booth wall's own column count. Zero lays the wall out automatically.</summary>
    public int ReplayBoothColumns { get; set; }

    /// <summary>The booth's own camera order, by library path. Cameras not listed follow in library order.</summary>
    public List<string> ReplayBoothOrder { get; set; } = [];

    /// <summary>Cameras hidden from the booth wall. Multiview has its own, separate choice.</summary>
    public List<string> ReplayBoothHidden { get; set; } = [];

    /// <summary>
    /// Off by default: the Replay Switch fills keep the footage they were given until REFRESH is
    /// pressed. On, the window reads the cameras again by itself, so new footage arrives without a
    /// keypress.
    /// </summary>
    public bool ReplaySwitchAutoUpdate { get; set; }

    /// <summary>Seconds between the Replay Switch's own updates when they are on. Zero is never.</summary>
    public int ReplaySwitchUpdateSeconds { get; set; } = 5;

    /// <summary>
    /// When on, a player stat edit publishes to the graphic at once. Off (the shipped default) keeps
    /// the edit staged until Update Output, so a number is never changed in front of the audience by
    /// a stray keystroke.
    /// </summary>
    public bool RosterStatsLive { get; set; }

    /// <summary>
    /// The show's master level, 0–1. Every speaker bus and every clip passes through it, so one
    /// slider takes the whole room down without touching each bus, and the buses keep their own
    /// balance underneath it.
    /// </summary>
    public double MediaMasterVolume { get; set; } = 1;

    /// <summary>
    /// Draw a sound bar beside a camera tile whose camera names a microphone. On by default:
    /// the operator asked for levels on the wall, and the toggle only lived inside the wall's
    /// edit menu, so a wall saved before the feature existed never showed one.
    /// </summary>
    public bool MultiviewCameraSoundBars { get; set; } = true;

    /// <summary>
    /// True once the operator has used the multiview sound-bar toggle. Files written before the
    /// toggle existed carry <c>false</c> for the bars themselves, so this tells a deliberate
    /// "off" apart from "never asked" and lets an old show take the new default once.
    /// </summary>
    public bool MultiviewSoundBarsChosen { get; set; }

    /// <summary>
    /// Off by default: a quick button only stages its layout. When this is on, the same press also
    /// sends it to air, which is faster but updates output without a second confirmation.
    /// </summary>
    public bool QuickLayoutsPublish { get; set; }

    /// <summary>
    /// Off by default: a quick-media press stages its item and Update Output puts it on air, the
    /// same way the quick layout buttons stage a layout. On, the press bypasses Update Output.
    /// </summary>
    public bool QuickMediaPublish { get; set; }

    /// <summary>
    /// On by default: resizing the canvas in Display Studio scales every item with it. Off changes
    /// only the canvas size and leaves every item where it is.
    /// </summary>
    public bool LayoutResizeItems { get; set; } = true;

    /// <summary>Controller input and its connection details.</summary>
    public HardwareSettings Hardware { get; set; } = new();

    /// <summary>The built-in horn selected on the console, or Custom. The buzzer ships as the default.</summary>
    public string HornSound { get; set; } = nameof(Desktop.HornSound.Buzzer);

    /// <summary>Audio file used when <see cref="HornSound"/> is Custom.</summary>
    public string HornCustomPath { get; set; } = "";

    /// <summary>Off by default: sound the selected horn when the game clock expires.</summary>
    public bool HornOnGameClockZero { get; set; }

    /// <summary>Off by default: sound the selected horn when the play clock expires.</summary>
    public bool HornOnPlayClockZero { get; set; }

    public List<MediaEntry> Media { get; set; } = [];

    /// <summary>Saved media playlists: an ordered run of clips that can repeat.</summary>
    public List<MediaPlaylist> Playlists { get; set; } = [];

    /// <summary>Folders created before they hold a clip, so an empty folder stays on the shelf.</summary>
    public List<string> MediaFolders { get; set; } = [];

    /// <summary>Older preference files stored plain paths; they are migrated into <see cref="Media"/> on load.</summary>
    public List<string> MediaFiles { get; set; } = [];

    public UserPreferences Clone() => new()
    {
        Schema = Schema,
        Theme = Theme,
        ShowHeadingHints = ShowHeadingHints,
        AccentColor = AccentColor,
        AccentColor2 = AccentColor2,
        RemoteEnabled = RemoteEnabled,
        RemotePort = RemotePort,
        RemotePassword = RemotePassword,
        OperatorLockPasswordHash = OperatorLockPasswordHash,
        UpdateFeedUrl = UpdateFeedUrl,
        CheckForUpdates = CheckForUpdates,
        ValueSwitchDelay = ValueSwitchDelay,
        AutosaveMinutes = AutosaveMinutes,
        AutoUpdateRecord = AutoUpdateRecord,
        TieRule = TieRule,
        TieAllowPeriod = TieAllowPeriod,
        CameraFillATag = CameraFillATag,
        CameraFillBTag = CameraFillBTag,
        CameraFillCTag = CameraFillCTag,
        CameraFillDTag = CameraFillDTag,
        CameraFillETag = CameraFillETag,
        CameraFillFTag = CameraFillFTag,
        CameraFillGTag = CameraFillGTag,
        CameraFillHTag = CameraFillHTag,
        LeagueCloudEnabled = LeagueCloudEnabled,
        LeagueCloudUploadUrl = LeagueCloudUploadUrl,
        LeagueCloudFeedUrl = LeagueCloudFeedUrl,
        LeagueCloudLeagueId = LeagueCloudLeagueId,
        LeagueCloudApiKey = LeagueCloudApiKey,
        LeagueCloudPollSeconds = LeagueCloudPollSeconds,
        NextDownPreview = NextDownPreview,
        NewSeriesLive = NewSeriesLive,
        AnnotationWidth = AnnotationWidth,
        AnnotationFadeSeconds = AnnotationFadeSeconds,
        AnnotationShadowEnabled = AnnotationShadowEnabled,
        AnnotationShadowColor = AnnotationShadowColor,
        AnnotationShadowSize = AnnotationShadowSize,
        LastSport = LastSport,
        QuickLayouts = QuickLayouts.Select(binding => new QuickLayoutBinding { Label = binding.Label, DisplayId = binding.DisplayId, LayoutId = binding.LayoutId }).ToList(),
        QuickMedia = QuickMedia.Select(binding => new QuickMediaBinding { Label = binding.Label, Path = binding.Path }).ToList(),
        QuickLayoutsPublish = QuickLayoutsPublish,
        QuickMediaPublish = QuickMediaPublish,
        LayoutResizeItems = LayoutResizeItems,
        MultiviewShowLabels = MultiviewShowLabels,
        MultiviewLabelFont = MultiviewLabelFont,
        MultiviewLabelSize = MultiviewLabelSize,
        MultiviewLabelPosition = MultiviewLabelPosition,
        MultiviewColumns = MultiviewColumns,
        MultiviewBorderThickness = MultiviewBorderThickness,
        MultiviewBorderColor = MultiviewBorderColor,
        MultiviewBorderImagePath = MultiviewBorderImagePath,
        MultiviewTiles = (MultiviewTiles ?? []).Where(tile => tile is not null).Select(tile => tile.Copy()).ToList(),
        CameraRoutes = CameraRoutes.Select(route => route.Copy()).ToList(),
        ProgrammeRoute = ProgrammeRoute.Copy(),
        CameraSlots = [.. CameraSlots],
        CameraWallHidden = [.. (CameraWallHidden ?? [])],
        MediaTags = new Dictionary<string, string>(MediaTags ?? new(), StringComparer.OrdinalIgnoreCase),
        FfmpegPath = FfmpegPath,
        ReplayBoothShowLabels = ReplayBoothShowLabels,
        ReplaySeconds = ReplaySeconds,
        ReplaySpeed = ReplaySpeed,
        ReplaySwitchVideo = ReplaySwitchVideo,
        ReplaySwitchVideoCutSeconds = ReplaySwitchVideoCutSeconds,
        ReplaySwitchTransition = ReplaySwitchTransition,
        ReplaySwitchTransitionSeconds = ReplaySwitchTransitionSeconds,
        ReplayTag = ReplayTag,
        ReplayBoothColumns = ReplayBoothColumns,
        ReplayBoothOrder = [.. ReplayBoothOrder],
        ReplayBoothHidden = [.. ReplayBoothHidden],
        ReplaySwitchAutoUpdate = ReplaySwitchAutoUpdate,
        ReplaySwitchUpdateSeconds = ReplaySwitchUpdateSeconds,
        RosterStatsLive = RosterStatsLive,
        MediaMasterVolume = MediaMasterVolume,
        MultiviewCameraSoundBars = MultiviewCameraSoundBars,
        MultiviewSoundBarsChosen = MultiviewSoundBarsChosen,
        Hardware = Hardware.Clone(),
        HornSound = HornSound,
        HornCustomPath = HornCustomPath,
        HornOnGameClockZero = HornOnGameClockZero,
        HornOnPlayClockZero = HornOnPlayClockZero,
        Media = [.. Media],
        Playlists = Playlists.Select(p => new MediaPlaylist { Name = p.Name, Loop = p.Loop, Paths = p.Paths.ToList() }).ToList(),
        MediaFolders = [.. MediaFolders],
        MediaFiles = [.. MediaFiles]
    };
}

/// <summary>Hashes and checks the operator lock without ever storing the password in clear text.</summary>
public static class OperatorLock
{
    public static string Hash(string? password) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(password ?? string.Empty)));

    public static bool Matches(string? password, string? hash) =>
        !string.IsNullOrWhiteSpace(hash)
        && CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(Hash(password)),
            Encoding.ASCII.GetBytes(hash.Trim()));
}

/// <summary>One of the four quick-layout buttons: a name the operator sees, and where it points.</summary>
/// <summary>One quick-media button: a library path and the label the operator sees.</summary>
public sealed class QuickMediaBinding
{
    public string Label { get; set; } = "";
    public string Path { get; set; } = "";

    public bool IsSet => !string.IsNullOrWhiteSpace(Path);
}

public sealed class QuickLayoutBinding
{
    public string Label { get; set; } = "";
    public string DisplayId { get; set; } = "";
    public string LayoutId { get; set; } = "";

    public bool IsSet => !string.IsNullOrWhiteSpace(DisplayId) && !string.IsNullOrWhiteSpace(LayoutId);
}

public static class PreferencesStore
{
    static string? _overridePath;
    static bool? _rosterStatsLive;

    /// <summary>Test hook: aim storage at a throwaway file so a suite can never rewrite the operator's real preferences.</summary>
    public static void UsePath(string? path)
    {
        _overridePath = path;
        _rosterStatsLive = null;
    }

    /// <summary>
    /// The stats desk's Live switch. It is saved with the preferences, but while the app runs the
    /// desk is the authority: a window that writes back an older copy of the file (media, hardware
    /// or a new game) must not silently switch automatic stat updates off again.
    /// </summary>
    public static bool RosterStatsLive
    {
        get => _rosterStatsLive ??= Load().RosterStatsLive;
        set => _rosterStatsLive = value;
    }

    static string FilePath => _overridePath ?? AppPaths.Combine("preferences.json");

    public static UserPreferences Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new();
            var loaded = JsonSerializer.Deserialize<UserPreferences>(File.ReadAllText(FilePath)) ?? new();
            Migrate(loaded);
            ApplyPreferences(loaded);
            // The live switch outranks a stale file value once the desk has set it this session.
            _rosterStatsLive ??= loaded.RosterStatsLive;
            return loaded;
        }
        catch { return new(); }
    }

    static void Migrate(UserPreferences preferences)
    {
        preferences.Media ??= [];
        preferences.Playlists ??= [];
        preferences.MediaFolders ??= [];
        preferences.MediaFiles ??= [];
        preferences.QuickLayouts ??= [];
        preferences.QuickMedia ??= [];
        preferences.Hardware ??= new HardwareSettings();
        if (string.IsNullOrWhiteSpace(preferences.HornSound)) preferences.HornSound = nameof(Desktop.HornSound.Buzzer);
        if (preferences.Media.Count == 0 && preferences.MediaFiles.Count > 0)
            preferences.Media = preferences.MediaFiles.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => new MediaEntry(p)).ToList();
        preferences.MediaFiles.Clear();

        // Files written before the schema existed carried the old light default, and schema 1 files
        // pinned the old dark default. Take the shipped defaults once — follow Windows, no heading
        // tips — then leave later choices alone.
        if (preferences.Schema < 2)
        {
            preferences.Theme = "System";
            preferences.ShowHeadingHints = false;
            preferences.Schema = 2;
            try { Save(preferences); } catch { }
        }
        // a1.6 ships the buzzer as the console's horn. A file still carrying the old air-horn
        // default takes the new one once; a deliberate Siren or Custom choice is left alone.
        if (preferences.Schema < 3)
        {
            if (string.Equals(preferences.HornSound, nameof(Desktop.HornSound.AirHorn), StringComparison.OrdinalIgnoreCase))
                preferences.HornSound = nameof(Desktop.HornSound.Buzzer);
            preferences.Schema = 3;
            try { Save(preferences); } catch { }
        }
        // Camera sound bars used to default off, and their only toggle lives inside the wall's edit
        // menu, so a saved wall never showed one. A file that never recorded a deliberate choice
        // takes the new default once; turning the toggle off afterwards is remembered.
        if (!preferences.MultiviewSoundBarsChosen) preferences.MultiviewCameraSoundBars = true;
        preferences.ReplayBoothOrder ??= [];
        preferences.ReplayBoothHidden ??= [];
        preferences.CameraRoutes ??= [];
        foreach (var route in preferences.CameraRoutes) route?.Normalize();
        preferences.CameraRoutes = preferences.CameraRoutes
            .Where(route => route is not null && route.CameraIndex >= 0)
            .GroupBy(route => route.CameraIndex).Select(group => group.Last()).ToList();
        preferences.ProgrammeRoute ??= new ProgrammeRoute();
        preferences.ProgrammeRoute.Normalize();
        preferences.CameraSlots ??= [];
        while (preferences.CameraSlots.Count < 8) preferences.CameraSlots.Add(string.Empty);
        preferences.CameraWallHidden = (preferences.CameraWallHidden ?? [])
            .Where(entry => !string.IsNullOrWhiteSpace(entry))
            .Select(entry => entry.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        for (var fill = 0; fill < 8; fill++)
            preferences.SetCameraFillTag(fill, preferences.GetCameraFillTag(fill));
        // A tag map points library paths at an output tag. Hand-edited duplicates or blanks are
        // normalised here so the pickers always open on a valid row.
        preferences.MediaTags ??= [];
        preferences.MediaTags = preferences.MediaTags
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
            .GroupBy(pair => pair.Key.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => MediaLibrary.NormalizeTag(group.Last().Value),
                StringComparer.OrdinalIgnoreCase);
        preferences.FfmpegPath ??= string.Empty;
        preferences.ReplayBoothColumns = Math.Clamp(preferences.ReplayBoothColumns, 0, 6);
        // The Replay Switch updates itself only when asked, and never faster than one second or
        // slower than a minute: a hand-edited file must not freeze the window or hammer the disk.
        if (preferences.ReplaySwitchUpdateSeconds <= 0) preferences.ReplaySwitchUpdateSeconds = 5;
        preferences.ReplaySwitchUpdateSeconds = Math.Clamp(preferences.ReplaySwitchUpdateSeconds, 1, 60);
        // Only the wall sizes the UI offers are legal: automatic, quarter screen, or a quarter of
        // a quarter. A hand-edited file cannot ask for a grid the window cannot draw.
        preferences.MultiviewColumns = preferences.MultiviewColumns is 2 or 4 ? preferences.MultiviewColumns : 0;
        preferences.MultiviewLabelFont ??= "";
        preferences.MultiviewLabelSize = MultiviewWindow.NormalizeLabelSize(preferences.MultiviewLabelSize);
        preferences.MultiviewLabelPosition = MultiviewWindow.NormalizeLabelPosition(preferences.MultiviewLabelPosition);
        preferences.MultiviewBorderThickness = MultiviewWindow.NormalizeBorderThickness(preferences.MultiviewBorderThickness);
        preferences.MultiviewBorderColor = MultiviewWindow.NormalizeBorderColor(preferences.MultiviewBorderColor);
        preferences.MultiviewBorderImagePath = MultiviewWindow.NormalizeBorderImagePath(preferences.MultiviewBorderImagePath);
        preferences.MultiviewTiles = (preferences.MultiviewTiles ?? [])
            .Where(tile => tile is not null)
            .Select(tile =>
            {
                var copy = tile.Copy();
                copy.FillColor = MultiviewWindow.NormalizeFillColor(copy.FillColor);
                copy.FillImage = MultiviewWindow.NormalizeFillImage(copy.FillImage);
                return copy;
            })
            .ToList();
        // A malformed speed must not make the replay run at zero or a thousand times real time.
        if (!double.IsFinite(preferences.ReplaySpeed) || preferences.ReplaySpeed <= 0) preferences.ReplaySpeed = 1;
        preferences.ReplaySpeed = Math.Clamp(preferences.ReplaySpeed, 0.1, 2.0);
        // An empty switch video is the off switch; a malformed cut beat must not cover the replay
        // for ever, so it is clamped to the same range the booth offers.
        preferences.ReplaySwitchVideo ??= string.Empty;
        if (!double.IsFinite(preferences.ReplaySwitchVideoCutSeconds))
            preferences.ReplaySwitchVideoCutSeconds = 0;
        preferences.ReplaySwitchVideoCutSeconds = Math.Clamp(preferences.ReplaySwitchVideoCutSeconds, 0, 30);
        // "Camera" is the follow-the-camera default; anything else must be a real preset, so a
        // malformed file cannot leave replays unable to draw a switch.
        preferences.ReplaySwitchTransition = (preferences.ReplaySwitchTransition ?? "").Trim().ToLowerInvariant() switch
        {
            "cut" => "Cut",
            "fade" => "Fade",
            "slide" => "Slide",
            "zoom" => "Zoom",
            _ => "Camera"
        };
        if (!double.IsFinite(preferences.ReplaySwitchTransitionSeconds))
            preferences.ReplaySwitchTransitionSeconds = 0.45;
        preferences.ReplaySwitchTransitionSeconds = Math.Clamp(preferences.ReplaySwitchTransitionSeconds, 0, 5);
        // A blank replay tag would route replays nowhere; the shipped name is REPLAY.
        preferences.ReplayTag = string.IsNullOrWhiteSpace(preferences.ReplayTag)
            ? MediaLibrary.ReplayTagName
            : preferences.ReplayTag.Trim();
        // A negative interval is not a setting; the shipped default is five minutes. Zero is a real
        // choice and means never autosave.
        if (preferences.AutosaveMinutes < 0) preferences.AutosaveMinutes = 5;
        // Annotation settings are real choices, but a malformed or out-of-range file must not make
        // the toolbar unusable. Zero fade is Permanent and is preserved.
        if (!double.IsFinite(preferences.AnnotationWidth)) preferences.AnnotationWidth = 3;
        preferences.AnnotationWidth = Math.Clamp(preferences.AnnotationWidth, 1, 24);
        if (!double.IsFinite(preferences.AnnotationFadeSeconds) || preferences.AnnotationFadeSeconds < 0)
            preferences.AnnotationFadeSeconds = 1;
        preferences.AnnotationFadeSeconds = Math.Clamp(preferences.AnnotationFadeSeconds, 0, 10);
        if (preferences.AnnotationFadeSeconds is > 0 and < 0.5) preferences.AnnotationFadeSeconds = 0.5;
        preferences.AnnotationShadowColor = PenShadowSettings.NormalizeColor(preferences.AnnotationShadowColor);
        if (!double.IsFinite(preferences.AnnotationShadowSize)) preferences.AnnotationShadowSize = 2.5;
        preferences.AnnotationShadowSize = Math.Clamp(preferences.AnnotationShadowSize, 0, 10);
        if (preferences.Theme is not ("System" or "Dark" or "Light")) preferences.Theme = "System";
        if (preferences.TieRule is not ("PlayUntilWinner" or "AllowTie")) preferences.TieRule = "PlayUntilWinner";
        preferences.TieAllowPeriod = Math.Clamp(preferences.TieAllowPeriod, 1, 99);
        preferences.LeagueCloudUploadUrl = (preferences.LeagueCloudUploadUrl ?? "").Trim();
        preferences.LeagueCloudFeedUrl = (preferences.LeagueCloudFeedUrl ?? "").Trim();
        preferences.LeagueCloudLeagueId = (preferences.LeagueCloudLeagueId ?? "").Trim();
        if (preferences.LeagueCloudLeagueId.Length == 0) preferences.LeagueCloudLeagueId = "default";
        preferences.LeagueCloudApiKey = (preferences.LeagueCloudApiKey ?? "").Trim();
        preferences.LeagueCloudPollSeconds = Math.Clamp(preferences.LeagueCloudPollSeconds, 5, 300);
    }

    /// <summary>Pushes the saved non-visual preferences into the engine.</summary>
    public static void ApplyPreferences(UserPreferences preferences)
    {
        GameEngine.AutoUpdateRecordEnabled = preferences.AutoUpdateRecord;
        GameEngine.TieAllowedAtPeriod = string.Equals(preferences.TieRule, "AllowTie", StringComparison.OrdinalIgnoreCase)
            ? Math.Clamp(preferences.TieAllowPeriod, 1, 99)
            : 0;
    }

    public static void Save(UserPreferences preferences)
    {
        // A save carries the desk's current Live choice, whatever copy of the file the caller had.
        if (_rosterStatsLive is bool live) preferences.RosterStatsLive = live;
        ApplyPreferences(preferences);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(preferences, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, FilePath, true);
    }
}

/// <summary>
/// Applies operator chrome colors (panels, inputs, buttons) for the selected theme.
/// Graphics that carry their own designed colors — the scorebug canvas and audience output —
/// are deliberately skipped so a theme switch never recolors on-air artwork.
/// </summary>
public static class ThemeManager
{
    // The last accent pair a window applied, kept so a preference read that fails mid-session does
    // not repaint every accent control in the stock green.
    static (Color Accent, Color Secondary)? _lastAccent;
    public static readonly DependencyProperty SkipThemeProperty =
        DependencyProperty.RegisterAttached("SkipTheme", typeof(bool), typeof(ThemeManager), new PropertyMetadata(false));

    public static void SetSkipTheme(DependencyObject element, bool value) => element.SetValue(SkipThemeProperty, value);
    public static bool GetSkipTheme(DependencyObject element) => (bool)element.GetValue(SkipThemeProperty);

    // A value box that sits straight on a card keeps its transparent background, but still takes
    // the theme's text color and border like every other field.
    public static readonly DependencyProperty KeepBackgroundProperty =
        DependencyProperty.RegisterAttached("KeepBackground", typeof(bool), typeof(ThemeManager), new PropertyMetadata(false));

    public static void SetKeepBackground(DependencyObject element, bool value) => element.SetValue(KeepBackgroundProperty, value);
    public static bool GetKeepBackground(DependencyObject element) => (bool)element.GetValue(KeepBackgroundProperty);

    public static Color PanelColor(string theme) => Resolve(theme) == "Light" ? Color.FromRgb(255, 255, 255) : Color.FromRgb(23, 28, 37);

    /// <summary>The same chrome colors Apply paints, for custom-drawn bars that resolve their own palette.</summary>
    public static (Color Panel, Color Surface, Color Text, Color Muted, Color Border) ChromeColors(string theme)
    {
        var light = Resolve(theme) == "Light";
        return light
            ? (Color.FromRgb(255, 255, 255), Color.FromRgb(229, 234, 240), Color.FromRgb(24, 32, 43),
                Color.FromRgb(88, 101, 118), Color.FromRgb(185, 195, 206))
            : (Color.FromRgb(8, 8, 8), Color.FromRgb(20, 20, 20), Color.FromRgb(244, 247, 251),
                Color.FromRgb(176, 176, 176), Color.FromRgb(56, 56, 56));
    }

    /// <summary>
    /// Turns the stored choice into the theme to paint with. "System" reads Windows' app theme
    /// (Settings → Personalisation → Colors), so the operator surface can follow the desktop.
    /// </summary>
    public static string Resolve(string? theme)
    {
        if (string.Equals(theme, "Light", StringComparison.OrdinalIgnoreCase)) return "Light";
        if (!string.Equals(theme, "System", StringComparison.OrdinalIgnoreCase)) return "Dark";
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light != 0 ? "Light" : "Dark";
        }
        catch { return "Dark"; }
    }

    public static void Apply(Window window, string theme)
    {
        var light = Resolve(theme) == "Light";
        var background = light ? "#FFF3F5F8" : "#FF000000";
        var panel = light ? "#FFFFFFFF" : "#FF080808";
        var surface = light ? "#FFE5EAF0" : "#FF141414";
        var foreground = light ? "#FF18202B" : "#FFF4F7FB";
        var muted = light ? "#FF586576" : "#FFB0B0B0";
        var input = light ? "#FFFFFFFF" : "#FF050505";
        var border = light ? "#FFB9C3CE" : "#FF383838";

        window.Background = Brush(background);
        window.Foreground = Brush(foreground);
        // The shared control styles read these. Setting them on the window means a button built
        // later — a stepper, a rebuilt sport row, a dialog's extra action — still matches the theme
        // instead of falling back to the startup shades.
        window.Resources["OperatorPanelBrush"] = Brush(panel);
        window.Resources["OperatorSurfaceBrush"] = Brush(surface);
        window.Resources["OperatorInputBrush"] = Brush(input);
        window.Resources["OperatorTextBrush"] = Brush(foreground);
        window.Resources["OperatorBorderBrush"] = Brush(border);
        // Popup rows are templated, so their hover/selection shades need to follow the theme
        // too. The dark-only literals made a light-theme dropdown show dark rows.
        window.Resources["OperatorComboHoverBrush"] = Brush(light ? "#FFE2E8F0" : "#FF2B3949");
        window.Resources["OperatorComboSelectedBrush"] = Brush(light ? "#FFD9E2EC" : "#FF1E2A36");

        // The operator's own accent pair: the outline color and the filled-action color. A failed
        // read keeps the last accent that worked rather than falling back to the stock green, which
        // made a saved accent look like it had reset itself while the app was busy.
        UserPreferences? preferences = null;
        try { preferences = PreferencesStore.Load(); } catch { }
        var accent = preferences is not null
            ? UiPalette.Accent(preferences)
            : _lastAccent?.Accent ?? UiPalette.Accent(new UserPreferences());
        var secondary = preferences is not null
            ? UiPalette.Secondary(preferences)
            : _lastAccent?.Secondary ?? UiPalette.Secondary(new UserPreferences());
        _lastAccent = (accent, secondary);
        window.Resources["Accent"] = UiPalette.Frozen(accent);
        window.Resources["AccentFillBrush"] = UiPalette.Frozen(UiPalette.Soft(accent));
        window.Resources["AccentActionBrush"] = UiPalette.Frozen(secondary);

        void ApplyTheme()
        {
            SetDescendants(window.Content as DependencyObject, panel, surface, foreground, input, border);
            ApplyAccent(window, accent, secondary);
        }
        window.Loaded += (_, _) => ApplyTheme();
        if (window.IsLoaded) window.Dispatcher.BeginInvoke(ApplyTheme);
        // A control built after the window loaded starts with the shipped green: the studio rebuilds
        // its panels when an element is moved, a property row is opened, a list is refilled. Painting
        // each newcomer as it loads keeps the operator's accent on what they are actually looking at
        // instead of letting those rebuilt pieces snap back to the default color.
        window.AddHandler(FrameworkElement.LoadedEvent, new RoutedEventHandler((_, args) =>
        {
            if (args.OriginalSource is DependencyObject element) PaintAccent(element, accent, secondary);
        }), handledEventsToo: true);
    }

    /// <summary>
    /// Paints an element tree that is hosted outside its own window, such as the Conditionals
    /// editor embedded in the main workspace. A Window's Loaded event never fires there, so the
    /// normal theme pass has to be run directly against the detached content.
    /// </summary>
    public static void ApplyTo(FrameworkElement root, string theme)
    {
        var light = Resolve(theme) == "Light";
        var panel = light ? "#FFFFFFFF" : "#FF080808";
        var surface = light ? "#FFE5EAF0" : "#FF141414";
        var foreground = light ? "#FF18202B" : "#FFF4F7FB";
        var input = light ? "#FFFFFFFF" : "#FF050505";
        var border = light ? "#FFB9C3CE" : "#FF383838";

        root.Resources["OperatorPanelBrush"] = Brush(panel);
        root.Resources["OperatorSurfaceBrush"] = Brush(surface);
        root.Resources["OperatorInputBrush"] = Brush(input);
        root.Resources["OperatorTextBrush"] = Brush(foreground);
        root.Resources["OperatorBorderBrush"] = Brush(border);
        root.Resources["OperatorComboHoverBrush"] = Brush(light ? "#FFE2E8F0" : "#FF2B3949");
        root.Resources["OperatorComboSelectedBrush"] = Brush(light ? "#FFD9E2EC" : "#FF1E2A36");

        UserPreferences? preferences = null;
        try { preferences = PreferencesStore.Load(); } catch { }
        var accent = preferences is not null
            ? UiPalette.Accent(preferences)
            : _lastAccent?.Accent ?? UiPalette.Accent(new UserPreferences());
        var secondary = preferences is not null
            ? UiPalette.Secondary(preferences)
            : _lastAccent?.Secondary ?? UiPalette.Secondary(new UserPreferences());
        _lastAccent = (accent, secondary);
        root.Resources["Accent"] = UiPalette.Frozen(accent);
        root.Resources["AccentFillBrush"] = UiPalette.Frozen(UiPalette.Soft(accent));
        root.Resources["AccentActionBrush"] = UiPalette.Frozen(secondary);

        SetDescendants(root, panel, surface, foreground, input, border);
        ApplyAccent(root, accent, secondary);
    }

    static Brush Brush(string color) => (Brush)new BrushConverter().ConvertFromString(color)!;

    static void SetDescendants(DependencyObject? root, string panel, string surface, string foreground, string input, string border)
    {
        if (root is null) return;
        // Never repaint designed artwork: scorebug views and the studio canvas keep their own colors.
        if (root is ScorebugCanvasView) return;
        if (root is FrameworkElement { Name: "DesignCanvas" }) return;
        if (GetSkipTheme(root)) return;

        if (root is Border borderElement && borderElement.Background is SolidColorBrush) borderElement.Background = Brush(panel);
        if (root is Panel panelElement && panelElement.Background is SolidColorBrush) panelElement.Background = Brush(panel);
        if (root is TextBlock text && (text.Foreground is not SolidColorBrush solid || !PreserveTextColor(solid)))
            text.Foreground = Brush(foreground);
        if (root is ComboBoxItem comboItem)
        {
            comboItem.Foreground = Brush(foreground);
            comboItem.Background = Brush(surface);
        }
        if (root is Control control)
        {
            control.Foreground = Brush(foreground);
            switch (control)
            {
                case TextBox:
                    if (!GetKeepBackground(control)) control.Background = Brush(input);
                    control.BorderBrush = Brush(border);
                    break;
                case Button: control.Background = Brush(surface); control.BorderBrush = Brush(border); break;
                case ListBox: control.Background = Brush(input); control.BorderBrush = Brush(border); break;
                case ComboBox:
                    control.Background = Brush(input);
                    control.BorderBrush = Brush(border);
                    // Leave ItemContainerStyle alone. The application's ComboBox style already owns
                    // the dark popup and item template; replacing it here discarded that template and
                    // is what made the motion makers' drop-downs fall back to the white system list.
                    break;
                case ToggleButton: control.Background = Brush(surface); control.BorderBrush = Brush(border); break;
            }
        }
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            SetDescendants(VisualTreeHelper.GetChild(root, i), panel, surface, foreground, input, border);
    }

    static bool PreserveTextColor(SolidColorBrush brush) =>
        brush.Color == Color.FromRgb(56, 215, 163) || brush.Color == Color.FromRgb(255, 209, 102) || brush.Color == Color.FromRgb(255, 107, 107);

    /// <summary>
    /// Repaints the accent shades after the theme pass. Every operator window is built with the
    /// shipped green, so a chosen color is applied by swapping those exact shades — outlines and
    /// active-tab borders to the accent, filled actions to the secondary. Designed artwork (the
    /// scorebug canvas, the studio artboard) is never touched.
    /// </summary>
    static void ApplyAccent(DependencyObject? root, Color accent, Color secondary)
    {
        if (root is null) return;
        if (root is ScorebugCanvasView) return;
        if (root is FrameworkElement { Name: "DesignCanvas" }) return;
        PaintAccent(root, accent, secondary);
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            ApplyAccent(VisualTreeHelper.GetChild(root, i), accent, secondary);
    }

    /// <summary>Paints one element (not its children) with the operator's accent, for a newcomer.</summary>
    static void PaintAccent(DependencyObject root, Color accent, Color secondary)
    {
        if (root is ScorebugCanvasView) return;
        if (root is FrameworkElement { Name: "DesignCanvas" }) return;

        Color? Map(Color color)
        {
            if (color.R == 56 && color.G == 215 && color.B == 163) return accent;
            if (color.R == 18 && color.G == 60 && color.B == 51) return UiPalette.Soft(accent);
            if (color.R == 13 && color.G == 42 && color.B == 34) return UiPalette.Soft(accent);
            if (color.R == 11 && color.G == 107 && color.B == 80) return secondary;
            if (color.R == 20 && color.G == 166 && color.B == 124) return UiPalette.Lift(secondary);
            return null;
        }

        switch (root)
        {
            case Border border when border.Background is SolidColorBrush background && Map(background.Color) is Color bordered:
                border.Background = UiPalette.Frozen(bordered);
                break;
            case Panel panelElement when panelElement.Background is SolidColorBrush panelBackground && Map(panelBackground.Color) is Color filled:
                panelElement.Background = UiPalette.Frozen(filled);
                break;
            case System.Windows.Shapes.Shape shape when shape.Fill is SolidColorBrush fill && Map(fill.Color) is Color shapeColor:
                shape.Fill = UiPalette.Frozen(shapeColor);
                break;
            case TextBlock text when text.Foreground is SolidColorBrush textColor && Map(textColor.Color) is Color mappedText:
                text.Foreground = UiPalette.Frozen(mappedText);
                break;
        }
        if (root is Control control)
        {
            if (control.Background is SolidColorBrush controlBackground && Map(controlBackground.Color) is Color controlFill)
                control.Background = UiPalette.Frozen(controlFill);
            if (control.BorderBrush is SolidColorBrush controlBorder && Map(controlBorder.Color) is Color controlEdge)
                control.BorderBrush = UiPalette.Frozen(controlEdge);
        }
    }
}

/// <summary>
/// The broadcast pen shadow shared by every pen surface: the Telestrator Window, the review
/// desks, saved clip overlays and burn-in export. Loaded from preferences once, then updated in
/// place so a change reaches every open window and the next redraw at once.
/// </summary>
public static class PenShadowSettings
{
    static readonly object Gate = new();
    static bool _loaded;
    static bool _enabled = true;
    static Color _color = Colors.Black;
    static double _size = 2.5;

    /// <summary>Raised after a shadow setting changes. Subscribers redraw their pen surface.</summary>
    public static event Action? Changed;

    public static bool Enabled
    {
        get { EnsureLoaded(); lock (Gate) return _enabled; }
    }

    public static Color Color
    {
        get { EnsureLoaded(); lock (Gate) return _color; }
    }

    public static double Size
    {
        get { EnsureLoaded(); lock (Gate) return _size; }
    }

    /// <summary>The selected shadow color as a hex string: #RRGGBB, or #AARRGGBB when translucent.</summary>
    public static string Hex
    {
        get
        {
            var color = Color;
            return color.A == 0xFF
                ? $"#{color.R:X2}{color.G:X2}{color.B:X2}"
                : $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";
        }
    }

    /// <summary>Refreshes the live settings from a preferences snapshot.</summary>
    public static void Apply(UserPreferences preferences)
    {
        if (preferences is null) return;
        Update(preferences.AnnotationShadowEnabled, ParseColor(preferences.AnnotationShadowColor),
            preferences.AnnotationShadowSize);
    }

    /// <summary>Sets the shadow immediately and tells every pen surface to repaint.</summary>
    public static void Update(bool enabled, Color color, double size)
    {
        EnsureLoaded();
        var cleanSize = double.IsFinite(size) ? Math.Clamp(size, 0, 10) : 2.5;
        var changed = false;
        lock (Gate)
        {
            if (_enabled != enabled || _color != color || Math.Abs(_size - cleanSize) > 0.0001)
            {
                _enabled = enabled;
                _color = color;
                _size = cleanSize;
                changed = true;
            }
        }
        if (changed) Changed?.Invoke();
    }

    public static Color ParseColor(string? value)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                var text = value.Trim();
                if (text[0] != '#') text = "#" + text;
                if (text.Length is 7 or 9 && ColorConverter.ConvertFromString(text) is Color parsed)
                    return parsed;
            }
        }
        catch { }
        return Colors.Black;
    }

    public static string NormalizeColor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "#000000";
        var text = value.Trim();
        if (text[0] != '#') text = "#" + text;
        if (text.Length is not (7 or 9) || !text[1..].All(Uri.IsHexDigit)) return "#000000";
        var color = ParseColor(text);
        return color.A == 0xFF
            ? $"#{color.R:X2}{color.G:X2}{color.B:X2}"
            : $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";
    }

    static void EnsureLoaded()
    {
        if (_loaded) return;
        lock (Gate)
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                var preferences = PreferencesStore.Load();
                _enabled = preferences.AnnotationShadowEnabled;
                _color = ParseColor(preferences.AnnotationShadowColor);
                _size = double.IsFinite(preferences.AnnotationShadowSize)
                    ? Math.Clamp(preferences.AnnotationShadowSize, 0, 10)
                    : 2.5;
            }
            catch { }
        }
    }

    /// <summary>Clears the cached snapshot so the next read loads preferences again.</summary>
    public static void Reload()
    {
        lock (Gate) _loaded = false;
        EnsureLoaded();
        Changed?.Invoke();
    }
}

/// <summary>
/// The operator's two interface colors, with the shades derived from them that the chrome needs.
/// A color pasted into Preferences is validated here, so a typo can never leave a window grey.
/// </summary>
public static class UiPalette
{
    public static Color Accent(UserPreferences preferences) => Parse(preferences.AccentColor, Color.FromRgb(0x38, 0xD7, 0xA3));
    public static Color Secondary(UserPreferences preferences) => Parse(preferences.AccentColor2, Color.FromRgb(0x0B, 0x6B, 0x50));

    public static Color Parse(string? value, Color fallback)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(value) && value[0] == '#')
            {
                var parsed = (Color)ColorConverter.ConvertFromString(value)!;
                // A fully transparent accent would erase the outline it is meant to draw.
                return parsed.A < 0x40 ? Color.FromArgb(0xFF, parsed.R, parsed.G, parsed.B) : parsed;
            }
        }
        catch { }
        return fallback;
    }

    /// <summary>A deep shade of the accent, for an active tab or a badge behind it.</summary>
    public static Color Soft(Color color) => Mix(color, Color.FromRgb(0, 0, 0), 0.82);

    /// <summary>A brighter edge around a filled action.</summary>
    public static Color Lift(Color color) => Mix(color, Color.FromRgb(255, 255, 255), 0.22);

    public static Color Mix(Color a, Color b, double amount)
    {
        amount = Math.Clamp(amount, 0, 1);
        return Color.FromRgb(
            (byte)Math.Round(a.R * (1 - amount) + b.R * amount),
            (byte)Math.Round(a.G * (1 - amount) + b.G * amount),
            (byte)Math.Round(a.B * (1 - amount) + b.B * amount));
    }

    public static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
