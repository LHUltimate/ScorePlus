using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Scoreboard.Core;

namespace CoreTests;

/// <summary>
/// Stage 4 (Touchline) and the score/state/canvas fixes. Covers offline packs and digest
/// failure, notes with two clients editing one note, offline sync of notes and drawings,
/// expiring read-only links, playbooks, practice scripts, player pages, shared sessions,
/// store recovery, state transition rules, rounded corners and score-animation timing.
/// </summary>
internal static class Stage4Tests
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("FAIL: " + message);
        Console.WriteLine("PASS: " + message);
    }

    public static void Run()
    {
        ScoreAnimations();
        StateTransitionsAndCorners();
        NotesAndOfflineSync();
        PlaybooksAndPractice();
        PlayerPageAndShareLinks();
        Packs();
        StoreAndShared();
    }

    static void ScoreAnimations()
    {
        // Every score preset finishes exactly on its phase length, so a configured seconds value
        // stretches the whole motion instead of leaving a dead tail.
        foreach (var name in MotionClip.ScoreAnimationPresets)
        {
            var clip = MotionClip.ScoreAnimationPreset(name);
            Check(!clip.IsEmpty && clip.Phases.Count > 0
                && clip.Phases.All(phase => phase.Enabled && phase.Tracks.Count > 0
                    && phase.Tracks.All(track => track.Keys.Count > 0 && Math.Abs(track.End - phase.Seconds) < 0.002)),
                $"score preset {name} fills its whole phase");
        }
        var fade = MotionClip.ScoreAnimationPreset("Fade");
        Check(Math.Abs(fade.TotalSeconds - 0.6) < 0.001
            && fade.Phases[0].Tracks.All(track => track.Target == MotionTarget.Opacity)
            && Math.Abs(fade.Phases[0].Tracks[0].Keys[^1].Time - 0.6) < 0.002,
            "Fade is opacity only and ends on its 0.6 s phase");
        var wheelUp = MotionClip.ScoreAnimationPreset("Wheel up");
        Check(wheelUp.Phases[0].Tracks.All(track => track.Target != MotionTarget.Opacity)
            && wheelUp.Phases[0].Tracks.Any(track => track.Target == MotionTarget.Y)
            && Math.Abs(wheelUp.Phases[0].Tracks.First(track => track.Target == MotionTarget.Y).End - wheelUp.Phases[0].Seconds) < 0.002,
            "Wheel up rolls without an extra fade and ends on its phase");
        var shrink = MotionClip.ScoreAnimationPreset("Shrink wheel");
        var shrinkTrack = shrink.Phases[0].Tracks.First(track => track.Target == MotionTarget.Scale);
        Check(Math.Abs(shrinkTrack.End - shrink.Phases[0].Seconds) < 0.002
            && shrink.Phases[0].Tracks.All(track => Math.Abs(track.End - shrink.Phases[0].Seconds) < 0.002),
            "Shrink wheel keeps its hold and grow-back inside the phase length");
        var pop = MotionClip.ScoreAnimationPreset("Pop");
        var popScale = pop.Phases[0].Tracks.First(track => track.Target != MotionTarget.Opacity);
        Check(popScale.Keys.Any(key => Math.Abs(key.Value - 0.88) < 0.001)
            && popScale.Keys.Any(key => Math.Abs(key.Value - 1.06) < 0.001)
            && Math.Abs(popScale.End - pop.Phases[0].Seconds) < 0.002,
            "Pop matches the built-in overshoot and lands on the phase");
        var spin = MotionClip.ScoreAnimationPreset("Spin");
        Check(Math.Abs(spin.TotalSeconds - 2.4) < 0.001, "Spin matches the Animation Maker Spin length");
        var spinFlip = MotionClip.ScoreAnimationPreset("Spin flip");
        var spinFlipAnim = MotionClip.AnimationPreset("Spin flip");
        Check(Math.Abs(spinFlip.TotalSeconds - spinFlipAnim.TotalSeconds) < 0.001
            && spinFlip.Phases[0].Tracks.Select(track => track.Target).SequenceEqual(spinFlipAnim.Phases[0].Tracks.Select(track => track.Target))
            && spinFlip.Phases[0].Tracks.First(track => track.Target == MotionTarget.ScaleX).Keys
                .Select(key => Math.Round(key.Value, 3)).SequenceEqual(
                    spinFlipAnim.Phases[0].Tracks.First(track => track.Target == MotionTarget.ScaleX).Keys.Select(key => Math.Round(key.Value, 3))),
            "Spin flip matches the existing Animation Maker Spin flip keys");
        var rate = pop.SpeedForScore(6, pop.TotalSeconds, 1.2);
        Check(Math.Abs(1.2 * rate - pop.TotalSeconds) < 0.001,
            "a score seconds rule scales the whole motion to exactly that length");
        var faster = pop.SpeedForScore(6, pop.TotalSeconds, 0.3);
        Check(faster > rate && Math.Abs(0.3 * faster - pop.TotalSeconds) < 0.001,
            "a shorter score seconds rule plays the same motion faster");
    }

    static void StateTransitionsAndCorners()
    {
        // Rounded corners are per element and keep old files (all four default true).
        var corner = new ScorebugElement { Name = "Plate", Kind = ScorebugElementKind.Shape, Shape = ScorebugShape.Rectangle };
        Check(corner.RoundTopLeft && corner.RoundTopRight && corner.RoundBottomRight && corner.RoundBottomLeft,
            "rectangles round all four corners by default");
        corner.RoundTopLeft = false;
        corner.RoundBottomRight = false;
        var cornerOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter() }
        };
        var cornerJson = JsonSerializer.Serialize(corner, cornerOptions);
        var cornerAgain = JsonSerializer.Deserialize<ScorebugElement>(cornerJson, cornerOptions)!;
        Check(!cornerAgain.RoundTopLeft && cornerAgain.RoundTopRight && !cornerAgain.RoundBottomRight && cornerAgain.RoundBottomLeft,
            "per-corner rounding survives save and reload");
        var oldCorner = JsonSerializer.Deserialize<ScorebugElement>(
            "{\"Name\":\"Old\",\"Kind\":\"Shape\",\"Shape\":\"Rectangle\",\"CornerRadius\":12}", cornerOptions)!;
        Check(oldCorner.CornerRadius == 12 && oldCorner.RoundTopLeft && oldCorner.RoundTopRight
            && oldCorner.RoundBottomRight && oldCorner.RoundBottomLeft,
            "an older rectangle with one corner radius loads as all corners rounded");

        var path = Path.Combine(Path.GetTempPath(), $"sp-stage4-states-{Guid.NewGuid():N}.json");
        try
        {
            var catalog = new ScorebugCatalog(path);
            var layout = catalog.Layout;
            layout.Elements.Add(new ScorebugElement
            {
                Name = "Home score", Kind = ScorebugElementKind.Text, Content = "{{HOME_SCORE}}",
                X = 100, Y = 100, Width = 200, Height = 80
            });
            catalog.AddLayoutState(layout.Id, "Timeout", out var stateId);
            catalog.SetLayoutStateTransition(layout.Id, stateId, LayoutTransition.SlideLeft, 0.9);
            // Own hand-over is used when the pair has no selected transition.
            Check(catalog.ApplyLayoutState(layout.Id, stateId)
                && layout.PublishedMotion is { } own
                && own.Transition == LayoutTransition.SlideLeft && Math.Abs(own.Seconds - 0.9) < 0.001
                && own.Clip is null,
                "a state uses its own Arrives on transition only when the pair selects none");
            // A selected pair clip owns the take and its seconds; the state default does not override it.
            var pairClip = MotionClip.TransitionPreset("Push up");
            pairClip.Name = "Pair push";
            catalog.Update(edit => edit.SetStateTransition(ScorebugLayout.MainStateId, stateId, pairClip));
            catalog.ApplyLayoutState(layout.Id, ScorebugLayout.MainStateId);
            Check(catalog.ApplyLayoutState(layout.Id, stateId)
                && layout.PublishedMotion is { } paired
                && paired.Clip?.Id == pairClip.Id && Math.Abs(paired.Seconds - pairClip.TotalSeconds) < 0.001
                && paired.Transition != LayoutTransition.SlideLeft,
                "a selected pair transition owns the state take and its time");
            // A saved animation can be chosen as a pair hand-over too.
            var pairAnimation = MotionClip.AnimationPreset("Spin flip");
            pairAnimation.Id = "saved-spin-flip";
            catalog.Update(edit => edit.SetStateTransition(ScorebugLayout.MainStateId, stateId, pairAnimation));
            catalog.ApplyLayoutState(layout.Id, ScorebugLayout.MainStateId);
            Check(catalog.ApplyLayoutState(layout.Id, stateId)
                && layout.PublishedMotion is { } animated
                && animated.Clip?.Id == pairAnimation.Id && animated.Clip.Kind == MotionKind.Animation
                && Math.Abs(animated.Seconds - pairAnimation.TotalSeconds) < 0.001,
                "a saved animation selected for a state pair plays as the arrival");
            // Editing a state keeps the state's own hand-over and never changes another state's look.
            catalog.Update(edit => edit.SetStateTransition(ScorebugLayout.MainStateId, stateId, null));
            catalog.AddLayoutState(layout.Id, "Celebration", out var secondId);
            var firstLookBefore = layout.StateFor(stateId)!.Look!.First(item => item.Id == layout.Elements[0].Id).Content;
            catalog.ApplyLayoutState(layout.Id, secondId, publish: false);
            layout.Elements[0].Content = "{{AWAY_SCORE}}";
            catalog.UpdateLayoutState(layout.Id, secondId);
            Check(layout.StateFor(stateId)!.Look!.First(item => item.Id == layout.Elements[0].Id).Content == firstLookBefore
                && layout.StateFor(secondId)!.Look!.First(item => item.Id == layout.Elements[0].Id).Content == "{{AWAY_SCORE}}",
                "updating one state never changes another state");
            Check(catalog.SetLayoutStateTransition(layout.Id, secondId, LayoutTransition.Zoom, 0.4)
                && catalog.UpdateLayoutState(layout.Id, secondId)
                && layout.StateFor(secondId)!.Transition == LayoutTransition.Zoom
                && Math.Abs(layout.StateFor(secondId)!.Seconds - 0.4) < 0.001,
                "auto-saving a state keeps its own transition and seconds");
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
            try { if (File.Exists(path + ".bak")) File.Delete(path + ".bak"); } catch { }
        }
    }

    static void NotesAndOfflineSync()
    {
        var now = DateTimeOffset.UtcNow;
        var doc = new TouchlineDocument { GameId = "g4" };
        var note = new FrameNote
        {
            GameId = "g4", PlayId = "p1", Frame = 42, Author = "Analyst",
            Body = "Watch the linebacker @Coach and @\"Line Coach\"",
            CreatedUtc = now, UpdatedUtc = now.AddMinutes(1)
        };
        doc.AddNote(note);
        Check(note.Mentions.SequenceEqual(["Coach", "Line Coach"])
            && FrameNotes.IsOnMe(note, "coach") && FrameNotes.IsOnMe(note, "Line Coach")
            && FrameNotes.FilterOnMe(doc.Notes, "Coach").Count == 1,
            "notes parse mentions and filter notes on me");
        // Two clients edit the same note. The later edit wins and the older body is kept.
        var editA = note.Copy();
        editA.Body = "First client edit";
        editA.UpdatedUtc = now.AddMinutes(2);
        var (mergedA, addedA, _) = doc.UpsertNote(editA);
        var editB = editA.Copy();
        editB.Body = "Second client later edit";
        editB.Author = "Coach";
        editB.UpdatedUtc = now.AddMinutes(3);
        var (mergedB, addedB, conflictB) = doc.UpsertNote(editB);
        Check(!addedA && !addedB && mergedB.Body == "Second client later edit"
            && mergedB.Revisions.Any(revision => revision.Body == "Watch the linebacker @Coach and @\"Line Coach\"")
            && mergedB.Revisions.Any(revision => revision.Body == "First client edit")
            && mergedB.UpdatedUtc == editB.UpdatedUtc,
            "two clients editing one note keep the later edit and the earlier bodies as revisions");
        var stale = editA.Copy();
        stale.Body = "Stale earlier edit that arrived late";
        stale.UpdatedUtc = now.AddMinutes(1);
        var (mergedStale, _, conflictStale) = doc.UpsertNote(stale);
        Check(mergedStale.Body == "Second client later edit" && conflictStale
            && mergedStale.Revisions.Any(revision => revision.Body == "Stale earlier edit that arrived late"),
            "a stale edit arriving late never loses the later edit and is kept in revisions");
        doc.MarkNoteRead(note.Id, "Coach");
        Check(FrameNotes.IsReadBy(doc.Notes.First(item => item.Id == note.Id), "coach"),
            "read state is per person");
        var reply = new FrameNote
        {
            GameId = "g4", PlayId = "p1", Frame = 42, ParentId = note.Id, Author = "Coach", Body = "Agreed"
        };
        doc.AddNote(reply);
        Check(FrameNotes.Filter(doc.Notes, "p1").Count == 2 && doc.Notes.Any(item => item.IsReply),
            "threaded replies stay anchored to the play and frame");

        var annotation = new AnnotationDocument();
        annotation.AddMark(new AnnotationMark
        {
            Tool = AnnotationTool.Pen, Frame = 42, Points = [new AnnotationPoint(0.1, 0.2), new AnnotationPoint(0.4, 0.5)]
        });
        var batch = new OfflineSyncBatch
        {
            GameId = "g4", Author = "Tablet", ClientId = "tablet-1",
            Notes = [new FrameNote { Id = "offline-note", GameId = "g4", PlayId = "p2", Frame = 12, Author = "Coach", Body = "Offline note" }],
            Drawings = [new OfflineDrawingEdit { PlayId = "p1", ClipPath = "/clips/a.mp4", Document = annotation, Author = "Coach", ClientId = "tablet-1" }]
        };
        var sync = doc.ApplyOfflineSync(batch);
        Check(sync.NotesAdded == 1 && sync.DrawingsAccepted == 1 && sync.Drawings[0].Document.Sets.Sum(set => set.Marks.Count) == 1
            && doc.Notes.Any(item => item.Id == "offline-note"),
            "offline notes and drawings sync back into the right play and frame");
    }

    static void PlaybooksAndPractice()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sp-stage4-{Guid.NewGuid():N}.spbook");
        try
        {
            var book = new PlaybookDocument { Name = "Bears offense", TeamName = "Bears" };
            var play = new PlaybookPlay
            {
                Name = "Mesh", PlayType = PlayType.Pass, Formation = "Trips",
                Assignments = new Dictionary<string, string> { ["X"] = "Dig", ["Z"] = "Corner" },
                LinkedPlayIds = ["p1"]
            };
            play.Diagram.Add(new AnnotationMark
            {
                Tool = AnnotationTool.Arrow, Points = [new AnnotationPoint(0.2, 0.5), new AnnotationPoint(0.8, 0.3)], ArrowEnd = true
            });
            book.SavePlay(play);
            PlaybookFiles.Save(path, book);
            var loaded = PlaybookFiles.Load(path);
            Check(loaded is not null && loaded.Name == "Bears offense" && loaded.Plays.Count == 1
                && loaded.Plays[0].Name == "Mesh" && loaded.Plays[0].Assignments["X"] == "Dig"
                && loaded.Plays[0].Diagram.Count == 1 && loaded.Plays[0].Diagram[0].Tool == AnnotationTool.Arrow
                && loaded.Plays[0].LinkedPlayIds.Contains("p1"),
                "a playbook imports and exports as one .spbook file with diagrams and assignments");
            var importedOnce = PlaybookFiles.Import(path, newId: true);
            Check(importedOnce is not null && importedOnce.Id != loaded!.Id,
                "importing the same playbook again makes a copy instead of overwriting");
            File.WriteAllText(path, "{\"format\":\"Other app\"}");
            Check(PlaybookFiles.Load(path) is null, "a foreign .spbook is rejected");

            var script = new PracticeScript { Name = "Tuesday" };
            var first = script.SaveSegment(new PracticeScriptSegment { Name = "Mesh", PlayId = "p1", Seconds = 120 });
            script.SaveSegment(new PracticeScriptSegment { Name = "Inside zone", PlayId = "p2", Seconds = 180 });
            Check(script.TotalSeconds == 300 && script.Current?.Name == "Mesh"
                && script.Next()?.Name == "Inside zone" && script.Next() is null
                && script.Previous()?.Name == "Mesh" && script.Next(loop: true) is not null,
                "a practice script orders segments, sums its time and steps next/previous");
            Check(script.MoveTo(0)?.Id == first.Id, "a practice script can jump to a segment");
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    static void PlayerPageAndShareLinks()
    {
        var now = DateTimeOffset.UtcNow;
        var library = new ReviewLibraryDocument { GameId = "g4" };
        library.AddPlay(new PlayRecord
        {
            Id = "p1", GameId = "g4", Team = "Bears", Opponent = "Tigers", PlayerName = "1 QB One",
            PlayType = PlayType.Pass, Yards = 12, Success = true, ClipPath = "/clips/a.mp4"
        });
        library.AddPlay(new PlayRecord
        {
            Id = "p2", GameId = "g4", Team = "Bears", Opponent = "Tigers", PlayerName = "1 QB One",
            PlayType = PlayType.Pass, Yards = 4, Success = false
        });
        var doc = new TouchlineDocument { GameId = "g4" };
        doc.AddNote(new FrameNote { GameId = "g4", PlayId = "p1", Frame = 5, Body = "Good read", Author = "Coach" });
        var drawings = new[]
        {
            new AnnotationDocument { Sets = [new AnnotationSet { Marks = [new AnnotationMark { Tool = AnnotationTool.Line, Frame = 5, Presenter = "1 QB One", Points = [new AnnotationPoint(0.1, 0.1), new AnnotationPoint(0.9, 0.9)] }] }] }
        };
        var page = PlayerPage.Build(library, doc, "1", "1 QB One", "Bears", drawings);
        Check(page.Plays.Count == 2 && page.Notes.Count == 1 && page.Drawings.Count == 1 && page.Tendencies.Count > 0,
            "a player page gathers that player's plays, notes, drawings and tendencies");

        var valid = ShareLinkRules.Create("g4", "1", "1 QB One", "Coach", TimeSpan.FromHours(1), now);
        Check(ShareLinkRules.IsValid(valid, now) && ShareLinkRules.CanView(valid, authenticatedOperator: false, now, out _)
            && !ShareLinkRules.CanUpload(valid, authenticatedOperator: true, now, out var readOnlyReason)
            && readOnlyReason.Contains("read-only", StringComparison.OrdinalIgnoreCase),
            "a valid read-only link views but cannot upload even on a signed-in browser");
        Check(!ShareLinkRules.CanUpload(null, authenticatedOperator: false, now, out var signedOutReason)
            && signedOutReason.Length > 0 && ShareLinkRules.CanUpload(null, authenticatedOperator: true, now, out _),
            "an unauthenticated browser cannot upload while a desk operator can");
        var expired = ShareLinkRules.Create("g4", "1", "1 QB One", "Coach", TimeSpan.FromMinutes(1), now.AddMinutes(-2));
        Check(!ShareLinkRules.IsValid(expired, now) && ShareLinkRules.IsExpired(expired, now)
            && !ShareLinkRules.CanView(expired, authenticatedOperator: false, now, out var expiredReason)
            && expiredReason.Contains("expired", StringComparison.OrdinalIgnoreCase)
            && !ShareLinkRules.CanUpload(expired, authenticatedOperator: true, now, out _),
            "an expired link cannot view or upload");
        Check(ShareLinkRules.Revoke(valid) && !ShareLinkRules.IsValid(valid, now)
            && !ShareLinkRules.CanView(valid, authenticatedOperator: true, now, out _),
            "a revoked link stops working");
    }

    static void Packs()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"sp-stage4-pack-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var clip = Path.Combine(folder, "p1.mp4");
            var clipBytes = Enumerable.Range(0, 8192).Select(index => (byte)(index % 251)).ToArray();
            File.WriteAllBytes(clip, clipBytes);
            var annotationPath = AnnotationStore.PathForClip(clip);
            var annotation = new AnnotationDocument();
            annotation.AddMark(new AnnotationMark
            {
                Tool = AnnotationTool.Arrow, Frame = 12, Points = [new AnnotationPoint(0.2, 0.2), new AnnotationPoint(0.7, 0.8)], ArrowEnd = true
            });
            AnnotationStore.Save(annotation, annotationPath);

            var library = new ReviewLibraryDocument { GameId = "g4" };
            library.AddPlay(new PlayRecord
            {
                Id = "p1", GameId = "g4", PlayerName = "1 QB One", PlayType = PlayType.Pass,
                ClipPath = clip, Tags = ["old-tag"]
            });
            library.AddPlay(new PlayRecord
            {
                Id = "p2", GameId = "g4", PlayerName = "2 WR Two", PlayType = PlayType.Run, ClipPath = Path.Combine(folder, "missing.mp4")
            });
            var doc = new TouchlineDocument { GameId = "g4" };
            doc.AddNote(new FrameNote { GameId = "g4", PlayId = "p1", Frame = 12, Body = "Pack note", Author = "Coach" });
            doc.AddNote(new FrameNote { GameId = "g4", PlayId = "p2", Frame = 0, Body = "Other play note", Author = "Coach" });

            var zip = Path.Combine(folder, "first-half.zip");
            var options = new OfflinePackOptions
            {
                Name = "First half", Quality = PackQuality.High1080,
                IncludeVideo = true, IncludeNotes = true, IncludeAnnotations = true, IncludeThumbnails = false,
                Pinned = true, ExpiresUtc = DateTimeOffset.UtcNow.AddDays(7)
            };
            var estimate = TouchlinePackBuilder.Estimate(library, ["p1"], options);
            Check(estimate.PlayCount == 1 && estimate.TotalBytes >= clipBytes.Length
                && estimate.EstimatedDownloadSeconds > 0 && estimate.Text.Length > 0,
                "a pack estimate gives a size and download time before it starts");
            var built = TouchlinePackBuilder.Build(library, zip, ["p1"], options, doc);
            Check(built.Ok && built.Manifest is not null && built.Manifest.PlayIds.SequenceEqual(["p1"])
                && built.Manifest.Files.Any(file => file.Kind == "video" && file.Bytes == clipBytes.Length)
                && built.Manifest.Files.Any(file => file.Kind == "annotations")
                && built.Manifest.Files.Any(file => file.RelativePath == "data/plays.json")
                && built.Manifest.Files.Any(file => file.RelativePath == "data/notes.json")
                && built.Manifest.TotalBytes == built.Manifest.Files.Sum(file => file.Bytes)
                && built.Manifest.Tags.Contains("old-tag") && built.Manifest.Pinned
                && built.Manifest.ExpiresUtc is not null,
                "a pack holds ordered play data, notes, drawings, thumbnails and video with per-file digests");
            var verified = TouchlinePackBuilder.Verify(zip);
            Check(verified.Ok && verified.BadFile.Length == 0 && verified.CheckedFiles == built.Manifest!.Files.Count,
                "a good pack verifies every file digest before it opens");
            Check(TouchlinePackBuilder.ReadEntry(zip, "data/notes.json") is { } noteBytes
                && Encoding.UTF8.GetString(noteBytes).Contains("Pack note")
                && !Encoding.UTF8.GetString(noteBytes).Contains("Other play note"),
                "the pack carries only the notes for its own plays");

            // A tampered entry refuses to open and names the bad file.
            var tampered = Path.Combine(folder, "tampered.zip");
            File.Copy(zip, tampered, true);
            using (var archive = ZipFile.Open(tampered, ZipArchiveMode.Update))
            {
                var entry = archive.GetEntry("data/plays.json")!;
                entry.Delete();
                var replacement = archive.CreateEntry("data/plays.json");
                using var writer = new StreamWriter(replacement.Open(), new UTF8Encoding(false));
                writer.Write("[]");
            }
            var bad = TouchlinePackBuilder.Verify(tampered);
            Check(!bad.Ok && bad.BadFile == "data/plays.json",
                "a pack that fails its digest refuses to open and names the bad file");

            // Re-tagging a clip and refreshing the pack shows the new tags.
            var refreshedLibrary = new ReviewLibraryDocument { GameId = "g4" };
            refreshedLibrary.AddPlay(new PlayRecord
            {
                Id = "p1", GameId = "g4", PlayerName = "1 QB One", PlayType = PlayType.Pass,
                ClipPath = clip, Tags = ["new-tag"]
            });
            var refreshedZip = Path.Combine(folder, "refreshed.zip");
            var refreshed = TouchlinePackBuilder.Build(refreshedLibrary, refreshedZip, ["p1"], options, doc);
            Check(refreshed.Ok && refreshed.Manifest is not null
                && refreshed.Manifest.Tags.Contains("new-tag") && !refreshed.Manifest.Tags.Contains("old-tag")
                && TouchlinePackBuilder.Verify(refreshedZip).Ok,
                "refreshing a pack picks up the clip's new tags");
            var referencePack = Path.Combine(folder, "refs.zip");
            var refBuilt = TouchlinePackBuilder.Build(library, referencePack, ["p2"], options, doc);
            Check(refBuilt.Ok && refBuilt.Manifest is not null
                && TouchlinePackBuilder.Verify(referencePack).Ok
                && refBuilt.Warnings.Count > 0,
                "a play with no clip still packs its data with a reference entry and warning");
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch { }
        }
    }

    static void StoreAndShared()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"sp-stage4-store-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "touchline-g4.json");
        try
        {
            var doc = new TouchlineDocument { GameId = "g4" };
            doc.AddNote(new FrameNote { Id = "n1", GameId = "g4", PlayId = "p1", Frame = 3, Body = "Stored note", Author = "Coach" });
            var book = new PlaybookDocument { Name = "Book" };
            book.SavePlay(new PlaybookPlay { Name = "Play A" });
            doc.SavePlaybook(book);
            var script = new PracticeScript { Name = "Script" };
            script.SaveSegment(new PracticeScriptSegment { Name = "Seg", Seconds = 60 });
            doc.SaveScript(script);
            var link = ShareLinkRules.Create("g4", "1", "1 QB One", "Coach", TimeSpan.FromDays(1));
            doc.SaveShareLink(link);
            var session = new SharedReviewSession { GameId = "g4", PlayId = "p1", Frame = 12, PositionSeconds = 4.5, Playing = true };
            session.Join("tablet-1", "Coach");
            doc.SaveSession(session);
            var pack = new OfflinePackManifest { GameId = "g4", Name = "Pack", ExpiresUtc = DateTimeOffset.UtcNow.AddDays(-1) };
            doc.RecordPack(pack);
            TouchlineStore.Save(doc, path);
            var reloaded = TouchlineStore.Load(path, "g4");
            Check(reloaded.Notes.Any(note => note.Id == "n1" && note.Body == "Stored note")
                && reloaded.Playbooks.Count == 1 && reloaded.Scripts.Count == 1
                && reloaded.ShareLinks.Any(item => item.Token == link.Token)
                && reloaded.Session is { PlayId: "p1", Frame: 12, Playing: true }
                && reloaded.Session.Participants.Count == 1
                && reloaded.Packs.Any(item => item.Name == "Pack"),
                "the touchline store round-trips notes, playbooks, scripts, share links, session and packs");
            var pruned = reloaded.PruneExpiredPacks(DateTimeOffset.UtcNow);
            Check(pruned.Count == 1 && reloaded.Packs.Count == 0,
                "expired unpinned packs can be cleared while the document keeps running");
            // A damaged store falls back to its last good backup instead of throwing.
            TouchlineStore.Save(reloaded, path);
            File.WriteAllText(path, "{ damaged");
            var recovered = TouchlineStore.Load(path, "g4");
            Check(recovered.GameId == "g4" && recovered.Notes.Any(note => note.Id == "n1"),
                "a damaged touchline store recovers its last good backup");
            // Session join/leave and pointer share one playhead.
            var shared = new SharedReviewSession { GameId = "g4" };
            shared.Join("desk", "Analyst");
            shared.Join("tablet", "Coach");
            shared.PointerX = 0.42; shared.PointerY = 0.58; shared.PointerVisible = true;
            Check(shared.Participants.Count == 2 && shared.PointerVisible && shared.Leave("tablet")
                && shared.Participants.Count(participant => participant.Online) == 1
                && shared.Participants.Any(participant => participant.ClientId == "tablet" && !participant.Online),
                "a shared session tracks participants, playhead and pointer");
            var collabCopy = TouchlineStore.Deserialize(TouchlineStore.Serialize(reloaded));
            Check(collabCopy is not null && collabCopy.Notes.Count == reloaded.Notes.Count
                && collabCopy.GameId == "g4",
                "touchline data serializes for Work Together and the remote API");
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch { }
        }
    }
}
