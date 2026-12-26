using System.Text.Json;
using System.Text.RegularExpressions;
using Agni.TestRunner;
using Agni.Web.Tests.Lines;
using Agni.Web.Tests.Routes;
using Agni.Web.Tests.WebTesting;

namespace Agni.Web.Tests.EdgeTesting;

internal static partial class EdgeTestsTests
{
    private const string Owned = "owned \"notes.person_id\" also change Staff";

    private const string Shared = "shared \"notes\"";

    private const string SetByOwner = " from notes where person_id = $owner order by id";

    private static readonly (string Name, string[] Changes, string[] Failures)[] s_mistakes =
    [
        ("the owner rule of a list is gone", [Owned, Shared, SetByOwner, " from notes order by id"],
            ["GET /notes: another person asks for the rows of notes"]),
        ("the owner rule of a change is gone", [Owned, Shared, "delete from notes where person_id = $owner and id = $1", "delete from notes where id = $1"],
            ["DELETE /notes/{id}: another person asks for the rows of notes"]),
        ("a range is missing", ["stars: Stars", "stars: Int"],
            ["POST /reviews: stars is the largest number", "POST /reviews: stars is the smallest number"]),
        ("a role is forgotten", ["get \"/staff\" access Staff", "get \"/staff\" access signed_in"],
            ["GET /staff: a signed-in person without a role asks", "GET /staff: a person with only the role Member asks"]),
        ("a fresh proof is forgotten", ["delete \"/all-notes/{id}\" access Staff needs fresh", "delete \"/all-notes/{note}\" access Staff", "db: Database, id: Int) -> Result<Int, BoardError> {\n    let gone = (await db.change(sql\"delete from notes where id = $1\", id,", "db: Database, note: Int) -> Result<Int, BoardError> {\n    let gone = (await db.change(sql\"delete from notes where id = $1\", note,"],
            ["DELETE /all-notes/{note}: the person did not prove again who they are"]),
        ("a route stops for an empty list", ["return count\n", "return count + review.words[0].length\n"],
            ["POST /reviews: words is empty"]),
        ("a secret is in an answer", ["return settings.board", "return settings.mail_token"],
            ["GET /staff: everything fits"]),
    ];

    private const string OwnedVisits = "owned \"visit.person_id\"";

    private const string OwnedLines = "owned \"visit_line.visit_id\" through \"visit.id\"";

    private static readonly string[] s_shared = [OwnedVisits, "shared \"visit\"", OwnedLines, "shared \"visit_line\""];

    private static readonly (string Name, string[] Changes, string Open)[] s_opened =
    [
        ("nothing", [], string.Empty),
        ("a list without a text", [.. s_shared, "from visit where person_id = $owner order", "from visit order"], "GET /visits: another person asks for the rows of visit"),
        ("the number stands in the body", [.. s_shared, "where id = $2 and person_id = $owner\", \"{move.day}\"", "where id = $2\", \"{move.day}\""], "POST /visits/move: another person asks for the rows of visit"),
        ("only a mark is set", [.. s_shared, "where id = $2 and person_id = $owner\", true", "where id = $2\", true"], "POST /visits/{id}/end: another person asks for the rows of visit"),
        ("rows without a person of their own", [OwnedLines, "shared \"visit_line\"", "join visit v on v.id = l.visit_id where v.id = $1 and v.person_id = $owner", "where l.visit_id = $1"],
            "GET /visits/{visit}/lines: another person asks for the rows of visit_line"),
        ("a search", [.. s_shared, "where v.person_id = $owner and l.text", "where l.text"], "GET /lines?word={word}: another person asks for the rows of visit_line"),
        ("one of two numbers", [.. s_shared, "points - 1 where id = $1 and person_id = $owner", "points - 1 where id = $1"], "POST /points: another person asks for the rows of visit"),
    ];

    [Test(TimeoutSeconds = 240)]
    public static async Task What_a_person_opened_is_named(CancellationToken cancellationToken)
    {
        foreach ((string name, string[] changes, string open) in s_opened)
        {
            using WebTestKit kit = await ApprovedAsync("edge-opened", EdgeKit.Changed(EdgeKit.Diary, changes), cancellationToken).ConfigureAwait(false);
            (int code, string output) = await EdgeKit.GenerateAsync(kit, inProcess: true, cancellationToken, "--json").ConfigureAwait(false);
            Check.Equal(0, code, name + "\n" + output);
            Check.Contains("\"webRequests\":{\"status\":\"passed\"", output);
            Check.Equal(open, string.Join("\n", EdgeKit.Failures(output, "open")), name + "\n" + output);
        }
    }

