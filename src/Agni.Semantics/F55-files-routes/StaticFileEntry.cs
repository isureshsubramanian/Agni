namespace Agni.Semantics;

public sealed record StaticFileEntry(string Address, string RelativePath, long Length, string ContentType, string Hash, string Parts);
