using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>One presenter in presenter mode: a name and the color their marks use.</summary>
public sealed class AnnotationPresenter
{
    public string Name { get; set; } = "";
    public string Color { get; set; } = "#FFFFD400";

    public AnnotationPresenter Copy() => new() { Name = Name, Color = Color };
}

/// <summary>The clip being reviewed, so the remote page can play it with its drawing over the picture.</summary>
public sealed class AnnotationRemoteClip
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public int StartFrame { get; set; }
    public int EndFrame { get; set; }
    public double FrameRate { get; set; } = 60;
    public double DurationSeconds { get; set; }
}

/// <summary>An immutable snapshot of what the review desk is showing, published for the remote page.</summary>
public sealed class AnnotationRemoteSnapshot
{
    public bool Active { get; set; }
    public long Version { get; set; }
    public int Frame { get; set; }
    public int CameraIndex { get; set; } = -1;
    public string CameraLabel { get; set; } = "";
    public string SetId { get; set; } = "";
    public string SetName { get; set; } = "";
    public string PresenterName { get; set; } = "";
    public string PresenterColor { get; set; } = "#FFFFD400";
    public List<AnnotationPresenter> Presenters { get; set; } = [];
    public List<AnnotationMark> Marks { get; set; } = [];
    public List<AnnotationSet> ClipSets { get; set; } = [];
    public AnnotationRemoteClip? Clip { get; set; }
    public bool HasFrame { get; set; }
    public bool HasClipVideo { get; set; }
}

