using System.Collections.Immutable;
using System.Text;
using Agni.Core;

namespace Agni.Emit;

public sealed class ProgramImage
{
    internal ProgramImage(string name, ImmutableArray<byte> program, ImmutableArray<byte> pdb, string runtimeConfig)
    {
        Name = name;
        Program = program;
        Pdb = pdb;
        RuntimeConfig = runtimeConfig;
    }

    public string Name { get; }

    public ImmutableArray<byte> Program { get; }

    public ImmutableArray<byte> Pdb { get; }

    public string RuntimeConfig { get; }
}

public sealed record ProgramFiles(string ProgramPath, string PdbPath, string RuntimeConfigPath);

public sealed record EmbeddedResource(string Name, ImmutableArray<byte> Content);

public sealed partial class ProgramWriter
{
    private readonly List<ClassWriter> _classes = [];
    private readonly List<SequenceWriter> _sequences = [];
    private readonly List<SourceDocument> _documents = [];
    private readonly List<EmbeddedResource> _resources = [];

    public ProgramWriter(ReferenceCatalog libraries, TargetProfile profile, string assemblyName, Version version)
    {
        ArgumentNullException.ThrowIfNull(libraries);
        ArgumentNullException.ThrowIfNull(profile);
        CheckName(assemblyName, nameof(assemblyName));
        ArgumentNullException.ThrowIfNull(version);
        if (HasForbiddenCharacter(assemblyName))
        {
            throw new ArgumentException("The program name '" + assemblyName + "' cannot be used as a file name.", nameof(assemblyName));
        }

        Libraries = libraries;
        Profile = profile;
        AssemblyName = assemblyName;
        Version = version;
    }

    public ReferenceCatalog Libraries { get; }

    public TargetProfile Profile { get; }

    public string AssemblyName { get; }

    public Version Version { get; }

    internal Dictionary<string, ClrType> ExternalTypes { get; } = new(StringComparer.Ordinal);

    internal ClrType ResolveExternalType(ClrType type) =>
        ExternalTypes.TryGetValue(type.Key, out ClrType? external) ? external
        : type.Kind == ClrTypeKind.GenericInstance
            ? ClrType.GenericInstance(ResolveExternalType(type.Element!), [.. type.Arguments.Select(ResolveExternalType)])
            : type;

    public string RootNamespace { get; init; } = string.Empty;

    internal bool InvariantGlobalization { get; set; } = true;

    internal IReadOnlyList<LibraryIdentity> DatabaseDependencies { get; set; } = [];

    internal string? OldestVersion { get; set; }

    public MethodWriter? EntryPoint { get; private set; }

    public IReadOnlyList<ClassWriter> Classes => _classes;

    public IReadOnlyList<SourceDocument> Documents => _documents;

    public IReadOnlyList<EmbeddedResource> Resources => _resources;

    public void AddResource(string name, ImmutableArray<byte> content)
    {
        CheckName(name, nameof(name));
        if (_resources.Any(r => string.Equals(r.Name, name, StringComparison.Ordinal)))
        {
            throw new ArgumentException("The resource " + name + " is already added.", nameof(name));
        }

        _resources.Add(new EmbeddedResource(name, content));
    }

    internal IReadOnlyList<SequenceWriter> Sequences => _sequences;

    internal SequenceWriter DefineSequence(ClassWriter enclosing, CoreFunction function)
    {
        var sequence = new SequenceWriter(enclosing, function, _sequences.Count);
        _sequences.Add(sequence);
        return sequence;
    }

    public SourceDocument AddDocument(string name, string? sourceText)
    {
        CheckName(name, nameof(name));
        var document = new SourceDocument(this, _documents.Count + 1, name, sourceText);
        _documents.Add(document);
        return document;
    }

    public ClassWriter DefineStaticClass(string namespaceName, string name) => DefineStaticClass(namespaceName, name, document: null);

    internal ClassWriter DefineStaticClass(string namespaceName, string name, SourceDocument? document)
    {
        ArgumentNullException.ThrowIfNull(namespaceName);
        CheckName(name, nameof(name));
        if (_classes.Any(c => c.Namespace == namespaceName && c.Name == name))
        {
            throw new ArgumentException("The class " + namespaceName + "." + name + " is already defined.", nameof(name));
        }

        var type = new ClassWriter(this, namespaceName, name) { Document = document };
        _classes.Add(type);
        return type;
    }

    public void SetEntryPoint(MethodWriter main)
    {
        ArgumentNullException.ThrowIfNull(main);
        if (!ReferenceEquals(main.DeclaringClass.Program, this))
        {
            throw new ArgumentException("The entry point belongs to another program.", nameof(main));
        }

        if (main.Parameters.Count != 0 || main.IsRuntimeAsync || !(main.ReturnType.IsVoid || main.ReturnType.Equals(ClrType.ExitCode)))
        {
            throw new ArgumentException("The entry point must take no parameters and return nothing or a 32-bit exit code.", nameof(main));
        }

        EntryPoint = main;
    }

    public ProgramImage Build()
    {
        foreach (MethodWriter method in _classes.SelectMany(static c => c.Methods).Concat(_sequences.SelectMany(static s => s.Methods)).Concat(_keepers.SelectMany(static k => k.Methods)))
        {
            method.CheckComplete();
        }

        return new MetadataEmitter(this).Emit();
    }

    public async Task<ProgramFiles> SaveAsync(string folder, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ProgramImage image = Build();
        Directory.CreateDirectory(folder);
        var files = new ProgramFiles(
            Path.Combine(folder, AssemblyName + ".dll"),
            Path.Combine(folder, AssemblyName + ".pdb"),
            Path.Combine(folder, AssemblyName + ".runtimeconfig.json"));
        await File.WriteAllBytesAsync(files.ProgramPath, image.Program.AsMemory(), cancellationToken).ConfigureAwait(false);
        await File.WriteAllBytesAsync(files.PdbPath, image.Pdb.AsMemory(), cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(files.RuntimeConfigPath, image.RuntimeConfig, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        return files;
    }

    internal static bool HasForbiddenCharacter(string name) => name.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|', ';']) >= 0;

    internal static void CheckName(string name, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))
        {
            throw new ArgumentException("A name must have visible characters.", parameterName);
        }
    }
}
