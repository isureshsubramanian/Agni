using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Redis;
using Agni.Runtime;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;
using Agni.Tests.Database;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;
using Agni.Tests.Tooling;

namespace Agni.Tests.DatabaseGroup;

internal static class RedisTests
{
    private const string Import = "use package \"Agni.Redis\"\n";

    private const string Address = "redis://u:p@127.0.0.1:6379";
    private const string Key = "key\r\nDEL next";
    private const string Value = "é\r\n*2\0";
    private static readonly Step Multi = Reply("+OK\r\n", "MULTI");
    private static readonly Step Auth = Reply("+OK\r\n", "AUTH", "u", "p");

    [Test]
    private static async Task Redis_frames_inputs_and_keeps_add_atomic(CancellationToken cancellationToken)
    {
        (string label, string operation, Step[] steps, object? expected, string failure)[] cases =
        [
            ("text", "get", [Reply(Bulk(Value), "GET", Key)], Value, ""),
            ("absent", "get", [Reply("$-1\r\n", "GET", Key)], null, ""),
            ("set", "set", [Reply("+OK\r\n", "SET", Key, Value, "EX", "31536000")], null, ""),
            ("remove missing", "remove", [Reply(":0\r\n", "DEL", Key)], null, ""),
            ("remove existing", "remove", [Reply(":1\r\n", "DEL", Key)], null, ""),
            ("add new", "add", [Multi, AddStep("*2\r\n+OK\r\n:1\r\n")], 1L, ""),
            ("add existing", "add", [Multi, AddStep("*2\r\n$-1\r\n:42\r\n")], 42L, ""),
            ("add null array", "add", [Multi, AddStep("*-1\r\n")], null, "ConnectionLost"),
            ("add conditional null", "add", [Multi, AddStep("*2\r\n$-1\r\n:42\r\n")], 42L, ""),
            ("add counted without its lifetime", "add", [Multi, AddStep("*2\r\n-NOPERM private\r\n:42\r\n")], null, "Other"),
            ("add with both refused", "add", [Multi, AddStep("*2\r\n-NOPERM private\r\n-NOPERM private\r\n")], null, "NotAllowed"),
            ("add queue refusal", "add", [Multi, AddStep("-EXECABORT private\r\n", "-NOPERM private\r\n+QUEUED\r\n")], null, "NotAllowed"),
            ("add without the right to start a block", "add", [Reply("-NOPERM private\r\n", "MULTI")], null, "NotAllowed"),
            ("add on a server without blocks", "add", [Reply("-ERR unknown command private\r\n", "MULTI")], null, "Refused"),
            ("add refused at the end of the block", "add", [Multi, AddStep("-NOPERM private\r\n")], null, "NotAllowed"),
            ("add with full memory at the end", "add", [Multi, AddStep("-OOM private\r\n")], null, "Refused"),
            ("add made the name without counting", "add", [Multi, AddStep("*2\r\n+OK\r\n-NOPERM private\r\n")], null, "Other"),
            ("add without the right to finish the block", "add", [Multi, AddStep("-EXECABORT Transaction discarded because of: NOPERM private\r\n")], null, "NotAllowed"),
            ("add with a repeated reason", "add", [Multi, AddStep("-EXECABORT because of: EXECABORT because of: \r\n")], null, "Refused"),
            ("add lost commit reply", "add", [Multi, AddStep("") with { End = true }], null, "ConnectionLost"),
            ("add unexpected nested reply", "add", [Multi, AddStep("*2\r\n*1\r\n+OK\r\n:1\r\n")], null, "ConnectionLost"),
            ("add excess array length", "add", [Multi, AddStep("*99999999\r\n")], null, "ConnectionLost"),
            ("noncanonical integer reply", "add", [Multi, AddStep("*2\r\n$-1\r\n:01\r\n")], null, "ConnectionLost"),
            ("stored noninteger", "add", [Multi, AddStep("*2\r\n$-1\r\n-ERR value is not an integer or out of range\r\n")], null, "Refused"),
            ("overflow", "add", [Multi, AddStep("*2\r\n$-1\r\n-ERR increment or decrement would overflow\r\n")], null, "Refused"),
            ("error and invalid tail", "add", [Multi, AddStep("*2\r\n-NOPERM private\r\n+OK\r\n")], null, "ConnectionLost"),
            ("extra after add", "add", [Multi, AddStep("*2\r\n+OK\r\n:42\r\n:0\r\n")], null, "ConnectionLost"),
            ("extra beyond read buffer", "add", [Multi, AddStep("*2\r\n+OK\r\n:42\r\n:0\r\n")], null, "ConnectionLost"),
            ("add minimum integer", "add", [Multi, AddStep("*2\r\n$-1\r\n:-9223372036854775808\r\n")], long.MinValue, ""),
        ];

        foreach (var row in cases)
        {
            bool reuse = row.failure == "" || row.label is "stored noninteger" or "overflow";
            Step[] sessionSteps = reuse ? [Auth, .. row.steps, Reply(Bulk(Value), "GET", Key)] : [Auth, .. row.steps];
            int chunkSize = row.label switch { "extra after add" => int.MaxValue, "extra beyond read buffer" => 1, _ => 3 };
            var session = new Script(sessionSteps, chunkSize);
            var server = new PretendServer(session);
            using RedisStore store = await server.OpenAsync(cancellationToken).ConfigureAwait(false);
            LibraryAnswer answer = await CallAsync(store, row.operation, cancellationToken).ConfigureAwait(false);
            Check.Equal(row.failure, answer.FailureKind, row.label);
            if (!answer.Failed)
            {
                Check.Equal(row.operation is "get" or "add" ? 1L : 0L, answer.Count, row.label);
                Check.True(Equals(row.expected, answer.Rows.SingleOrDefault()?[0]), row.label);
            }

            if (reuse)
            {
                Check.Equal(Value, (await store.Get(Key, cancellationToken).ConfigureAwait(false)).TextAt(0, 0), row.label);
                Check.True(!session.Closed, row.label);
            }
            else
            {
                Check.True(session.Closed, row.label);
            }

            Check.DoesNotContain("private", answer.FailureMessage);
            Check.Equal(row.failure is "ConnectionLost", answer.FailureMessage.Contains("may or may not have been made", StringComparison.Ordinal), row.label);
            Check.Equal(0, session.Remaining, row.label);
            Check.Equal(1, server.Opened, row.label);
            store.Dispose();
            Check.True(session.Closed, row.label);
        }

        string source = await File.ReadAllTextAsync(Path.Combine(Repo.Root, "samples", "redis-visits", "main.agni"), cancellationToken).ConfigureAwait(false);
        using CodeGenKit compiler = CodeGenKit.Open("redis-visits");
        CompileResult compiled = await compiler.CompileAsync(source, "redis.agni", cancellationToken).ConfigureAwait(false);
        Check.True(compiled.Succeeded, DiagnosticText.Format(compiled.Diagnostics) + string.Join(" ", compiled.Problems));
        Check.True(compiled.DatabasePackages.Count == 0, "A Redis-only program has no database dependency.");
        Check.SameItems(["Agni.Redis.dll", "Agni.Runtime.dll"],
            Directory.EnumerateFiles(compiler.OutputFolder, "Agni.*.dll").Select(Path.GetFileName).Order(StringComparer.Ordinal));

        using CliKit cli = CliKit.Open("redis-test");
        await cli.WriteAsync("redis.agni", source + """

            test "redis is refused" {
                match await redis.open() {
                    Ok(_) => { assert false }
                    Err(problem) => {
                        assert problem.kind == "NotAllowed"
                        assert problem.message == "Redis cannot open a live connection inside an Agni test."
                    }
                }
            }
            """, cancellationToken).ConfigureAwait(false);
        ProcessResult tested = await cli.AgniAsync(cancellationToken, "test", "redis.agni").ConfigureAwait(false);
        Check.Equal(0, tested.ExitCode, tested.Output + tested.Error);
        Check.Contains("PASS  redis is refused", tested.Output);

        using DatabaseCallKit compiledCalls = await DatabaseCallKit.CompileAsync(
            "redis-answers", DatabaseCallKit.Lower(source + """

            fn show_visit(found: Result<Int, redis.RedisError>) -> Text {
                return "{found}"
            }
            """), cancellationToken).ConfigureAwait(false);
        foreach (string get in new[] { Bulk("ann"), "$-1\r\n" })
        {
            var server = new PretendServer(new Script([Auth, Reply("+OK\r\n", "SET", "last", "ann", "EX", "3600"), Reply(get, "GET", "last"),
                Multi, AddStep("*2\r\n+OK\r\n:1\r\n", key: "visits", seconds: "86400")]));
            using RedisStore store = await server.OpenAsync(cancellationToken).ConfigureAwait(false);
            TextWriter shown = Console.Out;
            using var printed = new StringWriter();
            object? result;
            try
            {
                Console.SetOut(printed);
                result = await compiledCalls.CallAsync("visits", store, "ann").ConfigureAwait(false);
            }
            finally
            {
                Console.SetOut(shown);
            }

            Check.Equal(get == Bulk("ann") ? "Some(\"ann\")" : "None", printed.ToString().Trim(), "what the sample prints");
            Check.Equal("Ok(1)", (string?)await compiledCalls.CallAsync("show_visit", result).ConfigureAwait(false));
            Check.Equal(1, server.Opened);
        }

        string largestKey = new('é', 256);
        string largestValue = new('é', 524288);
        var boundary = new Script([Auth, Reply(Bulk(largestValue), "GET", largestKey)]);
        using RedisStore bound = await new PretendServer(boundary).OpenAsync(cancellationToken).ConfigureAwait(false);
        LibraryAnswer maximum = await bound.Get(largestKey, cancellationToken).ConfigureAwait(false);
        Check.True(!maximum.Failed && maximum.TextAt(0, 0) == largestValue, "The largest permitted text and key must fit.");
        var first = new Script([Auth, Multi, AddStep("") with { Response = null }]);
        var second = new Script([Auth, Multi, AddStep("", increment: "-3") with { Response = null }]);
        var concurrent = new PretendServer(first, second);
        using RedisStore left = await concurrent.OpenAsync(cancellationToken).ConfigureAwait(false);
        using RedisStore right = await concurrent.OpenAsync(cancellationToken).ConfigureAwait(false);
        Task<LibraryAnswer> leftAdd = left.Add(Key, 1, 1, cancellationToken);
        Task<LibraryAnswer> rightAdd = right.Add(Key, -3, 1, cancellationToken);
        await Task.WhenAll(first.Stalled.Task, second.Stalled.Task).WaitAsync(cancellationToken).ConfigureAwait(false);
        second.Deliver(AddStep("*2\r\n$-1\r\n:-2\r\n").Response!);
        first.Deliver(AddStep("*2\r\n+OK\r\n:1\r\n").Response!);
        Check.True(Equals(-2L, (await rightAdd.ConfigureAwait(false)).Rows.Single()[0]), "The second caller must read its own increment result.");
        Check.True(Equals(1L, (await leftAdd.ConfigureAwait(false)).Rows.Single()[0]), "The first caller must read its own increment result.");
        Check.Equal(2, concurrent.Opened);
        Check.Equal(0, first.Remaining);
        Check.Equal(0, second.Remaining);
    }

