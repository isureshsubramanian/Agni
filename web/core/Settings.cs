namespace AgniWeb;

public sealed record Settings
{
    public int Copies { get; init; } = 8;
    public int AddressBytes { get; init; } = 8 * 1024;
    public int HeaderBytes { get; init; } = 16 * 1024;
    public int HeaderCount { get; init; } = 100;
    public int BodyBytes { get; init; } = 1024 * 1024;
    public int AnswerBytes { get; init; } = 1024 * 1024;
    public int HeaderSeconds { get; init; } = 10;
    public int RequestSeconds { get; init; } = 30;
    public int IdleSeconds { get; init; } = 30;
    public int SlowestBytesPerSecond { get; init; } = 240;
    public int Connections { get; init; } = 10_000;
    public int ConnectionsPerNetwork { get; init; } = 200;
    public int RequestsPerMinutePerson { get; init; } = 300;
    public int RequestsPerMinuteNetwork { get; init; } = 1_200;
    public int LogDays { get; init; } = 90;
    public int LogMegabytes { get; init; } = 10_000;
    public string LogFolder { get; init; } = "logs";
    public int TargetMilliseconds { get; init; } = 1000;
    public int TargetPercent { get; init; } = 99;
    public string Version { get; init; } = "";
}
