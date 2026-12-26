using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HandoverLog.Data;
using HandoverLog.Domain;
using HandoverLog.Handovers;
using HandoverLog.Suite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static HandoverLog.Tests.TestApp;

namespace HandoverLog.Tests;

/// <summary>The "Today" feed and the agenda of the suite dashboard, on the application's services.</summary>
public sealed class SuiteFeedTests : IAsyncLifetime
{
    private const string Url = "https://handovers.example.com";
    private TestApp app = null!;

    public async ValueTask InitializeAsync() => app = await CreateAsync();

    public ValueTask DisposeAsync() => app.DisposeAsync();

    private Task<List<FeedItem>> FeedAsync(User user, DateOnly? day = null, string language = "en") =>
        SuiteFeed.ItemsAsync(As(user), day ?? Monday, app.Settings.Clock, app.Db, language, Url, default);

    [Fact]
    public async Task The_feed_shows_what_waits_for_the_person_and_what_happened_to_their_handovers()
    {
        var team = await app.TeamAsync("Warehouse");
        var anna = await app.UserAsync("Anna", UserRole.Employee, team);
        var ben = await app.UserAsync("Ben", UserRole.Employee, team);
        var carl = await app.UserAsync("Carl");
        var form = app.Form(team, "Night shift", ben.Id);
        form.FollowUps[0].DueDate = Monday;
        form.FollowUps.Add(new FollowUpForm { Title = "Order labels", AssigneeId = ben.Id, DueDate = Monday.AddDays(-1) });
        form.FollowUps.Add(new FollowUpForm { Title = "Clean the dock", AssigneeId = ben.Id, DueDate = Monday.AddDays(3) });
        form.FollowUps.Add(new FollowUpForm { Title = "Not dated", AssigneeId = ben.Id });
        var handover = await app.Handovers.CreateAsync(As(anna), form, submit: true);
        var followUps = (await app.LoadAsync(handover.Id)).FollowUps.OrderBy(f => f.SortOrder).Select(f => f.Id).ToList();
        var link = $"{Url}/handovers/{handover.Id}";

        // The follow-up due today comes first, then the handover that waits for Ben: both are all-day items of the day.
        var feed = await FeedAsync(ben);
        Assert.Equal([$"followup:{followUps[0]}", $"handover:{handover.Id}"], feed.Select(i => i.Id));
        Assert.All(feed, i => Assert.True(i.Mine));
        Assert.Equal(("agenda", "2027-03-22T00:00:00+02:00", true, "Follow-up due: Check the door seal", "Warehouse · Night shift", "warning", link),
            (feed[0].Kind, feed[0].Time, feed[0].AllDay, feed[0].Title, feed[0].Detail, feed[0].Tone, feed[0].Url));
        Assert.Equal(("agenda", "2027-03-22T00:00:00+02:00", true, "Handover to acknowledge: Night shift", "Warehouse", "warning", link),
            (feed[1].Kind, feed[1].Time, feed[1].AllDay, feed[1].Title, feed[1].Detail, feed[1].Tone, feed[1].Url));
        Assert.Equal("Kuitattava vuoronvaihto: Night shift", (await FeedAsync(ben, language: "fi"))[1].Title);

        // Nothing for the author, or for a person outside the team; nothing on other days.
        Assert.Empty(await FeedAsync(anna));
        Assert.Empty(await FeedAsync(carl));
        Assert.Empty(await FeedAsync(ben, Monday.AddDays(1)));

        // The acknowledgement shows to the author; the handover no longer waits.
        app.Time.Advance(TimeSpan.FromHours(1));
        await app.Handovers.AcknowledgeAsync(As(ben), handover.Id, null, "Read.");
        var acknowledged = Assert.Single(await FeedAsync(anna));
        Assert.Equal(($"handover:{handover.Id}:acknowledged", "2027-03-22T09:00:00+02:00", "Your handover was acknowledged: Night shift", "Acknowledged by Ben", "good"),
            (acknowledged.Id, acknowledged.Time, acknowledged.Title, acknowledged.Detail, acknowledged.Tone));
        Assert.True(acknowledged.Mine);
        // For the person who acknowledged it, it is something that happened at 08:00.
        var done = (await FeedAsync(ben))[1];
        Assert.Equal(($"handover:{handover.Id}:submitted", "activity", "2027-03-22T08:00:00+02:00", "Handover received: Night shift", "neutral", true),
            (done.Id, done.Kind, done.Time, done.Title, done.Tone, done.Mine));

        // An amendment shows to the person who acknowledged the handover until they acknowledge it too.
        app.Time.Advance(TimeSpan.FromHours(1));
        var amendment = await app.Handovers.AmendAsync(As(anna), handover.Id, "Pallet count corrected", "There were two damaged pallets.");
        var amended = (await FeedAsync(ben)).Single(i => i.Id == $"amendment:{amendment.Id}");
        Assert.Equal(("Amendment to acknowledge: Night shift", "Pallet count corrected", "warning", "agenda", "2027-03-22T00:00:00+02:00"),
            (amended.Title, amended.Detail, amended.Tone, amended.Kind, amended.Time));
        await app.Handovers.AcknowledgeAmendmentAsync(As(ben), amendment.Id);
        var read = (await FeedAsync(ben)).Single(i => i.Id == $"amendment:{amendment.Id}");
        Assert.Equal(("activity", "Handover amended: Night shift", "neutral", "2027-03-22T10:00:00+02:00"), (read.Kind, read.Title, read.Tone, read.Time));

        // The agenda has the dated open follow-ups of the range, with the same ids as the feed.
        var agenda = await SuiteAgenda.ItemsAsync(As(ben), Monday.AddDays(-7), Monday.AddDays(7), app.Settings.Clock, app.Db, "en", Url, false, default);
        Assert.Equal([$"followup:{followUps[1]}", $"followup:{followUps[0]}", $"followup:{followUps[2]}"], agenda.Select(i => i.Id));
        Assert.Equal(["danger", "warning", "neutral"], agenda.Select(i => i.Tone));
        Assert.Equal(["2027-03-21T00:00:00+02:00", "2027-03-22T00:00:00+02:00", "2027-03-25T00:00:00+02:00"], agenda.Select(i => i.Time));

        // A completed follow-up leaves the agenda; across the change to summer time the offset follows the day.
        await app.Handovers.CompleteFollowUpAsync(As(ben), followUps[0], null);
        var later = await SuiteAgenda.ItemsAsync(As(ben), Monday, Monday.AddDays(7), app.Settings.Clock, app.Db, "en", Url, false, default);
        Assert.Equal([$"followup:{followUps[2]}"], later.Select(i => i.Id));
        await app.Handovers.ReassignFollowUpAsync(As(ben), followUps[2], ben.Id, Monday.AddDays(7));
        Assert.Equal("2027-03-29T00:00:00+03:00",
            (await SuiteAgenda.ItemsAsync(As(ben), Monday, Monday.AddDays(7), app.Settings.Clock, app.Db, "en", Url, false, default)).Single().Time);
    }

    [Theory]
    [InlineData("2027-03-22", "2027-03-22", null, true)]
    [InlineData("2027-03-22", "2027-06-21", "Europe/Stockholm", true)]
    [InlineData("2027-03-22", "2027-06-22", null, false)]
    [InlineData("2027-03-22", "2027-03-21", null, false)]
    [InlineData("22.3.2027", "2027-03-23", null, false)]
    [InlineData(null, "2027-03-23", null, false)]
    [InlineData("2027-03-22", "2027-03-23", "Mars/Olympus", false)]
    public void The_agenda_range_is_checked(string? from, string? to, string? tz, bool valid) =>
        Assert.Equal(valid, SuiteAgenda.TryGetRange(from, to, tz, app.Settings.Clock, app.Time, out _, out _, out _, out _));
}

