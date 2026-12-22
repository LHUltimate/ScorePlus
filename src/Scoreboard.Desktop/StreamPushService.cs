using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using Microsoft.Win32;

namespace Scoreboard.Desktop;

/// <summary>
/// Sends the local programme stream and its system-audio mix to a third-party RTMP provider with
/// ffmpeg. The app does not bundle an encoder, so this starts only when ffmpeg.exe is beside the
/// app or on PATH. The audio input is the headend's live WAV endpoint, which is the same mix Live
/// Channel exposes; a silent stereo track is used only when that feed is unavailable.
/// </summary>
public sealed class StreamPushService : IDisposable
{
    Process? _process;
    string _lastMessage = "";

    /// <summary>Where the app keeps the encoder it installs for itself.</summary>
    public static string ToolsFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScorePlus", "tools");
    public static string InstalledPath => Path.Combine(ToolsFolder, "ffmpeg.exe");
    const string DownloadUrl =
        "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip";
    // One install at a time, however many windows ask at once.
    static readonly SemaphoreSlim _installGate = new(1, 1);

    public bool IsRunning => _process is { HasExited: false };
    public string LastMessage => _lastMessage;
    public string? Error { get; private set; }

    /// <summary>
    /// Finds ffmpeg wherever an operator is likely to have put it: an explicit preference, the
    /// environment, beside the app, the usual package-manager folders, the App Paths registration
    /// and PATH. Stream Studio also offers a file picker, so a machine that keeps it in a custom
    /// folder never has to edit PATH.
    /// </summary>
    public static string? FindFfmpeg(string? configured = null)
    {
        foreach (var candidate in Candidates(configured))
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate.Trim().Trim('"')))
                    return candidate.Trim().Trim('"');
            }
            catch { }
        }
        return null;
    }

    static IEnumerable<string> Candidates(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured)) yield return configured;
        var environment = Environment.GetEnvironmentVariable("SCOREPLUS_FFMPEG");
        if (!string.IsNullOrWhiteSpace(environment)) yield return environment;

        var baseDir = AppContext.BaseDirectory;
        yield return Path.Combine(baseDir, "ffmpeg.exe");
        yield return Path.Combine(baseDir, "ffmpeg");
        yield return Path.Combine(baseDir, "ffmpeg", "bin", "ffmpeg.exe");
        yield return Path.Combine(baseDir, "ffmpeg", "ffmpeg.exe");
        yield return Path.Combine(baseDir, "tools", "ffmpeg.exe");
        // The copy this app installed for itself on the first push.
        yield return InstalledPath;

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        yield return Path.Combine(local, "Microsoft", "WinGet", "Links", "ffmpeg.exe");
        yield return Path.Combine(profile, "scoop", "shims", "ffmpeg.exe");
        yield return Path.Combine(common, "chocolatey", "bin", "ffmpeg.exe");
        yield return Path.Combine(programFiles, "ffmpeg", "bin", "ffmpeg.exe");
        yield return Path.Combine(programFilesX86, "ffmpeg", "bin", "ffmpeg.exe");
        yield return @"C:\ffmpeg\bin\ffmpeg.exe";

        foreach (var key in new[]
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\ffmpeg.exe",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths\ffmpeg.exe"
        })
        {
            string? registered = null;
            try
            {
                using var registry = Registry.LocalMachine.OpenSubKey(key);
                registered = registry?.GetValue(null) as string;
            }
            catch { }
            if (!string.IsNullOrWhiteSpace(registered)) yield return registered;
        }

        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.IsNullOrWhiteSpace(folder)) continue;
            yield return Path.Combine(folder.Trim().Trim('"'), "ffmpeg.exe");
            yield return Path.Combine(folder.Trim().Trim('"'), "ffmpeg");
        }
    }

    /// <summary>
    /// Returns a usable ffmpeg, and installs one when the machine has none. The app ships as a
    /// single exe, so an encoder cannot sit beside it; the static build is fetched once into
    /// %LOCALAPPDATA%\ScorePlus\tools and reused. A failure is not fatal: the caller still sees
    /// null and keeps its "ffmpeg not found" message.
    /// </summary>
    public static async Task<string?> EnsureFfmpegAsync(string? configured = null,
        CancellationToken token = default)
    {
        var found = FindFfmpeg(configured);
        if (found is not null) return found;
        await _installGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            // Another window may have finished the install while this one waited.
            found = FindFfmpeg(configured);
            if (found is not null) return found;
            Directory.CreateDirectory(ToolsFolder);
            var part = InstalledPath + ".part";
            var zip = Path.Combine(ToolsFolder, "ffmpeg-download.zip");
            using (var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
            using (var response = await client.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                await using var file = File.Create(zip);
                await source.CopyToAsync(file, token).ConfigureAwait(false);
            }
            using (var archive = ZipFile.OpenRead(zip))
            {
                var entry = archive.Entries.FirstOrDefault(item =>
                    item.FullName.EndsWith("/bin/ffmpeg.exe", StringComparison.OrdinalIgnoreCase)
                    || item.FullName.EndsWith("\\bin\\ffmpeg.exe", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(item.FullName, "ffmpeg.exe", StringComparison.OrdinalIgnoreCase));
                if (entry is null)
                {
                    _installError = "The ffmpeg download did not contain ffmpeg.exe.";
                    return null;
                }
                entry.ExtractToFile(part, overwrite: true);
            }
            // Rename only a complete file, so a half-written exe is never run.
            File.Move(part, InstalledPath, overwrite: true);
            try { File.Delete(zip); } catch { }
            _installError = null;
            return File.Exists(InstalledPath) ? InstalledPath : null;
        }
        catch (Exception ex)
        {
            _installError = "ffmpeg install failed: " + ex.Message;
            return null;
        }
        finally { _installGate.Release(); }
    }

    /// <summary>
    /// The ffmpeg command for one provider push. The scale filter never upscales and never exceeds
    /// the frame the console rendered, so the encoder follows the display/layout size, including
    /// fewer pixels after a downscale. The bitrate follows the pixel count: 4K gets 24 Mbps,
    /// QHD/1440p gets 14 Mbps, and 1080p or smaller keeps 6 Mbps.
    /// </summary>
    internal static string BuildArguments(string localStreamUrl, string localAudioUrl, string target,
        int frameWidth = 0, int frameHeight = 0)
    {
        var pixels = frameWidth > 0 && frameHeight > 0 ? (long)frameWidth * frameHeight : 1920L * 1080;
        var rate = pixels >= 3840L * 2160 * 9 / 10 ? "24M" : pixels > 1920L * 1080 ? "14M" : "6M";
        var buffer = rate == "24M" ? "12M" : rate == "14M" ? "7M" : "3M";
        var maxWidth = Math.Clamp(frameWidth > 0 ? frameWidth : 1920, 320, 3840);
        var audioInput = string.IsNullOrWhiteSpace(localAudioUrl)
            ? "-f lavfi -i anullsrc=channel_layout=stereo:sample_rate=48000 "
            : $"-thread_queue_size 64 -f wav -i \"{localAudioUrl}\" ";
        return $"-hide_banner -nostdin -loglevel warning -fflags nobuffer -thread_queue_size 64 -f mjpeg -framerate 60 -i \"{localStreamUrl}\" "
            + audioInput
            + "-map 0:v:0 -map 1:a:0 -c:v libx264 -preset veryfast -tune zerolatency -pix_fmt yuv420p -r 60 -g 120 "
            + $"-b:v {rate} -maxrate {rate} -bufsize {buffer} "
            + $"-vf \"scale=w='min({maxWidth},iw)':h=-2:flags=bilinear\" "
            + "-c:a aac -b:a 128k -ar 48000 -max_muxing_queue_size 256 -flush_packets 1 -shortest -f flv \""
            + target.Replace("\"", "") + "\"";
    }

    static string? _installError;
    public static string? InstallError => _installError;

    /// <summary>Blocking form for the button click, so the push starts with the encoder present.</summary>
    public static string? EnsureFfmpeg(string? configured = null, int seconds = 180)
    {
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
            return EnsureFfmpegAsync(configured, cancel.Token).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _installError = "ffmpeg install failed: " + ex.Message;
            return null;
        }
    }

    public bool Start(string localStreamUrl, string localAudioUrl, string serverUrl, string streamKey,
        string? ffmpegPath = null, int frameWidth = 0, int frameHeight = 0)
    {
        Stop();
        Error = null;
        _lastMessage = "";
        var ffmpeg = FindFfmpeg(ffmpegPath);
        if (ffmpeg is null)
        {
            Error = "ffmpeg was not found. Install it, or use Locate ffmpeg in Stream Studio to point at ffmpeg.exe.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(serverUrl) || string.IsNullOrWhiteSpace(streamKey))
        {
            Error = "Enter the provider ingest URL and stream key first.";
            return false;
        }
        var target = serverUrl.Trim().TrimEnd('/') + "/" + streamKey.Trim().TrimStart('/');
        // A live push must not build a backlog. The old line asked for a 1024-frame input queue and
        // paced an already real-time MJPEG with -re, so a slow encoder grew a queue measured in
        // seconds, and every later frame waited behind it. A short queue drops a frame instead of
        // delaying the whole stream, and the MJPEG is read at the rate its frames arrive.
        // Map one video and one audio stream explicitly. The audio comes from the same programme
        // tap as Live Channel, so the provider hears the clips, cameras and venue mix, not silence.
        // The picture keeps its own aspect ratio and follows the display's raster up to 4K. A 4K
        // picture gets a larger bitrate so the extra pixels are not wasted; a 720p canvas stays
        // cheap. The input is declared at 60 frames a second and the output follows it.
        var args = BuildArguments(localStreamUrl, localAudioUrl, target, frameWidth, frameHeight);
        try
        {
            var info = new ProcessStartInfo(ffmpeg, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            var process = new Process { StartInfo = info, EnableRaisingEvents = true };
            process.ErrorDataReceived += (_, e) =>
            {
                if (string.IsNullOrWhiteSpace(e.Data)) return;
                _lastMessage = e.Data.Trim();
            };
            process.OutputDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data)) _lastMessage = e.Data.Trim();
            };
            process.Exited += (_, _) =>
            {
                if (process.ExitCode != 0 && string.IsNullOrWhiteSpace(Error))
                    Error = $"Provider push stopped (ffmpeg exit {process.ExitCode}). {_lastMessage}".Trim();
            };
            if (!process.Start())
            {
                Error = "ffmpeg did not start.";
                return false;
            }
            process.BeginErrorReadLine();
            process.BeginOutputReadLine();
            _process = process;
            _lastMessage = $"Pushing to {ServerLabel(serverUrl)}";
            return true;
        }
        catch (Exception ex)
        {
            Error = "Provider push failed: " + ex.Message;
            return false;
        }
    }

    public void Stop()
    {
        var process = _process;
        _process = null;
        if (process is null) return;
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch { }
        try { process.Dispose(); } catch { }
    }

    static string ServerLabel(string url)
    {
        try { return new Uri(url).Host; } catch { return url; }
    }

    public void Dispose() => Stop();
}
