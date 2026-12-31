using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scoreboard.Core;

// ══════════════════════════════════════════════════════════════════════════════════════════════
// Stage 2 · Venue Canvas (LED boards, ribbons, pixel aspect, rotation and tiled 4K/8K surfaces)
// ══════════════════════════════════════════════════════════════════════════════════════════════

/// <summary>How the source picture is mapped onto the LED canvas.</summary>
public enum VenueCanvasMapping { Fill, Fit, Tile, Crop }

/// <summary>One LED output built on a venue channel and a show display/layout.</summary>
public sealed class VenueCanvas
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "LED board";
    public string ChannelId { get; set; } = "";
    public string DisplayId { get; set; } = "";
    public string LayoutId { get; set; } = "";
    public int WidthPx { get; set; } = 1920;
    public int HeightPx { get; set; } = 1080;
    /// <summary>Rotation in degrees: 0, 90, 180 or 270.</summary>
    public int Rotation { get; set; }
    /// <summary>Width of one pixel relative to its height. Ribbon boards often use 2.0 or wider pixels.</summary>
    public double PixelAspect { get; set; } = 1;
    public int TilesX { get; set; } = 1;
    public int TilesY { get; set; } = 1;
    public VenueCanvasMapping Mapping { get; set; } = VenueCanvasMapping.Fill;
    public bool Enabled { get; set; } = true;

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Id = Id.Trim();
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = "LED board";
        if (Name.Length > 80) Name = Name[..80];
        ChannelId = (ChannelId ?? "").Trim();
        DisplayId = (DisplayId ?? "").Trim();
        LayoutId = (LayoutId ?? "").Trim();
        WidthPx = Math.Clamp(WidthPx, 64, 16384);
        HeightPx = Math.Clamp(HeightPx, 64, 16384);
        Rotation = ((Rotation % 360) + 360) % 360;
        Rotation = Rotation switch { 0 => 0, 90 => 90, 180 => 180, 270 => 270, _ => (int)Math.Round(Rotation / 90.0) * 90 % 360 };
        PixelAspect = double.IsFinite(PixelAspect) ? Math.Clamp(PixelAspect, 0.1, 10) : 1;
        TilesX = Math.Clamp(TilesX, 1, 32);
        TilesY = Math.Clamp(TilesY, 1, 32);
        if (!Enum.IsDefined(Mapping)) Mapping = VenueCanvasMapping.Fill;
    }

    public VenueCanvas Copy() => new()
    {
        Id = Id, Name = Name, ChannelId = ChannelId, DisplayId = DisplayId, LayoutId = LayoutId,
        WidthPx = WidthPx, HeightPx = HeightPx, Rotation = Rotation, PixelAspect = PixelAspect,
        TilesX = TilesX, TilesY = TilesY, Mapping = Mapping, Enabled = Enabled
    };
}

/// <summary>One LED cabinet or tile inside a tiled canvas.</summary>
public sealed record VenueCanvasTile(int Column, int Row, double X, double Y, double Width, double Height,
    double SourceX, double SourceY, double SourceWidth, double SourceHeight, string Label);

/// <summary>The resolved output geometry of one venue canvas.</summary>
public sealed class VenueCanvasGeometry
{
    public string CanvasId { get; set; } = "";
    public string Name { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    /// <summary>Picture raster after pixel-aspect correction (wide pixels widen the source).</summary>
    public int SourceWidth { get; set; }
    public int SourceHeight { get; set; }
    public int Rotation { get; set; }
    public double PixelAspect { get; set; } = 1;
    public int TilesX { get; set; } = 1;
    public int TilesY { get; set; } = 1;
    public string Mapping { get; set; } = "Fill";
    public bool Is4K { get; set; }
    public bool Is8K { get; set; }
    public bool IsRibbon { get; set; }
    public List<VenueCanvasTile> Tiles { get; set; } = [];
    public string Summary { get; set; } = "";
}

/// <summary>Pure geometry rules for venue LED canvases.</summary>
public static class VenueCanvasRules
{
    public static VenueCanvasGeometry Geometry(VenueCanvas? source)
    {
        var canvas = source?.Copy() ?? new VenueCanvas();
        canvas.Normalize();
        var rotated = canvas.Rotation is 90 or 270;
        // The frame the renderer produces is swapped when the board is rotated by a quarter turn.
        var outWidth = rotated ? canvas.HeightPx : canvas.WidthPx;
        var outHeight = rotated ? canvas.WidthPx : canvas.HeightPx;
        // Wide pixels stretch horizontally: a 1000 px ribbon with 2.0 pixels holds a 2000 px picture.
        var sourceWidth = (int)Math.Round(canvas.WidthPx * canvas.PixelAspect);
        var sourceHeight = canvas.HeightPx;
        if (rotated) (sourceWidth, sourceHeight) = (sourceHeight, sourceWidth);
        var tiles = new List<VenueCanvasTile>();
        for (var row = 0; row < canvas.TilesY; row++)
        for (var col = 0; col < canvas.TilesX; col++)
        {
            tiles.Add(new VenueCanvasTile(
                col, row,
                Math.Round(outWidth * (double)col / canvas.TilesX, 2),
                Math.Round(outHeight * (double)row / canvas.TilesY, 2),
                Math.Round((double)outWidth / canvas.TilesX, 2),
                Math.Round((double)outHeight / canvas.TilesY, 2),
                Math.Round((double)sourceWidth / canvas.TilesX, 2) * col,
                Math.Round((double)sourceHeight / canvas.TilesY, 2) * row,
                Math.Round((double)sourceWidth / canvas.TilesX, 2),
                Math.Round((double)sourceHeight / canvas.TilesY, 2),
                $"R{row + 1} C{col + 1}"));
        }
        var longest = Math.Max(outWidth, outHeight);
        var ratio = canvas.WidthPx >= canvas.HeightPx
            ? (double)canvas.WidthPx * canvas.PixelAspect / canvas.HeightPx
            : (double)canvas.HeightPx * canvas.PixelAspect / canvas.WidthPx;
        var geometry = new VenueCanvasGeometry
        {
            CanvasId = canvas.Id, Name = canvas.Name,
            Width = outWidth, Height = outHeight,
            SourceWidth = sourceWidth, SourceHeight = sourceHeight,
            Rotation = canvas.Rotation, PixelAspect = canvas.PixelAspect,
            TilesX = canvas.TilesX, TilesY = canvas.TilesY,
            Mapping = canvas.Mapping.ToString(),
            Is4K = longest >= 3840, Is8K = longest >= 7680,
            IsRibbon = ratio >= 2.5,
            Tiles = tiles
        };
        var kind = geometry.Is8K ? "8K" : geometry.Is4K ? "4K" : geometry.IsRibbon ? "Ribbon" : "LED";
        geometry.Summary = $"{kind} · {outWidth}×{outHeight} out · source {sourceWidth}×{sourceHeight} · "
            + $"rot {canvas.Rotation}° · aspect {canvas.PixelAspect:0.##} · {canvas.TilesX}×{canvas.TilesY} tiles · {canvas.Mapping}";
        return geometry;
    }

    /// <summary>
    /// Binds the canvas to its venue channel and show display, so a canvas drives a real channel
    /// instead of being a separate list. Returns false when no channel matches.
    /// </summary>
    public static bool ApplyToChannel(VenueState state, VenueCanvas canvas)
    {
        if (state is null || canvas is null) return false;
        var channel = state.Channels.FirstOrDefault(item =>
            string.Equals(item.Id, canvas.ChannelId, StringComparison.OrdinalIgnoreCase)
            || (canvas.ChannelId.Length == 0 && canvas.DisplayId.Length > 0
                && string.Equals(item.DisplayId, canvas.DisplayId, StringComparison.OrdinalIgnoreCase)));
        if (channel is null) return false;
        if (canvas.DisplayId.Length > 0) channel.DisplayId = canvas.DisplayId;
        if (canvas.LayoutId.Length > 0) channel.LayoutId = canvas.LayoutId;
        return true;
    }

    public static List<VenueCanvas> NormalizeAll(IEnumerable<VenueCanvas>? canvases)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var clean = new List<VenueCanvas>();
        foreach (var canvas in canvases ?? [])
        {
            if (canvas is null) continue;
            canvas.Normalize();
            if (!seen.Add(canvas.Id)) continue;
            clean.Add(canvas);
            if (clean.Count >= 64) break;
        }
        return clean;
    }

