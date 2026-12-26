using System.Text;
using System.Text.Json;
using Agni.Runtime;

namespace Agni.Web.Access;

internal sealed class AccountMessageRoute(
    Agni.Runtime.WebRoute route,
    Action<long, WebCall> read,
    Func<long, WebCall, Task> answer,
    Action<long, object?, WebCall> write,
    object? database,
    object? settings)
{
    public async Task<bool> SendAsync(OutgoingMessage message, CancellationToken cancellationToken)
    {
        IReadOnlyList<WebInput> inputs = route.Inputs;
        var texts = new string?[inputs.Count];
        var values = new object?[inputs.Count];
        for (int at = 0; at < inputs.Count; at++)
        {
            if (inputs[at].Source == WebInputSource.Json)
            {
                texts[at] = Json(message);
            }
            else
            {
                values[at] = string.Equals(inputs[at].Key, RouteParts.SettingsKey, StringComparison.Ordinal) ? settings : database;
            }
        }

        var reading = new RouteReading(texts, values, inputs);
        read(route.Number, reading);
        if (reading.Problems.Count > 0)
        {
            return false;
        }

        var call = new MessageCall(values);
        ContainedResult done = await ContainedWork.Run(() => answer(route.Number, call), cancellationToken, cancellationToken).ConfigureAwait(false);
        if (done.Ending != ContainedEnding.Finished || !call.Given)
        {
            return false;
        }

        var reply = new RouteReply();
        try
        {
            write(route.Number, call.Answer, reply);
        }
        catch (WebFailureException)
        {
            return false;
        }

        return reply.Answer is { Status: < 400 };
    }

    private static string Json(OutgoingMessage message)
    {
        using var memory = new MemoryStream();
        using (var json = new Utf8JsonWriter(memory))
        {
            json.WriteStartObject();
            json.WriteString("kind", message.Kind);
            json.WriteString("to", message.To);
            json.WriteString("subject", message.Subject);
            json.WriteString("text", message.Text);
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(memory.ToArray());
    }
}
