using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scoreboard.Core;

// ── Versioned, atomic files ─────────────────────────────────────────────────────────────────

/// <summary>
/// Every file Stage 5 writes is written through here: a version/schema marker travels with the
/// document, the new copy lands beside the old one and is moved over it in one step, and a read
/// can verify the digest before trusting the contents.
/// </summary>
public static class HouseFiles
{
    public const int CurrentSchema = 1;
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static void WriteAllTextAtomic(string path, string content, string? backupPath = null)
    {
        var folder = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
        if (!string.IsNullOrWhiteSpace(backupPath) && File.Exists(path))
        {
            try { File.Copy(path, backupPath, true); } catch { }
        }
        var temp = path + ".tmp";
        File.WriteAllText(temp, content, new UTF8Encoding(false));
        File.Move(temp, path, true);
    }

    public static void WriteJsonAtomic<T>(string path, T value, string? backupPath = null) =>
        WriteAllTextAtomic(path, JsonSerializer.Serialize(value, JsonOptions), backupPath);

    /// <summary>Reads a text file only when its bytes still match the digest given. Null means the
    /// file is missing, unreadable or damaged, so the caller can recover from a backup.</summary>
    public static string? ReadTextVerified(string path, string? expectedSha256)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var bytes = File.ReadAllBytes(path);
            if (!string.IsNullOrWhiteSpace(expectedSha256))
            {
                var digest = Convert.ToHexString(SHA256.HashData(bytes));
                if (!string.Equals(digest, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase)) return null;
            }
            return Encoding.UTF8.GetString(bytes);
        }
        catch { return null; }
    }

    public static T? ReadJsonVerified<T>(string path, string? expectedSha256)
    {
        var text = ReadTextVerified(path, expectedSha256);
        if (text is null) return default;
        try { return JsonSerializer.Deserialize<T>(text); }
        catch { return default; }
    }

    public static string Sha256File(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        catch { return ""; }
    }

    public static string Sha256Text(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text ?? "")));
}

// ── Pre-show integrity check ────────────────────────────────────────────────────────────────

public enum HouseCheckState { Pass, Warn, Fail }

public sealed class HouseCheck
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public HouseCheckState State { get; set; } = HouseCheckState.Pass;
    public string Detail { get; set; } = "";

    [JsonIgnore] public bool Passed => State == HouseCheckState.Pass;

    public string Line => $"{State.ToString().ToUpperInvariant(),-4} · {Label}{(Detail.Length == 0 ? "" : " · " + Detail)}";

    public void Normalize()
    {
        Id = (Id ?? "").Trim();
        Label = (Label ?? "").Trim();
        Detail = (Detail ?? "").Trim();
        if (!Enum.IsDefined(State)) State = HouseCheckState.Fail;
    }
}

public sealed class HouseCheckReport
{
    public string Kind { get; set; } = "pre-show";
    public DateTimeOffset RanAt { get; set; } = DateTimeOffset.Now;
    public List<HouseCheck> Checks { get; set; } = [];

    [JsonIgnore] public int FailedCount => Checks.Count(check => check.State == HouseCheckState.Fail);
    [JsonIgnore] public int WarningCount => Checks.Count(check => check.State == HouseCheckState.Warn);
    [JsonIgnore] public int PassedCount => Checks.Count(check => check.State == HouseCheckState.Pass);
    [JsonIgnore] public bool Passed => FailedCount == 0;
    [JsonIgnore] public bool Ok => Passed;

    [JsonIgnore]
    public string Summary => Passed
        ? $"PRE-SHOW PASS · {PassedCount}/{Checks.Count} checks passed{(WarningCount > 0 ? $" · {WarningCount} warning{(WarningCount == 1 ? "" : "s")}" : "")}"
        : $"PRE-SHOW FAIL · {FailedCount} of {Checks.Count} check{(Checks.Count == 1 ? "" : "s")} failed";

    [JsonIgnore]
    public string Text => Summary + Environment.NewLine + string.Join(Environment.NewLine, Checks.Select(check => check.Line));

    public void Normalize()
    {
        Kind = (Kind ?? "").Trim();
        if (Kind.Length == 0) Kind = "pre-show";
        Checks ??= [];
        Checks = Checks.Where(check => check is not null).Take(128).ToList();
        foreach (var check in Checks) check.Normalize();
    }
}

/// <summary>One camera as the pre-show desk sees it. All thresholds are checked in
/// <see cref="PreShowCheck.Run"/> so the desk and tests agree on what a pass means.</summary>
public sealed class PreShowCamera
{
    public string Name { get; set; } = "";
    public bool Present { get; set; } = true;
    public bool Online { get; set; } = true;
    public bool Degraded { get; set; }
    public string Reason { get; set; } = "";
    public double DriftMs { get; set; }
    public double BufferSeconds { get; set; }
    public long FreeBytes { get; set; } = -1;

    public void Normalize()
    {
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = "Camera";
        Reason = (Reason ?? "").Trim();
        if (!double.IsFinite(DriftMs) || DriftMs < 0) DriftMs = 0;
        if (!double.IsFinite(BufferSeconds) || BufferSeconds < 0) BufferSeconds = 0;
        if (FreeBytes < -1) FreeBytes = -1;
    }
}

public sealed class PreShowInput
{
    public List<PreShowCamera> Cameras { get; set; } = [];
    /// <summary>Largest allowed capture-clock drift between angles, in milliseconds.</summary>
    public double MaxClockDriftMs { get; set; } = 40;
    /// <summary>Shortest acceptable ring buffer on any angle, in seconds.</summary>
    public double MinBufferSeconds { get; set; } = 60;
    /// <summary>Disk headroom the capture volume must keep free.</summary>
    public long MinDiskFreeBytes { get; set; } = 10L * 1024 * 1024 * 1024;
    /// <summary>Free space the pack/export storage must keep.</summary>
    public long MinPackFreeBytes { get; set; } = 2L * 1024 * 1024 * 1024;
    /// <summary>-1 means the desk could not read the volume; a configured camera FreeBytes can
    /// stand in for it.</summary>
    public long DiskFreeBytes { get; set; } = -1;
    public long PackStorageFreeBytes { get; set; } = -1;
    public bool PackStorageWritable { get; set; } = true;
    public string PackStoragePath { get; set; } = "";
    public bool PermissionsOk { get; set; } = true;
    public string PermissionsDetail { get; set; } = "";
    public bool LicencesOk { get; set; } = true;
    public string LicencesDetail { get; set; } = "";

    public void Normalize()
    {
        Cameras ??= [];
        Cameras = Cameras.Where(camera => camera is not null).Take(128).ToList();
        foreach (var camera in Cameras) camera.Normalize();
        MaxClockDriftMs = double.IsFinite(MaxClockDriftMs) ? Math.Clamp(MaxClockDriftMs, 0, 5000) : 40;
        MinBufferSeconds = double.IsFinite(MinBufferSeconds) ? Math.Clamp(MinBufferSeconds, 1, 3600) : 60;
        MinDiskFreeBytes = Math.Max(0, MinDiskFreeBytes);
        MinPackFreeBytes = Math.Max(0, MinPackFreeBytes);
        if (DiskFreeBytes < -1) DiskFreeBytes = -1;
        if (PackStorageFreeBytes < -1) PackStorageFreeBytes = -1;
        PackStoragePath = (PackStoragePath ?? "").Trim();
        PermissionsDetail = (PermissionsDetail ?? "").Trim();
        LicencesDetail = (LicencesDetail ?? "").Trim();
    }
}

public static class PreShowCheck
{
    public static HouseCheckReport Run(PreShowInput input, DateTimeOffset? now = null)
    {
        input ??= new PreShowInput();
        input.Normalize();
        var report = new HouseCheckReport { Kind = "pre-show", RanAt = now ?? DateTimeOffset.Now };

        if (input.Cameras.Count == 0)
            report.Checks.Add(Check("cameras", "Cameras present", HouseCheckState.Fail, "No capture cameras are configured."));
        else
        {
            var missing = input.Cameras.Where(camera => !camera.Present).ToList();
            report.Checks.Add(Check("cameras", "Cameras present",
                missing.Count == 0 ? HouseCheckState.Pass : HouseCheckState.Fail,
                missing.Count == 0
                    ? $"{input.Cameras.Count} camera{(input.Cameras.Count == 1 ? "" : "s")} present"
                    : "Missing: " + string.Join(", ", missing.Select(camera => camera.Name))));

            var offline = input.Cameras.Where(camera => camera.Present && !camera.Online).ToList();
            report.Checks.Add(Check("cameras-online", "Cameras online",
                offline.Count == 0 ? HouseCheckState.Pass : HouseCheckState.Fail,
                offline.Count == 0
                    ? "Every configured camera is reporting frames"
                    : string.Join("; ", offline.Select(camera =>
                        $"{camera.Name} is offline{(camera.Reason.Length == 0 ? "" : " — " + camera.Reason)}"))));

            var degraded = input.Cameras.Where(camera => camera.Present && camera.Online && camera.Degraded).ToList();
            report.Checks.Add(Check("cameras-degraded", "Cameras healthy",
                degraded.Count == 0 ? HouseCheckState.Pass : HouseCheckState.Warn,
                degraded.Count == 0
                    ? "No degraded cameras"
                    : string.Join("; ", degraded.Select(camera =>
                        $"{camera.Name} is degraded{(camera.Reason.Length == 0 ? "" : " — " + camera.Reason)}"))));

            var worstDrift = input.Cameras.Max(camera => camera.DriftMs);
            report.Checks.Add(Check("clock-aligned", "Clocks aligned",
                worstDrift <= input.MaxClockDriftMs ? HouseCheckState.Pass : HouseCheckState.Fail,
                $"worst drift {worstDrift:0.#} ms · limit {input.MaxClockDriftMs:0.#} ms"));

            var shallow = input.Cameras.Where(camera => camera.BufferSeconds < input.MinBufferSeconds).ToList();
            report.Checks.Add(Check("buffer-depth", "Buffer depth",
                shallow.Count == 0 ? HouseCheckState.Pass : HouseCheckState.Fail,
                shallow.Count == 0
                    ? $"every angle holds at least {input.MinBufferSeconds:0.#} s"
                    : string.Join("; ", shallow.Select(camera =>
                        $"{camera.Name} holds {camera.BufferSeconds:0.#} s, needs {input.MinBufferSeconds:0.#} s"))));
        }

        var free = input.DiskFreeBytes >= 0
            ? input.DiskFreeBytes
            : input.Cameras.Where(camera => camera.FreeBytes >= 0).Select(camera => camera.FreeBytes).DefaultIfEmpty(-1).Min();
        report.Checks.Add(Check("disk-headroom", "Disk headroom",
            free < 0 ? HouseCheckState.Fail : free >= input.MinDiskFreeBytes ? HouseCheckState.Pass : HouseCheckState.Fail,
            free < 0
                ? "The capture volume could not be read."
                : $"{FormatBytes(free)} free · need {FormatBytes(input.MinDiskFreeBytes)}"));

        var packFree = input.PackStorageFreeBytes >= 0 ? input.PackStorageFreeBytes : free;
        var packsOk = input.PackStorageWritable && packFree >= input.MinPackFreeBytes;
        report.Checks.Add(Check("pack-storage", "Pack storage",
            packsOk ? HouseCheckState.Pass : HouseCheckState.Fail,
            !input.PackStorageWritable
                ? "The pack folder is not writable." + (input.PackStoragePath.Length == 0 ? "" : " " + input.PackStoragePath)
                : packFree < 0
                    ? "The pack volume could not be read."
                    : $"{FormatBytes(packFree)} free · need {FormatBytes(input.MinPackFreeBytes)}"));

        report.Checks.Add(Check("permissions", "Permissions",
            input.PermissionsOk ? HouseCheckState.Pass : HouseCheckState.Fail,
            input.PermissionsOk
                ? (input.PermissionsDetail.Length > 0 ? input.PermissionsDetail : "Review and desk permissions are valid")
                : (input.PermissionsDetail.Length > 0 ? input.PermissionsDetail : "Permissions are missing or invalid")));

        report.Checks.Add(Check("licences", "Licences",
            input.LicencesOk ? HouseCheckState.Pass : HouseCheckState.Fail,
            input.LicencesOk
                ? (input.LicencesDetail.Length > 0 ? input.LicencesDetail : "Show licence is active")
                : (input.LicencesDetail.Length > 0 ? input.LicencesDetail : "Licence is missing or expired")));

        return report;
    }

