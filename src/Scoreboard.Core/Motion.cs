using System.Globalization;
using System.Text.Json;

namespace Scoreboard.Core;

/// <summary>What a clip is for: a hand-over between graphics, or motion a value follows.</summary>
public enum MotionKind { Transition, Animation }

/// <summary>
/// What a keyframe moves. X and Y are design pixels, ScaleX/ScaleY and Scale are factors,
/// Rotate and SkewX/SkewY are degrees, Opacity is 0–1 and Blur is a pixel radius. The extra
/// targets let a timeline change an item's box, text size or outline as well as its transform.
/// </summary>
public enum MotionTarget
{
    X, Y, Scale, ScaleX, ScaleY, Rotate, Opacity, Blur, SkewX, SkewY,
    Width, Height, FontSize, BorderThickness, TextOpacity, BackgroundOpacity, BorderOpacity
}

/// <summary>
/// How a value approaches a key. <see cref="Step"/> holds the previous value and jumps at the key,
/// which is how an operator asks for a deliberate cut inside an otherwise smooth move.
/// </summary>
public enum MotionEase { Linear, In, Out, InOut, Back, Bounce, Elastic, Step }

/// <summary>Which part of an element a color keyframe paints.</summary>
public enum MotionColorRole { Text, Background, Border }

/// <summary>Which side a score-triggered take belongs to.</summary>
public enum MotionScoreSide { Any, Home, Away }

/// <summary>
/// What kind of temporary art a timeline piece draws. Video is not one of them: a video box is a
/// layout element made in the Display Studio, so a hand-over only carries text, logos and shapes.
/// </summary>
public enum MotionPieceKind { Text, Logo, Shape }

/// <summary>One keyframe on a numeric track: at <see cref="Time"/> seconds, the value is <see cref="Value"/>.</summary>
public sealed class MotionKey
{
    public double Time { get; set; }
    public double Value { get; set; }
    /// <summary>How the value approaches this key from the one before it.</summary>
    public MotionEase Ease { get; set; } = MotionEase.Out;

    public MotionKey() { }

    public MotionKey(double time, double value, MotionEase ease = MotionEase.Out)
    {
        Time = time;
        Value = value;
        Ease = ease;
    }

    public MotionKey Copy() => new(Time, Value, Ease);
}

/// <summary>Every keyframe for one property, in time order.</summary>
public sealed class MotionTrack
{
    public MotionTarget Target { get; set; }
    /// <summary>
    /// The piece this track drives: empty for the whole graphic, otherwise an element id or the id
    /// of a temporary piece that exists only while the transition runs.
    /// </summary>
    public string PieceId { get; set; } = "";
    public List<MotionKey> Keys { get; set; } = [];

    public MotionTrack() { }

    public MotionTrack(MotionTarget target, params (double Time, double Value)[] keys)
    {
        Target = target;
        foreach (var (time, value) in keys) Keys.Add(new MotionKey(time, value));
    }

    public double End => Keys.Count == 0 ? 0 : Keys.Max(key => key.Time);

    public MotionTrack Copy() => new()
    {
        Target = Target,
        PieceId = PieceId,
        Keys = Keys.Select(key => key.Copy()).ToList()
    };

    /// <summary>The value at a moment, so the editor can print what the preview is doing.</summary>
    public double? ValueAt(double time)
    {
        if (Keys.Count == 0) return null;
        var keys = Keys.OrderBy(key => key.Time).ToList();
        if (time <= keys[0].Time) return keys[0].Value;
        if (time >= keys[^1].Time) return keys[^1].Value;
        for (var index = 1; index < keys.Count; index++)
        {
            var to = keys[index];
            if (time > to.Time) continue;
            var from = keys[index - 1];
            var span = Math.Max(0.0001, to.Time - from.Time);
            var amount = (time - from.Time) / span;
            // The key's own easing shapes the approach into it, which is what the preview shows.
            amount = MotionCurves.Apply(amount, to.Ease);
            return from.Value + (to.Value - from.Value) * amount;
        }
        return keys[^1].Value;
    }

    public void Normalize(double seconds)
    {
        Keys ??= [];
        Keys = Keys.Take(64).Select(key => key ?? new MotionKey()).ToList();
        foreach (var key in Keys)
        {
            key.Time = Math.Clamp(Finite(key.Time), 0, Math.Max(0, seconds));
            key.Value = Math.Clamp(Finite(key.Value), -100000, 100000);
            if (!Enum.IsDefined(key.Ease)) key.Ease = MotionEase.Out;
        }
        // Two keys at the same instant make an impossible ramp; the later one wins.
        Keys = Keys.OrderBy(key => key.Time).GroupBy(key => Math.Round(key.Time, 3)).Select(group => group.Last()).ToList();
        if (Keys.Count == 0) Keys.Add(new MotionKey(0, 0));
    }

    static double Finite(double value) => double.IsFinite(value) ? value : 0;
}

/// <summary>A color keyframe: at <see cref="Time"/> seconds, the role reaches <see cref="Color"/>.</summary>
public sealed class ColorKey
{
    public double Time { get; set; }
    public string Color { get; set; } = "#FFFFFFFF";

    public ColorKey() { }

    public ColorKey(double time, string color)
    {
        Time = time;
        Color = color;
    }

    public ColorKey Copy() => new(Time, Color);
}

/// <summary>Every color keyframe for one role of an element, in time order.</summary>
public sealed class ColorTrack
{
    public MotionColorRole Role { get; set; }
    /// <summary>The piece this color track paints; empty means the whole graphic.</summary>
    public string PieceId { get; set; } = "";
    public List<ColorKey> Keys { get; set; } = [];

    public ColorTrack() { }

    public ColorTrack(MotionColorRole role, params (double Time, string Color)[] keys)
    {
        Role = role;
        foreach (var (time, color) in keys) Keys.Add(new ColorKey(time, color));
    }

    public ColorTrack Copy() => new()
    {
        Role = Role,
        PieceId = PieceId,
        Keys = Keys.Select(key => key.Copy()).ToList()
    };

    /// <summary>The blended color at a moment, as #AARRGGBB, or null when the track has no keys.</summary>
    public string? ColorAt(double time)
    {
        if (Keys.Count == 0) return null;
        var keys = Keys.OrderBy(key => key.Time).ToList();
        if (time <= keys[0].Time) return keys[0].Color;
        if (time >= keys[^1].Time) return keys[^1].Color;
        for (var index = 1; index < keys.Count; index++)
        {
            var to = keys[index];
            if (time > to.Time) continue;
            var from = keys[index - 1];
            var span = Math.Max(0.0001, to.Time - from.Time);
            var amount = Math.Clamp((time - from.Time) / span, 0, 1);
            return MotionColors.Mix(from.Color, to.Color, amount);
        }
        return keys[^1].Color;
    }

    public void Normalize(double seconds)
    {
        Keys ??= [];
        Keys = Keys.Take(64).Select(key => key ?? new ColorKey()).ToList();
        foreach (var key in Keys)
        {
            key.Time = Math.Clamp(double.IsFinite(key.Time) ? key.Time : 0, 0, Math.Max(0, seconds));
            if (!IsColor(key.Color)) key.Color = "#FFFFFFFF";
        }
        Keys = Keys.OrderBy(key => key.Time).GroupBy(key => Math.Round(key.Time, 3)).Select(group => group.Last()).ToList();
    }

    static bool IsColor(string? value)
    {
        var text = (value ?? "").Trim();
        if (text.Length < 4 || text[0] != '#') return false;
        return text[1..].Length is 3 or 4 or 6 or 8 && text[1..].All(Uri.IsHexDigit);
    }
}

