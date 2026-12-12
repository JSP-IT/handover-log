using System.Globalization;
using HandoverLog.Auth;
using HandoverLog.Data;
using HandoverLog.Domain;
using Microsoft.EntityFrameworkCore;

namespace HandoverLog.Handovers;

public sealed class TeamForm
{
    public string Name { get; set; } = "";

    public string? Description { get; set; }

    /// <summary>IANA time zone, or empty for the organisation's.</summary>
    public string? TimeZoneId { get; set; }

    public bool IsActive { get; set; } = true;

    public List<int> MemberIds { get; set; } = [];

    public List<WorkAreaForm> WorkAreas { get; set; } = [];
}

public sealed class WorkAreaForm
{
    public int? Id { get; set; }

    public string Name { get; set; } = "";

    public string? Description { get; set; }

    public bool IsActive { get; set; } = true;
}

public sealed class TemplateForm
{
    public string Name { get; set; } = "";

    public string? Description { get; set; }

    /// <summary>The team that uses it, or null for every team.</summary>
    public int? TeamId { get; set; }

    public bool IsActive { get; set; } = true;

    public List<TemplateSectionForm> Sections { get; set; } = [];
}

public sealed class TemplateSectionForm
{
    public string Title { get; set; } = "";

    public SectionKind Kind { get; set; }

    public string? Guidance { get; set; }

    /// <summary>Checklist items, one per line.</summary>
    public string? Items { get; set; }

    public bool Required { get; set; }
}

public sealed record UserForm
{
    public string Name { get; init; } = "";

    public string Email { get; init; } = "";

    public UserRole Role { get; init; }

    public string Locale { get; init; } = "fi";

    public bool IsActive { get; init; } = true;

    /// <summary>Required for a new user; for an existing user, a new password or null to keep the current one.</summary>
    public string? Password { get; init; }

    public IReadOnlyCollection<int> TeamIds { get; init; } = [];
}

