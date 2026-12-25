namespace Agni.Web;

public delegate ValueTask<bool> UploadScanner(Stream content, CancellationToken cancellationToken);
