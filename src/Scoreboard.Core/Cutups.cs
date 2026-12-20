using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scoreboard.Core;

/// <summary>The kind of play a logged play record describes.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PlayType
{
    Other,
    Run,
    Pass,
    Kick,
    Penalty,
    Turnover,
    Timeout,
    Review
}

/// <summary>One item in a cutup: a play, a title card or a section break.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CutupItemKind
{
    Play,
    TitleCard,
    SectionBreak
}

/// <summary>How a cutup is published.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PublishKind
{
    Video,
    AnnotatedVideo,
    ReviewPack
}

/// <summary>
/// One logged play. It carries what the console already knew when the operator pressed Log
/// (teams, score, period, game clock, down, distance, possession and the selected player), plus
/// the corrections and review data the operator adds. Corrections replace the play by id so its
/// clip, its drawings and its place in every cutup stay the same.
/// </summary>
public sealed class PlayRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public int Sequence { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public string HomeTeam { get; set; } = "";
    public string AwayTeam { get; set; } = "";
    public string HomeAbbreviation { get; set; } = "";
    public string AwayAbbreviation { get; set; } = "";
    public int HomeScore { get; set; }
    public int AwayScore { get; set; }
    public int Period { get; set; } = 1;
    public string PeriodLabel { get; set; } = "";
    public string GameClock { get; set; } = "";
    public string PlayClock { get; set; } = "";
    public string ClockMessage { get; set; } = "Clock";
    public int Down { get; set; }
    public int Distance { get; set; }
    public string BallOn { get; set; } = "";
    public string Possession { get; set; } = "";
    public string SelectedPlayer { get; set; } = "";
    public string SelectedPlayerSide { get; set; } = "";
    public string Team { get; set; } = "";
    public string Opponent { get; set; } = "";
    public PlayType PlayType { get; set; } = PlayType.Other;
    public string Result { get; set; } = "";
    public int Yards { get; set; }
    /// <summary>True when the operator marks the play as a successful one for the report's success rate.</summary>
    public bool Success { get; set; }
    public string PlayerName { get; set; } = "";
    public List<string> Teammates { get; set; } = [];
    public string Formation { get; set; } = "";
    public string Pressure { get; set; } = "";
    public string Hash { get; set; } = "";
    public string Direction { get; set; } = "";
    public string FieldZone { get; set; } = "";
    public string ScoreSituation { get; set; } = "";
    public string Notes { get; set; } = "";
    public int Rating { get; set; } = 3;
    public List<string> Tags { get; set; } = [];
    /// <summary>Marked range from the replay desk, in seconds back from the live edge.</summary>
    public double MarkInBack { get; set; }
    public double MarkOutBack { get; set; }
    public int CameraIndex { get; set; } = -1;
    public List<int> Cameras { get; set; } = [];
    public string AnnotationSetId { get; set; } = "";
    public string ClipPath { get; set; } = "";
    public string AnnotatedClipPath { get; set; } = "";
    /// <summary>The custom values and console values captured at the moment of logging.</summary>
    public Dictionary<string, string> GameValues { get; set; } = [];
    public string LegacySource { get; set; } = "";

    [JsonIgnore]
    public double Duration => Math.Max(0, MarkInBack - MarkOutBack);

    [JsonIgnore]
    public bool HasClip => !string.IsNullOrWhiteSpace(ClipPath);

    [JsonIgnore]
    public bool HasRange => Duration >= 0.1;

    [JsonIgnore]
    public string Label => Sequence > 0 ? $"#{Sequence}" : $"#{Id[..Math.Min(6, Id.Length)]}";

    [JsonIgnore]
    public string TitleLine
    {
        get
        {
            var pieces = new List<string> { Label };
            if (!string.IsNullOrWhiteSpace(PeriodLabel)) pieces.Add(PeriodLabel);
            if (!string.IsNullOrWhiteSpace(GameClock)) pieces.Add(GameClock);
            if (PlayType != PlayType.Other) pieces.Add(PlayType.ToString());
            if (!string.IsNullOrWhiteSpace(Team)) pieces.Add(Team);
            if (!string.IsNullOrWhiteSpace(PlayerName)) pieces.Add(PlayerName);
            if (!string.IsNullOrWhiteSpace(Result)) pieces.Add(Result);
            if (Yards != 0) pieces.Add($"{Yards:+#;-#;0} yd");
            return string.Join(" · ", pieces);
        }
    }

    [JsonIgnore]
    public string SearchText => string.Join(" ", new[]
    {
        Label, GameName, HomeTeam, AwayTeam, HomeAbbreviation, AwayAbbreviation,
        PeriodLabel, GameClock, PlayClock, ClockMessage, BallOn, Possession,
        SelectedPlayer, SelectedPlayerSide, Team, Opponent, PlayType.ToString(), Result,
        PlayerName, string.Join(" ", Teammates), Formation, Pressure, Hash, Direction,
        FieldZone, ScoreSituation, Notes, string.Join(" ", Tags), ClipPath, AnnotatedClipPath,
        string.Join(" ", GameValues.Select(pair => $"{pair.Key} {pair.Value}"))
    }.Where(part => !string.IsNullOrWhiteSpace(part)));

    [JsonIgnore]
    public string Summary
    {
        get
        {
            var pieces = new List<string> { TitleLine };
            if (Rating > 0) pieces.Add(new string('★', Math.Clamp(Rating, 1, 5)));
            if (Tags.Count > 0) pieces.Add(string.Join(", ", Tags));
            return string.Join(" · ", pieces);
        }
    }

