using System.Data.Common;
using System.Text;
using AgniWeb.Front;
using Microsoft.AspNetCore.DataProtection;

namespace AgniWeb.Data.Checks;

public delegate Task<bool> CheckChangeAsync(DbTransaction transaction, long person, string input, CancellationToken cancellationToken);
public delegate Task<string?> ApplyChangeAsync(DbTransaction transaction, long person, string input, CancellationToken cancellationToken);

public sealed class ReviewedRequestService
{
    private readonly ReviewedOperations operations;
    private readonly OperationStore.Operation operation;
    private readonly SiteAddress route;
    private readonly RequestNumbers numbers;
    private readonly CheckChangeAsync check;
    private readonly ApplyChangeAsync apply;
    private static readonly UTF8Encoding Strict = new(false, true);

    private ReviewedRequestService(ReviewedOperations operations, OperationStore.Operation operation, SiteAddress route,
        IDataProtectionProvider protection, CheckChangeAsync check, ApplyChangeAsync apply)
    {
        this.operations = operations;
        this.operation = operation;
        this.route = route;
        this.check = check;
        this.apply = apply;
        numbers = new(protection.CreateProtector(route.Name), operations.Application, operation, TimeProvider.System);
    }

    internal static ReviewedRequestService? Open(ReviewedOperations operations, Guid operationId, SiteAddress approved,
        TimeSpan retention, int maximumAnswerBytes, IDataProtectionProvider protection, CheckChangeAsync check, ApplyChangeAsync apply)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(approved);
        ArgumentNullException.ThrowIfNull(protection);
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(apply);
        var now = DateTimeOffset.UtcNow;
        if (operationId == Guid.Empty || maximumAnswerBytes is < 0 or > Frame.Most
            || SavedLifetime.End(now, retention, now) is null || approved.Access != SiteAddress.SignedIn
            || approved.Method is not ("POST" or "PATCH" or "PUT" or "DELETE") || approved.MostBytes is < 0 or > Frame.Most
            || approved.Takes is null || approved.Gives is null)
        {
            return null;
        }

        SiteAddress route = approved with { Takes = approved.Takes.ToArray(), Gives = approved.Gives.ToArray() };
        return SiteCheck.Judge(new Site(0, [route], []), new Settings()).Count == 0
            ? new(operations, new(operationId, retention, maximumAnswerBytes), route, protection, check, apply) : null;
    }

    public string? Prepare(long verifiedPerson) => operations.History.CanWrite ? numbers.Issue(verifiedPerson) : null;

    public async Task<string?> SubmitAsync(long verifiedPerson, string number, ReadOnlyMemory<byte> body,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!operations.History.CanWrite || body.Length > route.MostBytes
            || numbers.Verify(verifiedPerson, number) is not { } request
            || DataCheck.CheckTaken(body, route.Takes) is not { Refusal: null } input)
        {
            return null;
        }

        async Task<bool> AllowedAsync(DbTransaction transaction, CancellationToken token) =>
            operations.History.CanWrite && await check(transaction, verifiedPerson, input.Clean, token).ConfigureAwait(false)
                && operations.History.CanWrite;

        async Task<byte[]?> ApplyAsync(DbTransaction transaction, CancellationToken token)
        {
            string? answer = await apply(transaction, verifiedPerson, input.Clean, token).ConfigureAwait(false);
            if (answer is null || answer.Length > operation.MostBytes)
            {
                return null;
            }

            try
            {
                if (Strict.GetByteCount(answer) > operation.MostBytes)
                {
                    return null;
                }
            }
            catch (EncoderFallbackException)
            {
                return null;
            }

            var output = DataCheck.CheckGiven(answer, route.Gives);
            return output.Right && output.Detail.Length == 0 ? Strict.GetBytes(output.Clean) : null;
        }

        byte[]? result = await operations.Store.OnceAsync(operation, request, Strict.GetBytes(input.Clean),
            AllowedAsync, ApplyAsync, cancellationToken).ConfigureAwait(false);
        if (result is null)
        {
            return null;
        }

        var validated = DataCheck.CheckTaken(result, route.Gives);
        return validated.Refusal is null ? validated.Clean : null;
    }
}
