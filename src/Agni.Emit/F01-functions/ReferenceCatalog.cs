using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;

namespace Agni.Emit;

public sealed partial class ReferenceCatalog : IDisposable
{
    private readonly List<LibraryFile> _files;
    private readonly Dictionary<string, TypeEntry> _types;

    private ReferenceCatalog(List<LibraryFile> files, Dictionary<string, TypeEntry> types, string referenceFolder)
    {
        _files = files;
        _types = types;
        ReferenceFolder = referenceFolder;
        Libraries = [.. files.Select(static f => f.Identity)];
    }

    public string ReferenceFolder { get; }

    public IReadOnlyList<LibraryIdentity> Libraries { get; }

    public static async Task<Outcome<ReferenceCatalog>> OpenAsync(
        TargetProfile profile, string dotnetRoot, IReadOnlyList<string> extraLibraries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(extraLibraries);
        Outcome<string> folder = await ReferencePack.LocateAsync(profile, dotnetRoot, cancellationToken).ConfigureAwait(false);
        if (!folder.Succeeded)
        {
            return Outcome.Failed<ReferenceCatalog>(string.Join(" ", folder.Problems));
        }

        Outcome<IReadOnlyList<string>> web = await WebLibraries.ReferencesAsync(profile, dotnetRoot, cancellationToken).ConfigureAwait(false);
        if (!web.Succeeded)
        {
            return Outcome.Failed<ReferenceCatalog>(string.Join(" ", web.Problems));
        }

        return await OpenFolderAsync(folder.Value, profile.IsWeb ? [.. web.Value, .. extraLibraries] : extraLibraries, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<Outcome<ReferenceCatalog>> OpenFolderAsync(
        string referenceFolder, IReadOnlyList<string> extraLibraries, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(referenceFolder);
        ArgumentNullException.ThrowIfNull(extraLibraries);
        if (!Directory.Exists(referenceFolder))
        {
            return Outcome.Failed<ReferenceCatalog>("The reference library folder '" + referenceFolder + "' does not exist.");
        }

        foreach (string extra in extraLibraries)
        {
            if (!File.Exists(extra))
            {
                return Outcome.Failed<ReferenceCatalog>("The library '" + extra + "' does not exist.");
            }
        }

        List<string> paths = [.. Directory.EnumerateFiles(referenceFolder, "*.dll").Order(StringComparer.Ordinal), .. extraLibraries];
        var files = new List<LibraryFile>();
        var types = new Dictionary<string, TypeEntry>(StringComparer.Ordinal);
        try
        {
            foreach (string path in paths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                byte[] bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
                LibraryFile? file = LibraryFile.TryOpen(path, bytes);
                if (file is null)
                {
                    continue;
                }

                files.Add(file);
                file.AddPublicTypes(types);
            }
        }
        catch
        {
            foreach (LibraryFile file in files)
            {
                file.Dispose();
            }

            throw;
        }

        return Outcome.Ok(new ReferenceCatalog(files, types, referenceFolder));
    }

    public LibraryIdentity? FindLibrary(string name) =>
        Libraries.FirstOrDefault(l => string.Equals(l.Name, name, StringComparison.Ordinal));

    public LibraryIdentity? LibraryDefining(string fullName) =>
        _types.TryGetValue(fullName, out TypeEntry? entry) ? entry.File.Identity : null;

    public Outcome<ClrType> FindType(string fullName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullName);
        if (ClrType.TryGetPrimitive(fullName, out ClrType primitive))
        {
            return Outcome.Ok(primitive);
        }

        return _types.TryGetValue(fullName, out TypeEntry? entry)
            ? Outcome.Ok(entry.Type)
            : Outcome.Failed<ClrType>("The type '" + fullName + "' is not a public type of the reference libraries in '" + ReferenceFolder + "'.");
    }

    public Outcome<ClrType> FindGenericType(string fullName, IReadOnlyList<ClrType> typeArguments)
    {
        ArgumentNullException.ThrowIfNull(typeArguments);
        Outcome<ClrType> definition = FindType(fullName + "`" + typeArguments.Count.ToString(CultureInfo.InvariantCulture));
        return definition.Succeeded ? Outcome.Ok(ClrType.GenericInstance(definition.Value, typeArguments)) : definition;
    }

    public Outcome<MethodTarget> FindMethod(ClrType owner, string name, IReadOnlyList<ClrType> parameters)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(parameters);
        ClrType definition = owner.Kind == ClrTypeKind.GenericInstance ? owner.Element! : owner;
        string wanted = owner.Key + "." + name + "(" + string.Join(", ", parameters.Select(static p => p.Key)) + ")";
        if (definition.Kind is not (ClrTypeKind.Named or ClrTypeKind.Primitive) || !_types.TryGetValue(definition.Key, out TypeEntry? entry))
        {
            return Outcome.Failed<MethodTarget>("The method " + wanted + " cannot be looked up: its type is not in the reference libraries.");
        }

        MetadataReader reader = entry.File.Reader;
        var decoder = new SignatureDecoderProvider(this);
        var sameName = new List<string>();
        foreach (MethodDefinitionHandle handle in reader.GetTypeDefinition(entry.Handle).GetMethods())
        {
            MethodDefinition method = reader.GetMethodDefinition(handle);
            if (!reader.StringComparer.Equals(method.Name, name) || (method.Attributes & MethodAttributes.MemberAccessMask) != MethodAttributes.Public)
            {
                continue;
            }

            MethodSignature<ClrType> signature = method.DecodeSignature(decoder, genericContext: null);
            sameName.Add("(" + string.Join(", ", signature.ParameterTypes.Select(static p => p.Key)) + ")");
            if (signature.GenericParameterCount != 0
                || signature.Header.CallingConvention != SignatureCallingConvention.Default
                || signature.ParameterTypes.Length != parameters.Count
                || !signature.ReturnType.IsSupported
                || !signature.ParameterTypes.All(static p => p.IsSupported))
            {
                continue;
            }

            bool matches = true;
            for (int i = 0; i < parameters.Count && matches; i++)
            {
                matches = signature.ParameterTypes[i].Substitute(owner.Arguments).Equals(parameters[i]);
            }

            if (matches)
            {
                bool isStatic = (method.Attributes & MethodAttributes.Static) != 0;
                return Outcome.Ok(new MethodTarget(owner, name, isStatic, signature.ReturnType, [.. signature.ParameterTypes]));
            }
        }

        string known = sameName.Count == 0 ? " It has no public method of that name." : " Its public overloads are: " + string.Join("; ", sameName) + ".";
        return Outcome.Failed<MethodTarget>("The method " + wanted + " was not found in " + entry.File.Identity + "." + known);
    }

