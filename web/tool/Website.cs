using System.Text;

namespace AgniWeb.Tool;

internal static class Website
{
    public static async Task<int> BuildAsync(string source, string temporary, string? review, CancellationToken cancellationToken)
    {
        DotnetSdk sdk = DotnetSdk.Find(DotnetSdk.RunningRoot());
        string ownTemporary = Directory.CreateDirectory(Path.Combine(temporary, "agni")).FullName;
        AgniCommand agni = new(AgniCommand.Find(Environment.GetEnvironmentVariable("PATH") ?? ""), ownTemporary);
        await agni.CheckVersionAsync(cancellationToken).ConfigureAwait(false);
        BuiltProgram built = await BuildAsync(source, agni, token => FrontProgram.MakeAsync(sdk, Directory.CreateDirectory(Path.Combine(temporary, "front")).FullName, token), review, cancellationToken).ConfigureAwait(false);
        await PackageWarnings.WriteAsync(built.Warnings, Console.Error, cancellationToken).ConfigureAwait(false);
        await TellAsync(source, built, sdk, cancellationToken).ConfigureAwait(false);
        return 0;
    }

    public static Task<BuiltProgram> BuildAsync(string source, AgniCommand agni, Func<CancellationToken, Task<string>> makeFront, CancellationToken cancellationToken)
        => BuildAsync(source, agni, makeFront, null, cancellationToken);

    internal static async Task<BuiltProgram> BuildAsync(string source, AgniCommand agni, Func<CancellationToken, Task<string>> makeFront,
        string? review, CancellationToken cancellationToken)
    {
        string folder = Path.GetDirectoryName(source) ?? source;
        string name = Path.GetFileNameWithoutExtension(source);
        if (name.Equals("agniweb-front", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotBuiltException("The front program has the name agniweb-front already. Give your file another name.");
        }

        await agni.CheckProgramAsync(source, cancellationToken).ConfigureAwait(false);
        var packages = await PackageInventory.ReadAsync(folder, cancellationToken).ConfigureAwait(false);
        string project = PackageInventory.ProjectFolder(folder);
        var initial = await ReviewsAsync(cancellationToken).ConfigureAwait(false);
        using BinFolder bin = new(folder, name);
        string front = await makeFront(cancellationToken).ConfigureAwait(false);
        await RecheckAsync(cancellationToken).ConfigureAwait(false);
        return await bin.FillAsync(front, () => BuildCheckedAsync(cancellationToken)).ConfigureAwait(false);

        async Task<BuiltProgram> BuildCheckedAsync(CancellationToken stop)
        {
            BuiltProgram built = await agni.BuildAsync(source, packages, stop).ConfigureAwait(false);
            await RecheckAsync(stop).ConfigureAwait(false);
            var files = await ReleaseFiles.ReadAsync(source, built, stop).ConfigureAwait(false);
            return built with { Files = files, Reviews = initial };
        }

        async Task<IReadOnlyList<PackageReview>> ReviewsAsync(CancellationToken stop)
        {
            if (review is null)
            {
                return [];
            }

            var checkedReviews = await PackageReview.ReadAsync(review, project, packages, DateTimeOffset.UtcNow, stop).ConfigureAwait(false);
            await PackageAssets.CheckAsync(project, packages, stop).ConfigureAwait(false);
            return checkedReviews;
        }

        async Task RecheckAsync(CancellationToken stop)
        {
            if (project != PackageInventory.ProjectFolder(folder)
                || !packages.SequenceEqual(await PackageInventory.ReadAsync(folder, stop).ConfigureAwait(false)))
            {
                throw new NotBuiltException("The package list changed during the build. Do not deploy these files. Review agni.lock and build again.");
            }

            if (!initial.SequenceEqual(await ReviewsAsync(stop).ConfigureAwait(false)))
            {
                throw new NotBuiltException("The package review changed during the build. Do not deploy these files.");
            }
        }
    }

    private static async Task TellAsync(string source, BuiltProgram built, DotnetSdk sdk, CancellationToken cancellationToken)
    {
        string folder = Path.GetDirectoryName(source) ?? source;
        StringBuilder text = new();
        text.AppendLine(built.Reviews.Count == 0
            ? "Local build only. Package approval and age were not checked. Do not deploy."
            : "Package checks passed. A separate release decision is required.");
        text.AppendLine("Output files with sizes and SHA-256 fingerprints");
        foreach (ReleaseFile file in built.Files)
        {
            string path = file.Name == "web.settings" ? Path.Combine(folder, file.Name) : Path.Combine(folder, "bin", file.Name);
            text.Append("  ").Append(path).Append("  ").Append(file.Length).Append(" bytes  ").AppendLine(file.Sha256);
        }

        text.AppendLine("Packages recorded in agni.lock");
        foreach (PackagePart part in built.Packages)
        {
            text.Append("  ").Append(part.Name).Append(' ').Append(part.Version).Append(' ').AppendLine(part.Content);
        }

        string inside = await InsideAsync(Path.GetFullPath(built.File, folder), cancellationToken).ConfigureAwait(false);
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
        const int header = 200;
        byte[] buffer = new byte[65536];
        await using FileStream stream = new(program, FileMode.Open, FileAccess.Read, FileShare.Read, 4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        int retained = 0;
        while (true)
        {
            int count = await stream.ReadAsync(buffer.AsMemory(retained), cancellationToken).ConfigureAwait(false);
            int length = retained + count;
            int start = buffer.AsSpan(0, length).IndexOf("Agni native program\n"u8);
            if (start >= 0 && (length - start >= header || count == 0))
            {
                string record = Encoding.UTF8.GetString(buffer, start, Math.Min(header, length - start));
                string? version = record.Split('\n').FirstOrDefault(static line => line.StartsWith(".NET ", StringComparison.Ordinal))?[5..];
                return Version.TryParse(version, out _) ? version : "of an unknown version";
            }

            if (count == 0)
            {
                return "of an unknown version";
            }

            retained = Math.Min(header, length);
            buffer.AsSpan(length - retained, retained).CopyTo(buffer);
        }
    }
}