    /// <summary>Lists show the readable play line, never the CLR type name.</summary>
    public override string ToString() => Summary;

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        else Id = Id.Trim();
        Sequence = Math.Clamp(Sequence, 0, 999999);
        if (CreatedAt == default) CreatedAt = DateTimeOffset.Now;
        if (UpdatedAt == default) UpdatedAt = CreatedAt;
        if (!Enum.IsDefined(PlayType)) PlayType = PlayType.Other;
        GameId = Clean(GameId);
        GameName = Clean(GameName);
        HomeTeam = Clean(HomeTeam);
        AwayTeam = Clean(AwayTeam);
        HomeAbbreviation = Clean(HomeAbbreviation);
        AwayAbbreviation = Clean(AwayAbbreviation);
        Period = Math.Clamp(Period, 0, 99);
        PeriodLabel = Clean(PeriodLabel);
        GameClock = Clean(GameClock);
        PlayClock = Clean(PlayClock);
        ClockMessage = Clean(ClockMessage);
        if (ClockMessage.Length == 0) ClockMessage = "Clock";
        Down = Math.Clamp(Down, 0, 9);
        Distance = Math.Clamp(Distance, 0, 999);
        BallOn = Clean(BallOn);
        Possession = Clean(Possession);
        SelectedPlayer = Clean(SelectedPlayer);
        SelectedPlayerSide = Clean(SelectedPlayerSide);
        Team = Clean(Team);
        Opponent = Clean(Opponent);
        if (Opponent.Length == 0 && Team.Length > 0)
        {
            if (Team.Equals(HomeTeam, StringComparison.OrdinalIgnoreCase)
                || Team.Equals(HomeAbbreviation, StringComparison.OrdinalIgnoreCase)) Opponent = AwayTeam;
            else if (Team.Equals(AwayTeam, StringComparison.OrdinalIgnoreCase)
                || Team.Equals(AwayAbbreviation, StringComparison.OrdinalIgnoreCase)) Opponent = HomeTeam;
        }
        Result = Clean(Result);
        Yards = Math.Clamp(Yards, -999, 999);
        PlayerName = Clean(PlayerName);
        Teammates = CleanList(Teammates, 12);
        Formation = Clean(Formation);
        Pressure = Clean(Pressure);
        Hash = Clean(Hash);
        Direction = Clean(Direction);
        FieldZone = Clean(FieldZone);
        ScoreSituation = Clean(ScoreSituation);
        Notes = Clean(Notes);
        if (Notes.Length > 2000) Notes = Notes[..2000];
        if (Rating <= 0) Rating = 3;
        Rating = Math.Clamp(Rating, 1, 5);
        Tags = CleanList(Tags, 24);
        MarkInBack = double.IsFinite(MarkInBack) ? Math.Max(0, MarkInBack) : 0;
        MarkOutBack = double.IsFinite(MarkOutBack) ? Math.Max(0, MarkOutBack) : 0;
        if (MarkInBack < MarkOutBack) (MarkInBack, MarkOutBack) = (MarkOutBack, MarkInBack);
        Cameras = (Cameras ?? []).Where(index => index >= 0).Distinct().Take(16).ToList();
        if (CameraIndex >= 0 && !Cameras.Contains(CameraIndex)) Cameras.Add(CameraIndex);
        if (CameraIndex < -1) CameraIndex = -1;
        AnnotationSetId = Clean(AnnotationSetId);
        ClipPath = Clean(ClipPath);
        AnnotatedClipPath = Clean(AnnotatedClipPath);
        LegacySource = Clean(LegacySource);
        GameValues ??= [];
        GameValues = GameValues
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Key))
            .GroupBy(pair => pair.Key.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => Clean(group.Last().Value), StringComparer.OrdinalIgnoreCase);
    }

    public PlayRecord Copy()
    {
        Normalize();
        return new PlayRecord
        {
            Id = Id, Sequence = Sequence, CreatedAt = CreatedAt, UpdatedAt = UpdatedAt,
            GameId = GameId, GameName = GameName, HomeTeam = HomeTeam, AwayTeam = AwayTeam,
            HomeAbbreviation = HomeAbbreviation, AwayAbbreviation = AwayAbbreviation,
            HomeScore = HomeScore, AwayScore = AwayScore, Period = Period, PeriodLabel = PeriodLabel,
            GameClock = GameClock, PlayClock = PlayClock, ClockMessage = ClockMessage,
            Down = Down, Distance = Distance, BallOn = BallOn, Possession = Possession,
            SelectedPlayer = SelectedPlayer, SelectedPlayerSide = SelectedPlayerSide,
            Team = Team, Opponent = Opponent, PlayType = PlayType, Result = Result, Yards = Yards,
            Success = Success, PlayerName = PlayerName, Teammates = Teammates.ToList(),
            Formation = Formation, Pressure = Pressure, Hash = Hash, Direction = Direction,
            FieldZone = FieldZone, ScoreSituation = ScoreSituation, Notes = Notes, Rating = Rating,
            Tags = Tags.ToList(), MarkInBack = MarkInBack, MarkOutBack = MarkOutBack,
            CameraIndex = CameraIndex, Cameras = Cameras.ToList(), AnnotationSetId = AnnotationSetId,
            ClipPath = ClipPath, AnnotatedClipPath = AnnotatedClipPath,
            GameValues = new Dictionary<string, string>(GameValues, StringComparer.OrdinalIgnoreCase),
            LegacySource = LegacySource
        };
    }

    /// <summary>
    /// Fills the record from the live console state. The operator is then expected to correct only
    /// the fields the console cannot know (play type, result, yards, notes and so on).
    /// </summary>
    public static PlayRecord FromGameState(GameState state, string gameId = "", ReplaySelection? selection = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        var record = new PlayRecord
        {
            GameId = string.IsNullOrWhiteSpace(gameId) ? state.GameId : gameId,
            GameName = state.GameName,
            HomeTeam = state.HomeTeam, AwayTeam = state.AwayTeam,
            HomeAbbreviation = state.HomeAbbreviation, AwayAbbreviation = state.AwayAbbreviation,
            HomeScore = state.HomeScore, AwayScore = state.AwayScore,
            Period = state.Period, PeriodLabel = PeriodDisplay.Format(state),
            GameClock = state.GameClockText, ClockMessage = AutomationRules.ClockMessageLabel(state.ClockMessage),
            PlayClock = state.PlayClockSeconds.ToString(CultureInfo.InvariantCulture),
            Down = state.Down, Distance = state.YardsToGo,
            Possession = state.HomePossession ? state.HomeTeam : state.AwayTeam,
            Team = state.HomePossession ? state.HomeTeam : state.AwayTeam,
            Opponent = state.HomePossession ? state.AwayTeam : state.HomeTeam,
            BallOn = state.SportId == "football"
                ? $"{(state.BallOnHomeSide ? state.HomeAbbreviation : state.AwayAbbreviation)} {state.YardsToGoal}"
                : state.YardsToGoal.ToString(CultureInfo.InvariantCulture),
            FieldZone = state.SportId == "football" && state.YardsToGoal <= 20 ? "Red Zone" : "",
            ScoreSituation = ScoreSituationFor(state),
            Rating = 3
        };
        var player = state.HomePlayer ?? state.AwayPlayer;
        if (player is not null)
        {
            record.SelectedPlayerSide = state.HomePlayer is not null ? "Home" : "Visitors";
            record.SelectedPlayer = $"{player.Number} {player.Name}".Trim();
            record.PlayerName = record.SelectedPlayer;
        }
        foreach (var stat in state.Stats ?? [])
            record.GameValues[stat.Name] = stat.Display;
        record.GameValues["Score"] = $"{state.HomeAbbreviation} {state.HomeScore} - {state.AwayScore} {state.AwayAbbreviation}";
        record.GameValues["Period"] = record.PeriodLabel;
        record.GameValues["Game clock"] = record.GameClock;
        record.GameValues["Down"] = state.Down.ToString(CultureInfo.InvariantCulture);
        record.GameValues["Distance"] = state.YardsToGo.ToString(CultureInfo.InvariantCulture);
        if (selection is not null)
        {
            record.MarkInBack = selection.MarkInBack;
            record.MarkOutBack = selection.MarkOutBack;
            record.CameraIndex = selection.CameraIndex;
            if (selection.CameraIndex >= 0) record.Cameras.Add(selection.CameraIndex);
            record.Rating = Math.Clamp(selection.Rating, 1, 5);
            record.Tags = (selection.Tags ?? []).Select(tag => (tag ?? "").Trim())
                .Where(tag => tag.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (!string.IsNullOrWhiteSpace(selection.GameClock)) record.GameClock = selection.GameClock.Trim();
            if (!string.IsNullOrWhiteSpace(selection.Period)) record.PeriodLabel = selection.Period.Trim();
            if (!string.IsNullOrWhiteSpace(selection.Score)) record.GameValues["Score"] = selection.Score.Trim();
        }
        record.Normalize();
        return record;
    }

    static string ScoreSituationFor(GameState state)
    {
        var difference = state.HomeScore - state.AwayScore;
        if (difference == 0) return "Tied";
        if (Math.Abs(difference) <= 8) return "Close";
        return difference > 0 ? "Home Leading" : "Visitors Leading";
    }

    static string Clean(string? value) => (value ?? "").Trim();

    static List<string> CleanList(IEnumerable<string>? values, int max)
    {
        var list = (values ?? []).Select(value => Clean(value))
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(max).ToList();
        if (max > 0)
        {
            for (var index = 0; index < list.Count; index++)
                if (list[index].Length > 120) list[index] = list[index][..120];
        }
        return list;
    }
}

/// <summary>
/// A search over the play log. Every populated field is one clause. MatchAll combines the clauses
/// with AND; MatchAny combines them with OR. An empty filter matches every play.
/// </summary>
public sealed class PlayFilter
{
    public string Team { get; set; } = "";
    public string Opponent { get; set; } = "";
    public string Player { get; set; } = "";
    public string PlayType { get; set; } = "";
    public string Result { get; set; } = "";
    public string FieldZone { get; set; } = "";
    public string Hash { get; set; } = "";
    public string Period { get; set; } = "";
    public string ScoreSituation { get; set; } = "";
    public string Tag { get; set; } = "";
    public string Text { get; set; } = "";
    public string FromDate { get; set; } = "";
    public string ToDate { get; set; } = "";
    public int Down { get; set; }
    public int MinDistance { get; set; }
    public int MaxDistance { get; set; }
    public int MinRating { get; set; }
    public bool MatchAny { get; set; }
    public bool HasClip { get; set; }
    public bool HasDrawing { get; set; }

