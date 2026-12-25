namespace Agni.Web;

internal sealed class NobodyIsAsking : IWhoIsAsking
{
    public static NobodyIsAsking Instance { get; } = new();

    public ValueTask<PersonSession?> FindSessionAsync(string sessionNumber, CancellationToken cancellationToken) => ValueTask.FromResult<PersonSession?>(null);

    public ValueTask<ProgramKey?> FindKeyAsync(string key, CancellationToken cancellationToken) => ValueTask.FromResult<ProgramKey?>(null);
}
