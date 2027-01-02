using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

public sealed record ControlActionDefinition(string Id, string Group, string Label);

/// <summary>One shortcut a single window offers. Each window keeps its own list, so Take can be
/// bound in Live Clips without the same key doing anything on the scoreboard.</summary>
public sealed record WindowKeyAction(string Id, string Group, string Label);

/// <summary>One window's shortcut list. The id is what keybinds.json stores, so it never changes.</summary>
public sealed record WindowKeyScope(string Id, string Name, IReadOnlyList<WindowKeyAction> Actions);

/// <summary>
/// Every window that carries its own shortcuts, with the default gesture for each action. The
/// console's own buttons stay in <see cref="ControlActions"/>; these are the editor and live
/// windows, because "Delete" or "Undo" means something different on each of them.
/// </summary>
public static class WindowKeys
{
    public const string Console = "console";
    public const string DisplayStudio = "display-studio";
    public const string ContentStudio = "content-studio";
    public const string MotionMaker = "motion-maker";
    public const string LiveSwitch = "live-switch";
    public const string LiveClips = "live-clips";
    public const string Multiview = "multiview";
    public const string ReplayBooth = "replay-booth";
    public const string ReplaySwitch = "replay-switch";
    public const string CameraSwitch = "camera-switch";
    public const string Cutups = "cutups";

    public static IReadOnlyList<WindowKeyScope> All { get; } = Build();

