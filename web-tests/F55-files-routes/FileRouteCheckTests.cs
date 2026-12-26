using System.Reflection;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Lock;
using Agni.Runtime;
using Agni.Semantics;
using Agni.TestRunner;
using Agni.Web.Tests.Routes;

namespace Agni.Web.Tests.FilesRoutes;

internal static class FileRouteCheckTests
{
    private const string Route = "INTENT Shows one item.\nget \"/items/{id}\" access signed_in\nfn get_item(id: Int, page: Int?) -> Text {\n    return \"item\"\n}\n\n";

    private const string Photo = "choice PhotoError {\n    Refused(problem: FileError) from FileError status 422 \"Not kept\"\n}\n\n";

    private static readonly (string What, string Source, string Code)[] s_wrong =
    [
        ("a link to a plain function", "fn total() -> Int {\n    return 1\n}\n\nfn at() -> SitePath {\n    return link total()\n}\n", "AGNI4000"),
        ("a link to an unknown function", "fn at() -> SitePath {\n    return link nothing(id: 1)\n}\n", "AGNI4000"),
        ("a link without the address value", Route + "fn at() -> SitePath {\n    return link get_item()\n}\n", "AGNI4001"),
        ("a link with a value outside the address", Route + "fn at() -> SitePath {\n    return link get_item(id: 1, size: 2)\n}\n", "AGNI4001"),
        ("a link with an unnamed value", Route + "fn at() -> SitePath {\n    return link get_item(1)\n}\n", "AGNI4001"),
        ("a link to a missing file", "static \"site\" at \"/app\" access signed_in\n\nfn at() -> SitePath {\n    return link \"/app/gone.html\"\n}\n", "AGNI4002"),
        ("a link to a file of no static line", "fn at() -> SitePath {\n    return link \"/app/thanks.html\"\n}\n", "AGNI4002"),
        ("a redirect to text", "INTENT Ends.\npost \"/done\" access signed_in\nfn done() -> Redirect {\n    return Redirect(to: \"/thanks\")\n}\n", "AGNI4003"),
        ("a redirect out to text", "INTENT Ends.\npost \"/done\" access signed_in\nfn done() -> RedirectOut {\n    return RedirectOut(to: \"https:SLASHEShelp.example.com/shop\")\n}\n", "AGNI4003"),
        ("a redirect out to an unlisted site", "INTENT Ends.\npost \"/done\" access signed_in\nfn done() -> RedirectOut {\n    return RedirectOut(to: web\"https:SLASHESevil.example.com/shop\")\n}\n", "AGNI3963"),
        ("a redirect out changed after it was made", "fn out(target: WebAddress) -> RedirectOut {\n    var r = RedirectOut(to: web\"https:SLASHEShelp.example.com/shop\")\n    r.to = target\n    return r\n}\n", "AGNI4003"),
        ("a redirect out changed by another function", "fn change(mut place: WebAddress, target: WebAddress) {\n    place = target\n}\n\nfn out(target: WebAddress) -> RedirectOut {\n    var r = RedirectOut(to: web\"https:SLASHEShelp.example.com/shop\")\n    change(mut r.to, target)\n    return r\n}\n", "AGNI4003"),
        ("a static folder that ends with a dot", "static \"site.\" at \"/app\" access signed_in\n", "AGNI4004"),
        ("a static folder in other capitals", "static \"Site\" at \"/app\" access signed_in\n", "AGNI4005"),
        ("a static address with a value","static \"site\" at \"/app/{name}\" access signed_in\n", "AGNI4004"),
        ("a static folder going up", "static \"../site\" at \"/app\" access signed_in\n", "AGNI4004"),
        ("a static folder with a full path", "static \"/etc\" at \"/app\" access signed_in\n", "AGNI4004"),
        ("a static folder with a drive letter", "static \"C:/site\" at \"/app\" access signed_in\n", "AGNI4004"),
        ("a static line opened by key", "static \"site\" at \"/app\" access key StockFeed\n\nchoice Feed {\n    StockFeed\n}\n", "AGNI4004"),
        ("a missing static folder", "static \"nothing\" at \"/app\" access signed_in\n", "AGNI4005"),
        ("a static line on a route", "static \"site\" at \"/app\" access signed_in\n\nINTENT Shows a page.\nget \"/app/thanks.html\" access signed_in\nfn page() -> Text {\n    return \"page\"\n}\n", "AGNI4007"),
        ("two static lines at one address", "static \"site\" at \"/app\" access signed_in\n\nstatic \"private\" at \"/app\" access signed_in\n", "AGNI4007"),
        ("a file below an address of the framework", "static \"account-site\" at \"/\" access signed_in\n", "AGNI4007"),
        ("files for people without an accounts line", "static \"site\" at \"/app\" access signed_in\n", "AGNI3994"),
        ("a role of another choice", "choice Other {\n    Guest\n}\n\nstatic \"site\" at \"/app\" access Guest\n\nINTENT Shows a page.\nget \"/page\" access Manager\nfn page() -> Text {\n    return \"page\"\n}\n", "AGNI3884"),
        ("an upload in a get", "INTENT Takes.\nget \"/photo\" access signed_in\nfn take(photo: Upload) -> Text {\n    return photo.shown_name\n}\n", "AGNI4009"),
        ("an upload without a stated body", "INTENT Takes.\npost \"/photo\" access signed_in\nfn take(photo: Upload) -> Text {\n    return photo.shown_name\n}\n", "AGNI4009"),
        ("two uploads", "INTENT Takes.\npost \"/photo\" access signed_in with body: 1_000_000\nfn take(photo: Upload, other: Upload) -> Text {\n    return photo.shown_name\n}\n", "AGNI4009"),
        ("files made by the program", "fn make() -> Int {\n    let files = Files()\n    return 1\n}\n", "AGNI4010"),
        ("an upload made by the program", "fn make() -> Text {\n    let photo = Upload(shown_name: \"cat.png\")\n    return photo.shown_name\n}\n", "AGNI4010"),
        ("keep without kinds", Photo + "INTENT Takes.\npost \"/photo\" access signed_in with body: 1_000_000\nasync fn take(photo: Upload, files: Files) -> Result<FilePath, PhotoError> {\n    return Ok(await files.keep(photo)?)\n}\n", "AGNI4011"),
        ("keep with an unknown kind", Photo + "INTENT Takes.\npost \"/photo\" access signed_in with body: 1_000_000\nasync fn take(photo: Upload, files: Files) -> Result<FilePath, PhotoError> {\n    return Ok(await files.keep(photo, kinds: [Gif])?)\n}\n", "AGNI4011"),
        ("remove without a path", "INTENT Drops.\ndelete \"/photo\" access signed_in\nfn drop(files: Files) {\n    files.remove()\n}\n", "AGNI4011"),
        ("an own FileError", "choice FileError {\n    Lost\n}\n\nchoice PhotoError {\n    Refused\n}\n\nINTENT Takes.\npost \"/photo\" access signed_in with body: 1_000_000\nasync fn take(photo: Upload, files: Files) -> Result<Text, PhotoError> {\n    let kept = await files.keep(photo, kinds: [Png])\n    return Ok(\"kept\")\n}\n", "AGNI4012"),
        ("link stays a free function name", "fn link(n: Int) -> Int {\n    return n\n}\n\nfn other() -> Int {\n    return link(2) + link (3)\n}\n", ""),
        ("link stays a free value name", "fn other(items: List<Int>) -> Int {\n    let link = 2\n    return link + items.length\n}\n", ""),
    ];

