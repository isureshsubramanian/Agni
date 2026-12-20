using Agni.Runtime;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;

namespace Agni.Tests.Promises;

internal static class PromiseKit
{
    public const string Withdraw = "fn withdraw(balance: Int, amount: Int) -> Int\n    requires amount > 0\n    requires amount <= balance\n    ensures result == balance - amount\n{\n    return balance - amount\n}\n\n";

    public static string SamplePath(string name) => Path.Combine(Repo.Root, "tests", "F14-promises", "Samples", "promises-" + name + ".agni");

    public static Task<string> SampleAsync(string name, CancellationToken cancellationToken) =>
        File.ReadAllTextAsync(SamplePath(name), cancellationToken);

    public static Task RunsAsync(string name, string source, string expected, CancellationToken cancellationToken) =>
        BehaviourKit.SameAsInterpreterAsync("f14" + name, source, expected, 0, null, cancellationToken);

    public static Task StopsAsync(string name, string source, string expected, string stop, CancellationToken cancellationToken) =>
        BehaviourKit.SameAsInterpreterAsync("f14" + name, Unmarked(source), expected, ProgramStop.ExitCode, "Agni stopped the program: " + stop + " at f14" + name + ".agni:" + Where(source), cancellationToken);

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

    public static string Unmarked(string source) => source.Replace("@", string.Empty, StringComparison.Ordinal);
}
