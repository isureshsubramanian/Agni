using Agni.Core;
using Agni.Runtime;
using Agni.TestRunner;
using Agni.Tests.Functions;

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
        ("mixed list dispatch", token => InterpretedAsync(Shapes + """
            fn main() {
                let shapes: List<Shape> = [Circle, Square]
                for i in 0..shapes.length { print("{shapes[i].area(2.0)}") }
            }
            """, "4.0\n8.0\n", token)),
        ("direct and widened return", token => InterpretedAsync(Shapes + """
            fn make() -> Shape { return Square }
            fn main() {
                print("{Circle.area(3.0)}")
                print("{make().area(3.0)}")
            }
            """, "6.0\n12.0\n", token)),
        ("generic record receiver", token => InterpretedAsync("""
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
        ("mutating interface receiver in a field", token => InterpretedAsync("""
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
                mut h.counter.grow()
                print("{h.counter.read()}")
            }
            """, "5\n", token)),
        ("receiver and argument evaluated once in order", token => InterpretedAsync(Shapes + """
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
        ("multiple interface guarantees have independent old snapshots", token => InterpretedAsync("""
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
        ("record calls stay direct in core form", token => Verify(() =>
        {
            CoreProgram program = CoreKit.Lower(Shapes + """
                fn direct(circle: Circle) -> Float { return circle.area(3.0) }
                fn through(shape: Shape) -> Float { return shape.area(3.0) }
                """);
            Check.Contains("(call Circle.area", CoreKit.Printed(program, "direct"));
            Check.Contains("(interface-call Shape.area", CoreKit.Printed(program, "through"));
        }, token)),
        ("interface-typed return from a record member", token => InterpretedAsync(Shapes + """
            record Factory {
                fn make() -> Shape { return Square }
            }
            fn main() {
                let f = Factory
                print("{f.make().area(3.0)}")
            }
            """, "12.0\n", token)),
        ("dispatch through a record field", token => InterpretedAsync(Shapes + """
            record Group { shape: Shape }
            fn main() {
                let group = Group(shape: Square)
                print("{group.shape.area(2.0)}")
            }
            """, "8.0\n", token)),
        ("one implementation, selected interface requirements", token => InterpretedAsync("""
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
        ("discarded result still checks and invokes", token => InterpretedAsync(Shapes + """
            fn main() {
                let shape: Shape = Square
                let _ = shape.area(2.0)
                print("done")
            }
            """, "done\n", token)),
        ("interface member with an implicit return", token => InterpretedAsync("""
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
            """, "7\n", token)),
    ], cancellationToken);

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

    private static async Task InterpretedAsync(string source, string expected, CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync(source, cancellationToken).ConfigureAwait(false);
        CoreKit.Finished(run);
        Check.Equal(expected, run.Output, "program output");
    }

    private static async Task StopsAsync(string source, string expected, CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync(source, cancellationToken).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.Stopped, run.Result.Outcome, "outcome");
        Check.Equal(70, run.Result.ExitCode, "exit code");
        Check.Contains(expected, run.Result.StopMessage ?? string.Empty);
        Check.Equal(string.Empty, run.Output, "no output following the failed check");
    }
}
