using System.Text.Json;
using Agni.Diagnostics;
using Agni.SpecQuality;
using Agni.Syntax;

namespace Agni.Cli;

public static class SpecReport
{
    public static (string Code, Severity Severity, string Title) RuleFor(string kind) => kind switch
    {
        "impossible-requires" => ("AGNI3442", Severity.Error, "Impossible requires"),
        "says-nothing" => ("AGNI3443", Severity.Warning, "Promise says nothing"),
        "wrong-version" => ("AGNI3444", Severity.Warning, "Promise accepts a wrong version"),
        "case-gap" => ("AGNI3445", Severity.Warning, "Input case not covered by promise"),
        "field-gap" => ("AGNI3446", Severity.Warning, "Result part not covered by promise"),
        "read-back" => ("AGNI3447", Severity.Warning, "Promise reading differs from intent line"),
        "second-opinion" => ("AGNI3448", Severity.Warning, "Second opinion disagrees with promise"),
        "not-checked" => ("AGNI3449", Severity.Note, "Function specification not checked"),
        _ => ("AGNI3449", Severity.Warning, "Specification finding"),
    };

    public static void WriteFinding(Utf8JsonWriter writer, SpecFinding finding)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(finding);
        writer.WriteStartObject();
        writer.WriteString("id", finding.Id);
        writer.WriteString("function", finding.Function);
        writer.WriteString("kind", finding.Kind);
        writer.WriteString("message", finding.Message);
        if (finding.Suggestion is not null)
        {
            writer.WriteString("suggestion", finding.Suggestion);
        }
        else
        {
            writer.WriteNull("suggestion");
        }

        writer.WriteStartArray("inputs");
        foreach ((string name, string value) in finding.Inputs)
        {
            writer.WriteStartObject();
            writer.WriteString("name", name);
            writer.WriteString("value", value);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    public static IReadOnlyList<SarifEntry> ToSarifEntries(
        SyntaxTree tree,
        IEnumerable<Diagnostic> diagnostics,
        IEnumerable<SpecFinding> findings)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(diagnostics);
        ArgumentNullException.ThrowIfNull(findings);
        var entries = new List<SarifEntry>();
        foreach (Diagnostic diagnostic in diagnostics)
        {
            entries.Add(SarifEntry.FromDiagnostic(diagnostic));
        }

        Dictionary<string, FunctionSyntax> functions = CollectFunctions(tree);
        foreach (SpecFinding finding in findings)
        {
            (string code, Severity severity, string title) = RuleFor(finding.Kind);
            TextSpan span = FindSpan(functions, finding);
            LinePosition start = tree.File.GetPosition(Math.Min(span.Start, tree.File.Text.Length));
            string message = string.IsNullOrWhiteSpace(finding.Suggestion)
                || finding.Message.Contains(finding.Suggestion, StringComparison.Ordinal)
                ? finding.Message
                : finding.Message + " Suggestion: " + finding.Suggestion;
            entries.Add(new SarifEntry(code, severity, message, tree.File.Path, start.Line, start.Column, title));
        }

        return entries;
    }

    private static TextSpan FindSpan(Dictionary<string, FunctionSyntax> functions, SpecFinding finding)
    {
        if (!functions.TryGetValue(finding.Function, out FunctionSyntax function))
        {
            return new TextSpan(0, 0);
        }

        if (finding.Kind == "impossible-requires"
            && function.Promises.FirstOrDefault(static p => p.IsRequires) is { Node.Span: { Length: > 0 } reqSpan })
        {
            return reqSpan;
        }

        if (finding.Kind == "says-nothing"
            && function.Promises.FirstOrDefault(static p => !p.IsRequires) is { Node.Span: { Length: > 0 } ensSpan })
        {
            return ensSpan;
        }

        return function.Name.Span;
    }

    internal static Dictionary<string, FunctionSyntax> CollectFunctions(SyntaxTree tree)
    {
        var map = new Dictionary<string, FunctionSyntax>(StringComparer.Ordinal);
        foreach (SyntaxNode item in new FileSyntax(tree.Root).Items)
        {
            if (item.Kind == SyntaxKind.FunctionDeclaration)
            {
                var fn = new FunctionSyntax(item);
                map.TryAdd(tree.TextOf(fn.Name), fn);
            }
            else if (item.Kind is SyntaxKind.RecordDeclaration or SyntaxKind.ChoiceDeclaration or SyntaxKind.KeeperDeclaration)
            {
                SyntaxToken? typeToken = item.ChildTokens().FirstOrDefault(static t => t.Kind is TokenKind.Name or TokenKind.TypeName && !t.IsMissing);
                if (typeToken is null)
                {
                    continue;
                }

                string owner = tree.TextOf(typeToken);
                foreach (SyntaxNode member in item.ChildNodes().Concat(item.ChildNodes().SelectMany(static n => n.ChildNodes())))
                {
                    if (member.Kind == SyntaxKind.FunctionDeclaration)
                    {
                        var fn = new FunctionSyntax(member);
                        map.TryAdd(owner + "." + tree.TextOf(fn.Name), fn);
                    }
                }
            }
        }

        return map;
    }
}
