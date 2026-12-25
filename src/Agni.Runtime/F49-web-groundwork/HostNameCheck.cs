namespace Agni.Runtime;

internal static class HostNameCheck
{
    private const int LongestName = 253;

    private const int LongestLabel = 63;

    public static string? Problem(string host)
    {
        if (host.Length == 0)
        {
            return "the name of the host is missing";
        }

        if (host.Length > LongestName)
        {
            return "the name of the host is longer than 253 characters";
        }

        string[] labels = host.Split('.');
        if (labels.Length < 2)
        {
            return "the name of the host has no dot, as in example.com";
        }

        foreach (string label in labels)
        {
            if (LabelProblem(label) is { } problem)
            {
                return problem;
            }
        }

        if (!char.IsAsciiLetter(labels[^1][0]))
        {
            return "the name of the host ends in a number, which browsers read as a numeric address";
        }

        return null;
    }

    private static string? LabelProblem(string label)
    {
        if (label.Length == 0)
        {
            return "the name of the host has an empty part between dots";
        }

        if (label.Length > LongestLabel)
        {
            return "a part of the name of the host is longer than 63 characters";
        }

        if (label[0] == '-' || label[^1] == '-')
        {
            return "a part of the name of the host starts or ends with '-'";
        }

        foreach (char letter in label)
        {
            if (!char.IsAsciiLetterOrDigit(letter) && letter != '-')
            {
                return "the name of the host holds '" + letter + "'; only letters a to z, digits, '-' and '.' are used";
            }
        }

        return null;
    }
}
