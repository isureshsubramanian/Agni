using System;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace Agni.VisualStudio;

internal static class OutputPane
{
    private static readonly Guid Id = new("0f2a7f0e-6a55-4c1b-8d0b-5c8f5d7c4a11");

    private static IVsOutputWindowPane? _pane;

    public static async System.Threading.Tasks.Task WriteAsync(string message)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        if (_pane is null && await AsyncServiceProvider.GlobalProvider.GetServiceAsync(typeof(SVsOutputWindow)) is IVsOutputWindow window)
        {
            Guid id = Id;
            if (ErrorHandler.Failed(window.GetPane(ref id, out _pane)) || _pane is null)
            {
                window.CreatePane(ref id, "Agni", 1, 0);
                window.GetPane(ref id, out _pane);
            }
        }

        _pane?.OutputStringThreadSafe(DateTime.Now.ToString("HH:mm:ss ", System.Globalization.CultureInfo.InvariantCulture) + message + Environment.NewLine);
    }
}