/// <summary>Administration: teams, work areas, templates (supervisors), users and settings (administrators).</summary>
public sealed class AdminService(IDbContextFactory<HandoverDbContext> dbFactory, SettingsService settings, HandoverChanges changes)
{
    public async Task<List<Team>> TeamsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Teams.AsNoTracking().Include(t => t.Members).ThenInclude(m => m.User).Include(t => t.WorkAreas)
            .OrderBy(t => t.Name).AsSplitQuery().ToListAsync(ct);
    }

    public async Task<Team?> TeamAsync(int id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Teams.AsNoTracking().Include(t => t.Members).Include(t => t.WorkAreas).AsSplitQuery().SingleOrDefaultAsync(t => t.Id == id, ct);
    }

    public async Task<Team> SaveTeamAsync(Actor actor, int? id, TeamForm form, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(form);
        RequireSupervisor(actor);
        var name = Required(form.Name, 100, "name");
        var description = Optional(form.Description, 500);
        var zone = string.IsNullOrWhiteSpace(form.TimeZoneId) ? null : form.TimeZoneId.Trim();
        if (zone is not null && !TimeZoneInfo.TryFindSystemTimeZoneById(zone, out _))
        {
            throw new HandoverException("time_zone");
        }
        var areaNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var area in form.WorkAreas)
        {
            area.Name = Required(area.Name, 100, "name");
            area.Description = Optional(area.Description, 500);
            if (!areaNames.Add(area.Name))
            {
                throw new HandoverException("name_taken");
            }
        }

        var now = settings.Clock.UtcNow;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var team = id is null
            ? new Team { Name = name, CreatedUtc = now }
            : await db.Teams.Include(t => t.Members).Include(t => t.WorkAreas).SingleOrDefaultAsync(t => t.Id == id, ct)
                ?? throw new HandoverException("not_found");
        if (await db.Teams.AnyAsync(t => t.Name == name && t.Id != team.Id, ct))
        {
            throw new HandoverException("name_taken");
        }
        team.Name = name;
        team.Description = description;
        team.TimeZoneId = zone;
        team.IsActive = form.IsActive;

        var members = await db.Users.Where(u => form.MemberIds.Contains(u.Id)).Select(u => u.Id).ToListAsync(ct);
        team.Members.RemoveAll(m => !members.Contains(m.UserId));
        foreach (var userId in members.Where(u => team.Members.All(m => m.UserId != u)))
        {
            team.Members.Add(new TeamMember { UserId = userId });
        }

        foreach (var area in form.WorkAreas)
        {
            var row = area.Id is { } areaId ? team.WorkAreas.SingleOrDefault(a => a.Id == areaId) ?? throw new HandoverException("not_found") : null;
            if (row is null)
            {
                row = new WorkArea { Name = area.Name };
                team.WorkAreas.Add(row);
            }
            (row.Name, row.Description, row.IsActive) = (area.Name, area.Description, area.IsActive);
        }
        // A work area that handovers refer to is kept (deactivate it instead); others are removed.
        var keep = form.WorkAreas.Where(a => a.Id is not null).Select(a => a.Id!.Value).ToHashSet();
        foreach (var area in team.WorkAreas.Where(a => a.Id != 0 && !keep.Contains(a.Id)).ToList())
        {
            if (await db.Handovers.AnyAsync(h => h.WorkAreaId == area.Id, ct))
            {
                throw new HandoverException("area_in_use", area.Name);
            }
            team.WorkAreas.Remove(area);
        }

        if (id is null)
        {
            db.Teams.Add(team);
        }
        await db.SaveChangesAsync(ct);
        Audit.Add(db, actor, now, AuditActions.TeamSaved, target: $"team:{team.Id.ToString(CultureInfo.InvariantCulture)}",
            detail: $"{team.Name}; members {team.Members.Count}; work areas {team.WorkAreas.Count}");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return team;
    }

    /// <summary>Deletes a team without handovers; others are deactivated instead.</summary>
    public async Task DeleteTeamAsync(Actor actor, int id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        RequireSupervisor(actor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var team = await db.Teams.FindAsync([id], ct) ?? throw new HandoverException("not_found");
        if (await db.Handovers.AnyAsync(h => h.TeamId == id, ct))
        {
            throw new HandoverException("team_in_use");
        }
        db.Teams.Remove(team);
        Audit.Add(db, actor, settings.Clock.UtcNow, AuditActions.TeamSaved, target: $"team:{id.ToString(CultureInfo.InvariantCulture)}", detail: "deleted: " + team.Name);
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<HandoverTemplate>> TemplatesAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Templates.AsNoTracking().Include(t => t.Team).Include(t => t.Sections).OrderBy(t => t.Name).AsSplitQuery().ToListAsync(ct);
    }

    public async Task<HandoverTemplate?> TemplateAsync(int id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Templates.AsNoTracking().Include(t => t.Sections).SingleOrDefaultAsync(t => t.Id == id, ct);
    }

    /// <summary>Saves a template. Handovers keep the sections they were written with.</summary>
    public async Task<HandoverTemplate> SaveTemplateAsync(Actor actor, int? id, TemplateForm form, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(form);
        RequireSupervisor(actor);
        var name = Required(form.Name, 100, "name");
        var description = Optional(form.Description, 500);
        if (form.Sections.Count > HandoverForm.MaxSections)
        {
            throw new HandoverException("too_many");
        }
        var sections = form.Sections.Select((s, i) =>
        {
            var items = s.Kind == SectionKind.Checklist ? string.Join('\n', Checklist.Lines(s.Items)) : null;
            if (items?.Length > 4000 || Checklist.Lines(items).Count > 50)
            {
                throw new HandoverException("too_long");
            }
            if (s.Kind == SectionKind.Checklist && Checklist.Lines(items).Count == 0)
            {
                throw new HandoverException("checklist_items", s.Title);
            }
            return new TemplateSection
            {
                SortOrder = i,
                Title = Required(s.Title, 100, "section_title"),
                Kind = Enum.IsDefined(s.Kind) ? s.Kind : SectionKind.Notes,
                Guidance = Optional(s.Guidance, 300),
                Items = items,
                Required = s.Required,
            };
        }).ToList();

        var now = settings.Clock.UtcNow;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var template = id is null
            ? new HandoverTemplate { Name = name, CreatedUtc = now }
            : await db.Templates.Include(t => t.Sections).SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw new HandoverException("not_found");
        if (await db.Templates.AnyAsync(t => t.Name == name && t.Id != template.Id, ct))
        {
            throw new HandoverException("name_taken");
        }
        if (form.TeamId is { } teamId && !await db.Teams.AnyAsync(t => t.Id == teamId, ct))
        {
            throw new HandoverException("team");
        }
        template.Name = name;
        template.Description = description;
        template.TeamId = form.TeamId;
        template.IsActive = form.IsActive;
        template.Sections.Clear();
        template.Sections.AddRange(sections);
        if (id is null)
        {
            db.Templates.Add(template);
        }
        await db.SaveChangesAsync(ct);
        Audit.Add(db, actor, now, AuditActions.TemplateSaved, target: $"template:{template.Id.ToString(CultureInfo.InvariantCulture)}",
            detail: $"{template.Name}; sections {template.Sections.Count}");
        await db.SaveChangesAsync(ct);
        return template;
    }

    public async Task DeleteTemplateAsync(Actor actor, int id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        RequireSupervisor(actor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var template = await db.Templates.FindAsync([id], ct) ?? throw new HandoverException("not_found");
        db.Templates.Remove(template);
        Audit.Add(db, actor, settings.Clock.UtcNow, AuditActions.TemplateSaved, target: $"template:{id.ToString(CultureInfo.InvariantCulture)}",
            detail: "deleted: " + template.Name);
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<User>> UsersAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Users.AsNoTracking().Include(u => u.Memberships).ThenInclude(m => m.Team).OrderBy(u => u.Name).AsSplitQuery().ToListAsync(ct);
    }

    /// <summary>
    /// Creates or updates a user and their teams. Without local sign-in (single sign-on only) users cannot be created
    /// here and passwords cannot be set.
    /// </summary>
    public async Task<User> SaveUserAsync(Actor actor, int? id, UserForm form, bool localLogin = true, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(form);
        RequireAdmin(actor);
        if (!localLogin && (id is null || form.Password is not null))
        {
            throw new HandoverException("sso_only");
        }
        var name = Required(form.Name, 100, "name");
        var email = AccountService.NormalizeEmail(form.Email);
        if (email.Length is < 3 or > 255 || !System.Net.Mail.MailAddress.TryCreate(email, out _))
        {
            throw new HandoverException("email");
        }
        if ((id is null || form.Password is not null) && !AccountService.IsValidPassword(form.Password))
        {
            throw new HandoverException("password", AccountService.MinPasswordLength.ToString(CultureInfo.InvariantCulture));
        }
        if (!Enum.IsDefined(form.Role))
        {
            throw new HandoverException("role");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var user = id is null
            ? new User { Name = name, Email = email, CreatedUtc = settings.Clock.UtcNow }
            : await db.Users.Include(u => u.Memberships).SingleOrDefaultAsync(u => u.Id == id, ct) ?? throw new HandoverException("not_found");
        if (await db.Users.AnyAsync(u => u.Email == email && u.Id != user.Id, ct))
        {
            throw new HandoverException("email_taken");
        }
        if (user.Id == actor.UserId && (!form.IsActive || form.Role != UserRole.Admin))
        {
            throw new HandoverException("self");
        }

        // Ending the user's sessions when their access changes makes the change take effect at once.
        if (id is not null && (user.Role != form.Role || (user.IsActive && !form.IsActive)))
        {
            user.SecurityStamp = AccountService.NewToken();
        }
        user.Name = name;
        user.Email = email;
        user.Role = form.Role;
        user.Locale = Localization.Text.Normalize(form.Locale);
        user.IsActive = form.IsActive;
        if (form.Password is not null)
        {
            AccountService.SetPassword(user, form.Password);
        }
        var teams = await db.Teams.Where(t => form.TeamIds.Contains(t.Id)).Select(t => t.Id).ToListAsync(ct);
        user.Memberships.RemoveAll(m => !teams.Contains(m.TeamId));
        foreach (var teamId in teams.Where(t => user.Memberships.All(m => m.TeamId != t)))
        {
            user.Memberships.Add(new TeamMember { TeamId = teamId });
        }
        if (id is null)
        {
            db.Users.Add(user);
        }
        await db.SaveChangesAsync(ct);
        await EnsureAdminAsync(db, ct);
        Audit.Add(db, actor, settings.Clock.UtcNow, AuditActions.UserSaved, target: $"user:{user.Id.ToString(CultureInfo.InvariantCulture)}",
            detail: $"{user.Role}; {(user.IsActive ? "active" : "inactive")}; teams {user.Memberships.Count}");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return user;
    }

    /// <summary>
    /// Deletes a user who appears in no handover, amendment, follow-up or equipment problem. People in the records are
    /// deactivated instead, and can be deleted once the retention period has removed those records.
    /// </summary>
    public async Task DeleteUserAsync(Actor actor, int id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        RequireAdmin(actor);
        if (id == actor.UserId)
        {
            throw new HandoverException("self");
        }
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var user = await db.Users.FindAsync([id], ct) ?? throw new HandoverException("not_found");
        if (await InRecordsAsync(db, id, ct))
        {
            throw new HandoverException("user_in_records");
        }
        db.Users.Remove(user);
        await db.SaveChangesAsync(ct);
        await EnsureAdminAsync(db, ct);
        Audit.Add(db, actor, settings.Clock.UtcNow, AuditActions.UserDeleted, target: $"user:{id.ToString(CultureInfo.InvariantCulture)}");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public static async Task<bool> InRecordsAsync(HandoverDbContext db, int userId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        return await db.Handovers.AnyAsync(h => h.AuthorId == userId || h.RecipientId == userId || h.AcknowledgedById == userId, ct)
            || await db.Amendments.AnyAsync(a => a.AuthorId == userId || a.AcknowledgedById == userId, ct)
            || await db.FollowUps.AnyAsync(f => f.AssigneeId == userId || f.CompletedById == userId, ct)
            || await db.EquipmentProblems.AnyAsync(p => p.ReportedById == userId, ct);
    }

    public sealed record SettingsForm
    {
        public string OrganizationName { get; init; } = "";

        public string TimeZoneId { get; init; } = "Europe/Helsinki";

        public int HandoverRetentionDays { get; init; } = 730;

        public int AuditRetentionDays { get; init; } = 1095;
    }

    public async Task SaveSettingsAsync(Actor actor, SettingsForm form, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(form);
        RequireAdmin(actor);
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(form.TimeZoneId, out _))
        {
            throw new HandoverException("time_zone");
        }
        if (form.HandoverRetentionDays is < 30 or > 3650 || form.AuditRetentionDays is < 30 or > 3650)
        {
            throw new HandoverException("range");
        }
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var row = await db.Settings.SingleOrDefaultAsync(ct);
        if (row is null)
        {
            row = new Settings();
            db.Settings.Add(row);
        }
        row.OrganizationName = Optional(form.OrganizationName, 150) ?? "";
        row.TimeZoneId = form.TimeZoneId;
        row.HandoverRetentionDays = form.HandoverRetentionDays;
        row.AuditRetentionDays = form.AuditRetentionDays;
        Audit.Add(db, actor, settings.Clock.UtcNow, AuditActions.SettingsSaved,
            detail: string.Create(CultureInfo.InvariantCulture, $"{row.TimeZoneId}; handovers {row.HandoverRetentionDays} d; audit {row.AuditRetentionDays} d"));
        await db.SaveChangesAsync(ct);
        settings.Reload();
        changes.Publish(0);
    }

    /// <summary>The audit trail, the latest first, with optional filters.</summary>
    public async Task<List<AuditEntry>> AuditAsync(string? action, string? text, DateOnly? from, DateOnly? to, int max = 500, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var entries = db.AuditEntries.AsNoTracking();
        if (!string.IsNullOrEmpty(action))
        {
            entries = entries.Where(e => e.Action == action);
        }
        var clock = settings.Clock;
        if (from is { } f)
        {
            var start = clock.DayRange(f).Start;
            entries = entries.Where(e => e.Utc >= start);
        }
        if (to is { } t)
        {
            var end = clock.DayRange(t).End;
            entries = entries.Where(e => e.Utc < end);
        }
        // Text is matched in memory: SQLite's lower() only knows ASCII, and Finnish text has ä and ö.
        var words = HandoverService.Words(text);
        return await entries.OrderByDescending(e => e.Utc).ThenByDescending(e => e.Id).AsAsyncEnumerable()
            .Where(e => HandoverService.Matches(words, e.ActorName, e.Action, e.Target, e.Detail))
            .Take(Math.Clamp(max, 1, 5000)).ToListAsync(ct);
    }

    private static async Task EnsureAdminAsync(HandoverDbContext db, CancellationToken ct)
    {
        if (!await db.Users.AnyAsync(u => u.Role == UserRole.Admin && u.IsActive, ct))
        {
            throw new HandoverException("last_admin");
        }
    }

    private static void RequireSupervisor(Actor actor)
    {
        if (!actor.IsPerson || !actor.IsSupervisor)
        {
            throw new HandoverException("forbidden");
        }
    }

    private static void RequireAdmin(Actor actor)
    {
        if (!actor.IsAdmin)
        {
            throw new HandoverException("forbidden");
        }
    }

    private static string Required(string? value, int max, string key) => HandoverService.Required(value, max, key);

    private static string? Optional(string? value, int max) => HandoverService.Optional(value, max, "too_long");
}