/// <summary>
/// Shared, thread-safe bridge between the review desk and the remote HTTP page. The desk publishes a
/// document, the current frame and optional JPEG; the phone reads it without touching desktop state.
/// Nothing here is required: if no desk publishes, the remote behaves as it did before.
/// </summary>
public static class AnnotationRemote
{
    static readonly object Gate = new();
    static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };
    static AnnotationRemoteSnapshot? _current;
    static byte[]? _frameJpeg;
    static long _version;

    public static bool HasCurrent { get { lock (Gate) return _current is { Active: true }; } }
    public static long CurrentVersion { get { lock (Gate) return _version; } }

    /// <summary>Publishes an already-built snapshot. Frame bytes are optional and copied.</summary>
    public static void Publish(AnnotationRemoteSnapshot? snapshot, byte[]? frameJpeg = null)
    {
        lock (Gate)
        {
            if (snapshot is null || !snapshot.Active)
            {
                _current = null;
                _frameJpeg = null;
                _version++;
                return;
            }
            var copy = new AnnotationRemoteSnapshot
            {
                Active = true, Version = ++_version, Frame = Math.Max(0, snapshot.Frame),
                CameraIndex = snapshot.CameraIndex, CameraLabel = (snapshot.CameraLabel ?? "").Trim(),
                SetId = (snapshot.SetId ?? "").Trim(), SetName = (snapshot.SetName ?? "").Trim(),
                PresenterName = (snapshot.PresenterName ?? "").Trim(),
                PresenterColor = string.IsNullOrWhiteSpace(snapshot.PresenterColor) ? "#FFFFD400" : snapshot.PresenterColor.Trim(),
                Presenters = (snapshot.Presenters ?? []).Where(p => p is not null).Select(p => p.Copy()).ToList(),
                Marks = (snapshot.Marks ?? []).Where(mark => mark is not null).Select(mark => mark.Copy()).ToList(),
                ClipSets = (snapshot.ClipSets ?? []).Where(set => set is not null).Select(set => set.Copy()).ToList(),
                Clip = snapshot.Clip is { } clip && !string.IsNullOrWhiteSpace(clip.Path) ? new AnnotationRemoteClip
                {
                    Path = clip.Path.Trim(), Name = (clip.Name ?? "").Trim(), StartFrame = clip.StartFrame,
                    EndFrame = clip.EndFrame, FrameRate = clip.FrameRate > 0 ? clip.FrameRate : 60,
                    DurationSeconds = clip.DurationSeconds
                } : null,
                HasFrame = frameJpeg is { Length: > 0 },
                HasClipVideo = snapshot.Clip is { } video && IsReadableFile(video.Path)
            };
            if (copy.PresenterName.Length == 0 && copy.Presenters.Count > 0) copy.PresenterName = copy.Presenters[0].Name;
            if (copy.Presenters.Count == 0 && copy.PresenterName.Length > 0)
                copy.Presenters.Add(new AnnotationPresenter { Name = copy.PresenterName, Color = copy.PresenterColor });
            _current = copy;
            _frameJpeg = frameJpeg is { Length: > 0 } ? frameJpeg.ToArray() : null;
        }
    }

    /// <summary>Publishes a document, resolving the marks for the current frame and camera.</summary>
    public static void PublishDocument(AnnotationDocument? document, int frame, int cameraIndex = -1,
        string cameraLabel = "", string? setId = null, AnnotationPresenter? presenter = null,
        IEnumerable<AnnotationPresenter>? presenters = null, byte[]? frameJpeg = null,
        AnnotationRemoteClip? clip = null)
    {
        if (document is null)
        {
            Clear();
            return;
        }
        document.Normalize();
        var set = document.SetFor(cameraIndex, setId);
        var marks = document.MarksAt(frame, cameraIndex, set.Id).Select(mark => mark.Copy()).ToList();
        var everyone = (presenters ?? []).Where(p => p is not null).Select(p => p.Copy()).ToList();
        if (presenter is not null && !string.IsNullOrWhiteSpace(presenter.Name)
            && everyone.All(p => !string.Equals(p.Name, presenter.Name, StringComparison.OrdinalIgnoreCase)))
            everyone.Add(presenter.Copy());
        Publish(new AnnotationRemoteSnapshot
        {
            Active = true, Frame = Math.Max(0, frame), CameraIndex = cameraIndex, CameraLabel = cameraLabel,
            SetId = set.Id, SetName = set.Name,
            PresenterName = presenter?.Name ?? everyone.FirstOrDefault()?.Name ?? "",
            PresenterColor = presenter?.Color ?? everyone.FirstOrDefault()?.Color ?? "#FFFFD400",
            Presenters = everyone, Marks = marks,
            ClipSets = document.Sets.Select(item => item.Copy()).ToList(), Clip = clip
        }, frameJpeg);
    }

    public static void Clear()
    {
        lock (Gate)
        {
            _current = null;
            _frameJpeg = null;
            _version++;
        }
    }

    public static AnnotationRemoteSnapshot? Current
    {
        get
        {
            lock (Gate)
            {
                if (_current is null) return null;
                // Callers get a copy so a later publish cannot change the list they are serializing.
                return new AnnotationRemoteSnapshot
                {
                    Active = _current.Active, Version = _current.Version, Frame = _current.Frame,
                    CameraIndex = _current.CameraIndex, CameraLabel = _current.CameraLabel,
                    SetId = _current.SetId, SetName = _current.SetName,
                    PresenterName = _current.PresenterName, PresenterColor = _current.PresenterColor,
                    Presenters = _current.Presenters.Select(p => p.Copy()).ToList(),
                    Marks = _current.Marks.Select(mark => mark.Copy()).ToList(),
                    ClipSets = _current.ClipSets.Select(set => set.Copy()).ToList(),
                    Clip = _current.Clip is { } clip ? new AnnotationRemoteClip
                    {
                        Path = clip.Path, Name = clip.Name, StartFrame = clip.StartFrame,
                        EndFrame = clip.EndFrame, FrameRate = clip.FrameRate, DurationSeconds = clip.DurationSeconds
                    } : null,
                    HasFrame = _current.HasFrame, HasClipVideo = _current.HasClipVideo
                };
            }
        }
    }

    /// <summary>An optional JPEG/PNG published by the desk for the remote annotated frame.</summary>
    public static byte[]? FrameJpeg
    {
        get { lock (Gate) return _frameJpeg is { Length: > 0 } bytes ? bytes.ToArray() : null; }
    }

    /// <summary>The clip file the remote video endpoint may serve, or null when none is published.</summary>
    public static string? ClipFile
    {
        get { lock (Gate) return _current?.Clip is { } clip && !string.IsNullOrWhiteSpace(clip.Path) && IsReadableFile(clip.Path) ? clip.Path : null; }
    }

    public static string BuildCurrentJson(int? requestedFrame = null)
    {
        AnnotationRemoteSnapshot? snapshot;
        long version;
        lock (Gate)
        {
            version = _version;
            if (_current is null)
                return JsonSerializer.Serialize(new { active = false, version }, JsonOptions);
            snapshot = Current;
        }
        var frame = Math.Max(0, requestedFrame ?? snapshot!.Frame);
        var doc = new AnnotationDocument
        {
            SchemaVersion = AnnotationDocument.CurrentSchemaVersion,
            ActiveSetId = snapshot!.SetId,
            Sets = snapshot.ClipSets.Select(set => set.Copy()).ToList(),
            ClipPath = snapshot.Clip?.Path ?? ""
        };
        doc.Normalize();
        var set = doc.SetFor(snapshot.CameraIndex, snapshot.SetId);
        var marks = requestedFrame is null ? snapshot.Marks : doc.MarksAt(frame, snapshot.CameraIndex, set.Id).ToList();
        var payload = new
        {
            active = true,
            version,
            frame,
            cameraIndex = snapshot.CameraIndex,
            cameraLabel = snapshot.CameraLabel,
            setId = set.Id,
            setName = set.Name,
            presenterName = snapshot.PresenterName,
            presenterColor = snapshot.PresenterColor,
            presenters = snapshot.Presenters.Select(p => new { name = p.Name, color = p.Color }),
            marks = marks.Select(MarkPayload),
            clip = snapshot.Clip is { } clip ? new
            {
                name = string.IsNullOrWhiteSpace(clip.Name) ? Path.GetFileName(clip.Path) : clip.Name,
                path = clip.Path,
                startFrame = clip.StartFrame,
                endFrame = clip.EndFrame,
                frameRate = clip.FrameRate,
                durationSeconds = clip.DurationSeconds,
                hasVideo = snapshot.HasClipVideo
            } : null,
            hasFrame = snapshot.HasFrame
        };
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    public static string BuildClipJson()
    {
        AnnotationRemoteSnapshot? snapshot;
        long version;
        lock (Gate)
        {
            version = _version;
            snapshot = Current;
        }
        if (snapshot is null || snapshot.Clip is null)
            return JsonSerializer.Serialize(new { active = false, version, clip = (object?)null }, JsonOptions);
        var document = new AnnotationDocument
        {
            SchemaVersion = AnnotationDocument.CurrentSchemaVersion,
            ActiveSetId = snapshot.SetId,
            Sets = snapshot.ClipSets.Select(set => set.Copy()).ToList(),
            ClipPath = snapshot.Clip.Path
        };
        document.Normalize();
        var payload = new
        {
            active = true,
            version,
            clip = new
            {
                name = string.IsNullOrWhiteSpace(snapshot.Clip.Name) ? Path.GetFileName(snapshot.Clip.Path) : snapshot.Clip.Name,
                path = snapshot.Clip.Path,
                startFrame = snapshot.Clip.StartFrame,
                endFrame = snapshot.Clip.EndFrame,
                frameRate = snapshot.Clip.FrameRate,
                durationSeconds = snapshot.Clip.DurationSeconds,
                hasVideo = snapshot.HasClipVideo
            },
            activeSetId = document.ActiveSetId,
            sets = document.Sets.Select(set => new
            {
                id = set.Id,
                name = set.Name,
                cameraIndex = set.CameraIndex,
                sharedAcrossAngles = set.SharedAcrossAngles,
                presenter = set.Presenter,
                marks = set.Marks.Select(MarkPayload)
            })
        };
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    public static string BuildSummaryJson()
    {
        lock (Gate)
        {
            if (_current is null)
                return JsonSerializer.Serialize(new { active = false, version = _version }, JsonOptions);
            var snapshot = Current!;
            return JsonSerializer.Serialize(new
            {
                active = true,
                version = _version,
                frame = snapshot.Frame,
                cameraIndex = snapshot.CameraIndex,
                cameraLabel = snapshot.CameraLabel,
                setName = snapshot.SetName,
                presenter = snapshot.PresenterName,
                presenterColor = snapshot.PresenterColor,
                presenters = snapshot.Presenters.Select(p => new { name = p.Name, color = p.Color }),
                markCount = snapshot.Marks.Count,
                clipName = snapshot.Clip is { } clip ? (string.IsNullOrWhiteSpace(clip.Name) ? Path.GetFileName(clip.Path) : clip.Name) : null
            }, JsonOptions);
        }
    }

    public static JsonElement SummaryElement()
    {
        try
        {
            using var parsed = JsonDocument.Parse(BuildSummaryJson());
            return parsed.RootElement.Clone();
        }
        catch
        {
            using var parsed = JsonDocument.Parse("{\"active\":false}");
            return parsed.RootElement.Clone();
        }
    }

    static object MarkPayload(AnnotationMark mark) => new
    {
        id = mark.Id,
        tool = mark.Tool.ToString(),
        frame = mark.Frame,
        cameraIndex = mark.CameraIndex,
        color = mark.Color,
        width = mark.Width,
        points = mark.Points.Select(point => new { x = point.X, y = point.Y }),
        text = mark.Text,
        arrowStart = mark.ArrowStart,
        arrowEnd = mark.ArrowEnd,
        number = mark.Number,
        presenter = mark.Presenter
    };

    static bool IsReadableFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try { return File.Exists(path); } catch { return false; }
    }
}
