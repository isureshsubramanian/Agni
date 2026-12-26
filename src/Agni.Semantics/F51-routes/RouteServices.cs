namespace Agni.Semantics;

public static class RouteServices
{
    public static IReadOnlyList<RouteService> Known { get; } =
    [
        new RouteService(DatabaseTypes.DatabaseName, static type => type.Kind == TypeKind.Database),
        new RouteService(AccountTypes.UserName, AccountTypes.IsUser),
    ];

    public static RouteService? Find(AgniType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Known.FirstOrDefault(service => service.Fits(type));
    }
}
