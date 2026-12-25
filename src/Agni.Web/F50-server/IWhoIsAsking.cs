namespace Agni.Web;

public interface IWhoIsAsking
{
    ValueTask<PersonSession?> FindSessionAsync(string sessionNumber, CancellationToken cancellationToken);

    ValueTask<ProgramKey?> FindKeyAsync(string key, CancellationToken cancellationToken);
}