    [JsonIgnore]
    public bool IsEmpty => Clauses().Count == 0;

    public PlayFilter Copy() => new()
    {
        Team = Team, Opponent = Opponent, Player = Player, PlayType = PlayType, Result = Result,
        FieldZone = FieldZone, Hash = Hash, Period = Period, ScoreSituation = ScoreSituation,
        Tag = Tag, Text = Text, FromDate = FromDate, ToDate = ToDate, Down = Down,
        MinDistance = MinDistance, MaxDistance = MaxDistance, MinRating = MinRating,
        MatchAny = MatchAny, HasClip = HasClip, HasDrawing = HasDrawing
    };

    public void Normalize()
    {
        Team = Clean(Team); Opponent = Clean(Opponent); Player = Clean(Player);
        PlayType = Clean(PlayType); Result = Clean(Result); FieldZone = Clean(FieldZone);
        Hash = Clean(Hash); Period = Clean(Period); ScoreSituation = Clean(ScoreSituation);
        Tag = Clean(Tag); Text = Clean(Text);
        FromDate = NormalizeDate(FromDate); ToDate = NormalizeDate(ToDate);
        Down = Math.Clamp(Down, 0, 9);
        MinDistance = Math.Clamp(MinDistance, 0, 999);
        MaxDistance = Math.Clamp(MaxDistance, 0, 999);
        if (MinDistance > 0 && MaxDistance > 0 && MinDistance > MaxDistance)
            (MinDistance, MaxDistance) = (MaxDistance, MinDistance);
        MinRating = Math.Clamp(MinRating, 0, 5);
    }

    static string NormalizeDate(string? value)
    {
        var clean = Clean(value);
        return DateTime.TryParseExact(clean, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            ? clean : "";
    }

    List<(string Name, Func<PlayRecord, bool> Test)> Clauses()
    {
        var clauses = new List<(string, Func<PlayRecord, bool>)>();
        if (Team.Length > 0) clauses.Add(("team", play => Same(play.Team, Team) || Same(play.Possession, Team)));
        if (Opponent.Length > 0) clauses.Add(("opponent", play => Same(play.Opponent, Opponent)));
        if (Player.Length > 0) clauses.Add(("player",
            play => Contains(play.PlayerName, Player) || Contains(play.SelectedPlayer, Player)
                || play.Teammates.Any(name => Contains(name, Player))));
        if (PlayType.Length > 0) clauses.Add(("play type",
            play => Same(play.PlayType.ToString(), PlayType)));
        if (Result.Length > 0) clauses.Add(("result", play => Contains(play.Result, Result)));
        if (FieldZone.Length > 0) clauses.Add(("field zone", play => Contains(play.FieldZone, FieldZone)));
        if (Hash.Length > 0) clauses.Add(("hash", play => Same(play.Hash, Hash)));
        if (Period.Length > 0) clauses.Add(("period",
            play => Same(play.PeriodLabel, Period) || Same(play.Period.ToString(CultureInfo.InvariantCulture), Period)));
        if (ScoreSituation.Length > 0) clauses.Add(("score situation", play => Same(play.ScoreSituation, ScoreSituation)));
        if (Tag.Length > 0) clauses.Add(("tag", play => play.Tags.Any(tag => Same(tag, Tag))));
        if (Text.Length > 0) clauses.Add(("free text", play => Contains(play.SearchText, Text)));
        if (FromDate.Length > 0) clauses.Add(("from date", play => play.CreatedAt.LocalDateTime.Date >= Date(FromDate)));
        if (ToDate.Length > 0) clauses.Add(("to date", play => play.CreatedAt.LocalDateTime.Date <= Date(ToDate)));
        if (Down > 0) clauses.Add(("down", play => play.Down == Down));
        if (MinDistance > 0) clauses.Add(("min distance", play => play.Distance >= MinDistance));
        if (MaxDistance > 0) clauses.Add(("max distance", play => play.Distance <= MaxDistance));
        if (MinRating > 0) clauses.Add(("min rating", play => play.Rating >= MinRating));
        if (HasClip) clauses.Add(("has clip", play => play.HasClip));
        if (HasDrawing) clauses.Add(("has drawing", play => !string.IsNullOrWhiteSpace(play.AnnotationSetId)));
        return clauses;
    }

    public bool Matches(PlayRecord play)
    {
        ArgumentNullException.ThrowIfNull(play);
        var copy = Copy();
        copy.Normalize();
        var clauses = copy.Clauses();
        if (clauses.Count == 0) return true;
        return copy.MatchAny
            ? clauses.Any(clause => clause.Test(play))
            : clauses.All(clause => clause.Test(play));
    }

    public string Describe()
    {
        var copy = Copy();
        copy.Normalize();
        var parts = new List<string>();
        if (copy.Team.Length > 0) parts.Add($"Team={copy.Team}");
        if (copy.Opponent.Length > 0) parts.Add($"Opponent={copy.Opponent}");
        if (copy.Player.Length > 0) parts.Add($"Player={copy.Player}");
        if (copy.PlayType.Length > 0) parts.Add($"Type={copy.PlayType}");
        if (copy.Result.Length > 0) parts.Add($"Result={copy.Result}");
        if (copy.FieldZone.Length > 0) parts.Add($"Zone={copy.FieldZone}");
        if (copy.Hash.Length > 0) parts.Add($"Hash={copy.Hash}");
        if (copy.Period.Length > 0) parts.Add($"Period={copy.Period}");
        if (copy.ScoreSituation.Length > 0) parts.Add($"Score={copy.ScoreSituation}");
        if (copy.Tag.Length > 0) parts.Add($"Tag={copy.Tag}");
        if (copy.Text.Length > 0) parts.Add($"Text={copy.Text}");
        if (copy.FromDate.Length > 0) parts.Add($"From={copy.FromDate}");
        if (copy.ToDate.Length > 0) parts.Add($"To={copy.ToDate}");
        if (copy.Down > 0) parts.Add($"Down={copy.Down}");
        if (copy.MinDistance > 0) parts.Add($"MinDist={copy.MinDistance}");
        if (copy.MaxDistance > 0) parts.Add($"MaxDist={copy.MaxDistance}");
        if (copy.MinRating > 0) parts.Add($"Rating>={copy.MinRating}");
        if (copy.HasClip) parts.Add("Has clip");
        if (copy.HasDrawing) parts.Add("Has drawing");
        if (parts.Count == 0) return "All plays";
        return string.Join(copy.MatchAny ? " OR " : " AND ", parts);
    }

    static string Clean(string? value) => (value ?? "").Trim();
    static bool Same(string? left, string? right) => string.Equals((left ?? "").Trim(), (right ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
    static bool Contains(string? haystack, string needle) => (haystack ?? "").Contains((needle ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
    static DateTime Date(string value) => DateTime.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None);
}

/// <summary>A saved view: a named filter that can be opened again from the library.</summary>
public sealed class SavedPlayFilter
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Saved view";
    public PlayFilter Filter { get; set; } = new();
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N"); else Id = Id.Trim();
        Name = string.IsNullOrWhiteSpace(Name) ? "Saved view" : Name.Trim();
        if (Name.Length > 80) Name = Name[..80];
        Filter ??= new PlayFilter();
        Filter.Normalize();
        CreatedBy = (CreatedBy ?? "").Trim();
    }

    public SavedPlayFilter Copy() => new()
    {
        Id = Id, Name = Name, Filter = Filter?.Copy() ?? new PlayFilter(),
        CreatedBy = CreatedBy, CreatedAt = CreatedAt
    };

    public override string ToString() => Name;
}

/// <summary>One entry in a cutup: a play clip, a title card or a section break.</summary>
public sealed class CutupEntry
{
    public CutupItemKind Kind { get; set; } = CutupItemKind.Play;
    public string PlayId { get; set; } = "";
    /// <summary>Seconds trimmed from the start of the play's clip.</summary>
    public double TrimStartSeconds { get; set; }
    /// <summary>Seconds trimmed from the end of the play's clip. Zero keeps the clip's own end.</summary>
    public double TrimEndSeconds { get; set; }
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";

    public CutupEntry Copy() => new()
    {
        Kind = Kind, PlayId = PlayId, TrimStartSeconds = TrimStartSeconds,
        TrimEndSeconds = TrimEndSeconds, Title = Title, Body = Body
    };

    public void Normalize()
    {
        if (!Enum.IsDefined(Kind)) Kind = CutupItemKind.Play;
        PlayId = (PlayId ?? "").Trim();
        Title = (Title ?? "").Trim();
        Body = (Body ?? "").Trim();
        if (Title.Length > 160) Title = Title[..160];
        if (Body.Length > 2000) Body = Body[..2000];
        TrimStartSeconds = double.IsFinite(TrimStartSeconds) ? Math.Max(0, TrimStartSeconds) : 0;
        TrimEndSeconds = double.IsFinite(TrimEndSeconds) ? Math.Max(0, TrimEndSeconds) : 0;
    }
}

/// <summary>
/// An ordered review cutup: plays, title cards and section breaks, with a transition and an
/// optional filter recipe that can rebuild the play list when the game grows.
/// </summary>
public sealed class Cutup
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Cutup";
    public string Transition { get; set; } = "Cut";
    public double TransitionSeconds { get; set; } = 0.45;
    public bool UseRecipe { get; set; }
    public PlayFilter Recipe { get; set; } = new();
    public List<CutupEntry> Entries { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N"); else Id = Id.Trim();
        Name = string.IsNullOrWhiteSpace(Name) ? "Cutup" : Name.Trim();
        if (Name.Length > 100) Name = Name[..100];
        Transition = string.IsNullOrWhiteSpace(Transition) ? "Cut" : Transition.Trim();
        TransitionSeconds = double.IsFinite(TransitionSeconds) ? Math.Clamp(TransitionSeconds, 0, 5) : 0.45;
        Recipe ??= new PlayFilter();
        Recipe.Normalize();
        Entries = (Entries ?? []).Where(entry => entry is not null).Take(500).Select(entry =>
        {
            entry.Normalize();
            return entry;
        }).ToList();
        if (CreatedAt == default) CreatedAt = DateTimeOffset.Now;
        if (UpdatedAt == default) UpdatedAt = CreatedAt;
    }

    public Cutup Copy() => new()
    {
        Id = Id, Name = Name, Transition = Transition, TransitionSeconds = TransitionSeconds,
        UseRecipe = UseRecipe, Recipe = Recipe?.Copy() ?? new PlayFilter(),
        Entries = Entries.Select(entry => entry.Copy()).ToList(),
        CreatedAt = CreatedAt, UpdatedAt = UpdatedAt
    };

    [JsonIgnore]
    public int PlayCount => Entries.Count(entry => entry.Kind == CutupItemKind.Play);

    [JsonIgnore]
    public int ItemCount => Entries.Count;

    public override string ToString() => Name;
}

/// <summary>Who published what, when, from which cutup and which plays.</summary>
public sealed class PublishRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string CutupId { get; set; } = "";
    public string CutupName { get; set; } = "";
    public PublishKind Kind { get; set; } = PublishKind.Video;
    public DateTimeOffset At { get; set; } = DateTimeOffset.Now;
    public string By { get; set; } = "";
    public List<string> PlayIds { get; set; } = [];
    public string FilterDescription { get; set; } = "";
    public List<string> Outputs { get; set; } = [];
    public string Note { get; set; } = "";

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N"); else Id = Id.Trim();
        CutupId = (CutupId ?? "").Trim();
        CutupName = (CutupName ?? "").Trim();
        if (!Enum.IsDefined(Kind)) Kind = PublishKind.Video;
        if (At == default) At = DateTimeOffset.Now;
        By = (By ?? "").Trim();
        PlayIds = (PlayIds ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        FilterDescription = (FilterDescription ?? "").Trim();
        Outputs = (Outputs ?? []).Where(path => !string.IsNullOrWhiteSpace(path)).Select(path => path.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Note = (Note ?? "").Trim();
    }

    public PublishRecord Copy()
    {
        Normalize();
        return new PublishRecord
        {
            Id = Id, CutupId = CutupId, CutupName = CutupName, Kind = Kind, At = At, By = By,
            PlayIds = PlayIds.ToList(), FilterDescription = FilterDescription,
            Outputs = Outputs.ToList(), Note = Note
        };
    }
}

/// <summary>One place a clip is still referenced, reported before media is deleted.</summary>
public sealed class MediaReference
{
    public string Kind { get; set; } = "";
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Detail { get; set; } = "";

