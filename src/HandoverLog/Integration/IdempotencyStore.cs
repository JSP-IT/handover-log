using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using HandoverLog.Data;
using HandoverLog.Domain;
using Microsoft.EntityFrameworkCore;

namespace HandoverLog.Integration;

public enum IdempotencyState
{
    /// <summary>The key is new: do the work, then <see cref="IdempotencyStore.CompleteAsync"/>.</summary>
    Started,

    /// <summary>The same request was done before: answer with the stored response.</summary>
    Replay,

    /// <summary>The key was used with another request: 422 <c>idempotency_key_reused</c>.</summary>
    Reused,

    /// <summary>The first request with the key is still running: 409 <c>idempotency_key_in_use</c>.</summary>
    InUse,
}

public sealed record IdempotencyStart(IdempotencyState State, long RecordId = 0, int StatusCode = 0, string Response = "");

/// <summary>
/// <c>Idempotency-Key</c> for the API's POST requests, per caller: the first request with a key stores its answer for
/// 24 hours, a repeat of the same request gets that answer without doing the work again, and the same key with another
/// request is refused. A unique index on (caller, key) decides between two requests at the same moment: the second
/// one sees the first one's unfinished record and gets 409.
/// </summary>
public sealed partial class IdempotencyStore(IDbContextFactory<HandoverDbContext> dbFactory, TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    [GeneratedRegex("^[A-Za-z0-9_.:-]{1,80}$")]
    public static partial Regex KeyPattern();

    /// <summary>The fingerprint of a request: SHA-256 of the method, the path and the body.</summary>
    public static string RequestHash(string method, string path, ReadOnlySpan<byte> body)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes($"{method} {path}\n"));
        hash.AppendData(body);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    public async Task<IdempotencyStart> BeginAsync(string client, string key, string requestHash, CancellationToken ct = default)
    {
        var now = time.GetUtcNow().UtcDateTime;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var existing = await db.IdempotencyRecords.AsNoTracking().SingleOrDefaultAsync(r => r.Client == client && r.Key == key, ct);
            if (existing is not null && existing.CreatedUtc < now - Lifetime)
            {
                // Expired, and not yet removed by the retention job: the key is free again.
                await db.IdempotencyRecords.Where(r => r.Id == existing.Id).ExecuteDeleteAsync(ct);
                existing = null;
            }
            if (existing is not null)
            {
                return existing.RequestHash != requestHash ? new IdempotencyStart(IdempotencyState.Reused)
                    : existing.StatusCode == 0 ? new IdempotencyStart(IdempotencyState.InUse)
                    : new IdempotencyStart(IdempotencyState.Replay, existing.Id, existing.StatusCode, existing.Response);
            }

            var record = new IdempotencyRecord { Client = client, Key = key, RequestHash = requestHash, Response = "", CreatedUtc = now };
            db.IdempotencyRecords.Add(record);
            try
            {
                await db.SaveChangesAsync(ct);
                return new IdempotencyStart(IdempotencyState.Started, record.Id);
            }
            catch (DbUpdateException)
            {
                // Another request with the same key was first: look again.
                db.ChangeTracker.Clear();
            }
        }
        return new IdempotencyStart(IdempotencyState.InUse);
    }

    /// <summary>Stores the answer of the first request.</summary>
    public async Task CompleteAsync(long recordId, int statusCode, string response, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await db.IdempotencyRecords.Where(r => r.Id == recordId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.StatusCode, statusCode).SetProperty(r => r.Response, response), ct);
    }

    /// <summary>Forgets a key whose request failed on the server, so that it can be tried again.</summary>
    public async Task AbandonAsync(long recordId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.IdempotencyRecords.Where(r => r.Id == recordId).ExecuteDeleteAsync();
    }
}
