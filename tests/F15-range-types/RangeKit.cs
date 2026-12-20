using Agni.Diagnostics;
using Agni.Runtime;
using Agni.TestRunner;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;

namespace Agni.Tests.RangeTypes;

internal static class RangeKit
{
    public const string Quantity = "type Quantity = Int where value >= 1 and value <= 1000\n\n";

    public const string Rule = "value >= 1 and value <= 1000";

    public const string Parse = "foreign \"System.Int64\" {\n    fn Parse(text: Text) -> Result<Int, ForeignError>\n}\n\n";

    public static string SamplePath(string name) => Path.Combine(Repo.Root, "tests", "F15-range-types", "Samples", "range-" + name + ".agni");

    public static Task<string> SampleAsync(string name, CancellationToken cancellationToken) =>
        File.ReadAllTextAsync(SamplePath(name), cancellationToken);

    public static Task RunsAsync(string name, string source, string expected, CancellationToken cancellationToken) =>
        BehaviourKit.SameAsInterpreterAsync("f15" + name, source, expected, 0, null, cancellationToken);

    public static Task StopsAsync(string name, string source, string expected, string stop, CancellationToken cancellationToken) =>
        BehaviourKit.SameAsInterpreterAsync("f15" + name, Unmarked(source), expected, ProgramStop.ExitCode, "Agni stopped the program: " + stop + " at f15" + name + ".agni:" + Where(source), cancellationToken);

    public static string DoesNotFit(string type, string rule) => "a value does not fit " + type + " where " + rule;

    private static string Where(string source)
    {
        int mark = source.IndexOf('@', StringComparison.Ordinal);
        if (mark < 0)
        {
            throw new ArgumentException("the source marks the stop position with '@'", nameof(source));
        }

        string before = source[..mark];
        int line = before.Count(c => c == '\n') + 1;
        int column = mark - (before.LastIndexOf('\n') + 1) + 1;
        return line.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + column.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public static Diagnostic OnlyError(string text, DiagnosticCodeInfo code, string? label = null)
    {
        Diagnostic[] errors = [.. CheckerKit.CheckText(text).AllDiagnostics.Where(d => d.Severity == Severity.Error)];
        Check.True(errors.Length == 1 && errors[0].Code == code.Code, (label is null ? string.Empty : label + ": ") + $"expected exactly one {code.Code} but got:\n" + DiagnosticText.Format(errors));
        return errors[0];
    }

    public static void NoErrors(string text, string? label = null)
    {
        Diagnostic[] errors = [.. CheckerKit.CheckText(text).AllDiagnostics.Where(d => d.Severity == Severity.Error)];
        Check.True(errors.Length == 0, (label is null ? string.Empty : label + ": ") + "expected no errors but got:\n" + DiagnosticText.Format(errors));
    }

    public static string Unmarked(string source) => source.Replace("@", string.Empty, StringComparison.Ordinal);
}
