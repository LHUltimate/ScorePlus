using System.Globalization;

namespace Scoreboard.Core;

/// <summary>One play recorded by the Game stats desk, either tracked automatically from the
/// down-and-distance controls or entered by the operator.</summary>
public sealed class GamePlayRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public long Sequence { get; set; }
    public int Period { get; set; }
    public int ClockSeconds { get; set; }
    public int Drive { get; set; }
    public bool HomeHasBall { get; set; }
    public int Down { get; set; }
    public int Distance { get; set; }
    public string PlayType { get; set; } = "";
    public int YardsGained { get; set; }
    /// <summary>True when the play gained at least <see cref="YardsGained"/> yards (for example a
    /// new-series auto play, which only knows the yards needed for the first down). Printed with ">=".</summary>
    public bool YardsAtLeast { get; set; }
    public int AirYards { get; set; }
    public int YardsAfterCatch { get; set; }
    public string PasserId { get; set; } = "";
    public string PasserName { get; set; } = "";
    public string ReceiverId { get; set; } = "";
    public string ReceiverName { get; set; } = "";
    public string RusherId { get; set; } = "";
    public string RusherName { get; set; } = "";
    public bool IsScoring { get; set; }
    public bool ScoringHome { get; set; }
    public int Points { get; set; }
    public string ScoreType { get; set; } = "";
    public string Description { get; set; } = "";
    public DateTimeOffset RecordedAt { get; set; } = DateTimeOffset.Now;
    public string ScoreEventId { get; set; } = "";

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        PlayType = (PlayType ?? "").Trim();
        PasserId = (PasserId ?? "").Trim();
        PasserName = (PasserName ?? "").Trim();
        ReceiverId = (ReceiverId ?? "").Trim();
        ReceiverName = (ReceiverName ?? "").Trim();
        RusherId = (RusherId ?? "").Trim();
        RusherName = (RusherName ?? "").Trim();
        ScoreType = (ScoreType ?? "").Trim();
        Description = (Description ?? "").Trim();
        ScoreEventId = (ScoreEventId ?? "").Trim();
        Points = Math.Max(0, Points);
        Period = Math.Max(0, Period);
        Drive = Math.Max(0, Drive);
        Down = Math.Clamp(Down, 0, 99);
        Distance = Math.Clamp(Distance, 0, 99);
        if (RecordedAt == default) RecordedAt = DateTimeOffset.Now;
    }
}

/// <summary>One entry on the scoring timeline, with the score after it happened so an undo or a
/// removed play can be reconciled against the rest of the game.</summary>
public sealed class GameScoreEvent
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public long Sequence { get; set; }
    public string PlayId { get; set; } = "";
    public int Period { get; set; }
    public int ClockSeconds { get; set; }
    public bool HomeScoring { get; set; }
    public int Points { get; set; }
    public string ScoreType { get; set; } = "";
    public string Description { get; set; } = "";
    public int HomeScoreAfter { get; set; }
    public int AwayScoreAfter { get; set; }
    public DateTimeOffset RecordedAt { get; set; } = DateTimeOffset.Now;

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        PlayId = (PlayId ?? "").Trim();
        ScoreType = (ScoreType ?? "").Trim();
        Description = (Description ?? "").Trim();
        Points = Math.Max(0, Points);
        Period = Math.Max(0, Period);
        HomeScoreAfter = Math.Max(0, HomeScoreAfter);
        AwayScoreAfter = Math.Max(0, AwayScoreAfter);
        if (RecordedAt == default) RecordedAt = DateTimeOffset.Now;
    }
}

/// <summary>One drive in the game: who had the ball, when it started and ended, and its
/// possession time, plays, yards and result. Auto tracking fills these in; the operator can edit them.</summary>
public sealed class GameDriveRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public int Sequence { get; set; }
    public bool HomeHasBall { get; set; }
    public int StartPeriod { get; set; } = 1;
    public int StartClockSeconds { get; set; }
    public int EndPeriod { get; set; } = 1;
    public int EndClockSeconds { get; set; }
    public double PossessionSeconds { get; set; }
    public int Plays { get; set; }
    public int Yards { get; set; }
    public int PassingYards { get; set; }
    public int RushingYards { get; set; }
    public string Result { get; set; } = "";
    public string Notes { get; set; } = "";
    public bool ManualEdited { get; set; }

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Id = Id.Trim();
        Sequence = Math.Max(0, Sequence);
        StartPeriod = Math.Max(1, StartPeriod);
        EndPeriod = Math.Max(1, EndPeriod);
        StartClockSeconds = Math.Max(0, StartClockSeconds);
        EndClockSeconds = Math.Max(0, EndClockSeconds);
        PossessionSeconds = double.IsFinite(PossessionSeconds) && PossessionSeconds > 0 ? PossessionSeconds : 0;
        Plays = Math.Max(0, Plays);
        Yards = Math.Max(0, Yards);
        PassingYards = Math.Max(0, PassingYards);
        RushingYards = Math.Max(0, RushingYards);
        Result = (Result ?? "").Trim();
        if (Result.Length > 80) Result = Result[..80];
        Notes = (Notes ?? "").Trim();
        if (Notes.Length > 500) Notes = Notes[..500];
    }

    public GameDriveRecord Copy()
    {
        Normalize();
        return new GameDriveRecord
        {
            Id = Id, Sequence = Sequence, HomeHasBall = HomeHasBall,
            StartPeriod = StartPeriod, StartClockSeconds = StartClockSeconds,
            EndPeriod = EndPeriod, EndClockSeconds = EndClockSeconds,
            PossessionSeconds = PossessionSeconds, Plays = Plays, Yards = Yards,
            PassingYards = PassingYards, RushingYards = RushingYards,
            Result = Result, Notes = Notes, ManualEdited = ManualEdited
        };
    }

    public override string ToString() => $"Drive {Sequence}";
}

/// <summary>Possession time for one period, split by team.</summary>
public sealed class PeriodPossessionRecord
{
    public int Period { get; set; } = 1;
    public double HomeSeconds { get; set; }
    public double AwaySeconds { get; set; }

    public void Normalize()
    {
        Period = Math.Max(1, Period);
        HomeSeconds = double.IsFinite(HomeSeconds) && HomeSeconds > 0 ? HomeSeconds : 0;
        AwaySeconds = double.IsFinite(AwaySeconds) && AwaySeconds > 0 ? AwaySeconds : 0;
    }