    internal bool HasClosedChoice(ClrType owner, IEnumerable<string> cases)
    {
        if (!_types.TryGetValue(owner.Key, out TypeEntry? entry))
        {
            return false;
        }

        MetadataReader reader = entry.File.Reader;
        TypeDefinition choice = reader.GetTypeDefinition(entry.Handle);
        return (choice.Attributes & TypeAttributes.Abstract) != 0 && choice.GetNestedTypes().Select(reader.GetTypeDefinition)
            .Where(t => t.BaseType == entry.Handle && (t.Attributes & TypeAttributes.Sealed) != 0)
            .Select(t => reader.GetString(t.Name)).ToHashSet(StringComparer.Ordinal).SetEquals(cases);
    }

    internal bool HasImmutableField(ClrType owner, string name, ClrType type)
    {
        if (!_types.TryGetValue(owner.Key, out TypeEntry? entry))
        {
            return false;
        }

        MetadataReader reader = entry.File.Reader;
        return reader.GetTypeDefinition(entry.Handle).GetFields().Select(reader.GetFieldDefinition)
            .Any(f => reader.StringComparer.Equals(f.Name, name)
                && (f.Attributes & (FieldAttributes.FieldAccessMask | FieldAttributes.Static | FieldAttributes.InitOnly)) == (FieldAttributes.Public | FieldAttributes.InitOnly)
                && f.DecodeSignature(new SignatureDecoderProvider(this), genericContext: null).Equals(type));
    }

