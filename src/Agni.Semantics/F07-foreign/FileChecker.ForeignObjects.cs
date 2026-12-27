using System.Reflection;
using Agni.Diagnostics;
using Agni.Metadata;
using Agni.Metadata.Foreign;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private readonly Dictionary<string, ForeignObjectType> _foreignObjectNames = new(StringComparer.Ordinal);
    private readonly Dictionary<SyntaxNode, ForeignObjectType?> _foreignObjects = new(ReferenceEqualityComparer.Instance);

    private void DeclareForeignObjectNames()
    {
        SyntaxNode[] blocks = [.. _tree.Root.ChildNodes().Where(n => n.Kind == SyntaxKind.ForeignDeclaration)];
        if (blocks.Length == 0)
        {
            return;
        }

        HashSet<string> declaredNames = DeclaredTypeNames();
        foreach (SyntaxNode block in blocks)
        {
            var syntax = new ForeignSyntax(block);
            if (RefuseDatabaseForeignBlock(syntax))
            {
                continue;
            }

            SyntaxNode[] declarations = [.. syntax.Body?.ChildNodes().Where(n => n.Kind == SyntaxKind.ForeignObjectDeclaration) ?? []];
            if (declarations.Length == 0)
            {
                continue;
            }

            SyntaxToken token = declarations[0].ChildTokens().Last();
            if (token.IsMissing)
            {
                _foreignObjects.Add(block, null);
                continue;
            }

            string name = TextOf(token);
            if (declarations.Length != 1 || AgniType.FromName(name) is not null || LaterFeatureTypes.Contains(name)
                || name == ForeignErrorName || IsJsonTypeName(name) || declaredNames.Contains(name) || _foreignObjectNames.ContainsKey(name))
            {
                Report(DiagnosticCodes.ForeignObjectDeclarationWrong, declarations[^1].Span,
                    "A foreign block may declare one opaque type, and its name must be unused in this file.");
                _foreignObjects.Add(block, null);
                continue;
            }

            List<AgniType> parameters = DeclareTypeParameters(declarations[0]);
            if (syntax.TypeNameText is not { } clrName)
            {
                continue;
            }

            TypeLocation? location = References is null ? null : ForeignLookup.FindType(References, clrName).Location;
            ForeignTypeDefinition? definition = location is null ? null : ForeignLookup.DescribeType(References!, location, includeMembers: false);
            if (definition?.Problem is { } problem)
            {
                Report(DiagnosticCodes.ForeignObjectDeclarationWrong, declarations[0].Span, problem);
                _foreignObjects.Add(block, null);
                continue;
            }

            bool valueType = definition?.Type.IsValueType == true;
            bool supportedStruct = definition is { IsBoxableStruct: true, GenericParameters.Length: 0 };
            var opaque = new ForeignObjectType(name, parameters.Count, valueType && supportedStruct ? definition!.Type : null);
            _foreignObjectNames.Add(name, opaque);
            if (valueType && !supportedStruct)
            {
                Report(DiagnosticCodes.ForeignObjectDeclarationWrong, declarations[0].Span,
                    "An opaque value type must be a non-generic .NET struct that can be boxed. Nullable value types and ref structs are unsupported.");
                _foreignObjects.Add(block, null);
                continue;
            }

            if (location is not null && !SupportsObject(location, definition!, parameters.Count)
                || parameters.Count != GenericArity(clrName)
                || parameters.Any(p => p.Limit is not null))
            {
                Report(parameters.Count == 0 && GenericArity(clrName) == 0
                    ? DiagnosticCodes.ForeignObjectDeclarationWrong : DiagnosticCodes.ForeignGenericBinding,
                    declarations[0].Span, "An opaque declaration must match the arity of a supported .NET class or interface.");
                _foreignObjects.Add(block, null);
                continue;
            }

            _foreignObjects.Add(block, opaque);
        }
    }

    private static bool SupportsObject(TypeLocation location, ForeignTypeDefinition definition, int arity)
    {
        TypeAttributes attributes = location.Library.Reader.GetTypeDefinition(location.Handle).Attributes;
        return definition.GenericParameters.Length == arity && !definition.IsDelegate
            && definition.GenericParameters.All(UnconstrainedForeignParameter)
            && definition.Type.FullName is not ("System.String" or "System.Object" or "System.ValueType" or "System.Enum")
            && (attributes & (TypeAttributes.Abstract | TypeAttributes.Sealed)) != (TypeAttributes.Abstract | TypeAttributes.Sealed);
    }

    private ComparedMethod? CompareObjectMember(
        TypeLocation location,
        SyntaxToken nameToken,
        SyntaxNode header,
        List<ParameterSymbol> parameters,
        BindingReturn declared,
        SyntaxNode? parameterList,
        SyntaxNode? returnTypeNode,
        bool isAsync,
        AgniType? objectType,
        IEnumerable<ForeignMember> members,
        string? signatureProblem,
        bool constructor,
        bool setter,
        out bool handled)
    {
        bool receiver = objectType is not null && parameters.Count != 0 && parameters[0].Type == objectType;
        ForeignMember[] methods = [.. members.Where(m => m.Kind == ForeignMemberKind.Method)];
        ForeignMember? property = members.FirstOrDefault(m => m.Kind == ForeignMemberKind.Property && !m.IsStatic);
        handled = constructor || setter || property is not null || receiver || !methods.Any(m => m.IsStatic);
        if (!handled)
        {
            return null;
        }

        List<ParameterSymbol> arguments = receiver && !constructor ? parameters.GetRange(1, parameters.Count - 1) : parameters;
        ForeignMember[] candidates;
        if (constructor)
        {
            TypeAttributes attributes = location.Library.Reader.GetTypeDefinition(location.Handle).Attributes;
            candidates = (attributes & TypeAttributes.Abstract) == 0
                ? [.. members.Where(m => m.Kind == ForeignMemberKind.Constructor)]
                : [];
        }
        else if (property is not null || setter)
        {
            ForeignMember? accessor = setter ? property?.Setter : property?.Getter;
            if (!receiver || isAsync || property is null || !property.Parameters.IsEmpty || accessor is null
                || arguments.Count != (setter ? 1 : 0) || setter && declared.Type != AgniType.Nothing)
            {
                Report(DiagnosticCodes.ForeignPropertyShape, nameToken.Span,
                    signatureProblem ?? "An instance property getter takes its opaque receiver. An instance setter takes its receiver and one value and returns no value on success. The requested public accessor must exist.");
                return null;
            }

            candidates = [accessor];
        }
        else
        {
            if (!receiver)
            {
                Report(DiagnosticCodes.ForeignNoMatchingOverload, nameToken.Span,
                    $"The .NET instance method '{TextOf(nameToken)}' requires its opaque object type as the binding's first parameter.");
                return null;
            }

            candidates = [.. methods.Where(m => !m.IsStatic)];
            if (candidates.Length > 0 && candidates.All(m => !m.GenericParameters.IsEmpty))
            {
                Report(DiagnosticCodes.ForeignGenericBinding, nameToken.Span, "Declare the .NET method's type parameters in the binding.");
                return null;
            }

            candidates = [.. candidates.Where(m => m.GenericParameters.IsEmpty)];
        }

        (ForeignMember? match, ParameterFit[] fits, bool ambiguous) = ChooseOverload(candidates, arguments, declared, matchResult: true, isAsync, objectType, constructor);
        if (match is null && !ambiguous)
        {
            (match, fits, ambiguous) = ChooseOverload(candidates, arguments, declared, matchResult: false, isAsync, objectType, constructor);
        }

        if (ambiguous)
        {
            Report(DiagnosticCodes.ForeignNoMatchingOverload, parameterList?.Span ?? header.Span,
                $"More than one .NET overload of '{TextOf(nameToken)}' matches this binding's delegate signature.");
            return null;
        }

        if (RefuseDatabaseSignature(nameToken, match, candidates))
        {
            return null;
        }

        if (match is null)
        {
            Report(DiagnosticCodes.ForeignNoMatchingOverload, nameToken.Span,
                signatureProblem ?? $"No public .NET member matches the parameters of '{TextOf(nameToken)}'.");
            return null;
        }

        if (constructor)
        {
            ForeignValueType actual = new(objectType, false, match.DeclaringType.FullName);
            if (declared.Type != objectType)
            {
                ReportWrongReturn(TextOf(nameToken), actual, declared, parameterList, returnTypeNode, nameToken);
                return null;
            }
        }

        ForeignWait wait = ForeignWaits.Of(match.ReturnType);
        if ((wait != ForeignWait.None) != isAsync)
        {
            ReportAsyncMismatch(header, match, wait, nameToken);
            return null;
        }

        if (!constructor && !CheckReturn(match, declared, nameToken, parameterList, returnTypeNode, objectType))
        {
            return null;
        }

        ForeignValueType result = constructor
            ? new ForeignValueType(objectType, false, match.DeclaringType.FullName)
            : ObjectValueType(ForeignWaits.Result(match.ReturnType), objectType, match.DeclaringType, declared.Type);
        bool instance = !constructor;
        IEnumerable<bool> narrowed = fits.Select(f => f == ParameterFit.Narrowed);
        IEnumerable<string> clrParameters = ForeignTypes.Bound(match).Select((p, i) => ObjectValueType(p.Type, objectType, match.DeclaringType, arguments[i].Type).DotnetName);
        IEnumerable<ForeignType?> delegates = ForeignTypes.Bound(match).Select((p, i) => arguments[i].Type.Kind == TypeKind.Function ? p.Type : null);
        return new ComparedMethod(match.DeclaringType.Assembly, instance ? [false, .. narrowed] : [.. narrowed],
            result.Narrowed, wait, ForeignTypes.Bound(match).Count < match.Parameters.Length,
            instance ? [match.DeclaringType.FullName, .. clrParameters] : [.. clrParameters], result.DotnetName,
            instance ? [null, .. delegates] : [.. delegates], constructor ? ForeignLookup.ConstructorName : match.Name, instance);
    }

    private static ForeignValueType ObjectValueType(ForeignType type, AgniType? opaque, NamedType owner, AgniType? expected = null)
    {
        if (type is NamedType named)
        {
            if (expected?.ForeignClrValueType is { } value && named.IsValueType && SameClrType(named, value))
            {
                return new ForeignValueType(expected, false, named.FullName);
            }

            if (opaque is not null && SameClrType(named, owner))
            {
                return new ForeignValueType(opaque, !named.IsValueType && named.Nullability != Nullability.NotNull, named.FullName);
            }
        }

        return ForeignTypes.Of(type);
    }

    private static bool SameClrType(NamedType first, NamedType second) =>
        first.FullName == second.FullName && first.Assembly == second.Assembly;

    private ParameterFit ObjectParameterFit(AgniType type, ForeignParameter parameter, AgniType? opaque, NamedType owner) =>
        type.Kind == TypeKind.ForeignObject && parameter.Passing == ParameterPassing.Value && !parameter.IsParams
            && ObjectValueType(parameter.Type, opaque, owner, type).Type == type
            ? ParameterFit.Exact
            : ForeignTypes.Fit(type, parameter, References!);

    private bool ReportForeignObjectPrinting(SyntaxNode value, AgniType type)
    {
        if (!CollectionTypes.ContainsForeignObject(type))
        {
            return false;
        }

        Report(DiagnosticCodes.ForeignObjectPrinted, value.Span, "Opaque .NET objects cannot be printed or inserted into text.");
        return true;
    }

    private void CheckForeignObjectRules()
    {
        foreach (SyntaxNode rule in _tree.Root.DescendantNodesAndSelf().Where(n => n.Kind is SyntaxKind.Promise or SyntaxKind.LoopPromise or SyntaxKind.KeeperInvariant))
        {
            CheckForeignObjectRule(rule, rule.Kind == SyntaxKind.KeeperInvariant
                ? DiagnosticCodes.ForeignObjectInKeeperRule : DiagnosticCodes.ForeignObjectInPromise);
        }

        foreach ((SyntaxNode expression, IReadOnlyList<Symbol> captures) in _captures)
        {
            if (captures.Any(c => CollectionTypes.ContainsForeignObject(c.Type)))
            {
                Report(DiagnosticCodes.ForeignObjectInClosure, expression.Span, "An inline function cannot capture an opaque .NET object.");
            }
            else if (captures.FirstOrDefault(c => CollectionTypes.ContainsSequence(c.Type)) is { } sequence)
            {
                Report(DiagnosticCodes.ForeignObjectInClosure, expression.Span, $"An inline function cannot use the sequence '{sequence.Name}' from outside it. Collect it into a list first with '.to_list()', or give it to a named function.");
            }
            else if (captures.FirstOrDefault(c => HoldsHandle(c.Type)) is { } held && HandleIn(held.Type) is { } handle)
            {
                Report(DiagnosticCodes.DatabaseMisplaced, expression.Span, $"An inline function cannot use the {SubjectOf(handle)} '{held.Name}' from outside it. Write a named function that takes the {handle.Name} as a parameter.");
            }

            foreach (Symbol captured in captures)
            {
                RecordParallelInterfaceUse(expression, captured.Type, inline: true);
            }
        }
    }

    private void CheckForeignObjectRule(SyntaxNode rule, DiagnosticCodeInfo code)
    {
        SyntaxNode? use = rule.DescendantNodesAndSelf().FirstOrDefault(n =>
            _types.TryGetValue(n, out AgniType? type) && CollectionTypes.ContainsForeignObject(type));
        if (use is not null)
        {
            Report(code, use.Span, "This rule cannot use an opaque .NET object.");
        }
    }
}
