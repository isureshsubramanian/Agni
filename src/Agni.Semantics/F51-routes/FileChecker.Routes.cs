using System.Globalization;
using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private const string FreshWord = "fresh";

    private const string DeviceWord = "device";

    private readonly List<CheckedRoute> _routes = [];

    private void CheckRoutes()
    {
        var routed = new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance);
        foreach (SyntaxNode item in _tree.Root.ChildNodes())
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (RouteLineSyntax.Of(item) is not { } line)
            {
                continue;
            }

            foreach (SyntaxNode parameter in item.ChildNode(SyntaxKind.ParameterList)?.ChildNodes() ?? [])
            {
                routed.Add(parameter);
            }

            if (!line.IsBroken && line.Access is not null && !_broken.Contains(line.Node) && _symbols.TryGetValue(item, out Symbol? symbol) && symbol is FunctionSymbol function)
            {
                CheckRoute(item, line, function);
            }
        }

        foreach (SyntaxNode parameter in _tree.Root.DescendantNodesAndSelf().Where(static n => n.Kind == SyntaxKind.Parameter))
        {
            if (!routed.Contains(parameter) && ParameterSourceSyntax.Of(parameter) is { } source)
            {
                Report(
                    DiagnosticCodes.RouteMarkWithoutRoute,
                    source.Node.Span,
                    $"'{TextOf(source.Word)}' after a parameter type tells a route where the value comes from, but this function has no route line above it.");
            }
        }
    }

    private void CheckRoute(SyntaxNode node, RouteLineSyntax line, FunctionSymbol function)
    {
        int before = _diagnostics.Count;
        string method = TextOf(line.Method).ToUpperInvariant();
        RouteAddress address = ReadAddress(line.Address);
        IReadOnlyList<RouteAccessTerm> access = CheckAccess(line.Access!);
        (bool fresh, bool device) = CheckNeeds(line.Needs, access);
        WebLimits limits = CheckLimits(line.Limits);
        bool shaped = CheckRouteFunction(node, function);
        IReadOnlyList<RouteInput> inputs = address.Problem is null && shaped ? CheckInputs(line, method, address, function) : [];
        RouteAnswer? answer = shaped ? CheckRouteAnswer(node, function) : null;
        CheckRoutePages(line, address, inputs);
        if (address.Problem is null && answer is not null && _diagnostics.Count == before)
        {
            _routes.Add(new CheckedRoute(function, node, method, address.Pieces, address.Query, inputs, access, fresh, device, limits, line.Node.Span)
            {
                Answer = answer,
                UsedTypes = RouteTypes(node, inputs, answer),
            });
        }
    }

    private RouteAddress ReadAddress(SyntaxNode written)
    {
        string text = _file.Text.Substring(written.Span.Start, written.Span.Length);
        RouteAddress address = text.Length >= 2 && text[0] == '"' && text[^1] == '"' && !text.Contains('\\', StringComparison.Ordinal)
            ? RouteAddress.Read(text[1..^1])
            : new RouteAddress([], [], "An address is plain text in quotes, without escapes.");
        if (address.Problem is { } problem)
        {
            Report(DiagnosticCodes.RouteAddressWrong, written.Span, problem);
        }
        else if (address.IsReserved)
        {
            Report(DiagnosticCodes.RouteAddressReserved, written.Span,
                $"Addresses below /{address.Pieces[0].Text} belong to the framework, which answers them itself. Choose another first piece.");
        }

        return address;
    }

    private List<RouteAccessTerm> CheckAccess(SyntaxNode written)
    {
        var terms = new List<RouteAccessTerm>();
        SyntaxToken[] tokens = [.. written.ChildTokens().Skip(1).Where(static t => t.Kind != TokenKind.OrKeyword)];
        for (int i = 0; i < tokens.Length; i++)
        {
            SyntaxToken token = tokens[i];
            string word = TextOf(token);
            if (word == RouteWords.Public)
            {
                terms.Add(new RouteAccessTerm(WebAccessKind.Public, null, token.Span));
            }
            else if (word == RouteWords.SignedIn)
            {
                terms.Add(new RouteAccessTerm(WebAccessKind.SignedIn, null, token.Span));
            }
            else if (word == RouteWords.Key)
            {
                if (i + 1 < tokens.Length && tokens[i + 1].Kind == TokenKind.TypeName && AccessCase(tokens[++i], "key") is { } key)
                {
                    terms.Add(new RouteAccessTerm(WebAccessKind.Key, key, TextSpan.FromBounds(token.Span.Start, tokens[i].Span.End)));
                }
            }
            else if (AccessCase(token, "role") is { } role)
            {
                terms.Add(new RouteAccessTerm(WebAccessKind.Role, role, token.Span));
            }
        }

        if (terms.Count > 1 && terms.FirstOrDefault(static t => t.Kind == WebAccessKind.Public) is { } open)
        {
            Report(DiagnosticCodes.RouteAccessWrong, open.Span, "'public' lets everyone call this route, so it stands alone after 'access'.");
        }

        RouteAccessTerm[] idle = [.. terms.Where(static t => t.Kind == WebAccessKind.Role).DistinctBy(static t => t.Case)];
        if (idle.Length > 0 && terms.Any(static t => t.Kind == WebAccessKind.SignedIn) && terms.All(static t => t.Kind != WebAccessKind.Public))
        {
            string names = JoinNames(idle.Select(static t => $"'{t.Case!.Name}'"));
            Report(DiagnosticCodes.RouteAccessWrong, idle[0].Span,
                $"'signed_in' already lets every signed-in person call this route, so {names} {(idle.Length == 1 ? "has" : "have")} no effect. Remove 'signed_in' if a person needs a role here, or remove {names} if every signed-in person may call it.");
        }

        foreach (IGrouping<(WebAccessKind, CaseSymbol?), RouteAccessTerm> twice in terms.GroupBy(static t => (t.Kind, t.Case)).Where(static g => g.Count() > 1))
        {
            Report(DiagnosticCodes.RouteAccessWrong, twice.Last().Span, "This caller is already named after 'access'; name each once.");
        }

        return terms;
    }

    private CaseSymbol? AccessCase(SyntaxToken token, string what)
    {
        string name = TextOf(token);
        CaseSymbol[] imported = [.. ImportedCases(name)];
        Symbol? found = FindMaker(name) ?? _fileScope.Lookup(name) ?? imported.FirstOrDefault();
        CaseSymbol[] callers = [.. imported.Prepend(found as CaseSymbol).OfType<CaseSymbol>().Where(IsCaller).DistinctBy(static made => made.Owner)];
        if (callers.Length > 1)
        {
            Report(DiagnosticCodes.RouteAccessWrong, token.Span,
                $"'{name}' is a case of {JoinNames(callers.Select(static made => made.Owner.Name))}, so it is not clear which {what} may call this route. Rename one of these cases.",
                [.. callers.Select(made => new RelatedLocation(new Agni.Diagnostics.SourceLocation(_fileScope.Modules?.SourceOf(made.Owner, _file) ?? _file, made.NameSpan), "a case with this name is here"))]);
            return null;
        }

        if (found is CaseSymbol single && IsCaller(single))
        {
            return single;
        }

        string problem = found is CaseSymbol { Fields.Count: > 0 } ? $"'{name}' has fields, but a {what} is a case without fields."
            : $"'{name}' is not a case of a choice; a {what} is a case without fields of a choice declared in the program.";
        Report(DiagnosticCodes.RouteAccessWrong, token.Span,
            what == "role" ? problem + " After 'access' stand public, signed_in, roles and 'key Name'." : problem);
        return null;
    }

    private static bool IsCaller(CaseSymbol made) =>
        made is { Owner.IsBuiltIn: false, Fields.Count: 0 } && made.Owner.IsChoice && made.Owner.Arguments.Count == 0;

    private IEnumerable<CaseSymbol> ImportedCases(string name) =>
        (_fileScope.Modules?.Imported ?? [])
            .Where(static module => !module.HasErrors)
            .SelectMany(static module => module.DataTypes)
            .Where(ModuleScope.IsPublic)
            .SelectMany(static data => data.Cases)
            .Where(made => made.Name == name);

    private (bool Fresh, bool Device) CheckNeeds(SyntaxNode? written, IReadOnlyList<RouteAccessTerm> access)
    {
        if (written is null)
        {
            return (false, false);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (SyntaxToken token in written.ChildTokens().Skip(1).Where(static t => t.Kind == TokenKind.Name))
        {
            string word = TextOf(token);
            if (word is not (FreshWord or DeviceWord))
            {
                Report(DiagnosticCodes.RouteNeedsWrong, token.Span, $"A route needs fresh or device, not '{word}'.");
            }
            else if (!seen.Add(word))
            {
                Report(DiagnosticCodes.RouteNeedsWrong, token.Span, $"'{word}' is already named after 'needs'.");
            }
        }

        if (access.Any(static t => t.Kind is WebAccessKind.Public or WebAccessKind.Key))
        {
            Report(DiagnosticCodes.RouteNeedsWrong, written.Span,
                "'needs' asks more of a signed-in person, but this route also lets callers in who are not signed in ('public' or 'key').");
        }

        return (seen.Contains(FreshWord), seen.Contains(DeviceWord));
    }

    private WebLimits CheckLimits(SyntaxNode? written)
    {
        WebLimits limits = WebLimits.Default;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (SyntaxNode limit in written?.ChildNodes().Where(static n => n.Kind == SyntaxKind.RouteLimit) ?? [])
        {
            SyntaxToken name = (SyntaxToken)limit.Children[0];
            SyntaxToken number = (SyntaxToken)limit.Children[2];
            string word = TextOf(name);
            ulong value = number.Token.IntegerValue;
            long? most = word switch
            {
                "body" => WebLimits.Most.BodyBytes,
                "seconds" => WebLimits.Most.Seconds,
                "rows" => WebLimits.Most.Rows,
                "per_minute" => WebLimits.Most.PerMinute,
                _ => null,
            };
            if (most is null)
            {
                Report(DiagnosticCodes.RouteLimitWrong, name.Span, $"'{word}' is not a limit; the limits are body, seconds, rows and per_minute.");
            }
            else if (!seen.Add(word))
            {
                Report(DiagnosticCodes.RouteLimitWrong, name.Span, $"'{word}' is already set on this route; set each limit once.");
            }
            else if (number.Token.IsMalformed || value == 0 || value > (ulong)most.Value)
            {
                Report(DiagnosticCodes.RouteLimitWrong, number.Span, $"'{word}' is at least 1 and at most {most.Value.ToString("N0", CultureInfo.InvariantCulture).Replace(",", "_", StringComparison.Ordinal)}.");
            }
            else
            {
                long given = (long)value;
                limits = word switch
                {
                    "body" => limits with { BodyBytes = given },
                    "seconds" => limits with { Seconds = given },
                    "rows" => limits with { Rows = given },
                    _ => limits with { PerMinute = given },
                };
            }
        }

        return limits;
    }

    private bool CheckRouteFunction(SyntaxNode node, FunctionSymbol function)
    {
        var syntax = new FunctionSyntax(node);
        string? problem = syntax.IsLemma ? "A lemma only proves things; it cannot answer a route."
            : function.TypeParameters.Count > 0 ? "A route function cannot be generic: the framework must know the type of every value."
            : function.ReturnType.Kind == TypeKind.Seq ? "A route function cannot be a sequence; give back a list or another value instead."
            : syntax.IsMutating ? "A route function cannot be a 'mut fn'."
            : string.Equals(function.Name, MainName, StringComparison.Ordinal) ? "'main' starts the program; it cannot answer a route."
            : null;
        if (problem is not null)
        {
            Report(DiagnosticCodes.RouteFunctionWrong, syntax.Name.Span, problem);
            return false;
        }

        bool fits = true;
        foreach (ParameterSymbol parameter in function.Parameters)
        {
            if (parameter.Marker == ParameterMarker.Mut)
            {
                Report(DiagnosticCodes.RouteFunctionWrong, parameter.NameSpan, "A route function has no 'mut' parameters: nothing it changes reaches the caller.");
                fits = false;
            }
            else if (parameter.Type.Kind == TypeKind.Function || parameter.Type.Element?.Kind == TypeKind.Function)
            {
                Report(DiagnosticCodes.RouteFunctionWrong, parameter.NameSpan, "A function value cannot come from a web request, so it cannot be a parameter of a route function.");
                fits = false;
            }
        }

        return fits;
    }

    private List<RouteInput> CheckInputs(RouteLineSyntax line, string method, RouteAddress address, FunctionSymbol function)
    {
        var used = new Dictionary<string, WebInputSource>(StringComparer.Ordinal);
        foreach (string name in address.Names)
        {
            if (!used.TryAdd(name, WebInputSource.Path))
            {
                Report(DiagnosticCodes.RouteNameNotFound, line.Address.Span, $"{{{name}}} stands twice in the address; each parameter is filled once.");
            }
        }

        foreach (RouteQuery query in address.Query)
        {
            used[query.Parameter] = WebInputSource.Query;
        }

        var inputs = new List<RouteInput>();
        foreach (ParameterSymbol parameter in function.Parameters)
        {
            ParameterSourceSyntax? source = parameter.Declaration is { } declaration ? ParameterSourceSyntax.Of(declaration) : null;
            bool inAddress = used.TryGetValue(parameter.Name, out WebInputSource place);
            if (source is { IsForm: false } header && !inAddress)
            {
                string key = header.HeaderName!.Token.TextValue ?? string.Empty;
                if (!IsHeaderName(key))
                {
                    Report(DiagnosticCodes.RouteValueTypeWrong, header.HeaderName.Span, $"'{key}' is not a header name; a header name holds letters, digits and !#$%&'*+-.^_`|~.");
                }

                inputs.Add(ValueInput(parameter, WebInputSource.Header, key, optionalAllowed: true));
            }
            else if (source is not null && inAddress)
            {
                Report(DiagnosticCodes.RouteNameNotFound, source.Value.Node.Span, $"'{parameter.Name}' is already filled from the address, so it cannot also come from '{TextOf(source.Value.Word)}'.");
            }
            else if (inAddress)
            {
                inputs.Add(ValueInput(parameter, place, place == WebInputSource.Query ? address.Query.First(q => q.Parameter == parameter.Name).Key : parameter.Name,
                    optionalAllowed: place == WebInputSource.Query));
            }
            else if (source is null && FileRouteInput(parameter) is { } fileInput)
            {
                inputs.Add(fileInput);
            }
            else if (source is null && _serve?.Settings is { } settings && parameter.Type == settings)
            {
                inputs.Add(new RouteInput(parameter, WebInputSource.Service, WebSiteNames.SettingsKey, parameter.Type, IsOptional: false));
            }
            else if (PageInput(parameter, source) is { } page)
            {
                inputs.Add(page);
            }
            else if (source is { IsForm: true } || (IsBodyRecord(parameter.Type) && !AccountTypes.IsUser(parameter.Type)))
            {
                inputs.Add(BodyInput(parameter, source is { IsForm: true } ? WebInputSource.Form : WebInputSource.Json));
            }
            else if (RouteServices.Find(parameter.Type) is { } service)
            {
                inputs.Add(new RouteInput(parameter, WebInputSource.Service, service.Name, parameter.Type, IsOptional: false));
            }
            else if (!parameter.Type.IsError)
            {
                Report(DiagnosticCodes.RouteParameterNotFilled, parameter.NameSpan,
                    $"Nothing fills '{parameter.Name}': the address has no {{{parameter.Name}}}, it is not marked 'header \"Name\"', it is not a record that comes as the body, and {parameter.Type} is not a type the framework hands over ({string.Join(", ", RouteServices.Known.Select(static s => s.Name))}).");
            }
        }

        foreach (string name in used.Keys.Where(name => !function.Parameters.Any(p => p.Name == name)))
        {
            Report(DiagnosticCodes.RouteNameNotFound, line.Address.Span, $"{{{name}}} fills no parameter: {function.Name} has no parameter named '{name}'.");
        }

        CheckAccountInputs(inputs);
        RouteInput[] bodies = [.. inputs.Where(static i => i.Source is WebInputSource.Json or WebInputSource.Form)];
        if (bodies.Length > 1)
        {
            Report(DiagnosticCodes.RouteBodyWrong, bodies[1].Parameter.NameSpan,
                $"A request has one body, and '{bodies[0].Parameter.Name}' already is it. Put the values into one record.");
        }
        else if (bodies.Length == 1 && method is "GET" or "DELETE")
        {
            Report(DiagnosticCodes.RouteBodyWrong, bodies[0].Parameter.NameSpan,
                $"A {method.ToLowerInvariant()} request has no body, so '{bodies[0].Parameter.Name}' cannot be filled. Use post or put, or take the values from the address.");
        }

        CheckUploadRoute(line, method, inputs);
        return inputs;
    }

    private RouteInput ValueInput(ParameterSymbol parameter, WebInputSource source, string key, bool optionalAllowed)
    {
        AgniType type = parameter.Type;
        bool optional = type.Kind == TypeKind.Option && type.Element is not null;
        AgniType value = optional ? type.Element! : type;
        if (optional && !optionalAllowed)
        {
            Report(DiagnosticCodes.RouteValueTypeWrong, parameter.NameSpan, $"A value of the path is always there, so '{parameter.Name}' cannot be {type}. Write {value}.");
        }
        else if (!value.IsError && value.Kind == TypeKind.Secret && source != WebInputSource.Header)
        {
            Report(DiagnosticCodes.RouteValueTypeWrong, parameter.NameSpan,
                $"An address is written into logs, browser histories and links, so '{parameter.Name}' cannot be a Secret there. Send a Secret in a header or in the body.");
        }
        else if (!value.IsError && value.Kind != TypeKind.Secret && !IsSimpleValue(value) && !IsCheckedValue(value))
        {
            Report(DiagnosticCodes.RouteValueTypeWrong, parameter.NameSpan,
                $"'{parameter.Name}' comes from the {(source == WebInputSource.Header ? "header" : source == WebInputSource.Query ? "query" : "path")} as text, so it is Int, Float, Bool, Text, a range type, a choice without fields or a checked type such as Email or Date{(source == WebInputSource.Header ? " or Secret" : string.Empty)}, not {value}.");
        }

        return new RouteInput(parameter, source, key, value, optional);
    }

    private RouteInput BodyInput(ParameterSymbol parameter, WebInputSource source)
    {
        if (!IsBodyRecord(parameter.Type))
        {
            Report(DiagnosticCodes.RouteBodyWrong, parameter.NameSpan, $"The body is a record, but '{parameter.Name}' is {parameter.Type}.");
        }
        else if (source == WebInputSource.Json && JsonTypeProblem(parameter.Type) is { } problem)
        {
            Report(DiagnosticCodes.RouteBodyWrong, parameter.NameSpan, problem);
        }
        else if (source == WebInputSource.Form && parameter.Type.Data!.Cases[0].Fields.FirstOrDefault(static field => !IsFormValue(field.Type)) is { } field)
        {
            Report(DiagnosticCodes.RouteBodyWrong, parameter.NameSpan,
                $"A form sends plain values, but the field '{field.Name}' of {parameter.Type} is {field.Type}. Use Int, Float, Bool, Text, a range type, a choice without fields or a checked type, or leave out 'form' to read the body as JSON.");
        }

        return new RouteInput(parameter, source, parameter.Name, parameter.Type, IsOptional: false);
    }

    private static bool IsBodyRecord(AgniType type) =>
        type.Kind == TypeKind.Record && type.Data is { IsBuiltIn: false, IsKeeper: false } data && data.Arguments.Count == 0;

    private static bool IsFormValue(AgniType type) =>
        type.IsError || (type.Kind == TypeKind.Option && type.Element is { } element ? element : type) is var plain && (IsSimpleValue(plain) || IsCheckedValue(plain) || plain.Kind == TypeKind.Secret);

    private static bool IsCheckedValue(AgniType type) => type.Kind == TypeKind.CheckedText;

    private static bool IsSimpleValue(AgniType type) => type.Kind switch
    {
        TypeKind.IntType or TypeKind.FloatType or TypeKind.Bool or TypeKind.Text => true,
        TypeKind.Range => type.Base is { } plain && IsSimpleValue(plain),
        TypeKind.Choice => type.Data is { IsBuiltIn: false } data && data.Arguments.Count == 0 && JsonTypes.IsPlainChoice(data),
        _ => false,
    };

    private static bool IsHeaderName(string name) =>
        name.Length > 0 && name.All(static c => char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c, StringComparison.Ordinal));
}