    public Outcome<MethodTarget> FindConstructor(ClrType owner, IReadOnlyList<ClrType> parameters) => FindMethod(owner, ".ctor", parameters);

    public void Dispose()
    {
        foreach (LibraryFile file in _files)
        {
            file.Dispose();
        }
    }

    private ClrType Resolve(string namespaceName, string name, byte rawTypeKind)
    {
        string fullName = namespaceName.Length == 0 ? name : namespaceName + "." + name;
        if (ClrType.TryGetPrimitive(fullName, out ClrType primitive))
        {
            return primitive;
        }

        if (!_types.TryGetValue(fullName, out TypeEntry? entry))
        {
            return ClrType.Unsupported(fullName);
        }

        bool valueType = (SignatureTypeKind)rawTypeKind == SignatureTypeKind.ValueType || entry.Type.IsValueType;
        return valueType == entry.Type.IsValueType ? entry.Type : ClrType.Named(namespaceName, name, entry.File.Identity, valueType);
    }

    private static bool IsPublic(MetadataReader reader, TypeDefinition type) =>
        (type.Attributes & TypeAttributes.VisibilityMask) switch
        {
            TypeAttributes.Public => true,
            TypeAttributes.NestedPublic => IsPublic(reader, reader.GetTypeDefinition(type.GetDeclaringType())),
            _ => false,
        };

    private static (string Namespace, string Name) DefinitionName(MetadataReader reader, TypeDefinitionHandle handle)
    {
        TypeDefinition type = reader.GetTypeDefinition(handle);
        string name = reader.GetString(type.Name);
        if (!type.IsNested)
        {
            return (reader.GetString(type.Namespace), name);
        }

        (string namespaceName, string parent) = DefinitionName(reader, type.GetDeclaringType());
        return (namespaceName, parent + "+" + name);
    }

    private static (string Namespace, string Name) ReferenceName(MetadataReader reader, TypeReferenceHandle handle)
    {
        TypeReference type = reader.GetTypeReference(handle);
        string name = reader.GetString(type.Name);
        if (type.ResolutionScope.Kind != HandleKind.TypeReference)
        {
            return (reader.GetString(type.Namespace), name);
        }

        (string namespaceName, string parent) = ReferenceName(reader, (TypeReferenceHandle)type.ResolutionScope);
        return (namespaceName, parent + "+" + name);
    }

    private sealed record TypeEntry(LibraryFile File, TypeDefinitionHandle Handle, ClrType Type);

    private sealed class LibraryFile : IDisposable
    {
        private readonly PEReader _pe;

        private LibraryFile(string path, PEReader pe, MetadataReader reader, LibraryIdentity identity)
        {
            Path = path;
            _pe = pe;
            Reader = reader;
            Identity = identity;
        }

        public string Path { get; }

        public MetadataReader Reader { get; }

        public LibraryIdentity Identity { get; }

        public static LibraryFile? TryOpen(string path, byte[] bytes)
        {
            var pe = new PEReader(ImmutableCollectionsMarshal.AsImmutableArray(bytes));
            try
            {
                if (!pe.HasMetadata)
                {
                    pe.Dispose();
                    return null;
                }

                MetadataReader reader = pe.GetMetadataReader();
                if (!reader.IsAssembly)
                {
                    pe.Dispose();
                    return null;
                }

                return new LibraryFile(path, pe, reader, LibraryIdentity.Read(reader));
            }
            catch (BadImageFormatException)
            {
                pe.Dispose();
                return null;
            }
        }

