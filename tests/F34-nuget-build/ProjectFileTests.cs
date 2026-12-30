using System.Text.Json;
using Agni.Cli;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Tests.Foundation;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.NugetBuild;

internal static class ProjectFileTests
{
    private static readonly string Slashes = new('/', 2);

    private const string Example = """
        # The shop project
        name = "shop"
        version = "1.0.0"
        target = "net11.0"

        [packages]
        Humanizer = "2.14.1"
          Newtonsoft.Json = "13.0.3-beta.1"
        """;

    [Test]
    private static Task Project_file_is_read_and_checked(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("read", A_good_project_file_is_read),
                ("unknown target", An_unknown_target_names_the_supported_ones),
                ("malformed", Malformed_lines_and_values_are_reported_where_they_are),
                ("unknown setting", An_unknown_setting_is_reported),
                ("commands find the project file", Commands_find_the_project_file_by_walking_up),
                ("strict checks", A_strict_project_refuses_what_may_stop),
                ("agni new", New_creates_a_project_that_checks),
                ("a built program is made by a project of its own", The_native_project_is_closed_and_complete),
                ("what a built program may hold", Only_known_warnings_and_new_dotnet_versions_pass),
                ("agni new --lib", static async cancellationToken =>
                {
                    using CliKit kit = CliKit.Open("f34-new-lib");
                    ProcessResult created = await kit.AgniAsync(cancellationToken, "new", "--lib", "greet").ConfigureAwait(false);
                    Check.Equal(0, created.ExitCode, "agni new --lib " + created.Error);
                    string folder = Path.Combine(kit.Folder, "greet");
                    await CheckScaffoldAsync(folder, "greet.agni", library: true, cancellationToken).ConfigureAwait(false);
                    ProjectFileReading reading = ProjectFileReader.Read("agni.toml", await File.ReadAllTextAsync(Path.Combine(folder, "agni.toml"), cancellationToken).ConfigureAwait(false));
                    Check.Equal(ProjectFileReader.LibraryKind, reading.Project?.Kind, "kind");
                    string source = Path.Combine("greet", "greet.agni");
                    ProcessResult built = await kit.AgniAsync(cancellationToken, "build", source, "--pack").ConfigureAwait(false);
                    Check.Equal(0, built.ExitCode, "agni build --pack " + built.Output + built.Error);
                    Check.True(File.Exists(Path.Combine(folder, "bin", "greet.dll")), "the library DLL is written");
                    Check.True(File.Exists(Path.Combine(folder, "bin", "greet.0.1.0.nupkg")), "the package is written");
                    ProcessResult tested = await kit.AgniAsync(cancellationToken, "test", source).ConfigureAwait(false);
                    Check.Equal(0, tested.ExitCode, "agni test " + tested.Error);
                    Check.Contains("Result: 1 passed, 0 failed, 1 total", tested.Output);
                    string[] unusable = ["test", "use", "calc", "Value", "System", "mscorlib", "Shop", "shop_", "sh__op", "main"];
                    foreach (string name in unusable)
                    {
                        ProcessResult refused = await kit.AgniAsync(cancellationToken, "new", "--lib", name).ConfigureAwait(false);
                        Check.Equal(2, refused.ExitCode, "agni new --lib " + name);
                        Check.Contains("AGNI3605: '" + name + "' cannot be the name of a library, because ", refused.Error);
                        Check.True(!Directory.Exists(Path.Combine(kit.Folder, name)), name + ": no folder is made");
                    }
                }),
            ],
            cancellationToken);

    private static Task The_native_project_is_closed_and_complete(CancellationToken cancellationToken)
    {
        foreach ((string system, string[] linker, string[] absent) in new (string, string[], string[])[]
        {
            ("win-x64", ["/Brepro", "/PDBALTPATH:%25_PDB%25", "/DEPENDENTLOADFLAG:0x800", "<ControlFlowGuard>Guard</ControlFlowGuard>"], ["-Wl,"]),
            ("osx-arm64", ["-Wl,-reproducible"], ["ControlFlowGuard", "/Brepro"]),
            ("linux-x64", ["-Wl,-s"], ["ControlFlowGuard", "/Brepro", "-reproducible"]),
        })
        {
            IReadOnlyDictionary<string, string> files = NativeProject.Files(new NativeSettings("ma;in", "net11.0", system, Cultures: system == "linux-x64", ["Agni.Runtime.dll"]), "11.0.101");
            string project = files[NativeProject.FileName];
            foreach (string part in linker.Concat(["<PublishAot>true</PublishAot>", "<PublishTrimmed>true</PublishTrimmed>", "<OptimizationPreference>Speed</OptimizationPreference>",
                $"<NativeOutputPath>bin/Release/net11.0/{system}/native/</NativeOutputPath>", "<PublishDir>$(NativeOutputPath)</PublishDir>",
                "<TrimmerSingleWarn>false</TrimmerSingleWarn>", "<AssemblyName>ma%3Bin</AssemblyName>", "<HintPath>in/Agni.Runtime.dll</HintPath>",
                "<InvariantGlobalization>" + (system == "linux-x64" ? "false" : "true") + "</InvariantGlobalization>"]))
            {
                Check.Contains(part, project);
            }

            foreach (string part in absent)
            {
                Check.DoesNotContain(part, project);
            }

            foreach (string name in new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props" })
            {
                Check.Equal("<Project />\n", files[name], name);
            }

            Check.Equal(string.Empty, files["Directory.Build.rsp"], "response file");
            Check.Contains("<clear />", files["nuget.config"]);
            Check.Contains(NativeProject.PackageSource, files["nuget.config"]);
            Check.Contains("\"rollForward\": \"disable\"", files["global.json"]);
        }

        using (CliKit left = CliKit.Open("left-folders"))
        {
            string[] made = [Path.Combine(left.Folder, NativeBuild.FolderStart + "empty"), Path.Combine(left.Folder, NativeBuild.FolderStart + "full"), Path.Combine(left.Folder, "someone")];
            foreach (string path in made)
            {
                Directory.CreateDirectory(path);
            }

            Directory.CreateDirectory(Path.Combine(made[0], "home", "cache"));
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(made[1], "home")).FullName, "file"), "in use");
            NativeBuild.RemoveOldEmpty(left.Folder, DateTime.UtcNow.AddHours(-1));
            Check.True(made.All(Directory.Exists), "a new folder may belong to a build that is running");
            NativeBuild.RemoveOldEmpty(left.Folder, DateTime.UtcNow.AddHours(1));
            Check.True(!Directory.Exists(made[0]) && Directory.Exists(made[1]) && Directory.Exists(made[2]), "only folders of Agni without any file are removed");
        }

        Dictionary<string, string> clean = NativeTools.CleanEnvironment("home", "temporary");
        string[] allowed = OperatingSystem.IsWindows() ? [] : ["PATH", "HOME", "TMPDIR", "LANG", "HTTP_PROXY", "HTTPS_PROXY", "NO_PROXY", "http_proxy", "https_proxy", "no_proxy"];
        Check.Equal("1", clean["DOTNET_CLI_TELEMETRY_OPTOUT"], "no telemetry");
        Check.True(OperatingSystem.IsWindows() || clean.Keys.All(name => allowed.Contains(name, StringComparer.Ordinal) || name.StartsWith("DOTNET_", StringComparison.Ordinal) || name.StartsWith("NUGET_", StringComparison.Ordinal) || name == "MSBUILDDISABLENODEREUSE"), "only named variables: " + string.Join(' ', clean.Keys));
        foreach ((string release, string advice) in new[]
        {
            ("ID=ubuntu\nID_LIKE=debian\n", "sudo apt install gcc libc6-dev"),
            ("ID=\"rocky\"\nID_LIKE=\"rhel centos fedora\"\n", "sudo dnf install gcc glibc-devel"),
            ("ID=alpine\n", "sudo apk add build-base"),
            ("ID=unheard\n", "Install the C compiler gcc"),
        })
        {
            Check.Contains(advice, NativeTools.Advice(NativeTools.Distribution(release), "x64"));
        }

        Check.Contains("xcode-select --install", NativeTools.Advice("mac", "arm64"));
        Check.Contains("Desktop development with C++", NativeTools.Advice("windows", "x64"));
        return Task.CompletedTask;
    }

    private sealed class OlderRecord : global::Agni.Runtime.IAgniData;

    private static Task Only_known_warnings_and_new_dotnet_versions_pass(CancellationToken cancellationToken)
    {
        string[] libraries = [typeof(global::Agni.Runtime.SourceLocation).Assembly.Location, typeof(global::Agni.Sql.SqlEngine).Assembly.Location];
        var packages = new Dictionary<string, string>(StringComparer.Ordinal) { ["Agni.Sql"] = "Some.Package" };
        foreach ((string line, string expected) in new[]
        {
            ("ILC : Trim analysis warning IL2026: Agni.Runtime.SourceLocation.Show(String): Using member 'X' may break. [/tmp/native.csproj]", "This is a mistake in Agni, not in your program."),
            ("ILC : Trim analysis warning IL2026: Agni.Runtime.LibraryHandle.<OpenLibrary>d__5.MoveNext(): Using member 'X' may break. [/tmp/native.csproj]", "A package of this program opens one of Agni's own libraries"),
            ("ILC : AOT analysis warning IL3050: Agni.Sql.SqlEngine..ctor(): Using member 'Y' may break. [/tmp/native.csproj]", "The package Some.Package cannot go into a built program"),
            ("ILC : AOT analysis warning IL3050: Nobody.Knows(): Using member 'Z' may break.", "This is a mistake in Agni, not in your program."),
        })
        {
            string problem = NativeWarnings.Problems(NativeWarnings.Read(line, libraries), "main", "main.agni", packages).Single();
            Check.Contains(expected, problem);
            Check.DoesNotContain("/tmp/", problem);
        }

        string own = NativeWarnings.Problems([new NativeWarning("IL2026", "Main.main.$foreign0$LoadFrom(String,Int64)", "Using member 'System.Reflection.Assembly.LoadFrom(String)' which has 'RequiresUnreferencedCodeAttribute' can break.", "main")], "main", "main.agni", packages).Single();
        Check.Contains("main.agni calls something from .NET that looks up names or makes code", own);
        Check.True(own.EndsWith("It is this call: System.Reflection.Assembly.LoadFrom(String) (IL2026).", StringComparison.Ordinal), own);

        string growing = NativeWarnings.Problems([new NativeWarning("IL3054", "Main.main.poly<T>(T,Int64)", "Generic expansion to 'Main.main.poly<Pair<Int64>>(Pair<Int64>,Int64)' was aborted due to generic recursion.", "main")], "main", "main.agni", packages).Single();
        Check.Contains("calls itself with a type that grows with every call", growing);
        Check.DoesNotContain(".NET that looks up", growing);
        foreach ((string folder, string name, string? expected) in new (string, string, string?)[]
        {
            ("/tmp/agni-build-x", "main", null),
            ("/var/folders/ab_1+c-d/T/agni", "a b(c)'d", null),
            ("/tmp/my files/agni", "main", "a space"),
            ("/tmp/a$(b)/agni", "main", "'$'"),
            ("/tmp/a%b/agni", "main", "'%'"),
            ("/tmp/agni", "a,b", "','"),
            ("/tmp/agni", "a$(x)b", "'$'"),
        })
        {
            string? problem = NativeBuild.NameProblem(name) ?? NativeBuild.FolderProblem(folder);
            Check.True(expected is null ? problem is null || OperatingSystem.IsWindows() : problem?.Contains(expected, StringComparison.Ordinal) == true || OperatingSystem.IsWindows(), folder + " " + name + ": " + problem);
        }

        Check.Equal(null, NativeBuild.SpaceProblem(NativeBuild.LeastSpace), "enough space");
        Check.Contains("free space", NativeBuild.SpaceProblem(700_000) ?? string.Empty);
        Check.True(NativeBuild.IsFromOlderAgni(typeof(OlderRecord).Assembly.Location), "data without its description comes from an older Agni");
        Check.True(!NativeBuild.IsFromOlderAgni(typeof(global::Agni.Runtime.SourceLocation).Assembly.Location), "Agni's own library");
        Check.True(!NativeBuild.IsFromOlderAgni(typeof(object).Assembly.Location), "a library without Agni data");
        AcceptedWarning known = NativeWarnings.Accepted[0];
        Check.True(NativeWarnings.IsAccepted(new NativeWarning(known.Code, known.Member, "text", known.Library)), "a named warning passes");
        Check.True(!NativeWarnings.IsAccepted(new NativeWarning(known.Code, known.Member, "text", "Other")), "the same member elsewhere does not");
        Check.True(!NativeWarnings.IsAccepted(new NativeWarning("IL3051", known.Member, "text", known.Library)), "another warning of it does not");
        Check.Equal(1, NativeWarnings.Others("ld: warning: something\nILC : warning IL2026: A.B(): text\nfine\n").Count, "other tool warnings are kept");
        Check.Contains("known security holes", NativeVersion.TooOld("11.0.0") ?? string.Empty);
        Check.Contains("known security holes", NativeVersion.TooOld("11.0.1-rc.1") ?? string.Empty);
        Check.Equal(null, NativeVersion.TooOld(global::Agni.Runtime.JsonVersion.Oldest), "the oldest safe version");
        var version = new NativeVersion("11.0.101", "11.0.1");
        const string used = "-r:/home/a/.nuget/packages/microsoft.netcore.app.runtime.nativeaot.linux-x64/";
        Check.Equal(null, version.UsedProblem([used + "11.0.1/runtimes/a.dll"]), "the version asked for");
        Check.Contains("known security holes", version.UsedProblem([used + "11.0.0/runtimes/a.dll"]) ?? string.Empty);
        Check.Contains("asked for 11.0.1", version.UsedProblem([used + "11.0.2/runtimes/a.dll"]) ?? string.Empty);
        Check.Contains("could not see", version.UsedProblem([]) ?? string.Empty);
        return Task.CompletedTask;
    }

    private static Task A_good_project_file_is_read(CancellationToken cancellationToken)
    {
        ProjectFileReading reading = ProjectFileReader.Read("agni.toml", Example.ReplaceLineEndings("\r\n"));
        Check.Equal(0, reading.Diagnostics.Count, "problems");
        ProjectFile project = reading.Project ?? throw new CheckFailedException("the project file should be read");
        Check.Equal("shop", project.Name, "name");
        Check.Equal("1.0.0", project.Version, "version");
        Check.Equal("net11.0", project.Target.Moniker, "target");
        Check.Equal("program", project.Kind, "kind defaults to program");
        Check.SameItems([new ProjectPackage("Humanizer", "2.14.1"), new ProjectPackage("Newtonsoft.Json", "13.0.3-beta.1")], project.Packages, "packages");

        ProjectFileReading empty = ProjectFileReader.Read("agni.toml", "\uFEFF# nothing set yet\n\n");
        Check.True(empty.Succeeded, "an empty project file is read");
        Check.Equal(TargetProfiles.Default.Moniker, empty.Project!.Target.Moniker, "the default target");
        Check.Equal("library", ProjectFileReader.Read("agni.toml", "kind = \"library\"\n").Project?.Kind, "a library");
        ProjectFile? described = ProjectFileReader.Read("agni.toml",
            "authors = \"Asha Rao\"\ndescription = \"Prices for a small shop.\"\nlicense = \"(Apache-2.0 OR MIT) AND GPL-2.0-only WITH Classpath-exception-2.0\"\nrepository = \"https:" + Slashes + "example.com/shop\"\n").Project;
        Check.Equal("Asha Rao|Prices for a small shop.|(Apache-2.0 OR MIT) AND GPL-2.0-only WITH Classpath-exception-2.0|https:" + Slashes + "example.com/shop",
            $"{described?.Authors}|{described?.Description}|{described?.License}|{described?.Repository}", "package details");
        return Task.CompletedTask;
    }

    private static Task An_unknown_target_names_the_supported_ones(CancellationToken cancellationToken)
    {
        (string Target, string Message)[] rows =
        [
            ("net12.0", "net12.0 is not supported yet; it is added when .NET 12 is released. Agni supports net11.0."),
            ("net8.0", "Agni supports net11.0. 'net8.0' is older than the minimum .NET 11."),
            ("banana", "'banana' is not a .NET target. Write it like net11.0. Agni supports net11.0."),
        ];
        foreach ((string target, string message) in rows)
        {
            Diagnostic problem = OnlyProblem($"name = \"shop\"\ntarget = \"{target}\"\n", target);
            Check.Equal(DiagnosticCodes.ProjectTargetUnsupported.Code, problem.Code, target + " code");
            Check.Equal(new LinePosition(2, 10), problem.Location.Start, target + " position");
            Check.Equal(message, problem.Message, target + " message");
        }

        return Task.CompletedTask;
    }

    private static Task Malformed_lines_and_values_are_reported_where_they_are(CancellationToken cancellationToken)
    {
        (string Text, string Code, int Line, int Column)[] rows =
        [
            ("name \"shop\"\n", "AGNI3600", 1, 1),
            ("[packages\n", "AGNI3600", 1, 1),
            ("[packages]\n-odd = \"1.0.0\"\n", "AGNI3600", 2, 1),
            ("name = shop\n", "AGNI3603", 1, 8),
            ("name = 'shop'\n", "AGNI3603", 1, 8),
            ("name = \"shop\n", "AGNI3603", 1, 8),
            ("name = \"shop\" # main\n", "AGNI3603", 1, 14),
            ("name =\n", "AGNI3603", 1, 7),
            ("name = \"sh\\op\"\n", "AGNI3603", 1, 8),
            ("name = \"a\"\n\nname = \"b\"\n", "AGNI3602", 3, 1),
            ("[packages]\nA = \"1.0.0\"\n[packages]\n", "AGNI3602", 3, 1),
            ("[packages]\nHumanizer = \"1.0.0\"\nhumanizer = \"2.0.0\"\n", "AGNI3602", 3, 1),
            ("[tools]\n", "AGNI3604", 1, 1),
            ("name = \"my-shop\"\n", "AGNI3605", 1, 8),
            ("name = \"1shop\"\n", "AGNI3605", 1, 8),
            ("name = \"Agni.Web\"\n", "AGNI3605", 1, 8),
            ("name = \"agni.web\"\nkind = \"library\"\n", "AGNI3605", 1, 8),
            ("name = \"Agni.Shop\"\nkind = \"library\"\n", "AGNI3605", 1, 8),
            ("name = \"Shop.Web\"\nkind = \"library\"\n", "AGNI3605", 1, 8),
            ("version = \"1.0\"\n", "AGNI3606", 1, 11),
            ("version = \"01.0.0\"\n", "AGNI3606", 1, 11),
            ("kind = \"tool\"\n", "AGNI3608", 1, 8),
            ("checks = \"Strict\"\n", "AGNI3634", 1, 10),
            ("[packages]\nHumanizer = \"2.*\"\n", "AGNI3609", 2, 13),
            ("[packages]\nHumanizer = \"[2.0,3.0)\"\n", "AGNI3609", 2, 13),
            ("[packages]\nHumanizer = \"2.14\"\n", "AGNI3609", 2, 13),
            ("authors = \"\"\n", "AGNI3603", 1, 11),
            ("license = \"MIT; rm\"\n", "AGNI3603", 1, 11),
            ("repository = \"ftp:" + Slashes + "example.com/shop\"\n", "AGNI3603", 1, 14),
            ("description = \"a\u0001b\"\n", "AGNI3603", 1, 15),
            ("repository = \"https:" + Slashes + "user:token@example.com/shop\"\n", "AGNI3603", 1, 14),
            ("license = \"MIT OR\"\n", "AGNI3603", 1, 11),
        ];
        foreach ((string text, string code, int line, int column) in rows)
        {
            Diagnostic problem = OnlyProblem(text, text);
            Check.Equal(code, problem.Code, text + " code");
            Check.Equal(new LinePosition(line, column), problem.Location.Start, text + " position");
            Check.Equal("agni.toml", problem.Location.File.Path, text + " file");
        }

        ProjectFileReading notText = ProjectFileReader.Read("agni.toml", [0x6E, 0xFF, 0xFE]);
        Check.True(!notText.Succeeded, "bytes that are not UTF-8 are refused");
        Check.Equal("AGNI3600", notText.Diagnostics.Single().Code, "not UTF-8 code");
        return Task.CompletedTask;
    }

    private static Task An_unknown_setting_is_reported(CancellationToken cancellationToken)
    {
        ProjectFileReading reading = ProjectFileReader.Read("agni.toml", "name = \"shop\"\n  edition = \"2026\"\nauthor = \"ana\"\n");
        Check.True(!reading.Succeeded, "unknown settings are refused");
        Check.SameItems(["AGNI3601", "AGNI3601"], reading.Diagnostics.Select(static d => d.Code), "one problem for each unknown setting");
        Check.Equal(new LinePosition(2, 3), reading.Diagnostics[0].Location.Start, "position");
        Check.Equal("'edition' is not a setting of agni.toml. The settings are name, version, target, kind, checks, approvals, authors, description, license and repository; packages go under [packages].", reading.Diagnostics[0].Message, "message");
        return Task.CompletedTask;
    }

    private static async Task A_strict_project_refuses_what_may_stop(CancellationToken cancellationToken)
    {
        const string Risky = "foreign \"System.Int32\" {\n    fn Parse(text: Text) -> Int\n}\n\nfn price_of(prices: Map<Text, Int>, item: Text) -> Int {\n    return prices.get(item).unwrap()\n}\n\nfn total(price: Int, count: Int) -> Int {\n    return price * count\n}\n\nfn main() {\n    let prices = [\"tea\": 5, \"cake\": 7]\n    let count = Parse(\"3\")\n    print(\"Total: {total(price_of(prices, \"cake\"), count)}\")\n}\n";
        const string Safe = "type Price = Int where value >= 0 and value <= 1_000_000\ntype Count = Int where value >= 1 and value <= 1_000\n\nforeign \"System.Int32\" {\n    fn Parse(text: Text) -> Result<Int, ForeignError>\n}\n\nfn total(price: Price, count: Count) -> Int {\n    return price * count\n}\n\nfn order(prices: Map<Text, Price>, item: Text, typed: Text) -> Text {\n    let number = match Parse(typed) {\n        Ok(n) => n\n        Err(_) => return \"'{typed}' is not a number\"\n    }\n    let count = match Count.from(number) {\n        Ok(c) => c\n        Err(_) => return \"The count must be 1 to 1,000\"\n    }\n    return match prices.get(item) {\n        Some(price) => \"Total: {total(price, count)}\"\n        None => \"We do not sell {item}\"\n    }\n}\n\nfn main() {\n    let prices: Map<Text, Price> = [\"tea\": 5, \"cake\": 7]\n    print(order(prices, \"cake\", \"3\"))\n    print(order(prices, \"pizza\", \"3\"))\n    print(order(prices, \"cake\", \"hello\"))\n    print(order(prices, \"cake\", \"5000\"))\n}\n";
        const string OnlyTests = "test \"b\" {\n    let m = [\"a\": 1]\n    assert m.get(\"b\").unwrap() == 1\n}\n\nfn main() {\n    print(\"hi\")\n}\n";
        (string Name, string Source, bool Strict, string Command, int Exit, string Output, int Places)[] rows =
        [
            ("strict build", Risky, true, "build", 1, string.Empty, 3),
            ("strict run", Risky, true, "run", 1, string.Empty, 3),
            ("build without the setting", Risky, false, "build", 0, "Built main.agni into bin/" + NativeOutput.FileName("main") + ".\n", 0),
            ("repaired", Safe, true, "run", 0, "Total: 21\nWe do not sell pizza\n'hello' is not a number\nThe count must be 1 to 1,000\n", 0),
            ("a test block does not count", OnlyTests, true, "run", 0, "hi\n", 0),
        ];
        foreach (var row in rows)
        {
            using CliKit kit = CliKit.Open("f34-strict");
            await kit.WriteAsync("agni.toml", "name = \"shop\"\n" + (row.Strict ? "checks = \"strict\"\n" : string.Empty), cancellationToken).ConfigureAwait(false);
            await kit.WriteAsync("main.agni", row.Source, cancellationToken).ConfigureAwait(false);
            ProcessResult result = await kit.AgniAsync(cancellationToken, row.Command, "main.agni").ConfigureAwait(false);
            Check.Equal(row.Exit, result.ExitCode, row.Name + " exit code " + result.Error);
            Check.Equal(row.Output, result.Output, row.Name + " output");
            Check.Equal(row.Places, result.Error.Split("error AGNI3633: ").Length - 1, row.Name + " places " + result.Error);
            Check.Equal(row.Command == "build" && row.Exit == 0, Directory.Exists(Path.Combine(kit.Folder, "bin")), row.Name + " bin folder");
        }
    }

    private static async Task Commands_find_the_project_file_by_walking_up(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f34-project");
        Directory.CreateDirectory(Path.Combine(kit.Folder, "app", "parts"));
        string program = "fn main() {\n    print(\"hi\")\n}\n";
        await kit.WriteAsync(Path.Combine("app", "parts", "hello.agni"), program, cancellationToken).ConfigureAwait(false);
        string hello = Path.Combine("app", "parts", "hello.agni");

        ProcessResult plain = await kit.AgniAsync(cancellationToken, "check", hello).ConfigureAwait(false);
        Check.Equal(0, plain.ExitCode, "no project file: today's behaviour " + plain.Error);

        await kit.WriteAsync(Path.Combine("app", "agni.toml"), "name = \"app\"\nnmae = \"x\"\n", cancellationToken).ConfigureAwait(false);
        foreach (string command in new[] { "check", "run", "verify", "fmt" })
        {
            ProcessResult broken = await kit.AgniAsync(cancellationToken, command, hello, "--json").ConfigureAwait(false);
            Check.Equal(2, broken.ExitCode, command + " exit code");
            using JsonDocument document = JsonDocument.Parse(broken.Output);
            string[] problems = [.. document.RootElement.GetProperty("problems").EnumerateArray().Select(static p => p.GetString() ?? string.Empty)];
            Check.Equal(1, problems.Length, command + " reports the broken project file once");
            Check.True(problems[0].StartsWith("AGNI3601: ", StringComparison.Ordinal), command + " code: " + problems[0]);
            Check.Contains("app/agni.toml:2:1: 'nmae' is not a setting", problems[0]);
        }

        await kit.WriteAsync(Path.Combine("app", "agni.toml"), "name = \"app\"\ntarget = \"net11.0\"\n", cancellationToken).ConfigureAwait(false);
        ProcessResult good = await kit.AgniAsync(cancellationToken, "run", hello).ConfigureAwait(false);
        Check.Equal(0, good.ExitCode, "run with a good project file " + good.Error);
        Check.Equal("hi\n", good.Output, "program output");
    }

    private static async Task New_creates_a_project_that_checks(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f34-new");
        ProcessResult created = await kit.AgniAsync(cancellationToken, "new", "shop").ConfigureAwait(false);
        Check.Equal(0, created.ExitCode, "agni new " + created.Error);
        string folder = Path.Combine(kit.Folder, "shop");
        await CheckScaffoldAsync(folder, "main.agni", library: false, cancellationToken).ConfigureAwait(false);
        string projectText = await File.ReadAllTextAsync(Path.Combine(folder, "agni.toml"), cancellationToken).ConfigureAwait(false);
        Check.Equal("name = \"shop\"\nversion = \"0.1.0\"\ntarget = \"" + TargetProfiles.Default.Moniker + "\"\n# Remove the # below to stop agni build while a file has promises that no person approved.\n# approvals = \"required\"\n", projectText, "agni.toml");
        Check.Equal("bin/\nobj/\n.agni/\n", await File.ReadAllTextAsync(Path.Combine(folder, ".gitignore"), cancellationToken).ConfigureAwait(false), ".gitignore");
        Check.True(ProjectFileReader.Read("agni.toml", projectText).Succeeded, "the new project file reads");

        string main = Path.Combine("shop", "main.agni");
        ProcessResult checkedMain = await kit.AgniAsync(cancellationToken, "check", main).ConfigureAwait(false);
        Check.Equal(0, checkedMain.ExitCode, "agni check main.agni " + checkedMain.Error);
        ProcessResult layout = await kit.AgniAsync(cancellationToken, "fmt", "--check", main).ConfigureAwait(false);
        Check.Equal(0, layout.ExitCode, "main.agni is in the standard layout " + layout.Error);
        ProcessResult ran = await kit.AgniAsync(cancellationToken, "run", main).ConfigureAwait(false);
        Check.Equal("Hello from shop!\n", ran.Output, "greeting");

        (string[] Arguments, string Message)[] refused =
        [
            (["new", "shop"], "The folder 'shop' already exists and is not empty."),
            (["new"], "'agni new' needs a project name, as in 'agni new shop'."),
            (["new", "my shop"], "AGNI3605: 'my shop' is not a project name."),
        ];
        foreach ((string[] arguments, string message) in refused)
        {
            ProcessResult result = await kit.AgniAsync(cancellationToken, arguments).ConfigureAwait(false);
            Check.Equal(2, result.ExitCode, string.Join(' ', arguments) + " exit code");
            Check.Contains(message, result.Error);
        }

        Check.Equal(projectText, await File.ReadAllTextAsync(Path.Combine(folder, "agni.toml"), cancellationToken).ConfigureAwait(false), "an existing project is left as it is");
        Directory.CreateDirectory(Path.Combine(kit.Folder, "empty"));
        ProcessResult intoEmpty = await kit.AgniAsync(cancellationToken, "new", "empty", "--json").ConfigureAwait(false);
        Check.Equal(0, intoEmpty.ExitCode, "an empty folder may be used");
        Check.Contains("\"status\":\"created\"", intoEmpty.Output);
    }

    private static async Task CheckScaffoldAsync(string folder, string source, bool library, CancellationToken cancellationToken)
    {
        List<string> expected =
        [
            ".github/workflows/agni.yml", ".gitignore", ".vscode/extensions.json",
            ".vscode/settings.json", ".vscode/tasks.json", "agni.toml", source,
        ];
        if (!library)
        {
            expected.Add(".vscode/launch.json");
        }

        string[] actual = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(folder, path).Replace(Path.DirectorySeparatorChar, '/'))
            .ToArray();
        Check.SameItems(expected.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal), "scaffold files");
        foreach (string file in actual.Where(static path => path.EndsWith(".json", StringComparison.Ordinal)))
        {
            using JsonDocument document = JsonDocument.Parse(
                await File.ReadAllTextAsync(Path.Combine(folder, file), cancellationToken).ConfigureAwait(false));
            Check.Equal(JsonValueKind.Object, document.RootElement.ValueKind, file);
        }

        using JsonDocument tasks = JsonDocument.Parse(await File.ReadAllTextAsync(
            Path.Combine(folder, ".vscode", "tasks.json"), cancellationToken).ConfigureAwait(false));
        Dictionary<string, JsonElement> byLabel = tasks.RootElement.GetProperty("tasks").EnumerateArray()
            .ToDictionary(static task => task.GetProperty("label").GetString()!, StringComparer.Ordinal);
        (string Label, string[] Arguments)[] commands = library
            ? [("agni build", ["build", source])]
            : [("agni build", ["build", source]), ("agni run", ["run", source]), ("agni build for debugging", ["build", source, "--msbuild"])];
        foreach ((string label, string[] arguments) in commands)
        {
            JsonElement task = byLabel[label];
            Check.Equal("agni", task.GetProperty("command").GetString(), label);
            Check.Equal(string.Join(' ', arguments), string.Join(' ', task.GetProperty("args").EnumerateArray().Select(static arg => arg.GetString())), label);
        }

        if (!library)
        {
            using JsonDocument launch = JsonDocument.Parse(await File.ReadAllTextAsync(
                Path.Combine(folder, ".vscode", "launch.json"), cancellationToken).ConfigureAwait(false));
            JsonElement configuration = launch.RootElement.GetProperty("configurations")[0];
            Check.Equal("coreclr", configuration.GetProperty("type").GetString(), "debugger");
            Check.Equal("agni build for debugging", configuration.GetProperty("preLaunchTask").GetString(), "managed debug task");
            Check.Equal("${workspaceFolder}/bin/main.dll", configuration.GetProperty("program").GetString(), "managed debug target");
        }
    }

    private static Diagnostic OnlyProblem(string text, string label)
    {
        ProjectFileReading reading = ProjectFileReader.Read("agni.toml", text);
        Check.True(!reading.Succeeded, label + ": should be refused");
        Check.Equal(1, reading.Diagnostics.Count, label + ": number of problems " + string.Join(" | ", reading.Diagnostics.Select(static d => d.Code + " " + d.Message)));
        return reading.Diagnostics[0];
    }
}
