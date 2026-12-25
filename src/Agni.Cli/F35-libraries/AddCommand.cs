using System.Globalization;
using System.Text;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.SpecQuality;

namespace Agni.Cli;

internal static class AddCommand
{
    public const string Name = "add";

    public static readonly OptionInfo Version = new("--version", "<v>", "use this exact version (default: the listed version for a database driver, otherwise the latest stable one at least 7 days old without a serious known hole)");

    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static async Task<int> RunAsync(CommandLineInput input, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        string? version = input.Options.GetValueOrDefault(Version.Name);
        if (input.Operands is not [string name] || !PackageUses.IsPackageName(name))
        {
            return await RefuseAsync(["Use 'agni add <name> [--version <v>]' with one valid NuGet package name."]).ConfigureAwait(false);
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

        string remark = string.Empty;
        string? listed = version is null ? StartingPackages.Default.DriverVersion(name) : null;
        if (listed is not null)
        {
            version = listed;
            remark = $" {listed} is the version on Agni's starting list; newer versions were not considered.";
        }

        TextReader? terminal = Console.IsInputRedirected || Console.IsErrorRedirected ? null : Console.In;
        if (terminal is null && !StartingPackages.Default.ListsDriver(name, version))
        {
            return await RefuseAsync([PackageSafety.NeedsTerminal]).ConfigureAwait(false);
        }

        string shown = ShownPaths.Relative(path);
        string folder = Path.GetDirectoryName(path)!;
        string lockPath = Path.Combine(folder, PackageLock.FileName);
        string approvalPath = Path.Combine(folder, PackageSafety.ApprovalFile);
        string shownLock = ShownPaths.Relative(lockPath);
        var lines = new PackageRestore.PackageLines(shown, string.Empty);
        try
        {
            byte[] original = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            ProjectFileReading reading = ProjectFileReader.Read(shown, original);
            if (reading.Project is not { } project)
            {
                return await RefuseAsync([.. reading.Diagnostics.Select(SingleFileCommands.ProjectProblem)]).ConfigureAwait(false);
            }

            ProjectPackage? existing = project.Packages.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (listed is not null && existing is not null && PackageVersionRange.Compare(existing.Version, listed) > 0)
            {
                return await RefuseAsync([$"{shown} lists {existing.Name} {existing.Version}, which is newer than {listed} on Agni's starting list, so nothing was changed. "
                    + $"Run 'agni add {existing.Name} --version {existing.Version}' to keep it, or name another version."]).ConfigureAwait(false);
            }

            string text = Utf8.GetString(original);
            string workspace = Path.Combine(folder, ".agni", "add-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workspace);
            try
            {
                PackageApproval[] approvals = await PackageSafety.ReadApprovalsAsync(approvalPath, DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);
                if (version is null)
                {
                    ProjectFile probe = project with { Packages = [new ProjectPackage(name, "*")] };
                    PackageChoice choice = await PackageSafety.Default.ChooseNewestAsync(folder, name, approvals, below =>
                        PackageRestore.RestoreInAsync(probe, workspace, shown, text, name, below, null, cancellationToken), cancellationToken).ConfigureAwait(false);
                    foreach (string reason in choice.PassedOver)
                    {
                        await error.WriteLineAsync(reason.AsMemory(), cancellationToken).ConfigureAwait(false);
                    }

                    if (choice.PassedOver.Count > 0 && choice.Version is null)
                    {
                        return await RefuseAsync([$"No older stable version of '{name}' can be used either.", .. choice.Problems]).ConfigureAwait(false);
                    }

                    if (choice.Problems.Count > 0)
                    {
                        return await RefuseAsync(choice.Problems).ConfigureAwait(false);
                    }

                    if (choice.Version is null)
                    {
                        return await RefuseAsync([lines.Section(DiagnosticCodes.PackageNotFound, $"No stable version of '{name}' was found in the configured package sources.")]).ConfigureAwait(false);
                    }

                    version = choice.Version;
                    if (choice.PassedOver.Count > 0)
                    {
                        remark = string.Create(CultureInfo.InvariantCulture, $" Newer versions passed over: {choice.PassedOver.Count}. {version} is the newest one without a serious known hole that is at least 7 days old.");
                    }
                }

                bool alreadyListed = SameVersion(existing, version);
                if ((alreadyListed ? text : Edit(text, shown, name, existing, version)) is not { } updated)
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

                RestoreOutcome restored = await PackageRestore.RestoreInAsync(candidate, workspace, shown, updated.TrimStart('\uFEFF'), null, null, text.TrimStart('\uFEFF'), cancellationToken).ConfigureAwait(false);
                if (restored.Problems.Count > 0)
                {
                    return await RefuseAsync(restored.Problems).ConfigureAwait(false);
                }

                IReadOnlyList<string> changed = PackageLock.CheckHashes(shownLock, locked.Packages, restored.Packages);
                if (changed.Count > 0)
                {
                    return await RefuseAsync(changed).ConfigureAwait(false);
                }

                byte[]? previousApprovals = File.Exists(approvalPath) ? await File.ReadAllBytesAsync(approvalPath, cancellationToken).ConfigureAwait(false) : null;
                PackageSafetyResult safety = await PackageSafety.Default.ApproveAsync(folder, restored.Packages,
                    candidate.Packages, approvals, terminal, error, cancellationToken).ConfigureAwait(false);
                if (safety.Problems.Length > 0)
                {
                    return await RefuseAsync(safety.Problems).ConfigureAwait(false);
                }

                string[] older = [.. restored.Packages
                    .Where(static p => p.Runtime.Any(LibraryAssemblies.BuiltByOlderAgni))
                    .Select(p => lines.Section(DiagnosticCodes.LibraryBuiltByOlderAgni, LibraryAssemblies.OlderAgniMessage + $" ({p.Name} {p.Version})"))];
                if (older.Length > 0)
                {
                    return await RefuseAsync(older).ConfigureAwait(false);
                }

                bool approvalsChanged = !safety.Approvals.SequenceEqual(approvals);
                string newLock = PackageLock.Write(restored.Packages.Select(static p => (p.Name, p.Version, p.Hash)));
                try
                {
                    await PublishAsync(workspace, path, original, updated, lockPath, lockBytes, newLock,
                        approvalPath, previousApprovals, approvalsChanged ? safety.Approvals : null, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    return await RefuseAsync([lines.Section(DiagnosticCodes.PackageRestoreFailed,
                        $"The packages were restored, but Agni could not update '{shown}' and '{shownLock}': {exception.Message}")]).ConfigureAwait(false);
                }

                return await SuccessAsync(version, alreadyListed, approvalsChanged).ConfigureAwait(false);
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
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException or InvalidDataException or System.Text.Json.JsonException)
        {
            return await RefuseAsync([lines.Section(DiagnosticCodes.PackageRestoreFailed, $"Agni could not prepare the package install: {exception.Message}")]).ConfigureAwait(false);
        }

        Task<int> RefuseAsync(IReadOnlyList<string> problems) =>
            AgniCommandLine.ReportUsageAsync(problems, input.Json, output, error, cancellationToken);

        async Task<int> SuccessAsync(string selected, bool alreadyListed, bool approvalsChanged)
        {
            string message = alreadyListed ? $"{name} {selected} is already listed in {shown}. Its package graph is approved."
                : $"Added {name} {selected} to {shown} and updated {shownLock}.";
            message += approvalsChanged ? $" Commit {PackageSafety.ApprovalFile} with your project." : " No new approval was needed.";
            message += remark;
            string answer = input.Json ? AgniCommandLine.Json(Name, writer =>
            {
                writer.WriteBoolean("ok", true);
                writer.WriteString("status", alreadyListed ? "already-listed" : "added");
                writer.WriteString("package", name);
                writer.WriteString("version", selected);
                writer.WriteString("message", message);
            }) : message;
            await output.WriteLineAsync(answer.AsMemory(), cancellationToken).ConfigureAwait(false);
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
        byte[]? lockBytes, string newLock, string approvalPath, byte[]? previousApprovals, PackageApproval[]? approvals,
        CancellationToken cancellationToken)
    {
        string stagedProject = Path.Combine(workspace, ProjectFileReader.FileName);
        string stagedLock = Path.Combine(workspace, PackageLock.FileName);
        string stagedApprovals = Path.Combine(workspace, PackageSafety.ApprovalFile);
        string backupProject = Path.Combine(workspace, "original.toml");
        string backupLock = Path.Combine(workspace, "original.lock");
        await File.WriteAllTextAsync(stagedProject, updated, Utf8, cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(stagedLock, newLock, Utf8, cancellationToken).ConfigureAwait(false);
        if (approvals is not null)
        {
            await PackageJson.WriteAsync(stagedApprovals, approvals, cancellationToken).ConfigureAwait(false);
        }

        await File.WriteAllBytesAsync(backupProject, original, cancellationToken).ConfigureAwait(false);
        if (lockBytes is not null)
        {
            await File.WriteAllBytesAsync(backupLock, lockBytes, cancellationToken).ConfigureAwait(false);
        }

        string guard = Path.Combine(Path.GetDirectoryName(workspace)!, "add.lock");
        using var commit = new FileStream(guard, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        if (!await SameFileAsync(path, original, cancellationToken).ConfigureAwait(false)
            || !await SameFileAsync(lockPath, lockBytes, cancellationToken).ConfigureAwait(false)
            || !await SameFileAsync(approvalPath, previousApprovals, cancellationToken).ConfigureAwait(false))
        {
            throw new IOException("The project, lock or approval list changed during review. Run 'agni add' again.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        File.Move(stagedProject, path, overwrite: true);
        try
        {
            File.Move(stagedLock, lockPath, overwrite: true);
            try
            {
                if (approvals is not null)
                {
                    File.Move(stagedApprovals, approvalPath, overwrite: true);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                if (lockBytes is null)
                {
                    File.Delete(lockPath);
                }
                else
                {
                    File.Move(backupLock, lockPath, overwrite: true);
                }

                throw;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            File.Move(backupProject, path, overwrite: true);
            throw;
        }
    }

    private static async Task<bool> SameFileAsync(string path, byte[]? expected, CancellationToken cancellationToken)
    {
        byte[]? actual = File.Exists(path) ? await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false) : null;
        return (actual is null) == (expected is null) && actual.AsSpan().SequenceEqual(expected);
    }
}
