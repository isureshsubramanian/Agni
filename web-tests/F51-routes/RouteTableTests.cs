using Agni.Core;
using Agni.Runtime;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.TestRunner;

namespace Agni.Web.Tests.Routes;

using WebRoute = Agni.Runtime.WebRoute;

internal static class RouteTableTests
{
    private static readonly string s_shop = RouteCode.Sample("shop");

    private static readonly string[] s_functions = ["get_item", "find_items", "remove_item", "set_stock", "contact", "start", "new_item_page"];

    [Test]
    private static async Task Core_form_carries_every_route_with_its_inputs(CancellationToken cancellationToken)
    {
        CoreProgram program = await RouteCode.LowerAsync(s_shop, cancellationToken).ConfigureAwait(false);
        Check.SameItems([.. s_functions, "send_account_message"], program.Handlers, "handlers and the account message function");
        Check.Equal(s_functions.Length + 1, program.Routes.Count, "routes and the account message function after them");
        (string Method, string Address, string Inputs, string Access, bool Fresh, bool Device, WebLimits Limits, int Line)[] rows =
        [
            ("GET", "/items/{id}", "id Path id WholeNumber Int 0 -", "Public", false, false, WebLimits.Default, 32),
            ("GET", "/items", "word Query word Text Text 1 - | order Query sort Choice Sort 1 Newest+Cheapest | page Page page Record PageRequest 0 -", "SignedIn", false, false, WebLimits.Default with { Rows = 200 }, 38),
            ("DELETE", "/items/{id}", "id Path id WholeNumber Int 0 -", "Role Role.Manager", true, false, WebLimits.Default, 47),
            ("PUT", "/items/{id}/stock", "id Path id WholeNumber Int 0 - | item Json item Record Item 0 -", "Role Role.Staff | Key Feed.StockFeed", false, false, WebLimits.Default with { Seconds = 60 }, 55),
            ("POST", "/contact", "body Form body Record ContactForm 0 - | language Header Accept-Language Text Text 1 -", "Public", false, false, WebLimits.Default with { PerMinute = 10, BodyBytes = 10_000 }, 62),
            ("GET", "/", string.Empty, "Public", false, false, WebLimits.Default, 68),
            ("GET", "/items/new", string.Empty, "Role Role.Staff | Role Role.Manager", false, false, WebLimits.Default, 74),
        ];
        for (int i = 0; i < rows.Length; i++)
        {
            CoreRoute route = program.Routes[i];
            var row = rows[i];
            string name = s_functions[i];
            Check.Equal(name, route.Function, "function of route " + i);
            Check.Equal(i, route.Shape.Number, "number of " + name);
            Check.Equal(row.Method, route.Shape.Method, "method of " + name);
            Check.Equal(row.Address, route.Shape.Address, "address of " + name);
            Check.Equal(row.Inputs, Inputs(route.Shape), "inputs of " + name);
            Check.Equal(row.Access, string.Join(" | ", route.Shape.Access.Select(static a => a.Kind == WebAccessKind.Public || a.Kind == WebAccessKind.SignedIn ? a.Kind.ToString() : a.Kind + " " + a.Choice + "." + a.Case)), "access of " + name);
            Check.Equal(row.Fresh, route.Shape.NeedsFresh, "fresh of " + name);
            Check.Equal(row.Device, route.Shape.NeedsDevice, "device of " + name);
            Check.Equal(row.Limits, route.Shape.Limits, "limits of " + name);
            Check.Equal(row.Line, s_shop[..route.Span.Start].Count(static c => c == '\n') + 1, "line of " + name);
            Check.Equal(route.Shape.Inputs.Count, route.ParameterTypes.Count, "parameters of " + name);
            Check.True(program.Functions.Single(f => f.Name == name).IsPublic, name + " is public in core form");
        }
    }

    [Test]
    private static async Task Compiled_program_holds_the_same_table_and_keeps_entry_checks(CancellationToken cancellationToken)
    {
        CoreProgram core = await RouteCode.LowerAsync(s_shop, cancellationToken).ConfigureAwait(false);
        using Compiled code = await RouteCode.CompileAsync("shop", s_shop, cancellationToken).ConfigureAwait(false);
        WebRouteTable table = WebRouteTable.Read(code.TableText());
        Check.Equal(core.Routes.Count, table.Routes.Count, "routes in the program");
        for (int i = 0; i < table.Routes.Count; i++)
        {
            WebRoute compiled = table.Routes[i];
            WebRoute lowered = core.Routes[i].Shape;
            Check.Equal(new WebRouteTable([lowered with { Number = 0, Place = compiled.Place }]).Write(), new WebRouteTable([compiled with { Number = 0 }]).Write(), "route " + i);
            Check.Equal("shop.agni", Path.GetFileName(compiled.Place.File), "file of route " + i);
            Check.Equal(1, compiled.Place.Column, "column of route " + i);
        }

        Check.Equal(32, table.Routes[0].Place.Line, "line of the first route");
        object item = code.Make("Item", "tea", 4L);
        object form = code.Make("ContactForm", "hello");
        (long Route, object?[] Inputs, string? Answer, StopKind? Stop)[] rows =
        [
            (0, [5L], "item 5", null),
            (0, [0L], null, StopKind.RangeRuleBroken),
            (0, [1001L], null, StopKind.RangeRuleBroken),
            (2, [7L], "7", null),
            (2, [13L], null, StopKind.RequiresBroken),
            (3, [3L, item], "7", null),
            (3, [2000L, item], null, StopKind.RangeRuleBroken),
            (4, [form, new AgniNone<string>()], "hello", null),
            (4, [form, new AgniSome<string>("en")], "hello", null),
            (5, [], "welcome", null),
            (6, [], "new", null),
        ];
        foreach (var row in rows)
        {
            (ContainedStop? stop, RouteCall call) = await code.AnswerAsync(row.Route, row.Inputs).ConfigureAwait(false);
            Check.Equal(row.Stop, stop?.Kind, "stop of route " + row.Route + ": " + stop?.Message);
            Check.Equal(row.Answer is null ? 0 : 1, call.Given, "answers of route " + row.Route);
            Check.Equal(row.Answer, call.Answer?.ToString(), "answer of route " + row.Route);
        }
    }

