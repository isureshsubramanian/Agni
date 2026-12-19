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
    private static async Task Outside_data_given_straight_to_a_range_type_is_an_unchecked_conversion(CancellationToken cancellationToken)
    {
        NoErrors(await RangeKit.SampleAsync("shop", cancellationToken).ConfigureAwait(false));
        Diagnostic error = OnlyError(Quantity + Parse + "fn main() {\n    let q: Quantity = Parse(\"5\").unwrap()\n    print(\"{q}\")\n}\n", DiagnosticCodes.UncheckedConversion);
        Check.Equal("Parse(\"5\").unwrap()", Underlined(error), "underlined");
        Check.Contains("comes straight from the .NET method 'Parse'", error.Message);
        Check.Contains("Quantity.from(...)", error.Message);
    }

    [Test]
    private static async Task An_unchecked_conversion_is_found_behind_question_marks_brackets_and_arguments(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic passed = OnlyError(
            Quantity + Parse + "fn read(text: Text) -> Result<Quantity, ForeignError> {\n    return Ok((Parse(text)?))\n}\n",
            DiagnosticCodes.UncheckedConversion);
        Check.Equal("(Parse(text)?)", Underlined(passed), "underlined");
        Diagnostic argument = OnlyError(
            Quantity + Abs + "fn cost(q: Quantity) -> Int {\n    return q\n}\n\nfn main() {\n    print(\"{cost(Abs(-3))}\")\n}\n",
            DiagnosticCodes.UncheckedConversion);
        Check.Equal("Abs(-3)", Underlined(argument), "underlined");
        NoErrors((Quantity + Abs + "fn cost(q: Quantity) -> Int {\n    return q\n}\n\nfn main() {\n    match Quantity.from(Abs(-3)) {\n        Ok(q) => print(\"{cost(q)}\")\n        Err(problem) => print(problem)\n    }\n}\n"));
    }

    [Test(Smoke = true)]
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
    private static async Task Calling_the_type_like_a_record_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith(Quantity + "fn main() {\n    let q = Quantity(5)\n    print(\"{q}\")\n}\n", DiagnosticCodes.RangeTypeCalled);
        Check.Equal("Quantity", Underlined(error), "underlined");
        Check.Contains("Quantity.from(...)", error.Message);
    }

    [Test]
    private static async Task A_range_type_has_only_the_from_conversion(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith(Quantity + "fn main() {\n    let q = Quantity.make(5)\n    print(\"{q}\")\n}\n", DiagnosticCodes.RangeTypeFunctionUnknown);
        Check.Equal("make", Underlined(error), "underlined");
        Check.Equal("from", error.Fixes.Single().Edits.Single().Replacement, "fix");
        Check.True(!error.Fixes.Single().IsMachineSafe, "the fix changes what the line gives back, so it is not machine-safe");
        Diagnostic count = RejectedWith(Quantity + "fn main() {\n    let q = Quantity.from(5, 6)\n    print(\"{q}\")\n}\n", DiagnosticCodes.WrongArgumentCount);
        Check.Contains("takes 1 argument", count.Message);
        Diagnostic text = RejectedWith(Quantity + "fn main() {\n    let q = Quantity.from(\"5\")\n    print(\"{q}\")\n}\n", DiagnosticCodes.TypeMismatch);
        Check.Equal("\"5\"", Underlined(text), "underlined");
    }

    [Test(Smoke = true)]
    private static async Task A_rule_follows_the_promise_rules(CancellationToken cancellationToken)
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
    private static async Task A_range_variable_cannot_be_changed_in_place_as_its_plain_base(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string bump = "fn bump(mut n: Int) {\n    n += 1\n}\n\n";
        Diagnostic error = RejectedWith(Quantity + bump + "fn main() {\n    var q: Quantity = 3\n    bump(mut q)\n    print(\"{q}\")\n}\n", DiagnosticCodes.TypeMismatch);
        Check.Equal("q", Underlined(error), "underlined");
        Check.Contains("changed in place with 'mut'", error.Message);
        string grow = "fn grow(mut q: Quantity) {\n    q += 1\n}\n\n";
        RejectedWith(Quantity + grow + "fn main() {\n    var n = 3\n    grow(mut n)\n    print(\"{n}\")\n}\n", DiagnosticCodes.TypeMismatch);
        Accepted(CheckText(Quantity + grow + "fn main() {\n    var q: Quantity = 3\n    grow(mut q)\n    print(\"{q}\")\n}\n"));
    }

    [Test]
    private static async Task Types_inside_lists_and_absent_values_must_match_exactly(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic list = RejectedWith(Quantity + "fn main() {\n    let plain: List<Int> = [1, 2]\n    let qs: List<Quantity> = plain\n    print(\"{qs.length}\")\n}\n", DiagnosticCodes.TypeMismatch);
        Check.Contains("declared as List<Quantity>", list.Message);
        Diagnostic text = RejectedWith(Quantity + "fn main() {\n    let q: Quantity = \"five\"\n    print(\"{q}\")\n}\n", DiagnosticCodes.TypeMismatch);
        Check.Contains("'q' is declared as Quantity, but this is Text", text.Message);
    }

    [Test]
    private static async Task What_is_not_decided_yet_is_refused_as_not_yet_supported(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Contains("without a 'where' rule", RejectedWith("type Count = Int\n\nfn main() {\n    let c: Count = 3\n    print(\"{c}\")\n}\n", DiagnosticCodes.NotYetSupported).Message);
        Check.Contains("A range type over List<Int>", RejectedWith("type Few = List<Int> where value.length < 3\n", DiagnosticCodes.NotYetSupported).Message);
        Check.Contains("A range type over Bool", RejectedWith("type Yes = Bool where value\n", DiagnosticCodes.NotYetSupported).Message);
        Check.Contains("A range type over Quantity", RejectedWith(Quantity + "type Small = Quantity where value < 10\n", DiagnosticCodes.NotYetSupported).Message);
        RejectedWith("fn main() {\n    print(\"{value}\")\n}\n", DiagnosticCodes.NotYetSupported);
        RejectedWith("type Count = Int\n\nfn main() {\n    let c = Count(3)\n    print(\"{c}\")\n}\n", DiagnosticCodes.NotYetSupported);
    }

    [Test]
    private static async Task A_range_type_name_follows_the_type_name_rules(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic twice = RejectedWith(Quantity + "record Quantity {\n    n: Int\n}\n", DiagnosticCodes.TypeDeclaredTwice);
        Check.Contains("the type 'Quantity'", twice.Message);
        RejectedWith("type Int = Int where value > 0\n", DiagnosticCodes.TypeDeclaredTwice);
        Diagnostic style = RejectedWith("type quantity = Int where value > 0\n", DiagnosticCodes.NameStyle);
        Check.Contains("write 'Quantity'", style.Message);
        RejectedWith("type Odd = Int where nosuch(value)\n", DiagnosticCodes.UnknownName);
        RejectedWith("type Odd = Nope where value > 0\n", DiagnosticCodes.UnknownType);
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
