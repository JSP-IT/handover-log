using System.Text.RegularExpressions;
using HandoverLog.Domain;
using HandoverLog.Localization;

namespace HandoverLog.Tests;

public sealed partial class LocalizationTests
{
    [GeneratedRegex(@"\{(\d+)\}")]
    private static partial Regex Placeholder();

    [Fact]
    public void Finnish_and_English_have_the_same_keys_and_placeholders()
    {
        var en = Text.All("en");
        var fi = Text.All("fi");

        Assert.Equal(en.Keys.Order(), fi.Keys.Order());
        foreach (var (key, value) in en)
        {
            var expected = Placeholder().Matches(value).Select(m => m.Value).Distinct().Order();
            var actual = Placeholder().Matches(fi[key]).Select(m => m.Value).Distinct().Order();
            Assert.True(expected.SequenceEqual(actual), $"Placeholders differ for {key}");
            Assert.False(string.IsNullOrWhiteSpace(fi[key]), key);
        }
    }

    [Fact]
    public void Every_refusal_has_a_message()
    {
        var keys = SourceFiles().SelectMany(f => ErrorPattern().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value)).Distinct().ToList();
        Assert.NotEmpty(keys);
        var missing = keys.Where(k => !Text.All("en").ContainsKey("error." + k)).ToList();
        Assert.Empty(missing);
    }

    [Fact]
    public void Every_enumeration_value_shown_to_people_has_a_name()
    {
        var en = Text.All("en");
        Assert.All(Enum.GetNames<Priority>(), n => Assert.True(en.ContainsKey("priority." + n.ToLowerInvariant()), n));
        Assert.All(Enum.GetNames<HandoverStatus>(), n => Assert.True(en.ContainsKey("status." + n.ToLowerInvariant()), n));
        Assert.All(Enum.GetNames<FollowUpStatus>(), n => Assert.True(en.ContainsKey("followup_status." + n.ToLowerInvariant()), n));
        Assert.All(Enum.GetNames<UserRole>(), n => Assert.True(en.ContainsKey("user.roles." + n), n));
        Assert.All(AuditActions.All, a => Assert.True(en.ContainsKey("audit." + a), a));
        Assert.All(Enum.GetNames<EquipmentProblemKind>(), n => Assert.True(en.ContainsKey("equipment.kind." + n.ToLowerInvariant()), n));
        Assert.All(["sign_in", "no_access", "unsupported", "unavailable", "refused"],
            k => Assert.True(en.ContainsKey("equipment.error." + k), k));
    }

    [Fact]
    public void Every_razor_and_code_key_exists()
    {
        var keys = SourceFiles()
            .SelectMany(f => KeyPattern().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value))
            .Distinct();

        var missing = keys.Where(k => !Text.All("en").ContainsKey(k)).ToList();

        Assert.Empty(missing);
    }

    [Fact]
    public void Language_names_are_normalized()
    {
        Assert.Equal("fi", Text.Normalize("fi-FI"));
        Assert.Equal("en", Text.Normalize("sv"));
        Assert.Equal("en", Text.Normalize(null));
    }

    // Literal keys such as T["nav.history"] or Text.Get(language, "email.footer").
    [GeneratedRegex("""(?:T\[|T\(|Text\.(?:Get|Format)\([a-zA-Z.]+, )"((?:app|nav|error|handover|handovers|history|followup|followups|followup_status|status|priority|template|team|report|email|account|admin|login|setup|password|user|language|sso|isolated|suite|audit|integration|inbox|section|activity|amendment|ack|equipment)\.[a-zA-Z_.]+)"[,\]\)]""")]
    private static partial Regex KeyPattern();

    // Refusals: new HandoverException("key") and the keys given to the validation helpers.
    [GeneratedRegex("""(?:HandoverException\(|(?:Required|Optional)\([^;]*?, )"([a-z_]+)"\)""")]
    private static partial Regex ErrorPattern();

    private static IEnumerable<string> SourceFiles()
    {
        var source = Path.Combine(FindRoot(), "src", "HandoverLog");
        return Directory.EnumerateFiles(source, "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
                && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
    }

    internal static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "HandoverLog.slnx")))
        {
            directory = directory.Parent;
        }
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
