namespace Agni.Core;

public sealed record CoreInterface(string Name, bool IsPublic, IReadOnlyList<CoreInterfaceMember> Members);

public sealed record CoreInterfaceMember(string Name, CoreType ReturnType, IReadOnlyList<CoreLocal> Parameters);
