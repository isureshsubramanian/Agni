using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private readonly HashSet<(SyntaxNode Item, Symbol Declaration)> _privateModuleReports = [];

    private string ShownType(AgniType type)
    {
        ModuleScope? modules = _fileScope.Modules;
        return FormatType(type);

        string FormatType(AgniType current)
        {
            switch (current.Kind)
            {
                case TypeKind.List:
                    return $"{CollectionTypes.ListName}<{FormatType(current.Element!)}>";
                case TypeKind.Set:
                    return $"{CollectionTypes.SetName}<{FormatType(current.Element!)}>";
                case TypeKind.Seq:
                    return $"{BuiltIns.SeqName}<{FormatType(current.Element!)}>";
                case TypeKind.Map:
                    return $"{CollectionTypes.MapName}<{FormatType(current.Key!)}, {FormatType(current.Element!)}>";
                case TypeKind.Option:
                    return $"{FormatType(current.Element!)}?";
                case TypeKind.Result:
                    return $"{BuiltInTypes.ResultName}<{FormatType(current.Element!)}, {FormatType(current.Failure!)}>";
                case TypeKind.Function:
                    return "fn(" + string.Join(", ", current.Parameters.Select(FormatType)) + ")"
                        + (current.Element!.Kind == TypeKind.Nothing ? string.Empty : " -> " + FormatType(current.Element));
                case TypeKind.Handle or TypeKind.Record when HandleLibrary.Of(current) is { } library:
                    return TypeNameOf(library, current.Name);
                case TypeKind.Record or TypeKind.Choice when modules is not null && current.Data is { IsBuiltIn: false } data:
                {
                    string prefix = modules.ModuleNameOf(data.Definition, _tree) is { } mod ? mod + "." : string.Empty;
                    string args = data.Arguments.Count > 0
                        ? "<" + string.Join(", ", data.Arguments.Select(FormatType)) + ">"
                        : string.Empty;
                    return prefix + data.Name + args;
                }
                case TypeKind.Range when modules is not null && current.Range is { } range:
                    return (modules.ModuleNameOf(range, _tree) is { } rangeMod ? rangeMod + "." : string.Empty) + range.Name;
                case TypeKind.Interface when modules is not null && current.Interface is { } iface:
                    return (modules.ModuleNameOf(iface, _tree) is { } ifaceMod ? ifaceMod + "." : string.Empty) + iface.Name;
                default:
                    return current.ToString();
            }
        }
    }

    private string WithShownArticle(AgniType type)
    {
        string name = ShownType(type);
        return (name.Length > 0 && "AEIOUaeiou".Contains(name[0], StringComparison.Ordinal) ? "an " : "a ") + name;
    }

    private bool TryGetModule(SyntaxNode receiver, out string name, out CheckedFile? module)
    {
        module = null;
        name = string.Empty;
        if (_fileScope.Modules is not { } modules || receiver.Kind != SyntaxKind.NameExpression
            || receiver.FirstToken is not { Kind: TokenKind.Name, IsMissing: false } token)
        {
            return false;
        }

        name = TextOf(token);
        return modules.TryGet(name, out module);
    }

    private AgniType ResolveModuleType(SyntaxNode type, SyntaxToken moduleToken)
    {
        SyntaxToken? nameToken = type.ChildTokens().Skip(2).FirstOrDefault();
        if (nameToken is null || nameToken.IsMissing)
        {
            return AgniType.Error;
        }

        string name = TextOf(moduleToken);
        if (_fileScope.Modules is not { } modules || !modules.TryGet(name, out CheckedFile? module))
        {
            Report(DiagnosticCodes.UnknownType, moduleToken.Span, $"There is no module named '{name}' in use here.",
                fixes: [new SuggestedFix($"Add 'use {name}' at the top of this file", [new TextEdit(Location(new TextSpan(0, 0)), $"use {name}\n")], isMachineSafe: false)]);
            return AgniType.Error;
        }

        if (module is null || module.HasErrors)
        {
            return AgniType.Error;
        }

        Symbol? symbol = FindModuleType(module, TextOf(nameToken));
        if (!CheckModuleMember(module, nameToken, symbol, DiagnosticCodes.UnknownType, "type"))
        {
            return AgniType.Error;
        }

        if (type.ChildNode(SyntaxKind.TypeArgumentList) is not null)
        {
            ReportNotYetSupported(type.Span, $"The type '{_tree.TextOf(type)}' is");
            return AgniType.Error;
        }

        _symbols[type] = symbol!;
        return symbol!.Type;
    }

    private InterfaceSymbol? ModuleInterface(SyntaxNode entry, SyntaxToken moduleToken, bool report = true)
    {
        SyntaxToken? nameToken = entry.ChildTokens().Skip(2).FirstOrDefault();
        if (nameToken is null || nameToken.IsMissing || _fileScope.Modules is not { } modules
            || !modules.TryGet(TextOf(moduleToken), out CheckedFile? module) || module is null || module.HasErrors)
        {
            if (report && nameToken is { IsMissing: false } && _fileScope.Modules?.TryGet(TextOf(moduleToken), out _) != true)
            {
                Report(DiagnosticCodes.UnknownType, moduleToken.Span, $"There is no module named '{TextOf(moduleToken)}' in use here.");
            }

            return null;
        }

        Symbol? symbol = FindModuleType(module, TextOf(nameToken));
        if (report ? !CheckModuleMember(module, nameToken, symbol, DiagnosticCodes.UnknownType, "type") : symbol is null || !ModuleScope.IsPublic(symbol))
        {
            return null;
        }

        if (symbol is not InterfaceSymbol iface)
        {
            if (report)
            {
                Report(DiagnosticCodes.ProvidedTypeIsNotInterface, nameToken.Span,
                    $"'{_tree.TextOf(entry).Trim()}' is not an interface, so a record cannot provide it.");
            }

            return null;
        }

        return iface;
    }

    private static Symbol? FindModuleType(CheckedFile module, string name) =>
        (Symbol?)module.DataTypes.FirstOrDefault(data => data.Name == name)
        ?? (Symbol?)module.RangeTypes.FirstOrDefault(range => range.Name == name)
        ?? module.Interfaces.FirstOrDefault(iface => iface.Name == name);

    private static Symbol? FindModuleValue(CheckedFile module, string name) =>
        (Symbol?)module.Functions.FirstOrDefault(function => function.Name == name)
        ?? module.DataTypes.SelectMany(data => data.Cases).FirstOrDefault(made => made.Name == name)
        ?? FindModuleType(module, name);

    private AgniType CheckModuleCall(SyntaxNode call, SyntaxNode callee, SyntaxNode[] arguments, SyntaxToken token, string moduleName, CheckedFile? module, AgniType? expected = null)
    {
        if (module is null || module.HasErrors)
        {
            return AgniType.Error;
        }

        Symbol? symbol = FindModuleValue(module, TextOf(token));
        if (!CheckModuleMember(module, token, symbol, DiagnosticCodes.UnknownName, "function or constructor"))
        {
            return AgniType.Error;
        }

        SyntaxNode? argumentList = call.ChildNode(SyntaxKind.ArgumentList);
        switch (symbol)
        {
            case FunctionSymbol function:
                _symbols[callee] = function;
                return CheckNamedCall(call, function, arguments, argumentList, token, expected);
            case DataTypeSymbol or CaseSymbol:
                return CheckConstruction(call, callee, symbol, arguments, argumentList, expected);
            case RangeTypeSymbol range:
                Report(DiagnosticCodes.RangeTypeCalled, token.Span,
                    $"'{moduleName}.{range.Name}' is a range type. Give the plain {range.Base} where the range type is wanted, or call '{moduleName}.{range.Name}.{RangeTypeSymbol.ConversionName}(...)'.",
                    fixes: [new SuggestedFix($"Use '{RangeTypeSymbol.ConversionName}' for a checked conversion",
                        [new TextEdit(Location(new TextSpan(token.Span.End, 0)), "." + RangeTypeSymbol.ConversionName)], isMachineSafe: false)]);
                return AgniType.Error;
            default:
                return AgniType.Error;
        }
    }

    private AgniType CheckModuleValue(SyntaxNode expression, SyntaxToken token, string moduleName, CheckedFile? module)
    {
        if (module is null || module.HasErrors)
        {
            return AgniType.Error;
        }

        Symbol? symbol = FindModuleValue(module, TextOf(token));
        if (!CheckModuleMember(module, token, symbol, DiagnosticCodes.UnknownName, "declaration"))
        {
            return AgniType.Error;
        }

        if (symbol is CaseSymbol { Fields.Count: 0 } made)
        {
            _symbols[expression] = made;
            return made.Type;
        }

        Report(DiagnosticCodes.UnknownName, token.Span, $"'{moduleName}.{TextOf(token)}' cannot be used as a value here. Call a public function or construct a public record or case.");
        return AgniType.Error;
    }

    private AgniType? CheckQualifiedRangeCall(SyntaxNode call, SyntaxNode receiver, SyntaxNode[] arguments, SyntaxToken nameToken)
    {
        if (receiver.Kind != SyntaxKind.FieldAccessExpression || TreeReader.FirstExpression(receiver) is not { } target
            || receiver.ChildTokens().LastOrDefault() is not { Kind: TokenKind.TypeName, IsMissing: false } rangeToken
            || !TryGetModule(target, out string moduleName, out CheckedFile? module))
        {
            return null;
        }

        if (module is null || module.HasErrors)
        {
            return AgniType.Error;
        }

        if (FindModuleType(module, TextOf(rangeToken)) is not RangeTypeSymbol range)
        {
            return null;
        }

        return CheckModuleMember(module, rangeToken, range, DiagnosticCodes.UnknownType, "range type")
            ? CheckRangeConversion(call, arguments, nameToken, range, $"{moduleName}.{range.Name}")
            : AgniType.Error;
    }

    private bool CheckModuleMember(CheckedFile module, SyntaxToken token, Symbol? symbol, DiagnosticCodeInfo unknown, string kind, string? owner = null)
    {
        string? moduleName = module.ModuleName;
        if (moduleName?.StartsWith(PackageContractModule.ModuleMark, StringComparison.Ordinal) == true)
        {
            moduleName = PackageContractModule.WithoutMark(moduleName);
        }

        if (symbol is null)
        {
            Report(unknown, token.Span, $"The module '{moduleName}' has no {kind} named '{TextOf(token)}'. Choose a public {kind} from that module.");
            return false;
        }

        if (ModuleScope.IsPublic(symbol))
        {
            return true;
        }

        Symbol declaration = symbol is CaseSymbol made ? made.Owner : symbol;
        SyntaxNode? item = _tree.Root.ChildNodes().FirstOrDefault(node =>
            node.Span.Start <= token.Span.Start && node.Span.End >= token.Span.End);
        if (item is not null && !_privateModuleReports.Add((item, declaration)))
        {
            return false;
        }

        SourceFile source = module.Tree.File;
        var insertion = new SourceLocation(source, new TextSpan(declaration.Declaration!.FirstToken.Span.Start, 0));
        Report(DiagnosticCodes.ModuleMemberPrivate, token.Span, $"'{moduleName}.{(owner is null ? string.Empty : owner + ".")}{symbol.Name}' is private.",
            [new RelatedLocation(new SourceLocation(source, declaration.NameSpan), "declared here")],
            [new SuggestedFix($"Add 'pub' to '{declaration.Name}' in {Path.GetFileName(source.Path)}"
                + (declaration is FunctionSymbol ? ", and write its intent line, a comment directly above it saying what it is for" : string.Empty),
                [new TextEdit(insertion, "pub ")], isMachineSafe: false)]);
        return false;
    }

    private void CheckPublicSignature(
        SyntaxNode owner,
        SyntaxNode? returnTypeNode,
        IReadOnlyList<ParameterSymbol> parameters,
        AgniType returnType,
        string signatureWhere = "a public function's signature",
        string parameterWhere = "a public function's parameter",
        string resultWhere = "a public function's result")
    {
        if (CheckPublicTypeParameters(owner, signatureWhere))
        {
            return;
        }

        foreach (ParameterSymbol parameter in parameters)
        {
            SyntaxNode? syntax = parameter.Declaration?.ChildNode(SyntaxKind.TypeReference);
            if (ReportCrossingType(syntax, parameter.Type, parameterWhere) || ReportPrivateSignatureType(syntax, parameter.Type, signatureWhere))
            {
                return;
            }
        }

        SyntaxNode? resultSyntax = returnTypeNode?.ChildNode(SyntaxKind.TypeReference);
        if (!ReportCrossingType(resultSyntax, returnType, resultWhere))
        {
            ReportPrivateSignatureType(resultSyntax, returnType, signatureWhere);
        }
    }

    private bool CheckPublicTypeParameters(SyntaxNode owner, string where)
    {
        if (owner.ChildNode(SyntaxKind.GenericParameterList) is not { } list || _broken.Contains(list))
        {
            return false;
        }

        foreach (SyntaxNode parameter in list.ChildNodes().Where(n => n.Kind == SyntaxKind.GenericParameter))
        {
            if (parameter.ChildNode(SyntaxKind.TypeReference) is { } limit
                && _symbols.TryGetValue(limit, out Symbol? symbol)
                && symbol is InterfaceSymbol { IsPublic: false } hidden)
            {
                ReportPrivateSymbol(limit, hidden, where);
                return true;
            }
        }

        return false;
    }

    private bool ReportCrossingType(SyntaxNode? syntax, AgniType type, string where)
    {
        if (syntax is null || CrossingPart(type) is not { } part)
        {
            return false;
        }

        string what = part.IsFunction ? "A function value" : "A sequence (Seq)";
        string instead = part.IsFunction ? "keep the function inside Agni" : "use a List instead";
        Report(DiagnosticCodes.CrossingFunctionOrSequence, syntax.Span,
            $"{what} cannot appear in {where}: in Agni 1.0 only plain data crosses between Agni and .NET. Make the declaration private, or {instead}.");
        return true;
    }

    private static AgniType? CrossingPart(AgniType type)
    {
        if (type.IsFunction || type.Kind == TypeKind.Seq)
        {
            return type;
        }

        foreach (AgniType part in type.Data?.Arguments ?? type.Parameters)
        {
            if (CrossingPart(part) is { } found)
            {
                return found;
            }
        }

        return (type.Key is { } key ? CrossingPart(key) : null)
            ?? (type.Element is { } element ? CrossingPart(element) : null)
            ?? (type.Failure is { } failure ? CrossingPart(failure) : null);
    }

    private bool ReportPrivateSignatureType(SyntaxNode? syntax, AgniType type, string where)
    {
        if (syntax is null || PrivateSignatureType(type) is not { } hidden)
        {
            return false;
        }

        ReportPrivateSymbol(syntax, hidden, where);
        return true;
    }

    private void ReportPrivateSymbol(SyntaxNode syntax, Symbol hidden, string where)
    {
        SourceFile source = _fileScope.Modules?.SourceOf(hidden, _file) ?? _file;
        var insertion = new SourceLocation(source, new TextSpan(hidden.Declaration!.FirstToken.Span.Start, 0));
        SyntaxToken? token = syntax.DescendantNodesAndSelf().SelectMany(node => node.ChildTokens())
            .FirstOrDefault(token => TextOf(token) == hidden.Name);
        Report(DiagnosticCodes.PublicSignaturePrivateType, token?.Span ?? syntax.Span,
            $"The private type '{hidden.Name}' cannot appear in {where}.",
            [new RelatedLocation(new SourceLocation(source, hidden.NameSpan), "the private type is declared here")],
            [new SuggestedFix($"Add 'pub' to '{hidden.Name}'", [new TextEdit(insertion, "pub ")], isMachineSafe: false)]);
    }

    private static Symbol? PrivateSignatureType(AgniType type)
    {
        if (type.Data is { IsBuiltIn: false, IsPublic: false } data)
        {
            return data.Definition;
        }

        if (type.Interface is { IsPublic: false } iface)
        {
            return iface;
        }

        if (type.Range is { IsPublic: false } range)
        {
            return range;
        }

        foreach (AgniType part in type.Data?.Arguments ?? type.Parameters)
        {
            if (PrivateSignatureType(part) is { } found)
            {
                return found;
            }
        }

        return (type.Key is { } key ? PrivateSignatureType(key) : null)
            ?? (type.Element is { } element ? PrivateSignatureType(element) : null)
            ?? (type.Failure is { } failure ? PrivateSignatureType(failure) : null);
    }
}
