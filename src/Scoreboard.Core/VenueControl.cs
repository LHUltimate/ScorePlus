using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Scoreboard.Core;

/// <summary>The transports a venue device can use. Every one is either a socket, a serial port
/// or the MIDI device, so no vendor SDK is needed to get a show working.</summary>
public enum ControlProtocol { Osc, Midi, ArtNet, Sacn, DmxUsb, Gpio, Http, Serial, Ir }

/// <summary>
/// One real device in the venue: a lighting node, a relay, a media server, a controller or a
/// timecode source. <see cref="Address"/> is a host or serial port, <see cref="Path"/> is the OSC
/// address or HTTP path, and the number fields are only meaningful for the protocol that uses them.
/// </summary>
public sealed class VenueDevice
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "New device";
    public ControlProtocol Protocol { get; set; } = ControlProtocol.Osc;
    public string Address { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 9000;
    /// <summary>The OSC address, HTTP path or payload template a send uses.</summary>
    public string Path { get; set; } = "/scoreplus";
    /// <summary>True for a device that also reports state back (OSC, MIDI notes, LTC readers).</summary>
    public bool Listen { get; set; }
    public bool Enabled { get; set; } = true;
    public int Universe { get; set; }
    public int Channel { get; set; } = 1;
    public int Note { get; set; } = 60;
    public int Controller { get; set; } = 1;
    public int Baud { get; set; } = 115200;
    public string Profile { get; set; } = "";
    public string LastMessage { get; set; } = "";
    public DateTimeOffset? LastSeenAt { get; set; }
    public DateTimeOffset? LastSentAt { get; set; }
    public bool Online { get; set; }
    public string LastError { get; set; } = "";

    public string ProtocolLabel => Protocol switch
    {
        ControlProtocol.Osc => "OSC",
        ControlProtocol.Midi => "MIDI",
        ControlProtocol.ArtNet => "Art-Net",
        ControlProtocol.Sacn => "sACN",
        ControlProtocol.DmxUsb => "DMX USB (Enttec Pro)",
        ControlProtocol.Gpio => "GPIO relay",
        ControlProtocol.Http => "HTTP webhook",
        ControlProtocol.Serial => "Serial",
        _ => "IR blaster"
    };

    public string AddressLabel => Protocol switch
    {
        ControlProtocol.Midi => $"MIDI {Path}",
        ControlProtocol.Serial or ControlProtocol.Ir => $"{Address} · {Baud} baud",
        ControlProtocol.ArtNet => $"universe {Universe} · channel {Channel} · {Address}",
        ControlProtocol.Sacn => $"universe {Universe} · channel {Channel} · {Address}",
        ControlProtocol.DmxUsb => $"{Address} · {Baud} baud · universe {Universe}",
        ControlProtocol.Gpio => $"relay {Channel} · {Address}",
        ControlProtocol.Http => $"{Address}:{Port}{Path}",
        _ => $"{Address}:{Port}{Path}"
    };

    public string StateLabel => !Enabled ? "off"
        : Online ? "online"
        : LastSentAt is { } sent ? $"sent {Math.Max(0, (DateTimeOffset.Now - sent).TotalSeconds):0}s ago"
        : LastSeenAt is { } seen ? $"last message {Math.Max(0, (DateTimeOffset.Now - seen).TotalSeconds):0}s ago"
        : "not contacted yet";

    public VenueDevice Copy() => (VenueDevice)MemberwiseClone();

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = ProtocolLabel + " device";
        if (Name.Length > 80) Name = Name[..80];
        Address = (Address ?? "").Trim();
        if (Address.Length == 0) Address = Protocol is ControlProtocol.Serial or ControlProtocol.Ir or ControlProtocol.DmxUsb
            ? "COM1" : "127.0.0.1";
        Path = (Path ?? "").Trim();
        if (Path.Length == 0) Path = Protocol switch
        {
            ControlProtocol.Osc => "/scoreplus",
            ControlProtocol.Http => "/",
            ControlProtocol.Midi => "note",
            _ => ""
        };
        if (Protocol == ControlProtocol.DmxUsb) { Port = 1; Baud = 57600; }
        Profile = (Profile ?? "").Trim();
        LastMessage = (LastMessage ?? "").Trim();
        LastError = (LastError ?? "").Trim();
        Port = Math.Clamp(Port, 1, 65535);
        Universe = Math.Clamp(Universe, 0, 63999);
        Channel = Math.Clamp(Channel, 1, 512);
        Note = Math.Clamp(Note, 0, 127);
        Controller = Math.Clamp(Controller, 0, 127);
        Baud = Math.Clamp(Baud, 300, 921600);
        if (!Enum.IsDefined(Protocol)) Protocol = ControlProtocol.Osc;
    }
}

/// <summary>The channel map a fixture uses. Custom keeps the channel count the operator typed.</summary>
public enum LightingProfile { Dimmer, Rgb, Rgbw, Rgba, MovingHead, Custom }

