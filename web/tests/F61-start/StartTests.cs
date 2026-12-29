using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Agni.TestRunner;
using AgniWatch.Live;
using AgniWeb.Front;
using AgniWeb.Tests.Encryption;
using AgniWeb.Tests.Front;

namespace AgniWeb.Tests.Start;

internal static class StartTests
{
    private const long TwoGigabytes = 2L * 1024 * 1024 * 1024;
    private static readonly Dictionary<string, string> EmptyEnvironment = new(StringComparer.Ordinal);

    [Test]
    private static Task Every_number_checks_both_ends_and_sets_the_property(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using Folder folder = new();
        (string Name, int Least, int Most, Func<Settings, int> Get)[] rows =
        [
            ("copies", 1, 64, static s => s.Copies),
            ("address_bytes", 2048, 16384, static s => s.AddressBytes),
            ("header_bytes", 8192, 65536, static s => s.HeaderBytes),
            ("header_count", 30, 200, static s => s.HeaderCount),
            ("body_bytes", 1024, 10485760, static s => s.BodyBytes),
            ("answer_bytes", 1024, 10485760, static s => s.AnswerBytes),
            ("header_seconds", 1, 60, static s => s.HeaderSeconds),
            ("request_seconds", 1, 300, static s => s.RequestSeconds),
            ("idle_seconds", 5, 920, static s => s.IdleSeconds),
            ("slowest_bytes_per_second", 240, 10000, static s => s.SlowestBytesPerSecond),
            ("connections", 100, 50000, static s => s.Connections),
            ("connections_per_network", 10, 1000, static s => s.ConnectionsPerNetwork),
            ("requests_per_minute_person", 1, 3000, static s => s.RequestsPerMinutePerson),
            ("requests_per_minute_network", 1, 12000, static s => s.RequestsPerMinuteNetwork),
            ("target_milliseconds", 10, 60000, static s => s.TargetMilliseconds),
            ("target_percent", 50, 100, static s => s.TargetPercent),
            ("log_days", 1, 3650, static s => s.LogDays),
            ("log_megabytes", 100, 1000000, static s => s.LogMegabytes),
        ];

        foreach ((string name, int least, int most, Func<Settings, int> get) in rows)
        {
            foreach (int accepted in new[] { least, most })
            {
                (Settings settings, IReadOnlyList<string> problems) = Judge(folder, FormattableString.Invariant($"{name} = {accepted}"));
                Check.Equal(0, problems.Count);
                Check.Equal(accepted, get(settings));
            }

            foreach (int refused in new[] { least - 1, most + 1 })
            {
                (_, IReadOnlyList<string> problems) = Judge(folder, FormattableString.Invariant($"# setting\n{name} = {refused}"));
                Check.Equal(FormattableString.Invariant($"Line 2: {name} must be a whole number from {least} to {most}."), problems.Single());
            }
        }

        foreach ((string written, string version) in new[] { ("1.4.2", "1.4.2"), ("2.0-beta+7", "2.0-beta+7"), (new string('9', 40), new string('9', 40)), ("", ""), (new string('9', 41), ""), ("1.4 2", ""), ("1.4\u202E", ""), ("a/b", "") })
        {
            (Settings settings, IReadOnlyList<string> problems) = Judge(folder, "version = " + written);
            Check.Equal(version, settings.Version);
            Check.Equal(version.Length > 0 ? 0 : 1, problems.Count);
        }

        return Task.CompletedTask;
    }

    [Test]
    private static Task Misspellings_duplicates_and_other_errors_are_reported_together(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using Folder folder = new();
        const string written = "# remark\n\nheader_byes = raw-value\ncopies = 2\ncopies = 3\nbody_bytes = 1\nurls = http://0.0.0.0:1234";
        (_, IReadOnlyList<string> problems) = Judge(folder, written);
        Check.Equal(4, problems.Count);
        Check.Equal("Line 3: The setting header_byes is unknown. Did you mean header_bytes? It must be a whole number from 8192 to 65536.", problems[0]);
        Has(problems[1], "Line 5: copies appears more than once");
        Has(problems[2], "Line 6: body_bytes");
        Has(problems[3], "Line 7: The setting urls is unknown");
        Check.Equal(false, string.Join('\n', problems).Contains("raw-value", StringComparison.Ordinal));
        Check.Equal(false, problems[3].Contains("0.0.0.0", StringComparison.Ordinal));
        return Task.CompletedTask;
    }

