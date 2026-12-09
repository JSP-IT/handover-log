using Microsoft.Data.Sqlite;
using Npgsql;

namespace HandoverLog.Data;

/// <summary>Recognises the refusals of the database's own triggers.</summary>
public static class DatabaseErrors
{
    /// <summary>The database refused a change to an acknowledged handover.</summary>
    public static bool IsLocked(Exception exception) => Has(exception, HandoverDbContext.LockedError);

    /// <summary>The database refused a change to an audit entry or an amendment.</summary>
    public static bool IsAppendOnly(Exception exception) => Has(exception, HandoverDbContext.AppendOnlyError);

    private static bool Has(Exception exception, string error)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            switch (e)
            {
                case SqliteException sqlite when sqlite.Message.Contains(error, StringComparison.Ordinal):
                case PostgresException pg when pg.MessageText.Contains(error, StringComparison.Ordinal):
                    return true;
            }
        }
        return false;
    }
}
