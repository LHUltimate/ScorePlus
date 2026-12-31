using System.Globalization;
using System.Net;
using System.Text;

namespace Scoreboard.Core;

/// <summary>
/// The printable record of a game: the score, every value the console holds, the sport's own
/// controls, the custom values, both rosters in full (zeroes included) and the event timeline.
/// Written as one self-contained HTML page so it can be printed, saved as PDF or e-mailed after
/// the game. <see cref="Build"/> takes the rosters so a report shows every player, not just the
/// two who happened to be on the graphic.
/// </summary>
public static class GameReport
{
    public static string Build(GameState state, IEnumerable<Roster>? rosters = null)
    {
        var books = rosters?.Where(roster => roster is not null).ToList() ?? [];
        var html = new StringBuilder();

        html.AppendLine("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\">");
        html.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        var fixtureTitle = string.IsNullOrWhiteSpace(state.GameName)
            ? $"{state.HomeTeam} vs {state.AwayTeam}"
            : $"{state.GameName} · {state.HomeTeam} vs {state.AwayTeam}";
        html.AppendLine($"<title>{E(fixtureTitle)} · Game report</title>");
        html.AppendLine("<style>");
        html.AppendLine("""
            :root{--ink:#17212b;--muted:#64748b;--line:#d7dee7;--soft:#f1f5f9;--accent:#0f9b74}
            *{box-sizing:border-box}
            body{font:15px/1.5 "Segoe UI",Arial,sans-serif;max-width:1000px;margin:36px auto;padding:0 20px;color:var(--ink);background:#fff}
            h1{font-size:26px;margin:0 0 4px}
            h2{font-size:12px;text-transform:uppercase;letter-spacing:.09em;color:var(--muted);margin:26px 0 8px;border-bottom:2px solid var(--soft);padding-bottom:6px}
            .muted{color:var(--muted)}
            .score{font-size:38px;font-weight:700;margin:16px 0;letter-spacing:.02em}
            .cards{display:grid;grid-template-columns:repeat(auto-fit,minmax(240px,1fr));gap:12px}
            .card{border:1px solid var(--line);border-radius:10px;padding:13px 16px;background:#fff;break-inside:avoid}
            .card b{display:block;font-size:11px;letter-spacing:.09em;text-transform:uppercase;color:var(--muted);margin-bottom:6px}
            .roster{border:1px solid var(--line);border-radius:10px;padding:13px 16px;margin-bottom:12px}
            .roster-head{display:flex;justify-content:space-between;align-items:baseline;gap:12px;flex-wrap:wrap}
            .roster-head strong{font-size:16px}
            .side{font-size:11px;letter-spacing:.08em;text-transform:uppercase;color:var(--accent);font-weight:700}
            table{border-collapse:collapse;width:100%;margin-top:8px;font-size:13px}
            th,td{text-align:left;padding:6px 8px;border-bottom:1px solid var(--line);white-space:nowrap}
            th{background:var(--soft);font-size:11px;text-transform:uppercase;letter-spacing:.05em;color:#475569}
            td.num{text-align:right;font-variant-numeric:tabular-nums}
            .scroller{overflow-x:auto}
            .empty{color:var(--muted);font-style:italic}
            .summary{font-weight:600;margin:8px 0}
            h3{font-size:14px;margin:18px 0 4px}
            @media print{body{margin:0;max-width:none;padding:0}h2{margin-top:18px}tr{break-inside:avoid}}
            """);
        html.AppendLine("</style></head><body>");

        // ---------- header ----------
        html.AppendLine($"<h1>{E(fixtureTitle)}</h1>");
        html.AppendLine($"<div class=\"muted\">{E(SportName(state))} · {(state.GameEnded ? "FINAL" : "Game report")} · generated {DateTime.Now:yyyy-MM-dd HH:mm}</div>");
        html.AppendLine($"<div class=\"score\">{E(state.HomeAbbreviation)} {state.HomeScore} — {state.AwayScore} {E(state.AwayAbbreviation)}</div>");

        // ---------- game state ----------
        html.AppendLine("<h2>Game</h2><div class=\"cards\">");
        html.AppendLine(Card("Clock",
            $"{E(PeriodDisplay.Format(state))} of {state.TotalPeriods}",
            $"Game clock: {GameEngine.FormatClock(state.ClockSeconds)} {(state.ClockRunning ? "(running)" : "(stopped)")}",
            state.ClockCountsUp ? "Clock counts up" : "Clock counts down",
            $"Period length: {GameEngine.FormatClock(state.PeriodSeconds)}"));
        html.AppendLine(Card("Score",
            $"{E(state.HomeTeam)} ({E(state.HomeAbbreviation)}): <b>{state.HomeScore}</b>",
            $"{E(state.AwayTeam)} ({E(state.AwayAbbreviation)}): <b>{state.AwayScore}</b>",
            $"Scoring values: {string.Join(", ", state.ScoringOptions)}",
            $"Timeouts: {state.HomeTimeouts} — {state.AwayTimeouts}"));
        html.AppendLine(Card("Possession",
            $"{E(state.HomePossession ? state.HomeTeam : state.AwayTeam)} has possession",
            $"Timeout clock: {GameEngine.FormatClock(state.TimeoutClockSeconds)} {(state.TimeoutClockRunning ? "(running)" : "(stopped)")}"));
        html.AppendLine(Card("Record",
            $"Game name: {E(string.IsNullOrWhiteSpace(state.GameName) ? "Untitled fixture" : state.GameName)}",
            $"Sport: {E(SportName(state))}",
            $"Status: {(state.GameEnded ? "Final" : "In progress")}",
            $"Saved: {state.SavedAt:yyyy-MM-dd HH:mm}",
            $"Events logged: {state.Events.Count}",
            $"Custom values: {state.Stats.Count}"));
        html.AppendLine(Card("Fixture rules",
            $"Division game: {(state.DivisionGame ? "Yes" : "No")}",
            $"Result settled: {(state.RecordSettled ? "Yes" : "No")}",
            $"Clock message: {E(ClockMessageText(state.ClockMessage))}",
            $"Scoring values: {string.Join(", ", state.ScoringOptions)}"));
        html.AppendLine(Card("Team details",
            $"{E(state.HomeTeam)} · {E(state.HomeMascot)} · record {E(state.HomeRecordDisplay)} · ranking {E(state.HomeRanking)}",
            $"{E(state.AwayTeam)} · {E(state.AwayMascot)} · record {E(state.AwayRecordDisplay)} · ranking {E(state.AwayRanking)}",
            $"Division record: {E(state.HomeDivisionRecord)} / {E(state.AwayDivisionRecord)}",
            $"Colors: {E(state.HomePrimaryColor)} / {E(state.HomeSecondaryColor)} — {E(state.AwayPrimaryColor)} / {E(state.AwaySecondaryColor)}"));
        html.AppendLine(Card("Penalty",
            $"Flag: {(state.PenaltyActive ? "ON" : "OFF")}",
            $"Type: {E(state.PenaltyType)}",
            $"Team: {E(state.PenaltyHome ? state.HomeTeam : state.AwayTeam)}"));
        html.AppendLine("</div>");

        // ---------- the sport's own detail ----------
        html.AppendLine($"<h2>{E(SportName(state))} detail</h2><div class=\"cards\">");
        AppendSportDetail(html, state);
        html.AppendLine("</div>");

        // ---------- calculated stats, drives, scoring and play-by-play ----------
        state.Analytics ??= new GameAnalytics();
        state.Analytics.Normalize();
        AppendCalculatedTeamStats(html, state);
        AppendDriveStats(html, state);
        AppendScoringTimeline(html, state);
        AppendPlayByPlay(html, state);
        AppendPlayerPlaySummaries(html, state);

        // ---------- every sport control, whatever the sport ----------
        if (state.Controls.Count > 0)
        {
            html.AppendLine("<h2>Sport values</h2><div class=\"scroller\"><table><thead><tr><th>Value</th><th>Setting</th></tr></thead><tbody>");
            foreach (var control in state.Controls)
            {
                var printed = SportValues.Display(state, control);
                if (printed.Length == 0) printed = "OFF";
                html.AppendLine($"<tr><td>{E(control.Label)}</td><td class=\"num\">{E(printed)}</td></tr>");
            }
            html.AppendLine("</tbody></table></div>");
        }

        // ---------- active players ----------
        html.AppendLine("<h2>On the graphic</h2><div class=\"cards\">");
        html.AppendLine(ActivePlayerCard("Home", state.HomeTeam, state.HomePlayerCleared, state.HomePlayer));
        html.AppendLine(ActivePlayerCard("Visitors", state.AwayTeam, state.AwayPlayerCleared, state.AwayPlayer));
        html.AppendLine("</div>");

        // ---------- custom values ----------
        html.AppendLine("<h2>Custom values</h2>");
        if (state.Stats is { Count: > 0 })
        {
            // Printed as "name: value" lines rather than table cells, so a stat reads the same on
            // the page as it does in the control panel and in a printed handout.
            html.AppendLine("<div class=\"card\">");
            foreach (var stat in state.Stats)
                html.AppendLine($"{E(stat.Name)}: {E(stat.Display)}<br/>");
            html.AppendLine("</div>");
        }
        else
        {
            html.AppendLine("<p class=\"empty\">This game has no custom values.</p>");
        }

        // ---------- rosters ----------
        html.AppendLine("<h2>Rosters</h2>");
        if (books.Count == 0)
        {
            html.AppendLine("<p class=\"empty\">No rosters were supplied with this report.</p>");
        }
        else
        {
            foreach (var roster in books) AppendRoster(html, roster, state);
        }
        AppendCalculatedPlayerStats(html, books, state);

        // ---------- timeline ----------
        html.AppendLine("<h2>Event timeline</h2>");
        if (state.Events.Count == 0)
        {
            html.AppendLine("<p class=\"empty\">Nothing has been logged in this game yet.</p>");
        }
        else
        {
            html.AppendLine("<div class=\"scroller\"><table><thead><tr><th>Time</th><th>Score at event</th><th>Action</th></tr></thead><tbody>");
            foreach (var gameEvent in state.Events)
                html.AppendLine($"<tr><td>{gameEvent.At:yyyy-MM-dd HH:mm:ss}</td><td>{gameEvent.HomeScore?.ToString() ?? "—"} — {gameEvent.AwayScore?.ToString() ?? "—"}</td><td><b>{E(gameEvent.Type)}</b> · {E(gameEvent.Description)}</td></tr>");
            html.AppendLine("</tbody></table></div>");
        }

        html.AppendLine("<p class=\"muted\">ScorePlus game report · use your browser's Print command to print this page or save it as a PDF.</p>");
        html.AppendLine("</body></html>");
        return html.ToString();
    }

