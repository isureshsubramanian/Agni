using System.Net;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Agni.Web;

public sealed record WebEndpoint(IPEndPoint At, X509Certificate2? Certificate = null, HttpProtocols? Protocols = null)
{
    public X509Certificate2Collection Chain { get; init; } = [];

    public HttpProtocols UsedProtocols => Protocols ?? (Certificate is null ? HttpProtocols.Http1 : HttpProtocols.Http1AndHttp2);
}
