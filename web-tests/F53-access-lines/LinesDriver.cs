using System.Data.Common;
using System.Reflection;
using Agni.Runtime;

namespace Agni.Web.Tests.Lines;

using WebRoute = Agni.Runtime.WebRoute;

public static class LinesDriver
{
    public const string KeyMark = "key ";

    public const string OutsideMark = "outside ";

    public const string UncheckedCommand = "unchecked command";

    public const string Reaches = "reaches the database";

    private static AgniDatabase? s_database;

    public static async Task<string[]> RunAsync(Assembly program, DbProviderFactory factory, string description,
        (string Function, long? Owner, string[] Roles, object?[] Inputs)[] asks, bool together)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(asks);
        if (s_database is null)
        {
            DatabaseDriver.Use("sqlite", factory);
            DatabaseOpening opening = await AgniDatabase.Open("sqlite", description).ConfigureAwait(false);
            s_database = opening.Failed ? throw new InvalidOperationException(opening.FailureMessage) : opening.Database;
        }

        Type web = program.GetTypes().Single(static type => type.Name == "$web");
        WebRouteTable table = WebRouteTable.Read((string)web.GetMethod("RouteTable", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null)!);
        MethodInfo answer = web.GetMethod("Answer", BindingFlags.Public | BindingFlags.Static)!;
        AgniDatabase database = s_database;

        if (asks is [{ Function: Reaches }])
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            return [await database.ReachesAsync(limit.Token).ConfigureAwait(false) ? "ready" : "not ready"];
        }

        if (asks.Length == 1 && asks[0].Function.StartsWith(OutsideMark, StringComparison.Ordinal))
        {
            string name = asks[0].Function[OutsideMark.Length..];
            MethodInfo function = program.GetTypes().SelectMany(static type => type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                .First(method => method.Name == name && method.GetParameters().Length == asks[0].Inputs.Length + 1);
            object? result = null;
            ContainedStop? outside = await ContainedWork.Run(async () =>
            {
                var running = (Task)function.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [database, .. asks[0].Inputs], null)!;
                await running.ConfigureAwait(false);
                result = running.GetType().GetProperty("Result")?.GetValue(running);
            }).ConfigureAwait(false);
            return [outside is null ? Convert.ToString(result, System.Globalization.CultureInfo.InvariantCulture) ?? "none" : "stop: " + outside.Message];
        }

        if (asks is [{ Function: UncheckedCommand, Owner: { } person }])
        {
            object? found = null;
            ContainedStop? unasked = await ContainedWork.Run(async () =>
            {
                CurrentAsker.Enter(new AskingCall([], WebCaller.Person(person, [])), "GET /orders");
                const string Every = "select total from orders";
                found = (await database.Read(new DatabaseCommand(Every, Every, "select", null, [], ["total"]), new DatabaseValues(), 10).ConfigureAwait(false)).Failed;
            }).ConfigureAwait(false);
            return [unasked is null ? "sent, failed: " + found : "stop: " + unasked.Message];
        }

        async Task<string> One((string Function, long? Owner, string[] Roles, object?[] Inputs) ask)
        {
            WebRoute route = table.Routes.SingleOrDefault(route => route.Function == ask.Function || route.Function.EndsWith("." + ask.Function, StringComparison.Ordinal))
                ?? throw new InvalidOperationException("The program has no route function " + ask.Function + " in " + string.Join(", ", table.Routes.Select(static r => r.Function)) + ".");
            object?[] inputs = [database, .. ask.Inputs.Select(input => Make(program, input))];
            WebCaller caller = ask.Owner is { } owner ? WebCaller.Person(owner, ask.Roles)
                : ask.Roles is [var key] && key.StartsWith(KeyMark, StringComparison.Ordinal) ? WebCaller.Program(key[KeyMark.Length..])
                : WebCaller.Nobody;
            var call = new AskingCall(inputs, caller);
            ContainedStop? stop = await ContainedWork.Run(() => (Task)answer.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [(long)route.Number, call], null)!)
                .ConfigureAwait(false);
            return stop is null ? Convert.ToString(call.Answer, System.Globalization.CultureInfo.InvariantCulture) ?? "none" : "stop: " + stop.Message;
        }

        if (together)
        {
            return await Task.WhenAll(asks.Select(ask => Task.Run(() => One(ask)))).ConfigureAwait(false);
        }

        var answers = new List<string>();
        foreach ((string Function, long? Owner, string[] Roles, object?[] Inputs) ask in asks)
        {
            answers.Add(await One(ask).ConfigureAwait(false));
        }

        return [.. answers];
    }

    private static object? Make(Assembly program, object? input) =>
        input is (string record, object?[] fields)
            ? Activator.CreateInstance(program.GetTypes().First(type => type.Name == record), fields)
            : input;

    private sealed class AskingCall(object?[] inputs, WebCaller caller) : WebCall
    {
        public object? Answer { get; private set; }

        public override WebCaller Caller => caller;

        public override object? Input(int parameter) => inputs[parameter];

        public override void Give(object? answer) => Answer = answer;
    }
}
