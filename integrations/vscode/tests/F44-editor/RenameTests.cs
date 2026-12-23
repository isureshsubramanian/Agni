using System.Text.Json.Nodes;
using Agni.TestRunner;

namespace Agni.Extension.Tests;

internal static class RenameTests
{
    [Test]
    private static async Task Rename_changes_every_use_and_the_program_stays_correct(CancellationToken cancellationToken)
    {
        (string Sample, string File, string Marker, string Name, string Changed)[] rows =
        [
            ("shapes", "shapes.agni", "|width: Side\n    height", "breadth", "main.agni:3 shapes.agni:3"),
            ("shapes", "main.agni", "|width: 3", "breadth", "main.agni:1 shapes.agni:3"),
            ("shapes", "square.agni", "|area(", "surface", "shapes.agni:1 square.agni:1"),
            ("shapes", "square.agni", "|scale: Int", "factor", "shapes.agni:3 square.agni:2"),
            ("shapes", "main.agni", "|Box)", "Crate", "main.agni:1 shapes.agni:3"),
            ("shapes", "main.agni", "|T>(", "Item", "main.agni:3"),
            ("shapes", "main.agni", "|size(", "area_of", "main.agni:2"),
            ("refine", "fast.agni", "|sum_to(", "total", "fast.agni:1 simple.agni:1"),
        ];
        foreach ((string sample, string file, string marker, string name, string changed) in rows)
        {
            await using EditorSession editor = await EditorSession.StartAsync(sample, cancellationToken).ConfigureAwait(false);
            string text = await editor.OpenAsync(file, cancellationToken).ConfigureAwait(false);
            JsonObject changes = await RenameAsync(editor, file, text, marker, name, cancellationToken).ConfigureAwait(false);
            Check.Equal(changed, string.Join(' ', changes.Select(static change => Path.GetFileName(new Uri(change.Key).LocalPath) + ":" + change.Value!.AsArray().Count).Order(StringComparer.Ordinal)), marker);
            foreach ((string uri, JsonNode? edits) in changes)
            {
                string path = new Uri(uri).LocalPath;
                await editor.WriteAsync(path, Edits.Apply(await editor.TextAsync(path, cancellationToken).ConfigureAwait(false), edits!), cancellationToken).ConfigureAwait(false);
            }

            foreach (string each in Directory.EnumerateFiles(editor.Folder, "*.agni"))
            {
                ProcessResult run = await ProcessRun.RunAsync(
                    ProcessRun.DotnetPath(), [Path.Combine(AppContext.BaseDirectory, "agni.dll"), "check", Path.GetFileName(each)], editor.Folder, null, cancellationToken).ConfigureAwait(false);
                Check.Equal(0, run.ExitCode, marker + " " + run.Output + run.Error);
            }
        }
    }

    [Test]
    private static async Task Rename_refuses_unsafe_names_and_says_why(CancellationToken cancellationToken)
    {
        await using EditorSession editor = await EditorSession.StartAsync("shapes", cancellationToken).ConfigureAwait(false);
        string text = await editor.OpenAsync("main.agni", cancellationToken).ConfigureAwait(false);
        (string Marker, string Name, string Reason)[] rows =
        [
            ("|width = 9", "made", "already used in this function"),
            ("|size(", "twice", "already declared"),
            ("|size(", "Size", "cannot be used"),
            ("|size(", "for", "cannot be used"),
            ("|size(", "main", "where a program starts"),
            ("|main()", "start", "where a program starts"),
            ("use |shapes", "forms", "name of a file"),
            ("|print(", "show", "not declared in your files"),
        ];
        foreach ((string marker, string name, string reason) in rows)
        {
            JsonObject parameters = editor.At("main.agni", text, marker);
            parameters["newName"] = name;
            Check.Contains(reason, await editor.RefusalAsync("textDocument/rename", parameters, cancellationToken).ConfigureAwait(false) ?? marker + " was accepted as " + name);
        }

        string broken = text.Replace("made.width", "mad.width", StringComparison.Ordinal);
        await editor.ChangeAsync("main.agni", broken, cancellationToken).ConfigureAwait(false);
        JsonObject field = editor.At("main.agni", broken, "box.|width\n");
        field["newName"] = "breadth";
        Check.Contains("Fix the mistakes", await editor.RefusalAsync("textDocument/rename", field, cancellationToken).ConfigureAwait(false) ?? "accepted");
    }

