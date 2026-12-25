using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private readonly Dictionary<SyntaxNode, JsonCall> _jsonCalls = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SyntaxNode, AgniType> _wantedJson = new(ReferenceEqualityComparer.Instance);

    private static bool IsJsonTypeName(string name) => name is JsonTypes.ErrorName or JsonTypes.ProblemName;

    private void NoteWantedJson(SyntaxNode expression, AgniType expected)
    {
        SyntaxNode node = expression;
        AgniType wanted = expected;
        while (node.Kind == SyntaxKind.TryExpression && TreeReader.FirstExpression(node) is { } tried)
        {
            wanted = BuiltInTypes.ResultOf(wanted, BuiltInTypes.JsonError);
            node = TreeReader.Unwrap(tried);
        }

        if (node.Kind == SyntaxKind.CallExpression && node.ChildNodes().FirstOrDefault() is { Kind: SyntaxKind.NameExpression } callee
            && string.Equals(TextOf(callee), JsonFunctions.From.Name, StringComparison.Ordinal))
        {
            _wantedJson.TryAdd(node, wanted);
        }
    }

    private bool ReportJsonTypeMade(SyntaxToken token, SyntaxNode[] arguments)
    {
        string name = TextOf(token);
        if (token.Kind != TokenKind.TypeName || !IsJsonTypeName(name))
        {
            return false;
        }

        CheckArgumentsQuietly(arguments);
        Report(
            DiagnosticCodes.JsonErrorMade,
            token.Span,
            $"A {name} is made only by 'from_json' and 'to_json'. For a failure of your own, declare a record or a choice.");
        return true;
    }

    private void NoteJsonMark(FieldSymbol field, SyntaxNode node)
    {
        if (node.ChildNode(SyntaxKind.JsonMark) is not { } written)
        {
            ReportSameJsonName(field.NameSpan, field.JsonName, field.Owner.Fields.Where(f => f != field).Select(static f => ((Symbol)f, f.JsonName)), field.Owner.Name, "field");
            return;
        }

        var mark = new JsonMarkSyntax(written);
        field.HasJsonMark = true;
        field.JsonName = JsonNameOf(mark) ?? field.Name;
        ReportSameJsonName(mark.Name?.Span ?? field.NameSpan, field.JsonName, field.Owner.Fields.Where(f => f != field).Select(static f => ((Symbol)f, f.JsonName)), field.Owner.Name, "field");
        if (mark.AsText is not { } asText || field.Type.IsError)
        {
            return;
        }

        AgniType carried = field.Type.Kind == TypeKind.Option ? field.Type.Element! : field.Type;
        if (carried.Plain == AgniType.IntType)
        {
            field.IsJsonText = true;
            return;
        }

        Report(
            DiagnosticCodes.JsonAsTextWrong,
            asText.Span,
            $"'as text' is only for a whole number that travels in quotes: an Int, a type with a rule over Int, or such a type with '?'. The field '{field.Name}' is {WithShownArticle(field.Type)}. Remove 'as text'.");
    }

    private void NoteJsonMark(CaseSymbol made, SyntaxNode node)
    {
        SyntaxToken? name = null;
        if (node.ChildNode(SyntaxKind.JsonMark) is { } written)
        {
            var mark = new JsonMarkSyntax(written);
            name = mark.Name;
            made.HasJsonMark = true;
            made.JsonName = JsonNameOf(mark) ?? made.Name;
        }

        ReportSameJsonName(name?.Span ?? made.NameSpan, made.JsonName, made.Owner.Cases.Where(c => c != made).Select(static c => ((Symbol)c, c.JsonName)), made.Owner.Name, "case");
    }

    private string? JsonNameOf(JsonMarkSyntax mark)
    {
        if (mark.Name is not { } token)
        {
            return null;
        }

        string name = token.Token.TextValue ?? string.Empty;
        if (JsonFieldNames.CanBeWritten(name))
        {
            return name;
        }

        Report(
            DiagnosticCodes.JsonNameWrong,
            token.Span,
            name.Length == 0
                ? "A JSON name cannot be empty. Write the name used in JSON, as in 'json \"itemId\"'."
                : "This JSON name holds a character that JSON must not carry. Write the name with ordinary characters, as in 'json \"itemId\"'.");
        return null;
    }

    private void ReportSameJsonName(TextSpan at, string name, IEnumerable<(Symbol Symbol, string Name)> others, string owner, string what)
    {
        if (others.FirstOrDefault(o => string.Equals(o.Name, name, StringComparison.Ordinal)).Symbol is { } first)
        {
            Report(
                DiagnosticCodes.JsonNameWrong,
                at,
                $"Two {what}s of '{owner}' would have the name \"{name}\" in JSON: '{first.Name}' and this one. Give one of them another name with 'json \"...\"'.",
                [Related(first.NameSpan, "the first one is here")]);
        }
    }

    private AgniType CheckJsonCall(SyntaxNode call, FunctionSymbol function, SyntaxNode[] arguments, SyntaxToken token, AgniType? expected)
    {
        bool reads = ReferenceEquals(function, JsonFunctions.From);
        SyntaxNode[] options = reads ? [.. arguments.Where(static a => LabelOf(a) is not null).Where(a => TextOf(LabelOf(a)!) != function.Parameters[0].Name)] : [];
        SyntaxNode[] plain = [.. arguments.Where(a => !options.Contains(a))];
        if (plain.Length != 1 || TreeReader.FirstExpression(plain[0]) is not { } value)
        {
            CheckArgumentsQuietly(arguments);
            Report(
                DiagnosticCodes.WrongArgumentCount,
                (call.ChildNode(SyntaxKind.ArgumentList) ?? call).Span,
                reads
                    ? $"'from_json' takes one text and, if needed, 'most:' and 'ignore_unknown:', but this call gives {plain.Length} texts."
                    : $"'to_json' takes one value, but this call gives {plain.Length}.");
            return AgniType.Error;
        }

        CheckArgumentLabel(plain[0], function.Parameters[0], function);
        ReportJsonMarker(plain[0], function);
        AgniType given = CheckValue(value, reads ? AgniType.Text : null);
        (SyntaxNode? most, SyntaxNode? ignore) = CheckJsonOptions(options);
        if (!ReferenceEquals(plain[0], arguments[0]))
        {
            Report(DiagnosticCodes.JsonOptionWrong, plain[0].Span, "The text comes first, then 'most:' and 'ignore_unknown:', as in 'from_json(text, most: 10_000)'.");
        }

        if (reads)
        {
            ExpectType(AgniType.Text, given, value, "Parameter 'text' of 'from_json' is Text");
        }

        AgniType? type = reads ? WantedJson(token, expected) : given;
        if (type is null || type.IsError || (reads && given.IsError))
        {
            return AgniType.Error;
        }

        if (!reads && ReportSecretShown(value, type, "written as JSON"))
        {
            return AgniType.Error;
        }

        if (JsonTypeProblem(type) is { } problem)
        {
            Report(DiagnosticCodes.JsonTypeWrong, reads ? token.Span : value.Span, problem);
            return AgniType.Error;
        }

        _jsonCalls[call] = new JsonCall(type, value, most, ignore, reads);
        return reads ? BuiltInTypes.ResultOf(type, BuiltInTypes.JsonError) : function.ReturnType;
    }

    private void ReportJsonMarker(SyntaxNode argument, FunctionSymbol function)
    {
        if (new ArgumentSyntax(argument).Marker is { IsMissing: false } marker)
        {
            Report(
                DiagnosticCodes.MarkerDoesNotMatch,
                marker.Span,
                $"'{function.Name}' does not change what it is given, so the call has no '{TextOf(marker)}'.",
                fixes: [new SuggestedFix($"Remove '{TextOf(marker)}'", [new TextEdit(Location(RemovalOf(marker)), string.Empty)], isMachineSafe: true)]);
        }
    }

    private (SyntaxNode? Most, SyntaxNode? Ignore) CheckJsonOptions(SyntaxNode[] options)
    {
        SyntaxNode? most = null;
        SyntaxNode? ignore = null;
        foreach (SyntaxNode option in options)
        {
            SyntaxToken label = LabelOf(option)!;
            string name = TextOf(label);
            ReportJsonMarker(option, JsonFunctions.From);
            if (TreeReader.FirstExpression(option) is not { } value)
            {
                continue;
            }

            bool isMost = string.Equals(name, JsonFunctions.MostLabel, StringComparison.Ordinal);
            bool isIgnore = string.Equals(name, JsonFunctions.IgnoreLabel, StringComparison.Ordinal);
            if ((!isMost && !isIgnore) || (isMost && most is not null) || (isIgnore && ignore is not null))
            {
                CheckValue(value, AgniType.Error);
                Report(
                    DiagnosticCodes.JsonOptionWrong,
                    label.Span,
                    isMost || isIgnore ? $"'{name}:' is written once." : $"'from_json' has no '{name}:'. After the text it takes 'most:' and 'ignore_unknown:'.");
                continue;
            }

            if (isIgnore)
            {
                ignore = value;
                ExpectType(AgniType.Bool, CheckValue(value, AgniType.Bool), value, "'ignore_unknown:' is true or false, a Bool");
                continue;
            }

            most = value;
            ExpectType(AgniType.IntType, CheckValue(value, AgniType.IntType), value, "'most:' is a number of items, an Int");
            (bool Negative, ulong Value)? number = WrittenNumber(value);
            if (number is { Negative: true } or { Value: 0 } or { Value: > (ulong)JsonTypes.LargestMost })
            {
                Report(DiagnosticCodes.JsonOptionWrong, value.Span, "'most:' is the largest number of items a list or map may have, from 1 to 1_000_000.");
            }
        }

        return (most, ignore);
    }

    private AgniType? WantedJson(SyntaxToken token, AgniType? expected)
    {
        if (expected is { IsError: true })
        {
            return null;
        }

        AgniType? type = expected is { Kind: TypeKind.Result } ? expected.Element : expected;
        if (type is { Kind: not TypeKind.Nothing })
        {
            return type;
        }

        Report(
            DiagnosticCodes.JsonTypeUnknown,
            token.Span,
            "Agni cannot tell which type this JSON is read into. Write the type where the result is kept, as in 'let order: Order = from_json(text)?' or 'let answer: Result<Order, JsonError> = from_json(text)'.");
        return null;
    }

    private string? JsonTypeProblem(AgniType type) => JsonTypeProblem(type, "This value", new HashSet<AgniType>(ReferenceEqualityComparer.Instance));

    private string? JsonTypeProblem(AgniType type, string where, HashSet<AgniType> seen)
    {
        string? reason = type.Kind switch
        {
            TypeKind.IntType or TypeKind.FloatType or TypeKind.Bool or TypeKind.Text or TypeKind.Byte or TypeKind.Error => null,
            TypeKind.Range or TypeKind.List or TypeKind.Set or TypeKind.CheckedText or TypeKind.Secret => null,
            TypeKind.Option => type.Element!.Plain.Kind == TypeKind.Option ? "has two '?', and JSON has only one way to say that a value is absent" : null,
            TypeKind.Map => type.Key!.Plain == AgniType.Text ? null : $"is {WithShownArticle(type)}, and the names in a JSON object are always texts. Use a Map with Text keys",
            TypeKind.Record or TypeKind.Choice when JsonTypes.OpenArgument(type) is { } open => $"is {WithShownArticle(type)} with the type parameter '{open}', so its real type is not known here. Use from_json and to_json where the type is known",
            TypeKind.Record or TypeKind.Choice when type is { IsBuiltInData: false, Data: { IsKeeper: false } } => null,
            TypeKind.TypeParameter => $"has the type parameter '{type}', so its real type is not known here. Use from_json and to_json where the type is known",
            _ => $"is {WithShownArticle(type)}, which JSON cannot hold. Use Int, Float, Bool, Text, Byte, a type with a rule, 'T?', List, Set, Map with Text keys, records and choices",
        };
        if (reason is not null)
        {
            return $"{where} {reason}.";
        }

        if (!seen.Add(type) || type.IsError)
        {
            return null;
        }

        if (type.Data is not { } data || type.Kind is not (TypeKind.Record or TypeKind.Choice))
        {
            string inside = where == "This value" ? where : where + " holds a value that";
            return JsonTypes.Inside(type).Select(inner => JsonTypeProblem(inner, type.Kind == TypeKind.Range || type.Kind == TypeKind.Option ? where : inside, seen)).FirstOrDefault(static p => p is not null);
        }

        foreach (CaseSymbol made in data.Cases)
        {
            int most = JsonFieldNames.MostFields - (data.IsChoice ? 1 : 0);
            if (made.Fields.Count > most)
            {
                string counted = data.IsChoice ? "a JSON object for a case may have at most " + most + ", because \"kind\" is one more" : "a JSON object may have at most " + most;
                return $"'{made.Name}' has {made.Fields.Count} fields, and {counted}. Group some of them in a record of their own.";
            }

            if (data.IsChoice && made.Fields.FirstOrDefault(static f => f.JsonName == JsonFieldNames.Kind) is { } kind)
            {
                return $"The field '{kind.Name}' of the case '{made.Name}' would have the name \"kind\" in JSON, and \"kind\" already says which case it is. Give the field another name with 'json \"...\"'.";
            }

            foreach (FieldSymbol field in made.Fields)
            {
                if (JsonTypeProblem(field.Type, $"The field '{field.Name}' of '{made.Name}'", seen) is { } problem)
                {
                    return problem;
                }
            }
        }

        return null;
    }
}
