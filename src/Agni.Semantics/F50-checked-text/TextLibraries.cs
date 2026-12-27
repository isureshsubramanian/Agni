using System.Collections.Concurrent;
using System.Reflection;
using Agni.CheckedText;

namespace Agni.Semantics;

internal static class TextLibraries
{
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(10);

    private static readonly ConcurrentDictionary<string, byte> TestLibraries = new(StringComparer.Ordinal);

    internal static void TrustForTests(string name) => TestLibraries.TryAdd(name, 0);

    private static readonly ConcurrentDictionary<string, Lazy<ITextLibrary?>> Loaded = new(StringComparer.Ordinal);

    public static bool NeedsUse { get; } = Environment.GetEnvironmentVariable("AGNI_SAMPLE_NEEDS_USE") == "1";

    public static bool IsTrusted(string name) => name == HandleLibrary.DatabasePackage || TestLibraries.ContainsKey(name);

    public static ITextLibrary? Find(string name) =>
        IsTrusted(name) ? Loaded.GetOrAdd(name, static n => new Lazy<ITextLibrary?>(() => Load<ITextLibrary>(n))).Value : null;

    public static TextAnswer Check(ITextLibrary library, TextQuestion question)
    {
        TextAnswer? answer = Guarded(() => library.Check(question));
        return answer is null ? new TextAnswer(string.Empty, 0, Broken(library, question))
            : answer.Problem is { } problem ? answer with { Problem = Safe(problem, question) }
            : answer;
    }

    public static IReadOnlyList<TextProblem> CheckSaved(ITextLibrary library, TextQuestion question, string saved) =>
        Guarded(() => library.CheckSaved(question, saved)) is { } found ? [.. found.Select(problem => Safe(problem, question))] : [Broken(library, question)];

    internal static T? Load<T>(string name) where T : class
    {
        string path = Path.Combine(AppContext.BaseDirectory, "libraries", name + ".Checks.dll");
        if (!File.Exists(path))
        {
            return null;
        }

        Type? found = Assembly.LoadFrom(path).GetExportedTypes().SingleOrDefault(static type => type.IsClass && typeof(T).IsAssignableFrom(type));
        return found is null ? null : (T?)Activator.CreateInstance(found);
    }

    private static T? Guarded<T>(Func<T> ask) where T : class
    {
        try
        {
            Task<T> asked = Task.Factory.StartNew(ask, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            return asked.Wait(Longest) ? asked.Result : null;
        }
        catch (AggregateException)
        {
            return null;
        }
    }

    private static TextProblem Broken(ITextLibrary library, TextQuestion question) =>
        new($"The library that checks {library.Word}\"...\" failed, so this text was not checked", 0, question.Text.Length);

    private static TextProblem Safe(TextProblem problem, TextQuestion question)
    {
        int offset = Math.Clamp(problem.Offset, 0, question.Text.Length);
        return problem with
        {
            Message = string.Concat(problem.Message.Select(static c => char.IsControl(c) ? '?' : c)),
            Offset = offset,
            Length = Math.Clamp(problem.Length, 0, question.Text.Length - offset),
        };
    }
}
