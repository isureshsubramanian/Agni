using System.Reflection;
using System.Text;
using Agni.Runtime;

namespace Agni.Web;

internal sealed class EdgeRun(Type entry, object? settings, string engine, string description, SourceLocation location, EdgePlan plan)
{
    private readonly List<(string Field, string Value)> _secrets = [];
    private string? _databaseProblem;
    private bool _used;

    public static string? PlanPath => GivenInProcess ?? (Environment.GetEnvironmentVariable(EdgePlan.Variable) is { Length: > 0 } path ? path : null);

    public static string? GivenInProcess { get; set; }

    public static async Task RunAsync(Type entry, object? settings, string engine, string description, string path, SourceLocation location, CancellationToken cancellationToken)
    {
        EdgePlan plan = EdgePlan.Read<EdgePlan>(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false));
        var run = new EdgeRun(entry, settings, engine, description, location, plan);
        await using var answers = new StreamWriter(path + EdgePlan.AnswersSuffix, append: false, new UTF8Encoding(false)) { NewLine = "\n" };
        await run.AllAsync(answers, cancellationToken).ConfigureAwait(false);
    }

    private async Task AllAsync(StreamWriter answers, CancellationToken cancellationToken)
    {
        int number = 0;
        foreach (string note in FindSecrets())
        {
            await answers.WriteLineAsync(EdgePlan.Write(new EdgeResult(--number, EdgeResult.Skipped, 0, string.Empty, note)).AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        foreach (EdgeCase asked in plan.Cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EdgeResult result = await OneAsync(asked, cancellationToken).ConfigureAwait(false);
            await answers.WriteLineAsync(EdgePlan.Write(result).AsMemory(), cancellationToken).ConfigureAwait(false);
            await answers.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        await AgniDatabase.EndTest().ConfigureAwait(false);
    }

    private async Task<EdgeResult> OneAsync(EdgeCase asked, CancellationToken cancellationToken)
    {
        if (asked.Rows is { } rows)
        {
            return await new EdgeRowCheck(asked, rows, OpenAsync, _secrets).RunAsync(cancellationToken).ConfigureAwait(false);
        }

        await using OpenSite site = await OpenAsync(renew: false, cancellationToken).ConfigureAwait(false);
        if (asked.UsesDatabase && asked.Wanted.Status == 0 && site.Database is null)
        {
            return new EdgeResult(asked.Number, EdgeResult.Skipped, 0, string.Empty, NoDatabase);
        }

        WebTestVisitor visitor = await site.EnterAsync(asked.Asker, cancellationToken).ConfigureAwait(false);
        EdgeReply reply = await site.Server.AskAsync(visitor, asked.Request, cancellationToken).ConfigureAwait(false);
        _used |= asked.Wanted.Status == 0 || reply.Status != asked.Wanted.Status;
        (string outcome, string reason) = EdgeJudge.Of(asked, reply, _secrets, site.LogText());
        return new EdgeResult(asked.Number, outcome, reply.Status, EdgeJudge.Shown(reply.Text), reason);
    }

    private string NoDatabase => "the route needs the test database, and it did not open: " + (_databaseProblem ?? "no route asks for it");

    private async Task<OpenSite> OpenAsync(bool renew, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (renew || _used)
        {
            await AgniDatabase.EndTest().ConfigureAwait(false);
            _used = false;
        }

        AgniDatabase? database = null;
        if (engine.Length > 0 && _databaseProblem is null)
        {
            DatabaseOpening opening = await AgniDatabase.Open(engine, description).ConfigureAwait(false);
            _databaseProblem = opening.Failed ? opening.FailureMessage : null;
            database = opening.Failed ? null : opening.Database;
        }

        var log = new MemoryStream();
        var server = new WebTestServer(entry, database, settings, log);
        foreach (EdgeSite site in plan.Sites)
        {
            server.Sites.Pretend(site.Site, site.Text);
        }

        return new OpenSite(server, database, log, location);
    }

    private IEnumerable<string> FindSecrets()
    {
        if (settings is null)
        {
            yield break;
        }

        const BindingFlags Every = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        Type type = settings.GetType();
        foreach (string name in plan.SecretFields)
        {
            object? value = type.GetProperty(name, Every)?.GetValue(settings) ?? type.GetField(name, Every)?.GetValue(settings);
            if (value is string { Length: >= EdgePlan.ShortestSecret } text)
            {
                _secrets.Add((name, text));
            }
            else
            {
                yield return $"the answers were not searched for the setting {name}: it has no value of at least {EdgePlan.ShortestSecret} characters";
            }
        }
    }

    internal sealed class OpenSite(WebTestServer server, AgniDatabase? database, MemoryStream log, SourceLocation location) : IAsyncDisposable
    {
        public WebTestServer Server => server;

        public AgniDatabase? Database => database;

        public string LogText() => Encoding.UTF8.GetString(log.ToArray());

        public async Task<WebTestVisitor> EnterAsync(EdgeAsker asker, CancellationToken cancellationToken) =>
            (await EnterAsync(asker, "edge@example.com", cancellationToken).ConfigureAwait(false)).Visitor;

        public async Task<(WebTestVisitor Visitor, long Number)> EnterAsync(EdgeAsker asker, string name, CancellationToken cancellationToken)
        {
            WebTestVisitor visitor = server.Visit();
            return (visitor, asker.SignedIn
                ? await server.EnterAsync(new WebTestPerson(visitor, name, asker.Roles, asker.Fresh, location), cancellationToken).ConfigureAwait(false)
                : 0);
        }

        public async ValueTask DisposeAsync()
        {
            await server.DisposeAsync().ConfigureAwait(false);
            await log.DisposeAsync().ConfigureAwait(false);
        }
    }
}
