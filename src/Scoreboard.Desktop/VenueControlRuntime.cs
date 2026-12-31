using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// The show side of venue control: one place that decides who owns the screens, fires a moment,
/// ramps a light cue, plays an audio scene and speaks to the devices. It is deliberately free of
/// WPF so the same runtime can be tested headless and driven by the window, a keybind, a macro,
/// the phone remote or the local integration API.
/// </summary>
public sealed class VenueControlRuntime : IDisposable
{
    public const string EmergencyLayoutName = "EMERGENCY";
    public const string OfflineLayoutName = "OFFLINE";

    readonly ScorebugCatalog _catalog;
    readonly GameEngine _engine;
    readonly MediaSession? _session;
    readonly VenueEngine _venue;
    readonly List<LightingRun> _lighting = [];
    readonly List<AudioFade> _audioFades = [];
    // Venue sound has its own output. A house cue is heard even while the programme transport is
    // busy with a video, and running a cue never changes the programme picture.
    readonly AudioRouter _venueAudio = new();
    string _venueAudioPath = "";
    readonly MtcDecoder _mtc = new();
    readonly Dictionary<string, int> _restoreScreens = new(StringComparer.OrdinalIgnoreCase);
    readonly System.Windows.Threading.Dispatcher _dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
    readonly DateTimeOffset _started = DateTimeOffset.Now;
    DateTimeOffset _lastDmx = DateTimeOffset.MinValue;
    DateTimeOffset _lastTick = DateTimeOffset.Now;
    DateTimeOffset _lastFrameAt = DateTimeOffset.MinValue;
    TimeSpan _lastIncoming;
    string _resumePlaylistId = "";
    string _learningDeviceId = "";
    int _lightingIndex = -1;
    bool _disposed;
    bool _emergencyActive;
    bool _emergencyEndedByTimer;

    public VenueControlRuntime(ScorebugCatalog catalog, GameEngine engine, MediaSession? session, VenueEngine venue,
        DeviceHub? hub = null)
    {
        _catalog = catalog;
        _engine = engine;
        _session = session;
        _venue = venue;
        Hub = hub ?? new DeviceHub();
        Current = this;
        ScoreboardTemplates.VenueTimecodeText = () => TimecodeAt();
        Timecode.SetFps(State.Timecode.Fps);
        _emergencyActive = State.Priority.Level == VenuePriority.Emergency;
        Hub.Status += message => Status?.Invoke(message);
        // Every transport arrives on its own thread. Nothing may touch the catalog, the venue
        // document or a window from there, so the work is handed to the show's dispatcher.
        Hub.Inbound += (device, description, value) => Post(() => OnInbound(device, description, value));
        Hub.MidiMessage += (status, data1, data2) => Post(() => OnMidi(status, data1, data2));
        Hub.SerialLine += (device, line) => Post(() => OnSerialLine(device, line));
        _venue.PublishGuard = GuardPublish;
        StartListening();
    }

    public DeviceHub Hub { get; }
    public VenueEngine Venue => _venue;
    public VenueState State => _venue.Store.State;

    /// <summary>Persists the venue document and picks up any new listening devices.</summary>
    public void Save() => _venue.Store.Save();
    public VenuePriorityState Priority => State.Priority;
    /// <summary>True from the moment an emergency fires until it is released, even if a hold timer
    /// has already expired. Release is an explicit operation and must never say "none active"
    /// while its card is still on a screen.</summary>
    public bool EmergencyActive => _emergencyActive || Priority.Level == VenuePriority.Emergency;
    public TimecodeClock Timecode { get; } = new();
    /// <summary>The live venue runtime, so camera, replay and layout timecodes follow the venue's
    /// own timecode source and zone.</summary>
    public static VenueControlRuntime? Current { get; private set; }
    public string TimecodeAt(DateTimeOffset? moment = null, double? fps = null, string? format = null) =>
        VenueTimecode.LabelAt(State.Timecode, Timecode, DateTimeOffset.Now, moment, fps, format);
    /// <summary>Venue timecode at <paramref name="moment"/> (null = now), for camera and replay
    /// timecode readouts. Uses the open venue runtime when there is one, otherwise the venue's
    /// default clock settings. A replay can pass the recorded clip's own fps so the frame field is
    /// the frame number at that rate (60 fps: 00..59; 240 fps: 000..239), and a shorter display format is kept.</summary>
    public static string TimecodeFor(DateTimeOffset? moment = null, double? fps = null, string? format = null)
    {
        var runtime = Current;
        if (runtime is not null) return runtime.TimecodeAt(moment, fps, format);
        return VenueTimecode.LabelAt(new TimecodeSettings(), null, DateTimeOffset.Now, moment, fps, format);
    }
    public string LastStatus { get; private set; } = "Venue control ready.";
    public VenueMoment? LastMoment { get; private set; }
    public DateTimeOffset? LastMomentAt { get; private set; }

    public event Action? Changed;
    public event Action<string>? Status;

    void Post(Action action)
    {
        if (_disposed) return;
        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.BeginInvoke(action);
    }

    T RunOnUi<T>(Func<T> action) => _dispatcher.CheckAccess() ? action() : _dispatcher.Invoke(action);

    void Say(string message)
    {
        LastStatus = message;
        Status?.Invoke(message);
    }

    public VenueDevice? FindDevice(string? id) => State.Devices.FirstOrDefault(device =>
        string.Equals(device.Id, id, StringComparison.OrdinalIgnoreCase));

    public LightingFixture? FindFixture(string? id) => State.Fixtures.FirstOrDefault(fixture =>
        string.Equals(fixture.Id, id, StringComparison.OrdinalIgnoreCase));

    public LightingCue? FindLightingCue(string? id) => State.LightingCues.FirstOrDefault(cue =>
        string.Equals(cue.Id, id, StringComparison.OrdinalIgnoreCase));

    public AudioSceneCue? FindAudioCue(string? id) => State.AudioCues.FirstOrDefault(cue =>
        string.Equals(cue.Id, id, StringComparison.OrdinalIgnoreCase));

    public VenueMoment? FindMoment(string? id) => State.Moments.FirstOrDefault(moment =>
        string.Equals(moment.Id, id, StringComparison.OrdinalIgnoreCase)
        || string.Equals(moment.Name, id, StringComparison.OrdinalIgnoreCase));

    public VenueZone? FindZone(string? id) => State.Zones.FirstOrDefault(zone =>
        string.Equals(zone.Id, id, StringComparison.OrdinalIgnoreCase)
        || string.Equals(zone.Name, id, StringComparison.OrdinalIgnoreCase));