    /// <summary>
    /// First enabled canvas bound to a venue channel, used by the channel output. A canvas on
    /// the channel wins; otherwise a canvas with no channel but the channel's display is used.
    /// </summary>
    public static VenueCanvas? CanvasForChannel(VenueState? state, string? channelId)
    {
        var id = (channelId ?? "").Trim();
        if (state?.Canvases is null || id.Length == 0) return null;
        var direct = state.Canvases.FirstOrDefault(canvas => canvas is not null && canvas.Enabled
            && string.Equals((canvas.ChannelId ?? "").Trim(), id, StringComparison.OrdinalIgnoreCase));
        if (direct is not null) return direct;
        var channel = state.Channels?.FirstOrDefault(item => item is not null
            && string.Equals((item.Id ?? "").Trim(), id, StringComparison.OrdinalIgnoreCase));
        var displayId = (channel?.DisplayId ?? "").Trim();
        if (displayId.Length == 0) return null;
        return state.Canvases.FirstOrDefault(canvas => canvas is not null && canvas.Enabled
            && string.IsNullOrWhiteSpace(canvas.ChannelId)
            && string.Equals((canvas.DisplayId ?? "").Trim(), displayId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>First enabled canvas that drives a display, either through its channel or directly.</summary>
    public static VenueCanvas? CanvasForDisplay(VenueState? state, string? displayId)
    {
        var id = (displayId ?? "").Trim();
        if (state?.Canvases is null || id.Length == 0) return null;
        var channels = state.Channels ?? [];
        foreach (var canvas in state.Canvases)
        {
            if (canvas is null || !canvas.Enabled) continue;
            var channelId = (canvas.ChannelId ?? "").Trim();
            if (channelId.Length == 0) continue;
            var channel = channels.FirstOrDefault(item => item is not null
                && string.Equals((item.Id ?? "").Trim(), channelId, StringComparison.OrdinalIgnoreCase));
            if (channel is not null
                && string.Equals((channel.DisplayId ?? "").Trim(), id, StringComparison.OrdinalIgnoreCase))
                return canvas;
        }
        return state.Canvases.FirstOrDefault(canvas => canvas is not null && canvas.Enabled
            && string.Equals((canvas.DisplayId ?? "").Trim(), id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Compact change signature for a canvas, used by output windows to detect edits.</summary>
    public static string Signature(VenueCanvas? canvas)
    {
        if (canvas is null) return "";
        return string.Join("|",
            canvas.Id ?? "", canvas.Name ?? "", canvas.ChannelId ?? "", canvas.DisplayId ?? "",
            canvas.LayoutId ?? "",
            canvas.WidthPx.ToString(CultureInfo.InvariantCulture),
            canvas.HeightPx.ToString(CultureInfo.InvariantCulture),
            canvas.Rotation.ToString(CultureInfo.InvariantCulture),
            canvas.PixelAspect.ToString("0.###", CultureInfo.InvariantCulture),
            canvas.TilesX.ToString(CultureInfo.InvariantCulture),
            canvas.TilesY.ToString(CultureInfo.InvariantCulture),
            canvas.Mapping.ToString(), canvas.Enabled ? "1" : "0");
    }

    /// <summary>
    /// Maps a layout picture onto the canvas output. Placements live on the corrected unrotated
    /// board (WidthPx*PixelAspect by HeightPx); the output scale then squeezes that board into the
    /// final raster, and the rotation turns the board by 0, 90, 180 or 270 degrees.
    /// </summary>
    public static VenueCanvasMap Map(VenueCanvasGeometry? geometry, double layoutWidth, double layoutHeight)
    {
        var g = geometry ?? Geometry(null);
        var rotated = g.Rotation is 90 or 270;
        var correctedWidth = Math.Max(1, rotated ? g.SourceHeight : g.SourceWidth);
        var correctedHeight = Math.Max(1, rotated ? g.SourceWidth : g.SourceHeight);
        var outWidth = Math.Max(1, g.Width);
        var outHeight = Math.Max(1, g.Height);
        var frameWidth = rotated ? correctedHeight : correctedWidth;
        var frameHeight = rotated ? correctedWidth : correctedHeight;
        var lw = double.IsFinite(layoutWidth) && layoutWidth > 0.001 ? layoutWidth : 1920;
        var lh = double.IsFinite(layoutHeight) && layoutHeight > 0.001 ? layoutHeight : 1080;
        var placements = new List<VenueCanvasPlacement>();
        var mapping = (g.Mapping ?? "Fill").Trim();
        if (string.Equals(mapping, "Fit", StringComparison.OrdinalIgnoreCase))
        {
            var scale = Math.Min(correctedWidth / lw, correctedHeight / lh);
            var width = lw * scale;
            var height = lh * scale;
            placements.Add(new VenueCanvasPlacement(
                (correctedWidth - width) / 2, (correctedHeight - height) / 2, width, height,
                0, 0, 1, 1));
        }
        else if (string.Equals(mapping, "Crop", StringComparison.OrdinalIgnoreCase))
        {
            // Cover the board with the layout, then cut the overflowing edges evenly.
            var scale = Math.Max(correctedWidth / lw, correctedHeight / lh);
            var fullWidth = lw * scale;
            var fullHeight = lh * scale;
            var visibleWidth = Math.Clamp(correctedWidth / fullWidth, 0.02, 1);
            var visibleHeight = Math.Clamp(correctedHeight / fullHeight, 0.02, 1);
            placements.Add(new VenueCanvasPlacement(0, 0, correctedWidth, correctedHeight,
                (1 - visibleWidth) / 2, (1 - visibleHeight) / 2, visibleWidth, visibleHeight));
        }
        else if (string.Equals(mapping, "Tile", StringComparison.OrdinalIgnoreCase))
        {
            // Repeat along the long axis of the board, keeping the whole layout visible.
            if (correctedWidth >= correctedHeight)
            {
                var scale = correctedHeight / lh;
                var tileWidth = Math.Max(1, lw * scale);
                var count = Math.Clamp((int)Math.Ceiling(correctedWidth / tileWidth - 0.0001), 1, 256);
                for (var index = 0; index < count; index++)
                    placements.Add(new VenueCanvasPlacement(index * tileWidth, 0, tileWidth, correctedHeight,
                        0, 0, 1, 1));
            }
            else
            {
                var scale = correctedWidth / lw;
                var tileHeight = Math.Max(1, lh * scale);
                var count = Math.Clamp((int)Math.Ceiling(correctedHeight / tileHeight - 0.0001), 1, 256);
                for (var index = 0; index < count; index++)
                    placements.Add(new VenueCanvasPlacement(0, index * tileHeight, correctedWidth, tileHeight,
                        0, 0, 1, 1));
            }
        }
        else
        {
            // Fill (the default): stretch the layout across the whole corrected board.
            placements.Add(new VenueCanvasPlacement(0, 0, correctedWidth, correctedHeight, 0, 0, 1, 1));
        }
        return new VenueCanvasMap
        {
            CorrectedWidth = correctedWidth,
            CorrectedHeight = correctedHeight,
            OutputWidth = outWidth,
            OutputHeight = outHeight,
            Rotation = g.Rotation,
            OutputScaleX = (double)outWidth / frameWidth,
            OutputScaleY = (double)outHeight / frameHeight,
            Placements = placements
        };
    }
}

/// <summary>One copy of the layout picture placed on the corrected canvas board.</summary>
public sealed record VenueCanvasPlacement(double X, double Y, double Width, double Height,
    double SourceX, double SourceY, double SourceWidth, double SourceHeight);

/// <summary>How a layout picture maps onto a canvas output: board size, rotation and copies.</summary>
public sealed class VenueCanvasMap
{
    /// <summary>Unrotated corrected board size in square-pixel units (WidthPx*PixelAspect by HeightPx).</summary>
    public double CorrectedWidth { get; set; } = 1;
    public double CorrectedHeight { get; set; } = 1;
    /// <summary>Final raster size in physical pixels, already swapped for 90/270 degree rotation.</summary>
    public int OutputWidth { get; set; } = 1;
    public int OutputHeight { get; set; } = 1;
    public int Rotation { get; set; }
    /// <summary>Scale from the rotated corrected frame into the output raster.</summary>
    public double OutputScaleX { get; set; } = 1;
    public double OutputScaleY { get; set; } = 1;
    public List<VenueCanvasPlacement> Placements { get; set; } = [];

    [JsonIgnore]
    public string Summary => $"{OutputWidth}×{OutputHeight} · rot {Rotation}° · {Placements.Count} placement{(Placements.Count == 1 ? "" : "s")} · scale {OutputScaleX:0.##}/{OutputScaleY:0.##}";
}

// ══════════════════════════════════════════════════════════════════════════════════════════════
// Stage 2 · Show Control rundown (preview and one-button GO)
// ══════════════════════════════════════════════════════════════════════════════════════════════

public enum ShowRundownKind { Layout, Media, LiveVideo, Lighting, Audio, VenueDevice, Moment, Wayfinding, Wait }

/// <summary>One cue in a show rundown. Every field is persisted in venue.json.</summary>
public sealed class ShowRundownCue
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Label { get; set; } = "Cue";
    public ShowRundownKind Kind { get; set; } = ShowRundownKind.Layout;
    public string DisplayId { get; set; } = "";
    public string LayoutId { get; set; } = "";
    public string MediaPath { get; set; } = "";
    public string SourceName { get; set; } = "";
    public string LightingCueId { get; set; } = "";
    public string AudioCueId { get; set; } = "";
    public string MomentId { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public double Value { get; set; } = 1;
    public string BoardId { get; set; } = "";
    public double Seconds { get; set; }
    public bool Enabled { get; set; } = true;
    public string Notes { get; set; } = "";

    [JsonIgnore]
    public string ActionText => Kind switch
    {
        ShowRundownKind.Layout => string.IsNullOrWhiteSpace(LayoutId) ? "Layout" : $"Layout {LayoutId}",
        ShowRundownKind.Media => string.IsNullOrWhiteSpace(MediaPath) ? "Media" : Path.GetFileName(MediaPath),
        ShowRundownKind.LiveVideo => string.IsNullOrWhiteSpace(SourceName) ? "Live video" : $"Live {SourceName}",
        ShowRundownKind.Lighting => string.IsNullOrWhiteSpace(LightingCueId) ? "Lighting" : $"Light {LightingCueId}",
        ShowRundownKind.Audio => string.IsNullOrWhiteSpace(AudioCueId) ? "Audio" : $"Audio {AudioCueId}",
        ShowRundownKind.VenueDevice => string.IsNullOrWhiteSpace(DeviceId) ? "Device" : $"Device {DeviceId} = {Value:0.##}",
        ShowRundownKind.Moment => string.IsNullOrWhiteSpace(MomentId) ? "Moment" : $"Moment {MomentId}",
        ShowRundownKind.Wayfinding => string.IsNullOrWhiteSpace(BoardId) ? "Wayfinding" : $"Board {BoardId}",
        ShowRundownKind.Wait => $"Wait {Seconds:0.#} s",
        _ => Kind.ToString()
    };

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Id = Id.Trim();
        Label = (Label ?? "").Trim();
        if (Label.Length == 0) Label = Kind.ToString();
        if (Label.Length > 100) Label = Label[..100];
        if (!Enum.IsDefined(Kind)) Kind = ShowRundownKind.Layout;
        DisplayId = (DisplayId ?? "").Trim();
        LayoutId = (LayoutId ?? "").Trim();
        MediaPath = (MediaPath ?? "").Trim();
        SourceName = (SourceName ?? "").Trim();
        LightingCueId = (LightingCueId ?? "").Trim();
        AudioCueId = (AudioCueId ?? "").Trim();
        MomentId = (MomentId ?? "").Trim();
        DeviceId = (DeviceId ?? "").Trim();
        BoardId = (BoardId ?? "").Trim();
        Value = double.IsFinite(Value) ? Math.Clamp(Value, -10000, 10000) : 1;
        Seconds = double.IsFinite(Seconds) ? Math.Clamp(Seconds, 0, 3600) : 0;
        Notes = (Notes ?? "").Trim();
        if (Notes.Length > 400) Notes = Notes[..400];
    }

    public ShowRundownCue Copy() => new()
    {
        Id = Id, Label = Label, Kind = Kind, DisplayId = DisplayId, LayoutId = LayoutId,
        MediaPath = MediaPath, SourceName = SourceName, LightingCueId = LightingCueId,
        AudioCueId = AudioCueId, MomentId = MomentId, DeviceId = DeviceId, Value = Value,
        BoardId = BoardId, Seconds = Seconds, Enabled = Enabled, Notes = Notes
    };
}

/// <summary>A named cue list (rundown) for one show or one screen.</summary>
public sealed class ShowRundown
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Rundown";
    public bool Loop { get; set; }
    public string Notes { get; set; } = "";
    public List<ShowRundownCue> Cues { get; set; } = [];

    [JsonIgnore] public string Summary => $"{Cues.Count} cue{(Cues.Count == 1 ? "" : "s")}{(Loop ? " · loop" : "")}";

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Id = Id.Trim();
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = "Rundown";
        if (Name.Length > 80) Name = Name[..80];
        Notes = (Notes ?? "").Trim();
        if (Notes.Length > 400) Notes = Notes[..400];
        Cues = (Cues ?? []).Where(cue => cue is not null).Take(500).ToList();
        foreach (var cue in Cues) cue.Normalize();
    }

    public ShowRundown Copy() => new()
    {
        Id = Id, Name = Name, Loop = Loop, Notes = Notes,
        Cues = Cues.Select(cue => cue.Copy()).ToList()
    };
}

/// <summary>
/// The rundown state machine: one cue is on standby (preview) and GO performs it. A cue only
/// becomes the live cue when the operator's callback reports success.
/// </summary>
public sealed class ShowControlRunner
{
    ShowRundown? _list;
    int _standby;
    int _live = -1;
    bool _waiting;
    DateTimeOffset _waitUntil;

    public event Action? Changed;

    public ShowRundown? List => _list;
    public int StandbyIndex => _list is null || _list.Cues.Count == 0 ? -1 : _standby;
    public int LiveIndex => _live;
    public bool IsWaiting => _waiting;
    public ShowRundownCue? StandbyCue => _list is null || StandbyIndex < 0 ? null : _list.Cues[StandbyIndex];
    public ShowRundownCue? LiveCue => _list is null || _live < 0 || _live >= _list.Cues.Count ? null : _list.Cues[_live];
    public string LastMessage { get; private set; } = "Show control ready.";
    /// <summary>Performs one cue. Return false to keep the cue on standby.</summary>
    public Func<ShowRundownCue, bool>? Perform { get; set; }

    public void Load(ShowRundown? list)
    {
        _list = list;
        _live = -1;
        _waiting = false;
        _standby = FirstEnabled(list, 0);
        Changed?.Invoke();
    }

    public void Preview(int index)
    {
        if (_list is null || _list.Cues.Count == 0) return;
        _standby = Math.Clamp(index, 0, _list.Cues.Count - 1);
        Changed?.Invoke();
    }

    public void Next() => Preview(NextEnabled(1));
    public void Previous() => Preview(NextEnabled(-1));

    public void Reset()
    {
        _live = -1;
        _waiting = false;
        _standby = FirstEnabled(_list, 0);
        LastMessage = "Rundown reset to cue 1.";
        Changed?.Invoke();
    }

    /// <summary>True when a timed Wait cue has finished its hold.</summary>
    public void Tick(DateTimeOffset now)
    {
        if (!_waiting) return;
        if (now < _waitUntil) return;
        _waiting = false;
        AdvanceAfterLive();
        Changed?.Invoke();
    }

    public bool Go(out string message)
    {
        if (_list is null || _list.Cues.Count == 0)
        {
            message = LastMessage = "No rundown is loaded.";
            return false;
        }
        if (_waiting)
        {
            message = LastMessage = "A wait cue is still holding the rundown.";
            return false;
        }
        var cue = StandbyCue;
        if (cue is null || !cue.Enabled)
        {
            message = LastMessage = "The standby cue is disabled or missing.";
            return false;
        }
        _live = StandbyIndex;
        if (cue.Kind == ShowRundownKind.Wait)
        {
            if (cue.Seconds > 0)
            {
                _waiting = true;
                _waitUntil = DateTimeOffset.Now.AddSeconds(cue.Seconds);
                message = LastMessage = $"WAIT · {cue.Label} · {cue.Seconds:0.#} s";
                Changed?.Invoke();
                return true;
            }
            AdvanceAfterLive();
            message = LastMessage = $"GO · {cue.Label}";
            Changed?.Invoke();
            return true;
        }
        var ok = Perform?.Invoke(cue) ?? true;
        if (!ok)
        {
            _live = -1;
            message = LastMessage = $"BLOCKED · {cue.Label}";
            Changed?.Invoke();
            return false;
        }
        AdvanceAfterLive();
        message = LastMessage = $"GO · {cue.Label}";
        Changed?.Invoke();
        return true;
    }

    void AdvanceAfterLive()
    {
        if (_list is null) return;
        var next = NextEnabled(1);
        if (_list.Loop || next > _live)
        {
            _standby = next;
            if (_list.Loop && next <= _live) _live = -1;
        }
        else
        {
            _standby = Math.Min(_list.Cues.Count - 1, Math.Max(0, _live));
            LastMessage = "End of rundown.";
        }
    }

    int NextEnabled(int direction)
    {
        if (_list is null || _list.Cues.Count == 0) return 0;
        var count = _list.Cues.Count;
        var index = _standby;
        for (var step = 0; step < count; step++)
        {
            index = ((index + direction) % count + count) % count;
            if (_list.Cues[index].Enabled) return index;
        }
        return _standby;
    }

    static int FirstEnabled(ShowRundown? list, int fallback)
    {
        if (list is null || list.Cues.Count == 0) return fallback;
        var index = list.Cues.FindIndex(cue => cue.Enabled);
        return index >= 0 ? index : 0;
    }
}

// ══════════════════════════════════════════════════════════════════════════════════════════════
// Stage 2 · Game-day data bridge (scoreboard and shot clock inputs, screen timecode/shot clock)
// ══════════════════════════════════════════════════════════════════════════════════════════════

public enum GameDayInputKind { Serial, Tcp, Udp, Gpio }
public enum GameDayGpioAction { None, ScoreHome, ScoreAway, ShotClockReset24, ShotClockReset14, ClockToggle, PeriodPlus, Horn }

/// <summary>One scoreboard, shot clock or GPIO input source.</summary>
public sealed class GameDayInput
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Scoreboard input";
    public GameDayInputKind Kind { get; set; } = GameDayInputKind.Serial;
    public bool Enabled { get; set; } = true;
    public string SerialPort { get; set; } = "COM1";
    public int BaudRate { get; set; } = 9600;
    public string Host { get; set; } = "0.0.0.0";
    public int Port { get; set; } = 7801;
    public string Format { get; set; } = "keyvalue";
    public int GpioPin { get; set; } = 1;
    public GameDayGpioAction GpioAction { get; set; } = GameDayGpioAction.None;
    public string LastLine { get; set; } = "";
    public DateTimeOffset? LastAt { get; set; }
    public string LastError { get; set; } = "";

    [JsonIgnore]
    public string EndpointText => Kind switch
    {
        GameDayInputKind.Serial => $"{SerialPort} @ {BaudRate}",
        GameDayInputKind.Tcp => $"TCP {Host}:{Port}",
        GameDayInputKind.Udp => $"UDP {Host}:{Port}",
        GameDayInputKind.Gpio => $"GPIO pin {GpioPin} · {GpioAction}",
        _ => Kind.ToString()
    };

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Id = Id.Trim();
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = "Scoreboard input";
        if (Name.Length > 80) Name = Name[..80];
        if (!Enum.IsDefined(Kind)) Kind = GameDayInputKind.Serial;
        SerialPort = (SerialPort ?? "").Trim();
        if (SerialPort.Length == 0) SerialPort = "COM1";
        if (SerialPort.Length > 40) SerialPort = SerialPort[..40];
        BaudRate = Math.Clamp(BaudRate, 300, 921600);
        Host = (Host ?? "").Trim();
        if (Host.Length == 0) Host = "0.0.0.0";
        if (Host.Length > 120) Host = Host[..120];
        Port = Math.Clamp(Port, 1, 65535);
        Format = (Format ?? "").Trim().ToLowerInvariant();
        if (Format.Length == 0) Format = "keyvalue";
        if (Format is not ("keyvalue" or "csv" or "json" or "gpio")) Format = "keyvalue";
        GpioPin = Math.Clamp(GpioPin, 1, 64);
        if (!Enum.IsDefined(GpioAction)) GpioAction = GameDayGpioAction.None;
        LastLine = (LastLine ?? "").Trim();
        if (LastLine.Length > 200) LastLine = LastLine[..200];
        LastError = (LastError ?? "").Trim();
        if (LastError.Length > 200) LastError = LastError[..200];
    }
}

public sealed class GameDayBridgeSettings
{
    public bool Enabled { get; set; } = true;
    public bool ShotClockOnEveryScreen { get; set; } = true;
    public bool VenueTimecodeOnEveryScreen { get; set; } = true;
    public List<GameDayInput> Inputs { get; set; } = [];

