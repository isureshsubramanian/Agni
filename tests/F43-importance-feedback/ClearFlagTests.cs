using Agni.Lock;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.ImportanceFeedback.FeedbackKit;

namespace Agni.Tests.ImportanceFeedback;

internal static class ClearFlagTests
{
    [Test]
    private static async Task Unknown(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedBankAsync("clear-Unknown", cancellationToken).ConfigureAwait(false);
        await ReReviewFile.FlagStopAsync(Path.Combine(kit.Folder, Bank), EnsuresStop, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", Bank, "--clear", "missing").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code: " + result.Error);
        Check.Equal(1, (await FlagsAsync(kit, cancellationToken).ConfigureAwait(false)).Length, "remaining flags");
    }

    [Test]
    private static async Task No_flags(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedBankAsync("clear-No_flags", cancellationToken).ConfigureAwait(false);
        await ReReviewFile.FlagStopAsync(Path.Combine(kit.Folder, Bank), EnsuresStop, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", Bank, "--clear", "deposit").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code: " + result.Error);
        Check.Equal(1, (await FlagsAsync(kit, cancellationToken).ConfigureAwait(false)).Length, "remaining flags");
    }

    [Test]
    private static async Task Clear(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedBankAsync("clear-Clear", cancellationToken).ConfigureAwait(false);
        await ReReviewFile.FlagStopAsync(Path.Combine(kit.Folder, Bank), EnsuresStop, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", Bank, "--clear", "withdraw").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code: " + result.Error);
        Check.Equal(0, (await FlagsAsync(kit, cancellationToken).ConfigureAwait(false)).Length, "remaining flags");
    }

    [Test]
    private static async Task Optional_name(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedBankAsync("clear-Optional_name", cancellationToken).ConfigureAwait(false);
        await ReReviewFile.FlagStopAsync(Path.Combine(kit.Folder, Bank), EnsuresStop, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", Bank, "--clear", "withdraw", "--by", "Asha").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code: " + result.Error);
        Check.Equal(0, (await FlagsAsync(kit, cancellationToken).ConfigureAwait(false)).Length, "remaining flags");
    }

    [Test]
    private static async Task Blank_name(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedBankAsync("clear-Blank_name", cancellationToken).ConfigureAwait(false);
        await ReReviewFile.FlagStopAsync(Path.Combine(kit.Folder, Bank), EnsuresStop, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", Bank, "--clear", "withdraw", "--by", " ").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code: " + result.Error);
        Check.Equal(1, (await FlagsAsync(kit, cancellationToken).ConfigureAwait(false)).Length, "remaining flags");
    }

    [Test]
    private static async Task Control_name(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedBankAsync("clear-Control_name", cancellationToken).ConfigureAwait(false);
        await ReReviewFile.FlagStopAsync(Path.Combine(kit.Folder, Bank), EnsuresStop, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", Bank, "--clear", "withdraw", "--by", "A\nB").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code: " + result.Error);
        Check.Equal(1, (await FlagsAsync(kit, cancellationToken).ConfigureAwait(false)).Length, "remaining flags");
    }

    [Test]
    private static async Task Approve_refused(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedBankAsync("clear-Approve_refused", cancellationToken).ConfigureAwait(false);
        await ReReviewFile.FlagStopAsync(Path.Combine(kit.Folder, Bank), EnsuresStop, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", Bank, "--approve").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code: " + result.Error);
        Check.Equal(1, (await FlagsAsync(kit, cancellationToken).ConfigureAwait(false)).Length, "remaining flags");
    }

    [Test]
    private static async Task Separate(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedBankAsync("clear-Separate", cancellationToken).ConfigureAwait(false);
        await ReReviewFile.FlagStopAsync(Path.Combine(kit.Folder, Bank), EnsuresStop, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", Bank, "--clear", "withdraw", "--approve").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code: " + result.Error);
        Check.Equal(1, (await FlagsAsync(kit, cancellationToken).ConfigureAwait(false)).Length, "remaining flags");
    }

    [Test]
    private static async Task Json(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedBankAsync("clear-Json", cancellationToken).ConfigureAwait(false);
        await ReReviewFile.FlagStopAsync(Path.Combine(kit.Folder, Bank), EnsuresStop, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", Bank, "--clear", "withdraw", "--json").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code: " + result.Error);
        Check.Equal(0, (await FlagsAsync(kit, cancellationToken).ConfigureAwait(false)).Length, "remaining flags");
    }

    [Test]
    private static async Task Important_name_required(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedBankAsync("clear-Important_name_required", cancellationToken).ConfigureAwait(false);
        await MarkImportantAsync(kit, cancellationToken, "withdraw").ConfigureAwait(false);
        await ReReviewFile.FlagStopAsync(Path.Combine(kit.Folder, Bank), EnsuresStop, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", Bank, "--clear", "withdraw").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code: " + result.Error);
        Check.Equal(1, (await FlagsAsync(kit, cancellationToken).ConfigureAwait(false)).Length, "remaining flags");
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
