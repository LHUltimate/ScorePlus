using System.Globalization;
using System.Text.RegularExpressions;

namespace Scoreboard.Core;

/// <summary>Result of checking one overlay value against its validation rule and source age.</summary>
public enum OverlayValidation { Ok, Missing, Stale, Invalid, OutOfRange }

/// <summary>Where an overlay value comes from: tracking, scoreboard or league data.</summary>
public sealed class OverlaySource
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "Tracking";
    public string Location { get; set; } = "";
    public int RefreshSeconds { get; set; } = 5;
    public int StaleAfterSeconds { get; set; } = 30;
    public bool Enabled { get; set; } = true;
    public DateTimeOffset? LastUpdatedAt { get; set; }

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        else Id = Id.Trim();
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = "Source";
        if (Name.Length > 80) Name = Name[..80];
        Kind = (Kind ?? "").Trim();
        if (Kind.Length == 0) Kind = "Tracking";
        if (Kind.Length > 40) Kind = Kind[..40];
        Location = (Location ?? "").Trim();
        if (Location.Length > 512) Location = Location[..512];
        RefreshSeconds = Math.Clamp(RefreshSeconds, 1, 3600);
        StaleAfterSeconds = Math.Clamp(StaleAfterSeconds, 1, 86400);
    }

    public OverlaySource Copy() => new()
    {
        Id = Id, Name = Name, Kind = Kind, Location = Location,
        RefreshSeconds = RefreshSeconds, StaleAfterSeconds = StaleAfterSeconds,
        Enabled = Enabled, LastUpdatedAt = LastUpdatedAt
    };

    public override string ToString() => $"{Name} · {Kind}";
}

/// <summary>One bound overlay field: a key, its last value, source, rule and source timestamp.</summary>
public sealed class OverlayField
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public string Value { get; set; } = "";
    public string SourceId { get; set; } = "";
    public string ValidationRule { get; set; } = "";
    public double Confidence { get; set; } = 1;
    public DateTimeOffset? SourceTimestamp { get; set; }
    public bool Enabled { get; set; } = true;

    public void Normalize()
    {
        Key = (Key ?? "").Trim();
        if (Key.Length > 80) Key = Key[..80];
        Label = (Label ?? "").Trim();
        if (Label.Length == 0) Label = Key;
        if (Label.Length > 80) Label = Label[..80];
        Value = (Value ?? "").Trim();
        if (Value.Length > 400) Value = Value[..400];
        SourceId = (SourceId ?? "").Trim();
        if (SourceId.Length > 80) SourceId = SourceId[..80];
        ValidationRule = (ValidationRule ?? "").Trim();
        if (ValidationRule.Length > 200) ValidationRule = ValidationRule[..200];
        Confidence = double.IsFinite(Confidence) ? Math.Clamp(Confidence, 0, 1) : 1;
        if (SourceTimestamp == default) SourceTimestamp = null;
    }

    public OverlayField Copy() => new()
    {
        Key = Key, Label = Label, Value = Value, SourceId = SourceId,
        ValidationRule = ValidationRule, Confidence = Confidence,
        SourceTimestamp = SourceTimestamp, Enabled = Enabled
    };

    public string ConfidenceLabel => Confidence >= 0.8 ? "HIGH" : Confidence >= 0.5 ? "MEDIUM" : "LOW";

    public override string ToString() => $"{Key} = {Value}";
}

/// <summary>The evaluated state of one overlay field at a chosen moment.</summary>
public sealed class OverlayReading
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public string Value { get; set; } = "";
    public OverlayValidation State { get; set; } = OverlayValidation.Missing;
    public string Message { get; set; } = "";
    public double Confidence { get; set; }
    public DateTimeOffset? SourceTimestamp { get; set; }
    public string SourceName { get; set; } = "";

    public string ConfidenceLabel => Confidence >= 0.8 ? "HIGH" : Confidence >= 0.5 ? "MEDIUM" : "LOW";

    public string StateLabel => State.ToString().ToUpperInvariant();

    public string Indicator => DataOverlayEngine.FormatIndicator(this);

    public override string ToString()
    {
        var value = State is OverlayValidation.Ok or OverlayValidation.Stale ? Value : StateLabel;
        var source = string.IsNullOrWhiteSpace(SourceName) ? "" : $" · {SourceName}";
        return $"{Label} ({Key}): {value} · {Indicator}{source}"
            + (Message.Length > 0 ? $" · {Message}" : "");
    }
}

