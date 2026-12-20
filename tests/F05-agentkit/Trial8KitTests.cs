using System.Text.RegularExpressions;
using Agni.Diagnostics;
using Agni.TestRunner;

namespace Agni.Tests.AgentKit;

internal static class Trial8KitTests
{
    private static Task<string> SkillAsync(CancellationToken cancellationToken) =>
        KitFiles.ReadTextAsync(KitFiles.SkillPath, cancellationToken);

    private static string Section(string skill, string heading)
    {
        int start = skill.IndexOf(heading, StringComparison.Ordinal);
        Check.True(start >= 0, "the kit file has " + heading);
        int end = skill.IndexOf("\n#", start + heading.Length, StringComparison.Ordinal);
        return end < 0 ? skill[start..] : skill[start..end];
    }

    [Test(Smoke = true)]
    private static Task Kit_documents_diagnostics_provability_and_layout(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("mistake codes", Every_code_in_the_mistakes_table_exists_and_the_trial_codes_are_listed),
                ("feature-neutral wording", The_kit_files_name_no_feature_number),
                ("provability guidance", The_design_for_provability_box_is_in_the_skill_file_and_points_to_the_full_list_in_proofs),
                ("layout rules", The_layout_rules_name_every_declaration_and_show_two_type_lines),
                ("C# construction, pub type and dotnet build of libraries", The_kit_shows_csharp_construction_pub_type_and_library_builds),
            ],
            cancellationToken);

    private static async Task Every_code_in_the_mistakes_table_exists_and_the_trial_codes_are_listed(CancellationToken cancellationToken)
    {
        string errors = await KitFiles.ReadTextAsync(KitFiles.ErrorsPath, cancellationToken).ConfigureAwait(false);
        string table = Section(errors, "## The mistakes you will meet most");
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

    private static async Task The_kit_files_name_no_feature_number(CancellationToken cancellationToken)
    {
        var feature = new Regex(@"\bF[0-9]{2}\b", RegexOptions.None, TimeSpan.FromSeconds(1));
        foreach (string path in KitFiles.TextPaths)
        {
            string text = await KitFiles.ReadTextAsync(path, cancellationToken).ConfigureAwait(false);
            Check.True(!feature.IsMatch(text), Path.GetFileName(path) + " names no feature number such as " + feature.Match(text).Value);
        }
    }

    private static async Task The_design_for_provability_box_is_in_the_skill_file_and_points_to_the_full_list_in_proofs(CancellationToken cancellationToken)
    {
        string skill = await SkillAsync(cancellationToken).ConfigureAwait(false);
        string proofs = await KitFiles.ReadTextAsync(KitFiles.ProofsPath, cancellationToken).ConfigureAwait(false);
        string text = Section(skill, "## Design for provability");
        Check.Contains("Fields of records inside a list or set", text);
        Check.Contains("Comparing two products", text);
        Check.Contains("A promise that calls a function with a `requires`", text);
        Check.Contains("What `agni verify` cannot prove yet", text);
        Check.Contains("PROOFS.md#what-agni-verify-cannot-prove-yet", text);
        Check.Contains("## What `agni verify` cannot prove yet", proofs);
        int promises = proofs.IndexOf("## Promises: `requires` and `ensures`", StringComparison.Ordinal);
        int loops = proofs.IndexOf("### Loop promises", StringComparison.Ordinal);
        Check.True(promises >= 0 && loops > promises, "loop promises follow the Promises section in PROOFS.md");
    }

    private static async Task The_layout_rules_name_every_declaration_and_show_two_type_lines(CancellationToken cancellationToken)
    {
        string layout = Section(await SkillAsync(cancellationToken).ConfigureAwait(false), "### The standard layout");
        foreach (string word in (string[])["`type`", "`record`", "`choice`", "`fn`", "`lemma`", "`test`", "`foreign`", "`use`"])
        {
            Check.Contains(word, layout);
        }

        Check.Contains("type Copies = Int where value >= 0 and value <= 1000\n\ntype Day = Int where value >= 0 and value <= 100000", layout);
    }

    private static async Task The_kit_shows_csharp_construction_pub_type_and_library_builds(CancellationToken cancellationToken)
    {
        string language = await KitFiles.ReadTextAsync(KitFiles.LanguagePath, cancellationToken).ConfigureAwait(false);
        string proofs = await KitFiles.ReadTextAsync(KitFiles.ProofsPath, cancellationToken).ConfigureAwait(false);
        string csharp = Section(language, "## Calling Agni from C#");
        Check.Contains("new AgniList<Pricing.orders.Line>(2)\n    .Add(new Pricing.orders.Line(\"tea\", 3))", csharp);
        Check.Contains("`new Pricing.orders.Off.Cut(5)`", csharp);
        Check.Contains("`new Pricing.orders.Off.Zero()`", csharp);
        Check.Contains("`pub type Quantity = Int where", Section(language, "## Libraries"));
        Check.Contains("(`AGNI3564`)", Section(language, "## Libraries"));
        Check.Contains("- `pub type Quantity = Int where value >= 1 and value <= 1000` makes the range type public", Section(proofs, "## Range types: `type ... where`"));
        string build = Section(language, "## Building with dotnet build");
        Check.Contains("no `main.agni` is needed", build);
        Check.Contains("no `PackageReference` to `Agni.Runtime`", build);
    }
}
