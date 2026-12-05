using System.Globalization;

namespace Scoreboard.Core;

/// <summary>One value a plain scoreboard can be made to show.</summary>
public sealed record ScoreboardFieldOption(string Value, string Name)
{
    public override string ToString() => Name;
}

/// <summary>
/// The data that can be routed to a generic board. A board is a dumb display: it has a port, a
/// number of digits and a field, and ScorePlus sends it the digits for that field whenever they
/// change. That is what lets a two-digit board show the play clock while another board on the same
/// machine carries the score, the game clock or the period.
/// </summary>
public static class ScoreboardFields
{
    public const string PlayClock = "PlayClock";
    public const string ShotClock = "ShotClock";
    public const string GameClock = "GameClock";
    public const string GameSeconds = "GameSeconds";
    public const string HomeScore = "HomeScore";
    public const string AwayScore = "AwayScore";
    public const string Period = "Period";
    public const string HomeTimeouts = "HomeTimeouts";
    public const string AwayTimeouts = "AwayTimeouts";
    public const string Down = "Down";
    public const string ToGo = "ToGo";
    public const string HomeFouls = "HomeFouls";
    public const string AwayFouls = "AwayFouls";
    public const string Balls = "Balls";
    public const string Strikes = "Strikes";
    public const string Outs = "Outs";

    public static IReadOnlyList<ScoreboardFieldOption> All { get; } =
    [
        new(PlayClock, "Play clock (seconds)"),
        new(ShotClock, "Shot clock (seconds)"),
        new(GameClock, "Game clock (MMSS)"),
        new(GameSeconds, "Game clock (total seconds)"),
        new(HomeScore, "Home score"),
        new(AwayScore, "Away score"),
        new(Period, "Period / quarter / inning"),
        new(HomeTimeouts, "Home timeouts"),
        new(AwayTimeouts, "Away timeouts"),
        new(Down, "Down"),
        new(ToGo, "Yards to go"),
        new(HomeFouls, "Home fouls"),
        new(AwayFouls, "Away fouls"),
        new(Balls, "Balls"),
        new(Strikes, "Strikes"),
        new(Outs, "Outs")
    ];

    public static string NameOf(string? field) =>
        All.FirstOrDefault(option => string.Equals(option.Value, field, StringComparison.OrdinalIgnoreCase))?.Name
        ?? "Play clock (seconds)";

    /// <summary>The number a board showing this field should display right now.</summary>
    public static int Value(string? field, GameState state) => (field ?? PlayClock) switch
    {
        ShotClock => state.ShotClockSeconds,
        // A four-digit game clock board is sent minutes then seconds, e.g. 11:59 becomes 1159.
        GameClock => (state.ClockSeconds / 60) * 100 + (state.ClockSeconds % 60),
        GameSeconds => state.ClockSeconds,
        HomeScore => state.HomeScore,
        AwayScore => state.AwayScore,
        Period => state.Period,
        HomeTimeouts => state.HomeTimeouts,
        AwayTimeouts => state.AwayTimeouts,
        Down => state.Down,
        ToGo => state.YardsToGo,
        HomeFouls => state.HomeFouls,
        AwayFouls => state.AwayFouls,
        Balls => state.Balls,
        Strikes => state.Strikes,
        Outs => state.Outs,
        _ => state.PlayClockSeconds
    };
}

/// <summary>
/// One generic scoreboard on its own serial port. Everything the wire needs is configurable,
/// because plain boards disagree about framing: the digits can be wrapped in a prefix and suffix,
/// and the line can end with a carriage return, a newline, both or nothing.
/// </summary>
public sealed class ScoreboardOutput
{
    public bool Enabled { get; set; } = true;
    public string Name { get; set; } = "Generic board";
    public string Port { get; set; } = "";
    public int BaudRate { get; set; } = 9600;
    public string Field { get; set; } = ScoreboardFields.PlayClock;
    public int Digits { get; set; } = 2;
    public string Prefix { get; set; } = "";
    public string Suffix { get; set; } = "";
    public string LineEnding { get; set; } = "CR";

    public static IReadOnlyList<string> LineEndings { get; } = ["None", "CR", "LF", "CRLF"];

    public ScoreboardOutput Copy() => new()
    {
        Enabled = Enabled,
        Name = Name,
        Port = Port,
        BaudRate = BaudRate,
        Field = Field,
        Digits = Digits,
        Prefix = Prefix,
        Suffix = Suffix,
        LineEnding = LineEnding
    };

    public void Normalize()
    {
        Name = string.IsNullOrWhiteSpace(Name) ? "Generic board" : Name.Trim();
        Port = (Port ?? "").Trim();
        BaudRate = Math.Clamp(BaudRate, 300, 921600);
        Digits = Math.Clamp(Digits, 1, 6);
        Prefix ??= "";
        Suffix ??= "";
        Field = ScoreboardFields.All.Any(option => option.Value == Field) ? Field : ScoreboardFields.PlayClock;
        LineEnding = LineEndings.Contains(LineEnding ?? "") ? LineEnding! : "CR";
    }

    /// <summary>True when this board has somewhere to send to and is switched on.</summary>
    public bool IsWired => Enabled && !string.IsNullOrWhiteSpace(Port);

    /// <summary>The exact bytes, as text, for the current game.</summary>
    public string Render(GameState state) => RenderValue(ScoreboardFields.Value(Field, state));

    /// <summary>
    /// Digits are right-aligned and zero-padded, and a value wider than the board keeps its last
    /// digits — how a real two-digit board shows a score of 100 as 00 rather than refusing it.
    /// </summary>
    public string RenderValue(int value)
    {
        var text = Math.Max(0, value).ToString(CultureInfo.InvariantCulture);
        if (text.Length > Digits) text = text[^Digits..];
        else text = text.PadLeft(Digits, '0');
        return Prefix + text + Suffix + LineEnding switch
        {
            "None" => "",
            "LF" => "\n",
            "CRLF" => "\r\n",
            _ => "\r"
        };
    }
}