    public void Normalize()
    {
        Inputs = (Inputs ?? []).Where(item => item is not null).Take(32).ToList();
        foreach (var input in Inputs) input.Normalize();
    }
}

/// <summary>Parsers for scoreboard and shot-clock input lines.</summary>
public static class GameDayBridgeRules
{
    public const string ShotClockFormat = "MM:SS";

    public static DeviceSnapshot? ParseLine(string? line, string? format = null, GameDayInput? source = null)
    {
        var text = (line ?? "").Trim();
        if (text.Length == 0) return null;
        var kind = (format ?? "keyvalue").Trim().ToLowerInvariant();
        var name = string.IsNullOrWhiteSpace(source?.Name) ? "game-day bridge" : source!.Name;
        if (kind == "gpio" || text.StartsWith("GPIO", StringComparison.OrdinalIgnoreCase) || text.StartsWith("PIN", StringComparison.OrdinalIgnoreCase))
            return ParseGpio(text, source, name);
        if (kind == "json" || text.StartsWith('{')) return ParseJson(text, name);
        if (kind == "csv") return ParseCsv(text, name);
        return ParseKeyValue(text, name);
    }

    static DeviceSnapshot? ParseKeyValue(string text, string source)
    {
        int? home = null, away = null, clock = null, period = null, shot = null, playClock = null, down = null, togo = null, ballOn = null;
        bool? clockRun = null, shotRun = null, playRun = null;
        foreach (var piece in text.Split([',', ';', ' ', '\t', '|', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var split = piece.Split('=', 2);
            if (split.Length != 2) continue;
            var key = split[0].Trim().ToUpperInvariant();
            var value = split[1].Trim();
            switch (key)
            {
                case "HOME": case "HOMESCORE": case "HOME_SCORE": home = Int(value); break;
                case "AWAY": case "AWAYSCORE": case "AWAY_SCORE": away = Int(value); break;
                case "CLOCK": case "GAMECLOCK": case "GAME_CLOCK": clock = ClockSeconds(value); break;
                case "CLOCKRUN": case "CLOCK_RUN": clockRun = Bool(value); break;
                case "PERIOD": case "QUARTER": case "HALF": period = Int(value); break;
                case "SHOT": case "SHOTCLOCK": case "SHOT_CLOCK": shot = ShotClock(value); break;
                case "SHOTRUN": case "SHOT_RUN": shotRun = Bool(value); break;
                case "PLAYCLOCK": case "PLAY_CLOCK": case "PLAYC": playClock = ClockSeconds(value); break;
                case "PLAYRUN": case "PLAY_RUN": playRun = Bool(value); break;
                case "DOWN": down = Int(value); break;
                case "TOGO": case "TO_GO": togo = Int(value); break;
                case "BALLON": case "BALL_ON": ballOn = Int(value); break;
            }
        }
        var snapshot = new DeviceSnapshot(home, away, clock, clockRun, period, null, null, null, down, togo, ballOn,
            shot, shotRun, playClock, playRun, Source: source);
        return snapshot.HasValues ? snapshot : null;
    }

    static DeviceSnapshot? ParseCsv(string text, string source)
    {
        var parts = text.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length < 4) return null;
        var home = Int(parts.ElementAtOrDefault(0));
        var away = Int(parts.ElementAtOrDefault(1));
        var clock = ClockSeconds(parts.ElementAtOrDefault(2) ?? "");
        var period = Int(parts.ElementAtOrDefault(3));
        var shot = parts.Length > 4 ? ShotClock(parts[4]) : null;
        var shotRun = parts.Length > 5 ? Bool(parts[5]) : null;
        var playClock = parts.Length > 6 ? ClockSeconds(parts[6]) : null;
        var clockRun = parts.Length > 7 ? Bool(parts[7]) : null;
        var snapshot = new DeviceSnapshot(home, away, clock, clockRun, period, null, null, null, null, null, null,
            shot, shotRun, playClock, null, Source: source);
        return snapshot.HasValues ? snapshot : null;
    }

    static DeviceSnapshot? ParseJson(string text, string source)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            string? Text(string key)
            {
                foreach (var property in root.EnumerateObject())
                    if (string.Equals(property.Name, key, StringComparison.OrdinalIgnoreCase)
                        && property.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                        return property.Value.ToString();
                return null;
            }
            int? IntOf(string key) => Int(Text(key));
            bool? BoolOf(string key) => Bool(Text(key));
            var snapshot = new DeviceSnapshot(
                IntOf("home") ?? IntOf("homeScore"), IntOf("away") ?? IntOf("awayScore"),
                ClockSeconds(Text("clock") ?? Text("clockSeconds") ?? ""), BoolOf("clockRunning"),
                IntOf("period"), null, null, null, IntOf("down"), IntOf("yardsToGo") ?? IntOf("toGo"), IntOf("ballOn"),
                ShotClock(Text("shot") ?? Text("shotClock") ?? Text("shotClockSeconds") ?? ""), BoolOf("shotClockRunning"),
                ClockSeconds(Text("playClock") ?? ""), BoolOf("playClockRunning"), Source: source);
            return snapshot.HasValues ? snapshot : null;
        }
        catch { return null; }
    }