    static List<WindowKeyScope> Build() =>
    [
        new(DisplayStudio, "Display Studio",
        [
            new("studio.undo", "Editing", "Undo the last edit"),
            new("studio.redo", "Editing", "Redo the last undone edit"),
            new("studio.delete", "Editing", "Delete the selected layers"),
            new("studio.copy", "Editing", "Copy the selected layers"),
            new("studio.paste", "Editing", "Paste the copied layers"),
            new("studio.selectall", "Editing", "Select every layer"),
            new("studio.grid", "Canvas", "Turn the snap grid on / off"),
            new("studio.front", "Order", "Bring the selection to the front"),
            new("studio.back", "Order", "Send the selection to the back")
        ]),
        new(ContentStudio, "Content Studio",
        [
            new("content.previous", "Storyboard", "Previous scene"),
            new("content.next", "Storyboard", "Next scene"),
            new("content.play", "Storyboard", "Play the storyboard from this scene"),
            new("content.stop", "Storyboard", "Stop the storyboard"),
            new("content.publish", "Storyboard", "Publish this scene"),
            new("content.remove", "Storyboard", "Remove this scene")
        ]),
        new(LiveSwitch, "Live Switch",
        [
            new("switch.take", "Switching", "Take the preview to air"),
            new("switch.cut", "Switching", "Publish instantly, ignoring the transition"),
            new("switch.next", "Switching", "Preview the next source"),
            new("switch.previous", "Switching", "Preview the previous source"),
            new("switch.update", "Switching", "Update Output")
        ]),
        new(LiveClips, "Live Clips",
        [
            new("clips.takeA", "Fill A", "Take fill A to air"),
            new("clips.clearA", "Fill A", "Clear fill A"),
            new("clips.takeB", "Fill B", "Take fill B to air"),
            new("clips.clearB", "Fill B", "Clear fill B")
        ]),
        new(Multiview, "Multiview",
        [
            new("camera.left", "Cameras", "Select the camera to the left"),
            new("camera.right", "Cameras", "Select the camera to the right"),
            new("camera.up", "Cameras", "Select the camera above"),
            new("camera.down", "Cameras", "Select the camera below"),
            new("camera.enter", "Cameras", "Enlarge / restore the selected camera"),
            new("camera.back", "Cameras", "Return to the camera wall")
        ]),
        new(ReplayBooth, "Replay Booth",
        [
            new("camera.left", "Cameras", "Select the camera to the left"),
            new("camera.right", "Cameras", "Select the camera to the right"),
            new("camera.up", "Cameras", "Select the camera above"),
            new("camera.down", "Cameras", "Select the camera below"),
            new("camera.enter", "Cameras", "Enlarge / restore the selected camera"),
            new("camera.back", "Cameras", "Return to the camera wall"),
            new("replay.playpause", "Replay", "Play / pause the replay"),
            new("replay.back", "Replay", "Replay back 2 seconds"),
            new("replay.forward", "Replay", "Replay forward 2 seconds"),
            new("replay.live", "Replay", "Jump to the Live Edge"),
            new("replay.start", "Replay", "Jump to the start of the replay"),
            new("replay.frameback", "Frames", "Step one Frame back"),
            new("replay.frameforward", "Frames", "Step one Frame forward"),
            new("replay.fieldback", "Frames", "Step one Field back"),
            new("replay.fieldforward", "Frames", "Step one Field forward"),
            new("replay.prevmark", "Frames", "Jump to the previous Mark"),
            new("replay.nextmark", "Frames", "Jump to the next Mark"),
            new("replay.shuttleback", "Frames", "Shuttle back, faster with each press"),
            new("replay.shuttleforward", "Frames", "Shuttle forward, faster with each press")
        ]),
        new(ReplaySwitch, "Replay Switch",
        [
            new("rswitch.targetA", "Fills", "Make FILL A the target"),
            new("rswitch.targetB", "Fills", "Make FILL B the target"),
            new("rswitch.targetC", "Fills", "Make FILL C the target"),
            new("rswitch.targetD", "Fills", "Make FILL D the target"),
            new("rswitch.targetE", "Fills", "Make FILL E the target"),
            new("rswitch.targetF", "Fills", "Make FILL F the target"),
            new("rswitch.targetG", "Fills", "Make FILL G the target"),
            new("rswitch.targetH", "Fills", "Make FILL H the target"),
            new("rswitch.targetI", "Fills", "Make FILL I the target"),
            new("rswitch.targetJ", "Fills", "Make FILL J the target"),
            new("rswitch.targetK", "Fills", "Make FILL K the target"),
            new("rswitch.targetL", "Fills", "Make FILL L the target"),
            new("rswitch.takeA", "Fills", "Take FILL A to air"),
            new("rswitch.cutA", "Fills", "Cut FILL A to air"),
            new("rswitch.takeB", "Fills", "Take FILL B to air"),
            new("rswitch.cutB", "Fills", "Cut FILL B to air"),
            new("rswitch.takeC", "Fills", "Take FILL C to air"),
            new("rswitch.cutC", "Fills", "Cut FILL C to air"),
            new("rswitch.takeD", "Fills", "Take FILL D to air"),
            new("rswitch.cutD", "Fills", "Cut FILL D to air"),
            new("rswitch.takeE", "Fills", "Take FILL E to air"),
            new("rswitch.cutE", "Fills", "Cut FILL E to air"),
            new("rswitch.takeF", "Fills", "Take FILL F to air"),
            new("rswitch.cutF", "Fills", "Cut FILL F to air"),
            new("rswitch.takeG", "Fills", "Take FILL G to air"),
            new("rswitch.cutG", "Fills", "Cut FILL G to air"),
            new("rswitch.takeH", "Fills", "Take FILL H to air"),
            new("rswitch.cutH", "Fills", "Cut FILL H to air"),
            new("rswitch.takeI", "Fills", "Take FILL I to air"),
            new("rswitch.cutI", "Fills", "Cut FILL I to air"),
            new("rswitch.takeJ", "Fills", "Take FILL J to air"),
            new("rswitch.cutJ", "Fills", "Cut FILL J to air"),
            new("rswitch.takeK", "Fills", "Take FILL K to air"),
            new("rswitch.cutK", "Fills", "Cut FILL K to air"),
            new("rswitch.takeL", "Fills", "Take FILL L to air"),
            new("rswitch.cutL", "Fills", "Cut FILL L to air"),
            new("rswitch.nextcamera", "Cameras", "Load the next camera into the target fill"),
            new("rswitch.previouscamera", "Cameras", "Load the previous camera into the target fill"),
            new("rswitch.playpause", "Replay", "Play / pause the target fill's replay"),
            new("rswitch.rewindback", "Replay", "Move the rewind start 1 second further back"),
            new("rswitch.rewindforward", "Replay", "Move the rewind start 1 second closer to live"),
            new("rswitch.refresh", "Replay", "Read the cameras again (REFRESH)"),
            new("rswitch.clear", "Replay", "Clear the replay off the audience output"),
            new("rswitch.live", "Replay", "Return the programme to the live layout"),
            new("rswitch.gototc", "Go To", "Focus the Go To TC box"),
            new("rswitch.frameback", "Frames", "Step the target fill back one frame"),
            new("rswitch.frameforward", "Frames", "Step the target fill forward one frame"),
            new("rswitch.loop", "Replay", "Turn looping on / off for the target fill"),
            new("rswitch.liveedge", "Replay", "Jump the target fill to the live edge"),
            new("rswitch.slower", "Speed", "Slow the target fill replay down"),
            new("rswitch.faster", "Speed", "Speed the target fill replay up"),
            new("rswitch.speedreset", "Speed", "Set the target fill replay to 1×")
        ]),
        new(Cutups, "Review Library",
        [
            new("review.log", "Plays", "Log the current live play"),
            new("review.update", "Plays", "Update the selected play"),
            new("review.delete", "Plays", "Delete the selected play"),
            new("review.report", "Reports", "Build the analyst report"),
            new("review.pregame", "Reports", "Build the pre-game sheet"),
            new("review.publish", "Cutups", "Publish the selected cutup as a review pack")
        ]),
        new(CameraSwitch, "Camera Switch",
        [
            new("cswitch.targetA", "Fills", "Make FILL A the target"),
            new("cswitch.targetB", "Fills", "Make FILL B the target"),
            new("cswitch.targetC", "Fills", "Make FILL C the target"),
            new("cswitch.targetD", "Fills", "Make FILL D the target"),
            new("cswitch.targetE", "Fills", "Make FILL E the target"),
            new("cswitch.targetF", "Fills", "Make FILL F the target"),
            new("cswitch.targetG", "Fills", "Make FILL G the target"),
            new("cswitch.targetH", "Fills", "Make FILL H the target"),
            new("cswitch.targetI", "Fills", "Make FILL I the target"),
            new("cswitch.targetJ", "Fills", "Make FILL J the target"),
            new("cswitch.targetK", "Fills", "Make FILL K the target"),
            new("cswitch.targetL", "Fills", "Make FILL L the target"),
            new("cswitch.takeA", "Fills", "Take FILL A to programme"),
            new("cswitch.cutA", "Fills", "Cut FILL A to programme"),
            new("cswitch.takeB", "Fills", "Take FILL B to programme"),
            new("cswitch.cutB", "Fills", "Cut FILL B to programme"),
            new("cswitch.takeC", "Fills", "Take FILL C to programme"),
            new("cswitch.cutC", "Fills", "Cut FILL C to programme"),
            new("cswitch.takeD", "Fills", "Take FILL D to programme"),
            new("cswitch.cutD", "Fills", "Cut FILL D to programme"),
            new("cswitch.takeE", "Fills", "Take FILL E to programme"),
            new("cswitch.cutE", "Fills", "Cut FILL E to programme"),
            new("cswitch.takeF", "Fills", "Take FILL F to programme"),
            new("cswitch.cutF", "Fills", "Cut FILL F to programme"),
            new("cswitch.takeG", "Fills", "Take FILL G to programme"),
            new("cswitch.cutG", "Fills", "Cut FILL G to programme"),
            new("cswitch.takeH", "Fills", "Take FILL H to programme"),
            new("cswitch.cutH", "Fills", "Cut FILL H to programme"),
            new("cswitch.takeI", "Fills", "Take FILL I to programme"),
            new("cswitch.cutI", "Fills", "Cut FILL I to programme"),
            new("cswitch.takeJ", "Fills", "Take FILL J to programme"),
            new("cswitch.cutJ", "Fills", "Cut FILL J to programme"),
            new("cswitch.takeK", "Fills", "Take FILL K to programme"),
            new("cswitch.cutK", "Fills", "Cut FILL K to programme"),
            new("cswitch.takeL", "Fills", "Take FILL L to programme"),
            new("cswitch.cutL", "Fills", "Cut FILL L to programme"),
            new("cswitch.clearA", "Fills", "Clear FILL A"),
            new("cswitch.clearB", "Fills", "Clear FILL B"),
            new("cswitch.clearC", "Fills", "Clear FILL C"),
            new("cswitch.clearD", "Fills", "Clear FILL D"),
            new("cswitch.clearE", "Fills", "Clear FILL E"),
            new("cswitch.clearF", "Fills", "Clear FILL F"),
            new("cswitch.clearG", "Fills", "Clear FILL G"),
            new("cswitch.clearH", "Fills", "Clear FILL H"),
            new("cswitch.clearI", "Fills", "Clear FILL I"),
            new("cswitch.clearJ", "Fills", "Clear FILL J"),
            new("cswitch.clearK", "Fills", "Clear FILL K"),
            new("cswitch.clearL", "Fills", "Clear FILL L"),
            new("cswitch.nextcamera", "Cameras", "Load the next camera into the target fill"),
            new("cswitch.previouscamera", "Cameras", "Load the previous camera into the target fill"),
            new("cswitch.live", "Programme", "Return the programme to the live layout")
        ])
    ];

