using System.Text.Json.Serialization;

namespace Scoreboard.Core;

/// <summary>One operation in a macro. Steps run in list order when the macro button is pressed.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MacroActionKind
{
    Score,
    SetDown,
    SetTimeouts,
    SetGameClock,
    SetPlayClock,
    SetTimeoutClock,
    SetPeriod,
    PlayVideo,
    /// <summary>Switch one library source off air: a camera, microphone, speaker or playing clip.</summary>
    TakeOffAir,
    RosterStat,
    /// <summary>Puts a chosen roster player on the graphic for one side, like a click in Rosters.</summary>
    PlayerOnAir,
    /// <summary>Any button on the operator console, identified by its action id.</summary>
    Control,
    /// <summary>A sport-specific counter or flag, set to an exact value or changed by a delta.</summary>
    SportValue,
    /// <summary>Football: the yards needed for a first down.</summary>
    SetFootballDistance,
    /// <summary>Football: the ball's yard line, from 0 to 50.</summary>
    SetFootballBallSpot,
    /// <summary>Which side has possession.</summary>
    SetPossession,
    /// <summary>A custom value from the console's values card.</summary>
    CustomValue,
    /// <summary>Copy any live game value into a custom value, e.g. the game clock into Last ball snapped.</summary>
    CopyValue,
    /// <summary>Pause before running the next step, in seconds.</summary>
    Wait,
    /// <summary>Put a library clip or live source on air without restarting a source already live.</summary>
    PutOnAir,
    /// <summary>Switch a display to a layout. The layout goes on air immediately.</summary>
    SwitchLayout,
    /// <summary>Raise or clear a referee flag for one side.</summary>
    PenaltyFlag,
    /// <summary>Start, stop, toggle or reset one of the game's clocks.</summary>
    ClockControl,
    /// <summary>Start, stop, toggle or reset a custom value that is a clock.</summary>
    CustomClock,
    /// <summary>The words the audience clock prints instead of a time: the clock, Final, or End of Reg.</summary>
    ClockMessage,
    /// <summary>Set a library item's own level, or mute and unmute a speaker bus.</summary>
    MediaVolume,
    /// <summary>Replace the news ticker's headlines.</summary>
    TickerNews,
    /// <summary>Run another saved macro's steps at this point.</summary>
    RunMacro,
    /// <summary>A heading in the step list. It runs nothing; it keeps a long macro readable.</summary>
    Note,
    /// <summary>Replay speed, setting up a replay at a point, and starting it on air.</summary>
    Replay,
    /// <summary>Publish one storyboard scene, using the scene's transition and layout.</summary>
    StoryboardScene,
    /// <summary>Set or clear a real WPF layer effect on one element of a layout.</summary>
    LayerEffect,
    /// <summary>Show or hide one layer (element) of a layout. Home is true for visible.</summary>
    LayoutLayer,
    /// <summary>Show or hide every layer of a Display Studio group. Home is true for visible.</summary>
    LayoutGroup,
    /// <summary>Take a saved layout state, with that state's own hand-over.</summary>
    LayoutState,
    /// <summary>Show or hide every layer that prints a chosen data field, on one layout or all layouts. Home is true for visible.</summary>
    LayoutData,
    /// <summary>Fire a venue moment: graphic, lighting, audio and devices on one GO.</summary>
    VenueMoment,
    /// <summary>Send one value to a venue device (OSC, MIDI, DMX, HTTP, serial or IR).</summary>
    VenueSend,
    /// <summary>Change which layout a live layout object (a layout placed on another layout) shows.</summary>
    LayoutObject
}

/// <summary>What starts a macro automatically when its automation triggers match.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MacroTriggerKind
{
    /// <summary>A camera is taken on air. The output filter can name a feed, source or PGM.</summary>
    CameraTaken,
    /// <summary>A switching transition is used.</summary>
    TransitionUsed
}

