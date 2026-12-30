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
    private readonly Dictionary<string, ReviewedCall> clients;

    internal ReviewedServiceEndpoint(ApprovedActions approved, RowProvider provider,
        Dictionary<string, ReviewedFileService> files, Dictionary<string, ReviewedRequestService> changes,
        Dictionary<string, ReviewedCall> clients)
    {
        this.approved = approved;
        this.provider = provider;
        this.files = files;
        this.changes = changes;
        this.clients = clients;
    }

    public async Task ServeOnceAsync(Stream input, Stream output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        var (tag, packet) = await TaggedFrame.ReadAsync(input, cancellationToken).ConfigureAwait(false);
        var (message, body) = ServiceMessage.Read(packet);
        if (message is { Verb: ServiceVerb.Call })
        {
            await DataEndpoint.WithSignalAsync(input, output, tag, new CallResult(CallState.Unavailable),
                stop => CallAsync(message, body, stop), WriteCallAsync, cancellationToken).ConfigureAwait(false);
            return;
        }

        await DataEndpoint.WithSignalAsync<ReadOnlyMemory<byte>?>(input, output, tag, null,
            stop => DispatchAsync(message, body, stop), WriteAsync, cancellationToken).ConfigureAwait(false);
    }

    private Task<CallResult> CallAsync(ServiceMessage request, ReadOnlyMemory<byte> body, CancellationToken cancellationToken) =>
        request.Review == approved.RulesId && approved.MatchesActor(request.Actor, request.Person)
            && request.Value is { } route && approved.AllowsCall(route, request.Name)
            && clients.TryGetValue(request.Name, out var client)
            ? client.SendAsync(body, cancellationToken) : Task.FromResult(new CallResult(CallState.Unavailable));

    private static Task WriteCallAsync(Stream output, ReadOnlyMemory<byte> tag, CallResult result, CancellationToken cancellationToken)
    {
        if (result is { State: CallState.Complete, Body: { } text })
        {
            return WriteAsync(output, tag, Encoding.UTF8.GetBytes(text), cancellationToken);
        }

        byte code = result.State == CallState.Uncertain ? (byte)3 : (byte)2;
        return TaggedFrame.WriteAsync(output, tag, new byte[] { code }, cancellationToken);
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
