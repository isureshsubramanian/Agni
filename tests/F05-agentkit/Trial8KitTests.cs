using System.Text.RegularExpressions;
using Agni.Diagnostics;
using Agni.TestRunner;

namespace Agni.Tests.AgentKit;

internal static class Trial8KitTests
{
    private static async Task<string> SkillAsync(CancellationToken cancellationToken) =>
        (await File.ReadAllTextAsync(KitFiles.SkillPath, cancellationToken).ConfigureAwait(false)).ReplaceLineEndings("\n");

    private static string Section(string skill, string heading)
    {
        int start = skill.IndexOf(heading, StringComparison.Ordinal);
        Check.True(start >= 0, "the skill file has " + heading);
        int end = skill.IndexOf("\n#", start + heading.Length, StringComparison.Ordinal);
        return end < 0 ? skill[start..] : skill[start..end];
    }

    [Test]
    private static async Task Every_code_in_the_mistakes_table_exists_and_the_trial_codes_are_listed(CancellationToken cancellationToken)
    {
        string table = Section(await SkillAsync(cancellationToken).ConfigureAwait(false), "### The mistakes you will meet most");
        var code = new Regex(@"^\| `(AGNI[0-9]{4})`", RegexOptions.Multiline, TimeSpan.FromSeconds(1));
        var listed = code.Matches(table).Select(static m => m.Groups[1].Value).ToList();
        Check.True(listed.Count > 50, "the table lists the common codes");
        foreach (string listedCode in listed)
        {
            Check.True(DiagnosticCodes.Find(listedCode) is not null, listedCode + " is a real diagnostic code");
        }

        foreach (string met in (string[])["AGNI2100", "AGNI2022", "AGNI3004", "AGNI2903"])
        {
            Check.True(listed.Contains(met), met + " is in the mistakes table");
        }
    }

    [Test]
    private static async Task The_skill_file_names_no_feature_number(CancellationToken cancellationToken)
    {
        string skill = await SkillAsync(cancellationToken).ConfigureAwait(false);
        var feature = new Regex(@"\bF[0-9]{2}\b", RegexOptions.None, TimeSpan.FromSeconds(1));
        Check.True(!feature.IsMatch(skill), "no feature number such as " + feature.Match(skill).Value);
    }

    [Test]
    private static async Task The_design_for_provability_box_comes_before_loop_promises_and_points_to_the_full_list(CancellationToken cancellationToken)
    {
        string skill = await SkillAsync(cancellationToken).ConfigureAwait(false);
        int box = skill.IndexOf("### Design for provability", StringComparison.Ordinal);
        int promises = skill.IndexOf("## Promises: `requires` and `ensures`", StringComparison.Ordinal);
        int loops = skill.IndexOf("### Loop promises", StringComparison.Ordinal);
        Check.True(promises >= 0 && box > promises && box < loops, "the box sits in the Promises section");
        string text = Section(skill, "### Design for provability");
        Check.Contains("Fields of records inside a list or set", text);
        Check.Contains("Comparing two products", text);
        Check.Contains("A promise that calls a function with a `requires`", text);
        Check.Contains("What `agni verify` cannot prove yet", text);
        Check.Contains("## What `agni verify` cannot prove yet", skill);
    }

    [Test]
    private static async Task The_layout_rules_name_every_declaration_and_show_two_type_lines(CancellationToken cancellationToken)
    {
        string layout = Section(await SkillAsync(cancellationToken).ConfigureAwait(false), "### The standard layout");
        foreach (string word in (string[])["`type`", "`record`", "`choice`", "`fn`", "`lemma`", "`test`", "`foreign`", "`use`"])
        {
            Check.Contains(word, layout);
        }

        Check.Contains("type Copies = Int where value >= 0 and value <= 1000\n\ntype Day = Int where value >= 0 and value <= 100000", layout);
    }
}
