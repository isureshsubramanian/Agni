using Agni.Runtime;

namespace Agni.Core;

public static class WebValueSamples
{
    public static IReadOnlyList<string> Of(string type) => type switch
    {
        WebValueChecks.Email => ["name@example.com", "a@b.co", "first.last+tag@mail.example.org"],
        WebValueChecks.Date => ["2026-12-25", "2028-02-29", "0001-01-01", "9999-12-31"],
        WebValueChecks.Moment => ["2026-12-25T10:30:00Z", "2028-02-29T23:59:59Z", "0001-01-01T00:00:00Z", "9999-12-31T23:59:59Z"],
        WebValueChecks.FilePath => ["notes.txt", "a", "reports/2026/march.txt"],
        WebValueChecks.HeaderValue => ["text/plain", "", "a b"],
        WebValueChecks.SitePath => ["/", "/orders/12", "/search?q=tea"],
        WebValueChecks.WebAddress => ["https://example.com", "https://example.com/page", "https://shop.example.org:8443/a?b=c"],
        _ => [],
    };
}