/// <summary>
/// The dashboard's "Today" shows the same as the app: the start page, the numbers of the summary and the agenda with
/// <c>scope=all</c> come from one rule.
/// </summary>
public sealed class SuiteTodayTests : IAsyncLifetime
{
    private const string Url = "https://handovers.example.com";
    private TestApp app = null!;

    public async ValueTask InitializeAsync() => app = await CreateAsync();

    public ValueTask DisposeAsync() => app.DisposeAsync();

    /// <summary>The range that the dashboard's Today asks for: from 84 days back to 7 days ahead.</summary>
    private Task<List<FeedItem>> TodayAsync(User user, bool all = true, string language = "en")
    {
        var today = app.Settings.Clock.Today;
        return SuiteAgenda.ItemsAsync(As(user), today.AddDays(-84), today.AddDays(7), app.Settings.Clock, app.Db, language, Url, all, default);
    }

    private Task<List<FeedItem>> FeedAsync(User user) =>
        SuiteFeed.ItemsAsync(As(user), app.Settings.Clock.Today, app.Settings.Clock, app.Db, "en", Url, default);

    /// <summary>The start page, the numbers and Today agree about what waits for the person now.</summary>
    private async Task<SummaryCounts> AgreeAsync(User user)
    {
        var today = app.Settings.Clock.Today;
        var inbox = await app.Handovers.InboxAsync(As(user));
        var counts = await SuiteSummary.CountAsync(As(user), app.Db, app.Settings, default);
        var items = await TodayAsync(user);
        Assert.All(items, i => Assert.Equal(("agenda", true, true), (i.Kind, i.AllDay, i.Mine)));
        Assert.Equal(items.Count, items.Select(i => i.Id).Distinct().Count());

        var waiting = items.Where(i => !i.Id.StartsWith("followup:", StringComparison.Ordinal)).ToList();
        Assert.All(waiting, i => Assert.Equal("warning", i.Tone));
        Assert.Equal(counts.ToAcknowledge, waiting.Count);
        Assert.Equal(inbox.ToAcknowledge.Select(h => $"handover:{h.Id}").Concat(inbox.AmendmentsToAcknowledge.Select(a => $"amendment:{a.Id}")).Order(StringComparer.Ordinal),
            waiting.Select(i => i.Id).Order(StringComparer.Ordinal));

        Assert.Equal(counts.MyFollowUps, inbox.MyFollowUps.Count);
        var overdue = items.Where(i => i.Tone == "danger").ToList();
        Assert.Equal(counts.Overdue, overdue.Count);
        Assert.Equal(inbox.MyFollowUps.Where(f => f.DueDate < today).Select(f => $"followup:{f.Id}").Order(StringComparer.Ordinal),
            overdue.Select(i => i.Id).Order(StringComparer.Ordinal));
        Assert.Equal(inbox.MyFollowUps.Count(f => f.DueDate == today),
            items.Count(i => i.Tone == "warning" && i.Id.StartsWith("followup:", StringComparison.Ordinal)));
        return counts;
    }

    [Theory]
    [InlineData(UserRole.Employee)]
    [InlineData(UserRole.Supervisor)]
    [InlineData(UserRole.Admin)]
    public async Task A_handover_waits_in_Today_until_it_is_acknowledged(UserRole role)
    {
        var team = await app.TeamAsync("Warehouse");
        var anna = await app.UserAsync("Anna", UserRole.Employee, team);
        var ben = await app.UserAsync("Ben", role, team);
        var handover = await app.SubmittedAsync(anna, team);

        // On the day it came, it is in the day's feed once, not also as an activity.
        Assert.Equal($"handover:{handover.Id}", Assert.Single(await FeedAsync(ben)).Id);

        app.Time.Advance(TimeSpan.FromDays(3));
        Assert.Empty(await FeedAsync(ben));
        var item = Assert.Single(await TodayAsync(ben));
        Assert.Equal(new FeedItem($"handover:{handover.Id}", "agenda", "2027-03-22T00:00:00+02:00", null, true, "Handover to acknowledge: Night shift",
            "Warehouse", "warning", $"{Url}/handovers/{handover.Id}", Mine: true), item);
        Assert.Equal("Kuitattava vuoronvaihto: Night shift", Assert.Single(await TodayAsync(ben, language: "fi")).Title);
        Assert.Equal(1, (await AgreeAsync(ben)).ToAcknowledge);
        // The calendar subscription asks without the scope and stays as it was.
        Assert.Empty(await TodayAsync(ben, all: false));

        await app.Handovers.AcknowledgeAsync(As(ben), handover.Id, null, null);
        Assert.Empty(await TodayAsync(ben));
        Assert.Equal(0, (await AgreeAsync(ben)).ToAcknowledge);

        // An amendment waits in the same way, and the number counts it, as the start page does.
        var amendment = await app.Handovers.AmendAsync(As(anna), handover.Id, "Pallet count corrected", "There were two damaged pallets.");
        app.Time.Advance(TimeSpan.FromDays(1));
        Assert.Equal(($"amendment:{amendment.Id}", "2027-03-25T00:00:00+02:00", "warning"),
            (await TodayAsync(ben)).Select(i => (i.Id, i.Time, i.Tone)).Single());
        Assert.Equal(1, (await AgreeAsync(ben)).ToAcknowledge);
        await app.Handovers.AcknowledgeAmendmentAsync(As(ben), amendment.Id);
        Assert.Empty(await TodayAsync(ben));
        Assert.Equal(0, (await AgreeAsync(ben)).ToAcknowledge);
    }

    [Theory]
    [InlineData(UserRole.Employee)]
    [InlineData(UserRole.Supervisor)]
    [InlineData(UserRole.Admin)]
    public async Task The_numbers_and_the_start_page_equal_the_items_of_Today_for_every_role(UserRole role)
    {
        var team = await app.TeamAsync("Warehouse");
        var other = await app.TeamAsync("Reception");
        var anna = await app.UserAsync("Anna", UserRole.Employee, team, other);
        var ben = await app.UserAsync("Ben", role, team);
        var carl = await app.UserAsync("Carl", UserRole.Employee, team, other);

        var form = app.Form(team, "Night shift", ben.Id);
        form.FollowUps[0].DueDate = Monday;
        form.FollowUps.Add(new FollowUpForm { Title = "Order labels", AssigneeId = ben.Id, DueDate = Monday.AddDays(-1) });
        form.FollowUps.Add(new FollowUpForm { Title = "Count the pallets", AssigneeId = ben.Id, DueDate = Monday.AddDays(-20) });
        form.FollowUps.Add(new FollowUpForm { Title = "Clean the dock", AssigneeId = ben.Id, DueDate = Monday.AddDays(3) });
        form.FollowUps.Add(new FollowUpForm { Title = "Not dated", AssigneeId = ben.Id });
        form.FollowUps.Add(new FollowUpForm { Title = "Carl's own", AssigneeId = carl.Id, DueDate = Monday.AddDays(-1) });
        form.FollowUps.Add(new FollowUpForm { Title = "Nobody's yet", DueDate = Monday.AddDays(-1) });
        await app.Handovers.CreateAsync(As(anna), form, submit: true);
        // What does not wait for Ben: another recipient's, another team's, a draft and his own handover.
        var toCarl = app.Form(team, "For Carl only");
        toCarl.RecipientId = carl.Id;
        await app.Handovers.CreateAsync(As(anna), toCarl, submit: true);
        await app.SubmittedAsync(anna, other, "Another team's");
        await app.Handovers.CreateAsync(As(anna), app.Form(team, "Anna's draft"), submit: false);
        await app.SubmittedAsync(ben, team, "Ben's own");
        var toBen = app.Form(team, "For Ben only");
        toBen.RecipientId = ben.Id;
        await app.Handovers.CreateAsync(As(anna), toBen, submit: true);

        Assert.Equal(new SummaryCounts(2, 5, 2, 0), await AgreeAsync(ben));
        await AgreeAsync(anna);
        await AgreeAsync(carl);
        Assert.Equal(
            ["Follow-up due: Check the door seal", "Follow-up due: Clean the dock", "Follow-up due: Count the pallets", "Follow-up due: Order labels",
                "Handover to acknowledge: For Ben only", "Handover to acknowledge: Night shift"],
            (await TodayAsync(ben)).Select(i => i.Title).Order(StringComparer.Ordinal));

        // The day after, the follow-up of Monday is overdue; a completed one is gone from the number and from Today.
        app.Time.Advance(TimeSpan.FromDays(1));
        Assert.Equal(3, (await AgreeAsync(ben)).Overdue);
        var labels = (await app.Handovers.InboxAsync(As(ben))).MyFollowUps.Single(f => f.Title == "Order labels");
        await app.Handovers.CompleteFollowUpAsync(As(ben), labels.Id, null);
        Assert.Equal(2, (await AgreeAsync(ben)).Overdue);
        Assert.DoesNotContain(await TodayAsync(ben), i => i.Id == $"followup:{labels.Id}");

        // Without the scope only the dated follow-ups, as before.
        Assert.All(await TodayAsync(ben, all: false), i => Assert.StartsWith("followup:", i.Id, StringComparison.Ordinal));
        Assert.Equal(3, (await TodayAsync(ben, all: false)).Count);
    }

