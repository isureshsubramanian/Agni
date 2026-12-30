using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;

namespace AgniWatch;

internal sealed record SecretNeed(string Name, string Place);

internal sealed class SecretProblem(string message) : Exception(message);

internal sealed record SecretNotice(string Name)
{
    public string Message => $"The old value for {Name} has expired and can be deleted with its rotation settings.";

    public Happening ForLog(EventKind kind) => new(kind) { Detail = Message };
}

[DebuggerDisplay(Secret.Removed)]
internal sealed class SecretStore
{
    private const string StartFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";
    private readonly HashSet<SecretNeed> needs;
    private readonly string folder;
    private readonly TimeProvider clock;

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private readonly Dictionary<string, SecretValue> environment;

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private readonly Dictionary<string, SecretEntry> entries;

    private readonly ConcurrentDictionary<SecretNeed, byte> asked;

    private SecretStore(string folder, HashSet<SecretNeed> needs, TimeProvider clock, Dictionary<string, SecretValue> environment,
        Dictionary<string, SecretEntry> entries, ConcurrentDictionary<SecretNeed, byte> asked)
    {
        this.folder = folder;
        this.needs = needs;
        this.clock = clock;
        this.environment = environment;
        this.entries = entries;
        this.asked = asked;
    }

    public static Task<SecretStore> LoadAsync(string folder, IReadOnlyList<SecretNeed> needs, TimeProvider clock,
        CancellationToken cancellationToken) =>
        LoadAsync(folder, needs, clock, SecretSource.TakeEnvironment(), cancellationToken);

    internal static Task<SecretStore> LoadAsync(string folder, IReadOnlyList<SecretNeed> needs, TimeProvider clock,
        Dictionary<string, SecretValue> environment, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(clock);
        HashSet<SecretNeed> declared = Declare(needs);
        string startFolder;
        try
        {
            startFolder = Path.GetFullPath(folder);
        }
        catch (Exception problem) when (problem is ArgumentException or IOException or UnauthorizedAccessException)
        {
            throw new SecretProblem("The start folder could not be opened. Check where the website starts.");
        }

        return BuildAsync(startFolder, declared, clock, environment, new(), cancellationToken);
    }

    public Task<SecretStore> ReloadAsync(CancellationToken cancellationToken) =>
        BuildAsync(folder, needs, clock, environment, asked, cancellationToken);

    internal Task<SecretStore> ReloadAsync(IReadOnlyList<SecretNeed> replacement, CancellationToken cancellationToken) =>
        BuildAsync(folder, Declare(replacement), clock, environment, new(), cancellationToken);

    private static HashSet<SecretNeed> Declare(IReadOnlyList<SecretNeed> needs)
    {
        ArgumentNullException.ThrowIfNull(needs);

        HashSet<SecretNeed> declared = [];
        foreach (SecretNeed need in needs)
        {
            if (need is null || !SecretSource.IsName(need.Name) || !IsPlace(need.Place))
            {
                throw new SecretProblem("A secret declaration has a name or place in the wrong form. Check the website's secret declarations.");
            }

            declared.Add(need);
        }

        return declared;
    }

    private static async Task<SecretStore> BuildAsync(string folder, HashSet<SecretNeed> needs, TimeProvider clock,
        Dictionary<string, SecretValue> environment, ConcurrentDictionary<SecretNeed, byte> asked, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Dictionary<string, SecretValue> values = new(environment, StringComparer.Ordinal);
        await SecretSource.AddFileAsync(folder, values, clock, cancellationToken).ConfigureAwait(false);
        DateTimeOffset now = clock.GetUtcNow();
        Dictionary<string, SecretEntry> entries = new(StringComparer.Ordinal);
        foreach (string name in needs.Select(need => need.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string key = SecretSource.Prefix + name;
            if (!values.TryGetValue(key, out SecretValue? current))
            {
                throw new SecretProblem($"The secret {name} is missing. Set it in the environment or in web.secrets.");
            }

            values.TryGetValue(key + "__OLD", out SecretValue? old);
            values.TryGetValue(key + "__SINCE", out SecretValue? since);
            values.TryGetValue(key + "__DAYS", out SecretValue? days);
            entries.Add(name, new SecretEntry(current, old, Cutoff(name, old, since, days, now), clock));
        }

        return new SecretStore(folder, needs, clock, environment, entries, asked);
    }

    public SecretEntry Ask(string name, string place)
    {
        SecretNeed need = new(name, place);
        if (!needs.Contains(need))
        {
            throw new SecretProblem("This place did not declare that secret. Check the website's secret declarations.");
        }

        asked.TryAdd(need, 0);
        return entries[name];
    }

    public IReadOnlyList<SecretNeed> Overview() => [.. asked.Keys.OrderBy(need => need.Name, StringComparer.Ordinal)
        .ThenBy(need => need.Place, StringComparer.Ordinal)];

    public IReadOnlyList<SecretNotice> Expired() => [.. entries.Where(pair => pair.Value.Expired())
        .OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new SecretNotice(pair.Key))];

    private static DateTimeOffset? Cutoff(string name, SecretValue? old, SecretValue? since, SecretValue? days,
        DateTimeOffset now)
    {
        if (old is null && since is null && days is null)
        {
            return null;
        }

        int span = 7;
        if (old is null || since is null
            || !DateTimeOffset.TryParseExact(since.Reveal(), StartFormat, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset start)
            || start > now
            || (days is not null && !int.TryParse(days.Reveal(), NumberStyles.None, CultureInfo.InvariantCulture, out span))
            || span is < 1 or > 30 || start > DateTimeOffset.MaxValue.AddDays(-span))
        {
            throw new SecretProblem($"The old-value dates for {name} are invalid. Set the UTC start and choose 1 to 30 days, or remove the old value and its dates.");
        }

        return start.AddDays(span);
    }

    private static bool IsPlace(string place) => place is { Length: > 0 and <= 80 }
        && place.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/' or ':');

    public override string ToString() => Secret.Removed;
}
