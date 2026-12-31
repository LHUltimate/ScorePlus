using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scoreboard.Core;

/// <summary>How football's down-and-distance line reads. The numeric down and distance are kept,
/// so switching back to yards restores the operator's last values.</summary>
public enum FootballDownMode
{
    Normal,
    Goal,
    Pat,
    TwoPoint,
    None,
    Inches
}

/// <summary>What replaces the game clock on the graphic.</summary>
public enum GameClockMessage
{
    Clock,
    Final,
    EndOfRegulation,
    /// <summary>The clock prints Halftime; an element's all-caps setting prints HALFTIME.</summary>
    Halftime
}

public sealed record SportDefinition(string Id, string Name, string Unit, int Periods, int PeriodSeconds, int[] ScoringOptions, bool HasShotClock = false, bool CountUp = false, int Timeouts = 5)
{
    /// <summary>
    /// The sport's own values — balls, strikes and bases, power play, overs and wickets, sets — with
    /// the starting value a new game uses. Edited in Sport Profiles, copied onto the game when it starts.
    /// </summary>
    public SportControl[] Controls { get; init; } = [];

    public static IReadOnlyList<SportDefinition> BuiltIns { get; } = new[]
    {
        new SportDefinition("football", "American Football", "Quarter", 4, 15 * 60, [1, 2, 3, 6, 7, 8], true, false, 3) { Controls = [.. SportControls.For("football")] },
        new SportDefinition("australian-football", "Australian Football", "Quarter", 4, 20 * 60, [1, 6], false, false, 0) { Controls = [.. SportControls.For("australian-football")] },
        new SportDefinition("baseball", "Baseball", "Inning", 9, 0, [1], false, true, 0) { Controls = [.. SportControls.For("baseball")] },
        new SportDefinition("basketball", "Basketball", "Quarter", 4, 12 * 60, [1, 2, 3], true, false, 5) { Controls = [.. SportControls.For("basketball")] },
        new SportDefinition("cricket", "Cricket", "Innings", 2, 0, [1, 2, 3, 4, 5, 6], false, true, 0) { Controls = [.. SportControls.For("cricket")] },
        new SportDefinition("hockey", "Hockey", "Period", 3, 20 * 60, [1], false, false, 1) { Controls = [.. SportControls.For("hockey")] },
        new SportDefinition("lacrosse", "Lacrosse", "Quarter", 4, 12 * 60, [1], true, false, 3) { Controls = [.. SportControls.For("lacrosse")] },
        new SportDefinition("rugby", "Rugby", "Half", 2, 40 * 60, [2, 3, 5, 7], false, false, 3) { Controls = [.. SportControls.For("rugby")] },
        new SportDefinition("soccer", "Soccer", "Half", 2, 45 * 60, [1], false, true, 0) { Controls = [.. SportControls.For("soccer")] },
        new SportDefinition("tennis", "Tennis", "Set", 3, 0, [1], false, true, 0) { Controls = [.. SportControls.For("tennis")] },
        new SportDefinition("volleyball", "Volleyball", "Set", 5, 0, [1], false, true, 2) { Controls = [.. SportControls.For("volleyball")] },
        new SportDefinition("wrestling", "Wrestling", "Period", 3, 3 * 60, [1, 2, 3], false, false, 0) { Controls = [.. SportControls.For("wrestling")] },
        // The blank starting point: everything editable in Sport Profiles.
        new SportDefinition("generic", "Custom", "Period", 2, 10 * 60, [1, 2, 3], false, false, 3)
    };
}

/// <summary>
/// A single custom value such as Turnovers or Penalties. A value is either a number (the
/// steppers work on it), any free text — "N/A", "3rd", "TBD" — or a clock that runs up or down.
/// A pinned value always sits on the first page of the console's custom-value card.
/// </summary>
public sealed record GameStat(
    string Id,
    string Name,
    int Value = 0,
    string? Text = null,
    bool Pinned = false,
    bool IsClock = false,
    int ClockSeconds = 0,
    int ClockStartSeconds = 0,
    bool ClockCountsUp = false,
    bool ClockRunning = false,
    /// <summary>True keeps a count-down clock running past 0:00 and prints the negative overrun.</summary>
    bool ClockOverrun = false,
    /// <summary>Seconds since midnight this clock counts down to, or -1 for an ordinary clock.</summary>
    int ClockTargetSeconds = -1,
    /// <summary>The next real-world moment this clock counts down to, or null for an ordinary clock.</summary>
    DateTime? ClockTargetAt = null)
{
    /// <summary>What the graphic and the report show: a clock, the typed text, or the number.</summary>
    public string Display => IsClock
        ? (ClockSeconds < 0 || ClockOverrun ? ClockFormat.FormatSigned(ClockSeconds) : ClockFormat.Format(ClockSeconds))
        : !string.IsNullOrWhiteSpace(Text) ? Text : Value.ToString();

    /// <summary>True when this clock counts down to a real-world time instead of a fixed length.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasClockTarget => IsClock && !ClockCountsUp && ClockTargetSeconds is >= 0 and < 86400;

    /// <summary>True when the stat holds a plain number, so +/− may step it.</summary>
    public bool IsNumber => !IsClock && string.IsNullOrWhiteSpace(Text);
}

public static class CommonStats
{
    /// <summary>Suggested value names offered when adding a custom value.</summary>
    public static IReadOnlyList<string> Names { get; } =
    [
        "Field goal attempts", "Field goal yards", "Turnovers", "Penalties", "Penalty yards",
        "Shots", "Shots on goal", "Saves", "Corners", "Rebounds", "Assists", "Steals", "Blocks",
        "Fouls", "Hits", "Errors", "Faceoff wins", "Possessions"
    ];

    /// <summary>
    /// The values a new game starts with. They are ordinary custom values: the operator can change,
    /// remove or add to them, and they are saved with the game like every other value.
    /// </summary>
    public static IReadOnlyList<string> DefaultsFor(string? sportId) => (sportId ?? "").Trim().ToLowerInvariant() switch
    {
        "football" => ["Field goal attempts", "Field goal yards", "Turnovers", "Penalties", "Penalty yards"],
        "australian-football" => ["Inside 50s", "Clearances", "Turnovers"],
        "basketball" => ["Turnovers", "Rebounds", "Assists", "Steals"],
        "baseball" => ["Errors", "Left on base", "Double plays"],
        "cricket" => ["Fours", "Sixes", "Extras"],
        "hockey" => ["Shots", "Power play goals", "Faceoff wins"],
        "lacrosse" => ["Shots", "Saves", "Faceoff wins"],
        "rugby" => ["Tries", "Conversions", "Turnovers"],
        "soccer" => ["Shots", "Shots on goal", "Corners", "Fouls"],
        "tennis" => ["Aces", "Double faults", "Break points"],
        "volleyball" => ["Aces", "Blocks", "Digs"],
        "wrestling" => ["Takedowns", "Escapes", "Near falls"],
        _ => ["Turnovers", "Penalties"]
    };
}

/// <summary>A quick-layout button captured with a saved game: its label and the layout it points at.</summary>
public sealed class SavedQuickLayout
{
    public string Label { get; set; } = "";
    public string DisplayId { get; set; } = "";
    public string LayoutId { get; set; } = "";
}

/// <summary>A quick-media button captured with a saved game: its label and library path.</summary>
public sealed class SavedQuickMedia
{
    public string Label { get; set; } = "";
    public string Path { get; set; } = "";
}

public sealed class GameState
{
    /// <summary>A stable id for cloud feeds, kept when a game is saved and reopened.</summary>
    public string GameId { get; set; } = Guid.NewGuid().ToString("N");
    public string SportId { get; set; } = "basketball";
    /// <summary>A free-form label for this fixture, shown on the live production bar and saved with the game.</summary>
    public string GameName { get; set; } = "";
    public string HomeTeam { get; set; } = "HOME";
    public string AwayTeam { get; set; } = "VISITORS";
    public string HomeAbbreviation { get; set; } = "HOME";
    public string AwayAbbreviation { get; set; } = "AWAY";
    /// <summary>The team's mascot, printed through the {{HOME_MASCOT}} / {{AWAY_MASCOT}} bindings.</summary>
    public string HomeMascot { get; set; } = "";
    public string AwayMascot { get; set; } = "";
    /// <summary>Season record typed in team details, e.g. "8-2" or "12-4-1". Printed by {{HOME_RECORD}}.</summary>
    public string HomeRecord { get; set; } = "";
    public string AwayRecord { get; set; } = "";
    /// <summary>Division record, printed inside parentheses after the overall record: 4-2 (2-2), or (2-2) on its own.</summary>
    public string HomeDivisionRecord { get; set; } = "";
    public string AwayDivisionRecord { get; set; } = "";
    /// <summary>A ranking such as #21, typed in team details.</summary>
    public string HomeRanking { get; set; } = "";
    public string AwayRanking { get; set; } = "";
    /// <summary>When on, ending the game also applies the result to both division records.</summary>
    public bool DivisionGame { get; set; }

    /// <summary>The overall record with the division record in parentheses, when one is set.</summary>
    [JsonIgnore]
    public string HomeRecordDisplay => CombineRecord(HomeRecord, HomeDivisionRecord);
    [JsonIgnore]
    public string AwayRecordDisplay => CombineRecord(AwayRecord, AwayDivisionRecord);

    /// <summary>The record without parentheses: the overall record, or the division record with no overall record yet.</summary>
    [JsonIgnore]
    public string HomeRecordPlain => CombineRecord(HomeRecord, HomeDivisionRecord, parentheses: false);
    [JsonIgnore]
    public string AwayRecordPlain => CombineRecord(AwayRecord, AwayDivisionRecord, parentheses: false);

    static string CombineRecord(string overall, string division, bool parentheses = true)
    {
        overall = (overall ?? "").Trim();
        division = (division ?? "").Trim();
        if (division.Length == 0) return overall;
        if (overall.Length == 0) return parentheses ? $"({division})" : division;
        return parentheses ? $"{overall} ({division})" : overall;
    }
    /// <summary>The quick layout and media buttons in use when the game was saved, so opening it brings them back.</summary>
    public List<SavedQuickLayout> QuickLayouts { get; set; } = [];
    public List<SavedQuickMedia> QuickMedia { get; set; } = [];
    /// <summary>Saved macro buttons, with their ordered steps, so a game reopens with the show's shortcuts.</summary>
    public List<SavedMacro> Macros { get; set; } = [];
    /// <summary>
    /// The show's run of show: ordered cues that run macro buttons. The markers and notes belong to
    /// the game, so a saved show comes back to the same cue and the same armed set.
    /// </summary>
    public List<ShowCue> Cues { get; set; } = [];
    /// <summary>The cue GO would run next. Saved with the game; clamped on load and on every edit.</summary>
    public int CueIndex { get; set; }
    /// <summary>How many macro board pages exist. A blank page is a valid page.</summary>
    public int MacroPages { get; set; } = 1;
    /// <summary>Operator names for the board pages, so a show reads “Pre-game”, not “Page 1”.</summary>
    public List<string> MacroPageNames { get; set; } = [];
    /// <summary>Practice timer segments: a name and a length in seconds, in running order.</summary>
    public List<PracticeSegment> PracticeSegments { get; set; } = [];
    /// <summary>The practice segment the timer is on.</summary>
    public int PracticeIndex { get; set; }
    /// <summary>
    /// The latest league cloud snapshot. It is live data rather than part of the fixture, so it is
    /// deliberately not written into a saved game; the ticker refreshes from the cloud on sync.
    /// </summary>
    [JsonIgnore]
    public List<LeagueGame> LeagueGames { get; set; } = [];
    [JsonIgnore]
    public string LeagueTickerText => LeagueTicker.Format(LeagueGames);
    /// <summary>The league games the rotating ticker includes. Empty means every received game
    /// until the operator makes a choice.</summary>
    public List<string> TickerGameIds { get; set; } = [];
    /// <summary>True once the operator has chosen games, including choosing none of them.</summary>
    public bool TickerGamesChosen { get; set; }
    /// <summary>Headlines that rotate between the chosen games.</summary>
    public List<string> TickerNews { get; set; } = [];
    /// <summary>Rotate one card at a time instead of scrolling the whole league line.</summary>
    public bool TickerAutoRotate { get; set; } = true;
    /// <summary>Show an interrupting card when the local game or a chosen league game scores.</summary>
    public bool TickerScoreAlerts { get; set; } = true;
    /// <summary>How long each game or headline stays on screen.</summary>
    public double TickerDwellSeconds { get; set; } = 7;
    /// <summary>How long the fade between two ticker cards takes.</summary>
    public double TickerTransitionSeconds { get; set; } = 0.4;
    /// <summary>Text printed between two ticker cards. Empty uses the renderer's own gap, which
    /// is the default so a saved show keeps exactly the words it had before.</summary>
    public string TickerSeparator { get; set; } = "";
    /// <summary>"As written", "Upper" or "Lower": the case ticker cards are printed in.</summary>
    public string TickerCase { get; set; } = "As written";
    /// <summary>Show the headlines before the league games in the rotation.</summary>
    public bool TickerNewsFirst { get; set; }
    /// <summary>True when this file carries the quick-button lists, including deliberately empty ones.</summary>
    public bool QuickButtonsSaved { get; set; }
    /// <summary>Team logo imported from the control panel. Graphics draw it, the studio never edits it.</summary>
    public string? HomeLogoPath { get; set; }
    public string? AwayLogoPath { get; set; }
    /// <summary>Team palette. Any color on the scorebug can point at one of these four slots.</summary>
    public string HomePrimaryColor { get; set; } = "#FF38D7A3";
    public string HomeSecondaryColor { get; set; } = "#FF101820";
    public string AwayPrimaryColor { get; set; } = "#FF4EA8FF";
    public string AwaySecondaryColor { get; set; } = "#FF101820";
    public int HomeScore { get; set; }
    public int AwayScore { get; set; }
    /// <summary>
    /// The last scoring button pressed, so an animation can say +3 only for a +3. This is the
    /// actual change after clamping (not the requested amount), and it survives a save.
    /// </summary>
    public int LastScoreAmount { get; set; }
    public bool LastScoreHome { get; set; } = true;
    /// <summary>
    /// Increases once for every scoring action. The graphic watches this instead of the score
    /// itself, so a clock update cannot replay the touchdown celebration and a score correction
    /// does not pretend to be one.
    /// </summary>
    public long LastScoreSequence { get; set; }
    [JsonIgnore]
    public int LastScoreMagnitude => Math.Abs(LastScoreAmount);
    [JsonIgnore]
    public string LastScoreTeam => LastScoreHome ? HomeTeam : AwayTeam;
    [JsonIgnore]
    public string LastScoreAbbreviation => LastScoreHome ? HomeAbbreviation : AwayAbbreviation;
    public int Period { get; set; } = 1;
    public int HomeTimeouts { get; set; } = 5;
    public int AwayTimeouts { get; set; } = 5;
    /// <summary>How many timeouts each team started with, so used ones can still be drawn.</summary>
    public int HomeTimeoutLimit { get; set; } = 5;
    public int AwayTimeoutLimit { get; set; } = 5;
    public int HomeFouls { get; set; }
    public int AwayFouls { get; set; }
    public bool HomePossession { get; set; } = true;
    public int ClockSeconds { get; set; } = 720;

    /// <summary>How far through the current second each running clock is, 0–1. It is what fills the
    /// decimal column; ignored and dropped from a save because it is live timing, not a game value.</summary>
    [JsonIgnore]
    public double ClockFraction { get; set; }
    [JsonIgnore]
    public double PlayClockFraction { get; set; }
    [JsonIgnore]
    public double StoppageFraction { get; set; }

    /// <summary>Soccer's added time, accrued by its own start/stop clock: how long the match runs past 90:00.</summary>
    public int StoppageSeconds { get; set; }
    public bool StoppageRunning { get; set; }
    public int PlayClockSeconds { get; set; } = 40;
    public int TimeoutClockSeconds { get; set; } = 60;
    public int PeriodSeconds { get; set; } = 720;
    public int TotalPeriods { get; set; } = 4;
    public string PeriodLabel { get; set; } = "Quarter";
    public int[] ScoringOptions { get; set; } = [1, 2, 3];
    public int ShotClockSeconds { get; set; } = 30;
    public int Down { get; set; } = 1;

    /// <summary>
    /// Bumped when a control asks the graphic to replay its animation even though nothing it prints
    /// changed. New Series at 1st &amp; 10 used to sit still because the value stayed "1st &amp; 10";
    /// the counter lets the view run the element's crossing again on purpose.
    /// </summary>
    public int AnimationPulse { get; set; }

    /// <summary>Normal, goal-to-go, PAT, two-point attempt, inches, or no down line at all.</summary>
    public FootballDownMode FootballDownMode { get; set; }
    /// <summary>Clock, Final or End of Reg. on the graphic.</summary>
    public GameClockMessage ClockMessage { get; set; }

    /// <summary>The down alone, including the PAT and two-point labels.</summary>
    [JsonIgnore]
    public string DownDisplay => FootballDownMode switch
    {
        FootballDownMode.Pat => "PAT",
        FootballDownMode.TwoPoint => "2 PT ATT",
        FootballDownMode.None => "",
        _ => $"{Down}{Ordinal(Down)}"
    };

    /// <summary>The distance alone; Goal replaces a number after a first down at the goal line.</summary>
    [JsonIgnore]
    public string ToGoDisplay => FootballDownMode switch
    {
        FootballDownMode.Normal => YardsToGo.ToString(),
        FootballDownMode.Inches => "Inches",
        FootballDownMode.Goal => "Goal",
        _ => ""
    };

    /// <summary>The full down-and-distance line, blank when the operator chose none.</summary>
    [JsonIgnore]
    public string DownDistanceDisplay => FootballDownMode switch
    {
        FootballDownMode.Pat => "PAT",
        FootballDownMode.TwoPoint => "2 PT ATT",
        FootballDownMode.None => "",
        FootballDownMode.Goal => $"{DownDisplay} & {ToGoDisplay}",
        FootballDownMode.Inches => $"{DownDisplay} & {ToGoDisplay}",
        _ => DownPending ? $"{DownDisplay} Down" : $"{DownDisplay} & {ToGoDisplay}"
    };

    /// <summary>The words or time the audience clock carries.</summary>
    [JsonIgnore]
    public string GameClockText => ClockMessage switch
    {
        GameClockMessage.Final => GameEngine.FinalClockText(this),
        GameClockMessage.EndOfRegulation => "END OF REG.",
        GameClockMessage.Halftime => "Halftime",
        _ => GameEngine.FormatClock(ClockSeconds, ClockStyle.Padded)
    };

    /// <summary>The play clock as the console prints it: :40, counting down to :00.</summary>
    [JsonIgnore]
    // The console's own reading stays two-digit (:05): only a graphic's element option may drop
    // the pad, so the operator screen does not flicker between :5 and :05.
    public string PlayClockText => GameEngine.FormatPlayClock(PlayClockSeconds, 0, PlayClockFraction,
        colon: true, leadingZero: true);

    /// <summary>The play clock without the colon, as {{PLAY_CLOCK}} prints it without one.</summary>
    [JsonIgnore]
    public string PlayClockPlain => Math.Clamp(PlayClockSeconds, 0, 99).ToString();

    /// <summary>Soccer's added time as the graphic prints it.</summary>
    [JsonIgnore]
    public string StoppageText => GameEngine.FormatClock(StoppageSeconds, ClockStyle.Padded);

