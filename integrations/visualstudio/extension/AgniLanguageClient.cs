using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.LanguageServer.Client;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Threading;
using Microsoft.VisualStudio.Utilities;
using Newtonsoft.Json.Linq;
using StreamJsonRpc;
using Task = System.Threading.Tasks.Task;

namespace Agni.VisualStudio;

[Export(typeof(ILanguageClient))]
[Export(typeof(AgniLanguageClient))]
[ContentType(AgniContent.Name)]
[RunOnContext(RunningContext.RunOnHost)]
internal sealed class AgniLanguageClient : ILanguageClient, ILanguageClientCustomMessage2
{
    private readonly ServerMessages _messages;

    private JsonRpc? _rpc;

    private bool _loaded;

    private int _restarting;

    private int _failureShown;

    public AgniLanguageClient()
    {
        _messages = new ServerMessages(this);
    }

    public event AsyncEventHandler<EventArgs>? StartAsync;

    public event AsyncEventHandler<EventArgs>? StopAsync;

    public event EventHandler? VerdictsChanged;

    public string Name => "Agni";

    public IEnumerable<string>? ConfigurationSections => null;

    public object? InitializationOptions => null;

    public IEnumerable<string> FilesToWatch { get; } = [Anywhere("*" + AgniContent.Extension), Anywhere("agni.toml"), Anywhere("agni.database.json")];

    public bool ShowNotificationOnInitializeFailed => false;

    public object MiddleLayer => _messages;

    public object? CustomMessageTarget => null;

    public async Task<Connection?> ActivateAsync(CancellationToken token)
    {
        string dotnet = await AgniSettings.DotnetPathAsync();
        await TaskScheduler.Default;
        var start = new ProcessStartInfo(dotnet, "\"" + ServerFiles.LanguageServer + "\"")
        {
            WorkingDirectory = Path.GetDirectoryName(ServerFiles.LanguageServer)!,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.EnvironmentVariables["DOTNET_NOLOGO"] = "1";
        try
        {
            Process server = Process.Start(start);
            server.ErrorDataReceived += (_, line) =>
            {
                if (!string.IsNullOrEmpty(line.Data))
                {
                    OutputPane.WriteAsync(line.Data).FileAndForget("Agni/Output");
                }
            };
            server.BeginErrorReadLine();
            return new Connection(server.StandardOutput.BaseStream, server.StandardInput.BaseStream);
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or IOException)
        {
            ShowStartFailureAsync(dotnet, exception.Message).FileAndForget("Agni/Start");
            return null;
        }
    }

    public async Task OnLoadedAsync()
    {
        _loaded = true;
        if (StartAsync is { } start)
        {
            await start.InvokeAsync(this, EventArgs.Empty);
        }
    }

    public Task OnServerInitializedAsync()
    {
        TellVerdictsChanged();
        return Task.CompletedTask;
    }

    public async Task<InitializationFailureContext?> OnServerInitializeFailedAsync(ILanguageClientInitializationInfo initializationState)
    {
        _rpc = null;
        string reason = initializationState.InitializationException?.Message ?? "The language server gave no answer.";
        ShowStartFailureAsync(await AgniSettings.DotnetPathAsync(), reason).FileAndForget("Agni/Start");
        return null;
    }

    public Task AttachForCustomMessageAsync(JsonRpc rpc)
    {
        _rpc = rpc;
        rpc.Disconnected += (_, _) =>
        {
            if (ReferenceEquals(_rpc, rpc))
            {
                _rpc = null;
                TellVerdictsChanged();
            }
        };
        return Task.CompletedTask;
    }

    public async Task<bool> RestartAsync()
    {
        if (!_loaded || StartAsync is not { } start)
        {
            return false;
        }

        if (Interlocked.Exchange(ref _restarting, 1) == 1)
        {
            return true;
        }

        try
        {
            if (_rpc is not null && StopAsync is { } stop)
            {
                await stop.InvokeAsync(this, EventArgs.Empty);
            }

            _rpc = null;
            Volatile.Write(ref _failureShown, 0);
            await start.InvokeAsync(this, EventArgs.Empty);
            return true;
        }
        finally
        {
            Volatile.Write(ref _restarting, 0);
        }
    }

    public async Task<T?> RequestAsync<T>(string method, object parameters, CancellationToken cancellationToken)
        where T : class
    {
        return _rpc is { } rpc ? await rpc.InvokeWithParameterObjectAsync<T?>(method, parameters, cancellationToken) : null;
    }

    public bool IsRunning => _rpc is not null;

    private static string Anywhere(string file) => string.Join("/", "**", file);

    private async Task ShowStartFailureAsync(string dotnet, string reason)
    {
        await OutputPane.WriteAsync(reason);
        if (Interlocked.Exchange(ref _failureShown, 1) == 1)
        {
            return;
        }

        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        VsShellUtilities.ShowMessageBox(
            ServiceProvider.GlobalProvider,
            "Agni could not start with '" + dotnet + "'.\n\nAgni needs .NET 11 or later. Install it, or set its path in Tools > Options > Agni. Then choose Tools > Agni > Restart Language Server.",
            Name,
            OLEMSGICON.OLEMSGICON_WARNING,
            OLEMSGBUTTON.OLEMSGBUTTON_OK,
            OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
    }

    private void TellVerdictsChanged() => VerdictsChanged?.Invoke(this, EventArgs.Empty);

    private sealed class ServerMessages(AgniLanguageClient client) : ILanguageClientMiddleLayer2<JToken>
    {
        private const string Mistakes = "textDocument/publishDiagnostics";

        private const string Hints = "textDocument/inlayHint";

        public bool CanHandle(string methodName) => methodName is Mistakes or Hints;

        public async Task HandleNotificationAsync(string methodName, JToken methodParam, Func<JToken, Task> sendNotification)
        {
            await sendNotification(methodParam);
            if (methodName == Mistakes)
            {
                client.TellVerdictsChanged();
            }
        }

        public Task<JToken?> HandleRequestAsync(string methodName, JToken methodParam, Func<JToken, Task<JToken?>> sendRequest) =>
            methodName == Hints ? Task.FromResult<JToken?>(null) : sendRequest(methodParam);
    }
}
