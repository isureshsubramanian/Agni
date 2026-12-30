namespace AgniWeb.Data.Checks;

internal interface IPrivateObjects
{
    Task<bool> CreateAsync(Guid application, string name, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken);

    Task<Stream?> OpenReadAsync(Guid application, string name, CancellationToken cancellationToken);

    Task<bool> RemoveAsync(Guid application, string name, CancellationToken cancellationToken);
}
