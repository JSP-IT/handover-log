using System.Net;
using System.Text;
using HandoverLog.Domain;
using HandoverLog.Handovers;
using HandoverLog.Reports;
using static HandoverLog.Tests.TestApp;

namespace HandoverLog.Tests;

public sealed class ReportTests
{
    [Theory]
    [InlineData("=SUM(A1:A9)", "'=SUM(A1:A9)")]
    [InlineData("+358 40 123", "'+358 40 123")]
    [InlineData("-1", "'-1")]
    [InlineData("@cmd", "'@cmd")]
    [InlineData("plain text", "plain text")]
    [InlineData("a;b", "\"a;b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("two\nlines", "\"two\nlines\"")]
    public void Csv_fields_are_quoted_and_cannot_run_as_formulas(string value, string expected)
    {
        Assert.Equal(expected, Csv.Field(value, ';'));
    }

    [Fact]
    public void Csv_files_have_a_byte_order_mark_and_the_languages_separator()
    {
        var fi = Csv.Write("fi", ["Nimi", "Määrä"], [["Äänekoski", "1,5"]]);
        var en = Csv.Write("en", ["Name", "Amount"], [["Oulu", "1,5"]]);

        Assert.Equal(Encoding.UTF8.GetPreamble(), fi[..3]);
        Assert.Equal("Nimi;Määrä\r\nÄänekoski;1,5\r\n", Encoding.UTF8.GetString(fi[3..]));
        Assert.Equal("Name,Amount\r\nOulu,\"1,5\"\r\n", Encoding.UTF8.GetString(en[3..]));
    }