    // ---------- sections ----------

    static string ClockMessageText(GameClockMessage message) => message switch
    {
        GameClockMessage.Final => "FINAL",
        GameClockMessage.EndOfRegulation => "END OF REG.",
        GameClockMessage.Halftime => "Halftime",
        _ => "Clock"
    };

    /// <summary>Every sport's own bookkeeping, so no field a console holds is missing from the record.</summary>
    static void AppendSportDetail(StringBuilder html, GameState state)
    {
        switch (state.SportId)
        {
            case "football":
                html.AppendLine(Card("Down &amp; distance",
                    $"{state.Down}{Ordinal(state.Down)} &amp; {state.YardsToGo}",
                    $"To go: {state.YardsToGo} yards",
                    $"Down: {state.Down} of 4",
                    $"New Series at 1st &amp; 10"));
                html.AppendLine(Card("Ball spot",
                    $"Ball on {(state.BallOnHomeSide ? state.HomeTeam : state.AwayTeam)}'s {state.YardsToGoal}",
                    $"Yard line: {state.YardsToGoal} (0–50)",
                    $"Possession: {E(state.HomePossession ? state.HomeTeam : state.AwayTeam)}"));
                html.AppendLine(Card("Clocks",
                    $"Play clock: {state.PlayClockSeconds}s {(state.PlayClockRunning ? "(running)" : "(stopped)")}",
                    $"Timeout clock: {GameEngine.FormatClock(state.TimeoutClockSeconds)} {(state.TimeoutClockRunning ? "(running)" : "(stopped)")}",
                    $"Game clock: {GameEngine.FormatClock(state.ClockSeconds)}",
                    $"Stoppage / added time: {GameEngine.FormatClock(state.StoppageSeconds)} {(state.StoppageRunning ? "(running)" : "(stopped)")}"));
                html.AppendLine(Card("Team totals",
                    $"Total yards: {E(state.HomeTeam)} {state.HomeYards} — {state.AwayYards} {E(state.AwayTeam)}",
                    $"Turnovers: {state.HomeTurnovers} — {state.AwayTurnovers}",
                    $"Timeouts: {state.HomeTimeouts} — {state.AwayTimeouts}"));
                break;

            case "basketball":
                html.AppendLine(Card("Basketball",
                    $"Fouls: {state.HomeFouls} — {state.AwayFouls}",
                    $"Shot clock: {state.ShotClockSeconds}s {(state.ShotClockRunning ? "(running)" : "(stopped)")}",
                    $"Play clock: {state.PlayClockSeconds}s {(state.PlayClockRunning ? "(running)" : "(stopped)")}",
                    $"Possession: {E(state.HomePossession ? state.HomeTeam : state.AwayTeam)}",
                    $"Timeouts: {state.HomeTimeouts} — {state.AwayTimeouts}"));
                break;

            case "baseball":
                html.AppendLine(Card("Count",
                    $"Count: {state.Balls} balls, {state.Strikes} strikes, {state.Outs} outs",
                    $"Inning: {E(PeriodDisplay.Format(state))} of {state.TotalPeriods}"));
                html.AppendLine(Card("Team totals",
                    $"Hits: {E(state.HomeTeam)} {state.HomeHits} — {state.AwayHits} {E(state.AwayTeam)}",
                    $"Errors: {SportValues.Read(state, "baseball.errors.home")} — {SportValues.Read(state, "baseball.errors.away")}",
                    $"Runners: {(SportValues.Read(state, "baseball.first") != 0 ? "1st " : "")}{(SportValues.Read(state, "baseball.second") != 0 ? "2nd " : "")}{(SportValues.Read(state, "baseball.third") != 0 ? "3rd" : "")}".TrimEnd()));
                break;

            case "soccer":
                html.AppendLine(Card("Soccer",
                    $"Cards (yellow/red): {state.HomeYellowCards}/{state.HomeRedCards} — {state.AwayYellowCards}/{state.AwayRedCards}",
                    $"Shots: {state.HomeShots} — {state.AwayShots}",
                    $"Corners: {state.HomeCorners} — {state.AwayCorners}",
                    $"Saves: {SportValues.Read(state, "soccer.saves.home")} — {SportValues.Read(state, "soccer.saves.away")}",
                    $"Offsides: {SportValues.Read(state, "soccer.offsides.home")} — {SportValues.Read(state, "soccer.offsides.away")}",
                    $"Stoppage / added time: {GameEngine.FormatClock(state.StoppageSeconds)} {(state.StoppageRunning ? "(running)" : "(stopped)")}"));
                break;

            case "hockey":
                html.AppendLine(Card("Hockey",
                    $"Power play: {(SportValues.Read(state, "hockey.powerplay") != 0 ? "ON" : "OFF")}",
                    $"Empty net: {(SportValues.Read(state, "hockey.empty.net") != 0 ? "ON" : "OFF")}",
                    $"Shots: {SportValues.Read(state, "hockey.shots.home")} — {SportValues.Read(state, "hockey.shots.away")}",
                    $"Penalty minutes: {SportValues.Read(state, "hockey.penalty.home")} — {SportValues.Read(state, "hockey.penalty.away")}"));
                break;

            case "lacrosse":
                html.AppendLine(Card("Lacrosse",
                    $"Shots: {SportValues.Read(state, "lacrosse.shots.home")} — {SportValues.Read(state, "lacrosse.shots.away")}",
                    $"Saves: {SportValues.Read(state, "lacrosse.saves.home")} — {SportValues.Read(state, "lacrosse.saves.away")}",
                    $"Faceoff wins: {SportValues.Read(state, "lacrosse.faceoffs.home")} — {SportValues.Read(state, "lacrosse.faceoffs.away")}",
                    $"Power play: {(SportValues.Read(state, "lacrosse.powerplay") != 0 ? "ON" : "OFF")}"));
                break;

            case "rugby":
                html.AppendLine(Card("Rugby",
                    $"Tries: {SportValues.Read(state, "rugby.tries.home")} — {SportValues.Read(state, "rugby.tries.away")}",
                    $"Conversions: {SportValues.Read(state, "rugby.conversions.home")} — {SportValues.Read(state, "rugby.conversions.away")}",
                    $"Penalty goals: {SportValues.Read(state, "rugby.penalties.home")} — {SportValues.Read(state, "rugby.penalties.away")}",
                    $"Cards (yellow/red): {SportValues.Read(state, "rugby.yellow.home")}/{SportValues.Read(state, "rugby.red.home")} — {SportValues.Read(state, "rugby.yellow.away")}/{SportValues.Read(state, "rugby.red.away")}"));
                break;

            case "cricket":
                html.AppendLine(Card("Cricket",
                    $"Overs bowled: {SportValues.Read(state, "cricket.overs")}",
                    $"Wickets: {SportValues.Read(state, "cricket.wickets")}",
                    $"Extras: {SportValues.Read(state, "cricket.extras")}",
                    $"Target: {SportValues.Read(state, "cricket.target")}",
                    $"Day / night: {(SportValues.Read(state, "cricket.daynight") != 0 ? "ON" : "OFF")}"));
                break;

            case "tennis":
                html.AppendLine(Card("Tennis",
                    $"Sets: {SportValues.Read(state, "tennis.sets.home")} — {SportValues.Read(state, "tennis.sets.away")}",
                    $"Games: {SportValues.Read(state, "tennis.games.home")} — {SportValues.Read(state, "tennis.games.away")}",
                    $"Serve: {(SportValues.Read(state, "tennis.serve") != 0 ? "home" : "visitors")}",
                    $"Tiebreak: {(SportValues.Read(state, "tennis.tiebreak") != 0 ? "ON" : "OFF")}"));
                break;

            case "volleyball":
                html.AppendLine(Card("Volleyball",
                    $"Sets: {SportValues.Read(state, "volleyball.sets.home")} — {SportValues.Read(state, "volleyball.sets.away")}",
                    $"Serve: {(SportValues.Read(state, "volleyball.serve") != 0 ? "home" : "visitors")}",
                    $"Set point: {(SportValues.Read(state, "volleyball.setpoint") != 0 ? "ON" : "OFF")}"));
                break;

            case "wrestling":
                html.AppendLine(Card("Wrestling",
                    $"Near fall: {SportValues.Read(state, "wrestling.nearfall.home")} — {SportValues.Read(state, "wrestling.nearfall.away")}",
                    $"Riding time: {SportValues.Read(state, "wrestling.ridingtime.home")} — {SportValues.Read(state, "wrestling.ridingtime.away")}",
                    $"Blood time: {SportValues.Read(state, "wrestling.bloodtime.home")} — {SportValues.Read(state, "wrestling.bloodtime.away")}",
                    $"Overtime: {(SportValues.Read(state, "wrestling.overtime") != 0 ? "ON" : "OFF")}"));
                break;

            case "australian-football":
                html.AppendLine(Card("Australian Football",
                    $"Behinds: {SportValues.Read(state, "afl.behinds.home")} — {SportValues.Read(state, "afl.behinds.away")}",
                    $"Tackles: {SportValues.Read(state, "afl.tackles.home")} — {SportValues.Read(state, "afl.tackles.away")}",
                    $"Inside 50s: {SportValues.Read(state, "afl.inside50.home")} — {SportValues.Read(state, "afl.inside50.away")}",
                    $"Free kicks: {SportValues.Read(state, "afl.freekicks.home")} — {SportValues.Read(state, "afl.freekicks.away")}"));
                break;

            default:
                html.AppendLine(Card("Custom sport",
                    $"Periods: {state.TotalPeriods} × {GameEngine.FormatClock(state.PeriodSeconds)}",
                    $"Scoring values: {string.Join(", ", state.ScoringOptions)}",
                    $"Timeouts: {state.HomeTimeouts} — {state.AwayTimeouts}"));
                break;
        }
    }

