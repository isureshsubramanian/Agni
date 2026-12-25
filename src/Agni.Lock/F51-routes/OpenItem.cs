using Agni.Diagnostics;

namespace Agni.Lock;

public sealed record OpenItem(OpenKind Kind, string Program, string Subject, string Function, string Written, SourceLocation Location)
{
    public string Plain => $"{Written}: everybody can call {Function}, also people who are not signed in";
}
