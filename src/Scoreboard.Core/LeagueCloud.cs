using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scoreboard.Core;

/// <summary>
/// One game in a league cloud feed. The feed is intentionally small and transport-neutral: the
/// same shape can be served by a league's existing scoreboard service, a small Worker, or a
/// spreadsheet export. Only the values needed by a standings/ticker display travel with it.
/// </summary>
public sealed class LeagueGame
{
    public string GameId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Sport { get; set; } = "";
    public string HomeTeam { get; set; } = "";
    public string AwayTeam { get; set; } = "";
    public int HomeScore { get; set; }
    public int AwayScore { get; set; }
    public int Period { get; set; }
    public string PeriodLabel { get; set; } = "";
    public string Clock { get; set; } = "";
    public string Status { get; set; } = "live";
    public string HomeLogo { get; set; } = "";
    public string AwayLogo { get; set; } = "";
    public string HomePrimaryColor { get; set; } = "";
    public string HomeSecondaryColor { get; set; } = "";
    public string AwayPrimaryColor { get; set; } = "";
    public string AwaySecondaryColor { get; set; } = "";
    public string PlayClock { get; set; } = "";
    public int PlayClockSeconds { get; set; }
    public int Down { get; set; }
    public string DownLabel { get; set; } = "";
    public int Distance { get; set; }
    public string DownDistance { get; set; } = "";
    public int HomeTimeouts { get; set; }
    public int AwayTimeouts { get; set; }
    public string Possession { get; set; } = "";
    public string TimeoutClock { get; set; } = "";
    public int TimeoutClockSeconds { get; set; }
    public bool TimeoutClockRunning { get; set; }
    public Dictionary<string, int> CustomValues { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    [JsonIgnore]
    public string Label => !string.IsNullOrWhiteSpace(Name)
        ? Name.Trim()
        : $"{AwayTeam} at {HomeTeam}".Trim();

    [JsonIgnore]
    public string ScoreLine => $"{AwayTeam} {AwayScore}  ·  {HomeTeam} {HomeScore}";

    [JsonIgnore]
    public string StateLine => string.Join(" · ", new[]
    {
        string.IsNullOrWhiteSpace(PeriodLabel) ? "" : PeriodLabel,
        Clock,
        Status switch
        {
            "final" => "FINAL",
            "end_of_reg" => "END OF REG.",
            "scheduled" => "SCHEDULED",
            _ => "LIVE"
        }
    }.Where(value => !string.IsNullOrWhiteSpace(value)));

    [JsonIgnore]
    public string TickerLine => $"{AwayTeam} {AwayScore} @ {HomeTeam} {HomeScore} · {StateLine}";

    public override string ToString() => TickerLine;

    public LeagueGame Copy() => new()
    {
        GameId = GameId,
        Name = Name,
        Sport = Sport,
        HomeTeam = HomeTeam,
        AwayTeam = AwayTeam,
        HomeScore = HomeScore,
        AwayScore = AwayScore,
        Period = Period,
        PeriodLabel = PeriodLabel,
        Clock = Clock,
        Status = Status,
        HomeLogo = HomeLogo,
        AwayLogo = AwayLogo,
        HomePrimaryColor = HomePrimaryColor,
        HomeSecondaryColor = HomeSecondaryColor,
        AwayPrimaryColor = AwayPrimaryColor,
        AwaySecondaryColor = AwaySecondaryColor,
        PlayClock = PlayClock,
        PlayClockSeconds = PlayClockSeconds,
        Down = Down,
        DownLabel = DownLabel,
        Distance = Distance,
        DownDistance = DownDistance,
        HomeTimeouts = HomeTimeouts,
        AwayTimeouts = AwayTimeouts,
        Possession = Possession,
        TimeoutClock = TimeoutClock,
        TimeoutClockSeconds = TimeoutClockSeconds,
        TimeoutClockRunning = TimeoutClockRunning,
        CustomValues = new Dictionary<string, int>(CustomValues ?? [], StringComparer.OrdinalIgnoreCase),
        UpdatedAt = UpdatedAt
    };
}

/// <summary>
/// Builds the one-line league ticker used by {{LEAGUE_GAMES}}. Games are separated with a middle
/// dot so a lower third can carry several results in a single text element. A league with no feed
/// yet prints a useful placeholder instead of an empty strip.
/// </summary>
public static class LeagueTicker
{
    public static string Format(IEnumerable<LeagueGame>? games)
    {
        var list = (games ?? []).Where(game => game is not null).Take(12).ToList();
        if (list.Count == 0) return "LEAGUE SCORES · waiting for cloud feed";
        return string.Join("   ·   ", list.Select(game => game.TickerLine));
    }
}

/// <summary>The snapshot uploaded for the operator's current game.</summary>
public sealed class LeagueCloudUpload
{
    public string League { get; set; } = "";
    public string GameId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Sport { get; set; } = "";
    public string HomeTeam { get; set; } = "";
    public string AwayTeam { get; set; } = "";
    public string HomeAbbreviation { get; set; } = "";
    public string AwayAbbreviation { get; set; } = "";
    public int HomeScore { get; set; }
    public int AwayScore { get; set; }
    public int Period { get; set; }
    public string PeriodLabel { get; set; } = "";
    public string Clock { get; set; } = "";
    public string Status { get; set; } = "live";
    public string HomeRecord { get; set; } = "";
    public string AwayRecord { get; set; } = "";
    // Team identity and the rest of the board travel with the score, so a cloud viewer shows the
    // same crests, colours, clocks and custom values as the venue screens.
    public string HomeLogo { get; set; } = "";
    public string AwayLogo { get; set; } = "";
    public string HomePrimaryColor { get; set; } = "";
    public string HomeSecondaryColor { get; set; } = "";
    public string AwayPrimaryColor { get; set; } = "";
    public string AwaySecondaryColor { get; set; } = "";
    public string PlayClock { get; set; } = "";
    public int PlayClockSeconds { get; set; }
    public int Down { get; set; }
    public string DownLabel { get; set; } = "";
    public int Distance { get; set; }
    public string DownDistance { get; set; } = "";
    public int HomeTimeouts { get; set; }
    public int AwayTimeouts { get; set; }
    public string Possession { get; set; } = "";
    public string TimeoutClock { get; set; } = "";
    public int TimeoutClockSeconds { get; set; }
    public bool TimeoutClockRunning { get; set; }
    public Dictionary<string, int> CustomValues { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public static LeagueCloudUpload From(GameState state, string league)
    {
        var status = state.GameEnded ? "final"
            : state.ClockMessage == GameClockMessage.EndOfRegulation ? "end_of_reg"
            : state.ClockMessage == GameClockMessage.Halftime ? "halftime"
            : "live";
        return new LeagueCloudUpload
        {
            League = (league ?? "").Trim(),
            GameId = state.GameId,
            Name = state.GameName,
            Sport = state.SportId,
            HomeTeam = state.HomeTeam,
            AwayTeam = state.AwayTeam,
            HomeAbbreviation = state.HomeAbbreviation,
            AwayAbbreviation = state.AwayAbbreviation,
            HomeScore = state.HomeScore,
            AwayScore = state.AwayScore,
            Period = state.Period,
            PeriodLabel = PeriodDisplay.Format(state),
            Clock = state.GameClockText,
            Status = status,
            HomeRecord = state.HomeRecordDisplay,
            AwayRecord = state.AwayRecordDisplay,
            HomeLogo = state.HomeLogoPath ?? "",
            AwayLogo = state.AwayLogoPath ?? "",
            HomePrimaryColor = state.HomePrimaryColor,
            HomeSecondaryColor = state.HomeSecondaryColor,
            AwayPrimaryColor = state.AwayPrimaryColor,
            AwaySecondaryColor = state.AwaySecondaryColor,
            PlayClock = state.PlayClockText,
            PlayClockSeconds = state.PlayClockSeconds,
            Down = state.Down,
            DownLabel = state.DownDisplay,
            Distance = state.YardsToGo,
            DownDistance = state.DownDistanceDisplay,
            HomeTimeouts = state.HomeTimeouts,
            AwayTimeouts = state.AwayTimeouts,
            Possession = state.HomePossession ? "home" : "away",
            TimeoutClock = GameEngine.FormatClock(state.TimeoutClockSeconds, ClockStyle.Padded),
            TimeoutClockSeconds = state.TimeoutClockSeconds,
            TimeoutClockRunning = state.TimeoutClockRunning,
            CustomValues = new Dictionary<string, int>(state.SportValues ?? [], StringComparer.OrdinalIgnoreCase),
            UpdatedAt = DateTimeOffset.UtcNow
        };
    }
}

/// <summary>One value an operator can pull from a league-cloud game without importing the rest.</summary>
public enum LeagueImportField
{
    HomeScore,
    AwayScore,
    GameClock,
    Period,
    PlayClock,
    Down,
    HomeTimeouts,
    AwayTimeouts,
    Possession,
    TimeoutClock
}

/// <summary>
/// Applies only the fields an operator ticked in the cloud-import dialog. Keeping this in Core means
/// the exact same rules are used by the desktop importer and by headless regression tests.
/// </summary>
public static class LeagueCloudImport
{
    /// <summary>Applies the checked fields and returns the labels of the values that were written.</summary>
    public static IReadOnlyList<string> Apply(GameEngine engine, LeagueGame game, IEnumerable<LeagueImportField> fields)
    {
        var applied = new List<string>();
        foreach (var field in fields.Distinct())
        {
            switch (field)
            {
                case LeagueImportField.HomeScore:
                    engine.SetScore(home: true, game.HomeScore);
                    applied.Add($"home score {game.HomeScore}");
                    break;
                case LeagueImportField.AwayScore:
                    engine.SetScore(home: false, game.AwayScore);
                    applied.Add($"away score {game.AwayScore}");
                    break;
                case LeagueImportField.GameClock:
                    if (TryParseClock(game.Clock, out var seconds))
                    {
                        engine.SetClock(seconds);
                        applied.Add($"clock {GameEngine.FormatClock(seconds)}");
                    }
                    break;
                case LeagueImportField.Period:
                    if (game.Period > 0)
                    {
                        engine.SetPeriod(game.Period);
                        applied.Add($"period {game.Period}");
                    }
                    break;
                case LeagueImportField.PlayClock:
                    if (game.PlayClockSeconds > 0)
                    {
                        engine.SetPlayClock(game.PlayClockSeconds);
                        applied.Add($"play clock {game.PlayClockSeconds}");
                    }
                    break;
                case LeagueImportField.Down:
                    if (game.Down > 0)
                    {
                        engine.SetDown(game.Down);
                        applied.Add($"down {game.Down}");
                    }
                    break;
                case LeagueImportField.HomeTimeouts:
                    engine.SetTimeoutCount(home: true, game.HomeTimeouts);
                    applied.Add($"home timeouts {game.HomeTimeouts}");
                    break;
                case LeagueImportField.AwayTimeouts:
                    engine.SetTimeoutCount(home: false, game.AwayTimeouts);
                    applied.Add($"visitors timeouts {game.AwayTimeouts}");
                    break;
                case LeagueImportField.Possession:
                    if (game.Possession.Equals("home", StringComparison.OrdinalIgnoreCase)
                        || game.Possession.Equals("away", StringComparison.OrdinalIgnoreCase))
                    {
                        engine.SetPossession(game.Possession.Equals("home", StringComparison.OrdinalIgnoreCase));
                        applied.Add($"possession {(game.Possession.Equals("home", StringComparison.OrdinalIgnoreCase) ? "home" : "visitors")}");
                    }
                    break;
                case LeagueImportField.TimeoutClock:
                    if (game.TimeoutClockSeconds > 0)
                    {
                        engine.SetTimeoutClock(game.TimeoutClockSeconds);
                        applied.Add($"timeout clock {GameEngine.FormatClock(game.TimeoutClockSeconds, ClockStyle.Padded)}");
                    }
                    break;
            }
        }
        return applied;
    }