    // ---------- new game report sections ----------

    static void AppendCalculatedTeamStats(StringBuilder html, GameState state)
    {
        html.AppendLine("<h2>Calculated team stats</h2>");
        var rows = GameStatCalculator.Team(state);
        if (rows is null || rows.Count == 0)
        {
            html.AppendLine("<p class=\"empty\">No calculated team stats yet.</p>");
            return;
        }
        AppendTable(html, ["Stat", "Value", "Detail"],
            rows.Select(row => new[] { row.Label ?? "", row.Value ?? "", row.Detail ?? "" }));
    }

    static void AppendDriveStats(StringBuilder html, GameState state)
    {
        html.AppendLine("<h2>Drive stats</h2>");
        var analytics = state.Analytics ?? new GameAnalytics();
        var drives = (analytics.Drives ?? []).Where(drive => drive is not null)
            .OrderBy(drive => drive.Sequence).ThenBy(drive => drive.Id, StringComparer.Ordinal).ToList();
        html.AppendLine($"<p class=\"summary\">Home drives: {analytics.HomeDrives} · Visitors drives: {analytics.AwayDrives} · "
            + $"Current drive: {analytics.CurrentDrive} · Recorded drives: {drives.Count}</p>");
        if (drives.Count == 0)
        {
            html.AppendLine("<p class=\"empty\">No drive stats recorded yet.</p>");
            return;
        }
        AppendTable(html,
            ["Team", "Drive", "Start", "End", "Possession", "Plays", "Yards", "Pass yds", "Rush yds", "Result", "Notes", "Source"],
            drives.Select(drive => new[]
            {
                TeamName(state, drive.HomeHasBall),
                drive.Sequence.ToString(CultureInfo.InvariantCulture),
                $"{PeriodName(state, drive.StartPeriod)} {GameEngine.FormatClock(drive.StartClockSeconds)}",
                $"{PeriodName(state, drive.EndPeriod)} {GameEngine.FormatClock(drive.EndClockSeconds)}",
                GameStatCalculator.FormatPossession(drive.PossessionSeconds),
                drive.Plays.ToString(CultureInfo.InvariantCulture),
                drive.Yards.ToString(CultureInfo.InvariantCulture),
                drive.PassingYards.ToString(CultureInfo.InvariantCulture),
                drive.RushingYards.ToString(CultureInfo.InvariantCulture),
                drive.Result ?? "",
                drive.Notes ?? "",
                drive.ManualEdited ? "Manual" : "Auto"
            }));
    }

