using Scoreboard.Core;

namespace CoreTests;

/// <summary>
/// Stage 8: the audit answers "who changed the score at 19:42", the lease only moves when the
/// primary is really gone, a restore can be undone, a rollout stops at the first bad node, and
/// rehearsal never publishes.
/// </summary>
internal static class Stage8Tests
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("FAIL: " + message);
        Console.WriteLine("PASS: " + message);
    }

    public static void Run()
    {
        Audit();
        Failover();
        StoreAndBackups();
        Rollouts();
        Rehearsal();
        Monitoring();
        VenueScreens();
    }

    /// <summary>A board can own a screen, an emergency owns one but still fires everywhere, and a
    /// repeated take still animates.</summary>
    static void VenueScreens()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ops-screens-{Guid.NewGuid():N}.json");
        try
        {
            var catalog = new ScorebugCatalog(path);
            var active = catalog.ActiveDisplayIndex;
            var board = catalog.EnsurePurposeDisplay(DisplayKind.Wayfinding, "WAYFINDING · Concourse");
            var again = catalog.EnsurePurposeDisplay(DisplayKind.Wayfinding, "WAYFINDING · Concourse");
            Check(board.Kind == DisplayKind.Wayfinding && ReferenceEquals(board, again)
                && catalog.ActiveDisplayIndex == active && catalog.Displays.Count == 2,
                "a wayfinding board can own a display without stealing the studio's edit target");
            var emergency = catalog.EnsurePurposeDisplay(DisplayKind.Emergency, "EMERGENCY");
            Check(emergency.Kind == DisplayKind.Emergency && catalog.Displays.Count == 3
                && catalog.ActiveDisplayIndex == active,
                "the emergency card gets a display of its own beside every show display");

            var display = catalog.ActiveDisplay;
            var layout = display.Layouts[0];
            layout.Transition = LayoutTransition.SlideLeft;
            layout.TransitionSeconds = 0.7;
            catalog.PublishLayout(display.Id, 0);
            var first = layout.PublishSerial;
            catalog.PublishLayout(display.Id, 0);
            Check(layout.PublishSerial > first
                && layout.PublishedMotion is { Transition: LayoutTransition.SlideLeft },
                "taking the layout that is already on air still starts its hand-over");
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    static void Audit()
    {
        var at = new DateTimeOffset(DateTime.Today.AddHours(19).AddMinutes(42).AddSeconds(37), TimeZoneInfo.Local.GetUtcOffset(DateTime.Today));
        var trail = new AuditTrail(new List<AuditEntry>
        {
            new() { At = at.AddMinutes(-5), Operator = "Sam", Category = "score", Action = "Score", Detail = "Away +2" },
            new() { At = at, Operator = "Riley", Category = "score", Action = "Score", Detail = "Home +6 · now 12→18" },
            new() { At = at.AddSeconds(40), Operator = "Riley", Category = "clock", Action = "Clock started", Detail = "12:00" }
        });
        var answer = trail.Answer(at);
        Check(answer.Contains("Riley") && answer.Contains("Home +6") && answer.Contains("19:42"),
            "the audit answers who changed the score at 19:42 from an entry that landed at 19:42:37");
        Check(trail.Answer(at, "clock").Contains("Clock started") && !trail.Answer(at, "clock").Contains("Home +6"),
            "the same question can be narrowed to one category");
        Check(trail.At(at.AddMinutes(30), "score") is null && trail.Search("Riley").Count == 2,
            "the one-minute window does not reach half an hour away, and search finds the operator");

        for (var i = 0; i < AuditTrail.Cap + 25; i++) trail.Record("Filler", i.ToString(), "show");
        Check(trail.Entries.Count == AuditTrail.Cap && trail.Entries[^1].Action == "Filler",
            "a long show keeps the trail bounded at its cap and drops the oldest entry first");
    }

    static void Failover()
    {
        var cluster = new FailoverCluster();
        var now = DateTimeOffset.Now;
        Check(FailoverRules.StateLabel(cluster, "BOOTH-A", now, true).StartsWith("BACKUP")
            && FailoverRules.StateLabel(cluster, "BOOTH-A", now, false).Contains("OFF"),
            "a quiet cluster reports the machine as a backup, and a switched-off link says so");

        FailoverRules.Claim(cluster, "BOOTH-A", now, 8);
        Check(FailoverRules.IsLive(cluster, "BOOTH-A", now) && !FailoverRules.IsLive(cluster, "BOOTH-B", now),
            "the machine that takes the lease is the only live one");
        Check(!FailoverRules.CanClaim(cluster, "BOOTH-B", now.AddSeconds(3)),
            "a backup cannot take a lease that is still alive");

        var revision = cluster.Revision;
        FailoverRules.Heartbeat(cluster, "BOOTH-B", now, 8);
        Check(cluster.Revision == revision, "a backup heartbeat does not keep a dead primary's lease alive");

        var later = now.AddSeconds(9);
        Check(!FailoverRules.IsLive(cluster, "BOOTH-A", later) && FailoverRules.CanClaim(cluster, "BOOTH-B", later),
            "once the lease has actually expired the backup may claim the show");
        FailoverRules.Claim(cluster, "BOOTH-B", later, 8);
        Check(FailoverRules.StateLabel(cluster, "BOOTH-B", later, true).StartsWith("PRIMARY")
            && FailoverRules.StateLabel(cluster, "BOOTH-A", later, true).Contains("BOOTH-B"),
            "after the switch the promoted machine is PRIMARY and the old one reads as its backup");

        FailoverRules.Demote(cluster, "BOOTH-B", later);
        Check(!FailoverRules.HasLease(cluster, later) && FailoverRules.Procedure.Count >= 5
            && FailoverRules.Procedure.Any(line => line.Contains("lease")),
            "handing back frees the lease, and the written procedure is on the same page as the switch");
    }

    static void StoreAndBackups()
    {
        var operationsFile = Path.Combine(Path.GetTempPath(), $"ops-{Guid.NewGuid():N}.json");
        var backupFolder = Path.Combine(Path.GetTempPath(), $"ops-backup-{Guid.NewGuid():N}");
        var showFile = Path.Combine(Path.GetTempPath(), $"ops-show-{Guid.NewGuid():N}.spg");
        try
        {
            var store = new OperationsStore(operationsFile);
            Check(store.Audit.Actor == "Local operator",
                "with no operator accounts the trail names the local console on every entry");

            var engine = new GameEngine { Audit = store.Audit };
            engine.Score(true, 6);
            engine.SetScore(false, 3);
            Check(store.Audit.Entries.Any(entry => entry.Category == "score" && entry.Operator == "Local operator" && entry.Detail.Contains("→")),
                "a score made in the engine writes itself into the trail");
            Check(store.Audit.Answer(DateTimeOffset.Now, "score").StartsWith("Score"),
                "the console can answer what scored a moment ago without a search");

            store.Save();
            var reopened = new OperationsStore(operationsFile);
            Check(reopened.Audit.Entries.Count >= 2 && reopened.State.Audit.Count >= 2,
                "the audit trail survives a restart without any account file");

            File.WriteAllText(showFile, "{\"Game\":\"before\"}");
            var backups = new BackupStore(backupFolder);
            var missing = Path.Combine(Path.GetTempPath(), $"ops-missing-{Guid.NewGuid():N}.spg");
            var point = backups.Create("Before the show", [showFile, missing]);
            Check(point is not null && point.Files.Count == 1 && point.Files[0].Sha256.Length == 64
                && point.Summary.Contains("Before the show"),
                "a backup point keeps the file it copied with its digest and skips the file that was not there");

            File.WriteAllText(showFile, "{\"Game\":\"after\"}");
            Check(backups.Restore(point!.Id, out var restored) && File.ReadAllText(showFile).Contains("before")
                && restored.Contains("1 file"),
                "a restore puts the old show back and says how many files it restored");
            Check(backups.Points.Any(candidate => candidate.Label == "Before restore"),
                "a restore takes a point of the state it replaced, so the restore itself can be undone");

            for (var i = 0; i < 4; i++) backups.Create($"Point {i}", [showFile]);
            var removed = backups.Prune(2);
            Check(removed > 0 && backups.Points.Count == 2,
                "pruning keeps the newest points and removes the rest with their folders");
        }
        finally
        {
            try { if (File.Exists(showFile)) File.Delete(showFile); } catch { }
            try { if (Directory.Exists(backupFolder)) Directory.Delete(backupFolder, true); } catch { }
            try { if (File.Exists(operationsFile)) File.Delete(operationsFile); } catch { }
        }
    }

    static void Rollouts()
    {
        var operationsFile = Path.Combine(Path.GetTempPath(), $"ops-rollout-{Guid.NewGuid():N}.json");
        try
        {
            var store = new OperationsStore(operationsFile);
            var nodes = new[]
            {
                new DisplayNode { Id = "n1", Name = "North LED" },
                new DisplayNode { Id = "n2", Name = "South LED" },
                new DisplayNode { Id = "n3", Name = "Ribbon" }
            };
            var plan = store.CreateRollout("Node update", "b1.3", "ABCDEF0123", "venue-token", nodes);
            Check(plan.Targets.Count == 3
                && RolloutSignature.Verify("ABCDEF0123", plan.Signature, "venue-token")
                && !RolloutSignature.Verify("ABCDEF0123", plan.Signature, "other-token"),
                "a rollout is signed with the venue token and refused when either the package or the token differs");

            Check(plan.Stage() == 3 && plan.Targets.All(target => target.State == RolloutState.Staged),
                "staging moves every node to ready without putting anything on air");
            plan.Apply("n1", true);
            var ok = plan.Apply("n2", false, "the renderer crashed");
            Check(!ok && plan.Paused && plan.PausedReason.Contains("South LED")
                && plan.Targets[2].State == RolloutState.Staged,
                "the first failed node pauses the rollout before the next node is touched");
            Check(plan.Resume() && !plan.Paused, "an operator can resume once the node has been fixed");
            Check(plan.RollBackAll() == 2
                && plan.Targets.Count(target => target.State == RolloutState.RolledBack) == 2
                && plan.Targets[2].State == RolloutState.Pending && !plan.Paused,
                "rolling back takes every installed node out of the package, leaves an uninstalled one pending and clears the pause");

            var reopened = new OperationsStore(operationsFile);
            Check(reopened.State.Rollouts.Count == 1 && reopened.State.Rollouts[0].Targets.Count == 3,
                "rollout plans and their per-node results are saved with the operations document");
        }
        finally
        {
            try { if (File.Exists(operationsFile)) File.Delete(operationsFile); } catch { }
        }
    }

    static void Rehearsal()
    {
        var catalogPath = Path.Combine(Path.GetTempPath(), $"ops-rehearsal-{Guid.NewGuid():N}.json");
        try
        {
            var catalog = new ScorebugCatalog(catalogPath);
            var display = catalog.ActiveDisplay;
            var published = display.PublishedIndex;
            var rehearsal = new RehearsalSession();
            rehearsal.Start("Riley");
            catalog.Rehearsal = rehearsal;
            catalog.PublishLayout(display.Id, 0);
            catalog.PublishLayout(null, 0);
            Check(display.PublishedIndex == published && rehearsal.Held.Count == 2
                && rehearsal.Held[0].Contains("·"),
                "rehearsal runs the publish, lists it, and leaves the audience output exactly where it was");
            Check(rehearsal.Banner.Contains("2 publish"), "the banner counts the publishes that were held");

            rehearsal.Stop();
            catalog.Rehearsal = rehearsal;
            catalog.PublishLayout(display.Id, 0);
            Check(rehearsal.Held.Count == 2 && !rehearsal.Enabled,
                "going live stops holding publishes, and the held list is kept for the debrief");
        }
        finally
        {
            try { if (File.Exists(catalogPath)) File.Delete(catalogPath); } catch { }
        }
    }

    static void Monitoring()
    {
        var catalogPath = Path.Combine(Path.GetTempPath(), $"ops-monitor-{Guid.NewGuid():N}.json");
        try
        {
            var catalog = new ScorebugCatalog(catalogPath);
            var now = DateTimeOffset.Now;
            var nodes = new[]
            {
                new DisplayNode { Id = "n1", Name = "North LED", Enabled = true, Health = new NodeHealthReport { LastSeen = now } },
                new DisplayNode { Id = "n2", Name = "South LED", Enabled = true, Health = new NodeHealthReport { LastSeen = now.AddSeconds(-90), Error = "renderer crashed" } }
            };
            var report = MonitoringReport.Build("BOOTH-A", catalog.Displays, nodes, now);
            Check(report.Any(row => row.Kind == "Console" && row.Name == "BOOTH-A"),
                "monitoring lists the console itself, not only the rest of the building");
            Check(report.Any(row => row.Name == "North LED" && !row.NeedsAttention)
                && report.Any(row => row.Name == "South LED" && row.NeedsAttention && row.Note.Contains("crashed")),
                "a node that is still reporting reads healthy and one that failed reads as needing attention");
            Check(report.Any(row => row.Kind == "Display" && row.State == "on air"),
                "every display is listed with the layout it is sending");
            Check(MonitoringReport.Summary(report).Contains("need attention"),
                "the report says plainly when a surface needs attention instead of counting it healthy");
        }
        finally
        {
            try { if (File.Exists(catalogPath)) File.Delete(catalogPath); } catch { }
        }
    }
}