    [Test]
    private static Task Text_is_bounded_and_uses_ascii_numbers(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using Folder folder = new();
        string file = Path.Combine(folder.Path, "web.settings");
        string[] rows = ["copies = \0", "# comment\0", "copies = ٢", "copies = ２", "copies = 4294967297", "copies = " + new string('9', 200), "copies = 1__2", "copies = _2", "copies = 2_"];
        foreach (string row in rows)
        {
            File.WriteAllText(file, row);
            Has(Judge(folder, "").Problems.Single(), "Line 1: ");
        }

        File.WriteAllBytes(file, [0xff, 0xfe, 0x31, 0x00]);
        Has(Judge(folder, "").Problems.Single(), "UTF-8");

        string large = "#" + new string('x', (1024 * 1024) - 1);
        File.WriteAllText(file, large);
        Has(Judge(folder, "").Problems.Single(), "65536 UTF-8 bytes");
        Has(Judge(folder, large).Problems.Single(), "65536 UTF-8 bytes");

        File.WriteAllText(file, "\uFEFF# remark\r\n\r\ncopies = 3\r\nbody_bytes = 1_024\r\n");
        (Settings settings, IReadOnlyList<string> problems) = Judge(folder, "");
        Check.Equal(0, problems.Count);
        Check.Equal(3, settings.Copies);
        Check.Equal(1024, settings.BodyBytes);
        return Task.CompletedTask;
    }

    [Test]
    private static Task Log_folders_stay_inside_the_program_folder(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using Folder folder = new();
        using Folder outside = new();
        Directory.CreateSymbolicLink(Path.Combine(folder.Path, "link"), outside.Path);
        Directory.CreateSymbolicLink(Path.Combine(folder.Path, "dangling"), Path.Combine(outside.Path, "missing"));
        Directory.CreateDirectory(Path.Combine(folder.Path, "inside"));
        File.CreateSymbolicLink(Path.Combine(folder.Path, "inside", "security.log"), Path.Combine(outside.Path, "other.log"));
        File.WriteAllText(Path.Combine(folder.Path, "file"), "");
        foreach (string value in new[] { "", "../escape", "other/../../escape", outside.Path, "C:\\logs", "link", "link/nested", "dangling", "inside", "file" })
        {
            Has(Judge(folder, "log_folder = " + value).Problems.Single(), "Line 1: log_folder");
        }

        (Settings settings, IReadOnlyList<string> problems) = Judge(folder, "log_folder = safe/nested");
        Check.Equal(0, problems.Count);
        Check.Equal("safe/nested", settings.LogFolder);
        Directory.CreateSymbolicLink(Path.Combine(folder.Path, "logs"), outside.Path);
        Has(Judge(folder, "copies = 1").Problems.Single(), "the default log_folder");
        return Task.CompletedTask;
    }

