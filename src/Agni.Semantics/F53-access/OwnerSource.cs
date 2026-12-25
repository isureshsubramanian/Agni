namespace Agni.Semantics;

sealed class OwnerSource(string alias, OwnerTable? table, OwnerQuery? query, string sql)
{
    public string Alias => alias;
    public OwnerTable? Table => table;
    public OwnerQuery? Query => query;
    public string Sql => sql;
    public IEnumerable<string> Columns => table is not null ? table.Columns : query!.Names();
}
