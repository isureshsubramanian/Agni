using AgniWeb.Front;

namespace AgniWeb.Tests.Data;

internal sealed class ExampleClock : TimeProvider
{
    internal long Seconds { get; set; }

    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddSeconds(Seconds);

    public override long TimestampFrequency => 1;
    public override long GetTimestamp() => Seconds;
}

internal static class FilesRows
{
    internal static readonly (long Stored, long Requested, long Limit, long Actual, long? Released)[] All =
    [
        (0L, 0L, 0L, 0L, 0L),
        (0L, 0L, 100L, 0L, 0L),
        (0L, 100L, 100L, 100L, 0L),
        (0L, 100L, 100L, 0L, 100L),
        (0L, 100L, 100L, 40L, 60L),
        (40L, 60L, 100L, 60L, 0L),
        (40L, 60L, 100L, 59L, 1L),
        (40L, 59L, 100L, 59L, 0L),
        (100L, 0L, 100L, 0L, 0L),
        (99L, 1L, 100L, 1L, 0L),
        (1_048_576L, 4_096L, 2_097_152L, 1_024L, 3_072L),

        (0L, 1L, 0L, 0L, null),
        (0L, 101L, 100L, 100L, null),
        (40L, 61L, 100L, 61L, null),
        (40L, 61L, 100L, 0L, null),
        (100L, 1L, 100L, 1L, null),
        (101L, 0L, 100L, 0L, null),

        (0L, 0L, 100L, 1L, null),
        (40L, 60L, 100L, 61L, null),
        (0L, 10L, 100L, 11L, null),
        (0L, 10L, 100L, long.MaxValue, null),

        (0L, long.MaxValue, long.MaxValue, long.MaxValue, 0L),
        (0L, long.MaxValue, long.MaxValue, 0L, long.MaxValue),
        (0L, long.MaxValue, long.MaxValue, long.MaxValue - 1L, 1L),
        (long.MaxValue, 0L, long.MaxValue, 0L, 0L),
        (long.MaxValue - 1L, 1L, long.MaxValue, 1L, 0L),
        (long.MaxValue - 1L, 1L, long.MaxValue, 0L, 1L),
        (1L, long.MaxValue - 1L, long.MaxValue, long.MaxValue - 1L, 0L),

        (0L, long.MaxValue, long.MaxValue - 1L, 0L, null),
        (long.MaxValue, 0L, long.MaxValue - 1L, 0L, null),
        (long.MaxValue, 1L, long.MaxValue, 1L, null),
        (1L, long.MaxValue, long.MaxValue, 0L, null),
        (long.MaxValue - 1L, 2L, long.MaxValue, 0L, null),
        (long.MaxValue, long.MaxValue, long.MaxValue, 0L, null),
        (long.MaxValue, long.MaxValue, 0L, 0L, null),
        (long.MaxValue, 0L, long.MaxValue, 1L, null),
    ];
}

internal static class JsonRows
{
    internal static readonly (int Status, string? Media, string Body, string? Result)[] All =
    [
        (200, "application/json", """{"n":"alpha"}""", "alpha"),
        (201, "application/json; charset=utf-8", """{"n":"beta"}""", "beta"),
        (299, "application/json", """{"n":"gamma","x":1}""", "gamma"),
        (200, "application/json", """ { "x": { "n": "inner" }, "n": "outer" } """, "outer"),
        (200, "application/json", """{"n":""}""", ""),
        (200, "application/json", """{"n":"a\u0062c"}""", "abc"),
        (200, "application/json", """{"a":{"k":1},"b":{"k":2},"n":"delta"}""", "delta"),

        (199, "application/json", """{"n":"alpha"}""", null),
        (300, "application/json", """{"n":"alpha"}""", null),
        (404, "application/json", """{"n":"alpha"}""", null),
        (500, "application/json", """{"n":"alpha"}""", null),

        (200, null, """{"n":"alpha"}""", null),
        (200, "", """{"n":"alpha"}""", null),
        (200, "text/plain", """{"n":"alpha"}""", null),
        (200, "application/jsonp", """{"n":"alpha"}""", null),
        (200, "application/json; charset=utf-16", """{"n":"alpha"}""", null),

        (200, "application/json", "{}", null),
        (200, "application/json", """{"x":{"n":"inner"}}""", null),
        (200, "application/json", """{"n":null}""", null),
        (200, "application/json", """{"n":1}""", null),
        (200, "application/json", """{"n":true}""", null),
        (200, "application/json", """{"n":["alpha"]}""", null),
        (200, "application/json", """{"n":{"v":"alpha"}}""", null),

        (200, "application/json", "", null),
        (200, "application/json", "null", null),
        (200, "application/json", "\"alpha\"", null),
        (200, "application/json", """[{"n":"alpha"}]""", null),
        (200, "application/json", """{"n":"alpha" """, null),
        (200, "application/json", """{"n":"alpha",}""", null),

        (200, "application/json", """{"n":"alpha","n":"beta"}""", null),
        (200, "application/json", """{"n":"alpha","\u006e":"beta"}""", null),
        (200, "application/json", """{"n":"alpha","x":{"k":1,"k":2}}""", null),
        (200, "application/json", """{"n":"alpha","x":[{"k":1,"k":1}]}""", null),

        (200, "application/json", """{"n":"alpha"}{"n":"beta"}""", null),
        (200, "application/json", """{"n":"alpha"} x""", null),
    ];
}

