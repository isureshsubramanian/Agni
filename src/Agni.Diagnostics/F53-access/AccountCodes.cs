namespace Agni.Diagnostics;

public static class AccountCodes
{
    public static readonly DiagnosticCodeInfo UserHasWrong = new(
        "AGNI3940", "'user.has' not given a role",
        "'user.has(Staff)' asks whether the signed-in person has a role. Write one role, a case without fields of the choice the route lines use, directly in the brackets.");

    public static readonly DiagnosticCodeInfo AccountValueMade = new(
        "AGNI3950", "User or AccountMessage made by hand",
        "Only the login makes a User, the signed-in person, and an AccountMessage, which it gives to the function below 'on account_message'. A test may write them by hand.");

    public static readonly DiagnosticCodeInfo AccountsLineWrong = new(
        "AGNI3990", "Accounts line not understood",
        "Write 'accounts access Manager sign_up invited' or 'accounts access Manager sign_up open' at the top level of a file, at the start of a line.");

    public static readonly DiagnosticCodeInfo AccountsLineOutsideWeb = new(
        "AGNI3991", "Accounts line outside a web program",
        "The accounts line switches on signing in for a program whose agni.toml has a [web] part. Add [web], or remove the line; a library and a proof file have none.");

    public static readonly DiagnosticCodeInfo AccountsLineTwice = new(
        "AGNI3992", "Accounts line written twice",
        "A program has at most one accounts line. Remove one of the two.");

    public static readonly DiagnosticCodeInfo AccountsRoleWrong = new(
        "AGNI3993", "Manager of the accounts line is not a role",
        "After 'accounts access' stands the role that manages people: a case without fields of the choice the route lines use for roles.");

    public static readonly DiagnosticCodeInfo AccountsLineMissing = new(
        "AGNI3994", "Route for people or keys without an accounts line",
        "A route for signed_in, for a role, for a key, or with 'needs' needs people who can sign in; a manager among them makes the keys. Add 'accounts access Manager sign_up invited' at the top level of a file.");

    public static readonly DiagnosticCodeInfo AccountsNeedDatabase = new(
        "AGNI3995", "Accounts without a database",
        "The people, sessions and codes of the accounts line are kept in the program's database. Call serve(db) or serve(db, settings) in main.");

    public static readonly DiagnosticCodeInfo DeviceNotYet = new(
        "AGNI3996", "'needs device' is not available yet",
        "Security devices (passkeys) come later. Remove 'needs device'; 'needs fresh' asks for the password and the phone code again.");

    public static readonly DiagnosticCodeInfo UserOnOpenRoute = new(
        "AGNI3997", "User on a route without a signed-in person",
        "A 'user: User' parameter is the signed-in person. Routes open to public or to a key have none: let only signed-in people call the route, or remove the parameter.");

    public static readonly DiagnosticCodeInfo AccountMessageMissing = new(
        "AGNI3998", "Accounts line without a message function",
        "Invitations, reset codes and warnings are sent by the program. Write 'on account_message' directly above one async function that takes 'message: AccountMessage' and gives back Result<Nothing, E>.");

    public static readonly DiagnosticCodeInfo AccountMessageWrong = new(
        "AGNI3999", "Message function not right",
        "Write 'on account_message' directly above one async function of a web program with an accounts line. It takes 'message: AccountMessage' and, if needed, the settings record or the Database, and gives back Result<Nothing, E>.");

    public static IReadOnlyList<DiagnosticCodeInfo> First { get; } = [UserHasWrong, AccountValueMade];

    public static IReadOnlyList<DiagnosticCodeInfo> Second { get; } =
    [
        AccountsLineWrong, AccountsLineOutsideWeb, AccountsLineTwice, AccountsRoleWrong, AccountsLineMissing,
        AccountsNeedDatabase, DeviceNotYet, UserOnOpenRoute, AccountMessageMissing, AccountMessageWrong,
    ];
}
