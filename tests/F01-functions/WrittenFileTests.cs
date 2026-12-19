using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using Agni.Emit;
using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal static class WrittenFileTests
{
    [Test]
    private static async Task Written_assembly_metadata_debug_files_and_configuration(CancellationToken cancellationToken)
    {
        (string Label, string Input, Func<string, CancellationToken, Task> Verify)[] fixtures =
        [
            (
                "References copy the reference files versions not the running runtime",
                "refversion",
                static async (input, cancellationToken) =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync(input, cancellationToken).ConfigureAwait(false);
                    ProgramFiles files = await SamplePrograms.Hello(kit, "hello").SaveAsync(kit.Folder, cancellationToken).ConfigureAwait(false);
                    Dictionary<string, (Version Version, string Token)> references = await ReferencesAsync(files.ProgramPath, cancellationToken).ConfigureAwait(false);

                    byte[] referenceFile = await File.ReadAllBytesAsync(Path.Combine(kit.Catalog.ReferenceFolder, "System.Runtime.dll"), cancellationToken).ConfigureAwait(false);
                    using var pe = new PEReader(ImmutableArray.Create(referenceFile));
                    Version packVersion = pe.GetMetadataReader().GetAssemblyDefinition().Version;
                    Check.Equal(packVersion, references["System.Runtime"].Version, "System.Runtime version equals the reference file's");
                    Check.Contains(Path.Combine("packs", "Microsoft.NETCore.App.Ref"), kit.Catalog.ReferenceFolder);
                }),
            (
                "Agni runtime is referenced by its built name and version",
                "runtimeref",
                static async (input, cancellationToken) =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync(input, cancellationToken).ConfigureAwait(false);
                    ProgramWriter program = kit.NewProgram("uses-runtime");
                    ClassWriter type = program.DefineStaticClass(string.Empty, "Program");
                    MethodWriter main = WriterKit.DefineMain(type);
                    main.LoadInt(5);
                    main.LoadText("x.agni");
                    main.LoadInt32(1);
                    main.LoadInt32(1);
                    ClrType location = kit.Type("Agni.Runtime.SourceLocation");
                    main.NewObject(kit.Catalog.FindConstructor(location, [ClrType.AgniText, ClrType.ExitCode, ClrType.ExitCode]).Value);
                    main.Call(kit.Method("Agni.Runtime.CheckedInt", "Negate", ClrType.AgniInt, location));
                    main.Emit(ILOpCode.Pop);
                    main.Return();
                    program.SetEntryPoint(main);
                    ProgramFiles files = await program.SaveAsync(kit.Folder, cancellationToken).ConfigureAwait(false);

                    Dictionary<string, (Version Version, string Token)> references = await ReferencesAsync(files.ProgramPath, cancellationToken).ConfigureAwait(false);
                    Version built = typeof(Agni.Runtime.CheckedInt).Assembly.GetName().Version!;
                    Check.True(references.ContainsKey("Agni.Runtime"), "Agni.Runtime is referenced");
                    Check.Equal(built, references["Agni.Runtime"].Version, "Agni.Runtime version");
                    Check.SameItems(["Agni.Runtime", "System.Runtime"], references.Keys.Order(StringComparer.Ordinal), "libraries the program names");
                }),
            (
                "Debug file names the agni document with language and hash",
                "pdbdoc",
                static async (input, cancellationToken) =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync(input, cancellationToken).ConfigureAwait(false);
                    ProgramFiles files = await SamplePrograms.Hello(kit, "hello").SaveAsync(kit.Folder, cancellationToken).ConfigureAwait(false);
                    using MetadataReaderProvider provider = await PdbAsync(files.PdbPath, cancellationToken).ConfigureAwait(false);
                    MetadataReader pdb = provider.GetMetadataReader();

                    Document document = pdb.GetDocument(pdb.Documents.Single());
                    Check.Equal("hello.agni", pdb.GetString(document.Name), "document name");
                    Check.Equal(AgniLanguage.Id, pdb.GetGuid(document.Language), "document language");
                    Check.Equal(AgniLanguage.Sha256HashAlgorithm, pdb.GetGuid(document.HashAlgorithm), "hash algorithm");
                    Check.Equal(
                        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(SamplePrograms.HelloSource))),
                        Convert.ToHexString(pdb.GetBlobBytes(document.Hash)),
                        "source hash");
                }),
            (
                "Debug file names local values",
                "pdblocals",
                static async (input, cancellationToken) =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync(input, cancellationToken).ConfigureAwait(false);
                    ProgramFiles files = await SamplePrograms.SumLoop(kit, "sum", 3).SaveAsync(kit.Folder, cancellationToken).ConfigureAwait(false);
                    using MetadataReaderProvider provider = await PdbAsync(files.PdbPath, cancellationToken).ConfigureAwait(false);
                    MetadataReader pdb = provider.GetMetadataReader();

                    Check.SameItems(
                        ["0:i", "1:total"],
                        pdb.LocalVariables.Select(h => pdb.GetLocalVariable(h)).Select(v => v.Index + ":" + pdb.GetString(v.Name)),
                        "local values a debugger can show");
                    LocalScope scope = pdb.GetLocalScope(pdb.LocalScopes.Single());
                    Check.Equal(0, scope.StartOffset, "scope start");
                    Check.True(scope.Length > 0, "the scope covers the method body");
                }),
            (
                "Program names its debug file with codeview checksum and reproducible entries",
                "codeview",
                static async (input, cancellationToken) =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync(input, cancellationToken).ConfigureAwait(false);
                    ProgramFiles files = await SamplePrograms.Hello(kit, "hello").SaveAsync(kit.Folder, cancellationToken).ConfigureAwait(false);
                    byte[] programBytes = await File.ReadAllBytesAsync(files.ProgramPath, cancellationToken).ConfigureAwait(false);
                    using var program = new PEReader(ImmutableArray.Create(programBytes));
                    ImmutableArray<DebugDirectoryEntry> entries = program.ReadDebugDirectory();

                    DebugDirectoryEntry codeView = entries.Single(static e => e.Type == DebugDirectoryEntryType.CodeView);
                    CodeViewDebugDirectoryData data = program.ReadCodeViewDebugDirectoryData(codeView);
                    Check.Equal("hello.pdb", data.Path, "debug file named in the program");

                    using MetadataReaderProvider provider = await PdbAsync(files.PdbPath, cancellationToken).ConfigureAwait(false);
                    ImmutableArray<byte> pdbId = provider.GetMetadataReader().DebugMetadataHeader!.Id;
                    Check.Equal(new Guid(pdbId.AsSpan(0, 16)), data.Guid, "the program and its debug file share one id");

                    DebugDirectoryEntry checksum = entries.Single(static e => e.Type == DebugDirectoryEntryType.PdbChecksum);
                    PdbChecksumDebugDirectoryData checksumData = program.ReadPdbChecksumDebugDirectoryData(checksum);
                    Check.Equal("SHA256", checksumData.AlgorithmName, "checksum algorithm");
                    Check.Equal(32, checksumData.Checksum.Length, "checksum length");
                    Check.True(entries.Any(static e => e.Type == DebugDirectoryEntryType.Reproducible), "reproducible entry");
                }),
            (
                "Different input gives a different module id",
                "mvid",
                static async (input, cancellationToken) =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync(input, cancellationToken).ConfigureAwait(false);
                    Guid first = ModuleId(SamplePrograms.Factorial(kit, "factorial", 10).Build());
                    Guid second = ModuleId(SamplePrograms.Factorial(kit, "factorial", 11).Build());
                    Check.True(first != second, "a changed program gets a new module id");
                }),
            (
                "Runtimeconfig is written for the profile",
                "runtimeconfig",
                static async (input, cancellationToken) =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync(input, cancellationToken).ConfigureAwait(false);
                    ProgramFiles files = await SamplePrograms.Hello(kit, "hello").SaveAsync(kit.Folder, cancellationToken).ConfigureAwait(false);
                    string text = await File.ReadAllTextAsync(files.RuntimeConfigPath, cancellationToken).ConfigureAwait(false);
                    Check.Equal(RuntimeConfigWriter.Write(TargetProfiles.Default), text, "runtimeconfig.json");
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
                "References name the public version 11 libraries and not corelib",
                "refs",
                static async (input, cancellationToken) =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync(input, cancellationToken).ConfigureAwait(false);
                    ProgramFiles files = await SamplePrograms.Hello(kit, "hello").SaveAsync(kit.Folder, cancellationToken).ConfigureAwait(false);
                    Dictionary<string, (Version Version, string Token)> references = await ReferencesAsync(files.ProgramPath, cancellationToken).ConfigureAwait(false);

                    Check.SameItems(["System.Console", "System.Runtime"], references.Keys.Order(StringComparer.Ordinal), "libraries the program names");
                    foreach (string name in new[] { "System.Runtime", "System.Console" })
                    {
                        Check.Equal(11, references[name].Version.Major, name + " major version");
                        Check.Equal("b03f5f7f11d50a3a", references[name].Token, name + " public key token");
                    }

                    Check.True(!references.ContainsKey("System.Private.CoreLib"), "the private base library is never named");
                }),
            (
                "Debug file maps code to agni lines and columns",
                "pdblines",
                static async (input, cancellationToken) =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync(input, cancellationToken).ConfigureAwait(false);
                    ProgramFiles files = await SamplePrograms.Hello(kit, "hello").SaveAsync(kit.Folder, cancellationToken).ConfigureAwait(false);
                    using MetadataReaderProvider provider = await PdbAsync(files.PdbPath, cancellationToken).ConfigureAwait(false);
                    MetadataReader pdb = provider.GetMetadataReader();

                    var points = new List<string>();
                    foreach (MethodDebugInformationHandle handle in pdb.MethodDebugInformation)
                    {
                        points.AddRange(pdb.GetMethodDebugInformation(handle).GetSequencePoints()
                            .Select(static p => p.Offset + "@" + p.StartLine + ":" + p.StartColumn + "-" + p.EndLine + ":" + p.EndColumn));
                    }

                    Check.SameItems(["0@2:5-2:23", "20@3:5-3:41", "36@4:1-4:2"], points, "sequence points (IL offset @ line:column range)");
                }),
            (
                "Same input gives the same bytes",
                "deterministic",
                static async (input, cancellationToken) =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync(input, cancellationToken).ConfigureAwait(false);
                    ProgramImage first = SamplePrograms.Factorial(kit, "factorial", 10).Build();
                    ProgramImage second = SamplePrograms.Factorial(kit, "factorial", 10).Build();
                    Check.True(first.Program.AsSpan().SequenceEqual(second.Program.AsSpan()), "program bytes are identical");
                    Check.True(first.Pdb.AsSpan().SequenceEqual(second.Pdb.AsSpan()), "debug file bytes are identical");

                    using var pe = new PEReader(first.Program);
                    MetadataReader reader = pe.GetMetadataReader();
                    Check.True(reader.GetGuid(reader.GetModuleDefinition().Mvid) != Guid.Empty, "the module id is filled in from the content");
                }),
        ];
        await FunctionRows.RunAsync(
            fixtures,
            static row => row.Label,
            static (row, token) => row.Verify(row.Input, token),
            cancellationToken).ConfigureAwait(false);
    }

    private static Guid ModuleId(ProgramImage image)
    {
        using var pe = new PEReader(image.Program);
        MetadataReader reader = pe.GetMetadataReader();
        return reader.GetGuid(reader.GetModuleDefinition().Mvid);
    }

    private static async Task<MetadataReaderProvider> PdbAsync(string path, CancellationToken cancellationToken)
    {
        byte[] bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        return MetadataReaderProvider.FromPortablePdbImage(ImmutableArray.Create(bytes));
    }

    private static async Task<Dictionary<string, (Version Version, string Token)>> ReferencesAsync(string path, CancellationToken cancellationToken)
    {
        byte[] bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        using var pe = new PEReader(ImmutableArray.Create(bytes));
        MetadataReader reader = pe.GetMetadataReader();
        var references = new Dictionary<string, (Version Version, string Token)>(StringComparer.Ordinal);
        foreach (AssemblyReferenceHandle handle in reader.AssemblyReferences)
        {
            AssemblyReference reference = reader.GetAssemblyReference(handle);
            references[reader.GetString(reference.Name)] = (reference.Version, Convert.ToHexStringLower(reader.GetBlobBytes(reference.PublicKeyOrToken)));
        }

        return references;
    }
}
