using Agni.TestRunner;

namespace Agni.Tests.Tooling;

internal static class PromiseMatchFormatTests
{
    [Test]
    private static async Task Promise_match_arms_are_indented_and_the_brace_aligns_with_the_promise(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        const string input = """
            fn find() -> Int?
                ensures match result {
                Some(found) => match Some(found) {
                   Some(n) => n == 1
                   None => false
               }
               None => false
            }
            {
                return Some(1)
            }
            """;
        const string expected = """
            fn find() -> Int?
                ensures match result {
                    Some(found) => match Some(found) {
                        Some(n) => n == 1
                        None => false
                    }
                    None => false
                }
            {
                return Some(1)
            }
            """;
        string formatted = FormatterKit.Format(input);
        Check.Equal(expected + "\n", formatted, "match indentation");
        Check.Equal(formatted, FormatterKit.Format(formatted), "formatting a second time is stable");
    }
}
