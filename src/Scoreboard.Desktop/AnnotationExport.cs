using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>The outcome of a burn-in or still export.</summary>
public sealed record AnnotationExportResult(bool Success, string OutputPath, string AnnotationPath, string Message);

/// <summary>
/// Renders frame-anchored telestration into a video range with ffmpeg. The overlay is drawn as
/// vector marks per frame on the UI thread and piped as raw BGRA frames, so the burn-in matches
/// the preview and no intermediate PNG sequence is left behind. The annotation document is saved
/// beside the exported clip so the drawing can still be edited later.
/// </summary>
public static class AnnotationExport
{
    /// <summary>Writes one transparent vector overlay frame to a PNG file. Useful for remote views and tests.</summary>
    public static bool RenderOverlayPng(AnnotationDocument? document, int frame, int cameraIndex,
        int width, int height, string path)
    {
        try
        {
            var folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
            var bitmap = AnnotationRenderer.RenderBitmap(document, frame, cameraIndex, width, height,
                PenShadowSettings.Enabled && PenShadowSettings.Size > 0);
            using var stream = File.Create(path);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            encoder.Save(stream);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Burns the marks for one frame into a still picture and saves the annotation data beside it.</summary>
    public static AnnotationExportResult ExportStill(BitmapSource source, string outputPath,
        AnnotationDocument? document, int frame, int cameraIndex = -1, bool includeShadow = true)
    {
        try
        {
            if (source is null) return Fail("No picture to export.");
            if (string.IsNullOrWhiteSpace(outputPath)) return Fail("Choose an output file for the still.");
            var folder = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
            var composite = AnnotationRenderer.Composite(source, document, frame, cameraIndex,
                includeShadow && PenShadowSettings.Enabled && PenShadowSettings.Size > 0);
            using (var stream = File.Create(outputPath))
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(composite));
                encoder.Save(stream);
            }
            var annotationPath = "";
            if (document is not null)
            {
                var copy = document.Copy();
                copy.ClipPath = outputPath;
                annotationPath = AnnotationStore.PathForClip(outputPath);
                AnnotationStore.Save(copy, annotationPath);
            }
            return new AnnotationExportResult(true, outputPath, annotationPath, $"Still exported with drawing · {outputPath}");
        }
        catch (Exception ex)
        {
            return Fail("Still export failed: " + ex.Message);
        }
    }

