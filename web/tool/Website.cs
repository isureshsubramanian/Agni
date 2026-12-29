using System.Text;

namespace AgniWeb.Tool;

internal static class Website
{
    public static async Task<int> BuildAsync(string source, string temporary, CancellationToken cancellationToken)
    {
        DotnetSdk sdk = DotnetSdk.Find(DotnetSdk.RunningRoot());
        string ownTemporary = Directory.CreateDirectory(Path.Combine(temporary, "agni")).FullName;
        AgniCommand agni = new(AgniCommand.Find(Environment.GetEnvironmentVariable("PATH") ?? ""), ownTemporary);
        await agni.CheckVersionAsync(cancellationToken).ConfigureAwait(false);
        BuiltProgram built = await BuildAsync(source, agni, token => FrontProgram.MakeAsync(sdk, Directory.CreateDirectory(Path.Combine(temporary, "front")).FullName, token), cancellationToken).ConfigureAwait(false);
        await PackageWarnings.WriteAsync(built.Warnings, Console.Error, cancellationToken).ConfigureAwait(false);
        await TellAsync(source, built, sdk, cancellationToken).ConfigureAwait(false);
        return 0;
    }

    public static async Task<BuiltProgram> BuildAsync(string source, AgniCommand agni, Func<CancellationToken, Task<string>> makeFront, CancellationToken cancellationToken)
    {
        string folder = Path.GetDirectoryName(source) ?? source;
        string name = Path.GetFileNameWithoutExtension(source);
        if (name.Equals("agniweb-front", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotBuiltException("The front program has the name agniweb-front already. Give your file another name.");
        }

        await agni.CheckProgramAsync(source, cancellationToken).ConfigureAwait(false);
        var packages = await PackageInventory.ReadAsync(folder, cancellationToken).ConfigureAwait(false);
        using BinFolder bin = new(folder, name);
        string front = await makeFront(cancellationToken).ConfigureAwait(false);
        await CheckPackagesAsync(folder, packages, cancellationToken).ConfigureAwait(false);
        return await bin.FillAsync(front, () => BuildCheckedAsync(cancellationToken)).ConfigureAwait(false);

        async Task<BuiltProgram> BuildCheckedAsync(CancellationToken stop)
        {
            BuiltProgram built = await agni.BuildAsync(source, packages, stop).ConfigureAwait(false);
            await CheckPackagesAsync(folder, packages, stop).ConfigureAwait(false);
            return built;
        }
    }

    private static async Task CheckPackagesAsync(string folder, IReadOnlyList<PackagePart> packages, CancellationToken cancellationToken)
    {
        var current = await PackageInventory.ReadAsync(folder, cancellationToken).ConfigureAwait(false);
        if (!packages.SequenceEqual(current))
        {
            throw new NotBuiltException("The package list changed during the build. Do not deploy these files. Review agni.lock and build again.");
        }
    }

    private static async Task TellAsync(string source, BuiltProgram built, DotnetSdk sdk, CancellationToken cancellationToken)
    {
        string settings = Path.Combine(Path.GetDirectoryName(source) ?? "", "web.settings");
        string front = Path.Combine(Path.GetDirectoryName(built.File) ?? "", FrontProgram.FileName);
        StringBuilder text = new();
        text.AppendLine("Built. Copy these files into one folder on the server:");
        foreach (string file in new[] { built.File, front }.Concat(built.Beside).Concat(File.Exists(settings) ? [settings] : []))
        {
            text.Append("  ").AppendLine(file);
        }

        text.AppendLine("Packages recorded in agni.lock");
        foreach (PackagePart part in built.Packages)
        {
            text.Append("  ").Append(part.Name).Append(' ').AppendLine(part.Version);
        }

        string inside = await InsideAsync(built.File, cancellationToken).ConfigureAwait(false);
        text.AppendLine(inside == sdk.Runtime ? $".NET {inside} is inside both programs." : $".NET {inside} is inside the program and .NET {sdk.Runtime} inside {FrontProgram.FileName}.");
        if (OperatingSystem.IsLinux())
        {
            text.AppendLine("The server needs no .NET, but it needs the system library OpenSSL 3 (libssl3) and the same Linux version as this computer or a newer one.");
        }

        text.Append("After a security update of .NET, install the new SDK, run agniweb build again and copy the files again.");
        await Console.Out.WriteLineAsync(text, cancellationToken).ConfigureAwait(false);
        await DotnetWarning.WriteAsync(sdk.Runtime, inside, Console.Error, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string> InsideAsync(string program, CancellationToken cancellationToken)
    {
        byte[] bytes = await File.ReadAllBytesAsync(program, cancellationToken).ConfigureAwait(false);
        int start = bytes.AsSpan().IndexOf("Agni native program\n"u8);
        string record = start < 0 ? "" : Encoding.UTF8.GetString(bytes.AsSpan(start, Math.Min(200, bytes.Length - start)));
        return record.Split('\n').FirstOrDefault(static line => line.StartsWith(".NET ", StringComparison.Ordinal))?[5..] ?? "of an unknown version";
    }
}
