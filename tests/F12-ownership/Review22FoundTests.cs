using Agni.TestRunner;
using Agni.Tests.Functions;

namespace Agni.Tests.Ownership;

internal static class Review22FoundTests
{
    [Test(FullGate = true)]
    private static async Task Function_values_can_be_read_and_written_through_mut_parameters(CancellationToken cancellationToken)
    {
        (string Name, string Source, string Output)[] cases =
        [
            ("mutaction",
             """
             fn replace(mut x: fn(), next: fn()) {
                 x = x
                 x()
                 x = next
             }

             fn main() {
                 var action = fn() { print("first") }
                 replace(mut action, fn() { print("second") })
                 action()
             }
             """,
             "first\nsecond\n"),
            ("mutactionwithargs",
             """
             fn replace(mut x: fn(Int, Int), next: fn(Int, Int)) {
                 x(3, 4)
                 x = next
             }

             fn main() {
                 var action = fn(a: Int, b: Int) { print("{a} {b}") }
                 replace(mut action, fn(a: Int, b: Int) { print("{b} {a}") })
                 action(5, 6)
             }
             """,
             "3 4\n6 5\n"),
            ("mutfunc",
             """
             fn replace(mut x: fn() -> Int, next: fn() -> Int) -> Int {
                 let before = x()
                 x = next
                 return before
             }

             fn main() {
                 let replacement = 2
                 var compute = fn() -> Int { 1 }
                 let before = replace(mut compute, fn() -> Int { replacement })
                 print("{before} {compute()}")
             }
             """,
             "1 2\n"),
            ("mutfuncwithargs",
             """
             fn replace(mut x: fn(Int, Int) -> Int, next: fn(Int, Int) -> Int) -> Int {
                 let before = x(2, 3)
                 x = next
                 return before
             }

             fn main() {
                 var compute = fn(a: Int, b: Int) -> Int { a + b }
                 let before = replace(mut compute, fn(a: Int, b: Int) -> Int { a * b })
                 print("{before} {compute(4, 5)}")
             }
             """,
             "5 20\n"),
        ];

        foreach (var (name, source, output) in cases)
        {
            await BehaviourKit.SameAsInterpreterAsync(name, source, output, 0, null, cancellationToken).ConfigureAwait(false);
        }
    }
}