    static DeviceSnapshot? ParseGpio(string text, GameDayInput? source, string owner)
    {
        var parts = text.Replace('=', ' ').Replace(',', ' ').Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        var pin = 0;
        var value = 0;
        for (var index = 0; index < parts.Length; index++)
        {
            var token = parts[index].Trim().ToUpperInvariant();
            if ((token is "GPIO" or "PIN") && index + 1 < parts.Length) { pin = int.TryParse(parts[index + 1], out var p) ? p : 0; continue; }
            if (token is "VALUE" or "STATE" && index + 1 < parts.Length) { value = int.TryParse(parts[index + 1], out var v) ? v : 0; continue; }
            if (int.TryParse(token, out var number))
            {
                if (pin == 0) pin = number;
                else value = number;
            }
        }
        var action = source?.GpioAction ?? GameDayGpioAction.None;
        if (pin > 0 && source?.GpioPin > 0 && pin != source.GpioPin) return null;
        // A contact only acts on its make edge (value 1).
        if (value == 0 || action == GameDayGpioAction.None) return new DeviceSnapshot(Source: owner);
        return GpioSnapshot(action, owner);
    }

    /// <summary>True when a GPIO line is the make edge for the input's configured pin.</summary>
    public static bool GpioPressed(string? line, GameDayInput? source, out GameDayGpioAction action)
    {
        action = source?.GpioAction ?? GameDayGpioAction.None;
        if (source is null || action == GameDayGpioAction.None) return false;
        var text = (line ?? "").Trim();
        if (text.Length == 0) return false;
        if (!text.StartsWith("GPIO", StringComparison.OrdinalIgnoreCase)
            && !text.StartsWith("PIN", StringComparison.OrdinalIgnoreCase)
            && !text.Contains('=')) return false;
        var parts = text.Replace('=', ' ').Replace(',', ' ').Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        var pin = 0;
        var value = 0;
        for (var index = 0; index < parts.Length; index++)
        {
            var token = parts[index].Trim().ToUpperInvariant();
            if (token is "GPIO" or "PIN")
            {
                if (index + 1 < parts.Length && int.TryParse(parts[index + 1], out var p)) pin = p;
                continue;
            }
            if (token is "VALUE" or "STATE")
            {
                if (index + 1 < parts.Length && int.TryParse(parts[index + 1], out var v)) value = v;
                continue;
            }
            if (int.TryParse(token, out var number))
            {
                if (pin == 0) pin = number;
                else value = number;
            }
        }
        if (pin > 0 && source.GpioPin > 0 && pin != source.GpioPin) return false;
        return value != 0;
    }

