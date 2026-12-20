using System.IO;
using System.Windows;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// One door for Stage 5 review-product audit and archive actions. The console calls
/// <see cref="Attach"/> with its live operations store, so review actions join the same audit
/// trail scoring already writes. When a surface acts before the console attaches (or in a test),
/// the operations file is loaded and saved directly so the entry is not lost.
/// </summary>
public static class ReviewAuditWiring
{
    static readonly object Gate = new();
    static OperationsStore? _attached;

    /// <summary>Uses the console's operations store for review audit and archive records.</summary>
    public static OperationsStore? Attach(OperationsStore? store)
    {
        lock (Gate)
        {
            var previous = _attached;
            _attached = store;
            return previous;
        }
    }

    public static OperationsStore? Attached
    {
        get { lock (Gate) return _attached; }
    }

    static T WithStore<T>(Func<OperationsStore, T> action)
    {
        // Touchline's remote server works on a background thread. When the console's store is
        // attached, marshal the write to the UI thread so it cannot race Operations window edits.
        if (_attached is not null && Application.Current is { Dispatcher: { } dispatcher }
            && !dispatcher.CheckAccess())
            return dispatcher.Invoke(() => WithStore(action));
        lock (Gate)
        {
            var store = _attached ?? new OperationsStore();
            var result = action(store);
            store.Save();
            return result;
        }
    }

    static void WithStore(Action<OperationsStore> action) =>
        WithStore<object?>(store => { action(store); return null; });

    public static void AuditAction(string action, string detail = "") =>
        WithStore(store => store.RecordReview(action, detail));

    public static void AuditMark(string detail = "") =>
        WithStore(store => ReviewAudit.Mark(store.Audit, detail));

    public static void AuditLog(string detail = "") =>
        WithStore(store => ReviewAudit.Log(store.Audit, detail));

    public static void AuditDraw(string detail = "") =>
        WithStore(store => ReviewAudit.Draw(store.Audit, detail));

    public static void AuditPublish(string detail = "") =>
        WithStore(store => ReviewAudit.Publish(store.Audit, detail));

    public static void AuditDelete(string detail = "") =>
        WithStore(store => ReviewAudit.Delete(store.Audit, detail));

    public static void AuditArchive(string detail = "") =>
        WithStore(store => ReviewAudit.Archive(store.Audit, detail));

    public static void AuditRestore(string detail = "") =>
        WithStore(store => ReviewAudit.Restore(store.Audit, detail));

    public static void AuditFailover(string detail = "") =>
        WithStore(store => ReviewAudit.Failover(store.Audit, detail));

    /// <summary>Writes the start of a marked range to the failover journal immediately and records
    /// who marked it. The range survives a power cut or a failover before it is completed.</summary>
    public static ReviewMark BeginReviewMark(string gameId, string playId, double markInBack,
        double markOutBack = 0, int cameraIndex = -1, string? machine = null, string? note = null)
    {
        return WithStore(store =>
        {
            var who = string.IsNullOrWhiteSpace(machine) ? store.Audit.Actor : machine.Trim();
            var mark = store.ReviewJournal().BeginMark(gameId, playId, who, markInBack, markOutBack,
                cameraIndex);
            if (!string.IsNullOrWhiteSpace(note))
            {
                mark.Note = note.Trim();
                store.ReviewJournal().Append(mark);
            }
            ReviewAudit.Mark(store.Audit,
                $"{MarkLabel(gameId, playId)} · {mark.MarkInBack:0.0}s–{mark.MarkOutBack:0.0}s"
                + (mark.Note.Length == 0 ? "" : " · " + mark.Note));
            return mark;
        });
    }

    public static ReviewMark? CompleteReviewMark(string? markId, double markOutBack, string? note = null)
    {
        return WithStore(store =>
        {
            var journal = store.ReviewJournal();
            var mark = journal.CompleteMark(markId, markOutBack, note);
            if (mark is null) return null;
            ReviewAudit.Mark(store.Audit,
                $"{MarkLabel(mark.GameId, mark.PlayId)} · {mark.MarkInBack:0.0}s–{mark.MarkOutBack:0.0}s"
                + (mark.Note.Length == 0 ? "" : " · " + mark.Note));
            return mark;
        });
    }

    /// <summary>Records one finished marked range in a single atomic journal write.</summary>
    public static ReviewMark RecordReviewMark(string gameId, string playId, double markInBack,
        double markOutBack, int cameraIndex = -1, string? machine = null, string? note = null,
        string? markId = null)
    {
        return WithStore(store =>
        {
            var who = string.IsNullOrWhiteSpace(machine) ? store.Audit.Actor : machine.Trim();
            var mark = new ReviewMark
            {
                Id = string.IsNullOrWhiteSpace(markId) ? Guid.NewGuid().ToString("N") : markId.Trim(),
                GameId = gameId ?? "",
                PlayId = playId ?? "",
                Machine = who,
                MarkInBack = markInBack,
                MarkOutBack = markOutBack,
                CameraIndex = cameraIndex,
                Complete = true,
                Note = note ?? "",
                At = DateTimeOffset.Now
            };
            store.ReviewJournal().Append(mark);
            ReviewAudit.Mark(store.Audit,
                $"{MarkLabel(mark.GameId, mark.PlayId)} · {mark.MarkInBack:0.0}s–{mark.MarkOutBack:0.0}s"
                + (mark.Note.Length == 0 ? "" : " · " + mark.Note));
            return mark;
        });
    }

