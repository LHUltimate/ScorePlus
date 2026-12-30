using System.IO;
using System.Text.Json.Serialization;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// One clip in the operator's media library. <see cref="Tag"/> is the source routing bucket
/// (a video element only shows clips assigned to its source; legacy saves call this a tag) and
/// <see cref="Folder"/> is purely for organising the library. <see cref="Loop"/> restarts the clip when it ends.
/// <see cref="Volume"/> and <see cref="AudioDevice"/> are per-clip audio, so an anthem can play
/// quietly on the arena speakers while an ad plays at full level on the broadcast feed.
/// A live camera is simply another media entry (its path is <c>camera:0</c>), so it routes by tag
/// and shows in a scorebug video element exactly like a file does.
/// </summary>
public sealed record MediaEntry(
    string Path,
    string Tag = MediaLibrary.DefaultTag,
    string Folder = "",
    bool Loop = false,
    double Volume = 1,
    string? AudioDevice = null,
    string? Name = null,
    int? CameraDevice = null,
    int? MicrophoneDevice = null,
    bool SpeakerMuted = false,
    string Source = "")
{
    /// <summary>A camera or microphone with no name of its own is labelled with the device it uses,
    /// so the dock says "icspring camera" rather than "Live camera 1".</summary>
    public string Label => !string.IsNullOrWhiteSpace(Name)
        ? Name.Trim()
        : IsCamera ? CameraFeed.CameraName(CameraIndex)
        : IsMicrophone ? MicrophoneFeed.MicrophoneName(MicrophoneIndex)
        : IsSpeaker ? $"Speaker {(MediaLibrary.SpeakerIndex(Path) ?? 0) + 1}"
        : IsScreen ? ScreenFeed.ScreenName(ScreenIndex)
        : System.IO.Path.GetFileName(Path);

    // WPF shows ToString() for a closed ComboBox item even with DisplayMemberPath set. Without
    // this, the Replay Booth's CLIPS picker printed the record dump instead of the clip label.
    public override string ToString() => Label;
    public bool IsCamera => MediaLibrary.CameraIndex(Path) is not null;
    /// <summary>A live microphone item: captured from a device, with no file and no picture.</summary>
    public bool IsMicrophone => MediaLibrary.MicrophoneIndex(Path) is not null;
    /// <summary>A desktop as a media piece: a monitor captured and embedded like a camera.</summary>
    public bool IsScreen => MediaLibrary.ScreenIndex(Path) is not null;
    /// <summary>Which monitor a screen item captures.</summary>
    public int ScreenIndex => MediaLibrary.ScreenIndex(Path) ?? 0;
    /// <summary>An output-bus item: it names a speaker and carries that bus's level.</summary>
    public bool IsSpeaker => MediaLibrary.SpeakerIndex(Path) is not null;
    /// <summary>Which capture device this camera item routes to; an override beats the path's index.</summary>
    public int CameraIndex => CameraDevice ?? MediaLibrary.CameraIndex(Path) ?? 0;
    /// <summary>Which microphone this item listens to.</summary>
    public int MicrophoneIndex => MicrophoneDevice ?? MediaLibrary.MicrophoneIndex(Path) ?? 0;
    public bool IsVideo => IsCamera || IsScreen || (!IsMicrophone && MediaLibrary.IsVideoFile(Path));
    /// <summary>An audio file that the clip server can play through its own decoder.</summary>
    public bool IsAudio => !IsVideo && !IsImage && !IsMicrophone && !IsSpeaker;
    /// <summary>A still picture from a player's media list. It is shown as a tile, not played on the transport.</summary>
    public bool IsImage => !IsCamera && !IsScreen && !IsMicrophone && !IsSpeaker && MediaLibrary.IsImageFile(Path);
    /// <summary>Where this entry came from. "Roster" items are rebuilt from player assignments and are not saved in the media library.</summary>
    public bool IsPlayerMedia => string.Equals(Source, "Roster", StringComparison.OrdinalIgnoreCase);

    /// <summary>Every source this item carries. The legacy tag field accepts a comma-separated
    /// list, so one clip can serve several video boxes at once (for example "Ads, Highlights").</summary>
    public IReadOnlyList<string> TagList => MediaLibrary.SplitTags(Tag);
    /// <summary>The full-display master channel this clip belongs to (MASTER A / MASTER B), or empty.</summary>
    public string MasterTag => MediaLibrary.MasterTagIn(Tag);
    public bool HasMasterTag(string? master) =>
        MasterTag.Length > 0 && string.Equals(MasterTag, MediaLibrary.CanonicalMasterTag(master), StringComparison.OrdinalIgnoreCase);
    /// <summary>True for a MASTER A / MASTER B video that fills the display without a layout box.</summary>
    public bool IsMasterVideo => IsVideo && MasterTag.Length > 0;
    public string KindLabel => IsCamera ? "LIVE" : IsScreen ? "SCREEN" : IsMicrophone ? "MIC" : IsSpeaker ? "SPEAKER" : IsImage ? "IMAGE" : IsVideo ? "VIDEO" : "AUDIO";
    public string FolderLabel => string.IsNullOrWhiteSpace(Folder) ? MediaLibrary.RootFolderLabel : Folder;
    public string TagAndFolder => string.IsNullOrWhiteSpace(Folder) ? Tag : $"{Tag} · {Folder}";
    /// <summary>The source assigned to this item (legacy Tag property is kept for saved shows).</summary>
    [JsonIgnore]
    public string SourceName => Tag;

    /// <summary>How a cut from the previous clip or camera arrives: Cut, Fade, Slide or Zoom.</summary>
    public string Transition { get; init; } = "Cut";

    /// <summary>How long the switch animation runs, in seconds (0–5).</summary>
    public double TransitionSeconds { get; init; } = MediaLibrary.DefaultTransitionSeconds;

    /// <summary>Identifies one instant replay cue. Zero for library media; a replay gets a new
    /// value each time it is opened so switching between two replays of the same recording still
    /// runs the incoming switch animation.</summary>
    public int ReplayCue { get; init; }

    /// <summary>
    /// A video that plays as this cue's hand-over. The replay is already underneath it, so the clip
    /// is a video switch rather than a second picture: it covers the box until it ends or until
    /// <see cref="SwitchVideoCutSeconds"/> reveals the replay.
    /// </summary>
    public string? SwitchVideoPath { get; init; }

    /// <summary>Seconds the switch video covers the incoming picture. Zero plays the clip to its end.</summary>
    public double SwitchVideoCutSeconds { get; init; }

    /// <summary>Where in the switch video the hand-over starts, in seconds. Zero starts at the top.</summary>
    public double SwitchVideoStartSeconds { get; init; }

    /// <summary>Chroma keys that paint keyed colors out of the switch video while it covers the picture.</summary>
    public List<ChromaKeySpec> SwitchVideoChromaKeys { get; init; } = [];

    /// <summary>
    /// For a camera: the microphone item that captures its sound. A camera carries no audio of its
    /// own, so naming its microphone is what lets a multiview tile draw a sound bar beside it.
    /// </summary>
    public string? MicrophoneLink { get; init; }

    /// <summary>0–100, as shown on the dock's knob.</summary>
    public int VolumePercent => (int)Math.Round(Math.Clamp(Volume, 0, 1) * 100);

    /// <summary>The replay desk's rating, 1–5. Zero means this is not a saved replay.</summary>
    public int ReplayRating { get; init; }

    /// <summary>Searchable replay tags, stored as one comma-separated field so the file stays readable.</summary>
    public string ReplayTags { get; init; } = "";

    /// <summary>The game clock and period at the marked in-point.</summary>
    public string ReplayClock { get; init; } = "";
    public string ReplayPeriod { get; init; } = "";
    public string ReplayScore { get; init; } = "";

    [JsonIgnore]
    public string ReplayBadge => ReplayRating <= 0 ? "" : $"★{ReplayRating}";

    [JsonIgnore]
    public string SearchLabel => string.Join(" · ", new[]
    {
        Label,
        ReplayRating > 0 ? $"{new string('★', Math.Clamp(ReplayRating, 1, 5))}" : "",
        ReplayTags,
        ReplayClock,
        ReplayPeriod
    }.Where(part => !string.IsNullOrWhiteSpace(part)));

    public string AudioLabel => string.IsNullOrWhiteSpace(AudioDevice) ? "Default output" : AudioDevice;

    /// <summary>A speaker bus is on air until it is muted from a quick-media button or its own bus control.</summary>
    public bool IsSpeakerOnAir => IsSpeaker && !SpeakerMuted;
}

