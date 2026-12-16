using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scoreboard.Core;

/// <summary>The drawing tools a telestration mark can use.</summary>
public enum AnnotationTool
{
    Pen,
    Highlighter,
    Line,
    Arrow,
    Rectangle,
    Ellipse,
    Diamond,
    Wedge,
    Spot,
    Spotlight,
    Magnifier,
    Label,
    Arc,
    DoubleArrow,
    Number,
    Hash,
    LineOfScrimmage,
    LineToGain
}

/// <summary>One point in picture coordinates: 0,0 is the top-left of the picture and 1,1 the bottom-right.</summary>
public sealed record AnnotationPoint(double X, double Y)
{
    public AnnotationPoint Clamp() => new(Math.Clamp(double.IsFinite(X) ? X : 0, 0, 1), Math.Clamp(double.IsFinite(Y) ? Y : 0, 0, 1));
}

/// <summary>One vector mark anchored to a frame. The points are normalised so a resize or a 4K export keeps the drawing on the picture.</summary>
public sealed class AnnotationMark
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public AnnotationTool Tool { get; set; } = AnnotationTool.Pen;
    /// <summary>The review frame this mark belongs to.</summary>
    public int Frame { get; set; }
    /// <summary>The angle the mark was made on, or -1 for any angle.</summary>
    public int CameraIndex { get; set; } = -1;
    public string Color { get; set; } = "#FFFFD400";
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; set; }
    public double Width { get; set; } = 3;
    public List<AnnotationPoint> Points { get; set; } = [];
    public string Text { get; set; } = "";
    public bool ArrowStart { get; set; }
    public bool ArrowEnd { get; set; }
    public int Number { get; set; }
    public string Presenter { get; set; } = "";

    static bool IsLegacyColorKey(string? name) =>
        name is { Length: 6 }
        && name.StartsWith("colo", StringComparison.OrdinalIgnoreCase)
        && name.EndsWith("ur", StringComparison.OrdinalIgnoreCase);

    public void Normalize()
    {
        Id = string.IsNullOrWhiteSpace(Id) ? Guid.NewGuid().ToString("N") : Id.Trim();
        // Older files stored the mark color under the British-spelled key; accept it once and drop it.
        if (AdditionalProperties is not null)
        {
            foreach (var pair in AdditionalProperties.ToArray())
            {
                if (IsLegacyColorKey(pair.Key))
                {
                    if (pair.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(pair.Value.GetString()))
                        Color = pair.Value.GetString()!;
                    AdditionalProperties.Remove(pair.Key);
                }
            }
            if (AdditionalProperties.Count == 0) AdditionalProperties = null;
        }
        if (string.IsNullOrWhiteSpace(Color)) Color = "#FFFFD400";
        Width = Math.Clamp(double.IsFinite(Width) ? Width : 3, 0.5, 48);
        Points = (Points ?? []).Where(point => point is not null).Select(point => point.Clamp()).ToList();
        Text = (Text ?? "").Trim();
        Presenter = (Presenter ?? "").Trim();
        if (Number < 0) Number = 0;
        if (CameraIndex < -1) CameraIndex = -1;
    }

    public AnnotationMark Copy() => new()
    {
        Id = Id, Tool = Tool, Frame = Frame, CameraIndex = CameraIndex, Color = Color,
        Width = Width, Points = Points.Select(point => point with { }).ToList(), Text = Text,
        ArrowStart = ArrowStart, ArrowEnd = ArrowEnd, Number = Number, Presenter = Presenter
    };
}

/// <summary>A named group of marks. A set can belong to one angle or be shared across angles.</summary>
public sealed class AnnotationSet
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Set 1";
    public int CameraIndex { get; set; } = -1;
    public bool SharedAcrossAngles { get; set; } = true;
    public string Presenter { get; set; } = "";
    public List<AnnotationMark> Marks { get; set; } = [];

    public void Normalize()
    {
        Id = string.IsNullOrWhiteSpace(Id) ? Guid.NewGuid().ToString("N") : Id.Trim();
        Name = string.IsNullOrWhiteSpace(Name) ? "Set 1" : Name.Trim();
        if (Name.Length > 80) Name = Name[..80];
        if (CameraIndex < -1) CameraIndex = -1;
        if (SharedAcrossAngles) CameraIndex = -1;
        Presenter = (Presenter ?? "").Trim();
        Marks ??= [];
        foreach (var mark in Marks.Where(mark => mark is not null)) mark.Normalize();
        Marks = Marks.Where(mark => mark is not null).ToList();
    }

    public AnnotationSet Copy() => new()
    {
        Id = Id, Name = Name, CameraIndex = CameraIndex, SharedAcrossAngles = SharedAcrossAngles,
        Presenter = Presenter, Marks = Marks.Select(mark => mark.Copy()).ToList()
    };
}

