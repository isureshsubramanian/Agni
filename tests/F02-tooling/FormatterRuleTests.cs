using Agni.Syntax;
using Agni.TestRunner;
using Agni.Tests.Functions;
using static Agni.Tests.Tooling.FormatterKit;

namespace Agni.Tests.Tooling;

internal static class FormatterRuleTests
{
    [Test]
    private static Task Formatter_layout_and_indentation(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("formatter layouts", Formatter_layouts),
                ("promise match indentation", PromiseMatchFormatTests.Promise_match_arms_are_indented_and_the_brace_aligns_with_the_promise),
            ],
            cancellationToken);

    private static Task Formatter_layouts(CancellationToken cancellationToken)
    {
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
                ("fn f(a: Bool, b: Bool) {\n    if a {\n        g()\n    } else {\n        if b {\n            return\n        } else {\n            g()\n        }\n    }\n}\n",
                    "fn f(a: Bool, b: Bool) {\nif a {\ng()\n} else {\nif b { return } else { g() }\n}\n}\n"),
                ("fn cap(cut: Int?, amount: Int) -> Int {\n    return match cut {\n        None => amount\n        Some(c) => if c < amount { c } else { amount }\n    }\n}\n",
                    "fn cap(cut: Int?, amount: Int) -> Int {\nreturn match cut {\nNone => amount\nSome(c) => if c<amount {c} else {amount}\n}\n}\n"),
                ("fn cap(cut: Int?, amount: Int) -> Int {\n    return match cut {\n        None => amount\n        Some(c) => if c < amount {\n            c\n        } else {\n            amount\n        }\n    }\n}\n",
                    "fn cap(cut: Int?, amount: Int) -> Int {\nreturn match cut {\nNone => amount\nSome(c) => if c < amount {\nc\n} else {\namount\n}\n}\n}\n"),
            ]),
            ("text holes",
            [
                ("fn f(xs: List<Int>) -> Text {\n    return \"{if xs.length > 2 { \"big\" } else { \"small\" }}\"\n}\n",
                    "fn f(xs: List<Int>) -> Text {\n    return \"{if xs.length>2 {\"big\"} else {\"small\"}}\"\n}\n"),
                ("fn f(k: K) -> Text {\n    return \"{with k { k.n }}\"\n}\n",
                    "fn f(k: K) -> Text {\n    return \"{with k {k.n}}\"\n}\n"),
                ("fn f() -> Text {\n    return \"{apply(fn(n: Int) -> Int { n + 1 })}\"\n}\n",
                    "fn f() -> Text {\n    return \"{apply(fn(n:Int)->Int {n+1})}\"\n}\n"),
                ("fn f(x: Int) -> Text {\n    return \"{match x {_=>2}}\"\n}\n",
                    "fn f(x: Int) -> Text {\n    return \"{match x {_=>2}}\"\n}\n"),
            ]),
            ("one line values holding a with or a match",
            [
                ("fn f(a: Int, k: K) -> Int {\n    let b = if a > 1 { with k { k.n } } else { 3 }\n    return b\n}\n",
                    "fn f(a: Int, k: K) -> Int {\nlet b = if a > 1 { with k { k.n } } else { 3 }\nreturn b\n}\n"),
                ("fn f(k: K) {\n    let g = fn() -> Int { with k { k.n } }\n    with k {\n        k.n = 1\n    }\n}\n",
                    "fn f(k: K) {\nlet g = fn() -> Int { with k { k.n } }\nwith k { k.n = 1 }\n}\n"),
                ("fn f(a: Int) {\n    let g = fn() -> Int {\n        match a {\n            _ => 2\n        }\n    }\n}\n",
                    "fn f(a: Int) {\nlet g = fn() -> Int { match a { _ => 2 } }\n}\n"),
                ("fn f(a: Int, k: K) {\n    let g = fn() {\n        with k {\n            while a > 1 {\n                h()\n            }\n        }\n    }\n}\n",
                    "fn f(a: Int, k: K) {\nlet g = fn() { with k { while a > 1 { h() } } }\n}\n"),
                ("fn f(a: Int) -> Int {\n    if a > 1 {\n        1\n    } else {\n        if a > 0 {\n            match a {\n                _ => 2\n            }\n        } else {\n            4\n        }\n    }\n}\n",
                    "fn f(a: Int) -> Int {\nif a > 1 {\n1\n} else {\nif a > 0 { match a { _ => 2 } } else { 4 }\n}\n}\n"),
            ]),
            ("brackets holding only a comment",
            [
                ("fn f() {\n    let a: List<Int> = [\n        \u002F\u002F none yet\n    ]\n}\n",
                    "fn f() {\nlet a: List<Int> = [\n\u002F\u002F none yet\n]\n}\n"),
                ("fn f() {\n    let a = [ \u002F\u002F none yet\n        :\n    ]\n    g( \u002F\u002F nothing\n    )\n}\n",
                    "fn f() {\nlet a = [ \u002F\u002F none yet\n:]\ng( \u002F\u002F nothing\n)\n}\n"),
                ("fn f() {\n    let a: List<Int> = []\n}\n",
                    "fn f() {\nlet a: List<Int> = [\n\n]\n}\n"),
            ]),
            ("if values in match arms",
            [
                ("fn cap(amount: Int, discount: Int?) -> Int {\n    return match discount {\n        Some(c) => if c < amount { c } else { amount }\n        None => 0\n    }\n}\n",
                    "fn cap(amount:Int,discount:Int?)->Int {\nreturn match discount {\nSome(c)=>if c<amount {c} else {amount}\nNone=>0\n}\n}\n"),
                ("fn cap(amount: Int, discount: Int?) -> Int {\n    return match discount {\n        Some(c) => if c < amount {\n            c\n        } else { amount }\n        None => 0\n    }\n}\n",
                    "fn cap(amount:Int,discount:Int?)->Int {\nreturn match discount {\nSome(c)=>if c<amount {\nc\n} else {amount}\nNone=>0\n}\n}\n"),
            ]),
            ("contract indentation",
            [
                ("fn f(x: Int) -> Int\n    requires x > 0\n    ensures result > 0\n{\n    return x\n}\n",
                    "fn f(x:Int)->Int requires x > 0\n      ensures result > 0 {\nreturn x\n}\n"),
            ]),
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
                ("fn f(\n    a: List<Int, \u002F\u002F keep\n        \u002F\u002F both\n        >,\n) {}\n",
                    "fn f(\na: List<Int \u002F\u002F keep\n, \u002F\u002F both\n>\n) {}\n"),
                ("fn f() {\n    for (key \u002F\u002F keep\n        , item) in m {\n        use_it(key)\n    }\n}\n",
                    "fn f() {\nfor (key \u002F\u002F keep\n, item) in m {\nuse_it(key)\n}\n}\n"),
                ("record P {\n    m: Map<\n        Text,\n        Int, \u002F\u002F keep\n        >\n}\n",
                    "record P {\nm: Map<\nText,\nInt, \u002F\u002F keep\n>\n}\n"),
                ("record Mug: shop.Priced {\n    x: Int\n    y: List<List<Int>>\n}\n",
                    "record Mug: shop.Priced { x: Int, y: List<List<Int,>> }\n"),
            ]),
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
                ("use package \"x\"\n\nrecord Order {\n    id: Int json \"itemId\"\n}\n",
                    "use package\"x\"\nrecord Order {\n    id: Int json\"itemId\"\n}\n"),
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
            ("operator break in parentheses",
            [
                ("fn main() {\n    let total = (first +\n        second)\n    show(total *\n        3)\n}\n",
                    "fn main() {\n    let total = (first +\n        second)\n    show(total *\n        3)\n}\n"),
            ]),
            ("dot break in parentheses",
            [
                ("fn main() {\n    let b = (a\n        .to_float())\n}\n",
                    "fn main() {\n    let b = (a\n        .to_float())\n}\n"),
            ]),
            ("operator and dot breaks",
            [
                ("fn f() {\n    let a = first +\n        second\n    let b = items\n        .filter(keep)\n        .count()\n}\n",
                    "fn f() {\nlet a = first +\nsecond\nlet b = items\n.filter(keep)\n          .count()\n}\n"),
            ]),
            ("CRLF input",
            [
                ("fn main() {}\r\n",
                    "fn main() {}\r\n"),
            ]),
            ("LF input",
            [
                ("fn main() {}\n",
                    "fn main() {}\n"),
            ]),
            ("mixed majority CRLF",
            [
                ("fn main() {\r\n    return\r\n}\r\n",
                    "fn main() {\r\nreturn\n}\r\n"),
            ]),
            ("mixed tie LF",
            [
                ("fn main() {\n    return\n}\n",
                    "fn main() {\r\nreturn\n}"),
            ]),
            ("mixed majority LF",
            [
                ("fn main() {\n    return\n}\n",
                    "fn main() {\nreturn\r\n}\n"),
            ]),
            ("blocks in text holes",
            [
                ("fn main() {\n    print(\"{if true { \"{match 1 {_=>2}}\" } else { \"b\" }}\")\n}\n",
                    "fn main() {\n    print(\"{if true {\"{match 1 {_=>2}}\"} else {\"b\"}}\")\n}\n"),
                ("fn main() {\n    print(\"{match 1 { _ => 2 }}\")\n}\n",
                    "fn  main() {\nprint(\"{match 1 { _ => 2 }}\")\n}\n"),
                ("fn main() {\n    print(\"{\"inner {match 1 { _ => 2 }}\"}\") // keep\n}\n",
                    "fn main() {\nprint(\"{\"inner {match 1 { _ => 2 }}\"}\") // keep\n}\n"),
                ("fn main() {\n    print(\"{evaluate(fn() { while true { break } })}\")\n}\n",
                    "fn main() {\nprint(\"{evaluate(fn() { while true { break } })}\")\n}\n"),
            ]),
            ("with header in a multiline list",
            [
                ("fn f(k: K, j: K) {\n    let a = [\n        with k, j { k.n + j.n },\n        2,\n    ]\n}\n",
                    "fn f(k: K, j: K) {\nlet a = [with k,j { k.n + j.n },\n2]\n}\n"),
            ]),
            ("interpolation spacing",
            [
                ("fn f() {\n    print(\"a {x} b {y + 1}\")\n}\n",
                    "fn f() {\n    print(\"a {  x  } b {y+1}\")\n}\n"),
            ]),
        ];
        CheckLayouts(rows, cancellationToken);
        return Task.CompletedTask;
    }

    [Test]
    private static Task Formatter_preserves_details_and_unsupported_source(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("formatter preserves source details", Formatter_preserves_source_details),
                ("indentation of unsupported syntax", Not_yet_supported_text_is_kept_and_only_its_first_line_is_moved),
            ],
            cancellationToken);

    private static Task Formatter_preserves_source_details(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Windows line endings", Windows_line_ends_are_preserved),
                ("Comment whitespace", FormatAndFilterTests.Comments_preserve_other_whitespace),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task Windows_line_ends_are_preserved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string formatted = Format("fn f() {\r\n    let a = 1\r\n\r\n    return\r\n}\r\n");
        Check.Equal("fn f() {\r\n    let a = 1\r\n\r\n    return\r\n}\r\n", formatted, "formatted text");
        Check.True(formatted.Contains('\r', StringComparison.Ordinal), "carriage returns preserved");
    }

    private static async Task Not_yet_supported_text_is_kept_and_only_its_first_line_is_moved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        FormatResult result = Formatter.FormatText("   pub foreign \"System.Math\" {\n  fn Abs(n: Int) -> Int\n      fn Max(a: Int, b: Int) -> Int\n}\nfn a() {}\n");
        Check.True(result.IsFormatted, "formatted");
        Check.Equal("pub foreign \"System.Math\" {\n  fn Abs(n: Int) -> Int\n      fn Max(a: Int, b: Int) -> Int\n}\n\nfn a() {}\n", result.Text, "formatted text");
    }
}
