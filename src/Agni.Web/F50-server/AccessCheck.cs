namespace Agni.Web;

internal static class AccessCheck
{
    public static readonly TimeSpan FreshProof = TimeSpan.FromMinutes(5);

    public static bool Check(WebRoute route, Asker asker, DateTimeOffset now)
    {
        AccessRule rule = route.Access!;
        if (rule.Public)
        {
            return false;
        }

        if (asker.KeyGiven)
        {
            if (asker.Key is null || rule.Keys is null)
            {
                throw NoLogin();
            }

            if (!rule.Keys.Any(asker.Key.Rights.Contains))
            {
                throw new WebFailureException(403, "not-allowed", "This key may not do this");
            }

            return false;
        }

        PersonSession person = asker.Person ?? throw NoLogin();
        if (!rule.SignedIn && !(rule.Roles?.Any(person.Roles.Contains) ?? false))
        {
            throw new WebFailureException(403, "not-allowed", "You may not do this");
        }

        if (route.Fresh && (now - person.Proof).Duration() > FreshProof)
        {
            throw new WebFailureException(403, "needs-fresh-proof", "Please prove again who you are");
        }

        if (route.Device && !person.Device)
        {
            throw new WebFailureException(403, "needs-device", "Please sign in with a security device");
        }

        return true;
    }

    public static WebFailureException NoLogin() => new(401, "no-login", "Please sign in");
}