    static HouseCheck Check(string id, string label, HouseCheckState state, string detail) =>
        new() { Id = id, Label = label, State = state, Detail = detail };

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) return "unknown";
        double value = bytes;
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return $"{value:0.#} {units[unit]}";
    }
}

// ── Capture health, settings, buffer policy, clock, integrity ───────────────────────────────

public enum CameraHealthState { Online, Connecting, Reconnecting, Degraded, Offline }

public sealed class CameraCaptureSettings
{
    public string CameraId { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string Resolution { get; set; } = "1920x1080";
    public double FrameRate { get; set; } = 60;
    public bool ExposureLock { get; set; } = true;
    public double ExposureValue { get; set; }
    public bool RecordAudio { get; set; }
    public string AudioSource { get; set; } = "Venue feed";

    public void Normalize()
    {
        CameraId = (CameraId ?? "").Trim();
        Resolution = (Resolution ?? "").Trim();
        if (Resolution.Length == 0) Resolution = "1920x1080";
        FrameRate = double.IsFinite(FrameRate) ? Math.Clamp(FrameRate, 1, 240) : 60;
        if (!double.IsFinite(ExposureValue)) ExposureValue = 0;
        AudioSource = (AudioSource ?? "").Trim();
        if (AudioSource.Length == 0) AudioSource = RecordAudio ? "Venue feed" : "";
    }

    [JsonIgnore] public string Summary => $"{Resolution} @ {FrameRate:0.##} fps"
        + (ExposureLock ? " · exposure locked" : "")
        + (RecordAudio ? $" · audio {AudioSource}" : "");
}

/// <summary>Per-camera health and the plain statement the desk prints when an angle is degraded.</summary>
public sealed class CameraHealth
{
    public string CameraId { get; set; } = "";
    public string Name { get; set; } = "";
    public CameraHealthState State { get; set; } = CameraHealthState.Offline;
    public string Reason { get; set; } = "";
    public DateTimeOffset? LastFrameAt { get; set; }
    public int ReconnectCount { get; set; }
    public int DroppedFrames { get; set; }
    public double BufferSeconds { get; set; }
    public CameraCaptureSettings Settings { get; set; } = new();

    [JsonIgnore] public bool NeedsAttention => State is not CameraHealthState.Online;
    [JsonIgnore] public bool IsDegraded => State is CameraHealthState.Degraded or CameraHealthState.Reconnecting or CameraHealthState.Offline;

    [JsonIgnore]
    public string Label => $"{Name} · {State.ToString().ToUpperInvariant()}"
        + (Reason.Length == 0 ? "" : " · " + Reason);

    public void Normalize()
    {
        CameraId = (CameraId ?? "").Trim();
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = string.IsNullOrWhiteSpace(CameraId) ? "Camera" : CameraId;
        Reason = (Reason ?? "").Trim();
        if (!Enum.IsDefined(State)) State = CameraHealthState.Offline;
        ReconnectCount = Math.Max(0, ReconnectCount);
        DroppedFrames = Math.Max(0, DroppedFrames);
        if (!double.IsFinite(BufferSeconds) || BufferSeconds < 0) BufferSeconds = 0;
        Settings ??= new CameraCaptureSettings();
        Settings.Normalize();
        if (Settings.CameraId.Length == 0) Settings.CameraId = CameraId;
    }
}

public static class CameraHealthRules
{
    public static string Label(CameraHealthState state) => state switch
    {
        CameraHealthState.Online => "online",
        CameraHealthState.Connecting => "connecting",
        CameraHealthState.Reconnecting => "reconnecting",
        CameraHealthState.Degraded => "degraded",
        _ => "offline"
    };

    public static CameraHealth Create(string id, string name, CameraCaptureSettings? settings = null)
    {
        var health = new CameraHealth
        {
            CameraId = id ?? "",
            Name = name ?? "",
            State = CameraHealthState.Offline,
            Settings = settings ?? new CameraCaptureSettings { CameraId = id ?? "" }
        };
        health.Normalize();
        return health;
    }

    public static CameraHealth MarkOnline(CameraHealth health, DateTimeOffset at, double bufferSeconds = -1)
    {
        health.State = CameraHealthState.Online;
        health.Reason = "";
        health.LastFrameAt = at;
        if (bufferSeconds >= 0 && double.IsFinite(bufferSeconds)) health.BufferSeconds = bufferSeconds;
        health.Normalize();
        return health;
    }

    public static CameraHealth MarkReconnecting(CameraHealth health, string reason, DateTimeOffset at)
    {
        health.State = CameraHealthState.Reconnecting;
        health.Reason = (reason ?? "").Trim();
        health.ReconnectCount++;
        if (health.Reason.Length == 0) health.Reason = "signal lost, reconnecting";
        health.Normalize();
        return health;
    }

    public static CameraHealth MarkDegraded(CameraHealth health, string reason)
    {
        health.State = CameraHealthState.Degraded;
        health.Reason = (reason ?? "").Trim();
        if (health.Reason.Length == 0) health.Reason = "dropped frames or low frame rate";
        health.Normalize();
        return health;
    }

    public static CameraHealth MarkOffline(CameraHealth health, string reason)
    {
        health.State = CameraHealthState.Offline;
        health.Reason = (reason ?? "").Trim();
        if (health.Reason.Length == 0) health.Reason = "no signal";
        health.Normalize();
        return health;
    }

    /// <summary>True while a frame is safe to put in the buffer. After a reconnect the capture
    /// loop resets its frame time, so a frame stamped before the reconnect is rejected instead of
    /// replaying stale pixels.</summary>
    public static bool AcceptFrame(CameraHealth health, DateTimeOffset frameAt, DateTimeOffset now,
        double staleSeconds = 2, DateTimeOffset? reconnectedAt = null)
    {
        if (health.State is CameraHealthState.Offline or CameraHealthState.Connecting) return false;
        if (frameAt > now.AddSeconds(1)) return false;
        if ((now - frameAt).TotalSeconds > Math.Max(0.1, staleSeconds)) return false;
        if (reconnectedAt is { } reconnect && frameAt < reconnect) return false;
        if (health.LastFrameAt is { } last && frameAt < last) return false;
        health.LastFrameAt = frameAt;
        return true;
    }

    public static string Summary(IEnumerable<CameraHealth>? cameras)
    {
        var list = (cameras ?? []).Where(camera => camera is not null).ToList();
        if (list.Count == 0) return "No cameras configured";
        var online = list.Count(camera => camera.State == CameraHealthState.Online);
        var trouble = list.Where(camera => camera.NeedsAttention).ToList();
        return trouble.Count == 0
            ? $"{online}/{list.Count} cameras online"
            : $"{online}/{list.Count} cameras online · " + string.Join("; ", trouble.Select(camera =>
                $"{camera.Name} {(camera.State == CameraHealthState.Online ? "" : Label(camera.State))}{(camera.Reason.Length == 0 ? "" : " (" + camera.Reason + ")")}"));
    }
}

public enum BufferPressureAction { None, SpillToDisk, DropOldestAngle, StopRecording }

/// <summary>How much each angle keeps, the memory ceiling and what gives way first.</summary>
public sealed class CaptureBufferPolicy
{
    /// <summary>Seconds kept per angle. Default is two minutes.</summary>
    public double AngleSeconds { get; set; } = 120;
    public int MemoryCeilingMb { get; set; } = 1024;
    /// <summary>Empty means memory only; a path lets the ring spill to disk before dropping.</summary>
    public string DiskSpillFolder { get; set; } = "";
    /// <summary>Under pressure the oldest angle's oldest frames go before any recording stops.</summary>
    public bool DropOldestAngle { get; set; } = true;
    public double PressurePercent { get; set; } = 90;

    public void Normalize()
    {
        AngleSeconds = double.IsFinite(AngleSeconds) ? Math.Clamp(AngleSeconds, 5, 3600) : 120;
        MemoryCeilingMb = Math.Clamp(MemoryCeilingMb, 64, 262144);
        DiskSpillFolder = (DiskSpillFolder ?? "").Trim();
        PressurePercent = double.IsFinite(PressurePercent) ? Math.Clamp(PressurePercent, 50, 100) : 90;
    }

