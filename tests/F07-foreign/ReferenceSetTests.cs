using Agni.Metadata;
using Agni.Metadata.Foreign;
using Agni.TestRunner;

namespace Agni.Tests.Foreign;

internal static class ReferenceSetTests
{
    [Test]
    private static async Task Every_library_in_the_pack_is_opened_and_indexed(CancellationToken cancellationToken)
    {
        ReferenceSet references = await ReferencePack.OpenAsync(cancellationToken).ConfigureAwait(false);
        int files = Directory.GetFiles(references.Folder, "*.dll").Length;
        Check.Equal(files, references.Libraries.Count + references.Skipped.Count, "libraries plus skipped files");
        Check.True(references.Library("System.Runtime") is not null, "System.Runtime should be opened");
        foreach (string name in new[] { "System.Net.Http.HttpClient", "System.Text.Json.JsonSerializer", "System.Linq.Enumerable", "System.Collections.Generic.List`1" })
        {
            Check.True(references.FindType(TypeKey.Parse(name)) is not null, $"{name} should be indexed");
        }
    }

    [Test(Smoke = true)]
    private static async Task Forwarded_type_is_followed_to_the_library_that_defines_it(CancellationToken cancellationToken)
    {
        ReferenceSet references = await ReferencePack.OpenAsync(cancellationToken).ConfigureAwait(false);
        var file = new TypeKey("System.IO", "File");
        LibraryFile fileSystem = references.Library("System.IO.FileSystem")!;
        Check.True(fileSystem.Forwarders.ContainsKey(file), "System.IO.FileSystem should forward System.IO.File");
        Check.True(!fileSystem.PublicTypes.ContainsKey(file), "System.IO.FileSystem should not define System.IO.File itself");
        TypeLocation? resolved = references.Resolve("System.IO.FileSystem", file);
        Check.Equal("System.Runtime", resolved?.Library.Name, "library that defines System.IO.File");
    }

    [Test]
    private static async Task Old_style_library_names_forward_the_object_type(CancellationToken cancellationToken)
    {
        ReferenceSet references = await ReferencePack.OpenAsync(cancellationToken).ConfigureAwait(false);
        var objectType = new TypeKey("System", "Object");
        Check.Equal("System.Runtime", references.Resolve("mscorlib", objectType)?.Library.Name, "via mscorlib");
        Check.Equal("System.Runtime", references.Resolve("netstandard", objectType)?.Library.Name, "via netstandard");
        Check.True(references.Resolve("No.Such.Library", objectType) is null, "an unknown library resolves to nothing");
    }

    [Test]
    private static async Task Nested_public_type_is_found_by_plus_name(CancellationToken cancellationToken)
    {
        ReferenceSet references = await ReferencePack.OpenAsync(cancellationToken).ConfigureAwait(false);
        TypeLookupResult result = ForeignLookup.FindType(references, "System.Environment+SpecialFolder");
        Check.True(result.Found, result.Problem ?? "not found");
        Check.Equal("System.Runtime", result.Location!.Library.Name);
    }

    [Test]
    private static async Task Opening_stops_when_cancelled(CancellationToken cancellationToken)
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync().ConfigureAwait(false);
        try
        {
            using ReferenceSet references = await ReferenceSet.OpenAsync(ReferencePack.Folder, cancelled.Token).ConfigureAwait(false);
            Check.Fail("opening should have been cancelled");
        }
        catch (OperationCanceledException)
        {
        }
    }

    [Test]
    private static async Task Missing_folder_is_reported_in_plain_words(CancellationToken cancellationToken)
    {
        string missing = Path.Combine(Path.GetTempPath(), "agni-no-such-folder-" + Guid.NewGuid().ToString("N"));
        try
        {
            using ReferenceSet references = await ReferenceSet.OpenAsync(missing, cancellationToken).ConfigureAwait(false);
            Check.Fail("a missing folder should not open");
        }
        catch (DirectoryNotFoundException exception)
        {
            Check.Contains("does not exist", exception.Message);
        }
    }
}
