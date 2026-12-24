using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Fallbacks;
using Agni.Obligations;
using Agni.Prover;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.SpecQuality;

public enum WrongVersionVerdict { Caught, Proved, Tested, NotChecked }

public sealed record WrongVersion(
    string Body, WrongVersionVerdict Verdict, IReadOnlyList<(string Name, string Value)> Inputs,
    string ActualResult, string ReplacementResult);

public sealed record WrongVersionScore(int Caught, int Tried)
{
    public string Grade => Caught == Tried ? "strong" : Caught >= Tried - Caught ? "fair" : "weak";

    public string Text => string.Create(CultureInfo.InvariantCulture, $"caught {Caught} of {Tried} wrong versions ({Grade})");
}

public sealed record WrongVersionReport(
    IReadOnlyList<WrongVersion> Versions, IReadOnlyList<SpecFinding> Findings, WrongVersionScore Score, string? Reason);

public static class WrongVersions
{
    public const int Limit = 8;

    public const string FindingKind = "wrong-version";

    public const string BudgetUsed = "the specification work budget is used up";

    public static async Task<WrongVersionReport> InspectAsync(SpecSource source, string function, SpecBudget budget, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(budget);
        cancellationToken.ThrowIfCancellationRequested();
        SyntaxTree tree = await DeepWork.RunAsync(() => Parser.Parse(new SourceFile(source.Path, source.Text)), cancellationToken).ConfigureAwait(false);
        SpecCheck check = await SpecCopies.CheckAsync(source, tree, cancellationToken).ConfigureAwait(false);
        if (check.HasErrors)
        {
            return new WrongVersionReport([], [], new WrongVersionScore(0, 0), SpecProbes.FileHasErrors);
        }

        CoreProgram program = await DeepWork.RunAsync(check.Lower, cancellationToken).ConfigureAwait(false);
        return await InspectAsync(source, check.File, program, function, budget, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<WrongVersionReport> InspectAsync(
        SpecSource source, CheckedFile file, CoreProgram program, string name, SpecBudget budget, CancellationToken cancellationToken)
    {
        var versions = new List<WrongVersion>();
        var findings = new List<SpecFinding>();
        WrongVersionReport Finish(string? reason = null) =>
            new(versions, findings, new WrongVersionScore(versions.Count(static v => v.Verdict == WrongVersionVerdict.Caught), versions.Count), reason);

        if (file.HasErrors || FindSymbol(file, name) is not { Declaration: { } node } symbol)
        {
            return Finish();
        }

        var syntax = new FunctionSyntax(node);
        if (!syntax.Promises.Any(static p => !p.IsRequires && p.Condition is not null))
        {
            return Finish();
        }

        string coreName = SpecCopies.CoreName(program, name);
        if (program.FindFunction(coreName) is { } written && WrongVersionInputs.DatabaseReason(program, written) is { } database)
        {
            return Finish(database);
        }

        if (Unsupported(syntax) is { } unsupported)
        {
            return Finish(unsupported);
        }

        if (program.FindFunction(coreName) is not { } function)
        {
            return Finish("the function has no runnable body");
        }

        if (function.TypeParameters.Count > 0 || function.Parameters.Any(static p => p.Type.HoldsTypeParameter))
        {
            return Finish("generic functions are not checked");
        }

        if (function.ReturnType == CoreType.Nothing || function.IsSequence)
        {
            return Finish("the function has no comparable result");
        }

        if (!WrongVersionInputs.CanRun(program, function))
        {
            return Finish("the function could not be checked for .NET calls");
        }

        if (budget.IsExhausted)
        {
            return Finish(BudgetUsed);
        }

        WrongVersionExamples examples = await WrongVersionInputs.ExamplesAsync(program, function, RunAsync, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<WrongVersionInput> generated = await WrongVersionInputs.GenerateAsync(
            program, function, RunAsync, () => budget.IsExhausted, cancellationToken).ConfigureAwait(false);
        var samples = new List<(WrongVersionInput Input, string Result)>();
        var seenInputs = new HashSet<string>(StringComparer.Ordinal);
        foreach (WrongVersionInput input in examples.Inputs.Concat(generated))
        {
            if (!seenInputs.Add(string.Join('\n', input.Shown.Select(static i => i.Text))))
            {
                continue;
            }

            CoreRunResult run = await RunAsync(program, coreName, input.Values, false, cancellationToken).ConfigureAwait(false);
            if (run.Outcome == CoreRunOutcome.Finished && Show(run.Value, function.ReturnType, program) is { } result)
            {
                samples.Add((input, result));
            }
        }

        if (samples.Count == 0)
        {
            return Finish(budget.IsExhausted ? BudgetUsed : "no sampled input gave a result that could be compared");
        }

        SyntaxTree tree = file.Tree;
        var seenBodies = new HashSet<string>(StringComparer.Ordinal);
        string original = Formatter.OneLine(tree, syntax.Body);
        int attempted = 0;
        foreach (string body in Catalogue(tree, syntax, symbol, examples.FirstResult))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (attempted == Limit || budget.IsExhausted)
            {
                break;
            }

            EditResult edit = StructuredEdit.Apply(tree, new EditInstruction(EditKind.ReplaceBody, name, Text: body), static _ => null);
            if (!edit.Succeeded || edit.Text is not { } text)
            {
                continue;
            }

            SyntaxTree edited = Parser.Parse(new SourceFile(tree.File.Path, text));
            SpecCheck copyCheck = await SpecCopies.CheckAsync(source, edited, cancellationToken).ConfigureAwait(false);
            CheckedFile checkedCopy = copyCheck.File;
            if (copyCheck.HasErrors || FindSymbol(checkedCopy, name)?.Declaration?.ChildNode(SyntaxKind.Block) is not { } replacement)
            {
                continue;
            }

            string formatted = Formatter.OneLine(checkedCopy.Tree, replacement);
            if (formatted == original || !seenBodies.Add(formatted))
            {
                continue;
            }

            attempted++;
            CoreProgram copy = await DeepWork.RunAsync(copyCheck.Lower, cancellationToken).ConfigureAwait(false);
            string copyName = SpecCopies.CoreName(copy, name);
            if (copy.FindFunction(copyName) is not { } copied || !WrongVersionInputs.CanRun(copy, copied))
            {
                continue;
            }

            WrongVersion? difference = null;
            bool caught = false;
            bool completed = true;
            foreach ((WrongVersionInput input, string real) in samples)
            {
                if (budget.IsExhausted)
                {
                    completed = false;
                    break;
                }

                CoreRunResult run = await RunAsync(copy, copyName, input.Values, true, cancellationToken).ConfigureAwait(false);
                if (run.Outcome != CoreRunOutcome.Finished || Show(run.Value, function.ReturnType, copy) is not { } changed)
                {
                    completed = false;
                    continue;
                }

                caught |= run.EnsuresFailed;
                if (!string.Equals(real, changed, StringComparison.Ordinal))
                {
                    difference ??= new WrongVersion(formatted, WrongVersionVerdict.NotChecked,
                        [.. input.Shown.Select(static i => (i.Name, i.Text))], real, changed);
                }

                if (caught && difference is not null)
                {
                    break;
                }
            }

            if (difference is null)
            {
                continue;
            }

            WrongVersionVerdict verdict = WrongVersionVerdict.NotChecked;
            if (caught)
            {
                verdict = WrongVersionVerdict.Caught;
            }
            else if (!budget.IsExhausted)
            {
                var options = new VerifyOptions
                {
                    OnlyFunctions = new HashSet<string>([copyName], StringComparer.Ordinal),
                    FileWorkBudget = Math.Min(Verifier.FileWorkBudget, budget.Remaining),
                };
                CoreProgram verification = source.PrepareVerification?.Invoke(copy) ?? copy;
                VerificationReport proof = await Counterexamples.VerifyAsync(verification, options, runMain: false, new ReplayRuns(), null, SolverBudget.Default, cancellationToken)
                    .ConfigureAwait(false);
                budget.Spend(proof.TotalWork);
                PromiseVerdict[] ensures = [.. proof.Promises.Where(p => p.Function == copyName && p.Promise.Kind == CorePromiseKind.Ensures)];
                if (ensures.Any(static p => p.IsBroken))
                {
                    verdict = WrongVersionVerdict.Caught;
                }
                else if (ensures.Length == function.Promises.Count(static p => p.Kind == CorePromiseKind.Ensures)
                    && ensures.All(static p => p.Proved))
                {
                    verdict = WrongVersionVerdict.Proved;
                }
                else if (completed)
                {
                    verdict = WrongVersionVerdict.Tested;
                }
            }

            WrongVersion version = difference with { Verdict = verdict };
            versions.Add(version);
            if (verdict is WrongVersionVerdict.Proved or WrongVersionVerdict.Tested)
            {
                findings.Add(Finding(name, version));
            }
        }

        return Finish(budget.IsExhausted ? BudgetUsed : null);

        async Task<CoreRunResult> RunAsync(CoreProgram target, string functionName, IReadOnlyList<object> values, bool observe, CancellationToken token)
        {
            if (budget.IsExhausted)
            {
                return new CoreRunResult(CoreRunOutcome.OutOfSteps, null, null, null, 0);
            }

            var limits = new CoreRunLimits { StepBudget = Math.Min(GeneratedTestOptions.DefaultStepBudget, budget.Remaining) };
            CoreRunResult run = await CoreInterpreter.CallAsync(target, functionName, values, TextWriter.Null, limits, observe, token).ConfigureAwait(false);
            budget.Spend(Math.Min(run.Steps, limits.StepBudget));
            return run;
        }
    }

    private static FunctionSymbol? FindSymbol(CheckedFile file, string name) =>
        file.Functions.FirstOrDefault(f => f.Name == name)
        ?? file.DataTypes.SelectMany(static d => d.Members).FirstOrDefault(m => m.QualifiedName == name)?.Function;

    private static string? Unsupported(FunctionSyntax syntax)
    {
        if (syntax.IsLemma)
        {
            return "lemmas are proof-only";
        }

        if (syntax.IsAsync || syntax.GenericParameters is not null)
        {
            return syntax.IsAsync ? "async functions are not checked" : "generic functions are not checked";
        }

        if (syntax.IsMutating || syntax.Parameters.Any(static p => p.Marker is not null))
        {
            return "mut and owned parameters are not checked";
        }

        if (syntax.Promises.Any(static p => p.Node.DescendantNodesAndSelf().Any(static n => n.Kind == SyntaxKind.OldExpression)))
        {
            return "promises using old(...) are not checked";
        }

        return null;
    }

    private static IEnumerable<string> Catalogue(SyntaxTree tree, FunctionSyntax syntax, FunctionSymbol symbol, string? example)
    {
        SyntaxNode block = syntax.Body;
        string original = tree.TextOf(block);
        foreach (string value in Constants(symbol.ReturnType))
        {
            yield return Return(value);
        }

        foreach (ParameterSymbol parameter in symbol.Parameters.Where(p => p.Type == symbol.ReturnType))
        {
            yield return Return(parameter.Name);
        }

        SyntaxNode[] statements = [.. block.DescendantNodesAndSelf().Where(static n => n.Kind == SyntaxKind.ReturnStatement)];
        TypeKind resultKind = symbol.ReturnType.Plain.Kind;
        if (resultKind is TypeKind.IntType or TypeKind.FloatType && statements.Length > 0)
        {
            string one = resultKind == TypeKind.FloatType ? "1.0" : "1";
            foreach (string op in new[] { "+", "-" })
            {
                string changed = original;
                foreach (SyntaxNode statement in statements.Reverse())
                {
                    if (statement.ChildNodes().FirstOrDefault() is { } expression)
                    {
                        changed = Replace(changed, block.Span.Start, expression.Span, $"({tree.TextOf(expression)}) {op} {one}");
                    }
                }

                yield return changed;
            }
        }

        foreach (SyntaxToken token in block.DescendantNodesAndSelf().Where(static n => n.Kind == SyntaxKind.BinaryExpression)
            .SelectMany(static n => n.ChildTokens()))
        {
            string? opposite = token.Kind switch
            {
                TokenKind.EqualEqual => "!=",
                TokenKind.BangEqual => "==",
                TokenKind.Less => ">=",
                TokenKind.LessEqual => ">",
                TokenKind.Greater => "<=",
                TokenKind.GreaterEqual => "<",
                _ => null,
            };
            if (opposite is not null)
            {
                yield return Replace(original, block.Span.Start, token.Span, opposite);
            }
        }

        foreach (SyntaxNode statement in block.DescendantNodesAndSelf().Where(static n => n.Kind == SyntaxKind.Block).SelectMany(static n => n.ChildNodes()))
        {
            yield return Replace(original, block.Span.Start, statement.Span, string.Empty);
        }

        if (example is not null)
        {
            yield return Return(example);
        }
    }

    private static IEnumerable<string> Constants(AgniType type) => type.Plain.Kind switch
    {
        TypeKind.IntType or TypeKind.Byte => ["0", "1", "-1"],
        TypeKind.FloatType => ["0.0", "1.0", "-1.0"],
        TypeKind.Text => ["\"\""],
        TypeKind.Bool => ["false"],
        TypeKind.List => ["[]"],
        TypeKind.Option => ["None"],
        TypeKind.Choice when DefaultValue(type, 0) is { } value => [value],
        _ => [],
    };

    private static string? DefaultValue(AgniType type, int depth)
    {
        if (depth >= 8)
        {
            return null;
        }

        if (type.Plain.Kind is TypeKind.Choice or TypeKind.Record && type.Data is { Cases.Count: > 0 } data)
        {
            CaseSymbol first = data.Cases[0];
            if (first.Fields.Count == 0)
            {
                return type.Kind == TypeKind.Record ? first.Name + "()" : first.Name;
            }

            var arguments = new List<string>();
            foreach (FieldSymbol field in first.Fields)
            {
                if (DefaultValue(field.Type, depth + 1) is not { } fieldValue)
                {
                    return null;
                }

                arguments.Add(field.Name + ": " + fieldValue);
            }

            return first.Name + "(" + string.Join(", ", arguments) + ")";
        }

        return Constants(type).FirstOrDefault();
    }

    private static string Return(string expression) => "{\nreturn " + expression + "\n}";

    private static string Replace(string text, int origin, TextSpan span, string replacement) =>
        text[..(span.Start - origin)] + replacement + text[(span.End - origin)..];

    private static string? Show(object? value, CoreType type, CoreProgram program) =>
        ExampleCases.Source(value, type, program);

    private static SpecFinding Finding(string name, WrongVersion version)
    {
        const string kind = FindingKind;
        string fingerprint = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name + "\n" + kind + "\n" + version.Body)))[..4];
        string label = version.Verdict == WrongVersionVerdict.Tested ? " (not proved)" : string.Empty;
        string input = version.Inputs.Count == 0
            ? "no inputs"
            : string.Join(", ", version.Inputs.Select(static pair => pair.Name + " = " + pair.Value));
        return new SpecFinding($"{name}-{kind}-{fingerprint}", name, kind,
            $"{name}: {version.Body}{label} gives {version.ReplacementResult} with {input}, where the real code gives {version.ActualResult}.",
            null, [.. version.Inputs, (SpecProbes.ResultInputName, version.ReplacementResult)]);
    }
}