    public double WarnMemoryMb => MemoryCeilingMb * (PressurePercent / 100.0);

    public BufferPressureAction ActionFor(double memoryUsedMb)
    {
        if (!double.IsFinite(memoryUsedMb) || memoryUsedMb < WarnMemoryMb) return BufferPressureAction.None;
        if (DiskSpillFolder.Length > 0) return BufferPressureAction.SpillToDisk;
        if (DropOldestAngle) return BufferPressureAction.DropOldestAngle;
        return BufferPressureAction.StopRecording;
    }

    /// <summary>Picks the oldest angle and how many seconds to drop to get back under the ceiling.
    /// The caller frees only that angle's oldest frames; the other recordings keep running.</summary>
    public BufferEviction? ChooseEviction(IEnumerable<CaptureAngleBuffer>? angles, double memoryUsedMb)
    {
        if (ActionFor(memoryUsedMb) is not (BufferPressureAction.DropOldestAngle or BufferPressureAction.SpillToDisk))
            return null;
        var oldest = (angles ?? []).Where(angle => angle is not null && angle.Seconds > 0)
            .OrderBy(angle => angle.LastFrameAt ?? DateTimeOffset.MinValue)
            .FirstOrDefault();
        if (oldest is null) return null;
        var over = Math.Max(0, memoryUsedMb - WarnMemoryMb);
        var dropSeconds = oldest.Bytes > 0 && oldest.Seconds > 0
            ? oldest.Seconds * Math.Clamp(over / oldest.Bytes, 0.05, 1)
            : Math.Min(oldest.Seconds, AngleSeconds / 4);
        return new BufferEviction(oldest.CameraId, dropSeconds,
            ActionFor(memoryUsedMb) == BufferPressureAction.SpillToDisk
                ? $"memory {memoryUsedMb:0} MB over warning {WarnMemoryMb:0} MB · spilling {oldest.Name}'s oldest frames to disk"
                : $"memory {memoryUsedMb:0} MB over warning {WarnMemoryMb:0} MB · dropping {oldest.Name}'s oldest frames, other angles keep recording");
    }

    public string Summary => $"{AngleSeconds:0.#} s per angle · {MemoryCeilingMb} MB ceiling"
        + (DiskSpillFolder.Length > 0 ? " · spills to " + DiskSpillFolder : "")
        + (DropOldestAngle ? " · drops oldest angle first" : " · stops recording under pressure");
}

public sealed class CaptureAngleBuffer
{
    public string CameraId { get; set; } = "";
    public string Name { get; set; } = "";
    public double Seconds { get; set; }
    public long Bytes { get; set; }
    public long Frames { get; set; }
    public DateTimeOffset? LastFrameAt { get; set; }

    public void Normalize()
    {
        CameraId = (CameraId ?? "").Trim();
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = CameraId.Length == 0 ? "Camera" : CameraId;
        if (!double.IsFinite(Seconds) || Seconds < 0) Seconds = 0;
        if (Bytes < 0) Bytes = 0;
        if (Frames < 0) Frames = 0;
    }
}

public sealed record BufferEviction(string CameraId, double SecondsToDrop, string Reason);

/// <summary>One capture clock for every angle: offsets saved per camera per game and every clock
/// change recorded so a review can be found by game time later.</summary>
public sealed class CaptureClockOffset
{
    public string GameId { get; set; } = "";
    public string CameraId { get; set; } = "";
    public double OffsetMs { get; set; }
    public DateTimeOffset SavedAt { get; set; } = DateTimeOffset.Now;

    public string Key => $"{GameId}|{CameraId}";

    public void Normalize()
    {
        GameId = (GameId ?? "").Trim();
        CameraId = (CameraId ?? "").Trim();
        if (!double.IsFinite(OffsetMs)) OffsetMs = 0;
    }
}

public sealed class CaptureClockChange
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string GameId { get; set; } = "";
    public DateTimeOffset At { get; set; } = DateTimeOffset.Now;
    public string Label { get; set; } = "";
    public int Period { get; set; } = 1;
    public string GameClock { get; set; } = "";

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        GameId = (GameId ?? "").Trim();
        Label = (Label ?? "").Trim();
        if (Label.Length == 0) Label = "Clock change";
        GameClock = (GameClock ?? "").Trim();
    }
}

public sealed class CaptureClockBook
{
    public List<CaptureClockOffset> Offsets { get; set; } = [];
    public List<CaptureClockChange> Changes { get; set; } = [];

    public void Normalize()
    {
        Offsets ??= [];
        Changes ??= [];
        Offsets = Offsets.Where(offset => offset is not null).Take(4096).ToList();
        foreach (var offset in Offsets) offset.Normalize();
        Changes = Changes.Where(change => change is not null).Take(4096).ToList();
        foreach (var change in Changes) change.Normalize();
    }

    public double OffsetFor(string? gameId, string? cameraId)
    {
        var game = (gameId ?? "").Trim();
        var camera = (cameraId ?? "").Trim();
        return Offsets.LastOrDefault(offset =>
            string.Equals(offset.GameId, game, StringComparison.OrdinalIgnoreCase)
            && string.Equals(offset.CameraId, camera, StringComparison.OrdinalIgnoreCase))?.OffsetMs ?? 0;
    }

    public CaptureClockOffset SaveOffset(string? gameId, string? cameraId, double offsetMs,
        DateTimeOffset? now = null)
    {
        var game = (gameId ?? "").Trim();
        var camera = (cameraId ?? "").Trim();
        var existing = Offsets.FirstOrDefault(offset =>
            string.Equals(offset.GameId, game, StringComparison.OrdinalIgnoreCase)
            && string.Equals(offset.CameraId, camera, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            existing = new CaptureClockOffset { GameId = game, CameraId = camera };
            Offsets.Add(existing);
        }
        existing.OffsetMs = double.IsFinite(offsetMs) ? offsetMs : 0;
        existing.SavedAt = now ?? DateTimeOffset.Now;
        existing.Normalize();
        return existing;
    }

    public CaptureClockChange RecordChange(string? gameId, string? label, int period, string? gameClock,
        DateTimeOffset? at = null)
    {
        var change = new CaptureClockChange
        {
            GameId = (gameId ?? "").Trim(),
            Label = (label ?? "").Trim(),
            Period = Math.Clamp(period, 0, 99),
            GameClock = (gameClock ?? "").Trim(),
            At = at ?? DateTimeOffset.Now
        };
        change.Normalize();
        Changes.Add(change);
        if (Changes.Count > 4096) Changes.RemoveRange(0, Changes.Count - 4096);
        return change;
    }

    public IReadOnlyList<CaptureClockChange> ChangesFor(string? gameId)
    {
        var game = (gameId ?? "").Trim();
        return Changes.Where(change => string.Equals(change.GameId, game, StringComparison.OrdinalIgnoreCase))
            .OrderBy(change => change.At).ToList();
    }

    /// <summary>Translates the wall-clock capture time to game time for a camera.</summary>
    public DateTimeOffset ToGameTime(string? gameId, string? cameraId, DateTimeOffset captureAt) =>
        captureAt.AddMilliseconds(-OffsetFor(gameId, cameraId));
}

public sealed class ClipSegment
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public long Bytes { get; set; }
    public string Sha256 { get; set; } = "";
    public double Seconds { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public bool Complete { get; set; } = true;

    public void Normalize()
    {
        Name = (Name ?? "").Trim();
        Path = (Path ?? "").Trim();
        Sha256 = (Sha256 ?? "").Trim();
        if (!double.IsFinite(Seconds) || Seconds < 0) Seconds = 0;
    }
}

public sealed class ClipIntegrity
{
    public int Schema { get; set; } = HouseFiles.CurrentSchema;
    public string ClipId { get; set; } = "";
    public string Path { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Bytes { get; set; }
    public bool Complete { get; set; } = true;
    public int RecoveredSegments { get; set; }
    public string RepairNote { get; set; } = "";
    public DateTimeOffset FinalizedAt { get; set; } = DateTimeOffset.Now;

    [JsonIgnore] public bool HasRepair => RepairNote.Length > 0 || !Complete;

    [JsonIgnore]
    public string Summary => Complete && RepairNote.Length == 0
        ? $"{Path} · {Bytes} bytes · {Sha256[..Math.Min(12, Sha256.Length)]}…"
        : $"{Path} · recovered {RecoveredSegments} segment{(RecoveredSegments == 1 ? "" : "s")} · {RepairNote}";

    public void Normalize()
    {
        Schema = Math.Max(1, Schema);
        ClipId = (ClipId ?? "").Trim();
        Path = (Path ?? "").Trim();
        Sha256 = (Sha256 ?? "").Trim();
        if (Bytes < 0) Bytes = 0;
        RecoveredSegments = Math.Max(0, RecoveredSegments);
        RepairNote = (RepairNote ?? "").Trim();
    }
}

public static class ClipIntegrityRules
{
    /// <summary>Finalises a finished clip with its size and SHA-256. The digest is what the archive
    /// verify pass and the review desk read back.</summary>
    public static ClipIntegrity? Finalize(string? path, string? clipId = null, bool complete = true,
        string? repairNote = null, DateTimeOffset? at = null)
    {
        var full = (path ?? "").Trim();
        if (full.Length == 0 || !File.Exists(full)) return null;
        var info = new FileInfo(full);
        var digest = HouseFiles.Sha256File(full);
        if (digest.Length == 0) return null;
        var clip = new ClipIntegrity
        {
            ClipId = string.IsNullOrWhiteSpace(clipId) ? System.IO.Path.GetFileNameWithoutExtension(full) : clipId.Trim(),
            Path = System.IO.Path.GetFullPath(full),
            Bytes = info.Length,
            Sha256 = digest,
            Complete = complete,
            RepairNote = (repairNote ?? "").Trim(),
            FinalizedAt = at ?? DateTimeOffset.Now
        };
        clip.Normalize();
        return clip;
    }

