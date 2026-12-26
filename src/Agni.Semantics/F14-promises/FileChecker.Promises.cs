using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private PromiseContext? _promise;
    private bool _insideOld;

    private void CheckPromises(BodyContext context)
    {
        SyntaxNode[] promises = [.. context.Declaration.ChildNodes().Where(n => n.Kind == SyntaxKind.Promise && !_rejectedInterfaceRequires.Contains(n))];
        if (!context.IsSequence)
        {
            ReportRequiresAfterEnsures(promises);
        }
        foreach (SyntaxNode node in promises)
        {
            var promise = new PromiseSyntax(node);
            if (promise.Condition is not { } condition)
            {
                continue;
            }

            if (!promise.IsRequires && context.IsSequence)
            {
                ReportSequence(
                    DiagnosticCodes.SequenceEnsures, promise.Keyword.Span,
                    "A sequence function cannot have an 'ensures' line. Remove it or check the items where you use them.",
                    "Remove the 'ensures' line", node.Span, string.Empty);
                continue;
            }

            if (promise.IsRequires && context.Owner is null && context.Declaration.Kind != SyntaxKind.InterfaceMember && string.Equals(context.Name, MainName, StringComparison.Ordinal))
            {
                Report(
                    DiagnosticCodes.RequiresOnMain,
                    promise.Keyword.Span,
                    "'main' cannot have a 'requires' line: a broken 'requires' names the caller, and no Agni code calls 'main'. Check the condition with 'assert' at the start of 'main' instead.");
                continue;
            }

            _promise = new PromiseContext(!promise.IsRequires, context.Name, context.ReturnType) { Keyword = TextOf(promise.Keyword) };
            try
            {
                CheckCondition(condition, TextOf(promise.Keyword));
            }
            finally
            {
                _promise = null;
                _insideOld = false;
            }
        }

        CheckFunctionDecreases(context);
    }

    private void ReportRequiresAfterEnsures(SyntaxNode[] promises)
    {
        int firstEnsures = Array.FindIndex(promises, p => !new PromiseSyntax(p).IsRequires);
        if (firstEnsures < 0)
        {
            return;
        }

        SyntaxNode[] late = [.. promises.Skip(firstEnsures + 1).Where(p => new PromiseSyntax(p).IsRequires)];
        if (late.Length == 0)
        {
            return;
        }

        SuggestedFix? fix = null;
        TextSpan? target = WholeLine(promises[firstEnsures]);
        TextSpan?[] moved = [.. late.Select(WholeLine)];
        if (target is { } before && moved.All(m => m is not null))
        {
            string text = _file.Text;
            var edits = new List<TextEdit> { new(Location(new TextSpan(before.Start, 0)), string.Concat(moved.Select(m => text.Substring(m!.Value.Start, m.Value.Length)))) };
            edits.AddRange(moved.Select(m => new TextEdit(Location(m!.Value), string.Empty)));
            fix = new SuggestedFix("Move the 'requires' line above the 'ensures' lines", edits, isMachineSafe: true);
        }

        Report(
            DiagnosticCodes.RequiresAfterEnsures,
            new PromiseSyntax(late[0]).Keyword.Span,
            "All 'requires' lines come before all 'ensures' lines: what the caller promises first, then what the function promises back. Move this line up.",
            [Related(new PromiseSyntax(promises[firstEnsures]).Keyword.Span, "the first 'ensures' line")],
            fix is null ? null : [fix]);
    }

    private TextSpan? WholeLine(SyntaxNode node)
    {
        string text = _file.Text;
        int start = node.Span.Start;
        while (start > 0 && text[start - 1] is ' ' or '\t')
        {
            start--;
        }

        if (start > 0 && text[start - 1] != '\n')
        {
            return null;
        }

        int end = node.Span.End;
        while (end < text.Length && text[end] is ' ' or '\t' or '\r')
        {
            end++;
        }

        if (end >= text.Length || text[end] != '\n')
        {
            return null;
        }

        return TextSpan.FromBounds(start, end + 1);
    }

    private AgniType CheckResultName(SyntaxToken token)
    {
        if (_promise is { IsEnsures: true } promise && !_insideOld)
        {
            if (promise.ReturnType.Kind != TypeKind.Nothing)
            {
                return promise.ReturnType;
            }

            Report(
                DiagnosticCodes.ResultOutsideEnsures,
                token.Span,
                $"'{promise.Function}' gives nothing back, so there is no 'result' to make a promise about.");
            return AgniType.Error;
        }

        string message = _rule is not null
            ? "A type's rule is about 'value', the value being checked; there is no 'result' in it."
            : _promise is null
            ? "'result' is the value a function gives back, and exists only in an 'ensures' line. In the body, keep the value in a 'let' with its own name."
            : _promise.OnLoop
            ? $"'result' is the value the function gives back, and exists only in an 'ensures' line, not in '{_promise.Keyword}'."
            : _insideOld
                ? "'old(...)' is the value at the call, before any result exists, so it cannot hold 'result'."
                : "A 'requires' line is checked before the function runs, so there is no 'result' yet. Promises about the result go in an 'ensures' line.";
        Report(DiagnosticCodes.ResultOutsideEnsures, token.Span, message);
        return AgniType.Error;
    }

    private AgniType CheckOld(SyntaxNode expression, AgniType? expected)
    {
        SyntaxNode? inner = TreeReader.FirstExpression(expression);
        if (inner is null)
        {
            return AgniType.Error;
        }

        SyntaxToken keyword = expression.ChildTokens().First();
        if (_promise is not { IsEnsures: true } || _insideOld)
        {
            string message = _rule is not null
                ? "A type's rule is about 'value' alone, so it has no 'old(...)'."
                : _promise is null
                ? "'old(...)' exists only in an 'ensures' line. In the body, keep the starting value in a 'let' before changing it."
                : _promise.OnLoop
                ? $"'old(...)' exists only in an 'ensures' line, not in '{_promise.Keyword}'. Keep the starting value in a 'let' before the loop and name it."
                : _insideOld
                    ? "'old(...)' cannot hold another 'old(...)'; the inner value is already the value at the call."
                    : "A 'requires' line is checked when the function is called, so every value there is already its value at the call. Write it without 'old'.";
            Report(DiagnosticCodes.OldOutsideEnsures, keyword.Span, message);
            bool outer = _insideOld;
            _insideOld = true;
            CheckValue(inner, expected ?? AgniType.Error);
            _insideOld = outer;
            return AgniType.Error;
        }

        _insideOld = true;
        try
        {
            return RequireValue(inner, CheckValueOrNothing(inner, expected));
        }
        finally
        {
            _insideOld = false;
        }
    }

    private bool ReportReturnInPromise(SyntaxNode statement)
    {
        if (_promise is null)
        {
            return false;
        }

        Report(
            DiagnosticCodes.PromiseLeaves,
            statement.FirstToken.Span,
            $"'return' cannot be used inside a promise; {("aeiou".Contains(_promise.Keyword[0], StringComparison.Ordinal) ? "an '" : "a '") + _promise.Keyword + "'"} line is a condition, true or false, and does not give the function's answer.");
        return true;
    }

    private AgniType? CheckTryInPromise(SyntaxNode expression)
    {
        if (_promise is null)
        {
            return null;
        }

        SyntaxToken? mark = expression.ChildTokens().LastOrDefault(t => t.Kind == TokenKind.Question);
        Report(
            DiagnosticCodes.PromiseLeaves,
            mark?.Span ?? expression.Span,
            "'?' cannot be used inside a promise, because it would make the function give back the failure or the absent value. Use 'match' to look inside the value.");
        if (TreeReader.FirstExpression(expression) is { } operand)
        {
            CheckValue(operand);
        }

        return AgniType.Error;
    }

    private void CheckPromiseEffects()
    {
        Dictionary<FunctionSymbol, string> effects = FindEffects();
        _effects = effects;
        foreach (SyntaxNode promise in _tree.Root.DescendantNodesAndSelf().Where(n => n.Kind is SyntaxKind.Promise or SyntaxKind.LoopPromise or SyntaxKind.KeeperInvariant || _symbols.GetValueOrDefault(n) is RangeTypeSymbol))
        {
            if (_rejectedInterfaceRequires.Contains(promise))
            {
                continue;
            }

            string noun = promise.Kind switch
            {
                SyntaxKind.Promise or SyntaxKind.LoopPromise => "promise",
                SyntaxKind.KeeperInvariant => "keeper's invariant",
                _ => "type's rule",
            };
            var onTheirOwnLine = new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance);
            foreach (SyntaxNode node in promise.DescendantNodesAndSelf())
            {
                if (node.Kind is SyntaxKind.ExpressionStatement && TreeReader.FirstExpression(node) is { } statementValue)
                {
                    onTheirOwnLine.Add(TreeReader.Unwrap(statementValue));
                }

                if (node.Kind is SyntaxKind.AssignmentStatement or SyntaxKind.MutCallStatement)
                {
                    ReportOutsideChange(node);
                }

                if (node.Kind == SyntaxKind.Argument && node.ChildTokens().FirstOrDefault(t => t.Kind is TokenKind.MutKeyword or TokenKind.OwnedKeyword && !t.IsMissing) is { } marker)
                {
                    string word = TextOf(marker);
                    Report(
                        DiagnosticCodes.PromiseHasSideEffect,
                        marker.Span,
                        $"'{word}' {(marker.Kind == TokenKind.MutKeyword ? "changes a value" : "takes a value over")}, which a {noun} cannot do: checking a {noun} must not change what the program does.");
                    continue;
                }

                if (node.Kind != SyntaxKind.CallExpression || !_symbols.TryGetValue(node, out Symbol? symbol) || symbol is not FunctionSymbol function)
                {
                    continue;
                }

                if (_types.TryGetValue(node, out AgniType? type) && type.Kind == TypeKind.Nothing && !onTheirOwnLine.Contains(node))
                {
                    continue;
                }

                string? message = function.InterfaceOwner is { } iface
                    ? $"A {noun} cannot call '{iface.Name}.{function.Name}' through an interface because Agni cannot check which implementation runs. Use a pure function instead."
                    : function.ValueOf is { } value
                    ? $"A {noun} cannot call the function value '{value.Name}': Agni cannot see what it does, so it may have side effects."
                    : function == BuiltIns.Print
                    ? $"A {noun} cannot write output with 'print': checking a {noun} must not change what the program does."
                    : WebLogNames.IsLog(function)
                    ? $"A {noun} cannot write to the log with 'log': checking a {noun} must not change what the program does."
                    : DatabaseFunctions.Contains(function)
                        ? $"A {noun} cannot use the database: checking a {noun} must not read or change what is saved outside the program."
                    : ReferenceEquals(function, WebValueFunctions.Now)
                        ? $"A {noun} cannot read the clock with 'now()': the answer is different at every call, so the {noun} could hold now and fail a moment later. Take the time in a parameter instead."
                    : SettingsFunctions.Contains(function)
                        ? $"A {noun} cannot read the machine's settings with 'read_settings()': they differ from machine to machine and may change. Take the settings in a parameter instead."
                    : WebCallFunctions.Contains(function)
                        ? $"A {noun} cannot call another site with '{function.Name}': the other site may answer differently every time. Take the answer in a parameter instead."
                    : WebTestFunctions.Contains(function)
                        ? $"A {noun} cannot use the test server: '{function.Name}' runs the web program, and checking a {noun} must not change what the program does."
                    : FileFunctions.Contains(function)
                        ? $"A {noun} cannot keep or remove files: checking a {noun} must not change what is saved outside the program."
                    : function.Foreign is not null
                        ? $"A {noun} cannot call the .NET method '{function.Name}' through 'foreign', because Agni cannot see whether it has side effects."
                        : effects.TryGetValue(function, out string? reason)
                            ? $"A {noun} can only call functions without side effects, and '{function.Name}' {reason}."
                            : null;
                if (message is null)
                {
                    continue;
                }

                SyntaxNode callee = node.ChildNodes().First();
                TextSpan at = callee.Kind == SyntaxKind.FieldAccessExpression
                    ? new FieldAccessSyntax(callee).Name.Span
                    : callee.Span;
                Report(DiagnosticCodes.PromiseHasSideEffect, at, message);
            }
        }
    }

    private void ReportOutsideChange(SyntaxNode statement)
    {
        SyntaxNode? place = TreeReader.FirstExpression(statement);
        while (place is not null && place.Kind is SyntaxKind.FieldAccessExpression or SyntaxKind.CallExpression or SyntaxKind.ParenthesizedExpression)
        {
            place = place.Kind == SyntaxKind.FieldAccessExpression
                ? new FieldAccessSyntax(place).Target
                : place.ChildNodes().FirstOrDefault(n => TreeReader.IsExpression(n.Kind));
        }

        if (place is not { Kind: SyntaxKind.NameExpression } || !_symbols.TryGetValue(place, out Symbol? symbol)
            || symbol is not (ParameterSymbol or FieldSymbol)
            || _diagnostics.Exists(d => d.Location.Span.Start >= statement.Span.Start && d.Location.Span.End <= statement.Span.End))
        {
            return;
        }

        Report(
            DiagnosticCodes.PromiseHasSideEffect,
            place.Span,
            $"A promise cannot change '{symbol.Name}', which belongs to the function: checking a promise must not change what the program does.");
    }

    private IReadOnlyDictionary<FunctionSymbol, string> _effects = new Dictionary<FunctionSymbol, string>();

    private Dictionary<FunctionSymbol, string> FindEffects()
    {
        var calls = new Dictionary<FunctionSymbol, List<FunctionSymbol>>(ReferenceEqualityComparer.Instance);
        IEnumerable<FunctionSymbol> declared = _functions.Concat(_dataTypes.Values.SelectMany(d => d.Members).Select(m => m.Function));
        foreach (FunctionSymbol function in declared)
        {
            if (function.Declaration is null || TreeReader.Block(function.Declaration) is not { } body)
            {
                continue;
            }

            var called = new List<FunctionSymbol>();
            foreach (SyntaxNode node in body.DescendantNodesAndSelf().Where(n => n.Kind == SyntaxKind.CallExpression))
            {
                if (_symbols.TryGetValue(node, out Symbol? symbol) && symbol is FunctionSymbol callee && !called.Contains(callee))
                {
                    called.Add(callee);
                }
            }

            calls[function] = called;
        }

        var effects = new Dictionary<FunctionSymbol, string>(ReferenceEqualityComparer.Instance);
        foreach (FunctionSymbol imported in _symbols.Values.OfType<FunctionSymbol>())
        {
            if (_fileScope.Modules?.FileOf(imported)?.Effects.TryGetValue(imported, out string? reason) == true)
            {
                effects.TryAdd(imported, reason);
            }
        }

        foreach ((FunctionSymbol function, string reason) in DirectVisits())
        {
            effects.TryAdd(function, reason);
        }

        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach ((FunctionSymbol function, List<FunctionSymbol> called) in calls)
            {
                if (effects.ContainsKey(function))
                {
                    continue;
                }

                foreach (FunctionSymbol callee in called)
                {
                    string? reason = callee.InterfaceOwner is { } iface
                        ? $"calls '{iface.Name}.{callee.Name}' through an interface, which may have side effects"
                        : callee.ValueOf is { } value ? $"calls the function value '{value.Name}', which may have side effects"
                        : callee == BuiltIns.Print ? "writes output with 'print'"
                        : WebLogNames.IsLog(callee) ? "writes to the log with 'log'"
                        : DatabaseFunctions.Contains(callee) ? "uses the database"
                        : ReferenceEquals(callee, WebValueFunctions.Now) ? "reads the clock with 'now()'"
                        : SettingsFunctions.Contains(callee) ? "reads the machine's settings with 'read_settings()'"
                        : WebSiteNames.IsServe(callee) ? "starts the web server with 'serve'"
                        : WebCallFunctions.Contains(callee) ? $"calls another site with '{callee.Name}'"
                        : WebTestFunctions.Contains(callee) ? $"uses the test server with '{callee.Name}'"
                        : FileFunctions.Contains(callee) ? $"changes the files folder with '{callee.Name}'"
                        : callee.Foreign is not null ? $"calls the .NET method '{callee.Name}' through 'foreign', which Agni cannot look into"
                        : effects.TryGetValue(callee, out string? inner) ? $"calls '{callee.Name}', which {inner}"
                        : null;
                    if (reason is not null)
                    {
                        effects[function] = reason;
                        changed = true;
                        break;
                    }
                }
            }
        }

        return effects;
    }

    private sealed record PromiseContext(bool IsEnsures, string Function, AgniType ReturnType)
    {
        public string Keyword { get; init; } = "requires";

        public bool OnLoop => Keyword is "invariant" or "decreases";
    }
}