    public PeriodPossessionRecord Copy()
    {
        Normalize();
        return new PeriodPossessionRecord { Period = Period, HomeSeconds = HomeSeconds, AwaySeconds = AwaySeconds };
    }
}

/// <summary>The game-level stats saved with the game: drives, play counts, possession time and
/// the scoring/play history. Kept inside GameState so saves and undo snapshots carry it.</summary>
public sealed class GameAnalytics
{
    public bool AutoEnabled { get; set; } = true;
    public int CurrentDrive { get; set; }
    public int HomeDrives { get; set; }
    public int AwayDrives { get; set; }
    public int TotalPlays { get; set; }
    public int HomePlays { get; set; }
    public int AwayPlays { get; set; }
    public double HomePossessionSeconds { get; set; }
    public double AwayPossessionSeconds { get; set; }
    public double CurrentDrivePossessionSeconds { get; set; }
    public List<GamePlayRecord> Plays { get; set; } = [];
    public List<GameScoreEvent> ScoreEvents { get; set; } = [];
    public List<GameDriveRecord> Drives { get; set; } = [];
    public List<PeriodPossessionRecord> PeriodPossession { get; set; } = [];
    public long NextSequence { get; set; }

    public void Normalize()
    {
        Plays ??= [];
        ScoreEvents ??= [];
        Drives ??= [];
        PeriodPossession ??= [];
        Plays = Plays.Where(play => play is not null).ToList();
        ScoreEvents = ScoreEvents.Where(score => score is not null).ToList();
        foreach (var play in Plays) play.Normalize();
        foreach (var score in ScoreEvents) score.Normalize();
        var seenDrives = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var drives = new List<GameDriveRecord>();
        foreach (var drive in Drives.Where(drive => drive is not null))
        {
            drive.Normalize();
            if (!seenDrives.Add(drive.Id)) continue;
            drives.Add(drive);
        }
        drives.Sort((left, right) =>
        {
            var bySequence = left.Sequence.CompareTo(right.Sequence);
            return bySequence != 0 ? bySequence : string.CompareOrdinal(left.Id, right.Id);
        });
        Drives = drives.Take(200).ToList();
        var periods = new Dictionary<int, PeriodPossessionRecord>();
        foreach (var row in PeriodPossession.Where(row => row is not null))
        {
            row.Normalize();
            if (!periods.TryGetValue(row.Period, out var existing))
            {
                periods[row.Period] = new PeriodPossessionRecord
                {
                    Period = row.Period, HomeSeconds = row.HomeSeconds, AwaySeconds = row.AwaySeconds
                };
            }
            else
            {
                existing.HomeSeconds += row.HomeSeconds;
                existing.AwaySeconds += row.AwaySeconds;
            }
        }
        PeriodPossession = periods.Values.OrderBy(row => row.Period).Take(100).ToList();
        CurrentDrive = Math.Max(0, CurrentDrive);
        HomeDrives = Math.Max(0, HomeDrives);
        AwayDrives = Math.Max(0, AwayDrives);
        TotalPlays = Math.Max(0, TotalPlays);
        HomePlays = Math.Max(0, HomePlays);
        AwayPlays = Math.Max(0, AwayPlays);
        HomePossessionSeconds = SanitizeSeconds(HomePossessionSeconds);
        AwayPossessionSeconds = SanitizeSeconds(AwayPossessionSeconds);
        CurrentDrivePossessionSeconds = SanitizeSeconds(CurrentDrivePossessionSeconds);
        NextSequence = Math.Max(NextSequence, 0);
        // Keep play and score sequences ahead of anything already in the lists (hand-edited files).
        var highest = Plays.Select(play => play.Sequence).Concat(ScoreEvents.Select(score => score.Sequence)).DefaultIfEmpty(0).Max();
        if (NextSequence < highest) NextSequence = highest;
    }

    /// <summary>Adds possession time to the overall totals, the current drive and the period row.</summary>
    public void AddPossession(bool home, int period, double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0) return;
        period = Math.Max(1, period);
        if (home) HomePossessionSeconds += seconds; else AwayPossessionSeconds += seconds;
        CurrentDrivePossessionSeconds += seconds;
        var row = PeriodPossession.FirstOrDefault(p => p.Period == period);
        if (row is null)
        {
            row = new PeriodPossessionRecord { Period = period };
            PeriodPossession.Add(row);
        }
        if (home) row.HomeSeconds += seconds; else row.AwaySeconds += seconds;
    }

    /// <summary>Keeps live clock possession after undo or redo restores a snapshot.</summary>
    public void SyncPossessionFrom(GameAnalytics live)
    {
        if (live is null) return;
        HomePossessionSeconds = SanitizeSeconds(live.HomePossessionSeconds);
        AwayPossessionSeconds = SanitizeSeconds(live.AwayPossessionSeconds);
        CurrentDrivePossessionSeconds = SanitizeSeconds(live.CurrentDrivePossessionSeconds);
        PeriodPossession = (live.PeriodPossession ?? []).Where(p => p is not null).Select(p => p.Copy()).ToList();
        foreach (var liveDrive in live.Drives ?? [])
        {
            if (liveDrive is null) continue;
            var match = Drives.FirstOrDefault(d => d is not null && string.Equals(d.Id, liveDrive.Id, StringComparison.OrdinalIgnoreCase))
                ?? Drives.FirstOrDefault(d => d is not null && d.Sequence == liveDrive.Sequence && d.ManualEdited == liveDrive.ManualEdited);
            if (match is not null) match.PossessionSeconds = SanitizeSeconds(liveDrive.PossessionSeconds);
        }
    }

    static double SanitizeSeconds(double value) => double.IsFinite(value) && value > 0 ? value : 0;
}

/// <summary>A read-only calculated row for the Game stats desk (or a player's derived stats).</summary>
public sealed record CalculatedStat(string Label, string Value, string Detail = "");

/// <summary>One sport-specific scoring option offered when a play is entered by hand.</summary>
public sealed record ScoreOption(string Label, int Points, string Type);

