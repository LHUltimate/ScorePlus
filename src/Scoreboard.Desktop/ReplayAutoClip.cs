using System.IO;
using System.Windows.Threading;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// Automatic replay clips for the Replay Switch. When the Auto Clip toggle is on, a replay is
/// clipped from the frame it goes on air to the moment it leaves the programme (CLEAR, RETURN TO
/// LIVE, another replay, the toggle turned off, or the desk closed). The exported clip uses the
/// camera's rolling recording with the same range export as a saved replay, then joins the media
/// library in the Replays folder.
/// </summary>
public sealed class ReplayAutoClipper
{
    sealed class Recording
    {
        public int CameraIndex { get; init; }
        public string CameraLabel { get; init; } = "";
        public DateTimeOffset StartMoment { get; init; }
        public DateTimeOffset LastMoment { get; set; }
        public DateTimeOffset StartedWall { get; init; }
        public int ReplayCue { get; init; }
    }

    readonly MediaSession? _session;
    readonly ReplayBoothController? _booth;
    readonly Dispatcher _dispatcher;
    readonly Action<string>? _report;
    Recording? _recording;
    bool _finishing;

    public ReplayAutoClipper(MediaSession? session, ReplayBoothController? booth, Dispatcher dispatcher,
        Action<string>? report = null)
    {
        _session = session;
        _booth = booth;
        _dispatcher = dispatcher;
        _report = report;
    }

    /// <summary>The desk's Auto Clip toggle. Turning it off while a clip is recording lets that clip
    /// finish normally; the Replay Switch calls Finish explicitly when the toggle changes.</summary>
    public bool Enabled { get; set; }

    public bool IsRecording => _recording is not null;

    public int RecordingCamera => _recording?.CameraIndex ?? -1;

    /// <summary>True when the replay on air is no longer the one this clip started with.</summary>
    public bool CueChanged()
    {
        if (_recording is not { } recording) return false;
        var cue = _session?.OnAirReplayEntry?.ReplayCue ?? 0;
        return recording.ReplayCue != cue;
    }

    /// <summary>The moment the active clip has reached, using the live session playhead when the
    /// on-air replay is available and its last tracked frame otherwise.</summary>
    public DateTimeOffset? CurrentMoment()
    {
        if (_recording is not { } recording) return null;
        return SessionMoment(recording.CameraIndex) ?? recording.LastMoment;
    }

    /// <summary>Starts a clip for a replay that is on air from <paramref name="cameraIndex"/>.</summary>
    public bool Start(int cameraIndex, string cameraLabel)
    {
        if (!Enabled || cameraIndex < 0 || _session is not { ReplayOnAir: true }) return false;
        // A new clip must never silently replace a running one: finish the old range first.
        if (_recording is not null) Finish("taken off air", null, preferSession: false);
        if (SessionMoment(cameraIndex) is not { } start) return false;
        var label = string.IsNullOrWhiteSpace(cameraLabel) ? $"Camera {cameraIndex + 1}" : cameraLabel.Trim();
        _recording = new Recording
        {
            CameraIndex = cameraIndex,
            CameraLabel = label,
            StartMoment = start,
            LastMoment = start,
            StartedWall = DateTimeOffset.Now,
            ReplayCue = _session.OnAirReplayEntry?.ReplayCue ?? 0
        };
        Report($"AUTO CLIP · recording {label} · stop with CLEAR or RETURN TO LIVE");
        return true;
    }

    /// <summary>Updates the active clip's last known frame while its replay stays on air.</summary>
    public void Track()
    {
        if (_recording is not { } recording) return;
        if (SessionMoment(recording.CameraIndex) is { } moment) recording.LastMoment = moment;
    }

