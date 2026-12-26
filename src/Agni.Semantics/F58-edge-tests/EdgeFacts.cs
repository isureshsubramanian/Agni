namespace Agni.Semantics;

public static class EdgeFacts
{
    public static bool? RuleHolds(IEnumerable<CheckedFile> files, RangeTypeSymbol range, object value)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(range);
        bool known = true;
        foreach (RangeTypeSymbol rule in range.Chain)
        {
            CheckedFile? owner = files.FirstOrDefault(file => file.RangeTypes.Any(found => ReferenceEquals(found, rule)));
            switch (owner?.EvaluateRule(rule, value))
            {
                case false:
                    return false;
                case null:
                    known = false;
                    break;
                default:
                    break;
            }
        }

        return known ? true : null;
    }

    public static IEnumerable<AgniType> FieldTypes(IEnumerable<CheckedFile> files, string field)
    {
        ArgumentNullException.ThrowIfNull(files);
        return files.SelectMany(static file => file.DataTypes).Where(static data => data.Type.Kind == TypeKind.Record)
            .SelectMany(static data => data.Cases[0].Fields)
            .Where(found => string.Equals(found.Name, field, StringComparison.OrdinalIgnoreCase))
            .Select(static found => found.Type.Kind == TypeKind.Option ? found.Type.Element! : found.Type);
    }

    public static bool Declares(CheckedFile file, DataTypeSymbol data)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(data);
        return file.DataTypes.Contains(data.Definition);
    }

    public static string ColumnKind(DatabaseEngine engine, string saved) => OwnerColumnTypes.Read(engine, saved);

    public static bool NamesPerson(string column) => TableRules.NamesPerson(column);
}
