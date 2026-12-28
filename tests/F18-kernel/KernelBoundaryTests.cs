using System.Xml.Linq;
using Agni.Tests.Foundation;
using Agni.TestRunner;

namespace Agni.Tests.Kernel;

internal static class KernelBoundaryTests
{
    private static readonly string[] ReferenceKinds = ["ProjectReference", "PackageReference", "Reference", "COMReference", "FrameworkReference", "Analyzer"];

    private static readonly string[] FileKinds = ["Compile", "None", "Content", "EmbeddedResource", "AdditionalFiles"];

    private static string KernelFolder => Path.Combine(Repo.Root, "src", "Agni.Kernel");

    private static string SecondFolder => Path.Combine(Repo.Root, "src", "Agni.Kernel.Second");

    private static string KernelProject => Path.Combine(KernelFolder, "Agni.Kernel.csproj");

    private static string SecondProject => Path.Combine(SecondFolder, "Agni.Kernel.Second.csproj");

    [Test(Smoke = true)]
    private static async Task Kernel_stays_within_its_hard_size_cap(CancellationToken cancellationToken)
    {
        int lines = await KernelSize.CountLinesAsync(KernelFolder, cancellationToken).ConfigureAwait(false);
        Check.True(
            KernelSize.WithinCap(lines),
            $"the kernel has {lines} lines of C#; the hard cap is {KernelSize.HardCap} and the target {KernelSize.Target} (D-29)");
    }

