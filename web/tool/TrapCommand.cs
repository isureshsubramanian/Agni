using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AgniWatch;

namespace AgniWeb.Tool;

internal static class TrapCommand
{
    private const int KeyBytes = 32;
    private const string Restart = "Restart the website: it reads the traps only at its start.";

    public const string Usage = """
        agniweb builds a website written in Agni into native files for a server and manages trap keys.

        Usage:
          agniweb build <file.agni>      local build without package approval
          agniweb build <file.agni> --package-review <full-path>   check release packages against a private operator record
          agniweb attack [--key-file <file>]   tests the website of this folder on this computer
          agniweb switch                 shows and sets the emergency switches
          agniweb trap "<name>"
          agniweb trap
          agniweb trap remove "<name>"
        """;

    public static async Task<int> RunAsync(string[] args, string folder, TextWriter output, TextWriter errors, TimeProvider time, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(errors);
        ArgumentNullException.ThrowIfNull(time);
        switch (args)
        {
            case ["trap"]:
                return await ListAsync(folder, output, errors, time, cancellationToken).ConfigureAwait(false);
            case ["trap", "--help" or "-h"]:
                await output.WriteLineAsync(Usage.AsMemory(), cancellationToken).ConfigureAwait(false);
                return 0;
            case ["trap", "remove"]:
                await errors.WriteLineAsync("Give the name of the trap to remove: agniweb trap remove \"<name>\"".AsMemory(), cancellationToken).ConfigureAwait(false);
                return 2;
            case ["trap", "remove", { } name]:
                return await RemoveAsync(folder, name, output, errors, cancellationToken).ConfigureAwait(false);
            case ["trap", { } name]:
                return await AddAsync(folder, name, output, errors, time, cancellationToken).ConfigureAwait(false);
            default:
                await errors.WriteLineAsync(Usage.AsMemory(), cancellationToken).ConfigureAwait(false);
                return 2;
        }
    }

    private static string Doubt(string folder) =>
        LogPlace.Find(folder) is { Folder: null, Problem: { } why } ? "\nIt is not certain that your website starts from this folder. " + why : "";

    private static async Task<int> ListAsync(string folder, TextWriter output, TextWriter errors, TimeProvider time, CancellationToken cancellationToken)
    {
        (IReadOnlyList<TrapEntry> traps, string? problem) = TrapFile.Read(folder);
        if (problem is not null)
        {
            await errors.WriteLineAsync($"Not listed: {problem}".AsMemory(), cancellationToken).ConfigureAwait(false);
            return 1;
        }

        if (traps.Count == 0)
        {
            string doubt = Doubt(folder);
            await output.WriteLineAsync((doubt.Length == 0 ? "No trap keys." : "No trap keys are saved in this folder." + doubt).AsMemory(), cancellationToken).ConfigureAwait(false);
            return 0;
        }

        foreach (TrapEntry trap in traps)
        {
            string when = TimeZoneInfo.ConvertTime(trap.Created, time.LocalTimeZone).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            await output.WriteLineAsync($"{when}  {trap.Name}".AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return 0;
    }

    private static async Task<int> AddAsync(string folder, string name, TextWriter output, TextWriter errors, TimeProvider time, CancellationToken cancellationToken)
    {
        (FileStream? only, string busy) = TrapFile.Lock(folder);
        using FileStream? held = only;
        if (held is null)
        {
            await errors.WriteLineAsync($"Nothing was changed: {busy}".AsMemory(), cancellationToken).ConfigureAwait(false);
            return 1;
        }

        if (TrapFile.NameProblem(name) is { } wrong)
        {
            await errors.WriteLineAsync($"Not added: the trap name {wrong}. Choose a short plain name without spaces at the ends or invisible letters.".AsMemory(), cancellationToken).ConfigureAwait(false);
            return 2;
        }

        (IReadOnlyList<TrapEntry> traps, string? problem) = TrapFile.Read(folder);
        if (problem is not null)
        {
            await errors.WriteLineAsync($"Not added: {problem}".AsMemory(), cancellationToken).ConfigureAwait(false);
            return 1;
        }

        if (traps.Count >= TrapFile.MostTraps)
        {
            await errors.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Not added: {TrapFile.FileName} already has {TrapFile.MostTraps} traps, which is the most allowed. Remove one first with: agniweb trap remove \"<name>\"").AsMemory(), cancellationToken).ConfigureAwait(false);
            return 1;
        }

        if (traps.Any(one => one.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            await errors.WriteLineAsync($"Not added: a trap named \"{name}\" already exists. Choose another name, or remove it first with: agniweb trap remove \"{name}\"".AsMemory(), cancellationToken).ConfigureAwait(false);
            return 1;
        }

        string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(KeyBytes));
        string fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(key)));
        while (traps.Any(one => one.Fingerprint.Equals(fingerprint, StringComparison.Ordinal)))
        {
            key = Convert.ToHexString(RandomNumberGenerator.GetBytes(KeyBytes));
            fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(key)));
        }

        TrapEntry added = new(name, time.GetUtcNow(), fingerprint);
        try
        {
            TrapFile.Write(folder, [.. traps, added]);
        }
        catch (Exception writeProblem) when (writeProblem is IOException or UnauthorizedAccessException)
        {
            await errors.WriteLineAsync($"Not added: {writeProblem.Message}".AsMemory(), cancellationToken).ConfigureAwait(false);
            return 1;
        }

        await output.WriteLineAsync($"Trap key for \"{name}\": {key}".AsMemory(), cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync("Hide this key where only an intruder would look, for example in an old backup file, and never give it to anyone. " + (Restart + Doubt(folder)).AsMemory(), cancellationToken).ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> RemoveAsync(string folder, string name, TextWriter output, TextWriter errors, CancellationToken cancellationToken)
    {
        (FileStream? only, string busy) = TrapFile.Lock(folder);
        using FileStream? held = only;
        if (held is null)
        {
            await errors.WriteLineAsync($"Nothing was changed: {busy}".AsMemory(), cancellationToken).ConfigureAwait(false);
            return 1;
        }

        if (TrapFile.NameProblem(name.Replace('?', '.')) is { } wrong)
        {
            await errors.WriteLineAsync($"Not removed: the trap name {wrong}.".AsMemory(), cancellationToken).ConfigureAwait(false);
            return 2;
        }

        (IReadOnlyList<TrapEntry> traps, string? problem) = TrapFile.Read(folder);
        if (problem is not null)
        {
            await errors.WriteLineAsync($"Not removed: {problem}".AsMemory(), cancellationToken).ConfigureAwait(false);
            return 1;
        }

        TrapEntry? found = traps.FirstOrDefault(one => one.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (found is null)
        {
            await errors.WriteLineAsync($"Not removed: there is no trap named \"{name}\".".AsMemory(), cancellationToken).ConfigureAwait(false);
            return 1;
        }

        try
        {
            TrapFile.Write(folder, [.. traps.Where(one => !ReferenceEquals(one, found))]);
        }
        catch (Exception writeProblem) when (writeProblem is IOException or UnauthorizedAccessException)
        {
            await errors.WriteLineAsync($"Not removed: {writeProblem.Message}".AsMemory(), cancellationToken).ConfigureAwait(false);
            return 1;
        }

        await output.WriteLineAsync($"Removed trap \"{found.Name}\". {Restart}{Doubt(folder)}".AsMemory(), cancellationToken).ConfigureAwait(false);
        return 0;
    }
}
