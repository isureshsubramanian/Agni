using System.Collections.Frozen;
using System.Collections.Immutable;
using Agni.CheckedText;
using Agni.Lock;
using Agni.Semantics;
using Agni.Sql.Checks;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

internal sealed record CheckedOperation(string Action, string Id, string Sent, bool Changes, bool NeedsActor, long MostRows,
    ImmutableArray<Slot> Slots, ImmutableArray<Field> Output)
{
    internal required string Table { get; init; }
    internal required Effect Effect { get; init; }
    internal required bool ConditionalCreate { get; init; }

    internal int? GuestKey { get; init; }
    internal bool ProgramOnly { get; init; }

    internal DataOperation Bind(VerifyGuestAsync? verify,
        Func<long?, long, IReadOnlyList<object>, string?, CancellationToken, Task<string[]?>> run) =>
        new(Action, Id, NeedsActor, MostRows, Slots, async (actor, limit, values, proof, stop) =>
        {
            if (ProgramOnly)
            {
                return null;
            }

            string? reference = null;
            if (GuestKey is { } index)
            {
                if (actor.HasValue || verify is null || string.IsNullOrEmpty(proof))
                {
                    return null;
                }

                GuestGrant? grant;
                try
                {
                    grant = await verify(proof, stop).ConfigureAwait(false);
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    stop.ThrowIfCancellationRequested();
                    return null;
                }

                stop.ThrowIfCancellationRequested();
                if (grant is null || grant.Action != Action || grant.Table != Table || !values[index].Equals(grant.Record))
                {
                    return null;
                }

                if (Changes)
                {
                    if (grant.HistoryReference is not { } id || id == Guid.Empty || (Guid.TryParse(proof, out Guid raw) && raw == id))
                    {
                        return null;
                    }

                    reference = $"guest-{id:N}";
                    if (string.Equals(reference, proof, StringComparison.OrdinalIgnoreCase))
                    {
                        return null;
                    }
                }
            }
            else if (proof is not null)
            {
                return null;
            }

            return await run(actor, limit, values, reference, stop).ConfigureAwait(false);
        });
}

internal sealed class CommandCatalog
{
    private CommandCatalog(string rulesId, RowProvider provider, Dictionary<string, CheckedOperation> commands)
    {
        RulesId = rulesId;
        Provider = provider;
        Operations = commands.ToFrozenDictionary(StringComparer.Ordinal);
        Ids = commands.ToFrozenDictionary(static item => item.Key, static item => item.Value.Id, StringComparer.Ordinal);
    }

    internal string RulesId { get; }
    internal RowProvider Provider { get; }
    internal FrozenDictionary<string, CheckedOperation> Operations { get; }
    internal FrozenDictionary<string, string> Ids { get; }

    internal static CommandCatalog? Read(ApprovedActions approved, string savedDatabase, IReadOnlyList<string> reviewedContracts,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (savedDatabase is not { Length: > 0 and <= Frame.Most }
            || reviewedContracts is not { Count: > 0 and <= Frame.Most }
            || DatabaseDescription.Read(savedDatabase).Description is not { } database)
        {
            return null;
        }

        int left = Frame.Most;
        List<Baseline> reviews = [];
        foreach (string contract in reviewedContracts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(contract) || contract.Length > left || Baseline.Read(contract).Baseline is not { } baseline)
            {
                return null;
            }

            left -= contract.Length;
            reviews.Add(baseline);
        }