    static string MarkLabel(string? gameId, string? playId)
    {
        var game = (gameId ?? "").Trim();
        var play = (playId ?? "").Trim();
        if (play.Length == 0) play = game.Length == 0 ? "live range" : game;
        return $"Play {play}";
    }

    /// <summary>Stores a published cutup's recipe and archived clip list alongside its audit
    /// entry so it can be re-exported after the source game is archived or removed.</summary>
    public static ArchivedCutup RecordPublishedCutup(ReviewLibraryDocument document, Cutup cutup,
        IEnumerable<PlayRecord>? plays, PublishRecord? publish)
    {
        return WithStore(store =>
        {
            var recipe = CutupArchiveRecipe.Create(document, cutup, plays);
            var recipeJson = recipe.Serialize();
            var archived = store.House.Cutups.FirstOrDefault(item =>
                string.Equals(item.CutupId, cutup.Id, StringComparison.OrdinalIgnoreCase));
            if (archived is null)
            {
                archived = new ArchivedCutup { CutupId = cutup.Id };
                store.House.Cutups.Insert(0, archived);
            }
            archived.GameId = document.GameId ?? "";
            archived.GameName = string.IsNullOrWhiteSpace(cutup.Name) ? archived.GameName : cutup.Name;
            archived.Name = cutup.Name;
            archived.RecipeJson = recipeJson;
            archived.ArchivedClips = recipe.ClipPaths.Values.Where(path => !string.IsNullOrWhiteSpace(path))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (publish is not null)
            {
                archived.OutputPath = publish.Outputs.FirstOrDefault() ?? archived.OutputPath;
                archived.PublishedAt = publish.At;
            }
            archived.State = CutupArchiveState.Published;
            archived.Normalize();
            if (store.House.Cutups.Count > 4096) store.House.Cutups.RemoveRange(4096, store.House.Cutups.Count - 4096);
            var detail = $"{archived.Name} · {recipe.Plays.Count} play{(recipe.Plays.Count == 1 ? "" : "s")}"
                + (publish is null ? "" : $" · {publish.Kind} · {publish.Outputs.FirstOrDefault()}");
            ReviewAudit.Publish(store.Audit, detail);
            return archived;
        });
    }

    public static List<ArchivedCutup> ArchivedCutups()
    {
        lock (Gate)
        {
            var store = _attached ?? new OperationsStore();
            return store.House.Cutups.Select(cutup => new ArchivedCutup
            {
                Schema = cutup.Schema, CutupId = cutup.CutupId, GameId = cutup.GameId,
                GameName = cutup.GameName, Name = cutup.Name, RecipeJson = cutup.RecipeJson,
                ArchivedClips = cutup.ArchivedClips.ToList(), OutputPath = cutup.OutputPath,
                State = cutup.State, PublishedAt = cutup.PublishedAt
            }).ToList();
        }
    }

    public static ArchivedCutup? FindArchivedCutup(string? cutupId)
    {
        if (string.IsNullOrWhiteSpace(cutupId)) return null;
        return ArchivedCutups().FirstOrDefault(cutup =>
            string.Equals(cutup.CutupId, cutupId.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Reports every play, cutup and publish that still references a clip. Callers must
    /// show this before deleting media so a published cutup is never broken silently.</summary>
    public static MediaReferenceReport CheckClipDeletion(string? clipPath,
        ReviewLibraryDocument? document = null)
    {
        var source = document ?? ReviewHub.Current?.Snapshot();
        if (source is null) return new MediaReferenceReport { ClipPath = (clipPath ?? "").Trim() };
        return source.CheckClipDeletion(clipPath);
    }

    /// <summary>True when the clip can be deleted without breaking a play, cutup or published cutup.
    /// When it is referenced, <paramref name="message"/> names the references to report first.</summary>
    public static bool CanDeleteMedia(string? clipPath, out string message,
        ReviewLibraryDocument? document = null)
    {
        var report = CheckClipDeletion(clipPath, document);
        if (report.SafeToDelete)
        {
            message = "No play, cutup or published cutup references this clip.";
            return true;
        }
        message = "Delete refused: " + report.Summary
            + ". Remove it from those cutups or re-publish them first.";
        return false;
    }

    public static void AuditMediaDeleted(string? clipPath, string? detail = null)
    {
        var path = (clipPath ?? "").Trim();
        AuditDelete($"Media {Path.GetFileName(path)}"
            + (string.IsNullOrWhiteSpace(detail) ? "" : " · " + detail)
            + (path.Length == 0 ? "" : " · " + path));
    }
}
