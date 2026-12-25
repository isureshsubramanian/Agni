using System.Collections.Frozen;
using System.Reflection;
using Microsoft.AspNetCore.Http;

namespace Agni.Web;

public sealed class StaticFiles
{
    public const string ResourcePrefix = "Agni.Web.Static/";
    private readonly Assembly assembly;
    private readonly FrozenSet<string> names;

    public StaticFiles(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        this.assembly = assembly;
        names = assembly.GetManifestResourceNames()
            .Where(static name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            .Select(static name => name[ResourcePrefix.Length..])
            .Where(FileName.IsSafe)
            .ToFrozenSet(StringComparer.Ordinal);
    }

    public IResult Serve(string name) => new FileResponse(
        () => FileName.IsSafe(name) && names.Contains(name) ? assembly.GetManifestResourceStream(ResourcePrefix + name) : null,
        name);
}