/// <summary>A calibrated field line (line of scrimmage or line to gain) for one camera.</summary>
public sealed class AnnotationFieldLine
{
    public string Kind { get; set; } = "LineOfScrimmage";
    public AnnotationPoint Start { get; set; } = new(0, 0.5);
    public AnnotationPoint End { get; set; } = new(1, 0.5);

    public AnnotationFieldLine Copy() => new() { Kind = Kind, Start = Start with { }, End = End with { } };
}

/// <summary>The saved drawing document for one clip or review. Schema 2 is frame-anchored and vector; schema 1 is the old live-only shape.</summary>
public sealed class AnnotationDocument
{
    public const int CurrentSchemaVersion = 2;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string ClipPath { get; set; } = "";
    public List<AnnotationSet> Sets { get; set; } = [];
    public string ActiveSetId { get; set; } = "";
    public Dictionary<int, List<AnnotationFieldLine>> FieldMarks { get; set; } = [];

    [JsonIgnore] public AnnotationSet? ActiveSet =>
        Sets.FirstOrDefault(set => string.Equals(set.Id, ActiveSetId, StringComparison.OrdinalIgnoreCase)) ?? Sets.FirstOrDefault();

    public static AnnotationDocument Create(string clipPath = "")
    {
        var document = new AnnotationDocument { ClipPath = clipPath ?? "" };
        document.Normalize();
        return document;
    }

    public void Normalize()
    {
        if (SchemaVersion < 1) SchemaVersion = 1;
        if (SchemaVersion < CurrentSchemaVersion) SchemaVersion = CurrentSchemaVersion;
        ClipPath = (ClipPath ?? "").Trim();
        Sets ??= [];
        foreach (var set in Sets.Where(set => set is not null)) set.Normalize();
        Sets = Sets.Where(set => set is not null)
            .GroupBy(set => set.Id, StringComparer.OrdinalIgnoreCase).Select(group => group.First()).ToList();
        if (Sets.Count == 0) Sets.Add(new AnnotationSet { Name = "Set 1", SharedAcrossAngles = true });
        if (string.IsNullOrWhiteSpace(ActiveSetId) || Sets.All(set => !string.Equals(set.Id, ActiveSetId, StringComparison.OrdinalIgnoreCase)))
            ActiveSetId = Sets[0].Id;
        FieldMarks ??= [];
        foreach (var pair in FieldMarks.ToArray())
        {
            var lines = (pair.Value ?? []).Where(line => line is not null).Select(line =>
            {
                var clean = new AnnotationFieldLine
                {
                    Kind = string.IsNullOrWhiteSpace(line.Kind) ? "LineOfScrimmage" : line.Kind.Trim(),
                    Start = (line.Start ?? new AnnotationPoint(0, 0.5)).Clamp(),
                    End = (line.End ?? new AnnotationPoint(1, 0.5)).Clamp()
                };
                return clean;
            }).ToList();
            if (lines.Count == 0) FieldMarks.Remove(pair.Key);
            else FieldMarks[pair.Key] = lines;
        }
    }