        return Check(approved, database, reviews, cancellationToken).Catalog;
    }

    internal static (CommandCatalog? Catalog, string? Problem) Check(ApprovedActions approved, RowProvider provider,
        string savedDatabase, IEnumerable<Baseline> reviews, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(provider) || savedDatabase.Length is 0 or > Frame.Most
            || DatabaseDescription.Read(savedDatabase).Description is not { } database
            || !string.Equals(provider.ToString(), database.Engine.ToString(), StringComparison.Ordinal))
        {
            return (null, "The saved database checks are invalid or refer to a different provider.");
        }

        return Check(approved, database, reviews, cancellationToken);
    }

    private static (CommandCatalog? Catalog, string? Problem) Check(ApprovedActions approved, DatabaseDescription database,
        IEnumerable<Baseline> reviews, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Enum.TryParse(database.Engine.ToString(), out RowProvider provider) || !Enum.IsDefined(provider))
        {
            return (null, "The saved database checks refer to an unsupported provider.");
        }

        HashSet<BaselineLibraryText> accepted = [];
        foreach (Baseline baseline in reviews)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!baseline.ExamplesOnly)
            {
                accepted.UnionWith(baseline.LibraryTexts);
            }
        }

        var inspected = database.Commands.ToDictionary(static item => (item.Written, item.Use));
        Dictionary<string, CheckedOperation> commands = new(StringComparer.Ordinal);
        foreach (RowAction action in approved.Actions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ActionSql.Describe(action, provider) is not { } statement)
            {
                return (null, $"Action {action.Name} cannot be represented by a fixed command.");
            }

            if (!accepted.Contains(new BaselineLibraryText(HandleLibrary.SqlPackage, statement.Text, statement.Changes)))
            {
                return (null, $"Action {action.Name} needs independent human approval of its exact database command.");
            }

            if (statement.Changes && !database.HasChangeRecord)
            {
                return (null, $"Action {action.Name} requires verified change history.");
            }

            SqlUse use = statement.Changes ? SqlUse.Change : SqlUse.Read;
            Field[] output = action.Effect.Fields().Gives;
            if (!inspected.TryGetValue((statement.Text, use), out DescribedCommand? description)
                || !Fits(statement, output, description, database.Engine, action.Effect.IsTotal))
            {
                return (null, $"Action {action.Name} does not match the saved database check.");
            }

            string id = LocalOperations.CommandId(provider, action.Name, statement.Text, statement.Changes);
            long most = action.Effect is ReadMany list ? list.Most : output.Length == 0 ? 0 : 1;
            bool needsActor = action.Allow is Identified || statement.Arguments.Any(static a => a.Kind == ArgumentKind.Actor);
            int? guestKey = null;
            if (action.Allow is ProofForOne)
            {
                int index = statement.Arguments.ToList().FindIndex(slot =>
                    slot.Kind == ArgumentKind.Input && slot.Field?.Name == action.Resource.Key);
                if (index < 0 || needsActor)
                {
                    return (null, $"Action {action.Name} needs one record for guest verification.");
                }

                guestKey = index;
            }

            commands.Add(action.Name, new(action.Name, id, description.Sent, statement.Changes, needsActor,
                most, [.. statement.Arguments.Select(ToSlot)], [.. output])
            {
                Table = action.Resource.Table,
                Effect = action.Effect,
                GuestKey = guestKey,
                ProgramOnly = action.Allow is ProgramAccess,
                ConditionalCreate = action.Effect is Create && action.RequireAll.Length != 0,
            });
        }

        return (new CommandCatalog(approved.RulesId, provider, commands), null);
    }

    private static bool Fits(ActionSql sql, Field[] output, DescribedCommand inspected, DatabaseEngine engine, bool total)
    {
        if (inspected.Values.Count != sql.Arguments.Count || inspected.Columns.Count != output.Length
            || !inspected.Columns.Select(static column => column.Name).SequenceEqual(output.Select(static field => field.Name), StringComparer.Ordinal)
            || SqlCommands.Check(sql.Text, inspected.Use, engine).Command is not { } checkedText
            || checkedText.Sent != inspected.Sent || checkedText.Values != sql.Arguments.Count)
        {
            return false;
        }

        string[] types = [.. sql.Arguments.Select(static a => a.Field is { } field ? TypeName(field) : "Int")];
        TextField[] fields = [.. output.Select(field => new TextField(field.Name, total ? "Int?" : TypeName(field)))];
        return DatabaseFit.Problem(inspected, engine, types, fields) is null;
    }

    private static string TypeName(Field field) => field.Kind switch
    {
        Field.NumberKind => "Int",
        Field.TextKind => "Text",
        Field.YesNoKind => "Bool",
        _ => throw new InvalidDataException("Unsupported action field."),
    };

    private static Slot ToSlot(CommandArgument parameter) => parameter.Kind switch
    {
        ArgumentKind.Input => new(Source.Input, parameter.Field),
        ArgumentKind.Actor => new(Source.Actor),
        ArgumentKind.Limit => new(Source.Limit),
        ArgumentKind.Role => new(Source.Role),
        ArgumentKind.Least when parameter.Field is { } low => new(Source.Input, low with { Most = low.Least }),
        ArgumentKind.Most when parameter.Field is { } high => new(Source.Input, high with { Least = high.Most }),
        _ => throw new InvalidDataException("Unsupported argument source."),
    };
}
