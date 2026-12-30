using System.IO;
using System.Windows.Threading;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// Automatic replay clips for the Replay Switch. When the Auto Clip toggle is on, a replay is
/// clipped from the frame it goes on air to the moment it leaves the programme (CLEAR, RETURN TO
/// LIVE, another replay, the toggle turned off, or the desk closed). The clip records what went
/// on air: pauses hold the last frame and scrubs start a new on-air span, so material jumped over
/// never joins the export. Spans are snapped to camera frames and written into one AVI, which then
/// joins the media library in the Replays folder.
/// </summary>
public sealed class ReplayAutoClipper
{
    sealed class AiredSpan
    {
        public DateTimeOffset Start { get; init; }
        public DateTimeOffset End { get; set; }
    }

    sealed class Recording
    {
        public int CameraIndex { get; init; }
        public string CameraLabel { get; init; } = "";
        public DateTimeOffset StartMoment { get; init; }
        public DateTimeOffset LastMoment { get; set; }
        public DateTimeOffset StartedWall { get; init; }
        public int ReplayCue { get; init; }
        // The session's ReplayBack when the take went on air. ReplayBack is measured against the
        // replay buffer's fixed live edge, so (StartBack - current back) is the exact recorded
        // time played since Start even while the live camera keeps recording behind it.
        public double StartBack { get; init; }
        public List<AiredSpan> Spans { get; } = [];
        public AiredSpan? OpenSpan { get; set; }
    }

