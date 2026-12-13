using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using HandoverLog.Auth;
using HandoverLog.Domain;
using HandoverLog.Handovers;
using HandoverLog.Suite;
using Microsoft.EntityFrameworkCore;

namespace HandoverLog.Data;

/// <summary>Per-person settings of the app: the user interface language and email notifications.</summary>
public sealed record ExportPrefs(string? Locale = null, bool? EmailNotifications = null);

/// <summary>A person of the export document, referred to from the data by <see cref="Ref"/>.</summary>
public sealed record ExportUser(string Ref, string Email, string Name, bool Active, ExportPrefs? Prefs = null);

/// <summary>The organisation's settings (the single settings row). The installation id is not exported: it belongs to the installation.</summary>
public sealed record ExportSettings(string OrganizationName, string TimeZoneId, int HandoverRetentionDays, int AuditRetentionDays);

public sealed record ExportWorkArea(int Id, Guid Uid, string Name, string? Description, bool IsActive);

public sealed record ExportTeam(
    int Id,
    Guid Uid,
    string Name,
    string? Description,
    string? TimeZoneId,
    bool IsActive,
    DateTime CreatedAt,
    List<string> Members,
    List<ExportWorkArea> WorkAreas);

public sealed record ExportTemplateSection(string Title, SectionKind Kind, string? Guidance, string? Items, bool Required);

public sealed record ExportTemplate(
    int Id,
    Guid Uid,
    string Name,
    string? Description,
    int? TeamId,
    bool IsActive,
    DateTime CreatedAt,
    List<ExportTemplateSection> Sections);

public sealed record ExportSection(string Title, SectionKind Kind, string? Guidance, bool Required, string? Text, string? Checklist);

public sealed record ExportActivity(string Text, bool IsDone, string? Note);

/// <summary>
/// A follow-up sent as a task to another app of the suite: the link to the task there and its status as last known.
/// When the status was last asked is not exported: the importing app asks again.
/// </summary>
public sealed record ExportFollowUpTask(
    string App,
    string AppName,
    string TaskId,
    string? TaskUrl,
    string Title,
    DateTime SentAt,
    string? SentBy,
    string? Status,
    DateTime? DoneAt,
    bool DoneApplied);

/// <param name="Id"></param>
/// <param name="Uid"></param>
/// <param name="Title"></param>
/// <param name="Detail"></param>
/// <param name="Assignee"></param>
/// <param name="DueDate"></param>
/// <param name="Priority"></param>
/// <param name="Status"></param>
/// <param name="CreatedAt"></param>
/// <param name="UpdatedAt"></param>
/// <param name="CompletedAt"></param>
/// <param name="CompletedBy"></param>
/// <param name="CompletionNote"></param>
/// <param name="Version"></param>
/// <param name="Tasks">The tasks it was sent as in other apps. Missing (null) in documents of versions before 0.4.0.</param>
public sealed record ExportFollowUp(
    int Id,
    Guid Uid,
    string Title,
    string? Detail,
    string? Assignee,
    DateOnly? DueDate,
    Priority Priority,
    FollowUpStatus Status,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? CompletedAt,
    string? CompletedBy,
    string? CompletionNote,
    int Version,
    List<ExportFollowUpTask>? Tasks = null);

public sealed record ExportAmendment(
    int Id,
    Guid Uid,
    string? Author,
    DateTime CreatedAt,
    string Reason,
    string Text,
    DateTime? AcknowledgedAt,
    string? AcknowledgedBy);

/// <summary>
/// A broken or missing item noted in a handover and reported to Equipment Checkout, with the links to the item and to
/// the report there. The reason of a failed report is not exported: the importing app tries again when asked.
/// </summary>
public sealed record ExportEquipmentProblem(
    int Id,
    Guid Uid,
    EquipmentProblemKind Kind,
    string? Note,
    bool TakeOutOfUse,
    string ItemId,
    string ItemTag,
    string ItemName,
    string? ItemUrl,
    string SourceTitle,
    string? ProblemRef,
    string? ProblemUrl,
    string? ItemStatus,
    string? ReportedBy,
    DateTime CreatedAt,
    DateTime? LinkedAt);

/// <param name="Id"></param>

/// <param name="Uid"></param>
/// <param name="TeamId"></param>
/// <param name="WorkAreaId"></param>
/// <param name="TemplateId"></param>
/// <param name="Title"></param>
/// <param name="ShiftLabel"></param>
/// <param name="ShiftStart"></param>
/// <param name="ShiftEnd"></param>
/// <param name="Priority"></param>
/// <param name="Status"></param>
/// <param name="Summary"></param>
/// <param name="Author"></param>
/// <param name="SourceName"></param>
/// <param name="SourceApp"></param>
/// <param name="SourceUrl"></param>
/// <param name="Recipient"></param>
/// <param name="CreatedAt"></param>
/// <param name="UpdatedAt"></param>
/// <param name="SubmittedAt"></param>
/// <param name="AcknowledgedAt"></param>
/// <param name="AcknowledgedBy"></param>
/// <param name="AcknowledgementNote"></param>
/// <param name="Version"></param>
/// <param name="Sections"></param>
/// <param name="Activities"></param>
/// <param name="FollowUps"></param>
/// <param name="Amendments"></param>/// <param name="EquipmentProblems">Missing (null) in documents of version 0.1.</param>
public sealed record ExportHandover(
    int Id,
    Guid Uid,
    int TeamId,
    int? WorkAreaId,
    int? TemplateId,
    string Title,
    string? ShiftLabel,
    DateTime ShiftStart,
    DateTime ShiftEnd,
    Priority Priority,
    HandoverStatus Status,
    string? Summary,
    string? Author,
    string? SourceName,
    string? SourceApp,
    string? SourceUrl,
    string? Recipient,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? SubmittedAt,
    DateTime? AcknowledgedAt,
    string? AcknowledgedBy,
    string? AcknowledgementNote,
    int Version,
    List<ExportSection> Sections,
    List<ExportActivity> Activities,
    List<ExportFollowUp> FollowUps,
    List<ExportAmendment> Amendments,
    List<ExportEquipmentProblem>? EquipmentProblems = null);

