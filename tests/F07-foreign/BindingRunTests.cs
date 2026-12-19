using Agni.Core;
using Agni.Emit;
using Agni.Runtime;
using Agni.Semantics;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;
using Agni.Tests.RuntimeChecks;
using Agni.TestRunner;

namespace Agni.Tests.Foreign;

internal static class BindingRunTests
{
    [Test(Smoke = true)]
    private static async Task Binding_samples_give_the_same_output_interpreted_and_compiled(CancellationToken cancellationToken)
    {
        (string Label, string Output)[] rows =
        [
            ("maths", "9 3 12\n4 11\n4.0 1024.0 2.0\n"),
            ("text", "teapot\ntrue false\ntrue true false\n"),
        ];
        foreach (var row in rows)
        {
            string text = await File.ReadAllTextAsync(BindingKit.SamplePath(row.Label), cancellationToken).ConfigureAwait(false);
            await BindingKit.SameEverywhereAsync("binding-" + row.Label, text, row.Output, 0, null, cancellationToken).ConfigureAwait(false);
        }
    }

    [Test(Smoke = true)]
    private static async Task A_program_reads_a_file_through_a_binding(CancellationToken cancellationToken)
    {
        string folder = Repo.NewTempFolder("binding-read");
        string path = Path.Combine(folder, "note.txt");
        await File.WriteAllTextAsync(path, "hello from a file", cancellationToken).ConfigureAwait(false);
        string text = "foreign \"System.IO.File\" {\n    fn ReadAllText(path: Text) -> Text\n    fn Exists(path: Text) -> Bool\n}\n\n"
            + $"fn main() {{\n    let path = \"{BindingKit.Quoted(path)}\"\n    print(\"{{Exists(path)}}\")\n    print(ReadAllText(path))\n}}\n";
        await BindingKit.SameEverywhereAsync("binding-read", text, "true\nhello from a file\n", 0, null, cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task A_binding_that_gives_nothing_writes_a_file(CancellationToken cancellationToken)
    {
        string folder = Repo.NewTempFolder("binding-write");
        string path = BindingKit.Quoted(Path.Combine(folder, "out.txt"));
        string text = "foreign \"System.IO.File\" {\n    fn WriteAllText(path: Text, contents: Text)\n    fn ReadAllText(path: Text) -> Text\n}\n\n"
            + $"fn main() {{\n    WriteAllText(\"{path}\", \"written by Agni\")\n    print(ReadAllText(\"{path}\"))\n}}\n";
        await BindingKit.SameEverywhereAsync("binding-write", text, "written by Agni\n", 0, null, cancellationToken).ConfigureAwait(false);
    }

    [Test(Smoke = true)]
    private static async Task Dotnet_failures_stop_the_program_the_same_way_everywhere(CancellationToken cancellationToken)
    {
        string folder = Repo.NewTempFolder("binding-missing");
        string path = BindingKit.Quoted(Path.Combine(folder, "absent.txt"));
        (string Label, string Source, string Output, string Error)[] rows =
        [
            ("abs-stop", "foreign \"System.Math\" {\n    fn Abs(n: Int) -> Int\n}\n\nfn main() {\n    let smallest = -9223372036854775807 - 1\n    print(\"before\")\n    print(\"{Abs(smallest)}\")\n}\n",
                "before\n", "Agni stopped the program: a .NET method failed in System.Math.Abs (System.OverflowException) at abs-stop.agni:8:13"),
            ("missing-file", "foreign \"System.IO.File\" {\n    fn ReadAllText(path: Text) -> Text\n}\n\n"
                + $"fn main() {{\n    print(ReadAllText(\"{path}\"))\n}}\n",
                string.Empty, "Agni stopped the program: a .NET method failed in System.IO.File.ReadAllText (System.IO.FileNotFoundException) at missing-file.agni:6:11"),
        ];
        foreach (var row in rows)
        {
            try
            {
                await BindingKit.SameEverywhereAsync(row.Label, row.Source, row.Output, ProgramStop.ExitCode, row.Error, cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }

    [Test]
    private static async Task The_core_form_names_the_dotnet_method(CancellationToken cancellationToken)
    {
        CheckedFile file = await BindingKit.AcceptedAsync(BindingKit.MathBlock + "fn main() {\n    let m = Max(1, 2)\n    print(\"{m}\")\n}\n", cancellationToken).ConfigureAwait(false);
        CoreProgram program = CoreLowering.Lower(file);
        Check.Contains("set m = (foreign System.Math.Max 1 2)", CoreKit.Printed(program, "main"));
        CoreForeignTarget target = CoreForeignTargets.Of(program).Single();
        Check.Equal("System.Math.Max(Int, Int) -> Int", target.Key);
        Check.True(!target.ChecksAbsentResult, "a whole number is never absent");
    }

    [Test]
    private static async Task A_text_result_is_checked_for_an_absent_value(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var here = new SourceLocation("read.agni", 3, 11);
        (string message, int code) = StopCapture.Stopped(() => ForeignChecks.NotAbsent(null, "System.IO.File.ReadAllText", here));
        Check.Equal(ProgramStop.ExitCode, code);
        Check.Equal("Agni stopped the program: a .NET method gave back no value in System.IO.File.ReadAllText at read.agni:3:11\n", message);
        StopCapture.NotStopped(() => Check.Equal("text", ForeignChecks.NotAbsent("text", "System.IO.File.ReadAllText", here)));
    }

    [Test]
    private static async Task Building_refuses_a_binding_that_does_not_match(CancellationToken cancellationToken)
    {
        using CodeGenKit kit = CodeGenKit.Open("binding-refused");
        CompileResult result = await kit.CompileAsync(
            "foreign \"System.Math\" {\n    fn Max(a: Int, b: Text) -> Int\n}\n\nfn main() {\n    print(\"{Max(1, \"2\")}\")\n}\n",
            "refused.agni",
            cancellationToken).ConfigureAwait(false);
        Check.True(!result.Succeeded, "the build is refused");
        Check.SameItems([Agni.Diagnostics.DiagnosticCodes.ForeignNoMatchingOverload.Code], result.Diagnostics.Select(d => d.Code));
    }
}