    [Fact]
    public async Task What_the_person_can_no_longer_open_is_not_in_Today_or_in_the_numbers()
    {
        var team = await app.TeamAsync("Warehouse");
        var anna = await app.UserAsync("Anna", UserRole.Employee, team);
        var ben = await app.UserAsync("Ben", UserRole.Employee, team);
        var form = app.Form(team, "Night shift", ben.Id);
        form.RecipientId = ben.Id;
        form.FollowUps[0].DueDate = Monday.AddDays(-1);
        await app.Handovers.CreateAsync(As(anna), form, submit: true);
        Assert.Equal(new SummaryCounts(1, 1, 1, 0), await AgreeAsync(ben));

        await using (var db = await app.Db.CreateDbContextAsync())
        {
            await db.TeamMembers.Where(m => m.UserId == ben.Id).ExecuteDeleteAsync();
        }
        Assert.Equal(new SummaryCounts(0, 0, 0, 0), await AgreeAsync(ben));
        Assert.Empty(await TodayAsync(ben));
        Assert.Empty(await FeedAsync(ben));
    }
}

/// <summary>The demo data of the suite, on the application's services.</summary>
public sealed class DemoDataTests : IAsyncLifetime
{
    private TestApp app = null!;

    public async ValueTask InitializeAsync() => app = await CreateAsync();

    public ValueTask DisposeAsync() => app.DisposeAsync();

    [Fact]
    public async Task Demo_data_is_added_once_without_events_and_removed_without_touching_real_records()
    {
        var reception = await app.TeamAsync("Reception");
        var helen = await app.UserAsync("Helen", UserRole.Admin, reception);
        var own = await app.SubmittedAsync(helen, reception, "Our own handover");
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            db.WebhookEndpoints.Add(new WebhookEndpoint { Url = "https://hooks.example.com/in", ProtectedSecret = "protected", CreatedUtc = StartTime.UtcDateTime });
            await db.SaveChangesAsync();
            await db.WebhookDeliveries.ExecuteDeleteAsync();
        }
        var events = app.Notifier.Events.Count;

        var items = await DemoData.ReplaceAsync(app.Db, helen.Id, app.Settings.Clock, "en", default);
        Assert.True(items > 50, $"{items} demo rows");
        Assert.Equal(items, await DemoData.ReplaceAsync(app.Db, helen.Id, app.Settings.Clock, "en", default));
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            Assert.Equal(items, await DemoData.CountAsync(db, default));
            Assert.Equal(["Facilities", "Reception", "Reception (example)", "Warehouse"], await db.Teams.Select(t => t.Name).OrderBy(n => n).ToListAsync());

            // The colleagues cannot sign in or receive email.
            var people = await db.Users.Where(u => u.IsDemo).ToListAsync();
            Assert.Equal(7, people.Count);
            Assert.All(people, u => Assert.Equal((false, false, false, true), (u.IsActive, u.HasPassword, u.EmailNotifications, u.Email.EndsWith("@demo.invalid", StringComparison.Ordinal))));

            // Nothing was sent or queued.
            Assert.Equal(0, await db.WebhookDeliveries.CountAsync());
        }
        Assert.Equal(events, app.Notifier.Events.Count);

        // The person who pressed the button has a handover to acknowledge and a follow-up.
        var counts = await SuiteSummary.CountAsync(As(helen), app.Db, app.Settings, default);
        Assert.True(counts.ToAcknowledge >= 1 && counts.MyFollowUps >= 1, counts.ToString());

        // A real handover written for a demo colleague in a demo team keeps both when the demo data goes.
        int demoTeamId, demoUserId;
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            demoTeamId = (await db.Teams.SingleAsync(t => t.Name == "Warehouse")).Id;
            demoUserId = (await db.Users.SingleAsync(u => u.Email == "pekka.heinonen@demo.invalid")).Id;
        }
        var form = app.Form(new Team { Id = demoTeamId, Name = "Warehouse" }, "Real handover in a demo team");
        form.FollowUps.Clear();
        var real = await app.Handovers.CreateAsync(As(helen), form, submit: true);
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            // The demo colleagues cannot sign in, so only an earlier assignment can leave one in a real record.
            await db.Handovers.Where(h => h.Id == real.Id).ExecuteUpdateAsync(s => s.SetProperty(h => h.RecipientId, demoUserId));
        }

        Assert.Equal(0, await DemoData.ClearAsync(app.Db, default));
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            Assert.Equal(["Reception", "Warehouse"], await db.Teams.Select(t => t.Name).OrderBy(n => n).ToListAsync());
            Assert.Equal([own.Id, real.Id], await db.Handovers.OrderBy(h => h.Id).Select(h => h.Id).ToListAsync());
            Assert.Equal(["helen@example.com", "pekka.heinonen@demo.invalid"], await db.Users.OrderBy(u => u.Email).Select(u => u.Email).ToListAsync());
            Assert.Empty(await db.Templates.ToListAsync());
            Assert.Equal(3, (await db.WorkAreas.CountAsync(a => a.TeamId == demoTeamId)));
            Assert.DoesNotContain(await db.AuditEntries.Select(e => e.HandoverId).ToListAsync(), id => id is { } value && value != own.Id && value != real.Id);
        }
    }

    [Fact]
    public async Task Demo_data_follows_the_language_and_the_time_zone()
    {
        var helen = await app.UserAsync("Helen", UserRole.Admin);
        var tokyo = new ZoneClock(TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo"), app.Time);
        await DemoData.ReplaceAsync(app.Db, helen.Id, tokyo, "fi", default);
        await using var db = await app.Db.CreateDbContextAsync();
        Assert.Equal(["Kiinteistöhuolto", "Varasto", "Vastaanotto"], await db.Teams.Select(t => t.Name).OrderBy(n => n).ToListAsync());
        var shifts = await db.Handovers.Where(h => h.Status != HandoverStatus.Draft).Select(h => h.ShiftEndUtc).ToListAsync();
        Assert.All(shifts, end => Assert.True(end <= app.Time.GetUtcNow().UtcDateTime));
        // The latest reception shift ended at 15:00 or 23:00 in Tokyo.
        var reception = await db.Handovers.Where(h => h.Team.Name == "Vastaanotto").OrderByDescending(h => h.ShiftEndUtc).FirstAsync();
        var hour = TimeZoneInfo.ConvertTimeFromUtc(reception.ShiftEndUtc, tokyo.Zone).Hour;
        Assert.True(hour is 15 or 23, $"{hour}");
    }
}