/// <summary>
/// One automatic trigger saved on a macro. The macro editor writes these; the desktop automation
/// service matches them against camera takes and transitions while the show runs.
/// </summary>
public sealed class MacroAutomationTrigger
{
    public MacroTriggerKind Kind { get; set; }
    public bool Enabled { get; set; } = true;
    /// <summary>Camera index for a CameraTaken trigger; -1 matches any camera.</summary>
    public int CameraIndex { get; set; } = -1;
    /// <summary>Readable camera name kept beside the index for older or rebuilt shows.</summary>
    public string CameraLabel { get; set; } = "";
    /// <summary>Empty matches any output; "PGM" matches the programme bus; otherwise a feed, source or master name.</summary>
    public string Output { get; set; } = "";
    /// <summary>Empty matches any transition; otherwise a transition key, enum name, saved clip or video name.</summary>
    public string Transition { get; set; } = "";

    public MacroAutomationTrigger Copy() => new()
    {
        Kind = Kind,
        Enabled = Enabled,
        CameraIndex = CameraIndex,
        CameraLabel = CameraLabel,
        Output = Output,
        Transition = Transition
    };

    public void Normalize()
    {
        if (!Enum.IsDefined(Kind)) Kind = MacroTriggerKind.CameraTaken;
        CameraIndex = Math.Clamp(CameraIndex, -1, 999);
        CameraLabel = CleanName(CameraLabel, 80);
        if (CameraLabel is "Any" or "Any camera" or "*") CameraLabel = "";
        Output = CleanName(Output, 120);
        if (Output is "Any" or "Any output" or "*") Output = "";
        Transition = CleanName(Transition, 120);
        if (Transition is "Any" or "Any transition" or "*") Transition = "";
    }

