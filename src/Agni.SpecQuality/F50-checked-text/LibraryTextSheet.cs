using System.Globalization;
using System.Text;
using System.Text.Json;
using Agni.CheckedText;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.SpecQuality;

public sealed record SheetLibraryText(string Package, string Written, bool Changes, IReadOnlyList<string> Functions, TextSpan Span)
{
    public string UsedBy => Functions.Count == 0 ? "used in another file" : "used by " + string.Join(", ", Functions);
}

public static class LibraryTextSheet
{
    private static readonly ApprovalWords NoWords = new("checkedTexts", "checked text", "text", "reads something", "changes something");

    public static IReadOnlyList<SheetLibraryText> Collect(CheckedFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (file.CheckedTexts.Count == 0)
        {
            return [];
        }

        (string Name, TextSpan Span)[] owners = [.. Owners(file.Tree)];
        return [.. file.CheckedTexts.OrderBy(static use => use.Span.Start)
            .GroupBy(static use => (use.Package, use.Written, use.Changes))
            .Select(same => new SheetLibraryText(same.Key.Package, same.Key.Written, same.Key.Changes,
                [.. same.Select(use => OwnerOf(owners, use.Span)).Distinct(StringComparer.Ordinal)], same.First().Span))];
    }

    public static ApprovalWords WordsOf(string package) => ProjectLibrary.Find(package)?.Approval ?? NoWords;

    public static string? Caution(string package, string written) =>
        ProjectLibrary.Find(package)?.Caution(written) is { Length: > 0 } caution ? caution : null;

    public static string Does(string package, bool changes) => WordsOf(package) is var words && changes ? words.Changes : words.Reads;

    public static string Word(bool changes) => changes ? "change" : "read";

    public static bool? ChangesIn(string? word) => word switch
    {
        "read" => false,
        "change" => true,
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

    internal static void WriteText(StringBuilder text, IReadOnlyList<SheetLibraryText> written)
    {
        foreach (IGrouping<string, SheetLibraryText> library in written.GroupBy(static item => item.Package))
        {
            ApprovalWords words = WordsOf(library.Key);
            text.Append('\n').Append(char.ToUpperInvariant(words.Name[0])).Append(words.Name.AsSpan(1)).Append("s:\n");
            foreach (SheetLibraryText item in library)
            {
                text.Append("   ").Append(Shown(item.Written)).Append('\n');
                text.Append("     This ").Append(words.ShortName).Append(' ').Append(Does(item.Package, item.Changes)).Append(", ").Append(item.UsedBy).Append(".\n");
                if (Caution(item.Package, item.Written) is { } caution)
                {
                    text.Append("     ").Append(caution).Append('\n');
                }
            }
        }
    }

    internal static void Write(Utf8JsonWriter writer, IReadOnlyList<SheetLibraryText> written, bool forBaseline)
    {
        foreach (IGrouping<string, SheetLibraryText> library in written.GroupBy(static item => item.Package))
        {
            writer.WriteStartArray(WordsOf(library.Key).Field);
            foreach (SheetLibraryText item in library.OrderBy(static c => c.Changes).ThenBy(static c => c.Written, StringComparer.Ordinal))
            {
                writer.WriteStartObject();
                writer.WriteString("use", Word(item.Changes));
                writer.WriteString("command", item.Written);
                if (!forBaseline)
                {
                    writer.WriteStartArray("functions");
                    foreach (string function in item.Functions)
                    {
                        writer.WriteStringValue(function);
                    }

                    writer.WriteEndArray();
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }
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
