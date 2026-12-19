using Agni.Core;
using Agni.Diagnostics;
using Agni.Syntax;
using Agni.Tests.Functions;
using Agni.TestRunner;
using static Agni.Tests.Promises.PromiseKit;

namespace Agni.Tests.Promises;

internal static class PromiseCoreTests
{
    [Test(Smoke = true)]
    private static async Task Promises_lower_to_helpers_checks_and_saved_values(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Check)[] cases =
        [
            ("helper functions", Each_promise_becomes_a_helper_function_and_is_listed_on_its_function),
            ("check placement", The_requires_check_sits_at_the_call_and_the_ensures_check_before_each_return),
            ("old values", Old_values_are_kept_when_the_function_starts),
        ];

        foreach (var row in cases)
        {
            await TestRows.RunAsync(row.Label, row.Check, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task Each_promise_becomes_a_helper_function_and_is_listed_on_its_function(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CoreProgram program = CoreKit.Lower(Withdraw + "fn main() {\n    print(\"{withdraw(10, 3)}\")\n}\n");
        CoreFunction withdraw = program.FindFunction("withdraw")!;
        Check.SameItems(
            ["Requires withdraw$requires$1 requires amount > 0", "Requires withdraw$requires$2 requires amount <= balance", "Ensures withdraw$ensures$1 ensures result == balance - amount"],
            withdraw.Promises.Select(p => $"{p.Kind} {p.Helper} {p.Text}"),
            "promises");
        CoreFunction helper = program.FindFunction("withdraw$ensures$1")!;
        Check.Equal("balance, amount, $result", string.Join(", ", helper.Parameters.Select(p => p.Name)), "helper parameters");
        Check.True(!helper.IsPublic, "helpers are not public");
        Check.Equal(CoreType.Bool, helper.ReturnType, "helpers give a Bool");
    }

    private static async Task The_requires_check_sits_at_the_call_and_the_ensures_check_before_each_return(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CoreProgram program = CoreKit.Lower(Withdraw + "fn main() {\n    print(\"{withdraw(10, 3)}\")\n}\n");
        string main = CoreKit.Printed(program, "main");
        Check.Contains("check requires (call withdraw$requires$1 10 3)", main);
        Check.Contains("check requires (call withdraw$requires$2 10 3)", main);
        string withdraw = CoreKit.Printed(program, "withdraw");
        Check.Contains("check ensures (call withdraw$ensures$1 balance amount $t1)", withdraw);
    }

    private static async Task Old_values_are_kept_when_the_function_starts(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CoreProgram program = CoreKit.Lower("fn grow(mut n: Int)\n    ensures n > old(n)\n{\n    n += 1\n}\n");
        CoreFunction grow = program.FindFunction("grow")!;
        Check.Equal("set $t1 = n", CorePrinter.Print(grow.Body[0]), "first statement keeps old(n)");
        Check.Equal("n, $old1", string.Join(", ", program.FindFunction("grow$ensures$1")!.Parameters.Select(p => p.Name)), "helper parameters");
    }

    [Test]
    private static async Task Promises_and_old_are_laid_out_by_the_formatter(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string messy = "fn grow(mut n: Int)\nensures   n >old( n )\n  ensures n>0\n{\n    n += 1\n}\n";
        string formatted = Formatter.Format(Parser.Parse(new SourceFile("a.agni", messy)));
        Check.Equal("fn grow(mut n: Int)\n    ensures n > old(n)\n    ensures n > 0\n{\n    n += 1\n}\n", formatted, "formatted");
    }

    [Test]
    private static async Task A_promise_parses_into_its_own_node(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = Parser.Parse(new SourceFile("a.agni", Withdraw));
        PromiseSyntax[] promises = [.. new FileSyntax(tree.Root).Functions.Single().Promises];
        Check.Equal(3, promises.Length, "promises");
        Check.True(promises[0].IsRequires && !promises[2].IsRequires, "kinds");
        Check.Equal(SyntaxKind.BinaryExpression, promises[2].Condition!.Kind, "condition");
        Check.Equal(0, tree.Diagnostics.Count, "no parser errors");
        SyntaxTree old = Parser.Parse(new SourceFile("a.agni", "fn f(mut n: Int)\n    ensures n == old(n\n{\n}\n"));
        Check.True(old.Diagnostics.Any(d => d.Code == DiagnosticCodes.MissingClosingBracket.Code || d.Code == DiagnosticCodes.MissingToken.Code), "a missing ')' after old is reported");
    }
}