    [Test]
    private static async Task Wrong_links_lines_and_calls_do_not_compile(CancellationToken cancellationToken)
    {
        string folder = FileRouteKit.NewFolder("wrong");
        try
        {
            FileRouteKit.Site(folder);
            foreach (var row in s_wrong)
            {
                CheckedFile file = await FileRouteKit.CheckAsync(folder, FileRouteKit.Written(row.Source) + "\nfn main() {\n    print(\"hi\")\n}\n", cancellationToken).ConfigureAwait(false);
                string[] errors = [.. file.AllDiagnostics.Where(static d => d.Severity == Severity.Error).Select(static d => d.Code + " " + d.Message)];
                if (row.Code.Length == 0)
                {
                    Check.True(errors.Length == 0, row.What + "\n" + string.Join("\n", errors));
                    continue;
                }

                Check.True(errors.Any(e => e.StartsWith(row.Code + " ", StringComparison.Ordinal)), row.What + " gives " + row.Code + "\n" + string.Join("\n", errors));
            }

            string kept = new string('A', 32) + ".png";
            await File.WriteAllTextAsync(Path.Combine(folder, "site", kept), "private", cancellationToken).ConfigureAwait(false);
            CheckedFile hidden = await FileRouteKit.CheckAsync(folder, "static \"site\" at \"/app\" access signed_in\n\nfn main() {\n    print(\"hi\")\n}\n", cancellationToken).ConfigureAwait(false);
            Diagnostic left = hidden.AllDiagnostics.Single(static d => d.Code == "AGNI4006");
            Check.Equal(Severity.Warning, left.Severity, "left-out entries are a warning");
            Check.Contains(".secret (hidden)", left.Message);
            Check.Contains(kept + " (a kept upload", left.Message);
            File.CreateSymbolicLink(Path.Combine(folder, "site", "outside.txt"), Path.Combine(folder, "private", "list.txt"));
            CheckedFile linked = await FileRouteKit.CheckAsync(folder, "static \"site\" at \"/app\" access signed_in\n\nfn main() {\n    print(\"hi\")\n}\n", cancellationToken).ConfigureAwait(false);
            Check.Contains("outside.txt (a link)", linked.AllDiagnostics.Single(static d => d.Code == "AGNI4006").Message);
            CheckedFile plain = await Agni.Emit.ForeignCheck.CheckAsync(Agni.Syntax.Parser.Parse(new SourceFile(Path.Combine(folder, "plain.agni"), "static \"site\" at \"/app\" access signed_in\n")),
                Agni.Emit.TargetProfiles.Default, FileRouteKit.Root, cancellationToken).ConfigureAwait(false);
            Check.True(plain.AllDiagnostics.Any(static d => d.Code == "AGNI4008"), "a static line needs a web program");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    private static async Task Links_are_alike_in_compiled_code_and_the_interpreter(CancellationToken cancellationToken)
    {
        await using FileRouteKit kit = await FileRouteKit.CompileAsync("alike", FileRouteKit.Sample("shop"), cancellationToken).ConfigureAwait(false);
        MethodInfo compiled = kit.Program.GetTypes().Where(static type => !type.IsNested).SelectMany(static type => type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            .First(static method => method.Name == "find_link");
        (string Word, long Page, string Shows)[] rows =
        [
            ("tea", 2, "/find/tea?page=2"),
            ("a b", 1, "/find/a%20b?page=1"),
            ("x/y?z#w&v", 3, "/find/x%2Fy%3Fz%23w%26v?page=3"),
            ("..", 1, "stopped: Agni stopped the program: the link cannot be made: a value made a piece of the address '.' or '..'"),
            (".", 1, "stopped: Agni stopped the program: the link cannot be made: a value made a piece of the address '.' or '..'"),
            ("", 1, "stopped: Agni stopped the program: the link cannot be made: a value left a piece of the address empty"),
        ];
        foreach (var row in rows)
        {
            CoreRunResult run = await CoreInterpreter.CallAsync(kit.Lowered, "find_link", [row.Word, row.Page], TextWriter.Null, null, cancellationToken).ConfigureAwait(false);
            string interpreted = run.Outcome == CoreRunOutcome.Finished ? (string)run.Value! : "stopped: " + run.StopMessage;
            string made = string.Empty;
            ContainedStop? stop = await ContainedWork.Run(() =>
            {
                made = (string)compiled.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [row.Word, row.Page], null)!;
                return Task.CompletedTask;
            }).ConfigureAwait(false);
            string answer = stop is null ? made : "stopped: " + stop.Message;
            Check.True(interpreted.StartsWith(row.Shows, StringComparison.Ordinal), row.Word + " interpreted: " + interpreted);
            Check.True(answer.StartsWith(row.Shows, StringComparison.Ordinal), row.Word + " compiled: " + answer);
        }

        string renamed = FileRouteKit.Sample("shop").Replace("get \"/find/{word}?", "get \"/search/{word}?", StringComparison.Ordinal);
        CheckedFile file = await FileRouteKit.CheckAsync(kit.Folder, renamed, cancellationToken).ConfigureAwait(false);
        CoreRunResult moved = await CoreInterpreter.CallAsync(CoreLowering.Lower(file), "find_link", ["tea", 2L], TextWriter.Null, null, cancellationToken).ConfigureAwait(false);
        Check.Equal("/search/tea?page=2", (string)moved.Value!, "a renamed address renames its links");
    }

    [Test]
    private static async Task Labels_the_interpreter_and_tests_keep_away_from_the_files_folder(CancellationToken cancellationToken)
    {
        await using FileRouteKit kit = await FileRouteKit.CompileAsync("labels", FileRouteKit.Sample("shop"), cancellationToken).ConfigureAwait(false);
        FunctionReach reach = FunctionReach.Of(kit.Lowered);
        (string Function, string Labels)[] rows =
        [
            ("add_photo", "writes files"),
            ("remove_photo", "writes files"),
            ("send_photo", "reads files"),
            ("where_is", string.Empty),
            ("help", string.Empty),
        ];
        foreach (var row in rows)
        {
            Check.Equal(row.Labels, string.Join(", ", FunctionLabelNames.Names(reach.LabelsOf(row.Function))), row.Function);
        }

        Check.Equal("add_photo writes files: it keeps an uploaded file", reach.PathTo("add_photo", FunctionLabels.WritesFiles)?.Reading, "the reason");
        object upload = new CoreDataValue(BuiltInTypes.UploadName, BuiltInTypes.UploadName, ["cat.png", 1L]);
        object files = new CoreDataValue(BuiltInTypes.FilesName, BuiltInTypes.FilesName, []);
        CoreRunResult run = await CoreInterpreter.CallAsync(kit.Lowered, "add_photo", [3L, upload, files], TextWriter.Null, null, cancellationToken).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.FileAccess, run.Outcome, run.StopMessage);
        Check.Equal(CoreFileRoutes.NotInterpreted, run.StopMessage);
        CoreRunResult inTest = await DatabaseTests.InTestAsync(
            () => CoreInterpreter.CallAsync(kit.Lowered, "remove_photo", ["A.png", files], TextWriter.Null, null, cancellationToken), cancellationToken).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.Stopped, inTest.Outcome, inTest.StopMessage);
        Check.Contains(FileAccessChecks.InTests, inTest.StopMessage ?? "no stop");
        ContainedStop? stop = await DatabaseTests.InTestAsync(
            () => ContainedWork.Run(() => FileRoutes.KeepAsync(1, new AgniList<string>(0), new Agni.Runtime.SourceLocation("shop.agni", 1, 1))), cancellationToken).ConfigureAwait(false);
        Check.Contains(FileAccessChecks.InTests, stop?.Message ?? "no stop");
        CoreRunResult link = await CoreInterpreter.CallAsync(kit.Lowered, "where_is", [5L], TextWriter.Null, null, cancellationToken).ConfigureAwait(false);
        Check.Equal("/items/5", (string)link.Value!, "a link is computed by the interpreter");
    }