    [Test]
    private static Task Server_and_runtime_overrides_are_refused_by_name_only(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using Folder folder = new();
        string[] names =
        [
            "ASPNETCORE_URLS", "DOTNET_URLS", "URLS", "HTTP_PORTS", "HTTPS_PORTS", "ASPNETCORE_HTTP_PORTS", "ASPNETCORE_HTTPS_PORTS",
            "ASPNETCORE_FORWARDEDHEADERS_ENABLED", "ASPNETCORE_HOSTINGSTARTUPASSEMBLIES", "ASPNETCORE_HOSTINGSTARTUPEXCLUDEASSEMBLIES",
            "ASPNETCORE_PREVENTHOSTINGSTARTUP", "ASPNETCORE_SERVER.URLS", "ASPNETCORE_PREFERHOSTINGURLS", "ASPNETCORE_CONTENTROOT",
            "APPlicationNAME", "WEBROOT", "CONFIGURATIONFILE",
            "DOTNET_STARTUP_HOOKS", "DOTNET_ADDITIONAL_DEPS", "DOTNET_SHARED_STORE",
            "CORECLR_ENABLE_PROFILING", "CORECLR_PROFILER", "COR_PROFILER_PATH", "DOTNET_PROFILER_PATH",
            "CORECLR_PROFILER_PATH", "CORECLR_PROFILER_PATH_32", "CORECLR_PROFILER_PATH_64", "CORECLR_PROFILER_PATH_ARM64",
            "LD_PRELOAD", "LD_AUDIT", "LD_LIBRARY_PATH", "LD_ORIGIN_PATH", "DYLD_INSERT_LIBRARIES", "DYLD_LIBRARY_PATH",
            "DYLD_ROOT_PATH", "DYLD_IMAGE_SUFFIX", "DYLD_FORCE_FLAT_NAMESPACE", "DYLD_FRAMEWORK_PATH",
            "DYLD_FALLBACK_LIBRARY_PATH", "DYLD_FALLBACK_FRAMEWORK_PATH", "DYLD_VERSIONED_LIBRARY_PATH", "DYLD_VERSIONED_FRAMEWORK_PATH",
            "DOTNET_DiagnosticPorts", "COMPlus_DiagnosticPorts", "DOTNET_MODIFIABLE_ASSEMBLIES",
            "DOTNET_DefaultDiagnosticPortSuspend", "COMPlus_DefaultDiagnosticPortSuspend",
            "DOTNET_EnableDiagnostics_Profiler", "DOTNET_EnableDiagnostics_IPC",
            "COMPlus_EnableDiagnostics", "COMPlus_EnableDiagnostics_Profiler", "COMPlus_EnableDiagnostics_IPC",
            "DOTNET_GCHeapHardLimit", "COMPlus_GCHeapHardLimit", "DOTNET_GCHeapHardLimitPercent", "COMPlus_GCHeapHardLimitPercent",
            "DOTNET_ROLL_FORWARD", "DOTNET_ROLL_FORWARD_ON_NO_CANDIDATE_FX", "DOTNET_ROLL_FORWARD_TO_PRERELEASE",
            "DOTNET_RUNTIME_ID", "DOTNET_MULTILEVEL_LOOKUP",
            "ASPNETCORE_Kestrel__Endpoints__Local__Url", "DOTNET_Kestrel__Limits__MaxRequestBodySize", "Kestrel:Endpoints:Wild:Url",
            "Kestrel_Endpoints", "Microsoft.AspNetCore.Server.Kestrel.DisableHttp1LineFeedTerminators",
            "Microsoft__AspNetCore__Server__Kestrel__AllowKeepAliveAfterCLTE",
            "DOTNET_Microsoft_AspNetCore_Server_Kestrel_AllowFragmentInRequestTarget",
        ];
        Dictionary<string, string> environment = names.ToDictionary(static name => name, static _ => "value-must-stay-private", StringComparer.Ordinal);
        environment["DOTNET_SYSTEM_UNUSED_SWITCH"] = "";
        environment["DOTNET_EnableDiagnostics"] = "0";
        environment["DOTNET_ROOT"] = "/same/host";
        environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        environment["http_ports"] = "";
        (_, IReadOnlyList<string> problems) = StartCheck.Check(folder.Order(""), environment, TwoGigabytes);
        string[] wanted = [.. names, "http_ports"];
        Check.Equal(wanted.Length, problems.Count);
        foreach (string name in wanted)
        {
            Check.True(problems.Contains($"The environment variable {name} must be unset.", StringComparer.Ordinal), $"Missing refusal for {name}.");
        }
        return Task.CompletedTask;
    }

    [Test]
    private static Task Memory_budget_checks_the_terms_together(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using Folder folder = new();
        Check.Equal(0, StartCheck.Check(folder.Order(""), EmptyEnvironment, TwoGigabytes).Problems.Count);
        StartOrder order = folder.Order("copies = 2\nconnections = 100\nbody_bytes = 2048\nanswer_bytes = 4096");
        const long needed = (3 * 64L * 1024 * 1024) + (100 * 64L * 1024) + (2 * 4L * (2048 + 4096));
        Check.Equal(0, StartCheck.Check(order, EmptyEnvironment, needed).Problems.Count);
        string problem = StartCheck.Check(order, EmptyEnvironment, needed - 1).Problems.Single();
        Has(problem, FormattableString.Invariant($"The memory estimate is {needed} bytes"));
        Has(problem, "At most 1 copy fits");
        Has(StartCheck.Check(order, EmptyEnvironment, 0).Problems.Single(), "No copies fit");
        return Task.CompletedTask;
    }

