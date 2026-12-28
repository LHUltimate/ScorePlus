using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scoreboard.Core;

/// <summary>Native network switcher a controller session can listen to.</summary>
public enum SwitcherNativeDevice
{
    None,
    BlackmagicAtem,
    GrassValley,
    /// <summary>Grass Valley K-Frame / X-Frame / XP-Frame over CPL on TCP 5000 (V16+/V18).</summary>
    KFrame
}

/// <summary>Which MIDI display protocol carries LED labels to a physical console.</summary>
public enum SwitcherMidiLabelFormat
{
    /// <summary>Pick X-Touch Xctl for X-Touch/Behringer devices, otherwise Mackie MCU.</summary>
    Auto,
    /// <summary>Behringer X-Touch / X-Touch Extender in Xctl (Ctrl) mode: SysEx LCD strips.</summary>
    XTouchXctl,
    /// <summary>Mackie MCU-style 7-character display strips over SysEx (best effort).</summary>
    MackieMcu
}

/// <summary>Who built the production switcher panel or console the operator attached.</summary>
public enum SwitcherVendor
{
    BlackmagicDesign,
    GrassValley,
    GenericMidi,
    Keyboard,
    GenericSerial
}

/// <summary>What kind of physical control a panel offers.</summary>
public enum SwitcherControlKind
{
    Button,
    Fader,
    Encoder
}

/// <summary>One physical button, fader or encoder on a switcher profile.</summary>
public sealed class SwitcherControl
{
    /// <summary>The stable control id a binding and an incoming event both use.</summary>
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public SwitcherControlKind Kind { get; set; }
    /// <summary>Zero-based row on the panel drawing. Buttons and faders may share a row.</summary>
    public int Row { get; set; }
    /// <summary>Zero-based column on the panel drawing.</summary>
    public int Column { get; set; }
    /// <summary>Lowest value reported by the control (usually 0).</summary>
    public double Min { get; set; }
    /// <summary>Highest value reported by the control (1 for buttons/faders, 127 for MIDI CC, 16383 for pitch bend).</summary>
    public double Max { get; set; } = 1;
    public string Hint { get; set; } = "";

    /// <summary>Converts a raw panel value (for example a MIDI CC 0..127) into 0..1.</summary>
    public double Normalize(double value)
    {
        var span = Max - Min;
        if (Math.Abs(span) < 0.0000001) return value >= 0.5 ? 1 : 0;
        return Math.Clamp((value - Min) / span, 0, 1);
    }

    public override string ToString() => Label.Length > 0 ? Label : Id;
}

/// <summary>One console/panel layout: every button and fader it carries plus ready-made bindings.</summary>
public sealed class SwitcherProfile
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public SwitcherVendor Vendor { get; set; }
    public string Description { get; set; } = "";
    public List<SwitcherControl> Controls { get; set; } = [];
    /// <summary>Bindings that make the panel useful the first time it is chosen.</summary>
    public List<SwitcherBinding> DefaultBindings { get; set; } = [];

    public SwitcherControl? Control(string? id) =>
        Controls.FirstOrDefault(control => string.Equals(control.Id, id, StringComparison.OrdinalIgnoreCase));

    public override string ToString() => Name;
}

/// <summary>Everything a bound button, fader or encoder can do in the program.</summary>
public enum SwitcherCommandKind
{
    None,
    /// <summary>Stage a camera in the preview (fills / Live Switch preview). Target is a camera number, name or slot.</summary>
    PreviewCamera,
    /// <summary>Take the camera already staged in preview.</summary>
    TakeCamera,
    /// <summary>Cut straight to a camera. With an empty target, cuts the staged camera ignoring the transition; with a target, skips preview entirely.</summary>
    CutCamera,
    /// <summary>Stage a layout for the preview display. Target is a layout index, id or name (empty steps forward).</summary>
    PreviewLayout,
    /// <summary>Publish the staged layout (Update Output).</summary>
    TakeLayout,
    /// <summary>T-bar/fader crossfade: blend live and preview layouts by fader position 0..1 when the transition is Fade; at 1 the take completes and the two layouts swap.</summary>
    CrossfadeLayout,
    /// <summary>Cut straight to a layout. With no target publishes the staged layout instantly; with a target, skips preview.</summary>
    CutLayout,
    /// <summary>Move the staged layout forward/back. Target or Value is the signed step (+1, -1).</summary>
    StepLayout,
    /// <summary>Alias of PreviewLayout kept for readable panels: select one specific layout to preview.</summary>
    SelectLayoutPreview,
    /// <summary>Choose the transition the next take uses. Target is a transition name.</summary>
    SetTransition,
    /// <summary>Set the transition length in seconds. Value is the seconds (a fader can sweep it with ScaleMax).</summary>
    SetTransitionSeconds,
    /// <summary>Run a saved macro. Target is a macro id, label or 1-based number.</summary>
    RunMacro,
    /// <summary>Update Output: publish the staged game values and layout.</summary>
    PublishOutput,
    /// <summary>Clear the staged preview without changing program.</summary>
    ClearPreview,
    /// <summary>Return the camera switch fills to the live output.</summary>
    ReturnToLive,
    /// <summary>Toggle preview/publish mode on the host (direct switching on or off).</summary>
    TogglePreviewMode,
    /// <summary>Push-to-talk: start/stop or toggle a talkback line (target is line 1, 2, 3 or a label).</summary>
    TalkbackToggle,
    TalkbackStart,
    TalkbackStop,
    /// <summary>Venue control: fire a light cue, black out lights, or set a device level 0..1.</summary>
    FireLightCue,
    LightingBlackout,
    SetDeviceLevel,
    /// <summary>Venue wayfinding/takeover: start a takeover, release one, fire a moment, play or stop a playlist.</summary>
    VenueTakeover,
    VenueReleaseTakeover,
    FireMoment,
    PlayPlaylist,
    StopPlaylist,
    /// <summary>Open any Control Room window by name (display-studio, show, live-switch, multiview, talkback, venue, ...).</summary>
    OpenWindow,
    /// <summary>Media and stream: put a clip on air, stop media, start or stop the stream.</summary>
    PlayClip,
    StopMedia,
    StreamStart,
    StreamStop,
    /// <summary>Step a Replay Switch fill further back from live by Value seconds (default 5) on each press.</summary>
    ReplayStepBack,
    /// <summary>Step the replay toward live by Value seconds (default 5) on each press.</summary>
    ReplayStepForward,
    /// <summary>Toggle replay play/pause in the Replay Booth or Replay Switch.</summary>
    ReplayPlayPause,
    /// <summary>Stop the replay and return to the live edge.</summary>
    ReplayReturnToLive,
    /// <summary>Move the replay playhead one frame back (older).</summary>
    ReplayFrameBack,
    /// <summary>Move the replay playhead one frame forward (toward live).</summary>
    ReplayFrameForward,
    /// <summary>Move the replay playhead one field (half a frame) back.</summary>
    ReplayFieldBack,
    /// <summary>Move the replay playhead one field (half a frame) forward.</summary>
    ReplayFieldForward,
    /// <summary>Set the replay mark-in at the current playhead.</summary>
    ReplayMarkIn,
    /// <summary>Set the replay mark-out at the current playhead.</summary>
    ReplayMarkOut,
    /// <summary>Jump the replay playhead to the older mark.</summary>
    ReplayPreviousMark,
    /// <summary>Jump the replay playhead to the newer mark.</summary>
    ReplayNextMark,
    /// <summary>Take the Replay Switch target fill to air.</summary>
    ReplayTake,
    /// <summary>Clear the on-air replay / Replay Switch fill.</summary>
    ReplayClear,
    /// <summary>Continuous jog/scrub axis: 0.5 is still, above 0.5 moves toward live, below 0.5 moves back.</summary>
    ReplayJog,
    /// <summary>Load the previous replay camera into the active replay desk.</summary>
    ReplayPreviousCamera,
    /// <summary>Load the next replay camera into the active replay desk.</summary>
    ReplayNextCamera,
    /// <summary>Load a camera into a Replay Switch fill. Target is the camera; Target2 is the fill letter/number.</summary>
    SetReplayCamera,
    /// <summary>Load a camera into a Camera Switch fill. Target is the camera; Target2 is the fill letter/number.</summary>
    SetCameraSwitchCamera,
    /// <summary>Change/take a layout state. Target is the state; Target2 is the layout (empty = preview/on-air display layout).</summary>
    SetLayoutState,
    /// <summary>Grass Valley K-Frame CPL: route a source to any bus or keyer. Target is the source; Target2 is the bus/keyer (PGM-A, ME1-B, ME2-K1).</summary>
    KFrameCrosspoint,
    /// <summary>Grass Valley K-Frame CPL: CUT a transition target (PGM, ME1..ME4 or a keyer such as ME1-K2).</summary>
    KFrameCut,
    /// <summary>Grass Valley K-Frame CPL: AUTO transition on a target (PGM, ME1..ME4 or a keyer).</summary>
    KFrameAuto,
    /// <summary>Grass Valley K-Frame CPL: play a frame macro by number (1-999).</summary>
    KFrameMacro,
    /// <summary>Grass Valley K-Frame CPL: stop a frame macro by number (1-999).</summary>
    KFrameMacroStop,
    /// <summary>Grass Valley K-Frame CPL: route a source to an AUX bus. Target is the AUX (1-96); Target2 is the source.</summary>
    KFrameAux,
    /// <summary>Grass Valley K-Frame CPL: recall an E-MEM register (0-999).</summary>
    KFrameEMem,
    /// <summary>Grass Valley K-Frame CPL: recall a panel memory register (1-99).</summary>
    KFramePanelMem
}

/// <summary>One binding: what a single control does.</summary>
public sealed class SwitcherBinding
{
    public string ControlId { get; set; } = "";
    public SwitcherCommandKind Command { get; set; } = SwitcherCommandKind.None;
    /// <summary>Usually a camera number/name, layout number/id/name, macro number/id/label or transition name.</summary>
    public string Target { get; set; } = "";
    public string Target2 { get; set; } = "";
    /// <summary>The text on the small LED/LCD display above the button (source mnemonic). Empty shows the control label.</summary>
    public string LedLabel { get; set; } = "";
    /// <summary>Fixed value for the command (for example a transition time in seconds, or a layout step).</summary>
    public double Value { get; set; }
    /// <summary>
    /// When true a Preview/Take command runs directly: PreviewCamera becomes CutCamera and PreviewLayout
    /// becomes CutLayout (skip preview); Take commands carry the flag so the host cuts without waiting.
    /// </summary>
    public bool BypassPreview { get; set; }
    /// <summary>Flips the control (fader 0 becomes 1, inverted buttons press on release).</summary>
    public bool Invert { get; set; }
    /// <summary>For a continuous fader command such as SetTransitionSeconds: fires on every movement.</summary>
    public bool Continuous { get; set; }
    /// <summary>Highest value a fader adds when the command uses a sweep (0 means the command ignores movement).</summary>
    public double ScaleMax { get; set; }

    public SwitcherBinding Copy() => new()
    {
        ControlId = ControlId, Command = Command, Target = Target, Target2 = Target2, LedLabel = LedLabel,
        Value = Value, BypassPreview = BypassPreview, Invert = Invert,
        Continuous = Continuous, ScaleMax = ScaleMax
    };

    public void Normalize()
    {
        ControlId = (ControlId ?? "").Trim();
        Target = (Target ?? "").Trim();
        Target2 = (Target2 ?? "").Trim();
        LedLabel = (LedLabel ?? "").Trim();
        if (LedLabel.Length > 24) LedLabel = LedLabel[..24];
        if (!Enum.IsDefined(Command)) Command = SwitcherCommandKind.None;
        if (!double.IsFinite(Value)) Value = 0;
        if (!double.IsFinite(ScaleMax) || ScaleMax < 0) ScaleMax = 0;
        if (Command is SwitcherCommandKind.SetTransitionSeconds or SwitcherCommandKind.SetDeviceLevel or SwitcherCommandKind.ReplayJog) Continuous = true;
        // A MIDI controller or HID axis is a fader sweep even when someone learned it raw.
        if ((ControlId.StartsWith("midi:cc:", StringComparison.OrdinalIgnoreCase)
                || ControlId.StartsWith("hid:axis:", StringComparison.OrdinalIgnoreCase))
            && Command is SwitcherCommandKind.SetTransitionSeconds or SwitcherCommandKind.SetDeviceLevel or SwitcherCommandKind.ReplayJog) Continuous = true;
    }