    public static WindowKeyScope? Find(string? id) => string.IsNullOrWhiteSpace(id)
        ? null
        : All.FirstOrDefault(scope => string.Equals(scope.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>The out-of-the-box gesture for every window action, so a fresh install can type
    /// while a bound key still does what its tooltip says.</summary>
    public static Dictionary<string, Dictionary<string, string>> Defaults()
    {
        var defaults = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
        {
            [DisplayStudio] = Bindings(
                ("studio.undo", "Ctrl+Z"), ("studio.redo", "Ctrl+Y"), ("studio.delete", "Delete"),
                ("studio.copy", "Ctrl+C"), ("studio.paste", "Ctrl+V"), ("studio.selectall", "Ctrl+A"),
                ("studio.grid", "Ctrl+G"), ("studio.front", "Ctrl+Shift+]"), ("studio.back", "Ctrl+Shift+[")),
            [ContentStudio] = Bindings(
                ("content.previous", "PageUp"), ("content.next", "PageDown"),
                ("content.play", "F5"), ("content.stop", "Shift+F5"),
                ("content.publish", "Ctrl+Enter"), ("content.remove", "Ctrl+Delete")),
            [LiveSwitch] = Bindings(
                ("switch.take", "Ctrl+Enter"), ("switch.cut", "Ctrl+Space"),
                ("switch.next", "PageDown"), ("switch.previous", "PageUp"), ("switch.update", "Ctrl+U")),
            [LiveClips] = Bindings(
                ("clips.takeA", "Ctrl+Enter"), ("clips.clearA", "Ctrl+Backspace"),
                ("clips.takeB", "Ctrl+Shift+Enter"), ("clips.clearB", "Ctrl+Shift+Backspace")),
            [ReplayBooth] = Bindings(
                ("replay.playpause", "Space"), ("replay.frameback", ","), ("replay.frameforward", "."),
                ("replay.fieldback", "Shift+,"), ("replay.fieldforward", "Shift+."),
                ("replay.prevmark", "Ctrl+,"), ("replay.nextmark", "Ctrl+."),
                ("replay.shuttleback", "J"), ("replay.shuttleforward", "L"),
                ("replay.live", "W"), ("replay.start", "S"),
                ("replay.back", "A"), ("replay.forward", "D")),
            [ReplaySwitch] = Bindings(
                ("rswitch.targetA", "1"), ("rswitch.targetB", "2"),
                ("rswitch.targetC", "3"), ("rswitch.targetD", "4"),
                ("rswitch.targetE", "5"), ("rswitch.targetF", "6"),
                ("rswitch.targetG", "7"), ("rswitch.targetH", "8"),
                ("rswitch.targetI", "9"), ("rswitch.targetJ", "-"),
                ("rswitch.targetK", "="), ("rswitch.targetL", "/"),
                ("rswitch.takeA", "Ctrl+Enter"), ("rswitch.cutA", "Ctrl+Space"),
                ("rswitch.takeB", "Ctrl+Shift+Enter"), ("rswitch.cutB", "Ctrl+Shift+Space"),
                ("rswitch.nextcamera", "PageDown"), ("rswitch.previouscamera", "PageUp"),
                ("rswitch.playpause", "Space"),
                ("rswitch.rewindback", "Left"), ("rswitch.rewindforward", "Right"),
                ("rswitch.refresh", "F5"), ("rswitch.clear", "Ctrl+Backspace"), ("rswitch.live", "W"),
                ("rswitch.gototc", "T"), ("rswitch.frameback", ","), ("rswitch.frameforward", "."),
                ("rswitch.loop", "L"), ("rswitch.liveedge", "End"),
                ("rswitch.slower", "["), ("rswitch.faster", "]"), ("rswitch.speedreset", "0")),
            [Cutups] = Bindings(
                ("review.log", "F9"), ("review.update", "Ctrl+Enter"), ("review.delete", "Delete"),
                ("review.report", "Ctrl+R"), ("review.pregame", "Ctrl+P"), ("review.publish", "Ctrl+Shift+P")),
            [CameraSwitch] = Bindings(
                ("cswitch.targetA", "1"), ("cswitch.targetB", "2"),
                ("cswitch.targetC", "3"), ("cswitch.targetD", "4"),
                ("cswitch.targetE", "5"), ("cswitch.targetF", "6"),
                ("cswitch.targetG", "7"), ("cswitch.targetH", "8"),
                ("cswitch.targetI", "9"), ("cswitch.targetJ", "-"),
                ("cswitch.targetK", "="), ("cswitch.targetL", "/"),
                ("cswitch.takeA", "Ctrl+Enter"), ("cswitch.cutA", "Ctrl+Space"),
                ("cswitch.takeB", "Ctrl+Shift+Enter"), ("cswitch.cutB", "Ctrl+Shift+Space"),
                ("cswitch.clearA", "Ctrl+Backspace"), ("cswitch.clearB", "Ctrl+Shift+Backspace"),
                ("cswitch.nextcamera", "PageDown"), ("cswitch.previouscamera", "PageUp"),
                ("cswitch.live", "W"))
        };
        return defaults;
    }

    static Dictionary<string, string> Bindings(params (string Action, string Gesture)[] pairs)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (action, gesture) in pairs) map[action] = gesture;
        return map;
    }
}

