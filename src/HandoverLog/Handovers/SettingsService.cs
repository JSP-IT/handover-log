using HandoverLog.Data;
using HandoverLog.Domain;
using Microsoft.EntityFrameworkCore;

namespace HandoverLog.Handovers;

/// <summary>Cached organisation settings. Reloaded whenever an administrator saves them.</summary>
public sealed class SettingsService(IDbContextFactory<HandoverDbContext> dbFactory, TimeProvider time)
{
    private readonly Lock gate = new();
    private Snapshot? current;

    public sealed record Snapshot(Settings Settings, ZoneClock Clock);

    public Snapshot Current
    {
        get
        {
            lock (gate)
            {
                return current ??= Load();
            }
        }
    }

    /// <summary>The organisation's clock.</summary>
    public ZoneClock Clock => Current.Clock;

    public TimeProvider Time => time;

    /// <summary>The clock of a team: its own time zone, or the organisation's.</summary>
    public ZoneClock ClockFor(Team? team) => ClockFor(team?.TimeZoneId);

    public ZoneClock ClockFor(string? timeZoneId) =>
        string.IsNullOrWhiteSpace(timeZoneId) || timeZoneId == Current.Settings.TimeZoneId
            ? Clock
            : new ZoneClock(ZoneClock.FindZone(timeZoneId), time);

    public void Reload()
    {
        lock (gate)
        {
            current = Load();
        }
    }

    private Snapshot Load()
    {
        using var db = dbFactory.CreateDbContext();
        var settings = db.Settings.AsNoTracking().SingleOrDefault() ?? new Settings();
        return new Snapshot(settings, new ZoneClock(ZoneClock.FindZone(settings.TimeZoneId), time));
    }
}
