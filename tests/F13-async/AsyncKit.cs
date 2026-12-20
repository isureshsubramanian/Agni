using Agni.Tests.Foreign;
using Agni.Tests.Foundation;

namespace Agni.Tests.Async;

internal static class AsyncKit
{
    public const string Load = "async fn load() -> Int {\n    return 5\n}\n\n";

    public const string Save = "async fn save(ok: Bool) -> Result<Nothing, Text> {\n    if ok {\n        return Ok()\n    }\n\n    return Err(\"disk full\")\n}\n\n";

    public const string Delay = "foreign \"System.Threading.Tasks.Task\" {\n    async fn Delay(milliseconds: Int) -> Result<Nothing, ForeignError>\n}\n\n";

    public static string SamplePath(string name) => Path.Combine(Repo.Root, "tests", "F13-async", "Samples", name + ".agni");

    public static Task<string> SampleAsync(string name, CancellationToken cancellationToken) =>
        File.ReadAllTextAsync(SamplePath(name), cancellationToken);

    public static async Task SampleRunsAsync(string name, string expected, CancellationToken cancellationToken)
    {
        string source = await SampleAsync(name, cancellationToken).ConfigureAwait(false);
        await BindingKit.SameEverywhereAsync("f13" + name.Replace("-", string.Empty, StringComparison.Ordinal), source, expected, 0, null, cancellationToken).ConfigureAwait(false);
    }

    public static Task RunsAsync(string name, string source, string expected, CancellationToken cancellationToken) =>
        BindingKit.SameEverywhereAsync("f13" + name, source, expected, 0, null, cancellationToken);

    public static Task StopsAsync(string name, string source, string expected, string stop, CancellationToken cancellationToken) =>
        BindingKit.SameEverywhereAsync("f13" + name, source, expected, 70, stop, cancellationToken);
}
