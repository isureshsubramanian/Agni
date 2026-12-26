namespace Agni.Web;

public sealed partial class WebServerSettings
{
    internal WebServerSettings WithFiles(IReadOnlyList<StaticFile> files) => new()
    {
        SiteNames = SiteNames,
        ListenedAddressIsName = ListenedAddressIsName,
        Log = Log,
        OtherSites = OtherSites,
        Proxies = Proxies,
        Endpoints = Endpoints,
        Files = [.. Files, .. files],
        AtOnce = AtOnce,
        PerVisitor = PerVisitor,
        Limits = Limits,
        HeadersTimeout = HeadersTimeout,
        SlowDataGrace = SlowDataGrace,
        SlowestBytesPerSecond = SlowestBytesPerSecond,
        SlowestAnswerBytesPerSecond = SlowestAnswerBytesPerSecond,
        Clock = Clock,
        WhoIsAsking = WhoIsAsking,
        UploadFolder = UploadFolder,
        FilesFolder = FilesFolder,
        Puzzles = Puzzles,
    };
}
