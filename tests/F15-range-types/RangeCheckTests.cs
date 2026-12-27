using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;
using static Agni.Tests.RangeTypes.RangeKit;

namespace Agni.Tests.RangeTypes;

internal static class RangeCheckTests
{
    private const string Abs = "foreign \"System.Math\" {\n    fn Abs(n: Int) -> Int\n}\n\n";

    [Test(Smoke = true)]
    private static Task Dotnet_boundaries_enforce_range_rules(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("function values", OwnerDecision328Tests.Function_value_entry_checks_follow_dotnet_boundaries),
                ("outside data", Outside_data_given_straight_to_a_range_type_is_an_unchecked_conversion),
                ("foreign return type", A_binding_that_gives_back_a_range_type_is_refused),
            ], cancellationToken);

    private static async Task Outside_data_given_straight_to_a_range_type_is_an_unchecked_conversion(CancellationToken cancellationToken)
    {
        NoErrors(await RangeKit.SampleAsync("shop", cancellationToken).ConfigureAwait(false));
        Diagnostic error = OnlyError(Quantity + Parse + "fn main() {\n    let q: Quantity = Parse(\"5\").unwrap()\n    print(\"{q}\")\n}\n", DiagnosticCodes.UncheckedConversion);
        Check.Equal("Parse(\"5\").unwrap()", Underlined(error), "underlined");
        Check.Contains("comes straight from the .NET method 'Parse'", error.Message);
        Check.Contains("Quantity.from(...)", error.Message);

        DiagnosticCase[] cases =
        [
            new("question mark and brackets",
                Quantity + Parse + "fn read(text: Text) -> Result<Quantity, ForeignError> {\n    return Ok((Parse(text)?))\n}\n", DiagnosticCodes.UncheckedConversion,
                Underlined: "(Parse(text)?)"),
            new("foreign call in argument",
                Quantity + Abs + "fn cost(q: Quantity) -> Int {\n    return q\n}\n\nfn main() {\n    print(\"{cost(Abs(-3))}\")\n}\n", DiagnosticCodes.UncheckedConversion,
                Underlined: "Abs(-3)"),
            new("checked argument",
                (Quantity + Abs + "fn cost(q: Quantity) -> Int {\n    return q\n}\n\nfn main() {\n    match Quantity.from(Abs(-3)) {\n        Ok(q) => print(\"{cost(q)}\")\n        Err(problem) => print(problem)\n    }\n}\n")),
        ];

        foreach (DiagnosticCase row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            row.CheckResult();
        }
    }

    private static async Task A_binding_that_gives_back_a_range_type_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic plain = OnlyError(Quantity + "foreign \"System.Math\" {\n    fn Abs(n: Int) -> Quantity\n}\n", DiagnosticCodes.ForeignGivesRangeType);
        Check.Equal("Quantity", Underlined(plain), "underlined");
        Check.Contains("Bind it as giving back Int", plain.Message);
        Diagnostic wrapped = OnlyError(Quantity + "foreign \"System.Int64\" {\n    fn Parse(text: Text) -> Result<Quantity, ForeignError>\n}\n", DiagnosticCodes.ForeignGivesRangeType);
        Check.Equal("Quantity", Underlined(wrapped), "underlined inside Result");
        NoErrors((Quantity + "foreign \"System.Math\" {\n    fn Abs(n: Quantity) -> Int\n}\n\nfn main() {\n    let q: Quantity = 4\n    print(\"{Abs(q)}\")\n}\n"));
    }

    [Test]
    private static Task Invalid_ranges_report_diagnostics(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("declarations and uses", Invalid_range_type_declarations_and_uses_are_reported),
                ("rules and cycles", RangeNestedTests.Invalid_range_rules_and_cycles_are_refused),
            ], cancellationToken);

    private static async Task Invalid_range_type_declarations_and_uses_are_reported(CancellationToken cancellationToken)
    {
        string bump = "fn bump(mut n: Int) {\n    n += 1\n}\n\n";
        string grow = "fn grow(mut q: Quantity) {\n    q += 1\n}\n\n";
        DiagnosticCase[] cases =
        [
            new("record-style call",
                Quantity + "fn main() {\n    let q = Quantity(5)\n    print(\"{q}\")\n}\n", DiagnosticCodes.RangeTypeCalled,
                IncludeWarnings: true,
                Underlined: "Quantity",
                Message: "Quantity.from(...)"),
            new("unknown conversion",
                Quantity + "fn main() {\n    let q = Quantity.make(5)\n    print(\"{q}\")\n}\n", DiagnosticCodes.RangeTypeFunctionUnknown,
                IncludeWarnings: true,
                Underlined: "make",
                Fix: "from"),
            new("extra conversion argument",
                Quantity + "fn main() {\n    let q = Quantity.from(5, 6)\n    print(\"{q}\")\n}\n", DiagnosticCodes.WrongArgumentCount,
                IncludeWarnings: true,
                Message: "takes 1 argument"),
            new("text conversion argument",
                Quantity + "fn main() {\n    let q = Quantity.from(\"5\")\n    print(\"{q}\")\n}\n", DiagnosticCodes.TypeMismatch,
                IncludeWarnings: true,
                Underlined: "\"5\""),
            new("range passed to plain mut",
                Quantity + bump + "fn main() {\n    var q: Quantity = 3\n    bump(mut q)\n    print(\"{q}\")\n}\n", DiagnosticCodes.TypeMismatch,
                IncludeWarnings: true,
                Underlined: "q",
                Message: "changed in place with 'mut'"),
            new("plain passed to range mut",
                Quantity + grow + "fn main() {\n    var n = 3\n    grow(mut n)\n    print(\"{n}\")\n}\n", DiagnosticCodes.TypeMismatch,
                IncludeWarnings: true),
            new("range passed to range mut",
                Quantity + grow + "fn main() {\n    var q: Quantity = 3\n    grow(mut q)\n    print(\"{q}\")\n}\n",
                IncludeWarnings: true),
            new("a generic function may not put a plain number into a range variable",
                Quantity + "fn main() {\n    var n = 99\n    var q: Quantity = 5\n    swap(mut n, mut q)\n}\n\nfn swap<T>(mut a: T, mut b: T) {\n    let c = a\n    a = b\n    b = c\n}\n", DiagnosticCodes.TypeMismatch,
                IncludeWarnings: true),
            new("a plain number that fits goes into a range variable",
                Quantity + "fn main() {\n    var q: Quantity = 1\n    put(7, mut q)\n}\n\nfn put<T>(src: T, mut dst: T) {\n    dst = src\n}\n",
                IncludeWarnings: true),
            new("a generic function may change two variables of one range type",
                Quantity + "fn main() {\n    var n: Quantity = 9\n    var q: Quantity = 5\n    swap(mut n, mut q)\n}\n\nfn swap<T>(mut a: T, mut b: T) {\n    let c = a\n    a = b\n    b = c\n}\n",
                IncludeWarnings: true),
            new("list element mismatch",
                Quantity + "fn main() {\n    let plain: List<Int> = [1, 2]\n    let qs: List<Quantity> = plain\n    print(\"{qs.length}\")\n}\n", DiagnosticCodes.TypeMismatch,
                IncludeWarnings: true,
                Message: "declared as List<Quantity>"),
            new("text assigned to integer range",
                Quantity + "fn main() {\n    let q: Quantity = \"five\"\n    print(\"{q}\")\n}\n", DiagnosticCodes.TypeMismatch,
                IncludeWarnings: true,
                Message: "'q' is declared as Quantity, but this is Text"),
            new("list base",
                "type Few = List<Int> where value.length < 3\n", DiagnosticCodes.NotYetSupported,
                IncludeWarnings: true,
                Message: "A range type over List<Int>"),
            new("bool base",
                "type Yes = Bool where value\n", DiagnosticCodes.NotYetSupported,
                IncludeWarnings: true,
                Message: "A range type over Bool"),
            new("record base",
                "record Point {\n    x: Int\n}\n\ntype Right = Point where value.x > 0\n", DiagnosticCodes.NotYetSupported,
                IncludeWarnings: true,
                Message: "A range type over"),
            new("value outside a rule",
                "fn main() {\n    print(\"{value}\")\n}\n", DiagnosticCodes.NotYetSupported,
                IncludeWarnings: true),
            new("duplicate record name",
                Quantity + "record Quantity {\n    n: Int\n}\n", DiagnosticCodes.TypeDeclaredTwice,
                IncludeWarnings: true,
                Message: "the type 'Quantity'"),
            new("built-in name",
                "type Int = Int where value > 0\n", DiagnosticCodes.TypeDeclaredTwice,
                IncludeWarnings: true),
            new("lowercase name",
                "type quantity = Int where value > 0\n", DiagnosticCodes.NameStyle,
                IncludeWarnings: true,
                Message: "write 'Quantity'"),
            new("unknown function",
                "type Odd = Int where nosuch(value)\n", DiagnosticCodes.UnknownName,
                IncludeWarnings: true),
            new("unknown base type",
                "type Odd = Nope where value > 0\n", DiagnosticCodes.UnknownType,
                IncludeWarnings: true),
        ];

        foreach (DiagnosticCase row in cases)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            row.CheckResult();
        }
    }

    internal static async Task A_rule_follows_the_promise_rules(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic effect = RejectedWith(
            "fn noisy(n: Int) -> Bool {\n    print(\"n is {n}\")\n    return n > 0\n}\n\ntype Odd = Int where noisy(value)\n",
            DiagnosticCodes.PromiseHasSideEffect);
        Check.Equal("noisy", Underlined(effect), "underlined");
        Check.Contains("A type's rule can only call functions without side effects", effect.Message);
        Diagnostic dotnet = OnlyError(Abs + "type Small = Int where Abs(value) < 10\n", DiagnosticCodes.PromiseHasSideEffect);
        Check.Contains("A type's rule cannot call the .NET method 'Abs'", dotnet.Message);
        Diagnostic number = RejectedWith("type Weird = Int where value + 1\n", DiagnosticCodes.TypeMismatch);
        Check.Contains("The condition of 'where' must be a Bool", number.Message);
        Diagnostic result = RejectedWith("type Odd = Int where result > 0\n", DiagnosticCodes.ResultOutsideEnsures);
        Check.Contains("A type's rule is about 'value'", result.Message);
        Diagnostic old = RejectedWith("type Odd = Int where old(value) > 0\n", DiagnosticCodes.OldOutsideEnsures);
        Check.Equal("old", Underlined(old), "underlined");
        RejectedWith("type Odd = Int where amount > 0\n", DiagnosticCodes.UnknownName);
    }

    [Test]
    private static async Task The_parser_keeps_every_character_and_the_formatter_keeps_the_line(CancellationToken cancellationToken)
    {
        string source = await RangeKit.SampleAsync("shop", cancellationToken).ConfigureAwait(false);
        SyntaxTree tree = Parser.Parse(new SourceFile("shop.agni", source));
        Check.True(tree.Diagnostics.Count == 0, "the sample parses without problems");
        Check.Equal(source, Formatter.FormatText(source).Text, "the sample is in the standard layout");
        string messy = "type  Quantity=Int   where value>=1 and value<=1000\n";
        Check.Equal(Quantity.TrimEnd('\n') + "\n", Formatter.FormatText(messy).Text, "one standard layout");
        CheckedFile file = CheckText(Quantity);
        Check.True(file.RangeTypes.Single().Rule.Kind == SyntaxKind.BinaryExpression, "the rule is an ordinary expression");
    }
}
