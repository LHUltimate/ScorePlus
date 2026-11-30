using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Scoreboard.Core;

/// <summary>
/// What a ScorePlus Game file holds. The game state is the show; the design is every display and
/// layout it was using, so opening a saved game comes back to exactly the screen the operator left.
/// The venue is the desk the show ran on: devices, fixtures, light and sound cues, moments, zones,
/// wayfinding boards, timecode and integrations.
/// </summary>
public sealed class GameFileDocument
{
    public int Version { get; set; } = ShowSchema.CurrentGameFileVersion;
    public GameState? Game { get; set; }
    public ScorebugDocument? Design { get; set; }
    /// <summary>Null in a file written before the venue travelled with the game, and when the
    /// operator saved a game with the venue left behind.</summary>
    public VenueState? Venue { get; set; }
}

/// <summary>
/// Reads and writes .spg files. A file written before designs travelled with the game is a bare
/// <see cref="GameState"/> and still opens — it simply brings no design with it, so the current
/// scorebug stays as it is. A file written before venues travelled is the same: its venue stays
/// as this machine has it.
/// </summary>
public static class GameFiles
{
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    /// <summary>The name offered by Save: the game's own name, or Untitled when it has none.</summary>
    public static string SuggestedFileName(string? gameName)
    {
        var name = (gameName ?? "").Trim();
        if (name.Length == 0) return "Untitled.spg";
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(character => invalid.Contains(character) ? '-' : character).ToArray()).Trim();
        // A name made only of dots or spaces is not a usable file name on Windows.
        clean = clean.TrimEnd('.', ' ');
        if (clean.Length == 0) return "Untitled.spg";
        if (clean.Length > 80) clean = clean[..80].TrimEnd();
        return clean + ".spg";
    }

    public static string Serialize(GameState state, ScorebugDocument? design) => Serialize(state, design, null);

    /// <summary>
    /// Writes the game and, when supplied, the design and the venue with it. A call with neither
    /// still writes the bare game state, which is the shape the suites and older tooling read.
    /// </summary>
    public static string Serialize(GameState state, ScorebugDocument? design, VenueState? venue) =>
        design is null && venue is null
            ? JsonSerializer.Serialize(state, Options)
            : JsonSerializer.Serialize(new GameFileDocument { Game = state, Design = design, Venue = venue }, Options);

    public static (GameState Game, ScorebugDocument? Design) Read(string path)
    {
        var document = ReadDocument(path);
        return (document.Game ?? new GameState(), document.Design);
    }

    /// <summary>The venue the file carries, or null when it was written without one.</summary>
    public static VenueState? ReadVenue(string path) => ReadDocument(path).Venue;

    /// <summary>
    /// The whole file. Callers that need the venue read it here instead of opening the file twice;
    /// a bare <see cref="GameState"/> file comes back with a game and nothing else.
    /// </summary>
    public static GameFileDocument ReadDocument(string path)
    {
        var text = File.ReadAllText(path);
        var node = JsonNode.Parse(text);
        if (node is JsonObject root && root["Game"] is not null)
        {
            var document = root.Deserialize<GameFileDocument>(Options) ?? new GameFileDocument();
            // A file keeps the shape it was written with; the spine brings it forward on read, so
            // an older game opens with its rules and macros repaired rather than half-missing.
            ShowSchema.Migrate(document);
            document.Game ??= new GameState();
            return document;
        }
        return new GameFileDocument { Game = JsonSerializer.Deserialize<GameState>(text, Options) ?? new GameState() };
    }

    /// <summary>True when the file carries a design, so callers can say what it restores.</summary>
    public static bool HasDesign(string path)
    {
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(path));
            return node is JsonObject root && root["Design"] is JsonObject;
        }
        catch { return false; }
    }
}