/// <summary>Export and import on the application's services, with SQLite or PostgreSQL (see <see cref="TestApp"/>).</summary>
public sealed class SuiteExportDataTests : IAsyncLifetime
{
    private TestApp source = null!;
    private TestApp target = null!;

    public async ValueTask InitializeAsync()
    {
        source = await CreateAsync();
        target = await CreateAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await source.DisposeAsync();
        await target.DisposeAsync();
    }

    private static async Task<JsonNode> ExportAsync(TestApp app)
    {
        await using var db = await app.Db.CreateDbContextAsync();
        var document = await SuiteExportData.ExportAsync(db, app.Time.Now);
        return JsonSerializer.SerializeToNode(document, SuiteExportData.Json)!;
    }

    private static string WithoutExportedAt(JsonNode document)
    {
        var copy = document.DeepClone().AsObject();
        copy.Remove("exportedAt");
        return copy.ToJsonString();
    }

    /// <summary>The checks of the import endpoint, on the document as it travels.</summary>
    private static ImportPlan Plan(JsonNode document)
    {
        var users = document["users"].Deserialize<List<ExportUser>>(SuiteExportData.Json)!;
        var data = document["data"].Deserialize<ExportData>(SuiteExportData.Json)!;
        return SuiteExportData.Validate(users, data);
    }

    private static Task<ImportOutcome> ImportAsync(TestApp app, JsonNode document, string exportId = "export-1") =>
        SuiteExportData.ImportAsync(app.Db, Plan(document), exportId, app.Time.Now.UtcDateTime);

