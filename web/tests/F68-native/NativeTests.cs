using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Agni.TestRunner;
using AgniWeb.Tool;

namespace AgniWeb.Tests.Native;

internal static partial class NativeTests
{
    private const UnixFileMode Runnable = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const string Before = "agniweb-front=old main=old";
    private const string Nothing = "no folder";

    [Test]
    private static Task The_front_file_is_taken_only_beside_the_program(CancellationToken cancellationToken)
    {
        string folder = Directory.CreateTempSubdirectory("agniweb-test-").FullName;
        string other = Path.Combine(folder, "other");
        string place = Path.Combine(folder, FrontFile.Name);
        try
        {
            Check.Contains("is missing", Refusal<IOException>(() => FrontFile.Find(folder)));
            Directory.CreateDirectory(place);
            Check.Contains("is missing", Refusal<IOException>(() => FrontFile.Find(folder)));
            Directory.Delete(place);
            WriteProgram(other, "#!/bin/sh\n");
            if (!OperatingSystem.IsWindows())
            {
                File.CreateSymbolicLink(place, other);
                Check.Contains("only a link", Refusal<IOException>(() => FrontFile.Find(folder)));
                File.Delete(place);
                File.WriteAllText(place, "");
                File.SetUnixFileMode(place, UnixFileMode.UserRead);
                Check.Contains("may not be run", Refusal<IOException>(() => FrontFile.Find(folder)));
                File.Delete(place);
            }

            WriteProgram(place, "not a program");
            Check.Equal(place, FrontFile.Find(folder));
            Check.Contains("cannot be started", Refusal<IOException>(() => FrontFile.Start(new ProcessStartInfo(Path.Combine(folder, "nothing")))));
            Check.Contains("was not found", Refusal<IOException>(() => FrontFile.Dotnet(Path.Combine(folder, "shared", "Microsoft.NETCore.App", "11.0.1"))));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        return Task.CompletedTask;
    }

    [Test]
    private static async Task A_front_program_of_another_version_refuses(CancellationToken cancellationToken)
    {
        string right = $"\"library\":\"{LibraryVersion.Text}\"";
        string folder = Directory.CreateTempSubdirectory("agniweb-test-").FullName;
        string order = JsonSerializer.Serialize(new StartOrder(WebSite.Usual, "", folder, "nothing", []), WireJson.Default.StartOrder);
        Check.Contains(right, order);
        (string Order, string Said)[] rows =
        [
            (order.Replace(right, "\"library\":\"0.0.9\"", StringComparison.Ordinal), "the program needs 0.0.9"),
            (order.Replace(right, "\"library\":\"\\u001b[2J\"", StringComparison.Ordinal), "the program needs another version"),
            (order.Replace(right, "\"library\":null", StringComparison.Ordinal), "the program needs another version"),
            (order.Replace(right, "\"new\":1", StringComparison.Ordinal), "the program needs another version"),
            ("[]", "the program needs another version"),
            ("{", "The start order is not clear"),
            ($"{{{right}}}", "The start order is not clear"),
        ];
        try
        {
            foreach ((string text, string said) in rows)
            {
                (int exitCode, string screen) = await StartFrontAsync(text, cancellationToken);
                Check.Equal(1, exitCode, text);
                Check.Contains(said, screen);
                Check.DoesNotContain("website is running", screen);
            }

            Check.True(!Directory.EnumerateFileSystemEntries(folder).Any(), "a refused order must not make files");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    private static async Task What_is_missing_or_too_old_is_named(CancellationToken cancellationToken)
    {
        string root = Directory.CreateTempSubdirectory("agniweb-test-").FullName;
        try
        {
            string packageFolder = Directory.CreateDirectory(Path.Combine(root, "inventory")).FullName;
            string nested = Directory.CreateDirectory(Path.Combine(packageFolder, "nested")).FullName;
            await File.WriteAllTextAsync(Path.Combine(packageFolder, "agni.toml"), "", cancellationToken);
            string lockPath = Path.Combine(packageFolder, "agni.lock");
            string content = "sha512-" + Convert.ToBase64String(new byte[64]);
            string wire = $"Agni.Web.Wire {LibraryVersion.Text} {content}";
            foreach ((string line, string problem) in new[]
            {
                ($"Other 1.2.3 {content}", ""),
                ($"  Other   1.2.3.4-alpha.2 {content}  ", ""),
                ($"Other 1.* {content}", "invalid"),
                ($"Other 1.2 {content}", "invalid"),
                ($"Other [1.2.3,2.0.0) {content}", "invalid"),
                ($"Other 01.2.3 {content}", "invalid"),
                ($"Other 1.2.3-a..b {content}", "invalid"),
                ($"Other 1.2.3 {content} more", "invalid"),
                ($"Other/part 1.2.3 {content}", "invalid"),
                ("Other 1.2.3 sha512-x", "invalid"),
                ($"agni.web.wire 1.0.0 {content}", "one exact version"),
                (wire, "one exact version"),
                ($"Other 1.2.3 {content}\nOTHER 2.0.0 {content}", "one exact version"),
            })
            {
                await File.WriteAllTextAsync(lockPath, $"# packages\r\n{line}\r\n{wire}\r\n", cancellationToken);
                if (problem.Length != 0)
                {
                    Check.Contains(problem, await RefusalAsync(() => PackageInventory.ReadAsync(nested, cancellationToken)));
                    continue;
                }

                var inventory = await PackageInventory.ReadAsync(nested, cancellationToken);
                Check.Equal(2, inventory.Count);
                Check.Equal("Agni.Web.Wire", inventory[0].Name);
                Check.Equal("Other", inventory[1].Name);
                Check.Equal(content, inventory[1].Content);
                Check.Contains(inventory[1].Version, line);
                await File.WriteAllTextAsync(lockPath, $"{wire}\n{line}\n", cancellationToken);
                Check.True(inventory.SequenceEqual(await PackageInventory.ReadAsync(nested, cancellationToken)), "order independent");
            }

            PackagePart[] locked = [new("Agni.Web.Wire", LibraryVersion.Text, content), new("Other", "1.2.3", content)];
            await PackageAssetRowsAsync(root, locked, cancellationToken);
            await ReleaseFileRowsAsync(root, cancellationToken);

            const string more = ". If a repaired version exists, 'agni add Other' brings it.";
            foreach ((string level, string link, string expected) in new[]
            {
                ("low", "", "low severity"),
                ("moderate", ": https://example.invalid/read", "https://example.invalid/read"),
                ("high", ": https://example.invalid/info?private=1#hidden", "https://example.invalid/info"),
                ("critical", ": https://private@example.invalid/info", "critical severity"),
                ("high", ": http://example.invalid/hide", "high severity"),
                ("unrecognized", "", "could not be read"),
            })
            {
                string advisory = $"the package Other {locked[1].Version} has a known security problem ({level}){link}{more}";
                var result = JsonSerializer.SerializeToElement(new { securityWarnings = new[] { advisory, advisory } });
                var messages = PackageWarnings.Read(result, locked, cancellationToken);
                using StringWriter report = new(System.Globalization.CultureInfo.InvariantCulture);
                await PackageWarnings.WriteAsync(messages, report, cancellationToken);
                string line = messages.Single();
                Check.Equal(line + report.NewLine, report.ToString());
                Check.Contains(expected, line);
                Check.DoesNotContain("private", line);
                Check.DoesNotContain("hidden", line);
                Check.DoesNotContain("http://", line);
                Check.DoesNotContain("agni add", line);
                if (level != "unrecognized")
                {
                    Check.Contains("Other " + locked[1].Version, line);
                    Check.Contains(level, line);
                }
            }

            foreach (string value in new[] { "null", "true", "[null]", "[1]", "[\"the package Other 9.0.0 has a known security problem (high)\"]" })
            {
                using var malformed = JsonDocument.Parse("{\"securityWarnings\":" + value + "}");
                Check.Contains("could not be read", PackageWarnings.Read(malformed.RootElement, locked, cancellationToken).Single());
            }

            using var clear = JsonDocument.Parse("{}");
            Check.Equal(0, PackageWarnings.Read(clear.RootElement, locked, cancellationToken).Count);
            Check.Contains("No .NET 11 SDK", Refusal<NotBuiltException>(() => DotnetSdk.Find(root)));
            (string Sdk, string Compiler, string Web, string Said)[] rows =
            [
                ("10.0.400", "11.0.1", "11.0.1", "No .NET 11 SDK"),
                ("11.0.100-rc.2", "11.0.1", "11.0.1", "No .NET 11 SDK"),
                ("11.0.100", "11.0.0", "11.0.0", "would put .NET 11.0.0"),
                ("11.0.101", "11.0.1", "11.0.0", "would put .NET 11.0.0"),
                ("11.0.102", "11.0.0", "11.0.1", "would put .NET 11.0.0"),
                ("11.0.103", "11.0.2", "11.0.1", "two different"),
                ("11.0.104", "", "11.0.1", "cannot make native programs"),
                ("11.0.105", "11.0.2", "11.0.2", ""),
            ];
            foreach ((string sdk, string compiler, string web, string said) in rows)
            {
                WriteSdk(root, sdk, compiler, web);
                Check.Contains(said, said.Length == 0 ? DotnetSdk.Find(root).Runtime : Refusal<NotBuiltException>(() => DotnetSdk.Find(root)));
            }

            using (BinFolder first = new(root, "main"))
            {
                Check.Contains("Another agniweb build", Refusal<NotBuiltException>(() => new BinFolder(root, "main").Dispose()));
            }

            DotnetSdk found = DotnetSdk.Find(root);
            string right = "-r:/p/microsoft.netcore.app.runtime.nativeaot.x/11.0.2/a.dll";
            Check.Equal(null, found.UsedProblem([right, "-r:/p/microsoft.aspnetcore.app.runtime.x/11.0.2/b.dll"]));
            Check.True(found.UsedProblem([right, "-r:/p/microsoft.aspnetcore.app.runtime.x/11.0.0/b.dll"]) is not null, "an old web server must be seen");
            Check.True(found.UsedProblem([right]) is not null, "an unknown web server must be seen");

            Check.Contains("agni was not found", Refusal<NotBuiltException>(() => AgniCommand.Find(string.Join(Path.PathSeparator, root, ".", "bin"))));
            if (!OperatingSystem.IsWindows())
            {
                WriteProgram(Path.Combine(root, "agni"), "#!/bin/sh\necho 2.0.0\n");
                Check.Contains("agni was not found", Refusal<NotBuiltException>(() => AgniCommand.Find(Path.GetRelativePath(Environment.CurrentDirectory, root))));
                foreach ((string answer, string said) in new[] { ("echo 1.9.0", "has 1.9.0"), ("echo 2.0.1", "has 2.0.1"), ("echo 2.0.0; exit 1", "does not tell"), ("echo hello", "does not tell") })
                {
                    WriteProgram(Path.Combine(root, "agni"), "#!/bin/sh\n" + answer + "\n");
                    AgniCommand agni = new(AgniCommand.Find(root), root);
                    Check.Contains(said, await RefusalAsync(() => agni.CheckVersionAsync(cancellationToken)));
                }
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    private static Task A_warning_stops_the_build(CancellationToken cancellationToken)
    {
        const string made = "Generating native code\nnative -> /x/out/";
        (int ExitCode, string Output, string Said)[] rows =
        [
            (0, made, ""),
            (0, made + "\nxcode-select: error: tool 'xcodebuild' requires Xcode, but active developer directory '/x' is a command line tools instance", ""),
            (0, made + "\nILC : Trim analysis warning IL2026: A.B(): text", "not safe in a native program"),
            (0, made + "\nILC : AOT analysis warning IL3050: A.B(): text", "not safe in a native program"),
            (1, "ILC : error IL2104: Assembly 'A' produced trim warnings", "not safe in a native program"),
            (0, made + "\nld: warning: something", "ld: warning: something"),
            (1, "error NU1301: Unable to load the service index", "could not be downloaded"),
            (1, "it broke", "it broke"),
        ];
        foreach ((int exitCode, string output, string said) in rows)
        {
            string? problem = BuildOutput.Problem(exitCode, output);
            Check.Equal(said.Length == 0, problem is null, output);
            Check.Contains(said, problem ?? "");
        }

        return Task.CompletedTask;
    }

    [Test]
    private static async Task A_build_that_ends_early_leaves_bin_whole(CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows())
        {
            Check.Skip("the false agni of this test is a shell script");
        }

        const string make = "mkdir -p bin; echo new > bin/main; ";
        const string tell = """echo '{"files":{"program":"bin/main","beside":[]}}'""";
        (string Name, string Agni, bool Old, bool FrontFails, string Library, string Said, string Bin)[] rows =
        [
            ("all good", make + tell, true, false, LibraryVersion.Text, "", "agniweb-front=new main=new"),
            ("all good, first time", make + tell, false, false, LibraryVersion.Text, "", "agniweb-front=new main=new"),
            ("version changes", "sed 's/Agni.Web 1.0.0 /Agni.Web 1.0.1 /' agni.lock > updated && mv updated agni.lock; " + tell,
                true, false, LibraryVersion.Text, "package list changed", Before),
            ("content changes", "sed 's/sha512-A/sha512-B/' agni.lock > updated && mv updated agni.lock; " + tell,
                true, false, LibraryVersion.Text, "package list changed", Before),
            ("agni fails", "echo '{\"problems\":[\"it broke\"]}'; exit 1", true, false, LibraryVersion.Text, "it broke", Before),
            ("agni fails, first time", "exit 1", false, false, LibraryVersion.Text, "did not make", Nothing),
            ("agni says nothing clear", "echo '{'", false, false, LibraryVersion.Text, "not clear", Nothing),
            ("agni fails after its work", make + "exit 1", false, false, LibraryVersion.Text, "did not make", "agniweb-front=new main=new"),
            ("agni is stopped", "sleep 30", true, false, LibraryVersion.Text, "stopped", Before),
            ("agni is stopped, first time", "sleep 30", false, false, LibraryVersion.Text, "stopped", Nothing),
            ("the front program fails", make + tell, true, true, LibraryVersion.Text, "no front", Before),
            ("the front program fails, first time", make + tell, false, true, LibraryVersion.Text, "no front", Nothing),
            ("another library version", make + tell, true, false, "0.0.9", "uses Agni.Web 0.0.9", Before),
            ("no web library", make + tell, true, false, "", "does not use", Before),
        ];
        foreach ((string name, string script, bool old, bool frontFails, string library, string said, string bin) in rows)
        {
            string folder = Directory.CreateTempSubdirectory("agniweb-test-").FullName;
            try
            {
                string project = Directory.CreateDirectory(Path.Combine(folder, "project")).FullName;
                WriteProject(project, library, old);
                WriteProgram(Path.Combine(folder, "agni"), "#!/bin/sh\n[ \"$1\" = check ] && exit 0\n" + script + "\n");
                string front = Path.Combine(folder, "front");
                await File.WriteAllTextAsync(front, "new", cancellationToken);
                using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                Task<string> MakeFront(CancellationToken token)
                {
                    stop.CancelAfter(script.StartsWith("sleep", StringComparison.Ordinal) ? TimeSpan.FromMilliseconds(300) : TimeSpan.FromSeconds(30));
                    return frontFails ? throw new NotBuiltException("no front") : Task.FromResult(front);
                }

                AgniCommand agni = new(Path.Combine(folder, "agni"), folder);
                string result = await RefusalAsync(() => Website.BuildAsync(Path.Combine(project, "main.agni"), agni, MakeFront, stop.Token));
                Check.Contains(said, result);
                Check.Equal(said.Length == 0, result.Length == 0, name);
                Check.Equal(bin, Shown(Path.Combine(project, "bin")), name);
                Check.True(!Directory.Exists(Path.Combine(project, ".agniweb-stage")), name + ": the stage must be gone");
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    private static void WriteProject(string folder, string library, bool old)
    {
        File.WriteAllText(Path.Combine(folder, "main.agni"), "");
        File.WriteAllText(Path.Combine(folder, "agni.toml"), "");
        string hash = Convert.ToBase64String(new byte[64]);
        File.WriteAllText(Path.Combine(folder, "agni.lock"), library.Length > 0 ? $"# text\nAgni.Web 1.0.0 sha512-{hash}\nAgni.Web.Wire {library} sha512-{hash}\n" : "# text\n");
        if (old)
        {
            string bin = Directory.CreateDirectory(Path.Combine(folder, "bin")).FullName;
            File.WriteAllText(Path.Combine(bin, "main"), "old");
            File.WriteAllText(Path.Combine(bin, FrontProgram.FileName), "old");
        }
    }

    private static void WriteProgram(string path, string text)
    {
        File.WriteAllText(path, text);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, Runnable);
        }
    }

    private static void WriteSdk(string root, string sdk, string compiler, string web)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "sdk", sdk)).FullName;
        File.WriteAllText(Path.Combine(folder, "Microsoft.NETCoreSdk.BundledVersions.props"),
            $"""<Project><ItemGroup><KnownILCompilerPack TargetFramework="net11.0" ILCompilerPackVersion="{compiler}" /><KnownFrameworkReference Include="Microsoft.AspNetCore.App" TargetFramework="net11.0" LatestRuntimeFrameworkVersion="{web}" /></ItemGroup></Project>""");
    }

    private static string Shown(string bin) =>
        Directory.Exists(bin)
            ? string.Join(' ', Directory.EnumerateFiles(bin).Order(StringComparer.Ordinal).Select(static file => Path.GetFileName(file) + "=" + File.ReadAllText(file).Trim()))
            : Nothing;

    private static string Refusal<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T refused)
        {
            return refused.Message;
        }

        return "";
    }

    private static async Task<string> RefusalAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (NotBuiltException refused)
        {
            return refused.Message;
        }
        catch (OperationCanceledException)
        {
            return "stopped";
        }

        return "";
    }

    private static async Task<(int ExitCode, string Screen)> StartFrontAsync(string order, CancellationToken cancellationToken)
    {
        ProcessStartInfo start = new(ProcessRun.DotnetPath()) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "agniweb-front.dll"));
        using Process front = Process.Start(start) ?? throw new InvalidOperationException("The front program did not start.");
        await Frame.WriteAsync(front.StandardInput.BaseStream, Encoding.UTF8.GetBytes(order), cancellationToken);
        front.StandardInput.Close();
        Task<string> output = front.StandardOutput.ReadToEndAsync(cancellationToken);
        string error = await front.StandardError.ReadToEndAsync(cancellationToken);
        await front.WaitForExitAsync(cancellationToken);
        return (front.ExitCode, await output + error);
    }
}
