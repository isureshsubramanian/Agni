using Agni.Diagnostics;

namespace Agni.Lock;

public sealed record OpenItem(OpenKind Kind, string Program, string Subject, string Function, string Written, SourceLocation Location)
{
    public string Plain => Kind == OpenKind.SharedTable
        ? $"{Written}: every caller of the routes reaches every row of the table {Subject}, also rows that belong to other people"
        : Kind == OpenKind.PublicFiles
        ? $"{Written}: everybody can read the files of {Function} at {Subject}, also people who are not signed in"
        : $"{Written}: everybody can call {Function}, also people who are not signed in";
}