    static void AppendScoringTimeline(StringBuilder html, GameState state)
    {
        html.AppendLine("<h2>Scoring timeline</h2>");
        var scores = (state.Analytics?.ScoreEvents ?? []).Where(score => score is not null)
            .OrderBy(score => score.Sequence).ThenBy(score => score.RecordedAt).ToList();
        if (scores.Count == 0)
        {
            html.AppendLine("<p class=\"empty\">No scoring events recorded yet.</p>");
            return;
        }
        AppendTable(html,
            ["Period", "Clock", "Team", "Points", "Score type", "Description", "Score after", "Recorded"],
            scores.Select(score => new[]
            {
                PeriodName(state, score.Period),
                GameEngine.FormatClock(score.ClockSeconds),
                TeamName(state, score.HomeScoring),
                score.Points.ToString(CultureInfo.InvariantCulture),
                score.ScoreType ?? "",
                score.Description ?? "",
                $"{score.HomeScoreAfter} — {score.AwayScoreAfter}",
                score.RecordedAt == default ? "" : score.RecordedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
            }));
    }

    static void AppendPlayByPlay(StringBuilder html, GameState state)
    {
        html.AppendLine("<h2>Play by play</h2>");
        var plays = (state.Analytics?.Plays ?? []).Where(play => play is not null)
            .OrderBy(play => play.Sequence).ThenBy(play => play.RecordedAt).ThenBy(play => play.Id, StringComparer.Ordinal).ToList();
        if (plays.Count == 0)
        {
            html.AppendLine("<p class=\"empty\">No plays recorded yet.</p>");
            return;
        }
        var number = 0;
        AppendTable(html,
            ["#", "Period", "Clock", "Team", "Drive", "Down & distance", "Play type", "Yards", "Scoring", "Passer", "Receiver", "Rusher", "Description"],
            plays.Select(play =>
            {
                number++;
                var down = play.Down > 0
                    ? (play.Distance > 0 ? $"{play.Down}{Ordinal(play.Down)} & {play.Distance}" : $"{play.Down}{Ordinal(play.Down)}")
                    : "—";
                var yards = (play.YardsAtLeast ? ">= " : "") + play.YardsGained.ToString(CultureInfo.InvariantCulture);
                var scoring = play.IsScoring || play.Points > 0
                    ? $"{(play.ScoringHome ? HomeLabel(state) : AwayLabel(state))} {play.Points} pt{(play.Points == 1 ? "" : "s")} {play.ScoreType}".Trim()
                    : "—";
                return new[]
                {
                    (play.Sequence > 0 ? play.Sequence : number).ToString(CultureInfo.InvariantCulture),
                    PeriodName(state, play.Period),
                    GameEngine.FormatClock(play.ClockSeconds),
                    TeamName(state, play.HomeHasBall),
                    play.Drive > 0 ? play.Drive.ToString(CultureInfo.InvariantCulture) : "—",
                    down,
                    string.IsNullOrWhiteSpace(play.PlayType) ? "—" : play.PlayType,
                    yards,
                    scoring,
                    string.IsNullOrWhiteSpace(play.PasserName) ? "—" : play.PasserName,
                    string.IsNullOrWhiteSpace(play.ReceiverName) ? "—" : play.ReceiverName,
                    string.IsNullOrWhiteSpace(play.RusherName) ? "—" : play.RusherName,
                    string.IsNullOrWhiteSpace(play.Description) ? "—" : play.Description
                };
            }));
    }

