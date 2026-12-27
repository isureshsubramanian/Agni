using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Agni.Core;
using Agni.Obligations;

namespace Agni.Fallbacks;

public static class SavedTest
{
    public const string SelfName = "$self";

    public static string ReceiverName(CoreFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        string type = function.Name[..Math.Max(0, function.Name.IndexOf('.', StringComparison.Ordinal))];
        var name = new StringBuilder();
        for (int i = 0; i < type.Length; i++)
        {
            char c = type[i];
            if (char.IsUpper(c) && name.Length > 0
                && (!char.IsUpper(type[i - 1]) || (i + 1 < type.Length && char.IsLower(type[i + 1]))))
            {
                name.Append('_');
            }

            name.Append(char.ToLowerInvariant(c));
        }

        string receiver = name.Length == 0 ? "receiver" : name.ToString();
        return Agni.Syntax.TokenFacts.ReservedWords.Contains(receiver, StringComparer.Ordinal)
            || Agni.Syntax.TokenFacts.BuiltInNames.Contains(receiver, StringComparer.Ordinal)
            ? receiver + "_value" : receiver;
    }

    internal static (IReadOnlyList<string> Setup, string Call) CallOf(CoreFunction function, Generated[] inputs) => CallOf(function, inputs, null);

    internal static (IReadOnlyList<string> Setup, string Call) CallOf(CoreFunction function, Generated[] inputs, CoreProgram? program)
    {
        inputs = program is null ? inputs : Written(program, function, inputs);
        var setup = new List<string>();
        var arguments = new List<string>();
        string? receiver = null;
        string? visited = null;
        for (int i = 0; i < function.Parameters.Count; i++)
        {
            CoreLocal parameter = function.Parameters[i];
            string text = inputs[i].Source;
            if (string.Equals(parameter.Name, SelfName, StringComparison.Ordinal))
            {
                if (program is not null && KeeperInputs.IsKeeperFunction(program, function))
                {
                    visited = ReceiverName(function);
                    setup.Add("let " + visited + " = " + text);
                    receiver = (KeeperInputs.ChangesKeeper(program, function) ? "mut " : string.Empty) + visited;
                }
                else if (parameter.Kind == CoreLocalKind.MutParameter)
                {
                    string name = ReceiverName(function);
                    setup.Add("var " + name + " = " + text);
                    receiver = "mut " + name;
                }
                else
                {
                    receiver = text;
                }

                continue;
            }

            string binding = (inputs[i].Binding ?? BindingType(parameter, null, [])) is { Length: > 0 } type ? parameter.Name + ": " + type : parameter.Name;
            switch (parameter.Kind)
            {
                case CoreLocalKind.MutParameter:
                    setup.Add("var " + binding + " = " + text);
                    arguments.Add("mut " + parameter.Name);
                    break;
                case CoreLocalKind.OwnedParameter:
                    setup.Add("var " + binding + " = " + text);
                    arguments.Add("owned " + parameter.Name);
                    break;
                default:
                    arguments.Add(text);
                    break;
            }
        }

        string bare = function.Name[(function.Name.IndexOf('.', StringComparison.Ordinal) + 1)..];
        string call = bare + "(" + string.Join(", ", arguments) + ")";
        string full = receiver is null ? call : receiver + "." + call;
        string awaited = function.IsAsync ? "await " + full : full;
        return (setup, visited is null ? awaited : "with " + visited + " { " + awaited + " }");
    }

    internal static Generated[] Written(CoreProgram program, CoreFunction function, IReadOnlyList<Generated> inputs)
    {
        string? module = program.Modules is null ? null : program.ModuleAt(function.Span)?.Name;
        Dictionary<string, string> standIns = StandIns(program, function, inputs, module);
        return [.. inputs.Select((input, i) => input with
        {
            Source = program.Modules is null && !NeedsTypes(input) ? input.Source : SourceIn(program, module, input, standIns),
            Binding = BindingType(function.Parameters[i], module, standIns) ?? string.Empty,
        })];
    }

