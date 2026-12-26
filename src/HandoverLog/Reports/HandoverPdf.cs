using HandoverLog.Domain;
using HandoverLog.Handovers;
using HandoverLog.Localization;
using HandoverLog.Suite;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using Text = HandoverLog.Localization.Text;

namespace HandoverLog.Reports;

/// <summary>
/// The PDF reports: one handover with its sections, activities, follow-ups, amendments and trail, and a list of
/// handovers from the history. Times are in each team's time zone, and the output is always light, for printing.
/// </summary>
public static class HandoverPdf
{
    private static readonly Color Ink = new(0x1f, 0x29, 0x37);
    private static readonly Color Muted = new(0x4b, 0x55, 0x63);
    private static readonly Color Rule = new(0xd1, 0xd5, 0xdb);
    private static readonly Color Stripe = new(0xf3, 0xf4, 0xf6);
    private static readonly Color Accent = new(0x0f, 0x76, 0x6e);

    /// <summary>One handover, as the person who asked for it may see it.</summary>
    public static byte[] Handover(HandoverView view, string organization, string language, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(view);
        var h = view.Handover;
        var clock = view.Clock;
        string T(string key) => Text.Get(language, key);
        string When(DateTime? utc) => utc is { } value ? Formats.DateTime(clock.ToLocal(value), language) : "";

        var doc = NewDocument($"{T("report.handover")} {h.Id}: {h.Title}");
        var section = NewSection(doc, Orientation.Portrait);
        AddFooter(section, organization, T);
        AddHeading(section, organization, T("report.handover").ToUpper(Text.Culture(language)), $"#{h.Id}",
            Text.Format(language, "report.printed", Formats.DateTime(clock.ToLocal(nowUtc), language)));

        section.AddParagraph(h.Title, "Title");
        var badges = section.AddParagraph();
        badges.Style = "Small";
        badges.AddText($"{Label(T, "status.", h.Status)}  ·  {T("handover.priority")}: {Label(T, "priority.", h.Priority)}");
        badges.Format.SpaceAfter = Unit.FromMillimeter(4);

        var facts = new List<(string, string?)>
        {
            (T("handover.team"), h.Team.Name),
            (T("handover.work_area"), h.WorkArea?.Name),
            (T("handover.shift"), JoinNonEmpty(" · ", h.ShiftLabel, Formats.Period(clock.ToLocal(h.ShiftStartUtc), clock.ToLocal(h.ShiftEndUtc), language))),
            (T("handover.author"), h.Author?.Name ?? h.SourceName),
            (T("handover.recipient"), h.Recipient?.Name ?? T("handover.whole_team")),
            (T("handover.submitted"), When(h.SubmittedUtc)),
            (T("handover.acknowledged"), h.AcknowledgedUtc is null ? T("report.not_acknowledged") : $"{When(h.AcknowledgedUtc)} · {h.AcknowledgedBy?.Name}"),
            (T("report.ack_note"), h.AcknowledgementNote),
        };
        AddFacts(section, facts);
        var zone = section.AddParagraph(Text.Format(language, "handover.times_in", clock.Zone.Id, Formats.Offset(clock.Zone, h.ShiftStartUtc)), "Small");
        zone.Format.SpaceBefore = Unit.FromMillimeter(1);

        if (!string.IsNullOrWhiteSpace(h.Summary))
        {
            AddHeading2(section, T("handover.summary"));
            AddText(section, h.Summary);
        }

        foreach (var s in h.Sections.OrderBy(s => s.SortOrder))
        {
            AddHeading2(section, s.Title);
            if (s.Kind == SectionKind.Checklist)
            {
                foreach (var item in Checklist.Parse(s.Checklist))
                {
                    section.AddParagraph((item.Checked ? "[x]  " : "[  ]  ") + item.Label);
                }
            }
            else
            {
                AddText(section, s.Text);
            }
        }

        AddHeading2(section, T("activity.title"));
        if (h.Activities.Count == 0)
        {
            section.AddParagraph(T("activity.none"), "Small");
        }
        else
        {
            var table = NewTable(section, [(28, T("history.status")), (142, T("activity.text"))]);
            foreach (var a in h.Activities.OrderBy(a => a.SortOrder))
            {
                AddRow(table, a.IsDone ? T("activity.completed") : T("activity.outstanding"), JoinNonEmpty("\n", a.Text, a.Note));
            }
        }

        AddHeading2(section, T("followup.title"));
        if (h.FollowUps.Count == 0)
        {
            section.AddParagraph(T("followup.none"), "Small");
        }
        else
        {
            var table = NewTable(section, [(68, T("followup.what")), (34, T("followup.assignee")), (22, T("followup.due")), (20, T("handover.priority")), (26, T("history.status"))]);
            foreach (var f in h.FollowUps.OrderBy(f => f.SortOrder))
            {
                var status = Label(T, "followup_status.", f.Status);
                if (f.CompletedUtc is not null)
                {
                    status = JoinNonEmpty("\n", status, When(f.CompletedUtc), f.CompletedBy?.Name, f.CompletionNote);
                }
                AddRow(table, JoinNonEmpty("\n", f.Title, f.Detail), f.Assignee?.Name ?? T("followup.unassigned"),
                    f.DueDate is { } due ? Formats.Date(due, language) : "", Label(T, "priority.", f.Priority), status);
            }
        }

        if (h.Amendments.Count > 0)
        {
            AddHeading2(section, T("amendment.title"));
            foreach (var a in h.Amendments.OrderBy(a => a.CreatedUtc))
            {
                var by = section.AddParagraph(Text.Format(language, "report.amended_by", a.Author?.Name ?? "", When(a.CreatedUtc)), "Small");
                by.Format.SpaceBefore = Unit.FromMillimeter(2);
                var reason = section.AddParagraph();
                reason.AddFormattedText(T("amendment.reason") + ": ", TextFormat.Bold);
                reason.AddText(a.Reason);
                AddText(section, a.Text);
                section.AddParagraph(a.AcknowledgedUtc is null
                    ? T("amendment.waiting")
                    : Text.Format(language, "amendment.acknowledged_by", a.AcknowledgedBy?.Name ?? "", When(a.AcknowledgedUtc)), "Small");
            }
        }

        AddHeading2(section, T("handover.trail"));
        var trail = NewTable(section, [(40, T("report.when")), (60, T("report.action")), (70, T("report.who"))]);
        foreach (var entry in view.Trail)
        {
            AddRow(trail, When(entry.Utc), T("audit." + entry.Action), SuiteApps.Saved(entry.ActorName, language));
        }

        AddDisclaimer(section, T);
        return Render(doc);
    }

