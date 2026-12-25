namespace Agni.Semantics;

internal sealed partial class OwnerSqlCompiler
{
    private static List<OwnerToken> Tokenize(string sql)
    {
        var tokens = new List<OwnerToken>();
        var start = 0;
        while (start < sql.Length)
        {
            var character = sql[start];
            var end = start + 1;
            if (character is ' ' or '\n' or '\r' or '\t')
            {
                start++;
                continue;
            }

            if (character == '\'')
            {
                var literal = new System.Text.StringBuilder();
                while (true)
                {
                    if (end >= sql.Length)
                    {
                        throw new OwnerSqlRefusal("Close this text with a single quote.");
                    }

                    if (sql[end] == '\'')
                    {
                        if (end + 1 < sql.Length && sql[end + 1] == '\'')
                        {
                            literal.Append('\'');
                            end += 2;
                            continue;
                        }

                        break;
                    }

                    if (sql[end] == '\\' || char.IsControl(sql[end]) || char.IsSurrogate(sql[end]))
                    {
                        throw new OwnerSqlRefusal("Use a value such as $1 for this text.");
                    }

                    literal.Append(sql[end++]);
                }

                if (start > 0 && (char.IsLetterOrDigit(sql[start - 1]) || sql[start - 1] is '_' or '&' or '"'))
                {
                    throw new OwnerSqlRefusal("Give the text without a prefix, or pass it as a value such as $1.");
                }

                tokens.Add(new(OwnerTokenKind.Text, literal.ToString()));
                start = end + 1;
            }
            else if (character == '"')
            {
                end = sql.IndexOf('"', start + 1);
                if (end < 0)
                {
                    throw new OwnerSqlRefusal("Close the name with a double quote.");
                }

                var word = sql[(start + 1)..end];
                if (word.Length is 0 or > 60 || !word.All(token => char.IsAsciiLetterOrDigit(token) || token == '_'))
                {
                    throw new OwnerSqlRefusal("Use 1 to 60 ASCII letters, digits or underscores in the quoted name.");
                }

                tokens.Add(new(OwnerTokenKind.Quoted, word.ToLowerInvariant()));
                start = end + 1;
            }
            else if (character == '$' || char.IsAsciiLetter(character) || character == '_')
            {
                while (end < sql.Length && (char.IsAsciiLetterOrDigit(sql[end]) || sql[end] == '_'))
                {
                    end++;
                }

                var word = sql[start..end];
                if (end < sql.Length && sql[end] == '$' || word.Length > 60)
                {
                    throw new OwnerSqlRefusal($"Use a name of up to 60 ASCII letters, digits or underscores in place of {word}.");
                }

                if (character != '$')
                {
                    tokens.Add(new(OwnerTokenKind.Word, word.ToLowerInvariant()));
                }
                else
                {
                    if (word != "$owner" && !(word.Length is 2 or 3 && word[1..].All(char.IsAsciiDigit) && word[1] != '0'))
                    {
                        throw new OwnerSqlRefusal($"Use a value marker from $1 to $99, or use $owner.");
                    }

                    tokens.Add(new(OwnerTokenKind.ParameterMarker, word));
                }

                start = end;
            }
            else if (char.IsAsciiDigit(character))
            {
                while (end < sql.Length && (char.IsAsciiDigit(sql[end]) || sql[end] == '.'))
                {
                    end++;
                }

                var word = sql[start..end];
                if (word.Count(token => token == '.') > 1 || word[^1] == '.' || word.Length > 18 || end < sql.Length && (char.IsAsciiLetter(sql[end]) || sql[end] == '_'))
                {
                    throw new OwnerSqlRefusal("Write a number of up to 18 characters with at most one decimal point.");
                }

                tokens.Add(new(OwnerTokenKind.Number, word));
                start = end;
            }
            else
            {
                var pair = start + 1 < sql.Length ? sql.Substring(start, 2) : "";
                if (pair is ['-', '-'] or ['/', '*'])
                {
                    throw new OwnerSqlRefusal("Remove the comment from the command.");
                }

                if (pair is "<=" or ">=" or "<>" or "!=" or "||")
                {
                    tokens.Add(new(OwnerTokenKind.Symbol, pair == "!=" ? "<>" : pair));
                    start += 2;
                }
                else if ("()+-*%/,.=<>".Contains(character))
                {
                    tokens.Add(new(OwnerTokenKind.Symbol, character.ToString()));
                    start++;
                }
                else
                {
                    throw new OwnerSqlRefusal($"Remove the character {character}, or pass it as a value such as $1.");
                }
            }

            if (tokens.Count > 4000)
            {
                throw new OwnerSqlRefusal("Split this long command into smaller commands.");
            }
        }

        tokens.Add(new(OwnerTokenKind.End, "the end"));
        return tokens;
    }

    private bool Is(string expected, int ahead = 0) => position + ahead < tokens.Count && tokens[position + ahead] is var token && token.Text == expected && (token.Kind == OwnerTokenKind.Symbol || token.Kind == OwnerTokenKind.Word && Keywords.Contains(expected));
    private bool Take(string expected)
    {
        if (!Is(expected))
        {
            return false;
        }

        position++;
        return true;
    }

    private void Need(string expected)
    {
        if (!Take(expected))
        {
            throw new OwnerSqlRefusal($"Write {expected} where the command has {tokens[position].Text}.");
        }
    }

    private bool IsName => tokens[position].Kind == OwnerTokenKind.Quoted || tokens[position].Kind == OwnerTokenKind.Word && !Keywords.Contains(tokens[position].Text);

    private string Name() => IsName ? tokens[position++].Text : throw new OwnerSqlRefusal($"Write a table, column or alias name where the command has {tokens[position].Text}.");
    private void Deeper()
    {
        if (++depth > 40)
        {
            throw new OwnerSqlRefusal("Split this command so it has fewer nested expressions or selects.");
        }
    }
}
