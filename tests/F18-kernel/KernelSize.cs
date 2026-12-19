namespace Agni.Tests.Kernel;

internal static class KernelSize
{
    public const int Target = 2_500;

    public const int HardCap = 5_000;

    public static async Task<int> CountLinesAsync(string folder, CancellationToken cancellationToken)
    {
        int total = 0;
        foreach (string file in Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories))
        {
            if (IsBuildOutput(folder, file))
            {
                continue;
            }

            string text = await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false);
            total += PhysicalLines(text);
        }

        return total;
    }

    public static bool WithinCap(int lines) => lines <= HardCap;

    public static int PhysicalLines(string text)
    {
        if (text.Length == 0)
        {
            return 0;
        }

        int lines = text.Count(static c => c == '\n');
        return text[^1] == '\n' ? lines : lines + 1;
    }

    private static bool IsBuildOutput(string folder, string file)
    {
        string relative = Path.GetRelativePath(folder, file).Replace('\\', '/');
        return relative.Split('/').Any(static part => part is "bin" or "obj");
    }
}