/// <summary>A lighting intensity/color sent to one fixture. Channels are DMX values, 0–255.</summary>
public sealed class LightingFixture
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Fixture";
    public int Universe { get; set; }
    public int StartChannel { get; set; } = 1;
    // Custom is the safe default for old venue files: they only carried a channel count, and
    // guessing RGBW would silently re-patch a three-channel fixture on load.
    public LightingProfile Profile { get; set; } = LightingProfile.Custom;
    /// <summary>How many DMX channels this fixture uses: 1 dimmer, 3 RGB, 4 RGBW/RGBA, 6 moving head.</summary>
    public int Channels { get; set; } = 4;
    public bool Enabled { get; set; } = true;

    public string Label => $"{Name} · U{Universe} · ch {StartChannel} · {ProfileLabel}";

    public string ProfileLabel => Profile switch
    {
        LightingProfile.Dimmer => "dimmer",
        LightingProfile.Rgb => "RGB",
        LightingProfile.Rgbw => "RGBW",
        LightingProfile.Rgba => "RGBA",
        LightingProfile.MovingHead => "moving head",
        _ => $"custom {Channels}ch"
    };

    public override string ToString() => Label;

    public static int ChannelsFor(LightingProfile profile) => profile switch
    {
        LightingProfile.Dimmer => 1,
        LightingProfile.Rgb => 3,
        LightingProfile.Rgbw or LightingProfile.Rgba => 4,
        LightingProfile.MovingHead => 6,
        _ => 1
    };

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = "Fixture";
        Universe = Math.Clamp(Universe, 0, 63999);
        StartChannel = Math.Clamp(StartChannel, 1, 512);
        if (!Enum.IsDefined(Profile)) Profile = LightingProfile.Rgbw;
        if (Profile != LightingProfile.Custom) Channels = ChannelsFor(Profile);
        Channels = Math.Clamp(Channels, 1, 8);
    }
}

/// <summary>A lighting look with a fade, an optional hold and an optional chase.</summary>
public sealed class LightingCue
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "New light cue";
    public string FixtureId { get; set; } = "";
    /// <summary>An empty list targets every enabled fixture, preserving old cue files.</summary>
    public List<string> FixtureIds { get; set; } = [];
    public double Intensity { get; set; } = 1;
    public int Red { get; set; } = 255;
    public int Green { get; set; } = 255;
    public int Blue { get; set; } = 255;
    public int White { get; set; } = 0;
    /// <summary>Moving-head pan and tilt, already scaled to DMX 0–255.</summary>
    public int Pan { get; set; } = 128;
    public int Tilt { get; set; } = 128;
    /// <summary>0 is steady; otherwise the shutter opens and closes this many times a second.</summary>
    public double StrobeHz { get; set; }
    public double FadeSeconds { get; set; } = 1;
    public double HoldSeconds { get; set; }
    /// <summary>Runs the look up and down instead of holding it. Zero is a steady look.</summary>
    public double ChaseSeconds { get; set; }
    public bool Enabled { get; set; } = true;

    public bool IsChase => ChaseSeconds > 0.05;
    public bool IsStrobe => StrobeHz > 0.05;

    public bool Targets(LightingFixture fixture) => FixtureIds.Count == 0
        || FixtureIds.Contains(fixture.Id, StringComparer.OrdinalIgnoreCase);

    public string Summary => $"{(int)Math.Round(Intensity * 100)}% · #{Red:X2}{Green:X2}{Blue:X2}"
        + $"{(White > 0 ? $" +W{White}" : "")} · fade {FadeSeconds:0.##}s"
        + (IsChase ? $" · chase {ChaseSeconds:0.##}s" : HoldSeconds > 0 ? $" · hold {HoldSeconds:0.##}s" : "")
        + (IsStrobe ? $" · strobe {StrobeHz:0.#}Hz" : "");

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = "Light cue";
        FixtureId = (FixtureId ?? "").Trim();
        FixtureIds = (FixtureIds ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(512).ToList();
        if (FixtureIds.Count == 0 && FixtureId.Length > 0) FixtureIds.Add(FixtureId);
        Intensity = Math.Clamp(double.IsFinite(Intensity) ? Intensity : 1, 0, 1);
        Red = Math.Clamp(Red, 0, 255); Green = Math.Clamp(Green, 0, 255);
        Blue = Math.Clamp(Blue, 0, 255); White = Math.Clamp(White, 0, 255);
        Pan = Math.Clamp(Pan, 0, 255); Tilt = Math.Clamp(Tilt, 0, 255);
        StrobeHz = Math.Clamp(double.IsFinite(StrobeHz) ? StrobeHz : 0, 0, 30);
        FadeSeconds = Math.Clamp(double.IsFinite(FadeSeconds) ? FadeSeconds : 1, 0, 30);
        HoldSeconds = Math.Clamp(double.IsFinite(HoldSeconds) ? HoldSeconds : 0, 0, 3600);
        ChaseSeconds = Math.Clamp(double.IsFinite(ChaseSeconds) ? ChaseSeconds : 0, 0, 60);
    }
}

/// <summary>What an audio scene does to one clip, bed or speaker bus.</summary>
public enum AudioSceneAction { Play, Stop, Fade, Duck, Restore }

