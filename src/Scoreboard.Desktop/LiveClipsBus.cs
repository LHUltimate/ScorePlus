using System.Windows.Media;

namespace Scoreboard.Desktop;

/// <summary>
/// The four pictures the Show page monitors: the two clip-server fills, the live programme and the
/// staged preview. Live Clips owns the fills, the macro board owns preview and live, and this shared
/// bus is how the two windows agree without either one owning the other.
/// </summary>
public sealed class LiveClipsBus
{
    public static LiveClipsBus Shared { get; } = new();

    public event Action? Changed;
    /// <summary>Raised when only a fill's picture changes, so live video does not repaint every
    /// monitor on the show page. Multiview and the fill monitors listen here.</summary>
    public event Action? PictureChanged;

    public string FillALabel { get; private set; } = "No clip loaded";
    public string FillBLabel { get; private set; } = "No clip loaded";
    public string LiveLabel { get; private set; } = "Layout";
    public string PreviewLabel { get; private set; } = "Nothing staged";
    public ImageSource? FillAPicture { get; private set; }
    public ImageSource? FillBPicture { get; private set; }
    public ImageSource? LivePicture { get; private set; }
    public ImageSource? PreviewPicture { get; private set; }

    public void SetChannel(int channel, string label, ImageSource? picture)
    {
        if (channel == 0)
        {
            FillALabel = string.IsNullOrWhiteSpace(label) ? "No clip loaded" : label;
            FillAPicture = picture;
        }
        else
        {
            FillBLabel = string.IsNullOrWhiteSpace(label) ? "No clip loaded" : label;
            FillBPicture = picture;
        }
        Changed?.Invoke();
    }

    /// <summary>Updates a fill's live picture without changing its label. Called at preview frame
    /// rate by Live Clips so the wall and the show page see the moving fill.</summary>
    public void SetChannelPicture(int channel, ImageSource? picture)
    {
        if (channel == 0)
        {
            if (ReferenceEquals(FillAPicture, picture)) return;
            FillAPicture = picture;
        }
        else
        {
            if (ReferenceEquals(FillBPicture, picture)) return;
            FillBPicture = picture;
        }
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
