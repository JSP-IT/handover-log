using System.Threading.Channels;
using HandoverLog.Data;
using HandoverLog.Domain;
using HandoverLog.Handovers;
using HandoverLog.Localization;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MimeKit;

namespace HandoverLog.Email;

/// <summary>Sends one email message. Replaced in tests.</summary>
public interface IEmailTransport
{
    Task SendAsync(MimeMessage message, CancellationToken ct);
}

public sealed class SmtpTransport(IOptions<EmailOptions> options) : IEmailTransport
{
    public async Task SendAsync(MimeMessage message, CancellationToken ct)
    {
        var o = options.Value;
        using var client = new SmtpClient();
        var security = o.Security switch
        {
            SmtpSecurity.StartTls => SecureSocketOptions.StartTls,
            SmtpSecurity.SslOnConnect => SecureSocketOptions.SslOnConnect,
            SmtpSecurity.None => SecureSocketOptions.None,
            _ => SecureSocketOptions.StartTlsWhenAvailable,
        };
        await client.ConnectAsync(o.Host!, o.Port, security, ct);
        if (!string.IsNullOrEmpty(o.Username))
        {
            await client.AuthenticateAsync(o.Username, o.Password ?? "", ct);
        }
        await client.SendAsync(message, ct);
        await client.DisconnectAsync(true, ct);
    }
}

/// <summary>The transport of isolated mode: it refuses every message without a connection to a mail server.</summary>
public sealed class RefusingTransport : IEmailTransport
{
    public Task SendAsync(MimeMessage message, CancellationToken ct) =>
        Task.FromException(new InvalidOperationException("Isolated mode: email is off."));
}

/// <summary>
/// Optional email notifications: a submitted handover to its recipient (or, without one, to the members of the
/// team), an acknowledgement to the author, an amendment to the person who acknowledged the handover, and an assigned
/// follow-up to its assignee. Only people who have not turned notifications off get them. Messages are queued and
/// sent in the background, so a slow or unavailable mail server never delays a handover. They carry the title, team,
/// shift and priority and a link, never the handover's notes. Does nothing when email is not configured. The demo
/// data of JSP-IT Business Suite never sends email: its handovers are left out, and so are its fictitious users,
/// whose addresses end in .invalid.
/// </summary>
public sealed class EmailNotifier(
    IOptions<EmailOptions> options,
    IDbContextFactory<HandoverDbContext> dbFactory,
    SettingsService settings,
    IEmailTransport transport,
    ILogger<EmailNotifier> logger) : BackgroundService, IHandoverNotifier
{
    private readonly Channel<HandoverEvent> queue =
        Channel.CreateBounded<HandoverEvent>(new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest });

    public void Enqueue(HandoverEvent handoverEvent)
    {
        if (options.Value.Enabled && handoverEvent is not null)
        {
            queue.Writer.TryWrite(handoverEvent);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var e in queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                foreach (var message in await BuildAsync(e, stoppingToken))
                {
                    await transport.SendAsync(message, stoppingToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Handover ids only: the log never contains titles, notes or addresses.
                Log.EmailFailed(logger, ex, e.HandoverId);
            }
        }
    }

    /// <summary>The messages about the event, one for each person who is to get one (none when no one is).</summary>
    public async Task<List<MimeMessage>> BuildAsync(HandoverEvent handoverEvent, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(handoverEvent);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var handover = await db.Handovers.AsNoTracking().Include(h => h.Team).Include(h => h.WorkArea).Include(h => h.AcknowledgedBy)
            .Include(h => h.Author).SingleOrDefaultAsync(h => h.Id == handoverEvent.HandoverId && !h.IsDemo, ct);
        if (handover is null)
        {
            return [];
        }

        List<User> people;
        string key;
        string? detail = null;
        switch (handoverEvent.Kind)
        {
            case HandoverEventKind.Submitted:
                key = "submitted";
                people = handover.RecipientId is { } recipient
                    ? await db.Users.AsNoTracking().Where(u => u.Id == recipient).ToListAsync(ct)
                    : await db.TeamMembers.AsNoTracking().Where(m => m.TeamId == handover.TeamId).Select(m => m.User).ToListAsync(ct);
                people.RemoveAll(u => u.Id == handover.AuthorId);
                break;
            case HandoverEventKind.Acknowledged:
                key = "acknowledged";
                people = handover.Author is { } author ? [author] : [];
                detail = handover.AcknowledgedBy?.Name;
                break;
            case HandoverEventKind.Amended:
                key = "amended";
                var amendment = await db.Amendments.AsNoTracking().SingleOrDefaultAsync(a => a.Id == handoverEvent.AmendmentId, ct);
                people = handover.AcknowledgedBy is { } acknowledger && acknowledger.Id != amendment?.AuthorId ? [acknowledger] : [];
                break;
            case HandoverEventKind.FollowUpAssigned:
                key = "followup";
                var followUp = await db.FollowUps.AsNoTracking().Include(f => f.Assignee)
                    .SingleOrDefaultAsync(f => f.Id == handoverEvent.FollowUpId, ct);
                people = followUp?.Assignee is { } assignee && assignee.Id != handover.AuthorId ? [assignee] : [];
                detail = followUp?.Title;
                break;
            default:
                return [];
        }

        var o = options.Value;
        var clock = settings.ClockFor(handover.Team);
        var messages = new List<MimeMessage>();
        foreach (var person in people.Where(Wants).DistinctBy(p => p.Id))
        {
            var language = person.Locale;
            string T(string k) => Text.Get(language, k);
            var lines = new List<string>
            {
                Text.Format(language, "email.greeting", person.Name),
                "",
                Text.Format(language, $"email.intro.{key}", detail ?? ""),
                "",
                $"{T("handover.title")}: {handover.Title}",
                $"{T("handover.team")}: {handover.Team.Name}{(handover.WorkArea is { } area ? " / " + area.Name : "")}",
                $"{T("handover.shift")}: {Formats.Period(clock.ToLocal(handover.ShiftStartUtc), clock.ToLocal(handover.ShiftEndUtc), language)}",
                $"{T("handover.priority")}: {T("priority." + handover.Priority.ToString().ToLowerInvariant())}",
            };
            if (!string.IsNullOrWhiteSpace(o.AppUrl))
            {
                lines.Add("");
                lines.Add($"{o.AppUrl.TrimEnd('/')}/handovers/{handover.Id}");
            }
            lines.Add("");
            lines.Add(T("email.footer"));

            var message = new MimeMessage();
            message.From.Add(new MailboxAddress(string.IsNullOrWhiteSpace(o.FromName) ? T("app.name") : o.FromName, o.From!));
            message.To.Add(new MailboxAddress(person.Name, person.Email));
            message.Subject = Text.Format(language, $"email.subject.{key}", handover.Title);
            message.Body = new TextPart("plain") { Text = string.Join("\n", lines) };
            messages.Add(message);
        }
        return messages;
    }

    private static bool Wants(User user) =>
        user.IsActive && user.EmailNotifications && !user.IsDemo && user.Email.Length > 0
        && !user.Email.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase);
}