public static class ControlActions
{
    public static IReadOnlyList<ControlActionDefinition> All { get; } = Build();

    /// <summary>
    /// The fixed console actions plus every sport value's +, − and switch, so the keybind list offers
    /// "Visitors hits +1" or "Power play on / off" alongside the football controls.
    /// </summary>
    static List<ControlActionDefinition> Build()
    {
        var list = CoreActions().ToList();
        foreach (var control in SportControls.All)
        {
            var group = GroupFor(control.Id);
            var label = $"{control.Label}";
            if (control.Kind == SportControlKind.Flag)
                list.Add(new($"sport.{control.Id}.toggle", group, $"{label} on / off"));
            else
            {
                list.Add(new($"sport.{control.Id}.plus", group, $"{label} +1"));
                list.Add(new($"sport.{control.Id}.minus", group, $"{label} −1"));
            }
        }
        return list;
    }

    /// <summary>The sport a control id belongs to, as a readable group name for the keybind list.</summary>
    static string GroupFor(string id)
    {
        var dot = id.IndexOf('.');
        var key = dot > 0 ? id[..dot] : id;
        return SportDefinition.BuiltIns.FirstOrDefault(s => string.Equals(s.Id, key, StringComparison.OrdinalIgnoreCase))?.Name
            ?? char.ToUpperInvariant(key[0]) + key[1..];
    }

