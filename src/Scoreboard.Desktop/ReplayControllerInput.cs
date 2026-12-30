using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>One replay action produced by a USB gamepad, joystick, HOTAS or button box.</summary>
public enum ReplayControllerAction
{
    None,
    PlayPause,
    ReturnToLive,
    FrameBack,
    FrameForward,
    FieldBack,
    FieldForward,
    MarkIn,
    MarkOut,
    PreviousCamera,
    NextCamera,
    Take,
    Clear,
    /// <summary>Continuous signed scrub rate: positive moves toward live, negative moves back.</summary>
    Jog,
    StepBack,
    StepForward,
    JumpPreviousMark,
    JumpNextMark,
    Loop,
    GoToTc,
    Slower,
    Faster,
    SpeedReset
}

/// <summary>
/// Replay input from any connected generic USB HID gamepad, joystick, HOTAS or button box.
/// <para>
/// The reader shares <see cref="UsbHidController"/> handles with the production switcher, so a
/// gamepad used by both is opened once and both services receive its events. The shared instance
/// routes actions to the focused replay window; a window attaches with a handler and calls
/// <see cref="Activate"/> when it takes focus.
/// </para>
/// <para>
/// Default mapping: button 1 play/pause, 2 stop/return to live, 3 frame back, 4 frame forward,
/// 5 mark in, 6 mark out, 7 previous camera, 8 next camera, 9 take, 10 clear, 11 field back,
/// 12 field forward, 13 older mark, 14 newer mark, 15 back 5 s, 16 forward 5 s. Centered axes
/// (X, Y, twist, right stick) scrub continuously; the first trigger/unaligned axis rewinds and the
/// second fast-forwards. Nothing here was tested on real hardware; unplugged or busy devices do
/// nothing.
/// </para>
/// </summary>
public sealed class ReplayControllerInput : IDisposable
{
    public static ReplayControllerInput Shared { get; } = new();

    static readonly string SettingsPath = AppPaths.Combine("replay-controller.json");

    sealed class SavedSettings
    {
        public bool Enabled { get; set; } = true;
        public string ProfileId { get; set; } = "generic-hid";
    }

    sealed class Attachment
    {
        public required object Owner { get; init; }
        public required Func<ReplayControllerAction, double, bool> Handler { get; init; }
    }

    sealed class AxisState
    {
        public double[] Values { get; } = new double[8];
        public bool[] Seen { get; } = new bool[8];
        public bool[] Centered { get; } = new bool[8];
        public string[] Labels { get; } = new string[8];
    }

    sealed class Subscription
    {
        public required UsbHidController Controller { get; init; }
        public required Action<int, bool> Button { get; init; }
        public required Action<int, double> Axis { get; init; }
    }

    readonly object _gate = new();
    readonly List<Attachment> _attachments = [];
    readonly List<Subscription> _subscriptions = [];
    readonly List<UsbHidController> _controllers = [];
    readonly Dictionary<UsbHidController, AxisState> _axes = [];
    Dispatcher? _dispatcher;
    object? _focused;
    Timer? _jogTimer;
    double _jogRate;
    bool _enabled = true;
    bool _disposed;
    string _profileId = "generic-hid";
    string _deviceSummary = "Replay controller not started";

