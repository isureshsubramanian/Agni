using System.Reflection;
using System.Runtime.Loader;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Tests.Functions;
using Agni.Tests.RuntimeChecks;
using Agni.TestRunner;
using Agni.Tests.Records;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Interfaces;

internal static class GenericDataTests
{
    [Test]
    private static Task Generic_records_and_choices(CancellationToken cancellationToken)
    {
        const string box = "record Box<T> { item: T }\n";
        const string tree = "choice Tree<T> { Leaf, Node(item: T, children: List<Tree<T>>) }\n";
        return CaseRows.RunAsync(
            [
                Runs("explicit and inferred list fields",
                    "record Stack<T> { items: List<T> }\n",
                    "let a = Stack<Int>(items: [1, 2])\nlet b = Stack(items: [1, 2])\nprint(\"{a} {a == b}\")",
                    "Stack(items: [1, 2]) true\n"),
                Runs("nested type arguments", box,
                    "let x = Box<Box<Text>>(item: Box(item: \"tea\"))\nprint(\"{x}\")",
                    "Box(item: Box(item: \"tea\"))\n"),
                Runs("recursive choice and patterns", tree,
                    """
                    let leaf = Leaf<Int>
                    let root = Node(item: 7, children: [leaf])
                    let n = match root {
                        Leaf => 0
                        Node(item, kids) => item + kids.length
                    }
                    print("{root} {n} {root != leaf}")
                    """,
                    "Node(item: 7, children: [Leaf]) 8 true\n"),
                Runs("context types a fieldless choice",
                    tree + "fn empty() -> Tree<Text> { return Leaf }\n",
                    "print(\"{empty()}\")",
                    "Leaf\n"),
                Runs("members, promises, and copy on change",
                    """
                    record Box<T> {
                        item: T
                        fn get() -> T
                            requires true
                            ensures true
                        {
                            return item
                        }
                        mut fn replace(next: T) {
                            item = next
                        }
                    }
                    """ + "\n",
                    """
                    let original = Box(item: "old")
                    var updated = original
                    mut updated.replace("member")
                    print("{updated.get()}")
                    updated.item = "field"
                    print("{original.get()} {updated.get()}")
                    let list = Box(item: [1])
                    var items = list.get()
                    mut items.push(2)
                    let nan = Box(item: 0.0 / 0.0)
                    print("{list} {items} {nan == nan}")
                    """,
                    "member\nold field\nBox(item: [1]) [1, 2] false\n"),
                Runs("generic functions infer through constructed data",
                    box + "fn get<U>(box: Box<U>) -> U { return box.item }\nfn wrap<U>(x: U) -> Box<U> { return Box(item: x) }\n",
                    """print("{get(wrap(7))} {get(wrap("text"))}")""",
                    "7 text\n"),
                Runs("a call with an Ordered type argument",
                    "fn echo<T: Ordered>(item: T) -> T { return item }\n",
                    """print("{echo(7)} {echo("text")}")""",
                    "7 text\n"),
                ("CLR data and entry checks", CheckClrEntryAsync),
                Reject("bare type", box + "fn get(box: Box) -> Int { return box.item }\n",
                    DiagnosticCodes.GenericDataArguments, "Box"),
                Reject("wrong arity", box + "fn get(box: Box<Int, Text>) -> Int { return box.item }\n",
                    DiagnosticCodes.GenericDataArguments, "<Int, Text>"),
                Reject("phantom argument cannot be inferred", "record Tag<T> { number: Int }\n" + ProgramWithMain("let a = Tag(number: 1)"),
                    DiagnosticCodes.GenericDataArguments, "Tag"),
                Reject("inconsistent inference", "record Pair<T> { first: T, second: T }\n" + ProgramWithMain("let a = Pair(first: 1, second: \"tea\")"),
                    DiagnosticCodes.TypeMismatch, "\"tea\""),
                Reject("direct recursive record", "record Infinite<T> { next: Infinite<T> }\n"
                    + ProgramWithMain("let x = Infinite<Int>(next: Infinite<Int>)"),
                    DiagnosticCodes.RecordContainsItself, "Infinite<T>"),
                Reject("expanding recursion suppresses follow-on field errors",
                    "record Loop<T> { more: List<Loop<List<T>>> }\nrecord Holder { inner: Loop<Int> }\n"
                    + "fn read(x: Holder) -> Int { return x.inner.missing }\n",
                    DiagnosticCodes.ExpandingGenericData, "List<Loop<List<T>>>"),
            ], cancellationToken);
    }

    private static async Task CheckClrEntryAsync(CancellationToken cancellationToken)
    {
        const string name = "genericentry";
        string source = "pub type Positive = Int where value > 0\npub record Box<T> { item: T }\n"
            + IntentLine + "pub fn read(box: Box<Positive>) -> Int { return box.item }\n"
            + ProgramWithMain("print(\"{read(Box<Positive>(item: 2))}\")");
        await RecordsKit.RunsAsync(name, source, "2\n", cancellationToken).ConfigureAwait(false);

        CoreRunResult interpreted = await CoreKit.CallAsync(source, "read", [new CoreDataValue("Box<Positive>", "Box", [0L])],
            cancellationToken).ConfigureAwait(false);
        Check.Contains("a value does not fit Positive", interpreted.StopMessage ?? string.Empty);

        using CodeGenKit kit = CodeGenKit.Open(name);
        ProgramFiles files = await kit.CompileOrFailAsync(source, name + ".agni", cancellationToken).ConfigureAwait(false);
        byte[] image = await File.ReadAllBytesAsync(files.ProgramPath, cancellationToken).ConfigureAwait(false);
        var context = new AssemblyLoadContext(name, isCollectible: true);
        try
        {
            using var stream = new MemoryStream(image);
            Type program = context.LoadFromStream(stream).GetType(name) ?? throw new CheckFailedException("missing program class");
            Type box = program.GetNestedType("Box`1") ?? throw new CheckFailedException("missing generic record class");
            Check.True(box.IsGenericTypeDefinition, "record has a CLR type parameter");
            Check.True(box.GetField("item")?.FieldType.IsGenericParameter == true, "field has the declared parameter type");
            MethodInfo read = program.GetMethod("read") ?? throw new CheckFailedException("missing public function");
            Type closed = box.MakeGenericType(typeof(long));
            object bad = Activator.CreateInstance(closed, 0L) ?? throw new CheckFailedException("missing record constructor");
            Check.Contains("a value does not fit Positive", StopCapture.Stopped(() => read.Invoke(null, BindingFlags.DoNotWrapExceptions, binder: null, parameters: [bad], culture: null)).Message);
        }
        finally
        {
            context.Unload();
        }
    }

    private static string ProgramWithMain(string body) => "fn main() {\n" + body + "\n}\n";

    private static (string, Func<CancellationToken, Task>) Runs(string label, string declaration, string body, string output) =>
        (label, cancellationToken => RecordsKit.RunsAsync("genericdata", declaration + ProgramWithMain(body), output, cancellationToken));

    private static (string, Func<CancellationToken, Task>) Reject(string label, string source, DiagnosticCodeInfo code, string at) =>
        (label, cancellationToken =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            Diagnostic diagnostic = RejectedWith(source, code);
            Check.Equal(at, Underlined(diagnostic), label);
            return Task.CompletedTask;
        });
}
