using Agni.Semantics;

namespace Agni.SpecQuality;

public sealed record LibraryPromise(string Kind, string Text, Verdict Verdict)
{
    public int? Bound { get; init; }

    public string? Broken { get; init; }
}

public sealed record LibraryFunction(string Name, string Header, IReadOnlyList<string> Intent, IReadOnlyList<LibraryPromise> Promises, Verdict Verdict)
{
    public FunctionLabels? Labels { get; init; }
}

public sealed record LibraryType(string Kind, string Name, string Header, IReadOnlyList<string> Members)
{
    public IReadOnlyList<LibraryFunction> Provides { get; init; } = [];
}

public sealed record LibraryInterface(string Name, string Header, IReadOnlyList<LibraryFunction> Members);

public sealed record LibraryRule(string Name, string Text, string Reading, IReadOnlyList<string> Uses);

public sealed record LibraryContract(
    string Library,
    IReadOnlyList<LibraryFunction> Functions,
    IReadOnlyList<LibraryType> Types,
    IReadOnlyList<LibraryInterface> Interfaces,
    IReadOnlyList<LibraryRule> TypeRules,
    IReadOnlyList<LibraryRule> KeeperRules)
{
    public const int CurrentFormatVersion = 1;

    public IReadOnlyList<string>? ExternalInterfaces { get; init; }

    public IReadOnlyList<string>? Prints { get; init; }
}

public sealed record LibraryContractRead(LibraryContract? Contract, IReadOnlyList<string> Problems)
{
    public ReadOnlyMemory<byte> StoredContract { get; init; }

    public bool IsValid => Contract is not null && Problems.Count == 0;
}
