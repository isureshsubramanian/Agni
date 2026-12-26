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
    SetAdd,
    SetRemove,
    MapValue,

    MapMake,
    MapLength,
    MapGet,
    MapSet,
    MapContains,
    MapKeys,

    ListTryGet,
    ListSet,

    SetMake,
    SetLength,
    SetContains,
    SetItems,

    CaptureMake,
    CaptureGet,
    CallValue,

    CompareText,

    FirstVisit,
    ListSameItems,
    HashItem,
    CombineItemHashes,

    TextLength,
    TextPart,
    TextAt,
    TextContains,
    TextStartsWith,
    TextEndsWith,
    FloatIsNaN,
    FloatIsFinite,
    SequenceToList,
    ListSort,
    ListIsSorted,
    ListSameItemsGeneric,

    TaskStart,
    DeepShare,

    KeeperMake,
    KeeperGet,
    KeeperSet,
    KeeperEnter,
    KeeperLeave,

    TextTrim,
    TextToUpper,
    TextToLower,
    TextFind,
    TextSplit,
    TextLines,
    TextReplace,
    TextJoin,
    TextToInt,
    TextToFloat,

    WebValueFits,
    WebNow,
    SecretSame,
    WebServe,
    WebLog,

    WebAddressText,
    WebCall,
    WebAnswerKind,
    WebAnswerStatus,
    WebAnswerBody,

    SiteLink,
    FilesKeep,
    FilesRemove,
    FilesRead,

    WebTestServer,
    WebTestVisitor,
    WebTestPretend,
    WebTestSend,
    WebTestStatus,
    WebTestText,
    WebTestHeaders,
    WebTestHeader,
    WebTestProblem,

    SettingsValue,
    SettingsProblem,
    SettingsWhole,
    SettingsReal,
    SettingsBool,
    SettingsByte,
    SettingsCase,

    JsonOpen,
    JsonFailures,
    JsonIsGood,
    JsonFinish,
    JsonReport,
    JsonErrorKind,
    JsonErrorCount,
    JsonErrorPlace,
    JsonErrorMessage,
    JsonIsNull,
    JsonReadInt,
    JsonReadIntText,
    JsonReadFloat,
    JsonReadBool,
    JsonReadByte,
    JsonReadText,
    JsonBeginList,
    JsonNextItem,
    JsonBeginMap,
    JsonNextEntry,
    JsonEntryKey,
    JsonBeginRecord,
    JsonNextField,
    JsonReadName,
    JsonFindKind,
    JsonStart,
    JsonWritten,
    JsonWrittenText,
    JsonWritePlace,
    JsonWriteMessage,
    JsonWriteInt,
    JsonWriteIntText,
    JsonWriteFloat,
    JsonWriteBool,
    JsonWriteByte,
    JsonWriteText,
    JsonWriteNull,
    JsonOpenList,
    JsonOpenObject,
    JsonItem,
    JsonField,
    JsonEntry,
    JsonClose,
    JsonReadIntWord,
    JsonReadFloatWord,
    JsonReadBoolWord,
}

public static class CoreOperations
{
    public static bool CanStop(CoreOperation operation) => operation is
        CoreOperation.AddInt or CoreOperation.SubtractInt or CoreOperation.MultiplyInt
        or CoreOperation.DivideInt or CoreOperation.RemainderInt or CoreOperation.NegateInt
        or CoreOperation.RoundToInt or CoreOperation.ListGet or CoreOperation.ListSlice or CoreOperation.ListSet or CoreOperation.CallValue
        or CoreOperation.TextPart or CoreOperation.TextAt or CoreOperation.SequenceToList or CoreOperation.TaskStart
        or CoreOperation.TextSplit or CoreOperation.TextReplace or CoreOperation.WebAddressText or CoreOperation.WebCall || CoreFileRoutes.CanStop(operation) || CoreWebTests.HasEffect(operation);

    public static bool HasEffect(CoreOperation operation) => operation is CoreOperation.Print or CoreOperation.CallValue or CoreOperation.FirstVisit
        or CoreOperation.SequenceToList or CoreOperation.TaskStart or CoreOperation.KeeperMake or CoreOperation.KeeperSet
        or CoreOperation.KeeperEnter or CoreOperation.KeeperLeave or CoreOperation.WebNow or CoreOperation.SettingsValue or CoreOperation.WebServe or CoreOperation.WebCall or CoreOperation.WebLog || CoreFileRoutes.HasEffect(operation) || CoreWebTests.HasEffect(operation) || CoreJson.Has(operation);

    public static int ArgumentCount(CoreOperation operation) => operation switch
    {
        >= CoreOperation.JsonOpen => CoreJson.ArgumentCount(operation),
        CoreOperation.WebNow => 0,
        >= CoreOperation.WebAddressText and <= CoreOperation.WebAnswerBody => CoreWebCalls.ArgumentCount(operation),
        >= CoreOperation.SiteLink and <= CoreOperation.FilesRead => CoreFileRoutes.ArgumentCount(operation),
        >= CoreOperation.WebTestServer and <= CoreOperation.WebTestProblem => CoreWebTests.ArgumentCount(operation),
        >= CoreOperation.SettingsValue and <= CoreOperation.SettingsCase => CoreSettings.ArgumentCount(operation),
        CoreOperation.NegateInt or CoreOperation.BitNot or CoreOperation.NegateFloat or CoreOperation.Not
            or CoreOperation.FloatIsNaN or CoreOperation.FloatIsFinite or CoreOperation.SequenceToList or CoreOperation.ListSort or CoreOperation.ListIsSorted
            or CoreOperation.IntToFloat or CoreOperation.RoundToInt or CoreOperation.ByteToInt or CoreOperation.TextOf or CoreOperation.Print
            or CoreOperation.QuoteText or CoreOperation.ListLength or CoreOperation.MapLength or CoreOperation.MapKeys
            or CoreOperation.SetMake or CoreOperation.SetLength or CoreOperation.SetItems or CoreOperation.HashItem or CoreOperation.TextLength
            or CoreOperation.TaskStart or CoreOperation.DeepShare or CoreOperation.TextTrim or CoreOperation.TextToUpper or CoreOperation.TextToLower
            or CoreOperation.TextLines or CoreOperation.TextToInt or CoreOperation.TextToFloat => 1,
        CoreOperation.Concat or CoreOperation.ListMake or CoreOperation.MapMake or CoreOperation.CaptureMake or CoreOperation.CallValue
            or CoreOperation.KeeperMake or CoreOperation.KeeperEnter or CoreOperation.KeeperLeave or CoreOperation.WebServe or CoreOperation.WebLog => -1,
        CoreOperation.ListSlice or CoreOperation.MapSet or CoreOperation.ListSet or CoreOperation.TextAt or CoreOperation.KeeperSet or CoreOperation.TextSplit => 3,
        CoreOperation.TextPart or CoreOperation.TextReplace => 4,
        CoreOperation.ListSameItems => 4,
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
        CoreOperation.RoundToInt => ".round()",
        CoreOperation.TextSplit => ".split()",
        CoreOperation.TextReplace => ".replace()",
        _ => operation.ToString(),
    };
}
