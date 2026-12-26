using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Agni.Web.Tests.Access;

internal static class PuzzleSolver
{
    internal static string Solve(string text, int bits, int parts) =>
        string.Join('-', Enumerable.Range(0, parts).Select(part => Part(text, part, bits)));

    private static string Part(string text, int part, int bits)
    {
        for (long number = 0; ; number++)
        {
            string tried = number.ToString(CultureInfo.InvariantCulture);
            byte[] hash = SHA256.HashData(Encoding.ASCII.GetBytes(text + "." + part.ToString(CultureInfo.InvariantCulture) + "." + tried));
            string start = string.Concat(hash.Take(4).Select(static value => value.ToString("B8", CultureInfo.InvariantCulture)));
            if (start.StartsWith(new string('0', bits), StringComparison.Ordinal))
                return tried;
        }
    }
}