/// <summary>An entry of the audit trail. Entries get new ids on import, in the order of the document.</summary>
public sealed record ExportAuditEntry(DateTime At, string? Actor, string ActorName, string Action, int? HandoverId, string? Target, string? Detail);

/// <summary>The organisation's own content: the <c>data</c> of the export document.</summary>
public sealed record ExportData(
    ExportSettings Settings,
    List<ExportTeam> Teams,
    List<ExportTemplate> Templates,
    List<ExportHandover> Handovers,
    List<ExportAuditEntry> AuditTrail);

/// <summary>The export document of <c>GET /api/suite/export</c> (integration contract 1).</summary>
public sealed record ExportDocument(
    int Contract,
    string App,
    string Format,
    int FormatVersion,
    string AppVersion,
    string ExportedAt,
    List<ExportUser> Users,
    ExportData Data,
    Dictionary<string, int> Counts);

/// <summary>A validated document, ready to be written.</summary>
public sealed record ImportPlan(List<ExportUser> Users, ExportData Data);

/// <summary>
/// The result of an import: the records per kind and the people matched or created, or, when the app has data of
/// its own, what blocks the import (and nothing was written).
/// </summary>
public sealed record ImportOutcome(Dictionary<string, int> Imported, int UsersMatched, int UsersCreated, Dictionary<string, int> Blocking)
{
    public bool Succeeded => Blocking.Count == 0;
}

/// <summary>A document that cannot be imported, with the reason.</summary>
public sealed class InvalidDocumentException(string detail) : Exception(detail);

/// <summary>
/// Moving the organisation's data from one JSP-IT Business Suite installation to another: the export document of the
/// app's own content (teams and work areas, templates, handovers with their sections, activities, follow-ups,
/// amendments, equipment problems and the links of follow-ups sent as tasks, and the audit trail; no demo rows, passwords, security stamps, single sign-on subjects, API keys,
/// webhook endpoints or their secrets), and its import into an empty app in one transaction. Records keep their ids;
/// people are referred to by a reference in the document and matched by email address on import.
/// </summary>
public static class SuiteExportData
{
    public const string Format = "handover-log-suite-export";
    public const int FormatVersion = 1;

    /// <summary>
    /// The JSON of the document: camelCase names, enum values as camelCase strings, times as UTC ISO 8601, and strict
    /// types on reading.
    /// </summary>
    public static readonly JsonSerializerOptions Json = CreateJsonOptions();

