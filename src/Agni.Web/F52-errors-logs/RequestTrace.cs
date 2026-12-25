using System.Diagnostics;

namespace Agni.Web;

public sealed class RequestTrace
{
    private RequestTrace(string traceId, string? incomingParentId, bool sampled)
    {
        TraceId = traceId;
        IncomingParentId = incomingParentId;
        RequestNumber = Guid.NewGuid().ToString("N");
        ActivitySpanId spanId;
        do
        {
            spanId = ActivitySpanId.CreateRandom();
        }
        while (spanId == default);

        string span = spanId.ToHexString();
        OutgoingTraceparent = $"00-{TraceId}-{span}-{(sampled ? "01" : "00")}";
    }

    public string TraceId { get; }

    public string? IncomingParentId { get; }

    public string RequestNumber { get; }

    public string OutgoingTraceparent { get; }

    public static RequestTrace Start(string? traceparent)
    {
        if (traceparent is not null && IsValid(traceparent.AsSpan()))
        {
            return new RequestTrace(traceparent.Substring(3, 32), traceparent.Substring(36, 16),
                (HexValue(traceparent[54]) & 1) != 0);
        }

        ActivityTraceId traceId;
        do
        {
            traceId = ActivityTraceId.CreateRandom();
        }
        while (traceId == default);

        return new RequestTrace(traceId.ToHexString(), null, false);
    }

    private static bool IsValid(ReadOnlySpan<char> value)
    {
        if (value.Length < 55 || value[2] != '-' || value[35] != '-' || value[52] != '-'
            || !IsHex(value[..2]) || value[..2].SequenceEqual("ff")
            || !IsHex(value.Slice(3, 32)) || value.Slice(3, 32).IndexOfAnyExcept('0') < 0
            || !IsHex(value.Slice(36, 16)) || value.Slice(36, 16).IndexOfAnyExcept('0') < 0
            || !IsHex(value.Slice(53, 2)))
        {
            return false;
        }

        if (value.Length == 55)
        {
            return true;
        }

        return !value[..2].SequenceEqual("00") && value[55] == '-'
            && !value[56..].ContainsAnyExceptInRange('!', '~') && !value[56..].Contains(',');
    }

    private static bool IsHex(ReadOnlySpan<char> value)
    {
        foreach (char character in value)
        {
            if (HexValue(character) < 0)
            {
                return false;
            }
        }

        return true;
    }

    private static int HexValue(char character) => character switch
    {
        >= '0' and <= '9' => character - '0',
        >= 'a' and <= 'f' => character - 'a' + 10,
        _ => -1,
    };
}