/// <summary>A sound cue that sits beside a lighting cue in a moment.</summary>
public sealed class AudioSceneCue
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "New audio cue";
    public AudioSceneAction Action { get; set; } = AudioSceneAction.Play;
    public string MediaPath { get; set; } = "";
    public string SpeakerTag { get; set; } = "";
    public double Level { get; set; } = 1;
    public double FadeSeconds { get; set; } = 1;
    public bool Enabled { get; set; } = true;

    public string Summary => $"{Action} {(string.IsNullOrWhiteSpace(MediaPath) ? (string.IsNullOrWhiteSpace(SpeakerTag) ? "house" : SpeakerTag) : System.IO.Path.GetFileName(MediaPath))} · {(int)Math.Round(Level * 100)}%";

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = "Audio cue";
        MediaPath = (MediaPath ?? "").Trim();
        SpeakerTag = (SpeakerTag ?? "").Trim();
        Level = Math.Clamp(double.IsFinite(Level) ? Level : 1, 0, 1);
        FadeSeconds = Math.Clamp(double.IsFinite(FadeSeconds) ? FadeSeconds : 1, 0, 30);
        if (!Enum.IsDefined(Action)) Action = AudioSceneAction.Play;
    }
}

/// <summary>A saved show moment: one GO fires the graphic, the lighting, the sound and the devices.</summary>
public sealed class VenueMoment
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "New moment";
    public string LayoutId { get; set; } = "";
    public string StateId { get; set; } = "";
    public List<string> DisplayIds { get; set; } = [];
    public string LightingCueId { get; set; } = "";
    public string AudioCueId { get; set; } = "";
    public List<string> DeviceIds { get; set; } = [];
    public double DeviceValue { get; set; } = 1;
    public double HoldSeconds { get; set; }
    /// <summary>An exclusive moment cannot be partially overridden by an ordinary cue while it runs.</summary>
    public bool Exclusive { get; set; }
    public bool Enabled { get; set; } = true;
    public string Hotkey { get; set; } = "";
    public string Notes { get; set; } = "";

    public string Summary
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(LayoutId)) parts.Add("graphic");
            if (!string.IsNullOrWhiteSpace(LightingCueId)) parts.Add("lighting");
            if (!string.IsNullOrWhiteSpace(AudioCueId)) parts.Add("audio");
            if (DeviceIds.Count > 0) parts.Add($"{DeviceIds.Count} device{(DeviceIds.Count == 1 ? "" : "s")}");
            if (parts.Count == 0) parts.Add("nothing yet");
            return string.Join(" + ", parts) + (Exclusive ? " · exclusive" : "");
        }
    }

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = "Moment";
        LayoutId = (LayoutId ?? "").Trim();
        StateId = (StateId ?? "").Trim();
        LightingCueId = (LightingCueId ?? "").Trim();
        AudioCueId = (AudioCueId ?? "").Trim();
        Hotkey = (Hotkey ?? "").Trim();
        Notes = (Notes ?? "").Trim();
        DeviceIds = (DeviceIds ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(32).ToList();
        DisplayIds = (DisplayIds ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(128).ToList();
        DeviceValue = Math.Clamp(double.IsFinite(DeviceValue) ? DeviceValue : 1, -100000, 100000);
        HoldSeconds = Math.Clamp(double.IsFinite(HoldSeconds) ? HoldSeconds : 0, 0, 3600);
    }
}

/// <summary>A named group of displays and channels that one takeover can claim.</summary>
public sealed class VenueZone
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Bowl";
    public List<string> DisplayIds { get; set; } = [];
    public List<string> ChannelIds { get; set; } = [];

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = "Zone";
        DisplayIds = (DisplayIds ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(128).ToList();
        ChannelIds = (ChannelIds ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(128).ToList();
    }
}

/// <summary>Who owns the screens. Higher wins; emergency cannot be intercepted.</summary>
public enum VenuePriority { Default = 0, Schedule = 1, Cue = 2, Takeover = 3, Emergency = 4 }

/// <summary>The priority that is on air right now, with what set it and when it ends.</summary>
public sealed class VenuePriorityState
{
    public VenuePriority Level { get; set; }
    public string Source { get; set; } = "";
    public string Label { get; set; } = "Default layout";
    public string ZoneId { get; set; } = "";
    public DateTimeOffset? Since { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    /// <summary>An exclusive moment holds this instant; ordinary cue publishing is refused until then.</summary>
    public DateTimeOffset? ExclusiveUntil { get; set; }

    public bool IsActive(DateTimeOffset now) =>
        Level != VenuePriority.Default && (ExpiresAt is null || ExpiresAt > now);

    public string Banner(DateTimeOffset now) => IsActive(now)
        ? $"{Level.ToString().ToUpperInvariant()} · {Label}" + (ExpiresAt is { } ends ? $" · {(ends - now).TotalSeconds:0}s left" : "")
        : "Default · the schedule owns the screens";

    public void Clear()
    {
        Level = VenuePriority.Default;
        Source = "";
        Label = "Default layout";
        ZoneId = "";
        Since = null;
        ExpiresAt = null;
        ExclusiveUntil = null;
    }

    public void Normalize()
    {
        if (!Enum.IsDefined(Level)) Level = VenuePriority.Default;
        Source = (Source ?? "").Trim();
        Label = (Label ?? "").Trim();
        ZoneId = (ZoneId ?? "").Trim();
        if (Label.Length == 0) Label = Level == VenuePriority.Default ? "Default layout" : Level.ToString();
        if (Level == VenuePriority.Default)
        {
            ZoneId = "";
            ExpiresAt = null;
        }
    }
}

/// <summary>
/// The priority rules, kept in Core so the publish path, the window and the tests ask one function
/// the same question. Emergency outranks everything and never expires by itself; a takeover beats
/// cues and schedules; an exclusive moment refuses ordinary cue changes until it ends.
/// </summary>
public static class VenueArbiter
{
    public static bool Allows(VenuePriorityState state, VenuePriority requested, DateTimeOffset now, out string reason)
    {
        if (state.Level == VenuePriority.Emergency && (state.ExpiresAt is null || state.ExpiresAt > now))
        {
            reason = $"Emergency holds every screen ({state.Label}).";
            return requested == VenuePriority.Emergency;
        }
        if (state.Level == VenuePriority.Takeover && (state.ExpiresAt is null || state.ExpiresAt > now))
        {
            reason = $"Operator takeover is active ({state.Label}).";
            return requested >= VenuePriority.Takeover;
        }
        if (state.ExclusiveUntil is { } until && until > now && requested < VenuePriority.Takeover)
        {
            reason = $"Exclusive moment holds the screens for {(until - now).TotalSeconds:0}s.";
            return false;
        }
        reason = "";
        return true;
    }

