using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Agni.Tests.Libraries;
using Agni.Tests.NugetBuild;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.Diagnostics;

internal static class LibrarySamples
{
    public static IReadOnlyList<string> Codes { get; } = ["AGNI3624", "AGNI3625", "AGNI3626", "AGNI3627", "AGNI3628", "AGNI3629", "AGNI3632"];

    public static async Task CheckAsync(CancellationToken cancellationToken)
    {
        foreach (string code in Codes)
        {
            using CliKit kit = CliKit.Open(code);
            await LibraryCallerTests.PrepareAsync(kit, "1.0.0", LibraryCallerTests.Library, cancellationToken).ConfigureAwait(false);
            await kit.WriteAsync("main.agni", LibraryCallerTests.Caller, cancellationToken).ConfigureAwait(false);
            string[] command;
            int expected;
            switch (code)
            {
                case "AGNI3624":
                    ChangeDll(kit, "formatVersion", "formatVersioN");
                    (command, expected) = (["check", "main.agni", "--json"], 2);
                    break;
                case "AGNI3625":
                    ChangeDll(kit, "\"formatVersion\": 1", "\"formatVersion\": 9");
                    (command, expected) = (["check", "main.agni", "--json"], 2);
                    break;
                case "AGNI3626":
                    LibraryCallerTests.ChangeSource(kit, "1.0.0", null);
                    (command, expected) = (["verify", "main.agni", "--libraries", "--json"], 1);
                    break;
                case "AGNI3627":
                    ChangeDll(kit, "pub fn keep", "pub fn nope");
                    (command, expected) = (["check", "main.agni", "--json"], 2);
                    break;
                case "AGNI3628":
                    LibraryCallerTests.ChangeSource(kit, "1.0.0", LibraryCallerTests.Library.Replace("return n", "return 0", StringComparison.Ordinal));
                    (command, expected) = (["verify", "main.agni", "--libraries", "--json"], 1);
                    break;
                case "AGNI3632":
                    ChangeDll(kit, "IgnoresAccessChecksToAttribute", "IgnoresAccessChecksToAttributX");
                    (command, expected) = (["check", "main.agni", "--json"], 2);
                    break;
                default:
                    ProcessResult approved = await kit.AgniAsync(cancellationToken, "contracts", "main.agni", "--approve").ConfigureAwait(false);
                    Check.Equal(0, approved.ExitCode, approved.Output + approved.Error);
                    await LibraryCallerTests.PrepareAsync(kit, "1.1.0", LibraryCallerTests.Library, cancellationToken).ConfigureAwait(false);
                    (command, expected) = (["build", "main.agni", "--json"], 1);
                    break;
            }

            await PackageApprovals.WriteAsync(kit.Folder, cancellationToken).ConfigureAwait(false);
            ProcessResult result = await kit.AgniAsync(cancellationToken, command).ConfigureAwait(false);
            Check.Equal(expected, result.ExitCode, code + " " + result.Output + result.Error);
            using JsonDocument json = JsonDocument.Parse(result.Output);
            JsonElement root = json.RootElement;
            int count = code == "AGNI3629"
                ? root.GetProperty("diagnostics").EnumerateArray().Count(d => d.GetProperty("code").GetString() == code)
                : root.GetProperty("problems").EnumerateArray().Count(p => p.GetString()!.StartsWith(code + ":", StringComparison.Ordinal));
            Check.Equal(1, count, code + " " + result.Output);
        }
    }

    private static void ChangeDll(CliKit kit, string oldText, string newText)
    {
        const string Entry = "lib/net11.0/shop.dll";
        using ZipArchive zip = ZipFile.Open(Path.Combine(kit.Folder, "feed", "shop.1.0.0.nupkg"), ZipArchiveMode.Update);
        ZipArchiveEntry old = zip.GetEntry(Entry)!;
        using var buffer = new MemoryStream();
        using (Stream input = old.Open())
        {
            input.CopyTo(buffer);
        }

        old.Delete();
        byte[] bytes = buffer.ToArray();
        byte[] before = Encoding.UTF8.GetBytes(oldText);
        byte[] after = Encoding.UTF8.GetBytes(newText);
        int offset = bytes.AsSpan().IndexOf(before);
        Check.True(offset >= 0 && before.Length == after.Length, oldText + " in DLL");
        after.CopyTo(bytes, offset);
        using Stream output = zip.CreateEntry(Entry).Open();
        output.Write(bytes);
    }
}
