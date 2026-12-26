using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

public static partial class CoreLowering
{
    public static CoreProgram Lower(CheckedFile file) => LowerFile(file, CoreNames.SingleFile);

    private static CoreProgram LowerFile(CheckedFile file, CoreNames names, IReadOnlyDictionary<string, CoreDataType>? allTypes = null, CancellationToken cancellationToken = default)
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
        var lifted = new LiftedFunctions(names);
        foreach (SyntaxNode item in file.Tree.Root.ChildNodes())
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (item.Kind)
            {
                case SyntaxKind.FunctionDeclaration when file.SymbolOf(item) is FunctionSymbol lemma && ProofCode.IsLemma(lemma):
                    lemmas.Add(new FunctionLowerer(file, lifted).LowerFunction(item, lemma) with { IsLemma = true });
                    lemmas.AddRange(PromiseHelpers(file, lemma, null, names.Function(lemma), lifted));
                    break;
                case SyntaxKind.FunctionDeclaration when file.SymbolOf(item) is FunctionSymbol function:
                    functions.Add(new FunctionLowerer(file, lifted).LowerFunction(item, function));
                    functions.AddRange(PromiseHelpers(file, function, null, names.Function(function), lifted));
                    functions.AddRange(RefinementPromiseHelpers(file, function, lifted));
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
            cancellationToken.ThrowIfCancellationRequested();
            functions.Add(new FunctionLowerer(file, lifted).LowerRuleHelper(range));
        }

        functions.AddRange(InterfacePromiseHelpers(file, lifted));
        functions.AddRange(InterfaceRangeValidators(file, lifted));
        List<CoreRoute> routes = LowerRoutes(file, names, lifted);
        CoreProgram lowered = BuiltInRules.AddTo(WithData(file, functions, tests, lifted, names, allTypes, cancellationToken) with
        {
            RangeTypes = [.. file.RangeTypes.Select(range => FunctionLowerer.DescribeRange(range, names))],
            Lemmas = lemmas,
            Database = file.DatabaseSettings,
            Routes = Numbered(routes),
            StaticFiles = StaticLinesOf(file, names),
            Accounts = AccountsOf([file], names),
            Serves = file.Serve is not null,
            Interfaces = DescribeInterfaces(file, names),
            ProvidedInterfaces = ProvidedInterfaces(file, names),
            InterfaceContracts = InterfaceContracts([file], names),
            InterfaceProviders = InterfaceProviders([file], names),
            InterfaceImplementations = InterfaceImplementations(file, names),
        });
        return lowered with { Handlers = [.. lowered.Routes.Select(static route => route.Function)] };
    }

}