    [Test(TimeoutSeconds = 240)]
    public static async Task A_right_program_passes_with_the_same_requests_each_time(CancellationToken cancellationToken)
    {
        using WebTestKit kit = await ApprovedAsync("edge-right", EdgeKit.Board, cancellationToken).ConfigureAwait(false);
        (int code, string output) = await EdgeKit.GenerateAsync(kit, inProcess: true, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, code, output);
        Check.Contains("TRIED     GET /notes/{id}  (11 requests)\n", output);
        Check.Contains(" 0 failed, 2 skipped in ", output);
        Check.Contains("2 x every role that may ask may also reach the rows of other people\n", output);
        Check.Contains("These requests are not counted as tests, and they prove nothing", output);
        (_, string again) = await EdgeKit.GenerateAsync(kit, inProcess: true, cancellationToken).ConfigureAwait(false);
        Check.Equal(Times().Replace(output, "in"), Times().Replace(again, "in"), "a second run makes the same requests");
    }

    [Test(TimeoutSeconds = 240)]
    public static async Task Each_mistake_makes_only_its_own_requests_fail(CancellationToken cancellationToken)
    {
        using WebTestKit kit = await ApprovedAsync("edge-mistakes", EdgeKit.Board, cancellationToken).ConfigureAwait(false);
        (int described, string said) = await WebTestKit.ToolAsync(cancellationToken, "web", "describe", kit.Main).ConfigureAwait(false);
        Check.Equal(0, described, said);
        foreach ((string name, string[] changes, string[] failures) in s_mistakes)
        {
            await File.WriteAllTextAsync(kit.Main, EdgeKit.Changed(EdgeKit.Board, changes), cancellationToken).ConfigureAwait(false);
            (int code, string output) = await EdgeKit.GenerateAsync(kit, inProcess: true, cancellationToken, "--json").ConfigureAwait(false);
            Check.Equal(1, code, name + "\n" + output);
            Check.Equal(string.Join("\n", failures), string.Join("\n", EdgeKit.Failures(output)), name);
            Check.True(!name.StartsWith("a secret", StringComparison.Ordinal) || output.Contains("\"test\":\"\"", StringComparison.Ordinal), "a test that would pass is not offered for a secret");
        }
    }