    /// <summary>
    /// Ends the active clip and exports it off the UI thread. <paramref name="explicitEnd"/> is used
    /// when the caller captured the end before the session reset (Take replacement); otherwise the
    /// session playhead is preferred while the same replay is still on air, with the last tracked
    /// frame as the fallback after the session cleared.
    /// </summary>
    public bool Finish(string reason, DateTimeOffset? explicitEnd = null, bool preferSession = true)
    {
        if (_recording is not { } recording || _finishing) return false;
        _finishing = true;
        try
        {
            var end = explicitEnd ?? (preferSession ? SessionMoment(recording.CameraIndex) : null) ?? recording.LastMoment;
            _recording = null;
            var segments = CameraFeed.Get(recording.CameraIndex).Snapshot();
            if (segments.Count == 0)
            {
                Report("AUTO CLIP NOT SAVED · no recorded footage for that camera");
                return false;
            }
            var from = recording.StartMoment <= end ? recording.StartMoment : end;
            var to = recording.StartMoment <= end ? end : recording.StartMoment;
            var duration = (to - from).TotalSeconds;
            if (duration < 0.05)
            {
                Report("AUTO CLIP NOT SAVED · the replay was too short to clip");
                return false;
            }
            var folder = AppPaths.Combine("ReplayAutoClips");
            Directory.CreateDirectory(folder);
            var label = SafeName(recording.CameraLabel);
            var stem = $"AutoClip-{label}-{recording.StartedWall:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid().ToString("N")[..6]}";
            var path = Path.Combine(folder, stem + ".avi");
            var live = segments[^1].EndsAt;
            var depth = Math.Min(CameraFeed.ReplayWindowSeconds,
                Math.Max(0, (live - segments[0].StartedAt).TotalSeconds));
            var selection = new ReplaySelection
            {
                CameraIndex = recording.CameraIndex,
                MarkInBack = Math.Max(0, (live - from).TotalSeconds),
                MarkOutBack = Math.Max(0, (live - to).TotalSeconds),
                Rating = 3
            };
            selection.SetTags("REPLAY, AUTO CLIP");
            selection.Normalize(depth);
            var name = Path.GetFileName(path);
            Report($"AUTO CLIP · saving {duration:0.0}s clip…");
            var session = _session;
            var dispatcher = _dispatcher;
            Task.Run(() =>
            {
                var ok = false;
                string? error = null;
                try { ok = CameraFeed.Export(segments, from, to, path, out error); }
                catch (Exception ex) { error = ex.Message; }
                try
                {
                    dispatcher.BeginInvoke(new Action(() =>
                    {
                        try
                        {
                            if (ok)
                            {
                                var entry = session?.ImportReplay(path, selection);
                                if (session is not null && entry is null)
                                    Report($"AUTO CLIP SAVED TO FILE · {name} · not added to the library");
                                else
                                    Report($"AUTO CLIP SAVED · {name} · {duration:0.0}s");
                            }
                            else
                            {
                                try { if (File.Exists(path)) File.Delete(path); } catch { }
                                Report($"AUTO CLIP NOT SAVED · {error ?? "the clip could not be written"}");
                            }
                        }
                        catch (Exception ex)
                        {
                            Report("AUTO CLIP NOT SAVED · " + ex.Message);
                        }
                    }));
                }
                catch { /* the application is shutting down; the exported file still exists */ }
            });
            return true;
        }
        catch (Exception ex)
        {
            Report("AUTO CLIP NOT SAVED · " + ex.Message);
            return false;
        }
        finally { _finishing = false; }
    }

    DateTimeOffset? SessionMoment(int cameraIndex)
    {
        // A newer replay waiting in the preview has its own ReplayBack; never let it move the end
        // of the replay that is still on air.
        if (_session is not { ReplayOnAir: true } || _session.HasReplayPreview) return null;
        if (_booth?.MomentAt(cameraIndex, _session.ReplayBack) is { } moment) return moment;
        try
        {
            var segments = CameraFeed.Get(cameraIndex).Snapshot();
            if (segments.Count > 0)
                return segments[^1].EndsAt.AddSeconds(-Math.Max(0, _session.ReplayBack));
        }
        catch { }
        return null;
    }

    void Report(string message)
    {
        if (_report is null) return;
        try { _report(message); } catch { }
    }

    static string SafeName(string label)
    {
        var cleaned = string.Concat((label ?? "").Trim().Select(character =>
            Path.GetInvalidFileNameChars().Contains(character) || character is ' ' ? '_' : character));
        cleaned = cleaned.Trim('_', '.');
        return cleaned.Length == 0 ? "Camera" : cleaned[..Math.Min(cleaned.Length, 40)];
    }
}
