using System.Globalization;
using System.Numerics;
using Agni.CheckedText;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private const ulong ManyRows = 100_000;

    private readonly Dictionary<SyntaxNode, HandleCall> _handleCalls = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SyntaxNode, AgniType> _wantedRows = new(ReferenceEqualityComparer.Instance);

    private RelatedLocation[]? AsyncDeclaredAt(FunctionSymbol function) =>
        function.IsBuiltIn ? null : [Related(function, "the 'async' function is declared here")];

    private string WrittenCallName(SyntaxNode call, FunctionSymbol function) =>
        HandleLibrary.Owner(function) is not null && call.ChildNodes().FirstOrDefault() is { } callee && !TextOf(callee).Contains('\n', StringComparison.Ordinal)
            ? TextOf(callee)
            : function.Name;

    private void NoteWantedRows(SyntaxNode expression, AgniType? expected)
    {
        if (expected is null)
        {
            return;
        }

        NoteWantedJson(expression, expected);
        SyntaxNode node = expression;
        while (node.Kind == SyntaxKind.TryExpression && TreeReader.FirstExpression(node) is { } tried)
        {
            node = TreeReader.Unwrap(tried);
        }

        node = WithoutAwait(node);
        if (node.Kind == SyntaxKind.CallExpression && node.ChildNodes().FirstOrDefault() is { Kind: SyntaxKind.FieldAccessExpression } callee
            && callee.ChildTokens().LastOrDefault(static t => t.Kind == TokenKind.Name) is { IsMissing: false } name
            && (HandleLibraries.Any(library => library.HasRowFunction(TextOf(name))) || HandleLibrary.AnyHasRowFunction(TextOf(name))))
        {
            _wantedRows.TryAdd(node, expected);
        }
    }

    private AgniType CheckHandleCall(SyntaxNode call, SyntaxNode callee, SyntaxNode receiver, SyntaxToken nameToken, SyntaxNode[] arguments, AgniType handle, AgniType? expected)
    {
        string name = TextOf(nameToken);
        if (HandleLibrary.Of(handle) is not { } library)
        {
            CheckArgumentsQuietly(arguments);
            Report(DiagnosticCodes.UnknownName, nameToken.Span, "The library for this handle is unavailable. Install Agni again.");
            return AgniType.Error;
        }

        if (library.Functions.FirstOrDefault(f => f.Name == name) is not { } function)
        {
            CheckArgumentsQuietly(arguments);
            string advice = NameDistance.Closest(name, library.Functions.Select(static f => f.Name)) is [string close]
                ? $"Did you mean '.{close}(...)'?"
                : $"It has {library.FunctionList}.";
            Report(DiagnosticCodes.UnknownName, nameToken.Span, $"{Capitalised(WithArticle(handle))} has no function '{name}'. {advice}");
            return AgniType.Error;
        }

        _symbols[callee] = function;
        _symbols[call] = function;
        if (InParallelTask)
        {
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        CheckAwaitedCall(call, function);
        return CheckHandleAnswer(new HandleQuestion(call, receiver, nameToken, function, library, library.DeclarationOf(function)), arguments, _wantedRows.GetValueOrDefault(call) ?? expected);
    }

    private AgniType CheckHandleAnswer(HandleQuestion asked, SyntaxNode[] arguments, AgniType? expected)
    {
        HandleFunction declared = asked.Declared;
        bool hasSection = !declared.Waits || HasSection(asked.Library, asked.Name.Span);
        if (declared.Changes && asked.Library.Declaration.Section is { AllowsChanges: { } allows } section && SettingsOf(asked.Library) is { } settings && !MayChange(settings))
        {
            Report(
                DiagnosticCodes.DatabaseChangesOff,
                asked.Name.Span,
                $"This program may only read, so it cannot use '{declared.Name}'. If it is meant to change data, write {allows} under [{section.Name}] in agni.toml.");
        }

        SyntaxNode? text = declared.TakesText ? CheckTextGiven(asked, arguments) : null;
        var values = new List<SyntaxNode>();
        var types = new List<AgniType>();
        if (declared.TakesText || declared.Many)
        {
            foreach (SyntaxNode argument in arguments.Skip(declared.TakesText ? 1 : 0).Where(a => !IsLabelledMost(a)))
            {
                if (TreeReader.FirstExpression(argument) is { } value)
                {
                    CheckPlainArgument(argument, value, asked);
                    values.Add(value);
                    types.Add(CheckValue(value));
                }
            }
        }
        else
        {
            SyntaxNode[] given = declared.HasMost ? [.. arguments.Where(a => !IsLabelledMost(a))] : arguments;
            CheckArguments(asked.Call, asked.Function, given, asked.Call.ChildNode(SyntaxKind.ArgumentList));
            values.AddRange(given.Select(TreeReader.FirstExpression).OfType<SyntaxNode>());
            CheckHandleArguments(declared, given);
        }

        SyntaxNode? most = declared.HasMost ? CheckMost(asked, arguments) : null;
        if (!declared.HasMost && (declared.TakesText || declared.Many))
        {
            ReportMostNotWanted(asked, arguments);
        }

        AgniType? row = null;
        IReadOnlyList<HandleField> fields = [];
        AgniType answer = asked.Function.ReturnType;
        if (declared.Many)
        {
            (row, fields) = CheckManyRows(asked, values, types);
        }
        else if (declared.GivesRows)
        {
            row = WantedRow(asked, expected);
            if (row is not null && RowFields(asked.Call, row, "A row goes into") is { } found)
            {
                answer = BuiltInTypes.ResultOf(declared.Answer == HandleAnswer.Row ? BuiltInTypes.OptionOf(row) : CollectionTypes.ListOf(row), asked.Library.Error);
                fields = found;
            }
        }

        var made = new HandleCall(asked.Library, declared, asked.Receiver, values) { Most = most, Row = row, Fields = fields };
        if (!declared.TakesText)
        {
            _handleCalls[asked.Call] = made;
            return answer;
        }

        string[]? sent = declared.Many ? fields.Count == 0 ? null : [.. fields.Select(static f => f.Type)] : CheckSentValues(asked.Library, values, types);
        if (text is not null)
        {
            CheckGivenText(asked, made, text, types, sent, hasSection);
        }

        return answer;
    }

    private void CheckHandleArguments(HandleFunction declared, SyntaxNode[] arguments)
    {
        if (arguments.Length != declared.Values.Count)
        {
            return;
        }

        for (int i = 0; i < arguments.Length; i++)
        {
            SyntaxNode argument = arguments[i];
            if (TreeReader.FirstExpression(argument) is not { } value)
            {
                continue;
            }

            HandleValue parameter = declared.Values[i];
            if (parameter.RequiresLabel && LabelOf(argument) is null)
            {
                string label = parameter.Name + ":";
                Report(DiagnosticCodes.ArgumentNameMismatch, argument.Span,
                    $"Write '{label}' before this argument to '{declared.Name}'.",
                    fixes: [new SuggestedFix($"Add '{label}'", [new TextEdit(Location(new TextSpan(argument.Span.Start, 0)), label + " ")], isMachineSafe: true)]);
            }

            if (parameter.Range is not { } range || WrittenNumber(value) is not { } written)
            {
                continue;
            }

            BigInteger number = written.Negative ? -(BigInteger)written.Value : written.Value;
            if (number < range.Least)
            {
                Report(DiagnosticCodes.DatabaseLimitWrong, value.Span, range.TooSmall);
            }
            else if (number > range.Most)
            {
                Report(DiagnosticCodes.DatabaseLimitWrong, value.Span, range.TooLarge);
            }
        }
    }

    private void ReportMostNotWanted(HandleQuestion asked, SyntaxNode[] arguments)
    {
        SyntaxNode[] written = [.. arguments.Where(IsLabelledMost)];
        CheckArgumentsQuietly(written);
        if (written.Length == 0)
        {
            return;
        }

        string name = asked.Declared.Name;
        string? several = asked.Library.Declaration.Functions
            .FirstOrDefault(f => f.Answer == HandleAnswer.Rows && f.Changes == asked.Declared.Changes && f.TakesText == asked.Declared.TakesText)?.Name;
        Report(
            DiagnosticCodes.DatabaseMostWrong,
            written[0].Span,
            asked.Declared.Answer == HandleAnswer.Row
                ? $"'{name}' reads one row, so it has no 'most:'. Remove it{(several is null ? "." : $", or use '{several}' for several rows.")}"
                : $"'{name}' has no 'most:'. Remove it.");
    }

    private SyntaxNode? CheckMost(HandleQuestion asked, SyntaxNode[] arguments)
    {
        SyntaxNode[] written = [.. arguments.Where(IsLabelledMost)];
        bool reads = !asked.Declared.Changes;
        if (written.Length == 0)
        {
            Report(
                DiagnosticCodes.DatabaseMostWrong,
                asked.Name.Span,
                $"Say how many rows this may {(reads ? "read" : "change")}: write 'most:' last, as in '{asked.Declared.Name}(..., most: 100)'. With more rows the result is an Err.");
            return null;
        }

        if (written.Length > 1 || !ReferenceEquals(written[0], arguments[^1]))
        {
            Report(DiagnosticCodes.DatabaseMostWrong, written[0].Span, "'most:' is written once, as the last thing in the brackets.");
        }

        CheckMarkerAbsent(written[0], asked.Library);
        if (TreeReader.FirstExpression(written[0]) is not { } most)
        {
            return null;
        }

        ExpectType(AgniType.IntType, CheckValue(most, AgniType.IntType), most, "'most:' is a number of rows, an Int");
        (bool Negative, ulong Value)? number = WrittenNumber(most);
        if (number is { Negative: true } or { Value: 0 })
        {
            Report(DiagnosticCodes.DatabaseMostWrong, most.Span, $"'most:' is at least 1 row. Write the largest number of rows this may {(reads ? "read" : "change")}, as in 'most: 100'.");
        }
        else if (number is { Value: > ManyRows })
        {
            Warn(
                DiagnosticCodes.DatabaseMostVeryLarge,
                most.Span,
                reads
                    ? "This may read more than 100,000 rows, and all of them are held in memory at once. Read them in smaller parts."
                    : "This may change more than 100,000 rows at once, and others may have to wait. Change them in smaller parts.");
        }

        return most;
    }

    private bool IsLabelledMost(SyntaxNode argument) => LabelOf(argument) is { } label && string.Equals(TextOf(label), "most", StringComparison.Ordinal);

    private static SyntaxToken? LabelOf(SyntaxNode argument) =>
        argument.ChildToken(TokenKind.Colon) is not null
        && argument.ChildTokens().FirstOrDefault(static t => t.Kind is TokenKind.Name or TokenKind.TypeName) is { IsMissing: false } label
            ? label
            : null;

    private void CheckPlainArgument(SyntaxNode argument, SyntaxNode value, HandleQuestion asked)
    {
        if (LabelOf(argument) is { } label)
        {
            Report(
                DiagnosticCodes.DatabaseValueWrong,
                label.Span,
                asked.Declared.TakesText
                    ? "Only 'most:' has a name here. The command comes first, then the values for $1, $2 in that order, without names."
                    : "Only 'most:' has a name here. The list of records is written without a name.",
                fixes: [new SuggestedFix("Remove the name", [new TextEdit(Location(TextSpan.FromBounds(label.Span.Start, value.Span.Start)), string.Empty)], isMachineSafe: false)]);
        }

        CheckMarkerAbsent(argument, asked.Library);
    }

    private void CheckMarkerAbsent(SyntaxNode argument, HandleLibrary library)
    {
        if (new ArgumentSyntax(argument).Marker is { IsMissing: false } marker)
        {
            Report(
                DiagnosticCodes.MarkerDoesNotMatch,
                marker.Span,
                $"{Capitalised(An(library.Declaration.Subject))} function does not change what it is given, so the call has no '{TextOf(marker)}'.",
                fixes: [new SuggestedFix($"Remove '{TextOf(marker)}'", [new TextEdit(Location(RemovalOf(marker)), string.Empty)], isMachineSafe: true)]);
        }
    }

    private AgniType? WantedRow(HandleQuestion asked, AgniType? expected)
    {
        if (expected is { IsError: true })
        {
            return null;
        }

        bool one = asked.Declared.Answer == HandleAnswer.Row;
        AgniType? inside = expected is { Kind: TypeKind.Result } ? expected.Element : expected;
        AgniType? row = one
            ? inside is { Kind: TypeKind.Option } ? inside.Element : inside
            : inside is { Kind: TypeKind.List } ? inside.Element : null;
        if (row is { Kind: not (TypeKind.Nothing or TypeKind.TypeParameter) })
        {
            return row;
        }

        string receiver = asked.Receiver.Kind == SyntaxKind.NameExpression ? TextOf(asked.Receiver) : asked.Library.Declaration.ExampleName;
        string example = $"'let {(one ? "item: Item?" : "items: List<Item>")} = await {receiver}.{asked.Declared.Name}(...)?'";
        Report(
            DiagnosticCodes.DatabaseRowTypeUnknown,
            asked.Call.Span,
            $"Agni cannot tell which record the rows go into. Write the type where the result is kept, as in {example}.");
        return null;
    }

    private HandleField[]? RowFields(SyntaxNode at, AgniType row, string use)
    {
        if (row.IsError)
        {
            return null;
        }

        if (row.Kind != TypeKind.Record || row.IsBuiltInData || row.Data is not { IsKeeper: false } data || data.Cases.Count != 1)
        {
            Report(DiagnosticCodes.DatabaseRowTypeWrong, at.Span, $"{use} a record of the program, and {ShownType(row)} is not one. Declare a record with one field for each value of the row.");
            return null;
        }

        var fields = new List<HandleField>();
        foreach (FieldSymbol field in data.Cases[0].Fields)
        {
            if (field.Type.IsError)
            {
                return null;
            }

            if (RowTypeName(field.Type) is not { } name)
            {
                Report(
                    DiagnosticCodes.DatabaseRowTypeWrong,
                    at.Span,
                    $"The field '{field.Name}' of '{row}' is {WithShownArticle(field.Type)}, which a row cannot hold. Use Int, Float, Bool or Text, a type with a rule over one of them, or such a type with '?'.");
                return null;
            }

            fields.Add(new HandleField(field.Name, name));
        }

        if (fields.Count == 0)
        {
            Report(DiagnosticCodes.DatabaseRowTypeWrong, at.Span, $"{use} a record, but '{row}' has no fields. Give it one field for each value of the row.");
            return null;
        }

        return [.. fields];
    }

    private (AgniType? Row, IReadOnlyList<HandleField> Fields) CheckManyRows(HandleQuestion asked, List<SyntaxNode> values, List<AgniType> types)
    {
        string name = asked.Declared.Name;
        if (values.Count != 1)
        {
            string takes = (asked.Declared.TakesText, asked.Declared.HasMost) switch
            {
                (true, true) => "the command, one list of records and 'most:'",
                (true, false) => "the command and one list of records",
                (false, true) => "one list of records and 'most:'",
                _ => "one list of records",
            };
            Report(
                DiagnosticCodes.DatabaseValueCount,
                asked.Call.ChildNode(SyntaxKind.ArgumentList)?.Span ?? asked.Call.Span,
                $"'{name}' takes {takes}, but this call gives {values.Count.ToString(CultureInfo.InvariantCulture)} values.");
            return (null, []);
        }

        AgniType list = types[0];
        if (list.IsError)
        {
            return (null, []);
        }

        if (list.Kind != TypeKind.List)
        {
            Report(DiagnosticCodes.DatabaseValueWrong, values[0].Span, $"'{name}' takes a list of records, but this is {WithShownArticle(list)}.");
            return (null, []);
        }

        return RowFields(values[0], list.Element!, "Each item of the list is") is { } fields ? (list.Element, fields) : (null, []);
    }

    private static string? RowTypeName(AgniType type)
    {
        if (type.Kind == TypeKind.Option)
        {
            return type.Element!.Kind != TypeKind.Option && RowTypeName(type.Element) is { } inner ? inner + "?" : null;
        }

        AgniType plain = type;
        while (plain.Kind == TypeKind.Range && plain.Base is not null)
        {
            plain = plain.Base;
        }

        return plain.Kind is TypeKind.IntType or TypeKind.FloatType or TypeKind.Bool or TypeKind.Text ? plain.Name : null;
    }

    private static (bool Negative, ulong Value)? WrittenNumber(SyntaxNode value)
    {
        SyntaxNode inner = TreeReader.Unwrap(value);
        bool negative = false;
        while (inner.Kind == SyntaxKind.UnaryExpression && inner.ChildTokens().FirstOrDefault()?.Kind == TokenKind.Minus && TreeReader.FirstExpression(inner) is { } operand)
        {
            negative = !negative;
            inner = TreeReader.Unwrap(operand);
        }

        return inner.Kind == SyntaxKind.LiteralExpression && inner.ChildToken(TokenKind.IntegerLiteral) is { IsMissing: false } number
            ? (negative, number.Token.IntegerValue)
            : null;
    }

    private void Warn(DiagnosticCodeInfo code, TextSpan span, string message) =>
        _diagnostics.Add(new Diagnostic(code.Code, Severity.Warning, message, Location(span), null, null));

    private sealed record HandleQuestion(SyntaxNode Call, SyntaxNode Receiver, SyntaxToken Name, FunctionSymbol Function, HandleLibrary Library, HandleFunction Declared);
}
