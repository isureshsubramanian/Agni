using System.Text.Json;
using System.Text.Json.Serialization;
using AgniWatch.Addresses;
using AgniWatch.Reader;

namespace AgniWatch.Tool;

internal static class AddressesCommand
{
    private const string Use = "Use agniwatch addresses [--log <folder>] [--since <file>] [--json].";

    public static async Task<int> RunAsync(string[] args, string start, TextWriter output, TextWriter errors, CancellationToken cancellationToken)
    {
        string? folder = null, older = null;
        bool json = false;
        for (int at = 0; at < args.Length; at++)
        {
            string? next = at + 1 < args.Length ? args[at + 1] : null;
            switch (args[at])
            {
                case "--log" when folder is null && IsValue(next):
                    folder = next;
                    at++;
                    break;
                case "--since" when older is null && IsValue(next):
                    older = next;
                    at++;
                    break;
                case "--json" when !json:
                    json = true;
                    break;
                default:
                    await errors.WriteLineAsync(Use.AsMemory(), cancellationToken).ConfigureAwait(false);
                    return 2;
            }
        }

        (string? found, string unknown) = folder is null ? LogPlace.Find(start) : (folder, "");
        if (found is null)
        {
            await errors.WriteLineAsync(("Not answered: " + unknown).AsMemory(), cancellationToken).ConfigureAwait(false);
            return 2;
        }

        string logs = Path.Combine(start, found);
        (AddressList? list, string problem) = await AddressFiles.ReadAsync(logs, null, cancellationToken).ConfigureAwait(false);
        if (list is null)
        {
            await errors.WriteLineAsync(problem.AsMemory(), cancellationToken).ConfigureAwait(false);
            return 3;
        }

        string answer;
        if (older is null)
        {
            answer = List(list, json);
        }
        else
        {
            (AddressList? before, string wrong) = await AddressFiles.ReadAsync(logs, Path.Combine(start, older), cancellationToken).ConfigureAwait(false);
            if (before is null)
            {
                await errors.WriteLineAsync(wrong.AsMemory(), cancellationToken).ConfigureAwait(false);
                return 3;
            }

            StringComparison paths = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!string.Equals(list.Folder, before.Folder, paths))
            {
                await errors.WriteLineAsync("The older list is from another start folder. Give --since a copy from this website's start folder.".AsMemory(), cancellationToken).ConfigureAwait(false);
                return 3;
            }

            answer = AddressChanges.Show(before, list, json);
        }

        await output.WriteAsync(answer.AsMemory(), cancellationToken).ConfigureAwait(false);
        return 0;
    }

    private static bool IsValue(string? word) => !string.IsNullOrWhiteSpace(word) && !word.StartsWith('-');

    private static string List(AddressList list, bool json)
    {
        ListedAddress[] sorted =
        [
            .. list.Addresses.OrderBy(static address => Rank(address.Access))
                .ThenBy(static address => address.Path, StringComparer.Ordinal)
                .ThenBy(static address => address.Method, StringComparer.Ordinal),
        ];
        int open = sorted.Count(static address => address.Access == ListedAddress.Everybody);
        if (json)
        {
            return JsonSerializer.Serialize(new AddressTable(open, sorted), AddressOutputJson.Default.AddressTable) + "\n";
        }

        string title = FormattableString.Invariant($"{open} of {sorted.Length} addresses are open to everybody.");
        return Table(title, ["Method", "Path", "Who may use it", "Takes", "Gives", "Most bytes"],
        [
            .. sorted.Select(static address => (IReadOnlyList<AnswerCell>)
            [
                new(address.Method), new(address.Path, Foreign: true), new(Access(address.Access), Foreign: true),
                new(Fields(address.Takes), Foreign: true), new(Fields(address.Gives), Foreign: true), new(FormattableString.Invariant($"{address.MostBytes}")),
            ]),
        ]);
    }

    internal static string Table(string title, string[] columns, IReadOnlyList<AnswerCell>[] rows) =>
        new LogAnswer(title, true, [new("", columns, rows)], []) { Good = "" }.ToText();

    internal static int Rank(string access) => access switch
    {
        ListedAddress.Everybody => 0,
        ListedAddress.SignedIn => 1,
        _ => 2,
    };

    internal static string Access(string access) => access switch
    {
        ListedAddress.Everybody => "everybody",
        ListedAddress.SignedIn => "every signed-in person",
        _ => "role " + access,
    };

    private static string Fields(IReadOnlyList<ListedField> fields) =>
        fields.Count == 0 ? "nothing" : string.Join(", ", fields.Select(static field =>
            (field.Kind == ListedField.YesNoKind
                ? $"{field.Name} ({field.Kind})"
                : FormattableString.Invariant($"{field.Name} ({field.Kind}, {field.Least} to {field.Most})"))
            + (field.Personal ? " [personal]" : "")));
}

internal sealed record AddressTable(int OpenToEverybody, ListedAddress[] Addresses);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(AddressTable))]
[JsonSerializable(typeof(AddressChange[]))]
internal sealed partial class AddressOutputJson : JsonSerializerContext;
