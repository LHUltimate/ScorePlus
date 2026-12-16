using Scoreboard.Core;

namespace CoreTests;

/// <summary>
/// Stage 3 (review library) and the clock-show automation field/action. Filter algebra, report
/// totals against hand-counted plays, cutup rebuilds, publishes, legacy replay migration,
/// persistence and the Halftime / Final clock words are covered here.
/// </summary>
internal static class Stage3Tests
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("FAIL: " + message);
        Console.WriteLine("PASS: " + message);
    }

    public static void Run()
    {
        Filters();
        Reports();
        Cutups();
        LegacyAndStore();
        ClockAutomation();
    }

    static ReviewLibraryDocument Fixture()
    {
        var document = new ReviewLibraryDocument { GameId = "g1" };
        document.AddPlay(new PlayRecord
        {
            Id = "p1", GameId = "g1", GameName = "Bears vs Tigers", HomeTeam = "Bears", AwayTeam = "Tigers",
            Team = "Bears", Opponent = "Tigers", PlayType = PlayType.Pass, Down = 3, Distance = 5,
            Yards = 12, Success = true, FieldZone = "Red Zone", PlayerName = "1 QB One",
            Teammates = ["2 WR Two"], Rating = 4, Period = 1, PeriodLabel = "Q1", ClipPath = "/clips/a.mp4",
            AnnotationSetId = "set-a", Tags = ["goal-line"], GameClock = "05:12"
        });
        document.AddPlay(new PlayRecord
        {
            Id = "p2", GameId = "g1", HomeTeam = "Bears", AwayTeam = "Tigers", Team = "Bears", Opponent = "Tigers",
            PlayType = PlayType.Run, Down = 1, Distance = 10, Yards = 3, Success = false,
            PlayerName = "3 RB Three", Period = 1, PeriodLabel = "Q1", ClipPath = "/clips/b.mp4",
            Tags = ["opening"]
        });
        document.AddPlay(new PlayRecord
        {
            Id = "p3", GameId = "g1", HomeTeam = "Bears", AwayTeam = "Tigers", Team = "Tigers", Opponent = "Bears",
            PlayType = PlayType.Pass, Down = 3, Distance = 8, Yards = -2, Success = true,
            PlayerName = "2 WR Two", Period = 2, PeriodLabel = "Q2", AnnotationSetId = "set-c"
        });
        document.AddPlay(new PlayRecord
        {
            Id = "p4", GameId = "g1", HomeTeam = "Bears", AwayTeam = "Tigers", Team = "Tigers", Opponent = "Bears",
            PlayType = PlayType.Penalty, Down = 2, Distance = 7, Yards = -10, Success = false,
            Period = 2, PeriodLabel = "Q2", ClipPath = "/clips/d.mp4"
        });
        document.AddPlay(new PlayRecord
        {
            Id = "p5", GameId = "g1", HomeTeam = "Bears", AwayTeam = "Tigers", Team = "Bears", Opponent = "Tigers",
            PlayType = PlayType.Turnover, Down = 2, Distance = 9, Yards = 0, Success = false,
            Period = 1, PeriodLabel = "Q1", ClipPath = "/clips/e.mp4"
        });
        return document;
    }

    static PlayRecord NewPlay(string id, string team, PlayType type, int down, int distance, int yards,
        bool success, string clip = "", string period = "Q1")
        => new()
        {
            Id = id, GameId = "g1", Team = team, Opponent = "Tigers", PlayType = type, Down = down,
            Distance = distance, Yards = yards, Success = success, ClipPath = clip, PeriodLabel = period
        };

    static void Filters()
    {
        var document = Fixture();
        Check(document.Plays.Count == 5 && document.Plays.Select(play => play.Sequence).SequenceEqual([1, 2, 3, 4, 5]),
            "plays are numbered in game order");
        Check(document.Plays[0].ToString() == document.Plays[0].Summary
            && !document.Plays[0].ToString().Contains("Scoreboard.Core.PlayRecord"),
            "review lists show a play's readable summary, not the CLR type name");

        var and = new PlayFilter { Team = "Bears", PlayType = "Pass" };
        var andMatches = document.Filter(and);
        Check(andMatches.Count == 1 && andMatches[0].Id == "p1",
            "MatchAll (AND) combines clauses: Bears + Pass is only the first play");
        Check(and.Matches(document.Plays[1]) == false && and.Matches(document.Plays[0]),
            "a play missing one of the AND clauses does not match");

        var or = new PlayFilter { Team = "Tigers", Down = 3, MatchAny = true };
        var orMatches = document.Filter(or);
        Check(orMatches.Select(play => play.Id).OrderBy(id => id).SequenceEqual(["p1", "p3", "p4"]),
            "MatchAny (OR) combines clauses: Tigers or third down is p1, p3 and p4");

        Check(document.Filter(new PlayFilter { HasClip = true }).Count == 4
            && document.Filter(new PlayFilter { HasDrawing = true }).Count == 2
            && document.Filter(new PlayFilter { HasDrawing = true }).All(play => play.Id is "p1" or "p3"),
            "has-clip and has-drawing filters read the play's clip and drawing set");
        Check(document.Filter(new PlayFilter { Text = "goal-line" }).Single().Id == "p1"
            && document.Filter(new PlayFilter { Text = "WR Two" }).Count == 2
            && document.Filter(new PlayFilter { Text = "Q1" }).Count == 3,
            "free-text search reads tags, teammates and the period");
        Check(document.Filter(new PlayFilter { MinRating = 4 }).Single().Id == "p1"
            && document.Filter(new PlayFilter { Down = 3, MinDistance = 6, MaxDistance = 9 }).Single().Id == "p3"
            && document.Filter(new PlayFilter { Period = "Q2" }).Count == 2
            && document.Filter(new PlayFilter { FieldZone = "red" }).Single().Id == "p1"
            && document.Filter(new PlayFilter { Tag = "opening" }).Single().Id == "p2",
            "rating, distance range, period, field zone and tag filters match their plays");
        var described = or.Describe();
        Check(described.Contains("Tigers") && described.Contains("Down")
            && described.Contains(" or ", StringComparison.OrdinalIgnoreCase)
            && new PlayFilter().IsEmpty && new PlayFilter().Matches(document.Plays[3]),
            "a filter describes its clauses and an empty filter matches everything");
        Check(document.Filter(new PlayFilter { Team = "Nobody" }).Count == 0,
            "a filter with no matches returns an empty list");

        var view = new SavedPlayFilter { Name = "Tigers third down", Filter = or.Copy(), CreatedBy = "Sam" };
        document.SaveView(view);
        var loaded = document.Views.Single();
        Check(loaded.Name == "Tigers third down" && loaded.CreatedBy == "Sam" && loaded.Filter.MatchAny
            && loaded.Filter.Team == "Tigers" && loaded.Filter.Down == 3,
            "a saved view keeps its name, author and filter recipe");
        Check(document.SaveView(new SavedPlayFilter { Id = view.Id, Name = "Renamed", Filter = and.Copy() }).Name == "Renamed"
            && document.Views.Count == 1,
            "saving a view with the same id replaces it");
        Check(document.DeleteView(view.Id) && document.Views.Count == 0, "a saved view can be deleted");
    }

    static void Reports()
    {
        var document = Fixture();
        var html = AnalystReport.Build(document);
        Check(html.Contains("5 plays") && html.Contains("3 yards") && html.Contains("40.0% success")
            && html.Contains("1 penalties") && html.Contains("1 turnovers"),
            "analyst report summary totals match the hand-counted plays");
        Check(html.Contains("Third down") && html.Contains("<td>Third down</td><td>2</td><td>2</td><td>100.0%</td><td>10</td>"),
            "report counts third down plays, successes and yards");
        Check(html.Contains("<td>Red zone</td><td>1</td><td>1</td><td>100.0%</td><td>12</td>"),
            "report counts red zone plays, successes and yards");
        Check(html.Contains("1 QB One") && html.Contains("2 WR Two") && html.Contains("3 RB Three"),
            "report lists the selected player and teammates");
        Check(html.Contains("Penalties by team and period") && html.Contains("Tigers") && html.Contains("<td>Q2</td>"),
            "penalty table names the team and period");
        Check(html.Contains("Bears vs Tigers"), "report heading names the game from the first play");

        var home = AnalystReport.Build(document, new PlayFilter { Team = "Bears" });
        Check(home.Contains("3 plays") && home.Contains("15 yards") && home.Contains("33.3% success"),
            "a filtered report totals only the matching plays");
        Check(home.Contains("1 QB One") && home.Contains("3 RB Three"),
            "filtered report still names players in the filtered plays");

        var pregame = AnalystReport.BuildPreGameSheet("Tigers", document.Plays);
        Check(pregame.Contains("vs Tigers") && pregame.Contains("3 plays") && pregame.Contains("15 yards"),
            "pre-game sheet filters to the named opponent and totals the same plays");
        var opposed = AnalystReport.BuildPreGameSheet("Tigers", document.Plays, new PlayFilter { Down = 3 });
        Check(opposed.Contains("1 play") && opposed.Contains("12 yards"),
            "pre-game sheet keeps extra filters beside the opponent name");
        Check(AnalystReport.Build(document, null, "<script>").Contains("&lt;script&gt;")
            && !AnalystReport.Build(document, null, "<script>").Contains("<script>"),
            "report output HTML-encodes the title");
    }

    static void Cutups()
    {
        var document = Fixture();
        document.AddPlay(NewPlay("p6", "Bears", PlayType.Pass, 1, 10, 8, true, "/clips/f.mp4"));
        var cutup = new Cutup
        {
            Name = "Bears pass",
            Transition = "Fade",
            TransitionSeconds = 0.6,
            UseRecipe = true,
            Recipe = new PlayFilter { Team = "Bears" }
        };
        cutup.Entries.Add(new CutupEntry { Kind = CutupItemKind.TitleCard, Title = "Opening", Body = "Bears offense" });
        cutup.Entries.Add(new CutupEntry { Kind = CutupItemKind.Play, PlayId = "p2", TrimStartSeconds = 1.5, TrimEndSeconds = 0.5 });
        cutup.Entries.Add(new CutupEntry { Kind = CutupItemKind.SectionBreak, Body = "Third quarter" });
        cutup.Entries.Add(new CutupEntry { Kind = CutupItemKind.Play, PlayId = "p1", TrimStartSeconds = 0.25 });
        cutup.Entries.Add(new CutupEntry { Kind = CutupItemKind.Play, PlayId = "gone" });
        document.SaveCutup(cutup);

        var rebuilt = document.RebuildCutup(cutup.Id)!;
        Check(rebuilt.Entries.Select(entry => entry.Kind).SequenceEqual(
                [CutupItemKind.TitleCard, CutupItemKind.Play, CutupItemKind.SectionBreak, CutupItemKind.Play, CutupItemKind.Play, CutupItemKind.Play])
            && rebuilt.Entries[0].Title == "Opening" && rebuilt.Entries[2].Body == "Third quarter",
            "rebuilding from a recipe keeps title cards and section breaks in place");
        Check(rebuilt.Entries.Where(entry => entry.Kind == CutupItemKind.Play).Select(entry => entry.PlayId)
                .SequenceEqual(["p2", "p1", "p5", "p6"]),
            "rebuilding keeps matching plays in order, drops missing and non-matching plays, and appends new matches");
        Check(Math.Abs(rebuilt.Entries[1].TrimStartSeconds - 1.5) < 0.0001
            && Math.Abs(rebuilt.Entries[1].TrimEndSeconds - 0.5) < 0.0001
            && Math.Abs(rebuilt.Entries[3].TrimStartSeconds - 0.25) < 0.0001,
            "rebuilding a cutup keeps each kept entry's trims");

        var manual = rebuilt.Copy();
        manual.UseRecipe = false;
        manual.Entries.Add(new CutupEntry { Kind = CutupItemKind.Play, PlayId = "p3" });
        document.SaveCutup(manual);
        var unchanged = document.RebuildCutup(manual.Id)!;
        Check(unchanged.Entries.Count == manual.Entries.Count, "a manual cutup is not changed by a recipe rebuild");

        var resolved = document.ResolveCutup(manual, out var missing);
        Check(resolved.Count == 5 && missing.Count == 0, "resolving a cutup returns its plays in order");
        manual.Entries.Add(new CutupEntry { Kind = CutupItemKind.Play, PlayId = "gone" });
        document.ResolveCutup(manual, out missing);
        Check(missing.SequenceEqual(["gone"]), "resolving a cutup names deleted or missing play ids");

        var before = document.Cutups.Single().Entries.Count;
        Check(document.DeletePlay("p2") && !document.Cutups.Single().Entries.Any(entry =>
                entry.Kind == CutupItemKind.Play && entry.PlayId == "p2")
            && document.Cutups.Single().Entries.Count < before,
            "deleting a play removes it from every cutup");
        Check(document.DeletePlay("p2") == false, "deleting a missing play reports false");

        var updated = document.FindPlay("p4")!.Copy();
        updated.Result = "Holding";
        updated.Yards = -10;
        document.UpdatePlay(updated);
        Check(document.FindPlay("p4")!.Result == "Holding" && document.FindPlay("p4")!.CreatedAt != default,
            "a correction replaces a play by id");
        Check(document.UpdatePlay(new PlayRecord { Id = "nope" }) is null, "updating a missing play returns null");
    }

    static void LegacyAndStore()
    {
        var engine = new GameEngine();
        engine.NewGame("football");
        engine.SetTeams("Bears", "Tigers");
        engine.SetClock(312);
        engine.Score(true, 7);
        engine.State.Down = 3;
        engine.State.YardsToGo = 5;
        engine.State.ClockMessage = GameClockMessage.Halftime;
        var selection = new ReplaySelection
        {
            CameraIndex = 2, MarkInBack = 14, MarkOutBack = 4, Rating = 5,
            GameClock = "05:12", Period = "Q2", Score = "BR 7 - 0 TG"
        };
        selection.SetTags("HIGHLIGHT, CLUTCH");
        var logged = PlayRecord.FromGameState(engine.State, "g1", selection);
        Check(logged.GameId == "g1" && logged.HomeTeam == "Bears" && logged.AwayTeam == "Tigers"
            && logged.HomeScore == 7 && logged.AwayScore == 0 && logged.Down == 3 && logged.Distance == 5
            && logged.MarkInBack == 14 && logged.MarkOutBack == 4 && logged.CameraIndex == 2
            && logged.Rating == 5 && logged.Tags.SequenceEqual(["HIGHLIGHT", "CLUTCH"])
            && logged.PeriodLabel == "Q2" && logged.GameClock == "05:12"
            && logged.GameValues["Score"] == "BR 7 - 0 TG"
            && logged.ClockMessage == "Halftime",
            "logging a play captures teams, score, down, distance, clock word and the marked range");
        Check(logged.Sequence == 0 && logged.CreatedAt != default, "a new play gets its sequence from the library");

        var document = new ReviewLibraryDocument { GameId = "g1" };
        document.AddPlay(new PlayRecord { Id = "existing", ClipPath = "/clips/existing.mp4", Sequence = 1 });
        var legacy = new List<LegacyReplayInfo>
        {
            new("/clips/angle-1.avi", "HIGHLIGHT, CLUTCH", 5, "Final", "Q4", "BR 21 - 17 TG", "Angle 1"),
            new("/clips/angle-1.avi", "DUPLICATE", 1),
            new("   ")
        };
        var added = PlayMigration.MergeLegacyReplays(document, "g1", engine.State, legacy);
        var migrated = document.Plays.Single(play => play.LegacySource.Length > 0);
        Check(added == 1 && document.Plays.Count == 2,
            "b1.3 marked replays migrate once and duplicate clip paths are skipped");
        Check(migrated.ClipPath == "/clips/angle-1.avi" && migrated.Rating == 5
            && migrated.Tags.SequenceEqual(["HIGHLIGHT", "CLUTCH"])
            && migrated.Notes.Contains("Angle 1") && migrated.GameClock == "Final"
            && migrated.PeriodLabel == "Q4" && migrated.GameValues["Score"] == "BR 21 - 17 TG"
            && migrated.LegacySource == "b1.3-marked-replay",
            "migration keeps tags, rating, clock, period, score and the clip path");
        Check(PlayMigration.MergeLegacyReplays(document, "g1", engine.State, legacy) == 0,
            "migrating again does not duplicate a replay already in the log");

        document.RecordPublish(new PublishRecord
        {
            CutupId = "c1", CutupName = "Bears pass", Kind = PublishKind.ReviewPack, By = "Sam",
            PlayIds = ["p1", "p2"], FilterDescription = "team Bears", Outputs = ["/out/pack.zip"]
        });
        Check(document.Publishes.Count == 1 && document.Publishes[0].CutupName == "Bears pass"
            && document.Publishes[0].Kind == PublishKind.ReviewPack && document.Publishes[0].By == "Sam"
            && document.Publishes[0].PlayIds.SequenceEqual(["p1", "p2"]),
            "a publish records who published what, which plays and which output");

        var path = Path.Combine(Path.GetTempPath(), $"review-{Guid.NewGuid():N}.json");
        try
        {
            document.AddPlay(logged);
            document.SaveCutup(new Cutup { Name = "Saved cutup", UseRecipe = true, Recipe = new PlayFilter { Tag = "clutch" } });
            ReviewLibraryStore.Save(document, path);
            document.AddPlay(NewPlay("second", "Bears", PlayType.Pass, 1, 10, 5, true, "/clips/second.mp4"));
            ReviewLibraryStore.Save(document, path);
            Check(File.Exists(path) && File.Exists(path + ".bak"), "the review library writes an atomic file and a backup");
            File.WriteAllText(path, "{ damaged");
            var recovered = ReviewLibraryStore.Load(path, "g1");
            Check(recovered.Plays.Count == 3 && recovered.Cutups.Count == 1 && recovered.Publishes.Count == 1,
                "a damaged review library falls back to its last good backup");
            File.Delete(path);
            File.Delete(path + ".bak");
            File.WriteAllText(path + ".bak", "{ also damaged");
            var fresh = ReviewLibraryStore.Load(path, "g2");
            Check(fresh.GameId == "g2" && fresh.Plays.Count == 0 && fresh.SchemaVersion == ReviewLibraryDocument.CurrentSchemaVersion,
                "with no readable file the library starts empty for the game");
        }
        finally
        {
            foreach (var file in new[] { path, path + ".bak", path + ".tmp" })
                try { if (File.Exists(file)) File.Delete(file); } catch { }
        }
        var safe = ReviewLibraryStore.PathForGame("Game 1/2: test");
        Check(safe.EndsWith(Path.Combine("review", "Game_1_2__test.json"), StringComparison.Ordinal),
            "review library paths are safe file names under the review folder");
    }

    static void ClockAutomation()
    {
        Check(AutomationRules.ClockMessageChoices.SequenceEqual(["Clock", "Final", "End of Reg.", "Halftime"]),
            "the clock-show choices are Clock, Final, End of Reg. and Halftime");
        Check(AutomationRules.FieldLabel(AutomationField.ClockMessage) == "Clock Shows"
            && AutomationRules.ActionLabel(AutomationActionKind.ClockMessage) == "Clock Shows"
            && AutomationRules.IsTextField(AutomationField.ClockMessage)
            && AutomationRules.IsCommandAction(AutomationActionKind.ClockMessage),
            "Clock Shows is a text condition field and a command action");
        Check(AutomationRules.ValueChoices(AutomationField.ClockMessage).SequenceEqual(AutomationRules.ClockMessageChoices),
            "the condition editor offers the same clock-show list");
        foreach (var message in new[] { GameClockMessage.Clock, GameClockMessage.Final, GameClockMessage.EndOfRegulation, GameClockMessage.Halftime })
        {
            var label = AutomationRules.ClockMessageLabel(message);
            Check(label == "Clock" || label == "Final" || label == "End of Reg." || label == "Halftime",
                $"clock message {message} prints its canonical label");
            Check(AutomationRules.ParseClockMessage(label) == message,
                $"the label {label} parses back to {message}");
        }
        Check(AutomationRules.ParseClockMessage("Final/OT") == GameClockMessage.Final
            && AutomationRules.ParseClockMessage("END OF REG.") == GameClockMessage.EndOfRegulation
            && AutomationRules.ParseClockMessage("HALFTIME") == GameClockMessage.Halftime
            && AutomationRules.ParseClockMessage("half time") == GameClockMessage.Halftime
            && AutomationRules.ParseClockMessage("not a word") == GameClockMessage.Clock
            && AutomationRules.ParseClockMessage("") == GameClockMessage.Clock,
            "clock-show labels read case-insensitively, accept aliases and fall back to the clock time");

        var engine = new GameEngine();
        engine.NewGame("football");
        engine.State.ClockMessage = GameClockMessage.Halftime;
        var equalHalf = new AutomationCondition { Field = AutomationField.ClockMessage, Operator = AutomationOperator.Equal, Text = "Halftime" };
        var equalFinal = new AutomationCondition { Field = AutomationField.ClockMessage, Operator = AutomationOperator.Equal, Text = "Final" };
        var notFinal = new AutomationCondition { Field = AutomationField.ClockMessage, Operator = AutomationOperator.NotEqual, Text = "Final" };
        var containsReg = new AutomationCondition { Field = AutomationField.ClockMessage, Operator = AutomationOperator.Contains, Text = "Reg" };
        Check(equalHalf.Matches(engine.State) && !equalFinal.Matches(engine.State) && notFinal.Matches(engine.State),
            "a Halftime condition matches while the audience clock reads Halftime and not Final");
        engine.State.ClockMessage = GameClockMessage.Final;
        Check(!equalHalf.Matches(engine.State) && equalFinal.Matches(engine.State) && !notFinal.Matches(engine.State),
            "the same rule switches to Final when the clock reads Final");
        engine.State.ClockMessage = GameClockMessage.EndOfRegulation;
        Check(containsReg.Matches(engine.State) && AutomationRules.ReadText(equalHalf, engine.State) == "End of Reg.",
            "text contains reads the clock word End of Reg.");
        engine.State.ClockMessage = GameClockMessage.Clock;
        Check(AutomationRules.ReadText(equalFinal, engine.State) == "Clock" && !equalHalf.Matches(engine.State),
            "the normal clock time does not match Halftime or Final");

        var rule = new AutomationRule
        {
            Name = "Clock words",
            Conditions = [new AutomationCondition { Field = AutomationField.ClockMessage, Operator = AutomationOperator.Equal, Text = "halftime" }],
            Actions =
            [
                new AutomationAction { Kind = AutomationActionKind.ClockMessage, Value = "final" },
                new AutomationAction { Kind = AutomationActionKind.ClockMessage, Value = "HALF TIME" },
                new AutomationAction { Kind = AutomationActionKind.ClockMessage, Value = "EndOfRegulation" }
            ]
        };
        var normalized = AutomationRules.Normalize([rule]).Single();
        Check(normalized.Actions.Select(action => action.Value).SequenceEqual(["Final", "Halftime", "End of Reg."]),
            "a clock-show action normalizes to one of the four canonical labels");
        Check(AutomationRules.Describe(new AutomationAction { Kind = AutomationActionKind.ClockMessage, Value = "Halftime" })
                == "clock shows → Halftime"
            && AutomationRules.Describe(new AutomationAction { Kind = AutomationActionKind.ClockMessage, Value = "Final/OT" })
                == "clock shows → Final",
            "the editor describes a clock-show action in the audience's words");
        var copy = normalized.Copy();
        Check(copy.Actions[0].Kind == AutomationActionKind.ClockMessage && copy.Actions[0].Value == "Final"
            && copy.Conditions[0].Field == AutomationField.ClockMessage && copy.Conditions[0].Text == "halftime",
            "a clock condition and action survive a rule copy");
        Check(Enum.IsDefined(AutomationField.ClockMessage) && Enum.IsDefined(AutomationActionKind.ClockMessage),
            "Clock Shows exists as a stable condition field and action kind");
    }
}
