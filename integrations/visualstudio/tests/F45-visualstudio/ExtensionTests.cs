using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Agni.TestRunner;

namespace Agni.VisualStudio.Tests;

internal static class ExtensionTests
{
    [Test]
    private static async Task Package_holds_everything_and_installs_on_2022_and_2026(CancellationToken cancellationToken)
    {
        await using ZipArchive package = await OpenPackageAsync(cancellationToken).ConfigureAwait(false);
        string[] files = [.. package.Entries.Select(static entry => entry.FullName)];
        foreach (string program in new[] { "agni", "agni-language-server" })
        {
            string settings = await TextAsync(package, "Server/" + program + ".runtimeconfig.json", cancellationToken).ConfigureAwait(false);
            Check.Equal("Major", (string?)JsonNode.Parse(settings)!["runtimeOptions"]!["rollForward"], program + " also starts on a later .NET");
        }

        foreach (string needed in new[]
        {
            "Agni.VisualStudio.dll", "Agni.VisualStudio.pkgdef", "Agni.Language.pkgdef", "LICENSE.txt", "Resources/Agni-icon.png", "UnifiedSettings/registration.json",
            "Grammars/agni.tmLanguage.json", "Grammars/language-configuration.json", "Server/agni-language-server.dll", "Server/agni-language-server.runtimeconfig.json", "Server/agni.dll",
            "Server/libraries/Agni.Sql.Checks.dll", "Server/libraries/Agni.Sql.dll",
            "Server/libraries/Agni.Sqlite.Checks.dll", "Server/libraries/Agni.Sqlite.dll",
            "Server/libraries/Agni.Postgres.Checks.dll", "Server/libraries/Agni.Postgres.dll",
            "Server/libraries/Agni.SqlServer.Checks.dll", "Server/libraries/Agni.SqlServer.dll",
            "Server/libraries/Agni.Redis.Checks.dll", "Server/libraries/Agni.Redis.dll",
        })
        {
            Check.True(files.Contains(needed, StringComparer.Ordinal), "The package has no " + needed + ".");
        }

        Check.SameItems([], files.Where(static file => file.Contains("Agni.Drafts", StringComparison.Ordinal)
            || file.Contains("Agni.Days", StringComparison.Ordinal)), "test libraries");
        Check.SameItems([], files.Where(static file => file.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)), "debug files");
        JsonNode colours = JsonNode.Parse(await TextAsync(package, "Grammars/agni.tmLanguage.json", cancellationToken).ConfigureAwait(false))!;
        Check.Equal("agni", (string?)colours["fileTypes"]?[0], "the file type of the colour rules");
        XElement[] targets = [.. XDocument.Parse(await TextAsync(package, "extension.vsixmanifest", cancellationToken).ConfigureAwait(false))
            .Descendants().Where(static element => element.Name.LocalName == "InstallationTarget")];
        Check.SameItems(
            ["[17.14,) amd64", "[17.14,) arm64"],
            targets.Select(static target => (string)target.Attribute("Version")! + " " + target.Elements().Single().Value),
            "Visual Studio versions");
    }

    [Test]
    private static async Task Run_handles_odd_folder_and_file_names(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new TestSkippedException("The console command is for Windows.");
        }

        string root = Path.Combine(Path.GetTempPath(), "agni-vs-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using (ZipArchive package = await OpenPackageAsync(cancellationToken).ConfigureAwait(false))
            {
                await package.ExtractToDirectoryAsync(Path.Combine(root, "extension & (1)"), cancellationToken).ConfigureAwait(false);
            }

            string agni = Path.Combine(root, "extension & (1)", "Server", "agni.dll");
            foreach (string folder in new[] { "plain", "two words", "a & b", "100% %PATH% (x)", "wow! ^caret", "é 😀" })
            {
                string file = Path.Combine(root, folder, "main.agni");
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                await File.WriteAllTextAsync(file, "fn main() {\n    print(\"it ran\")\n}\n", cancellationToken).ConfigureAwait(false);
                ProcessStartInfo start = ConsoleRun.Start(ProcessRun.DotnetPath(), agni, "run", file, pause: false);
                start.RedirectStandardOutput = true;
                start.RedirectStandardError = true;
                using Process console = Process.Start(start)!;
                Task<string> errors = console.StandardError.ReadToEndAsync(cancellationToken);
                string output = await console.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
                Check.Equal("it ran", output.Trim(), folder + " " + await errors.ConfigureAwait(false));
            }

            ProcessStartInfo shared = ConsoleRun.Start("dotnet", agni, "run", @"\\server\share\main.agni", pause: false);
            Check.Equal(Environment.SystemDirectory, shared.WorkingDirectory, "cmd.exe cannot start in a network folder");
            Check.Contains("pushd \"%AGNI_FOLDER%\" & ", shared.Arguments);
            Check.Contains(" & popd", shared.Arguments);
            Check.Equal(@"\\server\share", shared.Environment["AGNI_FOLDER"], "the network folder");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    private static async Task Dotnet_is_found_in_the_right_order(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
        {
            throw new TestSkippedException("The paths are Windows paths.");
        }

        (string Chosen, string? Search, string Found, string Expected)[] rows =
        [
            (@"D:\my\dotnet.exe", @"C:\a", @"C:\a\dotnet.exe", @"D:\my\dotnet.exe"),
            ("", @"C:\a;C:\b", @"C:\b\dotnet.exe", @"C:\b\dotnet.exe"),
            ("", " \"C:\\with quotes\" ;", @"C:\with quotes\dotnet.exe", @"C:\with quotes\dotnet.exe"),
            ("", @";relative;C:\bad|name;C:\a", @"C:\Program Files\dotnet\dotnet.exe", @"C:\Program Files\dotnet\dotnet.exe"),
            ("", null, "", "dotnet.exe"),
        ];
        foreach ((string chosen, string? search, string found, string expected) in rows)
        {
            Check.Equal(expected, DotnetProgram.Choose(chosen, search, @"C:\Program Files", path => path == found), search ?? "no PATH");
        }
    }

    [Test]
    private static async Task File_addresses_lead_back_to_the_same_file(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
        {
            throw new TestSkippedException("The paths are Windows paths.");
        }

        foreach (string path in new[] { @"C:\work\main.agni", @"C:\two words\é 😀\main.agni", @"C:\100%\a%20b\main.agni", @"C:\c#\main.agni", @"\\server\share\main.agni" })
        {
            Check.Equal(path, new Uri(FileUri.Of(path)).LocalPath, path);
        }
    }

    private static async Task<ZipArchive> OpenPackageAsync(CancellationToken cancellationToken)
    {
        string package = Path.Combine(Here(), "..", "..", "extension", "bin", "Release", "net472", "Agni.VisualStudio.vsix");
        if (!File.Exists(package))
        {
            throw new TestSkippedException("Build the extension first: dotnet build extension -c Release");
        }

        string extension = Path.GetFullPath(Path.Combine(Here(), "..", "..", "extension"));
        DateTime newest = Directory.EnumerateFiles(extension, "*", SearchOption.AllDirectories)
            .Where(file => Path.GetRelativePath(extension, file).Split(Path.DirectorySeparatorChar)[0] is not ("bin" or "obj" or ".vs"))
            .Max(File.GetLastWriteTimeUtc);
        Check.True(File.GetLastWriteTimeUtc(package) >= newest, "The package is older than the extension's files. Build it again.");
        return await ZipFile.OpenReadAsync(package, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string> TextAsync(ZipArchive package, string name, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(await package.GetEntry(name)!.OpenAsync(cancellationToken).ConfigureAwait(false), Encoding.UTF8);
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string Here([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;
}