    [Test]
    private static async Task Redis_rejects_invalid_boundaries_and_replies(CancellationToken cancellationToken)
    {
        const string Method = "async fn visit(store: redis.Redis) {\n";
        (string source, DiagnosticCodeInfo code, string hint)[] refused =
        [
            (Method + "    let found = await store.set(\"last\", \"ann\", 1)\n}\n", DiagnosticCodes.ArgumentNameMismatch, "Add 'seconds:'"),
            (Method + "    let found = await store.set(\"last\", 1, seconds: 1)\n}\n", DiagnosticCodes.TypeMismatch, "Text"),
            (Method + "    let found = await store.add(\"visits\", \"one\", seconds: 1)\n}\n", DiagnosticCodes.TypeMismatch, "Int"),
            (Method + "    let found = await store.set(\"last\", \"ann\", seconds: 0)\n}\n", DiagnosticCodes.DatabaseLimitWrong, "at least 1 second"),
            (Method + "    let found = await store.add(\"visits\", 1, seconds: 31_536_001)\n}\n", DiagnosticCodes.DatabaseLimitWrong, "at most 31,536,000 seconds"),
            (Method + "    await store.set(\"last\", \"ann\", seconds: 1)\n}\n", DiagnosticCodes.ResultIgnored, "Result<Nothing, RedisError>"),
            (Method + "    let found = await store.read()\n}\n", DiagnosticCodes.UnknownName, "has no function 'read'"),
            (Method + "    let found = await redis.transaction store {}\n}\n", DiagnosticCodes.UnknownName, "has no block 'transaction'"),
            ("record Saved { store: redis.Redis }\n", DiagnosticCodes.DatabaseMisplaced, "can only be a parameter"),
            ("fn main() { let redis = 1 }\n", DiagnosticCodes.ModuleNameConflict, "already the name of a library"),
            ("use package \"Agni.Sql\"\nasync fn wrong(store: sql.Database) { let found = await store.get(\"key\") }\n",
                DiagnosticCodes.UnknownName, "has no function 'get'"),
        ];
        foreach (var row in refused)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CheckedFile file = Checker.Check(Parser.Parse(new SourceFile("redis.agni", Import + row.source)), null, DatabaseCallKit.Settings);
            Diagnostic? diagnostic = file.AllDiagnostics.FirstOrDefault(d => d.Code == row.code.Code
                && (d.Message.Contains(row.hint, StringComparison.Ordinal) || d.Fixes.Any(f => f.Title == row.hint)));
            Check.True(diagnostic is not null, DiagnosticText.Format(file.AllDiagnostics));
        }

