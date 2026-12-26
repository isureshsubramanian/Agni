using System.Reflection;
using Agni.Cli;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Runtime;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;

namespace Agni.Web.Tests.Routes;

using WebRoute = Agni.Runtime.WebRoute;

internal static class RouteCode
{
    public const string PlainKinds = """
        pub type ItemId = Int where value >= 1 and value <= 1000

        pub record Item {
            name: Text
        }

        pub record Note {
            text: Text
        }

        pub record Basket {
            lines: List<Int>
        }

        choice Role {
            Manager
            Staff
            Boss(level: Int)
        }

        choice Feed {
            StockFeed
        }

        choice Team {
            Packers
        }

        choice Sort {
            Newest
            Cheapest
        }


        """;

    public static TargetProfile Web => TargetProfiles.Default.WithWeb();

    public static string Root => ProcessRun.DotnetRoot() ?? throw new CheckFailedException("The .NET folder of this machine was not found.");

    public static string Sample(string name)
    {
        using Stream stream = typeof(RouteCode).Assembly.GetManifestResourceStream("F51/" + name + ".agni")
            ?? throw new CheckFailedException("The sample " + name + ".agni is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static string Intent { get; } = new string('/', 2) + " Does a thing.\n";

    public static string Accounts { get; } = "accounts access Manager sign_up invited\n\nchoice MailError {\n    Down status 503 \"Not sent\"\n}\n\n"
        + new string('/', 2) + " Sends the account messages.\non account_message\nasync fn send_account_message(message: AccountMessage) -> Result<Nothing, MailError> {\n    return Ok()\n}\n\n";

    public static string Kinds { get; } = PlainKinds + Accounts;

    public static string Part(string sample, string name)
    {
        string mark = new string('/', 2) + " === ";
        string part = Sample(sample).Split(mark).SingleOrDefault(p => p.StartsWith(name + "\n", StringComparison.Ordinal))
            ?? throw new CheckFailedException("The sample " + sample + ".agni has no part " + name + ".");
        return part[(name.Length + 1)..];
    }

    public static Task<CheckedFile> CheckAsync(string source, CancellationToken cancellationToken, bool web = true) =>
        ForeignCheck.CheckAsync(Parser.Parse(new SourceFile("shop.agni", source)), web ? Web : TargetProfiles.Default, Root, cancellationToken);

    public static string[] Errors(IEnumerable<Diagnostic> diagnostics) =>
        [.. diagnostics.Where(static d => d.Severity == Severity.Error).Select(static d => d.Code)];

    public static string Shown(IEnumerable<Diagnostic> diagnostics) => DiagnosticText.Format([.. diagnostics]);

    public static string Folder(string name)
    {
        string root = FeatureMap.FindRepositoryRoot(AppContext.BaseDirectory)!;
        return Directory.CreateDirectory(Path.Combine(root, "artifacts", "web-route-tests", name + "-" + Guid.NewGuid().ToString("N"))).FullName;
    }

    public static async Task<Agni.Semantics.CheckedProgram> LoadAsync(string folder, IReadOnlyDictionary<string, string> files, CancellationToken cancellationToken, bool web = true,
        string entryName = "main.agni")
    {
        foreach ((string name, string text) in files)
        {
            await File.WriteAllTextAsync(Path.Combine(folder, name), text, cancellationToken).ConfigureAwait(false);
        }

        string entry = Path.Combine(folder, entryName);
        return await AgniCompiler.LoadProgramAsync(new SourceFile(entry, files[entryName]), web ? Web : TargetProfiles.Default, Root, cancellationToken)
            .ConfigureAwait(false);
    }

    public static async Task<CoreProgram> LowerAsync(string source, CancellationToken cancellationToken)
    {
        CheckedFile file = await CheckAsync(source, cancellationToken).ConfigureAwait(false);
        Check.True(!file.HasErrors, Shown(file.AllDiagnostics));
        return CoreLowering.Lower(file);
    }

    public static async Task<Compiled> CompileAsync(string name, string source, CancellationToken cancellationToken)
    {
        string folder = Folder(name);
        CompileResult result = await AgniCompiler.CompileAsync(source, Path.Combine(folder, name + ".agni"), Path.Combine(folder, "bin"), Web,
            new CompileOptions { RuntimeLibraryPath = typeof(CheckedInt).Assembly.Location }, Root, cancellationToken).ConfigureAwait(false);
        Check.True(result.Succeeded, Shown(result.Diagnostics) + string.Join("\n", result.Problems));
        return new Compiled(folder, Assembly.LoadFrom(result.Files!.ProgramPath));
    }

    public static Task<ProcessResult> CliAsync(string folder, IReadOnlyList<string> arguments, CancellationToken cancellationToken) =>
        ProcessRun.RunAsync(ProcessRun.DotnetPath(), [typeof(ProjectFileReader).Assembly.Location, .. arguments], folder,
            new Dictionary<string, string?> { ["TMPDIR"] = folder, ["TEMP"] = folder, ["TMP"] = folder, ["AGNI_MODEL_A"] = string.Empty, ["AGNI_MODEL_B"] = string.Empty },
            cancellationToken);

    public static void Refused<TException>(Action action, string what)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        throw new CheckFailedException("expected " + typeof(TException).Name + " for " + what);
    }

    public static WebRoute Route(int number, string method, string address, params WebInput[] inputs) =>
        new(number, method, Pieces(address), inputs, [new WebAccess(WebAccessKind.Public, string.Empty, string.Empty)], false, false, WebLimits.Default,
            "route_" + number.ToString(System.Globalization.CultureInfo.InvariantCulture), new Agni.Runtime.SourceLocation("shop.agni", number + 1, 1));

    public static WebPiece[] Pieces(string address) =>
        address == "/" ? [] : [.. address[1..].Split('/').Select(static piece => piece.StartsWith('{') ? new WebPiece(piece[1..^1], IsValue: true) : new WebPiece(piece, IsValue: false))];
}
