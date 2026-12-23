using System;
using System.Collections.Generic;
using System.ComponentModel.Design;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EnvDTE;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Threading;
using Task = System.Threading.Tasks.Task;

namespace Agni.VisualStudio;

internal static class Commands
{
    private const string Caption = "Agni";

    private static readonly TimeSpan SavePause = TimeSpan.FromMilliseconds(400);

    public static async Task InitializeAsync(AgniPackage package)
    {
        await package.JoinableTaskFactory.SwitchToMainThreadAsync(package.DisposalToken);
        var menu = await package.GetServiceAsync(typeof(IMenuCommandService)) as OleMenuCommandService
            ?? throw new InvalidOperationException("The menu service is not available.");
        await package.JoinableTaskFactory.SwitchToMainThreadAsync(package.DisposalToken);
        Add(package, menu, PackageIds.Run, PackageIds.EditorRun, () => InConsoleAsync(package, "run"));
        Add(package, menu, PackageIds.Test, PackageIds.EditorTest, () => InConsoleAsync(package, "test"));
        Add(package, menu, PackageIds.Verify, PackageIds.EditorVerify, () => VerifyAsync(package));
        menu.AddCommand(new OleMenuCommand((_, _) => Start(package, () => RestartAsync(package)), new CommandID(PackageIds.Commands, PackageIds.Restart)));
    }

    private static void Add(AgniPackage package, OleMenuCommandService menu, int id, int editorId, Func<Task> action)
    {
        menu.AddCommand(new OleMenuCommand((_, _) => Start(package, action), new CommandID(PackageIds.Commands, id)));
        var inEditor = new OleMenuCommand((_, _) => Start(package, action), new CommandID(PackageIds.Commands, editorId));
        inEditor.BeforeQueryStatus += (_, _) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            inEditor.Visible = ActiveFile() is not null;
        };
        menu.AddCommand(inEditor);
    }

    private static void Start(AgniPackage package, Func<Task> action) => package.JoinableTaskFactory.RunAsync(async () =>
    {
        try
        {
            await Task.Yield();
            await action();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            await OutputPane.WriteAsync(exception.GetType().Name + ": " + exception.Message);
            await package.JoinableTaskFactory.SwitchToMainThreadAsync();
            Tell(package, exception.Message, OLEMSGICON.OLEMSGICON_WARNING);
        }
    }).FileAndForget("Agni/Command");

    private static async Task InConsoleAsync(AgniPackage package, string command)
    {
        if (await SavedFileAsync(package) is not { } file)
        {
            return;
        }

        string dotnet = await AgniSettings.DotnetPathAsync();
        try
        {
            using System.Diagnostics.Process console = System.Diagnostics.Process.Start(ConsoleRun.Start(dotnet, ServerFiles.Agni, command, file.Path, pause: true));
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            throw new InvalidOperationException("The console window could not be opened: " + exception.Message, exception);
        }
    }

    private static async Task VerifyAsync(AgniPackage package)
    {
        if (await SavedFileAsync(package) is not { } file)
        {
            return;
        }

        AgniLanguageClient client = await ClientAsync(package);
        if (!client.IsRunning)
        {
            Tell(package, "The Agni language server is not running. Choose Tools > Agni > Restart Language Server.", OLEMSGICON.OLEMSGICON_WARNING);
            return;
        }

        if (file.WasUnsaved)
        {
            await Task.Delay(SavePause, package.DisposalToken);
        }

        var dialogs = await package.GetServiceAsync(typeof(SVsThreadedWaitDialogFactory)) as IVsThreadedWaitDialogFactory
            ?? throw new InvalidOperationException("The progress window is not available.");
        VerifyAnswer? answer;
        using (ThreadedWaitDialogHelper.Session waiting = dialogs.StartWaitDialog(
            Caption, new ThreadedWaitDialogProgressData("Verifying the promises in " + Path.GetFileName(file.Path), isCancelable: true), TimeSpan.FromMilliseconds(500)))
        {
            answer = await client.RequestAsync<VerifyAnswer>("agni/verify", new { textDocument = new { uri = FileUri.Of(file.Path) } }, waiting.UserCancellationToken);
        }

        await package.JoinableTaskFactory.SwitchToMainThreadAsync();
        if (answer?.summary is not { } summary)
        {
            Tell(package, "The language server gave no answer. Try again.", OLEMSGICON.OLEMSGICON_WARNING);
            return;
        }

        bool good = answer.ok && answer.errors == 0;
        Tell(package, good && answer.allProved ? "Everything is proved.\n\n" + summary : answer.errors + answer.broken > 0 ? summary + "\n\nThe details are in the Error List." : summary,
            good ? OLEMSGICON.OLEMSGICON_INFO : OLEMSGICON.OLEMSGICON_WARNING);
    }

    private static async Task RestartAsync(AgniPackage package)
    {
        AgniLanguageClient client = await ClientAsync(package);
        if (!await client.RestartAsync())
        {
            Tell(package, "Open an .agni file first. The language server starts with it.", OLEMSGICON.OLEMSGICON_INFO);
        }
    }

    private static async Task<AgniLanguageClient> ClientAsync(AgniPackage package)
    {
        var components = await package.GetServiceAsync(typeof(SComponentModel)) as IComponentModel
            ?? throw new InvalidOperationException("Visual Studio's component service is not available.");
        await package.JoinableTaskFactory.SwitchToMainThreadAsync();
        return components.GetService<AgniLanguageClient>();
    }

    private static async Task<AgniFile?> SavedFileAsync(AgniPackage package)
    {
        await package.JoinableTaskFactory.SwitchToMainThreadAsync();
        if (ActiveFile() is not { } path)
        {
            Tell(package, "Open an .agni file first.", OLEMSGICON.OLEMSGICON_INFO);
            return null;
        }

        bool unsaved = false;
        foreach (Document open in OpenFilesIn(Path.GetDirectoryName(path)!))
        {
            if (!open.Saved)
            {
                unsaved = true;
                if (open.Save() != vsSaveStatus.vsSaveSucceeded)
                {
                    Tell(package, open.Name + " could not be saved.", OLEMSGICON.OLEMSGICON_WARNING);
                    return null;
                }
            }
        }

        return new AgniFile(path, unsaved);
    }

    private static List<Document> OpenFilesIn(string folder)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var found = new List<Document>();
        if (Package.GetGlobalService(typeof(DTE)) is DTE studio)
        {
            foreach (Document open in studio.Documents)
            {
                if (PathOf(open) is { } path && string.Equals(Path.GetDirectoryName(path), folder, StringComparison.OrdinalIgnoreCase))
                {
                    found.Add(open);
                }
            }
        }

        return found;
    }

    private static string? ActiveFile()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            return PathOf((Package.GetGlobalService(typeof(DTE)) as DTE)?.ActiveDocument);
        }
        catch (Exception exception) when (exception is ArgumentException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    private static string? PathOf(Document? document)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            string? path = document?.FullName;
            return path is not null && IsAgni(path) ? path : null;
        }
        catch (Exception exception) when (exception is ArgumentException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    private static bool IsAgni(string? path) => path is not null && path.EndsWith(AgniContent.Extension, StringComparison.OrdinalIgnoreCase) && Path.IsPathRooted(path);

    private static void Tell(AgniPackage package, string message, OLEMSGICON icon) =>
        VsShellUtilities.ShowMessageBox(package, message, Caption, icon, OLEMSGBUTTON.OLEMSGBUTTON_OK, OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);

    private sealed class AgniFile(string path, bool wasUnsaved)
    {
        public string Path { get; } = path;

        public bool WasUnsaved { get; } = wasUnsaved;
    }
}
