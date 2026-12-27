using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Agni.Metadata;

public sealed class LibraryFile : IDisposable
{
    private readonly PEReader _peReader;
    private readonly Dictionary<TypeKey, TypeDefinitionHandle> _publicTypes = [];
    private readonly Dictionary<TypeKey, string> _forwarders = [];

    private LibraryFile(string path, PEReader peReader, MetadataReader reader)
    {
        Path = path;
        _peReader = peReader;
        Reader = reader;
        AssemblyDefinition assembly = reader.GetAssemblyDefinition();
        Name = reader.GetString(assembly.Name);
        Version = assembly.Version;
        IndexPublicTypes();
        IndexForwarders();
    }

    public string Path { get; }

    public string Name { get; }

    public Version Version { get; }

    public MetadataReader Reader { get; }

    public IReadOnlyDictionary<TypeKey, TypeDefinitionHandle> PublicTypes => _publicTypes;

    public IReadOnlyDictionary<TypeKey, string> Forwarders => _forwarders;

    internal static LibraryFile? FromBytes(string path, byte[] bytes, out string? problem)
    {
        var peReader = new PEReader(System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(bytes));
        try
        {
            if (!peReader.HasMetadata)
            {
                problem = $"'{path}' is not a .NET library (it has no .NET metadata).";
                peReader.Dispose();
                return null;
            }

            MetadataReader reader = peReader.GetMetadataReader();
            if (!reader.IsAssembly)
            {
                problem = $"'{path}' is a .NET module, not a library.";
                peReader.Dispose();
                return null;
            }

            problem = null;
            return new LibraryFile(path, peReader, reader);
        }
        catch (BadImageFormatException exception)
        {
            problem = $"'{path}' could not be read as a .NET library: {exception.Message}";
            peReader.Dispose();
            return null;
        }
    }

    public TypeKey KeyOf(TypeDefinitionHandle handle)
    {
        TypeDefinition type = Reader.GetTypeDefinition(handle);
        string name = Reader.GetString(type.Name);
        TypeDefinitionHandle outer = type.GetDeclaringType();
        for (int depth = 0; !outer.IsNil; depth++)
        {
            CheckNestingDepth(depth);
            TypeDefinition outerType = Reader.GetTypeDefinition(outer);
            name = Reader.GetString(outerType.Name) + "+" + name;
            type = outerType;
            outer = type.GetDeclaringType();
        }

        return new TypeKey(Reader.GetString(type.Namespace), name);
    }

    public bool IsVisible(TypeDefinitionHandle handle)
    {
        TypeDefinition type = Reader.GetTypeDefinition(handle);
        for (int depth = 0; ; depth++)
        {
            CheckNestingDepth(depth);
            System.Reflection.TypeAttributes visibility = type.Attributes & System.Reflection.TypeAttributes.VisibilityMask;
            TypeDefinitionHandle outer = type.GetDeclaringType();
            if (outer.IsNil)
            {
                return visibility == System.Reflection.TypeAttributes.Public;
            }

            if (visibility != System.Reflection.TypeAttributes.NestedPublic)
            {
                return false;
            }

            type = Reader.GetTypeDefinition(outer);
        }
    }

    private static void CheckNestingDepth(int depth)
    {
        if (depth >= 64)
        {
            throw new BadImageFormatException("Invalid .NET type nesting.");
        }
    }

    public void Dispose() => _peReader.Dispose();

    private void IndexPublicTypes()
    {
        foreach (TypeDefinitionHandle handle in Reader.TypeDefinitions)
        {
            if (IsVisible(handle))
            {
                _publicTypes.TryAdd(KeyOf(handle), handle);
            }
        }
    }

    private void IndexForwarders()
    {
        foreach (ExportedTypeHandle handle in Reader.ExportedTypes)
        {
            ExportedType exported = Reader.GetExportedType(handle);
            if (!exported.IsForwarder && exported.Implementation.Kind != HandleKind.ExportedType)
            {
                continue;
            }

            (TypeKey key, string? target) = ForwardOf(exported);
            if (target is not null)
            {
                _forwarders.TryAdd(key, target);
            }
        }
    }

    private (TypeKey Key, string? Target) ForwardOf(ExportedType exported)
    {
        string name = Reader.GetString(exported.Name);
        string ns = Reader.GetString(exported.Namespace);
        EntityHandle implementation = exported.Implementation;
        for (int depth = 0; implementation.Kind == HandleKind.ExportedType; depth++)
        {
            CheckNestingDepth(depth);
            ExportedType outer = Reader.GetExportedType((ExportedTypeHandle)implementation);
            name = Reader.GetString(outer.Name) + "+" + name;
            ns = Reader.GetString(outer.Namespace);
            implementation = outer.Implementation;
        }

        string? target = implementation.Kind == HandleKind.AssemblyReference
            ? Reader.GetString(Reader.GetAssemblyReference((AssemblyReferenceHandle)implementation).Name)
            : null;
        return (new TypeKey(ns, name), target);
    }
}

public readonly record struct TypeKey(string Namespace, string Name)
{
    public string FullName => Namespace.Length == 0 ? Name : Namespace + "." + Name;

    public override string ToString() => FullName;

    public static TypeKey Parse(string fullName)
    {
        ArgumentNullException.ThrowIfNull(fullName);
        int plus = fullName.IndexOf('+', StringComparison.Ordinal);
        string outerPart = plus < 0 ? fullName : fullName[..plus];
        int dot = outerPart.LastIndexOf('.');
        return dot < 0
            ? new TypeKey(string.Empty, fullName)
            : new TypeKey(fullName[..dot], fullName[(dot + 1)..]);
    }
}
