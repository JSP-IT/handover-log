namespace HandoverLog;

/// <summary>Log messages. They contain ids, counts and status codes only, never names, titles, notes or addresses.</summary>
internal static partial class Log
{
    [LoggerMessage(1, LogLevel.Warning, "Could not send the email about handover {HandoverId}")]
    public static partial void EmailFailed(ILogger logger, Exception exception, int handoverId);

    [LoggerMessage(2, LogLevel.Information, "Retention: deleted {Handovers} handovers and {AuditEntries} audit entries older than the retention periods")]
    public static partial void RetentionDeleted(ILogger logger, int handovers, int auditEntries);

    [LoggerMessage(3, LogLevel.Warning, "Deleting old data failed")]
    public static partial void RetentionFailed(ILogger logger, Exception exception);

    [LoggerMessage(4, LogLevel.Information, "Sample data added")]
    public static partial void SampleDataAdded(ILogger logger);

    [LoggerMessage(5, LogLevel.Warning, "Webhook delivery {DeliveryId} to endpoint {EndpointId} failed (attempt {Attempt}, status {StatusCode})")]
    public static partial void WebhookFailed(ILogger logger, long deliveryId, int endpointId, int attempt, int? statusCode);

    [LoggerMessage(6, LogLevel.Warning, "Webhook delivery {DeliveryId} to endpoint {EndpointId} gave up after {Attempt} attempts")]
    public static partial void WebhookGaveUp(ILogger logger, long deliveryId, int endpointId, int attempt);

    [LoggerMessage(7, LogLevel.Warning, "Webhook dispatcher failed")]
    public static partial void WebhookDispatcherFailed(ILogger logger, Exception exception);
}
