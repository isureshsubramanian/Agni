using System.Globalization;
using System.Text;
using System.Text.Json;
using Agni.Syntax;

namespace Agni.SpecQuality;

public sealed record ReferenceFunction(LibraryFunction Function, IReadOnlyList<string> Readings);

public sealed record ReferenceInterface(LibraryInterface Interface, IReadOnlyList<ReferenceFunction> Members);

public sealed record LibraryReference(LibraryContract Contract, IReadOnlyList<ReferenceFunction> Functions, IReadOnlyList<ReferenceInterface> Interfaces)
{
    private static readonly string CommentStart = new('/', 2);

    public static LibraryReference Build(string library, IEnumerable<(SyntaxTree Tree, ContractSheet Sheet)> files,
        Func<LibraryContract, LibraryContract>? withImplementations = null)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(files);
        (SyntaxTree Tree, ContractSheet Sheet)[] ordered = [.. files.OrderBy(static f => f.Sheet.Path, StringComparer.Ordinal)];
        LibraryContract contract = LibraryContracts.Build(library, ordered);
        contract = withImplementations?.Invoke(contract) ?? contract;
        var interfaceVerdicts = contract.Interfaces.ToLookup(static i => i.Name, StringComparer.Ordinal);
        var functions = new List<ReferenceFunction>();
        var interfaces = new List<ReferenceInterface>();
        foreach ((SyntaxTree tree, ContractSheet sheet) in ordered)
        {
            LibraryContract single = LibraryContracts.Build(library, tree, sheet);
            int next = 0;
            foreach (LibraryFunction function in single.Functions)
            {
                while (next < sheet.Functions.Count && !Same(sheet.Functions[next], function))
                {
                    next++;
                }

                if (next == sheet.Functions.Count)
                {
                    throw new InvalidOperationException("The library contract lists a function the contract sheet does not have: " + function.Name);
                }

                functions.Add(Paired(function, sheet.Functions[next]));
                next++;
            }

            foreach (LibraryInterface iface in single.Interfaces)
            {
                SheetInterface source = sheet.Interfaces.First(i => string.Equals(i.Name, iface.Name, StringComparison.Ordinal));
                IReadOnlyList<LibraryFunction> members = interfaceVerdicts[iface.Name].ToArray() is [var covered]
                    ? covered.Members
                    : [.. iface.Members.Select(static member => member with
                    {
                        Verdict = Verdict.Guarded,
                        Promises = [.. member.Promises.Select(static p => p with { Verdict = Verdict.Guarded, Bound = null, Broken = null })],
                    })];
                interfaces.Add(new ReferenceInterface(iface, [.. members.Select((member, index) => Paired(member, source.Members[index]))]));
            }
        }

        if (functions.Count != contract.Functions.Count || interfaces.Count != contract.Interfaces.Count)
        {
            throw new InvalidOperationException("The library contract and the contract sheets disagree about what is pub.");
        }