    /// <summary>The app's version without the build metadata, e.g. 0.1.0.</summary>
    public static string AppVersion { get; } =
        (typeof(SuiteExportData).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0").Split('+')[0];

    /// <summary>
    /// The whole export document of the database. The same data gives the same document apart from <c>exportedAt</c>.
    /// The demo data is left out as if it had been removed (see <see cref="DemoData.RemoveAsync"/>).
    /// </summary>
    public static async Task<ExportDocument> ExportAsync(HandoverDbContext db, DateTimeOffset now, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        var users = await db.Users.AsNoTracking()
            .Where(u => !u.IsDemo
                || db.Handovers.Any(h => !h.IsDemo && (h.AuthorId == u.Id || h.RecipientId == u.Id || h.AcknowledgedById == u.Id))
                || db.Amendments.Any(a => !a.Handover.IsDemo && (a.AuthorId == u.Id || a.AcknowledgedById == u.Id))
                || db.FollowUps.Any(f => !f.Handover.IsDemo && (f.AssigneeId == u.Id || f.CompletedById == u.Id))
                || db.EquipmentProblems.Any(p => !p.IsDemo && !p.Handover.IsDemo && p.ReportedById == u.Id)
                || db.FollowUpTasks.Any(t => !t.FollowUp.Handover.IsDemo && t.SentById == u.Id))
            .ToListAsync(ct);
        users = [.. users.OrderBy(u => u.Email, StringComparer.Ordinal).ThenBy(u => u.Id)];
        var refs = users.Select((u, i) => (u.Id, Ref: "u" + (i + 1).ToString(CultureInfo.InvariantCulture))).ToDictionary(p => p.Id, p => p.Ref);
        string? Ref(int? id) => id is { } value && refs.TryGetValue(value, out var r) ? r : null;
        var exportUsers = users
            .Select(u => new ExportUser(refs[u.Id], u.Email.ToLowerInvariant(), u.Name, u.IsActive, new ExportPrefs(u.Locale, u.EmailNotifications)))
            .ToList();

        var s = await db.Settings.AsNoTracking().SingleOrDefaultAsync(ct) ?? new Settings();
        var settings = new ExportSettings(s.OrganizationName, s.TimeZoneId, s.HandoverRetentionDays, s.AuditRetentionDays);

        var teams = (await db.Teams.AsNoTracking().Include(t => t.Members).Include(t => t.WorkAreas)
                .Where(t => !t.IsDemo || db.Handovers.Any(h => h.TeamId == t.Id && !h.IsDemo))
                .AsSplitQuery().ToListAsync(ct))
            .OrderBy(t => t.Id)
            .Select(t => new ExportTeam(t.Id, t.Uid, t.Name, t.Description, t.TimeZoneId, t.IsActive, t.CreatedUtc,
                [.. t.Members.Select(m => Ref(m.UserId)).OfType<string>().Order(StringComparer.Ordinal)],
                [.. t.WorkAreas.OrderBy(a => a.Id).Select(a => new ExportWorkArea(a.Id, a.Uid, a.Name, a.Description, a.IsActive))]))
            .ToList();
        var teamIds = teams.Select(t => t.Id).ToHashSet();

        var templates = (await db.Templates.AsNoTracking().Include(t => t.Sections).Where(t => !t.IsDemo).ToListAsync(ct))
            .OrderBy(t => t.Id)
            .Select(t => new ExportTemplate(t.Id, t.Uid, t.Name, t.Description, t.TeamId is { } teamId && teamIds.Contains(teamId) ? teamId : null,
                t.IsActive, t.CreatedUtc,
                [.. t.Sections.OrderBy(x => x.SortOrder).Select(x => new ExportTemplateSection(x.Title, x.Kind, x.Guidance, x.Items, x.Required))]))
            .ToList();
        var templateIds = templates.Select(t => t.Id).ToHashSet();

        var problems = (await db.EquipmentProblems.AsNoTracking().Where(p => !p.IsDemo && !p.Handover.IsDemo).ToListAsync(ct))
            .OrderBy(p => p.Id)
            .ToLookup(p => p.HandoverId, p => new ExportEquipmentProblem(p.Id, p.Uid, p.Kind, p.Note, p.TakeOutOfUse, p.ItemId, p.ItemTag, p.ItemName,
                p.ItemUrl, p.SourceTitle, p.ProblemRef, p.ProblemUrl, p.ItemStatus, Ref(p.ReportedById), p.CreatedUtc, p.LinkedUtc));

        var handovers = (await db.Handovers.AsNoTracking().Include(h => h.Sections).Include(h => h.Activities).Include(h => h.FollowUps)
                .ThenInclude(f => f.Tasks).Include(h => h.Amendments).Where(h => !h.IsDemo).AsSplitQuery().ToListAsync(ct))
            .OrderBy(h => h.Id)
            .Select(h => new ExportHandover(h.Id, h.Uid, h.TeamId, h.WorkAreaId, h.TemplateId is { } templateId && templateIds.Contains(templateId) ? templateId : null,
                h.Title, h.ShiftLabel, h.ShiftStartUtc, h.ShiftEndUtc, h.Priority, h.Status, h.Summary, Ref(h.AuthorId), h.SourceName, h.SourceApp,
                h.SourceUrl, Ref(h.RecipientId), h.CreatedUtc, h.UpdatedUtc, h.SubmittedUtc, h.AcknowledgedUtc, Ref(h.AcknowledgedById),
                h.AcknowledgementNote, h.Version,
                [.. h.Sections.OrderBy(x => x.SortOrder).ThenBy(x => x.Id).Select(x => new ExportSection(x.Title, x.Kind, x.Guidance, x.Required, x.Text, x.Checklist))],
                [.. h.Activities.OrderBy(a => a.SortOrder).ThenBy(a => a.Id).Select(a => new ExportActivity(a.Text, a.IsDone, a.Note))],
                [.. h.FollowUps.OrderBy(f => f.SortOrder).ThenBy(f => f.Id).Select(f => new ExportFollowUp(f.Id, f.Uid, f.Title, f.Detail, Ref(f.AssigneeId),
                    f.DueDate, f.Priority, f.Status, f.CreatedUtc, f.UpdatedUtc, f.CompletedUtc, Ref(f.CompletedById), f.CompletionNote, f.Version,
                    [.. f.Tasks.OrderBy(t => t.App, StringComparer.Ordinal).Select(t => new ExportFollowUpTask(t.App, t.AppName, t.TaskId, t.TaskUrl,
                        t.Title, t.SentUtc, Ref(t.SentById), t.Status, t.DoneUtc, t.DoneApplied))]))],
                [.. h.Amendments.OrderBy(a => a.Id).Select(a => new ExportAmendment(a.Id, a.Uid, Ref(a.AuthorId), a.CreatedUtc, a.Reason, a.Text,
                    a.AcknowledgedUtc, Ref(a.AcknowledgedById)))],
                [.. problems[h.Id]]))
            .ToList();

        var audit = (await db.AuditEntries.AsNoTracking().Where(e => !e.IsDemo).ToListAsync(ct))
            .OrderBy(e => e.Utc).ThenBy(e => e.Id)
            .Select(e => new ExportAuditEntry(e.Utc, Ref(e.ActorId), e.ActorName, e.Action, e.HandoverId, e.Target, e.Detail))
            .ToList();

        var data = new ExportData(settings, teams, templates, handovers, audit);
        return new ExportDocument(1, Suite.SuiteSummary.App, Format, FormatVersion, AppVersion,
            now.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture), exportUsers, data, Counts(data));
    }