    public static DeviceSnapshot GpioSnapshot(GameDayGpioAction action, string source = "GPIO") => action switch
    {
        GameDayGpioAction.ScoreHome => new DeviceSnapshot(Source: source),
        GameDayGpioAction.ScoreAway => new DeviceSnapshot(Source: source),
        GameDayGpioAction.ShotClockReset24 => new DeviceSnapshot(ShotClockSeconds: 24, ShotClockRunning: false, Source: source),
        GameDayGpioAction.ShotClockReset14 => new DeviceSnapshot(ShotClockSeconds: 14, ShotClockRunning: false, Source: source),
        GameDayGpioAction.ClockToggle => new DeviceSnapshot(ClockRunning: null, Source: source),
        GameDayGpioAction.PeriodPlus => new DeviceSnapshot(Source: source),
        GameDayGpioAction.Horn => new DeviceSnapshot(ShotClockRunning: false, ClockRunning: false, Source: source),
        _ => new DeviceSnapshot(Source: source)
    };

    static int? Int(string? text) => int.TryParse((text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    static bool? Bool(string? text)
    {
        var clean = (text ?? "").Trim().ToLowerInvariant();
        if (clean is "1" or "true" or "on" or "yes" or "run" or "running") return true;
        if (clean is "0" or "false" or "off" or "no" or "stop" or "stopped") return false;
        return null;
    }

    /// <summary>Clock text: "MM:SS", "HH:MM:SS", "M:SS.t" or plain seconds.</summary>
    public static int? ClockSeconds(string? text)
    {
        var clean = (text ?? "").Trim();
        if (clean.Length == 0) return null;
        if (clean.Contains(':'))
        {
            var parts = clean.Split(':');
            if (parts.Length is < 2 or > 3) return null;
            var seconds = 0;
            foreach (var part in parts)
            {
                if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || number < 0) return null;
                seconds = seconds * 60 + (int)Math.Floor(number);
            }
            return Math.Max(0, seconds);
        }
        if (double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out var plain) && plain >= 0)
            return (int)Math.Floor(plain);
        return null;
    }

    /// <summary>Shot clock text: plain seconds ("24") or MM:SS ("0:24").</summary>
    public static int? ShotClock(string? text)
    {
        var clean = (text ?? "").Trim();
        if (clean.Length == 0) return null;
        if (clean.Contains(':'))
        {
            var clock = ClockSeconds(clean);
            return clock is null ? null : Math.Clamp(clock.Value, 0, 99);
        }
        if (double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            return Math.Clamp((int)Math.Round(value, MidpointRounding.AwayFromZero), 0, 99);
        return null;
    }

    public static string FormatShotClock(int seconds) => $"{Math.Clamp(seconds, 0, 99):00}";

    /// <summary>The clock line every venue screen can show: venue timecode and shot clock.</summary>
    public static string ScreenReadout(GameState state, TimecodeSettings timecode, TimecodeClock? clock, DateTimeOffset now,
        bool showShotClock = true, bool showTimecode = true)
    {
        var parts = new List<string>(2);
        if (showTimecode) parts.Add("TC " + VenueTimecode.LabelAt(timecode ?? new TimecodeSettings(), clock, now));
        if (showShotClock) parts.Add("SHOT " + FormatShotClock(state?.ShotClockSeconds ?? 0) + (state?.ShotClockRunning == true ? " RUN" : ""));
        return string.Join(" · ", parts);
    }
}

// ══════════════════════════════════════════════════════════════════════════════════════════════
// Stage 2 · Safety and compliance (fallback, sponsor limits, league-rules checklist)
// ══════════════════════════════════════════════════════════════════════════════════════════════

public sealed class SponsorLimitSettings
{
    public bool Enabled { get; set; }
    public int MaxSecondsPerHourPerSponsor { get; set; } = 120;
    public int MinGapSeconds { get; set; } = 30;

    public void Normalize()
    {
        MaxSecondsPerHourPerSponsor = Math.Clamp(MaxSecondsPerHourPerSponsor, 1, 3600);
        MinGapSeconds = Math.Clamp(MinGapSeconds, 0, 3600);
    }

    [JsonIgnore]
    public string Summary => Enabled
        ? $"on · max {MaxSecondsPerHourPerSponsor}s/hour per sponsor · gap {MinGapSeconds}s"
        : "off";
}

public sealed class LeagueRuleItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public bool Required { get; set; } = true;
    public bool Checked { get; set; }
    public DateTimeOffset? CheckedAt { get; set; }

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Id = Id.Trim();
        Title = (Title ?? "").Trim();
        if (Title.Length > 160) Title = Title[..160];
    }
}

public sealed class VenueSafetySettings
{
    public string LeagueProfile { get; set; } = "Generic";
    public string SafeFallbackLayoutId { get; set; } = "";
    public string SafeFallbackText { get; set; } = "SAFE CARD";
    /// <summary>When on, a board cannot go live until every required league rule is checked.</summary>
    public bool RequireChecklist { get; set; }
    public List<LeagueRuleItem> Checklist { get; set; } = [];
    public SponsorLimitSettings SponsorLimits { get; set; } = new();

    public void Normalize()
    {
        LeagueProfile = LeagueRuleProfiles.NormalizeProfile(LeagueProfile);
        SafeFallbackLayoutId = (SafeFallbackLayoutId ?? "").Trim();
        SafeFallbackText = (SafeFallbackText ?? "").Trim();
        if (SafeFallbackText.Length == 0) SafeFallbackText = "SAFE CARD";
        if (SafeFallbackText.Length > 120) SafeFallbackText = SafeFallbackText[..120];
        SponsorLimits ??= new SponsorLimitSettings();
        SponsorLimits.Normalize();
        var previous = (Checklist ?? []).Where(item => item is not null).ToList();
        foreach (var item in previous) item.Normalize();
        // The checklist always matches the chosen league profile. Switching profile drops the old
        // league's rules and keeps the checked state of any rule that exists in both profiles.
        var clean = new List<LeagueRuleItem>();
        foreach (var defaultItem in LeagueRuleProfiles.Defaults(LeagueProfile))
        {
            var old = previous.FirstOrDefault(item => string.Equals(item.Title, defaultItem.Title, StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.Id, defaultItem.Id, StringComparison.OrdinalIgnoreCase));
            clean.Add(new LeagueRuleItem
            {
                Id = defaultItem.Id, Title = defaultItem.Title, Required = defaultItem.Required,
                Checked = old?.Checked ?? false, CheckedAt = old?.CheckedAt
            });
        }
        Checklist = clean;
    }
}

