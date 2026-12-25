using System.Globalization;
using System.Text;
using Agni.Core;
using Agni.TestRunner;
using Agni.Tests.Functions;

namespace Agni.Tests.JsonGroup;

internal static class JsonKit
{
    public const string Types =
        """
        type Quantity = Int where value >= 1 and value <= 1000
        type Small = Quantity where value < 100
        type Note = Text where value.length <= 200
        type Name = Text where value.length <= 3
        type Even = Int where value % 2 == 0

        choice Delivery { Standard json "standard", Express json "express" }
        choice Payment { Cash json "cash", Card(last_four: Text json "lastFour") json "card" }
        choice Tree { Leaf(n: Int) json "leaf", Node(items: List<Tree>) json "node" }

        record Line {
            item_id: Int json "itemId"
            quantity: Quantity
        }

        record Order {
            customer: Text
            delivery: Delivery
            payment: Payment
            lines: List<Line>
            note: Note?
            labels: Map<Text, Text>
        }

        record Rate { currency: Text, rate: Float }

        record All {
            i: Int
            f: Float
            b: Bool
            t: Text
            y: Byte
            o: Int?
            l: List<Float>
            s: Set<Int>
            m: Map<Text, Small>
            big: Int json "bigNumber" as text
            even: Even?
        }

        record Page<T> { items: List<T>, next: Int? as text }

        fn shown(error: JsonError) -> Text {
            var all = error.kind
            for problem in error.problems {
                all = "{all} | {problem.place}: {problem.message}"
            }
            return all
        }


        """;

    private static readonly (string Name, string Type)[] Readers =
    [
        ("order", "Order"), ("lines", "List<Line>"), ("rate", "Rate"), ("all", "All"), ("payment", "Payment"), ("tree", "Tree"),
        ("int", "Int"), ("float", "Float"), ("byte", "Byte"), ("text", "Text"), ("ints", "List<Int>"), ("set", "Set<Int>"), ("map", "Map<Text, Int>"),
        ("rules", "Map<Text, Small?>"), ("page", "Page<Delivery>"), ("payments", "List<Payment>"), ("maybe", "Order?"), ("keyed", "Map<Name, Rate?>"),
    ];

    private static readonly string[] Options = ["", ", ignore_unknown: true", ", most: 3"];

    public sealed record Row(string Label, string Reader, string Json, string Expected, int Option = 0);

    public static string Good(string customer = "\"Ann\"", string delivery = "\"express\"", string payment = "{\"kind\":\"card\",\"lastFour\":\"4242\"}", string lines = "[{\"itemId\":7,\"quantity\":2}]", string more = "") =>
        "{\"customer\":" + customer + ",\"delivery\":" + delivery + ",\"payment\":" + payment + ",\"lines\":" + lines + ",\"labels\":{\"gift\":\"yes\"}" + more + "}";

    public static string Literal(string text)
    {
        var written = new StringBuilder("\"");
        foreach (Rune one in text.EnumerateRunes())
        {
            written.Append(one.Value is >= ' ' and <= '~' and not ('"' or '\\' or '{' or '}')
                ? one.ToString()
                : "\\u{" + one.Value.ToString("X", CultureInfo.InvariantCulture) + "}");
        }

        return written.Append('"').ToString();
    }

    public static async Task CheckAsync(string name, Row[] rows, CancellationToken cancellationToken)
    {
        var source = new StringBuilder(Types);
        foreach ((string reader, string type) in Readers)
        {
            for (int option = 0; option < Options.Length; option++)
            {
                source.Append(CultureInfo.InvariantCulture, $$"""
                    fn {{reader}}_{{option}}(json: Text) -> Text {
                        let got: Result<{{type}}, JsonError> = from_json(json{{Options[option]}})
                        match got {
                            Ok(it) => match to_json(it) {
                                Ok(back) => return back
                                Err(error) => return shown(error)
                            }
                            Err(error) => return shown(error)
                        }
                    }


                    """);
            }
        }

        source.Append("fn main() {\n");
        foreach (Row row in rows)
        {
            source.Append(CultureInfo.InvariantCulture, $"    print({row.Reader}_{row.Option}({Literal(row.Json)}))\n");
        }

        source.Append("}\n");
        string program = source.ToString().ReplaceLineEndings("\n");
        CoreKit.Run interpreted = await CoreKit.RunAsync(program, cancellationToken, path: name + ".agni").ConfigureAwait(false);
        CoreKit.Finished(interpreted);
        string[] lines = interpreted.Output.Split('\n');
        for (int i = 0; i < rows.Length; i++)
        {
            Check.Equal(rows[i].Expected, i < lines.Length ? lines[i] : "(no line)", rows[i].Label);
        }

        await BehaviourKit.SameAsInterpreterAsync(name, program, string.Concat(rows.Select(static r => r.Expected + "\n")), 0, null, cancellationToken).ConfigureAwait(false);
    }
}
