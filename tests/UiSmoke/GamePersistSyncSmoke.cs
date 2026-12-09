using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Scoreboard.Core;

namespace UiSmoke;

/// <summary>
/// Proves that a game survives a save and a load, and that every value a game holds travels over
/// the same live-sync transport the console uses for its nodes (a <see cref="NodeStateMessage"/>).
/// A missing field shows up as a named failure instead of a silent default.
/// </summary>
internal static class GamePersistSyncSmoke
{
    static void Fail(string message) => throw new Exception("FAIL: " + message);

    static readonly JsonSerializerOptions Wire = new() { Converters = { new JsonStringEnumConverter() } };

    /// <summary>Puts a known value in every part of a game the audience can see.</summary>
    static void Fill(GameEngine engine)
    {
        var state = engine.State;
        state.GameName = "Smoke Bowl 26";
        state.HomeTeam = "Hometeam"; state.AwayTeam = "Awayteam";
        state.HomeAbbreviation = "HOM"; state.AwayAbbreviation = "AWY";
        state.HomeScore = 17; state.AwayScore = 9;
        state.ClockSeconds = 372; state.PlayClockSeconds = 18;
        state.Down = 3; state.YardsToGo = 7; state.YardsToGoal = 23;
        state.HomeTimeouts = 2; state.AwayTimeouts = 1;
        state.HomePossession = false;
        state.Period = 3; state.PeriodLabel = "Quarter";
        state.TimeoutClockSeconds = 34;
        state.HomePrimaryColor = "#FF112233"; state.HomeSecondaryColor = "#FF223344";
        state.AwayPrimaryColor = "#FF556677"; state.AwaySecondaryColor = "#FF667788";
        state.HomeLogoPath = "hometeam.png"; state.AwayLogoPath = "awayteam.png";
        state.SportValues["smoke.test"] = 7;
        state.TickerNews.Add("Smoke headline");
        state.TickerDwellSeconds = 5.5;
        state.TickerAutoRotate = false;
        state.TickerScoreAlerts = false;
    }

    /// <summary>The first path where two states differ, or null when they hold the same values.</summary>
    static string? FirstDifference(System.Text.Json.Nodes.JsonNode? expected, System.Text.Json.Nodes.JsonNode? actual, string path)
    {
        if (expected is null || actual is null)
            return expected is null && actual is null
                ? null
                : $"{path} ({expected?.ToJsonString() ?? "null"} against {actual?.ToJsonString() ?? "null"})";
        if (expected is System.Text.Json.Nodes.JsonObject expectedObject && actual is System.Text.Json.Nodes.JsonObject actualObject)
        {
            foreach (var (key, value) in expectedObject)
            {
                if (!actualObject.TryGetPropertyValue(key, out var other)) return $"{path}.{key} (missing after the round trip)";
                var inner = FirstDifference(value, other, $"{path}.{key}");
                if (inner is not null) return inner;
            }
            return null;
        }
        if (expected is System.Text.Json.Nodes.JsonArray expectedArray && actual is System.Text.Json.Nodes.JsonArray actualArray)
        {
            if (expectedArray.Count != actualArray.Count) return $"{path} (count {expectedArray.Count} against {actualArray.Count})";
            for (var index = 0; index < expectedArray.Count; index++)
            {
                var inner = FirstDifference(expectedArray[index], actualArray[index], $"{path}[{index}]");
                if (inner is not null) return inner;
            }
            return null;
        }
        return expected.ToJsonString() == actual.ToJsonString()
            ? null
            : $"{path} ({expected.ToJsonString()} against {actual.ToJsonString()})";
    }

    /// <summary>Compares the values that must come back, one by one, with a name in the message.</summary>
    static void Expect(GameState state, string where)
    {
        void Same(string name, object? expected, object? actual)
        {
            if (!Equals(expected, actual))
                Fail($"{where}: {name} is {actual ?? "null"}, not {expected ?? "null"}");
        }
        Same("game name", "Smoke Bowl 26", state.GameName);
        Same("home team", "Hometeam", state.HomeTeam);
        Same("away team", "Awayteam", state.AwayTeam);
        Same("home abbreviation", "HOM", state.HomeAbbreviation);
        Same("home score", 17, state.HomeScore);
        Same("away score", 9, state.AwayScore);
        Same("game clock", 372, state.ClockSeconds);
        Same("play clock", 18, state.PlayClockSeconds);
        Same("down", 3, state.Down);
        Same("distance", 7, state.YardsToGo);
        Same("yard line", 23, state.YardsToGoal);
        Same("home timeouts", 2, state.HomeTimeouts);
        Same("away timeouts", 1, state.AwayTimeouts);
        Same("possession", false, state.HomePossession);
        Same("period", 3, state.Period);
        Same("timeout clock", 34, state.TimeoutClockSeconds);
        Same("home primary", "#FF112233", state.HomePrimaryColor);
        Same("home secondary", "#FF223344", state.HomeSecondaryColor);
        Same("away primary", "#FF556677", state.AwayPrimaryColor);
        Same("away secondary", "#FF667788", state.AwaySecondaryColor);
        Same("home logo", "hometeam.png", state.HomeLogoPath);
        Same("away logo", "awayteam.png", state.AwayLogoPath);
        Same("custom value", 7, state.SportValues.GetValueOrDefault("smoke.test"));
        Same("ticker headline", true, state.TickerNews.Contains("Smoke headline"));
        Same("ticker dwell", 5.5, state.TickerDwellSeconds);
        Same("ticker rotate", false, state.TickerAutoRotate);
        Same("ticker alerts", false, state.TickerScoreAlerts);
    }