    public WayfindingBoard? FindBoard(string? id) => State.Wayfinding.FirstOrDefault(board =>
        string.Equals(board.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>True when the screens belong to an emergency or an operator takeover right now.</summary>
    public bool ScreensHeld
    {
        get
        {
            var now = DateTimeOffset.Now;
            return Priority.Level is VenuePriority.Emergency or VenuePriority.Takeover && Priority.IsActive(now)
                || Priority.ExclusiveUntil is { } until && until > now;
        }
    }

    /// <summary>Asked by the unattended venue engine before it publishes a playlist item.</summary>
    bool GuardPublish(string displayId)
    {
        var now = DateTimeOffset.Now;
        if (Priority.Level == VenuePriority.Emergency && Priority.IsActive(now)) return false;
        if (Priority.Level == VenuePriority.Takeover && Priority.IsActive(now) && InTakeoverZone(displayId)) return false;
        if (Priority.ExclusiveUntil is { } until && until > now) return false;
        return true;
    }

    bool InTakeoverZone(string displayId)
    {
        if (string.IsNullOrWhiteSpace(Priority.ZoneId)) return true;
        var zone = FindZone(Priority.ZoneId);
        return zone is null || zone.DisplayIds.Count == 0 || zone.DisplayIds.Contains(displayId, StringComparer.OrdinalIgnoreCase);
    }

    public void StartListening()
    {
        Hub.EnsureListeners(State.Devices);
        if (State.Timecode.Enabled && State.Timecode.Source == TimecodeSource.Mtc
            && !Hub.TryOpenMidiInput(out var error) && error.Length > 0)
            Say(error);
    }

    public void Tick(DateTimeOffset now)
    {
        if (_disposed) return;
        var elapsed = Math.Clamp((now - _lastTick).TotalSeconds, 0, 2);
        _lastTick = now;
        ExpirePriority(now);
        TickLighting(now, elapsed);
        TickAudio(now, elapsed);
        TickTimecode(now);
        var dirty = false;
        foreach (var device in State.Devices)
        {
            var seen = new[] { device.LastSeenAt, device.LastSentAt }.Where(at => at is not null).Select(at => at!.Value)
                .DefaultIfEmpty(DateTimeOffset.MinValue).Max();
            var online = device.Enabled && (now - seen).TotalSeconds < 10;
            if (device.Online != online) { device.Online = online; dirty = true; }
        }
        if (dirty) Changed?.Invoke();
    }

    void ExpirePriority(DateTimeOffset now)
    {
        if (Priority.ExclusiveUntil is { } until && until <= now)
        {
            Priority.ExclusiveUntil = null;
            if (Priority.Level == VenuePriority.Cue) Priority.Clear();
            Say("The exclusive moment ended; cues can take the screens again.");
            _venue.Store.Save();
            Changed?.Invoke();
        }
        // IsActive() is also false for a priority whose ExpiresAt has just passed. Returning then
        // would leave the expired takeover/emergency level in place forever, so only the expiry
        // itself is tested here.
        if (Priority.Level == VenuePriority.Default || Priority.ExpiresAt is not { } expiresAt || expiresAt > now) return;
        var wasTakeover = Priority.Level == VenuePriority.Takeover;
        var wasEmergency = Priority.Level == VenuePriority.Emergency;
        Priority.Clear();
        if (wasEmergency)
        {
            _emergencyActive = false;
            _emergencyEndedByTimer = true;
            SetChannelsOffline(offline: false, text: "");
            RestoreScreens();
        }
        _venue.Store.Save();
        if (wasTakeover)
        {
            RestoreScreens();
            ResumeSchedule(now);
        }
        if (wasEmergency)
        {
            ResumeSchedule(now);
            Say("Emergency hold timer finished; the show is back on every screen.");
        }
        Changed?.Invoke();
    }

    // ── Device sends ─────────────────────────────────────────────────────────────────────────

    public bool SendDevice(string? id, double value, bool log = true)
    {
        var device = FindDevice(id);
        if (device is null) { Say("That device no longer exists."); return false; }
        var ok = Hub.Send(device, value, out var error);
        var now = DateTimeOffset.Now;
        device.LastSentAt = now;
        device.LastError = ok ? "" : error;
        device.LastMessage = ok ? $"sent {value:0.###}" : error;
        if (ok) device.Online = true;
        if (log)
        {
            Say(ok ? $"DEVICE · {device.Name} · {value:0.###}" : $"DEVICE FAILED · {device.Name} · {error}");
            _engine.RecordEvent("Device", ok ? $"{device.Name} · {device.ProtocolLabel} · {value:0.###}" : $"{device.Name} · {error}");
        }
        Changed?.Invoke();
        return ok;
    }

    public bool TestDevice(string? id) => SendDevice(id, 1);

    /// <summary>Puts one device into learn mode; the next matching inbound OSC or MIDI message patches it.</summary>
    public void BeginLearn(string? id)
    {
        var device = FindDevice(id);
        _learningDeviceId = device?.Id ?? "";
        if (device is null) { Say("Choose a device to learn first."); return; }
        if (device.Protocol == ControlProtocol.Midi) Hub.TryOpenMidiInput(out _);
        Say($"LEARN · {device.Name} · waiting for the next {device.ProtocolLabel} message");
        Changed?.Invoke();
    }

    public string LearningDeviceId => _learningDeviceId;

    void OnInbound(VenueDevice message, string description, double value)
    {
        var now = DateTimeOffset.Now;
        foreach (var device in State.Devices.Where(device => device.Listen && device.Protocol == message.Protocol))
        {
            device.LastSeenAt = now;
            device.LastMessage = description;
            device.Online = true;
        }
        if (_learningDeviceId.Length > 0 && FindDevice(_learningDeviceId) is { } learning
            && learning.Protocol == message.Protocol)
        {
            if (message.Protocol == ControlProtocol.Osc) learning.Path = message.Path;
            if (message.Protocol == ControlProtocol.ArtNet)
            {
                learning.Universe = message.Universe;
                learning.Channel = 1;
            }
            learning.LastMessage = description;
            learning.Online = true;
            learning.LastSeenAt = now;
            _learningDeviceId = "";
            _venue.Store.Save();
            Say($"LEARNED · {learning.Name} · {learning.AddressLabel}");
        }
        // An inbound OSC address can be a moment's trigger, exactly like a MIDI note.
        if (message.Protocol == ControlProtocol.Osc)
            FireHotkey($"osc:{message.Path}");
        Changed?.Invoke();
    }

    void OnMidi(int status, int data1, int data2)
    {
        var kind = status & 0xF0;
        if (status == 0xF1)
        {
            if (_mtc.Feed(status, data1, data2) is { } position) ApplyTimecode(position, _mtc.Source);
            return;
        }
        var now = DateTimeOffset.Now;
        foreach (var device in State.Devices.Where(device => device.Listen && device.Protocol == ControlProtocol.Midi))
        {
            device.LastSeenAt = now;
            device.LastMessage = kind == 0x90 ? $"note {data1} · {data2}" : kind == 0xB0 ? $"CC {data1} · {data2}" : $"MIDI {status:X2}";
            device.Online = true;
        }
        if (_learningDeviceId.Length > 0 && FindDevice(_learningDeviceId) is { } learning
            && learning.Protocol == ControlProtocol.Midi)
        {
            if (kind == 0x90) { learning.Note = Math.Clamp(data1, 0, 127); learning.Profile = "note"; }
            else if (kind == 0xB0) { learning.Controller = Math.Clamp(data1, 0, 127); learning.Profile = "cc"; }
            learning.LastSeenAt = now;
            _learningDeviceId = "";
            _venue.Store.Save();
            Say($"LEARNED · {learning.Name} · {(kind == 0x90 ? $"note {data1}" : $"CC {data1}")}");
            Changed?.Invoke();
        }
        if (kind == 0x90 && data2 > 0) FireHotkey($"midi:{data1}");
    }

    void OnSerialLine(VenueDevice device, string line)
    {
        device.LastSeenAt = DateTimeOffset.Now;
        device.LastMessage = line.Length > 80 ? line[..80] : line;
        device.Online = true;
        if (State.Timecode.Enabled && State.Timecode.Source == TimecodeSource.Ltc
            && LtcText.Parse(line, State.Timecode.Fps) is { } position)
            ApplyTimecode(position, "LTC");
        Changed?.Invoke();
    }

    void FireHotkey(string hotkey)
    {
        var moment = State.Moments.FirstOrDefault(candidate => candidate.Enabled
            && string.Equals(candidate.Hotkey, hotkey, StringComparison.OrdinalIgnoreCase));
        if (moment is not null) FireMoment(moment.Id);
    }

    // ── Moments, lighting, audio ─────────────────────────────────────────────────────────────

    public bool FireMoment(string? id)
    {
        var moment = FindMoment(id);
        if (moment is null || !moment.Enabled) { Say("That moment is not available."); return false; }
        var now = DateTimeOffset.Now;
        if (Priority.Level == VenuePriority.Emergency && Priority.IsActive(now))
        {
            Say("EMERGENCY holds every screen; release it before running a moment.");
            return false;
        }
        if (Priority.ExclusiveUntil is { } until && until > now && !moment.Exclusive)
        {
            Say($"The exclusive moment {Priority.Label} holds the screens for {(until - now).TotalSeconds:0}s.");
            return false;
        }
        PublishMomentGraphic(moment);
        if (moment.LightingCueId.Length > 0) StartLighting(moment.LightingCueId);
        if (moment.AudioCueId.Length > 0) RunAudioCue(moment.AudioCueId);
        foreach (var deviceId in moment.DeviceIds) SendDevice(deviceId, moment.DeviceValue, log: false);
        if (moment.Exclusive)
        {
            Priority.Level = VenuePriority.Cue;
            Priority.Source = "moment";
            Priority.Label = moment.Name;
            Priority.Since = now;
            Priority.ZoneId = "";
            Priority.ExclusiveUntil = now.AddSeconds(moment.HoldSeconds > 0 ? moment.HoldSeconds : 30);
            Priority.ExpiresAt = Priority.ExclusiveUntil;
        }
        LastMoment = moment;
        LastMomentAt = now;
        _venue.Store.Save();
        var result = $"MOMENT · {moment.Name} · {moment.Summary}";
        _engine.RecordEvent("Moment", result);
        Say(result);
        Changed?.Invoke();
        return true;
    }

    void PublishMomentGraphic(VenueMoment moment)
    {
        var displays = moment.DisplayIds.Count == 0
            ? _catalog.Displays.ToArray()
            : moment.DisplayIds.Select(id => _catalog.FindDisplay(id)).Where(display => display is not null).Cast<ScorebugDisplay>().ToArray();
        foreach (var display in displays)
        {
            var layout = string.IsNullOrWhiteSpace(moment.LayoutId)
                ? display.Layouts.ElementAtOrDefault(Math.Clamp(display.PublishedIndex, 0, Math.Max(0, display.Layouts.Count - 1)))
                : _catalog.FindLayout(display.Id, moment.LayoutId);
            if (layout is null) continue;
            var index = display.Layouts.IndexOf(layout);
            if (index >= 0) _catalog.PublishLayout(display.Id, index);
            if (moment.StateId.Length > 0) _catalog.ApplyLayoutState(layout.Id, moment.StateId);
        }
    }

    // A manual level set from the lighting panel. It lives in the same run list as a cue so the
    // DMX tick sends it with everything else, but it has no fade or hold and never expires.
    const string LiveCuePrefix = "live:";
    static string LiveCueId(string fixtureId) => LiveCuePrefix + fixtureId;

    public bool IsFixtureLive(string? fixtureId) => _lighting.Any(run =>
        string.Equals(run.Cue.Id, LiveCueId(fixtureId ?? ""), StringComparison.OrdinalIgnoreCase));

    /// <summary>Sets one fixture directly from the lighting panel, without building a cue. The
    /// values persist until it is set again, blacked out or a light cue targets the fixture.</summary>
    public bool SetFixtureLive(string? fixtureId, double intensity, int red, int green, int blue, int white,
        int pan, int tilt, double strobe)
    {
        var fixture = FindFixture(fixtureId);
        if (fixture is null) { Say("LIGHT · choose a fixture first."); return false; }
        var cue = new LightingCue
        {
            Id = LiveCueId(fixture.Id), Name = $"Live · {fixture.Name}", FixtureIds = [fixture.Id],
            FixtureId = fixture.Id, Enabled = true, FadeSeconds = 0, HoldSeconds = 0, ChaseSeconds = 0,
            Intensity = Math.Clamp(double.IsFinite(intensity) ? intensity : 1, 0, 1),
            Red = Math.Clamp(red, 0, 255), Green = Math.Clamp(green, 0, 255), Blue = Math.Clamp(blue, 0, 255),
            White = Math.Clamp(white, 0, 255), Pan = Math.Clamp(pan, 0, 255), Tilt = Math.Clamp(tilt, 0, 255),
            StrobeHz = Math.Clamp(double.IsFinite(strobe) ? strobe : 0, 0, 30)
        };
        cue.Normalize();
        _lighting.RemoveAll(run => string.Equals(run.Cue.Id, cue.Id, StringComparison.OrdinalIgnoreCase));
        _lighting.Add(new LightingRun(cue, fixture, DateTimeOffset.Now));
        Tick(DateTimeOffset.Now);
        Say($"LIGHT · {fixture.Name} · {cue.Summary}");
        Changed?.Invoke();
        return true;
    }

    /// <summary>Takes one fixture back to black without touching the other fixtures.</summary>
    public void ClearFixtureLive(string? fixtureId) =>
        SetFixtureLive(fixtureId, 0, 0, 0, 0, 0, 0, 0, 0);

    /// <summary>Blackout every patched fixture. A light cue can still bring them back afterwards.</summary>
    public void BlackoutFixtures()
    {
        foreach (var fixture in State.Fixtures.Where(fixture => fixture.Enabled))
            SetFixtureLive(fixture.Id, 0, 0, 0, 0, 0, 0, 0, 0);
        Say($"LIGHT · blackout · {State.Fixtures.Count(fixture => fixture.Enabled)} fixture{(State.Fixtures.Count(fixture => fixture.Enabled) == 1 ? "" : "s")}");
    }

    public void ExportVenue(string path)
    {
        try
        {
            _venue.Store.ExportTo(path);
            Say($"VENUE EXPORTED · {Path.GetFileName(path)}");
        }
        catch (Exception ex) { Say($"VENUE EXPORT FAILED · {ex.Message}"); }
    }

    public bool ImportVenue(string path)
    {
        try
        {
            if (!_venue.Store.ImportFrom(path)) { Say("VENUE IMPORT · that file is not a venue settings file."); return false; }
            Hub.EnsureListeners(State.Devices);
            Say($"VENUE IMPORTED · {Path.GetFileName(path)}");
            Changed?.Invoke();
            return true;
        }
        catch (Exception ex) { Say($"VENUE IMPORT FAILED · {ex.Message}"); return false; }
    }

    public bool StartLighting(string? cueId)
    {
        var cue = FindLightingCue(cueId);
        if (cue is null || !cue.Enabled) return false;
        var fixtures = cue.FixtureIds.Count == 0
            ? State.Fixtures.Where(fixture => fixture.Enabled).ToArray()
            : State.Fixtures.Where(fixture => fixture.Enabled && cue.Targets(fixture)).ToArray();
        if (fixtures.Length == 0)
        {
            Say($"LIGHT · {cue.Name} · no fixture is patched to it yet");
            return false;
        }
        _lighting.RemoveAll(run => string.Equals(run.Cue.Id, cue.Id, StringComparison.OrdinalIgnoreCase));
        // A cue owns the fixtures it targets, so a manual level on one of them steps aside.
        _lighting.RemoveAll(run => run.Cue.Id.StartsWith(LiveCuePrefix, StringComparison.OrdinalIgnoreCase)
            && fixtures.Contains(run.Fixture));
        foreach (var fixture in fixtures) _lighting.Add(new LightingRun(cue, fixture, DateTimeOffset.Now));
        _engine.RecordEvent("Lighting", $"{cue.Name} · {cue.Summary}");
        Say($"LIGHT · {cue.Name} · {cue.Summary}");
        Tick(DateTimeOffset.Now);
        return true;
    }

    public void StopLighting(string? cueId)
    {
        _lighting.RemoveAll(run => string.Equals(run.Cue.Id, cueId, StringComparison.OrdinalIgnoreCase));
        Changed?.Invoke();
    }

    /// <summary>The level of a cue right now, for the window's preview strip.</summary>
    public double LightingLevel(string? cueId)
    {
        var run = _lighting.FirstOrDefault(candidate => string.Equals(candidate.Cue.Id, cueId, StringComparison.OrdinalIgnoreCase));
        return run is null ? 0 : LightingMath.LevelAt(run.Cue, (DateTimeOffset.Now - run.Started).TotalSeconds);
    }

    public bool IsLighting(string? cueId) => _lighting.Any(run =>
        string.Equals(run.Cue.Id, cueId, StringComparison.OrdinalIgnoreCase));

    /// <summary>GO on the light stack: the next enabled cue in list order, wrapping at the end.</summary>
    public bool GoNextLighting()
    {
        var cues = State.LightingCues.Where(cue => cue.Enabled).ToArray();
        if (cues.Length == 0) { Say("The light stack is empty."); return false; }
        _lightingIndex = (_lightingIndex + 1) % cues.Length;
        return StartLighting(cues[_lightingIndex].Id);
    }

    public string? NextLightingLabel
    {
        get
        {
            var cues = State.LightingCues.Where(cue => cue.Enabled).ToArray();
            if (cues.Length == 0) return null;
            return cues[(_lightingIndex + 1) % cues.Length].Name;
        }
    }

    void TickLighting(DateTimeOffset now, double elapsed)
    {
        if (_lighting.Count > 0) _lighting.RemoveAll(run =>
            !run.Cue.IsChase && run.Cue.HoldSeconds > 0
            && (now - run.Started).TotalSeconds >= run.Cue.FadeSeconds + run.Cue.HoldSeconds + 0.5);
        if (_lighting.Count == 0) return;
        var universes = new Dictionary<int, byte[]>();
        foreach (var run in _lighting)
        {
            if (!universes.TryGetValue(run.Fixture.Universe, out var slots))
            {
                slots = new byte[512];
                universes[run.Fixture.Universe] = slots;
            }
            var values = LightingMath.Channels(run.Cue, run.Fixture, (now - run.Started).TotalSeconds);
            DmxUniverse.Write(slots, run.Fixture, values);
        }
        // DMX is sent at 10 Hz: fast enough for a fade, gentle enough for a Wi-Fi node.
        if ((now - _lastDmx).TotalMilliseconds >= 100)
        {
            _lastDmx = now;
            foreach (var node in State.Devices.Where(device => device.Enabled
                && device.Protocol is ControlProtocol.ArtNet or ControlProtocol.Sacn or ControlProtocol.DmxUsb))
            {
                if (!universes.TryGetValue(node.Universe, out var slots)) slots = new byte[512];
                var ok = Hub.SendDmx(node, slots, out var error);
                node.LastSentAt = now;
                node.LastError = ok ? "" : error;
                node.Online = ok;
            }
        }
        Changed?.Invoke();
    }

    /// <summary>Writes one DMX slot straight to every output on a universe. This is the patch/test
    /// control for aiming a real fixture without building a cue first.</summary>
    public bool SendTestDmx(int universe, int channel, int value)
    {
        var slots = new byte[512];
        slots[Math.Clamp(channel, 1, 512) - 1] = (byte)Math.Clamp(value, 0, 255);
        var outputs = State.Devices.Where(device => device.Enabled && device.Universe == universe
            && device.Protocol is ControlProtocol.ArtNet or ControlProtocol.Sacn or ControlProtocol.DmxUsb).ToArray();
        if (outputs.Length == 0) { Say($"DMX · no Art-Net, sACN or USB output is patched to universe {universe}."); return false; }
        var failures = new List<string>();
        foreach (var output in outputs)
        {
            var ok = Hub.SendDmx(output, slots, out var error);
            output.LastSentAt = DateTimeOffset.Now;
            output.LastError = ok ? "" : error;
            output.Online = ok;
            if (!ok) failures.Add($"{output.Name}: {error}");
        }
        Say(failures.Count == 0
            ? $"DMX · U{universe} ch {channel} = {Math.Clamp(value, 0, 255)} · {outputs.Length} output{(outputs.Length == 1 ? "" : "s")}"
            : $"DMX failed · {string.Join("; ", failures.Take(2))}");
        Changed?.Invoke();
        return failures.Count == 0;
    }

    /// <summary>ArtPoll broadcast followed by a short listen. Replies become real Art-Net outputs,
    /// deduplicated by address and universe, so a node is patched without typing its IP.</summary>
    public async Task<int> DiscoverArtNetAsync()
    {
        var found = new List<DeviceHub.ArtNetNode>();
        void Found(DeviceHub.ArtNetNode node)
        {
            lock (found)
                if (!found.Any(existing => existing.Address == node.Address && existing.Universe == node.Universe))
                    found.Add(node);
        }
        Hub.ArtNetNodeFound += Found;
        try
        {
            if (!Hub.DiscoverArtNet(out var message)) { Say(message); return 0; }
            await Task.Delay(1200).ConfigureAwait(false);
        }
        finally { Hub.ArtNetNodeFound -= Found; }
        return RunOnUi(() =>
        {
            var added = 0;
            lock (found)
            {
                foreach (var node in found)
                {
                    if (State.Devices.Any(device => device.Protocol == ControlProtocol.ArtNet
                        && string.Equals(device.Address, node.Address, StringComparison.OrdinalIgnoreCase)
                        && device.Universe == node.Universe)) continue;
                    var device = new VenueDevice
                    {
                        Name = node.Name, Protocol = ControlProtocol.ArtNet, Address = node.Address,
                        Port = 6454, Universe = node.Universe, Enabled = true
                    };
                    if (device.Name.Length == 0) device.Name = $"Art-Net {node.Address}";
                    device.Normalize();
                    State.Devices.Add(device);
                    added++;
                }
            }
            if (added > 0) _venue.Store.Save();
            Say(added > 0 ? $"ART-NET · found {added} node{(added == 1 ? "" : "s")} and patched it"
                : "ART-NET · no new nodes answered. Check the network and the node's universe.");
            Changed?.Invoke();
            return added;
        });
    }

    public bool RunAudioCue(string? cueId)
    {
        var cue = FindAudioCue(cueId);
        if (cue is null || !cue.Enabled || _session is null)
        {
            Say("AUDIO · that cue is not available.");
            return false;
        }
        // A cue that names a speaker bus controls the house level instead of a clip: Duck lowers
        // that bus, Stop mutes it and Play/Restore brings it back at the cue's level.
        if (cue.MediaPath.Length == 0 && cue.SpeakerTag.Length > 0)
        {
            var bus = _session.Library.FirstOrDefault(entry => entry.IsSpeaker
                && (entry.Label.Contains(cue.SpeakerTag, StringComparison.OrdinalIgnoreCase)
                    || entry.Tag.Contains(cue.SpeakerTag, StringComparison.OrdinalIgnoreCase)));
            if (bus is null) { Say($"AUDIO · no speaker bus matches {cue.SpeakerTag}."); return false; }
            if (cue.Action == AudioSceneAction.Stop) _session.SetSpeakerMuted(bus, true);
            else
            {
                _session.SetSpeakerMuted(bus, false);
                _session.SetClipVolume(bus, cue.Action == AudioSceneAction.Duck ? cue.Level * 0.35 : cue.Level);
            }
            _engine.RecordEvent("Audio", $"{cue.Name} · bus {bus.Label} · {cue.Action}");
            Say($"AUDIO · {bus.Label} · {cue.Action}");
            Changed?.Invoke();
            return true;
        }
        // The file itself is enough. A cue used to need its file inside the media library, and a
        // cue that was never imported reported "not in the library" and stayed silent.
        var path = cue.MediaPath;
        if (!File.Exists(path))
        {
            var resolved = ResolveMedia(path);
            if (resolved is null)
            {
                Say($"AUDIO · {cue.Name} · no sound file at {path}.");
                return false;
            }
            path = resolved.Path;
        }
        var entry = _session?.Library.FirstOrDefault(item =>
            string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
        var device = SpeakerDeviceFor(cue.SpeakerTag);
        switch (cue.Action)
        {
            case AudioSceneAction.Play:
                _venueAudio.Play(path, device, cue.Level);
                _venueAudioPath = path;
                if (_venueAudio.LastError is { } error)
                {
                    Say($"AUDIO · {cue.Name} · {error}");
                    return false;
                }
                break;
            case AudioSceneAction.Stop:
                if (string.Equals(_venueAudioPath, path, StringComparison.OrdinalIgnoreCase)) _venueAudio.Stop();
                if (entry is not null
                    && string.Equals(_session?.Current?.Path, entry.Path, StringComparison.OrdinalIgnoreCase)) _session.Stop();
                break;
            case AudioSceneAction.Fade:
                EnsureVenueAudio(path, device, cue.Level);
                if (entry is not null) _audioFades.Add(new AudioFade(entry, cue.Level, cue.FadeSeconds));
                _venueAudio.SetVolume(cue.Level);
                break;
            case AudioSceneAction.Duck:
                EnsureVenueAudio(path, device, cue.Level);
                if (entry is not null) _audioFades.Add(new AudioFade(entry, cue.Level, cue.FadeSeconds <= 0 ? 0.5 : cue.FadeSeconds));
                _venueAudio.SetVolume(cue.Level * 0.35);
                break;
            default:
                EnsureVenueAudio(path, device, 1);
                _venueAudio.SetVolume(1);
                break;
        }
        _engine.RecordEvent("Audio", $"{cue.Name} · {cue.Summary}");
        Say($"AUDIO · {cue.Name} · {cue.Action}");
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Stops one audio cue, whatever started it: the venue output stream, a clip on the programme
    /// transport, a rounded speaker bus, or a fade still running. Safe to call twice, and safe when
    /// the cue is not playing.
    /// </summary>
    public bool StopAudioCue(string? cueId) => StopAudio(cueId, quiet: false);

    /// <summary>Stops every audio cue at once, for the Stop all button.</summary>
    public bool StopAllAudio()
    {
        var stopped = false;
        foreach (var cue in State.AudioCues.ToArray()) stopped |= StopAudio(cue.Id, quiet: true);
        // Sound left behind by a cue that has been edited or removed still goes quiet.
        if (_venueAudio.IsPlaying) { _venueAudio.Stop(); _venueAudioPath = ""; stopped = true; }
        if (_audioFades.Count > 0) { _audioFades.Clear(); stopped = true; }
        Say(stopped ? "AUDIO · all cues stopped" : "AUDIO · nothing was playing");
        if (stopped) _engine.RecordEvent("Audio", "All cues stopped");
        Changed?.Invoke();
        return stopped;
    }

    bool StopAudio(string? cueId, bool quiet)
    {
        var cue = FindAudioCue(cueId);
        if (cue is null)
        {
            if (!quiet) Say("AUDIO · no cue to stop.");
            return false;
        }
        var did = false;
        var path = cue.MediaPath?.Trim() ?? "";
        // The venue output stream this cue started.
        if (_venueAudio.IsPlaying && (path.Length == 0 || string.Equals(_venueAudioPath, path, StringComparison.OrdinalIgnoreCase)))
        {
            _venueAudio.Stop();
            _venueAudioPath = "";
            did = true;
        }
        // A fade or duck for this cue must not keep turning the level after the stop.
        if (path.Length > 0) did |= _audioFades.RemoveAll(fade =>
            string.Equals(fade.Entry.Path, path, StringComparison.OrdinalIgnoreCase)) > 0;
        // A speaker bus cue is stopped by muting the bus it names.
        if (path.Length == 0 && cue.SpeakerTag.Length > 0 && _session is not null)
        {
            var bus = _session.Library.FirstOrDefault(entry => entry.IsSpeaker
                && (entry.Label.Contains(cue.SpeakerTag, StringComparison.OrdinalIgnoreCase)
                    || entry.Tag.Contains(cue.SpeakerTag, StringComparison.OrdinalIgnoreCase)));
            if (bus is not null) { _session.SetSpeakerMuted(bus, true); did = true; }
        }
        // A library clip that reached the programme transport goes off air with the stop.
        if (path.Length > 0 && _session is not null
            && string.Equals(_session.Current?.Path, path, StringComparison.OrdinalIgnoreCase))
        {
            _session.Stop(keepStatus: true);
            did = true;
        }
        if (!quiet)
            Say(did ? $"AUDIO · {cue.Name} stopped" : $"AUDIO · {cue.Name} was not playing");
        if (did) _engine.RecordEvent("Audio", $"{cue.Name} · stopped");
        Changed?.Invoke();
        return did;
    }

    /// <summary>
    /// The speaker a cue names: a library speaker bus with that tag or label gives its device, else
    /// a device with that name or id is used, else the default output (null).
    /// </summary>
    string? SpeakerDeviceFor(string? tag)
    {
        var clean = (tag ?? "").Trim();
        if (clean.Length == 0) return null;
        var bus = _session?.Library.FirstOrDefault(entry => entry.IsSpeaker
            && (entry.Label.Contains(clean, StringComparison.OrdinalIgnoreCase)
                || entry.Tag.Contains(clean, StringComparison.OrdinalIgnoreCase)));
        if (!string.IsNullOrWhiteSpace(bus?.AudioDevice)) return bus.AudioDevice;
        var match = AudioRouter.Devices().FirstOrDefault(device =>
            string.Equals(device.Id, clean, StringComparison.OrdinalIgnoreCase)
            || string.Equals(device.Name, clean, StringComparison.OrdinalIgnoreCase));
        return match?.Id;
    }

    void EnsureVenueAudio(string path, string? device, double level)
    {
        if (_venueAudio.IsPlaying && string.Equals(_venueAudioPath, path, StringComparison.OrdinalIgnoreCase)) return;
        _venueAudio.Play(path, device, level);
        _venueAudioPath = path;
    }

    MediaEntry? ResolveMedia(string? path)
    {
        var clean = (path ?? "").Trim();
        if (clean.Length == 0 || _session is null) return null;
        var entry = _session.Library.FirstOrDefault(item =>
            string.Equals(item.Path, clean, StringComparison.OrdinalIgnoreCase));
        if (entry is null && File.Exists(clean))
        {
            _session.Import([clean], MediaLibrary.DefaultTag);
            entry = _session.Library.FirstOrDefault(item =>
                string.Equals(item.Path, clean, StringComparison.OrdinalIgnoreCase));
        }
        return entry;
    }

    void TickAudio(DateTimeOffset now, double elapsed)
    {
        if (_audioFades.Count == 0 || _session is null) return;
        foreach (var fade in _audioFades.ToArray())
        {
            fade.Elapsed += elapsed;
            var progress = fade.Seconds <= 0 ? 1 : Math.Clamp(fade.Elapsed / fade.Seconds, 0, 1);
            var level = fade.From + (fade.To - fade.From) * progress;
            if (Math.Abs(level - fade.LastApplied) >= 0.02 || progress >= 1)
            {
                _session.SetClipVolume(fade.Entry, level);
                // A cue played by the venue output follows the same ramp on its own stream.
                if (string.Equals(fade.Entry.Path, _venueAudioPath, StringComparison.OrdinalIgnoreCase))
                    _venueAudio.SetVolume(level);
                fade.LastApplied = level;
            }
            if (progress >= 1) _audioFades.Remove(fade);
        }
        Changed?.Invoke();
    }

    // ── Takeover, emergency, wayfinding ─────────────────────────────────────────────────────

    public bool Takeover(string? zoneId, string? layoutId, string? label = null)
    {
        var now = DateTimeOffset.Now;
        if (!VenueArbiter.Allows(Priority, VenuePriority.Takeover, now, out var reason))
        {
            Say(reason);
            return false;
        }
        _resumePlaylistId = _venue.ActivePlaylist?.Id ?? _resumePlaylistId;
        CaptureScreens();
        var zone = FindZone(zoneId);
        Priority.Level = VenuePriority.Takeover;
        Priority.Source = "operator";
        Priority.Label = string.IsNullOrWhiteSpace(label) ? zone?.Name ?? "Operator takeover" : label.Trim();
        Priority.ZoneId = zone?.Id ?? "";
        Priority.Since = now;
        Priority.ExpiresAt = null;
        var displays = zone is { DisplayIds.Count: > 0 }
            ? zone.DisplayIds.Select(id => _catalog.FindDisplay(id)).Where(display => display is not null).Cast<ScorebugDisplay>().ToArray()
            : _catalog.Displays.ToArray();
        if (!string.IsNullOrWhiteSpace(layoutId))
        {
            foreach (var display in displays)
            {
                var layout = _catalog.FindLayout(display.Id, layoutId);
                var index = layout is null ? -1 : display.Layouts.IndexOf(layout);
                if (index >= 0) _catalog.PublishLayout(display.Id, index);
            }
        }
        _venue.Store.Save();
        Say($"TAKEOVER · {Priority.Label} · {displays.Length} screen{(displays.Length == 1 ? "" : "s")} held");
        _engine.RecordEvent("Takeover", Priority.Label);
        Changed?.Invoke();
        return true;
    }

    public bool ReleaseTakeover()
    {
        if (Priority.Level == VenuePriority.Emergency && Priority.IsActive(DateTimeOffset.Now))
        {
            Say("Release the emergency first; a takeover cannot dismiss it.");
            return false;
        }
        if (Priority.Level != VenuePriority.Takeover)
        {
            Say("No operator takeover is active.");
            return false;
        }
        Priority.Clear();
        Priority.ExclusiveUntil = null;
        _venue.Store.Save();
        RestoreScreens();
        ResumeSchedule(DateTimeOffset.Now);
        Say("TAKEOVER released · the schedule owns the screens again");
        _engine.RecordEvent("Takeover", "released");
        Changed?.Invoke();
        return true;
    }

    void ResumeSchedule(DateTimeOffset now)
    {
        var playlist = FindResumePlaylist();
        if (playlist is null) { Say("No playlist is enabled to resume; the operator keeps the screens."); return; }
        _venue.BeginPlaylist(playlist.Id, now, "takeover released");
    }

    VenuePlaylist? FindResumePlaylist() =>
        _venue.FindPlaylist(_resumePlaylistId)
        ?? State.Playlists.FirstOrDefault(playlist => playlist.Enabled && playlist.Items.Count > 0);

    public bool FireEmergency(bool fromRemote = false)
    {
        var preset = State.Emergency;
        if (!preset.Enabled) { Say("The emergency preset is switched off."); return false; }
        var now = DateTimeOffset.Now;
        _resumePlaylistId = _venue.ActivePlaylist?.Id ?? _resumePlaylistId;
        CaptureScreens();
        SetChannelsOffline(preset.ChannelsOffline, preset.OfflineText);
        PublishEmergency(preset);
        _emergencyActive = true;
        _emergencyEndedByTimer = false;
        Priority.Level = VenuePriority.Emergency;
        Priority.Source = fromRemote ? "phone remote" : "console";
        Priority.Label = preset.Name;
        Priority.Since = now;
        Priority.ExpiresAt = preset.HoldSeconds > 0 ? now.AddSeconds(preset.HoldSeconds) : null;
        Priority.ZoneId = "";
        Priority.ExclusiveUntil = null;
        preset.LastFiredAt = now;
        _venue.Store.Save();
        var result = $"EMERGENCY · {preset.Name} · every screen{(fromRemote ? " · from the phone" : "")}";
        _engine.RecordEvent("Emergency", result);
        Say(result);
        Changed?.Invoke();
        return true;
    }

    void PublishEmergency(EmergencyPreset preset)
    {
        // The preset owns a screen of its own for authoring and previewing the card, but it is
        // still published to every display — including screens whose layouts never had it.
        if (preset.OwnDisplay)
        {
            var own = _catalog.EnsurePurposeDisplay(DisplayKind.Emergency, "EMERGENCY", preset.OwnDisplayId);
            if (!string.Equals(preset.OwnDisplayId, own.Id, StringComparison.OrdinalIgnoreCase))
            {
                preset.OwnDisplayId = own.Id;
                _venue.Store.Save();
            }
        }
        foreach (var display in _catalog.Displays.ToArray())
        {
            var layout = string.IsNullOrWhiteSpace(preset.LayoutId) ? null : _catalog.FindLayout(display.Id, preset.LayoutId);
            layout ??= BuildEmergencyLayout(display, preset.Message);
            var index = layout is null ? -1 : display.Layouts.IndexOf(layout);
            if (index >= 0) _catalog.PublishLayout(display.Id, index);
        }
    }

    /// <summary>
    /// Builds the full-frame emergency card inside the show's own document, once per display. It is
    /// a real layout, so it renders through every output (window, fill+key, stream, node) with no
    /// separate emergency renderer and no chance of a black screen.
    /// </summary>
    ScorebugLayout? BuildEmergencyLayout(ScorebugDisplay display, string message)
    {
        var layout = display.Layouts.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, EmergencyLayoutName, StringComparison.OrdinalIgnoreCase));
        if (layout is null)
        {
            layout = new ScorebugLayout
            {
                Name = EmergencyLayoutName,
                Background = "#FF7A0B12",
                Transition = LayoutTransition.Cut,
                TransitionSeconds = 0
            };
            layout.Elements.Add(new ScorebugElement
            {
                Name = "Emergency message",
                Kind = ScorebugElementKind.Text,
                Content = message,
                X = 40, Y = 210, Width = 1200, Height = 300,
                FontSize = 64,
                Foreground = "#FFFFFFFF",
                Background = "#00000000",
                TextAlign = ScorebugTextAlign.Center
            });
            layout.Elements.Add(new ScorebugElement
            {
                Name = "Emergency bar",
                Kind = ScorebugElementKind.Text,
                Content = "EMERGENCY",
                X = 40, Y = 80, Width = 1200, Height = 90,
                FontSize = 40,
                Foreground = "#FFFFFFFF",
                Background = "#CC000000",
                TextAlign = ScorebugTextAlign.Center
            });
            display.Layouts.Add(layout);
        }
        var messageElement = layout.Elements.FirstOrDefault(element => element.Name == "Emergency message");
        if (messageElement is not null && message.Length > 0 && messageElement.Content != message)
        {
            messageElement.Content = message;
        }
        return layout;
    }

    public bool ReleaseEmergency()
    {
        if (!EmergencyActive)
        {
            if (_emergencyEndedByTimer)
            {
                _emergencyEndedByTimer = false;
                Say("That emergency already ended on its hold timer; every screen and channel is back with the show.");
                Changed?.Invoke();
                return true;
            }
            Say("No emergency is active. If it had a hold timer, it may already have released itself.");
            return false;
        }
        Priority.Clear();
        _emergencyActive = false;
        _emergencyEndedByTimer = false;
        SetChannelsOffline(offline: false, text: "");
        _venue.Store.Save();
        RestoreScreens();
        ResumeSchedule(DateTimeOffset.Now);
        Say("EMERGENCY released · every screen and channel is back with the show");
        _engine.RecordEvent("Emergency", "released");
        Changed?.Invoke();
        return true;
    }

    /// <summary>An emergency can pull every venue channel off air and give its feed an offline
    /// card while the display itself still shows the emergency message. Releasing puts the
    /// channel back on its display's own published layout.</summary>
    void SetChannelsOffline(bool offline, string text)
    {
        var changed = false;
        foreach (var channel in State.Channels)
        {
            if (!offline)
            {
                if (channel.Offline) { channel.Offline = false; changed = true; }
                channel.OfflineLayoutId = "";
                continue;
            }
            var display = _catalog.FindDisplay(channel.DisplayId) ?? _catalog.Displays.FirstOrDefault();
            if (display is null) continue;
            var layout = BuildOfflineLayout(display, text);
            if (layout is null) continue;
            channel.Offline = true;
            channel.OfflineLayoutId = layout.Id;
            changed = true;
        }
        if (changed)
        {
            _catalog.Save();
            _venue.Store.Save();
        }
    }

    /// <summary>A dedicated offline card lives in the display's own document so a channel feed,
    /// the multiview and a recording all show the same thing without a second renderer.</summary>
    ScorebugLayout? BuildOfflineLayout(ScorebugDisplay display, string text)
    {
        var layout = display.Layouts.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, OfflineLayoutName, StringComparison.OrdinalIgnoreCase));
        if (layout is null)
        {
            layout = new ScorebugLayout
            {
                Name = OfflineLayoutName,
                Background = "#FF05080D",
                Transition = LayoutTransition.Cut,
                TransitionSeconds = 0
            };
            layout.Elements.Add(new ScorebugElement
            {
                Name = "Offline message",
                Kind = ScorebugElementKind.Text,
                Content = text.Length > 0 ? text : "OFFLINE",
                X = 40, Y = 260, Width = 1200, Height = 200,
                FontSize = 72, Foreground = "#FFE8EEF8", Background = "#00000000",
                TextAlign = ScorebugTextAlign.Center
            });
            display.Layouts.Add(layout);
        }
        var message = layout.Elements.FirstOrDefault(element => element.Name == "Offline message");
        var wanted = text.Length > 0 ? text : "OFFLINE";
        if (message is not null && message.Content != wanted) message.Content = wanted;
        return layout;
    }

