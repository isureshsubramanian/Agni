namespace Agni.Diagnostics;

public sealed record DiagnosticCodeInfo(string Code, string Title, string Explanation);

public static class DiagnosticCodes
{
    public static readonly DiagnosticCodeInfo NoPackagesAllowed = new(
        "AGNI0001",
        "No packages allowed",
        "The Agni compiler is built only from what ships inside the .NET SDK. A project referenced a NuGet "
        + "package, which is not allowed in product code or test code. Remove the package reference.");

    public static readonly DiagnosticCodeInfo UnknownCharacter = new(
        "AGNI1001",
        "Unknown character",
        "This character is not part of any Agni word, number or symbol. Outside text and comments, Agni uses only "
        + "plain English letters, digits, spaces and its own symbols. Delete the character, or put it inside a text "
        + "in double quotes.");

    public static readonly DiagnosticCodeInfo SemicolonNotUsed = new(
        "AGNI1002",
        "Semicolons are not used",
        "In Agni a statement ends at the end of its line, so no semicolon is needed. Delete the semicolon. "
        + "To put two statements on separate lines, start a new line.");

    public static readonly DiagnosticCodeInfo TextNotClosed = new(
        "AGNI1003",
        "Text not closed",
        "A text started with a double quote but the line ended before the closing double quote. A text must "
        + "end on the line where it starts. Add the closing double quote.");

    public static readonly DiagnosticCodeInfo UnknownEscape = new(
        "AGNI1004",
        "Unknown escape in text",
        "Inside a text, a backslash starts an escape. The escapes are \\\" for a double quote, \\\\ for a backslash, "
        + "\\n for a new line, \\t for a tab, \\{ for an opening brace and \\u{...} for any character by its number. "
        + "Use one of these, or write \\\\ to keep the backslash itself.");

    public static readonly DiagnosticCodeInfo BadCharacterEscape = new(
        "AGNI1005",
        "Bad character number in text",
        "The escape \\u{...} inserts one character by its Unicode number, written as one to six hexadecimal digits "
        + "between braces, for example \\u{1F600}. The number must name a real character: at most 10FFFF, and not "
        + "in the range D800 to DFFF.");

    public static readonly DiagnosticCodeInfo TextInsertNotClosed = new(
        "AGNI1006",
        "Inserted value not closed",
        "Inside a text, { starts a value to insert, such as \"total {cents}\". The line ended before the closing }. "
        + "Close the inserted value with } and the text with a double quote, or write \\{ for a plain brace.");

    public static readonly DiagnosticCodeInfo WholeNumberTooBig = new(
        "AGNI1007",
        "Whole number too big",
        "A whole number (Int) is 64 bits. The largest is 9223372036854775807 and the smallest is "
        + "-9223372036854775808. Use a smaller number.");

    public static readonly DiagnosticCodeInfo DecimalNumberTooBig = new(
        "AGNI1008",
        "Decimal number too big",
        "This Float is larger than the largest 64-bit Float, about 1.8e308, so it cannot be stored. Use a smaller number.");

    public static readonly DiagnosticCodeInfo MalformedNumber = new(
        "AGNI1009",
        "Number written wrongly",
        "Agni writes numbers as 42, 1_000_000, 0xFF, 0b1010, 3.14, 1.5e3 or 1.5e-3. A number may not be "
        + "followed directly by letters, hexadecimal numbers start with 0x, binary numbers with 0b, and an exponent "
        + "is written with a small e after a decimal point, as in 1.0e3.");

    public static readonly DiagnosticCodeInfo MisplacedUnderscore = new(
        "AGNI1010",
        "Misplaced underscore in a number",
        "An underscore in a number only groups digits, so it must stand between two digits, as in 1_000_000. "
        + "Remove underscores at the start or end, next to a point or prefix, or doubled.");

    public static readonly DiagnosticCodeInfo UnexpectedToken = new(
        "AGNI1101",
        "Unexpected word or symbol",
        "The parser found a word or symbol that does not fit here, so it skipped it and carried on. "
        + "Remove it, or check the line for a typing slip.");

    public static readonly DiagnosticCodeInfo MissingToken = new(
        "AGNI1102",
        "Something is missing",
        "A word, name or symbol that the line needs is not there, for example the ':' between a parameter "
        + "and its type. The parser carried on as if it were there. Add it.");

    public static readonly DiagnosticCodeInfo MissingClosingBracket = new(
        "AGNI1103",
        "Missing closing bracket",
        "A '(', '[' or '{' was opened but never closed. Every opening bracket needs its closing partner. "
        + "A missing ')' or ']' can be added automatically; for a missing '}', check where the block should end.");

    public static readonly DiagnosticCodeInfo ExpectedExpression = new(
        "AGNI1104",
        "A value is missing",
        "The parser expected a value here, such as a number, a name, a call or a text in quotes, "
        + "but found something else or the end of the line.");

    public static readonly DiagnosticCodeInfo ExpectedStatement = new(
        "AGNI1105",
        "Not a statement",
        "A line inside a block must start like a statement: let, var, return, if, while, for, assert, a call, "
        + "or a change such as 'count += 1'. The parser skipped the rest of this line.");

