using System.Diagnostics;

namespace Agni.Web.Tests.Server;

internal sealed class ShopRoutes
{
    public static readonly ValueShape Quantity = new(ValueKind.WholeNumber, 1, 1000);

    public static readonly ValueShape Order = new(ValueKind.WholeNumber, Record: new Dictionary<string, ValueShape>
    {
        ["item_id"] = new(ValueKind.WholeNumber, 1),
        ["quantity"] = Quantity,
        ["deliver_on"] = new(ValueKind.Date),
        ["note"] = new(ValueKind.Text, 0, 20, Optional: true),
    });

    private static readonly AccessRule s_anyone = new(Public: true);
    private static readonly AccessRule s_signedIn = new(SignedIn: true);
    private static readonly AccessRule s_staff = new(Roles: ["Staff"]);

    private readonly List<WebRoute> _routes = [];
    private readonly List<Func<WebRequestCall, Task<object?>>> _handlers = [];

    public ShopRoutes(ShopState state)
    {
        Add("GET", "/items", s_anyone, Says("ok"));
        Add("GET", "/items/{id}", s_anyone, call => Say("id " + call.Input(0)), [Path("id", new(ValueKind.WholeNumber, 1, 1000))]);
        Add("GET", "/items/new", s_anyone, Says("fixed word"));
        Add("GET", "/", s_anyone, Says("SECOND"));
        Add("GET", "/find?n={n}&word={word}&day={day}&at={at}&mail={mail}", s_anyone, call => Say(call.Input(0) + "|" + call.Input(1) + "|" + call.Input(2)),
        [
            Query("n", Quantity),
            Query("word", new(ValueKind.Text, 0, 20, true)),
            Query("day", new(ValueKind.Date, Optional: true)),
            Query("at", new(ValueKind.Moment, Optional: true)),
            Query("mail", new(ValueKind.Email, Optional: true)),
        ]);
        Add("GET", "/head", s_anyone, call => Say(call.Input(0) + string.Empty), [new("X-Count", InputPlace.Header, Quantity)]);
        Add("GET", "/echo?t={t}", s_anyone, call => Say((string)call.Input(0)!), [Query("t", new(ValueKind.Text, 0, 200))]);
        Add("POST", "/orders", s_anyone, _ => Task.FromResult<object?>(new WebAnswer(201, new { id = 5 }, At: "/orders/5")), [Body(Order)], BodyKind.Json);
        Add("POST", "/lines", s_anyone, Says("ok"), [Body(new(ValueKind.WholeNumber, Record: new Dictionary<string, ValueShape> { ["lines"] = new(ValueKind.WholeNumber, ListOf: Quantity) }))], BodyKind.Json);
        Add("POST", "/deep", s_anyone, Says("ok"), [Body(new(ValueKind.WholeNumber, ListOf: new(ValueKind.WholeNumber)))], BodyKind.Json);
        Add("POST", "/form", s_anyone, Says("form"), [Body(new(ValueKind.WholeNumber, Record: new Dictionary<string, ValueShape>
        {
            ["email"] = new(ValueKind.Email, Personal: true),
            ["message"] = new(ValueKind.Text, 1, 200, Personal: true),
        }))], BodyKind.Form);
        Add("POST", "/upload", s_anyone, call => Say(((byte[])call.Input(0)!).Length + string.Empty), [Body(new(ValueKind.Text))], BodyKind.Upload);
        Add("POST", "/upload-big", s_anyone, call => Say(((byte[])call.Input(0)!).Length + string.Empty), [Body(new(ValueKind.Text))], BodyKind.Upload, limits: new(3_000_000));
        Add("POST", "/upload-file", s_anyone, call =>
        {
            state.LastUpload = (string)call.Input(0)!;
            return Say(File.ReadAllText(state.LastUpload));
        }, [Body(new(ValueKind.Text))], BodyKind.File);
        Add("POST", "/upload-blocked", s_anyone, call =>
        {
            state.BlockUpload((string)call.Input(0)!);
            return Say("ok");
        }, [Body(new(ValueKind.Text))], BodyKind.File);
        Add("POST", "/upload-1s", s_anyone, call => Say(((byte[])call.Input(0)!).Length + string.Empty), [Body(new(ValueKind.Text))], BodyKind.Upload, limits: new(Seconds: 1));
        Add("POST", "/sign-in", s_anyone, Says("ok"), limits: new(PerMinute: 5));
        Add("POST", "/say", s_anyone, call => Say((string)((IReadOnlyDictionary<string, object?>)call.Input(0)!)["message"]!), [Body(new(ValueKind.Text, Record: new Dictionary<string, ValueShape> { ["message"] = new(ValueKind.Text, 0, 200) }))], BodyKind.Form);
        Add("GET", "/status/{code}", s_anyone, call => Task.FromResult<object?>(new WebAnswer((int)(long)call.Input(0)!, Text: "body")), [Path("code", new(ValueKind.WholeNumber))]);
        Add("GET", "/failure/{code}", s_anyone, call => throw new WebFailureException((int)(long)call.Input(0)!, "odd", "odd"), [Path("code", new(ValueKind.WholeNumber))]);
        Add("GET", "/me", s_signedIn, call => Say(call.Person!.User));
        Add("POST", "/me", s_signedIn, Says("ok"));
        Add("GET", "/staff", s_staff, Says("ok"));
        Add("PUT", "/stock", new(Roles: ["Staff"], Keys: ["Feed"]), Says("ok"));
        Add("POST", "/fresh", s_signedIn, Says("ok"), fresh: true);
        Add("POST", "/device", s_signedIn, Says("ok"), device: true);
        Add("POST", "/private-upload", s_signedIn, Says("ok"), [Body(new(ValueKind.Text))], BodyKind.Upload, limits: new(3_000_000));
        Add("GET", "/fail/{what}", s_anyone, Fail, [Path("what", new(ValueKind.Text, 0, 20))]);
        Add("GET", "/hold", s_anyone, async call =>
        {
            await state.Hold.Task.WaitAsync(call.Stopping).ConfigureAwait(false);
            return "ok";
        });
        Add("GET", "/wait", s_anyone, async call =>
        {
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, call.Stopping).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                state.CountStopped();
                throw;
            }

            return "ok";
        }, limits: new(Seconds: 1));
        Add("GET", "/calc", s_anyone, call =>
        {
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < 15_000)
            {
                call.Stopping.ThrowIfCancellationRequested();
            }

            return Say("ok");
        }, limits: new(Seconds: 1));
        Add("GET", "/keeper", s_anyone, async call =>
        {
            await state.Keeper.WaitAsync(call.Stopping).ConfigureAwait(false);
            try
            {
                state.CountKeeper();
                await Task.Delay(2, call.Stopping).ConfigureAwait(false);
            }
            finally
            {
                state.Keeper.Release();
            }

            return "ok";
        }, limits: new(PerMinute: 3000));
        Add("GET", "/keeper-1s", s_anyone, async call =>
        {
            await state.Keeper.WaitAsync(call.Stopping).ConfigureAwait(false);
            state.Keeper.Release();
            return "ok";
        }, limits: new(Seconds: 1));
        Add("GET", "/half", s_anyone, _ => Task.FromResult<object?>(new WebAnswer(200, Stream: static async (stream, stop) =>
        {
            await stream.WriteAsync(new byte[100_000], stop).ConfigureAwait(false);
            await stream.FlushAsync(stop).ConfigureAwait(false);
            throw new InvalidOperationException("while sending");
        })));
        Add("GET", "/big", s_anyone, _ => Task.FromResult<object?>(new WebAnswer(200, Stream: static async (stream, stop) =>
        {
            byte[] part = new byte[65536];
            for (int at = 0; at < 1600; at++)
            {
                await stream.WriteAsync(part, stop).ConfigureAwait(false);
            }
        }, Name: "a\r\nX: 1\"é.txt")));
        Add("POST", "/leave", s_anyone, _ => Task.FromResult<object?>(new WebAnswer(200, RedirectTo: "/thanks")));
        Add("GET", "/outside", s_anyone, _ => Task.FromResult<object?>(new WebAnswer(200, RedirectTo: "//evil.example/")));
        Add("GET", "/bad-stop", s_anyone, static async call =>
        {
            call.Stopping.Register(static () => throw new InvalidOperationException("while stopping"));
            await Task.Delay(Timeout.InfiniteTimeSpan, call.Stopping).ConfigureAwait(false);
            return "ok";
        }, limits: new(Seconds: 1));
        Add("GET", "/deaf", s_anyone, _ => Task.FromResult<object?>(new WebAnswer(200, Stream: static async (stream, _) =>
        {
            for (int at = 0; at < 1600; at++)
            {
                await stream.WriteAsync(new byte[65536], CancellationToken.None).ConfigureAwait(false);
            }
        })), limits: new(Seconds: 1));
        Add("GET", "/who", s_anyone, call => Say(call.Person?.User ?? "nobody"));
    }

    public IReadOnlyList<WebRoute> Routes => _routes;

    public async Task Answer(long route, Agni.Runtime.WebCall call)
    {
        var request = (WebRequestCall)call;
        object? answer = await _handlers[(int)route](request).ConfigureAwait(false);
        request.Give(answer);
    }

    public static RouteInput Path(string name, ValueShape shape) => new(name, InputPlace.Path, shape);

    public static RouteInput Query(string name, ValueShape shape) => new(name, InputPlace.Query, shape);

    public static RouteInput Body(ValueShape shape) => new("body", InputPlace.Body, shape);

    private static Task<object?> Fail(WebRequestCall call)
    {
        string what = (string)call.Input(0)!;
        long zero = what.Length - what.Length;
        return what switch
        {
            "none" => throw new WebFailureException(404, "item-not-found", "There is no such item"),
            "sold" => throw new WebFailureException(409, "sold-out", "Not enough pieces are left"),
            "db" => throw new WebFailureException(500, "storage-failed", "The shop could not save or read", new InvalidOperationException("select secret_table failed at 10.0.0.5")),
            "call" => throw new WebFailureException(502, "rates-failed", "The exchange rate is not available", new TimeoutException("rates.example.com timed out")),
            "file" => throw new WebFailureException(400, "bad-photo", "The photo was not accepted", new IOException("/srv/files/x: not a picture")),
            "divide" => Say((1 / zero).ToString(System.Globalization.CultureInfo.InvariantCulture)),
            "list" => Say(Pick(new int[1], (int)zero + 5).ToString(System.Globalization.CultureInfo.InvariantCulture)),
            "dotnet" => Say(long.Parse("secret text", System.Globalization.CultureInfo.InvariantCulture) + string.Empty),
            _ => Say("ok"),
        };
    }

    private static int Pick(int[] items, int at) => items[at];

    private static Func<WebRequestCall, Task<object?>> Says(string text) => _ => Say(text);

    private static Task<object?> Say(string text) => Task.FromResult<object?>(text);

    private void Add(string method, string address, AccessRule access, Func<WebRequestCall, Task<object?>> handler, RouteInput[]? inputs = null, BodyKind body = BodyKind.None, bool fresh = false, bool device = false, RouteLimits? limits = null)
    {
        _routes.Add(new WebRoute(_routes.Count, method, address, access, inputs, body, fresh, device, limits));
        _handlers.Add(handler);
    }
}
