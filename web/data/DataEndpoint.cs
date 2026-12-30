using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using AgniWeb.Operations;

namespace AgniWeb.Data;

public sealed class RowPolicyRefusalException() : Exception("The database reported an independent row policy refusal.");

internal enum Source { Input, Actor, Limit, Role }

internal sealed record Slot(Source From, Field? Input = null)
{
    internal object? Read(JsonElement value, long? actor, long limit)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number))
        {
            return From switch
            {
                Source.Actor when actor == number => number,
                Source.Limit when limit == number => number,
                Source.Role when actor.HasValue && number is 0 or 1 => number,
                Source.Input when Input is { Kind: Field.NumberKind } && number >= Input.Least && number <= Input.Most => number,
                _ => null,
            };
        }

        if (From == Source.Input && Input is { Kind: Field.YesNoKind } && value.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return value.GetBoolean();
        }

        if (From != Source.Input || Input is not { Kind: Field.TextKind } || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        string text = value.GetString()!;
        int length = 0;
        foreach (Rune letter in text.EnumerateRunes())
        {
            if ((Rune.IsControl(letter) && letter.Value is not ('\t' or '\n' or '\r'))
                || (letter.Value & 0xFFFE) == 0xFFFE || letter.Value is >= 0xFDD0 and <= 0xFDEF)
            {
                return null;
            }

            length++;
        }

        return length >= Input.Least && length <= Input.Most ? text : null;
    }
}

internal sealed record DataOperation(string Action, string CommandId, bool NeedsActor, long MostRows, ImmutableArray<Slot> Slots,
    Func<long?, long, IReadOnlyList<object>, string?, CancellationToken, Task<string[]?>> Run);

internal sealed class DataEndpoint(IEnumerable<DataOperation> reviewed)
{
    internal static int RowBudget { get; } = Frame.Most - TaggedFrame.TagBytes
        - JsonSerializer.SerializeToUtf8Bytes(new DataReply(true, []), DataJson.Default.DataReply).Length;

    private static readonly DataReply Refused = new(false, []);
    private readonly FrozenDictionary<string, DataOperation> operations =
        reviewed.ToDictionary(static item => item.Action, StringComparer.Ordinal).ToFrozenDictionary(StringComparer.Ordinal);

    internal async Task ServeOnceAsync(Stream input, Stream output, CancellationToken cancellationToken)
    {
        (ReadOnlyMemory<byte> tag, ReadOnlyMemory<byte> content) = await TaggedFrame.ReadAsync(input, cancellationToken).ConfigureAwait(false);
        DataCall? call;
        try
        {
            call = JsonSerializer.Deserialize(content.Span, DataJson.Default.DataCall);
        }
        catch (JsonException)
        {
            call = null;
        }

        if (call is not { ExpectsSignal: true })
        {
            DataReply answer = call is null ? Refused : await RunAsync(call, cancellationToken).ConfigureAwait(false);
            await WriteAsync(output, tag, answer, cancellationToken).ConfigureAwait(false);
            return;
        }

        await WithSignalAsync(input, output, tag, Refused, stop => RunAsync(call, stop), WriteAsync, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task WithSignalAsync<T>(Stream input, Stream output, ReadOnlyMemory<byte> tag, T refused,
        Func<CancellationToken, Task<T>> run,
        Func<Stream, ReadOnlyMemory<byte>, T, CancellationToken, Task> write, CancellationToken cancellationToken)
    {
        using CancellationTokenSource channel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        channel.CancelAfter(TimeSpan.FromSeconds(300));
        using CancellationTokenSource work = CancellationTokenSource.CreateLinkedTokenSource(channel.Token);
        bool ready = false;
        Task terminal = ReadSignalAsync(channel.Token);
        try
        {
            T reply;
            try
            {
                work.Token.ThrowIfCancellationRequested();
                reply = await run(work.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (work.IsCancellationRequested)
            {
                reply = refused;
            }

            channel.Token.ThrowIfCancellationRequested();
            if (work.IsCancellationRequested)
            {
                await terminal.ConfigureAwait(false);
                reply = refused;
            }

            Volatile.Write(ref ready, true);
            await write(output, tag, reply, channel.Token).ConfigureAwait(false);
            await terminal.ConfigureAwait(false);
        }
        finally
        {
            if (!terminal.IsCompletedSuccessfully)
            {
                await channel.CancelAsync().ConfigureAwait(false);
                await terminal.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }

        async Task ReadSignalAsync(CancellationToken stop)
        {
            bool received = false;
            try
            {
                Task<byte[]> reading = Frame.ReadAsync(input, TaggedFrame.TagBytes + 1, stop);
                byte[] frame = await reading.WaitAsync(stop).ConfigureAwait(false);
                if (frame.Length != TaggedFrame.TagBytes + 1 || !tag.Span.SequenceEqual(frame.AsSpan(0, TaggedFrame.TagBytes)))
                {
                    throw new InvalidDataException("The control message does not match the operation.");
                }

                received = (DataSignal)frame[^1] == DataSignal.Received && Volatile.Read(ref ready);
                if (!received && (DataSignal)frame[^1] != DataSignal.Stop)
                {
                    throw new InvalidDataException("Unexpected control message.");
                }
            }
            finally
            {
                if (!received)
                {
                    await work.CancelAsync().ConfigureAwait(false);
                }
            }
        }
    }

    private async Task<DataReply> RunAsync(DataCall call, CancellationToken cancellationToken)
    {
        try
        {
            return await DispatchAsync(call, cancellationToken).ConfigureAwait(false);
        }
        catch (RowPolicyRefusalException)
        {
            return Refused with { PolicyRefused = true };
        }
        catch (JsonException)
        {
            return Refused;
        }
    }

    private static async Task WriteAsync(Stream output, ReadOnlyMemory<byte> tag, DataReply reply, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        byte[] answer = JsonSerializer.SerializeToUtf8Bytes(reply, DataJson.Default.DataReply);
        if (answer.Length > Frame.Most - TaggedFrame.TagBytes)
        {
            answer = JsonSerializer.SerializeToUtf8Bytes(Refused, DataJson.Default.DataReply);
        }

        await TaggedFrame.WriteAsync(output, tag, answer, cancellationToken).ConfigureAwait(false);
    }

    private async Task<DataReply> DispatchAsync(DataCall call, CancellationToken cancellationToken)
    {
        if (!operations.TryGetValue(call.Action, out DataOperation? plan) || plan.CommandId != call.CommandId
            || call.CommandId.Length != 64 || !call.CommandId.All(char.IsAsciiHexDigitLower)
            || call.GuestProof is not null && !DataCall.HasProof(call.GuestProof)
            || call.Actor is <= 0 || plan.NeedsActor && call.Actor is null
            || call.Limit < 0 || call.Limit > plan.MostRows || call.Limit == 0 && plan.MostRows != 0
            || plan.Slots.Length != call.Values.Length)
        {
            return Refused;
        }

        object[] arguments = new object[call.Values.Length];
        for (int i = 0; i < arguments.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (plan.Slots[i].Read(call.Values[i], call.Actor, call.Limit) is not { } value)
            {
                return Refused;
            }

            arguments[i] = value;
        }

        cancellationToken.ThrowIfCancellationRequested();
        string[]? rows = await plan.Run(call.Actor, call.Limit, arguments, call.GuestProof, cancellationToken).ConfigureAwait(false);
        return rows is not null && rows.LongLength <= call.Limit && Array.TrueForAll(rows, static row => row is not null)
            ? new DataReply(true, rows) : Refused;
    }
}
