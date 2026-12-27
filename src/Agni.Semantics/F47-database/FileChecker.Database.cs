using System.Globalization;
using Agni.CheckedText;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private const ulong ManyRows = 100_000;
    private const ulong LongestLimit = 3_600;

    private readonly Dictionary<SyntaxNode, DatabaseCall> _databaseCalls = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SyntaxNode, DatabaseCommandUse> _databaseCommands = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SyntaxNode, AgniType> _wantedRows = new(ReferenceEqualityComparer.Instance);
    private bool _databaseSectionReported;
    private bool _databaseDescriptionReported;
    private bool _changeRecordReported;

    internal DatabaseSettings? Database { get; init; }

    private string RunDatabaseCheck => _functions.Any(static f => f.Name == MainName) ? $"'agni database check {Path.GetFileName(_tree.File.Path)}'" : "'agni database check' with the main file of this program";

    private static bool IsDatabaseTypeName(string name) => name is DatabaseTypes.DatabaseName or DatabaseTypes.ErrorName;

    private RelatedLocation[]? AsyncDeclaredAt(FunctionSymbol function) =>
        function.IsBuiltIn ? null : [Related(function, "the 'async' function is declared here")];

    private string WrittenCallName(SyntaxNode call, FunctionSymbol function) =>
        DatabaseFunctions.Contains(function) && call.ChildNodes().FirstOrDefault() is { } callee && !TextOf(callee).Contains('\n', StringComparison.Ordinal)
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
        AgniType wanted = expected;
        while (node.Kind == SyntaxKind.TryExpression && TreeReader.FirstExpression(node) is { } tried)
        {
            wanted = BuiltInTypes.ResultOf(wanted, BuiltInTypes.DatabaseError);
            node = TreeReader.Unwrap(tried);
        }

        node = WithoutAwait(node);
        if (node.Kind == SyntaxKind.CallExpression && node.ChildNodes().FirstOrDefault() is { Kind: SyntaxKind.FieldAccessExpression } callee
            && callee.ChildTokens().LastOrDefault(static t => t.Kind == TokenKind.Name) is { IsMissing: false } name
            && DatabaseFunctions.FindMethod(TextOf(name)) is not null)
        {
            _wantedRows.TryAdd(node, wanted);
        }
    }

    private void NoteDatabaseOpened(SyntaxNode call, FunctionSymbol function)
    {
        if (ReferenceEquals(function, DatabaseFunctions.Open))
        {
            HasDatabaseSection(call.Span);
            _databaseCalls[call] = new DatabaseCall(DatabaseCallKind.Open, null, null, [], null, null);
        }
        else if (HandleLibraries.FirstOrDefault(library => ReferenceEquals(library.Open, function)) is { } opened)
        {
            _databaseCalls[call] = new DatabaseCall(DatabaseCallKind.Open, null, null, [], null, null) { Package = opened.Package };
        }
    }

    private bool HasDatabaseSection(TextSpan at)
    {
        if (Database is not null)
        {
            return true;
        }

        if (!_databaseSectionReported)
        {
            _databaseSectionReported = true;
            Report(
                DiagnosticCodes.DatabaseSectionMissing,
                at,
                "This program uses a database, but agni.toml does not say which kind. Add a [database] section with kind = \"sqlite\", \"postgresql\" or \"sqlserver\".");
        }

        return false;
    }

    private AgniType ReportCommandOutsideCall(SyntaxNode command)
    {
        Report(
            DiagnosticCodes.SqlCommandMisplaced,
            command.Span,
            "sql\"...\" is a database command, not a text. Write it as the first thing given to a database function, as in 'db.read(sql\"select ...\", most: 100)'.");
        return AgniType.Error;
    }

    private AgniType CheckDatabaseCall(SyntaxNode call, SyntaxNode callee, SyntaxNode receiver, SyntaxToken nameToken, SyntaxNode[] arguments, AgniType? expected)
    {
        string name = TextOf(nameToken);
        if (DatabaseFunctions.FindMethod(name) is not { } method)
        {
            CheckArgumentsQuietly(arguments);
            string advice = NameDistance.Closest(name, DatabaseFunctions.Methods.Select(static m => m.Name)) is [string close]
                ? $"Did you mean '.{close}(...)'?"
                : $"It has {DatabaseFunctions.List}.";
            Report(DiagnosticCodes.UnknownName, nameToken.Span, $"A Database has no function '{name}'. {advice}");
            return AgniType.Error;
        }

        _symbols[callee] = method;
        _symbols[call] = method;
        if (InParallelTask)
        {
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        CheckAwaitedCall(call, method);
        DatabaseCallKind kind = DatabaseFunctions.KindOf(method);
        return kind is DatabaseCallKind.ForUser or DatabaseCallKind.WithLimit
            ? CheckDatabaseCopy(call, receiver, method, kind, arguments)
            : CheckDatabaseCommand(call, receiver, nameToken, method, kind, arguments, _wantedRows.GetValueOrDefault(call) ?? expected);
    }

    private AgniType CheckDatabaseCopy(SyntaxNode call, SyntaxNode receiver, FunctionSymbol method, DatabaseCallKind kind, SyntaxNode[] arguments)
    {
        CheckArguments(call, method, arguments, call.ChildNode(SyntaxKind.ArgumentList));
        SyntaxNode[] values = [.. arguments.Select(TreeReader.FirstExpression).OfType<SyntaxNode>()];
        if (kind == DatabaseCallKind.WithLimit && values is [{ } seconds] && WrittenNumber(seconds) is { } written)
        {
            if (written.Negative || written.Value == 0)
            {
                Report(DiagnosticCodes.DatabaseLimitWrong, seconds.Span, "A time limit is at least 1 second. Write 1 or more, as in 'db.with_limit(120)'.");
            }
            else if (written.Value > LongestLimit)
            {
                Report(DiagnosticCodes.DatabaseLimitWrong, seconds.Span, "A time limit is at most 3,600 seconds, which is one hour. Write 3600 or less, as in 'db.with_limit(120)'.");
            }
        }

        _databaseCalls[call] = new DatabaseCall(kind, null, receiver, values, null, null);
        return AgniType.Database;
    }

    private AgniType CheckDatabaseCommand(SyntaxNode call, SyntaxNode receiver, SyntaxToken nameToken, FunctionSymbol method, DatabaseCallKind kind, SyntaxNode[] arguments, AgniType? expected)
    {
        bool hasSection = HasDatabaseSection(nameToken.Span);
        bool changes = kind is DatabaseCallKind.Change or DatabaseCallKind.ChangeRead or DatabaseCallKind.ChangeMany;
        bool many = kind == DatabaseCallKind.ChangeMany;
        if (changes && Database is { Changes: false })
        {
            Report(
                DiagnosticCodes.DatabaseChangesOff,
                nameToken.Span,
                $"This program may only read, so it cannot use '{method.Name}'. If it is meant to change data, write changes = true under [database] in agni.toml.");
        }

        SyntaxNode? command = CheckCommandGiven(call, method, arguments);
        var values = new List<SyntaxNode>();
        var types = new List<AgniType>();
        foreach (SyntaxNode argument in arguments.Skip(1).Where(a => !IsLabelledMost(a)))
        {
            if (TreeReader.FirstExpression(argument) is { } value)
            {
                CheckPlainArgument(argument, value);
                values.Add(value);
                types.Add(CheckValue(value));
            }
        }

        SyntaxNode? most = CheckMost(nameToken, method, kind, arguments);
        AgniType? row = null;
        IReadOnlyList<DatabaseField> fields = [];
        AgniType answer = method.ReturnType;
        if (many)
        {
            (row, fields) = CheckManyRows(call, values, types);
        }
        else if (kind != DatabaseCallKind.Change)
        {
            row = WantedRow(call, method, kind, expected);
            answer = AgniType.Error;
            if (row is not null && RowFields(call, row, "A row goes into") is { } found)
            {
                answer = BuiltInTypes.ResultOf(kind == DatabaseCallKind.ReadOne ? BuiltInTypes.OptionOf(row) : CollectionTypes.ListOf(row), BuiltInTypes.DatabaseError);
                fields = found;
            }
        }

        string[]? sent = many ? fields.Count == 0 ? null : [.. fields.Select(static f => f.Type)] : CheckSentValues(values, types);
        if (command is null)
        {
            return answer;
        }

        Record(command, AgniType.Text);
        string written = command.FirstToken.Token.TextValue ?? string.Empty;
        if (written.IndexOfAny(['{', '}']) is >= 0 and var brace)
        {
            Report(
                DiagnosticCodes.SqlCommandHasBraces,
                CommandSpan(command, brace, 1),
                "A database command has no { }. Write $1, $2 where the values belong, and give the values after the command.");
            return answer;
        }

        if (!hasSection)
        {
            return answer;
        }

        SqlUse use = changes ? SqlUse.Change : SqlUse.Read;
        if (LibraryFor(WordOf(command)) is not { } library || library.Word != DatabaseWord)
        {
            ReportNoLibrary(command);
            return answer;
        }

        var question = new TextQuestion(written, method.Name, [.. types.Select(static t => IsListValue(t) ? $"List<{t.Element!.Plain.Name}>" : string.Empty)], null,
            new Dictionary<string, string> { ["kind"] = KindName(Database!.Engine) });
        TextAnswer checkedText = TextLibraries.Check(library, question);
        TextProblem? problem = checkedText.Problem;
        SqlCommandText? text = problem is not null ? null : new SqlCommandText(written, checkedText.Sent, checkedText.Values, checkedText.Notes["verb"][0])
        {
            InsertTable = checkedText.Notes["table"] is [var table, ..] ? table : null,
            InsertColumns = checkedText.Notes["columns"],
        };
        if (text is null)
        {
            Report(
                DiagnosticCodes.SqlCommandRefused,
                problem is null ? command.Span : CommandSpan(command, problem.Offset, problem.Length),
                AsSentence(problem?.Message ?? "this command is not allowed"));
            return answer;
        }

        _databaseCalls[call] = new DatabaseCall(kind, text, receiver, values, most, row) { Fields = fields };
        int given = many ? fields.Count : values.Count;
        if (given != text.Values && (!many || given > 0))
        {
            ReportValueCount(call, many ? row : null, text.Values, given);
            return answer;
        }

        if (sent is null || kind != DatabaseCallKind.Change && fields.Count == 0)
        {
            return answer;
        }

        IReadOnlyList<DatabaseField>? columns = many || kind == DatabaseCallKind.Change ? null : fields;
        _databaseCommands[call] = new DatabaseCommandUse(written, use, command.Span, sent, columns);
        CheckAgainstDescription(command, library, question with { Values = sent, Fields = columns?.Select(static f => new TextField(f.Name, f.Type)).ToArray() });
        return answer;
    }

    private SyntaxNode? CheckCommandGiven(SyntaxNode call, FunctionSymbol method, SyntaxNode[] arguments)
    {
        string example = $"'{method.Name}(sql\"...\", ...)'";
        if (arguments.Length == 0 || IsLabelledMost(arguments[0]) || TreeReader.FirstExpression(arguments[0]) is not { } first)
        {
            Report(
                DiagnosticCodes.DatabaseCommandNotSql,
                call.ChildNode(SyntaxKind.ArgumentList)?.Span ?? call.Span,
                $"The command is missing. Write it first, as in {example}.");
            return null;
        }

        CheckPlainArgument(arguments[0], first);
        SyntaxNode command = TreeReader.Unwrap(first);
        if (command.Kind == SyntaxKind.SqlExpression)
        {
            return IsBroken(command) ? null : command;
        }

        int before = _diagnostics.Count;
        AgniType type = CheckValue(first, AgniType.Text);
        if (_diagnostics.Count > before && type.IsError)
        {
            return null;
        }

        bool plainText = command.Kind == SyntaxKind.LiteralExpression && type == AgniType.Text;
        string message = command.Kind == SyntaxKind.TextExpression
            ? $"A database command is not an ordinary text, and nothing is inserted into it with {{ }}. Write {example}, with $1, $2 where the values belong, and give the values after the command."
            : plainText
                ? $"A database command is not an ordinary text. Write sql in front of the quote, as in {example}."
                : $"The command must be written here, as in {example}. A variable is refused, because a value from outside could then become part of the command.";
        SuggestedFix[]? fixes = plainText
            ? [new SuggestedFix("Write 'sql' in front of the quote", [new TextEdit(Location(new TextSpan(command.Span.Start, 0)), "sql")], isMachineSafe: false)]
            : null;
        Report(DiagnosticCodes.DatabaseCommandNotSql, first.Span, message, fixes: fixes);
        return null;
    }

    private SyntaxNode? CheckMost(SyntaxToken nameToken, FunctionSymbol method, DatabaseCallKind kind, SyntaxNode[] arguments)
    {
        SyntaxNode[] written = [.. arguments.Where(IsLabelledMost)];
        if (kind == DatabaseCallKind.ReadOne)
        {
            CheckArgumentsQuietly(written);
            if (written.Length > 0)
            {
                Report(DiagnosticCodes.DatabaseMostWrong, written[0].Span, "'read_one' reads one row, so it has no 'most:'. Remove it, or use 'read' for several rows.");
            }

            return null;
        }

        bool reads = kind == DatabaseCallKind.Read;
        if (written.Length == 0)
        {
            Report(
                DiagnosticCodes.DatabaseMostWrong,
                nameToken.Span,
                $"Say how many rows this may {(reads ? "read" : "change")}: write 'most:' last, as in '{method.Name}(..., most: 100)'. With more rows the result is an Err.");
            return null;
        }

        if (written.Length > 1 || !ReferenceEquals(written[0], arguments[^1]))
        {
            Report(DiagnosticCodes.DatabaseMostWrong, written[0].Span, "'most:' is written once, as the last thing in the brackets.");
        }

        CheckMarkerAbsent(written[0]);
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

    private void CheckPlainArgument(SyntaxNode argument, SyntaxNode value)
    {
        if (LabelOf(argument) is { } label)
        {
            Report(
                DiagnosticCodes.DatabaseValueWrong,
                label.Span,
                "Only 'most:' has a name here. The command comes first, then the values for $1, $2 in that order, without names.",
                fixes: [new SuggestedFix("Remove the name", [new TextEdit(Location(TextSpan.FromBounds(label.Span.Start, value.Span.Start)), string.Empty)], isMachineSafe: false)]);
        }

        CheckMarkerAbsent(argument);
    }

    private void CheckMarkerAbsent(SyntaxNode argument)
    {
        if (new ArgumentSyntax(argument).Marker is { IsMissing: false } marker)
        {
            Report(
                DiagnosticCodes.MarkerDoesNotMatch,
                marker.Span,
                $"A database function does not change what it is given, so the call has no '{TextOf(marker)}'.",
                fixes: [new SuggestedFix($"Remove '{TextOf(marker)}'", [new TextEdit(Location(RemovalOf(marker)), string.Empty)], isMachineSafe: true)]);
        }
    }

    private AgniType? WantedRow(SyntaxNode call, FunctionSymbol method, DatabaseCallKind kind, AgniType? expected)
    {
        if (expected is { IsError: true })
        {
            return null;
        }

        bool one = kind == DatabaseCallKind.ReadOne;
        AgniType? inside = expected is { Kind: TypeKind.Result } ? expected.Element : expected;
        AgniType? row = one
            ? inside is { Kind: TypeKind.Option } ? inside.Element : inside
            : inside is { Kind: TypeKind.List } ? inside.Element : null;
        if (row is { Kind: not (TypeKind.Nothing or TypeKind.TypeParameter) })
        {
            return row;
        }

        string example = one
            ? $"'let item: Item? = await db.{method.Name}(...)?'"
            : $"'let items: List<Item> = await db.{method.Name}(...)?'";
        Report(
            DiagnosticCodes.DatabaseRowTypeUnknown,
            call.Span,
            $"Agni cannot tell which record the rows go into. Write the type where the result is kept, as in {example}.");
        return null;
    }

    private DatabaseField[]? RowFields(SyntaxNode at, AgniType row, string use)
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

        var fields = new List<DatabaseField>();
        foreach (FieldSymbol field in data.Cases[0].Fields)
        {
            if (field.Type.IsError)
            {
                return null;
            }

            if (DatabaseTypeName(field.Type) is not { } name)
            {
                Report(
                    DiagnosticCodes.DatabaseRowTypeWrong,
                    at.Span,
                    $"The field '{field.Name}' of '{row}' is {WithShownArticle(field.Type)}, which a row cannot hold. Use Int, Float, Bool or Text, a type with a rule over one of them, or such a type with '?'.");
                return null;
            }

            fields.Add(new DatabaseField(field.Name, name));
        }

        if (fields.Count == 0)
        {
            Report(DiagnosticCodes.DatabaseRowTypeWrong, at.Span, $"{use} a record, but '{row}' has no fields. Give it one field for each value of the row.");
            return null;
        }

        return [.. fields];
    }

    private (AgniType? Row, IReadOnlyList<DatabaseField> Fields) CheckManyRows(SyntaxNode call, List<SyntaxNode> values, List<AgniType> types)
    {
        if (values.Count != 1)
        {
            Report(
                DiagnosticCodes.DatabaseValueCount,
                call.ChildNode(SyntaxKind.ArgumentList)?.Span ?? call.Span,
                $"'change_many' takes the command, one list of records and 'most:', but this call gives {values.Count.ToString(CultureInfo.InvariantCulture)} values.");
            return (null, []);
        }

        AgniType list = types[0];
        if (list.IsError)
        {
            return (null, []);
        }

        if (list.Kind != TypeKind.List)
        {
            Report(DiagnosticCodes.DatabaseValueWrong, values[0].Span, $"'change_many' takes a list of records, but this is {WithShownArticle(list)}.");
            return (null, []);
        }

        return RowFields(values[0], list.Element!, "Each item of the list is") is { } fields ? (list.Element, fields) : (null, []);
    }

    private static string? DatabaseTypeName(AgniType type)
    {
        if (type.Kind == TypeKind.Option)
        {
            return type.Element!.Kind != TypeKind.Option && DatabaseTypeName(type.Element) is { } inner ? inner + "?" : null;
        }

        AgniType plain = type;
        while (plain.Kind == TypeKind.Range && plain.Base is not null)
        {
            plain = plain.Base;
        }

        return plain.Kind is TypeKind.IntType or TypeKind.FloatType or TypeKind.Bool or TypeKind.Text ? plain.Name : null;
    }

    private string[]? CheckSentValues(List<SyntaxNode> values, List<AgniType> types)
    {
        var names = new List<string>();
        bool right = true;
        for (int i = 0; i < values.Count; i++)
        {
            AgniType type = types[i];
            if (type.IsError)
            {
                right = false;
                continue;
            }

            string? name = IsListValue(type) ? type.Element!.Plain.Name : DatabaseTypeName(type);
            if (name is null)
            {
                right = false;
                Report(
                    DiagnosticCodes.DatabaseValueWrong,
                    values[i].Span,
                    $"{Capitalised(WithShownArticle(type))} cannot be given to a command. Give an Int, Float, Bool or Text, or a List<Int> or List<Text> for 'in (${(i + 1).ToString(CultureInfo.InvariantCulture)})'.");
                continue;
            }

            names.Add(name);
        }

        return right ? [.. names] : null;
    }

    private static bool IsListValue(AgniType type) => type is { Kind: TypeKind.List, Element.Plain.Kind: TypeKind.IntType or TypeKind.Text };

    private void ReportValueCount(SyntaxNode call, AgniType? row, int wanted, int given)
    {
        string wantedText = wanted.ToString(CultureInfo.InvariantCulture);
        string marks = wanted switch
        {
            0 => "The command has no $1, so it takes no values",
            1 => "The command has $1, so it needs 1 value",
            _ => $"The command has $1 to ${wantedText}, so it needs {wantedText} values",
        };
        string number = given.ToString(CultureInfo.InvariantCulture);
        Report(
            DiagnosticCodes.DatabaseValueCount,
            call.ChildNode(SyntaxKind.ArgumentList)?.Span ?? call.Span,
            row is not null
                ? $"{marks}, but '{row}' has {number} {(given == 1 ? "field" : "fields")}. The fields fill $1, $2 in their order."
                : $"{marks}, but this call gives {number}.{(wanted == 0 ? string.Empty : " Give one value for each number, in that order.")}");
    }

    private void CheckAgainstDescription(SyntaxNode command, ITextLibrary library, TextQuestion question)
    {
        if (Database is not { IsDescribing: false } settings)
        {
            return;
        }

        if (settings.Description is not { } description || description.Engine != settings.Engine)
        {
            if (!_databaseDescriptionReported)
            {
                _databaseDescriptionReported = true;
                Report(
                    DiagnosticCodes.DatabaseCommandNotDescribed,
                    command.Span,
                    settings.Description is null
                        ? $"The commands of this program were not checked against the database yet. Run {RunDatabaseCheck}; it saves the answer in {DatabaseDescription.FileName}."
                        : $"{DatabaseDescription.FileName} was made for another kind of database than agni.toml names. Run {RunDatabaseCheck} again.");
            }

            return;
        }

        foreach (TextProblem problem in TextLibraries.CheckSaved(library, question, SavedText(description)))
        {
            if (problem.Kind == "record" && _changeRecordReported)
            {
                continue;
            }

            _changeRecordReported |= problem.Kind == "record";
            Report(
                problem.Kind switch
                {
                    "record" => DiagnosticCodes.DatabaseChangeRecordMissing,
                    "new" => DiagnosticCodes.DatabaseCommandNotDescribed,
                    _ => DiagnosticCodes.DatabaseCommandDoesNotFit,
                },
                command.Span,
                AsSentence(problem.Message.Replace("{check}", RunDatabaseCheck, StringComparison.Ordinal)));
        }
    }

    private static string AsSentence(string text)
    {
        string trimmed = Capitalised(text.TrimEnd());
        return trimmed.Length > 0 && trimmed[^1] is '.' or '!' ? trimmed : trimmed + ".";
    }

    private TextSpan CommandSpan(SyntaxNode command, int offset, int length)
    {
        TextSpan whole = command.FirstToken.Span;
        int end = whole.End - 1;
        int start = StepOver(whole.Start + WordOf(command).Length + 1, offset, end);
        return start >= end ? command.Span : TextSpan.FromBounds(start, StepOver(start, Math.Max(1, length), end));
    }

    private int StepOver(int position, int characters, int end)
    {
        string text = _file.Text;
        for (int passed = 0; passed < characters && position < end; passed++)
        {
            if (text[position] != '\\' || position + 1 >= end)
            {
                position++;
            }
            else if (text[position + 1] == 'u' && text.IndexOf('}', position, end - position) is >= 0 and var close)
            {
                passed += IsWideCharacter(text.AsSpan(position + 3, close - position - 3)) ? 1 : 0;
                position = close + 1;
            }
            else
            {
                position += 2;
            }
        }

        return position;
    }

    private static bool IsWideCharacter(ReadOnlySpan<char> digits) =>
        int.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int number) && number > char.MaxValue;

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
}