    /// <summary>The set for this review, preferring a set for the camera and otherwise the shared set.</summary>
    public AnnotationSet SetFor(int cameraIndex, string? setId = null)
    {
        Normalize();
        if (!string.IsNullOrWhiteSpace(setId))
        {
            var exact = Sets.FirstOrDefault(set => string.Equals(set.Id, setId, StringComparison.OrdinalIgnoreCase));
            if (exact is not null) return exact;
        }
        if (cameraIndex >= 0)
        {
            var cameraSet = Sets.FirstOrDefault(set => !set.SharedAcrossAngles && set.CameraIndex == cameraIndex);
            if (cameraSet is not null) return cameraSet;
        }
        var active = ActiveSet;
        // A per-camera active set belongs to that angle only. Another angle falls back to a shared
        // set instead of borrowing the previous camera's drawing.
        if (active is not null && (active.SharedAcrossAngles || cameraIndex < 0 || active.CameraIndex == cameraIndex))
            return active;
        var shared = Sets.FirstOrDefault(set => set.SharedAcrossAngles);
        return shared ?? active ?? Sets[0];
    }

    public AnnotationSet AddSet(string? name = null, int cameraIndex = -1, bool sharedAcrossAngles = false)
    {
        Normalize();
        var next = new AnnotationSet
        {
            Name = string.IsNullOrWhiteSpace(name) ? $"Set {Sets.Count + 1}" : name,
            CameraIndex = sharedAcrossAngles ? -1 : cameraIndex,
            SharedAcrossAngles = sharedAcrossAngles
        };
        next.Normalize();
        Sets.Add(next);
        ActiveSetId = next.Id;
        return next;
    }

    public AnnotationSet? DuplicateSet(string? setId, string? newName = null)
    {
        Normalize();
        var source = Sets.FirstOrDefault(set => string.Equals(set.Id, setId, StringComparison.OrdinalIgnoreCase));
        if (source is null) return null;
        var copy = source.Copy();
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Name = string.IsNullOrWhiteSpace(newName) ? source.Name + " copy" : newName;
        foreach (var mark in copy.Marks) mark.Id = Guid.NewGuid().ToString("N");
        copy.Normalize();
        var index = Sets.IndexOf(source);
        Sets.Insert(index + 1, copy);
        ActiveSetId = copy.Id;
        return copy;
    }

    public bool DeleteSet(string? setId)
    {
        Normalize();
        var set = Sets.FirstOrDefault(item => string.Equals(item.Id, setId, StringComparison.OrdinalIgnoreCase));
        if (set is null || Sets.Count <= 1) return false;
        Sets.Remove(set);
        if (string.Equals(ActiveSetId, set.Id, StringComparison.OrdinalIgnoreCase)) ActiveSetId = Sets[0].Id;
        return true;
    }

