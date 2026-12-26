namespace Agni.Runtime;

public enum StopKind
{
    Overflow = 0,

    DivisionByZero = 1,

    IndexOutOfRange = 2,

    AbsentValue = 3,

    DecimalDoesNotFit = 4,

    AssertFailed = 5,

    ShiftOutOfRange = 6,

    ExitCodeOutOfRange = 7,

    ForeignFailed = 8,

    ForeignGaveAbsent = 9,

    ForeignNumberTooBig = 10,

    UnwrappedFailure = 11,

    TextIndexOutOfRange = 12,

    ValueContainsItself = 13,

    ValueTooDeep = 14,

    NotText = 15,

    CallsTooDeep = 16,

    TooLarge = 17,

    EmptyTextToFind = 18,

    DotNetTooOld = 19,

    RequiresBroken = 20,

    EnsuresBroken = 21,

    InvariantBroken = 22,

    PromiseBitsLost = 23,

    RangeRuleBroken = 30,

    SettingsWrong = 31,

    ServerNotStarted = 32,

    AskerMissing = 33,

    WebCallRefused = 34,

    WebTestStopped = 35,
}