    /// <summary>
    /// The sample data (teams, templates, a week of handovers with follow-ups and amendments), changed settings, a
    /// deactivated user, personal settings, a handover from another app, the suite's demo data and a real handover in a
    /// demo team for a demo colleague.
    /// </summary>
    private static async Task FillAsync(TestApp app)
    {
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            await SampleData.SeedAsync(db, app.Time, "en");
            await db.SaveChangesAsync();
            var settings = await db.Settings.SingleAsync();
            (settings.HandoverRetentionDays, settings.AuditRetentionDays) = (400, 900);
            await db.SaveChangesAsync();
            await db.Users.Where(u => u.Email == "timo@example.com").ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false));
            await db.Users.Where(u => u.Email == "leo@example.com")
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.Locale, "fi").SetProperty(u => u.EmailNotifications, false));
        }
        app.Settings.Reload();

        await using (var db = await app.Db.CreateDbContextAsync())
        {
            var warehouse = await db.Teams.SingleAsync(t => t.Name == "Warehouse");
            var form = new HandoverForm
            {
                TeamId = warehouse.Id,
                Title = "Checklist run: closing round",
                ShiftStartUtc = app.Time.Now.UtcDateTime.AddHours(-2),
                ShiftEndUtc = app.Time.Now.UtcDateTime.AddHours(-1),
                Summary = "Two items were not done.",
                SourceApp = "business-checklists",
                SourceUrl = "https://checklists.old.example/runs/7",
                SourceTitle = "Closing round",
            };
            await app.Handovers.CreateAsync(Actor.Integration("Checklists"), form, submit: true);
        }

        int helen;
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            helen = (await db.Users.SingleAsync(u => u.Email == "admin@example.com")).Id;
        }
        await DemoData.ReplaceAsync(app.Db, helen, app.Settings.Clock, "fi", default);

        await using (var db = await app.Db.CreateDbContextAsync())
        {
            var varasto = await db.Teams.SingleAsync(t => t.Name == "Varasto");
            var pekka = await db.Users.SingleAsync(u => u.Email == "pekka.heinonen@demo.invalid");
            var admin = await db.Users.SingleAsync(u => u.Id == helen);
            var form = new HandoverForm
            {
                TeamId = varasto.Id,
                Title = "Real handover in a demo team",
                ShiftStartUtc = app.Time.Now.UtcDateTime.AddHours(-3),
                ShiftEndUtc = app.Time.Now.UtcDateTime.AddHours(-2),
            };
            var real = await app.Handovers.CreateAsync(As(admin), form, submit: true);
            await db.Handovers.Where(h => h.Id == real.Id).ExecuteUpdateAsync(s => s.SetProperty(h => h.RecipientId, pekka.Id));
        }
    }

    [Fact]
    public async Task The_export_has_the_organisations_data_and_leaves_the_demo_data_out_as_its_removal_would()
    {
        await FillAsync(source);
        var document = await ExportAsync(source);
        var json = document.ToJsonString();

        Assert.Equal(("handover-log", "handover-log-suite-export", 1), ((string)document["app"]!, (string)document["format"]!, (int)document["formatVersion"]!));
        foreach (var secret in new[] { "passwordHash", "securityStamp", "oidcSubject", "isDemo", "lastImportId", "installationId", "searchText", "protectedSecret",
            "Kylmähuone", "Noora" })
        {
            Assert.DoesNotContain(secret, json, StringComparison.OrdinalIgnoreCase);
        }

        // The demo colleague who receives a real handover stays, as when the demo data is removed.
        var users = document["users"]!.AsArray();
        Assert.Equal(["admin@example.com", "employee@example.com", "leo@example.com", "mikko@example.com", "oliver@example.com", "pekka.heinonen@demo.invalid",
            "sofia@example.com", "supervisor@example.com", "timo@example.com"], users.Select(u => (string)u!["email"]!));
        Assert.Equal(Enumerable.Range(1, 9).Select(i => $"u{i}"), users.Select(u => (string)u!["ref"]!));
        Assert.False((bool)users[8]!["active"]!);
        Assert.Equal("""{"locale":"fi","emailNotifications":false}""", users[2]!["prefs"]!.ToJsonString());

        var data = document["data"]!;
        Assert.Equal("""{"organizationName":"Example Ltd","timeZoneId":"Europe/Helsinki","handoverRetentionDays":400,"auditRetentionDays":900}""",
            data["settings"]!.ToJsonString());
        Assert.Equal(["Reception", "Warehouse", "Facilities", "Varasto"], data["teams"]!.AsArray().Select(t => (string)t!["name"]!));
        Assert.Equal(3, data["teams"]![3]!["workAreas"]!.AsArray().Count);
        Assert.Equal(["Shift handover", "Warehouse shift handover"], data["templates"]!.AsArray().Select(t => (string)t!["name"]!));

        var handovers = data["handovers"]!.AsArray();
        var fromChecklists = handovers.Single(h => (string?)h!["sourceApp"] == "business-checklists")!;
        Assert.Equal(("Closing round", null, "submitted"), ((string?)fromChecklists["sourceName"], (string?)fromChecklists["author"], (string)fromChecklists["status"]!));
        Assert.Equal("u6", (string)handovers.Single(h => (string)h!["title"]! == "Real handover in a demo team")!["recipient"]!);
        Assert.Contains(handovers, h => (string)h!["status"]! == "acknowledged" && h["amendments"]!.AsArray().Count > 0);
        Assert.Contains(handovers, h => (string)h!["status"]! == "draft");
        Assert.Equal(handovers.Select(h => (int)h!["id"]!).Order(), handovers.Select(h => (int)h!["id"]!));
        Assert.EndsWith("Z", (string)handovers[0]!["shiftStart"]!, StringComparison.Ordinal);
        Assert.All(data["auditTrail"]!.AsArray(), e => Assert.DoesNotContain("id", e!.AsObject().Select(p => p.Key)));

        var counts = document["counts"]!;
        Assert.Equal(handovers.Count, (int)counts["handovers"]!);
        Assert.Equal(handovers.Sum(h => h!["followUps"]!.AsArray().Count), (int)counts["followUps"]!);
        Assert.Equal(data["auditTrail"]!.AsArray().Count, (int)counts["auditEntries"]!);

        Assert.Equal(WithoutExportedAt(document), WithoutExportedAt(await ExportAsync(source)));
    }

    [Fact]
    public async Task A_round_trip_into_an_empty_app_gives_the_same_document()
    {
        await FillAsync(source);
        var document = await ExportAsync(source);

        // The new installation has the administrator who runs the import, and demo data.
        var helen = new User { Name = "Helen Admin", Email = "admin@example.com", Role = UserRole.Admin, Locale = "en" };
        await using (var db = await target.Db.CreateDbContextAsync())
        {
            db.Users.Add(helen);
            await db.SaveChangesAsync();
        }
        await DemoData.ReplaceAsync(target.Db, helen.Id, target.Settings.Clock, "en", default);
        await using (var db = await target.Db.CreateDbContextAsync())
        {
            Assert.Empty(await SuiteExportData.BlockingAsync(db));
        }

        var import = document.DeepClone();
        import["users"]![0]!["email"] = "Admin@Example.COM";
        var outcome = await ImportAsync(target, import, "f1e2d3c4-0000-4000-8000-000000000001");
        Assert.True(outcome.Succeeded);
        Assert.Equal((1, 8), (outcome.UsersMatched, outcome.UsersCreated));
        Assert.Equal(document["counts"]!.ToJsonString(), JsonSerializer.Serialize(outcome.Imported));
        target.Settings.Reload();

        Assert.Equal(WithoutExportedAt(document), WithoutExportedAt(await ExportAsync(target)));
        await using (var db = await target.Db.CreateDbContextAsync())
        {
            Assert.Equal(0, await DemoData.CountAsync(db, default));
            Assert.Equal("f1e2d3c4-0000-4000-8000-000000000001", (await db.Settings.SingleAsync()).LastImportId);
            Assert.Equal("test-installation", (await db.Settings.SingleAsync()).InstallationId);
            Assert.Equal(helen.Id, (await db.Users.SingleAsync(u => u.Email == "admin@example.com")).Id);
            var created = await db.Users.Where(u => u.Id != helen.Id).ToListAsync();
            Assert.All(created, u => Assert.Equal((false, null, UserRole.Employee), (u.HasPassword, u.OidcSubject, u.Role)));
        }
        Assert.Empty(target.Notifier.Events);

        // The imported content works as before: search, the protection of acknowledged handovers, new records.
        var found = await target.Handovers.HistoryAsync(As(helen), new HistoryQuery { Text = "closing round" });
        Assert.Single(found.Items);
        int Max(Func<JsonNode, IEnumerable<int>> ids) => ids(document["data"]!).Max();
        var team = await target.TeamAsync("New team", null, "New area");
        Assert.True(team.Id > Max(d => d["teams"]!.AsArray().Select(t => (int)t!["id"]!)));
        Assert.True(team.WorkAreas[0].Id > Max(d => d["teams"]!.AsArray().SelectMany(t => t!["workAreas"]!.AsArray()).Select(a => (int)a!["id"]!)));
        var emma = await target.UserAsync("Emma", UserRole.Employee, team);
        var handover = await target.SubmittedAsync(helen, team, "First new handover", emma.Id);
        Assert.True(handover.Id > Max(d => d["handovers"]!.AsArray().Select(h => (int)h!["id"]!)));
        Assert.True((await target.LoadAsync(handover.Id)).FollowUps[0].Id
            > Max(d => d["handovers"]!.AsArray().SelectMany(h => h!["followUps"]!.AsArray()).Select(f => (int)f!["id"]!)));
        await target.Handovers.AcknowledgeAsync(As(emma), handover.Id, null, null);
        var amendment = await target.Handovers.AmendAsync(As(helen), handover.Id, "Correction", "The seal was checked.");
        Assert.True(amendment.Id > Max(d => d["handovers"]!.AsArray().SelectMany(h => h!["amendments"]!.AsArray()).Select(a => (int)a!["id"]!)));
        await using (var db = await target.Db.CreateDbContextAsync())
        {
            var template = new HandoverTemplate { Name = "New template", CreatedUtc = StartTime.UtcDateTime };
            db.Templates.Add(template);
            await db.SaveChangesAsync();
            Assert.True(template.Id > Max(d => d["templates"]!.AsArray().Select(t => (int)t!["id"]!)));

            // An imported acknowledged handover is protected like any other.
            var locked = (int)document["data"]!["handovers"]!.AsArray().First(h => (string)h!["status"]! == "acknowledged")!["id"]!;
            db.Activities.Add(new HandoverActivity { HandoverId = locked, Text = "Added afterwards" });
            await Assert.ThrowsAnyAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }

        // The app is no longer empty: a second import is refused and changes nothing.
        var again = await ImportAsync(target, document);
        Assert.False(again.Succeeded);
        Assert.Equal(5, again.Blocking["teams"]);
    }

    [Fact]
    public async Task An_app_with_data_of_its_own_refuses_the_import()
    {
        await FillAsync(source);
        var document = await ExportAsync(source);
        await target.TeamAsync("Our own team");
        var outcome = await ImportAsync(target, document);
        Assert.False(outcome.Succeeded);
        Assert.Equal("""{"teams":1}""", JsonSerializer.Serialize(outcome.Blocking));
        await using var db = await target.Db.CreateDbContextAsync();
        Assert.Equal((1, 0, 0), (await db.Teams.CountAsync(), await db.Users.CountAsync(), await db.Handovers.CountAsync()));
        Assert.Null((await db.Settings.SingleAsync()).LastImportId);
    }

    [Fact]
    public async Task A_document_that_is_not_valid_is_refused_before_anything_is_written()
    {
        await FillAsync(source);
        var document = await ExportAsync(source);
        JsonNode Acknowledged(JsonNode d) => d["data"]!["handovers"]!.AsArray().First(h => h!["amendments"]!.AsArray().Count > 0)!;
        void Refused(Action<JsonNode> change, string detail)
        {
            var copy = document.DeepClone();
            change(copy);
            var e = Assert.ThrowsAny<Exception>(() => Plan(copy));
            Assert.True(e is InvalidDocumentException or JsonException, e.ToString());
            Assert.Contains(detail, e.Message, StringComparison.Ordinal);
        }

        Refused(d => d["data"]!["handovers"]![0]!["teamId"] = 999, "unknown teamId 999");
        Refused(d => d["data"]!["handovers"]![0]!["author"] = "u99", "unknown user ref u99");
        Refused(d => d["data"]!["handovers"]![1]!["uid"] = d["data"]!["handovers"]![0]!["uid"]!.DeepClone(), "uid");
        Refused(d => d["data"]!["handovers"]![1]!["id"] = (int)d["data"]!["handovers"]![0]!["id"]!, "duplicate id");
        Refused(d => d["data"]!["handovers"]![0]!["shiftEnd"] = (string)d["data"]!["handovers"]![0]!["shiftStart"]!, "shiftEnd must be after shiftStart");
        Refused(d => d["data"]!["handovers"]![0]!["status"] = "lost", "status");
        Refused(d => d["data"]!["handovers"]![0]!["workAreaId"] = (int)d["data"]!["teams"]![3]!["workAreas"]![0]!["id"]!, "is not a work area of the team");
        Refused(d => Acknowledged(d)["status"] = "submitted", "acknowledgedAt does not match the status");
        Refused(d => Acknowledged(d)["amendments"]![0]!["reason"] = " ", "reason is required");
        Refused(d => d["data"]!["templates"]![1]!["name"] = (string)d["data"]!["templates"]![0]!["name"]!, "duplicate name");
        Refused(d => d["data"]!["templates"]![0]!["teamId"] = 777, "unknown teamId 777");
        Refused(d => d["data"]!["teams"]![0]!["members"] = new JsonArray("u1", "u1"), "duplicate member");
        Refused(d => d["data"]!["settings"]!["timeZoneId"] = "Europe/Nowhere", "timeZoneId");
        Refused(d => d["data"]!["settings"]!["auditRetentionDays"] = 5, "retention");
        Refused(d => d["data"]!["auditTrail"]![0]!["actor"] = "u42", "unknown user ref u42");
        Refused(d => d["users"]![1]!["email"] = "ADMIN@example.com", "duplicate email");
        Refused(d => d["users"]![0]!["prefs"]!["locale"] = "sv", "locale");
        Refused(d => d["data"]!["handovers"]![0]!.AsObject().Remove("title"), "title");

        await using var db = await target.Db.CreateDbContextAsync();
        Assert.Equal((0, 0), (await db.Users.CountAsync(), await db.Teams.CountAsync()));
    }

    [Fact]
    public void Url_rewrites_use_the_longest_matching_prefix()
    {
        var rewrites = new List<(string, string)> { ("https://checklists.old.example/runs", "https://runs.example"), ("https://checklists.old.example", "https://checklists.new.example") };
        Assert.Equal("https://runs.example/7", SuiteExport.Rewrite("https://checklists.old.example/runs/7", rewrites));
        Assert.Equal("https://checklists.new.example/lists/2", SuiteExport.Rewrite("https://checklists.old.example/lists/2", rewrites));
        Assert.Equal("https://elsewhere.example/x", SuiteExport.Rewrite("https://elsewhere.example/x", rewrites));
        Assert.Null(SuiteExport.Rewrite(null, rewrites));
    }

    [Fact]
    public async Task Equipment_problems_keep_their_links_through_export_and_import_and_url_rewrites_move_them()
    {
        const string Old = "https://equipment.old.example";
        const string New = "https://equipment.new.example";
        await FillAsync(source);
        await using (var db = await source.Db.CreateDbContextAsync())
        {
            var admin = await db.Users.SingleAsync(u => u.Email == "admin@example.com");
            var acknowledged = await db.Handovers.Where(h => !h.IsDemo && h.Status == HandoverStatus.Acknowledged).OrderBy(h => h.Id).FirstAsync();
            var submitted = await db.Handovers.Where(h => !h.IsDemo && h.Status == HandoverStatus.Submitted).OrderBy(h => h.Id).FirstAsync();
            var demo = await db.Handovers.Where(h => h.IsDemo).OrderBy(h => h.Id).FirstAsync();
            // Problems are not part of the handover's locked content: they are added to an acknowledged handover too.
            db.EquipmentProblems.AddRange(Problem(acknowledged.Id, admin.Id, linked: true), Problem(submitted.Id, admin.Id, linked: false),
                Problem(demo.Id, admin.Id, linked: true, demo: true));
            await db.SaveChangesAsync();
        }

        var document = await ExportAsync(source);
        var problems = document["data"]!["handovers"]!.AsArray().SelectMany(h => h!["equipmentProblems"]!.AsArray()).ToList();
        Assert.Equal(2, problems.Count);
        Assert.Equal(2, (int)document["counts"]!["equipmentProblems"]!);
        Assert.DoesNotContain("sendError", document.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        var linked = problems.Single(p => p!["linkedAt"] is not null)!;
        Assert.Equal(("broken", "u1", $"{Old}/equipment/item-1#problem-report-1", "maintenance"),
            ((string)linked["kind"]!, (string)linked["reportedBy"]!, (string)linked["problemUrl"]!, (string)linked["itemStatus"]!));
        Assert.Null(problems.Single(p => p!["linkedAt"] is null)!["problemUrl"]);

        // The import of the endpoint, with the address of Equipment Checkout moved.
        var body = new JsonObject
        {
            ["contract"] = 1,
            ["exportId"] = "f1e2d3c4-0000-4000-8000-000000000002",
            ["document"] = document.DeepClone(),
            ["urlRewrites"] = new JsonArray(new JsonObject { ["from"] = Old, ["to"] = New }),
        };
        var (request, _) = SuiteExport.Read(JsonSerializer.SerializeToElement(body), "en");
        Assert.NotNull(request);
        var outcome = await SuiteExportData.ImportAsync(target.Db, request.Value.Plan, request.Value.ExportId, target.Time.Now.UtcDateTime);
        Assert.True(outcome.Succeeded);
        Assert.Equal(2, outcome.Imported["equipmentProblems"]);
        target.Settings.Reload();

        var again = await ExportAsync(target);
        Assert.Equal(WithoutExportedAt(document).Replace(Old, New, StringComparison.Ordinal), WithoutExportedAt(again));
        await using (var db = await target.Db.CreateDbContextAsync())
        {
            var imported = await db.EquipmentProblems.AsNoTracking().OrderBy(p => p.Id).ToListAsync();
            Assert.Equal([true, false], imported.Select(p => p.IsLinked));
            Assert.All(imported, p => Assert.Null(p.SendError));
            Assert.All(imported, p => Assert.StartsWith(New + "/equipment/item-1", p.ItemUrl, StringComparison.Ordinal));

            // New problems continue after the imported ids.
            var next = Problem(imported[0].HandoverId, imported[0].ReportedById!.Value, linked: false);
            db.EquipmentProblems.Add(next);
            await db.SaveChangesAsync();
            Assert.True(next.Id > imported.Max(p => p.Id));
        }

        // Addresses that are not http or https are refused.
        var bad = document.DeepClone();
        bad["data"]!["handovers"]!.AsArray().SelectMany(h => h!["equipmentProblems"]!.AsArray()).First(p => p!["linkedAt"] is not null)!["problemUrl"] = "javascript:alert(1)";
        var refusal = Assert.Throws<InvalidDocumentException>(() => Plan(bad));
        Assert.Contains("problemUrl must be an http or https address", refusal.Message, StringComparison.Ordinal);

        static EquipmentProblem Problem(int handoverId, int reportedBy, bool linked, bool demo = false) => new()
        {
            HandoverId = handoverId,
            Kind = linked ? EquipmentProblemKind.Broken : EquipmentProblemKind.Missing,
            Note = linked ? "The lifting handle is loose." : null,
            TakeOutOfUse = linked,
            ItemId = "item-1",
            ItemTag = "TL-012",
            ItemName = "Pallet jack",
            ItemUrl = $"{Old}/equipment/item-1",
            SourceTitle = "Night shift 22.3.2027",
            ProblemRef = linked ? "report-1" : null,
            ProblemUrl = linked ? $"{Old}/equipment/item-1#problem-report-1" : null,
            ItemStatus = linked ? "maintenance" : null,
            ReportedById = reportedBy,
            CreatedUtc = StartTime.UtcDateTime,
            LinkedUtc = linked ? StartTime.UtcDateTime.AddSeconds(2) : null,
            SendError = linked ? null : "unavailable",
            IsDemo = demo,
        };
    }
}

