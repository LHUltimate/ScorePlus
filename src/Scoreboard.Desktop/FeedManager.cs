using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>Broadcast role of a feed: a full-screen master, a regular named source, or a PGM bus.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MediaFeedKind
{
    Master,
    Regular,
    Program
}

/// <summary>One named source in the Feed Manager. Library tags are treated as sources too.</summary>
public sealed class FeedSource
{
    public string Name { get; set; } = "";
    /// <summary>Custom, Clip, Camera, Replay, Screen or Feed.</summary>
    public string Kind { get; set; } = "Custom";
    /// <summary>Optional library path this source points at.</summary>
    public string Path { get; set; } = "";
    public bool Custom { get; set; }

    public override string ToString() => string.IsNullOrWhiteSpace(Kind) || Kind == "Custom"
        ? Name
        : $"{Name} · {Kind}";
}

/// <summary>A named feed or PGM bus. Master A and Master B are the built-in master feeds.</summary>
public sealed class MediaFeed
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public MediaFeedKind Kind { get; set; } = MediaFeedKind.Regular;
    public bool BuiltIn { get; set; }
    /// <summary>The input source this feed carries, or the source loaded on a PGM bus.</summary>
    public string Source { get; set; } = "";
    /// <summary>For a master feed: the full-screen master channel (MASTER A or MASTER B) it drives.</summary>
    public string Channel { get; set; } = "";
    public string Destination { get; set; } = "";
    public string LastSentUtc { get; set; } = "";

    public override string ToString()
    {
        var tag = Kind == MediaFeedKind.Program ? "PGM"
            : Kind == MediaFeedKind.Master ? "MASTER"
            : "FEED";
        return $"{tag} · {Name}";
    }
}

/// <summary>
/// Saves the Feed Manager's feeds, sources and active PGM selection in feed-manager.json.
/// Tags from older shows stay readable and are presented as named sources.
/// </summary>
public sealed class FeedManagerStore
{
    public const string FileName = "feed-manager.json";
    public int Version { get; set; } = 1;
    public List<FeedSource> Sources { get; set; } = [];
    public List<MediaFeed> Feeds { get; set; } = [];
    public string ActiveProgramFeedId { get; set; } = "pgm-1";
    public string ActiveProgramSource { get; set; } = "";
    public bool ProgramOnAir { get; set; }

