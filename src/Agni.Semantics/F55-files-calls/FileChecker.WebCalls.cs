using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private readonly Dictionary<SyntaxNode, AgniType> _wantedCalls = new(ReferenceEqualityComparer.Instance);

    private void DeclareWebCallFunctions()
    {
        foreach (FunctionSymbol function in WebCallFunctions.All)
        {
            if (_fileScope.Lookup(function.Name) is null)
            {
                _fileScope.TryDeclare(function);
            }
        }
    }

    private AgniType? CallErrorTypeNamed(string name) =>
        string.Equals(name, BuiltInTypes.CallErrorName, StringComparison.Ordinal) && !IsOwnTypeName(name) ? BuiltInTypes.CallError : null;

    private void NoteWantedCall(SyntaxNode expression, AgniType? expected)
    {
        if (expected is null || expected.IsError)
        {
            return;
        }

        SyntaxNode node = WithoutAwait(TreeReader.Unwrap(expression));
        AgniType wanted = expected;
        while (true)
        {
            if (node.Kind == SyntaxKind.TryExpression && TreeReader.FirstExpression(node) is { } tried)
            {
                node = WithoutAwait(TreeReader.Unwrap(tried));
            }
            else if (UnwrappedValue(node) is { } unwrapped)
            {
                node = WithoutAwait(unwrapped);
            }
            else
            {
                break;
            }

            wanted = BuiltInTypes.ResultOf(wanted, BuiltInTypes.CallError);
        }

        if (node.Kind == SyntaxKind.CallExpression && node.ChildNodes().FirstOrDefault() is { Kind: SyntaxKind.NameExpression } callee
            && WebCallFunctions.IsName(TextOf(callee)))
        {
            _wantedCalls.TryAdd(node, wanted);
        }
    }

    private AgniType CheckWebCall(SyntaxNode call, FunctionSymbol function, SyntaxNode[] arguments, SyntaxToken token, AgniType? expected)
    {
        string method = WebCallFunctions.MethodOf(function);
        bool takesBody = WebCallFunctions.TakesBody(method);
        string shape = takesBody
            ? $"'{function.Name}(web\"https://...\", body, bearer: key)'"
            : $"'{function.Name}(web\"https://...\", bearer: key)'";
        SyntaxNode[] plain = [.. arguments.Where(static a => LabelOf(a) is null)];
        SyntaxNode[] labelled = [.. arguments.Where(static a => LabelOf(a) is not null)];
        bool good = true;
        SyntaxNode? address = plain.Length > 0 ? TreeReader.FirstExpression(plain[0]) : null;
        if (address is null || !WebAddressReader.IsWebAddress(TreeReader.Unwrap(address)))
        {
            Report(
                WebCallCodes.WebCallAddressNotWritten,
                address?.Span ?? (call.ChildNode(SyntaxKind.ArgumentList) ?? call).Span,
                $"'{function.Name}' takes the address written as web\"https://...\" right in the call, as in {shape}. An address kept elsewhere, even a checked WebAddress, is refused, so that a visitor can never choose where the server calls.");
            good = false;
            if (address is not null)
            {
                CheckValue(address, AgniType.Error);
            }
        }
        else if (CheckValue(address).IsError)
        {
            good = false;
        }

        SyntaxNode? body = takesBody && plain.Length > 1 ? TreeReader.FirstExpression(plain[1]) : null;
        AgniType? bodyType = null;
        int wantedPlain = takesBody ? 2 : 1;
        if (plain.Length != wantedPlain)
        {
            Report(
                WebCallCodes.WebCallArgumentsWrong,
                (call.ChildNode(SyntaxKind.ArgumentList) ?? call).Span,
                takesBody
                    ? $"'{function.Name}' takes the address and the body, then 'bearer:' if needed, as in {shape}; this call gives {plain.Length} values without a label."
                    : $"'{function.Name}' sends no body; it takes the address, then 'bearer:' if needed, as in {shape}.");
            good = false;
            CheckArgumentsQuietly(plain.Skip(wantedPlain));
        }

        if (body is not null)
        {
            bodyType = CheckValue(body);
            if (bodyType.IsError)
            {
                good = false;
            }
            else if (JsonTypeProblem(bodyType) is { } problem)
            {
                Report(WebCallCodes.WebCallTypeWrong, body.Span, $"The body is sent as JSON. {problem}");
                good = false;
            }
        }

        SyntaxNode? bearer = null;
        foreach (SyntaxNode argument in labelled)
        {
            SyntaxToken label = LabelOf(argument)!;
            SyntaxNode? value = TreeReader.FirstExpression(argument);
            if (!string.Equals(TextOf(label), WebCallFunctions.BearerLabel, StringComparison.Ordinal) || bearer is not null || value is null)
            {
                Report(
                    WebCallCodes.WebCallArgumentsWrong,
                    label.Span,
                    string.Equals(TextOf(label), WebCallFunctions.BearerLabel, StringComparison.Ordinal) && bearer is not null
                        ? "'bearer:' is written once."
                        : $"'{function.Name}' has no '{TextOf(label)}:'. It takes the address{(takesBody ? ", the body" : string.Empty)} and 'bearer:', as in {shape}.");
                good = false;
                CheckArgumentsQuietly([argument]);
                continue;
            }

            bearer = value;
            AgniType key = CheckValue(value, WebValueTypes.Secret);
            if (!key.IsError && key.Kind != TypeKind.Secret)
            {
                Report(
                    WebCallCodes.WebCallArgumentsWrong,
                    value.Span,
                    $"'bearer:' takes a Secret, but this is {WithShownArticle(key)}. Read the key into a Secret field of your settings record, as in 'bearer: settings.rates_key'.");
                good = false;
            }
            else if (key.IsError)
            {
                good = false;
            }
        }

        if (_transactions.Count > 0)
        {
            Report(
                WebCallCodes.WebCallInTransaction,
                token.Span,
                $"'{function.Name}' calls another site, and inside a 'transaction' block the database would wait for that site, which may be slow or silent. Call the site before or after the block.");
            good = false;
        }

        if (_parallelItemCalls.Contains(call))
        {
            Report(
                WebCallCodes.WebCallNotAwaited,
                token.Span,
                $"'{function.Name}' is waited for as a step of its own: write 'let answer = await {function.Name}(...)' before or after the 'parallel' block.");
            good = false;
        }

        if (IsOwnTypeName(BuiltInTypes.CallErrorName))
        {
            Report(
                WebCallCodes.CallErrorHidden,
                token.Span,
                $"'{function.Name}' gives the built-in CallError, but this program declares its own type named 'CallError', so the built-in one has no name here. Rename your type.");
            return AgniType.Error;
        }

        if (expected is { IsError: true })
        {
            return AgniType.Error;
        }

        AgniType answer = expected is { Kind: TypeKind.Result } result ? result.Element! : expected ?? AgniType.Nothing;
        if (answer.IsError)
        {
            return AgniType.Error;
        }

        if (answer.Kind != TypeKind.Nothing && JsonTypeProblem(answer) is { } answerProblem)
        {
            Report(
                WebCallCodes.WebCallTypeWrong,
                token.Span,
                $"The answer of '{function.Name}' is read as JSON into the type where it is kept. {answerProblem} Keep it in a type JSON can hold, as in 'let rate: Result<Rate, CallError> = await {function.Name}(...)', or in Nothing when the answer is not needed.");
            return AgniType.Error;
        }

        if (!good)
        {
            return AgniType.Error;
        }

        _webParts.CallUses[call] = new WebCallUse(method, TreeReader.Unwrap(address!), body, bodyType, bearer, answer);
        return BuiltInTypes.ResultOf(answer, BuiltInTypes.CallError);
    }

    private bool IsUnclosed(SyntaxToken address) => _tree.Diagnostics.Any(problem => problem.Severity == Severity.Error
        && problem.Location.Span.Start <= address.Span.Start && address.Span.Start < problem.Location.Span.End);

    private void CheckWebCallRules()
    {
        foreach (SyntaxNode node in _tree.Root.DescendantNodesAndSelf())
        {
            if (_webParts.Written.Contains(node))
            {
                continue;
            }

            foreach (SyntaxToken token in node.ChildTokens().Where(token => token.Token.IsWebAddress && !IsUnclosed(token)))
            {
                Report(
                    WebCallCodes.WebAddressMisplaced,
                    token.Span,
                    "An address of another site, web\"https://...\", is a value; it stands where a value is computed, such as in a call of web_get or after 'let', not in a pattern or a declaration.");
            }
        }
    }
}