    static void AppendPlayerPlaySummaries(StringBuilder html, GameState state)
    {
        html.AppendLine("<h2>Player play summaries</h2>");
        var rows = GameStatCalculator.PlayerPlaySummaries(state);
        if (rows is null || rows.Count == 0)
        {
            html.AppendLine("<p class=\"empty\">No player play summaries recorded yet.</p>");
            return;
        }
        AppendTable(html,
            ["Player", "Team", "Pass att", "Completions", "Completion %", "Passing yds", "Yds/attempt", "Carries", "Rushing yds", "Yds/carry", "Receptions", "Receiving yds", "Yds/catch", "Yards after catch", "Avg YAC", "Touchdowns"],
            rows.Select(row => new[]
            {
                string.IsNullOrWhiteSpace(row.PlayerName) ? (string.IsNullOrWhiteSpace(row.PlayerId) ? "—" : row.PlayerId) : row.PlayerName,
                TeamName(state, row.Home),
                row.PassAttempts.ToString(CultureInfo.InvariantCulture),
                row.Completions.ToString(CultureInfo.InvariantCulture),
                row.PassAttempts > 0 ? row.CompletionPercent.ToString("0.0", CultureInfo.InvariantCulture) + "%" : "—",
                row.PassingYards.ToString(CultureInfo.InvariantCulture),
                row.PassAttempts > 0 ? row.YardsPerAttempt.ToString("0.0", CultureInfo.InvariantCulture) : "—",
                row.Carries.ToString(CultureInfo.InvariantCulture),
                row.RushingYards.ToString(CultureInfo.InvariantCulture),
                row.Carries > 0 ? row.YardsPerCarry.ToString("0.0", CultureInfo.InvariantCulture) : "—",
                row.Receptions.ToString(CultureInfo.InvariantCulture),
                row.ReceivingYards.ToString(CultureInfo.InvariantCulture),
                row.Receptions > 0 ? row.YardsPerCatch.ToString("0.0", CultureInfo.InvariantCulture) : "—",
                row.YardsAfterCatch.ToString(CultureInfo.InvariantCulture),
                row.Receptions > 0 ? row.AverageYardsAfterCatch.ToString("0.0", CultureInfo.InvariantCulture) : "—",
                row.Touchdowns.ToString(CultureInfo.InvariantCulture)
            }));
    }

