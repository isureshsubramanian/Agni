using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private readonly Dictionary<Symbol, LetChanges> _letChanges = new(ReferenceEqualityComparer.Instance);

    private void ReportLetsChangedInSeveralPlaces()
    {
        foreach ((Symbol value, LetChanges changes) in _letChanges)
        {
            int index = _diagnostics.IndexOf(changes.First);
            if (changes.Others.Count == 0 || index < 0)
            {
                continue;
            }

            int more = changes.Others.Count;
            string[] lines = [.. changes.Others.Select(s => _file.GetPosition(s.Start).Line.ToString(System.Globalization.CultureInfo.InvariantCulture)).Distinct(StringComparer.Ordinal)];
            string message = $"'{value.Name}' is declared with 'let', so it cannot be changed, but it is changed here and in {more} more {(more == 1 ? "place" : "places")} ({(lines.Length == 1 ? "line" : "lines")} {string.Join(", ", lines)}). Declare it with 'var' if it must change.";
            _diagnostics[index] = new Diagnostic(
                changes.First.Code,
                changes.First.Severity,
                message,
                changes.First.Location,
                [.. changes.First.Related, .. changes.Others.Select(s => Related(s, "also changed here"))],
                changes.First.Fixes);
        }
    }

    private readonly List<WrongCount> _wrongCounts = [];

    private void NoteWrongArgumentCount(FunctionSymbol function, SyntaxNode call, int given)
    {
        if (!function.IsBuiltIn && !function.IsPublic && function.Foreign is null
            && function.Declaration is { Kind: SyntaxKind.FunctionDeclaration }
            && !string.Equals(function.Name, MainName, StringComparison.Ordinal))
        {
            _wrongCounts.Add(new WrongCount(function, call, given, _diagnostics[^1]));
        }
    }

    private void ReportChangedParameterLists()
    {
        var dropped = new HashSet<Diagnostic>(ReferenceEqualityComparer.Instance);
        foreach (IGrouping<FunctionSymbol, WrongCount> group in _wrongCounts.GroupBy<WrongCount, FunctionSymbol>(w => w.Function, ReferenceEqualityComparer.Instance))
        {
            WrongCount[] calls = [.. group];
            FunctionSymbol function = group.Key;
            int given = calls[0].Given;
            int index = _diagnostics.IndexOf(calls[0].Error);
            if (calls.Length < 2 || calls.Any(c => c.Given != given) || index < 0
                || calls.Any(c => !_diagnostics.Contains(c.Error)) || !EveryUseIsOneOf(function, calls))
            {
                continue;
            }

            SyntaxNode declaration = function.Declaration!;
            TextSpan at = declaration.ChildNode(SyntaxKind.ParameterList)?.Span ?? function.NameSpan;
            int count = function.Parameters.Count;
            string takes = count switch
            {
                0 => "no arguments",
                1 => "1 argument",
                _ => $"{count} arguments",
            };
            string gives = given == 1 ? "1 argument" : $"{given} arguments";
            string list = count == 0 ? string.Empty : $" ({string.Join(", ", function.Parameters.Select(p => $"{p.Name}: {p.Type}"))})";
            string message = $"'{function.Name}' takes {takes}{list}, but all {calls.Length} calls give {gives}. Change the parameter list, or change every call, so that they agree.";
            UnknownValue[] leftover = given > count
                ? [.. _unknownValues.Where(u => ReferenceEquals(u.Declaration, declaration) && _diagnostics.Contains(u.Error))]
                : [];
            string[] lost = [.. leftover.Select(static u => u.Name).Distinct(StringComparer.Ordinal)];
            if (lost.Length > given - count)
            {
                leftover = [];
                lost = [];
            }

            if (lost.Length > 0)
            {
                string names = string.Join(", ", lost.Select(static n => $"'{n}'"));
                message = $"'{function.Name}' takes {takes}{list}, but all {calls.Length} calls give {gives}, and its body still uses {names}, which {(lost.Length == 1 ? "is not a parameter" : "are not parameters")}. "
                    + $"If {names} {(lost.Length == 1 ? "was a parameter" : "were parameters")}, add {(lost.Length == 1 ? "it" : "them")} back to the parameter list; otherwise change every call and the body, so that they agree.";
            }

            _diagnostics[index] = new Diagnostic(
                DiagnosticCodes.WrongArgumentCount.Code,
                Severity.Error,
                message,
                Location(at),
                [.. calls.Select(c => Related(c.Error.Location.Span, $"called here with {gives}")), .. leftover.Select(u => Related(u.Error.Location.Span, $"'{u.Name}' is used here"))]);
            dropped.UnionWith(calls.Skip(1).Select(c => c.Error));
            dropped.UnionWith(leftover.Select(static u => u.Error));
        }

        if (dropped.Count > 0)
        {
            _diagnostics.RemoveAll(dropped.Contains);
        }
    }

    private bool EveryUseIsOneOf(FunctionSymbol function, WrongCount[] calls)
    {
        var callees = new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance);
        foreach (WrongCount call in calls)
        {
            if (call.Call.ChildNodes().FirstOrDefault() is not { Kind: SyntaxKind.NameExpression } callee)
            {
                return false;
            }

            callees.Add(callee);
        }

        foreach (SyntaxNode name in _tree.Root.DescendantNodesAndSelf().Where(n => n.Kind == SyntaxKind.NameExpression))
        {
            if (name.ChildTokens().FirstOrDefault() is { } token
                && string.Equals(TextOf(token), function.Name, StringComparison.Ordinal)
                && !callees.Contains(name))
            {
                return false;
            }
        }

        return true;
    }

    private (int First, int Second)? SwappedArguments(FunctionSymbol function, SyntaxNode[] arguments, AgniType[] types)
    {
        if (arguments.Length != function.Parameters.Count || arguments.Length < 2)
        {
            return null;
        }

        var wrong = new List<int>();
        for (int i = 0; i < arguments.Length; i++)
        {
            if (types[i] != function.Parameters[i].Type && !InterfaceWidens(function.Parameters[i].Type, types[i]))
            {
                wrong.Add(i);
            }
        }

        if (wrong.Count != 2)
        {
            return null;
        }

        int a = wrong[0];
        int b = wrong[1];
        ParameterSymbol first = function.Parameters[a];
        ParameterSymbol second = function.Parameters[b];
        var argumentA = new ArgumentSyntax(arguments[a]);
        var argumentB = new ArgumentSyntax(arguments[b]);
        if (types[a].IsError || types[b].IsError || first.Type.IsError || second.Type.IsError
            || first.Type.Kind == TypeKind.Range || second.Type.Kind == TypeKind.Range
            || types[a] != second.Type || types[b] != first.Type || first.Type == second.Type
            || !LabelFits(argumentA.Label, first) || !LabelFits(argumentB.Label, second)
            || PassingMode(argumentA.Marker) != second.Marker || PassingMode(argumentB.Marker) != first.Marker
            || TreeReader.FirstExpression(arguments[a]) is not { } valueA || TreeReader.FirstExpression(arguments[b]) is not { } valueB)
        {
            return null;
        }

        string nameA = first.Name.Length > 0 ? $"'{first.Name}'" : $"argument {a + 1}";
        string nameB = second.Name.Length > 0 ? $"'{second.Name}'" : $"argument {b + 1}";
        bool safeToReorder = arguments[a..(b + 1)].All(argument =>
            TreeReader.FirstExpression(argument) is { } value
            && TreeReader.Unwrap(value).Kind is SyntaxKind.LiteralExpression or SyntaxKind.NameExpression);
        TextSpan moveA = TextSpan.FromBounds(argumentA.Marker?.Span.Start ?? valueA.Span.Start, valueA.Span.End);
        TextSpan moveB = TextSpan.FromBounds(argumentB.Marker?.Span.Start ?? valueB.Span.Start, valueB.Span.End);
        Report(
            DiagnosticCodes.TypeMismatch,
            TextSpan.FromBounds(arguments[a].Span.Start, arguments[b].Span.End),
            $"The values for {nameA} ({first.Type}) and {nameB} ({second.Type}) of '{function.Name}' seem to be swapped: this call gives {types[a]} for {nameA} and {types[b]} for {nameB}. Swap them.",
            function.IsBuiltIn || function.Declaration is null ? null : [Related(function, "the function is declared here")],
            [new SuggestedFix(
                "Swap the two values",
                [new TextEdit(Location(moveA), _file.Text[moveB.Start..moveB.End]), new TextEdit(Location(moveB), _file.Text[moveA.Start..moveA.End])],
                isMachineSafe: safeToReorder)]);
        return (a, b);
    }

    private readonly List<UnknownValue> _unknownValues = [];

    private sealed record UnknownValue(SyntaxNode Declaration, string Name, Diagnostic Error);

    private sealed record WrongCount(FunctionSymbol Function, SyntaxNode Call, int Given, Diagnostic Error);

    private sealed record LetChanges(Diagnostic First)
    {
        public List<TextSpan> Others { get; } = [];
    }
}
