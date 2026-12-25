using System.Collections.Immutable;
using System.IO.Compression;
using System.Text;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Runtime;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;
using Agni.TestRunner;
using Agni.Tests.NugetBuild;

namespace Agni.Web.Tests.Groundwork;

internal sealed class LabelKit : IDisposable
{
    public const string Database = """
        record Item {
            id: Int
        }

        async fn load(db: Database) -> Result<List<Item>, DbError> {
            return await db.read(sql"select id from item", most: 10)
        }

        async fn save_log(db: Database) -> Result<Int, DbError> {
            return await db.change(sql"insert into log (id) values (1)", most: 1)
        }

        """;

    private static readonly string Note = new('/', 2);

    public string Folder { get; } = Directory.CreateTempSubdirectory("agni-labels-").FullName;

    public static string Noted(string source) => source.Replace("INTENT", Note, StringComparison.Ordinal);

    public static (CheckedFile File, CoreProgram Program) Lower(string source)
    {
        var settings = new DatabaseSettings(DatabaseEngine.Sqlite, true, null) { IsDescribing = true };
        CheckedFile file = Checker.Check(Parser.Parse(new SourceFile("shop.agni", Noted(source))), null, settings);
        Check.True(!file.HasErrors, "the program checks without errors:\n" + DiagnosticText.Format(file.AllDiagnostics));
        return (file, CoreLowering.Lower(file));
    }

    public static (SourceFile Source, ContractSheet Sheet) Sheet(string source)
    {
        (CheckedFile file, CoreProgram program) = Lower(source);
        return (file.Tree.File, LabelSheet.WithLabels(SheetBuilder.Build(file.Tree, checkedFile: file), program, file.Tree.File));
    }

    public Task WriteAsync(string name, string text, CancellationToken cancellationToken) =>
        File.WriteAllTextAsync(Path.Combine(Folder, name), Noted(text), cancellationToken);

    public async Task<string> AgniAsync(int exitCode, CancellationToken cancellationToken, params string[] arguments)
    {
        string here = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string program = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(here)!)!, "Agni.Cli", Path.GetFileName(here), "agni.dll");
        ProcessResult run = await ProcessRun.RunAsync(ProcessRun.DotnetPath(), [program, .. arguments], Folder, environment: null, cancellationToken).ConfigureAwait(false);
        string text = (run.Output + run.Error).ReplaceLineEndings("\n");
        Check.Equal(exitCode, run.ExitCode, text);
        return text;
    }

    public async Task OpenFeedAsync(CancellationToken cancellationToken)
    {
        string feed = Path.Combine(Folder, "feed");
        Directory.CreateDirectory(feed);
        await WriteAsync("nuget.config", $"""
            <configuration>
              <config><add key="globalPackagesFolder" value="cache" /></config>
              <packageSources><clear /><add key="local" value="{feed}" /></packageSources>
            </configuration>
            """, cancellationToken).ConfigureAwait(false);
        string version = typeof(CheckedInt).Assembly.GetName().Version!.ToString(3);
        ImmutableArray<byte> runtime = [.. await File.ReadAllBytesAsync(typeof(CheckedInt).Assembly.Location, cancellationToken).ConfigureAwait(false)];
        await File.WriteAllBytesAsync(Path.Combine(feed, LibraryPackages.FileName("Agni.Runtime", version)),
            LibraryPackages.Write(new LibraryPackageContent("Agni.Runtime", version, "net11.0", [], runtime, [], [])), cancellationToken).ConfigureAwait(false);
    }

    public async Task PackAsync(string name, string source, bool withLabels, CancellationToken cancellationToken, string packages = "")
    {
        await WriteAsync("agni.toml", $"name = \"{name}\"\nversion = \"1.0.0\"\nkind = \"library\"\nauthors = \"Agni tests\"\ndescription = \"A library for the Agni tests.\"\n{packages}", cancellationToken).ConfigureAwait(false);
        await WriteAsync(name + ".agni", source, cancellationToken).ConfigureAwait(false);
        await AgniAsync(0, cancellationToken, "build", name + ".agni", "--pack").ConfigureAwait(false);
        string file = LibraryPackages.FileName(name, "1.0.0");
        string archive = Path.Combine(Folder, "feed", file);
        File.Move(Path.Combine(Folder, "bin", file), archive);
        File.Delete(Path.Combine(Folder, name + ".agni"));
        if (!withLabels)
        {
            await RemoveLabelsAsync(archive, cancellationToken).ConfigureAwait(false);
        }

        await PackageApprovals.WriteAsync(Folder, cancellationToken).ConfigureAwait(false);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (Exception exception) when (OperatingSystem.IsWindows() && exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static async Task RemoveLabelsAsync(string archive, CancellationToken cancellationToken)
    {
        LibraryPackageRead read = LibraryPackages.Read(archive);
        Check.True(read.IsValid, string.Join("\n", read.Problems));
        LibraryPackage package = read.Package!;
        using ZipArchive zip = await ZipFile.OpenAsync(archive, ZipArchiveMode.Update, cancellationToken).ConfigureAwait(false);
        string path = LibraryPackages.LibraryPath(package.Id, package.Target);
        ZipArchiveEntry entry = zip.GetEntry(path)!;
        using var image = new MemoryStream();
        using (Stream original = await entry.OpenAsync(cancellationToken).ConfigureAwait(false))
        {
            await original.CopyToAsync(image, cancellationToken).ConfigureAwait(false);
        }

        byte[] library = image.ToArray();
        int name = library.AsSpan().IndexOf(Encoding.UTF8.GetBytes(LibraryLabels.ResourceName));
        Check.True(name >= 0, "the package held labels");
        library[name] = (byte)'X';
        entry.Delete();
        using Stream replaced = await zip.CreateEntry(path).OpenAsync(cancellationToken).ConfigureAwait(false);
        await replaced.WriteAsync(library, cancellationToken).ConfigureAwait(false);
    }
}
