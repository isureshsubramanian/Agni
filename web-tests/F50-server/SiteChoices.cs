using System.Net;

namespace Agni.Web.Tests.Server;

internal sealed record SiteChoices(
    int AtOnce = 1000,
    int PerVisitor = 1000,
    IReadOnlyList<IPAddress>? Proxies = null,
    TimeSpan? HeadersTimeout = null,
    TimeSpan? SlowDataGrace = null,
    double SlowestAnswerBytesPerSecond = 240,
    IReadOnlyList<WebEndpoint>? Endpoints = null,
    IWhoIsAsking? Who = null);