        using (CliKit cli = CliKit.Open("redis-module"))
        {
            string path = await cli.WriteAsync("main.agni", "use redis\n" + Import + "fn main() {}\n", cancellationToken).ConfigureAwait(false);
            await cli.WriteAsync("redis.agni", "fn work() {}\n", cancellationToken).ConfigureAwait(false);
            Agni.Semantics.CheckedProgram files = await ProgramLoader.LoadAsync(path, cancellationToken).ConfigureAwait(false);
            Check.True(files.AllDiagnostics.Any(d => d.Code == DiagnosticCodes.ModuleNameConflict.Code), DiagnosticText.Format(files.AllDiagnostics));
        }

        const string Both = """
            use package "Agni.Sql"
            use package "Agni.Redis"

            async fn read(store: redis.Redis, db: sql.Database) -> Result<Int, redis.RedisError> {
                let sql_handle = db.with_limit(2)
                return await store.add("visits", 1, seconds: 1)
            }
            """;
        CheckedFile mixed = Checker.Check(Parser.Parse(new SourceFile("both.agni", Both)), null, DatabaseCallKit.Settings);
        Check.True(!mixed.HasErrors, DiagnosticText.Format(mixed.AllDiagnostics));

        (string label, string address, string failure)[] addresses =
        [
            ("missing address", "", "NoAddress"),
            ("remote plaintext", "redis://u:p@192.0.2.1:6379", "NotEncrypted"),
            ("plaintext name", "redis://u:p@localhost:6379", "NotEncrypted"),
            ("lookalike name", "redis://u:p@127.0.0.1.example:6379", "NotEncrypted"),
            ("unknown scheme", "http://u:p@127.0.0.1:6379", "NoAddress"),
            ("path", Address + "/0", "NoAddress"),
            ("empty query", Address + "?", "NoAddress"),
            ("empty fragment", Address + "#", "NoAddress"),
            ("bad port", "redis://u:p@127.0.0.1:0", "NoAddress"),
            ("missing port", "redis://u:p@127.0.0.1", "NoAddress"),
            ("scoped address", "redis://u:p@[::1%25lo0]:6379", "NoAddress"),
            ("malformed escape", "redis://u:%A@127.0.0.1:6379", "NoAddress"),
            ("invalid credential UTF-8", "redis://u:%FF@127.0.0.1:6379", "NoAddress"),
        ];
        var unused = new PretendServer();
        foreach (var row in addresses)
        {
            LibraryOpening opening = await RedisStore.OpenAsync(row.address, cancellationToken, unused.ConnectAsync).ConfigureAwait(false);
            Check.Equal(row.failure, opening.FailureKind, row.label);
            Check.DoesNotContain(row.address.Length == 0 ? "u:p" : row.address, opening.FailureMessage);
        }

