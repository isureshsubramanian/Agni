using System.Globalization;

namespace Agni.Semantics;

public static partial class SqlCommands
{
    public static bool HasOwner(string written, DatabaseEngine engine)
    {
        ArgumentNullException.ThrowIfNull(written);
        (List<Token> tokens, SqlProblem? problem) = Split(written, engine);
        return problem is null && tokens.Any(static token => token.Kind == TokenKind.Value && token.Text == OwnerMarker.Word);
    }

    private static class OwnerMarker
    {
        internal const string Word = "owner";

        internal const int Length = 6;

        internal static bool At(string sql, int at) =>
            string.CompareOrdinal(sql, at + 1, Word, 0, Word.Length) == 0
            && (at + Length >= sql.Length || !(char.IsLetterOrDigit(sql[at + Length]) || sql[at + Length] is '_' or '$'));

        internal static int? Number(List<Token> tokens, ref int values)
        {
            int? number = null;
            for (int i = 0; i < tokens.Count; i++)
            {
                if (tokens[i].Kind == TokenKind.Value && tokens[i].Text == Word)
                {
                    number ??= ++values;
                    tokens[i] = tokens[i] with { Text = number.Value.ToString(CultureInfo.InvariantCulture) };
                }
            }

            return number;
        }
    }
}
