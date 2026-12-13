using System.Globalization;
using System.Text;
using HandoverLog.Data;
using HandoverLog.Domain;
using Microsoft.EntityFrameworkCore;

namespace HandoverLog.Handovers;

/// <summary>A handover with everything on its page, and what the person looking at it may do.</summary>
public sealed record HandoverView(
    Handover Handover,
    ZoneClock Clock,
    bool CanEdit,
    bool CanAcknowledge,
    bool CanAmend,
    IReadOnlySet<int> AmendmentsToAcknowledge,
    bool CanWorkOnFollowUps,
    IReadOnlyList<AuditEntry> Trail);

/// <summary>One page of the history.</summary>
public sealed record HistoryPage(IReadOnlyList<Handover> Items, int Total, int Page, int PageSize)
{
    public int Pages => Math.Max(1, (Total + PageSize - 1) / PageSize);
}

/// <summary>What waits for a person: handovers and amendments to acknowledge, drafts and follow-ups.</summary>
public sealed record Inbox(
    IReadOnlyList<Handover> ToAcknowledge,
    IReadOnlyList<Amendment> AmendmentsToAcknowledge,
    IReadOnlyList<Handover> Drafts,
    IReadOnlyList<FollowUp> MyFollowUps,
    IReadOnlyList<FollowUp> TeamFollowUps,
    IReadOnlyList<Handover> Recent);

