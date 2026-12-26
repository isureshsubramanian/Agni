namespace Agni.Runtime;

public sealed class WebAccountsText
{
    public const string MethodName = "Accounts";

    public const string FirstLine = "agni-accounts 1";

    public const string Postgres = "postgresql";

    public const string SqlServer = "sqlserver";

    public const string Sqlite = "sqlite";

    private const string OpenWord = "open";

    private const string InvitedWord = "invited";

    private const int LineCount = 6;

    public WebAccountsText(string manager, IReadOnlyList<string> roles, bool openSignUp, string database, string messageFunction)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manager);
        ArgumentNullException.ThrowIfNull(roles);
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(messageFunction);
        if (!roles.Contains(manager, StringComparer.Ordinal) || roles.Any(static role => !IsRoleName(role)))
        {
            throw new ArgumentException("The roles are plain names and hold the manager.", nameof(roles));
        }

        Manager = manager;
        Roles = [.. roles];
        OpenSignUp = openSignUp;
        Database = database;
        MessageFunction = messageFunction;
    }

    public string Manager { get; }

    public IReadOnlyList<string> Roles { get; }

    public bool OpenSignUp { get; }

    public string Database { get; }

    public string MessageFunction { get; }

    public static bool IsRoleName(string? role) =>
        role is { Length: > 0 and <= 100 } && char.IsAsciiLetterUpper(role[0]) && role.All(static letter => char.IsAsciiLetterOrDigit(letter) || letter == '_');

    public string Write() =>
        string.Join('\n', FirstLine, Manager, string.Join(',', Roles), OpenSignUp ? OpenWord : InvitedWord, Database, MessageFunction) + "\n";

    public static WebAccountsText Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string[] lines = text.Split('\n');
        if (lines.Length != LineCount + 1 || lines[0] != FirstLine || lines[^1].Length != 0 || lines[3] is not (OpenWord or InvitedWord))
        {
            throw new FormatException("This is not an accounts description written by this version of Agni.");
        }

        return new WebAccountsText(lines[1], lines[2].Split(','), lines[3] == OpenWord, lines[4], lines[5]);
    }
}
