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
        foreach (char c in type)
        {
            if (char.IsUpper(c) && name.Length > 0)
            {
                name.Append('_');
            }

            name.Append(char.ToLowerInvariant(c));
        }

        return name.Length == 0 ? "receiver" : name.ToString();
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
            string text = inputs[i].Text;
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

            switch (parameter.Kind)
            {
                case CoreLocalKind.MutParameter:
                    setup.Add("var " + parameter.Name + " = " + text);
                    arguments.Add("mut " + parameter.Name);
                    break;
                case CoreLocalKind.OwnedParameter:
                    setup.Add("var " + parameter.Name + " = " + text);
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
        var body = new StringBuilder();
        foreach (string line in report.Setup)
        {
            body.Append("    ").Append(line).Append('\n');
        }

        body.Append("    ").Append(report.GivesValue ? "let _ = " : string.Empty).Append(report.Call).Append('\n');
        return body.ToString();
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