/// <summary>League rule checklist templates. These are checklists, not legal advice.</summary>
public static class LeagueRuleProfiles
{
    public sealed record RuleDefault(string Id, string Title, bool Required);

    public static readonly string[] Profiles = ["Generic", "NFL", "CFB", "NBA", "MLB"];

    public static string NormalizeProfile(string? profile)
    {
        var clean = (profile ?? "").Trim();
        var match = Profiles.FirstOrDefault(item => string.Equals(item, clean, StringComparison.OrdinalIgnoreCase));
        return match ?? "Generic";
    }

    public static IReadOnlyList<RuleDefault> Defaults(string? profile) => NormalizeProfile(profile) switch
    {
        "NFL" =>
        [
            new("nfl-1", "Live game action on venue boards comes from the rights-holder feed.", true),
            new("nfl-2", "Replay shown on venue boards is an approved broadcast replay.", true),
            new("nfl-3", "Sponsor placements are limited to contracted positions and counts.", true),
            new("nfl-4", "League emergency and public-safety messages override all boards.", true)
        ],
        "CFB" =>
        [
            new("cfb-1", "Home-team and conference replay rules are checked before showing a replay.", true),
            new("cfb-2", "No live action on ribbon boards during a play.", true),
            new("cfb-3", "Sponsor rotations stay inside the contracted hour limit.", true),
            new("cfb-4", "Emergency messages take every board and channel.", true)
        ],
        "NBA" =>
        [
            new("nba-1", "Shot clock and game clock on venue boards follow the official scorer.", true),
            new("nba-2", "Replay packages are cleared by the broadcast rights holder.", true),
            new("nba-3", "Sponsor rotation limits and centre-hung rotation order are checked.", true),
            new("nba-4", "Emergency and public-safety messages override all boards.", true)
        ],
        "MLB" =>
        [
            new("mlb-1", "Out-of-town scores come from the approved league feed.", true),
            new("mlb-2", "Sponsor reads and fan prompts stay inside the contracted limits.", true),
            new("mlb-3", "Replay and live action on the outfield board follow rights-holder rules.", true),
            new("mlb-4", "Emergency and public-safety messages override all boards.", true)
        ],
        _ =>
        [
            new("generic-1", "Live action and replay on venue boards are cleared for this venue.", true),
            new("generic-2", "Sponsor limits follow the venue contract.", true),
            new("generic-3", "Emergency and public-safety messages override all boards.", true)
        ]
    };
}

public sealed class VenueComplianceCheck
{
    public string BoardId { get; set; } = "";
    public string Name { get; set; } = "";
    public bool LiveAllowed { get; set; }
    public List<string> Blockers { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
    public string StateText => LiveAllowed ? (Warnings.Count > 0 ? "CLEARED · WARN" : "CLEARED") : "BLOCKED";
    public string Line => $"{Name} · {StateText}" + (Blockers.Count > 0 ? " · " + string.Join("; ", Blockers)
        : Warnings.Count > 0 ? " · " + string.Join("; ", Warnings) : "");
}

public sealed record SponsorAllowance(bool Allowed, int SecondsLastHour, int SecondsSinceLast, string Reason);

/// <summary>Compliance checks: checklist gate, safe fallback, sponsor limits and per-channel fallback.</summary>
public static class VenueComplianceRules
{
    /// <summary>Checks one sponsor against the hour limit and the minimum gap.</summary>
    public static SponsorAllowance SponsorAllowed(SponsorLimitSettings? limits, string? sponsor,
        IEnumerable<VenueProof>? proof, DateTimeOffset now, double itemSeconds)
    {
        var name = (sponsor ?? "").Trim();
        if (limits is null || !limits.Enabled || name.Length == 0)
            return new SponsorAllowance(true, 0, int.MaxValue, "");
        var hourAgo = now.AddHours(-1);
        // Only lines with a real play time count: a held line has 0 seconds and must not reset the gap.
        var recent = (proof ?? []).Where(line => line is not null
            && line.Seconds > 0
            && string.Equals((line.Sponsor ?? "").Trim(), name, StringComparison.OrdinalIgnoreCase)
            && line.At >= hourAgo && line.At <= now).OrderByDescending(line => line.At).ToList();
        var seconds = (int)Math.Round(recent.Sum(line => Math.Max(0, line.Seconds)));
        if (seconds + itemSeconds > limits.MaxSecondsPerHourPerSponsor)
            return new SponsorAllowance(false, seconds, int.MaxValue,
                $"{name} has {seconds}s in the last hour; limit {limits.MaxSecondsPerHourPerSponsor}s");
        if (limits.MinGapSeconds > 0 && recent.Count > 0)
        {
            var gap = (now - recent[0].At).TotalSeconds;
            if (gap < limits.MinGapSeconds)
                return new SponsorAllowance(false, seconds, (int)gap,
                    $"{name} played {gap:0}s ago; minimum gap {limits.MinGapSeconds}s");
        }
        return new SponsorAllowance(true, seconds, int.MaxValue, "");
    }

    public static VenueComplianceCheck CheckBoard(VenueState state, ScorebugDisplay display, DateTimeOffset now)
    {
        var safety = state.Safety ?? new VenueSafetySettings();
        var check = new VenueComplianceCheck { BoardId = display.Id, Name = string.IsNullOrWhiteSpace(display.Name) ? display.Id : display.Name };
        var required = safety.Checklist.Where(item => item.Required && !string.IsNullOrWhiteSpace(item.Title)).ToList();
        if (safety.RequireChecklist)
        {
            foreach (var item in required.Where(item => !item.Checked))
                check.Blockers.Add($"Rule not checked: {item.Title}");
        }
        else if (required.Any(item => !item.Checked))
        {
            check.Warnings.Add($"{required.Count(item => !item.Checked)} league rule{(required.Count(item => !item.Checked) == 1 ? "" : "s")} not checked");
        }
        if (state.Priority.Level == VenuePriority.Emergency && state.Priority.IsActive(now))
            check.Warnings.Add("emergency holds every screen");
        if (safety.SafeFallbackLayoutId.Length == 0)
            check.Warnings.Add("no safe fallback layout set");
        check.LiveAllowed = check.Blockers.Count == 0;
        return check;
    }

    public static List<VenueComplianceCheck> CheckAll(VenueState state, ScorebugCatalog catalog, DateTimeOffset now)
    {
        var checks = new List<VenueComplianceCheck>();
        foreach (var display in catalog?.Displays ?? [])
            checks.Add(CheckBoard(state, display, now));
        return checks;
    }

    /// <summary>Puts every enabled venue channel on the safe fallback card.</summary>
    public static int ApplySafeFallback(VenueState state, string? layoutId = null)
    {
        if (state is null) return 0;
        var fallback = (layoutId ?? state.Safety?.SafeFallbackLayoutId ?? "").Trim();
        var changed = 0;
        foreach (var channel in state.Channels.Where(channel => channel.Enabled))
        {
            if (fallback.Length > 0) channel.OfflineLayoutId = fallback;
            channel.Offline = true;
            changed++;
        }
        return changed;
    }

    /// <summary>Brings every venue channel back to its live output.</summary>
    public static int ClearSafeFallback(VenueState state)
    {
        if (state is null) return 0;
        var changed = 0;
        foreach (var channel in state.Channels.Where(channel => channel.Offline))
        {
            channel.Offline = false;
            changed++;
        }
        return changed;
    }

    public static string Summary(VenueState state, ScorebugCatalog catalog, DateTimeOffset now) =>
        Summary(CheckAll(state, catalog, now), state.Safety?.LeagueProfile ?? "Generic");

