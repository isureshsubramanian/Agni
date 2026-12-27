using Agni.Runtime;

namespace Agni.Redis;

public sealed class LibraryStart : ILibraryStart
{
    public Task<LibraryOpening> Open(IReadOnlyList<string> settings, bool testing, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        cancellationToken.ThrowIfCancellationRequested();
        if (testing || LibraryTests.IsActive)
        {
            return Task.FromResult(new LibraryOpening(null, new LibraryFailure("NotAllowed", "Redis cannot open a live connection inside an Agni test.")));
        }

        if (settings.Count != 0)
        {
            return Task.FromResult(new LibraryOpening(null, RedisProblem.NotAllowed().Failure));
        }

        return RedisStore.OpenAsync(Environment.GetEnvironmentVariable("REDIS_URL"), cancellationToken);
    }
}
