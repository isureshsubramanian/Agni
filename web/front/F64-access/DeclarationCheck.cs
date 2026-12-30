using System.Text.Json;

namespace AgniWeb.Front;

internal sealed class DeclarationCheck
{
    internal const string Pending = "The action declarations passed structural checks. Review the exact permissions before serving.";
    private readonly Dictionary<string, Resource> resources = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RowAction> actions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Name, string Kind)> columns = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> roles;
    private readonly long mostRows;

    private DeclarationCheck(Site site, long mostRows)
    {
        roles = [.. site.People.SelectMany(static person => person.Roles)];
        this.mostRows = mostRows;
    }

    internal static IReadOnlyList<string> Judge(Site site, Settings settings)
    {
        IReadOnlyList<string> problems = Validate(site, settings, out _);
        return problems.Count == 0 ? [Pending] : problems;
    }

    internal static IReadOnlyList<string> Validate(Site site, Settings settings, out Declarations? valid)
    {
        valid = null;
        Declarations? declarations;
        try
        {
            declarations = site.Declarations.Deserialize(DeclarationJson.Default.Declarations);
        }
        catch (Exception error) when (error is JsonException or NotSupportedException)
        {
            return ["The action declarations have a missing, unknown, repeated or invalid part."];
        }

        if (declarations is null || declarations.Routes.Length == 0 && declarations.Operations is null
            || declarations.Routes.Any(static route => route is null))
        {
            return ["Declare at least one action route and leave no route empty."];
        }

        if (declarations.Operations is { } services && (!services.Valid(declarations.Routes)
            || services.Files.Any(file => file.MaximumBytes > settings.AnswerBytes)
            || services.Changes.Any(change => change.MaximumAnswerBytes > settings.AnswerBytes)))
        {
            return ["Check the named services, their distinct names, approved addresses, fields and limits."];
        }

        Site combined = site with
        {
            Addresses = [.. site.Addresses, .. declarations.Routes.Select(static route => route.Address),
                .. (declarations.Operations?.Endpoints() ?? []).Select(static entry => entry.Address)],
        };
        IReadOnlyList<string> problems = AddressBook.ReadAddresses(combined, settings).Problems;
        if (problems.Count != 0)
        {
            return problems;
        }

        if (declarations.MostRows <= 0)
        {
            return ["The total row allowance must be positive."];
        }

        HashSet<long> numbers = [];
        HashSet<string> people = new(site.People.Select(static person => person.Name), StringComparer.Ordinal);
        foreach (Actor actor in declarations.Actors)
        {
            if (actor is null || actor.Number <= 0 || !numbers.Add(actor.Number) || !people.Remove(actor.Name))
            {
                return ["Each actor must match one configured person and have a distinct positive permanent number."];
            }
        }

        if (people.Count != 0)
        {
            return ["A configured person has no permanent number."];
        }

        DeclarationCheck check = new(site, declarations.MostRows);
        List<string> errors = [];
        foreach (ActionRoute route in declarations.Routes)
        {
            if (check.RouteProblem(route) is { } problem)
            {
                errors.Add($"Address {route.Address.Name} {problem}");
            }
        }

        if (errors.Count == 0)
        {
            valid = declarations;
        }

        return errors;
    }

    private string? RouteProblem(ActionRoute route)
    {
        if (route.Actions.Length == 0 || route.Actions.Any(static action => action is null))
        {
            return "needs a nonempty list of actions.";
        }

        bool readsOnly = route.Actions.All(static action => action.Effect.IsRead);
        if (readsOnly != (route.Address.Method == "GET"))
        {
            return "must use GET for a read and a change method for a change.";
        }

        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        HashSet<Field> inputs = [.. route.Address.Takes], outputs = [.. route.Address.Gives];
        HashSet<Field> used = [], returned = [];
        foreach (RowAction action in route.Actions)
        {
            if (!SiteCheck.IsFieldName(action.Name) || !names.Add(action.Name))
            {
                return "has an invalid or repeated action name.";
            }

            if (action.Allow is ProgramAccess && (route.Address.Access != SiteAddress.Everybody
                || action.RequireAll.Any(static condition => condition is MemberOf)))
            {
                return $"action {action.Name} cannot require a person for program access.";
            }

            if ((ActionProblem(action) ?? FieldProblem(action, inputs, outputs, used, returned)) is { } problem)
            {
                return $"action {action.Name} {problem}";
            }
        }

        return inputs.SetEquals(used) && outputs.SetEquals(returned)
            ? null : "declares an input or output outside the actions.";
    }

    private string? ActionProblem(RowAction action)
    {
        Resource resource = action.Resource;
        if (!SiteCheck.IsFieldName(resource.Table) || !SiteCheck.IsFieldName(resource.Key)
            || resource.Ownership is OwnedBy owner && (!SiteCheck.IsFieldName(owner.Field) || Same(owner.Field, resource.Key)))
        {
            return "has an invalid table, key or ownership field.";
        }

        if (!resources.TryAdd(resource.Table, resource) && resources[resource.Table] != resource)
        {
            return "has a conflicting declaration of the same resource.";
        }

        if (!actions.TryAdd(action.Name, action) && !SameAction(actions[action.Name], action))
        {
            return "has a conflicting definition of the same named action.";
        }

        HashSet<Condition> conditions = [];
        foreach (Condition condition in action.RequireAll)
        {
            if (condition is null || !SiteCheck.IsFieldName(condition.Field) || !conditions.Add(condition)
                || condition is MemberOf member && !Valid(member.Via))
            {
                return "has an invalid or repeated required condition.";
            }
        }

        if (action.Allow is ProofForOne && action.Effect is not (ReadOne or ChangeOne or RemoveOne))
        {
            return "requires proof for one record but does not select one record.";
        }

        if (action.Allow is Identified identified)
        {
            HashSet<Reason> reasons = [];
            if (identified.AnyOf.Length == 0 || identified.AnyOf.Any(reason => !reasons.Add(reason) || reason switch
                {
                    Owner => resource.Ownership is not OwnedBy,
                    Related related => !Valid(related.Via),
                    Role role => !roles.Contains(role.Name),
                    _ => true,
                }))
            {
                return "needs valid, distinct reasons for identified access.";
            }
        }

        return action.Effect is ReadMany many && (many.Most <= 0 || many.Most > mostRows)
            ? "has an invalid list limit for this row allowance." : null;
    }

    private static bool SameAction(RowAction first, RowAction second) =>
        JsonElement.DeepEquals(JsonSerializer.SerializeToElement(first, DeclarationJson.Default.RowAction),
            JsonSerializer.SerializeToElement(second, DeclarationJson.Default.RowAction));

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool Valid(Relation link) =>
        SiteCheck.IsFieldName(link.Table) && SiteCheck.IsFieldName(link.Person)
        && SiteCheck.IsFieldName(link.Target) && !Same(link.Person, link.Target);

    private bool MatchesColumn(Resource resource, Field field)
    {
        string column = resource.Table + "." + field.Name;
        return columns.TryAdd(column, (field.Name, field.Kind)) || columns[column] == (field.Name, field.Kind);
    }

    private string? FieldProblem(RowAction action, HashSet<Field> inputs, HashSet<Field> outputs, HashSet<Field> used, HashSet<Field> returned)
    {
        (Field? key, Field[] writes, Field[] gives) = action.Effect.Fields();
        Resource resource = action.Resource;
        if (action.Effect.IsTotal)
        {
            if (inputs.Count != 0 || outputs.Count != 1 || gives[0].Kind != Field.NumberKind || !outputs.Contains(gives[0]))
            {
                return "must take no input and return exactly the declared number field for a total.";
            }

            if (action.Effect is Sum { Source: var source } && (source.Kind != Field.NumberKind || !SiteCheck.IsFieldName(source.Name)
                || source.Least > source.Most || !MatchesColumn(resource, source)))
            {
                return "must sum a valid number field of its resource.";
            }

            returned.Add(gives[0]);
            return null;
        }

        if (key is not null)
        {
            if (key.Name != resource.Key || !inputs.Contains(key))
            {
                return "must select its resource key from an exact input field.";
            }

            if (!MatchesColumn(resource, key))
            {
                return "has a conflicting key type.";
            }

            used.Add(key);
        }

        if (action.Effect is ChangeOne && writes.Length == 0)
        {
            return "must name a field to change.";
        }

        HashSet<string> protectedFields = new(StringComparer.OrdinalIgnoreCase) { resource.Key };
        if (resource.Ownership is OwnedBy owner)
        {
            protectedFields.Add(owner.Field);
        }

        if (action.Effect is not Create)
        {
            foreach (Condition condition in action.RequireAll)
            {
                protectedFields.Add(condition.Field);
            }
        }

        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (Field field in writes)
        {
            if (field is null || !seen.Add(field.Name) || !inputs.Contains(field))
            {
                return "must write distinct fields matching the declared inputs exactly.";
            }

            if (protectedFields.Contains(field.Name))
            {
                return "cannot write its key, owner or required decision fields.";
            }

            if (!MatchesColumn(resource, field))
            {
                return "has a conflicting column name or type.";
            }

            used.Add(field);
        }

        if (action.Effect is Create && !CanCheckCreation(action, writes))
        {
            return "needs a signed-in creator and a matching proposed value for each required condition.";
        }

        seen.Clear();
        foreach (Field field in gives)
        {
            if (field is null || !seen.Add(field.Name) || !outputs.Contains(field))
            {
                return "must return distinct fields matching the declared outputs exactly.";
            }

            if (!MatchesColumn(resource, field))
            {
                return "has a conflicting column name or type.";
            }

            returned.Add(field);
        }

        return null;
    }

    internal static bool CanCheckCreation(RowAction action, Field[] writes)
    {
        if (action.RequireAll.Length == 0)
        {
            return true;
        }

        if (action.Allow is not Identified caller || !caller.AnyOf.Any(static reason => reason is Owner or Role))
        {
            return false;
        }

        foreach (Condition condition in action.RequireAll)
        {
            Field? value = Array.Find(writes, field => field.Name == condition.Field);
            bool available = condition switch
            {
                IsTrue => value?.Kind == Field.YesNoKind,
                MemberOf => value?.Kind == Field.NumberKind
                    || action.Resource.Ownership is OwnedBy owner && condition.Field == owner.Field,
                _ => false,
            };
            if (!available)
            {
                return false;
            }
        }

        return true;
    }
}
