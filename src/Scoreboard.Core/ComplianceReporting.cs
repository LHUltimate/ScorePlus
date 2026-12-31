using System.Text;
using System.Text.Json.Serialization;

namespace Scoreboard.Core;

/// <summary>Kind of content control that stops material from going to a surface.</summary>
public enum ContentControlKind
{
    /// <summary>Temporarily hold material that matches the scope.</summary>
    Hold,
    /// <summary>Blackout: the matched surface must show nothing but the fallback.</summary>
    Blackout
}

/// <summary>One active or released content hold/blackout.</summary>
public sealed class ContentHold
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public ContentControlKind Kind { get; set; }
    public string Scope { get; set; } = "All";
    public string Reason { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? Until { get; set; }
    public bool Active { get; set; } = true;
    public DateTimeOffset? ReleasedAt { get; set; }

    public bool IsActive(DateTimeOffset now) => Active && (Until is null || Until.Value > now);

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        else Id = Id.Trim();
        if (!Enum.IsDefined(Kind)) Kind = ContentControlKind.Hold;
        Scope = (Scope ?? "").Trim();
        if (Scope.Length == 0) Scope = "All";
        if (Scope.Length > 160) Scope = Scope[..160];
        Reason = (Reason ?? "").Trim();
        if (Reason.Length > 500) Reason = Reason[..500];
        CreatedBy = (CreatedBy ?? "").Trim();
        if (CreatedAt == default) CreatedAt = DateTimeOffset.Now;
        if (Until is { } until && until <= CreatedAt && Active) Until = null;
        if (!Active && ReleasedAt is null) ReleasedAt = CreatedAt;
    }

    public ContentHold Copy()
    {
        Normalize();
        return new ContentHold
        {
            Id = Id, Kind = Kind, Scope = Scope, Reason = Reason, CreatedBy = CreatedBy,
            CreatedAt = CreatedAt, Until = Until, Active = Active, ReleasedAt = ReleasedAt
        };
    }

    public override string ToString() => $"{Kind} · {Scope} · {(Active ? "active" : "released")} · {Reason}";
}

/// <summary>One entry in the operations incident log.</summary>
public sealed class IncidentEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Kind { get; set; } = "Alert";
    public string Severity { get; set; } = "Info";
    public string Detail { get; set; } = "";
    public string Machine { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset At { get; set; } = DateTimeOffset.Now;
    public string Status { get; set; } = "Open";
    public string Resolution { get; set; } = "";
    public DateTimeOffset? ResolvedAt { get; set; }

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        else Id = Id.Trim();
        Kind = Clean(Kind, "Alert", 60);
        Severity = Clean(Severity, "Info", 20);
        Severity = Severity.Equals("warning", StringComparison.OrdinalIgnoreCase) ? "Warning"
            : Severity.Equals("critical", StringComparison.OrdinalIgnoreCase) ? "Critical"
            : Severity.Equals("info", StringComparison.OrdinalIgnoreCase) ? "Info"
            : "Info";
        Detail = Clean(Detail, "", 1000);
        Machine = Clean(Machine, "", 120);
        CreatedBy = Clean(CreatedBy, "", 120);
        At = At == default ? DateTimeOffset.Now : At;
        Status = Clean(Status, "Open", 20);
        Status = Status.Equals("resolved", StringComparison.OrdinalIgnoreCase) ? "Resolved"
            : Status.Equals("closed", StringComparison.OrdinalIgnoreCase) ? "Closed"
            : "Open";
        Resolution = Clean(Resolution, "", 1000);
        if (Status != "Open" && ResolvedAt is null) ResolvedAt = At;
    }

    static string Clean(string? value, string fallback, int cap)
    {
        var text = (value ?? "").Trim();
        if (text.Length == 0) text = fallback;
        return text.Length > cap ? text[..cap] : text;
    }

    public IncidentEntry Copy()
    {
        Normalize();
        return new IncidentEntry
        {
            Id = Id, Kind = Kind, Severity = Severity, Detail = Detail, Machine = Machine,
            CreatedBy = CreatedBy, At = At, Status = Status, Resolution = Resolution, ResolvedAt = ResolvedAt
        };
    }

    public override string ToString() => $"{At:HH:mm:ss} · {Severity} · {Kind} · {Detail} · {Status}";
}

