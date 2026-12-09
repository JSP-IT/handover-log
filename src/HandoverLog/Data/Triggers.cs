namespace HandoverLog.Data;

/// <summary>
/// Database triggers that keep acknowledged handovers and the audit trail from being changed silently, even by a
/// program that bypasses the application:
/// <list type="bullet">
/// <item>An acknowledged handover's content, people and times cannot change (the template reference, search text,
/// version and last-change time may, as amendments are added).</item>
/// <item>Sections and activities of an acknowledged handover cannot be added or changed, nor follow-ups added or
/// their title, details or handover changed. Their status, assignee and completion still change: that is the work.</item>
/// <item>Amendments cannot be changed, except to acknowledge one once.</item>
/// <item>Audit entries cannot be changed, except that the person is cleared when their user is deleted.</item>
/// </list>
/// Deleting stays possible, for the retention period and for removing the demo data. The texts here are part of the
/// first migration: a change needs a new migration.
/// </summary>
public static class Triggers
{
    private const string HandoverColumns =
        "Title,ShiftLabel,ShiftStartUtc,ShiftEndUtc,Priority,Status,Summary,TeamId,WorkAreaId,AuthorId,RecipientId,SourceName,SourceApp,SourceUrl," +
        "CreatedUtc,SubmittedUtc,AcknowledgedUtc,AcknowledgedById,AcknowledgementNote";

    private const string AuditColumns = "Utc,ActorName,Action,HandoverId,Target,Detail,IsDemo";

    private static string Changed(string columns, string op) =>
        string.Join(" OR ", columns.Split(',').Select(c => op == "pg" ? $"NEW.\"{c}\" IS DISTINCT FROM OLD.\"{c}\"" : $"NEW.{c} IS NOT OLD.{c}"));

    private static string Parent(string op) => op == "pg"
        ? "EXISTS (SELECT 1 FROM \"Handovers\" h WHERE h.\"Id\" = NEW.\"HandoverId\" AND h.\"AcknowledgedUtc\" IS NOT NULL)"
        : "EXISTS (SELECT 1 FROM Handovers h WHERE h.Id = NEW.HandoverId AND h.AcknowledgedUtc IS NOT NULL)";

    private static readonly (string Name, string Table, string Event, string Condition, string Error)[] Rules =
    [
        ("hl_handovers_locked", "Handovers", "UPDATE", "OLD.AcknowledgedUtc IS NOT NULL AND ({handover})", HandoverDbContext.LockedError),
        ("hl_sections_insert", "HandoverSections", "INSERT", "{parent}", HandoverDbContext.LockedError),
        ("hl_sections_update", "HandoverSections", "UPDATE", "{parent}", HandoverDbContext.LockedError),
        ("hl_activities_insert", "Activities", "INSERT", "{parent}", HandoverDbContext.LockedError),
        ("hl_activities_update", "Activities", "UPDATE", "{parent}", HandoverDbContext.LockedError),
        ("hl_followups_insert", "FollowUps", "INSERT", "{parent}", HandoverDbContext.LockedError),
        ("hl_followups_update", "FollowUps", "UPDATE", "{parent} AND ({followup})", HandoverDbContext.LockedError),
        ("hl_amendments_update", "Amendments", "UPDATE",
            "({amendment}) OR (OLD.AcknowledgedUtc IS NOT NULL AND ({amendment_ack}))", HandoverDbContext.AppendOnlyError),
        ("hl_audit_update", "AuditEntries", "UPDATE", "({audit}) OR (NEW.ActorId IS NOT NULL AND NEW.ActorId IS NOT OLD.ActorId)",
            HandoverDbContext.AppendOnlyError),
    ];

    private static string Condition(string template, string op)
    {
        var text = template
            .Replace("{handover}", Changed(HandoverColumns, op), StringComparison.Ordinal)
            .Replace("{parent}", Parent(op), StringComparison.Ordinal)
            .Replace("{followup}", Changed("Title,Detail,HandoverId", op), StringComparison.Ordinal)
            .Replace("{amendment}", Changed("HandoverId,AuthorId,CreatedUtc,Reason,Text", op), StringComparison.Ordinal)
            .Replace("{amendment_ack}", Changed("AcknowledgedUtc,AcknowledgedById", op), StringComparison.Ordinal)
            .Replace("{audit}", Changed(AuditColumns, op), StringComparison.Ordinal);
        if (op == "pg")
        {
            text = text
                .Replace("OLD.AcknowledgedUtc IS NOT NULL", "OLD.\"AcknowledgedUtc\" IS NOT NULL", StringComparison.Ordinal)
                .Replace("NEW.ActorId IS NOT NULL AND NEW.ActorId IS NOT OLD.ActorId",
                    "NEW.\"ActorId\" IS NOT NULL AND NEW.\"ActorId\" IS DISTINCT FROM OLD.\"ActorId\"", StringComparison.Ordinal);
        }
        return text;
    }

    /// <summary>The SQLite statements that create the triggers.</summary>
    public static IEnumerable<string> SqliteCreate() => Rules.Select(r =>
        $"CREATE TRIGGER {r.Name} BEFORE {r.Event} ON {r.Table} FOR EACH ROW WHEN {Condition(r.Condition, "sqlite")} " +
        $"BEGIN SELECT RAISE(ABORT, '{r.Error}'); END;");

    public static IEnumerable<string> SqliteDrop() => Rules.Select(r => $"DROP TRIGGER IF EXISTS {r.Name};");

    /// <summary>The PostgreSQL statements that create a function and a trigger for each rule.</summary>
    public static IEnumerable<string> PostgresCreate() => Rules.SelectMany(r => new[]
    {
        $"CREATE FUNCTION {r.Name}() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN " +
        $"IF {Condition(r.Condition, "pg")} THEN RAISE EXCEPTION '{r.Error}'; END IF; RETURN NEW; END $$;",
        $"CREATE TRIGGER {r.Name} BEFORE {r.Event} ON \"{r.Table}\" FOR EACH ROW EXECUTE FUNCTION {r.Name}();",
    });

    public static IEnumerable<string> PostgresDrop() => Rules.SelectMany(r => new[]
    {
        $"DROP TRIGGER IF EXISTS {r.Name} ON \"{r.Table}\";",
        $"DROP FUNCTION IF EXISTS {r.Name}();",
    });
}
