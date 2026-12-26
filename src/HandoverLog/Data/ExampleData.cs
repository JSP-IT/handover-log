using System.Globalization;
using HandoverLog.Domain;
using HandoverLog.Handovers;
using Microsoft.EntityFrameworkCore;

namespace HandoverLog.Data;

/// <summary>
/// A fictitious person of the example data. The key is used for the sample sign-in addresses (key@example.com). In the
/// suite the person has <paramref name="SuiteName"/>, a name of the example company that the suite's apps share.
/// </summary>
public sealed record ExamplePerson(string Key, string FinnishName, string EnglishName, UserRole Role, string SuiteName);

/// <summary>
/// The example content shared by the sample data (Seed:SampleData) and the demo data of JSP-IT Business Suite: three
/// teams of a small Finnish company with their work areas, two handover templates, and a week of shift handovers with
/// activities, follow-ups, acknowledgements and amendments, relative to now. The people come from the caller, who
/// decides their addresses and whether they can sign in.
/// </summary>
internal static class ExampleData
{
    public static readonly ExamplePerson Supervisor = new("supervisor", "Sanna Saarinen", "Sarah Shaw", UserRole.Supervisor, "Sanna Koivisto");
    public static readonly ExamplePerson Eeva = new("employee", "Eeva Esimerkki", "Emma Employee", UserRole.Employee, "Noora Salminen");
    public static readonly ExamplePerson Mikko = new("mikko", "Mikko Mäkelä", "Mike Miller", UserRole.Employee, "Anna Mäkinen");
    public static readonly ExamplePerson Olli = new("oliver", "Olli Oksanen", "Oliver Oak", UserRole.Employee, "Pekka Heinonen");
    public static readonly ExamplePerson Sofia = new("sofia", "Sofia Salo", "Sofia Stone", UserRole.Employee, "Sofia Salo");
    public static readonly ExamplePerson Leo = new("leo", "Leo Laine", "Leo Lake", UserRole.Employee, "Jari Salonen");
    public static readonly ExamplePerson Timo = new("timo", "Timo Tuominen", "Tom Turner", UserRole.Employee, "Timo Korhonen");

    public static readonly IReadOnlyList<ExamplePerson> People = [Supervisor, Eeva, Mikko, Olli, Sofia, Leo, Timo];

    /// <summary>
    /// The handover in which the example data of Equipment Checkout says that the tablet was reported as damaged. Only the
    /// demo data of the suite has it.
    /// </summary>
    private const string EveningFi = "Iltavuoron vaihto";
    private const string EveningEn = "Evening shift handover";

    /// <summary>The id of the demo handover about the tablet, or null when it is not there.</summary>
    public static async Task<int?> EveningHandoverIdAsync(HandoverDbContext db, CancellationToken ct) =>
        await db.Handovers.Where(h => h.IsDemo && (h.Title == EveningFi || h.Title == EveningEn))
            .OrderBy(h => h.Id).Select(h => (int?)h.Id).FirstOrDefaultAsync(ct);

    private sealed record Shift(string FinnishLabel, string EnglishLabel, int StartMinute, int Hours);

    private sealed record Content(string Title, string Summary, string[] Notes, (string Text, bool Done)[] Activities,
        (string Title, Priority Priority, int? DueDays)[] FollowUps, Priority Priority = Priority.Normal, int Shift = 0, int Area = -1);

