using System.Text.Json;
using System.Windows.Threading;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// Owns one game's Stage 3 review library. The desktop window and the phone remote both talk to
/// this same hub, so a play logged from the tablet appears on the desk at once and a correction
/// made on either surface keeps the play's clip, drawings and place in every cutup.
/// </summary>
public sealed class ReviewHub
{
    readonly GameEngine _engine;
    readonly MediaSession _session;
    readonly Dispatcher _dispatcher;
    readonly object _gate = new();
    ReviewLibraryDocument? _document;
    string _gameId = "";
    string _path = "";
    bool _disposed;

    ReviewHub(GameEngine engine, MediaSession session, Dispatcher dispatcher)
    {
        _engine = engine;
        _session = session;
        _dispatcher = dispatcher;
        _engine.Changed += EngineChanged;
        _session.StateChanged += SessionChanged;
    }

    public static ReviewHub? Current { get; private set; }
    public GameEngine Engine => _engine;
    public MediaSession Session => _session;

    ReplaySelection? _activeSelection;
    string _activeMarkSignature = "";

    /// <summary>The active replay desk marked range, so logging from live carries the desk range.
    /// A changed range is written to the failover journal as soon as it is marked.</summary>
    public ReplaySelection? ActiveSelection
    {
        get => _activeSelection;
        set
        {
            _activeSelection = value;
            RecordActiveMark(value);
        }
    }

    void RecordActiveMark(ReplaySelection? selection)
    {
        if (selection is null) return;
        var markIn = Math.Max(0, selection.MarkInBack);
        var markOut = Math.Max(0, selection.MarkOutBack);
        var signature = $"{markIn:0.###}|{markOut:0.###}|{selection.CameraIndex}";
        if (string.Equals(signature, _activeMarkSignature, StringComparison.Ordinal)) return;
        _activeMarkSignature = signature;
        if (markIn <= 0.001 && markOut <= 0.001) return;
        try
        {
            ReviewAuditWiring.RecordReviewMark(_gameId, "", markIn, markOut, selection.CameraIndex,
                note: "Replay Booth mark");
        }
        catch { /* the desk must keep working even if the journal cannot be written */ }
    }

    public event Action? Changed;

    /// <summary>Raised after a direct document edit is saved (views, cutups, publishes) so Work
    /// Together sends the library even when no hub helper method made the change.</summary>
    public event Action? Saved;

    public string GameId
    {
        get
        {
            return OnUi(() =>
            {
                EnsureGame();
                return _gameId;
            });
        }
    }

    public ReviewLibraryDocument Document
    {
        get
        {
            return OnUi(() =>
            {
                EnsureGame();
                return _document!;
            });
        }
    }