    static IEnumerable<ControlActionDefinition> CoreActions() =>
    [
        new("venue.window","Venue","Open venue control"),
        new("venue.emergency","Venue","EMERGENCY — every screen"),
        new("venue.emergency.clear","Venue","Release emergency"),
        new("venue.takeover","Venue","Take over every screen"),
        new("venue.takeover.clear","Venue","Release takeover"),
        new("home.score.plus1","Score","Home score +1"),
        new("home.score.plus2","Score","Home score +2"),
        new("home.score.plus3","Score","Home score +3"),
        new("home.score.plus6","Score","Home touchdown +6"),
        new("home.score.minus1","Score","Home score −1"),
        new("home.score.minus2","Score","Home score −2"),
        new("home.score.minus3","Score","Home score −3"),
        new("home.score.minus6","Score","Home touchdown −6"),
        new("away.score.plus1","Score","Away score +1"),
        new("away.score.plus2","Score","Away score +2"),
        new("away.score.plus3","Score","Away score +3"),
        new("away.score.plus6","Score","Away touchdown +6"),
        new("away.score.minus1","Score","Away score −1"),
        new("away.score.minus2","Score","Away score −2"),
        new("away.score.minus3","Score","Away score −3"),
        new("away.score.minus6","Score","Away touchdown −6"),
        new("home.timeout","Score","Home timeout used"),
        new("away.timeout","Score","Away timeout used"),
        new("home.timeout.plus","Score","Home timeouts +1"),
        new("away.timeout.plus","Score","Away timeouts +1"),
        new("possession.toggle","Score","Toggle possession"),
        new("possession.away","Score","Visitors possession"),
        new("possession.home","Score","Home possession"),
        new("clock.toggle","Clock","Start / stop clock"),
        new("clock.minus60","Clock","Clock −1 minute"),
        new("clock.plus60","Clock","Clock +1 minute"),
        new("clock.minus1","Clock","Clock −1 second"),
        new("clock.plus1","Clock","Clock +1 second"),
        new("clock.set","Clock","Set clock"),
        new("clock.reset","Clock","Reset clock to starting time"),
        new("clock.stoppage.toggle","Clock","Stoppage clock start / stop"),
        new("clock.stoppage.reset","Clock","Reset stoppage time"),
        new("clock.stoppage.plus30","Clock","Stoppage +30 seconds"),
        new("clock.stoppage.plus60","Clock","Stoppage +1 minute"),
        new("clock.stoppage.minus30","Clock","Stoppage −30 seconds"),
        new("period.next","Clock","Next period"),
        new("period.previous","Clock","Previous period"),
        new("football.playclock.toggle","Clock","Play clock start / stop"),
        new("football.playclock.reset","Clock","Reset play clock to starting time"),
        new("football.playclock.reset40","Clock","Play clock reset 40"),
        new("football.playclock.reset25","Clock","Play clock reset 25"),
        new("football.playclock.minus","Clock","Play clock −1 second"),
        new("football.playclock.plus","Clock","Play clock +1 second"),
        new("football.playclock.set","Clock","Set play clock"),
        new("timeoutclock.toggle","Clock","Timeout clock start / stop"),
        new("timeoutclock.reset","Clock","Timeout clock reset 1:00"),
        new("timeoutclock.minus10","Clock","Timeout clock −10 seconds"),
        new("timeoutclock.minus1","Clock","Timeout clock −1 second"),
        new("timeoutclock.plus1","Clock","Timeout clock +1 second"),
        new("timeoutclock.plus10","Clock","Timeout clock +10 seconds"),
        new("timeoutclock.set","Clock","Set timeout clock"),
        new("football.down.next","Football","Next down"),
        new("football.down.previous","Football","Previous down"),
        new("football.distance.minus","Football","Distance −1 yard"),
        new("football.distance.plus","Football","Distance +1 yard"),
        new("football.distance.normal","Football","Down line: yards to go"),
        new("football.distance.inches","Football","Down line: inches"),
        new("football.distance.goal","Football","Down line: goal"),
        new("football.distance.pat","Football","Down line: PAT"),
        new("football.distance.twopt","Football","Down line: 2 PT"),
        new("football.distance.none","Football","Down line: none"),
        new("football.ball.minus","Football","Ball spot −1 yard"),
        new("football.ball.plus","Football","Ball spot +1 yard"),
        new("football.ball.side","Football","Ball spot side (home / visitors)"),
        new("football.series.new","Football","New Series"),
        new("football.down.recall","Football","Recall Last Down"),
        new("penalty.toggle","Football","Flag down on / off"),
        new("output.publish","Output","Update Output (publish staged changes)"),
        new("output.live.toggle","Output","Live score & clocks on / off"),
        new("layout.previous","Output","Previous scorebug layout"),
        new("layout.next","Output","Next scorebug layout"),
        new("horn.play","General","Play the selected horn"),
        new("camera.left","Replay Booth","Select camera left"),
        new("camera.right","Replay Booth","Select camera right"),
        new("camera.up","Replay Booth","Select camera above"),
        new("camera.down","Replay Booth","Select camera below"),
        new("camera.enter","Replay Booth","Enlarge / restore selected camera"),
        new("camera.back","Replay Booth","Return to the camera wall"),
        new("replay.back","Replay Booth","Replay back 2 seconds"),
        new("replay.forward","Replay Booth","Replay forward 2 seconds"),
        new("replay.live","Replay Booth","Jump to the Live Edge"),
        new("replay.start","Replay Booth","Jump to the start of the replay"),
        new("replay.playpause","Replay Booth","Play / pause the replay"),
        new("basketball.foul.home","Basketball","Home foul"),
        new("basketball.foul.away","Basketball","Away foul"),
        new("basketball.shotclock.toggle","Basketball","Shot clock start / stop"),
        new("basketball.shotclock.reset","Basketball","Shot clock reset 24"),
        new("basketball.shotclock.14","Basketball","Shot clock reset 14"),
        new("basketball.shotclock.minus","Basketball","Shot clock −1 second"),
        new("basketball.shotclock.plus","Basketball","Shot clock +1 second"),
        new("basketball.shotclock.set","Basketball","Set shot clock"),
        new("baseball.ball","Baseball","Ball"),
        new("baseball.strike","Baseball","Strike"),
        new("baseball.foul","Baseball","Foul ball"),
        new("baseball.out","Baseball","Out"),
        new("baseball.hit.home","Baseball","Home hit"),
        new("baseball.hit.away","Baseball","Away hit"),
        new("soccer.yellow.home","Soccer","Home yellow card"),
        new("soccer.yellow.away","Soccer","Away yellow card"),
        new("soccer.red.home","Soccer","Home red card"),
        new("soccer.red.away","Soccer","Away red card"),
        new("soccer.shot.home","Soccer","Home shot"),
        new("soccer.shot.away","Soccer","Away shot"),
        new("soccer.corner.home","Soccer","Home corner"),
        new("soccer.corner.away","Soccer","Away corner"),
        new("global.undo","General","Undo last action")
    ];