    public static bool Wins(VenuePriority a, VenuePriority b) => a > b;

    /// <summary>Ends an emergency or takeover at its deadline and returns the priority that remains.</summary>
    public static VenuePriority Expire(VenuePriorityState state, DateTimeOffset now)
    {
        if (!state.IsActive(now)) return VenuePriority.Default;
        return state.Level;
    }
}

/// <summary>The rehearsed full-venue message. It is not a layout state: it takes every display.</summary>
public sealed class EmergencyPreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Evacuation";
    public string LayoutId { get; set; } = "";
    /// <summary>True gives the emergency card a display of its own, which is still fired to every
    /// display when the preset runs. The own display is where its artwork is authored and previewed.</summary>
    public bool OwnDisplay { get; set; } = true;
    /// <summary>The display id owned by this preset, kept so a restart reuses the same screen.</summary>
    public string OwnDisplayId { get; set; } = "";
    public string Message { get; set; } = "Please leave the building by the nearest exit.";
    public double HoldSeconds { get; set; }
    /// <summary>True by default: an emergency takes every venue channel off air and gives its feed
    /// an offline card instead of the emergency message.</summary>
    public bool ChannelsOffline { get; set; } = true;
    public string OfflineText { get; set; } = "OFFLINE";
    public bool FromRemote { get; set; } = true;
    public bool Enabled { get; set; } = true;
    public DateTimeOffset? LastFiredAt { get; set; }

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = "Emergency";
        LayoutId = (LayoutId ?? "").Trim();
        OwnDisplayId = (OwnDisplayId ?? "").Trim();
        Message = (Message ?? "").Trim();
        if (Message.Length > 400) Message = Message[..400];
        OfflineText = (OfflineText ?? "").Trim();
        if (OfflineText.Length == 0) OfflineText = "OFFLINE";
        if (OfflineText.Length > 80) OfflineText = OfflineText[..80];
        // Zero means "hold until an operator releases it". An emergency that quietly timed out was
        // the reason a release press could report that nothing was active.
        HoldSeconds = Math.Clamp(double.IsFinite(HoldSeconds) ? HoldSeconds : 0, 0, 3600);
    }
}

/// <summary>A directional board: a content type of its own, not a show graphic.</summary>
public sealed class WayfindingBoard
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Concourse";
    public string DisplayId { get; set; } = "";
    /// <summary>True gives this board a screen of its own, so publishing it never changes what a
    /// show display is sending. <see cref="DisplayId"/> then names that board display.</summary>
    public bool OwnDisplay { get; set; }
    public string LayoutId { get; set; } = "";
    public string Direction { get; set; } = "Gates 1–6";
    public string Message { get; set; } = "";
    public int Minutes { get; set; }
    public bool Enabled { get; set; } = true;

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = "Board";
        DisplayId = (DisplayId ?? "").Trim();
        LayoutId = (LayoutId ?? "").Trim();
        Direction = (Direction ?? "").Trim();
        Message = (Message ?? "").Trim();
        Minutes = Math.Clamp(Minutes, 0, 240);
    }
}

public enum TimecodeSource { None, Mtc, Ltc }

/// <summary>Where timecode comes from and how it is being chased.</summary>
public sealed class TimecodeSettings
{
    public bool Enabled { get; set; }
    public TimecodeSource Source { get; set; } = TimecodeSource.None;
    public double Fps { get; set; } = 25;
    public double OffsetSeconds { get; set; }
    public bool Chase { get; set; } = true;
    /// <summary>Read the show clock from the real world instead of an incoming frame, so the
    /// timecode is the actual time of day in <see cref="TimeZoneId"/>.</summary>
    public bool WallClock { get; set; }
    /// <summary>The time zone the real-world clock is read in. Empty means this computer's own
    /// zone. A zone this machine does not know is cleared on load rather than silently reading
    /// local time under a foreign label.</summary>
    public string TimeZoneId { get; set; } = "";
    public DateTimeOffset? LastFrameAt { get; set; }
    public string LastSource { get; set; } = "";

    public void Normalize()
    {
        if (!Enum.IsDefined(Source)) Source = TimecodeSource.None;
        Fps = Math.Clamp(double.IsFinite(Fps) ? Fps : 25, 1, 240);
        OffsetSeconds = Math.Clamp(double.IsFinite(OffsetSeconds) ? OffsetSeconds : 0, -3600, 3600);
        LastSource = (LastSource ?? "").Trim();
        TimeZoneId = (TimeZoneId ?? "").Trim();
        if (TimeZoneId.Length > 128) TimeZoneId = TimeZoneId[..128];
        if (TimeZoneId.Length > 0 && WallClockTimecode.Find(TimeZoneId) is null) TimeZoneId = "";
    }
}