    public override string ToString() =>
        Command == SwitcherCommandKind.None ? "Not bound" : SwitcherCommands.Describe(this);
}

/// <summary>Human wording and metadata for every switcher command, shared by the editor and the status line.</summary>
public sealed record SwitcherCommandChoice(SwitcherCommandKind Kind, string Label, string TargetKind, string Hint,
    string Target2Kind = "")
{
    public override string ToString() => Label;
}

public static class SwitcherCommands
{
    public static IReadOnlyList<SwitcherCommandChoice> All { get; } =
    [
        new(SwitcherCommandKind.None, "Not bound", "", "This control does nothing"),
        new(SwitcherCommandKind.PreviewCamera, "Preview camera", "cameras", "Load a camera into the preview; TAKE puts it on air. With Bypass preview on, it cuts to the camera directly."),
        new(SwitcherCommandKind.TakeCamera, "Take previewed camera", "", "Take the camera staged in preview to program (plays the selected transition)"),
        new(SwitcherCommandKind.CutCamera, "Cut camera", "cameras", "Cut to a camera immediately. Leave the target empty to cut the staged camera; set a target to skip preview and load+take that camera"),
        new(SwitcherCommandKind.PreviewLayout, "Preview layout", "layouts", "Stage a layout for the preview display (or the next layout when the target is empty)"),
        new(SwitcherCommandKind.SelectLayoutPreview, "Select layout for preview", "layouts", "Stage one specific layout in the preview display"),
        new(SwitcherCommandKind.TakeLayout, "Take layout (Update Output)", "", "Publish the staged layout to air. On a fader or T-bar it acts as a live crossfade when the transition is Fade: both layouts blend with the lever, and at the top the take completes and live and preview swap"),
        new(SwitcherCommandKind.CrossfadeLayout, "Crossfade layouts (T-bar)", "", "Blend the live layout into the preview layout with a T-bar or fader when the transition is Fade; at the top the take completes and live and preview swap"),
        new(SwitcherCommandKind.CutLayout, "Cut layout", "layouts", "Publish a layout immediately. Empty target publishes the staged layout; a target loads and publishes that layout, skipping preview"),
        new(SwitcherCommandKind.StepLayout, "Step layout preview", "steps", "Move the staged layout forward (+1) or back (-1)"),
        new(SwitcherCommandKind.SetTransition, "Set transition", "transitions", "Choose the transition the next take uses"),
        new(SwitcherCommandKind.SetTransitionSeconds, "Set transition seconds", "seconds", "Set the transition length; a fader can sweep it continuously"),
        new(SwitcherCommandKind.RunMacro, "Run macro", "macros", "Run a saved macro from the show board"),
        new(SwitcherCommandKind.PublishOutput, "Update Output", "", "Publish the staged game values and layout"),
        new(SwitcherCommandKind.ClearPreview, "Clear preview", "", "Clear the staged camera or layout preview without changing program"),
        new(SwitcherCommandKind.ReturnToLive, "Return camera fills to live", "", "Clear the camera preview and return the fills to the live output"),
        new(SwitcherCommandKind.TogglePreviewMode, "Toggle direct mode", "", "Ask the host to switch between staged preview and direct takes"),
        new(SwitcherCommandKind.TalkbackToggle, "Talkback toggle", "talkback", "Toggle one talkback line (1, 2, 3 or a line name)"),
        new(SwitcherCommandKind.TalkbackStart, "Talkback start", "talkback", "Hold or press to open a talkback line"),
        new(SwitcherCommandKind.TalkbackStop, "Talkback stop", "talkback", "Close a talkback line"),
        new(SwitcherCommandKind.FireLightCue, "Fire light cue", "lights", "Run a saved light cue or venue moment by id, name or number"),
        new(SwitcherCommandKind.LightingBlackout, "Lighting blackout", "", "Turn every venue light off"),
        new(SwitcherCommandKind.SetDeviceLevel, "Set device level", "devices", "Send a venue device (OSC, MIDI, DMX, HTTP, serial) a level; a fader sweeps it 0..1"),
        new(SwitcherCommandKind.VenueTakeover, "Venue takeover", "takeovers", "Start a venue takeover by id or name (empty uses the default takeover)"),
        new(SwitcherCommandKind.VenueReleaseTakeover, "Release takeover", "", "Release the active venue takeover"),
        new(SwitcherCommandKind.FireMoment, "Fire venue moment", "moments", "Run a venue moment by id, name or number"),
        new(SwitcherCommandKind.PlayPlaylist, "Play wayfinding playlist", "playlists", "Start a venue playlist on its target display"),
        new(SwitcherCommandKind.StopPlaylist, "Stop playlist", "", "Stop the venue playlist"),
        new(SwitcherCommandKind.OpenWindow, "Open window", "windows", "Open any Control Room window (display-studio, content-studio, show, live-switch, live-clips, live-channel, replay-booth, multiview, talkback, venue, venue-control, graphics-output, animation-maker, transition-maker, switcher)"),
        new(SwitcherCommandKind.PlayClip, "Put clip on air", "clips", "Put a media library clip on air by name or id"),
        new(SwitcherCommandKind.StopMedia, "Stop media", "", "Stop the clip or replay on air"),
        new(SwitcherCommandKind.StreamStart, "Start stream", "", "Start the configured stream"),
        new(SwitcherCommandKind.StreamStop, "Stop stream", "", "Stop the configured stream"),
        new(SwitcherCommandKind.ReplayStepBack, "Step replay back", "", "Each press moves the Replay Switch fill further back from live by the step in seconds (default 5). Two presses = 10 s back, four presses = 20 s back."),
        new(SwitcherCommandKind.ReplayStepForward, "Step replay forward", "", "Move the replay playhead toward live by the step in seconds (default 5) toward the live edge."),
        new(SwitcherCommandKind.ReplayPlayPause, "Play / pause replay", "", "Toggle replay playback in the Replay Booth (and the active replay desk)"),
        new(SwitcherCommandKind.ReplayReturnToLive, "Stop replay / return to live", "", "Pause the replay and move to the live edge"),
        new(SwitcherCommandKind.ReplayFrameBack, "Replay one frame back", "", "Step the replay playhead back one frame (older)"),
        new(SwitcherCommandKind.ReplayFrameForward, "Replay one frame forward", "", "Step the replay playhead forward one frame (toward live)"),
        new(SwitcherCommandKind.ReplayFieldBack, "Replay one field back", "", "Step the replay playhead back one field (half a frame)"),
        new(SwitcherCommandKind.ReplayFieldForward, "Replay one field forward", "", "Step the replay playhead forward one field (half a frame)"),
        new(SwitcherCommandKind.ReplayMarkIn, "Replay mark IN", "", "Mark the current replay playhead as the in-point"),
        new(SwitcherCommandKind.ReplayMarkOut, "Replay mark OUT", "", "Mark the current replay playhead as the out-point"),
        new(SwitcherCommandKind.ReplayPreviousMark, "Jump to older replay mark", "", "Jump the replay playhead to the older mark"),
        new(SwitcherCommandKind.ReplayNextMark, "Jump to newer replay mark", "", "Jump the replay playhead to the newer mark"),
        new(SwitcherCommandKind.ReplayTake, "Replay Switch TAKE", "", "Take the Replay Switch target fill to air"),
        new(SwitcherCommandKind.ReplayClear, "Replay Switch CLEAR", "", "Clear the on-air replay and return to the published layout"),
        new(SwitcherCommandKind.ReplayJog, "Jog / scrub replay", "", "Continuous axis: center (0.5) is still, above 0.5 moves toward live, below 0.5 moves back. Sweep max sets the seconds per full deflection; use a fader or joystick axis."),
        new(SwitcherCommandKind.ReplayPreviousCamera, "Previous replay camera", "", "Load the previous replay camera on the Replay Booth / Replay Switch"),
        new(SwitcherCommandKind.ReplayNextCamera, "Next replay camera", "", "Load the next replay camera on the Replay Booth / Replay Switch"),
        new(SwitcherCommandKind.SetReplayCamera, "Replay camera", "cameras", "Load a camera into a Replay Switch fill (second target picks A–L; empty uses the fill on the desk)", "replay-fills"),
        new(SwitcherCommandKind.SetCameraSwitchCamera, "Camera Switch camera", "cameras", "Load a camera into a Camera Switch fill (second target picks A–L; empty uses the fill on the desk)", "camera-fills"),
        new(SwitcherCommandKind.SetLayoutState, "Change layout state", "layout-states", "Take a saved layout state on air (second target picks the layout; empty uses the display's layout)", "layouts"),
        new(SwitcherCommandKind.KFrameCrosspoint, "K-Frame crosspoint", "kframe-sources", "Route a source to a K-Frame bus or keyer: pick the source, then the bus/keyer (PGM-A, ME1-B, ME2-K1) as the second target"),
        new(SwitcherCommandKind.KFrameCut, "K-Frame CUT", "kframe-transitions", "Cut on the K-Frame target: PGM or ME1..ME4, or a keyer such as ME1-K2", ""),
        new(SwitcherCommandKind.KFrameAuto, "K-Frame AUTO", "kframe-transitions", "Run an AUTO transition on the K-Frame target: PGM or ME1..ME4, or a keyer", ""),
        new(SwitcherCommandKind.KFrameMacro, "K-Frame macro play", "kframe-macros", "Play a macro stored on the K-Frame (macro number 1-999)"),
        new(SwitcherCommandKind.KFrameMacroStop, "K-Frame macro stop", "kframe-macros", "Stop a macro stored on the K-Frame (macro number 1-999)"),
        new(SwitcherCommandKind.KFrameAux, "K-Frame AUX route", "kframe-aux", "Route a source to a K-Frame AUX bus: pick the AUX (1-96), then the source as the second target", "kframe-sources"),
        new(SwitcherCommandKind.KFrameEMem, "K-Frame E-MEM recall", "", "Recall a K-Frame E-MEM register (0-999)"),
        new(SwitcherCommandKind.KFramePanelMem, "K-Frame panel memory recall", "", "Recall a K-Frame panel memory register (1-99)")
    ];

    public static SwitcherCommandChoice Info(SwitcherCommandKind kind) =>
        All.FirstOrDefault(choice => choice.Kind == kind) ?? All[0];

    public static string Label(SwitcherCommandKind kind) => Info(kind).Label;

    public static string Describe(SwitcherBinding binding)
    {
        if (binding.Command == SwitcherCommandKind.None) return "Not bound";
        var text = Label(binding.Command);
        var target = binding.Target.Length > 0 ? binding.Target : "";
        if (target.Length > 0) text += $" · {target}";
        if (binding.Target2.Length > 0) text += $" · {binding.Target2}";
        if (binding.LedLabel.Length > 0) text = $"[{binding.LedLabel}] " + text;
        if (binding.Command == SwitcherCommandKind.SetTransitionSeconds && binding.ScaleMax > 0)
            text += $" ({binding.ScaleMax:0.##} s sweep)";
        if (binding.Command is SwitcherCommandKind.ReplayStepBack or SwitcherCommandKind.ReplayStepForward)
            text += $" ({(binding.Value > 0 ? binding.Value : 5):0.##} s per press)";
        if (binding.Command == SwitcherCommandKind.ReplayJog && binding.ScaleMax > 0)
            text += $" ({binding.ScaleMax:0.##} s sweep)";
        if (binding.BypassPreview) text += " · direct (skip preview)";
        if (binding.Invert) text += " · inverted";
        return text;
    }
}

/// <summary>One action produced by a control press, ready for the host to run.</summary>
public sealed class SwitcherActionRequest
{
    public SwitcherCommandKind Command { get; set; }
    public string Target { get; set; } = "";
    public string Target2 { get; set; } = "";
    public double Value { get; set; }
    /// <summary>True when the host must bypass preview and publish/cut directly.</summary>
    public bool BypassPreview { get; set; }
    public string ControlId { get; set; } = "";
    public string Source { get; set; } = "";
    public SwitcherBinding? Binding { get; set; }

    public override string ToString() => SwitcherCommands.Label(Command)
        + (Target.Length > 0 ? $" · {Target}" : "")
        + (BypassPreview ? " · direct" : "");
}

