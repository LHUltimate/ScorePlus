using System.IO;
using OpenCvSharp;
using Size = OpenCvSharp.Size;

namespace Scoreboard.Desktop;

/// <summary>One on-air time span to write into an automatic replay clip.</summary>
public sealed record ReplayExportSpan(DateTimeOffset Start, DateTimeOffset End);

/// <summary>
/// Writes several on-air spans from one camera's rolling recording into a single AVI in the order
/// the operator played them. The frames come from the recorded clips at their own frame rate, so
/// a pause or a scrub never adds material that did not go to air.
/// </summary>
public static class ReplayRangeExport
{
    const double FallbackFramesPerSecond = 15;

    public static bool ExportSpans(IReadOnlyList<CameraSegment> segments, IReadOnlyList<ReplayExportSpan> spans,
        string outputPath, out string? error)
    {
        error = null;
        VideoWriter? writer = null;
        var tempPath = "";
        try
        {
            if (string.IsNullOrWhiteSpace(outputPath)) { error = "No output file was chosen."; return false; }
            if (segments is null || spans is null || spans.Count == 0)
            {
                error = "There was nothing recorded in those on-air spans.";
                return false;
            }
            var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
            tempPath = Path.Combine(directory ?? "",
                $".{Path.GetFileNameWithoutExtension(outputPath)}.{Guid.NewGuid():N}.tmp{Path.GetExtension(outputPath)}");
            var ordered = segments
                .Where(segment => segment is not null && segment.Seconds > 0)
                .OrderBy(segment => segment.StartedAt)
                .ToList();
            // Write spans in the order they went on air; a backward scrub must not be re-sorted.
            foreach (var span in spans.Where(span => span is not null && span.End > span.Start))
            {
                foreach (var segment in ordered)
                {
                    if (segment.EndsAt <= span.Start || segment.StartedAt >= span.End) continue;
                    if (!File.Exists(segment.Path)) continue;
                    using var capture = new VideoCapture(segment.Path);
                    if (!capture.IsOpened()) continue;
                    using var frame = new Mat();
                    var fps = Math.Clamp((int)Math.Round(segment.Fps > 1 ? segment.Fps : FallbackFramesPerSecond), 1, 240);
                    var startOffset = Math.Max(0, (span.Start - segment.StartedAt).TotalSeconds);
                    var endOffset = Math.Min(segment.Seconds, (span.End - segment.StartedAt).TotalSeconds);
                    var firstFrame = (int)Math.Round(startOffset * fps);
                    var lastFrame = (int)Math.Round(endOffset * fps);
                    if (lastFrame <= firstFrame) continue;
                    capture.Set(VideoCaptureProperties.PosFrames, firstFrame);
                    for (var index = firstFrame; index < lastFrame; index++)
                    {
                        if (!capture.Read(frame) || frame.Empty()) break;
                        if (writer is null)
                        {
                            writer = new VideoWriter(tempPath, FourCC.MJPG,
                                segment.Fps > 1 ? segment.Fps : FallbackFramesPerSecond,
                                new Size(Math.Max(2, frame.Width), Math.Max(2, frame.Height)));
                            if (!writer.IsOpened())
                                throw new InvalidOperationException("The clip file could not be written.");
                        }
                        writer.Write(frame);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        finally
        {
            try { writer?.Release(); } catch { }
            try { writer?.Dispose(); } catch { }
        }
        if (error is not null)
        {
            TryDelete(tempPath);
            return false;
        }
        if (writer is null)
        {
            error = "There was nothing recorded in those on-air spans.";
            TryDelete(tempPath);
            return false;
        }
        try
        {
            File.Move(tempPath, outputPath, true);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            TryDelete(tempPath);
            return false;
        }
    }

    static void TryDelete(string path)
    {
        try { if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) File.Delete(path); } catch { }
    }
}
