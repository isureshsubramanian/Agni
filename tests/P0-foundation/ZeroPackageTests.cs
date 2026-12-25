using Agni.TestRunner;

namespace Agni.Tests.Foundation;

internal static class ZeroPackageTests
{
    [Test]
    private static async Task Project_with_a_package_reference_fails_the_build(CancellationToken cancellationToken)
    {
        string project = Path.Combine(Repo.Root, "tests", "_fixtures", "PlantedPackage", "PlantedPackage.csproj");
        ProcessResult build = await ProcessRun.RunAsync(
            ProcessRun.DotnetPath(),
            ["build", project, "-nologo", "--disable-build-servers"],
            Repo.Root,
            environment: null,
            cancellationToken).ConfigureAwait(false);
        Check.True(build.ExitCode != 0, "the build should have failed");
        Check.Contains("AGNI0001", build.Output);
        Check.Contains("Agni.Planted.Package.That.Does.Not.Exist", build.Output);
    }

    [Test(Smoke = true)]
    private static async Task No_project_file_names_a_package(CancellationToken cancellationToken)
    {
        var projects = new List<string>();
        foreach (string folder in (string[])["src", "tests", "web-tests"])
        {
            projects.AddRange(Directory.EnumerateFiles(Path.Combine(Repo.Root, folder), "*.csproj", SearchOption.AllDirectories));
        }

        Check.True(projects.Count >= 2, "the project files were found");
        foreach (string project in projects)
        {
            if (project.Contains("PlantedPackage", StringComparison.Ordinal))
            {
                continue;
            }

            string text = await File.ReadAllTextAsync(project, cancellationToken).ConfigureAwait(false);
            Check.DoesNotContain("PackageReference", text);
            Check.DoesNotContain("PackageDownload", text);
        }
    }
}
