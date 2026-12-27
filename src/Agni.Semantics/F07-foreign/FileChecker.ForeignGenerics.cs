using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using Agni.Diagnostics;
using Agni.Metadata;
using Agni.Metadata.Foreign;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private static int GenericArity(string name)
    {
        int tick = name.LastIndexOf('`');
        return tick >= 0 && int.TryParse(name.AsSpan(tick + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int arity)
            ? arity : 0;
    }

    private static bool UnconstrainedForeignParameter(ForeignGenericParameter parameter) =>
        parameter.Constraints.IsEmpty && (parameter.Attributes & GenericParameterAttributes.SpecialConstraintMask) == 0;

    private AgniType ResolveForeignObject(SyntaxNode reference, ForeignObjectType opaque)
    {
        AgniType[] arguments = [.. new TypeSyntax(reference).Arguments.Select(ResolveType)];
        if (arguments.Length != opaque.Arity || arguments.Any(t => !t.IsError && !ForeignGenericBinding.IsArgument(t)))
        {
            Report(DiagnosticCodes.ForeignGenericBinding, reference.Span,
                $"Give '{opaque.Name}' exactly {opaque.Arity} supported type arguments.");
            return AgniType.Error;
        }

        return arguments.Any(t => t.IsError) ? AgniType.Error : opaque.Apply(arguments);
    }

    private ComparedMethod? CompareGenericMember(
        string typeName, SyntaxToken nameToken, List<ParameterSymbol> parameters, BindingReturn declared,
        bool isAsync, ForeignObjectType? opaque, IReadOnlyList<AgniType> typeParameters, TypeLocation location)
    {
        string name = TextOf(nameToken);
        bool constructor = name == "new" && opaque is not null;
        bool setter = name.StartsWith("set_", StringComparison.Ordinal) && opaque is not null;
        AgniType? first = parameters.FirstOrDefault()?.Type;
        bool receiver = !constructor && opaque is not null && first?.ForeignObject == opaque;
        AgniType? owner = constructor ? declared.Type : receiver ? first : declared.Type;
        IReadOnlyList<AgniType> ownerArguments = owner is not null && owner.ForeignObject == opaque && opaque is not null
            ? owner.Parameters : [];
        AgniType[] methodArguments = [.. typeParameters.Where(t => !ownerArguments.Contains(t))];
        string lookupName = constructor ? ForeignLookup.ConstructorName : setter ? name[4..] : name;
        MemberLookupResult found = ForeignLookup.FindMembers(References!, location, lookupName, detailed: true);
        if (ownerArguments.Count == GenericArity(typeName) && (!constructor || owner?.ForeignObject == opaque
            && (location.Library.Reader.GetTypeDefinition(location.Handle).Attributes & TypeAttributes.Abstract) == 0))
        {
            var matches = new List<(ComparedMethod Method, int Narrowed)>();
            foreach (ForeignMember candidate in found.Members)
            {
                ForeignMember? member = candidate.Kind == ForeignMemberKind.Property
                    ? receiver && candidate.Parameters.IsEmpty ? setter ? candidate.Setter : candidate.Getter : null
                    : setter ? null : candidate;
                if (member is null || member.Kind is not (ForeignMemberKind.Method or ForeignMemberKind.Constructor)
                    || member.IsStatic == (receiver || constructor) || member.GenericParameters.Length != methodArguments.Length
                    || (!constructor && !receiver && candidate.Kind == ForeignMemberKind.Property)
                    || member.TypeParameters.Any(p => !UnconstrainedForeignParameter(p)))
                {
                    continue;
                }

                ComparedMethod? match = MatchGenericMember(member, parameters, declared, isAsync, receiver, constructor,
                    owner, ownerArguments, methodArguments);
                if (match is not null)
                {
                    matches.Add((match, match.NarrowedParameters.Count(static n => n)));
                }
            }

            if (matches.Count > 0)
            {
                int best = matches.Min(m => m.Narrowed);
                var exact = matches.Where(m => m.Narrowed == best).Take(2).ToArray();
                if (exact.Length == 1)
                {
                    ComparedMethod selected = exact[0].Method;
                    return RefuseDatabaseSignature(nameToken, selected.Generic!.Member, []) ? null : selected;
                }
            }
        }

        if (RefuseDatabaseSignature(nameToken, null, found.Members))
        {
            return null;
        }

        Report(DiagnosticCodes.ForeignGenericBinding, nameToken.Span,
            found.SignatureProblem ?? $"'{name}' must match exactly one supported .NET generic signature, including its receiver, type parameters and result.");
        return null;
    }

    private static ComparedMethod? MatchGenericMember(
        ForeignMember member, List<ParameterSymbol> parameters, BindingReturn declared, bool isAsync, bool receiver,
        bool constructor, AgniType? owner, IReadOnlyList<AgniType> ownerArguments, IReadOnlyList<AgniType> methodArguments)
    {
        IReadOnlyList<ForeignParameter> bound = ForeignTypes.Bound(member);
        int offset = receiver ? 1 : 0;
        ForeignWait wait = ForeignWaits.Of(member.ReturnType);
        if (bound.Count + offset != parameters.Count || isAsync != (wait != ForeignWait.None))
        {
            return null;
        }

        var narrowed = new bool[parameters.Count];
        var clrParameters = new string[parameters.Count];
        if (receiver)
        {
            clrParameters[0] = member.DeclaringType.FullName;
        }

        for (int i = 0; i < bound.Count; i++)
        {
            ForeignValueType value = MatchGenericValue(bound[i].Type, parameters[i + offset].Type, member.DeclaringType,
                owner, ownerArguments, methodArguments);
            if (value.Type is null || bound[i].Passing != ParameterPassing.Value || bound[i].IsParams)
            {
                return null;
            }

            narrowed[i + offset] = value.Narrowed;
            clrParameters[i + offset] = value.DotnetName;
        }

        ForeignType returned = ForeignWaits.Result(member.ReturnType);
        bool array = returned is ArrayType { IsSingleDimensionZeroBased: true };
        bool absent = declared.Form is ForeignReturnForm.MayBeAbsent or ForeignReturnForm.ResultMayBeAbsent;
        ForeignValueType result = constructor ? new ForeignValueType(owner, false, member.DeclaringType.FullName)
            : array && declared.Type.Kind == TypeKind.List && returned is ArrayType items
                && MatchGenericValue(items.Element, declared.Type.Element!, member.DeclaringType, owner, ownerArguments, methodArguments) is { Type: not null, Narrowed: false }
                ? new ForeignValueType(declared.Type, returned.Nullability == Nullability.MayBeNull, returned.Describe())
                : MatchGenericValue(returned, declared.Type, member.DeclaringType, owner, ownerArguments, methodArguments);
        if (result.Type is null || result.MayBeAbsent && !absent
            || absent && (array || result.Type.Kind is not (TypeKind.ForeignObject or TypeKind.Text))
            || UnsupportedGenericResult(result.Type))
        {
            return null;
        }

        var generic = new ForeignGenericBinding(member, ownerArguments, methodArguments, array);
        return new ComparedMethod(member.DeclaringType.Assembly, narrowed, result.Narrowed, wait,
            bound.Count < member.Parameters.Length, clrParameters, result.DotnetName, new ForeignType?[parameters.Count],
            member.Name, receiver, generic);
    }

    private static bool UnsupportedGenericResult(AgniType type) =>
        (type.Kind == TypeKind.List ? type.Element! : type).Kind is TypeKind.Record or TypeKind.Choice;

    private static ForeignValueType MatchGenericValue(
        ForeignType clr, AgniType agni, NamedType declaring, AgniType? owner,
        IReadOnlyList<AgniType> ownerArguments, IReadOnlyList<AgniType> methodArguments)
    {
        if (clr is GenericParameterType slot)
        {
            IReadOnlyList<AgniType> arguments = slot.BelongsToMethod ? methodArguments : ownerArguments;
            return new ForeignValueType(slot.Index < arguments.Count && arguments[slot.Index] == agni ? agni : null,
                clr.Nullability == Nullability.MayBeNull, clr.Describe());
        }

        if (agni == owner && clr is GenericInstanceType instance && instance.Definition.FullName == declaring.FullName
            && instance.Definition.Assembly == declaring.Assembly && instance.Arguments.Length == ownerArguments.Count
            && instance.Arguments.Select((arg, i) => MatchGenericValue(arg, ownerArguments[i], declaring, null,
                ownerArguments, methodArguments) is { Type: not null, Narrowed: false }).All(static match => match))
        {
            return new ForeignValueType(agni, clr.Nullability != Nullability.NotNull, declaring.FullName);
        }

        ForeignValueType value = ObjectValueType(clr, owner?.Kind == TypeKind.ForeignObject ? owner : null, declaring);
        return value.Type == agni && clr is not GenericInstanceType ? value : value with { Type = null };
    }
}
