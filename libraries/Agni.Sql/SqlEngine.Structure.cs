using System.Data.Common;
using System.Text.RegularExpressions;
using Agni.Runtime;

namespace Agni.Sql;

public abstract partial class SqlEngine
{
    protected virtual Regex TokenPattern => SqlToken();

    protected virtual bool AllowsCommand(string sent, bool isChange) => true;

    protected virtual LibraryFailure? DescribeError(Exception exception) => null;

    protected abstract Task<(DatabaseShape? Shape, LibraryFailure? Failure)> ReadShape(
        DbConnection connection, string sent, bool isChange, int values, bool alreadyChecked, CancellationToken cancellationToken);

    internal bool CommandAllowed(string sent, bool isChange) => AllowsCommand(sent, isChange);

    internal LibraryFailure? ShapeError(Exception exception) => DescribeError(exception);

    internal Task<(DatabaseShape? Shape, LibraryFailure? Failure)> DescribeShape(
        DbConnection connection, string sent, bool isChange, int values, bool alreadyChecked, CancellationToken cancellationToken) =>
        ReadShape(connection, sent, isChange, values, alreadyChecked, cancellationToken);

    protected Match? TopLevelWord(string sql, params string[] words)
    {
        int depth = 0;
        foreach (Match token in Tokens(sql))
        {
            switch (token.Value)
            {
                case "(":
                    depth++;
                    break;
                case ")":
                    depth--;
                    break;
                default:
                    if (depth == 0 && words.Contains(token.Value, StringComparer.OrdinalIgnoreCase))
                    {
                        return token;
                    }

                    break;
            }
        }

        return null;
    }

    protected internal MatchCollection Tokens(string sql) => TokenPattern.Matches(sql);

    protected static DbParameter DescribeParameter(DbCommand command, string name, string? value)
    {
        DbParameter parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = (object?)value ?? DBNull.Value;
        return parameter;
    }

    protected const string Identifier = """(?:"(?:[^"]|"")*"|`(?:[^`]|``)*`|\[(?:[^\]]|\]\])*\]|[\p{L}\p{Nl}_][\w$]*)""";

    [GeneratedRegex("""'(?:[^']|'')*'|""" + Identifier + @"|--|/\*|[();]", RegexOptions.CultureInvariant)]
    private static partial Regex SqlToken();

}
