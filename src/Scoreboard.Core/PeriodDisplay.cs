namespace Scoreboard.Core;

public static class PeriodDisplay
{
    /// <summary>The ways a quarter can be printed, as offered in the studio.</summary>
    public static readonly (string Key, string Label)[] Formats =
    [
        ("Full", "Quarter 1"),
        ("Short", "Q1"),
        ("BeforeQ", "1Q (2Q, 3Q…)"),
        ("Number", "1"),
        ("Ordinal", "1st")
    ];

    public static string Format(GameState state) => Format(state, null);

    /// <param name="formatOverride">A studio element's own format ("Full", "Short", "BeforeQ", "Number", "Ordinal"),
    /// or null to use the game-wide choice in <see cref="GameState.QuarterDisplayFormat"/>.</param>
    public static string Format(GameState state, string? formatOverride = null)
    {
        var format = formatOverride is "Full" or "Short" or "BeforeQ" or "Number" or "Ordinal" ? formatOverride : state.QuarterDisplayFormat;
        var quarter = state.PeriodLabel.Equals("Quarter", StringComparison.OrdinalIgnoreCase);
        if (!quarter) format = "Full";
        // Overtime is its own label: the fifth quarter is OT, the sixth 2OT, and so on. The Full
        // quarter style (Quarter 1, Quarter 2) spells overtime out as Overtime; the all-caps or
        // lowercase choice belongs to the element in ScoreboardTemplates.Bind.
        if (state.TotalPeriods > 0 && state.Period > state.TotalPeriods)
        {
            var overtime = state.Period - state.TotalPeriods;
            if (quarter && format == "Full")
                return overtime == 1 ? "Overtime" : $"{overtime}Overtime";
            return overtime == 1 ? "OT" : $"{overtime}OT";
        }
        // 1Q, 2Q, 3Q puts the number before the Q: the same style some scoreboards use.
        if (format == "BeforeQ") return $"{state.Period}Q";
        var label = format switch
        {
            "Short" => state.PeriodLabel.Equals("Quarter", StringComparison.OrdinalIgnoreCase) ? "Q" : state.PeriodLabel,
            "Number" => "",
            "Ordinal" => $"{state.Period}{Ordinal(state.Period)}",
            _ => state.PeriodLabel
        };
        if (label.Length == 0) return state.Period.ToString();
        // "Q1" and "1st" read as one chip; "Quarter 1" and "Half 1" keep their space.
        return label.Length == 1 ? $"{label}{state.Period}" : format == "Ordinal" ? label : $"{label} {state.Period}";
    }

    static string Ordinal(int value) => value switch
    {
        1 => "st",
        2 => "nd",
        3 => "rd",
        _ => "th"
    };
}