        LibraryContract reference = contract with { Types = [.. contract.Types.Where(static t => t.Kind != "range")] };
        return new LibraryReference(reference, functions, interfaces);
    }

    private static bool Same(SheetFunction sheet, LibraryFunction function) =>
        string.Equals(sheet.Name, function.Name, StringComparison.Ordinal) && string.Equals(sheet.Header, function.Header, StringComparison.Ordinal);

    private static ReferenceFunction Paired(LibraryFunction function, SheetFunction sheet)
    {
        if (sheet.Promises.Count != function.Promises.Count)
        {
            throw new InvalidOperationException("The library contract and the contract sheet disagree about the promises of " + function.Name);
        }

        LibraryFunction display = function with
        {
            Promises = [.. function.Promises.Zip(sheet.Promises, static (promise, shown) => promise with { Text = shown.Text })],
        };
        return new ReferenceFunction(display, [.. sheet.Promises.Select(static p => p.Reading)]);
    }

    public static IReadOnlyList<string> IntentText(IReadOnlyList<string> intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        return [.. intent.Select(static line => line.StartsWith(CommentStart, StringComparison.Ordinal) ? line[CommentStart.Length..].Trim() : line.Trim())
            .Where(static line => line.Length > 0)];
    }

    public string Markdown()
    {
        var text = new StringBuilder();
        string library = Contract.Library;
        text.Append("# ").Append(Escape(library)).Append("\n\n");
        text.Append("The reference of ").Append(Escape(library))
            .Append(": what it makes public and what it promises. Each promise has its plain reading, the same one agni contracts shows, ")
            .Append("and its verdict from agni verify: Proved, Bounded, Tested or Guarded (not proved, only checked each time the program runs).\n");
        if (Functions.Count == 0 && Contract.Types.Count == 0 && Interfaces.Count == 0 && Contract.TypeRules.Count == 0 && Contract.KeeperRules.Count == 0)
        {
            text.Append("\nNothing here is pub.\n");
            return text.ToString();
        }

        if (Functions.Count > 0)
        {
            text.Append("\n## Functions\n");
            foreach (ReferenceFunction function in Functions)
            {
                text.Append("\n### ").Append(Escape(function.Function.Name)).Append('\n');
                Entry(text, function, withVerdicts: true);
            }
        }

        if (Contract.Types.Count > 0)
        {
            text.Append("\n## Records and choices\n");
            foreach (LibraryType type in Contract.Types)
            {
                text.Append("\n### ").Append(type.Kind).Append(' ').Append(Escape(type.Name)).Append("\n\n");
                Block(text, type.Header);
                if (type.Members.Count > 0)
                {
                    text.Append('\n').Append(type.Kind == "record" ? "Fields:" : "Cases:").Append("\n\n");
                    foreach (string member in type.Members)
                    {
                        text.Append("- ").Append(Code(member)).Append('\n');
                    }
                }

                string[] own = [.. OwnFunctions(type.Name)];
                if (own.Length > 0)
                {
                    text.Append("\nFunctions (listed under Functions): ").Append(string.Join(", ", own.Select(Code))).Append('\n');
                }
            }
        }

        if (Interfaces.Count > 0)
        {
            text.Append("\n## Interfaces\n");
            foreach (ReferenceInterface iface in Interfaces)
            {
                text.Append("\n### ").Append(Escape(iface.Interface.Name)).Append("\n\n");
                Block(text, iface.Interface.Header);
                foreach (ReferenceFunction member in iface.Members)
                {
                    text.Append("\n#### ").Append(Escape(member.Function.Name)).Append('\n');
                    Entry(text, member, withVerdicts: true);
                }
            }
        }

        if (Contract.TypeRules.Count > 0)
        {
            text.Append("\n## Type rules\n\n");
            foreach (LibraryRule rule in Contract.TypeRules)
            {
                Rule(text, rule);
            }
        }

        if (Contract.KeeperRules.Count > 0)
        {
            text.Append("\n## Keeper rules\n");
            foreach (IGrouping<string, LibraryRule> keeper in Contract.KeeperRules.GroupBy(static r => r.Name, StringComparer.Ordinal))
            {
                text.Append("\n### keeper ").Append(Escape(keeper.Key)).Append("\n\n");
                foreach (LibraryRule rule in keeper)
                {
                    Rule(text, rule);
                }
            }
        }

        return text.ToString();
    }

    private IEnumerable<string> OwnFunctions(string type) =>
        Functions.Select(static f => f.Function.Name).Where(name => name.StartsWith(type + ".", StringComparison.Ordinal));

    private static void Entry(StringBuilder text, ReferenceFunction entry, bool withVerdicts)
    {
        LibraryFunction function = entry.Function;
        text.Append('\n');
        Block(text, function.Header);
        IReadOnlyList<string> intent = IntentText(function.Intent);
        if (intent.Count > 0)
        {
            text.Append('\n');
            foreach (string line in intent)
            {
                text.Append(Escape(line)).Append('\n');
            }
        }

        if (withVerdicts)
        {
            text.Append("\nVerdict: ").Append(Verdicts.Name(function.Verdict)).Append('\n');
        }

        if (function.Promises.Count == 0)
        {
            text.Append("\nNo promises.\n");
            return;
        }

        text.Append("\nPromises:\n\n");
        for (int i = 0; i < function.Promises.Count; i++)
        {
            LibraryPromise promise = function.Promises[i];
            text.Append("- ").Append(Code(promise.Text));
            if (withVerdicts)
            {
                text.Append(" (").Append(Verdicts.Name(promise.Verdict)).Append(')');
            }

            text.Append('\n');
            text.Append("  Reading: ").Append(Escape(entry.Readings[i])).Append('\n');
            if (withVerdicts && promise.Bound is { } bound)
            {
                text.Append(CultureInfo.InvariantCulture,
                    $"  Bounded: no input breaks it while loops run at most {bound} times and recursive calls nest at most {bound} deep.\n");
            }

            if (withVerdicts && promise.Broken is { } broken)
            {
                text.Append("  Broken: fails when run as ").Append(Escape(broken)).Append('\n');
            }
        }
    }

    private static void Rule(StringBuilder text, LibraryRule rule)
    {
        text.Append("- ").Append(Code(rule.Text)).Append('\n');
        text.Append("  Reading: ").Append(Escape(rule.Reading)).Append('\n');
        if (rule.Uses.Count > 0)
        {
            text.Append("  Applies to: ").Append(Escape(string.Join("; ", rule.Uses))).Append('\n');
        }
    }

    private static void Block(StringBuilder text, string code)
    {
        string fence = new('`', Math.Max(3, LongestRun(code) + 1));
        text.Append(fence).Append("agni\n").Append(code).Append('\n').Append(fence).Append('\n');
    }

    private static string Code(string code)
    {
        string fence = new('`', LongestRun(code) + 1);
        bool pad = code.StartsWith('`') || code.EndsWith('`');
        return pad ? fence + " " + code + " " + fence : fence + code + fence;
    }

    private static int LongestRun(string text)
    {
        int longest = 0;
        int run = 0;
        foreach (char c in text)
        {
            run = c == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        return longest;
    }

    private static string Escape(string text)
    {
        var escaped = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c is '\\' or '`' or '*' or '_' or '[' or ']' or '<' or '>' or '#' or '|')
            {
                escaped.Append('\\');
            }

            escaped.Append(c is '\r' or '\n' ? ' ' : c);
        }

        return escaped.ToString();
    }

    public void Write(Utf8JsonWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteString("library", Contract.Library);
        writer.WriteStartArray("functions");
        foreach (ReferenceFunction function in Functions)
        {
            WriteEntry(writer, function, withVerdicts: true);
        }

        writer.WriteEndArray();
        writer.WriteStartArray("types");
        foreach (LibraryType type in Contract.Types)
        {
            writer.WriteStartObject();
            writer.WriteString("kind", type.Kind);
            writer.WriteString("name", type.Name);
            writer.WriteString("header", type.Header);
            Texts(writer, "members", type.Members);
            Texts(writer, "functions", [.. OwnFunctions(type.Name)]);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("interfaces");
        foreach (ReferenceInterface iface in Interfaces)
        {
            writer.WriteStartObject();
            writer.WriteString("name", iface.Interface.Name);
            writer.WriteString("header", iface.Interface.Header);
            writer.WriteStartArray("members");
            foreach (ReferenceFunction member in iface.Members)
            {
                WriteEntry(writer, member, withVerdicts: true);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        Rules(writer, "typeRules", Contract.TypeRules);
        Rules(writer, "keeperRules", Contract.KeeperRules);
    }

    private static void WriteEntry(Utf8JsonWriter writer, ReferenceFunction entry, bool withVerdicts)
    {
        LibraryFunction function = entry.Function;
        writer.WriteStartObject();
        writer.WriteString("name", function.Name);
        writer.WriteString("header", function.Header);
        Texts(writer, "intent", IntentText(function.Intent));
        if (withVerdicts)
        {
            writer.WriteString("verdict", Verdicts.Name(function.Verdict));
        }

        writer.WriteStartArray("promises");
        for (int i = 0; i < function.Promises.Count; i++)
        {
            LibraryPromise promise = function.Promises[i];
            writer.WriteStartObject();
            writer.WriteString("kind", promise.Kind);
            writer.WriteString("text", promise.Text);
            writer.WriteString("reading", entry.Readings[i]);
            if (withVerdicts)
            {
                writer.WriteString("verdict", Verdicts.Name(promise.Verdict));
                if (promise.Bound is { } bound)
                {
                    writer.WriteNumber("bound", bound);
                }

                if (promise.Broken is { } broken)
                {
                    writer.WriteString("broken", broken);
                }
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void Rules(Utf8JsonWriter writer, string field, IReadOnlyList<LibraryRule> rules)
    {
        writer.WriteStartArray(field);
        foreach (LibraryRule rule in rules)
        {
            writer.WriteStartObject();
            writer.WriteString("name", rule.Name);
            writer.WriteString("text", rule.Text);
            writer.WriteString("reading", rule.Reading);
            Texts(writer, "uses", rule.Uses);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void Texts(Utf8JsonWriter writer, string field, IReadOnlyList<string> texts)
    {
        writer.WriteStartArray(field);
        foreach (string text in texts)
        {
            writer.WriteStringValue(text);
        }

        writer.WriteEndArray();
    }
}
