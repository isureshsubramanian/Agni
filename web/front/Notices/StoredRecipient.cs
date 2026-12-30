using System.Diagnostics.CodeAnalysis;
using System.Net.Mail;

namespace AgniWeb.Front;

internal enum StoredRecipientStatus
{
    Missing = 0,
    Empty,
    Multiple,
    Mismatched,
    Malformed,
    Selected
}

internal readonly struct StoredRecipientAddress(string? accountId, string? address)
{
    public string? AccountId { get; } = accountId;

    public string? Address { get; } = address;
}

internal sealed class StoredRecipientResult
{
    private StoredRecipientResult(StoredRecipientStatus status, string? address)
    {
        Status = status;
        Address = address;
    }

    public StoredRecipientStatus Status { get; }

    public string? Address { get; }

    [MemberNotNullWhen(true, nameof(Address))]
    public bool IsSelected => Status == StoredRecipientStatus.Selected && Address is not null;

    internal static StoredRecipientResult Select(string address) =>
        new(StoredRecipientStatus.Selected, address);

    internal static StoredRecipientResult Fail(StoredRecipientStatus status) =>
        new(status, null);
}

internal static class StoredRecipient
{
    public static StoredRecipientResult Select(
        string trustedAccountId,
        IReadOnlyList<StoredRecipientAddress>? storedAddresses)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(trustedAccountId);

        if (storedAddresses is null || storedAddresses.Count == 0)
        {
            return StoredRecipientResult.Fail(StoredRecipientStatus.Missing);
        }

        if (storedAddresses.Count > 1)
        {
            return StoredRecipientResult.Fail(StoredRecipientStatus.Multiple);
        }

        StoredRecipientAddress stored = storedAddresses[0];

        if (!string.Equals(trustedAccountId, stored.AccountId, StringComparison.Ordinal))
        {
            return StoredRecipientResult.Fail(StoredRecipientStatus.Mismatched);
        }

        string? address = stored.Address;

        if (string.IsNullOrWhiteSpace(address))
        {
            return StoredRecipientResult.Fail(StoredRecipientStatus.Empty);
        }

        if (address.AsSpan().ContainsAny(',', ';'))
        {
            return StoredRecipientResult.Fail(StoredRecipientStatus.Multiple);
        }

        return IsSingleBareAddress(address)
            ? StoredRecipientResult.Select(address)
            : StoredRecipientResult.Fail(StoredRecipientStatus.Malformed);
    }

    private static bool IsSingleBareAddress(string address) =>
        !address.Any(static c => char.IsWhiteSpace(c) || char.IsControl(c))
        && MailAddress.TryCreate(address, out MailAddress? parsed)
        && string.Equals(parsed.Address, address, StringComparison.Ordinal);
}