/// <summary>Everything the switcher console remembers between launches (production-switcher.json).</summary>
public sealed class SwitcherConsoleDocument
{
    public string ActiveProfileId { get; set; } = "blackmagic-atem-mini";
    public List<SwitcherBinding> Bindings { get; set; } = [];

    /// <summary>Open the MIDI input(s) through DeviceHub (works with MIDI pads, faders and Stream Deck MIDI).</summary>
    public bool EnableMidi { get; set; } = true;
    /// <summary>Legacy free-text MIDI device note kept so older production-switcher.json files still load.</summary>
    public string MidiDevice { get; set; } = "";
    /// <summary>-1 listens to every MIDI input on this machine; 0..n opens one winmm input device by index.</summary>
    public int MidiDeviceIndex { get; set; } = -1;

    /// <summary>Listen on a TCP port for the simple line protocol (BUTTON / FADER / PAD / KEY).</summary>
    public bool EnableNetwork { get; set; }
    public int NetworkPort { get; set; } = 8795;

    /// <summary>Read panel events from a serial port (USB-serial control panels and adapters).</summary>
    public bool EnableSerial { get; set; }
    public string SerialPort { get; set; } = "";
    public int BaudRate { get; set; } = 9600;

    /// <summary>Native network switcher to connect to (ATEM UDP 9910, Grass Valley GVG-100 TCP 12345 or K-Frame CPL TCP 5000).</summary>
    public SwitcherNativeDevice NativeDevice { get; set; } = SwitcherNativeDevice.None;
    /// <summary>IP address or host name of the native network switcher.</summary>
    public string NativeHost { get; set; } = "";
    /// <summary>Native network port; 0 uses the protocol default (ATEM 9910, Grass Valley 12345, K-Frame 5000).</summary>
    public int NativePort { get; set; }

    /// <summary>Send every LED label to the connected hardware: LABEL lines to line-protocol and
    /// serial panels, and input source names to an ATEM switcher.</summary>
    public bool LabelOutput { get; set; } = true;

    /// <summary>Use connected Elgato Stream Deck panels directly over USB HID: keys run bindings
    /// and their LCD keys show the LED labels, with no Stream Deck software needed.</summary>
    public bool EnableStreamDeck { get; set; } = true;

    /// <summary>Use connected Loupedeck-type control surfaces (Loupedeck Live/Live S/CT, Razer
    /// Stream Controller) directly over USB: buttons run bindings and their LEDs light, with no
    /// vendor software needed.</summary>
    public bool EnableLoupedeck { get; set; } = true;

    /// <summary>Optional network address of a Loupedeck panel on old 0.1.x network firmware
    /// (for example "100.127.1.1" or "ws://host:port"). Empty finds panels automatically.</summary>
    public string LoupedeckHost { get; set; } = "";
    /// <summary>Screen brightness for connected Loupedeck panels: 0 = screens off, 1 = full.</summary>
    public double LoupedeckBrightness { get; set; } = 1.0;
    /// <summary>Pulse the vibration motor when a Loupedeck button is pressed.</summary>
    public bool LoupedeckVibration { get; set; } = true;

    /// <summary>Use generic USB HID button boxes, gamepads and joysticks (buttons and axes) as
    /// switcher controls. Stream Deck, Loupedeck and mice/keyboards are handled elsewhere.</summary>
    public bool EnableUsbHid { get; set; } = true;

    /// <summary>Catch bound keyboard keys from any ScorePlus window in front (while no text field has
    /// focus), so keyboard-class button panels such as X-Keys boxes work without focusing the console.</summary>
    public bool EnableGlobalKeys { get; set; } = true;

    /// <summary>MIDI output device index that shows LED labels on its LCD strips; -1 turns it off.</summary>
    public int MidiLabelDeviceIndex { get; set; } = -1;
    /// <summary>MIDI label display protocol; Auto chooses X-Touch Xctl or Mackie MCU from the device name.</summary>
    public SwitcherMidiLabelFormat MidiLabelFormat { get; set; } = SwitcherMidiLabelFormat.Auto;
    /// <summary>Light the pad and button LEDs on a MIDI panel for the active controls (the live and
    /// preview cameras and the live layout) so a Launchpad, APC Mini or nanoKONTROL is not dark.</summary>
    public bool EnableMidiLights { get; set; } = true;
    /// <summary>MIDI output device index that lights pad and button LEDs; -1 = auto (the MIDI label
    /// device when set, otherwise the first MIDI output on this machine).</summary>
    public int MidiLedDeviceIndex { get; set; } = -1;

    public double TransitionSeconds { get; set; } = 0.5;

    public SwitcherProfile Profile => SwitcherProfiles.Find(ActiveProfileId);

    public void Normalize()
    {
        if (SwitcherProfiles.Find(string.IsNullOrWhiteSpace(ActiveProfileId) ? null : ActiveProfileId) is null
            || string.IsNullOrWhiteSpace(ActiveProfileId))
            ActiveProfileId = SwitcherProfiles.All[0].Id;
        ActiveProfileId = SwitcherProfiles.Find(ActiveProfileId).Id;
        Bindings ??= [];
        var kept = new List<SwitcherBinding>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Later rows win so a hand-edited duplicate does not fire twice; blank control ids are dropped.
        foreach (var binding in Bindings.Where(item => item is not null).Reverse())
        {
            if (binding is null) continue;
            binding.Normalize();
            if (binding.ControlId.Length == 0) continue;
            if (!seen.Add(binding.ControlId)) continue;
            kept.Add(binding);
        }
        kept.Reverse();
        Bindings = kept;
        NetworkPort = NetworkPort is > 0 and <= 65535 ? NetworkPort : 8795;
        if (!double.IsFinite(TransitionSeconds)) TransitionSeconds = 0.5;
        TransitionSeconds = Math.Clamp(TransitionSeconds, 0, 5);
        BaudRate = BaudRate is >= 300 and <= 921600 ? BaudRate : 9600;
        SerialPort = (SerialPort ?? "").Trim();
        MidiDevice = (MidiDevice ?? "").Trim();
        MidiDeviceIndex = Math.Clamp(MidiDeviceIndex, -1, 63);
        if (!Enum.IsDefined(NativeDevice)) NativeDevice = SwitcherNativeDevice.None;
        NativeHost = (NativeHost ?? "").Trim();
        NativePort = NativePort is > 0 and <= 65535 ? NativePort : 0;
        MidiLabelDeviceIndex = Math.Clamp(MidiLabelDeviceIndex, -1, 63);
        if (!Enum.IsDefined(MidiLabelFormat)) MidiLabelFormat = SwitcherMidiLabelFormat.Auto;
        MidiLedDeviceIndex = Math.Clamp(MidiLedDeviceIndex, -1, 63);
        LoupedeckHost = (LoupedeckHost ?? "").Trim();
        if (!double.IsFinite(LoupedeckBrightness)) LoupedeckBrightness = 1.0;
        LoupedeckBrightness = Math.Clamp(LoupedeckBrightness, 0, 1);
    }

