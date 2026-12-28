using System.Reflection;
using Agni.Diagnostics;
using Agni.Metadata;
using Agni.Metadata.Foreign;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private const string ForeignErrorName = BuiltInTypes.ForeignErrorName;

    private readonly List<ForeignBinding> _bindings = [];
    private readonly HashSet<FunctionSymbol> _brokenBindings = new(ReferenceEqualityComparer.Instance);

    internal ReferenceSet? References { get; init; }

    private void DeclareForeign(SyntaxNode node)
    {
        if (_refusedDatabaseBlocks.Contains(node))
        {
            return;
        }

        var syntax = new ForeignSyntax(node);
        bool headerBroken = node.Children.Any(c => c is SyntaxNode { Kind: SyntaxKind.SkippedTokens } or SyntaxToken { IsMissing: true });
        string? typeName = headerBroken ? null : syntax.TypeNameText;
        TypeLocation? location = null;
        if (typeName is not null && syntax.TypeName is { } paddedNode && typeName.Trim().Length > 0 && typeName.Trim().Length != typeName.Length)
        {
            ReportPaddedTypeName(typeName, paddedNode);
            typeName = null;
        }

        if (typeName is not null && syntax.TypeName is { } typeNode)
        {
            if (References is null)
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ForeignNotCompared.Code,
                    Severity.Warning,
                    $"The bindings to '{typeName}' were checked, but not compared with the real .NET methods, because this command did not open the .NET reference libraries. 'agni build' and 'agni run' compare them.",
                    Location(typeNode.Span),
                    null,
                    null));
            }
            else
            {
                location = FindForeignType(typeName, typeNode);
            }
        }

        foreach (SyntaxNode header in syntax.Bindings)
        {
            DeclareBinding(header, typeName, location, _foreignObjects.GetValueOrDefault(node),
                _foreignObjects.ContainsKey(node) && _foreignObjects[node] is null);
        }
    }

    private void ReportPaddedTypeName(string typeName, SyntaxElement typeNode)
    {
        string trimmed = typeName.Trim();
        string replacement = "\"" + trimmed + "\"";
        bool plain = string.Equals(TextOf(typeNode), "\"" + typeName + "\"", StringComparison.Ordinal);
        var fix = new SuggestedFix($"Remove the spaces: {replacement}", [new TextEdit(Location(typeNode.Span), replacement)], isMachineSafe: plain);
        Report(
            DiagnosticCodes.ForeignTypeNotFound,
            typeNode.Span,
            $"The .NET type name '{typeName}' has spaces around it. A .NET type name is written without spaces: {replacement}.",
            fixes: [fix]);
    }

    private TypeLocation? FindForeignType(string typeName, SyntaxElement typeNode)
    {
        TypeLookupResult found = ForeignLookup.FindType(References!, typeName);
        if (found.Location is { } location)
        {
            return location;
        }

        SuggestedFix? fix = null;
        if (!string.IsNullOrWhiteSpace(typeName) && !typeName.Trim().Any(char.IsWhiteSpace))
        {
            IReadOnlyList<TypeKey> similar = References!.SimilarTypes(TypeKey.Parse(typeName.Trim()));
            if (similar.Count == 1)
            {
                string replacement = "\"" + similar[0].FullName + "\"";
                fix = new SuggestedFix($"Use {replacement}", [new TextEdit(Location(typeNode.Span), replacement)], isMachineSafe: false);
            }
        }

        Report(DiagnosticCodes.ForeignTypeNotFound, typeNode.Span, found.Problem ?? $"No .NET type named '{typeName}' was found.", fixes: fix is null ? null : [fix]);
        return null;
    }

    private void DeclareBinding(SyntaxNode header, string? typeName, TypeLocation? location, ForeignObjectType? opaque, bool brokenOpaque)
    {
        SyntaxToken? nameToken = TreeReader.NameToken(header);
        string name = nameToken is null || nameToken.IsMissing ? string.Empty : TextOf(nameToken);
        bool headerBroken = _broken.Contains(header);
        bool usable = ReportBindingShape(header) && !headerBroken;
        bool isAsync = TreeReader.Has(header, TokenKind.AsyncKeyword);

        List<AgniType> typeParameters = DeclareTypeParameters(header);
        IReadOnlyList<AgniType> enclosing = _typeParameters;
        _typeParameters = typeParameters;
        var parameters = new List<ParameterSymbol>();
        SyntaxNode? parameterList = header.ChildNode(SyntaxKind.ParameterList);
        foreach (SyntaxNode parameter in parameterList?.ChildNodes().Where(n => n.Kind == SyntaxKind.Parameter) ?? [])
        {
            ParameterSymbol symbol = DeclareBindingParameter(parameter, header);
            usable &= !symbol.Type.IsError;
            usable &= !ReportCrossingType(parameter.ChildNode(SyntaxKind.TypeReference), symbol.Type, "a .NET binding's parameter");
            parameters.Add(symbol);
        }

        SyntaxNode? returnTypeNode = header.ChildNode(SyntaxKind.ReturnType);
        BindingReturn declared = ResolveBindingReturn(returnTypeNode, parameterList);
        if (ReportForeignRangeResult(declared.Type, declared.TypeNode)
            || ReportCrossingType(declared.TypeNode, declared.Type, "a .NET binding's result"))
        {
            declared = declared with { Type = AgniType.Error };
        }

        _typeParameters = enclosing;
        usable &= !declared.Type.IsError && !brokenOpaque;
        AgniType? objectType = opaque is { Arity: 0 } ? opaque.Apply([]) : null;
        bool generic = typeParameters.Count > 0 || typeName is not null && GenericArity(typeName) > 0;
        if (typeParameters.Any(p => p.Limit is not null) || generic && opaque is null && typeName is not null && GenericArity(typeName) > 0)
        {
            Report(DiagnosticCodes.ForeignGenericBinding, header.Span,
                "Use an opaque declaration for a generic .NET type and omit Agni type parameter limits from the binding.");
            usable = false;
        }

        string? libraryName = null;
        bool compared = false;
        IReadOnlyList<bool>? narrowedParameters = null;
        bool narrowedReturn = false;
        ComparedMethod? selected = null;
        ForeignWait wait = ForeignWait.Task;
        bool leavesOutCancel = false;
        if (usable && location is not null && typeName is not null && name.Length > 0)
        {
            ComparedMethod? matched = generic
                ? CompareGenericMember(typeName, nameToken!, parameters, declared, isAsync, opaque, typeParameters, location)
                : CompareWithDotnet(typeName, nameToken!, header, parameters, declared, parameterList, returnTypeNode, isAsync, objectType, location);
            selected = matched;
            libraryName = matched?.Library;
            compared = matched is not null;
            narrowedParameters = matched?.NarrowedParameters;
            narrowedReturn = matched?.NarrowedReturn ?? false;
            wait = matched?.Wait ?? ForeignWait.Task;
            leavesOutCancel = matched?.LeavesOutCancel ?? false;
        }

        if (name.Length > 0 && (typeName is null || headerBroken || _refusedDatabaseBindings.Contains(nameToken!)))
        {
            var unusable = new FunctionSymbol(name, parameters, AgniType.Error, isPublic: false, header, nameToken!.Span) { IsAsync = isAsync };
            _symbols[header] = unusable;
            _brokenBindings.Add(unusable);
            _fileScope.TryDeclare(unusable);
            return;
        }

        if (name.Length == 0 || typeName is null)
        {
            return;
        }

        var binding = new ForeignBinding(
            typeName,
            name,
            libraryName,
            [.. parameters.Select(p => p.Type)],
            declared.Type,
            declared.Form,
            compared,
            header.Span,
            narrowedParameters,
            narrowedReturn)
        {
            Wait = isAsync ? wait : ForeignWait.None,
            PassesNoCancel = leavesOutCancel,
            ClrMemberName = selected?.ClrMemberName,
            IsInstance = selected?.IsInstance ?? false,
            ClrParameters = selected?.ClrParameters,
            DelegateParameters = selected?.DelegateParameters,
            ClrReturn = selected?.ClrReturn,
            Generic = selected?.Generic,
        };
        var function = new FunctionSymbol(
            name,
            parameters,
            BindingResultType(declared),
            isPublic: false,
            header,
            nameToken!.Span)
        {
            Foreign = binding,
            TypeParameters = typeParameters,
            IsAsync = isAsync,
        };
        _symbols[header] = function;
        if (_fileScope.Lookup(name) is FunctionSymbol earlier)
        {
            string message = earlier.IsBuiltIn
                ? $"'{name}' is the name of a built-in function; a binding cannot use it."
                : $"The name '{name}' is already used in this file; every call names exactly one function, so two bindings or a binding and a function cannot share a name.";
            Report(
                DiagnosticCodes.ForeignBindingNamedTwice,
                nameToken.Span,
                message,
                earlier.IsBuiltIn ? null : [Related(earlier.NameSpan, "the first one is here")]);
            return;
        }

        _fileScope.TryDeclare(function);
        _bindings.Add(binding);
    }

    private bool ReportBindingShape(SyntaxNode header)
    {
        bool usable = true;
        if (TreeReader.FirstTokenOf(header, TokenKind.MutKeyword) is { } mutKeyword)
        {
            ReportNotYetSupported(mutKeyword.Span, "'mut fn' in a 'foreign' block is");
            usable = false;
        }

        return usable;
    }

    private ParameterSymbol DeclareBindingParameter(SyntaxNode parameter, SyntaxNode header)
    {
        SyntaxToken? nameToken = TreeReader.NameToken(parameter);
        string name = nameToken is null || nameToken.IsMissing ? string.Empty : TextOf(nameToken);
        if (nameToken is not null)
        {
            CheckNameStyle(nameToken, "a parameter", header, header.Span.Start, safeToRename: true, parameter);
        }

        AgniType type = AgniType.Error;
        if (TreeReader.FirstTokenOf(parameter, TokenKind.MutKeyword, TokenKind.OwnedKeyword) is { } marker)
        {
            ReportNotYetSupported(marker.Span, $"'{TextOf(marker)}' on a binding's parameter is");
        }
        else if (parameter.ChildNode(SyntaxKind.TypeReference) is { } typeReference)
        {
            type = TreeReader.Has(typeReference, TokenKind.Question)
                ? ReportAbsentParameter(typeReference)
                : ResolveValueSlotType(typeReference, "A binding's parameter");
        }

        var symbol = new ParameterSymbol(name, type, ParameterMarker.None, parameter, nameToken?.Span ?? parameter.Span);
        _symbols[parameter] = symbol;
        return symbol;
    }

    private AgniType ReportAbsentParameter(SyntaxNode typeReference)
    {
        ReportNotYetSupported(typeReference.Span, "A binding's parameter that may be absent ('?') is");
        return AgniType.Error;
    }

    private BindingReturn ResolveBindingReturn(SyntaxNode? returnTypeNode, SyntaxNode? parameterList)
    {
        if (returnTypeNode?.ChildNode(SyntaxKind.TypeReference) is not { } typeReference)
        {
            return new BindingReturn(AgniType.Nothing, ForeignReturnForm.Plain, null);
        }

        var type = new TypeSyntax(typeReference);
        if (type.Name.IsMissing || _broken.Contains(typeReference))
        {
            return new BindingReturn(AgniType.Error, ForeignReturnForm.Plain, typeReference);
        }

        if (string.Equals(TextOf(type.Name), "Result", StringComparison.Ordinal) && !type.MayBeAbsent)
        {
            return ResolveResultReturn(typeReference, type);
        }

        BindingReturn plain = ResolveValueType(typeReference);
        if (plain.Type == AgniType.Nothing && plain.Form == ForeignReturnForm.Plain)
        {
            ReportNothingWritten(returnTypeNode, parameterList);
            return plain with { Type = AgniType.Error };
        }

        return plain;
    }

    private BindingReturn ResolveResultReturn(SyntaxNode typeReference, TypeSyntax type)
    {
        SyntaxNode[] arguments = [.. type.Arguments];
        if (arguments.Length != 2)
        {
            Report(
                DiagnosticCodes.ForeignFailureType,
                typeReference.Span,
                $"'Result' in a binding takes two types, what the method gives back and 'ForeignError', as in 'Result<Text, ForeignError>'; here it has {arguments.Length}.");
            return new BindingReturn(AgniType.Error, ForeignReturnForm.Result, typeReference);
        }

        var failure = new TypeSyntax(arguments[1]);
        bool failureIsForeignError = !failure.Name.IsMissing
            && string.Equals(TextOf(failure.Name), ForeignErrorName, StringComparison.Ordinal)
            && !failure.MayBeAbsent
            && !failure.Arguments.Any();
        if (!failureIsForeignError)
        {
            Report(
                DiagnosticCodes.ForeignFailureType,
                arguments[1].Span,
                $"A binding fails with 'ForeignError', the failure value a .NET error becomes; write 'Result<{_tree.TextOf(arguments[0])}, ForeignError>'.",
                fixes: [new SuggestedFix("Use 'ForeignError'", [new TextEdit(Location(arguments[1].Span), ForeignErrorName)], isMachineSafe: false)]);
        }

        BindingReturn inner = ResolveValueType(arguments[0]);
        ForeignReturnForm form = inner.Form == ForeignReturnForm.MayBeAbsent ? ForeignReturnForm.ResultMayBeAbsent : ForeignReturnForm.Result;
        return new BindingReturn(failureIsForeignError ? inner.Type : AgniType.Error, form, arguments[0]);
    }

    private BindingReturn ResolveValueType(SyntaxNode typeReference)
    {
        var type = new TypeSyntax(typeReference);
        ForeignReturnForm form = type.MayBeAbsent ? ForeignReturnForm.MayBeAbsent : ForeignReturnForm.Plain;
        if (type.Name.IsMissing)
        {
            return new BindingReturn(AgniType.Error, form, typeReference);
        }

        string name = TextOf(type.Name);
        if (string.Equals(name, ForeignErrorName, StringComparison.Ordinal))
        {
            Report(
                DiagnosticCodes.ForeignFailureType,
                typeReference.Span,
                "'ForeignError' is only the failure type of a binding, written 'Result<T, ForeignError>'.");
            return new BindingReturn(AgniType.Error, form, typeReference);
        }

        if (type.Arguments.Any() || !type.MayBeAbsent)
        {
            AgniType resolved = ResolveType(typeReference);
            return new BindingReturn(form == ForeignReturnForm.MayBeAbsent && resolved.Kind == TypeKind.Option ? resolved.Element! : resolved, form, typeReference);
        }

        if ((AgniType.FromName(name) ?? FindTypeParameter(name) ?? (_foreignObjectNames.TryGetValue(name, out ForeignObjectType? opaque) && opaque.Arity == 0 ? opaque.Apply([]) : null)) is { } known && known != AgniType.Nothing)
        {
            return new BindingReturn(known, form, typeReference);
        }

        Report(DiagnosticCodes.UnknownType, type.Name.Span, $"'{name}?' is not a type a binding can give back; use Int, Float, Bool, Text or Byte.");
        return new BindingReturn(AgniType.Error, form, typeReference);
    }

    private ComparedMethod? CompareWithDotnet(
        string typeName,
        SyntaxToken nameToken,
        SyntaxNode header,
        List<ParameterSymbol> parameters,
        BindingReturn declared,
        SyntaxNode? parameterList,
        SyntaxNode? returnTypeNode,
        bool isAsync,
        AgniType? objectType,
        TypeLocation location)
    {
        string name = TextOf(nameToken);
        bool constructor = name == "new" && objectType is not null;
        bool setter = name.StartsWith("set_", StringComparison.Ordinal) && objectType is not null;
        string lookupName = constructor ? ForeignLookup.ConstructorName : setter ? name[4..] : name;
        MemberLookupResult found = ForeignLookup.FindMembers(References!, location, lookupName, detailed: objectType is not null);
        if (found.Members.IsEmpty && found.SignatureProblem is { } signatureProblem)
        {
            Report(DiagnosticCodes.ForeignNoMatchingOverload, nameToken.Span, signatureProblem);
            return null;
        }

        if (!found.Found)
        {
            ReportMemberNotFound(typeName, nameToken, found.Problem);
            return null;
        }

        if (constructor || setter || found.Members.Any(m => !m.IsStatic && m.Kind is ForeignMemberKind.Method or ForeignMemberKind.Property))
        {
            ComparedMethod? result = CompareObjectMember(location, nameToken, header, parameters, declared, parameterList, returnTypeNode,
                isAsync, objectType, found.Members, found.SignatureProblem, constructor, setter, out bool handled);
            if (handled)
            {
                return result;
            }
        }

        ForeignMember[] statics = [.. found.Members.Where(m => m.Kind == ForeignMemberKind.Method && m.IsStatic && m.GenericParameters.IsEmpty)];
        if (statics.Length == 0)
        {
            if (found.Members.Any(m => m.Kind == ForeignMemberKind.Method && m.IsStatic && !m.GenericParameters.IsEmpty))
            {
                Report(DiagnosticCodes.ForeignGenericBinding, nameToken.Span, "Declare the .NET method's type parameters in the binding.");
            }
            else
            {
                ReportNotStaticMethod(typeName, name, nameToken, found.Members);
            }

            return null;
        }

        (ForeignMember? exact, ParameterFit[] exactFits, bool ambiguous) = ChooseOverload(statics, parameters, declared, matchResult: true, isAsync, objectType);
        if (exact is null && !ambiguous)
        {
            (exact, exactFits, ambiguous) = ChooseOverload(statics, parameters, declared, matchResult: false, isAsync, objectType);
        }

        if (ambiguous)
        {
            Report(DiagnosticCodes.ForeignNoMatchingOverload, parameterList?.Span ?? header.Span,
                $"More than one static overload of '{typeName}.{name}' matches this binding's delegate signature.");
            return null;
        }

        if (RefuseDatabaseSignature(nameToken, exact, statics))
        {
            return null;
        }

        if (exact is null)
        {
            if (found.SignatureProblem is { } problem)
            {
                Report(DiagnosticCodes.ForeignNoMatchingOverload, nameToken.Span, problem);
            }
            else
            {
                ReportNoMatchingOverload(typeName, nameToken, header, parameters, statics, parameterList, returnTypeNode);
            }

            return null;
        }

        ForeignWait wait = ForeignWaits.Of(exact.ReturnType);
        if ((wait != ForeignWait.None) != isAsync)
        {
            ReportAsyncMismatch(header, exact, wait, nameToken);
            return null;
        }

        if (!CheckReturn(exact, declared, nameToken, parameterList, returnTypeNode, objectType))
        {
            return null;
        }

        ForeignValueType resultType = ObjectValueType(ForeignWaits.Result(exact.ReturnType), objectType, exact.DeclaringType, declared.Type);
        return new ComparedMethod(
            exact.DeclaringType.Assembly,
            [.. exactFits.Select(f => f == ParameterFit.Narrowed)],
            resultType.Narrowed,
            wait,
            ForeignTypes.Bound(exact).Count < exact.Parameters.Length,
            [.. ForeignTypes.Bound(exact).Select((p, i) => ObjectValueType(p.Type, objectType, exact.DeclaringType, parameters[i].Type).DotnetName)],
            resultType.DotnetName,
            [.. ForeignTypes.Bound(exact).Select((p, i) => parameters[i].Type.Kind == TypeKind.Function ? p.Type : null)]);
    }

    private (ForeignMember? Member, ParameterFit[] Fits, bool Ambiguous) ChooseOverload(
        ForeignMember[] statics,
        List<ParameterSymbol> parameters,
        BindingReturn declared,
        bool matchResult,
        bool isAsync,
        AgniType? objectType = null,
        bool constructor = false)
    {
        ForeignMember? chosen = null;
        ParameterFit[] chosenFits = [];
        int fewestNarrowed = int.MaxValue;
        bool chosenLeavesOut = false;
        bool tied = false;
        foreach (ForeignMember candidate in statics.Where(m => ForeignTypes.Bound(m).Count == parameters.Count))
        {
            if (matchResult && ((ForeignWaits.Of(candidate.ReturnType) != ForeignWait.None) != isAsync
                || (constructor ? objectType : ObjectValueType(ForeignWaits.Result(candidate.ReturnType), objectType, candidate.DeclaringType, declared.Type).Type) != declared.Type))
            {
                continue;
            }

            ParameterFit[] fits = [.. ForeignTypes.Bound(candidate).Select((p, i) => ObjectParameterFit(parameters[i].Type, p, objectType, candidate.DeclaringType))];
            if (fits.Any(f => f == ParameterFit.None))
            {
                continue;
            }

            int narrowed = fits.Count(f => f == ParameterFit.Narrowed);
            bool leavesOut = ForeignTypes.Bound(candidate).Count < candidate.Parameters.Length;
            if (narrowed < fewestNarrowed || (narrowed == fewestNarrowed && chosenLeavesOut && !leavesOut))
            {
                chosen = candidate;
                chosenFits = fits;
                fewestNarrowed = narrowed;
                chosenLeavesOut = leavesOut;
                tied = false;
            }
            else if (narrowed == fewestNarrowed && chosenLeavesOut == leavesOut)
            {
                tied = true;
            }
        }

        return (chosen, chosenFits, tied && parameters.Any(p => p.Type.Kind == TypeKind.Function));
    }

    private void ReportMemberNotFound(string typeName, SyntaxToken nameToken, string? problem)
    {
        string name = TextOf(nameToken);
        IReadOnlyList<string> closest = NameDistance.Closest(name, StaticMethodNames(typeName));
        string message = problem ?? $"'{typeName}' has no public method named '{name}'.";
        SuggestedFix? fix = null;
        if (closest.Count == 1 && !message.Contains("Did you mean", StringComparison.Ordinal))
        {
            message += $" Did you mean '{closest[0]}'?";
        }

        if (closest.Count == 1)
        {
            fix = new SuggestedFix($"Bind '{closest[0]}'", [new TextEdit(Location(nameToken.Span), closest[0])], isMachineSafe: false);
        }

        Report(DiagnosticCodes.ForeignMemberNotFound, nameToken.Span, message, fixes: fix is null ? null : [fix]);
    }

    private SortedSet<string> StaticMethodNames(string typeName)
    {
        TypeLookupResult type = ForeignLookup.FindType(References!, typeName);
        var names = new SortedSet<string>(StringComparer.Ordinal);
        if (type.Location is not { } location)
        {
            return names;
        }

        System.Reflection.Metadata.MetadataReader reader = location.Library.Reader;
        foreach (System.Reflection.Metadata.MethodDefinitionHandle handle in reader.GetTypeDefinition(location.Handle).GetMethods())
        {
            System.Reflection.Metadata.MethodDefinition method = reader.GetMethodDefinition(handle);
            bool isPublicStatic = (method.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Public
                && (method.Attributes & MethodAttributes.Static) != 0
                && (method.Attributes & MethodAttributes.SpecialName) == 0;
            if (isPublicStatic)
            {
                names.Add(reader.GetString(method.Name));
            }
        }

        return names;
    }

    private void ReportNotStaticMethod(string typeName, string name, SyntaxToken nameToken, IEnumerable<ForeignMember> members)
    {
        ForeignMember first = members.First();
        string what = first.Kind switch
        {
            ForeignMemberKind.Property => $"'{typeName}.{name}' is a static .NET property; a binding to a static property is",
            ForeignMemberKind.Constructor => $"'{typeName}.{name}' makes a new .NET object; a binding to a constructor is",
            _ when first.IsStatic => $"'{typeName}.{name}' is a generic .NET method; a binding to a generic method is",
            _ => $"'{typeName}.{name}' works on one .NET object (an instance method); binding it without an opaque receiver is",
        };
        ReportNotYetSupported(nameToken.Span, what);
    }

    private void ReportNoMatchingOverload(
        string typeName,
        SyntaxToken nameToken,
        SyntaxNode header,
        List<ParameterSymbol> parameters,
        ForeignMember[] statics,
        SyntaxNode? parameterList,
        SyntaxNode? returnTypeNode)
    {
        string name = TextOf(nameToken);
        string written = $"{name}({string.Join(", ", parameters.Select(p => p.Type.Name))})";
        if (parameters.Any(p => p.Type.Kind == TypeKind.Function))
        {
            Report(DiagnosticCodes.ForeignNoMatchingOverload, parameterList?.Span ?? header.Span,
                $"'{typeName}' has no static method {written} with matching parameter types and delegate signatures.");
            return;
        }

        ForeignMember[] bindable = [.. statics.Where(ForeignTypes.CanBind)];
        ForeignMember[] others = [.. statics.Where(m => !ForeignTypes.CanBind(m))];
        string message = $"'{typeName}' has no static method {written}: no '{name}' takes parameters of these types in this order.";
        if (bindable.Length > 0)
        {
            message += " Bindings that match a real method: " + string.Join("; ", bindable.Select(m => "'" + FnWords(m) + SuggestedHeader(m, null) + "'").Distinct(StringComparer.Ordinal)) + ".";
        }

        if (others.Length > 0)
        {
            string example = others.Select(m => m.Describe()).Order(StringComparer.Ordinal).First();
            message += others.Length == 1
                ? $" One other form uses .NET types that have no Agni type yet: {example}."
                : $" {others.Length} other forms use .NET types that have no Agni type yet, such as {example}.";
        }

        ForeignMember[] sameCount = [.. bindable.Where(m => ForeignTypes.Bound(m).Count == parameters.Count)];
        ForeignMember? suggestion = sameCount.Length == 1 ? sameCount[0] : bindable.Length == 1 ? bindable[0] : null;
        SuggestedFix? fix = null;
        if (suggestion is not null && parameterList is not null && (ForeignWaits.Of(suggestion.ReturnType) != ForeignWait.None) == TreeReader.Has(header, TokenKind.AsyncKeyword))
        {
            int end = returnTypeNode?.Span.End ?? parameterList.Span.End;
            var span = TextSpan.FromBounds(nameToken.Span.Start, end);
            IReadOnlyList<string>? names = ForeignTypes.Bound(suggestion).Count == parameters.Count ? [.. parameters.Select(p => p.Name)] : null;
            string replacement = SuggestedHeader(suggestion, names);
            fix = new SuggestedFix($"Bind 'fn {replacement}'", [new TextEdit(Location(span), replacement)], isMachineSafe: false);
        }

        Report(
            DiagnosticCodes.ForeignNoMatchingOverload,
            parameterList?.Span ?? header.Span,
            message,
            fixes: fix is null ? null : [fix]);
    }

    private static string SuggestedHeader(ForeignMember member, IReadOnlyList<string>? names)
    {
        IEnumerable<string> parameters = ForeignTypes.Bound(member).Select((p, i) =>
        {
            string parameterName = names is not null && names[i].Length > 0
                ? names[i]
                : NameSpelling.LowerCaseWithUnderscores(p.Name) ?? p.Name.ToLowerInvariant();
            AgniType type = ForeignTypes.FromPrimitive(((PrimitiveType)p.Type).Code)!;
            return parameterName + ": " + type.Name;
        });
        return member.Name + "(" + string.Join(", ", parameters) + ")" + ReturnText(ForeignTypes.Of(ForeignWaits.Result(member.ReturnType)));
    }

    private static string ReturnText(ForeignValueType value) =>
        value.Type is null || value.Type == AgniType.Nothing ? string.Empty : " -> " + value.Type.Name + (value.MayBeAbsent ? "?" : string.Empty);

    private bool CheckReturn(ForeignMember member, BindingReturn declared, SyntaxToken nameToken, SyntaxNode? parameterList, SyntaxNode? returnTypeNode, AgniType? objectType = null)
    {
        ForeignType returned = ForeignWaits.Result(member.ReturnType);
        ForeignValueType actual = ObjectValueType(returned, objectType, member.DeclaringType, declared.Type);
        string method = $"{member.DeclaringType.FullNameWithoutArity}.{member.Name}";
        if (actual.Type is null)
        {
            ReportNotYetSupported(
                (returnTypeNode ?? (SyntaxElement?)parameterList ?? nameToken).Span,
                $"'{method}' gives back {actual.DotnetName}, which has no Agni type yet; binding it is");
            return false;
        }

        if (actual.Type != declared.Type)
        {
            ReportWrongReturn(method, actual, declared, parameterList, returnTypeNode, nameToken);
            return false;
        }

        if (returned is GenericInstanceType { IsNullableValueType: true })
        {
            ReportNotYetSupported(
                (declared.TypeNode ?? returnTypeNode ?? (SyntaxElement?)parameterList ?? nameToken).Span,
                $"'{method}' gives back {actual.DotnetName}, a .NET number that may be absent; binding such a method is");
            return false;
        }

        if (actual.MayBeAbsent && declared.Form is ForeignReturnForm.Plain or ForeignReturnForm.Result && declared.TypeNode is { } typeNode)
        {
            string reason = returned.Nullability == Nullability.MayBeNull
                ? ".NET marks this result as one that may be null"
                : ".NET does not promise that this result is never null";
            Report(
                DiagnosticCodes.ForeignResultMayBeAbsent,
                typeNode.Span,
                $"'{method}' may give back no value at all: {reason}. Write '{_tree.TextOf(typeNode)}?' so the absent case must be handled where the binding is called.",
                fixes: [new SuggestedFix($"Write '{_tree.TextOf(typeNode)}?'", [new TextEdit(Location(new TextSpan(typeNode.Span.End, 0)), "?")], isMachineSafe: false)]);
            return false;
        }

        return true;
    }

    private void ReportWrongReturn(
        string method,
        ForeignValueType actual,
        BindingReturn declared,
        SyntaxNode? parameterList,
        SyntaxNode? returnTypeNode,
        SyntaxToken nameToken)
    {
        string gives = actual.Type == AgniType.Nothing
            ? "gives back nothing"
            : $"gives back {actual.DotnetName}, which is {actual.Type!.Name} in Agni";
        string says = declared.Type == AgniType.Nothing ? "gives back nothing" : $"gives back {declared.Type.Name}";
        string message = $"'{method}' {gives}, but the binding says it {says}.";
        SuggestedFix? fix = null;
        if (declared.Form == ForeignReturnForm.Plain && parameterList is not null)
        {
            string wanted = ReturnText(actual);
            TextSpan span = returnTypeNode is null
                ? new TextSpan(parameterList.Span.End, 0)
                : TextSpan.FromBounds(parameterList.Span.End, returnTypeNode.Span.End);
            string title = wanted.Length == 0 ? "Remove the '->' part" : $"Write '{wanted.TrimStart()}'";
            fix = new SuggestedFix(title, [new TextEdit(Location(span), wanted)], isMachineSafe: false);
        }
        else if (declared.TypeNode is { } inner && actual.Type is { } type)
        {
            fix = new SuggestedFix($"Write '{type.Name}'", [new TextEdit(Location(inner.Span), type.Name)], isMachineSafe: false);
        }

        Report(
            DiagnosticCodes.ForeignReturnTypeWrong,
            (declared.TypeNode ?? returnTypeNode ?? (SyntaxElement?)parameterList ?? nameToken).Span,
            message,
            fixes: fix is null ? null : [fix]);
    }

    private static AgniType BindingResultType(BindingReturn declared) => declared.Form switch
    {
        ForeignReturnForm.Plain => declared.Type,
        ForeignReturnForm.MayBeAbsent => BuiltInTypes.OptionOf(declared.Type),
        ForeignReturnForm.Result => BuiltInTypes.ResultOf(declared.Type, BuiltInTypes.ForeignError),
        _ => BuiltInTypes.ResultOf(BuiltInTypes.OptionOf(declared.Type), BuiltInTypes.ForeignError),
    };

    private sealed record ComparedMethod(string Library, IReadOnlyList<bool> NarrowedParameters, bool NarrowedReturn, ForeignWait Wait, bool LeavesOutCancel, IReadOnlyList<string> ClrParameters, string ClrReturn, IReadOnlyList<ForeignType?> DelegateParameters, string? ClrMemberName = null, bool IsInstance = false, ForeignGenericBinding? Generic = null);

    private sealed record BindingReturn(AgniType Type, ForeignReturnForm Form, SyntaxNode? TypeNode);
}
