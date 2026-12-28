using System.Runtime.Versioning;
using AgniWatch;
using AgniWatch.Addresses;
using AgniWatch.Alarms;
using AgniWatch.Live;
using AgniWatch.Switches;

namespace AgniWeb.Tests.Unknown;

internal sealed class Synthetic(DateTimeOffset now) : IDisposable
{
    public string Root { get; } = PrivateTestFolder.Create("agni-unknown-");

    public DateTimeOffset Now => now;

    public StillClock Clock { get; } = new(now);

    public string Settings => Path.Combine(Root, "web.settings");

    public string Logs => Path.Combine(Root, "records");

    public string Log => Path.Combine(Logs, LogFile.Name);

    public string OlderLog => Directory.GetFiles(Logs, "security-*.log").Single();

    public string State => Path.Combine(Logs, "live", "now.json");

    public string Traces => Path.Combine(Logs, "live", "slow.json");

    public string Addresses => Path.Combine(Logs, "live", "addresses.json");

    public string Switches => Path.Combine(Logs, "switches", "switches.json");

    public string Alarms => Path.Combine(Logs, AlarmBook.Folder, AlarmBook.Name);

    public string Traps => Path.Combine(Root, TrapFile.FileName);

    public LiveState Live { get; private set; } = new(now.AddSeconds(-1), now.AddMinutes(-5), "1.1", false, true, new LiveTarget(100, 99),
        LiveCount.None, LiveCount.None, LiveCount.None, [], [], [], "11.0.1", "");

    public static async Task<Synthetic> MakeAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        Synthetic place = new(now);
        await File.WriteAllTextAsync(place.Settings, "version = 1.1\nlog_folder = records\n", cancellationToken);
        await place.WriteAsync(now.AddDays(-1), "1.0", Events.Started, Events.Answered);
        await place.WriteAsync(now.AddMinutes(-1), "1.1", Events.Started, Events.Answered);
        ListedAddress hello = new("GET", "/hello", ListedAddress.Everybody, [], [], 0);
        await AddressFiles.WriteAsync(place.Logs, new AddressList(5180, place.Root, [hello]), cancellationToken);
        File.Copy(place.Addresses, Path.Combine(place.Logs, "older.json"));
        SwitchFile switches = new(place.Root, "records");
        foreach (bool on in new[] { true, false })
        {
            SwitchEntry change = new(SwitchEntry.ReadOnly, "", on, "owner", "test", Guid.NewGuid());
            await switches.SetAsync(change, cancellationToken);
            place.Live = place.Live with { Switch = change.Id.ToString() };
        }

        place.Tell(place.Live);
        await using AlarmWatch watch = new(place.Logs, "1", new AgniWeb.Tests.Alarms.AlarmTests.Screen(), place.Clock);
        await watch.PollAsync(cancellationToken);
        return place;
    }

    public async Task WriteAsync(DateTimeOffset at, string version, params EventKind[] kinds)
    {
        await using FileEventLog log = new(Logs, version, new StillClock(at));
        foreach (EventKind kind in kinds)
        {
            log.Write(new Happening(kind)
            {
                Request = "AAAA-2222", Who = "person 1", From = "127.0.0.1", Address = "GET /hello",
                Status = kind == Events.Answered ? 200 : 0, Detail = kind == Events.Started ? "Agni.Web 0.3.0, .NET 11.0.1" : "",
            });
        }
    }

    public void Tell(LiveState state) => new LiveFolder(Logs).Write(state);

    public void Tell(LiveTrace trace) => new LiveFolder(Logs).Write([trace]);

    public static void Change(string path, string from, string to) => File.WriteAllText(path, File.ReadAllText(path).Replace(from, to, StringComparison.Ordinal));

    [UnsupportedOSPlatform("windows")]
    public static void Close(string path) => File.SetUnixFileMode(path, UnixFileMode.None);

    [UnsupportedOSPlatform("windows")]
    public static void Open(string path) => File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherRead);

    public void Dispose() => Directory.Delete(Root, recursive: true);

    internal sealed class StillClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