/// <summary>
/// The real-world half of the timecode desk. A timecode source is usually an incoming frame from
/// MTC or LTC; this turns the show clock into the actual time of day in a chosen zone instead, so
/// a show cut for a network in another country reads that country's clock on the plate.
/// </summary>
public static class WallClockTimecode
{
    /// <summary>The zone with this id, or null for this computer's zone (and for an unknown id).</summary>
    public static TimeZoneInfo? Find(string? id)
    {
        var clean = (id ?? "").Trim();
        if (clean.Length == 0) return null;
        try { return TimeZoneInfo.FindSystemTimeZoneById(clean); }
        catch { return null; }
    }

    /// <summary>The zone to read, falling back to this computer's own zone.</summary>
    public static TimeZoneInfo Zone(string? id) => Find(id) ?? TimeZoneInfo.Local;

    /// <summary>A picker label: the zone id and its offset right now, for example UTC+10:00.</summary>
    public static string Label(string? id)
    {
        var zone = Zone(id);
        var offset = zone.GetUtcOffset(DateTimeOffset.Now);
        var sign = offset < TimeSpan.Zero ? '-' : '+';
        offset = offset.Duration();
        return $"{zone.Id} · UTC{sign}{(int)offset.TotalHours:00}:{offset.Minutes:00}";
    }

    /// <summary>
    /// The position a plate shows: the time of day in <paramref name="zone"/> with the show offset
    /// applied, wrapped at midnight so an offset never makes the plate read a negative hour.
    /// </summary>
    public static TimeSpan Position(TimeZoneInfo? zone, DateTimeOffset now, double offsetSeconds)
    {
        var at = TimeZoneInfo.ConvertTime(now, zone ?? TimeZoneInfo.Local);
        var seconds = (at.TimeOfDay.TotalSeconds + (double.IsFinite(offsetSeconds) ? offsetSeconds : 0)) % 86400.0;
        if (seconds < 0) seconds += 86400.0;
        return TimeSpan.FromSeconds(seconds);
    }
}

/// <summary>One running timecode chase, with the drift shown instead of assumed.</summary>
public sealed class TimecodeClock
{
    public bool Running { get; private set; }
    public TimeSpan Position { get; private set; }
    public TimeSpan Drift { get; private set; }
    public DateTimeOffset? LastAt { get; private set; }
    public double Fps { get; private set; } = 25;

    public void SetFps(double fps) => Fps = Math.Clamp(double.IsFinite(fps) ? fps : 25, 1, 240);

    /// <summary>Applies an incoming frame. The drift is the incoming position minus where this
    /// clock expected to be, so a slow source shows a growing lag rather than a false lock.</summary>
    public void Update(TimeSpan incoming, DateTimeOffset now)
    {
        if (LastAt is { } last && Running)
        {
            var expected = Position + (now - last);
            Drift = incoming - expected;
        }
        else Drift = TimeSpan.Zero;
        Position = incoming;
        LastAt = now;
        Running = true;
    }

    public void ReChase(TimeSpan incoming, DateTimeOffset now)
    {
        Position = incoming;
        Drift = TimeSpan.Zero;
        LastAt = now;
        Running = true;
    }

    public void Tick(DateTimeOffset now)
    {
        if (!Running || LastAt is not { } last) return;
        Position += now - last;
        LastAt = now;
        Drift += now - last; // drift grows while no new frame arrives
    }

    public void Stop()
    {
        Running = false;
        LastAt = null;
    }

    /// <summary>The clock's position at another moment (for example the wall-clock time a replay
    /// frame was recorded), carried forward from where the chase is now.</summary>
    public TimeSpan PositionAt(DateTimeOffset moment, DateTimeOffset now)
    {
        if (!Running) return TimeSpan.Zero;
        var at = Position;
        if (LastAt is { } last) at += now - last;
        at += moment - now;
        var seconds = at.TotalSeconds % 86400.0;
        if (seconds < 0) seconds += 86400.0;
        return TimeSpan.FromSeconds(seconds);
    }

    public string PositionLabel => VenueTimecode.Format(Position, Fps);
}

