using Agni.Metadata.Foreign;

namespace Agni.Semantics;

internal static class DatabaseInterop
{
    internal const string UseDatabase = "Use Agni.Sql and an Agni database provider to access the database.";

    private static readonly string[] LibraryNames =
    [
        "Microsoft.Data.Sqlite", "Microsoft.Data.SqlClient", "System.Data.", "Npgsql", "SQLitePCL", "MySql.", "MySqlConnector",
        "Oracle.", "Dapper", "Microsoft.EntityFrameworkCore", "LinqToDB", "NHibernate",
        "FirebirdSql.", "IBM.Data.", "DuckDB.", "ServiceStack.OrmLite",
    ];

    internal static bool IsDatabaseLibrary(ReadOnlySpan<char> name)
    {
        foreach (string library in LibraryNames)
        {
            if (name.StartsWith(library, StringComparison.OrdinalIgnoreCase)
                && (library.EndsWith('.') || name.Length == library.Length || name[library.Length] == '.'))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool IsDatabaseType(string fullName)
    {
        int arity = fullName.IndexOf('`', StringComparison.Ordinal);
        return IsDatabaseLibrary(arity < 0 ? fullName.AsSpan() : fullName.AsSpan(0, arity));
    }

    internal static bool UsesDatabaseLibrary(ForeignMember member) =>
        UsesDatabaseLibrary(member.DeclaringType) || UsesDatabaseLibrary(member.ReturnType)
        || member.Parameters.Any(static parameter => UsesDatabaseLibrary(parameter.Type));

    private static bool UsesDatabaseLibrary(ForeignType type) => type switch
    {
        NamedType named => IsDatabaseLibrary(named.Assembly) || IsDatabaseType(named.FullName),
        GenericInstanceType generic => UsesDatabaseLibrary(generic.Definition) || generic.Arguments.Any(UsesDatabaseLibrary),
        ArrayType array => UsesDatabaseLibrary(array.Element),
        ByRefType reference => UsesDatabaseLibrary(reference.Element),
        PointerType pointer => UsesDatabaseLibrary(pointer.Element),
        FunctionPointerType function => UsesDatabaseLibrary(function.ReturnType) || function.ParameterTypes.Any(UsesDatabaseLibrary),
        _ => false,
    };
}