    /// <summary>Remembers what each display showed before a held priority so releasing it cannot
    /// leave the emergency or takeover card up when no playlist is running.</summary>
    void CaptureScreens()
    {
        _restoreScreens.Clear();
        foreach (var display in _catalog.Displays)
            _restoreScreens[display.Id] = Math.Clamp(display.PublishedIndex, 0, Math.Max(0, display.Layouts.Count - 1));
    }

    void RestoreScreens()
    {
        foreach (var (displayId, index) in _restoreScreens)
        {
            var display = _catalog.FindDisplay(displayId);
            if (display is null || index < 0 || index >= display.Layouts.Count) continue;
            _catalog.PublishLayout(displayId, index);
        }
        _restoreScreens.Clear();
    }

    public bool PublishWayfinding(string? boardId)
    {
        var board = FindBoard(boardId);
        if (board is null || !board.Enabled) return false;
        // A board with its own display publishes there and leaves every show display alone. The
        // display is created once and its id is kept on the board, so it survives a restart.
        var display = board.OwnDisplay
            ? _catalog.EnsurePurposeDisplay(DisplayKind.Wayfinding, $"WAYFINDING · {board.Name}", board.DisplayId)
            : _catalog.FindDisplay(board.DisplayId) ?? _catalog.ActiveDisplay;
        if (board.OwnDisplay && !string.Equals(board.DisplayId, display.Id, StringComparison.OrdinalIgnoreCase))
        {
            board.DisplayId = display.Id;
            _venue.Store.Save();
        }
        var layout = board.LayoutId.Length > 0 ? _catalog.FindLayout(display.Id, board.LayoutId) : null;
        layout ??= BuildWayfindingLayout(display, board);
        if (layout is null) { Say($"WAYFINDING · {board.Name} · the board could not be built."); return false; }
        var index = display.Layouts.IndexOf(layout);
        if (index < 0) return false;
        _catalog.PublishLayout(display.Id, index);
        Say($"WAYFINDING · {board.Name} · {board.Direction}{(board.Minutes > 0 ? $" · {board.Minutes} min" : "")}");
        _engine.RecordEvent("Wayfinding", $"{board.Name} · {board.Direction}");
        Changed?.Invoke();
        return true;
    }