/// <summary>Per-player totals worked out from the recorded plays, including yards after catch.</summary>
public sealed record PlayerPlaySummary(
    string PlayerId,
    string PlayerName,
    bool Home,
    int PassAttempts,
    int Completions,
    int PassingYards,
    int Receptions,
    int ReceivingYards,
    int YardsAfterCatch,
    int Carries,
    int RushingYards,
    int Touchdowns,
    double CompletionPercent,
    double YardsPerAttempt,
    double YardsPerCatch,
    double AverageYardsAfterCatch,
    double YardsPerCarry);

/// <summary>
/// Derived player stats. They are formulas over the roster's own free-form stat columns, so a
/// team only has to enter attempts and completions to see a completion percentage.
/// </summary>
public static class PlayerStatCalculator
{
    static int Stat(RosterPlayer player, params string[] names)
    {
        foreach (var name in names)
        {
            var match = player.Stats.FirstOrDefault(stat =>
                string.Equals((stat.Name ?? "").Trim(), name, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match.Value;
        }
        return 0;
    }

    static string Percent(double numerator, double denominator, int a, int b)
    {
        if (denominator <= 0) return "—";
        return $"{(numerator / denominator * 100.0).ToString("0.0", CultureInfo.InvariantCulture)}%";
    }

    static string Fraction(int a, int b) => $"{a}/{b}";
    static string Ratio(double numerator, double denominator, string format = "0.0") =>
        denominator > 0 ? (numerator / denominator).ToString(format, CultureInfo.InvariantCulture) : "—";

    public static IReadOnlyList<CalculatedStat> Derived(RosterPlayer player, string? sportId)
    {
        var rows = new List<CalculatedStat>();
        if (player is null) return rows;
        var sport = (sportId ?? "").Trim().ToLowerInvariant();

        var completions = Stat(player, "Completions");
        var attempts = Stat(player, "Attempts", "Pass attempts", "Passing attempts");
        var passingYards = Stat(player, "Passing yards", "Pass yards");
        var passingTds = Stat(player, "Passing TDs", "Passing touchdowns");
        var interceptionsThrown = Stat(player, "Interceptions thrown", "INT thrown");
        var carries = Stat(player, "Carries", "Rush attempts", "Rushing attempts");
        var rushingYards = Stat(player, "Rushing yards", "Rush yards");
        var receptions = Stat(player, "Receptions", "Catches");
        var receivingYards = Stat(player, "Receiving yards", "Rec yards");
        var yac = Stat(player, "Yards after catch", "YAC", "Yards after the catch");
        var tackles = Stat(player, "Tackles");
        var soloTackles = Stat(player, "Solo tackles");
        var assists = Stat(player, "Assists", "Assisted tackles", "Tackle assists");
        var fieldGoals = Stat(player, "Field goals", "FG made", "Field goals made");
        var fieldGoalAttempts = Stat(player, "Field goal attempts", "FG attempts", "Field goals attempted");
        var wins = Stat(player, "Wins");
        var losses = Stat(player, "Losses");

        if (sport == "football")
        {
            rows.Add(new CalculatedStat("Completion %", Percent(completions, attempts, completions, attempts), Fraction(completions, attempts)));
            rows.Add(new CalculatedStat("Yards per attempt", Ratio(passingYards, attempts), Fraction(passingYards, attempts)));
            rows.Add(new CalculatedStat("Yards per catch", Ratio(passingYards, completions), Fraction(passingYards, completions)));
            rows.Add(new CalculatedStat("Passer rating", PasserRating(completions, attempts, passingYards, passingTds, interceptionsThrown),
                attempts > 0 ? Fraction(attempts, attempts) : "0 attempts"));
            rows.Add(new CalculatedStat("Average yards after catch", Ratio(yac, receptions), Fraction(yac, receptions)));
            rows.Add(new CalculatedStat("Yards per carry", Ratio(rushingYards, carries), Fraction(rushingYards, carries)));
            rows.Add(new CalculatedStat("Yards per reception", Ratio(receivingYards, receptions), Fraction(receivingYards, receptions)));
            rows.Add(new CalculatedStat("Total tackles", tackles > 0 ? tackles.ToString(CultureInfo.InvariantCulture) : (soloTackles + assists).ToString(CultureInfo.InvariantCulture), "Tackles · solo · assists"));
            rows.Add(new CalculatedStat("Field goal %", Percent(fieldGoals, fieldGoalAttempts, fieldGoals, fieldGoalAttempts), Fraction(fieldGoals, fieldGoalAttempts)));
        }
        else if (sport == "basketball")
        {
            var fgm = Stat(player, "Field goals made", "FG made");
            var fga = Stat(player, "Field goals attempted", "FG attempts");
            var tpm = Stat(player, "3-pointers made", "3PT made");
            var tpa = Stat(player, "3-pointers attempted", "3PT attempts");
            var ftm = Stat(player, "Free throws made", "FT made");
            var fta = Stat(player, "Free throws attempted", "FT attempts");
            var points = Stat(player, "Points");
            var rebounds = Stat(player, "Rebounds");
            var steals = Stat(player, "Steals");
            var blocks = Stat(player, "Blocks");
            var assistsBasket = Stat(player, "Assists");
            var turnovers = Stat(player, "Turnovers");
            rows.Add(new CalculatedStat("Field goal %", Percent(fgm, fga, fgm, fga), Fraction(fgm, fga)));
            rows.Add(new CalculatedStat("3-point %", Percent(tpm, tpa, tpm, tpa), Fraction(tpm, tpa)));
            rows.Add(new CalculatedStat("Free throw %", Percent(ftm, fta, ftm, fta), Fraction(ftm, fta)));
            rows.Add(new CalculatedStat("Effective FG %", EffectiveFg(fgm, tpm, fga), Fraction(fgm, fga)));
            rows.Add(new CalculatedStat("True shooting %", TrueShooting(points, fga, fta), $"{points} pts · {fga} FGA · {fta} FTA"));
            rows.Add(new CalculatedStat("Points per shot", Ratio(points, fga), Fraction(points, fga)));
            rows.Add(new CalculatedStat("Assist / turnover", turnovers > 0 ? (assistsBasket / (double)turnovers).ToString("0.00", CultureInfo.InvariantCulture) : (assistsBasket > 0 ? "∞" : "—"), $"{assistsBasket} AST · {turnovers} TO"));
            rows.Add(new CalculatedStat("Stock total", (steals + blocks).ToString(CultureInfo.InvariantCulture), $"{steals} STL · {blocks} BLK"));
            rows.Add(new CalculatedStat("Rebounds", rebounds.ToString(CultureInfo.InvariantCulture)));
        }
        else if (sport == "soccer")
        {
            var goals = Stat(player, "Goals");
            var assistsSoccer = Stat(player, "Assists");
            var shots = Stat(player, "Shots");
            var onTarget = Stat(player, "Shots on target");
            var saves = Stat(player, "Saves");
            var minutes = Stat(player, "Minutes", "Minutes played");
            rows.Add(new CalculatedStat("Goals + assists", (goals + assistsSoccer).ToString(CultureInfo.InvariantCulture), $"{goals} G · {assistsSoccer} A"));
            rows.Add(new CalculatedStat("Shot accuracy", Percent(onTarget, shots, onTarget, shots), Fraction(onTarget, shots)));
            rows.Add(new CalculatedStat("Goal conversion", Percent(goals, shots, goals, shots), Fraction(goals, shots)));
            rows.Add(new CalculatedStat("Goal contribution / 90", minutes > 0 ? ((goals + assistsSoccer) * 90.0 / minutes).ToString("0.00", CultureInfo.InvariantCulture) : "—", $"{minutes} min"));
            rows.Add(new CalculatedStat("Saves per 90", minutes > 0 ? (saves * 90.0 / minutes).ToString("0.00", CultureInfo.InvariantCulture) : "—", $"{saves} saves"));
        }
        else if (sport == "hockey")
        {
            var goals = Stat(player, "Goals");
            var assistsHockey = Stat(player, "Assists");
            var shots = Stat(player, "Shots");
            var saves = Stat(player, "Saves");
            var shotsAgainst = Stat(player, "Shots against");
            rows.Add(new CalculatedStat("Points", (goals + assistsHockey).ToString(CultureInfo.InvariantCulture), $"{goals} G · {assistsHockey} A"));
            rows.Add(new CalculatedStat("Shooting %", Percent(goals, shots, goals, shots), Fraction(goals, shots)));
            rows.Add(new CalculatedStat("Save %", Percent(saves, shotsAgainst, saves, shotsAgainst), Fraction(saves, shotsAgainst)));
        }
        else if (sport == "baseball")
        {
            var atBats = Stat(player, "At bats");
            var hits = Stat(player, "Hits");
            var doubles = Stat(player, "Doubles");
            var triples = Stat(player, "Triples");
            var homers = Stat(player, "Home runs");
            var walks = Stat(player, "Walks");
            var totalBases = hits + doubles + 2 * triples + 3 * homers;
            var avg = atBats > 0 ? (hits / (double)atBats).ToString("0.000", CultureInfo.InvariantCulture).TrimStart('0') : "—";
            if (avg == ".") avg = ".000";
            var slg = atBats > 0 ? totalBases / (double)atBats : 0;
            var obpRaw = Stat(player, "On-base %");
            var obp = obpRaw > 0 ? (obpRaw > 1 ? obpRaw / 100.0 : obpRaw) : (atBats + walks > 0 ? (hits + walks) / (double)(atBats + walks) : 0);
            rows.Add(new CalculatedStat("Batting average", avg, Fraction(hits, atBats)));
            rows.Add(new CalculatedStat("Total bases", totalBases.ToString(CultureInfo.InvariantCulture), $"1B {Math.Max(0, hits - doubles - triples - homers)} · 2B {doubles} · 3B {triples} · HR {homers}"));
            rows.Add(new CalculatedStat("Slugging %", atBats > 0 ? slg.ToString("0.000", CultureInfo.InvariantCulture) : "—", Fraction(totalBases, atBats)));
            rows.Add(new CalculatedStat("OPS", atBats > 0 || obpRaw > 0 ? (obp + slg).ToString("0.000", CultureInfo.InvariantCulture) : "—", "OBP + SLG"));
        }
        else if (sport == "lacrosse")
        {
            var goals = Stat(player, "Goals");
            var assistsLacrosse = Stat(player, "Assists");
            var shots = Stat(player, "Shots");
            var saves = Stat(player, "Saves");
            var shotsOnGoal = Stat(player, "Shots on goal");
            rows.Add(new CalculatedStat("Points", (goals + assistsLacrosse).ToString(CultureInfo.InvariantCulture), $"{goals} G · {assistsLacrosse} A"));
            rows.Add(new CalculatedStat("Shot %", Percent(goals, shots, goals, shots), Fraction(goals, shots)));
            rows.Add(new CalculatedStat("Shot on goal %", Percent(shotsOnGoal, shots, shotsOnGoal, shots), Fraction(shotsOnGoal, shots)));
            rows.Add(new CalculatedStat("Save %", Percent(saves, shotsOnGoal, saves, shotsOnGoal), Fraction(saves, shotsOnGoal)));
        }
        else if (sport == "volleyball")
        {
            var kills = Stat(player, "Kills");
            var attacks = Stat(player, "Attacks", "Total attacks");
            var errors = Stat(player, "Attack errors", "Errors");
            rows.Add(new CalculatedStat("Kill %", Percent(kills, attacks, kills, attacks), Fraction(kills, attacks)));
            rows.Add(new CalculatedStat("Hitting %", attacks > 0 ? ((kills - errors) / (double)attacks * 100.0).ToString("0.0", CultureInfo.InvariantCulture) + "%" : "—", $"{kills - errors} on {attacks}"));
            rows.Add(new CalculatedStat("Points", Stat(player, "Points").ToString(CultureInfo.InvariantCulture), "Kills + aces + blocks"));
        }
        else if (sport == "tennis")
        {
            var aces = Stat(player, "Aces");
            var doubleFaults = Stat(player, "Double faults");
            var winners = Stat(player, "Winners");
            var unforced = Stat(player, "Unforced errors");
            rows.Add(new CalculatedStat("Ace / double fault", doubleFaults > 0 ? (aces / (double)doubleFaults).ToString("0.00", CultureInfo.InvariantCulture) : (aces > 0 ? "∞" : "—"), $"{aces} aces · {doubleFaults} DF"));
            rows.Add(new CalculatedStat("Winner / error", unforced > 0 ? (winners / (double)unforced).ToString("0.00", CultureInfo.InvariantCulture) : (winners > 0 ? "∞" : "—"), $"{winners} winners · {unforced} UE"));
        }
        else if (sport == "wrestling")
        {
            var pins = Stat(player, "Pins");
            var techFalls = Stat(player, "Tech falls");
            var decisions = Stat(player, "Decisions");
            var majorDecisions = Stat(player, "Major decisions");
            var winsWrestling = Stat(player, "Wins");
            rows.Add(new CalculatedStat("Bonus-point wins", (pins + techFalls + majorDecisions).ToString(CultureInfo.InvariantCulture), $"{pins} pins · {techFalls} TF · {majorDecisions} MD"));
            rows.Add(new CalculatedStat("Pin %", Percent(pins, winsWrestling, pins, winsWrestling), Fraction(pins, winsWrestling)));
            rows.Add(new CalculatedStat("Decision rate", Percent(decisions, winsWrestling, decisions, winsWrestling), Fraction(decisions, winsWrestling)));
        }
        else if (sport == "australian-football")
        {
            var disposals = Stat(player, "Disposals");
            var kicks = Stat(player, "Kicks");
            var handballs = Stat(player, "Handballs");
            var goals = Stat(player, "Goals");
            var behinds = Stat(player, "Behinds");
            rows.Add(new CalculatedStat("Kick / handball", handballs > 0 ? (kicks / (double)handballs).ToString("0.00", CultureInfo.InvariantCulture) : (kicks > 0 ? "∞" : "—"), $"{kicks} K · {handballs} HB"));
            rows.Add(new CalculatedStat("Disposals", disposals.ToString(CultureInfo.InvariantCulture), $"K + HB = {kicks + handballs}"));
            rows.Add(new CalculatedStat("Score", (goals * 6 + behinds).ToString(CultureInfo.InvariantCulture), $"{goals} G · {behinds} B"));
            rows.Add(new CalculatedStat("Goal accuracy", Percent(goals, goals + behinds, goals, goals + behinds), $"{goals}/{goals + behinds}"));
        }
        else if (sport == "cricket")
        {
            var runs = Stat(player, "Runs");
            var balls = Stat(player, "Balls faced");
            var fours = Stat(player, "Fours");
            var sixes = Stat(player, "Sixes");
            var wickets = Stat(player, "Wickets");
            rows.Add(new CalculatedStat("Boundary runs", (4 * fours + 6 * sixes).ToString(CultureInfo.InvariantCulture), $"{fours} fours · {sixes} sixes"));
            rows.Add(new CalculatedStat("Strike rate", balls > 0 ? (runs / (double)balls * 100.0).ToString("0.0", CultureInfo.InvariantCulture) : "—", $"{runs} runs off {balls}"));
            rows.Add(new CalculatedStat("Runs per ball", Ratio(runs, balls, "0.00")));
            rows.Add(new CalculatedStat("Wickets", wickets.ToString(CultureInfo.InvariantCulture)));
        }
        else
        {
            // Generic/custom sports still get the useful formulas when their columns exist.
            rows.Add(new CalculatedStat("Total tackles", (tackles > 0 ? tackles : soloTackles + assists).ToString(CultureInfo.InvariantCulture), $"{soloTackles} solo · {assists} assists"));
        }

        if (sport != "football")
        {
            // Shared formulas for any sport that carries these columns.
            if (attempts > 0 || completions > 0)
                rows.Add(new CalculatedStat("Completion %", Percent(completions, attempts, completions, attempts), Fraction(completions, attempts)));
            if (carries > 0)
                rows.Add(new CalculatedStat("Yards per carry", Ratio(rushingYards, carries), Fraction(rushingYards, carries)));
            if (receptions > 0)
            {
                rows.Add(new CalculatedStat("Yards per reception", Ratio(receivingYards, receptions), Fraction(receivingYards, receptions)));
                if (yac > 0 || Stat(player, "Yards after catch", "YAC", "Yards after the catch") != 0)
                    rows.Add(new CalculatedStat("Average yards after catch", Ratio(yac, receptions), Fraction(yac, receptions)));
            }
        }
        if (wins + losses > 0)
            rows.Add(new CalculatedStat("Win %", Percent(wins, wins + losses, wins, wins + losses), Fraction(wins, wins + losses)));

        return rows;
    }

    static string PasserRating(int completions, int attempts, int yards, int touchdowns, int interceptions)
    {
        if (attempts <= 0) return "—";
        var a = Math.Clamp((completions / (double)attempts - 0.3) * 5.0, 0, 2.375);
        var b = Math.Clamp((yards / (double)attempts - 3.0) * 0.25, 0, 2.375);
        var c = Math.Clamp(touchdowns / (double)attempts * 20.0, 0, 2.375);
        var d = Math.Clamp(2.375 - interceptions / (double)attempts * 25.0, 0, 2.375);
        return ((a + b + c + d) / 6.0 * 100.0).ToString("0.0", CultureInfo.InvariantCulture);
    }

    static string EffectiveFg(int fgm, int tpm, int fga) =>
        fga > 0 ? $"{(fgm + 0.5 * tpm) / fga * 100.0:0.0}%" : "—";

    static string TrueShooting(int points, int fga, int fta)
    {
        var possessions = fga + 0.44 * fta;
        if (possessions <= 0) return "—";
        return $"{points / (2.0 * possessions) * 100.0:0.0}%";
    }
}

/// <summary>Game-level calculations and scoring options for the Game stats desk.</summary>
public static class GameStatCalculator
{
    public static string FormatPossession(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0) return "0:00";
        var whole = (long)Math.Round(seconds, MidpointRounding.AwayFromZero);
        var minutes = whole / 60;
        var remainder = whole % 60;
        return $"{minutes}:{remainder:00}";
    }

    public static IReadOnlyList<CalculatedStat> Player(RosterPlayer player, string? sportId) =>
        PlayerStatCalculator.Derived(player, sportId);

    public static IReadOnlyList<ScoreOption> ScoreOptions(string? sportId) =>
        (sportId ?? "").Trim().ToLowerInvariant() switch
        {
            "football" =>
            [
                new ScoreOption("Touchdown", 6, "Touchdown"),
                new ScoreOption("Field goal", 3, "Field Goal"),
                new ScoreOption("Safety", 2, "Safety"),
                new ScoreOption("2-point conversion", 2, "2-Point"),
                new ScoreOption("Extra point", 1, "Extra Point")
            ],
            "basketball" =>
            [
                new ScoreOption("2-pointer", 2, "2-Pointer"),
                new ScoreOption("3-pointer", 3, "3-Pointer"),
                new ScoreOption("Free throw", 1, "Free Throw")
            ],
            "soccer" => [new ScoreOption("Goal", 1, "Goal")],
            "hockey" => [new ScoreOption("Goal", 1, "Goal")],
            "lacrosse" => [new ScoreOption("Goal", 1, "Goal")],
            "baseball" => [new ScoreOption("Run", 1, "Run")],
            "australian-football" =>
            [
                new ScoreOption("Goal", 6, "Goal"),
                new ScoreOption("Behind", 1, "Behind")
            ],
            "rugby" =>
            [
                new ScoreOption("Try", 5, "Try"),
                new ScoreOption("Conversion", 2, "Conversion"),
                new ScoreOption("Penalty goal", 3, "Penalty Goal"),
                new ScoreOption("Drop goal", 3, "Drop Goal")
            ],
            "tennis" => [new ScoreOption("Point", 1, "Point")],
            "volleyball" => [new ScoreOption("Point", 1, "Point")],
            "wrestling" =>
            [
                new ScoreOption("Takedown", 2, "Takedown"),
                new ScoreOption("Escape", 1, "Escape"),
                new ScoreOption("Near fall", 2, "Near Fall"),
                new ScoreOption("Reversal", 2, "Reversal")
            ],
            _ =>
            [
                new ScoreOption("1 point", 1, "1-Point"),
                new ScoreOption("2 points", 2, "2-Point"),
                new ScoreOption("3 points", 3, "3-Point")
            ]
        };

    public static IReadOnlyList<CalculatedStat> Team(GameState state)
    {
        var rows = new List<CalculatedStat>();
        if (state is null) return rows;
        var a = state.Analytics ?? new GameAnalytics();
        a.Normalize();
        var home = TeamLabel(state.HomeAbbreviation, state.HomeTeam, "HOME");
        var away = TeamLabel(state.AwayAbbreviation, state.AwayTeam, "AWAY");
        var offense = state.HomePossession ? home : away;
        var driveSeconds = FormatPossession(a.CurrentDrivePossessionSeconds);
        var totalPossession = a.HomePossessionSeconds + a.AwayPossessionSeconds;
        var homePct = totalPossession > 0 ? a.HomePossessionSeconds / totalPossession * 100.0 : 0;
        var awayPct = totalPossession > 0 ? a.AwayPossessionSeconds / totalPossession * 100.0 : 0;
        var sport = (state.SportId ?? "").Trim().ToLowerInvariant();

        rows.Add(new CalculatedStat("Current drive", a.CurrentDrive.ToString(CultureInfo.InvariantCulture), $"{offense} · {driveSeconds}"));
        if (sport == "football")
        {
            var recordedDrives = a.Drives.Where(drive => drive is not null).ToList();
            string DriveAverage(bool homeSide, Func<GameDriveRecord, int> selector)
            {
                var list = recordedDrives.Where(drive => drive.HomeHasBall == homeSide).ToList();
                return list.Count == 0 ? "—" : (list.Average(selector)).ToString("0.0", CultureInfo.InvariantCulture);
            }
            var driveDetail = recordedDrives.Count == 0 ? "No drives recorded"
                : $"Avg yards/drive {home} {DriveAverage(true, drive => drive.Yards)} · {away} {DriveAverage(false, drive => drive.Yards)}";
            rows.Add(new CalculatedStat("Drives", $"{home} {a.HomeDrives} · {away} {a.AwayDrives}", driveDetail));
        }
        rows.Add(new CalculatedStat("Plays", a.TotalPlays.ToString(CultureInfo.InvariantCulture), $"{home} {a.HomePlays} · {away} {a.AwayPlays}"));
        rows.Add(new CalculatedStat("Time of possession", $"{home} {FormatPossession(a.HomePossessionSeconds)} · {away} {FormatPossession(a.AwayPossessionSeconds)}", $"Drive time {driveSeconds}"));
        rows.Add(new CalculatedStat("Possession %", totalPossession > 0 ? $"{home} {homePct:0.0}% · {away} {awayPct:0.0}%" : "—", $"{home} · {away}"));

        if (sport == "football")
        {
            rows.Add(new CalculatedStat("Total yards", $"{home} {state.HomeYards} · {away} {state.AwayYards}", "Recorded team yards"));
            rows.Add(new CalculatedStat("Yards per play",
                Ypp(state.HomeYards, a.HomePlays, out var homeYpp) + " · " + Ypp(state.AwayYards, a.AwayPlays, out var awayYpp),
                $"{home} {homeYpp} · {away} {awayYpp}"));
            int homePass = 0, awayPass = 0, homeRush = 0, awayRush = 0, homeYac = 0, awayYac = 0, homeRec = 0, awayRec = 0;
            foreach (var play in a.Plays)
            {
                var yards = PlayYards(play);
                var passing = IsPassingPlay(play);
                var rushing = IsRushingPlay(play);
                if (passing)
                {
                    if (play.HomeHasBall) { homePass += yards; homeYac += Math.Max(0, play.YardsAfterCatch); homeRec++; }
                    else { awayPass += yards; awayYac += Math.Max(0, play.YardsAfterCatch); awayRec++; }
                }
                if (RushCounts(play, passing, rushing))
                {
                    if (play.HomeHasBall) homeRush += yards; else awayRush += yards;
                }
            }
            rows.Add(new CalculatedStat("Passing yards", $"{home} {homePass} · {away} {awayPass}", "From recorded pass plays"));
            rows.Add(new CalculatedStat("Rushing yards", $"{home} {homeRush} · {away} {awayRush}", "From recorded run plays"));
            rows.Add(new CalculatedStat("Average yards after catch",
                $"{home} {DecimalOrDash(homeYac, homeRec)} · {away} {DecimalOrDash(awayYac, awayRec)}",
                $"{home} {homeYac}/{homeRec} · {away} {awayYac}/{awayRec}"));
            rows.Add(new CalculatedStat("Turnovers", $"{home} {state.HomeTurnovers} · {away} {state.AwayTurnovers}", "Team turnovers"));
            AddDownConversionRow(rows, a, 3, "3rd down conversions", home, away);
            AddDownConversionRow(rows, a, 4, "4th down conversions", home, away);
        }
        else if (sport == "basketball")
        {
            AddScoreTypeRow(rows, a, "2-Pointers", "2-Pointer");
            AddScoreTypeRow(rows, a, "3-Pointers", "3-Pointer");
            AddScoreTypeRow(rows, a, "Free throws", "Free Throw");
            rows.Add(new CalculatedStat("Scoring plays", a.ScoreEvents.Count.ToString(CultureInfo.InvariantCulture), $"{home} {state.HomeScore} · {away} {state.AwayScore}"));
        }
        else if (sport == "soccer")
        {
            rows.Add(new CalculatedStat("Goals", $"{home} {state.HomeScore} · {away} {state.AwayScore}", "Match score"));
            rows.Add(new CalculatedStat("Shots", $"{home} {state.HomeShots} · {away} {state.AwayShots}", "Team shots"));
            rows.Add(new CalculatedStat("Corners", $"{home} {state.HomeCorners} · {away} {state.AwayCorners}", "Team corners"));
        }
        else
        {
            rows.Add(new CalculatedStat("Score", $"{home} {state.HomeScore} · {away} {state.AwayScore}", "Current score"));
        }

        var includedPeriods = new HashSet<int>();
        foreach (var play in a.Plays)
            if (play.Period > 0) includedPeriods.Add(play.Period);
        foreach (var score in a.ScoreEvents)
            if (score.Period > 0) includedPeriods.Add(score.Period);
        foreach (var possession in a.PeriodPossession)
            if (possession is not null && (possession.HomeSeconds > 0 || possession.AwaySeconds > 0)) includedPeriods.Add(possession.Period);
        foreach (var drive in a.Drives)
        {
            if (drive is null) continue;
            if (drive.StartPeriod > 0) includedPeriods.Add(drive.StartPeriod);
            if (drive.EndPeriod > 0) includedPeriods.Add(drive.EndPeriod);
        }
        foreach (var period in includedPeriods.Where(period => period > 0).OrderBy(period => period))
        {
            var periodName = PeriodName(state, period);
            int homeYards = 0, awayYards = 0, homePassPeriod = 0, awayPassPeriod = 0;
            int homeRushPeriod = 0, awayRushPeriod = 0, homePlaysPeriod = 0, awayPlaysPeriod = 0;
            foreach (var play in a.Plays.Where(play => play.Period == period))
            {
                var yards = PlayYards(play);
                var passing = IsPassingPlay(play);
                var rushing = IsRushingPlay(play);
                if (play.HomeHasBall) homePlaysPeriod++; else awayPlaysPeriod++;
                if (play.HomeHasBall) homeYards += yards; else awayYards += yards;
                if (passing)
                {
                    if (play.HomeHasBall) homePassPeriod += yards; else awayPassPeriod += yards;
                }
                if (RushCounts(play, passing, rushing))
                {
                    if (play.HomeHasBall) homeRushPeriod += yards; else awayRushPeriod += yards;
                }
            }
            var periodScores = a.ScoreEvents.Where(score => score.Period == period).ToList();
            var homePoints = periodScores.Where(score => score.HomeScoring).Sum(score => score.Points);
            var awayPoints = periodScores.Where(score => !score.HomeScoring).Sum(score => score.Points);
            var possession = a.PeriodPossession.FirstOrDefault(row => row is not null && row.Period == period);
            rows.Add(new CalculatedStat($"Yards · {periodName}", $"{home} {homeYards} · {away} {awayYards}", "From recorded plays"));
            rows.Add(new CalculatedStat($"Passing yards · {periodName}", $"{home} {homePassPeriod} · {away} {awayPassPeriod}", "From recorded pass plays"));
            rows.Add(new CalculatedStat($"Rushing yards · {periodName}", $"{home} {homeRushPeriod} · {away} {awayRushPeriod}", "From recorded run plays"));
            rows.Add(new CalculatedStat($"Plays · {periodName}", $"{home} {homePlaysPeriod} · {away} {awayPlaysPeriod}", "Recorded plays in this period"));
            rows.Add(new CalculatedStat($"Time of possession · {periodName}",
                $"{home} {FormatPossession(possession?.HomeSeconds ?? 0)} · {away} {FormatPossession(possession?.AwaySeconds ?? 0)}",
                "Recorded possession time"));
            rows.Add(new CalculatedStat($"Points · {periodName}", $"{home} {homePoints} · {away} {awayPoints}", $"{periodScores.Count} scoring play(s)"));
        }
        return rows;
    }

    /// <summary>Per-player lines worked out from recorded plays (passing, rushing, receiving and YAC).</summary>
    public static IReadOnlyList<PlayerPlaySummary> PlayerPlaySummaries(GameState state)
    {
        var result = new List<PlayerPlaySummary>();
        if (state?.Analytics is null) return result;
        var buckets = new Dictionary<string, (string Id, string Name, bool Home, int Att, int Comp, int PassYds, int Rec, int RecYds, int Yac, int Car, int RushYds, int Td)>(StringComparer.OrdinalIgnoreCase);
        void Ensure(string id, string name, bool home)
        {
            var key = $"{home}:{(string.IsNullOrWhiteSpace(id) ? name : id)}";
            if (!buckets.ContainsKey(key)) buckets[key] = (id, name, home, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        }
        foreach (var play in state.Analytics.Plays)
        {
            var yards = play.YardsGained != 0 ? play.YardsGained : play.AirYards + play.YardsAfterCatch;
            if (!string.IsNullOrWhiteSpace(play.PasserName) || !string.IsNullOrWhiteSpace(play.PasserId))
            {
                var key = $"{play.HomeHasBall}:{(string.IsNullOrWhiteSpace(play.PasserId) ? play.PasserName : play.PasserId)}";
                Ensure(play.PasserId, play.PasserName, play.HomeHasBall);
                var row = buckets[key];
                row.Att++;
                var incomplete = play.PlayType.Contains("incomplete", StringComparison.OrdinalIgnoreCase)
                                 || play.PlayType.Contains("sack", StringComparison.OrdinalIgnoreCase)
                                 || play.PlayType.Contains("interception", StringComparison.OrdinalIgnoreCase)
                                 || play.PlayType.Contains("intercept", StringComparison.OrdinalIgnoreCase);
                if (!incomplete) row.Comp++;
                row.PassYds += yards;
                if (play.IsScoring && !incomplete && play.ScoringHome == play.HomeHasBall) row.Td++;
                buckets[key] = row;
            }
            if (!string.IsNullOrWhiteSpace(play.ReceiverName) || !string.IsNullOrWhiteSpace(play.ReceiverId))
            {
                var key = $"{play.HomeHasBall}:{(string.IsNullOrWhiteSpace(play.ReceiverId) ? play.ReceiverName : play.ReceiverId)}";
                Ensure(play.ReceiverId, play.ReceiverName, play.HomeHasBall);
                var row = buckets[key];
                row.Rec++;
                row.RecYds += yards;
                row.Yac += Math.Max(0, play.YardsAfterCatch);
                if (play.IsScoring && play.ScoringHome == play.HomeHasBall) row.Td++;
                buckets[key] = row;
            }
            if (!string.IsNullOrWhiteSpace(play.RusherName) || !string.IsNullOrWhiteSpace(play.RusherId))
            {
                var key = $"{play.HomeHasBall}:{(string.IsNullOrWhiteSpace(play.RusherId) ? play.RusherName : play.RusherId)}";
                Ensure(play.RusherId, play.RusherName, play.HomeHasBall);
                var row = buckets[key];
                row.Car++;
                row.RushYds += yards;
                if (play.IsScoring && play.ScoringHome == play.HomeHasBall) row.Td++;
                buckets[key] = row;
            }
        }
        foreach (var bucket in buckets.Values)
        {
            var b = bucket;
            result.Add(new PlayerPlaySummary(
                b.Id, b.Name, b.Home, b.Att, b.Comp, b.PassYds, b.Rec, b.RecYds, b.Yac, b.Car, b.RushYds, b.Td,
                b.Att > 0 ? b.Comp / (double)b.Att * 100.0 : 0,
                b.Att > 0 ? b.PassYds / (double)b.Att : 0,
                b.Comp > 0 ? b.PassYds / (double)b.Comp : 0,
                b.Rec > 0 ? b.Yac / (double)b.Rec : 0,
                b.Car > 0 ? b.RushYds / (double)b.Car : 0));
        }
        return result.OrderBy(line => line.Home).ThenByDescending(line => line.PassingYards + line.ReceivingYards + line.RushingYards).ToList();
    }

    static int PlayYards(GamePlayRecord play) =>
        play.YardsGained != 0 ? play.YardsGained : play.AirYards + play.YardsAfterCatch;

    static bool IsPassingPlay(GamePlayRecord play) =>
        !string.IsNullOrWhiteSpace(play.PasserName) || play.AirYards != 0
        || play.PlayType.Contains("pass", StringComparison.OrdinalIgnoreCase);

    static bool IsRushingPlay(GamePlayRecord play) =>
        !string.IsNullOrWhiteSpace(play.RusherName)
        || play.PlayType.Contains("rush", StringComparison.OrdinalIgnoreCase)
        || play.PlayType.Contains("run", StringComparison.OrdinalIgnoreCase);

    static bool RushCounts(GamePlayRecord play, bool passing, bool rushing) =>
        (rushing && !passing) || (rushing && passing && !string.IsNullOrWhiteSpace(play.RusherName));

    internal static string PeriodName(GameState state, int period)
    {
        var label = (state.PeriodLabel ?? "").Trim();
        if (label.Length == 0) label = "Period";
        if (label.Equals("Quarter", StringComparison.OrdinalIgnoreCase))
        {
            if (state.TotalPeriods > 0 && period > state.TotalPeriods)
            {
                var overtime = period - state.TotalPeriods;
                return overtime == 1 ? "OT" : $"{overtime}OT";
            }
            return $"Quarter {period}";
        }
        return $"{label} {period}";
    }

    static void AddDownConversionRow(List<CalculatedStat> rows, GameAnalytics analytics, int down, string label, string home, string away)
    {
        int homeMade = 0, homeTries = 0, awayMade = 0, awayTries = 0;
        foreach (var play in analytics.Plays)
        {
            if (play.Down != down) continue;
            var converted = play.YardsAtLeast
                || (play.Distance <= 0 ? play.YardsGained >= 0 : play.YardsGained >= play.Distance);
            if (play.HomeHasBall)
            {
                homeTries++;
                if (converted) homeMade++;
            }
            else
            {
                awayTries++;
                if (converted) awayMade++;
            }
        }
        static string Side(int made, int tries)
        {
            if (tries <= 0) return "—";
            var pct = (made / (double)tries * 100.0).ToString("0.0", CultureInfo.InvariantCulture);
            return $"{made}/{tries} ({pct}%)";
        }
        static string Fraction(int made, int tries) => tries <= 0 ? "—" : $"{made}/{tries}";
        rows.Add(new CalculatedStat(label, $"{home} {Side(homeMade, homeTries)} · {away} {Side(awayMade, awayTries)}",
            $"{home} {Fraction(homeMade, homeTries)} · {away} {Fraction(awayMade, awayTries)}"));
    }

    static void AddScoreTypeRow(List<CalculatedStat> rows, GameAnalytics analytics, string label, string type)
    {
        var home = analytics.ScoreEvents.Count(e => e.HomeScoring && string.Equals(e.ScoreType, type, StringComparison.OrdinalIgnoreCase));
        var away = analytics.ScoreEvents.Count(e => !e.HomeScoring && string.Equals(e.ScoreType, type, StringComparison.OrdinalIgnoreCase));
        rows.Add(new CalculatedStat(label, $"{home} · {away}", "Home · Visitors"));
    }

    internal static string TeamLabel(string? abbreviation, string? name, string fallback)
    {
        var clean = (abbreviation ?? "").Trim();
        if (clean.Length == 0) clean = (name ?? "").Trim();
        return clean.Length == 0 ? fallback : clean;
    }

    static string Ypp(int yards, int plays, out string detail)
    {
        detail = plays > 0 ? (yards / (double)plays).ToString("0.0", CultureInfo.InvariantCulture) : "—";
        return detail;
    }

    static string DecimalOrDash(int numerator, int denominator) =>
        denominator > 0 ? (numerator / (double)denominator).ToString("0.0", CultureInfo.InvariantCulture) : "—";
}
