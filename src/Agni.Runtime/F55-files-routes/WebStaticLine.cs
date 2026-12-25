namespace Agni.Runtime;

public sealed record WebStaticLine(string Address, string Folder, IReadOnlyList<WebAccess> Access, IReadOnlyList<WebStaticFile> Files, SourceLocation Place);
