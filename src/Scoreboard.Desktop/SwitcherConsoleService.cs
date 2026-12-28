using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// The callbacks the main window gives the production switcher. Every switcher binding ends here,
/// so a button or fader can drive cameras, layouts, transitions, macros and the output. Targets
/// are the raw strings from the binding: a camera number/name/slot, a layout number/id/name, a
/// macro number/id/label or a transition name. The host resolves them and may ignore a call it
/// cannot perform (for example a camera when no camera session is open).
/// </summary>
public sealed class SwitcherConsoleActions
{
    /// <summary>Stage a camera in the preview. The target is the camera number/name/slot, or empty for the next camera.</summary>
    public Action<string>? PreviewCamera { get; set; }
    /// <summary>Take the camera staged in preview. bypassPreview is true when the binding asked for a direct cut.</summary>
    public Action<bool>? TakeCamera { get; set; }
    /// <summary>Cut to a camera. An empty target cuts the staged camera; a target skips preview and loads + takes that camera.</summary>
    public Action<string>? CutCamera { get; set; }
    /// <summary>Stage a layout for preview. The target is a layout index/id/name, or empty for the next layout.</summary>
    public Action<string>? PreviewLayout { get; set; }
    /// <summary>Publish the staged layout (Update Output). bypassPreview is true when the binding asked for a direct cut.</summary>
    public Action<bool>? TakeLayout { get; set; }
    /// <summary>Cut to a layout. An empty target publishes the staged layout; a target loads and publishes it directly.</summary>
    public Action<string>? CutLayout { get; set; }
    /// <summary>Move the staged layout by the signed step (+1 forward, -1 back).</summary>
    public Action<int>? StepLayoutPreview { get; set; }
    /// <summary>Select one layout for the preview display. Same as <see cref="PreviewLayout"/> with a target.</summary>
    public Action<string>? SelectLayoutPreview { get; set; }
    /// <summary>Choose the transition the next take uses, by transition name or id.</summary>
    public Action<string>? SetTransition { get; set; }
    /// <summary>Set the transition length in seconds.</summary>
    public Action<double>? SetTransitionSeconds { get; set; }
    /// <summary>Run a saved macro by 1-based number, id or label.</summary>
    public Action<string>? RunMacro { get; set; }
    /// <summary>Update Output: publish the staged game values and layout.</summary>
    public Action? PublishOutput { get; set; }
    /// <summary>Clear the staged camera/layout preview without changing program.</summary>
    public Action? ClearPreview { get; set; }
    /// <summary>Return the camera switch fills to the live output.</summary>
    public Action? ReturnToLive { get; set; }
    /// <summary>Toggle the host's direct/preview mode when it supports one.</summary>
    public Action? TogglePreviewMode { get; set; }
    /// <summary>Talkback: toggle, start or stop a line (target is "1", "2", "3" or a line name; empty uses line 1).</summary>
    public Action<string>? TalkbackToggle { get; set; }
    public Action<string>? TalkbackStart { get; set; }
    public Action<string>? TalkbackStop { get; set; }
    /// <summary>Lighting and venue devices: fire a light cue by id/name/number, black out, or set one device level 0..1.</summary>
    public Action<string>? FireLightCue { get; set; }
    public Action? LightingBlackout { get; set; }
    public Action<string, double>? SetDeviceLevel { get; set; }
    /// <summary>Venue wayfinding/takeover: take over screens, release a takeover, fire a moment, play or stop a playlist.</summary>
    public Action<string>? VenueTakeover { get; set; }
    public Action? VenueReleaseTakeover { get; set; }
    public Action<string>? FireMoment { get; set; }
    public Action<string>? PlayPlaylist { get; set; }
    public Action? StopPlaylist { get; set; }
    /// <summary>Open any Control Room window by name (display-studio, show, live-switch, multiview, talkback, venue, ...).</summary>
    public Action<string>? OpenWindow { get; set; }
    /// <summary>Open the Hardware window for scoreboard controllers (the 🕹 control on the console).</summary>
    public Action? OpenHardware { get; set; }
    /// <summary>Media and stream: put a clip on air, stop media, start or stop the stream.</summary>
    public Action<string>? PlayClip { get; set; }
    public Action? StopMedia { get; set; }
    public Action? StreamStart { get; set; }
    public Action? StreamStop { get; set; }
    /// <summary>T-bar/fader live crossfade: progress 0..1 between the live layout and the staged preview
    /// layout. 0 clears the blend, 1 completes the take and swaps live and preview.</summary>
    public Action<double>? CrossfadeLayout { get; set; }
    /// <summary>Set up a replay further back from live: each press adds the seconds (default 5) to the
    /// Replay Switch fill's rewind point, so two presses is 10 seconds back.</summary>
    public Action<double>? ReplayStepBack { get; set; }
    /// <summary>Move the replay playhead toward live by the seconds (default 5).</summary>
    public Action<double>? ReplayStepForward { get; set; }
    /// <summary>Replay transport and navigation from a console, panel or USB gamepad.</summary>
    public Action? ReplayPlayPause { get; set; }
    public Action? ReplayReturnToLive { get; set; }
    public Action? ReplayFrameBack { get; set; }
    public Action? ReplayFrameForward { get; set; }
    public Action? ReplayFieldBack { get; set; }
    public Action? ReplayFieldForward { get; set; }
    public Action? ReplayMarkIn { get; set; }
    public Action? ReplayMarkOut { get; set; }
    public Action? ReplayPreviousMark { get; set; }
    public Action? ReplayNextMark { get; set; }
    public Action? ReplayTake { get; set; }
    public Action? ReplayClear { get; set; }
    /// <summary>Continuous signed scrub amount: positive moves toward live, negative moves back.</summary>
    public Action<double>? ReplayJog { get; set; }
    public Action? ReplayPreviousCamera { get; set; }
    public Action? ReplayNextCamera { get; set; }
    /// <summary>Load a camera into a Replay Switch fill (camera target, fill letter or empty for the selected fill).</summary>
    public Action<string, string>? SetReplayCamera { get; set; }
    /// <summary>Load a camera into a Camera Switch fill (camera target, fill letter or empty for the selected fill).</summary>
    public Action<string, string>? SetCameraSwitchCamera { get; set; }
    /// <summary>Take a layout state on air (state target, optional layout target).</summary>
    public Action<string, string>? SetLayoutState { get; set; }

