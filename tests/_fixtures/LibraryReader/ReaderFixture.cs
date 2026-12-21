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

public sealed class ObjectFixture(int value)
{
    public int Value { get; set; } = value;

    public async Task<ObjectFixture> NextAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        return new ObjectFixture(Value + 1);
    }

    public ObjectFixture? Find(bool present) => present ? this : null;

    public long Apply(Func<long, long> callback, int offset) => callback(Value + offset);

    public int Fail() => throw new InvalidOperationException(Value.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public T Identity<T>(T input) => Value >= 0 ? input : throw new InvalidOperationException();

    public long GrowItems<T>(T held)
    {
        ArgumentNullException.ThrowIfNull(held);
        Type type = held.GetType();
        object? items = type.GetField("items")?.GetValue(held)
            ?? (type.GetField("_fields", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(held) as object?[])?[0];
        System.Reflection.MethodInfo? add = items?.GetType().GetMethod("Add", [typeof(long)]) ?? items?.GetType().GetMethod("Add", [typeof(object)]);
        if (Value < 0 || add is null)
        {
            return -1;
        }

        object grown = add.Invoke(items, [3L])!;
        object? size = grown.GetType().GetProperty("Length")?.GetValue(grown) ?? grown.GetType().GetProperty("Count")?.GetValue(grown);
        return System.Convert.ToInt64(size, System.Globalization.CultureInfo.InvariantCulture);
    }
}

public record struct CounterFixture(int Value)
{
    public int Advance() => ++Value;
}
