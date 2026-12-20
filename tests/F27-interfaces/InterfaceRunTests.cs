using System.Reflection;
using System.Runtime.Loader;
using Agni.Core;
using Agni.Emit;
using Agni.Runtime;
using Agni.TestRunner;
using Agni.Tests.Functions;
using Agni.Tests.RuntimeChecks;

namespace Agni.Tests.Interfaces;

internal static class InterfaceRunTests
{
    private const string Shapes = """
        interface Shape {
            fn area(scale: Float) -> Float
                requires scale >= 0.0
                ensures result >= old(scale)
        }
        record Circle: Shape {
            fn area(scale: Float) -> Float
                ensures result == scale * 2.0
            {
                return scale * 2.0
            }
        }
        record Square: Shape {
            fn area(scale: Float) -> Float { return scale * 4.0 }
        }

        """;

    [Test]
    private static Task Interface_runs(CancellationToken cancellationToken) => CaseRows.RunAsync(
    [
        ("direct inherited promise agrees with compiled output", token => AgreesAsync("""
            interface Size {
                fn size() -> Int
                    ensures result >= 0
            }
            record Box: Size { fn size() -> Int { return 4 } }
            fn main() { print("{Box.size()}") }
            """, "4\n", token)),
        ("mixed list dispatch", token => AgreesAsync(Shapes + """
            fn main() {
                let shapes: List<Shape> = [Circle, Square]
                for i in 0..shapes.length { print("{shapes[i].area(2.0)}") }
            }
            """, "4.0\n8.0\n", token)),
        ("constrained dispatch through a list item", token => AgreesAsync(Shapes + """
            fn total<T: Shape>(shapes: List<T>) -> Float {
                var amount = 0.0
                for i in 0..shapes.length { amount += shapes[i].area(2.0) }
                return amount
            }
            fn main() {
                let shapes: List<Shape> = [Circle, Square]
                print("{total([Circle, Circle])} {total(shapes)}")
            }
            """, "8.0 12.0\n", token)),
        ("generic order and equality", token => AgreesAsync("""
            record Item { number: Int }
            fn same<T: Equal>(a: T, b: T) -> Bool { return a == b and not (a != b) }
            fn order<T: Ordered>(a: T, b: T) -> Bool { return a < b and b > a and a <= b and b >= a }
            fn sorted<T: Ordered>(items: List<T>) -> Bool {
                let ordered = sort(items)
                return is_sorted(ordered) and same_items(items, ordered)
            }
            fn in_order<T: Ordered>(items: List<T>) -> Bool { return is_sorted(items) }
            fn main() {
                print("{order(1, 2)} {order("", "𐀀")} {order(0.0 / 0.0, 1.0)}")
                print("{same(Item(number: 1), Item(number: 1))} {same([1, 2], [1, 3])}")
                print("{sorted([3, 1, 2])} {sorted([0.0 / 0.0, 2.0])}")
                print("{in_order([0.0 / 0.0])} {in_order([2.0])} {is_sorted([0.0 / 0.0])}")
            }
            """, "true true false\ntrue false\ntrue false\nfalse true false\n", token)),
        ("direct and widened return", token => AgreesAsync(Shapes + """
            fn make() -> Shape { return Square }
            fn main() {
                print("{Circle.area(3.0)}")
                print("{make().area(3.0)}")
            }
            """, "6.0\n12.0\n", token)),
        ("generic record receiver", token => AgreesAsync("""
            interface Counter { fn read() -> Int }
            record Box<T>: Counter {
                item: T
                count: Int
                fn read() -> Int { return count }
            }
            fn get(box: Counter) -> Int { return box.read() }
            fn main() {
                print("{get(Box(item: 7, count: 1))}")
                print("{get(Box(item: "item", count: 2))}")
            }
            """, "1\n2\n", token)),
        ("mutating interface receiver in a field", token => AgreesAsync("""
            interface Counter {
                mut fn grow()
                fn read() -> Int
            }
            record Count: Counter {
                count: Int
                mut fn grow() { count += 1 }
                fn read() -> Int { return count }
            }
            record Holder { counter: Counter }
            fn main() {
                var h = Holder(counter: Count(count: 4))
                let original = h
                mut h.counter.grow()
                print("{h.counter.read()} {original.counter.read()}")
            }
            """, "5 4\n", token)),
        ("receiver and argument evaluated once in order", token => AgreesAsync(Shapes + """
            fn make() -> Shape {
                print("receiver")
                return Circle
            }
            fn pick_scale() -> Float {
                print("argument")
                return 2.0
            }
            fn main() { print("{make().area(pick_scale())}") }
            """, "receiver\nargument\n4.0\n", token)),
        ("multiple interface guarantees have independent old snapshots", token => AgreesAsync("""
            interface First {
                mut fn update(mut n: Int)
                    ensures n == old(n) + 1
                    ensures n > old(n - 1)
            }
            interface Second {
                mut fn update(mut n: Int)
                    ensures n <= old(n + 2)
            }
            record Counter: First, Second {
                mut fn update(mut n: Int)
                    ensures n >= old(n)
                { n += 1 }
            }
            fn main() {
                var c: First = Counter
                var n = 4
                mut c.update(mut n)
                print("{n}")
            }
            """, "5\n", token)),
        ("interface-typed return from a record member", token => AgreesAsync(Shapes + """
            record Factory {
                fn make() -> Shape { return Square }
            }
            fn main() {
                let f = Factory
                print("{f.make().area(3.0)}")
            }
            """, "12.0\n", token)),
        ("print widened records", token => AgreesAsync("""
            interface Shape {}
            record Circle: Shape { radius: Float }
            record Label: Shape { text: Text }
            fn main() {
                let values: List<Shape> = [Circle(radius: 2.0), Label(text: "blue")]
                print("{values}")
            }
            """, "[Circle(radius: 2.0), Label(text: \"blue\")]\n", token)),
        ("dispatch through a record field", token => AgreesAsync(Shapes + """
            record Group { shape: Shape }
            fn main() {
                let group = Group(shape: Square)
                print("{group.shape.area(2.0)}")
            }
            """, "8.0\n", token)),
        ("one implementation, selected interface requirements", token => AgreesAsync("""
            interface Positive {
                fn read(n: Int) -> Int
                    requires n > 0
            }
            interface Negative {
                fn read(n: Int) -> Int
                    requires n < 0
            }
            record Number: Positive, Negative {
                fn read(n: Int) -> Int { return n }
            }
            fn main() {
                let positive: Positive = Number
                let negative: Negative = Number
                print("{positive.read(1)} {negative.read(-1)}")
            }
            """, "1 -1\n", token)),
        ("I1 through I5 with finite inputs", token => AgreesAsync(InterfaceSamples.Read("I1")
            + InterfaceSamples.Read("I2") + InterfaceSamples.Read("I3") + InterfaceSamples.Read("I4")
            + InterfaceSamples.Read("I5") + """
            fn main() {
                let disk = Circle(radius: 0.0)
                let tile = Square(side: 3.0)
                let mixed: List<Shape> = [disk, tile]
                print("{total_area([tile])} {total_mixed(mixed)} {largest([1, 5, 2])}")
            }
            """, "9.0 9.0 5\n", token)),
    ], cancellationToken);

