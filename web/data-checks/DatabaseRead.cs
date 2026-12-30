using System.Buffers;
using System.Data;
using System.Data.Common;
using System.Text;
using System.Text.Json;
using AgniWatch;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

internal sealed class DatabaseRead(RowProvider provider, OpenDataConnectionAsync open, IReadOnlyDictionary<string, string> policies,
    FieldProtection.Operation? protection = null)
{
    internal async Task<string[]> FetchAsync(CheckedOperation operation, long? actor, long limit, IReadOnlyList<object> values, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using DbConnection connection = await open(actor, cancellationToken).ConfigureAwait(false);
        if (!await DatabaseCommands.HasRuleAsync(connection, null, provider, operation.Table, policies.GetValueOrDefault(operation.Table),
            operation.Effect, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidDataException("The independent record policy could not be verified.");
        }

        await using DbCommand command = DatabaseCommands.Prepare(connection, null, provider, operation.Sent, values);
        return await ReadAsync(command, operation, limit, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<string[]> ReadAsync(DbCommand command, CheckedOperation operation, long limit, CancellationToken cancellationToken)
    {
        await using DbDataReader reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken).ConfigureAwait(false);
        if (reader.FieldCount != operation.Output.Length)
        {
            throw new InvalidDataException("Unexpected field count.");
        }

        List<string> rows = [];
        int remaining = DataEndpoint.RowBudget;
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (rows.Count >= limit)
            {
                throw new InvalidDataException("The database exceeded the approved row limit.");
            }

            string row = await ReadRowAsync(reader, operation, cancellationToken).ConfigureAwait(false);
            remaining -= rows.Count == 0 ? 2 : 3;
            if (row.Length > remaining || (remaining -= JsonEncodedText.Encode(row).EncodedUtf8Bytes.Length) < 0)
            {
                throw new InvalidDataException("The result is too large.");
            }

            rows.Add(row);
        }

        if (operation.Effect.IsTotal && rows.Count != 1)
        {
            throw new InvalidDataException("Expected one total.");
        }

        if (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidDataException("Unexpected result set.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        return [.. rows];
    }

    private async Task<string> ReadRowAsync(DbDataReader reader, CheckedOperation operation, CancellationToken cancellationToken)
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

            await WriteFieldAsync(reader, i, operation.Table, field, writer, cancellationToken).ConfigureAwait(false);
            if (writer.BytesCommitted + writer.BytesPending > Frame.Most)
            {
                throw new InvalidDataException("The record is too large.");
            }
        }

        writer.WriteEndObject();
        writer.Flush();
        string row = Encoding.UTF8.GetString(buffer.WrittenSpan);
        var (clean, valid, detail) = DataCheck.CheckGiven(row, operation.Output);
        return valid && detail.Length == 0 ? clean : throw new InvalidDataException("Unexpected field value.");
    }

    private async Task WriteFieldAsync(DbDataReader reader, int index, string table, Field field, Utf8JsonWriter writer, CancellationToken cancellationToken)
    {
        if (field.Kind == Field.TextKind && reader.GetFieldType(index) == typeof(string))
        {
            int limit = (int)Math.Min(field.Most, Frame.Most);
            if (protection is not null && protection.Includes(table, field))
            {
                int stored = FieldCipher.StoredLimit(Math.Max(1, 4 * limit));
                string text = await ColumnReader.ReadTextAsync(reader, index, stored, stored, cancellationToken).ConfigureAwait(false);
                writer.WriteString(field.Name, protection.Open(table, field, text));
            }
            else
            {
                writer.WriteString(field.Name, await ColumnReader.ReadTextAsync(reader, index, limit, Frame.Most, cancellationToken).ConfigureAwait(false));
            }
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
