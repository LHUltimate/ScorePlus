using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// Where one Camera Switch input goes when it is taken, and the tags it carries. A camera can be
/// routed to several displays, several venue channels, or all of either, and it can carry a list
/// of tags so several scorebug video boxes show it at once.
/// </summary>
public sealed class CameraRoute
{
    public int CameraIndex { get; set; }

    /// <summary>Follow the programme's display routing instead of this camera's own list.</summary>
    public bool UseProgrammeDisplays { get; set; } = true;

    /// <summary>Follow the programme's channel routing instead of this camera's own list.</summary>
    public bool UseProgrammeChannels { get; set; } = true;

    public bool AllDisplays { get; set; }
    public List<string> Displays { get; set; } = [];

    public bool AllChannels { get; set; }
    public List<string> Channels { get; set; } = [];

    public bool AllTags { get; set; }
    public List<string> Tags { get; set; } = [];

    public bool RoutesToDisplays => AllDisplays || Displays.Count > 0;
    public bool RoutesToChannels => AllChannels || Channels.Count > 0;
    public bool HasTags => AllTags || Tags.Count > 0;

    /// <summary>True when the operator chose anything at all. An empty route means "no routing".</summary>
    public bool IsConfigured => UseProgrammeDisplays || UseProgrammeChannels || RoutesToDisplays || RoutesToChannels || HasTags;

    /// <summary>Displays to send this camera to, with the programme default resolved.</summary>
    public bool RoutesDisplay(ProgrammeRoute programme, string? displayId) =>
        UseProgrammeDisplays ? programme.MatchesDisplay(displayId) : MatchesDisplay(displayId);

    /// <summary>Channels to re-point at this camera, with the programme default resolved.</summary>
    public bool RoutesChannel(ProgrammeRoute programme, string? channelId) =>
        UseProgrammeChannels ? programme.MatchesChannel(channelId) : MatchesChannel(channelId);

    /// <summary>
    /// The tag a take should carry, or null to keep the camera's own library tag. GLOBAL is the
    /// catch-all that every video box shows.
    /// </summary>
    public string? TagOverride => AllTags ? MediaLibrary.AnyTag
        : Tags.Count == 0 ? null
        : MediaLibrary.NormalizeTag(string.Join(", ", Tags));

    public bool MatchesDisplay(string? id) =>
        AllDisplays || (id is not null && Displays.Contains(id, StringComparer.OrdinalIgnoreCase));

    public bool MatchesChannel(string? id) =>
        AllChannels || (id is not null && Channels.Contains(id, StringComparer.OrdinalIgnoreCase));

    /// <summary>A short line for the switch panel and the camera tile tooltip.</summary>
    public string Summary(int displayCount, int channelCount, ProgrammeRoute? programme = null)
    {
        programme ??= new ProgrammeRoute();
        var parts = new List<string>();
        if (UseProgrammeDisplays) parts.Add($"default displays ({programme.DisplaySummary(displayCount)})");
        else if (AllDisplays) parts.Add("all displays");
        else if (Displays.Count > 0)
            parts.Add(displayCount > 0 && Displays.Count >= displayCount ? "all displays" : $"{Displays.Count} display{(Displays.Count == 1 ? "" : "s")}");
        else parts.Add("no displays");

        if (UseProgrammeChannels) parts.Add($"default channels ({programme.ChannelSummary(channelCount)})");
        else if (AllChannels) parts.Add("all channels");
        else if (Channels.Count > 0)
            parts.Add(channelCount > 0 && Channels.Count >= channelCount ? "all channels" : $"{Channels.Count} channel{(Channels.Count == 1 ? "" : "s")}");
        else parts.Add("no channels");

        parts.Add(HasTags ? $"sources {TagOverride}" : "own source");
        return string.Join(" · ", parts);
    }

    public CameraRoute Copy() => new()
    {
        CameraIndex = CameraIndex,
        UseProgrammeDisplays = UseProgrammeDisplays,
        UseProgrammeChannels = UseProgrammeChannels,
        AllDisplays = AllDisplays,
        Displays = [.. Displays],
        AllChannels = AllChannels,
        Channels = [.. Channels],
        AllTags = AllTags,
        Tags = [.. Tags]
    };

