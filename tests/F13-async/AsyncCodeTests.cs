using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Agni.Core;
using Agni.Emit;
using Agni.Tests.Functions;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.Async;

internal static class AsyncCodeTests
{
    private const string Program = "async fn later(n: Int) -> Int {\n    let doubled = n * 2\n    return doubled\n}\n\nfn plain() -> Int {\n    return 1\n}\n\n"
        + "async fn main() {\n    let before = plain()\n    let answer = await later(before)\n    print(\"{answer}\")\n}\n";

    [Test]
    private static async Task An_await_becomes_its_own_step_in_the_core_form(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CoreProgram program = CoreKit.Lower(Program);
        string printed = CoreKit.Printed(program, "main");
        Check.Contains("async fn main() -> Nothing", printed);
        Check.Contains("set $t1 = (await (call later before))", printed);
        Check.True(program.FindFunction("later")!.IsAsync && !program.FindFunction("plain")!.IsAsync, "only async functions are marked");
    }

    [Test(Smoke = true)]
    private static async Task Async_functions_are_written_with_the_runtime_async_mark_and_a_plain_entry(CancellationToken cancellationToken)
    {
        using CodeGenKit kit = CodeGenKit.Open("f13marks");
        ProgramFiles files = await kit.CompileOrFailAsync(Program, "f13marks.agni", cancellationToken).ConfigureAwait(false);
        using var pe = new PEReader(File.OpenRead(files.ProgramPath));
        MetadataReader reader = pe.GetMetadataReader();
        bool IsAsync(string name) =>
            ((int)reader.MethodDefinitions.Select(reader.GetMethodDefinition).Single(m => reader.GetString(m.Name) == name).ImplAttributes & 0x2000) != 0;
        Check.True(IsAsync("later") && IsAsync("main"), "async functions carry the runtime-async mark");
        Check.True(!IsAsync("plain") && !IsAsync("Main"), "plain functions and the entry point do not");
        ProcessResult run = await kit.RunAsync(files, cancellationToken).ConfigureAwait(false);
        Check.Equal("2\n", run.Output, "what the program printed");
    }

    [Test]
    private static async Task The_debug_file_maps_the_lines_before_and_after_a_pause(CancellationToken cancellationToken)
    {
        using CodeGenKit kit = CodeGenKit.Open("f13lines");
        ProgramFiles files = await kit.CompileOrFailAsync(Program, "f13lines.agni", cancellationToken).ConfigureAwait(false);
        (int[] lines, string[] locals) = ReadDebugInfo(files, "main");
        Check.SameItems([11, 12, 13, 14], lines, "main's lines, including the one that waits and the one after it");
        Check.SameItems(["before", "answer"], locals, "main's named values");
        (int[] laterLines, string[] laterLocals) = ReadDebugInfo(files, "later");
        Check.SameItems([2, 3], laterLines, "the awaited function's lines");
        Check.SameItems(["doubled"], laterLocals, "the awaited function's named values");
    }

    [Test]
    private static async Task Agni_run_and_fmt_accept_async_programs(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f13cli");
        await kit.WriteAsync("waits.agni", Program, cancellationToken).ConfigureAwait(false);
        ProcessResult run = await kit.AgniAsync(cancellationToken, ["run", "waits.agni"]).ConfigureAwait(false);
        Check.Equal(0, run.ExitCode, "exit code. " + run.Error);
        Check.Equal("2\n", run.Output.ReplaceLineEndings("\n"), "what the program printed");
        ProcessResult format = await kit.AgniAsync(cancellationToken, ["fmt", "--check", "waits.agni"]).ConfigureAwait(false);
        Check.Equal(0, format.ExitCode, "the sample is in the standard layout. " + format.Output + format.Error);
    }

    private static (int[] Lines, string[] Locals) ReadDebugInfo(ProgramFiles files, string methodName)
    {
        int row;
        using (var pe = new PEReader(File.OpenRead(files.ProgramPath)))
        {
            MetadataReader reader = pe.GetMetadataReader();
            MethodDefinitionHandle handle = reader.MethodDefinitions.Single(h => reader.GetString(reader.GetMethodDefinition(h).Name) == methodName);
            row = MetadataTokens.GetRowNumber(handle);
        }

        using var stream = File.OpenRead(files.PdbPath);
        using MetadataReaderProvider provider = MetadataReaderProvider.FromPortablePdbStream(stream);
        MetadataReader pdb = provider.GetMetadataReader();
        MethodDebugInformation info = pdb.GetMethodDebugInformation(MetadataTokens.MethodDebugInformationHandle(row));
        int[] lines = [.. info.GetSequencePoints().Where(static p => !p.IsHidden).Select(static p => p.StartLine).Distinct().Order()];
        var locals = new List<string>();
        foreach (LocalScopeHandle scope in pdb.GetLocalScopes(MetadataTokens.MethodDefinitionHandle(row)))
        {
            foreach (LocalVariableHandle variable in pdb.GetLocalScope(scope).GetLocalVariables())
            {
                locals.Add(pdb.GetString(pdb.GetLocalVariable(variable).Name));
            }
        }

        return (lines, [.. locals.Distinct()]);
    }
}
