namespace Agni.Diagnostics;

public static class TableLineCodes
{
    public static readonly DiagnosticCodeInfo TableLineWrong = new(
        "AGNI3863", "Owned or shared line not understood",
        "Write 'owned \"table.column\"', optionally followed by 'also read Role' and 'also change Role', or 'owned \"table.column\" through \"parent.column\"', or 'shared \"table\"'.");

    public static readonly DiagnosticCodeInfo TableLineOutsideWebProgram = new(
        "AGNI3864", "Owned or shared line outside a web program",
        "Owned and shared lines stand at the top level of a program whose agni.toml has a [web] part, not in a library or a proof file.");

    public static readonly DiagnosticCodeInfo TableDeclaredTwice = new(
        "AGNI3865", "Table declared twice",
        "Each table has one owned or shared line in the whole program. Remove one of the two lines.");

    public static readonly DiagnosticCodeInfo TableLineRoleWrong = new(
        "AGNI3866", "Role in an owned line is not a role",
        "After 'also read' and 'also change' stand roles: cases without fields of the choice that the route lines use for roles.");

    public static readonly DiagnosticCodeInfo TableNotDeclared = new(
        "AGNI3867", "Table reached by a route has no owned or shared line",
        "Write 'owned \"table.column\"' when each row belongs to one person, or 'shared \"table\"' when every caller of the route may see every row.");

    public static readonly DiagnosticCodeInfo OwnerOutsideRoutes = new(
        "AGNI3868", "$owner where no signed-in route reaches it",
        "Use $owner only in commands that routes reach, and that main, tests and code Agni cannot follow do not reach.");

    public static readonly DiagnosticCodeInfo OwnerOnOpenRoute = new(
        "AGNI3869", "$owner on a route open to everyone or to a key",
        "A route open to public or to a key has no person who asks. Use $owner only in routes for signed_in or roles.");

    public static readonly DiagnosticCodeInfo DatabaseTablesMissing = new(
        "AGNI3870", "Saved database structure has no tables",
        "Run 'agni database check' with the main file of the program; it saves the tables and keys in agni.database.json.");

    public static readonly DiagnosticCodeInfo TableLineNotInStructure = new(
        "AGNI3871", "Owned or shared line does not fit the saved database structure",
        "Name a saved table and column, use a whole-number owner column, and add the foreign key a through line needs. Then run 'agni database check' again.");

    public static readonly DiagnosticCodeInfo RouteCommandListValue = new(
        "AGNI3872", "List value in a command that a route reaches",
        "Give single values to commands that routes reach, or read the rows one by one.");
}
