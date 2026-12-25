using System.Buffers;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private static readonly SearchValues<char> LogLineBreaks = SearchValues.Create("\r\n\v\f\u0085\u2028\u2029");

    private void DeclareLog()
    {
        if (_fileScope.Lookup(WebLogNames.LogName) is null)
        {
            _fileScope.TryDeclare(WebLogNames.Log);
        }
    }

    private AgniType CheckLogCall(SyntaxNode[] arguments, SyntaxToken token)
    {
        AgniType[] given = [.. arguments.Select(argument => TreeReader.FirstExpression(argument) is { } value ? CheckValue(value) : AgniType.Error)];
        if (!IsWeb)
        {
            Report(RouteRuleCodes.LogOutsideWebProgram, token.Span,
                "'log' writes a line to the log of a web server, and only a program whose agni.toml has a [web] part is one. Use print here, or add [web] to agni.toml.");
            return AgniType.Nothing;
        }

        SyntaxNode? first = arguments.Length == 0 ? null : TreeReader.FirstExpression(arguments[0]);
        string? message = first is { Kind: SyntaxKind.LiteralExpression } && first.FirstToken.Kind == TokenKind.TextLiteral ? first.FirstToken.Token.TextValue : null;
        if (arguments.Length == 0 || new ArgumentSyntax(arguments[0]).Label is not null || message is null
            || message.Trim().Length == 0 || message.Length > WebLogNames.MostMessageLength || message.AsSpan().ContainsAny(LogLineBreaks))
        {
            Report(RouteRuleCodes.LogLineWrong, arguments.Length == 0 ? token.Span : arguments[0].Span,
                $"A log line starts with a fixed text of 1 to {WebLogNames.MostMessageLength} characters, without inserted values or line breaks; the values follow with their names, "
                + "as in log(\"Order saved\", order: id). A value inserted into the text could carry anything into the log.");
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 1; i < arguments.Length; i++)
        {
            SyntaxToken? label = new ArgumentSyntax(arguments[i]).Label;
            if (label is null || label.IsMissing)
            {
                Report(RouteRuleCodes.LogLineWrong, arguments[i].Span,
                    "Give every value of a log line a name, as in log(\"Order saved\", order: id), so that the log says what each value is.");
                continue;
            }

            if (!names.Add(TextOf(label)))
            {
                Report(RouteRuleCodes.LogLineWrong, label.Span, $"The name '{TextOf(label)}' stands twice in this log line; give each value its own name.");
                continue;
            }

            CheckLogValue(arguments[i], given[i]);
        }

        return AgniType.Nothing;
    }

    private void CheckLogValue(SyntaxNode argument, AgniType type)
    {
        if (TreeReader.FirstExpression(argument) is not { } value || type.IsError)
        {
            return;
        }

        if (PersonalIn(value) is { } field)
        {
            Report(RouteRuleCodes.PersonalLogged, value.Span,
                $"The field '{field.Name}' is marked personal, so it is never written to the log. Leave it out, or log a number that stands for the person, such as an id.",
                field.Declaration is null ? null : [Related(field.NameSpan, "the field is marked here")]);
            return;
        }

        if (WebLogNames.CanBeLogged(type))
        {
            return;
        }

        string why = type.Kind == TypeKind.Secret || WebValueTypes.HoldsSecret(type) ? "a Secret is never shown, also not in the log"
            : type.Kind == TypeKind.CheckedText ? $"{type} says who a person is or where something is, and the log keeps no such values"
            : type.Kind is TypeKind.Record or TypeKind.List or TypeKind.Map or TypeKind.Set ? $"{type} holds many values, and some of them may be personal"
            : type.Kind == TypeKind.Option ? $"{type} may be absent; match on it and log the value or leave it out"
            : $"the log holds only numbers, true or false, texts, days, moments and choices without fields, not {type}";
        Report(RouteRuleCodes.LogValueWrong, value.Span,
            $"This value cannot be written to the log: {why}. Give the single number or text that is needed, such as an id.");
    }
}
