using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;
using Agni.Tests.AgentKit;
using Agni.TestRunner;

namespace Agni.Web.Tests.FilesRoutes;

internal static class FileRouteGuideTests
{
    private static string Repository => FeatureMap.FindRepositoryRoot(AppContext.BaseDirectory)!;

    [Test]
    private static async Task The_guide_example_compiles_and_every_code_is_explained_with_a_sample(CancellationToken cancellationToken)
    {
        string skill = Path.Combine(Repository, "skills", "agni");
        string guide = await File.ReadAllTextAsync(Path.Combine(skill, "WEB.md"), cancellationToken).ConfigureAwait(false);
        int section = guide.IndexOf("\n## Files, links and redirects\n", StringComparison.Ordinal);
        Check.True(section > 0, "WEB.md has a section on files, links and redirects");
        int start = guide.IndexOf("```agni\n", section, StringComparison.Ordinal) + "```agni\n".Length;
        string example = guide[start..guide.IndexOf("```\n", start, StringComparison.Ordinal)];
        GrammarReader grammar = new(EbnfGrammar.Parse(await File.ReadAllTextAsync(Path.Combine(skill, "grammar.ebnf"), cancellationToken).ConfigureAwait(false)));
        foreach (string accepted in new[] { example, FileRouteKit.Sample("shop") })
        {
            GrammarVerdict verdict = grammar.Read(accepted);
            Check.True(verdict.Accepted, verdict.Reason);
            Check.Equal(accepted, Formatter.FormatText(accepted).Text, "layout");
        }

        string folder = FileRouteKit.NewFolder("guide");
        try
        {
            FileRouteKit.Site(folder);
            CheckedFile file = await FileRouteKit.CheckAsync(folder, example + "\n" + FileRouteKit.Login + "fn main() {\n    print(\"hi\")\n}\n", cancellationToken).ConfigureAwait(false);
            string[] errors = [.. file.AllDiagnostics.Where(static d => d.Severity == Severity.Error).Select(static d => d.Code + " " + d.Message)];
            Check.True(errors.Length == 0, string.Join("\n", errors));
            Check.Equal(4, file.Routes.Count, "routes of the example");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        JsonNode colours = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(Repository, "integrations", "vscode", "syntaxes", "agni.tmLanguage.json"), cancellationToken).ConfigureAwait(false))!["repository"]!;
        foreach ((string part, string field, string line, bool coloured) in new[]
        {
            ("staticLine", "begin", "static \"site\" at \"/app\" access public", true),
            ("staticLine", "begin", "    static(1)", false),
            ("link", "match", "    return link \"/app/a.html\"", true),
            ("link", "match", "    return link items.get_item(id: 5)", true),
            ("link", "match", "    return link + 1", false),
            ("link", "match", "    return link(2)", false),
        })
        {
            Check.Equal(coloured, Regex.IsMatch(line, (string)colours[part]![field]!, RegexOptions.None, TimeSpan.FromSeconds(1)), "the editor colours " + line);
        }

        string explained = await File.ReadAllTextAsync(Path.Combine(skill, "WEB-ERRORS.md"), cancellationToken).ConfigureAwait(false);
        string samples = Path.Combine(Repository, "tests", "F04-diagnostics", "Samples");
        Check.Equal(13, FileRouteCodes.All.Count, "codes of files and links");
        for (int i = 0; i < FileRouteCodes.All.Count; i++)
        {
            DiagnosticCodeInfo info = FileRouteCodes.All[i];
            string code = "AGNI" + (4000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture);
            Check.Equal(code, info.Code, "code " + i);
            Check.True(DiagnosticCodes.All.Contains(info), code + " is listed");
            Check.Contains("`" + code + "`", explained);
            Check.Contains("`" + code + "`", guide);
            string[] found = Directory.GetFiles(samples, code + "-*.agni");
            Check.Equal(1, found.Length, "one sample for " + code);
            Check.True(File.Exists(Path.ChangeExtension(found[0], ".expected.json")), "expected result of " + code);
        }
    }
}
