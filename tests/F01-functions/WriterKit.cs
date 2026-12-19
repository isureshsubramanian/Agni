using Agni.Emit;
using Agni.Runtime;
using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal sealed class WriterKit : IDisposable
{
    private WriterKit(ReferenceCatalog catalog, string folder)
    {
        Catalog = catalog;
        Folder = folder;
    }

    public ReferenceCatalog Catalog { get; }

    public string Folder { get; }

    public static string RuntimeLibraryPath => typeof(CheckedInt).Assembly.Location;

    public static async Task<WriterKit> OpenAsync(string testName, CancellationToken cancellationToken)
    {
        string root = ProcessRun.DotnetRoot() ?? throw new CheckFailedException("The .NET folder of this machine was not found.");
        Outcome<ReferenceCatalog> catalog = await ReferenceCatalog
            .OpenAsync(TargetProfiles.Default, root, [RuntimeLibraryPath], cancellationToken)
            .ConfigureAwait(false);
        Check.True(catalog.Succeeded, "the reference catalog should open: " + string.Join(" ", catalog.Problems));
        return new WriterKit(catalog.Value, Foundation.Repo.NewTempFolder("f01-" + testName));
    }

    public ProgramWriter NewProgram(string name) => new(Catalog, TargetProfiles.Default, name, new Version(1, 0, 0, 0));

    public ClrType Type(string fullName)
    {
        Outcome<ClrType> type = Catalog.FindType(fullName);
        Check.True(type.Succeeded, string.Join(" ", type.Problems));
        return type.Value;
    }

    public MethodTarget Method(string typeName, string methodName, params ClrType[] parameters) =>
        Method(Type(typeName), methodName, parameters);

    public MethodTarget Method(ClrType owner, string methodName, params ClrType[] parameters)
    {
        Outcome<MethodTarget> method = Catalog.FindMethod(owner, methodName, parameters);
        Check.True(method.Succeeded, string.Join(" ", method.Problems));
        return method.Value;
    }

    public MethodTarget WriteLine(ClrType argument) => Method("System.Console", "WriteLine", argument);

    public static MethodWriter DefineMain(ClassWriter type) => type.DefineMethod("Main", ClrType.Void, []);

    public async Task<ProcessResult> SaveAndRunAsync(ProgramWriter program, CancellationToken cancellationToken)
    {
        ProgramFiles files = await program.SaveAsync(Folder, cancellationToken).ConfigureAwait(false);
        return await RunAsync(files, cancellationToken).ConfigureAwait(false);
    }

    public Task<ProcessResult> RunAsync(ProgramFiles files, CancellationToken cancellationToken) =>
        ProcessRun.RunAsync(ProcessRun.DotnetPath(), [files.ProgramPath], Folder, environment: null, cancellationToken);

    public void Dispose()
    {
        Catalog.Dispose();
        if (Directory.Exists(Folder))
        {
            Directory.Delete(Folder, recursive: true);
        }
    }
}
