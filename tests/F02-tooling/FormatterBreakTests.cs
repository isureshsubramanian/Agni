using Agni.TestRunner;

namespace Agni.Tests.Tooling;

internal static class FormatterBreakTests
{
    [Test]
    private static async Task Formatter_keeps_a_break_after_an_operator_inside_parentheses(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Input = "fn main() {\n    let total = (first +\n        second)\n    show(total *\n        3)\n}\n";
        FormatterKit.Same(Input, Input);
    }

    [Test]
    private static async Task Formatter_keeps_a_break_before_a_dot_inside_parentheses(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Input = "fn main() {\n    let b = (a\n        .to_float())\n}\n";
        FormatterKit.Same(Input, Input);
    }
}
