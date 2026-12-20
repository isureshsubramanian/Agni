using Agni.Runtime;

namespace Agni.Core;

public static class CoreText
{
    public const int SmallestPlainExponent = AgniText.SmallestPlainExponent;

    public const int LargestPlainExponent = AgniText.LargestPlainExponent;

    public static string OfInt(long value) => AgniText.OfInt(value);

    public static string OfBool(bool value) => AgniText.OfBool(value);

    public static string OfByte(byte value) => AgniText.OfByte(value);

    public static string OfFloat(double value) => AgniText.OfFloat(value);

    public static string Of(object value, CoreType type)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(type);
        return type.Kind switch
        {
            CoreTypeKind.IntType => AgniText.OfInt((long)value),
            CoreTypeKind.FloatType => AgniText.OfFloat((double)value),
            CoreTypeKind.Bool => AgniText.OfBool((bool)value),
            CoreTypeKind.Byte => AgniText.OfByte((byte)value),
            CoreTypeKind.Text => (string)value,
            _ => throw new ArgumentException($"A {type} value cannot be turned into text.", nameof(type)),
        };
    }
}