    public SwitcherBinding? BindingFor(string? controlId) =>
        Bindings.FirstOrDefault(binding => string.Equals(binding.ControlId, controlId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Adds or replaces the binding for one control, keeping the list order stable.</summary>
    public SwitcherBinding Bind(string controlId)
    {
        var binding = BindingFor(controlId);
        if (binding is not null) return binding;
        binding = new SwitcherBinding { ControlId = controlId };
        Bindings.Add(binding);
        return binding;
    }

    public SwitcherConsoleDocument Copy()
    {
        var copy = new SwitcherConsoleDocument
        {
            ActiveProfileId = ActiveProfileId,
            Bindings = Bindings.Select(binding => binding.Copy()).ToList(),
            EnableMidi = EnableMidi, MidiDevice = MidiDevice, MidiDeviceIndex = MidiDeviceIndex,
            EnableNetwork = EnableNetwork, NetworkPort = NetworkPort,
            EnableSerial = EnableSerial, SerialPort = SerialPort, BaudRate = BaudRate,
            NativeDevice = NativeDevice, NativeHost = NativeHost, NativePort = NativePort,
            LabelOutput = LabelOutput, EnableStreamDeck = EnableStreamDeck, EnableLoupedeck = EnableLoupedeck,
            LoupedeckHost = LoupedeckHost, LoupedeckBrightness = LoupedeckBrightness,
            LoupedeckVibration = LoupedeckVibration,
            EnableUsbHid = EnableUsbHid, EnableGlobalKeys = EnableGlobalKeys,
            MidiLabelDeviceIndex = MidiLabelDeviceIndex, MidiLabelFormat = MidiLabelFormat,
            EnableMidiLights = EnableMidiLights, MidiLedDeviceIndex = MidiLedDeviceIndex,
            TransitionSeconds = TransitionSeconds
        };
        return copy;
    }
}

/// <summary>Built-in switcher panels and their factory bindings.</summary>
public static class SwitcherProfiles
{
    static SwitcherControl Button(string id, string label, int row, int column, string hint = "") =>
        new() { Id = id, Label = label, Kind = SwitcherControlKind.Button, Row = row, Column = column, Min = 0, Max = 1, Hint = hint };

    static SwitcherControl Fader(string id, string label, int row, int column, string hint = "") =>
        new() { Id = id, Label = label, Kind = SwitcherControlKind.Fader, Row = row, Column = column, Min = 0, Max = 1, Hint = hint };

    static SwitcherControl Encoder(string id, string label, int row, int column, string hint = "") =>
        new() { Id = id, Label = label, Kind = SwitcherControlKind.Encoder, Row = row, Column = column, Min = 0, Max = 1, Hint = hint };

    static SwitcherBinding Bind(string controlId, SwitcherCommandKind command, string target = "",
        bool bypass = false, double value = 0, double scaleMax = 0, string target2 = "") =>
        new() { ControlId = controlId, Command = command, Target = target, Target2 = target2, BypassPreview = bypass, Value = value, ScaleMax = scaleMax };

    static SwitcherProfile BlackmagicMini()
    {
        var profile = new SwitcherProfile
        {
            Id = "blackmagic-atem-mini",
            Name = "Blackmagic Design · ATEM Mini",
            Vendor = SwitcherVendor.BlackmagicDesign,
            Description = "Four HDMI inputs with CUT/AUTO, FTB, DSK and the T-bar fader, plus four macro keys. The panel layout matches the ATEM Mini front edge. Buttons and the T-bar can be bound to any ScorePlus action."
        };
        for (var input = 1; input <= 4; input++)
        {
            var id = $"input-{input}";
            profile.Controls.Add(Button(id, $"INPUT {input}", 0, input - 1, $"ATEM Mini input {input} (preview camera {input})"));
            profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.PreviewCamera, input.ToString(CultureInfo.InvariantCulture)));
        }
        profile.Controls.Add(Button("cut", "CUT", 1, 0, "Take the previewed camera with no transition"));
        profile.Controls.Add(Button("auto", "AUTO", 1, 1, "Take the previewed camera with the selected transition"));
        profile.Controls.Add(Button("ftb", "FTB", 1, 2, "Fade to black / clear the preview"));
        profile.Controls.Add(Button("dsk", "DSK", 1, 3, "Publish the staged layout / graphic"));
        profile.DefaultBindings.Add(Bind("cut", SwitcherCommandKind.CutCamera, "", bypass: true));
        profile.DefaultBindings.Add(Bind("auto", SwitcherCommandKind.TakeCamera));
        profile.DefaultBindings.Add(Bind("ftb", SwitcherCommandKind.ClearPreview));
        profile.DefaultBindings.Add(Bind("dsk", SwitcherCommandKind.TakeLayout));
        profile.Controls.Add(Fader("tbar", "T-BAR", 2, 0, "Transition lever: push past half to take the previewed camera"));
        profile.Controls.Add(Fader("audio-1", "TRANS SEC", 2, 1, "Sweeps the transition time 0–5 seconds"));
        profile.Controls.Add(Fader("audio-2", "MACRO LEVEL", 2, 2, "Unbound by default"));
        profile.DefaultBindings.Add(Bind("tbar", SwitcherCommandKind.TakeCamera));
        profile.DefaultBindings.Add(Bind("audio-1", SwitcherCommandKind.SetTransitionSeconds, scaleMax: 5));
        for (var macro = 1; macro <= 4; macro++)
        {
            var id = $"macro-{macro}";
            profile.Controls.Add(Button(id, $"MACRO {macro}", 3, macro - 1, $"Run macro {macro}"));
            profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.RunMacro, macro.ToString(CultureInfo.InvariantCulture)));
        }
        return profile;
    }

    static SwitcherProfile BlackmagicExtreme()
    {
        var profile = new SwitcherProfile
        {
            Id = "blackmagic-atem-extreme",
            Name = "Blackmagic Design · ATEM Mini Extreme / Television Studio",
            Vendor = SwitcherVendor.BlackmagicDesign,
            Description = "Eight source inputs with CUT/AUTO, FTB, DSK, the T-bar fader, four audio faders and six macro keys. Use it for an ATEM Mini Extreme, ATEM Television Studio HD or any eight-input Blackmagic switcher panel."
        };
        for (var input = 1; input <= 8; input++)
        {
            var id = $"input-{input}";
            profile.Controls.Add(Button(id, $"INPUT {input}", 0, input - 1, $"Source input {input} (preview camera {input})"));
            profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.PreviewCamera, input.ToString(CultureInfo.InvariantCulture)));
        }
        profile.Controls.Add(Button("cut", "CUT", 1, 0));
        profile.Controls.Add(Button("auto", "AUTO", 1, 1));
        profile.Controls.Add(Button("ftb", "FTB", 1, 2));
        profile.Controls.Add(Button("dsk", "DSK", 1, 3));
        profile.Controls.Add(Button("next-layout", "LAYOUT +", 1, 4, "Preview the next layout"));
        profile.Controls.Add(Button("prev-layout", "LAYOUT −", 1, 5, "Preview the previous layout"));
        profile.DefaultBindings.Add(Bind("cut", SwitcherCommandKind.CutCamera, "", bypass: true));
        profile.DefaultBindings.Add(Bind("auto", SwitcherCommandKind.TakeCamera));
        profile.DefaultBindings.Add(Bind("ftb", SwitcherCommandKind.ClearPreview));
        profile.DefaultBindings.Add(Bind("dsk", SwitcherCommandKind.TakeLayout));
        profile.DefaultBindings.Add(Bind("next-layout", SwitcherCommandKind.StepLayout, "+1"));
        profile.DefaultBindings.Add(Bind("prev-layout", SwitcherCommandKind.StepLayout, "-1"));
        profile.Controls.Add(Fader("tbar", "T-BAR", 2, 0));
        profile.Controls.Add(Fader("audio-1", "TRANS SEC", 2, 1, "Sweeps the transition time 0–5 seconds"));
        profile.Controls.Add(Fader("audio-2", "AUDIO 3", 2, 2));
        profile.Controls.Add(Fader("audio-3", "AUDIO 4", 2, 3));
        profile.Controls.Add(Fader("audio-4", "LAYOUT SWEEP", 2, 4, "Unbound by default"));
        profile.DefaultBindings.Add(Bind("tbar", SwitcherCommandKind.TakeCamera));
        profile.DefaultBindings.Add(Bind("audio-1", SwitcherCommandKind.SetTransitionSeconds, scaleMax: 5));
        for (var macro = 1; macro <= 6; macro++)
        {
            var id = $"macro-{macro}";
            profile.Controls.Add(Button(id, $"MACRO {macro}", 3, macro - 1));
            profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.RunMacro, macro.ToString(CultureInfo.InvariantCulture)));
        }
        return profile;
    }

    static SwitcherProfile GrassValleyKarrera()
    {
        var profile = new SwitcherProfile
        {
            Id = "grass-valley-karrera",
            Name = "Grass Valley · Karrera / Kayenne",
            Vendor = SwitcherVendor.GrassValley,
            Description = "A Grass Valley control panel row: twelve source buttons, transition controls, a T-bar, and macro/GPU keys. Bind any button or fader to a ScorePlus camera, layout, transition or macro."
        };
        for (var source = 1; source <= 12; source++)
        {
            var id = $"src-{source}";
            profile.Controls.Add(Button(id, $"{source}", 0, source - 1, $"Grass Valley source button {source} (preview camera {source})"));
            profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.PreviewCamera, source.ToString(CultureInfo.InvariantCulture)));
        }
        profile.Controls.Add(Button("cut", "CUT", 1, 0));
        profile.Controls.Add(Button("auto", "AUTO", 1, 1));
        profile.Controls.Add(Button("ftb", "FTB", 1, 2));
        profile.Controls.Add(Button("next-layout", "LAYOUT +", 1, 3));
        profile.Controls.Add(Button("prev-layout", "LAYOUT −", 1, 4));
        profile.Controls.Add(Button("take-layout", "ON AIR", 1, 5));
        profile.DefaultBindings.Add(Bind("cut", SwitcherCommandKind.CutCamera, "", bypass: true));
        profile.DefaultBindings.Add(Bind("auto", SwitcherCommandKind.TakeCamera));
        profile.DefaultBindings.Add(Bind("ftb", SwitcherCommandKind.ClearPreview));
        profile.DefaultBindings.Add(Bind("next-layout", SwitcherCommandKind.StepLayout, "+1"));
        profile.DefaultBindings.Add(Bind("prev-layout", SwitcherCommandKind.StepLayout, "-1"));
        profile.DefaultBindings.Add(Bind("take-layout", SwitcherCommandKind.TakeLayout));
        profile.Controls.Add(Fader("tbar", "T-BAR", 2, 0));
        profile.Controls.Add(Fader("trans-dur", "TRANS SEC", 2, 1, "Sweeps the transition time 0–5 seconds"));
        profile.Controls.Add(Fader("macro-fader", "MACRO SWEEP", 2, 2));
        profile.DefaultBindings.Add(Bind("tbar", SwitcherCommandKind.TakeCamera));
        profile.DefaultBindings.Add(Bind("trans-dur", SwitcherCommandKind.SetTransitionSeconds, scaleMax: 5));
        for (var macro = 1; macro <= 6; macro++)
        {
            var id = $"macro-{macro}";
            profile.Controls.Add(Button(id, $"PM {macro}", 3, macro - 1, $"Grass Valley macro key {macro}"));
            profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.RunMacro, macro.ToString(CultureInfo.InvariantCulture)));
        }
        return profile;
    }

    static SwitcherProfile GrassValleyKarreraFrame()
    {
        var profile = new SwitcherProfile
        {
            Id = "grass-valley-karrera-frame",
            Name = "Grass Valley · Karrera frame (CPL)",
            Vendor = SwitcherVendor.GrassValley,
            Description = "A Grass Valley Karrera panel wired straight to a K-Frame / X-Frame / XP-Frame over CPL (native device K-Frame, TCP 5000): source buttons route sources to the PGM bus, CUT/AUTO drive the PGM engine, and PM keys play frame macros. Every binding sends frame commands; the real Karrera panel can stay connected at the same time."
        };
        for (var source = 1; source <= 12; source++)
        {
            var id = $"src-{source}";
            profile.Controls.Add(Button(id, $"{source}", 0, source - 1, $"Route source {source} to the K-Frame PGM A bus"));
            profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.KFrameCrosspoint, source.ToString(CultureInfo.InvariantCulture), target2: "PGM-A"));
        }
        profile.Controls.Add(Button("cut", "CUT", 1, 0));
        profile.Controls.Add(Button("auto", "AUTO", 1, 1));
        profile.Controls.Add(Button("ftb", "FTB", 1, 2));
        profile.Controls.Add(Button("next-layout", "LAYOUT +", 1, 3));
        profile.Controls.Add(Button("prev-layout", "LAYOUT −", 1, 4));
        profile.Controls.Add(Button("take-layout", "ON AIR", 1, 5));
        profile.DefaultBindings.Add(Bind("cut", SwitcherCommandKind.KFrameCut, "PGM"));
        profile.DefaultBindings.Add(Bind("auto", SwitcherCommandKind.KFrameAuto, "PGM"));
        profile.Controls.Add(Fader("tbar", "T-BAR", 2, 0));
        profile.Controls.Add(Fader("trans-dur", "TRANS SEC", 2, 1, "Sweeps ScorePlus transition time 0–5 seconds"));
        profile.DefaultBindings.Add(Bind("trans-dur", SwitcherCommandKind.SetTransitionSeconds, scaleMax: 5));
        for (var macro = 1; macro <= 6; macro++)
        {
            var id = $"macro-{macro}";
            profile.Controls.Add(Button(id, $"PM {macro}", 3, macro - 1, $"Play K-Frame macro {macro}"));
            profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.KFrameMacro, macro.ToString(CultureInfo.InvariantCulture)));
        }
        for (var register = 1; register <= 4; register++)
        {
            var id = $"emem-{register}";
            profile.Controls.Add(Button(id, $"E-MEM {register}", 4, register - 1, $"Recall K-Frame E-MEM register {register}"));
            profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.KFrameEMem, register.ToString(CultureInfo.InvariantCulture)));
        }
        return profile;
    }

    static SwitcherProfile GrassValleyLever()
    {
        var profile = new SwitcherProfile
        {
            Id = "grass-valley-lever",
            Name = "Grass Valley · Lever / compact panel",
            Vendor = SwitcherVendor.GrassValley,
            Description = "A compact lever-style control head: six source buttons, cut/auto, a T-bar and two macro keys. Typical of Grass Valley lever arms and small control heads wired over serial or network."
        };
        for (var source = 1; source <= 6; source++)
        {
            var id = $"src-{source}";
            profile.Controls.Add(Button(id, $"{source}", 0, source - 1));
            profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.PreviewCamera, source.ToString(CultureInfo.InvariantCulture)));
        }
        profile.Controls.Add(Button("cut", "CUT", 1, 0));
        profile.Controls.Add(Button("auto", "AUTO", 1, 1));
        profile.DefaultBindings.Add(Bind("cut", SwitcherCommandKind.CutCamera, "", bypass: true));
        profile.DefaultBindings.Add(Bind("auto", SwitcherCommandKind.TakeCamera));
        profile.Controls.Add(Fader("tbar", "T-BAR", 2, 0));
        profile.Controls.Add(Fader("trans-dur", "TRANS SEC", 2, 1, "Sweeps the transition time 0–5 seconds"));
        profile.DefaultBindings.Add(Bind("tbar", SwitcherCommandKind.TakeCamera));
        profile.DefaultBindings.Add(Bind("trans-dur", SwitcherCommandKind.SetTransitionSeconds, scaleMax: 5));
        profile.Controls.Add(Button("macro-1", "MACRO 1", 3, 0));
        profile.Controls.Add(Button("macro-2", "MACRO 2", 3, 1));
        profile.DefaultBindings.Add(Bind("macro-1", SwitcherCommandKind.RunMacro, "1"));
        profile.DefaultBindings.Add(Bind("macro-2", SwitcherCommandKind.RunMacro, "2"));
        return profile;
    }

    static SwitcherProfile GenericMidi()
    {
        var profile = new SwitcherProfile
        {
            Id = "generic-midi",
            Name = "Generic MIDI panel · pads + two faders",
            Vendor = SwitcherVendor.GenericMidi,
            Description = "Any MIDI control surface: eight pads on notes 36–43, a T-bar fader on CC 7 and a transition fader on CC 1. Also handles Stream Deck MIDI, X-Touch and similar USB controllers."
        };
        for (var pad = 1; pad <= 8; pad++)
        {
            var id = $"midi:note:{35 + pad}";
            profile.Controls.Add(Button(id, $"PAD {pad}", 0, pad - 1, $"MIDI note {35 + pad} on channel 1"));
            profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.PreviewCamera, pad.ToString(CultureInfo.InvariantCulture)));
        }
        profile.Controls.Add(Button("midi:note:46", "TAKE", 1, 0, "MIDI note 46"));
        profile.Controls.Add(Button("midi:note:47", "CUT", 1, 1, "MIDI note 47"));
        profile.Controls.Add(Button("midi:note:48", "CLEAR", 1, 2, "MIDI note 48"));
        profile.Controls.Add(Button("midi:note:49", "OUTPUT", 1, 3, "MIDI note 49"));
        profile.Controls.Add(Button("midi:note:50", "MACRO 1", 1, 4, "MIDI note 50"));
        profile.Controls.Add(Button("midi:note:51", "MACRO 2", 1, 5, "MIDI note 51"));
        profile.DefaultBindings.Add(Bind("midi:note:46", SwitcherCommandKind.TakeCamera));
        profile.DefaultBindings.Add(Bind("midi:note:47", SwitcherCommandKind.CutCamera, "", bypass: true));
        profile.DefaultBindings.Add(Bind("midi:note:48", SwitcherCommandKind.ClearPreview));
        profile.DefaultBindings.Add(Bind("midi:note:49", SwitcherCommandKind.PublishOutput));
        profile.DefaultBindings.Add(Bind("midi:note:50", SwitcherCommandKind.RunMacro, "1"));
        profile.DefaultBindings.Add(Bind("midi:note:51", SwitcherCommandKind.RunMacro, "2"));
        profile.Controls.Add(Fader("midi:cc:7", "CC 7 · T-BAR", 2, 0, "MIDI controller 7 (0–127)"));
        profile.Controls.Add(Fader("midi:cc:1", "CC 1 · TRANS SEC", 2, 1, "MIDI controller 1 sweeps the transition seconds"));
        profile.DefaultBindings.Add(Bind("midi:cc:7", SwitcherCommandKind.TakeCamera));
        profile.DefaultBindings.Add(Bind("midi:cc:1", SwitcherCommandKind.SetTransitionSeconds, scaleMax: 5));
        return profile;
    }

    static SwitcherProfile StreamDeckUsbProfile()
    {
        var profile = new SwitcherProfile
        {
            Id = "stream-deck-usb",
            Name = "Elgato Stream Deck · USB HID",
            Vendor = SwitcherVendor.GenericMidi,
            Description = "A connected Stream Deck over USB HID (no Stream Deck software needed): the first 15 keys preview cameras, run cut/auto/clear, step layouts and run macros. The key screens show each binding's LED label. A Stream Deck XL shows the same labels on its keys; keys above 15 stay available for Learn."
        };
        for (var key = 1; key <= 15; key++)
        {
            var id = $"deck:key:{key}";
            profile.Controls.Add(Button(id, $"KEY {key}", (key - 1) / 5, (key - 1) % 5, $"Stream Deck key {key}"));
            if (key <= 8) profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.PreviewCamera, key.ToString(CultureInfo.InvariantCulture)));
            else if (key == 9) profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.CutCamera, "", true));
            else if (key == 10) profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.TakeCamera));
            else if (key == 11) profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.ClearPreview));
            else if (key == 12) profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.StepLayout, "+1"));
            else if (key == 13) profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.StepLayout, "-1"));
            else profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.RunMacro, (key - 13).ToString(CultureInfo.InvariantCulture)));
        }
        return profile;
    }

    static SwitcherProfile LoupedeckProfile()
    {
        var profile = new SwitcherProfile
        {
            Id = "loupedeck-live",
            Name = "Loupedeck / Razer Stream Controller · USB",
            Vendor = SwitcherVendor.GenericMidi,
            Description = "A connected Loupedeck Live, Live S, CT or Razer Stream Controller driven directly over USB or, for old 0.1.x firmware, over its network WebSocket (no vendor software): buttons 1-8 preview cameras 1-8, buttons 9-14 run cut/auto/clear/layout step/macro, the touch zones (loup:touch:1-14) mirror those commands, dial 1 steps the layout (loup:dial:1:ccw / :cw), the touch screens show the zone LED labels, the CT wheel screen shows its wheel label, the RGB button LEDs light for the active cameras, and brightness and button vibration are options in the console. Apply connections again after plugging one in."
        };
        for (var button = 1; button <= 14; button++)
        {
            var id = $"loup:btn:{button}";
            profile.Controls.Add(Button(id, $"BUTTON {button}", (button - 1) / 7, (button - 1) % 7, $"Loupedeck button {button}"));
            if (button <= 8) profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.PreviewCamera, button.ToString(CultureInfo.InvariantCulture)));
            else if (button == 9) profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.CutCamera, "", true));
            else if (button == 10) profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.TakeCamera));
            else if (button == 11) profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.ClearPreview));
            else if (button == 12) profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.StepLayout, "+1"));
            else if (button == 13) profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.StepLayout, "-1"));
            else profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.RunMacro, "1"));
        }
        for (var zone = 1; zone <= 14; zone++)
        {
            var id = $"loup:touch:{zone}";
            profile.Controls.Add(Button(id, $"TOUCH {zone}", 2 + (zone - 1) / 7, (zone - 1) % 7, $"Loupedeck touch zone {zone}"));
            if (zone <= 8) profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.PreviewCamera, zone.ToString(CultureInfo.InvariantCulture)));
            else if (zone == 9) profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.CutCamera, "", true));
            else if (zone == 10) profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.TakeCamera));
            else if (zone == 11) profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.ClearPreview));
            else if (zone == 12) profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.StepLayout, "+1"));
            else if (zone == 13) profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.StepLayout, "-1"));
            else profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.RunMacro, "1"));
        }
        profile.Controls.Add(Button("loup:dial:1:ccw", "DIAL 1 ◀", 4, 0, "Turn dial 1 counter-clockwise"));
        profile.Controls.Add(Button("loup:dial:1:cw", "DIAL 1 ▶", 4, 1, "Turn dial 1 clockwise"));
        profile.DefaultBindings.Add(Bind("loup:dial:1:ccw", SwitcherCommandKind.StepLayout, "-1"));
        profile.DefaultBindings.Add(Bind("loup:dial:1:cw", SwitcherCommandKind.StepLayout, "+1"));
        // CT touch wheel: zone 15 on the three-screen CT V1, zone 16 on the unified CT V2.
        profile.Controls.Add(Button("loup:touch:15", "WHEEL V1", 4, 2, "Loupedeck CT touch wheel (CT V1)"));
        profile.Controls.Add(Button("loup:touch:16", "WHEEL V2", 4, 3, "Loupedeck CT touch wheel (CT V2)"));
        profile.DefaultBindings.Add(Bind("loup:touch:15", SwitcherCommandKind.TakeCamera));
        profile.DefaultBindings.Add(Bind("loup:touch:16", SwitcherCommandKind.TakeCamera));
        return profile;
    }

    static SwitcherProfile StreamDeckPlusProfile()
    {
        var profile = new SwitcherProfile
        {
            Id = "stream-deck-plus",
            Name = "Elgato Stream Deck + · USB HID",
            Vendor = SwitcherVendor.GenericMidi,
            Description = "A connected Stream Deck + (Plus) over USB HID (no Stream Deck software needed): keys 1-8 preview cameras 1-8, the four dials turn (deck:dial:<n>:cw / :ccw) and press (deck:dial:<n>:push), and the touch strip has four zones (deck:touch:1-4). The key screens and the touch strip show the LED labels. Apply connections again after plugging one in."
        };
        for (var key = 1; key <= 8; key++)
        {
            var id = $"deck:key:{key}";
            profile.Controls.Add(Button(id, $"KEY {key}", (key - 1) / 4, (key - 1) % 4, $"Stream Deck + key {key}"));
            profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.PreviewCamera, key.ToString(CultureInfo.InvariantCulture)));
        }
        for (var dial = 1; dial <= 4; dial++)
        {
            var cw = $"deck:dial:{dial}:cw";
            var ccw = $"deck:dial:{dial}:ccw";
            var push = $"deck:dial:{dial}:push";
            profile.Controls.Add(Button(cw, $"DIAL {dial} ▶", 2, dial - 1, $"Turn Stream Deck + dial {dial} clockwise"));
            profile.Controls.Add(Button(ccw, $"DIAL {dial} ◀", 3, dial - 1, $"Turn Stream Deck + dial {dial} counter-clockwise"));
            profile.Controls.Add(Button(push, $"DIAL {dial} PRESS", 4, dial - 1, $"Press Stream Deck + dial {dial}"));
        }
        profile.DefaultBindings.Add(Bind("deck:dial:1:cw", SwitcherCommandKind.StepLayout, "+1"));
        profile.DefaultBindings.Add(Bind("deck:dial:1:ccw", SwitcherCommandKind.StepLayout, "-1"));
        profile.DefaultBindings.Add(Bind("deck:dial:1:push", SwitcherCommandKind.TakeCamera));
        profile.DefaultBindings.Add(Bind("deck:dial:2:push", SwitcherCommandKind.ClearPreview));
        profile.DefaultBindings.Add(Bind("deck:dial:3:push", SwitcherCommandKind.CutCamera, "", true));
        profile.DefaultBindings.Add(Bind("deck:dial:4:push", SwitcherCommandKind.PublishOutput));
        for (var zone = 1; zone <= 4; zone++)
        {
            var id = $"deck:touch:{zone}";
            profile.Controls.Add(Button(id, $"STRIP {zone}", 5, zone - 1, $"Stream Deck + touch strip zone {zone}"));
            if (zone == 1) profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.CutCamera, "", true));
            else if (zone == 2) profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.TakeCamera));
            else if (zone == 3) profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.StepLayout, "+1"));
            else profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.StepLayout, "-1"));
        }
        return profile;
    }

    static SwitcherProfile GenericHidProfile()
    {
        var profile = new SwitcherProfile
        {
            Id = "generic-hid",
            Name = "Generic USB HID controller · buttons + axes",
            Vendor = SwitcherVendor.GenericMidi,
            Description = "Any USB HID button box, foot pedal, gamepad or joystick-style switcher panel: buttons 1-8 preview cameras 1-8, buttons 9-16 run cut, auto, clear, layout step and macros, axis 1 is the T-bar and axis 2 sweeps the transition time. Every button (hid:btn:<n>) and axis (hid:axis:<n>) can be learned or rebound."
        };
        for (var button = 1; button <= 16; button++)
        {
            var id = $"hid:btn:{button}";
            profile.Controls.Add(Button(id, $"BUTTON {button}", (button - 1) / 8, (button - 1) % 8, $"HID button {button}"));
            if (button <= 8) profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.PreviewCamera, button.ToString(CultureInfo.InvariantCulture)));
            else if (button == 9) profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.CutCamera, "", true));
            else if (button == 10) profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.TakeCamera));
            else if (button == 11) profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.ClearPreview));
            else if (button == 12) profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.StepLayout, "+1"));
            else if (button == 13) profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.StepLayout, "-1"));
            else profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.RunMacro, (button - 13).ToString(CultureInfo.InvariantCulture)));
        }
        profile.Controls.Add(Fader("hid:axis:1", "AXIS 1 · T-BAR", 2, 0, "HID axis 1 (0-1) takes the previewed camera past halfway"));
        profile.Controls.Add(Fader("hid:axis:2", "AXIS 2 · TRANS SEC", 2, 1, "HID axis 2 sweeps the transition time 0-5 seconds"));
        profile.DefaultBindings.Add(Bind("hid:axis:1", SwitcherCommandKind.TakeCamera));
        profile.DefaultBindings.Add(Bind("hid:axis:2", SwitcherCommandKind.SetTransitionSeconds, scaleMax: 5));
        return profile;
    }

    /// <summary>A gamepad or joystick mapped directly to the replay desk instead of the switcher buses.</summary>
    static SwitcherProfile GenericHidReplayProfile()
    {
        var profile = new SwitcherProfile
        {
            Id = "generic-hid-replay",
            Name = "USB HID replay controller · gamepad / joystick",
            Vendor = SwitcherVendor.GenericMidi,
            Description = "A connected USB gamepad, joystick, HOTAS or button box mapped to replay: buttons 1-16 cover play/pause, stop/live, frame and field steps, mark IN/OUT, mark jumps, camera previous/next, take, clear and 5-second steps; axes 1-4 jog/scrub the replay (center is still, high moves toward live, low moves back). Every hid:btn:<n> and hid:axis:<n> can be learned or rebound. The Replay Booth also reads a gamepad directly when it is open."
        };
        var buttons = new (string Label, SwitcherCommandKind Command, double Value)[]
        {
            ("PLAY / PAUSE", SwitcherCommandKind.ReplayPlayPause, 0),
            ("STOP / LIVE", SwitcherCommandKind.ReplayReturnToLive, 0),
            ("FRAME ◀", SwitcherCommandKind.ReplayFrameBack, 0),
            ("FRAME ▶", SwitcherCommandKind.ReplayFrameForward, 0),
            ("MARK IN", SwitcherCommandKind.ReplayMarkIn, 0),
            ("MARK OUT", SwitcherCommandKind.ReplayMarkOut, 0),
            ("PREV CAM", SwitcherCommandKind.ReplayPreviousCamera, 0),
            ("NEXT CAM", SwitcherCommandKind.ReplayNextCamera, 0),
            ("TAKE", SwitcherCommandKind.ReplayTake, 0),
            ("CLEAR", SwitcherCommandKind.ReplayClear, 0),
            ("FIELD ◀", SwitcherCommandKind.ReplayFieldBack, 0),
            ("FIELD ▶", SwitcherCommandKind.ReplayFieldForward, 0),
            ("MARK ◀", SwitcherCommandKind.ReplayPreviousMark, 0),
            ("MARK ▶", SwitcherCommandKind.ReplayNextMark, 0),
            ("STEP ◀ 5s", SwitcherCommandKind.ReplayStepBack, 5),
            ("STEP ▶ 5s", SwitcherCommandKind.ReplayStepForward, 5)
        };
        for (var index = 0; index < buttons.Length; index++)
        {
            var id = $"hid:btn:{index + 1}";
            var entry = buttons[index];
            profile.Controls.Add(Button(id, entry.Label, index / 8, index % 8, $"HID button {index + 1} · {entry.Label}"));
            profile.DefaultBindings.Add(Bind(id, entry.Command, value: entry.Value));
        }
        for (var axis = 1; axis <= 4; axis++)
        {
            var id = $"hid:axis:{axis}";
            profile.Controls.Add(Fader(id, $"AXIS {axis} · JOG", 2, axis - 1, $"HID axis {axis} scrubs the replay; center is still, high moves toward live"));
            profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.ReplayJog, scaleMax: 1));
        }
        return profile;
    }

    static SwitcherProfile KeyboardProfile()
    {
        var profile = new SwitcherProfile
        {
            Id = "keyboard-console",
            Name = "Keyboard + on-screen console",
            Vendor = SwitcherVendor.Keyboard,
            Description = "Operate the switcher from the keyboard and the on-screen buttons: F1–F4 preview cameras, Enter takes, Space cuts, Backspace clears, F5–F8 run macros, F9 Update Output, and the on-screen T-bar takes."
        };
        var keys = new (string Id, string Label, SwitcherCommandKind Command, string Target, bool Bypass)[]
        {
            ("key:F1", "F1 · CAM 1", SwitcherCommandKind.PreviewCamera, "1", false),
            ("key:F2", "F2 · CAM 2", SwitcherCommandKind.PreviewCamera, "2", false),
            ("key:F3", "F3 · CAM 3", SwitcherCommandKind.PreviewCamera, "3", false),
            ("key:F4", "F4 · CAM 4", SwitcherCommandKind.PreviewCamera, "4", false),
            ("key:Enter", "ENTER · TAKE", SwitcherCommandKind.TakeCamera, "", false),
            ("key:Space", "SPACE · CUT", SwitcherCommandKind.CutCamera, "", true),
            ("key:Back", "BACK · CLEAR", SwitcherCommandKind.ClearPreview, "", false),
            ("key:F5", "F5 · MACRO 1", SwitcherCommandKind.RunMacro, "1", false),
            ("key:F6", "F6 · MACRO 2", SwitcherCommandKind.RunMacro, "2", false),
            ("key:F7", "F7 · MACRO 3", SwitcherCommandKind.RunMacro, "3", false),
            ("key:F8", "F8 · MACRO 4", SwitcherCommandKind.RunMacro, "4", false),
            ("key:F9", "F9 · OUTPUT", SwitcherCommandKind.PublishOutput, "", false),
            ("key:O", "O · LAYOUT +", SwitcherCommandKind.StepLayout, "+1", false),
            ("key:I", "I · LAYOUT −", SwitcherCommandKind.StepLayout, "-1", false)
        };
        var column = 0;
        var row = 0;
        foreach (var key in keys)
        {
            profile.Controls.Add(Button(key.Id, key.Label, row, column++));
            profile.DefaultBindings.Add(Bind(key.Id, key.Command, key.Target, key.Bypass));
            if (column < 4) continue;
            column = 0;
            row++;
        }
        profile.Controls.Add(Fader("onscreen:tbar", "T-BAR", row + 1, 0, "On-screen transition lever: push past half to take the previewed camera"));
        profile.DefaultBindings.Add(Bind("onscreen:tbar", SwitcherCommandKind.TakeCamera));
        return profile;
    }

    static SwitcherProfile BlackmagicAdvanced()
    {
        var profile = new SwitcherProfile
        {
            Id = "blackmagic-atem-advanced",
            Name = "Blackmagic Design · ATEM Advanced / Pro panel",
            Vendor = SwitcherVendor.BlackmagicDesign,
            Description = "Broadcast panel layout: sixteen sources, cut/auto/FTB/DSK, two layout keys, T-bar, two transition faders and eight macro keys."
        };
        for (var input = 1; input <= 16; input++)
        {
            var id = $"input-{input}";
            profile.Controls.Add(Button(id, $"SRC {input}", input <= 8 ? 0 : 1, (input - 1) % 8));
            profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.PreviewCamera, input.ToString(CultureInfo.InvariantCulture)));
        }
        var row = new (string Id, string Label, SwitcherCommandKind Command, string Target, bool Bypass)[]
        {
            ("cut", "CUT", SwitcherCommandKind.CutCamera, "", true),
            ("auto", "AUTO", SwitcherCommandKind.TakeCamera, "", false),
            ("ftb", "FTB", SwitcherCommandKind.ClearPreview, "", false),
            ("dsk", "DSK", SwitcherCommandKind.TakeLayout, "", false),
            ("layout-next", "LAYOUT +", SwitcherCommandKind.StepLayout, "+1", false),
            ("layout-prev", "LAYOUT −", SwitcherCommandKind.StepLayout, "-1", false)
        };
        for (var index = 0; index < row.Length; index++)
        {
            profile.Controls.Add(Button(row[index].Id, row[index].Label, 2, index));
            profile.DefaultBindings.Add(Bind(row[index].Id, row[index].Command, row[index].Target, row[index].Bypass));
        }
        profile.Controls.Add(Fader("tbar", "T-BAR", 3, 0));
        profile.Controls.Add(Fader("trans", "TRANS SEC", 3, 1));
        profile.Controls.Add(Fader("spare", "SPARE", 3, 2));
        profile.DefaultBindings.Add(Bind("tbar", SwitcherCommandKind.TakeCamera));
        profile.DefaultBindings.Add(Bind("trans", SwitcherCommandKind.SetTransitionSeconds, scaleMax: 5));
        for (var macro = 1; macro <= 8; macro++)
        {
            var id = $"pgm-macro-{macro}";
            profile.Controls.Add(Button(id, $"MACRO {macro}", 4, macro - 1));
            profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.RunMacro, macro.ToString(CultureInfo.InvariantCulture)));
        }
        return profile;
    }

    static SwitcherProfile GrassValleyPanel()
    {
        var profile = new SwitcherProfile
        {
            Id = "grass-valley-panel",
            Name = "Grass Valley · generic control panel",
            Vendor = SwitcherVendor.GrassValley,
            Description = "Sixteen source buttons, transition buttons, T-bar, two transition faders and six macro keys for any Grass Valley-style panel over MIDI, serial or network."
        };
        for (var source = 1; source <= 16; source++)
        {
            var id = $"src-{source}";
            profile.Controls.Add(Button(id, $"{source}", source <= 8 ? 0 : 1, (source - 1) % 8));
            profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.PreviewCamera, source.ToString(CultureInfo.InvariantCulture)));
        }
        var row = new (string Id, string Label, SwitcherCommandKind Command, string Target, bool Bypass)[]
        {
            ("cut", "CUT", SwitcherCommandKind.CutCamera, "", true),
            ("auto", "AUTO", SwitcherCommandKind.TakeCamera, "", false),
            ("ftb", "FTB", SwitcherCommandKind.ClearPreview, "", false),
            ("onair", "ON AIR", SwitcherCommandKind.TakeLayout, "", false),
            ("layout-next", "LAYOUT +", SwitcherCommandKind.StepLayout, "+1", false),
            ("layout-prev", "LAYOUT −", SwitcherCommandKind.StepLayout, "-1", false)
        };
        for (var index = 0; index < row.Length; index++)
        {
            profile.Controls.Add(Button(row[index].Id, row[index].Label, 2, index));
            profile.DefaultBindings.Add(Bind(row[index].Id, row[index].Command, row[index].Target, row[index].Bypass));
        }
        profile.Controls.Add(Fader("tbar", "T-BAR", 3, 0));
        profile.Controls.Add(Fader("trans-dur", "TRANS SEC", 3, 1));
        profile.DefaultBindings.Add(Bind("tbar", SwitcherCommandKind.TakeCamera));
        profile.DefaultBindings.Add(Bind("trans-dur", SwitcherCommandKind.SetTransitionSeconds, scaleMax: 5));
        for (var macro = 1; macro <= 6; macro++)
        {
            var id = $"pm-{macro}";
            profile.Controls.Add(Button(id, $"PM {macro}", 4, macro - 1));
            profile.DefaultBindings.Add(Bind(id, SwitcherCommandKind.RunMacro, macro.ToString(CultureInfo.InvariantCulture)));
        }
        return profile;
    }

    static SwitcherProfile MidiPadProfile(string id, string name, string description, int padCount,
        int firstNote, int columns, int faderCount, int firstCc, bool keyboardKeys = false)
    {
        var profile = new SwitcherProfile
        {
            Id = id, Name = name, Vendor = SwitcherVendor.GenericMidi, Description = description
        };
        for (var pad = 0; pad < padCount; pad++)
        {
            var controlId = keyboardKeys ? $"key:{KeyNameForPad(pad)}" : SwitcherMidi.NoteId(firstNote + pad);
            profile.Controls.Add(Button(controlId, $"KEY {pad + 1}", pad / columns, pad % columns,
                keyboardKeys ? $"Keyboard key {KeyNameForPad(pad)}" : $"MIDI note {firstNote + pad}"));
            if (pad < 8) profile.DefaultBindings.Add(Bind(controlId, SwitcherCommandKind.PreviewCamera, (pad + 1).ToString(CultureInfo.InvariantCulture)));
            else if (pad == 8) profile.DefaultBindings.Add(Bind(controlId, SwitcherCommandKind.CutCamera, "", true));
            else if (pad == 9) profile.DefaultBindings.Add(Bind(controlId, SwitcherCommandKind.TakeCamera));
            else if (pad == 10) profile.DefaultBindings.Add(Bind(controlId, SwitcherCommandKind.ClearPreview));
            else if (pad == 11) profile.DefaultBindings.Add(Bind(controlId, SwitcherCommandKind.StepLayout, "+1"));
            else if (pad == 12) profile.DefaultBindings.Add(Bind(controlId, SwitcherCommandKind.StepLayout, "-1"));
            else profile.DefaultBindings.Add(Bind(controlId, SwitcherCommandKind.RunMacro, (pad - 12).ToString(CultureInfo.InvariantCulture)));
        }
        for (var fader = 0; fader < faderCount; fader++)
        {
            var controlId = SwitcherMidi.ControllerId(firstCc + fader);
            var label = fader == 0 ? "T-BAR" : fader == 1 ? "TRANS SEC" : $"FADER {fader + 1}";
            profile.Controls.Add(Fader(controlId, label, (padCount + columns - 1) / columns, fader, $"MIDI controller {firstCc + fader}"));
            if (fader == 0) profile.DefaultBindings.Add(Bind(controlId, SwitcherCommandKind.TakeCamera));
            else if (fader == 1) profile.DefaultBindings.Add(Bind(controlId, SwitcherCommandKind.SetTransitionSeconds, scaleMax: 5));
        }
        return profile;
    }

    static string KeyNameForPad(int index) => index switch
    {
        < 9 => "D" + (index + 1).ToString(CultureInfo.InvariantCulture),
        9 => "D0",
        _ => "F" + (index - 9).ToString(CultureInfo.InvariantCulture)
    };

    static SwitcherProfile StreamDeckProfile() => MidiPadProfile("stream-deck-midi", "Elgato Stream Deck · MIDI / hotkey",
        "Fifteen keys on notes 36–50 (or keyboard keys in hotkey mode) running cameras, cut/auto, layouts and macros, plus two MIDI faders. Pair it with a Stream Deck MIDI plugin or hotkey profile.",
        15, 36, 5, 2, 7, keyboardKeys: true);

    static SwitcherProfile XTouchMiniProfile() => MidiPadProfile("behringer-x-touch-mini", "Behringer X-Touch Mini",
        "Eight encoder buttons on notes 36–43 and eight more on 44–51, with faders on CC 1–8. The first fader is the T-bar and the second sweeps the transition time.",
        16, 36, 8, 4, 1);

    static SwitcherProfile LaunchpadProfile() => MidiPadProfile("novation-launchpad", "Novation Launchpad",
        "An 8-wide pad grid starting on note 36: the first row previews cameras 1–8, the next row cuts, takes, clears, steps layouts and runs macros, with two faders on CC 7 and CC 1.",
        16, 36, 8, 2, 7);

    static SwitcherProfile NanoKontrolProfile() => MidiPadProfile("korg-nanokontrol", "Korg nanoKONTROL",
        "Eight pads on notes 36–43 and faders on CC 0–3: fader 1 is the T-bar, fader 2 sweeps the transition time, and the rest are free for macros, talkback or lighting.",
        8, 36, 8, 4, 0);

    static SwitcherProfile ApcMiniProfile() => MidiPadProfile("akai-apc-mini", "Akai APC Mini",
        "Eight rows of pads starting on note 36 for cameras and macros, with faders on CC 48–51. Fader 1 is the T-bar and fader 2 sweeps the transition time.",
        16, 36, 8, 4, 48);

    static SwitcherProfile GenericMidiMixerProfile() => MidiPadProfile("generic-midi-mixer", "Generic MIDI mixer · buttons + faders",
        "Four buttons on notes 60–63 and eight faders on CC 1–8 for any generic MIDI mixer or controller: fader 1 is the T-bar, fader 2 sweeps transition seconds, and every other control is free to bind.",
        4, 60, 4, 8, 1);

    public static IReadOnlyList<SwitcherProfile> All { get; } =
    [
        BlackmagicMini(),
        BlackmagicExtreme(),
        BlackmagicAdvanced(),
        GrassValleyKarrera(),
        GrassValleyKarreraFrame(),
        GrassValleyLever(),
        GrassValleyPanel(),
        GenericMidi(),
        GenericMidiMixerProfile(),
        StreamDeckProfile(),
        XTouchMiniProfile(),
        LaunchpadProfile(),
        NanoKontrolProfile(),
        ApcMiniProfile(),
        StreamDeckUsbProfile(),
        StreamDeckPlusProfile(),
        LoupedeckProfile(),
        GenericHidProfile(),
        GenericHidReplayProfile(),
        KeyboardProfile()
    ];

    public static SwitcherProfile Find(string? id) =>
        All.FirstOrDefault(profile => string.Equals(profile.Id, id, StringComparison.OrdinalIgnoreCase)) ?? All[0];

    public static SwitcherProfile Default => All[0];

    /// <summary>Fresh bindings for a profile, deep-copied so the caller can edit them.</summary>
    public static List<SwitcherBinding> DefaultBindingsFor(string? profileId) =>
        Find(profileId).DefaultBindings.Select(binding => binding.Copy()).ToList();
}

