using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private static readonly string[] BuiltInCaseNames = ["Some", "None", "Ok", "Err"];

    private readonly Dictionary<string, DataTypeSymbol> _dataTypes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CaseSymbol> _cases = new(StringComparer.Ordinal);
    private readonly HashSet<string> _memberNames = new(StringComparer.Ordinal);
    private readonly HashSet<DataTypeSymbol> _brokenData = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<string> _clashedTypeNames = new(StringComparer.Ordinal);

    private void DeclareDataTypes(List<(SyntaxNode, BodyContext, IReadOnlyList<ParameterSymbol>)> bodies)
    {
        var declared = new List<(SyntaxNode Node, DataTypeSymbol Symbol)>();
        foreach (SyntaxNode item in _tree.Root.ChildNodes().Where(n => n.Kind is SyntaxKind.RecordDeclaration or SyntaxKind.ChoiceDeclaration or SyntaxKind.KeeperDeclaration))
        {
            if (DeclareDataType(item) is { } symbol)
            {
                declared.Add((item, symbol));
            }
        }

        foreach ((SyntaxNode node, DataTypeSymbol symbol) in declared)
        {
            int before = _diagnostics.Count;
            symbol.TypeParameters = DeclareTypeParameters(node);
            if (_diagnostics.Count != before || node.ChildNode(SyntaxKind.GenericParameterList) is { } list && _broken.Contains(list))
            {
                _brokenGenericData.Add(symbol);
                _brokenData.Add(symbol);
            }
            else if (symbol is { IsPublic: true, IsKeeper: false })
            {
                CheckPublicTypeParameters(node, symbol.IsChoice ? "a public choice's type parameter" : "a public record's type parameter");
            }
        }

        foreach ((SyntaxNode node, DataTypeSymbol symbol) in declared)
        {
            _typeParameters = symbol.TypeParameters;
            if (symbol.IsChoice)
            {
                foreach (SyntaxNode caseNode in Members(node, SyntaxKind.ChoiceBody).Where(n => n.Kind == SyntaxKind.ChoiceCase))
                {
                    if (_symbols.TryGetValue(caseNode, out Symbol? found) && found is CaseSymbol caseSymbol
                        && caseNode.ChildNode(SyntaxKind.FieldList) is { } fields)
                    {
                        bool quiet = _broken.Contains(fields);
                        foreach (SyntaxNode field in fields.ChildNodes().Where(n => n.Kind == SyntaxKind.Field))
                        {
                            DeclareField(caseSymbol, field, quiet);
                        }
                    }
                }
            }
            else if (symbol.IsKeeper)
            {
                DeclareKeeperFields(node, symbol);
            }
            else if (symbol.Cases.Count == 1)
            {
                foreach (SyntaxNode field in Members(node, SyntaxKind.RecordBody).Where(n => n.Kind == SyntaxKind.Field))
                {
                    DeclareField(symbol.Cases[0], field, quiet: false);
                }
            }
        }

        _typeParameters = [];
        DataTypeSymbol[] definitions = [.. declared.Select(d => d.Symbol)];
        ReportExpandingData(definitions);
        ReportRecordsThatContainThemselves(definitions);
        DeclareInterfaceMembers();
        foreach ((SyntaxNode node, DataTypeSymbol symbol) in declared.Where(d => !d.Symbol.IsChoice))
        {
            foreach (SyntaxNode function in (symbol.IsKeeper ? node.ChildNodes() : Members(node, SyntaxKind.RecordBody)).Where(n => n.Kind == SyntaxKind.FunctionDeclaration))
            {
                DeclareMember(symbol, function, bodies);
            }
        }
    }

    private bool HasBrokenShape(SyntaxNode item)
    {
        if (item.Kind == SyntaxKind.KeeperDeclaration)
        {
            return HasBrokenKeeperShape(item);
        }

        SyntaxNode? body = item.ChildNode(SyntaxKind.RecordBody) ?? item.ChildNode(SyntaxKind.ChoiceBody);
        return body is null
            || body.ChildTokens().Any(t => t.IsMissing)
            || body.ChildNodes().Any(n => n.Kind != SyntaxKind.FunctionDeclaration && (n.Kind == SyntaxKind.SkippedTokens || _broken.Contains(n)));
    }

    private bool IsBrokenData(AgniType type) => type.Data is { } data && _brokenData.Contains(data.Definition);

    private static IEnumerable<SyntaxNode> Members(SyntaxNode declaration, SyntaxKind bodyKind) =>
        declaration.ChildNode(bodyKind)?.ChildNodes() ?? [];

    private DataTypeSymbol? DeclareDataType(SyntaxNode item)
    {
        SyntaxToken? nameToken = TreeReader.NameToken(item);
        if (nameToken is null || nameToken.IsMissing)
        {
            return null;
        }

        bool isChoice = item.Kind == SyntaxKind.ChoiceDeclaration;
        bool isKeeper = item.Kind == SyntaxKind.KeeperDeclaration;
        string name = TextOf(nameToken);
        if (nameToken.Kind == TokenKind.Name)
        {
            ReportTypeNameStyle(nameToken, isChoice ? "a choice" : isKeeper ? "a keeper" : "a record");
        }

        var symbol = new DataTypeSymbol(
            name,
            AgniType.ForData(isChoice ? TypeKind.Choice : TypeKind.Record, name),
            TreeReader.Has(item, TokenKind.PubKeyword),
            item,
            nameToken.Span)
        {
            IsKeeper = isKeeper,
        };
        _symbols[item] = symbol;
        if (HasBrokenShape(item))
        {
            _brokenData.Add(symbol);
        }

        bool claimed = ClaimTypeName(name, nameToken.Span);
        if (claimed)
        {
            _dataTypes[name] = symbol;
        }

        if (!isChoice)
        {
            var only = new CaseSymbol(name, symbol, 0, item, nameToken.Span);
            symbol.Add(only);
            if (claimed)
            {
                _cases[name] = only;
            }

            return symbol;
        }

        foreach (SyntaxNode caseNode in Members(item, SyntaxKind.ChoiceBody).Where(n => n.Kind == SyntaxKind.ChoiceCase))
        {
            SyntaxToken caseToken = caseNode.ChildTokens().First();
            if (caseToken.IsMissing)
            {
                continue;
            }

            string caseName = TextOf(caseToken);
            if (caseToken.Kind == TokenKind.Name)
            {
                ReportTypeNameStyle(caseToken, "a case");
            }

            var caseSymbol = new CaseSymbol(caseName, symbol, symbol.Cases.Count, caseNode, caseToken.Span);
            _symbols[caseNode] = caseSymbol;
            if (symbol.FindCase(caseName) is { } twice)
            {
                Report(
                    DiagnosticCodes.TypeDeclaredTwice,
                    caseToken.Span,
                    $"The choice '{name}' already has a case named '{caseName}'; every case needs its own name.",
                    [Related(twice.NameSpan, "the first one is here")]);
                continue;
            }

            symbol.Add(caseSymbol);
            NoteJsonMark(caseSymbol, caseNode);
            if (ClaimTypeName(caseName, caseToken.Span))
            {
                _cases[caseName] = caseSymbol;
            }
        }

        if (symbol.Cases.Count == 0)
        {
            Report(
                DiagnosticCodes.ChoiceWithoutCases,
                nameToken.Span,
                $"The choice '{name}' has no cases, so no value of it could ever be made. Add its cases between the braces.");
        }

        return symbol;
    }

    private bool ClaimTypeName(string name, TextSpan span)
    {
        string? builtIn = AgniType.FromName(name) is not null || LaterFeatureTypes.Contains(name) || TypeParameterLimit.IsBuiltInName(name)
            || string.Equals(name, BuiltInTypes.ForeignErrorName, StringComparison.Ordinal) || IsJsonTypeName(name)
            ? "the built-in type"
            : BuiltInCaseNames.Contains(name) ? "a built-in case" : null;
        if (builtIn is not null)
        {
            _clashedTypeNames.Add(name);
            Report(DiagnosticCodes.TypeDeclaredTwice, span, $"'{name}' is the name of {builtIn}; choose another name.");
            return false;
        }

        if (HandleLibraries.FirstOrDefault(library => library.Package != HandleLibrary.SqlPackage && library.Declaration.ErrorName == name) is { } owner)
        {
            _clashedTypeNames.Add(name);
            Report(DiagnosticCodes.TypeDeclaredTwice, span,
                $"'{name}' is the error type of the library '{owner.Declaration.ModuleName}', which this file uses ('use package'); choose another name for your own type.");
            return false;
        }

        Symbol? earlier = _dataTypes.TryGetValue(name, out DataTypeSymbol? type) ? type
            : _cases.TryGetValue(name, out CaseSymbol? existing) ? existing
            : _rangeTypes.TryGetValue(name, out RangeTypeSymbol? range) ? range
            : _interfaces.GetValueOrDefault(name);
        if (earlier is null)
        {
            return true;
        }

        _clashedTypeNames.Add(name);
        string what = earlier switch
        {
            CaseSymbol { Owner.IsChoice: true } choiceCase => $"a case of the choice '{choiceCase.Owner.Name}'",
            DataTypeSymbol { IsChoice: true } => $"the choice '{name}'",
            DataTypeSymbol { IsKeeper: true } => $"the keeper '{name}'",
            InterfaceSymbol => $"the interface '{name}'",
            RangeTypeSymbol => $"the type '{name}'",
            _ => $"the record '{name}'",
        };
        Report(
            DiagnosticCodes.TypeDeclaredTwice,
            span,
            $"'{name}' is already {what} in this file. Records, choices, interfaces and cases share one set of names, because a case is written by its bare name; rename one of them.",
            [Related(earlier.NameSpan, "the first one is here")]);
        return false;
    }

    private void ReportTypeNameStyle(SyntaxToken nameToken, string what)
    {
        string name = TextOf(nameToken);
        string capitalised = string.Concat(name.Split('_', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
        SuggestedFix[]? fixes = capitalised.Length == 0
            ? null
            : [new SuggestedFix($"Write '{capitalised}'", [new TextEdit(Location(nameToken.Span), capitalised)], isMachineSafe: false)];
        Report(
            DiagnosticCodes.NameStyle,
            nameToken.Span,
            $"'{name}' is {what}, so it is a type name and starts with a capital letter: write '{capitalised}'.",
            fixes: fixes);
    }

    private void DeclareField(CaseSymbol owner, SyntaxNode field, bool quiet)
    {
        SyntaxToken nameToken = field.ChildTokens().First();
        if (nameToken.IsMissing)
        {
            return;
        }

        string name = TextOf(nameToken);
        quiet |= _broken.Contains(field);
        if (!quiet)
        {
            CheckNameStyle(nameToken, "a field", field, field.Span.Start, safeToRename: false);
            if (_fileScope.Lookup(name) is FunctionSymbol { IsBuiltIn: true })
            {
                Report(
                    DiagnosticCodes.NameAlreadyUsed,
                    nameToken.Span,
                    $"'{name}' is the name of a built-in function; inside the record's functions the field would hide it. Choose a different name.");
            }
        }

        AgniType type = !_brokenGenericData.Contains(owner.Owner) && field.ChildNode(SyntaxKind.TypeReference) is { } typeReference ? ResolveType(typeReference) : AgniType.Error;
        if (type == AgniType.Nothing)
        {
            Report(
                DiagnosticCodes.NothingIsNotAValueType,
                field.ChildNode(SyntaxKind.TypeReference)!.Span,
                $"A field cannot hold Nothing, because Nothing means there is no value to keep. 'Nothing' is only written inside other types, as in Result<Nothing, E>. Remove the field '{name}', or give it a type that holds a value.");
            type = AgniType.Error;
        }
        if (owner.Owner is { IsPublic: true, IsKeeper: false })
        {
            string where = owner.Owner.IsChoice ? "a public choice's case" : "a public record's field";
            if (!ReportCrossingType(field.ChildNode(SyntaxKind.TypeReference), type, where))
            {
                ReportPrivateSignatureType(field.ChildNode(SyntaxKind.TypeReference), type, where);
            }
        }

        var symbol = new FieldSymbol(name, type, owner, owner.Fields.Count, field, nameToken.Span);
        _symbols[field] = symbol;
        if (owner.FindField(name) is { } twice)
        {
            Report(
                DiagnosticCodes.FieldDeclaredTwice,
                nameToken.Span,
                $"'{owner.Name}' already has a field named '{name}'; every field needs its own name.",
                [Related(twice.NameSpan, "the first one is here")]);
            return;
        }

        owner.Add(symbol);
        NoteJsonMark(symbol, field);
    }

    private void DeclareMember(DataTypeSymbol owner, SyntaxNode node, List<(SyntaxNode, BodyContext, IReadOnlyList<ParameterSymbol>)> bodies)
    {
        SyntaxToken? nameToken = TreeReader.NameToken(node);
        List<AgniType> typeParameters = [];
        if (node.ChildNode(SyntaxKind.GenericParameterList) is { } generics)
        {
            ReportNotYetSupported(generics.Span, "Generic functions inside a record are");
            int before = _diagnostics.Count;
            typeParameters = DeclareTypeParameters(node);
            _diagnostics.RemoveRange(before, _diagnostics.Count - before);
        }

        _typeParameters = [.. typeParameters, .. owner.TypeParameters];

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
            if (returnType == AgniType.Nothing)
            {
                ReportNothingWritten(returnTypeNode, parameterList);
            }
        }

        if (TreeReader.Has(node, TokenKind.PubKeyword))
        {
            CheckPublicSignature(node, returnTypeNode, parameters, returnType);
        }

        string name = nameToken is null || nameToken.IsMissing ? string.Empty : TextOf(nameToken);
        if (nameToken is not null)
        {
            CheckNameStyle(nameToken, "a function", node, node.Span.Start, safeToRename: false);
        }

        _typeParameters = [];
        bool changesOwner = TreeReader.Has(node, TokenKind.MutKeyword);
        if (changesOwner && !ProvidesReadOnlyMember(owner, name))
        {
            ReportMutFunctionGivingValue(returnTypeNode, returnType);
        }

        bool isAsync = CheckAsyncHeader(node, parameters, changesOwner, returnType);
        var function = new FunctionSymbol(name, parameters, returnType, TreeReader.Has(node, TokenKind.PubKeyword), node, nameToken?.Span ?? node.Span)
        {
            ChangesOwner = changesOwner,
            IsAsync = isAsync,
            AsyncHeaderRejected = isAsync && changesOwner,
        };
        _symbols[node] = function;
        if (name.Length > 0)
        {
            if (owner.FindMember(name) is { } earlier)
            {
                Report(
                    DiagnosticCodes.FunctionDeclaredTwice,
                    nameToken!.Span,
                    $"The {DataNoun(owner)} '{owner.Name}' already has a function named '{name}'; Agni has no overloading, so rename one of them.",
                    [Related(earlier.Function.NameSpan, "the first one is here")]);
            }
            else if (owner.Cases[0].FindField(name) is { } field)
            {
                Report(
                    DiagnosticCodes.FieldDeclaredTwice,
                    nameToken!.Span,
                    $"The {DataNoun(owner)} '{owner.Name}' already has a field named '{name}'; a function of the {DataNoun(owner)} needs a different name.",
                    [Related(field, "the field is here")]);
            }
            else
            {
                owner.Add(new MemberFunction(function, owner, node));
                _memberNames.Add(name);
            }
        }

        if (TreeReader.Block(node) is { } body)
        {
            bodies.Add((body, new BodyContext(name, changesOwner && returnType.Kind is not TypeKind.Nothing ? AgniType.Error : returnType, IsTest: false, node, nameToken) { Owner = owner, IsAsync = isAsync, TypeParameters = [.. typeParameters, .. owner.TypeParameters] }, parameters));
        }
    }

    private void DeclareOwnerFields(BodyContext context)
    {
        if (context.Owner is not { IsChoice: false, Cases.Count: 1 } owner)
        {
            return;
        }

        foreach (FieldSymbol field in owner.Cases[0].Fields)
        {
            if (_fileScope.Lookup(field.Name) is FunctionSymbol { IsBuiltIn: true })
            {
                continue;
            }

            _scope.TryDeclare(field);
        }

        foreach (MemberFunction member in owner.Members)
        {
            if (_fileScope.Lookup(member.Function.Name) is FunctionSymbol { IsBuiltIn: true } builtIn && !JsonFunctions.Contains(builtIn))
            {
                continue;
            }

            _scope.TryDeclare(member.Function);
        }
    }

    private void ReportFunctionsNamedLikeMembers()
    {
        var reported = new HashSet<FunctionSymbol>(ReferenceEqualityComparer.Instance);
        foreach (DataTypeSymbol data in _dataTypes.Values)
        {
            foreach (MemberFunction member in data.Members)
            {
                if (_fileScope.Lookup(member.Function.Name) is not FunctionSymbol { IsBuiltIn: false } top
                    || top.Declaration is null
                    || !reported.Add(top))
                {
                    continue;
                }

                Report(
                    DiagnosticCodes.FunctionNamedLikeMember,
                    top.NameSpan,
                    $"'{top.Name}' is already the name of a function of the {DataNoun(data)} '{data.Name}'. Inside '{data.Name}' a call to '{top.Name}()' finds the {DataNoun(data)}'s own function, so a function outside it needs a different name.",
                    [Related(member.Function.NameSpan, $"the function of '{data.Name}' is here")]);
            }
        }
    }

    private Symbol? FindMaker(string name) =>
        _cases.TryGetValue(name, out CaseSymbol? made) ? made
        : _dataTypes.TryGetValue(name, out DataTypeSymbol? type) && type.IsChoice ? type
        : null;

    private bool IsMemberFunctionName(string name) => _memberNames.Contains(name);

    private static string CaseList(DataTypeSymbol choice) => JoinNames(choice.Cases.Select(c => c.Name));

    private static string JoinNames(IEnumerable<string> names)
    {
        string[] all = [.. names];
        return all.Length switch
        {
            0 => "none",
            1 => all[0],
            _ => string.Join(", ", all[..^1]) + " and " + all[^1],
        };
    }

    private static string FieldList(CaseSymbol made) =>
        string.Join(", ", made.Fields.Select(f => $"{f.Name}: {f.Type}"));

    private AgniType? CheckBareCase(SyntaxNode expression, SyntaxToken token, AgniType? expected)
    {
        string name = TextOf(token);
        if (_clashedTypeNames.Contains(name))
        {
            return AgniType.Error;
        }

        Symbol? maker = FindMaker(name);
        if (maker is DataTypeSymbol choice)
        {
            Report(
                DiagnosticCodes.UnknownCase,
                token.Span,
                $"'{name}' is a choice, not a value. A value of it is one of its cases: {CaseList(choice)}.");
            return AgniType.Error;
        }

        if (maker is not CaseSymbol made)
        {
            return null;
        }

        if (_brokenData.Contains(made.Owner))
        {
            _symbols[expression] = made;
            return made.Owner.TypeParameters.Count == 0 ? made.Owner.Type : AgniType.Error;
        }

        AgniType? explicitType = ExplicitDataConstruction(expression, made);
        if (explicitType?.IsError == true)
        {
            return AgniType.Error;
        }

        if (made.Fields.Count > 0)
        {
            Report(
                DiagnosticCodes.FieldsNotGiven,
                token.Span,
                $"'{name}' has fields, so it is made with them: {name}({string.Join(", ", made.Fields.Select(f => f.Name + ": ..."))}).");
            _symbols[expression] = made;
            return made.Owner.TypeParameters.Count == 0 ? made.Owner.Type : AgniType.Error;
        }

        AgniType? type = explicitType ?? (made.Owner.TypeParameters.Count == 0 ? made.Owner.Type
            : made.Owner.IsChoice && expected?.Data?.Definition == made.Owner ? expected : null);
        if (type is null)
        {
            ReportDataArguments(expression, made.Owner, made.Name, expectedHint: _genericValueHint);
            return AgniType.Error;
        }

        _symbols[expression] = type.Data!.Cases[made.Index];
        return type;
    }

    private AgniType CheckConstruction(SyntaxNode call, SyntaxNode callee, Symbol maker, SyntaxNode[] arguments, SyntaxNode? argumentList, AgniType? expected = null)
    {
        if (_clashedTypeNames.Contains(TextOf(callee.FirstToken)))
        {
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        if (maker is not CaseSymbol made)
        {
            var choice = (DataTypeSymbol)maker;
            Report(
                DiagnosticCodes.UnknownCase,
                callee.Span,
                $"'{choice.Name}' is a choice, not a case, so it cannot be made directly. Make one of its cases: {CaseList(choice)}.");
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        if (_brokenData.Contains(made.Owner))
        {
            _symbols[call] = _symbols[callee] = made;
            CheckArgumentsQuietly(arguments);
            return made.Owner.TypeParameters.Count == 0 ? made.Owner.Type : AgniType.Error;
        }

        AgniType? explicitType = ExplicitDataConstruction(callee, made);
        if (explicitType?.IsError == true)
        {
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        if (explicitType is not null)
        {
            made = explicitType.Data!.Cases[made.Index];
        }

        _symbols[call] = _symbols[callee] = made;
        IReadOnlyList<FieldSymbol> fields = made.Fields;
        if (fields.Count == 0)
        {
            SyntaxNode where = argumentList ?? call;
            Report(
                DiagnosticCodes.FieldsNotGiven,
                where.Span,
                $"'{made.Name}' has no fields, so it is written without brackets: {made.Name}.",
                fixes: argumentList is null ? null : [new SuggestedFix("Remove the brackets", [new TextEdit(Location(argumentList.Span), string.Empty)], isMachineSafe: arguments.Length == 0)]);
            CheckArgumentsQuietly(arguments);
            return explicitType is null && made.Owner.TypeParameters.Count != 0 ? AgniType.Error : made.Owner.Type;
        }

        if (arguments.Length != fields.Count)
        {
            string message = arguments.Length < fields.Count
                ? $"'{made.Name}' also needs {JoinNames(fields.Skip(arguments.Length).Select(f => $"'{f.Name}'"))}; every field is given, by name, in the order {FieldList(made)}."
                : $"'{made.Name}' has {fields.Count} field{(fields.Count == 1 ? string.Empty : "s")} ({FieldList(made)}), but this gives {arguments.Length} values.";
            Report(DiagnosticCodes.FieldsNotGiven, (argumentList ?? call).Span, message, RelatedTo(made, $"'{made.Name}' is declared here"));
            CheckArgumentsQuietly(arguments);
            return explicitType is null && made.Owner.TypeParameters.Count != 0 ? AgniType.Error : made.Owner.Type;
        }

        if (explicitType is null && made.Owner.TypeParameters.Count > 0)
        {
            return CheckGenericConstruction(call, callee, made, arguments, expected ?? _genericValueHint);
        }

        bool orderReported = false;
        for (int i = 0; i < arguments.Length; i++)
        {
            var argument = new ArgumentSyntax(arguments[i]);
            SyntaxNode? value = TreeReader.FirstExpression(arguments[i]);
            AgniType type = value is null ? AgniType.Error : CheckValue(value, fields[i].Type);
            if (value is null)
            {
                continue;
            }

            FieldSymbol field = fields[i];
            RejectFieldMarker(argument);
            orderReported |= CheckFieldLabel(made, field, argument.Label, value, orderReported);
            FieldSymbol named = argument.Label is { IsMissing: false } label && made.FindField(TextOf(label)) is { } labelled ? labelled : field;
            ExpectType(named.Type, type, value, $"Field '{named.Name}' of '{made.Name}' is {ShownType(named.Type)}");
        }

        return made.Owner.Type;
    }

    private bool CheckFieldLabel(CaseSymbol made, FieldSymbol field, SyntaxToken? label, SyntaxNode value, bool orderReported)
    {
        if (label is null || label.IsMissing)
        {
            Report(
                DiagnosticCodes.FieldsNotGiven,
                value.Span,
                $"Fields are always given by name: write '{field.Name}: {TextOf(value)}'.",
                fixes: [new SuggestedFix($"Write '{field.Name}: ' in front", [new TextEdit(Location(new TextSpan(value.Span.Start, 0)), field.Name + ": ")], isMachineSafe: true)]);
            return false;
        }

        string written = TextOf(label);
        if (string.Equals(written, field.Name, StringComparison.Ordinal))
        {
            NoteMatchingLabel(field, label);
            return false;
        }

        if (made.FindField(written) is not null)
        {
            if (orderReported)
            {
                return true;
            }

            Report(
                DiagnosticCodes.FieldsNotGiven,
                label.Span,
                $"Fields are given in the declared order: {made.Name}({string.Join(", ", made.Fields.Select(f => f.Name + ": ..."))}). Here the field in this place is '{field.Name}', not '{written}'.");
            return true;
        }

        IReadOnlyList<string> closest = NameDistance.Closest(written, made.Fields.Select(f => f.Name));
        string guess = closest.Count == 1 ? closest[0] : field.Name;
        Report(
            DiagnosticCodes.UnknownField,
            label.Span,
            $"'{made.Name}' has no field named '{written}'. Its fields are {FieldList(made)}; the field in this place is '{field.Name}'.",
            fixes: [new SuggestedFix($"Use '{guess}'", [new TextEdit(Location(label.Span), guess)], isMachineSafe: string.Equals(guess, field.Name, StringComparison.Ordinal) && NameDistance.Between(written, guess) <= 1)]);
        if (NameDistance.Between(written, field.Name) == 1
            && made.Fields.Count(f => NameDistance.Between(written, f.Name) == 1) == 1)
        {
            NoteWrongLabel(field, label);
        }

        return false;
    }

    private AgniType CheckFieldRead(SyntaxNode expression)
    {
        SyntaxNode? target = TreeReader.FirstExpression(expression);
        SyntaxToken? nameToken = expression.ChildTokens().LastOrDefault(t => t.Kind is TokenKind.Name or TokenKind.TypeName);
        if (target is null || TreeReader.IsAlreadyReported(target))
        {
            return AgniType.Error;
        }

        if (nameToken is { IsMissing: false } && TryGetModule(target, out string moduleName, out CheckedFile? module))
        {
            return CheckModuleValue(expression, nameToken, moduleName, module);
        }

        AgniType targetType = CheckValue(target);
        if (targetType.IsError || targetType.Data is { Arguments.Count: > 0 } && IsBrokenData(targetType)
            || nameToken is null || nameToken.IsMissing)
        {
            return AgniType.Error;
        }

        string name = TextOf(nameToken);
        if (ReportUnhandledOperand(target, targetType, $"Reading the field '{name}'"))
        {
            return AgniType.Error;
        }

        if (targetType.IsCollection || targetType.IsSet)
        {
            return CheckCollectionField(expression, nameToken, targetType);
        }

        if (targetType.Kind == TypeKind.Choice)
        {
            Report(
                DiagnosticCodes.ChoiceFieldRead,
                nameToken.Span,
                $"A {targetType} is one of several cases ({CaseList(targetType.Data!)}), each with its own fields, so '.{name}' cannot be read directly. Use 'match' to find out which case it is.");
            return AgniType.Error;
        }

        if (TextMethods.IsText(targetType))
        {
            return CheckTextField(nameToken);
        }

        if (targetType.Kind != TypeKind.Record)
        {
            ReportUnknownNonRecordField(nameToken, targetType, name);
            return AgniType.Error;
        }

        CaseSymbol record = targetType.Data!.Cases[0];
        if (record.FindField(name) is { } field)
        {
            _symbols[expression] = field;
            ReportKeeperReachedOutsideWith(target, targetType, nameToken);
            return field.Type;
        }

        if (IsBrokenData(targetType))
        {
            return AgniType.Error;
        }

        string message = $"The record '{record.Name}' has no field named '{name}'.";
        SuggestedFix? fix = null;
        if (targetType.Data.FindMember(name) is not null)
        {
            message += $" '{name}' is a function of '{record.Name}'; call it with brackets: '.{name}()'.";
        }
        else
        {
            IReadOnlyList<string> closest = NameDistance.Closest(name, record.Fields.Select(f => f.Name));
            if (closest.Count == 1)
            {
                message += $" Did you mean '{closest[0]}'?";
                fix = new SuggestedFix($"Use '{closest[0]}'", [new TextEdit(Location(nameToken.Span), closest[0])], isMachineSafe: NameDistance.Between(name, closest[0]) <= 1);
            }
            else if (record.Fields.Count == 0)
            {
                message += $" '{record.Name}' has no fields that can be read.";
            }
            else
            {
                message += $" Its fields are {FieldList(record)}.";
            }
        }

        Report(DiagnosticCodes.UnknownField, nameToken.Span, message, RelatedTo(record, $"'{record.Name}' is declared here"), fix is null ? null : [fix]);
        return AgniType.Error;
    }

    private void CheckFieldAssignment(SyntaxNode place, SyntaxToken op, SyntaxNode? value)
    {
        AgniType targetType = CheckExpression(place);
        AgniType valueType = value is null ? AgniType.Error : CheckValue(value, op.Kind == TokenKind.Equal ? targetType : null);
        if (targetType.IsError)
        {
            return;
        }

        if (TreeReader.FirstExpression(place) is { } receiver && TypeOfRecorded(receiver) is { } receiverType
            && place.ChildTokens().LastOrDefault(t => t.Kind == TokenKind.Name) is { } property
            && TextOf(property) == CollectionTypes.LengthName)
        {
            string? replacement = receiverType.Plain.Kind switch
            {
                TypeKind.List => "Use 'mut' with '.push(...)' to add an item, or give the list a new value.",
                TypeKind.Map => "Use 'mut' with '.set(...)' to add an entry, or give the map a new value.",
                TypeKind.Set => "Use 'mut' with '.add(...)' or '.remove(...)' to change the set.",
                TypeKind.Text => "Use a new text value with the length you need.",
                _ => null,
            };
            if (replacement is not null)
            {
                Report(DiagnosticCodes.CannotChange, property.Span, "The built-in property '.length' cannot be assigned. " + replacement);
                return;
            }
        }

        SyntaxNode root = place;
        while (root.Kind == SyntaxKind.FieldAccessExpression && TreeReader.FirstExpression(root) is { } inner)
        {
            root = TreeReader.Unwrap(inner);
        }

        if (root.Kind != SyntaxKind.NameExpression || !_symbols.TryGetValue(root, out Symbol? symbol))
        {
            Report(
                DiagnosticCodes.CannotChange,
                place.Span,
                "Only a field of a 'var' variable can be given a new value, as in 'order.total = 5' where 'order' is declared with 'var'.");
            return;
        }

        if (ReportKeeperAssignedWhole(place, targetType) || IsKeeperOutsideVisit(root, symbol))
        {
            return;
        }

        if (!GoesThroughKeeper(place) && !IsChangeable(symbol))
        {
            ReportCannotChange(root, symbol);
            return;
        }

        if (value is null)
        {
            return;
        }

        string fieldName = place.ChildTokens().LastOrDefault(t => t.Kind == TokenKind.Name) is { } last ? TextOf(last) : "this field";
        if (op.Kind == TokenKind.Equal)
        {
            ExpectType(targetType, valueType, value, $"Field '{fieldName}' holds {ShownType(targetType)}");
            return;
        }

        AgniType result = CheckArithmetic(op, place, targetType, value, valueType);
        if (!result.IsError && result != targetType)
        {
            ExpectType(targetType, result, targetType.Kind == TypeKind.Range ? place : value, $"Field '{fieldName}' holds {ShownType(targetType)}");
        }
    }

    private AgniType CheckMemberCall(SyntaxNode call, SyntaxToken nameToken, SyntaxNode[] arguments, AgniType receiverType)
    {
        string name = TextOf(nameToken);
        SyntaxNode? argumentList = call.ChildNode(SyntaxKind.ArgumentList);
        if (receiverType.IsError || receiverType.Data is { Arguments.Count: > 0 } && IsBrokenData(receiverType)
            || (call.ChildNodes().FirstOrDefault() is { Kind: SyntaxKind.FieldAccessExpression } access && TreeReader.FirstExpression(access) is { } receiver
                && ReportUnhandledOperand(receiver, receiverType, $"Calling '.{name}()'")))
        {
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        MemberFunction? member = receiverType.Data?.FindMember(name);
        if (member is null)
        {
            DataTypeSymbol? data = receiverType.Data;
            var package = data is null ? null : _fileScope.Modules?.FileOf(data.Definition)?.PackageContract;
            string shownType = package is null ? receiverType.ToString() : $"{package.Alias}.{receiverType}";
            if (package is not null && package.Types.GetValueOrDefault(data!.Name)?.PrivateFunctions.Contains(name) == true)
            {
                Report(DiagnosticCodes.UnknownName, nameToken.Span,
                    $"'{name}' inside '{shownType}' is not pub, so only the package itself can call it.");
                CheckArgumentsQuietly(arguments);
                return AgniType.Error;
            }

            string owners = JoinNames(_dataTypes.Values.Where(d => d.FindMember(name) is not null).Select(d => $"'{d.Name}'"));
            string message = receiverType.Kind == TypeKind.Choice
                ? $"A choice has no functions of its own, so '.{name}()' cannot be called on a {shownType}. Use 'match' on it, or a function that takes it."
                : receiverType.Kind == TypeKind.Record
                    ? $"The record '{shownType}' has no function named '{name}'."
                    : $"'.{name}()' is a function of {owners}; this value is {receiverType}.";
            Report(receiverType.IsData ? DiagnosticCodes.UnknownName : DiagnosticCodes.TypeMismatch, nameToken.Span, message);
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        if (_fileScope.Modules?.FileOf(member.Function) is { } module
            && !CheckModuleMember(module, nameToken, member.Function, DiagnosticCodes.UnknownName, "function", member.Owner.Name))
        {
            return AgniType.Error;
        }

        _symbols[call] = member.Function;
        if (call.ChildNodes().FirstOrDefault() is { } callee)
        {
            _symbols[callee] = member.Function;
        }

        CheckMutMemberCall(call, member.Function);
        CheckAwaitedCall(call, member.Function);

        DataTypeSymbol owner = receiverType.Data!;
        FunctionSymbol signature = member.Function;
        if (owner != owner.Definition)
        {
            signature = new FunctionSymbol(signature.Name,
                [.. signature.Parameters.Select(p => new ParameterSymbol(p.Name, owner.Substitute(p.Type), p.Marker, p.Declaration, p.NameSpan))],
                owner.Substitute(signature.ReturnType), signature.IsPublic, signature.Declaration, signature.NameSpan);
        }

        CheckArguments(call, signature, arguments, argumentList);
        RecordGenericUse(member.Function, nameToken.Span, owner.Definition.TypeParameters,
            owner == owner.Definition ? owner.TypeParameters : owner.TypeArguments);
        return signature.ReturnType;
    }

    private static IEnumerable<FieldSymbol> RecordFieldsHoldingRecords(DataTypeSymbol record) =>
        record.IsChoice || record.Cases.Count != 1
            ? []
            : record.Cases[0].Fields.Where(f => f.Type.Data is { IsChoice: false });

    private List<DataTypeSymbol>? RecordPath(DataTypeSymbol from, DataTypeSymbol to)
    {
        var previous = new Dictionary<DataTypeSymbol, DataTypeSymbol>(ReferenceEqualityComparer.Instance);
        var queue = new Queue<DataTypeSymbol>();
        queue.Enqueue(from);
        var seen = new HashSet<DataTypeSymbol>(ReferenceEqualityComparer.Instance) { from };
        while (queue.Count > 0)
        {
            DataTypeSymbol current = queue.Dequeue();
            if (ReferenceEquals(current.Definition, to))
            {
                var path = new List<DataTypeSymbol> { current };
                while (!ReferenceEquals(current, from))
                {
                    current = previous[current];
                    path.Add(current);
                }

                path.Reverse();
                return path;
            }

            foreach (FieldSymbol field in _brokenData.Contains(current.Definition) ? [] : RecordFieldsHoldingRecords(current))
            {
                DataTypeSymbol next = field.Type.Data!;
                if (seen.Add(next))
                {
                    previous[next] = current;
                    queue.Enqueue(next);
                }
            }
        }

        return null;
    }

    private void ReportRecordsThatContainThemselves(IReadOnlyList<DataTypeSymbol> declared)
    {
        var reported = new HashSet<DataTypeSymbol>(ReferenceEqualityComparer.Instance);
        foreach (DataTypeSymbol record in declared)
        {
            if (record.IsChoice || reported.Contains(record) || _brokenData.Contains(record))
            {
                continue;
            }

            foreach (FieldSymbol field in RecordFieldsHoldingRecords(record))
            {
                if (RecordPath(field.Type.Data!, record) is not { } path)
                {
                    continue;
                }

                foreach (DataTypeSymbol member in path)
                {
                    reported.Add(member.Definition);
                    if (member.Arguments.Count > 0)
                    {
                        _brokenData.Add(member.Definition);
                    }
                }

                TextSpan at = field.Declaration?.ChildNode(SyntaxKind.TypeReference)?.Span ?? field.NameSpan;
                string message = path.Count == 1
                    ? $"The record '{record.Name}' holds another '{record.Name}' in its field '{field.Name}', so making one needs another one first, without end. No value of '{record.Name}' could ever be made. Remove the field, or make it optional ('{field.Type}?')."
                    : $"The record '{record.Name}' holds itself through its field '{field.Name}': {record.Name} holds {string.Join(", which holds ", path.Select(p => p.Name))}. Making one needs another one first, without end, so no value of '{record.Name}' could ever be made. Remove one of these fields, or make one of them optional with '?'.";
                SuggestedFix[]? fixes = record.TypeParameters.Count == 0 || field.Declaration?.ChildNode(SyntaxKind.TypeReference) is not { } annotation
                    ? null
                    : [new SuggestedFix("Make the field optional", [new TextEdit(Location(new TextSpan(annotation.Span.End, 0)), "?")], isMachineSafe: false)];
                Report(DiagnosticCodes.RecordContainsItself, at, message, fixes: fixes);
                break;
            }
        }
    }
}
