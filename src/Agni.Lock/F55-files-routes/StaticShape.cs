namespace Agni.Lock;

internal static class StaticShape
{
    public static bool IsValid(string address) =>
        address == "/"
        || (address.Length > 1 && address[0] == '/' && address[1..].Split('/').All(static piece =>
            piece.Length > 0 && piece is not ("." or "..") && piece.All(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '~')));
}
