using Agni.Tooling;

namespace Agni.Cli;

public static class ExitCodes
{
    public const int Success = 0;
    public const int Failures = 1;
    public const int Usage = 2;
    public const int NotBuiltYet = 3;
    public const int InternalError = 70;
    public const int Cancelled = 130;
}

public sealed record OptionInfo(string Name, string? ValueName, string Description);

public sealed record CommandInfo(
    string Name,
    string Summary,
    string Feature,
    IReadOnlyList<OptionInfo> Options,
    string OperandHelp);

public static class CommandCatalog
{
    public static readonly OptionInfo Json = new("--json", null, "write problems and results as JSON on standard output");

    public static readonly OptionInfo Report = new("--report", "<file>", "write a SARIF 2.1.0 report to this file");

    public static IReadOnlyList<CommandInfo> All { get; } =
    [
        new("new", "create a new Agni project", "F02", [NewCommand.Library], "<name>"),
        new("build", "build a native executable or managed library", "F02", [
                LibraryBuild.Pack,
                ProofCache.NoCache,
                new("--msbuild", null, "write a .NET DLL and diagnostics in MSBuild format, for the .NET build system and debuggers; with kind = \"library\" and no such file, build the library from its entry file, the one .agni file in that folder that no other file there uses"),
                new("--assembly-name", "<name>", "set the program assembly name for an MSBuild build"),
                new("--log-entry-file", null, "log the resolved input file during an SDK build; requires --msbuild"),
                new("--get-target-name", null, "print the assembly name without building; requires --msbuild and --assembly-name"),
            ], "<file.agni>"),
        new("database", "check SQL commands against an existing database", "F47", [], "check <file.agni>"),
        new("run", "compile and run a program", "F02", [], "<file.agni>"),
        new("test", "compile and run tests", "F03",
            [
                new("--feature", "<id>", "reserved for feature selection; currently unavailable in agni test"),
                new("--changed", null, "reserved for selecting affected tests; currently unavailable in agni test"),
                new("--generated", null, "run the generated tests"),
                new("--save", null, "save generated twin failures that repeat"),
                new("--time-limit", "<30s, 5m or 1h>", "stop the whole run after this long (default 10m)"),
                new("--seed", "<n>", "with --generated, start the random inputs from this whole number (default 1)"),
            ],
            "<file.agni> [name filter]"),
        new("fmt", "format source files", "F02",
            [new("--check", null, "change nothing; fail when a file is not in the standard layout")], "<file.agni>"),
        new("check", "check the code and its promises", "F19", [Report, ProofCache.NoCache], "<file.agni>"),
        new("verify", "prove the promises of the code", "F19",
            [new(LibraryVerification.Option, null, "re-verify the used Agni libraries from their packaged sources"), new("--bounded", "<n>", "also follow every loop up to n times and recursive calls up to n deep (Bounded verdict), n from 1 to 1,000"), new("--compiled", null, "confirm Broken inputs in the compiled program"), new("--save", null, "save Broken inputs as tests; implies --compiled"), new("--all-proved", null, "exit 1 unless everything is Proved (not sure, no caller yet, Bounded, Broken and a function that may never finish all fail)"), Report, ProofCache.NoCache], "<file.agni>"),
        new("contracts", "list the promises of the code", "F17",
            [
                new("--diff", null, "review changes since approval without writing anything"),
                new("--clear", "<function>", "clear one function after a person re-reads its flagged promises"),
                new("--by", "name", "record the approving person (a typed name, not checked)"),
                new(ContractsCommand.ImportantOption, "<function>", "mark a function as important, so it needs two approvals (only a person does this)"),
                new(ContractsCommand.NotImportantOption, "<function>", "take the mark away again (only a person does this)"),
                new("--seen", "<ids|all>", "mark specification findings as seen with --approve --by <name>: finding ids separated by commas, or all for every open one"),
                new("--approve", null, "write the baseline and list what changed (a person's approval)"),
                new("--examples", null, "show example cases to confirm, each with an id"),
                new("--answer", "<full-id=yes|no,...>", "answer example cases using the full ids from --examples, including their fingerprints; a yes is saved as a test"),
            ],
            "<file.agni|library.dll|package.nupkg>"),
        new("spec", "review what a specification promises", "F32",
            [new("--second-opinion", null, "ask for an independent second review"), Report], "<file.agni>"),
        new("audit", "list promises waiting for re-review", "F33",
            [Report, new("--stops", "<file>", "first flag the promises broken in this stop report (the file AGNI_STOP_REPORT named)"), AuditCommand.Stability], "<file.agni>"),
        new("explain", "explain a result in plain words", "F33", [], "<subject>"),
        new(AddCommand.Name, "add or update a NuGet package, or lock the listed ones", "F35", [AddCommand.Version], "[name]"),
        new("doc", "produce the reference of a library", "F35", [DocCommand.Out], "<file.agni>"),
        new(McpServer.Name, "serve Agni tools over MCP on standard input and output", "F37", [], ""),
        new("assist", "let an AI model write code, checked and repaired by Agni", "F37", [AssistCommand.Rounds, AssistCommand.Tasks, AssistCommand.Runs], "<file.agni> \"<task>\""),
        new("edit", "change code by structured instruction", "F38", EditCommand.Options, "<file.agni> <instruction>"),
    ];

    public static CommandInfo? Find(string name) =>
        All.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal));

    public static string? Suggest(string typed)
    {
        ArgumentNullException.ThrowIfNull(typed);
        if (typed.Length is < 2 or > NameRanking.MaxQuery)
        {
            return null;
        }

        string? best = null;
        int bestDistance = int.MaxValue;
        foreach (CommandInfo command in All.Take(NameRanking.MaxCandidates))
        {
            int distance = EditDistance(typed, command.Name);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = command.Name;
            }
        }

        if (bestDistance <= 2 && bestDistance < typed.Length)
        {
            return best;
        }

        return typed.Length < 3 ? null : NameRanking.Matches(typed, All, static item => item.Name).FirstOrDefault()?.Name;
    }

    public static int EditDistance(string a, string b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        int[] previous = new int[b.Length + 1];
        int[] current = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (int i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }
}