        public void AddPublicTypes(Dictionary<string, TypeEntry> types)
        {
            foreach (TypeDefinitionHandle handle in Reader.TypeDefinitions)
            {
                TypeDefinition type = Reader.GetTypeDefinition(handle);
                if (!IsPublic(Reader, type))
                {
                    continue;
                }

                (string namespaceName, string name) = DefinitionName(Reader, handle);
                string fullName = namespaceName.Length == 0 ? name : namespaceName + "." + name;
                if (types.ContainsKey(fullName))
                {
                    continue;
                }

                ClrType clrType = ClrType.TryGetPrimitive(fullName, out ClrType primitive)
                    ? primitive
                    : ClrType.Named(namespaceName, name, Identity, IsValueType(type, fullName));
                types.Add(fullName, new TypeEntry(this, handle, clrType));
            }
        }

        public void Dispose() => _pe.Dispose();

        private bool IsValueType(TypeDefinition type, string fullName)
        {
            string baseName = type.BaseType.IsNil ? string.Empty : type.BaseType.Kind switch
            {
                HandleKind.TypeReference => FullName(Reader.GetTypeReference((TypeReferenceHandle)type.BaseType)),
                HandleKind.TypeDefinition => FullName(Reader.GetTypeDefinition((TypeDefinitionHandle)type.BaseType)),
                _ => string.Empty,
            };
            return (baseName == "System.ValueType" && fullName != "System.Enum") || baseName == "System.Enum";
        }

        private string FullName(TypeReference reference) => Join(Reader.GetString(reference.Namespace), Reader.GetString(reference.Name));

        private string FullName(TypeDefinition definition) => Join(Reader.GetString(definition.Namespace), Reader.GetString(definition.Name));

        private static string Join(string namespaceName, string name) => namespaceName.Length == 0 ? name : namespaceName + "." + name;
    }

    private sealed class SignatureDecoderProvider(ReferenceCatalog catalog) : ISignatureTypeProvider<ClrType, object?>
    {
        public ClrType GetPrimitiveType(PrimitiveTypeCode typeCode) => ClrType.FromPrimitive(typeCode);

        public ClrType GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
        {
            (string namespaceName, string name) = DefinitionName(reader, handle);
            return catalog.Resolve(namespaceName, name, rawTypeKind);
        }

        public ClrType GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
        {
            (string namespaceName, string name) = ReferenceName(reader, handle);
            return catalog.Resolve(namespaceName, name, rawTypeKind);
        }

        public ClrType GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
            reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);

        public ClrType GetSZArrayType(ClrType elementType) => ClrType.ArrayOf(elementType);

        public ClrType GetArrayType(ClrType elementType, ArrayShape shape) => ClrType.Unsupported("multi-dimensional array");

        public ClrType GetByReferenceType(ClrType elementType) => ClrType.ByReference(elementType);

        public ClrType GetPointerType(ClrType elementType) => ClrType.Unsupported("pointer");

        public ClrType GetPinnedType(ClrType elementType) => ClrType.Unsupported("pinned");

        public ClrType GetFunctionPointerType(MethodSignature<ClrType> signature) => ClrType.Unsupported("function pointer");

        public ClrType GetModifiedType(ClrType modifier, ClrType unmodifiedType, bool isRequired) => ClrType.Unsupported("modified " + unmodifiedType.Key);

        public ClrType GetGenericInstantiation(ClrType genericType, ImmutableArray<ClrType> typeArguments) =>
            genericType.Kind == ClrTypeKind.Named ? ClrType.GenericInstance(genericType, typeArguments) : ClrType.Unsupported("generic " + genericType.Key);

        public ClrType GetGenericMethodParameter(object? genericContext, int index) => ClrType.MethodParameter(index);

        public ClrType GetGenericTypeParameter(object? genericContext, int index) => ClrType.TypeParameter(index);
    }
}
