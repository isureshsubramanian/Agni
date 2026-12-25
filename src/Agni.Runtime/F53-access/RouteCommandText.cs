namespace Agni.Runtime;

internal sealed record RouteCommandText(string Sql, IReadOnlyList<int> Values)
{
    internal const int OwnerValue = 0;

    internal const int CompanyValue = -1;
}
