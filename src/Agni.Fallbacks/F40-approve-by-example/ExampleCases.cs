using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Agni.Core;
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

            body.Append("    assert ").Append(Call).Append(" == ").Append(Result).Append('\n');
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

    internal static async Task<ExampleFunction> ForAsync(CoreProgram program, CoreFunction function, ForeignReach reach, WrongVersionRun? runInput, List<WrongVersionInput>? selected, CancellationToken cancellationToken)
    {
        string name = program.NameInFile(function);
        CoreFunction sourceFunction = function with { Name = name };
        string[] promises = [.. function.Promises.Concat(function.InheritedPromises).Select(static p => p.Text)];
        string contractIdentity = ContractIdentity(program, sourceFunction, function);
        ExampleFunction None(string reason) => new(name, promises, [], reason);

        if (Unsupported(program, function, reach) is { } why)
        {
            return None(why);
        }

        var random = new SplitMix(unchecked(Seed ^ NameSeed(name)));
        var maker = new ValueMaker(program, random);
        var limits = new CoreRunLimits { StepBudget = GeneratedTestOptions.DefaultStepBudget };
        (CoreFunction Helper, bool Inherited)[] requires = [.. function.Promises.Concat(function.InheritedPromises)
            .Where(static p => p.Kind == CorePromiseKind.Requires)
            .Select(p => (program.FindFunction(p.Helper)!, function.InheritedPromises.Contains(p)))];
        var cases = new List<ExampleCase>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var results = new HashSet<string>(StringComparer.Ordinal);
        for (int attempt = 0; attempt < MostAttempts && cases.Count < PerFunction; attempt++)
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
                return None(cannot.Message);
            }

            if (inputs.Any(static i => i.Text.Length > LongestValue))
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
                continue;
            }

            CoreRunResult run = runInput is not null
                ? await runInput(program, function.Name, KeeperInputs.CopyAll(values), false, cancellationToken).ConfigureAwait(false)
                : await CoreInterpreter
                .CallAsync(program, function.Name, KeeperInputs.CopyAll(values), TextWriter.Null, limits, cancellationToken)
                .ConfigureAwait(false);
            if (run.Outcome != CoreRunOutcome.Finished || Source(run.Value, function.ReturnType, program) is not { } result || result.Length > LongestValue)
            {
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
            cases.Add(new ExampleCase(id, name, shown, setup, call, result));
            selected?.Add(new WrongVersionInput(values, shown));
        }

        return cases.Count == 0
            ? None("no short input that meets its requires lines gave a result that can be shown")
            : new ExampleFunction(name, promises, cases, string.Empty);
    }

    private static string? Unsupported(CoreProgram program, CoreFunction function, ForeignReach reach)
    {
        if (function.TypeParameters.Count > 0 || function.Parameters.Any(static p => p.Type.HoldsTypeParameter))
        {
            return "it works for any type, and inputs for a type parameter are not generated yet";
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
            return "it calls .NET, directly or through another function, and such a call may change things outside the program";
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

    public static string? Source(object? value, CoreType type, CoreProgram program)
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
            CoreTypeKind.List when value is ImmutableList<object?> items => ListSource(items, type.Arguments[0], program),
            CoreTypeKind.Set when CoreValues.SetItems(value) is { } members && ListSource(members, type.Arguments[0], program) is { } list
                => "Set(" + list + ")",
            CoreTypeKind.Map when CoreValues.MapEntries(value) is { } entries => MapSource(entries, type, program),
            CoreTypeKind.Record or CoreTypeKind.Choice when value is CoreDataValue data => DataSource(data, type, program),
            _ => null,
        };
    }

    private static string? MapSource(IReadOnlyList<KeyValuePair<object, object?>> entries, CoreType type, CoreProgram program)
    {
        var parts = new List<string>();
        foreach (KeyValuePair<object, object?> entry in entries)
        {
            if (Source(entry.Key, type.Arguments[0], program) is not { } key
                || Source(entry.Value, type.Arguments[1], program) is not { } value)
            {
                return null;
            }

            parts.Add(key + ": " + value);
        }

        return parts.Count == 0 ? "[:]" : "[" + string.Join(", ", parts) + "]";
    }

    private static string? ListSource(IReadOnlyList<object?> items, CoreType item, CoreProgram program)
    {
        var parts = new List<string>(items.Count);
        foreach (object? value in items)
        {
            if (Source(value, item, program) is not { } text)
            {
                return null;
            }

            parts.Add(text);
        }

        return "[" + string.Join(", ", parts) + "]";
    }

    private static string? DataSource(CoreDataValue value, CoreType type, CoreProgram program)
    {
        if (program.FindDataType(type.Name) is not { } data || data.Origin == CoreDataOrigin.ForeignError || data.FindCase(value.Case) is not { } made)
        {
            return null;
        }

        var fields = new List<string>(made.Fields.Count);
        for (int i = 0; i < made.Fields.Count; i++)
        {
            if (Source(value.Fields[i], made.Fields[i].Type, program) is not { } text)
            {
                return null;
            }

            fields.Add(data.Origin is CoreDataOrigin.Option or CoreDataOrigin.Result ? text : made.Fields[i].Name + ": " + text);
        }

        return fields.Count == 0 && (data.IsChoice || data.Origin != CoreDataOrigin.Declared) ? made.Name : made.Name + "(" + string.Join(", ", fields) + ")";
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
