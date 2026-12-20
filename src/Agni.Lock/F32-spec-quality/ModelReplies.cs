namespace Agni.Lock;

public static class ModelReplies
{
    public const int MaxReplyLength = 4000;

    public const string SentenceShape = "sentence";

    public const string YesNoWhyShape = "yes-no-why";

    public const string PromiseLinesShape = "promise-lines";

    private static readonly string[] DisallowedSentenceStarts =
    [
        "requires ",
        "ensures ",
        "fn ",
        "pub fn ",
        "async fn ",
        "pub async fn ",
        "lemma ",
        "record ",
        "choice ",
        "type ",
        "foreign ",
        "test ",
    ];

    private static readonly string[] ContinuationEndings =
    [
        " and",
        " or",
        "=>",
        "==",
        "!=",
        "<=",
        ">=",
        "<<",
        ">>",
        "+",
        "-",
        "*",
        "/",
        "%",
        "&",
        "|",
        "^",
        "<",
        ">",
        ",",
    ];

    public static IReadOnlyList<string> Check(string reply, string replyShape)
    {
        ArgumentNullException.ThrowIfNull(reply);
        ArgumentNullException.ThrowIfNull(replyShape);

        var problems = new List<string>();
        if (reply.Length > MaxReplyLength)
        {
            problems.Add("the model reply is longer than 4,000 characters");
        }

        if (string.IsNullOrWhiteSpace(reply))
        {
            problems.Add("the model reply is empty");
            return problems;
        }

        string? shapeProblem = CheckShape(reply, replyShape);
        if (shapeProblem is not null)
        {
            problems.Add(shapeProblem);
        }

        return problems;
    }

