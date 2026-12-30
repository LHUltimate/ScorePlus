using System.Windows.Controls;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>One row in an output-source picker. A null tag is the Default row, which follows the item.</summary>
public sealed record MediaTagChoice(string? Tag, string Label)
{
    /// <summary>The chosen source name (legacy property name Tag is kept for compatibility).</summary>
    public string? Source => Tag;
    public override string ToString() => Label;
}

/// <summary>
/// The shared output-source chooser for Live Clips and Camera Switch. A take normally carries the
/// item's own source; an operator can point it at another source (or GLOBAL) so the clip or camera
/// lands in a different scorebug video box. Default follows the item, which is what a show wants
/// almost every time, and the choice is remembered per library path so the next take is one press.
/// </summary>
public static class MediaTagPicker
{
    /// <summary>
    /// Default first, then GLOBAL, then every feed, source and library source name.
    /// Duplicates are removed case-insensitively so "ads" and "Ads" cannot split the list.
    /// </summary>
    public static IReadOnlyList<MediaTagChoice> Build(MediaSession? session, string defaultLabel)
    {
        var choices = new List<MediaTagChoice> { new(null, defaultLabel) };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? source)
        {
            if (string.IsNullOrWhiteSpace(source)) return;
            var normalized = MediaLibrary.NormalizeSource(source);
            if (!seen.Add(normalized)) return;
            choices.Add(new MediaTagChoice(normalized, MediaLibrary.IsAnyTag(normalized)
                ? $"{MediaLibrary.AnyTag} · every video source"
                : normalized));
        }
        Add(MediaLibrary.AnyTag);
        foreach (var source in FeedManagerStore.Load().AllSourceNames(session)) Add(source);
        return choices;
    }

    /// <summary>Fills a picker without raising a change for the caller to persist.</summary>
    public static void Fill(ComboBox box, MediaSession? session, string defaultLabel, string? selected)
    {
        var choices = Build(session, defaultLabel).ToList();
        // A remembered tag can outlive the library row that named it, for example after a rename.
        // Keep it in the list so the picker never shows Default while the take uses another box.
        if (!string.IsNullOrWhiteSpace(selected)
            && !choices.Any(choice => string.Equals(choice.Tag, selected, StringComparison.OrdinalIgnoreCase)))
            choices.Add(new MediaTagChoice(MediaLibrary.NormalizeTag(selected),
                $"{MediaLibrary.NormalizeTag(selected)} · remembered"));
        box.ItemsSource = choices;
        box.SelectedItem = selected is null
            ? choices[0]
            : choices.FirstOrDefault(choice => string.Equals(choice.Tag, selected, StringComparison.OrdinalIgnoreCase))
                ?? choices[0];
    }

    /// <summary>
    /// The tag a take should carry, or null to leave the item on its own tag. A remembered pick
    /// wins; otherwise the fallback (a camera's routing tag) applies; otherwise Default.
    /// </summary>
    public static string? Resolve(UserPreferences preferences, MediaEntry? entry, string? fallback = null)
    {
        var saved = Saved(preferences, entry);
        if (saved is not null) return saved;
        return string.IsNullOrWhiteSpace(fallback) ? null : MediaLibrary.NormalizeTag(fallback);
    }

    /// <summary>The tag the operator picked for this library path, or null when it is on Default.</summary>
    public static string? Saved(UserPreferences preferences, MediaEntry? entry)
    {
        if (entry is null || preferences.MediaTags is not { } saved) return null;
        return saved.TryGetValue(entry.Path, out var chosen) && !string.IsNullOrWhiteSpace(chosen)
            ? MediaLibrary.NormalizeTag(chosen) : null;
    }

    /// <summary>Remembers the row the operator chose for one library path.</summary>
    public static void Remember(UserPreferences preferences, MediaEntry? entry, string? tag)
    {
        if (entry is null || string.IsNullOrWhiteSpace(entry.Path)) return;
        preferences.MediaTags ??= [];
        if (string.IsNullOrWhiteSpace(tag)) preferences.MediaTags.Remove(entry.Path);
        else preferences.MediaTags[entry.Path] = MediaLibrary.NormalizeTag(tag);
    }

    /// <summary>The tag a camera's routing already gives it, when it has one.</summary>
    public static string? RouteTag(UserPreferences preferences, int cameraIndex) =>
        preferences.CameraRoutes.FirstOrDefault(route => route.CameraIndex == cameraIndex)?.TagOverride;

    /// <summary>The label for a Default row: names the source the item would carry on its own.</summary>
    public static string DefaultLabel(MediaEntry? entry, string? routeTag = null)
    {
        if (entry is null) return "Default";
        var own = !string.IsNullOrWhiteSpace(routeTag)
            ? MediaLibrary.NormalizeTag(routeTag)
            : MediaLibrary.NormalizeTag(entry.Tag);
        return $"Default · {own}";
    }
}