        LibraryOpening test = await LibraryTests.InTestAsync(
            token => new LibraryStart().Open([], testing: false, token), cancellationToken).ConfigureAwait(false);
        Check.Equal("NotAllowed", test.FailureKind);
        Check.Equal(0, unused.Opened);

        using (RedisStore store = await new PretendServer(new Script([Auth])).OpenAsync(cancellationToken).ConfigureAwait(false))
        {
            (string label, Func<Task<LibraryAnswer>> call)[] inputs =
            [
                ("empty key", () => store.Get("", cancellationToken)),
                ("overlong key bytes", () => store.Get(new string('é', 257), cancellationToken)),
                ("invalid key Unicode", () => store.Get("\ud800", cancellationToken)),
                ("invalid value Unicode", () => store.Set(Key, "\udc00", 1, cancellationToken)),
                ("overlong value bytes", () => store.Set(Key, new string('é', 524289), 1, cancellationToken)),
                ("zero seconds", () => store.Set(Key, Value, 0, cancellationToken)),
                ("too many seconds", () => store.Add(Key, 1, 31536001, cancellationToken)),
                ("unknown function", () => store.Ask("EVAL", new LibraryCommand("", "", [], []), new LibraryValues().AddText(Key), 1)),
                ("missing lifetime", () => store.Ask("set", new LibraryCommand("", "", [], []), new LibraryValues().AddText(Key).AddText(Value), 0)),
            ];
            foreach (var row in inputs)
            {
                Check.Equal("NotAllowed", (await row.call().ConfigureAwait(false)).FailureKind, row.label);
            }

        }

