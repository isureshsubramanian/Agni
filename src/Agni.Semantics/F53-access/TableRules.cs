using Agni.Diagnostics;
using WebAccessKind = Agni.Runtime.WebAccessKind;
using Agni.Syntax;

namespace Agni.Semantics;

internal static partial class TableRules
{
    private const string Example = "get \"/orders/{id}\" access signed_in\n    fn order(id: Int, db: Database) -> ...\n        ... sql\"select id, quantity from orders where id = $1 and customer_id = $owner\", id ...";

    internal static void Check(IReadOnlyList<CheckedFile> files, bool isWebProgram, Dictionary<CheckedFile, List<Diagnostic>> found)
    {
        CheckedFile[] running = [.. files.Where(static file => !ProofCode.IsProofFile(file.Tree.File.Path))];
        foreach (CheckedFile file in files.Where(file => !isWebProgram || ProofCode.IsProofFile(file.Tree.File.Path)))
        {
            bool proof = ProofCode.IsProofFile(file.Tree.File.Path);
            foreach (TableLineSyntax line in TableLineSyntax.In(file.Tree.Root))
            {
                found[file].Add(Error(TableLineCodes.TableLineOutsideWebProgram, file, line.Word.Span,
                    proof ? "A proof file is never part of the running program, so this line would guard nothing. Move it to an ordinary .agni file of the program."
                        : "Owned and shared lines say who may see the rows a route reaches, so they stand only in a program whose agni.toml has a [web] part; this one has none, or it is a library."));
            }
        }

        TableCommand[] commands = [.. running.SelectMany(Commands)];
        if (!isWebProgram)
        {
            foreach (TableCommand command in commands.Where(static command => command.HasOwner))
            {
                ReportOwner(command, found, "this program has no routes, so nobody ever asks");
            }

            return;
        }

        CheckedTableLine[] lines = [.. CheckLines(running, found)];
        TableRoute[] routes = [.. running.SelectMany(static file => file.Routes.Concat(file.AccountMessage is { } message ? [message] : []).Select(route => new TableRoute(file, route)))];
        CheckRoles(running, lines, routes, found);
        CheckFrameworkTables(commands, routes, found);
        if (commands.Length == 0)
        {
            return;
        }

        var reach = new TableReach(running);
        Dictionary<SyntaxNode, List<TableCommand>> inBody = new(ReferenceEqualityComparer.Instance);
        foreach (TableCommand command in commands)
        {
            if (reach.BodyOf(command.File, command.Call) is { } body)
            {
                if (!inBody.TryGetValue(body, out List<TableCommand>? list))
                {
                    inBody[body] = list = [];
                }

                list.Add(command);
            }
        }

        foreach (TableRoute route in routes)
        {
            foreach (SyntaxNode body in reach.From(route.Route.Declaration))
            {
                foreach (TableCommand command in inBody.GetValueOrDefault(body) ?? [])
                {
                    command.Routes.Add(route);
                }
            }
        }

        foreach (SyntaxNode root in running.SelectMany(Outside))
        {
            foreach (SyntaxNode body in reach.From(root))
            {
                foreach (TableCommand command in inBody.GetValueOrDefault(body) ?? [])
                {
                    command.Outside = true;
                }
            }
        }

        CheckCommands(running, commands, lines, routes, found);
    }

    private static void CheckFrameworkTables(TableCommand[] commands, TableRoute[] routes, Dictionary<CheckedFile, List<Diagnostic>> found)
    {
        if (routes.Length == 0)
        {
            return;
        }

        foreach (TableCommand command in commands)
        {
            if (command.Text.FrameworkName is { } name)
            {
                found[command.File].Add(Error(RouteRuleCodes.FrameworkTableUsed, command.File, command.Sql.Span,
                    FrameworkTables.IsFramework(name)
                        ? $"The name {name} starts with {FrameworkTables.Prefix}, and such tables belong to the framework, which keeps logins, sessions and the record of changes there. "
                            + "A command of a program with routes never reads or changes them, also not from main or a test. Give your own table another name."
                        : $"{name} reads tables that the command does not name, so nobody can check that it leaves the {FrameworkTables.Prefix} tables of the framework alone, which keep logins and sessions. "
                            + "A command of a program with routes never uses it. Name the table you read in the command itself."));
            }
        }
    }

