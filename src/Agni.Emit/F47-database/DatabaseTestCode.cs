namespace Agni.Emit;

internal static class DatabaseTestCode
{
    public static Outcome<MethodTarget> FindStart(ReferenceCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        Outcome<ClrType> owner = catalog.FindType("Agni.Runtime.DatabaseTests");
        return owner.Succeeded
            ? catalog.FindMethod(owner.Value, "Start", [])
            : Outcome.Failed<MethodTarget>(string.Join(" ", owner.Problems));
    }
}
