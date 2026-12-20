using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;

namespace Scoreboard.Desktop;

/// <summary>
/// A portable snapshot of one operator window: its bounds, its window state and an explicit bag of
/// values the window chooses to share. Preferences and personal settings are never added
/// automatically; only the values passed to <see cref="WindowSessionState.Capture"/> travel, so a
/// Work Together section can share a window's selections, layout and fills without copying
/// machine-local preferences.
/// </summary>
public sealed class WindowSessionSnapshot
{
    public string Window { get; set; } = "";
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public string State { get; set; } = "Normal";

    /// <summary>The window-owned values, explicitly included by the caller.</summary>
    public Dictionary<string, JsonElement> Values { get; set; } = [];

    /// <summary>Reads a typed value from <see cref="Values"/>.</summary>
    public T? Get<T>(string key, T? fallback = default)
    {
        if (string.IsNullOrWhiteSpace(key) || !Values.TryGetValue(key, out var element)) return fallback;
        try { return element.Deserialize<T>(); }
        catch { return fallback; }
    }
}

/// <summary>
/// Captures and restores a window snapshot as JSON for Work Together style sync. The helper is
/// intentionally dependency-light: a window supplies a small dictionary of values it wants shared,
/// and the snapshot stores bounds plus those values. Applying a snapshot clamps off-screen bounds
/// back onto the virtual desktop and never restores a minimized window.
/// </summary>
public static class WindowSessionState
{
    static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>Serializes one window and the caller's shared values to JSON.</summary>
    public static string Capture(string name, Window window, IDictionary<string, object?>? values = null)
    {
        ArgumentNullException.ThrowIfNull(window);
        return JsonSerializer.Serialize(CaptureSnapshot(name, window, values), JsonOptions);
    }

    /// <summary>Builds a snapshot object without serializing it.</summary>
    public static WindowSessionSnapshot CaptureSnapshot(string name, Window window,
        IDictionary<string, object?>? values = null)
    {
        var state = window.WindowState == WindowState.Maximized ? "Maximized" : "Normal";
        var bounds = state == "Maximized" && window.RestoreBounds is { IsEmpty: false } restore
            ? restore
            : new Rect(window.Left, window.Top, window.Width, window.Height);
        var snapshot = new WindowSessionSnapshot
        {
            Window = name ?? "",
            Left = Finite(bounds.Left) ? bounds.Left : 0,
            Top = Finite(bounds.Top) ? bounds.Top : 0,
            Width = Finite(bounds.Width) ? bounds.Width : 0,
            Height = Finite(bounds.Height) ? bounds.Height : 0,
            State = state
        };
        if (values is null) return snapshot;
        foreach (var (key, value) in values)
        {
            if (string.IsNullOrWhiteSpace(key) || value is null) continue;
            try { snapshot.Values[key] = JsonSerializer.SerializeToElement(value, JsonOptions); }
            catch { }
        }
        return snapshot;
    }

    /// <summary>Deserializes a snapshot, returning null for empty or invalid JSON.</summary>
    public static WindowSessionSnapshot? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var snapshot = JsonSerializer.Deserialize<WindowSessionSnapshot>(json, JsonOptions);
            if (snapshot is null) return null;
            snapshot.Values ??= [];
            return snapshot;
        }
        catch { return null; }
    }

    /// <summary>Parses a snapshot and applies its bounds and state to the window.</summary>
    public static WindowSessionSnapshot? Apply(string? json, Window window, bool restoreBounds = true)
    {
        var snapshot = Parse(json);
        if (snapshot is not null && restoreBounds) snapshot.ApplyTo(window);
        return snapshot;
    }

    /// <summary>Applies the snapshot's bounds and state to the window.</summary>
    public static void ApplyTo(this WindowSessionSnapshot snapshot, Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (snapshot.Width > 0 && snapshot.Height > 0 && Finite(snapshot.Width) && Finite(snapshot.Height)
            && Finite(snapshot.Left) && Finite(snapshot.Top) && IsOnDesktop(snapshot.Left, snapshot.Top,
                Math.Max(snapshot.Width, 80), Math.Max(snapshot.Height, 60)))
        {
            var width = MinWidthFor(window, snapshot.Width);
            var height = MinHeightFor(window, snapshot.Height);
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = snapshot.Left;
            window.Top = snapshot.Top;
            window.Width = width;
            window.Height = height;
        }
        window.WindowState = string.Equals(snapshot.State, "Maximized", StringComparison.OrdinalIgnoreCase)
            ? WindowState.Maximized
            : WindowState.Normal;
    }

    /// <summary>Reads a typed value out of JSON without needing the window instance.</summary>
    public static T? Value<T>(string? json, string key, T? fallback = default)
    {
        var snapshot = Parse(json);
        return snapshot is null ? fallback : snapshot.Get(key, fallback);
    }

    static bool Finite(double value) => double.IsFinite(value);

    static double MinWidthFor(Window window, double width)
    {
        var minimum = double.IsFinite(window.MinWidth) && window.MinWidth > 0 ? window.MinWidth : 0;
        return Math.Max(width, minimum);
    }

    static double MinHeightFor(Window window, double height)
    {
        var minimum = double.IsFinite(window.MinHeight) && window.MinHeight > 0 ? window.MinHeight : 0;
        return Math.Max(height, minimum);
    }

    static bool IsOnDesktop(double left, double top, double width, double height)
    {
        var area = new Rect(
            SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            Math.Max(1, SystemParameters.VirtualScreenWidth), Math.Max(1, SystemParameters.VirtualScreenHeight));
        if (!area.IntersectsWith(new Rect(left, top, width, height))) return false;
        // At least a strip of the title bar must be inside the desktop, or the window could never
        // be dragged back into view on a different monitor layout.
        var title = new Rect(left, top, Math.Max(80, width), 40);
        return area.IntersectsWith(title);
    }
}