/// <summary>
/// The venue timecode every camera, replay and layout readout follows. The live label is the
/// venue's own running clock (wall clock in its zone or the chased MTC/LTC source); a past moment
/// such as a replay frame is the same clock shifted back by how long ago that moment was. When
/// the venue timecode is off or waiting for frames, the plate falls back to the venue zone's
/// real-world clock with its offset.
/// </summary>
public static class VenueTimecode
{
    /// <summary>
    /// Formats a venue clock as HH:MM:SS:FF. Frames run 0..fps-1 at the clip's own rate, so 240
    /// fps ends on frame 239; rates above 99 fps use a three-digit frame field (000..239) and
    /// rates up to 99 fps keep two digits. Shorter and 12-hour formats drop the frame field or
    /// keep it in the same width.
    /// </summary>
    public static string Format(TimeSpan position, double fps, string? format = null)
    {
        var ticks = position.Ticks % TimeSpan.TicksPerDay;
        if (ticks < 0) ticks += TimeSpan.TicksPerDay;
        var whole = ticks / TimeSpan.TicksPerSecond;
        var fraction = ticks % TimeSpan.TicksPerSecond;
        var rate = Math.Clamp(double.IsFinite(fps) ? fps : 25, 1, 240);
        var maxFrame = Math.Max(0, (int)Math.Ceiling(rate) - 1);
        var frames = Math.Clamp((int)Math.Floor(fraction * rate / TimeSpan.TicksPerSecond), 0, maxFrame);
        var frameWidth = rate > 99 ? 3 : 2;
        var frameText = frames.ToString("D" + frameWidth, CultureInfo.InvariantCulture);
        var at = TimeSpan.FromSeconds(whole);
        var clock = DateTime.MinValue.Add(at);
        var normalized = (format ?? "").Trim();
        if (string.Equals(normalized, "Minutes", StringComparison.OrdinalIgnoreCase)) return clock.ToString("HH:mm");
        if (string.Equals(normalized, "Seconds", StringComparison.OrdinalIgnoreCase)) return clock.ToString("HH:mm:ss");
        if (string.Equals(normalized, "TwelveMinutes", StringComparison.OrdinalIgnoreCase)) return clock.ToString("hh:mm tt");
        if (string.Equals(normalized, "TwelveSeconds", StringComparison.OrdinalIgnoreCase)) return clock.ToString("hh:mm:ss tt");
        if (string.Equals(normalized, "Twelve", StringComparison.OrdinalIgnoreCase))
            return $"{clock:hh:mm:ss}:{frameText} {clock:tt}";
        return $"{at.Hours:00}:{at.Minutes:00}:{at.Seconds:00}:{frameText}";
    }

    /// <summary>The venue timecode position at <paramref name="moment"/> (null = now).</summary>
    public static TimeSpan PositionAt(TimecodeSettings settings, TimecodeClock? clock, DateTimeOffset now, DateTimeOffset? moment = null)
    {
        var target = moment ?? now;
        if (clock is { Running: true }) return clock.PositionAt(target, now);
        var zone = WallClockTimecode.Find(settings.TimeZoneId);
        return WallClockTimecode.Position(zone, target, settings.OffsetSeconds);
    }

    /// <summary>The venue timecode label at <paramref name="moment"/> (null = now).</summary>
    public static string LabelAt(TimecodeSettings settings, TimecodeClock? clock, DateTimeOffset now, DateTimeOffset? moment = null,
        double? fpsOverride = null, string? format = null)
    {
        var fps = Math.Clamp(fpsOverride is { } overrideFps && double.IsFinite(overrideFps) && overrideFps > 0
            ? overrideFps
            : double.IsFinite(settings.Fps) ? settings.Fps : 25, 1, 240);
        return Format(PositionAt(settings, clock, now, moment), fps, format);
    }
}

/// <summary>Decodes MIDI Time Code quarter frames into a timecode position.</summary>
public sealed class MtcDecoder
{
    readonly int[] _pieces = new int[8];
    readonly bool[] _seen = new bool[8];
    int _lastPiece = -1;

    public double Fps { get; private set; } = 25;
    public string Source { get; private set; } = "MTC";

    /// <summary>Feeds one MIDI message. Returns a new position only when a complete frame arrived.</summary>
    public TimeSpan? Feed(int status, int data1, int data2)
    {
        if (status != 0xF1) return null;
        var piece = (data1 >> 4) & 0x07;
        var value = data1 & 0x0F;
        _pieces[piece] = value;
        _seen[piece] = true;
        _lastPiece = piece;
        if (piece != 7 || _seen.Any(seen => !seen)) return null;
        Array.Fill(_seen, false);
        var rate = (_pieces[7] >> 1) & 0x03;
        Fps = rate switch { 0 => 24, 1 => 25, 2 => 29.97, _ => 30 };
        var frame = (_pieces[0] & 0x0F) | ((_pieces[1] & 0x01) << 4);
        var seconds = (_pieces[2] & 0x0F) | ((_pieces[3] & 0x03) << 4);
        var minutes = (_pieces[4] & 0x0F) | ((_pieces[5] & 0x03) << 4);
        var hours = (_pieces[6] & 0x0F) | ((_pieces[7] & 0x01) << 4);
        Source = $"MTC {Fps:0.##}fps";
        // Rate code 2 is 29.97 drop-frame: frame numbers skip 00 and 01 at every minute
        // except each tenth minute, so convert the label to elapsed real time instead of
        // treating it as a plain 30 fps count.
        if (rate == 2)
        {
            var totalMinutes = hours * 60 + minutes;
            var countedFrames = ((hours * 3600L + minutes * 60L + seconds) * 30L) + frame
                - 2L * (totalMinutes - totalMinutes / 10);
            return TimeSpan.FromSeconds(Math.Max(0, countedFrames) * 1001.0 / 30000.0);
        }
        return new TimeSpan(hours, minutes, seconds) + TimeSpan.FromSeconds(frame / Math.Max(1, Fps));
    }
}

/// <summary>Parses the text an external LTC reader sends: HH:MM:SS:FF or HH:MM:SS;FF.</summary>
public static class LtcText
{
    public static TimeSpan? Parse(string? text) => Parse(text, 25);

