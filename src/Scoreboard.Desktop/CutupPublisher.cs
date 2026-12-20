using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>The result of publishing one cutup.</summary>
public sealed record PublishOutcome(bool Success, string Message, PublishRecord? Record = null);

/// <summary>
/// Publishes a cutup as a review pack (a zip with manifest, report and drawings) or as a video /
/// annotated video through ffmpeg. A missing or trimmed-away clip stops the publish before any
/// output file is written and names the play that caused it.
/// </summary>
public static class CutupPublisher
{
    const int TargetWidth = 1280;
    const int TargetHeight = 720;
    const int TargetFps = 30;
    const double TitleCardSeconds = 2.5;
    const double SectionBreakSeconds = 1.2;

    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static async Task<PublishOutcome> PublishAsync(ReviewLibraryDocument document, Cutup cutup,
        PublishKind kind, string outputPath, string? by = null, Action<string>? status = null)
    {
        if (document is null) return new(false, "Publish failed: the review library is not open.");
        if (cutup is null) return new(false, "Publish failed: choose a cutup first.");
        if (string.IsNullOrWhiteSpace(outputPath))
            return new(false, "Publish failed: choose an output file first.");
        var cutupCopy = cutup.Copy();
        var resolved = document.ResolveCutup(cutupCopy, out var missing);
        if (missing.Count > 0)
            return new(false, $"Publish refused: the cutup uses play{ (missing.Count == 1 ? "" : "s") } that no longer exist{ (missing.Count == 1 ? "s" : "") }: {string.Join(", ", missing)}. Remove the deleted entries and build the cutup again.");
        if (resolved.Count == 0)
            return new(false, "Publish refused: the cutup has no plays. Add at least one play or rebuild from its filter recipe.");
        var plays = resolved.Select(play => play.Copy()).ToList();
        foreach (var play in plays)
        {
            var clip = (play.ClipPath ?? "").Trim();
            if (clip.Length == 0)
                return new(false, $"Publish refused: play {play.Label} ({play.TitleLine}) has no saved clip. Save its replay or set its clip path, then try again.");
            if (!File.Exists(clip))
                return new(false, $"Publish refused: play {play.Label} ({play.TitleLine}) is missing its clip file: {clip}");
        }

        var author = string.IsNullOrWhiteSpace(by) ? Environment.UserName : by.Trim();
        var filterText = cutupCopy.UseRecipe ? cutupCopy.Recipe.Describe() : "Manual cutup";
        try
        {
            status?.Invoke(kind switch
            {
                PublishKind.ReviewPack => "Building review pack…",
                PublishKind.AnnotatedVideo => "Rendering annotated cutup…",
                _ => "Rendering cutup video…"
            });
            string? failure;
            if (kind == PublishKind.ReviewPack)
            {
                failure = await Task.Run(() => BuildReviewPack(document, cutupCopy, plays, outputPath, author, filterText));
            }
            else
            {
                failure = await Task.Run(() => BuildVideo(cutupCopy, plays, outputPath, kind == PublishKind.AnnotatedVideo, status));
            }
            if (!string.IsNullOrWhiteSpace(failure))
            {
                status?.Invoke(failure);
                return new(false, failure);
            }
            var record = new PublishRecord
            {
                CutupId = cutupCopy.Id,
                CutupName = cutupCopy.Name,
                Kind = kind,
                At = DateTimeOffset.Now,
                By = author,
                PlayIds = plays.Select(play => play.Id).ToList(),
                FilterDescription = filterText,
                Outputs = [outputPath]
            };
            // The await above resumes on the caller's UI context when there is one.
            document.RecordPublish(record);
            if (ReviewHub.Current is { } hub && ReferenceEquals(hub.Document, document)) hub.Save();
            // Stage 5: audit the publish and keep the recipe/archived clip list so the cutup can
            // be re-exported later even when the source game is not open.
            ReviewAuditWiring.RecordPublishedCutup(document, cutupCopy, plays, record);
            var message = kind switch
            {
                PublishKind.ReviewPack => $"Review pack published · {plays.Count} play{(plays.Count == 1 ? "" : "s")} · {outputPath}",
                PublishKind.AnnotatedVideo => $"Annotated cutup published · {plays.Count} play{(plays.Count == 1 ? "" : "s")} · {outputPath}",
                _ => $"Cutup video published · {plays.Count} play{(plays.Count == 1 ? "" : "s")} · {outputPath}"
            };
            status?.Invoke(message);
            return new(true, message, record.Copy());
        }
        catch (Exception ex)
        {
            var message = "Publish failed: " + ex.Message;
            status?.Invoke(message);
            return new(false, message);
        }
    }

