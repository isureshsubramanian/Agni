using System.Globalization;
using System.Text;
using Agni.Core;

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

            string binding = parameter.Type.Kind is CoreTypeKind.Map or CoreTypeKind.Set && !parameter.Type.HoldsTypeParameter
                ? parameter.Name + ": " + (parameter.WrittenType ?? CollectionTypeSource(parameter.Type, parameter.RangeShape))
                : parameter.Name;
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

    public static string Body(CoreFunction function, IReadOnlyList<string> inputs)
    {
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(inputs);
        (IReadOnlyList<string> setup, string call) = CallOf(function, [.. inputs.Select(static text => new Generated(null, text))]);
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
        CoreFunction LocalsFor(CoreFunction function, string prefix) => function with
        {
            Name = program.NameInFile(function),
            Parameters = [.. function.Parameters.Select(p => p with { Name = prefix + p.Name })],
        };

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
        string fastLine = givesValue ? "let fast_answer = " + runFast : runFast;
        string simpleLine = givesValue ? "let simple_answer = " + runSimple : runSimple;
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
            lines.Add("assert fast_answer == simple_answer");
        }

        lines.AddRange(fastCall.Parameters.Zip(simpleCall.Parameters)
            .Where(static pair => pair.First.Kind == CoreLocalKind.MutParameter)
            .Select(static pair => "assert " + pair.First.Name + " == " + pair.Second.Name));
        return string.Concat(lines.Select(static line => "    " + line + "\n"));
    }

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
