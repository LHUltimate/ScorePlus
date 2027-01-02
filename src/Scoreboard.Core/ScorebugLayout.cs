using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Scoreboard.Core;

public enum ScorebugElementKind { Text, Logo, Shape, Video, Html, Image, Layout }

/// <summary>
/// How one layout hands over to the next on the audience output when a display switches. The
/// duration lives beside it on the display, so a slow dissolve and a hard cut are one setting apart.
/// </summary>
public enum LayoutTransition
{
    Cut,
    Fade,
    SlideLeft,
    SlideRight,
    SlideUp,
    SlideDown,
    Zoom,
    Move,
    /// <summary>A smooth two-way cross dissolve between the outgoing and incoming layout.</summary>
    CrossFade,
    /// <summary>Two halves of the outgoing layout open from the centre like doors.</summary>
    DoorOpen,
    /// <summary>Two door halves close toward the centre while the incoming layout takes over.</summary>
    DoorClose,
    /// <summary>A horizontal card flip.</summary>
    Flip,
    /// <summary>A directional wipe that reveals the incoming layout.</summary>
    Wipe
}

/// <summary>Where a value sits inside its box: its own text lines, and the block inside the plate.</summary>
public enum ScorebugTextAlign { Left, Center, Right }

/// <summary>Ambient motion that runs all the time, whatever the value is.</summary>
public enum ScorebugAnimation { None, Pulse, Drift }

/// <summary>
/// What happens to a text element when its value changes. Twelve ways to cross from the old
/// number to the new one, so the score never just cuts.
/// </summary>
public enum ScorebugTransition
{
    Cut,
    Fade,
    FadeScale,
    SlideUp,
    SlideDown,
    SlideLeft,
    SlideRight,
    WheelUp,
    WheelDown,
    Flip,
    Zoom,
    Pop,
    Drop,
    /// <summary>Shrink, count through the values, then grow back to full size.</summary>
    ShrinkWheel,
    /// <summary>Jump up, flip through a full turn while changing value, then drop back.</summary>
    JumpFlip,
    /// <summary>The value fades away, the element stays empty for <see cref="ScorebugElement.TransitionHoldSeconds"/>,
    /// then the new value fades in. A scoreboard can read a correction a beat later without a number
    /// ever sitting beside the one it replaces.</summary>
    HoldSwap,
    /// <summary>The value cuts away, the element stays empty for <see cref="ScorebugElement.TransitionHoldSeconds"/>,
    /// then the new value cuts in: the same empty beat as <see cref="HoldSwap"/> without a dissolve,
    /// which reads as a hard correction rather than a cross-fade.</summary>
    HoldCut
}

/// <summary>The axis and direction of a JumpFlip's full turn.</summary>
public enum ScorebugJumpDirection
{
    /// <summary>A side-to-side turn, moving left to right. The default.</summary>
    LeftToRight,
    /// <summary>A side-to-side turn in the opposite direction.</summary>
    RightToLeft,
    /// <summary>A top-to-bottom turn, moving down to up.</summary>
    DownToUp,
    /// <summary>A top-to-bottom turn in the opposite direction.</summary>
    UpToDown
}

/// <summary>
/// One color removed from a picture, and how far a pixel may sit from it and still disappear. A
/// clip can carry several keys, so a shot that crossed a green wall and a blue screen comes out cut
/// in one pass instead of forcing the operator to choose a single backdrop.
/// </summary>
public sealed class ChromaKeySpec
{
    /// <summary>How many keys one picture may carry. Six covers a multi-screen shot without
    /// turning every frame into a stack of shader passes.</summary>
    public const int Max = 6;

    public string Color { get; set; } = "";
    public double Tolerance { get; set; } = 0.16;

    public ChromaKeySpec Copy() => new() { Color = Color, Tolerance = Tolerance };

    /// <summary>A key is real only when it names a color and reaches at least one pixel.
    /// Zero tolerance is the operator's off switch for that row.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsKeyed => IsUsableColor(Color) && Tolerance > 0;

    public void Normalize()
    {
        var text = (Color ?? "").Trim();
        // Accept a bare hex string, the way one is usually typed, and store the same shape the
        // rest of the show parses.
        if (text.Length > 0 && text[0] != '#' && text.All(Uri.IsHexDigit) && text.Length is 3 or 4 or 6 or 8)
            text = "#" + text;
        Color = IsUsableColor(text) ? text : "";
        Tolerance = Math.Clamp(double.IsFinite(Tolerance) ? Tolerance : 0.16, 0, 1);
    }

    /// <summary>#RGB, #ARGB, #RRGGBB or #AARRGGBB, the same four shapes the canvas accepts.</summary>
    public static bool IsUsableColor(string? value) =>
        value is { Length: > 0 } && value[0] == '#'
        && value.Length is 4 or 5 or 7 or 9
        && value.Skip(1).All(Uri.IsHexDigit);

    /// <summary>
    /// Keeps the usable keys, folds a single legacy color in as the first key, and caps the list.
    /// Two rows on the same color become one key with the wider reach, so a file that carried the
    /// color twice cannot make the shader run twice for nothing.
    /// </summary>
    public static List<ChromaKeySpec> NormalizeAll(IEnumerable<ChromaKeySpec>? keys, string? legacyColor, double legacyTolerance)
    {
        var list = new List<ChromaKeySpec>();
        void Add(ChromaKeySpec key)
        {
            var copy = key.Copy();
            copy.Normalize();
            if (!copy.IsKeyed) return;
            var existing = list.FirstOrDefault(item =>
                string.Equals(item.Color, copy.Color, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                existing.Tolerance = Math.Max(existing.Tolerance, copy.Tolerance);
                return;
            }
            if (list.Count < Max) list.Add(copy);
        }
        foreach (var key in keys ?? []) if (key is not null) Add(key);
        Add(new ChromaKeySpec { Color = legacyColor ?? "", Tolerance = legacyTolerance });
        return list;
    }
}

/// <summary>
/// A video played as a score celebration. It is stored on the layout, so a touchdown, field goal or
/// correction can be a green-screen clip, and the clip keeps its own chroma key when the layout is
/// exported or the game is reopened.
/// </summary>
public sealed class ScoreVideo
{
    public string Path { get; set; } = "";

    /// <summary>The first key, kept for files written before a clip could carry several.</summary>
    public string ChromaKeyColor { get; set; } = "";
    public double ChromaKeyTolerance { get; set; } = 0.16;

    /// <summary>Every color this clip makes transparent. Empty turns keying off.</summary>
    public List<ChromaKeySpec> ChromaKeys { get; set; } = [];

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => string.IsNullOrWhiteSpace(Path);

    public ScoreVideo Copy() => new()
    {
        Path = Path,
        ChromaKeyColor = ChromaKeyColor,
        ChromaKeyTolerance = ChromaKeyTolerance,
        ChromaKeys = (ChromaKeys ?? []).Where(key => key is not null).Select(key => key.Copy()).ToList()
    };

    public void Normalize()
    {
        Path = (Path ?? "").Trim();
        ChromaKeys = ChromaKeySpec.NormalizeAll(ChromaKeys, ChromaKeyColor, ChromaKeyTolerance);
        // Write the first key back to the legacy fields: an older build opening this file still
        // keys the clip, and a newer build reads the whole list.
        ChromaKeyColor = ChromaKeys.Count > 0 ? ChromaKeys[0].Color : "";
        ChromaKeyTolerance = ChromaKeys.Count > 0 ? ChromaKeys[0].Tolerance : 0.16;
    }
}

/// <summary>
/// One score-triggered clip. Amount is the signed change actually applied to the score: +6 for a
/// touchdown, -6 for removing one, +3 for a field goal, -2 for a correction, and so on. The clip is
/// independent of which team scored, so the same value can play for either side.
/// </summary>
public sealed class ScoreVideoRule
{
    public int Amount { get; set; }
    public ScoreVideo Video { get; set; } = new();

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => Amount == 0 || Video is null || Video.IsEmpty;

    public ScoreVideoRule Copy() => new()
    {
        Amount = Amount,
        Video = (Video ?? new ScoreVideo()).Copy()
    };

    public void Normalize()
    {
        Amount = Math.Clamp(Amount, -999, 999);
        Video ??= new ScoreVideo();
        Video.Normalize();
    }
}

/// <summary>
/// A celebration chosen by the points a score press added: +3 can shrink the wheel while a +6
/// fades out, for either team. Amount is the signed change, so -3 undoes a field goal.
/// </summary>
public sealed class ScoreAnimationRule
{
    public int Amount { get; set; }
    public MotionClip? Clip { get; set; }

    /// <summary>
    /// The layer this motion moves: an element id, or empty to let the view choose the layer that
    /// printed the score. A rule aimed at one layer leaves every other layer still.
    /// </summary>
    public string TargetId { get; set; } = "";

    /// <summary>
    /// How long this score change's motion runs, in seconds. Null keeps the clip's authored length;
    /// a value overrides it, so +3 can be a quick pop while +6 takes its time.
    /// </summary>
    public double? Seconds { get; set; }

    /// <summary>
    /// For a Spin flip score motion: how far the value jumps up, in design pixels. The default 20
    /// matches the built-in Spin flip; 0 keeps the spin on the baseline.
    /// </summary>
    public double JumpHeight { get; set; } = 20;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => Amount == 0 || Clip is null || Clip.IsEmpty;

    public ScoreAnimationRule Copy() => new()
    {
        Amount = Amount,
        Clip = Clip?.Snapshot(),
        TargetId = TargetId,
        Seconds = Seconds,
        JumpHeight = JumpHeight
    };

    public void Normalize()
    {
        Amount = Math.Clamp(Amount, -999, 999);
        TargetId = (TargetId ?? "").Trim();
        Seconds = Seconds is { } seconds && double.IsFinite(seconds)
            ? Math.Clamp(seconds, 0.05, 30)
            : null;
        JumpHeight = Math.Clamp(double.IsFinite(JumpHeight) ? JumpHeight : 20, 0, 300);
        Clip?.Normalize();
        MotionClip.ApplySpinFlipJumpHeight(Clip, JumpHeight);
    }
}

/// <summary>How a game clock prints Final once the game has gone to overtime.</summary>
public enum GameClockFinalStyle
{
    /// <summary>Always Final, even after overtime.</summary>
    Final,
    /// <summary>Final/OT after any overtime.</summary>
    FinalOT,
    /// <summary>Final/OT after one overtime, Final/2OT after two, and so on.</summary>
    FinalOTCount
}

public enum ScorebugShape { Rectangle, Circle, Triangle, Parallelogram, Line }

/// <summary>Where an element's color comes from: a fixed color, or one of the team palette slots.</summary>
public enum ScorebugColorSource
{
    Custom,
    HomePrimary,
    HomeSecondary,
    AwayPrimary,
    AwaySecondary
}

/// <summary>Which team's logo a logo element shows; set in the control panel, not the studio.</summary>
public enum ScorebugLogoSide { None, Home, Away }

/// <summary>Which selected player's uploaded portrait an image element follows.</summary>
public enum ScorebugPlayerPhotoSide { None, Home, Away }

/// <summary>Artwork drawn by an element in addition to (or instead of) its bound text.</summary>
public enum ScorebugIcon
{
    None,
    /// <summary>One little bar per timeout the team has left.</summary>
    TimeoutBars,
    /// <summary>A dot on the left or right edge, on the side of the team with the ball.</summary>
    PossessionDot,
    /// <summary>The three baseball bases: filled when a runner is on, a faint outline when empty.</summary>
    Bases,
    /// <summary>
    /// A solid arrow pointing into the plate of the team with the ball, the classic possession mark
    /// beside a name or score. It shows only while that team has possession; Visitors picks the away
    /// plate and Flipped turns the arrow around.
    /// </summary>
    PossessionArrow,
    /// <summary>One round pip per timeout left, for a plate that reads softer than timeout bars.</summary>
    TimeoutDots,
    /// <summary>A yellow card: a caution, shown as the referee's angled yellow rectangle.</summary>
    YellowCard,
    /// <summary>A red card: a sending-off, shown as the referee's angled red rectangle.</summary>
    RedCard,
    /// <summary>An American-football flag: a yellow pennant on a short pole.</summary>
    PenaltyFlag,
    /// <summary>An icon made in the Icon Creator: a glyph, its color and its plate.</summary>
    Custom
}

/// <summary>What an element does while its logic rule matches, and again when it stops matching.</summary>
public enum ElementLogicAction { None, Show, Hide, Pulse, Flash, Shake }

/// <summary>
/// A rule attached to one element: while every condition matches, the element takes its enter
/// action; when the rule stops matching, it takes its exit action. Rules run on the same state
/// changes as the show, so a third-down plate can pulse without a macro or a layout rule.
/// </summary>
public sealed class ElementLogicRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Label { get; set; } = "";
    public List<AutomationCondition> Conditions { get; set; } = [];
    public ElementLogicAction Enter { get; set; } = ElementLogicAction.Pulse;
    public ElementLogicAction Exit { get; set; } = ElementLogicAction.None;

    public bool Matches(GameState state, ScorebugLayout? layout = null) =>
        Conditions.Count > 0 && Conditions.All(condition => condition.Matches(state, layout));

    public ElementLogicRule Copy() => new()
    {
        Id = Id,
        Label = Label,
        Enter = Enter,
        Exit = Exit,
        Conditions = Conditions.Select(condition => new AutomationCondition
        {
            Field = condition.Field, Operator = condition.Operator, Value = condition.Value,
            Text = condition.Text, Key = condition.Key, WaitUntil = condition.WaitUntil
        }).ToList()
    };

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Label = (Label ?? "").Trim();
        Conditions ??= [];
        Conditions = Conditions.Take(8).ToList();
    }
}

