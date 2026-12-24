using System.Text;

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
        Console.SetOut(Open(WindowsConsole.StandardOutput, static () => standard = new StandardOutput(Console.OpenStandardOutput())));
        standardWriter = Console.Out;
        Console.SetError(Open(WindowsConsole.StandardError, Console.OpenStandardError));
    }

    public static void Print(string text)
    {
        Console.Out.Write(string.Concat(text, LineEnd));
        if (IsClosed(Console.Out))
        {
            Environment.Exit(ClosedExitCode);
        }
    }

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
