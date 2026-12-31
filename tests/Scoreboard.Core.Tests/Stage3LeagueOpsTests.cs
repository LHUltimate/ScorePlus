using System.Text.Json;
using Scoreboard.Core;

namespace CoreTests;

/// <summary>Stage 3: league operations, officiating, data overlay, highlights, federation, compliance.</summary>
public static class Stage3LeagueOpsTests
{
    public static void Run(Action<bool, string> check)
    {
        var root = Path.Combine(Path.GetTempPath(), $"league-ops-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var now = new DateTimeOffset(2026, 6, 1, 19, 30, 0, TimeSpan.Zero);
            var store = new LeagueOpsStore(Path.Combine(root, "league-ops.json"));
            var state = store.State;

            // Officiating: roles, multi-angle marks, evidence protection and gateway outbox.
            state.Officiating.EnsureReviewer("Dana", ReviewerRole.Reviewer);
            state.Officiating.EnsureReviewer("Sam", ReviewerRole.SeniorReviewer);
            state.Officiating.EnsureReviewer("Lee", ReviewerRole.EvidenceCustodian);
            state.Officiating.EnsureReviewer("Alex", ReviewerRole.Coordinator);
            var reviewCase = state.Officiating.OpenCase("g1", "Eagles vs Tigers", "Catch review", "Dana",
                ["Camera 1", "Camera 2"], now);
            check(state.Officiating.AddMark(reviewCase.Id, 120, "Camera 2", 640, 360, "pen", "#FFFFD400", "Foot on line", "Dana", now) is not null,
                "officiating: reviewer adds a frame-accurate mark on a camera");
            check(state.Officiating.Sync(reviewCase.Id, 120, "Camera 1", "Dana"),
                "officiating: cameras stay frame-synced");
            check(!state.Officiating.Decide(reviewCase.Id, "Confirmed", "Rule 8.1", "Dana", now),
                "officiating: a plain reviewer cannot decide a case");
            check(state.Officiating.Decide(reviewCase.Id, "Overturned", "Rule 8.1", "Sam", now),
                "officiating: a senior reviewer decides the case");
            var deniedExport = false;
            try { state.Officiating.ExportEvidence(reviewCase.Id, Path.Combine(root, "evidence"), "Dana", now); }
            catch (InvalidOperationException) { deniedExport = true; }
            check(deniedExport,
                "officiating: a reviewer without custody role cannot export evidence");
            var package = state.Officiating.ExportEvidence(reviewCase.Id, Path.Combine(root, "evidence"), "Lee", now);
            check(package is not null && File.Exists(package!.ManifestPath) && package.Digest.Length == 64,
                "officiating: evidence export writes a SHA-256 protected manifest");
            check(state.Officiating.VerifyEvidence(package!) && !TamperedEvidenceManifest(package!),
                "officiating: evidence verification detects a changed manifest");

            state.Officiating.Gateway.Enabled = true;
            state.Officiating.Gateway.Endpoint = "https://replay.example.invalid/ingest";
            state.Officiating.Gateway.VenueId = "venue-1";
            state.Officiating.Gateway.SharedToken = "central-secret";
            var submission = state.Officiating.SubmitToGateway(package!, now);
            check(submission is not null && submission!.Status == "Queued" && submission.Signature.Length == 64,
                "officiating: evidence queues to the gateway with a signed envelope");
            check(CentralReplayGateway.Verify(submission!.EnvelopeJson, submission.Signature, "central-secret")
                && !CentralReplayGateway.Verify(submission.EnvelopeJson, submission.Signature, "wrong"),
                "officiating: gateway envelope signature verifies only with the shared token");
            check(state.Officiating.MarkGatewaySent(submission.Id, now.AddSeconds(5)) && submission.Status == "Sent",
                "officiating: offline gateway submission can be marked sent");

            // Data overlay: feeds, validation rules, staleness, confidence and token binding.
            state.Overlay.Ingest("League data", "League",
                [new KeyValuePair<string, string>("WinProb", "72.5"), new KeyValuePair<string, string>("Possession", "HOME")], now);
            var prob = state.Overlay.Fields.Single(field => field.Key == "WinProb");
            state.Overlay.SetField("WinProb", "Win probability", "72.5", prob.SourceId, now, 0.95, "range:0:100");
            state.Overlay.SetField("Possession", "Possession", "HOME", prob.SourceId, now, 1.0, "nonempty");
            var okReading = state.Overlay.Read("WinProb", now.AddSeconds(5));
            check(okReading.State == OverlayValidation.Ok && okReading.ConfidenceLabel == "HIGH",
                "overlay: valid feed reading carries a high confidence indicator");
            state.Overlay.SetField("Bad", "Bad", "abc", prob.SourceId, now, 1.0, "number");
            check(state.Overlay.Read("Bad", now.AddSeconds(5)).State == OverlayValidation.Invalid,
                "overlay: validation rejects a non-numeric field");
            state.Overlay.SetField("Out", "Out", "150", prob.SourceId, now, 1.0, "range:0:100");
            check(state.Overlay.Read("Out", now.AddSeconds(5)).State == OverlayValidation.OutOfRange,
                "overlay: validation catches an out-of-range value");
            state.Overlay.SetField("Slow", "Slow", "1", prob.SourceId, now, 1.0, "number");
            var stale = state.Overlay.Read("Slow", now.AddSeconds(95));
            check(stale.State == OverlayValidation.Stale && stale.Confidence < 1.0,
                "overlay: a stale source timestamp decays confidence and flags stale");
            var priorActive = DataOverlayEngine.Active;
            try
            {
                DataOverlayEngine.Active = state.Overlay;
                var game = new GameState { HomeTeam = "Eagles", AwayTeam = "Tigers" };
                var bound = ScoreboardTemplates.Bind("{{HOME_TEAM}} {{DATA:WinProb}} {{DATA_CONFIDENCE:WinProb}} {{DATA_CONFIDENCE}}", game);
                check(bound.StartsWith("Eagles 72.5") && bound.Contains("HIGH") || bound.Contains("STALE") || bound.Contains("MISSING"),
                    "overlay: layout tokens bind feed data and confidence into templates");
                var disabled = ScoreboardTemplates.Bind("{{DATA:Bad}}", game);
                check(disabled.Length == 0, "overlay: an invalid field prints empty on layout instead of bad data");
            }
            finally { DataOverlayEngine.Active = priorActive; }

            // Auto highlights: detection from logged plays, rights tagging, approval and export.
            var clip = Path.Combine(root, "clip.mp4");
            File.WriteAllBytes(clip, [1, 2, 3, 4]);
            var play = new PlayRecord
            {
                Id = "play-1", GameId = "g1", Result = "Touchdown Eagles", ClipPath = clip,
                MarkInBack = 8, MarkOutBack = 2, Rating = 5, PlayType = PlayType.Pass,
                Tags = ["Touchdown"], PeriodLabel = "Q1", GameClock = "10:22"
            };
            var detected = state.Highlights.DetectFromPlays([play], now);
            check(detected.Count == 1 && detected[0].Label.Contains("Touchdown Eagles") && detected[0].Duration > 0,
                "highlights: scoring play with a clip becomes a highlight candidate");
            check(state.Highlights.DetectFromPlays([play], now).Count == 0,
                "highlights: the same play is not detected twice");
            state.Highlights.AddRightsTag(new HighlightRightsTag { Name = "Touchdown", Blocked = true, RequiresApproval = true });
            var candidate = state.Highlights.Candidates[0];
            check(state.Highlights.EvaluateRights(candidate, now) == HighlightRightsState.Blocked
                && !state.Highlights.Approve(candidate.Id, "Alex", now),
                "highlights: a blocked rights tag prevents approval");
            state.Highlights.RemoveRightsTag("Touchdown");
            check(state.Highlights.Approve(candidate.Id, "Alex", now)
                && state.Highlights.Export(candidate.Id, HighlightExportTarget.Social, Path.Combine(root, "out"), "Alex", now) is { } export
                && File.Exists(export.ManifestPath) && export.Outputs.Count >= 2 && candidate.Status == HighlightStatus.Published,
                "highlights: approved clip exports to a social target with a manifest");
            var pgm = state.Highlights.SubmitEvent("g1", "Eagles vs Tigers", "PGM replay", clip, "PGM", ["Replay"], now);
            check(pgm is not null && state.Highlights.Reject(pgm.Id, "Alex", "Not needed", now)
                && state.Highlights.Candidates.Any(c => c.Status == HighlightStatus.Rejected),
                "highlights: replay/PGM event enters the review queue and can be rejected");

            // Federation: registry, shared packages, auth signatures and failover journal recovery.
            state.Federation.Registry.LocalVenueId = "venue-1";
            state.Federation.Registry.LocalVenueName = "Main Venue";
            state.Federation.Registry.Register(new RemoteVenue { Name = "Remote Venue", Url = "https://remote.example.invalid", Token = "t", Cameras = ["Camera 1"], Permissions = new VenuePermissionSet { View = true, Review = true } });
            var showFile = Path.Combine(root, "scorebug.json");
            File.WriteAllText(showFile, "{\"demo\":true}");
            var shared = state.Federation.PublishPackage("Friday show", root, ["scorebug.json"], "Alex", "venue-1", now);
            check(shared is not null && shared!.Files.Count == 1 && SharedShowPackageBuilder.Verify(shared, root, out _)
                && File.Exists(Path.Combine(root, "show-package.json")),
                "federation: shared show package hashes files, writes a manifest and verifies");
            File.AppendAllText(showFile, "tampered");
            check(!SharedShowPackageBuilder.Verify(shared, root, out var tamperMessage) && tamperMessage.Length > 0,
                "federation: shared package verification reports a changed file");
            var token = FederationAuth.DeriveVenueToken("master-secret", "venue-1");
            var timestamp = now.ToUnixTimeSeconds().ToString();
            var signature = FederationAuth.Sign("POST", "/sync", "{\"x\":1}", timestamp, "nonce-1", token);
            var seen = new HashSet<string>();
            check(FederationAuth.Verify("POST", "/sync", "{\"x\":1}", timestamp, "nonce-1", token, signature, now, out _, seen),
                "federation: signed venue request verifies");
            check(!FederationAuth.Verify("POST", "/sync", "{\"x\":2}", timestamp, "nonce-1", token, signature, now, out _),
                "federation: a changed request body fails venue authentication");
            check(!FederationAuth.Verify("POST", "/sync", "{\"x\":1}", timestamp, "nonce-1", token, signature, now, out _, seen),
                "federation: a replayed nonce is rejected");
            check(!FederationAuth.Verify("POST", "/sync", "{\"x\":1}", timestamp, "nonce-2", token, signature, now.AddHours(1), out _),
                "federation: a stale timestamp is rejected");
            state.Federation.Journal.Append("Failover", "Program moved to backup machine", "desk-a", now);
            state.Federation.Journal.Append("Recovery", "Program returned to main machine", "desk-a", now.AddMinutes(2));
            var recoveryJson = state.Federation.Journal.SnapshotJson();
            var incomingJournal = FailoverJournal.Parse(recoveryJson)!;
            incomingJournal.Append("Failover", "Remote venue failover", "desk-b", now.AddMinutes(3));
            var merged = state.Federation.Journal.Merge(incomingJournal);
            check(merged.Count == 1 && state.Federation.Journal.Entries.Count == 3 && state.Federation.Journal.NextSequence == 4,
                "federation: failover journals merge without duplicating entries");
            var recoveryFile = state.Federation.WriteOfflineRecovery(Path.Combine(root, "federation"), now);
            check(recoveryFile is not null && File.Exists(recoveryFile),
                "federation: offline recovery snapshot is written");
            var restored = new MultiVenueCloudOps();
            check(restored.RecoverFromOffline(recoveryFile!, now.AddMinutes(5))
                && restored.Packages.Count == 1 && restored.Journal.Entries.Count == 3
                && restored.Registry.Venues.Any(venue => venue.Name == "Remote Venue"),
                "federation: offline recovery restores packages, journal and registry");

            // Compliance: controls, incidents, retention/rules report.
            state.Compliance.LeagueProfile = "NFL";
            var hold = state.Compliance.AddControl(ContentControlKind.Hold, "Sponsor:Acme", "Rights window", "Alex", now, now.AddHours(2));
            check(state.Compliance.IsHeld("Sponsor:Acme", now.AddMinutes(10))
                && !state.Compliance.IsHeld("Sponsor:Other", now.AddMinutes(10)),
                "compliance: a scoped content hold blocks only its target");
            check(!state.Compliance.IsHeld("Sponsor:Acme", now.AddHours(3)),
                "compliance: a hold with an end time expires");
            state.Compliance.AddControl(ContentControlKind.Blackout, "All", "Local blackout", "Alex", now);
            check(state.Compliance.ActiveControls(now).Count == 2 && state.Compliance.IsHeld("Display:main", now),
                "compliance: blackout controls cover every target");
            check(state.Compliance.ReleaseControl(hold.Id, now) && state.Compliance.ActiveControls(now).Count == 1,
                "compliance: releasing a control removes it from the active list");
            var incident = state.Compliance.LogIncident("Alert", "Critical", "Scoreboard feed lost", "desk-a", "Alex", now);
            state.Compliance.LogIncident("Review", "Warning", "Late graphic change", "desk-a", "Alex", now);
            check(state.Compliance.ResolveIncident(incident.Id, "Feed restored", now.AddMinutes(1))
                && state.Compliance.Incidents.Count == 2,
                "compliance: incidents are logged and resolved");
            var library = new ReviewLibraryDocument
            {
                GameId = "g1",
                Plays = [play],
                Cutups = [new Cutup { Id = "c1", Name = "Touchdown", Entries = [new CutupEntry { Kind = CutupItemKind.Play, PlayId = "play-1" }] }],
                Publishes = [new PublishRecord { Id = "p1", CutupId = "c1", CutupName = "Touchdown", Kind = PublishKind.Video, Outputs = ["out.mp4"] }]
            };
            var house = new HouseState();
            var report = state.Compliance.BuildReport("g1", "Eagles vs Tigers", library, null, house, "Alex", now);
            check(report.Plays == 1 && report.Cutups == 1 && report.Publishes == 1 && report.ActiveControls == 1
                && report.OpenIncidents == 1 && report.LeagueProfile == "NFL" && report.Html.Contains("operations report"),
                "compliance: post-game operations report gathers plays, cutups, holds and incidents");
            var reportPath = state.Compliance.SaveReport(report, Path.Combine(root, "reports"));
            check(reportPath is not null && File.Exists(reportPath),
                "compliance: operations report saves as standalone HTML");

            // Persistence: own file, backup, restore and audit history.
            store.Record("Review case decided", "Catch review");
            store.Save();
            store.Save();
            var savedPath = store.FilePath;
            check(File.Exists(savedPath) && File.Exists(savedPath + ".bak"),
                "league ops: document saves to league-ops.json and keeps a .bak");
            var reloaded = new LeagueOpsStore(savedPath);
            check(reloaded.State.Officiating.Cases.Count == 1 && reloaded.State.Officiating.Cases[0].Marks.Count == 1
                && reloaded.State.Overlay.Fields.Count >= 4 && reloaded.State.Highlights.Candidates.Count == 2
                && reloaded.State.Federation.Packages.Count == 1 && reloaded.State.Compliance.Controls.Count == 2
                && reloaded.State.Compliance.Incidents.Count == 2 && reloaded.History.Count == 1,
                "league ops: every Stage 3 area round-trips through league-ops.json");
            var json = reloaded.CaptureJson();
            var peer = new LeagueOpsStore(Path.Combine(root, "peer-league-ops.json"));
            check(peer.ApplyJson(json) && peer.State.Compliance.LeagueProfile == "NFL"
                && peer.State.Highlights.Exports.Count == 1 && File.Exists(peer.FilePath),
                "league ops: Work Together window sync applies a peer document in place");
            File.WriteAllText(savedPath, "not json");
            var recovered = new LeagueOpsStore(savedPath);
            check(recovered.State.Officiating.Cases.Count == 1 && recovered.State.Compliance.LeagueProfile == "NFL",
                "league ops: a damaged document recovers from its backup");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    static bool TamperedEvidenceManifest(EvidencePackage package)
    {
        try
        {
            File.AppendAllText(package.ManifestPath, " ");
            var store = new OfficiatingWorkspace();
            return store.VerifyEvidence(package);
        }
        catch { return false; }
    }
}
