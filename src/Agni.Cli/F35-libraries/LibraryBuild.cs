using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Fallbacks;
using Agni.Obligations;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;

namespace Agni.Cli;

internal static class LibraryBuild
{
    public const string PackOption = "--pack";

    public static readonly OptionInfo Pack = new(PackOption, null, "with kind = \"library\" in agni.toml, also write the NuGet package bin/<name>.<version>.nupkg");

    public const string Detail =
        " In a project whose agni.toml says kind = \"library\", agni build builds a library instead: no main is needed, the output is bin/<name>.dll beside agni.toml, "
        + "named after the project, and agni build first runs agni verify so that the library contract (every pub function's promises with their verdicts) "
        + "is stored inside the DLL as the resource Agni.Contract.json. With --pack it also writes bin/<name>.<version>.nupkg, a NuGet package holding the DLL, "
        + "a .nuspec that depends on Agni.Runtime, Agni.Sql and the database providers when used, and each package of [packages], the library's .agni files under agni/source/ and, under agni/certificates/, "
        + "one file for each goal of a Proved promise with its kernel certificate. The same input gives the same package bytes. "
        + "A Broken verdict outside a test block makes agni build refuse the library with AGNI3630 and write nothing into bin/.";

    private static readonly UTF8Encoding Utf8NoMark = new(false, true);