    /// <summary>Checks whether an archived cutup's recipe and clips are still complete enough to
    /// re-export without the source game. The reason names the first missing clip.</summary>
    public static bool CanReexport(ArchivedCutup? archived, out string reason,
        Func<string, string?>? clipResolver = null)
    {
        reason = "";
        if (archived is null) { reason = "That published cutup has no archive record."; return false; }
        var recipe = CutupArchiveRecipe.Parse(archived.RecipeJson);
        if (recipe is null)
        {
            reason = "This cutup was published before its recipe was archived; publish it once more to keep its recipe.";
            return false;
        }
        var missing = recipe.MissingClips(clipResolver);
        if (missing.Count > 0)
        {
            reason = "Re-export refused: archived clip" + (missing.Count == 1 ? " is" : "s are")
                + " missing for " + string.Join("; ", missing) + ".";
            return false;
        }
        return true;
    }

    /// <summary>Re-exports an archived cutup from its saved recipe and archived clips, without the
    /// source game being open. The usual publish record and audit entry are written too.</summary>
    public static async Task<PublishOutcome> ReexportAsync(ArchivedCutup? archived, PublishKind kind,
        string outputPath, Action<string>? status = null, string? by = null,
        Func<string, string?>? clipResolver = null)
    {
        if (!CanReexport(archived, out var reason, clipResolver))
        {
            status?.Invoke(reason);
            return new(false, reason);
        }
        var recipe = CutupArchiveRecipe.Parse(archived!.RecipeJson)!;
        var document = recipe.ToDocument(clipResolver);
        var cutup = document.Cutups.FirstOrDefault(item =>
            string.Equals(item.Id, recipe.Cutup.Id, StringComparison.OrdinalIgnoreCase));
        if (cutup is null)
        {
            const string missing = "Re-export refused: the archived recipe has no cutup.";
            status?.Invoke(missing);
            return new(false, missing);
        }
        return await PublishAsync(document, cutup, kind, outputPath,
            string.IsNullOrWhiteSpace(by) ? "Archive re-export" : by, status);
    }

