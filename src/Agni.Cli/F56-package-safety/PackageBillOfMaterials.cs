namespace Agni.Cli;

internal static class PackageBillOfMaterials
{
    public static Task WriteForBuildAsync(Agni.Emit.ProgramFiles files, CancellationToken cancellationToken) =>
        WriteAsync(files.ProgramPath, ProjectTarget.Current.Moniker, ProjectTarget.Project?.Parts ?? [], cancellationToken);

    public static string PathFor(string programPath) => Path.ChangeExtension(programPath, ".bom.json");

    public static async Task WriteAsync(string programPath, string target, IReadOnlyList<PackagePart> parts, CancellationToken cancellationToken)
    {
        var document = new
        {
            bomFormat = "CycloneDX",
            specVersion = "1.6",
            version = 1,
            metadata = new
            {
                tools = new { components = new[] { new { type = "application", name = "Agni", version = AgniCommandLine.Version } } },
                properties = new[]
                {
                    new { name = "agni:dotnet:target", value = target },
                    new { name = "agni:dotnet:runtimeVersion", value = Environment.Version.ToString() },
                },
            },
            components = parts.OrderBy(static part => part.Package.Name, StringComparer.OrdinalIgnoreCase)
                .Select(static part => new
                {
                    type = "library",
                    name = part.Package.Name,
                    version = part.Package.Version,
                    purl = "pkg:nuget/" + Uri.EscapeDataString(part.Package.Name) + "@" + Uri.EscapeDataString(part.Package.Version),
                    hashes = new[] { new { alg = "SHA-512", content = Convert.ToHexStringLower(Convert.FromBase64String(part.Package.Hash)) } },
                    licenses = new[] { LicenseChoice(part.License) },
                }),
        };

        try
        {
            await PackageJson.WriteAsync(PathFor(programPath), document, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new PackageProblemsException([$"The CycloneDX parts list could not be written. {exception.Message}"]);
        }
    }

    private static object LicenseChoice(PackageLicense license)
    {
        if (license.Expression)
        {
            return new { expression = license.Name };
        }

        if (license.Text is { } text)
        {
            return new { license = new { name = license.Name, text = new { encoding = "base64", content = text } } };
        }

        if (license.Url is { } url)
        {
            return new { license = new { name = license.Name, url } };
        }

        return new { license = new { name = license.Name } };
    }
}
