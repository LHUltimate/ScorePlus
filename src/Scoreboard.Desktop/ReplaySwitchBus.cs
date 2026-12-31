using System.Windows.Media;

namespace Scoreboard.Desktop;

/// <summary>
/// The Replay Switch fill previews, published so a Multiview tile can show the same picture
/// the replay desk is preparing in its fills (A..L, two per page). The window owns the pictures
/// and labels; the bus is the one shared place other surfaces read without owning the desk.
/// FillA/FillB properties stay for the Multiview tiles and older callers.
/// </summary>
public sealed class ReplaySwitchBus
{
    public static ReplaySwitchBus Shared { get; } = new();
    public const int FillCount = 12;
    // A fill with nothing loaded is blank: its Multiview tile shows no text unless the operator
    // gives it a custom colour or image.
    const string Empty = "";

    public event Action? Changed;

    readonly string[] _labels = Enumerable.Repeat(Empty, FillCount).ToArray();
    readonly ImageSource?[] _pictures = new ImageSource?[FillCount];
    // The real recording time (wall-clock time of day) of the moment each fill has backed up to,
    // so every camera angle at the same moment shows the same timecode.
    readonly DateTimeOffset?[] _moments = new DateTimeOffset?[FillCount];
    // The recorded clip rate of the moment in each fill, so replay timecode plates print the real
    // frame number instead of hundredths.
    readonly double[] _frameRates = new double[FillCount];

    public string FillALabel => _labels[0];
    public string FillBLabel => _labels[1];
    public string FillCLabel => _labels[2];
    public string FillDLabel => _labels[3];
    public ImageSource? FillAPicture => _pictures[0];
    public ImageSource? FillBPicture => _pictures[1];
    public ImageSource? FillCPicture => _pictures[2];
    public ImageSource? FillDPicture => _pictures[3];

    public string LabelFor(int channel) => _labels[Math.Clamp(channel, 0, FillCount - 1)];
    public ImageSource? PictureFor(int channel) => _pictures[Math.Clamp(channel, 0, FillCount - 1)];
    public DateTimeOffset? MomentFor(int channel) => _moments[Math.Clamp(channel, 0, FillCount - 1)];
    public double FrameRateFor(int channel) => _frameRates[Math.Clamp(channel, 0, FillCount - 1)];

    public void SetFill(int channel, string label, ImageSource? picture, DateTimeOffset? moment = null, double frameRate = 0)
    {
        channel = Math.Clamp(channel, 0, FillCount - 1);
        var next = string.IsNullOrWhiteSpace(label) ? Empty : label;
        var rate = double.IsFinite(frameRate) && frameRate > 1 ? Math.Clamp(frameRate, 1, 240) : 0;
        if (ReferenceEquals(_pictures[channel], picture)
            && string.Equals(_labels[channel], next, StringComparison.Ordinal)
            && _moments[channel] == moment
            && Math.Abs(_frameRates[channel] - rate) < 0.001) return;
        _labels[channel] = next;
        _pictures[channel] = picture;
        _moments[channel] = moment;
        _frameRates[channel] = rate;
        Changed?.Invoke();
    }

    public void Clear()
    {
        var changed = false;
        for (var fill = 0; fill < FillCount; fill++)
        {
            if (_pictures[fill] is null && _labels[fill] == Empty && _moments[fill] is null && _frameRates[fill] == 0) continue;
            _labels[fill] = Empty;
            _pictures[fill] = null;
            _moments[fill] = null;
            _frameRates[fill] = 0;
            changed = true;
        }
        if (changed) Changed?.Invoke();
    }
}
