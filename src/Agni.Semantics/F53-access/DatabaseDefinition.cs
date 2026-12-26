namespace Agni.Semantics;

public sealed record DatabaseDefinition(string Schema, string Name, bool IsFunction, bool IsVisible, string? Text);
