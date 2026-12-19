using Agni.Lock;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.ImportanceFeedback.FeedbackKit;

namespace Agni.Tests.ImportanceFeedback;

internal static class ClearFlagTests
{
    [Test]
    private static async Task Clear_requests_update_only_eligible_flags(CancellationToken cancellationToken)
    {
        (string Label, string Folder, string[] Arguments, bool Important, int ExitCode, int RemainingFlags)[] rows =
        [
            ("unknown function", "clear-Unknown", ["--clear", "missing"], false, 1, 1),
            ("no flags for function", "clear-No_flags", ["--clear", "deposit"], false, 1, 1),
            ("clear", "clear-Clear", ["--clear", "withdraw"], false, 0, 0),
            ("optional name", "clear-Optional_name", ["--clear", "withdraw", "--by", "Asha"], false, 0, 0),
            ("blank name", "clear-Blank_name", ["--clear", "withdraw", "--by", " "], false, 1, 1),
            ("control character", "clear-Control_name", ["--clear", "withdraw", "--by", "A\nB"], false, 1, 1),
            ("approve refused", "clear-Approve_refused", ["--approve"], false, 1, 1),
            ("approve and clear", "clear-Separate", ["--clear", "withdraw", "--approve"], false, 1, 1),
            ("JSON", "clear-Json", ["--clear", "withdraw", "--json"], false, 0, 0),
            ("important function needs a name", "clear-Important_name_required", ["--clear", "withdraw"], true, 1, 1),
        ];
        foreach (var (label, folder, arguments, important, exitCode, remainingFlags) in rows)
        {
            using CliKit kit = await ApprovedBankAsync(folder, cancellationToken).ConfigureAwait(false);
            if (important)
            {
                await MarkImportantAsync(kit, cancellationToken, "withdraw").ConfigureAwait(false);
            }

            await ReReviewFile.FlagStopAsync(Path.Combine(kit.Folder, Bank), EnsuresStop, cancellationToken).ConfigureAwait(false);
            ProcessResult result = await kit.AgniAsync(cancellationToken, ["contracts", Bank, .. arguments]).ConfigureAwait(false);
            Check.Equal(exitCode, result.ExitCode, label + " exit code: " + result.Error);
            Check.Equal(remainingFlags, (await FlagsAsync(kit, cancellationToken).ConfigureAwait(false)).Length, label + " remaining flags");
        }
    }

    [Test]
    private static async Task Clearing_preserves_other_functions_and_the_approved_sheet(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedBankAsync("clear-isolation", cancellationToken).ConfigureAwait(false);
        string path = Path.Combine(kit.Folder, Bank);
        await ReReviewFile.FlagStopAsync(path, EnsuresStop, cancellationToken).ConfigureAwait(false);
        await ReReviewFile.FlagStopAsync(path, "Agni stopped the program: the caller broke the promise requires amount > 0 of deposit at feedback-bank.agni:20:5", cancellationToken).ConfigureAwait(false);
        string before = await BaselineAsync(kit, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", Bank, "--clear", "withdraw").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "cleared");
        var flags = await FlagsAsync(kit, cancellationToken).ConfigureAwait(false);
        Check.Equal(1, flags.Length, "other function stays flagged");
        Check.Equal("deposit", flags[0].GetProperty("function").GetString(), "remaining function");
        using var old = System.Text.Json.JsonDocument.Parse(before);
        using var now = System.Text.Json.JsonDocument.Parse(await BaselineAsync(kit, cancellationToken).ConfigureAwait(false));
        Check.True(System.Text.Json.JsonElement.DeepEquals(old.RootElement.GetProperty("functions"), now.RootElement.GetProperty("functions")), "approved sheet unchanged");
    }
}
