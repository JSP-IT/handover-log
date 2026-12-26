using HandoverLog.Domain;
using HandoverLog.Email;
using HandoverLog.Handovers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MimeKit;
using static HandoverLog.Tests.TestApp;

namespace HandoverLog.Tests;

public sealed class EmailTests : IAsyncLifetime
{
    private TestApp app = null!;
    private EmailNotifier notifier = null!;
    private Team team = null!;
    private User author = null!;
    private User finn = null!;
    private User optedOut = null!;

    public async ValueTask InitializeAsync()
    {
        app = await CreateAsync();
        team = await app.TeamAsync("Warehouse");
        author = await app.UserAsync("Author", UserRole.Employee, team);
        finn = await app.UserAsync("Finn", UserRole.Employee, team);
        optedOut = await app.UserAsync("Quiet", UserRole.Employee, team);
        await app.UserAsync("Fictitious", UserRole.Employee, team);
        await using var db = await app.Db.CreateDbContextAsync();
        await db.Users.Where(u => u.Id == finn.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.Locale, "fi"));
        await db.Users.Where(u => u.Id == optedOut.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.EmailNotifications, false));
        await db.Users.Where(u => u.Name == "Fictitious").ExecuteUpdateAsync(s => s.SetProperty(u => u.Email, "fictitious@demo.invalid"));

        var options = Options.Create(new EmailOptions { Host = "smtp.example.com", From = "handovers@example.com", AppUrl = "https://handovers.example.com/" });
        notifier = new EmailNotifier(options, app.Db, app.Settings, new NoTransport(), NullLogger<EmailNotifier>.Instance);
    }

    public ValueTask DisposeAsync() => app.DisposeAsync();

    private sealed class NoTransport : IEmailTransport
    {
        public Task SendAsync(MimeMessage message, CancellationToken ct) => Task.CompletedTask;
    }

    [Fact]
    public async Task A_submitted_handover_goes_to_the_team_in_each_persons_language_without_its_notes()
    {
        var handover = await app.SubmittedAsync(author, team, "Night shift");
        var messages = await notifier.BuildAsync(new HandoverEvent(HandoverEventKind.Submitted, handover.Id), default);

        var message = Assert.Single(messages);
        Assert.Equal("finn@example.com", message.To.Mailboxes.Single().Address);
        Assert.Equal("Vuoronvaihto", Assert.Single(message.From).Name);
        Assert.Equal("Kuitattava vuoronvaihto: Night shift", message.Subject);
        var body = message.TextBody;
        Assert.Contains("https://handovers.example.com/handovers/" + handover.Id, body, StringComparison.Ordinal);
        Assert.Contains("22.3.2027 00:00–08:00", body, StringComparison.Ordinal);
        Assert.DoesNotContain("cold room", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_recipient_alone_gets_the_handover_and_the_author_gets_the_acknowledgement()
    {
        var form = app.Form(team, "For Finn");
        form.RecipientId = finn.Id;
        var handover = await app.Handovers.CreateAsync(As(author), form, submit: true);
        Assert.Equal("finn@example.com", Assert.Single(await notifier.BuildAsync(new HandoverEvent(HandoverEventKind.Submitted, handover.Id), default))
            .To.Mailboxes.Single().Address);

        await app.Handovers.AcknowledgeAsync(As(finn), handover.Id, null, null);
        var ack = Assert.Single(await notifier.BuildAsync(new HandoverEvent(HandoverEventKind.Acknowledged, handover.Id), default));
        Assert.Equal("author@example.com", ack.To.Mailboxes.Single().Address);
        Assert.Contains("Finn acknowledged your handover.", ack.TextBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_follow_up_goes_to_its_assignee_and_demo_handovers_send_nothing()
    {
        var handover = await app.SubmittedAsync(author, team, assigneeId: finn.Id);
        var followUp = (await app.LoadAsync(handover.Id)).FollowUps.Single();
        var message = Assert.Single(await notifier.BuildAsync(new HandoverEvent(HandoverEventKind.FollowUpAssigned, handover.Id, followUp.Id), default));
        Assert.Equal("Sinulle osoitettu jatkotoimenpide: Night shift", message.Subject);

        await using (var db = await app.Db.CreateDbContextAsync())
        {
            await db.Handovers.ExecuteUpdateAsync(s => s.SetProperty(h => h.IsDemo, true));
        }
        Assert.Empty(await notifier.BuildAsync(new HandoverEvent(HandoverEventKind.Submitted, handover.Id), default));
    }
}

/// <summary>The SMTP password from a file (Email__Password_FILE), as OIDC_CLIENT_SECRET_FILE works.</summary>
public sealed class EmailSettingsTests
{
    private static IConfiguration Config(Dictionary<string, string?> values) => new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    [Fact]
    public void The_password_is_read_from_a_file_when_it_is_not_set_directly()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "smtp-from-file\n");
            Assert.Equal("smtp-from-file", EmailOptions.PasswordFromFile(Config(new() { ["Email:Password_FILE"] = file })));
            // The password itself wins, as OIDC_CLIENT_SECRET wins over OIDC_CLIENT_SECRET_FILE.
            Assert.Null(EmailOptions.PasswordFromFile(Config(new() { ["Email:Password"] = "direct", ["Email:Password_FILE"] = file })));
            Assert.Null(EmailOptions.PasswordFromFile(Config([])));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void A_password_file_that_cannot_be_read_stops_the_start()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"hl-missing-{Guid.NewGuid():N}");
        var e = Assert.Throws<InvalidOperationException>(() => EmailOptions.PasswordFromFile(Config(new() { ["Email:Password_FILE"] = missing })));
        Assert.Contains("Email__Password_FILE cannot be read", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_running_app_sends_with_the_password_from_the_file()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "  smtp-secret  \n");
            await using var app = new AppFactory
            {
                SampleData = false,
                Settings = new Dictionary<string, string> { ["Email:Host"] = "smtp.example.com", ["Email:Password_FILE"] = file },
            };
            var options = app.Services.GetRequiredService<IOptions<EmailOptions>>().Value;
            Assert.Equal(("smtp.example.com", "smtp-secret"), (options.Host, options.Password));
        }
        finally
        {
            File.Delete(file);
        }
    }
}
