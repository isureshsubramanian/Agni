using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using Agni.Emit;
using Agni.Runtime;
using Agni.TestRunner;
using Agni.Tests.Foreign;
using Agni.Tests.Functions;
using Agni.Tests.RuntimeChecks;
using static Agni.Tests.Examples.ExamplesKit;

namespace Agni.Tests.Keepers;

internal static class KeeperEmitTests
{
    private const string FileName = "keepers.agni";

    private const string Stock =
        "keeper Stock {\n    var on_hand: Int\n    var reserved: Int\n\n    invariant on_hand >= 0\n    invariant reserved <= on_hand\n\n"
        + "    fn available() -> Int {\n        return on_hand - reserved\n    }\n\n    mut fn take(count: Int) {\n        on_hand -= count\n    }\n}\n\n";

    private const string Make = "    let stock = Stock(on_hand: 10, reserved: 0)\n";

    private const string Tally =
        "keeper Tally {\n    var n: Int\n\n    mut fn take(k: Int)\n        requires k <= n\n        ensures n == old(n) - k\n    {\n        n -= k\n    }\n}\n\n";

    private static readonly string PublicStock =
        "pub keeper Stock {\n    var on_hand: Int\n    var names: List<Text>\n\n    invariant on_hand >= 0\n\n"
        + "    fn count() -> Int {\n        return on_hand\n    }\n\n    mut fn take(n: Int) {\n        on_hand -= n\n    }\n}\n\n"
        + Intent("Makes a stock with the given number of items.") + "pub fn make(count: Int) -> Stock {\n    return Stock(on_hand: count, names: [])\n}\n\n"
        + Intent("Gives the number of items in the stock.") + "pub fn level(stock: Stock) -> Int {\n    return with stock {\n        stock.count()\n    }\n}\n\n";

