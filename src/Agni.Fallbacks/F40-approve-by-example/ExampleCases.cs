using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Agni.Core;
using Agni.Obligations;
using Agni.Runtime;

namespace Agni.Fallbacks;

public sealed record ExampleCase(
    string Id,
    string Function,
    IReadOnlyList<GeneratedInput> Inputs,
    IReadOnlyList<string> Setup,
    string Call,
    string Result)
{
    public string TestResult { get; init; } = Result;

    public string Reading
    {
        get
        {
            string inputs = Inputs.Count == 0
                ? "with no inputs"
                : string.Join(", ", Inputs.Select(static i => i.Name + " = " + i.Text));
            return Function + ": " + inputs + " gives " + Result;
        }
    }

    public string TestBody
    {
        get
        {
            var body = new StringBuilder();
            foreach (string line in Setup)
            {
                body.Append("    ").Append(line).Append('\n');
            }

            body.Append("    assert ").Append(Call).Append(" == ").Append(TestResult).Append('\n');
            return body.ToString();
        }
    }
}

public sealed record ExampleFunction(string Name, IReadOnlyList<string> Promises, IReadOnlyList<ExampleCase> Cases, string Reason);

public static class ExampleCases
{
    public const ulong Seed = GeneratedTestOptions.DefaultSeed;

    public const int PerFunction = 3;

    public const int LongestValue = 40;

    private const int MostAttempts = 400;

    private const int LargestSize = 12;

    public static string TestName(string function, int number) =>
        function + " approved example " + number.ToString(CultureInfo.InvariantCulture);

    public static string TestPrefix(string function) => function + " approved example ";

    public static Task<IReadOnlyList<ExampleFunction>> MakeAsync(CoreProgram program, CancellationToken cancellationToken) =>
        MakeAsync(program, entryFileOnly: false, cancellationToken);

    public static async Task<IReadOnlyList<ExampleFunction>> MakeAsync(CoreProgram program, bool entryFileOnly, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        var functions = new List<ExampleFunction>();
        var reach = new ForeignReach(program);
        foreach (CoreFunction function in GeneratedTests.Candidates(program).Where(f => !entryFileOnly || program.SourceAt(f.Span) == program.Source))
        {
            functions.Add(await ForAsync(program, function, reach, null, null, cancellationToken).ConfigureAwait(false));
        }

        return functions;
    }

    public static async Task<string?> RejectionResolvedAsync(
        CoreProgram program, string name, IReadOnlyList<string> inputs, string previous, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(inputs);
        CoreFunction? function = program.Functions.FirstOrDefault(f => f.Kind == CoreFunctionKind.Function
            && program.SourceAt(f.Span) == program.Source && program.NameInFile(f) == name);
        if (function is null)
        {
            return "the function is gone";
        }

        if (function.Parameters.Count != inputs.Count)
        {
            return "the function takes a different number of inputs";
        }

        ExampleFunction replay = await ForAsync(program, function, new ForeignReach(program), null, null,
            cancellationToken, inputs).ConfigureAwait(false);
        if (replay.Cases.Count == 0)
        {
            return replay.Reason.Length == 0 ? null : replay.Reason;
        }

        string current = replay.Cases[0].Result;
        return current == previous ? null : $"the result is now {current}";
    }

    public static async Task<string?> FailedSavedResultAsync(CoreProgram program, string name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        CoreFunction? test = program.Tests.FirstOrDefault(t => t.Name == name && program.SourceAt(t.Span) == program.Source);
        if (test is null || new ForeignReach(program).ReachesFromTest(test))
        {
            return null;
        }

        var limits = new CoreRunLimits { StepBudget = GeneratedTestOptions.DefaultStepBudget };
        CoreRunResult run = await CoreInterpreter.RunTestAsync(program, test.Name, TextWriter.Null, limits, cancellationToken)
            .ConfigureAwait(false);
        if (run.Outcome is CoreRunOutcome.Finished)
        {
            return null;
        }

        CoreCheck? check = test.Body.OfType<CoreCheck>().LastOrDefault(static c => c.Kind == CoreCheckKind.Assert);
        IReadOnlyList<CoreExpression>? operands = check?.Condition switch
        {
            CorePrimitive { Operation: CoreOperation.Equal } equal => equal.Arguments,
            CoreCall call when call.Function.StartsWith(CoreDataNames.EqualsPrefix, StringComparison.Ordinal) => call.Arguments,
            _ => null,
        };
        if (check is null || operands is not [var actual, var expectedValue])
        {
            return "the test stopped";
        }

        string expected = program.SourceAt(check.Span).Text.Substring(
            program.LocalOffset(expectedValue.Span.Start, check.Span), expectedValue.Span.Length);
        CoreFunction observation = test with
        {
            ReturnType = actual.Type,
            Body = [.. test.Body.TakeWhile(statement => !ReferenceEquals(statement, check)),
                new CoreJump(CoreJumpKind.Return, null, actual, check.Span)],
        };
        CoreProgram observed = program with { Tests = [.. program.Tests.Select(t => t == test ? observation : t)] };
        CoreRunResult result = await CoreInterpreter.RunTestAsync(observed, name, TextWriter.Null, limits, cancellationToken)
            .ConfigureAwait(false);
        if (result.Outcome != CoreRunOutcome.Finished)
        {
            return $"approved result {expected}, now the call stopped";
        }

        string? value = Source(result.Value, actual.Type, program);
        return value is null ? $"approved result {expected}, new result could not be shown"
            : $"approved result {expected}, now {value}";
    }