    /// <summary>
    /// Exports a range of an existing clip with the frame-anchored marks burned in. The frame
    /// numbering passed to <paramref name="startFrame"/> must be the review frame that matches
    /// <paramref name="startSeconds"/> in the source.
    /// </summary>
    public static AnnotationExportResult ExportClip(string sourcePath, string outputPath,
        AnnotationDocument? document, int startFrame, double startSeconds, double durationSeconds,
        double frameRate = 60, int cameraIndex = -1, string? ffmpegPath = null,
        int width = 0, int height = 0, Action<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            return Fail("The source clip was not found. Mark and save a replay first, or choose an existing clip.");
        if (string.IsNullOrWhiteSpace(outputPath))
            return Fail("Choose an output file for the annotated clip.");
        if (!double.IsFinite(frameRate) || frameRate <= 0) frameRate = 60;
        if (!double.IsFinite(startSeconds) || startSeconds < 0) startSeconds = 0;
        if (!double.IsFinite(durationSeconds) || durationSeconds <= 0)
            return Fail("The export range is empty. Mark an IN and OUT point first.");
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            return Fail("Burn-in export draws WPF marks, so start it from the operator window.");
        var ffmpeg = StreamPushService.FindFfmpeg(ffmpegPath);
        if (ffmpeg is null)
            return Fail("Burn-in export needs ffmpeg. Open Stream Studio once to install it, or set the ffmpeg path in Preferences, then try again.");

        Process? process = null;
        try
        {
            var folder = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
            if (width <= 0 || height <= 0)
            {
                var probed = ProbeVideoSize(ffmpeg, sourcePath);
                width = probed.Width;
                height = probed.Height;
            }
            width = Math.Max(2, width & ~1);
            height = Math.Max(2, height & ~1);
            var frames = Math.Max(1, (int)Math.Ceiling(durationSeconds * frameRate));
            var args = $"-y -hide_banner -loglevel error -ss {Seconds(startSeconds)} -t {Seconds(durationSeconds)} " +
                       $"-i \"{sourcePath}\" -f rawvideo -pixel_format bgra -video_size {width}x{height} " +
                       $"-framerate {Seconds(frameRate)} -i pipe:0 " +
                       $"-filter_complex \"[0:v][1:v]overlay=0:0:shortest=1,format=yuv420p\" " +
                       $"-c:v libx264 -preset veryfast -crf 18 -movflags +faststart \"{outputPath}\"";
            var start = new ProcessStartInfo
            {
                FileName = ffmpeg,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                RedirectStandardOutput = false,
                CreateNoWindow = true,
                WorkingDirectory = string.IsNullOrWhiteSpace(folder) ? Environment.CurrentDirectory : folder
            };
            process = new Process { StartInfo = start };
            var errors = new StringBuilder();
            process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) { lock (errors) errors.AppendLine(e.Data); } };
            if (!process.Start()) return Fail("ffmpeg could not start.");
            process.BeginErrorReadLine();
            var buffer = new byte[width * height * 4];
            var transparent = new byte[width * height * 4];
            var input = process.StandardInput.BaseStream;
            for (var index = 0; index < frames; index++)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    try { if (!process.HasExited) process.Kill(true); } catch { }
                    return Fail("Annotated export cancelled.", outputPath);
                }
                var frame = startFrame + index;
                var hasMarks = document is not null && document.MarksAt(frame, cameraIndex, document.ActiveSetId).Any();
                if (hasMarks)
                {
                    var overlay = AnnotationRenderer.RenderBitmap(document, frame, cameraIndex, width, height,
                        PenShadowSettings.Enabled && PenShadowSettings.Size > 0);
                    CopyAsBgra(overlay, buffer, width, height);
                    input.Write(buffer, 0, buffer.Length);
                }
                else
                {
                    input.Write(transparent, 0, transparent.Length);
                }
                progress?.Invoke((index + 1.0) / frames);
            }
            input.Flush();
            input.Close();
            process.WaitForExit(120000);
            if (!process.HasExited)
            {
                try { process.Kill(true); } catch { }
                return Fail("ffmpeg timed out while writing the annotated clip.", outputPath);
            }
            if (process.ExitCode != 0)
            {
                string detail;
                lock (errors) detail = errors.ToString().Trim();
                if (detail.Length > 320) detail = detail[^320..];
                return Fail("Burn-in export failed" + (detail.Length == 0 ? "." : ": " + detail), outputPath);
            }
            var annotationPath = "";
            if (document is not null)
            {
                var copy = document.Copy();
                copy.ClipPath = outputPath;
                annotationPath = AnnotationStore.PathForClip(outputPath);
                AnnotationStore.Save(copy, annotationPath);
            }
            return new AnnotationExportResult(true, outputPath, annotationPath,
                $"Annotated clip exported · {outputPath}" + (annotationPath.Length > 0 ? $" · drawing saved beside it" : ""));
        }
        catch (Exception ex)
        {
            try { if (process is { HasExited: false }) process.Kill(true); } catch { }
            return Fail("Burn-in export failed: " + ex.Message, outputPath);
        }
        finally
        {
            process?.Dispose();
        }
    }

    static AnnotationExportResult Fail(string message, string outputPath = "") =>
        new(false, outputPath, "", message);

    static string Seconds(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    static (int Width, int Height) ProbeVideoSize(string ffmpeg, string sourcePath)
    {
        try
        {
            var info = new ProcessStartInfo
            {
                FileName = ffmpeg,
                Arguments = $"-hide_banner -i \"{sourcePath}\"",
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            using var probe = Process.Start(info);
            if (probe is null) return (1280, 720);
            var text = probe.StandardError.ReadToEnd();
            probe.WaitForExit(8000);
            try { if (!probe.HasExited) probe.Kill(true); } catch { }
            var match = Regex.Match(text, @"Video:.*?(\d{2,5})x(\d{2,5})", RegexOptions.Singleline);
            if (match.Success
                && int.TryParse(match.Groups[1].Value, out var width)
                && int.TryParse(match.Groups[2].Value, out var height)
                && width >= 2 && height >= 2)
                return (width, height);
        }
        catch { }
        return (1280, 720);
    }

    static void CopyAsBgra(BitmapSource source, byte[] buffer, int width, int height)
    {
        BitmapSource converted = source;
        if (converted.Format != PixelFormats.Bgra32)
        {
            try { converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0); }
            catch { converted = source; }
        }
        try { converted.CopyPixels(buffer, width * 4, 0); }
        catch
        {
            // A last-resort copy still paints the overlay rather than failing the export.
            source.CopyPixels(buffer, width * 4, 0);
        }
    }
}