    static string CleanName(string? value, int max)
    {
        var text = string.Join(" ", (value ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length > max ? text[..max] : text;
    }

    [JsonIgnore]
    public string Summary => Kind == MacroTriggerKind.TransitionUsed
        ? $"Transition · {(Transition.Length == 0 ? "any transition" : Transition)}"
        : $"Camera taken · {(CameraIndex < 0 ? "any camera" : $"Camera {CameraIndex + 1}{(CameraLabel.Length == 0 ? "" : " · " + CameraLabel)}")} · {(Output.Length == 0 ? "any feed/source/PGM" : Output)}";
}

/// <summary>A single console, media or roster change saved inside a macro.</summary>
public sealed class MacroAction
{
    public MacroActionKind Kind { get; set; }

    /// <summary>True for the home side, false for the visitors.</summary>
    public bool Home { get; set; } = true;

    /// <summary>Points to add for a score action.</summary>
    public int Amount { get; set; } = 1;

    /// <summary>The target value for a set action, or the amount for a roster stat.</summary>
    public int Value { get; set; }

    /// <summary>Add to the current roster stat instead of replacing it.</summary>
    public bool Delta { get; set; }

    /// <summary>
    /// Let this step publish its change immediately. When false the step stays staged until
    /// Update Output is pressed. Media steps always bypass, because playback is never staged.
    /// </summary>
    public bool BypassOutput { get; set; }

    /// <summary>The video path, console action id, or sport-control id for this step.</summary>
    public string Path { get; set; } = "";
    /// <summary>A readable name for a console action or sport value, kept for the step list.</summary>
    public string Label { get; set; } = "";
    public string PlayerId { get; set; } = "";
    public string PlayerName { get; set; } = "";
    public string StatName { get; set; } = "";
    /// <summary>The display a SwitchLayout or LayerEffect step targets.</summary>
    public string DisplayId { get; set; } = "";

    /// <summary>The layout a LayerEffect step targets. Empty means the display's published layout.</summary>
    public string LayoutId { get; set; } = "";

    /// <summary>
    /// When set on a layout layer, group, state or data step, the step runs only while this layout is
    /// on air for its display. Empty always runs the step.
    /// </summary>
    public string OnlyIfLayoutId { get; set; } = "";

    /// <summary>How long a Wait step pauses before the next step runs.</summary>
    public double WaitSeconds { get; set; } = 1;

    /// <summary>A Replay step's playback speed, from 0.1x to 2.0x. Zero leaves the speed alone.</summary>
    public double ReplaySpeed { get; set; }

    /// <summary>Free text for a step: a ticker headline list, or the words of a Note heading.</summary>
    public string Text { get; set; } = "";

    /// <summary>A media level step mutes or unmutes a speaker bus instead of setting a level.</summary>
    public bool Mute { get; set; }

    /// <summary>For a mute step, true leaves the bus muted and false puts it back on.</summary>
    public bool Muted { get; set; }

    public MacroAction Copy() => new()
    {
        Kind = Kind,
        Home = Home,
        Amount = Amount,
        Value = Value,
        Delta = Delta,
        BypassOutput = BypassOutput,
        Path = Path,
        Label = Label,
        DisplayId = DisplayId,
        LayoutId = LayoutId,
        OnlyIfLayoutId = OnlyIfLayoutId,
        PlayerId = PlayerId,
        PlayerName = PlayerName,
        StatName = StatName,
        WaitSeconds = WaitSeconds,
        ReplaySpeed = ReplaySpeed,
        Text = Text,
        Mute = Mute,
        Muted = Muted
    };

    public void Normalize()
    {
        Path = (Path ?? "").Trim();
        Label = (Label ?? "").Trim();
        DisplayId = (DisplayId ?? "").Trim();
        LayoutId = (LayoutId ?? "").Trim();
        OnlyIfLayoutId = (OnlyIfLayoutId ?? "").Trim();
        PlayerId = (PlayerId ?? "").Trim();
        PlayerName = (PlayerName ?? "").Trim();
        StatName = (StatName ?? "").Trim();
        Text = (Text ?? "").Trim();
        if (Text.Length > 400) Text = Text[..400];
        Amount = Math.Clamp(Amount, -999, 999);
        Value = Math.Clamp(Value, -999, 9999);
        WaitSeconds = Math.Clamp(double.IsFinite(WaitSeconds) ? WaitSeconds : 1, 0, 60);
        ReplaySpeed = ReplaySpeed <= 0 || !double.IsFinite(ReplaySpeed)
            ? 0
            : Math.Clamp(ReplaySpeed, 0.1, 2.0);
    }

    [JsonIgnore]
    public string Summary => Kind switch
    {
        MacroActionKind.Score => $"{(Home ? "Home" : "Visitors")} score {(Amount >= 0 ? "+" : "−")}{Math.Abs(Amount)}",
        MacroActionKind.SetDown => $"Down {Value}",
        MacroActionKind.SetTimeouts => $"{(Home ? "Home" : "Visitors")} timeouts {Value}",
        MacroActionKind.SetGameClock => $"Game Clock {GameEngine.FormatClock(Value)}",
        MacroActionKind.SetPlayClock => $"Play clock {Value}s",
        MacroActionKind.SetTimeoutClock => $"Timeout clock {Value}s",
        MacroActionKind.SetPeriod => $"Period {Value}",
        MacroActionKind.PlayVideo => $"Media · {(string.IsNullOrWhiteSpace(Label) ? System.IO.Path.GetFileName(Path) : Label)}",
        MacroActionKind.TakeOffAir => $"Off air · {(string.IsNullOrWhiteSpace(Label) ? System.IO.Path.GetFileName(Path) : Label)}",
        MacroActionKind.RosterStat => $"{(Home ? "Home" : "Visitors")} · {PlayerName} · {StatName} {(Delta ? (Value >= 0 ? "+" : "−") + Math.Abs(Value) : "= " + Value)}",
        MacroActionKind.PlayerOnAir => $"{(Home ? "Home" : "Visitors")} · player on air · {(string.IsNullOrWhiteSpace(PlayerName) ? "no player chosen" : PlayerName)}",
        MacroActionKind.Control => $"Console · {(string.IsNullOrWhiteSpace(Label) ? Path : Label)}",
        MacroActionKind.SportValue => $"{(string.IsNullOrWhiteSpace(Label) ? Path : Label)} {(Delta ? (Value >= 0 ? "+ " : "− ") + Math.Abs(Value) : "= " + Value)}",
        MacroActionKind.SetFootballDistance => $"Distance to go · {Value} yd",
        MacroActionKind.SetFootballBallSpot => $"Ball spot · {Value} yd",
        MacroActionKind.SetPossession => $"{(Home ? "Home" : "Visitors")} possession",
        MacroActionKind.CustomValue => $"{(string.IsNullOrWhiteSpace(Label) ? Path : Label)} {(Delta ? (Value >= 0 ? "+ " : "− ") + Math.Abs(Value) : "= " + Value)}",
        MacroActionKind.CopyValue => $"Copy {SourceLabel} → {(string.IsNullOrWhiteSpace(Label) ? Path : Label)}",
        MacroActionKind.Wait => $"Wait {WaitSeconds:0.##}s",
        MacroActionKind.PutOnAir => $"On air · {(string.IsNullOrWhiteSpace(Label) ? System.IO.Path.GetFileName(Path) : Label)}",
        MacroActionKind.SwitchLayout => $"Display layout · {(string.IsNullOrWhiteSpace(Label) ? Path : Label)}",
        MacroActionKind.PenaltyFlag => Value == 0
            ? $"Clear flag · {(Home ? "Home" : "Visitors")}"
            : $"Flag down · {(Home ? "Home" : "Visitors")} · {(string.IsNullOrWhiteSpace(Path) ? "flag" : Path)}",
        MacroActionKind.ClockControl => $"{ClockTitle} · {ClockVerb}{(ClockVerb == "reset" && Amount > 0 ? $" to {Amount}s" : "")}",
        MacroActionKind.CustomClock => $"Custom clock · {(string.IsNullOrWhiteSpace(Label) ? "custom value" : Label)} · {ClockVerb}",
        MacroActionKind.ClockMessage => Math.Clamp(Value, 0, 3) switch
        {
            1 => "Clock message · Final",
            2 => "Clock message · End of regulation",
            3 => "Clock message · Halftime",
            _ => "Clock message · the time"
        },
        MacroActionKind.MediaVolume => Mute
            ? $"{(Muted ? "Mute" : "Unmute")} · {MediaName}"
            : $"Level {Math.Clamp(Value, 0, 100)}% · {MediaName}",
        MacroActionKind.TickerNews => $"Ticker headlines · {HeadlineCount} line{(HeadlineCount == 1 ? "" : "s")}",
        MacroActionKind.RunMacro => $"Run macro · {(string.IsNullOrWhiteSpace(Label) ? Path : Label)}",
        MacroActionKind.Note => string.IsNullOrWhiteSpace(Text) ? "Note" : $"▸ {Text}",
        MacroActionKind.Replay => ReplayTitle,
        MacroActionKind.StoryboardScene => $"Storyboard scene · {(string.IsNullOrWhiteSpace(Label) ? Path : Label)}",
        MacroActionKind.LayerEffect => $"Layer effect · {(string.IsNullOrWhiteSpace(Label) ? Path : Label)} · " +
            $"{(Value == 1 ? "blur" : Value == 2 ? "glow" : "none")}{ (Value == 0 ? "" : $" {(Math.Clamp(Amount, 0, 100))}%") }",
        MacroActionKind.LayoutLayer => $"Layer · {(string.IsNullOrWhiteSpace(Label) ? Path : Label)} {(Home ? "on" : "off")}{LayoutGuardSuffix}",
        MacroActionKind.LayoutGroup => $"Group · {(string.IsNullOrWhiteSpace(Label) ? Path : Label)} {(Home ? "on" : "off")}{LayoutGuardSuffix}",
        MacroActionKind.LayoutState => $"State · {(string.IsNullOrWhiteSpace(Label) ? Path : Label)}{LayoutGuardSuffix}",
        MacroActionKind.LayoutData => $"Data · {(string.IsNullOrWhiteSpace(Label) ? Path : Label)} {(Home ? "on" : "off")}{LayoutGuardSuffix}",
        MacroActionKind.VenueMoment => $"Moment · {(string.IsNullOrWhiteSpace(Label) ? Path : Label)}",
        MacroActionKind.VenueSend => $"Device · {(string.IsNullOrWhiteSpace(Label) ? Path : Label)} · {Value}",
        MacroActionKind.LayoutObject => $"Layout object · {(string.IsNullOrWhiteSpace(Label) ? Path : Label)}{LayoutGuardSuffix}",
        _ => Kind.ToString()
    };

    [JsonIgnore]
    string LayoutGuardSuffix => string.IsNullOrWhiteSpace(OnlyIfLayoutId) ? "" : " · if on chosen layout";

    [JsonIgnore]
    string ClockTitle => (Path ?? "").Trim().ToLowerInvariant() switch
    {
        "play" => "Play clock",
        "timeout" => "Timeout clock",
        "shot" => "Shot clock",
        "stoppage" => "Stoppage clock",
        _ => "Game Clock"
    };

    [JsonIgnore]
    string ClockVerb => Math.Clamp(Value, 0, 3) switch
    {
        0 => "start",
        1 => "stop",
        2 => "toggle",
        _ => "reset"
    };

    [JsonIgnore]
    string ReplayTitle => (Path ?? "").Trim().ToLowerInvariant() switch
    {
        "speed" => $"Replay speed · {Math.Clamp(ReplaySpeed, 0.1, 2) * 100:0}%",
        "prepare" => $"Set up replay · {WaitSeconds:0.#}s back",
        "start" => "Start Replay",
        "playpause" => "Play/Pause replay",
        "live" => "Return to live",
        _ => "Replay"
    };

    [JsonIgnore]
    string MediaName => string.IsNullOrWhiteSpace(Label) ? System.IO.Path.GetFileName(Path) : Label;

    [JsonIgnore]
    string SourceLabel => MacroValueSources.LabelFor(Text);

    [JsonIgnore]
    int HeadlineCount => (Text ?? "").Split(['\r', '\n', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length;
}

/// <summary>One live value a macro can copy into a custom value.</summary>
public sealed record MacroValueSource(string Id, string Label, string Token)
{
    public override string ToString() => Label;
}

/// <summary>
/// The catalogue behind "Copy a value to a custom value". It exposes the fixed game bindings,
/// every custom value, every sport control and the selected players' fields as one list, so a
/// macro can capture a clock, a down, a score or a roster stat without hard-coded special cases.
/// </summary>
public static class MacroValueSources
{
    public static IReadOnlyList<MacroValueSource> Build(GameState state)
    {
        var values = new List<MacroValueSource>
        {
            new("game-clock", "Game Clock", "{{GAME_CLOCK}}"),
            new("play-clock", "Play clock", "{{PLAY_CLOCK}}"),
            new("stoppage", "Stoppage time", "{{STOPPAGE}}"),
            new("down-distance", "Down & distance", "{{DOWNS}}"),
            new("down", "Down", "{{DOWN}}"),
            new("to-go", "Distance to go", "{{TO_GO}}"),
            new("ball-spot", "Ball spot", "{{BALL_SIDE_SPOT}}"),
            new("period", "Period", "{{PERIOD}}"),
            new("home-score", "Home score", "{{HOME_SCORE}}"),
            new("away-score", "Visitors score", "{{AWAY_SCORE}}"),
            new("home-record", "Home record", "{{HOME_RECORD}}"),
            new("away-record", "Visitors record", "{{AWAY_RECORD}}"),
            new("home-division", "Home division record", "{{HOME_DIVISION_RECORD}}"),
            new("away-division", "Visitors division record", "{{AWAY_DIVISION_RECORD}}"),
            new("home-ranking", "Home ranking", "{{HOME_RANKING}}"),
            new("away-ranking", "Visitors ranking", "{{AWAY_RANKING}}"),
            new("possession", "Possession", "{{POSSESSION}}"),
            new("timeouts", "Timeouts", "{{TIMEOUTS}}"),
            new("penalty", "Flag", "{{PENALTY_TYPE}}")
        };
        values.AddRange(state.Stats.Select(stat => new MacroValueSource($"stat:{stat.Id}", $"Custom value · {stat.Name}", $"{{{{STAT:{stat.Name}}}}}")));
        values.AddRange(state.Controls.Select(control => new MacroValueSource($"sport:{control.Id}", $"Sport · {control.Label}", $"{{{{SPORT:{control.Id}}}}}")));
        foreach (var home in new[] { true, false })
        {
            var roster = RosterStore.Book.Find(home ? state.HomeRosterId : state.AwayRosterId);
            var side = home ? "Home" : "Visitors";
            foreach (var field in PlayerFields.All(roster, state.SportId))
                values.Add(new MacroValueSource($"player:{(home ? "home" : "away")}:{field}",
                    $"{side} player · {field}", $"{{{{PLAYER:{(home ? "HOME" : "AWAY")}:{field}}}}}"));
        }
        return values;
    }

    public static string LabelFor(string? token)
    {
        var clean = (token ?? "").Trim();
        if (clean.Length == 0) return "a value";
        return clean.Replace("{{", string.Empty).Replace("}}", string.Empty).Replace('_', ' ').ToLowerInvariant();
    }
}

/// <summary>A row of macro buttons saved with the game.</summary>
public sealed class SavedMacro
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Label { get; set; } = "New macro";
    /// <summary>Optional button color, stored as a hex string. Empty uses the theme accent.</summary>
    public string Color { get; set; } = "";
    /// <summary>Legacy row-break hint for boards saved before explicit grid cells.</summary>
    public bool StartNewRow { get; set; }
    /// <summary>The board row this button occupies. -1 means place it automatically.</summary>
    public int Row { get; set; } = -1;
    /// <summary>The board column this button occupies. -1 means place it automatically.</summary>
    public int Column { get; set; } = -1;
    /// <summary>The board page this macro belongs to. Page 0 is the first page.</summary>
    public int Page { get; set; }

    /// <summary>When set, this macro belongs to one display output's own section (A, B, LIVE or
    /// PREVIEW) instead of a numbered page. Output sections keep their buttons out of the page
    /// list, so a director can build a display-specific board without it mixing with the show pages.</summary>
    public string OutputSlot { get; set; } = "";

    /// <summary>How many board columns this tile spans: 1 or 2. A wide tile reads at a glance.</summary>
    public int ColumnSpan { get; set; } = 1;

    /// <summary>How many board rows this tile spans: 1 or 2. A tall tile suits a show step.</summary>
    public int RowSpan { get; set; } = 1;
    public List<MacroAction> Actions { get; set; } = [];
    /// <summary>False pauses this macro's automatic triggers without deleting them.</summary>
    public bool AutomationEnabled { get; set; } = true;
    /// <summary>Automatic triggers that run this macro when a camera is taken or a transition is used.</summary>
    public List<MacroAutomationTrigger> Triggers { get; set; } = [];

    public SavedMacro Copy() => new()
    {
        Id = Id,
        Label = Label,
        Color = Color,
        StartNewRow = StartNewRow,
        Row = Row,
        Column = Column,
        Page = Page,
        OutputSlot = OutputSlot,
        ColumnSpan = ColumnSpan,
        RowSpan = RowSpan,
        Actions = (Actions ?? []).Select(action => action.Copy()).ToList(),
        AutomationEnabled = AutomationEnabled,
        Triggers = (Triggers ?? []).Select(trigger => trigger.Copy()).ToList()
    };

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Label = (Label ?? "").Trim();
        if (Label.Length == 0) Label = "Macro";
        Color = (Color ?? "").Trim();
        // A malformed color is not a reason to drop the macro; it just falls back to the accent.
        if (Color.Length is not (7 or 9) || Color[0] != '#' || !Color[1..].All(char.IsAsciiHexDigit)) Color = "";
        Row = Math.Clamp(Row, -1, 999);
        Column = Math.Clamp(Column, -1, 999);
        Page = Math.Clamp(Page, 0, 98);
        OutputSlot = (OutputSlot ?? "").Trim().ToUpperInvariant();
        if (OutputSlot.Length > 16) OutputSlot = OutputSlot[..16];
        ColumnSpan = Math.Clamp(ColumnSpan, 1, 2);
        RowSpan = Math.Clamp(RowSpan, 1, 2);
        Actions ??= [];
        Actions = Actions.Where(action => action is not null).Take(80).ToList();
        foreach (var action in Actions) action.Normalize();
        Triggers ??= [];
        Triggers = Triggers.Where(trigger => trigger is not null).Take(12).ToList();
        foreach (var trigger in Triggers) trigger.Normalize();
    }

    [JsonIgnore]
    public int ActionCount => Actions?.Count ?? 0;
}