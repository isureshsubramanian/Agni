using System.Text.Json;
using AgniWeb.Front;

namespace AgniWeb.Tests.Access;

internal static class DeclarationRows
{
    private static readonly Field Id = new("id", Field.NumberKind, 1, 99, false);
    private static readonly Field Label = new("label", Field.TextKind, 1, 80, false);

    internal static SiteAddress View => new("GET", "/entry/{id}", SiteAddress.Everybody, [Id], [Label], 0);

    internal static IEnumerable<(Site Site, string Expected)> Samples()
    {
        Actor actor = new("sample", 41);
        Resource entry = new("entry", "id", new OwnedBy("owner_id"));
        Relation editors = new("editor", "person_id", "entry_id");
        Identified audience = new([new Owner(), new Related(editors)]);
        SiteAddress change = new("POST", "/rename", SiteAddress.SignedIn, [Id, Label], [Label], 2048);
        ChangeOne effect = new(Id, [Label], [Label]);
        RowAction rename = new("rename", entry, [new MemberOf("space_id", new("membership", "person_id", "space_id")), new IsTrue("editable")], audience, effect);
        RowAction view = new("view", entry, [new IsTrue("published")], new PublicAccess(), new ReadOne(Id, [Label]));
        ActionRoute read = new(View, [view]);
        ActionRoute write = new(change, [rename]);
        ActionRoute preview = new(View with { Path = "/preview/{id}", Gives = [Label with { Personal = true }] },
            [view with { Name = "preview", Allow = new ProofForOne(), Effect = new ReadOne(Id, [Label with { Personal = true }]) }]);
        Declarations all = new([actor], [read, write, preview], 20);
        Site site = new(0, [], [new("sample", ["reader"])]);
        Site With(Declarations value) => site with { Declarations = JsonSerializer.SerializeToElement(value, DeclarationJson.Default.Declarations) };
        Site Change(RowAction action) => With(all with { Routes = [write with { Actions = [action] }] });

        yield return (With(all), DeclarationCheck.Pending);
        RowAction program = view with { Allow = new ProgramAccess() };
        yield return (With(all with { Routes = [new(View, [program])] }), DeclarationCheck.Pending);
        yield return (With(all with { Routes = [new(View with { Access = SiteAddress.SignedIn }, [program])] }), "cannot require a person");
        yield return (With(all with { Routes = [new(View, [program with { RequireAll = [new MemberOf("space_id", editors)] }])] }), "cannot require a person");
        yield return (With(all with { Routes = [read, read with { Address = View with { Path = "/{id}" } }] }), DeclarationCheck.Pending);
        Field space = Id with { Name = "space_id" };
        Field editable = new("editable", Field.YesNoKind, 0, 1, false);
        Site Creation(RowAction action, params Field[] proposed) => With(all with
        {
            Routes = [new(change with { Takes = proposed }, [action with { Effect = new Create(proposed, [Label]) }])],
        });
        yield return (Creation(rename with { RequireAll = [] }, Label), DeclarationCheck.Pending);
        yield return (Creation(rename, Label, space, editable), DeclarationCheck.Pending);
        yield return (Creation(rename with { Allow = new Identified([new Role("reader")]), Resource = entry with { Ownership = new Shared() } },
            Label, space, editable), DeclarationCheck.Pending);
        yield return (Creation(rename, Label), "matching proposed value");
        yield return (Creation(rename, Label, space with { Name = "Space_id" }, editable), "matching proposed value");
        yield return (Creation(rename, Label, space, editable with { Kind = Field.NumberKind }), "matching proposed value");
        yield return (Creation(rename, Label, space with { Kind = Field.YesNoKind }, editable), "matching proposed value");
        yield return (Creation(rename with { Allow = new PublicAccess() }, Label, space, editable), "signed-in creator");
        yield return (Creation(rename with { Allow = new Identified([new Related(editors)]) }, Label, space, editable), "signed-in creator");
        yield return (Creation(rename, Label, space, editable, Id), "cannot write");
        yield return (Creation(rename, Label, space, editable, Id with { Name = "OWNER_ID" }), "cannot write");
        yield return (Change(rename with { RequireAll = [new IsTrue("LABEL")] }), "cannot write");
        yield return (With(all with { Routes = [write with { Address = change with { Takes = [Id], Gives = [] }, Actions = [rename with { Effect = new RemoveOne(Id) }] }] }), DeclarationCheck.Pending);
        ActionRoute list = new(View with { Path = "/all", Takes = [] }, [view with { Effect = new ReadMany([Label], 20) }]);
        yield return (With(all with { Routes = [list] }), DeclarationCheck.Pending);
        yield return (With(all with { Routes = [list], MostRows = 19 }), "invalid list limit");
        Field wrongKind = Label with { Kind = Field.NumberKind };
        Field total = new("total", Field.NumberKind, 0, 1000, false);
        ActionRoute Total(Effect kind) => new(list.Address with { Gives = [total] }, [view with { Name = "total", Effect = kind }]);
        yield return (With(all with { Routes = [Total(new CountRows(total))] }), DeclarationCheck.Pending);
        yield return (With(all with { Routes = [Total(new Sum(Id, total))] }), DeclarationCheck.Pending);
        yield return (With(all with { Routes = [Total(new CountRows(Id))] }), "declared number field");
        yield return (With(all with { Routes = [Total(new Sum(Id, Label))] }), "declared number field");
        yield return (With(all with { Routes = [Total(new CountRows(total)) with { Actions = [view with { Allow = new ProofForOne(), Effect = new CountRows(total) }] }] }), "proof for one");
        foreach (Field invalid in new[] { Label, Id with { Name = "x y" }, Id with { Most = 0 }, wrongKind })
        {
            yield return (With(all with { Routes = [read, Total(new Sum(invalid, total))] }), "sum a valid number field");
        }

        ActionRoute conflicting = new(View with { Gives = [wrongKind] }, [view with { Effect = new ReadOne(Id, [wrongKind]) }]);
        yield return (With(all with { Routes = [write, conflicting] }), "conflicting column");
        yield return (With(all with { Routes = [read with { Address = View with { Gives = [null!] } }] }), "which is empty");
        yield return (With(all with { Actors = [], Routes = [read, preview] }) with { People = [] }, DeclarationCheck.Pending);
        yield return (Change(rename with { Allow = new Identified([new Role("reader")]) }), DeclarationCheck.Pending);
        yield return (With(all with { Actors = [] }), "no permanent number");
        yield return (With(all with { Actors = [actor with { Number = 0 }] }), "distinct positive");
        yield return (With(all with { Actors = [actor, new("another", 41)] }) with { People = [.. site.People, new("another", [])] }, "distinct positive");
        yield return (With(all with { Routes = [] }), "at least one");
        yield return (With(all with { MostRows = 0 }), "allowance");
        yield return (With(all with { Routes = [read, read] }), "same as address");
        yield return (With(all with { Routes = [read with { Actions = [] }] }), "nonempty");
        yield return (With(all with { Routes = [read with { Actions = [rename] }] }), "use GET");
        yield return (With(all with { Routes = [read with { Actions = [view, view] }] }), "repeated action");
        yield return (With(all with { Routes = [read, write with { Actions = [rename with { Resource = entry with { Ownership = new Shared() } }] }] }), "conflicting declaration");
        yield return (With(all with { Routes = [read, write with { Actions = [rename with { Name = "view" }] }] }), "conflicting definition");
        yield return (Change(rename with { Resource = entry with { Ownership = new Shared() } }), "distinct reasons");
        yield return (Change(rename with { Resource = entry with { Ownership = new OwnedBy("id") } }), "ownership field");
        yield return (Change(rename with { Resource = entry with { Table = "bad name" } }), "invalid table");
        yield return (Change(rename with { RequireAll = [new IsTrue("editable"), new IsTrue("editable")] }), "required condition");
        yield return (Change(rename with { RequireAll = [new MemberOf("space_id", editors with { Target = "person_id" })] }), "required condition");
        yield return (Change(rename with { Allow = new Identified([]) }), "distinct reasons");
        yield return (Change(rename with { Allow = new Identified([new Role("missing")]) }), "distinct reasons");
        yield return (Change(rename with { Effect = effect with { KeyFrom = Label } }), "resource key");
        yield return (Change(rename with { Effect = effect with { Writes = [Id] } }), "cannot write");
        yield return (Change(rename with { Effect = effect with { Writes = [Label, Label] } }), "distinct fields");
        yield return (Change(rename with { Effect = effect with { Gives = [Id] } }), "declared outputs");
        yield return (Change(rename with { Effect = effect with { Gives = [] } }), "outside the actions");
        yield return (Change(rename with { Effect = new Create([Label], [Label]), Allow = new ProofForOne() }), "proof for one");
        foreach (Field other in new[]
        {
            Label with { Name = "other_field" }, Label with { Name = "Label" }, Label with { Kind = Field.NumberKind },
            Label with { Least = 0 }, Label with { Most = 81 }, Label with { Personal = true },
        })
        {
            yield return (Change(rename with { Effect = effect with { Writes = [other] } }), "declared inputs");
            yield return (Change(rename with { Effect = effect with { Gives = [other] } }), "declared outputs");
        }

        string json = With(all).Declarations.GetRawText();
        foreach (string changeTo in new[] { "\"kind\":\"Unknown\"", "\"kind\":\"PublicAccess\",\"other\":1", "\"kind\":\"PublicAccess\",\"kind\":\"PublicAccess\"" })
        {
            yield return (site with { Declarations = JsonElement.Parse(json.Replace("\"kind\":\"PublicAccess\"", changeTo, StringComparison.Ordinal)) }, "invalid part");
        }

        foreach (string raw in new[] { "null", "{}", "[]", """{"routes":[],"actors":[],"most_rows":20,"extra":0}""" })
        {
            yield return (site with { Declarations = JsonElement.Parse(raw) }, raw == "null" ? "at least one" : "invalid part");
        }
    }
}