    [Test]
    private static async Task Public_files_need_a_person_and_kept_files_need_WEB_FILES(CancellationToken cancellationToken)
    {
        await using FileRouteKit kit = await FileRouteKit.CompileAsync("approve", FileRouteKit.Sample("shop"), cancellationToken).ConfigureAwait(false);
        CheckedFile file = await FileRouteKit.CheckAsync(kit.Folder, FileRouteKit.Sample("shop") + "\nstatic \"private\" at \"/staff\" access signed_in\n\n" + FileRouteKit.Login, cancellationToken).ConfigureAwait(false);
        OpenItem[] open = [.. PublicRoutes.Of(file, "shop").Where(static item => item.Kind == OpenKind.PublicFiles)];
        Check.Equal(1, open.Length, "only the public static line needs a person");
        Check.Equal("/app", open[0].Subject);
        Check.Equal("shop.site", open[0].Function);
        Check.Contains("everybody can read the files of shop.site at /app, also people who are not signed in", open[0].Plain);
        Check.True(OpenKind.Find("public files") == OpenKind.PublicFiles, "the kind is read back from the approval file");
        Check.True(new OpenApproval(OpenKind.PublicFiles, "shop", "/app", "shop.site", "Pat").Covers(open[0]), "an approval covers the line");
        Check.True(!new OpenApproval(OpenKind.PublicRoute, "shop", "/app", "shop.site", "Pat").Covers(open[0]), "a route approval does not cover files");
        IReadOnlyList<Diagnostic> asked = await PublicRoutes.CheckAsync([file], "shop", static path => "agni contracts " + path + " --approve", cancellationToken).ConfigureAwait(false);
        Check.Contains("Everybody can read these files", string.Join("\n", asked.Select(static d => d.Message)));

        await ApprovalStepAsync(cancellationToken).ConfigureAwait(false);
        var none = new Dictionary<string, string>();
        WebSettingsReport missing = WebSettings.Read(UnusedRequestLog.Instance, [], none.GetValueOrDefault, needsFiles: true);
        Check.True(!missing.IsGood, "a program asking for files needs WEB_FILES");
        Check.Contains("WEB_FILES", missing.ToString());
        Check.Contains("files: Files", missing.ToString());
        var given = new Dictionary<string, string> { [WebSettingNames.Files] = kit.Folder };
        WebSettingsReport good = WebSettings.Read(UnusedRequestLog.Instance, [], given.GetValueOrDefault, needsFiles: true);
        Check.Equal(kit.Folder, good.Settings?.FilesFolder, good.ToString());

        string program = kit.Program.Location;
        ProcessResult ran = await ProcessRun.RunAsync(ProcessRun.DotnetPath(), [program], kit.Folder,
            new Dictionary<string, string?> { ["WEB_LISTEN"] = Routes.ServedSite.FreeAddress(), ["TMPDIR"] = kit.Folder, ["WEB_FILES"] = null }, cancellationToken).ConfigureAwait(false);
        Check.Equal(70, ran.ExitCode, ran.Output + ran.Error);
        Check.Contains("WEB_FILES", ran.Error);
        Check.True(!ran.Output.Contains("Listening on", StringComparison.Ordinal), "the server does not start without the files folder");
    }

