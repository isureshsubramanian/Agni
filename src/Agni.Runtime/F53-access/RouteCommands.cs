using System.Runtime.CompilerServices;

namespace Agni.Runtime;

public static class RouteCommands
{
    private static readonly ConditionalWeakTable<string, RouteCommandSet> s_read = [];

    public static DatabaseCommand Attach(DatabaseCommand command, string routes)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(routes);
        RouteCommandSet set = s_read.GetValue(routes, RouteCommandSet.Read);
        return new DatabaseCommand(command.Written, command.Sent, command.Verb, command.InsertTable, [.. command.InsertColumns], [.. command.Columns]) { Routes = set };
    }

    internal static (DatabaseCommand Command, DatabaseValues Values) Choose(DatabaseCommand command, DatabaseValues values, bool many)
    {
        WebAsking? asking = CurrentAsker.Now;
        if (command.Routes is not { } set)
        {
            if (asking is not null)
            {
                ProgramStop.Stop(StopKind.AskerMissing, new SourceLocation("a place Agni does not know", 0, 0),
                    "this database command was not checked for the route " + asking.Route + ", so it is not sent");
            }

            return (command, values);
        }

        if (asking is null)
        {
            if (set.Plain)
            {
                return (command, values);
            }

            Stop(set, "this database command is checked for routes, but it ran outside a request, so Agni does not know who is asking");
        }

        if (!set.Routes.TryGetValue(asking.Route, out RouteCommandText? text))
        {
            Stop(set, "this database command was not checked for the route " + asking.Route + ", so it is not sent");
        }

        var chosen = new DatabaseValues();
        if (many)
        {
            foreach (object?[] row in values.Rows)
            {
                AddRow(chosen, set, text, row, asking.Caller);
                chosen.EndRow();
            }
        }
        else
        {
            AddRow(chosen, set, text, [.. values.Row], asking.Caller);
        }

        return (new DatabaseCommand(command.Written, text.Sql, command.Verb, null, [], [.. command.Columns]), chosen);
    }

    private static void AddRow(DatabaseValues chosen, RouteCommandSet set, RouteCommandText text, object?[] row, WebCaller caller)
    {
        foreach (int value in text.Values)
        {
            if (value == RouteCommandText.OwnerValue)
            {
                long owner = caller.Owner ?? Stop<long>(set, "this database command needs $owner, the person who is asking, but nobody signed in asks");
                chosen.AddInt(owner);
            }
            else if (value == RouteCommandText.CompanyValue)
            {
                Stop(set, "this database command needs the company of the person who is asking, which Agni does not know yet");
            }
            else
            {
                Add(chosen, set, value <= row.Length ? row[value - 1] : Stop<object>(set, "this database command lost one of its values"));
            }
        }
    }

    private static void Add(DatabaseValues chosen, RouteCommandSet set, object? value)
    {
        switch (value)
        {
            case null:
                chosen.AddNone();
                break;
            case long number:
                chosen.AddInt(number);
                break;
            case double number:
                chosen.AddFloat(number);
                break;
            case bool flag:
                chosen.AddBool(flag);
                break;
            case string text:
                chosen.AddText(text);
                break;
            default:
                Stop(set, "a route command gives only single values to the database");
                break;
        }
    }

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void Stop(RouteCommandSet set, string details) => ProgramStop.Stop(StopKind.AskerMissing, set.Place, details);

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static T Stop<T>(RouteCommandSet set, string details)
    {
        Stop(set, details);
        return default;
    }
}
