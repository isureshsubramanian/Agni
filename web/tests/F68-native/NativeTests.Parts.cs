using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Agni.TestRunner;
using AgniWeb.Tool;

namespace AgniWeb.Tests.Native;

internal static partial class NativeTests
{
    private static async Task PackageAssetRowsAsync(string root, PackagePart[] locked, CancellationToken cancellationToken)
    {
        string project = Path.Combine(root, "assets");
        string folder = Directory.CreateDirectory(Path.Combine(project, ".agni", "restore", "obj")).FullName;
        string path = Path.Combine(folder, "project.assets.json");
        PackagePart other = locked[1];
        PackagePart[] more = [.. locked, other with { Name = "Extra" }];
        PackagePart[] newer = [locked[0], other with { Version = "1.2.4" }];
        PackagePart changed = other with { Content = "sha512-" + Convert.ToBase64String(SHA512.HashData("changed"u8)) };
        Check.True((await RefusalAsync(() => PackageAssets.CheckAsync(project, locked, cancellationToken))).Length != 0, "missing report");
        (string Problem, string Report)[] rows =
        [
            ("incomplete report", "{"),
            ("missing library", Assets([locked[0]], locked)),
            ("missing target", Assets(locked, [locked[0]])),
            ("extra library", Assets(more, locked)),
            ("extra target", Assets(locked, more)),
            ("changed version", Assets(newer, newer)),
            ("changed content", Assets([locked[0], changed], locked)),
            ("build instructions", Assets(locked, locked, "buildTransitive/Other.targets")),
            ("analyzer", Assets(locked, locked, "analyzers/dotnet/cs/Other.dll")),
            ("selected build instructions", Assets(locked, locked, selected: "build/Other.props")),
        ];
        foreach ((string problem, string report) in rows)
        {
            await File.WriteAllTextAsync(path, report, cancellationToken);
            Check.True((await RefusalAsync(() => PackageAssets.CheckAsync(project, locked, cancellationToken))).Length != 0, problem);
        }

        await File.WriteAllTextAsync(path, Assets(locked, locked), cancellationToken);
        await PackageAssets.CheckAsync(project, locked, cancellationToken);

        static string Key(PackagePart part) => $"{part.Name}/{part.Version}";

        static string Assets(PackagePart[] libraries, PackagePart[] targets, string file = "README.md", string? selected = null)
        {
            var packages = targets.ToDictionary(Key, static _ => new JsonObject { ["type"] = "package" }, StringComparer.Ordinal);
            if (selected is not null)
            {
                packages[Key(targets[^1])]["build"] = new JsonObject { [selected] = new JsonObject() };
            }

            return JsonSerializer.Serialize(new
            {
                version = 4,
                targets = new Dictionary<string, object>(StringComparer.Ordinal) { ["net11.0"] = packages },
                libraries = libraries.ToDictionary(Key, part => new
                {
                    type = "package",
                    sha512 = part.Content["sha512-".Length..],
                    files = new[] { $"lib/net11.0/{part.Name}.dll", part.Name == "Other" ? file : "README.md" },
                }, StringComparer.Ordinal),
            });
        }
    }

    private static async Task ReleaseFileRowsAsync(string root, CancellationToken cancellationToken)
    {
        string folder = Path.Combine(root, "release");
        string bin = Directory.CreateDirectory(Path.Combine(folder, "bin")).FullName;
        string source = Path.Combine(folder, "main.agni");
        string program = Path.Combine(bin, OperatingSystem.IsWindows() ? "main.exe" : "main");
        string front = Path.Combine(bin, FrontProgram.FileName);
        string settings = Path.Combine(folder, "web.settings");
        BuiltProgram built = new(program, [Path.Combine(bin, "z.dll"), Path.Combine(bin, "a.dll")]);
        await File.WriteAllTextAsync(source, "", cancellationToken);
        (string Path, byte[] Bytes)[] files =
        [
            (program, [0, 255]),
            (front, [1, 2, 3]),
            (built.Beside[0], [4]),
            (built.Beside[1], [5]),
            (settings, "port=8080"u8.ToArray()),
        ];
        List<ReleaseFile> expected = [];
        foreach ((string path, byte[] bytes) in files)
        {
            if (path == settings)
            {
                Check.SameItems(expected, await ReleaseFiles.ReadAsync(source, built, cancellationToken), "without settings");
            }

            await File.WriteAllBytesAsync(path, bytes, cancellationToken);
            expected.Add(Part(path, bytes));
        }

        Check.SameItems(expected, await ReleaseFiles.ReadAsync(source, built, cancellationToken), "with settings");
        byte[] changed = [0, 254];
        await File.WriteAllBytesAsync(program, changed, cancellationToken);
        expected[0] = Part(program, changed);
        Check.SameItems(expected, await ReleaseFiles.ReadAsync(source, built, cancellationToken), "same length, different bytes");

        BuiltProgram[] refused =
        [
            built with { File = source },
            built with { Beside = [Path.Combine(bin, "..", "main.agni")] },
            built with { Beside = [Path.Combine(bin, "missing.dll")] },
            built with { Beside = [front] },
        ];
        foreach (BuiltProgram bad in refused)
        {
            Check.True((await RefusalAsync(() => ReleaseFiles.ReadAsync(source, bad, cancellationToken))).Length != 0,
                bad.File + " with " + string.Join(", ", bad.Beside));
        }

        static ReleaseFile Part(string path, byte[] bytes) =>
            new(Path.GetFileName(path), bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }
}