    static string? BuildReviewPack(ReviewLibraryDocument document, Cutup cutup, List<PlayRecord> plays,
        string outputPath, string author, string filterText)
    {
        var folder = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
        var tempPath = outputPath + ".tmp";
        try
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
            using (var stream = File.Create(tempPath))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                var manifest = new
                {
                    schemaVersion = 1,
                    gameId = document.GameId,
                    cutup,
                    plays,
                    publish = new
                    {
                        kind = PublishKind.ReviewPack.ToString(),
                        by = author,
                        at = DateTimeOffset.Now,
                        plays = plays.Select(play => play.Id).ToList(),
                        filters = filterText
                    }
                };
                AddText(zip, "manifest.json", JsonSerializer.Serialize(manifest, JsonOptions));
                AddText(zip, "cutup.json", JsonSerializer.Serialize(cutup, JsonOptions));
                var reportDoc = new ReviewLibraryDocument
                {
                    GameId = document.GameId,
                    Plays = plays.Select(play => play.Copy()).ToList(),
                    Cutups = [cutup]
                };
                AddText(zip, "report.html", AnalystReport.Build(reportDoc, null, $"{cutup.Name} · Review pack"));
                var index = 0;
                foreach (var play in plays)
                {
                    index++;
                    var annotationPath = AnnotationStore.PathForClip(play.ClipPath);
                    if (!File.Exists(annotationPath)) continue;
                    try
                    {
                        AddText(zip, $"annotations/{index:000}-{play.Id}.json", File.ReadAllText(annotationPath));
                    }
                    catch { }
                }
                AddText(zip, "README.txt",
                    "ScorePlus review pack\r\n"
                    + $"Cutup: {cutup.Name}\r\n"
                    + $"Published: {DateTimeOffset.Now:yyyy-MM-dd HH:mm} by {author}\r\n"
                    + $"Plays: {plays.Count}\r\n"
                    + $"Filters: {filterText}\r\n\r\n"
                    + "manifest.json holds the cutup and every play record.\r\n"
                    + "report.html is the printable analyst report.\r\n"
                    + "annotations/ holds each play's telestration data aligned to its own frames.\r\n");
            }
            if (File.Exists(outputPath)) File.Delete(outputPath);
            File.Move(tempPath, outputPath, true);
            return null;
        }
        catch (Exception ex)
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            return "Review pack publish failed: " + ex.Message;
        }
    }

    static void AddText(ZipArchive zip, string name, string text)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(text);
    }

    static string? BuildVideo(Cutup cutup, List<PlayRecord> plays, string outputPath, bool annotated,
        Action<string>? status)
    {
        var ffmpeg = StreamPushService.FindFfmpeg(null);
        if (string.IsNullOrWhiteSpace(ffmpeg))
            return "Publishing a cutup video needs ffmpeg. Open Stream Studio once to install it, or set the ffmpeg path in Preferences, then try again.";
        // Build the intermediate segments beside the chosen output, not in the system temp
        // folder: a disk that holds one full copy of the show holds the whole export, and the
        // system drive cannot be filled by a large cutup.
        var outputFolder = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (string.IsNullOrWhiteSpace(outputFolder)) outputFolder = Path.GetTempPath();
        Directory.CreateDirectory(outputFolder);
        var work = Path.Combine(outputFolder, $".scoreplus-cutup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(work);
        try
        {
            var byId = plays.ToDictionary(play => play.Id, StringComparer.OrdinalIgnoreCase);
            var segments = new List<string>();
            var index = 0;
            var total = cutup.Entries.Count;
            foreach (var entry in cutup.Entries)
            {
                index++;
                if (entry.Kind == CutupItemKind.Play)
                {
                    if (!byId.TryGetValue(entry.PlayId, out var play)) continue;
                    status?.Invoke($"Rendering play {index}/{total} · {play.Label}…");
                    var clip = play.ClipPath.Trim();
                    var sourceSeconds = ProbeDuration(ffmpeg, clip);
                    if (sourceSeconds <= 0.01)
                        return $"Publish refused: play {play.Label} ({play.TitleLine}) has an unreadable clip: {clip}";
                    var start = Math.Clamp(entry.TrimStartSeconds, 0, Math.Max(0, sourceSeconds - 0.05));
                    var endTrim = Math.Max(0, entry.TrimEndSeconds);
                    var length = sourceSeconds - start - endTrim;
                    if (length <= 0.05)
                        return $"Publish refused: the trim removes the whole clip for play {play.Label} ({play.TitleLine}).";
                    var segment = Path.Combine(work, $"segment-{segments.Count:000}.mp4");
                    if (annotated)
                    {
                        var document = AnnotationStore.Load(AnnotationStore.PathForClip(clip));
                        if (document is not null && document.Sets.Any(set => set.Marks.Count > 0))
                        {
                            var rate = 60.0;
                            var startFrame = (int)Math.Round(start * rate);
                            var baked = Path.Combine(work, $"baked-{segments.Count:000}.mp4");
                            var result = RunOnSta(() => AnnotationExport.ExportClip(clip, baked, document,
                                startFrame, start, length, rate, play.CameraIndex, ffmpeg,
                                width: 0, height: 0, cancellationToken: CancellationToken.None));
                            if (!result.Success)
                                return $"Annotated video failed for play {play.Label} ({play.TitleLine}): {result.Message}";
                            var normalizeBaked = Normalize(ffmpeg, baked, segment, 0, 0);
                            if (normalizeBaked is not null) return normalizeBaked;
                        }
                        else
                        {
                            var encode = Normalize(ffmpeg, clip, segment, start, length);
                            if (encode is not null) return encode;
                        }
                    }
                    else
                    {
                        var encode = Normalize(ffmpeg, clip, segment, start, length);
                        if (encode is not null) return encode;
                    }
                    segments.Add(segment);
                }
                else
                {
                    var title = entry.Kind == CutupItemKind.SectionBreak ? "Section break" : "Title card";
                    status?.Invoke($"Rendering {title.ToLowerInvariant()} {index}/{total}…");
                    var image = Path.Combine(work, $"card-{segments.Count:000}.png");
                    RenderCard(image, entry.Kind == CutupItemKind.SectionBreak ? "" : entry.Title,
                        entry.Kind == CutupItemKind.SectionBreak ? entry.Body : entry.Body,
                        entry.Kind == CutupItemKind.SectionBreak);
                    var duration = entry.Kind == CutupItemKind.SectionBreak
                        ? SectionBreakSeconds : TitleCardSeconds;
                    var segment = Path.Combine(work, $"segment-{segments.Count:000}.mp4");
                    var encode = RunFfmpeg(ffmpeg,
                        $"-y -hide_banner -loglevel error -loop 1 -t {Num(duration)} -i \"{image}\" "
                        + $"-vf scale={TargetWidth}:{TargetHeight},setsar=1,fps={TargetFps},format=yuv420p "
                        + "-an -c:v libx264 -preset veryfast -crf 20 \"" + segment + "\"");
                    if (encode is not null) return "Title card render failed: " + encode;
                    segments.Add(segment);
                }
            }
            if (segments.Count == 0)
                return "Publish refused: the cutup has no playable entries.";
            var list = Path.Combine(work, "concat.txt");
            File.WriteAllLines(list, segments.Select(path => $"file '{path.Replace("'", "'\\''")}'"));
            var folder = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
            var tempOutput = outputPath + ".tmp.mp4";
            if (File.Exists(tempOutput)) File.Delete(tempOutput);
            status?.Invoke("Joining cutup clips…");
            var join = RunFfmpeg(ffmpeg,
                $"-y -hide_banner -loglevel error -f concat -safe 0 -i \"{list}\" -c copy -movflags +faststart \"{tempOutput}\"");
            if (join is not null)
            {
                try { if (File.Exists(tempOutput)) File.Delete(tempOutput); } catch { }
                return "Cutup video join failed: " + join;
            }
            if (File.Exists(outputPath)) File.Delete(outputPath);
            File.Move(tempOutput, outputPath, true);
            return null;
        }
        catch (Exception ex)
        {
            return "Cutup video publish failed: " + ex.Message;
        }
        finally
        {
            try { Directory.Delete(work, true); } catch { }
        }
    }

    static string? Normalize(string ffmpeg, string source, string target, double start, double length)
    {
        var args = new StringBuilder();
        args.Append("-y -hide_banner -loglevel error ");
        if (start > 0.001) args.Append($"-ss {Num(start)} ");
        if (length > 0.001) args.Append($"-t {Num(length)} ");
        args.Append($"-i \"{source}\" ");
        args.Append($"-vf \"scale={TargetWidth}:{TargetHeight}:force_original_aspect_ratio=decrease,")
            .Append($"pad={TargetWidth}:{TargetHeight}:(ow-iw)/2:(oh-ih)/2,setsar=1,fps={TargetFps},format=yuv420p\" ");
        args.Append($"-an -c:v libx264 -preset veryfast -crf 20 \"{target}\"");
        return RunFfmpeg(ffmpeg, args.ToString());
    }

    static double ProbeDuration(string ffmpeg, string source)
    {
        try
        {
            var info = new ProcessStartInfo
            {
                FileName = ffmpeg,
                Arguments = $"-hide_banner -i \"{source}\"",
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            using var probe = Process.Start(info);
            if (probe is null) return 0;
            var text = probe.StandardError.ReadToEnd();
            probe.WaitForExit(8000);
            try { if (!probe.HasExited) probe.Kill(true); } catch { }
            var match = Regex.Match(text, @"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)");
            if (!match.Success) return 0;
            var hours = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            var minutes = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            var seconds = double.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
            return hours * 3600 + minutes * 60 + seconds;
        }
        catch { return 0; }
    }

    static string? RunFfmpeg(string ffmpeg, string arguments)
    {
        try
        {
            var info = new ProcessStartInfo
            {
                FileName = ffmpeg,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            using var process = Process.Start(info);
            if (process is null) return "ffmpeg could not start.";
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit(180000);
            if (!process.HasExited)
            {
                try { process.Kill(true); } catch { }
                return "ffmpeg timed out.";
            }
            if (process.ExitCode == 0) return null;
            error = (error ?? "").Trim();
            if (error.Length > 360) error = error[^360..];
            return error.Length == 0 ? "ffmpeg exited with an error." : error;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    static T RunOnSta<T>(Func<T> action)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { result = action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw error;
        return result;
    }

    static void RenderCard(string path, string title, string body, bool section)
    {
        RunOnSta(() =>
        {
            const int width = 1280, height = 720;
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(13, 20, 28)), null, new Rect(0, 0, width, height));
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(56, 215, 163)), null, new Rect(0, height - 12, width, 12));
                var text = string.IsNullOrWhiteSpace(title) ? "" : title.Trim();
                if (section && text.Length == 0) text = body.Trim();
                if (text.Length > 0)
                {
                    var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                        section ? 30 : 48, Brushes.White, 1.0)
                    {
                        MaxTextWidth = width - 160,
                        TextAlignment = TextAlignment.Center,
                        MaxLineCount = 4,
                        Trimming = TextTrimming.CharacterEllipsis
                    };
                    var y = section ? height / 2 - formatted.Height / 2 : height / 2 - formatted.Height;
                    dc.DrawText(formatted, new Point(80, y));
                }
                if (!section && !string.IsNullOrWhiteSpace(body))
                {
                    var sub = new FormattedText(body.Trim(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        new Typeface("Segoe UI"), 20, new SolidColorBrush(Color.FromRgb(182, 196, 212)), 1.0)
                    {
                        MaxTextWidth = width - 200,
                        TextAlignment = TextAlignment.Center,
                        MaxLineCount = 3,
                        Trimming = TextTrimming.CharacterEllipsis
                    };
                    dc.DrawText(sub, new Point(100, height / 2 + 32));
                }
                if (section && !string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(body))
                {
                    var sub = new FormattedText(body.Trim(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        new Typeface("Segoe UI"), 18, new SolidColorBrush(Color.FromRgb(182, 196, 212)), 1.0)
                    {
                        MaxTextWidth = width - 200,
                        TextAlignment = TextAlignment.Center,
                        MaxLineCount = 3,
                        Trimming = TextTrimming.CharacterEllipsis
                    };
                    dc.DrawText(sub, new Point(100, height / 2 + 42));
                }
            }
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(path);
            encoder.Save(stream);
            return true;
        });
    }

    static string Num(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
