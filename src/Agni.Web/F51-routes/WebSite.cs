using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Agni.Runtime;

namespace Agni.Web;

public static class WebSite
{
    public const string EntryName = "$web";

    private const int VisitorsReady = 4;

    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(30);

    private const string ThisComputerName = WebSettingNames.ThisComputerName;

    private static readonly TimeSpan s_lateSignal = TimeSpan.FromSeconds(5);

    private static readonly List<PosixSignalRegistration> s_signals = [];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Task ServeAsync(object? database, object? settings, SourceLocation location) =>
        ServeHereAsync(Program(Assembly.GetCallingAssembly()), database, settings, location);

    [DoesNotReturn]
    public static void StopSettings(string report, SourceLocation location) =>
        SettingsSteps.Stop(WebSettings.Read(UnusedLog.Instance, [report]).ToString(), location);

    public static async Task ServeAsync(Type? entry, object? database, object? settings, Func<IRequestLog, WebServerSettings> site, TextWriter said, Stream logTo, Task stop, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(said);
        ArgumentNullException.ThrowIfNull(logTo);
        ArgumentNullException.ThrowIfNull(stop);
        IReadOnlyList<WebRoute> routes = entry is null ? [] : Routes(entry, database, settings);
        Func<long, WebCall, Task> answer = entry is null ? NothingToAnswer : Method(entry, "Answer").CreateDelegate<Func<long, WebCall, Task>>();
        await using var log = new WebLog(logTo, new WebRoutes(routes.Select(static route => route.PathTemplate).Concat(HealthAnswers.Addresses).Concat(entry is not null && Access.AccountSite.Accounts(entry) is not null ? Access.AccountDoor.Addresses : [])));
        WebServerSettings used = StaticSite.Prepare(site(new WebLogLines(log)), routes, entry is null ? [] : StaticSite.FilesOf(entry));
        KeepThreadsReady(used.PerVisitor);
        await using Access.AccountDoor? door = entry is null ? null : await Access.AccountSite.OpenAsync(entry, routes, answer, database, settings, used, SettingsSteps.Value, cancellationToken).ConfigureAwait(false);
        await using (var server = new WebServer(Access.AccountSite.Served(routes, entry is null ? null : Access.AccountSite.Accounts(entry)), answer, used, door) { Health = HealthAnswers.For(database, used.Log, used.Clock) })
        {
            await server.StartAsync(cancellationToken).ConfigureAwait(false);
            IEnumerable<string> addresses = server.Addresses.Select(address => Shown(address, used.SiteNames)).Distinct(StringComparer.Ordinal);
            await said.WriteLineAsync(("Listening on " + string.Join(", ", addresses)).AsMemory(), cancellationToken).ConfigureAwait(false);
            await said.FlushAsync(cancellationToken).ConfigureAwait(false);
            await stop.WaitAsync(cancellationToken).ConfigureAwait(false);
            using var grace = new CancellationTokenSource(Grace);
            await server.StopAsync(grace.Token).ConfigureAwait(false);
        }

        await log.StopAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private static void KeepThreadsReady(int perVisitor)
    {
        ThreadPool.GetMinThreads(out int workers, out int waiting);
        ThreadPool.SetMinThreads(Math.Max(workers, Environment.ProcessorCount + (VisitorsReady * perVisitor)), waiting);
    }

    internal static IReadOnlyList<WebRoute> Routes(Type entry, object? database, object? settings)
    {
        string table = (string)Method(entry, "RouteTable").Invoke(null, null)!;
        var read = Method(entry, "Read").CreateDelegate<Action<long, WebCall>>();
        var write = Method(entry, "Write").CreateDelegate<Action<long, object?, WebCall>>();
        return CompiledRoutes.From(WebRouteTable.Read(table).Routes, read, write, database, settings);
    }

    private static Task NothingToAnswer(long route, WebCall call) => throw new InvalidOperationException("This program has no routes.");

    internal static Type? Program(Assembly calling)
    {
        Type? found = Entry(calling) ?? (Assembly.GetEntryAssembly() is { } main ? Entry(main) : null);
        if (found is not null)
        {
            return found;
        }

        Type[] loaded = [.. AppDomain.CurrentDomain.GetAssemblies().Select(Entry).OfType<Type>()];
        return loaded.Length switch
        {
            0 => null,
            1 => loaded[0],
            _ => throw new InvalidOperationException("serve could not find the routes of this program."),
        };
    }

    private static Type? Entry(Assembly assembly) =>
        assembly.IsDynamic ? null : assembly.GetTypes().FirstOrDefault(static type => string.Equals(type.Name, EntryName, StringComparison.Ordinal) && type.GetMethod("RouteTable") is not null);

    internal static MethodInfo Method(Type entry, string name) =>
        entry.GetMethod(name, BindingFlags.Public | BindingFlags.Static) ?? throw new InvalidOperationException("The program has no " + name + " for its routes.");

    private static string Shown(Uri address, IReadOnlyList<string> names) =>
        (address.IsLoopback && names.Contains(ThisComputerName, StringComparer.Ordinal) ? new UriBuilder(address) { Host = ThisComputerName }.Uri : address)
        .GetLeftPart(UriPartial.Authority);

    private static WebServerSettings SettingsOrStop(IRequestLog log, bool needsFiles, SourceLocation location)
    {
        WebSettingsReport report = WebSettings.Read(log, [], SettingsSteps.Value, needsFiles);
        if (!report.IsGood)
        {
            SettingsSteps.Stop(report.ToString(), location);
        }

        return report.Settings!;
    }

    private static async Task ServeHereAsync(Type? entry, object? database, object? settings, SourceLocation location)
    {
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        long ended = long.MaxValue;
        void Stop(PosixSignalContext context)
        {
            context.Cancel = Environment.TickCount64 - Interlocked.Read(ref ended) < s_lateSignal.TotalMilliseconds;
            stopped.TrySetResult();
        }

        s_signals.Add(PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop));
        s_signals.Add(PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop));
        if (OperatingSystem.IsWindows())
        {
            s_signals.Add(PosixSignalRegistration.Create(PosixSignal.SIGQUIT, Stop));
        }

        try
        {
            bool needsFiles = StaticSite.NeedsFiles(entry);
            await ServeAsync(entry, database, settings, log => SettingsOrStop(log, needsFiles, location), Console.Out, Console.OpenStandardError(), stopped.Task, CancellationToken.None).ConfigureAwait(false);
        }
        catch (ListenRefusedException refused)
        {
            ProgramStop.Stop(StopKind.ServerNotStarted, location, refused.Message);
        }
        catch (Access.AccountsNotReadyException notReady)
        {
            ProgramStop.Stop(StopKind.ServerNotStarted, location, notReady.Message);
        }

        Interlocked.Exchange(ref ended, Environment.TickCount64);
    }
}
