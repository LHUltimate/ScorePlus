using System.Text.Json.Serialization;

namespace Scoreboard.Core;

/// <summary>The lock state of a capture clock or genlock reference.</summary>
public enum GenlockState { Unknown, Locked, Warning, Unlocked }

/// <summary>Whether an output path fits inside its latency budget.</summary>
public enum BroadcastBudgetState { Unknown, Pass, Warn, Fail }

/// <summary>One camera's capture clock as the Broadcast Core window reads it.</summary>
public sealed class BroadcastClockInput
{
    public int CameraIndex { get; set; }
    public string Name { get; set; } = "";
    public bool Online { get; set; }
    public double MeasuredFps { get; set; }
    public double TargetFps { get; set; }
    public DateTimeOffset? LastFrameAt { get; set; }
    public double ConfiguredOffsetMs { get; set; }
}

/// <summary>One camera's genlock state and drift from the shared capture clock.</summary>
public sealed class BroadcastClockReading
{
    public int CameraIndex { get; set; }
    public string Name { get; set; } = "";
    public bool Online { get; set; }
    public double MeasuredFps { get; set; }
    public double TargetFps { get; set; }
    public DateTimeOffset? LastFrameAt { get; set; }
    public double DriftMs { get; set; }
    public GenlockState State { get; set; }
    public string Detail { get; set; } = "";

    [JsonIgnore] public bool NeedsAttention => State != GenlockState.Locked;

    [JsonIgnore]
    public string Line => $"{Name} · {State} · {Detail}";
}

/// <summary>Checks camera clocks against each other and turns drift into plain alarms.</summary>
public static class BroadcastClockRules
{
    public static List<BroadcastClockReading> Evaluate(IEnumerable<BroadcastClockInput>? cameras,
        double warnMs = 10, double alarmMs = 40, DateTimeOffset? now = null)
    {
        _ = now;
        warnMs = double.IsFinite(warnMs) ? Math.Clamp(warnMs, 0, 5000) : 10;
        alarmMs = double.IsFinite(alarmMs) ? Math.Clamp(alarmMs, 0, 10000) : 40;
        if (alarmMs < warnMs) alarmMs = warnMs;

        var inputs = (cameras ?? []).Where(camera => camera is not null).ToList();
        if (inputs.Count == 0) return [];

        var newest = inputs
            .Where(camera => camera.Online && camera.LastFrameAt.HasValue)
            .Select(camera => camera.LastFrameAt!.Value)
            .DefaultIfEmpty()
            .Max();
        var hasNewest = inputs.Any(camera => camera.Online && camera.LastFrameAt.HasValue);

        var readings = new List<BroadcastClockReading>(inputs.Count);
        foreach (var camera in inputs)
        {
            var name = CleanName(camera.Name);
            if (name.Length == 0) name = $"Camera {Math.Max(0, camera.CameraIndex) + 1}";
            var measured = double.IsFinite(camera.MeasuredFps) && camera.MeasuredFps > 0 ? camera.MeasuredFps : 0;
            var target = double.IsFinite(camera.TargetFps) && camera.TargetFps > 0 ? camera.TargetFps : 0;
            var reading = new BroadcastClockReading
            {
                CameraIndex = camera.CameraIndex,
                Name = name,
                Online = camera.Online,
                MeasuredFps = measured,
                TargetFps = target,
                LastFrameAt = camera.LastFrameAt
            };
            if (!camera.Online)
            {
                reading.State = GenlockState.Unlocked;
                reading.Detail = "offline";
            }
            else if (!camera.LastFrameAt.HasValue || !hasNewest)
            {
                reading.State = GenlockState.Unlocked;
                reading.Detail = "no frame yet";
            }
            else
            {
                var offset = double.IsFinite(camera.ConfiguredOffsetMs) ? camera.ConfiguredOffsetMs : 0;
                var delta = (camera.LastFrameAt.Value - newest).TotalMilliseconds + offset;
                reading.DriftMs = Math.Abs(double.IsFinite(delta) ? delta : 0);
                var fpsMismatch = target > 0 && measured > 0 && Math.Abs(measured - target) > 1.5;
                var fpsText = $"rate {measured:0.#} fps vs target {target:0.#} fps";
                if (reading.DriftMs > alarmMs)
                {
                    reading.State = GenlockState.Unlocked;
                    reading.Detail = $"drift {reading.DriftMs:0.#} ms > alarm {alarmMs:0.#} ms"
                        + (fpsMismatch ? " · " + fpsText : "");
                }
                else if (fpsMismatch)
                {
                    reading.State = GenlockState.Warning;
                    reading.Detail = $"{fpsText} · drift {reading.DriftMs:0.#} ms";
                }
                else if (reading.DriftMs > warnMs)
                {
                    reading.State = GenlockState.Warning;
                    reading.Detail = $"drift {reading.DriftMs:0.#} ms > warn {warnMs:0.#} ms";
                }
                else
                {
                    reading.State = GenlockState.Locked;
                    reading.Detail = $"aligned · drift {reading.DriftMs:0.#} ms";
                }
            }
            readings.Add(reading);
        }
        return readings;
    }

