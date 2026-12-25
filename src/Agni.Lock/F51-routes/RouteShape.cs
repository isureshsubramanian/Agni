namespace Agni.Lock;

internal static class RouteShape
{
    private static readonly string[] Methods = ["GET", "POST", "PUT", "DELETE"];

    public static bool IsValid(string shape)
    {
        int space = shape.IndexOf(' ', StringComparison.Ordinal);
        if (space <= 0 || !Methods.Contains(shape[..space], StringComparer.Ordinal))
        {
            return false;
        }

        string address = shape[(space + 1)..];
        if (address == "/")
        {
            return true;
        }

        return address.Length > 1 && address[0] == '/' && address[1..].Split('/').All(IsPiece);
    }

    private static bool IsPiece(string piece) =>
        piece == "{}"
        || (piece.Length > 0 && piece is not ("." or "..")
            && piece.All(static c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_' or '.' or '~'));
}
