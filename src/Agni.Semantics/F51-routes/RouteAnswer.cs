namespace Agni.Semantics;

public sealed record RouteAnswer(RouteAnswerKind Kind, AgniType Type, RouteAnswer? Ok = null, DataTypeSymbol? Failure = null)
{
    public static RouteAnswer None { get; } = new(RouteAnswerKind.Nothing, AgniType.Nothing);

    public AgniType Written => Kind == RouteAnswerKind.Created ? Type.Data!.Cases[0].Fields[0].Type : Type;
}
