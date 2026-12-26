using System.Reflection;

namespace Agni.Web.Access;

internal static class PuzzleScript
{
    public const string Address = "/account/puzzle.js";

    public const string ContentType = "text/javascript; charset=utf-8";

    private const string Resource = "Agni.Web.Access.puzzle.js";

    public static string Text { get; } = Read();

    private static string Read()
    {
        using Stream content = Assembly.GetExecutingAssembly().GetManifestResourceStream(Resource)
            ?? throw new InvalidOperationException("The sign-in script is missing from the framework.");
        using var reader = new StreamReader(content);
        return reader.ReadToEnd();
    }
}