        (string label, byte[] reply, string failure)[] replies =
        [
            ("wrong type", Bytes("+OK\r\n"), "ConnectionLost"),
            ("wrong length", Bytes("$-2\r\n"), "ConnectionLost"),
            ("length overflow", Bytes("$9999999999999999999999\r\n"), "ConnectionLost"),
            ("large bulk", Bytes("$1048577\r\n"), "BadValue"),
            ("endless line", Bytes("$" + new string('1', 513)), "ConnectionLost"),
            ("truncated bulk", Bytes("$2\r\na"), "ConnectionLost"),
            ("malformed framing", Bytes("$1\r\na\rX"), "ConnectionLost"),
            ("invalid UTF-8", [(byte)'$', (byte)'1', 13, 10, 255, 13, 10], "BadValue"),
            ("unsolicited reply", Bytes("$-1\r\n$-1\r\n"), "ConnectionLost"),
            ("server error", Bytes("-ERR private\r\n"), "Refused"),
            ("server still starting", Bytes("-LOADING private\r\n"), "Refused"),
        ];
        foreach (var row in replies)
        {
            var broken = new Script([Auth, new Step(Frame("GET", Key), row.reply, End: row.label == "truncated bulk")]);
            var next = new Script([Auth, Reply(Bulk(Value), "GET", Key)]);
            var server = new PretendServer(broken, next);
            using RedisStore store = await server.OpenAsync(cancellationToken).ConfigureAwait(false);
            LibraryAnswer answer = await store.Get(Key, cancellationToken).ConfigureAwait(false);
            Check.Equal(row.failure, answer.FailureKind, row.label);
            Check.DoesNotContain("private", answer.FailureMessage);
            Check.True(broken.Closed, row.label);
            Check.Equal(Value, (await store.Get(Key, cancellationToken).ConfigureAwait(false)).TextAt(0, 0), row.label);
            Check.Equal(2, server.Opened, row.label);
        }

