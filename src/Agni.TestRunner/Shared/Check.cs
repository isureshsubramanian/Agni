namespace Agni.TestRunner;

public sealed class CheckFailedException : Exception
{
    public CheckFailedException()
    {
    }

    public CheckFailedException(string message)
        : base(message)
    {
    }

    public CheckFailedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed class TestSkippedException : Exception
{
    public TestSkippedException()
    {
    }

    public TestSkippedException(string message)
        : base(message)
    {
    }

    public TestSkippedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public static class Check
{
    public static void True(bool condition, string because)
    {
        if (!condition)
        {
            throw new CheckFailedException(because);
        }
    }

    public static void Equal<T>(T expected, T actual, string? what = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            string prefix = what is null ? string.Empty : what + ": ";
            throw new CheckFailedException($"{prefix}expected <{expected}> but was <{actual}>");
        }
    }

    public static void SameItems<T>(IEnumerable<T> expected, IEnumerable<T> actual, string? what = null)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);
        string expectedText = string.Join(", ", expected);
        string actualText = string.Join(", ", actual);
        if (!string.Equals(expectedText, actualText, StringComparison.Ordinal))
        {
            string prefix = what is null ? string.Empty : what + ": ";
            throw new CheckFailedException($"{prefix}expected [{expectedText}] but was [{actualText}]");
        }
    }

    public static void Contains(string expectedPart, string actual)
    {
        ArgumentNullException.ThrowIfNull(expectedPart);
        ArgumentNullException.ThrowIfNull(actual);
        if (!actual.Contains(expectedPart, StringComparison.Ordinal))
        {
            throw new CheckFailedException($"expected to find <{expectedPart}> in:{Environment.NewLine}{actual}");
        }
    }

    public static void DoesNotContain(string unexpectedPart, string actual)
    {
        ArgumentNullException.ThrowIfNull(unexpectedPart);
        ArgumentNullException.ThrowIfNull(actual);
        if (actual.Contains(unexpectedPart, StringComparison.Ordinal))
        {
            throw new CheckFailedException($"expected not to find <{unexpectedPart}> in:{Environment.NewLine}{actual}");
        }
    }

    public static void Fail(string message) => throw new CheckFailedException(message);

    public static void Skip(string reason) => throw new TestSkippedException(reason);
}
