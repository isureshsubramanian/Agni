using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal static class CodeGenOutputTests
{
    private const string MappedSource =
        "fn main() {\n    let a = 40\n    var b = a + 2\n    if b > 10 {\n        print(\"big {b}\")\n    }\n    b += 1\n}\n";

    [Test]
    private static Task Compiler_output_files_and_debug_information(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("compiler output and debug information", Compiler_output_and_debug_information),
                ("writer rules and output files", WriterRuleTests.Writer_rules_and_output_files),
            ],
            cancellationToken);

    private static async Task Compiler_output_and_debug_information(CancellationToken cancellationToken)
    {
        (string Label, string Input, Func<string, CancellationToken, Task> Verify)[] fixtures =
        [
            (
                "Debug file maps loops and functions",
                "pdbloop",
                static async (input, cancellationToken) =>
                {
                    const string source = "fn twice(n: Int) -> Int {\n    return n * 2\n}\n\nfn main() {\n    var total = 0\n    for i in 0..3 {\n        total += twice(i)\n    }\n    print(\"{total}\")\n}\n";
                    using CodeGenKit kit = CodeGenKit.Open(input);
                    ProgramFiles files = await kit.CompileOrFailAsync(source, "pdbloop.agni", cancellationToken).ConfigureAwait(false);
                    (_, int[] twiceLines, _) = ReadDebugInfo(files, "twice");
                    Check.SameItems([2], twiceLines, "lines in twice");
                    (_, int[] mainLines, string[] locals) = ReadDebugInfo(files, "main");
                    foreach (int line in new[] { 6, 7, 8, 10, 11 })
                    {
                        Check.True(mainLines.Contains(line), "main should have a sequence point on line " + line + "; it has " + string.Join(",", mainLines));
                    }

                    Check.True(locals.Contains("total") && locals.Contains("i"), "locals total and i are named; got " + string.Join(",", locals));
                    ProcessResult run = await kit.RunAsync(files, cancellationToken).ConfigureAwait(false);
                    Check.Equal("6\n", run.Output, "what the program printed");
                }),
            (
                "Unknown name is returned and nothing is written",
                "unknown",
                static async (input, cancellationToken) =>
                {
                    using CodeGenKit kit = CodeGenKit.Open(input);
                    CompileResult result = await kit.CompileAsync("fn main() {\n    print(\"{totl}\")\n}\n", "unknown.agni", cancellationToken).ConfigureAwait(false);
                    Check.True(!result.Succeeded, "a program with an unknown name must not compile");
                    Check.True(result.Diagnostics.Any(static d => d.Code == DiagnosticCodes.UnknownName.Code),
                        "an unknown name is reported; got " + string.Join(",", result.Diagnostics.Select(static d => d.Code)));
                    Check.True(!Directory.Exists(kit.OutputFolder), "nothing is written for a program with errors");
                }),
            (
                "Program without main is refused",
                "nomain",
                static async (input, cancellationToken) =>
                {
                    using CodeGenKit kit = CodeGenKit.Open(input);
                    CompileResult result = await kit.CompileAsync("fn helper() -> Int {\n    return 1\n}\n", "nomain.agni", cancellationToken).ConfigureAwait(false);
                    Check.True(!result.Succeeded, "a program without main must not be written");
                    Check.True(result.Problems.Count + result.Diagnostics.Count(static d => d.Severity == Severity.Error) > 0, "the missing main is reported");
                    Check.True(!Directory.Exists(kit.OutputFolder), "nothing is written without main");
                }),
            (
                "Written files sit together with the runtime library",
                "files",
                static async (input, cancellationToken) =>
                {
                    using CodeGenKit kit = CodeGenKit.Open(input);
                    CompileResult result = await kit.CompileAsync("fn main() {\n    print(\"x\")\n}\n", "files.agni", cancellationToken).ConfigureAwait(false);
                    Check.True(result.Succeeded, string.Join(" ", result.Problems));
                    foreach (string name in new[] { "files.dll", "files.pdb", "files.runtimeconfig.json", AgniCompiler.RuntimeLibraryName })
                    {
                        Check.True(File.Exists(Path.Combine(kit.OutputFolder, name)), name + " is written");
                    }
                }),
        ];
        await FunctionRows.RunAsync(
            fixtures,
            static row => row.Label,
            static (row, token) => row.Verify(row.Input, token),
            cancellationToken).ConfigureAwait(false);
    }

    internal static async Task CheckSmokeRowsAsync(CancellationToken cancellationToken)
    {
        (string Label, string Input, Func<string, CancellationToken, Task> Verify)[] fixtures =
        [
            (
                "Debug file maps each statement to its agni line",
                "pdbmap",
                static async (input, cancellationToken) =>
                {
                    using CodeGenKit kit = CodeGenKit.Open(input);
                    ProgramFiles files = await kit.CompileOrFailAsync(MappedSource, "pdbmap.agni", cancellationToken).ConfigureAwait(false);
                    (string document, int[] lines, string[] locals) = ReadDebugInfo(files, "main");
                    Check.True(Path.IsPathFullyQualified(document), "the debug file records the full path (D-171); got " + document);
                    Check.Equal(Path.GetFullPath("pdbmap.agni"), document, "the source document named in the debug file");
                    Check.SameItems([2, 3, 4, 5, 7, 8], lines, "lines with a sequence point in main");
                    Check.SameItems(["a", "b"], locals, "local names in the debug file");
                }),
            (
                "Type error is returned and nothing is written",
                "typeerror",
                static async (input, cancellationToken) =>
                {
                    using CodeGenKit kit = CodeGenKit.Open(input);
                    CompileResult result = await kit.CompileAsync("fn main() {\n    let x: Int = \"no\"\n}\n", "typeerror.agni", cancellationToken).ConfigureAwait(false);
                    Check.True(!result.Succeeded, "a program with a type error must not compile");
                    Check.True(result.Diagnostics.Any(static d => d.Severity == Severity.Error && d.Code == DiagnosticCodes.TypeMismatch.Code),
                        "a type mismatch is reported; got " + string.Join(",", result.Diagnostics.Select(static d => d.Code)));
                    Check.True(!Directory.Exists(kit.OutputFolder), "nothing is written for a program with errors");
                }),
        ];
        await FunctionRows.RunAsync(
            fixtures,
            static row => row.Label,
            static (row, token) => row.Verify(row.Input, token),
            cancellationToken).ConfigureAwait(false);
    }

    private static (string Document, int[] Lines, string[] Locals) ReadDebugInfo(ProgramFiles files, string methodName)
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
        SequencePoint[] points = [.. info.GetSequencePoints().Where(static p => !p.IsHidden)];
        string document = pdb.GetString(pdb.GetDocument(points[0].Document).Name);
        int[] lines = [.. points.Select(static p => p.StartLine).Distinct().Order()];
        var locals = new List<string>();
        foreach (LocalScopeHandle scope in pdb.GetLocalScopes(MetadataTokens.MethodDefinitionHandle(row)))
        {
            foreach (LocalVariableHandle variable in pdb.GetLocalScope(scope).GetLocalVariables())
            {
                locals.Add(pdb.GetString(pdb.GetLocalVariable(variable).Name));
            }
        }

        return (document, lines, [.. locals.Distinct()]);
    }
}
