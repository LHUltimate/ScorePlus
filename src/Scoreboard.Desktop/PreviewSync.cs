using System.Text.Json;

namespace Scoreboard.Desktop;

/// <summary>Which section of the shared preview changed, so each surface only refreshes when it matters.</summary>
[Flags]
public enum PreviewChange
{
    None = 0,
    Main = 1,
    Live = 2,
    All = Main | Live
}

/// <summary>
/// The preview state every machine and every preview surface can share: which display and staged
/// layout the main preview shows, which layout Live Switch is previewing, and its staged state and
/// layer changes. The state is UI only: taking a layout or layer still goes through the normal
/// publish path. Work Together carries this as the "preview" section.
/// </summary>
public sealed class PreviewSharedState
{
    public string MainDisplayId { get; set; } = "";
    public string MainOutputDisplayId { get; set; } = "";
    public Dictionary<string, string> MainStaged { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string LiveDisplayId { get; set; } = "";
    public int LivePreviewIndex { get; set; }
    public string? LiveStateId { get; set; }
    public string LiveStateLayoutId { get; set; } = "";
    public string LiveLayerLayoutId { get; set; } = "";
    public Dictionary<string, bool> LiveLayers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string LiveObjectLayoutId { get; set; } = "";
    public Dictionary<string, string> LiveObjects { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public void Normalize()
    {
        MainDisplayId = (MainDisplayId ?? "").Trim();
        MainOutputDisplayId = (MainOutputDisplayId ?? "").Trim();
        MainStaged = new Dictionary<string, string>(
            (MainStaged ?? []).Where(pair => !string.IsNullOrWhiteSpace(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
                .GroupBy(pair => pair.Key.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Last().Value.Trim(), StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);
        LiveDisplayId = (LiveDisplayId ?? "").Trim();
        if (LivePreviewIndex < 0) LivePreviewIndex = 0;
        LiveStateId = string.IsNullOrWhiteSpace(LiveStateId) ? null : LiveStateId.Trim();
        LiveStateLayoutId = (LiveStateLayoutId ?? "").Trim();
        LiveLayerLayoutId = (LiveLayerLayoutId ?? "").Trim();
        LiveLayers = new Dictionary<string, bool>(
            (LiveLayers ?? []).Where(pair => !string.IsNullOrWhiteSpace(pair.Key))
                .GroupBy(pair => pair.Key.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Last().Value, StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);
        LiveObjectLayoutId = (LiveObjectLayoutId ?? "").Trim();
        LiveObjects = new Dictionary<string, string>(
            (LiveObjects ?? []).Where(pair => !string.IsNullOrWhiteSpace(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
                .GroupBy(pair => pair.Key.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Last().Value.Trim(), StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);
    }

    public PreviewSharedState Copy()
    {
        Normalize();
        return new PreviewSharedState
        {
            MainDisplayId = MainDisplayId, MainOutputDisplayId = MainOutputDisplayId,
            MainStaged = new Dictionary<string, string>(MainStaged, StringComparer.OrdinalIgnoreCase),
            LiveDisplayId = LiveDisplayId, LivePreviewIndex = LivePreviewIndex,
            LiveStateId = LiveStateId, LiveStateLayoutId = LiveStateLayoutId,
            LiveLayerLayoutId = LiveLayerLayoutId,
            LiveLayers = new Dictionary<string, bool>(LiveLayers, StringComparer.OrdinalIgnoreCase),
            LiveObjectLayoutId = LiveObjectLayoutId,
            LiveObjects = new Dictionary<string, string>(LiveObjects, StringComparer.OrdinalIgnoreCase)
        };
    }
}

/// <summary>Process-wide preview state and the one event every preview surface listens to.</summary>
public static class PreviewSync
{
    static readonly object Gate = new();
    static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static PreviewSharedState Shared { get; } = new();

    /// <summary>True while a local or remote preview update is being sent to the other windows.</summary>
    public static bool Updating { get; private set; }

    /// <summary>The section of the shared preview the current Changed callback is about.</summary>
    public static PreviewChange LastChange { get; private set; }

    public static event Action? Changed;

    public static string Snapshot()
    {
        lock (Gate) return JsonSerializer.Serialize(Shared);
    }

    /// <summary>Applies the preview section from another Work Together machine.</summary>
    public static bool ApplySnapshot(string? json)
    {
        PreviewSharedState? incoming;
        try { incoming = JsonSerializer.Deserialize<PreviewSharedState>(json ?? "", JsonOptions); }
        catch { return false; }
        if (incoming is null) return false;
        PreviewChange change;
        lock (Gate)
        {
            incoming.Normalize();
            var before = Shared.Copy();
            Shared.MainDisplayId = incoming.MainDisplayId;
            Shared.MainOutputDisplayId = incoming.MainOutputDisplayId;
            Shared.MainStaged = new Dictionary<string, string>(incoming.MainStaged, StringComparer.OrdinalIgnoreCase);
            Shared.LiveDisplayId = incoming.LiveDisplayId;
            Shared.LivePreviewIndex = incoming.LivePreviewIndex;
            Shared.LiveStateId = incoming.LiveStateId;
            Shared.LiveStateLayoutId = incoming.LiveStateLayoutId;
            Shared.LiveLayerLayoutId = incoming.LiveLayerLayoutId;
            Shared.LiveLayers = new Dictionary<string, bool>(incoming.LiveLayers, StringComparer.OrdinalIgnoreCase);
            Shared.LiveObjectLayoutId = incoming.LiveObjectLayoutId;
            Shared.LiveObjects = new Dictionary<string, string>(incoming.LiveObjects, StringComparer.OrdinalIgnoreCase);
            change = Difference(before, Shared);
        }
        if (change != PreviewChange.None) Notify(change);
        return true;
    }

    /// <summary>Notifies every surface after a remote edit outside the preview section itself.</summary>
    public static void Broadcast() => Notify(PreviewChange.All);

    /// <summary>Runs a local preview edit, records it in the shared state, then notifies every surface.</summary>
    public static void Update(Action? capture = null)
    {
        if (Updating) return;
        Updating = true;
        try
        {
            PreviewSharedState before;
            lock (Gate) before = Shared.Copy();
            capture?.Invoke();
            PreviewChange change;
            lock (Gate)
            {
                Shared.Normalize();
                change = Difference(before, Shared);
            }
            if (change == PreviewChange.None) return;
            var previousChange = LastChange;
            LastChange = change;
            try { Changed?.Invoke(); }
            finally { LastChange = previousChange; }
        }
        finally { Updating = false; }
    }

    /// <summary>Copies this window's ProgramSelection into the shared preview state.</summary>
    public static void CaptureMain(ProgramSelection program)
    {
        lock (Gate)
        {
            Shared.MainDisplayId = program.DisplayId;
            Shared.MainOutputDisplayId = program.OutputDisplayId;
            Shared.MainStaged = program.ExportStagedLayouts();
        }
    }

    static void Notify(PreviewChange change)
    {
        var previousUpdating = Updating;
        var previousChange = LastChange;
        Updating = true;
        LastChange = change;
        try { Changed?.Invoke(); }
        finally
        {
            LastChange = previousChange;
            Updating = previousUpdating;
        }
    }

    static PreviewChange Difference(PreviewSharedState before, PreviewSharedState after)
    {
        var change = PreviewChange.None;
        if (!string.Equals(before.MainDisplayId, after.MainDisplayId, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(before.MainOutputDisplayId, after.MainOutputDisplayId, StringComparison.OrdinalIgnoreCase)
            || !SameMap(before.MainStaged, after.MainStaged))
            change |= PreviewChange.Main;
        if (!string.Equals(before.LiveDisplayId, after.LiveDisplayId, StringComparison.OrdinalIgnoreCase)
            || before.LivePreviewIndex != after.LivePreviewIndex
            || !string.Equals(before.LiveStateId, after.LiveStateId, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(before.LiveStateLayoutId, after.LiveStateLayoutId, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(before.LiveLayerLayoutId, after.LiveLayerLayoutId, StringComparison.OrdinalIgnoreCase)
            || !SameMap(before.LiveLayers, after.LiveLayers)
            || !string.Equals(before.LiveObjectLayoutId, after.LiveObjectLayoutId, StringComparison.OrdinalIgnoreCase)
            || !SameMap(before.LiveObjects, after.LiveObjects))
            change |= PreviewChange.Live;
        return change;
    }

    static bool SameMap<T>(Dictionary<string, T> before, Dictionary<string, T> after) =>
        before.Count == after.Count
        && before.All(pair => after.TryGetValue(pair.Key, out var value)
            && EqualityComparer<T>.Default.Equals(value, pair.Value));
}