/// <summary>
/// A piece that exists only for the length of a hand-over — a flash card, a strap, a wipe bar.
/// It is stored inside the clip, not on the layout, and is drawn only while the transition runs.
/// </summary>
public sealed class MotionPiece
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Piece";
    public MotionPieceKind Kind { get; set; } = MotionPieceKind.Text;
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 240;
    public double Height { get; set; } = 90;
    public string Fill { get; set; } = "#FF0B6B50";
    public string Border { get; set; } = "#FF38D7A3";
    public double BorderThickness { get; set; } = 2;
    public string Text { get; set; } = "";
    public string TextColor { get; set; } = "#FFFFFFFF";
    public double FontSize { get; set; } = 28;
    public double Opacity { get; set; } = 1;
    /// <summary>A logo piece follows this side's logo from the game, exactly like a logo element.</summary>
    public ScorebugLogoSide Logo { get; set; } = ScorebugLogoSide.None;
    /// <summary>A shape piece's silhouette.</summary>
    public ScorebugShape Shape { get; set; } = ScorebugShape.Rectangle;
    /// <summary>Only show this piece for a score of this size. 0 means every score.</summary>
    public int TriggerAmount { get; set; }
    public MotionScoreSide TriggerSide { get; set; }

    public MotionPiece Copy() => new()
    {
        Id = Id,
        Name = Name,
        Kind = Kind,
        X = X,
        Y = Y,
        Width = Width,
        Height = Height,
        Fill = Fill,
        Border = Border,
        BorderThickness = BorderThickness,
        Text = Text,
        TextColor = TextColor,
        FontSize = FontSize,
        Opacity = Opacity,
        Logo = Logo,
        Shape = Shape,
        TriggerAmount = TriggerAmount,
        TriggerSide = TriggerSide
    };

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        if (string.IsNullOrWhiteSpace(Name)) Name = "Piece";
        if (!Enum.IsDefined(Kind)) Kind = MotionPieceKind.Text;
        if (!Enum.IsDefined(Logo)) Logo = ScorebugLogoSide.None;
        if (!Enum.IsDefined(Shape)) Shape = ScorebugShape.Rectangle;
        X = Math.Clamp(double.IsFinite(X) ? X : 0, -7680, 7680);
        Y = Math.Clamp(double.IsFinite(Y) ? Y : 0, -7680, 7680);
        Width = Math.Clamp(double.IsFinite(Width) ? Width : 240, 4, 7680);
        Height = Math.Clamp(double.IsFinite(Height) ? Height : 90, 4, 7680);
        BorderThickness = Math.Clamp(double.IsFinite(BorderThickness) ? BorderThickness : 2, 0, 40);
        FontSize = Math.Clamp(double.IsFinite(FontSize) ? FontSize : 28, 6, 480);
        Opacity = Math.Clamp(double.IsFinite(Opacity) ? Opacity : 1, 0, 1);
        Fill = string.IsNullOrWhiteSpace(Fill) ? "#FF0B6B50" : Fill;
        Border = string.IsNullOrWhiteSpace(Border) ? "#FF38D7A3" : Border;
        TextColor = string.IsNullOrWhiteSpace(TextColor) ? "#FFFFFFFF" : TextColor;
        TriggerAmount = Math.Clamp(TriggerAmount, 0, 999);
        if (!Enum.IsDefined(TriggerSide)) TriggerSide = MotionScoreSide.Any;
        Name = Name.Trim();
    }

    public bool MatchesTrigger(int amount, bool home) =>
        (TriggerAmount == 0 || TriggerAmount == Math.Abs(amount))
        && (TriggerSide == MotionScoreSide.Any || TriggerSide == (home ? MotionScoreSide.Home : MotionScoreSide.Away));
}

/// <summary>
/// One leg of a clip: the way a graphic leaves ("Exit"), the way it arrives ("Enter"), the loop it
/// runs while it is up ("Motion"), or the flourish a new value plays ("Value").
/// </summary>
public sealed class MotionPhase
{
    public string Name { get; set; } = "Enter";
    public bool Enabled { get; set; } = true;
    public double Seconds { get; set; } = 0.4;
    /// <summary>
    /// Animations only: this take plays when a score of this size is pressed. 0 is the normal take.
    /// A clip can carry a +3 take, a +6 take and a normal fallback in one file.
    /// </summary>
    public int TriggerAmount { get; set; }
    public MotionScoreSide TriggerSide { get; set; }
    public List<MotionTrack> Tracks { get; set; } = [];
    public List<ColorTrack> Colors { get; set; } = [];

    public MotionPhase() { }

    public MotionPhase(string name, double seconds)
    {
        Name = name;
        Seconds = seconds;
    }

    public bool IsEmpty => Tracks.Count == 0 && Colors.Count == 0;

    public bool IsTriggered => TriggerAmount > 0 || TriggerSide != MotionScoreSide.Any;

    /// <summary>
    /// Which leg of a hand-over this take belongs to: Exit or Enter. A +6 take is named
    /// "Enter +6", so the leg is the first word rather than the whole name.
    /// </summary>
    public string Leg
    {
        get
        {
            var name = (Name ?? "").Trim();
            if (name.StartsWith("exit", StringComparison.OrdinalIgnoreCase)) return "Exit";
            if (name.StartsWith("enter", StringComparison.OrdinalIgnoreCase)) return "Enter";
            return name;
        }
    }

    public bool MatchesTrigger(int amount, bool home) =>
        (TriggerAmount == 0 || TriggerAmount == Math.Abs(amount))
        && (TriggerSide == MotionScoreSide.Any || TriggerSide == (home ? MotionScoreSide.Home : MotionScoreSide.Away));

    public string TriggerLabel => TriggerAmount > 0
        ? $"{TriggerSide switch { MotionScoreSide.Home => "Home ", MotionScoreSide.Away => "Away ", _ => "" }}+{TriggerAmount}"
        : TriggerSide == MotionScoreSide.Any ? "Any score" : $"{TriggerSide} score";

    public MotionPhase Copy() => new()
    {
        Name = Name,
        Enabled = Enabled,
        Seconds = Seconds,
        TriggerAmount = TriggerAmount,
        TriggerSide = TriggerSide,
        Tracks = Tracks.Select(track => track.Copy()).ToList(),
        Colors = Colors.Select(track => track.Copy()).ToList()
    };

    /// <summary>Adds a track for a property on one piece, or returns the one that already exists.</summary>
    public MotionTrack Track(MotionTarget target, string pieceId = "")
    {
        var track = Tracks.FirstOrDefault(candidate => candidate.Target == target
            && string.Equals(candidate.PieceId ?? "", pieceId ?? "", StringComparison.OrdinalIgnoreCase));
        if (track is not null) return track;
        track = new MotionTrack { Target = target, PieceId = pieceId ?? "" };
        Tracks.Add(track);
        return track;
    }

    public ColorTrack Color(MotionColorRole role, string pieceId = "")
    {
        var track = Colors.FirstOrDefault(candidate => candidate.Role == role
            && string.Equals(candidate.PieceId ?? "", pieceId ?? "", StringComparison.OrdinalIgnoreCase));
        if (track is not null) return track;
        track = new ColorTrack { Role = role, PieceId = pieceId ?? "" };
        Colors.Add(track);
        return track;
    }

