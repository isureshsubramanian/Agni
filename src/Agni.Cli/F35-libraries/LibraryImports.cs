using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using Agni.Diagnostics;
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
                        problems.AddRange(read.Problems.Select(p => p + $" ({package.Name} {package.Version}, {path})"));
                        continue;
                    }

                    if (found is not null)
                    {
                        throw new InvalidDataException("More than one runtime DLL has an Agni contract.");
                    }

                    LibraryContract contract = read.Contract!;
                    found = new UsedLibrary(Module(package, dll, contract), contract, package.Archive, dll);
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

    private static PackageContractModule Module(RestoredPackage package, string dll, LibraryContract contract)
    {
        string alias = package.Name.ToLowerInvariant();
        if (!char.IsAsciiLetterLower(alias[0]) || alias.Any(static c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '_')
            || alias.Contains("__", StringComparison.Ordinal) || alias.EndsWith('_'))
        {
            throw new InvalidDataException($"'{package.Name}' does not give a valid Agni module name.");
        }

        using var pe = new PEReader(File.OpenRead(dll));
        MetadataReader metadata = pe.GetMetadataReader();
        string assembly = metadata.GetString(metadata.GetAssemblyDefinition().Name);
        var functions = new Dictionary<string, PackageContractFunction>(StringComparer.Ordinal);
        var source = new StringBuilder();
        var declarations = new Dictionary<string, (string Header, IReadOnlyList<string> Fields, List<string> Methods)>(StringComparer.Ordinal);
        var types = new Dictionary<string, PackageContractType>(StringComparer.Ordinal);
        foreach (LibraryType data in contract.Types)
        {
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
                throw new InvalidDataException($"The type '{data.Name}' uses a contract form this Agni cannot import.");
            }

            string[] names = [.. metadata.TypeDefinitions.Select(metadata.GetTypeDefinition)
                .Where(t => (t.Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.NestedPublic
                    && metadata.StringComparer.Equals(t.Name, data.Name))
                .Select(t =>
                {
                    TypeDefinition parent = metadata.GetTypeDefinition(t.GetDeclaringType());
                    string owner = metadata.GetString(parent.Name) + "+" + data.Name;
                    return parent.Namespace.IsNil ? owner : metadata.GetString(parent.Namespace) + "." + owner;
                })];
            if (names.Length != 1 || !types.TryAdd(data.Name, new PackageContractType(assembly, names[0])))
            {
                throw new InvalidDataException($"The public type '{data.Name}' has no unique DLL type.");
            }

            declarations.Add(data.Name, (data.Header, data.Members, []));
        }

        foreach (LibraryFunction function in contract.Functions)
        {
            SyntaxTree tree = ParseFunction(function, types);
            var syntax = new FunctionSyntax(new FileSyntax(tree.Root).Items.Single());
            string name = tree.TextOf(syntax.Name);
            int dot = function.Name.IndexOf('.', StringComparison.Ordinal);
            string? dataOwner = dot < 0 ? null : function.Name[..dot];
            string member = function.Name;
            if (dataOwner is not null && !declarations.ContainsKey(dataOwner))
            {
                throw new InvalidDataException($"The owner of '{member}' is absent from the contract.");
            }


            string[] owners = [.. metadata.TypeDefinitions.Select(metadata.GetTypeDefinition)
                .Where(t => (t.Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.Public
                    && t.GetMethods().Select(metadata.GetMethodDefinition).Any(m => metadata.StringComparer.Equals(m.Name, member)
                        && (m.Attributes & (MethodAttributes.MemberAccessMask | MethodAttributes.Static)) == (MethodAttributes.Public | MethodAttributes.Static)))
                .Select(t => t.Namespace.IsNil ? metadata.GetString(t.Name) : metadata.GetString(t.Namespace) + "." + metadata.GetString(t.Name))];
            if (owners.Length != 1 || !functions.TryAdd(member, new PackageContractFunction(assembly, owners[0],
                [.. function.Promises.Where(static p => p.Kind == "ensures" && p.Verdict == Verdict.Proved && p.Broken is null).GroupBy(static p => p.Text).Where(g => function.Promises.Count(p => p.Text == g.Key) == g.Count()).Select(static g => g.Key)])))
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

        return new PackageContractModule(package.Name, package.Version, alias, source.ToString(), functions, types);
    }

    private static SyntaxTree ParseFunction(LibraryFunction function, IReadOnlyDictionary<string, PackageContractType> types)
    {
        string declaration = function.Header + "\n" + string.Concat(function.Promises.Select(static p => "    " + p.Text + "\n"));
        SyntaxTree tree = Parser.Parse(new SourceFile("contract.agni", declaration + "{\n}\n"));
        if (tree.Diagnostics.Any(static d => d.Severity == Severity.Error)
            || new FileSyntax(tree.Root).Items.ToArray() is not [var item] || item.Kind != SyntaxKind.FunctionDeclaration
            || tree.Root.ChildNodes().Any(static n => n.Kind is SyntaxKind.UseLine or SyntaxKind.RefinesLine))
        {
            throw new InvalidDataException($"The declaration of '{function.Name}' is malformed.");
        }

        var syntax = new FunctionSyntax(item);
        if (!syntax.IsPublic || syntax.IsAsync || syntax.IsLemma || syntax.IsMutating || syntax.GenericParameters is not null
            || tree.TextOf(syntax.Name) != function.Name[(function.Name.LastIndexOf('.') + 1)..] || function.Name == "main" || syntax.Body.ChildNodes().Any()
            || syntax.Parameters.Any(p => p.Marker is not null || !UsableType(tree.TextOf(p.Type), types))
            || (syntax.ReturnType is { } answer && !UsableType(tree.TextOf(answer), types))
            || tree.Root.DescendantNodesAndSelf().Any(static n => n.Kind == SyntaxKind.OldExpression)
            || !syntax.Promises.Select(p => (p.IsRequires ? "requires" : "ensures", tree.TextOf(p.Node).Trim()))
                .SequenceEqual(function.Promises.Select(static p => (p.Kind, p.Text))))
        {
            throw new InvalidDataException($"The declaration of '{function.Name}' uses a contract form this Agni cannot import.");
        }

        return tree;
    }

    private static bool UsableType(string type, IReadOnlyDictionary<string, PackageContractType> types) =>
        type is "Int" or "Float" or "Text" or "Bool" or "Byte" || types.ContainsKey(type);
}