    /// <summary>A list of handovers from the history, the latest first.</summary>
    public static byte[] History(IReadOnlyList<Handover> handovers, Func<Team, ZoneClock> clockFor, ZoneClock clock, string organization,
        string filters, int? truncatedAt, string language)
    {
        ArgumentNullException.ThrowIfNull(handovers);
        ArgumentNullException.ThrowIfNull(clockFor);
        ArgumentNullException.ThrowIfNull(clock);
        string T(string key) => Text.Get(language, key);

        var doc = NewDocument(T("report.history"));
        var section = NewSection(doc, Orientation.Landscape);
        AddFooter(section, organization, T);
        AddHeading(section, organization, T("report.history").ToUpper(Text.Culture(language)), Text.Format(language, "history.results", handovers.Count),
            Text.Format(language, "report.printed", Formats.DateTime(clock.LocalNow, language)));
        section.AddParagraph(Text.Format(language, "report.filters", filters), "Small").Format.SpaceAfter = Unit.FromMillimeter(1);
        if (truncatedAt is { } max)
        {
            section.AddParagraph(Text.Format(language, "report.truncated", max), "Small").Format.SpaceAfter = Unit.FromMillimeter(1);
        }
        section.AddParagraph().Format.SpaceAfter = Unit.FromMillimeter(2);

        if (handovers.Count == 0)
        {
            section.AddParagraph(T("history.none"));
        }
        else
        {
            var table = NewTable(section,
            [
                (12, T("report.id")), (44, T("handover.shift")), (38, T("handover.team")), (64, T("handover.title")), (18, T("handover.priority")),
                (31, T("history.status")), (30, T("handover.author")), (20, T("handover.open_followups")),
            ]);
            foreach (var h in handovers)
            {
                var teamClock = clockFor(h.Team);
                var period = Formats.Period(teamClock.ToLocal(h.ShiftStartUtc), teamClock.ToLocal(h.ShiftEndUtc), language);
                var status = Label(T, "status.", h.Status);
                if (h.AcknowledgedBy is { } by)
                {
                    status += "\n" + by.Name;
                }
                AddRow(table, h.Id.ToString(Text.Culture(language)), JoinNonEmpty("\n", period, h.ShiftLabel), JoinNonEmpty("\n", h.Team.Name, h.WorkArea?.Name),
                    JoinNonEmpty("\n", h.Title, h.Amendments.Count > 0 ? Text.Format(language, "handover.amendments_count", h.Amendments.Count) : null),
                    Label(T, "priority.", h.Priority), status, h.Author?.Name ?? h.SourceName ?? "",
                    h.FollowUps.Count(f => f.Status == FollowUpStatus.Open).ToString(Text.Culture(language)));
            }
        }

        AddDisclaimer(section, T);
        return Render(doc);
    }

