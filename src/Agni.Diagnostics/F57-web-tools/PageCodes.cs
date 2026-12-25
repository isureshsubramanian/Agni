namespace Agni.Diagnostics;

public static class PageCodes
{
    public static readonly DiagnosticCodeInfo RowsWithoutPage = new(
        "AGNI4030", "Rows limit without a page",
        "'with rows:' limits how many rows one page of a list holds, so the route function asks for 'page: PageRequest' and gives back a Page<T>. Add the parameter, or remove 'rows:'.");

    public static readonly DiagnosticCodeInfo PageMadeByHand = new(
        "AGNI4031", "Page made by hand",
        "Only the framework makes a PageRequest, from the visitor's '?after=...&rows=...', and only 'page.cut(rows, key)' makes a Page. A test may write them by hand.");

    public static readonly DiagnosticCodeInfo PageQueryTaken = new(
        "AGNI4032", "Page names taken in the route",
        "A route with a PageRequest reads 'after' and 'rows' from the query itself, so its address cannot name them, and it asks for one PageRequest.");

    public static readonly DiagnosticCodeInfo PageCutWrong = new(
        "AGNI4033", "Page cut written wrongly",
        "A PageRequest has the fields after, rows and fetch and one function: 'page.cut(rows, fn(item: Item) -> Int { return item.id })', with the rows read and a function that gives the marker of a row.");

    public static IReadOnlyList<DiagnosticCodeInfo> All { get; } = [RowsWithoutPage, PageMadeByHand, PageQueryTaken, PageCutWrong];
}