    public static void Run()
    {
        var gamePath = Path.Combine(Path.GetTempPath(), $"smoke-game-{Guid.NewGuid():N}.spg");
        var catalogPath = Path.Combine(Path.GetTempPath(), $"smoke-save-layout-{Guid.NewGuid():N}.json");
        try
        {
            // A real game first: an empty control list is filled from the sport profile on load, and
            // a state that never had one cannot show whether the file keeps it.
            var engine = new GameEngine();
            engine.NewGame("football");
            Fill(engine);

            // The design travels with the game, so a saved show reopens on the same screens.
            var catalog = new ScorebugCatalog(catalogPath);
            catalog.Update(layout =>
            {
                layout.Name = "Smoke layout";
                layout.Elements.Add(new ScorebugElement { Name = "Smoke plate", Content = "SMOKE", X = 40, Y = 40, Width = 240, Height = 90 });
            });
            catalog.Save();
            engine.Save(gamePath);

            // ---------- saved and loaded ----------
            var reopened = new GameEngine();
            reopened.Load(gamePath);
            Expect(reopened.State, "after save and load");

            var reloadedCatalog = new ScorebugCatalog(catalogPath);
            var savedLayout = reloadedCatalog.Layouts.FirstOrDefault(layout => layout.Name == "Smoke layout")
                ?? throw new Exception("FAIL: the saved design came back without its layout");
            if (savedLayout.Elements.All(element => element.Name != "Smoke plate"))
                Fail("the saved layout came back without its element");
            if (reloadedCatalog.Displays.Count != catalog.Displays.Count)
                Fail($"the saved design has {reloadedCatalog.Displays.Count} displays, not {catalog.Displays.Count}");

            // The whole state, not only the named fields: anything the file drops is caught here.
            // A deep compare ignores property order, which the serializer does not promise.
            var savedNode = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(engine.State, Wire))!;
            var loadedNode = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(reopened.State, Wire))!;
            var difference = FirstDifference(savedNode, loadedNode, "game");
            if (difference is not null)
                Fail($"save and load change {difference}");
            Console.WriteLine("PASS: score, clock, play clock, down, distance, timeouts, possession, period, teams, colours, logos, custom values, ticker and the design all survive save and load");

            // ---------- live sync over the node transport ----------
            var message = new NodeStateMessage
            {
                Epoch = "smoke", Sequence = 42, SentAt = DateTimeOffset.UtcNow,
                ApplyAt = DateTimeOffset.UtcNow, DisplayId = "program", Game = engine.State
            };
            var wire = JsonSerializer.Serialize(message, Wire);
            foreach (var key in new[] { "HomeScore", "ClockSeconds", "PlayClockSeconds", "Down", "YardsToGo", "HomeTimeouts", "HomePossession", "SportValues", "HomeLogoPath", "HomePrimaryColor" })
                if (!wire.Contains(key, StringComparison.Ordinal))
                    Fail($"the live-sync message does not carry {key}");

            var received = JsonSerializer.Deserialize<NodeStateMessage>(wire, Wire)
                ?? throw new Exception("FAIL: the live-sync message did not read back");
            var node = new GameEngine();
            node.LoadFromState(received.Game);
            Expect(node.State, "after live sync");
            var syncedDifference = FirstDifference(
                System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(engine.State, Wire)),
                System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(node.State, Wire)),
                "synced game");
            if (syncedDifference is not null)
                Fail($"a node that applied the live-sync message differs at {syncedDifference}");

            // A change after the first send travels on the next message, like the console's own loop.
            engine.State.ClockSeconds = 300;
            engine.State.HomeScore = 24;
            engine.State.HomeTimeouts = 1;
            engine.State.SportValues["smoke.test"] = 9;
            var second = JsonSerializer.Deserialize<NodeStateMessage>(
                JsonSerializer.Serialize(message with { Sequence = 43, Game = engine.State }, Wire), Wire)!;
            node.LoadFromState(second.Game);
            if (node.State.ClockSeconds != 300 || node.State.HomeScore != 24 || node.State.HomeTimeouts != 1)
                Fail($"a live change did not reach the node (clock {node.State.ClockSeconds}, score {node.State.HomeScore}, timeouts {node.State.HomeTimeouts})");
            if (node.State.SportValues.GetValueOrDefault("smoke.test") != 9)
                Fail($"a live custom value did not reach the node ({node.State.SportValues.GetValueOrDefault("smoke.test")})");
            Console.WriteLine("PASS: every game value rides the live-sync message, and a later change reaches the node too");
        }
        finally
        {
            if (File.Exists(gamePath)) File.Delete(gamePath);
            if (File.Exists(catalogPath)) File.Delete(catalogPath);
            var temp = catalogPath + ".tmp";
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