public sealed class ScorebugElement
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Element";
    public ScorebugElementKind Kind { get; set; } = ScorebugElementKind.Text;
    public ScorebugShape Shape { get; set; } = ScorebugShape.Rectangle;

    /// <summary>Corner radius for a rectangle shape, in design pixels. Zero gives square corners.</summary>
    public double CornerRadius { get; set; } = 8;
    /// <summary>Which corners of a rectangle use <see cref="CornerRadius"/>. All four are on by default,
    /// so a show saved before per-corner rounding keeps its uniform rounded corners.</summary>
    public bool RoundTopLeft { get; set; } = true;
    public bool RoundTopRight { get; set; } = true;
    public bool RoundBottomRight { get; set; } = true;
    public bool RoundBottomLeft { get; set; } = true;
    public string Content { get; set; } = "TEXT";
    /// <summary>
    /// For a team record token: show the division record in parentheses after the overall record.
    /// Off by default, so a record item prints the regular record unless the operator asks for both.
    /// </summary>
    public bool RecordIncludesDivision { get; set; }
    public string? ImagePath { get; set; }

    /// <summary>
    /// For a live-layout element: the layout drawn inside this box. The source layout remains the
    /// one being edited, so the feed follows it and can be resized without duplicating its artwork.
    /// </summary>
    public string? NestedLayoutId { get; set; }

    /// <summary>For a live-layout element: keep the source layout's shape instead of stretching it.</summary>
    public bool NestedPreserveAspect { get; set; } = true;

    // Fractions trimmed from each edge of the source layout before it is drawn in this live-layout
    // box. Zero shows the whole nested layout; 0.1 removes ten percent. Kept as fractions like the
    // video crop so .spl, .spd, .spg and scorebug.json carry the crop with the element.
    public double NestedCropLeft { get; set; }
    public double NestedCropTop { get; set; }
    public double NestedCropRight { get; set; }
    public double NestedCropBottom { get; set; }

    /// <summary>
    /// Which part of the show brand this element follows. Brand roles are how one kit repaints a
    /// template without touching hand-made artwork: only marked elements change.
    /// </summary>
    public BrandRole BrandRole { get; set; }

    /// <summary>A named sponsor region, filled from the sponsor inventory (for example "Ribbon sponsor").</summary>
    public string SponsorTag { get; set; } = "";

    /// <summary>A real-time layer effect. Blur and glow are drawn by the compositor on every output.</summary>
    public LayerEffectKind Effect { get; set; }

    /// <summary>Strength of <see cref="Effect"/>: 0 is none, 1 is the full effect.</summary>
    public double EffectAmount { get; set; } = 0.5;

    /// <summary>The color a glow effect uses.</summary>
    public string EffectColor { get; set; } = "#FF38D7A3";

    /// <summary>When this layer enters on the CONTENT timeline, in seconds from the scene start.</summary>
    public double TimelineIn { get; set; }

    /// <summary>When this layer leaves, in seconds; 0 keeps it up for the whole scene.</summary>
    public double TimelineOut { get; set; }

    /// <summary>True when this layer is timed and must be shown or hidden as the scene plays.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasTimeline => TimelineIn > 0 || TimelineOut > 0;

    /// <summary>For image elements: follow the selected home or visitors player's uploaded photo.</summary>
    public ScorebugPlayerPhotoSide PlayerPhotoSide { get; set; }

    /// <summary>Which icon from the icon library a <see cref="ScorebugIcon.Custom"/> element draws.</summary>
    public string? CustomIconId { get; set; }

    /// <summary>
    /// Set on a part copied out of another layout: every element sharing this id is the same
    /// part, so moving or restyling one updates all of them. Null on an independent element.
    /// </summary>
    public string? LinkId { get; set; }

    /// <summary>
    /// A locked element is part of the finished artwork: the studio never selects, drags, resizes
    /// or deletes it. It still draws and it still prints live values. Saved with the layout.
    /// </summary>
    public bool Locked { get; set; }

    /// <summary>A sound file played when this layer is switched off. Blank is silent.</summary>
    public string LayerOffSoundPath { get; set; } = "";

    /// <summary>
    /// Elements that share this id are one group. Selecting any of them selects the group, so a
    /// plate and its labels move and lock together; null means the element stands alone.
    /// Kept alongside <see cref="GroupIds"/> so a layout written before multiple groups still opens
    /// with its one group intact.
    /// </summary>
    public string? GroupId { get; set; }

    /// <summary>
    /// Every group this element belongs to. An element may sit in more than one: the whole
    /// scorebug can be a group while the scores and team names are a smaller group inside it.
    /// </summary>
    public List<string> GroupIds { get; set; } = [];

    /// <summary>This element's group ids, including a legacy single <see cref="GroupId"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<string> AllGroups
    {
        get
        {
            var ids = new List<string>();
            void Add(string? id)
            {
                id = (id ?? "").Trim();
                if (id.Length > 0 && !ids.Contains(id, StringComparer.OrdinalIgnoreCase)) ids.Add(id);
            }
            Add(GroupId);
            foreach (var id in GroupIds ?? []) Add(id);
            return ids;
        }
    }

    /// <summary>True when this element belongs to the given group.</summary>
    public bool InGroup(string? groupId)
    {
        groupId = (groupId ?? "").Trim();
        return groupId.Length > 0
            && AllGroups.Any(id => string.Equals(id, groupId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Adds a group to this element without losing the ones it already has.</summary>
    public void AddGroup(string groupId)
    {
        groupId = (groupId ?? "").Trim();
        if (groupId.Length == 0 || InGroup(groupId)) return;
        GroupIds ??= [];
        GroupIds.Add(groupId);
    }

    /// <summary>Removes one group; a legacy single id is cleared with it.</summary>
    public void RemoveGroup(string? groupId)
    {
        groupId = (groupId ?? "").Trim();
        if (groupId.Length == 0) return;
        GroupIds ??= [];
        GroupIds.RemoveAll(id => string.Equals((id ?? "").Trim(), groupId, StringComparison.OrdinalIgnoreCase));
        if (string.Equals((GroupId ?? "").Trim(), groupId, StringComparison.OrdinalIgnoreCase)) GroupId = null;
    }

    /// <summary>For video elements: only media assigned to this tag plays inside the element.</summary>
    public string MediaTag { get; set; } = "";

    /// <summary>
    /// For video elements: lock the box to the picture's aspect ratio, so the clip is never
    /// stretched or cropped. Off means the box can be any shape and the clip fills it.
    /// </summary>
    public bool PreserveVideoAspect { get; set; }

    /// <summary>The picture's width ÷ height while <see cref="PreserveVideoAspect"/> is on. 16:9 by default.</summary>
    public double VideoAspect { get; set; } = 16.0 / 9.0;

    // Fractions trimmed from each edge of a video before it is painted. Zero means the whole
    // picture; 0.1 removes ten percent. Keeping four edges makes the crop understandable in a
    // saved layout and lets the studio offer percentage fields rather than pixel guessing.
    public double VideoCropLeft { get; set; }
    public double VideoCropTop { get; set; }
    public double VideoCropRight { get; set; }
    public double VideoCropBottom { get; set; }

    /// <summary>
    /// For a text element: scroll the text as a bottom-screen ticker instead of holding it still.
    /// Separate items with a vertical bar; the ticker joins them with a dot separator.
    /// </summary>
    public bool Ticker { get; set; }

    /// <summary>The ticker's travel speed in design pixels per second.</summary>
    public double TickerSpeed { get; set; } = 80;

    /// <summary>Reverse the ticker's travel, so it enters from the left instead of the right.</summary>
    public bool TickerReverse { get; set; }

    /// <summary>
    /// For video elements: a color made transparent in the picture, so a green or blue screen
    /// can sit over the scorebug. Empty turns the key off.
    /// </summary>
    public string ChromaKeyColor { get; set; } = "";

    /// <summary>
    /// How far a pixel may be from <see cref="ChromaKeyColor"/> and still be keyed, 0–1. A little
    /// tolerance covers uneven studio lighting and video compression; zero keys only an exact match.
    /// </summary>
    public double ChromaKeyTolerance { get; set; } = 0.16;

    /// <summary>
    /// Every color this video box removes. The first entry mirrors ChromaKeyColor, so a box set
    /// before this existed still keys, and a shot with two backdrops is keyed in one picture.
    /// </summary>
    public List<ChromaKeySpec> ChromaKeys { get; set; } = [];

    /// <summary>
    /// For video elements: which speaker this element's clip plays through (a WASAPI render device
    /// id). Empty means the Windows default, which is what the audience output uses.
    /// </summary>
    public string? AudioDevice { get; set; }
    public double X { get; set; } = 100;
    public double Y { get; set; } = 100;
    public double Width { get; set; } = 240;
    public double Height { get; set; } = 70;
    public double FontSize { get; set; } = 32;

    /// <summary>Font family name, or a file URI for an imported font.</summary>
    public string FontFamily { get; set; } = "Segoe UI";

    public bool Bold { get; set; } = true;
    public bool Italic { get; set; }
    public bool Underline { get; set; }
    public bool StrikeThrough { get; set; }

    public string Foreground { get; set; } = "#FFFFFFFF";
    public string Background { get; set; } = "#CC141D28";

    /// <summary>Clockwise rotation of the whole element, in degrees: plate, artwork and text.</summary>
    public double Rotation { get; set; }

    /// <summary>
    /// Horizontal stretch of the lettering, 1 is normal. Alt-resizing text in the Display Studio
    /// records a non-uniform stretch here so the distortion is part of the saved artwork and
    /// renders the same on the studio canvas, preview and every audience output.
    /// </summary>
    public double TextScaleX { get; set; } = 1;

    /// <summary>Vertical stretch of the lettering, 1 is normal. See <see cref="TextScaleX"/>.</summary>
    public double TextScaleY { get; set; } = 1;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsTextDistorted => Math.Abs(TextScaleX - 1) > 0.001 || Math.Abs(TextScaleY - 1) > 0.001;

    /// <summary>Outline drawn around the element. Zero hides the border entirely.</summary>
    public double BorderThickness { get; set; }

    /// <summary>The outline's fixed color, used unless <see cref="BorderSource"/> names a team slot.</summary>
    public string BorderColor { get; set; } = "#FFFFFFFF";

    /// <summary>Where the border color comes from. A team slot wins over <see cref="BorderColor"/>.</summary>
    public ScorebugColorSource BorderSource { get; set; } = ScorebugColorSource.Custom;

    /// <summary>Where the text color comes from. A team slot wins over <see cref="Foreground"/>.</summary>
    public ScorebugColorSource ForegroundSource { get; set; } = ScorebugColorSource.Custom;

    /// <summary>Where the background comes from. A team slot wins over <see cref="Background"/>.</summary>
    public ScorebugColorSource BackgroundSource { get; set; } = ScorebugColorSource.Custom;

    /// <summary>Paint the background as a two-stop gradient instead of one flat color.</summary>
    public bool BackgroundGradient { get; set; }

    /// <summary>The gradient's second color, used unless <see cref="BackgroundSource2"/> names a team slot.</summary>
    public string BackgroundColor2 { get; set; } = "#CC101820";

    /// <summary>Where the gradient's second color comes from. A team slot wins over <see cref="BackgroundColor2"/>.</summary>
    public ScorebugColorSource BackgroundSource2 { get; set; } = ScorebugColorSource.Custom;

    /// <summary>Gradient direction in degrees: 0 runs left to right, 90 top to bottom.</summary>
    public double GradientAngle { get; set; }

    public bool TransparentBackground { get; set; }
    public double Opacity { get; set; } = 1;
    public bool Visible { get; set; } = true;

    /// <summary>Per-element logic: conditions that pulse, flash, show or hide this element.</summary>
    public List<ElementLogicRule> Logic { get; set; } = [];

    /// <summary>
    /// How this layer composites over the layers below it. Normal paints as-is; the other modes
    /// are applied by the canvas compositor where the platform supports them.
    /// </summary>
    public string BlendMode { get; set; } = "Normal";

    public ScorebugAnimation Animation { get; set; }

    /// <summary>How the value changes: dissolve, wheel, flip, and so on.</summary>
    public ScorebugTransition Transition { get; set; } = ScorebugTransition.Cut;

    /// <summary>How long a value change takes, in seconds: 0 snaps, 5 is a slow dissolve.</summary>
    public double TransitionSeconds { get; set; } = 0.2;

    /// <summary>A readable starting speed for the two large special crossings. Their old default
    /// was the generic 0.2 seconds, which turned a full jump-flip or a multi-number wheel into a
    /// blur. It is only a starting value; any speed the operator types is kept.</summary>
    public const double ReadableSpecialTransitionSeconds = 1.0;

    /// <summary>For <see cref="ScorebugTransition.ShrinkWheel"/>: how small the value shrinks, 0–1.</summary>
    public double TransitionShrink { get; set; } = 0.82;

    /// <summary>For <see cref="ScorebugTransition.JumpFlip"/>: how far the value jumps up, in design pixels.</summary>
    public double TransitionJumpHeight { get; set; } = 40;

    /// <summary>For <see cref="ScorebugTransition.JumpFlip"/>: which way the full turn travels.</summary>
    public ScorebugJumpDirection TransitionJumpDirection { get; set; } = ScorebugJumpDirection.LeftToRight;

    /// <summary>
    /// For <see cref="ScorebugTransition.HoldSwap"/>: how long the element stays empty between the
    /// old value leaving and the new one arriving, in seconds. 0 brings the new value straight back.
    /// </summary>
    public double TransitionHoldSeconds { get; set; } = 0.6;

    /// <summary>A different crossing for a value that falls. Null uses <see cref="Transition"/> both ways.</summary>
    public ScorebugTransition? TransitionDown { get; set; }

    /// <summary>How long the falling crossing takes; null uses <see cref="TransitionSeconds"/>.</summary>
    public double? TransitionDownSeconds { get; set; }

    /// <summary>Which team logo a logo element draws. Configured in the control panel.</summary>
    public ScorebugLogoSide LogoSide { get; set; } = ScorebugLogoSide.None;

    /// <summary>How this element prints a quarter: "Full", "Short", "BeforeQ" (1Q, 2Q), "Number", "Ordinal", or null for the game default.</summary>
    public string? PeriodFormat { get; set; }

    /// <summary>Print the quarter's letters in lower case: 1st instead of 1ST, ot instead of OT.</summary>
    public bool PeriodLowercase { get; set; }

    /// <summary>
    /// How this element prints {{TIMECODE}}: "Full" for the time of day with two finer digits
    /// (12:34:56:34), "Seconds" for HH:MM:SS, "Minutes" for HH:MM, or null for the full clock.
    /// </summary>
    public string? TimecodeFormat { get; set; }

    /// <summary>Print the words in this element's down line in full caps, e.g. 1st &amp; GOAL.</summary>
    public bool DownCaps { get; set; }

    /// <summary>Print {{PLAY_CLOCK}} with a leading colon, e.g. :22, on this element.</summary>
    public bool PlayClockColon { get; set; }

    /// <summary>
    /// Pad a single-digit play clock to two digits, so the element prints 05 instead of 5. It is
    /// independent of the colon: with the colon on, :05 comes out anyway, and both can be on.
    /// </summary>
    public bool PlayClockLeadingZero { get; set; }

    /// <summary>Print {{GAME_CLOCK}} as 09:59. Off prints 9:59 and :59 under a minute on this element.</summary>
    public bool GameClockLeadingZero { get; set; } = true;

    /// <summary>
    /// How this element prints the game clock when the clock shows Final. Always Final never adds
    /// overtime, Final/OT adds one suffix after any overtime, and Final OT count prints Final/2OT
    /// (Final/3OT...) when the game went to multiple overtimes.
    /// </summary>
    public GameClockFinalStyle GameClockFinalStyle { get; set; } = GameClockFinalStyle.Final;

    /// <summary>
    /// The decimal column this element prints after every clock token it carries: 0 is MM:SS,
    /// 1 adds tenths (0:59.9) and 2 adds hundredths (0:59.99). It belongs to the element, so one
    /// scorebug can read tenths while another reads whole seconds, and a conditional can switch it
    /// on for a single element when the clock drops under a minute.
    /// </summary>
    public int ClockDecimals { get; set; }

    /// <summary>Optional artwork from live data: timeout bars or a possession dot.</summary>
    public ScorebugIcon Icon { get; set; } = ScorebugIcon.None;

    /// <summary>For timeout bars: count the visitors' timeouts instead of the home team's.</summary>
    public bool IconVisitors { get; set; }

    /// <summary>
    /// For baseball's bases: the color inside a lit base, independent of the element's outline
    /// color. Empty follows the text color, which is how the diamond looked before it was a setting.
    /// </summary>
    public string IconFillColor { get; set; } = "";

    /// <summary>A team palette slot for the base fill, or Custom for the color above.</summary>
    public ScorebugColorSource IconFillSource { get; set; } = ScorebugColorSource.Custom;

    /// <summary>For the possession dot: mirror it, putting the home side on the left.</summary>
    public bool IconFlipped { get; set; }

    /// <summary>For timeout bars: scale the bars and their gaps. 1 is the box's natural size.</summary>
    public double IconScale { get; set; } = 1;

    /// <summary>For timeout bars and dots: the gap between adjacent bars or dots in pixels.
    /// 0 keeps the automatic slot-based gap, so older shows look unchanged; positive values
    /// are clamped to 0..64 and shrink to fit when the slot is smaller than the gap.</summary>
    public double IconGap { get; set; }

    /// <summary>For timeout bars: stack the bars downward instead of in one row.</summary>
    public bool IconVertical { get; set; }

    /// <summary>For timeout bars: round the ends of each bar. Off draws square-ended bars.</summary>
    public bool IconRounded { get; set; } = true;

    /// <summary>
    /// For timeout bars and dots: used timeouts sit at the right (or the bottom) and grow leftward
    /// as they are taken, so the remaining timeouts stay on the left. Off swaps the ends and the
    /// used timeouts grow left to right.
    /// </summary>
    public bool IconTimeoutFromRight { get; set; } = true;

    /// <summary>
    /// Turns the icon artwork in degrees. 90 lays a possession arrow on its side pointing down,
    /// 180 points it back the other way, and any angle works; 0 is the direction it was designed in.
    /// </summary>
    public double IconRotation { get; set; }

    /// <summary>The color of a timeout bar or pip that has already been used.</summary>
    public string IconUsedColor { get; set; } = "#FF9AA5B2";

    /// <summary>Outline drawn around the icon artwork, separate from the element's border.</summary>
    public double IconBorderThickness { get; set; }

    /// <summary>The icon outline's fixed color.</summary>
    public string IconBorderColor { get; set; } = "#FFFFFFFF";

    /// <summary>Fill painted behind the icon artwork, independent of the element's background.</summary>
    public string IconBackground { get; set; } = "";

    /// <summary>How solid the icon artwork is, independent of the element's opacity.</summary>
    public double IconOpacity { get; set; } = 1;

    /// <summary>
    /// A value the icon follows, written as a token — <c>{{PENALTY_TYPE}}</c>, <c>{{STAT:Turnovers}}</c>.
    /// The icon is on the graphic only while that value is set, so a flag icon appears when a flag is
    /// down and disappears when it is cleared, with no key press in the studio.
    /// </summary>
    public string IconToken { get; set; } = "";

    /// <summary>Where the icon sits relative to its box, in design pixels.</summary>
    public double IconOffsetX { get; set; }
    public double IconOffsetY { get; set; }

    /// <summary>The icon's own color. Empty follows the element's text color.</summary>
    public string IconColor { get; set; } = "";

    /// <summary>
    /// A gradient painted through the text itself, with any number of stops. Off leaves the text in
    /// its flat color; a radial gradient glows out from a centre instead of running in a line.
    /// </summary>
    public ScorebugGradient? TextGradientPaint { get; set; }

    /// <summary>A multi-stop (and optionally radial) gradient for the background plate.</summary>
    public ScorebugGradient? BackgroundGradientPaint { get; set; }

    /// <summary>A surface finish over the background: metal, glass, fabric, grain and so on.</summary>
    public ScorebugTexture? BackgroundTexture { get; set; }

    /// <summary>A surface finish on the text fill itself.</summary>
    public ScorebugTexture? TextTexture { get; set; }

    /// <summary>
    /// How solid the printed value is, separate from the element as a whole and from its plate and
    /// outline. 1 is solid, 0 disappears.
    /// </summary>
    public double TextOpacity { get; set; } = 1;

    /// <summary>How solid the background plate is, on its own.</summary>
    public double BackgroundOpacity { get; set; } = 1;

    /// <summary>How solid the outline is, on its own.</summary>
    public double BorderOpacity { get; set; } = 1;

    /// <summary>A shadow behind the printed value, so lettering stays readable over a busy photo.</summary>
    public bool TextShadow { get; set; }

    /// <summary>The shadow's color, alpha included. A hard black is the broadcast default.</summary>
    public string TextShadowColor { get; set; } = "#CC000000";

    /// <summary>How far the shadow sits down and to the right of the letters, in design pixels.</summary>
    public double TextShadowOffset { get; set; } = 4;

    /// <summary>How soft the shadow's edge is: 0 is a hard drop, 30 a soft glow.</summary>
    public double TextShadowSoftness { get; set; }

    /// <summary>
    /// Which way the shadow falls, in degrees clockwise: 0 sends it right, 90 straight down,
    /// 180 left and 270 up. 45 is the broadcast down-right default.
    /// </summary>
    public double TextShadowAngle { get; set; } = 45;

    /// <summary>How the value sits inside its box: hard left, centred, or hard right.</summary>
    public ScorebugTextAlign TextAlign { get; set; } = ScorebugTextAlign.Center;

    /// <summary>
    /// The hand-over a value plays when it changes: how the old value leaves and the new one
    /// arrives, with its own color keys. Null follows <see cref="Transition"/> instead.
    /// </summary>
    public MotionClip? MotionTransition { get; set; }

    /// <summary>
    /// Motion this element follows: a loop that runs while it is up, or (when the clip is marked
    /// for value changes) the flourish a new value plays.
    /// </summary>
    public MotionClip? MotionAnimation { get; set; }
}

/// <summary>What one item does as its layout comes on air.</summary>
public sealed class LayoutHandover
{
    public string ElementId { get; set; } = "";

    /// <summary>False keeps the item exactly where it is instead of animating it in.</summary>
    public bool Arrives { get; set; } = true;
}

/// <summary>
/// A hand-over saved for one state change: the state on air, the state taken, and the clip that
/// joins them. Several pairs may point at the same clip.
/// </summary>
public sealed class StateTransitionRule
{
    public string FromStateId { get; set; } = ScorebugLayout.MainStateId;
    public string ToStateId { get; set; } = "";
    public MotionClip? Clip { get; set; }
    public double Seconds { get; set; }
}

/// <summary>One element's look inside a layout state: whether it is up, and where it sits.</summary>
public sealed class LayoutStateLayer
{
    public string ElementId { get; set; } = "";
    public bool Visible { get; set; } = true;

    /// <summary>This state's position; null keeps the element where the design put it.</summary>
    public double? X { get; set; }
    public double? Y { get; set; }
}

/// <summary>
/// A saved look for one layout: which layers are up, where they sit, and the hand-over used when
/// the state is taken. This is how a play clock can dissolve away while the game clock moves into
/// its place, and come back later, without touching the designed layout.
/// </summary>
public sealed class LayoutState
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "State";

    /// <summary>The hand-over used when this state is taken: a dissolve by default.</summary>
    public LayoutTransition Transition { get; set; } = LayoutTransition.Fade;
    public double Seconds { get; set; } = 0.35;

    /// <summary>A transition built in the Transition Builder; replaces the preset while it is set.</summary>
    public MotionClip? TransitionClip { get; set; }

    /// <summary>A sound file played when this state is chosen or taken. Blank is silent.</summary>
    public string SoundPath { get; set; } = "";

    public List<LayoutStateLayer> Layers { get; set; } = [];

    /// <summary>
    /// The whole artwork as it looked when this state was captured: every element's text, color,
    /// font, size and place. A state is a complete look, so changing a score color or a stat line
    /// and updating the state keeps that change with the state instead of every state sharing the
    /// design. Null on states saved before this existed; those still apply their layers.
    /// </summary>
    public List<ScorebugElement>? Look { get; set; }

    public LayoutState Copy() => new()
    {
        Id = Id,
        Name = Name,
        Transition = Transition,
        Seconds = Seconds,
        TransitionClip = TransitionClip?.Snapshot(),
        SoundPath = SoundPath,
        Look = Look?.Where(element => element is not null)
            .Select(element => JsonSerializer.Deserialize<ScorebugElement>(JsonSerializer.Serialize(element))!)
            .ToList(),
        Layers = (Layers ?? []).Select(layer => new LayoutStateLayer
        {
            ElementId = layer.ElementId, Visible = layer.Visible, X = layer.X, Y = layer.Y
        }).ToList()
    };

    public void Normalize(IReadOnlyCollection<string> elementIds)
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        if (string.IsNullOrWhiteSpace(Name)) Name = "State";
        Name = Name.Trim();
        if (Name.Length > 60) Name = Name[..60];
        if (!Enum.IsDefined(Transition)) Transition = LayoutTransition.Fade;
        Seconds = Math.Clamp(double.IsFinite(Seconds) ? Seconds : 0.35, 0, 5);
        TransitionClip?.Normalize();
        if (Look is not null)
            Look = Look.Where(element => element is not null
                    && elementIds.Contains(element.Id, StringComparer.OrdinalIgnoreCase))
                .GroupBy(element => element.Id, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First()).Take(200).ToList();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Layers = (Layers ?? [])
            .Where(layer => layer is not null)
            .Select(layer => new LayoutStateLayer
            {
                ElementId = (layer.ElementId ?? "").Trim(),
                Visible = layer.Visible,
                X = layer.X is { } x && double.IsFinite(x) ? x : null,
                Y = layer.Y is { } y && double.IsFinite(y) ? y : null
            })
            .Where(layer => layer.ElementId.Length > 0
                && elementIds.Contains(layer.ElementId, StringComparer.OrdinalIgnoreCase)
                && seen.Add(layer.ElementId))
            .Take(200)
            .ToList();
    }
}

/// <summary>
/// How one take arrives: a built-in hand-over with a length, or a clip built in the Transition
/// Builder that replaces the preset. A part leaving the board and a part arriving back are two of
/// these, and a layout state names its own look with the same shape.
/// </summary>
public sealed class LayoutMotion
{
    public LayoutTransition Transition { get; set; } = LayoutTransition.Fade;
    public double Seconds { get; set; } = 0.3;

    /// <summary>A clip from the Transition Builder; while it is set it replaces the preset.</summary>
    public MotionClip? Clip { get; set; }

    /// <summary>
    /// A video hand-over for this take only. A pair saved in the Transition Manager writes it here
    /// instead of changing the arriving layout's own video, so the next take still uses the design.
    /// </summary>
    public string VideoPath { get; set; } = "";
    public double VideoStartSeconds { get; set; }
    public double VideoCutSeconds { get; set; }
    public string VideoChromaKeyColor { get; set; } = "";
    public double VideoChromaKeyTolerance { get; set; } = 0.16;
    public List<ChromaKeySpec> VideoChromaKeys { get; set; } = [];
    public VideoAttachmentKind VideoAttachment { get; set; } = VideoAttachmentKind.FullFrame;
    public string VideoTargetLayoutId { get; set; } = "";
    public string VideoTargetElementId { get; set; } = "";
    public string VideoTargetTag { get; set; } = "";

    /// <summary>
    /// True when this take switches the same layout from one saved state to another. The canvas
    /// then animates only the items whose look actually changed, so a background or a plate that
    /// is identical in both states stays still instead of sliding or fading with the text that did.
    /// </summary>
    public bool StateChange { get; set; }

    public static LayoutMotion Cut() => new() { Transition = LayoutTransition.Cut, Seconds = 0 };

    public LayoutMotion Copy() => new()
    {
        Transition = Transition,
        Seconds = Seconds,
        Clip = Clip?.Snapshot(),
        VideoPath = VideoPath,
        VideoStartSeconds = VideoStartSeconds,
        VideoCutSeconds = VideoCutSeconds,
        VideoChromaKeyColor = VideoChromaKeyColor,
        VideoChromaKeyTolerance = VideoChromaKeyTolerance,
        VideoChromaKeys = (VideoChromaKeys ?? []).Where(key => key is not null).Select(key => key.Copy()).ToList(),
        VideoAttachment = VideoAttachment,
        VideoTargetLayoutId = VideoTargetLayoutId,
        VideoTargetElementId = VideoTargetElementId,
        VideoTargetTag = VideoTargetTag,
        StateChange = StateChange
    };

    public void Normalize()
    {
        if (!Enum.IsDefined(Transition)) Transition = LayoutTransition.Fade;
        Seconds = Math.Clamp(double.IsFinite(Seconds) ? Seconds : 0.3, 0, 5);
        if (Clip is { } clip)
        {
            clip.Normalize();
            // A clip that carries nothing would play as a cut under a name that promises motion.
            // Saved animations are allowed too: a state pair can name one as its arrival.
            if (clip.IsEmpty) { Clip = null; } else { Clip = clip.Snapshot(); }
        }
        VideoPath = (VideoPath ?? "").Trim();
        VideoStartSeconds = Math.Clamp(double.IsFinite(VideoStartSeconds) ? VideoStartSeconds : 0, 0, 3600);
        VideoCutSeconds = Math.Clamp(double.IsFinite(VideoCutSeconds) ? VideoCutSeconds : 0, 0, 30);
        VideoChromaKeys = ChromaKeySpec.NormalizeAll(VideoChromaKeys, VideoChromaKeyColor, VideoChromaKeyTolerance);
        VideoChromaKeyColor = VideoChromaKeys.FirstOrDefault()?.Color ?? "";
        VideoChromaKeyTolerance = VideoChromaKeys.FirstOrDefault()?.Tolerance ?? 0.16;
        if (!Enum.IsDefined(VideoAttachment)) VideoAttachment = VideoAttachmentKind.FullFrame;
        VideoTargetLayoutId = (VideoTargetLayoutId ?? "").Trim();
        VideoTargetElementId = (VideoTargetElementId ?? "").Trim();
        VideoTargetTag = (VideoTargetTag ?? "").Trim();
        if (VideoAttachment == VideoAttachmentKind.Object && VideoTargetElementId.Length == 0)
            VideoAttachment = VideoAttachmentKind.FullFrame;
        if (VideoAttachment == VideoAttachmentKind.Tag && VideoTargetTag.Length == 0)
            VideoAttachment = VideoAttachmentKind.FullFrame;
    }

    public string Label => Clip is { } clip ? $"Custom · {clip.Name}" : PresetLabel(Transition);

    public static string PresetLabel(LayoutTransition transition) => transition switch
    {
        LayoutTransition.Cut => "Cut",
        LayoutTransition.SlideLeft => "Slide left",
        LayoutTransition.SlideRight => "Slide right",
        LayoutTransition.SlideUp => "Slide up",
        LayoutTransition.SlideDown => "Slide down",
        LayoutTransition.Zoom => "Zoom",
        LayoutTransition.Move => "Move items",
        LayoutTransition.CrossFade => "Cross fade",
        LayoutTransition.DoorOpen => "Door opening",
        LayoutTransition.DoorClose => "Door closing",
        LayoutTransition.Flip => "Flip",
        LayoutTransition.Wipe => "Wipe",
        _ => "Dissolve"
    };
}

public sealed class ScorebugLayout
{
    public int Version { get; set; } = 4;

    /// <summary>Stable identity, so a layout can be the target of a link on another display.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name { get; set; } = "Broadcast Classic";

    /// <summary>
    /// The display this layout sends to when it goes on air. A linked layout switches the other
    /// display to <see cref="LinkLayoutId"/> at the same time, so one click can change a main
    /// scorebug and its matching lower third together.
    /// </summary>
    public string? LinkDisplayId { get; set; }

    /// <summary>The layout id, on <see cref="LinkDisplayId"/>, that this layout switches to.</summary>
    public string? LinkLayoutId { get; set; }

    /// <summary>Design canvas size in pixels. Elements are positioned in this space and scaled to fit any output.</summary>
    public int Width { get; set; } = 1280;
    public int Height { get; set; } = 720;

    /// <summary>
    /// The color behind this layout's artwork — the studio canvas, the previews and the audience
    /// output all paint it. Broadcast green (#FF00B140) turns the same layout into a chroma-key
    /// source; black, white or any other color is set in the studio's canvas bar.
    /// </summary>
    public string Background { get; set; } = "#FF091018";

    /// <summary>
    /// How this layout arrives when the operator switches to it: cut, dissolve, swing, slide or
    /// zoom. The hand-over belongs to the incoming layout, so a main scorebug can snap on while a
    /// lower third dissolves in beside it.
    /// </summary>
    public LayoutTransition Transition { get; set; } = LayoutTransition.Cut;

    /// <summary>How long this layout's hand-over takes, in seconds: 0 cuts, 5 is a slow dissolve.</summary>
    public double TransitionSeconds { get; set; } = 0;

    /// <summary>
    /// When true, a hand-over only animates the items that actually changed between the outgoing
    /// and incoming layouts. Adding one stat window leaves the rest of the graphic still instead of
    /// sliding the whole canvas, which is what an operator expects from a small edit.
    /// </summary>
    public bool OnlyAnimateChanges { get; set; } = true;

    /// <summary>When true, clips tagged MASTER A or MASTER B cover this layout's whole screen
    /// behind the artwork, with no video box needed. When false, those clips only show inside
    /// layout video boxes tagged MASTER A or MASTER B.</summary>
    public bool MasterFullFrame { get; set; } = true;

    /// <summary>
    /// A hand-over built in the transition maker. When it is set it replaces the preset
    /// <see cref="Transition"/> for this layout, keyframe for keyframe, and travels with the layout
    /// in an .spl or .spd file and in a saved game.
    /// </summary>
    public MotionClip? TransitionClip { get; set; }

    /// <summary>
    /// Played when American football records a six-point score. The clip animates the layout's
    /// items and any temporary pieces it carries; null leaves touchdowns still.
    /// </summary>
    public MotionClip? TouchdownAnimation { get; set; }

    /// <summary>
    /// Played when American football records a three-point score. It is independent of the
    /// touchdown clip, so a field goal can be a small pulse while a touchdown fills the frame.
    /// </summary>
    public MotionClip? FieldGoalAnimation { get; set; }

    // Legacy fixed celebrations. New layouts use ScoreVideos, but these stay readable so old game
    // and display files keep their touchdown and field-goal clips instead of losing them on load.
    public ScoreVideo? TouchdownVideo { get; set; }
    public ScoreVideo? FieldGoalVideo { get; set; }

    /// <summary>
    /// Videos keyed by the exact signed score change pressed on the console, e.g. +6, -6, +3 or -2.
    /// This is the current score celebration model; an empty list means no score video.
    /// </summary>
    public List<ScoreVideoRule> ScoreVideos { get; set; } = [];

    /// <summary>
    /// The motion each score value plays, keyed by the signed points added. A value with no entry
    /// falls back to the fixed touchdown and field-goal clips, so old layouts keep their look.
    /// </summary>
    public List<ScoreAnimationRule> ScoreAnimations { get; set; } = [];

    /// <summary>The animation saved for this exact signed score change, or null.</summary>
    public MotionClip? ScoreAnimationForAmount(int amount) =>
        ScoreAnimations?.FirstOrDefault(rule => rule.Amount == amount && rule.Clip is not null
            && !rule.Clip.IsEmpty)?.Clip;

    /// <summary>The length chosen for this score change, or null to keep the clip's own length.</summary>
    public double? ScoreAnimationSecondsFor(int amount) =>
        ScoreAnimations?.FirstOrDefault(rule => rule.Amount == amount && rule.Clip is not null
            && !rule.Clip.IsEmpty)?.Seconds;

    /// <summary>
    /// The motion every score change plays when its own value was not set up. A layout that only
    /// designs +3 and +6 still animates a +2 or a correction instead of printing plainly.
    /// </summary>
    public MotionClip? DefaultScoreAnimation { get; set; }

    /// <summary>How far the default score motion jumps when it is a Spin flip, in design pixels.</summary>
    public double DefaultScoreAnimationJumpHeight { get; set; } = 20;

    /// <summary>The motion one score change plays: its own value first, then the layout default.</summary>
    public MotionClip? ScoreMotionFor(int amount) =>
        ScoreAnimationForAmount(amount)
        ?? (DefaultScoreAnimation is { IsEmpty: false } fallback ? fallback : null);

    /// <summary>
    /// The layer a score change's motion runs on, or empty for the automatic choice. The value's own
    /// row answers first; a value with no row uses the default motion's layer.
    /// </summary>
    public string ScoreMotionTargetFor(int amount)
    {
        var rule = ScoreAnimations?.FirstOrDefault(candidate => candidate.Amount == amount
            && candidate.Clip is not null && !candidate.Clip.IsEmpty);
        if (rule is not null) return (rule.TargetId ?? "").Trim();
        return DefaultScoreAnimation is { IsEmpty: false } ? (DefaultScoreAnimationTargetId ?? "").Trim() : "";
    }

