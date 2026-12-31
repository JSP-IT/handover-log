using HandoverLog.Domain;

namespace HandoverLog.Suite;

/// <summary>
/// The apps of Business Suite by their ids. In Finnish an app is called by its Finnish name and in English by its
/// English one, never a mix; the same names are in the suite and in all of its apps.
/// </summary>
public static class SuiteApps
{
    private static readonly Dictionary<string, (string English, string Finnish)> Names = new(StringComparer.Ordinal)
    {
        ["business-calendar"] = ("Business Calendar", "Vuosikello"),
        ["business-checklists"] = ("Business Checklists", "Tarkistuslistat"),
        ["cashflow-planner"] = ("Cashflow Planner", "Kassavirtasuunnittelu"),
        ["contract-reminder"] = ("Contract Reminder", "Sopimusmuistuttaja"),
        ["csv-excel-toolbox"] = ("CSV and Excel Toolbox", "CSV- ja Excel-työkalut"),
        ["customer-management"] = ("Customer Management", "Asiakkuudenhallinta"),
        ["document-expiry-tracker"] = ("Document Expiry Tracker", "Asiakirjaseuranta"),
        ["employee-onboarding"] = ("Employee Onboarding", "Perehdytys"),
        ["equipment-checkout"] = ("Equipment Checkout", "Lainausrekisteri"),
        ["expense-calculator"] = ("Expense Calculator", "Kululaskuri"),
        ["handover-log"] = ("Handover Log", "Vuoronvaihto"),
        ["invoicing"] = ("Invoicing", "Laskutus"),
        ["meeting-minutes"] = ("Meeting Minutes", "Kokousmuistio"),
        ["mileage-tracker"] = ("Mileage Tracker", "Ajopäiväkirja"),
        ["office-booking"] = ("Office Booking", "Tilavaraus"),
        ["price-list-builder"] = ("Price List Builder", "Hinnastotyökalu"),
        ["project-management"] = ("Project Management", "Projektinhallinta"),
        ["quotation-calculator"] = ("Quotation Calculator", "Tarjouslaskuri"),
        ["staff-manager"] = ("Staff Manager", "Henkilöstö"),
        ["stock-counter"] = ("Stock Counter", "Inventaariolaskuri"),
        ["timesheet"] = ("Timesheet", "Tuntikirjaus"),
    };

    /// <summary>The ids of the apps this version knows.</summary>
    public static IReadOnlyCollection<string> Ids => Names.Keys;

    /// <summary>The app's name in the language, or null for an app that is not in the list.</summary>
    public static string? Known(string app, string language)
    {
        ArgumentNullException.ThrowIfNull(app);
        return Names.TryGetValue(app, out var name) ? language == "fi" ? name.Finnish : name.English : null;
    }

    /// <summary>The app's name in the language, or its id for an app that is not in the list.</summary>
    public static string Name(string app, string language) => Known(app, language) ?? app;

    /// <summary>A name that was saved with a record: the name of an app in the language, any other name as it is.</summary>
    public static string Saved(string name, string language)
    {
        foreach (var known in Names.Values)
        {
            if (name == known.English || name == known.Finnish)
            {
                return language == "fi" ? known.Finnish : known.English;
            }
        }

        return name;
    }

    /// <summary>The detail of an audit entry; that of a follow-up sent as a task begins with the name of the app.</summary>
    public static string? SavedDetail(string action, string? detail, string language) =>
        action == AuditActions.FollowUpSentAsTask && detail is not null && detail.IndexOf(": ", StringComparison.Ordinal) is > 0 and var end
            ? Saved(detail[..end], language) + detail[end..]
            : detail;
}
