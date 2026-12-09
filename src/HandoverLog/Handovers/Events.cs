using HandoverLog.Data;
using HandoverLog.Domain;

namespace HandoverLog.Handovers;

/// <summary>The webhook event types (CloudEvents <c>type</c>): <c>fi.jsp-it.handover-log.&lt;entity&gt;.&lt;action&gt;.v1</c>.</summary>
public static class EventTypes
{
    public const string Prefix = "fi.jsp-it.handover-log.";
    public const string HandoverSubmitted = Prefix + "handover.submitted.v1";
    public const string HandoverAcknowledged = Prefix + "handover.acknowledged.v1";
    public const string HandoverAmended = Prefix + "handover.amended.v1";
    public const string FollowUpAssigned = Prefix + "followup.assigned.v1";
    public const string FollowUpCompleted = Prefix + "followup.completed.v1";

    /// <summary>Sent only by the "Send a test event" button of an endpoint.</summary>
    public const string Test = Prefix + "webhook.test.v1";

    public static readonly IReadOnlyList<string> All =
        [HandoverSubmitted, HandoverAcknowledged, HandoverAmended, FollowUpAssigned, FollowUpCompleted];
}

public enum HandoverEventKind
{
    Submitted,
    Acknowledged,
    Amended,
    FollowUpAssigned,
    FollowUpCompleted,
}

/// <summary>Something that happened to a handover, after it is saved: for email notifications.</summary>
public sealed record HandoverEvent(HandoverEventKind Kind, int HandoverId, int? FollowUpId = null, int? AmendmentId = null);

/// <summary>Receives handover events after they are saved, for example to send email. Replaced in tests.</summary>
public interface IHandoverNotifier
{
    void Enqueue(HandoverEvent handoverEvent);
}

/// <summary>
/// Writes webhook events into the database in the same transaction as the change (a transactional outbox), so an
/// event is sent if and only if the change was saved.
/// </summary>
public interface IEventOutbox
{
    /// <summary>Adds a delivery of the event for every enabled endpoint that wants it. The handover's team and work area must be loaded.</summary>
    Task AddAsync(HandoverDbContext db, string eventType, Handover handover, FollowUp? followUp, Amendment? amendment, DateTime now,
        CancellationToken ct);
}

/// <summary>
/// Tells open pages that handovers changed, so that lists and the inbox update without reloading. In-process only;
/// with several application instances, pages refresh on their next navigation.
/// </summary>
public sealed class HandoverChanges
{
    public event Action<int>? Changed;

    public void Publish(int handoverId) => Changed?.Invoke(handoverId);
}