    /// <summary>Accepts 12:34, 1:02:03, 12.5, and a bare number of seconds.</summary>
    public static bool TryParseClock(string? text, out int seconds)
    {
        seconds = 0;
        var value = (text ?? "").Trim();
        if (value.Length == 0) return false;
        if (!value.Contains(':'))
        {
            if (!double.TryParse(value, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var raw) || raw < 0) return false;
            seconds = (int)Math.Round(raw);
            return true;
        }
        var pieces = value.Split(':');
        if (pieces.Length is < 2 or > 3) return false;
        if (!double.TryParse(pieces[^1], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var tail) || tail < 0 || tail >= 60) return false;
        // MM:SS clocks can legitimately run past 59 minutes (soccer's 90:00), so only the
        // minutes field of HH:MM:SS is capped at 59.
        if (!int.TryParse(pieces[^2], out var minutes) || minutes < 0 || (pieces.Length == 3 && minutes >= 60)) return false;
        var hours = 0;
        if (pieces.Length == 3 && (!int.TryParse(pieces[0], out hours) || hours < 0)) return false;
        var total = hours * 3600L + minutes * 60L + (int)Math.Round(tail);
        if (total > int.MaxValue) return false;
        seconds = (int)total;
        return true;
    }
}

/// <summary>
/// Reads and writes the optional league feed. This class does not assume a particular provider:
/// upload is a POST to the configured URL and fetch is a GET returning an array (or an object with
/// a games/data array). The same JSON property names are accepted in camelCase or PascalCase, so a
/// small league service can be written in any language.
/// </summary>
public sealed class LeagueCloudClient : IDisposable
{
    static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    readonly HttpClient _http;
    readonly bool _ownsClient;