    [Test(Smoke = true)]
    private static async Task Compiled_and_interpreted_agree(CancellationToken cancellationToken)
    {
        (string Name, string Source, bool Sorted)[] rows =
        [
            ("fields and keeper functions inside a visit",
                Stock + "fn main() {\n" + Make + "    with stock {\n        mut stock.take(3)\n        stock.reserved = 1\n        stock.on_hand += 2\n"
                + "        print(\"{stock.available()} {stock.on_hand}\")\n    }\n}\n", false),
            ("with gives a value, also as an if branch and after return",
                Stock + "fn level(stock: Stock) -> Int {\n    return with stock {\n        stock.on_hand\n    }\n}\n\n"
                + "fn pick(stock: Stock, big: Bool) -> Int {\n    let n = if big {\n        with stock {\n            stock.on_hand * 2\n        }\n    } else {\n        0\n    }\n    return n\n}\n\n"
                + "fn main() {\n" + Make + "    let twice = with stock {\n        mut stock.take(4)\n        stock.on_hand * 2\n    }\n"
                + "    print(\"{twice} {level(stock)} {pick(stock, true)} {pick(stock, false)}\")\n}\n", false),
            ("one shared handle inside a record and a list, and two keepers in one visit",
                "keeper Counter {\n    var n: Int\n}\n\nrecord Holder {\n    counter: Counter\n}\n\n"
                + "fn bump(c: Counter) {\n    with c {\n        c.n += 1\n    }\n}\n\n"
                + "fn move(from: Counter, to: Counter, count: Int) {\n    with to, from {\n        from.n -= count\n        to.n += count\n    }\n}\n\n"
                + "fn main() {\n    let a = Counter(n: 0)\n    let b = Counter(n: 10)\n    let holder = Holder(counter: a)\n    let all = [a, a]\n    bump(a)\n"
                + "    let inner = holder.counter\n    bump(inner)\n    let first = all[0]\n    bump(first)\n    move(b, a, 4)\n"
                + "    let seen = with a, b {\n        \"{a.n} {b.n}\"\n    }\n    print(seen)\n}\n", false),
            ("lists kept in a keeper change in place and keep values read out",
                "keeper Log {\n    var items: List<Int>\n    var names: List<Text>\n}\n\n"
                + "fn main() {\n    let start = [1]\n    let log = Log(items: start, names: [\"a\"])\n    let before = with log {\n        mut log.items.push(2)\n        mut log.names.push(\"b\")\n        log.items\n    }\n"
                + "    for i in 3..6 {\n        with log {\n            mut log.items.push(i)\n        }\n    }\n    let after = with log {\n        log.items\n    }\n"
                + "    let names = with log {\n        log.names.length\n    }\n    print(\"{start} {before} {after} {names}\")\n}\n", false),
            ("invariants and a keeper function's own promises hold",
                "fn ordered(low: Int, high: Int) -> Bool {\n    return low <= high\n}\n\n"
                + "keeper Span {\n    var low: Int\n    var high: Int\n\n    invariant ordered(low, high)\n\n"
                + "    mut fn widen(by: Int) {\n        low -= by\n        high += by\n    }\n}\n\n" + Tally
                + "fn main() {\n    let span = Span(low: 2, high: 3)\n    with span {\n        mut span.widen(2)\n        print(\"{span.low} {span.high}\")\n    }\n"
                + "    let tally = Tally(n: 5)\n    with tally {\n        mut tally.take(2)\n        print(\"{tally.n}\")\n    }\n}\n", false),
            ("every way out of a visit releases the keeper",
                Stock + "fn take_some(stock: Stock, count: Int) -> Bool {\n    with stock {\n        if count > stock.on_hand {\n            return false\n        }\n"
                + "        mut stock.take(count)\n        return true\n    }\n}\n\n"
                + "fn half(n: Int) -> Int? {\n    if n % 2 == 0 {\n        return Some(n / 2)\n    }\n    return None\n}\n\n"
                + "fn take_half(stock: Stock, n: Int) -> Int? {\n    with stock {\n        let count = half(n)?\n        mut stock.take(count)\n        return Some(stock.on_hand)\n    }\n}\n\n"
                + "fn main() {\n" + Make + "    print(\"{take_some(stock, 4)} {take_some(stock, 40)} {take_half(stock, 3)} {take_half(stock, 2)}\")\n"
                + "    var rounds = 0\n    while true {\n        with stock {\n            if stock.on_hand < 2 {\n                break\n            }\n            mut stock.take(2)\n        }\n        rounds += 1\n    }\n"
                + "    for i in 0..4 {\n        with stock {\n            if i % 2 == 0 {\n                continue\n            }\n            stock.on_hand += i\n        }\n    }\n"
                + "    let last = with stock {\n        stock.on_hand\n    }\n    print(\"{rounds} {last}\")\n}\n", false),
            ("keepers visited from parallel items",
                "keeper Counter {\n    var n: Int\n}\n\nfn add(c: Counter, k: Int) -> Int {\n    var done = 0\n    for i in 0..1000 {\n        with c {\n            c.n += k\n        }\n        done += 1\n    }\n    return done\n}\n\n"
                + "async fn main() {\n    let c = Counter(n: 0)\n    let (a, b) = await parallel { add(c, 1), add(c, 2) }\n    let (x, y) = await parallel { add(c, 3), add(c, 4) }\n"
                + "    let total = with c {\n        c.n\n    }\n    print(\"{a + b + x + y} {total}\")\n}\n", false),
            ("a new keeper that breaks its invariant stops",
                Stock + "fn main() {\n    print(\"start\")\n    let stock = Stock(on_hand: -1, reserved: 0)\n    print(\"made\")\n}\n", false),
            ("a visit that breaks the invariant stops when it ends",
                Stock + "fn hold(stock: Stock) {\n    with stock {\n        stock.reserved = 20\n        return\n    }\n}\n\nfn main() {\n" + Make
                + "    with stock {\n        mut stock.take(4)\n    }\n    print(\"took\")\n    hold(stock)\n    print(\"left\")\n}\n", false),
            ("a keeper function's requires on a field stops at the call",
                Tally + "fn main() {\n    let tally = Tally(n: 1)\n    with tally {\n        mut tally.take(2)\n    }\n    print(\"left\")\n}\n", false),
        ];
        foreach (var row in rows)
        {
            await TestRows.RunAsync(row.Name, token => AgreeAsync(row.Source, row.Sorted, token), cancellationToken).ConfigureAwait(false);
        }
    }

