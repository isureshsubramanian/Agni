using System.Text;
using AgniWatch;
using Microsoft.AspNetCore.Http;

namespace AgniWeb.Front;

internal sealed class ServicePort(DataChannel channel, ApprovedActions approved)
{
    private static readonly UTF8Encoding Strict = new(false, true);
    private static readonly Refusal Denied = new(403, "This operation could not be completed.", Events.NotAllowed, "operation refused");
    private readonly Dictionary<string, ServiceRoute> routes = approved.Operations!.Endpoints()
        .ToDictionary(static route => route.Address.Name, StringComparer.Ordinal);

    internal IEnumerable<SiteAddress> Addresses => routes.Values.Select(static route => route.Address);

    internal ServiceRoute? Find(SiteAddress address) => routes.GetValueOrDefault(address.Name);

    internal async Task<bool> ReadyAsync(CancellationToken cancellationToken)
    {
        ServiceMessage ready = new(approved.RulesId, ServiceVerb.Ready, channel.Provider.ToString(), "", 0, null);
        var reply = await channel.ExchangeAsync(ready.Pack(default), cancellationToken).ConfigureAwait(false);
        return reply.Span is [1];
    }

    internal ServiceMessage? Request(ServiceRoute route, TestPerson? person, IHeaderDictionary headers, int size, string? selection)
    {
        if (person is null || approved.NumberFor(person) is not > 0)
        {
            return null;
        }

        if (route.Verb == ServiceVerb.Call)
        {
            return selection is not null && approved.AllowsCall(route.Name, selection)
                ? new(approved.RulesId, ServiceVerb.Call, selection, person.Name, approved.NumberFor(person), route.Name)
                : null;
        }

        bool file = route.Verb is ServiceVerb.Read or ServiceVerb.Remove;
        var ids = headers["Agni-File-Id"];
        var numbers = headers["Agni-Request-Number"];
        if (ids.Count != (file ? 1 : 0) || numbers.Count != (route.Verb == ServiceVerb.Submit ? 1 : 0))
        {
            return null;
        }

        ServiceMessage message = new(approved.RulesId, route.Verb, route.Name, person.Name,
            approved.NumberFor(person), file ? ids[0] : numbers.Count == 1 ? numbers[0] : null);
        return message.Valid(size) ? message : null;
    }

    internal async Task<(Refusal?, Reply?)> AnswerAsync(ServiceRoute route, ServiceMessage request,
        ReadOnlyMemory<byte> body, Proof proof, CancellationToken cancellationToken)
    {
        var answer = await channel.ExchangeAsync(request.Pack(body), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (route.Verb == ServiceVerb.Call && answer.Span is [2] or [3])
        {
            return answer.Span[0] == 3
                ? (new Refusal(502, "The change may have been made. Check with the service before trying again.",
                    Events.ProgramFailed, "outside result uncertain"), null)
                : (new Refusal(502, "The service did not complete the request.", Events.ProgramFailed, "outside request unavailable"), null);
        }

        if (answer.Span is [0])
        {
            return (Denied, null);
        }

        if (answer.IsEmpty || answer.Span[0] != 1 || answer.Length - 1 > route.MaximumReply)
        {
            return (ActionReads.InvalidAnswer, null);
        }

        var result = answer[1..];
        if (route.Verb == ServiceVerb.Read)
        {
            if (result.IsEmpty || FileDownload.GetHeaders(request.Value, new(request.Value, FileDownloadDecision.Allowed)) is not { } headers)
            {
                return (ActionReads.InvalidAnswer, null);
            }

            proof.Attachment = (headers, result);
            return (null, new Reply(200, ""));
        }

        string value = Strict.GetString(result.Span);
        return route.Verb switch
        {
            ServiceVerb.Call when DataCheck.CheckTaken(result, route.Address.Gives).Refusal is null => (null, new Reply(200, value)),
            ServiceVerb.Upload when StoredName.Valid(value) => (null, new Reply(201, $"{{\"file_id\":\"{value}\"}}")),
            ServiceVerb.Prepare when ServiceMessage.IsNumber(value) => (null, new Reply(200, $"{{\"request_number\":\"{value}\"}}")),
            ServiceVerb.Submit => (null, new Reply(value.Length == 0 ? 204 : 200, value)),
            ServiceVerb.Remove => (null, new Reply(204, "")),
            _ => (ActionReads.InvalidAnswer, null),
        };
    }
}
