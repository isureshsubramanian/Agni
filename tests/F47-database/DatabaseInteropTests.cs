using System.Data.Common;
using Agni.Diagnostics;
using Agni.Metadata;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;

namespace Agni.Tests.Database;

internal static class DatabaseInteropTests
{
    [Test]
    private static Task Database_names_are_refused_in_foreign_blocks_and_package_uses(CancellationToken cancellationToken)
    {
        (string Name, bool Refused)[] rows =
        [
            ("Microsoft.Data.Sqlite", true),
            ("sYsTeM.dAtA.Common.DbConnection", true),
            ("Npgsql", true),
            ("nPgSqL.NpgsqlConnection", true),
            ("SQLitePCL.raw", true),
            ("MySql.Data", true),
            ("MySqlConnector", true),
            ("Oracle.ManagedDataAccess", true),
            ("Dapper", true),
            ("Microsoft.EntityFrameworkCore.Sqlite", true),
            ("LinqToDB", true),
            ("NHibernate", true),
            ("FirebirdSql.Data", true),
            ("IBM.Data.DB2", true),
            ("DuckDB.NET", true),
            ("ServiceStack.OrmLite.Sqlite", true),
            ("Microsoft.Data.SqlClient.SqlConnection", true),
            ("Microsoft.Data.Analysis", false),
            ("NpgsqlOther", false),
            ("Microsoft.Database", false),
            ("System.Database.Tools", false),
            ("Dapper-Tools", false),
            ("Microsoft.EntityFrameworkCoreExtra", false),
            ("Other.Npgsql", false),
        ];

        foreach ((string name, bool refused) in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CheckedFile foreign = CheckSource($$"""
                foreign "{{name}}" {
                    type Handle
                    fn new() -> Handle
                }
                """);
            if (refused)
            {
                CheckRefused(foreign, DiagnosticCodes.DatabaseForeignBlock);
                Check.Equal(0, foreign.Bindings.Count, name);
                Check.Equal(0, foreign.ForeignTypeNames.Count, name);
            }
            else
            {
                Check.True(foreign.Bindings.Count == 1, name + ": the block is available to the checker");
            }

            CheckedFile package = CheckSource($"use package \"{name}\"\nfn main() {{ print(\"ready\") }}\n");
            if (refused)
            {
                CheckRefused(package, DiagnosticCodes.DatabasePackageUse);
                Check.Equal(0, PackageUses.Collect(package.Tree).Count, name);
            }
            else
            {
                Check.Equal(0, package.AllDiagnostics.Count(), name);
                Check.Equal(name, PackageUses.Collect(package.Tree).Single().Name, name);
            }
        }

        return Task.CompletedTask;
    }

    [Test]
    private static async Task Database_types_are_refused_in_resolved_signatures(CancellationToken cancellationToken)
    {
        using ReferenceSet references = await ReferenceSet.OpenAsync(AppContext.BaseDirectory, cancellationToken).ConfigureAwait(false);
        (string Declaration, bool Refused)[] rows =
        [
            ("fn Input(text: Text)", true),
            ("fn Output() -> Text", true),
            ("async fn Wrapped() -> Text", true),
            ("fn Overload(text: Text) -> Text", false),
        ];

        foreach ((string declaration, bool refused) in rows)
        {
            CheckedFile file = CheckSource(
                $"foreign \"Agni.Tests.Database.DatabaseSignatureFixture\" {{\n    {declaration}\n}}\n", references);
            if (refused)
            {
                CheckRefused(file, DiagnosticCodes.DatabaseForeignSignature);
                Check.Equal(0, file.Bindings.Count, declaration);
            }
            else
            {
                Check.Equal(0, file.AllDiagnostics.Count(), declaration);
                Check.True(file.Bindings.Single().IsComparedWithDotnet, declaration);
            }
        }
    }

    private static CheckedFile CheckSource(string source, ReferenceSet? references = null)
    {
        SyntaxTree tree = Parser.Parse(new SourceFile("database-interop.agni", source));
        return references is null ? Checker.Check(tree) : Checker.Check(tree, references);
    }

    private static void CheckRefused(CheckedFile file, DiagnosticCodeInfo code)
    {
        Diagnostic[] diagnostics = [.. file.AllDiagnostics];
        Check.Equal(1, diagnostics.Length, DiagnosticText.Format(diagnostics));
        Check.Equal(code.Code, diagnostics[0].Code, diagnostics[0].Message);
        Check.Equal(Severity.Error, diagnostics[0].Severity);
        Check.Equal("Use Agni.Sql and an Agni database provider to access the database.", diagnostics[0].Message);
    }
}

public static class DatabaseSignatureFixture
{
    public static void Input(DbConnection value) => ArgumentNullException.ThrowIfNull(value);

    public static DbConnection? Output() => null;

    public static Task<DbConnection?[]> Wrapped() => Task.FromResult<DbConnection?[]>([]);

    public static string Overload(string value) => value;

    public static string Overload(DbConnection value) => value.GetType().Name;
}