    public override string ToString() => $"{Kind} · {Name}{(Detail.Length == 0 ? "" : " · " + Detail)}";
}

/// <summary>The answer to "can this media be deleted": every play, cutup and publish that
/// still points at the clip. The caller reports these first instead of breaking a published cutup.</summary>
public sealed class MediaReferenceReport
{
    public string ClipPath { get; set; } = "";
    public List<MediaReference> References { get; set; } = [];

    [JsonIgnore] public bool Referenced => References.Count > 0;
    [JsonIgnore] public bool SafeToDelete => References.Count == 0;

    [JsonIgnore]
    public string Summary => SafeToDelete
        ? "Not referenced by any play, cutup or published cutup."
        : $"Referenced by {References.Count} item{(References.Count == 1 ? "" : "s")}: " + string.Join("; ", References.Select(reference => reference.ToString()));
}

/// <summary>
/// The portable recipe stored with an archived cutup: the cutup itself, a snapshot of its plays
/// and each play's archived clip path. With this, a published cutup can be re-exported even when
/// the source game is not open, as long as those archived clips still exist.
/// </summary>
public sealed class CutupArchiveRecipe
{
    public const int CurrentSchemaVersion = 1;
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public Cutup Cutup { get; set; } = new();
    public List<PlayRecord> Plays { get; set; } = [];
    /// <summary>Play id → archived clip path. Falls back to the play's ClipPath.</summary>
    public Dictionary<string, string> ClipPaths { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public DateTimeOffset ArchivedAt { get; set; } = DateTimeOffset.Now;

    static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public void Normalize()
    {
        if (SchemaVersion < CurrentSchemaVersion) SchemaVersion = CurrentSchemaVersion;
        GameId = (GameId ?? "").Trim();
        GameName = (GameName ?? "").Trim();
        Cutup ??= new Cutup();
        Cutup.Normalize();
        Plays = (Plays ?? []).Where(play => play is not null).Select(play => play.Copy())
            .GroupBy(play => play.Id, StringComparer.OrdinalIgnoreCase).Select(group => group.First()).ToList();
        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in ClipPaths ?? [])
        {
            var key = (pair.Key ?? "").Trim();
            var value = (pair.Value ?? "").Trim();
            if (key.Length == 0 || value.Length == 0) continue;
            paths[key] = value;
        }
        ClipPaths = paths;
        if (ArchivedAt == default) ArchivedAt = DateTimeOffset.Now;
    }

    public static CutupArchiveRecipe Create(ReviewLibraryDocument document, Cutup cutup,
        IEnumerable<PlayRecord>? plays = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(cutup);
        var copy = cutup.Copy();
        var resolved = (plays ?? document.ResolveCutup(copy, out _)).Where(play => play is not null)
            .Select(play => play.Copy()).ToList();
        var recipe = new CutupArchiveRecipe
        {
            GameId = document.GameId,
            Cutup = copy,
            Plays = resolved
        };
        foreach (var play in resolved)
        {
            if (!string.IsNullOrWhiteSpace(play.ClipPath)) recipe.ClipPaths[play.Id] = play.ClipPath.Trim();
        }
        recipe.Normalize();
        return recipe;
    }

    public string Serialize()
    {
        Normalize();
        return JsonSerializer.Serialize(this, JsonOptions);
    }

