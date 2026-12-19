using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Tooling.FormatterKit;

namespace Agni.Tests.Tooling;

internal static class FormatterRuleTests
{
    [Test]
    private static async Task Statements_are_indented_four_spaces_one_per_line(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Same("fn main() {\n    let a = 1\n    let b = 2\n}\n", "fn main() {\nlet a = 1\n        let b = 2\n\t}\n");
        Same("fn main() {\n    while true {\n        break\n    }\n}\n", "fn main() {\nwhile true {\nbreak\n}\n}\n");
    }

    [Test]
    private static async Task Braces_stay_on_the_header_line_and_else_joins_the_closing_brace(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Same("fn main()\n{\n}\n".Replace("\n{\n}", " {}", StringComparison.Ordinal), "fn main()\n{\n}\n");
        Same(
            "fn f(a: Int) {\n    if a > 1 {\n        return\n    } else if a > 0 {\n        return\n    } else {\n        return\n    }\n}\n",
            "fn f(a: Int)\n{\nif a > 1\n{\nreturn\n}\nelse if a > 0 {\nreturn }\nelse\n{\nreturn\n}\n}\n");
    }

    [Test]
    private static async Task Binary_operators_commas_and_colons_get_single_spaces(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Same(
            "fn f(a: Int, b: Int) -> Int {\n    return a + b * 2 - a % 3\n}\n",
            "fn f(a:Int,b  :   Int)->Int{\nreturn a+b*2-a%3\n}\n");
        Same(
            "fn f() {\n    let ok = a == b and c != d or not e <= f\n}\n",
            "fn f() {\nlet ok=a==b   and c!=d or not  e<=f\n}\n");
    }

    [Test]
    private static async Task There_is_no_space_inside_brackets_and_calls(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Same(
            "fn f() {\n    let x = g(1, 2)\n    let y = [1, 2][0]\n    let z = (1 + 2) * 3\n}\n",
            "fn f() {\nlet x = g ( 1 , 2 )\nlet y = [ 1 , 2 ] [ 0 ]\nlet z = ( 1+2 )*3\n}\n");
    }

    [Test]
    private static async Task Unary_minus_ranges_dots_and_try_are_tight(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Same(
            "fn f() {\n    let a = -x + -1\n    let b = a - -b\n    for i in 0..n {\n        use_it(i.count?)\n    }\n}\n",
            "fn f() {\nlet a = - x+ -1\nlet b = a- - b\nfor i in 0 .. n {\nuse_it(i . count ?)\n}\n}\n");
    }

    [Test]
    private static async Task Generic_brackets_and_optional_marks_are_tight(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Same(
            "fn f(a: List<List<Int>>, b: Map<Text, Int>?) -> Result<Int, Text> {\n    return Ok(1)\n}\n",
            "fn f(a : List < List < Int > >,b:Map<Text,Int> ?)->Result < Int,Text >{\nreturn Ok(1)\n}\n");
    }

    [Test]
    private static async Task Declarations_are_separated_by_exactly_one_blank_line(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string expected = "fn a() {}\n\nfn b() {}\n\ntest \"c\" {\n    assert true\n}\n";
        Same(expected, "fn a() {}\nfn b() {}\ntest \"c\" {\nassert true\n}\n");
        Same(expected, "fn a() {}\n\n\n\n\nfn b() {}\n\n\ntest \"c\" {\nassert true\n}\n");
    }

    [Test]
    private static async Task Use_lines_stay_together_then_one_blank_line(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Same("use package \"x\"\nuse other\n\nfn a() {}\n", "use package \"x\"\n\n\nuse other\nfn a() {}\n");
    }

    [Test]
    private static async Task Blank_lines_inside_bodies_collapse_to_one_and_never_touch_the_braces(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Same(
            "fn f() {\n    let a = 1\n\n    let b = 2\n    let c = 3\n}\n",
            "fn f() {\n\n\n    let a = 1\n\n\n\n    let b = 2\n    let c = 3\n\n\n}\n");
    }

    [Test]
    private static async Task Trailing_spaces_go_and_the_file_ends_with_one_newline(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Same("fn a() {}\n", "fn a() {}   \t");
        Same("fn a() {}\n", "fn a() {}\n\n\n\n");
        Same("fn f() {\n    return\n}\n", "fn f() {   \n    return   \n}   \n");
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
    private static async Task Empty_and_blank_files_stay_empty(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Same(string.Empty, string.Empty);
        Same(string.Empty, "\n\n   \n");
    }

    [Test]
    private static async Task Empty_blocks_are_written_as_braces_together(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Same("fn a() {}\n", "fn a() {\n\n}\n");
        Same("fn a() {\n    while x {}\n}\n", "fn a() {\nwhile x {   }\n}\n");
    }

    [Test]
    private static async Task If_value_stays_on_one_line_but_an_if_statement_is_spread_out(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Same(
            "fn f() {\n    let y = if a > 1 { 1 } else { 2 }\n    if a > 1 {\n        g()\n    }\n}\n",
            "fn f() {\nlet y = if a>1 {1} else {2}\nif a > 1 { g() }\n}\n");
    }

    [Test]
    private static async Task Lists_and_calls_on_one_line_stay_on_one_line(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string text = "fn f() {\n    let a = [1, 2, 3]\n    let m = [\"a\": 1, \"b\": 2]\n    let e = [:]\n    g(a, h(m, e), 4)\n}\n";
        Same(text, "fn f() {\nlet a = [1,2,3]\nlet m = [\"a\":1,\"b\" :2]\nlet e = [ : ]\ng(a,h(m,e),4)\n}\n");
    }

    [Test]
    private static async Task Lists_split_over_lines_get_one_item_per_line_and_a_trailing_comma(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string expected = "fn f() {\n    let a = [\n        1,\n        2,\n        3,\n    ]\n    g(\n        a,\n        b,\n    )\n}\n";
        Same(expected, "fn f() {\nlet a = [1,\n2, 3\n]\ng(a,\n  b)\n}\n");
        Same(expected, expected);
    }

    [Test]
    private static async Task Parameters_split_over_lines_follow_the_same_rule(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Same(
            "fn f(\n    a: Int,\n    b: Int,\n) -> Int {\n    return a\n}\n",
            "fn f(a: Int,\n        b: Int) -> Int {\nreturn a\n}\n");
    }

    [Test]
    private static async Task A_trailing_comma_on_a_single_line_is_removed(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Same("fn f() {\n    let a = [1, 2]\n    g(a, 1)\n}\n", "fn f() {\nlet a = [1, 2,]\ng(a, 1 ,)\n}\n");
    }

    [Test]
    private static async Task A_line_broken_after_an_operator_or_before_a_dot_keeps_its_break(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Same(
            "fn f() {\n    let a = first +\n        second\n    let b = items\n        .filter(keep)\n        .count()\n}\n",
            "fn f() {\nlet a = first +\nsecond\nlet b = items\n.filter(keep)\n          .count()\n}\n");
    }

    [Test]
    private static async Task Text_holes_have_no_space_inside_the_braces(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string formatted = Format("fn f() {\n    print(\"a {  x  } b {y+1}\")\n}\n");
        Check.Equal("fn f() {\n    print(\"a {x} b {y + 1}\")\n}\n", formatted, "formatted text");
    }

    [Test]
    private static async Task Promises_sit_four_spaces_under_the_header_and_the_brace_gets_its_own_line(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Same(
            "fn f(x: Int) -> Int\n    requires x > 0\n    ensures result > 0\n{\n    return x\n}\n",
            "fn f(x:Int)->Int requires x > 0\n      ensures result > 0 {\nreturn x\n}\n");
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
