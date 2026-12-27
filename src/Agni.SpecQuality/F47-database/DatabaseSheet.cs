using System.Globalization;
using System.Text;
using System.Text.Json;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.SpecQuality;

public sealed record SheetDatabaseCommand(string Written, SqlUse Use, IReadOnlyList<string> Functions, TextSpan Span)
{
    public string UsedBy => Functions.Count == 0 ? "used in another file" : "used by " + string.Join(", ", Functions);
}

public static class DatabaseSheet
{
    public const string Field = "databaseCommands";

    public static IReadOnlyList<SheetDatabaseCommand> Commands(CheckedFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (file.DatabaseCommands.Count == 0)
        {
            return [];
        }

        (string Name, TextSpan Span)[] owners = [.. Owners(file.Tree)];
        return [.. file.DatabaseCommands.OrderBy(static use => use.Span.Start)
            .GroupBy(static use => (use.Written, use.Use))
            .Select(same => new SheetDatabaseCommand(same.Key.Written, same.Key.Use,
                [.. same.Select(use => OwnerOf(owners, use.Span)).Distinct(StringComparer.Ordinal)], same.First().Span))];
    }

    private static readonly string[] QueryRunningFunctions =
        ["query_to_xml", "query_to_xml_and_xmlschema", "ts_stat", "dblink", "dblink_exec"];

    public static string? Caution(string written)
    {
        ArgumentNullException.ThrowIfNull(written);
        foreach (string name in QueryRunningFunctions)
        {
            if (NamesFunction(written, name))
            {
                return $"Caution: it uses {name}, which runs its text value as a query, so the value decides what runs. Make sure only safe values reach it.";
            }
        }

        return null;
    }

    private static bool NamesFunction(string text, string name)
    {
        int at = 0;
        while ((at = text.IndexOf(name, at, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            int end = at + name.Length;
            bool whole = (at == 0 || !IsIdentifierChar(text[at - 1])) && (end >= text.Length || !IsIdentifierChar(text[end]));
            if (whole)
            {
                return true;
            }

            at = end;
        }

        return false;
    }

    private static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';

    public static string Does(SqlUse use) => use == SqlUse.Read ? "reads data" : "changes data";

    public static string Word(SqlUse use) => use == SqlUse.Read ? "read" : "change";

    public static SqlUse? UseOf(string? word) => word switch
    {
        "read" => SqlUse.Read,
        "change" => SqlUse.Change,
        _ => null,
    };

    public static string Shown(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var shown = new StringBuilder(text.Length);
        foreach (Rune rune in text.EnumerateRunes())
        {
            switch (rune.Value)
            {
                case '\n':
                    shown.Append("\\n");
                    break;
                case '\r':
                    shown.Append("\\r");
                    break;
                case '\t':
                    shown.Append("\\t");
                    break;
                case var value when value != ' ' && IsHidden(Rune.GetUnicodeCategory(rune)):
                    shown.Append(CultureInfo.InvariantCulture, $"\\u{{{value:X}}}");
                    break;
                default:
                    shown.Append(rune);
                    break;
            }
        }

        return shown.ToString();
    }

    private static bool IsHidden(UnicodeCategory category) => category is UnicodeCategory.Control or UnicodeCategory.Format
        or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.SpaceSeparator
        or UnicodeCategory.PrivateUse or UnicodeCategory.Surrogate or UnicodeCategory.OtherNotAssigned;

    internal static void WriteText(StringBuilder text, IReadOnlyList<SheetDatabaseCommand> commands)
    {
        if (commands.Count == 0)
        {
            return;
        }

        text.Append("\nDatabase commands:\n");
        foreach (SheetDatabaseCommand command in commands)
        {
            text.Append("   ").Append(Shown(command.Written)).Append('\n');
            text.Append("     This command ").Append(Does(command.Use)).Append(", ").Append(command.UsedBy).Append(".\n");
            if (Caution(command.Written) is { } caution)
            {
                text.Append("     ").Append(caution).Append('\n');
            }
        }
    }

    internal static void Write(Utf8JsonWriter writer, IReadOnlyList<SheetDatabaseCommand> commands, bool forBaseline)
    {
        if (commands.Count == 0)
        {
            return;
        }

        writer.WriteStartArray(Field);
        foreach (SheetDatabaseCommand command in commands.OrderBy(static c => c.Use).ThenBy(static c => c.Written, StringComparer.Ordinal))
        {
            writer.WriteStartObject();
            writer.WriteString("use", Word(command.Use));
            writer.WriteString("command", command.Written);
            if (!forBaseline)
            {
                writer.WriteStartArray("functions");
                foreach (string function in command.Functions)
                {
                    writer.WriteStringValue(function);
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static string OwnerOf((string Name, TextSpan Span)[] owners, TextSpan use) =>
        owners.Where(owner => owner.Span.Start <= use.Start && use.End <= owner.Span.End)
            .Select(static owner => owner.Name).FirstOrDefault() ?? "this file";

    private static IEnumerable<(string Name, TextSpan Span)> Owners(SyntaxTree tree)
    {
        foreach (SyntaxNode item in new FileSyntax(tree.Root).Items)
        {
            switch (item.Kind)
            {
                case SyntaxKind.FunctionDeclaration:
                    yield return (tree.TextOf(new FunctionSyntax(item).Name), item.Span);
                    break;
                case SyntaxKind.TestDeclaration:
                    string title = (new TestSyntax(item).Title as SyntaxNode)?.ChildTokens().FirstOrDefault()?.Token.TextValue ?? string.Empty;
                    yield return ($"the test \"{Shown(title)}\"", item.Span);
                    break;
                case SyntaxKind.RecordDeclaration or SyntaxKind.ChoiceDeclaration or SyntaxKind.KeeperDeclaration:
                    SyntaxToken? owner = item.ChildTokens().FirstOrDefault(static t => t.Kind is TokenKind.Name or TokenKind.TypeName && !t.IsMissing);
                    foreach (SyntaxNode member in item.ChildNodes().Concat(item.ChildNodes().SelectMany(static n => n.ChildNodes()))
                        .Where(static n => n.Kind == SyntaxKind.FunctionDeclaration))
                    {
                        string name = tree.TextOf(new FunctionSyntax(member).Name);
                        yield return (owner is null ? name : tree.TextOf(owner) + "." + name, member.Span);
                    }

                    break;
                default:
                    break;
            }
        }
    }
}