    static string Ordinal(int value) => value switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };

    public string QuarterDisplayFormat { get; set; } = "Full";
    public int YardsToGo { get; set; } = 10;
    /// <summary>Ball spot as a yard line, 0–50. Independent of who has possession.</summary>
    public int YardsToGoal { get; set; } = 35;
    /// <summary>Whose half of the field the ball spot sits on. Separate from possession, so the
    /// graphic can read "Home 37" while the visitors have the ball.</summary>
    public bool BallOnHomeSide { get; set; } = true;
    public int HomeYellowCards { get; set; }
    public int AwayYellowCards { get; set; }
    public int HomeRedCards { get; set; }
    public int AwayRedCards { get; set; }
    /// <summary>The console's penalty box: whether a flag is up, what it was for, and which side.</summary>
    public bool PenaltyActive { get; set; }
    public string PenaltyType { get; set; } = "Holding";
    public bool PenaltyHome { get; set; } = true;

    /// <summary>
    /// True between Next down and the moment the new distance is set or published, so the graphic
    /// can read "2nd Down" instead of printing the previous series' distance beside it.
    /// </summary>
    public bool DownPending { get; set; }
    public int Balls { get; set; }
    public int Strikes { get; set; }
    public int Outs { get; set; }
    public int HomeHits { get; set; }
    public int AwayHits { get; set; }
    public int HomeYards { get; set; }
    public int AwayYards { get; set; }
    public int HomeTurnovers { get; set; }
    public int AwayTurnovers { get; set; }
    public int HomeShots { get; set; }
    public int AwayShots { get; set; }
    public int HomeCorners { get; set; }
    public int AwayCorners { get; set; }
    /// <summary>
    /// The sport's own values (bases, power play, overs, sets…). Values that already have a field
    /// above — balls, strikes, fouls, cards — stay in that field, so old saves and templates still read.
    /// </summary>
    public Dictionary<string, int> SportValues { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The controls this game was started with, so an edited profile never rewrites a live game.</summary>
    public List<SportControl> Controls { get; set; } = [];
    public List<GameStat> Stats { get; set; } = [];
    /// <summary>Game stats saved with the game: drives, plays, possession time and scoring/play history.</summary>
    public GameAnalytics Analytics { get; set; } = new();
    /// <summary>The roster each side draws players from, chosen in the Rosters tab.</summary>
    public string? HomeRosterId { get; set; }
    public string? AwayRosterId { get; set; }
    /// <summary>The player currently on the graphic for each side, copied from the roster.</summary>
    public SelectedPlayer? HomePlayer { get; set; }
    public SelectedPlayer? AwayPlayer { get; set; }
    /// <summary>
    /// A player edit waiting for Update Output: the roster already holds the new numbers, but the
    /// audience keeps the reading that is on air until the operator publishes it.
    /// </summary>
    public SelectedPlayer? HomePlayerPending { get; set; }
    public SelectedPlayer? AwayPlayerPending { get; set; }
    /// <summary>
    /// True when the operator deliberately put no player on the graphic for that side. Without
    /// this, reloading a roster would quietly put its first player back up.
    /// </summary>
    public bool HomePlayerCleared { get; set; }
    public bool AwayPlayerCleared { get; set; }
    public bool ClockRunning { get; set; }
    public bool ShotClockRunning { get; set; }
    public bool PlayClockRunning { get; set; }
    public bool TimeoutClockRunning { get; set; }
    public bool ClockCountsUp { get; set; }
    public DateTimeOffset SavedAt { get; set; } = DateTimeOffset.Now;
    /// <summary>True once the operator explicitly ends the game; a new game clears it.</summary>
    public bool GameEnded { get; set; }
    /// <summary>True once this game's result has been added to the team records, so it is never counted twice.</summary>
    public bool RecordSettled { get; set; }
    public List<GameEvent> Events { get; set; } = [];

    /// <summary>The color behind a team palette slot, or null for a fixed color.</summary>
    public string? ColorFor(ScorebugColorSource source) => source switch
    {
        ScorebugColorSource.HomePrimary => Blank(HomePrimaryColor),
        ScorebugColorSource.HomeSecondary => Blank(HomeSecondaryColor),
        ScorebugColorSource.AwayPrimary => Blank(AwayPrimaryColor),
        ScorebugColorSource.AwaySecondary => Blank(AwaySecondaryColor),
        _ => null
    };

    /// <summary>
    /// An unset team color is no color at all: returning the empty string made every resolver
    /// treat it as a real value and paint the element transparent instead of using its own color.
    /// </summary>
    static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    public string? LogoFor(ScorebugLogoSide side) => side switch
    {
        ScorebugLogoSide.Home => HomeLogoPath,
        ScorebugLogoSide.Away => AwayLogoPath,
        _ => null
    };
}

public sealed record GameEvent(DateTimeOffset At, string Type, string Description, int? HomeScore = null, int? AwayScore = null);
public sealed record GameSnapshot(GameState State, string Label, string RosterId = "", string RosterJson = "");

/// <summary>The two shapes a clock can print in: 09:59 (padded) or 9:59 / :59 (compact).</summary>
public enum ClockStyle { Padded, Compact }

public sealed class GameEngine
{
    /// <summary>What a flag can be for. Free text is not offered: a penalty is picked, never typed.</summary>
    public static readonly string[] PenaltyTypes =
    [
        "Offside", "False Start", "Encroachment", "Neutral Zone Infraction", "Delay of Game",
        "Illegal Formation", "Illegal Shift", "Illegal Motion", "Ineligible Receiver Downfield",
        "Illegal Block", "Holding", "Illegal Use of Hands", "Face Mask", "Horse-Collar Tackle",
        "Personal Foul", "Roughing the Passer", "Roughing the Kicker", "Running Into the Kicker",
        "Pass Interference", "Defensive Holding", "Illegal Contact", "Intentional Grounding",
        "Chop Block", "Clipping", "Tripping", "Targeting", "Helmet-to-Helmet",
        "Unnecessary Roughness", "Unsportsmanlike Conduct", "Taunting", "Too Many Men on the Field",
        "Illegal Substitution", "Kick Catch Interference", "Fair Catch Interference", "Leaping", "Other"
    ];

    /// <summary>Flags offered for a sport, from that sport's own rulebook; empty when it has none.</summary>
    public static string[] PenaltyTypesFor(string? sportId) =>
        sportId is not null && PenaltyTypesBySport.TryGetValue(sportId, out var types) ? types : [];