/// <summary>A named, ordered set of clips that plays one after another.</summary>
public sealed class MediaPlaylist
{
    public string Name { get; set; } = "Playlist";
    public List<string> Paths { get; set; } = [];

    /// <summary>Start again at the first clip when the last one ends.</summary>
    public bool Loop { get; set; }

    public int Count => Paths.Count;
}

public static class MediaLibrary
{
    public const string DefaultTag = "General";

    /// <summary>A video element tagged GLOBAL plays whatever is cued, whatever tag it carries.</summary>
    public const string AnyTag = "GLOBAL";

    /// <summary>The old catch-all tag. Layouts saved before the rename still carry it.</summary>
    public const string LegacyAnyTag = "ANY";

    /// <summary>The tag an instant replay carries unless the operator names another one.</summary>
    public const string ReplayTagName = "REPLAY";

    /// <summary>Clips with no folder still need a name in the filter list.</summary>
    public const string RootFolderLabel = "Unfiled";

    /// <summary>Where a camera source's path lives. <c>camera:0</c> is the first capture device.</summary>
    public const string CameraPrefix = "camera:";

    /// <summary>Where a microphone source's path lives. <c>mic:0</c> is the first capture device.</summary>
    public const string MicrophonePrefix = "mic:";

    /// <summary>Where an output-bus item's path lives. <c>speaker:0</c> is the first render device.</summary>
    public const string SpeakerPrefix = "speaker:";

    /// <summary>Where a screen source's path lives. <c>screen:0</c> is the first monitor.</summary>
    public const string ScreenPrefix = "screen:";

    public static string ScreenPath(int index) => $"{ScreenPrefix}{Math.Max(0, index)}";