    private static readonly JsonWriterOptions Layout = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NewLine = "\n",
    };

    public static bool IsLibrary(ProjectPackages? project) =>
        project is not null && string.Equals(project.Project.Kind, ProjectFileReader.LibraryKind, StringComparison.Ordinal);

    public static string? UsageProblem(CommandLineInput input, ProjectPackages? project)
    {
        ArgumentNullException.ThrowIfNull(input);
        bool pack = input.Options.ContainsKey(PackOption);
        if (!IsLibrary(project))
        {
            return pack
                ? $"{DiagnosticCodes.PackNeedsLibrary.Code}: --pack writes a NuGet package of a library, and {(project is null ? "there is no agni.toml beside this file or in a folder above it" : project.ShownPath + " does not say kind = \"library\"")}. Write kind = \"library\" in agni.toml, or build without --pack."
                : null;
        }

        if (project!.Project.Name is null)
        {
            return $"{DiagnosticCodes.LibraryNeedsName.Code}: {project.ShownPath}: kind is \"library\" but there is no name line. Add a line such as name = \"shop\".";
        }

        if (pack && project.Project.Version is null)
        {
            return $"{DiagnosticCodes.LibraryPackNeedsVersion.Code}: {project.ShownPath}: --pack needs the library's version. Add a line such as version = \"1.0.0\".";
        }

        if (pack && (project.Project.Authors is null || project.Project.Description is null))
        {
            string missing = project.Project.Authors is null && project.Project.Description is null ? "an authors line and a description line"
                : project.Project.Authors is null ? "an authors line" : "a description line";
            return $"{DiagnosticCodes.LibraryPackNeedsAuthors.Code}: {project.ShownPath}: --pack needs {missing}. Add lines such as authors = \"Asha Rao\" and description = \"Prices for a small shop.\".";
        }

        return null;
    }

    public static async Task<int> RunAsync(
        SingleFileCommands.SourceInput source, CheckedProgram checkedProgram, CommandLineInput input, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(checkedProgram);
        ArgumentNullException.ThrowIfNull(input);
        ProjectPackages project = ProjectTarget.Project!;
        string folder = Path.Combine(Path.GetDirectoryName(project.FullPath) ?? ".", "bin");
        string state = Path.Combine(Path.GetDirectoryName(folder)!, ".agni");
        string staging = Path.Combine(state, "pack-stage");
        bool msbuild = input.Options.ContainsKey("--msbuild");
        if (!input.Options.ContainsKey(PackOption))
        {
            if (ClearLeftoversBeforeBuild(state, folder, staging) is { } leftover)
            {
                return await SingleFileCommands.ReportInputProblemsAsync(source.Path, [leftover], msbuild, input.Json, output, error, cancellationToken).ConfigureAwait(false);
            }

            return await VerifyAndBuildAsync(source, checkedProgram, input, project, folder, folder, output, error, cancellationToken).ConfigureAwait(false);
        }

        string operation = $"Packing into '{folder}' could not start";
        try
        {
            ProjectLinks.Refuse(Path.Combine(state, "pack.lock"));
            Directory.CreateDirectory(state);
            using var guard = new FileStream(Path.Combine(state, "pack.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            if (ClearPackLeftovers(folder, staging) is { } leftover)
            {
                return await SingleFileCommands.ReportInputProblemsAsync(source.Path, [leftover], msbuild, input.Json, output, error, cancellationToken).ConfigureAwait(false);
            }

            operation = "A file operation failed while verifying or compiling the library for packing";
            try
            {
                return await VerifyAndBuildAsync(source, checkedProgram, input, project, folder, staging, output, error, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                RemoveStaging(staging);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return await SingleFileCommands.ReportInputProblemsAsync(source.Path,
                [$"{operation}: {exception.Message}"],
                msbuild, input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool HasPackLeftovers(string folder, string staging) =>
        Directory.Exists(staging)
        || (Directory.Exists(folder) && Directory.EnumerateDirectories(folder, TransactionPrefix + "*").Any());

    private static string? ClearLeftoversBeforeBuild(string state, string folder, string staging)
    {
        if (!HasPackLeftovers(folder, staging))
        {
            return null;
        }

        FileStream guard;
        try
        {
            ProjectLinks.Refuse(Path.Combine(state, "pack.lock"));
            Directory.CreateDirectory(state);
            guard = new FileStream(Path.Combine(state, "pack.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        using (guard)
        {
            return ClearPackLeftovers(folder, staging);
        }
    }

    private static string? ClearPackLeftovers(string folder, string staging)
    {
        string current = staging;
        try
        {
            if (Directory.Exists(folder))
            {
                foreach (string transaction in Directory.GetDirectories(folder, TransactionPrefix + "*").Order(StringComparer.Ordinal))
                {
                    current = transaction;
                    RecoverLeftover(transaction);
                }
            }

            current = staging;
            DeleteDirectory(staging);
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            string shown = ShownPaths.Relative(current);
            return $"Agni could not clean up '{shown}', left by an interrupted agni build --pack: {exception.Message} "
                + $"Close programs that use files in '{ShownPaths.Relative(folder)}', make '{shown}' writable or move it out of the project folder, then run the build again.";
        }
    }

    private static async Task<int> VerifyAndBuildAsync(
        SingleFileCommands.SourceInput source, CheckedProgram checkedProgram, CommandLineInput input, ProjectPackages project,
        string folder, string staging, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        string name = project.Project.Name!;
        bool json = input.Json;
        bool msbuild = input.Options.ContainsKey("--msbuild");
        if (await SingleFileCommands.RefuseLockedAsync("build", source, checkedProgram, json, output, error, msbuild, cancellationToken).ConfigureAwait(false) is int locked)
        {
            return locked;
        }

        byte[] contract = [];
        LibraryPackageFile[] certificates = [];
        if (!checkedProgram.HasErrors)
        {
            CoreProgram program = await DeepWork.RunAsync(() => LibraryProvided.ForPackageVerification(CoreLowering.Lower(checkedProgram)), cancellationToken).ConfigureAwait(false);
            VerificationReport report = await Counterexamples.VerifyAsync(program, runMain: true, cancellationToken).ConfigureAwait(false);
            if (StrictBuild.IsOn(project)
                && await StrictBuild.RefuseAsync("build", source.Path, checkedProgram, program, report, json, msbuild, output, error, cancellationToken).ConfigureAwait(false) is int strict)
            {
                return strict;
            }

            Diagnostic[] broken = BrokenVerdicts(program, report);
            if (broken.Length > 0)
            {
                return await RefuseBrokenAsync(source.Path, broken, json, msbuild, output, error, cancellationToken).ConfigureAwait(false);
            }

            var files = ProgramCommands.InFileOrder(checkedProgram)
                .Select(file => (file.Tree, ContractsCommand.Sheet(checkedProgram, file, program, report)))
                .ToArray();
            LibraryContract published = LibraryProvided.WithImplementations(LibraryContracts.Build(name, files), program, report);
            if (input.Options.ContainsKey(PackOption) && RecordPackProblem(checkedProgram, published) is { } record)
            {
                return await RefusePackAsync(source.Path, [record], json, msbuild, output, error, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (input.Options.ContainsKey(PackOption)
                && LibraryProvided.UnportablePromises(checkedProgram) is { Count: > 0 } hidden)
            {
                return await RefusePackAsync(source.Path, hidden, json, msbuild, output, error, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (input.Options.ContainsKey(PackOption) && AmbiguousRange(checkedProgram, published) is { } ambiguous)
            {
                return await RefusePackAsync(source.Path, [ambiguous], json, msbuild, output, error, cancellationToken)
                    .ConfigureAwait(false);
            }

            contract = LibraryContracts.Write(published);
            certificates = Certificates(report);
        }

        return await BuildAsync(source, checkedProgram, project, name, folder, staging, contract, certificates, json, msbuild, output, error, cancellationToken)
            .ConfigureAwait(false);
    }

    private const string TransactionPrefix = ".agni-pack-";
    private const string CleanupPrefix = ".agni-pack-cleanup-";

    private static void CopyAllOrNothing(string staging, string folder, IReadOnlyList<string> remove)
    {
        Directory.CreateDirectory(folder);
        string transaction = Path.Combine(folder, TransactionPrefix + Guid.NewGuid().ToString("N"));
        string incoming = Path.Combine(transaction, "incoming");
        string backup = Path.Combine(transaction, "backup");
        var files = Directory.EnumerateFiles(staging).Order(StringComparer.Ordinal)
            .Select(file => (Source: file, Name: Path.GetFileName(file))).ToArray();
        try
        {
            Directory.CreateDirectory(incoming);
            Directory.CreateDirectory(backup);
            foreach (var file in files)
            {
                File.Copy(file.Source, Path.Combine(incoming, file.Name), overwrite: false);
            }

            string outputs = Path.Combine(transaction, "outputs");
            Directory.CreateDirectory(outputs);
            foreach (var file in files)
            {
                File.WriteAllText(Path.Combine(outputs, file.Name), PackFingerprint(file.Source));
            }

            Directory.CreateDirectory(Path.Combine(transaction, "backing-up"));
            foreach (string name in files.Select(static file => file.Name).Concat(remove))
            {
                string target = Path.Combine(folder, name);
                if (File.Exists(target))
                {
                    File.Move(target, Path.Combine(backup, name));
                }
            }

            Directory.CreateDirectory(Path.Combine(transaction, "installing"));
            foreach (var file in files)
            {
                File.Move(Path.Combine(incoming, file.Name), Path.Combine(folder, file.Name));
            }

            FinishPublication(transaction);
        }
        catch (Exception publication) when (publication is IOException or UnauthorizedAccessException)
        {
            try
            {
                RecoverPublication(transaction);
            }
            catch (Exception restore) when (restore is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"Publication failed. Restoring previous outputs failed: {restore.Message} Recovery files are in '{transaction}'.", publication);
            }

            throw;
        }
    }

    private static void RecoverLeftover(string transaction)
    {
        string name = Path.GetFileName(transaction);
        if (name.StartsWith(CleanupPrefix, StringComparison.Ordinal) && Guid.TryParseExact(name[CleanupPrefix.Length..], "N", out _))
        {
            DeleteDirectory(transaction);
        }
        else if (Guid.TryParseExact(name[TransactionPrefix.Length..], "N", out _))
        {
            RecoverPublication(transaction);
        }
    }

    private static void RecoverPublication(string transaction)
    {
        if (!Directory.Exists(transaction))
        {
            return;
        }

        string folder = Path.GetDirectoryName(transaction)!;
        string incoming = Path.Combine(transaction, "incoming");
        string backup = Path.Combine(transaction, "backup");
        string installing = Path.Combine(transaction, "installing");
        if (Directory.Exists(installing))
        {
            foreach (string file in Directory.EnumerateFiles(Path.Combine(transaction, "outputs")))
            {
                string name = Path.GetFileName(file);
                string pending = Path.Combine(incoming, name);
                string target = Path.Combine(folder, name);
                if (!File.Exists(pending) && File.Exists(target))
                {
                    RefuseForeign(target, string.Equals(File.ReadAllText(file), PackFingerprint(target), StringComparison.Ordinal));
                    File.Move(target, pending);
                }
            }

            Directory.Delete(installing);
        }

        if (Directory.Exists(backup))
        {
            bool legacy = !Directory.Exists(Path.Combine(transaction, "backing-up"));
            foreach (string file in Directory.EnumerateFiles(backup))
            {
                string target = Path.Combine(folder, Path.GetFileName(file));
                string pending = Path.Combine(incoming, Path.GetFileName(file));
                if (File.Exists(target) || Directory.Exists(target))
                {
                    RefuseForeign(target, legacy && File.Exists(target) && File.Exists(pending)
                        && File.ReadAllBytes(target).AsSpan().SequenceEqual(File.ReadAllBytes(pending)));
                }

                File.Move(file, target, overwrite: legacy);
            }
        }

        FinishPublication(transaction);
    }

    private static void RefuseForeign(string target, bool writtenByAgni)
    {
        if (!writtenByAgni)
        {
            throw new IOException($"Another program wrote '{ShownPaths.Relative(target)}' after the interrupted build, so Agni left it as it is. Move it out of the output folder or delete it, then build again.");
        }
    }

    private static string PackFingerprint(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return stream.Length.ToString(CultureInfo.InvariantCulture) + " " + Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static void FinishPublication(string transaction)
    {
        string name = Path.GetFileName(transaction);
        string cleanup = Path.Combine(Path.GetDirectoryName(transaction)!, CleanupPrefix + name[TransactionPrefix.Length..]);
        Directory.Move(transaction, cleanup);
        RemoveStaging(cleanup);
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private static void RemoveStaging(string staging)
    {
        try
        {
            DeleteDirectory(staging);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return;
        }
    }

    private static async Task<int> BuildAsync(
        SingleFileCommands.SourceInput source, CheckedProgram checkedProgram, ProjectPackages project, string name, string folder, string staging,
        byte[] contract, LibraryPackageFile[] certificates, bool json, bool msbuild, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        bool pack = !string.Equals(staging, folder, StringComparison.Ordinal);
        var library = new LibraryOutput(name, [new EmbeddedResource(LibraryAssemblies.ContractResourceName, [.. contract])]);
        var options = new CompileOptions
        {
            NamespaceName = ProjectTarget.Namespace,
            Library = library,
            RuntimeFolder = pack ? folder : null,
            WritePublishManifest = msbuild,
        };
        CompileResult result = await AgniCompiler.CompileAsync(
            checkedProgram, staging, ProjectTarget.Current, options, SingleFileCommands.CompileRoot(), allowLibrary: true, cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            if (msbuild)
            {
                return await SingleFileCommands.ReportBuildResultAsync(source.Path, result, error, cancellationToken).ConfigureAwait(false);
            }

            return await SingleFileCommands.ReportRefusedAsync("build", source.Path, result, json, output, error, cancellationToken).ConfigureAwait(false);
        }

        ProgramFiles built = result.Files!;
        string? runtimeLibraryPath = result.RuntimeLibraryPath;
        string? packagePath = null;
        if (pack)
        {
            try
            {
                string stagedPackage = await WritePackageAsync(project, name, checkedProgram, built.ProgramPath, staging, result.DirectDatabasePackages, certificates, cancellationToken).ConfigureAwait(false);
                (IReadOnlyList<string> problems, IReadOnlyList<Diagnostic> diagnostics) =
                    await CheckPackImportAsync(project, checkedProgram, stagedPackage, built.ProgramPath, cancellationToken).ConfigureAwait(false);
                if (diagnostics.Count > 0)
                {
                    return await RefusePackAsync(source.Path, diagnostics, json, msbuild, output, error, cancellationToken).ConfigureAwait(false);
                }

                if (problems.Count > 0)
                {
                    return await SingleFileCommands.ReportInputProblemsAsync(source.Path, problems, msbuild, json, output, error, cancellationToken)
                        .ConfigureAwait(false);
                }

                string[] databaseFiles = [.. result.LibraryFiles.Where(static file => HandleLibrary.IsBundled(Path.GetFileNameWithoutExtension(file)))];
                IReadOnlyList<string> remove = await AgniCompiler.UnusedDatabaseFilesAsync(folder,
                    Path.GetFileNameWithoutExtension(built.ProgramPath) + ".agni-database", databaseFiles, cancellationToken).ConfigureAwait(false);
                CopyAllOrNothing(staging, folder, remove);

                string Moved(string path) => Path.Combine(folder, Path.GetFileName(path));
                built = new ProgramFiles(Moved(built.ProgramPath), Moved(built.PdbPath), Moved(built.RuntimeConfigPath));
                runtimeLibraryPath = runtimeLibraryPath is null ? null : Moved(runtimeLibraryPath);
                packagePath = Moved(stagedPackage);
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or System.Xml.XmlException)
            {
                return await SingleFileCommands.ReportInputProblemsAsync(source.Path, [$"The package could not be written into '{folder}': {exception.Message}"], msbuild, json, output, error, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        if (msbuild)
        {
            string entryName = ShownPaths.Slashes(Path.GetFileName(source.Path));
            string builtShown = ShownPaths.Relative(built.ProgramPath);
            await output.WriteLineAsync($"Built the library {name} from {entryName} into {builtShown}.".AsMemory(), cancellationToken).ConfigureAwait(false);
            await PackageRestore.WriteSecurityWarningsAsync(project.SecurityWarnings, error, cancellationToken).ConfigureAwait(false);
            return await SingleFileCommands.ReportBuildResultAsync(source.Path, result, error, cancellationToken).ConfigureAwait(false);
        }

        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "build", source.Path, "built", ExitCodes.Success, result.Diagnostics, result.Problems, w =>
            {
                w.WriteString("kind", ProjectFileReader.LibraryKind);
                w.WriteString("outputFolder", folder);
                w.WriteStartObject("files");
                w.WriteString("library", built.ProgramPath);
                w.WriteString("debug", built.PdbPath);
                w.WriteString("runtimeLibrary", runtimeLibraryPath);
                if (packagePath is not null)
                {
                    w.WriteString("package", packagePath);
                }

                w.WriteEndObject();
                PackageRestore.WriteSecurityWarnings(project.SecurityWarnings, w);
            }, cancellationToken).ConfigureAwait(false);
            return ExitCodes.Success;
        }

        await SingleFileCommands.WriteDiagnosticsAsync(error, result.Diagnostics, result.Problems, cancellationToken).ConfigureAwait(false);
        await PackageRestore.WriteSecurityWarningsAsync(project.SecurityWarnings, error, cancellationToken).ConfigureAwait(false);
        string shown = ShownPaths.Relative(built.ProgramPath);
        await output.WriteLineAsync($"Built the library {name} into {shown}.".AsMemory(), cancellationToken).ConfigureAwait(false);
        if (packagePath is not null)
        {
            string shownPackage = ShownPaths.Relative(packagePath);
            await output.WriteLineAsync($"Packed {name} {project.Project.Version} into {shownPackage}.".AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return ExitCodes.Success;
    }

    private static Diagnostic? AmbiguousRange(CheckedProgram program, LibraryContract contract)
    {
        var names = new HashSet<string>(contract.Types.Where(static t => t.Kind == "range").Select(static t => t.Name), StringComparer.Ordinal);
        foreach (CheckedFile file in ProgramCommands.InFileOrder(program))
        {
            if (file.RangeTypes.FirstOrDefault(r => !r.IsPublic && names.Contains(r.Name)) is { Declaration: { } declaration } hidden)
            {
                return At(file, declaration.Span,
                    $"The contract of {contract.Library} cannot be imported. The public range type '{hidden.Name}' shares its name with a private range declaration in another file.");
            }
        }

        return null;
    }

    private static Diagnostic? RecordPackProblem(CheckedProgram program, LibraryContract contract)
    {
        var names = new Dictionary<string, (MemberFunction Member, CheckedFile File)>(StringComparer.Ordinal);
        var functions = contract.Functions.ToLookup(static function => function.Name, StringComparer.Ordinal);
        var types = new HashSet<string>(contract.Types.Select(static type => type.Name).Concat(contract.Interfaces.Select(static iface => iface.Name)), StringComparer.Ordinal);
        foreach (CheckedFile file in ProgramCommands.InFileOrder(program))
        {
            IEnumerable<MemberFunction> methods = file.DataTypes.Where(static type => type.IsPublic && !type.IsKeeper && !type.IsChoice)
                .SelectMany(static type => type.Members).Where(static member => member.Function.IsPublic);
            foreach (MemberFunction member in methods)
            {
                string name = member.QualifiedName;
                string clrName = CodeGenerator.PublicRecordFunctionName(name);
                if (names.TryGetValue(clrName, out var other) && other.Member.QualifiedName != name)
                {
                    return At(file, member.Declaration.Span, LibraryImports.RecordNameClash(Describe(other.Member.QualifiedName, other.File, other.Member.Declaration.Span),
                        Describe(name, file, member.Declaration.Span), clrName));
                }

                names.TryAdd(clrName, (member, file));
                foreach (LibraryFunction function in functions[name])
                {
                    try
                    {
                        LibraryImports.ParseFunction(function, types);
                    }
                    catch (InvalidDataException exception)
                    {
                        string message = new FunctionSyntax(member.Declaration) switch
                        {
                            { IsMutating: true } => $"Packages cannot expose mutating record functions. Remove 'pub' from '{name}', or make it a non-mutating 'pub fn'.",
                            { IsAsync: true } => $"Packages cannot expose async record functions. Remove 'pub' from '{name}', or make it synchronous.",
                            { GenericParameters: not null } => $"Packages cannot expose generic record functions. Remove 'pub' from '{name}', or give it a signature without type parameters.",
                            _ => $"Cannot pack '{name}'. {exception.Message} Remove 'pub', or use a signature and promises supported by packages.",
                        };
                        return At(file, member.Declaration.Span, message);
                    }
                }

                foreach (PromiseSyntax promise in new FunctionSyntax(member.Declaration).Promises)
                {
                    Symbol? hidden = promise.Node.DescendantNodesAndSelf().Select(file.SymbolOf)
                        .FirstOrDefault(static symbol => symbol is
                            FunctionSymbol { IsPublic: false, Declaration: not null } or
                            CaseSymbol { Owner.IsPublic: false, Declaration: not null } or
                            DataTypeSymbol { IsPublic: false, Declaration: not null } or
                            RangeTypeSymbol { IsPublic: false, Declaration: not null });
                    if (hidden is not null)
                    {
                        string kind = hidden is FunctionSymbol ? "function" : "declaration";
                        string fix = hidden is CaseSymbol choice ? choice.Owner.Name : hidden.Name;
                        return At(file, promise.Node.Span,
                            $"A promise of '{name}' uses the private {kind} '{hidden.Name}', which package users cannot see. "
                            + $"Make '{fix}' pub, or write the promise without it.");
                    }
                }
            }
        }

        return null;
    }

    private static Diagnostic At(CheckedFile file, TextSpan span, string message) =>
        new(DiagnosticCodes.LibraryImportInvalid.Code, Severity.Error, message, new SourceLocation(file.Tree.File, span));

    private static string Describe(string name, CheckedFile file, TextSpan span) =>
        string.Create(CultureInfo.InvariantCulture,
            $"{name} at {ShownPaths.Source(file.Tree.File.Path)}:{file.Tree.File.GetLine(span.Start)}");

    private static List<(string Name, SourceLocation Location)> FindEntryDeclarations(CheckedProgram program, string member, string clrName)
    {
        var matches = new List<(string, SourceLocation)>();
        foreach (CheckedFile file in ProgramCommands.InFileOrder(program))
        {
            matches.AddRange(file.Functions.Where(f => f.IsPublic && (f.Name == clrName || f.Name == member) && f.Declaration is not null)
                .Select(f => (f.Name, new SourceLocation(file.Tree.File, f.Declaration!.Span))));
            matches.AddRange(file.DataTypes.Where(static t => !t.IsKeeper && !t.IsChoice).SelectMany(static t => t.Members)
                .Where(m => m.Function.IsPublic && (m.QualifiedName == member || CodeGenerator.PublicRecordFunctionName(m.QualifiedName) == clrName))
                .Select(m => (m.QualifiedName, new SourceLocation(file.Tree.File, m.Declaration.Span))));
        }

        return matches;
    }

    private static async Task<(IReadOnlyList<string> Problems, IReadOnlyList<Diagnostic> Diagnostics)> CheckPackImportAsync(
        ProjectPackages project, CheckedProgram program, string archive, string dll, CancellationToken cancellationToken)
    {
        LibraryPackageRead read = await DeepWork.RunAsync(() => LibraryPackages.Read(archive), cancellationToken).ConfigureAwait(false);
        if (!read.IsValid)
        {
            return (read.Problems, []);
        }

        LibraryPackage package = read.Package!;
        PackageContractModule[] dependencies = [.. project.Contracts.Select(static c => c.Module)];
        var direct = package.Dependencies.Select(static d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        PackageContractModule contract;
        List<(string Name, SourceLocation Location)> entries = [];
        try
        {
            contract = LibraryImports.Module(package.Id, package.Version, dll, package.Contract,
                dependencies.Where(m => direct.Contains(m.Package)).ToDictionary(static m => m.Alias, StringComparer.Ordinal),
                (member, clrName) =>
                {
                    entries = FindEntryDeclarations(program, member, clrName);
                    if (entries.Count < 2)
                    {
                        return null;
                    }

                    IEnumerable<string> matches = entries.Select(static entry => string.Create(CultureInfo.InvariantCulture,
                        $"{entry.Name} at {ShownPaths.Source(entry.Location.File.Path)}:{entry.Location.Start.Line}:{entry.Location.Start.Column}"));
                    return $"The public function '{member}' has no unique DLL entry. These functions share the entry name: {string.Join(", ", matches)}. Rename one of the functions, then pack again.";
                });
        }
        catch (InvalidDataException exception)
        {
            string message = $"The contract of {package.Id} {package.Version} cannot be imported. {exception.Message}";
            return entries.Count > 1
                ? ([], [.. entries.Select(entry => new Diagnostic(DiagnosticCodes.LibraryImportInvalid.Code, Severity.Error, message, entry.Location))])
                : ([$"{DiagnosticCodes.LibraryImportInvalid.Code}: {message}"], []);
        }

        CheckedProgram imported = await ProgramLoader.LoadAsync("package_check.agni", string.Empty, cancellationToken, contracts: [.. dependencies, contract]).ConfigureAwait(false);
        CheckedFile file = imported.Files[PackageContractModule.ModuleName(contract.Alias)];
        if (file.HasErrors)
        {
            return ([LibraryImports.CheckProblem(contract, file)], []);
        }

        return (await AgniCompiler.CheckLibraryLinksAsync(imported, ProjectTarget.Current, SingleFileCommands.CompileRoot(), cancellationToken, dll).ConfigureAwait(false), []);
    }

    internal static Diagnostic[] BrokenVerdicts(CoreProgram program, VerificationReport report)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(report);
        var found = new List<Diagnostic>();
        void Add(string function, string what, TextSpan span, Counterexample? broken)
        {
            if (broken is null)
            {
                return;
            }

            SourceFile file = program.SourceAt(span);
            int start = Math.Clamp(program.LocalOffset(span.Start, span), 0, file.Text.Length);
            int length = Math.Clamp(span.Length, 0, file.Text.Length - start);
            string message = $"The library is not built: in {program.ShownName(function)}, {what} is Broken, "
                + $"for example by {VerifyCommand.Inputs(broken)}. Fix the function or its promise, then build again.";
            found.Add(new Diagnostic(DiagnosticCodes.LibraryPromiseBroken.Code, Severity.Error, message, new SourceLocation(file, new TextSpan(start, length))));
        }

        foreach (PromiseVerdict promise in report.Promises)
        {
            Add(promise.Function, "the promise '" + promise.Promise.Text + "'", promise.Promise.Span, promise.Counterexample);
        }

        foreach (LoopVerdict loop in report.Loops)
        {
            Add(loop.Function, "the loop promise '" + loop.Promise.Text + "'", loop.Promise.Span, loop.Counterexample);
        }

        foreach (AssertVerdict assert in report.Asserts.Concat(report.RangeFits))
        {
            Add(assert.Function, "the check " + VerifyCommand.AssertText(program, assert), assert.Check.Span, assert.Counterexample);
        }

        foreach (KeeperVerdict keeper in report.Keepers)
        {
            Add(keeper.Function, "the keeper rule " + keeper.Shown + " at " + Verifier.Where(program, keeper.Check.Span), keeper.Check.Span, keeper.Counterexample);
        }

        foreach (OverflowVerdict overflow in report.Overflows)
        {
            Add(overflow.Function, "the arithmetic check " + VerifyCommand.OverflowText(program, overflow), overflow.Operation.Span, overflow.Counterexample);
        }

        return [.. found];
    }

    private static Task<int> RefusePackAsync(
        string path, IReadOnlyList<Diagnostic> diagnostics, bool json, bool msbuild, TextWriter output, TextWriter error, CancellationToken cancellationToken) =>
        RefuseAsync(path, diagnostics, ExitCodes.Usage, json, msbuild, output, error, cancellationToken);

    private static Task<int> RefuseBrokenAsync(
        string path, Diagnostic[] broken, bool json, bool msbuild, TextWriter output, TextWriter error, CancellationToken cancellationToken) =>
        RefuseAsync(path, broken, ExitCodes.Failures, json, msbuild, output, error, cancellationToken);

    private static async Task<int> RefuseAsync(
        string path, IReadOnlyList<Diagnostic> diagnostics, int exitCode, bool json, bool msbuild, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (msbuild)
        {
            await SingleFileCommands.WriteBuildDiagnosticsAsync(error, path, diagnostics, [], cancellationToken).ConfigureAwait(false);
        }
        else if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "build", path, exitCode == ExitCodes.Usage ? "usage-error" : "errors", exitCode, diagnostics, [], _ => { }, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
            await error.WriteLineAsync(SingleFileCommands.Summary(path, diagnostics, []).AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return exitCode;
    }

    private static async Task<string> WritePackageAsync(
        ProjectPackages project, string name, CheckedProgram checkedProgram, string libraryPath, string folder, IReadOnlyList<string> databasePackages, LibraryPackageFile[] certificates, CancellationToken cancellationToken)
    {
        string version = project.Project.Version!;
        byte[] library = await File.ReadAllBytesAsync(libraryPath, cancellationToken).ConfigureAwait(false);
        string runtimeVersion = RuntimeVersion();
        LibraryPackageDependency[] dependencies =
        [
            new("Agni.Runtime", runtimeVersion),
            .. databasePackages.Select(package => new LibraryPackageDependency(package, "[" + runtimeVersion + "]")),
            .. project.Project.Packages.Select(p => new LibraryPackageDependency(p.Name,
                project.Contracts.Any(c => string.Equals(c.Module.Package, p.Name, StringComparison.OrdinalIgnoreCase))
                    ? "[" + p.Version + "]" : p.Version))
                .OrderBy(static d => d.Id, StringComparer.OrdinalIgnoreCase),
        ];
        LibraryPackageFile[] sources = [.. ProgramCommands.InFileOrder(checkedProgram)
            .Select(static file => new LibraryPackageFile(Path.GetFileName(ShownPaths.Source(file.Tree.File.Path)), file.Tree.File.Text))];
        byte[] package = LibraryPackages.Write(new LibraryPackageContent(
            name, version, ProjectTarget.Current.Moniker, dependencies, [.. library], sources, certificates)
        {
            Authors = project.Project.Authors,
            Description = project.Project.Description,
            License = project.Project.License,
            Repository = project.Project.Repository,
        });
        string path = Path.Combine(folder, LibraryPackages.FileName(name, version));
        await File.WriteAllBytesAsync(path, package, cancellationToken).ConfigureAwait(false);
        return path;
    }

    public static string RuntimeVersion()
    {
        Assembly runtime = typeof(Agni.Runtime.SourceLocation).Assembly;
        string? informational = runtime.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrEmpty(informational))
        {
            int metadata = informational.IndexOf('+', StringComparison.Ordinal);
            return metadata < 0 ? informational : informational[..metadata];
        }

        Version version = runtime.GetName().Version ?? new Version(1, 0, 0);
        return string.Create(CultureInfo.InvariantCulture, $"{version.Major}.{version.Minor}.{Math.Max(version.Build, 0)}");
    }

    internal static LibraryPackageFile[] Certificates(VerificationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var files = new SortedDictionary<string, LibraryPackageFile>(StringComparer.Ordinal);
        foreach (PromiseVerdict verdict in report.Promises.Where(static p => p.Proved && !p.IsTwin))
        {
            CorePromise promise = verdict.Promise;
            IEnumerable<ObligationResult> goals = report.Results.Where(r => r.Proved && r.Certificate is not null
                && string.Equals(r.Obligation.Helper, promise.Helper, StringComparison.Ordinal)
                && (promise.Kind == CorePromiseKind.Ensures
                    ? r.Obligation.Kind == ObligationKind.Ensures && string.Equals(r.Obligation.Function, verdict.Function, StringComparison.Ordinal)
                    : r.Obligation.Kind == ObligationKind.Requires));
            foreach (ObligationResult goal in goals)
            {
                string[] assumptions = [.. goal.Obligation.Assumptions.Select(static a => a.Text)];
                string hash = Convert.ToHexStringLower(SHA256.HashData(Utf8NoMark.GetBytes(goal.Obligation.Goal.Text + "\n" + string.Join("\n", assumptions))))[..16];
                string fileName = Safe(verdict.Function) + "-" + (promise.Kind == CorePromiseKind.Ensures ? "ensures" : "requires") + "-" + hash + ".json";
                files.TryAdd(fileName, new LibraryPackageFile(fileName, CertificateText(verdict, goal, assumptions)));
            }
        }

        return [.. files.Values];
    }

    private static string CertificateText(PromiseVerdict verdict, ObligationResult goal, string[] assumptions)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, Layout))
        {
            writer.WriteStartObject();
            writer.WriteNumber("formatVersion", 1);
            writer.WriteString("function", verdict.Function);
            writer.WriteString("promise", verdict.Promise.Text);
            writer.WriteString("goal", goal.Obligation.Goal.Text);
            writer.WriteStartArray("assumptions");
            foreach (string assumption in assumptions)
            {
                writer.WriteStringValue(assumption);
            }

            writer.WriteEndArray();
            writer.WriteString("certificate", goal.Certificate);
            writer.WriteEndObject();
        }

        buffer.WriteByte((byte)'\n');
        return Utf8NoMark.GetString(buffer.ToArray());
    }

    private static string Safe(string name)
    {
        var text = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            text.Append(char.IsAsciiLetterOrDigit(c) || c is '_' or '.' ? c : '_');
        }

        return text.ToString();
    }
}
