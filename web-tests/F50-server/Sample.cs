using Agni.TestRunner;

namespace Agni.Web.Tests.Server;

internal static class Sample
{
    public static string Read(string name)
    {
        using Stream stream = typeof(Sample).Assembly.GetManifestResourceStream("F50/" + name + ".agni")
            ?? throw new CheckFailedException("The sample " + name + ".agni is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }
}