    [Test]
    private static Task Exactly_one_concrete_loopback_door_is_required(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (string accepted in new[] { "http://127.0.0.1:1234", "http://[::1]:1234" })
        {
            Check.Equal<string?>(null, StartCheck.JudgeDoors([accepted]));
            Has(StartCheck.JudgeDoors([accepted], https: true) ?? "", "exactly one HTTPS address");
            string encrypted = "https" + accepted[4..];
            Check.Equal<string?>(null, StartCheck.JudgeDoors([encrypted], https: true));
            Has(StartCheck.JudgeDoors([encrypted]) ?? "", "exactly one HTTP address");
            Has(StartCheck.JudgeDoors([encrypted, accepted], https: true) ?? "", "exactly one HTTPS address");
        }

        string[][] rows =
        [
            [], ["http://127.0.0.1:1234", "http://127.0.0.1:1235"], ["http://127.0.0.1:1234", "http://0.0.0.0:1235"],
            ["http://0.0.0.0:1234"], ["http://[::]:1234"], ["http://192.0.2.1:1234"], ["http://localhost:1234"],
            ["http://127.0.0.1:0"], ["not an address"], ["http://127.0.0.1:1234/outside"],
        ];

        foreach (string[] row in rows)
        {
            Has(StartCheck.JudgeDoors(row) ?? "", "exactly one HTTP address on a loopback IP");
        }
        return Task.CompletedTask;
    }

