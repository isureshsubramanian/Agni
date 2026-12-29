using System.Text.Json.Serialization;

namespace AgniWatch.Live;

public enum LiveResult
{
    Answered,
    Refused,
    Failed,
    NotJudged,
}

public sealed record LiveTarget(int Milliseconds, int Percent);

public sealed record LiveCount(long Requests, long Refused, long Failed, long Judged, long Late, double Milliseconds, double Slowest)
{
    public static LiveCount None { get; } = new(0, 0, 0, 0, 0, 0, 0);

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? Replies { get; init; }

    [JsonIgnore]
    public double Average => Judged == 0 ? 0 : Milliseconds / Judged;

    [JsonIgnore]
    public double InTime => Judged == 0 ? 100 : 100.0 * (Judged - Late) / Judged;

    [JsonIgnore]
    public double ShownInTime => Math.Floor(InTime * 10) / 10;

    public LiveCount With(LiveCount other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new(Requests + other.Requests, Refused + other.Refused, Failed + other.Failed, Judged + other.Judged,
            Late + other.Late, Milliseconds + other.Milliseconds, Math.Max(Slowest, other.Slowest))
        { Replies = Replies + other.Replies };
    }
}

public sealed record LiveAddress(string Name, LiveCount Minute, LiveCount All);

public sealed record LiveStep(string Name, long Times, long Refused, double Milliseconds, double Slowest)
{
    public const string OwnVisit = "own visit";
}

public sealed record LiveGauge(string Name, long Now, long Most, string Unit);

public sealed record LivePart(string Name, double Milliseconds);

public sealed record LiveTrace(string Request, DateTimeOffset Time, string Address, int Status, double Milliseconds, IReadOnlyList<LivePart> Parts);

public sealed record LiveState(DateTimeOffset Time, DateTimeOffset Started, string Version, bool Stopped, bool Healthy, LiveTarget Target,
    LiveCount Minute, LiveCount FiveMinutes, LiveCount All, IReadOnlyList<LiveAddress> Addresses, IReadOnlyList<LiveStep> Steps, IReadOnlyList<LiveGauge> Gauges, string? Dotnet = null, string? Switch = null,
    bool? SwitchesRead = null, bool? LogRoom = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? LastSuccessfulCheck { get; init; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(LiveState))]
[JsonSerializable(typeof(LiveTrace[]))]
internal sealed partial class LiveJson : JsonSerializerContext;