    private static Dictionary<string, string> StandIns(CoreProgram program, CoreFunction function, IReadOnlyList<Generated> inputs, string? module)
    {
        var chosen = new Dictionary<CoreType, CoreType>();
        for (int i = 0; i < function.Parameters.Count; i++)
        {
            Find(function.Parameters[i].Type, inputs[i]);
        }

        foreach (CoreType open in function.TypeParameters.Concat(function.Parameters.SelectMany(static p => TypeParameters(p.Type))))
        {
            if (!chosen.ContainsKey(open) && InputShapes.ConcreteTypes(open, program).FirstOrDefault() is { } first)
            {
                chosen.Add(open, first);
            }
        }

        return chosen.ToDictionary(static pair => KeyOf(pair.Key), pair => TypeSource(pair.Value, module), StringComparer.Ordinal);

        void Find(CoreType type, Generated input)
        {
            if (type.Kind == CoreTypeKind.TypeParameter)
            {
                if (input.Type is { } actual)
                {
                    chosen.TryAdd(type, actual);
                }

                return;
            }

            for (int i = 0; i < input.Parts.Count; i++)
            {
                if (type.IsComposite)
                {
                    Find(type.Arguments[i % type.Arguments.Count], input.Parts[i]);
                }
                else if (input.Case is { } made)
                {
                    Find(made.Fields[i].Type, input.Parts[i]);
                }
            }
        }
    }

    private static string KeyOf(CoreType parameter) => "$" + parameter.Position.ToString(CultureInfo.InvariantCulture) + parameter.Name;

    private static string TypeSource(CoreType type, string? module) =>
        type.IsData && !CoreBuiltInData.IsOption(type) && !CoreBuiltInData.IsResult(type)
            ? Owner(type.Name, module) + type.Name.Split('<', 2)[0].Split('.')[^1] + ArgumentSource(type.Name, module, [])
            : CollectionTypeSource(type, null);

    private static string ArgumentSource(string type, string? module, Dictionary<string, string> standIns)
    {
        int start = type.IndexOf('<', StringComparison.Ordinal);
        return start < 0 ? string.Empty : Regex.Replace(type[start..], @"[^<>,?()\s]+", part =>
            part.Value[0] == '$' && !part.Value.StartsWith(Agni.Semantics.PackageContractModule.ModuleMark, StringComparison.Ordinal) ? standIns.GetValueOrDefault(part.Value, CoreType.IntType.Name)
            : part.Value.Contains('.', StringComparison.Ordinal) ? Owner(part.Value, module) + part.Value.Split('.')[^1]
            : part.Value);
    }

    private static bool NeedsTypes(Generated value) =>
        MustNameTypes(value) || value.Parts.Any(NeedsTypes);

    private static bool MustNameTypes(Generated value) =>
        value.Data is { Origin: CoreDataOrigin.Declared, TypeArguments.Count: > 0 } data
            && (value.Parts.Any(HoldsEmpty) || !Regex.IsMatch(data.Name[data.Name.IndexOf('<', StringComparison.Ordinal)..], @"^([<>,\s]|\b(Int|Text|Bool|Float|List|Map|Set)\b)*$"));

    private static bool HoldsEmpty(Generated value) =>
        value.Parts.Count == 0
            ? value.Type is { Kind: CoreTypeKind.List or CoreTypeKind.Map or CoreTypeKind.Set } || value.Data is { TypeArguments.Count: > 0 }
            : value.Parts.Any(HoldsEmpty);

    private static string? BindingType(CoreLocal parameter, string? module, Dictionary<string, string> standIns)
    {
        if (parameter.RangeType is null && parameter.Type.Arguments.Count == 0
            && parameter.Type.Kind is CoreTypeKind.IntType or CoreTypeKind.FloatType or CoreTypeKind.Bool or CoreTypeKind.Text or CoreTypeKind.Record or CoreTypeKind.Choice)
        {
            return null;
        }

        if (!parameter.Type.HoldsTypeParameter)
        {
            return parameter.WrittenType
                ?? (parameter.Type.Kind is CoreTypeKind.Map or CoreTypeKind.Set ? CollectionTypeSource(parameter.Type, parameter.RangeShape) : null);
        }

        CoreType[] open = [.. TypeParameters(parameter.Type).Distinct()];
        return parameter.WrittenType is { } written && open.All(type => standIns.ContainsKey(KeyOf(type)))
            ? open.Aggregate(written, (text, type) => Regex.Replace(text, @"(?<![\w.])" + Regex.Escape(type.Name) + @"\b", _ => standIns[KeyOf(type)]))
            : null;
    }