    /// <summary>
    /// The actions worth showing for one sport: the console's shared buttons, the clocks and the
    /// output, plus that sport's own data. A baseball console never offers "Power play on / off",
    /// and a hockey one never offers downs, so the keybind list stays about the game in front of you.
    /// </summary>
    public static IReadOnlyList<ControlActionDefinition> ForSport(string? sportId,
        IEnumerable<int>? scoringOptions = null, IEnumerable<SportControl>? controls = null)
    {
        // The console builds score buttons and sport controls from the live profile, so the keybind
        // list must offer those same values — including custom +4/+7 and profile-only controls —
        // even though they are not in All.
        var actions = All.Concat(ScoreActions(scoringOptions)).Concat(SportControlActions(controls))
            .GroupBy(action => action.Id, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToArray();
        if (string.IsNullOrWhiteSpace(sportId)) return actions;
        return actions.Where(action => SportOf(action.Id) is not { } sport
            || string.Equals(sport, sportId, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    static IEnumerable<ControlActionDefinition> SportControlActions(IEnumerable<SportControl>? controls)
    {
        if (controls is null) yield break;
        foreach (var control in controls)
        {
            var group = GroupFor(control.Id);
            if (control.Kind == SportControlKind.Flag)
            {
                yield return new($"sport.{control.Id}.toggle", group, $"{control.Label} on / off");
                continue;
            }
            yield return new($"sport.{control.Id}.plus", group, $"{control.Label} +1");
            yield return new($"sport.{control.Id}.minus", group, $"{control.Label} −1");
        }
    }

    static IEnumerable<ControlActionDefinition> ScoreActions(IEnumerable<int>? values)
    {
        if (values is null) yield break;
        foreach (var value in values.Where(value => value > 0).Distinct().Order())
        {
            yield return new($"home.score.plus{value}", "Score", $"Home score +{value}");
            yield return new($"home.score.minus{value}", "Score", $"Home score −{value}");
            yield return new($"away.score.plus{value}", "Score", $"Away score +{value}");
            yield return new($"away.score.minus{value}", "Score", $"Away score −{value}");
        }
    }

    /// <summary>
    /// The sport an action belongs to, or null for the shared console. Two shapes exist: the fixed
    /// core actions start with the sport — "baseball.ball", "football.down.next" — and the sport
    /// data buttons are named "sport.hockey.powerplay.toggle", with the profile id in the middle.
    /// </summary>
    static string? SportOf(string id)
    {
        var parts = id.Split('.');
        if (parts.Length < 2) return null;
        if (string.Equals(parts[0], "sport", StringComparison.OrdinalIgnoreCase)) return parts[1];
        return SportDefinition.BuiltIns.Any(sport => string.Equals(sport.Id, parts[0], StringComparison.OrdinalIgnoreCase))
            ? parts[0]
            : null;
    }

    public static string LabelFor(string id) => All.FirstOrDefault(a => a.Id == id)?.Label ?? ScoreLabel(id) ?? id;

    /// <summary>Score buttons are built from a sport's scoring options, so names like +7 exist without an entry above.</summary>
    static string? ScoreLabel(string id)
    {
        foreach (var (prefix, team) in new[] { ("home.score.", "Home"), ("away.score.", "Away") })
        {
            if (!id.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var rest = id[prefix.Length..];
            if (rest.StartsWith("plus", StringComparison.Ordinal) && int.TryParse(rest[4..], out var plus)) return $"{team} score +{plus}";
            if (rest.StartsWith("minus", StringComparison.Ordinal) && int.TryParse(rest[5..], out var minus)) return $"{team} score −{minus}";
        }
        return null;
    }
}

public sealed class KeybindSettings
{
    /// <summary>0 is a file from before the broadcast desk shortcuts existed; Load migrates it once.</summary>
    public int Version { get; set; }

    public Dictionary<string, string> Bindings { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Each window's own shortcuts, keyed by the window scope id. A window that has never
    /// been edited still loads its defaults, so an untouched install is usable.</summary>
    public Dictionary<string, Dictionary<string, string>> Windows { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The bindings for one window, created empty on first use.</summary>
    public Dictionary<string, string> ForWindow(string? windowId)
    {
        var id = string.IsNullOrWhiteSpace(windowId) ? WindowKeys.Console : windowId;
        if (!Windows.TryGetValue(id, out var map) || map is null)
            Windows[id] = map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        return map;
    }

    public KeybindSettings Clone()
    {
        var copy = new KeybindSettings
        {
            Version = Version,
            Bindings = new Dictionary<string, string>(Bindings, StringComparer.OrdinalIgnoreCase)
        };
        foreach (var (window, map) in Windows)
            copy.Windows[window] = new Dictionary<string, string>(map ?? [], StringComparer.OrdinalIgnoreCase);
        return copy;
    }
}

public static class KeybindStore
{
    static readonly string FilePath = AppPaths.Combine("keybinds.json");

    // Shortcuts older builds installed on first run. Nobody chose these, so a file holding exactly
    // this set is treated as untouched and cleared; anything the operator changed is kept.
    static readonly (string Action, string Gesture)[] LegacyDefaults =
    [
        ("clock.toggle", "Space"),
        ("football.down.next", "F1"),
        ("football.down.previous", "F2"),
        ("output.publish", "F5"),
        ("global.undo", "Ctrl+Z")
    ];

    public static KeybindSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return Migrate(WithWindowDefaults(new KeybindSettings()));
            var stored = JsonSerializer.Deserialize<KeybindSettings>(File.ReadAllText(FilePath)) ?? new KeybindSettings();
            return Migrate(WithWindowDefaults(IsLegacyDefaults(stored) ? new KeybindSettings() : stored));
        }
        catch { return Migrate(WithWindowDefaults(new KeybindSettings())); }
    }

    static readonly string[] ReplaySwitchNewActions =
    [
        "rswitch.gototc", "rswitch.frameback", "rswitch.frameforward", "rswitch.loop",
        "rswitch.liveedge", "rswitch.slower", "rswitch.faster", "rswitch.speedreset"
    ];

    /// <summary>The fill C-L target shortcuts added in keybind file version 2.</summary>
    static readonly string[] FillTargetCToLActions =
    [
        "rswitch.targetC", "rswitch.targetD", "rswitch.targetE", "rswitch.targetF",
        "rswitch.targetG", "rswitch.targetH", "rswitch.targetI", "rswitch.targetJ",
        "rswitch.targetK", "rswitch.targetL",
        "cswitch.targetC", "cswitch.targetD", "cswitch.targetE", "cswitch.targetF",
        "cswitch.targetG", "cswitch.targetH", "cswitch.targetI", "cswitch.targetJ",
        "cswitch.targetK", "cswitch.targetL"
    ];

    /// <summary>Adds the broadcast desk shortcuts once to a keybind file written before they
    /// existed. A key the operator cleared after this version stays cleared because the saved
    /// Version is already current.</summary>
    static KeybindSettings Migrate(KeybindSettings settings)
    {
        const int currentVersion = 2;
        if (settings.Version < currentVersion)
        {
            var defaults = WindowKeys.Defaults();
            if (settings.Version < 1
                && settings.Windows.TryGetValue(WindowKeys.ReplaySwitch, out var replay) && replay is not null
                && defaults.TryGetValue(WindowKeys.ReplaySwitch, out var replayDefaults))
            {
                foreach (var id in ReplaySwitchNewActions)
                    if (!replay.ContainsKey(id) && replayDefaults.TryGetValue(id, out var gesture))
                        replay[id] = gesture;
            }
            if (settings.Version < 2)
            {
                foreach (var window in new[] { WindowKeys.ReplaySwitch, WindowKeys.CameraSwitch })
                {
                    if (!settings.Windows.TryGetValue(window, out var bindings) || bindings is null) continue;
                    if (!defaults.TryGetValue(window, out var windowDefaults)) continue;
                    var prefix = window == WindowKeys.ReplaySwitch ? "rswitch." : "cswitch.";
                    foreach (var id in FillTargetCToLActions.Where(id => id.StartsWith(prefix, StringComparison.Ordinal)))
                        if (!bindings.ContainsKey(id) && windowDefaults.TryGetValue(id, out var gesture))
                            bindings[id] = gesture;
                }
            }
            settings.Version = currentVersion;
        }
        return settings;
    }

    /// <summary>Fills in a window that has no entry yet. A window the operator deliberately cleared
    /// keeps its empty map, so "no key" is a real choice and is never reclaimed on the next start.</summary>
    static KeybindSettings WithWindowDefaults(KeybindSettings settings)
    {
        foreach (var (window, defaults) in WindowKeys.Defaults())
        {
            if (settings.Windows.ContainsKey(window)) continue;
            settings.Windows[window] = new Dictionary<string, string>(defaults, StringComparer.OrdinalIgnoreCase);
        }
        return settings;
    }

    static bool IsLegacyDefaults(KeybindSettings settings) =>
        settings.Bindings.Count == LegacyDefaults.Length &&
        LegacyDefaults.All(d => settings.Bindings.TryGetValue(d.Action, out var gesture)
            && string.Equals(gesture, d.Gesture, StringComparison.OrdinalIgnoreCase));

    public static void Save(KeybindSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, FilePath, true);
        _current = settings.Clone();
    }

    static KeybindSettings? _current;

    /// <summary>The settings every window reads on a keypress. Loaded once and refreshed on save so a
    /// window does not re-read the file for every keystroke.</summary>
    public static KeybindSettings Current => _current ??= Load();

    public static string ToText(Key key, ModifierKeys modifiers)
    {
        var text = "";
        if ((modifiers & ModifierKeys.Control) != 0) text += "Ctrl+";
        if ((modifiers & ModifierKeys.Shift) != 0) text += "Shift+";
        if ((modifiers & ModifierKeys.Alt) != 0) text += "Alt+";
        if ((modifiers & ModifierKeys.Windows) != 0) text += "Win+";
        return text + KeyName(key);
    }

    public static string KeyName(Key key) => key switch
    {
        >= Key.D0 and <= Key.D9 => ((int)key - (int)Key.D0).ToString(),
        Key.OemMinus => "-",
        Key.OemPlus => "=",
        Key.OemComma => ",",
        Key.OemPeriod => ".",
        Key.OemQuestion => "/",
        Key.OemSemicolon => ";",
        Key.OemQuotes => "'",
        Key.OemOpenBrackets => "[",
        Key.OemCloseBrackets => "]",
        Key.OemPipe => "\\",
        Key.OemTilde => "`",
        Key.Back => "Backspace",
        Key.Escape => "Esc",
        Key.Return => "Enter",
        _ => key.ToString()
    };

    public static bool TryParse(string text, out Key key, out ModifierKeys modifiers)
    {
        key = Key.None; modifiers = ModifierKeys.None;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i].ToLowerInvariant())
            {
                case "ctrl" or "control": modifiers |= ModifierKeys.Control; break;
                case "shift": modifiers |= ModifierKeys.Shift; break;
                case "alt": modifiers |= ModifierKeys.Alt; break;
                case "win" or "windows": modifiers |= ModifierKeys.Windows; break;
                default: return false;
            }
        }
        var name = parts[^1];
        if (name.Length == 1 && char.IsDigit(name[0])) { key = (Key)((int)Key.D0 + (name[0] - '0')); return true; }
        switch (name)
        {
            case "-": key = Key.OemMinus; return true;
            case "=": key = Key.OemPlus; return true;
            case ",": key = Key.OemComma; return true;
            case ".": key = Key.OemPeriod; return true;
            case "/": key = Key.OemQuestion; return true;
            case ";": key = Key.OemSemicolon; return true;
            case "'": key = Key.OemQuotes; return true;
            case "[": key = Key.OemOpenBrackets; return true;
            case "]": key = Key.OemCloseBrackets; return true;
            case "\\": key = Key.OemPipe; return true;
            case "`": key = Key.OemTilde; return true;
            case "Backspace": key = Key.Back; return true;
            case "Esc": key = Key.Escape; return true;
            case "Enter": key = Key.Return; return true;
        }
        if (string.Equals(name, "Space", StringComparison.OrdinalIgnoreCase)) { key = Key.Space; return true; }
        if (!Enum.TryParse<Key>(name, true, out var parsed)) return false;
        key = parsed;
        return true;
    }

    public static string? Match(KeybindSettings settings, Key key, ModifierKeys modifiers)
    {
        foreach (var (actionId, gesture) in settings.Bindings)
        {
            if (!TryParse(gesture, out var boundKey, out var boundModifiers)) continue;
            if (boundKey == key && boundModifiers == modifiers) return actionId;
        }
        return null;
    }

    /// <summary>The action one window has bound to this gesture, or null when the key is free.</summary>
    public static string? Match(KeybindSettings settings, string? windowId, Key key, ModifierKeys modifiers)
    {
        if (!settings.Windows.TryGetValue(windowId ?? WindowKeys.Console, out var bindings) || bindings is null) return null;
        foreach (var (actionId, gesture) in bindings)
        {
            if (!TryParse(gesture, out var boundKey, out var boundModifiers)) continue;
            if (boundKey == key && boundModifiers == modifiers) return actionId;
        }
        return null;
    }

    /// <summary>No shortcuts out of the box: every binding is the operator's own choice.</summary>
    public static KeybindSettings Defaults() => new() { Version = 2 };

}

/// <summary>
/// Runs one window's own shortcut list. It is attached to the window itself, so a binding only ever
/// fires while that window is in front, and never while the operator is typing in a field.
/// </summary>
public static class WindowKeybinds
{
    public static void Attach(Window window, string scopeId, Func<string, bool> run)
    {
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Handled) return;
            if (WindowKeys.Find(scopeId) is null) return;
            if (Keyboard.FocusedElement is TextBox) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            var action = KeybindStore.Match(KeybindStore.Current, scopeId, key, Keyboard.Modifiers);
            if (action is null) return;
            if (run(action)) e.Handled = true;
        };
    }
}