    // A small backward step is timer jitter; a forward step up to half a second is normal playback
    // between ticks. Anything larger is a scrub or a jump and starts a fresh on-air span.
    const double BackJitterSeconds = 0.15;
    const double ForwardJitterSeconds = 0.5;
    const double FallbackFramesPerSecond = 15;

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
        return TrackedMoment(recording) ?? recording.LastMoment;
    }

    /// <summary>
    /// The recorded moment of the frame on air right now, anchored to the take's StartMoment and
    /// the session's fixed-buffer ReplayBack. ReplayBack does not drift when the camera keeps
    /// recording behind a paused or finished replay; converting it through the current live edge
    /// did, which stretched the clip's end past the frame that actually aired. While a newer replay
    /// is staged in the preview, ReplayBack belongs to that preview, so the last tracked frame is
    /// always follows the on-air fill's own playhead (OnAirReplayBack) even while another replay
    /// waits in the preview.
    /// </summary>
    DateTimeOffset? TrackedMoment(Recording recording)
    {
        if (_session is not { ReplayOnAir: true }) return null;
        var back = Math.Max(0, _session.OnAirReplayBack);
        return recording.StartMoment.AddSeconds(recording.StartBack - back);
    }

    /// <summary>Starts a clip for a replay that is on air from <paramref name="cameraIndex"/>.</summary>
    public bool Start(int cameraIndex, string cameraLabel)
    {
        if (!Enabled || cameraIndex < 0 || _session is not { ReplayOnAir: true }) return false;
        // A new clip must never silently replace a running one: finish the old range first.
        if (_recording is not null) Finish("taken off air", null, preferSession: false);
        if (ExactStartMoment(cameraIndex) is not { } start) return false;
        var label = string.IsNullOrWhiteSpace(cameraLabel) ? $"Camera {cameraIndex + 1}" : cameraLabel.Trim();
        var recording = new Recording
        {
            CameraIndex = cameraIndex,
            CameraLabel = label,
            StartMoment = start,
            LastMoment = start,
            StartedWall = DateTimeOffset.Now,
            ReplayCue = _session.OnAirReplayEntry?.ReplayCue ?? 0,
            StartBack = Math.Max(0, _session.ReplayBack)
        };
        // A take holds the frame it lands on. Open the first span at that held frame so playback
        // from that frame continues the same span; if the operator never rolls, Finish still sees a
        // zero-length span and reports the clip too short, as before.
        recording.OpenSpan = new AiredSpan { Start = start, End = start };
        recording.Spans.Add(recording.OpenSpan);
        _recording = recording;
        Report($"AUTO CLIP · recording {label} · stop with CLEAR or RETURN TO LIVE");
        return true;
    }

    /// <summary>Updates the active clip's last known frame while its replay stays on air. Played
    /// frames extend the current on-air span; pauses hold it, and scrubs start a new span.</summary>
    public void Track()
    {
        if (_recording is not { } recording) return;
        if (TrackedMoment(recording) is not { } moment) return;
        recording.LastMoment = moment;
        var playing = _session is { ReplayOnAir: true, HasReplayPreview: false, IsCurrentPlaying: true };
        if (!playing) return;
        ExtendOrSplit(recording, moment);
    }

    static void ExtendOrSplit(Recording recording, DateTimeOffset moment)
    {
        var span = recording.OpenSpan;
        if (span is null)
        {
            span = new AiredSpan { Start = moment, End = moment };
            recording.OpenSpan = span;
            recording.Spans.Add(span);
            return;
        }
        var delta = (moment - span.End).TotalSeconds;
        if (delta < -BackJitterSeconds || delta > ForwardJitterSeconds)
        {
            // A forward or backward jump is a scrub; only frames played after it belong to the
            // new on-air span. The previous span keeps the last frame it actually reached.
            span = new AiredSpan { Start = moment, End = moment };
            recording.OpenSpan = span;
            recording.Spans.Add(span);
            return;
        }
        if (moment > span.End) span.End = moment;
    }

    static void ExtendOpenSpan(Recording recording, DateTimeOffset end)
    {
        if (recording.OpenSpan is not { } span || end <= span.End) return;
        var delta = (end - span.End).TotalSeconds;
        if (delta <= ForwardJitterSeconds) span.End = end;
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
            var closeMoment = explicitEnd ?? (preferSession ? TrackedMoment(recording) : null);
            if (closeMoment is { } endMoment) ExtendOpenSpan(recording, endMoment);
            else ExtendOpenSpan(recording, recording.LastMoment);
            _recording = null;
            var segments = CameraFeed.Get(recording.CameraIndex).Snapshot();
            if (segments.Count == 0)
            {
                Report("AUTO CLIP NOT SAVED · no recorded footage for that camera");
                return false;
            }
            // Keep the order the operator played the spans, even after a backward scrub.
            var rawSpans = recording.Spans
                .Where(span => span.End > span.Start)
                .ToList();
            var rawDuration = rawSpans.Sum(span => (span.End - span.Start).TotalSeconds);
            if (rawSpans.Count == 0 || rawDuration < 0.05)
            {
                Report("AUTO CLIP NOT SAVED · the replay was too short to clip");
                return false;
            }
            var aligned = SnapSpans(segments, rawSpans);
            if (aligned.Count == 0)
            {
                Report("AUTO CLIP NOT SAVED · no recorded footage for that camera");
                return false;
            }
            var duration = aligned.Sum(span => (span.End - span.Start).TotalSeconds);
            if (duration < 0.05 || !double.IsFinite(duration))
            {
                Report("AUTO CLIP NOT SAVED · the replay was too short to clip");
                return false;
            }
            var folder = AppPaths.Combine("ReplayAutoClips");
            Directory.CreateDirectory(folder);
            var label = SafeName(recording.CameraLabel);
            var stem = $"AutoClip-{label}-{recording.StartedWall:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid().ToString("N")[..6]}";
            var path = Path.Combine(folder, stem + ".avi");
            var selection = new ReplaySelection
            {
                CameraIndex = recording.CameraIndex,
                MarkInBack = duration,
                MarkOutBack = 0,
                Rating = 3
            };
            selection.SetTags("REPLAY, AUTO CLIP");
            selection.Normalize(Math.Max(duration, 0));
            var name = Path.GetFileName(path);
            var spanCount = rawSpans.Count;
            var spanNote = spanCount > 1 ? $" · {spanCount} on-air spans" : "";
            Report($"AUTO CLIP · saving {duration:0.0}s clip{spanNote}…");
            var session = _session;
            var dispatcher = _dispatcher;
            Task.Run(() =>
            {
                var ok = false;
                string? error = null;
                try
                {
                    // One continuous span keeps the existing exporter and its audio sidecar; a clip
                    // with pauses or scrubs joins its on-air spans into one video-only file.
                    ok = aligned.Count == 1
                        ? CameraFeed.Export(segments, aligned[0].Start, aligned[0].End, path, out error)
                        : ReplayRangeExport.ExportSpans(segments, aligned, path, out error);
                }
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
                                    Report($"AUTO CLIP SAVED · {name} · {duration:0.0}s{spanNote}");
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

    /// <summary>Snaps every played span to camera frame boundaries inside the recorded clips, so
    /// the export starts and ends on the exact frames the operator saw on air.</summary>
    static List<ReplayExportSpan> SnapSpans(IReadOnlyList<CameraSegment> segments, IReadOnlyList<AiredSpan> spans)
    {
        var aligned = new List<ReplayExportSpan>();
        var ordered = segments
            .Where(segment => segment is not null && segment.Seconds > 0)
            .OrderBy(segment => segment.StartedAt)
            .ToList();
        foreach (var span in spans)
        {
            foreach (var segment in ordered)
            {
                if (segment.EndsAt <= span.Start || segment.StartedAt >= span.End) continue;
                if (!File.Exists(segment.Path)) continue;
                var fps = Math.Clamp((int)Math.Round(segment.Fps > 1 ? segment.Fps : FallbackFramesPerSecond), 1, 240);
                var frameCount = Math.Max(1, (int)Math.Round(segment.Seconds * fps));
                var startOffset = Math.Clamp((span.Start - segment.StartedAt).TotalSeconds, 0, segment.Seconds);
                var endOffset = Math.Clamp((span.End - segment.StartedAt).TotalSeconds, 0, segment.Seconds);
                var firstFrame = (int)Math.Round(startOffset * fps, MidpointRounding.AwayFromZero);
                var lastFrame = (int)Math.Round(endOffset * fps, MidpointRounding.AwayFromZero);
                firstFrame = Math.Clamp(firstFrame, 0, frameCount);
                lastFrame = Math.Clamp(lastFrame, 0, frameCount);
                if (lastFrame <= firstFrame)
                {
                    if (endOffset <= 0 || startOffset >= segment.Seconds) continue;
                    // A short powered span that landed inside one frame still airs that frame.
                    if (firstFrame >= frameCount) { firstFrame = frameCount - 1; lastFrame = frameCount; }
                    else lastFrame = Math.Min(frameCount, firstFrame + 1);
                }
                if (lastFrame <= firstFrame) continue;
                var start = segment.StartedAt.AddSeconds(Math.Min(segment.Seconds, firstFrame / (double)fps));
                var end = segment.StartedAt.AddSeconds(Math.Min(segment.Seconds, lastFrame / (double)fps));
                if (end <= start) continue;
                aligned.Add(new ReplayExportSpan(start, end));
            }
        }
        return aligned;
    }

    DateTimeOffset? ExactStartMoment(int cameraIndex)
    {
        if (_session is not { ReplayOnAir: true } || _session.HasReplayPreview) return null;
        // The replay buffer was just opened from the camera's finished segments; read its newest
        // edge once at the take so the clip starts exactly at the frame that went on air.
        try
        {
            var segments = CameraFeed.Get(cameraIndex).Snapshot();
            if (segments.Count > 0)
                return segments[^1].EndsAt.AddSeconds(-Math.Max(0, _session.ReplayBack));
        }
        catch { }
        return SessionMoment(cameraIndex);
    }

    DateTimeOffset? SessionMoment(int cameraIndex)
    {
        // A newer replay waiting in the preview has its own ReplayBack; never let it move the
        // start/end of the replay that is still on air.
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
