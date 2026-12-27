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

    public static IReadOnlyList<string> DatabaseNames { get; } = [HandleLibrary.SqlPackage, "Agni.Sqlite", "Agni.Postgres", "Agni.SqlServer"];

    public static IReadOnlyList<string> Bundled { get; } = [.. DatabaseNames, "Agni.Redis"];

    public static IReadOnlyList<string> TrustedNames => [.. Bundled, .. TestLibraries.Keys];

    public static bool IsTrusted(string name) => IsBundled(name, StringComparer.Ordinal) || TestLibraries.ContainsKey(name);

    internal static bool IsBundled(string name, StringComparer comparer) => Bundled.Contains(name, comparer);

    public static ITextLibrary? Find(string name) =>
        IsTrusted(name) ? Loaded.GetOrAdd(name, static n => new Lazy<ITextLibrary?>(() => Load<ITextLibrary>(n))).Value : null;

    public static TextAnswer Check(ITextLibrary library, TextQuestion question) =>
        Guarded(() => Sound(library.Check(question), question)) ?? new TextAnswer(string.Empty, 0, Broken(library, question));

    public static IReadOnlyList<TextProblem> CheckSaved(ITextLibrary library, TextQuestion question, string saved) =>
        Guarded(() => library.CheckSaved(question, saved).Select(problem => Safe(problem, question)).ToArray()) ?? [Broken(library, question)];

    internal static T? Load<T>(string name) where T : class
    {
        string path = Path.Combine(AppContext.BaseDirectory, "libraries", name + ".Checks.dll");
        if (!File.Exists(path))
        {
            return null;
        }

        Type? found = Assembly.LoadFrom(path).GetExportedTypes().SingleOrDefault(static type => type.IsClass && !type.IsAbstract && typeof(T).IsAssignableFrom(type));
        return found is null ? null : (T?)Activator.CreateInstance(found);
    }

    internal static T? Guarded<T>(Func<T?> ask) where T : class
    {
        try
        {
            Task<T?> asked = Task.Factory.StartNew(ask, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            return asked.Wait(Longest) ? asked.Result : null;
        }
        catch (AggregateException)
        {
            return null;
        }
    }

    internal static string Shown(string text) => string.Concat(text.Select(static c => char.IsControl(c) ? '?' : c));

    private static TextProblem Broken(ITextLibrary library, TextQuestion question) =>
        new($"The library that checks {library.Word}\"...\" failed, so this text was not checked", 0, question.Text.Length);

    private static TextAnswer? Sound(TextAnswer? answer, TextQuestion question)
    {
        if (answer?.Problem is { } problem)
        {
            return answer with { Problem = Safe(problem, question) };
        }

        if (answer is not { Sent: { } sent, Values: >= 0, Notes: { } notes } || (sent.Length == 0 && question.Function.Length > 0))
        {
            return null;
        }

        Dictionary<string, IReadOnlyList<string>> kept = notes.ToDictionary(static note => note.Key, static note => (IReadOnlyList<string>)[.. note.Value], StringComparer.Ordinal);
        return kept.All(static note => note.Key.Length > 0 && !note.Key.Contains(':', StringComparison.Ordinal) && note.Value.All(static value => value is not null))
            ? answer with { Notes = kept }
            : null;
    }

    private static TextProblem Safe(TextProblem problem, TextQuestion question)
    {
        int offset = Math.Clamp(problem.Offset, 0, question.Text.Length);
        return problem with
        {
            Message = Shown(problem.Message),
            Offset = offset,
            Length = Math.Clamp(problem.Length, 0, question.Text.Length - offset),
        };
    }
}