    public static FeedManagerStore Load()
    {
        try
        {
            var path = AppPaths.Combine(FileName);
            if (File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<FeedManagerStore>(File.ReadAllText(path),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (loaded is not null)
                {
                    loaded.Normalize();
                    return loaded;
                }
            }
        }
        catch { }
        var fresh = new FeedManagerStore();
        fresh.Normalize();
        return fresh;
    }

    public bool Save()
    {
        try
        {
            Normalize();
            var path = AppPaths.Combine(FileName);
            var folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, new JsonSerializerOptions
            {
                WriteIndented = true,
                Converters = { new JsonStringEnumConverter() }
            }));
            File.Move(temp, path, true);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Cleans names and guarantees the built-in master feeds and the first PGM bus exist.</summary>
    public void Normalize()
    {
        Sources ??= [];
        Feeds ??= [];
        Sources = Sources.Where(source => source is not null).ToList();
        foreach (var source in Sources)
        {
            source.Name = CleanName(source.Name);
            source.Kind = string.IsNullOrWhiteSpace(source.Kind) ? "Custom" : source.Kind.Trim();
            source.Path = (source.Path ?? "").Trim();
        }
        Sources = Sources.Where(source => source.Name.Length > 0)
            .GroupBy(source => source.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First()).ToList();

        Feeds = Feeds.Where(feed => feed is not null).ToList();
        foreach (var feed in Feeds)
        {
            feed.Name = CleanName(feed.Name);
            if (string.IsNullOrWhiteSpace(feed.Id)) feed.Id = Guid.NewGuid().ToString("N");
            feed.Source = CleanName(feed.Source);
            feed.Destination = (feed.Destination ?? "").Trim();
        }
        Feeds = Feeds.Where(feed => feed.Name.Length > 0)
            .GroupBy(feed => feed.Id, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First()).ToList();

        EnsureBuiltIn("master-a", MediaLibrary.MasterATag, MediaFeedKind.Master, MediaLibrary.MasterATag);
        EnsureBuiltIn("master-b", MediaLibrary.MasterBTag, MediaFeedKind.Master, MediaLibrary.MasterBTag);
        EnsureBuiltIn("pgm-1", "PGM 1", MediaFeedKind.Program, "");

        foreach (var feed in Feeds)
        {
            if (feed.BuiltIn && feed.Kind == MediaFeedKind.Master)
            {
                var master = MediaLibrary.CanonicalMasterTag(feed.Name);
                feed.Channel = master.Length > 0 ? master : MediaLibrary.MasterATag;
            }
            if (feed.Kind == MediaFeedKind.Master && string.IsNullOrWhiteSpace(feed.Channel))
                feed.Channel = MediaLibrary.MasterATag;
            if (feed.Kind == MediaFeedKind.Program && string.IsNullOrWhiteSpace(feed.Id))
                feed.Id = Guid.NewGuid().ToString("N");
        }
        if (string.IsNullOrWhiteSpace(ActiveProgramFeedId)
            || Feeds.All(feed => !string.Equals(feed.Id, ActiveProgramFeedId, StringComparison.OrdinalIgnoreCase)))
            ActiveProgramFeedId = "pgm-1";
        ActiveProgramSource = CleanName(ActiveProgramSource);
    }

    void EnsureBuiltIn(string id, string name, MediaFeedKind kind, string source)
    {
        var feed = Feeds.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
        if (feed is null)
        {
            feed = new MediaFeed { Id = id, Name = name, Kind = kind, BuiltIn = true, Source = source, Channel = kind == MediaFeedKind.Master ? name : "" };
            Feeds.Insert(0, feed);
            return;
        }
        feed.Name = name;
        feed.Kind = kind;
        feed.BuiltIn = true;
        if (kind == MediaFeedKind.Master)
        {
            if (string.IsNullOrWhiteSpace(feed.Source)) feed.Source = source;
            feed.Channel = name;
        }
        if (kind == MediaFeedKind.Program && string.IsNullOrWhiteSpace(feed.Source)) feed.Source = "";
    }

    public static string CleanName(string? value)
    {
        var text = (value ?? "").Replace(',', ' ').Replace(';', ' ');
        return string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim();
    }

    public MediaFeed EnsureProgramFeed()
    {
        Normalize();
        return Feeds.FirstOrDefault(feed => string.Equals(feed.Id, "pgm-1", StringComparison.OrdinalIgnoreCase))
            ?? Feeds.First(feed => feed.Kind == MediaFeedKind.Program);
    }

    public bool IsBuiltInSource(string? name)
    {
        var clean = CleanName(name);
        if (clean.Length == 0) return true;
        if (MediaLibrary.CanonicalMasterTag(clean).Length > 0) return true;
        if (MediaLibrary.IsAnyTag(clean)) return true;
        if (string.Equals(clean, MediaLibrary.DefaultTag, StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(clean, MediaLibrary.ReplayTagName, StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(clean, "Camera", StringComparison.OrdinalIgnoreCase)
            || string.Equals(clean, "Microphone", StringComparison.OrdinalIgnoreCase)
            || string.Equals(clean, "Screen", StringComparison.OrdinalIgnoreCase)) return true;
        return Feeds.Any(feed => feed.BuiltIn && string.Equals(feed.Name, clean, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Every source name the operator can switch to: built-ins, custom, library, layouts and camera routes.</summary>
    public IReadOnlyList<string> AllSourceNames(MediaSession? session, UserPreferences? preferences = null, ScorebugCatalog? catalog = null)
    {
        Normalize();
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            var name = MediaLibrary.NormalizeSource(raw);
            if (name.Length == 0 || !seen.Add(name)) return;
            names.Add(name);
        }
        foreach (var master in MediaLibrary.MasterTags) Add(master);
        Add(MediaLibrary.AnyTag);
        Add(MediaLibrary.DefaultTag);
        Add(MediaLibrary.ReplayTagName);
        foreach (var feed in Feeds.Where(feed => feed.Kind != MediaFeedKind.Program)) Add(feed.Name);
        foreach (var source in Sources) Add(source.Name);
        if (session is not null)
            foreach (var entry in session.Library.OrderBy(item => item.Tag, StringComparer.OrdinalIgnoreCase))
                foreach (var source in MediaLibrary.SplitTags(entry.Tag)) Add(source);
        if (preferences is not null)
        {
            foreach (var route in preferences.CameraRoutes)
                if (!string.IsNullOrWhiteSpace(route?.TagOverride))
                    foreach (var source in MediaLibrary.SplitTags(route.TagOverride)) Add(source);
            if (preferences.MediaTags is not null)
                foreach (var source in preferences.MediaTags.Values) Add(source);
        }
        if (catalog is not null)
            foreach (var display in catalog.Displays)
                foreach (var layout in display.Layouts)
                    foreach (var element in layout.Elements)
                        if (!string.IsNullOrWhiteSpace(element.MediaTag)) Add(element.MediaTag);
        return names;
    }

    public MediaFeed? AddFeed(MediaFeedKind kind, string? name)
    {
        var clean = CleanName(name);
        if (clean.Length == 0) return null;
        if (Feeds.Any(feed => string.Equals(feed.Name, clean, StringComparison.OrdinalIgnoreCase))) return null;
        var feed = new MediaFeed
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = clean,
            Kind = kind,
            Source = kind == MediaFeedKind.Program ? "" : clean,
            Channel = kind == MediaFeedKind.Master ? MediaLibrary.MasterATag : ""
        };
        Feeds.Add(feed);
        return feed;
    }

    public bool RemoveFeed(MediaFeed? feed)
    {
        if (feed is null || feed.BuiltIn) return false;
        var removed = Feeds.Remove(feed);
        if (!removed) return false;
        if (string.Equals(ActiveProgramFeedId, feed.Id, StringComparison.OrdinalIgnoreCase))
        {
            ActiveProgramFeedId = "pgm-1";
            ActiveProgramSource = "";
            ProgramOnAir = false;
        }
        return true;
    }

    public bool RenameFeed(MediaFeed? feed, string? name)
    {
        if (feed is null || feed.BuiltIn) return false;
        var clean = CleanName(name);
        if (clean.Length == 0) return false;
        if (Feeds.Any(item => !ReferenceEquals(item, feed)
                && string.Equals(item.Name, clean, StringComparison.OrdinalIgnoreCase))) return false;
        var oldName = feed.Name;
        feed.Name = clean;
        if (string.IsNullOrWhiteSpace(feed.Source) || string.Equals(feed.Source, oldName, StringComparison.OrdinalIgnoreCase))
            feed.Source = clean;
        return true;
    }

    public FeedSource? AddSource(string? name, string kind = "Custom", string? path = "")
    {
        var clean = CleanName(name);
        if (clean.Length == 0) return null;
        var existing = Sources.FirstOrDefault(source => string.Equals(source.Name, clean, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) return existing;
        var added = new FeedSource { Name = clean, Kind = string.IsNullOrWhiteSpace(kind) ? "Custom" : kind, Path = (path ?? "").Trim(), Custom = true };
        Sources.Add(added);
        return added;
    }

    public bool RemoveSource(string? name)
    {
        var clean = CleanName(name);
        if (clean.Length == 0) return false;
        return Sources.RemoveAll(source => string.Equals(source.Name, clean, StringComparison.OrdinalIgnoreCase)) > 0;
    }

    /// <summary>Renames one source across saved feeds, sources and the active PGM source.</summary>
    public void ReplaceSource(string oldName, string newName)
    {
        var oldClean = CleanName(oldName);
        var newClean = CleanName(newName);
        if (oldClean.Length == 0 || newClean.Length == 0) return;
        Normalize();
        var source = Sources.FirstOrDefault(item => string.Equals(item.Name, oldClean, StringComparison.OrdinalIgnoreCase));
        if (source is not null)
        {
            source.Name = newClean;
            source.Custom = true;
        }
        else AddSource(newClean);
        foreach (var feed in Feeds)
            if (string.Equals(feed.Source, oldClean, StringComparison.OrdinalIgnoreCase)) feed.Source = newClean;
        if (string.Equals(ActiveProgramSource, oldClean, StringComparison.OrdinalIgnoreCase))
            ActiveProgramSource = newClean;
        Sources = Sources.GroupBy(item => item.Name, StringComparer.OrdinalIgnoreCase).Select(group => group.First()).ToList();
    }
}

/// <summary>Sends feeds and sources to the programme bus through the existing MediaSession/MediaPlayback routing.</summary>
public sealed class FeedManagerController
{
    readonly ScorebugCatalog _catalog;
    readonly MediaSession? _session;
    readonly FeedManagerStore _store;

    public FeedManagerController(ScorebugCatalog catalog, MediaSession? session, FeedManagerStore store)
    {
        _catalog = catalog;
        _session = session;
        _store = store;
    }

    public ScorebugCatalog Catalog => _catalog;
    public MediaSession? Session => _session;
    public FeedManagerStore Store => _store;

    public MediaEntry? EntryForSource(string? source)
    {
        if (_session is null || string.IsNullOrWhiteSpace(source)) return null;
        var wanted = MediaLibrary.NormalizeSource(source);
        var registered = _store.Sources.FirstOrDefault(item =>
            string.Equals(MediaLibrary.NormalizeSource(item.Name), wanted, StringComparison.OrdinalIgnoreCase));
        if (registered is not null && !string.IsNullOrWhiteSpace(registered.Path))
        {
            var byPath = _session.Library.FirstOrDefault(entry =>
                string.Equals(entry.Path, registered.Path, StringComparison.OrdinalIgnoreCase));
            if (byPath is not null) return byPath;
        }
        // GLOBAL names the output catch-all, not every item in the library: only media actually
        // tagged GLOBAL belongs to the GLOBAL source. Other sources keep usual match rules.
        var anyWanted = MediaLibrary.IsAnyTag(wanted);
        var matches = _session.Library.Where(entry => !entry.IsMicrophone && !entry.IsSpeaker
                && entry.TagList.Any(tag => anyWanted
                    ? MediaLibrary.IsAnyTag(tag)
                    : MediaLibrary.SourceMatches(wanted, tag)))
            .ToList();
        return matches.LastOrDefault(entry => entry.IsVideo) ?? matches.LastOrDefault();
    }

    /// <summary>
    /// Takes one feed to the programme bus. A regular or master feed sends its own source into the
    /// programme; a PGM feed sends the source loaded on that bus. Master feeds drive MASTER A or
    /// MASTER B so full-screen master video layers work for built-in and custom master feeds.
    /// </summary>
    public bool Send(MediaFeed? feed, out string message)
    {
        message = "";
        if (feed is null) { message = "FEED MANAGER · choose a feed first"; return false; }
        if (_session is null) { message = "FEED MANAGER · no media session is attached"; return false; }
        var sourceName = FeedManagerStore.CleanName(feed.Source);
        string outputTag;
        if (feed.Kind == MediaFeedKind.Program)
        {
            if (sourceName.Length == 0)
            {
                message = $"PGM · {feed.Name} has no source loaded; pick a source first";
                return false;
            }
            outputTag = sourceName;
        }
        else if (feed.Kind == MediaFeedKind.Master)
        {
            if (sourceName.Length == 0) sourceName = feed.Name;
            var channel = MediaLibrary.CanonicalMasterTag(feed.Channel);
            if (channel.Length == 0) channel = MediaLibrary.CanonicalMasterTag(feed.Name);
            if (channel.Length == 0) channel = MediaLibrary.MasterATag;
            outputTag = channel;
        }
        else
        {
            if (sourceName.Length == 0) sourceName = feed.Name;
            outputTag = feed.Name;
        }
        var entry = EntryForSource(sourceName);
        if (entry is null && feed.Kind == MediaFeedKind.Master && !string.Equals(sourceName, outputTag, StringComparison.OrdinalIgnoreCase))
            entry = EntryForSource(outputTag);
        if (entry is null)
        {
            message = $"PGM · no media or camera is assigned to source {sourceName}";
            return false;
        }
        _session.Play(entry, outputTag);
        var program = _store.EnsureProgramFeed();
        var programFeed = feed.Kind == MediaFeedKind.Program ? feed : program;
        _store.ActiveProgramFeedId = programFeed.Id;
        _store.ActiveProgramSource = feed.Kind == MediaFeedKind.Program ? outputTag : feed.Name;
        _store.ProgramOnAir = true;
        feed.LastSentUtc = DateTime.UtcNow.ToString("O");
        _store.Save();
        message = $"PGM · {_store.ActiveProgramSource} on air · {entry.Label} ({entry.KindLabel})"
            + (string.Equals(outputTag, _store.ActiveProgramSource, StringComparison.OrdinalIgnoreCase)
                ? "" : $" · drives {outputTag}");
        return true;
    }

    /// <summary>Renames a source in the saved feeds, media library, layout video boxes and preferences.</summary>
    public bool RenameSource(string? oldName, string? newName, out string message)
    {
        message = "";
        var oldClean = FeedManagerStore.CleanName(oldName);
        var newClean = FeedManagerStore.CleanName(newName);
        if (oldClean.Length == 0) { message = "SOURCE · choose a source first"; return false; }
        if (newClean.Length == 0) { message = "SOURCE · type a new name first"; return false; }
        if (string.Equals(oldClean, newClean, StringComparison.OrdinalIgnoreCase))
        {
            message = $"SOURCE · {oldClean} already has that name";
            return false;
        }
        if (_store.IsBuiltInSource(oldClean))
        {
            message = $"SOURCE · {oldClean} is built in and cannot be renamed";
            return false;
        }
        var all = _store.AllSourceNames(_session, PreferencesStore.Load(), _catalog);
        if (all.Any(name => string.Equals(name, newClean, StringComparison.OrdinalIgnoreCase)))
        {
            message = $"SOURCE · {newClean} already exists";
            return false;
        }
        var changed = 0;
        if (_session is not null)
        {
            foreach (var entry in _session.Library.ToList())
            {
                var parts = MediaLibrary.SplitTags(entry.Tag).ToList();
                if (!parts.Any(part => string.Equals(part, oldClean, StringComparison.OrdinalIgnoreCase))) continue;
                var renamed = parts.Select(part =>
                        string.Equals(part, oldClean, StringComparison.OrdinalIgnoreCase) ? newClean : part)
                    .Distinct(StringComparer.OrdinalIgnoreCase);
                _session.Retag(entry, string.Join(", ", renamed));
                changed++;
            }
        }
        static bool UsesSource(ScorebugElement element, string source) =>
            !string.IsNullOrWhiteSpace(element.MediaTag)
            && string.Equals(MediaLibrary.NormalizeTag(element.MediaTag), source, StringComparison.OrdinalIgnoreCase);
        foreach (var display in _catalog.Displays)
            foreach (var layout in display.Layouts)
            {
                var usesOld = layout.Elements.Any(element => UsesSource(element, oldClean))
                    || (layout.MainState?.Look?.Any(element => UsesSource(element, oldClean)) ?? false)
                    || layout.States.Any(state => state.Look?.Any(element => UsesSource(element, oldClean)) ?? false);
                if (!usesOld) continue;
                _catalog.UpdateLayout(layout.Id, edit =>
                {
                    foreach (var element in edit.Elements)
                        if (UsesSource(element, oldClean)) element.MediaTag = newClean;
                    if (edit.MainState?.Look is { } mainLook)
                        foreach (var element in mainLook)
                            if (UsesSource(element, oldClean)) element.MediaTag = newClean;
                    foreach (var state in edit.States)
                        if (state.Look is { } stateLook)
                            foreach (var element in stateLook)
                                if (UsesSource(element, oldClean)) element.MediaTag = newClean;
                });
                changed++;
            }
        try
        {
            var preferences = PreferencesStore.Load();
            var touched = false;
            foreach (var route in preferences.CameraRoutes)
            {
                if (route is null || route.Tags is null) continue;
                if (route.Tags.RemoveAll(tag => string.Equals(MediaLibrary.NormalizeTag(tag), oldClean, StringComparison.OrdinalIgnoreCase)) > 0)
                {
                    route.Tags.Add(newClean);
                    route.Tags = route.Tags.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    touched = true;
                }
            }
            if (preferences.MediaTags is not null)
                foreach (var key in preferences.MediaTags.Keys.ToList())
                    if (string.Equals(MediaLibrary.NormalizeTag(preferences.MediaTags[key]), oldClean, StringComparison.OrdinalIgnoreCase))
                    {
                        preferences.MediaTags[key] = newClean;
                        touched = true;
                    }
            for (var fill = 0; fill < 12; fill++)
                if (string.Equals(MediaLibrary.NormalizeTag(preferences.GetCameraFillTag(fill)), oldClean, StringComparison.OrdinalIgnoreCase))
                {
                    preferences.SetCameraFillTag(fill, newClean);
                    touched = true;
                }
            if (string.Equals(MediaLibrary.NormalizeTag(preferences.ReplayTag), oldClean, StringComparison.OrdinalIgnoreCase))
            {
                preferences.ReplayTag = newClean;
                _session?.SetReplayTag(newClean);
                touched = true;
            }
            if (touched) PreferencesStore.Save(preferences);
        }
        catch { }
        var sameNamedFeed = _store.Feeds.FirstOrDefault(feed => !feed.BuiltIn
            && string.Equals(feed.Name, oldClean, StringComparison.OrdinalIgnoreCase));
        if (sameNamedFeed is not null) _store.RenameFeed(sameNamedFeed, newClean);
        _store.ReplaceSource(oldClean, newClean);
        _store.Save();
        message = $"SOURCE RENAMED · {oldClean} → {newClean} · {changed} item{(changed == 1 ? "" : "s")} updated";
        return true;
    }
}