    private static async Task ApprovalStepAsync(CancellationToken cancellationToken)
    {
        string folder = FileRouteKit.NewFolder("step");
        try
        {
            FileRouteKit.Site(folder);
            string program = Path.Combine(folder, "main.agni");
            await File.WriteAllTextAsync(Path.Combine(folder, "agni.toml"), ApprovalKit.ShopProject, cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(program, FileRouteKit.Sample("approve"), cancellationToken).ConfigureAwait(false);
            (int exit, string output, string shown) = await ApprovalKit.InProcessAsync(folder, "no\n", cancellationToken, "contracts", "main.agni", "--approve").ConfigureAwait(false);
            Check.True(exit != 0, output + shown);
            Check.Contains("static \"site\" at \"/app\" access public: everybody can read the files of main.site at /app", shown);
            Check.Contains("Type yes to let everybody read these files.", shown);
            Check.DoesNotContain("these routes", shown);
            Check.True(!File.Exists(ApprovalKit.Baseline(folder)), "a refused approval writes no approval file");
            (exit, output, shown) = await ApprovalKit.InProcessAsync(folder, null, cancellationToken, "contracts", "main.agni").ConfigureAwait(false);
            Check.Contains("Static files:\n   static \"site\" at \"/app\" access public\n     Everybody can read the files of site at /app, also people who are not signed in.\n", output);
            (exit, output, shown) = await ApprovalKit.InProcessAsync(folder, null, cancellationToken, "contracts", "main.agni", "--json").ConfigureAwait(false);
            Check.Contains("\"staticLines\"", output);
            await ApprovalKit.ApproveAsync(folder, "main.agni", cancellationToken).ConfigureAwait(false);

            (exit, output, shown) = await ApprovalKit.InProcessAsync(folder, null, cancellationToken, "edit", "main.agni", "insert-function", "--after", "static \"site\"", "--text", "fn helper() -> Int {\n    return 1\n}").ConfigureAwait(false);
            Check.Equal(0, exit, output + shown);
            Check.Contains("access public\n\nfn helper() -> Int {", await File.ReadAllTextAsync(program, cancellationToken).ConfigureAwait(false));

            (string What, string Source, int Unapproved)[] rows =
            [
                ("the approved line", FileRouteKit.Sample("approve"), 0),
                ("another folder", FileRouteKit.Sample("approve").Replace("\"site\"", "\"private\"", StringComparison.Ordinal), 1),
                ("a folder inside it", FileRouteKit.Sample("approve").Replace("\"site\"", "\"site/css\"", StringComparison.Ordinal), 1),
                ("another address", FileRouteKit.Sample("approve").Replace("/app", "/", StringComparison.Ordinal), 1),
            ];
            foreach (var row in rows)
            {
                await File.WriteAllTextAsync(program, row.Source, cancellationToken).ConfigureAwait(false);
                (_, output, shown) = await ApprovalKit.InProcessAsync(folder, null, cancellationToken, "check", "main.agni").ConfigureAwait(false);
                Check.Equal(row.Unapproved, ApprovalKit.Unapproved(output + shown), row.What + "\n" + output + shown);
            }

            await File.WriteAllTextAsync(program, FileRouteKit.Sample("approve-all"), cancellationToken).ConfigureAwait(false);
            (exit, output, shown) = await ApprovalKit.InProcessAsync(folder, "yes\n", cancellationToken, "contracts", "main.agni", "--approve", "--by", ApprovalKit.Person).ConfigureAwait(false);
            Check.Equal(0, exit, output + shown);
            Check.Contains("Type yes to let everybody call these routes, everybody read these files and every caller of the routes reach every row of these tables.", shown);
            Check.Contains("everybody can read the files of main.private at /list", shown);
            Check.Contains("added public files /list that everybody can read, from the folder main.private, approved by " + ApprovalKit.Person, output);
            Baseline approved = (await ApprovalLock.ReadAsync(new SourceFile(program, string.Empty), ApprovalKit.Baseline(folder), "main.baseline.json", cancellationToken).ConfigureAwait(false)).Item1!;
            Check.Equal("public files, public files, public route, shared table", string.Join(", ", approved.OpenToEverybody.Select(static a => a.Kind.Name)), "three kinds in one file");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private sealed class UnusedRequestLog : IRequestLog
    {
        public static UnusedRequestLog Instance { get; } = new();

        public void Write(RequestLogLine line)
        {
        }

        public void Write(RefusedSummaryLine line)
        {
        }
    }
}