    /// <summary>One line describing what is currently on program and in preview, shown on the console.</summary>
    public Func<string>? Summary { get; set; }
    /// <summary>Selectable camera targets for the binding editor (for example "1 · Wide", "2 · Tight").</summary>
    public Func<IReadOnlyList<string>>? Cameras { get; set; }
    public Func<IReadOnlyList<string>>? Layouts { get; set; }
    public Func<IReadOnlyList<string>>? Macros { get; set; }
    public Func<IReadOnlyList<string>>? Transitions { get; set; }
    public Func<IReadOnlyList<string>>? TalkbackLines { get; set; }
    public Func<IReadOnlyList<string>>? Lights { get; set; }
    public Func<IReadOnlyList<string>>? Moments { get; set; }
    public Func<IReadOnlyList<string>>? Playlists { get; set; }
    public Func<IReadOnlyList<string>>? Windows { get; set; }
    public Func<IReadOnlyList<string>>? Devices { get; set; }
    public Func<IReadOnlyList<string>>? Clips { get; set; }
    public Func<IReadOnlyList<string>>? Takeovers { get; set; }
    /// <summary>Saved layout states for the state command (each display's layouts, empty state is Main).</summary>
    public Func<IReadOnlyList<string>>? LayoutStates { get; set; }
    /// <summary>Replay Switch fills (A..L) for the replay camera command.</summary>
    public Func<IReadOnlyList<string>>? ReplayFills { get; set; }
    /// <summary>Camera Switch fills (A..L) for the camera switch command.</summary>
    public Func<IReadOnlyList<string>>? CameraSwitchFills { get; set; }
    /// <summary>Target picker entries for K-Frame frame sources (frame's own source names when connected).</summary>
    public Func<IReadOnlyList<string>>? KFrameSources { get; set; }
    /// <summary>Target picker entries for K-Frame frame macros (frame's own macro names when connected).</summary>
    public Func<IReadOnlyList<string>>? KFrameMacros { get; set; }
    /// <summary>Sends a K-Frame native command (crosspoint, CUT/AUTO, macro, AUX, E-MEM, panel memory).</summary>
    public Func<SwitcherActionRequest, string>? KFrameCommand { get; set; }
    /// <summary>Receives every executed action's one-line result for the host status bar.</summary>
    public Action<string>? Status { get; set; }

    /// <summary>Runs one action request and returns a short description of what happened.</summary>
    public string Execute(SwitcherActionRequest request)
    {
        if (request is null) return "";
        var target = request.Target ?? "";
        try
        {
            switch (request.Command)
            {
                case SwitcherCommandKind.PreviewCamera:
                    PreviewCamera?.Invoke(target);
                    break;
                case SwitcherCommandKind.TakeCamera:
                    TakeCamera?.Invoke(request.BypassPreview);
                    break;
                case SwitcherCommandKind.CutCamera:
                    CutCamera?.Invoke(target);
                    break;
                case SwitcherCommandKind.PreviewLayout:
                case SwitcherCommandKind.SelectLayoutPreview:
                    if (SelectLayoutPreview is not null) SelectLayoutPreview(target);
                    else PreviewLayout?.Invoke(target);
                    break;
                case SwitcherCommandKind.TakeLayout:
                    TakeLayout?.Invoke(request.BypassPreview);
                    break;
                case SwitcherCommandKind.CrossfadeLayout:
                    if (CrossfadeLayout is not null)
                    {
                        CrossfadeLayout(Math.Clamp(request.Value, 0, 1));
                        break;
                    }
                    if (TakeLayout is null) return "Crossfade not attached";
                    TakeLayout(request.BypassPreview);
                    break;
                case SwitcherCommandKind.ReplayStepBack:
                {
                    if (ReplayStepBack is null) return "Replay Switch not attached";
                    var seconds = request.Value > 0 ? request.Value : (request.Binding?.Value > 0 ? request.Binding.Value : 5);
                    seconds = Math.Clamp(seconds, 0.5, 120);
                    ReplayStepBack(seconds);
                    return $"Replay back {seconds:0.##} s";
                }
                case SwitcherCommandKind.ReplayStepForward:
                {
                    if (ReplayStepForward is null) return "Replay controller not attached";
                    var seconds = request.Value > 0 ? request.Value : (request.Binding?.Value > 0 ? request.Binding.Value : 5);
                    seconds = Math.Clamp(seconds, 0.5, 120);
                    ReplayStepForward(seconds);
                    return $"Replay forward {seconds:0.##} s";
                }
                case SwitcherCommandKind.ReplayPlayPause:
                    if (ReplayPlayPause is null) return "Replay controller not attached";
                    ReplayPlayPause();
                    break;
                case SwitcherCommandKind.ReplayReturnToLive:
                    if (ReplayReturnToLive is null) return "Replay controller not attached";
                    ReplayReturnToLive();
                    break;
                case SwitcherCommandKind.ReplayFrameBack:
                    if (ReplayFrameBack is null) return "Replay controller not attached";
                    ReplayFrameBack();
                    break;
                case SwitcherCommandKind.ReplayFrameForward:
                    if (ReplayFrameForward is null) return "Replay controller not attached";
                    ReplayFrameForward();
                    break;
                case SwitcherCommandKind.ReplayFieldBack:
                    if (ReplayFieldBack is null) return "Replay controller not attached";
                    ReplayFieldBack();
                    break;
                case SwitcherCommandKind.ReplayFieldForward:
                    if (ReplayFieldForward is null) return "Replay controller not attached";
                    ReplayFieldForward();
                    break;
                case SwitcherCommandKind.ReplayMarkIn:
                    if (ReplayMarkIn is null) return "Replay controller not attached";
                    ReplayMarkIn();
                    break;
                case SwitcherCommandKind.ReplayMarkOut:
                    if (ReplayMarkOut is null) return "Replay controller not attached";
                    ReplayMarkOut();
                    break;
                case SwitcherCommandKind.ReplayPreviousMark:
                    if (ReplayPreviousMark is null) return "Replay controller not attached";
                    ReplayPreviousMark();
                    break;
                case SwitcherCommandKind.ReplayNextMark:
                    if (ReplayNextMark is null) return "Replay controller not attached";
                    ReplayNextMark();
                    break;
                case SwitcherCommandKind.ReplayTake:
                    if (ReplayTake is null) return "Replay Switch not attached";
                    ReplayTake();
                    break;
                case SwitcherCommandKind.ReplayClear:
                    if (ReplayClear is null) return "Replay Switch not attached";
                    ReplayClear();
                    break;
                case SwitcherCommandKind.ReplayJog:
                    if (ReplayJog is null) return "Replay controller not attached";
                    ReplayJog(request.Value);
                    break;
                case SwitcherCommandKind.ReplayPreviousCamera:
                    if (ReplayPreviousCamera is null) return "Replay controller not attached";
                    ReplayPreviousCamera();
                    break;
                case SwitcherCommandKind.ReplayNextCamera:
                    if (ReplayNextCamera is null) return "Replay controller not attached";
                    ReplayNextCamera();
                    break;
                case SwitcherCommandKind.SetReplayCamera:
                    if (SetReplayCamera is null) return "Replay Switch not attached";
                    SetReplayCamera(target, request.Target2 ?? "");
                    break;
                case SwitcherCommandKind.SetCameraSwitchCamera:
                    if (SetCameraSwitchCamera is null) return "Camera Switch not attached";
                    SetCameraSwitchCamera(target, request.Target2 ?? "");
                    break;
                case SwitcherCommandKind.SetLayoutState:
                    if (SetLayoutState is null) return "Layout states not attached";
                    SetLayoutState(target, request.Target2 ?? "");
                    break;
                case SwitcherCommandKind.CutLayout:
                    CutLayout?.Invoke(target);
                    break;
                case SwitcherCommandKind.StepLayout:
                    StepLayoutPreview?.Invoke(ParseStep(request, target));
                    break;
                case SwitcherCommandKind.SetTransition:
                    SetTransition?.Invoke(target);
                    break;
                case SwitcherCommandKind.SetTransitionSeconds:
                    if (request.Binding?.Continuous == true && request.Value > 0)
                        SetTransitionSeconds?.Invoke(ParseSeconds(request, target));
                    else
                        SetTransitionSeconds?.Invoke(ParseSeconds(request, target));
                    break;
                case SwitcherCommandKind.RunMacro:
                    RunMacro?.Invoke(target.Length > 0 ? target
                        : request.Value != 0 ? request.Value.ToString("0.###", CultureInfo.InvariantCulture) : "1");
                    break;
                case SwitcherCommandKind.PublishOutput:
                    PublishOutput?.Invoke();
                    break;
                case SwitcherCommandKind.ClearPreview:
                    ClearPreview?.Invoke();
                    break;
                case SwitcherCommandKind.ReturnToLive:
                    ReturnToLive?.Invoke();
                    break;
                case SwitcherCommandKind.TogglePreviewMode:
                    TogglePreviewMode?.Invoke();
                    break;
                case SwitcherCommandKind.TalkbackToggle:
                    if (TalkbackToggle is null) return "Talkback not attached";
                    TalkbackToggle(target);
                    break;
                case SwitcherCommandKind.TalkbackStart:
                    if (TalkbackStart is null) return "Talkback not attached";
                    TalkbackStart(target);
                    break;
                case SwitcherCommandKind.TalkbackStop:
                    if (TalkbackStop is null) return "Talkback not attached";
                    TalkbackStop(target);
                    break;
                case SwitcherCommandKind.FireLightCue:
                    if (FireLightCue is null) return "Lighting not attached";
                    FireLightCue(target);
                    break;
                case SwitcherCommandKind.LightingBlackout:
                    if (LightingBlackout is null) return "Lighting not attached";
                    LightingBlackout();
                    break;
                case SwitcherCommandKind.SetDeviceLevel:
                    if (SetDeviceLevel is null) return "Devices not attached";
                    SetDeviceLevel(target, Math.Clamp(request.Value, 0, 1));
                    break;
                case SwitcherCommandKind.VenueTakeover:
                    if (VenueTakeover is null) return "Venue takeover not attached";
                    VenueTakeover(target);
                    break;
                case SwitcherCommandKind.VenueReleaseTakeover:
                    if (VenueReleaseTakeover is null) return "Venue takeover not attached";
                    VenueReleaseTakeover();
                    break;
                case SwitcherCommandKind.FireMoment:
                    if (FireMoment is null) return "Venue moments not attached";
                    FireMoment(target);
                    break;
                case SwitcherCommandKind.PlayPlaylist:
                    if (PlayPlaylist is null) return "Venue playlists not attached";
                    PlayPlaylist(target);
                    break;
                case SwitcherCommandKind.StopPlaylist:
                    if (StopPlaylist is null) return "Venue playlists not attached";
                    StopPlaylist();
                    break;
                case SwitcherCommandKind.OpenWindow:
                    if (OpenWindow is null) return "Windows not attached";
                    OpenWindow(target);
                    break;
                case SwitcherCommandKind.PlayClip:
                    if (PlayClip is null) return "Media not attached";
                    PlayClip(target);
                    break;
                case SwitcherCommandKind.StopMedia:
                    if (StopMedia is null) return "Media not attached";
                    StopMedia();
                    break;
                case SwitcherCommandKind.StreamStart:
                    if (StreamStart is null) return "Stream not attached";
                    StreamStart();
                    break;
                case SwitcherCommandKind.StreamStop:
                    if (StreamStop is null) return "Stream not attached";
                    StreamStop();
                    break;
                case SwitcherCommandKind.KFrameCrosspoint:
                case SwitcherCommandKind.KFrameCut:
                case SwitcherCommandKind.KFrameAuto:
                case SwitcherCommandKind.KFrameMacro:
                case SwitcherCommandKind.KFrameMacroStop:
                case SwitcherCommandKind.KFrameAux:
                case SwitcherCommandKind.KFrameEMem:
                case SwitcherCommandKind.KFramePanelMem:
                    if (KFrameCommand is null) return "K-Frame not attached";
                    return KFrameCommand(request);
                default:
                    return "Not bound";
            }
            var label = SwitcherCommands.Label(request.Command);
            if (target.Length > 0) label += $" · {target}";
            var second = request.Target2 ?? "";
            if (second.Length > 0 && request.Command is SwitcherCommandKind.SetReplayCamera
                    or SwitcherCommandKind.SetCameraSwitchCamera or SwitcherCommandKind.SetLayoutState)
                label += $" · {second}";
            if (request.Command == SwitcherCommandKind.SetTransitionSeconds)
                label = $"Transition {ParseSeconds(request, target):0.##} s";
            if (request.Command == SwitcherCommandKind.CrossfadeLayout)
                label = $"Crossfade {Math.Clamp(request.Value, 0, 1) * 100:0}%";
            if (request.Command == SwitcherCommandKind.ReplayJog)
                label = $"Replay jog {request.Value:+0.###;-0.###;0}";
            if (request.BypassPreview) label += " · direct";
            return label;
        }
        catch (Exception ex)
        {
            return $"{SwitcherCommands.Label(request.Command)} failed: {ex.Message}";
        }
    }

