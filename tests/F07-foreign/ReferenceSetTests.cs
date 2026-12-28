using Agni.Metadata;
using Agni.Metadata.Foreign;
using Agni.TestRunner;

namespace Agni.Tests.Foreign;

internal static class ReferenceSetTests
{
    [Test(Smoke = true)]
    private static Task Reference_set_indexes_and_resolves_public_types(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("library index", Every_library_in_the_pack_is_opened_and_indexed),
                ("type forwarders", Resolution_follows_type_forwarders_to_the_defining_library),
                ("nested public type", Nested_public_type_is_found_by_plus_name),
            ],
            cancellationToken);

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

    private static async Task Resolution_follows_type_forwarders_to_the_defining_library(CancellationToken cancellationToken)
    {
        (string Library, TypeKey Type, string? ExpectedLibrary, bool CheckForwarder)[] rows =
        [
            ("System.IO.FileSystem", new TypeKey("System.IO", "File"), "System.Runtime", true),
            ("mscorlib", new TypeKey("System", "Object"), "System.Runtime", false),
            ("mscorlib", new TypeKey("System", "Environment+SpecialFolder"), "System.Runtime", false),
            ("netstandard", new TypeKey("System", "Object"), "System.Runtime", false),
            ("No.Such.Library", new TypeKey("System", "Object"), null, false),
        ];
        ReferenceSet references = await ReferencePack.OpenAsync(cancellationToken).ConfigureAwait(false);
        foreach (var row in rows)
        {
            if (row.CheckForwarder)
            {
                LibraryFile fileSystem = references.Library(row.Library)!;
                Check.True(fileSystem.Forwarders.ContainsKey(row.Type), row.Library + " should forward System.IO.File");
                Check.True(!fileSystem.PublicTypes.ContainsKey(row.Type), row.Library + " should not define System.IO.File itself");
            }

            TypeLocation? resolved = references.Resolve(row.Library, row.Type);
            if (row.ExpectedLibrary is null)
            {
                Check.True(resolved is null, row.Library + ": an unknown library resolves to nothing");
            }
            else
            {
                Check.Equal(row.ExpectedLibrary, resolved?.Library.Name, row.Library + ": defining library");
            }
        }
    }

    private static async Task Nested_public_type_is_found_by_plus_name(CancellationToken cancellationToken)
    {
        ReferenceSet references = await ReferencePack.OpenAsync(cancellationToken).ConfigureAwait(false);
        TypeLookupResult result = ForeignLookup.FindType(references, "System.Environment+SpecialFolder");
        Check.True(result.Found, result.Problem ?? "not found");
        Check.Equal("System.Runtime", result.Location!.Library.Name);
    }

    [Test]
    private static Task Opening_reference_sets_handles_cancellation_and_missing_folders(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("cancelled", Opening_stops_when_cancelled),
                ("missing folder", Missing_folder_is_reported_in_plain_words),
            ],
            cancellationToken);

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
