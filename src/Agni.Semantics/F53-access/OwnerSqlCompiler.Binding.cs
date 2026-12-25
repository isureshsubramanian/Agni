using System.Globalization;
using System.Text.RegularExpressions;

namespace Agni.Semantics;

internal sealed partial class OwnerSqlCompiler
{
    private readonly Dictionary<string, string> parameterTypes = new(StringComparer.Ordinal);
    [GeneratedRegex("""'(?:''|[^'])*'|"(?:""|[^"])*"|\[(?:\]\]|[^\]])*\]|@(?:owner|company|p[1-9][0-9]?)""", RegexOptions.CultureInvariant)]
    private static partial Regex SqlValues();
    private OwnerSqlResult Bind(string sql)
    {
        var byName = new Dictionary<string, OwnerSqlValue>(StringComparer.Ordinal);
        List<OwnerSqlValue> bindings = [];
        string sent = SqlValues().Replace(sql, match =>
        {
            string name = match.Value;
            if (name[0] != '@')
            {
                return name;
            }

            if (!byName.TryGetValue(name, out OwnerSqlValue? binding))
            {
                string marker = engine == DatabaseEngine.Postgres ? "$" + (bindings.Count + 1).ToString(CultureInfo.InvariantCulture) : name;
                OwnerSqlValueKind kind = name switch
                {
                    "@owner" => OwnerSqlValueKind.Owner,
                    "@company" => OwnerSqlValueKind.Company,
                    _ => OwnerSqlValueKind.Argument,
                };
                int? argument = kind == OwnerSqlValueKind.Argument ? int.Parse(name.AsSpan(2), CultureInfo.InvariantCulture) : null;
                binding = new OwnerSqlValue(marker, kind, argument, parameterTypes.GetValueOrDefault(name));
                byName.Add(name, binding);
                bindings.Add(binding);
            }

            return binding.Marker;
        });
        return new OwnerSqlResult(sent, bindings.AsReadOnly(), []);
    }
}
