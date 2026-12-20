using Agni.Tests.Foundation;
using Agni.Tests.Functions;

namespace Agni.Tests.Ownership;

internal static class OwnershipKit
{
    public const string Order = "record Order {\n    total: Int\n    note: Text\n\n    mut fn add(cents: Int) {\n        total += cents\n    }\n}\n\n";

    public const string Functions = "fn add_line(mut order: Order, cents: Int) {\n    order.total += cents\n}\n\n"
        + "fn merge(mut into: Order, mut from: Order) {\n    into.total += from.total\n}\n\n"
        + "fn archive(owned order: Order) {\n    print(\"{order.total}\")\n}\n\n"
        + "fn show(order: Order) {\n    print(\"{order.total}\")\n}\n\n";

    public static string SamplePath(string name) => Path.Combine(Repo.Root, "tests", "F12-ownership", "Samples", "ownership-" + name + ".agni");

    public static Task<string> OwnershipSampleAsync(string name, CancellationToken cancellationToken) =>
        File.ReadAllTextAsync(SamplePath(name), cancellationToken);

    public static string WithMain(string body) => Order + Functions + "fn main() {\n" + body + "\n}\n";

    public static Task RunsAsync(string name, string source, string expected, CancellationToken cancellationToken) =>
        BehaviourKit.SameAsInterpreterAsync("own" + name, source, expected, 0, null, cancellationToken);
}