/// <summary>
/// Stage 3 data overlay engine: ingests tracking, scoreboard and league readings, validates them,
/// keeps the source timestamp and confidence, and replaces {{DATA:key}} / {{DATA_CONFIDENCE}}
/// tokens on layouts with an on-screen confidence indicator.
/// </summary>
public sealed class DataOverlayEngine
{
    static readonly Regex ConfidenceToken = new(@"\{\{DATA_CONFIDENCE(?::(?<key>[^}]+))?\}\}",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex DataToken = new(@"\{\{DATA:(?<key>[^}]+)\}\}",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public List<OverlaySource> Sources { get; set; } = [];
    public List<OverlayField> Fields { get; set; } = [];

    /// <summary>The live overlay used by layout token binding. Set by the desk; tests may set it too.</summary>
    public static DataOverlayEngine? Active { get; set; }

    public void Normalize()
    {
        Sources ??= [];
        Fields ??= [];
        var sourceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sourceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sources = new List<OverlaySource>();
        foreach (var source in Sources.Where(item => item is not null).Take(128))
        {
            source.Normalize();
            if (!sourceIds.Add(source.Id)) source.Id = Guid.NewGuid().ToString("N");
            if (!sourceNames.Add(source.Name)) source.Name = $"{source.Name} {sources.Count + 1}";
            sources.Add(source);
        }
        Sources = sources;
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fields = new List<OverlayField>();
        foreach (var field in Fields.Where(item => item is not null).Take(512))
        {
            field.Normalize();
            if (field.Key.Length == 0 || !keys.Add(field.Key)) continue;
            fields.Add(field);
        }
        Fields = fields;
    }

    public OverlaySource EnsureSource(string name, string kind, string location = "", string? id = null)
    {
        Sources ??= [];
        var cleanId = (id ?? "").Trim();
        var cleanName = (name ?? "").Trim();
        var existing = Sources.FirstOrDefault(source =>
            (cleanId.Length > 0 && string.Equals(source.Id, cleanId, StringComparison.OrdinalIgnoreCase))
            || (cleanName.Length > 0 && string.Equals(source.Name, cleanName, StringComparison.OrdinalIgnoreCase)));
        if (existing is not null)
        {
            if (kind.Length > 0) existing.Kind = kind.Trim();
            if (!string.IsNullOrWhiteSpace(location)) existing.Location = location.Trim();
            return existing;
        }
        var created = new OverlaySource
        {
            Id = cleanId.Length > 0 ? cleanId : Guid.NewGuid().ToString("N"),
            Name = cleanName.Length > 0 ? cleanName : "Source",
            Kind = string.IsNullOrWhiteSpace(kind) ? "Tracking" : kind.Trim(),
            Location = (location ?? "").Trim()
        };
        created.Normalize();
        Sources.Add(created);
        return created;
    }

    public OverlaySource? FindSource(string? idOrName)
    {
        var key = (idOrName ?? "").Trim();
        if (key.Length == 0) return null;
        return Sources.FirstOrDefault(source =>
            string.Equals(source.Id, key, StringComparison.OrdinalIgnoreCase)
            || string.Equals(source.Name, key, StringComparison.OrdinalIgnoreCase));
    }

    public OverlayField SetField(string key, string label, string value, string sourceId,
        DateTimeOffset? sourceAt, double? confidence = null, string rule = "")
    {
        Fields ??= [];
        var cleanKey = (key ?? "").Trim();
        var field = Fields.FirstOrDefault(item => string.Equals(item.Key, cleanKey, StringComparison.OrdinalIgnoreCase));
        if (field is null)
        {
            field = new OverlayField { Key = cleanKey };
            Fields.Add(field);
        }
        field.Label = string.IsNullOrWhiteSpace(label) ? cleanKey : label.Trim();
        field.Value = (value ?? "").Trim();
        field.SourceId = (sourceId ?? "").Trim();
        field.SourceTimestamp = sourceAt;
        field.ValidationRule = (rule ?? "").Trim();
        var source = FindSource(field.SourceId);
        var staleAfter = source?.StaleAfterSeconds ?? 30;
        field.Confidence = confidence is double given
            ? double.IsFinite(given) ? Math.Clamp(given, 0, 1) : 1
            : ComputeConfidence(sourceAt, DateTimeOffset.Now, staleAfter, 1);
        field.Enabled = true;
        field.Normalize();
        return field;
    }

    public int Ingest(string sourceName, string kind, IEnumerable<KeyValuePair<string, string>> readings, DateTimeOffset at)
    {
        var source = EnsureSource(sourceName, string.IsNullOrWhiteSpace(kind) ? "Tracking" : kind);
        source.LastUpdatedAt = at;
        var count = 0;
        foreach (var pair in readings ?? [])
        {
            var key = (pair.Key ?? "").Trim();
            if (key.Length == 0) continue;
            var field = Fields.FirstOrDefault(item => string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase));
            if (field is null)
            {
                field = new OverlayField { Key = key, Label = key };
                Fields.Add(field);
            }
            if (string.IsNullOrWhiteSpace(field.Label)) field.Label = key;
            field.Value = (pair.Value ?? "").Trim();
            field.SourceId = source.Id;
            field.SourceTimestamp = at;
            field.Confidence = ComputeConfidence(at, at, source.StaleAfterSeconds, 1);
            count++;
        }
        return count;
    }

    public OverlayReading Read(string key, DateTimeOffset now)
    {
        var cleanKey = (key ?? "").Trim();
        var field = Fields.FirstOrDefault(item => string.Equals(item.Key, cleanKey, StringComparison.OrdinalIgnoreCase));
        if (field is null)
            return new OverlayReading { Key = cleanKey, Label = cleanKey, State = OverlayValidation.Missing, Message = "no such field" };
        return ReadField(field, now);
    }

    public List<OverlayReading> Evaluate(DateTimeOffset now)
    {
        var readings = new List<OverlayReading>();
        foreach (var field in Fields.Where(item => item is not null && item.Enabled))
            readings.Add(ReadField(field, now));
        return readings;
    }

    OverlayReading ReadField(OverlayField field, DateTimeOffset now)
    {
        var reading = new OverlayReading
        {
            Key = field.Key, Label = field.Label, Value = field.Value,
            SourceTimestamp = field.SourceTimestamp
        };
        if (!field.Enabled)
        {
            reading.State = OverlayValidation.Missing;
            reading.Message = "field disabled";
            return reading;
        }
        var source = FindSource(field.SourceId);
        reading.SourceName = source?.Name ?? "";
        if (source is null && field.SourceId.Length > 0)
        {
            reading.State = OverlayValidation.Missing;
            reading.Message = "source not found";
            return reading;
        }
        if (source is not null && !source.Enabled)
        {
            reading.State = OverlayValidation.Missing;
            reading.Message = "source paused";
            return reading;
        }
        if (field.SourceTimestamp is null)
        {
            reading.State = OverlayValidation.Missing;
            reading.Message = "no source timestamp";
            return reading;
        }
        var staleAfter = source?.StaleAfterSeconds ?? 30;
        var age = Math.Max(0, (now - field.SourceTimestamp.Value).TotalSeconds);
        var baseConfidence = field.Confidence <= 0 ? 1 : Math.Clamp(field.Confidence, 0, 1);
        reading.Confidence = ComputeConfidence(field.SourceTimestamp, now, staleAfter, baseConfidence);
        var validation = Validate(field.ValidationRule, field.Value, out var message);
        if (validation != OverlayValidation.Ok)
        {
            reading.State = validation;
            reading.Message = message;
            return reading;
        }
        if (age > staleAfter)
        {
            reading.State = OverlayValidation.Stale;
            reading.Message = $"stale {age:0}s (limit {staleAfter}s)";
            return reading;
        }
        reading.State = OverlayValidation.Ok;
        return reading;
    }

    public static OverlayValidation Validate(string rule, string value, out string message)
    {
        message = "";
        var cleanRule = (rule ?? "").Trim();
        var text = (value ?? "").Trim();
        if (cleanRule.Length == 0 || cleanRule.Equals("any", StringComparison.OrdinalIgnoreCase))
            return OverlayValidation.Ok;
        if (cleanRule.Equals("nonempty", StringComparison.OrdinalIgnoreCase))
        {
            if (text.Length > 0) return OverlayValidation.Ok;
            message = "value is empty";
            return OverlayValidation.Invalid;
        }
        if (cleanRule.Equals("number", StringComparison.OrdinalIgnoreCase))
        {
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number))
                return OverlayValidation.Ok;
            message = "not a number";
            return OverlayValidation.Invalid;
        }
        if (cleanRule.Equals("integer", StringComparison.OrdinalIgnoreCase))
        {
            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                return OverlayValidation.Ok;
            message = "not an integer";
            return OverlayValidation.Invalid;
        }
        if (cleanRule.StartsWith("range:", StringComparison.OrdinalIgnoreCase))
        {
            var tail = cleanRule[6..];
            var split = tail.Split(':');
            if (split.Length == 2
                && double.TryParse(split[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var min)
                && double.TryParse(split[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var max)
                && double.IsFinite(min) && double.IsFinite(max))
            {
                if (max < min) (min, max) = (max, min);
                if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
                {
                    message = $"not a number (range {min:0.##}–{max:0.##})";
                    return OverlayValidation.Invalid;
                }
                if (number < min || number > max)
                {
                    message = $"{number:0.##} outside range {min:0.##}–{max:0.##}";
                    return OverlayValidation.OutOfRange;
                }
                return OverlayValidation.Ok;
            }
            message = "range rule must be range:min:max";
            return OverlayValidation.Invalid;
        }
        if (cleanRule.Equals("bool", StringComparison.OrdinalIgnoreCase))
        {
            if (text is "true" or "false" or "1" or "0" or "yes" or "no" or "True" or "False" or "TRUE" or "FALSE"
                || text.Equals("yes", StringComparison.OrdinalIgnoreCase) || text.Equals("no", StringComparison.OrdinalIgnoreCase))
                return OverlayValidation.Ok;
            message = "not a true/false value";
            return OverlayValidation.Invalid;
        }
        if (cleanRule.StartsWith("regex:", StringComparison.OrdinalIgnoreCase))
        {
            var pattern = cleanRule[6..];
            if (pattern.Length == 0)
            {
                message = "regex rule is empty";
                return OverlayValidation.Invalid;
            }
            try
            {
                if (Regex.IsMatch(text, pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250)))
                    return OverlayValidation.Ok;
                message = "does not match the rule pattern";
                return OverlayValidation.Invalid;
            }
            catch (ArgumentException)
            {
                message = "invalid regex pattern";
                return OverlayValidation.Invalid;
            }
            catch (RegexMatchTimeoutException)
            {
                message = "regex pattern timed out";
                return OverlayValidation.Invalid;
            }
        }
        message = $"unknown validation rule: {cleanRule}";
        return OverlayValidation.Invalid;
    }

