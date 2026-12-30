using AgniWatch;
using AgniWatch.Switches;
using Microsoft.AspNetCore.Http;

namespace AgniWeb.Front;

internal sealed class SwitchState(SwitchEntry[] entries, bool damaged = false, bool unknown = false)
{
    private readonly HashSet<NetworkAddress> networks = entries
        .Where(static one => one is { Kind: SwitchEntry.Network, On: true })
        .Select(static one => NetworkAddress.FromTarget(one.Target)).ToHashSet();

    private readonly HashSet<string> persons = entries
        .Where(static one => one is { Kind: SwitchEntry.Person, On: true })
        .Select(static one => one.Target).ToHashSet(StringComparer.Ordinal);

    public static SwitchState Clear { get; } = new([]);

    public bool ReadOnly { get; } = damaged || entries.Any(static one => one is { Kind: SwitchEntry.ReadOnly, On: true });

    public bool KeysOff { get; } = unknown || entries.Any(static one => one is { Kind: SwitchEntry.Keys, On: true });

    public static Refusal NoKeys { get; } = new(401, "Sign-in is paused. Try again later.", Events.SwitchKeysRefused);

    public Refusal? JudgeNetwork(HttpContext context) =>
        JudgeNetwork(context.Connection.RemoteIpAddress, context.Request.Method);

    internal Refusal? JudgeNetwork(System.Net.IPAddress? ip, string method)
    {
        if (networks.Count > 0 && (ip is null || networks.Contains(NetworkAddress.Of(ip))))
        {
            return new Refusal(403, "Requests from this network are blocked. Ask the website owner for help.", Events.SwitchNetworkRefused);
        }

        return ReadOnly && !HttpMethods.IsGet(method) && !HttpMethods.IsHead(method)
            ? new Refusal(503, "The website is read-only. Try your change again later.", Events.SwitchReadOnlyRefused)
            : null;
    }

    public Refusal? JudgePerson(string number) => persons.Contains(number)
        ? new Refusal(403, "This person is blocked. Ask the website owner for help.", Events.SwitchPersonRefused)
        : null;
}
