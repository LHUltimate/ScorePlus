using System.Globalization;

namespace Scoreboard.Core;

/// <summary>One choice offered by Display Studio's STAT DATA + picker.</summary>
public sealed record StatDataOption(string Group, string Label, string Token);

/// <summary>
/// Lists and resolves the game-derived values Display Studio can put on air: calculated team
/// stats, drive stats and the existing player bindings. Everything reads the live GameState, so
/// it needs no extra saved fields and travels with the game and Work Together.
/// </summary>
public static class StatDataFields
{
    public const string PlayerPhotoToken = "__player_photo__";

    static readonly (string Field, string Label)[] DriveFields =
    [
        ("Number", "Drive number"),
        ("Team", "Team"),
        ("TeamAbbr", "Team abbreviation"),
        ("StartPeriod", "Start period"),
        ("StartClock", "Start clock"),
        ("EndPeriod", "End period"),
        ("EndClock", "End clock"),
        ("Possession", "Possession time"),
        ("Plays", "Plays"),
        ("Yards", "Yards"),
        ("PassingYards", "Passing yards"),
        ("RushingYards", "Rushing yards"),
        ("Result", "Result"),
        ("Notes", "Notes")
    ];

    static readonly (string Field, string Label)[] DriveSummaryFields =
    [
        ("COUNT", "Drive count"),
        ("TOTAL_YARDS", "Total yards"),
        ("TOTAL_PLAYS", "Total plays"),
        ("TOTAL_PASSING", "Total passing yards"),
        ("TOTAL_RUSHING", "Total rushing yards"),
        ("TOTAL_POSSESSION", "Total possession time"),
        ("AVG_YARDS", "Average yards per drive"),
        ("AVG_PLAYS", "Average plays per drive"),
        ("AVG_POSSESSION", "Average possession time")
    ];

    /// <summary>Every stat-data choice for the current game, in picker order.</summary>
    public static IReadOnlyList<StatDataOption> All(GameState state)
    {
        var options = new List<StatDataOption>();
        if (state is null) return options;
        AddPlayerChoices(options, state);
        AddTeamChoices(options, state);
        AddDriveChoices(options, state);
        return options;
    }

    static void AddPlayerChoices(List<StatDataOption> options, GameState state)
    {
        void Side(bool home, string label)
        {
            var prefix = home ? "HOME" : "AWAY";
            var selected = home ? state.HomePlayer : state.AwayPlayer;
            var roster = RosterStore.Book.Find(home ? state.HomeRosterId : state.AwayRosterId);
            var who = selected is null ? "none on the graphic"
                : selected.Number > 0 ? $"#{selected.Number} {selected.Name}" : selected.Name;
            foreach (var field in new[] { "Name", "Number", "Position" })
                options.Add(new StatDataOption("Players", $"{label} · {field}  ({who})", $"{{{{PLAYER:{prefix}:{field}}}}}"));
            var stats = (selected?.Stats.Select(s => s.Name) ?? Enumerable.Empty<string>())
                .Concat(roster?.StatNames() ?? [])
                .Concat(RosterStore.Book.StatNames())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            foreach (var stat in stats)
                options.Add(new StatDataOption("Players", $"{label} · {stat}  ({who})", $"{{{{PLAYER:{prefix}:{stat}}}}}"));
            foreach (var calc in PlayerFields.All(roster, state.SportId)
                .Where(field => field.StartsWith("calc:", StringComparison.OrdinalIgnoreCase)))
                options.Add(new StatDataOption("Players", $"{label} · {calc[5..]} (calculated)  ({who})", $"{{{{PLAYER:{prefix}:{calc}}}}}"));
        }
        Side(true, "Selected player · home");
        Side(false, "Selected player · visitors");
        options.Add(new StatDataOption("Players",
            "Portrait photo — follows the selected player's uploaded picture", PlayerPhotoToken));
    }