    /// <summary>Builds the recovery record after a crash mid-write: only complete segments count,
    /// the last complete one stays playable and the repair note names what was left out.</summary>
    public static ClipIntegrity Recover(string? clipId, IEnumerable<ClipSegment>? segments,
        DateTimeOffset? at = null)
    {
        var list = (segments ?? []).Where(segment => segment is not null).ToList();
        foreach (var segment in list) segment.Normalize();
        var complete = list.Where(segment => segment.Complete).OrderBy(segment => segment.StartedAt).ToList();
        var dropped = list.Where(segment => !segment.Complete).ToList();
        var last = complete.LastOrDefault();
        var combined = new StringBuilder();
        foreach (var segment in complete)
        {
            var digest = segment.Sha256.Length > 0 ? segment.Sha256 : HouseFiles.Sha256File(segment.Path);
            combined.Append(segment.Name).Append('|').Append(segment.Bytes).Append('|').Append(digest).Append('\n');
        }
        var clip = new ClipIntegrity
        {
            ClipId = string.IsNullOrWhiteSpace(clipId) ? "recovered-clip" : clipId.Trim(),
            Path = last?.Path ?? "",
            Bytes = complete.Sum(segment => Math.Max(0, segment.Bytes)),
            Sha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(combined.ToString()))),
            Complete = dropped.Count == 0,
            RecoveredSegments = complete.Count,
            RepairNote = dropped.Count == 0
                ? ""
                : $"{dropped.Count} incomplete segment{(dropped.Count == 1 ? "" : "s")} left out; kept {complete.Count} complete segment{(complete.Count == 1 ? "" : "s")}"
                    + (last is null ? "" : $" up to {last.Name}"),
            FinalizedAt = at ?? DateTimeOffset.Now
        };
        clip.Normalize();
        return clip;
    }

    /// <summary>Reads the clip back and checks its size and digest. Null means it is intact;
    /// otherwise the answer says exactly what is wrong.</summary>
    public static string? Verify(ClipIntegrity clip)
    {
        if (clip is null) return "No clip digest was recorded.";
        if (clip.Path.Length == 0 || !File.Exists(clip.Path))
            return clip.Path.Length == 0 ? "No playable clip path was recorded." : $"The clip file is missing: {clip.Path}";
        if (clip.Complete && clip.RepairNote.Length == 0)
        {
            var info = new FileInfo(clip.Path);
            if (clip.Bytes > 0 && info.Length != clip.Bytes)
                return $"The clip size changed: expected {clip.Bytes} bytes, found {info.Length}.";
            var digest = HouseFiles.Sha256File(clip.Path);
            if (digest.Length == 0) return "The clip file could not be read.";
            if (clip.Sha256.Length > 0 && !string.Equals(digest, clip.Sha256, StringComparison.OrdinalIgnoreCase))
                return "The clip digest does not match the recorded SHA-256.";
        }
        return null;
    }
}

// ── Retention, archive and storage map ─────────────────────────────────────────────────────

public enum HouseMediaKind { Clip, Buffer, Pack, CutupOutput, AnnotatedClip, Archive }

public sealed class HouseMediaItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public HouseMediaKind Kind { get; set; } = HouseMediaKind.Clip;
    public long SizeBytes { get; set; }
    public List<string> Tags { get; set; } = [];
    public int Rating { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? LastAccessedAt { get; set; }
    public bool Pinned { get; set; }
    /// <summary>How many published cutups still reference this file. A referenced file is never
    /// deleted by retention; the preview reports it first.</summary>
    public int CutupReferences { get; set; }

    [JsonIgnore] public bool Protected => Pinned || CutupReferences > 0 || Kind == HouseMediaKind.CutupOutput;

    [JsonIgnore]
    public string Summary => $"{Kind} · {(GameName.Length > 0 ? GameName : GameId)} · {(Name.Length > 0 ? Name : System.IO.Path.GetFileName(Path))} · {PreShowCheck.FormatBytes(SizeBytes)}"
        + (CutupReferences > 0 ? $" · referenced by {CutupReferences} cutup{(CutupReferences == 1 ? "" : "s")}" : "")
        + (Pinned ? " · pinned" : "");

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Id = Id.Trim();
        GameId = (GameId ?? "").Trim();
        GameName = (GameName ?? "").Trim();
        Name = (Name ?? "").Trim();
        Path = (Path ?? "").Trim();
        Tags ??= [];
        Tags = Tags.Where(tag => !string.IsNullOrWhiteSpace(tag)).Select(tag => tag.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(64).ToList();
        if (SizeBytes < 0) SizeBytes = 0;
        if (Rating < 0) Rating = 0;
        if (CutupReferences < 0) CutupReferences = 0;
        if (!Enum.IsDefined(Kind)) Kind = HouseMediaKind.Clip;
    }
}

public enum RetentionRuleKind { Tag, RatingAtMost, OlderThanDays, Play, Buffer }

/// <summary>A retention rule. Delete rules select candidates; a Keep rule protects what it matches.
/// Rules are evaluated in <see cref="RetentionPolicy.Preview"/> so nothing is deleted unseen.</summary>
public sealed class RetentionRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public RetentionRuleKind Kind { get; set; } = RetentionRuleKind.OlderThanDays;
    public bool Enabled { get; set; } = true;
    /// <summary>True means matching items are protected (kept); false means they are candidates
    /// to archive or delete.</summary>
    public bool Keep { get; set; }
    public string Value { get; set; } = "";
    public int Days { get; set; } = 30;
    public int RatingAtMost { get; set; } = 2;
    public string PlayId { get; set; } = "";

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Id = Id.Trim();
        Value = (Value ?? "").Trim();
        PlayId = (PlayId ?? "").Trim();
        Days = Math.Clamp(Days, 1, 3650);
        RatingAtMost = Math.Clamp(RatingAtMost, 0, 5);
        if (!Enum.IsDefined(Kind)) Kind = RetentionRuleKind.OlderThanDays;
    }

    public bool Matches(HouseMediaItem item, DateTimeOffset now)
    {
        if (!Enabled || item is null) return false;
        return Kind switch
        {
            RetentionRuleKind.Tag => Value.Length > 0 && item.Tags.Any(tag =>
                string.Equals(tag, Value, StringComparison.OrdinalIgnoreCase)),
            RetentionRuleKind.RatingAtMost => item.Rating > 0 && item.Rating <= RatingAtMost,
            RetentionRuleKind.OlderThanDays => (now - item.CreatedAt).TotalDays >= Days,
            RetentionRuleKind.Play => PlayId.Length > 0 && (string.Equals(item.Id, PlayId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.Name, PlayId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.Path, PlayId, StringComparison.OrdinalIgnoreCase)),
            RetentionRuleKind.Buffer => item.Kind == HouseMediaKind.Buffer,
            _ => false
        };
    }

    public override string ToString() => !Enabled
        ? $"Off · {Describe()}"
        : $"{(Keep ? "KEEP" : "REMOVE")} · {Describe()}";

    public string Describe() => Kind switch
    {
        RetentionRuleKind.Tag => $"tag “{Value}”",
        RetentionRuleKind.RatingAtMost => $"rating ≤ {RatingAtMost}",
        RetentionRuleKind.OlderThanDays => $"older than {Days} day{(Days == 1 ? "" : "s")}",
        RetentionRuleKind.Play => $"play {(PlayId.Length == 0 ? Value : PlayId)}",
        RetentionRuleKind.Buffer => "ring buffer files",
        _ => "rule"
    };
}

public enum RetentionAction { Keep, Archive, Delete }

public sealed class RetentionDecision
{
    public HouseMediaItem Item { get; set; } = new();
    public RetentionAction Action { get; set; } = RetentionAction.Keep;
    public string Reason { get; set; } = "";
    public bool Protected { get; set; }

    public override string ToString() => $"{Action.ToString().ToUpperInvariant(),-7} · {Item.Summary} · {Reason}";
}

public sealed class RetentionPreview
{
    public DateTimeOffset At { get; set; } = DateTimeOffset.Now;
    public List<RetentionDecision> Decisions { get; set; } = [];
    public List<string> BlockedReferences { get; set; } = [];
    public bool QuotaWarning { get; set; }
    public string QuotaMessage { get; set; } = "";
    public long FreedBytes { get; set; }
    public long ArchiveBytes { get; set; }

    [JsonIgnore] public IReadOnlyList<RetentionDecision> Deletes => Decisions.Where(decision => decision.Action == RetentionAction.Delete).ToList();
    [JsonIgnore] public IReadOnlyList<RetentionDecision> Archives => Decisions.Where(decision => decision.Action == RetentionAction.Archive).ToList();
    [JsonIgnore] public IReadOnlyList<RetentionDecision> Keeps => Decisions.Where(decision => decision.Action == RetentionAction.Keep).ToList();
    [JsonIgnore] public IReadOnlyList<RetentionDecision> ProtectedItems => Decisions.Where(decision => decision.Protected).ToList();
    [JsonIgnore] public int DeleteCount => Deletes.Count;
    [JsonIgnore] public int ArchiveCount => Archives.Count;
    [JsonIgnore] public int KeepCount => Keeps.Count;

    [JsonIgnore]
    public string Summary => $"{Decisions.Count} item{(Decisions.Count == 1 ? "" : "s")} · {DeleteCount} delete · {ArchiveCount} archive · {KeepCount} keep"
        + $" · frees {PreShowCheck.FormatBytes(FreedBytes)}"
        + (QuotaWarning ? " · " + QuotaMessage : "")
        + (BlockedReferences.Count > 0 ? $" · {BlockedReferences.Count} protected reference{(BlockedReferences.Count == 1 ? "" : "s")}" : "");

    [JsonIgnore]
    public string Text => Summary + Environment.NewLine + string.Join(Environment.NewLine, Decisions.Select(decision => decision.ToString()));
}

public sealed class RetentionPolicy
{
    public List<RetentionRule> Rules { get; set; } = [];
    /// <summary>When set and <see cref="ArchiveBeforeDelete"/> is on, matching items are archived
    /// first instead of deleted straight away.</summary>
    public string ArchiveFolder { get; set; } = "";
    public bool ArchiveBeforeDelete { get; set; } = true;
    /// <summary>Warn before the disk is this full.</summary>
    public double QuotaWarningPercent { get; set; } = 85;
    public long DiskCapacityBytes { get; set; }

