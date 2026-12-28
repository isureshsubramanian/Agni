using System.Text.Json;
using AgniWatch.Addresses;
using AgniWatch.Reader;

namespace AgniWatch.Tool;

internal sealed record AddressChange(string Method, string Path, string[] Changes);

internal static class AddressChanges
{
    public static string Show(AddressList before, AddressList now, bool json)
    {
        Dictionary<(string Method, string Path), ListedAddress> older = before.Addresses.ToDictionary(static address => (address.Method, address.Path));
        List<(int Order, AddressChange Change)> changes = [];
        foreach (ListedAddress address in now.Addresses)
        {
            if (!older.Remove((address.Method, address.Path), out ListedAddress? old))
            {
                changes.Add((AddressesCommand.Rank(address.Access), new(address.Method, address.Path, ["New, open to " + AddressesCommand.Access(address.Access) + "."])));
                continue;
            }

            (int order, string[] words) = Compare(old, address);
            if (words.Length > 0)
            {
                changes.Add((order, new(address.Method, address.Path, words)));
            }
        }

        foreach (ListedAddress address in older.Values)
        {
            changes.Add((4, new(address.Method, address.Path, ["Gone."])));
        }

        AddressChange[] sorted = [.. changes.OrderBy(static one => one.Order)
            .ThenBy(static one => one.Change.Path, StringComparer.Ordinal)
            .ThenBy(static one => one.Change.Method, StringComparer.Ordinal)
            .Select(static one => one.Change)];
        return json ? JsonSerializer.Serialize(sorted, AddressOutputJson.Default.AddressChangeArray) + "\n"
            : AddressesCommand.Table(sorted.Length == 0 ? "No address changes." : "What changed in the address list.",
                ["Method", "Path", "What changed"],
                [.. sorted.Select(static change => (IReadOnlyList<AnswerCell>)[new(change.Method), new(change.Path, Foreign: true), new(string.Join(' ', change.Changes), Foreign: true)])]);
    }

    private static (int Order, string[] Changes) Compare(ListedAddress old, ListedAddress now)
    {
        int order = 3;
        List<string> changes = [];
        if (old.Access != now.Access)
        {
            int was = AddressesCommand.Rank(old.Access), rank = AddressesCommand.Rank(now.Access);
            (order, string access) = rank < was ? (rank, "Now open to more people")
                : rank > was ? (4, "Now open to fewer people")
                : (2, "Now open to a different role");
            changes.Add($"{access}, from {AddressesCommand.Access(old.Access)} to {AddressesCommand.Access(now.Access)}.");
        }

        if (!SameFields(old.Takes, now.Takes))
        {
            changes.Add("Takes other data.");
        }

        if (!SameFields(old.Gives, now.Gives))
        {
            changes.Add("Gives other data.");
        }

        if (old.MostBytes != now.MostBytes)
        {
            string size = now.MostBytes > old.MostBytes ? "Larger" : "Smaller";
            changes.Add(FormattableString.Invariant($"{size} limit, from {old.MostBytes} to {now.MostBytes} bytes."));
        }

        return (order, [.. changes]);
    }

    private static bool SameFields(IReadOnlyList<ListedField> before, IReadOnlyList<ListedField> now) =>
        before.Count == now.Count && before.OrderBy(static field => field.Name, StringComparer.Ordinal)
            .SequenceEqual(now.OrderBy(static field => field.Name, StringComparer.Ordinal));
}
