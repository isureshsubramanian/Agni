using System.Data;
using System.Data.Common;

namespace Agni.Web.Access;

internal sealed class AccessCommand(AccessDialect dialect)
{
    private readonly List<(object? Value, DbType Type)> _values = [];

    internal int Count => _values.Count;

    internal string Text(string? value) => Add(value, DbType.String);

    internal string Number(long? value) => Add(value, DbType.Int64);

    internal string Time(DateTimeOffset moment) => Number(AccessTime.Stored(moment));

    internal string Version(Guid version) => Text(version.ToString("N"));

    internal DbCommand Build(DbConnection connection, DbTransaction? transaction, string text)
    {
        DbCommand command = connection.CreateCommand();
        try
        {
            command.CommandText = text;
            command.Transaction = transaction;
            for (int index = 0; index < _values.Count; index++)
            {
                DbParameter parameter = command.CreateParameter();
                if (dialect.NamesParameters)
                    parameter.ParameterName = dialect.Marker(index + 1);

                parameter.DbType = _values[index].Type;
                if (dialect.Database == AccessDatabase.SqlServer && _values[index].Type == DbType.String)
                    parameter.Size = 4000;

                parameter.Value = _values[index].Value ?? DBNull.Value;
                command.Parameters.Add(parameter);
            }

            return command;
        }
        catch
        {
            command.Dispose();
            throw;
        }
    }

    private string Add(object? value, DbType type)
    {
        _values.Add((value, type));
        return dialect.Marker(_values.Count);
    }
}