    public void Normalize()
    {
        Rules ??= [];
        Rules = Rules.Where(rule => rule is not null).Take(256).ToList();
        foreach (var rule in Rules) rule.Normalize();
        ArchiveFolder = (ArchiveFolder ?? "").Trim();
        QuotaWarningPercent = double.IsFinite(QuotaWarningPercent) ? Math.Clamp(QuotaWarningPercent, 50, 99) : 85;
        if (DiskCapacityBytes < 0) DiskCapacityBytes = 0;
    }

    public RetentionPreview Preview(IEnumerable<HouseMediaItem>? items, DateTimeOffset? now = null,
        long usedBytes = -1, long capacityBytes = -1)
    {
        var at = now ?? DateTimeOffset.Now;
        Normalize();
        var preview = new RetentionPreview { At = at };
        foreach (var raw in (items ?? []).Where(item => item is not null))
        {
            raw.Normalize();
            var item = raw;
            var keepRules = Rules.Where(rule => rule.Enabled && rule.Keep && rule.Matches(item, at)).ToList();
            var removeRules = Rules.Where(rule => rule.Enabled && !rule.Keep && rule.Matches(item, at)).ToList();
            var decision = new RetentionDecision { Item = item };

            if (item.Protected)
            {
                decision.Action = RetentionAction.Keep;
                decision.Protected = true;
                decision.Reason = item.CutupReferences > 0
                    ? $"referenced by {item.CutupReferences} published cutup{(item.CutupReferences == 1 ? "" : "s")} — report before deleting"
                    : item.Kind == HouseMediaKind.CutupOutput ? "published cutup output"
                    : "pinned";
                if (item.CutupReferences > 0)
                    preview.BlockedReferences.Add($"{item.Summary} — referenced by {item.CutupReferences} cutup{(item.CutupReferences == 1 ? "" : "s")}");
            }
            else if (keepRules.Count > 0)
            {
                decision.Action = RetentionAction.Keep;
                decision.Reason = "keep rule: " + string.Join(", ", keepRules.Select(rule => rule.Describe()));
            }
            else if (removeRules.Count > 0)
            {
                var reason = string.Join(", ", removeRules.Select(rule => rule.Describe()));
                var archive = ArchiveBeforeDelete && ArchiveFolder.Length > 0;
                decision.Action = archive ? RetentionAction.Archive : RetentionAction.Delete;
                decision.Reason = reason + (archive ? " · archived first" : "");
                if (archive) preview.ArchiveBytes += item.SizeBytes;
                else preview.FreedBytes += item.SizeBytes;
            }
            else
            {
                decision.Action = RetentionAction.Keep;
                decision.Reason = "no rule matched";
            }
            preview.Decisions.Add(decision);
        }

        var capacity = capacityBytes >= 0 ? capacityBytes : DiskCapacityBytes;
        if (capacity > 0 && usedBytes >= 0)
        {
            var freeAfter = Math.Max(0, capacity - usedBytes + preview.FreedBytes);
            var usedPercent = 100.0 * (capacity - freeAfter) / capacity;
            if (usedPercent >= QuotaWarningPercent || freeAfter <= 0)
            {
                preview.QuotaWarning = true;
                preview.QuotaMessage = $"disk {usedPercent:0}% full · quota warning at {QuotaWarningPercent:0}% · {PreShowCheck.FormatBytes(freeAfter)} free after preview";
            }
        }
        return preview;
    }

    public string Summary => Rules.Count == 0
        ? "No retention rules · nothing is removed automatically"
        : $"{Rules.Count} rule{(Rules.Count == 1 ? "" : "s")} · {Rules.Count(rule => rule.Keep)} keep · {Rules.Count(rule => !rule.Keep)} remove"
            + (ArchiveFolder.Length > 0 ? " · archive " + ArchiveFolder : " · delete only");
}

/// <summary>Applies a previewed retention pass. Protected items are never touched and a failed
/// move leaves the source in place.</summary>
public static class RetentionExecutor
{
    public static HouseActionReport Apply(RetentionPreview preview, RetentionPolicy policy)
    {
        var report = new HouseActionReport();
        if (preview is null) { report.Message = "Preview retention rules first."; return report; }
        policy ??= new RetentionPolicy();
        policy.Normalize();
        foreach (var decision in preview.Decisions)
        {
            if (decision.Action == RetentionAction.Keep || decision.Protected) continue;
            var path = decision.Item.Path;
            if (path.Length == 0 || !File.Exists(path))
            {
                report.Skipped++;
                continue;
            }
            try
            {
                if (decision.Action == RetentionAction.Archive && policy.ArchiveFolder.Length > 0)
                {
                    var entry = ArchiveService.ArchiveFile(path, new ArchiveTier
                    {
                        Kind = ArchiveTierKind.LocalFolder, Path = policy.ArchiveFolder, Enabled = true
                    }, decision.Item.GameId);
                    if (entry is null) { report.Failed++; continue; }
                    try { File.Delete(path); } catch { report.Failed++; continue; }
                    report.Archived++;
                    report.ArchivedBytes += entry.Bytes;
                }
                else if (decision.Action == RetentionAction.Delete)
                {
                    File.Delete(path);
                    report.Deleted++;
                    report.DeletedBytes += decision.Item.SizeBytes;
                }
            }
            catch { report.Failed++; }
        }
        report.Message = $"Retention pass · {report.Deleted} deleted · {report.Archived} archived · {report.Skipped} skipped · {report.Failed} failed"
            + $" · freed {PreShowCheck.FormatBytes(report.DeletedBytes)}";
        return report;
    }
}

public sealed class HouseActionReport
{
    public int Deleted { get; set; }
    public int Archived { get; set; }
    public int Skipped { get; set; }
    public int Failed { get; set; }
    public long DeletedBytes { get; set; }
    public long ArchivedBytes { get; set; }
    public string Message { get; set; } = "";

    [JsonIgnore] public bool Ok => Failed == 0;
}

public enum ArchiveTierKind { LocalFolder, ExternalDrive, NetworkShare }

/// <summary>Where archived clips and packs live: an external drive or a network share.</summary>
public sealed class ArchiveTier
{
    public ArchiveTierKind Kind { get; set; } = ArchiveTierKind.ExternalDrive;
    public string Path { get; set; } = "";
    public string Label { get; set; } = "";
    public bool Enabled { get; set; }

    public void Normalize()
    {
        Path = (Path ?? "").Trim();
        Label = (Label ?? "").Trim();
        if (Label.Length == 0) Label = Kind switch
        {
            ArchiveTierKind.NetworkShare => "Network share",
            ArchiveTierKind.ExternalDrive => "External drive",
            _ => "Local folder"
        };
        if (!Enum.IsDefined(Kind)) Kind = ArchiveTierKind.LocalFolder;
    }

    public bool IsAvailable() => Enabled && Path.Length > 0 && Directory.Exists(Path) && IsWritable(Path);

    public string Summary => $"{Label} · {(Enabled ? "on" : "off")} · {(Path.Length == 0 ? "no folder set" : Path)}"
        + (Enabled && Path.Length > 0 && !IsAvailable() ? " · NOT AVAILABLE" : "");

    public static bool IsWritable(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var probe = System.IO.Path.Combine(folder, $".scoreplus-write-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }
}

public sealed class ArchiveManifestEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string GameId { get; set; } = "";
    public string Name { get; set; } = "";
    public string OriginalPath { get; set; } = "";
    public string ArchivePath { get; set; } = "";
    public long Bytes { get; set; }
    public string Sha256 { get; set; } = "";
    public DateTimeOffset ArchivedAt { get; set; } = DateTimeOffset.Now;

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        GameId = (GameId ?? "").Trim();
        Name = (Name ?? "").Trim();
        OriginalPath = (OriginalPath ?? "").Trim();
        ArchivePath = (ArchivePath ?? "").Trim();
        Sha256 = (Sha256 ?? "").Trim();
        if (Bytes < 0) Bytes = 0;
    }

    [JsonIgnore] public string Summary => $"{Name} · {PreShowCheck.FormatBytes(Bytes)} · {ArchivedAt:yyyy-MM-dd HH:mm}";
}

public sealed class ArchiveManifest
{
    public int Schema { get; set; } = HouseFiles.CurrentSchema;
    public string Root { get; set; } = "";
    public List<ArchiveManifestEntry> Entries { get; set; } = [];

    public const string FileName = "archive.json";

    public void Normalize()
    {
        Schema = Math.Max(1, Schema);
        Root = (Root ?? "").Trim();
        Entries ??= [];
        Entries = Entries.Where(entry => entry is not null).Take(100000).ToList();
        foreach (var entry in Entries) entry.Normalize();
    }

    public static ArchiveManifest Load(string folder)
    {
        var path = System.IO.Path.Combine(folder, FileName);
        var manifest = new ArchiveManifest { Root = folder };
        try
        {
            if (File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<ArchiveManifest>(File.ReadAllText(path));
                if (loaded is not null) manifest = loaded;
            }
        }
        catch { }
        manifest.Normalize();
        if (string.IsNullOrWhiteSpace(manifest.Root)) manifest.Root = folder;
        return manifest;
    }

    public void Save(string? folder = null)
    {
        var root = (folder ?? Root).Trim();
        Normalize();
        if (root.Length == 0) return;
        Root = root;
        Directory.CreateDirectory(root);
        HouseFiles.WriteJsonAtomic(System.IO.Path.Combine(root, FileName), this);
    }
}

public sealed class ArchiveVerifyReport
{
    public DateTimeOffset At { get; set; } = DateTimeOffset.Now;
    public string Root { get; set; } = "";
    public int Checked { get; set; }
    public int Verified { get; set; }
    public int Missing { get; set; }
    public int Corrupt { get; set; }
    public List<string> Problems { get; set; } = [];
    public bool Passed => Missing == 0 && Corrupt == 0;

    public string Summary => Passed
        ? $"ARCHIVE OK · {Verified}/{Checked} files read back and matched"
        : $"ARCHIVE FAIL · {Missing} missing · {Corrupt} corrupt · {Verified}/{Checked} verified";

    public string Text => Summary + (Problems.Count == 0 ? "" : Environment.NewLine + string.Join(Environment.NewLine, Problems));
}