    /// <summary>The monitor number behind a screen path, or null for another media item.</summary>
    public static int? ScreenIndex(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !path.StartsWith(ScreenPrefix, StringComparison.OrdinalIgnoreCase)) return null;
        return int.TryParse(path[ScreenPrefix.Length..], out var index) ? index : 0;
    }

    /// <summary>Full-display video tags: a clip carrying one fills the whole display with no box.</summary>
    public const string MasterATag = "MASTER A";
    public const string MasterBTag = "MASTER B";

    /// <summary>Every full-display master channel, in base layer order.</summary>
    public static readonly string[] MasterTags = [MasterATag, MasterBTag];

    public static readonly string[] SuggestedTags = [AnyTag, ReplayTagName, "General", "Ads", "Highlights", "Music", "Anthem", "Sponsors", "Camera", "Microphone", MasterATag, MasterBTag];

    /// <summary>Named sources are the old routing tags, now switched to by the PGM bus.</summary>
    public static readonly string[] SuggestedSources = SuggestedTags;
    public const string DefaultSource = DefaultTag;

    /// <summary>True for either spelling of the catch-all tag.</summary>
    public static bool IsAnyTag(string? tag)
    {
        var trimmed = (tag ?? "").Trim();
        return string.Equals(trimmed, AnyTag, StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, LegacyAnyTag, StringComparison.OrdinalIgnoreCase);
    }

    public static readonly string[] TransitionOptions = ["Cut", "Fade", "Slide", "Zoom", "CrossFade", "DoorOpen", "DoorClose", "Flip", "Wipe"];

    /// <summary>The switch time used by a clip or camera until the operator changes it.</summary>
    public const double DefaultTransitionSeconds = 0.45;

    public static string NormalizeTransition(string? value) => (value ?? "").Trim().ToLowerInvariant().Replace("-", " ")
        .Replace("_", " ").Replace("  ", " ") switch
    {
        "fade" or "dissolve" => "Fade",
        "slide" => "Slide",
        "zoom" => "Zoom",
        "crossfade" or "cross fade" or "crossdissolve" or "cross dissolve" => "CrossFade",
        "dooropen" or "door open" or "dooropening" or "door opening" or "doors open" or "doors opening" => "DoorOpen",
        "doorclose" or "door close" or "doorclosing" or "door closing" or "doors close" or "doors closing" => "DoorClose",
        "flip" or "flipcard" or "flip card" => "Flip",
        "wipe" or "wipeleft" or "wipe right" or "wiperight" or "wipe left" => "Wipe",
        _ => "Cut"
    };

    /// <summary>Clamps a switch duration to the same range the dock offers.</summary>
    public static double NormalizeTransitionSeconds(double seconds) =>
        double.IsFinite(seconds) ? Math.Clamp(seconds, 0, 5) : DefaultTransitionSeconds;

    public static bool IsVideoFile(string path) => Path.GetExtension(path).ToLowerInvariant() is ".mp4" or ".mov" or ".mkv" or ".webm" or ".avi" or ".m4v";

    public static bool IsImageFile(string path) => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp";

    public static string CameraPath(int index) => $"{CameraPrefix}{Math.Max(0, index)}";

    /// <summary>The capture device number behind a camera path, or null for a real file.</summary>
    public static int? CameraIndex(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !path.StartsWith(CameraPrefix, StringComparison.OrdinalIgnoreCase)) return null;
        return int.TryParse(path[CameraPrefix.Length..], out var index) ? index : 0;
    }

    public static string MicrophonePath(int index) => $"{MicrophonePrefix}{Math.Max(0, index)}";

    public static string SpeakerPath(int index) => $"{SpeakerPrefix}{Math.Max(0, index)}";

    /// <summary>The render-device number behind a speaker path, or null for another media item.</summary>
    public static int? SpeakerIndex(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !path.StartsWith(SpeakerPrefix, StringComparison.OrdinalIgnoreCase)) return null;
        return int.TryParse(path[SpeakerPrefix.Length..], out var index) ? index : 0;
    }

    /// <summary>The capture device number behind a microphone path, or null for a real file.</summary>
    public static int? MicrophoneIndex(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !path.StartsWith(MicrophonePrefix, StringComparison.OrdinalIgnoreCase)) return null;
        return int.TryParse(path[MicrophonePrefix.Length..], out var index) ? index : 0;
    }

    /// <summary>
    /// The canonical form of a full-display master tag, or empty when the text is not one. Spacing
    /// and case are forgiving so "master a", "MASTER  A" and "Master A" all reach MASTER A.
    /// </summary>
    public static string CanonicalMasterTag(string? tag)
    {
        var text = string.Join(" ", (tag ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (text.Equals(MasterATag, StringComparison.OrdinalIgnoreCase)
            || text.Replace("-", " ").Replace("_", " ").Equals(MasterATag, StringComparison.OrdinalIgnoreCase)
            || text.Replace("-", " ").Replace("_", " ").Equals(MasterATag.Replace(" ", ""), StringComparison.OrdinalIgnoreCase))
            return MasterATag;
        if (text.Equals(MasterBTag, StringComparison.OrdinalIgnoreCase)
            || text.Replace("-", " ").Replace("_", " ").Equals(MasterBTag, StringComparison.OrdinalIgnoreCase)
            || text.Replace("-", " ").Replace("_", " ").Equals(MasterBTag.Replace(" ", ""), StringComparison.OrdinalIgnoreCase))
            return MasterBTag;
        return "";
    }

    /// <summary>True when the text names MASTER A or MASTER B, alone or in a comma list.</summary>
    public static bool IsMasterTag(string? tag) => MasterTagIn(tag).Length > 0;

    /// <summary>The master channel a possibly multi-tag field belongs to, or empty.</summary>
    public static string MasterTagIn(string? tag)
    {
        foreach (var part in (tag ?? "").Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (CanonicalMasterTag(part) is { Length: > 0 } master) return master;
        return "";
    }

    public static string NormalizeTag(string? tag)
    {
        // A tag field may hold one tag or a comma/semicolon-separated list. Canonical spacing and
        // case-insensitive de-duplication keep routing predictable while the field stays readable.
        // MASTER A / MASTER B always come back in their canonical full-display spelling.
        var parts = (tag ?? "").Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => CanonicalMasterTag(part) is { Length: > 0 } master ? master : part)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return parts.Length == 0 ? DefaultTag : string.Join(", ", parts);
    }

    /// <summary>Splits a tag field into individual tags. Comma and semicolon both separate, and a
    /// blank field is the General tag. Duplicates are removed case-insensitively.</summary>
    public static IReadOnlyList<string> SplitTags(string? tag)
    {
        var parts = (tag ?? "").Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return [DefaultTag];
        return parts.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>True when any of the clip's tags is GLOBAL/ANY.</summary>
    public static bool IsAnyTagList(string? tag) => SplitTags(tag).Any(IsAnyTag);

    /// <summary>
    /// The live camera list after cueing another camera. A camera replaces the one already on air
    /// with the same tag; cameras carrying other tags stay live, so a wide and a tight shot can
    /// share the screen. Re-cueing the same path refreshes its record instead of adding it twice.
    /// </summary>
    public static IReadOnlyList<MediaEntry> CueCamera(IEnumerable<MediaEntry> onAir, MediaEntry incoming)
    {
        var tag = NormalizeTag(incoming.Tag);
        var next = onAir.Where(camera => camera.IsCamera
                && !string.Equals(camera.Path, incoming.Path, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(NormalizeTag(camera.Tag), tag, StringComparison.OrdinalIgnoreCase))
            .ToList();
        next.Add(incoming);
        return next;
    }

    /// <summary>An empty folder means "unfiled"; anything else is a path like Ads/2026.</summary>
    public static string NormalizeFolder(string? folder) => (folder ?? "").Trim().Replace('\\', '/').Trim('/');

    /// <summary>Every folder in use, sorted, with the unfiled bucket last.</summary>
    public static IReadOnlyList<string> Folders(IEnumerable<MediaEntry> entries) =>
        entries.Select(e => NormalizeFolder(e.Folder)).Where(f => f.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>Moves a clip into a source (legacy tag field), in place, and returns the updated entry.</summary>
    public static MediaEntry? Retag(IList<MediaEntry> library, MediaEntry selected, string? tag)
    {
        var index = library.IndexOf(selected);
        if (index < 0) return null;
        var updated = selected with { Tag = NormalizeTag(tag) };
        library[index] = updated;
        return updated;
    }

    /// <summary>Moves a clip into a folder, in place, and returns the updated entry.</summary>
    public static MediaEntry? MoveToFolder(IList<MediaEntry> library, MediaEntry selected, string? folder)
    {
        var index = library.IndexOf(selected);
        if (index < 0) return null;
        var updated = selected with { Folder = NormalizeFolder(folder) };
        library[index] = updated;
        return updated;
    }

    /// <summary>Renames any library item, so a show can call a camera "Tight" or a clip "Open".</summary>
    public static MediaEntry? Rename(IList<MediaEntry> library, MediaEntry selected, string? name) =>
        SetName(library, selected, name);

    /// <summary>Renames a camera item, so a show can call it "Tight" or "Wide" rather than Camera 2.</summary>
    public static MediaEntry? SetName(IList<MediaEntry> library, MediaEntry selected, string? name)
    {
        var index = library.IndexOf(selected);
        if (index < 0) return null;
        var trimmed = (name ?? "").Trim();
        var updated = selected with { Name = trimmed.Length == 0 ? null : trimmed };
        library[index] = updated;
        return updated;
    }

    /// <summary>Names the microphone that belongs to a camera, or clears it.</summary>
    public static MediaEntry? SetMicrophoneLink(IList<MediaEntry> library, MediaEntry selected, string? microphonePath)
    {
        var index = library.IndexOf(selected);
        if (index < 0) return null;
        var trimmed = (microphonePath ?? "").Trim();
        var updated = selected with { MicrophoneLink = trimmed.Length == 0 ? null : trimmed };
        library[index] = updated;
        return updated;
    }

    /// <summary>Points a camera item at a different capture device.</summary>
    public static MediaEntry? SetMicrophoneDevice(IList<MediaEntry> library, MediaEntry selected, int device)
    {
        var index = library.IndexOf(selected);
        if (index < 0) return null;
        var updated = selected with { MicrophoneDevice = Math.Max(0, device) };
        library[index] = updated;
        return updated;
    }

    public static MediaEntry? SetCameraDevice(IList<MediaEntry> library, MediaEntry selected, int device)
    {
        var index = library.IndexOf(selected);
        if (index < 0) return null;
        var updated = selected with { CameraDevice = Math.Max(0, device) };
        library[index] = updated;
        return updated;
    }

    /// <summary>Points a screen item at another monitor, in place. The path carries the monitor.</summary>
    public static MediaEntry? SetScreenMonitor(IList<MediaEntry> library, MediaEntry selected, int monitor)
    {
        var index = library.IndexOf(selected);
        if (index < 0) return null;
        var updated = selected with { Path = ScreenPath(Math.Max(0, monitor)) };
        library[index] = updated;
        return updated;
    }

    /// <summary>Flips the clip's own loop flag, in place.</summary>
    public static MediaEntry? SetLoop(IList<MediaEntry> library, MediaEntry selected, bool loop)
    {
        var index = library.IndexOf(selected);
        if (index < 0) return null;
        var updated = selected with { Loop = loop };
        library[index] = updated;
        return updated;
    }

    /// <summary>Sets this clip's own output level, in place. 0–1.</summary>
    public static MediaEntry? SetVolume(IList<MediaEntry> library, MediaEntry selected, double volume)
    {
        var index = library.IndexOf(selected);
        if (index < 0) return null;
        var updated = selected with { Volume = Math.Clamp(double.IsFinite(volume) ? volume : 1, 0, 1) };
        library[index] = updated;
        return updated;
    }

    /// <summary>Sends this clip to one speaker (a WASAPI render device id), or back to the default.</summary>
    public static MediaEntry? SetAudioDevice(IList<MediaEntry> library, MediaEntry selected, string? device)
    {
        var index = library.IndexOf(selected);
        if (index < 0) return null;
        var updated = selected with { AudioDevice = string.IsNullOrWhiteSpace(device) ? null : device.Trim() };
        library[index] = updated;
        return updated;
    }

    /// <summary>Turns a speaker bus on or off without losing its level.</summary>
    public static MediaEntry? SetSpeakerMuted(IList<MediaEntry> library, MediaEntry selected, bool muted)
    {
        var index = library.IndexOf(selected);
        if (index < 0) return null;
        var updated = selected with { SpeakerMuted = muted };
        library[index] = updated;
        return updated;
    }

    /// <summary>Normalizes a source name the same way legacy routing tags were normalized.</summary>
    public static string NormalizeSource(string? source) => NormalizeTag(source);

    /// <summary>True when a scorebug video source box should show a clip assigned to this source.</summary>
    public static bool SourceMatches(string? elementSource, string clipSource) => TagMatches(elementSource, clipSource);

    /// <summary>True when a scorebug element with this tag should show this clip. GLOBAL and blank match everything.</summary>
    public static bool TagMatches(string? elementTag, string clipTag)
    {
        // Full-display master tags are their own channel: MASTER A only shows clips tagged MASTER A,
        // and a master clip is never repeated inside an ordinary or GLOBAL video box.
        var wantedMaster = MasterTagIn(elementTag);
        var clipMaster = MasterTagIn(clipTag);
        if (wantedMaster.Length > 0)
            return string.Equals(clipMaster, wantedMaster, StringComparison.OrdinalIgnoreCase)
                || SplitTags(clipTag).Any(tag =>
                    string.Equals(CanonicalMasterTag(tag), wantedMaster, StringComparison.OrdinalIgnoreCase));
        if (clipMaster.Length > 0) return false;
        if (string.IsNullOrWhiteSpace(elementTag)) return true;
        if (IsAnyTag(elementTag)) return true;
        // A media item may carry several tags. It matches when any one of them matches the video
        // box's tag, and a GLOBAL tag on the item matches every box.
        var wanted = NormalizeTag(elementTag);
        return SplitTags(clipTag).Any(tag => CanonicalMasterTag(tag).Length == 0
            && (IsAnyTag(tag) || string.Equals(NormalizeTag(tag), wanted, StringComparison.OrdinalIgnoreCase)));
    }
}

/// <summary>
/// The clip currently cued to air. Scorebug video elements subscribe and only show it when their
/// own tag matches, so an ad element never displays the highlight reel and vice versa.
/// </summary>
public sealed class MediaPlayback
{
    public MediaEntry? NowPlaying { get; private set; }

    /// <summary>The image on air as a full-frame still, or null. Images are not tagged video cues:
    /// they cover the whole display until stopped, cleared or replaced by another cue.</summary>
    public MediaEntry? OnAirImage => NowPlaying is { IsImage: true } ? NowPlaying : null;

    /// <summary>The frame-anchored drawing that belongs to the clip or replay on this playback.</summary>
    public AnnotationDocument? CurrentAnnotations { get; private set; }

    /// <summary>The clip path the current annotation document was loaded for.</summary>
    public string AnnotationClipPath { get; private set; } = "";

    /// <summary>The frame rate the annotation frames are counted in.</summary>
    public double AnnotationFrameRate { get; private set; } = 60;

    /// <summary>Publishes or clears the saved telestration for the current clip without restarting playback.</summary>
    public void SetCurrentAnnotations(AnnotationDocument? document, string? clipPath = null, double frameRate = 60)
    {
        if (document is not null) document.Normalize();
        var resolved = (clipPath ?? "").Trim();
        var changed = !ReferenceEquals(CurrentAnnotations, document)
            || !string.Equals(AnnotationClipPath, resolved, StringComparison.OrdinalIgnoreCase)
            || Math.Abs(AnnotationFrameRate - (frameRate > 0 ? frameRate : 60)) > 0.001;
        CurrentAnnotations = document;
        AnnotationClipPath = resolved;
        AnnotationFrameRate = frameRate > 0 && double.IsFinite(frameRate) ? frameRate : 60;
        if (changed) Changed?.Invoke();
    }

    /// <summary>
    /// The decoded pictures of the clip being replayed, shared by every surface that shows it. A
    /// replay is frames, not a media file: the recorded clips are MJPG AVI, which a MediaElement
    /// renders as one still frame. Null only before the session attaches its decoder.
    /// </summary>
    public ReplayFeed? ReplayFrames { get; private set; }

    /// <summary>Decoded frames for a replay the operator is preparing while another replay stays
    /// on air. Preview surfaces use these; audience surfaces keep using <see cref="ReplayFrames"/>.</summary>
    public ReplayFeed? PreviewReplayFrames { get; private set; }

    public void AttachReplay(ReplayFeed feed)
    {
        ReplayFrames = feed;
        PreviewReplayFrames = feed;
    }

    /// <summary>Points only the previews at a separate decoder, leaving the audience feed alone.</summary>
    public void AttachPreviewReplay(ReplayFeed? feed) => PreviewReplayFrames = feed;

    /// <summary>The item highlighted once in the media dock. Previews show it before anything is
    /// put on air, which is what makes the green outline a true preview of the next click.</summary>
    MediaEntry? _previewEntry;
    public MediaEntry? PreviewEntry => _previewEntry;

    public void SetPreview(MediaEntry? entry)
    {
        if (ReferenceEquals(_previewEntry, entry)) return;
        if (_previewEntry is not null && entry is not null && SameCue(_previewEntry, entry)) return;
        _previewEntry = entry;
        Changed?.Invoke();
    }

    /// <summary>The decoder that should feed this surface. A staged replay is preview-only even
    /// when an older replay is still on air.</summary>
    public ReplayFeed? ReplayFramesFor(bool preview) => preview && _staged is not null ? PreviewReplayFrames : ReplayFrames;

    // A show can carry several live cameras at once — wide, tight, bench — and each scorebug video
    // element picks the one whose tag it watches. Files still travel through NowPlaying.
    readonly List<MediaEntry> _liveCameras = [];

    // Files stay live by tag. A new clip only replaces the clip with the same tag, so an ad,
    // a highlight reel and a lower-third can be on air together.
    readonly List<MediaEntry> _activeFiles = [];

    public IReadOnlyList<MediaEntry> ActiveFiles => _activeFiles;

    public IReadOnlyList<MediaEntry> LiveCameras => _liveCameras;

    /// <summary>The live cameras on air, so a video element tagged for one still finds it.</summary>
    public void SetLiveCameras(IEnumerable<MediaEntry> cameras)
    {
        // Normalise here too, not only in MediaSession: a camera list arriving from any caller
        // must never contain two cameras fighting over the same tag.
        var next = new List<MediaEntry>();
        foreach (var camera in cameras.Where(candidate => candidate.IsCamera))
            next = MediaLibrary.CueCamera(next, camera).ToList();
        _liveCameras.Clear();
        _liveCameras.AddRange(next);
        Changed?.Invoke();
    }

    // A replay the operator has opened but not started. Only previews see it; the audience keeps
    // the live cue until Start replay promotes it.
    MediaEntry? _staged;

    /// <summary>True while a replay is waiting in the preview, not yet on air.</summary>
    public bool HasStaged => _staged is not null;

    /// <summary>True once Start replay has promoted the staged replay. Only then does a file cue
    /// outrank a live camera; ordinary clips and several cameras can still coexist by tag.</summary>
    public bool ReplayOnAir { get; private set; }

    // Play state is kept per cue, not for the whole show. One shared flag meant that taking a
    // camera reported "playing" for everything, so a video the operator had paused resumed on the
    // program preview. The audience output does not follow this flag, which is why only the preview
    // was wrong and why Stream Studio showed different pictures.
    readonly Dictionary<string,bool> _cuePlaying = new(StringComparer.OrdinalIgnoreCase);

    static string PlayingKey(MediaEntry entry) =>
        $"{MediaLibrary.NormalizeTag(entry.Tag)}|{entry.Path}".ToLowerInvariant();

    /// <summary>True unless this cue was paused. A cue with no recorded state plays.</summary>
    public bool IsPlayingFor(MediaEntry? entry) =>
        entry is null || !_cuePlaying.TryGetValue(PlayingKey(entry), out var playing) || playing;

    /// <summary>False while the operator has the cue paused, so scorebug video elements freeze with it.</summary>
    public bool IsPlaying => NowPlaying is { } current && IsPlayingFor(current);

    /// <summary>Records the roll state of one cue only, so a cut on another tag leaves it alone.</summary>
    public void SetPlayingFor(MediaEntry? entry, bool playing)
    {
        if (entry is null) return;
        var key = PlayingKey(entry);
        if (_cuePlaying.TryGetValue(key, out var current) && current == playing) return;
        _cuePlaying[key] = playing;
        Changed?.Invoke();
    }

    /// <summary>Where the cued clip has been scrubbed to, in seconds. Video elements follow it.</summary>
    public double Position { get; private set; }

    /// <summary>Bumped on every explicit seek so an element can tell a seek from a play/pause.</summary>
    public int SeekVersion { get; private set; }

    /// <summary>The cued clip's own output level (0–1), so every screen plays it at the same volume.</summary>
    public double Volume => NowPlaying?.Volume ?? 1;

    /// <summary>
    /// The output this clip's sound is going to when it is not the Windows default: the clip's own
    /// speaker, or the speaker bus whose tag carries it. Empty means the element keeps the sound.
    /// </summary>
    public string? RouteDevice { get; private set; }

    /// <summary>
    /// True when the clip's audio is being sent to a chosen speaker instead of the element. A
    /// speaker that could not be opened reports false again, so the element keeps the sound.
    /// </summary>
    public bool RoutedToDevice => !string.IsNullOrWhiteSpace(RouteDevice) && !RoutingFailed;

    /// <summary>
    /// The level of the speaker bus that carries the cued clip, 0–1. Zero means no bus with this
    /// clip's tag is on air, so the clip is silent until that speaker is switched on.
    /// </summary>
    public double SpeakerGain { get; private set; } = 1;

    /// <summary>Re-reads where the cued clip plays and how loud, after a bus was switched or moved.</summary>
    public void ReportAudio(string? device, double gain)
    {
        gain = Math.Clamp(double.IsFinite(gain) ? gain : 1, 0, 1);
        var route = string.IsNullOrWhiteSpace(device) ? null : device;
        if (string.Equals(RouteDevice, route, StringComparison.OrdinalIgnoreCase) && Math.Abs(SpeakerGain - gain) < 0.0005) return;
        RouteDevice = route;
        SpeakerGain = gain;
        Changed?.Invoke();
    }

    /// <summary>True when the chosen speaker could not be opened and the clip fell back to the default.</summary>
    public bool RoutingFailed { get; private set; }

    /// <summary>
    /// What each on-air cue's own sound is doing: the speaker it goes to, the level it plays at and
    /// whether that speaker could be opened. Held per cue, so two videos on two tags are routed
    /// separately and a speaker that is off silences only the clip that chose it.
    /// </summary>
    readonly Dictionary<string, (string? Device, double Volume, double Gain, bool Failed)> _cueAudio = new(StringComparer.OrdinalIgnoreCase);

    static string CueKey(MediaEntry entry) =>
        $"{MediaLibrary.NormalizeTag(entry.Tag)}|{entry.Path}".ToLowerInvariant();

    /// <summary>Records where and how loud one on-air cue plays.</summary>
    public void ReportCueAudio(MediaEntry entry, string? device, double volume, double gain, bool failed = false)
    {
        var sound = (string.IsNullOrWhiteSpace(device) ? null : device,
            Math.Clamp(volume, 0, 1), Math.Clamp(gain, 0, 1), failed);
        if (_cueAudio.TryGetValue(CueKey(entry), out var current) && current == sound) return;
        _cueAudio[CueKey(entry)] = sound;
        Changed?.Invoke();
    }

    /// <summary>Forgets a cue that has left the air, so a later cue starts clean.</summary>
    public void ForgetCueAudio(MediaEntry entry)
    {
        if (_cueAudio.Remove(CueKey(entry))) Changed?.Invoke();
    }

    /// <summary>Keeps the mixer state of exactly the cues that are still on air.</summary>
    public void KeepCueAudio(IEnumerable<MediaEntry> onAir)
    {
        var keep = onAir.Select(CueKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stale = _cueAudio.Keys.Where(key => !keep.Contains(key)).ToArray();
        if (stale.Length == 0) return;
        foreach (var key in stale) _cueAudio.Remove(key);
        Changed?.Invoke();
    }

    (string? Device, double Volume, double Gain, bool Failed)? CueSound(MediaEntry? entry) =>
        entry is not null && _cueAudio.TryGetValue(CueKey(entry), out var sound) ? sound : null;

    /// <summary>True when this cue's sound comes from the session's speaker stream, not a video box.</summary>
    public bool RoutedToDeviceFor(MediaEntry? entry) => CueSound(entry) is { Device: not null };

    /// <summary>True when this cue's chosen speaker could not be opened: silent, not moved elsewhere.</summary>
    public bool AudioFailedFor(MediaEntry? entry) => CueSound(entry) is { Failed: true };

    /// <summary>This cue's own level, so two clips playing at once each keep their own slider.</summary>
    public double VolumeFor(MediaEntry? entry) => CueSound(entry)?.Volume ?? entry?.Volume ?? 1;

    /// <summary>This cue's bus level, so one bus moving does not change another tag's clip.</summary>
    public double GainFor(MediaEntry? entry) => CueSound(entry)?.Gain ?? SpeakerGain;

    /// <summary>The transport reports whether routing worked, so no clip ever goes silent.</summary>
    public void ReportRouting(bool failed)
    {
        if (RoutingFailed == failed) return;
        RoutingFailed = failed;
        Changed?.Invoke();
    }

    /// <summary>True while the cued source is a live camera rather than a file.</summary>
    public bool IsCamera => NowPlaying?.IsCamera == true;

    public event Action? Changed;

    public void Start(MediaEntry? entry, bool replayOnAir = false)
    {
        // Any new cue replaces whatever replay was waiting in the preview.
        _staged = null;
        if (entry is null)
        {
            _activeFiles.Clear();
            NowPlaying = null;
        }
        else
        {
            // A camera is carried in its own live list; files are keyed by tag. Only the same tag
            // is replaced, so two different video boxes can play at the same time. The same file
            // under another tag is a separate cue, not a replacement.
            // Replay cues live in NowPlaying only. Adding them to the tagged file list left a
            // finished replay visible in another video box after the operator cut to live.
            if (entry is { IsVideo: true, IsCamera: false } && !replayOnAir)
            {
                var tag = MediaLibrary.NormalizeTag(entry.Tag);
                _activeFiles.RemoveAll(active => string.Equals(MediaLibrary.NormalizeTag(active.Tag), tag, StringComparison.OrdinalIgnoreCase));
                _activeFiles.Add(entry);
            }
            NowPlaying = entry;
        }
        ReplayOnAir = replayOnAir;
        // Only this cue changes state. A camera take used to set the show's flag and resumed other tags.
        SetPlayingFor(entry, entry is not null);
        // A cue starts on its own speaker until the session says a tagged bus carries it.
        RouteDevice = string.IsNullOrWhiteSpace(entry?.AudioDevice) ? null : entry.AudioDevice;
        SpeakerGain = 1;
        Position = 0;
        // A surface that opens this cue must not resume at the last clip's position.
        LivePosition = 0;
        RoutingFailed = false;
        SeekVersion++;
        Changed?.Invoke();
    }

    /// <summary>Cues a replay for the preview only, leaving the audience on the live cue.</summary>
    public void Stage(MediaEntry? entry)
    {
        _staged = entry;
        // A staged replay is the explicit preview; the green dock selection no longer outranks it.
        // Clicking another source afterwards sets a fresh preview and no longer hides it.
        _previewEntry = null;
        // Keep an on-air replay exactly where it is. Staging a newer replay must not clear the
        // audience cue or reset the playhead the old replay is using.
        if (!ReplayOnAir)
        {
            // With no replay on air the staged clip starts from the top until the operator seeks
            // it; keeping the last clip's playhead would open the new file past its end.
            Position = 0;
            LivePosition = 0;
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Takes the on-air replay off the programme and starts nothing in its place, so the published
    /// layout shows again. CLEAR used this to promise exactly that, but it only dropped the decoders:
    /// the replay cue stayed on air and the audience kept its last frame.
    /// </summary>
    public void ClearOnAir()
    {
        _staged = null;
        ReplayOnAir = false;
        NowPlaying = null;
        _previewEntry = null;
        _activeFiles.RemoveAll(entry => entry.ReplayCue > 0);
        Position = 0;
        Changed?.Invoke();
    }

    /// <summary>Drops the preview cue without disturbing what is on air.</summary>
    public void CancelStage()
    {
        if (_staged is null) return;
        _staged = null;
        Changed?.Invoke();
    }

    /// <summary>Puts the waiting replay on air, keeping the position the operator scrubbed to.</summary>
    public bool PromoteStage()
    {
        if (_staged is null) return false;
        NowPlaying = _staged;
        _staged = null;
        ReplayOnAir = true;
        RoutingFailed = false;
        // A replay is a recorded camera clip: it carries no library speaker of its own.
        RouteDevice = null;
        SpeakerGain = 1;
        Changed?.Invoke();
        return true;
    }

    /// <summary>Moves the on-air replay to its next recorded segment without disturbing a newer
    /// replay that is waiting in the preview.</summary>
    public void ShowOnAirReplay(MediaEntry entry)
    {
        NowPlaying = entry;
        ReplayOnAir = true;
        Changed?.Invoke();
    }

    /// <summary>Moves every scorebug video element showing this clip to the same point.</summary>
    public void Seek(double seconds)
    {
        Position = Math.Max(0, seconds);
        SeekVersion++;
        Changed?.Invoke();
    }

    /// <summary>
    /// Where playback has actually reached, tracked by the transport. Deliberately separate from
    /// <see cref="Position"/> (the last explicit seek) so a rebuilt video surface can pick the clip
    /// up where it is without turning every tick into a seek.
    /// </summary>
    public double LivePosition { get; private set; }

    /// <summary>Notes where the transport actually is; never counts as a seek.</summary>
    public void ReportPosition(double seconds) => LivePosition = Math.Max(0, seconds);

    /// <summary>Re-reads the cued entry after its volume or speaker changed, without restarting it.</summary>
    public void RefreshAudio()
    {
        if (NowPlaying is null) return;
        Changed?.Invoke();
    }

    /// <summary>Swaps in an edited copy of the cued clip, keeping its position and play state.</summary>
    public void UpdateEntry(MediaEntry entry)
    {
        if (NowPlaying is null || !string.Equals(NowPlaying.Path, entry.Path, StringComparison.OrdinalIgnoreCase)) return;
        NowPlaying = entry;
        Changed?.Invoke();
    }

    public void Stop() => Start(null);

    /// <summary>Takes one file off air without touching the other tags still playing.</summary>
    public void Stop(MediaEntry? entry)
    {
        if (entry is null) { Stop(); return; }
        _activeFiles.RemoveAll(active => SameCue(active, entry));
        if (NowPlaying is not null && SameCue(NowPlaying, entry))
            NowPlaying = _activeFiles.LastOrDefault();
        if (_activeFiles.Count == 0 && NowPlaying is { } stopped)
            _cuePlaying[PlayingKey(stopped)] = false;
        Changed?.Invoke();
    }

    public bool IsActive(MediaEntry entry) => _activeFiles.Any(active => SameCue(active, entry));

    static bool SameCue(MediaEntry left, MediaEntry right) =>
        string.Equals(left.Path, right.Path, StringComparison.OrdinalIgnoreCase)
        && string.Equals(MediaLibrary.NormalizeTag(left.Tag), MediaLibrary.NormalizeTag(right.Tag), StringComparison.OrdinalIgnoreCase);

    /// <summary>Pauses or resumes the cue on air; other tags keep their own state.</summary>
    public void SetPlaying(bool playing)
    {
        if (NowPlaying is null) return;
        SetPlayingFor(NowPlaying, playing);
    }

    public bool Matches(MediaEntry entry, string? elementTag) => MediaLibrary.TagMatches(elementTag, entry.Tag);

    /// <summary>
    /// How recent a full-display master channel is: the newest cue wins when both MASTER A and
    /// MASTER B are on air, and a preview cue sits above the live one only on preview surfaces.
    /// </summary>
    public int MasterOrder(string masterTag, bool preview)
    {
        var wanted = MediaLibrary.CanonicalMasterTag(masterTag);
        if (wanted.Length == 0) return 0;
        var order = 0;
        var rank = 0;
        void Consider(MediaEntry? entry)
        {
            rank++;
            if (entry is { IsVideo: true } && entry.HasMasterTag(wanted)) order = Math.Max(order, rank);
        }
        if (preview) Consider(_previewEntry);
        foreach (var file in _activeFiles) Consider(file);
        foreach (var camera in _liveCameras) Consider(camera);
        Consider(ReplayOnAir ? _staged : null);
        Consider(NowPlaying);
        if (preview) Consider(_staged);
        return order;
    }

    /// <summary>The video this element should be showing right now, or null. Audio cues never fill a video box.</summary>
    /// <remarks>
    /// A live camera on air wins over the transport clip, so two video elements watching two tags can
    /// show two cameras at the same time. With no camera for this tag, the cued file is used.
    /// </remarks>
    public MediaEntry? ActiveFor(string? elementTag)
    {
        // A promoted replay must outrank the camera it was cut from, or Start replay leaves the live
        // picture on screen. The promoted cue may only be in NowPlaying (PromoteStage does not add
        // it to the file list), so check that before the camera. Ordinary files are selected by tag,
        // with the newest cue first.
        if (ReplayOnAir && NowPlaying is { IsCamera: false, IsVideo: true } current && Matches(current, elementTag))
            return Resolve(current, elementTag);
        if (ReplayOnAir && _activeFiles.LastOrDefault(clip => Matches(clip, elementTag)) is { } replay)
            return Resolve(replay, elementTag);
        if (_liveCameras.FirstOrDefault(camera => Matches(camera, elementTag)) is { } camera)
            return Resolve(camera, elementTag);
        var file = _activeFiles.LastOrDefault(clip => Matches(clip, elementTag));
        if (file is not null) return Resolve(file, elementTag);
        return NowPlaying is { IsVideo: true } ? Resolve(NowPlaying, elementTag) : null;
    }

    /// <summary>
    /// What a preview should show: a replay waiting to go on air takes precedence, so the operator
    /// can scrub it while the audience keeps watching the live camera.
    /// </summary>
    public MediaEntry? PreviewFor(string? elementTag)
    {
        // A single click in the dock cues a preview of that exact source while the audience keeps
        // the live picture; a second click promotes it through the ordinary on-air path. Staging a
        // replay clears this selection first, so an explicit replay review still owns the preview.
        if (_previewEntry is not null && Resolve(_previewEntry, elementTag) is { } preview)
            return preview;
        if (_staged is not null) return Resolve(_staged, elementTag);
        // Once Start replay promotes the file, the preview must show it too; otherwise the operator
        // starts a replay and the thumbnail still shows the live camera, which reads as a dead button.
        if (ReplayOnAir && NowPlaying is { IsCamera: false, IsVideo: true } current && Matches(current, elementTag))
            return Resolve(current, elementTag);
        if (ReplayOnAir && _activeFiles.LastOrDefault(clip => Matches(clip, elementTag)) is { } replay)
            return Resolve(replay, elementTag);
        if (_liveCameras.FirstOrDefault(camera => Matches(camera, elementTag)) is { } camera)
            return Resolve(camera, elementTag);
        var file = _activeFiles.LastOrDefault(clip => Matches(clip, elementTag));
        if (file is not null) return Resolve(file, elementTag);
        return NowPlaying is { IsVideo: true } ? Resolve(NowPlaying, elementTag) : null;
    }

    MediaEntry? Resolve(MediaEntry? entry, string? elementTag)
    {
        if (entry is null || !entry.IsVideo) return null;
        return Matches(entry, elementTag) ? entry : null;
    }
}

/// <summary>
/// The manifest inside a ScorePlus Folder (.spf). A folder and everything under it leaves the
/// library as one zip: this manifest plus the clips themselves, so the folder can be handed to
/// another machine and come back exactly as it was — nested folders, tags, loops, levels, speakers
/// and camera items included.
/// </summary>
public sealed class MediaFolderManifest
{
    public const string FileName = "folder.json";

    public int Version { get; set; } = 1;

    /// <summary>The folder that was exported; empty for the unfiled bucket.</summary>
    public string Folder { get; set; } = "";

    /// <summary>Every folder in the export, parents included, so empty folders survive the trip.</summary>
    public List<string> Folders { get; set; } = [];

    public List<MediaFolderClip> Clips { get; set; } = [];
}

/// <summary>One clip in a folder export. <see cref="File"/> is its name inside the zip; a camera
/// item carries its <c>camera:N</c> path and no file at all.</summary>
public sealed class MediaFolderClip
{
    public string File { get; set; } = "";
    public string Path { get; set; } = "";
    public string Tag { get; set; } = MediaLibrary.DefaultTag;
    public string Folder { get; set; } = "";
    public bool Loop { get; set; }
    public double Volume { get; set; } = 1;
    public string? AudioDevice { get; set; }
    public string? Name { get; set; }
    public int? CameraDevice { get; set; }
    public int? MicrophoneDevice { get; set; }
    public string Transition { get; set; } = "Cut";
    public double TransitionSeconds { get; set; } = MediaLibrary.DefaultTransitionSeconds;
}