    public static readonly DiagnosticCodeInfo ExpectedItem = new(
        "AGNI1106",
        "Not a declaration",
        "At the top level of a file only 'use' lines and declarations such as 'fn' and 'test' may appear. "
        + "Statements belong inside a function's braces. The parser skipped the rest of this line.");

    public static readonly DiagnosticCodeInfo ComparisonsDoNotChain = new(
        "AGNI1107",
        "Comparisons do not chain",
        "In Agni a comparison such as 'a < b < c' is not allowed, because it is easy to misread. "
        + "Write the two comparisons separately and join them with 'and': 'a < b and b < c'.");

    public static readonly DiagnosticCodeInfo NotYetSupported = new(
        "AGNI1108",
        "Not yet supported in this version",
        "This part of the language is designed but is not built in this version of the compiler yet. "
        + "The parser kept the text unchanged and carried on with the rest of the file.");

    public static readonly DiagnosticCodeInfo NestingTooDeep = new(
        "AGNI1109",
        "Nested too deeply",
        "Brackets, blocks or operators are nested more deeply than the compiler can follow. "
        + "Split the expression or block into smaller parts, for example with 'let' or a helper function.");

    public static readonly DiagnosticCodeInfo ExpectedEndOfLine = new(
        "AGNI1110",
        "One statement per line",
        "A statement ends at the end of its line, and there are no semicolons. "
        + "Something else starts on the same line after a complete statement. Move it to a line of its own.");

    public static readonly DiagnosticCodeInfo RangesDoNotChain = new(
        "AGNI1111",
        "Ranges do not chain",
        "A range is written 'a..b' with exactly two ends. 'a..b..c' is not allowed.");

    public static readonly DiagnosticCodeInfo ExpectedType = new(
        "AGNI1112",
        "A type is missing",
        "The parser expected a type here, such as Int, Text or List<Int>.");

    public static readonly DiagnosticCodeInfo UseLineAfterDeclaration = new(
        "AGNI1113",
        "'use' lines come first",
        "All 'use' lines of a file come before its first declaration. Move this line to the top of the file.");

    public static readonly DiagnosticCodeInfo CannotAssign = new(
        "AGNI1114",
        "This cannot be changed with '='",
        "The left side of '=', '+=', '-=', '*=', '/=' or '%=' must be a name, a field such as 'order.total', "
        + "or an element such as 'prices[i]'. Something else is on the left side here.");

    public static readonly DiagnosticCodeInfo PubNotAllowed = new(
        "AGNI1115",
        "'pub' does not apply here",
        "'pub' makes a declaration visible to other files. It does not apply to this kind of declaration. "
        + "Remove 'pub'.");

    public static IReadOnlyList<DiagnosticCodeInfo> All { get; } =
    [
        NoPackagesAllowed,
        UnknownCharacter,
        SemicolonNotUsed,
        TextNotClosed,
        UnknownEscape,
        BadCharacterEscape,
        TextInsertNotClosed,
        WholeNumberTooBig,
        DecimalNumberTooBig,
        MalformedNumber,
        MisplacedUnderscore,
        UnexpectedToken,
        MissingToken,
        MissingClosingBracket,
        ExpectedExpression,
        ExpectedStatement,
        ExpectedItem,
        ComparisonsDoNotChain,
        NotYetSupported,
        NestingTooDeep,
        ExpectedEndOfLine,
        RangesDoNotChain,
        ExpectedType,
        UseLineAfterDeclaration,
        CannotAssign,
        PubNotAllowed,
    ];

    public static DiagnosticCodeInfo? Find(string code)
    {
        foreach (DiagnosticCodeInfo info in All)
        {
            if (string.Equals(info.Code, code, StringComparison.Ordinal))
            {
                return info;
            }
        }

        return null;
    }

    public static bool IsWellFormed(string? code) =>
        code is { Length: 8 }
        && code.StartsWith("AGNI", StringComparison.Ordinal)
        && code.AsSpan(4).IndexOfAnyExceptInRange('0', '9') < 0;

    public static IReadOnlyList<string> Check(IReadOnlyList<DiagnosticCodeInfo> codes)
    {
        ArgumentNullException.ThrowIfNull(codes);
        var problems = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? previous = null;
        foreach (DiagnosticCodeInfo info in codes)
        {
            if (!IsWellFormed(info.Code))
            {
                problems.Add($"'{info.Code}' is not a code; codes are AGNI followed by four digits.");
            }

            if (!seen.Add(info.Code))
            {
                problems.Add($"{info.Code} is listed more than once.");
            }

            if (string.IsNullOrWhiteSpace(info.Title))
            {
                problems.Add($"{info.Code} has no title.");
            }

            if (string.IsNullOrWhiteSpace(info.Explanation))
            {
                problems.Add($"{info.Code} has no explanation.");
            }

            if (previous is not null && string.CompareOrdinal(previous, info.Code) > 0)
            {
                problems.Add($"{info.Code} comes after {previous}; keep the list in code order.");
            }

            previous = info.Code;
        }

        return problems;
    }
}
