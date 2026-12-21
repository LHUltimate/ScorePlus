using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scoreboard.Core;

/// <summary>One play of a clip to air: when it started, how much ran, and whether it reached the end.</summary>
public sealed class AdPlayRun
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.Now;

    /// <summary>Null while the run is still on air (or for an old count entry without detail).</summary>
    public DateTimeOffset? FinishedAt { get; set; }

    public double SecondsPlayed { get; set; }

    public double ClipSeconds { get; set; }

    /// <summary>True when the clip ran to its natural end rather than being stopped or replaced.</summary>
    public bool Completed { get; set; }

    [JsonIgnore]
    public bool InProgress => FinishedAt is null;

    [JsonIgnore]
    public bool CutShort => FinishedAt is not null && !Completed;

    [JsonIgnore]
    public string StatusLabel => InProgress ? "In progress" : CutShort ? "Cut short" : "Full";

    [JsonIgnore]
    public string StartedLabel => StartedAt.LocalDateTime.ToString("d MMM HH:mm:ss");

    [JsonIgnore]
    public string PlayedLabel => FormatSeconds(SecondsPlayed);

    [JsonIgnore]
    public string LengthLabel => ClipSeconds > 0 ? FormatSeconds(ClipSeconds) : "—";

    [JsonIgnore]
    public string PlayedOfLengthLabel => $"{PlayedLabel} / {LengthLabel}";

    [JsonIgnore]
    public string PercentLabel => ClipSeconds > 0
        ? $"{Math.Min(100, Math.Max(0, SecondsPlayed / ClipSeconds * 100)):0}% of clip"
        : "";

    static string FormatSeconds(double seconds) =>
        seconds >= 60 ? $"{seconds / 60:0.#} min" : $"{seconds:0.#} s";
}

/// <summary>
/// One line of the advertisement log: a clip, how long it runs, and how many times it has been
/// played. The count is an impression — every time the clip goes to air, whether it was cued by
/// hand, from a playlist or from a quick-media button, it goes up by one.
/// </summary>
public sealed class AdImpression
{
    /// <summary>The clip this line counts. Kept even when the file leaves the library, so an old
    /// campaign's numbers are not silently thrown away.</summary>
    public string Path { get; set; } = "";

    /// <summary>The name shown in the log: the clip's own name, else its file name.</summary>
    public string Name { get; set; } = "";

    /// <summary>The clip's length in seconds; 0 when it has never been opened.</summary>
    public double Seconds { get; set; }

    public int Plays { get; set; }

    public DateTimeOffset? LastPlayed { get; set; }

    /// <summary>Every play of this clip, oldest first.</summary>
    public List<AdPlayRun> Runs { get; set; } = [];

    /// <summary>"12 s", "1.5 min" — the length beside the count, as the operator reads a spot list.</summary>
    public string DurationLabel => Seconds <= 0
        ? "—"
        : Seconds >= 60 ? $"{Seconds / 60:0.#} min" : $"{Seconds:0.#} s";

    public string PlaysLabel => Plays == 1 ? "1 play" : $"{Plays} plays";

    public string LastLabel => LastPlayed is { } at ? at.LocalDateTime.ToString("d MMM HH:mm") : "never";

    [JsonIgnore]
    public int FullRuns => Runs.Count(run => run.FinishedAt is not null && run.Completed);

    [JsonIgnore]
    public int CutShortRuns => Runs.Count(run => run.FinishedAt is not null && !run.Completed);
}

/// <summary>What is written to <c>adverts.json</c>.</summary>
public sealed class AdLogFile
{
    public List<AdImpression> Clips { get; set; } = [];
}

/// <summary>The exported ScorePlus Advertisement Log (.spal) document.</summary>
public sealed class AdLogExport
{
    public string Format { get; set; } = "ScorePlus Advertisement Log";
    public int FormatVersion { get; set; } = 1;
    public DateTimeOffset ExportedAt { get; set; } = DateTimeOffset.Now;
    public List<AdImpression> Clips { get; set; } = [];
}

