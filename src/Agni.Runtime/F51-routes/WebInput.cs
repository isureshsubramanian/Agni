namespace Agni.Runtime;

public sealed record WebInput(string Name, WebInputSource Source, string Key, WebValueKind Kind, string TypeName, bool IsOptional, IReadOnlyList<string> Cases);