    static int ParseStep(SwitcherActionRequest request, string target)
    {
        if (int.TryParse(target, NumberStyles.Integer, CultureInfo.InvariantCulture, out var direct)) return direct;
        if (double.IsFinite(request.Value) && Math.Abs(request.Value) > 0.0001)
            return Math.Sign(request.Value) * Math.Max(1, (int)Math.Round(Math.Abs(request.Value)));
        return 1;
    }

    static double ParseSeconds(SwitcherActionRequest request, string target)
    {
        if (double.TryParse(target, NumberStyles.Float, CultureInfo.InvariantCulture, out var text)) return Math.Clamp(text, 0, 30);
        if (double.IsFinite(request.Value)) return Math.Clamp(request.Value, 0, 30);
        return 0.5;
    }
}

/// <summary>
/// Runs the production switcher: loads and saves production-switcher.json, reads hardware events
/// from MIDI (DeviceHub/winmm), a TCP line-protocol port or a serial port, and sends each bound
/// action to the host on the UI dispatcher. The service can run with no window open.
/// </summary>
public sealed class SwitcherConsoleService : IDisposable
{
    readonly DeviceHub _hub = new();
    readonly object _gate = new();
    TcpListener? _listener;
    CancellationTokenSource? _networkCancel;
    SerialPort? _serial;
    SwitcherNativeNetwork? _native;
    readonly List<StreamDeckHid> _decks = new();
    readonly List<LoupedeckHid> _loupedecks = new();
    readonly object _loupGate = new();
    readonly List<UsbHidController> _usbHid = new();
    readonly object _usbHidGate = new();
    GlobalKeyCapture? _keyCapture;
    readonly List<TcpClient> _lineClients = new();
    readonly object _clientsGate = new();
    // Active controls for MIDI pad/button LED feedback, and the output device the lights went to.
    readonly HashSet<string> _activeControls = new(StringComparer.OrdinalIgnoreCase);
    readonly object _activeGate = new();
    readonly object _lightGate = new();
    int _midiLightDevice = int.MinValue;
    bool _started;
    bool _disposed;