    [Test]
    private static async Task Size_count_includes_every_physical_line_of_every_cs_file(CancellationToken cancellationToken)
    {
        string root = Repo.NewTempFolder("kernel-size");
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "Inner"));
            Directory.CreateDirectory(Path.Combine(root, "bin"));
            Directory.CreateDirectory(Path.Combine(root, "obj"));
            await File.WriteAllTextAsync(Path.Combine(root, "A.cs"), "class A\n\n{\n}\n", cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(root, "B.cs"), "class B { }", cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(root, "Inner", "C.cs"), "class C\r\n{ }\r\n", cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(root, "Empty.cs"), string.Empty, cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(root, "bin", "Out.cs"), "x\ny\n", cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(root, "obj", "Gen.cs"), "x\ny\n", cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(root, "Notes.txt"), "x\ny\n", cancellationToken).ConfigureAwait(false);

            int lines = await KernelSize.CountLinesAsync(root, cancellationToken).ConfigureAwait(false);
            Check.Equal(7, lines, "4 + 1 + 2 + 0 lines; build output and non-C# files are not counted");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    private static async Task Size_check_refuses_a_kernel_one_line_over_the_cap(CancellationToken cancellationToken)
    {
        string root = Repo.NewTempFolder("kernel-oversize");
        try
        {
            string body = string.Concat(Enumerable.Repeat("x\n", KernelSize.HardCap));
            await File.WriteAllTextAsync(Path.Combine(root, "AtCap.cs"), body, cancellationToken).ConfigureAwait(false);
            int atCap = await KernelSize.CountLinesAsync(root, cancellationToken).ConfigureAwait(false);
            Check.True(KernelSize.WithinCap(atCap), $"{atCap} lines is exactly the cap and is allowed");

            await File.WriteAllTextAsync(Path.Combine(root, "One.cs"), "x", cancellationToken).ConfigureAwait(false);
            int over = await KernelSize.CountLinesAsync(root, cancellationToken).ConfigureAwait(false);
            Check.Equal(KernelSize.HardCap + 1, over, "lines");
            Check.True(!KernelSize.WithinCap(over), "one line over the cap must fail the check");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test(Smoke = true)]
    private static async Task Kernel_project_references_nothing(CancellationToken cancellationToken)
    {
        XDocument project = await LoadAsync(KernelProject, cancellationToken).ConfigureAwait(false);
        Check.SameItems([], References(project), "references of Agni.Kernel (section 5: it references nothing)");
        Check.SameItems([], FilesFromOutside(project), "files Agni.Kernel takes from outside its folder");
    }

    [Test]
    private static async Task Second_checker_shares_no_code_with_the_kernel(CancellationToken cancellationToken)
    {
        XDocument second = await LoadAsync(SecondProject, cancellationToken).ConfigureAwait(false);
        Check.SameItems([], References(second), "references of Agni.Kernel.Second");
        Check.SameItems([], FilesFromOutside(second), "files Agni.Kernel.Second takes from outside its folder");

        string kernelText = await File.ReadAllTextAsync(KernelProject, cancellationToken).ConfigureAwait(false);
        Check.DoesNotContain("Agni.Kernel.Second", kernelText);
    }

    [Test]
    private static async Task No_other_project_compiles_kernel_files(CancellationToken cancellationToken)
    {
        foreach (string file in Directory.EnumerateFiles(Path.Combine(Repo.Root, "src"), "*.csproj", SearchOption.AllDirectories))
        {
            if (string.Equals(file, KernelProject, StringComparison.Ordinal))
            {
                continue;
            }

            XDocument project = await LoadAsync(file, cancellationToken).ConfigureAwait(false);
            foreach (string include in FileIncludes(project))
            {
                Check.True(
                    !include.Replace('\\', '/').Contains("Agni.Kernel/", StringComparison.Ordinal),
                    $"{Path.GetFileName(file)} compiles '{include}' from the kernel; the kernel's code lives only in Agni.Kernel");
            }
        }
    }

    [Test]
    private static async Task Both_checkers_are_in_the_solution(CancellationToken cancellationToken)
    {
        string solution = await File.ReadAllTextAsync(Path.Combine(Repo.Root, "Agni.slnx"), cancellationToken).ConfigureAwait(false);
        Check.Contains("src/Agni.Kernel/Agni.Kernel.csproj", solution);
        Check.Contains("src/Agni.Kernel.Second/Agni.Kernel.Second.csproj", solution);

        string[] listed = [.. XDocument.Parse(solution).Descendants("Project").Select(static e => Path.GetFullPath(Path.Combine(Repo.Root, (string)e.Attribute("Path")!)))];
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string file in listed)
        {
            XDocument project = await LoadAsync(file, cancellationToken).ConfigureAwait(false);
            missing.UnionWith(project.Descendants("ProjectReference")
                .Select(e => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, (string)e.Attribute("Include")!)))
                .Except(listed, StringComparer.Ordinal)
                .Select(static path => Path.GetFileName(path)));
        }

        Check.SameItems([], missing.ToArray(), "projects a clean build needs that Agni.slnx does not list");
    }

    [Test]
    private static async Task Feature_map_names_the_kernel_and_its_group(CancellationToken cancellationToken)
    {
        string text = await File.ReadAllTextAsync(Path.Combine(Repo.Root, FeatureMap.FileName), cancellationToken).ConfigureAwait(false);
        (FeatureMap? map, IReadOnlyList<string> problems) = FeatureMap.Parse(text);
        Check.True(map is not null, "the feature map should be valid: " + string.Join(" ", problems));
        Check.Equal("src/Agni.Kernel", map!.KernelFolder, "kernel folder");
        Check.Equal("F18-kernel", map.KernelGroup, "kernel group");

        string[] known = ["F01-functions", "F18-kernel"];
        Check.SameItems(["F18-kernel"], map.PlanFor(["src/Agni.Kernel/Rules.cs"], known).FocusedGroups, "a kernel change");
        Check.SameItems(["F18-kernel"], map.PlanFor(["src/Agni.Kernel.Second/F18-kernel/Rules.cs"], known).FocusedGroups, "a second-checker change");
    }

    private static async Task<XDocument> LoadAsync(string path, CancellationToken cancellationToken)
    {
        string text = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        return XDocument.Parse(text);
    }

    private static List<string> References(XDocument project) =>
        [.. project.Descendants()
            .Where(static e => ReferenceKinds.Contains(e.Name.LocalName, StringComparer.Ordinal))
            .Select(static e => e.Name.LocalName + " " + (string?)e.Attribute("Include"))];

    private static List<string> FileIncludes(XDocument project) =>
        [.. project.Descendants()
            .Where(static e => FileKinds.Contains(e.Name.LocalName, StringComparer.Ordinal))
            .SelectMany(static e => new[] { (string?)e.Attribute("Include"), (string?)e.Attribute("Link") })
            .OfType<string>()];

    private static List<string> FilesFromOutside(XDocument project) =>
        [.. FileIncludes(project).Where(static include => include.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(include))];
}
