using System.Windows.Media;

namespace Scoreboard.Desktop;

/// <summary>
/// The Camera Switch fill pictures, published so a Multiview tile can show each fill
/// (A..L, two per page) without owning the desk. The window owns the pictures and labels;
/// the bus is the one shared place other surfaces read.
/// </summary>
public sealed class CameraSwitchBus
{
    public static CameraSwitchBus Shared { get; } = new();
    public const int FillCount = 12;
    const string Empty = "No camera loaded";

    public event Action? Changed;
    /// <summary>Raised when only a fill's picture changes, so live video does not repaint every
    /// monitor. Multiview listens here.</summary>
    public event Action? PictureChanged;

    readonly string[] _labels = Enumerable.Repeat(Empty, FillCount).ToArray();
    readonly ImageSource?[] _pictures = new ImageSource?[FillCount];

    public string FillALabel => _labels[0];
    public string FillBLabel => _labels[1];
    public string FillCLabel => _labels[2];
    public string FillDLabel => _labels[3];
    public ImageSource? FillAPicture => _pictures[0];
    public ImageSource? FillBPicture => _pictures[1];
    public ImageSource? FillCPicture => _pictures[2];
    public ImageSource? FillDPicture => _pictures[3];

    public string LabelFor(int fill) => _labels[Math.Clamp(fill, 0, FillCount - 1)];
    public ImageSource? PictureFor(int fill) => _pictures[Math.Clamp(fill, 0, FillCount - 1)];

    public void SetFill(int fill, string label, ImageSource? picture)
    {
        fill = Math.Clamp(fill, 0, FillCount - 1);
        var next = string.IsNullOrWhiteSpace(label) ? Empty : label;
        if (ReferenceEquals(_pictures[fill], picture) && string.Equals(_labels[fill], next, StringComparison.Ordinal)) return;
        _labels[fill] = next;
        _pictures[fill] = picture;
        Changed?.Invoke();
    }

    /// <summary>Updates one fill's live picture without changing its label.</summary>
    public void SetFillPicture(int fill, ImageSource? picture)
    {
        fill = Math.Clamp(fill, 0, FillCount - 1);
        if (ReferenceEquals(_pictures[fill], picture)) return;
        _pictures[fill] = picture;
        PictureChanged?.Invoke();
    }

    public void Clear()
    {
        var changed = false;
        for (var fill = 0; fill < FillCount; fill++)
        {
            if (_pictures[fill] is null && _labels[fill] == Empty) continue;
            _labels[fill] = Empty;
            _pictures[fill] = null;
            changed = true;
        }
        if (changed) Changed?.Invoke();
    }
}
