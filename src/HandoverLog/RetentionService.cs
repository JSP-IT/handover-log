using HandoverLog.Data;
using HandoverLog.Domain;
using HandoverLog.Handovers;
using Microsoft.EntityFrameworkCore;

namespace HandoverLog;

/// <summary>
/// Once a day, deletes data older than the retention periods in the settings, so that old handovers and personal data
/// are not kept forever: handovers whose shift ended before the handover retention period (with their sections,
/// activities, follow-ups and amendments; a handover that still has open follow-ups is kept), audit entries older
/// than the audit retention period, webhook deliveries after 30 days and idempotency keys after a day.
/// </summary>
public sealed class RetentionService(IDbContextFactory<HandoverDbContext> dbFactory, SettingsService settings, ILogger<RetentionService> logger)
    : BackgroundService
{
    public static readonly TimeSpan DeliveryRetention = TimeSpan.FromDays(30);

    public static readonly TimeSpan IdempotencyRetention = TimeSpan.FromHours(24);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(24));
        do
        {
            try
            {
                var (handovers, audit) = await PurgeAsync(stoppingToken);
                if (handovers + audit > 0)
                {
                    Log.RetentionDeleted(logger, handovers, audit);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.RetentionFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Deletes what is past its retention period. Returns the numbers of deleted handovers and audit entries.</summary>
    public async Task<(int Handovers, int AuditEntries)> PurgeAsync(CancellationToken ct = default)
    {
        var snapshot = settings.Current;
        var now = snapshot.Clock.UtcNow;
        var handoverCutoff = now.AddDays(-snapshot.Settings.HandoverRetentionDays);
        var auditCutoff = now.AddDays(-snapshot.Settings.AuditRetentionDays);
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var handovers = await db.Handovers
            .Where(h => h.ShiftEndUtc < handoverCutoff && h.UpdatedUtc < handoverCutoff && !h.FollowUps.Any(f => f.Status == FollowUpStatus.Open))
            .ExecuteDeleteAsync(ct);
        var audit = await db.AuditEntries.Where(e => e.Utc < auditCutoff).ExecuteDeleteAsync(ct);
        var deliveryCutoff = now - DeliveryRetention;
        await db.WebhookDeliveries.Where(d => d.CreatedUtc < deliveryCutoff && d.Status != DeliveryStatus.Pending).ExecuteDeleteAsync(ct);
        var keyCutoff = now - IdempotencyRetention;
        await db.IdempotencyRecords.Where(r => r.CreatedUtc < keyCutoff).ExecuteDeleteAsync(ct);

        if (handovers > 0)
        {
            Audit.Add(db, Actor.System, now, AuditActions.RetentionDeleted, detail: $"{handovers}");
            await db.SaveChangesAsync(ct);
        }
        return (handovers, audit);
    }
}
