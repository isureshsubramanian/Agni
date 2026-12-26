using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal static partial class TableRules
{
    private static readonly string[] PersonWords = ["owner", "customer", "user", "person", "account", "member"];

    internal static bool NamesPerson(string column) => PersonWords.Any(word => column.Contains(word, StringComparison.OrdinalIgnoreCase));

    private static void CheckCommands(CheckedFile[] files, TableCommand[] commands, CheckedTableLine[] lines, TableRoute[] routes, Dictionary<CheckedFile, List<Diagnostic>> found)
    {
        if (routes.Length == 0)
        {
            foreach (TableCommand command in commands.Where(static command => command.HasOwner))
            {
                ReportOwner(command, found, "this program has no routes, so nobody ever asks");
            }

            return;
        }

        DatabaseSettings? settings = files.Select(static file => file.DatabaseSettings).FirstOrDefault(static settings => settings is not null);
        OwnerDatabaseStructure? structure = settings?.Description is { } description && description.Engine == settings.Engine ? description.Structure : null;
        OwnerRule[] rules = [.. lines.Select(Rule)];
        bool linesFit = structure is null || settings is not { IsDescribing: false } || CheckLinesAgainst(files, lines, structure, found);

        bool structureReported = false;
        bool broken = files.Any(static file => file.HasErrors);
        var undeclared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var encoded = new Dictionary<CheckedFile, Dictionary<SyntaxNode, string>>(ReferenceEqualityComparer.Instance);
        foreach (CheckedFile file in files)
        {
            encoded[file] = new Dictionary<SyntaxNode, string>(ReferenceEqualityComparer.Instance);
        }

        foreach (TableCommand command in commands)
        {
            bool plain = command.Outside && !command.HasOwner;
            encoded[command.File][command.Call] = TableCommandText.Encode(command, plain, []);
            if (command.HasOwner && command.Routes.Count == 0 && (command.Outside || !broken))
            {
                ReportOwner(command, found, command.Outside
                    ? "only main or a test reaches this command, and there nobody is asking"
                    : "no route reaches this command, or Agni cannot follow how one does");
                continue;
            }

            if (command.HasOwner && command.Routes.FirstOrDefault(static route => route.IsOpen) is { } open)
            {
                found[command.File].Add(Error(TableLineCodes.OwnerOnOpenRoute, command.File, OwnerSpan(command),
                    $"$owner is the person who is asking, but the route {open.Shown} is open to {open.OpenTo}, where nobody signs in. Let only signed-in people call it, as in 'access signed_in' or 'access Staff', or leave $owner out and read only shared tables there.",
                    [new RelatedLocation(new SourceLocation(open.File.Tree.File, open.Route.Span), "the route is here")]));
                continue;
            }

            if (command.Routes.Count == 0 || settings is null || settings.IsDescribing)
            {
                continue;
            }

            if (command.Database.Kind != DatabaseCallKind.ChangeMany && command.Database.Values.FirstOrDefault(value => command.File.TypeOf(value).Kind == TypeKind.List) is { } list)
            {
                found[command.File].Add(Error(TableLineCodes.RouteCommandListValue, command.File, list.Span,
                    $"The route {command.Routes[0].Shown} reaches this command, and Agni checks it for the person who is asking; a list value for 'in ($1)' cannot be checked so yet. Give single values here, or move the command to a function no route reaches."));
                continue;
            }

            if (structure is null)
            {
                if (!structureReported)
                {
                    structureReported = true;
                    found[command.File].Add(Error(TableLineCodes.DatabaseTablesMissing, command.File, command.Sql.Span,
                        $"This program has routes that reach database commands, but {DatabaseDescription.FileName} holds no tables and keys yet, so Agni cannot check who may see which rows. Run 'agni database check' with the main file of this program; it saves them."));
                }

                continue;
            }

            if (linesFit && CheckTables(command, structure, settings.Engine, rules, undeclared, found))
            {
                CheckRoutes(command, structure, settings.Engine, rules, plain, encoded, found);
            }
        }

        foreach (CheckedFile file in files)
        {
            file.RouteCommands = encoded[file];
        }
    }

    private static bool CheckTables(TableCommand command, OwnerDatabaseStructure structure, DatabaseEngine engine, OwnerRule[] rules, HashSet<string> undeclared, Dictionary<CheckedFile, List<Diagnostic>> found)
    {
        bool fine = true;
        foreach (string table in OwnerSqlTables.Used(command.Text.Written, engine, structure))
        {
            if (rules.Any(rule => string.Equals(rule.Table, table, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            fine = false;
            if (!undeclared.Add(table))
            {
                continue;
            }

            TableRoute route = command.Routes[0];
            string others = command.Routes.Count == 1 ? string.Empty : $" and {command.Routes.Count - 1} more route{(command.Routes.Count == 2 ? string.Empty : "s")}";
            OwnerTable? saved = Saved(structure, table);
            if (saved is { View: true })
            {
                found[command.File].Add(Error(DiagnosticCodes.OwnerSqlStructure, command.File, command.Sql.Span,
                    $"The route {route.Shown}{others} reaches the view {table}. Agni cannot tell whose rows a view shows, so use the base tables in place of the view. A partition, or a table that inherits from another, counts as a view here: use the whole table."));
                continue;
            }

            found[command.File].Add(Error(TableLineCodes.TableNotDeclared, command.File, command.Sql.Span,
                $"The route {route.Shown}{others} reaches the table {table}, but no line in the program says who may see its rows. Write one of these two lines at the top level of a file of the program:\n    {Advice(table, saved, structure, engine, rules, out string meaning)}\n    shared \"{table}\"\n{meaning} With shared, every caller of the route reaches every row, so choose it only for rows that belong to nobody.",
                [new RelatedLocation(new SourceLocation(route.File.Tree.File, route.Route.Span), "the route is here")]));
        }

        return fine;
    }

    private static string Advice(string table, OwnerTable? saved, OwnerDatabaseStructure structure, DatabaseEngine engine, OwnerRule[] rules, out string meaning)
    {
        foreach (OwnerForeignKey key in structure.ForeignKeys.Where(key => Same(key.Table, table) && key.Columns.Count == 1))
        {
            OwnerRule? parent = rules.FirstOrDefault(rule => Same(rule.Table, key.Parent));
            if (parent is ThroughTable || parent is OwnedTable owned && !Same(owned.Column, key.ParentColumns[0]))
            {
                meaning = $"With owned, a row of {table} belongs to the owner of its row of {parent.Table}.";
                return $"owned \"{table}.{key.Columns[0]}\" through \"{key.Parent}.{key.ParentColumns[0]}\"";
            }
        }

        string? column = saved?.Fields.Where(field => OwnerColumnTypes.Read(engine, field.Type) == "Int").Select(static field => field.Name)
            .FirstOrDefault(NamesPerson);
        meaning = column is null
            ? $"With owned, each person reaches only the rows whose column holds their own number; no column of {table} looks like one, so name it in place of owner_id."
            : $"With owned, each person reaches only the rows whose {column} is their own number; name another column if {column} is not the number of a person.";
        return $"owned \"{table}.{column ?? "owner_id"}\"";
    }

    private static void CheckRoutes(TableCommand command, OwnerDatabaseStructure structure, DatabaseEngine engine, OwnerRule[] rules, bool plain,
        Dictionary<CheckedFile, Dictionary<SyntaxNode, string>> encoded, Dictionary<CheckedFile, List<Diagnostic>> found)
    {
        var location = new SourceLocation(command.File.Tree.File, command.Sql.Span);
        var variants = new List<(TableRoute Route, OwnerSqlResult Result)>();
        var problems = new Dictionary<(string Code, string Message), List<TableRoute>>();
        var checkedFor = new Dictionary<string, OwnerSqlResult>(StringComparer.Ordinal);
        foreach (TableRoute route in command.Routes.DistinctBy(static route => route.Shape))
        {
            if (!checkedFor.TryGetValue(route.AccessKey, out OwnerSqlResult? result))
            {
                checkedFor[route.AccessKey] = result = OwnerSql.Check(command.Text.Written, engine, structure, rules, route.Access, location);
            }

            if (result.Sql is not null)
            {
                variants.Add((route, result));
                continue;
            }

            foreach (Diagnostic diagnostic in result.Diagnostics)
            {
                if (!problems.TryGetValue((diagnostic.Code, diagnostic.Message), out List<TableRoute>? list))
                {
                    problems[(diagnostic.Code, diagnostic.Message)] = list = [];
                }

                list.Add(route);
            }
        }

        foreach (((string code, string message), List<TableRoute> list) in problems)
        {
            TableRoute first = list[0];
            string which = list.Count == 1 ? $"the route {first.Shown}" : $"the routes {string.Join(", ", list.Select(static route => route.Shown))}";
            found[command.File].Add(new Diagnostic(code, Severity.Error,
                $"{message.TrimEnd('.')}. This is needed for {which}, which {(list.Count == 1 ? "reaches" : "reach")} this command; {AccessWords(first)}.",
                location,
                [.. list.Take(3).Select(route => new RelatedLocation(new SourceLocation(route.File.Tree.File, route.Route.Span), "a route that reaches the command"))]));
        }

        if (problems.Count == 0)
        {
            encoded[command.File][command.Call] = TableCommandText.Encode(command, plain, variants);
        }
    }

    private static string AccessWords(TableRoute route) => route.IsOpen
        ? $"the route is open to {route.OpenTo}, so it reaches owned rows of nobody; let only signed-in people call it, or read only shared tables there"
        : "only rows of the person who is asking may be reached there, unless the owned line names every role of the route after 'also'";

    private static bool CheckLinesAgainst(CheckedFile[] files, CheckedTableLine[] lines, OwnerDatabaseStructure structure, Dictionary<CheckedFile, List<Diagnostic>> found)
    {
        bool fine = true;
        foreach (CheckedFile file in files)
        {
            foreach (CheckedTableLine line in file.TableLines.Where(line => lines.Contains(line)))
            {
                if ((Misfit(line, structure) ?? Unowned(line, lines) ?? Hanging(line, lines, structure)) is { } problem)
                {
                    fine = false;
                    found[file].Add(Error(TableLineCodes.TableLineNotInStructure, file, line.Span,
                        $"This line does not fit the tables saved in {DatabaseDescription.FileName}: {problem} Correct the line, or run 'agni database check' again when the database has changed."));
                }
            }
        }

        return fine;
    }

    private static string? Misfit(CheckedTableLine line, OwnerDatabaseStructure structure)
    {
        OwnerTable? table = Saved(structure, line.Table);
        if (table is null)
        {
            return $"there is no table {line.Table}.";
        }

        if (table.View)
        {
            return $"{table.Name} is a view, and Agni cannot tell whose rows a view shows. Name its base tables in place of the view. A partition, or a table that inherits from another, counts as a view here: name the whole table.";
        }

        if (line.Column is { } column && !table.Columns.Any(saved => Same(saved, column)))
        {
            return $"{table.Name} has no column {column}; its columns are {string.Join(", ", table.Columns)}.";
        }

        if (line.Kind != TableLineKind.Through)
        {
            return null;
        }

        OwnerTable? parent = Saved(structure, line.Parent!);
        if (parent is null || parent.View)
        {
            return $"there is no table {line.Parent} to own the rows of {table.Name}.";
        }

        if (!parent.Columns.Any(saved => Same(saved, line.ParentColumn!)))
        {
            return $"{parent.Name} has no column {line.ParentColumn}; its columns are {string.Join(", ", parent.Columns)}.";
        }

        bool linked = structure.ForeignKeys.Any(key => Same(key.Table, table.Name) && Same(key.Parent, parent.Name)
            && key.Columns.Count == 1 && Same(key.Columns[0], line.Column!) && key.ParentColumns.Count == 1 && Same(key.ParentColumns[0], line.ParentColumn!));
        return linked ? null : $"there is no foreign key from {table.Name}.{line.Column} to {parent.Name}.{line.ParentColumn}, so the database does not keep each row tied to its parent. Ask the database owner to add one.";
    }

    private static string? Hanging(CheckedTableLine line, CheckedTableLine[] lines, OwnerDatabaseStructure structure)
    {
        if (line.Kind != TableLineKind.Owned)
        {
            return null;
        }

        foreach (OwnerForeignKey key in structure.ForeignKeys.Where(key => Same(key.Table, line.Table) && !Same(key.Parent, line.Table)
            && key.Columns.Count == 1 && Same(key.Columns[0], line.Column!)))
        {
            CheckedTableLine? parent = lines.FirstOrDefault(other => Same(other.Table, key.Parent));
            if (parent is { Kind: TableLineKind.Through } || parent is { Kind: TableLineKind.Owned } && !Same(parent.Column!, key.ParentColumns[0]))
            {
                return $"{line.Table}.{line.Column} holds the number of a row of {parent.Table}, not a person, so somebody would reach the rows of others. Write owned \"{line.Table}.{line.Column}\" through \"{parent.Table}.{key.ParentColumns[0]}\".";
            }
        }

        return null;
    }

    private static string? Unowned(CheckedTableLine line, CheckedTableLine[] lines)
    {
        CheckedTableLine current = line;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { line.Table };
        while (current.Kind == TableLineKind.Through)
        {
            CheckedTableLine? parent = lines.FirstOrDefault(other => Same(other.Table, current.Parent!));
            if (parent is null)
            {
                return $"{current.Parent} has no owned line, so nobody owns the rows of {line.Table}. Write owned \"{current.Parent}.<owner column>\" for it.";
            }

            if (parent.Kind == TableLineKind.Shared)
            {
                return $"{parent.Table} is shared, so nobody owns the rows of {line.Table} through it. Make {parent.Table} owned, or make {line.Table} shared as well.";
            }

            if (!seen.Add(parent.Table))
            {
                return $"the through lines of {line.Table} come back to {parent.Table}, so they never reach an owner. End them at an owned table.";
            }

            current = parent;
        }

        return null;
    }

    private static OwnerTable? Saved(OwnerDatabaseStructure structure, string name) =>
        structure.Tables.FirstOrDefault(table => Same(table.Name, name));

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static OwnerRule Rule(CheckedTableLine line) => line.Kind switch
    {
        TableLineKind.Shared => new SharedTable(line.Table),
        TableLineKind.Through => new ThroughTable(line.Table, line.Column!, line.Parent!, line.ParentColumn!),
        _ => new OwnedTable(line.Table, line.Column!,
            [.. line.Read.Concat(line.Change).Select(static role => role.Name).Distinct(StringComparer.Ordinal)],
            [.. line.Change.Select(static role => role.Name)]),
    };
}
