using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

public static partial class CoreLowering
{
    public static CoreProgram Lower(CheckedFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (file.HasErrors)
        {
            Diagnostic first = file.AllDiagnostics.First(d => d.Severity == Severity.Error);
            throw new ArgumentException(
                $"The file {file.Tree.File.Path} has errors and cannot be turned into the core form. The first is {first.Code}: {first.Message}",
                nameof(file));
        }

        var functions = new List<CoreFunction>();
        var lemmas = new List<CoreFunction>();
        var tests = new List<CoreFunction>();
        var lifted = new LiftedFunctions();
        foreach (SyntaxNode item in file.Tree.Root.ChildNodes())
        {
            switch (item.Kind)
            {
                case SyntaxKind.FunctionDeclaration when file.SymbolOf(item) is FunctionSymbol lemma && ProofCode.IsLemma(lemma):
                    lemmas.Add(new FunctionLowerer(file, lifted).LowerFunction(item, lemma) with { IsLemma = true });
                    lemmas.AddRange(PromiseHelpers(file, lemma, null, lemma.Name));
                    break;
                case SyntaxKind.FunctionDeclaration when file.SymbolOf(item) is FunctionSymbol function:
                    functions.Add(new FunctionLowerer(file, lifted).LowerFunction(item, function));
                    functions.AddRange(PromiseHelpers(file, function, null, function.Name));
                    break;
                case SyntaxKind.TestDeclaration when file.SymbolOf(item) is TestSymbol test:
                    tests.Add(new FunctionLowerer(file, lifted).LowerTest(item, test));
                    break;
                default:
                    break;
            }
        }

        foreach (RangeTypeSymbol range in file.RangeTypes)
        {
            functions.Add(new FunctionLowerer(file, lifted).LowerRuleHelper(range));
        }

        functions.AddRange(InterfacePromiseHelpers(file, lifted));
        return WithData(file, functions, tests, lifted) with
        {
            RangeTypes = [.. file.RangeTypes.Select(FunctionLowerer.DescribeRange)],
            Lemmas = lemmas,
            InterfaceImplementations = InterfaceImplementations(file),
        };
    }

    internal static CoreRangeShape? RangeShapeOf(AgniType type)
    {
        string? range = type.Kind == TypeKind.Range ? type.Name : null;
        AgniType plain = type;
        while (plain.Kind == TypeKind.Range && plain.Base is { } inner)
        {
            plain = inner;
        }

        CoreRangeShape?[] arguments = plain.Kind switch
        {
            TypeKind.List or TypeKind.Set => [RangeShapeOf(plain.Element!)],
            TypeKind.Map => [RangeShapeOf(plain.Key!), RangeShapeOf(plain.Element!)],
            TypeKind.Option => [RangeShapeOf(plain.Element!)],
            TypeKind.Result => [RangeShapeOf(plain.Element!), RangeShapeOf(plain.Failure!)],
            _ => [],
        };
        return range is null && arguments.All(static a => a is null) ? null : new CoreRangeShape(range, arguments);
    }

    internal static CoreType TypeOf(AgniType type) => type.Kind switch
    {
        TypeKind.Nothing => CoreType.Nothing,
        TypeKind.IntType => CoreType.IntType,
        TypeKind.FloatType => CoreType.FloatType,
        TypeKind.Bool => CoreType.Bool,
        TypeKind.Text => CoreType.Text,
        TypeKind.Byte => CoreType.Byte,
        TypeKind.Interface => CoreType.Interface(type.Name),
        TypeKind.Record => DeclaredDataType(type, CoreTypeKind.Record),
        TypeKind.Choice => DeclaredDataType(type, CoreTypeKind.Choice),
        TypeKind.Option => CoreBuiltInData.OptionOf(type.Element!),
        TypeKind.Result => CoreBuiltInData.ResultOf(type.Element!, type.Failure!),
        TypeKind.Seq => CoreType.SequenceOf(TypeOf(type.Element!)),
        TypeKind.List => CoreType.ListOf(TypeOf(type.Element!)),
        TypeKind.Map => CoreType.MapOf(TypeOf(type.Key!), TypeOf(type.Element!)),
        TypeKind.TypeParameter => CoreType.Parameter(type.Name, type.Position),
        TypeKind.Range => TypeOf(type.Base!),
        TypeKind.Set => CoreType.SetOf(TypeOf(type.Element!)),
        TypeKind.Function => CoreType.FunctionOf([.. type.Parameters.Select(TypeOf)], TypeOf(type.Element!)),
        _ => throw new ArgumentException($"The type {type} has no core form.", nameof(type)),
    };
}
