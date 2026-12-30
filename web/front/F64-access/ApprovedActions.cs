using System.Text.Json;

namespace AgniWeb.Front;

internal sealed class ApprovedActions
{
    internal const string DatabasePending = "The permission reviews match. Action routes need independently approved database commands and a verified data source before this site can start.";

    private readonly Dictionary<string, ActionRoute> routes;
    private readonly Dictionary<TestPerson, long> actors = new(ReferenceEqualityComparer.Instance);
    private readonly long mostRows;
    private readonly HashSet<(string Route, string Call)> permittedCalls;

    private ApprovedActions(Site site, Declarations declarations, string rulesId)
    {
        RulesId = rulesId;
        Operations = declarations.Operations;
        permittedCalls = [.. (Operations?.CallRoutes ?? []).SelectMany(static route =>
            route.Calls.Select(call => (route.Address.Name, call)))];
        routes = declarations.Routes.ToDictionary(static route => route.Address.Name, StringComparer.Ordinal);
        mostRows = declarations.MostRows;
        Dictionary<string, long> numbers = declarations.Actors.ToDictionary(static actor => actor.Name, static actor => actor.Number, StringComparer.Ordinal);
        foreach (TestPerson person in site.People)
        {
            actors.Add(person, numbers[person.Name]);
        }
    }

    internal string RulesId { get; }
    internal OperationPlan? Operations { get; }
    internal long MostRows => mostRows;

    internal IEnumerable<ActionRoute> Routes => routes.Values;

    internal long NumberFor(TestPerson verified) => actors.GetValueOrDefault(verified);

    internal bool MatchesActor(string name, long number) =>
        number > 0 && actors.Any(item => item.Value == number && item.Key.Name == name);

    internal bool AllowsCall(string route, string name) => permittedCalls.Contains((route, name));

    internal bool HasRoute(string address) => routes.ContainsKey(address);

    internal RowAction? Find(string address, string name) =>
        routes.TryGetValue(address, out ActionRoute? route) ? Array.Find(route.Actions, action => action.Name == name) : null;

    internal IEnumerable<RowAction> Actions => routes.Values.SelectMany(static route => route.Actions)
        .DistinctBy(static item => item.Name, StringComparer.Ordinal);

    internal static async Task<(ApprovedActions? Approved, IReadOnlyList<string> Problems)> CheckAsync(
        Site site, Settings settings, string folder, TextWriter explanation, TextWriter proposal, TimeProvider clock, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<string> errors = DeclarationCheck.Validate(site, settings, out Declarations? valid);
        if (valid is null)
        {
            return (null, errors);
        }

        PermissionReview review = PermissionReview.Proposed(PermissionRules.From(site, valid));
        (PermissionReview? saved, string? problem) = await PermissionReview.ReadAsync(folder, cancellationToken).ConfigureAwait(false);
        DateTimeOffset now = clock.GetUtcNow();
        if ((problem ?? review.Problem(saved, now)) is { } reason)
        {
            await ReviewOutput.ShowAsync(review.Rules, saved, now, explanation, proposal, cancellationToken).ConfigureAwait(false);
            return (null, [reason]);
        }

        return (new ApprovedActions(site, valid, review.RulesId), []);
    }

    internal ActionVisit? Begin(string address, TestPerson? verified, string input)
    {
        if (!routes.TryGetValue(address, out ActionRoute? route) || People.Judge(route.Address, verified) is not null
            || verified is not null && !actors.ContainsKey(verified))
        {
            return null;
        }

        DataResult data = DataCheck.CheckTaken(System.Text.Encoding.UTF8.GetBytes(input), route.Address.Takes);
        if (data.Refusal is not null)
        {
            return null;
        }

        JsonElement fields = JsonElement.Parse(data.Clean.Length == 0 ? "{}" : data.Clean);
        return new ActionVisit(route, verified is null ? null : actors[verified], verified?.Roles ?? [], fields, mostRows);
    }
}
