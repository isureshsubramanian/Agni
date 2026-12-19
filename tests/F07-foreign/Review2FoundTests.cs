using Agni.Semantics;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.Foreign;

internal static class Review2FoundTests
{
    [Test]
    private static async Task D188_a_binding_picks_the_overload_whose_result_it_can_use(CancellationToken cancellationToken)
    {
        string text = "foreign \"System.Math\" {\n    fn BigMul(a: Int, b: Int) -> Int\n}\n\nfn main() {\n    print(\"{BigMul(3, 4)}\")\n}\n";
        await BindingKit.SameEverywhereAsync("review2-bigmul", text, "12\n", 0, null, cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task A_console_binding_prints_in_the_same_place_interpreted_and_compiled(CancellationToken cancellationToken)
    {
        string text = "foreign \"System.Console\" {\n    fn WriteLine(line: Text)\n}\n\nfn main() {\n    print(\"a\")\n    WriteLine(\"b\")\n    print(\"c\")\n}\n";
        await BindingKit.SameEverywhereAsync("review2-console", text, "a\nb\nc\n", 0, null, cancellationToken).ConfigureAwait(false);
    }
}