/// <summary>A generated post-game operations report, kept with the show's compliance state.</summary>
public sealed class OperationsReport
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public string LeagueProfile { get; set; } = "Generic";
    public DateTimeOffset GeneratedAt { get; set; } = DateTimeOffset.Now;
    public string GeneratedBy { get; set; } = "";
    public int Plays { get; set; }
    public int Cutups { get; set; }
    public int Publishes { get; set; }
    public int ActiveControls { get; set; }
    public int Incidents { get; set; }
    public int OpenIncidents { get; set; }
    public List<string> Sections { get; set; } = [];
    public string Summary { get; set; } = "";
    public string Html { get; set; } = "";

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        else Id = Id.Trim();
        GameId = (GameId ?? "").Trim();
        GameName = (GameName ?? "").Trim();
        LeagueProfile = LeagueRuleProfiles.NormalizeProfile(LeagueProfile);
        if (GeneratedAt == default) GeneratedAt = DateTimeOffset.Now;
        GeneratedBy = (GeneratedBy ?? "").Trim();
        Plays = Math.Max(0, Plays);
        Cutups = Math.Max(0, Cutups);
        Publishes = Math.Max(0, Publishes);
        ActiveControls = Math.Max(0, ActiveControls);
        Incidents = Math.Max(0, Incidents);
        OpenIncidents = Math.Max(0, OpenIncidents);
        Sections ??= [];
        Sections = Sections.Where(line => !string.IsNullOrWhiteSpace(line)).Select(line => line.Trim()).Take(100).ToList();
        Summary = (Summary ?? "").Trim();
        Html ??= "";
    }

    public override string ToString() => Summary;
}

/// <summary>Stage 3 compliance state: league profile, content holds/blackouts, incident log and reports.</summary>
public sealed class ComplianceReportingState
{
    public string LeagueProfile { get; set; } = "Generic";
    public List<ContentHold> Controls { get; set; } = [];
    public List<IncidentEntry> Incidents { get; set; } = [];
    public List<OperationsReport> Reports { get; set; } = [];
    [JsonIgnore] public string LastError { get; set; } = "";

