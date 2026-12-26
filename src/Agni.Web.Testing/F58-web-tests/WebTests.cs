using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Agni.Runtime;
using Agni.Web.Access;

namespace Agni.Web;

public static class WebTests
{
    private const string FormBody = "form";

    private const string NoBody = "";

    private const string UnwrittenBody = "unwritten";

    private const string ProgramOwner = "program@example.com";

    private static readonly ConcurrentDictionary<long, WebTestServer> s_servers = new();
    private static readonly ConcurrentDictionary<long, WebTestVisitor> s_visitors = new();
    private static long s_number;

    internal static Func<Stream> OpenLog { get; set; } = Console.OpenStandardOutput;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Task<long> StartAsync(object? settings, string engine, string description, SourceLocation location)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(description);
        OnlyInTests();
        return StartAsync(WebSite.Program(Assembly.GetCallingAssembly()), settings, engine, description, location);
    }

    public static long Visitor(long server, string email, string roles, bool isKnown, bool fresh, SourceLocation location)
    {
        ArgumentNullException.ThrowIfNull(roles);
        OnlyInTests();
        WebTestServer found = s_servers[server];
        WebTestVisitor visitor = found.Visit();
        if (isKnown)
        {
            string name = AccessLogin.AccountName(email) ?? StopText(location, "this email address cannot be the name of an account");
            found.SignIn(new WebTestPerson(visitor, name, roles.Split('\n', StringSplitOptions.RemoveEmptyEntries), fresh, location));
        }
        else if (roles.Length > 0)
        {
            found.SignIn(new WebTestPerson(visitor, ProgramOwner, roles.Split('\n'), Fresh: false, location) { IsProgram = true });
        }

        long number = Interlocked.Increment(ref s_number);
        s_visitors[number] = visitor;
        return number;
    }

    public static void Pretend(long server, string site, string body, SourceLocation location)
    {
        OnlyInTests();
        s_servers[server].Sites.Pretend(site, body);
    }

    public static Task<string> SendAsync(long visitor, string method, string address, string kind, string body, SourceLocation location)
    {
        ArgumentNullException.ThrowIfNull(body);
        OnlyInTests();
        if (kind == UnwrittenBody)
        {
            ProgramStop.Stop(StopKind.WebTestStopped, location, "the body of this request cannot be written as JSON, because it holds a Float that is not a number or not finite");
        }

        WebTestVisitor found = s_visitors[visitor];
        return found.Server.SendAsync(found, method, address,
            kind == NoBody ? null : kind == FormBody ? "application/x-www-form-urlencoded" : "application/json",
            kind == FormBody ? Form(body) : body,
            location,
            ContainedWork.Token);
    }

    internal static async Task EndAsync()
    {
        s_visitors.Clear();
        foreach (long number in s_servers.Keys)
        {
            if (s_servers.TryRemove(number, out WebTestServer? server))
            {
                await server.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static async Task<long> StartAsync(Type? entry, object? settings, string engine, string description, SourceLocation location)
    {
        if (entry is null)
        {
            ProgramStop.Stop(StopKind.WebTestStopped, location, "this program has no routes, so there is nothing for a test server to answer");
        }

        if (EdgeRun.PlanPath is { } plan)
        {
            await EdgeRun.RunAsync(entry, settings, engine, description, plan, location, ContainedWork.Token).ConfigureAwait(false);
            return 0;
        }

        AgniDatabase? database = null;
        if (engine.Length > 0)
        {
            DatabaseOpening opening = await AgniDatabase.Open(engine, description).ConfigureAwait(false);
            if (opening.Failed)
            {
                ProgramStop.Stop(StopKind.WebTestStopped, location, "the routes of this program ask for the database, and the test database did not open: " + opening.FailureMessage);
            }

            database = opening.Database;
        }

        long number = Interlocked.Increment(ref s_number);
        s_servers[number] = new WebTestServer(entry, database, settings, OpenLog());
        return number;
    }

    private static void OnlyInTests()
    {
        if (!AgniDatabase.ForTests)
        {
            throw new InvalidOperationException("A test server runs only in a program that 'agni test' built.");
        }
    }

    [DoesNotReturn]
    private static string StopText(SourceLocation location, string reason)
    {
        ProgramStop.Stop(StopKind.WebTestStopped, location, reason);
        return reason;
    }

    private static string Form(string body)
    {
        if (!body.StartsWith('{'))
        {
            return body;
        }

        var text = new StringBuilder();
        try
        {
            using var document = JsonDocument.Parse(body);
            foreach (JsonProperty field in document.RootElement.EnumerateObject())
            {
                if (field.Value.ValueKind == JsonValueKind.Null)
                {
                    continue;
                }

                string value = field.Value.ValueKind == JsonValueKind.String ? field.Value.GetString()! : field.Value.GetRawText();
                text.Append(text.Length == 0 ? string.Empty : "&").Append(Uri.EscapeDataString(field.Name)).Append('=').Append(Uri.EscapeDataString(value));
            }
        }
        catch (JsonException)
        {
            return body;
        }

        return text.ToString();
    }
}
