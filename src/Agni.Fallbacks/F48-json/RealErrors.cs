using System.Runtime.CompilerServices;
using System.Text.Json;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Fallbacks;

internal sealed class RealErrors
{
    private const int MostReaders = 20;

    private const int MostErrors = 300;

    private const int MostNames = 20;

    private const string Missing = " is missing";

    private const string OneOf = "must be one of ";

    private static readonly ConditionalWeakTable<CoreProgram, RealErrors> Known = [];

    private static readonly CoreRunLimits Limits = new() { StepBudget = 200_000 };

    private static readonly CoreDataType Problem = Described(JsonTypes.ProblemName, new(JsonTypes.PlaceField, CoreType.Text), new(JsonTypes.MessageField, CoreType.Text));

    private static readonly CoreDataType Error = Described(JsonTypes.ErrorName, new(JsonTypes.KindField, CoreType.Text), new("problems", CoreType.ListOf(CoreBuiltInData.JsonProblemType)));

    private static RealErrors? _always;

    private readonly Dictionary<string, Generated> _errors = new(StringComparer.Ordinal);

    private readonly Dictionary<string, Generated> _problems = new(StringComparer.Ordinal);

    public IReadOnlyList<Generated> Errors => [.. _errors.Values];

    public IReadOnlyList<Generated> Problems => [.. _problems.Values];

    public IReadOnlyList<Generated> Of(CoreType type) => type.Name == JsonTypes.ProblemName ? Problems : Errors;

    public static bool IsOne(Generated value) => value.Data?.Origin == CoreDataOrigin.Json;

    public static int Count(Generated value) => IsOne(value) ? 1 : value.Parts.Sum(Count);

    public static bool Holds(Generated value) => IsOne(value) || value.Parts.Any(Holds);

    public static async Task<RealErrors> ForAsync(CoreProgram program, CancellationToken cancellationToken)
    {
        if (Known.TryGetValue(program, out RealErrors? known))
        {
            return known;
        }

        var errors = new RealErrors();
        if (JsonVersion.Refusal(Environment.Version) is not null)
        {
            return errors;
        }

        foreach (CoreFunction reader in program.Functions.Where(static f => f.Name.StartsWith(CoreJson.Prefix + "from$", StringComparison.Ordinal)).Take(MostReaders))
        {
            await errors.ReadAsync(program, reader.Name, cancellationToken).ConfigureAwait(false);
        }

        _always ??= await AlwaysAsync(cancellationToken).ConfigureAwait(false);
        foreach (Generated error in _always.Errors)
        {
            errors.Add(error);
        }

        Known.AddOrUpdate(program, errors);
        return errors;
    }

    public IEnumerable<Generated> Smaller(Generated value)
    {
        if (value.Data!.Name == JsonTypes.ProblemName)
        {
            return Problems.Count > 0 && Problems[0].Source != value.Source ? [Problems[0]] : [];
        }

        int count = value.Parts[1].Parts.Count;
        return _errors.Values.Where(one => one.Parts[1].Parts.Count < count)
            .OrderBy(one => one.Parts[0].Source == value.Parts[0].Source ? 0 : 1).ThenBy(static one => one.Parts[1].Parts.Count).Take(12);
    }

    public IEnumerable<Generated> Nearest(Generated value)
    {
        if (value.Data!.Name == JsonTypes.ProblemName)
        {
            return Problems.OrderBy(one => one.Source == value.Source ? 0 : 1).ThenBy(one => (one.Parts[0].Source == value.Parts[0].Source ? 0 : 1) + (one.Parts[1].Source == value.Parts[1].Source ? 0 : 1));
        }

        int count = value.Parts[1].Parts.Count;
        return Errors.OrderBy(one => one.Source == value.Source ? 0 : 1).ThenBy(one => one.Parts[0].Source == value.Parts[0].Source ? 0 : 1).ThenBy(one => Math.Abs(one.Parts[1].Parts.Count - count));
    }

    public IEnumerable<List<Generated>> InPlaceOf(List<Generated> made)
    {
        var places = new List<Generated>();
        made.ForEach(Visit);
        Generated[][] near = [.. places.Select(one => Nearest(one).ToArray())];
        if (near.Any(static one => one.Length == 0))
        {
            yield break;
        }

        int longest = near.Max(static one => one.Length);
        for (int i = 0; i < longest; i++)
        {
            yield return Put(place => near[place][i % near[place].Length]);
        }

        for (int moved = 0; places.Count > 1 && moved < places.Count; moved++)
        {
            for (int i = 1; i < near[moved].Length; i++)
            {
                yield return Put(place => near[place][place == moved ? i : 0]);
            }
        }

        void Visit(Generated value)
        {
            if (IsOne(value))
            {
                places.Add(value);
                return;
            }

            foreach (Generated part in value.Parts)
            {
                Visit(part);
            }
        }

        List<Generated> Put(Func<int, Generated> choose)
        {
            int next = 0;
            return [.. made.Select(Rebuilt)];

            Generated Rebuilt(Generated value)
            {
                if (IsOne(value))
                {
                    return choose(next++);
                }

                if (!Holds(value))
                {
                    return value;
                }

                Generated[] parts = [.. value.Parts.Select(Rebuilt)];
                return value.Type!.Kind switch
                {
                    CoreTypeKind.List => ValueMaker.OfList(value.Type, parts),
                    CoreTypeKind.Set => ValueMaker.OfSet(value.Type, parts),
                    CoreTypeKind.Map => ValueMaker.OfMap(value.Type, parts),
                    _ when value.Data is not { } => ValueMaker.OfKeeper(value.Type, value.Case!, parts),
                    _ => ValueMaker.OfData(value.Type, value.Data!, value.Case!, parts),
                };
            }
        }
    }

