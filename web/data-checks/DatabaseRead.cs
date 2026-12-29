using System.Buffers;
using System.Data;
using System.Data.Common;
using System.Text;
using System.Text.Json;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

internal sealed class DatabaseRead(RowProvider provider, OpenDataConnectionAsync open, IReadOnlyDictionary<string, string> policies)
{
    internal async Task<string?> FetchAsync(CheckedOperation operation, long? actor, IReadOnlyList<object> values, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using DbConnection connection = await open(actor, cancellationToken).ConfigureAwait(false);
        if (!await DatabaseCommands.HasRuleAsync(connection, null, provider, operation.Table, policies.GetValueOrDefault(operation.Table),
            false, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidDataException("The independent record policy could not be verified.");
        }

        await using DbCommand command = DatabaseCommands.Prepare(connection, null, provider, operation.Sent, values);
        return await ReadOneAsync(command, operation, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<string?> ReadOneAsync(DbCommand command, CheckedOperation operation, CancellationToken cancellationToken)
    {
        await using DbDataReader reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken).ConfigureAwait(false);
        if (reader.FieldCount != operation.Output.Length)
        {
            throw new InvalidDataException("Unexpected field count.");
        }

        string? row = null;
        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            ArrayBufferWriter<byte> buffer = new();
            using Utf8JsonWriter writer = new(buffer);
            writer.WriteStartObject();
            for (int i = 0; i < operation.Output.Length; i++)
            {
                Field field = operation.Output[i];
                if (reader.GetName(i) != field.Name || await reader.IsDBNullAsync(i, cancellationToken).ConfigureAwait(false))
                {
                    throw new InvalidDataException("The returned fields did not match the checked projection.");
                }

                await WriteFieldAsync(reader, i, field, writer, cancellationToken).ConfigureAwait(false);
                if (writer.BytesCommitted + writer.BytesPending > Frame.Most)
                {
                    throw new InvalidDataException("The record is too large.");
                }
            }

            writer.WriteEndObject();
            writer.Flush();
            row = Encoding.UTF8.GetString(buffer.WrittenSpan);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidDataException("More than one record.");
            }
        }

        if (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidDataException("Unexpected result set.");
        }

        return row;
    }

    private async Task WriteFieldAsync(DbDataReader reader, int index, Field field, Utf8JsonWriter writer, CancellationToken cancellationToken)
    {
        if (field.Kind == Field.TextKind && reader.GetFieldType(index) == typeof(string))
        {
            int limit = (int)Math.Min(field.Most, Frame.Most);
            string text = await ColumnReader.ReadTextAsync(reader, index, limit, Frame.Most, cancellationToken).ConfigureAwait(false);
            writer.WriteString(field.Name, text);
            return;
        }

        object value = await reader.GetFieldValueAsync<object>(index, cancellationToken).ConfigureAwait(false);
        switch (field.Kind, value)
        {
            case (Field.NumberKind, long number):
                writer.WriteNumber(field.Name, number);
                return;
            case (Field.NumberKind, int number):
                writer.WriteNumber(field.Name, number);
                return;
            case (Field.YesNoKind, bool flag):
                writer.WriteBoolean(field.Name, flag);
                return;
            case (Field.YesNoKind, long bit) when provider == RowProvider.Sqlite && bit is 0 or 1:
                writer.WriteBoolean(field.Name, bit == 1);
                return;
            default:
                throw new InvalidDataException("Unexpected field type.");
        }
    }
}