    private static IEnumerable<CoreType> TypeParameters(CoreType type) =>
        type.Kind == CoreTypeKind.TypeParameter ? [type] : type.Arguments.SelectMany(TypeParameters);

    internal static string PartSource(CoreProgram program, CoreFunction function, Generated part) =>
        program.Modules is null ? part.Source : SourceIn(program, program.ModuleAt(function.Span)?.Name, part, []);

    private static string SourceIn(CoreProgram program, string? module, Generated value, Dictionary<string, string> standIns)
    {
        string[] parts = [.. value.Parts.Select(part => SourceIn(program, module, part, standIns))];
        if (value is { Data: { } data, Case: { } made })
        {
            string types = MustNameTypes(value)
                ? ArgumentSource(data.Name, module, standIns) : string.Empty;
            return ValueMaker.DataSource(data, made with { Name = CaseName(data, made, module) + types }, parts);
        }

        if (value is { Value: CoreKeeperValue keeper } && program.FindDataType(keeper.Type) is { Cases: [CoreCase fields, ..] })
        {
            return ValueMaker.DataSource(program.FindDataType(keeper.Type)!, fields with { Name = Owner(keeper.Type, module) + fields.Name }, parts);
        }

        return parts.Length == 0 ? value.Source : value.Type?.Kind switch
        {
            CoreTypeKind.List => "[" + string.Join(", ", parts) + "]",
            CoreTypeKind.Set => "Set([" + string.Join(", ", parts) + "])",
            CoreTypeKind.Map => "[" + string.Join(", ", parts.Chunk(2).Select(static entry => string.Join(": ", entry))) + "]",
            _ => value.Source,
        };
    }

    internal static string CaseName(CoreDataType data, CoreCase made, string? module) =>
        data.Origin == CoreDataOrigin.Declared ? Owner(data.Name, module) + made.Name : made.Name;

    private static string Owner(string type, string? module)
    {
        string name = type.Split('<', 2)[0];
        int dot = name.LastIndexOf('.');
        return dot < 0 || string.Equals(name[..dot], module, StringComparison.Ordinal) ? string.Empty : Agni.Semantics.PackageContractModule.WithoutMark(name[..(dot + 1)]);
    }

    private static string CollectionTypeSource(CoreType type, CoreRangeShape? shape)
    {
        if (shape?.Range is { } range)
        {
            return range;
        }

        string Argument(int i) => CollectionTypeSource(type.Arguments[i], shape?.Argument(i));
        return type.Kind switch
        {
            CoreTypeKind.List => "List<" + Argument(0) + ">",
            CoreTypeKind.Set => "Set<" + Argument(0) + ">",
            CoreTypeKind.Map => "Map<" + Argument(0) + ", " + Argument(1) + ">",
            _ when CoreBuiltInData.IsOption(type) => Argument(0) + "?",
            _ when CoreBuiltInData.IsResult(type) => "Result<" + Argument(0) + ", " + Argument(1) + ">",
            _ => type.Name,
        };
    }

    public static string Body(CoreFunction function, IReadOnlyList<CounterexampleInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(inputs);
        (IReadOnlyList<string> setup, string call) = CallOf(function, [.. inputs.Select(static input => new Generated(null, input.Source) { Binding = input.Binding })]);
        string run = function.IsSequence ? "for _ in " + call + " {}"
            : function.ReturnType != CoreType.Nothing ? "let _ = " + call : call;
        return string.Concat(setup.Select(static line => "    " + line + "\n")) + "    " + run + "\n";
    }

    public static string Body(GeneratedFunctionReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.TwinBody is { } twin)
        {
            return twin;
        }

        var body = new StringBuilder();
        foreach (string line in report.Setup)
        {
            body.Append("    ").Append(line).Append('\n');
        }

