namespace AgniWatch.Alarms;

public interface IAlarmWay
{
    ValueTask<bool> TellAsync(string message, CancellationToken cancellationToken);
}
