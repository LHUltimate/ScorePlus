using System.Collections.Concurrent;
using System.IO;
using System.Windows.Media;

namespace Scoreboard.Desktop;

/// <summary>
/// Plays the short sound effects a take can carry: a state is chosen, a layout goes on air, or a
/// layer is switched off. Files come from the show folder, so a sound travels with the show in the
/// same way as a clip. Several players run at once, because two layers can leave together.
/// </summary>
public static class CueSounds
{
    /// <summary>How many cues may sound at the same time before the oldest one is dropped.</summary>
    const int MaxVoices = 8;

    static readonly List<MediaPlayer> Voices = [];
    static readonly object Gate = new();

    /// <summary>
    /// Plays one sound file. A blank path, a missing file or a file the machine cannot decode does
    /// nothing: a take never fails because its sound is missing.
    /// </summary>
    public static bool Play(string? path)
    {
        var file = (path ?? "").Trim();
        if (file.Length == 0) return false;
        try
        {
            if (!Path.IsPathRooted(file)) file = Path.Combine(Scoreboard.Core.AppPaths.Root, file);
            if (!File.Exists(file)) return false;
            var player = new MediaPlayer { Volume = 1 };
            lock (Gate)
            {
                Voices.RemoveAll(voice => !voice.HasAudio && !voice.HasVideo);
                if (Voices.Count >= MaxVoices) Voices.RemoveAt(0);
                Voices.Add(player);
            }
            player.MediaEnded += (_, _) => Release(player);
            player.MediaFailed += (_, _) => Release(player);
            player.Open(new Uri(file, UriKind.Absolute));
            player.Play();
            return true;
        }
        catch
        {
            // A cue is a flourish; it must never take the operator's take down with it.
            return false;
        }
    }

    static void Release(MediaPlayer player)
    {
        try { player.Stop(); player.Close(); } catch { }
        lock (Gate) Voices.Remove(player);
    }

    /// <summary>Stops every cue, for a window closing or a take being dropped.</summary>
    public static void StopAll()
    {
        MediaPlayer[] voices;
        lock (Gate) { voices = Voices.ToArray(); Voices.Clear(); }
        foreach (var voice in voices)
        {
            try { voice.Stop(); voice.Close(); } catch { }
        }
    }
}