    /// <summary>
    /// Capitalizes each word of a flag name, leaving the rest of the letters alone. It also lifts a
    /// flag saved before the lists were capitalized, so the graphic never prints sentence case.
    /// </summary>
    public static string TitleCasePenalty(string? value)
    {
        var text = (value ?? "").Trim();
        if (text.Length == 0) return "";
        // Small joining words stay lower inside a flag name ("Hit by Pitch", "Back of Stick"), so
        // the list and anything retyped or loaded from an old save come out the same way.
        var small = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "a", "an", "and", "as", "at", "but", "by", "for", "in", "nor", "of", "on", "or", "the", "to", "with" };
        var words = text.Split(' ');
        for (var wordIndex = 0; wordIndex < words.Length; wordIndex++)
        {
            var word = words[wordIndex];
            if (word.Length == 0) continue;
            var parts = word.Split('-');
            for (var partIndex = 0; partIndex < parts.Length; partIndex++)
            {
                var part = parts[partIndex];
                if (part.Length == 0) continue;
                if ((wordIndex > 0 || partIndex > 0) && small.Contains(part)) { parts[partIndex] = part.ToLowerInvariant(); continue; }
                var chars = part.ToCharArray();
                for (var index = 0; index < chars.Length; index++)
                {
                    if (char.IsLetter(chars[index])) { chars[index] = char.ToUpperInvariant(chars[index]); break; }
                    if (char.IsDigit(chars[index])) break;
                }
                parts[partIndex] = new string(chars);
            }
            words[wordIndex] = string.Join('-', parts);
        }
        return string.Join(' ', words);
    }

    static readonly Dictionary<string, string[]> PenaltyTypesBySport = new(StringComparer.OrdinalIgnoreCase)
    {
        ["football"] = PenaltyTypes,
        ["australian-football"] =
        [
            "Holding the Ball", "Throw", "Deliberate Out of Bounds", "Push in the Back", "High Tackle",
            "Rough Conduct", "Interference", "50-Metre Penalty", "Reportable Offence", "Other"
        ],
        ["baseball"] =
        [
            "Balk", "Catcher's Interference", "Batter Interference", "Runner Interference", "Obstruction",
            "Illegal Pitch", "Hit by Pitch", "Unsportsmanlike Conduct", "Ejection", "Other"
        ],
        ["basketball"] =
        [
            "Personal Foul", "Shooting Foul", "Offensive Foul", "Team Foul", "Technical Foul",
            "Flagrant Foul", "Defensive Three Seconds", "Delay of Game", "Unsportsmanlike Conduct", "Other"
        ],
        ["cricket"] =
        [
            "No-Ball", "Wide", "Bye", "Leg Bye", "Dead Ball", "Obstruction", "Hit Wicket",
            "Time Wasting", "Dangerous Play", "Unsportsmanlike Conduct", "Other"
        ],
        ["hockey"] =
        [
            "Green Card", "Yellow Card", "Red Card", "Penalty Corner", "Penalty Stroke", "Obstruction",
            "Stick Tackle", "Back of Stick", "Foot", "Dangerous Play", "Other"
        ],
        ["lacrosse"] =
        [
            "Slash", "Tripping", "Cross-Check", "Illegal Body Check", "Holding", "Push", "Interference",
            "Offside", "Unsportsmanlike Conduct", "Ejection", "Other"
        ],
        ["rugby"] =
        [
            "High Tackle", "Offside", "Not Releasing", "Not Rolling Away", "Scrum Infringement",
            "Lineout Infringement", "Dangerous Play", "Foul Play", "Deliberate Knock-on", "Dissent", "Other"
        ],
        ["soccer"] =
        [
            "Foul", "Offside", "Handball", "Penalty Kick", "Free Kick", "Throw-in", "Corner", "Goal Kick",
            "Yellow Card", "Red Card", "Simulation", "Dissent", "Other"
        ],
        ["tennis"] =
        [
            "Code Violation", "Warning", "Point Penalty", "Game Penalty", "Default", "Hindrance",
            "Coaching", "Racquet Abuse", "Unsportsmanlike Conduct", "Other"
        ],
        ["volleyball"] =
        [
            "Double Hit", "Lift", "Net Touch", "Foot Fault", "Rotation Fault", "Delay",
            "Unsportsmanlike Conduct", "Red Card", "Other"
        ],
        ["wrestling"] =
        [
            "Stalling", "Fleeing", "Illegal Hold", "Caution", "Injury Time", "Blood Time",
            "Unsportsmanlike Conduct", "Other"
        ]
    };

    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    readonly Stopwatch _watch = Stopwatch.StartNew();
    long _lastTick;
    // Custom clocks all move on the same whole-second boundary. Their carry is separate from
    // the game's own clocks so starting one never steals a fraction from another.
    long _statClockCarry;
    // Time already elapsed toward each clock's next whole-second change. Keeping this across a
    // pause is what lets a clock stopped 0.1s before the next second resume and change 0.1s later.
    long _gameClockCarry, _playClockCarry, _shotClockCarry, _timeoutClockCarry, _stoppageClockCarry;
    // Auto-play tracking for football's down-and-distance controls. The start distance is the
    // distance when the current down began, so 1st & 10 -> 2nd & 8 records a 2-yard play even
    // when the operator types the new distance before pressing next down.
    int _autoDownStartDistance = 10;
    int _autoPendingStartDistance;
    bool _autoAwaitingDistance;
    string _lastAutoPlayId = "";
    readonly Stack<GameSnapshot> _undo = new();
    // What Undo took back, in order, so Redo can put it on air again. Any new action clears it:
    // there is no redo branch once the show takes a different turn.
    readonly Stack<GameSnapshot> _redo = new();
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public SportCatalog Sports { get; }
    public GameState State { get; private set; } = new();
    public GameAnalytics Analytics => State.Analytics;
    public event Action? Changed;
    /// <summary>
    /// True while a hardware controller is feeding the clock. The device is authoritative then,
    /// so the local timer must not also tick the same clock down between snapshots.
    /// </summary>
    public bool HardwareControlled { get; set; }

    /// <summary>
    /// True when roster stat edits go straight to the graphic. Off by default: the stats desk
    /// stages its numbers and Update Output publishes them, so a stray keystroke never changes the
    /// audience graphic on its own.
    /// </summary>
    public bool PlayerStatsLive
    {
        get => _playerStatsLive;
        set
        {
            if (_playerStatsLive == value) return;
            _playerStatsLive = value;
            // Every open stats desk follows the same switch, so a control panel window and the
            // main window can never disagree about whether edits are printing.
            Changed?.Invoke();
        }
    }

    bool _playerStatsLive;

    /// <summary>
    /// When on, the end of the final period (or full time in soccer) adds the result to each team's
    /// record. Off by default; a side with no record is left alone.
    /// </summary>
    public static bool AutoUpdateRecordEnabled { get; set; }

    /// <summary>
    /// The period at which a tied game may be recorded as a tie. Zero never accepts a tie: the clock
    /// reads End of Reg. and overtime can continue until somebody wins. A positive value is the last
    /// period that may finish level and be settled as a tie (for example 4 for regulation or 5 for
    /// the first overtime).
    /// </summary>
    public static int TieAllowedAtPeriod { get; set; }

    /// <summary>
    /// The final clock label used on one element. The word is always capitalised; <paramref name="caps"/> follows
    /// the element's all-caps setting, so a graphic that prints lower-case words can still read "Final" instead of
    /// "FINAL". The overtime suffix belongs to the element, not to the machine's preferences.
    /// </summary>
    public static string FinalClockText(GameState state, bool caps = false,
        GameClockFinalStyle style = GameClockFinalStyle.Final)
    {
        var overtime = state.Period - state.TotalPeriods;
        var label = style == GameClockFinalStyle.Final
            ? "Final"
            : overtime <= 0
                ? "Final"
                : style == GameClockFinalStyle.FinalOT
                    ? "Final/OT"
                    : overtime == 1 ? "Final/OT" : $"Final/{overtime}OT";
        return caps ? label.ToUpperInvariant() : label;
    }

    public SportDefinition Sport => Sports.Find(State.SportId) ?? SportDefinition.BuiltIns[^1];

    public GameEngine(SportCatalog? sports = null) => Sports = sports ?? new SportCatalog();

    /// <param name="keepTeamIdentity">Keeps the teams from the game being replaced: names,
    /// abbreviations, mascots, records, logos, colors and the selected rosters and players. A sport
    /// switch is still a new game, but the teams do not change sports with it.</param>
    public void NewGame(string sportId, bool keepTeamIdentity = false)
    {
        var sport = Sports.Find(sportId) ?? SportDefinition.BuiltIns[^1];
        var previous = keepTeamIdentity ? State : null;
        // Football has three timeouts a side, whatever a legacy profile or saved game says.
        var timeouts = sport.Id == "football" ? Math.Clamp(sport.Timeouts, 0, 3) : sport.Timeouts;
        State = new GameState { SportId = sport.Id, // Soccer counts up from 0:00 to the goal time (90:00 for two 45-minute halves).
        ClockCountsUp = sport.CountUp || sport.Id == "soccer",
        // Soccer alone opens at 0:00 (it counts to 90:00); every other sport keeps its clock preset.
        ClockSeconds = sport.Id == "soccer" ? 0 : sport.PeriodSeconds,
        PeriodSeconds = sport.PeriodSeconds, TotalPeriods = sport.Periods, PeriodLabel = sport.Unit, ScoringOptions = sport.ScoringOptions.ToArray(), HomeTimeouts = timeouts, AwayTimeouts = timeouts, HomeTimeoutLimit = timeouts, AwayTimeoutLimit = timeouts, PlayClockSeconds = 40, TimeoutClockSeconds = 60, Controls = sport.Controls.Select(c => c with { }).ToList() };
        // New games open with useful custom values, so the console is not an empty card every time.
        foreach (var name in CommonStats.DefaultsFor(sport.Id))
            State.Stats.Add(new GameStat(Guid.NewGuid().ToString("N"), name));
        State.Analytics = new GameAnalytics { CurrentDrive = 1, HomeDrives = 1 };
        SyncAutoDrives(State.Analytics);
        ResetAutoDownTracking();
        // A profile's starting values (a full count of balls to start, a power play already on) are
        // what a new game opens with; stepping them afterwards changes only this game.
        foreach (var control in State.Controls)
            SportValues.Write(State, control.Id, Math.Clamp(control.Default, control.Min, control.Max));
        if (previous is not null)
        {
            State.HomeTeam = previous.HomeTeam; State.AwayTeam = previous.AwayTeam;
            State.HomeAbbreviation = previous.HomeAbbreviation; State.AwayAbbreviation = previous.AwayAbbreviation;
            State.HomeMascot = previous.HomeMascot; State.AwayMascot = previous.AwayMascot;
            State.HomeRecord = previous.HomeRecord; State.AwayRecord = previous.AwayRecord;
            State.HomeDivisionRecord = previous.HomeDivisionRecord; State.AwayDivisionRecord = previous.AwayDivisionRecord;
            State.HomeRanking = previous.HomeRanking; State.AwayRanking = previous.AwayRanking;
            State.DivisionGame = previous.DivisionGame;
            State.HomeLogoPath = previous.HomeLogoPath; State.AwayLogoPath = previous.AwayLogoPath;
            State.HomePrimaryColor = previous.HomePrimaryColor; State.HomeSecondaryColor = previous.HomeSecondaryColor;
            State.AwayPrimaryColor = previous.AwayPrimaryColor; State.AwaySecondaryColor = previous.AwaySecondaryColor;
            State.HomeRosterId = previous.HomeRosterId; State.AwayRosterId = previous.AwayRosterId;
            State.HomePlayer = CopyPlayer(previous.HomePlayer); State.AwayPlayer = CopyPlayer(previous.AwayPlayer);
            State.HomePlayerCleared = previous.HomePlayerCleared; State.AwayPlayerCleared = previous.AwayPlayerCleared;
        }
        _undo.Clear(); _redo.Clear(); ResetClockCarries(); _lastTick = _watch.ElapsedTicks;
        Log("Game", string.IsNullOrWhiteSpace(State.GameName) ? $"New {sport.Name} game" : $"New {sport.Name} game · {State.GameName}");
        Changed?.Invoke();
    }

    /// <summary>Sets one of the sport's own values, clamped to what its control allows.</summary>
    public void SetSportValue(string id, int value)
    {
        var control = SportValues.FindControl(State, id);
        if (control is null) return;
        var clamped = Math.Clamp(value, control.Min, Math.Max(control.Min, control.Max));
        if (SportValues.Read(State, control.Id) == clamped) return;
        SaveUndo(control.Label);
        SportValues.Write(State, control.Id, clamped);
        Log("Sport", $"{control.Label}: {SportValues.Display(State, control)}");
        Changed?.Invoke();
    }

    /// <summary>Steps a sport value by its own step, the way a console button does.</summary>
    public void AdjustSportValue(string id, int direction)
    {
        var control = SportValues.FindControl(State, id);
        if (control is null) return;
        var step = control.Kind == SportControlKind.Flag ? 1 : Math.Max(1, control.Step);
        SetSportValue(control.Id, SportValues.Read(State, control.Id) + direction * step);
    }

    /// <summary>Flips an on/off sport control such as power play or a runner on base.</summary>
    public void ToggleSportFlag(string id)
    {
        var control = SportValues.FindControl(State, id);
        if (control is null || control.Kind != SportControlKind.Flag) return;
        SetSportValue(control.Id, SportValues.Read(State, control.Id) == 0 ? 1 : 0);
    }

    /// <summary>Labels the fixture without changing the sport, teams or score.</summary>
    public void SetGameName(string? name)
    {
        var clean = (name ?? "").Trim();
        if (clean.Length > 120) clean = clean[..120];
        if (State.GameName == clean) return;
        State.GameName = clean;
        Log("Game", clean.Length == 0 ? "Game name cleared" : $"Game name: {clean}");
        Changed?.Invoke();
    }

    // ---------- game stats ----------

    GameAnalytics EnsureAnalytics()
    {
        State.Analytics ??= new GameAnalytics();
        return State.Analytics;
    }

    void ResetAutoDownTracking()
    {
        _autoDownStartDistance = State.YardsToGo;
        _autoPendingStartDistance = 0;
        _autoAwaitingDistance = false;
        _lastAutoPlayId = "";
    }

    /// <summary>Turns automatic play/drive tracking on or off. The switch itself is saved with the game.</summary>
    public void SetGameStatsAuto(bool enabled)
    {
        var analytics = EnsureAnalytics();
        if (analytics.AutoEnabled == enabled) return;
        analytics.AutoEnabled = enabled;
        Log("Game stats", enabled ? "Auto tracking on" : "Auto tracking off");
        Changed?.Invoke();
    }

    /// <summary>Records one play by hand (and applies its score when it is a scoring play).</summary>
    public GamePlayRecord RecordGamePlay(GamePlayRecord play)
    {
        ArgumentNullException.ThrowIfNull(play);
        SaveUndo("Game play");
        var stored = RecordPlayInternal(play, applyScore: true, autoGenerated: false);
        Log("Game stats", stored.Description.Length > 0 ? stored.Description : "Play recorded");
        Changed?.Invoke();
        return stored;
    }

    GamePlayRecord RecordPlayInternal(GamePlayRecord play, bool applyScore, bool autoGenerated)
    {
        var analytics = EnsureAnalytics();
        play.Normalize();
        if (play.PlayType.Length == 0) play.PlayType = autoGenerated ? "Auto" : "Manual";
        if (play.Period <= 0) play.Period = State.Period;
        if (play.RecordedAt == default) play.RecordedAt = DateTimeOffset.Now;
        play.Sequence = ++analytics.NextSequence;
        if (analytics.CurrentDrive <= 0)
        {
            analytics.CurrentDrive = 1;
            if (play.HomeHasBall) analytics.HomeDrives++; else analytics.AwayDrives++;
        }
        if (applyScore && play.Points > 0) play.IsScoring = true;
        if (applyScore && play.IsScoring && play.Points > 0)
        {
            if (play.ScoreType.Length == 0)
                play.ScoreType = ScoreTypeFor(State.SportId, play.Points, State.FootballDownMode);
        }
        if (play.Description.Length == 0) play.Description = BuildPlayDescription(play, autoGenerated);
        if (play.Drive <= 0) play.Drive = Math.Max(1, analytics.CurrentDrive);
        analytics.Plays.Add(play);
        analytics.TotalPlays++;
        if (play.HomeHasBall) analytics.HomePlays++; else analytics.AwayPlays++;
        SyncAutoDrives(analytics);
        if (applyScore && play.IsScoring && play.Points > 0)
        {
            ApplyScoreToState(play.ScoringHome, play.Points);
            var scoreEvent = AppendScoreEvent(play.ScoringHome, play.Points, play.ScoreType, play.Id,
                play.Period, play.ClockSeconds, null);
            play.ScoreEventId = scoreEvent.Id;
        }
        return play;
    }

    /// <summary>Edits a recorded play (auto or manual), reversing any old score and applying the
    /// edited one so the score and the scoring timeline stay in step.</summary>
    public bool UpdateGamePlay(GamePlayRecord edited)
    {
        ArgumentNullException.ThrowIfNull(edited);
        var analytics = EnsureAnalytics();
        var existing = analytics.Plays.FirstOrDefault(item =>
            string.Equals(item.Id, edited.Id, StringComparison.OrdinalIgnoreCase));
        if (existing is null) return false;
        SaveUndo("Edit game play");
        // Hold the edited values before touching the old score: removing it clears the play's own
        // score fields, and a caller may have passed the stored play itself.
        var copy = new GamePlayRecord
        {
            Id = existing.Id,
            Period = edited.Period,
            ClockSeconds = edited.ClockSeconds,
            HomeHasBall = edited.HomeHasBall,
            Down = edited.Down,
            Distance = edited.Distance,
            Drive = edited.Drive > 0 ? edited.Drive : existing.Drive,
            PlayType = edited.PlayType,
            YardsGained = edited.YardsGained,
            YardsAtLeast = edited.YardsAtLeast,
            AirYards = edited.AirYards,
            YardsAfterCatch = edited.YardsAfterCatch,
            PasserId = edited.PasserId,
            PasserName = edited.PasserName,
            ReceiverId = edited.ReceiverId,
            ReceiverName = edited.ReceiverName,
            RusherId = edited.RusherId,
            RusherName = edited.RusherName,
            IsScoring = edited.IsScoring,
            ScoringHome = edited.ScoringHome,
            Points = edited.Points,
            ScoreType = edited.ScoreType,
            Description = edited.Description
        };
        var wasHome = existing.HomeHasBall;
        // Take the old score back off first; removing it also clears the play's score link.
        if (existing.ScoreEventId.Length > 0)
        {
            var scoreEvent = analytics.ScoreEvents.FirstOrDefault(item =>
                string.Equals(item.Id, existing.ScoreEventId, StringComparison.OrdinalIgnoreCase));
            if (scoreEvent is not null) RemoveScoreEventCore(scoreEvent);
        }
        existing.Period = copy.Period;
        existing.ClockSeconds = copy.ClockSeconds;
        existing.HomeHasBall = copy.HomeHasBall;
        existing.Down = copy.Down;
        existing.Distance = copy.Distance;
        existing.Drive = copy.Drive;
        existing.PlayType = copy.PlayType;
        existing.YardsGained = copy.YardsGained;
        existing.YardsAtLeast = copy.YardsAtLeast;
        existing.AirYards = copy.AirYards;
        existing.YardsAfterCatch = copy.YardsAfterCatch;
        existing.PasserId = copy.PasserId;
        existing.PasserName = copy.PasserName;
        existing.ReceiverId = copy.ReceiverId;
        existing.ReceiverName = copy.ReceiverName;
        existing.RusherId = copy.RusherId;
        existing.RusherName = copy.RusherName;
        existing.IsScoring = copy.IsScoring;
        existing.ScoringHome = copy.ScoringHome;
        existing.Points = copy.Points;
        existing.ScoreType = copy.ScoreType;
        existing.Description = copy.Description;
        existing.ScoreEventId = "";
        existing.Normalize();
        if (existing.PlayType.Length == 0) existing.PlayType = "Manual";
        if (existing.Period <= 0) existing.Period = State.Period;
        if (existing.IsScoring && existing.Points <= 0) existing.IsScoring = false;
        if (existing.Description.Length == 0)
            existing.Description = BuildPlayDescription(existing, existing.PlayType.Equals("Auto", StringComparison.OrdinalIgnoreCase));
        if (wasHome != existing.HomeHasBall)
        {
            if (wasHome) { analytics.HomePlays = Math.Max(0, analytics.HomePlays - 1); analytics.AwayPlays++; }
            else { analytics.AwayPlays = Math.Max(0, analytics.AwayPlays - 1); analytics.HomePlays++; }
        }
        if (existing.IsScoring && existing.Points > 0)
        {
            if (existing.ScoreType.Length == 0)
                existing.ScoreType = ScoreTypeFor(State.SportId, existing.Points, State.FootballDownMode);
            ApplyScoreToState(existing.ScoringHome, existing.Points);
            var scoreEvent = AppendScoreEvent(existing.ScoringHome, existing.Points, existing.ScoreType, existing.Id,
                existing.Period, existing.ClockSeconds, null);
            existing.ScoreEventId = scoreEvent.Id;
        }
        else
        {
            existing.IsScoring = false;
            existing.Points = 0;
            existing.ScoreType = "";
        }
        SyncAutoDrives(analytics);
        Log("Game stats", "Play edited");
        Changed?.Invoke();
        return true;
    }

    /// <summary>Removes one play and reverses the score it added, when it was a scoring play.</summary>
    public bool RemoveGamePlay(string playId)
    {
        var analytics = EnsureAnalytics();
        var play = analytics.Plays.FirstOrDefault(item => string.Equals(item.Id, playId, StringComparison.OrdinalIgnoreCase));
        if (play is null) return false;
        SaveUndo("Remove game play");
        if (play.ScoreEventId.Length > 0)
        {
            var scoreEvent = analytics.ScoreEvents.FirstOrDefault(item => string.Equals(item.Id, play.ScoreEventId, StringComparison.OrdinalIgnoreCase));
            if (scoreEvent is not null) RemoveScoreEventCore(scoreEvent);
        }
        analytics.Plays.Remove(play);
        analytics.TotalPlays = Math.Max(0, analytics.TotalPlays - 1);
        if (play.HomeHasBall) analytics.HomePlays = Math.Max(0, analytics.HomePlays - 1);
        else analytics.AwayPlays = Math.Max(0, analytics.AwayPlays - 1);
        SyncAutoDrives(analytics);
        Log("Game stats", "Play removed");
        Changed?.Invoke();
        return true;
    }

    /// <summary>Removes one scoring-timeline entry and takes its points back off the score.</summary>
    public bool RemoveScoreEvent(string eventId)
    {
        var analytics = EnsureAnalytics();
        var scoreEvent = analytics.ScoreEvents.FirstOrDefault(item => string.Equals(item.Id, eventId, StringComparison.OrdinalIgnoreCase));
        if (scoreEvent is null) return false;
        SaveUndo("Remove score");
        RemoveScoreEventCore(scoreEvent);
        Log("Game stats", $"Removed {scoreEvent.ScoreType} ({scoreEvent.Points})");
        Changed?.Invoke();
        return true;
    }

    void RemoveScoreEventCore(GameScoreEvent scoreEvent)
    {
        var analytics = EnsureAnalytics();
        if (scoreEvent.HomeScoring) State.HomeScore = Math.Max(0, State.HomeScore - scoreEvent.Points);
        else State.AwayScore = Math.Max(0, State.AwayScore - scoreEvent.Points);
        analytics.ScoreEvents.Remove(scoreEvent);
        var linked = analytics.Plays.FirstOrDefault(play => play.Id == scoreEvent.PlayId);
        if (linked is not null && linked.ScoreEventId == scoreEvent.Id)
        {
            linked.ScoreEventId = "";
            linked.IsScoring = false;
            linked.Points = 0;
            linked.ScoreType = "";
        }
    }

    /// <summary>Rebuilds both scores from the scoring timeline (used after manual timeline edits).</summary>
    public void RecalculateScoreFromTimeline()
    {
        var analytics = EnsureAnalytics();
        SaveUndo("Recalculate score");
        State.HomeScore = Math.Max(0, analytics.ScoreEvents.Where(item => item.HomeScoring).Sum(item => item.Points));
        State.AwayScore = Math.Max(0, analytics.ScoreEvents.Where(item => !item.HomeScoring).Sum(item => item.Points));
        Log("Game stats", "Score recalculated from the scoring timeline");
        Changed?.Invoke();
    }

    void ApplyScoreToState(bool home, int points)
    {
        var before = home ? State.HomeScore : State.AwayScore;
        if (home) State.HomeScore = Math.Max(0, State.HomeScore + points);
        else State.AwayScore = Math.Max(0, State.AwayScore + points);
        var after = home ? State.HomeScore : State.AwayScore;
        State.LastScoreAmount = after - before;
        State.LastScoreHome = home;
        State.LastScoreSequence++;
    }

    GameScoreEvent AppendScoreEvent(bool home, int points, string? scoreType, string? playId,
        int period, int clockSeconds, string? description)
    {
        var analytics = EnsureAnalytics();
        var type = (scoreType ?? "").Trim();
        if (type.Length == 0) type = ScoreTypeFor(State.SportId, points, State.FootballDownMode);
        var eventPeriod = period > 0 ? period : State.Period;
        var scoreEvent = new GameScoreEvent
        {
            Sequence = ++analytics.NextSequence,
            PlayId = playId ?? "",
            Period = eventPeriod,
            ClockSeconds = Math.Max(0, clockSeconds),
            HomeScoring = home,
            Points = points,
            ScoreType = type,
            Description = (description ?? "").Trim(),
            HomeScoreAfter = State.HomeScore,
            AwayScoreAfter = State.AwayScore,
            RecordedAt = DateTimeOffset.Now
        };
        if (scoreEvent.Description.Length == 0)
            scoreEvent.Description = $"{(home ? State.HomeAbbreviation : State.AwayAbbreviation)} {type}".Trim();
        analytics.ScoreEvents.Add(scoreEvent);
        return scoreEvent;
    }

    void TrimScoreEvents(bool home, int points)
    {
        var analytics = EnsureAnalytics();
        var remaining = points;
        for (var index = analytics.ScoreEvents.Count - 1; index >= 0 && remaining > 0; index--)
        {
            var item = analytics.ScoreEvents[index];
            if (item.HomeScoring != home) continue;
            if (item.Points <= remaining)
            {
                remaining -= item.Points;
                analytics.ScoreEvents.RemoveAt(index);
            }
            else
            {
                item.Points -= remaining;
                remaining = 0;
            }
        }
    }

    static string ScoreTypeFor(string? sportId, int points, FootballDownMode downMode)
    {
        var sport = (sportId ?? "").Trim().ToLowerInvariant();
        if (sport == "football")
            return points switch
            {
                6 => "Touchdown",
                3 => "Field Goal",
                2 => downMode == FootballDownMode.TwoPoint ? "2-Point" : "Safety",
                1 => "Extra Point",
                7 => "Touchdown",
                8 => "Touchdown + 2-Point",
                _ => $"{points}-Point"
            };
        if (sport == "basketball")
            return points switch { 3 => "3-Pointer", 2 => "2-Pointer", 1 => "Free Throw", _ => $"{points}-Point" };
        return GameStatCalculator.ScoreOptions(sport).FirstOrDefault(option => option.Points == points)?.Type ?? $"{points}-Point";
    }

    static string DownText(int down) => down switch { 1 => "1st", 2 => "2nd", 3 => "3rd", _ => $"{down}th" };

    static string YardsGainText(int yards, bool atLeast) =>
        atLeast ? $">={(yards > 0 ? yards : 0)} yds" : $"{yards:+#;-#;0} yds";

    string BuildPlayDescription(GamePlayRecord play, bool autoGenerated)
    {
        var yards = play.YardsGained != 0 ? play.YardsGained : play.AirYards + play.YardsAfterCatch;
        if (autoGenerated)
            return $"Auto · {DownText(Math.Max(1, play.Down))} & {play.Distance} · {YardsGainText(yards, play.YardsAtLeast)}";
        var who = "";
        if (play.PasserName.Length > 0 || play.ReceiverName.Length > 0)
        {
            who = play.PasserName.Length > 0 && play.ReceiverName.Length > 0
                ? $"{play.PasserName} to {play.ReceiverName}"
                : play.PasserName.Length > 0 ? play.PasserName : play.ReceiverName;
            if (play.AirYards != 0 || play.YardsAfterCatch != 0)
                who += $" ({play.AirYards} air, {play.YardsAfterCatch} YAC)";
        }
        else if (play.RusherName.Length > 0) who = play.RusherName;
        else if (play.PlayType.Length > 0) who = play.PlayType;
        var text = who;
        if (yards != 0 || play.YardsAtLeast) text += (text.Length > 0 ? " · " : "") + YardsGainText(yards, play.YardsAtLeast);
        if (play.IsScoring && play.ScoreType.Length > 0)
            text += (text.Length > 0 ? " · " : "") + play.ScoreType;
        return text.Length > 0 ? text : "Play";
    }

    void AddPossessionSeconds(int seconds)
    {
        if (seconds <= 0) return;
        var analytics = EnsureAnalytics();
        if (analytics.CurrentDrive <= 0)
        {
            analytics.CurrentDrive = 1;
            if (State.HomePossession) analytics.HomeDrives++; else analytics.AwayDrives++;
        }
        analytics.AddPossession(State.HomePossession, State.Period, seconds);
        var currentDrive = analytics.Drives.FirstOrDefault(drive =>
            !drive.ManualEdited && drive.Sequence == analytics.CurrentDrive);
        if (currentDrive is not null)
        {
            currentDrive.PossessionSeconds = analytics.CurrentDrivePossessionSeconds;
            currentDrive.EndPeriod = Math.Max(1, State.Period);
            currentDrive.EndClockSeconds = Math.Max(0, State.ClockSeconds);
        }
        SyncAutoDrives(analytics);
    }

    void OnPossessionChanged()
    {
        var analytics = EnsureAnalytics();
        if (analytics.CurrentDrive <= 0)
        {
            analytics.CurrentDrive = 1;
            if (!State.HomePossession) analytics.HomeDrives++; else analytics.AwayDrives++;
        }
        var previousDrive = analytics.Drives.FirstOrDefault(drive =>
            !drive.ManualEdited && drive.Sequence == analytics.CurrentDrive);
        if (previousDrive is not null)
        {
            previousDrive.EndPeriod = Math.Max(1, State.Period);
            previousDrive.EndClockSeconds = Math.Max(0, State.ClockSeconds);
        }
        analytics.CurrentDrive++;
        if (State.HomePossession) analytics.HomeDrives++; else analytics.AwayDrives++;
        analytics.CurrentDrivePossessionSeconds = 0;
        SyncAutoDrives(analytics);
        // A change of possession on 4th down means the offense did NOT go for it, so no
        // 4th-down play (try) is recorded. Clearing the auto tracking drops any pending distance
        // edit from the previous play and leaves the 4th down without a play.
        ResetAutoDownTracking();
    }

    void RecordAutoDownChange(int oldDown, int oldDistance, bool oldHomePossession, int newDown, int newDistance)
    {
        var analytics = EnsureAnalytics();
        if (!analytics.AutoEnabled)
        {
            ResetAutoDownTracking();
            return;
        }
        var start = _autoDownStartDistance > 0 ? _autoDownStartDistance : oldDistance;
        var yards = start - newDistance;
        var play = new GamePlayRecord
        {
            HomeHasBall = oldHomePossession,
            Down = oldDown,
            Distance = start,
            Drive = analytics.CurrentDrive,
            PlayType = "Auto",
            YardsGained = yards,
            ScoreType = "",
            Description = $"Auto · {DownText(oldDown)} & {start} → {DownText(newDown)} & {newDistance} · {yards:+#;-#;0} yds"
        };
        RecordPlayInternal(play, applyScore: false, autoGenerated: true);
        var normalAdvance = newDown == oldDown + 1;
        _lastAutoPlayId = normalAdvance ? play.Id : "";
        _autoAwaitingDistance = normalAdvance;
        _autoPendingStartDistance = normalAdvance ? start : 0;
        _autoDownStartDistance = newDistance;
        SyncAutoDrives(analytics);
    }

    void AutoDistanceAdjusted(int oldDistance, int newDistance)
    {
        var analytics = EnsureAnalytics();
        if (!analytics.AutoEnabled)
        {
            _autoAwaitingDistance = false;
            _autoDownStartDistance = newDistance;
            _autoPendingStartDistance = 0;
            return;
        }
        if (!_autoAwaitingDistance)
        {
            // No play is waiting for a distance correction: this edit sets the snap distance for
            // the down being established (a new drive, a corrected down or a manual down step).
            _autoDownStartDistance = newDistance;
            return;
        }
        var play = analytics.Plays.LastOrDefault(item => item.Id == _lastAutoPlayId);
        if (play is null)
        {
            _autoAwaitingDistance = false;
            _autoPendingStartDistance = 0;
            _autoDownStartDistance = newDistance;
            return;
        }
        var start = _autoPendingStartDistance > 0 ? _autoPendingStartDistance : oldDistance;
        var yards = start - newDistance;
        play.Distance = start;
        play.YardsGained = yards;
        play.Description = $"Auto · {DownText(Math.Max(1, play.Down))} & {start} → {DownText(Math.Max(1, State.Down))} & {newDistance} · {yards:+#;-#;0} yds";
        _autoDownStartDistance = newDistance;
        _autoPendingStartDistance = start;
        _autoAwaitingDistance = true;
        SyncAutoDrives(analytics);
    }

    static int PlayYards(GamePlayRecord play) =>
        play.YardsGained != 0 ? play.YardsGained : play.AirYards + play.YardsAfterCatch;

    /// <summary>Rebuilds automatic drive lines from the recorded plays and the current drive.
    /// A drive the operator edited by hand (ManualEdited) is never overwritten.</summary>
    void SyncAutoDrives(GameAnalytics analytics)
    {
        if (analytics is null) return;
        analytics.Drives ??= [];
        var current = Math.Max(1, analytics.CurrentDrive);
        var groups = analytics.Plays
            .Where(play => play is not null)
            .GroupBy(play => Math.Max(1, play.Drive))
            .ToDictionary(group => group.Key, group => group.OrderBy(play => play.Sequence).ToList());
        foreach (var pair in groups)
        {
            if (analytics.Drives.Any(drive => drive.ManualEdited && drive.Sequence == pair.Key)) continue;
            var plays = pair.Value;
            if (plays.Count == 0) continue;
            var first = plays[0];
            var last = plays[^1];
            var record = analytics.Drives.FirstOrDefault(drive => !drive.ManualEdited && drive.Sequence == pair.Key);
            if (record is null)
            {
                record = new GameDriveRecord { Sequence = pair.Key };
                analytics.Drives.Add(record);
            }
            int yards = 0, passing = 0, rushing = 0;
            foreach (var play in plays)
            {
                var playYards = PlayYards(play);
                yards += playYards;
                var isPassing = !string.IsNullOrWhiteSpace(play.PasserName) || play.AirYards != 0
                    || play.PlayType.Contains("pass", StringComparison.OrdinalIgnoreCase);
                var isRushing = !string.IsNullOrWhiteSpace(play.RusherName)
                    || play.PlayType.Contains("rush", StringComparison.OrdinalIgnoreCase)
                    || play.PlayType.Contains("run", StringComparison.OrdinalIgnoreCase);
                if (isPassing) passing += playYards;
                if (isRushing && (!isPassing || !string.IsNullOrWhiteSpace(play.RusherName))) rushing += playYards;
            }
            record.HomeHasBall = last.HomeHasBall;
            record.Plays = plays.Count;
            record.Yards = yards;
            record.PassingYards = passing;
            record.RushingYards = rushing;
            record.StartPeriod = Math.Max(1, first.Period > 0 ? first.Period : State.Period);
            record.StartClockSeconds = Math.Max(0, first.ClockSeconds);
            record.EndPeriod = Math.Max(1, last.Period > 0 ? last.Period : State.Period);
            record.EndClockSeconds = Math.Max(0, last.ClockSeconds);
            if (pair.Key == current && !record.ManualEdited)
                record.PossessionSeconds = analytics.CurrentDrivePossessionSeconds;
        }
        var currentManual = analytics.Drives.Any(drive => drive.ManualEdited && drive.Sequence == current);
        if (!currentManual)
        {
            var record = analytics.Drives.FirstOrDefault(drive => !drive.ManualEdited && drive.Sequence == current);
            if (record is null)
            {
                record = new GameDriveRecord
                {
                    Sequence = current,
                    HomeHasBall = State.HomePossession,
                    StartPeriod = Math.Max(1, State.Period),
                    StartClockSeconds = Math.Max(0, State.ClockSeconds)
                };
                analytics.Drives.Add(record);
            }
            record.HomeHasBall = State.HomePossession;
            if (record.StartPeriod <= 0) record.StartPeriod = Math.Max(1, State.Period);
            if (record.StartClockSeconds <= 0) record.StartClockSeconds = Math.Max(0, State.ClockSeconds);
            record.EndPeriod = Math.Max(1, State.Period);
            record.EndClockSeconds = Math.Max(0, State.ClockSeconds);
            record.PossessionSeconds = analytics.CurrentDrivePossessionSeconds;
        }
        analytics.Drives = analytics.Drives
            .Where(drive => drive is not null)
            .GroupBy(drive => drive.Id, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderBy(drive => drive.Sequence).ThenBy(drive => drive.Id, StringComparer.OrdinalIgnoreCase)
            .Take(200).ToList();
        foreach (var drive in analytics.Drives)
        {
            if (drive.ManualEdited) drive.Normalize();
        }
    }

    /// <summary>Adds or edits a drive line by hand. The drive is marked as manually edited so
    /// automatic tracking will not overwrite it.</summary>
    public bool SaveDrive(GameDriveRecord drive)
    {
        ArgumentNullException.ThrowIfNull(drive);
        var analytics = EnsureAnalytics();
        SaveUndo("Drive");
        analytics.Drives ??= [];
        var id = string.IsNullOrWhiteSpace(drive.Id) ? Guid.NewGuid().ToString("N") : drive.Id.Trim();
        var existing = analytics.Drives.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            existing = new GameDriveRecord { Id = id };
            analytics.Drives.Add(existing);
        }
        existing.Sequence = drive.Sequence > 0 ? drive.Sequence
            : Math.Max(analytics.CurrentDrive, analytics.Drives.Select(item => item.Sequence).DefaultIfEmpty(0).Max() + 1);
        existing.HomeHasBall = drive.HomeHasBall;
        existing.StartPeriod = drive.StartPeriod;
        existing.StartClockSeconds = drive.StartClockSeconds;
        existing.EndPeriod = drive.EndPeriod;
        existing.EndClockSeconds = drive.EndClockSeconds;
        existing.PossessionSeconds = drive.PossessionSeconds;
        existing.Plays = drive.Plays;
        existing.Yards = drive.Yards;
        existing.PassingYards = drive.PassingYards;
        existing.RushingYards = drive.RushingYards;
        existing.Result = drive.Result;
        existing.Notes = drive.Notes;
        existing.ManualEdited = true;
        existing.Normalize();
        analytics.Drives = analytics.Drives.OrderBy(item => item.Sequence).ThenBy(item => item.Id, StringComparer.OrdinalIgnoreCase).Take(200).ToList();
        Log("Game stats", $"Drive saved · {existing.Sequence}");
        Changed?.Invoke();
        return true;
    }

    public bool RemoveDrive(string driveId)
    {
        var analytics = EnsureAnalytics();
        var drive = analytics.Drives?.FirstOrDefault(item => string.Equals(item.Id, driveId, StringComparison.OrdinalIgnoreCase));
        if (drive is null) return false;
        SaveUndo("Remove drive");
        analytics.Drives!.Remove(drive);
        Log("Game stats", $"Drive removed · {drive.Sequence}");
        Changed?.Invoke();
        return true;
    }

    /// <summary>Manual correction of team totals. Counts and possession seconds are clamped and saved
    /// with the game; auto tracking continues from the corrected values.</summary>
    public bool SetTeamStats(int homeYards, int awayYards, int homeTurnovers, int awayTurnovers,
        int homeDrives, int awayDrives, int homePlays, int awayPlays,
        double homePossessionSeconds, double awayPossessionSeconds)
    {
        var analytics = EnsureAnalytics();
        SaveUndo("Team stats");
        State.HomeYards = Math.Max(0, homeYards);
        State.AwayYards = Math.Max(0, awayYards);
        State.HomeTurnovers = Math.Max(0, homeTurnovers);
        State.AwayTurnovers = Math.Max(0, awayTurnovers);
        analytics.HomeDrives = Math.Max(0, homeDrives);
        analytics.AwayDrives = Math.Max(0, awayDrives);
        analytics.HomePlays = Math.Max(0, homePlays);
        analytics.AwayPlays = Math.Max(0, awayPlays);
        analytics.TotalPlays = analytics.HomePlays + analytics.AwayPlays;
        analytics.HomePossessionSeconds = double.IsFinite(homePossessionSeconds) && homePossessionSeconds > 0 ? homePossessionSeconds : 0;
        analytics.AwayPossessionSeconds = double.IsFinite(awayPossessionSeconds) && awayPossessionSeconds > 0 ? awayPossessionSeconds : 0;
        analytics.Normalize();
        Log("Game stats", "Team stats edited");
        Changed?.Invoke();
        return true;
    }

    /// <summary>Replaces the live league feed without treating it as an undoable game edit.</summary>
    public void SetLeagueGames(IEnumerable<LeagueGame>? games)
    {
        State.LeagueGames = (games ?? []).Where(game => game is not null).Select(game => game.Copy()).Take(24).ToList();
        Changed?.Invoke();
    }

    /// <summary>Stores the operator's ticker rotation choices without treating them as a game edit.</summary>
    public void SetTickerSettings(IEnumerable<string>? gameIds, IEnumerable<string>? news,
        bool autoRotate, bool scoreAlerts, double dwellSeconds, double transitionSeconds,
        string? separator = null, string? textCase = null, bool? newsFirst = null)
    {
        State.TickerGamesChosen = true;
        State.TickerGameIds = (gameIds ?? [])
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(24)
            .ToList();
        State.TickerNews = (news ?? [])
            .Where(headline => !string.IsNullOrWhiteSpace(headline))
            .Select(headline => headline.Trim())
            .Where(headline => headline.Length > 0)
            .Take(30)
            .ToList();
        State.TickerAutoRotate = autoRotate;
        State.TickerScoreAlerts = scoreAlerts;
        State.TickerDwellSeconds = Math.Clamp(double.IsFinite(dwellSeconds) ? dwellSeconds : 7, 1, 60);
        State.TickerTransitionSeconds = Math.Clamp(double.IsFinite(transitionSeconds) ? transitionSeconds : 0.4, 0, 3);
        if (separator is not null) State.TickerSeparator = separator.Trim();
        if (textCase is "Upper" or "Lower" or "As written") State.TickerCase = textCase;
        if (newsFirst is { } first) State.TickerNewsFirst = first;
        Changed?.Invoke();
    }

    /// <summary>Sets the distance to go without changing the down. A league feed carries down and
    /// distance as two values, so this stays a separate, undoable step.</summary>
    public void SetYardsToGo(int yards)
    {
        if (State.SportId != "football") return;
        var value = Math.Clamp(yards, 0, 99);
        if (State.YardsToGo == value && State.FootballDownMode == FootballDownMode.Normal) return;
        var oldDistance = State.YardsToGo;
        SaveUndo("Distance");
        State.FootballDownMode = FootballDownMode.Normal;
        State.YardsToGo = value;
        AutoDistanceAdjusted(oldDistance, value);
        Log("Down", $"Down {State.Down}, {State.YardsToGo} to go");
        Changed?.Invoke();
    }

    public void SetTeams(string home, string away)
    {
        SaveUndo("Teams"); State.HomeTeam = home; State.AwayTeam = away;
        State.HomeAbbreviation = Abbreviate(home); State.AwayAbbreviation = Abbreviate(away); Log("Teams", $"{home} vs {away}"); Changed?.Invoke();
    }

    /// <summary>
    /// Saves everything the control panel's team pop-up edits: name, abbreviation, logo and both
    /// palette colors. Team identity publishes live like the score, so the graphic never waits.
    /// </summary>
    public void SetTeamIdentity(bool home, string name, string abbreviation, string? logoPath, string primary, string secondary, string? mascot = null, string? record = null, string? ranking = null, string? divisionRecord = null)
    {
        name = name.Trim();
        if (name.Length == 0) name = home ? State.HomeTeam : State.AwayTeam;
        abbreviation = abbreviation.Trim().ToUpperInvariant();
        if (abbreviation.Length == 0) abbreviation = Abbreviate(name);
        mascot = (mascot ?? "").Trim();
        record = (record ?? "").Trim();
        ranking = NormalizeRanking(ranking);
        divisionRecord = (divisionRecord ?? "").Trim();
        primary = NormalizeColor(primary, home ? "#FF38D7A3" : "#FF4EA8FF");
        secondary = NormalizeColor(secondary, "#FF101820");
        if (home)
        {
            if (State.HomeTeam == name && State.HomeAbbreviation == abbreviation && State.HomeLogoPath == logoPath
                && State.HomeMascot == mascot && State.HomeRecord == record && State.HomeRanking == ranking
                && State.HomeDivisionRecord == divisionRecord
                && State.HomePrimaryColor == primary && State.HomeSecondaryColor == secondary) return;
            SaveUndo("Home team details");
            State.HomeTeam = name; State.HomeAbbreviation = abbreviation; State.HomeLogoPath = logoPath;
            State.HomeMascot = mascot; State.HomeRecord = record; State.HomeRanking = ranking;
            State.HomeDivisionRecord = divisionRecord;
            State.HomePrimaryColor = primary; State.HomeSecondaryColor = secondary;
        }
        else
        {
            if (State.AwayTeam == name && State.AwayAbbreviation == abbreviation && State.AwayLogoPath == logoPath
                && State.AwayMascot == mascot && State.AwayRecord == record && State.AwayRanking == ranking
                && State.AwayDivisionRecord == divisionRecord
                && State.AwayPrimaryColor == primary && State.AwaySecondaryColor == secondary) return;
            SaveUndo("Visitors team details");
            State.AwayTeam = name; State.AwayAbbreviation = abbreviation; State.AwayLogoPath = logoPath;
            State.AwayMascot = mascot; State.AwayRecord = record; State.AwayRanking = ranking;
            State.AwayDivisionRecord = divisionRecord;
            State.AwayPrimaryColor = primary; State.AwaySecondaryColor = secondary;
        }
        Log("Teams", $"{State.HomeTeam} ({State.HomeAbbreviation}) vs {State.AwayTeam} ({State.AwayAbbreviation})");
        Changed?.Invoke();
    }

    static string NormalizeRanking(string? value)
    {
        var text = (value ?? "").Trim();
        if (text.Length == 0) return "";
        return text.StartsWith('#') ? text : $"#{text}";
    }

    /// <summary>Marks this game as a division fixture, so a result also updates both division records.</summary>
    public void SetDivisionGame(bool enabled)
    {
        if (State.DivisionGame == enabled) return;
        SaveUndo("Division game");
        State.DivisionGame = enabled;
        Log("Record", enabled ? "Division game" : "Not a division game");
        Changed?.Invoke();
    }

    static string NormalizeColor(string? value, string fallback)
    {
        var text = (value ?? "").Trim();
        if (text.Length == 0) return fallback;
        // #RGB, #ARGB, #RRGGBB or #AARRGGBB. Parsed by the renderer; validated here so a bad
        // entry can never break a graphic.
        if (text[0] != '#') return fallback;
        var digits = text[1..];
        return digits.Length is 3 or 4 or 6 or 8 && digits.All(Uri.IsHexDigit) ? text : fallback;
    }

    /// <summary>
    /// Who changed what, for the audit trail. Null leaves the show unattributed, which is what a
    /// single-operator console without Stage 8 settings does.
    /// </summary>
    public AuditTrail? Audit { get; set; }

    public void Score(bool home, int amount)
    {
        SaveUndo("Score");
        var before = home ? State.HomeScore : State.AwayScore;
        if (home) State.HomeScore = Math.Max(0, State.HomeScore + amount); else State.AwayScore = Math.Max(0, State.AwayScore + amount);
        var after = home ? State.HomeScore : State.AwayScore;
        State.LastScoreAmount = after - before;
        State.LastScoreHome = home;
        State.LastScoreSequence++;
        var delta = after - before;
        if (delta > 0) AppendScoreEvent(home, delta, null, "", State.Period, State.ClockSeconds, null);
        else if (delta < 0) TrimScoreEvents(home, -delta);
        Log("Score", $"{(home ? State.HomeTeam : State.AwayTeam)} {(amount >= 0 ? "+" : "−")}{Math.Abs(amount)}"); Changed?.Invoke();
        // The audit trail records the actual change, not the button: a correction reads −3.
        Audit?.Record("Score", $"{(home ? State.HomeTeam : State.AwayTeam)} {(State.LastScoreAmount >= 0 ? "+" : "−")}{Math.Abs(State.LastScoreAmount)}"
            + $" · now {before}→{after}", "score");
    }

    public void SetScore(bool home, int value)
    {
        SaveUndo("Score correction");
        var before = home ? State.HomeScore : State.AwayScore;
        if (home) State.HomeScore = Math.Max(0, value); else State.AwayScore = Math.Max(0, value);
        var after = home ? State.HomeScore : State.AwayScore;
        // A score typed into the console is still a score change: the same +6 celebration plays
        // whether the button was pressed or the new total was entered by hand.
        State.LastScoreAmount = after - before;
        State.LastScoreHome = home;
        if (after != before) State.LastScoreSequence++;
        var delta = after - before;
        if (delta > 0) AppendScoreEvent(home, delta, null, "", State.Period, State.ClockSeconds, null);
        else if (delta < 0) TrimScoreEvents(home, -delta);
        Log("Score", $"{(home ? State.HomeTeam : State.AwayTeam)} score set to {after}"); Changed?.Invoke();
        Audit?.Record("Score set", $"{(home ? State.HomeTeam : State.AwayTeam)} {before}→{after}", "score");
    }

    public void ToggleClock()
    {
        // Stop on exactly the value the console is displaying. Ticking here consumed the leftover
        // fraction before the operator pressed Stop, so the number could change under the pointer.
        // The fraction already elapsed stays in _gameClockCarry, so starting again reaches the next
        // whole second when it is actually due rather than waiting a fresh second.
        // Take the stopwatch up to the moment of the press first. Without it the fraction since the
        // last tick was thrown away, so every pause quietly gave the clock back a little time.
        Tick(); SaveUndo("Clock"); State.ClockRunning = !State.ClockRunning; _lastTick = _watch.ElapsedTicks;
        if (State.ClockRunning && State.ClockMessage is GameClockMessage.EndOfRegulation or GameClockMessage.Halftime && State.ClockSeconds > 0)
            State.ClockMessage = GameClockMessage.Clock;
        Log("Clock", State.ClockRunning ? "Clock started" : $"Clock stopped at {FormatClock(State.ClockSeconds)}"); Changed?.Invoke();
        Audit?.Record(State.ClockRunning ? "Clock started" : "Clock stopped", FormatClock(State.ClockSeconds), "clock");
    }

    public void SetClock(int seconds)
    {
        Tick(); SaveUndo("Clock correction"); State.ClockSeconds = Math.Max(0, seconds); _gameClockCarry = 0; State.ClockFraction = 0; _lastTick = _watch.ElapsedTicks;
        if (State.ClockSeconds > 0 && State.ClockMessage is GameClockMessage.EndOfRegulation or GameClockMessage.Halftime)
            State.ClockMessage = GameClockMessage.Clock;
        Log("Clock", $"Clock set to {FormatClock(State.ClockSeconds)}"); Changed?.Invoke();
    }

    public void AdjustClock(int seconds) => SetClock(State.ClockSeconds + seconds);

    /// <summary>Starts or stops soccer's stoppage clock. Its total is how long the clock runs past 90:00.</summary>
    public void ToggleStoppageClock()
    {
        // The booth always shows the added-time controls, so they have to act on every sport.
        // Only soccer folds the time into full time, but the clock itself is just a stopwatch.
        Tick(); SaveUndo("Stoppage clock");
        State.StoppageRunning = !State.StoppageRunning;
        _lastTick = _watch.ElapsedTicks;
        Log("Stoppage", State.StoppageRunning ? "Stoppage clock started" : $"Stoppage clock stopped at {FormatClock(State.StoppageSeconds)}");
        Changed?.Invoke();
    }

    public void AdjustStoppageClock(int seconds)
    {
        Tick(); SaveUndo("Stoppage time");
        State.StoppageSeconds = Math.Clamp(State.StoppageSeconds + seconds, 0, 59 * 60);
        Log("Stoppage", $"Stoppage time {FormatClock(State.StoppageSeconds)}");
        Changed?.Invoke();
    }

    public void ResetStoppageClock()
    {
        Tick(); SaveUndo("Stoppage time");
        State.StoppageSeconds = 0;
        State.StoppageRunning = false;
        _stoppageClockCarry = 0;
        Log("Stoppage", "Stoppage time cleared"); Changed?.Invoke();
    }

    /// <summary>Raised when a running clock's decimal column moves, ten times a second.</summary>
    public event Action? FractionsChanged;

    /// <summary>
    /// True while some graphic prints a decimal column. Only then does a running clock wake the
    /// show ten times a second, so a scoreboard without decimals costs exactly what it did before.
    /// The studio sets this from the elements it draws.
    /// </summary>
    public bool ClockDecimalsInUse { get; set; }

    /// <summary>
    /// Advances every running clock by the stopwatch time since the last tick. The fraction left
    /// over is held per clock, so pausing and resuming does not add a fresh full second to the
    /// number that was already showing.
    /// </summary>
    public void Tick()
    {
        if (HardwareControlled) { _lastTick = _watch.ElapsedTicks; return; }
        var now = _watch.ElapsedTicks;
        var elapsed = now - _lastTick;
        if (elapsed <= 0) return;
        _lastTick = now;
        var changed = false;
        var periodEnded = false;
        if (State.ClockRunning)
        {
            var seconds = WholeSeconds(ref _gameClockCarry, elapsed);
            if (seconds > 0)
            {
                changed = true;
                AddPossessionSeconds(seconds);
                if (State.ClockCountsUp)
                {
                    // Soccer runs past the goal time by exactly the added time accrued on the stoppage
                    // clock, then stops: 90:00 + whatever stoppage was played.
                    var limit = State.SportId == "soccer"
                        ? State.PeriodSeconds * Math.Max(1, State.TotalPeriods) + Math.Max(0, State.StoppageSeconds)
                        : int.MaxValue;
                    if ((long)State.ClockSeconds + seconds >= limit)
                    {
                        State.ClockSeconds = limit; State.ClockRunning = false; _gameClockCarry = 0;
                        periodEnded = true; Log("Clock", "Full time");
                    }
                    else State.ClockSeconds += seconds;
                }
                else
                {
                    State.ClockSeconds = (int)Math.Max(0L, (long)State.ClockSeconds - seconds);
                    if (State.ClockSeconds == 0)
                    {
                        State.ClockRunning = false; _gameClockCarry = 0;
                        periodEnded = true; Log("Clock", "Period ended");
                    }
                }
            }
        }
        if (State.StoppageRunning)
        {
            var seconds = WholeSeconds(ref _stoppageClockCarry, elapsed);
            if (seconds > 0)
            {
                State.StoppageSeconds = (int)Math.Min(59L * 60, (long)State.StoppageSeconds + seconds);
                changed = true;
            }
        }
        if (State.ShotClockRunning)
        {
            var seconds = WholeSeconds(ref _shotClockCarry, elapsed);
            if (seconds > 0)
            {
                State.ShotClockSeconds = (int)Math.Max(0L, (long)State.ShotClockSeconds - seconds);
                changed = true;
                if (State.ShotClockSeconds == 0) { State.ShotClockRunning = false; _shotClockCarry = 0; Log("Shot clock", "Shot clock expired"); }
            }
        }
        if (State.PlayClockRunning)
        {
            var seconds = WholeSeconds(ref _playClockCarry, elapsed);
            if (seconds > 0)
            {
                State.PlayClockSeconds = (int)Math.Max(0L, (long)State.PlayClockSeconds - seconds);
                changed = true;
                if (State.PlayClockSeconds == 0) { State.PlayClockRunning = false; _playClockCarry = 0; Log("Play clock", "Play clock expired"); }
            }
        }
        if (State.TimeoutClockRunning)
        {
            var seconds = WholeSeconds(ref _timeoutClockCarry, elapsed);
            if (seconds > 0)
            {
                State.TimeoutClockSeconds = (int)Math.Max(0L, (long)State.TimeoutClockSeconds - seconds);
                changed = true;
                if (State.TimeoutClockSeconds == 0) { State.TimeoutClockRunning = false; _timeoutClockCarry = 0; Log("Timeout clock", "Timeout clock expired"); }
            }
        }
        // Custom clocks share one whole-second boundary. They are ordinary custom values, so
        // their time prints through {{STAT:Name}} and they survive a save exactly like a number.
        if (State.Stats.Any(stat => stat.IsClock && stat.ClockRunning))
        {
            var seconds = WholeSeconds(ref _statClockCarry, elapsed);
            if (seconds > 0)
            {
                for (var index = 0; index < State.Stats.Count; index++)
                {
                    var stat = State.Stats[index];
                    if (!stat.IsClock || !stat.ClockRunning) continue;
                    // A real-world target follows the wall clock, not the stopwatch: it stays correct
                    // after a pause, a sleep or a long UI stall.
                    if (stat.ClockTargetAt is { } targetAt && !stat.ClockCountsUp)
                    {
                        var remaining = Math.Max(0, (int)Math.Ceiling((targetAt - DateTime.Now).TotalSeconds));
                        if (remaining == stat.ClockSeconds && remaining > 0) continue;
                        var targetRunning = remaining > 0;
                        State.Stats[index] = stat with
                        {
                            ClockSeconds = remaining,
                            ClockRunning = targetRunning,
                            ClockTargetAt = targetRunning ? targetAt : null
                        };
                        changed = true;
                        continue;
                    }
                    // An overrun count-down clock keeps running past 0:00 and prints the negative time.
                    var next = stat.ClockCountsUp
                        ? (int)Math.Min(359999L, (long)stat.ClockSeconds + seconds)
                        : stat.ClockOverrun
                            ? (int)Math.Max(-359999L, (long)stat.ClockSeconds - seconds)
                            : (int)Math.Max(0L, (long)stat.ClockSeconds - seconds);
                    var running = stat.ClockCountsUp ? next < 359999 : stat.ClockOverrun ? next > -359999 : next > 0;
                    State.Stats[index] = stat with { ClockSeconds = next, ClockRunning = running };
                    changed = true;
                }
            }
        }
        else _statClockCarry = 0;
        if (periodEnded) SettleRecord();
        // A decimal column moves ten times a second. Only a clock that prints decimals is followed,
        // so a show without them costs exactly what it did before, and a stopped clock sits at .0.
        var gameFraction = FractionFor(_gameClockCarry, State.ClockRunning, State.ClockCountsUp);
        var playFraction = FractionFor(_playClockCarry, State.PlayClockRunning, countsUp: false);
        var stoppageFraction = FractionFor(_stoppageClockCarry, State.StoppageRunning, countsUp: true);
        // Two decimals move a hundred times a second, so every tick is reported while a clock runs:
        // ten updates a second reads as a stutter on the hundredths. Only the clock text listens.
        var decimalsMoved = ClockDecimalsInUse
            && (State.ClockRunning || State.PlayClockRunning || State.StoppageRunning || State.ShotClockRunning);
        State.ClockFraction = gameFraction;
        State.PlayClockFraction = playFraction;
        State.StoppageFraction = stoppageFraction;
        // A decimal column moves ten times a second, far more often than anything else on the show
        // needs to redraw. It gets its own event, so only the clock text follows it instead of the
        // whole console being rebuilt ten times a second.
        if (decimalsMoved) FractionsChanged?.Invoke();
        // Only notify when a clock's displayed value changes, so sub-second ticks cost nothing.
        if (changed) Changed?.Invoke();
    }

    static double Fraction(long carry) => Math.Clamp(carry / (double)Stopwatch.Frequency, 0, 1);

    /// <summary>The fraction of a second a clock's decimal column should show. A stopped clock is 0.</summary>
    static double FractionFor(long carry, bool running, bool countsUp)
    {
        if (!running) return 0;
        return countsUp ? Fraction(carry) : 1 - Fraction(carry);
    }

    /// <summary>True when the decimal column printed a new digit since the last tick.</summary>
    static bool DecimalMoved(double before, double next, bool running) =>
        running && (int)Math.Floor(before * 10) != (int)Math.Floor(next * 10);

    /// <summary>Moves whole seconds out of a clock's fractional carry, leaving the remainder for next time.</summary>
    static int WholeSeconds(ref long carry, long elapsedTicks)
    {
        carry += elapsedTicks;
        var seconds = carry / Stopwatch.Frequency;
        carry %= Stopwatch.Frequency;
        return (int)Math.Min(seconds, int.MaxValue);
    }

    void ResetClockCarries() =>
        _gameClockCarry = _playClockCarry = _shotClockCarry = _timeoutClockCarry = _stoppageClockCarry = _statClockCarry = 0;

    /// <summary>The clock value that means full time, or 0 when the sport has no automatic finish.</summary>
    int FullTimeLimit => State.SportId == "soccer"
        ? State.PeriodSeconds * Math.Max(1, State.TotalPeriods) + Math.Max(0, State.StoppageSeconds)
        : 0;

    /// <summary>True when the clock has reached the end of the last period (or full time in soccer).</summary>
    bool GameIsComplete()
    {
        if (State.PeriodSeconds <= 0) return false;
        if (State.ClockCountsUp)
        {
            var limit = FullTimeLimit;
            return limit > 0 && State.ClockSeconds >= limit;
        }
        return State.Period >= State.TotalPeriods && State.ClockSeconds == 0;
    }

    /// <summary>
    /// Adds the final result to each team's record once. Empty or malformed records are left alone,
    /// and the saved flag keeps a game from being counted twice. Undo restores the flag with the
    /// records, so an undone result can be applied again if the operator ends the game once more.
    /// </summary>
    void ApplyFinalRecord(bool recordUndo = true)
    {
        if (State.RecordSettled) return;
        var result = Math.Sign(State.HomeScore - State.AwayScore);
        var home = ApplyResult(State.HomeRecord, result);
        var away = ApplyResult(State.AwayRecord, -result);
        var homeDivision = State.DivisionGame ? ApplyResult(State.HomeDivisionRecord, result) : State.HomeDivisionRecord;
        var awayDivision = State.DivisionGame ? ApplyResult(State.AwayDivisionRecord, -result) : State.AwayDivisionRecord;
        if (home == State.HomeRecord && away == State.AwayRecord
            && homeDivision == State.HomeDivisionRecord && awayDivision == State.AwayDivisionRecord)
        { State.RecordSettled = true; return; }
        if (recordUndo) SaveUndo("Final record");
        State.RecordSettled = true;
        State.HomeRecord = home;
        State.AwayRecord = away;
        State.HomeDivisionRecord = homeDivision;
        State.AwayDivisionRecord = awayDivision;
        var division = State.DivisionGame ? $" · division {homeDivision}–{awayDivision}" : "";
        Log("Record", $"{State.HomeTeam} {State.HomeRecordDisplay} · {State.AwayTeam} {State.AwayRecordDisplay}{division}");
    }

    /// <summary>
    /// The clock reaching the end marks the game final. Automatic record updates still depend on
    /// the preference; if it is off, End Game can apply the result later without counting it twice.
    /// </summary>
    void SettleRecord()
    {
        if (!GameIsComplete()) return;
        var tied = State.HomeScore == State.AwayScore;
        // With automatic record updates on, a tied final period is held at End of Reg. until the
        // operator plays overtime. Zero means keep playing until somebody wins; a positive period
        // lets the game finish level there and count as a tie (for example 5-2-1).
        if (tied && AutoUpdateRecordEnabled
            && (TieAllowedAtPeriod <= 0 || State.Period < TieAllowedAtPeriod))
        {
            State.ClockMessage = GameClockMessage.EndOfRegulation;
            Log("Clock", State.Period <= State.TotalPeriods
                ? "End of regulation · tied"
                : $"End of {PeriodDisplay.Format(State)} · tied");
            return;
        }
        State.GameEnded = true;
        State.ClockMessage = GameClockMessage.Final;
        if (!AutoUpdateRecordEnabled) return;
        ApplyFinalRecord();
    }

    /// <summary>
    /// Adds one result to a win-loss or win-loss-tie record. "4-0" plus a win is "5-0"; a tie on a
    /// two-part record becomes "4-0-1". Empty or malformed text is returned untouched, which is how
    /// a team with no record stays that way.
    /// </summary>
    public static string ApplyResult(string? record, int result)
    {
        var original = record ?? "";
        var text = original.Replace('–', '-').Replace('—', '-').Trim();
        if (text.Length == 0) return original;
        var parts = text.Split('-', StringSplitOptions.TrimEntries);
        if (parts.Length is < 2 or > 3) return original;
        var numbers = new int[parts.Length];
        for (var index = 0; index < parts.Length; index++)
            if (!int.TryParse(parts[index], out numbers[index]) || numbers[index] < 0) return original;
        var wins = numbers[0];
        var losses = numbers[1];
        var ties = parts.Length == 3 ? numbers[2] : 0;
        if (result > 0) wins++;
        else if (result < 0) losses++;
        else ties++;
        return parts.Length == 2 && ties == 0 ? $"{wins}-{losses}" : $"{wins}-{losses}-{ties}";
    }

    /// <summary>
    /// Ends the game on the operator's command: stops every clock, marks the game final and adds
    /// the result to the team records, including a tie. This is explicit, so it applies even when
    /// automatic record updates are off. A side with no record is left alone.
    /// </summary>
    public bool EndGame()
    {
        if (State.GameEnded && State.RecordSettled) return false;
        SaveUndo("End game");
        State.ClockRunning = false;
        State.StoppageRunning = false;
        State.ShotClockRunning = false;
        State.PlayClockRunning = false;
        State.TimeoutClockRunning = false;
        // End Game is the operator's explicit decision, so a tie is final and counts in the team
        // records here. The clock-expiry path still holds a regulation tie at End of Reg. while
        // overtime is possible; advancing the period is how the operator gets there.
        State.GameEnded = true;
        State.ClockMessage = GameClockMessage.Final;
        ApplyFinalRecord(recordUndo: false);
        Log("Game", State.HomeScore == State.AwayScore ? "Game ended · tie" : "Game ended");
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Starts the same game over after the final: the score, every clock, the period and this
    /// game's stats return to a new game, while the teams and everything that describes them —
    /// names, colors, logos, records and the selected rosters and players — stay put.
    /// </summary>
    public bool RestartGame()
    {
        if (!State.GameEnded) return false;
        var sport = State.SportId;
        NewGame(sport, keepTeamIdentity: true);
        Log("Game", "Game restarted");
        Changed?.Invoke();
        return true;
    }

    public void NextPeriod()
    {
        SaveUndo("Period"); State.Period++;
        // Soccer's clock runs 0–90 across both halves; it does not restart at 45:00.
        if (State.SportId != "soccer") State.ClockSeconds = State.PeriodSeconds;
        State.ClockRunning = false;
        // A tie held at the end of regulation becomes a running clock again as overtime begins.
        if (State.ClockMessage is GameClockMessage.EndOfRegulation or GameClockMessage.Halftime) State.ClockMessage = GameClockMessage.Clock;
        _gameClockCarry = 0;
        Log("Period", $"{State.PeriodLabel} {State.Period}"); Changed?.Invoke();
    }

    public void SetPeriod(int period)
    {
        var value = Math.Clamp(period, 1, 99);
        if (State.Period == value) return;
        SaveUndo("Period"); State.Period = value;
        if (State.ClockMessage is GameClockMessage.EndOfRegulation or GameClockMessage.Halftime) State.ClockMessage = GameClockMessage.Clock;
        Log("Period", $"{State.PeriodLabel} {State.Period}"); Changed?.Invoke();
    }

    public void PreviousPeriod()
    {
        if (State.Period <= 1) return;
        SaveUndo("Period"); State.Period--;
        if (State.SportId != "soccer") State.ClockSeconds = State.PeriodSeconds;
        State.ClockRunning = false;
        if (State.ClockMessage is GameClockMessage.EndOfRegulation or GameClockMessage.Halftime) State.ClockMessage = GameClockMessage.Clock;
        _gameClockCarry = 0;
        Log("Period", $"{State.PeriodLabel} {State.Period}"); Changed?.Invoke();
    }

    public void TogglePossession() { SaveUndo("Possession"); State.HomePossession = !State.HomePossession; OnPossessionChanged(); Log("Possession", $"{(State.HomePossession ? State.HomeTeam : State.AwayTeam)} possession"); Changed?.Invoke(); }

    public void SetPossession(bool home) { if (State.HomePossession == home) return; SaveUndo("Possession"); State.HomePossession = home; OnPossessionChanged(); Log("Possession", $"{(home ? State.HomeTeam : State.AwayTeam)} possession"); Changed?.Invoke(); }

    public void SetDown(int down)
    {
        if (State.SportId != "football") return;
        var value = Math.Clamp(down, 1, 4);
        if (State.Down == value && State.FootballDownMode == FootballDownMode.Normal) return;
        var oldDown = State.Down;
        var oldDistance = State.YardsToGo;
        var oldHome = State.HomePossession;
        SaveUndo("Down"); // A typed down goes up at once too; the distance stays until it is set.
        State.FootballDownMode = FootballDownMode.Normal; State.DownPending = DownPreviewEnabled; State.Down = value;
        if (value > oldDown) RecordAutoDownChange(oldDown, oldDistance, oldHome, State.Down, State.YardsToGo);
        else ResetAutoDownTracking();
        Log("Down", $"Down {State.Down}, {State.YardsToGo} to go"); Changed?.Invoke();
    }

    /// <summary>Switches the down line to goal, PAT, two-point attempt, or nothing.</summary>
    public void SetFootballDownMode(FootballDownMode mode)
    {
        if (State.SportId != "football" || State.FootballDownMode == mode) return;
        SaveUndo("Down display");
        State.FootballDownMode = mode;
        State.DownPending = false;
        Log("Down", mode switch
        {
            FootballDownMode.Goal => $"{State.DownDisplay} & Goal",
            FootballDownMode.Inches => $"{State.DownDisplay} & Inches",
            FootballDownMode.Pat => "PAT",
            FootballDownMode.TwoPoint => "2 PT ATT",
            FootballDownMode.None => "Down and distance hidden",
            _ => $"{State.DownDisplay} & {State.ToGoDisplay}"
        });
        Changed?.Invoke();
    }

    /// <summary>Sets the words the audience clock prints instead of the time.</summary>
    public void SetClockMessage(GameClockMessage message)
    {
        if (State.ClockMessage == message) return;
        SaveUndo("Clock message");
        State.ClockMessage = message;
        Log("Clock", message switch
        {
            GameClockMessage.Final => "Clock reads Final",
            GameClockMessage.EndOfRegulation => "Clock reads End of Reg.",
            GameClockMessage.Halftime => "Clock reads Halftime",
            _ => $"Clock reads {GameEngine.FormatClock(State.ClockSeconds)}"
        });
        Changed?.Invoke();
    }

    /// <summary>Legacy football saves and profiles may have carried five timeouts; cap them at three.</summary>
    void NormalizeFootballTimeouts()
    {
        if (State.SportId != "football") return;
        State.HomeTimeoutLimit = Math.Clamp(State.HomeTimeoutLimit, 0, 3);
        State.AwayTimeoutLimit = Math.Clamp(State.AwayTimeoutLimit, 0, 3);
        State.HomeTimeouts = Math.Clamp(State.HomeTimeouts, 0, 3);
        State.AwayTimeouts = Math.Clamp(State.AwayTimeouts, 0, 3);
    }

    public void SetTimeoutCount(bool home, int value)
    {
        // A football side has three timeouts. Other sports keep their profile's allotment, and
        // legacy saves with five are normalised when they are opened.
        var max = State.SportId == "football" ? 3 : 99;
        var clamped = Math.Clamp(value, 0, max);
        if ((home ? State.HomeTimeouts : State.AwayTimeouts) == clamped) return;
        SaveUndo("Timeouts"); if (home) State.HomeTimeouts = clamped; else State.AwayTimeouts = clamped;
        Log("Timeout", $"{(home ? State.HomeTeam : State.AwayTeam)} timeouts {clamped}"); Changed?.Invoke();
    }

    public void TogglePlayClock()
    {
        if (State.SportId != "football") return;
        // Bank the fraction since the last tick before pausing, or the pause hands the clock back
        // a little time every time the operator stops and starts it.
        Tick();
        SaveUndo("Play clock");
        State.PlayClockRunning = !State.PlayClockRunning;
        // Starting an expired clock reloads it: otherwise it would sit at 0 and stop again a
        // second later, which looks like the button does nothing.
        if (State.PlayClockRunning && State.PlayClockSeconds <= 0) { State.PlayClockSeconds = 40; _playClockCarry = 0; }
        _lastTick = _watch.ElapsedTicks;
        Log("Play clock", State.PlayClockRunning ? $"Play clock started at {State.PlayClockSeconds}" : "Play clock stopped"); Changed?.Invoke();
    }

    public void SetPlayClock(int seconds)
    {
        if (State.SportId != "football") return;
        Tick(); SaveUndo("Play clock"); State.PlayClockSeconds = Math.Clamp(seconds, 0, 99); _playClockCarry = 0; _lastTick = _watch.ElapsedTicks;
        Log("Play clock", $"Play clock set to {State.PlayClockSeconds}"); Changed?.Invoke();
    }

    public void ResetPlayClock(int seconds = 40)
    {
        if (State.SportId != "football") return;
        Tick(); SaveUndo("Play clock reset"); State.PlayClockSeconds = Math.Clamp(seconds, 1, 99); State.PlayClockRunning = false; _playClockCarry = 0; _lastTick = _watch.ElapsedTicks;
        Log("Play clock", $"Play clock reset to {State.PlayClockSeconds}"); Changed?.Invoke();
    }

    public void ToggleTimeoutClock()
    {
        Tick(); SaveUndo("Timeout clock"); State.TimeoutClockRunning = !State.TimeoutClockRunning; _lastTick = _watch.ElapsedTicks;
        Log("Timeout clock", State.TimeoutClockRunning ? "Timeout clock started" : "Timeout clock stopped"); Changed?.Invoke();
    }

    public void SetTimeoutClock(int seconds)
    {
        Tick(); SaveUndo("Timeout clock"); State.TimeoutClockSeconds = Math.Clamp(seconds, 0, 599); _timeoutClockCarry = 0; _lastTick = _watch.ElapsedTicks;
        Log("Timeout clock", $"Timeout clock set to {FormatClock(State.TimeoutClockSeconds)}"); Changed?.Invoke();
    }

    public void ResetTimeoutClock(int seconds = 60)
    {
        Tick(); SaveUndo("Timeout clock reset"); State.TimeoutClockSeconds = Math.Clamp(seconds, 1, 599); State.TimeoutClockRunning = false; _timeoutClockCarry = 0; _lastTick = _watch.ElapsedTicks;
        Log("Timeout clock", $"Timeout clock reset to {FormatClock(State.TimeoutClockSeconds)}"); Changed?.Invoke();
    }
    // The down, distance and spot that have actually gone to air, and the one before it. "Last
    // down" is a broadcast idea, not an editing idea: it puts back what the audience saw, and only
    // once a newer down has also been published.
    (int Down, int YardsToGo, int YardsToGoal, bool BallOnHomeSide, bool HomePossession)? _publishedDown;
    (int Down, int YardsToGo, int YardsToGoal, bool BallOnHomeSide, bool HomePossession)? _previousPublishedDown;
    (int Down, int YardsToGo, int BallOn, bool HomePossession)? _staleHardwareDown;

    /// <summary>True once the down that went to air has been recorded for Last Down.</summary>
    public bool HasPublishedDown => _publishedDown is not null;

    /// <summary>Forgets a hardware Last Down hold, used when a controller session starts or stops.</summary>
    public void ClearHardwareDownHold() => _staleHardwareDown = null;

    /// <summary>Called when the console publishes, so the down on air is remembered for recall.</summary>
    public void MarkPublished()
    {
        State.DownPending = false;
        var current = (State.Down, State.YardsToGo, State.YardsToGoal, State.BallOnHomeSide, State.HomePossession);
        if (_publishedDown == current) return;
        _previousPublishedDown = _publishedDown;
        _publishedDown = current;
    }

    /// <summary>
    /// True when there is an earlier published down to go back to. Until a changed down has been
    /// published, Last Down has nothing to recall and stays out of the way.
    /// </summary>
    public bool CanRecallLastDown => State.SportId == "football"
        && _previousPublishedDown is { } previous
        && previous != (State.Down, State.YardsToGo, State.YardsToGoal, State.BallOnHomeSide, State.HomePossession);

    /// <summary>
    /// Puts the down, distance, ball spot and possession back to what went to air before the current
    /// one, like the Daktronics Recall Last Down key. Software mode stages the change for Update
    /// Output; a live hardware controller receives it through the live publish path.
    /// </summary>
    public void RecallLastDown()
    {
        if (!CanRecallLastDown || _previousPublishedDown is not { } last) return;
        var replaced = (State.Down, State.YardsToGo, State.YardsToGoal, State.BallOnHomeSide, State.HomePossession);
        SaveUndo("Recall Last Down"); State.DownPending = false; State.FootballDownMode = FootballDownMode.Normal;
        State.Down = last.Down;
        State.YardsToGo = last.YardsToGo;
        State.YardsToGoal = last.YardsToGoal;
        State.BallOnHomeSide = last.BallOnHomeSide;
        State.HomePossession = last.HomePossession;
        // The restored down is on air now. Keep the controller's still-repeated replaced values
        // from immediately undoing the recall until the controller sends a new down.
        _publishedDown = last;
        _previousPublishedDown = null;
        _staleHardwareDown = HardwareControlled
            ? (replaced.Down, replaced.YardsToGo, replaced.YardsToGoal, replaced.HomePossession) : null;
        Log("Down", $"Recalled Last Down · {State.Down} & {State.YardsToGo}");
        Changed?.Invoke();
    }

    /// <summary>Whether Next down shows the new down alone until the distance is set.</summary>
    public static bool DownPreviewEnabled { get; set; }

    /// <summary>When on, pressing New Series also publishes it without Update Output.</summary>
    public static bool NewSeriesLiveEnabled { get; set; }
    bool _publishNewSeries;

    public void AdvanceDown()
    {
        if (State.SportId != "football") return;
        var oldDown = State.Down;
        var oldDistance = State.YardsToGo;
        var oldHome = State.HomePossession;
        SaveUndo("Down"); State.FootballDownMode = FootballDownMode.Normal; State.DownPending = DownPreviewEnabled;
        if (State.Down >= 4) { State.Down=1; State.YardsToGo=10; State.YardsToGoal=Math.Clamp(State.YardsToGoal-State.YardsToGo,0,50); } else State.Down++;
        RecordAutoDownChange(oldDown, oldDistance, oldHome, State.Down, State.YardsToGo);
        Log("Down", $"Down {State.Down}, {State.YardsToGo} to go"); Changed?.Invoke();
    }
    public void PreviousDown() { if (State.SportId != "football") return; SaveUndo("Previous down"); State.FootballDownMode = FootballDownMode.Normal; State.DownPending = false; if (State.Down > 1) State.Down--; ResetAutoDownTracking(); Log("Down", $"Down {State.Down}, {State.YardsToGo} to go"); Changed?.Invoke(); }
    public void NewSeries()
    {
        if (State.SportId != "football") return;
        var oldDown = State.Down;
        var oldDistance = State.YardsToGo;
        var oldMode = State.FootballDownMode;
        var oldHome = State.HomePossession;
        SaveUndo("New Series");
        State.FootballDownMode = FootballDownMode.Normal;
        State.DownPending = false;
        State.Down = 1;
        State.YardsToGo = 10;
        State.AnimationPulse++;
        _publishNewSeries = NewSeriesLiveEnabled;
        var analytics = EnsureAnalytics();
        var realSeries = oldDown >= 1 && oldDistance >= 1
            && !(oldDown == 1 && oldDistance == 10 && oldMode == FootballDownMode.Normal)
            && oldMode is FootballDownMode.Normal or FootballDownMode.Inches;
        if (analytics.AutoEnabled && realSeries)
        {
            // A new series only tells us the offense gained at least what it needed to go, so the
            // play is recorded as ">=N yards" (and "& Inches" is one yard short of the distance).
            var yards = oldMode == FootballDownMode.Inches ? Math.Max(0, oldDistance - 1) : oldDistance;
            var distanceText = oldMode == FootballDownMode.Inches ? "Inches" : oldDistance.ToString();
            var play = new GamePlayRecord
            {
                HomeHasBall = oldHome,
                Down = oldDown,
                Distance = oldDistance,
                PlayType = "Auto",
                YardsGained = yards,
                YardsAtLeast = true,
                Description = $"New series · {DownText(oldDown)} & {distanceText} → 1st & 10 · >={yards} yds"
            };
            RecordPlayInternal(play, applyScore: false, autoGenerated: true);
        }
        ResetAutoDownTracking();
        Log("Series", "New Series · 1st & 10");
        Changed?.Invoke();
    }

    /// <summary>True once after New Series asked to go straight to air; the host publishes it.</summary>
    public bool TakePublishRequest() { var requested = _publishNewSeries; _publishNewSeries = false; return requested; }

    /// <summary>
    /// Set by a macro step that is not allowed to bypass Update Output. Live publishing must not
    /// move any value while this is set; the next full publish (Update Output) clears it.
    /// </summary>
    [JsonIgnore]
    public bool MacroOutputHold { get; private set; }

    /// <summary>Holds live output until the operator presses Update Output.</summary>
    public void HoldMacroOutput() => MacroOutputHold = true;

    /// <summary>Clears the hold after a full publish.</summary>
    public void ClearMacroOutputHold() => MacroOutputHold = false;
    public void SetPeriodFormat(string format) { if(format is not ("Full" or "Short" or "BeforeQ" or "Number" or "Ordinal"))return; if(State.QuarterDisplayFormat==format)return; SaveUndo("Period format"); State.QuarterDisplayFormat=format; Log("Period", $"Period display: {PeriodDisplay.Format(State)}"); Changed?.Invoke(); }
    /// <summary>Yard line is 0–50: a ball spot never goes past midfield, whichever team has it.</summary>
    public void SetFootballDistance(int yardsToGo,int? yardsToGoal=null)
    {
        if (State.SportId != "football") return;
        var oldDistance = State.YardsToGo;
        SaveUndo("Football distance"); State.FootballDownMode = FootballDownMode.Normal; State.DownPending = false; State.YardsToGo=Math.Clamp(yardsToGo,1,99); if(yardsToGoal is not null)State.YardsToGoal=Math.Clamp(yardsToGoal.Value,0,50);
        AutoDistanceAdjusted(oldDistance, State.YardsToGo);
        Log("Yards", $"{State.YardsToGo} to go, ball at {State.YardsToGoal}"); Changed?.Invoke();
    }

    /// <summary>Which team's half the ball spot is on. Deliberately independent of possession.</summary>
    public void SetBallSide(bool home)
    {
        if (State.SportId != "football" || State.BallOnHomeSide == home) return;
        SaveUndo("Ball side"); State.BallOnHomeSide = home;
        Log("Ball spot", $"Ball on {(home ? State.HomeTeam : State.AwayTeam)}'s {State.YardsToGoal}");
        Changed?.Invoke();
    }
    /// <summary>
    /// Sets the penalty box in one go. Applying the same flag twice is not an edit, so it neither
    /// logs again nor creates a second undo point.
    /// </summary>
    public void SetPenalty(bool active, string type, bool home)
    {
        // Each sport brings its own flag list; a sport with no flags (Custom) never raises one.
        var types = PenaltyTypesFor(State.SportId);
        if (types.Length == 0) return;
        type = (type ?? "").Trim();
        if (type.Length == 0) type = types[0];
        // Every flag prints in title case, whichever sport's list or old save it came from.
        type = types.FirstOrDefault(candidate => string.Equals(candidate, type, StringComparison.OrdinalIgnoreCase))
            ?? TitleCasePenalty(type);
        if (State.PenaltyActive == active && string.Equals(State.PenaltyType, type, StringComparison.Ordinal) && State.PenaltyHome == home) return;
        SaveUndo("Penalty");
        var was = State.PenaltyActive;
        State.PenaltyActive = active;
        State.PenaltyType = type;
        State.PenaltyHome = home;
        var team = home ? State.HomeTeam : State.AwayTeam;
        Log("Penalty", active ? $"{team}: {type}" : was ? "Flag cleared" : "No flag");
        Changed?.Invoke();
    }

    public void AddCard(bool home,bool red=false) { if(State.SportId!="soccer")return; SaveUndo(red?"Red card":"Yellow card"); if(red){if(home)State.HomeRedCards++;else State.AwayRedCards++;}else{if(home)State.HomeYellowCards++;else State.AwayYellowCards++;} Log("Card",$"{(home?State.HomeTeam:State.AwayTeam)} {(red?"red":"yellow")} card");Changed?.Invoke(); }
    public void BaseballBall() { if(State.SportId!="baseball")return; SaveUndo("Ball"); State.Balls++; if(State.Balls>=4){State.Balls=0;State.Strikes=0;Log("Count","Walk · count reset");}else Log("Count","Ball");Changed?.Invoke(); }
    public void BaseballStrike(bool foul=false) { if(State.SportId!="baseball")return; SaveUndo(foul?"Foul ball":"Strike"); if(!foul||State.Strikes<2)State.Strikes++; if(State.Strikes>=3){State.Outs++;State.Balls=0;State.Strikes=0;Log("Count","Strikeout · batter out");}else Log("Count",foul?"Foul ball":"Strike");Changed?.Invoke(); }
    public void BaseballOut() { if(State.SportId!="baseball")return; SaveUndo("Out"); State.Outs++; State.Balls=0; State.Strikes=0; Log("Out","Out recorded · count reset");Changed?.Invoke(); }
    public void BaseballHit(bool home) { if(State.SportId!="baseball")return; SaveUndo("Hit"); if(home)State.HomeHits++;else State.AwayHits++; State.Balls=0;State.Strikes=0;Log("Hit",$"{(home?State.HomeTeam:State.AwayTeam)} hit");Changed?.Invoke(); }
    public void Timeout(bool home) { SaveUndo("Timeout"); if (home) State.HomeTimeouts = Math.Max(0, State.HomeTimeouts - 1); else State.AwayTimeouts = Math.Max(0, State.AwayTimeouts - 1); Log("Timeout", $"{(home ? State.HomeTeam : State.AwayTeam)} timeout"); Changed?.Invoke(); }
    public void AdjustTimeouts(bool home, int delta) => SetTimeoutCount(home, (home ? State.HomeTimeouts : State.AwayTimeouts) + delta);
    public void AddFoul(bool home) { if(State.SportId!="basketball")return; SaveUndo("Foul"); if (home) State.HomeFouls++; else State.AwayFouls++; Log("Foul", $"{(home ? State.HomeTeam : State.AwayTeam)} foul"); Changed?.Invoke(); }
    public void SetShotClock(int seconds) { if(State.SportId!="basketball")return; SaveUndo("Shot clock");State.ShotClockSeconds=Math.Clamp(seconds,0,99);State.ShotClockRunning=false;_shotClockCarry=0;Log("Shot clock",$"Shot clock set to {State.ShotClockSeconds}");Changed?.Invoke(); }
    public void ToggleShotClock() { if(State.SportId!="basketball")return;Tick();SaveUndo("Shot clock");State.ShotClockRunning=!State.ShotClockRunning;_lastTick=_watch.ElapsedTicks;Log("Shot clock",State.ShotClockRunning?"Shot clock started":"Shot clock stopped");Changed?.Invoke(); }
    public void ResetShotClock(int seconds=24) { if(State.SportId!="basketball")return;SaveUndo("Shot clock reset");State.ShotClockSeconds=Math.Clamp(seconds,1,99);State.ShotClockRunning=false;_shotClockCarry=0;Log("Shot clock",$"Shot clock reset to {State.ShotClockSeconds}");Changed?.Invoke(); }
    public void AddFootballYards(bool home,int yards) { if(State.SportId!="football")return;SaveUndo("Rushing/receiving yards");if(home)State.HomeYards=Math.Max(0,State.HomeYards+yards);else State.AwayYards=Math.Max(0,State.AwayYards+yards);Log("Yards",$"{(home?State.HomeTeam:State.AwayTeam)} {yards:+#;-#;0} yards");Changed?.Invoke(); }
    public void AddTurnover(bool home) { if(State.SportId!="football")return;SaveUndo("Turnover");if(home)State.HomeTurnovers++;else State.AwayTurnovers++;Log("Turnover",$"{(home?State.HomeTeam:State.AwayTeam)} turnover");Changed?.Invoke(); }
    public void AddSoccerShot(bool home) { if(State.SportId!="soccer")return;SaveUndo("Shot");if(home)State.HomeShots++;else State.AwayShots++;Log("Shot",$"{(home?State.HomeTeam:State.AwayTeam)} shot");Changed?.Invoke(); }
    public void AddSoccerCorner(bool home) { if(State.SportId!="soccer")return;SaveUndo("Corner");if(home)State.HomeCorners++;else State.AwayCorners++;Log("Corner",$"{(home?State.HomeTeam:State.AwayTeam)} corner");Changed?.Invoke(); }

    public GameStat AddStat(string name, bool clock = false, bool countsUp = false, int startSeconds = 0, bool pinned = false, bool overrun = false, int targetSeconds = -1)
    {
        var trimmed = name.Trim();
        var existing = State.Stats.FirstOrDefault(s => string.Equals(s.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) return existing;
        SaveUndo("Stat");
        var target = clock && !countsUp && targetSeconds is >= 0 and < 86400 ? targetSeconds : -1;
        var targetAt = target >= 0 ? NextTargetAt(target, DateTime.Now) : (DateTime?)null;
        var seconds = targetAt is { } at
            ? Math.Max(0, (int)Math.Ceiling((at - DateTime.Now).TotalSeconds))
            : Math.Clamp(startSeconds, 0, 359999);
        var stat = new GameStat(Guid.NewGuid().ToString("N"), trimmed.Length == 0 ? "Stat" : trimmed,
            Pinned: pinned, IsClock: clock, ClockSeconds: seconds, ClockStartSeconds: seconds,
            ClockCountsUp: countsUp, ClockOverrun: clock && !countsUp && target < 0 && overrun,
            ClockTargetSeconds: target, ClockTargetAt: targetAt);
        State.Stats.Add(stat);
        Log("Stat", clock
            ? target >= 0
                ? $"Added clock {stat.Name} counting to {ClockFormat.FormatTimeOfDay(target)}"
                : $"Added clock {stat.Name}"
            : $"Added stat {stat.Name}");
        Changed?.Invoke(); return stat;
    }

    /// <summary>The next time of day at or after now, so a 4:30 PM timer added at 5 PM waits for tomorrow.</summary>
    static DateTime NextTargetAt(int targetSeconds, DateTime now)
    {
        var target = now.Date.AddSeconds(Math.Clamp(targetSeconds, 0, 86399));
        return target < now ? target.AddDays(1) : target;
    }

    public void RemoveStat(string id)
    {
        var stat = State.Stats.FirstOrDefault(s => s.Id == id); if (stat is null) return;
        SaveUndo("Remove stat"); State.Stats.Remove(stat); Log("Stat", $"Removed stat {stat.Name}"); Changed?.Invoke();
    }

    public void AdjustStat(string id, int delta)
    {
        var stat = State.Stats.FirstOrDefault(s => s.Id == id); if (stat is null) return;
        SaveUndo(stat.Name); var index = State.Stats.IndexOf(stat);
        if (stat.IsClock)
        {
            var floor = stat.ClockOverrun ? -359999 : 0;
            var updatedClock = stat with
            {
                ClockSeconds = Math.Clamp(stat.ClockSeconds + delta, floor, 359999),
                // A manual step is an ordinary clock again; the real-world target is cleared.
                ClockTargetSeconds = -1,
                ClockTargetAt = null
            };
            State.Stats[index] = updatedClock;
            Log(stat.Name, $"{updatedClock.Name}: {updatedClock.Display}"); Changed?.Invoke(); return;
        }
        // Stepping a stat makes it a number again, even if it was holding text.
        var updated = stat with { Value = Math.Max(0, stat.Value + delta), Text = null };
        State.Stats[index] = updated;
        Log(stat.Name, $"{updated.Name}: {updated.Display}"); Changed?.Invoke();
    }

    /// <summary>Sets a custom value to an exact number, for the typed override in the control panel.</summary>
    public void SetStat(string id, int value)
    {
        var stat = State.Stats.FirstOrDefault(s => s.Id == id); if (stat is null) return;
        var clamped = stat.IsClock && stat.ClockOverrun ? Math.Clamp(value, -359999, 359999) : Math.Max(0, value);
        if (stat.IsClock)
        {
            if (stat.ClockSeconds == clamped && !stat.HasClockTarget) return;
            SaveUndo(stat.Name); var clockIndex = State.Stats.IndexOf(stat);
            var updatedClock = stat with { ClockSeconds = clamped, Text = null, ClockTargetSeconds = -1, ClockTargetAt = null };
            State.Stats[clockIndex] = updatedClock;
            Log(stat.Name, $"{updatedClock.Name}: {updatedClock.Display}"); Changed?.Invoke(); return;
        }
        if (stat.Value == clamped && stat.IsNumber) return;
        SaveUndo(stat.Name); var index = State.Stats.IndexOf(stat);
        var updated = stat with { Value = clamped, Text = null };
        State.Stats[index] = updated;
        Log(stat.Name, $"{updated.Name}: {updated.Display}"); Changed?.Invoke();
    }

    /// <summary>
    /// Sets a custom value to whatever the operator typed. A plain number becomes the value
    /// (so the steppers keep working); anything else is stored as text and prints as-is.
    /// </summary>
    public void SetStatText(string id, string text)
    {
        var stat = State.Stats.FirstOrDefault(s => s.Id == id); if (stat is null) return;
        var trimmed = (text ?? "").Trim();
        if (stat.IsClock)
        {
            if (!ClockFormat.TryParse(trimmed, out var clockSeconds)) return;
            var floor = stat.ClockOverrun ? -359999 : 0;
            clockSeconds = Math.Clamp(clockSeconds, floor, 359999);
            if (stat.ClockSeconds == clockSeconds && !stat.HasClockTarget) return;
            SaveUndo(stat.Name); var clockIndex = State.Stats.IndexOf(stat);
            var updatedClock = stat with { ClockSeconds = clockSeconds, Text = null, ClockTargetSeconds = -1, ClockTargetAt = null };
            State.Stats[clockIndex] = updatedClock;
            Log(stat.Name, $"{stat.Name}: {updatedClock.Display}"); Changed?.Invoke(); return;
        }
        if (int.TryParse(trimmed, out var number))
        {
            number = Math.Max(0, number);
            if (stat.IsNumber && stat.Value == number) return;
            SaveUndo(stat.Name); var valueIndex = State.Stats.IndexOf(stat);
            State.Stats[valueIndex] = stat with { Value = number, Text = null };
        }
        else
        {
            if (string.Equals(stat.Text ?? stat.Display, trimmed, StringComparison.Ordinal)) return;
            SaveUndo(stat.Name); var textIndex = State.Stats.IndexOf(stat);
            State.Stats[textIndex] = stat with { Text = trimmed };
        }
        Log(stat.Name, $"{stat.Name}: {trimmed}"); Changed?.Invoke();
    }

    /// <summary>Pins a custom value to the first page of the console card, or lets it flow again.</summary>
    public void SetStatPinned(string id, bool pinned)
    {
        var stat = State.Stats.FirstOrDefault(s => s.Id == id); if (stat is null || stat.Pinned == pinned) return;
        var index = State.Stats.IndexOf(stat);
        State.Stats[index] = stat with { Pinned = pinned };
        Changed?.Invoke();
    }

    /// <summary>Starts or stops one custom clock. The clock keeps its own displayed value.</summary>
    public void ToggleStatClock(string id)
    {
        var stat = State.Stats.FirstOrDefault(s => s.Id == id); if (stat is null || !stat.IsClock) return;
        // Apply any elapsed whole seconds before reading the value, so stopping a running clock
        // does not put back the second that just ticked away.
        Tick();
        stat = State.Stats.FirstOrDefault(s => s.Id == id);
        if (stat is null) return;
        SaveUndo($"{stat.Name} clock"); var index = State.Stats.IndexOf(stat);
        // Starting an expired count-down clock reloads it, just like the game and play clocks. An
        // overrun clock keeps its negative reading and continues down from where it stopped.
        var seconds = stat.ClockCountsUp || !stat.ClockOverrun ? Math.Max(0, stat.ClockSeconds) : stat.ClockSeconds;
        if (!stat.ClockRunning && !stat.ClockCountsUp && !stat.ClockOverrun && seconds == 0) seconds = Math.Max(1, stat.ClockStartSeconds);
        DateTime? targetAt = stat.ClockTargetAt;
        if (!stat.ClockRunning && stat.HasClockTarget)
        {
            // Starting a target timer re-arms the next occurrence, so a 4:30 PM timer started at
            // 5 PM counts to tomorrow's 4:30 PM instead of sitting at 0:00.
            targetAt = stat.ClockTargetAt is { } at && at > DateTime.Now
                ? at
                : NextTargetAt(stat.ClockTargetSeconds, DateTime.Now);
            seconds = Math.Max(0, (int)Math.Ceiling((targetAt.Value - DateTime.Now).TotalSeconds));
        }
        var updated = stat with { ClockRunning = !stat.ClockRunning, ClockSeconds = seconds, ClockTargetAt = targetAt };
        State.Stats[index] = updated;
        _lastTick = _watch.ElapsedTicks;
        Log(stat.Name, updated.ClockRunning ? $"{updated.Name} clock started at {updated.Display}" : $"{updated.Name} clock stopped at {updated.Display}");
        Changed?.Invoke();
    }

    /// <summary>Sets a custom clock to an exact time, in seconds.</summary>
    public void SetStatClock(string id, int seconds)
    {
        var stat = State.Stats.FirstOrDefault(s => s.Id == id); if (stat is null || !stat.IsClock) return;
        seconds = Math.Clamp(seconds, stat.ClockOverrun ? -359999 : 0, 359999);
        if (stat.ClockSeconds == seconds && !stat.HasClockTarget) return;
        SaveUndo($"{stat.Name} clock"); var index = State.Stats.IndexOf(stat);
        State.Stats[index] = stat with { ClockSeconds = seconds, Text = null, ClockTargetSeconds = -1, ClockTargetAt = null };
        Changed?.Invoke();
    }

    /// <summary>Returns a custom clock to the time it was created with and stops it.</summary>
    public void ResetStatClock(string id)
    {
        var stat = State.Stats.FirstOrDefault(s => s.Id == id); if (stat is null || !stat.IsClock) return;
        SaveUndo($"{stat.Name} clock reset"); var index = State.Stats.IndexOf(stat);
        if (stat.HasClockTarget)
        {
            var targetAt = NextTargetAt(stat.ClockTargetSeconds, DateTime.Now);
            var remaining = Math.Max(0, (int)Math.Ceiling((targetAt - DateTime.Now).TotalSeconds));
            State.Stats[index] = stat with
            {
                ClockSeconds = remaining,
                ClockStartSeconds = remaining,
                ClockRunning = false,
                ClockTargetAt = targetAt,
                Text = null
            };
            _statClockCarry = 0;
            Log(stat.Name, $"{stat.Name} clock reset to count to {ClockFormat.FormatTimeOfDay(stat.ClockTargetSeconds)}");
            Changed?.Invoke();
            return;
        }
        State.Stats[index] = stat with
        {
            ClockSeconds = stat.ClockStartSeconds,
            ClockRunning = false,
            Text = null
        };
        _statClockCarry = 0;
        Log(stat.Name, $"{stat.Name} clock reset to {ClockFormat.Format(stat.ClockStartSeconds)}");
        Changed?.Invoke();
    }

    public bool Undo()
    {
        if (_undo.Count == 0) return false;
        var snapshot = _undo.Pop();
        // The state being left behind is what Redo returns to, under the same action name.
        _redo.Push(new GameSnapshot(CloneState(), snapshot.Label, snapshot.RosterId,
            snapshot.RosterId.Length == 0 ? "" : RosterJson(snapshot.RosterId)));
        RestoreRoster(snapshot);
        var liveAnalytics = EnsureAnalytics();
        State = snapshot.State;
        State.Analytics ??= new GameAnalytics();
        State.Analytics.Normalize();
        // Undoing a score removes the score/timeline entry but possession time keeps running:
        // the clock did not stop because the operator stepped back.
        State.Analytics.SyncPossessionFrom(liveAnalytics);
        ResetAutoDownTracking();
        ResetClockCarries(); _lastTick = _watch.ElapsedTicks; Log("Undo", $"Undid {snapshot.Label}"); Changed?.Invoke(); return true;
    }

    /// <summary>
    /// Takes the game back to the last time it was still live. Ending a game is recorded more than
    /// once — the clock expiring marks it final on its own, and the operator's End Game settles the
    /// record after that — so a single step back can land on a snapshot that is already final, with
    /// the clocks stopped and the result applied. This walks past those and restores the last state
    /// before the end, so an accidental End Game really gives the game back.
    /// </summary>
    public bool UndoEndGame()
    {
        var ended = new List<GameSnapshot>();
        GameSnapshot? target = null;
        while (_undo.Count > 0)
        {
            var candidate = _undo.Pop();
            if (!candidate.State.GameEnded)
            {
                target = candidate;
                break;
            }
            ended.Add(candidate);
        }
        if (target is null)
        {
            for (var index = ended.Count - 1; index >= 0; index--) _undo.Push(ended[index]);
            // No live step to go back to — a game loaded at its final has no history at all — so the
            // final comes off where it stands. The score, clocks, period, down and distance are the
            // operator's own last state and are left exactly as they are.
            if (!State.GameEnded) return false;
            SaveUndo("End game");
            State.GameEnded = false;
            State.RecordSettled = false;
            if (State.ClockMessage == GameClockMessage.Final) State.ClockMessage = GameClockMessage.Clock;
            Log("Game", "End game undone · the game is live again");
            Changed?.Invoke();
            return true;
        }
        // Redo re-ends the game from where the operator is now; the final states walked past are
        // not worth putting back a step at a time.
        _redo.Push(new GameSnapshot(CloneState(), "End game"));
        var liveAnalyticsEnd = EnsureAnalytics();
        State = target.State;
        State.Analytics ??= new GameAnalytics();
        State.Analytics.Normalize();
        State.Analytics.SyncPossessionFrom(liveAnalyticsEnd);
        ResetAutoDownTracking();
        // A step saved while the game was being ended still counts as live, but the clock must not
        // stay on Final with a live game under it.
        State.GameEnded = false;
        if (State.ClockMessage == GameClockMessage.Final) State.ClockMessage = GameClockMessage.Clock;
        ResetClockCarries();
        _lastTick = _watch.ElapsedTicks;
        Log("Undo", $"Undid {target.Label} · the game is live again");
        Changed?.Invoke();
        return true;
    }

    /// <summary>Puts back the action the last Undo took away, without touching anything else.</summary>
    public bool Redo()
    {
        if (_redo.Count == 0) return false;
        var snapshot = _redo.Pop();
        _undo.Push(new GameSnapshot(CloneState(), snapshot.Label, snapshot.RosterId,
            snapshot.RosterId.Length == 0 ? "" : RosterJson(snapshot.RosterId)));
        RestoreRoster(snapshot);
        var liveAnalyticsRedo = EnsureAnalytics();
        State = snapshot.State;
        State.Analytics ??= new GameAnalytics();
        State.Analytics.Normalize();
        State.Analytics.SyncPossessionFrom(liveAnalyticsRedo);
        ResetAutoDownTracking();
        ResetClockCarries(); _lastTick = _watch.ElapsedTicks; Log("Redo", $"Redid {snapshot.Label}"); Changed?.Invoke(); return true;
    }

    /// <summary>
    /// Records an undo point that also carries the roster it is about to edit, so Undo puts a
    /// player's stat back instead of only rewinding the game around it. Roster data lives outside
    /// the game state, which is why an ordinary snapshot cannot restore it.
    /// </summary>
    public void SaveRosterUndo(string label, Roster roster)
    {
        _redo.Clear();
        _undo.Push(new GameSnapshot(CloneState(), label, roster.Id,
            JsonSerializer.Serialize(roster, JsonOptions)));
        if (_undo.Count > 100)
        {
            var keep = _undo.Reverse().TakeLast(100).ToArray();
            _undo.Clear();
            foreach (var item in keep) _undo.Push(item);
        }
    }

    static string RosterJson(string rosterId) =>
        RosterStore.Book.Find(rosterId) is { } roster ? JsonSerializer.Serialize(roster, JsonOptions) : "";

    static void RestoreRoster(GameSnapshot snapshot)
    {
        if (snapshot.RosterId.Length == 0 || snapshot.RosterJson.Length == 0) return;
        try
        {
            var restored = JsonSerializer.Deserialize<Roster>(snapshot.RosterJson, JsonOptions);
            if (restored is null) return;
            var book = RosterStore.Book;
            var index = book.Rosters.FindIndex(roster => roster.Id == restored.Id);
            if (index < 0) book.Rosters.Add(restored); else book.Rosters[index] = restored;
            RosterStore.Save();
        }
        catch { }
    }

    // ---------- rosters ----------

    /// <summary>Chooses which roster a side draws from. The current player is kept when it exists there.</summary>
    public void AssignRoster(bool home, string? rosterId)
    {
        if ((home ? State.HomeRosterId : State.AwayRosterId) == rosterId) return;
        SaveUndo(home ? "Home roster" : "Visitors roster");
        if (home) State.HomeRosterId = rosterId; else State.AwayRosterId = rosterId;
        // A roster on its own never puts a name on the graphic: the operator selects the player they
        // want, so assigning a roster cannot print a stranger by accident. A player who is already
        // on air stays on air when the new roster also holds them.
        var roster = RosterStore.Book.Find(rosterId);
        var previous = home ? State.HomePlayer : State.AwayPlayer;
        var player = roster?.Find(previous?.PlayerId);
        if (home) State.HomePlayerCleared = player is null; else State.AwayPlayerCleared = player is null;
        ApplySelected(home, roster, player);
        Log("Roster", roster is null
            ? $"{(home ? State.HomeTeam : State.AwayTeam)} has no roster"
            : $"{(home ? State.HomeTeam : State.AwayTeam)} roster: {roster.Name}");
        Changed?.Invoke();
    }

    /// <summary>Puts one player on the graphic. Every "selected player" binding follows it.</summary>
    public void SelectPlayer(bool home, string? playerId)
    {
        var roster = RosterStore.Book.Find(home ? State.HomeRosterId : State.AwayRosterId);
        var player = roster?.Find(playerId);
        if (player is null) return;
        if ((home ? State.HomePlayer : State.AwayPlayer)?.PlayerId == player.Id && !(home ? State.HomePlayerCleared : State.AwayPlayerCleared)) return;
        SaveUndo("Selected player");
        if (home) State.HomePlayerCleared = false; else State.AwayPlayerCleared = false;
        // Choosing who is on the graphic is an explicit cue, so it releases anything that was
        // waiting for Update Output for that side.
        if (home) State.HomePlayerPending = null; else State.AwayPlayerPending = null;
        ApplySelected(home, roster, player);
        Log("Player", $"{(home ? State.HomeTeam : State.AwayTeam)}: {player.Record}");
        Changed?.Invoke();
    }

    /// <summary>
    /// Takes the player off the graphic for one side, so a player element prints nothing. The
    /// choice survives roster edits and saving, until a player is selected again.
    /// </summary>
    public void ClearSelectedPlayer(bool home)
    {
        if ((home ? State.HomePlayerCleared : State.AwayPlayerCleared) && (home ? State.HomePlayer : State.AwayPlayer) is null) return;
        SaveUndo("Selected player");
        if (home) State.HomePlayerCleared = true; else State.AwayPlayerCleared = true;
        if (home) State.HomePlayerPending = null; else State.AwayPlayerPending = null;
        ApplySelected(home, null, null);
        Log("Player", $"{(home ? State.HomeTeam : State.AwayTeam)}: no player on the graphic");
        Changed?.Invoke();
    }

    /// <summary>
    /// Re-reads both selected players from the library, so an edited name, number or stat reaches
    /// the graphic without reselecting the player. Silent: callers announce the change they made.
    /// </summary>
    public void RefreshSelectedPlayers()
    {
        ResolveSelected(true);
        ResolveSelected(false);
    }

    /// <summary>Re-reads one side's selected player from the library, keeping the same player by id.</summary>
    void ResolveSelected(bool home)
    {
        var rosterId = home ? State.HomeRosterId : State.AwayRosterId;
        if (string.IsNullOrWhiteSpace(rosterId)) { ApplySelected(home, null, null); return; }
        var roster = RosterStore.Book.Find(rosterId);
        // A game opened where the roster library is missing keeps the player it carries, so the
        // graphic never goes blank just because the library moved with someone else.
        if (roster is null) return;
        // No player on the graphic is a normal state, not an empty slot to fill in: a side shows a
        // player only after the operator selected one for it.
        if (home ? State.HomePlayerCleared : State.AwayPlayerCleared) { ApplySelected(home, roster, null); return; }
        var current = home ? State.HomePlayer : State.AwayPlayer;
        var player = roster.Find(current?.PlayerId);
        ApplySelected(home, roster, player);
    }

    /// <summary>Copies the roster entry into the game state. A null player clears the selection.</summary>
    void ApplySelected(bool home, Roster? roster, RosterPlayer? player)
    {
        var snapshot = roster is not null && player is not null ? SelectedPlayer.From(roster, player) : null;
        if (home) State.HomePlayer = snapshot; else State.AwayPlayer = snapshot;
    }

    /// <summary>Re-resolves the selected player after the roster was edited, keeping the game on air.</summary>
    /// <param name="publish">False stages the new numbers for Update Output instead of putting them
    /// on the graphic at once.</param>
    public void ReloadSelectedPlayer(bool home, bool publish = true)
    {
        if (publish)
        {
            // ResolveSelected also honours "No player", so a roster edit cannot put a cleared
            // player back on the graphic.
            ResolveSelected(home);
            if (home) State.HomePlayerPending = null; else State.AwayPlayerPending = null;
        }
        else
        {
            var roster = RosterStore.Book.Find(home ? State.HomeRosterId : State.AwayRosterId);
            var current = home ? State.HomePlayer : State.AwayPlayer;
            var player = roster?.Find(current?.PlayerId);
            var snapshot = roster is not null && player is not null ? SelectedPlayer.From(roster, player) : null;
            // The program preview paints the working state, so the edit shows there at once. The
            // pending marker keeps the live tick from sending it to the audience until Update Output.
            if (home) { State.HomePlayer = snapshot; State.HomePlayerPending = snapshot; }
            else { State.AwayPlayer = snapshot; State.AwayPlayerPending = snapshot; }
        }
        Changed?.Invoke();
    }

    /// <summary>Puts a staged player reading on the graphic. Update Output calls this.</summary>
    public bool PublishStagedPlayers()
    {
        var changed = false;
        if (State.HomePlayerPending is { } home) { State.HomePlayer = home; State.HomePlayerPending = null; changed = true; }
        if (State.AwayPlayerPending is { } away) { State.AwayPlayer = away; State.AwayPlayerPending = null; changed = true; }
        if (changed) Changed?.Invoke();
        return changed;
    }

    /// <summary>Replaces the saved macro buttons without adding an undo point for every keystroke.</summary>
    public void StoreMacros(IEnumerable<SavedMacro> macros, int? pageCount = null)
    {
        // Normalise the copies on the way in: a step's text, color or page is cleaned once here,
        // so the file the operator saves is already the one that will be read back.
        var next = macros.Where(macro => macro is not null).Select(macro => macro.Copy()).ToList();
        foreach (var macro in next) macro.Normalize();
        var pages = pageCount is int count ? Math.Clamp(count, 1, 99) : State.MacroPages;
        // A save that changes nothing must not fill the undo history with empty steps.
        if (JsonSerializer.Serialize(next) != JsonSerializer.Serialize(State.Macros) || pages != State.MacroPages)
            SaveUndo("Macro board");
        State.Macros = next;
        State.MacroPages = pages;
        Changed?.Invoke();
    }

    /// <summary>Saves the operator's page names, so pages read as show sections rather than numbers.</summary>
    public void StorePageNames(IEnumerable<string> names)
    {
        var next = names.Select(name => (name ?? "").Trim()).Take(99).ToList();
        if (JsonSerializer.Serialize(next) == JsonSerializer.Serialize(State.MacroPageNames)) return;
        SaveUndo("Page names");
        State.MacroPageNames = next;
        Changed?.Invoke();
    }

    /// <summary>Saves the practice plan and the segment the timer rests on.</summary>
    public void StorePractice(IEnumerable<PracticeSegment> segments, int? index = null)
    {
        var next = segments.Where(segment => segment is not null).Select(segment => segment.Copy()).Take(40).ToList();
        foreach (var segment in next) segment.Normalize();
        var at = Math.Clamp(index ?? State.PracticeIndex, 0, Math.Max(0, next.Count - 1));
        if (JsonSerializer.Serialize(next) == JsonSerializer.Serialize(State.PracticeSegments) && at == State.PracticeIndex) return;
        SaveUndo("Practice plan");
        State.PracticeSegments = next;
        State.PracticeIndex = at;
        Changed?.Invoke();
    }

    /// <summary>Swaps home and visitors everywhere: names, colors, logos and records.</summary>
    public void SwapTeamIdentities()
    {
        SaveUndo("Team identities");
        TeamIdentities.Swap(State);
        Log("Team", "Swapped the home and visitors identity");
        Changed?.Invoke();
    }

    public void ResetGame()
    {
        SaveUndo("Game reset"); var home = State.HomeTeam; var away = State.AwayTeam; var id = State.SportId;
        NewGame(id); State.HomeTeam = home; State.AwayTeam = away; State.HomeAbbreviation = Abbreviate(home); State.AwayAbbreviation = Abbreviate(away);
        Log("Game", "Game reset"); Changed?.Invoke();
    }

    /// <summary>
    /// Writes the game, and — when a design is supplied — every display and layout with it, so the
    /// show reopens on the same screens. A plain call writes just the game state, which is what the
    /// suites and the older tooling expect.
    /// </summary>
    public void Save(string path, ScorebugDocument? design = null, VenueState? venue = null)
    {
        Tick(); State.SavedAt = DateTimeOffset.Now; var json = GameFiles.Serialize(State, design, venue);
        var full = Path.GetFullPath(path); Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temporary = full + ".tmp"; File.WriteAllText(temporary, json); File.Move(temporary, full, true);
    }

    /// <summary>
    /// Reads a game and returns the design it carried, or null for a file written before designs
    /// were saved with the game (the current scorebug then stays put).
    /// </summary>
    public ScorebugDocument? Load(string path) => Load(path, out _);

    /// <summary>
    /// Reads a game and hands back the venue a current file carries, or null for a file written
    /// before the venue travelled with the game.
    /// </summary>
    public ScorebugDocument? Load(string path, out VenueState? venue)
    {
        var document = GameFiles.ReadDocument(path);
        venue = document.Venue;
        var game = document.Game ?? new GameState();
        var design = document.Design;
        State = game;
        // A file written before cloud feeds existed gets an id the first time it is opened.
        if (string.IsNullOrWhiteSpace(State.GameId)) State.GameId = Guid.NewGuid().ToString("N");
        // Older saves simply have no name; normalize hand-edited files as well.
        State.GameName = (State.GameName ?? "").Trim();
        if (State.GameName.Length > 120) State.GameName = State.GameName[..120];
        // Older saves could hold a spot past midfield; bring it back into the 0–50 range.
        State.YardsToGoal = Math.Clamp(State.YardsToGoal, 0, 50);
        NormalizeFootballTimeouts();
        // A flag saved in sentence case prints in title case like the sport's own list.
        State.PenaltyType = string.IsNullOrWhiteSpace(State.PenaltyType)
            ? TitleCasePenalty("Holding")
            : TitleCasePenalty(State.PenaltyType);
        // A file written before sport values existed keeps the current profile's control list, so
        // the console still has balls, bases and power play to work with.
        State.SportValues ??= new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        State.Macros ??= [];
        foreach (var macro in State.Macros) macro.Normalize();
        PracticePlans.Normalize(State);
        // Older saves have no page count; make room for every page a saved macro already names.
        State.MacroPages = Math.Clamp(State.MacroPages, 1, 99);
        if (State.Macros.Count > 0)
            State.MacroPages = Math.Max(State.MacroPages, State.Macros.Max(macro => macro.Page) + 1);
        State.Controls ??= [];
        if (State.Controls.Count == 0)
            State.Controls = (Sports.Find(State.SportId)?.Controls ?? []).Select(c => c with { }).ToList();
        State.Analytics ??= new GameAnalytics();
        State.Analytics.Normalize();
        ResetAutoDownTracking();
        // Roster edits made since the file was written still reach the graphic on load.
        RefreshSelectedPlayers();
        _undo.Clear(); _redo.Clear(); ResetClockCarries(); _lastTick = _watch.ElapsedTicks; Changed?.Invoke();
        return design;
    }

    /// <summary>
    /// True when the game holds values that only mean something for the sport being played — a
    /// count, power play, bases, wickets, cards. Switching sport starts a new game, so the operator
    /// is warned that these are about to be cleared rather than losing them silently.
    /// </summary>
    public bool HasSportSpecificData()
    {
        if (State.Controls.Any(control => SportValues.Read(State, control.Id) != control.Default)) return true;
        return State.Balls != 0 || State.Strikes != 0 || State.Outs != 0
            || State.HomeFouls != 0 || State.AwayFouls != 0
            || State.HomeHits != 0 || State.AwayHits != 0
            || State.HomeShots != 0 || State.AwayShots != 0
            || State.HomeCorners != 0 || State.AwayCorners != 0
            || State.HomeYellowCards != 0 || State.AwayYellowCards != 0
            || State.HomeRedCards != 0 || State.AwayRedCards != 0;
    }

    /// <summary>
    /// Everything that is staged until Update Output is pressed. Score and the running clocks are
    /// deliberately excluded: those publish live, so they never mark the output as out of date.
    /// </summary>
    public static string StagedSignature(GameState s) => string.Join('|',
        s.SportId,
        s.Period, s.TotalPeriods, s.PeriodLabel, s.QuarterDisplayFormat,
        s.HomeMascot, s.AwayMascot,
        s.HomeTimeouts, s.AwayTimeouts, s.HomeFouls, s.AwayFouls, s.HomePossession,
        // The down number may go live ahead of the rest, but the Yards/Goal/PAT choice is part of
        // the staged down-and-distance line and must wait for Update Output.
        s.Down, s.FootballDownMode, s.YardsToGo, s.YardsToGoal, s.BallOnHomeSide,
        s.HomeYellowCards, s.AwayYellowCards, s.HomeRedCards, s.AwayRedCards,
        s.PenaltyActive, s.PenaltyType, s.PenaltyHome, s.DownPending,
        s.Balls, s.Strikes, s.Outs, s.HomeHits, s.AwayHits,
        s.HomeYards, s.AwayYards, s.HomeTurnovers, s.AwayTurnovers,
        s.HomeShots, s.AwayShots, s.HomeCorners, s.AwayCorners,
        string.Join(",", s.Controls.Select(c => $"{c.Id}={SportValues.Read(s, c.Id)}")),
        string.Join(",", s.Stats.Select(x => $"{x.Name}={x.Display}")),
        // A roster stat edit waits for Update Output, so it belongs to the staged reading.
        PlayerSignature(s.HomePlayerPending), PlayerSignature(s.AwayPlayerPending));

    /// <summary>What the graphic reads from a selected player, compared by the live publish.</summary>
    public static string PlayerSignature(SelectedPlayer? player) => player is null
        ? "-"
        // The class is part of the reading, so a class-only edit repaints the graphic.
        : $"{player.PlayerId}:{player.Number}:{player.Name}:{player.Position}:{player.Class}:" +
          string.Join(",", player.Stats.Select(x => $"{x.Name}={x.Display}"));

    /// <summary>
    /// Applies a partial reading from a scoreboard controller. Hardware input is live, so it does
    /// not create undo points, and clock-only frames do not flood the event log. Score, period and
    /// possession changes are logged once each.
    /// </summary>
    public bool ApplyHardwareSnapshot(DeviceSnapshot snapshot)
    {
        var changed = false;
        var notable = false;

        void SetScore(bool home, int? value)
        {
            if (value is not int next) return;
            next = Math.Max(0, next);
            if (home ? State.HomeScore == next : State.AwayScore == next) return;
            var before = home ? State.HomeScore : State.AwayScore;
            if (home) State.HomeScore = next; else State.AwayScore = next;
            State.LastScoreAmount = next - before;
            State.LastScoreHome = home;
            State.LastScoreSequence++;
            changed = notable = true;
        }

        SetScore(true, snapshot.HomeScore);
        SetScore(false, snapshot.AwayScore);

        if (snapshot.ClockSeconds is int clock && clock >= 0 && State.ClockSeconds != clock)
        {
            State.ClockSeconds = clock;
            changed = true;
        }
        if (snapshot.ClockRunning is bool running && State.ClockRunning != running)
        {
            State.ClockRunning = running;
            changed = true;
        }
        if (snapshot.Period is int period)
        {
            period = Math.Clamp(period, 1, 99);
            if (State.Period != period) { State.Period = period; changed = notable = true; }
        }
        if (snapshot.HomeTimeouts is int homeTimeouts)
        {
            homeTimeouts = Math.Clamp(homeTimeouts, 0, 99);
            if (State.HomeTimeouts != homeTimeouts) { State.HomeTimeouts = homeTimeouts; changed = notable = true; }
        }
        if (snapshot.AwayTimeouts is int awayTimeouts)
        {
            awayTimeouts = Math.Clamp(awayTimeouts, 0, 99);
            if (State.AwayTimeouts != awayTimeouts) { State.AwayTimeouts = awayTimeouts; changed = notable = true; }
        }
        var incomingDown = snapshot.Down is int rawDown ? Math.Clamp(rawDown, 1, 4) : (int?)null;
        var incomingYards = snapshot.YardsToGo is int rawYards ? Math.Clamp(rawYards, 1, 99) : (int?)null;
        var incomingBallOn = snapshot.BallOn is int rawBallOn ? Math.Clamp(rawBallOn, 0, 50) : (int?)null;
        var incomingPossession = snapshot.HomePossession;
        var staleHardwareDown = false;
        if (_staleHardwareDown is { } stale
            && (incomingDown is not null || incomingYards is not null || incomingBallOn is not null || incomingPossession is not null))
        {
            if ((incomingDown is null || incomingDown.Value == stale.Down)
                && (incomingYards is null || incomingYards.Value == stale.YardsToGo)
                && (incomingBallOn is null || incomingBallOn.Value == stale.BallOn)
                && (incomingPossession is null || incomingPossession.Value == stale.HomePossession))
                staleHardwareDown = true;
            else
                _staleHardwareDown = null;
        }
        if (!staleHardwareDown && snapshot.HomePossession is bool possession && State.HomePossession != possession)
        {
            State.HomePossession = possession;
            changed = notable = true;
        }
        if (!staleHardwareDown && incomingDown is int down)
        {
            if (State.Down != down) { State.Down = down; changed = true; }
        }
        if (!staleHardwareDown && incomingYards is int yardsToGo)
        {
            if (State.YardsToGo != yardsToGo) { State.YardsToGo = yardsToGo; changed = true; }
        }
        if (!staleHardwareDown && incomingBallOn is int ballOn)
        {
            if (State.YardsToGoal != ballOn) { State.YardsToGoal = ballOn; changed = true; }
        }
        if (snapshot.ShotClockSeconds is int shotClock)
        {
            shotClock = Math.Clamp(shotClock, 0, 99);
            if (State.ShotClockSeconds != shotClock) { State.ShotClockSeconds = shotClock; changed = true; }
        }
        if (snapshot.ShotClockRunning is bool shotRunning && State.ShotClockRunning != shotRunning)
        {
            State.ShotClockRunning = shotRunning;
            changed = true;
        }
        if (snapshot.PlayClockSeconds is int playClock)
        {
            playClock = Math.Clamp(playClock, 0, 99);
            if (State.PlayClockSeconds != playClock) { State.PlayClockSeconds = playClock; changed = true; }
        }
        if (snapshot.PlayClockRunning is bool playRunning && State.PlayClockRunning != playRunning)
        {
            State.PlayClockRunning = playRunning;
            changed = true;
        }
        if (snapshot.HomeFouls is int homeFouls)
        {
            homeFouls = Math.Max(0, homeFouls);
            if (State.HomeFouls != homeFouls) { State.HomeFouls = homeFouls; changed = true; }
        }
        if (snapshot.AwayFouls is int awayFouls)
        {
            awayFouls = Math.Max(0, awayFouls);
            if (State.AwayFouls != awayFouls) { State.AwayFouls = awayFouls; changed = true; }
        }
        if (snapshot.Balls is int balls)
        {
            balls = Math.Clamp(balls, 0, 3);
            if (State.Balls != balls) { State.Balls = balls; changed = true; }
        }
        if (snapshot.Strikes is int strikes)
        {
            strikes = Math.Clamp(strikes, 0, 2);
            if (State.Strikes != strikes) { State.Strikes = strikes; changed = true; }
        }
        if (snapshot.Outs is int outs)
        {
            outs = Math.Clamp(outs, 0, 2);
            if (State.Outs != outs) { State.Outs = outs; changed = true; }
        }

        // Hardware owns the clock, score and period. A software Final, End of Reg. or Halftime
        // message must not survive a controller frame that carries live values, or the graphic
        // would keep showing the software word while the hardware clock runs underneath it.
        var hardwareLive = snapshot.ClockSeconds is not null || snapshot.ClockRunning is not null
            || snapshot.HomeScore is not null || snapshot.AwayScore is not null || snapshot.Period is not null;
        if (hardwareLive && State.ClockMessage != GameClockMessage.Clock)
        {
            State.ClockMessage = GameClockMessage.Clock;
            changed = true;
        }
        if (!changed) return false;
        if (notable)
            Log("Hardware", $"{snapshot.Source ?? "Controller"}: {State.AwayAbbreviation} {State.AwayScore} · {State.HomeAbbreviation} {State.HomeScore} · {FormatClock(State.ClockSeconds)} · {PeriodDisplay.Format(State)}");
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Copies the fields a hardware controller owns onto the published copy. Unlike
    /// <see cref="UpdateLiveScoreClock"/>, this carries sport-specific values such as down and
    /// distance, so a controller's data reaches the audience without an Update Output press.
    /// </summary>
    public bool UpdateLiveController(GameState source)
    {
        if (State.HomeScore == source.HomeScore && State.AwayScore == source.AwayScore
            && State.ClockSeconds == source.ClockSeconds && State.ClockRunning == source.ClockRunning
            && State.Period == source.Period && State.HomeTimeouts == source.HomeTimeouts
            && State.AwayTimeouts == source.AwayTimeouts && State.HomePossession == source.HomePossession
            && State.Down == source.Down && State.YardsToGo == source.YardsToGo
            && State.FootballDownMode == source.FootballDownMode && State.ClockMessage == source.ClockMessage
            && State.HomeRanking == source.HomeRanking && State.AwayRanking == source.AwayRanking
            && State.HomeDivisionRecord == source.HomeDivisionRecord && State.AwayDivisionRecord == source.AwayDivisionRecord
            && State.DivisionGame == source.DivisionGame
            && State.YardsToGoal == source.YardsToGoal && State.BallOnHomeSide == source.BallOnHomeSide
            && State.ShotClockSeconds == source.ShotClockSeconds && State.ShotClockRunning == source.ShotClockRunning
            && State.PlayClockSeconds == source.PlayClockSeconds && State.PlayClockRunning == source.PlayClockRunning
            && State.TimeoutClockSeconds == source.TimeoutClockSeconds
            && State.TimeoutClockRunning == source.TimeoutClockRunning
            && State.HomeFouls == source.HomeFouls && State.AwayFouls == source.AwayFouls
            && State.Balls == source.Balls && State.Strikes == source.Strikes && State.Outs == source.Outs) return false;
        State.HomeScore = source.HomeScore; State.AwayScore = source.AwayScore;
        State.ClockSeconds = source.ClockSeconds; State.ClockRunning = source.ClockRunning;
        State.Period = source.Period; State.HomeTimeouts = source.HomeTimeouts;
        State.AwayTimeouts = source.AwayTimeouts; State.HomePossession = source.HomePossession;
        State.Down = source.Down; State.YardsToGo = source.YardsToGo;
        State.FootballDownMode = source.FootballDownMode; State.ClockMessage = source.ClockMessage;
        State.HomeRanking = source.HomeRanking; State.AwayRanking = source.AwayRanking;
        State.HomeDivisionRecord = source.HomeDivisionRecord; State.AwayDivisionRecord = source.AwayDivisionRecord;
        State.DivisionGame = source.DivisionGame;
        State.YardsToGoal = source.YardsToGoal; State.BallOnHomeSide = source.BallOnHomeSide;
        State.ShotClockSeconds = source.ShotClockSeconds; State.ShotClockRunning = source.ShotClockRunning;
        State.PlayClockSeconds = source.PlayClockSeconds; State.PlayClockRunning = source.PlayClockRunning;
        State.TimeoutClockSeconds = source.TimeoutClockSeconds; State.TimeoutClockRunning = source.TimeoutClockRunning;
        State.HomeFouls = source.HomeFouls; State.AwayFouls = source.AwayFouls;
        State.Balls = source.Balls; State.Strikes = source.Strikes; State.Outs = source.Outs;
        Changed?.Invoke();
        return true;
    }

    public string ExportJson() => JsonSerializer.Serialize(State, JsonOptions);
    public GameState CloneState() => JsonSerializer.Deserialize<GameState>(JsonSerializer.Serialize(State, JsonOptions), JsonOptions)!;
    public void LoadFromState(GameState state){State=JsonSerializer.Deserialize<GameState>(JsonSerializer.Serialize(state,JsonOptions),JsonOptions)!;State.Analytics??=new GameAnalytics();State.Analytics.Normalize();NormalizeFootballTimeouts();RefreshSelectedPlayers();ResetAutoDownTracking();_undo.Clear();_redo.Clear();ResetClockCarries();_lastTick=_watch.ElapsedTicks;Changed?.Invoke();}
    public bool UpdateLiveScoreClock(GameState source)
    {
        // A roster edit waiting for Update Output is already painted in the program preview, but
        // the audience keeps the reading that was last published. The pending marker decides.
        var homePlayer = source.HomePlayerPending is not null ? State.HomePlayer : source.HomePlayer;
        var awayPlayer = source.AwayPlayerPending is not null ? State.AwayPlayer : source.AwayPlayer;
        var homeCleared = source.HomePlayerPending is not null ? State.HomePlayerCleared : source.HomePlayerCleared;
        var awayCleared = source.AwayPlayerPending is not null ? State.AwayPlayerCleared : source.AwayPlayerCleared;
        var clocksDiffer = CustomClockSignature(State) != CustomClockSignature(source);
        if (State.HomeScore == source.HomeScore && State.AwayScore == source.AwayScore &&
            State.HomeTeam == source.HomeTeam && State.AwayTeam == source.AwayTeam &&
            State.HomeAbbreviation == source.HomeAbbreviation && State.AwayAbbreviation == source.AwayAbbreviation &&
            State.HomeLogoPath == source.HomeLogoPath && State.AwayLogoPath == source.AwayLogoPath &&
            State.HomeMascot == source.HomeMascot && State.AwayMascot == source.AwayMascot &&
            State.HomeRecord == source.HomeRecord && State.AwayRecord == source.AwayRecord &&
            State.HomeDivisionRecord == source.HomeDivisionRecord && State.AwayDivisionRecord == source.AwayDivisionRecord &&
            State.HomeRanking == source.HomeRanking && State.AwayRanking == source.AwayRanking &&
            // Yards/Goal/PAT is staged with the distance, so a live publish leaves it alone.
            State.ClockMessage == source.ClockMessage &&
            State.HomePrimaryColor == source.HomePrimaryColor && State.HomeSecondaryColor == source.HomeSecondaryColor &&
            State.AwayPrimaryColor == source.AwayPrimaryColor && State.AwaySecondaryColor == source.AwaySecondaryColor &&
            State.ClockSeconds == source.ClockSeconds && State.ClockRunning == source.ClockRunning &&
            State.ClockCountsUp == source.ClockCountsUp && State.ShotClockSeconds == source.ShotClockSeconds &&
            State.ShotClockRunning == source.ShotClockRunning &&
            State.PlayClockSeconds == source.PlayClockSeconds && State.PlayClockRunning == source.PlayClockRunning &&
            State.TimeoutClockSeconds == source.TimeoutClockSeconds && State.TimeoutClockRunning == source.TimeoutClockRunning &&
            // Player data is live too: a substitution on the roster desk reprints the graphic at once.
            // A staged edit is the exception; it keeps the published reading until Update Output.
            State.HomePlayerCleared == homeCleared && State.AwayPlayerCleared == awayCleared &&
            PlayerSignature(State.HomePlayer) == PlayerSignature(homePlayer) &&
            PlayerSignature(State.AwayPlayer) == PlayerSignature(awayPlayer) &&
            // The new down goes on air at once when the preview is on; the distance waits for publish.
            (!source.DownPending || (State.Down == source.Down && State.DownPending)) && !clocksDiffer) return false;
        State.HomeScore=source.HomeScore;State.AwayScore=source.AwayScore;
        State.LastScoreAmount=source.LastScoreAmount;State.LastScoreHome=source.LastScoreHome;State.LastScoreSequence=source.LastScoreSequence;
        // A deliberate replay request travels with the live picture, so New Series animates band
        // even when it lands on the same 1st & 10 that was already showing.
        State.AnimationPulse=source.AnimationPulse;
        State.HomeTeam=source.HomeTeam;State.AwayTeam=source.AwayTeam;
        State.HomeAbbreviation=source.HomeAbbreviation;State.AwayAbbreviation=source.AwayAbbreviation;
        State.HomeLogoPath=source.HomeLogoPath;State.AwayLogoPath=source.AwayLogoPath;
        State.HomeMascot=source.HomeMascot;State.AwayMascot=source.AwayMascot;
        State.HomeRecord=source.HomeRecord;State.AwayRecord=source.AwayRecord;
        State.HomeDivisionRecord=source.HomeDivisionRecord;State.AwayDivisionRecord=source.AwayDivisionRecord;
        State.HomeRanking=source.HomeRanking;State.AwayRanking=source.AwayRanking;
        // Down may go live on its own; the down display mode waits for Update Output.
        State.ClockMessage=source.ClockMessage;
        State.HomePrimaryColor=source.HomePrimaryColor;State.HomeSecondaryColor=source.HomeSecondaryColor;
        State.AwayPrimaryColor=source.AwayPrimaryColor;State.AwaySecondaryColor=source.AwaySecondaryColor;
        State.ClockSeconds=source.ClockSeconds;State.ClockRunning=source.ClockRunning;State.ClockCountsUp=source.ClockCountsUp;
        State.ShotClockSeconds=source.ShotClockSeconds;State.ShotClockRunning=source.ShotClockRunning;
        State.PlayClockSeconds=source.PlayClockSeconds;State.PlayClockRunning=source.PlayClockRunning;
        State.TimeoutClockSeconds=source.TimeoutClockSeconds;State.TimeoutClockRunning=source.TimeoutClockRunning;
        // Live: the down changes, the distance does not; the pending flag stays until publication.
        if (source.DownPending) { State.Down=source.Down; State.DownPending=true; }
        State.HomePlayerCleared=homeCleared;State.AwayPlayerCleared=awayCleared;
        State.HomePlayer=CopyPlayer(homePlayer);State.AwayPlayer=CopyPlayer(awayPlayer);
        CopyCustomClocks(source);
        Changed?.Invoke();
        return true;
    }

    static string CustomClockSignature(GameState state) => string.Join("|",
        state.Stats.Where(stat => stat.IsClock).Select(stat =>
            $"{stat.Id}:{stat.ClockSeconds}:{stat.ClockRunning}:{stat.ClockTargetSeconds}:{stat.ClockTargetAt:O}"));

    /// <summary>Custom clocks publish live with the game clock; ordinary custom values stay staged.</summary>
    void CopyCustomClocks(GameState source)
    {
        for (var index = 0; index < State.Stats.Count; index++)
        {
            var target = State.Stats[index];
            if (!target.IsClock) continue;
            var live = source.Stats.FirstOrDefault(stat => stat.IsClock && string.Equals(stat.Id, target.Id, StringComparison.OrdinalIgnoreCase));
            if (live is null) continue;
            State.Stats[index] = target with
            {
                ClockSeconds = live.ClockSeconds,
                ClockRunning = live.ClockRunning,
                ClockTargetSeconds = live.ClockTargetSeconds,
                ClockTargetAt = live.ClockTargetAt
            };
        }
    }

    /// <summary>A detached copy of a selected player, so the two engines never share a live object.</summary>
    static SelectedPlayer? CopyPlayer(SelectedPlayer? player) => player is null
        ? null
        : JsonSerializer.Deserialize<SelectedPlayer>(JsonSerializer.Serialize(player, JsonOptions), JsonOptions)!;

    void SaveUndo(string label) { _redo.Clear(); _undo.Push(new GameSnapshot(JsonSerializer.Deserialize<GameState>(JsonSerializer.Serialize(State, JsonOptions), JsonOptions)!, label)); if (_undo.Count > 100) { var keep = _undo.Reverse().TakeLast(100).ToArray(); _undo.Clear(); foreach (var x in keep) _undo.Push(x); } }
    void Log(string type, string description)
    {
        State.Events.Add(new GameEvent(DateTimeOffset.Now, type, description, State.HomeScore, State.AwayScore));
        // Scoring, clocks, periods, possession, penalties and game state all arrive here, so this is
        // where the spine sees the console's own actions — not only the external ones that call
        // RecordEvent.
        ShowBus.Shared.Publish(ShowEventKinds.FromType(type), type, description);
    }

    /// <summary>
    /// Writes one operator-visible event to the log. Media, macro and roster actions use this so
    /// the log records the whole show, not only the values the console itself changes.
    /// </summary>
    public void RecordEvent(string type, string description)
    {
        if (string.IsNullOrWhiteSpace(description)) return;
        // The show spine sees every operator-visible event, so media, macro and roster actions reach
        // the same ordered stream as the console's own scoring and clock changes.
        Log(type, description.Trim());
        Changed?.Invoke();
    }
    static string Abbreviate(string value) => string.Concat(value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(3).Select(s => char.ToUpperInvariant(s[0])));
    /// <summary>
    /// The console and remote clocks use the familiar padded shape. A graphic's game clock chooses
    /// its own leading zero in the element properties, so two clocks on one show can print
    /// differently.
    /// </summary>
    public static string FormatClock(int seconds) => FormatClock(seconds, ClockStyle.Padded);

    /// <summary>Formats one element's clock: true keeps 09:59, false prints 9:59 and :59.</summary>
    public static string FormatClock(int seconds, bool leadingZero) =>
        FormatClock(seconds, leadingZero ? ClockStyle.Padded : ClockStyle.Compact);

    public static string FormatClock(int seconds, ClockStyle style)
    {
        seconds = Math.Max(0, seconds);
        var minutes = seconds / 60;
        var remainder = seconds % 60;
        return style == ClockStyle.Compact
            ? minutes == 0 ? $":{remainder:00}" : $"{minutes}:{remainder:00}"
            // Padded keeps the familiar two-digit minutes (09:59) but a zero minute is just
            // "0:59", not "00:59" — that is the shape the operator asked for.
            : minutes == 0 ? $"0:{remainder:00}" : $"{minutes:00}:{remainder:00}";
    }

    /// <summary>
    /// A clock with a decimal column: MM:SS.d for one decimal, MM:SS.dd for two. <paramref name="part"/>
    /// is the fraction of the current second still to play on a countdown, or already played on a
    /// count-up clock. A stopped clock sits at .0.
    /// </summary>
    public static string FormatClock(int seconds, ClockStyle style, int decimals, double part) =>
        FormatClock(seconds, style, decimals, part, countDown: false);

    /// <summary>
    /// A running clock's decimal column keeps the same whole second the no-decimal clock shows.
    /// A 59-second clock therefore reads 59.9, 59.8 … 59.0, 58.9 — turning decimals on no longer
    /// makes it jump straight to 58 while the console still says 59.
    /// </summary>
    public static string FormatClock(int seconds, ClockStyle style, int decimals, double part, bool countDown)
    {
        seconds = Math.Max(0, seconds);
        if (decimals <= 0) return FormatClock(seconds, style);
        var fraction = Math.Clamp(double.IsFinite(part) ? part : 0, 0, 1);
        return decimals == 1
            ? $"{FormatClock(seconds, style)}.{TenthDigit(fraction, countDown)}"
            : $"{FormatClock(seconds, style)}.{HundredthDigit(fraction, countDown):00}";
    }

    static int TenthDigit(double part, bool countDown = false) => countDown && part >= 1 - 1e-9
        ? 9
        : (int)Math.Floor(part * 10 + 1e-9) % 10;
    static int HundredthDigit(double part, bool countDown = false) => countDown && part >= 1 - 1e-9
        ? 99
        : (int)Math.Floor(part * 100 + 1e-9) % 100;

    /// <summary>The play clock prints as :SS, with the same whole-second decimal readout.</summary>
    public static string FormatPlayClock(int seconds, int decimals, double part, bool colon = true, bool leadingZero = false)
    {
        seconds = Math.Clamp(seconds, 0, 99);
        var fraction = Math.Clamp(double.IsFinite(part) ? part : 0, 0, 1);
        // The colon and the padding are separate choices: the colon alone prints :5, the padding
        // alone prints 05, and both print :05. Neither setting changes the other.
        var digits = leadingZero || seconds >= 10 ? seconds.ToString("00") : seconds.ToString();
        var text = colon ? $":{digits}" : digits;
        if (decimals <= 0) return text;
        return decimals == 1
            ? $"{text}.{TenthDigit(fraction, countDown: true)}"
            : $"{text}.{HundredthDigit(fraction, countDown: true):00}";
    }

    /// <summary>Which clock a decimal setting or a conditional action is aimed at.</summary>
    public static int ClampDecimals(int decimals) => Math.Clamp(decimals, 0, 2);
}
