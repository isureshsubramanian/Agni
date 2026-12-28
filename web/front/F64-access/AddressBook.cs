using AgniWatch;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace AgniWeb.Front;

internal sealed class AddressBook
{
    private readonly Dictionary<(string Method, string Path), SiteAddress> addresses;

    private AddressBook(Dictionary<(string Method, string Path), SiteAddress> addresses) => this.addresses = addresses;

    public IEnumerable<string> Names => addresses.Values.Select(static address => address.Name);

    public static IReadOnlyList<string> Methods { get; } = ["GET", "POST", "PUT", "PATCH", "DELETE"];

    public static (AddressBook Book, IReadOnlyList<string> Problems) Read(Site site, Settings settings)
    {
        IReadOnlyList<string> problems = SiteCheck.Judge(site, settings);
        return problems.Count > 0
            ? (new AddressBook([]), problems)
            : (new AddressBook(site.Addresses.Append(Vitals.Health).ToDictionary(static address => (address.Method, address.Path))), problems);
    }

    public SiteAddress? Find(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Find(request.Method, PathOf(request));
    }

    public Refusal JudgeMissing(HttpRequest request, TestPerson? person)
    {
        ArgumentNullException.ThrowIfNull(request);
        string path = PathOf(request);
        string[] open = [.. Methods.Where(method => Find(method, path) is { } address && People.Judge(address, person) is null)];
        return open.Length == 0
            ? new Refusal(404, "This address does not exist.", Events.NoSuchAddress)
            : new Refusal(405, "This address does not take this kind of request.", Events.NoSuchAddress, "another method", Allow: string.Join(", ", open).Replace("GET", "GET, HEAD", StringComparison.Ordinal));
    }

    private SiteAddress? Find(string method, string path) => addresses.GetValueOrDefault((method == "HEAD" ? "GET" : method, path));

    private static string PathOf(HttpRequest request)
    {
        string target = request.HttpContext.Features.Get<IHttpRequestFeature>()?.RawTarget ?? "";
        string written = target.Split('?', 2)[0];
        return written == request.Path.Value ? written : "";
    }
}