    /// <summary>True when the text contains a score token for either side.</summary>
    public static bool IsScoreContent(string? content)
    {
        var text = content ?? "";
        return text.Contains("{{HOME_SCORE}}", StringComparison.OrdinalIgnoreCase)
            || text.Contains("{{AWAY_SCORE}}", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True when the text prints the score token for the chosen side.</summary>
    public static bool PrintsScoreSide(string? content, bool home)
    {
        var text = content ?? "";
        return text.Contains(home ? "{{HOME_SCORE}}" : "{{AWAY_SCORE}}", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The layer the default score motion runs on, or empty for the automatic choice.</summary>
    public string DefaultScoreAnimationTargetId { get; set; } = "";

    /// <summary>A sound file played when this layout goes on air. Blank is silent.</summary>
    public string SwitchSoundPath { get; set; } = "";

    /// <summary>
    /// Hand-overs saved per state pair: the state on air and the state being taken. 1 → 4 and
    /// 2 → 3 can share one clip while 1 → 2 uses another. A matching pair wins over the arriving
    /// state's own hand-over.
    /// </summary>
    public List<StateTransitionRule> StateTransitions { get; set; } = [];

    /// <summary>The state last taken on air. It is the "from" half of a saved state hand-over.</summary>
    public string ActiveStateId { get; set; } = MainStateId;

    /// <summary>The saved pair rule for one state change, or null when that pair has none.</summary>
    public StateTransitionRule? StateTransitionRuleFor(string? fromStateId, string? toStateId)
    {
        var from = (fromStateId ?? "").Trim();
        var to = string.IsNullOrWhiteSpace(toStateId) ? MainStateId : toStateId.Trim();
        return StateTransitions?.FirstOrDefault(rule =>
            string.Equals(rule.FromStateId, from, StringComparison.OrdinalIgnoreCase)
            && string.Equals(rule.ToStateId, to, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The clip saved for one state pair, or null when that pair has none.</summary>
    public MotionClip? StateTransitionFor(string? fromStateId, string? toStateId) =>
        StateTransitionRuleFor(fromStateId, toStateId)?.Clip;

    /// <summary>Stores the clip for one state pair, or removes the pair when the clip is empty.</summary>
    public void SetStateTransition(string? fromStateId, string? toStateId, MotionClip? clip)
    {
        StateTransitions ??= [];
        var from = string.IsNullOrWhiteSpace(fromStateId) ? MainStateId : fromStateId.Trim();
        var to = (toStateId ?? "").Trim();
        if (to.Length == 0) return;
        StateTransitions.RemoveAll(rule =>
            string.Equals(rule.FromStateId, from, StringComparison.OrdinalIgnoreCase)
            && string.Equals(rule.ToStateId, to, StringComparison.OrdinalIgnoreCase));
        if (clip is null || clip.IsEmpty) return;
        var stored = clip.Snapshot();
        stored.Normalize();
        StateTransitions.Add(new StateTransitionRule { FromStateId = from, ToStateId = to, Clip = stored, Seconds = stored.TotalSeconds });
    }

    /// <summary>The clip assigned to one exact signed score change, or null when none is set.</summary>
    public ScoreVideo? ScoreVideoForAmount(int amount) =>
        ScoreVideos?.FirstOrDefault(rule => rule.Amount == amount)?.Video;

    /// <summary>
    /// Replaces any saved animation for one score value, or removes it when the clip is empty. The
    /// layer the row was aimed at is kept, so changing the motion does not lose its target.
    /// </summary>
    public void SetScoreAnimation(int amount, MotionClip? clip)
    {
        ScoreAnimations ??= [];
        var existing = ScoreAnimations.FirstOrDefault(rule => rule.Amount == amount);
        var target = existing?.TargetId ?? "";
        var seconds = existing?.Seconds;
        var jumpHeight = existing?.JumpHeight ?? 20;
        ScoreAnimations.RemoveAll(rule => rule.Amount == amount);
        if (clip is null || clip.IsEmpty) return;
        var stored = clip.Snapshot();
        MotionClip.ApplySpinFlipJumpHeight(stored, jumpHeight);
        ScoreAnimations.Add(new ScoreAnimationRule { Amount = amount, Clip = stored, TargetId = target, Seconds = seconds, JumpHeight = jumpHeight });
        ScoreAnimations = ScoreAnimations.OrderBy(rule => rule.Amount).ToList();
    }

    /// <summary>Sets how high a Spin flip score motion jumps, in design pixels (0–300).</summary>
    public void SetScoreAnimationJumpHeight(int amount, double jumpHeight)
    {
        var rule = ScoreAnimations?.FirstOrDefault(candidate => candidate.Amount == amount);
        if (rule is null) return;
        rule.JumpHeight = Math.Clamp(double.IsFinite(jumpHeight) ? jumpHeight : 20, 0, 300);
        MotionClip.ApplySpinFlipJumpHeight(rule.Clip, rule.JumpHeight);
    }

    /// <summary>Sets how long one score value's motion runs, or null to keep the clip's length.</summary>
    public void SetScoreAnimationSeconds(int amount, double? seconds)
    {
        var rule = ScoreAnimations?.FirstOrDefault(candidate => candidate.Amount == amount);
        if (rule is null) return;
        rule.Seconds = seconds is { } value && double.IsFinite(value)
            ? Math.Clamp(value, 0.05, 30)
            : null;
    }

    /// <summary>Aims one score value's motion at a layer. Empty means the automatic choice.</summary>
    public void SetScoreAnimationTarget(int amount, string? targetId)
    {
        var rule = ScoreAnimations?.FirstOrDefault(candidate => candidate.Amount == amount);
        if (rule is null) return;
        rule.TargetId = (targetId ?? "").Trim();
    }

    /// <summary>Sets the default score motion and the layer it runs on in one step.</summary>
    public void SetDefaultScoreAnimation(MotionClip? clip, string? targetId = null)
    {
        DefaultScoreAnimation = clip is null || clip.IsEmpty ? null : clip.Snapshot();
        DefaultScoreAnimationTargetId = (targetId ?? "").Trim();
        MotionClip.ApplySpinFlipJumpHeight(DefaultScoreAnimation, DefaultScoreAnimationJumpHeight);
    }

    /// <summary>Sets how high the default score motion jumps when it is a Spin flip.</summary>
    public void SetDefaultScoreAnimationJumpHeight(double jumpHeight)
    {
        DefaultScoreAnimationJumpHeight = Math.Clamp(double.IsFinite(jumpHeight) ? jumpHeight : 20, 0, 300);
        MotionClip.ApplySpinFlipJumpHeight(DefaultScoreAnimation, DefaultScoreAnimationJumpHeight);
    }

    /// <summary>Aims the default score motion at a layer. Empty means the automatic choice.</summary>
    public void SetDefaultScoreAnimationTarget(string? targetId) =>
        DefaultScoreAnimationTargetId = (targetId ?? "").Trim();

    /// <summary>
    /// A video file played as this layout's hand-over, instead of the preset or a motion clip. It
    /// runs full-frame over the outgoing picture and ends with the new layout showing underneath.
    /// </summary>
    public string TransitionVideoPath { get; set; } = "";

    /// <summary>
    /// Where the hand-over video starts. A clip shot for the whole show open is trimmed here, so
    /// the take begins on the beat instead of on whatever frame the file happens to start with.
    /// </summary>
    public double TransitionVideoStartSeconds { get; set; }

    /// <summary>A color made transparent in the hand-over video. Empty leaves the clip untouched.
    /// It mirrors the first of <see cref="TransitionVideoChromaKeys"/>.</summary>
    public string TransitionVideoChromaKeyColor { get; set; } = "";

    /// <summary>How far a pixel may be from the hand-over video's first key color, 0–1.</summary>
    public double TransitionVideoChromaKeyTolerance { get; set; } = 0.16;

    /// <summary>Every color the hand-over video makes transparent, so a clip with two backdrops
    /// needs no second pass in another program.</summary>
    public List<ChromaKeySpec> TransitionVideoChromaKeys { get; set; } = [];

    /// <summary>
    /// Seconds after the hand-over video starts before the incoming layout cuts in underneath it.
    /// 0 cuts as soon as the video's first frame is ready; a positive value keeps the outgoing
    /// picture underneath for that beat, so the cut can land while the video fills the frame.
    /// </summary>
    public double TransitionVideoCutSeconds { get; set; }

    /// <summary>Whole frame, one layout object, or a tag; saved with this layout's hand-over video.</summary>
    public VideoAttachmentKind TransitionVideoAttachment { get; set; } = VideoAttachmentKind.FullFrame;
    public string TransitionVideoTargetLayoutId { get; set; } = "";
    public string TransitionVideoTargetElementId { get; set; } = "";
    public string TransitionVideoTargetTag { get; set; } = "";

    /// <summary>
    /// Items that opt out of the arrival motion for this layout. Empty means the whole graphic
    /// animates together; any entry lets the operator choose, item by item, what happens as this
    /// layout comes on air. Saved with the layout, the display and the game.
    /// </summary>
    public List<LayoutHandover> Handover { get; set; } = [];

    /// <summary>True makes the brand kit's background color the canvas color for this layout.</summary>
    public bool UseBrandBackground { get; set; }

    public static readonly (string Name, int Width, int Height)[] SizePresets =
    [
        ("HD · 1280 × 720", 1280, 720),
        ("Full HD · 1920 × 1080", 1920, 1080),
        ("QHD · 2560 × 1440", 2560, 1440),
        ("4K UHD · 3840 × 2160", 3840, 2160),
        ("Vertical · 1080 × 1920", 1080, 1920),
        ("Square · 1080 × 1080", 1080, 1080)
    ];
    public List<ScorebugElement> Elements { get; set; } = [];

    /// <summary>
    /// Saved looks for this layout. Taking a state applies its layers and publishes with that
    /// state's hand-over, so one layout can cover "scorebug", "scorebug + stats" and "clock only".
    /// </summary>
    public List<LayoutState> States { get; set; } = [];

    /// <summary>
    /// How a layer or group leaves the board when it is taken off from Live Switch. A part is
    /// never only hidden: it dissolves, slides or plays a clip built in the Transition Builder.
    /// </summary>
    public LayoutMotion PartOff { get; set; } = new() { Transition = LayoutTransition.Fade, Seconds = 0.3 };

    /// <summary>How a layer or group arrives back on the board when it is put on from Live Switch.</summary>
    public LayoutMotion PartOn { get; set; } = new() { Transition = LayoutTransition.Fade, Seconds = 0.3 };

    /// <summary>
    /// The hand-over the take on air arrived with, written by whichever publish put this look up.
    /// A feed compares it with the one it drew, so a state or a part can animate even though the
    /// layout id never changed.
    /// </summary>
    public LayoutMotion? PublishedMotion { get; set; }

    /// <summary>
    /// Set on the canvas's own copy of a layout when the take is a state change, so the hand-over
    /// knows to leave unchanged artwork alone. Never saved.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool StateTake { get; set; }

    /// <summary>
    /// Raised by every publish of this layout. The look on air can change without the layout
    /// changing identity, and this is how a feed knows a new take started rather than an edit.
    /// </summary>
    public int PublishSerial { get; set; }

    /// <summary>The id every picker uses for the designed look, the state that always comes first.</summary>
    public const string MainStateId = "main";


    /// <summary>
    /// The layout as it was designed. It is captured the first time a state is added, so returning
    /// to Main after a state has moved the clocks and hidden layers restores the original look.
    /// </summary>
    public LayoutState? MainState { get; set; }

    /// <summary>Names for element groups, so a group reads as a layer in Live Switch.</summary>
    public Dictionary<string, string> GroupNames { get; set; } = [];

    /// <summary>The friendly name of a group: a saved name first, else its first member.</summary>
    public string GroupNameOf(string? groupId)
    {
        if (string.IsNullOrWhiteSpace(groupId)) return "";
        if (GroupNames is { } names && names.TryGetValue(groupId, out var saved) && !string.IsNullOrWhiteSpace(saved))
            return saved.Trim();
        var members = Elements.Where(element => element.InGroup(groupId)).ToList();
        var first = members.FirstOrDefault()?.Name ?? "Group";
        return members.Count > 1 ? $"{first} +{members.Count - 1}" : first;
    }

    /// <summary>Every group in this layout, in element order, with its display name.</summary>
    public IReadOnlyList<(string Id, string Name)> Groups() => Elements
        .SelectMany(element => element.AllGroups)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Select(id => (id, GroupNameOf(id)))
        .ToArray();

    public LayoutState? StateFor(string? id) => id is null ? null
        : string.Equals(id, MainStateId, StringComparison.OrdinalIgnoreCase)
            ? MainState
            : States.FirstOrDefault(state =>
                string.Equals(state.Id, id, StringComparison.OrdinalIgnoreCase)
                || string.Equals(state.Name, id, StringComparison.OrdinalIgnoreCase));

    public static ScorebugLayout Default() => new()
    {
        Elements =
        [
            // Home is the right-hand side and the visitors are on the left, matching the way the
            // default console and most broadcast layouts read from the operator's seat.
            new() { Name="Home team", Content="{{HOME_TEAM}}", X=906, Y=236, Width=300, Height=54, FontSize=36 },
            new() { Name="Home score", Content="{{HOME_SCORE}}", X=906, Y=300, Width=300, Height=126, FontSize=102, ForegroundSource=ScorebugColorSource.HomePrimary },
            new() { Name="Away team", Content="{{AWAY_TEAM}}", X=74, Y=236, Width=300, Height=54, FontSize=36 },
            new() { Name="Away score", Content="{{AWAY_SCORE}}", X=74, Y=300, Width=300, Height=126, FontSize=102, ForegroundSource=ScorebugColorSource.AwayPrimary },
            new() { Name="Period", Content="{{PERIOD}}", X=470, Y=225, Width=340, Height=52, FontSize=28 },
            new() { Name="Game Clock", Content="{{GAME_CLOCK}}", X=430, Y=300, Width=420, Height=92, FontSize=72, Transition=ScorebugTransition.Cut },
            new() { Name="Home logo", Kind=ScorebugElementKind.Logo, LogoSide=ScorebugLogoSide.Home, Content="HOME LOGO", X=1082, Y=160, Width=120, Height=64, FontSize=20 },
            new() { Name="Away logo", Kind=ScorebugElementKind.Logo, LogoSide=ScorebugLogoSide.Away, Content="AWAY LOGO", X=78, Y=160, Width=120, Height=64, FontSize=20 }
        ]
    };

    /// <summary>A deep copy with brand new element ids, so a duplicated layout edits independently.</summary>
    public ScorebugLayout Copy(string? name = null)
    {
        var copy = JsonSerializer.Deserialize<ScorebugLayout>(JsonSerializer.Serialize(this))!;
        copy.Name = name ?? $"{Name} copy";
        // A duplicate is its own layout: it keeps the link settings but gets a fresh identity.
        copy.Id = Guid.NewGuid().ToString("N");
        var freshIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var element in copy.Elements) freshIds[element.Id] = Guid.NewGuid().ToString("N");
        foreach (var element in copy.Elements) element.Id = freshIds[element.Id];
        foreach (var state in (copy.States ?? []).Append(copy.MainState))
            if (state is not null)
            {
                foreach (var layer in state.Layers ?? [])
                    if (freshIds.TryGetValue(layer.ElementId, out var freshLayerId)) layer.ElementId = freshLayerId;
                foreach (var element in state.Look ?? [])
                    if (freshIds.TryGetValue(element.Id, out var freshLookId)) element.Id = freshLookId;
            }
        // Every clip in the layout was keyed against the old ids. Remap them in the same breath, or
        // per-item keys silently vanish the moment a layout is duplicated or imported.
        copy.RemapMotionReferences(Id, copy.Id, freshIds);
        return copy;
    }

    /// <summary>
    /// Rewrites every motion reference after a copy gives the layout and its elements fresh ids.
    /// Whole-graphic keys carry an empty piece id and stay empty; temporary pieces keep their own
    /// clip-local ids. A clip that named this layout now names the copy.
    /// </summary>
    public void RemapMotionReferences(string? fromLayoutId, string toLayoutId,
        IReadOnlyDictionary<string, string> elementIds)
    {
        string Map(string? id)
        {
            var key = (id ?? "").Trim();
            return key.Length > 0 && elementIds.TryGetValue(key, out var fresh) ? fresh : key;
        }

        void Remap(MotionClip? clip)
        {
            if (clip is null) return;
            foreach (var phase in clip.Phases ?? [])
            {
                foreach (var track in phase.Tracks ?? []) track.PieceId = Map(track.PieceId);
                foreach (var track in phase.Colors ?? []) track.PieceId = Map(track.PieceId);
            }
            clip.PieceOrder = (clip.PieceOrder ?? []).Select(Map).ToList();
            // A row dragged later on the timeline is stored against its element id too, so the
            // starts travel with the copy or the item snaps back to its order slot.
            if (clip.ItemStarts is { Count: > 0 })
            {
                var starts = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                foreach (var pair in clip.ItemStarts)
                {
                    var id = Map(pair.Key);
                    if (id.Length > 0 && !starts.ContainsKey(id)) starts[id] = pair.Value;
                }
                clip.ItemStarts = starts;
            }
            if (!string.IsNullOrWhiteSpace(fromLayoutId)
                && string.Equals(clip.TimelineLayoutId, fromLayoutId, StringComparison.OrdinalIgnoreCase))
                clip.TimelineLayoutId = toLayoutId;
        }

        foreach (var element in Elements)
        {
            Remap(element.MotionTransition);
            Remap(element.MotionAnimation);
        }
        Remap(TransitionClip);
        Remap(TouchdownAnimation);
        Remap(FieldGoalAnimation);
        foreach (var entry in Handover ?? [])
            entry.ElementId = Map(entry.ElementId);
        // A state's captured artwork carries its own per-item clips; they belong to the copy too.
        foreach (var state in (States ?? []).Append(MainState))
        {
            if (state is null) continue;
            foreach (var element in state.Look ?? [])
            {
                Remap(element.MotionTransition);
                Remap(element.MotionAnimation);
            }
        }
    }
}

/// <summary>What a display exists for. A wayfinding board or the emergency card can own a screen
/// of its own instead of borrowing whichever show display the operator happened to select.</summary>
public enum DisplayKind
{
    Show,
    Wayfinding,
    Emergency
}

/// <summary>
/// One program feed. A show usually has a main scorebug display and a lower-thirds display, and
/// each one keeps its own set of layouts and its own choice of what is on air.
/// </summary>
public sealed class ScorebugDisplay
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Program";

    /// <summary>Show, wayfinding or emergency. Everything renders the same way; the kind only
    /// decides which lists a display is offered in and which boards may claim it.</summary>
    public DisplayKind Kind { get; set; } = DisplayKind.Show;

    /// <summary>
    /// The index of the full-screen MASTER channel this display keeps on video, or -1 for none.
    /// When full-frame is on only the newest cued channel (the highest order) covers the display,
    /// so taking one master takes the other off video. When it is off no channel covers the
    /// screen and layout video boxes tagged MASTER A or MASTER B show each channel.
    /// </summary>
    public static int FullFrameMasterIndex(bool masterFullFrame, IReadOnlyList<int> orders)
    {
        if (!masterFullFrame || orders is null || orders.Count == 0) return -1;
        var best = -1;
        var bestOrder = 0;
        for (var index = 0; index < orders.Count; index++)
        {
            if (orders[index] <= 0 || orders[index] < bestOrder) continue;
            if (orders[index] == bestOrder && best >= 0) continue;
            best = index;
            bestOrder = orders[index];
        }
        return best;
    }

    public List<ScorebugLayout> Layouts { get; set; } = [];

    /// <summary>The layout last open for editing on this display.</summary>
    public int ActiveIndex { get; set; }

    /// <summary>The layout this display is currently sending to its audience output.</summary>
    public int PublishedIndex { get; set; }

    /// <summary>When the current layout went on air, used to play its layer timeline from zero.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime PublishedAtUtc { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Extra layouts layered on the same on-air feed. The published layout is always included; these
    /// ids keep lower thirds, bugs and other items on screen alongside it instead of replacing it.
    /// </summary>
    public List<string> PinnedLayoutIds { get; set; } = [];

    /// <summary>
    /// The node rules that run on this display. They are saved with the display and evaluated against
    /// the published game state, so a low play clock can recolor a value or switch layouts live.
    /// </summary>
    public List<AutomationRule> Automations { get; set; } = [];

    /// <summary>
    /// The broadcast channel this display feeds: raster, safe areas and the graphic stacks that
    /// travel with every layout sent to a router or a stream. The channel belongs to the display,
    /// not to one layout, so switching artwork never changes the format going out.
    /// </summary>
    public BroadcastProfile Broadcast { get; set; } = new();
}

/// <summary>What is written to scorebug.json: every display, with its layouts and what is on air.</summary>
/// <summary>
/// Where a video transition or video animation lands. Whole frame plays over the full stage;
/// Object plays inside one layout element; Tag plays over the video element(s) carrying that tag.
/// </summary>
public enum VideoAttachmentKind { FullFrame, Object, Tag }

/// <summary>
/// A hand-over or animation cut from a video file in the media library. It keeps the file, the
/// mark in the operator chose, the beat the incoming picture cuts in on, the attachment target
/// and the chroma keys painted out, so one entry can be picked by name from every live surface.
/// </summary>
public sealed class VideoTransition
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>The label every transition list shows. It is separate from <see cref="Tag"/>.</summary>
    public string Name { get; set; } = "Video transition";

    /// <summary>
    /// The output tag this hand-over belongs to, so a list can group it. Empty means it follows its
    /// own name, which is how entries made before tags existed keep working. When
    /// <see cref="Attachment"/> is Tag this is the tag the clip is attached to.
    /// </summary>
    public string Tag { get; set; } = "";

    /// <summary>Whole frame, one specific object, or a tag. Defaults to whole frame.</summary>
    public VideoAttachmentKind Attachment { get; set; } = VideoAttachmentKind.FullFrame;

    /// <summary>The layout that owns the attached object, for <see cref="VideoAttachmentKind.Object"/>.</summary>
    public string TargetLayoutId { get; set; } = "";

    /// <summary>The element id the clip is attached to, for <see cref="VideoAttachmentKind.Object"/>.</summary>
    public string TargetElementId { get; set; } = "";

    public string Path { get; set; } = "";

    /// <summary>Where in the file the hand-over starts, in seconds.</summary>
    public double MarkInSeconds { get; set; }

    /// <summary>Seconds after the clip starts before the incoming layout cuts in underneath it.</summary>
    public double CutSeconds { get; set; }

    /// <summary>The clip's own length when it was made, so a surface can clear the overlay on time.</summary>
    public double LengthSeconds { get; set; }

    public string ChromaKeyColor { get; set; } = "";
    public double ChromaKeyTolerance { get; set; } = 0.16;
    public List<ChromaKeySpec> ChromaKeys { get; set; } = [];

    /// <summary>The keys that actually paint out, in the order the shader applies them.</summary>
    public List<ChromaKeySpec> EffectiveKeys() =>
        ChromaKeySpec.NormalizeAll(ChromaKeys, ChromaKeyColor, ChromaKeyTolerance);

    [System.Text.Json.Serialization.JsonIgnore]
    public string FileLabel => string.IsNullOrWhiteSpace(Path) ? "no file" : System.IO.Path.GetFileName(Path);

    public VideoTransition Copy() => new()
    {
        Id = Id, Name = Name, Tag = Tag, Attachment = Attachment,
        TargetLayoutId = TargetLayoutId, TargetElementId = TargetElementId,
        Path = Path, MarkInSeconds = MarkInSeconds,
        CutSeconds = CutSeconds, LengthSeconds = LengthSeconds,
        ChromaKeyColor = ChromaKeyColor, ChromaKeyTolerance = ChromaKeyTolerance,
        ChromaKeys = (ChromaKeys ?? []).Where(key => key is not null).Select(key => key.Copy()).ToList()
    };

    public void Normalize()
    {
        Name = string.IsNullOrWhiteSpace(Name) ? "Video transition" : Name.Trim();
        if (Name.Length > 60) Name = Name[..60];
        Tag = (Tag ?? "").Trim();
        if (Tag.Length > 40) Tag = Tag[..40];
        if (!Enum.IsDefined(Attachment)) Attachment = VideoAttachmentKind.FullFrame;
        TargetLayoutId = (TargetLayoutId ?? "").Trim();
        TargetElementId = (TargetElementId ?? "").Trim();
        if (Attachment == VideoAttachmentKind.Object && TargetElementId.Length == 0)
            Attachment = VideoAttachmentKind.FullFrame;
        if (Attachment == VideoAttachmentKind.Tag && Tag.Length == 0)
            Attachment = VideoAttachmentKind.FullFrame;
        Path = (Path ?? "").Trim();
        MarkInSeconds = Math.Clamp(double.IsFinite(MarkInSeconds) ? MarkInSeconds : 0, 0, 3600);
        CutSeconds = Math.Clamp(double.IsFinite(CutSeconds) ? CutSeconds : 0, 0, 30);
        LengthSeconds = Math.Clamp(double.IsFinite(LengthSeconds) ? LengthSeconds : 0, 0, 3600);
        ChromaKeys = EffectiveKeys();
        ChromaKeyColor = ChromaKeys.FirstOrDefault()?.Color ?? "";
        ChromaKeyTolerance = ChromaKeys.FirstOrDefault()?.Tolerance ?? 0.16;
    }
}

/// <summary>
/// A hand-over saved for one layout pair: the layout on air and the layout being taken, with the
/// preset, clip or video that joins them. Created in the Transition Manager, so a show does not
/// have to repeat the same transition on every layout.
/// </summary>
public sealed class LayoutTransitionRule
{
    public string FromLayoutId { get; set; } = "";
    public string ToLayoutId { get; set; } = "";
    public LayoutTransition Transition { get; set; } = LayoutTransition.Fade;
    public double Seconds { get; set; } = 0.5;
    public MotionClip? Clip { get; set; }
    public string VideoPath { get; set; } = "";
    public double VideoStartSeconds { get; set; }
    public double VideoCutSeconds { get; set; }
    public string VideoChromaKeyColor { get; set; } = "";
    public double VideoChromaKeyTolerance { get; set; } = 0.16;
    public List<ChromaKeySpec> VideoChromaKeys { get; set; } = [];
    public VideoAttachmentKind VideoAttachment { get; set; } = VideoAttachmentKind.FullFrame;
    public string VideoTargetLayoutId { get; set; } = "";
    public string VideoTargetElementId { get; set; } = "";
    public string VideoTargetTag { get; set; } = "";

    public LayoutTransitionRule Copy() => new()
    {
        FromLayoutId = FromLayoutId,
        ToLayoutId = ToLayoutId,
        Transition = Transition,
        Seconds = Seconds,
        Clip = Clip?.Snapshot(),
        VideoPath = VideoPath,
        VideoStartSeconds = VideoStartSeconds,
        VideoCutSeconds = VideoCutSeconds,
        VideoChromaKeyColor = VideoChromaKeyColor,
        VideoChromaKeyTolerance = VideoChromaKeyTolerance,
        VideoChromaKeys = VideoChromaKeys.Select(key => key.Copy()).ToList(),
        VideoAttachment = VideoAttachment,
        VideoTargetLayoutId = VideoTargetLayoutId,
        VideoTargetElementId = VideoTargetElementId,
        VideoTargetTag = VideoTargetTag
    };

    public void Normalize()
    {
        FromLayoutId = (FromLayoutId ?? "").Trim();
        ToLayoutId = (ToLayoutId ?? "").Trim();
        if (!Enum.IsDefined(Transition)) Transition = LayoutTransition.Fade;
        Seconds = Math.Clamp(double.IsFinite(Seconds) ? Seconds : 0.5, 0, 5);
        if (Clip is { } clip)
        {
            clip.Normalize();
            if (clip.Kind != MotionKind.Transition || clip.IsEmpty) Clip = null; else Clip = clip.Snapshot();
        }
        VideoPath = (VideoPath ?? "").Trim();
        VideoStartSeconds = Math.Clamp(double.IsFinite(VideoStartSeconds) ? VideoStartSeconds : 0, 0, 3600);
        VideoCutSeconds = Math.Clamp(double.IsFinite(VideoCutSeconds) ? VideoCutSeconds : 0, 0, 30);
        VideoChromaKeys = ChromaKeySpec.NormalizeAll(VideoChromaKeys, VideoChromaKeyColor, VideoChromaKeyTolerance);
        VideoChromaKeyColor = VideoChromaKeys.FirstOrDefault()?.Color ?? "";
        VideoChromaKeyTolerance = VideoChromaKeys.FirstOrDefault()?.Tolerance ?? 0.16;
        if (!Enum.IsDefined(VideoAttachment)) VideoAttachment = VideoAttachmentKind.FullFrame;
        VideoTargetLayoutId = (VideoTargetLayoutId ?? "").Trim();
        VideoTargetElementId = (VideoTargetElementId ?? "").Trim();
        VideoTargetTag = (VideoTargetTag ?? "").Trim();
        if (VideoAttachment == VideoAttachmentKind.Object && VideoTargetElementId.Length == 0)
            VideoAttachment = VideoAttachmentKind.FullFrame;
        if (VideoAttachment == VideoAttachmentKind.Tag && VideoTargetTag.Length == 0)
            VideoAttachment = VideoAttachmentKind.FullFrame;
    }
}

public sealed class ScorebugDocument
{
    public int Version { get; set; } = 6;
    public List<ScorebugDisplay> Displays { get; set; } = [];
    public int ActiveDisplayIndex { get; set; }

    /// <summary>
    /// The show's saved transitions. Every layout and element also carries its own copy, so nothing
    /// depends on the library; this is the list the makers offer for reuse.
    /// </summary>
    public List<MotionClip> Transitions { get; set; } = [];

    /// <summary>The show's saved animations, for reuse across elements and layouts.</summary>
    public List<MotionClip> Animations { get; set; } = [];

    /// <summary>
    /// Video hand-overs made from a media clip: the file, its mark in, the beat the layout cuts in
    /// on and its chroma keys. Every live surface lists them by name.
    /// </summary>
    public List<VideoTransition> VideoTransitions { get; set; } = [];

    /// <summary>
    /// Video animations made from media clips and managed by the Animation Manager: the same clip,
    /// mark in, cut beat, chroma keys and attachment choice as a video transition, but selected
    /// from the animation library.
    /// </summary>
    public List<VideoTransition> VideoAnimations { get; set; } = [];

    /// <summary>Hand-overs saved per layout pair (A → B), created in the Transition Manager.</summary>
    public List<LayoutTransitionRule> LayoutTransitions { get; set; } = [];

    /// <summary>The show's brand kit, shared by every layout and template.</summary>
    public BrandKit Brand { get; set; } = new();

    /// <summary>The ordered scene sequence used by the CONTENT storyboard.</summary>
    public Storyboard Storyboard { get; set; } = new();

    /// <summary>Named sponsor regions and the assets attached to them.</summary>
    public List<SponsorSlot> Sponsors { get; set; } = [];

    /// <summary>A v3 file held one flat list of layouts for one screen; read so it still opens.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<ScorebugLayout>? Layouts { get; set; }
    public int ActiveIndex { get; set; }
    public int PublishedIndex { get; set; }
}

public sealed class ScorebugCatalog
{
    /// <summary>The id a picker passes for the designed look rather than a saved state.</summary>
    public const string MainStateId = ScorebugLayout.MainStateId;

    /// <summary>Live T-bar mix: the preview layout drawn over the live layout at progress 0..1.
    /// Transient only; it is never saved with the show.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? LiveMixLayoutId { get; private set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public double LiveMixProgress { get; private set; }

    /// <summary>
    /// Shows the preview layout over the live layout at a T-bar position of 0..1. An empty layout
    /// id or a progress of 0 clears the mix. Nothing is saved to disk; every view is told to redraw.
    /// </summary>
    public void SetLiveMix(string? layoutId, double progress)
    {
        var id = (layoutId ?? "").Trim();
        var clamped = Math.Clamp(double.IsFinite(progress) ? progress : 0, 0, 1);
        if (id.Length == 0 || clamped <= 0 || FindLayout(id) is null) { id = ""; clamped = 0; }
        if (string.Equals(LiveMixLayoutId ?? "", id, StringComparison.OrdinalIgnoreCase)
            && Math.Abs(LiveMixProgress - clamped) < 0.0001) return;
        LiveMixLayoutId = id.Length == 0 ? null : id;
        LiveMixProgress = clamped;
        Changed?.Invoke();
    }

    readonly string _path;

    /// <summary>Every program feed in this game. A new game starts with one display.</summary>
    public List<ScorebugDisplay> Displays { get; private set; } = [];

    /// <summary>The display whose layouts the studio is editing.</summary>
    public int ActiveDisplayIndex { get; private set; }

    public string? Warning { get; private set; }
    public event Action? Changed;

    /// <summary>
    /// Raised while a studio drag or resize is still under the mouse, after the elements have moved
    /// but before the edit is saved. Previews follow the box as it is dragged instead of waiting
    /// for the mouse button to come up; nothing is persisted and no undo point is recorded.
    /// </summary>
    public event Action? LivePreview;

    /// <summary>Tells every preview to redraw the in-progress edit without saving it.</summary>
    public void NotifyLivePreview() => LivePreview?.Invoke();

    /// <summary>Saved transitions the makers can apply again.</summary>
    public List<MotionClip> Transitions { get; private set; } = [];

    /// <summary>Saved animations the makers can apply again.</summary>
    public List<MotionClip> Animations { get; private set; } = [];

    /// <summary>Video hand-overs made from media clips, listed by every live surface.</summary>
    public List<VideoTransition> VideoTransitions { get; private set; } = [];

    /// <summary>Video animations made from media clips, managed by the Animation Manager.</summary>
    public List<VideoTransition> VideoAnimations { get; private set; } = [];

    /// <summary>Hand-overs saved per layout pair (A → B), created in the Transition Manager.</summary>
    public List<LayoutTransitionRule> LayoutTransitions { get; private set; } = [];

    /// <summary>The show's brand kit. Every template and every layout marked with a brand role follows it.</summary>
    public BrandKit Brand { get; private set; } = new();

    /// <summary>The CONTENT storyboard sequence. Scenes point at real layouts, never copies.</summary>
    public Storyboard Storyboard { get; private set; } = new();

    /// <summary>Named sponsor regions and the assets attached to them.</summary>
    public List<SponsorSlot> Sponsors { get; private set; } = [];

    public ScorebugCatalog(string? path = null)
    {
        _path = path ?? AppPaths.Combine("scorebug.json");
        try { Load(); }
        catch (Exception ex)
        {
            Displays = [DefaultDisplay()];
            Warning = $"Could not load scorebug layout: {ex.Message}";
        }
        Validate();
    }

    /// <summary>A display and the layout that has to change with it, in another display.</summary>
    public sealed record LayoutLink(string DisplayId, int LayoutIndex);

    static ScorebugDisplay DefaultDisplay(string? presetId = null) => new()
    {
        Name = "Program",
        Layouts = [ScorebugPresets.Build(presetId)]
    };

    static ScorebugDisplay BlankDisplay(int number) => new()
    {
        Name = $"Display {number}",
        Layouts = [new ScorebugLayout { Name = "Layout 1" }]
    };

    public ScorebugDisplay ActiveDisplay => Displays[Math.Clamp(ActiveDisplayIndex, 0, Displays.Count - 1)];

    /// <summary>The layouts of the display being edited.</summary>
    public IReadOnlyList<ScorebugLayout> Layouts => ActiveDisplay.Layouts;

    public int ActiveIndex => ActiveDisplay.ActiveIndex;

    public int PublishedIndex => ActiveDisplay.PublishedIndex;

    /// <summary>The layout being designed and previewed.</summary>
    public ScorebugLayout Layout => ActiveDisplay.Layouts[Math.Clamp(ActiveDisplay.ActiveIndex, 0, ActiveDisplay.Layouts.Count - 1)];

    /// <summary>The layout currently on air. It changes only when Update Output is pressed.</summary>
    public ScorebugLayout PublishedLayout => ActiveDisplay.Layouts[Math.Clamp(ActiveDisplay.PublishedIndex, 0, ActiveDisplay.Layouts.Count - 1)];

    // ---------- displays ----------

    public ScorebugDisplay? FindDisplay(string? id) =>
        id is null ? null : Displays.FirstOrDefault(display => string.Equals(display.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Finds a layout anywhere in the document, for a live-layout feed.</summary>
    public ScorebugLayout? FindLayout(string? layoutId)
    {
        if (string.IsNullOrWhiteSpace(layoutId)) return null;
        foreach (var display in Displays)
        {
            var layout = display.Layouts.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, layoutId, StringComparison.OrdinalIgnoreCase));
            if (layout is not null) return layout;
        }
        return null;
    }

    /// <summary>The display that owns a layout, so a nested feed can follow that display's rules.</summary>
    public ScorebugDisplay? FindDisplayOfLayout(string? layoutId)
    {
        if (string.IsNullOrWhiteSpace(layoutId)) return null;
        return Displays.FirstOrDefault(display => display.Layouts.Any(layout =>
            string.Equals(layout.Id, layoutId, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// True when putting <paramref name="nestedLayoutId"/> inside <paramref name="hostLayoutId"/> would
    /// make the feed contain itself, directly or through another live layout.
    /// </summary>
    public bool WouldCreateLayoutCycle(string? hostLayoutId, string? nestedLayoutId)
    {
        if (string.IsNullOrWhiteSpace(hostLayoutId) || string.IsNullOrWhiteSpace(nestedLayoutId)) return false;
        if (string.Equals(hostLayoutId, nestedLayoutId, StringComparison.OrdinalIgnoreCase)) return true;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool Reaches(string? id)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;
            if (string.Equals(id, hostLayoutId, StringComparison.OrdinalIgnoreCase)) return true;
            if (!visited.Add(id)) return false;
            var source = FindLayout(id);
            if (source is null) return false;
            return source.Elements.Any(element => element.Kind == ScorebugElementKind.Layout && Reaches(element.NestedLayoutId));
        }
        return Reaches(nestedLayoutId);
    }

    public IReadOnlyList<ScorebugLayout> LayoutsOf(string? displayId) =>
        (FindDisplay(displayId) ?? ActiveDisplay).Layouts;

    public ScorebugLayout? LayoutOf(string? displayId, int index)
    {
        var layouts = LayoutsOf(displayId);
        return layouts.Count == 0 ? null : layouts[Math.Clamp(index, 0, layouts.Count - 1)];
    }

    /// <summary>What a display is actually sending to its audience output.</summary>
    public ScorebugLayout PublishedLayoutOf(string? displayId)
    {
        var display = FindDisplay(displayId) ?? ActiveDisplay;
        return display.Layouts[Math.Clamp(display.PublishedIndex, 0, display.Layouts.Count - 1)];
    }

    /// <summary>Every layout currently on air for a display: the published one plus any pinned layers.</summary>
    public IReadOnlyList<ScorebugLayout> PublishedLayoutsOf(string? displayId)
    {
        var display = FindDisplay(displayId) ?? ActiveDisplay;
        if (display.Layouts.Count == 0) return [];
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { display.Layouts[Math.Clamp(display.PublishedIndex, 0, display.Layouts.Count - 1)].Id };
        foreach (var id in display.PinnedLayoutIds ?? []) ids.Add(id);
        return display.Layouts.Where(layout => ids.Contains(layout.Id)).ToArray();
    }

    /// <summary>
    /// A single view of everything on air. With one layout it is that exact layout (so existing
    /// transitions and previews are untouched); with pinned layers it is a stable composite whose
    /// elements are drawn together, in display order.
    /// </summary>
    public ScorebugLayout PublishedCompositeOf(string? displayId)
    {
        var layouts = PublishedLayoutsOf(displayId);
        if (layouts.Count == 0) return PublishedLayoutOf(displayId);
        if (layouts.Count == 1) return layouts[0];
        var first = layouts[0];
        return new ScorebugLayout
        {
            Id = string.Join("+", layouts.Select(layout => layout.Id)),
            Name = string.Join(" + ", layouts.Select(layout => layout.Name)),
            Width = first.Width,
            Height = first.Height,
            Background = first.Background,
            Transition = first.Transition,
            TransitionSeconds = first.TransitionSeconds,
            OnlyAnimateChanges = first.OnlyAnimateChanges,
            MasterFullFrame = first.MasterFullFrame,
            TransitionClip = first.TransitionClip,
            TouchdownAnimation = first.TouchdownAnimation,
            FieldGoalAnimation = first.FieldGoalAnimation,
            TouchdownVideo = first.TouchdownVideo,
            FieldGoalVideo = first.FieldGoalVideo,
            ScoreVideos = first.ScoreVideos,
            ScoreAnimations = first.ScoreAnimations,
            DefaultScoreAnimation = first.DefaultScoreAnimation,
            DefaultScoreAnimationTargetId = first.DefaultScoreAnimationTargetId,
            DefaultScoreAnimationJumpHeight = first.DefaultScoreAnimationJumpHeight,
            TransitionVideoPath = first.TransitionVideoPath,
            TransitionVideoStartSeconds = first.TransitionVideoStartSeconds,
            TransitionVideoChromaKeyColor = first.TransitionVideoChromaKeyColor,
            TransitionVideoChromaKeyTolerance = first.TransitionVideoChromaKeyTolerance,
            TransitionVideoChromaKeys = first.TransitionVideoChromaKeys,
            TransitionVideoCutSeconds = first.TransitionVideoCutSeconds,
            TransitionVideoAttachment = first.TransitionVideoAttachment,
            TransitionVideoTargetLayoutId = first.TransitionVideoTargetLayoutId,
            TransitionVideoTargetElementId = first.TransitionVideoTargetElementId,
            TransitionVideoTargetTag = first.TransitionVideoTargetTag,
            Handover = first.Handover,
            PartOff = first.PartOff,
            PartOn = first.PartOn,
            PublishedMotion = first.PublishedMotion,
            PublishSerial = first.PublishSerial,
            Elements = layouts.SelectMany(layout => layout.Elements).ToList()
        };
    }

    public bool IsPublished(string? displayId, int layoutIndex)
    {
        var display = FindDisplay(displayId);
        if (display is null) return false;
        var index = Math.Clamp(layoutIndex, 0, display.Layouts.Count - 1);
        return display.PublishedIndex == index || display.PinnedLayoutIds?.Contains(display.Layouts[index].Id, StringComparer.OrdinalIgnoreCase) == true;
    }

    public bool IsLayoutPinned(string? displayId, string layoutId)
    {
        var display = FindDisplay(displayId);
        return display is not null && display.PinnedLayoutIds?.Contains(layoutId, StringComparer.OrdinalIgnoreCase) == true;
    }

    /// <summary>
    /// Replaces one display's node rules. The window edits a local copy; this is the single point
    /// that saves the graph, validates it and asks every preview to re-evaluate it.
    /// </summary>
    public void UpdateAutomations(string? displayId, IEnumerable<AutomationRule>? rules)
    {
        var display = FindDisplay(displayId);
        if (display is null) return;
        display.Automations = AutomationRules.Normalize(rules?.Select(rule => rule?.Copy()));
        Save();
        Changed?.Invoke();
    }

    /// <summary>Adds or removes a layout from the layered on-air feed.</summary>
    public void SetLayoutPinned(string? displayId, string layoutId, bool pinned)
    {
        var display = FindDisplay(displayId);
        if (display is null || display.Layouts.All(layout => !string.Equals(layout.Id, layoutId, StringComparison.OrdinalIgnoreCase))) return;
        display.PinnedLayoutIds ??= [];
        var changed = false;
        if (pinned)
        {
            if (!display.PinnedLayoutIds.Contains(layoutId, StringComparer.OrdinalIgnoreCase))
            {
                display.PinnedLayoutIds.Add(layoutId);
                changed = true;
            }
        }
        else changed = display.PinnedLayoutIds.RemoveAll(id => string.Equals(id, layoutId, StringComparison.OrdinalIgnoreCase)) > 0;
        if (!changed) return;
        Save();
        Changed?.Invoke();
    }

    /// <summary>
    /// Where a layout sends the other screen when it is chosen. Null when the layout has no link or
    /// the link no longer resolves (a deleted layout, or a link pointing at its own display).
    /// </summary>
    public LayoutLink? LinkTarget(string? displayId, int layoutIndex)
    {
        var source = FindDisplay(displayId);
        if (source is null || layoutIndex < 0 || layoutIndex >= source.Layouts.Count) return null;
        var layout = source.Layouts[layoutIndex];
        if (string.IsNullOrWhiteSpace(layout.LinkDisplayId) || string.IsNullOrWhiteSpace(layout.LinkLayoutId)) return null;
        var target = FindDisplay(layout.LinkDisplayId);
        if (target is null || string.Equals(target.Id, source.Id, StringComparison.OrdinalIgnoreCase)) return null;
        var index = target.Layouts.FindIndex(candidate => string.Equals(candidate.Id, layout.LinkLayoutId, StringComparison.OrdinalIgnoreCase));
        return index < 0 ? null : new LayoutLink(target.Id, index);
    }

    /// <summary>Adds a second (or third) program feed and makes it the one being edited.</summary>
    public int AddDisplay(string? name = null, DisplayKind kind = DisplayKind.Show)
    {
        var display = BlankDisplay(Displays.Count + 1);
        display.Kind = kind;
        if (!string.IsNullOrWhiteSpace(name)) display.Name = name.Trim();
        Displays.Add(display);
        ActiveDisplayIndex = Displays.Count - 1;
        Save();
        Changed?.Invoke();
        return ActiveDisplayIndex;
    }

    /// <summary>
    /// The display a wayfinding board or the emergency card owns, creating it the first time it is
    /// needed. Idempotent, so publishing a board twice never stacks a second screen behind it.
    /// </summary>
    public ScorebugDisplay EnsurePurposeDisplay(DisplayKind kind, string? name, string? preferredId = null)
    {
        var clean = (name ?? "").Trim();
        if (clean.Length == 0) clean = kind == DisplayKind.Emergency ? "Emergency" : "Wayfinding";
        var display = !string.IsNullOrWhiteSpace(preferredId) ? FindDisplay(preferredId) : null;
        // A remembered id only counts while that screen still belongs to this purpose. Flipping a
        // board to its own display must not capture a show display it used to point at.
        if (display is not null && display.Kind != kind) display = null;
        display ??= Displays.FirstOrDefault(candidate => candidate.Kind == kind
            && string.Equals(candidate.Name, clean, StringComparison.OrdinalIgnoreCase));
        if (display is not null) return display;
        display = new ScorebugDisplay
        {
            Name = clean,
            Kind = kind,
            Layouts = [new ScorebugLayout { Name = kind == DisplayKind.Emergency ? "EMERGENCY" : "WAYFINDING" }]
        };
        // The display is not made the operator's edit target: an emergency must not pull the studio
        // off the show layout that was being designed when it fired.
        Displays.Add(display);
        Save();
        Changed?.Invoke();
        return display;
    }

    public bool RemoveDisplay(int index)
    {
        if (Displays.Count <= 1 || index < 0 || index >= Displays.Count) return false;
        var removed = Displays[index];
        Displays.RemoveAt(index);
        // Nothing may keep a link (or an audience window) pointing at a display that is gone.
        foreach (var display in Displays)
            foreach (var layout in display.Layouts)
                if (string.Equals(layout.LinkDisplayId, removed.Id, StringComparison.OrdinalIgnoreCase))
                {
                    layout.LinkDisplayId = null;
                    layout.LinkLayoutId = null;
                }
        ActiveDisplayIndex = Math.Clamp(ActiveDisplayIndex, 0, Displays.Count - 1);
        Save();
        Changed?.Invoke();
        return true;
    }

    public void RenameDisplay(int index, string name)
    {
        if (index < 0 || index >= Displays.Count || string.IsNullOrWhiteSpace(name)) return;
        Displays[index].Name = name.Trim();
        Save();
        Changed?.Invoke();
    }

    /// <summary>Chooses which display the studio edits. Never changes what any display is on air with.</summary>
    public void SelectDisplay(int index)
    {
        var next = Math.Clamp(index, 0, Displays.Count - 1);
        if (next == ActiveDisplayIndex) return;
        ActiveDisplayIndex = next;
        Save();
        Changed?.Invoke();
    }

    void Load()
    {
        Warning = null;
        if (!File.Exists(_path))
        {
            Displays = [DefaultDisplay()];
            ActiveDisplayIndex = 0;
            return;
        }
        var text = File.ReadAllText(_path);
        var node = JsonNode.Parse(text);
        if (node is JsonObject root && root["Displays"] is not null)
        {
            var document = root.Deserialize<ScorebugDocument>() ?? new ScorebugDocument();
            Displays = document.Displays ?? [];
            ActiveDisplayIndex = document.ActiveDisplayIndex;
            Transitions = document.Transitions ?? [];
            Animations = document.Animations ?? [];
            VideoTransitions = document.VideoTransitions ?? [];
            VideoAnimations = document.VideoAnimations ?? [];
            LayoutTransitions = document.LayoutTransitions ?? [];
            Brand = document.Brand ?? new BrandKit();
            Storyboard = document.Storyboard ?? new Storyboard();
            Sponsors = document.Sponsors ?? [];
            Brand.Normalize();
            Storyboard.Normalize();
            foreach (var transition in VideoTransitions) transition.Normalize();
            foreach (var animation in VideoAnimations) animation.Normalize();
            foreach (var rule in LayoutTransitions) rule.Normalize();
            foreach (var sponsor in Sponsors) sponsor.Normalize();
            // A v4 file kept one hand-over per display; every layout now carries its own. Each layout
            // inherits the display transition it was last saved with, so an existing game still
            // switches the way the operator set it up.
            if (document.Version < 5 && root["Displays"] is JsonArray storedDisplays)
            {
                for (var i = 0; i < Math.Min(storedDisplays.Count, Displays.Count); i++)
                {
                    if (storedDisplays[i] is not JsonObject stored) continue;
                    var transition = LayoutTransition.Fade;
                    var seconds = 0.5;
                    try
                    {
                        if (stored["Transition"] is JsonValue kind) transition = (LayoutTransition)kind.GetValue<int>();
                        if (stored["TransitionSeconds"] is JsonValue span) seconds = span.GetValue<double>();
                    }
                    catch
                    {
                        // A file written by hand may spell the transition out; the defaults are fine.
                    }
                    foreach (var layout in Displays[i].Layouts)
                    {
                        layout.Transition = transition;
                        layout.TransitionSeconds = seconds;
                    }
                }
            }
        }
        else if (node is JsonObject legacy && legacy["Layouts"] is not null)
        {
            // A v3 file held one flat list of layouts for a single screen. It becomes display 1.
            var document = legacy.Deserialize<ScorebugDocument>() ?? new ScorebugDocument();
            Displays =
            [
                new ScorebugDisplay
                {
                    Name = "Program",
                    Layouts = document.Layouts ?? [],
                    ActiveIndex = document.ActiveIndex,
                    PublishedIndex = document.PublishedIndex
                }
            ];
            ActiveDisplayIndex = 0;
        }
        else
        {
            // An even older file held one layout. It keeps its artwork and becomes layout 1.
            var single = node?.Deserialize<ScorebugLayout>() ?? ScorebugLayout.Default();
            Displays = [new ScorebugDisplay { Name = "Program", Layouts = [single] }];
            ActiveDisplayIndex = 0;
        }
        if (Displays.Count == 0) Displays = [DefaultDisplay()];
    }

    /// <summary>Writes the catalog now, for callers that changed a layout they do not publish
    /// (an offline channel card, for example).</summary>
    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        var document = new ScorebugDocument
        {
            Displays = Displays,
            ActiveDisplayIndex = ActiveDisplayIndex,
            Transitions = Transitions,
            Animations = Animations,
            VideoTransitions = VideoTransitions,
            VideoAnimations = VideoAnimations,
            LayoutTransitions = LayoutTransitions,
            Brand = Brand,
            Storyboard = Storyboard,
            Sponsors = Sponsors
        };
        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(document, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, _path, true);
    }

    /// <summary>Edits one display's channel settings, then saves and notifies every view.</summary>
    public bool UpdateDisplay(string? displayId, Action<ScorebugDisplay> edit)
    {
        var display = FindDisplay(displayId);
        if (display is null) return false;
        edit(display);
        Validate();
        Save();
        Changed?.Invoke();
        return true;
    }

    /// <summary>Turns the full-screen MASTER A/B layer on or off for one layout. A blank id
    /// targets the layout being designed, so the studio can call it without a lookup.</summary>
    public bool SetMasterFullFrame(string? layoutId, bool enabled)
    {
        var layout = string.IsNullOrWhiteSpace(layoutId) ? Layout : FindLayout(layoutId);
        if (layout is null || layout.MasterFullFrame == enabled) return false;
        layout.MasterFullFrame = enabled;
        Validate();
        Save();
        Changed?.Invoke();
        return true;
    }

    /// <summary>Edits the layout being designed, then saves and notifies every view.</summary>
    public void Update(Action<ScorebugLayout> edit)
    {
        edit(Layout); Validate();
        Save(); Changed?.Invoke();
    }

    /// <summary>Edits one layout by id, whichever display owns it. Used by the scene timeline.</summary>
    public bool UpdateLayout(string? layoutId, Action<ScorebugLayout> edit)
    {
        var display = FindDisplayOfLayout(layoutId);
        var layout = display?.Layouts.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, layoutId, StringComparison.OrdinalIgnoreCase));
        if (layout is null) return false;
        edit(layout);
        Validate();
        Save();
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Copies a linked part's artwork onto every copy of it, in every layout of every display.
    /// Called from inside <see cref="Update"/> so one edit is still one save and one repaint.
    /// </summary>
    public void PropagateLink(ScorebugElement source)
    {
        if (string.IsNullOrWhiteSpace(source.LinkId)) return;
        foreach (var display in Displays)
            foreach (var layout in display.Layouts)
                foreach (var target in layout.Elements)
                    if (!ReferenceEquals(target, source)
                        && !string.Equals(target.Id, source.Id, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(target.LinkId, source.LinkId, StringComparison.OrdinalIgnoreCase))
                        CopyArtwork(source, target);
    }

    /// <summary>Every visual property of one element onto another, keeping the target's identity.</summary>
    static void CopyArtwork(ScorebugElement source, ScorebugElement target)
    {
        var id = target.Id;
        var link = target.LinkId;
        var copy = JsonSerializer.Deserialize<ScorebugElement>(JsonSerializer.Serialize(source));
        if (copy is null) return;
        foreach (var property in typeof(ScorebugElement).GetProperties())
        {
            if (!property.CanRead || !property.CanWrite) continue;
            if (property.Name is nameof(ScorebugElement.Id) or nameof(ScorebugElement.LinkId)) continue;
            property.SetValue(target, property.GetValue(copy));
        }
        target.Id = id;
        target.LinkId = link;
    }

    void Validate()
    {
        if (Displays.Count == 0) Displays = [DefaultDisplay()];
        var seenDisplays = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenLayouts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var display in Displays)
        {
            display.Layouts ??= [];
            if (display.Layouts.Count == 0) display.Layouts.Add(new ScorebugLayout { Name = "Layout 1" });
            if (!Enum.IsDefined(display.Kind)) display.Kind = DisplayKind.Show;
            if (string.IsNullOrWhiteSpace(display.Name)) display.Name = "Display";
            if (string.IsNullOrWhiteSpace(display.Id) || !seenDisplays.Add(display.Id)) display.Id = Guid.NewGuid().ToString("N");
            seenDisplays.Add(display.Id);
            display.ActiveIndex = Math.Clamp(display.ActiveIndex, 0, display.Layouts.Count - 1);
            display.PublishedIndex = Math.Clamp(display.PublishedIndex, 0, display.Layouts.Count - 1);
            // Pinned layers survive an edit only while their layout still exists.
            display.PinnedLayoutIds ??= [];
            display.PinnedLayoutIds = display.PinnedLayoutIds
                .Where(id => display.Layouts.Any(layout => string.Equals(layout.Id, id, StringComparison.OrdinalIgnoreCase)))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            display.Automations = AutomationRules.Normalize(display.Automations);
            display.Broadcast ??= new BroadcastProfile();
            display.Broadcast.Normalize();
            foreach (var layout in display.Layouts)
            {
                if (string.IsNullOrWhiteSpace(layout.Id) || !seenLayouts.Add(layout.Id))
                {
                    layout.Id = Guid.NewGuid().ToString("N");
                    seenLayouts.Add(layout.Id);
                }
                layout.Elements ??= [];
                if (layout.Elements.Count > 100) layout.Elements = layout.Elements.Take(100).ToList();
                layout.Width = (int)Math.Clamp(layout.Width, 320, 7680);
                layout.Height = (int)Math.Clamp(layout.Height, 240, 7680);
                if (string.IsNullOrWhiteSpace(layout.Name)) layout.Name = "Untitled layout";
                if (!IsColor(layout.Background)) layout.Background = "#FF091018";
                layout.TransitionSeconds = Math.Clamp(double.IsFinite(layout.TransitionSeconds) ? layout.TransitionSeconds : 0.5, 0, 5);
                if (!Enum.IsDefined(layout.Transition)) layout.Transition = LayoutTransition.Cut;
                layout.TransitionClip?.Normalize();
                layout.TouchdownAnimation?.Normalize();
                layout.FieldGoalAnimation?.Normalize();
                layout.TouchdownVideo = NormalizeScoreVideo(layout.TouchdownVideo);
                layout.FieldGoalVideo = NormalizeScoreVideo(layout.FieldGoalVideo);
                layout.ScoreVideos = NormalizeScoreVideoRules(layout.ScoreVideos);
                layout.ScoreAnimations = (layout.ScoreAnimations ?? [])
                    .Where(rule => rule is not null).Take(64).ToList();
                foreach (var rule in layout.ScoreAnimations) rule.Normalize();
                layout.ScoreAnimations = layout.ScoreAnimations
                    .GroupBy(rule => rule.Amount).Select(group => group.Last())
                    .OrderBy(rule => rule.Amount).ToList();
                layout.DefaultScoreAnimation?.Normalize();
                layout.DefaultScoreAnimationTargetId = (layout.DefaultScoreAnimationTargetId ?? "").Trim();
                layout.DefaultScoreAnimationJumpHeight = Math.Clamp(
                    double.IsFinite(layout.DefaultScoreAnimationJumpHeight) ? layout.DefaultScoreAnimationJumpHeight : 20, 0, 300);
                MotionClip.ApplySpinFlipJumpHeight(layout.DefaultScoreAnimation, layout.DefaultScoreAnimationJumpHeight);
                layout.TransitionVideoChromaKeys = ChromaKeySpec.NormalizeAll(
                    layout.TransitionVideoChromaKeys, layout.TransitionVideoChromaKeyColor,
                    layout.TransitionVideoChromaKeyTolerance);
                layout.TransitionVideoChromaKeyColor = layout.TransitionVideoChromaKeys.Count > 0
                    ? layout.TransitionVideoChromaKeys[0].Color : "";
                layout.TransitionVideoChromaKeyTolerance = layout.TransitionVideoChromaKeys.Count > 0
                    ? layout.TransitionVideoChromaKeys[0].Tolerance : 0.16;
                layout.TransitionVideoCutSeconds = Math.Clamp(
                    double.IsFinite(layout.TransitionVideoCutSeconds) ? layout.TransitionVideoCutSeconds : 0, 0, 30);
                layout.TransitionVideoStartSeconds = Math.Clamp(
                    double.IsFinite(layout.TransitionVideoStartSeconds) ? layout.TransitionVideoStartSeconds : 0, 0, 3600);
                if (!Enum.IsDefined(layout.TransitionVideoAttachment)) layout.TransitionVideoAttachment = VideoAttachmentKind.FullFrame;
                layout.TransitionVideoTargetLayoutId = (layout.TransitionVideoTargetLayoutId ?? "").Trim();
                layout.TransitionVideoTargetElementId = (layout.TransitionVideoTargetElementId ?? "").Trim();
                layout.TransitionVideoTargetTag = (layout.TransitionVideoTargetTag ?? "").Trim();
                if (layout.TransitionVideoAttachment == VideoAttachmentKind.Object && layout.TransitionVideoTargetElementId.Length == 0)
                    layout.TransitionVideoAttachment = VideoAttachmentKind.FullFrame;
                if (layout.TransitionVideoAttachment == VideoAttachmentKind.Tag && layout.TransitionVideoTargetTag.Length == 0)
                    layout.TransitionVideoAttachment = VideoAttachmentKind.FullFrame;
                layout.Handover ??= [];
                layout.Handover = layout.Handover.Where(entry => entry is not null).Take(200).ToList();
                foreach (var entry in layout.Handover) entry.ElementId = (entry.ElementId ?? "").Trim();
                layout.MainState?.Normalize(layout.Elements.Select(element => element.Id).ToList());
                layout.PartOff ??= new LayoutMotion();
                layout.PartOn ??= new LayoutMotion();
                layout.PartOff.Normalize();
                layout.PartOn.Normalize();
                layout.PublishedMotion?.Normalize();
                layout.PublishSerial = Math.Max(0, layout.PublishSerial);
                layout.States ??= [];
                layout.States = layout.States.Where(state => state is not null).Take(24).ToList();
                var elementIds = layout.Elements.Select(element => element.Id).ToList();
                var seenStates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var state in layout.States)
                {
                    state.Normalize(elementIds);
                    if (!seenStates.Add(state.Id)) state.Id = Guid.NewGuid().ToString("N");
                }
                layout.GroupNames ??= [];
                layout.GroupNames = layout.GroupNames
                    .Where(pair => !string.IsNullOrWhiteSpace(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
                    .Take(120)
                    .ToDictionary(pair => pair.Key.Trim(), pair => pair.Value.Trim().Length > 60
                        ? pair.Value.Trim()[..60] : pair.Value.Trim());
                foreach (var item in layout.Elements)
                {
                    item.GroupId = string.IsNullOrWhiteSpace(item.GroupId) ? null : item.GroupId.Trim();
                    item.GroupIds ??= [];
                    item.GroupIds = item.GroupIds
                        .Select(id => (id ?? "").Trim())
                        .Where(id => id.Length > 0)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Take(16)
                        .ToList();
                    item.NestedLayoutId = string.IsNullOrWhiteSpace(item.NestedLayoutId) ? null : item.NestedLayoutId.Trim();
                    if (item.Kind == ScorebugElementKind.Layout && string.Equals(item.NestedLayoutId, layout.Id, StringComparison.OrdinalIgnoreCase))
                        item.NestedLayoutId = null;
                    item.X = Math.Clamp(double.IsFinite(item.X) ? item.X : 0, 0, layout.Width);
                    item.Y = Math.Clamp(double.IsFinite(item.Y) ? item.Y : 0, 0, layout.Height);
                    item.Width = Math.Clamp(double.IsFinite(item.Width) ? item.Width : 100, 24, layout.Width);
                    item.Height = Math.Clamp(double.IsFinite(item.Height) ? item.Height : 50, 24, layout.Height);
                    item.FontSize = Math.Clamp(double.IsFinite(item.FontSize) ? item.FontSize : 24, 8, 480);
                    item.Opacity = Math.Clamp(double.IsFinite(item.Opacity) ? item.Opacity : 1, 0, 1);
                    item.Rotation = Math.Clamp(double.IsFinite(item.Rotation) ? item.Rotation : 0, -360, 360);
                    item.TextScaleX = Math.Clamp(double.IsFinite(item.TextScaleX) && item.TextScaleX > 0 ? item.TextScaleX : 1, 0.05, 8);
                    item.TextScaleY = Math.Clamp(double.IsFinite(item.TextScaleY) && item.TextScaleY > 0 ? item.TextScaleY : 1, 0.05, 8);
                    item.BorderThickness = Math.Clamp(double.IsFinite(item.BorderThickness) ? item.BorderThickness : 0, 0, 40);
                    item.TransitionSeconds = Math.Clamp(double.IsFinite(item.TransitionSeconds) ? item.TransitionSeconds : 0.2, 0, 5);
                    item.TimelineIn = Math.Clamp(double.IsFinite(item.TimelineIn) ? item.TimelineIn : 0, 0, 3600);
                    item.TimelineOut = Math.Clamp(double.IsFinite(item.TimelineOut) ? item.TimelineOut : 0, 0, 3600);
                    if (item.TimelineOut > 0 && item.TimelineOut < item.TimelineIn) item.TimelineOut = item.TimelineIn;
                    // Older layouts saved the generic 0.2-second default onto Jump Flip and Shrink
                    // Wheel before those presets had a readable default. Promote that untouched
                    // default once on load; a deliberately different speed is left alone.
                    if (item.Transition is ScorebugTransition.ShrinkWheel or ScorebugTransition.JumpFlip
                        && item.TransitionSeconds is > 0.001 and <= 0.201)
                        item.TransitionSeconds = ScorebugElement.ReadableSpecialTransitionSeconds;
                    item.TransitionShrink = Math.Clamp(double.IsFinite(item.TransitionShrink) ? item.TransitionShrink : 0.82, 0.2, 1);
                    item.TransitionJumpHeight = Math.Clamp(double.IsFinite(item.TransitionJumpHeight) ? item.TransitionJumpHeight : 40, 0, 300);
                    if (!Enum.IsDefined(item.TransitionJumpDirection)) item.TransitionJumpDirection = ScorebugJumpDirection.LeftToRight;
                    item.IconOpacity = Math.Clamp(double.IsFinite(item.IconOpacity) ? item.IconOpacity : 1, 0, 1);
                    item.IconBorderThickness = Math.Clamp(double.IsFinite(item.IconBorderThickness) ? item.IconBorderThickness : 0, 0, 40);
                    item.IconUsedColor = (item.IconUsedColor ?? "").Trim();
                    item.IconBorderColor = (item.IconBorderColor ?? "").Trim();
                    item.IconBackground = (item.IconBackground ?? "").Trim();
                    if (!IsColor(item.IconUsedColor)) item.IconUsedColor = "#FF9AA5B2";
                    if (!IsColor(item.IconBorderColor)) item.IconBorderColor = "#FFFFFFFF";
                    if (item.IconBackground.Length > 0 && !IsColor(item.IconBackground)) item.IconBackground = "";
                    if (item.TransitionDownSeconds is { } downSeconds)
                    {
                        downSeconds = Math.Clamp(double.IsFinite(downSeconds) ? downSeconds : 0.2, 0, 5);
                        if (item.TransitionDown is ScorebugTransition.ShrinkWheel or ScorebugTransition.JumpFlip
                            && downSeconds is > 0.001 and <= 0.201)
                            downSeconds = ScorebugElement.ReadableSpecialTransitionSeconds;
                        item.TransitionDownSeconds = downSeconds;
                    }
                    item.VideoAspect = Math.Clamp(double.IsFinite(item.VideoAspect) && item.VideoAspect > 0.05 ? item.VideoAspect : 16.0 / 9.0, 0.1, 10);
                    item.VideoCropLeft = Math.Clamp(double.IsFinite(item.VideoCropLeft) ? item.VideoCropLeft : 0, 0, 0.49);
                    item.VideoCropTop = Math.Clamp(double.IsFinite(item.VideoCropTop) ? item.VideoCropTop : 0, 0, 0.49);
                    item.VideoCropRight = Math.Clamp(double.IsFinite(item.VideoCropRight) ? item.VideoCropRight : 0, 0, 0.49);
                    item.VideoCropBottom = Math.Clamp(double.IsFinite(item.VideoCropBottom) ? item.VideoCropBottom : 0, 0, 0.49);
                    item.NestedCropLeft = Math.Clamp(double.IsFinite(item.NestedCropLeft) ? item.NestedCropLeft : 0, 0, 0.49);
                    item.NestedCropTop = Math.Clamp(double.IsFinite(item.NestedCropTop) ? item.NestedCropTop : 0, 0, 0.49);
                    item.NestedCropRight = Math.Clamp(double.IsFinite(item.NestedCropRight) ? item.NestedCropRight : 0, 0, 0.49);
                    item.NestedCropBottom = Math.Clamp(double.IsFinite(item.NestedCropBottom) ? item.NestedCropBottom : 0, 0, 0.49);
                    item.TickerSpeed = Math.Clamp(double.IsFinite(item.TickerSpeed) ? item.TickerSpeed : 80, 10, 600);
                    if (item.Ticker && item.Kind != ScorebugElementKind.Text) item.Ticker = false;
                    // A kind this build does not know, such as one written by a later build, becomes
                    // plain text instead of an element nothing can select or draw.
                    if (!Enum.IsDefined(item.Kind)) item.Kind = ScorebugElementKind.Text;
                    if (item.VideoCropLeft + item.VideoCropRight > 0.9)
                        item.VideoCropRight = Math.Max(0, 0.9 - item.VideoCropLeft);
                    if (item.VideoCropTop + item.VideoCropBottom > 0.9)
                        item.VideoCropBottom = Math.Max(0, 0.9 - item.VideoCropTop);
                    if (item.NestedCropLeft + item.NestedCropRight > 0.9)
                        item.NestedCropRight = Math.Max(0, 0.9 - item.NestedCropLeft);
                    if (item.NestedCropTop + item.NestedCropBottom > 0.9)
                        item.NestedCropBottom = Math.Max(0, 0.9 - item.NestedCropTop);
                    item.ChromaKeys = ChromaKeySpec.NormalizeAll(item.ChromaKeys, item.ChromaKeyColor, item.ChromaKeyTolerance);
                    item.ChromaKeyColor = item.ChromaKeys.Count > 0 ? item.ChromaKeys[0].Color : "";
                    item.ChromaKeyTolerance = item.ChromaKeys.Count > 0 ? item.ChromaKeys[0].Tolerance : 0.16;
                    item.TransitionHoldSeconds = Math.Clamp(
                        double.IsFinite(item.TransitionHoldSeconds) ? item.TransitionHoldSeconds : 0.6, 0, 30);
                    item.GradientAngle = Math.Clamp(double.IsFinite(item.GradientAngle) ? item.GradientAngle : 0, -360, 360);
                    item.TextOpacity = Math.Clamp(double.IsFinite(item.TextOpacity) ? item.TextOpacity : 1, 0, 1);
                    item.BackgroundOpacity = Math.Clamp(double.IsFinite(item.BackgroundOpacity) ? item.BackgroundOpacity : 1, 0, 1);
                    item.BorderOpacity = Math.Clamp(double.IsFinite(item.BorderOpacity) ? item.BorderOpacity : 1, 0, 1);
                    item.TextGradientPaint?.Normalize();
                    item.BackgroundGradientPaint?.Normalize();
                    item.BackgroundTexture?.Normalize();
                    item.TextTexture?.Normalize();
                    item.MotionTransition?.Normalize();
                    item.MotionAnimation?.Normalize();
                    item.TextShadowOffset = Math.Clamp(double.IsFinite(item.TextShadowOffset) ? item.TextShadowOffset : 4, 0, 40);
                    item.TextShadowSoftness = Math.Clamp(double.IsFinite(item.TextShadowSoftness) ? item.TextShadowSoftness : 0, 0, 60);
                    item.TextShadowAngle = Math.Clamp(double.IsFinite(item.TextShadowAngle) ? item.TextShadowAngle : 45, 0, 360);
                    if (!Enum.IsDefined(item.TextAlign)) item.TextAlign = ScorebugTextAlign.Center;
                    item.ClockDecimals = Math.Clamp(item.ClockDecimals, 0, 2);
                    item.IconRotation = Math.Clamp(double.IsFinite(item.IconRotation) ? item.IconRotation : 0, -360, 360);
                    if (string.IsNullOrWhiteSpace(item.TextShadowColor)) item.TextShadowColor = "#CC000000";
                    if (string.IsNullOrWhiteSpace(item.BorderColor)) item.BorderColor = "#FFFFFFFF";
                    // A color saved as an empty string is not a color: repairing it here is what
                    // makes an older element show its plate again instead of a transparent box.
                    if (!IsColor(item.Background)) item.Background = "#CC141D28";
                    if (!IsColor(item.Foreground)) item.Foreground = "#FFFFFFFF";
                    if (!IsColor(item.BackgroundColor2)) item.BackgroundColor2 = "#CC101820";
                    if (string.IsNullOrWhiteSpace(item.BackgroundColor2)) item.BackgroundColor2 = "#CC101820";
                    if (item.PeriodFormat is not ("Full" or "Short" or "BeforeQ" or "Number" or "Ordinal")) item.PeriodFormat = null;
                    if (!Enum.IsDefined(item.GameClockFinalStyle)) item.GameClockFinalStyle = GameClockFinalStyle.Final;
                    // Only the three clock lengths are known; anything else falls back to the full one.
                    if (item.TimecodeFormat is not ("Full" or "Seconds" or "Minutes" or "Twelve" or "TwelveSeconds" or "TwelveMinutes")) item.TimecodeFormat = null;
                    if (string.IsNullOrWhiteSpace(item.FontFamily)) item.FontFamily = "Segoe UI";
                }
            }
        }
        ActiveDisplayIndex = Math.Clamp(ActiveDisplayIndex, 0, Displays.Count - 1);
        // A live layout cannot contain itself. Files can be hand-edited or older copies can create a
        // loop, so break the first back-edge deterministically instead of recursing forever.
        foreach (var display in Displays)
        {
            foreach (var layout in display.Layouts)
            {
                foreach (var item in layout.Elements.Where(element => element.Kind == ScorebugElementKind.Layout))
                {
                    if (item.NestedLayoutId is not { } nestedId) continue;
                    var target = FindLayout(nestedId);
                    if (target is null) continue;
                    if (string.Equals(nestedId, layout.Id, StringComparison.OrdinalIgnoreCase)
                        || WouldCreateLayoutCycle(layout.Id, nestedId))
                        item.NestedLayoutId = null;
                }
            }
        }
        // A link that no longer resolves (a deleted layout, a display that is gone) is dropped rather
        // than left dangling; a layout can only link to another display.
        foreach (var display in Displays)
        {
            foreach (var layout in display.Layouts)
            {
                if (string.IsNullOrWhiteSpace(layout.LinkDisplayId) || string.IsNullOrWhiteSpace(layout.LinkLayoutId))
                {
                    layout.LinkDisplayId = null;
                    layout.LinkLayoutId = null;
                    continue;
                }
                var target = FindDisplay(layout.LinkDisplayId);
                var valid = target is not null
                    && !string.Equals(target.Id, display.Id, StringComparison.OrdinalIgnoreCase)
                    && target.Layouts.Any(candidate => string.Equals(candidate.Id, layout.LinkLayoutId, StringComparison.OrdinalIgnoreCase));
                if (!valid)
                {
                    layout.LinkDisplayId = null;
                    layout.LinkLayoutId = null;
                }
            }
        }
        // Layout-pair hand-overs survive only while both layouts exist, and one rule per pair.
        var knownLayouts = Displays.SelectMany(display => display.Layouts)
            .Select(layout => layout.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        VideoTransitions = (VideoTransitions ?? []).Where(video => video is not null).Take(256).ToList();
        foreach (var video in VideoTransitions) video.Normalize();
        VideoAnimations = (VideoAnimations ?? []).Where(video => video is not null).Take(256).ToList();
        foreach (var video in VideoAnimations) video.Normalize();
        LayoutTransitions = (LayoutTransitions ?? [])
            .Where(rule => rule is not null).Take(128).ToList();
        foreach (var rule in LayoutTransitions) rule.Normalize();
        LayoutTransitions = LayoutTransitions
            .Where(rule => rule.ToLayoutId.Length > 0
                && knownLayouts.Contains(rule.FromLayoutId) && knownLayouts.Contains(rule.ToLayoutId))
            .GroupBy(rule => (rule.FromLayoutId.ToLowerInvariant(), rule.ToLayoutId.ToLowerInvariant()))
            .Select(group => group.Last())
            .ToList();
    }

    /// <summary>Keeps only usable score videos and stores the chroma key as typed.</summary>
    static ScoreVideo? NormalizeScoreVideo(ScoreVideo? video)
    {
        if (video is null) return null;
        video.Normalize();
        return video.IsEmpty ? null : video;
    }

    /// <summary>Keeps one rule per signed score value, ordered so the editor is predictable.</summary>
    static List<ScoreVideoRule> NormalizeScoreVideoRules(IEnumerable<ScoreVideoRule>? rules)
    {
        var byAmount = new SortedDictionary<int, ScoreVideoRule>();
        foreach (var rule in rules ?? [])
        {
            if (rule is null) continue;
            rule.Normalize();
            if (rule.IsEmpty) continue;
            byAmount[rule.Amount] = rule;
        }
        return byAmount.Values.ToList();
    }

    /// <summary>#RGB, #ARGB, #RRGGBB or #AARRGGBB, so a bad entry can never blank the canvas.</summary>
    static bool IsColor(string? value)
    {
        var text = (value ?? "").Trim();
        if (text.Length < 4 || text[0] != '#') return false;
        return text[1..].Length is 3 or 4 or 6 or 8 && text[1..].All(Uri.IsHexDigit);
    }

    /// <summary>
    /// Re-sizes the layout being designed. With <paramref name="scaleItems"/> on (the default) every
    /// element scales with the canvas, so a 720p design survives a move to 4K. With it off the canvas
    /// changes, every element keeps its size and font, and each element shifts by half the canvas
    /// size change so it stays at the same place relative to the canvas center.
    /// </summary>
    public void Resize(int width, int height, bool scaleItems = true)
    {
        width = (int)Math.Clamp(width, 320, 7680);
        height = (int)Math.Clamp(height, 240, 7680);
        if (width == Layout.Width && height == Layout.Height) return;
        var oldWidth = Layout.Width;
        var oldHeight = Layout.Height;
        var scaleX = (double)width / oldWidth;
        var scaleY = (double)height / oldHeight;
        var scale = Math.Min(scaleX, scaleY);
        var offsetX = (width - oldWidth) / 2.0;
        var offsetY = (height - oldHeight) / 2.0;
        Update(layout =>
        {
            if (scaleItems)
            {
                foreach (var item in layout.Elements)
                {
                    item.X *= scaleX;
                    item.Y *= scaleY;
                    item.Width *= scaleX;
                    item.Height *= scaleY;
                    item.FontSize *= scale;
                }
            }
            else
            {
                foreach (var item in layout.Elements)
                {
                    item.X += offsetX;
                    item.Y += offsetY;
                }
            }
            layout.Width = width;
            layout.Height = height;
        });
    }

    // ---------- layouts ----------

    /// <summary>
    /// Stage 8 rehearsal. While it is on, every publish runs its normal checks and then stops: the
    /// display keeps whatever is already on air and the attempt is listed on the rehearsal page.
    /// It belongs to the console, not to the show file, so it is never saved with a game.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public RehearsalSession? Rehearsal { get; set; }

    /// <summary>The file this design is saved to, so a backup copies the real show graphic.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string FilePath => _path;

    /// <summary>
    /// Set when rehearsal held the last publish, so a caller that publishes as part of something
    /// else — a storyboard scene, a cue — can tell it did not reach the output.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool LastPublishHeld { get; private set; }

    /// <summary>Selects the layout being designed. Never touches what is on air until PublishLayout.</summary>
    public void SelectLayout(int index, bool publish = false)
    {
        var display = ActiveDisplay;
        var next = Math.Clamp(index, 0, display.Layouts.Count - 1);
        if (next == display.ActiveIndex && !publish) return;
        display.ActiveIndex = next;
        if (publish)
        {
            display.PublishedIndex = next;
            display.PublishedAtUtc = DateTime.UtcNow;
        }
        Save(); Changed?.Invoke();
    }

    /// <summary>Sends the previewed layout to the audience output.</summary>
    public void PublishLayout() => PublishLayout(ActiveDisplay.Id, ActiveDisplay.ActiveIndex);

    /// <summary>
    /// Puts one display's chosen layout on air. Each display publishes on its own, so a lower-third
    /// display never has to show the same layout as the main scorebug.
    /// </summary>
    /// <summary>
    /// Rehearsal runs every publish and withholds it. Every path that would put a layout on air
    /// asks this one question, so a storyboard scene or a macro cannot slip past the switch.
    /// </summary>
    bool HoldsInRehearsal(ScorebugDisplay display, int index)
    {
        if (Rehearsal is not { Enabled: true } rehearsal) { LastPublishHeld = false; return false; }
        var held = display.Layouts.ElementAtOrDefault(index);
        rehearsal.Hold($"{display.Name} · {held?.Name ?? "layout"}");
        LastPublishHeld = true;
        Changed?.Invoke();
        return true;
    }

    public void PublishLayout(string? displayId, int layoutIndex)
    {
        var display = FindDisplay(displayId) ?? ActiveDisplay;
        var next = Math.Clamp(layoutIndex, 0, display.Layouts.Count - 1);
        // Rehearsal runs the publish and withholds it: nothing reaches an audience output, and the
        // operator can read back exactly which layouts the run would have taken.
        if (HoldsInRehearsal(display, next)) return;
        // Taking the layout that is already on air is a real take: it stamps a new publish serial so
        // the feeds replay its hand-over instead of the button appearing to do nothing.
        var taking = display.Layouts.ElementAtOrDefault(next);
        var from = display.Layouts.ElementAtOrDefault(display.PublishedIndex);
        if (display.PublishedIndex == next)
        {
            if (taking is null) return;
            // Taking the same layout again can still have its own A → A hand-over in the manager.
            var repeat = FindLayoutTransition(taking.Id, taking.Id);
            if (repeat is not null) ApplyLayoutPair(taking, repeat);
            else
            {
                taking.PublishedMotion = new LayoutMotion
                {
                    Transition = taking.Transition,
                    Seconds = taking.TransitionSeconds,
                    Clip = taking.TransitionClip?.Snapshot(),
                    VideoPath = taking.TransitionVideoPath,
                    VideoStartSeconds = taking.TransitionVideoStartSeconds,
                    VideoCutSeconds = taking.TransitionVideoCutSeconds,
                    VideoChromaKeys = taking.TransitionVideoChromaKeys.Select(key => key.Copy()).ToList(),
                    VideoChromaKeyColor = taking.TransitionVideoChromaKeyColor,
                    VideoChromaKeyTolerance = taking.TransitionVideoChromaKeyTolerance,
                    VideoAttachment = taking.TransitionVideoAttachment,
                    VideoTargetLayoutId = taking.TransitionVideoTargetLayoutId,
                    VideoTargetElementId = taking.TransitionVideoTargetElementId,
                    VideoTargetTag = taking.TransitionVideoTargetTag
                };
                taking.PublishedMotion.Normalize();
                taking.PublishSerial++;
            }
            display.PublishedAtUtc = DateTime.UtcNow;
            Save(); Changed?.Invoke();
            return;
        }
        display.PublishedIndex = next;
        display.PublishedAtUtc = DateTime.UtcNow;
        // A first take carries the layout's own hand-over, not a leftover state motion.
        if (taking is not null)
        {
            taking.PublishedMotion = null;
            // A transition saved for this pair (from → to) in the Transition Manager wins over
            // the arriving layout's own hand-over.
            var pair = FindLayoutTransition(from?.Id, taking.Id);
            if (pair is not null) ApplyLayoutPair(taking, pair);
        }
        Save(); Changed?.Invoke();
        // Every layout that actually reaches an audience is one event on the show spine, whichever
        // path put it there: the operator, a macro, a rule or a remote page.
        var published = display.Layouts.ElementAtOrDefault(next);
        ShowBus.Shared.Publish(ShowEventKind.Layout, "Layout",
            $"{display.Name} · {(published?.Name ?? "layout")}");
    }

    public int AddLayout(string? name = null, bool copyActive = false)
    {
        var display = ActiveDisplay;
        var layout = copyActive ? Layout.Copy(name) : new ScorebugLayout { Name = string.IsNullOrWhiteSpace(name) ? $"Layout {display.Layouts.Count + 1}" : name.Trim() };
        if (string.IsNullOrWhiteSpace(layout.Name)) layout.Name = $"Layout {display.Layouts.Count + 1}";
        display.Layouts.Add(layout);
        display.ActiveIndex = display.Layouts.Count - 1;
        Save(); Changed?.Invoke();
        return display.ActiveIndex;
    }

    public bool RemoveLayout(int index)
    {
        var display = ActiveDisplay;
        if (display.Layouts.Count <= 1 || index < 0 || index >= display.Layouts.Count) return false;
        var removed = display.Layouts[index];
        display.Layouts.RemoveAt(index);
        display.PinnedLayoutIds ??= [];
        display.PinnedLayoutIds.RemoveAll(id => string.Equals(id, removed.Id, StringComparison.OrdinalIgnoreCase));
        if (display.ActiveIndex >= display.Layouts.Count) display.ActiveIndex = display.Layouts.Count - 1;
        if (display.PublishedIndex >= display.Layouts.Count) display.PublishedIndex = display.Layouts.Count - 1;
        if (display.ActiveIndex > index) display.ActiveIndex--;
        if (display.PublishedIndex > index) display.PublishedIndex--;
        // A link that pointed at the deleted layout is broken, not silently aimed somewhere else.
        foreach (var other in Displays)
            foreach (var layout in other.Layouts)
                if (string.Equals(layout.LinkLayoutId, removed.Id, StringComparison.OrdinalIgnoreCase))
                {
                    layout.LinkDisplayId = null;
                    layout.LinkLayoutId = null;
                }
        // A pair hand-over that named the removed layout is dead, not aimed somewhere else.
        LayoutTransitions.RemoveAll(rule =>
            string.Equals(rule.FromLayoutId, removed.Id, StringComparison.OrdinalIgnoreCase)
            || string.Equals(rule.ToLayoutId, removed.Id, StringComparison.OrdinalIgnoreCase));
        Save(); Changed?.Invoke();
        return true;
    }

    public void RenameLayout(int index, string name)
    {
        var layouts = ActiveDisplay.Layouts;
        if (index < 0 || index >= layouts.Count || string.IsNullOrWhiteSpace(name)) return;
        layouts[index].Name = name.Trim();
        Save(); Changed?.Invoke();
    }

    /// <summary>Reorders the layouts shown to the operator, for a custom switcher order.</summary>
    public bool MoveLayout(int index, int targetIndex, string? displayId = null)
    {
        var display = string.IsNullOrWhiteSpace(displayId) ? ActiveDisplay : FindDisplay(displayId) ?? ActiveDisplay;
        var layouts = display.Layouts;
        if (index < 0 || index >= layouts.Count || targetIndex < 0 || targetIndex >= layouts.Count || index == targetIndex)
            return false;
        var layout = layouts[index];
        layouts.RemoveAt(index);
        layouts.Insert(targetIndex, layout);
        if (display.ActiveIndex == index) display.ActiveIndex = targetIndex;
        else if (index < display.ActiveIndex && targetIndex >= display.ActiveIndex) display.ActiveIndex--;
        else if (index > display.ActiveIndex && targetIndex <= display.ActiveIndex) display.ActiveIndex++;
        if (display.PublishedIndex == index) display.PublishedIndex = targetIndex;
        else if (index < display.PublishedIndex && targetIndex >= display.PublishedIndex) display.PublishedIndex--;
        else if (index > display.PublishedIndex && targetIndex <= display.PublishedIndex) display.PublishedIndex++;
        Save(); Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Moves a layout to another display, artwork and identity included. The display being edited
    /// becomes the target, so the layout stays on screen where the operator just sent it.
    /// </summary>
    public bool MoveLayoutToDisplay(int index, string targetDisplayId)
    {
        var source = ActiveDisplay;
        var target = FindDisplay(targetDisplayId);
        if (target is null || string.Equals(target.Id, source.Id, StringComparison.OrdinalIgnoreCase)) return false;
        // Every display keeps one layout; the source cannot be left empty.
        if (source.Layouts.Count <= 1 || index < 0 || index >= source.Layouts.Count) return false;
        var layout = source.Layouts[index];
        source.Layouts.RemoveAt(index);
        target.Layouts.Add(layout);
        if (source.ActiveIndex >= source.Layouts.Count) source.ActiveIndex = source.Layouts.Count - 1;
        if (source.PublishedIndex >= source.Layouts.Count) source.PublishedIndex = source.Layouts.Count - 1;
        if (source.ActiveIndex > index) source.ActiveIndex--;
        if (source.PublishedIndex > index) source.PublishedIndex--;
        target.ActiveIndex = target.Layouts.Count - 1;
        ActiveDisplayIndex = Displays.FindIndex(display => string.Equals(display.Id, target.Id, StringComparison.OrdinalIgnoreCase));
        Validate();
        Save();
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Copies a layout onto another display. The copy is independent: new layout and element ids,
    /// so editing it there never touches the original.
    /// </summary>
    public int CopyLayoutToDisplay(int index, string targetDisplayId)
    {
        var source = ActiveDisplay;
        var target = FindDisplay(targetDisplayId);
        if (target is null || string.Equals(target.Id, source.Id, StringComparison.OrdinalIgnoreCase)) return -1;
        if (index < 0 || index >= source.Layouts.Count) return -1;
        target.Layouts.Add(source.Layouts[index].Copy());
        target.ActiveIndex = target.Layouts.Count - 1;
        Validate();
        Save();
        Changed?.Invoke();
        return target.Layouts.Count - 1;
    }

    /// <summary>Points this layout at a layout on another display, or clears the link.</summary>
    public void SetLink(string? displayId, int layoutIndex, string? linkDisplayId, string? linkLayoutId)
    {
        var display = FindDisplay(displayId) ?? ActiveDisplay;
        if (layoutIndex < 0 || layoutIndex >= display.Layouts.Count) return;
        var layout = display.Layouts[layoutIndex];
        layout.LinkDisplayId = string.IsNullOrWhiteSpace(linkDisplayId) ? null : linkDisplayId;
        layout.LinkLayoutId = string.IsNullOrWhiteSpace(linkLayoutId) ? null : linkLayoutId;
        Validate();
        Save(); Changed?.Invoke();
    }

    /// <summary>Sets how one layout crosses in on air. The hand-over travels with the layout.</summary>
    public void SetLayoutTransition(int displayIndex, int layoutIndex, LayoutTransition transition, double seconds)
    {
        if (displayIndex < 0 || displayIndex >= Displays.Count) return;
        var display = Displays[displayIndex];
        if (layoutIndex < 0 || layoutIndex >= display.Layouts.Count) return;
        var layout = display.Layouts[layoutIndex];
        var clamped = Math.Clamp(double.IsFinite(seconds) ? seconds : 0, 0, 5);
        if (layout.Transition == transition && Math.Abs(layout.TransitionSeconds - clamped) < 0.0001) return;
        layout.Transition = transition;
        layout.TransitionSeconds = clamped;
        // The Main state snapshot follows the designed hand-over so taking Main never restores an
        // older transition after a non-Main state temporarily showed its own.
        if (layout.MainState is { } main)
        {
            main.Transition = transition;
            main.Seconds = clamped;
        }
        Save();
        Changed?.Invoke();
    }

    /// <summary>Sets the hand-over of the layout being designed.</summary>
    /// <summary>
    /// Chooses one of the built-in hand-overs, replacing any clip the transition maker put on this
    /// layout — the two are alternative answers to the same question, so picking one clears the other.
    /// </summary>
    public void SetTransitionPreset(LayoutTransition transition, double seconds) =>
        Update(layout =>
        {
            layout.Transition = transition;
            layout.TransitionSeconds = Math.Clamp(seconds, 0, 5);
            layout.TransitionClip = null;
            if (layout.MainState is { } main)
            {
                main.Transition = transition;
                main.Seconds = layout.TransitionSeconds;
                main.TransitionClip = null;
            }
            layout.Elements ??= [];
        });

    public void SetTransition(LayoutTransition transition, double seconds) =>
        SetLayoutTransition(ActiveDisplayIndex, ActiveDisplay.ActiveIndex, transition, seconds);

    /// <summary>A deep copy of one display, for writing an .spd file without touching the game.</summary>
    public ScorebugDisplay? SnapshotDisplay(int index) => index < 0 || index >= Displays.Count
        ? null
        : JsonSerializer.Deserialize<ScorebugDisplay>(JsonSerializer.Serialize(Displays[index]));

    /// <summary>A deep copy of one layout, for writing an .spl file.</summary>
    public ScorebugLayout? SnapshotLayout(int index)
    {
        var layouts = ActiveDisplay.Layouts;
        return index < 0 || index >= layouts.Count
            ? null
            : JsonSerializer.Deserialize<ScorebugLayout>(JsonSerializer.Serialize(layouts[index]));
    }

    /// <summary>
    /// Adds an imported layout to the display being edited. Its ids are fresh, so importing the same
    /// file twice leaves two independent layouts rather than two views of one.
    /// </summary>
    public int ImportLayout(ScorebugLayout source, string? name = null)
    {
        var layout = source.Copy(name ?? source.Name);
        if (string.IsNullOrWhiteSpace(layout.Name)) layout.Name = $"Layout {ActiveDisplay.Layouts.Count + 1}";
        // A single .spl file deliberately carries one layout, not the layouts a live feed points at,
        // so those references cannot be trusted in this game. The operator can pick a source again.
        foreach (var element in layout.Elements.Where(element => element.Kind == ScorebugElementKind.Layout))
            element.NestedLayoutId = null;
        ActiveDisplay.Layouts.Add(layout);
        ActiveDisplay.ActiveIndex = ActiveDisplay.Layouts.Count - 1;
        Validate();
        Save();
        Changed?.Invoke();
        return ActiveDisplay.ActiveIndex;
    }

    /// <summary>
    /// Adds a whole imported display — its layouts, their order and what is on air — and selects it.
    /// Layouts and elements get fresh ids, and links out of the file are dropped because the display
    /// they pointed at is not part of it.
    /// </summary>
    public int ImportDisplay(ScorebugDisplay source, string? name = null)
    {
        var copy = ScorebugFiles.FreshDisplay(source, name);
        Displays.Add(copy);
        ActiveDisplayIndex = Displays.Count - 1;
        Validate();
        Save();
        Changed?.Invoke();
        return ActiveDisplayIndex;
    }

    /// <summary>
    /// Starts over with a single display and the factory layout. A new game is a blank slate: no
    /// layouts or displays from the previous game, and the same design every fresh install opens with.
    /// </summary>
    public void ResetToDefault(string? presetId = null)
    {
        // A new game starts in the show's identity, not the factory grey-green: a gallery template
        // must publish with the brand kit that was already saved.
        var layout = ContentTemplateCatalog.Build(presetId ?? ScorebugPresets.Classic, Brand);
        Displays = [new ScorebugDisplay { Name = "Program", Layouts = [layout] }];
        ActiveDisplayIndex = 0;
        Save(); Changed?.Invoke();
    }

    /// <summary>
    /// A detached copy of every display, its layouts and what each one has on air, for writing into
    /// a saved game without handing the file a live object.
    /// </summary>
    public ScorebugDocument ExportDocument()
    {
        var json = JsonSerializer.Serialize(new ScorebugDocument
        {
            Displays = Displays,
            ActiveDisplayIndex = ActiveDisplayIndex,
            Transitions = Transitions,
            Animations = Animations,
            VideoTransitions = VideoTransitions,
            VideoAnimations = VideoAnimations,
            LayoutTransitions = LayoutTransitions,
            Brand = Brand,
            Storyboard = Storyboard,
            Sponsors = Sponsors
        });
        return JsonSerializer.Deserialize<ScorebugDocument>(json) ?? new ScorebugDocument();
    }

    /// <summary>
    /// Replaces the whole design with the one a saved game carries. A file with no displays is
    /// ignored, so a damaged save leaves the current scorebug on screen instead of blanking it.
    /// </summary>
    public void ApplyDocument(ScorebugDocument? document)
    {
        if (document?.Displays is not { Count: > 0 }) return;
        var json = JsonSerializer.Serialize(document);
        var copy = JsonSerializer.Deserialize<ScorebugDocument>(json);
        if (copy?.Displays is not { Count: > 0 }) return;
        Displays = copy.Displays;
        ActiveDisplayIndex = copy.ActiveDisplayIndex;
        Transitions = copy.Transitions ?? [];
        Animations = copy.Animations ?? [];
        VideoTransitions = copy.VideoTransitions ?? [];
        VideoAnimations = copy.VideoAnimations ?? [];
        LayoutTransitions = copy.LayoutTransitions ?? [];
        Brand = copy.Brand ?? new BrandKit();
        Storyboard = copy.Storyboard ?? new Storyboard();
        Sponsors = copy.Sponsors ?? [];
        Brand.Normalize();
        Storyboard.Normalize();
        foreach (var sponsor in Sponsors) sponsor.Normalize();
        Validate();
        Save();
        Changed?.Invoke();
    }

    // ---------- content: brand, templates, storyboard, sponsors ----------

    /// <summary>Fills every tagged placeholder with the sponsor asset that carries the same tag.</summary>
    public int ApplySponsors(ScorebugLayout layout)
    {
        var painted = 0;
        foreach (var element in layout.Elements)
        {
            if (string.IsNullOrWhiteSpace(element.SponsorTag)) continue;
            var sponsor = Sponsors.FirstOrDefault(slot =>
                string.Equals(slot.Tag, element.SponsorTag, StringComparison.OrdinalIgnoreCase));
            if (sponsor is null || string.IsNullOrWhiteSpace(sponsor.AssetPath) || !File.Exists(sponsor.AssetPath)) continue;
            element.ImagePath = sponsor.AssetPath;
            if (element.Kind != ScorebugElementKind.Image) element.Kind = ScorebugElementKind.Image;
            painted++;
        }
        return painted;
    }

    /// <summary>Stores the show's identity without repainting existing artwork; ApplyBrandToAll does that.</summary>
    public void SaveBrand(BrandKit brand)
    {
        Brand = (brand ?? new BrandKit()).Copy();
        Brand.Normalize();
        Save();
        Changed?.Invoke();
    }

    /// <summary>Repaints every layout element that declares a brand role, and every brand-background canvas.</summary>
    public int ApplyBrandToAll()
    {
        var painted = 0;
        foreach (var display in Displays)
            foreach (var layout in display.Layouts)
            {
                if (layout.UseBrandBackground || layout.Elements.Any(element => element.BrandRole != BrandRole.None)) painted++;
                Brand.ApplyTo(layout);
            }
        Save();
        Changed?.Invoke();
        return painted;
    }

    /// <summary>
    /// Publishes the layout a storyboard scene points at, using the scene's transition and hold
    /// timing. The scene edits the same layout document the rest of the show does. When the layout
    /// is linked to a layout on another display (see <see cref="LinkTarget"/>), that linked layout
    /// is published with the same take and the same transition too, so one TAKE changes the linked
    /// pair together. Link chains are safe: each display/layout is visited once.
    /// </summary>
    public bool PublishStoryboardScene(StoryboardScene scene) => PublishStoryboardScene(scene, followLinks: true);

    /// <summary>
    /// Publishes a storyboard scene. Pass <paramref name="followLinks"/> false to publish only the
    /// scene's own layout and leave any linked display untouched.
    /// </summary>
    public bool PublishStoryboardScene(StoryboardScene scene, bool followLinks)
    {
        if (scene is null || string.IsNullOrWhiteSpace(scene.LayoutId)) return false;
        var display = FindDisplayOfLayout(scene.LayoutId);
        if (display is null) return false;
        var index = display.Layouts.FindIndex(layout => string.Equals(layout.Id, scene.LayoutId, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return false;
        // Resolve this take and every linked layout before publishing, so a rehearsal hold or a
        // link loop never leaves half a pair on air.
        var steps = new List<(ScorebugDisplay Display, int Index, StoryboardScene Scene, bool Pair)>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var currentDisplay = display;
        var currentIndex = index;
        var currentScene = scene;
        var primary = true;
        while (currentIndex >= 0 && currentIndex < currentDisplay.Layouts.Count)
        {
            var currentLayout = currentDisplay.Layouts[currentIndex];
            if (!visited.Add($"{currentDisplay.Id}|{currentLayout.Id}")) break;
            steps.Add((currentDisplay, currentIndex, currentScene, primary));
            if (!followLinks) break;
            var link = LinkTarget(currentDisplay.Id, currentIndex);
            if (link is null) break;
            var target = FindDisplay(link.DisplayId);
            if (target is null || link.LayoutIndex < 0 || link.LayoutIndex >= target.Layouts.Count) break;
            var linkedScene = scene.Copy();
            linkedScene.LayoutId = target.Layouts[link.LayoutIndex].Id;
            currentDisplay = target;
            currentIndex = link.LayoutIndex;
            currentScene = linkedScene;
            primary = false;
        }
        if (steps.Count == 0) return false;
        foreach (var step in steps)
            if (HoldsInRehearsal(step.Display, step.Index)) return false;
        foreach (var step in steps)
            ApplyStoryboardStep(step.Display, step.Index, step.Scene, step.Pair);
        Save();
        Changed?.Invoke();
        return true;
    }

    /// <summary>Writes one storyboard take onto a display's layout without saving yet.</summary>
    void ApplyStoryboardStep(ScorebugDisplay display, int index, StoryboardScene scene, bool applyPair)
    {
        var layout = display.Layouts[index];
        var fromId = display.Layouts.ElementAtOrDefault(display.PublishedIndex)?.Id;
        // A scene may carry a hand-over built in the Transition Builder; it replaces the preset for
        // this take, so a custom wipe survives the storyboard, the Live Switch and a macro alike.
        var clip = scene.TransitionClip is { Kind: MotionKind.Transition } custom && !custom.IsEmpty
            ? custom.Snapshot()
            : null;
        if (clip is not null) clip.Normalize();
        // A saved A → B pair in the Transition Manager owns the take unless the scene itself
        // carries a custom clip or a video hand-over. A linked layout uses the scene's own
        // transition, so both screens arrive on the same hand-over.
        var pair = applyPair && clip is null && scene.TransitionVideo is null
            ? FindLayoutTransition(fromId, layout.Id)
            : null;
        var transition = pair is not null ? pair.Transition : scene.Transition;
        var pairVideo = pair is not null && !string.IsNullOrWhiteSpace(pair.VideoPath) && File.Exists(pair.VideoPath);
        if (pair is { } matched && !pairVideo
            && matched.Clip is { Kind: MotionKind.Transition } pairClip && !pairClip.IsEmpty)
        {
            clip = pairClip.Snapshot();
            clip.Normalize();
        }
        // The scene's hand-over belongs to this take. It is recorded on PublishedMotion, never on
        // the layout's design fields, so the next take still uses the layout's own transition and
        // video instead of inheriting the storyboard's choice.
        var motion = new LayoutMotion
        {
            Transition = transition,
            Seconds = clip is not null ? clip.TotalSeconds
                : pair is not null ? Math.Clamp(pair.Seconds, 0, 5)
                : scene.TransitionSeconds,
            Clip = clip
        };
        if (scene.TransitionVideo is { } video)
        {
            video.Normalize();
            motion.VideoPath = video.Path;
            motion.VideoStartSeconds = video.MarkInSeconds;
            motion.VideoCutSeconds = video.CutSeconds;
            motion.VideoChromaKeys = video.ChromaKeys.Select(key => key.Copy()).ToList();
            motion.VideoChromaKeyColor = video.ChromaKeyColor;
            motion.VideoChromaKeyTolerance = video.ChromaKeyTolerance;
            motion.VideoAttachment = video.Attachment;
            motion.VideoTargetLayoutId = video.TargetLayoutId;
            motion.VideoTargetElementId = video.TargetElementId;
            motion.VideoTargetTag = video.Tag;
        }
        else if (pairVideo && pair is { } matchedVideo)
        {
            motion.VideoPath = matchedVideo.VideoPath;
            motion.VideoStartSeconds = matchedVideo.VideoStartSeconds;
            motion.VideoCutSeconds = matchedVideo.VideoCutSeconds;
            motion.VideoChromaKeys = matchedVideo.VideoChromaKeys.Select(key => key.Copy()).ToList();
            motion.VideoChromaKeyColor = matchedVideo.VideoChromaKeyColor;
            motion.VideoChromaKeyTolerance = matchedVideo.VideoChromaKeyTolerance;
            motion.VideoAttachment = matchedVideo.VideoAttachment;
            motion.VideoTargetLayoutId = matchedVideo.VideoTargetLayoutId;
            motion.VideoTargetElementId = matchedVideo.VideoTargetElementId;
            motion.VideoTargetTag = matchedVideo.VideoTargetTag;
        }
        motion.Normalize();
        // The take's hand-over is recorded with the serial, so every feed animates the take even
        // when the operator takes the same layout again.
        layout.PublishedMotion = motion;
        layout.PublishSerial++;
        display.PublishedIndex = index;
        display.PublishedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Seconds since a display's current layout went on air, for its per-layer timeline.</summary>
    public double PublishedElapsedSeconds(string? displayId)
    {
        var display = FindDisplay(displayId) ?? ActiveDisplay;
        return Math.Max(0, (DateTime.UtcNow - display.PublishedAtUtc).TotalSeconds);
    }

    public void SaveStoryboard(Storyboard storyboard)
    {
        Storyboard = (storyboard ?? new Storyboard()).Copy();
        Storyboard.Normalize();
        Save();
        Changed?.Invoke();
    }

    /// <summary>
    /// Edits the live storyboard in place. The Content Studio keeps a scene open while the operator
    /// types, so replacing the storyboard with a copy on every keystroke would leave its fields
    /// writing into an orphaned scene.
    /// </summary>
    public void UpdateStoryboard(Action<Storyboard> edit)
    {
        edit(Storyboard);
        Storyboard.Normalize();
        Save();
        Changed?.Invoke();
    }

    public void SaveSponsors(IEnumerable<SponsorSlot> sponsors)
    {
        Sponsors = sponsors.Select(sponsor => sponsor.Copy()).ToList();
        foreach (var sponsor in Sponsors) sponsor.Normalize();
        Save();
        Changed?.Invoke();
    }

    public IReadOnlySet<string> AllLayoutIds() => Displays
        .SelectMany(display => display.Layouts)
        .Select(layout => layout.Id)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Adds one gallery template to a display as a real, editable layout, branded with the show kit.
    /// This is the single path behind "new from template", so the old preset menu has nothing to do.
    /// </summary>
    public int AddTemplate(string templateId, string? displayId = null, bool publish = false)
    {
        var display = FindDisplay(displayId) ?? ActiveDisplay;
        var layout = ContentTemplateCatalog.Build(templateId, Brand);
        var sameName = display.Layouts.Count(candidate => string.Equals(candidate.Name, layout.Name, StringComparison.OrdinalIgnoreCase));
        if (sameName > 0) layout.Name = $"{layout.Name} {sameName + 1}";
        ApplySponsors(layout);
        display.Layouts.Add(layout);
        display.ActiveIndex = display.Layouts.Count - 1;
        if (publish) display.PublishedIndex = display.ActiveIndex;
        ActiveDisplayIndex = Displays.IndexOf(display);
        Validate();
        Save();
        Changed?.Invoke();
        return display.ActiveIndex;
    }

    // ---------- transitions and animations ----------

    /// <summary>Adds a transition to the show's library, or replaces the stored one with the same id.</summary>
    public MotionClip SaveTransition(MotionClip clip)
    {
        clip.Normalize();
        var stored = clip.Snapshot();
        var index = Transitions.FindIndex(candidate => string.Equals(candidate.Id, clip.Id, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) Transitions[index] = stored; else Transitions.Add(stored);
        Save(); Changed?.Invoke();
        return stored;
    }

    public void RemoveTransition(string id)
    {
        if (Transitions.RemoveAll(clip => string.Equals(clip.Id, id, StringComparison.OrdinalIgnoreCase)) == 0) return;
        Save(); Changed?.Invoke();
    }

    /// <summary>Adds an animation to the show's library, or replaces the stored one with the same id.</summary>
    public MotionClip SaveAnimation(MotionClip clip)
    {
        clip.Normalize();
        var stored = clip.Snapshot();
        var index = Animations.FindIndex(candidate => string.Equals(candidate.Id, clip.Id, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) Animations[index] = stored; else Animations.Add(stored);
        Save(); Changed?.Invoke();
        return stored;
    }

    public void RemoveAnimation(string id)
    {
        if (Animations.RemoveAll(clip => string.Equals(clip.Id, id, StringComparison.OrdinalIgnoreCase)) == 0) return;
        Save(); Changed?.Invoke();
    }

    /// <summary>
    /// Stores a video hand-over, replacing the entry with the same id. The file travels to every
    /// connected node inside the content package.
    /// </summary>
    public VideoTransition SaveVideoTransition(VideoTransition transition)
    {
        transition.Normalize();
        var stored = transition.Copy();
        var index = VideoTransitions.FindIndex(candidate =>
            string.Equals(candidate.Id, transition.Id, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) VideoTransitions[index] = stored; else VideoTransitions.Add(stored);
        Save();
        Changed?.Invoke();
        return stored;
    }

    public void RemoveVideoTransition(string id)
    {
        if (VideoTransitions.RemoveAll(candidate =>
                string.Equals(candidate.Id, id, StringComparison.OrdinalIgnoreCase)) == 0)
            return;
        Save();
        Changed?.Invoke();
    }

    public VideoTransition? FindVideoTransition(string? id) => string.IsNullOrWhiteSpace(id)
        ? null
        : VideoTransitions.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Stores a video animation, replacing the one with the same id.</summary>
    public VideoTransition SaveVideoAnimation(VideoTransition animation)
    {
        animation.Normalize();
        var stored = animation.Copy();
        var index = VideoAnimations.FindIndex(candidate =>
            string.Equals(candidate.Id, animation.Id, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) VideoAnimations[index] = stored; else VideoAnimations.Add(stored);
        Save();
        Changed?.Invoke();
        return stored;
    }

    public void RemoveVideoAnimation(string id)
    {
        if (VideoAnimations.RemoveAll(candidate =>
                string.Equals(candidate.Id, id, StringComparison.OrdinalIgnoreCase)) == 0)
            return;
        Save();
        Changed?.Invoke();
    }

    public VideoTransition? FindVideoAnimation(string? id) => string.IsNullOrWhiteSpace(id)
        ? null
        : VideoAnimations.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>The saved hand-over for one layout pair (from → to), or null when the pair has none.</summary>
    public LayoutTransitionRule? FindLayoutTransition(string? fromLayoutId, string? toLayoutId)
    {
        var from = (fromLayoutId ?? "").Trim();
        var to = (toLayoutId ?? "").Trim();
        if (from.Length == 0 || to.Length == 0) return null;
        return LayoutTransitions?.FirstOrDefault(rule =>
            string.Equals(rule.FromLayoutId, from, StringComparison.OrdinalIgnoreCase)
            && string.Equals(rule.ToLayoutId, to, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Stores the hand-over for one layout pair, replacing any rule for the same pair.</summary>
    public LayoutTransitionRule SaveLayoutTransition(LayoutTransitionRule rule)
    {
        rule.Normalize();
        if (rule.ToLayoutId.Length == 0) return rule.Copy();
        var stored = rule.Copy();
        var index = LayoutTransitions.FindIndex(candidate =>
            string.Equals(candidate.FromLayoutId, rule.FromLayoutId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(candidate.ToLayoutId, rule.ToLayoutId, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) LayoutTransitions[index] = stored; else LayoutTransitions.Add(stored);
        Save();
        Changed?.Invoke();
        return stored;
    }

    /// <summary>Removes one saved layout-pair hand-over.</summary>
    public bool RemoveLayoutTransition(string? fromLayoutId, string? toLayoutId)
    {
        var from = (fromLayoutId ?? "").Trim();
        var to = (toLayoutId ?? "").Trim();
        if (LayoutTransitions.RemoveAll(rule =>
                string.Equals(rule.FromLayoutId, from, StringComparison.OrdinalIgnoreCase)
                && string.Equals(rule.ToLayoutId, to, StringComparison.OrdinalIgnoreCase)) == 0)
            return false;
        Save();
        Changed?.Invoke();
        return true;
    }

    /// <summary>A serial no layout has used yet, so a feed always sees a new take.</summary>
    int NextPublishSerial() => Displays
        .SelectMany(display => display.Layouts)
        .Select(layout => layout.PublishSerial)
        .DefaultIfEmpty(0)
        .Max() + 1;

    /// <summary>
    /// Makes one layout pair's saved hand-over the hand-over of this take. The layout's own
    /// transition strip is left alone for the preset and clip cases; a pair that names a video
    /// writes the video fields the audience view reads from the layout itself.
    /// </summary>
    void ApplyLayoutPair(ScorebugLayout layout, LayoutTransitionRule rule)
    {
        var clip = rule.Clip is { Kind: MotionKind.Transition } candidate && !candidate.IsEmpty
            ? candidate.Snapshot()
            : null;
        if (clip is not null) clip.Normalize();
        var motion = new LayoutMotion
        {
            Transition = rule.Transition,
            Seconds = clip is not null ? clip.TotalSeconds : Math.Clamp(rule.Seconds, 0, 5),
            Clip = clip
        };
        if (!string.IsNullOrWhiteSpace(rule.VideoPath) && File.Exists(rule.VideoPath))
        {
            motion.VideoPath = rule.VideoPath;
            motion.VideoStartSeconds = rule.VideoStartSeconds;
            motion.VideoCutSeconds = rule.VideoCutSeconds;
            motion.VideoChromaKeys = rule.VideoChromaKeys.Select(key => key.Copy()).ToList();
            motion.VideoChromaKeyColor = rule.VideoChromaKeyColor;
            motion.VideoChromaKeyTolerance = rule.VideoChromaKeyTolerance;
            motion.VideoAttachment = rule.VideoAttachment;
            motion.VideoTargetLayoutId = rule.VideoTargetLayoutId;
            motion.VideoTargetElementId = rule.VideoTargetElementId;
            motion.VideoTargetTag = rule.VideoTargetTag;
        }
        motion.Normalize();
        // The pair is a property of this take. Writing it to the layout's own video fields made a
        // one-off pair override the design for every later take, including a plain take of the
        // same layout. PublishedMotion carries it instead and leaves the design untouched.
        layout.PublishedMotion = motion;
        layout.PublishSerial = NextPublishSerial();
    }

    /// <summary>
    /// A digest of the show's content for comparing two machines: displays, layouts, elements,
    /// the transition and video-transition libraries, brand, storyboard and sponsors. File paths and
    /// runtime state are left out, because a node unpacks assets into its own folder and its
    /// published index is its own business.
    /// </summary>
    public string ContentSignature() =>
        SignatureHash(string.Join("\n", ContentSignatureParts().Select(part => $"{part.Section}:{part.Hash}")));

    static string SignatureHash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>
    /// The content signature, split into named sections, so two machines can say which part of the
    /// show differs instead of only that something does.
    /// </summary>
    public List<(string Section, string Hash)> ContentSignatureParts()
    {
        var parts = new List<(string Section, string Hash)>();
        foreach (var display in Displays)
        {
            var text = new StringBuilder();
            text.Append(display.Name).Append('|').Append(display.Kind).Append('\n');
            foreach (var layout in display.Layouts)
            {
                text.Append(layout.Id).Append('|').Append(layout.Name).Append('|')
                    .Append(layout.Width).Append('x').Append(layout.Height).Append('|')
                    .Append(layout.Elements.Count).Append('|')
                    .Append(layout.Transition).Append('|')
                    .Append(ClipLabel(layout.TransitionVideoPath)).Append('|')
                    .Append(layout.TransitionVideoAttachment).Append('|')
                    .Append(layout.TransitionVideoTargetElementId).Append('|')
                    .Append(layout.TransitionVideoTargetTag).Append('\n');
                foreach (var element in layout.Elements)
                    text.Append(element.Id).Append('|').Append(element.Name).Append('|').Append(element.Kind)
                        .Append('|').Append(element.Visible).Append('\n');
                foreach (var rule in layout.ScoreAnimations ?? [])
                    text.Append("SA|").Append(rule.Amount).Append('|')
                        .Append(rule.Seconds?.ToString("0.###") ?? "auto").Append('|')
                        .Append(rule.TargetId).Append('|')
                        .Append(rule.JumpHeight.ToString("0.###")).Append('\n');
                text.Append("SD|").Append(layout.DefaultScoreAnimationTargetId)
                    .Append('|').Append(layout.DefaultScoreAnimationJumpHeight.ToString("0.###")).Append('\n');
            }
            parts.Add(($"display {display.Name}", SignatureHash(text.ToString())));
        }
        var clips = new StringBuilder();
        foreach (var clip in Transitions)
            clips.Append("T|").Append(clip.Id).Append('|').Append(clip.Name).Append('|')
                .Append(clip.TotalSeconds.ToString("0.###")).Append('\n');
        parts.Add(("transitions", SignatureHash(clips.ToString())));
        var videos = new StringBuilder();
        foreach (var video in VideoTransitions)
            videos.Append("V|").Append(video.Id).Append('|').Append(video.Name).Append('|')
                .Append(ClipLabel(video.Path)).Append('|')
                .Append(video.MarkInSeconds.ToString("0.###")).Append('|')
                .Append(video.CutSeconds.ToString("0.###")).Append('|')
                .Append(video.Attachment).Append('|').Append(video.TargetLayoutId).Append('|')
                .Append(video.TargetElementId).Append('|').Append(video.Tag).Append('\n');
        parts.Add(("video transitions", SignatureHash(videos.ToString())));
        var videoAnimations = new StringBuilder();
        foreach (var video in VideoAnimations)
            videoAnimations.Append("A|").Append(video.Id).Append('|').Append(video.Name).Append('|')
                .Append(ClipLabel(video.Path)).Append('|')
                .Append(video.MarkInSeconds.ToString("0.###")).Append('|')
                .Append(video.CutSeconds.ToString("0.###")).Append('|')
                .Append(video.Attachment).Append('|').Append(video.TargetLayoutId).Append('|')
                .Append(video.TargetElementId).Append('|').Append(video.Tag).Append('\n');
        parts.Add(("video animations", SignatureHash(videoAnimations.ToString())));
        var pairs = new StringBuilder();
        foreach (var rule in LayoutTransitions)
            pairs.Append("L|").Append(rule.FromLayoutId).Append('|').Append(rule.ToLayoutId).Append('|')
                .Append(rule.Transition).Append('|').Append(rule.Seconds.ToString("0.###")).Append('|')
                .Append(ClipLabel(rule.VideoPath)).Append('|')
                .Append(rule.VideoStartSeconds.ToString("0.###")).Append('|')
                .Append(rule.VideoCutSeconds.ToString("0.###")).Append('|')
                .Append(rule.VideoAttachment).Append('|')
                .Append(rule.VideoTargetElementId).Append('|')
                .Append(rule.VideoTargetTag).Append('|')
                .Append(string.Join(",", rule.VideoChromaKeys.Select(key => $"{key.Color}:{key.Tolerance:0.###}")))
                .Append('\n');
        parts.Add(("layout transitions", SignatureHash(pairs.ToString())));
        parts.Add(("brand", SignatureHash($"{ClipLabel(Brand.LogoPath)}\n")));
        var scenes = new StringBuilder();
        foreach (var scene in Storyboard.Scenes)
            scenes.Append("S|").Append(scene.Id).Append('|').Append(scene.LayoutId).Append('|').Append(scene.Name).Append('\n');
        parts.Add(("storyboard", SignatureHash(scenes.ToString())));
        var sponsors = new StringBuilder();
        foreach (var sponsor in Sponsors)
            sponsors.Append("P|").Append(sponsor.Id).Append('|').Append(sponsor.Tag).Append('\n');
        parts.Add(("sponsors", SignatureHash(sponsors.ToString())));
        return parts;

        // A node unpacks assets into its own folder and prefixes each name with a sequence number;
        // the original file name is what both machines can agree on.
        static string ClipLabel(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "-";
            var name = System.IO.Path.GetFileName(path);
            if (name.Length > 4 && name[3] == '_' && name[..3].All(char.IsDigit)) name = name[4..];
            return name;
        }

    }

    /// <summary>Puts a transition on the layout being designed. An empty clip clears the override.</summary>
    public void ApplyTransitionToLayout(MotionClip? clip)
    {
        Update(layout =>
        {
            var stored = clip is null || clip.IsEmpty ? null : clip.Snapshot();
            layout.TransitionClip = stored;
            if (layout.MainState is { } main) main.TransitionClip = stored?.Snapshot();
        });
    }

    /// <summary>
    /// Assigns the clip played for a football score event. Empty or null clears it, so the
    /// touchdown and field-goal animations can each be switched off independently.
    /// </summary>
    public void ApplyScoreAnimationToLayout(bool touchdown, MotionClip? clip)
    {
        Update(layout =>
        {
            var stored = clip is null || clip.IsEmpty ? null : clip.Snapshot();
            if (touchdown)
            {
                layout.TouchdownAnimation = stored;
                if (stored is not null) layout.TouchdownVideo = null;
            }
            else
            {
                layout.FieldGoalAnimation = stored;
                if (stored is not null) layout.FieldGoalVideo = null;
            }
        });
    }

    /// <summary>
    /// Assigns a video celebration to one scoring play. A video and a made animation are
    /// alternatives, so setting a video clears the animation for that play. Null clears only the
    /// video, leaving any animation that was set elsewhere alone.
    /// </summary>
    public void ApplyScoreVideoToLayout(bool touchdown, ScoreVideo? video)
    {
        Update(layout =>
        {
            var stored = video is null || video.IsEmpty ? null : video.Copy();
            if (touchdown)
            {
                layout.TouchdownVideo = stored;
                if (stored is not null) layout.TouchdownAnimation = null;
            }
            else
            {
                layout.FieldGoalVideo = stored;
                if (stored is not null) layout.FieldGoalAnimation = null;
            }
        });
    }

    /// <summary>Clears both possible celebrations for one scoring play.</summary>
    public void ClearScoreCelebration(bool touchdown)
    {
        Update(layout =>
        {
            if (touchdown)
            {
                layout.TouchdownAnimation = null;
                layout.TouchdownVideo = null;
            }
            else
            {
                layout.FieldGoalAnimation = null;
                layout.FieldGoalVideo = null;
            }
        });
    }

    /// <summary>The clip assigned to one exact signed score change, or null when none is set.</summary>
    public ScoreVideo? ScoreVideoForAmount(int amount) => Layout.ScoreVideoForAmount(amount);

    /// <summary>
    /// Assigns a video to the exact signed score change. Null or an empty path removes that value's
    /// clip. The same value may be used for home and visitors; only the displayed change matters.
    /// </summary>
    public void ApplyScoreVideoToLayout(int amount, ScoreVideo? video)
    {
        if (amount == 0) return;
        Update(layout =>
        {
            layout.ScoreVideos ??= [];
            layout.ScoreVideos.RemoveAll(rule => rule.Amount == amount);
            if (video is null || video.IsEmpty) return;
            var stored = video.Copy();
            stored.Normalize();
            layout.ScoreVideos.Add(new ScoreVideoRule { Amount = amount, Video = stored });
            layout.ScoreVideos = layout.ScoreVideos.OrderBy(rule => rule.Amount).ToList();
        });
    }

    /// <summary>
    /// Sets the motion one score value plays, or clears it when the clip is empty. The value is the
    /// signed change, so +3 and -3 are separate entries and either team can score with them.
    /// </summary>
    public void ApplyScoreAnimationToLayout(int amount, MotionClip? clip)
    {
        if (amount == 0) return;
        Update(layout =>
        {
            var stored = clip is null || clip.IsEmpty ? null : clip.Snapshot();
            layout.SetScoreAnimation(amount, stored);
        });
    }

    /// <summary>Sets how long one score value's motion runs, or null to keep the clip's length.</summary>
    public void ApplyScoreAnimationSecondsToLayout(int amount, double? seconds)
    {
        if (amount == 0) return;
        Update(layout => layout.SetScoreAnimationSeconds(amount, seconds));
    }

    /// <summary>Aims one score value's motion at a layer. Empty means the automatic choice.</summary>
    public void ApplyScoreAnimationTargetToLayout(int amount, string? targetId)
    {
        if (amount == 0) return;
        Update(layout => layout.SetScoreAnimationTarget(amount, targetId));
    }

    /// <summary>Sets how high one score change's Spin flip jumps, in design pixels.</summary>
    public void ApplyScoreAnimationJumpHeightToLayout(int amount, double jumpHeight)
    {
        if (amount == 0) return;
        Update(layout => layout.SetScoreAnimationJumpHeight(amount, jumpHeight));
    }

    /// <summary>Sets how high the default score motion's Spin flip jumps, in design pixels.</summary>
    public void ApplyDefaultScoreAnimationJumpHeightToLayout(double jumpHeight) =>
        Update(layout => layout.SetDefaultScoreAnimationJumpHeight(jumpHeight));

    /// <summary>Aims the default score motion at a layer. Empty means the automatic choice.</summary>
    public void ApplyDefaultScoreAnimationTargetToLayout(string? targetId) =>
        Update(layout => layout.SetDefaultScoreAnimationTarget(targetId));

    /// <summary>
    /// Puts a saved video hand-over on a layout: its file, its mark in, the beat the layout cuts in
    /// on and its chroma keys. A null entry clears the layout's video hand-over.
    /// </summary>
    public bool ApplyVideoTransitionToLayout(string? layoutId, VideoTransition? transition)
    {
        var layout = FindLayout(layoutId);
        if (layout is null) return false;
        if (transition is null || string.IsNullOrWhiteSpace(transition.Path))
        {
            layout.TransitionVideoPath = "";
            layout.TransitionVideoStartSeconds = 0;
            layout.TransitionVideoCutSeconds = 0;
            layout.TransitionVideoChromaKeys = [];
            layout.TransitionVideoChromaKeyColor = "";
            layout.TransitionVideoChromaKeyTolerance = 0.16;
            layout.TransitionVideoAttachment = VideoAttachmentKind.FullFrame;
            layout.TransitionVideoTargetLayoutId = "";
            layout.TransitionVideoTargetElementId = "";
            layout.TransitionVideoTargetTag = "";
            return Dirty();
        }
        var stored = transition.Copy();
        stored.Normalize();
        layout.TransitionVideoPath = stored.Path;
        layout.TransitionVideoStartSeconds = stored.MarkInSeconds;
        layout.TransitionVideoCutSeconds = stored.CutSeconds;
        layout.TransitionVideoChromaKeys = stored.EffectiveKeys().Select(key => key.Copy()).ToList();
        layout.TransitionVideoChromaKeyColor = stored.ChromaKeyColor;
        layout.TransitionVideoChromaKeyTolerance = stored.ChromaKeyTolerance;
        layout.TransitionVideoAttachment = stored.Attachment;
        layout.TransitionVideoTargetLayoutId = stored.TargetLayoutId;
        layout.TransitionVideoTargetElementId = stored.TargetElementId;
        layout.TransitionVideoTargetTag = stored.Tag;
        return Dirty();
    }

    /// <summary>Puts a hand-over on one element, played as its value changes.</summary>
    public void ApplyTransitionToElement(string elementId, MotionClip? clip)
    {
        Update(layout =>
        {
            var item = layout.Elements.FirstOrDefault(element => string.Equals(element.Id, elementId, StringComparison.OrdinalIgnoreCase));
            if (item is null) return;
            item.MotionTransition = clip is null || clip.IsEmpty ? null : clip.Snapshot();
        });
    }

    /// <summary>Puts motion on one element: an ambient loop, or a value-change flourish.</summary>
    public void ApplyAnimationToElement(string elementId, MotionClip? clip)
    {
        Update(layout =>
        {
            var item = layout.Elements.FirstOrDefault(element => string.Equals(element.Id, elementId, StringComparison.OrdinalIgnoreCase));
            if (item is null) return;
            item.MotionAnimation = clip is null || clip.IsEmpty ? null : clip.Snapshot();
        });
    }

    /// <summary>The layout on a display with this id, or null when the display or layout is gone.</summary>
    public ScorebugLayout? FindLayout(string? displayId, string? layoutId)
    {
        var display = FindDisplay(displayId);
        if (display is null || string.IsNullOrWhiteSpace(layoutId)) return null;
        return display.Layouts.FirstOrDefault(layout => string.Equals(layout.Id, layoutId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Makes one display use a layout, from a quick button. It edits that display's choice and, when
    /// asked, puts the layout on air in the same save — so one press is one change, not two.
    /// </summary>
    /// <summary>
    /// Sets one layer's real-time effect from a cue or the timeline editor. Only the effects WPF
    /// actually renders are accepted; an unknown value falls back to clearing the effect.
    /// </summary>
    public bool SetLayerEffect(string? displayId, string? layoutId, string? elementId,
        LayerEffectKind effect, double amount, string? color)
    {
        var display = FindDisplay(displayId) ?? ActiveDisplay;
        var layout = string.IsNullOrWhiteSpace(layoutId)
            ? display.Layouts.ElementAtOrDefault(display.PublishedIndex)
            : display.Layouts.FirstOrDefault(candidate => string.Equals(candidate.Id, layoutId, StringComparison.OrdinalIgnoreCase));
        var element = layout?.Elements.FirstOrDefault(candidate => string.Equals(candidate.Id, elementId, StringComparison.OrdinalIgnoreCase));
        if (element is null) return false;
        element.Effect = Enum.IsDefined(effect) ? effect : LayerEffectKind.None;
        element.EffectAmount = Math.Clamp(double.IsFinite(amount) ? amount : 0.5, 0, 1);
        if (!string.IsNullOrWhiteSpace(color))
            element.EffectColor = IsColor(color) ? color.Trim() : element.EffectColor;
        Save();
        Changed?.Invoke();
        return true;
    }

    // ---------- layout states and layer groups ----------

    /// <summary>
    /// Changes which layout a live layout object (a layout placed on another layout) shows. The
    /// target layout must exist and must not loop back into the host layout.
    /// </summary>
    public bool SetLayoutObjectSource(string? layoutId, string? elementId, string? sourceLayoutId)
    {
        var layout = FindLayout(layoutId);
        if (layout is null || string.IsNullOrWhiteSpace(elementId)) return false;
        var element = layout.Elements.FirstOrDefault(item =>
            item.Kind == ScorebugElementKind.Layout
            && string.Equals(item.Id, elementId, StringComparison.OrdinalIgnoreCase));
        if (element is null) return false;
        var targetText = (sourceLayoutId ?? "").Trim();
        if (targetText.Length == 0) return false;
        var target = FindLayout(targetText);
        if (target is null) return false;
        if (WouldCreateLayoutCycle(layout.Id, target.Id)) return false;
        if (string.Equals(element.NestedLayoutId, target.Id, StringComparison.OrdinalIgnoreCase)) return true;
        element.NestedLayoutId = target.Id;
        Save();
        Changed?.Invoke();
        return true;
    }

    /// <summary>Shows or hides one layer of a layout, the same change the Live Switch chips make.</summary>
    public bool SetElementVisible(string? layoutId, string? elementId, bool visible)
    {
        var layout = FindLayout(layoutId);
        var element = layout?.Elements.FirstOrDefault(item =>
            string.Equals(item.Id, elementId, StringComparison.OrdinalIgnoreCase));
        if (element is null) return false;
        if (element.Visible == visible) return true;
        element.Visible = visible;
        Save();
        Changed?.Invoke();
        return true;
    }

    /// <summary>Shows or hides every layer of a Display Studio group in one press.</summary>
    public bool SetGroupVisible(string? layoutId, string? groupId, bool visible)
    {
        if (string.IsNullOrWhiteSpace(groupId)) return false;
        var layout = FindLayout(layoutId);
        if (layout is null) return false;
        var members = layout.Elements.Where(element => element.InGroup(groupId)).ToList();
        if (members.Count == 0) return false;
        foreach (var element in members) element.Visible = visible;
        Save();
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Shows or hides every layer that prints a chosen data field. The token is the template text
    /// such as <c>{{PLAY_CLOCK}}</c>; an empty layout id means every layout on every display.
    /// Returns false when no layer shows that data field.
    /// </summary>
    public bool SetDataLayersVisible(string? layoutId, string? token, bool visible)
    {
        token = (token ?? "").Trim();
        if (token.Length == 0) return false;
        List<ScorebugLayout> layouts;
        if (string.IsNullOrWhiteSpace(layoutId))
        {
            layouts = Displays.SelectMany(display => display.Layouts).ToList();
        }
        else
        {
            var only = FindLayout(layoutId);
            if (only is null) return false;
            layouts = [only];
        }
        var matched = false;
        var changed = false;
        foreach (var layout in layouts)
        {
            foreach (var element in layout.Elements)
            {
                var hostsData = (element.Content ?? "").Contains(token, StringComparison.OrdinalIgnoreCase)
                    || (element.IconToken ?? "").Contains(token, StringComparison.OrdinalIgnoreCase);
                if (!hostsData) continue;
                matched = true;
                if (element.Visible == visible) continue;
                element.Visible = visible;
                changed = true;
            }
        }
        if (!matched) return false;
        if (changed)
        {
            Save();
            Changed?.Invoke();
        }
        return true;
    }

    /// <summary>One look, captured from the layout exactly as it stands right now.</summary>
    static LayoutState CaptureLook(ScorebugLayout layout, string name, string id) => new()
    {
        Id = id,
        Name = name,
        Transition = layout.Transition,
        Seconds = layout.TransitionSeconds > 0 ? layout.TransitionSeconds : 0.35,
        TransitionClip = layout.TransitionClip?.Snapshot(),
        Look = layout.Elements.Select(SnapshotElement).ToList(),
        Layers = layout.Elements.Select(element => new LayoutStateLayer
        {
            ElementId = element.Id, Visible = element.Visible, X = element.X, Y = element.Y
        }).ToList()
    };

    /// <summary>A deep copy of an element, keeping its identity inside the layout.</summary>
    static ScorebugElement SnapshotElement(ScorebugElement element) =>
        JsonSerializer.Deserialize<ScorebugElement>(JsonSerializer.Serialize(element))!;

    /// <summary>
    /// Copies a captured element's look onto the live element in place, so selection, links and the
    /// studio's visual tree keep pointing at the same instance while every property returns to the
    /// state that was saved.
    /// </summary>
    static void CopyElementLook(ScorebugElement target, ScorebugElement snapshot)
    {
        var copy = SnapshotElement(snapshot);
        foreach (var property in typeof(ScorebugElement).GetProperties(
                     System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            if (!property.CanWrite || property.GetIndexParameters().Length > 0) continue;
            try { property.SetValue(target, property.GetValue(copy)); } catch { }
        }
        target.Id = snapshot.Id;
    }

    /// <summary>
    /// Keeps the designed look as the Main state the first time another state is added, so Main can
    /// always be taken back to after a state has hidden a layer or moved a clock.
    /// </summary>
    public bool EnsureMainState(ScorebugLayout layout)
    {
        if (layout.MainState is not null) return false;
        var main = CaptureLook(layout, "Main", MainStateId);
        main.Normalize(layout.Elements.Select(element => element.Id).ToList());
        layout.MainState = main;
        return true;
    }

    /// <summary>
    /// Captures the layout as it looks right now — every layer's visibility and position, plus the
    /// hand-over it would use — as a new named state. A state is a look, not a copy of the layout.
    /// </summary>
    public bool AddLayoutState(string? layoutId, string? name, out string stateId)
    {
        stateId = "";
        var layout = FindLayout(layoutId);
        if (layout is null) return false;
        EnsureMainState(layout);
        if (layout.States.Count >= 24) layout.States.RemoveAt(0);
        var label = string.IsNullOrWhiteSpace(name) ? $"State {layout.States.Count + 1}" : name.Trim();
        var state = CaptureLook(layout, label, Guid.NewGuid().ToString("N"));
        state.Normalize(layout.Elements.Select(element => element.Id).ToList());
        layout.States.Add(state);
        stateId = state.Id;
        return Dirty();
    }

    /// <summary>The old save entry point; a state added here is a new state, never an update.</summary>
    public bool SaveLayoutState(string? layoutId, string? name) => AddLayoutState(layoutId, name, out _);

    /// <summary>
    /// Copies the layout's current look into every saved state and Main, so a Shift edit made in
    /// one state makes all of that layout's states follow the new look while keeping each state's
    /// own hand-over and sound.
    /// </summary>
    public bool UpdateAllLayoutStates(string? layoutId)
    {
        var layout = FindLayout(layoutId);
        if (layout is null) return false;
        var elementIds = layout.Elements.Select(element => element.Id).ToList();
        var look = CaptureLook(layout, "Main", MainStateId);
        look.Normalize(elementIds);
        layout.MainState = look;
        foreach (var state in layout.States)
        {
            var captured = CaptureLook(layout, state.Name, state.Id);
            captured.Normalize(elementIds);
            state.Look = captured.Look;
            state.Layers = captured.Layers;
        }
        return Dirty();
    }

    /// <summary>
    /// Copies the layout's current look into each selected state (and Main when it is one of
    /// them), so editing with several state chips selected changes all of them together. Every
    /// state keeps its own hand-over, sound and name.
    /// </summary>
    public bool UpdateLayoutStates(string? layoutId, IEnumerable<string>? stateIds)
    {
        var layout = FindLayout(layoutId);
        if (layout is null) return false;
        var wanted = (stateIds ?? []).Select(id => (id ?? "").Trim())
            .Where(id => id.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (wanted.Count == 0) return false;
        var elementIds = layout.Elements.Select(element => element.Id).ToList();
        var changed = false;
        foreach (var id in wanted)
        {
            if (string.Equals(id, MainStateId, StringComparison.OrdinalIgnoreCase))
            {
                var main = CaptureLook(layout, "Main", MainStateId);
                main.Normalize(elementIds);
                layout.MainState = main;
                changed = true;
                continue;
            }
            var state = layout.StateFor(id);
            if (state is null) continue;
            var look = CaptureLook(layout, state.Name, state.Id);
            look.Normalize(elementIds);
            state.Look = look.Look;
            state.Layers = look.Layers;
            changed = true;
        }
        return changed && Dirty();
    }

    /// <summary>Recaptures the current look into an existing state (or into Main).</summary>
    public bool UpdateLayoutState(string? layoutId, string? stateId, string? name = null)
    {
        var layout = FindLayout(layoutId);
        if (layout is null) return false;
        var elementIds = layout.Elements.Select(element => element.Id).ToList();
        if (string.Equals(stateId, MainStateId, StringComparison.OrdinalIgnoreCase))
        {
            var main = CaptureLook(layout, "Main", MainStateId);
            main.Normalize(elementIds);
            layout.MainState = main;
            return Dirty();
        }
        var state = layout.StateFor(stateId);
        if (state is null) return false;
        var look = CaptureLook(layout, state.Name, state.Id);
        if (!string.IsNullOrWhiteSpace(name)) look.Name = name.Trim();
        look.Normalize(elementIds);
        state.Name = look.Name;
        // The state keeps its own hand-over. CaptureLook copies the layout's transition, which
        // used to overwrite a state's saved transition on every canvas edit, so a state never
        // kept the transition it was given.
        state.Look = look.Look;
        state.Layers = look.Layers;
        return Dirty();
    }

    public bool RenameLayoutState(string? layoutId, string? stateId, string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (string.Equals(stateId, MainStateId, StringComparison.OrdinalIgnoreCase)) return false;
        var layout = FindLayout(layoutId);
        var state = layout?.StateFor(stateId);
        if (state is null) return false;
        state.Name = name.Trim();
        state.Normalize(layout!.Elements.Select(element => element.Id).ToList());
        return Dirty();
    }

    /// <summary>
    /// Sets the hand-over a state arrives with. Main edits the layout's own transition, which is the
    /// hand-over used when the layout goes on air in its designed look.
    /// </summary>
    public bool SetLayoutStateTransition(string? layoutId, string? stateId,
        LayoutTransition transition, double seconds, MotionClip? clip = null)
    {
        var layout = FindLayout(layoutId);
        if (layout is null) return false;
        seconds = Math.Clamp(double.IsFinite(seconds) ? seconds : 0.35, 0, 5);
        if (string.Equals(stateId, MainStateId, StringComparison.OrdinalIgnoreCase))
        {
            layout.Transition = transition;
            layout.TransitionSeconds = seconds;
            layout.TransitionClip = clip?.Snapshot();
            if (layout.MainState is { } main)
            {
                main.Transition = transition;
                main.Seconds = seconds;
                main.TransitionClip = clip?.Snapshot();
            }
            return Dirty();
        }
        var state = layout.StateFor(stateId);
        if (state is null) return false;
        state.Transition = transition;
        state.Seconds = seconds;
        state.TransitionClip = clip?.Snapshot();
        return Dirty();
    }

    public bool RemoveLayoutState(string? layoutId, string? stateId)
    {
        if (string.Equals(stateId, MainStateId, StringComparison.OrdinalIgnoreCase)) return false;
        var layout = FindLayout(layoutId);
        if (layout is null) return false;
        var removed = layout.States.RemoveAll(state =>
            string.Equals(state.Id, stateId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(state.Name, stateId, StringComparison.OrdinalIgnoreCase)) > 0;
        if (!removed) return false;
        // A removed state cannot stay marked as the one on air.
        if (string.Equals(layout.ActiveStateId, stateId, StringComparison.OrdinalIgnoreCase))
            layout.ActiveStateId = MainStateId;
        return Dirty();
    }

    bool Dirty() { Save(); Changed?.Invoke(); return true; }

    /// <summary>
    /// Takes a layout state on air: every layer is set to that state's look and the layout is
    /// published with the state's hand-over, so a hidden play clock dissolves and the clock that
    /// replaces it slides in on the same transition.
    /// </summary>
    public bool ApplyLayoutState(string? layoutId, string? stateId, bool publish = true)
    {
        var layout = FindLayout(layoutId);
        if (layout is null) return false;
        var wanted = string.IsNullOrWhiteSpace(stateId) ? MainStateId : stateId;
        var isMain = string.Equals(wanted, MainStateId, StringComparison.OrdinalIgnoreCase);
        EnsureMainState(layout);
        var state = layout.StateFor(wanted);
        if (state is null) return false;
        // The hand-over belongs to the pair, not only to the arriving state: Main → 4 can swing
        // while 2 → 4 dissolves, and the pair wins over the state's own arrival. The arriving
        // state's own "Arrives on" transition is used only when the pair has no selected hand-over.
        var toId = isMain ? MainStateId : state.Id;
        var pairRule = layout.StateTransitionRuleFor(layout.ActiveStateId, toId);
        var pairClip = pairRule?.Clip is { IsEmpty: false } selected ? selected : null;
        RestoreStateLook(layout, state, isMain);
        Save();
        // A preview does not change what is on air, so the "from" state of the next pair stays put
        // until the take really publishes.
        if (!publish) { Changed?.Invoke(); return true; }
        layout.ActiveStateId = isMain ? MainStateId : state.Id;
        var display = FindDisplayOfLayout(layout.Id) ?? ActiveDisplay;
        var index = display.Layouts.FindIndex(candidate =>
            string.Equals(candidate.Id, layout.Id, StringComparison.OrdinalIgnoreCase));
        if (index < 0) index = display.ActiveIndex;
        if (HoldsInRehearsal(display, index)) return true;
        // A state carries its own hand-over and can be taken without the layout changing identity,
        // so the take is stamped and the feeds are told a new look arrived.
        layout.PublishedMotion = pairClip is not null
            ? new LayoutMotion
            {
                // A selected pair transition or animation owns the take: never layer the
                // arriving state's default transition or its seconds on top of it.
                Transition = LayoutTransition.Fade,
                Seconds = Math.Clamp(pairClip.TotalSeconds > 0.001 ? pairClip.TotalSeconds : (pairRule?.Seconds ?? state.Seconds), 0, 5),
                Clip = pairClip.Snapshot()
            }
            : new LayoutMotion
            {
                // "State's own hand-over": this is the only time the state's own Arrives on
                // transition, seconds and saved clip are used.
                Transition = state.Transition,
                Seconds = state.Seconds,
                Clip = state.TransitionClip?.Snapshot()
            };
        // A state take changes the look of the same layout. The canvas animates only the items
        // that differ between the two states, so unchanged artwork (a backdrop plate, another
        // text box) stays still.
        layout.PublishedMotion.StateChange = true;
        layout.PublishedMotion.Normalize();
        layout.PublishSerial++;
        // Taking the look that is already on air still has to animate, so this publishes explicitly
        // instead of going through PublishLayout's same-index shortcut.
        display.ActiveIndex = index;
        display.PublishedIndex = index;
        display.PublishedAtUtc = DateTime.UtcNow;
        Save();
        Changed?.Invoke();
        ShowBus.Shared.Publish(ShowEventKind.Layout, "Layout state", $"{display.Name} · {layout.Name} · {state.Name}");
        return true;
    }

    /// <summary>
    /// Sets how a layer or group leaves the board, or arrives back on it. <paramref name="leave"/>
    /// picks the take-off motion; otherwise the put-back motion is stored.
    /// </summary>
    public bool SetPartMotion(string? layoutId, bool leave, LayoutTransition transition, double seconds, MotionClip? clip)
    {
        var layout = FindLayout(layoutId);
        if (layout is null) return false;
        var motion = new LayoutMotion { Transition = transition, Seconds = seconds, Clip = clip?.Snapshot() };
        motion.Normalize();
        if (leave) layout.PartOff = motion; else layout.PartOn = motion;
        return Dirty();
    }

    /// <summary>
    /// Turns a layer or group off/on and publishes the layout through the part motion that belongs
    /// to it, so it dissolves, slides or plays a custom clip instead of snapping. The same document
    /// is edited, so a part taken off here is off on every display showing that layout.
    /// </summary>
    public bool PublishPartChange(string? layoutId, bool leave, Action<ScorebugLayout> edit) =>
        PublishPartChanges(layoutId, leave, edit);

    /// <summary>
    /// Publishes several layer or group changes as one take: one publish serial, one save and one
    /// hand-over, so every member of a group moves on the selected part motion together.
    /// </summary>
    public bool PublishPartChanges(string? layoutId, bool leave, Action<ScorebugLayout> edit)
    {
        var layout = FindLayout(layoutId);
        if (layout is null) return false;
        var display = FindDisplayOfLayout(layout.Id);
        if (display is null) return false;
        var index = display.Layouts.FindIndex(candidate =>
            string.Equals(candidate.Id, layout.Id, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return false;
        edit(layout);
        var motion = (leave ? layout.PartOff : layout.PartOn)?.Copy() ?? LayoutMotion.Cut();
        motion.Normalize();
        if (HoldsInRehearsal(display, index)) { Save(); Changed?.Invoke(); return true; }
        layout.PublishedMotion = motion;
        layout.PublishSerial++;
        display.PublishedIndex = index;
        display.PublishedAtUtc = DateTime.UtcNow;
        Save();
        Changed?.Invoke();
        ShowBus.Shared.Publish(ShowEventKind.Layout, leave ? "Part off" : "Part on",
            $"{display.Name} · {layout.Name} · {motion.Label}");
        return true;
    }

    /// <summary>
    /// A detached copy of a layout with one saved state applied. Live Switch stages a state in its
    /// preview monitor with this copy, so the design and the programme stay untouched until the
    /// operator presses TAKE.
    /// </summary>
    public ScorebugLayout? CopyLayoutWithState(string? layoutId, string? stateId)
    {
        var layout = FindLayout(layoutId);
        if (layout is null) return null;
        var copy = JsonSerializer.Deserialize<ScorebugLayout>(JsonSerializer.Serialize(layout))!;
        var wanted = string.IsNullOrWhiteSpace(stateId) ? MainStateId : stateId;
        var state = copy.StateFor(wanted);
        if (state is not null)
            RestoreStateLook(copy, state, string.Equals(wanted, MainStateId, StringComparison.OrdinalIgnoreCase));
        // Mark the copy with the state it shows, so a preview monitor treats a staged state switch
        // as a state change and animates only the artwork that differs between the two states.
        copy.ActiveStateId = state is null ? MainStateId : string.Equals(wanted, MainStateId, StringComparison.OrdinalIgnoreCase) ? MainStateId : state.Id;
        return copy;
    }

    /// <summary>Restores one state's artwork, layers and hand-over onto a layout, in place.</summary>
    static void RestoreStateLook(ScorebugLayout layout, LayoutState state, bool isMain)
    {
        // A state is the whole look: restore the captured artwork first, so text, colors and
        // effects come back too, not only which layers were up and where they sat.
        foreach (var snapshot in state.Look ?? [])
        {
            var element = layout.Elements.FirstOrDefault(item =>
                string.Equals(item.Id, snapshot.Id, StringComparison.OrdinalIgnoreCase));
            if (element is not null) CopyElementLook(element, snapshot);
        }
        foreach (var layer in state.Layers)
        {
            var element = layout.Elements.FirstOrDefault(item =>
                string.Equals(item.Id, layer.ElementId, StringComparison.OrdinalIgnoreCase));
            if (element is null) continue;
            element.Visible = layer.Visible;
            if (layer.X is { } x) element.X = Math.Clamp(x, 0, layout.Width);
            if (layer.Y is { } y) element.Y = Math.Clamp(y, 0, layout.Height);
        }
        // A non-Main state brings back the hand-over it was saved with. Main restores the designed
        // hand-over saved with Main, so a state take never permanently changes the layout default.
        if (!isMain)
        {
            layout.Transition = state.Transition;
            layout.TransitionSeconds = Math.Clamp(state.Seconds, 0, 5);
            layout.TransitionClip = state.TransitionClip?.Snapshot();
        }
        else if (layout.MainState is { } mainState)
        {
            layout.Transition = mainState.Transition;
            layout.TransitionSeconds = Math.Clamp(mainState.Seconds, 0, 5);
            layout.TransitionClip = mainState.TransitionClip?.Snapshot();
        }
    }

    public bool ActivateLayout(string? displayId, string? layoutId, bool publish)
    {
        var displayIndex = Displays.FindIndex(display => string.Equals(display.Id, displayId, StringComparison.OrdinalIgnoreCase));
        if (displayIndex < 0) return false;
        var display = Displays[displayIndex];
        var layoutIndex = display.Layouts.FindIndex(layout => string.Equals(layout.Id, layoutId, StringComparison.OrdinalIgnoreCase));
        if (layoutIndex < 0) return false;
        var changed = ActiveDisplayIndex != displayIndex || display.ActiveIndex != layoutIndex || (publish && display.PublishedIndex != layoutIndex);
        ActiveDisplayIndex = displayIndex;
        display.ActiveIndex = layoutIndex;
        if (publish)
        {
            if (HoldsInRehearsal(display, layoutIndex)) return true;
            display.PublishedIndex = layoutIndex;
            display.PublishedAtUtc = DateTime.UtcNow;
        }
        if (!changed) return true;
        Save();
        Changed?.Invoke();
        return true;
    }
}

/// <summary>
/// Shared geometry for timeout bars and dots. Gap is spacing between adjacent pieces only:
/// <c>count * bar + (count - 1) * gap</c>. Increasing the gap therefore adds width/height to
/// the element instead of silently shrinking its bars; the editor grows the element to match.
/// </summary>
public static class TimeoutBarLayout
{
    public const double MaxGap = 64;

    /// <summary>How many timeouts the element draws: the larger of the team's limit and what remains.</summary>
    public static int BarCount(GameState? state, ScorebugElement item)
    {
        var remaining = Math.Clamp(item.IconVisitors ? state?.AwayTimeouts ?? 5 : state?.HomeTimeouts ?? 5, 0, 12);
        var limit = Math.Clamp(item.IconVisitors ? state?.AwayTimeoutLimit ?? 5 : state?.HomeTimeoutLimit ?? 5, 0, 12);
        return Math.Clamp(Math.Max(remaining, limit), 1, 12);
    }

    public static bool IsVertical(ScorebugElement item) => item.Icon == ScorebugIcon.TimeoutBars && item.IconVertical;

    /// <summary>The gap actually drawn for the element's current extent, clamped so bars still fit.</summary>
    public static double Gap(ScorebugElement item, int count, double extent)
    {
        count = Math.Max(1, count);
        extent = Math.Max(1, extent);
        if (count <= 1) return 0;
        var slot = extent / count;
        var minimumBar = Math.Min(2, slot);
        var requested = item.IconGap > 0.001 && double.IsFinite(item.IconGap)
            ? Math.Clamp(item.IconGap, 0, MaxGap)
            : Math.Max(1, slot * 0.16);
        var maxGap = Math.Max(0, (extent - count * minimumBar) / (count - 1));
        return Math.Clamp(requested, 0, Math.Min(MaxGap, maxGap));
    }

    /// <summary>The size of one bar (or dot) along the row/column after the gaps are taken out.</summary>
    public static double BarExtent(int count, double extent, double gap)
    {
        count = Math.Max(1, count);
        extent = Math.Max(1, extent);
        var minimumBar = Math.Min(2, extent / count);
        var size = (extent - Math.Max(0, count - 1) * Math.Max(0, gap)) / count;
        return Math.Clamp(size, minimumBar, 400);
    }

    /// <summary>
    /// How much wider (horizontal bars/dots) or taller (vertical bars) the element must become
    /// when its gap changes so every bar keeps the size it had before. The editor applies this
    /// automatically; the element can still be resized afterwards with its handle or size fields.
    /// </summary>
    public static double ExtraSizeForGapChange(GameState? state, ScorebugElement item, double newGap)
    {
        if (item.Icon is not (ScorebugIcon.TimeoutBars or ScorebugIcon.TimeoutDots)) return 0;
        var count = BarCount(state, item);
        if (count <= 1) return 0;
        var vertical = IsVertical(item);
        var extent = Math.Max(1, vertical ? item.Height : item.Width);
        var oldGap = Gap(item, count, extent);
        // 0 means auto gap: keep the current extent so the bars only get larger, never smaller.
        if (newGap <= 0.001 || !double.IsFinite(newGap)) return 0;
        var requested = Math.Clamp(newGap, 0, MaxGap);
        return (count - 1) * (requested - oldGap);
    }
}