    static void AddTeamChoices(List<StatDataOption> options, GameState state)
    {
        foreach (var row in GameStatCalculator.Team(state))
        {
            options.Add(new StatDataOption("Team", $"Team · {row.Label}", $"{{{{TEAM:{row.Label}}}}}"));
            if (IsCurrentDriveRow(row.Label)) continue;
            options.Add(new StatDataOption("Team", $"Team · {row.Label} (HOME)", $"{{{{TEAM:HOME:{row.Label}}}}}"));
            options.Add(new StatDataOption("Team", $"Team · {row.Label} (AWAY)", $"{{{{TEAM:AWAY:{row.Label}}}}}"));
        }
    }

    static void AddDriveChoices(List<StatDataOption> options, GameState state)
    {
        var a = state.Analytics ?? new GameAnalytics();
        foreach (var (field, label) in DriveFields)
        {
            options.Add(new StatDataOption("Current drive", $"Current drive · {label}", $"{{{{DRIVE:{field}}}}}"));
        }
        options.Add(new StatDataOption("Drive totals", "Drive totals · All drives", "{{DRIVE:COUNT}}"));
        foreach (var side in new[] { ("HOME", true), ("AWAY", false) })
        {
            foreach (var (field, label) in DriveSummaryFields)
                options.Add(new StatDataOption("Drive totals", $"Drive totals · {side.Item1} · {label}",
                    $"{{{{DRIVE:{side.Item1}:{field}}}}}"));
        }
        foreach (var (field, label) in DriveFields)
            options.Add(new StatDataOption("Last drive", $"Last drive · {label}", $"{{{{DRIVE:LAST:{field}}}}}"));

        var drives = (a.Drives ?? [])
            .Where(drive => drive is not null)
            .OrderBy(drive => Math.Max(0, drive.Sequence))
            .ThenByDescending(drive => drive.HomeHasBall)
            .ThenBy(drive => drive.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (var drive in drives)
        {
            var side = drive.HomeHasBall ? "HOME" : "AWAY";
            var sequence = Math.Max(0, drive.Sequence);
            foreach (var (field, label) in DriveFields)
                options.Add(new StatDataOption("Drives", $"Drive {sequence} · {side} · {label}",
                    $"{{{{DRIVE:{side}:{sequence}:{field}}}}}"));
        }
    }

    /// <summary>Resolves <c>{{TEAM:...}}</c>. Accepts a combined row label or HOME:/AWAY: plus a row label.</summary>
    public static string ReadTeam(GameState state, string spec)
    {
        if (state is null) return string.Empty;
        var raw = (spec ?? string.Empty).Trim();
        if (raw.Length == 0) return string.Empty;
        bool? home = null;
        var label = raw;
        var colon = raw.IndexOf(':');
        if (colon > 0)
        {
            var side = raw[..colon].Trim();
            if (side.Equals("HOME", StringComparison.OrdinalIgnoreCase)) { home = true; label = raw[(colon + 1)..]; }
            else if (side.Equals("AWAY", StringComparison.OrdinalIgnoreCase)) { home = false; label = raw[(colon + 1)..]; }
        }
        var rows = GameStatCalculator.Team(state);
        var key = Key(label);
        var row = rows.FirstOrDefault(item => Key(item.Label) == key);
        if (row is null)
        {
            var alias = TeamAlias(label);
            if (alias is not null)
            {
                var aliasKey = Key(alias);
                row = rows.FirstOrDefault(item => Key(item.Label) == aliasKey);
            }
        }
        if (row is null) return string.Empty;
        if (!home.HasValue) return row.Value;
        if (IsCurrentDriveRow(row.Label)) return string.Empty;
        return SideValue(state, row, home.Value);
    }

    /// <summary>Resolves <c>{{DRIVE:...}}</c> for the current, last, summary or one recorded drive.</summary>
    public static string ReadDrive(GameState state, string spec)
    {
        if (state is null) return string.Empty;
        var raw = (spec ?? string.Empty).Trim();
        if (raw.Length == 0) return string.Empty;
        var parts = raw.Split(':').Select(part => part.Trim()).ToArray();
        if (parts.Length == 1)
        {
            var field = parts[0];
            if (Key(field) is "count") return TotalDriveCount(state).ToString(CultureInfo.InvariantCulture);
            return CurrentDriveField(state, field);
        }
        if (parts.Length == 2)
        {
            var first = parts[0];
            var field = parts[1];
            if (first.Equals("LAST", StringComparison.OrdinalIgnoreCase)) return LastDriveField(state, field);
            if (first.Equals("CURRENT", StringComparison.OrdinalIgnoreCase)) return CurrentDriveField(state, field);
            if (first.Equals("HOME", StringComparison.OrdinalIgnoreCase) || first.Equals("AWAY", StringComparison.OrdinalIgnoreCase))
            {
                var home = first.Equals("HOME", StringComparison.OrdinalIgnoreCase);
                return IsSummaryField(field) ? DriveSummaryField(state, home, field) : string.Empty;
            }
            return string.Empty;
        }
        if (parts.Length == 3)
        {
            var side = parts[0];
            if (!side.Equals("HOME", StringComparison.OrdinalIgnoreCase) && !side.Equals("AWAY", StringComparison.OrdinalIgnoreCase))
                return string.Empty;
            if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var sequence)) return string.Empty;
            return RecordedDriveField(state, side.Equals("HOME", StringComparison.OrdinalIgnoreCase), sequence, parts[2]);
        }
        return string.Empty;
    }

    static string CurrentDriveField(GameState state, string field)
    {
        var a = state.Analytics ?? new GameAnalytics();
        var current = Math.Max(1, a.CurrentDrive);
        if (Key(field) is "number" or "drive" or "drivenumber")
            return current.ToString(CultureInfo.InvariantCulture);
        var record = (a.Drives ?? [])
            .Where(drive => drive is not null && Math.Max(0, drive.Sequence) == current)
            .OrderByDescending(drive => drive.ManualEdited)
            .FirstOrDefault()?.Copy();
        if (record is null)
        {
            record = new GameDriveRecord
            {
                Sequence = current,
                HomeHasBall = state.HomePossession,
                StartPeriod = Math.Max(1, state.Period),
                StartClockSeconds = Math.Max(0, state.ClockSeconds),
                EndPeriod = Math.Max(1, state.Period),
                EndClockSeconds = Math.Max(0, state.ClockSeconds)
            };
            foreach (var play in (a.Plays ?? []).Where(play => play is not null && Math.Max(1, play.Drive) == current))
            {
                var yards = PlayYards(play);
                var passing = !string.IsNullOrWhiteSpace(play.PasserName) || play.AirYards != 0
                    || (play.PlayType ?? string.Empty).Contains("pass", StringComparison.OrdinalIgnoreCase);
                var rushing = !string.IsNullOrWhiteSpace(play.RusherName)
                    || (play.PlayType ?? string.Empty).Contains("rush", StringComparison.OrdinalIgnoreCase)
                    || (play.PlayType ?? string.Empty).Contains("run", StringComparison.OrdinalIgnoreCase);
                record.Plays++;
                record.Yards += yards;
                if (passing) record.PassingYards += yards;
                if (rushing && (!passing || !string.IsNullOrWhiteSpace(play.RusherName))) record.RushingYards += yards;
            }
        }
        else if (!record.ManualEdited)
        {
            record.HomeHasBall = state.HomePossession;
            record.EndPeriod = Math.Max(1, state.Period);
            record.EndClockSeconds = Math.Max(0, state.ClockSeconds);
        }
        if (!record.ManualEdited) record.PossessionSeconds = Math.Max(0, a.CurrentDrivePossessionSeconds);
        return DriveRecordField(state, record, field);
    }

    static string LastDriveField(GameState state, string field)
    {
        var a = state.Analytics ?? new GameAnalytics();
        var last = (a.Drives ?? [])
            .Where(drive => drive is not null)
            .OrderBy(drive => Math.Max(0, drive.Sequence))
            .ThenByDescending(drive => drive.ManualEdited)
            .LastOrDefault();
        return last is null ? string.Empty : DriveRecordField(state, last, field);
    }

    static string RecordedDriveField(GameState state, bool home, int sequence, string field)
    {
        var a = state.Analytics ?? new GameAnalytics();
        var record = (a.Drives ?? [])
            .Where(drive => drive is not null && drive.HomeHasBall == home && Math.Max(0, drive.Sequence) == sequence)
            .OrderByDescending(drive => drive.ManualEdited)
            .FirstOrDefault();
        if (record is null) return string.Empty;
        if (Key(field) is "number" or "drive" or "drivenumber")
            return sequence.ToString(CultureInfo.InvariantCulture);
        return DriveRecordField(state, record, field);
    }

    static string DriveRecordField(GameState state, GameDriveRecord record, string field)
    {
        var key = Key(field);
        var home = record.HomeHasBall;
        return key switch
        {
            "number" or "drive" or "drivenumber" => Math.Max(0, record.Sequence).ToString(CultureInfo.InvariantCulture),
            "team" or "teamname" => TeamName(state, home),
            "teamabbr" or "abbr" or "abbreviation" => TeamAbbr(state, home),
            "startperiod" or "startperiodlabel" => GameStatCalculator.PeriodName(state, Math.Max(1, record.StartPeriod)),
            "startperiodnumber" => Math.Max(1, record.StartPeriod).ToString(CultureInfo.InvariantCulture),
            "startclock" or "starttime" => Clock(record.StartClockSeconds),
            "endperiod" or "endperiodlabel" => GameStatCalculator.PeriodName(state, Math.Max(1, record.EndPeriod)),
            "endperiodnumber" => Math.Max(1, record.EndPeriod).ToString(CultureInfo.InvariantCulture),
            "endclock" or "endtime" => Clock(record.EndClockSeconds),
            "possession" or "timeofpossession" or "top" or "possessiontime" =>
                GameStatCalculator.FormatPossession(record.PossessionSeconds),
            "plays" or "playcount" => Math.Max(0, record.Plays).ToString(CultureInfo.InvariantCulture),
            "yards" or "totalyards" => Math.Max(0, record.Yards).ToString(CultureInfo.InvariantCulture),
            "passingyards" or "passyards" or "passing" or "passingyardage" =>
                Math.Max(0, record.PassingYards).ToString(CultureInfo.InvariantCulture),
            "rushingyards" or "rushyards" or "rushing" or "rushingyardage" =>
                Math.Max(0, record.RushingYards).ToString(CultureInfo.InvariantCulture),
            "result" or "outcome" => record.Result ?? string.Empty,
            "notes" or "note" => record.Notes ?? string.Empty,
            _ => string.Empty
        };
    }

    static string DriveSummaryField(GameState state, bool home, string field)
    {
        var a = state.Analytics ?? new GameAnalytics();
        var drives = (a.Drives ?? [])
            .Where(drive => drive is not null && drive.HomeHasBall == home)
            .ToList();
        return Key(field) switch
        {
            "count" => Math.Max(0, home ? a.HomeDrives : a.AwayDrives).ToString(CultureInfo.InvariantCulture),
            "totalyards" => drives.Sum(drive => Math.Max(0, drive.Yards)).ToString(CultureInfo.InvariantCulture),
            "totalplays" => drives.Sum(drive => Math.Max(0, drive.Plays)).ToString(CultureInfo.InvariantCulture),
            "totalpassing" => drives.Sum(drive => Math.Max(0, drive.PassingYards)).ToString(CultureInfo.InvariantCulture),
            "totalrushing" => drives.Sum(drive => Math.Max(0, drive.RushingYards)).ToString(CultureInfo.InvariantCulture),
            "totalpossession" => GameStatCalculator.FormatPossession(drives.Sum(drive => Math.Max(0, drive.PossessionSeconds))),
            "avgyards" => drives.Count == 0 ? "—" : drives.Average(drive => Math.Max(0, drive.Yards)).ToString("0.0", CultureInfo.InvariantCulture),
            "avgplays" => drives.Count == 0 ? "—" : drives.Average(drive => Math.Max(0, drive.Plays)).ToString("0.0", CultureInfo.InvariantCulture),
            "avgpossession" => drives.Count == 0 ? "—" : GameStatCalculator.FormatPossession(drives.Average(drive => Math.Max(0, drive.PossessionSeconds))),
            _ => string.Empty
        };
    }

    static int TotalDriveCount(GameState state)
    {
        var a = state.Analytics ?? new GameAnalytics();
        return Math.Max(0, a.HomeDrives) + Math.Max(0, a.AwayDrives);
    }

    static bool IsSummaryField(string field) => Key(field) is
        "count" or "totalyards" or "totalplays" or "totalpassing" or "totalrushing" or "totalpossession"
        or "avgyards" or "avgplays" or "avgpossession";

    static string SideValue(GameState state, CalculatedStat row, bool home)
    {
        var homeLabel = GameStatCalculator.TeamLabel(state.HomeAbbreviation, state.HomeTeam, "HOME");
        var awayLabel = GameStatCalculator.TeamLabel(state.AwayAbbreviation, state.AwayTeam, "AWAY");
        if (SplitSides(row.Value, out var first, out var second))
            return CleanSide(home ? first : second, home, homeLabel, awayLabel);
        if (SplitSides(row.Detail, out first, out second))
        {
            var detail = CleanSide(home ? first : second, home, homeLabel, awayLabel);
            if (detail.Length > 0) return detail;
        }
        return (row.Value ?? string.Empty).Trim() == "—" ? "—" : string.Empty;
    }

    static bool SplitSides(string? text, out string first, out string second)
    {
        first = second = string.Empty;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var pieces = text.Split('·');
        if (pieces.Length != 2) return false;
        first = pieces[0].Trim();
        second = pieces[1].Trim();
        return true;
    }

    static string CleanSide(string part, bool home, string homeLabel, string awayLabel)
    {
        var text = (part ?? string.Empty).Trim();
        if (text.Length == 0) return string.Empty;
        foreach (var label in home ? new[] { homeLabel, "HOME" } : new[] { awayLabel, "AWAY" })
        {
            if (string.IsNullOrWhiteSpace(label)) continue;
            if (text.Equals(label, StringComparison.OrdinalIgnoreCase)) return string.Empty;
            if (text.StartsWith(label + " ", StringComparison.OrdinalIgnoreCase))
                return text[(label.Length + 1)..].Trim();
        }
        return text;
    }

    static string? TeamAlias(string label) => Key(label) switch
    {
        "yards" => "Total yards",
        "top" => "Time of possession",
        "possession" => "Time of possession",
        _ => null
    };

    static bool IsCurrentDriveRow(string? label) => Key(label ?? string.Empty) == "currentdrive";

    static string TeamName(GameState state, bool home)
    {
        var name = (home ? state.HomeTeam : state.AwayTeam) is { } value ? value.Trim() : string.Empty;
        return name.Length > 0 ? name : TeamAbbr(state, home);
    }

    static string TeamAbbr(GameState state, bool home)
    {
        var abbr = (home ? state.HomeAbbreviation : state.AwayAbbreviation) is { } value ? value.Trim() : string.Empty;
        if (abbr.Length > 0) return abbr;
        var name = (home ? state.HomeTeam : state.AwayTeam) is { } teamName ? teamName.Trim() : string.Empty;
        if (name.Length > 0) return name;
        return home ? "HOME" : "AWAY";
    }

    static string Clock(int seconds) => GameEngine.FormatClock(Math.Max(0, seconds));

    static int PlayYards(GamePlayRecord play) =>
        play.YardsGained != 0 ? play.YardsGained : play.AirYards + play.YardsAfterCatch;

    static string Key(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length);
        foreach (var c in value)
            if (char.IsLetterOrDigit(c)) builder.Append(char.ToLowerInvariant(c));
        return builder.ToString();
    }
}
