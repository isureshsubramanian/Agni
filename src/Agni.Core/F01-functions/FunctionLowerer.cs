using System.Globalization;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private CheckedFile _file;
    private readonly List<CoreLocal> _locals = [];
    private readonly Dictionary<Symbol, CoreLocal> _bySymbol = new(ReferenceEqualityComparer.Instance);
    private readonly Stack<int> _loops = new();
    private int _nextLoop;
    private int _nextTemporary;

    private CoreNames Names => _lifted.Names;

    public FunctionLowerer(CheckedFile file, LiftedFunctions lifted)
    {
        _file = file;
        _lifted = lifted;
    }

    public CoreFunction LowerFunction(SyntaxNode node, FunctionSymbol function, string? specialization = null)
    {
        var parameters = new List<CoreLocal>();
        _owner = specialization ?? Names.Function(function);
        _proofOnly = new FunctionSyntax(node).IsLemma;
        _typeParameters = [.. function.TypeParameters.Select(Names.ParameterOf)];
        foreach (ParameterSymbol parameter in function.Parameters)
        {
            parameters.Add(Declare(parameter, KindOf(parameter)));
        }

        CoreType returnType = Names.TypeOf(function.ReturnType);
        SyntaxNode body = new FunctionSyntax(node).Body;
        List<CoreStatement> prologue = StartEnsures(function, _owner);
        AddRefinementEnsures(function, parameters, prologue);
        List<CoreStatement> statements = FinishEnsures(prologue, LowerBody(body, returnType), parameters, returnType);
        List<CoreStatement> entry = IsExposed(function) && !_proofOnly
            ? EntryFor([.. function.Parameters.Select((p, i) => (p.Type, parameters[i], p.NameSpan))])
            : [];
        List<CoreStatement> sequenceEntry = returnType.Kind == CoreTypeKind.Seq
            ? LowerSequenceEntryChecks(function, _owner, parameters)
            : [];
        if (returnType.Kind != CoreTypeKind.Seq)
        {
            AddRefinementEntryChecks(function, parameters, entry);
            AddPublicRequiresEntryChecks(function, parameters, entry);
        }

        return new CoreFunction(
            _owner,
            CoreFunctionKind.Function,
            IsExposed(function) && specialization is null,
            parameters,
            returnType,
            [.. _locals],
            statements,
            node.Span,
            function.NameSpan)
        {
            IsAsync = function.IsAsync,
            IsSequence = returnType.Kind == CoreTypeKind.Seq,
            SequenceEntryChecks = sequenceEntry,
            Promises = Describe(_file, function, _owner, Names),
            TypeParameters = _typeParameters,
            GivesSecret = WebValueTypes.HoldsSecret(function.ReturnType),
            ReturnRange = function.ReturnType.Range is null ? null : Names.Range(function.ReturnType),
            Decreases = LowerFunctionDecreases(node, function),
            EntryChecks = entry,
            MakesTestSecret = _makesTestSecret,
        };
    }

    public CoreFunction LowerTest(SyntaxNode node, TestSymbol test)
    {
        _owner = Names.Qualify(test, "test");
        SyntaxNode body = new TestSyntax(node).Body;
        List<CoreStatement> statements = LowerBody(body, CoreType.Nothing);
        return new CoreFunction(
            test.Name,
            CoreFunctionKind.Test,
            IsPublic: false,
            [],
            CoreType.Nothing,
            [.. _locals],
            statements,
            node.Span,
            test.NameSpan)
        {
            IsAsync = body.DescendantNodesAndSelf().Any(n => n.Kind == SyntaxKind.UnaryExpression
                && n.ChildTokens().FirstOrDefault() is { Kind: TokenKind.AwaitKeyword }),
        };
    }

    private List<CoreStatement> LowerBody(SyntaxNode body, CoreType returnType)
    {
        _returnType = returnType;
        var statements = new List<CoreStatement>();
        LowerStatements(body, statements);
        if (returnType == CoreType.Nothing && statements.LastOrDefault() is not CoreJump { Kind: CoreJumpKind.Return })
        {
            statements.Add(new CoreJump(CoreJumpKind.Return, null, null, body.LastToken.Span));
        }

        return statements;
    }

    private CoreLocal Declare(Symbol symbol, CoreLocalKind kind)
    {
        var local = new CoreLocal(_locals.Count, symbol.Name, Names.TypeOf(symbol.Type), kind, symbol.NameSpan)
        {
            RangeType = Names.Range(symbol.Type),
            RangeShape = Names.RangeShapeOf(symbol.Type),
            WrittenType = kind is CoreLocalKind.MutParameter or CoreLocalKind.OwnedParameter
                && symbol.Type.Kind is TypeKind.Map or TypeKind.Set
                && symbol.Declaration is { Kind: SyntaxKind.Parameter } parameter
                    ? Formatter.OneLine(_file.Tree, new ParameterSyntax(parameter).Type)
                    : null,
        };
        _locals.Add(local);
        _bySymbol[symbol] = local;
        return local;
    }

    private CoreLocal Temporary(CoreType type, TextSpan span)
    {
        _nextTemporary++;
        var local = new CoreLocal(
            _locals.Count,
            "$t" + _nextTemporary.ToString(CultureInfo.InvariantCulture),
            type,
            CoreLocalKind.Temporary,
            span);
        _locals.Add(local);
        return local;
    }

    private CoreLocal LocalOf(SyntaxNode node)
    {
        Symbol symbol = _file.SymbolOf(node) ?? throw Unexpected(node, "has no symbol");
        return _bySymbol.TryGetValue(symbol, out CoreLocal? local) ? local : throw Unexpected(node, "names no local");
    }

    private CoreType TypeOf(SyntaxNode expression) => Names.TypeOf(_file.TypeOf(expression));

    private string TextOf(SyntaxNode node) => _file.Tree.TextOf(node);

    private static SyntaxNode? FirstExpression(SyntaxNode node) =>
        node.ChildNodes().FirstOrDefault(n => SyntaxFacts.IsExpression(n.Kind));

    private static SyntaxNode Expression(SyntaxNode node) =>
        FirstExpression(node) ?? throw Unexpected(node, "has no expression");

    private static SyntaxNode Block(SyntaxNode node) =>
        node.ChildNodes().LastOrDefault(n => n.Kind == SyntaxKind.Block) ?? throw Unexpected(node, "has no block");

    private static SyntaxNode Unwrap(SyntaxNode expression)
    {
        SyntaxNode current = expression;
        while (current.Kind == SyntaxKind.ParenthesizedExpression)
        {
            current = Expression(current);
        }

        return current;
    }

    private static NotSupportedException Unexpected(SyntaxNode node, string problem) =>
        new($"The core form cannot be made: the {node.Kind} at {node.Span} {problem}.");

    private static CoreSet Set(CoreLocal local, CoreExpression value, TextSpan span) => new(local, value, span);
}
