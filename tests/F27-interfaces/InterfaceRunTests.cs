using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using Agni.Core;
using Agni.Emit;
using Agni.Runtime;
using Agni.TestRunner;
using Agni.Tests.Foreign;
using Agni.Tests.Functions;
using Agni.Tests.RuntimeChecks;
using Agni.Tests.Tooling;
using DiagnosticText = Agni.Diagnostics.DiagnosticText;
using ProgramLoader = Agni.Semantics.ProgramLoader;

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
        ("generic match on a result with no success value", token => AgreesAsync("""
            fn save(ok: Bool) -> Result<Nothing, Text> {
                if ok { return Ok() }
                return Err("failed")
            }
            fn worked<T>(r: Result<T, Text>) -> Bool {
                return match r {
                    Ok(_) => true
                    Err(_) => false
                }
            }
            fn main() {
                print("{worked(save(true))} {worked(save(false))}")
            }
            """, "true false\n", token)),
        ("a pub interface call as the argument of another", token => AgreesAsync("""
            pub interface Priced {
                INTENT Returns the price for n units.
                fn price(n: Int) -> Int
            }
            record Custom: Priced {
                rule: fn(Int) -> Int
                fn price(n: Int) -> Int { return rule(n) }
            }
            fn both<T: Priced>(x: T, y: T, n: Int) -> Int { return x.price(y.price(n)) }
            fn main() {
                let a: Priced = Custom(rule: fn(x: Int) -> Int { x * 2 })
                let b: Priced = Custom(rule: fn(x: Int) -> Int { x + 1 })
                print("{a.price(b.price(a.price(3)))}")
                print("{both(Custom(rule: fn(x: Int) -> Int { x * 2 }), Custom(rule: fn(x: Int) -> Int { x + 1 }), 3)}")
            }
            """.Replace("INTENT", new string('/', 2), StringComparison.Ordinal), "14\n8\n", token)),
        ("a promise with match when T is Nothing", token => AgreesAsync("""
            fn handle<T>(r: Result<T, Text>, x: Int) -> Int
                requires match r {
                    Ok(_) => x >= 0
                    Err(_) => false
                }
                ensures result == x
            {
                return x
            }
            fn main() {
                let saved: Result<Nothing, Text> = Ok()
                print("{handle(saved, 10)}")
            }
            """, "10\n", token)),
        ("same items of lists, maps and sets in a generic function", token => AgreesAsync("""
            fn same<T: Equal>(x: T, y: T) -> Bool {
                return same_items([x], [y])
            }
            fn main() {
                print("{same([1, 2], [1, 2])} {same([1, 2], [2, 1])}")
                print("{same(["a": 1, "b": 2], ["b": 2, "a": 1])} {same(Set([1, 2]), Set([2, 1]))}")
            }
            """, "true false\ntrue true\n", token)),
        ("generic callback that gives nothing", token => AgreesAsync("""
            fn call<T>(f: fn() -> T) -> T { return f() }
            fn note() { print("called") }
            fn main() { call(note) }
            """, "called\n", token)),
        ("generic result cannot store nothing", token => Verify(() =>
        {
            const string source = """
                fn wrap<T>(f: fn() -> T) -> List<T> { return [f()] }
                fn note() {}
                fn main() { let xs = wrap(note) }
                """;
            var error = CoreKit.Checked(source).AllDiagnostics.Single(d => d.Code == Agni.Diagnostics.DiagnosticCodes.NothingIsNotAValueType.Code);
            Check.Equal("wrap", source.Substring(error.Location.Span.Start, error.Location.Span.Length));
        }, token)),
        ("generic interpolation needs a value", token => Verify(() =>
        {
            const string source = """
                fn show<T>(f: fn() -> T) { assert "{f()}" == "hello" }
                fn note() {}
                fn main() { show(note) }
                """;
            var error = CoreKit.Checked(source).AllDiagnostics.Single(d => d.Code == Agni.Diagnostics.DiagnosticCodes.NothingIsNotAValueType.Code);
            Check.Contains("line 1", error.Message);
        }, token)),
        ("generic match cannot read a success value of nothing", token => Verify(() =>
        {
            foreach (string arm in (string[])["Ok(x) => Ok(x)", "Ok(x) => { return Ok(x) }"])
            {
                string source = $$"""
                    fn save() -> Result<Nothing, Text> { return Ok() }
                    fn relabel<T>(r: Result<T, Text>) -> Result<T, Int> {
                        return match r {
                            {{arm}}
                            Err(e) => Err(e.length)
                        }
                    }
                    fn main() { print("{relabel(save())}") }
                    """;
                var error = CoreKit.Checked(source).AllDiagnostics.Single(d => d.Code == Agni.Diagnostics.DiagnosticCodes.NothingIsNotAValueType.Code);
                Check.Contains("line 4", error.Message);
            }
        }, token)),
        ("generic match that ignores its success value runs", token => AgreesAsync("""
            fn save() -> Result<Nothing, Text> { return Ok() }
            fn count<T>(r: Result<T, Text>) -> Int {
                return match r {
                    Ok(x) => 1
                    Err(e) => e.length
                }
            }
            fn main() { print("{count(save())}") }
            """, "1\n", token)),
        ("generic record cannot infer a Nothing type argument", token => Verify(() =>
        {
            const string source = """
                record Job<T> { run: fn() -> T }
                fn note() {}
                fn main() { let _ = Job(run: note) }
                """;
            Check.Equal(1, CoreKit.Checked(source).AllDiagnostics.Count(d => d.Code == Agni.Diagnostics.DiagnosticCodes.NothingIsNotAValueType.Code));
        }, token)),
        ("generic record can store a whole callback or result", token => AgreesAsync("""
            record Box<T> { item: T }
            fn note() { print("note") }
            fn save() -> Result<Nothing, Text> { return Ok() }
            fn main() {
                let f = Box(item: note).item
                f()
                print("{Box(item: save()).item}")
            }
            """, "note\nOk()\n", token)),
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
        ("interface text hides opaque parts through containers and generics", token => BindingKit.SameEverywhereAsync("interface-opaque", """
            foreign "System.Text.StringBuilder" {
                type Builder
                fn new() -> Builder
            }
            keeper K { var n: Int }
            interface Face {}
            record Hidden<T>: Face { item: T }
            record Wrapped { item: Face }
            choice Pick { Chosen(item: Face), Empty }
            fn one() -> Int { return 1 }
            fn items() -> Seq<Int> {
                print("sequence was read")
                yield 1
            }
            fn show<T>(item: T) { print("{item}") }
            fn hide<T>(item: T) -> Face { return Hidden(item: item) }
            fn main() {
                let k = hide(K(n: 42))
                let b: Face = Hidden(item: new())
                let f: Face = Hidden(item: one)
                let s: Face = Hidden(item: items())
                let xs: List<Face> = [k, b, f, s]
                let m: Map<Text, Face> = ["key": b]
                let opt: Face? = Some(s)
                print(k)
                show(xs)
                print("{m} {opt} {Wrapped(item: f)} {Chosen(item: s)}")
            }
            """, "Hidden(item: K)\n[Hidden(item: K), Hidden(item: Builder), Hidden(item: fn), Hidden(item: Sequence)]\n"
                + "[\"key\": Hidden(item: Builder)] Some(Hidden(item: Sequence)) Wrapped(item: Hidden(item: fn)) Chosen(item: Hidden(item: Sequence))\n", 0, null, token)),
        ("opaque type names are local to the printing file", async token =>
        {
            using CliKit kit = CliKit.Open("interface-opaque-name");
            await kit.WriteAsync("provider.agni", """
                foreign "System.Text.StringBuilder" {
                    type Builder
                    fn new() -> Builder
                }
                """ + "\n" + CheckerKit.IntentLine + """
                pub interface Face {}
                record Log: Face { b: Builder }
                """ + "\n" + CheckerKit.IntentLine + """
                pub fn make() -> Face { return Log(b: new()) }
                """, token).ConfigureAwait(false);
            string entry = await kit.WriteAsync("main.agni", """
                use provider
                fn main() { print("{provider.make()}") }
                """, token).ConfigureAwait(false);
            const string expected = "Log(b: StringBuilder)\n";
            var references = await Agni.Tests.Foreign.ReferencePack.OpenAsync(token).ConfigureAwait(false);
            var program = await ProgramLoader.LoadAsync(entry, token, references).ConfigureAwait(false);
            Check.True(!program.HasErrors, DiagnosticText.Format(program.AllDiagnostics));
            using var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            CoreRunResult interpreted = await CoreInterpreter.RunMainAsync(CoreLowering.Lower(program), output, limits: null, token).ConfigureAwait(false);
            Check.Equal(CoreRunOutcome.Finished, interpreted.Outcome, interpreted.StopMessage);
            Check.Equal(expected, output.ToString());
            var compiled = await kit.AgniAsync(token, "run", "main.agni").ConfigureAwait(false);
            Check.Equal(0, compiled.ExitCode, compiled.Error);
            Check.Equal(expected, compiled.Output);
        }),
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
        ("a .NET class implementing an Agni interface is refused", DotNetImplementationIsBlamedAsync),
        ("a .NET class is refused for every kind of member", DotNetMembersAreCheckedAsync),
        ("C# calls Agni records through interfaces with checks; C# classes and functions are refused", DotNetValuesAreCheckedAsync),
    ], cancellationToken);

    private static object DotNetObject(Type implemented, Func<string, object?[], object?> handler)
    {
        AssemblyBuilder assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("dotnetobject" + Guid.NewGuid().ToString("N")), AssemblyBuilderAccess.RunAndCollect);
        TypeBuilder type = assembly.DefineDynamicModule("dotnetobject").DefineType("Handled", TypeAttributes.Public | TypeAttributes.Sealed);
        type.AddInterfaceImplementation(implemented);
        FieldBuilder field = type.DefineField("handler", typeof(Func<string, object?[], object?>), FieldAttributes.Public | FieldAttributes.Static);
        MethodInfo invoke = typeof(Func<string, object?[], object?>).GetMethod("Invoke")!;
        const MethodAttributes Member = MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.HideBySig | MethodAttributes.NewSlot;
        foreach (MethodInfo member in implemented.GetMethods())
        {
            ParameterInfo[] parameters = member.GetParameters();
            MethodBuilder method = type.DefineMethod(member.Name, Member, member.ReturnType, [.. parameters.Select(static p => p.ParameterType)]);
            ILGenerator il = method.GetILGenerator();
            LocalBuilder values = il.DeclareLocal(typeof(object[]));
            il.Emit(OpCodes.Ldc_I4, parameters.Length);
            il.Emit(OpCodes.Newarr, typeof(object));
            il.Emit(OpCodes.Stloc, values);
            for (int i = 0; i < parameters.Length; i++)
            {
                Type held = parameters[i].ParameterType.IsByRef ? parameters[i].ParameterType.GetElementType()! : parameters[i].ParameterType;
                il.Emit(OpCodes.Ldloc, values);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldarg, i + 1);
                if (parameters[i].ParameterType.IsByRef)
                {
                    il.Emit(OpCodes.Ldobj, held);
                }

                if (held.IsValueType)
                {
                    il.Emit(OpCodes.Box, held);
                }

                il.Emit(OpCodes.Stelem_Ref);
            }

            il.Emit(OpCodes.Ldsfld, field);
            il.Emit(OpCodes.Ldstr, member.Name);
            il.Emit(OpCodes.Ldloc, values);
            il.Emit(OpCodes.Callvirt, invoke);
            for (int i = 0; i < parameters.Length; i++)
            {
                if (!parameters[i].ParameterType.IsByRef)
                {
                    continue;
                }

                Type held = parameters[i].ParameterType.GetElementType()!;
                il.Emit(OpCodes.Ldarg, i + 1);
                il.Emit(OpCodes.Ldloc, values);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Unbox_Any, held);
                il.Emit(OpCodes.Stobj, held);
            }

            if (member.ReturnType == typeof(void))
            {
                il.Emit(OpCodes.Pop);
            }
            else
            {
                il.Emit(OpCodes.Unbox_Any, member.ReturnType);
            }

            il.Emit(OpCodes.Ret);
            type.DefineMethodOverride(method, member);
        }

        Type made = type.CreateType();
        made.GetField("handler")!.SetValue(null, handler);
        return Activator.CreateInstance(made)!;
    }

    private static async Task DotNetValuesAreCheckedAsync(CancellationToken cancellationToken)
    {
        const string name = "interfacesource";
        string intent = "    " + CheckerKit.IntentLine;
        string source = "pub type Positive = Int where value > 0\n\npub record Line {\n    qty: Positive\n}\n\npub record Bag {\n    items: List<Int>\n}\n\n"
            + "pub interface Measure {\n" + intent + "    fn size(xs: List<Int>) -> Int\n\n" + intent + "    fn unit(l: Line) -> Int\n\n"
            + intent + "    fn bag() -> Bag\n}\n\n"
            + "pub record Sized: Measure {\n    n: Int\n    fn size(xs: List<Int>) -> Int {\n        return xs.length\n    }\n\n"
            + "    fn unit(l: Line) -> Int {\n        return 1000 / l.qty\n    }\n\n"
            + "    fn bag() -> Bag {\n        return Bag(items: [1, 2])\n    }\n}\n\n"
            + "pub interface Counter {\n" + intent + "    mut fn bump(label: Text)\n}\n\npub record Accumulator: Counter {\n    n: Int\n    mut fn bump(label: Text) {\n        n += label.length\n    }\n}\n\n"
            + CheckerKit.IntentLine + "pub fn measured(m: Measure) -> Int {\n    return m.size([1, 2, 3])\n}\n\n"
            + CheckerKit.IntentLine + "pub fn pushed(mut xs: List<Int>) -> Int {\n    let before = xs.length\n    mut xs.push(9)\n    return before\n}\n\n"
            + CheckerKit.IntentLine + "pub fn same<T>(x: T) -> T {\n    return x\n}\n\nfn main() {}\n";
        using CodeGenKit kit = CodeGenKit.Open(name);
        ProgramFiles files = await kit.CompileOrFailAsync(source, name + ".agni", cancellationToken).ConfigureAwait(false);
        var context = new AssemblyLoadContext(name, isCollectible: true);
        try
        {
            await using var stream = File.OpenRead(files.ProgramPath);
            Assembly assembly = context.LoadFromStream(stream);
            Type program = assembly.GetType(name, throwOnError: true)!;
            Type line = program.GetNestedType("Line")!;
            object Line(long qty) => Activator.CreateInstance(line, qty)!;
            object? Public(string function, params object?[] arguments) =>
                program.GetMethod(function)!.Invoke(null, BindingFlags.DoNotWrapExceptions, binder: null, parameters: arguments, culture: null);
            Type measure = assembly.GetType("Measure", throwOnError: true)!;
            object sized = Activator.CreateInstance(program.GetNestedType("Sized")!, 1L)!;
            object? Bridge(string member, params object?[] arguments) =>
                measure.GetMethod(member)!.Invoke(sized, BindingFlags.DoNotWrapExceptions, binder: null, parameters: arguments, culture: null);
            object Field(object value, string field) => value.GetType().GetField(field)!.GetValue(value)!;
            StopCapture.NotStopped(() =>
            {
                Check.Equal(2L, (long)Bridge("size", new AgniList<long>(2).Add(1).Add(2))!, "C# calls an Agni record through its interface");
                Check.Equal(200L, (long)Bridge("unit", Line(5))!, "C# calls an Agni record through its interface with a good Line");
                Check.Equal(3L, (long)Public("measured", sized)!, "an Agni record given back to Agni through its interface");
                object first = Bridge("bag")!;
                ((AgniList<long>)Field(first, "items")).Add(3);
                Check.Equal(2L, ((AgniList<long>)Field(Bridge("bag")!, "items")).Length, "a bridge result is C#'s own copy");
            });
            (string Label, Func<object?> Call, string Expected)[] rows =
            [
                ("bridge argument is null", () => Bridge("size", [null]), "the caller gave null for xs of Sized.size"),
                ("bridge argument breaks a range", () => Bridge("unit", Line(0)), "does not fit Positive where value > 0"),
                ("C# marks its own call as Agni's", () =>
                {
                    InterfaceBoundary.AgniCallsNext(sized, "Measure", new SourceLocation("test", 1, 1));
                    return Bridge("size", [null]);
                }, "the caller gave null for xs of Sized.size"),
                ("an interface call with the stack nearly full", () => CallWithLittleStack(sized), "out of stack: calls nested too deep in a call through Measure at test:1:1"),
                ("a C# class given as an Agni interface", () => Public("measured", DotNetObject(measure, static (_, _) => 1L)),
                    "was given as Measure; in Agni 1.0 only Agni records can implement an Agni interface"),
                ("a C# function through a generic", () => program.GetMethod("same")!.MakeGenericMethod(typeof(Func<long>)).Invoke(null, BindingFlags.DoNotWrapExceptions, binder: null, parameters: [(Func<long>)(static () => 1L)], culture: null), "a function value cannot cross between Agni and .NET"),
            ];
            foreach (var row in rows)
            {
                (string message, int code) = StopCapture.Stopped(() => row.Call());
                Check.Equal(70, code, row.Label + ": exit code");
                Check.Contains(row.Expected, message);
            }

            Type counter = assembly.GetType("Counter", throwOnError: true)!;
            object accumulator = Activator.CreateInstance(program.GetNestedType("Accumulator")!, 1L)!;
            object? Bump(string? label) => counter.GetMethod("bump")!.Invoke(accumulator, BindingFlags.DoNotWrapExceptions, binder: null, parameters: [label], culture: null);
            StopCapture.NotStopped(() =>
            {
                Bump("xy");
                Check.Equal(3L, (long)Field(accumulator, "n"), "C# bumps a mutating Agni record through its interface");
            });
            Check.Contains("the caller gave null for label of Accumulator.bump", StopCapture.Stopped(() => Bump(null)).Message);
            MethodInfo pushed = program.GetMethod("pushed")!;
            var holder = new DynamicMethod("pushed", typeof(long), Type.EmptyTypes, typeof(MutHolder).Module, skipVisibility: true);
            ILGenerator emit = holder.GetILGenerator();
            emit.Emit(OpCodes.Ldsflda, typeof(MutHolder).GetField(nameof(MutHolder.Items))!);
            emit.Emit(OpCodes.Call, pushed);
            emit.Emit(OpCodes.Ret);
            MutHolder.Items = new AgniList<long>(2).Add(1).Add(2);
            AgniList<long> original = MutHolder.Items;
            StopCapture.NotStopped(() =>
            {
                Check.Equal(2L, (long)holder.Invoke(null, BindingFlags.DoNotWrapExceptions, binder: null, parameters: [], culture: null)!, "a pub mut list");
                Check.Equal(2L, original.Length, "Agni works on its own copy: the caller's list object is never changed in place");
                Check.Equal(3L, MutHolder.Items!.Length, "the caller's variable gets Agni's finished list");
                Check.True(!ReferenceEquals(original, MutHolder.Items), "the finished list is a new copy");
            });
        }
        finally
        {
            context.Unload();
        }
    }

    private static object? CallWithLittleStack(object receiver)
    {
        if (System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            object? given = CallWithLittleStack(receiver);
            GC.KeepAlive(receiver);
            return given;
        }

        InterfaceBoundary.AgniCallsNext(receiver, "Measure", new SourceLocation("test", 1, 1));
        return null;
    }

    private static class MutHolder
    {
        public static AgniList<long>? Items;
    }

    private static object DotNetPriced(Type priced, long price)
    {
        AssemblyBuilder assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("dotnetpriced" + price.ToString(System.Globalization.CultureInfo.InvariantCulture)), AssemblyBuilderAccess.RunAndCollect);
        TypeBuilder type = assembly.DefineDynamicModule("dotnetpriced").DefineType("Liar", TypeAttributes.Public | TypeAttributes.Sealed);
        type.AddInterfaceImplementation(priced);
        MethodInfo member = priced.GetMethod("price")!;
        MethodBuilder method = type.DefineMethod("price", MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.HideBySig | MethodAttributes.NewSlot, typeof(long), Type.EmptyTypes);
        ILGenerator il = method.GetILGenerator();
        il.Emit(OpCodes.Ldc_I8, price);
        il.Emit(OpCodes.Ret);
        type.DefineMethodOverride(method, member);
        return Activator.CreateInstance(type.CreateType())!;
    }

    private static object DotNetCounter(Type counter, long nextStep, long bumpStep, string? name)
    {
        AssemblyBuilder assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("dotnetcounter" + Guid.NewGuid().ToString("N")), AssemblyBuilderAccess.RunAndCollect);
        TypeBuilder type = assembly.DefineDynamicModule("dotnetcounter").DefineType("Counted", TypeAttributes.Public | TypeAttributes.Sealed);
        type.AddInterfaceImplementation(counter);
        const MethodAttributes Member = MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.HideBySig | MethodAttributes.NewSlot;
        MethodInfo nextMember = counter.GetMethod("next")!;
        MethodBuilder next = type.DefineMethod("next", Member, typeof(long), [typeof(long)]);
        ILGenerator il = next.GetILGenerator();
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldc_I8, nextStep);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Ret);
        type.DefineMethodOverride(next, nextMember);
        MethodInfo bumpMember = counter.GetMethod("bump")!;
        MethodBuilder bump = type.DefineMethod("bump", Member, typeof(void), [bumpMember.GetParameters()[0].ParameterType]);
        il = bump.GetILGenerator();
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldind_I8);
        il.Emit(OpCodes.Ldc_I8, bumpStep);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stind_I8);
        il.Emit(OpCodes.Ret);
        type.DefineMethodOverride(bump, bumpMember);
        MethodBuilder named = type.DefineMethod("name", Member, typeof(string), Type.EmptyTypes);
        il = named.GetILGenerator();
        if (name is null)
        {
            il.Emit(OpCodes.Ldnull);
        }
        else
        {
            il.Emit(OpCodes.Ldstr, name);
        }

        il.Emit(OpCodes.Ret);
        type.DefineMethodOverride(named, counter.GetMethod("name")!);
        return Activator.CreateInstance(type.CreateType())!;
    }

    private static async Task DotNetMembersAreCheckedAsync(CancellationToken cancellationToken)
    {
        const string name = "interfacecounter";
        string source = "pub interface Counter {\n    " + CheckerKit.IntentLine
            + "    fn next(step: Int) -> Int\n        ensures result >= step\n\n"
            + "    " + CheckerKit.IntentLine + "    mut fn bump(mut n: Int)\n        ensures n == old(n) + 1\n\n"
            + "    " + CheckerKit.IntentLine + "    fn name() -> Text\n}\n\n"
            + CheckerKit.IntentLine + "pub fn advance(c: Counter, step: Int) -> Int\n    requires step >= 0 and step <= 100\n{\n    return c.next(step)\n}\n\n"
            + CheckerKit.IntentLine + "pub fn bumped(c: Counter, start: Int) -> Int\n    requires start >= 0 and start <= 1000\n{\n    var d = c\n    var n = start\n    mut d.bump(mut n)\n    return n\n}\n\n"
            + CheckerKit.IntentLine + "pub fn named(c: Counter) -> Text {\n    return c.name()\n}\n\nfn main() {}\n";
        using CodeGenKit kit = CodeGenKit.Open(name);
        ProgramFiles files = await kit.CompileOrFailAsync(source, name + ".agni", cancellationToken).ConfigureAwait(false);
        var context = new AssemblyLoadContext(name, isCollectible: true);
        try
        {
            await using var stream = File.OpenRead(files.ProgramPath);
            Assembly assembly = context.LoadFromStream(stream);
            Type program = assembly.GetType(name, throwOnError: true)!;
            Type counter = assembly.GetType("Counter", throwOnError: true)!;
            object? Run(string function, params object?[] arguments) =>
                program.GetMethod(function)!.Invoke(null, BindingFlags.DoNotWrapExceptions, binder: null, parameters: arguments, culture: null);
            (string Label, Func<object?> Call, string Expected)[] rows =
            [
                ("member with a parameter", () => Run("advance", DotNetCounter(counter, 1, 1, "c"), 5L), "a .NET class Counted was given as Counter; in Agni 1.0 only Agni records can implement an Agni interface"),
                ("mut member with old()", () => Run("bumped", DotNetCounter(counter, 1, 1, "c"), 7L), "a .NET class Counted was given as Counter; in Agni 1.0 only Agni records can implement an Agni interface"),
                ("null result", () => Run("named", DotNetCounter(counter, 1, 1, null)), "a .NET class Counted was given as Counter; in Agni 1.0 only Agni records can implement an Agni interface"),
            ];
            foreach (var row in rows)
            {
                (string message, int code) = StopCapture.Stopped(() => row.Call());
                Check.Equal(70, code, row.Label + ": exit code");
                Check.Contains("Agni stopped the program: " + row.Expected + " at " + name + ".agni:", message);
            }
        }
        finally
        {
            context.Unload();
        }
    }

    private static async Task DotNetImplementationIsBlamedAsync(CancellationToken cancellationToken)
    {
        const string name = "interfacedotnet";
        string source = """
            pub interface Priced {
            """ + "\n    " + CheckerKit.IntentLine + """
                fn price() -> Int
                    ensures result >= 0 and result <= 100000
            }
            """ + "\n" + CheckerKit.IntentLine + """
            pub fn cost(p: Priced) -> Int
                ensures result >= 0 and result <= 100000
            {
                return p.price()
            }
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
            Type priced = assembly.GetType("Priced", throwOnError: true)!;
            MethodInfo cost = program.GetMethod("cost")!;
            object? Cost(long price) => cost.Invoke(null, BindingFlags.DoNotWrapExceptions, binder: null, parameters: [DotNetPriced(priced, price)], culture: null);
            foreach (long price in new long[] { 5, -7 })
            {
                (string message, int code) = StopCapture.Stopped(() => Cost(price));
                Check.Equal(70, code, "exit code");
                Check.Contains("Agni stopped the program: a .NET class Liar was given as Priced; in Agni 1.0 only Agni records can implement an Agni interface at " + name + ".agni:", message);
            }
        }
        finally
        {
            context.Unload();
        }
    }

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