    [Test]
    private static async Task The_contract_sheet_shows_a_route_function_as_reachable_from_outside(CancellationToken cancellationToken)
    {
        string source = s_shop + "\n" + RouteCode.Intent + "fn inside() -> Int {\n    return 1\n}\n";
        CheckedFile file = await RouteCode.CheckAsync(source, cancellationToken).ConfigureAwait(false);
        ContractSheet sheet = SheetBuilder.Build(file.Tree, checkedFile: file);
        foreach (string name in s_functions)
        {
            SheetFunction function = sheet.Functions.Single(f => f.Name == name);
            Check.True(function.ApprovalIntent is { Length: > 0 }, "a person approves the description of " + name);
            Check.Contains(" access ", function.Header);
        }

        Check.True(sheet.Functions.Single(static f => f.Name == "inside").ApprovalIntent is null, "a function without a route stays private");
    }

    [Test]
    private static Task Route_table_text_reads_back_and_refuses_damage(CancellationToken cancellationToken)
    {
        WebRoute odd = RouteCode.Route(1, "POST", "/a%2Cb/{x}",
            new WebInput("x", WebInputSource.Path, "x", WebValueKind.Choice, "Sort", false, ["Newest", "Cheapest"]),
            new WebInput("tag", WebInputSource.Header, "X-Tag:\t,+%", WebValueKind.Text, "Text", true, []),
            new WebInput("db", WebInputSource.Service, "Database", WebValueKind.Service, "Database", false, []))
            with { Access = [new WebAccess(WebAccessKind.Role, "Role", "Manager"), new WebAccess(WebAccessKind.Key, "Feed", "StockFeed")], Limits = WebLimits.Most };
        var table = new WebRouteTable([RouteCode.Route(0, "GET", "/"), odd]);
        string text = table.Write();
        Check.True(text.StartsWith(WebRouteTable.FirstLine + "\n", StringComparison.Ordinal), "first line");
        Check.Equal(3, text.Count(static c => c == '\n'), "one line per route");
        WebRouteTable back = WebRouteTable.Read(text);
        Check.Equal(text, back.Write(), "written again");
        Check.Equal("X-Tag:\t,+%", back.Routes[1].Inputs[1].Key, "header name");
        Check.SameItems(["Newest", "Cheapest"], back.Routes[1].Inputs[0].Cases, "cases");
        Check.Equal(WebLimits.Most, back.Routes[1].Limits, "limits");
        Check.Equal(new Agni.Runtime.SourceLocation("shop.agni", 2, 1), back.Routes[1].Place, "place");
        Check.Equal(0, WebRouteTable.Read(WebRouteTable.FirstLine + "\n").Routes.Count, "empty table");
        string[] fields = text.Split('\n')[2].Split('\t');
        fields[0] = "0";
        string line = string.Join('\t', fields);
        Check.Equal(1, WebRouteTable.Read(WebRouteTable.FirstLine + "\n" + line + "\n").Routes.Count, "the changed line alone");
        string With(int field, string value) => WebRouteTable.FirstLine + "\n" + string.Join('\t', fields.Select((f, i) => i == field ? value : f)) + "\n";
        string[] damaged =
        [
            string.Empty,
            "agni-routes 2\n",
            WebRouteTable.FirstLine,
            WebRouteTable.FirstLine + "\n" + line,
            WebRouteTable.FirstLine + "\n" + line + "\n" + line + "\n",
            WebRouteTable.FirstLine + "\n" + line.Replace("\t", "\t\t", StringComparison.Ordinal) + "\n",
            With(0, "1"),
            With(0, "-1"),
            With(0, "x"),
            With(2, "q:a"),
            With(2, "f:a:b"),
            With(3, "x:Body:x:Text:Text:0:"),
            With(3, "x:Path:x:Number:Text:0:"),
            With(3, "x:Path:x:Text:Text:2:"),
            With(4, "Everyone::"),
            With(5, "fresh,fresh"),
            With(5, "quick"),
            With(6, "1:2:3"),
            With(6, "1:2:3:9999999999999999999"),
            With(9, "1e3"),
            With(0, "4294967296"),
            With(0, "00"),
            With(1, "PATCH"),
            With(2, "f:"),
            With(4, string.Empty),
            With(4, "Role::Manager"),
            With(4, "Role:Role:"),
            With(4, "Role:Role:Man%61ger"),
            With(4, "Public:Role:Manager"),
            With(4, "Public::,Role:Role:Manager"),
            With(5, "fresh"),
            With(6, "0:30:50:300"),
            With(6, "1048576:30:50:6001"),
            With(9, "4294967296"),
        ];
        foreach (string bad in damaged)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RouteCode.Refused<FormatException>(() => WebRouteTable.Read(bad), bad);
        }

        RouteCode.Refused<ArgumentException>(() => _ = new WebRouteTable([RouteCode.Route(1, "GET", "/")]), "numbers start at 0");
        return Task.CompletedTask;
    }

    private static string Inputs(WebRoute route) =>
        string.Join(" | ", route.Inputs.Select(static input =>
            string.Join(' ', input.Name, input.Source, input.Key, input.Kind, input.TypeName, input.IsOptional ? "1" : "0", input.Cases.Count == 0 ? "-" : string.Join('+', input.Cases))));
}