public static class ArchiveService
{
    public static ArchiveManifestEntry? ArchiveFile(string? sourcePath, ArchiveTier? tier, string? gameId = null,
        DateTimeOffset? at = null)
    {
        var source = (sourcePath ?? "").Trim();
        if (source.Length == 0 || !File.Exists(source)) return null;
        tier ??= new ArchiveTier();
        tier.Normalize();
        if (!tier.Enabled || tier.Path.Length == 0) return null;
        try
        {
            Directory.CreateDirectory(tier.Path);
            var folder = System.IO.Path.Combine(tier.Path,
                string.IsNullOrWhiteSpace(gameId) ? "ungrouped" : SafeFolder(gameId));
            Directory.CreateDirectory(folder);
            var name = System.IO.Path.GetFileName(source);
            var entry = new ArchiveManifestEntry
            {
                GameId = (gameId ?? "").Trim(),
                Name = name,
                OriginalPath = System.IO.Path.GetFullPath(source),
                Bytes = new FileInfo(source).Length,
                Sha256 = HouseFiles.Sha256File(source),
                ArchivedAt = at ?? DateTimeOffset.Now
            };
            if (entry.Sha256.Length == 0) return null;
            var target = System.IO.Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)}-{entry.Id[..8]}{Path.GetExtension(name)}");
            var temp = target + ".tmp";
            File.Copy(source, temp, true);
            if (!string.Equals(HouseFiles.Sha256File(temp), entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(temp); } catch { }
                return null;
            }
            File.Move(temp, target, true);
            entry.ArchivePath = target;
            var manifest = ArchiveManifest.Load(tier.Path);
            manifest.Entries.Add(entry);
            manifest.Save(tier.Path);
            return entry;
        }
        catch { return null; }
    }

    /// <summary>Reads every file in the archive back and compares its digest. The verify pass is
    /// the only proof an archive on a shelf or a share is still good.</summary>
    public static ArchiveVerifyReport Verify(string? folder, DateTimeOffset? at = null)
    {
        var root = (folder ?? "").Trim();
        var report = new ArchiveVerifyReport { Root = root, At = at ?? DateTimeOffset.Now };
        if (root.Length == 0 || !Directory.Exists(root))
        {
            report.Problems.Add("The archive folder is not available.");
            report.Missing = 1;
            return report;
        }
        var manifest = ArchiveManifest.Load(root);
        foreach (var entry in manifest.Entries)
        {
            report.Checked++;
            var path = entry.ArchivePath;
            if (path.Length == 0 || !File.Exists(path))
            {
                report.Missing++;
                report.Problems.Add($"MISSING · {entry.Name} · {entry.OriginalPath}");
                continue;
            }
            var info = new FileInfo(path);
            if (entry.Bytes > 0 && info.Length != entry.Bytes)
            {
                report.Corrupt++;
                report.Problems.Add($"SIZE · {entry.Name} · expected {entry.Bytes} bytes, found {info.Length}");
                continue;
            }
            var digest = HouseFiles.Sha256File(path);
            if (entry.Sha256.Length == 0 || !string.Equals(digest, entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                report.Corrupt++;
                report.Problems.Add($"DIGEST · {entry.Name} · SHA-256 does not match");
                continue;
            }
            report.Verified++;
        }
        return report;
    }

    /// <summary>Verifies one archived file and copies it back to a target path atomically. Null
    /// means it was restored; otherwise the answer says why it was refused.</summary>
    public static string? RestoreFile(ArchiveManifestEntry? entry, string? targetPath)
    {
        if (entry is null) return "No archive entry was given.";
        if (targetPath is null || targetPath.Trim().Length == 0) return "No restore path was given.";
        if (!File.Exists(entry.ArchivePath)) return $"The archived file is missing: {entry.ArchivePath}";
        var digest = HouseFiles.Sha256File(entry.ArchivePath);
        if (entry.Sha256.Length == 0 || !string.Equals(digest, entry.Sha256, StringComparison.OrdinalIgnoreCase))
            return $"The archived file failed its SHA-256 check: {entry.Name}";
        try
        {
            var folder = System.IO.Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
            var temp = targetPath + ".restore.tmp";
            File.Copy(entry.ArchivePath, temp, true);
            if (!string.Equals(HouseFiles.Sha256File(temp), entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(temp); } catch { }
                return "The restored copy failed its digest check.";
            }
            File.Move(temp, targetPath, true);
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    static string SafeFolder(string value)
    {
        var clean = new string((value ?? "").Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_').ToArray());
        return clean.Length == 0 ? "game" : clean[..Math.Min(64, clean.Length)];
    }
}

public sealed class GameStorageCost
{
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public long ClipsBytes { get; set; }
    public long BuffersBytes { get; set; }
    public long PacksBytes { get; set; }
    public long OutputsBytes { get; set; }
    public long CutupBytes { get; set; }
    public long FreeableBytes { get; set; }
    public long TotalBytes => ClipsBytes + BuffersBytes + PacksBytes + OutputsBytes + CutupBytes;
    public int ItemCount { get; set; }

    public string Summary => $"{(GameName.Length > 0 ? GameName : GameId)} · {PreShowCheck.FormatBytes(TotalBytes)}"
        + $" · {ItemCount} item{(ItemCount == 1 ? "" : "s")} · {PreShowCheck.FormatBytes(FreeableBytes)} freeable";
}

public sealed class StorageMapReport
{
    public DateTimeOffset At { get; set; } = DateTimeOffset.Now;
    public List<GameStorageCost> Games { get; set; } = [];
    public long TotalBytes { get; set; }
    public long FreeableBufferBytes { get; set; }
    public long FreeableBytes { get; set; }
    public long PublishedCutupBytes { get; set; }

    public string Summary => $"{PreShowCheck.FormatBytes(TotalBytes)} total · {PreShowCheck.FormatBytes(FreeableBufferBytes)} ring buffer"
        + $" · {PreShowCheck.FormatBytes(FreeableBytes)} freeable · {PreShowCheck.FormatBytes(PublishedCutupBytes)} published cutups kept";

    public string Text => Summary + (Games.Count == 0 ? Environment.NewLine + "No game media was found." :
        Environment.NewLine + string.Join(Environment.NewLine, Games.OrderByDescending(game => game.TotalBytes).Select(game => game.Summary)));
}

/// <summary>What each game costs, what can be freed and a safe "free the buffer, keep the published
/// cutups" action.</summary>
public static class StorageMap
{
    public static StorageMapReport Build(IEnumerable<HouseMediaItem>? items, DateTimeOffset? at = null)
    {
        var list = (items ?? []).Where(item => item is not null).ToList();
        foreach (var item in list) item.Normalize();
        var report = new StorageMapReport { At = at ?? DateTimeOffset.Now };
        foreach (var group in list.GroupBy(item => string.IsNullOrWhiteSpace(item.GameId) ? "ungrouped" : item.GameId,
            StringComparer.OrdinalIgnoreCase))
        {
            var rows = group.ToList();
            var cost = new GameStorageCost
            {
                GameId = group.Key,
                GameName = rows.Select(row => row.GameName).FirstOrDefault(name => name.Length > 0) ?? "",
                ClipsBytes = rows.Where(row => row.Kind is HouseMediaKind.Clip or HouseMediaKind.AnnotatedClip).Sum(row => row.SizeBytes),
                BuffersBytes = rows.Where(row => row.Kind == HouseMediaKind.Buffer).Sum(row => row.SizeBytes),
                PacksBytes = rows.Where(row => row.Kind == HouseMediaKind.Pack).Sum(row => row.SizeBytes),
                OutputsBytes = rows.Where(row => row.Kind == HouseMediaKind.CutupOutput).Sum(row => row.SizeBytes),
                CutupBytes = rows.Where(row => row.CutupReferences > 0).Sum(row => row.SizeBytes),
                ItemCount = rows.Count
            };
            cost.FreeableBytes = rows.Where(Freeable).Sum(row => row.SizeBytes);
            report.Games.Add(cost);
        }
        report.TotalBytes = list.Sum(item => item.SizeBytes);
        report.FreeableBufferBytes = list.Where(item => item.Kind == HouseMediaKind.Buffer && !item.Protected).Sum(item => item.SizeBytes);
        report.FreeableBytes = list.Where(Freeable).Sum(item => item.SizeBytes);
        report.PublishedCutupBytes = list.Where(item => item.Kind == HouseMediaKind.CutupOutput || item.CutupReferences > 0)
            .Sum(item => item.SizeBytes);
        return report;
    }

    static bool Freeable(HouseMediaItem item) => !item.Protected
        && item.Kind is HouseMediaKind.Buffer or HouseMediaKind.Clip or HouseMediaKind.AnnotatedClip;

    /// <summary>Reports the ring buffer files that can be freed without touching any clip a
    /// published cutup references. With <paramref name="deleteFiles"/> false it only plans.</summary>
    public static HouseActionReport FreeBuffer(IEnumerable<HouseMediaItem>? items, bool deleteFiles = false,
        Action<string>? audit = null)
    {
        var report = new HouseActionReport();
        var list = (items ?? []).Where(item => item is not null && item.Kind == HouseMediaKind.Buffer).ToList();
        foreach (var item in list)
        {
            item.Normalize();
            if (item.Protected)
            {
                report.Skipped++;
                report.Message += $"Kept {item.Name}: referenced by {item.CutupReferences} published cutup(s). ";
                continue;
            }
            if (!deleteFiles)
            {
                report.DeletedBytes += item.SizeBytes;
                report.Deleted++;
                continue;
            }
            if (item.Path.Length == 0 || !File.Exists(item.Path)) { report.Skipped++; continue; }
            try
            {
                File.Delete(item.Path);
                report.Deleted++;
                report.DeletedBytes += item.SizeBytes;
                audit?.Invoke($"Freed buffer file {item.Name}");
            }
            catch { report.Failed++; }
        }
        report.Message = $"Free the buffer · {report.Deleted} file{(report.Deleted == 1 ? "" : "s")} · {PreShowCheck.FormatBytes(report.DeletedBytes)}"
            + (deleteFiles ? "" : " planned (nothing deleted)")
            + (report.Skipped > 0 ? $" · {report.Skipped} kept" : "")
            + (report.Failed > 0 ? $" · {report.Failed} failed" : "");
        return report;
    }
}

// ── Review failover and written marks ───────────────────────────────────────────────────────

/// <summary>One marked range, written to the journal the moment it is made so a failover can
/// never lose the mark that was under the operator's hand.</summary>
public sealed class ReviewMark
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string GameId { get; set; } = "";
    public string PlayId { get; set; } = "";
    public string Machine { get; set; } = "";
    public DateTimeOffset At { get; set; } = DateTimeOffset.Now;
    public double MarkInBack { get; set; }
    public double MarkOutBack { get; set; }
    public int CameraIndex { get; set; } = -1;
    public bool Complete { get; set; }
    public DateTimeOffset? SyncedAt { get; set; }
    public string Note { get; set; } = "";

    [JsonIgnore] public double RangeSeconds => Math.Max(0, MarkInBack - MarkOutBack);

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Id = Id.Trim();
        GameId = (GameId ?? "").Trim();
        PlayId = (PlayId ?? "").Trim();
        Machine = (Machine ?? "").Trim();
        Note = (Note ?? "").Trim();
        if (!double.IsFinite(MarkInBack) || MarkInBack < 0) MarkInBack = 0;
        if (!double.IsFinite(MarkOutBack) || MarkOutBack < 0) MarkOutBack = 0;
    }

    public override string ToString() => $"{(Complete ? "Marked" : "Marking")} · {PlayId} · {MarkInBack:0.0}s–{MarkOutBack:0.0}s · {Machine}"
        + (Note.Length == 0 ? "" : " · " + Note);
}

/// <summary>Append-only journal of marked ranges. Each change is written atomically as it happens,
/// so a power cut or failover keeps every range already marked.</summary>
public sealed class ReviewMarkJournal
{
    readonly object _gate = new();
    public string FilePath { get; }
    public List<ReviewMark> Marks { get; private set; } = [];

    public ReviewMarkJournal(string? filePath = null)
    {
        FilePath = string.IsNullOrWhiteSpace(filePath) ? AppPaths.Combine("review-marks.json") : filePath!;
        Reload();
    }

    public void Reload()
    {
        lock (_gate)
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var loaded = JsonSerializer.Deserialize<List<ReviewMark>>(File.ReadAllText(FilePath));
                    if (loaded is not null) Marks = loaded;
                }
            }
            catch { Marks = []; }
            Marks ??= [];
            Marks = Marks.Where(mark => mark is not null).Take(10000).ToList();
            foreach (var mark in Marks) mark.Normalize();
        }
    }

    void Save()
    {
        try { HouseFiles.WriteJsonAtomic(FilePath, Marks); } catch { }
    }

    public ReviewMark Append(ReviewMark mark)
    {
        mark ??= new ReviewMark();
        mark.Normalize();
        lock (_gate)
        {
            Marks.RemoveAll(existing => string.Equals(existing.Id, mark.Id, StringComparison.OrdinalIgnoreCase));
            Marks.Add(mark);
            if (Marks.Count > 10000) Marks.RemoveRange(0, Marks.Count - 10000);
            Save();
        }
        return mark;
    }

    public ReviewMark BeginMark(string? gameId, string? playId, string? machine, double markInBack,
        double markOutBack = 0, int cameraIndex = -1, DateTimeOffset? at = null)
    {
        var mark = new ReviewMark
        {
            GameId = gameId ?? "",
            PlayId = playId ?? "",
            Machine = machine ?? Environment.MachineName,
            MarkInBack = markInBack,
            MarkOutBack = markOutBack,
            CameraIndex = cameraIndex,
            At = at ?? DateTimeOffset.Now,
            Complete = false
        };
        return Append(mark);
    }

    public ReviewMark? UpdateMark(string? id, double markInBack, double markOutBack, bool complete = false,
        string? note = null)
    {
        lock (_gate)
        {
            var mark = Marks.FirstOrDefault(candidate => string.Equals(candidate.Id, id, StringComparison.OrdinalIgnoreCase));
            if (mark is null) return null;
            mark.MarkInBack = Math.Max(0, double.IsFinite(markInBack) ? markInBack : mark.MarkInBack);
            mark.MarkOutBack = Math.Max(0, double.IsFinite(markOutBack) ? markOutBack : mark.MarkOutBack);
            mark.Complete = complete;
            if (!string.IsNullOrWhiteSpace(note)) mark.Note = note.Trim();
            mark.Normalize();
            Save();
            return mark;
        }
    }

    public ReviewMark? CompleteMark(string? id, double markOutBack, string? note = null) =>
        UpdateMark(id, Marks.FirstOrDefault(mark => string.Equals(mark.Id, id, StringComparison.OrdinalIgnoreCase))?.MarkInBack ?? 0,
            markOutBack, complete: true, note);

    public IReadOnlyList<ReviewMark> InProgress()
    {
        lock (_gate) return Marks.Where(mark => !mark.Complete).ToList();
    }

    public IReadOnlyList<ReviewMark> ForGame(string? gameId)
    {
        var game = (gameId ?? "").Trim();
        lock (_gate)
            return Marks.Where(mark => string.Equals(mark.GameId, game, StringComparison.OrdinalIgnoreCase))
                .OrderBy(mark => mark.At).ToList();
    }

    /// <summary>A backup machine adopts every mark the failed desk had started; the ranges stay as
    /// they were marked, and the journal records who finished them.</summary>
    public HouseActionReport AdoptInProgress(string newMachine, DateTimeOffset? at = null)
    {
        var report = new HouseActionReport();
        var machine = (newMachine ?? "").Trim();
        if (machine.Length == 0) machine = Environment.MachineName;
        lock (_gate)
        {
            foreach (var mark in Marks.Where(mark => !mark.Complete))
            {
                mark.Machine = machine;
                mark.SyncedAt = at ?? DateTimeOffset.Now;
                mark.Note = (mark.Note.Length == 0 ? "" : mark.Note + " · ")
                    + $"recovered by {machine} after failover";
                report.Skipped++; // recovered, not deleted/archived
            }
            if (Marks.Any(mark => !mark.Complete || mark.SyncedAt is not null)) Save();
        }
        report.Message = $"Adopted {report.Skipped} in-progress mark{(report.Skipped == 1 ? "" : "s")} on {machine}; no marked range was lost.";
        return report;
    }

    public string Summary => $"{Marks.Count} mark{(Marks.Count == 1 ? "" : "s")} · {InProgress().Count} in progress · {FilePath}";
}

