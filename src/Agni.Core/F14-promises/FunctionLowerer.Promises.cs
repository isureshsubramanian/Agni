using System.Globalization;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private readonly Dictionary<SyntaxNode, CoreLocal> _oldLocals = new(ReferenceEqualityComparer.Instance);
    private readonly List<CoreLocal> _oldTemporaries = [];
    private List<EnsuresLine> _ensuresLines = [];
    private CoreLocal? _resultLocal;
    private CoreLocal? _resultTemporary;
    private string _promiser = string.Empty;
    private CoreType[] _ownTypeArguments = [];

    internal static IReadOnlyList<PromiseSyntax> PromisesOf(FunctionSymbol function) =>
        function.Declaration?.Kind switch
        {
            SyntaxKind.FunctionDeclaration => [.. new FunctionSyntax(function.Declaration).Promises.Where(p => p.Condition is not null)],
            SyntaxKind.InterfaceMember => [.. new InterfaceMemberSyntax(function.Declaration).Promises.Where(p => p.Condition is not null)],
            _ => [],
        };

    internal static string HelperName(string owner, bool ensures, int number) =>
        owner + (ensures ? "$ensures$" : "$requires$") + number.ToString(CultureInfo.InvariantCulture);

    internal static IReadOnlyList<CorePromise> Describe(CheckedFile file, FunctionSymbol function, string owner, CoreNames names)
    {
        var promises = new List<CorePromise>();
        int requires = 0;
        int ensures = 0;
        foreach (PromiseSyntax promise in PromisesOf(function))
        {
            int number = promise.IsRequires ? ++requires : ++ensures;
            promises.Add(new CorePromise(
                promise.IsRequires ? CorePromiseKind.Requires : CorePromiseKind.Ensures,
                HelperName(owner, !promise.IsRequires, number),
                PromiseText(file, promise),
                promise.Node.Span)
            {
                DisplayText = MultilinePromiseText(file.Tree, promise),
            });
        }

        promises.AddRange(DescribeRefinement(function, names));
        return promises;
    }

    private static string PromiseText(CheckedFile file, PromiseSyntax promise) =>
        file.Tree.TextOf(promise.Keyword) + " " + Formatter.OneLine(file.Tree, promise.Condition!);

    private static string? MultilinePromiseText(SyntaxTree tree, PromiseSyntax promise)
    {
        string[] lines = tree.TextOf(promise.Condition!).ReplaceLineEndings("\n").Split('\n');
        if (lines.Length == 1)
        {
            return null;
        }

        int indent = tree.File.GetPosition(promise.Keyword.Span.Start).Column - 1;
        for (int i = 1; i < lines.Length; i++)
        {
            string line = lines[i];
            int leading = line.Length - line.TrimStart().Length;
            lines[i] = line[Math.Min(leading, indent)..].TrimEnd();
        }

        return tree.TextOf(promise.Keyword) + " " + string.Join("\n", lines);
    }

    internal static IEnumerable<SyntaxNode> OldNodes(FunctionSymbol function) =>
        PromisesOf(function)
            .Where(p => !p.IsRequires)
            .SelectMany(p => p.Condition!.DescendantNodesAndSelf())
            .Where(n => n.Kind == SyntaxKind.OldExpression);

    private List<CoreStatement> StartEnsures(FunctionSymbol function, string owner, IReadOnlyList<AgniType>? ownerParameters = null)
    {
        var prologue = new List<CoreStatement>();
        _promiser = owner;
        _ownTypeArguments = [.. (ownerParameters ?? function.TypeParameters).Select(Names.TypeOf)];
        int number = 0;
        foreach (PromiseSyntax promise in PromisesOf(function).Where(p => !p.IsRequires))
        {
            number++;
            _ensuresLines.Add(new EnsuresLine(HelperName(owner, ensures: true, number), PromiseText(_file, promise)));
        }

        if (_ensuresLines.Count == 0)
        {
            return prologue;
        }

        foreach (SyntaxNode old in OldNodes(function))
        {
            CoreExpression value = LowerValue(Expression(old), prologue);
            CoreLocal kept = Temporary(value.Type, old.Span);
            prologue.Add(Set(kept, value, old.Span));
            _oldTemporaries.Add(kept);
        }

        return prologue;
    }

    private List<CoreStatement> FinishEnsures(List<CoreStatement> prologue, List<CoreStatement> body, IReadOnlyList<CoreLocal> parameters, CoreType returnType)
    {
        if (_ensuresLines.Count == 0)
        {
            return body;
        }

        var statements = new List<CoreStatement>(prologue);
        statements.AddRange(WithEnsures(body, parameters, returnType));
        return statements;
    }

    private List<CoreStatement> WithEnsures(IReadOnlyList<CoreStatement> statements, IReadOnlyList<CoreLocal> parameters, CoreType returnType)
    {
        var changed = new List<CoreStatement>();
        foreach (CoreStatement statement in statements)
        {
            switch (statement)
            {
                case CoreJump { Kind: CoreJumpKind.Return } jump:
                    AddEnsuresChecks(jump, parameters, returnType, changed);
                    break;
                case CoreIf choice:
                    changed.Add(choice with
                    {
                        Then = WithEnsures(choice.Then, parameters, returnType),
                        Else = WithEnsures(choice.Else, parameters, returnType),
                    });
                    break;
                case CoreSequenceLoop loop:
                    changed.Add(loop with { Body = WithEnsures(loop.Body, parameters, returnType) });
                    break;
                case CoreLoop loop:
                    changed.Add(loop with
                    {
                        Before = WithEnsures(loop.Before, parameters, returnType),
                        Body = WithEnsures(loop.Body, parameters, returnType),
                        Next = WithEnsures(loop.Next, parameters, returnType),
                    });
                    break;
                default:
                    changed.Add(statement);
                    break;
            }
        }

        return changed;
    }

    private void AddEnsuresChecks(CoreJump jump, IReadOnlyList<CoreLocal> parameters, CoreType returnType, List<CoreStatement> into)
    {
        TextSpan at = jump.Span;
        CoreExpression? given = null;
        if (jump.Value is not null)
        {
            _resultTemporary ??= Temporary(returnType, at);
            into.Add(Set(_resultTemporary, jump.Value, at) with { NoShare = jump.Value is CoreRead read && !parameters.Contains(read.Local) });
            given = new CoreRead(_resultTemporary, at);
        }

        foreach (EnsuresLine line in _ensuresLines)
        {
            var arguments = new List<CoreExpression>();
            arguments.AddRange(parameters.Skip(line.Origin is null ? 0 : 1).Select(p => new CoreRead(p, at)));
            if (given is not null)
            {
                arguments.Add(given);
            }

            arguments.AddRange((line.OldValues ?? _oldTemporaries).Select(o => new CoreRead(o, at)));
            var condition = new CoreCall(line.Helper, arguments, CoreType.Bool, at)
            {
                TypeArguments = line.Origin is null ? _ownTypeArguments : [],
            };
            into.Add(new CoreCheck(CoreCheckKind.Ensures, condition, line.Text, line.Origin ?? at)
            {
                Promiser = _promiser,
            });
        }

        into.Add(jump with { Value = given });
    }

    private List<CoreExpression> CheckRequires(FunctionSymbol function, string owner, List<CoreExpression> arguments, TextSpan span, List<CoreStatement> into, IReadOnlyList<CoreType>? typeArguments = null)
    {
        if (RefinementRequirements(function, typeArguments ?? []) is { } inherited)
        {
            return CheckRequires(arguments, span, into, [inherited]);
        }

        return CheckDeclaredRequires(function, owner, arguments, span, into, typeArguments ?? []);
    }

    private List<CoreExpression> CheckDeclaredRequires(FunctionSymbol function, string owner, List<CoreExpression> arguments, TextSpan span,
        List<CoreStatement> into, IReadOnlyList<CoreType> typeArguments)
    {
        PromiseSyntax[] requires = [.. PromisesOf(function).Where(p => p.IsRequires)];
        return requires.Length == 0
            ? arguments
            : CheckRequires(arguments, span, into, [new RequiresGroup(owner, requires, SkipReceiver: false, typeArguments, Names.FileOf(function) ?? _file)]);
    }

    private void AddPublicRequiresEntryChecks(FunctionSymbol function, IReadOnlyList<CoreLocal> parameters, List<CoreStatement> entry)
    {
        if (function.IsPublic && !_proofOnly)
        {
            TextSpan at = function.NameSpan;
            CheckDeclaredRequires(function, _owner, [.. parameters.Select(p => new CoreRead(p, at))], at, entry, _ownTypeArguments);
        }
    }

    private List<CoreExpression> CheckRequires(List<CoreExpression> arguments, TextSpan span, List<CoreStatement> into, IReadOnlyList<RequiresGroup> groups)
    {
        var kept = new List<CoreExpression>();
        var values = new List<CoreExpression>();
        foreach (CoreExpression argument in arguments)
        {
            if (argument is CoreRef reference)
            {
                kept.Add(argument);
                values.Add(new CoreRead(reference.Local, reference.Span));
            }
            else if (IsStable(argument))
            {
                kept.Add(argument);
                values.Add(argument);
            }
            else
            {
                CoreLocal held = Temporary(argument.Type, argument.Span);
                into.Add(Set(held, argument, argument.Span));
                kept.Add(new CoreRead(held, argument.Span));
                values.Add(new CoreRead(held, argument.Span));
            }
        }

        foreach (RequiresGroup group in groups)
        {
            CoreExpression[] inputs = [.. values.Skip(group.SkipReceiver ? 1 : 0)];
            for (int i = 0; i < group.Lines.Count; i++)
            {
                into.Add(new CoreCheck(
                    CoreCheckKind.Requires,
                    new CoreCall(HelperName(group.Owner, ensures: false, i + 1), inputs, CoreType.Bool, span) { TypeArguments = group.TypeArguments },
                    group.Promiser is null ? PromiseText(group.File, group.Lines[i]) : RefinementPromiseText(group.File, group.Lines[i]),
                    span)
                {
                    Promiser = Agni.Semantics.PackageContractModule.WithoutMark(group.Promiser ?? group.Owner),
                });
            }
        }

        return kept;
    }

    public CoreFunction LowerPromiseHelper(FunctionSymbol function, DataTypeSymbol? owner, string name, PromiseSyntax promise, SyntaxNode? oldValue = null,
        (CheckedFile Source, SyntaxNode Node)[]? refinementOldNodes = null)
    {
        var parameters = new List<CoreLocal>();
        if (owner is not null)
        {
            var receiver = new CoreLocal(_locals.Count, "$self", Names.TypeOf(owner.Type), CoreLocalKind.Parameter, owner.NameSpan);
            _locals.Add(receiver);
            _receiver = receiver;
            parameters.Add(receiver);
        }

        foreach (ParameterSymbol parameter in function.Parameters)
        {
            parameters.Add(Declare(parameter, CoreLocalKind.Parameter));
        }

        if (!promise.IsRequires && oldValue is null)
        {
            if (function.ReturnType.Kind != TypeKind.Nothing)
            {
                _resultLocal = HelperParameter("$result", Names.TypeOf(function.ReturnType), promise.Keyword.Span);
                parameters.Add(_resultLocal);
            }

            int number = 0;
            var oldNodes = refinementOldNodes
                ?? (function.InterfaceOwner is null ? OldNodes(function) : OldNodes(promise)).Select(node => (_file, node));
            foreach ((CheckedFile source, SyntaxNode old) in oldNodes)
            {
                number++;
                CoreLocal local = HelperParameter("$old" + number.ToString(CultureInfo.InvariantCulture),
                    Names.TypeOf(source.TypeOf(old)), old.Span);
                _oldLocals[old] = local;
                parameters.Add(local);
            }
        }

        var body = new List<CoreStatement>();
        SyntaxNode expression = oldValue is null ? promise.Condition! : Expression(oldValue);
        CoreExpression kept = LowerValue(expression, body);
        body.Add(new CoreJump(CoreJumpKind.Return, null, kept, expression.Span));
        return new CoreFunction(name, CoreFunctionKind.Function, IsPublic: false, parameters, kept.Type, [.. _locals], body, promise.Node.Span, promise.Keyword.Span)
        {
            IsPromise = true,
            TypeParameters = [.. (owner?.TypeParameters ?? function.TypeParameters).Select(Names.TypeOf)],
        };
    }

    private CoreLocal HelperParameter(string name, CoreType type, TextSpan span)
    {
        var local = new CoreLocal(_locals.Count, name, type, CoreLocalKind.Parameter, span);
        _locals.Add(local);
        return local;
    }

    private CoreRead? ReadPromiseName(SyntaxNode expression) =>
        expression.ChildTokens().FirstOrDefault() is { Kind: TokenKind.ResultKeyword }
            ? new CoreRead(_resultLocal ?? throw Unexpected(expression, "reads 'result' outside an ensures line"), expression.Span)
            : null;

    private CoreRead ReadOld(SyntaxNode expression) =>
        _oldLocals.TryGetValue(expression, out CoreLocal? local)
            ? new CoreRead(local, expression.Span)
            : throw Unexpected(expression, "reads 'old(...)' outside an ensures line");

    private sealed record RequiresGroup(string Owner, IReadOnlyList<PromiseSyntax> Lines, bool SkipReceiver, IReadOnlyList<CoreType> TypeArguments, CheckedFile File, string? Promiser = null);

    private sealed record EnsuresLine(string Helper, string Text, TextSpan? Origin = null, IReadOnlyList<CoreLocal>? OldValues = null);
}
