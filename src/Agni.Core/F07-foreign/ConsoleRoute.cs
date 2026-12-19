using System.Text;

namespace Agni.Core;

internal sealed class ConsoleRoute : TextWriter
{
    private static readonly Lock Gate = new();

    [ThreadStatic]
    private static TextWriter? t_target;

    private static TextWriter? s_installed;

    private readonly TextWriter _fallback;

    private ConsoleRoute(TextWriter fallback)
        : base(fallback.FormatProvider)
    {
        _fallback = fallback;
        CoreNewLine = ['\n'];
    }

    public override Encoding Encoding => _fallback.Encoding;

    private TextWriter Current => t_target ?? _fallback;

    public static TextWriter? Enter(TextWriter target)
    {
        lock (Gate)
        {
            if (s_installed is null || !ReferenceEquals(Console.Out, s_installed))
            {
                Console.SetOut(new ConsoleRoute(Console.Out));
                s_installed = Console.Out;
            }
        }

        TextWriter? previous = t_target;
        t_target = target;
        return previous;
    }

    public static void Leave(TextWriter? previous) => t_target = previous;

    public override void Write(char value) => Current.Write(value);

    public override void Write(string? value) => Current.Write(value);

    public override void Write(char[] buffer, int index, int count) => Current.Write(buffer, index, count);

    public override void Write(ReadOnlySpan<char> buffer) => Current.Write(buffer);

    public override void WriteLine() => Current.Write(CoreNewLine);

    public override void WriteLine(string? value)
    {
        TextWriter current = Current;
        current.Write(value);
        current.Write(CoreNewLine);
    }

    public override void Flush() => Current.Flush();
}