    /// <summary>Reads a hand-edited preference file without letting null lists or duplicates in.</summary>
    public void Normalize()
    {
        Displays ??= [];
        Channels ??= [];
        Tags ??= [];
        Displays = Displays.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Channels = Channels.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Tags = Tags.Where(tag => !string.IsNullOrWhiteSpace(tag)).Select(MediaLibrary.NormalizeTag)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}

/// <summary>
/// The programme's own routing: the displays and venue channels a take reaches unless a camera
/// overrides them. Every camera route starts on "Default (programme)", so this is the one place
/// the operator sets the house pattern.
/// </summary>
public sealed class ProgrammeRoute
{
    public bool AllDisplays { get; set; }
    public List<string> Displays { get; set; } = [];
    public bool AllChannels { get; set; }
    public List<string> Channels { get; set; } = [];

    public bool RoutesToDisplays => AllDisplays || Displays.Count > 0;
    public bool RoutesToChannels => AllChannels || Channels.Count > 0;

    public bool MatchesDisplay(string? id) =>
        AllDisplays || (id is not null && Displays.Contains(id, StringComparer.OrdinalIgnoreCase));

    public bool MatchesChannel(string? id) =>
        AllChannels || (id is not null && Channels.Contains(id, StringComparer.OrdinalIgnoreCase));

    public string DisplaySummary(int displayCount)
    {
        if (AllDisplays) return "all displays";
        if (Displays.Count == 0) return "no displays";
        return displayCount > 0 && Displays.Count >= displayCount
            ? "all displays" : $"{Displays.Count} display{(Displays.Count == 1 ? "" : "s")}";
    }

    public string ChannelSummary(int channelCount)
    {
        if (AllChannels) return "all channels";
        if (Channels.Count == 0) return "no channels";
        return channelCount > 0 && Channels.Count >= channelCount
            ? "all channels" : $"{Channels.Count} channel{(Channels.Count == 1 ? "" : "s")}";
    }

    public string Summary(int displayCount, int channelCount) =>
        $"displays {DisplaySummary(displayCount)} · channels {ChannelSummary(channelCount)}";

    public ProgrammeRoute Copy() => new()
    {
        AllDisplays = AllDisplays,
        Displays = [.. Displays],
        AllChannels = AllChannels,
        Channels = [.. Channels]
    };

    public void Normalize()
    {
        Displays ??= [];
        Channels ??= [];
        Displays = Clean(Displays);
        Channels = Clean(Channels);
    }

    static List<string> Clean(IEnumerable<string> ids) => ids
        .Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim())
        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}

/// <summary>
/// The live camera routing of the audience outputs. Camera Switch sets this when a camera is
/// taken; every OutputWindow looks up its own display and paints that camera full-frame until the
/// switch returns to the published layout.
/// </summary>
public static class CameraRouting
{
    static readonly Dictionary<string, int> Cameras = new(StringComparer.OrdinalIgnoreCase);

    public static event Action? Changed;

    public static IReadOnlyDictionary<string, int> Active => Cameras;

    public static bool HasAny => Cameras.Count > 0;

    public static int? CameraFor(string? displayId) =>
        displayId is not null && Cameras.TryGetValue(displayId, out var index) ? index : null;

    /// <summary>Sends one camera to the named displays. An empty list returns them to the layout.</summary>
    public static void Set(IEnumerable<string> displayIds, int cameraIndex)
    {
        var next = displayIds.Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (next.Length == 0) { Clear(); return; }
        Cameras.Clear();
        foreach (var id in next) Cameras[id] = Math.Max(0, cameraIndex);
        Changed?.Invoke();
    }

    public static void Clear()
    {
        if (Cameras.Count == 0) return;
        Cameras.Clear();
        Changed?.Invoke();
    }

    /// <summary>Replaces the live routing with the shared take from another machine.</summary>
    public static void Replace(IReadOnlyDictionary<string, int>? active)
    {
        var next = (active ?? new Dictionary<string, int>())
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Key))
            .GroupBy(pair => pair.Key.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => Math.Max(0, group.Last().Value), StringComparer.OrdinalIgnoreCase);
        if (next.Count == Cameras.Count
            && next.All(pair => Cameras.TryGetValue(pair.Key, out var index) && index == pair.Value)) return;
        Cameras.Clear();
        foreach (var pair in next) Cameras[pair.Key] = pair.Value;
        Changed?.Invoke();
    }
}
