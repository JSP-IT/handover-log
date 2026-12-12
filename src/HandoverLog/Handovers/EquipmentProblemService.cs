using System.Globalization;
using System.Security.Claims;
using HandoverLog.Data;
using HandoverLog.Domain;
using HandoverLog.Suite;
using Microsoft.EntityFrameworkCore;

namespace HandoverLog.Handovers;

/// <summary>A new equipment problem: the item found in Equipment Checkout, the kind and a note.</summary>
public sealed record EquipmentProblemForm(EquipmentItem? Item, EquipmentProblemKind Kind, string? Note, bool TakeOutOfUse);

/// <summary>What came of reporting a problem: the stored problem and the answer of Equipment Checkout.</summary>
public sealed record EquipmentProblemOutcome(EquipmentProblem Problem, EquipmentReportResult Result);

/// <summary>
/// Broken and missing items noted in a handover, reported to Equipment Checkout (JSP-IT Business Suite). A problem is
/// stored first and then reported as the signed-in person; when Equipment Checkout cannot be reached or refuses, the
/// problem stays with the reason, and trying again sends the same report with the same idempotency key. Anyone who can
/// open a submitted handover may report, also after it has been acknowledged: a problem is work done after the shift,
/// not part of the handover's text.
/// </summary>
public sealed class EquipmentProblemService(
    IDbContextFactory<HandoverDbContext> dbFactory,
    SettingsService settings,
    HandoverChanges changes,
    EquipmentCheckout checkout,
    SuiteSettings suite)
{
    /// <summary>Reporting is available: SUITE_EQUIPMENT_URL is set and single sign-on is on.</summary>
    public bool Enabled => checkout.Enabled;

    /// <summary>The problems of a handover, oldest first, or null when the person cannot open the handover.</summary>
    public async Task<IReadOnlyList<EquipmentProblem>?> ListAsync(Actor actor, int handoverId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var handover = await db.Handovers.AsNoTracking().SingleOrDefaultAsync(h => h.Id == handoverId, ct);
        if (handover is null || !Access.CanSee(handover, actor, await Access.VisibleTeamsAsync(db, actor, ct)))
        {
            return null;
        }

        return await db.EquipmentProblems.AsNoTracking().Include(p => p.ReportedBy)
            .Where(p => p.HandoverId == handoverId).OrderBy(p => p.CreatedUtc).ThenBy(p => p.Id).ToListAsync(ct);
    }

    /// <summary>Finds items in Equipment Checkout, as the person.</summary>
    public Task<EquipmentSearchResult> SearchAsync(ClaimsPrincipal user, string? query, CancellationToken ct = default) =>
        checkout.SearchAsync(user, query, ct);

    /// <summary>Stores a problem with the handover, writes the audit trail, and reports it to Equipment Checkout.</summary>
    public async Task<EquipmentProblemOutcome> ReportAsync(ClaimsPrincipal user, Actor actor, int handoverId, EquipmentProblemForm form,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(form);
        if (!Enabled)
        {
            throw new HandoverException("equipment_off");
        }
        if (form.Item is not { } item || !EquipmentCheckout.ValidRef(item.Id)
            || item.AssetTag.Length is 0 or > EquipmentProblem.TagMaxLength || item.Name.Length is 0 or > EquipmentProblem.NameMaxLength)
        {
            throw new HandoverException("equipment_item");
        }
        if (!Enum.IsDefined(form.Kind))
        {
            throw new HandoverException("equipment_kind");
        }
        var note = HandoverService.Optional(form.Note, EquipmentProblem.NoteMaxLength, "note");

        var now = settings.Clock.UtcNow;
        EquipmentProblem problem;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var handover = await db.Handovers.AsNoTracking().Include(h => h.Team).SingleOrDefaultAsync(h => h.Id == handoverId, ct);
            if (handover is null || !Access.CanSee(handover, actor, await Access.VisibleTeamsAsync(db, actor, ct)))
            {
                throw new HandoverException("not_found");
            }
            if (!actor.IsPerson)
            {
                throw new HandoverException("forbidden");
            }
            if (handover.Status == HandoverStatus.Draft)
            {
                throw new HandoverException("equipment_draft");
            }

            problem = new EquipmentProblem
            {
                HandoverId = handover.Id,
                Kind = form.Kind,
                Note = note,
                TakeOutOfUse = form.TakeOutOfUse,
                ItemId = item.Id,
                ItemTag = item.AssetTag,
                ItemName = item.Name,
                ItemUrl = EquipmentCheckout.ValidUrl(item.Url) ? item.Url : null,
                SourceTitle = SourceTitle(handover, settings.ClockFor(handover.Team)),
                ReportedById = actor.UserId,
                CreatedUtc = now,
                IsDemo = handover.IsDemo,
            };

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            db.EquipmentProblems.Add(problem);
            await db.SaveChangesAsync(ct);
            Audit.Add(db, actor, now, AuditActions.EquipmentReported, handover.Id, Target(problem),
                $"{problem.ItemTag} {problem.ItemName}", handover.IsDemo);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        changes.Publish(handoverId);
        return await SendAsync(user, problem, ct);
    }

    /// <summary>Tries again to report a problem that Equipment Checkout does not have yet, with the same idempotency key.</summary>
    public async Task<EquipmentProblemOutcome> RetryAsync(ClaimsPrincipal user, Actor actor, int problemId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(actor);
        EquipmentProblem? problem;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            problem = await db.EquipmentProblems.AsNoTracking().Include(p => p.Handover).SingleOrDefaultAsync(p => p.Id == problemId, ct);
            if (problem is null || !Access.CanSee(problem.Handover, actor, await Access.VisibleTeamsAsync(db, actor, ct)))
            {
                throw new HandoverException("not_found");
            }
        }
        if (!actor.IsPerson)
        {
            throw new HandoverException("forbidden");
        }
        if (problem.IsLinked)
        {
            return new EquipmentProblemOutcome(problem, EquipmentReportResult.Of(EquipmentState.Linked));
        }
        if (!Enabled)
        {
            throw new HandoverException("equipment_off");
        }

        return await SendAsync(user, problem, ct);
    }

    /// <summary>The report sent for a problem: always the same for the same problem, so a repeat matches the first try.</summary>
    public EquipmentReportRequest Request(EquipmentProblem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        return new EquipmentReportRequest(problem.Uid, problem.ItemId, problem.Kind, problem.Note, problem.TakeOutOfUse, problem.SourceTitle,
            suite.PublicUrl.Length > 0 ? $"{suite.PublicUrl}/handovers/{problem.HandoverId.ToString(CultureInfo.InvariantCulture)}" : null);
    }

    /// <summary>The audit target of a problem, "equipmentproblem:12".</summary>
    public static string Target(EquipmentProblem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        return $"equipmentproblem:{problem.Id.ToString(CultureInfo.InvariantCulture)}";
    }

    /// <summary>The handover named in the report: its title and the local date of the shift's end, such as "Evening shift 12.12.2026".</summary>
    public static string SourceTitle(Handover handover, ZoneClock clock)
    {
        ArgumentNullException.ThrowIfNull(handover);
        ArgumentNullException.ThrowIfNull(clock);
        var date = clock.LocalDate(handover.ShiftEndUtc).ToString("d.M.yyyy", CultureInfo.InvariantCulture);
        var title = EquipmentCheckout.Clean(handover.Title);
        return EquipmentCheckout.Limit(title, EquipmentProblem.SourceTitleMaxLength - date.Length - 1) + " " + date;
    }

    /// <summary>The message key part of a state: "sign_in", "no_access", "unsupported", "unavailable" or "refused".</summary>
    public static string ErrorKey(EquipmentState state) => state switch
    {
        EquipmentState.SignIn => "sign_in",
        EquipmentState.NoAccess => "no_access",
        EquipmentState.Unsupported => "unsupported",
        EquipmentState.Refused => "refused",
        _ => "unavailable",
    };

    /// <summary>Sends the report and stores the outcome: the links, or why it did not get there.</summary>
    private async Task<EquipmentProblemOutcome> SendAsync(ClaimsPrincipal user, EquipmentProblem problem, CancellationToken ct)
    {
        var result = await checkout.ReportAsync(user, Request(problem), ct);
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var stored = await db.EquipmentProblems.SingleOrDefaultAsync(p => p.Id == problem.Id, ct);
            if (stored is null)
            {
                // The handover was deleted meanwhile (retention or demo data); Equipment Checkout keeps its report.
                return new EquipmentProblemOutcome(problem, result);
            }

            if (result is { State: EquipmentState.Linked, Report: { } report })
            {
                stored.ProblemRef = report.ProblemRef;
                stored.ProblemUrl = report.ProblemUrl;
                stored.ItemTag = report.ItemTag;
                stored.ItemName = report.ItemName;
                stored.ItemUrl = report.ItemUrl ?? stored.ItemUrl;
                stored.ItemStatus = EquipmentCheckout.Limit(report.ItemStatus, 20);
                stored.LinkedUtc ??= settings.Clock.UtcNow;
                stored.SendError = null;
                stored.SendErrorDetail = null;
            }
            else if (!stored.IsLinked)
            {
                stored.SendError = ErrorKey(result.State);
                stored.SendErrorDetail = result.Detail;
            }

            await db.SaveChangesAsync(ct);
            problem = stored;
        }

        changes.Publish(problem.HandoverId);
        return new EquipmentProblemOutcome(problem, result);
    }
}
