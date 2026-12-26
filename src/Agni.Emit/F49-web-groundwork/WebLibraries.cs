using System.Globalization;

namespace Agni.Emit;

public static class WebLibraries
{
    public const string LibraryName = "Agni.Web.dll";

    public const string TestLibraryName = "Agni.Web.Testing.dll";

    private const string PackName = TargetProfile.WebFrameworkName + ".Ref";

    internal static string LibraryPath => Path.Combine(AppContext.BaseDirectory, LibraryName);

    public static Task<Outcome<IReadOnlyList<string>>> ReferencesAsync(TargetProfile profile, string dotnetRoot, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return profile.IsWeb
            ? Task.Run(() => FindReferences(profile, dotnetRoot, cancellationToken), cancellationToken)
            : Task.FromResult(Outcome.Ok<IReadOnlyList<string>>([]));
    }

    private static Outcome<IReadOnlyList<string>> FindReferences(TargetProfile profile, string dotnetRoot, CancellationToken cancellationToken)
    {
        string major = profile.Major.ToString(CultureInfo.InvariantCulture);
        string? folder = ReferencePack.Find(profile, dotnetRoot, PackName, cancellationToken);
        if (folder is null || !File.Exists(Path.Combine(folder, "Microsoft.AspNetCore.dll")))
        {
            return Outcome.Failed<IReadOnlyList<string>>(
                $"The ASP.NET Core {major} reference libraries ({PackName}) are missing. Install the .NET {major} SDK to build web programs.");
        }

        if (!File.Exists(LibraryPath))
        {
            return Outcome.Failed<IReadOnlyList<string>>("Agni.Web.dll is missing. Reinstall Agni or restore the Agni.Sdk package.");
        }

        return Outcome.Ok<IReadOnlyList<string>>([.. Directory.EnumerateFiles(folder, "*.dll").Order(StringComparer.Ordinal), LibraryPath]);
    }

    internal static IReadOnlyList<string> TestLibraries(bool isUsed) =>
        isUsed ? [Path.Combine(AppContext.BaseDirectory, TestLibraryName)] : [];

    internal static Task CopyTestLibraryAsync(string staging, CancellationToken cancellationToken) =>
        OutputFiles.CopyRuntimeAsync(Path.Combine(AppContext.BaseDirectory, TestLibraryName), Path.Combine(staging, TestLibraryName), cancellationToken);

    internal static Task CopyAsync(TargetProfile profile, string staging, CancellationToken cancellationToken) =>
        profile.IsWeb
            ? OutputFiles.CopyRuntimeAsync(LibraryPath, Path.Combine(staging, LibraryName), cancellationToken)
            : Task.CompletedTask;
}
