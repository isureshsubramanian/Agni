namespace Agni.Fallbacks;

internal static class RealErrorProgram
{
    private const int Many = 20;

    public static string Source { get; } = $$"""
        choice Paid { Cash, Card(last: Text) }
        choice Colour { Red, Green }
        type Small = Int where value >= 3 and value <= 9
        choice Status { WaitingForApproval, WaitingForPayment, WaitingForDelivery, ReturnedToTheSender }
        record Named { the_date_of_the_first_delivery: Int, status: Status, small: Small }
        record Line { item: Text, quantity: Int }
        record Order { id: Int, paid: Bool, lines: List<Line>, labels: Map<Text, Text> }
        record Kinds { byte: Byte, rate: Float, code: Int as text, tags: Set<Int>, colour: Colour, paid: Paid }
        record Written { price: Float, count: Int, note: Text }
        record Twenty { {{string.Join(", ", Enumerable.Range(1, Many).Select(static i => "f" + i + ": Int"))}} }

        fn order(t: Text) -> Result<Order, JsonError> {
            return from_json(t)
        }

        fn orders(t: Text, most: Int) -> Result<List<Order>, JsonError> {
            return from_json(t, most: most)
        }

        fn kinds(t: Text) -> Result<Kinds, JsonError> {
            return from_json(t)
        }

        fn named(t: Text) -> Result<Named, JsonError> {
            return from_json(t)
        }

        fn twenty(t: Text) -> Result<Twenty, JsonError> {
            return from_json(t)
        }

        fn write(price: Float, count: Int, note: Text) -> Result<Text, JsonError> {
            return to_json(Written(price: price, count: count, note: note))
        }

        fn write_alone(count: Int) -> Result<Text, JsonError> {
            return to_json(count)
        }

        fn main() {}
        """;

    public static IEnumerable<(string Function, object[] Arguments)> Calls()
    {
        foreach (string text in new[]
        {
            "{}", "[]", "", "{\"id\":1,}", "{\n  \"id\": 1,\n  \"paid\": yes\n}", "\"\\ud800\"", "\"\\uffff\"",
            "{\"id\":\"x\",\"paid\":true,\"lines\":[],\"labels\":{}}",
            "{\"id\":1,\"paid\":true,\"lines\":[{\"item\":\"a\",\"quantity\":1.5}],\"labels\":{}}",
            "{\"id\":1,\"paid\":2,\"lines\":[],\"labels\":{\"gift\":3}}",
            "{\"id\":1,\"id\":2,\"paid\":true,\"lines\":[],\"labels\":{},\"more\":1}",
            "{\"id\":9000000000000000000,\"paid\":true,\"lines\":7,\"labels\":7}",
            "{\"more\":" + new string('[', 40) + new string(']', 40) + "}",
            "{" + string.Join(",", Enumerable.Range(0, 201).Select(static i => "\"x" + i + "\":1")) + "}",
        })
        {
            yield return ("order", [text]);
        }

        yield return ("kinds", ["{\"byte\":300,\"rate\":1e999,\"code\":7,\"tags\":[1,1],\"colour\":\"Blue\",\"paid\":{\"kind\":\"None\"}}"]);
        yield return ("kinds", ["{\"byte\":\"a\",\"rate\":\"a\",\"code\":\"a\",\"tags\":[true],\"colour\":7,\"paid\":7}"]);
        yield return ("named", ["{}"]);
        yield return ("named", ["{\"the_date_of_the_first_delivery\":\"a\",\"status\":\"WaitingForDelivery\",\"small\":3}"]);
        yield return ("named", ["{\"the_date_of_the_first_delivery\":1,\"status\":\"Waiting\",\"small\":3}"]);
        yield return ("named", ["{\"the_date_of_the_first_delivery\":1,\"status\":\"WaitingForDelivery\",\"small\":1}"]);
        yield return ("order", ["{\"id\":1,\"paid\":true,\"lines\":[],\"labels\":{\"\":3,\"a\\nb\":3}}"]);
        yield return ("orders", ["[]", 0L]);
        yield return ("orders", ["[" + string.Join(",", Enumerable.Repeat("{}", 6)) + "]", 100L]);
        yield return ("orders", ["[" + string.Join(",", Enumerable.Repeat("{\"id\":1,\"paid\":true,\"lines\":[],\"labels\":{}}", 4)) + "]", 3L]);
        for (int given = 0; given < Many; given++)
        {
            yield return ("twenty", ["{" + string.Join(",", Enumerable.Range(1, given).Select(static i => "\"f" + i + "\":1")) + "}"]);
        }

        yield return ("write", [double.NaN, 1L, ""]);
        yield return ("write", [1.5, long.MaxValue, ""]);
        yield return ("write", [1.5, 1L, "\uFFFF"]);
        yield return ("write_alone", [long.MaxValue]);
    }
}
