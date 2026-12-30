using System.Diagnostics;
using Agni.TestRunner;
using AgniWatch;
using AgniWeb.Front;

namespace AgniWeb.Tests.Switches;

internal static class UnsafeSwitchTests
{
    [Test]
    private static async Task An_unsafe_file_pauses_changes_and_keeps_existing_blocks(CancellationToken cancellationToken)
    {
        string[] damage = ["broken JSON", "wrong shape", "duplicate field", "too big", "loose file", "loose folder", "link", "dangling link", "linked folder"];
        foreach (string row in damage)
        {
            if (OperatingSystem.IsWindows() && row is "loose file" or "loose folder" or "link" or "dangling link" or "linked folder")
            {
                continue;
            }

            using Files files = new();
            string folder = Path.GetDirectoryName(files.Path)!;
            await SwitchTests.SetAsync(files.Root, ["block", "person", "2", "--why", "test"], cancellationToken);
            byte[] original = await File.ReadAllBytesAsync(files.Path, cancellationToken);
            KeptLog log = new();
            List<string> screen = [];
            await using SwitchWatch watch = new(files.File, log, screen.Add);
            await watch.RefreshAsync(cancellationToken);
            Check.True(!watch.Now.ReadOnly, "only person 2 is blocked");
            switch (row)
            {
                case "broken JSON":
                    await File.WriteAllTextAsync(files.Path, "{", cancellationToken);
                    break;
                case "wrong shape":
                    await File.WriteAllTextAsync(files.Path, """[{"kind":"read-only","target":"","who":"owner","why":"test","id":"8c391c49-b625-45e1-94a1-46908f852a3b"}]""", cancellationToken);
                    break;
                case "duplicate field":
                    await File.WriteAllTextAsync(files.Path, """[{"kind":"read-only","target":"","on":true,"on":false,"who":"owner","why":"test","id":"8c391c49-b625-45e1-94a1-46908f852a3b"}]""", cancellationToken);
                    break;
                case "too big":
                    await File.WriteAllTextAsync(files.Path, "[]" + new string(' ', 65_536), cancellationToken);
                    break;
                case "loose file" when !OperatingSystem.IsWindows():
                    File.SetUnixFileMode(files.Path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherWrite);
                    break;
                case "loose folder" when !OperatingSystem.IsWindows():
                    File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.OtherWrite);
                    break;
                case "link":
                case "dangling link":
                    File.Move(files.Path, files.Path + ".saved");
                    File.CreateSymbolicLink(files.Path, files.Path + (row == "link" ? ".saved" : ".missing"));
                    break;
                case "linked folder":
                    Directory.Move(folder, folder + ".saved");
                    Directory.CreateSymbolicLink(folder, folder + ".saved");
                    break;
            }

            await watch.RefreshAsync(cancellationToken);
            await watch.RefreshAsync(cancellationToken);
            Check.True(watch.Now.ReadOnly, row);
            Check.Equal(403, watch.Now.JudgePerson("2")?.Status, row);
            Check.Equal(1, log.Events.Count(static one => one.Kind == Events.SwitchFileUnsafe), row);
            Check.Contains("Repair switches", screen.Single());

            switch (row)
            {
                case "loose file" when !OperatingSystem.IsWindows():
                    File.SetUnixFileMode(files.Path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    break;
                case "loose folder" when !OperatingSystem.IsWindows():
                    File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                    break;
                case "link":
                case "dangling link":
                    File.Delete(files.Path);
                    File.Move(files.Path + ".saved", files.Path);
                    break;
                case "linked folder":
                    Directory.Delete(folder);
                    Directory.Move(folder + ".saved", folder);
                    break;
                default:
                    await File.WriteAllBytesAsync(files.Path, original, cancellationToken);
                    break;
            }

            await watch.RefreshAsync(cancellationToken);
            Check.True(!watch.Now.ReadOnly, row);
            Check.Equal(403, watch.Now.JudgePerson("2")?.Status, row);
            Check.Equal(1, log.Events.Count(static one => one.Kind == Events.SwitchFileRestored), row);

            File.Delete(files.Path);
            await watch.RefreshAsync(cancellationToken);
            Check.True(!watch.Now.ReadOnly && watch.Now.JudgePerson("2") is null, "no file means all switches are clear");
        }
    }

    [Test]
    private static async Task The_website_alarms_and_keeps_serving_reads_if_the_file_breaks(CancellationToken cancellationToken)
    {
        await using WebSite site = await WebSite.OpenAsync(cancellationToken);
        await SwitchTests.SetAsync(site.Folder, ["block", "person", "2", "--why", "practice"], cancellationToken);
        string path = Path.Combine(site.Folder, "logs", "switches", "switches.json");
        await File.WriteAllTextAsync(path, "broken", cancellationToken);
        foreach ((int status, bool repaired) in new[] { (503, false), (200, true) })
        {
            if (repaired)
            {
                File.Delete(path);
            }

            long start = Stopwatch.GetTimestamp();
            while ((await site.SendAsync("POST", "/echo", "ann", """{"title":"test","count":1}""", cancellationToken)).Status != status)
            {
                Check.True(Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(2), "the website did not use the change in time");
                await Task.Delay(20, cancellationToken);
            }

            Check.Equal(200, (await site.SendAsync("GET", "/health", null, null, cancellationToken)).Status);
            Check.Equal(200, (await site.SendAsync("GET", "/hello", null, null, cancellationToken)).Status);
        }

        await SwitchTests.SetAsync(site.Folder, ["block", "person", "3", "--why", "practice"], cancellationToken);
        await File.WriteAllTextAsync(path, "broken", cancellationToken);
        KeptLog kept = new();
        await using (SwitchWatch afterRestart = new(new AgniWatch.Switches.SwitchFile(site.Folder, "logs"), kept, static _ => { }))
        {
            await afterRestart.StartAsync(cancellationToken);
            Check.Equal((true, true), (afterRestart.Now.ReadOnly, afterRestart.Now.KeysOff), "after a restart nobody knows who was blocked, so no key counts");
        }

        File.Delete(path);
        Check.Contains("Repair switches/switches.json", string.Join('\n', site.Screen));
        Check.True((await site.LogAsync("WEB-1101", cancellationToken)).Count is 1 or 2, "one alarm for each break");
    }
}
