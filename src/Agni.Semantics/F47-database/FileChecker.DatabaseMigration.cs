using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private sealed record DatabaseMigration(TextSpan Span, string Advice, string? Replacement, bool Opens = false);

    private readonly List<DatabaseMigration> _databaseMigrations = [];

    private bool NoteOldType(TextSpan span, string name)
    {
        if (name is not ("Database" or "DbError"))
        {
            return false;
        }

        if (_clashedTypeNames.Contains(name))
        {
            return true;
        }

        _databaseMigrations.Add(new(span, $"Write 'sql.{name}' for the former database type.", $"sql.{name}"));
        return true;
    }

    private AgniType? ResolveOldQualifiedType(SyntaxNode type)
    {
        if (type.ChildTokens().Take(3).ToArray() is [var module, { Kind: TokenKind.Dot }, { IsMissing: false } member]
            && TextOf(module) == "database" && AvailableModule(module)
            && NoteOldType(TextSpan.FromBounds(module.Span.Start, member.Span.End), TextOf(member)))
        {
            return AgniType.Error;
        }

        return null;
    }

    private void NoteOldOpening(TextSpan span) =>
        _databaseMigrations.Add(new(span, "Use the configured provider's 'open()' function.", null, Opens: true));

    private AgniType NoteOldBlock(SyntaxNode node, int start, int end)
    {
        _databaseMigrations.Add(new(TextSpan.FromBounds(start, end),
            "Write 'await sql.transaction handle { ... }?' for a database transaction.", "sql.transaction"));
        if (_body is not null && node.ChildNode(SyntaxKind.Block) is { } body)
        {
            CheckStatements(body);
        }

        return AgniType.Error;
    }

    private void ReportDatabaseMigrations()
    {
        if (_databaseMigrations.Count == 0)
        {
            return;
        }

        (string Package, string Module)? provider = Database?.Values.GetValueOrDefault("kind") switch
        {
            "sqlite" => ("Agni.Sqlite", "sqlite"),
            "postgresql" => ("Agni.Postgres", "postgres"),
            "sqlserver" => ("Agni.SqlServer", "sqlserver"),
            _ => null,
        };
        bool sqlClash = MigrationModuleClashes("sql");
        bool providerClash = provider is { } open && MigrationModuleClashes(open.Module);
        bool needsProvider = _databaseMigrations.Any(static migration => migration.Opens);
        var edits = new List<TextEdit>();
        if (!sqlClash)
        {
            var imports = new List<string>();
            if (!HasPackage(HandleLibrary.SqlPackage))
            {
                imports.Add(HandleLibrary.SqlPackage);
            }

            if (needsProvider && provider is { } known && !providerClash && !HasPackage(known.Package))
            {
                imports.Add(known.Package);
            }

            if (imports.Count > 0)
            {
                string newline = _file.Text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
                SyntaxNode first = _tree.Root.ChildNodes().SkipWhile(static node => node.Kind == SyntaxKind.RefinesLine).First();
                bool joins = first.Kind == SyntaxKind.UseLine;
                int lineStart = joins ? LineStart(first.FirstToken.Span.Start) : StartWithDescription(first.FirstToken.Span.Start);
                edits.Add(new TextEdit(Location(new TextSpan(lineStart, 0)),
                    string.Concat(imports.Select(package => $"use package \"{package}\"{newline}")) + (joins ? string.Empty : newline)));
            }

            edits.AddRange(_databaseMigrations.Where(migration => !migration.Opens || (provider is not null && !providerClash))
                .Select(migration => new TextEdit(Location(migration.Span),
                    migration.Opens ? $"{provider!.Value.Module}.open" : migration.Replacement!))
                .DistinctBy(static edit => edit.Location.Span));
        }

        SuggestedFix? whole = edits.Count == 0 ? null : new("Migrate database syntax in this file", edits, isMachineSafe: true);
        foreach (DatabaseMigration migration in _databaseMigrations.DistinctBy(static item => item.Span))
        {
            string advice = migration.Advice + " Use 'use package \"Agni.Sql\"' for the shared library.";
            if (migration.Opens)
            {
                advice += provider is { } known
                    ? $" Write '{known.Module}.open()' and add 'use package \"{known.Package}\"'."
                    : " Set kind under [database] in agni.toml to \"sqlite\", \"postgresql\" or \"sqlserver\", then add that provider's package.";
            }

            string? clash = sqlClash ? "sql" : migration.Opens && providerClash ? provider?.Module : null;
            if (clash is not null)
            {
                advice += $" This file already uses '{clash}' as a name. Rename it before importing the library.";
            }

            SuggestedFix[]? fixes = clash is null && (!migration.Opens || provider is not null) && whole is not null
                ? [whole]
                : null;
            Report(DiagnosticCodes.OldDatabaseSyntax, migration.Span, advice, fixes: fixes);
        }
    }

    private int StartWithDescription(int position)
    {
        int start = LineStart(position);
        while (start > 0)
        {
            int above = LineStart(start - 1);
            if (!_file.Text.AsSpan(above, start - above).TrimStart().StartsWith("\u002F\u002F", StringComparison.Ordinal))
            {
                break;
            }

            start = above;
        }

        return start;
    }

    private bool MigrationModuleClashes(string name)
    {
        if (_fileScope.Modules?.Contains(name) == true)
        {
            return true;
        }

        var receivers = new HashSet<SyntaxToken>(ReferenceEqualityComparer.Instance);
        if (HasPackage(HandleLibrary.SqlPackage) && name == "sql"
            || OpeningLibrary.Named(name) is { } opening && HasPackage(opening.Package))
        {
            foreach (SyntaxNode node in _tree.Root.DescendantNodesAndSelf())
            {
                if (node.Kind is SyntaxKind.TypeReference or SyntaxKind.LibraryBlockExpression && node.ChildToken(TokenKind.Dot) is not null)
                {
                    receivers.Add(node.FirstToken);
                }
                else if (node.Kind == SyntaxKind.FieldAccessExpression && node.ChildNodes().FirstOrDefault() is { Kind: SyntaxKind.NameExpression } receiver)
                {
                    receivers.Add(receiver.FirstToken);
                }
            }
        }

        return _tree.Root.DescendantTokens().Any(token =>
            token is { Kind: TokenKind.Name, IsMissing: false } && TextOf(token) == name && !receivers.Contains(token));
    }
}
