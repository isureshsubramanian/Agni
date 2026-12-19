using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Tooling.FormatterKit;

namespace Agni.Tests.Tooling;

internal static class FormatterRuleTests
{
    [Test]
    private static async Task Formatter_lays_out_blocks_and_statements(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, (string Expected, string Input)[] Cases)[] rows =
        [
            ("statement indentation",
            [
                ("fn main() {\n    let a = 1\n    let b = 2\n}\n",
                    "fn main() {\nlet a = 1\n        let b = 2\n\t}\n"),
                ("fn main() {\n    while true {\n        break\n    }\n}\n",
                    "fn main() {\nwhile true {\nbreak\n}\n}\n"),
            ]),
            ("header braces and else",
            [
                ("fn main()\n{\n}\n".Replace("\n{\n}", " {}", StringComparison.Ordinal),
                    "fn main()\n{\n}\n"),
                ("fn f(a: Int) {\n    if a > 1 {\n        return\n    } else if a > 0 {\n        return\n    } else {\n        return\n    }\n}\n",
                    "fn f(a: Int)\n{\nif a > 1\n{\nreturn\n}\nelse if a > 0 {\nreturn }\nelse\n{\nreturn\n}\n}\n"),
            ]),
            ("empty blocks",
            [
                ("fn a() {}\n",
                    "fn a() {\n\n}\n"),
                ("fn a() {\n    while x {}\n}\n",
                    "fn a() {\nwhile x {   }\n}\n"),
            ]),
            ("if expression and statement",
            [
                ("fn f() {\n    let y = if a > 1 { 1 } else { 2 }\n    if a > 1 {\n        g()\n    }\n}\n",
                    "fn f() {\nlet y = if a>1 {1} else {2}\nif a > 1 { g() }\n}\n"),
            ]),
            ("contract indentation",
            [
                ("fn f(x: Int) -> Int\n    requires x > 0\n    ensures result > 0\n{\n    return x\n}\n",
                    "fn f(x:Int)->Int requires x > 0\n      ensures result > 0 {\nreturn x\n}\n"),
            ]),
        ];
        CheckLayouts(rows, cancellationToken);
    }

    [Test]
    private static async Task Formatter_normalizes_spacing_in_expressions_and_types(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, (string Expected, string Input)[] Cases)[] rows =
        [
            ("binary operators and separators",
            [
                ("fn f(a: Int, b: Int) -> Int {\n    return a + b * 2 - a % 3\n}\n",
                    "fn f(a:Int,b  :   Int)->Int{\nreturn a+b*2-a%3\n}\n"),
                ("fn f() {\n    let ok = a == b and c != d or not e <= f\n}\n",
                    "fn f() {\nlet ok=a==b   and c!=d or not  e<=f\n}\n"),
            ]),
            ("brackets and calls",
            [
                ("fn f() {\n    let x = g(1, 2)\n    let y = [1, 2][0]\n    let z = (1 + 2) * 3\n}\n",
                    "fn f() {\nlet x = g ( 1 , 2 )\nlet y = [ 1 , 2 ] [ 0 ]\nlet z = ( 1+2 )*3\n}\n"),
            ]),
            ("unary minus and tight punctuation",
            [
                ("fn f() {\n    let a = -x + -1\n    let b = a - -b\n    for i in 0..n {\n        use_it(i.count?)\n    }\n}\n",
                    "fn f() {\nlet a = - x+ -1\nlet b = a- - b\nfor i in 0 .. n {\nuse_it(i . count ?)\n}\n}\n"),
            ]),
            ("generic types and optionals",
            [
                ("fn f(a: List<List<Int>>, b: Map<Text, Int>?) -> Result<Int, Text> {\n    return Ok(1)\n}\n",
                    "fn f(a : List < List < Int > >,b:Map<Text,Int> ?)->Result < Int,Text >{\nreturn Ok(1)\n}\n"),
            ]),
        ];
        CheckLayouts(rows, cancellationToken);
    }

    [Test]
    private static async Task Formatter_normalizes_blank_lines_and_file_endings(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, (string Expected, string Input)[] Cases)[] rows =
        [
            ("blank lines between declarations",
            [
                ("fn a() {}\n\nfn b() {}\n\ntest \"c\" {\n    assert true\n}\n",
                    "fn a() {}\nfn b() {}\ntest \"c\" {\nassert true\n}\n"),
                ("fn a() {}\n\nfn b() {}\n\ntest \"c\" {\n    assert true\n}\n",
                    "fn a() {}\n\n\n\n\nfn b() {}\n\n\ntest \"c\" {\nassert true\n}\n"),
            ]),
            ("blank lines after imports",
            [
                ("use package \"x\"\nuse other\n\nfn a() {}\n",
                    "use package \"x\"\n\n\nuse other\nfn a() {}\n"),
            ]),
            ("blank lines inside blocks",
            [
                ("fn f() {\n    let a = 1\n\n    let b = 2\n    let c = 3\n}\n",
                    "fn f() {\n\n\n    let a = 1\n\n\n\n    let b = 2\n    let c = 3\n\n\n}\n"),
            ]),
            ("trailing whitespace and newlines",
            [
                ("fn a() {}\n",
                    "fn a() {}   \t"),
                ("fn a() {}\n",
                    "fn a() {}\n\n\n\n"),
                ("fn f() {\n    return\n}\n",
                    "fn f() {   \n    return   \n}   \n"),
            ]),
            ("empty and blank input",
            [
                (string.Empty,
                    string.Empty),
                (string.Empty,
                    "\n\n   \n"),
            ]),
        ];
        CheckLayouts(rows, cancellationToken);
    }

    [Test]
    private static async Task Windows_line_ends_are_preserved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string formatted = Format("fn f() {\r\n    let a = 1\r\n\r\n    return\r\n}\r\n");
        Check.Equal("fn f() {\r\n    let a = 1\r\n\r\n    return\r\n}\r\n", formatted, "formatted text");
        Check.True(formatted.Contains('\r', StringComparison.Ordinal), "carriage returns preserved");
    }

    [Test]
    private static async Task Formatter_lays_out_collection_items_and_parameters(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, (string Expected, string Input)[] Cases)[] rows =
        [
            ("single-line lists and calls",
            [
                ("fn f() {\n    let a = [1, 2, 3]\n    let m = [\"a\": 1, \"b\": 2]\n    let e = [:]\n    g(a, h(m, e), 4)\n}\n",
                    "fn f() {\nlet a = [1,2,3]\nlet m = [\"a\":1,\"b\" :2]\nlet e = [ : ]\ng(a,h(m,e),4)\n}\n"),
            ]),
            ("multiline lists and calls",
            [
                ("fn f() {\n    let a = [\n        1,\n        2,\n        3,\n    ]\n    g(\n        a,\n        b,\n    )\n}\n",
                    "fn f() {\nlet a = [1,\n2, 3\n]\ng(a,\n  b)\n}\n"),
                ("fn f() {\n    let a = [\n        1,\n        2,\n        3,\n    ]\n    g(\n        a,\n        b,\n    )\n}\n",
                    "fn f() {\n    let a = [\n        1,\n        2,\n        3,\n    ]\n    g(\n        a,\n        b,\n    )\n}\n"),
            ]),
            ("multiline parameters",
            [
                ("fn f(\n    a: Int,\n    b: Int,\n) -> Int {\n    return a\n}\n",
                    "fn f(a: Int,\n        b: Int) -> Int {\nreturn a\n}\n"),
            ]),
            ("single-line trailing commas",
            [
                ("fn f() {\n    let a = [1, 2]\n    g(a, 1)\n}\n",
                    "fn f() {\nlet a = [1, 2,]\ng(a, 1 ,)\n}\n"),
            ]),
        ];
        CheckLayouts(rows, cancellationToken);
    }

    [Test]
    private static async Task Text_holes_have_no_space_inside_the_braces(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string formatted = Format("fn f() {\n    print(\"a {  x  } b {y+1}\")\n}\n");
        Check.Equal("fn f() {\n    print(\"a {x} b {y + 1}\")\n}\n", formatted, "formatted text");
    }

    [Test]
    private static async Task Not_yet_supported_text_is_kept_and_only_its_first_line_is_moved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        FormatResult result = Formatter.FormatText("   interface Shape {\n  fn area() -> Float\n      fn name() -> Text\n}\nfn a() {}\n");
        Check.True(result.IsFormatted, "formatted");
        Check.Equal("interface Shape {\n  fn area() -> Float\n      fn name() -> Text\n}\n\nfn a() {}\n", result.Text, "formatted text");
    }
}