    public static ReviewHub Attach(GameEngine engine, MediaSession session)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(session);
        if (Current is { } existing && ReferenceEquals(existing._engine, engine) && ReferenceEquals(existing._session, session))
            return existing;
        if (Current is { } previous) Detach(previous);
        var dispatcher = Dispatcher.CurrentDispatcher;
        var hub = new ReviewHub(engine, session, dispatcher);
        Current = hub;
        hub.OnUi(() =>
        {
            hub.EnsureGame();
            return true;
        });
        return hub;
    }

    public static void Detach(ReviewHub hub)
    {
        if (hub is null) return;
        try { hub.Save(); } catch { }
        hub._disposed = true;
        hub._engine.Changed -= hub.EngineChanged;
        hub._session.StateChanged -= hub.SessionChanged;
        if (ReferenceEquals(Current, hub)) Current = null;
    }

    /// <summary>Logs the current live play, filling it from the game state and the marked replay range.</summary>
    public PlayRecord LogCurrent(ReplaySelection? selection = null)
    {
        return OnUi(() =>
        {
            EnsureGame();
            var chosen = selection ?? ActiveSelection;
            var play = PlayRecord.FromGameState(_engine.State, _gameId, chosen);
            _document!.AddPlay(play);
            SaveInternal();
            ReviewAuditWiring.AuditLog($"{play.Label} · {play.TitleLine}"
                + (chosen is null ? "" : $" · range {chosen.MarkInBack:0.0}s–{chosen.MarkOutBack:0.0}s"));
            if (chosen is not null && (chosen.MarkInBack > 0.001 || chosen.MarkOutBack > 0.001 || chosen.CameraIndex >= 0))
                ReviewAuditWiring.RecordReviewMark(_gameId, play.Id, chosen.MarkInBack, chosen.MarkOutBack,
                    chosen.CameraIndex, note: $"Logged {play.Label}");
            RaiseChanged();
            return play.Copy();
        });
    }

    /// <summary>Corrects a play by id. Its clip, drawings, creation time and cutup place stay.</summary>
    public PlayRecord? UpdatePlay(PlayRecord play)
    {
        ArgumentNullException.ThrowIfNull(play);
        return OnUi(() =>
        {
            EnsureGame();
            var copy = play.Copy();
            if (_document!.FindPlay(copy.Id) is null) return null;
            var updated = _document.UpdatePlay(copy);
            if (updated is null) return null;
            SaveInternal();
            ReviewAuditWiring.AuditAction("Play updated", $"{updated.Label} · {updated.TitleLine}");
            RaiseChanged();
            return updated.Copy();
        });
    }

    public bool DeletePlay(string playId)
    {
        if (string.IsNullOrWhiteSpace(playId)) return false;
        return OnUi(() =>
        {
            EnsureGame();
            var existing = _document!.FindPlay(playId);
            if (!_document.DeletePlay(playId)) return false;
            SaveInternal();
            ReviewAuditWiring.AuditDelete(existing is null ? $"Play {playId}" : $"Play {existing.Label} · {existing.TitleLine}");
            RaiseChanged();
            return true;
        });
    }

    /// <summary>A thread-safe copy of the library, for readers such as the phone remote.</summary>
    public ReviewLibraryDocument Snapshot()
    {
        return OnUi(() =>
        {
            EnsureGame();
            var live = _document!;
            return new ReviewLibraryDocument
            {
                SchemaVersion = live.SchemaVersion,
                GameId = live.GameId,
                Plays = live.Plays.Select(play => play.Copy()).ToList(),
                Views = live.Views.Select(view => view.Copy()).ToList(),
                Cutups = live.Cutups.Select(cutup => cutup.Copy()).ToList(),
                Publishes = live.Publishes.Select(publish => publish.Copy()).ToList()
            };
        });
    }

    public void Save()
    {
        if (_disposed) return;
        var changed = OnUi(() =>
        {
            EnsureGame();
            var before = Digest();
            SaveInternal();
            return !string.Equals(before, Digest(), StringComparison.Ordinal);
        });
        if (!changed) return;
        if (_dispatcher.CheckAccess()) Saved?.Invoke();
        else _dispatcher.BeginInvoke(new Action(() => Saved?.Invoke()));
    }

    /// <summary>Applies another machine's review library. The whole document is replaced by the
    /// newer shared section and saved to its game file; a current-game change repaints the desks.</summary>
    public bool ApplyRemote(ReviewLibraryDocument? incoming)
    {
        if (incoming is null) return false;
        return OnUi(() =>
        {
            if (_disposed) return false;
            EnsureGame();
            var copy = incoming;
            copy.Normalize();
            var remoteGame = string.IsNullOrWhiteSpace(copy.GameId) ? _gameId : copy.GameId.Trim();
            copy.GameId = remoteGame;
            var path = ReviewLibraryStore.PathForGame(remoteGame);
            lock (_gate) { ReviewLibraryStore.Save(copy, path); }
            if (!string.Equals(remoteGame, _gameId, StringComparison.OrdinalIgnoreCase)) return true;
            _document = copy;
            _path = path;
            RaiseChanged();
            return true;
        });
    }

    string Digest() => _document is null ? "" : JsonSerializer.Serialize(_document);

    /// <summary>Adds any b1.3 marked replays that are not in the log yet and returns how many were added.</summary>
    public int MergeLegacyReplays()
    {
        return OnUi(() =>
        {
            EnsureGame();
            var added = MergeLegacyInternal();
            if (added > 0)
            {
                SaveInternal();
                RaiseChanged();
            }
            return added;
        });
    }

    /// <summary>Forces a reload from disk after an external edit (for example a restored backup).</summary>
    public void Reload()
    {
        OnUi(() =>
        {
            if (_disposed) return false;
            _document = null;
            EnsureGame();
            RaiseChanged();
            return true;
        });
    }

    void EngineChanged()
    {
        if (_disposed) return;
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(new Action(EngineChanged));
            return;
        }
        var before = _gameId;
        EnsureGame();
        if (!string.Equals(before, _gameId, StringComparison.OrdinalIgnoreCase))
        {
            RaiseChanged();
            return;
        }
        var merged = MergeLegacyInternal();
        if (merged > 0)
        {
            SaveInternal();
            RaiseChanged();
        }
    }

    void SessionChanged()
    {
        if (_disposed) return;
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(new Action(SessionChanged));
            return;
        }
        EnsureGame();
        var merged = MergeLegacyInternal();
        if (merged > 0)
        {
            SaveInternal();
            RaiseChanged();
        }
    }

    void EnsureGame()
    {
        if (_disposed) return;
        var desired = (_engine.State.GameId ?? "").Trim();
        if (desired.Length == 0) desired = "game";
        if (_document is not null && string.Equals(desired, _gameId, StringComparison.OrdinalIgnoreCase)) return;
        if (_document is not null) SaveInternal();
        _gameId = desired;
        _path = ReviewLibraryStore.PathForGame(desired);
        lock (_gate)
        {
            _document = ReviewLibraryStore.Load(_path, _gameId);
        }
        var added = MergeLegacyInternal();
        if (added > 0) SaveInternal();
    }

    int MergeLegacyInternal()
    {
        if (_document is null || _session is null) return 0;
        var legacy = new List<LegacyReplayInfo>();
        foreach (var entry in _session.Library)
        {
            if (entry is null || entry.IsCamera || entry.IsMicrophone || entry.IsSpeaker) continue;
            if (entry.ReplayRating <= 0) continue;
            legacy.Add(new LegacyReplayInfo(entry.Path, entry.ReplayTags, entry.ReplayRating,
                entry.ReplayClock, entry.ReplayPeriod, entry.ReplayScore, entry.Label));
        }
        return PlayMigration.MergeLegacyReplays(_document, _gameId, _engine.State, legacy);
    }

    void SaveInternal()
    {
        if (_document is null || _path.Length == 0) return;
        lock (_gate)
        {
            ReviewLibraryStore.Save(_document, _path);
        }
    }

    void RaiseChanged()
    {
        if (_disposed) return;
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(new Action(RaiseChanged));
            return;
        }
        Changed?.Invoke();
    }

    T OnUi<T>(Func<T> action)
    {
        if (_dispatcher.CheckAccess()) return action();
        return _dispatcher.Invoke(action);
    }
}