    public static CutupArchiveRecipe? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var recipe = JsonSerializer.Deserialize<CutupArchiveRecipe>(json, JsonOptions);
            if (recipe is null || recipe.Cutup is null) return null;
            if (recipe.SchemaVersion > CurrentSchemaVersion) return null;
            recipe.Normalize();
            return recipe;
        }
        catch { return null; }
    }

    /// <summary>Rebuilds a review library from the recipe. Each play points at its archived clip,
    /// or at a path returned by <paramref name="clipResolver"/> when the original moved.</summary>
    public ReviewLibraryDocument ToDocument(Func<string, string?>? clipResolver = null)
    {
        Normalize();
        var plays = Plays.Select(play => play.Copy()).ToList();
        foreach (var play in plays)
        {
            var clip = ClipPaths.TryGetValue(play.Id, out var archived) && !string.IsNullOrWhiteSpace(archived)
                ? archived : play.ClipPath;
            var resolved = clipResolver is null ? null : SafeResolve(clipResolver, clip);
            if (!string.IsNullOrWhiteSpace(resolved) && File.Exists(resolved)) clip = resolved;
            if (!string.IsNullOrWhiteSpace(clip)) play.ClipPath = clip;
        }
        var document = new ReviewLibraryDocument
        {
            GameId = GameId,
            Plays = plays,
            Cutups = [Cutup.Copy()]
        };
        document.Normalize();
        return document;
    }

    /// <summary>Names every play whose archived clip is missing, so a re-export can report it first.</summary>
    public List<string> MissingClips(Func<string, string?>? clipResolver = null)
    {
        Normalize();
        var missing = new List<string>();
        var document = ToDocument(clipResolver);
        foreach (var play in document.Plays)
        {
            var clip = (play.ClipPath ?? "").Trim();
            if (clip.Length == 0 || !File.Exists(clip))
                missing.Add($"{play.Label} ({play.TitleLine})" + (clip.Length == 0 ? " has no archived clip" : $" is missing clip {clip}"));
        }
        foreach (var id in Cutup.Entries.Where(entry => entry.Kind == CutupItemKind.Play)
            .Select(entry => entry.PlayId).Where(id => document.FindPlay(id) is null)
            .Distinct(StringComparer.OrdinalIgnoreCase))
            missing.Add($"play id {id}");
        return missing;
    }

    static string? SafeResolve(Func<string, string?> resolver, string clip)
    {
        try { return string.IsNullOrWhiteSpace(clip) ? null : resolver(clip); }
        catch { return null; }
    }
}