    public bool MoveSet(string? setId, int delta)
    {
        Normalize();
        var index = Sets.FindIndex(set => string.Equals(set.Id, setId, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return false;
        var next = Math.Clamp(index + delta, 0, Sets.Count - 1);
        if (next == index) return false;
        var set = Sets[index];
        Sets.RemoveAt(index);
        Sets.Insert(next, set);
        return true;
    }

    public bool SelectSet(string? setId)
    {
        Normalize();
        var set = Sets.FirstOrDefault(item => string.Equals(item.Id, setId, StringComparison.OrdinalIgnoreCase));
        if (set is null) return false;
        ActiveSetId = set.Id;
        return true;
    }

    public AnnotationMark AddMark(AnnotationMark mark, string? setId = null, int cameraIndex = -1)
    {
        Normalize();
        var set = SetFor(cameraIndex, setId);
        mark ??= new AnnotationMark();
        mark.Normalize();
        if (set.SharedAcrossAngles) mark.CameraIndex = -1;
        else if (mark.CameraIndex < 0 && cameraIndex >= 0) mark.CameraIndex = cameraIndex;
        if (mark.Tool is AnnotationTool.Number or AnnotationTool.Hash)
        {
            var same = set.Marks.Count(item => item.Frame == mark.Frame && item.Tool == mark.Tool);
            if (mark.Number <= 0) mark.Number = same + 1;
        }
        set.Marks.Add(mark);
        return mark;
    }

    public bool RemoveMark(string? markId, string? setId = null, int cameraIndex = -1)
    {
        Normalize();
        var set = SetFor(cameraIndex, setId);
        var index = set.Marks.FindIndex(mark => string.Equals(mark.Id, markId, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return false;
        set.Marks.RemoveAt(index);
        return true;
    }

    /// <summary>Marks that are shown for one frame. A shared set shows on every angle; a per-angle set shows only on its angle.</summary>
    public IEnumerable<AnnotationMark> MarksAt(int frame, int cameraIndex = -1, string? setId = null)
    {
        Normalize();
        var set = SetFor(cameraIndex, setId);
        if (!set.SharedAcrossAngles && cameraIndex >= 0 && set.CameraIndex != cameraIndex) yield break;
        foreach (var mark in set.Marks)
        {
            if (mark.Frame != frame) continue;
            if (!set.SharedAcrossAngles && cameraIndex >= 0 && mark.CameraIndex >= 0 && mark.CameraIndex != cameraIndex) continue;
            yield return mark;
        }
    }

    public List<AnnotationFieldLine> FieldLinesFor(int cameraIndex)
    {
        Normalize();
        if (FieldMarks.TryGetValue(cameraIndex, out var lines)) return lines;
        return [];
    }

    public void SetFieldLine(int cameraIndex, AnnotationFieldLine line)
    {
        Normalize();
        if (!FieldMarks.TryGetValue(cameraIndex, out var lines)) FieldMarks[cameraIndex] = lines = [];
        lines.RemoveAll(item => string.Equals(item.Kind, line.Kind, StringComparison.OrdinalIgnoreCase));
        lines.Add(new AnnotationFieldLine { Kind = line.Kind, Start = line.Start.Clamp(), End = line.End.Clamp() });
    }

    public AnnotationDocument Copy()
    {
        Normalize();
        return new AnnotationDocument
        {
            SchemaVersion = SchemaVersion, ClipPath = ClipPath, ActiveSetId = ActiveSetId,
            Sets = Sets.Select(set => set.Copy()).ToList(),
            FieldMarks = FieldMarks.ToDictionary(pair => pair.Key, pair => pair.Value.Select(line => line.Copy()).ToList())
        };
    }
}

/// <summary>Loads and saves an annotation document beside its clip with atomic writes, a backup and schema migration.</summary>
public static class AnnotationStore
{
    public const string Extension = ".annotations.json";
    static readonly object Gate = new();
    static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string PathForClip(string clipPath)
    {
        var clean = (clipPath ?? "").Trim();
        if (clean.Length == 0) return AppPaths.Combine("annotations.json");
        return clean + Extension;
    }

    public static AnnotationDocument? Load(string path)
    {
        lock (Gate)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            if (!File.Exists(path))
            {
                var backup = path + ".bak";
                if (!File.Exists(backup)) return null;
                return Parse(File.ReadAllText(backup));
            }
            try { return Parse(File.ReadAllText(path)); }
            catch
            {
                var backup = path + ".bak";
                if (!File.Exists(backup)) return null;
                try { return Parse(File.ReadAllText(backup)); } catch { return null; }
            }
        }
    }

    public static bool Save(AnnotationDocument document, string path)
    {
        if (document is null || string.IsNullOrWhiteSpace(path)) return false;
        lock (Gate)
        {
            try
            {
                document.Normalize();
                var folder = Path.GetDirectoryName(path);
                if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
                var temp = path + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(document, JsonOptions));
                if (File.Exists(path))
                {
                    try { File.Copy(path, path + ".bak", true); } catch { }
                }
                File.Move(temp, path, true);
                return true;
            }
            catch { return false; }
        }
    }

    static AnnotationDocument Parse(string json)
    {
        using var parsed = JsonDocument.Parse(json);
        var root = parsed.RootElement;
        // Schema 1 live-only file: a single {"strokes":[...],"zones":[...]} shape with no sets.
        if (root.ValueKind == JsonValueKind.Object
            && !root.TryGetProperty("Sets", out _)
            && !root.TryGetProperty("sets", out _)
            && (root.TryGetProperty("strokes", out _) || root.TryGetProperty("zones", out _)))
            return MigrateLegacy(json);
        var document = JsonSerializer.Deserialize<AnnotationDocument>(json, JsonOptions) ?? new AnnotationDocument();
        if (document.SchemaVersion < AnnotationDocument.CurrentSchemaVersion)
        {
            document.SchemaVersion = AnnotationDocument.CurrentSchemaVersion;
            document.Normalize();
        }
        else document.Normalize();
        return document;
    }

    /// <summary>Migrates a b1.3 live-only drawing into one shared set at frame 0.</summary>
    public static AnnotationDocument MigrateLegacy(string? json)
    {
        var document = new AnnotationDocument();
        if (string.IsNullOrWhiteSpace(json)) return document;
        try
        {
            using var parsed = JsonDocument.Parse(json);
            var root = parsed.RootElement;
            var set = new AnnotationSet { Name = "Live drawing", SharedAcrossAngles = true, CameraIndex = -1 };
            document.Sets.Add(set);
            document.ActiveSetId = set.Id;
            if (root.TryGetProperty("strokes", out var strokes) && strokes.ValueKind == JsonValueKind.Array)
            {
                foreach (var stroke in strokes.EnumerateArray())
                {
                    var mark = new AnnotationMark { Tool = AnnotationTool.Pen, Frame = 0 };
                    if (TryGetColor(stroke, out var strokeColor)) mark.Color = strokeColor ?? mark.Color;
                    if (stroke.TryGetProperty("width", out var width) && width.TryGetDouble(out var w)) mark.Width = w;
                    if (stroke.TryGetProperty("points", out var points) && points.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var point in points.EnumerateArray())
                        {
                            if (point.ValueKind == JsonValueKind.Array && point.GetArrayLength() >= 2
                                && point[0].TryGetDouble(out var x) && point[1].TryGetDouble(out var y))
                                mark.Points.Add(new AnnotationPoint(x, y));
                            else if (point.ValueKind == JsonValueKind.Object
                                && point.TryGetProperty("x", out var px) && point.TryGetProperty("y", out var py)
                                && px.TryGetDouble(out x) && py.TryGetDouble(out y))
                                mark.Points.Add(new AnnotationPoint(x, y));
                        }
                    }
                    if (mark.Points.Count > 0)
                    {
                        mark.Normalize();
                        set.Marks.Add(mark);
                    }
                }
            }
            if (root.TryGetProperty("zones", out var zones) && zones.ValueKind == JsonValueKind.Array)
            {
                foreach (var zone in zones.EnumerateArray())
                {
                    var mark = new AnnotationMark { Tool = AnnotationTool.Wedge, Frame = 0 };
                    if (zone.TryGetProperty("kind", out var kind) && kind.GetString() is { } k
                        && k.Contains("spot", StringComparison.OrdinalIgnoreCase)) mark.Tool = AnnotationTool.Spot;
                    if (TryGetColor(zone, out var zoneColor)) mark.Color = zoneColor ?? mark.Color;
                    if (zone.TryGetProperty("width", out var width) && width.TryGetDouble(out var w)) mark.Width = w;
                    double x1 = 0, y1 = 0, x2 = 0, y2 = 0;
                    if (zone.TryGetProperty("start", out var start)) { x1 = ReadCoord(start, "x"); y1 = ReadCoord(start, "y"); }
                    if (zone.TryGetProperty("end", out var end)) { x2 = ReadCoord(end, "x"); y2 = ReadCoord(end, "y"); }
                    mark.Points.Add(new AnnotationPoint(x1, y1));
                    mark.Points.Add(new AnnotationPoint(x2, y2));
                    mark.Normalize();
                    set.Marks.Add(mark);
                }
            }
        }
        catch { }
        document.Normalize();
        return document;
    }

    static bool IsLegacyColorKey(string? name) =>
        name is { Length: 6 }
        && name.StartsWith("colo", StringComparison.OrdinalIgnoreCase)
        && name.EndsWith("ur", StringComparison.OrdinalIgnoreCase);

    static bool TryGetColor(JsonElement element, out string? value)
    {
        value = null;
        if (element.ValueKind != JsonValueKind.Object) return false;
        foreach (var property in element.EnumerateObject())
        {
            if (property.Name.Equals("color", StringComparison.OrdinalIgnoreCase) || IsLegacyColorKey(property.Name))
            {
                value = property.Value.GetString();
                return value is not null;
            }
        }
        return false;
    }

    static double ReadCoord(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.TryGetDouble(out var result))
            return result;
        // WPF Point serializes as {"X":..,"Y":..}; match that too.
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase) && property.Value.TryGetDouble(out result))
                    return result;
        }
        return 0;
    }
}
