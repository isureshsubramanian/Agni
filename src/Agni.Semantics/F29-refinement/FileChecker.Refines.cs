using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private void CheckRefines()
    {
        SyntaxNode? line = _tree.Root.ChildNodes().FirstOrDefault(node => node.Kind == SyntaxKind.RefinesLine);
        if (line is null || TreeReader.NameToken(line) is not { IsMissing: false } target
            || _tree.Diagnostics.Any(d => d.Severity == Severity.Error
                && line.Span.Start <= d.Location.Span.Start && d.Location.Span.Start <= line.Span.End))
        {
            return;
        }

        string name = TextOf(target);
        if (_fileScope.Modules is not { } modules)
        {
            Report(DiagnosticCodes.ModuleFileMissing, target.Span,
                $"Load this file as a program to check its refinement of '{name}'.",
                fixes: [new SuggestedFix("Remove the 'refines' line if this file stands alone",
                    [new TextEdit(Location(WholeLine(line) ?? line.Span), string.Empty)], false)]);
            return;
        }

        if (modules.Refines != line || !modules.TryGet(name, out CheckedFile? simple) || simple is null || simple.HasErrors)
        {
            return;
        }

        if (simple.Tree.Root.ChildNode(SyntaxKind.RefinesLine) is { } other)
        {
            Report(DiagnosticCodes.InvalidRefinementTarget, target.Span,
                $"'{name}' already refines another module, so it cannot be refined.",
                [new RelatedLocation(new SourceLocation(simple.Tree.File, other.FirstToken.Span), "the other 'refines' line is here")],
                [new SuggestedFix("Remove this 'refines' line",
                    [new TextEdit(Location(WholeLine(line) ?? line.Span), string.Empty)], false)]);
            return;
        }

        var expected = simple.Functions.Where(IsPublicRefinementFunction).ToDictionary(function => function.Name);
        var actual = _functions.Where(function => function.Declaration?.Kind == SyntaxKind.FunctionDeclaration)
            .Where(function => !ProofCode.IsLemma(function)).ToDictionary(function => function.Name);
        foreach (FunctionSymbol wanted in expected.Values)
        {
            if (!actual.TryGetValue(wanted.Name, out FunctionSymbol? given))
            {
                if (!_hasStrayLines && !_lostDeclarationNames.Contains(wanted.Name) && !_tree.Diagnostics.Any(d => d.Severity == Severity.Error))
                {
                    string header = RefinementHeader(simple, wanted);
                    Report(DiagnosticCodes.RefiningFunctionMissing, target.Span,
                        $"A module refining '{name}' must provide the public function '{wanted.Name}'.",
                        [Related(wanted, "the simple function is declared here")],
                        [new SuggestedFix($"Add '{header}' and implement its body",
                            [new TextEdit(Location(new TextSpan(_file.Text.Length, 0)), $"\n{header} {{\n}}\n")], false)]);
                }

                continue;
            }

            SyntaxNode declaration = given.Declaration!;
            if (_brokenBindings.Contains(given) || given.ReturnType.IsError || given.Parameters.Any(p => p.Type.IsError))
            {
                continue;
            }

            if (!given.IsPublic)
            {
                Report(DiagnosticCodes.RefiningFunctionMissing, given.NameSpan,
                    $"'{given.Name}' must be public to refine '{name}.{wanted.Name}'.",
                    [Related(wanted, "the simple function is declared here")],
                    [new SuggestedFix($"Add 'pub' to '{given.Name}'",
                        [new TextEdit(Location(new TextSpan(RouteLineSyntax.AfterRoute(declaration), 0)), "pub ")], false)]);
                continue;
            }

            SyntaxNode[] requires = [.. PromiseLines(declaration).Where(node => new PromiseSyntax(node).IsRequires)];
            _rejectedInterfaceRequires.UnionWith(requires);
            if (Conformance.SignatureDifference(wanted, given, refinement: true) is { } difference)
            {
                string header = RefinementHeader(simple, wanted);
                int end = (declaration.ChildNode(SyntaxKind.ReturnType) ?? declaration.ChildNode(SyntaxKind.ParameterList))!.Span.End;
                Report(DiagnosticCodes.RefiningSignatureMismatch, given.NameSpan,
                    $"'{given.Name}' must match '{name}.{wanted.Name}': {difference}. Use the simple module's types.",
                    [Related(wanted, "the simple function is declared here")],
                    [new SuggestedFix($"Use the header '{header}' and update its body",
                        [new TextEdit(Location(TextSpan.FromBounds(RouteLineSyntax.AfterRoute(declaration), end)), header)], false)]);
                continue;
            }

            foreach (SyntaxNode promise in requires.Where(node => !_broken.Contains(node)))
            {
                Report(DiagnosticCodes.RefiningFunctionRequires, new PromiseSyntax(promise).Keyword.Span,
                    $"'{given.Name}' may not demand more from callers than {name}.{wanted.Name} does. Remove this requires line.",
                    [Related(wanted, "the simple function is declared here")],
                    [new SuggestedFix("Remove this requires line",
                        [new TextEdit(Location(WholeLine(promise) ?? promise.Span), string.Empty)], true)]);
            }

            given.InheritedPromises = [.. PromiseLines(wanted.Declaration!)
                .Select(promise => new InheritedPromise(null, wanted, promise) { SimpleModule = simple })];
        }

        foreach (FunctionSymbol extra in actual.Values.Where(function => function.IsPublic && !expected.ContainsKey(function.Name)
            && !_brokenBindings.Contains(function)))
        {
            SyntaxToken pub = extra.Declaration!.ChildToken(TokenKind.PubKeyword)!;
            Report(DiagnosticCodes.RefiningFunctionExtra, extra.NameSpan,
                $"'{extra.Name}' cannot be public because '{name}' has no public function with that name.",
                fixes: [new SuggestedFix($"Remove 'pub' from '{extra.Name}'",
                    [new TextEdit(Location(pub.Span), string.Empty)], false)]);
        }
    }

    private static bool IsPublicRefinementFunction(FunctionSymbol function) =>
        function.IsPublic && function.Declaration?.Kind == SyntaxKind.FunctionDeclaration && !ProofCode.IsLemma(function);

    private static string RefinementHeader(CheckedFile file, FunctionSymbol function)
    {
        SyntaxNode declaration = function.Declaration!;
        int end = (declaration.ChildNode(SyntaxKind.ReturnType) ?? declaration.ChildNode(SyntaxKind.ParameterList))!.Span.End;
        return file.Tree.File.Text[RouteLineSyntax.AfterRoute(declaration)..end];
    }
}
