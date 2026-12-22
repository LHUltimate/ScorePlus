using System.Windows.Media;

namespace Scoreboard.Desktop;

/// <summary>
/// The two Replay Switch fill previews, published so a Multiview tile can show the same picture
/// the replay desk is preparing in Fill A and Fill B. The window owns the pictures and labels;
/// the bus is the one shared place other surfaces read without owning the desk.
/// </summary>
public sealed class ReplaySwitchBus
{
    public static ReplaySwitchBus Shared { get; } = new();

    public event Action? Changed;

    public string FillALabel { get; private set; } = "No replay loaded";
    public string FillBLabel { get; private set; } = "No replay loaded";
    public ImageSource? FillAPicture { get; private set; }
    public ImageSource? FillBPicture { get; private set; }

    public void SetFill(int channel, string label, ImageSource? picture)
    {
        var next = string.IsNullOrWhiteSpace(label) ? "No replay loaded" : label;
        if (channel == 0)
        {
            if (ReferenceEquals(FillAPicture, picture) && string.Equals(FillALabel, next, StringComparison.Ordinal)) return;
            FillALabel = next;
            FillAPicture = picture;
        }
        else
        {
            if (ReferenceEquals(FillBPicture, picture) && string.Equals(FillBLabel, next, StringComparison.Ordinal)) return;
            FillBLabel = next;
            FillBPicture = picture;
        }
        Changed?.Invoke();
    }

    public void Clear()
    {
        if (FillAPicture is null && FillBPicture is null
            && FillALabel == "No replay loaded" && FillBLabel == "No replay loaded") return;
        FillALabel = "No replay loaded";
        FillBLabel = "No replay loaded";
        FillAPicture = null;
        FillBPicture = null;
        Changed?.Invoke();
    }
}
