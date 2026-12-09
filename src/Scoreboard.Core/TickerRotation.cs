namespace Scoreboard.Core;

/// <summary>One item in a rotating ticker. The key stays stable while its text changes, so a new
/// score or clock can refresh the current card without restarting the rotation.</summary>
public sealed record TickerItem(string Key, string Text);

/// <summary>
/// Builds the cards a league ticker rotates through. The operator can include only chosen league
/// games, add their own headlines, and keep score alerts separate from the normal rotation.
/// </summary>
public static class TickerRotation
{
    public static bool IsBound(string? content) =>
        content is not null
        && (content.Contains("{{LEAGUE_GAMES}}", StringComparison.OrdinalIgnoreCase)
            || content.Contains("{{LEAGUE_TICKER}}", StringComparison.OrdinalIgnoreCase));

    /// <summary>The games the operator included, in feed order. Until the operator has made a
    /// choice, every received game is included so a new ticker has something to show.</summary>
    public static IReadOnlyList<LeagueGame> SelectedGames(GameState state)
    {
        var games = (state.LeagueGames ?? [])
            .Where(game => game is not null)
            .Take(24)
            .ToList();
        if (!state.TickerGamesChosen) return games;
        var ids = (state.TickerGameIds ?? [])
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        // A feed without ids cannot be filtered safely, so keep those games rather than dropping
        // them from a rotation the operator can see in the setup window.
        return games.Where(game => string.IsNullOrWhiteSpace(game.GameId) || ids.Contains(game.GameId)).ToList();
    }

    /// <summary>The ordered cards for a rotation: the selected games, then news headlines. The
    /// operator can put the headlines first, choose the case and choose the text between cards.</summary>
    public static IReadOnlyList<TickerItem> Build(GameState state)
    {
        var games = new List<TickerItem>();
        foreach (var game in SelectedGames(state))
        {
            var key = string.IsNullOrWhiteSpace(game.GameId)
                ? $"game:{games.Count}"
                : $"game:{game.GameId}";
            games.Add(new TickerItem(key, game.TickerLine));
        }
        var news = (state.TickerNews ?? [])
            .Where(headline => !string.IsNullOrWhiteSpace(headline))
            .Select(headline => headline.Trim())
            .Where(headline => headline.Length > 0)
            .Take(30)
            .ToList();
        var headlines = new List<TickerItem>();
        for (var index = 0; index < news.Count; index++)
            headlines.Add(new TickerItem($"news:{index}", $"NEWS · {news[index]}"));
        var items = state.TickerNewsFirst
            ? headlines.Concat(games).ToList()
            : games.Concat(headlines).ToList();
        if (items.Count == 0) items.Add(new TickerItem("placeholder", "LEAGUE SCORES · waiting for cloud feed"));
        return Styled(items, state.TickerSeparator, state.TickerCase);
    }

    /// <summary>One line of text for a preview or a scrolling ticker: cards joined by the
    /// operator's separator and printed in the chosen case.</summary>
    public static string Format(GameState state)
    {
        var items = Build(state);
        var separator = string.IsNullOrWhiteSpace(state.TickerSeparator) ? "   " : $"  {state.TickerSeparator}  ";
        return string.Join(separator, items.Select(item => item.Text));
    }

    /// <summary>Applies the chosen case and appends the separator to each card but the last, so a
    /// renderer that joins cards with its own gap still shows the operator's mark.</summary>
    static IReadOnlyList<TickerItem> Styled(List<TickerItem> items, string? separator, string? textCase)
    {
        var mark = (separator ?? "").Trim();
        var upper = string.Equals(textCase, "Upper", StringComparison.OrdinalIgnoreCase);
        var lower = string.Equals(textCase, "Lower", StringComparison.OrdinalIgnoreCase);
        var styled = new List<TickerItem>(items.Count);
        for (var index = 0; index < items.Count; index++)
        {
            var text = items[index].Text;
            if (upper) text = text.ToUpperInvariant();
            else if (lower) text = text.ToLowerInvariant();
            if (mark.Length > 0 && index < items.Count - 1) text = $"{text} {mark}";
            styled.Add(items[index] with { Text = text });
        }
        return styled;
    }

    /// <summary>A local score change, worded for a ticker card. Empty when the last action was not
    /// a scoring action or score alerts are switched off.</summary>
    public static string LocalScoreAlert(GameState state)
    {
        if (!state.TickerScoreAlerts || state.LastScoreAmount == 0) return "";
        var team = string.IsNullOrWhiteSpace(state.LastScoreTeam)
            ? (state.LastScoreHome ? state.HomeTeam : state.AwayTeam)
            : state.LastScoreTeam;
        var change = $"{(state.LastScoreAmount > 0 ? "+" : "−")}{state.LastScoreMagnitude}";
        return $"SCORE ALERT · {team} {change} · {state.AwayTeam} {state.AwayScore} – {state.HomeTeam} {state.HomeScore}";
    }

    /// <summary>A score change in another league game, worded for the same alert card.</summary>
    public static string LeagueScoreAlert(LeagueGame game) =>
        $"SCORE ALERT · {game.AwayTeam} {game.AwayScore} – {game.HomeTeam} {game.HomeScore}"
        + (string.IsNullOrWhiteSpace(game.StateLine) ? "" : $" · {game.StateLine}");
}
