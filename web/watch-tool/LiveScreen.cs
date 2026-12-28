using System.Text;
using AgniWatch.Reader;

namespace AgniWatch.Tool;

internal static class LiveScreen
{
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(2);

    public static async Task ShowAsync(LogReader reader, CancellationToken cancellationToken)
    {
        Console.Clear();
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                string text = reader.Now().ToText() + "\nCtrl+C ends this view. The website goes on.";
                Console.SetCursorPosition(0, 0);
                await Console.Out.WriteAsync(Page(text, Console.WindowWidth, Console.WindowHeight).AsMemory(), CancellationToken.None).ConfigureAwait(false);
                await Task.Delay(Pause, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        finally
        {
            await Console.Out.WriteLineAsync("".AsMemory(), CancellationToken.None).ConfigureAwait(false);
        }
    }

    internal static string Page(string text, int width, int height)
    {
        int wide = Math.Max(20, width - 1), high = Math.Max(5, height - 1);
        StringBuilder page = new();
        string[] lines = text.Split('\n');
        for (int at = 0; at < high; at++)
        {
            string line = at < lines.Length ? lines[at] : "";
            line = at == high - 1 && lines.Length > high ? "(make the window taller to see the rest)" : line;
            page.Append(line.Length > wide ? line[..wide] : line.PadRight(wide));
            page.Append(at < high - 1 ? "\n" : "");
        }

        return page.ToString();
    }
}