/// <summary>Reads and writes production-switcher.json atomically, with a .bak recovery copy.</summary>
public static class SwitcherConsoleStore
{
    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string FilePath => AppPaths.Combine("production-switcher.json");
    public static string BackupPath => FilePath + ".bak";

    public static SwitcherConsoleDocument Default()
    {
        var profile = SwitcherProfiles.Default;
        var document = new SwitcherConsoleDocument
        {
            ActiveProfileId = profile.Id,
            Bindings = SwitcherProfiles.DefaultBindingsFor(profile.Id)
        };
        document.Normalize();
        return document;
    }

    public static SwitcherConsoleDocument Load()
    {
        foreach (var path in new[] { FilePath, BackupPath })
        {
            try
            {
                if (!File.Exists(path)) continue;
                var document = JsonSerializer.Deserialize<SwitcherConsoleDocument>(File.ReadAllText(path), Options);
                if (document is null) continue;
                document.Bindings ??= [];
                document.Normalize();
                return document;
            }
            catch { }
        }
        return Default();
    }

    public static void Save(SwitcherConsoleDocument document)
    {
        document ??= Default();
        document.Normalize();
        var path = FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var json = JsonSerializer.Serialize(document, Options);
        var temp = path + ".tmp";
        File.WriteAllText(temp, json);
        try
        {
            if (File.Exists(path)) File.Copy(path, BackupPath, true);
        }
        catch { }
        File.Move(temp, path, true);
    }

