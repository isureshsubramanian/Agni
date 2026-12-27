using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Agni.TestRunner;
using Agni.Tests.Foundation;
using Agni.Tests.Tooling;

namespace Agni.Tests.NugetBuild;

internal static class NetworkSampleTests
{
    [Test]
    private static async Task Network_sample_runs_in_both_engines(CancellationToken cancellationToken)
    {
        string example = Path.Combine(Repo.Root, "skills", "agni", "examples", "network");
        string source = await File.ReadAllTextAsync(Path.Combine(example, "main.agni"), cancellationToken).ConfigureAwait(false);
        string project = await File.ReadAllTextAsync(Path.Combine(example, "agni.toml"), cancellationToken).ConfigureAwait(false);
        string expected = await File.ReadAllTextAsync(Path.Combine(example, "main.out"), cancellationToken).ConfigureAwait(false);
        (string Label, string Status, string Body, TimeSpan Delay, string Output)[] rows =
        [
            ("response", "200 OK", expected.TrimEnd('\r', '\n'), TimeSpan.Zero, expected.ReplaceLineEndings("\n")),
            ("client timeout", "200 OK", "too late", TimeSpan.FromSeconds(10),
                "a .NET method failed in System.Net.Http.HttpClient.GetStringAsync (System.Threading.Tasks.TaskCanceledException)\n"),
        ];

        foreach (var row in rows)
        {
            await TestRows.RunAsync(row.Label, async token =>
            {
                using CliKit kit = CliKit.Open("f34-network");
                using var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                string address = "http:" + new string('/', 2) + "127.0.0.1:";
                string program = source.Replace(address + "8080/", address + port.ToString(CultureInfo.InvariantCulture) + "/", StringComparison.Ordinal);
                Check.True(program != source, "the sample URL was updated to the loopback listener");
                await kit.WriteAsync("agni.toml", project, token).ConfigureAwait(false);
                await kit.WriteAsync("main.agni", program, token).ConfigureAwait(false);
                ProcessResult built = await kit.AgniAsync(token, "build", "main.agni", "--msbuild").ConfigureAwait(false);
                Check.Equal(0, built.ExitCode, built.Output + built.Error);

                string[][] commands =
                [
                    [Agni.Tests.Tooling.Agni.Program, "run", "main.agni"],
                    [Path.Combine(kit.Folder, "bin", "main.dll")],
                ];
                var environment = new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["NO_PROXY"] = "127.0.0.1",
                    ["no_proxy"] = "127.0.0.1",
                };
                foreach (string[] command in commands)
                {
                    using var serving = CancellationTokenSource.CreateLinkedTokenSource(token);
                    var requestReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    Task response = ServeOnceAsync(listener, row.Status, row.Body, row.Delay, requestReceived, serving.Token);
                    try
                    {
                        ProcessResult result = await ProcessRun.RunAsync(ProcessRun.DotnetPath(), command, kit.Folder, environment, token).ConfigureAwait(false);
                        Check.Equal(0, result.ExitCode, result.Error);
                        Check.Equal(row.Output, result.Output.ReplaceLineEndings("\n"));
                        if (row.Delay == TimeSpan.Zero)
                        {
                            await response.ConfigureAwait(false);
                        }
                        else
                        {
                            Check.True(requestReceived.Task.IsCompletedSuccessfully, "the loopback server received the request before the client timed out");
                        }
                    }
                    finally
                    {
                        await serving.CancelAsync().ConfigureAwait(false);
                        try
                        {
                            await response.ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (serving.IsCancellationRequested)
                        {
                        }
                    }
                }
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task ServeOnceAsync(TcpListener listener, string status, string body, TimeSpan delay, TaskCompletionSource requestReceived, CancellationToken cancellationToken)
    {
        using TcpClient client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
        await using NetworkStream stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        string? request = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
        Check.Equal("GET / HTTP/1.1", request);
        string? header;
        do
        {
            header = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
        }
        while (!string.IsNullOrEmpty(header));
        Check.Equal("", header, "the HTTP request headers were terminated");
        requestReceived.SetResult();
        await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        byte[] content = Encoding.UTF8.GetBytes(body);
        byte[] headers = Encoding.ASCII.GetBytes(FormattableString.Invariant(
            $"HTTP/1.1 {status}\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {content.Length}\r\nConnection: close\r\n\r\n"));
        await stream.WriteAsync(headers, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(content, cancellationToken).ConfigureAwait(false);
    }
}
