using System.Windows.Media;

namespace Scoreboard.Desktop;

/// <summary>
/// The shared monitor pictures for the clip desk: every fill A..L plus the live programme and
/// the staged preview. Live Clips owns the fills, the macro board owns preview and live, and this
/// shared bus is how the two windows agree without either one owning the other. The FillA/FillB
/// properties stay for the Multiview tiles and older callers.
/// </summary>
public sealed class LiveClipsBus
{
    public static LiveClipsBus Shared { get; } = new();
    public const int FillCount = 12;

    public event Action? Changed;
    /// <summary>Raised when only a fill's picture changes, so live video does not repaint every
    /// monitor on the show page. Multiview and the fill monitors listen here.</summary>
    public event Action? PictureChanged;

    readonly string[] _fillLabels = Enumerable.Repeat("No clip loaded", FillCount).ToArray();
    readonly ImageSource?[] _fillPictures = new ImageSource?[FillCount];

    public string FillALabel => _fillLabels[0];
    public string FillBLabel => _fillLabels[1];
    public string FillCLabel => _fillLabels[2];
    public string FillDLabel => _fillLabels[3];
    public string LiveLabel { get; private set; } = "Layout";
    public string PreviewLabel { get; private set; } = "Nothing staged";
    public ImageSource? FillAPicture => _fillPictures[0];
    public ImageSource? FillBPicture => _fillPictures[1];
    public ImageSource? FillCPicture => _fillPictures[2];
    public ImageSource? FillDPicture => _fillPictures[3];
    public ImageSource? LivePicture { get; private set; }
    public ImageSource? PreviewPicture { get; private set; }

    public string FillLabelFor(int channel) => _fillLabels[Math.Clamp(channel, 0, FillCount - 1)];
    public ImageSource? FillPictureFor(int channel) => _fillPictures[Math.Clamp(channel, 0, FillCount - 1)];

    public void SetChannel(int channel, string label, ImageSource? picture)
    {
        channel = Math.Clamp(channel, 0, FillCount - 1);
        _fillLabels[channel] = string.IsNullOrWhiteSpace(label) ? "No clip loaded" : label;
        _fillPictures[channel] = picture;
        Changed?.Invoke();
    }

    /// <summary>Updates a fill's live picture without changing its label. Called at preview frame
    /// rate by Live Clips so the wall and the show page see the moving fill.</summary>
    public void SetChannelPicture(int channel, ImageSource? picture)
    {
        channel = Math.Clamp(channel, 0, FillCount - 1);
        if (ReferenceEquals(_fillPictures[channel], picture)) return;
        _fillPictures[channel] = picture;
        PictureChanged?.Invoke();
    }

    public void SetLive(string label, ImageSource? picture)
    {
        LiveLabel = string.IsNullOrWhiteSpace(label) ? "Layout" : label;
        LivePicture = picture;
        Changed?.Invoke();
    }

    public void SetPreview(string label, ImageSource? picture)
    {
        PreviewLabel = string.IsNullOrWhiteSpace(label) ? "Nothing staged" : label;
        PreviewPicture = picture;
        Changed?.Invoke();
    }
}