public sealed class ReviewFailoverSettings
{
    public bool Enabled { get; set; }
    public string PrimaryMachine { get; set; } = Environment.MachineName;
    public string BackupMachine { get; set; } = "";
    public double LeaseSeconds { get; set; } = 8;

    public void Normalize()
    {
        PrimaryMachine = (PrimaryMachine ?? "").Trim();
        if (PrimaryMachine.Length == 0) PrimaryMachine = Environment.MachineName;
        BackupMachine = (BackupMachine ?? "").Trim();
        LeaseSeconds = double.IsFinite(LeaseSeconds) ? Math.Clamp(LeaseSeconds, 2, 120) : 8;
    }
}

public sealed class ReviewFailoverState
{
    public string RecordingMachine { get; set; } = "";
    public DateTimeOffset? LastRehearsedAt { get; set; }
    public double LastRehearsalSeconds { get; set; }
    public DateTimeOffset? LastCheckAt { get; set; }

    public void Normalize()
    {
        RecordingMachine = (RecordingMachine ?? "").Trim();
        if (!double.IsFinite(LastRehearsalSeconds) || LastRehearsalSeconds < 0) LastRehearsalSeconds = 0;
    }
}

public static class ReviewFailoverRules
{
    public static string StateLabel(ReviewFailoverSettings? settings, ReviewFailoverState? state, string? machine = null)
    {
        settings ??= new ReviewFailoverSettings();
        settings.Normalize();
        var current = (machine ?? "").Trim();
        if (!settings.Enabled) return $"RECORDING · {settings.PrimaryMachine} · review failover off";
        var recording = state?.RecordingMachine is { Length: > 0 } active ? active : settings.PrimaryMachine;
        var role = current.Length == 0 ? ""
            : string.Equals(current, recording, StringComparison.OrdinalIgnoreCase) ? " · this machine records"
            : string.Equals(current, settings.BackupMachine, StringComparison.OrdinalIgnoreCase) ? " · standby mirror"
            : " · remote observer";
        return $"RECORDING · {recording}{role} · backup {settings.BackupMachine}"
            + (state?.LastRehearsalSeconds > 0 ? $" · last failover {state.LastRehearsalSeconds:0.0}s" : " · failover not timed yet");
    }

    public static bool IsRecorder(ReviewFailoverSettings? settings, ReviewFailoverState? state, string? machine)
    {
        settings ??= new ReviewFailoverSettings();
        var recording = state?.RecordingMachine is { Length: > 0 } active ? active : settings.PrimaryMachine;
        return string.Equals((machine ?? "").Trim(), recording, StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<string> Procedure { get; } =
    [
        "1 · Both review machines hold the same show, media and review library and the same failover token.",
        "2 · Marks and drawing strokes are written to the mark journal as they are made, not on release.",
        "3 · The primary review machine owns the recording and mirrors the journal to the backup.",
        "4 · If the primary stops, the backup takes the desk and adopts any mark still in progress.",
        "5 · The promoted machine keeps the same play and frame, and the desk says which machine is recording.",
        "6 · Time the rehearsal, write the seconds down and aim for a switch under 15 seconds."
    ];
}

// ── Multi-venue registry and permissions ────────────────────────────────────────────────────

public sealed class VenuePermissionSet
{
    public bool View { get; set; } = true;
    public bool Review { get; set; } = true;
    public bool Control { get; set; }
    public bool Publish { get; set; }

    public static IReadOnlyList<string> Names { get; } = ["View", "Review", "Control", "Publish"];

    public bool Has(string? permission) => (permission ?? "").Trim().ToLowerInvariant() switch
    {
        "view" or "read" => View,
        "review" => Review,
        "control" or "write" => Control,
        "publish" or "take" => Publish,
        _ => false
    };

    public List<string> Allowed => Names.Where(Has).ToList();

    [JsonIgnore] public string Label => Allowed.Count == 0 ? "no permissions" : string.Join(" · ", Allowed);

    public override string ToString() => Label;
}

/// <summary>Another venue in the house registry: its cameras and review desks, joined with the
/// local desk over the LAN using the same registry and permissions.</summary>
public sealed class RemoteVenue
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public string Token { get; set; } = "";
    public List<string> Cameras { get; set; } = [];
    public List<string> Desks { get; set; } = [];
    public VenuePermissionSet Permissions { get; set; } = new();
    public bool Enabled { get; set; } = true;
    public DateTimeOffset? LastSeenAt { get; set; }
    public string Notes { get; set; } = "";

    [JsonIgnore] public bool CanReview => Enabled && Permissions.Review;

    [JsonIgnore]
    public string Summary => $"{Name} · {(Url.Length == 0 ? "no address" : Url)} · {Cameras.Count} camera{(Cameras.Count == 1 ? "" : "s")} · {Desks.Count} desk{(Desks.Count == 1 ? "" : "s")} · {Permissions.Label}"
        + (Enabled ? "" : " · OFF");

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Id = Id.Trim();
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = "Remote venue";
        Url = (Url ?? "").Trim().TrimEnd('/');
        Token = (Token ?? "").Trim();
        Cameras = CleanList(Cameras, 128);
        Desks = CleanList(Desks, 64);
        Permissions ??= new VenuePermissionSet();
        Notes = (Notes ?? "").Trim();
    }

