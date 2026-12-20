using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>Why the shared replay desk files changed.</summary>
public enum ReplayLiveReloadReason
{
    /// <summary>A Work Together peer applied its replay section.</summary>
    PeerUpdate,
    /// <summary>The replay files on disk changed while the windows were open.</summary>
    FilesChanged
}

/// <summary>
/// One notification point for the shared replay desk files (replay-booth.json,
/// replay-sequences.json and replay-switch.json). Work Together calls <see cref="NotifyPeerUpdate"/>
/// after <see cref="CollabReplay.Apply"/> has written them, and a light file watcher catches files
/// replaced on disk outside the app. Open Replay Booth and Replay Switch windows subscribe and
/// reload in place instead of waiting to be closed and opened again.
/// </summary>
public static class ReplayLiveReload
{
    static readonly object Gate = new();
    static readonly string[] WatchedFiles =
    [
        "replay-booth.json", "replay-sequences.json", "replay-switch.json"
    ];

    static FileSystemWatcher? _watcher;
    static Timer? _debounce;
    static DateTime _suppressUntil = DateTime.MinValue;
    static bool _watcherTried;

    /// <summary>Raised on the UI dispatcher after the shared replay data changed.</summary>
    public static event Action<ReplayLiveReloadReason>? Changed;

    /// <summary>Increments on every shared replay reload so a subscriber can skip duplicate work.</summary>
    public static long Version { get; private set; }

    /// <summary>
    /// Work Together just wrote the replay files and replay preferences. Notify every open replay
    /// desk and suppress the file watcher so one update never fires twice.
    /// </summary>
    public static void NotifyPeerUpdate()
    {
        SuppressLocalWrites(TimeSpan.FromMilliseconds(700));
        Version++;
        Raise(ReplayLiveReloadReason.PeerUpdate);
    }

    /// <summary>
    /// Marks an in-app write as local so the watcher ignores it. Replay stores call this before
    /// saving; a window then never reloads its own edit or echoes it back.
    /// </summary>
    public static void SuppressLocalWrites(TimeSpan? duration = null)
    {
        var span = duration is { } requested && requested > TimeSpan.Zero
            ? requested
            : TimeSpan.FromMilliseconds(500);
        lock (Gate)
        {
            var until = DateTime.UtcNow + span;
            if (until > _suppressUntil) _suppressUntil = until;
        }
        EnsureWatcher();
    }

    /// <summary>Copies the replay-only preferences from disk onto a window's copy of the preferences.</summary>
    public static void CopySharedPreferences(UserPreferences? target)
    {
        if (target is null) return;
        var saved = PreferencesStore.Load();
        target.ReplaySeconds = saved.ReplaySeconds;
        target.ReplaySpeed = saved.ReplaySpeed;
        target.ReplaySwitchVideo = saved.ReplaySwitchVideo ?? "";
        target.ReplaySwitchVideoCutSeconds = saved.ReplaySwitchVideoCutSeconds;
        target.ReplaySwitchTransition = saved.ReplaySwitchTransition ?? "Camera";
        target.ReplaySwitchTransitionSeconds = saved.ReplaySwitchTransitionSeconds;
        target.ReplayTag = saved.ReplayTag ?? MediaLibrary.ReplayTagName;
        target.ReplayBoothColumns = saved.ReplayBoothColumns;
        target.ReplayBoothOrder = [.. saved.ReplayBoothOrder ?? []];
        target.ReplayBoothHidden = [.. saved.ReplayBoothHidden ?? []];
        target.ReplaySwitchAutoUpdate = saved.ReplaySwitchAutoUpdate;
        target.ReplaySwitchUpdateSeconds = saved.ReplaySwitchUpdateSeconds;
        target.ReplayBoothShowLabels = saved.ReplayBoothShowLabels;
        CameraFeed.ReplayWindowSeconds = Math.Clamp(saved.ReplaySeconds, 10, 900);
    }

    static void EnsureWatcher()
    {
        lock (Gate)
        {
            if (_watcherTried) return;
            _watcherTried = true;
            try
            {
                var root = AppPaths.Root;
                Directory.CreateDirectory(root);
                var watcher = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName
                        | NotifyFilters.CreationTime | NotifyFilters.Size,
                    EnableRaisingEvents = true
                };
                watcher.Changed += (_, args) => OnFileEvent(args);
                watcher.Created += (_, args) => OnFileEvent(args);
                watcher.Deleted += (_, args) => OnFileEvent(args);
                watcher.Renamed += (_, args) => { if (IsWatched(args.Name) || IsWatched(args.OldName)) Schedule(); };
                watcher.Error += (_, _) => RestartWatcher(watcher);
                _watcher = watcher;
            }
            catch
            {
                // A missing or inaccessible watch folder must never stop the replay desk. Work
                // Together still delivers updates through NotifyPeerUpdate.
                _watcher = null;
            }
        }
    }

    static bool IsWatched(string? name) =>
        !string.IsNullOrEmpty(name)
        && WatchedFiles.Any(file => string.Equals(file, name, StringComparison.OrdinalIgnoreCase));

    static void OnFileEvent(FileSystemEventArgs args)
    {
        if (!IsWatched(args.Name)) return;
        Schedule();
    }

    static void Schedule()
    {
        lock (Gate)
        {
            if (DateTime.UtcNow < _suppressUntil) return;
            _debounce ??= new Timer(_ => FireFromWatcher(), null, Timeout.Infinite, Timeout.Infinite);
            _debounce.Change(160, Timeout.Infinite);
        }
    }

    static void FireFromWatcher()
    {
        lock (Gate)
        {
            if (DateTime.UtcNow < _suppressUntil) return;
        }
        Version++;
        Raise(ReplayLiveReloadReason.FilesChanged);
    }

    static void RestartWatcher(FileSystemWatcher broken)
    {
        lock (Gate)
        {
            try { broken.Dispose(); } catch { }
            if (ReferenceEquals(_watcher, broken))
            {
                _watcher = null;
                _watcherTried = false;
            }
        }
    }

    static void Raise(ReplayLiveReloadReason reason)
    {
        var handlers = Changed?.GetInvocationList();
        if (handlers is null || handlers.Length == 0) return;
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            Invoke(handlers, reason);
            return;
        }
        dispatcher.BeginInvoke(new Action(() => Invoke(handlers, reason)));
    }

    static void Invoke(Delegate[] handlers, ReplayLiveReloadReason reason)
    {
        foreach (var handler in handlers)
        {
            if (handler is not Action<ReplayLiveReloadReason> callback) continue;
            try { callback(reason); }
            catch
            {
                // One closed or broken window must never stop the other replay desks updating.
            }
        }
    }
}
