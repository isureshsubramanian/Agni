using System.Net;
using Microsoft.AspNetCore.Http;

namespace Agni.Web.Access;

internal sealed record AccountCall(AccountBody Body, HttpContext Context, PersonSession? Person, IPAddress Visitor, CancellationToken Token)
{
    public PersonSession SignedIn => Person ?? throw AccessCheck.NoLogin();

    public AccessSession Session => SignedIn.Login ?? throw AccessCheck.NoLogin();

    public IEnumerable<string?> Cookies => Context.Request.Headers.Cookie;
}