    private static Document NewDocument(string title)
    {
        LatoFontResolver.EnsureRegistered();
        var doc = new Document();
        doc.Info.Title = title;
        var normal = doc.Styles[StyleNames.Normal]!;
        normal.Font.Name = LatoFontResolver.FamilyName;
        normal.Font.Size = 9.5;
        normal.Font.Color = Ink;
        normal.ParagraphFormat.LineSpacingRule = LineSpacingRule.Multiple;
        normal.ParagraphFormat.LineSpacing = 1.15;

        var title1 = doc.Styles.AddStyle("Title", StyleNames.Normal);
        title1.Font.Size = 15;
        title1.Font.Bold = true;
        title1.ParagraphFormat.SpaceBefore = Unit.FromMillimeter(6);
        title1.ParagraphFormat.SpaceAfter = Unit.FromMillimeter(1);

        var heading = doc.Styles.AddStyle("Heading", StyleNames.Normal);
        heading.Font.Size = 11;
        heading.Font.Bold = true;
        heading.Font.Color = Accent;
        heading.ParagraphFormat.SpaceBefore = Unit.FromMillimeter(5);
        heading.ParagraphFormat.SpaceAfter = Unit.FromMillimeter(1.5);
        heading.ParagraphFormat.KeepWithNext = true;

        var small = doc.Styles.AddStyle("Small", StyleNames.Normal);
        small.Font.Size = 8;
        small.Font.Color = Muted;
        return doc;
    }

    private static Section NewSection(Document doc, Orientation orientation)
    {
        var section = doc.AddSection();
        var setup = section.PageSetup;
        setup.PageFormat = PageFormat.A4;
        setup.Orientation = orientation;
        setup.TopMargin = Unit.FromMillimeter(16);
        setup.BottomMargin = Unit.FromMillimeter(20);
        setup.LeftMargin = Unit.FromMillimeter(20);
        setup.RightMargin = Unit.FromMillimeter(20);
        setup.FooterDistance = Unit.FromMillimeter(9);
        return section;
    }

    private static void AddHeading(Section section, string organization, string kind, string reference, string printed)
    {
        var table = section.AddTable();
        var width = section.PageSetup.Orientation == Orientation.Landscape ? 257 : 170;
        table.AddColumn(Unit.FromMillimeter(width - 80));
        table.AddColumn(Unit.FromMillimeter(80));
        var row = table.AddRow();
        var name = row.Cells[0].AddParagraph(organization);
        name.Format.Font.Size = 13;
        name.Format.Font.Bold = true;
        name.Format.Font.Color = Accent;

        var right = row.Cells[1];
        var heading = right.AddParagraph(kind);
        heading.Format.Font.Size = 13;
        heading.Format.Font.Bold = true;
        heading.Format.Font.Color = Accent;
        heading.Format.Alignment = ParagraphAlignment.Right;
        foreach (var line in new[] { reference, printed })
        {
            var p = right.AddParagraph(line);
            p.Style = "Small";
            p.Format.Alignment = ParagraphAlignment.Right;
        }
        table.SetEdge(0, 0, 2, 1, Edge.Bottom, BorderStyle.Single, 0.75, Rule);
        row.BottomPadding = Unit.FromMillimeter(2);
    }

