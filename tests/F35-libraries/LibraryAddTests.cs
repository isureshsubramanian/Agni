using System.IO.Compression;
using System.Text;
using Agni.TestRunner;
using Agni.Tests.NugetBuild;
using Agni.Tests.Tooling;

namespace Agni.Tests.Libraries;

internal static class LibraryAddTests
{
    private const string Package = "Agni.AddFixture";

    [Test]
    private static async Task Add_installs_a_package(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("adds and updates a package", AddsAsync),
            ("already there", AlreadyThereAsync),
            ("package not found", NotFoundAsync),
        ];
        foreach ((string label, Func<CancellationToken, Task> checkCase) in rows)
        {
            await TestRows.RunAsync(label, checkCase, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task AddsAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("l4-add");
        await ConfigureSourceAsync(kit, cancellationToken).ConfigureAwait(false);
        string child = Path.Combine(kit.Folder, "child");
        Directory.CreateDirectory(child);
        ProcessResult noProject = await kit.AgniAsync(cancellationToken, "add", Package).ConfigureAwait(false);
        Check.Equal(2, noProject.ExitCode, "no project");
        Check.Contains("No agni.toml was found", noProject.Error);

        const string original = "\uFEFF# café\r\nname = \"shop\"\r\n";
        string project = await kit.WriteAsync("agni.toml", original, cancellationToken).ConfigureAwait(false);
        string lockPath = Path.Combine(kit.Folder, "agni.lock");
        ProcessResult redirected = await kit.AgniAsync(cancellationToken, "add", Package, "--version", "1.0.0").ConfigureAwait(false);
        Check.Equal(2, redirected.ExitCode, "without a terminal nothing is approved");
        Check.Contains("requires a terminal", redirected.Error);
        Check.True(!File.Exists(lockPath), "a refused add writes nothing");
        if (!TerminalRun.Available)
        {
            return;
        }

        ProcessResult added = await TerminalRun.AgniAsync(child, ["add", Package, "--version", "1.0.0"], cancellationToken).ConfigureAwait(false);
        Check.Contains("\"urgent\": {", await File.ReadAllTextAsync(Path.Combine(kit.Folder, "agni.packages.json"), cancellationToken).ConfigureAwait(false));
        Check.Equal(0, added.ExitCode, added.Error);
        string wanted = original + "[packages]\r\n" + Package + " = \"1.0.0\"\r\n";
        Check.True((await File.ReadAllBytesAsync(project, cancellationToken).ConfigureAwait(false)).AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(wanted)),
            "BOM, comments and CRLF are preserved");
        Check.Contains(Package + " 1.0.0 sha512-", await File.ReadAllTextAsync(lockPath, cancellationToken).ConfigureAwait(false));

        string formatted = original + "  [ packages ] \r\n# local dependencies\r\n  " + Package + "\t=  \"1.0.0\" \r\n# end";
        await kit.WriteAsync("agni.toml", formatted, cancellationToken).ConfigureAwait(false);
        ProcessResult updated = await TerminalRun.AgniAsync(kit.Folder, ["add", Package.ToLowerInvariant()], cancellationToken).ConfigureAwait(false);
        Check.Equal(0, updated.ExitCode, updated.Error);
        Check.True((await File.ReadAllBytesAsync(project, cancellationToken).ConfigureAwait(false)).AsSpan().SequenceEqual(
            Encoding.UTF8.GetBytes(formatted.Replace("1.0.0", "2.0.0", StringComparison.Ordinal))),
            "latest stable replaces only the version");
        string updatedLock = await File.ReadAllTextAsync(lockPath, cancellationToken).ConfigureAwait(false);
        Check.Contains(Package + " 2.0.0 sha512-", updatedLock);
        Check.DoesNotContain(Package + " 1.0.0", updatedLock);
    }