    public LeagueCloudClient(HttpClient? http = null)
    {
        _ownsClient = http is null;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    }

    public void Dispose()
    {
        if (_ownsClient) _http.Dispose();
    }

    public async Task<string?> UploadAsync(string url, string? apiKey, LeagueCloudUpload upload,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url)) return "No upload URL is set.";
        if (!TryHttp(url, out var uri, out var error)) return error;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, uri)
            {
                Content = new StringContent(JsonSerializer.Serialize(upload, JsonOptions), Encoding.UTF8, "application/json")
            };
            AddKey(request, apiKey);
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode) return null;
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return $"Cloud upload returned {(int)response.StatusCode}: {Short(body)}";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            return $"Cloud upload failed: {ex.Message}";
        }
    }

    public async Task<(IReadOnlyList<LeagueGame> Games, string? Error)> FetchAsync(
        string url, string? apiKey, string league, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url)) return ([], "No feed URL is set.");
        if (!TryFeedUrl(url, league, out var uri, out var error)) return ([], error);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            AddKey(request, apiKey);
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                return ([], $"Cloud feed returned {(int)response.StatusCode}: {Short(body)}");
            }
            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return (ParseGames(json), null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return ([], $"Cloud feed failed: {ex.Message}");
        }
    }

    static void AddKey(HttpRequestMessage request, string? apiKey)
    {
        var key = (apiKey ?? "").Trim();
        if (key.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
    }

    static bool TryHttp(string value, out Uri uri, out string? error)
    {
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var parsed)
            || parsed.Scheme is not ("http" or "https"))
        {
            uri = null!;
            error = "Use a full http:// or https:// cloud URL.";
            return false;
        }
        uri = parsed;
        error = null;
        return true;
    }

    static bool TryFeedUrl(string value, string league, out Uri uri, out string? error)
    {
        if (!TryHttp(value, out uri, out error)) return false;
        var text = uri.ToString();
        if (text.Contains("{league}", StringComparison.OrdinalIgnoreCase))
        {
            text = text.Replace("{league}", Uri.EscapeDataString(league ?? ""), StringComparison.OrdinalIgnoreCase);
        }
        else if (!text.Contains("league=", StringComparison.OrdinalIgnoreCase))
        {
            text += (text.Contains('?') ? "&" : "?") + "league=" + Uri.EscapeDataString(league ?? "");
        }
        return Uri.TryCreate(text, UriKind.Absolute, out uri!) && uri.Scheme is "http" or "https";
    }

    /// <summary>Parses the feed shape for callers that cache or test a payload without a request.</summary>
    public static IReadOnlyList<LeagueGame> Parse(string json) => ParseGames(json);

    static IReadOnlyList<LeagueGame> ParseGames(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        JsonElement array;
        if (root.ValueKind == JsonValueKind.Array) array = root;
        else if (root.ValueKind == JsonValueKind.Object
                 && (TryProperty(root, "games", out array) || TryProperty(root, "data", out array)))
        {
            if (array.ValueKind != JsonValueKind.Array) return [];
        }
        else return [];

        var games = new List<LeagueGame>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var game = ParseGame(item);
            if (!string.IsNullOrWhiteSpace(game.GameId) || !string.IsNullOrWhiteSpace(game.HomeTeam))
                games.Add(game);
        }
        return games;
    }

    static LeagueGame ParseGame(JsonElement item) => new()
    {
        GameId = Text(item, "gameId", "game_id", "id"),
        Name = Text(item, "name", "gameName", "game_name"),
        Sport = Text(item, "sport", "sportId", "sport_id"),
        HomeTeam = Text(item, "homeTeam", "home_team", "home"),
        AwayTeam = Text(item, "awayTeam", "away_team", "away"),
        HomeScore = Number(item, "homeScore", "home_score", "home_score_total"),
        AwayScore = Number(item, "awayScore", "away_score", "away_score_total"),
        Period = Number(item, "period", "quarter", "inning"),
        PeriodLabel = Text(item, "periodLabel", "period_label", "periodName", "period_name"),
        Clock = Text(item, "clock", "gameClock", "game_clock"),
        Status = TextOr(item, "live", "status", "state"),
        HomeLogo = Text(item, "homeLogo", "home_logo"),
        AwayLogo = Text(item, "awayLogo", "away_logo"),
        HomePrimaryColor = Text(item, "homePrimaryColor", "home_primary_color"),
        HomeSecondaryColor = Text(item, "homeSecondaryColor", "home_secondary_color"),
        AwayPrimaryColor = Text(item, "awayPrimaryColor", "away_primary_color"),
        AwaySecondaryColor = Text(item, "awaySecondaryColor", "away_secondary_color"),
        PlayClock = Text(item, "playClock", "play_clock"),
        PlayClockSeconds = Number(item, "playClockSeconds", "play_clock_seconds"),
        Down = Number(item, "down"),
        DownLabel = Text(item, "downLabel", "down_label"),
        Distance = Number(item, "distance", "yardsToGo", "yards_to_go"),
        DownDistance = Text(item, "downDistance", "down_distance"),
        HomeTimeouts = Number(item, "homeTimeouts", "home_timeouts"),
        AwayTimeouts = Number(item, "awayTimeouts", "away_timeouts"),
        Possession = Text(item, "possession"),
        TimeoutClock = Text(item, "timeoutClock", "timeout_clock"),
        TimeoutClockSeconds = Number(item, "timeoutClockSeconds", "timeout_clock_seconds"),
        TimeoutClockRunning = Bool(item, "timeoutClockRunning", "timeout_clock_running"),
        CustomValues = Numbers(item, "customValues", "custom_values"),
        UpdatedAt = Time(item)
    };

    static bool Bool(JsonElement item, params string[] names)
    {
        foreach (var name in names)
        {
            if (!TryProperty(item, name, out var value)) continue;
            return value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.Number => value.TryGetInt32(out var number) && number != 0,
                JsonValueKind.String => bool.TryParse(value.GetString(), out var parsed) && parsed,
                _ => false
            };
        }
        return false;
    }

    static Dictionary<string, int> Numbers(JsonElement item, params string[] names)
    {
        var values = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            if (!TryProperty(item, name, out var objectValue) || objectValue.ValueKind != JsonValueKind.Object) continue;
            foreach (var property in objectValue.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out var number))
                    values[property.Name] = number;
                else if (property.Value.ValueKind == JsonValueKind.String
                    && int.TryParse(property.Value.GetString(), out number))
                    values[property.Name] = number;
            }
            break;
        }
        return values;
    }

    static bool TryProperty(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            value = property.Value;
            return true;
        }
        value = default;
        return false;
    }

    static string Text(JsonElement item, params string[] names)
    {
        foreach (var name in names)
            if (TryProperty(item, name, out var value))
                return value.ValueKind switch
                {
                    JsonValueKind.String => value.GetString()?.Trim() ?? "",
                    JsonValueKind.Number => value.GetRawText(),
                    _ => ""
                };
        return "";
    }

    static string TextOr(JsonElement item, string fallback, params string[] names)
    {
        var text = Text(item, names);
        return string.IsNullOrWhiteSpace(text) ? fallback : text;
    }

    static int Number(JsonElement item, params string[] names)
    {
        foreach (var name in names)
        {
            if (!TryProperty(item, name, out var value)) continue;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
            if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out number)) return number;
        }
        return 0;
    }

    static DateTimeOffset Time(JsonElement item)
    {
        var text = Text(item, "updatedAt", "updated_at", "timestamp");
        return DateTimeOffset.TryParse(text, out var parsed) ? parsed : DateTimeOffset.UtcNow;
    }

    static string Short(string value)
    {
        var text = (value ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        return text.Length <= 240 ? text : text[..240] + "…";
    }
}
