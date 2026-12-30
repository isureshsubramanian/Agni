using System.Text;
using Agni.Observability;

namespace Agni.Runtime;

public static class ProgramOutput
{
    public const string LineEnd = "\n";

    public const int ClosedExitCode = 141;

    private static StandardOutput? standard;

    private static TextWriter? standardWriter;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public static void UseUtf8()
    {
        ProgramStop.OwnProgram();
        Console.SetOut(Open(WindowsConsole.StandardOutput, static () => StandardOutput.WasOpenAtStart(1) ? standard = new StandardOutput(Console.OpenStandardOutput()) : Stream.Null));
        standardWriter = Console.Out;
        Console.SetError(Open(WindowsConsole.StandardError, static () => StandardOutput.WasOpenAtStart(2) ? Console.OpenStandardError() : Stream.Null));
    }

    public static void Print(string text)
    {
        using (var measurement = Signals.ConsoleWrite?.Begin())
        {
            Console.Out.Write(string.Concat(text, LineEnd));
            if (!IsClosed(Console.Out))
            {
                measurement?.Finish();
                return;
            }
        }

        Environment.Exit(ClosedExitCode);
    }

    public static bool IsStandard(TextWriter writer) => standard is not null && ReferenceEquals(writer, standardWriter);

    public static bool IsClosed(TextWriter writer) => standard is { IsClosed: true } && ReferenceEquals(writer, standardWriter);

    private static TextWriter Open(int standardHandle, Func<Stream> openStream)
    {
        TextWriter writer = WindowsConsole.TryOpen(standardHandle, out TextWriter? console)
            ? console
            : new StreamWriter(openStream(), Utf8) { AutoFlush = true };
        writer.NewLine = LineEnd;
        return writer;
    }
}
