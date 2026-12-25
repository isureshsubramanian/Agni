using System.IO.Compression;
using Agni.Cli;

namespace Agni.Web.Tests.PackageTrust;

internal sealed class PackageSafetyFixture : IDisposable
{
    private readonly HttpClient _client;

    public PackageSafetyFixture()
    {
        Folder = Directory.CreateTempSubdirectory("agni-f56-").FullName;
        _client = new HttpClient(Feed);
        Safety = SafetyWith();
    }

    public string Folder { get; }

    public PretendNuGet Feed { get; } = new();

    public SafetyClock Clock { get; } = new();

    public PackageSafety Safety { get; }

    public Func<string, byte[]> Content { get; set; } = static _ => [4, 2];

    public PackageSafety SafetyWith(params StartingPackage[] packages) =>
        new(new NuGetSafetyFeed(_client), Clock, new StartingPackages(new StartingPackageFile([], packages)));

    public async Task<RestoredPackage> MakeAsync(string name, string[] dependencies, string[] files, CancellationToken cancellationToken,
        string license = """<license type="expression">MIT</license>""")
    {
        string directory = Directory.CreateDirectory(Path.Combine(Folder, name)).FullName;
        string archive = Path.Combine(directory, name.ToLowerInvariant() + ".1.0.0.nupkg");
        await using (ZipArchive zip = await ZipFile.OpenAsync(archive, ZipArchiveMode.Create, cancellationToken).ConfigureAwait(false))
        {
            await using (Stream stream = await zip.CreateEntry(name + ".nuspec").OpenAsync(cancellationToken).ConfigureAwait(false))
            await using (var writer = new StreamWriter(stream))
            {
                string dependencyXml = string.Concat(dependencies.Select(static dependency => $"<dependency id=\"{dependency}\" version=\"[1.0.0]\" />"));
                await writer.WriteAsync($"""
                    <package><metadata><id>{name}</id><version>1.0.0</version><authors>Agni</authors>
                    <description>Local package</description>{license}
                    <dependencies>{dependencyXml}</dependencies></metadata></package>
                    """.AsMemory(), cancellationToken).ConfigureAwait(false);
            }

            foreach (string file in files)
            {
                await using Stream stream = await zip.CreateEntry(file).OpenAsync(cancellationToken).ConfigureAwait(false);
                await stream.WriteAsync(Content(file), cancellationToken).ConfigureAwait(false);
            }
        }

        await File.WriteAllTextAsync(Path.Combine(directory, ".nupkg.metadata"),
            """{"source":"https://api.nuget.org/v3/index.json"}""", cancellationToken).ConfigureAwait(false);
        string hash = await PackageContentHash.ComputeAsync(archive, cancellationToken).ConfigureAwait(false);
        return new RestoredPackage(name, "1.0.0", hash, archive, dependencies, [], [], []);
    }

    public PackageApproval Approval(RestoredPackage package) =>
        new(package.Name, package.Version, "sha512-" + package.Hash, "A Reviewer", Clock.Now, Clock.Now.AddDays(-7), null);

    public void Dispose()
    {
        _client.Dispose();
        Directory.Delete(Folder, recursive: true);
    }
}