    [Test]
    private static Task Record_calls_stay_direct_in_core_form(CancellationToken cancellationToken) =>
        Verify(() =>
        {
            CoreProgram program = CoreKit.Lower(Shapes + """
                fn direct(circle: Circle) -> Float { return circle.area(3.0) }
                fn through(shape: Shape) -> Float { return shape.area(3.0) }
                """);
            Check.Contains("(call Circle.area", CoreKit.Printed(program, "direct"));
            Check.Contains("(interface-call Shape.area", CoreKit.Printed(program, "through"));
        }, cancellationToken);

    [Test]
    private static Task Discarded_interface_result_still_invokes_the_method(CancellationToken cancellationToken) =>
        AgreesAsync(Shapes + """
            fn main() {
                let shape: Shape = Square
                let _ = shape.area(2.0)
                print("done")
            }
            """, "done\n", cancellationToken);

    [Test]
    private static Task Interface_methods_can_return_implicitly(CancellationToken cancellationToken) =>
        AgreesAsync("""
            interface Receiver {
                fn receive(n: Int)
                    requires n > 0
                    ensures n == old(n)
            }
            record Printer: Receiver {
                fn receive(n: Int) { print("{n}") }
            }
            fn main() {
                let r: Receiver = Printer
                r.receive(7)
            }
            """, "7\n", cancellationToken);