    public ReplayControllerInput()
    {
        try
        {
            var savedProfile = "";
            if (File.Exists(SettingsPath))
            {
                var saved = JsonSerializer.Deserialize<SavedSettings>(File.ReadAllText(SettingsPath),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (saved is not null)
                {
                    _enabled = saved.Enabled;
                    savedProfile = saved.ProfileId ?? "";
                }
            }
            _profileId = ReplayControllerProfiles.Find(savedProfile)?.Id ?? ReplayControllerProfiles.Generic.Id;
        }
        catch
        {
            _profileId = ReplayControllerProfiles.Find(_profileId)?.Id ?? ReplayControllerProfiles.Generic.Id;
        }
    }

    /// <summary>Raised on the UI thread whenever a button or axis produces a replay action.</summary>
    public event Action<ReplayControllerAction, double>? ActionOccurred;

    /// <summary>Raised when no attached replay window handled an action (for example Take or Clear
    /// while the Replay Booth is focused). The host can route it to the Replay Switch desk.</summary>
    public event Action<ReplayControllerAction, double>? UnhandledAction;

    /// <summary>Raised on the UI thread when the enabled state or connected device list changes.</summary>
    public event Action<string>? StatusChanged;

    /// <summary>True when USB replay controllers are opened. Saved in replay-controller.json.</summary>
    public bool IsEnabled
    {
        get { lock (_gate) return _enabled; }
        set
        {
            bool changed;
            lock (_gate)
            {
                changed = _enabled != value;
                _enabled = value;
            }
            if (!changed) return;
            SaveSettings();
            if (value) StartDevices();
            else StopDevices();
            PublishStatus();
        }
    }

    /// <summary>The current one-line device status shown in the replay windows.</summary>
    public string DeviceSummary
    {
        get { lock (_gate) return _deviceSummary; }
    }

    /// <summary>True while at least one USB controller is open for replay input.</summary>
    public bool HasDevices
    {
        get { lock (_gate) return _controllers.Count > 0; }
    }

    public IReadOnlyList<string> DeviceNames
    {
        get { lock (_gate) return _controllers.Select(controller => controller.Name).ToArray(); }
    }

    /// <summary>The selected replay-controller profile id, saved in replay-controller.json.</summary>
    public string ProfileId
    {
        get { lock (_gate) return _profileId; }
    }

    /// <summary>The profile whose button table maps USB HID buttons to replay actions.</summary>
    public ReplayControllerProfile ActiveProfile
    {
        get
        {
            string id;
            lock (_gate) id = _profileId;
            return ReplayControllerProfiles.Find(id) ?? ReplayControllerProfiles.Generic;
        }
    }

    /// <summary>Every built-in vendor and generic replay-controller profile.</summary>
    public IReadOnlyList<ReplayControllerProfile> Profiles => ReplayControllerProfiles.All;

    /// <summary>Selects a profile by id. Unknown ids are ignored and the current profile stays.</summary>
    public void SelectProfile(string? profileId)
    {
        var clean = (profileId ?? "").Trim();
        var found = ReplayControllerProfiles.All.FirstOrDefault(profile =>
            string.Equals(profile.Id, clean, StringComparison.OrdinalIgnoreCase));
        if (found is null) return;
        bool changed;
        lock (_gate)
        {
            changed = !string.Equals(_profileId, found.Id, StringComparison.OrdinalIgnoreCase);
            if (changed) _profileId = found.Id;
            if (changed) RefreshStatusLocked();
        }
        if (!changed) return;
        SaveSettings();
        PublishStatus();
    }

    /// <summary>Checks the selected profile for missing required actions and controller-name hints.</summary>
    public ReplayControllerValidation ValidateActiveProfile() =>
        ReplayControllerProfiles.Validate(ActiveProfile, DeviceNames);

    /// <summary>The active profile's button table, axis note and a hardware-check reminder.</summary>
    public string ActiveMappingText
    {
        get
        {
            var profile = ActiveProfile;
            var lines = new List<string>();
            if (!string.IsNullOrWhiteSpace(profile.ButtonMapText)) lines.Add(profile.ButtonMapText.Trim());
            if (!string.IsNullOrWhiteSpace(profile.AxisText)) lines.Add(profile.AxisText.Trim());
            if (!string.IsNullOrWhiteSpace(profile.Notes)) lines.Add(profile.Notes.Trim());
            lines.Add("Profile mappings are templates. Validate them against the controller manual and real hardware before a show.");
            return string.Join("\n", lines);
        }
    }

    /// <summary>Plain-language button and axis mapping for the booth's tooltip.</summary>
    public const string MappingText =
        "USB gamepad / joystick mapping (select a vendor profile in Broadcast Core to change the button table)\n" +
        "Button 1: play / pause\n" +
        "Button 2: stop and return to live edge\n" +
        "Button 3: one frame back\n" +
        "Button 4: one frame forward\n" +
        "Button 5: mark IN\n" +
        "Button 6: mark OUT\n" +
        "Button 7: previous camera\n" +
        "Button 8: next camera\n" +
        "Button 9: Replay Switch TAKE\n" +
        "Button 10: Replay Switch CLEAR\n" +
        "Button 11: one field back\n" +
        "Button 12: one field forward\n" +
        "Button 13: older mark\n" +
        "Button 14: newer mark\n" +
        "Button 15: back 5 seconds\n" +
        "Button 16: forward 5 seconds\n" +
        "Centered axis (X, Y, twist, right stick): scrub (toward live at the high end)\n" +
        "First trigger: rewind (faster the further it is pressed)\n" +
        "Second trigger: fast-forward toward live";

    /// <summary>Registers a replay window handler. The most recently attached or activated window receives actions.</summary>
    public void Attach(object owner, Func<ReplayControllerAction, double, bool> handler, bool activate = true)
    {
        if (owner is null || handler is null || _disposed) return;
        lock (_gate)
        {
            _attachments.RemoveAll(item => ReferenceEquals(item.Owner, owner));
            _attachments.Add(new Attachment { Owner = owner, Handler = handler });
            if (activate || _focused is null || _attachments.All(item => !ReferenceEquals(item.Owner, _focused)))
                _focused = owner;
        }
        CaptureDispatcher();
        StartIfEnabled();
    }

    /// <summary>Gives this already-attached window control of the controller.</summary>
    public void Activate(object owner)
    {
        lock (_gate)
        {
            if (_attachments.Any(item => ReferenceEquals(item.Owner, owner))) _focused = owner;
        }
    }

    /// <summary>Removes a window handler. Closing the last replay window releases the USB devices.</summary>
    public void Detach(object owner)
    {
        bool any;
        lock (_gate)
        {
            _attachments.RemoveAll(item => ReferenceEquals(item.Owner, owner));
            if (ReferenceEquals(_focused, owner))
                _focused = _attachments.LastOrDefault()?.Owner;
            any = _attachments.Count > 0;
        }
        if (!any) StopDevices();
        PublishStatus();
    }

    /// <summary>Starts the controllers when they are enabled (safe to call more than once).</summary>
    public void Start() => StartIfEnabled();

    /// <summary>Scans for controllers again, for example after plugging one in or pressing Apply connections.</summary>
    public void Refresh()
    {
        if (!IsEnabled) { PublishStatus(); return; }
        CaptureDispatcher();
        StopDevices();
        StartDevices();
    }

    /// <summary>Scans again only when enabled and nothing is connected yet.</summary>
    public void RefreshIfEmpty()
    {
        if (!IsEnabled) return;
        bool empty;
        lock (_gate) empty = _controllers.Count == 0;
        if (empty) Refresh();
    }

    /// <summary>Closes all controller handles while keeping the enabled preference.</summary>
    public void Stop()
    {
        StopDevices();
        PublishStatus();
    }

    void CaptureDispatcher()
    {
        if (_dispatcher is not null) return;
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
    }

    void StartIfEnabled()
    {
        if (_disposed) return;
        CaptureDispatcher();
        bool shouldStart;
        lock (_gate) shouldStart = _enabled && _attachments.Count > 0 && _controllers.Count == 0;
        if (shouldStart) StartDevices();
        else PublishStatus();
    }

    void StartDevices()
    {
        if (_disposed) return;
        CaptureDispatcher();
        if (!IsEnabled) { PublishStatus(); return; }
        // Drop any stale list first; Share handles in UsbHidController keep the switcher's copy open.
        StopDevices(publish: false);
        IReadOnlyList<UsbHidController> found;
        try { found = UsbHidController.Discover(); }
        catch { found = []; }
        lock (_gate)
        {
            foreach (var controller in found)
            {
                if (_controllers.Contains(controller)) continue;
                var captured = controller;
                Action<int, bool> button = (number, pressed) => OnButton(captured, number, pressed);
                Action<int, double> axis = (number, value) => OnAxis(captured, number, value);
                controller.ButtonChanged += button;
                controller.AxisChanged += axis;
                _controllers.Add(controller);
                _subscriptions.Add(new Subscription { Controller = controller, Button = button, Axis = axis });
                var state = new AxisState();
                for (var number = 0; number < Math.Min(8, controller.AxisCount); number++)
                {
                    var label = controller.AxisName(number);
                    state.Labels[number] = label;
                    state.Centered[number] = label is "X" or "Y" or "Rx" or "Ry" or "Rz" or "Dial";
                }
                _axes[controller] = state;
            }
            if (_controllers.Count > 0 && _jogTimer is null)
            {
                _jogTimer = new Timer(_ => OnJogTick(), null, 0, 40);
            }
            RefreshStatusLocked();
        }
        PublishStatus();
    }

    void StopDevices(bool publish = true)
    {
        List<Subscription> subscriptions;
        Timer? timer;
        lock (_gate)
        {
            subscriptions = _subscriptions.ToList();
            _subscriptions.Clear();
            _controllers.Clear();
            _axes.Clear();
            _jogRate = 0;
            timer = _jogTimer;
            _jogTimer = null;
            RefreshStatusLocked();
        }
        timer?.Dispose();
        foreach (var subscription in subscriptions)
        {
            try { subscription.Controller.ButtonChanged -= subscription.Button; } catch { }
            try { subscription.Controller.AxisChanged -= subscription.Axis; } catch { }
            try { subscription.Controller.Dispose(); } catch { }
        }
        if (publish) PublishStatus();
    }

    void RefreshStatusLocked()
    {
        if (!_enabled)
        {
            _deviceSummary = "Replay controller off";
            return;
        }
        var profileName = ReplayControllerProfiles.Find(_profileId)?.Name ?? ReplayControllerProfiles.Generic.Name;
        if (_controllers.Count == 0)
        {
            _deviceSummary = $"No USB gamepad / joystick found · {profileName}";
            return;
        }
        _deviceSummary = "Controller · " + string.Join(", ", _controllers.Select(controller => controller.Name))
            + $" · {profileName}";
    }

    void PublishStatus()
    {
        string summary;
        lock (_gate) summary = _deviceSummary;
        try { StatusChanged?.Invoke(summary); } catch { }
    }

    void OnButton(UsbHidController controller, int button, bool pressed)
    {
        if (_disposed || !pressed) return;
        var profile = ActiveProfile;
        // USB HID reports buttons from 0; profile tables name buttons from 1.
        if (profile.Buttons is null || !profile.Buttons.TryGetValue(button + 1, out var padAction)) return;
        ReplayControllerAction action;
        double value = 0;
        switch (padAction)
        {
            case ReplayPadAction.PlayPause: action = ReplayControllerAction.PlayPause; break;
            case ReplayPadAction.ReturnToLive: action = ReplayControllerAction.ReturnToLive; break;
            case ReplayPadAction.FrameBack: action = ReplayControllerAction.FrameBack; break;
            case ReplayPadAction.FrameForward: action = ReplayControllerAction.FrameForward; break;
            case ReplayPadAction.FieldBack: action = ReplayControllerAction.FieldBack; break;
            case ReplayPadAction.FieldForward: action = ReplayControllerAction.FieldForward; break;
            case ReplayPadAction.MarkIn: action = ReplayControllerAction.MarkIn; break;
            case ReplayPadAction.MarkOut: action = ReplayControllerAction.MarkOut; break;
            case ReplayPadAction.PreviousCamera: action = ReplayControllerAction.PreviousCamera; break;
            case ReplayPadAction.NextCamera: action = ReplayControllerAction.NextCamera; break;
            case ReplayPadAction.Take: action = ReplayControllerAction.Take; break;
            case ReplayPadAction.Clear: action = ReplayControllerAction.Clear; break;
            case ReplayPadAction.StepBack: action = ReplayControllerAction.StepBack; value = 5; break;
            case ReplayPadAction.StepForward: action = ReplayControllerAction.StepForward; value = 5; break;
            case ReplayPadAction.JumpPreviousMark: action = ReplayControllerAction.JumpPreviousMark; break;
            case ReplayPadAction.JumpNextMark: action = ReplayControllerAction.JumpNextMark; break;
            case ReplayPadAction.Loop: action = ReplayControllerAction.Loop; break;
            case ReplayPadAction.GoToTc: action = ReplayControllerAction.GoToTc; break;
            case ReplayPadAction.Slower: action = ReplayControllerAction.Slower; break;
            case ReplayPadAction.Faster: action = ReplayControllerAction.Faster; break;
            case ReplayPadAction.SpeedReset: action = ReplayControllerAction.SpeedReset; break;
            default: return;
        }
        Post(() => Dispatch(action, value));
    }

    void OnAxis(UsbHidController controller, int axis, double value)
    {
        if (_disposed || axis < 0 || axis >= 8) return;
        lock (_gate)
        {
            if (!_axes.TryGetValue(controller, out var state)) return;
            var clean = Math.Clamp(value, 0, 1);
            state.Values[axis] = clean;
            if (!state.Seen[axis])
            {
                state.Seen[axis] = true;
                // A trigger first reports near one end; a stick or twist first reports near 0.5.
                // This fallback catches gamepads that report a trigger on an axis named Rz/Dial.
                if (clean <= 0.25 || clean >= 0.75) state.Centered[axis] = false;
                else if (clean >= 0.35 && clean <= 0.65) state.Centered[axis] = true;
            }
            _jogRate = ComputeJogRateLocked();
        }
    }

    double ComputeJogRateLocked()
    {
        var total = 0.0;
        foreach (var (controller, state) in _axes)
        {
            // A controller unplugged while its stick was deflected must not keep scrubbing.
            if (!controller.IsOpen) continue;
            var unipolarIndex = 0;
            for (var axis = 0; axis < Math.Min(8, controller.AxisCount); axis++)
            {
                var value = state.Values[axis];
                if (state.Centered[axis])
                {
                    if (!state.Seen[axis]) continue;
                    var deflection = (value - 0.5) * 2;
                    if (Math.Abs(deflection) < 0.16) continue;
                    var strength = Math.Sign(deflection) * (Math.Abs(deflection) - 0.16) / 0.84;
                    var label = state.Labels[axis];
                    // X and twist are the precise jog axes; Y and right-stick axes shuttle faster.
                    var multiplier = label is "X" or "Dial" or "Rz" ? 2.0 : 6.0;
                    total += strength * multiplier;
                }
                else
                {
                    // First trigger/unaligned axis rewinds; the second fast-forwards toward live.
                    // Count roles by axis order so a right trigger pressed first still goes forward.
                    var role = unipolarIndex++;
                    if (!state.Seen[axis] || value < 0.15) continue;
                    var pressed = (value - 0.15) / 0.85;
                    total += role == 0 ? -pressed * 6.0 : pressed * 6.0;
                }
            }
        }
        return Math.Clamp(total, -8, 8);
    }

    void OnJogTick()
    {
        if (_disposed) return;
        double rate;
        lock (_gate)
        {
            if (_controllers.Any(controller => !controller.IsOpen)) _jogRate = ComputeJogRateLocked();
            rate = _jogRate;
        }
        if (Math.Abs(rate) < 0.02) return;
        Post(() => Dispatch(ReplayControllerAction.Jog, Math.Round(rate, 3)));
    }

    void Post(Action action)
    {
        var dispatcher = _dispatcher;
        if (dispatcher is null) return;
        if (dispatcher.CheckAccess()) action();
        else try { dispatcher.BeginInvoke(action); } catch { }
    }

    void Dispatch(ReplayControllerAction action, double value)
    {
        if (_disposed || action == ReplayControllerAction.None) return;
        Func<ReplayControllerAction, double, bool>? handler = null;
        lock (_gate)
        {
            var active = _attachments.FirstOrDefault(item => ReferenceEquals(item.Owner, _focused))
                ?? _attachments.LastOrDefault();
            handler = active?.Handler;
        }
        var handled = false;
        if (handler is not null)
        {
            try { handled = handler(action, value); } catch { }
        }
        if (!handled)
        {
            try { UnhandledAction?.Invoke(action, value); } catch { }
        }
        try { ActionOccurred?.Invoke(action, value); } catch { }
    }

    void SaveSettings()
    {
        try
        {
            bool enabled;
            string profileId;
            lock (_gate)
            {
                enabled = _enabled;
                profileId = _profileId;
            }
            var folder = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
            File.WriteAllText(SettingsPath,
                JsonSerializer.Serialize(new SavedSettings { Enabled = enabled, ProfileId = profileId },
                    new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopDevices(publish: false);
        _attachments.Clear();
        _focused = null;
    }
}
