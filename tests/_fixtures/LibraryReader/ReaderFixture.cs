using System.Diagnostics.CodeAnalysis;

namespace Agni.LibraryReaderFixture;

public sealed class ReaderFixture<T> where T : class?
{
    private string _text;

    public ReaderFixture(string? text)
    {
        _text = text ?? string.Empty;
    }

    private ReaderFixture() : this(null)
    {
    }

    public event TextTransform<T>? Changed;

    public const string? Original = null;

    [AllowNull]
    public string Text
    {
        get => _text;
        set => _text = value ?? string.Empty;
    }

    public string ReadOnly { get; private set; } = string.Empty;

    public string? WriteOnly
    {
        private get => Original;
        set => _text = value ?? string.Empty;
    }

    public string? this[int index] => index == 0 ? _text : null;

    public string? Transform(T input) => Changed?.Invoke(input);

    public TResult Convert<TResult>(T input, Func<T, string, TResult> convert) where TResult : class =>
        convert(input, _text);

    public (string? First, string Second)[] Snapshot() => [(null, _text)];

    public static class Nested
    {
    }
}

public delegate string? TextTransform<in T>(T input) where T : class?;
