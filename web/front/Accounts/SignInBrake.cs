using System.Buffers.Text;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;

namespace AgniWeb.Front;

internal sealed class SignInBrake(TimeProvider clock, int capacity)
{
    private const string CookieName = "__Host-AgniBrowser";
    private const int Threshold = 5;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan QuestionLifetime = TimeSpan.FromMinutes(2);
    private readonly Dictionary<string, Browser> browsers = new(StringComparer.Ordinal);
    private readonly Lock gate = new();

    internal sealed class Browser(long now)
    {
        internal long LastSeen { get; set; } = now;
        internal Queue<long> Failures { get; } = new(Threshold);
        internal long? PausedAt { get; set; }
    }

    internal Browser? Begin(HttpContext context) => Find(context, create: true);

    internal Browser? Get(HttpContext context) => Find(context, create: false);

    private Browser? Find(HttpContext context, bool create)
    {
        if (!context.Request.IsHttps || CookieReader.Read(context.Request) is not { Reason: null } read)
        {
            return null;
        }

        string? handle = read.Cookies.GetValueOrDefault(CookieName);
        Browser browser;
        lock (gate)
        {
            long now = clock.GetTimestamp();
            if (handle is { Length: 43 } && browsers.TryGetValue(handle, out var known)
                && clock.GetElapsedTime(known.LastSeen, now) < QuestionLifetime)
            {
                known.LastSeen = now;
                return known;
            }

            if (!create)
            {
                return null;
            }

            if (browsers.Count >= capacity)
            {
                foreach (var (key, entry) in browsers)
                {
                    if (clock.GetElapsedTime(entry.LastSeen, now) >= QuestionLifetime)
                    {
                        browsers.Remove(key);
                    }
                }

                if (browsers.Count >= capacity)
                {
                    return null;
                }
            }

            browser = new Browser(now);
            handle = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
            if (!browsers.TryAdd(handle, browser))
            {
                return null;
            }
        }

        CookieMaker.Set(context.Response, CookieName, handle, CookieSameSite.Strict, null, clock);
        return browser;
    }

    internal int DelaySeconds(Browser browser)
    {
        lock (gate)
        {
            return Remaining(browser, clock.GetTimestamp());
        }
    }

    private int Remaining(Browser browser, long now)
    {
        if (browser.PausedAt is not { } start)
        {
            return 0;
        }

        TimeSpan remaining = Pause - clock.GetElapsedTime(start, now);
        return remaining > TimeSpan.Zero ? (int)Math.Ceiling(remaining.TotalSeconds) : 0;
    }

    internal int Fail(Browser browser)
    {
        lock (gate)
        {
            long now = clock.GetTimestamp();
            int delay = Remaining(browser, now);
            if (delay > 0)
            {
                return delay;
            }

            browser.LastSeen = now;
            Queue<long> failures = browser.Failures;
            while (failures.TryPeek(out long first) && clock.GetElapsedTime(first, now) >= Window)
            {
                failures.Dequeue();
            }

            failures.Enqueue(now);
            if (failures.Count < Threshold)
            {
                return 0;
            }

            failures.Dequeue();
            browser.PausedAt = now;
            return (int)Pause.TotalSeconds;
        }
    }

    internal void Success(Browser browser)
    {
        lock (gate)
        {
            if (Remaining(browser, clock.GetTimestamp()) == 0)
            {
                browser.Failures.Clear();
                browser.PausedAt = null;
            }
        }
    }
}
