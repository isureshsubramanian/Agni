using System.Globalization;
using System.Runtime.CompilerServices;
using Agni.CheckedText;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private static readonly ConditionalWeakTable<DatabaseDescription, string> SavedTexts = [];

    private readonly Dictionary<SyntaxNode, CheckedTextUse> _databaseCommands = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<string> _sectionsReported = new(StringComparer.Ordinal);
    private bool _databaseDescriptionReported;
    private bool _changeRecordReported;

    internal DatabaseSettings? Database { get; init; }

    private DatabaseSettings? SettingsOf(HandleLibrary library) => library.Package == HandleLibrary.DatabasePackage ? Database : null;

    private bool HasSection(HandleLibrary library, TextSpan at)
    {
        if (library.Declaration.Section is not { } section || SettingsOf(library) is not null)
        {
            return true;
        }

        if (_sectionsReported.Add(library.Package))
        {
            Report(DiagnosticCodes.DatabaseSectionMissing, at, section.Missing);
        }

        return false;
    }

    private string CheckCommandOf(HandleSection section) => _functions.Any(static f => f.Name == MainName)
        ? $"'{section.CheckCommand} {Path.GetFileName(_tree.File.Path)}'"
        : $"'{section.CheckCommand}' with the main file of this program";

    private AgniType ReportCommandOutsideCall(SyntaxNode command, ITextLibrary library)
    {
        HandleLibrary? owner = UsableHandleLibraries.FirstOrDefault(used => ReferenceEquals(TextLibraries.Find(used.Package), library));
        string example = owner?.Declaration is { } declared && declared.Functions.FirstOrDefault(static f => f.TakesText) is { } function
            ? $" Write it as the first thing given to {An(declared.Subject)} function, as in '{declared.ExampleName}.{ExampleOf(function)}'."
            : string.Empty;
        Report(
            DiagnosticCodes.SqlCommandMisplaced,
            command.Span,
            $"{library.Word}\"...\" is {An(owner?.Declaration.Subject ?? library.Word)} command, not a text.{example}");
        return AgniType.Error;
    }

    private SyntaxNode? CheckTextGiven(HandleQuestion asked, SyntaxNode[] arguments)
    {
        string word = TextLibraries.Find(asked.Library.Package)?.Word ?? "text";
        string example = $"'{asked.Declared.Name}({word}\"...\", ...)'";
        string command = Capitalised(An(asked.Library.Declaration.Subject)) + " command";
        if (arguments.Length == 0 || IsLabelledMost(arguments[0]) || TreeReader.FirstExpression(arguments[0]) is not { } first)
        {
            Report(
                DiagnosticCodes.DatabaseCommandNotSql,
                asked.Call.ChildNode(SyntaxKind.ArgumentList)?.Span ?? asked.Call.Span,
                $"The command is missing. Write it first, as in {example}.");
            return null;
        }

        CheckPlainArgument(arguments[0], first, asked);
        SyntaxNode written = TreeReader.Unwrap(first);
        if (written.Kind == SyntaxKind.CheckedTextExpression)
        {
            return IsBroken(written) ? null : written;
        }

        int before = _diagnostics.Count;
        AgniType type = CheckValue(first, AgniType.Text);
        if (_diagnostics.Count > before && type.IsError)
        {
            return null;
        }

        bool plainText = written.Kind == SyntaxKind.LiteralExpression && type == AgniType.Text;
        string message = written.Kind == SyntaxKind.TextExpression
            ? $"{command} is not an ordinary text, and nothing is inserted into it with {{ }}. Write {example}, with $1, $2 where the values belong, and give the values after the command."
            : plainText
                ? $"{command} is not an ordinary text. Write {word} in front of the quote, as in {example}."
                : $"The command must be written here, as in {example}. A variable is refused, because a value from outside could then become part of the command.";
        SuggestedFix[]? fixes = plainText
            ? [new SuggestedFix($"Write '{word}' in front of the quote", [new TextEdit(Location(new TextSpan(written.Span.Start, 0)), word)], isMachineSafe: false)]
            : null;
        Report(DiagnosticCodes.DatabaseCommandNotSql, first.Span, message, fixes: fixes);
        return null;
    }

    private void CheckGivenText(HandleQuestion asked, HandleCall made, SyntaxNode text, List<AgniType> types, string[]? sent, bool hasSection)
    {
        HandleFunction declared = asked.Declared;
        Record(text, AgniType.Text);
        string written = text.FirstToken.Token.TextValue ?? string.Empty;
        if (written.IndexOfAny(['{', '}']) is >= 0 and var brace)
        {
            Report(
                DiagnosticCodes.SqlCommandHasBraces,
                CommandSpan(text, brace, 1),
                $"{Capitalised(An(asked.Library.Declaration.Subject))} command has no {{ }}. Write $1, $2 where the values belong, and give the values after the command.");
            return;
        }

        if (!hasSection)
        {
            return;
        }

        if (LibraryFor(WordOf(text)) is not { } library)
        {
            ReportNoLibrary(text);
            return;
        }

        if (!ReferenceEquals(library, TextLibraries.Find(asked.Library.Package)))
        {
            Report(DiagnosticCodes.SqlCommandMisplaced, text.Span, $"'{declared.Name}' does not take {library.Word}\"...\", because another library checks that text.");
            return;
        }

        var question = new TextQuestion(written, declared.Name, [.. types.Select(static t => IsListValue(t) ? $"List<{t.Element!.Plain.Name}>" : string.Empty)], null, SettingsText(asked.Library));
        TextAnswer answer = TextLibraries.Check(library, question);
        if (answer.Problem is { } problem)
        {
            Report(DiagnosticCodes.SqlCommandRefused, CommandSpan(text, problem.Offset, problem.Length), AsSentence(problem.Message));
            return;
        }

        IReadOnlyList<string> Note(string name) => answer.Notes.GetValueOrDefault(name) ?? [];
        var command = new SqlCommandText(written, answer.Sent, answer.Values, Note("verb") is [var verb, ..] ? verb : string.Empty)
        {
            InsertTable = Note("table") is [var table, ..] ? table : null,
            InsertColumns = Note("columns"),
        };
        _handleCalls[asked.Call] = made with { Command = command };
        int given = declared.Many ? made.Fields.Count : made.Values.Count;
        if (given != command.Values && (!declared.Many || given > 0))
        {
            ReportValueCount(asked.Call, declared.Many ? made.Row : null, command.Values, given);
            return;
        }

        if (sent is null || ((declared.Many || declared.GivesRows) && made.Fields.Count == 0) || asked.Library.Declaration.Section is not { CheckCommand: not null } section)
        {
            return;
        }

        IReadOnlyList<HandleField>? columns = declared.GivesRows ? made.Fields : null;
        _databaseCommands[asked.Call] = new CheckedTextUse(written, declared.Changes ? SqlUse.Change : SqlUse.Read, text.Span, sent, columns);
        CheckAgainstSaved(text, asked.Library, section, library, question with { Values = sent, Fields = columns?.Select(static f => new TextField(f.Name, f.Type)).ToArray() });
    }

    private Dictionary<string, string> SettingsText(HandleLibrary library) =>
        SettingsOf(library) is { } settings ? new() { ["kind"] = KindName(settings.Engine) } : [];

    private string[]? CheckSentValues(HandleLibrary library, List<SyntaxNode> values, List<AgniType> types)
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

            string? name = IsListValue(type) ? type.Element!.Plain.Name : RowTypeName(type);
            if (name is null)
            {
                right = false;
                string marker = "$" + (i + 1).ToString(CultureInfo.InvariantCulture);
                string place = library.Declaration.Advice.ListPlace is { } list ? $" for '{list.Replace("{value}", marker, StringComparison.Ordinal)}'" : string.Empty;
                Report(
                    DiagnosticCodes.DatabaseValueWrong,
                    values[i].Span,
                    $"{Capitalised(WithShownArticle(type))} cannot be given to a command. Give an Int, Float, Bool or Text, or a List<Int> or List<Text>{place}.");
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

    private void CheckAgainstSaved(SyntaxNode command, HandleLibrary owner, HandleSection section, ITextLibrary library, TextQuestion question)
    {
        if (SettingsOf(owner) is not { IsDescribing: false } settings)
        {
            return;
        }

        string check = CheckCommandOf(section);
        if (settings.Description is not { } description || description.Engine != settings.Engine)
        {
            if (!_databaseDescriptionReported)
            {
                _databaseDescriptionReported = true;
                Report(
                    DiagnosticCodes.DatabaseCommandNotDescribed,
                    command.Span,
                    settings.Description is null
                        ? $"The commands of this program were not checked against the {owner.Declaration.Subject} yet. Run {check}; it saves the answer in {section.SavedAnswer}."
                        : $"{section.SavedAnswer} was made for another kind of {owner.Declaration.Subject} than agni.toml names. Run {check} again.");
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
                AsSentence(problem.Message.Replace("{check}", check, StringComparison.Ordinal)));
        }
    }

    private static string SavedText(DatabaseDescription description) => SavedTexts.GetValue(description, static d => d.ToText());

    private static string KindName(DatabaseEngine engine) => engine switch
    {
        DatabaseEngine.Sqlite => "sqlite",
        DatabaseEngine.Postgres => "postgresql",
        _ => "sqlserver",
    };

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
}