    [Test]
    private static async Task Rename_leaves_names_that_a_package_may_need(CancellationToken cancellationToken)
    {
        await using EditorSession editor = await EditorSession.StartAsync(null, cancellationToken).ConfigureAwait(false);
        const string Text = "use package \"pricelib\"\n\nrecord Pen: pricelib.Priced {\n    cost: Int\n\n    fn price(count: Int) -> Int {\n        return cost\n    }\n}\n\n"
            + "fn main() {\n    let count = 3\n    let mug = pricelib.make(count: count)\n    print(\"{mug.cents}\")\n}\n";
        await editor.OpenAsync("main.agni", cancellationToken, Text).ConfigureAwait(false);
        foreach ((string marker, string reason) in new[] { ("|price(", "interface from a package"), ("(|count: Int", "interface from a package"), (".|make", "belongs to a package") })
        {
            JsonObject parameters = editor.At("main.agni", Text, marker);
            parameters["newName"] = "other";
            Check.Contains(reason, await editor.RefusalAsync("textDocument/rename", parameters, cancellationToken).ConfigureAwait(false) ?? marker + " was accepted");
        }

        JsonObject changes = await RenameAsync(editor, "main.agni", Text, "|count = 3", "many", cancellationToken).ConfigureAwait(false);
        Check.Contains("let many = 3\n    let mug = pricelib.make(count: many)", Edits.Apply(Text, changes[editor.UriOf("main.agni")]!));
    }

    [Test]
    private static async Task Rename_reads_unsaved_text_and_files_changed_on_disk(CancellationToken cancellationToken)
    {
        await using EditorSession editor = await EditorSession.StartAsync("doubles", cancellationToken).ConfigureAwait(false);
        string text = await editor.OpenAsync("b.agni", cancellationToken).ConfigureAwait(false);
        await editor.WaitForDiagnosticsAsync("b.agni", [], cancellationToken).ConfigureAwait(false);
        string unsaved = "use a\n\n" + text[text.IndexOf("record", StringComparison.Ordinal)..] + "\nfn more() -> Int {\n    return a.double(n: 1, times: 2)\n}\n";
        await editor.ChangeAsync("b.agni", unsaved, cancellationToken).ConfigureAwait(false);
        await editor.RequestAsync("textDocument/codeLens", editor.Document("b.agni"), cancellationToken).ConfigureAwait(false);
        string moved = "\n\n" + await editor.TextAsync("a.agni", cancellationToken).ConfigureAwait(false);
        await editor.WriteAsync("a.agni", moved, cancellationToken).ConfigureAwait(false);
        JsonObject changes = await RenameAsync(editor, "b.agni", unsaved, "a.|double", "twice", cancellationToken).ConfigureAwait(false);
        Check.Equal(unsaved.Replace("a.double(", "a.twice(", StringComparison.Ordinal), Edits.Apply(unsaved, changes[editor.UriOf("b.agni")]!));
        Check.Equal(moved.Replace("double(", "twice(", StringComparison.Ordinal), Edits.Apply(moved, changes[editor.UriOf("a.agni")]!));
    }

    private static async Task<JsonObject> RenameAsync(EditorSession editor, string file, string text, string marker, string name, CancellationToken cancellationToken)
    {
        JsonObject parameters = editor.At(file, text, marker);
        parameters["newName"] = name;
        JsonNode? answer = await editor.RequestAsync("textDocument/rename", parameters, cancellationToken).ConfigureAwait(false);
        return answer!["changes"]!.AsObject();
    }
}