    public static void Reset() => Save(Default());

    public static string Serialize(SwitcherConsoleDocument document) =>
        JsonSerializer.Serialize(document, Options);

    public static SwitcherConsoleDocument? Deserialize(string json)
    {
        try
        {
            var document = JsonSerializer.Deserialize<SwitcherConsoleDocument>(json, Options);
            if (document is null) return null;
            document.Bindings ??= [];
            document.Normalize();
            return document;
        }
        catch { return null; }
    }
}

/// <summary>
/// Turns raw control events into program actions using the document's bindings. Button presses
/// fire once on the press edge; faders fire once when they cross the halfway point (re-armed
/// below a quarter) unless the bound command is continuous, such as transition seconds.
/// </summary>
public sealed class SwitcherConsoleRouter
{
    readonly Dictionary<string, double> _last = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, double> _firedAt = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _armed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Forgets every edge so the next event is treated as the first one.</summary>
    public void Reset()
    {
        _last.Clear();
        _firedAt.Clear();
        _armed.Clear();
    }

    public double LastValue(string controlId) =>
        _last.TryGetValue(controlId, out var value) ? value : 0;

    public IReadOnlyList<SwitcherActionRequest> Process(SwitcherConsoleDocument document, string? controlId,
        double value, string source = "panel", bool crossfadeAvailable = false)
    {
        var results = new List<SwitcherActionRequest>();
        if (document is null || string.IsNullOrWhiteSpace(controlId)) return results;
        var key = controlId.Trim();
        var bindings = document.Bindings
            .Where(binding => string.Equals(binding.ControlId, key, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (bindings.Count == 0)
        {
            _last[key] = value;
            return results;
        }
        var profileControl = document.Profile.Control(key);
        var isRawMidiCc = profileControl is null
            && key.StartsWith("midi:cc:", StringComparison.OrdinalIgnoreCase);
        var isLearnedHidAxis = profileControl is null
            && key.StartsWith("hid:axis:", StringComparison.OrdinalIgnoreCase);
        // A learned MIDI controller or USB HID axis is a fader, not a button, so a continuous
        // command can sweep on every movement. Learned pads/buttons stay on the press edge.
        var kind = profileControl?.Kind
            ?? (isRawMidiCc || isLearnedHidAxis ? SwitcherControlKind.Fader : SwitcherControlKind.Button);
        var normalized = profileControl is not null ? profileControl.Normalize(value) : Math.Clamp(value, 0, 1);
        // Accept raw 0..127 and 0..16383 values from a MIDI callback or line protocol as well as an
        // already normalized 0..1 lever position. A profile fader whose declared range is 0..1 must
        // still scale a raw CC value instead of clamping every movement to 1.
        if (profileControl is null)
        {
            if (value > 16383) normalized = Math.Clamp(value / 16383.0, 0, 1);
            else if (value > 127) normalized = Math.Clamp(value / 16383.0, 0, 1);
            else if (value > 1) normalized = Math.Clamp(value / 127.0, 0, 1);
        }
        else if (value > 1 && profileControl.Max <= 1.0001)
        {
            normalized = string.Equals(key, SwitcherMidi.PitchBendId, StringComparison.OrdinalIgnoreCase)
                ? Math.Clamp(value / 16383.0, 0, 1)
                : Math.Clamp(value / 127.0, 0, 1);
        }
        var previous = _last.TryGetValue(key, out var last) ? last : 0;
        _last[key] = normalized;

        foreach (var binding in bindings)
        {
            if (binding.Command == SwitcherCommandKind.None) continue;
            var effective = binding.Invert ? 1 - normalized : normalized;
            var invertedPrevious = binding.Invert ? 1 - previous : previous;

            // A fader-bound layout take is a live crossfade: every lever position is sent to the host
            // so both layouts can blend, and 1 completes the take. When the host has no crossfade
            // handler the old halfway fire below stays in charge.
            if (kind == SwitcherControlKind.Fader && crossfadeAvailable
                && binding.Command is SwitcherCommandKind.TakeLayout or SwitcherCommandKind.CrossfadeLayout)
            {
                if (Math.Abs(effective - invertedPrevious) > 0.0001)
                    results.Add(new SwitcherActionRequest
                    {
                        Command = SwitcherCommandKind.CrossfadeLayout,
                        Target = binding.Target ?? "", Target2 = binding.Target2 ?? "",
                        Value = Math.Clamp(effective, 0, 1), BypassPreview = binding.BypassPreview,
                        ControlId = key, Source = source, Binding = binding
                    });
                continue;
            }

            // A fader-bound command fires continuously for continuous actions (transition sweep).
            // SetTransitionSeconds and SetDeviceLevel are always sweeps, even on a learned CC fader
            // that was saved before the continuous flag was added.
            var sweepCommand = binding.Command is SwitcherCommandKind.SetTransitionSeconds
                or SwitcherCommandKind.SetDeviceLevel or SwitcherCommandKind.ReplayJog;
            if (kind == SwitcherControlKind.Fader && (binding.Continuous || sweepCommand))
            {
                if (binding.Command == SwitcherCommandKind.ReplayJog)
                {
                    // Center of a joystick axis is 0.5. Map the axis to a signed scrub amount,
                    // positive toward live and negative back; ScaleMax scales the full deflection.
                    var span = binding.ScaleMax > 0 ? binding.ScaleMax : 1.0;
                    results.Add(Build(binding, effective, (effective - 0.5) * 2.0 * span, source, key));
                    continue;
                }
                var swept = binding.Value + effective * (binding.ScaleMax > 0 ? binding.ScaleMax : 0);
                results.Add(Build(binding, effective, swept, source, key));
                continue;
            }

            bool fire;
            if (kind == SwitcherControlKind.Fader)
            {
                var armed = !_firedAt.ContainsKey(key + "\u0001" + binding.Command);
                if (!armed && effective < 0.25)
                {
                    _firedAt.Remove(key + "\u0001" + binding.Command);
                    armed = true;
                }
                fire = armed && invertedPrevious < 0.5 && effective >= 0.5;
                if (fire) _firedAt[key + "\u0001" + binding.Command] = effective;
            }
            else
            {
                // Buttons and encoders: press edge only, so holding a key does not repeat.
                fire = invertedPrevious < 0.5 && effective >= 0.5;
            }
            if (!fire) continue;
            // A button bound to the T-bar crossfade command still performs a normal layout take.
            if (binding.Command == SwitcherCommandKind.CrossfadeLayout)
            {
                var request = Build(binding, effective, binding.Value, source, key);
                request.Command = SwitcherCommandKind.TakeLayout;
                results.Add(request);
                continue;
            }
            results.Add(Build(binding, effective, binding.Value, source, key));
        }
        return results;
    }

    static SwitcherActionRequest Build(SwitcherBinding binding, double normalized, double value, string source, string controlId)
    {
        var command = binding.Command;
        var bypass = binding.BypassPreview;
        var target = binding.Target;
        if (bypass)
        {
            if (command == SwitcherCommandKind.PreviewCamera) command = SwitcherCommandKind.CutCamera;
            else if (command == SwitcherCommandKind.PreviewLayout || command == SwitcherCommandKind.SelectLayoutPreview)
                command = SwitcherCommandKind.CutLayout;
        }
        // A fader sweep that is not a continuous time command still passes its position through Value
        // when the binding asks for a range, so a macro or step fader can use the lever position.
        var finalValue = value;
        if (binding.Command is SwitcherCommandKind.StepLayout or SwitcherCommandKind.SetTransitionSeconds)
        {
            var numeric = double.TryParse(target, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                ? parsed : double.NaN;
            if (binding.Command == SwitcherCommandKind.StepLayout && double.IsNaN(numeric) == false) finalValue = numeric;
        }
        if (binding.Command == SwitcherCommandKind.SetDeviceLevel) finalValue = Math.Clamp(value, 0, 1);
        return new SwitcherActionRequest
        {
            Command = command, Target = target ?? "", Target2 = binding.Target2 ?? "",
            Value = finalValue, BypassPreview = bypass,
            ControlId = controlId, Source = source, Binding = binding
        };
    }
}

/// <summary>Maps raw MIDI bytes into control ids and values that the switcher router understands.</summary>
public static class SwitcherMidi
{
    public const string PitchBendId = "midi:pb";

    /// <summary>
    /// Maps a MIDI short message (status, data1, data2) into a control id such as
    /// <c>midi:note:60</c> or <c>midi:cc:7</c> and its 0..1 value. Note-on, note-off, CC and pitch
    /// bend are handled; clock, SysEx and aftertouch return false.
    /// </summary>
    public static bool TryMap(int status, int data1, int data2, out string controlId, out double value)
    {
        controlId = "";
        value = 0;
        var kind = status & 0xF0;
        switch (kind)
        {
            case 0x90:
            case 0x80:
                controlId = "midi:note:" + Math.Clamp(data1, 0, 127);
                value = kind == 0x80 || data2 == 0 ? 0 : Math.Clamp(data2, 0, 127) / 127.0;
                return true;
            case 0xB0:
                controlId = "midi:cc:" + Math.Clamp(data1, 0, 127);
                value = Math.Clamp(data2, 0, 127) / 127.0;
                return true;
            case 0xE0:
                controlId = PitchBendId;
                value = ((Math.Clamp(data2, 0, 127) << 7) | Math.Clamp(data1, 0, 127)) / 16383.0;
                return true;
            default:
                return false;
        }
    }

    /// <summary>Builds a control id for a MIDI note or controller for bindings and presets.</summary>
    public static string NoteId(int note) => "midi:note:" + Math.Clamp(note, 0, 127);
    public static string ControllerId(int controller) => "midi:cc:" + Math.Clamp(controller, 0, 127);

    /// <summary>Reads a MIDI control id back into its kind and number, for LED feedback. Returns
    /// false when the id is not a MIDI note or controller (a key id, line id or label).</summary>
    public static bool TryParseControlId(string? controlId, out bool isNote, out int number)
    {
        isNote = false;
        number = 0;
        var text = (controlId ?? "").Trim();
        const string notePrefix = "midi:note:";
        const string ccPrefix = "midi:cc:";
        if (text.StartsWith(notePrefix, StringComparison.OrdinalIgnoreCase))
        {
            if (int.TryParse(text[notePrefix.Length..], System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out var note) && note is >= 0 and <= 127)
            {
                isNote = true;
                number = note;
                return true;
            }
            return false;
        }
        if (text.StartsWith(ccPrefix, StringComparison.OrdinalIgnoreCase))
        {
            if (int.TryParse(text[ccPrefix.Length..], System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out var cc) && cc is >= 0 and <= 127)
            {
                isNote = false;
                number = cc;
                return true;
            }
        }
        return false;
    }
}

/// <summary>
/// A plain-text line protocol for serial, network or custom control panels. One event per line:
/// <c>BUTTON &lt;id&gt; [0|1]</c>, <c>PAD &lt;id&gt;</c>, <c>FADER &lt;id&gt; &lt;0..1&gt;</c>,
/// <c>KEY &lt;id&gt;</c>, <c>NOTE &lt;n&gt; [velocity]</c>, <c>CC &lt;n&gt; &lt;0..127&gt;</c>.
/// Lines starting with # are comments.
/// </summary>
public static class SwitcherLineProtocol
{
    public static bool TryParse(string? line, out string controlId, out double value)
    {
        controlId = "";
        value = 0;
        if (string.IsNullOrWhiteSpace(line)) return false;
        var text = line.Trim();
        if (text.StartsWith('#')) return false;
        var parts = text.Split([' ', '\t', ',', ';', '|'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return false;
        var verb = parts[0].ToUpperInvariant();
        switch (verb)
        {
            case "BUTTON":
            case "BTN":
                controlId = parts[1];
                value = parts.Length >= 3 && IsOff(parts[2]) ? 0 : 1;
                return controlId.Length > 0;
            case "PAD":
            case "KEY":
                controlId = parts[1];
                if (verb == "KEY" && !controlId.StartsWith("key:", StringComparison.OrdinalIgnoreCase)
                    && !controlId.StartsWith("screen:", StringComparison.OrdinalIgnoreCase)
                    && !controlId.StartsWith("onscreen:", StringComparison.OrdinalIgnoreCase))
                    controlId = "key:" + controlId;
                value = 1;
                return true;
            case "FADER":
            case "CC":
                controlId = parts[1];
                if (verb == "CC" && !controlId.StartsWith("midi:cc:", StringComparison.OrdinalIgnoreCase))
                    controlId = SwitcherMidi.ControllerId(int.TryParse(controlId, out var cc) ? cc : 0);
                if (parts.Length < 3 || !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var raw))
                    return false;
                // Accept a 0..1 lever position or a raw 0..127 controller value.
                value = raw > 1 ? Math.Clamp(raw / 127.0, 0, 1) : Math.Clamp(raw, 0, 1);
                return controlId.Length > 0;
            case "NOTE":
                if (parts.Length < 2 || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var note))
                    return false;
                controlId = SwitcherMidi.NoteId(note);
                value = parts.Length >= 3 && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var vel)
                    ? (vel > 1 ? Math.Clamp(vel / 127.0, 0, 1) : Math.Clamp(vel, 0, 1))
                    : 1;
                return true;
            default:
                return false;
        }
    }

    static bool IsOff(string text) =>
        text.Equals("0", StringComparison.OrdinalIgnoreCase)
        || text.Equals("off", StringComparison.OrdinalIgnoreCase)
        || text.Equals("up", StringComparison.OrdinalIgnoreCase)
        || text.Equals("release", StringComparison.OrdinalIgnoreCase)
        || text.Equals("false", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Turns a binding's LED label into the text a physical console shows. The on-screen plate, the
/// LABEL line protocol, the serial panel and the ATEM input source name all use the same text.
/// </summary>
public static class SwitcherLabels
{
    /// <summary>The label for one control: the binding's LED label, else the panel control label, else its id.</summary>
    public static string TextFor(SwitcherConsoleDocument? document, string controlId)
    {
        var id = (controlId ?? "").Trim();
        var binding = document?.BindingFor(id);
        if (binding is { LedLabel.Length: > 0 }) return binding.LedLabel;
        var label = document?.Profile.Control(id)?.Label;
        return string.IsNullOrWhiteSpace(label) ? id : label.Trim();
    }

    /// <summary>One output line for a text-capable panel or bridge: <c>LABEL &lt;controlId&gt; &lt;text&gt;</c>.</summary>
    public static string Line(string controlId, string label)
    {
        var id = CleanText(controlId);
        var text = CleanText(label);
        if (text.Length == 0) text = id;
        return $"LABEL {id} {text}";
    }

    /// <summary>Maps a panel input control id (input-1 .. input-20) to its ATEM video source number.</summary>
    public static bool AtemInputSource(string? controlId, out int source)
    {
        source = 0;
        var text = (controlId ?? "").Trim();
        const string prefix = "input-";
        if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        if (!int.TryParse(text[prefix.Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)) return false;
        if (number is < 1 or > 20) return false;
        source = number;
        return true;
    }

    /// <summary>The ATEM long source name: printable ASCII, at most 20 bytes.</summary>
    public static string AtemName(string? label)
    {
        var builder = new StringBuilder();
        foreach (var rune in CleanText(label))
        {
            if (builder.Length >= 20) break;
            builder.Append(rune is >= ' ' and <= '~' ? rune : '?');
        }
        return builder.ToString();
    }

    /// <summary>The ATEM short source name: at most 4 characters. Longer names keep the first two and last two.</summary>
    public static string AtemShortName(string? label)
    {
        var name = new string(CleanText(label).Where(character => character is >= ' ' and <= '~' && character != ' ').ToArray());
        if (name.Length <= 4) return name;
        return name[..2] + name[^2..];
    }

    /// <summary>
    /// Labels for up to eight MIDI display strips: the first profile controls in panel order, then
    /// learned bindings with an LED label fill the remaining slots.
    /// </summary>
    public static IReadOnlyList<(int Slot, string Label)> MidiLabelEntries(SwitcherConsoleDocument? document, int slots = 8)
    {
        var result = new List<(int, string)>();
        if (document is null || slots <= 0) return result;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var control in document.Profile.Controls)
        {
            if (result.Count >= slots) break;
            if (!seen.Add(control.Id)) continue;
            result.Add((result.Count, TextFor(document, control.Id)));
        }
        foreach (var binding in document.Bindings)
        {
            if (result.Count >= slots) break;
            if (binding.LedLabel.Length == 0 || !seen.Add(binding.ControlId)) continue;
            result.Add((result.Count, binding.LedLabel));
        }
        return result;
    }

    /// <summary>Picks the MIDI display protocol: Auto uses Xctl for X-Touch/Behringer devices, otherwise Mackie MCU.</summary>
    public static SwitcherMidiLabelFormat ResolveMidiLabelFormat(SwitcherMidiLabelFormat format, string? deviceName)
    {
        if (format != SwitcherMidiLabelFormat.Auto) return format;
        var name = (deviceName ?? "").ToUpperInvariant();
        return name.Contains("X-TOUCH", StringComparison.Ordinal) || name.Contains("XTOUCH", StringComparison.Ordinal)
            || name.Contains("BEHRINGER", StringComparison.Ordinal) || name.Contains("XCTL", StringComparison.Ordinal)
            ? SwitcherMidiLabelFormat.XTouchXctl
            : SwitcherMidiLabelFormat.MackieMcu;
    }

    /// <summary>Builds the SysEx messages that write the labels to a MIDI console's character displays.</summary>
    public static IReadOnlyList<byte[]> MidiMessages(SwitcherMidiLabelFormat format, string? deviceName,
        IEnumerable<(int Slot, string Label)> entries)
    {
        var resolved = ResolveMidiLabelFormat(format, deviceName);
        var messages = new List<byte[]>();
        if (entries is null) return messages;
        foreach (var (slot, label) in entries)
        {
            var index = Math.Clamp(slot, 0, 7);
            messages.Add(resolved == SwitcherMidiLabelFormat.XTouchXctl
                ? XTouchXctlSysEx(index, label)
                : MackieMcuSysEx(index, label));
        }
        return messages;
    }

    /// <summary>The Xctl LCD message for one strip: black backlight, 7 upper + 7 lower characters.</summary>
    public static byte[] XTouchXctlSysEx(int slot, string? label)
    {
        var text = MidiText(label, 14);
        var message = new byte[8 + 14 + 1];
        var index = 0;
        message[index++] = 0xF0;
        message[index++] = 0x00;
        message[index++] = 0x20;
        message[index++] = 0x32;
        message[index++] = 0x14; // X-Touch device id
        message[index++] = 0x4C; // LCD write
        message[index++] = (byte)Math.Clamp(slot, 0, 7);
        message[index++] = 0x00; // black backlight, normal text orientation
        foreach (var character in text) message[index++] = (byte)character;
        message[index] = 0xF7;
        return message;
    }

    /// <summary>The Mackie MCU-style SysEx message for one 7-character display strip (best effort, untested).</summary>
    public static byte[] MackieMcuSysEx(int slot, string? label)
    {
        var text = MidiText(label, 7);
        var message = new byte[15];
        var index = 0;
        message[index++] = 0xF0;
        message[index++] = 0x00;
        message[index++] = 0x00;
        message[index++] = 0x66;
        message[index++] = 0x14;
        message[index++] = 0x12;
        message[index++] = (byte)Math.Clamp(slot, 0, 7);
        foreach (var character in text) message[index++] = (byte)character;
        message[index] = 0xF7;
        return message;
    }

    static string MidiText(string? label, int length)
    {
        var builder = new StringBuilder(length);
        foreach (var character in CleanText(label))
        {
            if (builder.Length >= length) break;
            builder.Append(character is >= ' ' and <= '~' ? character : '?');
        }
        return builder.ToString().PadRight(length, ' ');
    }

    static string CleanText(string? text) =>
        string.Join(" ", (text ?? "").Replace('\r', ' ').Replace('\n', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim();
}