    /// <summary>
    /// Parses an LTC line at the venue's own frame rate. The frame field runs 0..ceil(fps)-1,
    /// so 240 fps accepts :000–:239 while 25 fps accepts :00–:24. A semicolon at 29.97/30 is
    /// read as drop-frame timecode and converted to elapsed time.
    /// </summary>
    public static TimeSpan? Parse(string? text, double fps)
    {
        var clean = (text ?? "").Trim();
        if (clean.Length == 0) return null;
        var dropFrame = clean.Contains(';');
        var parts = clean.Replace(';', ':').Split(':');
        if (parts.Length != 4) return null;
        if (!int.TryParse(parts[0], out var hours) || !int.TryParse(parts[1], out var minutes)
            || !int.TryParse(parts[2], out var seconds) || !int.TryParse(parts[3], out var frames)) return null;
        var rate = Math.Clamp(double.IsFinite(fps) && fps > 0 ? fps : 25, 1, 240);
        var nominal = Math.Max(1, (int)Math.Ceiling(rate));
        if (hours is < 0 or > 23 || minutes is < 0 or > 59 || seconds is < 0 or > 59
            || frames is < 0 || frames >= nominal) return null;
        var totalMinutes = hours * 60 + minutes;
        var totalFrames = ((hours * 3600L + minutes * 60L + seconds) * nominal) + frames;
        if (dropFrame && nominal == 30)
            totalFrames -= 2L * (totalMinutes - totalMinutes / 10);
        if (totalFrames < 0) return null;
        return TimeSpan.FromSeconds(totalFrames / rate);
    }
}

/// <summary>What the local integration API exposes and how destructive each command is.</summary>
public sealed record VenueCommandInfo(string Id, string Label, string Arguments, bool Destructive);

public sealed class IntegrationSettings
{
    public bool Enabled { get; set; }
    public int Port { get; set; } = 8790;
    public string Token { get; set; } = "";
    public bool AllowRemoteCues { get; set; } = true;
    public bool AllowTakeover { get; set; }
    public bool AllowEmergency { get; set; }

    public void Normalize()
    {
        Port = Math.Clamp(Port, 1024, 65535);
        Token = (Token ?? "").Trim();
        if (Token.Length > 120) Token = Token[..120];
    }
}

public static class VenueCommands
{
    public static IReadOnlyList<VenueCommandInfo> All { get; } =
    [
        new("status", "Read the venue state", "", false),
        new("priority", "Read the active priority", "", false),
        new("moment", "Fire a saved moment", "moment id", false),
        new("send", "Send one device value", "device id, value", false),
        new("takeover", "Take a zone", "zone id", true),
        new("release", "Release the takeover", "", true),
        new("emergency", "Fire the emergency preset", "preset id", true),
        new("clear-emergency", "Release every screen", "", true)
    ];
}

/// <summary>Wire encoders. Pure functions so packet layout is testable without hardware.</summary>
public static class ControlPackets
{
    public static byte[] Osc(string address, double value)
    {
        var path = OscString(string.IsNullOrWhiteSpace(address) ? "/scoreplus" : address);
        var type = OscString(",f");
        var number = new byte[4];
        BinaryPrimitives.WriteSingleBigEndian(number, (float)value);
        return [.. path, .. type, .. number];
    }