    static List<string> CleanList(List<string>? values, int cap) =>
        (values ?? []).Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(cap).ToList();
}

public sealed class MultiVenueRegistry
{
    public string LocalVenueId { get; set; } = "";
    public string LocalVenueName { get; set; } = "";
    public List<RemoteVenue> Venues { get; set; } = [];

    public void Normalize()
    {
        LocalVenueId = (LocalVenueId ?? "").Trim();
        LocalVenueName = (LocalVenueName ?? "").Trim();
        Venues ??= [];
        Venues = Venues.Where(venue => venue is not null).Take(128).ToList();
        foreach (var venue in Venues) venue.Normalize();
    }

    public RemoteVenue Register(RemoteVenue venue)
    {
        venue ??= new RemoteVenue();
        venue.Normalize();
        var existing = Venues.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, venue.Id, StringComparison.OrdinalIgnoreCase)
            || (candidate.Name.Length > 0 && string.Equals(candidate.Name, venue.Name, StringComparison.OrdinalIgnoreCase)));
        if (existing is not null)
        {
            existing.Name = venue.Name;
            existing.Url = venue.Url;
            existing.Token = venue.Token;
            existing.Cameras = venue.Cameras;
            existing.Desks = venue.Desks;
            existing.Permissions = venue.Permissions;
            existing.Enabled = venue.Enabled;
            existing.Notes = venue.Notes;
            existing.LastSeenAt = venue.LastSeenAt;
            existing.Normalize();
            return existing;
        }
        Venues.Add(venue);
        return venue;
    }

    public bool Remove(string? id) =>
        Venues.RemoveAll(venue => string.Equals(venue.Id, (id ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) > 0;

    public RemoteVenue? Find(string? idOrName)
    {
        var key = (idOrName ?? "").Trim();
        return Venues.FirstOrDefault(venue => string.Equals(venue.Id, key, StringComparison.OrdinalIgnoreCase)
            || string.Equals(venue.Name, key, StringComparison.OrdinalIgnoreCase));
    }

    public IReadOnlyList<RemoteVenue> EnabledVenues() => Venues.Where(venue => venue.Enabled).ToList();

    public IReadOnlyList<string> CamerasFor(string? venueId)
    {
        var venue = Find(venueId);
        if (venue is null) return [];
        var cameras = new List<string>(venue.Cameras);
        if (!venue.Enabled) return [];
        return cameras;
    }

    public IReadOnlyList<string> DesksFor(string? venueId) => Find(venueId)?.Desks ?? [];

    public bool CanAccess(string? venueId, string? permission)
    {
        var venue = Find(venueId);
        return venue is not null && venue.Enabled && venue.Permissions.Has(permission);
    }

    public bool CanDesk(string? venueId, string? deskName, string? permission)
    {
        var venue = Find(venueId);
        if (venue is null || !venue.Enabled) return false;
        var desk = (deskName ?? "").Trim();
        if (desk.Length == 0 || !venue.Desks.Any(candidate => string.Equals(candidate, desk, StringComparison.OrdinalIgnoreCase)))
            return false;
        return venue.Permissions.Has(permission);
    }

    public string Summary
    {
        get
        {
            var cameras = Venues.Where(venue => venue.Enabled).Sum(venue => venue.Cameras.Count);
            var desks = Venues.Where(venue => venue.Enabled).Sum(venue => venue.Desks.Count);
            return $"{Venues.Count} venue{(Venues.Count == 1 ? "" : "s")} · {EnabledVenues().Count} enabled · {cameras} cameras · {desks} desks"
                + (LocalVenueName.Length > 0 ? $" · local {LocalVenueName}" : "");
        }
    }
}

// ── Review audit and the house document ─────────────────────────────────────────────────────

/// <summary>Review-product actions join the same audit trail scoring already writes, under the
/// "review" category. One trail answers who marked, logged, drew, published or deleted what.</summary>
public static class ReviewAudit
{
    public const string Category = "review";

    public static AuditEntry Mark(AuditTrail trail, string detail = "") => Record(trail, "Marked", detail);
    public static AuditEntry Log(AuditTrail trail, string detail = "") => Record(trail, "Logged play", detail);
    public static AuditEntry Draw(AuditTrail trail, string detail = "") => Record(trail, "Drew", detail);
    public static AuditEntry Publish(AuditTrail trail, string detail = "") => Record(trail, "Published", detail);
    public static AuditEntry Delete(AuditTrail trail, string detail = "") => Record(trail, "Deleted", detail);
    public static AuditEntry Archive(AuditTrail trail, string detail = "") => Record(trail, "Archived", detail);
    public static AuditEntry Restore(AuditTrail trail, string detail = "") => Record(trail, "Restored", detail);
    public static AuditEntry Failover(AuditTrail trail, string detail = "") => Record(trail, "Review failover", detail);
    public static AuditEntry Record(AuditTrail trail, string action, string detail = "") =>
        trail.Record(action, detail, Category);
}

public enum CutupArchiveState { Draft, Published, Archived, Restored }

/// <summary>A published cutup's recipe and archived clip list, so it can be re-exported after the
/// source game has been archived or removed.</summary>
public sealed class ArchivedCutup
{
    public int Schema { get; set; } = HouseFiles.CurrentSchema;
    public string CutupId { get; set; } = Guid.NewGuid().ToString("N");
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public string Name { get; set; } = "";
    public string RecipeJson { get; set; } = "";
    public List<string> ArchivedClips { get; set; } = [];
    public string OutputPath { get; set; } = "";
    public CutupArchiveState State { get; set; } = CutupArchiveState.Published;
    public DateTimeOffset PublishedAt { get; set; } = DateTimeOffset.Now;

    [JsonIgnore] public bool CanReexport => RecipeJson.Length > 0 && ArchivedClips.Count > 0;

    [JsonIgnore] public string Summary => $"{Name} · {(CanReexport ? $"{ArchivedClips.Count} archived clip{(ArchivedClips.Count == 1 ? "" : "s")} · can re-export" : "recipe or clips missing")}";

    public void Normalize()
    {
        Schema = Math.Max(1, Schema);
        if (string.IsNullOrWhiteSpace(CutupId)) CutupId = Guid.NewGuid().ToString("N");
        CutupId = CutupId.Trim();
        GameId = (GameId ?? "").Trim();
        GameName = (GameName ?? "").Trim();
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = "Cutup";
        RecipeJson = RecipeJson ?? "";
        OutputPath = (OutputPath ?? "").Trim();
        ArchivedClips = (ArchivedClips ?? []).Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(512).ToList();
        if (!Enum.IsDefined(State)) State = CutupArchiveState.Draft;
        if (CutupId.Length == 0) CutupId = Guid.NewGuid().ToString("N");
    }
}

/// <summary>Stage 5 "House" settings kept inside operations.json so retention, archive, buffer,
/// capture clock, venues and review failover travel with the show's operations document.</summary>
public sealed class HouseState
{
    public int Schema { get; set; } = HouseFiles.CurrentSchema;
    public RetentionPolicy Retention { get; set; } = new();
    public ArchiveTier Archive { get; set; } = new();
    public CaptureBufferPolicy Buffer { get; set; } = new();
    public CaptureClockBook Clock { get; set; } = new();
    public MultiVenueRegistry Venues { get; set; } = new();
    public ReviewFailoverSettings ReviewFailover { get; set; } = new();
    public ReviewFailoverState ReviewRecording { get; set; } = new();
    public PreShowInput LastPreShowInput { get; set; } = new();
    public HouseCheckReport? LastPreShow { get; set; }
    public List<CameraHealth> Cameras { get; set; } = [];
    public List<ArchivedCutup> Cutups { get; set; } = [];
    public DateTimeOffset? LastStorageScanAt { get; set; }
    public DateTimeOffset? LastArchiveVerifyAt { get; set; }
    public bool LastArchiveVerified { get; set; }

    public void Normalize()
    {
        Schema = Math.Max(1, Schema);
        Retention ??= new RetentionPolicy();
        Retention.Normalize();
        Archive ??= new ArchiveTier();
        Archive.Normalize();
        Buffer ??= new CaptureBufferPolicy();
        Buffer.Normalize();
        Clock ??= new CaptureClockBook();
        Clock.Normalize();
        Venues ??= new MultiVenueRegistry();
        Venues.Normalize();
        ReviewFailover ??= new ReviewFailoverSettings();
        ReviewFailover.Normalize();
        ReviewRecording ??= new ReviewFailoverState();
        ReviewRecording.Normalize();
        LastPreShowInput ??= new PreShowInput();
        LastPreShowInput.Normalize();
        LastPreShow?.Normalize();
        Cameras ??= [];
        Cameras = Cameras.Where(camera => camera is not null).Take(128).ToList();
        foreach (var camera in Cameras) camera.Normalize();
        Cutups ??= [];
        Cutups = Cutups.Where(cutup => cutup is not null).Take(4096).ToList();
        foreach (var cutup in Cutups) cutup.Normalize();
    }
}