    public static async Task<ModelCallResult> AskAsync(
        IModelConnection connection,
        ModelRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        string reply;
        try
        {
            reply = await connection.AskAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (ModelConnectionException failure)
        {
            return new ModelCallResult(string.Empty, [failure.Message]);
        }
        catch (Exception failure) when (failure is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            return new ModelCallResult(string.Empty, [$"Model connection '{connection.Name}' failed."]);
        }

        IReadOnlyList<string> problems = Check(reply, request.ReplyShape);
        return new ModelCallResult(problems.Count == 0 ? reply : string.Empty, problems);
    }

    public static bool TryParseYesNoWhy(string reply, out bool isYes, out string why)
    {
        ArgumentNullException.ThrowIfNull(reply);
        isYes = false;
        why = string.Empty;

        if (ContainsDisallowedControl(reply) || reply.Contains("```", StringComparison.Ordinal))
        {
            return false;
        }

        string trimmed = reply.Trim();
        int prefixLength;
        if (trimmed.StartsWith("yes", StringComparison.OrdinalIgnoreCase))
        {
            isYes = true;
            prefixLength = 3;
        }
        else if (trimmed.StartsWith("no", StringComparison.OrdinalIgnoreCase))
        {
            isYes = false;
            prefixLength = 2;
        }
        else
        {
            return false;
        }

        if (trimmed.Length <= prefixLength)
        {
            return false;
        }

        char boundary = trimmed[prefixLength];
        if (!IsAnswerSeparator(boundary))
        {
            return false;
        }

        int index = prefixLength;
        while (index < trimmed.Length && IsAnswerSeparator(trimmed[index]))
        {
            index++;
        }

        string explanation = trimmed[index..].Trim();
        if (explanation.Length == 0 || !ContainsLetter(explanation))
        {
            return false;
        }

        why = explanation;
        return true;
    }

    private static string? CheckShape(string reply, string replyShape) =>
        replyShape switch
        {
            SentenceShape => IsOneSentence(reply) ? null : "the model reply is not one plain sentence",
            YesNoWhyShape => TryParseYesNoWhy(reply, out _, out _) ? null : "the model reply is not 'yes' or 'no' with a reason",
            PromiseLinesShape => IsPromiseLines(reply) ? null : "the model reply is not requires or ensures lines",
            _ => "the expected model reply shape is not recognised",
        };

    private static bool IsOneSentence(string reply)
    {
        if (ContainsDisallowedControl(reply) || reply.Contains("```", StringComparison.Ordinal))
        {
            return false;
        }

        string trimmed = reply.Trim();
        if (trimmed.Length == 0
            || trimmed.Contains('\n', StringComparison.Ordinal)
            || trimmed.Contains('\r', StringComparison.Ordinal))
        {
            return false;
        }

        char first = trimmed[0];
        if (first is '{' or '[' or '`')
        {
            return false;
        }

        foreach (string prefix in DisallowedSentenceStarts)
        {
            if (trimmed.StartsWith(prefix, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return ContainsLetter(trimmed);
    }

    private static bool IsPromiseLines(string reply)
    {
        if (ContainsDisallowedControl(reply) || reply.Contains("```", StringComparison.Ordinal))
        {
            return false;
        }

        string[] lines = reply.ReplaceLineEndings("\n").Split('\n');
        bool seenClause = false;
        int openBrackets = 0;
        bool continuesNextLine = false;

        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (TryGetClauseBody(line, out string clauseBody))
            {
                if (openBrackets != 0 || continuesNextLine || clauseBody.Length == 0)
                {
                    return false;
                }

                seenClause = true;
                if (!TryUpdateBracketDepth(clauseBody, ref openBrackets))
                {
                    return false;
                }

                continuesNextLine = EndsWithContinuation(clauseBody);
                continue;
            }

            bool allowsElseContinuation = seenClause
                && openBrackets == 0
                && (line.Equals("else", StringComparison.Ordinal)
                    || line.StartsWith("else ", StringComparison.Ordinal)
                    || line.StartsWith("else{", StringComparison.Ordinal));

            if (!seenClause || (openBrackets == 0 && !continuesNextLine && !allowsElseContinuation))
            {
                return false;
            }

            if (!TryUpdateBracketDepth(line, ref openBrackets))
            {
                return false;
            }

            continuesNextLine = EndsWithContinuation(line);
        }

        return seenClause && openBrackets == 0 && !continuesNextLine;
    }

    private static bool TryGetClauseBody(string line, out string body)
    {
        if (StartsWithKeyword(line, "requires"))
        {
            body = line["requires".Length..].Trim();
            return true;
        }

        if (StartsWithKeyword(line, "ensures"))
        {
            body = line["ensures".Length..].Trim();
            return true;
        }

        body = string.Empty;
        return false;
    }

    private static bool StartsWithKeyword(string line, string keyword) =>
        line.StartsWith(keyword, StringComparison.Ordinal)
        && (line.Length == keyword.Length || char.IsWhiteSpace(line[keyword.Length]));

    private static bool TryUpdateBracketDepth(string text, ref int depth)
    {
        bool inQuotes = false;
        bool escaped = false;
        foreach (char c in text)
        {
            if (inQuotes)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (c == '\\')
                {
                    escaped = true;
                }
                else if (c == '"')
                {
                    inQuotes = false;
                }

                continue;
            }

            if (c == '"')
            {
                inQuotes = true;
            }
            else if (c is '(' or '[' or '{')
            {
                depth++;
            }
            else if (c is ')' or ']' or '}')
            {
                depth--;
                if (depth < 0)
                {
                    return false;
                }
            }
        }

        return !inQuotes;
    }

    private static bool EndsWithContinuation(string text)
    {
        foreach (string ending in ContinuationEndings)
        {
            if (text.EndsWith(ending, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsAnswerSeparator(char c) =>
        char.IsWhiteSpace(c) || c is ':' or ',' or '.' or ';' or '-' or '\u2014' or '\u2013';

    private static bool ContainsLetter(string text)
    {
        foreach (char c in text)
        {
            if (char.IsLetter(c))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsDisallowedControl(string text)
    {
        foreach (char c in text)
        {
            if (char.IsControl(c) && c is not '\n' and not '\r' and not '\t')
            {
                return true;
            }
        }

        return false;
    }
}