    [Test]
    private static Task Interface_promise_stops(CancellationToken cancellationToken) => CaseRows.RunAsync(
    [
        ("caller through interface", token => StopsAsync(Shapes + """
            fn main() {
                let shape: Shape = Circle
                print("{shape.area(-2.0)}")
            }
            """, "the caller broke the promise requires scale >= 0.0 of Shape.area", token)),
        ("caller through record", token => StopsAsync(Shapes + """
            fn main() { print("{Circle.area(-2.0)}") }
            """, "the caller broke the promise requires scale >= 0.0 of Shape.area", token)),
        ("declaration location and record name", async token =>
        {
            CoreKit.Run run = await CoreKit.RunAsync("""
                interface Shape {
                    fn area() -> Float
                        ensures result >= 0.0
                }
                record Circle: Shape {
                    fn area() -> Float { return 0.0 / 0.0 }
                }
                fn main() {
                    let shape: Shape = Circle
                    print("{shape.area()}")
                }
                """, token, path: "shapes.agni").ConfigureAwait(false);
            CoreKit.StoppedWith(run, "Agni stopped the program: Circle.area broke its promise ensures result >= 0.0 (from Shape) at shapes.agni:3:9");
        }),
        ("added record promise", token => StopsAsync("""
            interface Shape {
                fn area() -> Float
                    ensures result >= 0.0
            }
            record Circle: Shape {
                fn area() -> Float
                    ensures result > 2.0
                { return 1.0 }
            }
            fn main() {
                let shape: Shape = Circle
                print("{shape.area()}")
            }
            """, "Circle.area broke its promise ensures result > 2.0 at ", token)),
        ("early return checks inherited promise on a direct call", token => StopsAsync("""
            interface Reader {
                fn read(n: Int) -> Int
                    ensures result > 0
            }
            record Number: Reader {
                fn read(n: Int) -> Int {
                    if n == 0 { return n }
                    return 1
                }
            }
            fn main() {
                let number = Number
                let _ = number.read(0)
            }
            """, "Number.read broke its promise ensures result > 0 (from Reader)", token)),
        ("mutating implementation breaks its inherited promise", token => StopsAsync("""
            interface Updater {
                mut fn update(mut n: Int)
                    ensures n == old(n) + 1
            }
            record Wrong: Updater {
                mut fn update(mut n: Int) { n += 2 }
            }
            fn main() {
                var updater: Updater = Wrong
                var n = 4
                mut updater.update(mut n)
            }
            """, "Wrong.update broke its promise ensures n == old(n) + 1 (from Updater)", token)),
        ("I5 guarantee rejects NaN", token => StopsAsync(InterfaceSamples.Read("I5") + """
            fn main() { let _ = largest([0.0 / 0.0]) }
            """, "largest broke its promise ensures forall x in xs: x <= result", token)),
    ], cancellationToken);

    [Test]
    private static Task Runtime_order(CancellationToken cancellationToken) => CaseRows.RunAsync(
    [
        ("Int and Byte", token => Verify(() =>
        {
            Check.True(AgniOrder.Less(long.MinValue, long.MaxValue), "Int order");
            Check.True(AgniOrder.LessOrEqual((byte)3, (byte)3), "Byte order");
        }, token)),
        ("IEEE equality and order", token => Verify(() =>
        {
            Check.True(AgniOrder.Equal(-0.0, 0.0), "signed zeros compare equal");
            Check.True(!AgniOrder.Equal(double.NaN, double.NaN), "NaN equality");
            Check.True(!AgniOrder.Less(double.NaN, 0.0), "NaN on left");
            Check.True(!AgniOrder.LessOrEqual(0.0, double.NaN), "NaN on right");
        }, token)),
        ("Unicode code points", token => Verify(() =>
            Check.True(AgniOrder.Less("\uE000", "\U00010000"), "code point order across UTF-16 widths"), token)),
        ("stable sorting", token => Verify(() =>
        {
            double[] sorted = AgniOrder.Sort(new[] { 2.0, double.NaN, -0.0, 0.0, -1.0 });
            Check.Equal(-1.0, sorted[0], "first item");
            Check.Equal(long.MinValue, BitConverter.DoubleToInt64Bits(sorted[1]), "negative zero was first");
            Check.Equal(0L, BitConverter.DoubleToInt64Bits(sorted[2]), "positive zero was second");
            Check.Equal(2.0, sorted[3], "last ordered item");
            Check.True(double.IsNaN(sorted[4]), "NaN remains in the result");
        }, token)),
    ], cancellationToken);

