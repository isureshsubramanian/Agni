using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;

namespace Agni.Cli;

internal sealed record UsedLibrary(PackageContractModule Module, LibraryContract Contract, string Archive, string RuntimePath);

internal static class LibraryImports
{
    public static (IReadOnlyList<UsedLibrary> Libraries, IReadOnlyList<string> Problems) Read(
        IEnumerable<RestoredPackage> packages, string path, IEnumerable<RestoredPackage>? reached = null)
    {
        var problems = new List<string>();
        var found = new Dictionary<string, (RestoredPackage Package, string Dll, LibraryContract Contract)>(StringComparer.Ordinal);
        var available = new Dictionary<string, RestoredPackage>(StringComparer.Ordinal);
        foreach (RestoredPackage package in reached ?? [])
        {
            available.TryAdd(package.Name.ToLowerInvariant(), package);
        }

        var pending = new Queue<RestoredPackage>(packages);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (pending.TryDequeue(out RestoredPackage? package))
        {
            if (!seen.Add(package.Name))
            {
                continue;
            }

            try
            {
                if (ReadOne(package, path, problems) is not { } one)
                {
                    continue;
                }

                string alias = Alias(package.Name);
                if (!found.TryAdd(alias, (package, one.Dll, one.Contract)))
                {
                    throw new InvalidDataException($"Another library already uses the alias '{alias}'.");
                }

                foreach (string used in DependencyAliases(package))
                {
                    if (available.TryGetValue(used, out RestoredPackage? dependency) && !seen.Contains(dependency.Name))
                    {
                        pending.Enqueue(dependency);
                    }
                }
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or BadImageFormatException)
            {
                problems.Add(PackageLock.Problem(DiagnosticCodes.LibraryImportInvalid, path, 1,
                    $"The contract of {package.Name} {package.Version} cannot be imported. {exception.Message}"));
            }
        }

        var libraries = new List<UsedLibrary>();
        var built = new Dictionary<string, PackageContractModule>(StringComparer.Ordinal);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        void Build(string alias)
        {
            if (built.ContainsKey(alias) || !found.TryGetValue(alias, out var entry))
            {
                return;
            }

            if (!visiting.Add(alias))
            {
                throw new InvalidDataException($"The packages depend on each other in a circle through '{alias}'.");
            }

            string[] dependencies = [.. DependencyAliases(entry.Package).Where(u => u != alias && found.ContainsKey(u)).Order(StringComparer.Ordinal)];
            foreach (string used in dependencies)
            {
                Build(used);
            }

            PackageContractModule module = Module(entry.Package.Name, entry.Package.Version, entry.Dll, entry.Contract,
                dependencies.ToDictionary(static u => u, u => built[u], StringComparer.Ordinal));
            built.Add(alias, module);
            libraries.Add(new UsedLibrary(module, entry.Contract, entry.Package.Archive, entry.Dll));
        }

        foreach (string alias in found.Keys.Order(StringComparer.Ordinal))
        {
            try
            {
                Build(alias);
            }
            catch (InvalidDataException exception)
            {
                var entry = found[alias];
                problems.Add(PackageLock.Problem(DiagnosticCodes.LibraryImportInvalid, path, 1,
                    $"The contract of {entry.Package.Name} {entry.Package.Version} cannot be imported. {exception.Message}"));
                return (libraries, problems);
            }
        }

        return ([.. libraries.Select(library => library with { Module = WithAssumable(library.Module, built.Values) })], problems);
    }

    internal static PackageContractModule WithAssumable(PackageContractModule module, IEnumerable<PackageContractModule> loaded)
    {
        PackageContractModule[] all = [.. loaded];
        var assumable = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        foreach ((string member, IReadOnlyList<string> texts) in module.InterfaceEnsures)
        {
            var kept = new HashSet<string>(texts, StringComparer.Ordinal);
            int dot = member.LastIndexOf('.');
            string qualified = module.Alias + "." + member[..dot];
            foreach (PackageInterfaceProvider provider in all.SelectMany(static m => m.Providers)
                .Where(p => p.Interface == qualified && p.Member == member[(dot + 1)..]))
            {
                kept.IntersectWith(provider.Proved);
            }

            if (all.Any(m => m.ExternalInterfaces.Contains(qualified, StringComparer.Ordinal)))
            {
                kept.Clear();
            }

            assumable[member] = kept;
        }

        return module with { AssumableInterfaceEnsures = assumable };
    }