    public static string Summary(IEnumerable<VenueComplianceCheck>? checks, string? profile = null)
    {
        var list = (checks ?? []).Where(check => check is not null).ToList();
        var league = LeagueRuleProfiles.NormalizeProfile(profile);
        if (list.Count == 0) return $"{league} · no boards";
        var blocked = list.Count(check => !check.LiveAllowed);
        return blocked > 0
            ? $"{league} · BLOCKED · {blocked}/{list.Count} boards need attention"
            : $"{league} · CLEARED · {list.Count} board{(list.Count == 1 ? "" : "s")}";
    }
}

// ══════════════════════════════════════════════════════════════════════════════════════════════
// Stage 2 · Redundancy (dual machines, failover, processor/channel health, offline cache)
// ══════════════════════════════════════════════════════════════════════════════════════════════

public enum VenueMachineRole { Primary, Backup }
public enum LedProcessorKind { Generic, BromptonTessera, NovaStar, Other }
public enum VenueHealthState { Unknown, Online, Warning, Offline }

public sealed class VenuePlaybackMachine
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Playback A";
    public VenueMachineRole Role { get; set; } = VenueMachineRole.Primary;
    public string Address { get; set; } = "127.0.0.1";
    public bool Enabled { get; set; } = true;
    public bool Online { get; set; }
    public DateTimeOffset? LastHeartbeatAt { get; set; }
    public string LastError { get; set; } = "";

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Id = Id.Trim();
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = "Playback machine";
        if (Name.Length > 80) Name = Name[..80];
        if (!Enum.IsDefined(Role)) Role = VenueMachineRole.Primary;
        Address = (Address ?? "").Trim();
        if (Address.Length == 0) Address = "127.0.0.1";
        if (Address.Length > 120) Address = Address[..120];
        LastError = (LastError ?? "").Trim();
        if (LastError.Length > 200) LastError = LastError[..200];
    }
}

public sealed class LedProcessor
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "LED processor";
    public LedProcessorKind Kind { get; set; } = LedProcessorKind.Generic;
    public string Address { get; set; } = "";
    public int Port { get; set; } = 80;
    public string ChannelId { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public DateTimeOffset? LastSeenAt { get; set; }
    public string LastError { get; set; } = "";

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Id = Id.Trim();
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = "LED processor";
        if (Name.Length > 80) Name = Name[..80];
        if (!Enum.IsDefined(Kind)) Kind = LedProcessorKind.Generic;
        Address = (Address ?? "").Trim();
        if (Address.Length > 120) Address = Address[..120];
        Port = Math.Clamp(Port, 1, 65535);
        ChannelId = (ChannelId ?? "").Trim();
        LastError = (LastError ?? "").Trim();
        if (LastError.Length > 200) LastError = LastError[..200];
    }
}

public sealed class VenueHealthReading
{
    public string TargetId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "Channel";
    public VenueHealthState State { get; set; }
    public string Detail { get; set; } = "";

    public string Line => $"{Name} · {State.ToString().ToUpperInvariant()}" + (Detail.Length > 0 ? " · " + Detail : "");
}

public sealed class VenueRedundancySettings
{
    public bool AutoFailover { get; set; } = true;
    public double FailoverAfterSeconds { get; set; } = 10;
    public string PrimaryMachineId { get; set; } = "";
    public string BackupMachineId { get; set; } = "";
    public List<VenuePlaybackMachine> Machines { get; set; } = [];
    public List<LedProcessor> Processors { get; set; } = [];
    /// <summary>Which playback machine drives each venue channel, keyed by channel id.</summary>
    public Dictionary<string, string> ChannelActiveMachine { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string OfflineCacheFolder { get; set; } = "";
    public DateTimeOffset? CacheBuiltAt { get; set; }
    public int CacheLayoutCount { get; set; }
    public int CacheMediaCount { get; set; }
    public bool CacheComplete { get; set; }

    public void Normalize()
    {
        FailoverAfterSeconds = double.IsFinite(FailoverAfterSeconds) ? Math.Clamp(FailoverAfterSeconds, 1, 300) : 10;
        Machines = (Machines ?? []).Where(machine => machine is not null).Take(8).ToList();
        foreach (var machine in Machines) machine.Normalize();
        Processors = (Processors ?? []).Where(processor => processor is not null).Take(64).ToList();
        foreach (var processor in Processors) processor.Normalize();
        var clean = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in ChannelActiveMachine ?? [])
        {
            var key = (pair.Key ?? "").Trim();
            var value = (pair.Value ?? "").Trim();
            if (key.Length > 0 && value.Length > 0 && clean.Count < 256) clean[key] = value;
        }
        ChannelActiveMachine = clean;
        PrimaryMachineId = (PrimaryMachineId ?? "").Trim();
        BackupMachineId = (BackupMachineId ?? "").Trim();
        OfflineCacheFolder = (OfflineCacheFolder ?? "").Trim();
        if (OfflineCacheFolder.Length > 400) OfflineCacheFolder = OfflineCacheFolder[..400];
    }
}

public sealed class OfflineCacheFile
{
    public string Path { get; set; } = "";
    public string Kind { get; set; } = "";
    public long Bytes { get; set; }
    public bool Present { get; set; }
}

public sealed class OfflineCacheManifest
{
    public DateTimeOffset BuiltAt { get; set; }
    public string Folder { get; set; } = "";
    public int LayoutCount { get; set; }
    public int MediaCount { get; set; }
    public bool Complete { get; set; }
    public List<string> Layouts { get; set; } = [];
    public List<OfflineCacheFile> Files { get; set; } = [];
}

/// <summary>Health checks and failover decisions for venue playback machines, channels and processors.</summary>
public static class VenueRedundancyRules
{
    public static VenueHealthReading EvaluateMachine(VenuePlaybackMachine machine, DateTimeOffset now,
        double warnSeconds = 4, double offlineSeconds = 10)
    {
        var reading = new VenueHealthReading { TargetId = machine.Id, Name = machine.Name, Kind = "Machine" };
        if (!machine.Enabled)
        {
            reading.State = VenueHealthState.Unknown;
            reading.Detail = "disabled";
            return reading;
        }
        if (machine.LastHeartbeatAt is not { } heartbeat)
        {
            reading.State = VenueHealthState.Unknown;
            reading.Detail = machine.Online ? "online · no heartbeat stamp" : "no heartbeat yet";
            return reading;
        }
        var age = Math.Max(0, (now - heartbeat).TotalSeconds);
        if (age >= offlineSeconds)
        {
            reading.State = VenueHealthState.Offline;
            reading.Detail = $"no heartbeat for {age:0.#}s";
        }
        else if (age >= warnSeconds)
        {
            reading.State = VenueHealthState.Warning;
            reading.Detail = $"last heartbeat {age:0.#}s ago";
        }
        else
        {
            reading.State = VenueHealthState.Online;
            reading.Detail = $"heartbeat {age:0.#}s ago";
        }
        return reading;
    }

    public static VenueHealthReading EvaluateProcessor(LedProcessor processor, DateTimeOffset now,
        double timeoutSeconds = 10, bool? reachable = null)
    {
        var reading = new VenueHealthReading { TargetId = processor.Id, Name = processor.Name, Kind = "Processor" };
        if (!processor.Enabled)
        {
            reading.State = VenueHealthState.Unknown;
            reading.Detail = "disabled";
            return reading;
        }
        if (processor.Address.Length == 0)
        {
            reading.State = VenueHealthState.Unknown;
            reading.Detail = "no address";
            return reading;
        }
        if (reachable == false)
        {
            reading.State = VenueHealthState.Offline;
            reading.Detail = processor.LastError.Length > 0 ? processor.LastError : "no response";
            return reading;
        }
        if (reachable == true)
        {
            reading.State = VenueHealthState.Online;
            reading.Detail = $"{processor.Address}:{processor.Port} · reachable";
            return reading;
        }
        if (processor.LastSeenAt is not { } seen)
        {
            reading.State = VenueHealthState.Unknown;
            reading.Detail = "not checked yet";
            return reading;
        }
        var age = Math.Max(0, (now - seen).TotalSeconds);
        if (age > timeoutSeconds)
        {
            reading.State = VenueHealthState.Offline;
            reading.Detail = $"last seen {age:0.#}s ago";
        }
        else
        {
            reading.State = VenueHealthState.Online;
            reading.Detail = $"{processor.Address}:{processor.Port} · seen {age:0.#}s ago";
        }
        return reading;
    }

    public static VenueHealthReading EvaluateChannel(VenueChannel channel, ScorebugCatalog catalog, DateTimeOffset now,
        DateTimeOffset? lastOutputAt = null)
    {
        _ = now;
        var reading = new VenueHealthReading { TargetId = channel.Id, Name = channel.Name, Kind = "Channel" };
        if (!channel.Enabled)
        {
            reading.State = VenueHealthState.Unknown;
            reading.Detail = "disabled";
            return reading;
        }
        if (channel.Offline)
        {
            reading.State = VenueHealthState.Warning;
            reading.Detail = "offline card";
            return reading;
        }
        var display = catalog?.FindDisplay(channel.DisplayId);
        if (display is null)
        {
            reading.State = VenueHealthState.Offline;
            reading.Detail = "display not found";
            return reading;
        }
        reading.State = VenueHealthState.Online;
        reading.Detail = $"{display.Name} · {display.Layouts.Count} layouts"
            + (lastOutputAt is { } at ? $" · output {Math.Max(0, (DateTimeOffset.Now - at).TotalSeconds):0.#}s ago" : "");
        return reading;
    }

