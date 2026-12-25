using System.Collections.Immutable;
using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using Agni.Diagnostics;

namespace Agni.SpecQuality;

public static class LibraryAssemblies
{
    public const string ContractResourceName = "Agni.Contract.json";

    public const int LargestContractBytes = 16 * 1024 * 1024;

    public const string OlderAgniMessage =
        "The library was built by an Agni from before 1.0 (a preview): its records or choices use a runtime marker that Agni 1.0 no longer "
        + "lets other libraries use, so a program using it would crash when it loads them. Rebuild the library with Agni 1.0 (agni build --pack), "
        + "then use the new package.";

    public static bool BuiltByOlderAgni(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        try
        {
            using var reader = new PEReader(ImmutableArray.Create(File.ReadAllBytes(path)));
            return reader.HasMetadata && reader.PEHeaders.CorHeader is not null && MarksDataWithoutRuntimeAccess(reader.GetMetadataReader());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
            or BadImageFormatException or InvalidOperationException)
        {
            return false;
        }
    }

    public static LibraryContractRead ReadContract(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Refused(DiagnosticCodes.LibraryContractUnreadable, "The library '" + path + "' could not be read: " + exception.Message);
        }

        return ReadContract(bytes);
    }

    public static LibraryContractRead ReadContract(ReadOnlyMemory<byte> library)
    {
        byte[]? json;
        byte[]? labels;
        bool olderMarker;
        try
        {
            using var reader = new PEReader(ImmutableArray.Create(library.Span));
            if (!reader.HasMetadata || reader.PEHeaders.CorHeader is null)
            {
                return Refused(DiagnosticCodes.LibraryContractUnreadable, "The file is not a .NET library.");
            }

            json = FindResource(reader, ContractResourceName);
            labels = FindResource(reader, LibraryLabels.ResourceName);
            olderMarker = MarksDataWithoutRuntimeAccess(reader.GetMetadataReader());
        }
        catch (Exception exception) when (exception is BadImageFormatException or InvalidOperationException or ArgumentException)
        {
            return Refused(DiagnosticCodes.LibraryContractUnreadable, "The file is not a .NET library that can be read: " + exception.Message);
        }

        if (json is null)
        {
            return Refused(DiagnosticCodes.LibraryContractMissing, "The library holds no " + ContractResourceName + ".");
        }

        if (NewerFormat(json) is { } version)
        {
            return Refused(DiagnosticCodes.LibraryContractNewer, string.Create(CultureInfo.InvariantCulture,
                $"The library contract uses format version {version}, which is newer than this Agni reads (version {LibraryContract.CurrentFormatVersion}). Update Agni to use this library."));
        }

        if (olderMarker)
        {
            return Refused(DiagnosticCodes.LibraryBuiltByOlderAgni, OlderAgniMessage);
        }

        LibraryContractRead read = LibraryContracts.Read(json);
        return read.Contract is not null && read.Problems.Count == 0
            ? read with { Contract = labels is null ? read.Contract : LibraryLabels.Join(read.Contract, labels), StoredContract = json }
            : new LibraryContractRead(null, [.. read.Problems.Select(static p => DiagnosticCodes.LibraryContractUnreadable.Code + ": " + p)]);
    }

    public static byte[]? StoredContract(ReadOnlyMemory<byte> library)
    {
        try
        {
            using var reader = new PEReader(ImmutableArray.Create(library.Span));
            return reader.HasMetadata ? FindResource(reader, ContractResourceName) : null;
        }
        catch (Exception exception) when (exception is BadImageFormatException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private static byte[]? FindResource(PEReader reader, string name)
    {
        MetadataReader metadata = reader.GetMetadataReader();
        foreach (ManifestResourceHandle handle in metadata.ManifestResources)
        {
            ManifestResource resource = metadata.GetManifestResource(handle);
            if (!metadata.StringComparer.Equals(resource.Name, name) || !resource.Implementation.IsNil)
            {
                continue;
            }

            DirectoryEntry directory = reader.PEHeaders.CorHeader!.ResourcesDirectory;
            if (directory.Size <= 0 || resource.Offset > directory.Size - sizeof(int))
            {
                throw new BadImageFormatException("the contract resource lies outside the resource section");
            }

            PEMemoryBlock block = reader.GetSectionData(directory.RelativeVirtualAddress);
            if (block.Length < directory.Size)
            {
                throw new BadImageFormatException("the resource section is cut short");
            }

            BlobReader blob = block.GetReader();
            blob.Offset = (int)resource.Offset;
            int length = blob.ReadInt32();
            if (length > LargestContractBytes)
            {
                throw new BadImageFormatException("the contract resource exceeds the 16 MiB limit");
            }

            if (length < 0 || length > directory.Size - (int)resource.Offset - sizeof(int))
            {
                throw new BadImageFormatException("the contract resource has an impossible length");
            }

            return blob.ReadBytes(length);
        }

        return null;
    }

    private static bool MarksDataWithoutRuntimeAccess(MetadataReader metadata)
    {
        bool marks = metadata.TypeReferences.Any(handle =>
        {
            TypeReference reference = metadata.GetTypeReference(handle);
            return metadata.StringComparer.Equals(reference.Namespace, RuntimeName) && metadata.StringComparer.Equals(reference.Name, "IAgniData");
        });
        if (!marks)
        {
            return false;
        }

        foreach (CustomAttributeHandle handle in metadata.GetAssemblyDefinition().GetCustomAttributes())
        {
            CustomAttribute attribute = metadata.GetCustomAttribute(handle);
            if (attribute.Constructor.Kind != HandleKind.MemberReference)
            {
                continue;
            }

            EntityHandle parent = metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent;
            if (parent.Kind != HandleKind.TypeReference
                || !metadata.StringComparer.Equals(metadata.GetTypeReference((TypeReferenceHandle)parent).Name, "IgnoresAccessChecksToAttribute"))
            {
                continue;
            }

            BlobReader value = metadata.GetBlobReader(attribute.Value);
            if (value.Length > 2 && value.ReadUInt16() == 1 && string.Equals(value.ReadSerializedString(), RuntimeName, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private const string RuntimeName = "Agni.Runtime";

    private static int? NewerFormat(byte[] json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("formatVersion", out JsonElement version)
                && version.ValueKind == JsonValueKind.Number
                && version.TryGetInt32(out int number)
                && number > LibraryContract.CurrentFormatVersion
                ? number
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static LibraryContractRead Refused(DiagnosticCodeInfo code, string message) =>
        new(null, [code.Code + ": " + message]);
}