    private static (string Dll, LibraryContract Contract)? ReadOne(RestoredPackage package, string path, List<string> problems)
    {
        (string Dll, LibraryContract Contract)? found = null;
        foreach (string dll in package.Runtime)
        {
            LibraryContractRead read = LibraryAssemblies.ReadContract(dll);
            if (read.Problems.All(static p => p.StartsWith(DiagnosticCodes.LibraryContractMissing.Code, StringComparison.Ordinal)) && read.Contract is null)
            {
                continue;
            }

            if (!read.IsValid)
            {
                problems.AddRange(read.Problems.Select(p => p + $" ({package.Name} {package.Version}, {ShownPaths.Slashes(path)})"));
                continue;
            }

            if (found is not null)
            {
                throw new InvalidDataException("More than one runtime DLL has an Agni contract.");
            }

            found = (dll, read.Contract!);
        }

        return found;
    }

    private static IEnumerable<string> DependencyAliases(RestoredPackage package) =>
        package.Dependencies.Select(static d => d.ToLowerInvariant()).Where(IsAlias).Distinct(StringComparer.Ordinal);

    private static bool IsAlias(string alias) =>
        alias.Length > 0 && char.IsAsciiLetterLower(alias[0]) && alias.All(static c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_')
        && !alias.Contains("__", StringComparison.Ordinal) && !alias.EndsWith('_');

    internal static string Alias(string package)
    {
        string alias = package.ToLowerInvariant();
        if (alias.Length == 0 || !char.IsAsciiLetterLower(alias[0]) || alias.Any(static c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '_')
            || alias.Contains("__", StringComparison.Ordinal) || alias.EndsWith('_'))
        {
            throw new InvalidDataException($"'{package}' does not give a valid Agni module name.");
        }

        return alias;
    }

    private static string RewriteTypes(string source, Func<string?, string, string?> qualify)
    {
        SyntaxTree tree = Parser.Parse(new SourceFile("contract.agni", source));
        var result = new StringBuilder(source.Length);
        int copied = 0;
        foreach (SyntaxNode type in tree.Root.DescendantNodesAndSelf().Where(static node => node.Kind == SyntaxKind.TypeReference))
        {
            SyntaxToken[] tokens = [.. type.ChildTokens()];
            if (tokens is [var module, { Kind: TokenKind.Dot }, { Kind: TokenKind.TypeName } name, ..]
                && qualify(tree.TextOf(module), tree.TextOf(name)) is { } replacement)
            {
                result.Append(source, copied, module.Span.Start - copied).Append(replacement);
                copied = name.Span.End;
            }
            else if (tokens is [{ Kind: TokenKind.TypeName } own, ..] && qualify(null, tree.TextOf(own)) is { } qualified)
            {
                result.Append(source, copied, own.Span.Start - copied).Append(qualified);
                copied = own.Span.End;
            }
        }

        return result.Append(source, copied, source.Length - copied).ToString();
    }

    internal static PackageContractModule Module(string package, string version, string dll, LibraryContract contract,
        IReadOnlyDictionary<string, PackageContractModule>? dependencies = null, Func<string, string, string?>? describeEntryClash = null)
    {
        string alias = Alias(package);
        if (contract.ExternalInterfaces is null)
        {
            throw new InvalidDataException("The library has no checked interface coverage. Rebuild it with agni build --pack.");
        }
        dependencies ??= new Dictionary<string, PackageContractModule>(StringComparer.Ordinal);
        using var pe = new PEReader(File.OpenRead(dll));
        MetadataReader metadata = pe.GetMetadataReader();
        string assembly = metadata.GetString(metadata.GetAssemblyDefinition().Name);
        var functions = new Dictionary<string, PackageContractFunction>(StringComparer.Ordinal);
        var source = new StringBuilder();
        var declarations = new Dictionary<string, (string Header, IReadOnlyList<string> Fields, List<string> Methods, IReadOnlyList<string> Provided, IReadOnlyList<LibraryFunction> Proofs)>(StringComparer.Ordinal);
        var providers = new List<PackageInterfaceProvider>();
        var interfaceEnsures = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var interfaceLabels = new Dictionary<string, FunctionLabels>(StringComparer.Ordinal);
        var types = new Dictionary<string, PackageContractType>(StringComparer.Ordinal);
        var namesInContract = new HashSet<string>(StringComparer.Ordinal);
        var interfaceMembers = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (LibraryInterface iface in contract.Interfaces)
        {
            if (!namesInContract.Add(iface.Name))
            {
                throw new InvalidDataException($"The public type '{iface.Name}' is declared more than once.");
            }
        }

        foreach (LibraryType data in contract.Types)
        {
            if (!namesInContract.Add(data.Name))
            {
                throw new InvalidDataException($"The public type '{data.Name}' is declared more than once.");
            }
        }

        var usable = new HashSet<string>(namesInContract, StringComparer.Ordinal);
        foreach ((string used, PackageContractModule dependency) in dependencies)
        {
            foreach (string type in dependency.PublicTypes)
            {
                usable.Add(used + "." + type);
            }
        }

        foreach (LibraryInterface iface in contract.Interfaces)
        {
            source.Append(InterfaceSource(iface, usable)).Append('\n');
            interfaceMembers.Add(iface.Name, [.. iface.Members.Select(static m => m.Header)]);
            foreach (LibraryFunction member in iface.Members)
            {
                if (member.Labels is { } labels)
                {
                    interfaceLabels[iface.Name + "." + member.Name[(member.Name.LastIndexOf('.') + 1)..]] = labels;
                }

                interfaceEnsures[iface.Name + "." + member.Name[(member.Name.LastIndexOf('.') + 1)..]] =
                    [.. member.Promises.Where(static p => p.Kind == "ensures" && p.Verdict == Verdict.Proved && p.Broken is null).Select(static p => p.Text)];
            }
            string[] found = [.. metadata.TypeDefinitions.Select(metadata.GetTypeDefinition)
                .Where(t => (t.Attributes & TypeAttributes.Interface) != 0 && IsVisible(metadata, t)
                    && metadata.GetString(t.Name) is var clrName && (clrName == iface.Name || clrName.EndsWith("." + iface.Name, StringComparison.Ordinal)))
                .Select(t => FullName(metadata, t))];
            if (found.Length != 1 || !types.TryAdd(iface.Name, new PackageContractType(assembly, found[0])))
            {
                throw new InvalidDataException($"The public interface '{iface.Name}' is missing from the DLL or is there more than once.");
            }
        }

        foreach (LibraryType data in contract.Types)
        {
            if (data.Kind == "range")
            {
                AppendRange(source, data);
                continue;
            }

            string text = data.Header + " {\n" + string.Concat(data.Members.Select(static m => "    " + m + "\n")) + "}\n\n";
            SyntaxTree parsed = Parser.Parse(new SourceFile("contract.agni", text));
            if (parsed.Diagnostics.Any(static d => d.Severity == Severity.Error)
                || new FileSyntax(parsed.Root).Items.ToArray() is not [var item]
                || item.Kind != (data.Kind == "record" ? SyntaxKind.RecordDeclaration : SyntaxKind.ChoiceDeclaration)
                || item.ChildToken(TokenKind.PubKeyword) is null
                || item.ChildNode(SyntaxKind.GenericParameterList) is not null
                || item.ChildNodes().Any(n => n.Kind is not (SyntaxKind.RecordBody or SyntaxKind.ChoiceBody)
                    && !(n.Kind == SyntaxKind.ProvidedInterfaces && data.Kind == "record"))
                || !parsed.Root.ChildNodes().All(n => ReferenceEquals(n, item))
                || item.ChildTokens().FirstOrDefault(static t => t.Kind == TokenKind.TypeName) is not { } token
                || parsed.TextOf(token) != data.Name
                || item.ChildNodes().Where(static n => n.Kind is SyntaxKind.RecordBody or SyntaxKind.ChoiceBody)
                    .SelectMany(static n => n.ChildNodes()).Any(static n => n.Kind is not (SyntaxKind.Field or SyntaxKind.ChoiceCase)))
            {
                Diagnostic? error = parsed.Diagnostics.FirstOrDefault(static d => d.Severity == Severity.Error);
                string part = error is null ? data.Header : parsed.File.GetLineText(error.Location.Start.Line).Trim();
                throw new InvalidDataException($"The type '{data.Name}' cannot be imported at '{part}'. {error?.Message}");
            }

            string[] provided = item.ChildNode(SyntaxKind.ProvidedInterfaces) is { } list
                ? [.. new ProvidedInterfacesSyntax(list).Types.Select(t => parsed.TextOf(t).Trim())]
                : [];
            TypeDefinition[] definitions = [.. metadata.TypeDefinitions.Select(metadata.GetTypeDefinition)
                .Where(t => (t.Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.NestedPublic
                    && metadata.StringComparer.Equals(t.Name, data.Name))];
            if (definitions is not [var definition] || types.ContainsKey(data.Name))
            {
                throw new InvalidDataException($"The public type '{data.Name}' is missing from the DLL or is there more than once.");
            }

            TypeDefinition parent = metadata.GetTypeDefinition(definition.GetDeclaringType());
            string prefix = data.Name + ".";
            var privateFunctions = new HashSet<string>(StringComparer.Ordinal);
            if (data.Kind == "record")
            {
                foreach (MethodDefinition method in parent.GetMethods().Select(metadata.GetMethodDefinition))
                {
                    if ((method.Attributes & (MethodAttributes.MemberAccessMask | MethodAttributes.Static)) == (MethodAttributes.Assembly | MethodAttributes.Static)
                        && metadata.GetString(method.Name) is string methodName && methodName.StartsWith(prefix, StringComparison.Ordinal))
                    {
                        privateFunctions.Add(methodName[prefix.Length..]);
                    }
                }
            }

            types.Add(data.Name, new PackageContractType(assembly, FullName(metadata, definition)) { PrivateFunctions = privateFunctions });
            declarations.Add(data.Name, (data.Header, data.Members, [], provided, data.Provides));
        }

        var duplicates = contract.Functions.GroupBy(static f => f.Name, StringComparer.Ordinal).FirstOrDefault(static g => g.Count() > 1);
        if (duplicates is not null)
        {
            throw new InvalidDataException($"'{duplicates.Key}' is declared pub in more than one file of the library. Give each public function its own name.");
        }

        var recordNames = contract.Functions.Where(static function => function.Name.Contains('.', StringComparison.Ordinal))
            .ToLookup(static function => CodeGenerator.PublicRecordFunctionName(function.Name), StringComparer.Ordinal);
        foreach (LibraryFunction function in contract.Functions)
        {
            SyntaxTree tree = ParseFunction(function, usable);
            var syntax = new FunctionSyntax(new FileSyntax(tree.Root).Items.Single());
            string name = tree.TextOf(syntax.Name);
            int dot = function.Name.IndexOf('.', StringComparison.Ordinal);
            string? dataOwner = dot < 0 ? null : function.Name[..dot];
            string member = function.Name;
            var promises = syntax.Promises.Zip(function.Promises, (written, saved) =>
                (saved.Kind, saved.Verdict, saved.Broken, Text: saved.Kind + " " + Formatter.OneLine(tree, written.Condition!)));
            string[] proved = [.. promises.GroupBy(static p => p.Text)
                .Where(static group => group.All(static p => p.Kind == "ensures" && p.Verdict == Verdict.Proved && p.Broken is null))
                .Select(static group => group.Key)];
            if (dataOwner is not null && !declarations.ContainsKey(dataOwner))
            {
                throw new InvalidDataException($"The owner of '{member}' is absent from the contract.");
            }

            string clrName = dataOwner is null ? member : CodeGenerator.PublicRecordFunctionName(member);
            (string Owner, string Name)[] entries = [.. metadata.TypeDefinitions.Select(metadata.GetTypeDefinition)
                .Where(static t => (t.Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.Public)
                .SelectMany(t => t.GetMethods().Select(metadata.GetMethodDefinition)
                    .Where(m => (metadata.StringComparer.Equals(m.Name, clrName) || metadata.StringComparer.Equals(m.Name, member))
                        && (m.Attributes & (MethodAttributes.MemberAccessMask | MethodAttributes.Static)) == (MethodAttributes.Public | MethodAttributes.Static))
                    .Select(m => (t.Namespace.IsNil ? metadata.GetString(t.Name) : metadata.GetString(t.Namespace) + "." + metadata.GetString(t.Name),
                        metadata.GetString(m.Name))))
                .Distinct()];
            if (dataOwner is not null)
            {
                (string Owner, string Name)[] dotted = [.. entries.Where(e => e.Name == member)];
                if (dotted.Length > 0)
                {
                    entries = dotted;
                }
                else if (recordNames[clrName].FirstOrDefault(f => f.Name != member) is { } other)
                {
                    throw new InvalidDataException(RecordNameClash(other.Name, member, clrName));
                }
            }

            if (entries.Length > 1)
            {
                throw new InvalidDataException(describeEntryClash?.Invoke(member, clrName) ?? $"'{member}' is declared pub in more than one file of the library. Give each public function its own name.");
            }

            if (entries is not [var entry] || !functions.TryAdd(member, new PackageContractFunction(assembly, entry.Owner, proved, entry.Name) { Labels = function.Labels }))
            {
                throw new InvalidDataException($"The public function '{member}' is missing from the DLL; build the library again with agni build --pack.");
            }

            string body = StubBody(tree, syntax);
            if (dataOwner is null)
            {
                source.Append(body).Append('\n');
            }
            else
            {
                declarations[dataOwner].Methods.Add(body);
            }
        }

        foreach ((string record, var declaration) in declarations)
        {
            foreach (string provided in declaration.Provided)
            {
                int dot = provided.IndexOf('.', StringComparison.Ordinal);
                IReadOnlyList<string>? members = dot < 0
                    ? interfaceMembers.GetValueOrDefault(provided)
                    : dependencies.GetValueOrDefault(provided[..dot])?.InterfaceMembers.GetValueOrDefault(provided[(dot + 1)..]);
                string? owner = dot < 0
                    ? types.GetValueOrDefault(provided)?.Name
                    : dependencies.GetValueOrDefault(provided[..dot])?.Types.GetValueOrDefault(provided[(dot + 1)..]) is { } shared ? shared.Name : null;
                if (members is null || owner is null)
                {
                    throw new InvalidDataException($"The type '{record}' provides '{provided}', which is not a public interface of this package or of a package it uses.");
                }

                string interfaceAssembly = dot < 0 ? assembly : dependencies[provided[..dot]].Types[provided[(dot + 1)..]].Assembly;
                foreach (string header in members)
                {
                    string stub = header + "\n{\n}\n";
                    if (dot >= 0)
                    {
                        string dependency = provided[..dot];
                        stub = RewriteTypes(stub, (qualifier, type) =>
                            qualifier is null && dependencies[dependency].PublicTypes.Contains(type) ? dependency + "." + type : null);
                    }

                    SyntaxTree tree = Parser.Parse(new SourceFile("contract.agni", stub));
                    if (tree.Diagnostics.Any(static d => d.Severity == Severity.Error) || tree.Root.ChildNodes().ToArray() is not [var item]
                        || item.Kind != SyntaxKind.FunctionDeclaration)
                    {
                        throw new InvalidDataException($"The member '{header}' of '{provided}' cannot be imported.");
                    }

                    var syntax = new FunctionSyntax(item);
                    string key = record + "." + tree.TextOf(syntax.Name);
                    string memberName = tree.TextOf(syntax.Name);
                    string simple = provided[(dot + 1)..];
                    HashSet<string> proved = new(declaration.Proofs
                        .Where(f => f.Name == provided + "." + memberName)
                        .SelectMany(static f => f.Promises)
                        .Where(static p => p.Kind == "ensures" && p.Verdict == Verdict.Proved && p.Broken is null)
                        .Select(static p => p.Text), StringComparer.Ordinal);
                    providers.Add(new PackageInterfaceProvider(dot < 0 ? alias + "." + provided : provided, memberName, proved));
                    string[] inherited = [.. proved.Order(StringComparer.Ordinal).Select(t => t + " (from " + simple + ")")];
                    if (functions.TryGetValue(key, out PackageContractFunction? known))
                    {
                        functions[key] = known with { ProvedEnsures = [.. known.ProvedEnsures.Union(inherited, StringComparer.Ordinal)] };
                        continue;
                    }

                    functions.Add(key, new PackageContractFunction(interfaceAssembly, owner, inherited, key)
                    {
                        ThroughInterface = true,
                        Labels = declaration.Proofs.FirstOrDefault(f => f.Name == provided + "." + memberName)?.Labels,
                    });
                    declaration.Methods.Add(StubBody(tree, syntax));
                }
            }
        }

        foreach (var declaration in declarations.Values)
        {
            source.Append(declaration.Header).Append(" {\n");
            foreach (string field in declaration.Fields)
            {
                source.Append("    ").Append(field).Append('\n');
            }

            foreach (string method in declaration.Methods)
            {
                source.Append('\n');
                foreach (string line in method.TrimEnd('\n').Split('\n'))
                {
                    source.Append("    ").Append(line).Append('\n');
                }
            }

            source.Append("}\n\n");
        }

        string generated = source.ToString();
        LexedFile lexed = Lexer.LexWithoutStatementEnds(new SourceFile("contract.agni", generated));
        var identifiers = lexed.Tokens.Where(static t => t.Kind == TokenKind.Name).Select(lexed.TextOf).ToHashSet(StringComparer.Ordinal);
        var imports = new Dictionary<string, string>(StringComparer.Ordinal);
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        string? Qualify(string? qualifier, string type)
        {
            if (qualifier is null || !dependencies.ContainsKey(qualifier))
            {
                return null;
            }

            if (!aliases.TryGetValue(qualifier, out string? mapped))
            {
                int number = aliases.Count;
                do
                {
                    mapped = "package_import_" + number.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    number++;
                }
                while (!identifiers.Add(mapped));

                aliases.Add(qualifier, mapped);
                imports.Add(mapped, qualifier);
            }

            return mapped + "." + type;
        }

        return new PackageContractModule(package, version, alias, RewriteTypes(generated, Qualify), functions, types)
        {
            Imports = imports,
            PublicTypes = namesInContract,
            InterfaceMembers = interfaceMembers,
            Providers = providers,
            ExternalInterfaces = contract.ExternalInterfaces,
            InterfaceEnsures = interfaceEnsures,
            InterfaceLabels = interfaceLabels,
            Prints = (contract.Prints ?? []).ToHashSet(StringComparer.Ordinal),
        };
    }

    private static string StubBody(SyntaxTree tree, FunctionSyntax syntax)
    {
        var body = new StringBuilder();
        body.Append('/', 2).Append(" Declaration imported from the package contract.\n")
            .Append(tree.File.Text.AsSpan(0, syntax.Body.Span.Start)).Append("{\n    ");
        if (syntax.ReturnType is not null)
        {
            body.Append("return ");
        }

        body.Append(tree.TextOf(syntax.Name)).Append('(').AppendJoin(", ", syntax.Parameters.Select(p => tree.TextOf(p.Name))).Append(")\n}\n");
        return body.ToString();
    }

    private static string InterfaceSource(LibraryInterface iface, HashSet<string> usable)
    {
        var text = new StringBuilder();
        text.Append(iface.Header).Append(" {\n");
        foreach (LibraryFunction member in iface.Members)
        {
            text.Append("    ").Append('/', 2).Append(" Declaration imported from the package contract.\n");
            text.Append("    ").Append(member.Header).Append('\n');
            foreach (LibraryPromise promise in member.Promises)
            {
                text.Append("        ").Append(promise.Text).Append('\n');
            }
        }

        text.Append("}\n");
        SyntaxTree parsed = Parser.Parse(new SourceFile("contract.agni", text.ToString()));
        if (parsed.Diagnostics.Any(static d => d.Severity == Severity.Error)
            || new FileSyntax(parsed.Root).Interfaces.ToArray() is not [{ IsPublic: true } syntax]
            || parsed.TextOf(syntax.Name) != iface.Name
            || parsed.Root.ChildNodes().Count() != 1)
        {
            Diagnostic? error = parsed.Diagnostics.FirstOrDefault(static d => d.Severity == Severity.Error);
            string part = error is null ? iface.Header : parsed.File.GetLineText(error.Location.Start.Line).Trim();
            throw new InvalidDataException($"The interface '{iface.Name}' cannot be imported at '{part}'. {error?.Message}");
        }

        foreach (LibraryFunction member in iface.Members)
        {
            SyntaxTree tree = Parser.Parse(new SourceFile("contract.agni", member.Header + "\n{\n}\n"));
            if (tree.Root.ChildNodes().FirstOrDefault() is not { Kind: SyntaxKind.FunctionDeclaration } item)
            {
                throw new InvalidDataException($"The member '{member.Header}' of '{iface.Name}' cannot be imported.");
            }

            var header = new FunctionSyntax(item);
            IEnumerable<SyntaxNode> used = header.Parameters.Select(static p => p.Type);
            if (header.ReturnType is { } answer)
            {
                used = used.Append(answer);
            }

            foreach (SyntaxNode type in used)
            {
                if (!UsableType(tree, type, usable))
                {
                    throw new InvalidDataException($"The member '{member.Header}' of '{iface.Name}' cannot be imported. {Reason(tree, type, usable)}");
                }
            }
        }

        return text.ToString();
    }

    private static bool IsVisible(MetadataReader metadata, TypeDefinition type) =>
        (type.Attributes & TypeAttributes.VisibilityMask) switch
        {
            TypeAttributes.Public => true,
            TypeAttributes.NestedPublic => IsVisible(metadata, metadata.GetTypeDefinition(type.GetDeclaringType())),
            _ => false,
        };

    private static string FullName(MetadataReader metadata, TypeDefinition type)
    {
        if ((type.Attributes & TypeAttributes.VisibilityMask) is TypeAttributes.NestedPublic)
        {
            return FullName(metadata, metadata.GetTypeDefinition(type.GetDeclaringType())) + "+" + metadata.GetString(type.Name);
        }

        return type.Namespace.IsNil ? metadata.GetString(type.Name) : metadata.GetString(type.Namespace) + "." + metadata.GetString(type.Name);
    }

    internal static string CheckProblem(PackageContractModule contract, CheckedFile file)
    {
        IEnumerable<string> errors = file.AllDiagnostics.Where(static d => d.Severity == Severity.Error).Select(d =>
        {
            SyntaxNode? item = file.Tree.Root.ChildNodes().FirstOrDefault(n => n.Span.Start <= d.Location.Span.Start && d.Location.Span.Start <= n.Span.End);
            string? name = item is null ? null : item.Kind switch
            {
                SyntaxKind.FunctionDeclaration => file.Tree.TextOf(new FunctionSyntax(item).Name),
                SyntaxKind.TypeDeclaration when new RangeTypeSyntax(item).Name is { } range => file.Tree.TextOf(range),
                _ => item.ChildTokens().FirstOrDefault(static t => t.Kind == TokenKind.TypeName) is { } type ? file.Tree.TextOf(type) : null,
            };
            string part = file.Tree.File.GetLineText(d.Location.Start.Line).Trim();
            return $"{(name is null ? "Contract" : $"Declaration '{name}'")} at '{part}': {d.Code}: {d.Message}";
        });
        return $"{DiagnosticCodes.LibraryImportInvalid.Code}: The contract of {contract.Package} {contract.Version} could not be checked. {string.Join(" ", errors)}";
    }

    private static void AppendRange(StringBuilder source, LibraryType data)
    {
        SyntaxTree tree = Parser.Parse(new SourceFile("contract.agni", data.Header + "\n"));
        if (data.Members.Count != 0 || tree.Diagnostics.Any(static d => d.Severity == Severity.Error)
            || tree.Root.ChildNodes().ToArray() is not [var item] || item.Kind != SyntaxKind.TypeDeclaration
            || new RangeTypeSyntax(item) is not { IsPublic: true, Name: { } name, Base: not null, Rule: not null }
            || tree.TextOf(name) != data.Name)
        {
            throw new InvalidDataException($"The range type '{data.Name}' has a malformed declaration or rule.");
        }

        source.Append(data.Header).Append("\n\n");
    }

    internal static string RecordNameClash(string first, string second, string name) =>
        $"The record functions '{first}' and '{second}' get the same .NET name '{name}'. Rename one of the functions, then pack again.";

    internal static SyntaxTree ParseFunction(LibraryFunction function, HashSet<string> types)
    {
        string declaration = function.Header + "\n" + string.Concat(function.Promises.Select(static p => "    " + p.Text + "\n"));
        SyntaxTree tree = Parser.Parse(new SourceFile("contract.agni", declaration + "{\n}\n"));
        if (tree.Diagnostics.Any(static d => d.Severity == Severity.Error)
            || tree.Root.ChildNodes().ToArray() is not [var item] || item.Kind != SyntaxKind.FunctionDeclaration)
        {
            Diagnostic? error = tree.Diagnostics.FirstOrDefault(static d => d.Severity == Severity.Error);
            int line = error?.Location.Start.Line ?? 1;
            string part = line <= tree.File.LineCount ? tree.File.GetLineText(line).Trim() : function.Header;
            throw new InvalidDataException($"The declaration of '{function.Name}' is malformed at '{part}'. {error?.Message}");
        }

        var syntax = new FunctionSyntax(item);
        if (!syntax.IsPublic || syntax.IsAsync || syntax.IsLemma || syntax.IsMutating || syntax.GenericParameters is not null
            || tree.TextOf(syntax.Name) != function.Name[(function.Name.LastIndexOf('.') + 1)..] || function.Name == "main" || syntax.Body.ChildNodes().Any())
        {
            throw new InvalidDataException($"The function header '{function.Header}' of '{function.Name}' cannot be imported.");
        }

        foreach (ParameterSyntax parameter in syntax.Parameters)
        {
            if (parameter.Marker is not null || !UsableType(tree, parameter.Type, types))
            {
                throw new InvalidDataException($"The parameter '{tree.TextOf(parameter.Node)}' of '{function.Name}' cannot be imported. {Reason(tree, parameter.Type, types)}");
            }
        }

        if (syntax.ReturnType is { } answer && !UsableType(tree, answer, types))
        {
            throw new InvalidDataException($"The return type '{tree.TextOf(answer)}' of '{function.Name}' cannot be imported. {Reason(tree, answer, types)}");
        }

        PromiseSyntax[] promises = [.. syntax.Promises];
        if (!promises.Select(p => (p.IsRequires ? "requires" : "ensures", tree.TextOf(p.Node).Trim()))
            .SequenceEqual(function.Promises.Select(static p => (p.Kind, p.Text))))
        {
            throw new InvalidDataException($"The promises of '{function.Name}' do not match its declaration.");
        }

        foreach (PromiseSyntax promise in promises)
        {
            if (promise.Condition is null || promise.Node.DescendantNodesAndSelf().Any(static n => n.Kind == SyntaxKind.OldExpression))
            {
                throw new InvalidDataException($"The promise '{tree.TextOf(promise.Node).Trim()}' of '{function.Name}' cannot be imported.");
            }
        }

        return tree;
    }

    private static string Reason(SyntaxTree tree, SyntaxNode type, HashSet<string> types)
    {
        SyntaxNode part = type;
        while (new TypeSyntax(part) is { MayBeAbsent: false } syntax && part.ChildToken(TokenKind.Dot) is null
            && tree.TextOf(syntax.Name) == "List" && syntax.Arguments.ToArray() is [var element] && !UsableType(tree, element, types))
        {
            part = element;
        }

        string shown = tree.TextOf(part).Trim();
        if (new TypeSyntax(part).MayBeAbsent)
        {
            return $"'{shown}' may be absent, and a value that may be absent cannot cross a package.";
        }

        if (part.ChildToken(TokenKind.Dot) is not null)
        {
            return $"'{shown}' is not a public type of this package or of an Agni package it uses, so the package's users cannot name it.";
        }

        return $"'{shown}' is not Int, Float, Text, Bool, Byte, a public record, choice, range type or interface of this package or of an Agni package it uses, or a List of these.";
    }

    private static bool UsableType(SyntaxTree tree, SyntaxNode type, HashSet<string> types)
    {
        var syntax = new TypeSyntax(type);
        if (syntax.MayBeAbsent)
        {
            return false;
        }

        if (type.ChildToken(TokenKind.Dot) is not null)
        {
            return type.ChildNode(SyntaxKind.TypeArgumentList) is null && types.Contains(tree.TextOf(type).Trim());
        }

        string name = tree.TextOf(syntax.Name);
        if (name == "List")
        {
            return syntax.Arguments.ToArray() is [var element] && UsableType(tree, element, types);
        }

        return type.ChildNode(SyntaxKind.TypeArgumentList) is null
            && (name is "Int" or "Float" or "Text" or "Bool" or "Byte" || types.Contains(name));
    }
}