    private static void AddHeading2(Section section, string text) => section.AddParagraph(text, "Heading");

    /// <summary>Paragraphs of free text, keeping the writer's line breaks.</summary>
    private static void AddText(Section section, string? text)
    {
        foreach (var line in (text ?? "").Replace("\r", "", StringComparison.Ordinal).Split('\n'))
        {
            section.AddParagraph(line);
        }
    }

    private static void AddFacts(Section section, IEnumerable<(string Label, string? Value)> facts)
    {
        var table = section.AddTable();
        table.AddColumn(Unit.FromMillimeter(40));
        table.AddColumn(Unit.FromMillimeter(130));
        table.TopPadding = Unit.FromMillimeter(0.8);
        table.BottomPadding = Unit.FromMillimeter(0.8);
        foreach (var (label, value) in facts.Where(f => !string.IsNullOrWhiteSpace(f.Value)))
        {
            var row = table.AddRow();
            var l = row.Cells[0].AddParagraph(label);
            l.Style = "Small";
            row.Cells[1].AddParagraph(value!);
        }
    }

    private static Table NewTable(Section section, (double Mm, string Header)[] columns)
    {
        var table = section.AddTable();
        table.LeftPadding = Unit.FromMillimeter(1.5);
        table.RightPadding = Unit.FromMillimeter(1.5);
        table.TopPadding = Unit.FromMillimeter(1.2);
        table.BottomPadding = Unit.FromMillimeter(1.2);
        foreach (var (mm, _) in columns)
        {
            table.AddColumn(Unit.FromMillimeter(mm));
        }
        var header = table.AddRow();
        header.HeadingFormat = true;
        header.Shading.Color = Accent;
        header.Format.Font.Bold = true;
        header.Format.Font.Color = Colors.White;
        header.Format.Font.Size = 8;
        for (var i = 0; i < columns.Length; i++)
        {
            header.Cells[i].AddParagraph(columns[i].Header);
        }
        return table;
    }

    private static void AddRow(Table table, params string?[] values)
    {
        var row = table.AddRow();
        if (table.Rows.Count % 2 == 1)
        {
            row.Shading.Color = Stripe;
        }
        for (var i = 0; i < values.Length; i++)
        {
            var lines = (values[i] ?? "").Replace("\r", "", StringComparison.Ordinal).Split('\n');
            row.Cells[i].AddParagraph(lines[0]);
            foreach (var line in lines.Skip(1))
            {
                row.Cells[i].AddParagraph(line).Style = "Small";
            }
        }
        table.SetEdge(0, table.Rows.Count - 1, table.Columns.Count, 1, Edge.Bottom, BorderStyle.Single, 0.5, Rule);
    }

    private static void AddDisclaimer(Section section, Func<string, string> t)
    {
        var p = section.AddParagraph(t("app.not_certified"), "Small");
        p.Format.SpaceBefore = Unit.FromMillimeter(8);
    }

    private static void AddFooter(Section section, string organization, Func<string, string> t)
    {
        var p = section.Footers.Primary.AddParagraph();
        p.Style = "Small";
        p.Format.Alignment = ParagraphAlignment.Center;
        p.Format.Borders.Top.Width = 0.5;
        p.Format.Borders.Top.Color = Rule;
        p.Format.Borders.DistanceFromTop = Unit.FromMillimeter(2);
        p.AddText($"{organization}   ·   {t("report.page")} ");
        p.AddPageField();
        p.AddText(" / ");
        p.AddNumPagesField();
    }

    private static string Label<TEnum>(Func<string, string> t, string prefix, TEnum value) where TEnum : struct, Enum =>
        t(prefix + value.ToString().ToLowerInvariant());

    private static string JoinNonEmpty(string separator, params string?[] parts) =>
        string.Join(separator, parts.Where(p => !string.IsNullOrWhiteSpace(p)));

    private static byte[] Render(Document doc)
    {
        var renderer = new PdfDocumentRenderer { Document = doc };
        renderer.RenderDocument();
        using var output = new MemoryStream();
        renderer.PdfDocument.Save(output, false);
        return output.ToArray();
    }
}
