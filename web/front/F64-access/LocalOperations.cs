using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgniWeb.Operations;

namespace AgniWeb.Front;

internal sealed class PolicyStoppedException : Exception;

internal sealed class LocalOperations(RowProvider provider, IReadOnlyDictionary<string, string> reviewed,
    Func<byte[], CancellationToken, Task<ReadOnlyMemory<byte>>> exchange) : IApprovedOperations
{
    private readonly Dictionary<string, string> commands = new(reviewed, StringComparer.Ordinal);

    internal LocalOperations(RowProvider provider, IReadOnlyDictionary<string, string> reviewed, Func<CancellationToken, Task<Stream>> open)
        : this(provider, reviewed, async (payload, stop) =>
        {
            await using Stream pipe = await open(stop).ConfigureAwait(false);
            return await ExchangeAsync(pipe, pipe, payload, stop).ConfigureAwait(false);
        })
    {
    }

    public RowProvider Provider { get; } = provider;

    internal static string CommandId(RowProvider provider, string action, string text, bool changes)
    {
        string shape = $"v1\n{provider}\n{action}\n{(changes ? "change" : "read")}\n{text}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(shape)));
    }

    internal bool Matches(ApprovedActions actions)
    {
        int count = 0;
        foreach (RowAction action in actions.Actions)
        {
            if (ActionSql.Describe(action, Provider) is not { } sql || !IsReviewed(sql.Name, sql.Text, sql.Changes))
            {
                return false;
            }

            count++;
        }

        return count > 0 && commands.Count == count;
    }

    public bool IsReviewed(string action, string text, bool changes) =>
        commands.TryGetValue(action, out string? expected) && expected == CommandId(Provider, action, text, changes);

    public async Task<IReadOnlyList<string>?> ExecuteAsync(ActionSql command, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsReviewed(command.Name, command.Text, command.Changes))
        {
            return null;
        }

        DataCall call = new(command.Name, commands[command.Name], command.Actor, command.Limit, [.. command.Values.Select(Encode)])
        {
            GuestProof = command.GuestProof,
        };
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(call, DataJson.Default.DataCall);
        if (payload.Length > Frame.Most - TaggedFrame.TagBytes)
        {
            return null;
        }

        try
        {
            ReadOnlyMemory<byte> content = await exchange(payload, cancellationToken).ConfigureAwait(false);
            return Decode(content, command.Limit);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    internal static async Task<ReadOnlyMemory<byte>> ExchangeAsync(Stream input, Stream output, byte[] payload,
        CancellationToken cancellationToken)
    {
        byte[] tag = RandomNumberGenerator.GetBytes(TaggedFrame.TagBytes);
        await TaggedFrame.WriteAsync(output, tag, payload, cancellationToken).ConfigureAwait(false);
        (ReadOnlyMemory<byte> received, ReadOnlyMemory<byte> content) = await TaggedFrame.ReadAsync(input, cancellationToken).ConfigureAwait(false);
        return received.Span.SequenceEqual(tag) ? content : throw new InvalidDataException("The reply belongs to another operation.");
    }

    private string[]? Decode(ReadOnlyMemory<byte> content, long limit)
    {
        DataReply? answer = JsonSerializer.Deserialize(content.Span, DataJson.Default.DataReply);
        if (answer is { PolicyRefused: true })
        {
            if (!answer.Completed && answer.Rows.Length == 0 && Provider != RowProvider.Sqlite)
            {
                throw new PolicyStoppedException();
            }

            return null;
        }

        return answer is { Completed: true } && answer.Rows.LongLength <= limit
            && Array.TrueForAll(answer.Rows, static row => row is not null) ? answer.Rows : null;
    }

    private static JsonElement Encode(object value) => value switch
    {
        long number => JsonSerializer.SerializeToElement(number, DataJson.Default.Int64),
        bool flag => JsonSerializer.SerializeToElement(flag, DataJson.Default.Boolean),
        string text => JsonSerializer.SerializeToElement(text, DataJson.Default.String),
        _ => throw new InvalidDataException("A command has an unsupported value kind."),
    };
}