/// <summary>The suite endpoints for the demo data, the feed, the agenda, export and import, on the running application with single sign-on.</summary>
public sealed class SuiteEndpointTests : IAsyncDisposable
{
    private readonly FakeOidcProvider provider = new();
    private readonly List<AppFactory> apps = [];

    public async ValueTask DisposeAsync()
    {
        foreach (var app in apps)
        {
            await app.DisposeAsync();
        }
        provider.Dispose();
    }

    private AppFactory App(bool sampleData)
    {
        var app = new AppFactory { Provider = provider, Settings = FakeOidcProvider.Settings(localLogin: false), SampleData = sampleData };
        apps.Add(app);
        return app;
    }

    private string Token(string subject = "export-boss", string role = "admin") =>
        provider.Sign(FakeOidcProvider.Person(subject, subject + "@example.com", role));

    private static async Task<HttpResponseMessage> SendAsync(AppFactory app, HttpMethod method, string path, string? token, HttpContent? content = null,
        string? language = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = content };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        if (language is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept-Language", language);
        }
        return await SingleSignOnTests.Client(app).SendAsync(request);
    }

    /// <summary>
    /// A refusal of the checks of a suite endpoint: RFC 9457 problem details (<c>application/problem+json</c>) with the
    /// <c>error</c> code and a <c>message</c> as extension members.
    /// </summary>
    internal static async Task<JsonElement> ProblemAsync(HttpResponseMessage response, string code)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(code, body.GetProperty("error").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("message").GetString()), code);
        Assert.Equal((int)response.StatusCode, body.GetProperty("status").GetInt32());
        return body;
    }

    private async Task<string> ExportAsync(AppFactory app)
    {
        var response = await SendAsync(app, HttpMethod.Get, SuiteExport.ExportPath, Token());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        return await response.Content.ReadAsStringAsync();
    }

    private async Task<JsonElement> StatusAsync(AppFactory app)
    {
        var response = await SendAsync(app, HttpMethod.Get, SuiteExport.ImportPath, Token());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<HttpResponseMessage> ImportAsync(AppFactory app, JsonNode document, JsonArray? rewrites = null)
    {
        var body = new JsonObject { ["contract"] = 1, ["exportId"] = "0b7f9a52-6f0a-4c43-a1a8-3d4c8f1e2a90", ["document"] = document.DeepClone(), ["urlRewrites"] = rewrites };
        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        return await SendAsync(app, HttpMethod.Post, SuiteExport.ImportPath, Token(), content);
    }

    private static string WithoutExportedAt(string json)
    {
        var node = JsonNode.Parse(json)!.AsObject();
        node.Remove("exportedAt");
        return node.ToJsonString();
    }

    [Fact]
    public async Task The_demo_data_is_added_and_removed_by_administrators()
    {
        var app = App(sampleData: false);
        var employee = Token("demo-employee", "employee");
        var get = await SendAsync(app, HttpMethod.Get, SuiteDemo.Path, employee);
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal("""{"contract":1,"app":"handover-log","demo":{"present":false,"items":0}}""", (await get.Content.ReadFromJsonAsync<JsonElement>()).GetRawText());
        var notAdmin = await SendAsync(app, HttpMethod.Post, SuiteDemo.Path, employee, language: "fi");
        Assert.Equal(HttpStatusCode.Forbidden, notAdmin.StatusCode);
        var refusal = await ProblemAsync(notAdmin, "forbidden");
        Assert.Equal(("Vain pääkäyttäjät voivat lisätä tai poistaa esittelytiedot.", "Only administrators can add or remove the demo data."),
            (refusal.GetProperty("message").GetString(), refusal.GetProperty("title").GetString()));
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(app, HttpMethod.Delete, SuiteDemo.Path, employee)).StatusCode);
        var anonymous = await SendAsync(app, HttpMethod.Post, SuiteDemo.Path, null);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        await ProblemAsync(anonymous, "unauthorized");
        var badZone = await SendAsync(app, HttpMethod.Post, SuiteDemo.Path + "?tz=Mars/Olympus", Token());
        Assert.Equal(HttpStatusCode.BadRequest, badZone.StatusCode);
        Assert.Equal(SuiteFeed.ZoneProblem, (await ProblemAsync(badZone, "validation")).GetProperty("title").GetString());

        var added = await SendAsync(app, HttpMethod.Post, SuiteDemo.Path + "?tz=Europe/Helsinki", Token());
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        var demo = (await added.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("demo");
        Assert.True(demo.GetProperty("present").GetBoolean());
        var items = demo.GetProperty("items").GetInt32();
        Assert.Equal(items, (await (await SendAsync(app, HttpMethod.Post, SuiteDemo.Path, Token())).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("demo").GetProperty("items").GetInt32());

        // Equipment Checkout's example data links to the evening shift handover about the tablet.
        foreach (var (language, title) in new[] { ("fi", "Iltavuoron vaihto"), ("en", "Evening shift handover") })
        {
            var posted = await (await SendAsync(app, HttpMethod.Post, SuiteDemo.Path + "?tz=Europe/Helsinki", Token(), language: language)).Content.ReadFromJsonAsync<JsonElement>();
            await using var db = await app.Services.GetRequiredService<IDbContextFactory<HandoverDbContext>>().CreateDbContextAsync();
            var evening = await db.Handovers.SingleAsync(h => h.IsDemo && h.Title == title);
            Assert.Equal(HandoverStatus.Acknowledged, evening.Status);
            Assert.Contains("DEMO-TB-02", evening.Summary, StringComparison.Ordinal);
            // The damage was reported at 21.40, right after the handover was submitted.
            var submitted = TimeZoneInfo.ConvertTimeFromUtc(evening.SubmittedUtc!.Value, TimeZoneInfo.FindSystemTimeZoneById("Europe/Helsinki"));
            Assert.Equal(new TimeOnly(21, 35), TimeOnly.FromDateTime(submitted));
            var records = posted.GetProperty("demo").GetProperty("records");
            Assert.Equal($"{FakeOidcProvider.PublicUrl}/handovers/{evening.Id}", records.GetProperty("handover-evening").GetString());
            var read = await (await SendAsync(app, HttpMethod.Get, SuiteDemo.Path, employee)).Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(records.GetRawText(), read.GetProperty("demo").GetProperty("records").GetRawText());
        }

        // The administrator who pressed the button sees their own part of it on the dashboard.
        var summary = await (await SendAsync(app, HttpMethod.Get, SuiteSummary.Path, Token())).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(summary.GetProperty("items")[0].GetProperty("value").GetInt32() >= 1);
        var feed = await SendAsync(app, HttpMethod.Get, SuiteFeed.Path + "?tz=Europe/Helsinki", Token());
        Assert.Equal(HttpStatusCode.OK, feed.StatusCode);
        var feedBody = await feed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((1, "handover-log"), (feedBody.GetProperty("contract").GetInt32(), feedBody.GetProperty("app").GetString()));
        Assert.All(feedBody.GetProperty("items").EnumerateArray(), i => Assert.StartsWith(FakeOidcProvider.PublicUrl + "/handovers/", i.GetProperty("url").GetString(), StringComparison.Ordinal));

        var removed = await SendAsync(app, HttpMethod.Delete, SuiteDemo.Path, Token());
        Assert.Equal("""{"contract":1,"app":"handover-log","demo":{"present":false,"items":0}}""", (await removed.Content.ReadFromJsonAsync<JsonElement>()).GetRawText());
    }

    [Fact]
    public async Task The_feed_and_the_agenda_check_their_parameters()
    {
        var app = App(sampleData: true);
        foreach (var bad in new[] { "?date=22.3.2027", "?tz=Mars/Olympus" })
        {
            var response = await SendAsync(app, HttpMethod.Get, SuiteFeed.Path + bad, Token(), language: "fi");
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("Tarkista pyyntö: kenttä puuttuu tai ei kelpaa.", (await ProblemAsync(response, "validation")).GetProperty("message").GetString());
        }
        foreach (var bad in new[] { "", "?from=2027-03-22", "?from=2027-03-22&to=2027-03-21", "?from=2027-01-01&to=2027-06-30" })
        {
            var response = await SendAsync(app, HttpMethod.Get, SuiteAgenda.Path + bad, Token());
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("Check the request: a field is missing or not valid.", (await ProblemAsync(response, "validation")).GetProperty("message").GetString());
        }

        // The sample warehouse worker has follow-ups of the sample data.
        var oliver = provider.Sign(FakeOidcProvider.Person("agenda-oliver", "oliver@example.com", "employee"));
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var agenda = await SendAsync(app, HttpMethod.Get, $"{SuiteAgenda.Path}?from={today.AddDays(-10):yyyy-MM-dd}&to={today.AddDays(10):yyyy-MM-dd}&tz=Europe/Helsinki", oliver);
        Assert.Equal(HttpStatusCode.OK, agenda.StatusCode);
        var body = await agenda.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal($"{today.AddDays(-10):yyyy-MM-dd}", body.GetProperty("from").GetString());
        Assert.All(body.GetProperty("items").EnumerateArray(), i =>
        {
            Assert.StartsWith("followup:", i.GetProperty("id").GetString(), StringComparison.Ordinal);
            Assert.True(i.GetProperty("allDay").GetBoolean());
            Assert.True(i.GetProperty("mine").GetBoolean());
        });

        // With scope=all also what waits for an acknowledgement, as many as in the summary; another value is ignored.
        var range = $"{SuiteAgenda.Path}?from={today.AddDays(-84):yyyy-MM-dd}&to={today.AddDays(7):yyyy-MM-dd}&tz=Europe/Helsinki";
        var all = await (await SendAsync(app, HttpMethod.Get, range + "&scope=all", oliver)).Content.ReadFromJsonAsync<JsonElement>();
        var waiting = all.GetProperty("items").EnumerateArray().Where(i => !i.GetProperty("id").GetString()!.StartsWith("followup:", StringComparison.Ordinal)).ToList();
        var summary = await (await SendAsync(app, HttpMethod.Get, SuiteSummary.Path, oliver)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.NotEmpty(waiting);
        Assert.Equal(summary.GetProperty("items")[0].GetProperty("value").GetInt32(), waiting.Count);
        Assert.All(waiting, i => Assert.Equal(("warning", true), (i.GetProperty("tone").GetString(), i.GetProperty("mine").GetBoolean())));
        var unknown = await (await SendAsync(app, HttpMethod.Get, range + "&scope=team", oliver)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.All(unknown.GetProperty("items").EnumerateArray(), i => Assert.StartsWith("followup:", i.GetProperty("id").GetString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Export_and_import_need_an_administrator()
    {
        var app = App(sampleData: false);
        var endpoints = new[] { (HttpMethod.Get, SuiteExport.ExportPath), (HttpMethod.Get, SuiteExport.ImportPath), (HttpMethod.Post, SuiteExport.ImportPath) };
        foreach (var (method, path) in endpoints)
        {
            var missing = await SendAsync(app, method, path, null);
            Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
            Assert.Equal("Bearer", missing.Headers.WwwAuthenticate.Single().Scheme);
            await ProblemAsync(missing, "unauthorized");
            var refused = await SendAsync(app, method, path, Token("export-employee", "employee"));
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Equal("no-store", refused.Headers.CacheControl!.ToString());
            Assert.Equal("Only administrators can export or import the data.", (await ProblemAsync(refused, "forbidden")).GetProperty("message").GetString());
        }
    }

    [Fact]
    public async Task The_suite_moves_the_data_to_an_empty_app()
    {
        var source = App(sampleData: true);
        var exported = await ExportAsync(source);
        var document = JsonNode.Parse(exported)!;
        Assert.Equal(1, (int)document["contract"]!);
        Assert.Matches(@"^\d+\.\d+\.\d+$", (string)document["appVersion"]!);
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$", (string)document["exportedAt"]!);

        var target = App(sampleData: false);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(target, HttpMethod.Post, SuiteDemo.Path, Token())).StatusCode);
        var before = await StatusAsync(target);
        const string Empty = """{"contract":1,"app":"handover-log","empty":true,"blocking":{},"demo":true,"accepts":[{"format":"handover-log-suite-export","formatVersions":[1]}],"importedFrom":null}""";
        Assert.Equal(Empty, before.GetRawText());

        // A refused document changes nothing.
        var newer = document.DeepClone();
        newer["formatVersion"] = 2;
        var unsupported = await ImportAsync(target, newer);
        Assert.Equal(HttpStatusCode.BadRequest, unsupported.StatusCode);
        // The import's own errors are the suite contract's {"error", "detail"} objects, with the translated message.
        Assert.Equal("application/json", unsupported.Content.Headers.ContentType?.MediaType);
        Assert.Equal("""{"error":"unsupported_format","message":"The document is not an export of Handover Log, or it is from a newer version of the app."}""",
            (await unsupported.Content.ReadFromJsonAsync<JsonElement>()).GetRawText());
        var broken = document.DeepClone();
        broken["data"]!["handovers"]![0]!["teamId"] = 999;
        var invalid = await ImportAsync(target, broken);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var problem = await invalid.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(("invalid_document", "The export document is not valid. Nothing was imported."),
            (problem.GetProperty("error").GetString(), problem.GetProperty("message").GetString()));
        Assert.Contains("teamId 999", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
        var notJson = await SendAsync(target, HttpMethod.Post, SuiteExport.ImportPath, Token(), new StringContent("{", Encoding.UTF8, "application/json"), "fi");
        Assert.Equal(HttpStatusCode.BadRequest, notJson.StatusCode);
        var notJsonBody = await notJson.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(("invalid_document", "Vientitiedosto ei kelpaa. Mitään ei tuotu."),
            (notJsonBody.GetProperty("error").GetString(), notJsonBody.GetProperty("message").GetString()));
        var badRewrite = await ImportAsync(target, document, [new JsonObject { ["from"] = "checklists.old.example", ["to"] = "https://checklists.new.example" }]);
        Assert.Equal(HttpStatusCode.BadRequest, badRewrite.StatusCode);
        Assert.Equal(before.GetRawText(), (await StatusAsync(target)).GetRawText());

        // A handover from another app keeps its link, rewritten to the other app's new address.
        var withSource = document.DeepClone();
        var first = withSource["data"]!["handovers"]![0]!;
        first["sourceApp"] = "business-checklists";
        first["sourceUrl"] = "https://checklists.old.example/runs/7";
        var response = await ImportAsync(target, withSource, [new JsonObject { ["from"] = "https://checklists.old.example", ["to"] = "https://checklists.new.example" }]);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var answer = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((1, "handover-log"), (answer.GetProperty("contract").GetInt32(), answer.GetProperty("app").GetString()));
        Assert.Equal(document["counts"]!.ToJsonString(), answer.GetProperty("imported").GetRawText());
        Assert.Equal("""{"matched":1,"created":8}""", answer.GetProperty("users").GetRawText());

        var after = await StatusAsync(target);
        Assert.False(after.GetProperty("empty").GetBoolean());
        Assert.False(after.GetProperty("demo").GetBoolean());
        Assert.Equal("0b7f9a52-6f0a-4c43-a1a8-3d4c8f1e2a90", after.GetProperty("importedFrom").GetString());
        var reexported = JsonNode.Parse(await ExportAsync(target))!;
        Assert.Equal("https://checklists.new.example/runs/7", (string)reexported["data"]!["handovers"]![0]!["sourceUrl"]!);
        first["sourceUrl"] = "https://checklists.new.example/runs/7";
        Assert.Equal(WithoutExportedAt(withSource.ToJsonString()), WithoutExportedAt(reexported.ToJsonString()));

        // The settings are in use at once, and a second import is refused.
        Assert.Equal("Example Ltd", target.Services.GetRequiredService<SettingsService>().Current.Settings.OrganizationName);
        var conflict = await ImportAsync(target, document);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var refusal = await conflict.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(("not_empty", "The app already has data of its own. Import only into an empty app."),
            (refusal.GetProperty("error").GetString(), refusal.GetProperty("message").GetString()));
        Assert.Equal((int)document["counts"]!["handovers"]!, refusal.GetProperty("blocking").GetProperty("handovers").GetInt32());

        // An imported person is linked at their first single sign-on.
        var employee = await SendAsync(target, HttpMethod.Get, SuiteSummary.Path, provider.Sign(FakeOidcProvider.Person("emma-sso", "employee@example.com", "employee")));
        Assert.Equal(HttpStatusCode.OK, employee.StatusCode);
        await using var db = await target.Services.GetRequiredService<IDbContextFactory<HandoverDbContext>>().CreateDbContextAsync();
        Assert.Equal("emma-sso", (await db.Users.SingleAsync(u => u.Email == "employee@example.com")).OidcSubject);
    }
}
