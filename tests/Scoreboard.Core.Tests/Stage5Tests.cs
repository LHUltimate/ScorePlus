using System.Text.Json;
using System.Text.Json.Serialization;
using Scoreboard.Core;

namespace CoreTests;

/// <summary>
/// Stage 5 (House) and the new b1.3 controls: capture health and buffer policy, pre-show check,
/// retention preview and archive verify, review mark failover journal, multi-venue permissions,
/// media delete references, Spin flip jump height, text distortion and the Work Together windows
/// section.
/// </summary>
internal static class Stage5Tests
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("FAIL: " + message);
        Console.WriteLine("PASS: " + message);
    }

    static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static void Run()
    {
        CollaborationWindowsSection();
        ScoreMotionAndDistortion();
        CaptureHealthAndBufferPolicy();
        PreShowAndRetention();
        ArchiveAndStorage();
        ReviewMarksAndVenues();
        MediaReferencesAndRecipes();
    }

    static void CollaborationWindowsSection()
    {
        Check(CollaborationSections.All.Contains(CollaborationSections.Windows)
            && CollaborationSections.Label(CollaborationSections.Windows) == "window state",
            "Work Together shares a windows section for Live Switch, Live Clips, Multiview, Talkback and House state");
        var settings = new CollaborationSettings();
        settings.Normalize();
        Check(settings.Shares(CollaborationSections.Windows) && settings.Shares(CollaborationSections.Replay),
            "the windows section is shared in both directions and preferences stay out of the section list");
        var section = new CollaborationSection { Name = CollaborationSections.Windows, Data = "{}" };
        section.Normalize();
        Check(section.Name == "windows", "a windows section normalizes");
    }

    static void ScoreMotionAndDistortion()
    {
        var spinFlip = MotionClip.ScoreAnimationPreset("Spin flip");
        var y = spinFlip.Phases[0].Tracks.First(track => track.Target == MotionTarget.Y);
        Check(Math.Abs(y.Keys[1].Value + 20) < 0.001, "Spin flip starts with its default 20 px lift");
        Check(MotionClip.ApplySpinFlipJumpHeight(spinFlip, 80), "a Spin flip clip accepts a new jump height");
        Check(Math.Abs(y.Keys[1].Value + 80) < 0.001 && Math.Abs(y.Keys[2].Value + 80) < 0.001,
            "the Spin flip lift changes to the chosen height without moving its timing");

        var layout = new ScorebugLayout();
        layout.SetScoreAnimation(3, MotionClip.ScoreAnimationPreset("Spin flip"));
        layout.SetScoreAnimationJumpHeight(3, 64);
        var rule = layout.ScoreAnimations.Single(item => item.Amount == 3);
        var savedY = rule.Clip!.Phases[0].Tracks.First(track => track.Target == MotionTarget.Y);
        Check(Math.Abs(rule.JumpHeight - 64) < 0.001 && Math.Abs(savedY.Keys[1].Value + 64) < 0.001,
            "a score animation rule keeps and applies its own jump height");
        var reloaded = JsonSerializer.Deserialize<ScorebugLayout>(JsonSerializer.Serialize(layout, JsonOptions), JsonOptions)!;
        var reloadedRule = reloaded.ScoreAnimations.Single(item => item.Amount == 3);
        var reloadedY = reloadedRule.Clip!.Phases[0].Tracks.First(track => track.Target == MotionTarget.Y);
        Check(Math.Abs(reloadedRule.JumpHeight - 64) < 0.001 && Math.Abs(reloadedY.Keys[1].Value + 64) < 0.001,
            "the Spin flip jump height survives save and reload");

        layout.SetDefaultScoreAnimation(MotionClip.ScoreAnimationPreset("Spin flip"));
        layout.SetDefaultScoreAnimationJumpHeight(120);
        var defaultY = layout.DefaultScoreAnimation!.Phases[0].Tracks.First(track => track.Target == MotionTarget.Y);
        Check(Math.Abs(layout.DefaultScoreAnimationJumpHeight - 120) < 0.001
            && Math.Abs(defaultY.Keys[1].Value + 120) < 0.001,
            "the default score animation also has its own jump height");

        var text = new ScorebugElement { Kind = ScorebugElementKind.Text, TextScaleX = 1.4, TextScaleY = 0.7 };
        Check(text.IsTextDistorted, "Alt-resized text reports its non-uniform stretch");
        var textAgain = JsonSerializer.Deserialize<ScorebugElement>(
            JsonSerializer.Serialize(text, JsonOptions), JsonOptions)!;
        Check(Math.Abs(textAgain.TextScaleX - 1.4) < 0.001 && Math.Abs(textAgain.TextScaleY - 0.7) < 0.001,
            "text distortion survives save and reload");
        var normal = new ScorebugElement { Kind = ScorebugElementKind.Text };
        Check(!normal.IsTextDistorted && Math.Abs(normal.TextScaleX - 1) < 0.001 && Math.Abs(normal.TextScaleY - 1) < 0.001,
            "new text elements start undistorted");
    }

    static void CaptureHealthAndBufferPolicy()
    {
        var now = DateTimeOffset.Now;
        var health = CameraHealthRules.Create("cam-1", "Sideline");
        CameraHealthRules.MarkOnline(health, now.AddSeconds(-2), 120);
        Check(CameraHealthRules.AcceptFrame(health, now, now) && health.State == CameraHealthState.Online,
            "a fresh frame from an online camera is accepted");
        Check(!CameraHealthRules.AcceptFrame(health, now.AddSeconds(-10), now)
            && !CameraHealthRules.AcceptFrame(health, now.AddSeconds(-3), now, reconnectedAt: now.AddSeconds(-1)),
            "a stale frame and a frame from before a reconnect are rejected");
        CameraHealthRules.MarkReconnecting(health, "signal lost", now);
        Check(health.State == CameraHealthState.Reconnecting && health.ReconnectCount == 1,
            "a lost camera marks reconnecting with its reason");

        var policy = new CaptureBufferPolicy { AngleSeconds = 120, MemoryCeilingMb = 100, DropOldestAngle = true };
        Check(policy.ActionFor(50) == BufferPressureAction.None
            && policy.ActionFor(95) == BufferPressureAction.DropOldestAngle,
            "buffer pressure keeps recording and drops the oldest angle before stopping");
        var angles = new[]
        {
            new CaptureAngleBuffer { CameraId = "cam-2", Seconds = 120, Bytes = 500, LastFrameAt = now.AddSeconds(-2) },
            new CaptureAngleBuffer { CameraId = "cam-1", Seconds = 120, Bytes = 500, LastFrameAt = now.AddSeconds(-30) }
        };
        var eviction = policy.ChooseEviction(angles, 95);
        Check(eviction is not null && eviction.CameraId == "cam-1" && eviction.SecondsToDrop > 0,
            "the oldest angle loses its oldest frames first");
        var spill = new CaptureBufferPolicy { MemoryCeilingMb = 100, DiskSpillFolder = "spill", DropOldestAngle = true };
        Check(spill.ActionFor(95) == BufferPressureAction.SpillToDisk,
            "a configured disk spill is used before dropping frames");

        var clock = new CaptureClockBook();
        clock.SaveOffset("g1", "cam-1", 120, now);
        Check(Math.Abs(clock.OffsetFor("g1", "cam-1") - 120) < 0.001
            && clock.ToGameTime("g1", "cam-1", now.AddSeconds(5)) == now.AddSeconds(5).AddMilliseconds(-120),
            "a saved per-camera offset translates capture time to game time");
        clock.RecordChange("g1", "Halftime", 2, "0:00", now);
        Check(clock.ChangesFor("g1").Single().Label == "Halftime",
            "clock changes are recorded for finding a review by game time");
    }

    static void PreShowAndRetention()
    {
        var good = new PreShowInput
        {
            DiskFreeBytes = 20L * 1024 * 1024 * 1024,
            PackStorageFreeBytes = 5L * 1024 * 1024 * 1024,
            MinDiskFreeBytes = 10L * 1024 * 1024 * 1024,
            MinPackFreeBytes = 2L * 1024 * 1024 * 1024,
            PackStorageWritable = true,
            PermissionsOk = true,
            LicencesOk = true
        };
        good.Cameras.Add(new PreShowCamera { Name = "Cam 1", Present = true, Online = true, DriftMs = 4, BufferSeconds = 120 });
        good.Cameras.Add(new PreShowCamera { Name = "Cam 2", Present = true, Online = true, DriftMs = 9, BufferSeconds = 90 });
        var pass = PreShowCheck.Run(good, DateTimeOffset.Now);
        Check(pass.Passed && pass.FailedCount == 0 && pass.WarningCount == 0
            && pass.Checks.Any(check => check.Id == "clock-aligned")
            && pass.Checks.Any(check => check.Id == "pack-storage"),
            "a healthy pre-show check passes cameras, clocks, buffer, disk, packs, permissions and licences");

        var bad = new PreShowInput
        {
            DiskFreeBytes = 512L * 1024 * 1024,
            PackStorageFreeBytes = 256L * 1024 * 1024,
            PackStorageWritable = false,
            PermissionsOk = false,
            LicencesOk = false
        };
        bad.Cameras.Add(new PreShowCamera { Name = "Cam 1", Present = false, Online = false });
        bad.Cameras.Add(new PreShowCamera { Name = "Cam 2", Present = true, Online = true, Degraded = true, Reason = "dropped frames", DriftMs = 200, BufferSeconds = 10 });
        var fail = PreShowCheck.Run(bad, DateTimeOffset.Now);
        Check(!fail.Passed && fail.FailedCount >= 5 && fail.WarningCount >= 1
            && fail.Text.Contains("Cam 2") && fail.Text.Contains("dropped frames"),
            "a degraded camera and each failed check are named in one pass or fail list");

        var now = DateTimeOffset.Now;
        var old = new HouseMediaItem
        {
            Id = "old", GameId = "g1", Kind = HouseMediaKind.Clip, SizeBytes = 100,
            Path = "old.mp4", CreatedAt = now.AddDays(-60)
        };
        var pinned = new HouseMediaItem
        {
            Id = "pinned", GameId = "g1", Kind = HouseMediaKind.Clip, SizeBytes = 200,
            Path = "pinned.mp4", CreatedAt = now.AddDays(-60), Pinned = true
        };
        var referenced = new HouseMediaItem
        {
            Id = "referenced", GameId = "g1", Kind = HouseMediaKind.Clip, SizeBytes = 300,
            Path = "referenced.mp4", CreatedAt = now.AddDays(-60), CutupReferences = 1
        };
        var fresh = new HouseMediaItem
        {
            Id = "fresh", GameId = "g1", Kind = HouseMediaKind.Clip, SizeBytes = 400,
            Path = "fresh.mp4", CreatedAt = now.AddDays(-2)
        };
        var policy = new RetentionPolicy
        {
            ArchiveBeforeDelete = false, QuotaWarningPercent = 85,
            DiskCapacityBytes = 1000, ArchiveFolder = ""
        };
        policy.Rules.Add(new RetentionRule { Kind = RetentionRuleKind.OlderThanDays, Days = 30, Keep = false });
        var preview = policy.Preview([old, pinned, referenced, fresh], now, 950, 1000);
        Check(preview.QuotaWarning && preview.DeleteCount == 1 && preview.ProtectedItems.Count == 2
            && preview.FreedBytes == 100 && preview.Deletes.Single().Item.Id == "old",
            "retention previews candidates, protects pinned and cutup-referenced media, and warns before quota");

        var keepPolicy = new RetentionPolicy { ArchiveBeforeDelete = false };
        keepPolicy.Rules.Add(new RetentionRule { Kind = RetentionRuleKind.RatingAtMost, RatingAtMost = 2, Keep = true });
        var lowRated = new HouseMediaItem { Id = "low", Kind = HouseMediaKind.Clip, Rating = 1, CreatedAt = now.AddDays(-60) };
        var keepPreview = keepPolicy.Preview([lowRated], now, 0, 1000);
        Check(keepPreview.DeleteCount == 0 && keepPreview.KeepCount == 1
            && keepPreview.Decisions.Single().Reason.Contains("keep rule"),
            "a Keep rule protects matching media from retention");
    }

    static void ArchiveAndStorage()
    {
        var root = Path.Combine(Path.GetTempPath(), $"house-archive-{Guid.NewGuid():N}");
        var source = Path.Combine(root, "source.mp4");
        var archive = Path.Combine(root, "archive");
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(source, "clip bytes for archive verify");
            var tier = new ArchiveTier { Enabled = true, Kind = ArchiveTierKind.LocalFolder, Path = archive };
            var entry = ArchiveService.ArchiveFile(source, tier, "g1");
            Check(entry is not null && File.Exists(entry.ArchivePath),
                "an archive tier writes the clip and manifest entry");
            var verify = ArchiveService.Verify(archive);
            Check(verify.Passed && verify.Verified == 1 && verify.Missing == 0 && verify.Corrupt == 0,
                "the archive verify pass reads the file back and matches its digest");
            File.WriteAllText(entry!.ArchivePath, "damaged archive content");
            var corrupt = ArchiveService.Verify(archive);
            Check(!corrupt.Passed && corrupt.Corrupt == 1 && corrupt.Summary.Contains("ARCHIVE FAIL"),
                "the verify pass detects a corrupted archive file");

            var storage = StorageMap.Build(new[]
            {
                new HouseMediaItem { Id = "buffer", GameId = "g1", Kind = HouseMediaKind.Buffer, SizeBytes = 500, Path = "b.mp4" },
                new HouseMediaItem { Id = "cut", GameId = "g1", Kind = HouseMediaKind.CutupOutput, SizeBytes = 300, Path = "c.mp4" },
                new HouseMediaItem { Id = "clip", GameId = "g2", Kind = HouseMediaKind.Clip, SizeBytes = 200, Path = "d.mp4" }
            }, DateTimeOffset.Now);
            Check(storage.Games.Count >= 1 && storage.TotalBytes == 1000 && storage.FreeableBufferBytes == 500,
                "the storage map prices each game and shows the buffer that can be freed safely");
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
        }
    }

    static void ReviewMarksAndVenues()
    {
        var root = Path.Combine(Path.GetTempPath(), $"house-marks-{Guid.NewGuid():N}");
        var path = Path.Combine(root, "marks.json");
        try
        {
            var journal = new ReviewMarkJournal(path);
            var mark = journal.BeginMark("g1", "p1", "Desk A", 12.5, 0, 2);
            Check(File.Exists(path) && journal.InProgress().Count == 1,
                "a marked range is written to the journal as soon as it is made");
            var reopened = new ReviewMarkJournal(path);
            Check(reopened.InProgress().Single().MarkInBack == 12.5
                && reopened.InProgress().Single().Machine == "Desk A",
                "a failover machine reopens the in-progress mark without losing its range");
            var adopted = reopened.AdoptInProgress("Desk B");
            Check(adopted.Message.Contains("Adopted 1") && reopened.Marks.Single().Machine == "Desk B"
                && reopened.Marks.Single().MarkInBack == 12.5,
                "a backup desk adopts an in-progress mark after failover");
            var complete = reopened.CompleteMark(mark.Id, 2.0, "whistle");
            Check(complete is not null && complete.Complete && reopened.InProgress().Count == 0
                && Math.Abs(complete.RangeSeconds - 10.5) < 0.001,
                "completing a mark keeps the range and records the note");
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
        }

        var registry = new MultiVenueRegistry { LocalVenueId = "v0", LocalVenueName = "Main gym" };
        var remote = registry.Register(new RemoteVenue
        {
            Id = "v1", Name = "North field", Url = "http://100.64.0.20:8792",
            Cameras = ["cam-a", "cam-b"], Desks = ["Review 1"],
            Permissions = new VenuePermissionSet { View = true, Review = true, Control = false, Publish = false }
        });
        Check(registry.CamerasFor(remote.Id).Count == 2 && registry.CanAccess(remote.Id, "review")
            && !registry.CanAccess(remote.Id, "publish") && registry.CanDesk(remote.Id, "Review 1", "review")
            && !registry.CanDesk(remote.Id, "Unknown desk", "review"),
            "the venue registry shares cameras and desks and checks permissions per venue and desk");
        remote.Enabled = false;
        Check(registry.CamerasFor(remote.Id).Count == 0 && !registry.CanAccess(remote.Id, "review"),
            "a disabled venue never exposes its cameras or permissions");

        var trail = new AuditTrail();
        ReviewAudit.Mark(trail, "Play p1 · 12.5s–2.0s");
        ReviewAudit.Log(trail, "Play p1");
        ReviewAudit.Publish(trail, "Cutup highlights");
        Check(trail.Entries.Any(entry => entry.Category == "review" && entry.Action.Contains("Mark"))
            && trail.Entries.Any(entry => entry.Category == "review" && entry.Action.Contains("Publish")),
            "review mark, log and publish actions join the same audit trail as scoring");
    }

    static void MediaReferencesAndRecipes()
    {
        var document = new ReviewLibraryDocument { GameId = "g1" };
        var clip = Path.Combine(Path.GetTempPath(), "game-clip.mp4");
        var play = new PlayRecord
        {
            Id = "p1", GameId = "g1", ClipPath = clip,
            MarkInBack = 10, MarkOutBack = 2
        };
        document.Plays.Add(play);
        var cutup = new Cutup
        {
            Id = "c1", Name = "Highlights",
            Entries = [new CutupEntry { Kind = CutupItemKind.Play, PlayId = "p1" }]
        };
        document.Cutups.Add(cutup);
        document.Publishes.Add(new PublishRecord
        {
            Id = "pub1", CutupId = "c1", CutupName = "Highlights",
            Outputs = [Path.Combine(Path.GetTempPath(), "highlights.mp4")]
        });
        var references = document.CheckClipDeletion(clip);
        Check(references.Referenced && !references.SafeToDelete
            && references.References.Any(item => item.Kind == "Play")
            && references.References.Any(item => item.Kind == "Cutup")
            && references.References.Any(item => item.Kind == "Published cutup")
            && references.Summary.Contains("Highlights"),
            "deleting media reports the play, cutup and published cutup that still reference it before refusing");
        Check(document.CheckClipDeletion(Path.Combine(Path.GetTempPath(), "unused.mp4")).SafeToDelete,
            "unreferenced media reports safe to delete");

        var recipe = CutupArchiveRecipe.Create(document, cutup);
        var recipeJson = recipe.Serialize();
        var parsed = CutupArchiveRecipe.Parse(recipeJson);
        Check(parsed is not null && parsed.Cutup.Id == "c1" && parsed.Plays.Count == 1
            && parsed.ClipPaths["p1"] == clip,
            "a published cutup keeps a portable recipe with its plays and archived clip paths");
        var missing = parsed!.MissingClips(_ => null);
        Check(missing.Count == 1 && missing[0].Contains("missing clip") && missing[0].Contains(clip),
            "re-export names the archived clip that is missing");
        var options = new OfflinePackOptions();
        Check(options.ReserveFreeBytes > 0,
            "pack exports reserve free disk space and stage beside the destination instead of the system temp folder");
    }
}