    private static IEnumerable<SyntaxNode> Outside(CheckedFile file)
    {
        if (file.Main?.Declaration is { } main)
        {
            yield return main;
        }

        foreach (TestSymbol test in file.Tests)
        {
            if (test.Declaration is { } declaration)
            {
                yield return declaration;
            }
        }
    }

    private static IEnumerable<TableCommand> Commands(CheckedFile file)
    {
        foreach ((SyntaxNode call, DatabaseCall database) in file.DatabaseCalls.OrderBy(static pair => pair.Key.Span.Start))
        {
            if (database.Command is { } text && call.DescendantNodesAndSelf().Skip(1).FirstOrDefault(static node => node.Kind == SyntaxKind.SqlExpression) is { } sql)
            {
                yield return new TableCommand(file, call, database, text, sql);
            }
        }
    }

    private static IEnumerable<CheckedTableLine> CheckLines(CheckedFile[] files, Dictionary<CheckedFile, List<Diagnostic>> found)
    {
        var first = new Dictionary<string, (CheckedFile File, CheckedTableLine Line)>(StringComparer.OrdinalIgnoreCase);
        foreach (CheckedFile file in files)
        {
            foreach (CheckedTableLine line in file.TableLines)
            {
                if (first.TryGetValue(line.Table, out var earlier))
                {
                    found[file].Add(Error(TableLineCodes.TableDeclaredTwice, file, line.Span,
                        $"The table {line.Table} already has the line {earlier.Line.Written}. Each table has one owned or shared line in the whole program; keep one of the two.",
                        [new RelatedLocation(new SourceLocation(earlier.File.Tree.File, earlier.Line.Span), "the other line is here")]));
                    continue;
                }

                first.Add(line.Table, (file, line));
                yield return line;
            }
        }
    }

    private static void CheckRoles(CheckedFile[] files, CheckedTableLine[] lines, TableRoute[] routes, Dictionary<CheckedFile, List<Diagnostic>> found)
    {
        DataTypeSymbol? roles = routes.SelectMany(static route => route.Route.Access).FirstOrDefault(static term => term.Kind == WebAccessKind.Role)?.Case?.Owner;
        DataTypeSymbol? keys = routes.SelectMany(static route => route.Route.Access).FirstOrDefault(static term => term.Kind == WebAccessKind.Key)?.Case?.Owner;
        foreach (CheckedFile file in files)
        {
            foreach (CheckedTableLine line in file.TableLines)
            {
                foreach (CaseSymbol role in line.Read.Concat(line.Change))
                {
                    roles ??= ReferenceEquals(role.Owner, keys) ? null : role.Owner;
                    string? problem = ReferenceEquals(role.Owner, keys)
                        ? $"'{role.Name}' is a key of the routes, not a role. A key is not a person, so it never reads owned rows of everyone; name roles here."
                        : !ReferenceEquals(role.Owner, roles)
                            ? $"'{role.Name}' is a case of {role.Owner.Name}, but the roles of this program are cases of {roles!.Name}. Name a role of {roles.Name}."
                            : null;
                    if (problem is not null)
                    {
                        found[file].Add(Error(TableLineCodes.TableLineRoleWrong, file, line.Span, problem));
                    }
                }
            }
        }
    }

    private static void ReportOwner(TableCommand command, Dictionary<CheckedFile, List<Diagnostic>> found, string reason) =>
        found[command.File].Add(Error(TableLineCodes.OwnerOutsideRoutes, command.File, OwnerSpan(command),
            $"$owner is the person who is asking a route, but {reason}. Use $owner only in a command that routes for signed-in people reach, as in:\n    {Example}"));

    private static TextSpan OwnerSpan(TableCommand command)
    {
        TextSpan whole = command.Sql.Span;
        int at = command.File.Tree.File.Text.IndexOf("$owner", whole.Start, whole.Length, StringComparison.Ordinal);
        return at < 0 ? whole : new TextSpan(at, "$owner".Length);
    }

    private static Diagnostic Error(DiagnosticCodeInfo code, CheckedFile file, TextSpan span, string message, IReadOnlyList<RelatedLocation>? related = null) =>
        new(code.Code, Severity.Error, message, new SourceLocation(file.Tree.File, span), related, null);
}
