using System.Diagnostics;
using System.Globalization;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Runtime;
using Agni.Semantics;
using Agni.Web;
using CheckedProgram = Agni.Semantics.CheckedProgram;

namespace Agni.Cli;

internal static class EdgeTests
{
    private const string TestName = "agni edge requests";

    private const int MostPasted = 10;

    private const string TimeOver = "the time for these requests ran out";

    public delegate Task<string> Runner(string programPath, int test, string planPath, CancellationToken cancellationToken);

    public static AsyncLocal<Runner?> GivenInProcess { get; } = new();

    public static async Task<EdgeReport?> RunAsync(SingleFileCommands.SourceInput source, CheckedProgram checkedProgram, CoreProgram core, TimeSpan whole, CancellationToken cancellationToken)
    {
        CheckedFile[] files = [.. ProgramCommands.InFileOrder(checkedProgram)];
        if (files.All(static file => file.Routes.Count == 0 && file.WebCalls.Files.StaticLines.Count == 0))
        {
            return null;
        }

        TimeSpan limit = TimeSpan.FromSeconds(Math.Max(1, Math.Floor(whole.TotalSeconds / 2)));
        var watch = Stopwatch.StartNew();
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timer.CancelAfter(limit);
        string folder = Path.Combine(Path.GetTempPath(), "agni-test", Guid.NewGuid().ToString("N"));
        EdgePlanned planned = new([], [], []);
        IReadOnlyDictionary<int, EdgeResult> answers = new Dictionary<int, EdgeResult>();
        string problem = string.Empty;
        bool ranOut = false;
        string planPath = Path.Combine(folder, "edge-plan.json");
        try
        {
            WebFacts facts = await RouteFactsReader.ReadAsync(checkedProgram, core, timer.Token).ConfigureAwait(false);
            IReadOnlyList<Diagnostic> waiting = await PublicRouteCheck.UnapprovedAsync(checkedProgram, timer.Token).ConfigureAwait(false);
            var program = new EdgeProgram(files, checkedProgram.EntryFile, facts, Unapproved(files, waiting),
                await EdgeAccess.SavedAsync(WebDescribeCommand.DefaultPath(source.Path), timer.Token).ConfigureAwait(false));
            IReadOnlyList<string> settings = EdgeSettings.Expressions(files, checkedProgram.EntryFile, program.Settings, core);
            planned = new EdgePlans(program, settings.Count == 0 ? string.Empty : settings[0]).Make();
            problem = settings.Count == 0 ? $"Agni cannot make the settings record {program.Settings?.Name}; write a function without parameters that returns one for tests" : string.Empty;
            foreach (string expression in settings)
            {
                (TestBuild? build, problem) = await BuildAsync(source, expression, folder, timer.Token).ConfigureAwait(false);
                if (build is null)
                {
                    continue;
                }

                planned = new EdgePlans(program, expression).Make();
                var plan = new EdgePlan(program.Sites(), EdgeSettings.SecretFields(program.Settings), [.. planned.Probes.Select(static probe => probe.Case)]);
                await File.WriteAllTextAsync(planPath, EdgePlan.Write(plan), timer.Token).ConfigureAwait(false);
                string said = await (GivenInProcess.Value ?? RunProcessAsync)(build.Files!.ProgramPath, build.TestNames.ToList().LastIndexOf(TestName), planPath, timer.Token).ConfigureAwait(false);
                problem = said.Length == 0 ? "the run ended before this request" : "the run of the requests ended early: " + said;
                if (said.Length == 0 || File.Exists(planPath + EdgePlan.AnswersSuffix))
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            ranOut = true;
            problem = TimeOver;
        }

        try
        {
            answers = await AnswersAsync(planPath + EdgePlan.AnswersSuffix, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            SingleFileCommands.TryDelete(folder);
        }

        watch.Stop();
        return await ReportAsync(source, planned, answers, problem, limit, watch.Elapsed, ranOut, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<EdgeReport> ReportAsync(SingleFileCommands.SourceInput source, EdgePlanned planned, IReadOnlyDictionary<int, EdgeResult> answers,
        string problem, TimeSpan limit, TimeSpan duration, bool ranOut, CancellationToken cancellationToken)
    {
        var tried = planned.Routes.Distinct(StringComparer.Ordinal).ToDictionary(static route => route, static _ => 0, StringComparer.Ordinal);
        var failures = new List<EdgeFailure>();
        var skips = new List<EdgeSkip>();
        var open = new List<EdgeSkip>();
        int passed = 0;
        foreach (EdgeProbe probe in planned.Probes)
        {
            EdgeResult? result = answers.GetValueOrDefault(probe.Case.Number);
            if (result is null || result.Outcome == EdgeResult.Skipped)
            {
                skips.Add(new EdgeSkip(probe.Route, probe.Name, result?.Reason ?? problem));
                continue;
            }

            tried[probe.Route]++;
            if (result.Outcome == EdgeResult.Open)
            {
                open.Add(new EdgeSkip(probe.Route, probe.Name, result.Reason));
            }

            if (result.Outcome is EdgeResult.Passed or EdgeResult.Open)
            {
                passed++;
                continue;
            }

            string paste = failures.Count < MostPasted ? EdgePlans.Repeating(probe, result) : string.Empty;
            paste = paste.Length > 0 && await FitsAsync(source, paste, cancellationToken).ConfigureAwait(false) ? paste : string.Empty;
            failures.Add(new EdgeFailure(probe, result, paste));
        }

        skips.AddRange(planned.Skips);
        skips.AddRange(answers.Values.Where(static result => result.Number < 0).Select(static result => new EdgeSkip(string.Empty, "secrets in answers", result.Reason)));
        return new EdgeReport([.. tried.Keys], tried, failures, skips, passed, limit, duration, ranOut)
        {
            Open = open,
            NotReached = [.. planned.Functions.Where(route => !planned.Probes.Any(probe => probe.Route == route && probe.Case.Wanted.Status == 0 && answers.GetValueOrDefault(probe.Case.Number) is { } result && result.Outcome != EdgeResult.Skipped))],
            Functions = planned.Functions,
        };
    }

    private static async Task<(TestBuild? Build, string Problem)> BuildAsync(SingleFileCommands.SourceInput source, string settings, string folder, CancellationToken cancellationToken)
    {
        string text = source.Text + "\n\ntest \"" + TestName + "\" {\n    let site = await test_server(" + settings + ")\n}\n";
        CheckedProgram program = await ProgramCommands.LoadAsync(source.Path, text, cancellationToken).ConfigureAwait(false);
        TestBuild build = await AgniTestCompiler.CompileAsync(program, source.Path, folder, ProjectTarget.Current, SingleFileCommands.CompileRoot(), AgniCompiler.DefaultRuntimeLibraryPath, cancellationToken).ConfigureAwait(false);
        if (!build.Refused && build.Files is not null)
        {
            return (build, string.Empty);
        }

        string why = build.Diagnostics.FirstOrDefault(static found => found.Severity == Severity.Error) is { } first ? first.Code + " " + first.Message : string.Join("; ", build.Problems);
        return (null, "the test server for these requests does not compile: " + why);
    }

    private static async Task<bool> FitsAsync(SingleFileCommands.SourceInput source, string test, CancellationToken cancellationToken) =>
        !(await ProgramCommands.LoadAsync(source.Path, source.Text + "\n\n" + test, cancellationToken).ConfigureAwait(false)).HasErrors;

    private static async Task<string> RunProcessAsync(string programPath, int test, string planPath, CancellationToken cancellationToken)
    {
        using var printed = new StringWriter(CultureInfo.InvariantCulture);
        using var stopped = new StringWriter(CultureInfo.InvariantCulture);
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [CodeGenTests.SelectorVariable] = CodeGenTests.SelectorFor(test),
            [StopReport.Variable] = string.Empty,
            [EdgePlan.Variable] = planPath,
        };
        int code = await ProgramRunner.RunAsync(DotnetHost.Executable(DotnetHost.Root()), programPath, [], environment, printed, stopped, cancellationToken).ConfigureAwait(false);
        return code == 0 ? string.Empty : EdgeJudge.Shown(stopped.ToString().Length > 0 ? stopped.ToString() : printed.ToString());
    }

    private static async Task<IReadOnlyDictionary<int, EdgeResult>> AnswersAsync(string path, CancellationToken cancellationToken)
    {
        var found = new Dictionary<int, EdgeResult>();
        if (!File.Exists(path))
        {
            return found;
        }

        foreach (string line in await File.ReadAllLinesAsync(path, cancellationToken).ConfigureAwait(false))
        {
            if (line.StartsWith('{') && line.EndsWith('}'))
            {
                EdgeResult result = EdgePlan.Read<EdgeResult>(line);
                found[result.Number] = result;
            }
        }

        return found;
    }

    private static HashSet<string> Unapproved(IReadOnlyList<CheckedFile> files, IReadOnlyList<Diagnostic> waiting)
    {
        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (CheckedFile file in files)
        {
            foreach (CheckedTableLine line in file.TableLines.Where(static line => line.Kind == TableLineKind.Shared))
            {
                if (waiting.Any(found => found.Code == RouteRuleCodes.SharedLineNotApproved.Code && found.Location.File.Path == file.Tree.File.Path
                    && found.Location.Start.Line == file.Tree.File.GetLine(line.Span.Start)))
                {
                    tables.Add(line.Table);
                }
            }
        }

        return tables;
    }
}
