using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private const string MainName = "main";

    private static readonly string[] LaterFeatureTypes = ["List", "Map", "Set", "Result", BuiltIns.SeqName];

    private readonly SyntaxTree _tree;
    private readonly SourceFile _file;
    private readonly CancellationToken _cancellationToken;
    private readonly List<Diagnostic> _diagnostics = [];
    private readonly Dictionary<SyntaxNode, AgniType> _types = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SyntaxNode, Symbol> _symbols = new(ReferenceEqualityComparer.Instance);
    private readonly List<FunctionSymbol> _functions = [];
    private readonly List<TestSymbol> _tests = [];
    private readonly Scope _fileScope = new(ScopeKind.File, null);
    private readonly HashSet<string> _unsupportedTypeNames = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TestSymbol> _testsByTitle = new(StringComparer.Ordinal);
    private readonly HashSet<SyntaxNode> _broken;
    private readonly List<ParameterRename> _parameterRenames = [];
    private readonly Dictionary<SyntaxNode, List<SyntaxToken>> _matchingLabels = new(ReferenceEqualityComparer.Instance);

    private readonly HashSet<string> _lostDeclarationNames;
    private readonly bool _hasStrayLines;

    private Scope _scope;
    private BodyContext? _body;

    public FileChecker(SyntaxTree tree, ModuleScope? modules, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _cancellationToken = cancellationToken;
        _tree = tree;
        _file = tree.File;
        _scope = _fileScope;
        _fileScope.Modules = modules;
        _broken = BrokenSyntax.Find(tree);
        _lostDeclarationNames = LostDeclarationNames(tree);
        _hasStrayLines = tree.Root.ChildNodes().Any(n => n.Kind == SyntaxKind.SkippedTokens);
        foreach (FunctionSymbol builtIn in BuiltIns.Functions)
        {
            _fileScope.TryDeclare(builtIn);
        }
    }

    public CheckedFile Run()
    {
        var bodies = new List<(SyntaxNode Body, BodyContext Context, IReadOnlyList<ParameterSymbol> Parameters)>();
        CollectUnsupportedTypeNames();
        CheckDatabasePackageUses();
        DeclareForeignObjectNames();
        DeclareRangeTypes();
        DeclareInterfaceNames();
        DeclareDataTypes(bodies);
        DeclareCreated();
        DeclareFileRouteNames();
        DeclarePages();
        DeclareAccountTypes();
        foreach (SyntaxNode item in _tree.Root.ChildNodes())
        {
            _cancellationToken.ThrowIfCancellationRequested();
            switch (item.Kind)
            {
                case SyntaxKind.FunctionDeclaration:
                    DeclareFunction(item, bodies);
                    break;
                case SyntaxKind.TestDeclaration:
                    DeclareTest(item, bodies);
                    break;
                case SyntaxKind.ForeignDeclaration:
                    DeclareForeign(item);
                    break;
                default:
                    break;
            }
        }

        DeclareWebValueFunctions();
        DeclareWebSiteNames();
        DeclareWebTestNames();
        DeclareLog();
        ReportFunctionsNamedLikeMembers();
        CheckConformance();
        CheckRefines();
        CheckPendingLimits();
        CheckRangeRules();
        CheckInterfacePromises();
        foreach ((SyntaxNode body, BodyContext context, IReadOnlyList<ParameterSymbol> parameters) in bodies)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            CheckBody(body, context, parameters);
        }

        CheckKeeperInvariants();
        CheckGenericTypeRules();
        ResolveWrittenValues();
        CheckRangeLoops();
        CheckRuleCalls();
        CheckKeeperVisits();
        CheckPromiseEffects();
        CheckIntentLines();
        CheckForeignObjectRules();
        CheckProofCode();
        CheckWrittenNumbers();
        CheckNothingInstantiations();
        CheckDatabaseRules();
        CheckWebValueRules();
        CheckRoutes();
        CheckTableLines();
        CheckStaticLines();
        CheckFileAnswerValues();
        CheckAccounts();

        RenameBySymbol();
        AddLabelRenames();
        ReportMisspelledDeclarations();
        foreach ((Diagnostic error, Symbol value) in _frozenOnLets)
        {
            if (_letsThatChange.Contains(value))
            {
                _diagnostics.Remove(error);
            }
        }

        ReportLetsChangedInSeveralPlaces();
        ReportChangedParameterLists();
        _diagnostics.RemoveAll(_returnedBranchValues.Contains);

        var result = new CheckedFile(_tree, _functions, _tests, _types, _symbols, _diagnostics) { GenericTypeRequirements = _genericRules, ParallelProviders = _parallelProviders, ParallelInterfaceUses = _parallelInterfaceUses, Effects = _effects, OwnershipLaps = _ownershipLaps, Visits = _visitReasons, Bindings = _bindings, ForeignTypeNames = [.. _foreignObjects.Where(entry => entry.Value is not null)
            .Select(entry => (new ForeignSyntax(entry.Key).TypeNameText!, entry.Value!.Name))], JsonCalls = _jsonCalls, SettingsCalls = _settingsCalls, WebCalls = _webParts, DataTypes = [.. _dataTypes.Values], Interfaces = [.. _interfaces.Values], TypeArguments = _typeArguments, GenericComparisons = _genericComparisons, RangeTypes = [.. _rangeTypes.Values.OrderBy(r => r.Declaration!.Span.Start)], RangeChecks = _rangeChecks, RangeCheckedAbove = _rangeCheckedAbove, RangeConversions = _rangeConversions, Captures = _captures, SnapshotLoops = _snapshotLoops, ParallelItemTypes = _parallelItemTypes, LetPatternSymbols = _letPatternSymbols, DatabaseCalls = _databaseCalls, DatabaseSettings = Database, DatabaseUsers = _databaseUsers, DatabaseCommands = [.. _databaseCommands.Values.OrderBy(static c => c.Span.Start)], Routes = _routes, Serve = _serve, TableLines = _tableLines, AccountsLines = _accountsLines, AccountMessage = _accountMessage, UserRoles = _userRoles };
        if (_fileScope.Modules is null)
        {
            ParallelInterfaces.Check([result], _cancellationToken);
        }

        return result;
    }

    private static HashSet<string> LostDeclarationNames(SyntaxTree tree)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (SyntaxNode skipped in tree.Root.DescendantNodesAndSelf().Where(n => n.Kind == SyntaxKind.SkippedTokens))
        {
            SyntaxToken[] tokens = [.. skipped.DescendantNodesAndSelf().SelectMany(n => n.ChildTokens()).OrderBy(t => t.Span.Start).Take(3)];
            if (tokens.Length == 3
                && tokens[0].Kind is TokenKind.Name or TokenKind.TypeName
                && tokens[1].Kind is TokenKind.Name or TokenKind.TypeName
                && tokens[2].Kind is TokenKind.OpenParen or TokenKind.OpenBrace or TokenKind.Less or TokenKind.Equal or TokenKind.Colon)
            {
                names.Add(tree.TextOf(tokens[1]));
            }
        }

        return names;
    }

    private void CollectUnsupportedTypeNames()
    {
        foreach (SyntaxNode item in _tree.Root.ChildNodes())
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (item.Kind != SyntaxKind.NotYetSupported)
            {
                continue;
            }

            SyntaxToken? keyword = TreeReader.FirstTokenOf(
                item,
                TokenKind.RecordKeyword,
                TokenKind.ChoiceKeyword,
                TokenKind.InterfaceKeyword,
                TokenKind.TypeKeyword);
            if (keyword is null)
            {
                continue;
            }

            bool afterKeyword = false;
            foreach (SyntaxToken token in item.ChildTokens())
            {
                if (afterKeyword && token.Kind == TokenKind.TypeName)
                {
                    _unsupportedTypeNames.Add(TextOf(token));
                    break;
                }

                afterKeyword |= token == keyword;
            }
        }
    }

    private void DeclareFunction(SyntaxNode node, List<(SyntaxNode, BodyContext, IReadOnlyList<ParameterSymbol>)> bodies)
    {
        SyntaxToken? nameToken = TreeReader.NameToken(node);
        if (TreeReader.FirstTokenOf(node, TokenKind.MutKeyword) is { } mutKeyword)
        {
            ReportMutFunctionOutsideRecord(mutKeyword);
        }

        List<AgniType> typeParameters = DeclareTypeParameters(node);
        _typeParameters = typeParameters;

        var parameters = new List<ParameterSymbol>();
        SyntaxNode? parameterList = node.ChildNode(SyntaxKind.ParameterList);
        if (parameterList is not null)
        {
            foreach (SyntaxNode parameter in parameterList.ChildNodes().Where(n => n.Kind == SyntaxKind.Parameter))
            {
                parameters.Add(DeclareParameterSymbol(parameter, node));
            }
        }

        AgniType returnType = AgniType.Nothing;
        SyntaxNode? returnTypeNode = node.ChildNode(SyntaxKind.ReturnType);
        if (returnTypeNode?.ChildNode(SyntaxKind.TypeReference) is { } typeReference)
        {
            returnType = ResolveType(typeReference);
            if (returnType == AgniType.Nothing && !_broken.Contains(returnTypeNode))
            {
                ReportNothingWritten(returnTypeNode, parameterList);
            }
        }

        bool isPublic = TreeReader.Has(node, TokenKind.PubKeyword);
        if (isPublic)
        {
            CheckPublicSignature(node, returnTypeNode, parameters, returnType);
        }

        string name = nameToken is null || nameToken.IsMissing ? string.Empty : TextOf(nameToken);
        if (nameToken is not null)
        {
            CheckNameStyle(nameToken, "a function", _tree.Root, 0, safeToRename: !isPublic);
        }

        bool isAsync = CheckAsyncHeader(node, parameters, changesOwner: false, returnType);
        if (string.Equals(name, MainName, StringComparison.Ordinal))
        {
            CheckMainShape(parameters, parameterList, returnType, returnTypeNode);
        }

        _typeParameters = [];
        var function = new FunctionSymbol(
            name,
            parameters,
            returnType,
            isPublic,
            node,
            nameToken?.Span ?? node.Span)
        {
            IsAsync = isAsync,
            TypeParameters = typeParameters,
        };
        _symbols[node] = function;
        bool headerBroken = IsHeaderBroken(node, parameterList, returnTypeNode);
        if (headerBroken)
        {
            _brokenBindings.Add(function);
        }

        if (name.Length > 0)
        {
            if (_fileScope.Lookup(name) is FunctionSymbol open && (BlockLeftOpen(node) || BlockLeftOpen(open.Declaration)))
            {
                _brokenBindings.Add(function);
            }
            else if (_fileScope.Lookup(name) is FunctionSymbol earlier)
            {
                string message = earlier.IsBuiltIn
                    ? $"'{name}' is the name of a built-in function; choose another name."
                    : string.Equals(name, MainName, StringComparison.Ordinal)
                        ? "A program has exactly one 'main', where it starts; this file already declares one. Rename or remove one of them."
                        : $"A function named '{name}' is already declared in this file; Agni has no overloading, so rename one of them.";
                Report(
                    DiagnosticCodes.FunctionDeclaredTwice,
                    nameToken!.Span,
                    message,
                    earlier.IsBuiltIn ? null : [Related(earlier.NameSpan, "the first one is here")]);
            }
            else
            {
                if (_fileScope.Modules?.Contains(name) == true)
                {
                    Report(DiagnosticCodes.ModuleNameConflict, nameToken!.Span,
                        $"'{name}' is already the name of a module used by this file, so '{name}(...)' and '{name}.' would mean two things.",
                        fixes: [new SuggestedFix("Rename the local declaration that shares a name with an imported module",
                            [new TextEdit(Location(nameToken.Span), name + "_value")], isMachineSafe: false)]);
                }

                _fileScope.TryDeclare(function);
                _functions.Add(function);
            }
        }

        if (TreeReader.Block(node) is { } body)
        {
            bodies.Add((body, new BodyContext(function.Name, headerBroken ? AgniType.Error : returnType, IsTest: false, node, nameToken) { HeaderBroken = headerBroken, IsAsync = isAsync, TypeParameters = typeParameters }, parameters));
        }
    }

    private static bool BlockLeftOpen(SyntaxNode? declaration) =>
        declaration is not null && TreeReader.Block(declaration) is { LastToken.IsMissing: true };

    private bool IsHeaderBroken(SyntaxNode node, SyntaxNode? parameterList, SyntaxNode? returnTypeNode) =>
        parameterList is null
        || _broken.Contains(parameterList)
        || (returnTypeNode is not null && _broken.Contains(returnTypeNode))
        || node.Children.Any(c => c is SyntaxNode { Kind: SyntaxKind.SkippedTokens } or SyntaxToken { IsMissing: true })
        || TreeReader.Block(node) is { Children: [SyntaxToken { IsMissing: true }, ..] };

    private void ReportNothingWritten(SyntaxNode returnTypeNode, SyntaxNode? parameterList)
    {
        int start = parameterList is { LastToken.IsMissing: false } ? parameterList.Span.End : returnTypeNode.Span.Start;
        var removal = TextSpan.FromBounds(start, returnTypeNode.Span.End);
        Report(
            DiagnosticCodes.NothingReturnWritten,
            returnTypeNode.Span,
            "A function that gives nothing back has no '-> Type'; '-> Nothing' is not written.",
            fixes: [new SuggestedFix("Remove '-> Nothing'", [new TextEdit(Location(removal), string.Empty)], isMachineSafe: true)]);
    }

    private void CheckMainShape(
        List<ParameterSymbol> parameters,
        SyntaxNode? parameterList,
        AgniType returnType,
        SyntaxNode? returnTypeNode)
    {
        if (parameters.Count > 0 && parameterList is not null && !_broken.Contains(parameterList))
        {
            Report(
                DiagnosticCodes.MainShape,
                parameterList.Span,
                "'main' takes no parameters. It is written 'fn main()' or 'fn main() -> Int'.");
        }

        if (returnTypeNode is not null && !_broken.Contains(returnTypeNode) && returnType.Kind is not (TypeKind.IntType or TypeKind.Nothing or TypeKind.Error))
        {
            Report(
                DiagnosticCodes.MainShape,
                returnTypeNode.Span,
                $"'main' gives back nothing or an Int, which becomes the exit code; it cannot give back {returnType}.");
        }
    }

    private ParameterSymbol DeclareParameterSymbol(SyntaxNode parameter, SyntaxNode function)
    {
        SyntaxToken? nameToken = TreeReader.NameToken(parameter);
        ParameterMarker marker = TreeReader.FirstTokenOf(parameter, TokenKind.MutKeyword, TokenKind.OwnedKeyword)?.Kind switch
        {
            TokenKind.MutKeyword => ParameterMarker.Mut,
            TokenKind.OwnedKeyword => ParameterMarker.Owned,
            _ => ParameterMarker.None,
        };
        AgniType type = parameter.ChildNode(SyntaxKind.TypeReference) is { } typeReference
            ? ResolveValueSlotType(typeReference, "A parameter")
            : AgniType.Error;
        string name = nameToken is null || nameToken.IsMissing ? string.Empty : TextOf(nameToken);
        if (nameToken is not null)
        {
            CheckNameStyle(nameToken, "a parameter", function, function.Span.Start, safeToRename: true, parameter);
        }

        var symbol = new ParameterSymbol(name, type, marker, parameter, nameToken?.Span ?? parameter.Span);
        _symbols[parameter] = symbol;
        return symbol;
    }

    private void DeclareTest(SyntaxNode node, List<(SyntaxNode, BodyContext, IReadOnlyList<ParameterSymbol>)> bodies)
    {
        SyntaxNode? titleNode = node.ChildNodes().FirstOrDefault(n => n.Kind is SyntaxKind.LiteralExpression or SyntaxKind.TextExpression);
        string title = string.Empty;
        if (titleNode is not null)
        {
            if (titleNode.Kind == SyntaxKind.LiteralExpression)
            {
                title = titleNode.ChildTokens().FirstOrDefault()?.Token.TextValue ?? string.Empty;
            }
            else if (!_broken.Contains(titleNode))
            {
                Report(
                    DiagnosticCodes.TestNameNotFixed,
                    titleNode.Span,
                    "A test's name is fixed text, so the test can always be found by its name; it cannot insert values with '{ }'.");
            }
        }

        var test = new TestSymbol(title, node, titleNode?.Span ?? node.Span);
        _symbols[node] = test;
        _tests.Add(test);
        if (titleNode is { Kind: SyntaxKind.LiteralExpression } && !_broken.Contains(titleNode) && !_testsByTitle.TryAdd(title, test))
        {
            Report(
                DiagnosticCodes.TestNameUsedTwice,
                titleNode.Span,
                $"Another test in this file is already named \"{title}\"; every test needs its own name.",
                [Related(_testsByTitle[title].NameSpan, "the first test with this name is here")]);
        }
        if (TreeReader.Block(node) is { } body)
        {
            bodies.Add((body, new BodyContext("test", AgniType.Nothing, IsTest: true, node, null) { IsAsync = true }, []));
        }
    }

    private AgniType ResolveType(SyntaxNode typeReference)
    {
        if (typeReference.Children.Count > 0 && typeReference.Children[0] is SyntaxToken { Kind: TokenKind.FnKeyword })
        {
            return _broken.Contains(typeReference) ? AgniType.Error : ResolveFunctionType(typeReference);
        }

        SyntaxToken? nameToken = TreeReader.NameToken(typeReference);
        if (nameToken is null || nameToken.IsMissing || _broken.Contains(typeReference))
        {
            return AgniType.Error;
        }

        if (typeReference.ChildToken(TokenKind.Dot) is not null)
        {
            AgniType qualified = ResolveModuleType(typeReference, nameToken);
            return TreeReader.Has(typeReference, TokenKind.Question) ? MayBeAbsentType(typeReference, qualified) : qualified;
        }

        string name = TextOf(nameToken);
        AgniType inner = string.Equals(name, BuiltInTypes.ResultName, StringComparison.Ordinal)
            ? ResolveResultType(typeReference)
            : ResolvePlainType(typeReference, nameToken, name);
        return TreeReader.Has(typeReference, TokenKind.Question) ? MayBeAbsentType(typeReference, inner) : inner;
    }

    private AgniType ResolvePlainType(SyntaxNode typeReference, SyntaxToken nameToken, string name)
    {
        if (string.Equals(name, BuiltIns.SeqName, StringComparison.Ordinal))
        {
            return ResolveSequenceType(typeReference);
        }

        if (ResolveF11Type(typeReference, nameToken, name) is { } f11Type)
        {
            return f11Type;
        }

        if (_foreignObjectNames.TryGetValue(name, out ForeignObjectType? foreignObject))
        {
            return ResolveForeignObject(typeReference, foreignObject);
        }

        if (LaterFeatureTypes.Contains(name))
        {
            ReportNotYetSupported(typeReference.Span, $"The type '{_tree.TextOf(typeReference)}' is");
            return AgniType.Error;
        }

        if (string.Equals(name, BuiltInTypes.ForeignErrorName, StringComparison.Ordinal))
        {
            return BuiltInTypes.ForeignError;
        }

        if (IsDatabaseTypeName(name))
        {
            return string.Equals(name, DatabaseTypes.DatabaseName, StringComparison.Ordinal) ? AgniType.Database : BuiltInTypes.DatabaseError;
        }

        if (IsJsonTypeName(name))
        {
            return string.Equals(name, JsonTypes.ErrorName, StringComparison.Ordinal) ? BuiltInTypes.JsonError : BuiltInTypes.JsonProblem;
        }

        if (AgniType.FromName(name) is { } builtIn)
        {
            return builtIn;
        }

        if (_interfaces.TryGetValue(name, out InterfaceSymbol? iface))
        {
            _symbols[typeReference] = iface;
            return iface.Type;
        }

        if (_dataTypes.TryGetValue(name, out DataTypeSymbol? data))
        {
            _symbols[typeReference] = data;
            return data.Type;
        }

        if (_rangeTypes.TryGetValue(name, out RangeTypeSymbol? range))
        {
            _symbols[typeReference] = range;
            return range.Type;
        }

        if (_unsupportedTypeNames.Contains(name))
        {
            return AgniType.Error;
        }

        if (SettingsTypeNamed(name) is { } settingsError && typeReference.ChildNode(SyntaxKind.TypeArgumentList) is null)
        {
            return settingsError;
        }

        if (CallErrorTypeNamed(name) is { } callError && typeReference.ChildNode(SyntaxKind.TypeArgumentList) is null)
        {
            return callError;
        }

        if (FileRouteTypeNamed(name) is { } fileType && typeReference.ChildNode(SyntaxKind.TypeArgumentList) is null)
        {
            return fileType;
        }

        if (typeReference.ChildNode(SyntaxKind.TypeArgumentList) is null && WebTestTypeNamed(name, typeReference) is { } testType)
        {
            return testType;
        }

        if (WebValueTypes.Find(name) is { } webValue && typeReference.ChildNode(SyntaxKind.TypeArgumentList) is null)
        {
            return webValue;
        }

        SyntaxNode? argumentList = typeReference.ChildNode(SyntaxKind.TypeArgumentList);
        SyntaxNode[] typeArguments = argumentList is null ? [] : [.. new TypeSyntax(typeReference).Arguments];
        if (TryReportForeignHabitType(typeReference, nameToken, name, argumentList, typeArguments))
        {
            return AgniType.Error;
        }

        string? capitalised = argumentList is null
            ? AgniType.Named.Select(t => t.Name).Concat(LaterFeatureTypes)
                .FirstOrDefault(known => string.Equals(known, name, StringComparison.OrdinalIgnoreCase))
            : null;
        if (capitalised is not null)
        {
            Report(
                DiagnosticCodes.UnknownType,
                nameToken.Span,
                $"Type names start with a capital letter; write '{capitalised}'.",
                fixes: [new SuggestedFix($"Write '{capitalised}'", [new TextEdit(Location(nameToken.Span), capitalised)], isMachineSafe: true)]);
            return AgniType.FromName(capitalised) ?? AgniType.Error;
        }

        if (_lostDeclarationNames.Contains(name))
        {
            return AgniType.Error;
        }

        IReadOnlyList<string> closest = NameDistance.Closest(name, AgniType.Named.Select(t => t.Name).Concat(LaterFeatureTypes).Append(DatabaseTypes.DatabaseName).Concat(_dataTypes.Keys).Concat(_rangeTypes.Keys).Concat(_interfaces.Keys));
        string message = $"There is no type named '{name}'.";
        SuggestedFix? fix = null;
        if (closest.Count == 1)
        {
            message += $" Did you mean '{closest[0]}'?";
            fix = new SuggestedFix(
                $"Use '{closest[0]}'",
                [new TextEdit(Location(nameToken.Span), closest[0])],
                isMachineSafe: argumentList is null
                    && (AgniType.FromName(closest[0]) is not null || _dataTypes.ContainsKey(closest[0]) || _rangeTypes.ContainsKey(closest[0]))
                    && NameDistance.Between(name, closest[0]) <= 1);
        }
        else if (closest.Count > 1)
        {
            message += $" Close names: {string.Join(", ", closest.Select(c => $"'{c}'"))}.";
        }
        else
        {
            message += " The built-in types are Int, Float, Bool, Text, Byte and Nothing.";
        }

        Report(DiagnosticCodes.UnknownType, nameToken.Span, message, fixes: fix is null ? null : [fix]);
        return AgniType.Error;
    }

    private bool TryReportForeignHabitType(
        SyntaxNode typeReference,
        SyntaxToken nameToken,
        string name,
        SyntaxNode? argumentList,
        SyntaxNode[] typeArguments)
    {
        string? message;
        SuggestedFix? fix = null;
        switch (name)
        {
            case "Array" or "Vec" or "IList" or "IEnumerable":
            {
                string item = typeArguments.Length == 1 ? TextOf(typeArguments[0]).Trim() : "Int";
                string suggested = $"List<{item}>";
                message = $"There is no type named '{name}'. Use 'List', as in '{suggested}'.";
                if (typeArguments.Length == 1)
                {
                    fix = new SuggestedFix($"Write '{suggested}'", [new TextEdit(Location(typeReference.Span), suggested)], isMachineSafe: false);
                }
                break;
            }
            case "Dict" or "Dictionary" or "HashMap":
            {
                string key = typeArguments.Length == 2 ? TextOf(typeArguments[0]).Trim() : "Text";
                string val = typeArguments.Length == 2 ? TextOf(typeArguments[1]).Trim() : "Int";
                string suggested = $"Map<{key}, {val}>";
                message = $"There is no type named '{name}'. Use 'Map', as in '{suggested}'.";
                fix = new SuggestedFix($"Write '{suggested}'", [new TextEdit(Location(typeReference.Span), suggested)], isMachineSafe: false);
                break;
            }
            case "HashSet":
            {
                string item = typeArguments.Length == 1 ? TextOf(typeArguments[0]).Trim() : "T";
                string suggested = $"Set<{item}>";
                message = $"There is no type named '{name}'. Use 'Set', as in '{suggested}'.";
                fix = new SuggestedFix($"Write '{suggested}'", [new TextEdit(Location(typeReference.Span), suggested)], isMachineSafe: false);
                break;
            }
            case "Option" or "Optional" or "Nullable":
            {
                string item = typeArguments.Length == 1 ? TextOf(typeArguments[0]).Trim() : "T";
                string suggested = $"{item}?";
                message = $"There is no type named '{name}'. Write '?' after a type for a value that may be absent (T?), as in '{suggested}'.";
                fix = new SuggestedFix($"Write '{suggested}'", [new TextEdit(Location(typeReference.Span), suggested)], isMachineSafe: false);
                break;
            }
            case "String" or "string" or "str":
                message = $"There is no type named '{name}'. Use 'Text'.";
                fix = argumentList is null ? new SuggestedFix("Write 'Text'", [new TextEdit(Location(nameToken.Span), "Text")], isMachineSafe: false) : null;
                break;
            case "Boolean" or "boolean":
                message = $"There is no type named '{name}'. Use 'Bool'.";
                fix = argumentList is null ? new SuggestedFix("Write 'Bool'", [new TextEdit(Location(nameToken.Span), "Bool")], isMachineSafe: false) : null;
                break;
            case "Double" or "Single" or "Decimal" or "double" or "f64" or "f32":
                message = $"There is no type named '{name}'. Use 'Float'.";
                fix = argumentList is null ? new SuggestedFix("Write 'Float'", [new TextEdit(Location(nameToken.Span), "Float")], isMachineSafe: false) : null;
                break;
            case "Long" or "Int64" or "Int32" or "Short" or "Integer" or "long" or "i64" or "i32" or "usize":
                message = $"There is no type named '{name}'. Use 'Int'.";
                fix = argumentList is null ? new SuggestedFix("Write 'Int'", [new TextEdit(Location(nameToken.Span), "Int")], isMachineSafe: false) : null;
                break;
            default:
                return false;
        }

        Report(DiagnosticCodes.UnknownType, nameToken.Span, message, fixes: fix is null ? null : [fix]);
        return true;
    }

    private AgniType ResolveValueSlotType(SyntaxNode typeReference, string what)
    {
        AgniType type = ResolveType(typeReference);
        if (type.Kind != TypeKind.Nothing)
        {
            return type;
        }

        ReportNothingAsValueType(typeReference, what);
        return AgniType.Error;
    }

    private void ReportNothingAsValueType(SyntaxNode typeReference, string what) =>
        Report(
            DiagnosticCodes.NothingIsNotAValueType,
            typeReference.Span,
            $"{what} cannot have the type Nothing, because no value ever has this type. Give it a real type such as Int or Text, or remove it.");

    private string TextOf(SyntaxElement element) => _tree.TextOf(element);

    private SourceLocation Location(TextSpan span) => new(_file, span);

    private RelatedLocation Related(TextSpan span, string label) => new(Location(span), label);

    private RelatedLocation Related(Symbol symbol, string label) =>
        new(new SourceLocation(_fileScope.Modules?.SourceOf(symbol, _file) ?? _file, symbol.NameSpan), label);

    private void Report(
        DiagnosticCodeInfo code,
        TextSpan span,
        string message,
        IReadOnlyList<RelatedLocation>? related = null,
        IReadOnlyList<SuggestedFix>? fixes = null) =>
        _diagnostics.Add(new Diagnostic(code.Code, Severity.Error, message, Location(span), related, fixes));

    private void ReportNotYetSupported(TextSpan span, string what) =>
        Report(
            DiagnosticCodes.NotYetSupported,
            span,
            $"{what} not yet supported in this version of the compiler; this part was not checked.");

    private sealed partial record BodyContext(string Name, AgniType ReturnType, bool IsTest, SyntaxNode Declaration, SyntaxToken? NameToken)
    {
        public SyntaxNode RuleDeclaration { get; init; } = Declaration;

        public string RuleFunction { get; init; } = Name;

        public int LoopDepth { get; set; }

        public DataTypeSymbol? Owner { get; init; }

        public bool HeaderBroken { get; init; }

        public bool IsAsync { get; init; }

        public IReadOnlyList<AgniType> TypeParameters { get; init; } = [];
    }
}