    [Fact]
    public async Task The_handover_csv_has_each_teams_local_times()
    {
        await using var app = await CreateAsync();
        var stockholm = await app.TeamAsync("Stockholm office", "Europe/Stockholm");
        var author = await app.UserAsync("Author", UserRole.Employee, stockholm);
        await app.SubmittedAsync(author, stockholm, "=HYPERLINK(\"x\")");

        var items = await app.Handovers.ReportAsync(As(author), new HistoryQuery(), 100);
        var csv = Encoding.UTF8.GetString(Csv.Handovers(items, app.Settings.ClockFor, "en"));
        var lines = csv.TrimStart('\uFEFF').Split("\r\n");

        Assert.StartsWith("No.,Team,Work area,Title,", lines[0], StringComparison.Ordinal);
        // The shift ended 06:00 UTC, which is 07:00 in Stockholm (08:00 in Helsinki, the organisation's zone).
        Assert.Contains(",2027-03-21 23:00,2027-03-22 07:00,Europe/Stockholm,Normal,Awaiting acknowledgement,Author,,2027-03-22 07:00,,,1,0,1,0,", lines[1], StringComparison.Ordinal);
        Assert.Contains("\"'=HYPERLINK(\"\"x\"\")\"", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_follow_up_csv_is_in_finnish_with_semicolons()
    {
        await using var app = await CreateAsync();
        var team = await app.TeamAsync("Varasto");
        var author = await app.UserAsync("Author", UserRole.Employee, team);
        await app.SubmittedAsync(author, team);

        var items = await app.Handovers.FollowUpsAsync(As(author), new FollowUpQuery { Status = null });
        var csv = Encoding.UTF8.GetString(Csv.FollowUps(items, app.Settings.ClockFor, "fi")).TrimStart('\uFEFF');

        Assert.StartsWith("Nro;Vuoronvaihto;Tiimi;", csv, StringComparison.Ordinal);
        Assert.Contains(";Night shift;Varasto;Check the door seal;;Ei vastuuhenkilöä;;Korkea;Avoin;", csv, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_pdfs_render_every_part_of_a_handover_in_both_languages()
    {
        await using var app = await CreateAsync();
        var team = await app.TeamAsync("Kiinteistöhuolto", "Europe/Helsinki", "Lämpökeskus");
        var author = await app.UserAsync("Author", UserRole.Employee, team);
        var reader = await app.UserAsync("Reader", UserRole.Employee, team);
        var form = app.Form(team, "Yövuoro: hälytys äänimerkillä", reader.Id);
        form.Sections.Add(new SectionForm { Title = "Tarkistukset", Kind = SectionKind.Checklist, Items = [new() { Label = "Ovet", Checked = true }, new() { Label = "Valot" }] });
        var handover = await app.Handovers.CreateAsync(As(author), form, submit: true);
        await app.Handovers.AcknowledgeAsync(As(reader), handover.Id, null, "Luettu.");
        await app.Handovers.AmendAsync(As(author), handover.Id, "Unohtui", "Myös takaovi tarkistettu.");
        var view = await app.Handovers.GetAsync(As(author), handover.Id);

        foreach (var language in new[] { "fi", "en" })
        {
            var single = HandoverPdf.Handover(view!, "Esimerkki Oy", language, StartTime.UtcDateTime);
            var list = HandoverPdf.History(await app.Handovers.ReportAsync(As(author), new HistoryQuery(), 10), app.Settings.ClockFor, app.Settings.Clock,
                "Esimerkki Oy", "", 10, language);
            Assert.Equal("%PDF-"u8.ToArray(), single[..5]);
            Assert.Equal("%PDF-"u8.ToArray(), list[..5]);
        }
    }
}

public sealed class ReportHttpTests(AppFactory factory) : IClassFixture<AppFactory>
{
    [Theory]
    [InlineData("/reports/handovers.csv")]
    [InlineData("/reports/handovers.pdf")]
    [InlineData("/reports/handovers/1.pdf")]
    [InlineData("/reports/follow-ups.csv")]
    public async Task Downloads_require_signing_in(string url)
    {
        var response = await factory.Client().GetAsync(url);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/login", response.Headers.Location!.PathAndQuery, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_employee_downloads_only_their_teams_handovers()
    {
        var employee = await factory.SignInAsync("employee@example.com");
        var supervisor = await factory.SignInAsync("supervisor@example.com");

        var mine = await employee.GetAsync("/reports/handovers.csv");
        var all = await supervisor.GetStringAsync("/reports/handovers.csv");

        Assert.Equal("text/csv", mine.Content.Headers.ContentType!.MediaType);
        Assert.True(mine.Headers.CacheControl!.NoStore);
        Assert.StartsWith("handovers-", mine.Content.Headers.ContentDisposition!.FileName, StringComparison.Ordinal);
        var text = await mine.Content.ReadAsStringAsync();
        Assert.Contains("Reception", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Warehouse", text, StringComparison.Ordinal);
        Assert.Contains("Warehouse", all, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_history_filters_apply_to_the_downloads()
    {
        var supervisor = await factory.SignInAsync("supervisor@example.com");

        var acknowledged = await supervisor.GetStringAsync("/reports/handovers.csv?status=acknowledged");
        var rows = acknowledged.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Skip(1).ToList();

        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.Contains(",Acknowledged,", r, StringComparison.Ordinal));
        var pdf = await supervisor.GetAsync("/reports/handovers.pdf?status=submitted&q=door");
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType!.MediaType);
        Assert.Equal("%PDF-"u8.ToArray(), (await pdf.Content.ReadAsByteArrayAsync())[..5]);
    }

    [Fact]
    public async Task A_handover_pdf_is_only_for_those_who_see_the_handover()
    {
        var supervisor = await factory.SignInAsync("supervisor@example.com");
        var employee = await factory.SignInAsync("employee@example.com");
        var warehouse = (await supervisor.GetStringAsync("/reports/handovers.csv?q=cold"))
            .Split("\r\n")[1].Split(',')[0];

        var allowed = await supervisor.GetAsync($"/reports/handovers/{warehouse}.pdf");
        var refused = await employee.GetAsync($"/reports/handovers/{warehouse}.pdf");

        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Equal($"handover-{warehouse}.pdf", allowed.Content.Headers.ContentDisposition!.FileName);
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
    }

    [Fact]
    public async Task The_follow_up_download_follows_the_pages_scope()
    {
        var employee = await factory.SignInAsync("employee@example.com");

        var all = await employee.GetStringAsync("/reports/follow-ups.csv?scope=all&status=all");
        var mine = await employee.GetStringAsync("/reports/follow-ups.csv");

        Assert.StartsWith("No.,Handover,Team,", all.TrimStart('\uFEFF'), StringComparison.Ordinal);
        Assert.True(all.Split("\r\n").Length >= mine.Split("\r\n").Length);
        Assert.DoesNotContain("Warehouse", all, StringComparison.Ordinal);
    }
}