/// <summary>
/// The game's review library: the play log, saved views, cutups and publish records. Every edit
/// replaces a play or cutup by id, so correcting a play keeps its clip, drawings and cutup place.
/// </summary>
public sealed class ReviewLibraryDocument
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string GameId { get; set; } = "";
    public List<PlayRecord> Plays { get; set; } = [];
    public List<SavedPlayFilter> Views { get; set; } = [];
    public List<Cutup> Cutups { get; set; } = [];
    public List<PublishRecord> Publishes { get; set; } = [];

    public void Normalize()
    {
        if (SchemaVersion < CurrentSchemaVersion) SchemaVersion = CurrentSchemaVersion;
        GameId = (GameId ?? "").Trim();
        Plays ??= [];
        Views ??= [];
        Cutups ??= [];
        Publishes ??= [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var plays = new List<PlayRecord>();
        foreach (var play in Plays.Where(play => play is not null))
        {
            play.Normalize();
            if (!seen.Add(play.Id)) continue;
            if (play.Sequence <= 0) play.Sequence = plays.Count + 1;
            if (string.IsNullOrWhiteSpace(play.GameId)) play.GameId = GameId;
            plays.Add(play);
        }
        Plays = plays.OrderBy(play => play.Sequence).ThenBy(play => play.CreatedAt).ToList();
        var viewIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Views = Views.Where(view => view is not null).Select(view =>
        {
            view.Normalize();
            return view;
        }).Where(view => viewIds.Add(view.Id)).Take(200).ToList();
        var cutupIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Cutups = Cutups.Where(cutup => cutup is not null).Select(cutup =>
        {
            cutup.Normalize();
            return cutup;
        }).Where(cutup => cutupIds.Add(cutup.Id)).Take(200).ToList();
        var publishIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Publishes = Publishes.Where(publish => publish is not null).Select(publish =>
        {
            publish.Normalize();
            return publish;
        }).Where(publish => publishIds.Add(publish.Id)).OrderByDescending(publish => publish.At).Take(500).ToList();
    }

    public PlayRecord AddPlay(PlayRecord play)
    {
        ArgumentNullException.ThrowIfNull(play);
        play.Normalize();
        if (string.IsNullOrWhiteSpace(play.GameId)) play.GameId = GameId;
        if (play.Sequence <= 0) play.Sequence = Plays.Count == 0 ? 1 : Plays.Max(item => item.Sequence) + 1;
        if (Plays.Any(item => string.Equals(item.Id, play.Id, StringComparison.OrdinalIgnoreCase)))
            return UpdatePlay(play)!;
        Plays.Add(play);
        Plays = Plays.OrderBy(item => item.Sequence).ThenBy(item => item.CreatedAt).ToList();
        return play;
    }

    /// <summary>Corrects an existing play by id. The clip, drawings, creation time and cutup place stay.</summary>
    public PlayRecord? UpdatePlay(PlayRecord play)
    {
        ArgumentNullException.ThrowIfNull(play);
        var existing = Plays.FirstOrDefault(item => string.Equals(item.Id, play.Id, StringComparison.OrdinalIgnoreCase));
        if (existing is null) return null;
        var index = Plays.IndexOf(existing);
        play.Normalize();
        play.CreatedAt = existing.CreatedAt;
        play.Sequence = existing.Sequence;
        play.UpdatedAt = DateTimeOffset.Now;
        if (string.IsNullOrWhiteSpace(play.GameId)) play.GameId = existing.GameId;
        if (play.MarkInBack <= 0 && play.MarkOutBack <= 0)
        {
            play.MarkInBack = existing.MarkInBack;
            play.MarkOutBack = existing.MarkOutBack;
        }
        if (string.IsNullOrWhiteSpace(play.ClipPath)) play.ClipPath = existing.ClipPath;
        if (string.IsNullOrWhiteSpace(play.AnnotationSetId)) play.AnnotationSetId = existing.AnnotationSetId;
        if (string.IsNullOrWhiteSpace(play.AnnotatedClipPath)) play.AnnotatedClipPath = existing.AnnotatedClipPath;
        if (play.Cameras.Count == 0) play.Cameras = existing.Cameras.ToList();
        Plays[index] = play;
        return play;
    }

    /// <summary>Every play, cutup and publish record that still points at this clip. Used before
    /// deleting media so a published cutup can never be broken silently.</summary>
    public MediaReferenceReport CheckClipDeletion(string? clipPath)
    {
        var report = new MediaReferenceReport { ClipPath = (clipPath ?? "").Trim() };
        if (report.ClipPath.Length == 0) return report;
        bool Same(string? path) => ClipPathEquals(path, report.ClipPath);
        var playIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var play in Plays)
        {
            if (!Same(play.ClipPath) && !Same(play.AnnotatedClipPath)) continue;
            playIds.Add(play.Id);
            report.References.Add(new MediaReference
            {
                Kind = "Play", Id = play.Id, Name = play.Label,
                Detail = $"{play.TitleLine} · {play.ClipPath}"
            });
        }
        var cutupIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cutup in Cutups)
        {
            var used = cutup.Entries.Any(entry => entry.Kind == CutupItemKind.Play && playIds.Contains(entry.PlayId));
            if (!used) continue;
            cutupIds.Add(cutup.Id);
            report.References.Add(new MediaReference
            {
                Kind = "Cutup", Id = cutup.Id, Name = cutup.Name,
                Detail = cutup.UseRecipe ? $"recipe · {cutup.Recipe?.Describe() ?? ""}" : $"{cutup.PlayCount} play{(cutup.PlayCount == 1 ? "" : "s")}"
            });
        }
        foreach (var publish in Publishes)
        {
            var usesCutup = cutupIds.Contains(publish.CutupId);
            var outputMatch = publish.Outputs.Any(output => Same(output));
            if (!usesCutup && !outputMatch) continue;
            report.References.Add(new MediaReference
            {
                Kind = "Published cutup", Id = publish.Id,
                Name = publish.CutupName.Length == 0 ? publish.CutupId : publish.CutupName,
                Detail = $"{publish.Kind} · {publish.At:yyyy-MM-dd HH:mm}"
            });
        }
        return report;
    }

    public List<Cutup> CutupsReferencingPlay(string playId) => Cutups.Where(cutup => cutup.Entries.Any(entry =>
        entry.Kind == CutupItemKind.Play && string.Equals(entry.PlayId, playId, StringComparison.OrdinalIgnoreCase))).ToList();

    public List<PublishRecord> PublishesReferencingCutup(string cutupId) => Publishes.Where(publish =>
        string.Equals(publish.CutupId, cutupId, StringComparison.OrdinalIgnoreCase)).ToList();

    public static bool ClipPathEquals(string? left, string? right)
    {
        var a = (left ?? "").Trim();
        var b = (right ?? "").Trim();
        if (a.Length == 0 || b.Length == 0) return false;
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    /// <summary>Deletes a play from the log and from any cutup that uses it. Shared clips stay in the media library.</summary>
    public bool DeletePlay(string playId)
    {
        var removed = Plays.RemoveAll(play => string.Equals(play.Id, playId, StringComparison.OrdinalIgnoreCase)) > 0;
        if (!removed) return false;
        foreach (var cutup in Cutups)
            cutup.Entries.RemoveAll(entry => entry.Kind == CutupItemKind.Play
                && string.Equals(entry.PlayId, playId, StringComparison.OrdinalIgnoreCase));
        return true;
    }

    public PlayRecord? FindPlay(string id) => Plays.FirstOrDefault(play =>
        string.Equals(play.Id, id, StringComparison.OrdinalIgnoreCase));

    public List<PlayRecord> Filter(PlayFilter? filter)
    {
        if (filter is null || filter.IsEmpty) return Plays.ToList();
        return Plays.Where(filter.Matches).ToList();
    }

    public SavedPlayFilter SaveView(SavedPlayFilter view)
    {
        ArgumentNullException.ThrowIfNull(view);
        view.Normalize();
        var index = Views.FindIndex(item => string.Equals(item.Id, view.Id, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) Views[index] = view;
        else Views.Add(view);
        return view;
    }

    public bool DeleteView(string id) => Views.RemoveAll(view => string.Equals(view.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;

    public Cutup SaveCutup(Cutup cutup)
    {
        ArgumentNullException.ThrowIfNull(cutup);
        cutup.Normalize();
        cutup.UpdatedAt = DateTimeOffset.Now;
        var index = Cutups.FindIndex(item => string.Equals(item.Id, cutup.Id, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) Cutups[index] = cutup;
        else Cutups.Add(cutup);
        return cutup;
    }

    public bool DeleteCutup(string id) => Cutups.RemoveAll(cutup => string.Equals(cutup.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;

    /// <summary>
    /// Rebuilds a recipe-driven cutup from its saved filter. Title cards and section breaks stay in
    /// place, matching plays already present stay in their order, and plays logged since the last
    /// build are appended in game order.
    /// </summary>
    public Cutup? RebuildCutup(string cutupId)
    {
        var cutup = Cutups.FirstOrDefault(item => string.Equals(item.Id, cutupId, StringComparison.OrdinalIgnoreCase));
        if (cutup is null) return null;
        return RebuildCutup(cutup);
    }

    public Cutup RebuildCutup(Cutup cutup)
    {
        ArgumentNullException.ThrowIfNull(cutup);
        if (!cutup.UseRecipe) return cutup;
        var recipe = cutup.Recipe?.Copy() ?? new PlayFilter();
        recipe.Normalize();
        var matching = Filter(recipe).ToDictionary(play => play.Id, StringComparer.OrdinalIgnoreCase);
        var rebuilt = new List<CutupEntry>();
        var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in cutup.Entries)
        {
            if (entry.Kind != CutupItemKind.Play)
            {
                rebuilt.Add(entry.Copy());
                continue;
            }
            if (!matching.TryGetValue(entry.PlayId, out var play) || !kept.Add(play.Id)) continue;
            var copy = entry.Copy();
            copy.PlayId = play.Id;
            rebuilt.Add(copy);
        }
        foreach (var play in matching.Values.OrderBy(play => play.Sequence).ThenBy(play => play.CreatedAt))
        {
            if (kept.Contains(play.Id)) continue;
            rebuilt.Add(new CutupEntry { Kind = CutupItemKind.Play, PlayId = play.Id });
        }
        cutup.Entries = rebuilt;
        cutup.Normalize();
        cutup.UpdatedAt = DateTimeOffset.Now;
        return cutup;
    }

    public PublishRecord RecordPublish(PublishRecord publish)
    {
        ArgumentNullException.ThrowIfNull(publish);
        publish.Normalize();
        Publishes.Insert(0, publish);
        if (Publishes.Count > 500) Publishes.RemoveRange(500, Publishes.Count - 500);
        return publish;
    }

    /// <summary>Plays in a cutup in order, skipping deleted plays and reporting their ids.</summary>
    public List<PlayRecord> ResolveCutup(Cutup cutup, out List<string> missingPlayIds)
    {
        ArgumentNullException.ThrowIfNull(cutup);
        missingPlayIds = [];
        var resolved = new List<PlayRecord>();
        foreach (var entry in cutup.Entries.Where(entry => entry.Kind == CutupItemKind.Play))
        {
            var play = FindPlay(entry.PlayId);
            if (play is null) missingPlayIds.Add(entry.PlayId);
            else resolved.Add(play);
        }
        return resolved;
    }
}

/// <summary>Atomic storage for one game's review library with a last-good backup.</summary>
public static class ReviewLibraryStore
{
    static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };
    static readonly object Gate = new();

    public static string PathForGame(string? gameId)
    {
        var clean = (gameId ?? "").Trim();
        if (clean.Length == 0) clean = "game";
        var safe = new string(clean.Select(character =>
            char.IsLetterOrDigit(character) || character is '-' or '_' ? character : '_').ToArray());
        if (safe.Length > 80) safe = safe[..80];
        return AppPaths.Combine("review", safe + ".json");
    }

    public static ReviewLibraryDocument Load(string path, string? gameId = null)
    {
        lock (Gate)
        {
            var backup = path + ".bak";
            foreach (var candidate in new[] { path, backup })
            {
                if (!File.Exists(candidate)) continue;
                try
                {
                    var document = JsonSerializer.Deserialize<ReviewLibraryDocument>(File.ReadAllText(candidate), JsonOptions);
                    if (document is null) continue;
                    if (string.IsNullOrWhiteSpace(document.GameId) && !string.IsNullOrWhiteSpace(gameId))
                        document.GameId = gameId.Trim();
                    document.Normalize();
                    if (candidate == backup)
                    {
                        // Restore the good copy so the next edit starts from a clean file.
                        try { WriteAtomic(path, document); } catch { }
                    }
                    return document;
                }
                catch { }
            }
            var fresh = new ReviewLibraryDocument { GameId = gameId?.Trim() ?? "" };
            fresh.Normalize();
            return fresh;
        }
    }

    public static void Save(ReviewLibraryDocument document, string path)
    {
        ArgumentNullException.ThrowIfNull(document);
        document.Normalize();
        lock (Gate)
        {
            var folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
            if (File.Exists(path))
            {
                try { File.Copy(path, path + ".bak", true); } catch { }
            }
            WriteAtomic(path, document);
        }
    }

    static void WriteAtomic(string path, ReviewLibraryDocument document)
    {
        var temp = path + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(document, JsonOptions));
            File.Move(temp, path, true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }
}

/// <summary>One marked replay clip from b1.3 that is turned into a play record.</summary>
public sealed record LegacyReplayInfo(string ClipPath, string Tags = "", int Rating = 3,
    string GameClock = "", string Period = "", string Score = "", string Label = "");

/// <summary>Moves b1.3 marked replays into the play log without losing tags, rating or clock data.</summary>
public static class PlayMigration
{
    public static List<PlayRecord> FromLegacyReplays(string gameId, GameState? state,
        IEnumerable<LegacyReplayInfo>? replays)
    {
        var plays = new List<PlayRecord>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var index = 0;
        foreach (var replay in (replays ?? []).Where(replay => replay is not null))
        {
            var clip = (replay.ClipPath ?? "").Trim();
            if (clip.Length == 0 || !seen.Add(clip)) continue;
            index++;
            var play = state is not null
                ? PlayRecord.FromGameState(state, gameId)
                : new PlayRecord { GameId = gameId, GameName = "" };
            play.Id = Guid.NewGuid().ToString("N");
            play.Sequence = index;
            play.CreatedAt = play.UpdatedAt = DateTimeOffset.Now;
            play.ClipPath = clip;
            play.Team = "";
            play.Opponent = "";
            play.Rating = Math.Clamp(replay.Rating <= 0 ? 3 : replay.Rating, 1, 5);
            play.Tags = (replay.Tags ?? "").Split([',', ';', '|'],
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (!string.IsNullOrWhiteSpace(replay.GameClock)) play.GameClock = replay.GameClock.Trim();
            if (!string.IsNullOrWhiteSpace(replay.Period)) play.PeriodLabel = replay.Period.Trim();
            if (!string.IsNullOrWhiteSpace(replay.Score)) play.GameValues["Score"] = replay.Score.Trim();
            if (!string.IsNullOrWhiteSpace(replay.Label)) play.Notes = $"Imported replay · {replay.Label.Trim()}";
            play.LegacySource = "b1.3-marked-replay";
            play.Normalize();
            plays.Add(play);
        }
        return plays;
    }

    /// <summary>Adds legacy replays to a library once. Existing plays with the same clip are kept.</summary>
    public static int MergeLegacyReplays(ReviewLibraryDocument document, string gameId, GameState? state,
        IEnumerable<LegacyReplayInfo>? replays)
    {
        ArgumentNullException.ThrowIfNull(document);
        var existingClips = new HashSet<string>(document.Plays.Select(play => play.ClipPath)
            .Where(path => !string.IsNullOrWhiteSpace(path)), StringComparer.OrdinalIgnoreCase);
        var legacy = FromLegacyReplays(gameId, state, (replays ?? []).Where(replay =>
            !string.IsNullOrWhiteSpace(replay.ClipPath) && !existingClips.Contains(replay.ClipPath.Trim())));
        foreach (var play in legacy) document.AddPlay(play);
        return legacy.Count;
    }
}

/// <summary>Builds the printable analyst report and pre-game sheet from the play log.</summary>
public static class AnalystReport
{
    public static string Build(ReviewLibraryDocument document, PlayFilter? filter = null, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        document.Normalize();
        var active = filter?.Copy() ?? new PlayFilter();
        active.Normalize();
        var plays = document.Filter(active);
        var heading = string.IsNullOrWhiteSpace(title)
            ? $"{displayName(document)} · Analyst report"
            : title.Trim();
        var filterText = active.Describe();
        var html = new StringBuilder();
        Header(html, heading, $"{plays.Count} play{(plays.Count == 1 ? "" : "s")} · filter: {E(filterText)}");
        html.AppendLine("<p class=\"filters\"><b>Filters that produced every table:</b> " + E(filterText) + "</p>");

        html.AppendLine("<h2>Summary</h2>");
        html.AppendLine($"<p class=\"summary\">{plays.Count} plays · {plays.Sum(play => play.Yards)} yards · "
            + $"{SuccessRate(plays):0.0}% success · {plays.Count(play => play.PlayType == PlayType.Penalty)} penalties · "
            + $"{plays.Count(play => play.PlayType == PlayType.Turnover)} turnovers</p>");

        html.AppendLine("<h2>Plays by down and distance</h2>");
        Table(html, ["Down", "Distance", "Plays", "Success", "Success rate", "Yards"],
            plays.GroupBy(play => (Down: play.Down, Bucket: DistanceBucket(play.Distance))).OrderBy(group => group.Key.Down).ThenBy(group => group.Key.Bucket)
                .Select(group => new[]
                {
                    group.Key.Down > 0 ? group.Key.Down.ToString(CultureInfo.InvariantCulture) : "—",
                    group.Key.Bucket,
                    group.Count().ToString(CultureInfo.InvariantCulture),
                    group.Count(play => play.Success).ToString(CultureInfo.InvariantCulture),
                    $"{SuccessRate(group):0.0}%",
                    group.Sum(play => play.Yards).ToString(CultureInfo.InvariantCulture)
                }), "No plays in this filter.", "Down and distance");

        html.AppendLine("<h2>Success rate by down</h2>");
        Table(html, ["Down", "Attempts", "Successful", "Success rate"],
            plays.GroupBy(play => play.Down).OrderBy(group => group.Key).Select(group => new[]
            {
                group.Key > 0 ? group.Key.ToString(CultureInfo.InvariantCulture) : "—",
                group.Count().ToString(CultureInfo.InvariantCulture),
                group.Count(play => play.Success).ToString(CultureInfo.InvariantCulture),
                $"{SuccessRate(group):0.0}%"
            }), "No plays in this filter.", "Success by down");

        html.AppendLine("<h2>Yards by play type</h2>");
        Table(html, ["Play type", "Plays", "Total yards", "Average yards", "Success rate"],
            plays.GroupBy(play => play.PlayType).OrderByDescending(group => group.Count()).Select(group => new[]
            {
                group.Key.ToString(),
                group.Count().ToString(CultureInfo.InvariantCulture),
                group.Sum(play => play.Yards).ToString(CultureInfo.InvariantCulture),
                (group.Count() == 0 ? 0 : group.Average(play => play.Yards)).ToString("0.0", CultureInfo.InvariantCulture),
                $"{SuccessRate(group):0.0}%"
            }), "No plays in this filter.", "Yards by play type");

        html.AppendLine("<h2>Penalties by team and period</h2>");
        Table(html, ["Team", "Period", "Penalties", "Yards"],
            plays.Where(play => play.PlayType == PlayType.Penalty)
                .GroupBy(play => (Team: string.IsNullOrWhiteSpace(play.Team) ? "—" : play.Team,
                    Period: string.IsNullOrWhiteSpace(play.PeriodLabel) ? play.Period.ToString(CultureInfo.InvariantCulture) : play.PeriodLabel))
                .OrderBy(group => group.Key.Team).ThenBy(group => group.Key.Period)
                .Select(group => new[]
                {
                    group.Key.Team, group.Key.Period,
                    group.Count().ToString(CultureInfo.InvariantCulture),
                    group.Sum(play => Math.Abs(play.Yards)).ToString(CultureInfo.InvariantCulture)
                }), "No penalties in this filter.", "Penalties");

        html.AppendLine("<h2>Third down and red zone</h2>");
        var third = plays.Where(play => play.Down == 3).ToList();
        var redZone = plays.Where(play => play.FieldZone.Contains("Red", StringComparison.OrdinalIgnoreCase)).ToList();
        Table(html, ["Situation", "Plays", "Successful", "Success rate", "Yards"],
            new[]
            {
                new[] { "Third down", third.Count.ToString(CultureInfo.InvariantCulture), third.Count(play => play.Success).ToString(CultureInfo.InvariantCulture), $"{SuccessRate(third):0.0}%", third.Sum(play => play.Yards).ToString(CultureInfo.InvariantCulture) },
                new[] { "Red zone", redZone.Count.ToString(CultureInfo.InvariantCulture), redZone.Count(play => play.Success).ToString(CultureInfo.InvariantCulture), $"{SuccessRate(redZone):0.0}%", redZone.Sum(play => play.Yards).ToString(CultureInfo.InvariantCulture) }
            }, "No plays in this filter.", "Third down and red zone");

        html.AppendLine("<h2>Player involvement</h2>");
        Table(html, ["Player", "Plays", "Yards", "Success rate"],
            plays.SelectMany(play => PlayerNames(play).Select(name => (Name: name, Play: play)))
                .GroupBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(group => group.Count()).ThenBy(group => group.Key)
                .Select(group => new[]
                {
                    group.Key,
                    group.Count().ToString(CultureInfo.InvariantCulture),
                    group.Sum(item => item.Play.Yards).ToString(CultureInfo.InvariantCulture),
                    $"{SuccessRate(group.Select(item => item.Play)):0.0}%"
                }), "No player was named on a play in this filter.", "Player involvement");

        html.AppendLine("<h2>Plays</h2>");
        Table(html, ["Play", "Type", "Result", "Yards", "Player", "Tags", "Notes"],
            plays.Select(play => new[]
            {
                play.TitleLine, play.PlayType.ToString(), play.Result, play.Yards.ToString(CultureInfo.InvariantCulture),
                play.PlayerName, string.Join(", ", play.Tags), play.Notes
            }), "No plays in this filter.", "Plays");
        html.AppendLine("<p class=\"muted\">ScorePlus analyst report · use your browser's Print command to print this page or save it as a PDF.</p>");
        html.AppendLine("</body></html>");
        return html.ToString();
    }

    /// <summary>The one-page pre-game sheet against a named opponent.</summary>
    public static string BuildPreGameSheet(string opponent, IEnumerable<PlayRecord> plays, PlayFilter? filter = null, string? title = null)
    {
        var wanted = (opponent ?? "").Trim();
        if (wanted.Length == 0) throw new ArgumentException("Name the opponent for the pre-game sheet.", nameof(opponent));
        var list = (plays ?? []).Where(play => play is not null).Select(play =>
        {
            var copy = play.Copy();
            return copy;
        }).ToList();
        var query = filter?.Copy() ?? new PlayFilter();
        query.Opponent = wanted;
        query.Normalize();
        var selected = list.Where(query.Matches).ToList();
        var heading = string.IsNullOrWhiteSpace(title) ? $"Pre-game sheet · vs {wanted}" : title.Trim();
        var html = new StringBuilder();
        Header(html, heading, $"{selected.Count} play{(selected.Count == 1 ? "" : "s")} against {E(wanted)} · filter: {E(query.Describe())}");
        html.AppendLine("<p class=\"filters\"><b>Filters:</b> " + E(query.Describe()) + "</p>");
        html.AppendLine($"<p class=\"summary\">{selected.Count} plays · {selected.Sum(play => play.Yards)} yards · "
            + $"{SuccessRate(selected):0.0}% success</p>");
        html.AppendLine("<h2>Tendencies by play type</h2>");
        Table(html, ["Play type", "Plays", "Share", "Yards", "Average", "Success rate"],
            selected.GroupBy(play => play.PlayType).OrderByDescending(group => group.Count()).Select(group => new[]
            {
                group.Key.ToString(),
                group.Count().ToString(CultureInfo.InvariantCulture),
                selected.Count == 0 ? "0%" : $"{group.Count() * 100.0 / selected.Count:0.0}%",
                group.Sum(play => play.Yards).ToString(CultureInfo.InvariantCulture),
                (group.Count() == 0 ? 0 : group.Average(play => play.Yards)).ToString("0.0", CultureInfo.InvariantCulture),
                $"{SuccessRate(group):0.0}%"
            }), "No plays against this opponent.", "Opponent tendencies");
        html.AppendLine("<h2>Third down and red zone</h2>");
        var third = selected.Where(play => play.Down == 3).ToList();
        var red = selected.Where(play => play.FieldZone.Contains("Red", StringComparison.OrdinalIgnoreCase)).ToList();
        html.AppendLine($"<p class=\"summary\">Third down: {third.Count(play => play.Success)}/{third.Count} "
            + $"({SuccessRate(third):0.0}%) · Red zone: {red.Count(play => play.Success)}/{red.Count} ({SuccessRate(red):0.0}%)</p>");
        html.AppendLine("<h2>Top players</h2>");
        Table(html, ["Player", "Plays", "Yards", "Success rate"],
            selected.SelectMany(play => PlayerNames(play).Select(name => (Name: name, Play: play)))
                .GroupBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(group => group.Count()).ThenBy(group => group.Key).Take(12)
                .Select(group => new[]
                {
                    group.Key, group.Count().ToString(CultureInfo.InvariantCulture),
                    group.Sum(item => item.Play.Yards).ToString(CultureInfo.InvariantCulture),
                    $"{SuccessRate(group.Select(item => item.Play)):0.0}%"
                }), "No players named.", "Top players");
        html.AppendLine("<p class=\"muted\">ScorePlus pre-game sheet · print or save as PDF.</p>");
        html.AppendLine("</body></html>");
        return html.ToString();
    }

    static string displayName(ReviewLibraryDocument document)
    {
        var first = document.Plays.FirstOrDefault();
        if (first is null) return "Game";
        var name = string.IsNullOrWhiteSpace(first.GameName) ? $"{first.HomeTeam} vs {first.AwayTeam}" : first.GameName;
        return $"{name} · {first.HomeAbbreviation} {first.HomeScore} — {first.AwayScore} {first.AwayAbbreviation}";
    }

    static void Header(StringBuilder html, string title, string subtitle)
    {
        html.AppendLine("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\">");
        html.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        html.AppendLine($"<title>{E(title)}</title>");
        html.AppendLine("<style>");
        html.AppendLine("""
            :root{--ink:#17212b;--muted:#64748b;--line:#d7dee7;--soft:#f1f5f9;--accent:#0f9b74}
            *{box-sizing:border-box}
            body{font:15px/1.5 "Segoe UI",Arial,sans-serif;max-width:1000px;margin:36px auto;padding:0 20px;color:var(--ink);background:#fff}
            h1{font-size:26px;margin:0 0 4px}
            h2{font-size:12px;text-transform:uppercase;letter-spacing:.09em;color:var(--muted);margin:24px 0 8px;border-bottom:2px solid var(--soft);padding-bottom:6px}
            .muted{color:var(--muted)} .summary{font-weight:600;margin:8px 0}
            .filters{background:var(--soft);border-radius:8px;padding:8px 12px;font-size:13px}
            table{border-collapse:collapse;width:100%;margin-top:8px;font-size:13px}
            th,td{text-align:left;padding:6px 8px;border-bottom:1px solid var(--line);vertical-align:top}
            th{background:var(--soft);font-size:11px;text-transform:uppercase;letter-spacing:.05em;color:#475569}
            .scroller{overflow-x:auto}
            @media print{body{margin:0;max-width:none;padding:0}h2{margin-top:18px}tr{break-inside:avoid}}
            """);
        html.AppendLine("</style></head><body>");
        html.AppendLine($"<h1>{E(title)}</h1>");
        html.AppendLine($"<div class=\"muted\">{subtitle} · generated {DateTime.Now:yyyy-MM-dd HH:mm}</div>");
    }

    static void Table(StringBuilder html, string[] headers, IEnumerable<string[]> rows, string empty, string caption)
    {
        var materialized = rows.ToList();
        if (materialized.Count == 0)
        {
            html.AppendLine($"<p class=\"muted\">{E(caption)}: {E(empty)}</p>");
            return;
        }
        html.AppendLine($"<div class=\"scroller\"><table aria-label=\"{E(caption)}\"><thead><tr>"
            + string.Concat(headers.Select(header => $"<th>{E(header)}</th>")) + "</tr></thead><tbody>");
        foreach (var row in materialized)
        {
            html.AppendLine("<tr>" + string.Concat(row.Select(value => $"<td>{E(value)}</td>")) + "</tr>");
        }
        html.AppendLine("</tbody></table></div>");
    }

    static IEnumerable<string> PlayerNames(PlayRecord play)
    {
        var names = new List<string>();
        if (!string.IsNullOrWhiteSpace(play.PlayerName)) names.Add(play.PlayerName.Trim());
        names.AddRange(play.Teammates.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim()));
        return names.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    static double SuccessRate(IEnumerable<PlayRecord> plays)
    {
        var list = plays.ToList();
        return list.Count == 0 ? 0 : list.Count(play => play.Success) * 100.0 / list.Count;
    }

    static string DistanceBucket(int distance) => distance <= 0 ? "Unknown" : distance <= 3 ? "Short (1-3)" : distance <= 6 ? "Medium (4-6)" : "Long (7+)";

    static string E(string? value) => WebUtility.HtmlEncode(value ?? "");
}