        body.Append("    ").Append(report.GivesValue ? "let _ = " : string.Empty).Append(report.Call).Append('\n');
        return body.ToString();
    }

    internal static string TwinBody(CoreProgram program, CoreFunction fast, CoreFunction simple, Generated[] inputs, string message)
    {
        var taken = new HashSet<string>(program.Modules?.Positions.Select(static module => module.IsPackage
            ? Agni.Semantics.PackageContractModule.WithoutMark(module.Name) : module.Name) ?? [], StringComparer.Ordinal);

        string Local(string first)
        {
            string name = first;
            for (int suffix = 2; !taken.Add(name); suffix++)
            {
                name = first + "_" + suffix.ToString(CultureInfo.InvariantCulture);
            }

            return name;
        }

        CoreFunction LocalsFor(CoreFunction function, string prefix) => function with
        {
            Name = program.NameInFile(function),
            Parameters = [.. function.Parameters.Select((p, i) => p with { Name = Local(prefix + p.Name), WrittenType = fast.Parameters[i].WrittenType })],
        };

        inputs = Written(program, fast, inputs);

        CoreFunction fastCall = LocalsFor(fast, "fast_input_");
        CoreFunction simpleCall = LocalsFor(simple, "simple_input_");
        var (fastSetup, runFast) = CallOf(fastCall, inputs);
        var (simpleSetup, runSimple) = CallOf(simpleCall, inputs);
        runSimple = simple.Name[..(simple.Name.IndexOf('.', StringComparison.Ordinal) + 1)] + runSimple;
        if (fast.IsSequence)
        {
            runFast += ".to_list()";
            runSimple += ".to_list()";
        }

        var lines = new List<string>(fastSetup.Concat(simpleSetup));
        bool givesValue = fast.ReturnType != CoreType.Nothing;
        string fastAnswer = Local("fast_answer");
        string simpleAnswer = Local("simple_answer");
        string fastLine = givesValue ? "let " + fastAnswer + " = " + runFast : runFast;
        string simpleLine = givesValue ? "let " + simpleAnswer + " = " + runSimple : runSimple;
        if (message.StartsWith(simple.Name + " stopped:", StringComparison.Ordinal))
        {
            lines.Add(simpleLine);
            lines.Add(fastLine);
        }
        else
        {
            lines.Add(fastLine);
            lines.Add(simpleLine);
        }

        if (givesValue)
        {
            lines.Add(TwinAssert(program, fast.ReturnType, fastAnswer, simpleAnswer));
        }

        lines.AddRange(fastCall.Parameters.Zip(simpleCall.Parameters)
            .Where(static pair => pair.First.Kind == CoreLocalKind.MutParameter)
            .Select(pair => TwinAssert(program, pair.First.Type, pair.First.Name, pair.Second.Name)));
        return string.Concat(lines.Select(static line => "    " + line + "\n"));
    }

    internal static string? TwinSaveProblem(CoreProgram program, CoreFunction function)
    {
        CoreType result = function.IsSequence ? function.ReturnType.Arguments[0] : function.ReturnType;
        return NeedsCollectionComparison(result) || function.Parameters.Any(p => p.Kind == CoreLocalKind.MutParameter && NeedsCollectionComparison(p.Type))
            ? "the generated comparison ignores map and set order and uses twin Float equality, which a saved assertion cannot reproduce"
            : null;

        bool NeedsCollectionComparison(CoreType type) =>
            !TwinReplay.SupportsEquality(program, type) && TwinPromises.MayHoldDecimals(program, type);
    }

    private static string TwinAssert(CoreProgram program, CoreType type, string fast, string simple) =>
        TwinPromises.MayHoldDecimals(program, type)
            ? "assert \"{" + fast + "}\" == \"{" + simple + "}\""
            : "assert " + fast + " == " + simple;

    public static string Name(GeneratedFunctionReport report, IReadOnlyCollection<string> taken)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(taken);
        string first = report.Name + " generated failing input";
        string name = first;
        for (int n = 2; taken.Contains(name); n++)
        {
            name = first + " " + n.ToString(CultureInfo.InvariantCulture);
        }

        return name;
    }

    public static string Append(string source, string name, string body)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(body);
        string kept = source.TrimEnd(' ', '\t', '\r', '\n');
        string separator = kept.Length == 0 ? string.Empty : "\n\n";
        return kept + separator + "test " + Runtime.DataText.Quote(name) + " {\n" + body + "}\n";
    }
}
