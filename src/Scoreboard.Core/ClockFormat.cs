namespace Scoreboard.Core;

public static class ClockFormat
{
    /// <summary>Formats seconds as MM:SS with minutes unbounded.</summary>
    public static string Format(int seconds)
    {
        var clamped = Math.Max(0, seconds);
        return $"{clamped / 60:00}:{clamped % 60:00}";
    }

    /// <summary>
    /// Formats a clock that may be past zero: a negative value keeps its minus sign (-00:10), so an
    /// overrun count-down clock reads as the time it has run over instead of stopping at 0:00.
    /// </summary>
    public static string FormatSigned(int seconds)
    {
        if (seconds >= 0) return Format(seconds);
        var magnitude = (long)Math.Abs((long)seconds);
        return $"-{magnitude / 60:00}:{magnitude % 60:00}";
    }

    /// <summary>
    /// Parses a real-world time of day: "4:30 pm", "4:30pm", "4:22:05 pm", "16:30" or "4 pm".
    /// The result is seconds since midnight, 0 through 86399.
    /// </summary>
    public static bool TryParseTimeOfDay(string? text, out int seconds)
    {
        seconds = 0;
        var value = (text ?? "").Trim().ToLowerInvariant();
        if (value.Length == 0) return false;
        var afternoon = false;
        var hasMeridiem = false;
        if (value.EndsWith("am", StringComparison.Ordinal))
        {
            hasMeridiem = true;
            value = value[..^2].Trim();
        }
        else if (value.EndsWith("pm", StringComparison.Ordinal))
        {
            hasMeridiem = true;
            afternoon = true;
            value = value[..^2].Trim();
        }
        else if (value.EndsWith("a", StringComparison.Ordinal))
        {
            hasMeridiem = true;
            value = value[..^1].Trim();
        }
        else if (value.EndsWith("p", StringComparison.Ordinal))
        {
            hasMeridiem = true;
            afternoon = true;
            value = value[..^1].Trim();
        }
        var parts = value.Split(':', StringSplitOptions.TrimEntries);
        if (parts.Length is < 1 or > 3) return false;
        if (!int.TryParse(parts[0], out var hour)) return false;
        var minute = 0;
        var second = 0;
        if (parts.Length > 1 && !int.TryParse(parts[1], out minute)) return false;
        if (parts.Length > 2 && !int.TryParse(parts[2], out second)) return false;
        if (hasMeridiem)
        {
            if (hour is < 1 or > 12) return false;
            if (afternoon && hour < 12) hour += 12;
            if (!afternoon && hour == 12) hour = 0;
        }
        if (hour is < 0 or > 23 || minute is < 0 or > 59 || second is < 0 or > 59) return false;
        seconds = hour * 3600 + minute * 60 + second;
        return true;
    }

    /// <summary>Prints seconds since midnight as a readable time of day, e.g. "4:30 PM".</summary>
    public static string FormatTimeOfDay(int seconds)
    {
        var clamped = Math.Clamp(seconds, 0, 86399);
        var time = DateTime.Today.AddSeconds(clamped);
        return time.ToString(clamped % 60 == 0 ? "h:mm tt" : "h:mm:ss tt",
            System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Parses "MM:SS", "M:SS", a signed "-MM:SS" or a whole number of seconds.</summary>
    public static bool TryParse(string text, out int seconds)
    {
        seconds = 0;
        var value = (text ?? "").Trim();
        if (value.Length == 0) return false;
        var negative = false;
        if (value[0] is '-' or '−')
        {
            negative = true;
            value = value[1..].Trim();
            if (value.Length == 0) return false;
        }
        if (value.Contains(':'))
        {
            var parts = value.Split(':');
            if (parts.Length != 2) return false;
            if (!int.TryParse(parts[0], out var minutes) || !int.TryParse(parts[1], out var secs)) return false;
            if (minutes < 0 || secs is < 0 or > 59) return false;
            seconds = (negative ? -1 : 1) * (minutes * 60 + secs);
            return true;
        }
        if (!int.TryParse(value, out var total) || total < 0) return false;
        seconds = negative ? -total : total;
        return true;
    }
}
