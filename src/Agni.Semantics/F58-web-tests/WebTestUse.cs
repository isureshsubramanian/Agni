using Agni.Syntax;

namespace Agni.Semantics;

public sealed record WebTestUse(FunctionSymbol Function, SyntaxNode? Target)
{
    public SyntaxNode? Settings { get; init; }

    public AgniType? SettingsType { get; init; }

    public SyntaxNode? Email { get; init; }

    public IReadOnlyList<string> Roles { get; init; } = [];

    public IReadOnlyList<UserRoleCheck> Keys { get; init; } = [];

    public SyntaxNode? Fresh { get; init; }

    public string Method { get; init; } = "GET";

    public SyntaxNode? Link { get; init; }

    public string? Address { get; init; }

    public FunctionSymbol? Route { get; init; }

    public SyntaxNode? Body { get; init; }

    public AgniType? BodyType { get; init; }

    public bool SendsForm { get; internal set; }

    public string? Site { get; init; }

    public SyntaxNode? Text { get; init; }

    public AgniType? Answer { get; init; }

    public bool IsAccountRequest => Address?.StartsWith(WebTestFunctions.AccountAddress, StringComparison.Ordinal) == true;
}