    /// <summary>The number of records per main kind, for the suite dashboard.</summary>
    public static Dictionary<string, int> Counts(ExportData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return new()
        {
            ["teams"] = data.Teams.Count,
            ["workAreas"] = data.Teams.Sum(t => t.WorkAreas.Count),
            ["templates"] = data.Templates.Count,
            ["handovers"] = data.Handovers.Count,
            ["followUps"] = data.Handovers.Sum(h => h.FollowUps.Count),
            ["amendments"] = data.Handovers.Sum(h => h.Amendments.Count),
            ["equipmentProblems"] = data.Handovers.Sum(h => h.EquipmentProblems?.Count ?? 0),
            ["auditEntries"] = data.AuditTrail.Count,
        };
    }

    /// <summary>
    /// The app's own content per kind, leaving out demo data, settings, users, the audit trail and the integration
    /// settings; only kinds that have some. An import needs this to be empty.
    /// </summary>
    public static async Task<Dictionary<string, int>> BlockingAsync(HandoverDbContext db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var counts = new Dictionary<string, int>
        {
            ["teams"] = await db.Teams.CountAsync(t => !t.IsDemo, ct),
            ["templates"] = await db.Templates.CountAsync(t => !t.IsDemo, ct),
            ["handovers"] = await db.Handovers.CountAsync(h => !h.IsDemo, ct),
        };
        return counts.Where(c => c.Value > 0).ToDictionary();
    }

    /// <summary>
    /// Checks the users and data of a document as the app's own forms and the database would. Throws
    /// <see cref="InvalidDocumentException"/> with the first problem; nothing is written.
    /// </summary>
    public static ImportPlan Validate(List<ExportUser> users, ExportData data)
    {
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(data);

        var people = new HashSet<string>(StringComparer.Ordinal);
        var emails = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (user, i) in users.Select((u, i) => (u, i)))
        {
            var where = $"users[{i}]";
            Check(!string.IsNullOrWhiteSpace(user.Ref) && user.Ref.Length <= 100, $"{where}: ref must be 1 to 100 characters");
            Check(people.Add(user.Ref), $"{where}: duplicate ref {user.Ref}");
            var email = AccountService.NormalizeEmail(user.Email);
            Check(email.Length is >= 3 and <= 255 && System.Net.Mail.MailAddress.TryCreate(email, out _), $"{where}: email is not valid");
            Check(emails.Add(email), $"{where}: duplicate email {email}");
            Text(user.Name, 100, required: true, $"{where}: name");
            Check(user.Prefs?.Locale is null or "fi" or "en", $"{where}: prefs.locale must be fi or en");
        }

        void Person(string? reference, string where, bool required = false)
        {
            Check(reference is not null || !required, $"{where}: a user ref is required");
            Check(reference is null || people.Contains(reference), $"{where}: unknown user ref {reference}");
        }

        var s = data.Settings;
        Check(s is not null, "settings are required");
        Check(TimeZoneInfo.TryFindSystemTimeZoneById(s!.TimeZoneId, out _), "settings: timeZoneId is not a known time zone");
        Check(s.HandoverRetentionDays is >= 30 and <= 3650 && s.AuditRetentionDays is >= 30 and <= 3650, "settings: retention days must be 30 to 3650");
        Text(s.OrganizationName, 150, required: false, "settings: organizationName");

        var uids = new HashSet<Guid>();
        void Uid(Guid uid, string where) => Check(uid != Guid.Empty && uids.Add(uid), $"{where}: uid is missing or not unique");

