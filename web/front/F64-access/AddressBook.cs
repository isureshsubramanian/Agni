using System.Globalization;
using AgniWatch;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace AgniWeb.Front;

internal sealed class AddressBook
{
    private readonly Dictionary<(string Method, string Path), SiteAddress> addresses = [];
    private readonly Dictionary<string, SiteAddress> numbered = new(StringComparer.Ordinal);

    private AddressBook() { }

    internal ServicePort? Services { get; private set; }

    internal ActionReads? Reads { get; private set; }

    internal IEnumerable<SiteAddress> All => addresses.Values.Concat(numbered.Values);

    public IEnumerable<string> Names => addresses.Values.Concat(numbered.Values).Select(static address => address.Name);

    public static IReadOnlyList<string> Methods { get; } = ["GET", "POST", "PUT", "PATCH", "DELETE"];

    public static (AddressBook Book, IReadOnlyList<string> Problems) Read(Site site, Settings settings)
    {
        ArgumentNullException.ThrowIfNull(site);
        return site.Declarations.ValueKind == System.Text.Json.JsonValueKind.Undefined
            ? ReadAddresses(site, settings) : (new AddressBook(), DeclarationCheck.Judge(site, settings));
    }

    internal static Task<(AddressBook Book, IReadOnlyList<string> Problems)> StartAsync(
        StartOrder order, Settings settings, CancellationToken cancellationToken) =>
        StartAsync(order, settings, null, cancellationToken);

    internal static Task<(AddressBook Book, IReadOnlyList<string> Problems)> StartAsync(
        StartOrder order, Settings settings, OpenReads? open, CancellationToken cancellationToken) =>
        StartAsync(order, settings, open, null, cancellationToken);

    internal static async Task<(AddressBook Book, IReadOnlyList<string> Problems)> StartAsync(
        StartOrder order, Settings settings, OpenReads? open, DataChannel? channel, CancellationToken cancellationToken)
    {
        if (order.Site.Declarations.ValueKind == System.Text.Json.JsonValueKind.Undefined)
        {
            if (File.Exists(Path.Combine(order.Folder, PermissionReview.FileName)))
            {
                return (new AddressBook(), ["This site has a permission file but no action declarations. Review the site before starting."]);
            }

            return Read(order.Site, settings);
        }

        (ApprovedActions? approved, IReadOnlyList<string> problems) = await ApprovedActions.CheckAsync(
            order.Site, settings, order.Folder, Console.Error, Console.Out, TimeProvider.System, cancellationToken).ConfigureAwait(false);
        if (approved is null)
        {
            return (new AddressBook(), problems);
        }

        ActionReads? reads = null;
        if (approved.Routes.Any())
        {
            if (open is null || !ActionReads.Supported(approved, guestVerifier: true))
            {
                return (new AddressBook(), [ApprovedActions.DatabasePending]);
            }

            LocalOperations? operations = await open(approved, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (operations is null || !operations.Matches(approved))
            {
                return (new AddressBook(), [ApprovedActions.DatabasePending]);
            }

            reads = new ActionReads(approved, operations);
        }

        ServicePort? services = null;
        if (approved.Operations is not null)
        {
            services = channel is null ? null : new ServicePort(channel, approved);
            if (services is null || !await services.ReadyAsync(cancellationToken).ConfigureAwait(false))
            {
                return (new AddressBook(), ["The approved operations need a matching private service before this website can start."]);
            }
        }

        var combined = order.Site with
        {
            Addresses = [.. order.Site.Addresses, .. approved.Routes.Select(static r => r.Address), .. services?.Addresses ?? []],
        };
        var result = ReadAddresses(combined, settings);
        if (result.Problems.Count == 0)
        {
            result.Book.Reads = reads;
            result.Book.Services = services;
        }

        return result;
    }

    internal static (AddressBook Book, IReadOnlyList<string> Problems) ReadAddresses(Site site, Settings settings)
    {
        IReadOnlyList<string> problems = SiteCheck.Judge(site, settings);
        if (problems.Count > 0)
        {
            return (new AddressBook(), problems);
        }

        AddressBook book = new();
        foreach (SiteAddress address in site.Addresses.Append(Vitals.Health))
        {
            if (SiteCheck.HasPathKey(address))
            {
                if (!book.numbered.TryAdd(Prefix(address.Path), address))
                {
                    return (new AddressBook(), [$"Address {address.Name} overlaps another record address."]);
                }
            }
            else
            {
                book.addresses.Add((address.Method, address.Path), address);
            }
        }

        if (book.numbered.Count == 0)
        {
            return (book, []);
        }

        foreach (SiteAddress address in book.addresses.Values)
        {
            if (address.Method == "GET" && book.Numbered(address.Path) is { } pattern)
            {
                return (new AddressBook(), [$"A fixed address overlaps {pattern.Name}."]);
            }
        }

        return (book, []);
    }

    public SiteAddress? Find(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Find(request.Method, PathOf(request), HasQuery(request));
    }

    public Refusal JudgeMissing(HttpRequest request, TestPerson? person)
    {
        ArgumentNullException.ThrowIfNull(request);
        string path = PathOf(request);
        bool query = HasQuery(request);
        string[] open = [.. Methods.Where(method => Find(method, path, query) is { } address && People.Judge(address, person) is null)];
        return open.Length == 0
            ? new Refusal(404, "This address does not exist.", Events.NoSuchAddress)
            : new Refusal(405, "This address does not take this kind of request.", Events.NoSuchAddress, "another method", Allow: string.Join(", ", open).Replace("GET", "GET, HEAD", StringComparison.Ordinal));
    }

    internal SiteAddress? Find(string method, string path, bool query)
    {
        string actual = method == "HEAD" ? "GET" : method;
        return addresses.GetValueOrDefault((actual, path)) ?? (actual == "GET" && !query ? Numbered(path) : null);
    }

    private SiteAddress? Numbered(string path) =>
        numbered.Count > 0 && path.Length > 0 && numbered.TryGetValue(Prefix(path), out SiteAddress? address)
        && TryNumber(path, out _) ? address : null;

    private static string Prefix(string path) => path[..(path.LastIndexOf('/') + 1)];

    internal static bool TryNumber(string path, out long number)
    {
        ReadOnlySpan<char> part = path.AsSpan(path.LastIndexOf('/') + 1);
        Span<char> canonical = stackalloc char[20];
        return long.TryParse(part, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out number)
            && number.TryFormat(canonical, out int written, provider: CultureInfo.InvariantCulture)
            && part.SequenceEqual(canonical[..written]);
    }

    private static bool HasQuery(HttpRequest request) =>
        request.HttpContext.Features.Get<IHttpRequestFeature>()?.RawTarget?.Contains('?') == true;

    private static string PathOf(HttpRequest request)
    {
        string target = request.HttpContext.Features.Get<IHttpRequestFeature>()?.RawTarget ?? "";
        string written = target.Split('?', 2)[0];
        return written == request.Path.Value ? written : "";
    }
}
