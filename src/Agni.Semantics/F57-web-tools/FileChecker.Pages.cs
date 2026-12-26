using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private const string CutExample = "page.cut(rows, fn(item: Item) -> Int { return item.id })";

    private DataTypeSymbol? _pageDefinition;

    private void DeclarePages()
    {
        if (!IsWeb)
        {
            return;
        }

        bool request = WantsBuiltInType(PageNames.RequestName);
        if (request)
        {
            DeclareBuiltInRecord(PageNames.RequestName, [],
                (PageNames.AfterField, AgniType.IntType), (PageNames.RowsField, AgniType.IntType), (PageNames.FetchField, AgniType.IntType));
        }

        if ((request || WantsBuiltInType(PageNames.PageName)) && WantsBuiltInType(PageNames.PageName, written: false))
        {
            AgniType item = AgniType.ForTypeParameter("T", 0);
            _pageDefinition = DeclareBuiltInRecord(PageNames.PageName, [item],
                (PageNames.ItemsField, CollectionTypes.ListOf(item)), (PageNames.NextField, BuiltInTypes.OptionOf(AgniType.IntType)));
        }
    }

    private bool WantsBuiltInType(string name, bool written = true) =>
        !IsOwnTypeName(name) && !_cases.ContainsKey(name)
        && (!written || _tree.Root.DescendantTokens().Any(token => token.Kind == TokenKind.TypeName && TextOf(token) == name));

    private DataTypeSymbol DeclareBuiltInRecord(string name, IReadOnlyList<AgniType> parameters, params (string Name, AgniType Type)[] fields)
    {
        if (_fileScope.Modules?.BuiltInRecords.GetValueOrDefault(name) is not { } made)
        {
            var data = new DataTypeSymbol(name, AgniType.ForData(TypeKind.Record, name), isPublic: true, declaration: null, default)
            {
                TypeParameters = parameters,
            };
            made = new CaseSymbol(name, data, 0, null, default);
            data.Add(made);
            for (int at = 0; at < fields.Length; at++)
            {
                made.Add(new FieldSymbol(fields[at].Name, fields[at].Type, made, at, null, default));
            }

            _fileScope.Modules?.BuiltInRecords.Add(name, made);
        }

        _dataTypes[name] = made.Owner;
        _cases[name] = made;
        return made.Owner;
    }

    private AgniType CheckPageCall(SyntaxNode call, SyntaxToken nameToken, SyntaxNode[] arguments)
    {
        string name = TextOf(nameToken);
        if (!string.Equals(name, PageNames.CutName, StringComparison.Ordinal))
        {
            return RefuseCut(nameToken.Span, arguments,
                $"A PageRequest has the fields after, rows and fetch and one function, 'cut'; it has no '{name}'. Make the page with '{CutExample}'.");
        }

        if (_pageDefinition is null)
        {
            return RefuseCut(nameToken.Span, arguments,
                $"This program declares its own type Page, so 'cut' cannot give back the built-in Page<T>. Rename your own type, then write '{CutExample}'.");
        }

        if (arguments.Length != 2 || arguments.Any(argument => LabelOf(argument) is not null)
            || TreeReader.FirstExpression(arguments[0]) is not { } rows || TreeReader.FirstExpression(arguments[1]) is not { } key)
        {
            return RefuseCut(call.ChildNode(SyntaxKind.ArgumentList)?.Span ?? nameToken.Span, arguments,
                $"'cut' takes two values without names: the rows read for the page and a function that gives the marker of a row, as in '{CutExample}'.");
        }

        AgniType read = CheckValue(rows);
        if (read.IsError)
        {
            CheckValue(key, AgniType.Error);
            return AgniType.Error;
        }

        if (read.Kind != TypeKind.List || read.Element is not { } item)
        {
            CheckValue(key, AgniType.Error);
            Report(PageCodes.PageCutWrong, rows.Span, $"The first value of 'cut' is the list of rows read for the page, not {read}. Write '{CutExample}'.");
            return AgniType.Error;
        }

        if (CollectionTypes.ContainsTypeParameter(item))
        {
            CheckValue(key, AgniType.Error);
            Report(PageCodes.PageCutWrong, rows.Span, $"'cut' makes the page of one known row type, but {read} holds a type parameter. Cut the page in the route function, where the row type is known.");
            return AgniType.Error;
        }

        AgniType wanted = CollectionTypes.FunctionOf([item], AgniType.IntType);
        AgniType given = CheckValue(key, wanted);
        if (given.IsError)
        {
            return AgniType.Error;
        }

        if (given != wanted)
        {
            Report(PageCodes.PageCutWrong, key.Span,
                $"The second value of 'cut' is a function that takes one {item} and gives back its marker, an Int that rises from row to row, such as its id: {wanted}, not {given}. Write '{CutExample}'.");
            return AgniType.Error;
        }

        _symbols[call] = PageNames.Cut;
        return _pageDefinition.Apply([item]);
    }

    private AgniType RefuseCut(TextSpan at, SyntaxNode[] arguments, string message)
    {
        CheckArgumentsQuietly(arguments);
        Report(PageCodes.PageCutWrong, at, message);
        return AgniType.Error;
    }

    private static RouteInput? PageInput(ParameterSymbol parameter, ParameterSourceSyntax? source) =>
        source is null && PageNames.IsRequest(parameter.Type)
            ? new RouteInput(parameter, WebInputSource.Page, PageNames.InputKey, parameter.Type, IsOptional: false)
            : null;

    private void CheckRoutePages(RouteLineSyntax line, RouteAddress address, IReadOnlyList<RouteInput> inputs)
    {
        RouteInput[] pages = [.. inputs.Where(static input => input.Source == WebInputSource.Page)];
        SyntaxNode? rows = line.Limits?.ChildNodes()
            .Where(static node => node.Kind == SyntaxKind.RouteLimit)
            .FirstOrDefault(node => TextOf((SyntaxToken)node.Children[0]) == PageNames.RowsField);
        bool rowsRefused = rows is not null && _diagnostics.Exists(d => d.Code == DiagnosticCodes.RouteLimitWrong.Code && d.Location.Span.Start >= line.Limits!.Span.Start && d.Location.Span.Start < line.Limits.Span.End);
        if (rows is not null && pages.Length == 0 && !rowsRefused)
        {
            Report(PageCodes.RowsWithoutPage, rows.Span,
                "'rows:' limits how many rows one page of a list holds, but this route gives no page. Ask for 'page: PageRequest', read 'most: page.fetch' rows and give back 'page.cut(rows, ...)', or remove 'rows:'.");
        }

        foreach (RouteInput form in inputs.Where(static input => input.Source == WebInputSource.Form && PageNames.IsRequest(input.Parameter.Type)))
        {
            Report(PageCodes.PageMadeByHand, form.Parameter.NameSpan,
                $"A form would let the visitor choose how many rows '{form.Parameter.Name}' reads. Leave out 'form': a PageRequest comes from '?after=...&rows=...', checked against the route's 'with rows:'.");
        }

        if (pages.Length > 1)
        {
            Report(PageCodes.PageQueryTaken, pages[1].Parameter.NameSpan,
                $"A request has one page, and '{pages[0].Parameter.Name}' already is it. Ask for one PageRequest.");
        }

        if (pages.Length > 0 && address.Query.FirstOrDefault(static query => PageNames.QueryKeys.Contains(query.Key)) is { } taken)
        {
            Report(PageCodes.PageQueryTaken, line.Address.Span,
                $"'{taken.Key}' in the query belongs to the page: the visitor writes '?after=...&rows=...' for '{pages[0].Parameter.Name}'. Give the value '{taken.Parameter}' another name in the address.");
        }
    }

    private void CheckPagePlaces() => ReportMadeOutsideTests(PageCodes.PageMadeByHand, [.. PagesMade()]);

    private void ReportMadeOutsideTests(DiagnosticCodeInfo code, List<(SyntaxNode Node, TextSpan At, string Message)> made)
    {
        if (made.Count == 0)
        {
            return;
        }

        FunctionSymbol[] functions = [.. _functions.Concat(_dataTypes.Values.SelectMany(static d => d.Members).Select(static m => m.Function))];
        HashSet<FunctionSymbol> reached = ReachedFromOutside(functions, functions.Where(static f => f.Declaration is { } node && (RouteLineSyntax.Of(node) is not null || AccountMessageLineSyntax.Of(node) is not null)));
        var allowed = new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance);
        foreach (SyntaxNode place in _tests.Select(static t => t.Declaration).OfType<SyntaxNode>()
            .Concat(functions.Where(f => !reached.Contains(f)).Select(static f => f.Declaration).OfType<SyntaxNode>()))
        {
            allowed.UnionWith(place.DescendantNodesAndSelf());
        }

        foreach ((_, TextSpan at, string message) in made.Where(m => !allowed.Contains(m.Node)).OrderBy(static m => m.At.Start))
        {
            Report(code, at, message);
        }
    }

    private IEnumerable<(SyntaxNode Node, TextSpan At, string Message)> PagesMade()
    {
        foreach (SyntaxNode node in _tree.Root.DescendantNodesAndSelf())
        {
            if (node.Kind == SyntaxKind.CallExpression && _symbols.GetValueOrDefault(node) is CaseSymbol { Owner: { } owner } && (PageNames.IsRequest(owner.Type) || PageNames.IsPage(owner.Type)))
            {
                yield return (node, new CallSyntax(node).Callee.Span, MadeByHand(PageNames.IsRequest(owner.Type)));
            }
            else if (ReadType(node) is { } read && HoldsPage(read))
            {
                yield return (node, new CallSyntax(node).Callee.Span, MadeByHand(PageNames.IsRequest(read)));
            }
            else if (ChangedPart(node) is { } changed && ChangedBuiltIn(changed, static type => PageNames.IsRequest(type) || PageNames.IsPage(type)) is { } page)
            {
                yield return (node, changed.Span, $"A {(PageNames.IsRequest(page) ? PageNames.RequestName : PageNames.PageName)} stays as the framework made it, so its fields are only read. Change it only in a 'test' block.");
            }
        }
    }

    private static string MadeByHand(bool request) =>
        request
            ? "A PageRequest comes from the visitor's '?after=...&rows=...', checked against the route's 'with rows:'; the program never makes one. Ask for 'page: PageRequest' in the route function, or make one only in a 'test' block."
            : $"A Page is made by '{CutExample}', which checks that the markers rise so no row is skipped or repeated. Make one by hand only in a 'test' block.";

    private AgniType? ReadType(SyntaxNode node) =>
        node.Kind != SyntaxKind.CallExpression ? null
        : _jsonCalls.TryGetValue(node, out JsonCall? json) ? json.Reads ? json.Type : null
        : _settingsCalls.TryGetValue(node, out SettingsCall? settings) ? settings.Type
        : _databaseCalls.TryGetValue(node, out DatabaseCall? database) ? database.Row
        : _webParts.CallUses.TryGetValue(node, out WebCallUse? web) ? web.Answer
        : null;

    private SyntaxNode? ChangedPart(SyntaxNode node) => node.Kind switch
    {
        SyntaxKind.AssignmentStatement => node.ChildNodes().FirstOrDefault(),
        SyntaxKind.Argument when new ArgumentSyntax(node).Marker is { Kind: TokenKind.MutKeyword, IsMissing: false } => TreeReader.FirstExpression(node),
        SyntaxKind.CallExpression when _symbols.GetValueOrDefault(node) is FunctionSymbol { ChangesOwner: true }
            && new CallSyntax(node).Callee is { Kind: SyntaxKind.FieldAccessExpression } callee => new FieldAccessSyntax(callee).Target,
        _ => null,
    };

    private AgniType? ChangedBuiltIn(SyntaxNode changed, Func<AgniType, bool> isBuiltIn)
    {
        for (SyntaxNode part = TreeReader.Unwrap(changed); part.Kind == SyntaxKind.FieldAccessExpression;)
        {
            part = TreeReader.Unwrap(new FieldAccessSyntax(part).Target);
            AgniType type = TypeOfRecorded(part);
            if (isBuiltIn(type))
            {
                return type;
            }
        }

        return null;
    }

    private static bool HoldsPage(AgniType type) =>
        PageNames.IsRequest(type) || PageNames.IsPage(type)
        || new[] { type.Element, type.Key, type.Failure }.OfType<AgniType>().Concat(type.Data?.Arguments ?? []).Any(HoldsPage);
}
