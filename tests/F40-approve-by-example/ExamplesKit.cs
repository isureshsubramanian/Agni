using Agni.Diagnostics;
using Agni.Fallbacks;
using Agni.Semantics;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.Examples;

internal static class ExamplesKit
{
    public static async Task<string> FullIdAsync(CliKit kit, string file, string prefix, CancellationToken cancellationToken)
    {
        ProcessResult listed = await kit.AgniAsync(cancellationToken, "contracts", file, "--examples", "--json").ConfigureAwait(false);
        using var document = System.Text.Json.JsonDocument.Parse(listed.Output);
        return document.RootElement.GetProperty("functions").EnumerateArray()
            .SelectMany(static f => f.GetProperty("cases").EnumerateArray())
            .Select(static c => c.GetProperty("id").GetString()!)
            .Single(id => id.StartsWith(prefix + "-", StringComparison.Ordinal));
    }

    public static readonly string Note = new('/', 2);

    public static string Intent(string sentence) => Note + " " + sentence + "\n";

    public static string SamplePath(string name) => Path.Combine(Repo.Root, "tests", "F40-approve-by-example", "Samples", name);

    public static async Task<string> CopySampleAsync(CliKit kit, string name, CancellationToken cancellationToken)
    {
        string text = await File.ReadAllTextAsync(SamplePath(name), cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync(name, text, cancellationToken).ConfigureAwait(false);
        return text;
    }

    public static Task<string> ReadAsync(CliKit kit, string name, CancellationToken cancellationToken) =>
        File.ReadAllTextAsync(Path.Combine(kit.Folder, name), cancellationToken);

    public static Diagnostic[] IntentErrors(string text)
    {
        CheckedFile file = CoreKit.Checked(text, "f40.agni");
        return [.. file.AllDiagnostics.Where(static d => d.Code == DiagnosticCodes.IntentLineMissing.Code)];
    }

    public static void Accepted(string text)
    {
        CheckedFile file = CoreKit.Checked(text, "f40.agni");
        Check.True(!file.AllDiagnostics.Any(), "expected no diagnostics but got:\n" + DiagnosticText.Format(file.AllDiagnostics));
    }

    public static Diagnostic OnlyIntentError(string text)
    {
        CheckedFile file = CoreKit.Checked(text, "f40.agni");
        Check.Equal(
            DiagnosticCodes.IntentLineMissing.Code,
            string.Join(", ", file.AllDiagnostics.Select(static d => d.Code)),
            "exactly one missing intent line");
        return file.AllDiagnostics.First();
    }

    public static string Underlined(Diagnostic diagnostic) =>
        diagnostic.Location.File.Text.Substring(diagnostic.Location.Span.Start, diagnostic.Location.Span.Length);

    public static async Task<IReadOnlyList<ExampleFunction>> ExamplesAsync(string text, CancellationToken cancellationToken) =>
        await ExampleCases.MakeAsync(CoreKit.Lower(text, "f40.agni"), cancellationToken).ConfigureAwait(false);

    public static ExampleFunction Only(IReadOnlyList<ExampleFunction> functions, string name) =>
        functions.SingleOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal))
            ?? throw new CheckFailedException($"no examples for '{name}'; found: {string.Join(", ", functions.Select(static f => f.Name))}");
}
