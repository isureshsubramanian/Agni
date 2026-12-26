using System.Globalization;

namespace Agni.Web.Access;

internal static class AccountRefusals
{
    public static WebFailureException SignInRefused() => new(401, "sign-in-refused", "The sign-in was refused");

    public static WebFailureException CodeRefused() => new(400, "code-refused", "The code was refused");

    public static WebFailureException Refused() => new(403, "refused", "This was refused");

    public static WebFailureException FreshProof() => new(403, "needs-fresh-proof", "Please prove again who you are");

    public static WebFailureException NoPerson() => new(404, "no-person", "There is no such person");

    public static WebFailureException NoKey() => new(404, "no-key", "There is no such key");

    public static WebFailureException TooManyKeys() => new(409, "too-many-keys", "This person has the most keys a person can have; cancel one first");

    public static WebFailureException LastManager() => new(409, "last-manager", "The last manager keeps the manager role");

    public static WebFailureException OwnAccount() => new(409, "own-account", "Change your own phone at /account/phone/start, or ask another manager");

    public static WebFailureException PasswordByMail() =>
        new(409, "password-by-mail", "The password was set with a mailed code and not used with a phone since. Speak with the person, then send person_checked with yes");

    public static WebFailureException NoSignUp() => new(404, "not-found", "There is nothing at this address");

    public static WebFailureException WeakPassword(string field) => AccountBody.Wrong(field, "must have at least 8 letters and not be a common password");

    public static WebFailureException Of(AccessResult result, Func<WebFailureException> refused, string passwordField = "password") => result.Status switch
    {
        AccessStatus.SlowDown => new WebFailureException(429, "too-many", "Too many tries") { RetryAfter = Seconds(result.RetryAfter) },
        AccessStatus.Busy => new WebFailureException(503, "busy", "The service is busy") { RetryAfter = Seconds(result.RetryAfter) },
        AccessStatus.ProofRequired => FreshProof(),
        AccessStatus.PuzzleRequired => new WebFailureException(403, "needs-puzzle", "Please solve the puzzle and send this again") { Puzzle = result.Puzzle },
        AccessStatus.InvalidInput => AccountBody.Wrong(passwordField, "is not right"),
        _ => refused(),
    };

    public static int Seconds(TimeSpan wait) => (int)Math.Clamp(Math.Ceiling(wait.TotalSeconds), 1, 3600);

    public static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
}