    public static GenlockState Worst(IEnumerable<BroadcastClockReading>? readings)
    {
        var list = (readings ?? []).Where(reading => reading is not null).ToList();
        if (list.Count == 0) return GenlockState.Unknown;
        if (list.Any(reading => reading.State == GenlockState.Unlocked)) return GenlockState.Unlocked;
        if (list.Any(reading => reading.State == GenlockState.Warning)) return GenlockState.Warning;
        if (list.Any(reading => reading.State == GenlockState.Locked)) return GenlockState.Locked;
        return GenlockState.Unknown;
    }

    public static string Summary(IEnumerable<BroadcastClockReading>? readings)
    {
        var list = (readings ?? []).Where(reading => reading is not null).ToList();
        if (list.Count == 0) return "Genlock · no cameras configured";
        var locked = list.Count(reading => reading.State == GenlockState.Locked);
        var worst = Worst(list);
        if (worst == GenlockState.Locked)
            return $"Genlock · {locked}/{list.Count} cameras locked";
        var attention = list.Count(reading => reading.NeedsAttention);
        var label = worst == GenlockState.Unknown ? "waiting" : worst.ToString();
        return $"Genlock · {label} · {attention}/{list.Count} need attention";
    }

    static string CleanName(string? value) =>
        string.Join(" ", (value ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim();
}

/// <summary>One hop in the live picture chain from camera to the audience.</summary>
public enum BroadcastLatencyPath { CameraToReplay, ReplayToPgm, PgmToStream, PgmToVideoboard }

/// <summary>One path's measured time against its latency budget.</summary>
public sealed class BroadcastLatencyReading
{
    public BroadcastLatencyPath Path { get; set; }
    public string Label { get; set; } = "";
    public bool Measured { get; set; }
    public double MeasuredMs { get; set; }
    public double BudgetMs { get; set; }
    public BroadcastBudgetState State { get; set; }
    public string Detail { get; set; } = "";

    [JsonIgnore]
    public string Line => State == BroadcastBudgetState.Unknown
        ? $"NOT MEASURED · {Label} · budget {BudgetMs:0.#} ms"
        : $"{State.ToString().ToUpperInvariant()} · {Label} · {MeasuredMs:0.#} ms · budget {BudgetMs:0.#} ms";
}

/// <summary>Compares measured path time with the reference latency budget.</summary>
public static class BroadcastLatencyRules
{
    public static BroadcastLatencyReading Evaluate(BroadcastLatencyPath path, string? label,
        double? measuredMs, double budgetMs)
    {
        var budget = double.IsFinite(budgetMs) && budgetMs > 0 ? budgetMs : 120;
        var cleanLabel = CleanLabel(label);
        if (cleanLabel.Length == 0) cleanLabel = DefaultLabel(path);
        var reading = new BroadcastLatencyReading
        {
            Path = path,
            Label = cleanLabel,
            BudgetMs = budget
        };
        if (!measuredMs.HasValue || !double.IsFinite(measuredMs.Value) || measuredMs.Value < 0)
        {
            reading.Measured = false;
            reading.State = BroadcastBudgetState.Unknown;
            reading.Detail = "not measured";
            return reading;
        }
        reading.Measured = true;
        reading.MeasuredMs = measuredMs.Value;
        reading.State = reading.MeasuredMs <= budget ? BroadcastBudgetState.Pass
            : reading.MeasuredMs <= budget * 1.25 ? BroadcastBudgetState.Warn
            : BroadcastBudgetState.Fail;
        reading.Detail = $"{reading.MeasuredMs:0.#} ms of {budget:0.#} ms budget";
        return reading;
    }

    public static string DefaultLabel(BroadcastLatencyPath path) => path switch
    {
        BroadcastLatencyPath.CameraToReplay => "Camera → replay",
        BroadcastLatencyPath.ReplayToPgm => "Replay → PGM",
        BroadcastLatencyPath.PgmToStream => "PGM → stream",
        BroadcastLatencyPath.PgmToVideoboard => "PGM → videoboard",
        _ => "Output path"
    };

    public static string Summary(IEnumerable<BroadcastLatencyReading>? readings)
    {
        var list = (readings ?? []).Where(reading => reading is not null).ToList();
        if (list.Count == 0) return "Latency budget · no paths";
        var fail = list.Count(reading => reading.State == BroadcastBudgetState.Fail);
        var warn = list.Count(reading => reading.State == BroadcastBudgetState.Warn);
        var pass = list.Count(reading => reading.State == BroadcastBudgetState.Pass);
        var unknown = list.Count(reading => reading.State == BroadcastBudgetState.Unknown);
        if (fail > 0)
            return $"Latency budget · FAIL · {fail} of {list.Count} over budget";
        if (warn > 0)
            return $"Latency budget · WARN · {warn} of {list.Count} near budget";
        if (pass == 0)
            return "Latency budget · not measured";
        return unknown > 0
            ? $"Latency budget · {pass}/{list.Count} within budget · {unknown} not measured"
            : $"Latency budget · {pass}/{list.Count} within budget";
    }

    static string CleanLabel(string? value) =>
        string.Join(" ", (value ?? "").Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}

/// <summary>One action a replay controller button can send.</summary>
public enum ReplayPadAction
{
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

/// <summary>A named replay-controller button map. Button numbers are 1-based.</summary>
public sealed class ReplayControllerProfile
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Vendor { get; set; } = "";
    public string Notes { get; set; } = "";
    public Dictionary<int, ReplayPadAction> Buttons { get; set; } = new();
    public string AxisText { get; set; } = "";
    public List<string> VendorHints { get; set; } = [];

    [JsonIgnore]
    public string ButtonMapText
    {
        get
        {
            var lines = (Buttons ?? new Dictionary<int, ReplayPadAction>())
                .Where(pair => pair.Key is >= 1 and <= 64 && Enum.IsDefined(pair.Value))
                .OrderBy(pair => pair.Key)
                .Select(pair => $"Button {pair.Key} · {ReplayControllerProfiles.ActionLabel(pair.Value)}")
                .ToList();
            var axis = (AxisText ?? "").Trim();
            if (axis.Length > 0) lines.Add("Axes · " + axis);
            return string.Join(Environment.NewLine, lines);
        }
    }

    public void Normalize()
    {
        Id = (Id ?? "").Trim();
        Name = (Name ?? "").Trim();
        Vendor = (Vendor ?? "").Trim();
        Notes = (Notes ?? "").Trim();
        AxisText = (AxisText ?? "").Trim();
        VendorHints = (VendorHints ?? []).Where(hint => hint is not null)
            .Select(hint => hint.Trim()).Where(hint => hint.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(16).ToList();
        var clean = new Dictionary<int, ReplayPadAction>();
        foreach (var pair in (Buttons ?? new Dictionary<int, ReplayPadAction>()).OrderBy(pair => pair.Key))
            if (pair.Key is >= 1 and <= 64 && Enum.IsDefined(pair.Value)) clean[pair.Key] = pair.Value;
        Buttons = clean;
    }

    public ReplayControllerProfile Copy() => new()
    {
        Id = Id,
        Name = Name,
        Vendor = Vendor,
        Notes = Notes,
        Buttons = new Dictionary<int, ReplayPadAction>(Buttons ?? new Dictionary<int, ReplayPadAction>()),
        AxisText = AxisText,
        VendorHints = (VendorHints ?? []).ToList()
    };
}

/// <summary>The result of checking one replay-controller profile.</summary>
public sealed class ReplayControllerValidation
{
    public bool Ok { get; set; }
    public List<string> Errors { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
    public int BoundButtons { get; set; }
    public string Summary { get; set; } = "";

    public void Normalize()
    {
        Errors = (Errors ?? []).Where(error => !string.IsNullOrWhiteSpace(error)).Select(error => error.Trim()).ToList();
        Warnings = (Warnings ?? []).Where(warning => !string.IsNullOrWhiteSpace(warning)).Select(warning => warning.Trim()).ToList();
        BoundButtons = Math.Max(0, BoundButtons);
        Summary = (Summary ?? "").Trim();
    }
}

/// <summary>Built-in replay-controller mapping templates and their checks.</summary>
public static class ReplayControllerProfiles
{
    public static IReadOnlyList<ReplayControllerProfile> All { get; } = Build();

    public static ReplayControllerProfile Generic =>
        All.First(profile => string.Equals(profile.Id, "generic-hid", StringComparison.OrdinalIgnoreCase));

    public static ReplayControllerProfile Find(string? id)
    {
        var clean = (id ?? "").Trim();
        if (clean.Length > 0)
        {
            var match = All.FirstOrDefault(profile =>
                string.Equals(profile.Id, clean, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
        }
        return Generic;
    }

    public static ReplayControllerValidation Validate(ReplayControllerProfile? profile,
        IEnumerable<string>? connectedDevices = null)
    {
        var result = new ReplayControllerValidation();
        if (profile is null)
        {
            result.Errors.Add("No replay controller profile is selected.");
            result.Summary = "INVALID · no profile";
            return result;
        }
        if (string.IsNullOrWhiteSpace(profile.Id)) result.Errors.Add("Profile id is blank.");
        if (string.IsNullOrWhiteSpace(profile.Name)) result.Errors.Add("Profile name is blank.");
        var buttons = profile.Buttons ?? new Dictionary<int, ReplayPadAction>();
        if (buttons.Count == 0) result.Errors.Add("No buttons are mapped.");
        var actions = new HashSet<ReplayPadAction>();
        foreach (var pair in buttons)
        {
            if (pair.Key is < 1 or > 64)
            {
                result.Errors.Add($"Button {pair.Key} is outside the supported range 1–64.");
                continue;
            }
            if (!Enum.IsDefined(pair.Value))
            {
                result.Errors.Add($"Button {pair.Key} has an unknown action.");
                continue;
            }
            actions.Add(pair.Value);
            result.BoundButtons++;
        }

        foreach (var required in new[]
        {
            ReplayPadAction.PlayPause, ReplayPadAction.Take, ReplayPadAction.Clear,
            ReplayPadAction.FrameBack, ReplayPadAction.FrameForward
        })
            if (!actions.Contains(required))
                result.Errors.Add($"Missing required action: {ActionLabel(required)}.");

        foreach (var optional in new[]
        {
            ReplayPadAction.ReturnToLive, ReplayPadAction.MarkIn, ReplayPadAction.MarkOut
        })
            if (!actions.Contains(optional))
                result.Warnings.Add($"Optional action is not mapped: {ActionLabel(optional)}.");
        if (string.IsNullOrWhiteSpace(profile.AxisText))
            result.Warnings.Add("No jog or shuttle axis description is set.");

        var devices = (connectedDevices ?? []).Where(device => !string.IsNullOrWhiteSpace(device))
            .Select(device => device.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var hints = (profile.VendorHints ?? []).Where(hint => !string.IsNullOrWhiteSpace(hint))
            .Select(hint => hint.Trim()).ToList();
        if (devices.Count > 0 && hints.Count > 0)
        {
            var matched = devices.Any(device => hints.Any(hint =>
                device.Contains(hint, StringComparison.OrdinalIgnoreCase)));
            if (!matched)
            {
                var vendor = string.IsNullOrWhiteSpace(profile.Vendor) ? profile.Name : profile.Vendor;
                result.Warnings.Add($"Connected controllers ({string.Join(", ", devices)}) do not match {vendor}.");
            }
        }

        result.Ok = result.Errors.Count == 0;
        var parts = new List<string>
        {
            result.Ok ? "VALID" : "INVALID",
            $"{result.BoundButtons} button{(result.BoundButtons == 1 ? "" : "s")}"
        };
        if (result.Errors.Count > 0) parts.Add($"{result.Errors.Count} error{(result.Errors.Count == 1 ? "" : "s")}");
        if (result.Warnings.Count > 0) parts.Add($"{result.Warnings.Count} warning{(result.Warnings.Count == 1 ? "" : "s")}");
        result.Summary = string.Join(" · ", parts);
        return result;
    }

    public static string ActionLabel(ReplayPadAction action) => action switch
    {
        ReplayPadAction.PlayPause => "Play / pause",
        ReplayPadAction.ReturnToLive => "Return to live",
        ReplayPadAction.FrameBack => "One frame back",
        ReplayPadAction.FrameForward => "One frame forward",
        ReplayPadAction.FieldBack => "One field back",
        ReplayPadAction.FieldForward => "One field forward",
        ReplayPadAction.MarkIn => "Mark IN",
        ReplayPadAction.MarkOut => "Mark OUT",
        ReplayPadAction.PreviousCamera => "Previous camera",
        ReplayPadAction.NextCamera => "Next camera",
        ReplayPadAction.Take => "Replay Switch TAKE",
        ReplayPadAction.Clear => "Replay Switch CLEAR",
        ReplayPadAction.StepBack => "Back 5 seconds",
        ReplayPadAction.StepForward => "Forward 5 seconds",
        ReplayPadAction.JumpPreviousMark => "Jump to previous mark",
        ReplayPadAction.JumpNextMark => "Jump to next mark",
        ReplayPadAction.Loop => "Loop on / off",
        ReplayPadAction.GoToTc => "Go To TC",
        ReplayPadAction.Slower => "Slower",
        ReplayPadAction.Faster => "Faster",
        ReplayPadAction.SpeedReset => "Speed 1×",
        _ => action.ToString()
    };

    static IReadOnlyList<ReplayControllerProfile> Build()
    {
        var profiles = new List<ReplayControllerProfile>
        {
            new()
            {
                Id = "generic-hid",
                Name = "Generic USB HID",
                Vendor = "Generic",
                Notes = "Default gamepad, joystick or button-box mapping.",
                AxisText = "Centered X/Y/twist axes jog; first trigger rewinds, second fast-forwards.",
                Buttons = Map(
                    (1, ReplayPadAction.PlayPause), (2, ReplayPadAction.ReturnToLive),
                    (3, ReplayPadAction.FrameBack), (4, ReplayPadAction.FrameForward),
                    (5, ReplayPadAction.MarkIn), (6, ReplayPadAction.MarkOut),
                    (7, ReplayPadAction.PreviousCamera), (8, ReplayPadAction.NextCamera),
                    (9, ReplayPadAction.Take), (10, ReplayPadAction.Clear),
                    (11, ReplayPadAction.FieldBack), (12, ReplayPadAction.FieldForward),
                    (13, ReplayPadAction.JumpPreviousMark), (14, ReplayPadAction.JumpNextMark),
                    (15, ReplayPadAction.StepBack), (16, ReplayPadAction.StepForward),
                    (17, ReplayPadAction.Loop), (18, ReplayPadAction.GoToTc),
                    (19, ReplayPadAction.Slower), (20, ReplayPadAction.Faster),
                    (21, ReplayPadAction.SpeedReset))
            },
            new()
            {
                Id = "evs-lsm-via",
                Name = "EVS LSM-VIA",
                Vendor = "EVS",
                Notes = "EVS LSM-VIA style template. Verify the button numbers against the controller manual before use.",
                AxisText = "Jog wheel scrubs; shuttle lever controls replay speed.",
                VendorHints = ["EVS", "LSM"],
                Buttons = Map(
                    (1, ReplayPadAction.PlayPause), (2, ReplayPadAction.ReturnToLive),
                    (3, ReplayPadAction.FrameBack), (4, ReplayPadAction.FrameForward),
                    (5, ReplayPadAction.FieldBack), (6, ReplayPadAction.FieldForward),
                    (7, ReplayPadAction.MarkIn), (8, ReplayPadAction.MarkOut),
                    (9, ReplayPadAction.PreviousCamera), (10, ReplayPadAction.NextCamera),
                    (11, ReplayPadAction.JumpPreviousMark), (12, ReplayPadAction.JumpNextMark),
                    (13, ReplayPadAction.Take), (14, ReplayPadAction.Clear),
                    (15, ReplayPadAction.StepBack), (16, ReplayPadAction.StepForward),
                    (17, ReplayPadAction.Loop), (18, ReplayPadAction.GoToTc),
                    (19, ReplayPadAction.Slower), (20, ReplayPadAction.Faster),
                    (21, ReplayPadAction.SpeedReset))
            },
            new()
            {
                Id = "evertz-dreamcatcher",
                Name = "Evertz DreamCatcher",
                Vendor = "Evertz",
                Notes = "DreamCatcher style template. Verify the button numbers against the controller manual before use.",
                AxisText = "Jog/shuttle wheel scrubs; trigger axes rewind and fast-forward.",
                VendorHints = ["Evertz", "DreamCatcher"],
                Buttons = Map(
                    (1, ReplayPadAction.PlayPause), (2, ReplayPadAction.FrameBack),
                    (3, ReplayPadAction.FrameForward), (4, ReplayPadAction.FieldBack),
                    (5, ReplayPadAction.FieldForward), (6, ReplayPadAction.ReturnToLive),
                    (7, ReplayPadAction.MarkIn), (8, ReplayPadAction.MarkOut),
                    (9, ReplayPadAction.PreviousCamera), (10, ReplayPadAction.NextCamera),
                    (11, ReplayPadAction.Take), (12, ReplayPadAction.Clear),
                    (13, ReplayPadAction.Loop), (14, ReplayPadAction.GoToTc),
                    (15, ReplayPadAction.JumpPreviousMark), (16, ReplayPadAction.JumpNextMark),
                    (17, ReplayPadAction.StepBack), (18, ReplayPadAction.StepForward),
                    (19, ReplayPadAction.Slower), (20, ReplayPadAction.Faster),
                    (21, ReplayPadAction.SpeedReset))
            },
            new()
            {
                Id = "sony-pws-4500",
                Name = "Sony PWS-4500",
                Vendor = "Sony",
                Notes = "PWS-4500 style template. Verify the button numbers against the controller manual before use.",
                AxisText = "Jog/shuttle wheel scrubs; trigger axes control shuttle speed.",
                VendorHints = ["Sony", "PWS"],
                Buttons = Map(
                    (1, ReplayPadAction.PlayPause), (2, ReplayPadAction.ReturnToLive),
                    (3, ReplayPadAction.FrameBack), (4, ReplayPadAction.FrameForward),
                    (5, ReplayPadAction.FieldBack), (6, ReplayPadAction.FieldForward),
                    (7, ReplayPadAction.MarkIn), (8, ReplayPadAction.MarkOut),
                    (9, ReplayPadAction.PreviousCamera), (10, ReplayPadAction.NextCamera),
                    (11, ReplayPadAction.JumpPreviousMark), (12, ReplayPadAction.JumpNextMark),
                    (13, ReplayPadAction.StepBack), (14, ReplayPadAction.StepForward),
                    (15, ReplayPadAction.Take), (16, ReplayPadAction.Clear),
                    (17, ReplayPadAction.Loop), (18, ReplayPadAction.GoToTc),
                    (19, ReplayPadAction.Slower), (20, ReplayPadAction.Faster),
                    (21, ReplayPadAction.SpeedReset))
            },
            new()
            {
                Id = "grass-valley-k2",
                Name = "Grass Valley K2",
                Vendor = "Grass Valley",
                Notes = "K2 Summit style template. Verify the button numbers against the controller manual before use.",
                AxisText = "Jog/shuttle wheel scrubs; trigger axes rewind and fast-forward.",
                VendorHints = ["Grass Valley", "GV", "K2"],
                Buttons = Map(
                    (1, ReplayPadAction.PlayPause), (2, ReplayPadAction.ReturnToLive),
                    (3, ReplayPadAction.MarkIn), (4, ReplayPadAction.MarkOut),
                    (5, ReplayPadAction.FrameBack), (6, ReplayPadAction.FrameForward),
                    (7, ReplayPadAction.FieldBack), (8, ReplayPadAction.FieldForward),
                    (9, ReplayPadAction.PreviousCamera), (10, ReplayPadAction.NextCamera),
                    (11, ReplayPadAction.JumpPreviousMark), (12, ReplayPadAction.JumpNextMark),
                    (13, ReplayPadAction.Take), (14, ReplayPadAction.Clear),
                    (15, ReplayPadAction.StepBack), (16, ReplayPadAction.StepForward),
                    (17, ReplayPadAction.Loop), (18, ReplayPadAction.GoToTc),
                    (19, ReplayPadAction.Slower), (20, ReplayPadAction.Faster),
                    (21, ReplayPadAction.SpeedReset))
            }
        };
        foreach (var profile in profiles) profile.Normalize();
        return profiles.AsReadOnly();
    }

    static Dictionary<int, ReplayPadAction> Map(params (int Button, ReplayPadAction Action)[] pairs)
    {
        var map = new Dictionary<int, ReplayPadAction>();
        foreach (var (button, action) in pairs) map[button] = action;
        return map;
    }
}
