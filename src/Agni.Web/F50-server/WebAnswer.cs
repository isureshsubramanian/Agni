namespace Agni.Web;

public sealed record WebAnswer(
    int Status,
    object? Json = null,
    string? Text = null,
    string? At = null,
    string? RedirectTo = null,
    Func<Stream, CancellationToken, Task>? Stream = null,
    string? Name = null,
    string? JsonText = null,
    string? TextType = null);