    static byte[] OscString(string text)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        var length = (bytes.Length / 4 + 1) * 4;
        var padded = new byte[length];
        Buffer.BlockCopy(bytes, 0, padded, 0, bytes.Length);
        return padded;
    }

    /// <summary>One Art-Net DMX universe. <paramref name="channels"/> is 1–512 values, channel 1 first.</summary>
    public static byte[] ArtDmx(int universe, IReadOnlyList<byte> channels, byte sequence = 0)
    {
        universe = Math.Clamp(universe, 0, 32767);
        var length = Math.Clamp(channels.Count, 1, 512);
        var packet = new byte[18 + length];
        Encoding.ASCII.GetBytes("Art-Net\0").CopyTo(packet, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(8), 0x5000);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(10), 14);
        packet[12] = sequence;
        packet[13] = 0;
        packet[14] = (byte)(universe >> 8);
        packet[15] = (byte)universe;
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(16), (ushort)length);
        for (var index = 0; index < length; index++) packet[18 + index] = channels[index];
        return packet;
    }

    /// <summary>E1.31 (sACN) data packet. Total 638 bytes: header 125, start code, 512 slots.</summary>
    public static byte[] Sacn(int universe, IReadOnlyList<byte> channels, Guid cid, byte sequence = 0, byte priority = 100)
    {
        universe = Math.Clamp(universe, 0, 63999);
        var packet = new byte[638];
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(0), 0x0010);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), 0x0000);
        Encoding.ASCII.GetBytes("ASC-E1.17\0\0\0").CopyTo(packet, 4);
        // Every layer's length counts from its own first octet to the end of the packet.
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(16), 0x7000 | (ushort)(638 - 16));
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(18), 0x00000004);
        cid.ToByteArray().CopyTo(packet, 22);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(38), 0x7000 | (ushort)(638 - 38));
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(40), 0x00000002);
        Encoding.ASCII.GetBytes("ScorePlus").CopyTo(packet, 44);
        packet[108] = Math.Clamp(priority, (byte)0, (byte)200);
        packet[111] = sequence;
        packet[112] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(113), (ushort)universe);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(115), 0x7000 | (ushort)(638 - 115));
        packet[117] = 0x02;
        packet[118] = 0xA1;
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(119), 0);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(121), 1);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(123), 513);
        packet[125] = 0;
        for (var index = 0; index < 512; index++)
            packet[126 + index] = index < channels.Count ? channels[index] : (byte)0;
        return packet;
    }

    /// <summary>Enttec DMX USB Pro "send DMX" message: 0x7E, label 6, 16-bit length, start code,
    /// 512 slots and 0xE7. This is the protocol used by the Pro and Pro Mk2 interfaces.</summary>
    public static byte[] EnttecDmxUsbPro(IReadOnlyList<byte> channels)
    {
        var packet = new byte[4 + 1 + 512 + 1];
        packet[0] = 0x7E;
        packet[1] = 6;
        var length = 1 + 512;
        packet[2] = (byte)(length & 0xFF);
        packet[3] = (byte)((length >> 8) & 0xFF);
        packet[4] = 0; // start code
        for (var index = 0; index < 512; index++)
            packet[5 + index] = index < channels.Count ? channels[index] : (byte)0;
        packet[^1] = 0xE7;
        return packet;
    }

    /// <summary>Art-Net ArtPoll: asks every node on the network to send an ArtPollReply.</summary>
    public static byte[] ArtPoll()
    {
        var packet = new byte[14];
        Encoding.ASCII.GetBytes("Art-Net\0").CopyTo(packet, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(8), 0x2000);
        packet[10] = 0;  // protocol version high
        packet[11] = 14; // protocol version low
        packet[12] = 0x02; // send ArtPollReply whenever node conditions change
        packet[13] = 0;
        return packet;
    }

    /// <summary>Note-on (or note-off at zero) and controller-change messages, channel 1–16.</summary>
    public static byte[] MidiNote(int note, int velocity, int channel = 1) =>
    [ (byte)(0x90 | (Math.Clamp(channel, 1, 16) - 1)), (byte)Math.Clamp(note, 0, 127), (byte)Math.Clamp(velocity, 0, 127) ];

    public static byte[] MidiController(int controller, int value, int channel = 1) =>
    [ (byte)(0xB0 | (Math.Clamp(channel, 1, 16) - 1)), (byte)Math.Clamp(controller, 0, 127), (byte)Math.Clamp(value, 0, 127) ];

    public static string Html(string? message) =>
        System.Net.WebUtility.HtmlEncode(message ?? "");
}

/// <summary>Lighting maths shared by the runtime and the preview strip.</summary>
public static class LightingMath
{
    /// <summary>The look's level at a moment after it started: fade in, hold or chase.</summary>
    public static double LevelAt(LightingCue cue, double seconds)
    {
        if (!cue.Enabled) return 0;
        var at = Math.Max(0, seconds);
        var fade = Math.Max(0, cue.FadeSeconds);
        var baseLevel = Math.Clamp(cue.Intensity, 0, 1);
        // A zero fade is a snap, not a one-millisecond ramp: the first DMX frame must already be
        // at full level or a cue fired on a GO lands dim.
        if (fade > 0.0001 && at < fade) return baseLevel * (at / fade);
        if (cue.IsChase)
        {
            var span = Math.Max(0.05, cue.ChaseSeconds);
            var phase = ((at - fade) % span) / span;
            return baseLevel * (0.55 + 0.45 * Math.Abs(Math.Sin(phase * Math.PI * 2)));
        }
        if (cue.HoldSeconds > 0 && at >= fade + cue.HoldSeconds) return 0;
        if (cue.IsStrobe)
        {
            var span = 1.0 / Math.Max(0.05, cue.StrobeHz);
            return ((at - fade) % span) < span * 0.55 ? baseLevel : 0;
        }
        return baseLevel;
    }

    /// <summary>The DMX slots a cue writes for its fixture at a moment.</summary>
    public static byte[] Channels(LightingCue cue, LightingFixture fixture, double seconds)
    {
        var level = LevelAt(cue, seconds);
        var scale = Math.Clamp(level, 0, 1);
        byte C(int value) => (byte)Math.Clamp((int)Math.Round(Math.Clamp(value, 0, 255) * scale), 0, 255);
        var dimmer = C(255);
        return fixture.Profile switch
        {
            LightingProfile.Dimmer => [dimmer],
            LightingProfile.Rgb => [C(cue.Red), C(cue.Green), C(cue.Blue)],
            LightingProfile.Rgba => [C(cue.Red), C(cue.Green), C(cue.Blue), C(cue.White)],
            LightingProfile.MovingHead =>
                [dimmer, C(cue.Red), C(cue.Green), C(cue.Blue), (byte)cue.Pan, (byte)cue.Tilt],
            _ => fixture.Channels switch
            {
                1 => [dimmer],
                3 => [C(cue.Red), C(cue.Green), C(cue.Blue)],
                _ => [C(cue.Red), C(cue.Green), C(cue.Blue), C(cue.White)]
            }
        };
    }
}

/// <summary>Reads a fixture's DMX channels into a 512-slot universe.</summary>
public static class DmxUniverse
{
    public static void Write(byte[] universe, LightingFixture fixture, byte[] values)
    {
        if (universe.Length < 512) return;
        var start = Math.Clamp(fixture.StartChannel - 1, 0, 511);
        for (var index = 0; index < values.Length && start + index < 512; index++)
            universe[start + index] = values[index];
    }
}