    private static async Task<RealErrors> AlwaysAsync(CancellationToken cancellationToken)
    {
        var errors = new RealErrors();
        CheckedFile file = Checker.Check(Parser.Parse(new SourceFile("errors.agni", RealErrorProgram.Source)));
        if (file.HasErrors)
        {
            return errors;
        }

        CoreProgram program = CoreLowering.Lower(file);
        foreach ((string function, object[] arguments) in RealErrorProgram.Calls())
        {
            await errors.CallAsync(program, function, arguments, cancellationToken).ConfigureAwait(false);
        }

        return errors;
    }

    private async Task ReadAsync(CoreProgram program, string reader, CancellationToken cancellationToken)
    {
        foreach (string text in new[] { "", "7", "\"x\"", "{}", "[]", "[{}]", "[7,{}]", "{\"other\":1}" })
        {
            Generated? error = await TextAsync(text).ConfigureAwait(false);
            if (text is "{}" or "[{}]" && error is not null)
            {
                string open = text == "{}" ? "{" : "[{";
                string close = text == "{}" ? "}" : "}]";
                string[] names = [.. Named(error, text == "{}" ? string.Empty : "[0].").Take(MostNames)];
                await FieldsAsync(names, open, close).ConfigureAwait(false);
            }
        }

        async Task FieldsAsync(string[] names, string open, string close)
        {
            if (names.Length == 0)
            {
                return;
            }

            for (int given = 1; given < names.Length; given++)
            {
                await TextAsync(open + Fields(names.Take(given), "true") + close).ConfigureAwait(false);
            }

            foreach (string value in new[] { "true", "7", "-9000000000000000000", "1.5", "\"x\"", "\"7\"", "[]", "[7,{}]", "{}", "{\"gift\":true}", "1e999" })
            {
                Generated? error = await TextAsync(open + Fields(names, value) + close).ConfigureAwait(false);
                foreach (Generated problem in error?.Parts[1].Parts ?? [])
                {
                    if (problem.Parts[1].Value is string message && message.StartsWith(OneOf, StringComparison.Ordinal) && names.Contains((string)problem.Parts[0].Value!))
                    {
                        foreach (string option in message[OneOf.Length..].Split(", ").Take(5))
                        {
                            await TextAsync(open + Fields(names, JsonText(option)) + close).ConfigureAwait(false);
                        }
                    }
                }
            }
        }

        async Task<Generated?> TextAsync(string text) => await CallAsync(program, reader, [text, 100L, false], cancellationToken).ConfigureAwait(false);
    }

    private static IEnumerable<string> Named(Generated error, string before) =>
        error.Parts[1].Parts.Where(problem => problem.Parts[1].Value is string message && Missing.EndsWith(message, StringComparison.Ordinal))
            .Select(static problem => (string)problem.Parts[0].Value!)
            .Where(place => place.StartsWith(before, StringComparison.Ordinal)).Select(place => place[before.Length..]);

    private static string Fields(IEnumerable<string> names, string value) => string.Join(",", names.Select(name => JsonText(name) + ":" + value));

    private static string JsonText(string text) => "\"" + JsonEncodedText.Encode(text) + "\"";

    private async Task<Generated?> CallAsync(CoreProgram program, string function, object[] arguments, CancellationToken cancellationToken)
    {
        if (_errors.Count >= MostErrors)
        {
            return null;
        }

        CoreRunResult run = await CoreInterpreter.CallAsync(program, function, arguments, TextWriter.Null, Limits, cancellationToken).ConfigureAwait(false);
        if (run is not { Outcome: CoreRunOutcome.Finished, Value: CoreDataValue { Case: BuiltInTypes.Err } failed } || failed.Fields[0] is not CoreDataValue error)
        {
            return null;
        }

        Generated[] problems = [.. ((IEnumerable<object?>)error.Fields[1]!).Cast<CoreDataValue>().Select(static problem =>
            ValueMaker.OfData(CoreBuiltInData.JsonProblemType, Problem, Problem.Cases[0], [ValueMaker.OfText((string)problem.Fields[0]!), ValueMaker.OfText((string)problem.Fields[1]!)]))];
        Generated made = ValueMaker.OfData(CoreBuiltInData.JsonErrorType, Error, Error.Cases[0],
            [ValueMaker.OfText((string)error.Fields[0]!), ValueMaker.OfList(Error.Cases[0].Fields[1].Type, problems)]);
        Add(made);
        return made;
    }

    private void Add(Generated error)
    {
        if (_errors.Count < MostErrors + 100 && _errors.TryAdd(error.Source, error))
        {
            foreach (Generated problem in error.Parts[1].Parts)
            {
                _problems.TryAdd(problem.Source, problem);
            }
        }
    }

    private static CoreDataType Described(string name, params CoreField[] fields) =>
        new(name, IsChoice: false, IsPublic: true, [new CoreCase(name, 0, fields)], default) { Origin = CoreDataOrigin.Json };
}