    [Test]
    private static async Task The_real_front_checks_before_binding_and_ignores_environment_name(CancellationToken cancellationToken)
    {
        using Folder folder = new();
        using TcpListener occupied = new(IPAddress.Loopback, 0);
        occupied.Start();
        int port = ((IPEndPoint)occupied.LocalEndpoint).Port;
        StartOrder order = folder.Order("") with { Site = WebSite.Usual with { Port = port } };
        string file = Path.Combine(folder.Path, "web.settings");
        string damaged = Path.Combine(folder.Path, "damaged");
        string shared = Directory.CreateDirectory(Path.Combine(folder.Path, "shared")).FullName;
        Directory.CreateDirectory(damaged);
        await File.WriteAllTextAsync(Path.Combine(damaged, "security.log"), "{}\n", cancellationToken);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(shared, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead);
            File.SetUnixFileMode(damaged, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.SetUnixFileMode(Path.Combine(damaged, "security.log"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        (string Text, string? Variable, string Reason)[] rows =
        [
            ("copiez = 1", null, "Did you mean copies?"),
            ("copies = 0", null, "from 1 to 64"),
            ("copies = 1\ncopies = 2", null, "appears more than once"),
            ("copies = 1", "ASPNETCORE_URLS", "The environment variable ASPNETCORE_URLS must be unset."),
            ("copies = 1", "DOTNET_URLS", "The environment variable DOTNET_URLS must be unset."),
            ("copies = 1", "AGNIWEB_HTTPS_FOLDER", "localhost.pem"),
            ("copies = 1", "AGNIWEB_ORIGIN_PORT", "origin port requires HTTPS accounts"),
            ("urls = http://0.0.0.0:5555", null, "The setting urls is unknown."),
            ("# " + new string('x', 1024 * 1024), null, "65536 UTF-8 bytes"),
            ("copies = \0", null, "copies must be"),
            ("copies = ٢", null, "copies must be"),
            ("copies = 99999999999999999999", null, "copies must be"),
            ("log_folder = damaged", null, "damaged"),
            OperatingSystem.IsWindows() ? ("log_folder = damaged", null, "damaged") : ("log_folder = shared", null, "chmod 700"),
        ];

        foreach ((string written, string? variable, string reason) in rows)
        {
            await File.WriteAllTextAsync(file, written, cancellationToken);
            using Process front = Start(folder, variable);
            try
            {
                await SendOrderAsync(front, order, cancellationToken);
                string errors = await front.StandardError.ReadToEndAsync(cancellationToken);
                string output = await front.StandardOutput.ReadToEndAsync(cancellationToken);
                await front.WaitForExitAsync(cancellationToken);
                Check.Equal(1, front.ExitCode);
                Has(errors, reason);
                Check.Equal(false, errors.Contains("in use", StringComparison.Ordinal));
                Check.Equal(false, errors.Contains("0.0.0.0", StringComparison.Ordinal));
                Check.Equal("", output);
            }
            finally
            {
                await EndAsync(front);
            }
        }

        await File.WriteAllTextAsync(file, "copies = 1\r\nlog_folder = private/nested\r\n", cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(folder.Path, "appsettings.Development.json"), """{"Kestrel":{"Endpoints":{"Other":{"Url":"http://127.0.0.1:0"}}}}""", cancellationToken);
        string tls = Path.Combine(folder.Path, "certificates");
        byte[] expected = await CertificateTests.WriteLocalhostAsync(tls, cancellationToken);
        foreach ((string scheme, string? certificates) in new[] { ("http", (string?)null), ("https", tls) })
        {
            using Process healthy = Start(folder, null, certificates);
            try
            {
                await SendOrderAsync(healthy, order with { Site = order.Site with { Port = 0 } }, cancellationToken);
                Check.Equal("Your website is running. Only this computer can open it.", await healthy.StandardOutput.ReadLineAsync(cancellationToken));
                string open = await healthy.StandardOutput.ReadLineAsync(cancellationToken) ?? "";
                Has(open, $"  GET    {scheme}://localhost:");
                Has(open, "/hello   everybody");
                using SocketsHttpHandler handler = Loopback.Handler();
                handler.UseProxy = false;
                handler.AllowAutoRedirect = false;
                handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                    (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == SslPolicyErrors.None
                    && certificate is X509Certificate2 peer && peer.RawDataMemory.Span.SequenceEqual(expected);
                using HttpClient client = new(handler);
                Uri address = new(open.Split(' ').First(word => word.StartsWith(scheme + ":", StringComparison.Ordinal)));
                string body = await client.GetStringAsync(new Uri(address, "/hello"), cancellationToken);
                Check.Equal("""{"greeting":"hello"}""", body);
                string logs = Path.Combine(folder.Path, "private", "nested");
                Check.True(File.Exists(Path.Combine(logs, "security.log")), "The custom log folder was not used.");
                if (certificates is not null)
                {
                    LiveFolder live = new(logs);
                    await RunningSite.WaitAsync(() => live.ReadState() is { Stopped: false, LastSuccessfulCheck: not null },
                        10, "a successful HTTPS health check", cancellationToken);
                }
            }
            finally
            {
                await EndAsync(healthy);
            }
        }
    }

    private static (Settings Settings, IReadOnlyList<string> Problems) Judge(Folder folder, string written) =>
        StartCheck.Check(folder.Order(written), EmptyEnvironment, long.MaxValue);

    private static void Has(string text, string expected) =>
        Check.True(text.Contains(expected, StringComparison.Ordinal), $"Expected '{expected}' in '{text}'.");

    private static Process Start(Folder folder, string? variable, string? certificates = null)
    {
        ProcessStartInfo start = new(ProcessRun.DotnetPath())
        {
            WorkingDirectory = folder.Path,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "agniweb-front.dll"));
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        start.Environment.Remove("AGNIWEB_HTTPS_FOLDER");
        start.Environment.Remove("AGNIWEB_ORIGIN_PORT");
        if (certificates is not null)
        {
            start.Environment["AGNIWEB_HTTPS_FOLDER"] = certificates;
        }

        if (variable is not null)
        {
            start.Environment[variable] = "http://0.0.0.0:5555";
        }

        return Process.Start(start) ?? throw new InvalidOperationException("The front program did not start.");
    }

    private static Task SendOrderAsync(Process front, StartOrder order, CancellationToken cancellationToken) =>
        Frame.WriteAsync(front.StandardInput.BaseStream, JsonSerializer.SerializeToUtf8Bytes(order, WireJson.Default.StartOrder), cancellationToken);

    private static async Task EndAsync(Process front)
    {
        front.StandardInput.Close();
        using CancellationTokenSource time = new(TimeSpan.FromSeconds(5));
        try
        {
            await front.WaitForExitAsync(time.Token);
        }
        catch (OperationCanceledException)
        {
            front.Kill(entireProcessTree: true);
            await front.WaitForExitAsync(CancellationToken.None);
        }
    }

    private sealed class Folder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("agni-start-").FullName;

        public StartOrder Order(string written) =>
            new(WebSite.Usual, written, Path, ProcessRun.DotnetPath(), [typeof(StartTests).Assembly.Location, "--copy"]);

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