    public static List<VenueHealthReading> Health(VenueState state, ScorebugCatalog catalog, DateTimeOffset now,
        IReadOnlyDictionary<string, bool>? processorReach = null, IReadOnlyDictionary<string, DateTimeOffset>? channelOutputs = null)
    {
        var readings = new List<VenueHealthReading>();
        var redundancy = state.Redundancy ?? new VenueRedundancySettings();
        foreach (var machine in redundancy.Machines)
            readings.Add(EvaluateMachine(machine, now));
        foreach (var processor in redundancy.Processors)
        {
            bool? reachable = processorReach is not null && processorReach.TryGetValue(processor.Id, out var value)
                ? value : null;
            readings.Add(EvaluateProcessor(processor, now, reachable: reachable));
        }
        foreach (var channel in state.Channels)
        {
            DateTimeOffset? last = channelOutputs is not null && channelOutputs.TryGetValue(channel.Id, out var at) ? at : null;
            readings.Add(EvaluateChannel(channel, catalog, now, last));
        }
        return readings;
    }

    /// <summary>
    /// The machine that should drive a channel: the primary while it is healthy, else the backup
    /// when auto failover is on and the backup is healthy. Returns null when neither is usable.
    /// </summary>
    public static VenuePlaybackMachine? ResolveMachine(VenueRedundancySettings settings, string channelId,
        DateTimeOffset now, out string reason)
    {
        reason = "";
        var machines = settings.Machines.Where(machine => machine.Enabled).ToList();
        if (machines.Count == 0) { reason = "no playback machines"; return null; }
        var primary = machines.FirstOrDefault(machine => string.Equals(machine.Id, settings.PrimaryMachineId, StringComparison.OrdinalIgnoreCase))
            ?? machines.FirstOrDefault(machine => machine.Role == VenueMachineRole.Primary) ?? machines[0];
        var backup = machines.FirstOrDefault(machine => string.Equals(machine.Id, settings.BackupMachineId, StringComparison.OrdinalIgnoreCase))
            ?? machines.FirstOrDefault(machine => machine.Role == VenueMachineRole.Backup && !ReferenceEquals(machine, primary));
        var currentId = settings.ChannelActiveMachine.TryGetValue(channelId, out var active) ? active : primary.Id;
        var current = machines.FirstOrDefault(machine => string.Equals(machine.Id, currentId, StringComparison.OrdinalIgnoreCase)) ?? primary;
        var currentState = EvaluateMachine(current, now).State;
        if (currentState is VenueHealthState.Online or VenueHealthState.Unknown)
        {
            reason = $"{current.Name} · {currentState}";
            return current;
        }
        if (!settings.AutoFailover)
        {
            reason = $"{current.Name} offline · auto failover off";
            return current;
        }
        if (backup is not null && !ReferenceEquals(backup, current)
            && EvaluateMachine(backup, now).State is VenueHealthState.Online or VenueHealthState.Unknown)
        {
            reason = $"failover {current.Name} → {backup.Name}";
            return backup;
        }
        reason = $"{current.Name} offline · no healthy backup";
        return current;
    }

    /// <summary>Applies auto failover to every enabled channel and updates ChannelActiveMachine.</summary>
    public static int ApplyFailover(VenueState state, DateTimeOffset now, out string message)
    {
        var redundancy = state.Redundancy ?? new VenueRedundancySettings();
        var switched = 0;
        var notes = new List<string>();
        foreach (var channel in state.Channels.Where(channel => channel.Enabled))
        {
            var previous = redundancy.ChannelActiveMachine.TryGetValue(channel.Id, out var active) ? active : "";
            var machine = ResolveMachine(redundancy, channel.Id, now, out var reason);
            if (machine is null) continue;
            if (!string.Equals(previous, machine.Id, StringComparison.OrdinalIgnoreCase))
            {
                redundancy.ChannelActiveMachine[channel.Id] = machine.Id;
                switched++;
                notes.Add($"{channel.Name}: {reason}");
            }
        }
        message = switched == 0 ? "Failover: every channel is already on its best machine."
            : $"Failover: {switched} channel{(switched == 1 ? "" : "s")} moved · {string.Join("; ", notes.Take(3))}";
        return switched;
    }

    public static string Summary(VenueState state, ScorebugCatalog catalog, DateTimeOffset now)
    {
        var readings = Health(state, catalog, now);
        if (readings.Count == 0) return "no machines, processors or channels";
        var offline = readings.Count(reading => reading.State == VenueHealthState.Offline);
        var warning = readings.Count(reading => reading.State == VenueHealthState.Warning);
        var online = readings.Count(reading => reading.State == VenueHealthState.Online);
        return offline > 0 ? $"FAILOVER · {offline} offline · {online} online"
            : warning > 0 ? $"ATTENTION · {warning} warning · {online} online"
            : $"{online}/{readings.Count} healthy";
    }
}

/// <summary>Offline content cache: writes the show document and caches referenced media so a
/// playback machine can run a show with the network down.</summary>
public static class VenueOfflineCacheRules
{
    public const string CacheFolderName = "offline-cache";
    public const string ShowFileName = "show-export.json";
    public const string ManifestFileName = "offline-cache.json";

    public static OfflineCacheManifest Build(ScorebugCatalog catalog, string folder, IEnumerable<string>? mediaPaths = null,
        DateTimeOffset? now = null, bool copyMedia = false)
    {
        var stamp = now ?? DateTimeOffset.Now;
        var path = ResolveFolder(folder);
        Directory.CreateDirectory(path);
        var manifest = new OfflineCacheManifest { BuiltAt = stamp, Folder = path };
        if (catalog is not null)
        {
            foreach (var display in catalog.Displays)
            foreach (var layout in display.Layouts)
                manifest.Layouts.Add($"{display.Name} · {layout.Name}");
            manifest.LayoutCount = manifest.Layouts.Count;
            try
            {
                var document = JsonSerializer.Serialize(catalog.ExportDocument(), new JsonSerializerOptions { WriteIndented = true });
                var showPath = Path.Combine(path, ShowFileName);
                File.WriteAllText(showPath, document);
                manifest.Files.Add(new OfflineCacheFile
                {
                    Path = ShowFileName, Kind = "show", Bytes = new FileInfo(showPath).Length, Present = true
                });
            }
            catch { }
        }
        var mediaFolder = Path.Combine(path, "media");
        foreach (var media in (mediaPaths ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            manifest.MediaCount++;
            if (!File.Exists(media))
            {
                manifest.Files.Add(new OfflineCacheFile { Path = media, Kind = "media", Present = false });
                continue;
            }
            var info = new FileInfo(media);
            var name = mediaFolder.Length > 0 ? Path.Combine(mediaFolder, info.Name) : info.Name;
            try
            {
                if (copyMedia)
                {
                    Directory.CreateDirectory(mediaFolder);
                    File.Copy(media, name, true);
                }
                manifest.Files.Add(new OfflineCacheFile
                {
                    Path = copyMedia ? Path.Combine("media", info.Name) : media,
                    Kind = "media", Bytes = info.Length, Present = true
                });
            }
            catch
            {
                manifest.Files.Add(new OfflineCacheFile { Path = media, Kind = "media", Present = false });
            }
        }
        manifest.Complete = manifest.Files.All(file => file.Present) && manifest.LayoutCount > 0;
        File.WriteAllText(Path.Combine(path, ManifestFileName), JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
        return manifest;
    }

    public static OfflineCacheManifest Verify(string folder, DateTimeOffset? now = null)
    {
        _ = now;
        var path = ResolveFolder(folder);
        var manifestPath = Path.Combine(path, ManifestFileName);
        if (!File.Exists(manifestPath))
            return new OfflineCacheManifest { Folder = path, Complete = false };
        try
        {
            var manifest = JsonSerializer.Deserialize<OfflineCacheManifest>(File.ReadAllText(manifestPath)) ?? new OfflineCacheManifest();
            manifest.Folder = path;
            foreach (var file in manifest.Files)
            {
                var full = Path.IsPathRooted(file.Path) ? file.Path : Path.Combine(path, file.Path);
                file.Present = File.Exists(full);
            }
            manifest.Complete = manifest.LayoutCount > 0 && manifest.Files.Count > 0 && manifest.Files.All(file => file.Present);
            return manifest;
        }
        catch
        {
            return new OfflineCacheManifest { Folder = path, Complete = false };
        }
    }

    public static string ResolveFolder(string? folder)
    {
        var clean = (folder ?? "").Trim();
        if (clean.Length == 0) clean = AppPaths.Combine(CacheFolderName);
        return clean;
    }
}