    [Test]
    private static Task Keeper_class_shape_from_csharp(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("a pub keeper is a sealed public class whose fields and members C# cannot reach", Public_keeper_shows_only_its_class),
                ("a keeper that is not pub is not public in .NET", Private_keeper_class_is_internal),
                ("a pub function taking a keeper refuses null from C#", Pub_function_refuses_a_null_keeper),
            ],
            cancellationToken);

    [Test]
    private static Task Keeper_functions_emitted(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("keeper functions are instance methods of the keeper class", Keeper_functions_are_instance_methods),
                ("a keeper function with promises keeps its checks in the keeper class", Keeper_function_with_promises_has_a_checked_entry),
                ("visits enter and leave through the runtime", Visits_call_enter_and_leave),
                ("keeper functions run when C# calls through a pub function", Keeper_functions_run_through_pub_functions),
                ("a push on a kept list changes it in place without marking it shared", Kept_list_push_does_not_share),
            ],
            cancellationToken);

    private static async Task AgreeAsync(string source, bool sorted, CancellationToken cancellationToken)
    {
        CoreKit.Run interpreted = await CoreKit.RunAsync(source, cancellationToken, path: FileName).ConfigureAwait(false);
        using CodeGenKit kit = CodeGenKit.Open("f30emit");
        ProgramFiles files = await kit.CompileOrFailAsync(source, FileName, cancellationToken).ConfigureAwait(false);
        ProcessResult run = await kit.RunAsync(files, cancellationToken).ConfigureAwait(false);
        Check.Equal(interpreted.Result.ExitCode, run.ExitCode, "compiled exit code. " + run.Error);
        Check.Equal(Lines(interpreted.Output, sorted), Lines(run.Output, sorted), "what the compiled program printed");
        string stop = interpreted.Result.StopMessage is { } message ? message.TrimEnd('\n') + "\n" : string.Empty;
        Check.Equal(stop, run.Error, "standard error");
    }

    private static string Lines(string output, bool sorted) =>
        sorted ? string.Join("\n", output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal)) : output;

    private static async Task WithProgramAsync(string source, Action<Assembly, Type> use, CancellationToken cancellationToken)
    {
        const string Name = "f30shape";
        using CodeGenKit kit = CodeGenKit.Open(Name);
        ProgramFiles files = await kit.CompileOrFailAsync(source, Name + ".agni", cancellationToken).ConfigureAwait(false);
        byte[] image = await File.ReadAllBytesAsync(files.ProgramPath, cancellationToken).ConfigureAwait(false);
        var context = new AssemblyLoadContext(Name, isCollectible: true);
        try
        {
            using var stream = new MemoryStream(image);
            Assembly program = context.LoadFromStream(stream);
            use(program, program.GetType(Name) ?? throw new CheckFailedException("the program has no class " + Name));
        }
        finally
        {
            context.Unload();
        }
    }

    private static object? Call(Type type, string function, params object?[] arguments)
    {
        MethodInfo method = type.GetMethod(function, BindingFlags.Public | BindingFlags.Static)
            ?? throw new CheckFailedException("the pub function " + function + " is not public in .NET");
        try
        {
            return method.Invoke(null, arguments);
        }
        catch (TargetInvocationException wrapped) when (wrapped.InnerException is { } inner)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(inner).Throw();
            throw;
        }
    }

    private const BindingFlags Everything = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static Type KeeperClass(Type program, string name) =>
        program.GetNestedType(name, BindingFlags.Public | BindingFlags.NonPublic) ?? throw new CheckFailedException("the keeper " + name + " is not a .NET class");

    private static Task Public_keeper_shows_only_its_class(CancellationToken cancellationToken) =>
        WithProgramAsync(
            PublicStock + "fn main() {}\n",
            (_, program) =>
            {
                Type stock = KeeperClass(program, "Stock");
                Check.True(stock.IsNestedPublic, "a pub keeper is a public class");
                Check.True(stock.IsSealed && stock.IsClass, "the keeper class is sealed");
                Check.Equal(typeof(AgniKeeper), stock.BaseType, "the keeper class derives from AgniKeeper");
                FieldInfo[] fields = stock.GetFields(Everything);
                Check.SameItems(["names", "on_hand"], fields.Select(static f => f.Name).Order(StringComparer.Ordinal).ToArray(), "the keeper's fields");
                Check.True(fields.All(static f => f.IsPrivate && !f.IsStatic && !f.IsInitOnly), "every field is private and changeable");
                Check.Equal(typeof(long), fields.Single(static f => f.Name == "on_hand").FieldType, "an Int field is a long");
                Check.Equal(0, stock.GetConstructors(BindingFlags.Public | BindingFlags.Instance).Length, "C# cannot make a keeper without its checks");
                Check.Equal(0, stock.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Length, "the keeper class has no public members");
                Check.True(stock.GetMethods(Everything).All(static m => m.IsAssembly), "keeper functions and field helpers stay inside the program");
                Check.True(program.GetMethod("make", BindingFlags.Public | BindingFlags.Static)!.ReturnType == stock, "a pub function gives the keeper class");
            },
            cancellationToken);

    private static Task Private_keeper_class_is_internal(CancellationToken cancellationToken) =>
        WithProgramAsync(
            "keeper Box {\n    var n: Int\n}\n\nfn main() {\n    let box = Box(n: 1)\n    with box {\n        print(\"{box.n}\")\n    }\n}\n",
            (_, program) =>
            {
                Type box = KeeperClass(program, "Box");
                Check.True(box.IsNestedAssembly, "a keeper that is not pub is internal");
                Check.Equal(typeof(AgniKeeper), box.BaseType, "it still derives from AgniKeeper");
                Check.True(box.GetFields(Everything).All(static f => f.IsPrivate), "its fields are private");
            },
            cancellationToken);

    private static Task Pub_function_refuses_a_null_keeper(CancellationToken cancellationToken) =>
        WithProgramAsync(
            PublicStock + "fn main() {}\n",
            (_, program) =>
            {
                StopCapture.NotStopped(() => Check.Equal(4L, Call(program, "level", Call(program, "make", 4L)), "a keeper made by a pub function passes"));
                (string message, int code) = StopCapture.Stopped(() => Call(program, "level", [null]));
                Check.Equal(70, code, "exit code");
                Check.Equal("Agni stopped the program: the caller gave null for the keeper stock of level at f30shape.agni:22:14\n", message, "the stop names the parameter");
                (string made, int madeCode) = StopCapture.Stopped(() => Call(program, "make", -1L));
                Check.Equal(70, madeCode, "exit code of the broken keeper");
                Check.Equal("Agni stopped the program: a new stock broke its promise invariant on_hand >= 0 at f30shape.agni:18:12\n", made, "a pub function cannot give a broken keeper");
            },
            cancellationToken);

    private static Task Keeper_functions_are_instance_methods(CancellationToken cancellationToken) =>
        WithProgramAsync(
            Stock + "fn main() {\n" + Make + "    with stock {\n        mut stock.take(3)\n        print(\"{stock.available()}\")\n    }\n}\n",
            (_, program) =>
            {
                Type stock = KeeperClass(program, "Stock");
                MethodInfo take = stock.GetMethod("take", Everything) ?? throw new CheckFailedException("take is not a method of Stock");
                MethodInfo available = stock.GetMethod("available", Everything) ?? throw new CheckFailedException("available is not a method of Stock");
                Check.True(!take.IsStatic && !available.IsStatic, "keeper functions are instance methods");
                Check.SameItems(["count"], take.GetParameters().Select(static p => p.Name!).ToArray(), "the keeper is the receiver, not a parameter");
                Check.Equal(typeof(void), take.ReturnType, "a mut fn gives nothing");
                Check.Equal(typeof(long), available.ReturnType, "fn available gives a long");
                Check.True(program.GetMethods(Everything).All(static m => !m.Name.Contains("Stock.", StringComparison.Ordinal)), "the program class holds no keeper functions");
            },
            cancellationToken);

    private static Task Keeper_function_with_promises_has_a_checked_entry(CancellationToken cancellationToken) =>
        WithProgramAsync(
            "pub " + Tally.Replace("    mut fn take", "    " + Intent("Takes some away.") + "    pub mut fn take", StringComparison.Ordinal) + "fn main() {\n    let tally = Tally(n: 5)\n    with tally {\n        mut tally.take(2)\n    }\n}\n",
            (_, program) =>
            {
                Type tally = KeeperClass(program, "Tally");
                MethodInfo[] methods = [.. tally.GetMethods(Everything).Where(static m => m.Name.EndsWith("take", StringComparison.Ordinal))];
                Check.True(methods.Length >= 1 && methods.All(static m => !m.IsStatic && m.IsAssembly), "take and any checked entry are internal instance methods");
                string[] left = [.. program.GetMethods(Everything).Select(static m => m.Name).Where(static n => n.Contains("Tally.take", StringComparison.Ordinal))];
                Check.True(left.All(static n => !string.Equals(n, "Tally.take", StringComparison.Ordinal) && !string.Equals(n, "$body$Tally.take", StringComparison.Ordinal)), "take itself is not in the program class: " + string.Join(", ", left));
            },
            cancellationToken);

    private static async Task Visits_call_enter_and_leave(CancellationToken cancellationToken)
    {
        using CodeGenKit kit = CodeGenKit.Open("f30calls");
        ProgramFiles files = await kit.CompileOrFailAsync(
            Stock + "fn main() {\n" + Make + "    with stock {\n        mut stock.take(3)\n    }\n}\n", "f30calls.agni", cancellationToken).ConfigureAwait(false);
        using var pe = new PEReader(File.OpenRead(files.ProgramPath));
        MetadataReader reader = pe.GetMetadataReader();
        var calls = new SortedSet<string>(StringComparer.Ordinal);
        foreach (MemberReferenceHandle handle in reader.MemberReferences)
        {
            MemberReference member = reader.GetMemberReference(handle);
            if (member.Parent.Kind == HandleKind.TypeReference)
            {
                string owner = reader.GetString(reader.GetTypeReference((TypeReferenceHandle)member.Parent).Name);
                if (owner is "AgniKeeper" or "AgniGuard" or "KeeperChecks")
                {
                    calls.Add(owner + "." + reader.GetString(member.Name));
                }
            }
        }

        Check.SameItems(["AgniGuard..ctor", "AgniGuard.Enter", "AgniGuard.Failed", "AgniGuard.Leave", "AgniGuard.PassOn", "AgniKeeper..ctor", "KeeperChecks.Made", "KeeperChecks.Visit"], calls.ToArray(), "the runtime calls of a visit");
        ProcessResult run = await kit.RunAsync(files, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, run.ExitCode, "exit code. " + run.Error);
    }

    private static async Task Kept_list_push_does_not_share(CancellationToken cancellationToken)
    {
        int none = await ShareCallsInMainAsync(0, "[1]\n", cancellationToken).ConfigureAwait(false);
        int three = await ShareCallsInMainAsync(3, "[1, 2, 3, 4]\n", cancellationToken).ConfigureAwait(false);
        Check.Equal(none, three, "pushes on a kept list add no share marks");
    }

    private static async Task<int> ShareCallsInMainAsync(int pushes, string printed, CancellationToken cancellationToken)
    {
        string source = "keeper Log {\n    var items: List<Int>\n}\n\nfn main() {\n    let log = Log(items: [1])\n    with log {\n"
            + string.Concat(Enumerable.Range(2, pushes).Select(static n => "        mut log.items.push(" + n.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")\n"))
            + "        print(\"in\")\n    }\n    let seen = with log {\n        log.items\n    }\n    print(\"{seen}\")\n}\n";
        using CodeGenKit kit = CodeGenKit.Open("f30push");
        ProgramFiles files = await kit.CompileOrFailAsync(source, "f30push.agni", cancellationToken).ConfigureAwait(false);
        int calls = 0;
        using (var pe = new PEReader(File.OpenRead(files.ProgramPath)))
        {
            MetadataReader reader = pe.GetMetadataReader();
            var shares = new HashSet<int>();
            foreach (MemberReferenceHandle handle in reader.MemberReferences)
            {
                if (reader.GetString(reader.GetMemberReference(handle).Name) == "Share")
                {
                    shares.Add(System.Reflection.Metadata.Ecma335.MetadataTokens.GetToken(handle));
                }
            }

            MethodDefinition main = reader.MethodDefinitions.Select(reader.GetMethodDefinition).Single(m => reader.GetString(m.Name) == "main");
            byte[] code = pe.GetMethodBody(main.RelativeVirtualAddress).GetILBytes() ?? [];
            for (int i = 0; i + 4 < code.Length; i++)
            {
                if ((code[i] == 0x28 || code[i] == 0x6F) && shares.Contains(BitConverter.ToInt32(code, i + 1)))
                {
                    calls++;
                }
            }
        }

        ProcessResult run = await kit.RunAsync(files, cancellationToken).ConfigureAwait(false);
        Check.Equal("in\n" + printed, run.Output, "what the program printed. " + run.Error);
        return calls;
    }

    private static Task Keeper_functions_run_through_pub_functions(CancellationToken cancellationToken) =>
        WithProgramAsync(
            PublicStock + Intent("Takes items from the stock.") + "pub fn take_from(stock: Stock, n: Int) -> Int {\n    return with stock {\n        mut stock.take(n)\n        stock.count()\n    }\n}\n\nfn main() {}\n",
            (_, program) =>
            {
                object? stock = Call(program, "make", 10L);
                StopCapture.NotStopped(() => Check.Equal(7L, Call(program, "take_from", stock, 3L), "the keeper function changed the field"));
                StopCapture.NotStopped(() => Check.Equal(7L, Call(program, "level", stock), "the change stays in the keeper"));
                (string message, int code) = StopCapture.Stopped(() => Call(program, "take_from", stock, 8L));
                Check.Equal(70, code, "exit code");
                Check.True(message.StartsWith("Agni stopped the program: a visit to stock broke its promise invariant on_hand >= 0 at f30shape.agni:", StringComparison.Ordinal), "the invariant is checked when the visit ends: " + message);
            },
            cancellationToken);
}