    private static async Task AlreadyThereAsync(CancellationToken cancellationToken)
    {
        if (!TerminalRun.Available)
        {
            return;
        }

        using CliKit kit = CliKit.Open("l4-present");
        await ConfigureSourceAsync(kit, cancellationToken).ConfigureAwait(false);
        string project = await kit.WriteAsync("agni.toml", "name = \"shop\"\n", cancellationToken).ConfigureAwait(false);
        string lockPath = Path.Combine(kit.Folder, "agni.lock");
        ProcessResult first = await TerminalRun.AgniAsync(kit.Folder, ["add", Package], cancellationToken).ConfigureAwait(false);
        Check.Equal(0, first.ExitCode, first.Error);
        string before = await File.ReadAllTextAsync(project, cancellationToken).ConfigureAwait(false);
        string locked = await File.ReadAllTextAsync(lockPath, cancellationToken).ConfigureAwait(false);

        ProcessResult repeated = await TerminalRun.AgniAsync(kit.Folder, ["add", Package.ToLowerInvariant(), "--version", "2.0.0"], cancellationToken).ConfigureAwait(false);
        Check.Equal(0, repeated.ExitCode, repeated.Error);
        Check.Contains("already listed", repeated.Output);
        Check.Equal(before, await File.ReadAllTextAsync(project, cancellationToken).ConfigureAwait(false), "project is unchanged");
        Check.Equal(locked, await File.ReadAllTextAsync(lockPath, cancellationToken).ConfigureAwait(false), "lock is unchanged");
    }

    private static async Task NotFoundAsync(CancellationToken cancellationToken)
    {
        if (!TerminalRun.Available)
        {
            return;
        }

        using CliKit kit = CliKit.Open("l4-missing");
        await ConfigureSourceAsync(kit, cancellationToken).ConfigureAwait(false);
        string project = await kit.WriteAsync("agni.toml", "name = \"shop\"\n", cancellationToken).ConfigureAwait(false);
        string lockPath = Path.Combine(kit.Folder, "agni.lock");
        ProcessResult first = await TerminalRun.AgniAsync(kit.Folder, ["add", Package, "--version", "1.0.0"], cancellationToken).ConfigureAwait(false);
        Check.Equal(0, first.ExitCode, first.Error);
        string before = await File.ReadAllTextAsync(project, cancellationToken).ConfigureAwait(false);
        string locked = await File.ReadAllTextAsync(lockPath, cancellationToken).ConfigureAwait(false);

        foreach (string[] args in new[] { new[] { Package, "--version", "9.0.0" }, ["Agni.AddFixture.Missing"] })
        {
            ProcessResult refused = await TerminalRun.AgniAsync(kit.Folder, ["add", .. args], cancellationToken).ConfigureAwait(false);
            Check.Equal(2, refused.ExitCode, refused.Error);
            Check.Contains("AGNI3672", refused.Error);
            Check.Equal(before, await File.ReadAllTextAsync(project, cancellationToken).ConfigureAwait(false), "project is unchanged");
            Check.Equal(locked, await File.ReadAllTextAsync(lockPath, cancellationToken).ConfigureAwait(false), "lock is unchanged");
        }
    }

    private static async Task ConfigureSourceAsync(CliKit kit, CancellationToken cancellationToken)
    {
        string source = Directory.CreateDirectory(Path.Combine(kit.Folder, "source")).FullName;
        foreach (string version in new[] { "1.0.0", "2.0.0", "3.0.0-preview.1" })
        {
            using ZipArchive zip = ZipFile.Open(Path.Combine(source, Package + "." + version + ".nupkg"), ZipArchiveMode.Create);
            using var writer = new StreamWriter(zip.CreateEntry(Package + ".nuspec").Open());
            writer.Write($"<package><metadata><id>{Package}</id><version>{version}</version><authors>Agni</authors><description>Local test package</description></metadata></package>");
        }

        await kit.WriteAsync("nuget.config", """
            <configuration>
              <config><add key="globalPackagesFolder" value="cache" /></config>
              <packageSources><clear /><add key="local" value="source" /></packageSources>
              <auditSources><clear /><add key="local" value="source" /></auditSources>
            </configuration>
            """, cancellationToken).ConfigureAwait(false);
        await PackageApprovals.SaveVulnerabilityAnswerAsync(kit.Folder, cancellationToken).ConfigureAwait(false);
    }
}
