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
    public static (IReadOnlyList<UsedLibrary> Libraries, IReadOnlyList<string> Problems) Read(IEnumerable<RestoredPackage> packages, string path)
    {
        var libraries = new List<UsedLibrary>();
        var problems = new List<string>();
        foreach (RestoredPackage package in packages)
        {
            try
            {
                UsedLibrary? found = null;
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

                    LibraryContract contract = read.Contract!;
                    found = new UsedLibrary(Module(package.Name, package.Version, dll, contract), contract, package.Archive, dll);
                }

                if (found is not null)
                {
                    if (libraries.Any(l => l.Module.Alias == found.Module.Alias))
                    {
                        throw new InvalidDataException($"Another library already uses the alias '{found.Module.Alias}'.");
                    }

                    libraries.Add(found);
                }
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or BadImageFormatException)
            {
                problems.Add(PackageLock.Problem(DiagnosticCodes.LibraryImportInvalid, path, 1,
                    $"The contract of {package.Name} {package.Version} cannot be imported. {exception.Message}"));
            }
        }

        return (libraries, problems);
    }

    internal static PackageContractModule Module(string package, string version, string dll, LibraryContract contract)
    {
        string alias = package.ToLowerInvariant();
        if (alias.Length == 0 || !char.IsAsciiLetterLower(alias[0]) || alias.Any(static c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '_')
            || alias.Contains("__", StringComparison.Ordinal) || alias.EndsWith('_'))
        {
            throw new InvalidDataException($"'{package}' does not give a valid Agni module name.");
        }

        using var pe = new PEReader(File.OpenRead(dll));
        MetadataReader metadata = pe.GetMetadataReader();
        string assembly = metadata.GetString(metadata.GetAssemblyDefinition().Name);
        var functions = new Dictionary<string, PackageContractFunction>(StringComparer.Ordinal);
        var source = new StringBuilder();
        var declarations = new Dictionary<string, (string Header, IReadOnlyList<string> Fields, List<string> Methods)>(StringComparer.Ordinal);
        var types = new Dictionary<string, PackageContractType>(StringComparer.Ordinal);
        var namesInContract = new HashSet<string>(StringComparer.Ordinal);
        foreach (LibraryType data in contract.Types)
        {
            if (!namesInContract.Add(data.Name))
            {
                throw new InvalidDataException($"The public type '{data.Name}' is declared more than once.");
            }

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
                || item.ChildNodes().Any(static n => n.Kind is not (SyntaxKind.RecordBody or SyntaxKind.ChoiceBody))
                || !parsed.Root.ChildNodes().All(n => ReferenceEquals(n, item))
                || item.ChildTokens().FirstOrDefault(static t => t.Kind == TokenKind.TypeName) is not { } token
                || parsed.TextOf(token) != data.Name
                || item.ChildNodes().SelectMany(static n => n.ChildNodes()).Any(static n => n.Kind is not (SyntaxKind.Field or SyntaxKind.ChoiceCase)))
            {
                Diagnostic? error = parsed.Diagnostics.FirstOrDefault(static d => d.Severity == Severity.Error);
                string part = error is null ? data.Header : parsed.File.GetLineText(error.Location.Start.Line).Trim();
                throw new InvalidDataException($"The type '{data.Name}' cannot be imported at '{part}'. {error?.Message}");
            }

            TypeDefinition[] definitions = [.. metadata.TypeDefinitions.Select(metadata.GetTypeDefinition)
                .Where(t => (t.Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.NestedPublic
                    && metadata.StringComparer.Equals(t.Name, data.Name))];
            if (definitions is not [var definition])
            {
                throw new InvalidDataException($"The public type '{data.Name}' has no unique DLL type.");
            }

            TypeDefinition parent = metadata.GetTypeDefinition(definition.GetDeclaringType());
            string owner = metadata.GetString(parent.Name) + "+" + data.Name;
            string qualified = parent.Namespace.IsNil ? owner : metadata.GetString(parent.Namespace) + "." + owner;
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

            types.Add(data.Name, new PackageContractType(assembly, qualified) { PrivateFunctions = privateFunctions });
            declarations.Add(data.Name, (data.Header, data.Members, []));
        }

        var recordNames = contract.Functions.Where(static function => function.Name.Contains('.', StringComparison.Ordinal))
            .ToLookup(static function => CodeGenerator.PublicRecordFunctionName(function.Name), StringComparer.Ordinal);
        foreach (LibraryFunction function in contract.Functions)
        {
            SyntaxTree tree = ParseFunction(function, namesInContract);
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

            if (entries is not [var entry] || !functions.TryAdd(member, new PackageContractFunction(assembly, entry.Owner, proved, entry.Name)))
            {
                throw new InvalidDataException($"The public function '{member}' has no unique DLL entry.");
            }

            var body = new StringBuilder();
            body.Append('/', 2).Append(" Declaration imported from the package contract.\n")
                .Append(tree.File.Text.AsSpan(0, syntax.Body.Span.Start)).Append("{\n    ");
            if (syntax.ReturnType is not null)
            {
                body.Append("return ");
            }

            body.Append(name).Append('(').AppendJoin(", ", syntax.Parameters.Select(p => tree.TextOf(p.Name))).Append(")\n}\n");
            if (dataOwner is null)
            {
                source.Append(body).Append('\n');
            }
            else
            {
                declarations[dataOwner].Methods.Add(body.ToString());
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

        return new PackageContractModule(package, version, alias, source.ToString(), functions, types);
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
                throw new InvalidDataException($"The parameter '{tree.TextOf(parameter.Node)}' of '{function.Name}' cannot be imported.");
            }
        }

        if (syntax.ReturnType is { } answer && !UsableType(tree, answer, types))
        {
            throw new InvalidDataException($"The return type '{tree.TextOf(answer)}' of '{function.Name}' cannot be imported.");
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

    private static bool UsableType(SyntaxTree tree, SyntaxNode type, HashSet<string> types)
    {
        var syntax = new TypeSyntax(type);
        if (syntax.MayBeAbsent || type.ChildToken(TokenKind.Dot) is not null)
        {
            return false;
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