    static void AppendCalculatedPlayerStats(StringBuilder html, IEnumerable<Roster> rosters, GameState state)
    {
        html.AppendLine("<h2>Calculated player stats</h2>");
        var books = rosters.ToList();
        if (books.Count == 0)
        {
            html.AppendLine("<p class=\"empty\">No rosters were supplied with this report.</p>");
            return;
        }
        var wroteAny = false;
        foreach (var roster in books)
        {
            var players = (roster.Players ?? new List<RosterPlayer>()).Where(player => player is not null).ToList();
            var rowsByPlayer = players.Select(player =>
            {
                var derived = PlayerStatCalculator.Derived(player, state.SportId);
                return (Player: player, Rows: derived ?? new List<CalculatedStat>());
            }).ToList();
            var labels = rowsByPlayer.SelectMany(item => item.Rows).Select(row => row.Label)
                .Where(label => !string.IsNullOrWhiteSpace(label))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (labels.Count == 0 || rowsByPlayer.Count == 0) continue;
            wroteAny = true;
            html.AppendLine($"<h3>{E(roster.Name)}</h3>");
            var headers = new List<string> { "#", "Player" };
            headers.AddRange(labels);
            AppendTable(html, headers.ToArray(), rowsByPlayer.Select(item =>
            {
                var cells = new List<string>
                {
                    item.Player.Number.ToString(CultureInfo.InvariantCulture),
                    string.IsNullOrWhiteSpace(item.Player.Name) ? "—" : item.Player.Name
                };
                foreach (var label in labels)
                {
                    var stat = item.Rows.FirstOrDefault(row => string.Equals(row.Label, label, StringComparison.OrdinalIgnoreCase));
                    cells.Add(stat?.Value ?? "—");
                }
                return cells.ToArray();
            }));
        }
        if (!wroteAny) html.AppendLine("<p class=\"empty\">No calculated player stats yet.</p>");
    }