    public SwitcherConsoleActions Actions { get; }
    public SwitcherConsoleRouter Router { get; } = new();
    public SwitcherConsoleDocument Document { get; private set; }
    public string LastStatus { get; private set; } = "Production switcher ready.";
    /// <summary>True while the next control event is captured for binding (the window shows it).</summary>
    public bool LearnMode { get; set; }

    /// <summary>Raised after an action runs, with its one-line description.</summary>
    public event Action<string>? LastEventChanged;
    /// <summary>Raised when the document is replaced or reloaded.</summary>
    public event Action? DocumentChanged;
    /// <summary>Raised for every physical control event, even when nothing is bound (used by Learn).</summary>
    public event Action<string, double, string>? ControlObserved;
    public event Action<string>? StatusChanged;

    public SwitcherConsoleService(SwitcherConsoleActions? actions = null)
    {
        Actions = actions ?? new SwitcherConsoleActions();
        Document = SwitcherConsoleStore.Load();
    }

    public bool IsStarted { get { lock (_gate) return _started; } }

    /// <summary>What the connection lines currently say (MIDI / network / serial).</summary>
    public string ConnectionText { get; private set; } = "Not connected.";

    public void Start()
    {
        lock (_gate)
        {
            if (_started || _disposed) return;
            _started = true;
        }
        _hub.MidiMessage += OnMidi;
        var notes = new List<string>();
        if (Document.EnableMidi)
        {
            var opened = _hub.TryOpenMidiInput(Document.MidiDeviceIndex, out var midiMessage);
            if (opened || _hub.MidiInputOpen) notes.Add(midiMessage.Length > 0 ? midiMessage : "MIDI inputs listening");
            else notes.Add(string.IsNullOrWhiteSpace(midiMessage) ? "MIDI input unavailable" : midiMessage);
        }
        if (Document.EnableNetwork) notes.Add(StartNetworkListener());
        if (Document.EnableSerial) notes.Add(StartSerial());
        if (Document.NativeDevice != SwitcherNativeDevice.None)
        {
            if (string.IsNullOrWhiteSpace(Document.NativeHost))
                notes.Add("Native network host not set");
            else
                notes.Add(StartNativeNetwork());
        }
        if (Document.EnableStreamDeck)
        {
            var deckNote = StartStreamDecks();
            if (deckNote.Length > 0) notes.Add(deckNote);
        }
        if (Document.EnableLoupedeck)
        {
            var loupNote = StartLoupedecks();
            if (loupNote.Length > 0) notes.Add(loupNote);
        }
        if (Document.EnableUsbHid)
        {
            var usbNote = StartUsbHid();
            if (usbNote.Length > 0) notes.Add(usbNote);
        }
        if (Document.EnableGlobalKeys) StartGlobalKeys();
        SetConnection(notes.Count == 0 ? "No input enabled — use the on-screen console." : string.Join(" · ", notes));
        PublishLabels();
        PublishMidiLights();
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (!_started) return;
            _started = false;
        }
        _hub.MidiMessage -= OnMidi;
        try { _hub.CloseMidiInputs(); } catch { }
        StopNetworkListener();
        StopSerial();
        StopNativeNetwork();
        StopStreamDecks();
        StopLoupedecks();
        StopUsbHid();
        StopGlobalKeys();
        ClearMidiLights();
        SetConnection("Stopped.");
    }

    /// <summary>Starts or stops the hardware inputs to match the document after a settings change.</summary>
    public void RestartInputs()
    {
        if (_disposed) return;
        var wasStarted = IsStarted;
        if (wasStarted) Stop();
        if (wasStarted) Start();
    }

    /// <summary>Re-reads production-switcher.json from disk.</summary>
    public SwitcherConsoleDocument Reload()
    {
        Document = SwitcherConsoleStore.Load();
        Router.Reset();
        DocumentChanged?.Invoke();
        if (IsStarted) RestartInputs();
        return Document;
    }

    /// <summary>Saves the current document without reconnecting inputs, and sends the LED labels to hardware.</summary>
    public void SaveDocument()
    {
        try { SwitcherConsoleStore.Save(Document); }
        catch (Exception ex) { SetStatus($"Could not save switcher settings: {ex.Message}"); }
        PublishLabels();
        PublishMidiLights();
    }

    /// <summary>
    /// The profile control ids that should light on a MIDI panel's pad or button LEDs. The host
    /// calls this when the live program camera, the staged preview camera or the live layout moves.
    /// A plain id lights the control; the optional prefixes <c>program:</c> and <c>preview:</c>
    /// let a Launchpad show the live source in red and the staged source in amber.
    /// </summary>
    public void SetActiveControls(IEnumerable<string>? controlIds)
    {
        if (_disposed) return;
        lock (_activeGate)
        {
            _activeControls.Clear();
            foreach (var raw in controlIds ?? [])
            {
                var clean = (raw ?? "").Trim();
                if (clean.Length > 0) _activeControls.Add(clean);
            }
        }
        PublishMidiLights();
    }

    /// <summary>The current active control ids, for tests and the host.</summary>
    public IReadOnlyCollection<string> ActiveControls
    {
        get { lock (_activeGate) return _activeControls.ToArray(); }
    }

    /// <summary>
    /// Sends pad/button LED feedback to the MIDI output that drives the panel's lights: active
    /// controls are lit and every other known MIDI control is turned off. The panel model is read
    /// from the output device name (Launchpad, APC, nanoKONTROL, X-Touch) and the active profile,
    /// and the messages are best effort: untested on real hardware, and boards with no LED output
    /// simply ignore them.
    /// </summary>
    public void PublishMidiLights()
    {
        if (_disposed) return;
        lock (_lightGate)
        {
            var device = MidiLightDevice();
            var old = _midiLightDevice;
            if (old != int.MinValue && old != device && old >= 0)
            {
                // The lights moved to another output or were turned off: darken the old panel first.
                var offMessages = MidiLightMessages(old, null);
                if (offMessages.Count > 0) _hub.SendMidiShort(old, offMessages, out _);
                _hub.CloseMidiOutput(old);
            }
            _midiLightDevice = device;
            if (!IsStarted || !Document.EnableMidiLights || device < 0) return;
            HashSet<string> active;
            lock (_activeGate) active = new HashSet<string>(_activeControls, StringComparer.OrdinalIgnoreCase);
            var messages = MidiLightMessages(device, active);
            if (messages.Count > 0 && !_hub.SendMidiShort(device, messages, out var error) && error.Length > 0)
                LastStatus = $"MIDI lights: {error}";
        }
        PublishLoupedeckLights();
    }

    /// <summary>Opens every connected Loupedeck-type panel and starts its button events.
    /// <see cref="SwitcherConsoleDocument.LoupedeckHost"/> adds a panel on old 0.1.x network firmware.
    /// </summary>
    string StartLoupedecks()
    {
        StopLoupedecks();
        IReadOnlyList<LoupedeckHid> found;
        try { found = LoupedeckHid.Discover(Document.LoupedeckHost ?? ""); }
        catch { return ""; }
        if (found.Count == 0) return "";
        lock (_loupGate)
        {
            for (var index = 0; index < found.Count; index++)
            {
                var panel = found[index];
                var panelNumber = index;
                panel.ButtonChanged += (button, pressed) => OnLoupButton(panelNumber, button, pressed);
                panel.DialTurned += (dial, delta) => OnLoupDial(panelNumber, dial, delta);
                panel.TouchChanged += (zone, pressed) => OnLoupTouch(panelNumber, zone, pressed);
                try { panel.SetBrightness(Document.LoupedeckBrightness); } catch { }
                _loupedecks.Add(panel);
            }
        }
        PublishLoupedeckLights();
        return "Loupedeck USB: " + string.Join(", ", found.Select(panel => panel.Model));
    }

    void StopLoupedecks()
    {
        List<LoupedeckHid> panels;
        lock (_loupGate)
        {
            panels = _loupedecks.ToList();
            _loupedecks.Clear();
        }
        foreach (var panel in panels)
        {
            try { panel.SetAllOff(); } catch { }
            try { panel.Dispose(); } catch { }
        }
    }

    void OnLoupButton(int panelIndex, int button, bool pressed)
    {
        if (_disposed) return;
        var id = panelIndex == 0 ? $"loup:btn:{button + 1}" : $"loup:{panelIndex + 1}:btn:{button + 1}";
        ProcessControl(id, pressed ? 1 : 0, "loupedeck");
        if (!pressed || !Document.LoupedeckVibration) return;
        // Pulse the vibration motor on a button press only: buzzing on every touch or dial detent would be constant.
        LoupedeckHid? panel;
        lock (_loupGate) panel = panelIndex >= 0 && panelIndex < _loupedecks.Count ? _loupedecks[panelIndex] : null;
        try { panel?.Vibrate(); } catch { }
    }

    /// <summary>A dial turned: each detent pulses the clockwise (cw) or counter-clockwise (ccw) control.</summary>
    void OnLoupDial(int panelIndex, int dial, int delta)
    {
        if (_disposed || delta == 0) return;
        var steps = Math.Clamp(Math.Abs(delta), 1, 3);
        var direction = delta > 0 ? "cw" : "ccw";
        var id = panelIndex == 0 ? $"loup:dial:{dial + 1}:{direction}" : $"loup:{panelIndex + 1}:dial:{dial + 1}:{direction}";
        for (var step = 0; step < steps; step++)
        {
            ProcessControl(id, 1, "loupedeck");
            ProcessControl(id, 0, "loupedeck");
        }
    }

    void OnLoupTouch(int panelIndex, int zone, bool pressed)
    {
        if (_disposed) return;
        var id = panelIndex == 0 ? $"loup:touch:{zone + 1}" : $"loup:{panelIndex + 1}:touch:{zone + 1}";
        ProcessControl(id, pressed ? 1 : 0, "loupedeck");
    }

    /// <summary>Draws the LED labels on each Loupedeck touch screen: one label per touch zone from the profile's loup:touch controls.</summary>
    void PublishLoupedeckLabels()
    {
        List<LoupedeckHid> panels;
        lock (_loupGate) panels = _loupedecks.ToList();
        foreach (var panel in panels)
        {
            var labels = new List<string>();
            for (var zone = 1; zone <= panel.TouchZoneCount; zone++)
                labels.Add(SwitcherLabels.TextFor(Document, $"loup:touch:{zone}"));
            try { panel.SetLabels(labels); } catch { }
        }
    }

    /// <summary>Opens every connected generic USB HID button box, pedal, gamepad or joystick.</summary>
    string StartUsbHid()
    {
        StopUsbHid();
        IReadOnlyList<UsbHidController> found;
        try { found = UsbHidController.Discover(); }
        catch { return ""; }
        if (found.Count == 0) return "";
        lock (_usbHidGate)
        {
            for (var index = 0; index < found.Count; index++)
            {
                var controller = found[index];
                var controllerNumber = index;
                controller.ButtonChanged += (button, pressed) => OnUsbHidButton(controllerNumber, button, pressed);
                controller.AxisChanged += (axis, value) => OnUsbHidAxis(controllerNumber, axis, value);
                _usbHid.Add(controller);
            }
        }
        return "USB HID: " + string.Join(", ", found.Select(controller => controller.Name));
    }

    void StopUsbHid()
    {
        List<UsbHidController> controllers;
        lock (_usbHidGate)
        {
            controllers = _usbHid.ToList();
            _usbHid.Clear();
        }
        foreach (var controller in controllers)
        {
            try { controller.Dispose(); } catch { }
        }
    }

    void OnUsbHidButton(int controllerIndex, int button, bool pressed)
    {
        if (_disposed) return;
        var id = controllerIndex == 0 ? $"hid:btn:{button + 1}" : $"hid:{controllerIndex + 1}:btn:{button + 1}";
        ProcessControl(id, pressed ? 1 : 0, "usbhid");
    }

    void OnUsbHidAxis(int controllerIndex, int axis, double value)
    {
        if (_disposed) return;
        var id = controllerIndex == 0 ? $"hid:axis:{axis + 1}" : $"hid:{controllerIndex + 1}:axis:{axis + 1}";
        ProcessControl(id, Math.Clamp(value, 0, 1), "usbhid");
    }

    /// <summary>Catches bound keyboard keys from any ScorePlus window in front (X-Keys style panels).</summary>
    void StartGlobalKeys()
    {
        StopGlobalKeys();
        try
        {
            _keyCapture = new GlobalKeyCapture();
            _keyCapture.KeyChanged += OnGlobalKey;
            _keyCapture.Start();
        }
        catch { StopGlobalKeys(); }
    }

    void StopGlobalKeys()
    {
        var capture = _keyCapture;
        _keyCapture = null;
        if (capture is null) return;
        try { capture.KeyChanged -= OnGlobalKey; } catch { }
        try { capture.Dispose(); } catch { }
    }

    void OnGlobalKey(string name, bool pressed)
    {
        if (_disposed || string.IsNullOrWhiteSpace(name)) return;
        // The console window handles its own keys when it has focus, so do not fire twice.
        var consoleActive = Application.Current?.Windows.OfType<SwitcherConsoleWindow>().Any(window => window.IsActive) == true;
        if (consoleActive) return;
        ProcessControl("key:" + name, pressed ? 1 : 0, "keyboard");
    }

    /// <summary>
    /// Lights the RGB buttons of connected Loupedeck-type panels: the live (program) source red,
    /// the staged preview source amber, and any other active control green. Buttons past a panel's
    /// LED count are left alone (only the first eight buttons on a Live/CT/RSC have colours).
    /// </summary>
    void PublishLoupedeckLights()
    {
        if (_disposed) return;
        List<LoupedeckHid> panels;
        lock (_loupGate) panels = _loupedecks.ToList();
        if (panels.Count == 0) return;
        HashSet<string> active;
        lock (_activeGate) active = new HashSet<string>(_activeControls, StringComparer.OrdinalIgnoreCase);
        for (var panelIndex = 0; panelIndex < panels.Count; panelIndex++)
        {
            var panel = panels[panelIndex];
            for (var button = 0; button < panel.LedCount; button++)
            {
                var id = panelIndex == 0 ? $"loup:btn:{button + 1}" : $"loup:{panelIndex + 1}:btn:{button + 1}";
                string? color = null;
                if (active.Contains("program:" + id)) color = "#FF3B30";
                else if (active.Contains(id) || active.Contains("preview:" + id)) color = "#38D7A3";
                try { panel.SetButtonColor(button, color); } catch { }
            }
        }
        PublishLoupedeckLabels();
    }

    /// <summary>Turns every LED off and closes the MIDI output used for lights.</summary>
    void ClearMidiLights()
    {
        lock (_lightGate)
        {
            var device = _midiLightDevice;
            _midiLightDevice = int.MinValue;
            if (device < 0) return;
            var messages = MidiLightMessages(device, null);
            if (messages.Count > 0) _hub.SendMidiShort(device, messages, out _);
            _hub.CloseMidiOutput(device);
        }
    }

    /// <summary>Which MIDI output gets LED feedback: an explicit device, else the MIDI label output,
    /// else the first MIDI output on this machine. -1 when lights are off or no output exists.</summary>
    int MidiLightDevice()
    {
        if (!Document.EnableMidiLights) return -1;
        var outputs = DeviceHub.MidiOutputDevices();
        if (outputs.Count == 0) return -1;
        if (Document.MidiLedDeviceIndex >= 0)
            return outputs.Any(device => device.Index == Document.MidiLedDeviceIndex) ? Document.MidiLedDeviceIndex : -1;
        if (Document.MidiLabelDeviceIndex >= 0 && outputs.Any(device => device.Index == Document.MidiLabelDeviceIndex))
            return Document.MidiLabelDeviceIndex;
        return outputs[0].Index;
    }

    /// <summary>Builds the note-on/note-off and CC messages that light or darken every known MIDI control.</summary>
    List<(byte Status, byte Data1, byte Data2)> MidiLightMessages(int device, HashSet<string>? active)
    {
        var outputName = DeviceHub.MidiOutputDevices().FirstOrDefault(item => item.Index == device)?.Name
            ?.ToUpperInvariant() ?? "";
        var profileId = (Document.ActiveProfileId ?? "").ToUpperInvariant();
        var launchpad = outputName.Contains("LAUNCHPAD", StringComparison.Ordinal)
            || profileId.Contains("LAUNCHPAD", StringComparison.Ordinal);
        var messages = new List<(byte Status, byte Data1, byte Data2)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var control in Document.Profile.Controls) seen.Add(control.Id);
        foreach (var binding in Document.Bindings) seen.Add(binding.ControlId);
        foreach (var id in seen)
        {
            if (!SwitcherMidi.TryParseControlId(id, out var isNote, out var number)) continue;
            var lit = false;
            var program = false;
            if (active is not null)
            {
                if (active.Contains("program:" + id)) { lit = true; program = true; }
                else lit = active.Contains(id) || active.Contains("preview:" + id);
            }
            if (isNote)
            {
                // Note on channel 1; velocity 0 is the standard "LED off".
                // Launchpad lit = red for the live (program) source, amber for preview or plain ids;
                // APC Mini, nanoKONTROL, X-Touch and generic pads: 127 = on, 0 = off.
                byte velocity = 0;
                if (lit) velocity = launchpad ? (program ? (byte)127 : (byte)60) : (byte)127;
                messages.Add((0x90, (byte)number, velocity));
            }
            else
            {
                // CC buttons and LED rings: 127 lights, 0 turns off.
                messages.Add((0xB0, (byte)number, lit ? (byte)127 : (byte)0));
            }
        }
        return messages;
    }

    /// <summary>
    /// Sends every LED label to the connected hardware: LABEL lines to line-protocol clients and
    /// serial panels, and input source names to an ATEM switcher.
    /// </summary>
    public void PublishLabels()
    {
        if (_disposed || !Document.LabelOutput) return;
        var serial = _serial;
        if (serial is { IsOpen: true })
        {
            var text = LabelLines();
            if (text.Length > 0)
                try { serial.Write(text); } catch { }
        }
        List<TcpClient> clients;
        lock (_clientsGate) clients = _lineClients.ToList();
        foreach (var client in clients) SendLabels(client);
        if (Document.MidiLabelDeviceIndex >= 0)
        {
            var entries = SwitcherLabels.MidiLabelEntries(Document);
            if (entries.Count > 0)
            {
                var deviceName = DeviceHub.MidiOutputDevices()
                    .FirstOrDefault(device => device.Index == Document.MidiLabelDeviceIndex)?.Name;
                var messages = SwitcherLabels.MidiMessages(Document.MidiLabelFormat, deviceName, entries);
                if (!_hub.SendMidiSysEx(Document.MidiLabelDeviceIndex, messages, out var midiError)
                    && midiError.Length > 0)
                    LastStatus = $"MIDI labels: {midiError}";
            }
        }
        if (_decks.Count > 0)
        {
            var deckEntries = LabelEntries().ToList();
            foreach (var deck in _decks)
            {
                try
                {
                    for (var key = 0; key < deck.KeyCount; key++)
                        deck.SetKeyLabel(key, key < deckEntries.Count ? deckEntries[key].Label : "");
                    if (deck.HasTouchStrip)
                    {
                        var stripLabels = new List<string>();
                        for (var zone = 1; zone <= deck.TouchZoneCount; zone++)
                            stripLabels.Add(SwitcherLabels.TextFor(Document, $"deck:touch:{zone}"));
                        deck.SetStripLabels(stripLabels);
                    }
                }
                catch { }
            }
        }
        var native = _native;
        if (native is null || Document.NativeDevice != SwitcherNativeDevice.BlackmagicAtem) return;
        foreach (var (controlId, label) in LabelEntries())
            if (SwitcherLabels.AtemInputSource(controlId, out var source))
                native.SetInputName(source, SwitcherLabels.AtemName(label), SwitcherLabels.AtemShortName(label));
    }

    /// <summary>Opens every connected Stream Deck panel and starts its key events.</summary>
    string StartStreamDecks()
    {
        StopStreamDecks();
        IReadOnlyList<StreamDeckHid> found;
        try { found = StreamDeckHid.Discover(); }
        catch { return ""; }
        if (found.Count == 0) return "";
        for (var index = 0; index < found.Count; index++)
        {
            var deck = found[index];
            var deckNumber = index;
            deck.KeyChanged += (key, pressed) => OnDeckKey(deckNumber, key, pressed);
            deck.DialTurned += (dial, delta) => OnDeckDial(deckNumber, dial, delta);
            deck.DialPressed += (dial, pressed) => OnDeckDialPress(deckNumber, dial, pressed);
            deck.TouchChanged += (zone, pressed) => OnDeckTouch(deckNumber, zone, pressed);
            _decks.Add(deck);
        }
        return "Stream Deck USB: " + string.Join(", ", _decks.Select(deck => deck.Name));
    }

    void StopStreamDecks()
    {
        foreach (var deck in _decks)
        {
            try { deck.Dispose(); } catch { }
        }
        _decks.Clear();
    }

    void OnDeckKey(int deckIndex, int key, bool pressed)
    {
        if (_disposed) return;
        var id = deckIndex == 0 ? $"deck:key:{key + 1}" : $"deck:{deckIndex + 1}:key:{key + 1}";
        ProcessControl(id, pressed ? 1 : 0, "streamdeck");
    }

    /// <summary>A Stream Deck Plus dial turned: each step pulses the clockwise (cw) or counter-clockwise (ccw) control.</summary>
    void OnDeckDial(int deckIndex, int dial, int delta)
    {
        if (_disposed || delta == 0) return;
        var steps = Math.Clamp(Math.Abs(delta), 1, 3);
        var direction = delta > 0 ? "cw" : "ccw";
        var id = deckIndex == 0 ? $"deck:dial:{dial + 1}:{direction}" : $"deck:{deckIndex + 1}:dial:{dial + 1}:{direction}";
        for (var step = 0; step < steps; step++)
        {
            ProcessControl(id, 1, "streamdeck");
            ProcessControl(id, 0, "streamdeck");
        }
    }

    /// <summary>A Stream Deck Plus dial pressed or released.</summary>
    void OnDeckDialPress(int deckIndex, int dial, bool pressed)
    {
        if (_disposed) return;
        var id = deckIndex == 0 ? $"deck:dial:{dial + 1}:push" : $"deck:{deckIndex + 1}:dial:{dial + 1}:push";
        ProcessControl(id, pressed ? 1 : 0, "streamdeck");
    }

    /// <summary>A Stream Deck Plus touch strip zone tapped (or dragged to).</summary>
    void OnDeckTouch(int deckIndex, int zone, bool pressed)
    {
        if (_disposed) return;
        var id = deckIndex == 0 ? $"deck:touch:{zone + 1}" : $"deck:{deckIndex + 1}:touch:{zone + 1}";
        ProcessControl(id, pressed ? 1 : 0, "streamdeck");
    }

    IEnumerable<(string ControlId, string Label)> LabelEntries()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var control in Document.Profile.Controls)
        {
            if (!seen.Add(control.Id)) continue;
            yield return (control.Id, SwitcherLabels.TextFor(Document, control.Id));
        }
        // Learned controls outside the loaded panel profile have no on-screen plate; send them
        // only when the operator typed an LED label for them.
        foreach (var binding in Document.Bindings)
        {
            if (!seen.Add(binding.ControlId) || binding.LedLabel.Length == 0) continue;
            yield return (binding.ControlId, binding.LedLabel);
        }
    }

    string LabelLines()
    {
        if (!Document.LabelOutput) return "";
        var builder = new StringBuilder();
        foreach (var (controlId, label) in LabelEntries())
            builder.Append(SwitcherLabels.Line(controlId, label)).Append('\n');
        return builder.ToString();
    }

    void SendLabels(TcpClient client)
    {
        try
        {
            var text = LabelLines();
            if (text.Length == 0) return;
            var stream = client.GetStream();
            var bytes = Encoding.UTF8.GetBytes(text);
            stream.Write(bytes, 0, bytes.Length);
        }
        catch { }
    }

    /// <summary>Replaces the document, saves it and applies new input settings at once.</summary>
    public void ApplyDocument(SwitcherConsoleDocument document)
    {
        Document = document?.Copy() ?? SwitcherConsoleStore.Default();
        Document.Normalize();
        Router.Reset();
        SaveDocument();
        DocumentChanged?.Invoke();
        if (IsStarted || Document.EnableNetwork || Document.EnableSerial || Document.EnableStreamDeck
            || Document.EnableLoupedeck || Document.EnableUsbHid || Document.EnableGlobalKeys
            || Document.NativeDevice != SwitcherNativeDevice.None) RestartInputs();
    }

    /// <summary>Runs one request directly (used by the quick macro and show strip on the console).</summary>
    public string RunRequest(SwitcherActionRequest request)
    {
        if (_disposed || request is null) return "";
        var text = "";
        void Run()
        {
            text = Actions.Execute(request);
            LastStatus = text;
            LastEventChanged?.Invoke(text);
            Actions.Status?.Invoke(text);
            SetStatus(text, fromEvent: true);
        }
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess()) dispatcher.Invoke(Run);
        else Run();
        return text;
    }

    /// <summary>Processes one control event (from any source) and runs every bound action.</summary>
    public bool ProcessControl(string? controlId, double value, string source = "panel")
    {
        if (_disposed || string.IsNullOrWhiteSpace(controlId)) return false;
        var id = controlId.Trim();
        if (!double.IsFinite(value)) value = 0;
        ControlObserved?.Invoke(id, value, source);
        if (LearnMode) return false;
        var requests = Router.Process(Document, id, value, source, Actions.CrossfadeLayout is not null);
        if (requests.Count == 0) return false;
        foreach (var request in requests)
        {
            var captured = request;
            Post(() =>
            {
                var text = Actions.Execute(captured);
                LastStatus = text;
                LastEventChanged?.Invoke(text);
                Actions.Status?.Invoke(text);
                SetStatus(text, fromEvent: true);
            });
        }
        return true;
    }

    void OnMidi(int status, int data1, int data2)
    {
        if (_disposed) return;
        if (SwitcherMidi.TryMap(status, data1, data2, out var controlId, out var value))
            ProcessControl(controlId, value, "MIDI");
    }

    string StartNativeNetwork()
    {
        try
        {
            StopNativeNetwork();
            var client = new SwitcherNativeNetwork(Document.NativeDevice, Document.NativeHost, Document.NativePort);
            client.Control += OnNativeControl;
            _native = client;
            var text = client.Start();
            return string.IsNullOrWhiteSpace(text) ? $"Native {Document.NativeDevice} control" : text;
        }
        catch (Exception ex)
        {
            StopNativeNetwork();
            return $"Native network could not start: {ex.Message}";
        }
    }

    void StopNativeNetwork()
    {
        var client = _native;
        _native = null;
        if (client is null) return;
        try { client.Control -= OnNativeControl; } catch { }
        try { client.Stop(); } catch { }
        try { client.Dispose(); } catch { }
    }

    void OnNativeControl(string controlId, double value)
    {
        if (_disposed) return;
        ProcessControl(controlId, value, "native");
    }

    /// <summary>Target picker entries for K-Frame sources: the frame's own source names when connected.</summary>
    public IReadOnlyList<string> KFrameSourceChoices() =>
        _native?.KFrameState.SourceChoices() ?? new KFrameState().SourceChoices();

    /// <summary>Target picker entries for K-Frame macros: the frame's own macro names when connected.</summary>
    public IReadOnlyList<string> KFrameMacroChoices() =>
        _native?.KFrameState.MacroChoices() ?? new KFrameState().MacroChoices();

    /// <summary>Frame source name for an LED plate (empty when the frame is not connected or has no name).</summary>
    public string KFrameSourceLabel(int source) => _native?.KFrameState.SourceName(source) ?? "";

    /// <summary>Changes whenever the connected frame sends source or macro names (for LED refresh).</summary>
    public int KFrameNamesVersion => _native?.KFrameState.LabelsVersion ?? 0;

    /// <summary>Runs one K-Frame command binding against the connected frame and returns a one-line result.</summary>
    public string ExecuteKFrame(SwitcherActionRequest request)
    {
        if (request is null) return "";
        var native = _native;
        if (native is null || Document.NativeDevice != SwitcherNativeDevice.KFrame)
            return "K-Frame is not connected. Choose Native: Grass Valley K-Frame (CPL), set the frame address and apply.";
        var target = (request.Target ?? "").Trim();
        var second = (request.Target2 ?? "").Trim();
        try
        {
            switch (request.Command)
            {
                case SwitcherCommandKind.KFrameCrosspoint:
                    if (!KFrameCpl.TryReadNumber(target, 1, 809, out var source))
                        return "K-Frame: choose a source 1-809.";
                    return native.SendKFrameCrosspoint(second.Length == 0 ? "PGM-A" : second, source);
                case SwitcherCommandKind.KFrameCut:
                    return native.SendKFrameTransition(target.Length == 0 ? "PGM" : target, auto: false);
                case SwitcherCommandKind.KFrameAuto:
                    return native.SendKFrameTransition(target.Length == 0 ? "PGM" : target, auto: true);
                case SwitcherCommandKind.KFrameMacro:
                    if (!KFrameCpl.TryReadNumber(target, 1, 999, out var macro))
                        return "K-Frame: choose a macro 1-999.";
                    return native.SendKFrameMacro(macro);
                case SwitcherCommandKind.KFrameMacroStop:
                    if (!KFrameCpl.TryReadNumber(target, 1, 999, out var stopMacro))
                        return "K-Frame: choose a macro 1-999.";
                    return native.SendKFrameMacro(stopMacro, stop: true);
                case SwitcherCommandKind.KFrameAux:
                    if (!KFrameCpl.TryReadNumber(target, 1, 96, out var aux))
                        return "K-Frame: choose an AUX 1-96.";
                    if (!KFrameCpl.TryReadNumber(second, 1, 850, out var auxSource))
                        return "K-Frame: choose an AUX source 1-850 as the second target.";
                    return native.SendKFrameAux(aux, auxSource);
                case SwitcherCommandKind.KFrameEMem:
                    if (!KFrameCpl.TryReadNumber(target, 0, 999, out var register))
                        return "K-Frame: choose an E-MEM register 0-999.";
                    return native.SendKFrameEMem(register);
                case SwitcherCommandKind.KFramePanelMem:
                    if (!KFrameCpl.TryReadNumber(target, 1, 99, out var panelRegister))
                        return "K-Frame: choose a panel memory register 1-99.";
                    return native.SendKFramePanelMem(panelRegister);
                default:
                    return "Not a K-Frame command.";
            }
        }
        catch (Exception ex)
        {
            return $"K-Frame command failed: {ex.Message}";
        }
    }

    string StartNetworkListener()
    {
        try
        {
            var port = Document.NetworkPort is > 0 and <= 65535 ? Document.NetworkPort : 8795;
            _listener = new TcpListener(IPAddress.Any, port);
            _listener.Start();
            _networkCancel = new CancellationTokenSource();
            var cancel = _networkCancel.Token;
            _ = Task.Run(() => AcceptLoopAsync(_listener!, cancel));
            return $"Network line protocol on port {port}";
        }
        catch (Exception ex)
        {
            _listener = null;
            return $"Network port could not open: {ex.Message}";
        }
    }

    async Task AcceptLoopAsync(TcpListener listener, CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested && !_disposed)
        {
            try
            {
                var client = await listener.AcceptTcpClientAsync(cancel);
                _ = Task.Run(() => ReadClientAsync(client, cancel));
            }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException)
            {
                if (cancel.IsCancellationRequested) return;
            }
            catch { return; }
        }
    }

    async Task ReadClientAsync(TcpClient client, CancellationToken cancel)
    {
        lock (_clientsGate) _lineClients.Add(client);
        // A panel that connects gets every LED label at once so its display matches the console.
        SendLabels(client);
        try
        {
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (!cancel.IsCancellationRequested && !_disposed)
            {
                var line = await reader.ReadLineAsync(cancel);
                if (line is null) break;
                if (SwitcherLineProtocol.TryParse(line, out var controlId, out var value))
                    ProcessControl(controlId, value, "network");
            }
        }
        catch { }
        finally
        {
            lock (_clientsGate) _lineClients.Remove(client);
            try { client.Close(); } catch { }
        }
    }

    void StopNetworkListener()
    {
        try { _networkCancel?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        List<TcpClient> clients;
        lock (_clientsGate)
        {
            clients = _lineClients.ToList();
            _lineClients.Clear();
        }
        foreach (var client in clients) { try { client.Close(); } catch { } }
        _networkCancel?.Dispose();
        _networkCancel = null;
        _listener = null;
    }

    string StartSerial()
    {
        var name = (Document.SerialPort ?? "").Trim();
        if (name.Length == 0) return "Serial port not chosen";
        try
        {
            _serial = new SerialPort(name, Document.BaudRate is >= 300 and <= 921600 ? Document.BaudRate : 9600,
                Parity.None, 8, StopBits.One)
            {
                NewLine = "\n",
                ReadTimeout = 500
            };
            _serial.DataReceived += OnSerialData;
            _serial.Open();
            return $"Serial {name} at {_serial.BaudRate} baud";
        }
        catch (Exception ex)
        {
            try { _serial?.Dispose(); } catch { }
            _serial = null;
            return $"Serial {name} could not open: {ex.Message}";
        }
    }

    void OnSerialData(object sender, SerialDataReceivedEventArgs e)
    {
        if (_disposed || sender is not SerialPort port) return;
        try
        {
            while (port.IsOpen && port.BytesToRead > 0)
            {
                var line = port.ReadLine().Trim();
                if (SwitcherLineProtocol.TryParse(line, out var controlId, out var value))
                    ProcessControl(controlId, value, "serial");
            }
        }
        catch { }
    }

    void StopSerial()
    {
        if (_serial is null) return;
        try { _serial.DataReceived -= OnSerialData; } catch { }
        try { _serial.Close(); } catch { }
        try { _serial.Dispose(); } catch { }
        _serial = null;
    }

    void Post(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess()) dispatcher.BeginInvoke(action);
        else action();
    }

    void SetConnection(string text)
    {
        ConnectionText = text;
        SetStatus(text);
    }

    void SetStatus(string text, bool fromEvent = false)
    {
        if (!fromEvent) LastStatus = text;
        StatusChanged?.Invoke(text);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { Stop(); } catch { }
        try { _hub.Dispose(); } catch { }
    }
}