    public static double ComputeConfidence(DateTimeOffset? sourceAt, DateTimeOffset now, int staleAfterSeconds, double baseConfidence = 1)
    {
        var baseValue = double.IsFinite(baseConfidence) ? Math.Clamp(baseConfidence, 0, 1) : 1;
        if (sourceAt is null) return baseValue * 0.5;
        var staleAfter = staleAfterSeconds <= 0 ? 30 : staleAfterSeconds;
        var age = Math.Max(0, (now - sourceAt.Value).TotalSeconds);
        if (age <= staleAfter) return baseValue;
        if (age >= staleAfter * 3.0) return baseValue * 0.25;
        var fraction = (age - staleAfter) / (staleAfter * 2.0);
        return baseValue * (1 - 0.75 * Math.Clamp(fraction, 0, 1));
    }

    public string Resolve(string template, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(template)) return template ?? "";
        var readings = Evaluate(now);
        OverlayReading? Lookup(string key) =>
            readings.FirstOrDefault(reading => string.Equals(reading.Key, key, StringComparison.OrdinalIgnoreCase))
            ?? (Fields.Any(field => string.Equals(field.Key, key, StringComparison.OrdinalIgnoreCase))
                ? Read(key, now) : null);
        var resolved = ConfidenceToken.Replace(template, match =>
        {
            var key = match.Groups["key"].Success ? match.Groups["key"].Value.Trim() : "";
            if (key.Length == 0)
            {
                if (readings.Count == 0) return "UNKNOWN";
                var lowest = readings.OrderBy(reading => reading.Confidence).First();
                return lowest.State is OverlayValidation.Ok or OverlayValidation.Stale
                    && readings.All(reading => reading.State is OverlayValidation.Ok or OverlayValidation.Stale)
                    ? FormatIndicator(lowest)
                    : FormatIndicator(readings.FirstOrDefault(reading => reading.State is not (OverlayValidation.Ok or OverlayValidation.Stale)) ?? lowest);
            }
            var reading = Lookup(key);
            return reading is null || reading.State == OverlayValidation.Missing ? "UNKNOWN" : FormatIndicator(reading);
        });
        return DataToken.Replace(resolved, match =>
        {
            var key = match.Groups["key"].Value.Trim();
            var reading = Lookup(key);
            return reading is not null && reading.State is OverlayValidation.Ok or OverlayValidation.Stale
                ? reading.Value
                : "";
        });
    }

    public static string ApplyTokens(string content)
    {
        if (string.IsNullOrEmpty(content)) return content ?? "";
        var engine = Active;
        if (engine is null || (!content.Contains("{{DATA", StringComparison.OrdinalIgnoreCase))) return content;
        return engine.Resolve(content, DateTimeOffset.Now);
    }

    public static string FormatIndicator(OverlayReading reading)
    {
        if (reading is null) return "○ MISSING";
        return reading.State switch
        {
            OverlayValidation.Ok => "● " + reading.ConfidenceLabel,
            OverlayValidation.Stale => "▲ STALE",
            OverlayValidation.Invalid => "■ INVALID",
            OverlayValidation.OutOfRange => "■ OUT OF RANGE",
            _ => "○ MISSING"
        };
    }

    public string Summary
    {
        get
        {
            var now = DateTimeOffset.Now;
            var readings = Evaluate(now);
            var ok = readings.Count(reading => reading.State == OverlayValidation.Ok);
            var stale = readings.Count(reading => reading.State == OverlayValidation.Stale);
            var bad = readings.Count(reading => reading.State is OverlayValidation.Invalid or OverlayValidation.OutOfRange);
            var missing = readings.Count(reading => reading.State == OverlayValidation.Missing);
            var low = readings.Count(reading => reading.State == OverlayValidation.Ok && reading.Confidence < 0.8);
            return $"{Sources.Count} source{(Sources.Count == 1 ? "" : "s")} · {Fields.Count} field{(Fields.Count == 1 ? "" : "s")} · "
                + $"{ok} OK · {stale} stale · {bad} invalid · {missing} missing"
                + (low > 0 ? $" · {low} below high confidence" : "");
        }
    }
}
