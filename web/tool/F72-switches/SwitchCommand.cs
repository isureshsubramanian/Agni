using System.Globalization;
using AgniWatch;
using AgniWatch.Switches;

namespace AgniWeb.Tool;

internal static class SwitchCommand
{
    private const string Usage = """
        Run agniweb switch to see the settings.
        To make a change, run one of these commands and add --why "your reason":
          agniweb switch read-only on|off
          agniweb switch keys off|on
          agniweb switch block|unblock person <number>
          agniweb switch block|unblock network <address>
        A person's number is their place in the site's list of people, starting at 1.
        Run from the website's start folder. Use --log <folder> if the site uses a folder other than logs.
        """;

    internal static async Task<int> RunAsync(string[] args, string root, TextWriter output, TextWriter errors, bool showTargets, CancellationToken cancellationToken)
    {
        List<string> words = [];
        string? folder = null, why = null;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--log" when folder is null && i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal):
                    folder = args[++i];
                    break;
                case "--why" when why is null && i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal):
                    why = SwitchEntry.Reason(args[++i]);
                    break;
                default:
                    words.Add(args[i]);
                    break;
            }
        }

        SwitchFile file = new(root, folder ?? "logs");
        string? wrong = null;
        SwitchEntry? change = null;
        if (words.Count > 0)
        {
            (change, wrong) = Read([.. words], why);
        }
        else if (why is "")
        {
            wrong = "The reason is empty or too long. Give a reason of up to 200 characters.";
        }

        if (wrong is not null)
        {
            await errors.WriteLineAsync(wrong.AsMemory(), cancellationToken).ConfigureAwait(false);
            return 2;
        }

        try
        {
            string answer;
            if (change is null)
            {
                answer = Show(SwitchEntry.Latest(await file.ReadAsync(cancellationToken).ConfigureAwait(false)), showTargets);
            }
            else
            {
                answer = await file.SetAsync(change, cancellationToken).ConfigureAwait(false)
                    ? "The switch was saved. A running website should use it within two seconds. Run agniweb switch to check."
                    : "The switch was already set that way. Run agniweb switch to see the settings.";
                if (change.Kind == SwitchEntry.Person)
                {
                    answer += "\nA person's number is their place in the site's list of people, starting at 1.";
                }
            }

            await output.WriteLineAsync(answer.AsMemory(), cancellationToken).ConfigureAwait(false);
            return 0;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or ArgumentException)
        {
            const string message = "The switches could not be read or saved. Check that you are in the website's start folder, that the log folder is private, and that no other switch command is running. " + SwitchFile.Repair;
            await errors.WriteLineAsync(message.AsMemory(), cancellationToken).ConfigureAwait(false);
            return 1;
        }
    }

    private static (SwitchEntry? Change, string? Wrong) Read(string[] words, string? why)
    {
        string kind, target = "";
        bool on;
        if (words is [SwitchEntry.ReadOnly or SwitchEntry.Keys, "on" or "off"])
        {
            kind = words[0];
            on = kind == SwitchEntry.Keys ? words[1] == "off" : words[1] == "on";
        }
        else if (words is ["block" or "unblock", SwitchEntry.Person or SwitchEntry.Network, { } given])
        {
            kind = words[1];
            on = words[0] == "block";
            if (kind == SwitchEntry.Person)
            {
                target = SwitchEntry.PersonTarget(given);
                if (target.Length == 0)
                {
                    return (null, "That person number is not valid. Use their place in the site's list of people, starting at 1.");
                }
            }
            else
            {
                (target, bool local) = NetworkAddress.Read(given);
                if (local)
                {
                    return (null, "This computer's own address cannot be blocked. Use read-only or turn keys off to protect the site here.");
                }

                if (target.Length == 0)
                {
                    return (null, "That network address is not valid. Give an IPv4 or IPv6 address.");
                }
            }
        }
        else
        {
            return (null, "The switch command was not understood. " + Usage);
        }

        if (string.IsNullOrWhiteSpace(why))
        {
            return (null, "The switch was not changed. Give a reason of up to 200 characters with --why.");
        }

        string who = LogText.Clean(Environment.UserName);
        return string.IsNullOrWhiteSpace(who)
            ? (null, "The computer account is unknown. Run the command from the account that runs the website.")
            : (new SwitchEntry(kind, target, on, who, why, Guid.NewGuid()), null);
    }

    private static string Show(SwitchEntry[] entries, bool showTargets)
    {
        bool readOnly = entries.Any(static one => one is { Kind: SwitchEntry.ReadOnly, On: true });
        bool keysOff = entries.Any(static one => one is { Kind: SwitchEntry.Keys, On: true });
        SwitchEntry[] persons = [.. entries.Where(static one => one is { Kind: SwitchEntry.Person, On: true })];
        SwitchEntry[] networks = [.. entries.Where(static one => one is { Kind: SwitchEntry.Network, On: true })];
        string answer = string.Create(CultureInfo.InvariantCulture,
            $"Read-only is {(readOnly ? "on" : "off")}. Keys are {(keysOff ? "off" : "on")}.\nPeople blocked: {persons.Length}. Networks blocked: {networks.Length}.");
        if (showTargets)
        {
            answer += string.Concat(persons.Concat(networks).Select(static one => $"\nBlocked {one.Kind} {one.Target}."));
        }
        else if (persons.Length + networks.Length > 0)
        {
            answer += "\nTo see who is blocked, run this command in a private command window.";
        }

        return answer + "\nA person's number is their place in the site's list of people, starting at 1. Use --why when changing a switch.";
    }
}
