namespace Agni.Core;

public enum CoreOperation
{
    AddInt,
    SubtractInt,
    MultiplyInt,
    DivideInt,
    RemainderInt,
    NegateInt,

    BitAnd,
    BitOr,
    BitXor,
    BitNot,
    ShiftLeft,
    ShiftRight,

    AddFloat,
    SubtractFloat,
    MultiplyFloat,
    DivideFloat,
    RemainderFloat,
    NegateFloat,

    Equal,
    NotEqual,
    Less,
    LessEqual,
    Greater,
    GreaterEqual,

    Not,

    IntToFloat,
    RoundToInt,
    ByteToInt,

    TextOf,
    Concat,

    Print,

    QuoteText,

    ListMake,
    ListLength,
    ListGet,
    ListSlice,
    ListPush,

    MapMake,
    MapLength,
    MapGet,
    MapSet,
    MapContains,
}

public static class CoreOperations
{
    public static bool CanStop(CoreOperation operation) => operation is
        CoreOperation.AddInt or CoreOperation.SubtractInt or CoreOperation.MultiplyInt
        or CoreOperation.DivideInt or CoreOperation.RemainderInt or CoreOperation.NegateInt
        or CoreOperation.RoundToInt or CoreOperation.ListGet or CoreOperation.ListSlice;

    public static bool HasEffect(CoreOperation operation) => operation == CoreOperation.Print;

    public static int ArgumentCount(CoreOperation operation) => operation switch
    {
        CoreOperation.NegateInt or CoreOperation.BitNot or CoreOperation.NegateFloat or CoreOperation.Not
            or CoreOperation.IntToFloat or CoreOperation.RoundToInt or CoreOperation.ByteToInt or CoreOperation.TextOf or CoreOperation.Print
            or CoreOperation.QuoteText or CoreOperation.ListLength or CoreOperation.MapLength => 1,
        CoreOperation.Concat or CoreOperation.ListMake or CoreOperation.MapMake => -1,
        CoreOperation.ListSlice or CoreOperation.MapSet => 3,
        _ => 2,
    };

    public static string Symbol(CoreOperation operation) => operation switch
    {
        CoreOperation.AddInt or CoreOperation.AddFloat => "+",
        CoreOperation.SubtractInt or CoreOperation.SubtractFloat or CoreOperation.NegateInt or CoreOperation.NegateFloat => "-",
        CoreOperation.MultiplyInt or CoreOperation.MultiplyFloat => "*",
        CoreOperation.DivideInt or CoreOperation.DivideFloat => "/",
        CoreOperation.RemainderInt or CoreOperation.RemainderFloat => "%",
        CoreOperation.BitAnd => "&",
        CoreOperation.BitOr => "|",
        CoreOperation.BitXor => "^",
        CoreOperation.BitNot => "~",
        CoreOperation.ShiftLeft => "<<",
        CoreOperation.ShiftRight => ">>",
        CoreOperation.Equal => "==",
        CoreOperation.NotEqual => "!=",
        CoreOperation.Less => "<",
        CoreOperation.LessEqual => "<=",
        CoreOperation.Greater => ">",
        CoreOperation.GreaterEqual => ">=",
        CoreOperation.Not => "not",
        _ => operation.ToString(),
    };
}
