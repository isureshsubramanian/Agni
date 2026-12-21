using System.Text.Json;
using System.Text.Json.Nodes;
using Agni.Diagnostics;
using Agni.Lock;
using Agni.SpecQuality;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.Contracts.ContractsKit;

namespace Agni.Tests.Contracts;

internal static class TypeFactsTests
{
    private const string Types =
        "type Quantity = Int where value >= 0 and value <= 1000000\ntype Price = Int where value >= 0 and value <= 100000000\n"
        + "type Percent = Int where value >= 0 and value <= 100\n\nrecord Item {\n    quantity: Quantity\n    price: Price\n}\n\n";

    private const string LineValue = "fn line_value(item: Item) -> Int {\n    return item.quantity * item.price\n}\n";

    private const string Discount = "\nfn discount(rate: Percent) -> Int {\n    return 100 - rate\n}\n";

    private const string Stock =
        "fn restock(mut stock: Map<Text, Int>, name: Text, words: List<Text>, seen: Set<Text>)\n    requires stock.contains(name)\n"
        + "    requires words.contains(name)\n    ensures seen.contains(name)\n{\n}\n";

    private static string[] Readings(ContractSheet sheet) => [.. sheet.TypeFacts.Select(f => f.Reading)];

    internal static async Task The_sheet_lists_reachable_type_facts(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] scenarios =
        [
            ("record ranges", static async rowToken =>
            {
                await Task.Yield();
                ContractSheet sheet = CheckedSheet(Types + LineValue + Discount);
                Check.Equal("Needs: nothing. Guarantees: nothing.", sheet.Functions[0].Reading, "the function itself promises nothing");
                Check.SameItems(
                    ["Percent is from 0 to 100", "Item: quantity is from 0 to 1,000,000", "Item: price is from 0 to 100,000,000"],
                    Readings(sheet),
                    "the type facts in source order");
                Check.Equal("Item.quantity", sheet.TypeFacts[1].Name, "the name of a field fact");
                Check.Equal("Quantity: Int where value >= 0 and value <= 1000000", sheet.TypeFacts[1].Text, "the rule as written, for the lock");
            }),
            ("reachable types", static async rowToken =>
            {
                await Task.Yield();
                string unused = "type Spare = Int where value >= 1 and value <= 2\n\nrecord Crate {\n    spare: Spare\n}\n\n";
                string nested = Types + "record Order {\n    lines: List<Item>\n    discount: Percent?\n}\n\nfn count_lines(order: Order) -> Int {\n    return 1\n}\n\n"
                    + "fn first(items: List<Percent>) -> Int {\n    return 0\n}\n";
                string rangeChain = "type Level = Int where value >= 1 and value <= 10\ntype Low = Level where value <= 3\n\nrecord Dial {\n    setting: Low\n\n"
                    + "    mut fn reset()\n        ensures setting == 1\n    {\n        setting = 1\n    }\n}\n";
                (string Label, string Source, bool UseCheckedProgram, string[] Readings, string? RuleText)[] rows =
                [
                    ("unused types", unused + Types + LineValue, true,
                        ["Item: quantity is from 0 to 1,000,000", "Item: price is from 0 to 100,000,000"], null),
                    ("no functions", Types, true, [], null),
                    ("unchecked sheet", Types + LineValue, false, [], null),
                    ("nested list and option fields", nested, true,
                        ["Percent is from 0 to 100", "Item: quantity is from 0 to 1,000,000", "Item: price is from 0 to 100,000,000"], null),
                    ("range chain reached by member", rangeChain, true,
                        ["Dial: setting is from 1 to 10 and setting is at most 3"], "Low: Int where value >= 1 and value <= 10 where value <= 3"),
                ];
                foreach (var row in rows)
                {
                    try
                    {
                        ContractSheet sheet = row.UseCheckedProgram ? CheckedSheet(row.Source) : Sheet(row.Source);
                        if (row.Readings.Length == 0)
                        {
                            Check.Equal(0, sheet.TypeFacts.Count, "no type facts");
                        }
                        else
                        {
                            Check.SameItems(row.Readings, Readings(sheet), "type fact readings");
                        }

                        if (row.RuleText is not null)
                        {
                            Check.Equal(row.RuleText, sheet.TypeFacts[0].Text, "the whole chain is locked");
                        }
                    }
                    catch (CheckFailedException exception)
                    {
                        throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
                    }
                }
            }),
            ("text format", static async rowToken =>
            {
                await Task.Yield();
                string text = SheetOutput.Text(CheckedSheet(Types + LineValue + Discount));
                Check.Contains(": 2 functions, 3 type rules, 0 unused type rules, 0 keeper rules, 0 .NET bindings.\n", text);
                Check.Contains(": 1 function, 2 type rules, 1 unused type rule, 0 keeper rules, 0 .NET bindings.\n", SheetOutput.Text(CheckedSheet(Types + LineValue)));
                Check.Contains(": 1 function, 1 type rule, 2 unused type rules, 0 keeper rules, 0 .NET bindings.\n", SheetOutput.Text(CheckedSheet(Types + Discount)));
                Check.Contains(": 1 function, 0 type rules, 0 unused type rules, 0 keeper rules, 0 .NET bindings.\n", SheetOutput.Text(CheckedSheet(Halving)));
                Check.Contains("\nType facts:\n   Percent is from 0 to 100\n     Applies to: discount: parameter rate\n   Item: quantity is from 0 to 1,000,000\n     Applies to: line_value: parameter item > Item.quantity\n   Item: price is from 0 to 100,000,000\n     Applies to: line_value: parameter item > Item.price\n\nTaken on trust: 0 ", text);
                string nested = SheetOutput.Text(CheckedSheet(Types + LineValue
                    + "choice Offer {\n    NoOffer\n    Limited(items: List<Item>, backup: Item, rate: Percent, rates: List<Percent>)\n}\n\n"
                    + "fn copy_offer(offer: Offer) -> Offer {\n    return offer\n}\n"));
                Check.Contains("Applies to: line_value: parameter item > Item.quantity; copy_offer: parameter offer > Offer.Limited.items > list item > Item.quantity\n", nested);
                Check.Contains("Applies to: copy_offer: parameter offer > Offer.Limited.rate\n", nested);
                Check.Contains("Applies to: copy_offer: parameter offer > Offer.Limited.rates > list item\n", nested);
                string nestedChoice = SheetOutput.Text(CheckedSheet(
                    Types
                    + "choice Delivery {\n    Pickup(item: Item)\n    Bundle(items: List<Item>, discount: Percent?)\n}\n\n"
                    + "fn quote(delivery: Delivery) -> Int {\n    return 0\n}\n"));
                Check.Contains(
                    "   Percent is from 0 to 100\n"
                    + "     Applies to: quote: parameter delivery > Delivery.Bundle.discount > optional value\n"
                    + "   Item: quantity is from 0 to 1,000,000\n"
                    + "     Applies to: quote: parameter delivery > Delivery.Pickup.item > Item.quantity\n",
                    nestedChoice);
                string helpers = SheetOutput.Text(CheckedSheet("fn positive(n: Int) -> Bool {\n    return n > 0\n}\n\ntype Pos = Int where positive(value)\n\n"
                    + "fn half(n: Pos, more: List<Pos>) -> Int\n    requires positive(n)\n{\n    return n / 2\n}\n"));
                Check.Contains("       requires positive(n)\n         Calls: positive\n", helpers);
                Check.Contains("   positive(value)\n     Applies to: half: parameter n; half: parameter more > list item\n     Calls: positive\n", helpers);
                Check.True(!SheetOutput.Text(CheckedSheet(Halving)).Contains("Type facts", StringComparison.Ordinal), "no section when there is nothing to say");
            }),
            ("JSON format", static async rowToken =>
            {
                await Task.Yield();
                using JsonDocument doc = JsonDocument.Parse(BaselineJson(CheckedSheet(Types + LineValue)));
                JsonElement root = doc.RootElement;
                foreach (string name in (string[])["sheetVersion", "functions", "foreign", "assumptionCount"])
                {
                    Check.True(root.TryGetProperty(name, out _), "the field " + name + " is still there");
                }

                JsonElement facts = root.GetProperty("typeFacts");
                Check.Equal(2, facts.GetArrayLength(), "two facts");
                Check.Equal("Item.quantity", facts[0].GetProperty("name").GetString(), "name");
                Check.Equal("Quantity: Int where value >= 0 and value <= 1000000", facts[0].GetProperty("text").GetString(), "text");
                Check.Equal("Item: quantity is from 0 to 1,000,000", facts[0].GetProperty("reading").GetString(), "reading");
                Check.Equal(0, JsonElement.Parse(BaselineJson(CheckedSheet(Halving))).GetProperty("typeFacts").GetArrayLength(), "an empty list, so the baseline records the section");
            }),
        ];
        foreach (var row in scenarios)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await row.CheckCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    [Test(Smoke = true)]
    private static Task Type_rule_changes_require_approval(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("changed rules", Changes_to_type_rules_need_approval),
                ("unused types", A_type_rule_no_function_header_uses_is_locked_too),
                ("legacy baseline", A_baseline_from_before_type_facts_holds_every_type_rule_as_new),
                ("approval report", Approving_lists_the_type_rule_changes),
                ("CLI refuses changed rules", The_contracts_command_shows_type_facts_and_check_refuses_a_changed_rule),
            ], cancellationToken);

    private static async Task Changes_to_type_rules_need_approval(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string records = Types + LineValue;
        string discount = records + Discount;
        (string Label, string Approved, string Current, Action<IReadOnlyList<Diagnostic>> CheckDiagnostics)[] rows =
        [
            ("unchanged rules", records, records, static found => Check.Equal(0, found.Count, "unchanged")),
            ("spacing only", records, Types.Replace("value >= 0 and value <= 1000000\n", "value>=0   and value<=1000000\n", StringComparison.Ordinal) + LineValue,
                static found => Check.Equal(0, found.Count, "only the spacing changed")),
            ("changed record field rule", records, Types.Replace("value <= 1000000\n", "value <= 2000000\n", StringComparison.Ordinal) + LineValue, static found =>
            {
                Diagnostic error = Only(found, DiagnosticCodes.PromiseChangedSinceApproval);
                Check.Equal("quantity", Underlined(error), "underlined at the field");
                Check.Contains("The type rule of Item.quantity changed since a person approved it", error.Message);
                Check.Contains("it was 'Quantity: Int where value >= 0 and value <= 1000000' and is now 'Quantity: Int where value >= 0 and value <= 2000000'", error.Message);
            }),
            ("changed parameter rule", discount,
                discount.Replace("type Percent = Int where value >= 0 and value <= 100", "type Percent = Int where value >= 0 and value <= 99", StringComparison.Ordinal), static found =>
            {
                Diagnostic error = Only(found, DiagnosticCodes.PromiseChangedSinceApproval);
                Check.Equal("Percent", Underlined(error), "underlined at the type");
                Check.Contains("The type rule of Percent changed", error.Message);
            }),
            ("new type rule", records, discount,
                static found => Check.Equal("Percent", Underlined(Only(found, DiagnosticCodes.PromiseNotApproved)), "underlined at the new type")),
            ("removed type rule", records, Types.Replace("quantity: Quantity", "quantity: Int", StringComparison.Ordinal) + LineValue,
                static found => Check.Contains("The approved type rule of Item.quantity", Only(found, DiagnosticCodes.PromiseRemovedSinceApproval).Message)),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                row.CheckDiagnostics(CheckedLocked(row.Approved, row.Current));
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task A_type_rule_no_function_header_uses_is_locked_too(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Spare = "type Spare = Int where value >= 1 and value <= 2\n\n";
        string withSpare = Spare + Types + LineValue;
        Diagnostic added = Only(CheckedLocked(Types + LineValue, withSpare), DiagnosticCodes.PromiseNotApproved);
        Check.Equal("Spare", Underlined(added), "underlined at the new type");
        Check.Equal("The type rule of Spare (Spare is from 1 to 2) is not approved yet. No function header uses it yet, but a person must approve it.", added.Message, "the new unused rule");
        Check.Equal(0, CheckedLocked(withSpare, withSpare).Count, "approved once, the file passes");
        Diagnostic changed = Only(CheckedLocked(withSpare, withSpare.Replace("value <= 2\n", "value <= 3\n", StringComparison.Ordinal)), DiagnosticCodes.PromiseChangedSinceApproval);
        Check.Contains("The type rule of Spare changed since a person approved it", changed.Message);
        Diagnostic removed = Only(CheckedLocked(withSpare, Types + LineValue), DiagnosticCodes.PromiseRemovedSinceApproval);
        Check.Contains("The approved type rule of Spare ('Int where value >= 1 and value <= 2') is gone", removed.Message);
        Check.SameItems(
            ["added type rule of Spare: Spare is from 1 to 2"],
            BaselineChanges.Describe(CheckedSheet(withSpare), Approved(BaselineJson(CheckedSheet(Types + LineValue)))),
            "approving lists it as added");

        JsonNode legacy = JsonNode.Parse(BaselineJson(CheckedSheet(withSpare)))!;
        legacy.AsObject().Remove("declaredTypeRules");
        Check.SameItems(
            [added.Message, "The type rule of Percent (Percent is from 0 to 100) is not approved yet. No function header uses it yet, but a person must approve it."],
            [.. CheckedLockAgainst(legacy.ToJsonString(), withSpare).Select(d => d.Message)],
            "a baseline from before unused rules were recorded holds each of them as new");

        string text = SheetOutput.Text(CheckedSheet(withSpare));
        Check.Contains(": 1 function, 2 type rules, 2 unused type rules, 0 keeper rules, 0 .NET bindings.\n", text);
        Check.Contains("\nType rules no function header uses:\n   Spare is from 1 to 2\n   Percent is from 0 to 100\n\nTaken on trust: 0 ", text);
        Check.True(!SheetOutput.Text(CheckedSheet(Types + LineValue + Discount)).Contains("no function header uses", StringComparison.Ordinal), "no section when every rule is used");
    }

    private static async Task A_baseline_from_before_type_facts_holds_every_type_rule_as_new(CancellationToken cancellationToken)
    {
        await Task.Yield();
        JsonNode legacy = JsonNode.Parse(BaselineJson(CheckedSheet(Types + LineValue)))!;
        legacy.AsObject().Remove("typeFacts");
        IReadOnlyList<Diagnostic> found = CheckedLockAgainst(legacy.ToJsonString(), Types + LineValue);
        Check.Equal(2, found.Count, "both rules the sheet reaches are new");
        Check.True(found.All(d => d.Code == DiagnosticCodes.PromiseNotApproved.Code), "each one is AGNI3041");
        Check.SameItems(
            [
                "The type rule of Item.quantity (Item: quantity is from 0 to 1,000,000) is not approved yet. A person must approve it.",
                "The type rule of Item.price (Item: price is from 0 to 100,000,000) is not approved yet. A person must approve it.",
            ],
            [.. found.Select(d => d.Message)],
            "the same wording as any new type rule");
        Check.SameItems(
            [
                "added type rule of Item.quantity: Item: quantity is from 0 to 1,000,000",
                "added type rule of Item.price: Item: price is from 0 to 100,000,000",
            ],
            BaselineChanges.Describe(CheckedSheet(Types + LineValue), Approved(legacy.ToJsonString())),
            "approving lists them as added");
        Check.Equal(0, CheckedLockAgainst(BaselineJson(CheckedSheet(Types + LineValue)), Types + LineValue).Count, "approved once, the file passes");

        JsonNode beforeUses = JsonNode.Parse(BaselineJson(CheckedSheet(Types + LineValue)))!;
        foreach (JsonNode? fact in beforeUses["typeFacts"]!.AsArray())
        {
            foreach (string field in (string[])["key", "helpers", "uses"])
            {
                fact!.AsObject().Remove(field);
            }
        }

        IReadOnlyList<Diagnostic> again = CheckedLockAgainst(beforeUses.ToJsonString(), Types + LineValue);
        Check.SameItems([.. found.Select(d => d.Message)], [.. again.Select(d => d.Message)], "a baseline from before uses were recorded holds every type rule as new too");
    }

    private static async Task Approving_lists_the_type_rule_changes(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Baseline old = Approved(BaselineJson(CheckedSheet(Types + LineValue)));
        string looser = Types.Replace("value <= 1000000\n", "value <= 2000000\n", StringComparison.Ordinal) + LineValue + Discount;
        IReadOnlyList<string> changes = BaselineChanges.Describe(CheckedSheet(looser), old);
        Check.SameItems(
            [
                "added type rule of Percent: Percent is from 0 to 100",
                "changed type rule of Item.quantity: was 'Quantity: Int where value >= 0 and value <= 1000000', now 'Quantity: Int where value >= 0 and value <= 2000000'",
            ],
            changes,
            "the changes");

        const string helped = "fn positive(n: Int) -> Bool { return n >= 1 }\ntype Small = Int where positive(value)\nrecord Box {\n    items: List<Small>\n}\n"
            + "fn f(box: Box, n: Small?) {}\nfn anchor(n: Small) {}\n";
        string edited = helped.Replace("n >= 1", "n >= 0", StringComparison.Ordinal).Replace("List<Small>", "List<Int>", StringComparison.Ordinal)
            .Replace("n: Small?", "n: Int?", StringComparison.Ordinal);
        Check.SameItems(
            [
                "changed helper positive called by type rule of Small",
                "removed use of type rule Small: Box.items > list item",
                "removed use of type rule Small: f: parameter n > optional value",
            ],
            BaselineChanges.Describe(CheckedSheet(edited), Approved(BaselineJson(CheckedSheet(helped)))),
            "a changed helper and the places a rule no longer reaches");
    }

    [Test(Smoke = true)]
    private static Task Collection_membership_readings_preserve_contracts(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("membership wording", A_map_reads_as_having_the_key_while_lists_and_sets_keep_contains),
                ("compatible lock text", A_map_promise_keeps_its_text_so_the_lock_is_not_disturbed),
            ], cancellationToken);

    private static async Task A_map_reads_as_having_the_key_while_lists_and_sets_keep_contains(CancellationToken cancellationToken)
    {
        await Task.Yield();
        ContractSheet sheet = CheckedSheet(Stock);
        Check.Equal("Needs: stock has the key name; words contains name. Guarantees: seen contains name.", sheet.Functions[0].Reading, "map, list and set");
        string fields = "record Shop {\n    stock: Map<Text, Int>\n    tags: List<Text>\n}\n\nfn sells(shop: Shop, name: Text)\n    requires shop.stock.contains(name) and not shop.tags.contains(name)\n{\n}\n";
        Check.Equal(
            "Needs: the stock of shop has the key name and (it is not true that the tags of shop contains name). Guarantees: nothing.",
            CheckedSheet(fields).Functions[0].Reading,
            "a map held in a field");
        Check.Equal("requires stock.contains(name)", sheet.Functions[0].Promises[0].Text, "the promise text itself is unchanged");
    }

    private static async Task A_map_promise_keeps_its_text_so_the_lock_is_not_disturbed(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(0, CheckedLocked(Stock, Stock).Count, "unchanged");
        string withoutProgram = BaselineJson(Sheet(Stock));
        Check.Equal(0, CheckedLockAgainst(withoutProgram, Stock).Count, "a baseline written without the checked program still matches");
    }

    private static async Task The_contracts_command_shows_type_facts_and_check_refuses_a_changed_rule(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f17-types");
        string source = Types + LineValue + Discount + "\nfn main() {\n}\n";
        await kit.WriteAsync("shop.agni", source, cancellationToken).ConfigureAwait(false);
        ProcessResult sheet = await kit.AgniAsync(cancellationToken, "contracts", "shop.agni").ConfigureAwait(false);
        Check.Equal(0, sheet.ExitCode, "listed");
        Check.Contains("Type facts:\n   Percent is from 0 to 100\n     Applies to: discount: parameter rate\n   Item: quantity is from 0 to 1,000,000\n     Applies to: line_value: parameter item > Item.quantity\n   Item: price is from 0 to 100,000,000\n     Applies to: line_value: parameter item > Item.price\n", sheet.Output);
        ProcessResult json = await kit.AgniAsync(cancellationToken, "contracts", "shop.agni", "--json").ConfigureAwait(false);
        await kit.WriteAsync("shop.baseline.json", json.Output, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, (await kit.AgniAsync(cancellationToken, "check", "shop.agni").ConfigureAwait(false)).ExitCode, "the approved file passes");

        await kit.WriteAsync("shop.agni", source.Replace("value <= 100\n", "value <= 200\n", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        ProcessResult refused = await kit.AgniAsync(cancellationToken, "check", "shop.agni").ConfigureAwait(false);
        Check.Equal(1, refused.ExitCode, "refused");
        Check.Contains("error AGNI3040: The type rule of Percent changed since a person approved it", refused.Error);
    }
}