    [JsonIgnore]
    public string Summary
    {
        get
        {
            var now = DateTimeOffset.Now;
            var active = Controls.Count(control => control is not null && control.IsActive(now));
            var open = Incidents.Count(incident => incident is not null
                && !string.Equals(incident.Status, "Resolved", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(incident.Status, "Closed", StringComparison.OrdinalIgnoreCase));
            return $"{LeagueProfile} · {active} active control{(active == 1 ? "" : "s")} · {open} open incident{(open == 1 ? "" : "s")} · {Reports.Count} report{(Reports.Count == 1 ? "" : "s")}";
        }
    }

    public void Normalize()
    {
        LeagueProfile = LeagueRuleProfiles.NormalizeProfile(LeagueProfile);
        Controls ??= [];
        Controls = Controls.Where(control => control is not null).Take(128).Select(control =>
        {
            control.Normalize();
            return control;
        }).ToList();
        Incidents ??= [];
        Incidents = Incidents.Where(incident => incident is not null).Take(1000).Select(incident =>
        {
            incident.Normalize();
            return incident;
        }).OrderByDescending(incident => incident.At).ToList();
        Reports ??= [];
        Reports = Reports.Where(report => report is not null).Take(100).Select(report =>
        {
            report.Normalize();
            return report;
        }).ToList();
        LastError = "";
    }

    public ContentHold AddControl(ContentControlKind kind, string scope, string reason, string by,
        DateTimeOffset now, DateTimeOffset? until = null)
    {
        var control = new ContentHold
        {
            Kind = Enum.IsDefined(kind) ? kind : ContentControlKind.Hold,
            Scope = scope, Reason = reason, CreatedBy = by,
            CreatedAt = now == default ? DateTimeOffset.Now : now,
            Until = until, Active = true
        };
        control.Normalize();
        if (Controls.Count >= 128) Controls.RemoveRange(0, Controls.Count - 127);
        Controls.Add(control);
        return control;
    }

    public bool ReleaseControl(string id, DateTimeOffset now)
    {
        var key = (id ?? "").Trim();
        var control = Controls.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, key, StringComparison.OrdinalIgnoreCase));
        if (control is null) return false;
        control.Active = false;
        control.ReleasedAt = now == default ? DateTimeOffset.Now : now;
        return true;
    }

    /// <summary>All active controls, or only those that hold the chosen target (for example
    /// <c>Display:main</c>, <c>Channel:ribbon</c> or <c>Sponsor:Acme</c>).</summary>
    public List<ContentHold> ActiveControls(DateTimeOffset now, string? target = null)
    {
        var wanted = (target ?? "").Trim();
        return Controls.Where(control => control is not null && control.IsActive(now))
            .Where(control => wanted.Length == 0
                || string.Equals(control.Scope, "All", StringComparison.OrdinalIgnoreCase)
                || string.Equals(control.Scope, wanted, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public bool IsHeld(string target, DateTimeOffset now) => ActiveControls(now, target).Count > 0;

    public IncidentEntry LogIncident(string kind, string severity, string detail, string machine,
        string by, DateTimeOffset now)
    {
        var incident = new IncidentEntry
        {
            Kind = kind, Severity = severity, Detail = detail, Machine = machine, CreatedBy = by,
            At = now == default ? DateTimeOffset.Now : now, Status = "Open"
        };
        incident.Normalize();
        Incidents.Insert(0, incident);
        if (Incidents.Count > 1000) Incidents.RemoveRange(1000, Incidents.Count - 1000);
        return incident;
    }

    public bool ResolveIncident(string id, string resolution, DateTimeOffset now)
    {
        var key = (id ?? "").Trim();
        var incident = Incidents.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, key, StringComparison.OrdinalIgnoreCase));
        if (incident is null) return false;
        incident.Status = "Resolved";
        incident.Resolution = (resolution ?? "").Trim();
        if (incident.Resolution.Length > 1000) incident.Resolution = incident.Resolution[..1000];
        incident.ResolvedAt = now == default ? DateTimeOffset.Now : now;
        return true;
    }

    public OperationsReport BuildReport(string gameId, string gameName, ReviewLibraryDocument? library,
        VenueState? venue, HouseState? house, string generatedBy, DateTimeOffset now)
    {
        Normalize();
        if (now == default) now = DateTimeOffset.Now;
        library?.Normalize();
        var report = new OperationsReport
        {
            GameId = (gameId ?? "").Trim(),
            GameName = (gameName ?? "").Trim(),
            LeagueProfile = LeagueProfile,
            GeneratedAt = now,
            GeneratedBy = (generatedBy ?? "").Trim(),
            Plays = library?.Plays.Count ?? 0,
            Cutups = library?.Cutups.Count ?? 0,
            Publishes = library?.Publishes.Count ?? 0
        };
        var active = ActiveControls(now);
        report.ActiveControls = active.Count;
        report.Incidents = Incidents.Count;
        report.OpenIncidents = Incidents.Count(incident =>
            !string.Equals(incident.Status, "Resolved", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(incident.Status, "Closed", StringComparison.OrdinalIgnoreCase));
        var sections = report.Sections;
        sections.Add($"League profile: {LeagueProfile}");
        var safety = venue?.Safety;
        if (safety is not null)
        {
            var required = safety.Checklist.Where(item => item is not null && item.Required).ToList();
            var checkedRequired = required.Count(item => item.Checked);
            sections.Add($"League checklist: {checkedRequired}/{required.Count} required rules checked"
                + (safety.RequireChecklist ? " · go-live gate ON" : " · go-live gate off"));
            var uncheckedRules = required.Where(item => !item.Checked).Select(item => item.Title).ToList();
            if (uncheckedRules.Count > 0) sections.Add("Unchecked rules: " + string.Join("; ", uncheckedRules));
        }
        else
        {
            sections.Add("League checklist: venue state not attached");
        }
        if (active.Count == 0)
            sections.Add("Content controls: none active");
        else
            sections.Add("Content controls: " + string.Join(" | ", active.Select(control =>
                $"{control.Kind} · {control.Scope}{(string.IsNullOrWhiteSpace(control.Reason) ? "" : " · " + control.Reason)}")));
        sections.Add($"Incidents: {report.Incidents} total · {report.OpenIncidents} open");
        foreach (var incident in Incidents.Take(20))
            sections.Add($"Incident: {incident.Severity} · {incident.Kind} · {incident.Detail} · {incident.Status}"
                + (string.IsNullOrWhiteSpace(incident.Resolution) ? "" : " · " + incident.Resolution));
        sections.Add(house?.Retention is { } retention
            ? "Retention: " + retention.Summary
            : "Retention: no policy attached");
        sections.Add($"Review library: {report.Plays} play{(report.Plays == 1 ? "" : "s")} · {report.Cutups} cutup{(report.Cutups == 1 ? "" : "s")} · {report.Publishes} publish{(report.Publishes == 1 ? "" : "es")}");
        report.Summary = $"{LeagueProfile} · {report.Plays} plays · {report.Cutups} cutups · {report.Publishes} publishes"
            + $" · {report.ActiveControls} active control{(report.ActiveControls == 1 ? "" : "s")}"
            + $" · {report.OpenIncidents} open incident{(report.OpenIncidents == 1 ? "" : "s")}";
        report.Html = RenderHtml(report);
        report.Normalize();
        Reports.Insert(0, report);
        if (Reports.Count > 100) Reports.RemoveRange(100, Reports.Count - 100);
        LastError = "";
        return report;
    }

    /// <summary>Printable standalone HTML report. Text is escaped, so operator notes cannot break
    /// the page.</summary>
    public static string RenderHtml(OperationsReport report)
    {
        report ??= new OperationsReport();
        report.Normalize();
        var title = string.IsNullOrWhiteSpace(report.GameName) ? "Operations report" : report.GameName + " · operations report";
        var builder = new StringBuilder();
        builder.AppendLine("<!doctype html>");
        builder.AppendLine("<html lang=\"en\"><head><meta charset=\"utf-8\">");
        builder.AppendLine($"<title>{Escape(title)}</title>");
        builder.AppendLine("<style>");
        builder.AppendLine("body{font-family:'Segoe UI',Arial,sans-serif;margin:28px;color:#111;background:#fff;line-height:1.45}");
        builder.AppendLine("h1{font-size:22px;margin:0 0 4px}h2{font-size:15px;margin:22px 0 6px}");
        builder.AppendLine(".meta{color:#555;font-size:12px;margin-bottom:16px}");
        builder.AppendLine("table{border-collapse:collapse;width:100%;max-width:820px;margin:8px 0 16px}");
        builder.AppendLine("td,th{border:1px solid #c9d0d8;padding:6px 9px;text-align:left;font-size:13px}");
        builder.AppendLine("th{background:#f2f5f8;width:34%}");
        builder.AppendLine("ul{margin:6px 0 0 18px;padding:0}li{font-size:13px;margin:3px 0}");
        builder.AppendLine("</style></head><body>");
        builder.AppendLine($"<h1>{Escape(title)}</h1>");
        builder.AppendLine($"<div class=\"meta\">{Escape(report.LeagueProfile)} · generated {Escape(report.GeneratedAt.ToString("yyyy-MM-dd HH:mm:ss"))}"
            + (report.GeneratedBy.Length > 0 ? $" · by {Escape(report.GeneratedBy)}" : "") + "</div>");
        builder.AppendLine("<table>");
        builder.AppendLine($"<tr><th>Game</th><td>{Escape(report.GameName)}{(report.GameId.Length > 0 ? $" ({Escape(report.GameId)})" : "")}</td></tr>");
        builder.AppendLine($"<tr><th>League profile</th><td>{Escape(report.LeagueProfile)}</td></tr>");
        builder.AppendLine($"<tr><th>Plays</th><td>{report.Plays}</td></tr>");
        builder.AppendLine($"<tr><th>Cutups</th><td>{report.Cutups}</td></tr>");
        builder.AppendLine($"<tr><th>Publishes</th><td>{report.Publishes}</td></tr>");
        builder.AppendLine($"<tr><th>Active controls</th><td>{report.ActiveControls}</td></tr>");
        builder.AppendLine($"<tr><th>Incidents</th><td>{report.Incidents} total · {report.OpenIncidents} open</td></tr>");
        builder.AppendLine("</table>");
        builder.AppendLine("<h2>Details</h2><ul>");
        foreach (var section in report.Sections)
            builder.AppendLine($"<li>{Escape(section)}</li>");
        builder.AppendLine("</ul></body></html>");
        return builder.ToString();
    }

    static string Escape(string? text) => System.Net.WebUtility.HtmlEncode(text ?? "");

    public string? SaveReport(OperationsReport report, string folder)
    {
        if (report is null) return null;
        var directory = (folder ?? "").Trim();
        if (directory.Length == 0) directory = AppPaths.Combine("reports");
        try
        {
            Directory.CreateDirectory(directory);
            if (string.IsNullOrWhiteSpace(report.Html)) report.Html = RenderHtml(report);
            var name = $"ops-report-{report.GeneratedAt:yyyyMMdd-HHmmss}.html";
            var path = Path.Combine(directory, name);
            var suffix = 1;
            while (File.Exists(path))
            {
                path = Path.Combine(directory, $"ops-report-{report.GeneratedAt:yyyyMMdd-HHmmss}-{suffix++}.html");
            }
            File.WriteAllText(path, report.Html, new UTF8Encoding(false));
            LastError = "";
            return path;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return null;
        }
    }
}
