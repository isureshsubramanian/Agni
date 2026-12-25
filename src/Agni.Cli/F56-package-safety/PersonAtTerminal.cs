namespace Agni.Cli;

internal static class PersonAtTerminal
{
    internal static AsyncLocal<TextReader?> GivenInProcess { get; } = new();

    public static TextReader? Open() =>
        GivenInProcess.Value ?? (Console.IsInputRedirected || Console.IsErrorRedirected ? null : Console.In);

    public static async Task<string?> AskAsync(string prompt, TextReader terminal, TextWriter display, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(terminal);
        ArgumentNullException.ThrowIfNull(display);
        await display.WriteLineAsync(prompt.AsMemory(), cancellationToken).ConfigureAwait(false);
        await display.FlushAsync(cancellationToken).ConfigureAwait(false);
        return (await Task.Run(async () => await terminal.ReadLineAsync(cancellationToken).ConfigureAwait(false), cancellationToken)
            .WaitAsync(cancellationToken).ConfigureAwait(false))?.Trim();
    }
}
