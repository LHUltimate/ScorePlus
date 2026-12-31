using System.Windows;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Threading;

namespace Scoreboard.Desktop;

/// <summary>The two area marks the drawing desk can fill.</summary>
public enum AnnotationZoneKind
{
    /// <summary>A cone from the press point to the drag point, tinted in the middle.</summary>
    Wedge,
    /// <summary>A ring of full color around a tinted middle.</summary>
    Spot
}

/// <summary>
/// One filled mark in the scorebug's design space. A Stroke is a single color along a line, so a
/// tinted zone with solid ends cannot be one: it is kept here beside the ink and drawn by every
/// audience window for the display.
/// </summary>
public sealed record AnnotationZone(AnnotationZoneKind Kind, Point Start, Point End, Color Color, double Width);

/// <summary>
/// The ink shared by every audience window for one display. The operator draws on one window and
/// the same strokes appear on the others, so the projector and the operator's copy cannot disagree.
/// The collection belongs to the show, not to a window; closing one output never discards the ink
/// another output is showing.
/// </summary>
public sealed class AnnotationBoard
{
    public StrokeCollection Strokes { get; } = new();

    /// <summary>The filled area marks, in the order they were drawn.</summary>
    public List<AnnotationZone> Zones { get; } = new();

    /// <summary>True while anything is on screen, so Clear and the hold timer see both kinds.</summary>
    public bool HasMarks => Strokes.Count > 0 || Zones.Count > 0;

    public event Action? ZonesChanged;

    public void AddZone(AnnotationZone zone)
    {
        Zones.Add(zone);
        ZonesChanged?.Invoke();
    }

    /// <summary>Replaces the newest mark: the area tools redraw their preview on every pointer move.</summary>
    public void ReplaceLastZone(AnnotationZone zone)
    {
        if (Zones.Count == 0) Zones.Add(zone);
        else Zones[^1] = zone;
        ZonesChanged?.Invoke();
    }

    public bool RemoveLastZone()
    {
        if (Zones.Count == 0) return false;
        Zones.RemoveAt(Zones.Count - 1);
        ZonesChanged?.Invoke();
        return true;
    }

    public void ClearZones()
    {
        if (Zones.Count == 0) return;
        Zones.Clear();
        ZonesChanged?.Invoke();
    }

    /// <summary>Zero means permanent; otherwise at least half a second.</summary>
    public TimeSpan Hold { get; private set; } = TimeSpan.FromSeconds(1);

    /// <summary>True while a draw session is up on any window for this display.</summary>
    public bool IsOpen { get; private set; }

    /// <summary>True between the first point and the mouse-up of a live stroke.</summary>
    public bool IsDrawing { get; private set; }

    public event Action? HoldChanged;
    public event Action? Dismissed;
    public event Action? StrokeStarted;
    public event Action? StrokeFinished;

    /// <summary>How long a Clear button, hold expiry or shared clear takes to fade out.</summary>
    public const double ClearFadeMilliseconds = 180;

    /// <summary>Raised on every audience/operator window so all of them fade the shared ink together.</summary>
    public event Action? ClearRequested;

    /// <summary>Raised when a pending clear is cancelled by a new stroke, so windows restore opacity.</summary>
    public event Action? ClearCancelled;

    /// <summary>Raised once after the fade, when the shared strokes and zones have been cleared.</summary>
    public event Action? Cleared;

    bool _clearing;
    DispatcherTimer? _clearTimer;

    /// <summary>True while the shared marks are fading out before they are cleared.</summary>
    public bool IsClearing => _clearing;

    public AnnotationBoard(TimeSpan? hold = null) => Hold = Normalize(hold ?? TimeSpan.FromSeconds(1));

    public static TimeSpan Normalize(TimeSpan hold) => hold <= TimeSpan.Zero
        ? TimeSpan.Zero
        : TimeSpan.FromSeconds(Math.Clamp(hold.TotalSeconds, 0.5, 10));

    public void SetHold(TimeSpan hold)
    {
        var normalized = Normalize(hold);
        if (normalized == Hold) return;
        Hold = normalized;
        HoldChanged?.Invoke();
    }

    public void Open() => IsOpen = true;

    /// <summary>Starts a live stroke on every window, and holds the fade until it is finished.</summary>
    public void BeginStroke()
    {
        if (IsDrawing) return;
        // A new mark during the short clear fade cancels the clear, as the old local fade did.
        CancelClear();
        IsDrawing = true;
        StrokeStarted?.Invoke();
    }

    public void EndStroke()
    {
        if (!IsDrawing) return;
        IsDrawing = false;
        StrokeFinished?.Invoke();
    }

    /// <summary>
    /// Fades the shared ink on every window, then clears strokes and zones once after the fade.
    /// Repeated requests while a clear is running are ignored.
    /// </summary>
    public void RequestClear()
    {
        if (_clearing || !HasMarks) return;
        if (IsDrawing) EndStroke();
        _clearing = true;
        ClearRequested?.Invoke();
        _clearTimer?.Stop();
        var timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(ClearFadeMilliseconds)
        };
        _clearTimer = timer;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!ReferenceEquals(_clearTimer, timer)) return;
            _clearTimer = null;
            CompleteClear();
        };
        timer.Start();
    }

    /// <summary>Cancels a pending clear and lets every window restore its ink opacity.</summary>
    public void CancelClear()
    {
        if (!_clearing) return;
        _clearTimer?.Stop();
        _clearTimer = null;
        _clearing = false;
        ClearCancelled?.Invoke();
    }

    void CompleteClear()
    {
        if (Strokes.Count > 0) Strokes.Clear();
        var zonesCleared = Zones.Count > 0;
        if (zonesCleared) Zones.Clear();
        _clearing = false;
        // Zones are drawn by every window from ZonesChanged; without this they stayed on screen
        // after Clear or fade until the next mark redrew the layer.
        if (zonesCleared) ZonesChanged?.Invoke();
        Cleared?.Invoke();
    }

    public void Dismiss()
    {
        if (IsDrawing) EndStroke();
        CancelClear();
        if (!IsOpen && !HasMarks) return;
        IsOpen = false;
        Dismissed?.Invoke();
    }
}