    static void AppendTable(StringBuilder html, string[] headers, IEnumerable<string[]> rows)
    {
        var materialized = rows.ToList();
        if (materialized.Count == 0)
        {
            html.AppendLine("<p class=\"empty\">Nothing recorded yet.</p>");
            return;
        }
        html.AppendLine("<div class=\"scroller\"><table><thead><tr>"
            + string.Concat(headers.Select(header => $"<th>{E(header)}</th>")) + "</tr></thead><tbody>");
        foreach (var row in materialized)
        {
            html.AppendLine("<tr>" + string.Concat(row.Select(value => $"<td>{E(value)}</td>")) + "</tr>");
        }
        html.AppendLine("</tbody></table></div>");
    }

    static string PeriodName(GameState state, int period)
    {
        if (period <= 0) return "—";
        var label = string.IsNullOrWhiteSpace(state.PeriodLabel) ? "Period" : state.PeriodLabel.Trim();
        if (state.TotalPeriods > 0 && period > state.TotalPeriods)
        {
            var overtime = period - state.TotalPeriods;
            return overtime == 1 ? "OT" : $"{overtime}OT";
        }
        if (label.Equals("Quarter", StringComparison.OrdinalIgnoreCase)) return $"Q{period}";
        return $"{label} {period}";
    }

    static string TeamName(GameState state, bool home)
    {
        var team = (home ? state.HomeTeam : state.AwayTeam) ?? "";
        if (!string.IsNullOrWhiteSpace(team)) return team.Trim();
        var abbreviation = (home ? HomeLabel(state) : AwayLabel(state)) ?? "";
        return abbreviation.Trim();
    }

