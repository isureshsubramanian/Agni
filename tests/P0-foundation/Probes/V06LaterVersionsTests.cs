using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Agni.TestRunner;

namespace Agni.Tests.Foundation.Probes;

internal static class V06LaterVersionsTests
{
    [Test]
    private static async Task V06_written_program_names_the_base_library_the_compiler_runs_on(CancellationToken cancellationToken)
    {
        string folder = Repo.NewTempFolder("v06");
        try
        {
            await V01ProgramWriterTests.WriteHelloAsync(folder, cancellationToken).ConfigureAwait(false);
            byte[] bytes = await File.ReadAllBytesAsync(Path.Combine(folder, "hello.dll"), cancellationToken).ConfigureAwait(false);
            using var program = new PEReader(new MemoryStream(bytes));
            MetadataReader reader = program.GetMetadataReader();
            var references = reader.AssemblyReferences
                .Select(reader.GetAssemblyReference)
                .Select(r => $"{reader.GetString(r.Name)} {r.Version.Major}")
                .Order(StringComparer.Ordinal);
            Check.SameItems(
                [$"System.Console {Environment.Version.Major}", $"System.Private.CoreLib {Environment.Version.Major}"],
                references,
                "libraries the written program asks for");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