        foreach (var row in new[]
        {
            (response: "-WRONGPASS private\r\n", failure: "CannotConnect"),
            (response: "-ERR max number of clients reached\r\n", failure: "CannotConnect"),
            (response: "-DENIED private" + new string('x', 1000) + "\r\n", failure: "CannotConnect"),
            (response: "+OK\r\n+OK\r\n", failure: "ConnectionLost"),
            (response: ":1\r\n", failure: "ConnectionLost"),
        })
        {
            var stream = new Script([Reply(row.response, "AUTH", "u", "p")]);
            LibraryOpening opening = await RedisStore.OpenAsync(Address, cancellationToken,
                _ => ValueTask.FromResult<Stream>(stream)).ConfigureAwait(false);
            Check.Equal(row.failure, opening.FailureKind);
            Check.DoesNotContain("private", opening.FailureMessage);
            Check.True(stream.Closed, "A rejected sign-in must close its stream.");
        }

        foreach (var row in new[]
        {
            (address: "redis://u:%C3%A9%40@[::1]:6379", credentials: "é@"),
            (address: "rediss://u:p@example.test:6380", credentials: "p"),
        })
        {
            LibraryOpening opening = await RedisStore.OpenAsync(row.address, cancellationToken, _ =>
                ValueTask.FromResult<Stream>(new Script([Reply("+OK\r\n", "AUTH", "u", row.credentials)]))).ConfigureAwait(false);
            Check.True(!opening.Failed, opening.FailureMessage);
            using var store = (RedisStore)opening.Handle;
        }
    }

    [Test]
    private static async Task Redis_closes_on_timeout_or_cancellation_and_bounds_concurrency(CancellationToken cancellationToken)
    {
        foreach (string mode in new[] { "timeout", "cancel", "pool" })
        {
            int active = mode == "pool" ? RedisStore.PoolSize : 1;
            Script[] held = [.. Enumerable.Range(0, active).Select(_ => new Script([Auth, new Step(Frame("GET", Key), null)]))];
            var server = new PretendServer(held);
            using RedisStore store = await server.OpenAsync(cancellationToken,
                commandLimit: mode == "timeout" ? TimeSpan.FromMilliseconds(300) : TimeSpan.FromSeconds(10),
                waitLimit: TimeSpan.FromMilliseconds(100)).ConfigureAwait(false);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task<LibraryAnswer>[] calls = [.. held.Select(_ =>
                store.Ask("get", new LibraryCommand("", "", [], []), new LibraryValues().AddText(Key), 1, stop.Token))];
            await Task.WhenAll(held.Select(static stream => stream.Stalled.Task)).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (mode == "timeout")
            {
                Check.Equal("TimeLimit", (await calls[0].ConfigureAwait(false)).FailureKind);
            }
            else
            {
                if (mode == "pool")
                {
                    Check.Equal("Blocked", (await store.Get(Key, cancellationToken).ConfigureAwait(false)).FailureKind);
                }

                await stop.CancelAsync().ConfigureAwait(false);
                await CheckCanceledAsync(Task.WhenAll(calls)).ConfigureAwait(false);
            }

            Check.Equal(active, server.Opened, mode);
            Check.True(held.All(static stream => stream.Closed), mode);
        }

        WeakReference forgotten = await ForgetAsync(cancellationToken).ConfigureAwait(false);
        for (int i = 0; i < 40 && forgotten.IsAlive; i++)
        {
            await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Check.True(!forgotten.IsAlive, "a store that nobody uses leaves the memory after its connections close");

        foreach (string mode in new[] { "late byte", "idle EOF", "idle expiry" })
        {
            var old = new Script([Auth, Reply(Bulk("first"), "GET", Key)]);
            var next = new Script([Auth, Reply(Bulk("second"), "GET", Key)]);
            var server = new PretendServer(old, next);
            using RedisStore store = await server.OpenAsync(cancellationToken,
                idleLimit: mode == "idle expiry" ? TimeSpan.FromMilliseconds(400) : null).ConfigureAwait(false);
            Check.Equal("first", (await store.Get(Key, cancellationToken).ConfigureAwait(false)).TextAt(0, 0), mode);
            if (mode == "idle expiry")
            {
                await old.Disconnected.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
            }
            else
            {
                old.Deliver(mode == "late byte" ? Bytes(Bulk("unexpected")) : [], end: true);
                await old.Delivered.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            Check.Equal("second", (await store.Get(Key, cancellationToken).ConfigureAwait(false)).TextAt(0, 0), mode);
            Check.Equal(2, server.Opened, mode);
            Check.True(old.Closed, mode);
        }

        await CheckLocalPortAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<WeakReference> ForgetAsync(CancellationToken cancellationToken)
    {
        var used = new Script([Auth, Reply(Bulk("first"), "GET", Key)]);
        RedisStore store = await new PretendServer(used).OpenAsync(cancellationToken, idleLimit: TimeSpan.FromMilliseconds(100)).ConfigureAwait(false);
        Check.Equal("first", (await store.Get(Key, cancellationToken).ConfigureAwait(false)).TextAt(0, 0));
        await used.Disconnected.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
        return new WeakReference(store);
    }

    private static async Task CheckLocalPortAsync(CancellationToken cancellationToken)
    {
        foreach (string row in new[] { "RESP2", "untrusted TLS" })
        {
            bool tls = row == "untrusted TLS";
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            string address = (tls ? "rediss" : "redis") + "://u:p@127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);
            Task server = tls ? ServeUntrustedTlsAsync(listener, cancellationToken) : ServeAsync(listener, cancellationToken);
            LibraryOpening opening = await RedisStore.OpenAsync(address, cancellationToken).ConfigureAwait(false);
            if (tls)
            {
                Check.Equal("NotEncrypted", opening.FailureKind, row);
                Check.Contains("belongs to another host name", opening.FailureMessage);
            }
            else
            {
                Check.True(!opening.Failed, opening.FailureMessage);
                using var store = (RedisStore)opening.Handle;
                Check.Equal(Value, (await store.Get(Key, cancellationToken).ConfigureAwait(false)).TextAt(0, 0), row);
                Check.True(Equals(1L, (await store.Add(Key, 1, 1, cancellationToken).ConfigureAwait(false)).Rows.Single()[0]), row);
                Check.Equal(Value, (await store.Get(Key, cancellationToken).ConfigureAwait(false)).TextAt(0, 0), row);
            }

            await server.ConfigureAwait(false);
        }
    }

    private static async Task ServeAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        using TcpClient client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
        await using NetworkStream stream = client.GetStream();
        Step[] session = [Auth, Reply(Bulk(Value), "GET", Key), Multi, AddStep("*2\r\n+OK\r\n:1\r\n"), Reply(Bulk(Value), "GET", Key)];
        foreach (Step step in session)
        {
            var received = new byte[step.Request.Length];
            await stream.ReadExactlyAsync(received, cancellationToken).ConfigureAwait(false);
            Check.True(received.AsSpan().SequenceEqual(step.Request), "The local server received an unexpected frame.");
            await stream.WriteAsync(step.Response, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task ServeUntrustedTlsAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        using var key = System.Security.Cryptography.RSA.Create(2048);
        var request = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=localhost", key,
            System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(5));
        using var certificate = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12(
            created.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pfx), null);
        using TcpClient client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
        await using var secure = new System.Net.Security.SslStream(client.GetStream());
        try
        {
            await secure.AuthenticateAsServerAsync(new System.Net.Security.SslServerAuthenticationOptions
            {
                ServerCertificate = certificate,
            }, cancellationToken).ConfigureAwait(false);
            var message = new byte[1];
            Check.Equal(0, await secure.ReadAsync(message, cancellationToken).ConfigureAwait(false), "Unauthenticated TLS must never receive credentials.");
        }
        catch (System.Security.Authentication.AuthenticationException)
        {
        }
        catch (IOException)
        {
        }
    }

    private static Task<LibraryAnswer> CallAsync(RedisStore store, string operation, CancellationToken cancellationToken) =>
        operation switch
        {
            "get" => store.Get(Key, cancellationToken),
            "set" => store.Set(Key, Value, 31536000, cancellationToken),
            "add" => store.Add(Key, 1, 1, cancellationToken),
            "remove" => store.Remove(Key, cancellationToken),
            _ => throw new InvalidOperationException("Unexpected test operation."),
        };

    private static async Task CheckCanceledAsync(Task pending)
    {
        try
        {
            await pending.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        throw new CheckFailedException("The canceled Redis calls completed without cancellation.");
    }

    private static Step AddStep(string response, string queued = "+QUEUED\r\n+QUEUED\r\n",
        string increment = "1", string key = Key, string seconds = "1") =>
        new([.. Frame("SET", key, "0", "EX", seconds, "NX"),
            .. Frame("INCRBY", key, increment), .. Frame("EXEC")], Bytes(queued + response));

    private static Step Reply(string response, params string[] request) => new(Frame(request), Bytes(response));

    private static byte[] Frame(params string[] parts) => Bytes(
        FormattableString.Invariant($"*{parts.Length}\r\n") + string.Concat(parts.Select(Bulk)));

    private static string Bulk(string text) => FormattableString.Invariant($"${Encoding.UTF8.GetByteCount(text)}\r\n{text}\r\n");

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private sealed record Step(byte[] Request, byte[]? Response, bool End = false);

    private sealed class PretendServer(params Script[] sessions)
    {
        private int _opened;

        internal int Opened => Volatile.Read(ref _opened);

        internal async Task<RedisStore> OpenAsync(CancellationToken cancellationToken, TimeSpan? commandLimit = null, TimeSpan? waitLimit = null,
            TimeSpan? idleLimit = null)
        {
            LibraryOpening opening = await RedisStore.OpenAsync(Address, cancellationToken, ConnectAsync, commandLimit, waitLimit, idleLimit).ConfigureAwait(false);
            Check.True(!opening.Failed, opening.FailureMessage);
            return (RedisStore)opening.Handle;
        }

        internal ValueTask<Stream> ConnectAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int session = Interlocked.Increment(ref _opened);
            Check.True(session <= sessions.Length, "Redis opened an unexpected connection.");
            return ValueTask.FromResult<Stream>(sessions[session - 1]);
        }
    }

    private sealed class Script(Step[] steps, int chunkSize = int.MaxValue) : Stream
    {
        private readonly Queue<Step> _steps = new(steps);
        private readonly System.Threading.Lock _gate = new();
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private byte[]? _response = [];
        private int _position;
        private bool _end;
        private bool _delivered;
        private TaskCompletionSource _available = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource Stalled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource Delivered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task Disconnected => _closed.Task;

        internal bool Closed => Disconnected.IsCompleted;

        internal int Remaining => _steps.Count;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            while (true)
            {
                Task available;
                bool stalled;
                lock (_gate)
                {
                    if (Closed)
                    {
                        return 0;
                    }

                    if (_response is not null && (_position != _response.Length || _end))
                    {
                        int count = Math.Min(Math.Min(buffer.Length, chunkSize), _response.Length - _position);
                        _response.AsMemory(_position, count).CopyTo(buffer);
                        _position += count;
                        if (_delivered)
                        {
                            Delivered.TrySetResult();
                        }

                        return count;
                    }

                    available = _available.Task;
                    stalled = _response is null;
                    if (stalled)
                    {
                        Stalled.TrySetResult();
                    }
                }

                if (stalled)
                {
                    await available.ConfigureAwait(false);
                }
                else
                {
                    await available.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }

        internal void Deliver(byte[] reply, bool end = false)
        {
            lock (_gate)
            {
                _response = reply;
                _position = 0;
                _end = end;
                _delivered = true;
                TaskCompletionSource waiter = _available;
                _available = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                waiter.TrySetResult();
            }
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                Check.True(!Closed, "Redis wrote to a closed connection.");
                Check.True(_steps.TryDequeue(out Step? step) && buffer.Span.SequenceEqual(step.Request),
                    "Redis sent an unexpected command or framing.");
                _available = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _response = step!.Response;
                _position = 0;
                _end = step.End;
                _delivered = false;
            }

            return ValueTask.CompletedTask;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                lock (_gate)
                {
                    _closed.TrySetResult();
                    _available.TrySetResult();
                }
            }

            base.Dispose(disposing);
        }

        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
