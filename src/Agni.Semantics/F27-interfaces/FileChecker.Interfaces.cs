using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private readonly Dictionary<string, InterfaceSymbol> _interfaces = new(StringComparer.Ordinal);
    private readonly HashSet<InterfaceSymbol> _brokenInterfaces = [];
    private readonly HashSet<(DataTypeSymbol Record, InterfaceSymbol Interface)> _declaredConformances = [];
    private readonly HashSet<SyntaxNode> _rejectedInterfaceRequires = new(ReferenceEqualityComparer.Instance);

    private void DeclareInterfaceNames()
    {
        foreach (SyntaxNode node in _tree.Root.ChildNodes().Where(n => n.Kind == SyntaxKind.InterfaceDeclaration))
        {
            if (TreeReader.NameToken(node) is not { IsMissing: false } token)
            {
                continue;
            }

            string name = TextOf(token);
            if (token.Kind == TokenKind.Name)
            {
                ReportTypeNameStyle(token, "an interface");
            }

            if (ClaimTypeName(name, token.Span))
            {
                var iface = new InterfaceSymbol(name, TreeReader.Has(node, TokenKind.PubKeyword), node, token.Span);
                _interfaces.Add(name, iface);
                _symbols[node] = iface;
                if (_broken.Contains(node) || token.Kind == TokenKind.Name)
                {
                    _brokenInterfaces.Add(iface);
                }
            }
        }
    }

    private void DeclareInterfaceMembers()
    {
        foreach (InterfaceSymbol iface in _interfaces.Values)
        {
            var members = new Dictionary<string, FunctionSymbol>(StringComparer.Ordinal);
            foreach (SyntaxNode node in Members(iface.Declaration!, SyntaxKind.InterfaceBody).Where(n => n.Kind == SyntaxKind.InterfaceMember))
            {
                if (TreeReader.NameToken(node) is not { IsMissing: false } token
                    || IsHeaderBroken(node, node.ChildNode(SyntaxKind.ParameterList), node.ChildNode(SyntaxKind.ReturnType)))
                {
                    _brokenInterfaces.Add(iface);
                    continue;
                }

                int before = _diagnostics.Count;
                string name = TextOf(token);
                CheckNameStyle(token, "a function", node, node.Span.Start, safeToRename: false);
                if (node.ChildNode(SyntaxKind.GenericParameterList) is { } generics)
                {
                    ReportNotYetSupported(generics.Span, "Generic functions inside an interface are");
                    _brokenInterfaces.Add(iface);
                    continue;
                }

                SyntaxNode parameterList = node.ChildNode(SyntaxKind.ParameterList)!;
                ParameterSymbol[] parameters = [.. parameterList.ChildNodes().Where(n => n.Kind == SyntaxKind.Parameter)
                    .Select(p => DeclareParameterSymbol(p, node))];
                SyntaxNode? returnNode = node.ChildNode(SyntaxKind.ReturnType);
                AgniType result = returnNode?.ChildNode(SyntaxKind.TypeReference) is { } annotation ? ResolveType(annotation) : AgniType.Nothing;
                bool mutating = TreeReader.Has(node, TokenKind.MutKeyword);
                if (iface.IsPublic)
                {
                    foreach (ParameterSymbol parameter in parameters)
                    {
                        ReportCrossingType(parameter.Declaration?.ChildNode(SyntaxKind.TypeReference), parameter.Type, "a public interface's parameter");
                    }

                    ReportCrossingType(returnNode?.ChildNode(SyntaxKind.TypeReference), result, "a public interface's result");
                }

                if (returnNode is not null && result == AgniType.Nothing)
                {
                    ReportNothingWritten(returnNode, parameterList);
                }
                else if (mutating)
                {
                    ReportMutFunctionGivingValue(returnNode, result);
                }

                var member = new FunctionSymbol(name, parameters, result, iface.IsPublic, node, token.Span)
                {
                    ChangesOwner = mutating,
                    InterfaceOwner = iface,
                };
                _symbols[node] = member;
                if (!members.TryAdd(name, member))
                {
                    Report(DiagnosticCodes.FunctionDeclaredTwice, token.Span,
                        $"The interface '{iface.Name}' already has a function named '{name}'. Rename or remove this header.",
                        [Related(members[name], "the first header is here")]);
                }

                if (_diagnostics.Count != before)
                {
                    _brokenInterfaces.Add(iface);
                }
            }

            iface.Members = [.. members.Values];
        }
    }

    private void CheckInterfacePromises()
    {
        foreach (InterfaceSymbol iface in _interfaces.Values)
        {
            foreach (FunctionSymbol member in iface.Members)
            {
                SyntaxNode declaration = member.Declaration!;
                var context = new BodyContext(member.Name, member.ReturnType, IsTest: false, declaration, TreeReader.NameToken(declaration));
                _body = context;
                _scope = new Scope(ScopeKind.Function, _fileScope);
                foreach (ParameterSymbol parameter in member.Parameters)
                {
                    DeclareLocal(parameter);
                }

                CheckPromises(context);
                _scope = _fileScope;
                _body = null;
            }
        }
    }

    private void CheckConformance()
    {
        foreach (DataTypeSymbol record in _dataTypes.Values)
        {
            if (record.Declaration?.ChildNode(SyntaxKind.ProvidedInterfaces) is not { } list)
            {
                continue;
            }

            var conformances = new List<InterfaceConformance>();
            foreach (SyntaxNode entry in new ProvidedInterfacesSyntax(list).Types)
            {
                if (_broken.Contains(entry) || TreeReader.NameToken(entry) is not { IsMissing: false } token)
                {
                    continue;
                }

                string name = TextOf(token);
                InterfaceSymbol? iface = null;
                if (entry.ChildToken(TokenKind.Dot) is not null)
                {
                    iface = ModuleInterface(entry, token);
                    if (iface is null)
                    {
                        continue;
                    }

                    name = _tree.TextOf(entry).Trim();
                }

                if (iface is null && (name is "Ordered" or "Equal" || !_interfaces.TryGetValue(name, out iface)))
                {
                    if (!_unsupportedTypeNames.Contains(name) && !_lostDeclarationNames.Contains(name))
                    {
                        Report(DiagnosticCodes.ProvidedTypeIsNotInterface, token.Span,
                            $"'{name}' is not an interface that '{record.Name}' can provide. List only interfaces declared in this file.",
                            fixes: [RemoveProvider(list, entry)]);
                    }

                    continue;
                }

                _symbols[entry] = iface;
                if (!_declaredConformances.Add((record, iface)))
                {
                    Report(DiagnosticCodes.InterfaceProvidedTwice, token.Span,
                        $"'{record.Name}' already lists '{name}'. Remove this repeated interface.",
                        fixes: [RemoveProvider(list, entry)]);
                    continue;
                }

                if (!_brokenData.Contains(record) && !_brokenInterfaces.Contains(iface)
                    && CheckConformance(record, iface) is { } conformance)
                {
                    conformances.Add(conformance);
                }
            }

            record.DeclaredConformances = conformances.ToArray();
        }
    }

    private bool ProvidesReadOnlyMember(DataTypeSymbol record, string name) =>
        !_brokenData.Contains(record)
        && record.Declaration?.ChildNode(SyntaxKind.ProvidedInterfaces) is { } list
        && new ProvidedInterfacesSyntax(list).Types.Any(entry =>
            !_broken.Contains(entry) && TreeReader.NameToken(entry) is { IsMissing: false } token
            && (entry.ChildToken(TokenKind.Dot) is not null
                ? ModuleInterface(entry, token, report: false)
                : TextOf(token) is var provided && provided is not ("Ordered" or "Equal") && _interfaces.TryGetValue(provided, out InterfaceSymbol? local) ? local : null)
                is { } iface
            && !_brokenInterfaces.Contains(iface)
            && iface.FindMember(name) is { ChangesOwner: false });

    private InterfaceConformance? CheckConformance(DataTypeSymbol record, InterfaceSymbol iface)
    {
        var provided = new List<ProvidedMember>();
        foreach (FunctionSymbol member in iface.Members)
        {
            string header = Conformance.Header(member);
            if (record.FindMember(member.Name) is not { } implementation)
            {
                SyntaxNode body = record.Declaration!.ChildNode(SyntaxKind.RecordBody)!;
                if (body.ChildNodes().Any(n => n.Kind == SyntaxKind.SkippedTokens
                    || n.Kind == SyntaxKind.FunctionDeclaration
                    && (TreeReader.NameToken(n) is not { IsMissing: false } token || TextOf(token) == member.Name)))
                {
                    continue;
                }

                Report(DiagnosticCodes.InterfaceMemberMissing, record.NameSpan,
                    $"{record.Name} says it provides {iface.Name} but has no {member.Name}. Add {header}.",
                    [Related(member, "the interface header is here")],
                    [new SuggestedFix($"Add '{header}' and implement its body",
                        [new TextEdit(Location(new TextSpan(body.LastToken.Span.Start, 0)), $"\n    {header} {{\n    }}\n")],
                        isMachineSafe: false)]);
                continue;
            }

            FunctionSymbol function = implementation.Function;
            SyntaxNode node = implementation.Declaration;
            SyntaxNode? parameterList = node.ChildNode(SyntaxKind.ParameterList);
            SyntaxNode? returnNode = node.ChildNode(SyntaxKind.ReturnType);
            if (IsHeaderBroken(node, parameterList, returnNode)
                || function.ReturnType.IsError || function.Parameters.Any(p => p.Type.IsError)
                || node.ChildNode(SyntaxKind.GenericParameterList) is not null
                || function.AsyncHeaderRejected || (member.ChangesOwner && function.ChangesOwner && function.ReturnType != AgniType.Nothing))
            {
                continue;
            }

            if (Conformance.SignatureDifference(member, function) is { } difference)
            {
                var span = TextSpan.FromBounds(node.ChildToken(TokenKind.MutKeyword)?.Span.Start
                    ?? node.ChildToken(TokenKind.AsyncKeyword)?.Span.Start ?? node.ChildToken(TokenKind.FnKeyword)!.Span.Start,
                    returnNode?.Span.End ?? parameterList!.Span.End);
                Report(DiagnosticCodes.InterfaceSignatureMismatch, function.NameSpan,
                    $"'{record.Name}.{member.Name}' must match '{iface.Name}.{member.Name}': {difference}.",
                    [Related(member, "the interface header is here")],
                    [new SuggestedFix($"Use the header '{header}' and update its body",
                        [new TextEdit(Location(span), header)], isMachineSafe: false)]);
                continue;
            }

            bool hasRequires = false;
            foreach (SyntaxNode line in PromiseLines(node).Where(p => new PromiseSyntax(p).IsRequires))
            {
                hasRequires = true;
                if (_rejectedInterfaceRequires.Add(line) && !_broken.Contains(line))
                {
                    Report(DiagnosticCodes.InterfaceImplementationRequires, new PromiseSyntax(line).Keyword.Span,
                        $"A function that provides {iface.Name}.{member.Name} may not demand more from its callers than {iface.Name} does. Remove this requires line.",
                        [Related(member, "the interface header is here")],
                        [new SuggestedFix("Remove this requires line",
                            [new TextEdit(Location(WholeLine(line) ?? line.Span), string.Empty)], isMachineSafe: true)]);
                }
            }

            if (!hasRequires)
            {
                provided.Add(new ProvidedMember(iface, member, implementation));
            }
        }

        if (provided.Count != iface.Members.Count)
        {
            return null;
        }

        foreach (ProvidedMember match in provided)
        {
            FunctionSymbol function = match.Implementation.Function;
            function.InheritedPromises = [.. function.InheritedPromises,
                .. PromiseLines(match.Member.Declaration!).Select(line => new InheritedPromise(iface, match.Member, line))];
        }

        return new InterfaceConformance(iface, provided.ToArray());
    }

    private static IEnumerable<SyntaxNode> PromiseLines(SyntaxNode declaration) =>
        declaration.ChildNodes().Where(n => n.Kind == SyntaxKind.Promise);

    private SuggestedFix RemoveProvider(SyntaxNode list, SyntaxNode entry)
    {
        int index = list.Children.ToList().IndexOf(entry);
        TextSpan span = index + 1 < list.Children.Count && list.Children[index + 1] is SyntaxToken { Kind: TokenKind.Comma } comma
            ? TextSpan.FromBounds(entry.Span.Start, comma.Span.End)
            : TextSpan.FromBounds(list.Children[index - 1].Span.Start, entry.Span.End);
        return new SuggestedFix("Remove this interface from the list", [new TextEdit(Location(span), string.Empty)], isMachineSafe: false);
    }

    private bool InterfaceWidens(AgniType wanted, AgniType given) =>
        wanted.Interface is { } iface && given.Data is { IsChoice: false } data
        && (data.Conformances.Any(c => c.Interface == iface) || _declaredConformances.Contains((data.Definition, iface)));

    private bool ReportMutInterfaceArgument(SyntaxNode argument, AgniType type, ParameterSymbol parameter,
        FunctionSymbol function, SyntaxNode value, AgniType? substitutedType = null)
    {
        AgniType target = substitutedType ?? parameter.Type;
        if (parameter.Marker != ParameterMarker.Mut || !InterfaceWidens(target, type)
            || new ArgumentSyntax(argument).Marker is not { Kind: TokenKind.MutKeyword, IsMissing: false })
        {
            return false;
        }

        Report(DiagnosticCodes.TypeMismatch, value.Span,
            $"Parameter '{parameter.Name}' of '{function.Name}' can replace the value with any {target}, so a 'mut' argument must already be {target}. Use a variable declared as {target}.");
        return true;
    }

    private AgniType CheckInterfaceCall(SyntaxNode call, InterfaceSymbol iface, SyntaxToken token, SyntaxNode[] arguments)
    {
        if (_brokenInterfaces.Contains(iface))
        {
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        string name = TextOf(token);
        if (iface.FindMember(name) is not { } member)
        {
            Report(DiagnosticCodes.UnknownName, token.Span, $"The interface '{iface.Name}' has no function named '{name}'. Use a function declared in '{iface.Name}'.");
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        _symbols[call] = member;
        _symbols[call.ChildNodes().First()] = member;
        CheckMutMemberCall(call, member);
        CheckArguments(call, member, arguments, call.ChildNode(SyntaxKind.ArgumentList));
        return member.ReturnType;
    }

    private bool ReportInterfaceComparison(SyntaxToken op, AgniType left, AgniType right)
    {
        if (left.IsError || right.IsError || (!CollectionTypes.ContainsInterface(left) && !CollectionTypes.ContainsInterface(right)))
        {
            return false;
        }

        Report(DiagnosticCodes.OperatorNotForType, op.Span,
            $"'{TextOf(op)}' cannot compare interface values. Use a type parameter with the limit 'T: Equal'.");
        return true;
    }
}
