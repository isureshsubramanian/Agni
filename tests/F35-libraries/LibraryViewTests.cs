using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Loader;
using Agni.Emit;
using Agni.Tests.Functions;
using Agni.Tests.Proved;
using Agni.Tests.RuntimeChecks;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.Libraries;

internal static class LibraryViewTests
{
    private const string ViewName = "viewlib";

    private static readonly string Note = new string('/', 2) + " Exposes a value to library consumers.\n";

    private static readonly string OrdersSource = Note + "pub type Qty = Int where value > 0\n\n"
        + Note + "pub interface Priced {\n    " + Note + "    fn cents() -> Int\n}\n\n"
        + Note + "pub record Line {\n    qty: Qty\n}\n\n"
        + "record Box: Priced {\n    each: Int\n    fn cents() -> Int { return each }\n}\n\n"
        + Note + "pub fn total_cents(line: Line) -> Int {\n    return line.qty\n}\n\n"
        + "fn main() {\n    print(\"{total_cents(Line(qty: 2))}\")\n}\n";

    private static readonly string ViewSource = Note + "pub type Qty = Int where value >= 0 and value <= 1_000\n\n"
        + Note + "pub type Cents = Int where value >= 0 and value <= 1_000_000\n\n"
        + "fn line_cents(qty: Qty, price: Cents) -> Int {\n    return qty * price\n}\n\n"
        + "fn add(a: Int, b: Int) -> Int {\n    return a + b\n}\n\n"
        + Note + "pub fn total_cents(qty: Qty, price: Cents) -> Int {\n    return line_cents(qty, price)\n}\n\n"
        + Note + "pub fn add_all(a: Int, b: Int) -> Int {\n    return add(a, b)\n}\n\n"
        + "fn main() {\n    print(\"{total_cents(3, 250)} {add_all(1, 2)}\")\n}\n";

    [Test]
    private static async Task Csharp_view_namespace_and_proved_checks(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Check)[] rows =
        [
            ("namespace and class names seen from C#", NamespaceAndClassNamesAsync),
            ("a proved check left out of pub-reached code", token => WithViewLibraryAsync(type =>
            {
                Check.Equal(0, CheckedArithmetic(type, "line_cents"), "line_cents is reached only through checked entries, so its proved multiplication check is left out");
                Check.Equal(750L, Invoke(type, "total_cents", 3L, 250L), "library result");
                (string message, int exitCode) = StopCapture.Stopped(() => Invoke(type, "total_cents", 5_000L, 1_000_000L));
                Check.Equal(70, exitCode, "stop exit code");
                Check.Contains("a value does not fit Qty where value >= 0 and value <= 1_000", message);
            }, token)),
            ("an unproved check kept", token => WithViewLibraryAsync(type =>
            {
                Check.Equal(1, CheckedArithmetic(type, "add"), "the unproved addition in add keeps its check");
                (string message, int exitCode) = StopCapture.Stopped(() => Invoke(type, "add_all", long.MaxValue, 1L));
                Check.Equal(70, exitCode, "stop exit code");
                Check.Contains("Agni stopped the program: whole-number overflow in 9223372036854775807 + 1 at " + ViewName + ".agni:", message);
            }, token)),
        ];

        foreach (var row in rows)
        {
            await TestRows.RunAsync(row.Label, row.Check, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task NamespaceAndClassNamesAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f35-view");
        Directory.CreateDirectory(Path.Combine(kit.Folder, "project"));
        Directory.CreateDirectory(Path.Combine(kit.Folder, "loose"));
        await kit.WriteAsync(Path.Combine("project", "agni.toml"), "name = \"pricing\"\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync(Path.Combine("project", "orders.agni"), OrdersSource, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync(Path.Combine("loose", "orders.agni"), OrdersSource, cancellationToken).ConfigureAwait(false);

        foreach ((string folder, string expectedNamespace) in new[] { ("project", "Pricing"), ("loose", string.Empty) })
        {
            ProcessResult built = await kit.AgniAsync(cancellationToken, "build", Path.Combine(folder, "orders.agni"), "--msbuild").ConfigureAwait(false);
            Check.Equal(0, built.ExitCode, folder + " build " + built.Error);
            string program = Path.Combine(kit.Folder, folder, "bin", "orders.dll");
            WithAssembly(program, assembly =>
            {
                string prefix = expectedNamespace.Length == 0 ? string.Empty : expectedNamespace + ".";
                Type orders = assembly.GetType(prefix + "orders") ?? throw new CheckFailedException(folder + ": the class " + prefix + "orders is missing");
                Check.Equal(expectedNamespace.Length == 0 ? null : expectedNamespace, orders.Namespace, folder + " namespace");
                Check.True(orders.IsPublic && orders.IsAbstract && orders.IsSealed, folder + ": orders is a public static class");
                Check.True(orders.GetMethod("total_cents", BindingFlags.Public | BindingFlags.Static) is not null, folder + ": total_cents is public");
                Check.Equal(prefix + "orders+Line", orders.GetNestedType("Line")?.FullName, folder + " record name");
                Type priced = assembly.GetType(prefix + "Priced") ?? throw new CheckFailedException(folder + ": the interface " + prefix + "Priced is missing");
                Check.True(priced.IsInterface && priced.IsPublic, folder + ": Priced is a public interface");
                if (expectedNamespace.Length > 0)
                {
                    Check.Equal<Type?>(null, assembly.GetType("orders"), "no class outside the namespace");
                }
            });
        }
    }

    private static async Task WithViewLibraryAsync(Action<Type> check, CancellationToken cancellationToken)
    {
        using CodeGenKit kit = CodeGenKit.Open(ViewName);
        ProgramFiles files = await kit.CompileOrFailAsync(ViewSource, ViewName + ".agni", cancellationToken).ConfigureAwait(false);
        WithAssembly(files.ProgramPath, assembly => check(assembly.GetType(ViewName) ?? throw new CheckFailedException("The program class is missing.")));
    }

    private static void WithAssembly(string path, Action<Assembly> action)
    {
        var context = new AssemblyLoadContext(Path.GetFileNameWithoutExtension(path), isCollectible: true);
        try
        {
            using var image = File.OpenRead(path);
            action(context.LoadFromStream(image));
        }
        finally
        {
            context.Unload();
        }
    }

    private static int CheckedArithmetic(Type type, string method) =>
        CompiledTests.CountCalls(
            type.GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)
                ?? throw new CheckFailedException("No method " + method),
            static called => called.DeclaringType?.Name == "CheckedInt" && called.Name is "Add" or "Subtract" or "Multiply" or "Negate");

    private static object? Invoke(Type type, string name, params object[] arguments)
    {
        MethodInfo method = type.GetMethod(name, BindingFlags.Public | BindingFlags.Static) ?? throw new CheckFailedException("No public entry for " + name);
        try
        {
            return method.Invoke(null, arguments);
        }
        catch (TargetInvocationException error) when (error.InnerException is { } cause)
        {
            ExceptionDispatchInfo.Capture(cause).Throw();
            throw;
        }
    }
}