    static string HomeLabel(GameState state)
    {
        var abbreviation = (state.HomeAbbreviation ?? "").Trim();
        if (abbreviation.Length > 0) return abbreviation;
        var team = (state.HomeTeam ?? "").Trim();
        return team.Length > 0 ? team : "Home";
    }

    static string AwayLabel(GameState state)
    {
        var abbreviation = (state.AwayAbbreviation ?? "").Trim();
        if (abbreviation.Length > 0) return abbreviation;
        var team = (state.AwayTeam ?? "").Trim();
        return team.Length > 0 ? team : "Visitors";
    }

    /// <summary>One roster, with a column for every stat anyone on it carries — zeros included.</summary>
    static void AppendRoster(StringBuilder html, Roster roster, GameState state)
    {
        var columns = roster.StatNames();
        var side = string.Equals(roster.Id, state.HomeRosterId, StringComparison.OrdinalIgnoreCase) ? "Home roster"
            : string.Equals(roster.Id, state.AwayRosterId, StringComparison.OrdinalIgnoreCase) ? "Visitors roster"
            : roster.Id == state.HomePlayer?.RosterId ? "Home roster"
            : roster.Id == state.AwayPlayer?.RosterId ? "Visitors roster"
            : "Roster";
        html.AppendLine("<div class=\"roster\">");
        html.AppendLine($"<div class=\"roster-head\"><strong>{E(roster.Name)}</strong><span class=\"side\">{E(side)} · {roster.Players.Count} player{(roster.Players.Count == 1 ? "" : "s")}</span></div>");
        if (roster.Players.Count == 0)
        {
            html.AppendLine("<p class=\"empty\">This roster has no players yet.</p></div>");
            return;
        }
        html.AppendLine("<div class=\"scroller\"><table><thead><tr><th>#</th><th>Player</th><th>Position</th><th>Class</th>");
        foreach (var column in columns) html.AppendLine($"<th>{E(column)}</th>");
        html.AppendLine("</tr></thead><tbody>");
        foreach (var player in roster.Players)
        {
            html.AppendLine($"<tr><td class=\"num\">{player.Number}</td><td>{E(player.Name)}</td><td>{E(player.Position)}</td><td>{E(player.Class)}</td>");
            foreach (var column in columns)
            {
                // A stat the player never entered is a real zero on the report, not a blank cell.
                var stat = player.Stats.FirstOrDefault(candidate => string.Equals(candidate.Name, column, StringComparison.OrdinalIgnoreCase));
                html.AppendLine($"<td class=\"num\">{E(stat?.Display ?? "0")}</td>");
            }
            html.AppendLine("</tr>");
        }
        html.AppendLine("</tbody></table></div></div>");
    }

    /// <summary>Who is on the graphic for one side, with every stat the snapshot carries.</summary>
    static string ActivePlayerCard(string side, string team, bool cleared, SelectedPlayer? player)
    {
        if (player is null)
            return Card(side, $"{E(team)}", cleared ? "No player on the graphic (cleared by the operator)" : "No player selected");
        var body = new StringBuilder();
        body.AppendLine($"{E(team)}");
        body.AppendLine($"#{player.Number} {E(player.Name)}".Trim());
        if (!string.IsNullOrWhiteSpace(player.Position)) body.AppendLine($"Position: {E(player.Position)}");
        if (!string.IsNullOrWhiteSpace(player.Class)) body.AppendLine($"Class: {E(player.Class)}");
        foreach (var stat in player.Stats) body.AppendLine($"{E(stat.Name)}: {E(stat.Display)}");
        return $"<div class=\"card\"><b>{E(side)}</b>{body.ToString().TrimEnd().Replace("\r\n", "<br/>").Replace("\n", "<br/>")}</div>";
    }

    static string Card(string title, params string[] lines)
    {
        var body = new StringBuilder();
        foreach (var line in lines)
            if (!string.IsNullOrWhiteSpace(line)) body.Append(line).Append("<br/>");
        return $"<div class=\"card\"><b>{title}</b>{body.ToString().TrimEnd()}</div>";
    }

    static string SportName(GameState state)
    {
        var builtIn = SportDefinition.BuiltIns.FirstOrDefault(sport => string.Equals(sport.Id, state.SportId, StringComparison.OrdinalIgnoreCase));
        if (builtIn is not null) return builtIn.Name;
        var text = (state.SportId ?? string.Empty).Replace('-', ' ').Replace('_', ' ').Trim();
        return text.Length == 0 ? "Custom" : char.ToUpperInvariant(text[0]) + text[1..];
    }

    static string E(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);

    static string Ordinal(int value) => value switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };
}
