using Agni.Diagnostics;
using Agni.TestRunner;
using Agni.Tests.AgentKit;
using Agni.Tests.Foundation;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Interfaces;

internal static class InterfaceKitTests
{
    [Test]
    private static async Task Language_explains_interface_declarations_and_limits(CancellationToken cancellationToken)
    {
        string language = await KitFiles.ReadTextAsync(KitFiles.LanguagePath, cancellationToken).ConfigureAwait(false);
        Check.Contains("## Interfaces and limits", language);
        Check.Contains("record Tile: Shape", language);
        Check.Contains("List<Shape>", language);
        Check.Contains("T: Shape", language);
        Check.Contains("T: Ordered", language);
        Check.Contains("T: Equal", language);
        Check.Contains("sort(xs)", language);
    }

    [Test]
    private static async Task Proof_guide_explains_caller_and_implementation_obligations(CancellationToken cancellationToken)
    {
        string proofs = await KitFiles.ReadTextAsync(KitFiles.ProofsPath, cancellationToken).ConfigureAwait(false);
        Check.Contains("using the interface's promises", proofs);
        Check.Contains("Every implementation carries the interface's promise.", proofs);
        Check.Contains("(from Shape)", proofs);
    }

    [Test]
    private static async Task Error_guide_lists_every_interface_and_limit_fix(CancellationToken cancellationToken)
    {
        string errors = await KitFiles.ReadTextAsync(KitFiles.ErrorsPath, cancellationToken).ConfigureAwait(false);
        for (int number = 3500; number <= 3506; number++)
        {
            Check.Contains($"| `AGNI{number}` |", errors);
        }
    }

    [Test]
    private static Task Published_grammar_reads_the_interface_samples(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        GrammarReader grammar = KitFiles.Grammar();
        GrammarVerdict verdict = grammar.Read(string.Join("\n", Enumerable.Range(1, 5)
            .Select(number => InterfaceSamples.Read($"I{number}"))));
        Check.True(verdict.Accepted, verdict.Reason);
        return Task.CompletedTask;
    }

    [Test]
    private static async Task Kit_example_runs_in_both_engines(CancellationToken cancellationToken)
    {
        Example example = KitFiles.ExampleNamed("shapes");
        string source = await KitFiles.ReadTextAsync(example.SourcePath, cancellationToken).ConfigureAwait(false);
        await Functions.BehaviourKit.SameAsInterpreterAsync("shapes_kit", source,
            example.Expected(".out"), example.ExpectedExitCode, null, cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static Task Generic_calls_in_promises_mark_lists_as_shared(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Diagnostic note = Only(CheckText("""
            fn present<T>(item: T) -> Bool { return true }

            fn main() {
                var xs = [1]
                assert present(xs)
                mut xs.push(2)
            }
            """), DiagnosticCodes.CollectionCopied);
        Check.Equal("xs.push(2)", Underlined(note));
        Check.Contains("shared on line 5", note.Message);
        return Task.CompletedTask;
    }

    [Test]
    private static async Task Interface_kit_changes_select_both_features(CancellationToken cancellationToken)
    {
        string json = await File.ReadAllTextAsync(Path.Combine(Repo.Root, FeatureMap.FileName), cancellationToken).ConfigureAwait(false);
        var (map, problems) = FeatureMap.Parse(json);
        Check.True(map is not null, string.Join("\n", problems));
        foreach (string path in new[] { "LANGUAGE.md", "PROOFS.md", "PROOF-MESSAGES.md", "ERRORS.md", "grammar.ebnf", "examples/shapes.agni", "examples/shapes.out" })
        {
            Check.SameItems(["F05-agentkit", "F27-interfaces"], map!.Shared["skills/agni/" + path]
                .Where(group => group is "F05-agentkit" or "F27-interfaces"), path);
        }
    }
}
