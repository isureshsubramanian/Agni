using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Agni.TestRunner;

namespace Agni.Tests.Foundation.Probes;

internal static class Emitted
{
    public static async Task SaveAsync(
        PersistedAssemblyBuilder assembly, MethodBuilder entryPoint, string folder, string name, CancellationToken cancellationToken)
    {
        MetadataBuilder metadata = assembly.GenerateMetadata(out BlobBuilder il, out BlobBuilder fieldData, out MetadataBuilder pdbMetadata);
        var entry = (MethodDefinitionHandle)MetadataTokens.Handle(entryPoint.MetadataToken);

        var pdbBuilder = new PortablePdbBuilder(pdbMetadata, metadata.GetRowCounts(), entry);
        var pdbBlob = new BlobBuilder();
        BlobContentId pdbId = pdbBuilder.Serialize(pdbBlob);
        await File.WriteAllBytesAsync(Path.Combine(folder, name + ".pdb"), pdbBlob.ToArray(), cancellationToken).ConfigureAwait(false);

        var debug = new DebugDirectoryBuilder();
        debug.AddCodeViewEntry(name + ".pdb", pdbId, pdbBuilder.FormatVersion);

        var program = new ManagedPEBuilder(
            new PEHeaderBuilder(imageCharacteristics: Characteristics.ExecutableImage),
            new MetadataRootBuilder(metadata),
            il,
            mappedFieldData: fieldData,
            debugDirectoryBuilder: debug,
            entryPoint: entry);
        var programBlob = new BlobBuilder();
        program.Serialize(programBlob);
        await File.WriteAllBytesAsync(Path.Combine(folder, name + ".dll"), programBlob.ToArray(), cancellationToken).ConfigureAwait(false);

        const string RuntimeConfig = """
            {
              "runtimeOptions": {
                "tfm": "net11.0",
                "framework": { "name": "Microsoft.NETCore.App", "version": "11.0.0" }
              }
            }
            """;
        await File.WriteAllTextAsync(Path.Combine(folder, name + ".runtimeconfig.json"), RuntimeConfig, cancellationToken).ConfigureAwait(false);
    }

    public static Task<ProcessResult> RunAsync(
        string folder, string name, IReadOnlyDictionary<string, string?>? environment, CancellationToken cancellationToken) =>
        ProcessRun.RunAsync(ProcessRun.DotnetPath(), [Path.Combine(folder, name + ".dll")], folder, environment, cancellationToken);
}
