namespace Agni.Syntax;

public static class RouteWords
{
    public const string Get = "get";

    public const string Post = "post";

    public const string Put = "put";

    public const string Delete = "delete";

    public const string Access = "access";

    public const string Needs = "needs";

    public const string Public = "public";

    public const string SignedIn = "signed_in";

    public const string Key = "key";

    public const string Form = "form";

    public const string Header = "header";

    public static IReadOnlyList<string> Methods { get; } = [Get, Post, Put, Delete];

    public static bool IsMethod(string word) => Methods.Contains(word, StringComparer.Ordinal);
}
