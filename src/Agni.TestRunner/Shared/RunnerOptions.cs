using System.Globalization;

namespace Agni.TestRunner;

public sealed record RunnerOptions(
    IReadOnlyList<string> Features,
    bool Changed,
    bool Smoke,
    bool Json,
    bool Help,
    TimeSpan Timeout,
    bool FullGate = false)
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

    public const string HelpText = """
        Agni test runner

          (no options)            run every test
          --feature <id>          run one feature's group by id or folder name (may be repeated)
          --changed               run only the groups that the uncommitted changes can affect
          --smoke                 run only the tests marked as smoke tests
          --full-gate             with --feature or --changed, also run the FullGate tests of the chosen groups
          --json                  write the report as JSON
          --timeout-seconds <n>   time limit for each test (default 60)
          --help                  show this text

        Tests marked FullGate run only in a full run (no --feature, --changed or --smoke),
        or in a --feature or --changed run that adds --full-gate. A test may set its own longer time limit.
        Exit codes: 0 all selected tests passed or were skipped, 1 a test failed, 2 the command line was wrong.
        """;

    public static (RunnerOptions? Options, IReadOnlyList<string> Problems) Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var features = new List<string>();
        var problems = new List<string>();
        bool changed = false, smoke = false, json = false, help = false, fullGate = false;
        TimeSpan timeout = DefaultTimeout;

        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--feature":
                    if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    {
                        problems.Add("--feature needs a feature id or folder name.");
                    }
                    else
                    {
                        features.Add(args[++i]);
                    }

                    break;
                case "--changed":
                    changed = true;
                    break;
                case "--smoke":
                    smoke = true;
                    break;
                case "--full-gate":
                    fullGate = true;
                    break;
                case "--json":
                    json = true;
                    break;
                case "--help" or "-h":
                    help = true;
                    break;
                case "--timeout-seconds":
                    if (i + 1 < args.Count
                        && int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out int seconds)
                        && seconds is >= 1 and <= 86_400)
                    {
                        timeout = TimeSpan.FromSeconds(seconds);
                        i++;
                    }
                    else
                    {
                        problems.Add("--timeout-seconds needs a whole number of seconds from 1 to 86400.");
                    }

                    break;
                default:
                    problems.Add($"Unknown option '{arg}'. Use --help to see the options.");
                    break;
            }
        }

        if (changed && features.Count > 0)
        {
            problems.Add("Use either --feature or --changed, not both.");
        }

        if (fullGate && (smoke || (!changed && features.Count == 0)))
        {
            problems.Add("--full-gate adds the FullGate tests of the groups chosen with --feature or --changed; use it with one of them and without --smoke.");
        }

        return problems.Count > 0
            ? (null, problems)
            : (new RunnerOptions(features, changed, smoke, json, help, timeout, fullGate), problems);
    }
}
