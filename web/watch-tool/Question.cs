using System.Globalization;
using AgniWatch.Alarms;
using AgniWatch.Reader;
using AgniWatch.Switches;

namespace AgniWatch.Tool;

internal sealed record Question(string Folder, bool Json, bool Live, Func<LogReader, CancellationToken, Task<LogAnswer>>? Ask, string AlarmCommand = "", CloseRequest? Close = null)
{
    private const string Letters = "23456789ABCDEFGHJKMNPQRSTVWXYZ";
    private const int UsualDays = 7;
    private const int MostDays = 3650;
    private static readonly string[] Times = ["yyyy-MM-dd HH:mm", "yyyy-MM-dd'T'HH:mm"];

    public static (Question? Question, string Problem) Read(string[] args, string start, string user, TimeProvider time)
    {
        List<string> words = [];
        bool json = false;
        string? folder = null;
        int? days = null;
        string? why = null;
        for (int at = 0; at < args.Length; at++)
        {
            string? next = at + 1 < args.Length ? args[at + 1] : null;
            switch (args[at])
            {
                case "--json" when !json:
                    json = true;
                    break;
                case "--log" when folder is null && !string.IsNullOrEmpty(next):
                    folder = next;
                    at++;
                    break;
                case "--days" when days is null && int.TryParse(next, NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number is >= 1 and <= MostDays:
                    days = number;
                    at++;
                    break;
                case "--why" when why is null && !string.IsNullOrEmpty(next):
                    why = next.Contains('?', StringComparison.Ordinal) ? "?" : SwitchEntry.Reason(next);
                    at++;
                    break;
                case "--days":
                    return (null, $"--days needs one whole number from 1 to {MostDays}.");
                case ['-', ..]:
                    return (null, "This option is not known, is given twice, or has no value.");
                default:
                    words.Add(args[at]);
                    break;
            }
        }

        if (days is not null && words is not ["person" or "refused", ..])
        {
            return (null, "--days belongs only to person and refused.");
        }

        if (words is ["alarms", "close", ..])
        {
            (CloseRequest? close, string misread) = json ? (null, "Leave --json out when closing an alarm.") : ReadClose(words, why, user);
            return close is null ? (null, misread) : InFolder(folder, start, new Question("", json, false, null, "close", close));
        }

        if (why is not null)
        {
            return (null, "--why belongs only to agniwatch alarms close.");
        }

        if (words is ["watch" or "alarms"])
        {
            return json && words[0] == "watch"
                ? (null, "The watch command shows messages as text. Use agniwatch alarms --json to read saved alarms as data.")
                : InFolder(folder, start, new Question("", json, false, null, words[0]));
        }

        (Func<LogReader, CancellationToken, Task<LogAnswer>>? ask, string problem) = Choose([.. words], days ?? UsualDays, user, time);
        return ask is null ? (null, problem) : InFolder(folder, start, new Question("", json, words is ["live"], ask));
    }

    private static (CloseRequest? Close, string Problem) ReadClose(List<string> words, string? why, string user)
    {
        string who = LogText.Clean(user);
        return words.Count != 3 || AlarmRules.KeyOf(words[2]) is not { } key
                ? (null, "Write: agniwatch alarms close log --why \"your reason\", or: agniwatch alarms close answers --why \"your reason\". No other alarm can be closed by hand. It ends when the records show that the problem is over.")
            : why is null or "" ? (null, "Nothing was closed. Give a reason of up to 200 characters with --why.")
            : why == "?" ? (null, "Nothing was closed. Leave the question mark out of the reason.")
            : who.Length == 0 ? (null, "Nothing was closed. The computer account is unknown.")
            : (new CloseRequest(key, who, why, Guid.NewGuid()), "");
    }

    private static (Question? Question, string Problem) InFolder(string? named, string start, Question question)
    {
        (string? folder, string problem) = named is null ? LogPlace.Find(start) : (named, "");
        return folder is null ? (null, "Not answered: " + problem) : (question with { Folder = Path.Combine(start, folder) }, "");
    }

    private static (Func<LogReader, CancellationToken, Task<LogAnswer>>? Ask, string Problem) Choose(string[] words, int days, string user, TimeProvider time)
    {
        switch (words)
        {
            case ["number", { } written]:
                return NumberOf(written) is { } number
                    ? ((reader, stop) => reader.RequestAsync(user, number, stop), "")
                    : (null, "A request number has 8 letters and digits, such as 7KGJ-Z6PG. The letters I, L, O and U and the digits 0 and 1 are never used.");
            case ["person", .. { Length: > 0 } name] when name.Any(static word => !string.IsNullOrWhiteSpace(word)):
                string person = string.Join(' ', name).Trim();
                string place = person.StartsWith("person ", StringComparison.OrdinalIgnoreCase) ? person[7..] : person;
                person = place.Length > 0 && place.All(char.IsAsciiDigit) ? "person " + place : person;
                return ((reader, stop) => reader.PersonAsync(user, person, days, stop), "");
            case ["refused"]:
                return ((reader, stop) => reader.RefusedAsync(user, days, stop), "");
            case ["compare"]:
                return ((reader, stop) => reader.CompareAsync(null, null, stop), "");
            case ["compare", { } older, { } newer]:
                return ((reader, stop) => reader.CompareAsync(older, newer, stop), "");
            case ["now" or "live"]:
                return ((reader, _) => Task.FromResult(reader.Now()), "");
            case ["parts"]:
                return ((reader, _) => Task.FromResult(reader.Parts()), "");
            case ["slow"]:
                return ((reader, _) => Task.FromResult(reader.Slow()), "");
            case ["dotnet"]:
                return ((reader, stop) => reader.DotnetAsync(stop), "");
            case ["check"]:
                return ((reader, stop) => reader.CheckAsync(stop), "");
            case ["incident", { } from] when TimeOf(from, false, time) is { } start && start <= time.GetUtcNow():
                return ((reader, stop) => reader.IncidentAsync(user, start, time.GetUtcNow(), stop), "");
            case ["incident", { } from, { } to] when TimeOf(from, false, time) is { } start && TimeOf(to, true, time) is { } end && start < end:
                return ((reader, stop) => reader.IncidentAsync(user, start, end, stop), "");
            case ["incident", ..]:
                return (null, "Write: agniwatch incident \"2026-12-28 14:00\" \"2026-12-28 15:30\". The first time must be before the second and must exist.");
            case ["month"]:
                return ((reader, stop) => reader.MonthAsync(DateOnly.FromDateTime(time.GetLocalNow().DateTime).AddDays(1 - time.GetLocalNow().Day), stop), "");
            case ["month", { } written] when DateOnly.TryParseExact(written, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly month):
                return ((reader, stop) => reader.MonthAsync(month, stop), "");
            case ["month", ..]:
                return (null, "Write the month like this: agniwatch month 2026-12");
            default:
                return (null, "");
        }
    }

    private static string? NumberOf(string written)
    {
        string plain = written.Trim().Replace("-", "", StringComparison.Ordinal).ToUpperInvariant();
        return plain.Length == 8 && plain.All(Letters.Contains) ? plain[..4] + "-" + plain[4..] : null;
    }

    private static DateTimeOffset? TimeOf(string written, bool end, TimeProvider time)
    {
        bool wholeDay = DateTime.TryParseExact(written, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime local);
        if (!wholeDay && !DateTime.TryParseExact(written, Times, CultureInfo.InvariantCulture, DateTimeStyles.None, out local))
        {
            return null;
        }

        if (wholeDay && end && local.Date < DateTime.MaxValue.Date)
        {
            local = local.AddDays(1).AddMilliseconds(-1);
        }

        TimeZoneInfo zone = time.LocalTimeZone;
        try
        {
            for (int step = 0; wholeDay && step < 24 && zone.IsInvalidTime(local); step++)
            {
                local = local.AddMinutes(15);
            }

            if (zone.IsInvalidTime(local))
            {
                return null;
            }

            TimeSpan[] offsets = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local) : [zone.GetUtcOffset(local)];
            return new DateTimeOffset(local, end ? offsets.Min() : offsets.Max());
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}