/// <summary>
/// The advertisement log (<c>%LOCALAPPDATA%\ScorePlus\adverts.json</c>): one impression line per
/// clip the show has played, with its length. Kept outside the game so a new game never resets a
/// campaign's numbers; the log's own Reset button is the only thing that does.
/// </summary>
public static class AdLogStore
{
    static AdLogFile? _log;
    static string? _overridePath;
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>Test hook: aim storage at a throwaway file so a suite never rewrites the real log.</summary>
    public static void UsePath(string? path)
    {
        _overridePath = path;
        _log = null;
    }

    /// <summary>Raised after an impression is counted or the log is reset, so an open window follows it.</summary>
    public static event Action? Changed;

    static string FilePath => _overridePath ?? AppPaths.Combine("adverts.json");

    static AdLogFile Log => _log ??= Load();

    static AdLogFile Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new AdLogFile();
            var log = JsonSerializer.Deserialize<AdLogFile>(File.ReadAllText(FilePath)) ?? new AdLogFile();
            log.Clips ??= [];
            foreach (var clip in log.Clips)
            {
                clip.Path ??= "";
                clip.Name ??= "";
                clip.Runs ??= [];
                foreach (var run in clip.Runs)
                {
                    if (run.Id == Guid.Empty) run.Id = Guid.NewGuid();
                    if (run.ClipSeconds <= 0 && clip.Seconds > 0) run.ClipSeconds = clip.Seconds;
                }
            }
            return log;
        }
        catch
        {
            // A damaged log must never stop a show; start empty rather than crash.
            return new AdLogFile();
        }
    }

    static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(Log, JsonOptions));
            File.Move(temp, FilePath, true);
        }
        catch
        {
            // Storage trouble is reported at worst by the window's own line; playback carries on.
        }
        Changed?.Invoke();
    }

    static AdImpression? Find(string path) =>
        Log.Clips.FirstOrDefault(clip => string.Equals(clip.Path, path, StringComparison.OrdinalIgnoreCase));

    static AdImpression GetOrAdd(string path, string? name)
    {
        var clip = Find(path);
        if (clip is null)
        {
            clip = new AdImpression { Path = path, Name = DisplayName(path, name) };
            Log.Clips.Add(clip);
        }
        else if (!string.IsNullOrWhiteSpace(name)) clip.Name = DisplayName(path, name);
        clip.Runs ??= [];
        return clip;
    }

    /// <summary>
    /// Starts a new run for a clip going to air. Counts one impression and returns the run id so
    /// the transport can finish it as full or cut short. Returns null for a blank path.
    /// </summary>
    public static Guid? BeginRun(string path, string? name, double seconds = 0)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        path = path.Trim();
        var clip = GetOrAdd(path, name);
        if (double.IsFinite(seconds) && seconds > 0) clip.Seconds = seconds;
        var run = new AdPlayRun
        {
            Id = Guid.NewGuid(),
            StartedAt = DateTimeOffset.Now,
            ClipSeconds = double.IsFinite(seconds) && seconds > 0 ? seconds : clip.Seconds
        };
        clip.Runs.Add(run);
        clip.Plays++;
        clip.LastPlayed = run.StartedAt;
        Save();
        return run.Id;
    }

    /// <summary>Updates the clip length on a run while the decoder opens, so the log shows it at once.</summary>
    public static void SetRunLength(string path, Guid runId, double seconds)
    {
        if (string.IsNullOrWhiteSpace(path) || !double.IsFinite(seconds) || seconds <= 0) return;
        var clip = Find(path.Trim());
        if (clip is null) return;
        var run = clip.Runs.FirstOrDefault(item => item.Id == runId);
        if (run is null) return;
        run.ClipSeconds = seconds;
        if (clip.Seconds <= 0 || Math.Abs(clip.Seconds - seconds) > 0.001) clip.Seconds = seconds;
        Save();
    }

    /// <summary>
    /// Finishes one run. <paramref name="completed"/> is true only when the clip reached its
    /// natural end; stopping, replacing or clearing it records a cut-short run.
    /// </summary>
    public static void FinishRun(string path, Guid runId, double playedSeconds, bool completed, double clipSeconds = 0)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var clip = Find(path.Trim());
        if (clip is null) return;
        var run = clip.Runs.FirstOrDefault(item => item.Id == runId);
        if (run is null) return;
        var length = clipSeconds > 0 ? clipSeconds
            : run.ClipSeconds > 0 ? run.ClipSeconds
            : clip.Seconds;
        if (length > 0) { run.ClipSeconds = length; clip.Seconds = length; }
        var played = double.IsFinite(playedSeconds) ? Math.Max(0, playedSeconds) : 0;
        if (completed && played <= 0 && length > 0) played = length;
        if (length > 0) played = Math.Min(played, length);
        run.SecondsPlayed = played;
        run.Completed = completed;
        run.FinishedAt = DateTimeOffset.Now;
        Save();
    }

    /// <summary>
    /// Counts one impression of a clip without live transport detail. Kept for callers outside the
    /// media session; the run is recorded as cut short because no natural end was observed.
    /// </summary>
    public static void Count(string path, string? name, double seconds = 0)
    {
        var runId = BeginRun(path, name, seconds);
        if (runId is not Guid id || string.IsNullOrWhiteSpace(path)) return;
        FinishRun(path, id, 0, completed: false, seconds);
    }

    /// <summary>Notes a clip's length without counting an impression (a library import, say).</summary>
    public static void RememberLength(string path, string? name, double seconds)
    {
        if (string.IsNullOrWhiteSpace(path) || !double.IsFinite(seconds) || seconds <= 0) return;
        path = path.Trim();
        var clip = GetOrAdd(path, name);
        clip.Seconds = seconds;
        foreach (var run in clip.Runs.Where(run => run.ClipSeconds <= 0))
            run.ClipSeconds = seconds;
        Save();
    }

    /// <summary>Every line, busiest first — what the log window lists.</summary>
    public static IReadOnlyList<AdImpression> All() => Log.Clips
        .OrderByDescending(clip => clip.Plays)
        .ThenBy(clip => clip.Name, StringComparer.OrdinalIgnoreCase)
        .ToList();

    /// <summary>Impressions across every clip.</summary>
    public static int TotalPlays => Log.Clips.Sum(clip => clip.Plays);

    /// <summary>How many clips have been played at least once.</summary>
    public static int PlayedCount => Log.Clips.Count(clip => clip.Plays > 0);

    /// <summary>The whole log as ScorePlus Advertisement Log (.spal) JSON.</summary>
    public static string ExportJson()
    {
        var export = new AdLogExport
        {
            ExportedAt = DateTimeOffset.Now,
            Clips = Log.Clips.OrderByDescending(clip => clip.Plays)
                .ThenBy(clip => clip.Name, StringComparer.OrdinalIgnoreCase).ToList()
        };
        return JsonSerializer.Serialize(export, JsonOptions);
    }

    /// <summary>Writes the whole log to a .spal file. Returns false and an error message on failure.</summary>
    public static bool ExportSpal(string path, out string error)
    {
        error = "";
        try
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                error = "Choose a file name for the advertisement log.";
                return false;
            }
            var folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
            var temp = path + ".tmp";
            File.WriteAllText(temp, ExportJson());
            File.Move(temp, path, true);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Sets every impression back to zero. The lines and their lengths stay, so the log still shows
    /// what the show carries; only the counts, run history and last-played times are cleared.
    /// </summary>
    public static void Reset()
    {
        foreach (var clip in Log.Clips)
        {
            clip.Plays = 0;
            clip.LastPlayed = null;
            clip.Runs.Clear();
        }
        Save();
    }

    static string DisplayName(string path, string? name)
    {
        if (!string.IsNullOrWhiteSpace(name)) return name.Trim();
        try
        {
            var file = Path.GetFileName(path);
            return string.IsNullOrWhiteSpace(file) ? path : file;
        }
        catch { return path; }
    }
}
