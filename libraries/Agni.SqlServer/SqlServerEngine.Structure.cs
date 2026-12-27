using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Agni.Runtime;
using Agni.Sql;

namespace Agni.SqlServer;

public sealed partial class SqlServerEngine
{
    protected override async Task<(DatabaseShape? Shape, LibraryFailure? Failure)> ReadShape(
        DbConnection connection, string sent, bool isChange, int values, bool alreadyChecked, CancellationToken cancellationToken)
    {
        int count = values;
        string[] types = [.. Enumerable.Repeat("unknown", count)];
        if (count > 0)
        {
            await using DbCommand ask = connection.CreateCommand();
            ask.CommandText = "sp_describe_undeclared_parameters";
            ask.CommandType = CommandType.StoredProcedure;
            ask.Parameters.Add(LongText(ask, "@tsql", sent));
            await using DbDataReader reader = await ask.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (reader["name"] is string name && name.StartsWith("@p", StringComparison.Ordinal)
                    && int.TryParse(name.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out int number)
                    && number >= 1 && number <= count && reader["suggested_system_type_name"] is string type && SqlServerType().IsMatch(type))
                {
                    types[number - 1] = type;
                }
                else
                {
                    throw new InvalidOperationException();
                }
            }
        }

        string declared = string.Join(", ", types.Select(static (type, i) => $"@p{i + 1} {(type == "unknown" ? "bigint" : type)}"));
        if (!alreadyChecked && !await OnlyOneStatement(connection, sent, declared, isChange, cancellationToken).ConfigureAwait(false))
        {
            return (null, new LibraryFailure("NotAllowed", "Write one select, insert, update or delete command."));
        }

        List<DatabaseColumn> columns = [];
        await using (DbCommand ask = connection.CreateCommand())
        {
            ask.CommandText = "sp_describe_first_result_set";
            ask.CommandType = CommandType.StoredProcedure;
            ask.Parameters.Add(LongText(ask, "@tsql", sent));
            ask.Parameters.Add(LongText(ask, "@params", declared.Length == 0 ? null : declared));
            await using DbDataReader reader = await ask.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                columns.Add(new DatabaseColumn(reader["name"] as string ?? "", reader["system_type_name"] as string ?? "unknown", reader["is_nullable"] is not false));
            }
        }

        return (new DatabaseShape(types, columns), null);
    }

    private static async Task<bool> OnlyOneStatement(DbConnection connection, string sent, string declared, bool isChange, CancellationToken cancellationToken)
    {
        await using DbCommand command = connection.CreateCommand();
        command.CommandText = "set showplan_xml on";
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            command.CommandText = declared.Length == 0 ? sent : $"declare {declared};\n{sent}";
            await using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            List<string> kinds = [];
            do
            {
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    XDocument plan = XDocument.Parse(reader.GetString(0));
                    kinds.AddRange(plan.Descendants().Attributes("StatementType").Select(static attribute => attribute.Value));
                }
            }
            while (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false));

            return isChange ? kinds is ["INSERT" or "UPDATE" or "DELETE"] : kinds is ["SELECT" or "SELECT WITHOUT QUERY"];
        }
        finally
        {
            command.CommandText = "set showplan_xml off";
            await command.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static DbParameter LongText(DbCommand command, string name, string? value)
    {
        DbParameter parameter = DescribeParameter(command, name, value);
        parameter.DbType = DbType.String;
        parameter.Size = -1;
        return parameter;
    }

    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9_]*(?: [A-Za-z][A-Za-z0-9_]*)*(?:\((?:[0-9]+(?:,\s*[0-9]+)?|max)\))?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SqlServerType();

    protected override LibraryFailure? DescribeError(Exception exception) => ErrorNumber(exception, "Number") == 262
        ? new("NotAllowed", "The account in DATABASE_URL may not look at command plans, and Agni needs them to check commands. Ask a person to run 'grant showplan to' with the name of this account in the database. A program that only runs does not need this.")
        : null;
}
