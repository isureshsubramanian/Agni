using System.Reflection;
using Agni.TestRunner;

namespace AgniWeb.Tests;

internal static class Program
{
    private static Task<int> Main(string[] args) =>
        args is ["--copy", ..]
            ? TestCopy.RunAsync(CancellationToken.None)
            : args is ["--wire", string mode]
            ? Front.WireProgram.RunAsync(mode, CancellationToken.None)
            : TestHost.RunFromMainAsync(args, Assembly.GetExecutingAssembly(), null);
}