    private static Task Verify(Action check, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        check();
        return Task.CompletedTask;
    }

    private static async Task AgreesAsync(string source, string expected, CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync(source, cancellationToken).ConfigureAwait(false);
        CoreKit.Finished(run);
        Check.Equal(expected, run.Output, "interpreted output");
        await CodeGenKit.PrintsAsync("interface-run", source, run.Output, cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task Clr_interface_constraints_and_range_boundary(CancellationToken cancellationToken)
    {
        const string name = "interfacereflection";
        string source = """
            type Positive = Int where value > 0
            pub interface Shape {
            """ + "\n    " + CheckerKit.IntentLine + """
                fn area() -> Int
            }
            interface Marker {}
            record Circle: Shape, Marker {
                radius: Positive
                fn area() -> Int { return radius }
            }
            record Box<T: Shape> { item: T }
            """ + "\n" + CheckerKit.IntentLine + """
            pub fn read<T: Shape>(shape: T) -> Int { return shape.area() }
            """ + "\n" + CheckerKit.IntentLine + """
            pub fn count(shapes: List<Shape>) -> Int { return shapes.length }
            fn main() {}
            """;
        using CodeGenKit kit = CodeGenKit.Open(name);
        ProgramFiles files = await kit.CompileOrFailAsync(source, name + ".agni", cancellationToken).ConfigureAwait(false);
        var context = new AssemblyLoadContext(name, isCollectible: true);
        try
        {
            await using var stream = File.OpenRead(files.ProgramPath);
            Assembly assembly = context.LoadFromStream(stream);
            Type program = assembly.GetType(name, throwOnError: true)!;
            Type shape = assembly.GetType("Shape", throwOnError: true)!;
            Type marker = assembly.GetType("Marker", throwOnError: true)!;
            Type circle = program.GetNestedType("Circle")!;
            MethodInfo member = shape.GetMethod("area")!;
            Check.True(shape.IsInterface && shape.IsPublic && member.IsAbstract && !member.IsStatic, "CLR interface signature");
            Check.True(marker.IsInterface && marker.IsNotPublic && marker.IsAssignableFrom(circle), "internal marker interface");
            Check.True(shape.IsAssignableFrom(circle), "Circle implements Shape");
            MethodInfo read = program.GetMethod("read")!;
            Check.Equal(shape, read.GetGenericArguments()[0].GetGenericParameterConstraints().Single());
            Check.Equal(shape, program.GetNestedType("Box`1")!.GetGenericArguments()[0].GetGenericParameterConstraints().Single());
            object good = Activator.CreateInstance(circle, 2L)!;
            Check.Equal(2L, (long)member.Invoke(good, null)!);
            Check.Equal(2L, (long)read.MakeGenericMethod(circle).Invoke(null, [good])!);
            object bad = Activator.CreateInstance(circle, 0L)!;
            MethodInfo count = program.GetMethod("count")!;
            object shapes = Activator.CreateInstance(count.GetParameters()[0].ParameterType, 1L)!;
            shapes.GetType().GetMethod("Add")!.Invoke(shapes, [bad]);
            Check.Contains("a value does not fit Positive", StopCapture.Stopped(() =>
                count.Invoke(null, BindingFlags.DoNotWrapExceptions, binder: null, parameters: [shapes], culture: null)).Message);
        }
        finally
        {
            context.Unload();
        }
    }

    private static async Task StopsAsync(string source, string expected, CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync(source, cancellationToken).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.Stopped, run.Result.Outcome, "outcome");
        Check.Equal(70, run.Result.ExitCode, "exit code");
        Check.Contains(expected, run.Result.StopMessage ?? string.Empty);
        Check.Equal(string.Empty, run.Output, "no output following the failed check");
        var compiled = await CodeGenKit.RunSourceAsync("interface-stop", source, cancellationToken).ConfigureAwait(false);
        Check.Equal(run.Result.ExitCode, compiled.ExitCode, "compiled exit code");
        Check.Equal(run.Output, compiled.Output, "compiled output");
        Check.Contains(expected, compiled.Error);
    }
}