    /// <summary>
    /// Adds the example content. <paramref name="person"/> creates (and adds) the user for a person. A
    /// <paramref name="caller"/> (the person who pressed the demo button) joins the teams, receives the latest
    /// reception handover and gets a follow-up. Every row is marked with <paramref name="isDemo"/>.
    /// </summary>
    public static async Task AddAsync(HandoverDbContext db, ZoneClock clock, string language, bool isDemo, Func<ExamplePerson, User> person,
        User? caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(person);
        var fi = Localization.Text.Normalize(language) == "fi";
        string T(string finnish, string english) => fi ? finnish : english;
        var now = clock.UtcNow;

        var users = People.ToDictionary(p => p.Key, person);
        var supervisor = users[Supervisor.Key];

        // Team and template names are unique: a name that the organisation already uses gets a suffix.
        var teamNames = (await db.Teams.Select(t => t.Name).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var templateNames = (await db.Templates.Select(t => t.Name).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        string Unique(HashSet<string> names, string name)
        {
            var candidate = name;
            for (var n = 1; !names.Add(candidate); n++)
            {
                candidate = n == 1 ? $"{name} ({T("esimerkki", "example")})" : $"{name} ({T("esimerkki", "example")} {n.ToString(CultureInfo.InvariantCulture)})";
            }
            return candidate;
        }

        Team NewTeam(string finnish, string english, string descriptionFi, string descriptionEn, ExamplePerson[] members, params (string Fi, string En)[] areas)
        {
            var team = new Team
            {
                Name = Unique(teamNames, T(finnish, english)),
                Description = T(descriptionFi, descriptionEn),
                CreatedUtc = now.AddDays(-30),
                IsDemo = isDemo,
                WorkAreas = [.. areas.Select(a => new WorkArea { Name = T(a.Fi, a.En), IsDemo = isDemo })],
                Members = [.. members.Select(m => new TeamMember { User = users[m.Key] })],
            };
            if (caller is not null)
            {
                team.Members.Add(new TeamMember { User = caller });
            }
            db.Teams.Add(team);
            return team;
        }
        var reception = NewTeam("Vastaanotto", "Reception", "Asiakaspalvelu ja aula, arkisin kahdessa vuorossa.",
            "Customer service and the lobby, two shifts on weekdays.", [Eeva, Mikko], ("Aula", "Lobby"), ("Puhelinpalvelu", "Phone service"));
        var warehouse = NewTeam("Varasto", "Warehouse", "Tavaran vastaanotto, kylmävarasto ja lähettämö kolmessa vuorossa.",
            "Goods-in, cold storage and dispatch in three shifts.", [Olli, Sofia, Leo],
            ("Tavaran vastaanotto", "Goods-in"), ("Kylmävarasto", "Cold storage"), ("Lähettämö", "Dispatch"));
        var facilities = NewTeam("Kiinteistöhuolto", "Facilities", "Kiinteistön laitteet, kulunvalvonta ja päivystys.",
            "Building equipment, access control and on-call duty.", [Timo]);

        var standard = new HandoverTemplate
        {
            Name = Unique(templateNames, T("Vuoronvaihto", "Shift handover")),
            Description = T("Yleinen pohja kaikille tiimeille.", "General template for every team."),
            CreatedUtc = now.AddDays(-30),
            IsDemo = isDemo,
            Sections =
            [
                new() { SortOrder = 0, Title = T("Tilanne vuoron lopussa", "Situation at the end of the shift"), Kind = SectionKind.Notes, Required = true,
                    Guidance = T("Mitä seuraavan vuoron pitää tietää ensimmäiseksi?", "What does the next shift need to know first?") },
                new() { SortOrder = 1, Title = T("Avoimet asiat", "Open matters"), Kind = SectionKind.Notes,
                    Guidance = T("Kesken jääneet asiat ja odottavat yhteydenotot.", "Unfinished matters and pending contacts.") },
                new() { SortOrder = 2, Title = T("Vuoron lopetus", "End of shift"), Kind = SectionKind.Checklist,
                    Items = T("Kassa täsmätty\nAvaimet palautettu\nViestit luettu", "Till balanced\nKeys returned\nMessages read") },
            ],
        };
        var warehouseTemplate = new HandoverTemplate
        {
            Name = Unique(templateNames, T("Varaston vuoronvaihto", "Warehouse shift handover")),
            Description = T("Kylmäketjun tarkistukset mukana.", "Includes the cold chain checks."),
            Team = warehouse,
            CreatedUtc = now.AddDays(-30),
            IsDemo = isDemo,
            Sections =
            [
                new() { SortOrder = 0, Title = T("Tilanne vuoron lopussa", "Situation at the end of the shift"), Kind = SectionKind.Notes, Required = true },
                new() { SortOrder = 1, Title = T("Kylmäketju", "Cold chain"), Kind = SectionKind.Checklist, Required = true,
                    Guidance = T("Merkitse tehdyt tarkistukset.", "Tick the checks that were done."),
                    Items = T("Lämpötilat kirjattu\nKylmähuoneen ovet suljettu\nHälytykset käyty läpi", "Temperatures logged\nCold room doors closed\nAlarms reviewed") },
                new() { SortOrder = 2, Title = T("Lähtevät toimitukset", "Outgoing deliveries"), Kind = SectionKind.Notes },
            ],
        };
        db.Templates.AddRange(standard, warehouseTemplate);
        await db.SaveChangesAsync(ct);

        Content[] receptionContent =
        [
            new(T("Päivävuoro: rauhallinen päivä", "Day shift: a quiet day"),
                T("Asiakkaita normaalisti. Kokoushuoneen varaukset tarkistettu huomiselle.", "Normal number of visitors. Meeting room bookings checked for tomorrow."),
                [T("Kaikki kunnossa, ei poikkeamia.", "All in order, nothing unusual."), T("Toimittaja soittaa huomenna tilauksesta.", "A supplier will call tomorrow about an order.")],
                [(T("Postit lajiteltu", "Mail sorted"), true), (T("Vierailijakortit palautettu", "Visitor badges returned"), true)],
                [(T("Soita takaisin tilitoimistolle", "Call the accounting firm back"), Priority.Normal, 1)], Area: 1),
            new(T("Iltavuoro: aulan ovi jumittaa", "Evening shift: lobby door sticking"),
                T("Aulan pääovi jäi kerran auki, kiinteistöhuolto tiedossa.", "The main lobby door stayed open once; facilities informed."),
                [T("Ovi jumittaa, käytä sivuovea iltaisin.", "The door sticks; use the side door in the evenings."), T("Ei muita avoimia asioita.", "No other open matters.")],
                [(T("Iltakierros tehty", "Evening round done"), true), (T("Hälytys kytketty", "Alarm armed"), true)],
                [(T("Varmista oven korjaus kiinteistöhuollolta", "Confirm the door repair with facilities"), Priority.High, 1)], Priority.High, Shift: 1, Area: 0),
            new(T("Päivävuoro: asiakastilaisuus", "Day shift: customer event"),
                T("Asiakastilaisuus klo 13, kahvitus tilattu. Kaksi vierailijaa odottaa kulkukorttia.", "Customer event at 13:00, coffee ordered. Two visitors are waiting for access cards."),
                [T("Tilaisuus sujui hyvin.", "The event went well."), T("Kulkukortit tilattu, saapuvat huomenna.", "Access cards ordered, arriving tomorrow.")],
                [(T("Tilaisuuden ilmoittautumiset tarkistettu", "Event registrations checked"), true), (T("Kulkukorttien luovutus", "Hand over access cards"), false)],
                [(T("Luovuta kulkukortit vierailijoille", "Give the access cards to the visitors"), Priority.Normal, 1)], Area: 0),
            new(T("Päivävuoro: uusi työntekijä aloitti", "Day shift: a new employee started"),
                T("Taloushallinnon uusi työntekijä aloitti. Kulkukortti ja avaimet luovutettu.", "A new employee started in accounting. Access card and keys handed over."),
                [T("Perehdytyskansio annettu.", "Induction folder given."), T("Puhelinluettelo päivittämättä.", "The phone list is not updated yet.")],
                [(T("Kulkukortti luovutettu", "Access card handed over"), true), (T("Avaimet kuitattu", "Keys signed for"), true)],
                [(T("Lisää uusi työntekijä puhelinluetteloon", "Add the new employee to the phone list"), Priority.Normal, 2)], Area: 1),
            new(T("Iltavuoro: kuriiripaketti taloushallinnolle", "Evening shift: courier package for accounting"),
                T("Kuriiri toi paketin taloushallinnolle. Paketti on lukitussa kaapissa.", "A courier brought a package for accounting. It is in the locked cabinet."),
                [T("Paketti kuitattu vastaanotetuksi.", "The package was signed for."), T("Ei muita avoimia asioita.", "No other open matters.")],
                [(T("Iltakierros tehty", "Evening round done"), true), (T("Hälytys kytketty", "Alarm armed"), true)],
                [(T("Toimita paketti taloushallintoon", "Take the package to accounting"), Priority.Normal, 1)], Shift: 1, Area: 0),
            new(T("Iltavuoro: pitkä puhelinjono", "Evening shift: long phone queue"),
                T("Paljon soittoja uusista aukioloajoista klo 16–18.", "Many calls about the new opening hours between 16:00 and 18:00."),
                [T("Puhelintervehdyksessä vanhat aukioloajat.", "The phone greeting still gives the old opening hours."), T("Ei muita avoimia asioita.", "No other open matters.")],
                [(T("Iltakierros tehty", "Evening round done"), true), (T("Hälytys kytketty", "Alarm armed"), true)],
                [(T("Päivitä aukioloajat puhelintervehdykseen", "Update the opening hours in the phone greeting"), Priority.Normal, 2)], Shift: 1, Area: 1),
        ];
        // Every warehouse shift leaves a follow-up for the next in turn, so that each of the three has one open at any hour.
        // Each shift has three kinds of content for the days to take turns, so the open follow-ups are different matters.
        Content[] warehouseContent =
        [
            new(T("Aamuvuoro: kaksi toimitusta saapui", "Morning shift: two deliveries arrived"),
                T("Kaksi kuormaa purettu, yksi lava vaurioitunut ja kuvattu.", "Two loads unloaded; one damaged pallet photographed."),
                [T("Vaurioitunut lava erillään laiturilla 2. Kaikki tarkistukset tehty.", "The damaged pallet is set aside at dock 2. All checks done."), T("Iltapäivän nouto klo 15.", "Afternoon pickup at 15:00.")],
                [(T("Saapuneet kirjattu järjestelmään", "Arrivals recorded in the system"), true), (T("Reklamaatio toimittajalle", "Claim to the supplier"), false)],
                [(T("Tee reklamaatio vaurioituneesta lavasta", "File a claim for the damaged pallet"), Priority.High, 1)], Priority.High, Shift: 0, Area: 0),
            new(T("Iltavuoro: lähetykset ajallaan", "Evening shift: dispatch on time"),
                T("Kaikki illan lähetykset lähtivät. Trukin akku latauksessa.", "All evening shipments left. The forklift battery is charging."),
                [T("Ei poikkeamia. Lämpötilat normaalit.", "Nothing unusual. Temperatures normal."), T("Huomisen keräilylistat tulostettu.", "Tomorrow's picking lists printed.")],
                [(T("Lähetykset kuitattu", "Shipments signed off"), true), (T("Laiturit siivottu", "Docks cleaned"), true)],
                [(T("Tarkista trukin akun lataus aamuvuorossa", "Check the forklift battery charge on the morning shift"), Priority.Normal, 1)], Shift: 1, Area: 2),
            new(T("Yövuoro: kylmähuoneen hälytys", "Night shift: cold room alarm"),
                T("Kylmähuoneen lämpötilahälytys klo 02.40, ovi ollut raollaan. Lämpötila palautui 20 minuutissa.", "Cold room temperature alarm at 02:40; the door had been ajar. The temperature recovered in 20 minutes."),
                [T("Tuotteet tarkistettu, ei hävikkiä. Hälytys kuitattu, oven tiiviste tarkistettava.", "Products checked, no losses. Alarm reviewed; the door seal needs checking."), T("Aamun ensimmäinen lähetys valmiina laiturilla 1.", "The first shipment of the morning is ready at dock 1.")],
                [(T("Lämpötilaloki päivitetty", "Temperature log updated"), true), (T("Oven tiiviste tarkistettu", "Door seal checked"), false)],
                [(T("Tilaa kylmähuoneen oven tiivisteen tarkistus", "Order a check of the cold room door seal"), Priority.Urgent, 0)], Priority.Urgent, Shift: 2, Area: 1),
            new(T("Aamuvuoro: inventaario vastaanotossa", "Morning shift: stock count at goods-in"),
                T("Hylly B inventoitu. Kolmen tuotteen saldo ei täsmää.", "Shelf B counted. The stock of three products does not match."),
                [T("Erot merkitty inventaariolistaan.", "The differences are marked on the count sheet."), T("Kaksi tilausta valmiina iltapäivän noutoon.", "Two orders are ready for the afternoon pickup.")],
                [(T("Hylly B laskettu", "Shelf B counted"), true), (T("Saldoerot selvitetty", "Stock differences resolved"), false)],
                [(T("Selvitä hyllyn B saldoerot", "Resolve the stock differences on shelf B"), Priority.Normal, 2)], Shift: 0, Area: 0),
            new(T("Aamuvuoro: toimitus myöhässä", "Morning shift: delivery running late"),
                T("Toimittajan auto tuli kaksi tuntia myöhässä. Purku siirtyi iltapäivään.", "The supplier's truck came two hours late. Unloading moved to the afternoon."),
                [T("Purku kesken laiturilla 1.", "Unloading is still in progress at dock 1."), T("Lähtevät toimitukset eivät viivästyneet.", "No outgoing deliveries were delayed.")],
                [(T("Saapuneet kirjattu järjestelmään", "Arrivals recorded in the system"), true), (T("Purku valmis", "Unloading finished"), false)],
                [(T("Pyydä toimittajalta uusi toimitusaikataulu", "Ask the supplier for a new delivery schedule"), Priority.Normal, 1)], Shift: 0, Area: 0),
            new(T("Iltavuoro: yksi lähetys odottaa", "Evening shift: one shipment on hold"),
                T("Asiakkaan osoite oli puutteellinen, joten yksi lähetys jäi lähettämöön.", "A customer's address was incomplete, so one shipment stayed at dispatch."),
                [T("Lähetys hyllyssä L3 merkittynä.", "The shipment is marked on shelf L3."), T("Muut lähetykset lähtivät ajallaan.", "The other shipments left on time.")],
                [(T("Lähetykset kuitattu", "Shipments signed off"), true), (T("Odottava lähetys merkitty", "Held shipment marked"), true)],
                [(T("Varmista toimitusosoite asiakkaalta", "Confirm the delivery address with the customer"), Priority.High, 1)], Priority.High, Shift: 1, Area: 2),
            new(T("Iltavuoro: pakkausmateriaali vähissä", "Evening shift: packing material running low"),
                T("Kaikki lähetykset lähtivät. Kiristekalvo ja osoitetarrat ovat loppumassa.", "All shipments left. Stretch film and address labels are running out."),
                [T("Kalvoa riittää noin kahdeksi päiväksi.", "The film will last about two days."), T("Huomisen lähetykset pakattu.", "Tomorrow's shipments are packed.")],
                [(T("Lähetykset kuitattu", "Shipments signed off"), true), (T("Laiturit siivottu", "Docks cleaned"), true)],
                [(T("Tilaa kiristekalvoa ja osoitetarroja", "Order stretch film and address labels"), Priority.Normal, 2)], Shift: 1, Area: 2),
            new(T("Yövuoro: pakastehyllyt järjestetty", "Night shift: freezer shelves reorganised"),
                T("Pakastehyllyt järjestetty päiväysten mukaan. Kaksi vanhentunutta erää erotettu.", "Freezer shelves sorted by date. Two expired batches set aside."),
                [T("Vanhentuneet erät merkitty ja erillään. Ei hälytyksiä.", "The expired batches are marked and kept apart. No alarms."), T("Ei lähteviä toimituksia yön aikana.", "No outgoing deliveries during the night.")],
                [(T("Lämpötilaloki päivitetty", "Temperature log updated"), true), (T("Vanhentuneet erät erotettu", "Expired batches set aside"), true)],
                [(T("Palauta vanhentuneet erät toimittajalle", "Return the expired batches to the supplier"), Priority.Normal, 1)], Shift: 2, Area: 1),
            new(T("Yövuoro: rauhallinen yö", "Night shift: a quiet night"),
                T("Ei hälytyksiä. Lämpötilat pysyivät tasaisina koko yön.", "No alarms. Temperatures stayed steady all night."),
                [T("Kylmävaraston lämpömittari näyttää heikkoa paristoa.", "The cold storage thermometer shows a low battery."), T("Aamun keräilyt valmiina.", "The morning picks are ready.")],
                [(T("Lämpötilaloki päivitetty", "Temperature log updated"), true), (T("Mittarin paristo vaihdettu", "Thermometer battery replaced"), false)],
                [(T("Vaihda kylmävaraston lämpömittarin paristo", "Replace the cold storage thermometer battery"), Priority.Normal, 1)], Shift: 2, Area: 1),
        ];
        // Two days ago in the evening Equipment Checkout got the damage report of the tablet, so that shift is about it.
        var tablet = new Content(T(EveningFi, EveningEn),
            T("Lähettämön tabletin DEMO-TB-02 näyttö halkesi yläkulmasta. Tabletti on pois käytöstä, kunnes se on korjattu.", "The screen of the dispatch tablet DEMO-TB-02 cracked in the top corner. The tablet is out of use until it is repaired."),
            [T("Juha Nieminen huomasi halkeaman ja ilmoitti vauriosta laitelainaamoon. Käytä toista tablettia.", "Juha Nieminen noticed the crack and reported the damage to the equipment desk. Use the other tablet."), T("Kaikki lähetykset lähtivät ajallaan.", "All shipments left on time.")],
            [(T("Lähetykset kuitattu", "Shipments signed off"), true), (T("Rikkoutunut tabletti erotettu", "Broken tablet set aside"), true)],
            [(T("Kysy, milloin tabletti DEMO-TB-02 palaa korjauksesta", "Ask when the tablet DEMO-TB-02 is back from repair"), Priority.High, 2)], Priority.High, Shift: 1, Area: 2);
        Content[] facilitiesContent =
        [
            new(T("Päivystys: ilmanvaihdon huolto", "On call: ventilation service"),
                T("Ilmanvaihtokoneen suodattimet vaihdettu. Aulan ovi säädetty.", "Ventilation unit filters replaced. Lobby door adjusted."),
                [T("Huoltoraportti kansiossa.", "The service report is in the folder."), T("Ei avoimia vikailmoituksia.", "No open fault reports.")],
                [(T("Suodattimet vaihdettu", "Filters replaced"), true), (T("Aulan oven säätö", "Lobby door adjustment"), true)],
                [(T("Tilaa uudet suodattimet varastoon", "Order new filters for stock"), Priority.Normal, 7)]),
            new(T("Päivystys: kulunvalvonnan päivitys", "On call: access control update"),
                T("Kulunvalvonnan ohjelmisto päivitetty. Kaksi korttia lukittu.", "Access control software updated. Two cards blocked."),
                [T("Päivitys onnistui, testattu pääovella.", "The update worked; tested at the main door."), T("Lukitut kortit ilmoitettu vastaanottoon.", "Blocked cards reported to reception.")],
                [(T("Päivitys testattu", "Update tested"), true)],
                []),
        ];

        var receptionShifts = new[] { new Shift("Päivä", "Day", 7 * 60, 8), new Shift("Ilta", "Evening", 15 * 60, 8) };
        var warehouseShifts = new[] { new Shift("Aamu", "Morning", 6 * 60, 8), new Shift("Ilta", "Evening", 14 * 60, 8), new Shift("Yö", "Night", 22 * 60, 8) };
        var facilitiesShifts = new[] { new Shift("Päivä", "Day", 7 * 60, 8) };

        var handovers = new List<(Handover Handover, User? Acknowledger)>();
        var counter = 0;
        // The authors take turns in their order so that the last one wrote the latest handover, whatever the time of day:
        // the others always have it to acknowledge. The follow-ups of a handover go to the next in turn after its author.
        void Plan(Team team, Shift[] shifts, Content[] content, HandoverTemplate template, ExamplePerson[] authors, int everyNthDay, bool receive)
        {
            // The shifts that have ended, oldest first.
            var ended = new List<(int Day, int Shift, DateTime Start, DateTime End)>();
            for (var day = -6; day <= 0; day++)
            {
                var date = clock.Today.AddDays(day);
                if (everyNthDay > 1 && Math.Abs(day) % everyNthDay != 0)
                {
                    continue;
                }
                for (var s = 0; s < shifts.Length; s++)
                {
                    var start = clock.ToUtc(date, shifts[s].StartMinute, GapHandling.ShiftForward)!.Value;
                    var end = start.AddHours(shifts[s].Hours);
                    if (end <= now)
                    {
                        ended.Add((day, s, start, end));
                    }
                }
            }

            var planned = new List<Handover>();
            for (var n = 0; n < ended.Count; n++)
            {
                var (day, s, start, end) = ended[n];
                var shift = shifts[s];
                // Each shift has its own kind of content; the days take turns between them.
                var candidates = content.Where(x => x.Shift == s).ToArray();
                var aboutTablet = isDemo && team == warehouse && day == -2 && s == 1;
                var c = aboutTablet ? tablet : candidates[Math.Abs(day) / everyNthDay % candidates.Length];
                // The damage report is from 21.40, so this handover was written a little earlier than the others.
                var submitted = end.AddMinutes(aboutTablet ? -25 : -5);
                var turn = authors.Length - 1 - ((ended.Count - 1 - n) % authors.Length);
                var author = users[authors[turn].Key];
                var assignee = users[authors[(turn + 1) % authors.Length].Key];
                counter++;
                var handover = new Handover
                {
                    Team = team,
                    WorkArea = c.Area < 0 || team.WorkAreas.Count == 0 ? null : team.WorkAreas[c.Area % team.WorkAreas.Count],
                    Template = template,
                    Title = c.Title,
                    ShiftLabel = T(shift.FinnishLabel, shift.EnglishLabel),
                    ShiftStartUtc = start,
                    ShiftEndUtc = end,
                    Priority = c.Priority,
                    Status = HandoverStatus.Submitted,
                    Summary = c.Summary,
                    Author = author,
                    CreatedUtc = submitted.AddMinutes(-15),
                    UpdatedUtc = submitted,
                    SubmittedUtc = submitted,
                    IsDemo = isDemo,
                };
                var notes = 0;
                foreach (var section in template.Sections.OrderBy(s => s.SortOrder))
                {
                    handover.Sections.Add(new HandoverSection
                    {
                        SortOrder = section.SortOrder,
                        Title = section.Title,
                        Kind = section.Kind,
                        Guidance = section.Guidance,
                        Required = section.Required,
                        Text = section.Kind == SectionKind.Notes && notes < c.Notes.Length ? c.Notes[notes++] : null,
                        Checklist = section.Kind == SectionKind.Checklist
                            ? Checklist.Write(section.ItemList.Select((item, i) => new Checklist.Item(item, (counter + i) % 4 != 0)))
                            : null,
                    });
                }
                handover.Activities.AddRange(c.Activities.Select((a, i) => new HandoverActivity { SortOrder = i, Text = a.Text, IsDone = a.Done }));
                var followUps = c.FollowUps.Select((f, i) => new FollowUp
                {
                    SortOrder = i,
                    Title = f.Title,
                    Priority = f.Priority,
                    DueDate = f.DueDays is { } days ? DateOnly.FromDateTime(clock.ToLocal(end)).AddDays(days) : null,
                    Assignee = assignee,
                    CreatedUtc = handover.CreatedUtc,
                    UpdatedUtc = handover.CreatedUtc,
                });
                handover.FollowUps.AddRange(followUps);
                planned.Add(handover);
                db.Handovers.Add(handover);
            }

            // Every handover but the latest was acknowledged by the next shift; the latest waits.
            for (var i = 0; i < planned.Count; i++)
            {
                var handover = planned[i];
                var next = i + 1 < planned.Count ? planned[i + 1].Author : null;
                var acknowledger = next is not null && next != handover.Author ? next : supervisor;
                handovers.Add((handover, i + 1 < planned.Count ? acknowledger : null));
                // Older follow-ups were completed by the person they were assigned to.
                if (handover.ShiftEndUtc < now.AddDays(-2))
                {
                    foreach (var followUp in handover.FollowUps)
                    {
                        followUp.Status = FollowUpStatus.Done;
                        followUp.CompletedBy = followUp.Assignee;
                        followUp.CompletedUtc = handover.ShiftEndUtc.AddHours(10);
                        followUp.UpdatedUtc = followUp.CompletedUtc.Value;
                        followUp.CompletionNote = T("Hoidettu.", "Done.");
                    }
                }
            }
            if (receive && caller is not null && planned.Count > 0)
            {
                var latest = planned[^1];
                latest.Recipient = caller;
                if (latest.FollowUps.FirstOrDefault() is { } followUp)
                {
                    followUp.Assignee = caller;
                }
            }
        }

        Plan(reception, receptionShifts, receptionContent, standard, [Eeva, Mikko], 1, receive: true);
        Plan(warehouse, warehouseShifts, warehouseContent, warehouseTemplate, [Olli, Sofia, Leo], 1, receive: false);
        Plan(facilities, facilitiesShifts, facilitiesContent, standard, [Timo], 2, receive: false);

        // Nobody has the same matter open twice: when a later handover gives a person a follow-up that they already have
        // open, they did the earlier one before that shift began.
        var open = new Dictionary<(User Assignee, string Title), FollowUp>();
        foreach (var handover in handovers.Select(h => h.Handover).OrderBy(h => h.ShiftEndUtc))
        {
            foreach (var followUp in handover.FollowUps.Where(f => f.Status == FollowUpStatus.Open && f.Assignee is not null))
            {
                var key = (followUp.Assignee!, followUp.Title);
                if (open.TryGetValue(key, out var earlier))
                {
                    earlier.Status = FollowUpStatus.Done;
                    earlier.CompletedBy = earlier.Assignee;
                    earlier.CompletedUtc = handover.ShiftStartUtc;
                    earlier.UpdatedUtc = handover.ShiftStartUtc;
                    earlier.CompletionNote = T("Hoidettu.", "Done.");
                }
                open[key] = followUp;
            }
        }

        // A draft of the shift in progress.
        var current = warehouseShifts.Select(s => clock.ToUtc(clock.Today, s.StartMinute, GapHandling.ShiftForward)!.Value)
            .Where(start => start <= now && start.AddHours(8) > now).Cast<DateTime?>().FirstOrDefault()
            ?? clock.ToUtc(clock.Today.AddDays(-1), 22 * 60, GapHandling.ShiftForward)!.Value;
        var draft = new Handover
        {
            Team = warehouse,
            WorkArea = warehouse.WorkAreas[0],
            Template = warehouseTemplate,
            Title = T("Vuoro kesken: tavaran vastaanotto", "Shift in progress: goods-in"),
            ShiftLabel = T("Kesken", "In progress"),
            ShiftStartUtc = current,
            ShiftEndUtc = current.AddHours(8),
            Status = HandoverStatus.Draft,
            Summary = T("Kirjataan vuoron aikana.", "Written during the shift."),
            Author = users[Sofia.Key],
            CreatedUtc = now.AddMinutes(-30),
            UpdatedUtc = now.AddMinutes(-30),
            IsDemo = isDemo,
            Sections = [.. warehouseTemplate.Sections.Select(s => new HandoverSection
            {
                SortOrder = s.SortOrder, Title = s.Title, Kind = s.Kind, Guidance = s.Guidance, Required = s.Required,
                Checklist = s.Kind == SectionKind.Checklist ? Checklist.FromItems(s.Items) : null,
            })],
        };
        db.Handovers.Add(draft);

        foreach (var (handover, _) in handovers)
        {
            handover.SearchText = HandoverService.SearchText(handover);
        }
        draft.SearchText = HandoverService.SearchText(draft);
        await db.SaveChangesAsync(ct);

        // Acknowledgements after the content is saved: the database refuses new content of an acknowledged handover.
        foreach (var (handover, acknowledger) in handovers)
        {
            Audit.Add(db, Actor.For(handover.Author!), handover.CreatedUtc, AuditActions.HandoverCreated, handover.Id, isDemo: isDemo);
            Audit.Add(db, Actor.For(handover.Author!), handover.SubmittedUtc!.Value, AuditActions.HandoverSubmitted, handover.Id, isDemo: isDemo);
            if (acknowledger is null)
            {
                continue;
            }
            handover.Status = HandoverStatus.Acknowledged;
            handover.AcknowledgedBy = acknowledger;
            handover.AcknowledgedUtc = handover.ShiftEndUtc.AddMinutes(10);
            handover.AcknowledgementNote = handover.Priority >= Priority.High ? T("Luettu, otan hoitaakseni.", "Read, I will take care of it.") : null;
            handover.Version++;
            Audit.Add(db, Actor.For(acknowledger), handover.AcknowledgedUtc.Value, AuditActions.HandoverAcknowledged, handover.Id, isDemo: isDemo);
        }
        await db.SaveChangesAsync(ct);

        // One documented amendment that was acknowledged, and one that waits.
        var acknowledged = handovers.Where(h => h.Acknowledger is not null).Select(h => h.Handover).ToList();
        var waiting = acknowledged.Count > 3 ? acknowledged[acknowledged.Count - 4] : null;
        // The pallet count is corrected in the latest acknowledged handover about the damaged pallet.
        var pallet = acknowledged.LastOrDefault(h => h != waiting && h.Title == warehouseContent[0].Title);
        var amendments = new[]
        {
            (Handover: pallet, Reason: T("Lavan määrä korjattu", "Pallet count corrected"),
                Text: T("Vaurioituneita lavoja oli kaksi, ei yksi. Molemmat kuvattu.", "There were two damaged pallets, not one. Both photographed."), Acknowledge: true),
            (Handover: waiting, Reason: T("Puuttuva tieto", "Missing information"),
                Text: T("Huoltoyhtiön yhteyshenkilö on vaihtunut, uusi numero ilmoitustaululla.", "The service company's contact person has changed; the new number is on the notice board."), Acknowledge: false),
        };
        foreach (var a in amendments)
        {
            if (a.Handover is not { } handover)
            {
                continue;
            }
            var amendment = new Amendment
            {
                Handover = handover,
                Author = handover.Author,
                CreatedUtc = handover.AcknowledgedUtc!.Value.AddHours(2),
                Reason = a.Reason,
                Text = a.Text,
            };
            if (a.Acknowledge)
            {
                amendment.AcknowledgedBy = handover.AcknowledgedBy;
                amendment.AcknowledgedUtc = amendment.CreatedUtc.AddHours(1);
            }
            db.Amendments.Add(amendment);
            handover.Amendments.Add(amendment);
            Audit.Add(db, Actor.For(handover.Author!), amendment.CreatedUtc, AuditActions.HandoverAmended, handover.Id, detail: a.Reason, isDemo: isDemo);
            handover.SearchText = HandoverService.SearchText(handover);
        }
        await db.SaveChangesAsync(ct);
    }
}