internal static class ApprovalRows
{
    internal static readonly (string[] Requested, string[] Reviewed, int Maximum, bool Accepted)[] All =
    [
        ([], [], 0, true),
        ([], ["A"], 1, true),
        (["A"], ["A"], 1, true),
        (["A"], ["A", "B"], 2, true),
        (["B", "A"], ["A", "B"], 2, true),
        (["A", "a"], ["A", "a"], 2, true),
        (["a"], ["A"], 1, false),
        (["A"], ["a"], 1, false),
        (["A "], ["A"], 1, false),
        (["B"], ["A"], 1, false),
        (["A", "B"], ["A"], 2, false),
        (["A"], [], 1, false),
        (["A", "A"], ["A", "B"], 2, false),
        ([""], ["A"], 1, false),
        ([" "], [" "], 1, false),
        (["A", "B"], ["A", "B"], 1, false),
        (["A"], ["A", "B"], 1, false),
        ([], ["A"], 0, false),
        ([], [], -1, false),
    ];
}

internal static class RepeatsRows
{
    internal static readonly (ClaimState State, string? Current, string? Accepted, bool Allowed, ClaimUse Expected)[] All =
    [
        (ClaimState.Acquired, "amount=100;ref=1001", "amount=100;ref=1001", true, ClaimUse.Execute),
        (ClaimState.Pending, "amount=100;ref=1001", "amount=100;ref=1001", true, ClaimUse.Wait),
        (ClaimState.Completed, "amount=100;ref=1001", "amount=100;ref=1001", true, ClaimUse.ReturnSaved),
        (ClaimState.Unknown, "amount=100;ref=1001", "amount=100;ref=1001", true, ClaimUse.Refuse),
        (ClaimState.Uncertain, "amount=100;ref=1001", "amount=100;ref=1001", true, ClaimUse.Refuse),

        (ClaimState.Acquired, "amount=100;ref=1001", "amount=100;ref=1001", false, ClaimUse.Refuse),
        (ClaimState.Pending, "amount=100;ref=1001", "amount=100;ref=1001", false, ClaimUse.Refuse),
        (ClaimState.Completed, "amount=100;ref=1001", "amount=100;ref=1001", false, ClaimUse.Refuse),
        (ClaimState.Unknown, "amount=100;ref=1001", "amount=100;ref=1001", false, ClaimUse.Refuse),
        (ClaimState.Uncertain, "amount=100;ref=1001", "amount=100;ref=1001", false, ClaimUse.Refuse),

        (ClaimState.Acquired, "amount=100;ref=1001", "amount=200;ref=1001", true, ClaimUse.Refuse),
        (ClaimState.Pending, "amount=100;ref=1001", "amount=200;ref=1001", true, ClaimUse.Refuse),
        (ClaimState.Completed, "amount=100;ref=1001", "amount=200;ref=1001", true, ClaimUse.Refuse),

        (ClaimState.Acquired, "amount=100;ref=1001", "AMOUNT=100;REF=1001", true, ClaimUse.Refuse),
        (ClaimState.Pending, "amount=100;ref=1001", "amount=100;ref=1001 ", true, ClaimUse.Refuse),
        (ClaimState.Completed, "amount=100;ref=1001", " amount=100;ref=1001", true, ClaimUse.Refuse),
        (ClaimState.Completed, "amount=100;ref=1001", "amount=100.00;ref=1001", true, ClaimUse.Refuse),
        (ClaimState.Completed, "caf\u00E9=100", "cafe\u0301=100", true, ClaimUse.Refuse),

        (ClaimState.Acquired, null, null, true, ClaimUse.Refuse),
        (ClaimState.Pending, null, null, true, ClaimUse.Refuse),
        (ClaimState.Completed, null, null, true, ClaimUse.Refuse),
        (ClaimState.Acquired, "", "", true, ClaimUse.Refuse),
        (ClaimState.Pending, "   ", "   ", true, ClaimUse.Refuse),
        (ClaimState.Completed, "\t\r\n", "\t\r\n", true, ClaimUse.Refuse),

        (ClaimState.Acquired, null, "amount=100;ref=1001", true, ClaimUse.Refuse),
        (ClaimState.Pending, "amount=100;ref=1001", null, true, ClaimUse.Refuse),
        (ClaimState.Completed, "amount=100;ref=1001", "", true, ClaimUse.Refuse),
        (ClaimState.Completed, "   ", "amount=100;ref=1001", true, ClaimUse.Refuse),

        (ClaimState.Acquired, "amount=0;ref=1002", "amount=0;ref=1002", true, ClaimUse.Execute),
        (ClaimState.Pending, "amount=-50;ref=1003", "amount=-50;ref=1003", true, ClaimUse.Wait),
        (ClaimState.Completed, " amount=300;ref=1004 ", " amount=300;ref=1004 ", true, ClaimUse.ReturnSaved),
    ];
}