        var teamNames = new HashSet<string>(StringComparer.Ordinal);
        var areas = new Dictionary<int, int>();
        foreach (var (t, i) in data.Teams.Select((t, i) => (t, i)))
        {
            var where = $"teams[{i}]";
            Uid(t.Uid, where);
            Text(t.Name, 100, required: true, $"{where}: name");
            Check(teamNames.Add(t.Name), $"{where}: duplicate name {t.Name}");
            Text(t.Description, 500, required: false, $"{where}: description");
            Check(t.TimeZoneId is null || (t.TimeZoneId.Length <= 64 && TimeZoneInfo.TryFindSystemTimeZoneById(t.TimeZoneId, out _)),
                $"{where}: timeZoneId is not a known time zone");
            foreach (var member in t.Members)
            {
                Person(member, $"{where}: members", required: true);
            }
            Check(t.Members.Distinct(StringComparer.Ordinal).Count() == t.Members.Count, $"{where}: duplicate member");
            var areaNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (a, j) in t.WorkAreas.Select((a, j) => (a, j)))
            {
                Uid(a.Uid, $"{where}.workAreas[{j}]");
                Text(a.Name, 100, required: true, $"{where}.workAreas[{j}]: name");
                Check(areaNames.Add(a.Name), $"{where}.workAreas[{j}]: duplicate name {a.Name}");
                Text(a.Description, 500, required: false, $"{where}.workAreas[{j}]: description");
                Check(a.Id > 0 && areas.TryAdd(a.Id, t.Id), $"workAreas: id {a.Id} is not positive or not unique");
            }
        }
        UniqueIds("teams", data.Teams.Select(t => t.Id));
        var teamIds = data.Teams.Select(t => t.Id).ToHashSet();

        var templateNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (t, i) in data.Templates.Select((t, i) => (t, i)))
        {
            var where = $"templates[{i}]";
            Uid(t.Uid, where);
            Text(t.Name, 100, required: true, $"{where}: name");
            Check(templateNames.Add(t.Name), $"{where}: duplicate name {t.Name}");
            Text(t.Description, 500, required: false, $"{where}: description");
            Check(t.TeamId is null || teamIds.Contains(t.TeamId.Value), $"{where}: unknown teamId {t.TeamId}");
            Check(t.Sections.Count <= HandoverForm.MaxSections, $"{where}: too many sections");
            foreach (var (x, j) in t.Sections.Select((x, j) => (x, j)))
            {
                Text(x.Title, 100, required: true, $"{where}.sections[{j}]: title");
                Check(Enum.IsDefined(x.Kind), $"{where}.sections[{j}]: unknown kind");
                Text(x.Guidance, 300, required: false, $"{where}.sections[{j}]: guidance");
                Text(x.Items, 4000, required: false, $"{where}.sections[{j}]: items");
            }
        }
        UniqueIds("templates", data.Templates.Select(t => t.Id));
        var templateIds = data.Templates.Select(t => t.Id).ToHashSet();

        var followUpIds = new HashSet<int>();
        var amendmentIds = new HashSet<int>();
        var problemIds = new HashSet<int>();
        foreach (var (h, i) in data.Handovers.Select((h, i) => (h, i)))
        {
            var where = $"handovers[{i}]";
            Uid(h.Uid, where);
            Check(teamIds.Contains(h.TeamId), $"{where}: unknown teamId {h.TeamId}");
            Check(h.WorkAreaId is null || (areas.TryGetValue(h.WorkAreaId.Value, out var areaTeam) && areaTeam == h.TeamId),
                $"{where}: workAreaId {h.WorkAreaId} is not a work area of the team");
            Check(h.TemplateId is null || templateIds.Contains(h.TemplateId.Value), $"{where}: unknown templateId {h.TemplateId}");
            Text(h.Title, Handover.TitleMaxLength, required: true, $"{where}: title");
            Text(h.ShiftLabel, Handover.ShiftLabelMaxLength, required: false, $"{where}: shiftLabel");
            Text(h.Summary, Handover.SummaryMaxLength, required: false, $"{where}: summary");
            Text(h.SourceName, 100, required: false, $"{where}: sourceName");
            Text(h.SourceApp, 40, required: false, $"{where}: sourceApp");
            Text(h.SourceUrl, 500, required: false, $"{where}: sourceUrl");
            Text(h.AcknowledgementNote, Handover.NoteMaxLength, required: false, $"{where}: acknowledgementNote");
            Check(h.ShiftEnd > h.ShiftStart, $"{where}: shiftEnd must be after shiftStart");
            Check(Enum.IsDefined(h.Priority) && Enum.IsDefined(h.Status), $"{where}: unknown priority or status");
            Check(h.Version >= 1, $"{where}: version must be at least 1");
            Check(h.Status == HandoverStatus.Draft ? h.SubmittedAt is null : h.SubmittedAt is not null, $"{where}: submittedAt does not match the status");
            Check(h.Status == HandoverStatus.Acknowledged ? h.AcknowledgedAt is not null : h.AcknowledgedAt is null && h.AcknowledgedBy is null,
                $"{where}: acknowledgedAt does not match the status");
            Check(h.Author is not null || h.SourceName is not null, $"{where}: author or sourceName is required");
            Check(h.Status != HandoverStatus.Draft || h.Author is not null, $"{where}: a draft needs its author");
            Person(h.Author, $"{where}: author");
            Person(h.Recipient, $"{where}: recipient");
            Person(h.AcknowledgedBy, $"{where}: acknowledgedBy");
            Check(h.Sections.Count <= HandoverForm.MaxSections && h.Activities.Count <= HandoverForm.MaxActivities
                && h.FollowUps.Count <= HandoverForm.MaxFollowUps, $"{where}: too many sections, activities or follow-ups");
            foreach (var (x, j) in h.Sections.Select((x, j) => (x, j)))
            {
                Text(x.Title, 100, required: true, $"{where}.sections[{j}]: title");
                Check(Enum.IsDefined(x.Kind), $"{where}.sections[{j}]: unknown kind");
                Text(x.Guidance, 300, required: false, $"{where}.sections[{j}]: guidance");
                Text(x.Text, 4000, required: false, $"{where}.sections[{j}]: text");
                Text(x.Checklist, 4000, required: false, $"{where}.sections[{j}]: checklist");
            }
            foreach (var (a, j) in h.Activities.Select((a, j) => (a, j)))
            {
                Text(a.Text, 300, required: true, $"{where}.activities[{j}]: text");
                Text(a.Note, Handover.NoteMaxLength, required: false, $"{where}.activities[{j}]: note");
            }
            foreach (var (f, j) in h.FollowUps.Select((f, j) => (f, j)))
            {
                var at = $"{where}.followUps[{j}]";
                Uid(f.Uid, at);
                Check(f.Id > 0 && followUpIds.Add(f.Id), $"{at}: id {f.Id} is not positive or not unique");
                Text(f.Title, FollowUp.TitleMaxLength, required: true, $"{at}: title");
                Text(f.Detail, FollowUp.DetailMaxLength, required: false, $"{at}: detail");
                Text(f.CompletionNote, Handover.NoteMaxLength, required: false, $"{at}: completionNote");
                Check(Enum.IsDefined(f.Priority) && Enum.IsDefined(f.Status), $"{at}: unknown priority or status");
                Check(f.Version >= 1, $"{at}: version must be at least 1");
                Check(f.Status == FollowUpStatus.Open ? f.CompletedAt is null && f.CompletedBy is null : f.CompletedAt is not null,
                    $"{at}: completedAt does not match the status");
                Person(f.Assignee, $"{at}: assignee");
                Person(f.CompletedBy, $"{at}: completedBy");
                var apps = new HashSet<string>(StringComparer.Ordinal);
                foreach (var (t, k) in (f.Tasks ?? []).Select((t, k) => (t, k)))
                {
                    var task = $"{at}.tasks[{k}]";
                    Check(h.Status != HandoverStatus.Draft, $"{task}: a draft has no tasks");
                    Check(t.App is { Length: > 0 and <= FollowUpTask.AppMaxLength } && t.App.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-'),
                        $"{task}: app is not a valid app id");
                    Check(apps.Add(t.App), $"{task}: the follow-up has another task in {t.App}");
                    Text(t.AppName, FollowUpTask.AppNameMaxLength, required: true, $"{task}: appName");
                    Check(EquipmentCheckout.ValidRef(t.TaskId), $"{task}: taskId is not a valid id");
                    Check(t.TaskUrl is null || EquipmentCheckout.ValidUrl(t.TaskUrl), $"{task}: taskUrl must be an http or https address of at most 500 characters");
                    Text(t.Title, FollowUpTask.TitleMaxLength, required: true, $"{task}: title");
                    Check(t.Status is null or FollowUpTask.Open or FollowUpTask.Done or FollowUpTask.Cancelled, $"{task}: status must be open, done or cancelled");
                    Check(t.DoneAt is null || t.Status == FollowUpTask.Done, $"{task}: doneAt is only for a done task");
                    Person(t.SentBy, $"{task}: sentBy");
                }
            }
            foreach (var (a, j) in h.Amendments.Select((a, j) => (a, j)))
            {
                var at = $"{where}.amendments[{j}]";
                Uid(a.Uid, at);
                Check(h.Status == HandoverStatus.Acknowledged, $"{at}: only an acknowledged handover has amendments");
                Check(a.Id > 0 && amendmentIds.Add(a.Id), $"{at}: id {a.Id} is not positive or not unique");
                Text(a.Reason, Amendment.ReasonMaxLength, required: true, $"{at}: reason");
                Text(a.Text, Amendment.TextMaxLength, required: true, $"{at}: text");
                Check(a.AcknowledgedBy is null || a.AcknowledgedAt is not null, $"{at}: acknowledgedBy without acknowledgedAt");
                Person(a.Author, $"{at}: author");
                Person(a.AcknowledgedBy, $"{at}: acknowledgedBy");
            }
            foreach (var (p, j) in (h.EquipmentProblems ?? []).Select((p, j) => (p, j)))
            {
                var at = $"{where}.equipmentProblems[{j}]";
                Uid(p.Uid, at);
                Check(h.Status != HandoverStatus.Draft, $"{at}: a draft has no equipment problems");
                Check(p.Id > 0 && problemIds.Add(p.Id), $"{at}: id {p.Id} is not positive or not unique");
                Check(Enum.IsDefined(p.Kind), $"{at}: unknown kind");
                Text(p.Note, EquipmentProblem.NoteMaxLength, required: false, $"{at}: note");
                Check(EquipmentCheckout.ValidRef(p.ItemId), $"{at}: itemId is not a valid id");
                Text(p.ItemTag, EquipmentProblem.TagMaxLength, required: true, $"{at}: itemTag");
                Text(p.ItemName, EquipmentProblem.NameMaxLength, required: true, $"{at}: itemName");
                Text(p.SourceTitle, EquipmentProblem.SourceTitleMaxLength, required: true, $"{at}: sourceTitle");
                Check(p.ItemUrl is null || EquipmentCheckout.ValidUrl(p.ItemUrl), $"{at}: itemUrl must be an http or https address of at most 500 characters");
                Check(p.ProblemUrl is null || EquipmentCheckout.ValidUrl(p.ProblemUrl), $"{at}: problemUrl must be an http or https address of at most 500 characters");
                Check(p.ProblemRef is null || EquipmentCheckout.ValidRef(p.ProblemRef), $"{at}: problemRef is not a valid id");
                Text(p.ItemStatus, 20, required: false, $"{at}: itemStatus");
                Check((p.LinkedAt is null) == (p.ProblemRef is null) && (p.LinkedAt is null) == (p.ProblemUrl is null),
                    $"{at}: linkedAt, problemRef and problemUrl go together");
                Person(p.ReportedBy, $"{at}: reportedBy");
            }
        }
        UniqueIds("handovers", data.Handovers.Select(h => h.Id));

        foreach (var (e, i) in data.AuditTrail.Select((e, i) => (e, i)))
        {
            var where = $"auditTrail[{i}]";
            Text(e.ActorName, 120, required: true, $"{where}: actorName");
            Text(e.Action, 40, required: true, $"{where}: action");
            Text(e.Target, 60, required: false, $"{where}: target");
            Text(e.Detail, AuditEntry.DetailMaxLength, required: false, $"{where}: detail");
            Person(e.Actor, $"{where}: actor");
        }

        return new ImportPlan(users, data);
    }

    /// <summary>
    /// Writes a validated document into an empty app in one transaction: removes the demo data, replaces the settings,
    /// matches or creates the people and adds the records with their ids. Acknowledged handovers are written as
    /// submitted first and acknowledged afterwards, as the database's protection of acknowledged handovers requires.
    /// When the app has data of its own, nothing is written and the outcome tells what blocks the import. Sends nothing.
    /// </summary>
    public static async Task<ImportOutcome> ImportAsync(IDbContextFactory<HandoverDbContext> dbFactory, ImportPlan plan, string exportId, DateTime now,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dbFactory);
        ArgumentNullException.ThrowIfNull(plan);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var blocking = await BlockingAsync(db, ct);
        if (blocking.Count > 0)
        {
            return new ImportOutcome(new Dictionary<string, int>(), 0, 0, blocking);
        }
        await DemoData.RemoveAsync(db, ct);

        // People: the local user with the address, or a new one without a password or a single sign-on account, with
        // the lowest role, linked at their first single sign-on.
        var local = await db.Users.ToDictionaryAsync(u => u.Email, StringComparer.Ordinal, ct);
        var users = new Dictionary<string, User>(StringComparer.Ordinal);
        int matched = 0, created = 0;
        foreach (var person in plan.Users)
        {
            var email = AccountService.NormalizeEmail(person.Email);
            if (local.TryGetValue(email, out var user))
            {
                matched++;
            }
            else
            {
                user = new User { Name = person.Name, Email = email, Role = UserRole.Employee, IsActive = person.Active, CreatedUtc = now };
                if (person.Prefs?.Locale is { } locale)
                {
                    user.Locale = locale;
                }
                if (person.Prefs?.EmailNotifications is { } notifications)
                {
                    user.EmailNotifications = notifications;
                }
                db.Users.Add(user);
                local[email] = user;
                created++;
            }
            users[person.Ref] = user;
        }
        await db.SaveChangesAsync(ct);
        int? Id(string? reference) => reference is null ? null : users[reference].Id;

        // Shared settings are replaced; the last import is remembered.
        var data = plan.Data;
        var settings = await db.Settings.SingleAsync(ct);
        settings.OrganizationName = data.Settings.OrganizationName;
        settings.TimeZoneId = data.Settings.TimeZoneId;
        settings.HandoverRetentionDays = data.Settings.HandoverRetentionDays;
        settings.AuditRetentionDays = data.Settings.AuditRetentionDays;
        settings.LastImportId = exportId;

        // The records keep their ids.
        foreach (var t in data.Teams)
        {
            db.Teams.Add(new Team
            {
                Id = t.Id,
                Uid = t.Uid,
                Name = t.Name,
                Description = t.Description,
                TimeZoneId = t.TimeZoneId,
                IsActive = t.IsActive,
                CreatedUtc = t.CreatedAt,
                Members = [.. t.Members.Select(m => new TeamMember { UserId = users[m].Id })],
                WorkAreas = [.. t.WorkAreas.Select(a => new WorkArea { Id = a.Id, Uid = a.Uid, Name = a.Name, Description = a.Description, IsActive = a.IsActive })],
            });
        }
        foreach (var t in data.Templates)
        {
            db.Templates.Add(new HandoverTemplate
            {
                Id = t.Id,
                Uid = t.Uid,
                Name = t.Name,
                Description = t.Description,
                TeamId = t.TeamId,
                IsActive = t.IsActive,
                CreatedUtc = t.CreatedAt,
                Sections = [.. t.Sections.Select((x, i) => new TemplateSection
                {
                    SortOrder = i, Title = x.Title, Kind = x.Kind, Guidance = x.Guidance, Items = x.Items, Required = x.Required,
                })],
            });
        }
        await db.SaveChangesAsync(ct);

        var handovers = new List<(Handover Handover, ExportHandover Source)>();
        foreach (var h in data.Handovers)
        {
            var handover = new Handover
            {
                Id = h.Id,
                Uid = h.Uid,
                TeamId = h.TeamId,
                WorkAreaId = h.WorkAreaId,
                TemplateId = h.TemplateId,
                Title = h.Title,
                ShiftLabel = h.ShiftLabel,
                ShiftStartUtc = h.ShiftStart,
                ShiftEndUtc = h.ShiftEnd,
                Priority = h.Priority,
                // Acknowledged below, once the content is written.
                Status = h.Status == HandoverStatus.Acknowledged ? HandoverStatus.Submitted : h.Status,
                Summary = h.Summary,
                AuthorId = Id(h.Author),
                SourceName = h.SourceName,
                SourceApp = h.SourceApp,
                SourceUrl = h.SourceUrl,
                RecipientId = Id(h.Recipient),
                CreatedUtc = h.CreatedAt,
                UpdatedUtc = h.UpdatedAt,
                SubmittedUtc = h.SubmittedAt,
                Version = h.Version,
                Sections = [.. h.Sections.Select((x, i) => new HandoverSection
                {
                    SortOrder = i, Title = x.Title, Kind = x.Kind, Guidance = x.Guidance, Required = x.Required, Text = x.Text, Checklist = x.Checklist,
                })],
                Activities = [.. h.Activities.Select((a, i) => new HandoverActivity { SortOrder = i, Text = a.Text, IsDone = a.IsDone, Note = a.Note })],
                FollowUps = [.. h.FollowUps.Select((f, i) => new FollowUp
                {
                    Id = f.Id,
                    Uid = f.Uid,
                    SortOrder = i,
                    Title = f.Title,
                    Detail = f.Detail,
                    AssigneeId = Id(f.Assignee),
                    DueDate = f.DueDate,
                    Priority = f.Priority,
                    Status = f.Status,
                    CreatedUtc = f.CreatedAt,
                    UpdatedUtc = f.UpdatedAt,
                    CompletedUtc = f.CompletedAt,
                    CompletedById = Id(f.CompletedBy),
                    CompletionNote = f.CompletionNote,
                    Version = f.Version,
                    // The links to the tasks in other apps are kept; their status is asked again.
                    Tasks = [.. (f.Tasks ?? []).Select(t => new FollowUpTask
                    {
                        App = t.App,
                        AppName = t.AppName,
                        TaskId = t.TaskId,
                        TaskUrl = t.TaskUrl,
                        Title = t.Title,
                        SentUtc = t.SentAt,
                        SentById = Id(t.SentBy),
                        Status = t.Status,
                        DoneUtc = t.DoneAt,
                        DoneApplied = t.DoneApplied,
                    })],
                })],
                Amendments = [.. h.Amendments.Select(a => new Amendment
                {
                    Id = a.Id,
                    Uid = a.Uid,
                    AuthorId = Id(a.Author),
                    CreatedUtc = a.CreatedAt,
                    Reason = a.Reason,
                    Text = a.Text,
                    AcknowledgedUtc = a.AcknowledgedAt,
                    AcknowledgedById = Id(a.AcknowledgedBy),
                })],
            };
            handover.SearchText = HandoverService.SearchText(handover);
            db.Handovers.Add(handover);
            handovers.Add((handover, h));
        }
        await db.SaveChangesAsync(ct);
        foreach (var (handover, h) in handovers.Where(x => x.Source.Status == HandoverStatus.Acknowledged))
        {
            handover.Status = HandoverStatus.Acknowledged;
            handover.AcknowledgedUtc = h.AcknowledgedAt;
            handover.AcknowledgedById = Id(h.AcknowledgedBy);
            handover.AcknowledgementNote = h.AcknowledgementNote;
        }

        // Equipment problems keep their links to Equipment Checkout; one that was not reported yet can be tried again.
        foreach (var h in data.Handovers)
        {
            foreach (var p in h.EquipmentProblems ?? [])
            {
                db.EquipmentProblems.Add(new EquipmentProblem
                {
                    Id = p.Id,
                    Uid = p.Uid,
                    HandoverId = h.Id,
                    Kind = p.Kind,
                    Note = p.Note,
                    TakeOutOfUse = p.TakeOutOfUse,
                    ItemId = p.ItemId,
                    ItemTag = p.ItemTag,
                    ItemName = p.ItemName,
                    ItemUrl = p.ItemUrl,
                    SourceTitle = p.SourceTitle,
                    ProblemRef = p.ProblemRef,
                    ProblemUrl = p.ProblemUrl,
                    ItemStatus = p.ItemStatus,
                    ReportedById = Id(p.ReportedBy),
                    CreatedUtc = p.CreatedAt,
                    LinkedUtc = p.LinkedAt,
                });
            }
        }

        // The audit trail keeps its order; the entries get new ids after any that are here already.
        foreach (var e in data.AuditTrail)
        {
            db.AuditEntries.Add(new AuditEntry
            {
                Utc = e.At,
                ActorId = Id(e.Actor),
                ActorName = e.ActorName,
                Action = e.Action,
                HandoverId = e.HandoverId,
                Target = e.Target,
                Detail = e.Detail,
            });
        }
        await db.SaveChangesAsync(ct);

        // New records continue after the imported ids. SQLite's AUTOINCREMENT does that by itself; PostgreSQL's
        // identity sequences are moved past them.
        if (db.Database.IsNpgsql())
        {
            foreach (var table in new[] { "Teams", "WorkAreas", "Templates", "Handovers", "FollowUps", "Amendments", "EquipmentProblems" })
            {
                var sql = "SELECT setval(pg_get_serial_sequence('\"" + table + "\"', 'Id'), COALESCE((SELECT MAX(\"Id\") FROM \"" + table
                    + "\"), 0) + 1, false);";
                await db.Database.ExecuteSqlRawAsync(sql, ct);
            }
        }
        await tx.CommitAsync(ct);
        return new ImportOutcome(Counts(data), matched, created, new Dictionary<string, int>());
    }

    private static void UniqueIds(string kind, IEnumerable<int> ids)
    {
        var seen = new HashSet<int>();
        foreach (var id in ids)
        {
            Check(id > 0, $"{kind}: id {id} is not a positive number");
            Check(seen.Add(id), $"{kind}: duplicate id {id}");
        }
    }

    private static void Text(string? value, int max, bool required, string what)
    {
        Check(!required || !string.IsNullOrWhiteSpace(value), $"{what} is required");
        Check(value is null || value.Length <= max, $"{what} is longer than {max} characters");
    }

    private static void Check(bool condition, string detail)
    {
        if (!condition)
        {
            throw new InvalidDocumentException(detail);
        }
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            NumberHandling = JsonNumberHandling.Strict,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        options.Converters.Add(new UtcTime());
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    /// <summary>A point in time as UTC ISO 8601 ("2027-03-22T06:00:00Z"); on reading, any offset is turned into UTC.</summary>
    private sealed class UtcTime : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String && reader.TryGetDateTimeOffset(out var value)
                ? value.UtcDateTime
                : throw new JsonException("A time such as \"2027-03-22T06:00:00Z\" is expected.");

        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
            writer.WriteStringValue(DateTime.SpecifyKind(value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value, DateTimeKind.Utc));
    }
}