    [Test(TimeoutSeconds = 240)]
    public static async Task What_cannot_be_tried_is_named_with_its_reason(CancellationToken cancellationToken)
    {
        using WebTestKit desk = await DeskAsync("edge-desk", EdgeKit.Desk, cancellationToken).ConfigureAwait(false);
        (int code, string output) = await EdgeKit.GenerateAsync(desk, inProcess: false, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, code, output);
        Check.Contains("""
            PARTLY    GET /export  (5 requests, 1 skipped)
            TRIED     GET /items  (8 requests)
            TRIED     POST /orders  (22 requests, 1 skipped)
            TRIED     STATIC /papers  (3 requests)
            TRIED     an address of no route  (1 request)
            """, output);
        Check.Contains("1 x only a program with a key may ask, and a test has no keys\n", output);
        await File.WriteAllTextAsync(Path.Combine(desk.Folder, "office.agni"),
            EdgeKit.Changed(EdgeKit.Office, "    pieces: Pieces\n", "    pieces: Pieces\n" + string.Concat(Enumerable.Range(1, 9).Select(static at => $"    n{at}: Int\n"))), cancellationToken).ConfigureAwait(false);
        (code, output) = await EdgeKit.GenerateAsync(desk, inProcess: false, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, code, output);
        Check.Contains("TRIED     POST /orders  (60 requests, 35 skipped)\n", output);
        Check.Contains("34 x more than 60 requests for one route\n", output);
        using WebTestKit outside = await WebTestKit.OpenAsync("edge-outside", EdgeKit.Outside, cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(outside.Main, EdgeKit.Changed(EdgeKit.Outside, "FOLDER", outside.Folder.Replace('\\', '/')), cancellationToken).ConfigureAwait(false);
        (code, output) = await EdgeKit.GenerateAsync(outside, inProcess: false, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, code, output);
        Check.Contains("PARTLY    POST /words/{word}  (1 request, 1 skipped)\n", output);
        Check.Contains("1 x the route runs other .NET code, and a made request could do harm outside the program", output);
        Check.True(!File.Exists(Path.Combine(outside.Folder, "kept.txt")), "no made request reaches other .NET code");
        using WebTestKit board = await ApprovedAsync("edge-no-database", EdgeKit.Board, cancellationToken).ConfigureAwait(false);
        (code, output) = await EdgeKit.GenerateAsync(board, inProcess: false, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, code, output);
        Check.Contains("the test database did not open, so there are no rows to ask for; set DATABASE_TEST_URL\n", output);
        Check.Contains("PARTLY    GET /notes  (2 requests, 2 skipped)\n", output);
    }

    [Test(TimeoutSeconds = 240)]
    public static async Task A_failed_request_is_given_as_a_test_that_repeats_it(CancellationToken cancellationToken)
    {
        const string Wrong = "{order.pieces * 1_000_000_000_000_000_000}";
        using WebTestKit kit = await DeskAsync("edge-paste", EdgeKit.Changed(EdgeKit.Desk, "{order.pieces}", Wrong), cancellationToken).ConfigureAwait(false);
        (int code, string output) = await EdgeKit.GenerateAsync(kit, inProcess: false, cancellationToken).ConfigureAwait(false);
        Check.Equal(1, code, output);
        string test = "\n" + EdgeKit.Pasted(output);
        await File.AppendAllTextAsync(kit.Main, test, cancellationToken).ConfigureAwait(false);
        (code, output) = await WebTestKit.ToolAsync(cancellationToken, "test", kit.Main).ConfigureAwait(false);
        Check.Equal(1, code, output);
        Check.Contains("FAIL  edge: POST /orders, pieces is 11", output);
        await File.WriteAllTextAsync(kit.Main, EdgeKit.Desk + test, cancellationToken).ConfigureAwait(false);
        (code, output) = await WebTestKit.ToolAsync(cancellationToken, "test", kit.Main).ConfigureAwait(false);
        Check.Equal(0, code, output);
    }

    [Test(TimeoutSeconds = 240)]
    public static async Task Made_requests_never_count_as_tests(CancellationToken cancellationToken)
    {
        using WebTestKit kit = await DeskAsync("edge-count", EdgeKit.Desk, cancellationToken).ConfigureAwait(false);
        (_, string before) = await WebTestKit.ToolAsync(cancellationToken, "contracts", kit.Main, "--json").ConfigureAwait(false);
        (int code, string output) = await EdgeKit.GenerateAsync(kit, inProcess: false, cancellationToken, "--json").ConfigureAwait(false);
        Check.Equal(0, code, output);
        using var document = JsonDocument.Parse(output);
        JsonElement requests = document.RootElement.GetProperty("webRequests");
        Check.Equal("no-tests partly False 39", $"{document.RootElement.GetProperty("status")} {requests.GetProperty("status")} {requests.GetProperty("countsAsTests")} {requests.GetProperty("tried")}", output);
        Check.Equal("0 0", $"{document.RootElement.GetProperty("tested")} {document.RootElement.GetProperty("total")}", output);
        (_, string after) = await WebTestKit.ToolAsync(cancellationToken, "contracts", kit.Main, "--json").ConfigureAwait(false);
        Check.Equal(before, after, "the contract sheet stays as it was");
        Check.Equal("agni.toml main.agni office.agni papers", string.Join(' ', Directory.EnumerateFileSystemEntries(kit.Folder).Select(Path.GetFileName).Order(StringComparer.Ordinal)), "no file is left");
    }

    private static async Task<WebTestKit> DeskAsync(string name, string source, CancellationToken cancellationToken)
    {
        WebTestKit kit = await WebTestKit.OpenAsync(name, source, cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(kit.Folder, "office.agni"), EdgeKit.Office, cancellationToken).ConfigureAwait(false);
        string papers = Directory.CreateDirectory(Path.Combine(kit.Folder, "papers")).FullName;
        await File.WriteAllTextAsync(Path.Combine(papers, "list.txt"), "tea\n", cancellationToken).ConfigureAwait(false);
        return kit;
    }

    private static async Task<WebTestKit> ApprovedAsync(string name, string source, CancellationToken cancellationToken)
    {
        WebTestKit kit = await WebTestKit.OpenAsync(name, source, cancellationToken).ConfigureAwait(false);
        await RealSqlite.RunAsync(kit.Database, cancellationToken,
            "create table visit (id integer primary key, person_id integer not null, day text not null, done boolean not null, points integer not null)",
            "create table visit_line (id integer primary key, visit_id integer not null references visit(id), text text not null)").ConfigureAwait(false);
        await kit.CreateDatabaseAsync(cancellationToken).ConfigureAwait(false);
        await ApprovalKit.ApproveAsync(kit.Folder, "main.agni", cancellationToken).ConfigureAwait(false);
        return kit;
    }

    [GeneratedRegex("in [0-9]+\\.[0-9] s")]
    private static partial Regex Times();
}
