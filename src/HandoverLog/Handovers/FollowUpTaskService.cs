using System.Globalization;
using System.Security.Claims;
using System.Text.RegularExpressions;
using HandoverLog.Data;
using HandoverLog.Domain;
using HandoverLog.Suite;
using Microsoft.EntityFrameworkCore;

namespace HandoverLog.Handovers;

/// <summary>What came of sending a follow-up as a task: the stored link, or why it did not get there.</summary>
public sealed record FollowUpTaskOutcome(TaskCallState State, FollowUpTask? Task = null);

/// <summary>
/// Open follow-ups sent as tasks to other apps of JSP-IT Business Suite (SUITE_TASK_URLS), such as a one-off checklist
/// in Business Checklists or a task of an onboarding in Employee Onboarding, with the status coming back. The task is
/// created as the signed-in person; its link is stored with the follow-up only once the other app has it, so a failure
/// changes nothing here. Sending again to the same app gives the same task there (the idempotency key). The status is
/// asked when someone opens the follow-ups, at most once a minute per task; when the task is done there, the follow-up
/// is marked done here once.
/// </summary>
public sealed partial class FollowUpTaskService(
    IDbContextFactory<HandoverDbContext> dbFactory,
    SettingsService settings,
    HandoverChanges changes,
    HandoverService handovers,
    SuiteTaskClient client,
    SuiteSettings suite)
{
    /// <summary>Each task is asked about at most once in this time.</summary>
    public static readonly TimeSpan StatusInterval = TimeSpan.FromMinutes(1);

    /// <summary>At most this many follow-ups in one status refresh.</summary>
    public const int MaxRefresh = 500;

    /// <summary>Sending is available: SUITE_TASK_URLS is set and single sign-on is on.</summary>
    public bool Enabled => client.Enabled;

    /// <summary>The Idempotency-Key of a follow-up sent to an app: <c>handover-log:followup:&lt;id&gt;:&lt;app&gt;</c>.</summary>
    public static string IdempotencyKey(int followUpId, string app) =>
        $"{SuiteSettings.DefaultClientId}:followup:{followUpId.ToString(CultureInfo.InvariantCulture)}:{app}";

    /// <summary>Where the person can send a task, from every configured app.</summary>
    public Task<TaskTargets> TargetsAsync(ClaimsPrincipal user, CancellationToken ct = default) => client.TargetsAsync(user, ct);

    /// <summary>Sends an open follow-up as a task to the target <paramref name="target"/> of the app <paramref name="app"/>.</summary>
    public async Task<FollowUpTaskOutcome> SendAsync(ClaimsPrincipal user, Actor actor, int followUpId, string app, string target,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(actor);
        if (!Enabled)
        {
            throw new HandoverException("tasks_off");
        }
        if (string.IsNullOrEmpty(app) || !AppPattern().IsMatch(app) || !EquipmentCheckout.ValidRef(target))
        {
            throw new HandoverException("task_target");
        }

        FollowUp followUp;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            followUp = await db.FollowUps.AsNoTracking().Include(f => f.Handover).ThenInclude(h => h.Team).Include(f => f.Assignee)
                .SingleOrDefaultAsync(f => f.Id == followUpId, ct) ?? throw new HandoverException("not_found");
            var handover = followUp.Handover;
            if (!Access.CanSee(handover, actor, await Access.VisibleTeamsAsync(db, actor, ct)) || handover.Status == HandoverStatus.Draft)
            {
                throw new HandoverException("not_found");
            }
            if (!actor.IsPerson || !Access.CanWorkOn(followUp, handover, actor, await Access.IsMemberAsync(db, handover.TeamId, actor.UserId, ct)))
            {
                throw new HandoverException("forbidden");
            }
            if (followUp.Status != FollowUpStatus.Open)
            {
                throw new HandoverException("followup_closed");
            }
        }

        var request = Request(followUp, target);
        var result = await client.SendAsync(user, app, request, IdempotencyKey(followUp.Id, app), ct);
        if (result is not { State: TaskCallState.Ok, Task: { } created })
        {
            return new FollowUpTaskOutcome(result.State);
        }

        var now = settings.Clock.UtcNow;
        var appName = EquipmentCheckout.Limit(result.AppName ?? app, FollowUpTask.AppNameMaxLength);
        var title = created.Title ?? request.Title;
        FollowUpTask stored;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            if (!await db.FollowUps.AnyAsync(f => f.Id == followUp.Id, ct))
            {
                // The follow-up was deleted meanwhile; the other app keeps its task.
                throw new HandoverException("not_found");
            }

            var existing = await db.FollowUpTasks.SingleOrDefaultAsync(t => t.FollowUpId == followUp.Id && t.App == app, ct);
            var isNew = existing is null || existing.TaskId != created.Id;
            stored = existing ?? new FollowUpTask { FollowUpId = followUp.Id, App = app, AppName = appName, TaskId = created.Id, Title = title };
            stored.AppName = appName;
            stored.TaskUrl = created.Url ?? (isNew ? null : stored.TaskUrl);
            stored.Title = title;
            if (isNew)
            {
                // A new task there (the first sending, or the old task was deleted there) replaces what was known.
                stored.TaskId = created.Id;
                stored.SentUtc = now;
                stored.SentById = actor.UserId;
                stored.Status = null;
                stored.DoneUtc = null;
                stored.StatusCheckedUtc = null;
                stored.DoneApplied = false;
                Audit.Add(db, actor, now, AuditActions.FollowUpSentAsTask, followUp.HandoverId, HandoverService.FollowUpTarget(followUp),
                    $"{appName}: {followUp.Title}", followUp.Handover.IsDemo);
            }
            if (existing is null)
            {
                db.FollowUpTasks.Add(stored);
            }

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        changes.Publish(followUp.HandoverId);
        return new FollowUpTaskOutcome(TaskCallState.Ok, stored);
    }

    /// <summary>
    /// Asks the other apps how the tasks of the follow-ups <paramref name="followUpIds"/> are doing, with the person's
    /// token, and records it. Only tasks that are not yet done or cancelled and were not asked about in the last minute
    /// are asked about, in batches of 50 per app, the apps in parallel. A task that is done marks its follow-up done
    /// once. A task the app no longer shows keeps what was known. Never throws for the other apps; returns the number
    /// of follow-ups that changed.
    /// </summary>
    public async Task<int> RefreshAsync(ClaimsPrincipal user, Actor actor, IReadOnlyCollection<int> followUpIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(followUpIds);
        if (!Enabled || followUpIds.Count == 0)
        {
            return 0;
        }

        var now = settings.Clock.UtcNow;
        var due = now - StatusInterval;
        var ids = followUpIds.Distinct().Take(MaxRefresh).ToList();
        List<StatusRow> rows;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var teams = await Access.VisibleTeamsAsync(db, actor, ct);
            var query = db.FollowUpTasks.AsNoTracking()
                .Where(t => ids.Contains(t.FollowUpId) && t.FollowUp.Handover.Status != HandoverStatus.Draft
                    && (t.Status == null || t.Status == FollowUpTask.Open || (t.Status == FollowUpTask.Done && !t.DoneApplied))
                    && (t.StatusCheckedUtc == null || t.StatusCheckedUtc <= due));
            if (teams is not null)
            {
                query = query.Where(t => teams.Contains(t.FollowUp.Handover.TeamId));
            }
            rows = [.. (await query.OrderBy(t => t.Id)
                    .Select(t => new { t.Id, t.FollowUpId, t.FollowUp.HandoverId, t.App, t.TaskId, t.Status, t.DoneUtc }).ToListAsync(ct))
                .Where(t => EquipmentCheckout.ValidRef(t.TaskId))
                .Select(t => new StatusRow(t.Id, t.FollowUpId, t.HandoverId, t.App, t.TaskId, t.Status, t.DoneUtc))];
        }
        if (rows.Count == 0)
        {
            return 0;
        }

        // The apps are asked in parallel; each app's batches one after another.
        var answers = await Task.WhenAll(rows.GroupBy(r => r.App, StringComparer.Ordinal).Select(async group =>
        {
            var results = new List<(StatusRow[] Batch, TaskStatusResult Result)>();
            foreach (var batch in group.Chunk(SuiteTaskClient.StatusBatch))
            {
                var result = await client.StatusAsync(user, group.Key, batch.Select(r => r.TaskId).ToList(), ct);
                results.Add((batch, result));
            }
            return results;
        }));

        var changed = new HashSet<int>();
        var handoverIds = new HashSet<int>();
        var done = new List<StatusRow>();
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var checkedUtc = settings.Clock.UtcNow;
            foreach (var (batch, result) in answers.SelectMany(a => a))
            {
                // Whatever the answer, each task waits a minute before it is asked about again.
                var batchIds = batch.Select(r => r.Id).ToList();
                await db.FollowUpTasks.Where(t => batchIds.Contains(t.Id)).ExecuteUpdateAsync(s => s.SetProperty(t => t.StatusCheckedUtc, checkedUtc), ct);
                if (result.State != TaskCallState.Ok)
                {
                    continue;
                }

                foreach (var row in batch)
                {
                    if (!result.Tasks.TryGetValue(row.TaskId, out var task))
                    {
                        continue;
                    }
                    if (task.Status != row.Status || task.DoneUtc != row.DoneUtc)
                    {
                        await db.FollowUpTasks.Where(t => t.Id == row.Id && t.TaskId == row.TaskId)
                            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, task.Status).SetProperty(t => t.DoneUtc, task.DoneUtc), ct);
                        changed.Add(row.FollowUpId);
                        handoverIds.Add(row.HandoverId);
                    }
                    if (task.Status == FollowUpTask.Done)
                    {
                        done.Add(row with { Status = task.Status, DoneUtc = task.DoneUtc });
                    }
                }
            }
        }

        foreach (var row in done)
        {
            if (await ApplyDoneAsync(row.Id, row.FollowUpId, row.DoneUtc, ct))
            {
                changed.Add(row.FollowUpId);
                handoverIds.Add(row.HandoverId);
            }
        }

        foreach (var handoverId in handoverIds)
        {
            changes.Publish(handoverId);
        }
        return changed.Count;
    }

    /// <summary>The task sent for a follow-up: its text, due date and person, and a link back to the handover.</summary>
    public TaskRequest Request(FollowUp followUp, string target)
    {
        ArgumentNullException.ThrowIfNull(followUp);
        var full = followUp.Title.Trim();
        var title = SuiteTaskClient.Shorten(full, SuiteTaskClient.TitleMaxLength);
        var detail = string.Join("\n\n", new[] { title == full ? null : full, followUp.Detail?.Trim() }.Where(s => !string.IsNullOrEmpty(s)));
        var handover = followUp.Handover;
        return new TaskRequest(target, title, SuiteTaskClient.Shorten(detail, SuiteTaskClient.DetailMaxLength), followUp.DueDate,
            followUp.Assignee is { IsActive: true } assignee ? assignee.Email : null,
            EquipmentProblemService.SourceTitle(handover, settings.ClockFor(handover.Team)),
            $"{suite.PublicUrl}/handovers/{handover.Id.ToString(CultureInfo.InvariantCulture)}");
    }

    /// <summary>A done task marks its follow-up done, once, if it is still open. Returns whether the follow-up changed.</summary>
    private async Task<bool> ApplyDoneAsync(int taskId, int followUpId, DateTime? doneUtc, CancellationToken ct)
    {
        string appName;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            if (await db.FollowUpTasks.Where(t => t.Id == taskId && !t.DoneApplied).ExecuteUpdateAsync(s => s.SetProperty(t => t.DoneApplied, true), ct) == 0)
            {
                return false;
            }
            var state = await db.FollowUpTasks.AsNoTracking().Where(t => t.Id == taskId)
                .Select(t => new { t.AppName, t.FollowUp.Status }).SingleAsync(ct);
            if (state.Status != FollowUpStatus.Open)
            {
                // Done or cancelled here already: nothing to do.
                return false;
            }
            appName = state.AppName;
        }

        try
        {
            await handovers.CompleteFollowUpFromTaskAsync(followUpId, appName, doneUtc, ct);
            return true;
        }
        catch (HandoverException e) when (e.Key is "conflict" or "version_mismatch")
        {
            // Someone changed the follow-up at the same moment: the next look tries again.
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            await db.FollowUpTasks.Where(t => t.Id == taskId).ExecuteUpdateAsync(s => s.SetProperty(t => t.DoneApplied, false), ct);
            return false;
        }
        catch (HandoverException)
        {
            return false;
        }
    }

    [GeneratedRegex("^[a-z0-9-]{1,40}$")]
    private static partial Regex AppPattern();

    private sealed record StatusRow(int Id, int FollowUpId, int HandoverId, string App, string TaskId, string? Status, DateTime? DoneUtc);
}
