using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private void CheckCalc(SyntaxNode calc)
    {
        if (_broken.Contains(calc) || calc.ChildToken(TokenKind.OpenBrace) is not { IsMissing: false })
        {
            foreach (SyntaxNode term in calc.ChildNodes().Where(n => TreeReader.IsExpression(n.Kind)))
            {
                CheckExpression(term);
            }

            return;
        }

        SyntaxNode[] terms = [.. calc.ChildNodes().Where(n => TreeReader.IsExpression(n.Kind) && !TreeReader.IsAlreadyReported(n))];
        bool typed = true;
        foreach (SyntaxNode term in terms)
        {
            AgniType type = CheckExpression(term);
            AgniType plain = type;
            while (plain.Kind == TypeKind.Range && plain.Base is { } inner)
            {
                plain = inner;
            }

            if (plain.Kind is TypeKind.Error)
            {
                typed = false;
            }
            else if (plain.Kind is not (TypeKind.IntType or TypeKind.Byte))
            {
                typed = false;
                Report(DiagnosticCodes.CalcStep, term.Span, $"A 'calc' chain compares whole numbers, but this value is {type}.");
            }
        }

        SyntaxToken[] operators = [.. calc.ChildTokens().Where(static t => ProofCode.IsCalcOperator(t.Kind))];
        if (!typed || calc.ChildNodes().Any(static n => n.Kind == SyntaxKind.SkippedTokens))
        {
            return;
        }

        if (terms.Length < 2)
        {
            Report(DiagnosticCodes.CalcStep, calc.Span, "A 'calc' chain needs at least two values joined by '==', '<', '<=', '>' or '>=', as in 'calc { a + a == 2 * a }'.");
            return;
        }

        if (operators.FirstOrDefault(static o => o.Kind == TokenKind.BangEqual) is { } unequal)
        {
            Report(DiagnosticCodes.CalcStep, unequal.Span, "'!=' is not a step of a 'calc' chain: a chain of steps says how the first value compares with the last, and 'differs from' does not carry over from step to step.");
            return;
        }

        bool up = operators.Any(static o => o.Kind is TokenKind.Less or TokenKind.LessEqual);
        if (up && operators.FirstOrDefault(static o => o.Kind is TokenKind.Greater or TokenKind.GreaterEqual) is { } down)
        {
            Report(DiagnosticCodes.CalcStep, down.Span, "A 'calc' chain goes up ('<', '<=') or down ('>', '>='), not both; split it into two chains.");
        }
    }

    private void CheckHole(SyntaxNode hole)
    {
        if (!ProofCode.IsWellFormedHole(hole))
        {
            return;
        }

        _holes.Add(hole);
    }

    private readonly List<SyntaxNode> _holes = [];

    private void CheckProofCode()
    {
        bool proofFile = ProofCode.IsProofFile(_file.Path);
        foreach (SyntaxNode item in _tree.Root.ChildNodes())
        {
            switch (item.Kind)
            {
                case SyntaxKind.FunctionDeclaration when new FunctionSyntax(item).IsLemma:
                    CheckLemmaHeader(item);
                    CheckLemmaSteps(new FunctionSyntax(item).Body);
                    break;
                case SyntaxKind.FunctionDeclaration when proofFile && TreeReader.NameToken(item) is { } name && string.Equals(TextOf(name), MainName, StringComparison.Ordinal):
                    Report(DiagnosticCodes.ProofFileContent, name.Span, "A proof file never runs, so it has no 'main'; move 'main' to an ordinary .agni file.");
                    break;
                case SyntaxKind.TestDeclaration when proofFile:
                    Report(DiagnosticCodes.ProofFileContent, item.FirstToken.Span, "A proof file never runs, so it has no 'test' blocks; move the test to an ordinary .agni file.");
                    break;
                case SyntaxKind.ForeignDeclaration when proofFile:
                    Report(DiagnosticCodes.ProofFileContent, item.FirstToken.Span, "A proof file never runs, so it cannot call .NET; move the 'foreign' block to an ordinary .agni file.");
                    break;
                case SyntaxKind.UseLine when !proofFile && _fileScope.Modules is null:
                    CheckUseOfProofFile(item);
                    break;
                default:
                    break;
            }
        }

        CheckLemmaPlaces();
        foreach (HoleView hole in ProofCode.Holes(_tree, n => _symbols.GetValueOrDefault(n)).Where(h => _holes.Any(s => s.Span == h.Span)))
        {
            _diagnostics.Add(new Diagnostic(DiagnosticCodes.ProofHole.Code, Severity.Warning, hole.Message, Location(hole.Span), null, null));
        }
    }

    private void CheckUseOfProofFile(SyntaxNode use)
    {
        if (TreeReader.NameToken(use) is not { IsMissing: false } name)
        {
            return;
        }

        string? folder = Path.GetDirectoryName(Path.GetFullPath(_file.Path));
        string proof = Path.Combine(folder ?? ".", TextOf(name) + ProofCode.ProofFileEnding);
        if (File.Exists(proof))
        {
            Report(
                DiagnosticCodes.DependsOnProofFile,
                name.Span,
                $"'{TextOf(name)}' is the proof file {Path.GetFileName(proof)}; code that runs and carries promises cannot depend on proof-only code. Move the lemma this file needs into it, or remove the 'use' line.");
        }
    }

    private void CheckLemmaHeader(SyntaxNode lemma)
    {
        if (lemma.ChildToken(TokenKind.PubKeyword) is { } pub)
        {
            Report(DiagnosticCodes.LemmaHeader, pub.Span, "A lemma is proof-only and never runs, so it is not 'pub'; remove 'pub'.");
        }

        if (lemma.ChildNode(SyntaxKind.GenericParameterList) is { } generic)
        {
            Report(DiagnosticCodes.LemmaHeader, generic.Span, "A lemma has no type parameters yet; write it for one type.");
        }

        foreach (ParameterSyntax parameter in new FunctionSyntax(lemma).Parameters)
        {
            if (parameter.Marker is { } marker)
            {
                Report(DiagnosticCodes.LemmaHeader, marker.Span, $"A lemma never runs, so it changes nothing: its parameters cannot be '{TextOf(marker)}'.");
            }
        }
    }

    private void CheckLemmaSteps(SyntaxNode block)
    {
        if (block.Kind != SyntaxKind.Block)
        {
            return;
        }

        foreach (SyntaxNode statement in TreeReader.Statements(block))
        {
            switch (statement.Kind)
            {
                case SyntaxKind.LetStatement or SyntaxKind.AssertStatement or SyntaxKind.CalcStatement or SyntaxKind.HoleStatement
                    or SyntaxKind.YieldStatement or SyntaxKind.NotYetSupported or SyntaxKind.SkippedTokens:
                    break;
                case SyntaxKind.ReturnStatement when TreeReader.FirstExpression(statement) is null:
                    break;
                case SyntaxKind.ExpressionStatement when TreeReader.FirstExpression(statement) is { } expression:
                    SyntaxNode inner = TreeReader.Unwrap(expression);
                    if (inner.Kind is SyntaxKind.IfExpression or SyntaxKind.MatchExpression)
                    {
                        foreach (SyntaxNode nested in inner.DescendantNodesAndSelf().Where(static n => n.Kind == SyntaxKind.Block).Where(b => IsDirectBranch(inner, b)))
                        {
                            CheckLemmaSteps(nested);
                        }
                    }
                    else if (inner.Kind != SyntaxKind.CallExpression || _symbols.GetValueOrDefault(inner) is not FunctionSymbol called || !ProofCode.IsLemma(called))
                    {
                        if (!TreeReader.IsAlreadyReported(inner))
                        {
                            Report(DiagnosticCodes.LemmaBodyStep, statement.Span, "A lemma's body is a proof that never runs; this line does something, so it belongs in a function. A lemma holds 'let', 'if', 'match', 'assert', 'calc', '??' and lemma calls.");
                        }
                    }

                    break;
                default:
                    Report(DiagnosticCodes.LemmaBodyStep, statement.FirstToken.Span, $"A lemma's body is a proof that never runs, so '{TextOf(statement.FirstToken)}' has no place in it. A lemma holds 'let', 'if', 'match', 'assert', 'calc', '??' and lemma calls.");
                    break;
            }
        }
    }

    private static bool IsDirectBranch(SyntaxNode choice, SyntaxNode block)
    {
        foreach (SyntaxNode child in choice.ChildNodes())
        {
            if (ReferenceEquals(child, block))
            {
                return true;
            }

            if (child.Kind is SyntaxKind.ElseIfClause or SyntaxKind.ElseClause or SyntaxKind.MatchBody or SyntaxKind.MatchArm
                && child.DescendantNodesAndSelf().Contains(block)
                && !child.DescendantNodesAndSelf().Any(n => n.Kind is SyntaxKind.IfExpression or SyntaxKind.MatchExpression && n.DescendantNodesAndSelf().Skip(1).Contains(block)))
            {
                return true;
            }
        }

        return false;
    }

    private bool IsLemmaCall(SyntaxNode node) =>
        node.Kind == SyntaxKind.CallExpression && _symbols.GetValueOrDefault(node) is FunctionSymbol function && ProofCode.IsLemma(function);

    private void CheckLemmaPlaces()
    {
        var allowed = new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance);
        foreach (SyntaxNode item in _tree.Root.ChildNodes())
        {
            SyntaxNode? body = item.Kind switch
            {
                SyntaxKind.FunctionDeclaration => new FunctionSyntax(item).Body,
                SyntaxKind.TestDeclaration => TreeReader.Block(item),
                _ => null,
            };
            if (body is null)
            {
                continue;
            }

            foreach (SyntaxNode statement in body.DescendantNodesAndSelf().Where(static n => n.Kind == SyntaxKind.ExpressionStatement))
            {
                if (TreeReader.FirstExpression(statement) is { } expression && TreeReader.Unwrap(expression) is { Kind: SyntaxKind.CallExpression } call)
                {
                    allowed.Add(call);
                }
            }

            foreach (SyntaxNode inline in body.DescendantNodesAndSelf().Where(static n => n.Kind == SyntaxKind.FunctionExpression))
            {
                foreach (SyntaxNode call in inline.DescendantNodesAndSelf().Where(static n => n.Kind == SyntaxKind.CallExpression))
                {
                    allowed.Remove(call);
                }
            }
        }

        var callees = new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance);
        foreach (SyntaxNode call in _tree.Root.DescendantNodesAndSelf().Where(static n => n.Kind == SyntaxKind.CallExpression))
        {
            if (call.Children.Count > 0 && call.Children[0] is SyntaxNode callee)
            {
                callees.Add(callee);
            }
        }

        foreach (SyntaxNode node in _tree.Root.DescendantNodesAndSelf())
        {
            if (callees.Contains(node))
            {
                continue;
            }

            if (node.Kind is not (SyntaxKind.CallExpression or SyntaxKind.NameExpression)
                || _symbols.GetValueOrDefault(node) is not FunctionSymbol function || !ProofCode.IsLemma(function))
            {
                continue;
            }

            if (node.Kind == SyntaxKind.CallExpression && allowed.Contains(node))
            {
                continue;
            }

            Report(
                DiagnosticCodes.LemmaCallPlace,
                node.Span,
                node.Kind == SyntaxKind.CallExpression
                    ? $"'{function.Name}' is a lemma: it gives back nothing and never runs, so it is called on a line of its own inside a function or lemma body, never as a value, inside a promise or in an inline function."
                    : $"'{function.Name}' is a lemma, which never runs, so it cannot be used as a function value.");
        }
    }
}