    /// <summary>A real direction board built in the show document: name, direction, walk time and note.</summary>
    ScorebugLayout? BuildWayfindingLayout(ScorebugDisplay display, WayfindingBoard board)
    {
        var layout = display.Layouts.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, "WAYFINDING", StringComparison.OrdinalIgnoreCase));
        if (layout is null)
        {
            layout = new ScorebugLayout
            {
                Name = "WAYFINDING",
                Background = "#FF06131C",
                Transition = LayoutTransition.Cut,
                TransitionSeconds = 0
            };
            layout.Elements.Add(new ScorebugElement
            {
                Name = "Board name", Kind = ScorebugElementKind.Text, Content = board.Name,
                X = 60, Y = 40, Width = 1160, Height = 70, FontSize = 30,
                Foreground = "#FF8EF0B5", Background = "#00000000", TextAlign = ScorebugTextAlign.Left
            });
            layout.Elements.Add(new ScorebugElement
            {
                Name = "Direction", Kind = ScorebugElementKind.Text, Content = board.Direction,
                X = 60, Y = 170, Width = 1160, Height = 150, FontSize = 76,
                Foreground = "#FFFFFFFF", Background = "#00000000", TextAlign = ScorebugTextAlign.Left
            });
            layout.Elements.Add(new ScorebugElement
            {
                Name = "Walk time", Kind = ScorebugElementKind.Text, Content = "",
                X = 60, Y = 350, Width = 1160, Height = 100, FontSize = 48,
                Foreground = "#FFFFD166", Background = "#00000000", TextAlign = ScorebugTextAlign.Left
            });
            layout.Elements.Add(new ScorebugElement
            {
                Name = "Board note", Kind = ScorebugElementKind.Text, Content = "",
                X = 60, Y = 500, Width = 1160, Height = 100, FontSize = 30,
                Foreground = "#FFB7C3D2", Background = "#00000000", TextAlign = ScorebugTextAlign.Left
            });
            display.Layouts.Add(layout);
        }
        void Set(string name, string content)
        {
            var element = layout.Elements.FirstOrDefault(candidate => candidate.Name == name);
            if (element is not null) element.Content = content;
        }
        Set("Board name", board.Name);
        Set("Direction", board.Direction);
        Set("Walk time", board.Minutes > 0 ? $"{board.Minutes} min walk" : "");
        Set("Board note", board.Message);
        return layout;
    }

    // ── Timecode ─────────────────────────────────────────────────────────────────────────────

    public void ApplyTimecode(TimeSpan position, string source)
    {
        if (!State.Timecode.Enabled) return;
        // A clock linked to the real world has no incoming frame to chase; an MTC or LTC frame
        // arriving in the background must not drag the plate back to the show's own timecode.
        if (State.Timecode.WallClock) return;
        _lastFrameAt = DateTimeOffset.Now;
        _lastIncoming = position;
        // MTC and LTC carry standard frame rates; the venue clock still runs at the venue's own
        // configured rate, so keep the chase clock's frame field aligned with that rate.
        Timecode.SetFps(State.Timecode.Fps);
        var adjusted = position + TimeSpan.FromSeconds(State.Timecode.OffsetSeconds);
        Timecode.Update(adjusted, _lastFrameAt);
        // Drift stays visible. With chase on, a drift over half a second is corrected on the next
        // frame; without chase the operator sees it and can re-chase by hand.
        if (State.Timecode.Chase && Math.Abs(Timecode.Drift.TotalSeconds) > 0.5)
            Timecode.ReChase(adjusted, _lastFrameAt);
        State.Timecode.LastFrameAt = _lastFrameAt;
        State.Timecode.LastSource = source;
        Changed?.Invoke();
    }

    void TickTimecode(DateTimeOffset now)
    {
        if (!State.Timecode.Enabled) return;
        if (State.Timecode.WallClock)
        {
            // The zone's own clock is the source. Reading it every tick means a dropped frame or a
            // sleeping machine cannot leave the plate lagging, and the drift stays at zero instead
            // of growing into a false warning about a source that is doing exactly what was asked.
            var zone = WallClockTimecode.Find(State.Timecode.TimeZoneId);
            Timecode.ReChase(WallClockTimecode.Position(zone, now, State.Timecode.OffsetSeconds), now);
            return;
        }
        if (!Timecode.Running) return;
        // With no frame arriving, the clock keeps running and its drift grows: that is the visible
        // warning that the source or the network has stopped.
        Timecode.Tick(now);
    }

    /// <summary>Paints a real-world timecode straight away instead of waiting for the show tick.</summary>
    public void RefreshWallClock()
    {
        if (State.Timecode.WallClock) TickTimecode(DateTimeOffset.Now);
    }

    /// <summary>Links the show clock to the real time of day in a zone, or back to a frame source.</summary>
    public void SetWallClock(bool on, string timeZoneId, out string message)
    {
        var settings = State.Timecode;
        settings.WallClock = on;
        if (on) settings.TimeZoneId = (timeZoneId ?? "").Trim();
        settings.Normalize();
        // Frames no longer drive the plate, so an old position must not be left running underneath.
        Timecode.Stop();
        if (on)
        {
            settings.Enabled = true;
            TickTimecode(DateTimeOffset.Now);
            message = $"TIMECODE · following the real-world clock · {WallClockTimecode.Label(settings.TimeZoneId)}";
        }
        else
        {
            settings.Enabled = settings.Source != TimecodeSource.None;
            message = settings.Enabled ? $"TIMECODE · listening for {settings.Source}" : "TIMECODE off";
        }
        _venue.Store.Save();
        Say(message);
        Changed?.Invoke();
    }

    public void ReChaseTimecode()
    {
        if (State.Timecode.WallClock)
        {
            RefreshWallClock();
            Say($"TIMECODE · real-world clock at {Timecode.PositionLabel}");
            Changed?.Invoke();
            return;
        }
        Timecode.SetFps(State.Timecode.Fps);
        Timecode.ReChase(_lastIncoming + TimeSpan.FromSeconds(State.Timecode.OffsetSeconds), DateTimeOffset.Now);
        Say($"TIMECODE · re-chased at {Timecode.PositionLabel}");
        Changed?.Invoke();
    }

    public void SetTimecodeSource(TimecodeSource source)
    {
        State.Timecode.Source = source;
        State.Timecode.Enabled = source != TimecodeSource.None || State.Timecode.WallClock;
        Timecode.SetFps(State.Timecode.Fps);
        if (source == TimecodeSource.Mtc && !Hub.TryOpenMidiInput(out var error) && error.Length > 0) Say(error);
        _venue.Store.Save();
        Say(State.Timecode.WallClock ? $"TIMECODE · following the real-world clock · {WallClockTimecode.Label(State.Timecode.TimeZoneId)}"
            : source == TimecodeSource.None ? "TIMECODE off" : $"TIMECODE · listening for {source}");
        Changed?.Invoke();
    }

    // ── Local integration API ────────────────────────────────────────────────────────────────

    HttpListener? _api;
    CancellationTokenSource? _apiStop;
    readonly Queue<DateTimeOffset> _apiCalls = new();

    public bool IntegrationsRunning => _api?.IsListening == true;

    public bool StartIntegrations(out string message)
    {
        message = "";
        if (_api?.IsListening == true) return true;
        var settings = State.Integrations;
        if (!settings.Enabled) { message = "Integrations are switched off in the venue settings."; return false; }
        try
        {
            _api = new HttpListener();
            _api.Prefixes.Add($"http://localhost:{settings.Port}/");
            _api.Start();
            _apiStop = new CancellationTokenSource();
            _ = Task.Run(() => ApiLoop(_api, _apiStop.Token));
            Say($"INTEGRATIONS · listening on http://localhost:{settings.Port}/");
            return true;
        }
        catch (Exception ex)
        {
            message = $"The local API could not start on port {settings.Port}: {ex.Message}";
            _api = null;
            Say(message);
            return false;
        }
    }

    public void StopIntegrations()
    {
        try { _apiStop?.Cancel(); _api?.Stop(); _api?.Close(); } catch { }
        _api = null;
        _apiStop = null;
    }

    async Task ApiLoop(HttpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await listener.GetContextAsync(); }
            catch (HttpListenerException) { return; }
            catch (ObjectDisposedException) { return; }
            _ = Task.Run(() => Answer(context), token);
        }
    }

    void Answer(HttpListenerContext context)
    {
        var request = context.Request;
        var response = context.Response;
        string body;
        var code = 200;
        try
        {
            var token = State.Integrations.Token;
            var supplied = request.Headers["X-Venue-Token"] ?? request.QueryString["token"] ?? "";
            if (token.Length > 0 && !string.Equals(token, supplied, StringComparison.Ordinal))
            {
                code = 401;
                body = JsonSerializer.Serialize(new { ok = false, message = "A venue token is required." });
            }
            else if (!RateAllowed())
            {
                code = 429;
                body = JsonSerializer.Serialize(new { ok = false, message = "Too many commands; wait a moment." });
            }
            else
            {
                var path = request.Url?.AbsolutePath.Trim('/').ToLowerInvariant() ?? "";
                if (request.HttpMethod == "GET" && path is "" or "status")
                {
                    body = RunOnUi(StatusJson);
                }
                else if (request.HttpMethod == "GET" && path == "commands")
                {
                    body = JsonSerializer.Serialize(new { ok = true, commands = VenueCommands.All });
                }
                else if (request.HttpMethod == "POST" && path is "" or "command")
                {
                    using var reader = new StreamReader(request.InputStream, request.ContentEncoding ?? Encoding.UTF8);
                    var text = reader.ReadToEnd();
                    var form = JsonSerializer.Deserialize<ApiCommand>(text, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    var command = form?.Command ?? request.QueryString["command"] ?? "";
                    var args = form?.Args ?? request.QueryString["args"] ?? "";
                    var confirm = form?.Confirm ?? request.QueryString["confirm"] ?? "";
                    var result = RunOnUi(() => ExecuteCommand(command, args, confirm, remote: true));
                    code = result.Ok ? 200 : 400;
                    body = JsonSerializer.Serialize(new { ok = result.Ok, message = result.Message, state = RunOnUi(StatusJson) });
                }
                else { code = 404; body = JsonSerializer.Serialize(new { ok = false, message = "Not found." }); }
            }
        }
        catch (Exception ex)
        {
            code = 500;
            body = JsonSerializer.Serialize(new { ok = false, message = ex.Message });
        }
        try
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            response.StatusCode = code;
            response.ContentType = "application/json; charset=utf-8";
            response.ContentLength64 = bytes.Length;
            response.OutputStream.Write(bytes);
            response.OutputStream.Close();
        }
        catch { }
    }

    bool RateAllowed()
    {
        var now = DateTimeOffset.Now;
        while (_apiCalls.Count > 0 && now - _apiCalls.Peek() > TimeSpan.FromMinutes(1)) _apiCalls.Dequeue();
        if (_apiCalls.Count >= 120) return false;
        _apiCalls.Enqueue(now);
        return true;
    }

    sealed class ApiCommand
    {
        public string Command { get; set; } = "";
        public string Args { get; set; } = "";
        public string Confirm { get; set; } = "";
    }

    public (bool Ok, string Message) ExecuteCommand(string command, string args = "", string confirm = "", bool remote = false)
    {
        var id = (command ?? "").Trim().ToLowerInvariant();
        var info = VenueCommands.All.FirstOrDefault(candidate => candidate.Id == id);
        if (info is null) return (false, $"Unknown command '{command}'.");
        if (info.Destructive && !string.Equals(confirm, id, StringComparison.OrdinalIgnoreCase))
            return (false, $"Send confirm='{id}' to run this command.");
        switch (id)
        {
            case "status": return (true, StatusJson());
            case "priority": return (true, Priority.Banner(DateTimeOffset.Now));
            case "moment":
                if (Priority.Level == VenuePriority.Emergency && !remote) { }
                return FireMoment(args) ? (true, $"Moment {args} fired.") : (false, LastStatus);
            case "send":
                var parts = (args ?? "").Split([',', '='], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                var value = parts.Length > 1 && double.TryParse(parts[1], out var parsed) ? parsed : 1;
                return SendDevice(parts.FirstOrDefault(), value) ? (true, "Device sent.") : (false, LastStatus);
            case "takeover":
                if (remote && !State.Integrations.AllowTakeover) return (false, "Remote takeover is switched off.");
                return Takeover(args, null) ? (true, $"Takeover on {args}.") : (false, LastStatus);
            case "release": return ReleaseTakeover() ? (true, "Takeover released.") : (false, LastStatus);
            case "emergency":
                if (remote && !State.Integrations.AllowEmergency) return (false, "Remote emergency is switched off.");
                return FireEmergency(remote) ? (true, "Emergency fired.") : (false, LastStatus);
            case "clear-emergency": return ReleaseEmergency() ? (true, "Emergency released.") : (false, LastStatus);
            default: return (false, $"Unknown command '{command}'.");
        }
    }

    public string StatusJson() => JsonSerializer.Serialize(new
    {
        ok = true,
        venue = new
        {
            priority = Priority.Level.ToString(),
            priorityLabel = Priority.Label,
            since = Priority.Since,
            expiresAt = Priority.ExpiresAt,
            exclusiveUntil = Priority.ExclusiveUntil,
            screensHeld = ScreensHeld,
            emergency = Priority.Level == VenuePriority.Emergency,
            timecode = new
            {
                enabled = State.Timecode.Enabled,
                source = State.Timecode.Source.ToString(),
                running = Timecode.Running,
                position = Timecode.PositionLabel,
                driftSeconds = Math.Round(Timecode.Drift.TotalSeconds, 3)
            },
            devices = State.Devices.Select(device => new
            {
                device.Id, device.Name, protocol = device.ProtocolLabel, device.Online, device.LastMessage, device.LastError
            }),
            moments = State.Moments.Where(moment => moment.Enabled).Select(moment => new { moment.Id, moment.Name, moment.Summary }),
            integration = new { running = IntegrationsRunning, port = State.Integrations.Port }
        }
    });

    public void Dispose()
    {
        if (ReferenceEquals(Current, this)) ScoreboardTemplates.VenueTimecodeText = null;
        if (_disposed) return;
        _disposed = true;
        if (ReferenceEquals(Current, this)) Current = null;
        _venue.PublishGuard = null;
        StopIntegrations();
        _venueAudio.Dispose();
        Hub.Dispose();
    }

    sealed class LightingRun(LightingCue cue, LightingFixture fixture, DateTimeOffset started)
    {
        public LightingCue Cue { get; } = cue;
        public LightingFixture Fixture { get; } = fixture;
        public DateTimeOffset Started { get; } = started;
    }

    sealed class AudioFade(MediaEntry entry, double target, double seconds)
    {
        public MediaEntry Entry { get; } = entry;
        public double From { get; } = entry.Volume;
        public double To { get; } = Math.Clamp(target, 0, 1);
        public double Seconds { get; } = Math.Max(0, seconds);
        public double Elapsed { get; set; }
        public double LastApplied { get; set; } = entry.Volume;
    }
}