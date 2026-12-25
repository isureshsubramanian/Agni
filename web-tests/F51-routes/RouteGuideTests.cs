using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;
using Agni.Tests.AgentKit;
using Agni.TestRunner;

namespace Agni.Web.Tests.Routes;

internal static class RouteGuideTests
{
    private static string Skill => Path.Combine(FeatureMap.FindRepositoryRoot(AppContext.BaseDirectory)!, "skills", "agni");

    [Test]
    private static async Task The_guide_example_is_read_by_the_grammar_and_the_checker(CancellationToken cancellationToken)
    {
        string guide = await File.ReadAllTextAsync(Path.Combine(Skill, "WEB.md"), cancellationToken).ConfigureAwait(false);
        string overview = await File.ReadAllTextAsync(Path.Combine(Skill, "SKILL.md"), cancellationToken).ConfigureAwait(false);
        Check.Contains("](WEB.md#write-a-route)", overview);
        int section = guide.IndexOf("\n## Write a route\n", StringComparison.Ordinal);
        Check.True(section > 0, "WEB.md has a section on writing a route");
        int start = guide.IndexOf("```agni\n", section, StringComparison.Ordinal) + "```agni\n".Length;
        string example = guide[start..guide.IndexOf("```\n", start, StringComparison.Ordinal)];
        GrammarReader grammar = new(EbnfGrammar.Parse(await File.ReadAllTextAsync(Path.Combine(Skill, "grammar.ebnf"), cancellationToken).ConfigureAwait(false)));
        foreach (string accepted in new[] { example, RouteCode.Sample("shop") })
        {
            GrammarVerdict verdict = grammar.Read(accepted);
            Check.True(verdict.Accepted, verdict.Reason);
            Check.Equal(accepted, Formatter.FormatText(accepted).Text, "layout");
        }

        CheckedFile file = await RouteCode.CheckAsync(example, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, RouteCode.Errors(file.AllDiagnostics).Length, RouteCode.Shown(file.AllDiagnostics));
        Check.Equal(5, file.Routes.Count, "routes of the example");
        string[] refused = ["no-access", "needs-after-with", "no-caller", "nothing-after-or", "nothing-after-key", "no-number", "header-without-name"];
        Check.Equal("AGNI3880", Parser.Parse(new SourceFile("a.agni", RouteCode.Part("refused", "apart"))).Diagnostics.Single().Code, "a blank line between route and function");
        foreach (string name in refused)
        {
            string source = RouteCode.Part("refused", name);
            cancellationToken.ThrowIfCancellationRequested();
            Check.True(!grammar.Read(source).Accepted, "the grammar refuses " + source);
            Diagnostic[] errors = [.. Parser.Parse(new SourceFile("a.agni", source)).Diagnostics];
            Check.True(errors.Length > 0, "the parser refuses " + source);
        }
    }

    [Test]
    private static async Task Every_route_code_is_explained_and_has_its_sample(CancellationToken cancellationToken)
    {
        string errors = await File.ReadAllTextAsync(Path.Combine(Skill, "WEB-ERRORS.md"), cancellationToken).ConfigureAwait(false);
        string samples = Path.Combine(FeatureMap.FindRepositoryRoot(AppContext.BaseDirectory)!, "tests", "F04-diagnostics", "Samples");
        DiagnosticCodeInfo[] codes =
        [
            DiagnosticCodes.RouteNotAboveFunction, DiagnosticCodes.RouteLineWrong, DiagnosticCodes.RouteAddressWrong, DiagnosticCodes.RouteAddressReserved,
            DiagnosticCodes.RouteAccessWrong, DiagnosticCodes.RouteNeedsWrong, DiagnosticCodes.RouteLimitWrong, DiagnosticCodes.RouteNameNotFound,
            DiagnosticCodes.RouteParameterNotFilled, DiagnosticCodes.RouteValueTypeWrong, DiagnosticCodes.RouteBodyWrong, DiagnosticCodes.RouteFunctionWrong,
            DiagnosticCodes.RouteClash, DiagnosticCodes.RouteOutsideWebProgram, DiagnosticCodes.RouteMarkWithoutRoute,
        ];
        for (int i = 0; i < codes.Length; i++)
        {
            string code = "AGNI" + (3880 + i).ToString(System.Globalization.CultureInfo.InvariantCulture);
            Check.Equal(code, codes[i].Code, "code " + i);
            Check.True(DiagnosticCodes.All.Contains(codes[i]), code + " is listed");
            Check.Contains("`" + code + "`", errors);
            string[] found = Directory.GetFiles(samples, code + "-*.agni");
            Check.Equal(1, found.Length, "one sample for " + code);
            Check.True(File.Exists(Path.ChangeExtension(found[0], ".expected.json")), "expected result of " + code);
        }
    }
}
