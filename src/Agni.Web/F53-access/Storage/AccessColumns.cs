using System.Data.Common;
using System.Globalization;

namespace Agni.Web.Access;

internal static class AccessColumns
{
    internal static long Number(DbDataReader reader, int column) =>
        Convert.ToInt64(reader.GetValue(column), CultureInfo.InvariantCulture);

    internal static long? MaybeNumber(DbDataReader reader, int column) =>
        reader.IsDBNull(column) ? null : Number(reader, column);

    internal static string Text(DbDataReader reader, int column) =>
        Convert.ToString(reader.GetValue(column), CultureInfo.InvariantCulture) ?? "";

    internal static string? MaybeText(DbDataReader reader, int column) =>
        reader.IsDBNull(column) ? null : Text(reader, column);

    internal static DateTimeOffset Time(DbDataReader reader, int column) => AccessTime.Read(Number(reader, column));

    internal static Guid Version(DbDataReader reader, int column) => Guid.ParseExact(Text(reader, column), "N");
}