    internal static async Task<ExampleFunction> ForAsync(CoreProgram program, CoreFunction function, ForeignReach reach, WrongVersionRun? runInput, List<WrongVersionInput>? selected, CancellationToken cancellationToken, IReadOnlyList<string>? replayInputs = null)
    {
        string name = program.NameInFile(function);
        CoreFunction sourceFunction = function with { Name = name };
        string[] promises = [.. function.Promises.Concat(function.InheritedPromises).Select(static p => p.Text)];
        string contractIdentity = ContractIdentity(program, sourceFunction, function);
        ExampleFunction None(string reason) => new(name, promises, [], reason);

        if (Unsupported(program, function, reach) is { } why)
        {
            return None(replayInputs is null ? why : string.Empty);
        }

        var random = new SplitMix(unchecked(Seed ^ NameSeed(name)));
        var maker = new ValueMaker(program, random);
        var limits = new CoreRunLimits { StepBudget = GeneratedTestOptions.DefaultStepBudget };
        (CoreFunction Helper, bool Inherited)[] requires = [.. function.Promises.Concat(function.InheritedPromises)
            .Where(static p => p.Kind == CorePromiseKind.Requires)
            .Select(p => (program.FindFunction(p.Helper)!, function.InheritedPromises.Contains(p)))];
        var cases = new List<ExampleCase>();
        int maxCases = replayInputs is null ? PerFunction : 1;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var results = new HashSet<string>(StringComparer.Ordinal);
        for (int attempt = 0; attempt < MostAttempts && cases.Count < maxCases; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int size = 1 + (attempt % LargestSize);
            Generated[] inputs;
            try
            {
                inputs = [.. function.Parameters.Select(p => maker.Make(p.Type, size, p.RangeShape ?? (p.RangeType is { } rangeName ? new CoreRangeShape(rangeName, []) : null)))];
            }
            catch (CannotGenerateException cannot)
            {
                return None(replayInputs is null ? cannot.Message : string.Empty);
            }

            if (inputs.Any(static i => i.Text.Length > LongestValue)
                || replayInputs is not null && !inputs.Select(static i => i.Text).SequenceEqual(replayInputs, StringComparer.Ordinal))
            {
                continue;
            }

            (IReadOnlyList<string> setup, string call) = SavedTest.CallOf(sourceFunction, inputs, program);
            if (!seen.Add(call))
            {
                continue;
            }

            object[] values = [.. inputs.Select(static i => i.Value!)];
            if (!await RangeInputs.MeetsAsync(program, function, values, limits, runInput, cancellationToken).ConfigureAwait(false)
                || !await KeeperInputs.MeetAsync(program, values, limits, cancellationToken).ConfigureAwait(false)
                || !await MeetsAsync(program, requires, values, limits, runInput, cancellationToken).ConfigureAwait(false))
            {
                if (replayInputs is not null)
                {
                    return None("the input no longer meets the requirements");
                }

                continue;
            }

            CoreRunResult run = runInput is not null
                ? await runInput(program, function.Name, KeeperInputs.CopyAll(values), false, cancellationToken).ConfigureAwait(false)
                : await CoreInterpreter
                .CallAsync(program, function.Name, KeeperInputs.CopyAll(values), TextWriter.Null, limits, cancellationToken)
                .ConfigureAwait(false);
            if (run.Outcome != CoreRunOutcome.Finished || Source(run.Value, function.ReturnType, program) is not { } result || replayInputs is null && result.Length > LongestValue)
            {
                if (replayInputs is not null)
                {
                    return None(run.Outcome == CoreRunOutcome.Stopped ? "the call now stops on that input" : string.Empty);
                }

                continue;
            }

            if (attempt < MostAttempts / 2 && !results.Add(result))
            {
                continue;
            }

            GeneratedInput[] shown = [.. function.Parameters.Select((p, i) => new GeneratedInput(ShownName(sourceFunction, p), inputs[i].Text))];
            string fingerprint = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
                contractIdentity + "\n" + string.Join(", ", shown.Select(static i => i.Name + " = " + i.Text)) + "\n" + result)))[..4];
            string id = name + "-" + (cases.Count + 1).ToString(CultureInfo.InvariantCulture) + "-" + fingerprint;
            cases.Add(new ExampleCase(id, name, shown, setup, call, result)
            {
                TestResult = Source(run.Value, function.ReturnType, program, program.ModuleAt(function.Span)?.Name) ?? result,
            });
            selected?.Add(new WrongVersionInput(values, shown));
        }

        return cases.Count == 0
            ? None(replayInputs is null ? "no short input that meets its requires lines gave a result that can be shown" : string.Empty)
            : new ExampleFunction(name, promises, cases, string.Empty);
    }

    private static string? Unsupported(CoreProgram program, CoreFunction function, ForeignReach reach)
    {
        if (function.TypeParameters.Count > 0 || function.Parameters.Any(static p => p.Type.HoldsTypeParameter))
        {
            return "it works for any type, and inputs for a type parameter are not generated yet";
        }

        if (reach.UsesDatabase(function.Name))
        {
            return DatabaseUse.NotRun;
        }

        if (function.IsAsync)
        {
            return "it is an async fn, and examples for async functions are not built yet";
        }

        if (function.ReturnType == CoreType.Nothing)
        {
            return "it gives back nothing, so there is no result to confirm";
        }

        if (function.Parameters.Any(static p => p.Kind == CoreLocalKind.MutParameter))
        {
            return "it changes a value it is given, and examples that show a change are not built yet";
        }

        if (reach.Reaches(function.Name))
        {
            return reach.Why(function.Name);
        }

        if (function.GivesSecret)
        {
            return "its result holds a Secret, which is never shown or compared with ==";
        }

        if (ResultUnsupported(function.ReturnType, program) is { } result)
        {
            return result;
        }

        foreach (CoreLocal parameter in function.Parameters)
        {
            if (ValueMaker.Unsupported(parameter.Type, program) is { } why)
            {
                return why;
            }
        }

        return null;
    }

    private static string? ResultUnsupported(CoreType type, CoreProgram program) =>
        type.IsData && program.FindDataType(type.Name) is { Origin: CoreDataOrigin.ForeignError }
            ? "a ForeignError comes only from .NET, so it is not shown in examples"
            : ValueMaker.IsDatabaseError(type, program) ? "a DbError comes only from a database, so it is not shown in examples"
            : null;

    internal static async Task<bool> MeetsAsync(CoreProgram program, (CoreFunction Helper, bool Inherited)[] requires, object[] values, CoreRunLimits limits, WrongVersionRun? run, CancellationToken cancellationToken)
    {
        foreach ((CoreFunction helper, bool inherited) in requires)
        {
            object[] checkValues = inherited ? values[1..] : values;
            CoreRunResult check = run is not null
                ? await run(program, helper.Name, checkValues, false, cancellationToken).ConfigureAwait(false)
                : await CoreInterpreter
                .CallAsync(program, helper.Name, checkValues, TextWriter.Null, limits, cancellationToken)
                .ConfigureAwait(false);
            if (check.Outcome != CoreRunOutcome.Finished || check.Value is not true)
            {
                return false;
            }
        }

        return true;
    }

    public static string? Source(object? value, CoreType type, CoreProgram program) =>
        Source(value, type, program, null);

    private static string? Source(object? value, CoreType type, CoreProgram program, string? module)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(program);
        return value is null ? null : type.Kind switch
        {
            CoreTypeKind.IntType when value is long number => AgniText.OfInt(number),
            CoreTypeKind.FloatType when value is double number && double.IsFinite(number) => AgniText.OfFloat(number),
            CoreTypeKind.Bool when value is bool flag => AgniText.OfBool(flag),
            CoreTypeKind.Byte when value is byte small => AgniText.OfByte(small),
            CoreTypeKind.Text when value is string text => DataText.Quote(text),
            CoreTypeKind.List when value is ImmutableList<object?> items => ListSource(items, type.Arguments[0], program, module),
            CoreTypeKind.Set when CoreValues.SetItems(value) is { } members && ListSource(members, type.Arguments[0], program, module) is { } list
                => "Set(" + list + ")",
            CoreTypeKind.Map when CoreValues.MapEntries(value) is { } entries => MapSource(entries, type, program, module),
            CoreTypeKind.Record or CoreTypeKind.Choice when value is CoreDataValue data => DataSource(data, type, program, module),
            _ => null,
        };
    }

    private static string? MapSource(IReadOnlyList<KeyValuePair<object, object?>> entries, CoreType type, CoreProgram program, string? module)
    {
        var parts = new List<string>();
        foreach (KeyValuePair<object, object?> entry in entries)
        {
            if (Source(entry.Key, type.Arguments[0], program, module) is not { } key
                || Source(entry.Value, type.Arguments[1], program, module) is not { } value)
            {
                return null;
            }

            parts.Add(key + ": " + value);
        }

        return parts.Count == 0 ? "[:]" : "[" + string.Join(", ", parts) + "]";
    }

    private static string? ListSource(IReadOnlyList<object?> items, CoreType item, CoreProgram program, string? module)
    {
        var parts = new List<string>(items.Count);
        foreach (object? value in items)
        {
            if (Source(value, item, program, module) is not { } text)
            {
                return null;
            }

            parts.Add(text);
        }

        return "[" + string.Join(", ", parts) + "]";
    }

    private static string? DataSource(CoreDataValue value, CoreType type, CoreProgram program, string? module)
    {
        if (program.FindDataType(type.Name) is not { } data || data.Origin is CoreDataOrigin.ForeignError or CoreDataOrigin.Json || data.FindCase(value.Case) is not { } made)
        {
            return null;
        }

        var fields = new List<string>(made.Fields.Count);
        for (int i = 0; i < made.Fields.Count; i++)
        {
            if (Source(value.Fields[i], made.Fields[i].Type, program, module) is not { } text)
            {
                return null;
            }

            fields.Add(data.Origin is CoreDataOrigin.Option or CoreDataOrigin.Result ? text : made.Fields[i].Name + ": " + text);
        }

        string name = module is null ? made.Name : SavedTest.CaseName(data, made, module);
        return fields.Count == 0 && (data.IsChoice || data.Origin != CoreDataOrigin.Declared) ? name : name + "(" + string.Join(", ", fields) + ")";
    }

    internal static string ShownName(CoreFunction function, CoreLocal parameter) =>
        string.Equals(parameter.Name, SavedTest.SelfName, StringComparison.Ordinal) ? SavedTest.ReceiverName(function) : parameter.Name;

    private static string ContractIdentity(CoreProgram program, CoreFunction sourceFunction, CoreFunction function)
    {
        var text = new StringBuilder(sourceFunction.Name);
        foreach (CoreLocal parameter in function.Parameters)
        {
            text.Append('\n').Append(parameter.Kind).Append(':').Append(ShownName(sourceFunction, parameter))
                .Append(':').Append(parameter.RangeType ?? parameter.Type.Name);
            AppendRangeShape(text, parameter.RangeShape);
        }

        text.Append("\n->").Append(function.ReturnRange ?? function.ReturnType.Name);
        foreach (CorePromise promise in function.Promises)
        {
            text.Append('\n').Append(promise.Kind).Append(':').Append(promise.Text);
        }

        foreach (CorePromise inherited in function.InheritedPromises)
        {
            text.Append("\ninherited:").Append(inherited.Kind).Append(':').Append(inherited.Text);
        }

        foreach (CoreRangeType range in program.RangeTypes)
        {
            text.Append("\nrange:").Append(range.Name).Append(':').Append(range.Parent ?? range.Base.Name).Append(':').Append(range.Rule);
        }

        return text.ToString();
    }

    private static void AppendRangeShape(StringBuilder text, CoreRangeShape? shape)
    {
        if (shape is null)
        {
            return;
        }

        text.Append('[').Append(shape.Range ?? string.Empty);
        foreach (CoreRangeShape? child in shape.Arguments)
        {
            text.Append(',');
            AppendRangeShape(text, child);
        }

        text.Append(']');
    }

    internal static ulong NameSeed(string name)
    {
        ulong hash = 14695981039346656037UL;
        foreach (char c in name)
        {
            hash = unchecked((hash ^ c) * 1099511628211UL);
        }

        return hash;
    }
}