    /// <summary>
    /// The numeric keys that actually drive one piece. A whole-graphic key is a default for items
    /// that do not key that property themselves: an item with its own opacity keys is not also
    /// driven by the graphic-wide fade. Applying both made every item appear and disappear together
    /// again, however far its row had been dragged on the timeline.
    /// </summary>
    public List<MotionTrack> TracksFor(string? pieceId)
    {
        if (string.IsNullOrWhiteSpace(pieceId))
            return Tracks.Where(track => string.IsNullOrWhiteSpace(track.PieceId)).ToList();
        var id = pieceId.Trim();
        var scoped = Tracks
            .Where(track => string.Equals((track.PieceId ?? "").Trim(), id, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var own = scoped.Select(track => track.Target).ToHashSet();
        scoped.AddRange(Tracks.Where(track => string.IsNullOrWhiteSpace(track.PieceId) && !own.Contains(track.Target)));
        return scoped;
    }

    /// <summary>
    /// The color keys that drive one piece: an item's own color for a role beats the
    /// whole-graphic color of that role, so a scoped recolor is not painted over.
    /// </summary>
    public List<ColorTrack> ColorsFor(string? pieceId)
    {
        if (string.IsNullOrWhiteSpace(pieceId))
            return Colors.Where(track => string.IsNullOrWhiteSpace(track.PieceId)).ToList();
        var id = pieceId.Trim();
        var scoped = Colors
            .Where(track => string.Equals((track.PieceId ?? "").Trim(), id, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var own = scoped.Select(track => track.Role).ToHashSet();
        scoped.AddRange(Colors.Where(track => string.IsNullOrWhiteSpace(track.PieceId) && !own.Contains(track.Role)));
        return scoped;
    }

    public void Normalize()
    {
        Tracks ??= [];
        Colors ??= [];
        Seconds = Math.Clamp(double.IsFinite(Seconds) ? Seconds : 0.4, 0, 30);
        TriggerAmount = Math.Clamp(TriggerAmount, 0, 999);
        if (!Enum.IsDefined(TriggerSide)) TriggerSide = MotionScoreSide.Any;
        if (string.IsNullOrWhiteSpace(Name)) Name = "Phase";
        // A keyframe authored later than the phase used to be clamped to the phase's old length, so
        // a step such as "hide the home record at 1.50s" in a 0.4s phase silently became a key at
        // 0.4s (and often a no-op). A later key is a deliberate moment: stretch the phase to it.
        var authored = Tracks.Where(track => track?.Keys is not null)
            .SelectMany(track => track!.Keys)
            .Select(key => double.IsFinite(key?.Time ?? 0) ? key!.Time : 0)
            .Concat(Colors.Where(track => track?.Keys is not null)
                .SelectMany(track => track!.Keys)
                .Select(key => double.IsFinite(key?.Time ?? 0) ? key!.Time : 0))
            .DefaultIfEmpty(0).Max();
        if (authored > Seconds) Seconds = Math.Clamp(authored, 0, 30);
        Tracks = Tracks.Take(24).Where(track => track is not null).ToList();
        foreach (var track in Tracks)
        {
            track.PieceId = (track.PieceId ?? "").Trim();
            if (!Enum.IsDefined(track.Target)) track.Target = MotionTarget.Opacity;
            track.Normalize(Seconds);
        }
        // One track per property on each piece: two would fight over the same transform.
        Tracks = Tracks.GroupBy(track => (track.Target, track.PieceId)).Select(group => group.First()).ToList();
        Colors = Colors.Take(12).Where(track => track is not null).ToList();
        foreach (var track in Colors)
        {
            track.PieceId = (track.PieceId ?? "").Trim();
            if (!Enum.IsDefined(track.Role)) track.Role = MotionColorRole.Text;
            track.Normalize(Seconds);
        }
        Colors = Colors.GroupBy(track => (track.Role, track.PieceId)).Select(group => group.First()).ToList();
    }
}

/// <summary>
/// One row of an animation's score-speed table: a signed score change and how long the take should
/// run for it. Amounts are matched exactly first, then by size, so +6 can be brisker than +3 and a
/// correction can keep its own pace.
/// </summary>
public sealed class ScoreSpeedRule
{
    public int Amount { get; set; } = 3;
    public double Seconds { get; set; } = 1;

    public ScoreSpeedRule Copy() => new() { Amount = Amount, Seconds = Seconds };

    public string Label => $"{(Amount > 0 ? "+" : "−")}{Math.Abs(Amount)} · {Seconds:0.##}s";
}

/// <summary>
/// A saved transition (<c>.spt</c>) or animation (<c>.spa</c>): the phases a graphic runs through,
/// the keyframes on every property in each phase, and the color keys that travel with them.
/// It is stored on the element or layout that uses it, so saving a layout or a game saves it too,
/// and it is written on its own when the operator exports it from a maker.
/// </summary>
public sealed class MotionClip
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Untitled";
    public MotionKind Kind { get; set; } = MotionKind.Transition;
    public string Notes { get; set; } = "";
    /// <summary>Animations: keep running for as long as the graphic is up.</summary>
    public bool Loop { get; set; }
    /// <summary>Animations: run back the other way instead of jumping to the first key.</summary>
    public bool PingPong { get; set; }
    /// <summary>Animations: play this when the element's value changes, rather than all the time.</summary>
    public bool UseOnValueChange { get; set; }
    /// <summary>The layout this timeline was authored against; the editor reopens on it.</summary>
    public string TimelineLayoutId { get; set; } = "";
    /// <summary>How far apart ordered items start inside one leg of the timeline, in seconds.</summary>
    public double ItemStagger { get; set; } = 0.08;
    public List<MotionPhase> Phases { get; set; } = [];

    /// <summary>Text, logos and shapes that exist only while this clip runs.</summary>
    public List<MotionPiece> Pieces { get; set; } = [];

    /// <summary>
    /// Transitions: the order the layout's items leave and arrive in. Item ids not listed here run
    /// with the phase, so a clip saved before the timeline existed plays exactly as it used to.
    /// </summary>
    public List<string> PieceOrder { get; set; } = [];

    /// <summary>
    /// Where an individual item starts, in seconds after its phase begins. A value here replaces
    /// the order × gap default, so dragging one row later on the timeline moves that item alone and
    /// the renderer starts it at exactly the time the builder shows.
    /// </summary>
    public Dictionary<string, double> ItemStarts { get; set; } = [];

    /// <summary>
    /// How long an animation runs for a score change. A bigger score can finish faster: +3 over
    /// two seconds, +6 over one. The amount is signed, so a correction can have its own speed.
    /// </summary>
    public List<ScoreSpeedRule> ScoreSpeeds { get; set; } = [];

    /// <summary>
    /// The piece id a key carries when it is meant for the whole graphic. A value change never uses
    /// it, so a score motion animates its own layer instead of fading the entire layout to black.
    /// </summary>
    public const string CanvasPieceId = "*canvas*";

    /// <summary>The start offset for an item: an explicit start first, else its slot in the order.</summary>
    public double StartFor(string? id, int order)
    {
        if (!string.IsNullOrWhiteSpace(id) && ItemStarts is { } starts
            && starts.TryGetValue(id, out var start) && double.IsFinite(start))
            return Math.Clamp(start, 0, 30);
        return order <= 0 ? 0 : order * Math.Clamp(ItemStagger, 0, 1.5);
    }

    /// <summary>
    /// The latest start among the given items: a row's own start first, otherwise its ordered slot
    /// times the gap. The renderer and the timeline both need this to know when the last item really
    /// finishes, so a delayed row is never cut off and the timeline really reaches its end.
    /// </summary>
    public double LongestStart(IEnumerable<string?>? ids)
    {
        var ranks = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in PieceOrder ?? [])
            if (!string.IsNullOrWhiteSpace(id) && !ranks.ContainsKey(id)) ranks[id] = ranks.Count;
        var longest = 0.0;
        foreach (var id in ids ?? [])
        {
            if (string.IsNullOrWhiteSpace(id)) continue;
            var start = StartFor(id, ranks.TryGetValue(id, out var rank) ? rank : -1);
            if (start > longest) longest = start;
        }
        return longest;
    }

    /// <summary>
    /// The whole clip including every item's own start: the true end of the timeline. Includes the
    /// starts of rows that are not in the order, which is exactly the case a dragged row creates.
    /// </summary>
    public double TimelineSeconds
    {
        get
        {
            var ids = new List<string>(PieceOrder ?? []);
            if (ItemStarts is not null) ids.AddRange(ItemStarts.Keys);
            return TotalSeconds + LongestStart(ids);
        }
    }

    /// <summary>A short line for lists: how many phases, tracks and color keys the clip holds.</summary>
    public string Summary
    {
        get
        {
            var tracks = Phases.Sum(phase => phase.Tracks.Count);
            var colors = Phases.Sum(phase => phase.Colors.Sum(track => track.Keys.Count));
            var pieces = Pieces.Count > 0 ? " · " + Pieces.Count + (Pieces.Count == 1 ? " piece" : " pieces") : "";
            return $"{Phases.Count} phase{(Phases.Count == 1 ? "" : "s")} · {tracks} track{(tracks == 1 ? "" : "s")} · {colors} color key{(colors == 1 ? "" : "s")} · {TotalSeconds:0.##}s{pieces}";
        }
    }

    public double TotalSeconds => Phases.Where(phase => phase.Enabled).Sum(phase => Math.Max(0, phase.Seconds));

    /// <summary>
    /// The length picked for a score change, or null when the clip keeps its authored length. An
    /// exact signed rule wins (+3 and -3 can differ); otherwise the same size of change matches.
    /// </summary>
    public double? SecondsForScore(int amount)
    {
        if (amount == 0 || ScoreSpeeds is not { Count: > 0 }) return null;
        var rule = ScoreSpeeds.FirstOrDefault(candidate => candidate.Amount == amount)
            ?? ScoreSpeeds.FirstOrDefault(candidate => Math.Abs(candidate.Amount) == Math.Abs(amount));
        return rule is null ? null : Math.Clamp(rule.Seconds, 0.05, 30);
    }

    /// <summary>
    /// The playback rate that turns a take's authored length into the length picked for this score.
    /// A +6 with a two-second take and a one-second rule plays at 2× so the celebration still fits.
    /// </summary>
    public double SpeedForScore(int amount, double authoredSeconds, double? secondsOverride = null)
    {
        var wanted = secondsOverride is { } chosen && double.IsFinite(chosen)
            ? Math.Clamp(chosen, 0.05, 30)
            : SecondsForScore(amount);
        if (wanted is null || authoredSeconds < 0.001) return 1;
        return Math.Clamp(authoredSeconds / wanted.Value, 0.001, 1000);
    }

    public MotionPhase? Phase(string name) =>
        Phases.FirstOrDefault(phase => string.Equals(phase.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The phase that plays as the graphic arrives, or the first enabled one.</summary>
    public MotionPhase? EnterPhase => Phase("Enter") ?? Phases.FirstOrDefault(phase => phase.Enabled);

    /// <summary>The phase that plays as the graphic leaves; transitions only.</summary>
    public MotionPhase? ExitPhase => Phase("Exit");

    /// <summary>
    /// The Exit or Enter take to play for a score of this size. A hand-over can carry a +6 take
    /// and a +3 take beside the untriggered one, so a touchdown and a field goal arrive
    /// differently; the untriggered take stays the fallback for every other switch.
    /// </summary>
    public MotionPhase? TransitionPhaseFor(string leg, int amount, bool home)
    {
        var takes = Phases.Where(phase => phase.Enabled && !phase.IsEmpty
            && string.Equals(phase.Leg, leg, StringComparison.OrdinalIgnoreCase)).ToList();
        if (takes.Count == 0) return null;
        if (amount != 0)
        {
            var exact = takes.FirstOrDefault(phase => phase.TriggerAmount > 0
                && phase.TriggerAmount == Math.Abs(amount) && phase.MatchesTrigger(amount, home));
            if (exact is not null) return exact;
        }
        return takes.FirstOrDefault(phase => !phase.IsTriggered) ?? takes[0];
    }

    /// <summary>The arrival take for a score change; the untriggered arrival when there is no take.</summary>
    public MotionPhase? EnterPhaseFor(int amount, bool home) =>
        TransitionPhaseFor("Enter", amount, home) ?? EnterPhase;

    /// <summary>The departure take for a score change; the untriggered departure when there is no take.</summary>
    public MotionPhase? ExitPhaseFor(int amount, bool home) =>
        TransitionPhaseFor("Exit", amount, home) ?? ExitPhase;

    /// <summary>
    /// The take a value change should play. A triggered take wins for the exact score and side;
    /// otherwise the untriggered take is the fallback. This is what keeps a +3 pop-up off a +6.
    /// </summary>
    public MotionPhase? ValuePhaseFor(int amount, bool home)
    {
        var takes = Phases.Where(phase => phase.Enabled && !phase.IsEmpty).ToList();
        if (amount != 0)
        {
            var exact = takes.FirstOrDefault(phase => phase.TriggerAmount > 0
                && phase.TriggerAmount == Math.Abs(amount) && phase.MatchesTrigger(amount, home));
            if (exact is not null) return exact;
        }
        return takes.FirstOrDefault(phase => !phase.IsTriggered) ?? takes.FirstOrDefault();
    }

    public MotionPhase? ValuePhaseFor(GameState? state) =>
        ValuePhaseFor(state?.LastScoreAmount ?? 0, state?.LastScoreHome ?? true);

    /// <summary>Pieces that belong in a score-triggered take. Untriggered pieces appear in every take.</summary>
    public List<MotionPiece> PiecesForTrigger(int amount, bool home) =>
        Pieces.Where(piece => piece.MatchesTrigger(amount, home)).ToList();

    public bool IsEmpty => (Phases.Count == 0 || Phases.All(phase => phase.IsEmpty)) && Pieces.Count == 0;

    public MotionClip Copy(string? name = null)
    {
        var json = JsonSerializer.Serialize(this);
        var copy = JsonSerializer.Deserialize<MotionClip>(json) ?? new MotionClip();
        copy.Id = Guid.NewGuid().ToString("N");
        if (!string.IsNullOrWhiteSpace(name)) copy.Name = name.Trim();
        copy.Normalize();
        return copy;
    }

    /// <summary>
    /// A deep copy that keeps this clip's identity. A library clip and the copies embedded on a
    /// layout or element share an id, so a dropdown recognises the clip that is in use and saving
    /// it again updates the same entry instead of adding a duplicate.
    /// </summary>
    public MotionClip Snapshot()
    {
        var copy = Copy();
        copy.Id = Id;
        return copy;
    }

    public void Normalize()
    {
        Phases ??= [];
        Phases = Phases.Take(8).Where(phase => phase is not null).ToList();
        foreach (var phase in Phases) phase.Normalize();
        if (string.IsNullOrWhiteSpace(Name)) Name = Kind == MotionKind.Transition ? "Untitled transition" : "Untitled animation";
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        if (!Enum.IsDefined(Kind)) Kind = MotionKind.Transition;
        Notes ??= "";
        TimelineLayoutId = (TimelineLayoutId ?? "").Trim();
        ItemStagger = Math.Clamp(double.IsFinite(ItemStagger) ? ItemStagger : 0.08, 0, 1.5);
        PieceOrder ??= [];
        PieceOrder = PieceOrder.Take(60).Where(id => !string.IsNullOrWhiteSpace(id)).ToList();
        ScoreSpeeds ??= [];
        ScoreSpeeds = ScoreSpeeds
            .Where(rule => rule is not null && rule.Amount != 0)
            .Select(rule => new ScoreSpeedRule
            {
                Amount = Math.Clamp(rule.Amount, -999, 999),
                Seconds = Math.Clamp(double.IsFinite(rule.Seconds) ? rule.Seconds : 1, 0.05, 30)
            })
            .GroupBy(rule => rule.Amount)
            .Select(group => group.First())
            .Take(12)
            .ToList();
        ItemStarts ??= [];
        ItemStarts = ItemStarts
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Key) && double.IsFinite(pair.Value))
            .Take(60)
            .ToDictionary(pair => pair.Key.Trim(), pair => Math.Clamp(pair.Value, 0, 30));
        Pieces ??= [];
        // A clip saved while the makers still offered a video box keeps that piece's retired kind.
        // It is dropped, because a video box is a layout element in the Display Studio now: leaving
        // it behind would draw an unplaced empty plate in the middle of every hand-over.
        Pieces = Pieces.Take(24).Where(piece => piece is not null && Enum.IsDefined(piece.Kind)).ToList();
        var seenPieces = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var piece in Pieces)
        {
            if (string.IsNullOrWhiteSpace(piece.Id) || !seenPieces.Add(piece.Id))
            {
                piece.Id = Guid.NewGuid().ToString("N");
                seenPieces.Add(piece.Id);
            }
            piece.Normalize();
        }
        if (Kind == MotionKind.Transition)
        {
            // A hand-over is always an exit and an arrival, even if one leg is empty.
            if (Phase("Exit") is null) Phases.Insert(0, new MotionPhase("Exit", 0.25));
            if (Phase("Enter") is null) Phases.Add(new MotionPhase("Enter", 0.35));
        }
        else if (Phases.Count == 0)
        {
            Phases.Add(new MotionPhase(UseOnValueChange ? "Value" : "Motion", 0.8));
        }
    }

    public static string TargetLabel(MotionTarget target) => target switch
    {
        MotionTarget.X => "Move X (px)",
        MotionTarget.Y => "Move Y (px)",
        MotionTarget.Scale => "Scale (factor)",
        MotionTarget.ScaleX => "Scale X (factor)",
        MotionTarget.ScaleY => "Scale Y (factor)",
        MotionTarget.Rotate => "Rotate (degrees)",
        MotionTarget.Opacity => "Opacity (0–1)",
        MotionTarget.Blur => "Blur (px)",
        MotionTarget.SkewX => "Skew X (degrees)",
        MotionTarget.SkewY => "Skew Y (degrees)",
        MotionTarget.Width => "Width (px)",
        MotionTarget.Height => "Height (px)",
        MotionTarget.FontSize => "Text size (px)",
        MotionTarget.BorderThickness => "Border width (px)",
        MotionTarget.TextOpacity => "Text opacity (0–1)",
        MotionTarget.BackgroundOpacity => "Background opacity (0–1)",
        MotionTarget.BorderOpacity => "Border opacity (0–1)",
        _ => target.ToString()
    };

    public static string RoleLabel(MotionColorRole role) => role switch
    {
        MotionColorRole.Text => "Text color",
        MotionColorRole.Background => "Background color",
        MotionColorRole.Border => "Border color",
        _ => role.ToString()
    };

    // ---------- starting points ----------

    public static MotionClip NewTransition(string name = "New transition") => new()
    {
        Name = name,
        Kind = MotionKind.Transition,
        Phases =
        [
            new MotionPhase("Exit", 0.22)
            {
                Tracks = [new MotionTrack(MotionTarget.Opacity, (0, 1), (0.22, 0))],
                Colors = []
            },
            new MotionPhase("Enter", 0.35)
            {
                Tracks = [new MotionTrack(MotionTarget.Opacity, (0, 0), (0.35, 1))],
                Colors = []
            }
        ]
    };

    public static MotionClip NewAnimation(string name = "New animation", bool onValueChange = false) => new()
    {
        Name = name,
        Kind = MotionKind.Animation,
        UseOnValueChange = onValueChange,
        Loop = !onValueChange,
        Phases =
        [
            new MotionPhase(onValueChange ? "Value" : "Motion", 0.9)
            {
                Tracks = [new MotionTrack(MotionTarget.Scale, (0, 1), (0.45, 1.08), (0.9, 1))],
                Colors = []
            }
        ]
    };

    public static IReadOnlyList<string> TransitionPresets =>
    [
        "Dissolve", "Wipe left", "Wipe right", "Push up", "Push down",
        "Zoom through", "Flip card", "Swing", "Blur cut", "Color wash"
    ];

    public static IReadOnlyList<string> AnimationPresets =>
    [
        "Bob", "Sway", "Pulse", "Spin", "Breathe", "Shimmer",
        "Ticker roll", "Slide in", "Pop in", "Color cycle",
        "Shrink wheel", "Flip", "Spin flip"
    ];

    /// <summary>
    /// The motions a score change can play. These are value takes, not ambient loops: the wheel
    /// rolls up, the number fades or slides in, and the mark settles. An ambient loop such as Bob
    /// or Sway belongs to a layer's own animation, so it is not offered here.
    /// </summary>
    public static IReadOnlyList<string> ScoreAnimationPresets =>
    [
        "Wheel up", "Wheel down", "Fade", "Pop", "Slide left", "Slide right",
        "Zoom in", "Zoom out", "Shrink wheel", "Spin", "Flip", "Spin flip", "Bounce", "Flash"
    ];

    /// <summary>Builds the Spin flip tracks at a chosen lift, in design pixels above the start.</summary>
    public static List<MotionTrack> SpinFlipTracksFor(double seconds, double jumpHeight) => SpinFlipTracks(seconds, jumpHeight);

    /// <summary>One numeric track with the exact easing each key approaches with.</summary>
    static MotionTrack Keyed(MotionTarget target, params (double Time, double Value, MotionEase Ease)[] keys)
    {
        var track = new MotionTrack { Target = target };
        foreach (var (time, value, ease) in keys) track.Keys.Add(new MotionKey(time, value, ease));
        return track;
    }

    /// <summary>
    /// The studio's Jump + flip turn: lift off, flip through a full 360° on the vertical axis and
    /// land. The key frames and easing are the built-in Jump + flip's: ease-out lift, eased flip
    /// and drift, ease-in landing. Every key ends on the phase's own length so a score rule's
    /// seconds stretch the whole turn instead of stopping part way.
    /// </summary>
    static List<MotionTrack> SpinFlipTracks(double seconds, double jumpHeight = 20)
    {
        var lift = Math.Clamp(double.IsFinite(jumpHeight) ? jumpHeight : 20, 0, 300);
        return
        [
        Keyed(MotionTarget.Y, (0, 0, MotionEase.Out), (seconds * 0.30, -lift, MotionEase.Out),
            (seconds * 0.75, -lift, MotionEase.Linear), (seconds, 0, MotionEase.In)),
        Keyed(MotionTarget.ScaleX, (0, 1, MotionEase.Linear), (seconds * 0.12, 1, MotionEase.Linear),
            (seconds * 0.30, 0, MotionEase.InOut), (seconds * 0.46, -1, MotionEase.InOut),
            (seconds * 0.62, 0, MotionEase.InOut), (seconds * 0.78, 1, MotionEase.InOut),
            (seconds, 1, MotionEase.Linear)),
        Keyed(MotionTarget.X, (0, 0, MotionEase.Linear), (seconds * 0.30, 0, MotionEase.Linear),
            (seconds * 0.46, 8, MotionEase.InOut), (seconds * 0.62, 0, MotionEase.InOut),
            (seconds, 0, MotionEase.Linear))
        ];
    }

    /// <summary>
    /// Rewrites the lift of a Spin flip clip in place, so a score animation can choose how high the
    /// value jumps without changing the clip's timing or its spin. Only clips that are Spin flip
    /// (by preset id or name and the built-in Y key shape) are touched; other clips stay as saved.
    /// </summary>
    public static bool ApplySpinFlipJumpHeight(MotionClip? clip, double jumpHeight)
    {
        if (clip?.Phases is null) return false;
        var id = clip.Id ?? "";
        var name = clip.Name ?? "";
        var isSpinFlip = string.Equals(id, "score-preset-spin-flip", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "Spin flip", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("score-preset-spin-flip", StringComparison.OrdinalIgnoreCase);
        if (!isSpinFlip) return false;
        var lift = Math.Clamp(double.IsFinite(jumpHeight) ? jumpHeight : 20, 0, 300);
        var changed = false;
        foreach (var phase in clip.Phases)
        {
            if (phase?.Tracks is null) continue;
            foreach (var track in phase.Tracks)
            {
                if (track?.Target != MotionTarget.Y || track.Keys is not { Count: 4 }) continue;
                var seconds = phase.Seconds > 0.001 ? phase.Seconds : track.Keys[^1].Time;
                if (seconds <= 0.001) continue;
                var first = track.Keys[0];
                var rise = track.Keys[1];
                var hold = track.Keys[2];
                var last = track.Keys[3];
                // The built-in lift shape: rises to the lift, holds it, lands at zero. A custom Y
                // channel on the same clip is left alone.
                if (Math.Abs(first.Value) > 0.001 || Math.Abs(last.Value) > 0.001) continue;
                if (rise.Value > 0.001 || hold.Value > 0.001 || Math.Abs(rise.Value - hold.Value) > 0.001) continue;
                if (Math.Abs(rise.Time - seconds * 0.30) > 0.02 + seconds * 0.02) continue;
                if (Math.Abs(hold.Time - seconds * 0.75) > 0.02 + seconds * 0.02) continue;
                rise.Value = -lift;
                hold.Value = -lift;
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>
    /// Shrink + count's scale shape without the glyph roll: shrink to the studio's 0.82 over the
    /// first 28%, hold through the counting middle, then grow back over the last 28%. Matches the
    /// built-in ShrinkWheel value transition and ends exactly on the phase length.
    /// </summary>
    static List<MotionTrack> ShrinkWheelTracks(double seconds) =>
    [
        Keyed(MotionTarget.Scale, (0, 1, MotionEase.Linear), (seconds * 0.28, 0.82, MotionEase.InOut),
            (seconds * 0.72, 0.82, MotionEase.Linear), (seconds, 1, MotionEase.InOut))
    ];

    /// <summary>Flip's incoming card turn: edge-on 0.05 back to full height, with no fade.</summary>
    static List<MotionTrack> FlipTracks(double seconds) =>
    [
        Keyed(MotionTarget.ScaleY, (0, 0.05, MotionEase.Linear), (seconds, 1, MotionEase.Out))
    ];

    /// <summary>A full 360° turn, the same motion and length as the Animation Maker's Spin.</summary>
    static List<MotionTrack> SpinTracks(double seconds) =>
    [
        Keyed(MotionTarget.Rotate, (0, 0, MotionEase.Linear), (seconds, 360, MotionEase.Out))
    ];

    public static MotionClip ScoreAnimationPreset(string name)
    {
        var clip = NewAnimation(name);
        // A ready-made score motion keeps one stable id, so a saved rule, its picker row and a
        // rebuilt studio always identify the same motion instead of a fresh random clip each time.
        clip.Id = "score-preset-" + (name ?? "").Trim().ToLowerInvariant().Replace(' ', '-');
        clip.Loop = false;
        var phase = clip.Phases[0];
        switch (name)
        {
            case "Wheel down":
                phase.Seconds = 0.5;
                phase.Tracks = [Keyed(MotionTarget.Y, (0, -24, MotionEase.Out), (phase.Seconds, 0, MotionEase.Out))];
                break;
            case "Fade":
                phase.Seconds = 0.6;
                phase.Tracks = [Keyed(MotionTarget.Opacity, (0, 0, MotionEase.Out), (phase.Seconds, 1, MotionEase.Out))];
                break;
            case "Pop":
                phase.Seconds = 0.4;
                phase.Tracks =
                [
                    Keyed(MotionTarget.Scale, (0, 0.88, MotionEase.Out), (phase.Seconds * 0.62, 1.06, MotionEase.Out), (phase.Seconds, 1, MotionEase.Linear)),
                    Keyed(MotionTarget.Opacity, (0, 0, MotionEase.Out), (phase.Seconds, 1, MotionEase.Out))
                ];
                break;
            case "Slide left":
                phase.Seconds = 0.45;
                phase.Tracks =
                [
                    Keyed(MotionTarget.X, (0, 44, MotionEase.Out), (phase.Seconds, 0, MotionEase.Out)),
                    Keyed(MotionTarget.Opacity, (0, 0, MotionEase.Out), (phase.Seconds, 1, MotionEase.Out))
                ];
                break;
            case "Slide right":
                phase.Seconds = 0.45;
                phase.Tracks =
                [
                    Keyed(MotionTarget.X, (0, -44, MotionEase.Out), (phase.Seconds, 0, MotionEase.Out)),
                    Keyed(MotionTarget.Opacity, (0, 0, MotionEase.Out), (phase.Seconds, 1, MotionEase.Out))
                ];
                break;
            case "Zoom in":
                phase.Seconds = 0.5;
                phase.Tracks =
                [
                    Keyed(MotionTarget.Scale, (0, 0.6, MotionEase.Out), (phase.Seconds, 1, MotionEase.Out)),
                    Keyed(MotionTarget.Opacity, (0, 0, MotionEase.Out), (phase.Seconds, 1, MotionEase.Out))
                ];
                break;
            case "Zoom out":
                phase.Seconds = 0.5;
                phase.Tracks =
                [
                    Keyed(MotionTarget.Scale, (0, 1.38, MotionEase.Out), (phase.Seconds, 1, MotionEase.Out)),
                    Keyed(MotionTarget.Opacity, (0, 0, MotionEase.Out), (phase.Seconds, 1, MotionEase.Out))
                ];
                break;
            case "Shrink wheel":
                phase.Seconds = 0.5;
                phase.Tracks = ShrinkWheelTracks(phase.Seconds);
                break;
            case "Spin":
                phase.Seconds = 2.4;
                phase.Tracks = SpinTracks(phase.Seconds);
                break;
            case "Flip":
                phase.Seconds = 0.45;
                phase.Tracks = FlipTracks(phase.Seconds);
                break;
            case "Spin flip":
                phase.Seconds = 0.65;
                phase.Tracks = SpinFlipTracks(phase.Seconds);
                break;
            case "Bounce":
                phase.Seconds = 0.68;
                phase.Tracks =
                [
                    Keyed(MotionTarget.Y, (0, 0, MotionEase.Out), (0.18, -16, MotionEase.Out),
                        (0.36, 0, MotionEase.In), (0.52, -7, MotionEase.Out), (phase.Seconds, 0, MotionEase.In))
                ];
                break;
            case "Flash":
                phase.Seconds = 0.42;
                phase.Tracks =
                [
                    Keyed(MotionTarget.Opacity, (0, 1, MotionEase.Linear), (0.1, 0.3, MotionEase.Out), (phase.Seconds, 1, MotionEase.Out)),
                    Keyed(MotionTarget.Scale, (0, 1, MotionEase.Linear), (0.12, 1.1, MotionEase.Out), (phase.Seconds, 1, MotionEase.Out))
                ];
                break;
            default: // Wheel up
                phase.Seconds = 0.5;
                phase.Tracks = [Keyed(MotionTarget.Y, (0, 24, MotionEase.Out), (phase.Seconds, 0, MotionEase.Out))];
                break;
        }
        clip.Normalize();
        return clip;
    }

    public static MotionClip TransitionPreset(string name)
    {
        var clip = NewTransition(name);
        var exit = clip.Phase("Exit")!;
        var enter = clip.Phase("Enter")!;
        switch (name)
        {
            case "Wipe left":
                exit.Seconds = 0.28;
                exit.Tracks = [new MotionTrack(MotionTarget.X, (0, 0), (0.28, -420)), new MotionTrack(MotionTarget.Opacity, (0, 1), (0.28, 0.2))];
                enter.Seconds = 0.36;
                enter.Tracks = [new MotionTrack(MotionTarget.X, (0, 420), (0.36, 0)), new MotionTrack(MotionTarget.Opacity, (0, 0.2), (0.36, 1))];
                break;
            case "Wipe right":
                exit.Seconds = 0.28;
                exit.Tracks = [new MotionTrack(MotionTarget.X, (0, 0), (0.28, 420)), new MotionTrack(MotionTarget.Opacity, (0, 1), (0.28, 0.2))];
                enter.Seconds = 0.36;
                enter.Tracks = [new MotionTrack(MotionTarget.X, (0, -420), (0.36, 0)), new MotionTrack(MotionTarget.Opacity, (0, 0.2), (0.36, 1))];
                break;
            case "Push up":
                exit.Seconds = 0.26;
                exit.Tracks = [new MotionTrack(MotionTarget.Y, (0, 0), (0.26, -180))];
                enter.Seconds = 0.34;
                enter.Tracks = [new MotionTrack(MotionTarget.Y, (0, 180), (0.34, 0))];
                break;
            case "Push down":
                exit.Seconds = 0.26;
                exit.Tracks = [new MotionTrack(MotionTarget.Y, (0, 0), (0.26, 180))];
                enter.Seconds = 0.34;
                enter.Tracks = [new MotionTrack(MotionTarget.Y, (0, -180), (0.34, 0))];
                break;
            case "Zoom through":
                exit.Seconds = 0.3;
                exit.Tracks = [new MotionTrack(MotionTarget.Scale, (0, 1), (0.3, 1.35)), new MotionTrack(MotionTarget.Opacity, (0, 1), (0.3, 0))];
                enter.Seconds = 0.4;
                enter.Tracks = [new MotionTrack(MotionTarget.Scale, (0, 0.72), (0.4, 1)), new MotionTrack(MotionTarget.Opacity, (0, 0), (0.4, 1))];
                break;
            case "Flip card":
                exit.Seconds = 0.24;
                exit.Tracks = [new MotionTrack(MotionTarget.ScaleY, (0, 1), (0.24, 0.02)), new MotionTrack(MotionTarget.Opacity, (0, 1), (0.24, 0.05))];
                enter.Seconds = 0.34;
                enter.Tracks = [new MotionTrack(MotionTarget.ScaleY, (0, 0.02), (0.34, 1)), new MotionTrack(MotionTarget.Opacity, (0, 0.05), (0.34, 1))];
                break;
            case "Swing":
                exit.Seconds = 0.3;
                exit.Tracks = [new MotionTrack(MotionTarget.Rotate, (0, 0), (0.3, -8)), new MotionTrack(MotionTarget.X, (0, 0), (0.3, -220)), new MotionTrack(MotionTarget.Opacity, (0, 1), (0.3, 0))];
                enter.Seconds = 0.42;
                enter.Tracks = [new MotionTrack(MotionTarget.Rotate, (0, 10), (0.42, 0)), new MotionTrack(MotionTarget.X, (0, 260), (0.42, 0)), new MotionTrack(MotionTarget.Opacity, (0, 0), (0.42, 1))];
                break;
            case "Blur cut":
                exit.Seconds = 0.18;
                exit.Tracks = [new MotionTrack(MotionTarget.Blur, (0, 0), (0.18, 22)), new MotionTrack(MotionTarget.Opacity, (0, 1), (0.18, 0))];
                enter.Seconds = 0.3;
                enter.Tracks = [new MotionTrack(MotionTarget.Blur, (0, 26), (0.3, 0)), new MotionTrack(MotionTarget.Opacity, (0, 0), (0.3, 1))];
                break;
            case "Color wash":
                exit.Seconds = 0.28;
                exit.Tracks = [new MotionTrack(MotionTarget.Opacity, (0, 1), (0.28, 0))];
                exit.Colors = [new ColorTrack(MotionColorRole.Background, (0, "#FF141D28"), (0.28, "#FF38D7A3"))];
                enter.Seconds = 0.46;
                enter.Tracks = [new MotionTrack(MotionTarget.Opacity, (0, 0), (0.46, 1))];
                enter.Colors =
                [
                    new ColorTrack(MotionColorRole.Background, (0, "#FF38D7A3"), (0.46, "#FF141D28")),
                    new ColorTrack(MotionColorRole.Text, (0, "#FF0B1A16"), (0.46, "#FFFFFFFF"))
                ];
                break;
            default: // Dissolve
                exit.Seconds = 0.26;
                exit.Tracks = [new MotionTrack(MotionTarget.Opacity, (0, 1), (0.26, 0)), new MotionTrack(MotionTarget.Scale, (0, 1), (0.26, 0.97))];
                enter.Seconds = 0.4;
                enter.Tracks = [new MotionTrack(MotionTarget.Opacity, (0, 0), (0.4, 1)), new MotionTrack(MotionTarget.Scale, (0, 1.03), (0.4, 1))];
                break;
        }
        clip.Normalize();
        return clip;
    }

    public static MotionClip AnimationPreset(string name)
    {
        var clip = NewAnimation(name);
        var phase = clip.Phases[0];
        switch (name)
        {
            case "Bob":
                phase.Seconds = 1.8;
                phase.Tracks = [new MotionTrack(MotionTarget.Y, (0, 0), (0.9, -9), (1.8, 0))];
                break;
            case "Sway":
                phase.Seconds = 2.4;
                phase.Tracks = [new MotionTrack(MotionTarget.X, (0, 0), (1.2, 8), (2.4, 0)), new MotionTrack(MotionTarget.Rotate, (0, 0), (1.2, 1.2), (2.4, 0))];
                break;
            case "Pulse":
                phase.Seconds = 1.4;
                phase.Tracks = [new MotionTrack(MotionTarget.Scale, (0, 1), (0.7, 1.06), (1.4, 1))];
                break;
            case "Spin":
                clip.Loop = false;
                phase.Seconds = 2.4;
                phase.Tracks = SpinTracks(phase.Seconds);
                break;
            case "Shrink wheel":
                clip.Loop = false;
                phase.Seconds = 0.5;
                phase.Tracks = ShrinkWheelTracks(phase.Seconds);
                break;
            case "Flip":
                clip.Loop = false;
                phase.Seconds = 0.45;
                phase.Tracks = FlipTracks(phase.Seconds);
                break;
            case "Spin flip":
                clip.Loop = false;
                phase.Seconds = 0.65;
                phase.Tracks = SpinFlipTracks(phase.Seconds);
                break;
            case "Breathe":
                phase.Seconds = 3.2;
                phase.Tracks = [new MotionTrack(MotionTarget.Opacity, (0, 1), (1.6, 0.82), (3.2, 1)), new MotionTrack(MotionTarget.Scale, (0, 1), (1.6, 1.015), (3.2, 1))];
                break;
            case "Shimmer":
                phase.Tracks = [];
                phase.Seconds = 2.2;
                phase.Colors =
                [
                    new ColorTrack(MotionColorRole.Text, (0, "#FFFFFFFF"), (1.1, "#FF38D7A3"), (2.2, "#FFFFFFFF")),
                    new ColorTrack(MotionColorRole.Border, (0, "#FFFFFFFF"), (1.1, "#FFE8B23A"), (2.2, "#FFFFFFFF"))
                ];
                break;
            case "Ticker roll":
                phase.Seconds = 0.46;
                phase.Tracks = [new MotionTrack(MotionTarget.Y, (0, 16), (0.24, 0)), new MotionTrack(MotionTarget.Opacity, (0, 0), (0.2, 1))];
                break;
            case "Slide in":
                phase.Seconds = 0.42;
                phase.Tracks = [new MotionTrack(MotionTarget.X, (0, -42), (0.42, 0)), new MotionTrack(MotionTarget.Opacity, (0, 0), (0.3, 1))];
                break;
            case "Pop in":
                phase.Seconds = 0.36;
                phase.Tracks = [new MotionTrack(MotionTarget.Scale, (0, 0.8), (0.24, 1.045), (0.36, 1)), new MotionTrack(MotionTarget.Opacity, (0, 0), (0.18, 1))];
                break;
            case "Color cycle":
                phase.Tracks = [];
                phase.Seconds = 4;
                phase.Colors =
                [
                    new ColorTrack(MotionColorRole.Background, (0, "#FF141D28"), (2, "#FF0B6B50"), (4, "#FF141D28")),
                    new ColorTrack(MotionColorRole.Text, (0, "#FFFFFFFF"), (2, "#FF38D7A3"), (4, "#FFFFFFFF"))
                ];
                break;
            default: // Pop value
                phase.Seconds = 0.9;
                phase.Tracks = [new MotionTrack(MotionTarget.Scale, (0, 1), (0.45, 1.08), (0.9, 1))];
                break;
        }
        clip.Normalize();
        return clip;
    }
}

/// <summary>Shapes a phase's progress with the curve the operator chose for each key.</summary>
public static class MotionCurves
{
    public static double Apply(double amount, MotionEase ease)
    {
        amount = Math.Clamp(amount, 0, 1);
        return ease switch
        {
            MotionEase.Linear => amount,
            MotionEase.In => amount * amount * amount,
            MotionEase.Out => 1 - Math.Pow(1 - amount, 3),
            MotionEase.InOut => amount < 0.5 ? 4 * amount * amount * amount : 1 - Math.Pow(-2 * amount + 2, 3) / 2,
            MotionEase.Back => Back(amount),
            MotionEase.Bounce => Bounce(amount),
            MotionEase.Elastic => Elastic(amount),
            MotionEase.Step => amount >= 1 ? 1 : 0,
            _ => amount
        };
    }

    static double Back(double amount)
    {
        const double c = 1.70158;
        const double c3 = c + 1;
        return c3 * amount * amount * amount - c * amount * amount;
    }

    static double Bounce(double amount)
    {
        const double n = 7.5625;
        const double d = 2.75;
        if (amount < 1 / d) return n * amount * amount;
        if (amount < 2 / d) { amount -= 1.5 / d; return n * amount * amount + 0.75; }
        if (amount < 2.5 / d) { amount -= 2.25 / d; return n * amount * amount + 0.9375; }
        amount -= 2.625 / d;
        return n * amount * amount + 0.984375;
    }

    static double Elastic(double amount)
    {
        if (amount is 0 or 1) return amount;
        const double c = (2 * Math.PI) / 3;
        return Math.Pow(2, -10 * amount) * Math.Sin((amount * 10 - 0.75) * c) + 1;
    }
}

/// <summary>Color arithmetic for keyframes, kept in Core so the makers and the renderer agree.</summary>
public static class MotionColors
{
    public static (byte A, byte R, byte G, byte B) Parse(string? value)
    {
        var fallback = ((byte)255, (byte)255, (byte)255, (byte)255);
        var text = (value ?? "").Trim();
        if (text.Length < 4 || text[0] != '#') return fallback;
        var digits = text[1..];
        try
        {
            return digits.Length switch
            {
                3 => (255, (byte)(Convert.ToByte($"{digits[0]}{digits[0]}", 16)), (byte)(Convert.ToByte($"{digits[1]}{digits[1]}", 16)), (byte)(Convert.ToByte($"{digits[2]}{digits[2]}", 16))),
                4 => (Nibble(digits[0]), Nibble(digits[1]), Nibble(digits[2]), Nibble(digits[3])),
                6 => (255, Convert.ToByte(digits[..2], 16), Convert.ToByte(digits[2..4], 16), Convert.ToByte(digits[4..6], 16)),
                8 => (Convert.ToByte(digits[..2], 16), Convert.ToByte(digits[2..4], 16), Convert.ToByte(digits[4..6], 16), Convert.ToByte(digits[6..8], 16)),
                _ => fallback
            };
        }
        catch { return fallback; }
    }

    static byte Nibble(char digit) => (byte)(Convert.ToByte(digit.ToString(), 16) * 17);

    public static string Hex(byte a, byte r, byte g, byte b) => $"#{a:X2}{r:X2}{g:X2}{b:X2}";

    public static string Mix(string? from, string? to, double amount)
    {
        var (aa, ar, ag, ab) = Parse(from);
        var (ba, br, bg, bb) = Parse(to);
        amount = Math.Clamp(amount, 0, 1);
        byte M(byte x, byte y) => (byte)Math.Round(x * (1 - amount) + y * amount);
        return Hex(M(aa, ba), M(ar, br), M(ag, bg), M(ab, bb));
    }

    /// <summary>Brightens (positive) or darkens (negative) a color, keeping its alpha.</summary>
    public static string Shift(string? value, double amount)
    {
        var (a, r, g, b) = Parse(value);
        amount = Math.Clamp(amount, -1, 1);
        byte S(byte channel)
        {
            var target = amount >= 0 ? 255 : 0;
            return (byte)Math.Round(channel * (1 - Math.Abs(amount)) + target * Math.Abs(amount));
        }
        return Hex(a, S(r), S(g), S(b));
    }

    /// <summary>Moves a color towards a hue by rotating its channels; a stylised iridescence.</summary>
    public static string Hue(string? value, double turn)
    {
        var (a, r, g, b) = Parse(value);
        var angle = ((turn % 1) + 1) % 1 * Math.PI * 2;
        var cos = Math.Cos(angle);
        var sin = Math.Sin(angle);
        // A compact YIQ-style rotation, enough to shift a tint without washing it grey.
        var rr = Math.Clamp(r * (0.213 + cos * 0.787 - sin * 0.213) + g * (0.715 - cos * 0.715 - sin * 0.715) + b * (0.072 - cos * 0.072 + sin * 0.928), 0, 255);
        var gg = Math.Clamp(r * (0.213 - cos * 0.213 + sin * 0.143) + g * (0.715 + cos * 0.285 + sin * 0.140) + b * (0.072 - cos * 0.072 - sin * 0.283), 0, 255);
        var bb = Math.Clamp(r * (0.213 - cos * 0.213 - sin * 0.787) + g * (0.715 - cos * 0.715 + sin * 0.715) + b * (0.072 + cos * 0.928 + sin * 0.072), 0, 255);
        return Hex(a, (byte)rr, (byte)gg, (byte)bb);
    }

    public static string Format(double value) => value.ToString("0.###", CultureInfo.CurrentCulture);
}
