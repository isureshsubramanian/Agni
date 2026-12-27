using System.Text;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.LanguageServer;

internal static class Describe
{
    private const int MostLines = 30;

    public static string Markdown(FileIndex index, Symbol symbol)
    {
        var text = new StringBuilder("```agni\n").Append(Code(index, symbol)).Append("\n```");
        if (index.DeclarationOf(symbol) is { } place && symbol is not (LocalSymbol or ParameterSymbol))
        {
            string[] comments = CommentsAbove(place.File, symbol.Declaration!.Span.Start);
            if (comments.Length > 0)
            {
                text.Append("\n\n").AppendJoin("  \n", comments.Select(Escaped));
            }

            if (!Places.Same(place.File.Path, index.Source.Path))
            {
                text.Append("\n\nIn ").Append(Escaped(Path.GetFileName(place.File.Path)));
            }
        }

        return text.ToString();
    }

    public static string Code(FileIndex index, Symbol symbol)
    {
        if (symbol is FieldSymbol field)
        {
            return field.Owner.Name + "." + field.Name + ": " + field.Type;
        }

        if (symbol is CaseSymbol made)
        {
            return made.Fields.Count == 0 ? made.Name : made.Name + "(" + string.Join(", ", made.Fields.Select(static f => f.Name + ": " + f.Type)) + ")";
        }

        if (symbol is ParameterSymbol parameter)
        {
            return Parameter(parameter);
        }

        if (symbol is LocalSymbol)
        {
            return (symbol.Kind == SymbolKind.VarVariable ? "var " : symbol.Kind == SymbolKind.LoopValue ? "for " : "let ") + symbol.Name + ": " + symbol.Type;
        }

        return symbol.Declaration is { } declaration && index.DeclarationOf(symbol) is { } place
            ? Written(place.File, declaration, wholeBody: symbol is not FunctionSymbol)
            : symbol is FunctionSymbol function ? Signature(function) : symbol.Name;
    }

    public static string LibraryOpen(HandleLibrary library, FunctionSymbol open) => Signature(open, library.Declaration.ModuleName + "." + library.Declaration.OpenName);

    public static string LibraryBlock(HandleLibrary library) =>
        "await " + library.Declaration.ModuleName + "." + library.Declaration.BlockName + " handle { ... }";

    public static string Signature(FunctionSymbol function, string? name = null)
    {
        string types = function.TypeParameters.Count == 0 ? string.Empty
            : "<" + string.Join(", ", function.TypeParameters.Select(static type => type.Limit is { Name.Length: > 0 } limit ? type.Name + ": " + limit.Name : type.Name)) + ">";
        string result = function.ReturnType.Kind == TypeKind.Nothing ? string.Empty : " -> " + function.ReturnType;
        return (function.IsAsync ? "async " : string.Empty) + (function.ChangesOwner ? "mut " : string.Empty)
            + "fn " + (name ?? function.Name) + types + "(" + string.Join(", ", function.Parameters.Select(Parameter)) + ")" + result;
    }

    private static string Parameter(ParameterSymbol parameter) =>
        parameter.Marker switch
        {
            ParameterMarker.Mut => "mut ",
            ParameterMarker.Owned => "owned ",
            _ => string.Empty,
        } + parameter.Name + ": " + parameter.Type;

    private static string Written(SourceFile file, SyntaxNode declaration, bool wholeBody)
    {
        int end = !wholeBody && declaration.ChildNode(SyntaxKind.Block) is { } body ? body.Span.Start : declaration.Span.End;
        int start = declaration.Span.Start;
        if (end > file.Text.Length || start >= end)
        {
            return string.Empty;
        }

        int indent = start - file.GetLineSpan(file.GetLine(start)).Start;
        string[] lines = file.Text[start..end].TrimEnd().ReplaceLineEndings("\n").Split('\n');
        IEnumerable<string> shown = lines.Take(MostLines).Select((line, i) => i == 0 ? line : Unindented(line, indent));
        return string.Join('\n', lines.Length > MostLines ? shown.Append("...") : shown);
    }

    private static string Unindented(string line, int indent)
    {
        int blank = line.Length - line.TrimStart(' ').Length;
        return line[Math.Min(indent, blank)..];
    }

    private static string[] CommentsAbove(SourceFile file, int offset)
    {
        var comments = new List<string>();
        for (int line = file.GetLine(offset) - 1; line >= 1; line--)
        {
            string text = file.GetLineText(line).Trim();
            if (!text.StartsWith("\u002F\u002F", StringComparison.Ordinal))
            {
                break;
            }

            comments.Insert(0, text[2..].Trim());
        }

        return [.. comments];
    }

    private static string Escaped(string text)
    {
        var escaped = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c is '\\' or '`' or '*' or '_' or '[' or ']' or '<' or '>' or '#' or '|' or '!')
            {
                escaped.Append('\\');
            }

            escaped.Append(c);
        }

        return escaped.ToString();
    }
}
