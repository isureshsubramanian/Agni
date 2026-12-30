using System.Text;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.SpecQuality;

namespace Agni.Cli;

internal static class AddCommand
{
    public const string Name = "add";

    public static readonly OptionInfo Version = new("--version", "<v>", "use this exact version (default: latest stable from the configured package sources)");

    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static async Task<int> RunAsync(CommandLineInput input, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        string? version = input.Options.GetValueOrDefault(Version.Name);
        if (input.Operands is not [string name] || !PackageUses.IsPackageName(name))
        {
            return await RefuseAsync(["Use 'agni add <name> [--version <v>]' with one valid NuGet package name."]).ConfigureAwait(false);
        }

        if (HandleLibrary.IsBundled(name) || string.Equals(name, HandleLibrary.DatabasePackage, StringComparison.OrdinalIgnoreCase))
        {
            return await RefuseAsync([$"{name} comes with Agni. Write use package \"{name}\" in your Agni source."]).ConfigureAwait(false);
        }

        if (version is not null && !ProjectFileReader.IsExactPackageVersion(version))
        {
            return await RefuseAsync([$"{DiagnosticCodes.PackageVersionNotExact.Code}: --version needs an exact package version, as in 1.0.0."]).ConfigureAwait(false);
        }

        string? path = ProjectFileReader.Find(ProjectFileReader.FileName);
        if (path is null)
        {
            return await RefuseAsync(["No agni.toml was found in the current folder or its parents."]).ConfigureAwait(false);
        }

        string shown = ShownPaths.Relative(path);
        string folder = Path.GetDirectoryName(path)!;
        string lockPath = Path.Combine(folder, PackageLock.FileName);
        string shownLock = ShownPaths.Relative(lockPath);
        var lines = new PackageRestore.PackageLines(shown, string.Empty);
        IReadOnlyList<string> warnings = [];
        try
        {
            byte[] original = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            ProjectFileReading reading = ProjectFileReader.Read(shown, original);
            if (reading.Project is not { } project)
            {
                return await RefuseAsync([.. reading.Diagnostics.Select(SingleFileCommands.ProjectProblem)]).ConfigureAwait(false);
            }

            ProjectPackage? existing = project.Packages.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (version is not null && SameVersion(existing, version))
            {
                return await SuccessAsync(version, alreadyListed: true).ConfigureAwait(false);
            }

            PackageSources sources = PackageSources.For(folder);
            if ((sources.Problem ?? PackageRestore.LinkProblem(folder) ?? sources.Unlocked(name)) is { } refused)
            {
                return await RefuseAsync([lines.Section(DiagnosticCodes.PackageRestoreFailed, refused)]).ConfigureAwait(false);
            }

            string text = Utf8.GetString(original);
            string workspace = Path.Combine(folder, ".agni", "add-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workspace);
            try
            {
                if (version is null)
                {
                    ProjectFile probe = project with { Packages = [new ProjectPackage(name, "*")] };
                    RestoreOutcome discovery = await PackageRestore.RestoreInAsync(probe, null, sources, shown, text, name, null, cancellationToken).ConfigureAwait(false);
                    if (discovery.Problems.Count > 0)
                    {
                        return await RefuseAsync(discovery.Problems).ConfigureAwait(false);
                    }

                    warnings = discovery.SecurityWarnings;
                    version = discovery.Packages.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))?.Version;
                    if (!ProjectFileReader.IsExactPackageVersion(version) || version!.Contains('-', StringComparison.Ordinal))
                    {
                        return await RefuseAsync([lines.Section(DiagnosticCodes.PackageNotFound, $"No stable version of '{name}' was found in the configured package sources.")]).ConfigureAwait(false);
                    }

                    if (SameVersion(existing, version))
                    {
                        return await SuccessAsync(version, alreadyListed: true).ConfigureAwait(false);
                    }
                }

                if (Edit(text, shown, name, existing, version) is not { } updated)
                {
                    return await RefuseAsync([lines.Section(DiagnosticCodes.ProjectFileLineNotUnderstood,
                        $"The line of '{name}' under [packages] could not be found to change its version. Write the new version on that line by hand.")]).ConfigureAwait(false);
                }

                ProjectFile candidate = ProjectFileReader.Read(shown, updated).Project!;
                byte[]? lockBytes = File.Exists(lockPath) ? await File.ReadAllBytesAsync(lockPath, cancellationToken).ConfigureAwait(false) : null;
                PackageLockReading locked = PackageLock.Read(shownLock, lockBytes is null ? string.Empty : Utf8.GetString(lockBytes).TrimStart('\uFEFF'));
                if (locked.Problems.Count > 0)
                {
                    return await RefuseAsync(locked.Problems).ConfigureAwait(false);
                }

                RestoreOutcome restored = await PackageRestore.RestoreInAsync(candidate, null, sources, shown, updated.TrimStart('\uFEFF'), null, text.TrimStart('\uFEFF'), cancellationToken).ConfigureAwait(false);
                if (restored.Problems.Count > 0)
                {
                    return await RefuseAsync(restored.Problems).ConfigureAwait(false);
                }

                warnings = restored.SecurityWarnings;
                IReadOnlyList<string> changed = PackageLock.CheckHashes(shownLock, locked.Packages, restored.Packages);
                if (changed.Count > 0)
                {
                    return await RefuseAsync(changed).ConfigureAwait(false);
                }

                string[] older = [.. restored.Packages
                    .Where(static p => p.Runtime.Any(LibraryAssemblies.BuiltByOlderAgni))
                    .Select(p => lines.Section(DiagnosticCodes.LibraryBuiltByOlderAgni, LibraryAssemblies.OlderAgniMessage + $" ({p.Name} {p.Version})"))];
                if (older.Length > 0)
                {
                    return await RefuseAsync(older).ConfigureAwait(false);
                }

                string newLock = PackageLock.Write(restored.Packages.Select(static p => (p.Name, p.Version, p.Hash)));
                try
                {
                    await PublishAsync(workspace, path, original, updated, lockPath, lockBytes, newLock, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    return await RefuseAsync([lines.Section(DiagnosticCodes.PackageRestoreFailed,
                        $"The packages were restored, but Agni could not update '{shown}' and '{shownLock}': {exception.Message}")]).ConfigureAwait(false);
                }

                return await SuccessAsync(version, alreadyListed: false).ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    Directory.Delete(workspace, recursive: true);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return await RefuseAsync([lines.Section(DiagnosticCodes.PackageRestoreFailed, $"Agni could not prepare the package install: {exception.Message}")]).ConfigureAwait(false);
        }

        Task<int> RefuseAsync(IReadOnlyList<string> problems) =>
            AgniCommandLine.ReportUsageAsync(problems, input.Json, output, error, cancellationToken);

        async Task<int> SuccessAsync(string selected, bool alreadyListed)
        {
            string message = alreadyListed ? $"{name} {selected} is already listed in {shown}." : $"Added {name} {selected} to {shown} and updated {shownLock}.";
            string answer = input.Json ? AgniCommandLine.Json(Name, writer =>
            {
                writer.WriteBoolean("ok", true);
                writer.WriteString("status", alreadyListed ? "already-listed" : "added");
                writer.WriteString("package", name);
                writer.WriteString("version", selected);
                writer.WriteString("message", message);
                PackageRestore.WriteSecurityWarnings(warnings, writer);
            }) : message;
            await output.WriteLineAsync(answer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (!input.Json)
            {
                await PackageRestore.WriteSecurityWarningsAsync(warnings, error, cancellationToken).ConfigureAwait(false);
            }

            return ExitCodes.Success;
        }
    }

    private static bool SameVersion(ProjectPackage? package, string version) =>
        string.Equals(package?.Version, version, StringComparison.OrdinalIgnoreCase);

    private static string? Edit(string text, string path, string name, ProjectPackage? existing, string version)
    {
        int bom = text.StartsWith('\uFEFF') ? 1 : 0;
        var source = new SourceFile(path, text[bom..]);
        bool inPackages = false;
        int? packagesEnd = null;
        for (int line = 1; line <= source.LineCount; line++)
        {
            TextSpan span = source.GetLineSpan(line);
            ReadOnlySpan<char> row = source.Text.AsSpan(span.Start, span.Length);
            ReadOnlySpan<char> trimmed = row.Trim();
            if (trimmed.StartsWith("[", StringComparison.Ordinal))
            {
                inPackages = trimmed[1..^1].Trim().SequenceEqual(ProjectFileReader.PackagesSection);
            }

            if (inPackages)
            {
                packagesEnd = bom + (line < source.LineCount ? source.GetLineSpan(line + 1).Start : source.Text.Length);
            }

            int equals = row.IndexOf('=');
            if (inPackages && existing is not null && equals > 0 && row[..equals].Trim().Equals(existing.Name, StringComparison.OrdinalIgnoreCase))
            {
                int quote = row[(equals + 1)..].IndexOf('"');
                int start = equals + 2 + quote;
                if (quote < 0 || start + existing.Version.Length > row.Length
                    || !row.Slice(start, existing.Version.Length).SequenceEqual(existing.Version))
                {
                    continue;
                }

                return text.Remove(bom + span.Start + start, existing.Version.Length).Insert(bom + span.Start + start, version);
            }
        }

        if (existing is not null)
        {
            return null;
        }

        int breakAt = text.IndexOfAny(['\r', '\n']);
        string newline = breakAt < 0 ? "\n" : text.AsSpan(breakAt).StartsWith("\r\n", StringComparison.Ordinal) ? "\r\n" : text[breakAt].ToString();
        bool endsWithBreak = text.EndsWith('\n') || text.EndsWith('\r');
        string separator = text.Length == bom || endsWithBreak ? string.Empty : newline;
        string setting = name + " = \"" + version + "\"";
        if (packagesEnd is int end && end < text.Length)
        {
            return text.Insert(end, setting + newline);
        }

        string header = packagesEnd is null ? "[packages]" + newline : string.Empty;
        string ending = text.Length == bom || endsWithBreak ? newline : string.Empty;
        return text + separator + header + setting + ending;
    }

    private static async Task PublishAsync(string workspace, string path, byte[] original, string updated, string lockPath,
        byte[]? lockBytes, string newLock, CancellationToken cancellationToken)
    {
        string stagedProject = Path.Combine(workspace, ProjectFileReader.FileName);
        string stagedLock = Path.Combine(workspace, PackageLock.FileName);
        string backup = Path.Combine(workspace, "original.toml");
        await File.WriteAllTextAsync(stagedProject, updated, Utf8, cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(stagedLock, newLock, Utf8, cancellationToken).ConfigureAwait(false);
        await File.WriteAllBytesAsync(backup, original, cancellationToken).ConfigureAwait(false);

        string guard = Path.Combine(Path.GetDirectoryName(workspace)!, "add.lock");
        ProjectLinks.Refuse(guard);
        using var commit = new FileStream(guard, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        byte[] currentProject = File.ReadAllBytes(path);
        byte[]? currentLock = File.Exists(lockPath) ? File.ReadAllBytes(lockPath) : null;
        if (!currentProject.AsSpan().SequenceEqual(original) || (currentLock is null) != (lockBytes is null)
            || !currentLock.AsSpan().SequenceEqual(lockBytes))
        {
            throw new IOException("agni.toml or agni.lock changed during restore. Run 'agni add' again.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        File.Move(stagedProject, path, overwrite: true);
        try
        {
            File.Move(stagedLock, lockPath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            File.Move(backup, path, overwrite: true);
            throw;
        }
    }
}
