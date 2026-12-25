using System.Reflection;
using Agni.Semantics;

namespace Agni.Web.Tests.Values;

internal sealed class ValueProgram : IDisposable
{
    private readonly string _folder;
    private readonly Dictionary<string, MethodInfo> _functions;

    private ValueProgram(string programPath)
    {
        _folder = Path.GetDirectoryName(programPath)!;
        _functions = Assembly.LoadFrom(programPath).GetTypes()
            .Where(static type => !type.IsNested && !type.Name.StartsWith('<'))
            .SelectMany(static type => type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .GroupBy(static method => method.Name, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => group.OrderByDescending(static method => method.IsPublic).First(), StringComparer.Ordinal);
    }

    public static async Task<ValueProgram> Compile(string name, string source, CancellationToken cancellationToken, DatabaseSettings? database = null) =>
        new(await CheckedValuesKit.CompileLibrary(name, source, database, cancellationToken).ConfigureAwait(false));

    public object? Call(string function, params object?[] arguments) =>
        _functions[function].Invoke(null, BindingFlags.DoNotWrapExceptions, null, arguments, null);

    public Type Parameter(string function) => _functions[function].GetParameters()[0].ParameterType;

    public async Task<object?> CallAsync(string function, params object?[] arguments)
    {
        object? answer = Call(function, arguments);
        if (answer is not Task waiting)
        {
            return answer;
        }

        await waiting.ConfigureAwait(false);
        return waiting.GetType().GetProperty("Result")?.GetValue(waiting);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows())
        {
        }
    }
}
