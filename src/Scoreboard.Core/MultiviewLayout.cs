using System.IO;
using System.Text.Json;

namespace Scoreboard.Core;

/// <summary>One tile in a saved multiview wall. Ids and names are both kept so a wall can still be
/// restored after a display or camera was rebuilt with new ids.</summary>
public sealed class MultiviewLayoutTile
{
    public string Source { get; set; } = "blank";
    /// <summary>Custom name shown on this tile's name plate. Empty uses the source's own label.</summary>
    public string Name { get; set; } = "";
    public string DisplayId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string LayoutId { get; set; } = "";
    public string LayoutName { get; set; } = "";
    public int CameraIndex { get; set; } = -1;
    public string CameraName { get; set; } = "";
    /// <summary>How many base cells this tile spans: 1 for the small cell, 2 for a quarter of the
    /// wall. Zero follows the wall's default size.</summary>
    public int Size { get; set; }
    /// <summary>Custom text for a Text tile. Empty for every other source.</summary>
    public string Text { get; set; } = "";
    /// <summary>Text colour as #RRGGBB or #AARRGGBB; empty uses the default light text.</summary>
    public string TextColor { get; set; } = "";
    /// <summary>Text size in pixels; 0 scales the text to fill the tile.</summary>
    public double TextSize { get; set; }
    public bool TextBold { get; set; }
    /// <summary>Background colour behind custom text as #RRGGBB or #AARRGGBB; empty keeps solid black.</summary>
    public string TextBackground { get; set; } = "";
    /// <summary>Font family for custom text; empty uses Segoe UI.</summary>
    public string TextFont { get; set; } = "";
    /// <summary>Show this text as a full-width banner along the bottom of the multiview instead of a tile cell.</summary>
    public bool TextBottom { get; set; }
    /// <summary>A Text tile shows the time of day instead of custom text.</summary>
    public bool TextTimecode { get; set; }
    /// <summary>Timecode format for the text tile and for a replay fill tile: empty or "Full" is the
    /// full clock, "Seconds", "Minutes", "Twelve", "TwelveSeconds" or "TwelveMinutes" shortens it.
    /// See <see cref="ScoreboardTemplates.NormalizeTimecodeFormat"/>.</summary>
    public string TextTimecodeFormat { get; set; } = "";
    /// <summary>A replay fill tile shows the replay timecode of the moment the fill has backed up to.</summary>
    public bool ShowTimecode { get; set; }
    /// <summary>For a Text tile: the Replay Switch fill (0..11 = A..L) whose replay timecode the
    /// tile follows instead of the live time of day; -1 keeps the live clock.</summary>
    public int TextReplayFill { get; set; } = -1;
    /// <summary>Background colour for a blank/spacer tile or an empty fill tile.</summary>
    public string FillColor { get; set; } = "";
    /// <summary>Background image path for a blank/spacer tile or an empty fill tile.</summary>
    public string FillImage { get; set; } = "";
}

/// <summary>A portable wall of preview, audience, camera, replay and blank tiles.</summary>
public sealed class MultiviewLayoutDocument
{
    public const string FormatName = "ScorePlus Multiview Layout";
    public string Format { get; set; } = FormatName;
    public int Version { get; set; } = 1;
    public string Name { get; set; } = "";
    /// <summary>The wall's DEFAULT CELL column preset: 2 or 4 columns; 0 keeps the current wall's
    /// choice (also what older .spml files without the field mean).</summary>
    public int Columns { get; set; }
    /// <summary>Thickness in pixels of the border gap between tiles; null keeps the current wall's choice.</summary>
    public int? BorderThickness { get; set; }
    /// <summary>Colour behind the tiles that shows as the border; null keeps the current wall's choice.</summary>
    public string? BorderColor { get; set; }
    /// <summary>Optional photo behind the tiles that shows through the gaps; null keeps the current wall's choice.</summary>
    public string? BorderImagePath { get; set; }
    /// <summary>Font family source for the tile name labels; null keeps the current wall's choice.</summary>
    public string? LabelFont { get; set; }
    /// <summary>Name-label size in pixels (8–72); null keeps the current wall's choice.</summary>
    public double? LabelSize { get; set; }
    /// <summary>Name-label position (TopLeft, BottomCenter, OutsideTopRight and so on); null keeps
    /// the current wall's choice, as old files without the field do.</summary>
    public string? LabelPosition { get; set; }
    public List<MultiviewLayoutTile> Tiles { get; set; } = [];
}

/// <summary>Reads and writes the .spml multiview layout file.</summary>
public static class MultiviewLayoutFiles
{
    public const string Extension = ".spml";
    public const string Filter = "ScorePlus Multiview Layout (*.spml)|*.spml";

    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static void Save(string path, MultiviewLayoutDocument document)
    {
        document.Format = MultiviewLayoutDocument.FormatName;
        document.Version = 1;
        File.WriteAllText(path, JsonSerializer.Serialize(document, Options));
    }

    /// <summary>Returns null for a missing, unreadable or foreign file instead of throwing.</summary>
    public static MultiviewLayoutDocument? Load(string path)
    {
        try
        {
            var document = JsonSerializer.Deserialize<MultiviewLayoutDocument>(File.ReadAllText(path), Options);
            if (document is null || !string.Equals(document.Format, MultiviewLayoutDocument.FormatName, StringComparison.OrdinalIgnoreCase))
                return null;
            document.Tiles ??= [];
            foreach (var tile in document.Tiles)
            {
                if (tile is null) continue;
                tile.Name ??= "";
                tile.Text ??= "";
                tile.TextTimecodeFormat = ScoreboardTemplates.NormalizeTimecodeFormat(tile.TextTimecodeFormat);
                if (tile.TextReplayFill is < 0 or > 11) tile.TextReplayFill = -1;
                tile.FillColor ??= "";
                tile.FillImage ??= "";
            }
            if (document.LabelSize is double labelSize)
                document.LabelSize = double.IsFinite(labelSize) && labelSize > 0 ? Math.Clamp(labelSize, 8, 72) : 22;
            document.LabelPosition = string.IsNullOrWhiteSpace(document.LabelPosition)
                ? null : document.LabelPosition.Trim();
            return document;
        }
        catch { return null; }
    }
}
