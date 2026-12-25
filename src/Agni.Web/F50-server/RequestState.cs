using System.Net;
using Agni.Runtime;

namespace Agni.Web;

internal sealed class RequestState(string number, long began)
{
    public string Number { get; } = number;

    public long Began { get; } = began;

    public bool Counted { get; set; }

    public string? Holder { get; set; }

    public Asker Asker { get; set; } = new(null, null, false);

    public SessionUse SessionUse { get; set; }

    public Asker CountedAsker { get; set; } = new(null, null, false);

    public IPAddress Address { get; set; } = IPAddress.None;

    public WebRoute? Route { get; set; }

    public StaticFile? File { get; set; }

    public RouteLimits Limits { get; set; } = new();

    public IReadOnlyList<string> Allowed { get; set; } = [];

    public bool UsesPerson { get; set; }

    public WebAnswer? Answer { get; set; }

    public WebFailureException? Failure { get; set; }

    public bool VisitorLeft { get; set; }

    public string Reason { get; set; } = string.Empty;

    public string Detail { get; set; } = string.Empty;

    public Task<ContainedResult>? Work { get; set; }

    public RequestTime? Time { get; set; }

    public string? UploadedFile { get; set; }
}
