using System.Runtime.CompilerServices;
using Agni.CheckedText;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private const string DatabaseWord = "sql";

    private static readonly ConditionalWeakTable<DatabaseDescription, string> SavedTexts = [];

    private string WordOf(SyntaxNode text) => TextOf(text.FirstToken).Split('"')[0];

    private ITextLibrary? LibraryFor(string word)
    {
        IEnumerable<string> used = PackageUses.CollectWritten(_tree).Select(static use => use.Name).OfType<string>().Where(TextLibraries.IsTrusted);
        if (!TextLibraries.NeedsUse && word == DatabaseWord)
        {
            used = used.Append("Agni.Database");
        }

        return used.Distinct().Select(TextLibraries.Find).FirstOrDefault(library => library?.Word == word);
    }

    private void ReportNoLibrary(SyntaxNode text) =>
        Report(
            DiagnosticCodes.SqlCommandMisplaced,
            text.Span,
            $"No library in this file knows {WordOf(text)}\"...\". Name the library at the top of the file, as in 'use package \"Agni.Database\"', or write an ordinary text.");

    private AgniType CheckTextAlone(SyntaxNode text)
    {
        if (LibraryFor(WordOf(text)) is not { } library)
        {
            ReportNoLibrary(text);
            return AgniType.Error;
        }

        if (!library.StandsAlone)
        {
            return ReportCommandOutsideCall(text);
        }

        var question = new TextQuestion(text.FirstToken.Token.TextValue ?? string.Empty, string.Empty, [], null, new Dictionary<string, string>());
        if (TextLibraries.Check(library, question).Problem is { } problem)
        {
            Report(DiagnosticCodes.SqlCommandRefused, CommandSpan(text, problem.Offset, problem.Length), AsSentence(problem.Message));
            return AgniType.Error;
        }

        return AgniType.Text;
    }

    private static string SavedText(DatabaseDescription description) => SavedTexts.GetValue(description, static d => d.ToText());

    private static string KindName(DatabaseEngine engine) => engine switch
    {
        DatabaseEngine.Sqlite => "sqlite",
        DatabaseEngine.Postgres => "postgresql",
        _ => "sqlserver",
    };
}
