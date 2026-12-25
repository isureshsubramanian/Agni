using System.Reflection;
using Agni.Runtime;

namespace Agni.Web.Tests.Routes;

internal sealed class Compiled(string folder, Assembly program) : IDisposable
{
    private Type Web => program.GetTypes().Single(static type => type.Name == "$web");

    public Type Entry => Web;

    public string TableText() => (string)Web.GetMethod("RouteTable", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null)!;

    public object Make(string record, params object?[] fields) =>
        Activator.CreateInstance(program.GetTypes().First(type => type.Name == record), fields)!;

    public async Task<(ContainedStop? Stop, RouteCall Call)> AnswerAsync(long route, params object?[] inputs)
    {
        var call = new RouteCall(inputs);
        MethodInfo answer = Web.GetMethod("Answer", BindingFlags.Public | BindingFlags.Static)!;
        ContainedStop? stop = await ContainedWork.Run(() => (Task)answer.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [route, call], null)!).ConfigureAwait(false);
        return (stop, call);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows())
        {
        }
    }
}
