using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Agni.TestRunner;

namespace Agni.Tests.Foundation.Probes;

internal static class V04LibraryReaderTests
{
    [Test]
    private static async Task V04_base_library_method_is_read_from_the_library_file(CancellationToken cancellationToken)
    {
        string folder = ReferenceFolder();
        var found = new List<string>();
        foreach (string file in Directory.EnumerateFiles(folder, "*.dll"))
        {
            byte[] bytes = await File.ReadAllBytesAsync(file, cancellationToken).ConfigureAwait(false);
            using var library = new PEReader(new MemoryStream(bytes));
            if (!library.HasMetadata)
            {
                continue;
            }

            MetadataReader reader = library.GetMetadataReader();
            foreach (TypeDefinitionHandle typeHandle in reader.TypeDefinitions)
            {
                TypeDefinition type = reader.GetTypeDefinition(typeHandle);
                if (reader.GetString(type.Namespace) != "System.IO" || reader.GetString(type.Name) != "File")
                {
                    continue;
                }

                foreach (MethodDefinitionHandle methodHandle in type.GetMethods())
                {
                    MethodDefinition method = reader.GetMethodDefinition(methodHandle);
                    if (reader.GetString(method.Name) == "ReadAllText")
                    {
                        MethodSignature<string> signature = method.DecodeSignature(new TypeNames(), genericContext: null);
                        found.Add($"{signature.ReturnType} ReadAllText({string.Join(", ", signature.ParameterTypes)})");
                    }
                }
            }
        }

        found.Sort(StringComparer.Ordinal);
        Check.SameItems(
            ["System.String ReadAllText(System.String)", "System.String ReadAllText(System.String, System.Text.Encoding)"],
            found,
            "the ReadAllText methods of System.IO.File");
    }

    private static string ReferenceFolder()
    {
        string root = ProcessRun.DotnetRoot() ?? throw new CheckFailedException("The .NET folder was not found.");
        string packs = Path.Combine(root, "packs", "Microsoft.NETCore.App.Ref");
        Check.True(Directory.Exists(packs), $"The reference libraries were expected in {packs}.");
        string? newest = Directory.EnumerateDirectories(packs, "11.*")
            .Where(static d => Directory.Exists(Path.Combine(d, "ref", "net11.0")))
            .OrderByDescending(static d => Path.GetFileName(d), StringComparer.Ordinal)
            .FirstOrDefault();
        Check.True(newest is not null, $"No .NET 11 reference libraries were found in {packs}.");
        return Path.Combine(newest!, "ref", "net11.0");
    }

    private sealed class TypeNames : ISignatureTypeProvider<string, object?>
    {
        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => "System." + typeCode;

        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
        {
            TypeDefinition type = reader.GetTypeDefinition(handle);
            return reader.GetString(type.Namespace) + "." + reader.GetString(type.Name);
        }

        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
        {
            TypeReference type = reader.GetTypeReference(handle);
            return reader.GetString(type.Namespace) + "." + reader.GetString(type.Name);
        }

        public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
            reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);

        public string GetSZArrayType(string elementType) => elementType + "[]";

        public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[" + new string(',', shape.Rank - 1) + "]";

        public string GetByReferenceType(string elementType) => "ref " + elementType;

        public string GetPointerType(string elementType) => elementType + "*";

        public string GetPinnedType(string elementType) => elementType;

        public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) =>
            genericType + "<" + string.Join(", ", typeArguments) + ">";

        public string GetGenericMethodParameter(object? genericContext, int index) => "!!" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);

        public string GetGenericTypeParameter(object? genericContext, int index) => "!" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);

        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;

        public string GetFunctionPointerType(MethodSignature<string> signature) => "function pointer";
    }
}
