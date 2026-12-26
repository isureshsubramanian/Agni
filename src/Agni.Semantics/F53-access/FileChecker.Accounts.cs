using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private const string MessageAddress = "message";

    private const string AccountAddress = "account";

    private readonly List<CheckedAccountsLine> _accountsLines = [];

    private readonly List<UserRoleCheck> _userRoles = [];

    private CheckedRoute? _accountMessage;

    private void DeclareAccountTypes()
    {
        DeclareAccountType(AccountTypes.UserName, AccountTypes.MakeUser);
        DeclareAccountType(AccountTypes.MessageName, AccountTypes.MakeMessage);
    }

    private void DeclareAccountType(string name, Func<DataTypeSymbol> make)
    {
        if (!IsWeb || IsOwnTypeName(name) || _cases.ContainsKey(name)
            || !_tree.Root.DescendantTokens().Any(token => token.Kind == TokenKind.TypeName && TextOf(token) == name))
        {
            return;
        }

        if (_fileScope.Modules?.BuiltInRecords.GetValueOrDefault(name) is not { } made)
        {
            made = make().Cases[0];
            _fileScope.Modules?.BuiltInRecords.Add(name, made);
        }

        _dataTypes[name] = made.Owner;
        _cases[name] = made;
    }

    private void CheckAccounts()
    {
        foreach (AccountsLineSyntax line in AccountsLineSyntax.In(_tree.Root))
        {
            _cancellationToken.ThrowIfCancellationRequested();
            CheckAccountsLine(line);
        }

        foreach (SyntaxNode item in _tree.Root.ChildNodes())
        {
            if (AccountMessageLineSyntax.Of(item) is { } line && _symbols.TryGetValue(item, out Symbol? symbol) && symbol is FunctionSymbol function)
            {
                CheckMessageFunction(item, line, function);
            }
        }
    }

    private void CheckAccountsLine(AccountsLineSyntax line)
    {
        if (!IsWeb)
        {
            Report(AccountCodes.AccountsLineOutsideWeb, ((SyntaxToken)line.Node.Children[0]).Span,
                "The accounts line lets people sign in to a web server, so it stands only in a program whose agni.toml has a [web] part; this one has none, or it is a library or a proof file.");
            return;
        }

        if (line.IsBroken || ProofCode.IsProofFile(_file.Path))
        {
            return;
        }

        if (line.Needs is { } needs)
        {
            foreach (SyntaxToken word in needs.ChildTokens().Skip(1).Where(static token => token.Kind == TokenKind.Name))
            {
                if (TextOf(word) == DeviceWord)
                {
                    Report(AccountCodes.DeviceNotYet, word.Span,
                        "Security devices (passkeys) are not available yet, so no person could sign in. Remove 'needs device' from the accounts line.");
                }
                else
                {
                    Report(AccountCodes.AccountsLineWrong, word.Span, $"The accounts line can only end with 'needs device', not '{TextOf(word)}'.");
                }
            }
        }

        SyntaxToken manager = line.Manager!;
        string name = TextOf(manager);
        Symbol? found = FindMaker(name) ?? _fileScope.Lookup(name) ?? ImportedCases(name).FirstOrDefault();
        if (found is not CaseSymbol role || !IsCaller(role))
        {
            Report(AccountCodes.AccountsRoleWrong, manager.Span,
                found is CaseSymbol { Fields.Count: > 0 }
                    ? $"'{name}' has fields, but the role that manages people is a case without fields of the choice of the roles."
                    : $"'{name}' is not a case of a choice; the role that manages people is a case without fields of a choice declared in the program, the same choice the route lines use for roles.");
            return;
        }

        _accountsLines.Add(new CheckedAccountsLine(role, TextOf(line.SignUp!) == AccountWords.Open, line.Node.Span));
    }

    private void CheckMessageFunction(SyntaxNode node, AccountMessageLineSyntax line, FunctionSymbol function)
    {
        if (!IsWeb || ProofCode.IsProofFile(_file.Path))
        {
            Report(AccountCodes.AccountMessageWrong, line.Node.Span,
                "'on account_message' sends the messages of signing in, so it stands only in a program whose agni.toml has a [web] part; this one has none, or it is a library or a proof file.");
            return;
        }

        int before = _diagnostics.Count;
        if (!CheckRouteFunction(node, function))
        {
            return;
        }

        var inputs = new List<RouteInput>();
        foreach (ParameterSymbol parameter in function.Parameters)
        {
            if (parameter.Type.IsError)
            {
                continue;
            }

            if (AccountTypes.IsMessage(parameter.Type))
            {
                inputs.Add(new RouteInput(parameter, WebInputSource.Json, parameter.Name, parameter.Type, IsOptional: false));
            }
            else if (parameter.Type.Kind == TypeKind.Database)
            {
                inputs.Add(new RouteInput(parameter, WebInputSource.Service, DatabaseTypes.DatabaseName, parameter.Type, IsOptional: false));
            }
            else if (IsSettingsRecord(parameter.Type))
            {
                inputs.Add(new RouteInput(parameter, WebInputSource.Service, WebSiteNames.SettingsKey, parameter.Type, IsOptional: false));
            }
            else
            {
                Report(AccountCodes.AccountMessageWrong, parameter.NameSpan,
                    $"The message function takes 'message: AccountMessage' and, if needed, the settings record and the Database; '{parameter.Name}' is {parameter.Type}.");
            }
        }

        if (inputs.Count(static input => input.Source == WebInputSource.Json) != 1)
        {
            Report(AccountCodes.AccountMessageWrong, function.NameSpan, $"'{function.Name}' takes exactly one 'message: AccountMessage'.");
        }

        if (!function.IsAsync)
        {
            Report(AccountCodes.AccountMessageWrong, function.NameSpan, $"'{function.Name}' sends mail or text messages, so it is an 'async fn'.");
        }

        AgniType answer = function.ReturnType;
        if (!answer.IsError && (answer.Kind != TypeKind.Result || answer.Element?.Kind != TypeKind.Nothing || answer.Failure is null))
        {
            Report(AccountCodes.AccountMessageWrong, function.NameSpan,
                $"'{function.Name}' gives back Result<Nothing, E>: Ok(Nothing) when the message is sent and Err when it is not; it gives back {answer}.");
        }

        if (_diagnostics.Count != before || answer.IsError)
        {
            return;
        }

        var routeAnswer = new RouteAnswer(RouteAnswerKind.Result, answer, RouteAnswer.None, null);
        _accountMessage = new CheckedRoute(
            function,
            node,
            "POST",
            [new WebPiece(AccountAddress, IsValue: false), new WebPiece(MessageAddress, IsValue: false)],
            [],
            inputs,
            [new RouteAccessTerm(WebAccessKind.Public, null, line.Node.Span)],
            NeedsFresh: false,
            NeedsDevice: false,
            WebLimits.Default,
            line.Node.Span)
        {
            Answer = routeAnswer,
            UsedTypes = RouteTypes(node, inputs, routeAnswer),
        };
    }

    private AgniType CheckUserHas(SyntaxNode call, SyntaxNode callee, SyntaxNode[] arguments)
    {
        SyntaxNode? value = arguments.Length == 1 ? TreeReader.FirstExpression(arguments[0]) : null;
        if (value is null)
        {
            Report(AccountCodes.UserHasWrong, call.ChildNode(SyntaxKind.ArgumentList)?.Span ?? call.Span,
                $"'user.has(Role)' takes one role, but this call gives {arguments.Length}.");
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        AgniType type = CheckValue(value);
        if (type.IsError)
        {
            return AgniType.Error;
        }

        if (!_symbols.TryGetValue(value, out Symbol? symbol) || symbol is not CaseSymbol role || !IsCaller(role) || value.Kind == SyntaxKind.CallExpression)
        {
            Report(AccountCodes.UserHasWrong, value.Span,
                "'user.has' takes a role written directly, such as user.has(Staff): a case without fields of the choice the route lines use for roles.");
            return AgniType.Error;
        }

        _userRoles.Add(new UserRoleCheck(role, value.Span));
        _symbols[call] = AccountTypes.Has;
        _symbols[callee] = AccountTypes.Has;
        return AgniType.Bool;
    }
}
