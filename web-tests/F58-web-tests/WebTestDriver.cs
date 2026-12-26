using System.Data.Common;
using System.Reflection;
using Agni.Runtime;

namespace Agni.Web.Tests.WebTesting;

public static class WebTestDriver
{
    public static async Task<string[]> RunAsync(Assembly program, DbProviderFactory? factory)
    {
        ArgumentNullException.ThrowIfNull(program);
        if (factory is not null)
        {
            DatabaseDriver.Use("sqlite", factory);
        }

        WebTests.OpenLog = static () => new MemoryStream();
        MethodInfo[] tests = [.. program.GetTypes().SelectMany(static type => type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            .Where(static method => method.Name.StartsWith("$test", StringComparison.Ordinal) && int.TryParse(method.Name.AsSpan(5), out _))
            .OrderBy(static method => method.Name.Length).ThenBy(static method => method.Name, StringComparer.Ordinal)];
        var answers = new List<string>();
        foreach (MethodInfo test in tests)
        {
            answers.Add(await DatabaseTests.InTestAsync(() => OneAsync(test), CancellationToken.None).ConfigureAwait(false));
        }

        return [.. answers];
    }

    private static async Task<string> OneAsync(MethodInfo test)
    {
        string message = string.Empty;
        string changes = string.Empty;
        try
        {
            using (ProgramStop.Redirected(text => message += text, static _ => throw new TestEndedException()))
            {
                if (test.Invoke(null, BindingFlags.DoNotWrapExceptions, null, null, null) is Task running)
                {
                    await running.ConfigureAwait(false);
                }

                changes = await ChangesAsync().ConfigureAwait(false);
            }
        }
        catch (TestEndedException)
        {
        }
        finally
        {
            await WebTests.EndAsync().ConfigureAwait(false);
        }

        return message.Length == 0 ? "passed" + changes : message;
    }

    private static async Task<string> ChangesAsync()
    {
        const string Look = "select count(*) as commands, count(distinct changed_by) as people, coalesce(sum(case when changed_by = '' then 1 else 0 end), 0) as unknown from agni_changes";
        DatabaseOpening opening = await AgniDatabase.Open("sqlite", string.Empty).ConfigureAwait(false);
        DatabaseAnswer found = await opening.Database.Read(new DatabaseCommand(Look, Look, "select", null, [], ["commands:Int", "people:Int", "unknown:Int"]), new DatabaseValues(), 1).ConfigureAwait(false);
        return found.Failed ? " " + found.FailureMessage : found.IntAt(0, 0) == 0 ? ", no change" : $", {found.IntAt(0, 0)} changes by {found.IntAt(0, 1)} people, {found.IntAt(0, 2)} unknown";
    }

    private sealed class TestEndedException : Exception;
}
