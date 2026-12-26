using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private const string VisitorExample = "shop.visitor(\"ann@example.com\", roles: [Staff], fresh: true)";

    private const string ReadExample = "let order: Order = answer.read().unwrap()";

    private readonly Dictionary<SyntaxNode, AgniType> _wantedReads = new(ReferenceEqualityComparer.Instance);
    private readonly List<(SyntaxNode Node, TextSpan At, string Name)> _webTestPlaces = [];

    private WebTestParts TestParts => _webParts.Tests;

    private void DeclareWebTestNames()
    {
        if (_fileScope.Lookup(WebTestFunctions.Server.Name) is null)
        {
            _fileScope.TryDeclare(WebTestFunctions.Server);
        }
    }

    private AgniType? WebTestTypeNamed(string name, SyntaxNode written)
    {
        if (!IsWeb || IsOwnTypeName(name) || BuiltInTypes.WebTestTypes.FirstOrDefault(type => string.Equals(type.Name, name, StringComparison.Ordinal)) is not { } type)
        {
            return null;
        }

        _webTestPlaces.Add((written, written.Span, name));
        return type;
    }

    private bool ReportWebTestField(SyntaxToken name, AgniType type)
    {
        if (!BuiltInTypes.HasWebTestFunctions(type))
        {
            return false;
        }

        Report(WebTestCodes.WebTestAnswerWrong, name.Span, $"A {type.Name} has no field '{TextOf(name)}'. " + type.Name switch
        {
            BuiltInTypes.TestAnswerName => "It has the fields status and text, and the functions read(), problem() and header(\"Name\").",
            BuiltInTypes.TestVisitorName => "It sends requests with 'send' and 'send_text'.",
            _ => "It has the functions visitor(\"ann@example.com\"), stranger(), program(keys: [...]) and pretend(site, text).",
        });
        return true;
    }

    private bool ReportWebTestValueMade(SyntaxToken token, SyntaxNode[] arguments)
    {
        string name = TextOf(token);
        if (!IsWeb || token.Kind != TokenKind.TypeName || IsOwnTypeName(name) || _cases.ContainsKey(name)
            || !BuiltInTypes.WebTestTypes.Any(type => string.Equals(type.Name, name, StringComparison.Ordinal)))
        {
            return false;
        }

        CheckArgumentsQuietly(arguments);
        Report(WebTestCodes.WebTestValueMade, token.Span, name switch
        {
            BuiltInTypes.TestServerName => "A TestServer is started, not made: let shop = await test_server().",
            BuiltInTypes.TestVisitorName => $"A Visitor comes from the test server: {VisitorExample} or shop.stranger().",
            _ => $"A {name} comes only from the answer to a request, as in let answer = await ann.send(link get_order(id: 1)).",
        });
        return true;
    }

    private void NoteWantedRead(SyntaxNode expression, AgniType? expected)
    {
        if (expected is null || expected.IsError)
        {
            return;
        }

        SyntaxNode node = TreeReader.Unwrap(expression);
        AgniType wanted = expected;
        while (true)
        {
            if (node.Kind == SyntaxKind.TryExpression && TreeReader.FirstExpression(node) is { } tried)
            {
                node = TreeReader.Unwrap(tried);
            }
            else if (UnwrappedValue(node) is { } unwrapped)
            {
                node = unwrapped;
            }
            else
            {
                break;
            }

            wanted = BuiltInTypes.ResultOf(wanted, BuiltInTypes.JsonError);
        }

        if (node.Kind == SyntaxKind.CallExpression && node.ChildNodes().FirstOrDefault() is { Kind: SyntaxKind.FieldAccessExpression } callee
            && string.Equals(TextOf(new FieldAccessSyntax(callee).Name), WebTestFunctions.Read.Name, StringComparison.Ordinal))
        {
            _wantedReads.TryAdd(node, wanted);
        }
    }

    private AgniType CheckTestServerCall(SyntaxNode call, SyntaxNode[] arguments, SyntaxToken token)
    {
        if (!IsWeb)
        {
            CheckArgumentsQuietly(arguments);
            Report(WebTestCodes.WebTestNeedsWeb, token.Span,
                "'test_server' starts the web program of the test in memory, and only a program whose agni.toml has a [web] part is one. Add [web] to agni.toml, or call the functions directly in the test.");
            return AgniType.Error;
        }

        _webTestPlaces.Add((call, token.Span, token.Kind == TokenKind.Name ? TextOf(token) : WebTestFunctions.Server.Name));
        if (!IsOwnStep(call, token))
        {
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        SyntaxNode? settings = arguments.Length == 1 ? TreeReader.FirstExpression(arguments[0]) : null;
        if (arguments.Length > 1 || (arguments.Length == 1 && settings is null))
        {
            CheckArgumentsQuietly(arguments);
            Report(WebTestCodes.WebTestSettingsWrong, (call.ChildNode(SyntaxKind.ArgumentList) ?? call).Span,
                "'test_server' takes at most one value, the settings record that 'serve' takes in main. The database is not given: a test uses DATABASE_TEST_URL.");
            return BuiltInTypes.TestServer;
        }

        AgniType? type = settings is null ? null : CheckValue(settings);
        if (type is { IsError: true })
        {
            return BuiltInTypes.TestServer;
        }

        if (type is not null && !IsSettingsRecord(type))
        {
            Report(WebTestCodes.WebTestSettingsWrong, settings!.Span, type.Kind == TypeKind.Database
                ? "'test_server' is not given the database: it opens the test database at DATABASE_TEST_URL itself. Write test_server(), or test_server(settings) when 'serve' takes settings."
                : $"'test_server' takes the settings record that 'serve' takes in main, not {WithShownArticle(type)}.");
            return BuiltInTypes.TestServer;
        }

        TestParts.CallUses[call] = new WebTestUse(WebTestFunctions.Server, null) { Settings = settings, SettingsType = type };
        return BuiltInTypes.TestServer;
    }

    private AgniType CheckWebTestCall(SyntaxNode call, SyntaxNode receiver, SyntaxToken nameToken, SyntaxNode[] arguments, AgniType known, AgniType? expected)
    {
        string name = TextOf(nameToken);
        bool server = ReferenceEquals(known, BuiltInTypes.TestServer);
        bool visitor = ReferenceEquals(known, BuiltInTypes.TestVisitor);
        FunctionSymbol[] offered = server ? [WebTestFunctions.Visitor, WebTestFunctions.Stranger, WebTestFunctions.Program, WebTestFunctions.Pretend]
            : visitor ? [WebTestFunctions.Send, WebTestFunctions.SendText]
            : [WebTestFunctions.Read, WebTestFunctions.Problem, WebTestFunctions.Header];
        if (offered.FirstOrDefault(function => string.Equals(function.Name, name, StringComparison.Ordinal)) is not { } called)
        {
            CheckArgumentsQuietly(arguments);
            if (server)
            {
                Report(WebTestCodes.VisitorWrong, nameToken.Span,
                    $"A TestServer has no '{name}'. It has visitor(\"ann@example.com\") for a signed-in person, stranger() for someone not signed in, program(keys: [...]) for a program with a key, and pretend(site, text) for the answer of another site; the visitor then sends the requests.");
            }
            else if (visitor)
            {
                Report(WebTestCodes.WebTestAddressWrong, nameToken.Span,
                    $"A Visitor has no '{name}'. It has 'send' and 'send_text', and the route line decides between get, post, put and delete: await ann.send(link place_order(), body: order).");
            }
            else
            {
                Report(WebTestCodes.WebTestAnswerWrong, nameToken.Span,
                    $"A TestAnswer has no function '{name}'. It has the fields status and text, and the functions read(), problem() and header(\"Name\").");
            }

            return AgniType.Error;
        }

        _symbols[call] = called;
        _webTestPlaces.Add((call, nameToken.Span, name));
        if (called.IsAsync)
        {
            CheckAwaitedCall(call, called);
        }

        return ReferenceEquals(called, WebTestFunctions.Visitor) ? CheckVisitor(call, receiver, arguments)
            : ReferenceEquals(called, WebTestFunctions.Program) ? CheckTestProgram(call, receiver, arguments)
            : ReferenceEquals(called, WebTestFunctions.Pretend) ? CheckPretend(call, receiver, arguments)
            : ReferenceEquals(called, WebTestFunctions.Send) || ReferenceEquals(called, WebTestFunctions.SendText) ? CheckTestSend(call, receiver, nameToken, called, arguments)
            : ReferenceEquals(called, WebTestFunctions.Read) ? CheckTestRead(call, receiver, nameToken, arguments, _wantedReads.GetValueOrDefault(call) ?? expected)
            : ReferenceEquals(called, WebTestFunctions.Header) ? CheckTestHeader(call, receiver, arguments)
            : CheckWithoutArguments(call, receiver, called, arguments);
    }

    private bool IsOwnStep(SyntaxNode call, SyntaxToken token)
    {
        string name = TextOf(token);
        if (_parallelItemCalls.Contains(call))
        {
            Report(WebTestCodes.WebTestNotAwaited, token.Span,
                $"'{name}' is waited for as a step of its own: write 'let answer = await ...{name}(...)'. To send several requests at once, put each into an async function of the test and call those in the 'parallel' block.");
            return false;
        }

        if (_transactions.Count > 0)
        {
            Report(WebTestCodes.WebTestNotAwaited, token.Span,
                $"'{name}' runs the program, which needs the test database, and this 'transaction' block holds it. Call '{name}' before or after the block.");
            return false;
        }

        return true;
    }

    private AgniType CheckWithoutArguments(SyntaxNode call, SyntaxNode receiver, FunctionSymbol called, SyntaxNode[] arguments)
    {
        if (arguments.Length > 0)
        {
            CheckArgumentsQuietly(arguments);
            Report(ReferenceEquals(called, WebTestFunctions.Stranger) ? WebTestCodes.VisitorWrong : WebTestCodes.WebTestAnswerWrong,
                (call.ChildNode(SyntaxKind.ArgumentList) ?? call).Span,
                ReferenceEquals(called, WebTestFunctions.Stranger)
                    ? $"'stranger' is someone who is not signed in and takes nothing. A signed-in person is {VisitorExample}."
                    : "'problem' takes nothing: let problem = answer.problem().unwrap().");
            return called.ReturnType;
        }

        TestParts.CallUses[call] = new WebTestUse(called, receiver);
        return called.ReturnType;
    }

    private AgniType CheckVisitor(SyntaxNode call, SyntaxNode receiver, SyntaxNode[] arguments)
    {
        SyntaxNode[] plain = [.. arguments.Where(static a => LabelOf(a) is null)];
        SyntaxNode? email = plain.Length == 1 ? TreeReader.FirstExpression(plain[0]) : null;
        bool good = true;
        if (email is null)
        {
            CheckArgumentsQuietly(plain);
            Report(WebTestCodes.VisitorWrong, (call.ChildNode(SyntaxKind.ArgumentList) ?? call).Span,
                $"'visitor' names one signed-in person by email address, as in {VisitorExample}. Someone who is not signed in is shop.stranger().");
            good = false;
        }
        else
        {
            good = ExpectType(WebValueTypes.Email, CheckValue(email, WebValueTypes.Email), email, "'visitor' takes the Email of the signed-in person");
        }

        IReadOnlyList<string>? roles = null;
        SyntaxNode? fresh = null;
        foreach (SyntaxNode argument in arguments.Where(static a => LabelOf(a) is not null))
        {
            SyntaxToken label = LabelOf(argument)!;
            SyntaxNode? value = TreeReader.FirstExpression(argument);
            switch (TextOf(label))
            {
                case WebTestFunctions.RolesLabel when roles is null && value is not null:
                    roles = RolesWritten(value);
                    good &= roles is not null;
                    roles ??= [];
                    break;
                case WebTestFunctions.FreshLabel when fresh is null && value is not null:
                    fresh = value;
                    AgniType truth = CheckValue(value, AgniType.Bool);
                    if (!truth.IsError && truth != AgniType.Bool)
                    {
                        Report(WebTestCodes.VisitorWrong, value.Span,
                            $"'fresh:' is true or false, but this is {WithShownArticle(truth)}. With 'fresh: true' the person has just proved who they are, which a route with 'needs fresh' asks for.");
                        good = false;
                    }

                    good &= !truth.IsError;
                    break;
                case WebTestFunctions.DeviceLabel:
                    CheckArgumentsQuietly([argument]);
                    Report(WebTestCodes.VisitorDevice, label.Span, "Security devices (passkeys) are not available yet, so no visitor can have one. Remove 'device:'.");
                    good = false;
                    break;
                default:
                    CheckArgumentsQuietly([argument]);
                    Report(WebTestCodes.VisitorWrong, label.Span, TextOf(label) is WebTestFunctions.RolesLabel or WebTestFunctions.FreshLabel
                        ? $"'{TextOf(label)}:' is written once."
                        : $"'visitor' has no '{TextOf(label)}:'. It takes the email address, 'roles:' and 'fresh:', as in {VisitorExample}.");
                    good = false;
                    break;
            }
        }

        if (good)
        {
            TestParts.CallUses[call] = new WebTestUse(WebTestFunctions.Visitor, receiver) { Email = email, Roles = roles ?? [], Fresh = fresh };
        }

        return BuiltInTypes.TestVisitor;
    }

    private AgniType CheckTestProgram(SyntaxNode call, SyntaxNode receiver, SyntaxNode[] arguments)
    {
        const string Shape = "'program' is another program that sends a key, and takes only the keys it was given, as cases of the choice the route lines use after 'key': shop.program(keys: [StockFeed]).";
        SyntaxNode? list = arguments.Length == 1 && LabelOf(arguments[0]) is { } label && TextOf(label) == WebTestFunctions.KeysLabel ? TreeReader.FirstExpression(arguments[0]) : null;
        SyntaxNode[] items = list is not null && TreeReader.Unwrap(list) is { Kind: SyntaxKind.ListExpression } written
            ? [.. written.ChildNodes().Where(static node => TreeReader.IsExpression(node.Kind))]
            : [];
        if (items.Length == 0)
        {
            CheckArgumentsQuietly(arguments);
            Report(ProgramKeyCodes.TestProgramWrong, (list ?? call.ChildNode(SyntaxKind.ArgumentList) ?? call).Span, Shape);
            return BuiltInTypes.TestVisitor;
        }

        var keys = new List<UserRoleCheck>();
        foreach (SyntaxNode item in items)
        {
            AgniType type = CheckValue(item);
            if (type.IsError)
            {
                continue;
            }

            if (item.Kind == SyntaxKind.CallExpression || _symbols.GetValueOrDefault(item) is not CaseSymbol key || !IsCaller(key))
            {
                Report(ProgramKeyCodes.TestProgramWrong, item.Span, $"{Shape} This is {WithShownArticle(type)}.");
                continue;
            }

            keys.Add(new UserRoleCheck(key, item.Span));
        }

        if (keys.Count == items.Length)
        {
            TestParts.CallUses[call] = new WebTestUse(WebTestFunctions.Program, receiver) { Keys = keys, Roles = [.. keys.Select(static key => key.Role.Name)] };
        }

        return BuiltInTypes.TestVisitor;
    }

    private List<string>? RolesWritten(SyntaxNode list)
    {
        const string Shape = "'roles:' takes a list of roles written directly, as in roles: [Staff]: cases without fields of the choice the route lines use for roles.";
        if (TreeReader.Unwrap(list) is not { Kind: SyntaxKind.ListExpression } written)
        {
            int before = _diagnostics.Count;
            AgniType given = CheckValue(list);
            if (_diagnostics.Count == before)
            {
                Report(WebTestCodes.VisitorRolesWrong, list.Span, given.IsError ? Shape : $"{Shape} This is {WithShownArticle(given)}.");
            }

            return null;
        }

        var roles = new List<string>();
        bool good = true;
        foreach (SyntaxNode item in written.ChildNodes().Where(static node => TreeReader.IsExpression(node.Kind)))
        {
            AgniType type = CheckValue(item);
            if (type.IsError)
            {
                good = false;
                continue;
            }

            if (item.Kind == SyntaxKind.CallExpression || _symbols.GetValueOrDefault(item) is not CaseSymbol role || !IsCaller(role))
            {
                Report(WebTestCodes.VisitorRolesWrong, item.Span, $"{Shape} This is {WithShownArticle(type)}.");
                good = false;
                continue;
            }

            _userRoles.Add(new UserRoleCheck(role, item.Span));
            roles.Add(role.Name);
        }

        return good ? roles : null;
    }

    private AgniType CheckPretend(SyntaxNode call, SyntaxNode receiver, SyntaxNode[] arguments)
    {
        SyntaxNode? site = arguments.Length == 2 && LabelOf(arguments[0]) is null ? TreeReader.FirstExpression(arguments[0]) : null;
        SyntaxNode? text = arguments.Length == 2 && LabelOf(arguments[1]) is null ? TreeReader.FirstExpression(arguments[1]) : null;
        if (site is null || text is null)
        {
            CheckArgumentsQuietly(arguments);
            Report(WebTestCodes.PretendWrong, (call.ChildNode(SyntaxKind.ArgumentList) ?? call).Span,
                "'pretend' takes a site and the JSON text it answers, as in shop.pretend(\"https://rates.example.com\", \"\\{\\\"rate\\\": 2.0}\").");
            return AgniType.Nothing;
        }

        bool good = ExpectType(AgniType.Text, CheckValue(text, AgniType.Text), text, "The second value of 'pretend' is the text the site answers");
        string? named = PlainText(site) is { } written ? WebSite.FromList(written) : null;
        if (named is null)
        {
            CheckArgumentsQuietly([arguments[0]]);
            Report(WebTestCodes.PretendWrong, site.Span,
                "The first value of 'pretend' is a site as it stands in the calls list in agni.toml, written as text without a path, as in \"https://rates.example.com\".");
            return AgniType.Nothing;
        }

        CheckValue(site);
        if (good)
        {
            TestParts.CallUses[call] = new WebTestUse(WebTestFunctions.Pretend, receiver) { Site = named, Text = text };
        }

        return AgniType.Nothing;
    }

    private static string? PlainText(SyntaxNode node) => WrittenText(TreeReader.Unwrap(node)) is { } token ? token.Token.TextValue ?? string.Empty : null;

    private AgniType CheckTestSend(SyntaxNode call, SyntaxNode receiver, SyntaxToken nameToken, FunctionSymbol called, SyntaxNode[] arguments)
    {
        bool sendsText = ReferenceEquals(called, WebTestFunctions.SendText);
        bool good = IsOwnStep(call, nameToken);
        SyntaxNode? target = arguments.Length > 0 && LabelOf(arguments[0]) is null ? TreeReader.FirstExpression(arguments[0]) : null;
        SyntaxNode? body = null;
        SyntaxNode[] rest = target is null ? arguments : arguments[1..];
        if (sendsText && rest.Length == 1 && (LabelOf(rest[0]) is not { } textLabel || TextOf(textLabel) == WebTestFunctions.BodyLabel))
        {
            body = TreeReader.FirstExpression(rest[0]);
        }
        else if (!sendsText && rest.Length == 1 && LabelOf(rest[0]) is { } label && TextOf(label) == WebTestFunctions.BodyLabel)
        {
            body = TreeReader.FirstExpression(rest[0]);
        }
        else if (rest.Length > 0 || sendsText)
        {
            CheckArgumentsQuietly(rest);
            Report(WebTestCodes.WebTestBodyWrong, rest.Length > 0 ? rest[0].Span : (call.ChildNode(SyntaxKind.ArgumentList) ?? call).Span, sendsText
                ? "'send_text' takes the link and the text of the body, sent just as it is written: await ann.send_text(link place_order(), \"\\{}\")."
                : "'send' takes the link and, for a route that asks for a body, 'body:' with a value of its type: await ann.send(link place_order(), body: order).");
            good = false;
        }

        AgniType? bodyType = body is null ? null : CheckValue(body, sendsText ? AgniType.Text : null);
        if (body is not null && bodyType is not null)
        {
            if (bodyType.IsError)
            {
                good = false;
            }
            else if (sendsText)
            {
                good &= ExpectType(AgniType.Text, bodyType, body, "'send_text' sends a Text");
            }
            else if (JsonTypeProblem(bodyType) is { } problem)
            {
                Report(WebTestCodes.WebTestBodyWrong, body.Span, $"The body is sent as JSON. {problem}");
                good = false;
            }
        }

        var use = new WebTestUse(called, receiver) { Body = body, BodyType = sendsText ? null : bodyType };
        if (target is not null && TreeReader.Unwrap(target) is { Kind: SyntaxKind.LinkExpression } link)
        {
            good &= !CheckValue(target).IsError;
            FunctionSymbol? route = FileParts.LinkUses.GetValueOrDefault(link)?.Route;
            string method = route?.Declaration is { } declaration && RouteLineSyntax.Of(declaration) is { } line ? RouteMethod(route, line) : "GET";
            use = use with { Link = target, Route = route, Method = method };
        }
        else if (target is not null && PlainText(target) is { } address && address.StartsWith(WebTestFunctions.AccountAddress, StringComparison.Ordinal))
        {
            CheckValue(target);
            use = use with { Address = address, Method = body is null ? "GET" : "POST" };
        }
        else
        {
            if (target is not null)
            {
                CheckArgumentsQuietly([arguments[0]]);
            }

            Report(WebTestCodes.WebTestAddressWrong, target?.Span ?? (call.ChildNode(SyntaxKind.ArgumentList) ?? call).Span,
                $"The first value of '{called.Name}' is a link written directly in the call, as in link get_order(id: 1), so that the request always fits the route. Only the built-in addresses of the accounts, such as \"/account/me\", are written as text.");
            good = false;
        }

        if (good)
        {
            TestParts.CallUses[call] = use;
        }

        return BuiltInTypes.TestAnswer;
    }

    private string RouteMethod(FunctionSymbol route, RouteLineSyntax line)
    {
        string source = _functions.Contains(route) ? _file.Text : (_fileScope.Modules?.FileOf(route)?.Tree.File.Text ?? _file.Text);
        return source.Substring(line.Method.Span.Start, line.Method.Span.Length).ToUpperInvariant();
    }

    private AgniType CheckTestRead(SyntaxNode call, SyntaxNode receiver, SyntaxToken nameToken, SyntaxNode[] arguments, AgniType? expected)
    {
        if (arguments.Length > 0)
        {
            CheckArgumentsQuietly(arguments);
            Report(WebTestCodes.WebTestAnswerWrong, (call.ChildNode(SyntaxKind.ArgumentList) ?? call).Span,
                $"'read' takes nothing: the type comes from where the value is kept, as in {ReadExample}.");
            return AgniType.Error;
        }

        if (expected is { IsError: true })
        {
            return AgniType.Error;
        }

        AgniType? wanted = expected is { Kind: TypeKind.Result } result ? result.Element : expected;
        if (wanted is null || wanted.Kind == TypeKind.Nothing)
        {
            Report(WebTestCodes.WebTestAnswerWrong, nameToken.Span,
                $"'read' reads the JSON of the answer into the type written where it is kept, and none is written here. Write it, as in {ReadExample}, or use the field 'text'.");
            return AgniType.Error;
        }

        if (wanted.IsError)
        {
            return AgniType.Error;
        }

        if (JsonTypeProblem(wanted) is { } problem)
        {
            Report(WebTestCodes.WebTestAnswerWrong, nameToken.Span, $"'read' reads the answer as JSON. {problem}");
            return AgniType.Error;
        }

        TestParts.CallUses[call] = new WebTestUse(WebTestFunctions.Read, receiver) { Answer = wanted };
        return BuiltInTypes.ResultOf(wanted, BuiltInTypes.JsonError);
    }

    private AgniType CheckTestHeader(SyntaxNode call, SyntaxNode receiver, SyntaxNode[] arguments)
    {
        SyntaxNode? name = arguments.Length == 1 && LabelOf(arguments[0]) is null ? TreeReader.FirstExpression(arguments[0]) : null;
        if (name is null)
        {
            CheckArgumentsQuietly(arguments);
            Report(WebTestCodes.WebTestAnswerWrong, (call.ChildNode(SyntaxKind.ArgumentList) ?? call).Span,
                "'header' takes the name of one header of the answer and gives a Text?, as in answer.header(\"Location\").");
        }
        else if (ExpectType(AgniType.Text, CheckValue(name, AgniType.Text), name, "'header' takes the name of a header"))
        {
            TestParts.CallUses[call] = new WebTestUse(WebTestFunctions.Header, receiver) { Text = name };
        }

        return WebTestFunctions.Header.ReturnType;
    }

    private void CheckWebTestPlaces() => ReportMadeOutsideTests(WebTestCodes.WebTestOutsideTests,
        [.. _webTestPlaces.DistinctBy(static place => place.At).Select(static place => (place.Node, place.At,
            $"'{place.Name}' belongs to tests of the web program, and this code is part of the finished program. Use it in a 'test' block, or in a function that 'main', the routes and the public functions never reach."))]);
}