/// <summary>
/// The handover workflow: writing, submitting, acknowledging and amending handovers, and the follow-ups. Every rule is
/// checked here on the server; every change writes the audit trail in the same transaction, and acknowledged handovers
/// are also protected by the database.
/// </summary>
public sealed class HandoverService(
    IDbContextFactory<HandoverDbContext> dbFactory,
    SettingsService settings,
    HandoverChanges changes,
    IHandoverNotifier notifier,
    IEventOutbox outbox)
{
    /// <summary>The teams a person may write handovers for: their own; supervisors and integrations: every active team.</summary>
    public async Task<List<Team>> WritableTeamsAsync(Actor actor, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var teams = db.Teams.AsNoTracking().Include(t => t.WorkAreas).Where(t => t.IsActive);
        if (!actor.SeesAllTeams)
        {
            teams = teams.Where(t => t.Members.Any(m => m.UserId == actor.UserId));
        }
        return await teams.OrderBy(t => t.Name).ToListAsync(ct);
    }

    /// <summary>The teams whose handovers the person sees (for filters).</summary>
    public async Task<List<Team>> VisibleTeamsAsync(Actor actor, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var teams = await Access.VisibleTeamsAsync(db, actor, ct);
        var query = db.Teams.AsNoTracking().Include(t => t.WorkAreas).AsQueryable();
        if (teams is not null)
        {
            query = query.Where(t => teams.Contains(t.Id));
        }
        return await query.OrderBy(t => t.Name).ToListAsync(ct);
    }

    /// <summary>The active members of a team, who can receive the handover or a follow-up.</summary>
    public async Task<List<User>> MembersAsync(int teamId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Users.AsNoTracking().Where(u => u.IsActive && u.Memberships.Any(m => m.TeamId == teamId))
            .OrderBy(u => u.Name).ToListAsync(ct);
    }

    /// <summary>The people who can get a follow-up of a team: its active members, and active supervisors and administrators.</summary>
    public async Task<List<User>> AssigneesAsync(int teamId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Users.AsNoTracking()
            .Where(u => u.IsActive && (u.Role >= UserRole.Supervisor || u.Memberships.Any(m => m.TeamId == teamId)))
            .OrderBy(u => u.Name).ToListAsync(ct);
    }

    /// <summary>The active templates for a team: its own and those for every team.</summary>
    public async Task<List<HandoverTemplate>> TemplatesAsync(int teamId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Templates.AsNoTracking().Include(t => t.Sections)
            .Where(t => t.IsActive && (t.TeamId == null || t.TeamId == teamId)).OrderBy(t => t.Name).ToListAsync(ct);
    }

    /// <summary>
    /// A new handover form for a team: the sections of the template, and a shift that ends now (rounded to a quarter
    /// of an hour) and started eight hours earlier.
    /// </summary>
    public async Task<HandoverForm> NewFormAsync(int teamId, int? templateId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var team = await db.Teams.AsNoTracking().SingleOrDefaultAsync(t => t.Id == teamId, ct);
        var clock = settings.ClockFor(team);
        var local = clock.LocalNow;
        var end = clock.ToUtc(new DateTime(local.Year, local.Month, local.Day, local.Hour, local.Minute / 15 * 15, 0), GapHandling.ShiftForward)!.Value;
        var form = new HandoverForm { TeamId = teamId, ShiftEndUtc = end, ShiftStartUtc = end.AddHours(-8) };
        if (templateId is { } id && await db.Templates.AsNoTracking().Include(t => t.Sections).SingleOrDefaultAsync(t => t.Id == id, ct) is { } template)
        {
            form.TemplateId = template.Id;
            form.Sections = [.. template.Sections.OrderBy(s => s.SortOrder).Select(s => new SectionForm
            {
                Title = s.Title,
                Kind = s.Kind,
                Guidance = s.Guidance,
                Required = s.Required,
                Items = [.. s.ItemList.Select(i => new ChecklistItemForm { Label = i })],
            })];
        }
        return form;
    }

    /// <summary>The form of an existing handover, for changing it.</summary>
    public static HandoverForm FormOf(Handover handover)
    {
        ArgumentNullException.ThrowIfNull(handover);
        return new HandoverForm
        {
            TeamId = handover.TeamId,
            WorkAreaId = handover.WorkAreaId,
            TemplateId = handover.TemplateId,
            Title = handover.Title,
            ShiftLabel = handover.ShiftLabel,
            ShiftStartUtc = handover.ShiftStartUtc,
            ShiftEndUtc = handover.ShiftEndUtc,
            Priority = handover.Priority,
            Summary = handover.Summary,
            RecipientId = handover.RecipientId,
            Sections = [.. handover.Sections.OrderBy(s => s.SortOrder).Select(s => new SectionForm
            {
                Title = s.Title,
                Kind = s.Kind,
                Guidance = s.Guidance,
                Required = s.Required,
                Text = s.Text,
                Items = [.. Checklist.Parse(s.Checklist).Select(i => new ChecklistItemForm { Label = i.Label, Checked = i.Checked })],
            })],
            Activities = [.. handover.Activities.OrderBy(a => a.SortOrder).Select(a => new ActivityForm { Text = a.Text, IsDone = a.IsDone, Note = a.Note })],
            FollowUps = [.. handover.FollowUps.OrderBy(f => f.SortOrder).Select(f => new FollowUpForm
            {
                Id = f.Id,
                Title = f.Title,
                Detail = f.Detail,
                AssigneeId = f.AssigneeId,
                DueDate = f.DueDate,
                Priority = f.Priority,
            })],
        };
    }

    /// <summary>Writes a new handover, as a draft or submitted at once. Returns its id.</summary>
    public async Task<Handover> CreateAsync(Actor actor, HandoverForm form, bool submit, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(form);
        if (!actor.IsPerson && !submit)
        {
            // Nobody would see an integration's draft.
            throw new HandoverException("forbidden");
        }

        var now = settings.Clock.UtcNow;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var team = await CheckFormAsync(db, actor, form, submit, null, ct);
        var handover = new Handover
        {
            Title = "",
            TeamId = team.Id,
            Team = team,
            TemplateId = form.TemplateId is { } templateId && await db.Templates.AnyAsync(t => t.Id == templateId, ct) ? templateId : null,
            AuthorId = actor.UserId,
            SourceName = actor.IsPerson ? null : Limit(form.SourceTitle ?? actor.Name, 100),
            SourceApp = form.SourceApp,
            SourceUrl = form.SourceUrl,
            Status = HandoverStatus.Draft,
            CreatedUtc = now,
            UpdatedUtc = now,
        };
        Apply(handover, form, now);
        if (form.WorkAreaId is { } areaId)
        {
            handover.WorkArea = await db.WorkAreas.SingleAsync(a => a.Id == areaId, ct);
        }
        db.Handovers.Add(handover);
        await db.SaveChangesAsync(ct);
        Audit.Add(db, actor, now, AuditActions.HandoverCreated, handover.Id, detail: handover.Title);

        var events = new List<HandoverEvent>();
        if (submit)
        {
            await SubmitAsync(db, actor, handover, now, events, ct);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        Changed(handover.Id, events);
        return handover;
    }

    /// <summary>
    /// Changes a draft or a submitted handover that has not been acknowledged yet (the author only), and submits a draft
    /// when asked. Refused when someone else changed or acknowledged it since <paramref name="expectedVersion"/>.
    /// </summary>
    public async Task UpdateAsync(Actor actor, int id, int expectedVersion, HandoverForm form, bool submit, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(form);
        var now = settings.Clock.UtcNow;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var handover = await LoadAsync(db, id, ct);
        var teams = await Access.VisibleTeamsAsync(db, actor, ct);
        if (!Access.CanSee(handover, actor, teams))
        {
            throw new HandoverException("not_found");
        }
        if (handover.Status == HandoverStatus.Acknowledged)
        {
            throw new HandoverException("locked");
        }
        if (!Access.CanEdit(handover, actor))
        {
            throw new HandoverException("forbidden");
        }
        if (handover.Version != expectedVersion)
        {
            throw new HandoverException("conflict");
        }

        var submitting = submit || handover.Status == HandoverStatus.Submitted;
        var team = await CheckFormAsync(db, actor, form, submitting, handover, ct);
        var before = Snapshot(handover);
        var assigneesBefore = handover.FollowUps.ToDictionary(f => f.Id, f => f.AssigneeId);
        handover.Team = team;
        handover.TeamId = team.Id;
        Apply(handover, form, now);
        handover.WorkArea = form.WorkAreaId is { } areaId ? await db.WorkAreas.SingleAsync(a => a.Id == areaId, ct) : null;
        handover.UpdatedUtc = now;
        handover.Version++;
        var changed = Differences(before, Snapshot(handover));

        var events = new List<HandoverEvent>();
        await SaveAsync(db, ct);
        if (changed.Length > 0)
        {
            Audit.Add(db, actor, now, AuditActions.HandoverUpdated, handover.Id, detail: changed);
        }
        if (handover.Status == HandoverStatus.Draft && submit)
        {
            await SubmitAsync(db, actor, handover, now, events, ct);
        }
        else if (handover.Status == HandoverStatus.Submitted)
        {
            // New or reassigned follow-ups of a submitted handover are announced like at submission.
            foreach (var followUp in handover.FollowUps.Where(f => f.AssigneeId is not null
                && (!assigneesBefore.TryGetValue(f.Id, out var previous) || previous != f.AssigneeId)))
            {
                events.Add(new HandoverEvent(HandoverEventKind.FollowUpAssigned, handover.Id, followUp.Id));
                await outbox.AddAsync(db, EventTypes.FollowUpAssigned, handover, followUp, null, now, ct);
            }
        }
        await SaveAsync(db, ct);
        await tx.CommitAsync(ct);
        Changed(handover.Id, events);
    }

    /// <summary>Deletes a draft (the author only). Submitted handovers are never deleted, except by the retention period.</summary>
    public async Task DeleteDraftAsync(Actor actor, int id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var handover = await db.Handovers.SingleOrDefaultAsync(h => h.Id == id, ct) ?? throw new HandoverException("not_found");
        if (handover.Status != HandoverStatus.Draft || handover.AuthorId != actor.UserId || actor.UserId is null)
        {
            throw new HandoverException(handover.AuthorId == actor.UserId ? "not_draft" : "not_found");
        }
        db.Handovers.Remove(handover);
        Audit.Add(db, actor, settings.Clock.UtcNow, AuditActions.HandoverDeleted, id, detail: handover.Title);
        await db.SaveChangesAsync(ct);
        changes.Publish(id);
    }

    /// <summary>
    /// Acknowledges a submitted handover: the person states that they have read it and taken over. With
    /// <paramref name="expectedVersion"/> the acknowledgement is refused if the handover changed after the person
    /// opened it, so that nobody acknowledges a text they have not seen. After this the handover is locked.
    /// </summary>
    public async Task AcknowledgeAsync(Actor actor, int id, int? expectedVersion, string? note, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var cleanNote = Optional(note, Handover.NoteMaxLength, "note");
        var now = settings.Clock.UtcNow;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var handover = await LoadAsync(db, id, ct);
        var teams = await Access.VisibleTeamsAsync(db, actor, ct);
        if (!Access.CanSee(handover, actor, teams))
        {
            throw new HandoverException("not_found");
        }
        if (handover.Status == HandoverStatus.Acknowledged)
        {
            throw new HandoverException("already_acknowledged");
        }
        if (handover.Status != HandoverStatus.Submitted)
        {
            throw new HandoverException("not_submitted");
        }
        if (!actor.IsPerson)
        {
            throw new HandoverException("acknowledge_person");
        }
        if (handover.AuthorId == actor.UserId)
        {
            throw new HandoverException("acknowledge_own");
        }
        if (!Access.CanAcknowledge(handover, actor, await Access.IsMemberAsync(db, handover.TeamId, actor.UserId, ct)))
        {
            throw new HandoverException("forbidden");
        }
        if (expectedVersion is { } version && handover.Version != version)
        {
            throw new HandoverException("conflict");
        }

        handover.Status = HandoverStatus.Acknowledged;
        handover.AcknowledgedUtc = now;
        handover.AcknowledgedById = actor.UserId;
        handover.AcknowledgementNote = cleanNote;
        handover.UpdatedUtc = now;
        handover.Version++;
        Audit.Add(db, actor, now, AuditActions.HandoverAcknowledged, handover.Id, detail: cleanNote);
        await outbox.AddAsync(db, EventTypes.HandoverAcknowledged, handover, null, null, now, ct);
        try
        {
            await SaveAsync(db, ct);
            await tx.CommitAsync(ct);
        }
        catch (HandoverException e) when (e.Key == "conflict")
        {
            // Someone else acknowledged or changed it at the same moment.
            await using var fresh = await dbFactory.CreateDbContextAsync(ct);
            var status = await fresh.Handovers.Where(h => h.Id == id).Select(h => h.Status).SingleAsync(ct);
            throw new HandoverException(status == HandoverStatus.Acknowledged ? "already_acknowledged" : "conflict");
        }
        Changed(handover.Id, [new HandoverEvent(HandoverEventKind.Acknowledged, handover.Id)]);
    }

    /// <summary>
    /// Adds a documented amendment to an acknowledged handover: a reason and the correction or addition. The handover
    /// itself is not changed; the amendment is shown with it and is acknowledged on its own.
    /// </summary>
    public async Task<Amendment> AmendAsync(Actor actor, int id, string reason, string text, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var cleanReason = Required(reason, Amendment.ReasonMaxLength, "reason");
        var cleanText = Required(text, Amendment.TextMaxLength, "amendment_text");
        var now = settings.Clock.UtcNow;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var handover = await LoadAsync(db, id, ct);
        var teams = await Access.VisibleTeamsAsync(db, actor, ct);
        if (!Access.CanSee(handover, actor, teams))
        {
            throw new HandoverException("not_found");
        }
        if (handover.Status != HandoverStatus.Acknowledged)
        {
            throw new HandoverException("amend_unlocked");
        }
        if (!Access.CanAmend(handover, actor))
        {
            throw new HandoverException("forbidden");
        }

        var amendment = new Amendment { HandoverId = handover.Id, AuthorId = actor.UserId, CreatedUtc = now, Reason = cleanReason, Text = cleanText };
        handover.Amendments.Add(amendment);
        handover.SearchText = SearchText(handover);
        handover.UpdatedUtc = now;
        handover.Version++;
        await SaveAsync(db, ct);
        Audit.Add(db, actor, now, AuditActions.HandoverAmended, handover.Id, $"amendment:{amendment.Id.ToString(CultureInfo.InvariantCulture)}", cleanReason);
        await outbox.AddAsync(db, EventTypes.HandoverAmended, handover, null, amendment, now, ct);
        await SaveAsync(db, ct);
        await tx.CommitAsync(ct);
        Changed(handover.Id, [new HandoverEvent(HandoverEventKind.Amended, handover.Id, AmendmentId: amendment.Id)]);
        return amendment;
    }

    /// <summary>Acknowledges an amendment, by someone other than its author who may acknowledge the handover.</summary>
    public async Task AcknowledgeAmendmentAsync(Actor actor, int amendmentId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var now = settings.Clock.UtcNow;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var amendment = await db.Amendments.Include(a => a.Handover).SingleOrDefaultAsync(a => a.Id == amendmentId, ct)
            ?? throw new HandoverException("not_found");
        var handover = amendment.Handover;
        var teams = await Access.VisibleTeamsAsync(db, actor, ct);
        if (!Access.CanSee(handover, actor, teams))
        {
            throw new HandoverException("not_found");
        }
        if (amendment.AcknowledgedUtc is not null)
        {
            throw new HandoverException("already_acknowledged");
        }
        if (amendment.AuthorId == actor.UserId)
        {
            throw new HandoverException("acknowledge_own");
        }
        if (!Access.CanAcknowledgeAmendment(handover, amendment, actor, await Access.IsMemberAsync(db, handover.TeamId, actor.UserId, ct)))
        {
            throw new HandoverException("forbidden");
        }

        // A conditional update: of two people at the same moment, only one acknowledges.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var updated = await db.Amendments.Where(a => a.Id == amendmentId && a.AcknowledgedUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.AcknowledgedUtc, now).SetProperty(a => a.AcknowledgedById, actor.UserId), ct);
        if (updated == 0)
        {
            throw new HandoverException("already_acknowledged");
        }
        Audit.Add(db, actor, now, AuditActions.AmendmentAcknowledged, handover.Id, $"amendment:{amendmentId.ToString(CultureInfo.InvariantCulture)}");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        changes.Publish(handover.Id);
    }

    public Task CompleteFollowUpAsync(Actor actor, int followUpId, string? note, CancellationToken ct = default) =>
        ChangeFollowUpAsync(actor, followUpId, FollowUpStatus.Done, note, null, null, ct);

    /// <summary>
    /// Marks a follow-up done because the task it was sent as is done in another app of the suite: the other app is
    /// the one who completed it, at the time it was done there (or now, if that is later).
    /// </summary>
    public Task CompleteFollowUpFromTaskAsync(int followUpId, string appName, DateTime? doneUtc, CancellationToken ct = default) =>
        ChangeFollowUpAsync(Actor.Integration(appName), followUpId, FollowUpStatus.Done, null, null, doneUtc, ct);

    /// <summary>
    /// Marks a follow-up done only if <paramref name="versionMatches"/> accepts its current version (the API's
    /// <c>If-Match</c>); otherwise refuses with <c>version_mismatch</c> and changes nothing. Null accepts any version.
    /// </summary>
    public Task CompleteFollowUpIfMatchAsync(Actor actor, int followUpId, string? note, Func<int, bool>? versionMatches, CancellationToken ct = default) =>
        ChangeFollowUpAsync(actor, followUpId, FollowUpStatus.Done, note, versionMatches, null, ct);

    public Task CancelFollowUpAsync(Actor actor, int followUpId, string? note, CancellationToken ct = default) =>
        ChangeFollowUpAsync(actor, followUpId, FollowUpStatus.Cancelled, note, null, null, ct);

    public Task ReopenFollowUpAsync(Actor actor, int followUpId, CancellationToken ct = default) =>
        ChangeFollowUpAsync(actor, followUpId, FollowUpStatus.Open, null, null, null, ct);

    /// <summary>Gives a follow-up of a submitted handover to another member of the team (or nobody), with a new due date.</summary>
    public async Task ReassignFollowUpAsync(Actor actor, int followUpId, int? assigneeId, DateOnly? dueDate, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var now = settings.Clock.UtcNow;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (followUp, handover) = await LoadFollowUpAsync(db, actor, followUpId, ct);
        if (followUp.Status != FollowUpStatus.Open)
        {
            throw new HandoverException("followup_closed");
        }
        if (assigneeId is { } assignee && !await IsAssignableAsync(db, handover.TeamId, assignee, ct))
        {
            throw new HandoverException("assignee");
        }
        CheckDue(dueDate, now);
        if (followUp.AssigneeId == assigneeId && followUp.DueDate == dueDate)
        {
            return;
        }

        var detail = new List<string>();
        var newAssignee = followUp.AssigneeId != assigneeId;
        if (newAssignee)
        {
            var name = assigneeId is null ? "–" : await db.Users.Where(u => u.Id == assigneeId).Select(u => u.Name).SingleAsync(ct);
            detail.Add("assignee: " + name);
        }
        if (followUp.DueDate != dueDate)
        {
            detail.Add("due: " + (dueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "–"));
        }
        followUp.AssigneeId = assigneeId;
        followUp.DueDate = dueDate;
        followUp.UpdatedUtc = now;
        followUp.Version++;
        Audit.Add(db, actor, now, AuditActions.FollowUpReassigned, handover.Id, FollowUpTarget(followUp), string.Join("; ", detail));
        var events = new List<HandoverEvent>();
        if (newAssignee && assigneeId is not null)
        {
            events.Add(new HandoverEvent(HandoverEventKind.FollowUpAssigned, handover.Id, followUp.Id));
            await outbox.AddAsync(db, EventTypes.FollowUpAssigned, handover, followUp, null, now, ct);
        }
        await SaveAsync(db, ct);
        await tx.CommitAsync(ct);
        Changed(handover.Id, events);
    }

    public async Task<HandoverView?> GetAsync(Actor actor, int id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var handover = await Details(db.Handovers.AsNoTracking()).AsSplitQuery().SingleOrDefaultAsync(h => h.Id == id, ct);
        var teams = await Access.VisibleTeamsAsync(db, actor, ct);
        if (handover is null || !Access.CanSee(handover, actor, teams))
        {
            return null;
        }
        var member = await Access.IsMemberAsync(db, handover.TeamId, actor.UserId, ct);
        var trail = await db.AuditEntries.AsNoTracking().Where(e => e.HandoverId == id).OrderBy(e => e.Utc).ThenBy(e => e.Id).ToListAsync(ct);
        return new HandoverView(
            handover,
            settings.ClockFor(handover.Team),
            Access.CanEdit(handover, actor),
            Access.CanAcknowledge(handover, actor, member),
            Access.CanAmend(handover, actor),
            handover.Amendments.Where(a => Access.CanAcknowledgeAmendment(handover, a, actor, member)).Select(a => a.Id).ToHashSet(),
            handover.Status != HandoverStatus.Draft && (actor.IsSupervisor || member),
            trail);
    }

    /// <summary>The searchable, chronological history: the latest shifts first.</summary>
    public async Task<HistoryPage> HistoryAsync(Actor actor, HistoryQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(query);
        var pageSize = Math.Clamp(query.PageSize, 1, 200);
        var page = Math.Max(1, query.Page);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var filtered = await FilterAsync(db, actor, query, ct);
        var total = await filtered.CountAsync(ct);
        var items = await filtered.Include(h => h.Team).Include(h => h.WorkArea).Include(h => h.Author).Include(h => h.AcknowledgedBy)
            .Include(h => h.FollowUps).Include(h => h.Amendments)
            .OrderByDescending(h => h.ShiftEndUtc).ThenByDescending(h => h.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).AsSplitQuery().ToListAsync(ct);
        return new HistoryPage(items, total, page, pageSize);
    }

    /// <summary>The handovers of a query with every detail, for the reports: at most <paramref name="max"/>, the latest first.</summary>
    public async Task<List<Handover>> ReportAsync(Actor actor, HistoryQuery query, int max, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(query);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var filtered = await FilterAsync(db, actor, query, ct);
        return await Details(filtered).OrderByDescending(h => h.ShiftEndUtc).ThenByDescending(h => h.Id).Take(max).AsSplitQuery().ToListAsync(ct);
    }

    /// <summary>The visible handovers that match the filters. Drafts appear only to their author.</summary>
    internal async Task<IQueryable<Handover>> FilterAsync(HandoverDbContext db, Actor actor, HistoryQuery query, CancellationToken ct)
    {
        var teams = await Access.VisibleTeamsAsync(db, actor, ct);
        var handovers = Access.Visible(db.Handovers.AsNoTracking(), actor, teams);
        if (query.TeamId is { } teamId)
        {
            handovers = handovers.Where(h => h.TeamId == teamId);
        }
        if (query.WorkAreaId is { } areaId)
        {
            handovers = handovers.Where(h => h.WorkAreaId == areaId);
        }
        if (query.Status is { } status)
        {
            handovers = handovers.Where(h => h.Status == status);
        }
        if (query.Priority is { } priority)
        {
            handovers = handovers.Where(h => h.Priority == priority);
        }
        if (query.AuthorId is { } authorId)
        {
            handovers = handovers.Where(h => h.AuthorId == authorId);
        }
        var clock = settings.Clock;
        if (query.From is { } from)
        {
            var start = clock.DayRange(from).Start;
            handovers = handovers.Where(h => h.ShiftEndUtc >= start);
        }
        if (query.To is { } to)
        {
            var end = clock.DayRange(to).End;
            handovers = handovers.Where(h => h.ShiftEndUtc < end);
        }
        if (query.OpenFollowUps)
        {
            handovers = handovers.Where(h => h.FollowUps.Any(f => f.Status == FollowUpStatus.Open));
        }
        foreach (var word in Words(query.Text))
        {
            handovers = handovers.Where(h => h.SearchText.Contains(word));
        }
        return handovers;
    }

    /// <summary>What waits for the person.</summary>
    public async Task<Inbox> InboxAsync(Actor actor, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var userId = actor.UserId ?? 0;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var memberOf = await db.TeamMembers.Where(m => m.UserId == userId).Select(m => m.TeamId).ToListAsync(ct);

        var toAcknowledge = await db.Handovers.AsNoTracking().Include(h => h.Team).Include(h => h.WorkArea).Include(h => h.Author).Include(h => h.FollowUps)
            .Where(h => h.Status == HandoverStatus.Submitted && h.AuthorId != userId
                && (h.RecipientId == userId || (h.RecipientId == null && memberOf.Contains(h.TeamId))))
            .OrderByDescending(h => h.Priority).ThenBy(h => h.SubmittedUtc).AsSplitQuery().ToListAsync(ct);

        var amendments = await db.Amendments.AsNoTracking().Include(a => a.Handover).ThenInclude(h => h.Team).Include(a => a.Author)
            .Where(a => a.AcknowledgedUtc == null && a.AuthorId != userId
                && (a.Handover.AcknowledgedById == userId || a.Handover.RecipientId == userId
                    || (a.Handover.RecipientId == null && memberOf.Contains(a.Handover.TeamId))))
            .OrderBy(a => a.CreatedUtc).ToListAsync(ct);

        var drafts = await db.Handovers.AsNoTracking().Include(h => h.Team)
            .Where(h => h.Status == HandoverStatus.Draft && h.AuthorId == userId).OrderByDescending(h => h.UpdatedUtc).ToListAsync(ct);

        var mine = await OpenFollowUps(db).Where(f => f.AssigneeId == userId).ToListAsync(ct);
        var team = await OpenFollowUps(db).Where(f => f.AssigneeId == null && memberOf.Contains(f.Handover.TeamId)).ToListAsync(ct);

        var teams = await Access.VisibleTeamsAsync(db, actor, ct);
        var recent = await Access.Visible(db.Handovers.AsNoTracking(), actor, teams).Where(h => h.Status != HandoverStatus.Draft)
            .Include(h => h.Team).Include(h => h.WorkArea).Include(h => h.Author).Include(h => h.AcknowledgedBy).Include(h => h.FollowUps)
            .OrderByDescending(h => h.ShiftEndUtc).ThenByDescending(h => h.Id).Take(8).AsSplitQuery().ToListAsync(ct);

        return new Inbox(toAcknowledge, amendments, drafts, SortFollowUps(mine), SortFollowUps(team), recent);
    }

    /// <summary>The follow-ups of the visible, submitted handovers that match the filters, the most urgent first.</summary>
    public async Task<List<FollowUp>> FollowUpsAsync(Actor actor, FollowUpQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(query);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var teams = await Access.VisibleTeamsAsync(db, actor, ct);
        var followUps = db.FollowUps.AsNoTracking().Include(f => f.Handover).ThenInclude(h => h.Team).Include(f => f.Assignee).Include(f => f.CompletedBy)
            .Include(f => f.Tasks)
            .Where(f => f.Handover.Status != HandoverStatus.Draft);
        if (teams is not null)
        {
            followUps = followUps.Where(f => teams.Contains(f.Handover.TeamId));
        }
        if (query.TeamId is { } teamId)
        {
            followUps = followUps.Where(f => f.Handover.TeamId == teamId);
        }
        if (query.AssigneeId is { } assigneeId)
        {
            followUps = followUps.Where(f => f.AssigneeId == assigneeId);
        }
        if (query.Unassigned)
        {
            followUps = followUps.Where(f => f.AssigneeId == null);
        }
        if (query.Status is { } status)
        {
            followUps = followUps.Where(f => f.Status == status);
        }
        if (query.DueBy is { } dueBy)
        {
            followUps = followUps.Where(f => f.DueDate != null && f.DueDate <= dueBy);
        }
        // Text is matched in memory: SQLite's lower() only knows ASCII, and Finnish text has ä and ö.
        var words = Words(query.Text);
        var list = await followUps.OrderBy(f => f.Id).AsAsyncEnumerable()
            .Where(f => Matches(words, f.Title, f.Detail))
            .Take(Math.Clamp(query.Max, 1, 5000)).ToListAsync(ct);
        return SortFollowUps(list);
    }

    /// <summary>Open first; then overdue and due dates first, the most urgent first.</summary>
    public static List<FollowUp> SortFollowUps(IEnumerable<FollowUp> followUps) =>
        [.. followUps.OrderBy(f => f.Status).ThenBy(f => f.DueDate ?? DateOnly.MaxValue).ThenByDescending(f => f.Priority).ThenBy(f => f.Id)];

    /// <summary>The text of a handover in lower case, for searching: its fields, sections, activities, follow-ups and amendments.</summary>
    public static string SearchText(Handover handover)
    {
        ArgumentNullException.ThrowIfNull(handover);
        var text = new StringBuilder();
        void Add(string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                text.Append(value.Trim()).Append('\n');
            }
        }
        Add(handover.Title);
        Add(handover.ShiftLabel);
        Add(handover.Summary);
        Add(handover.SourceName);
        foreach (var section in handover.Sections)
        {
            Add(section.Title);
            Add(section.Text);
            Add(section.Checklist);
        }
        foreach (var activity in handover.Activities)
        {
            Add(activity.Text);
            Add(activity.Note);
        }
        foreach (var followUp in handover.FollowUps)
        {
            Add(followUp.Title);
            Add(followUp.Detail);
        }
        foreach (var amendment in handover.Amendments)
        {
            Add(amendment.Reason);
            Add(amendment.Text);
        }
        return text.ToString().ToLowerInvariant();
    }

    /// <summary>The words of a search, in lower case: every one must match. At most eight.</summary>
    public static List<string> Words(string? text) =>
        [.. (text ?? "").ToLowerInvariant().Split([' ', '\t', '\n', ','], StringSplitOptions.RemoveEmptyEntries).Distinct().Take(8)];

    /// <summary>Whether every word is found in one of the texts, ignoring case.</summary>
    public static bool Matches(IReadOnlyCollection<string> words, params string?[] texts) =>
        words.All(word => texts.Any(t => t != null && t.Contains(word, StringComparison.OrdinalIgnoreCase)));

    internal static IQueryable<Handover> Details(IQueryable<Handover> handovers) =>
        handovers.Include(h => h.Team).Include(h => h.WorkArea).Include(h => h.Template).Include(h => h.Author).Include(h => h.Recipient)
            .Include(h => h.AcknowledgedBy).Include(h => h.Sections).Include(h => h.Activities)
            .Include(h => h.FollowUps).ThenInclude(f => f.Assignee).Include(h => h.FollowUps).ThenInclude(f => f.CompletedBy)
            .Include(h => h.FollowUps).ThenInclude(f => f.Tasks)
            .Include(h => h.Amendments).ThenInclude(a => a.Author).Include(h => h.Amendments).ThenInclude(a => a.AcknowledgedBy);

    private static IQueryable<FollowUp> OpenFollowUps(HandoverDbContext db) =>
        db.FollowUps.AsNoTracking().Include(f => f.Handover).ThenInclude(h => h.Team).Include(f => f.Assignee).Include(f => f.Tasks)
            .Where(f => f.Status == FollowUpStatus.Open && f.Handover.Status != HandoverStatus.Draft);

    private async Task ChangeFollowUpAsync(Actor actor, int followUpId, FollowUpStatus status, string? note, Func<int, bool>? versionMatches,
        DateTime? completedUtc, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var cleanNote = Optional(note, Handover.NoteMaxLength, "note");
        var now = settings.Clock.UtcNow;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (followUp, handover) = await LoadFollowUpAsync(db, actor, followUpId, ct);
        if (versionMatches is not null && !versionMatches(followUp.Version))
        {
            // The caller read another version. The version is a concurrency token, so a change by someone else between
            // this check and the save is refused too ("conflict").
            throw new HandoverException("version_mismatch");
        }
        if (followUp.Status == status)
        {
            // Done twice (for example a retried request) is done once.
            return;
        }
        if (status != FollowUpStatus.Open && followUp.Status != FollowUpStatus.Open)
        {
            throw new HandoverException("followup_closed");
        }

        followUp.Status = status;
        followUp.CompletedUtc = status == FollowUpStatus.Open ? null : completedUtc is { } at && at < now ? at : now;
        followUp.CompletedById = status == FollowUpStatus.Open ? null : actor.UserId;
        followUp.CompletionNote = status == FollowUpStatus.Open ? null : cleanNote;
        followUp.UpdatedUtc = now;
        followUp.Version++;
        var action = status switch
        {
            FollowUpStatus.Done => AuditActions.FollowUpCompleted,
            FollowUpStatus.Cancelled => AuditActions.FollowUpCancelled,
            _ => AuditActions.FollowUpReopened,
        };
        Audit.Add(db, actor, now, action, handover.Id, FollowUpTarget(followUp), cleanNote is null ? followUp.Title : $"{followUp.Title}: {cleanNote}");
        var events = new List<HandoverEvent>();
        if (status == FollowUpStatus.Done)
        {
            events.Add(new HandoverEvent(HandoverEventKind.FollowUpCompleted, handover.Id, followUp.Id));
            await outbox.AddAsync(db, EventTypes.FollowUpCompleted, handover, followUp, null, now, ct);
        }
        await SaveAsync(db, ct);
        await tx.CommitAsync(ct);
        Changed(handover.Id, events);
    }

    private static async Task<(FollowUp FollowUp, Handover Handover)> LoadFollowUpAsync(HandoverDbContext db, Actor actor, int followUpId,
        CancellationToken ct)
    {
        var followUp = await db.FollowUps.Include(f => f.Handover).ThenInclude(h => h.Team).Include(f => f.Handover).ThenInclude(h => h.WorkArea)
            .SingleOrDefaultAsync(f => f.Id == followUpId, ct) ?? throw new HandoverException("not_found");
        var handover = followUp.Handover;
        var teams = await Access.VisibleTeamsAsync(db, actor, ct);
        if (!Access.CanSee(handover, actor, teams) || handover.Status == HandoverStatus.Draft)
        {
            throw new HandoverException("not_found");
        }
        if (!Access.CanWorkOn(followUp, handover, actor, await Access.IsMemberAsync(db, handover.TeamId, actor.UserId, ct)))
        {
            throw new HandoverException("forbidden");
        }
        return (followUp, handover);
    }

    /// <summary>The audit entries' target of a follow-up, such as "followup:12".</summary>
    public static string FollowUpTarget(FollowUp followUp) => $"followup:{followUp.Id.ToString(CultureInfo.InvariantCulture)}";

    private static async Task<Handover> LoadAsync(HandoverDbContext db, int id, CancellationToken ct) =>
        await db.Handovers.Include(h => h.Team).Include(h => h.WorkArea).Include(h => h.Sections).Include(h => h.Activities)
            .Include(h => h.FollowUps).Include(h => h.Amendments).AsSplitQuery().SingleOrDefaultAsync(h => h.Id == id, ct)
        ?? throw new HandoverException("not_found");

    /// <summary>Submits: checks the required sections, then announces the handover and its assigned follow-ups.</summary>
    private async Task SubmitAsync(HandoverDbContext db, Actor actor, Handover handover, DateTime now, List<HandoverEvent> events, CancellationToken ct)
    {
        handover.Status = HandoverStatus.Submitted;
        handover.SubmittedUtc = now;
        handover.UpdatedUtc = now;
        Audit.Add(db, actor, now, AuditActions.HandoverSubmitted, handover.Id);
        events.Add(new HandoverEvent(HandoverEventKind.Submitted, handover.Id));
        await outbox.AddAsync(db, EventTypes.HandoverSubmitted, handover, null, null, now, ct);
        foreach (var followUp in handover.FollowUps.Where(f => f.AssigneeId is not null))
        {
            events.Add(new HandoverEvent(HandoverEventKind.FollowUpAssigned, handover.Id, followUp.Id));
            await outbox.AddAsync(db, EventTypes.FollowUpAssigned, handover, followUp, null, now, ct);
        }
    }

    /// <summary>Checks a form as a whole; returns the team. With <paramref name="submitting"/> the required sections must be filled in.</summary>
    private async Task<Team> CheckFormAsync(HandoverDbContext db, Actor actor, HandoverForm form, bool submitting, Handover? existing, CancellationToken ct)
    {
        var team = await db.Teams.SingleOrDefaultAsync(t => t.Id == form.TeamId, ct) ?? throw new HandoverException("team");
        var sameTeam = existing?.TeamId == team.Id;
        if ((!team.IsActive && !sameTeam) || (!actor.SeesAllTeams && !await Access.IsMemberAsync(db, team.Id, actor.UserId, ct)))
        {
            throw new HandoverException("team");
        }
        if (form.WorkAreaId is { } areaId
            && !await db.WorkAreas.AnyAsync(a => a.Id == areaId && a.TeamId == team.Id && (a.IsActive || (existing != null && existing.WorkAreaId == areaId)), ct))
        {
            throw new HandoverException("work_area");
        }

        form.Title = Required(form.Title, Handover.TitleMaxLength, "title");
        form.ShiftLabel = Optional(form.ShiftLabel, Handover.ShiftLabelMaxLength, "too_long");
        form.Summary = Optional(form.Summary, Handover.SummaryMaxLength, "too_long");
        if (form.ShiftStartUtc.Kind != DateTimeKind.Utc || form.ShiftEndUtc.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException("Shift times must be UTC.", nameof(form));
        }
        if (form.ShiftEndUtc <= form.ShiftStartUtc || form.ShiftEndUtc - form.ShiftStartUtc > HandoverForm.MaxShift)
        {
            throw new HandoverException("shift");
        }
        var now = settings.Clock.UtcNow;
        if (form.ShiftStartUtc > now.AddDays(1))
        {
            throw new HandoverException("shift_future");
        }
        if (form.RecipientId is { } recipient
            && (recipient == actor.UserId || !await db.Users.AnyAsync(u => u.Id == recipient && u.IsActive && u.Memberships.Any(m => m.TeamId == team.Id), ct)))
        {
            throw new HandoverException("recipient");
        }

        if (form.Sections.Count > HandoverForm.MaxSections || form.Activities.Count > HandoverForm.MaxActivities
            || form.FollowUps.Count > HandoverForm.MaxFollowUps)
        {
            throw new HandoverException("too_many");
        }
        foreach (var section in form.Sections)
        {
            section.Title = Required(section.Title, 100, "section_title");
            section.Guidance = Optional(section.Guidance, 300, "too_long");
            section.Text = section.Kind == SectionKind.Notes ? Optional(section.Text, 4000, "too_long") : null;
            section.Items = section.Kind == SectionKind.Checklist ? [.. section.Items.Where(i => !string.IsNullOrWhiteSpace(i.Label))] : [];
            if (section.Items.Count > 50 || section.Items.Any(i => i.Label.Trim().Length > 200))
            {
                throw new HandoverException("too_long");
            }
            if (submitting && section.Required
                && ((section.Kind == SectionKind.Notes && section.Text is null) || (section.Kind == SectionKind.Checklist && section.Items.Any(i => !i.Checked))))
            {
                throw new HandoverException("required_section", section.Title);
            }
        }
        foreach (var activity in form.Activities)
        {
            activity.Text = Required(activity.Text, 300, "activity");
            activity.Note = Optional(activity.Note, Handover.NoteMaxLength, "too_long");
        }

        var existingFollowUps = existing?.FollowUps.ToDictionary(f => f.Id) ?? [];
        var assignable = await AssignableAsync(db, team.Id, ct);
        foreach (var followUp in form.FollowUps)
        {
            followUp.Title = Required(followUp.Title, FollowUp.TitleMaxLength, "followup_title");
            followUp.Detail = Optional(followUp.Detail, FollowUp.DetailMaxLength, "too_long");
            if (followUp.Id is { } followUpId && !existingFollowUps.ContainsKey(followUpId))
            {
                throw new HandoverException("not_found");
            }
            var unchanged = followUp.Id is { } kept && existingFollowUps[kept].AssigneeId == followUp.AssigneeId;
            if (followUp.AssigneeId is { } assignee && !unchanged && !assignable.Contains(assignee))
            {
                throw new HandoverException("assignee");
            }
            if (!(followUp.Id is { } same && existingFollowUps[same].DueDate == followUp.DueDate))
            {
                CheckDue(followUp.DueDate, now);
            }
        }
        // Follow-ups that someone already completed or cancelled stay with the handover.
        var keptIds = form.FollowUps.Where(f => f.Id is not null).Select(f => f.Id!.Value).ToHashSet();
        if (existing is not null && existing.FollowUps.Any(f => f.Status != FollowUpStatus.Open && !keptIds.Contains(f.Id)))
        {
            throw new HandoverException("followup_closed");
        }
        return team;
    }

    private static async Task<bool> IsAssignableAsync(HandoverDbContext db, int teamId, int userId, CancellationToken ct) =>
        (await AssignableAsync(db, teamId, ct)).Contains(userId);

    /// <summary>The people who can get a follow-up of the team: its active members, and active supervisors and administrators.</summary>
    private static async Task<HashSet<int>> AssignableAsync(HandoverDbContext db, int teamId, CancellationToken ct) =>
        [.. await db.Users.Where(u => u.IsActive && (u.Role >= UserRole.Supervisor || u.Memberships.Any(m => m.TeamId == teamId)))
            .Select(u => u.Id).ToListAsync(ct)];

    private static void CheckDue(DateOnly? due, DateTime now)
    {
        var today = DateOnly.FromDateTime(now);
        if (due is { } date && (date < today.AddYears(-1) || date > today.AddYears(2)))
        {
            throw new HandoverException("due");
        }
    }

    /// <summary>Copies a checked form into the handover and its sections, activities and follow-ups.</summary>
    private static void Apply(Handover handover, HandoverForm form, DateTime now)
    {
        handover.Title = form.Title;
        handover.ShiftLabel = form.ShiftLabel;
        handover.ShiftStartUtc = form.ShiftStartUtc;
        handover.ShiftEndUtc = form.ShiftEndUtc;
        handover.Priority = Enum.IsDefined(form.Priority) ? form.Priority : Priority.Normal;
        handover.Summary = form.Summary;
        handover.RecipientId = form.RecipientId;
        handover.WorkAreaId = form.WorkAreaId;

        handover.Sections.Clear();
        handover.Sections.AddRange(form.Sections.Select((s, i) => new HandoverSection
        {
            SortOrder = i,
            Title = s.Title,
            Kind = s.Kind,
            Guidance = s.Guidance,
            Required = s.Required,
            Text = s.Text,
            Checklist = s.Kind == SectionKind.Checklist ? Checklist.Write(s.Items.Select(item => new Checklist.Item(item.Label, item.Checked))) : null,
        }));
        handover.Activities.Clear();
        handover.Activities.AddRange(form.Activities.Select((a, i) => new HandoverActivity { SortOrder = i, Text = a.Text, IsDone = a.IsDone, Note = a.Note }));

        var existing = handover.FollowUps.ToDictionary(f => f.Id);
        var kept = new HashSet<int>();
        foreach (var (f, i) in form.FollowUps.Select((f, i) => (f, i)))
        {
            if (f.Id is { } id && existing.TryGetValue(id, out var followUp))
            {
                kept.Add(id);
                if (followUp.Title != f.Title || followUp.Detail != f.Detail || followUp.AssigneeId != f.AssigneeId || followUp.DueDate != f.DueDate
                    || followUp.Priority != f.Priority || followUp.SortOrder != i)
                {
                    (followUp.Title, followUp.Detail, followUp.AssigneeId, followUp.DueDate, followUp.Priority, followUp.SortOrder) =
                        (f.Title, f.Detail, f.AssigneeId, f.DueDate, f.Priority, i);
                    followUp.UpdatedUtc = now;
                    followUp.Version++;
                }
            }
            else
            {
                handover.FollowUps.Add(new FollowUp
                {
                    SortOrder = i,
                    Title = f.Title,
                    Detail = f.Detail,
                    AssigneeId = f.AssigneeId,
                    DueDate = f.DueDate,
                    Priority = Enum.IsDefined(f.Priority) ? f.Priority : Priority.Normal,
                    CreatedUtc = now,
                    UpdatedUtc = now,
                });
            }
        }
        handover.FollowUps.RemoveAll(f => f.Id != 0 && !kept.Contains(f.Id));
        handover.SearchText = SearchText(handover);
    }

    private static Dictionary<string, string> Snapshot(Handover h) => new()
    {
        ["team"] = h.TeamId.ToString(CultureInfo.InvariantCulture),
        ["work area"] = h.WorkAreaId?.ToString(CultureInfo.InvariantCulture) ?? "",
        ["title"] = h.Title,
        ["shift"] = $"{h.ShiftLabel}|{h.ShiftStartUtc:O}|{h.ShiftEndUtc:O}",
        ["priority"] = h.Priority.ToString(),
        ["summary"] = h.Summary ?? "",
        ["recipient"] = h.RecipientId?.ToString(CultureInfo.InvariantCulture) ?? "",
        ["sections"] = string.Join("\u001f", h.Sections.OrderBy(s => s.SortOrder).Select(s => $"{s.Title}|{s.Text}|{s.Checklist}")),
        ["activities"] = string.Join("\u001f", h.Activities.OrderBy(a => a.SortOrder).Select(a => $"{a.Text}|{a.IsDone}|{a.Note}")),
        ["follow-ups"] = string.Join("\u001f", h.FollowUps.OrderBy(f => f.SortOrder).Select(f => $"{f.Title}|{f.Detail}|{f.AssigneeId}|{f.DueDate}|{f.Priority}")),
    };

    /// <summary>The names of the parts that changed, for the audit trail: "title, activities".</summary>
    private static string Differences(Dictionary<string, string> before, Dictionary<string, string> after) =>
        string.Join(", ", before.Where(kv => after[kv.Key] != kv.Value).Select(kv => kv.Key));

    /// <summary>Saves, turning the database's refusals into <see cref="HandoverException"/>s.</summary>
    internal static async Task SaveAsync(HandoverDbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new HandoverException("conflict");
        }
        catch (DbUpdateException e) when (DatabaseErrors.IsLocked(e) || DatabaseErrors.IsAppendOnly(e))
        {
            throw new HandoverException("locked");
        }
    }

    private void Changed(int handoverId, IReadOnlyList<HandoverEvent> events)
    {
        changes.Publish(handoverId);
        foreach (var e in events)
        {
            notifier.Enqueue(e);
        }
    }

    internal static string Required(string? value, int max, string key)
    {
        var clean = (value ?? "").Trim();
        return clean.Length == 0 || clean.Length > max ? throw new HandoverException(key) : clean;
    }

    internal static string? Optional(string? value, int max, string key)
    {
        var clean = value?.Trim();
        if (clean?.Length > max)
        {
            throw new HandoverException(key == "note" ? "too_long" : key);
        }
        return string.IsNullOrEmpty(clean) ? null : clean;
    }

    private static string Limit(string value, int max) => value.Length <= max ? value : value[..max];
}
