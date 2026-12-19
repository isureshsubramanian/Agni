using System.Text;

namespace Agni.Runtime;

public static class ProgramOutput
{
    public const string LineEnd = "\n";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public static void UseUtf8()
    {
        Console.SetOut(Open(WindowsConsole.StandardOutput, Console.OpenStandardOutput));
        Console.SetError(Open(WindowsConsole.StandardError, Console.OpenStandardError));
    }

    public static void Print(string text)
    {
        Console.Out.Write(string.Concat(text, LineEnd));
    }

    private static TextWriter Open(int standardHandle, Func<Stream> openStream)
    {
        TextWriter writer = WindowsConsole.TryOpen(standardHandle, out TextWriter? console)
            ? console
            : new StreamWriter(openStream(), Utf8) { AutoFlush = true };
        writer.NewLine = LineEnd;
        return writer;
    }
}
