using System.Text;
using AgniWeb.Front;
using Microsoft.AspNetCore.DataProtection;

namespace AgniWeb.Data.Checks;

public sealed record PrivateFiles(string WebRoot, IPrivateObjects Storage, ScanFileAsync Scan, AuthorizedOwnerAsync Authorize);

public sealed record PrivateChange(IDataProtectionProvider Protection, CheckChangeAsync Check, ApplyChangeAsync Apply);

public sealed class ReviewedServiceEndpoint
{
    private readonly ApprovedActions approved;
    private readonly RowProvider provider;
    private readonly Dictionary<string, ReviewedFileService> files;
    private readonly Dictionary<string, ReviewedRequestService> changes;

    internal ReviewedServiceEndpoint(ApprovedActions approved, RowProvider provider,
        Dictionary<string, ReviewedFileService> files, Dictionary<string, ReviewedRequestService> changes)
    {
        this.approved = approved;
        this.provider = provider;
        this.files = files;
        this.changes = changes;
    }

    public async Task ServeOnceAsync(Stream input, Stream output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        var (tag, packet) = await TaggedFrame.ReadAsync(input, cancellationToken).ConfigureAwait(false);
        var (message, body) = ServiceMessage.Read(packet);
        await DataEndpoint.WithSignalAsync<ReadOnlyMemory<byte>?>(input, output, tag, null,
            stop => DispatchAsync(message, body, stop), WriteAsync, cancellationToken).ConfigureAwait(false);
    }

    private static Task WriteAsync(Stream output, ReadOnlyMemory<byte> tag, ReadOnlyMemory<byte>? result, CancellationToken cancellationToken)
    {
        if (result is not { } data || data.Length > ServiceMessage.BodyLimit)
        {
            return TaggedFrame.WriteAsync(output, tag, new byte[] { 0 }, cancellationToken);
        }

        byte[] answer = new byte[data.Length + 1];
        answer[0] = 1;
        data.CopyTo(answer.AsMemory(1));
        return TaggedFrame.WriteAsync(output, tag, answer, cancellationToken);
    }

    private async Task<ReadOnlyMemory<byte>?> DispatchAsync(ServiceMessage? message, ReadOnlyMemory<byte> body,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (message is null || message.Review != approved.RulesId)
        {
            return null;
        }

        if (message.Verb == ServiceVerb.Ready)
        {
            return message.Name == provider.ToString() ? ReadOnlyMemory<byte>.Empty : null;
        }

        long actor = message.Person;
        if (!approved.MatchesActor(message.Actor, actor))
        {
            return null;
        }

        if (changes.TryGetValue(message.Name, out var change))
        {
            string? answer = message.Verb switch
            {
                ServiceVerb.Prepare => change.Prepare(actor),
                ServiceVerb.Submit => await change.SubmitAsync(actor, message.Value!, body, cancellationToken).ConfigureAwait(false),
                _ => null,
            };

            if (answer is not null)
            {
                return Encoding.UTF8.GetBytes(answer);
            }
        }
        else if (files.TryGetValue(message.Name, out var file))
        {
            switch (message.Verb)
            {
                case ServiceVerb.Upload:
                    await using (MemoryStream source = new(body.ToArray(), writable: false))
                    {
                        var id = await file.UploadAsync(actor, source, body.Length, cancellationToken).ConfigureAwait(false);
                        if (id is not null)
                        {
                            return Encoding.ASCII.GetBytes(id);
                        }
                    }

                    break;
                case ServiceVerb.Read:
                    return (await file.ReadAsync(actor, message.Value!, cancellationToken).ConfigureAwait(false))?.Content;
                case ServiceVerb.Remove:
                    if (await file.RemoveAsync(actor, message.Value!, cancellationToken).ConfigureAwait(false))
                    {
                        return ReadOnlyMemory<byte>.Empty;
                    }

                    break;
            }
        }

        return null;
    }
}
