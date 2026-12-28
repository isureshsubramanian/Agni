using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;

namespace Agni.Metadata.Foreign;

public sealed record TypeLookupResult(TypeLocation? Location, string? Problem)
{
    public bool Found => Location is not null;
}

public sealed record MemberLookupResult(ImmutableArray<ForeignMember> Members, string? Problem)
{
    public bool Found => Problem is null;

    public string? SignatureProblem { get; init; }
}

public static class ForeignLookup
{
    public const string ConstructorName = ".ctor";

    private const string CompilerServices = "System.Runtime.CompilerServices";

    public static TypeLookupResult FindType(ReferenceSet references, string typeName)
    {
        ArgumentNullException.ThrowIfNull(references);
        string? inputProblem = CheckName(typeName, "type");
        if (inputProblem is not null)
        {
            return new TypeLookupResult(null, inputProblem);
        }

        TypeKey key = TypeKey.Parse(typeName.Trim());
        TypeLocation? location = references.FindType(key);
        if (location is not null)
        {
            return new TypeLookupResult(location, null);
        }

        IReadOnlyList<TypeKey> similar = references.SimilarTypes(key);
        string hint = similar.Count == 0
            ? string.Empty
            : " Did you mean " + string.Join(" or ", similar.Take(5).Select(static k => k.FullName)) + "?";
        return new TypeLookupResult(
            null,
            $"No public type named '{key.FullName}' was found in the .NET reference libraries.{hint}");
    }

    public static MemberLookupResult FindMembers(ReferenceSet references, string typeName, string memberName, bool detailed = false)
    {
        ArgumentNullException.ThrowIfNull(references);
        TypeLookupResult type = FindType(references, typeName);
        if (type.Location is not TypeLocation location)
        {
            return new MemberLookupResult([], type.Problem);
        }

        return FindMembers(references, location, memberName, detailed);
    }

    public static MemberLookupResult FindMembers(ReferenceSet references, TypeLocation location, string memberName, bool detailed = false)
    {
        ArgumentNullException.ThrowIfNull(references);
        ArgumentNullException.ThrowIfNull(location);
        string? memberProblem = CheckName(memberName, "member");
        if (memberProblem is not null)
        {
            return new MemberLookupResult([], memberProblem);
        }

        string wanted = memberName.Trim();
        try
        {
            var reader = new TypeReader(references, location, detailed);
            ImmutableArray<ForeignMember> members = reader.Members(wanted);
            if (!members.IsEmpty || reader.SignatureProblem is { Length: > 0 })
            {
                return new MemberLookupResult(members, members.IsEmpty ? reader.SignatureProblem : null)
                {
                    SignatureProblem = reader.SignatureProblem,
                };
            }

            ImmutableArray<string> sameNameIgnoringCase = [.. reader.PublicMemberNames()
                .Where(name => string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.Ordinal)];
            string hint = sameNameIgnoringCase.IsEmpty
                ? string.Empty
                : " Did you mean " + string.Join(" or ", sameNameIgnoringCase.Select(static n => $"'{n}'")) + "? Names are case-sensitive.";
            return new MemberLookupResult(
                [],
                $"The type '{location.Key.FullName}' has no public method, property or constructor named '{wanted}'.{hint}");
        }
        catch (Exception exception) when (IsSignatureFailure(exception))
        {
            string problem = CannotRead(location.Key.FullName, wanted, exception);
            return new MemberLookupResult([], problem) { SignatureProblem = problem };
        }
    }

    public static MemberLookupResult FindConstructors(ReferenceSet references, string typeName) =>
        FindMembers(references, typeName, ConstructorName);

    public static ForeignTypeDefinition DescribeType(ReferenceSet references, TypeLocation location, bool includeMembers = true)
    {
        ArgumentNullException.ThrowIfNull(references);
        ArgumentNullException.ThrowIfNull(location);
        try
        {
            return new TypeReader(references, location, detailed: true).Describe(includeMembers);
        }
        catch (Exception exception) when (IsSignatureFailure(exception))
        {
            var type = new NamedType(location.Key.Namespace, location.Key.Name, location.Library.Name, NamedTypeKind.Unknown);
            return new ForeignTypeDefinition(type, [], [], [], false, null)
            {
                Problem = CannotRead(location.Key.FullName, null, exception),
            };
        }
    }

    private static bool IsSignatureFailure(Exception exception) =>
        exception is BadImageFormatException or UnreadableSignatureException or InsufficientExecutionStackException;

    private static string CannotRead(string type, string? member, Exception exception)
    {
        string subject = member is null ? type : type + "." + member;
        string reason = exception is UnreadableSignatureException
            ? exception.Message
            : "the .NET metadata is invalid or unsupported";
        return $"Cannot read the .NET signature of '{subject}': {reason}.";
    }

    private static string? CheckName(string? name, string what)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return $"No {what} name was given.";
        }

        return name.Trim().Any(char.IsWhiteSpace) ? $"The {what} name '{name}' contains a space; .NET names never do." : null;
    }

    private sealed class TypeReader
    {
        private readonly bool _detailed;
        private readonly TypeLocation _location;
        private readonly LibraryFile _library;
        private readonly MetadataReader _reader;
        private readonly TypeDefinition _type;
        private readonly SignatureTypeDecoder _decoder;
        private readonly NamedType _declaringType;
        private readonly ImmutableArray<string> _typeGenericNames;
        private readonly List<string> _memberProblems = [];
        private HashSet<MethodDefinitionHandle>? _accessors;

        public TypeReader(ReferenceSet references, TypeLocation location, bool detailed = false)
        {
            _detailed = detailed;
            _location = location;
            _library = location.Library;
            _reader = _library.Reader;
            _type = _reader.GetTypeDefinition(location.Handle);
            _decoder = new SignatureTypeDecoder(references, _library);
            _declaringType = new NamedType(
                location.Key.Namespace,
                location.Key.Name,
                _library.Name,
                SignatureTypeDecoder.KindOfDefinition(_library, location.Handle));
            _typeGenericNames = GenericNames(_type.GetGenericParameters());
        }

        public string? SignatureProblem => _memberProblems.Count == 0 ? null : _memberProblems[0];

        private HashSet<MethodDefinitionHandle> Accessors()
        {
            if (_accessors is not null)
            {
                return _accessors;
            }

            var handles = new HashSet<MethodDefinitionHandle>();
            foreach (PropertyDefinitionHandle handle in _type.GetProperties())
            {
                PropertyAccessors accessors = _reader.GetPropertyDefinition(handle).GetAccessors();
                AddAccessor(handles, accessors.Getter);
                AddAccessor(handles, accessors.Setter);
                foreach (MethodDefinitionHandle other in accessors.Others)
                {
                    AddAccessor(handles, other);
                }
            }

            foreach (EventDefinitionHandle handle in _type.GetEvents())
            {
                EventAccessors accessors = _reader.GetEventDefinition(handle).GetAccessors();
                AddAccessor(handles, accessors.Adder);
                AddAccessor(handles, accessors.Remover);
                AddAccessor(handles, accessors.Raiser);
                foreach (MethodDefinitionHandle other in accessors.Others)
                {
                    AddAccessor(handles, other);
                }
            }

            return _accessors = handles;
        }

        public ForeignTypeDefinition Describe(bool includeMembers)
        {
            var context = new GenericParameterNames(_typeGenericNames, []);
            var members = ImmutableArray.CreateBuilder<ForeignMember>();
            ForeignMember? invoke = null;
            string? baseType = SignatureTypeDecoder.BaseTypeName(_library, _location.Handle);
            bool isDelegate = baseType == "System.MulticastDelegate";
            if (includeMembers)
            {
                foreach (MethodDefinitionHandle handle in _type.GetMethods())
                {
                    MethodDefinition method = _reader.GetMethodDefinition(handle);
                    if (IsPublic(method) && !Accessors().Contains(handle)
                        && ReadMember(method.Name, () => MethodMember(method)) is { } member)
                    {
                        members.Add(member);
                        if (isDelegate && !member.IsStatic && member.Name == "Invoke")
                        {
                            invoke = member;
                        }
                    }
                }

                foreach (PropertyDefinitionHandle handle in _type.GetProperties())
                {
                    PropertyDefinition property = _reader.GetPropertyDefinition(handle);
                    if (ReadMember(property.Name, () => PropertyMember(property)) is { } member)
                    {
                        members.Add(member);
                    }
                }

                foreach (FieldDefinitionHandle handle in _type.GetFields())
                {
                    FieldDefinition field = _reader.GetFieldDefinition(handle);
                    if ((field.Attributes & FieldAttributes.FieldAccessMask) == FieldAttributes.Public
                        && ReadMember(field.Name, () => FieldMember(field, context)) is { } member)
                    {
                        members.Add(member);
                    }
                }

                foreach (EventDefinitionHandle handle in _type.GetEvents())
                {
                    EventDefinition @event = _reader.GetEventDefinition(handle);
                    if (ReadMember(@event.Name, () => EventMember(@event, context)) is { } member)
                    {
                        members.Add(member);
                    }
                }
            }

            return new ForeignTypeDefinition(_declaringType, GenericParameters(_type.GetGenericParameters(), context, NullableContext(null)),
                members.ToImmutable(), includeMembers ? [.. _type.GetNestedTypes().Where(_library.IsVisible).Select(_library.KeyOf)] : [], isDelegate, invoke)
            {
                MemberProblems = [.. _memberProblems],
                IsBoxableStruct = baseType == "System.ValueType" && !AttributeReader.Has(_reader, _type.GetCustomAttributes(),
                    "System.Runtime.CompilerServices", "IsByRefLikeAttribute"),
            };
        }

        public ImmutableArray<ForeignMember> Members(string name)
        {
            var members = ImmutableArray.CreateBuilder<ForeignMember>();
            foreach (MethodDefinitionHandle handle in _type.GetMethods())
            {
                MethodDefinition method = _reader.GetMethodDefinition(handle);
                if (_reader.StringComparer.Equals(method.Name, name) && IsPublic(method) && !Accessors().Contains(handle))
                {
                    if (ReadMember(method.Name, () => MethodMember(method)) is { } member)
                    {
                        members.Add(member);
                    }
                }
            }

            foreach (PropertyDefinitionHandle handle in _type.GetProperties())
            {
                PropertyDefinition property = _reader.GetPropertyDefinition(handle);
                if (_reader.StringComparer.Equals(property.Name, name) && ReadMember(property.Name, () => PropertyMember(property)) is ForeignMember member)
                {
                    members.Add(member);
                }
            }

            return members.ToImmutable();
        }

        public IEnumerable<string> PublicMemberNames()
        {
            foreach (MethodDefinitionHandle handle in _type.GetMethods())
            {
                MethodDefinition method = _reader.GetMethodDefinition(handle);
                if (IsPublic(method) && !Accessors().Contains(handle))
                {
                    yield return _reader.GetString(method.Name);
                }
            }

            foreach (PropertyDefinitionHandle handle in _type.GetProperties())
            {
                yield return _reader.GetString(_reader.GetPropertyDefinition(handle).Name);
            }
        }

        private ForeignMember? ReadMember(StringHandle name, Func<ForeignMember?> read)
        {
            try
            {
                return read();
            }
            catch (Exception exception) when (IsSignatureFailure(exception))
            {
                _memberProblems.Add(CannotRead(_declaringType.FullName, _reader.GetString(name), exception));
                return null;
            }
        }

        private ForeignMember FieldMember(FieldDefinition field, GenericParameterNames context)
        {
            CustomAttributeHandleCollection attributes = field.GetCustomAttributes();
            return new ForeignMember(ForeignMemberKind.Field, _declaringType, _reader.GetString(field.Name),
                (field.Attributes & FieldAttributes.Static) != 0, [], [],
                ApplyNullability(_decoder.DecodeField(field.Signature, context), attributes, NullableContext(attributes)),
                AttributeReader.Obsolete(_reader, attributes), CanRead: true,
                CanWrite: (field.Attributes & (FieldAttributes.Literal | FieldAttributes.InitOnly)) == 0);
        }

        private ForeignMember MethodMember(MethodDefinition method)
        {
            ImmutableArray<string> methodGenericNames = GenericNames(method.GetGenericParameters());
            var context = new GenericParameterNames(_typeGenericNames, methodGenericNames);
            MethodSignature<ForeignType> signature = _decoder.DecodeMethod(method.Signature, context);
            if (signature.Header.Kind != SignatureKind.Method || signature.GenericParameterCount != methodGenericNames.Length
                || signature.Header.IsInstance == ((method.Attributes & MethodAttributes.Static) != 0))
            {
                throw new BadImageFormatException();
            }

            byte? contextFlag = NullableContext(method.GetCustomAttributes());
            Parameter?[] rows = ParameterRows(method, signature.ParameterTypes.Length);
            CustomAttributeHandleCollection? returnAttributes = rows[0]?.GetCustomAttributes();
            ForeignType returnType = ApplyNullability(signature.ReturnType, returnAttributes, contextFlag);
            if (_detailed && returnAttributes is CustomAttributeHandleCollection known)
            {
                returnType = ApplyFlow(returnType, known, "MaybeNullAttribute", "NotNullAttribute");
            }

            bool isConstructor = _reader.StringComparer.Equals(method.Name, ConstructorName);
            if (isConstructor && (!signature.Header.IsInstance || signature.ReturnType is not PrimitiveType { IsVoid: true }))
            {
                throw new BadImageFormatException();
            }

            return new ForeignMember(
                isConstructor ? ForeignMemberKind.Constructor : ForeignMemberKind.Method,
                _declaringType,
                _reader.GetString(method.Name),
                (method.Attributes & MethodAttributes.Static) != 0,
                methodGenericNames,
                Parameters(signature.ParameterTypes, rows, contextFlag),
                returnType,
                AttributeReader.Obsolete(_reader, method.GetCustomAttributes()),
                CanRead: false,
                CanWrite: false)
            {
                TypeParameters = _detailed ? GenericParameters(method.GetGenericParameters(), context, contextFlag) : [],
            };
        }

        private ForeignMember? PropertyMember(PropertyDefinition property)
        {
            PropertyAccessors accessors = property.GetAccessors();
            bool canRead = IsPublicAccessor(accessors.Getter);
            bool canWrite = IsPublicAccessor(accessors.Setter);
            if (!canRead && !canWrite)
            {
                return null;
            }

            var context = new GenericParameterNames(_typeGenericNames, []);
            MethodSignature<ForeignType> signature = _decoder.DecodeMethod(property.Signature, context);
            if (signature.Header.Kind != SignatureKind.Property)
            {
                throw new BadImageFormatException();
            }

            MethodDefinitionHandle anyAccessor = canRead ? accessors.Getter : accessors.Setter;
            MethodDefinition accessor = _reader.GetMethodDefinition(anyAccessor);
            byte? accessorContext = NullableContext(accessor.GetCustomAttributes());
            byte? typeContext = NullableContext(null);
            CustomAttributeHandleCollection attributes = property.GetCustomAttributes();
            ForeignType type = ApplyNullability(signature.ReturnType, attributes, typeContext);
            ForeignMember? getter = PublicAccessor(accessors.Getter);
            ForeignMember? setter = PublicAccessor(accessors.Setter);
            if (_detailed)
            {
                type = ApplyNullability(signature.ReturnType, attributes, accessorContext);
                if (getter is not null)
                {
                    getter = getter with { ReturnType = ApplyFlow(getter.ReturnType, attributes, "MaybeNullAttribute", "NotNullAttribute") };
                }

                if (setter is not null && !setter.Parameters.IsEmpty)
                {
                    ForeignParameter value = setter.Parameters[^1];
                    value = value with { Type = ApplyFlow(value.Type, attributes, "AllowNullAttribute", "DisallowNullAttribute") };
                    setter = setter with { Parameters = setter.Parameters.SetItem(setter.Parameters.Length - 1, value) };
                }
            }
            Parameter?[] rows = ParameterRows(accessor, signature.ParameterTypes.Length + (canRead ? 0 : 1));
            ObsoleteInfo? obsolete = AttributeReader.Obsolete(_reader, property.GetCustomAttributes())
                ?? AttributeReader.Obsolete(_reader, accessor.GetCustomAttributes());
            return new ForeignMember(
                ForeignMemberKind.Property,
                _declaringType,
                _reader.GetString(property.Name),
                !signature.Header.IsInstance,
                [],
                Parameters(signature.ParameterTypes, rows, accessorContext),
                type,
                obsolete,
                CanRead: getter is not null,
                CanWrite: setter is not null)
            {
                Getter = _detailed ? getter : null,
                Setter = _detailed ? setter : null,
            };
        }

        private ForeignMember? EventMember(EventDefinition @event, GenericParameterNames context)
        {
            EventAccessors accessors = @event.GetAccessors();
            ForeignMember? adder = PublicAccessor(accessors.Adder);
            ForeignMember? remover = PublicAccessor(accessors.Remover);
            ForeignMember? raiser = PublicAccessor(accessors.Raiser);
            if ((adder ?? remover ?? raiser) is not ForeignMember accessor)
            {
                return null;
            }

            CustomAttributeHandleCollection attributes = @event.GetCustomAttributes();
            return new ForeignMember(ForeignMemberKind.Event, _declaringType, _reader.GetString(@event.Name), accessor.IsStatic,
                [], [], ApplyNullability(_decoder.DecodeHandle(_reader, @event.Type, context), attributes, NullableContext(attributes)),
                AttributeReader.Obsolete(_reader, attributes), CanRead: false, CanWrite: false)
            {
                Adder = adder,
                Remover = remover,
                Raiser = raiser,
            };
        }

        private ForeignMember? PublicAccessor(MethodDefinitionHandle handle)
        {
            if (!IsPublicAccessor(handle))
            {
                return null;
            }

            MethodDefinition method = _reader.GetMethodDefinition(handle);
            return ReadMember(method.Name, () => MethodMember(method));
        }

        private ImmutableArray<ForeignGenericParameter> GenericParameters(
            GenericParameterHandleCollection handles, GenericParameterNames context, byte? contextFlag)
        {
            var parameters = ImmutableArray.CreateBuilder<ForeignGenericParameter>(handles.Count);
            foreach (GenericParameterHandle handle in handles)
            {
                GenericParameter parameter = _reader.GetGenericParameter(handle);
                var constraints = ImmutableArray.CreateBuilder<ForeignType>();
                foreach (GenericParameterConstraintHandle constraintHandle in parameter.GetConstraints())
                {
                    GenericParameterConstraint constraint = _reader.GetGenericParameterConstraint(constraintHandle);
                    constraints.Add(ApplyNullability(_decoder.DecodeHandle(_reader, constraint.Type, context),
                        constraint.GetCustomAttributes(), contextFlag));
                }

                Nullability nullability = (parameter.Attributes & GenericParameterAttributes.NotNullableValueTypeConstraint) != 0
                    ? Nullability.NotApplicable
                    : ApplyNullability(new PrimitiveType(PrimitiveTypeCode.Object), parameter.GetCustomAttributes(), contextFlag).Nullability;
                parameters.Add(new ForeignGenericParameter(_reader.GetString(parameter.Name), parameter.Index,
                    parameter.Attributes, nullability, constraints.ToImmutable()));
            }

            return parameters.MoveToImmutable();
        }

        private ImmutableArray<ForeignParameter> Parameters(ImmutableArray<ForeignType> types, Parameter?[] rows, byte? contextFlag)
        {
            var parameters = ImmutableArray.CreateBuilder<ForeignParameter>(types.Length);
            for (int i = 0; i < types.Length; i++)
            {
                Parameter? row = rows[i + 1];
                CustomAttributeHandleCollection? attributes = row?.GetCustomAttributes();
                ForeignType type = ApplyNullability(types[i], attributes, contextFlag);
                ParameterAttributes flags = row?.Attributes ?? ParameterAttributes.None;
                ParameterPassing passing = ParameterPassing.Value;
                if (type is ByRefType byRef)
                {
                    passing = PassingOf(byRef, flags, attributes);
                    type = byRef.Element;
                }

                if (_detailed && passing != ParameterPassing.Out && attributes is CustomAttributeHandleCollection inputAttributes)
                {
                    type = ApplyFlow(type, inputAttributes, "AllowNullAttribute", "DisallowNullAttribute");
                }

                bool isParams = attributes is CustomAttributeHandleCollection paramAttributes
                    && (AttributeReader.Has(_reader, paramAttributes, "System", "ParamArrayAttribute")
                        || AttributeReader.Has(_reader, paramAttributes, CompilerServices, "ParamCollectionAttribute"));
                string name = row is Parameter named && !named.Name.IsNil
                    ? _reader.GetString(named.Name)
                    : "arg" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                parameters.Add(new ForeignParameter(name, type, passing, isParams, (flags & ParameterAttributes.Optional) != 0));
            }

            return parameters.MoveToImmutable();
        }

        private ParameterPassing PassingOf(ByRefType byRef, ParameterAttributes flags, CustomAttributeHandleCollection? attributes)
        {
            bool hasOut = (flags & ParameterAttributes.Out) != 0;
            bool hasIn = (flags & ParameterAttributes.In) != 0;
            if (attributes is CustomAttributeHandleCollection known)
            {
                if (AttributeReader.Has(_reader, known, CompilerServices, "RequiresLocationAttribute"))
                {
                    return ParameterPassing.RefReadOnly;
                }

                if (AttributeReader.Has(_reader, known, CompilerServices, "IsReadOnlyAttribute"))
                {
                    return ParameterPassing.In;
                }
            }

            if (byRef.IsReadOnly || (hasIn && !hasOut))
            {
                return ParameterPassing.In;
            }

            return hasOut && !hasIn ? ParameterPassing.Out : ParameterPassing.Ref;
        }

        private Parameter?[] ParameterRows(MethodDefinition method, int parameterCount)
        {
            var rows = new Parameter?[parameterCount + 1];
            foreach (ParameterHandle handle in method.GetParameters())
            {
                Parameter parameter = _reader.GetParameter(handle);
                int index = parameter.SequenceNumber;
                if ((uint)index > (uint)parameterCount || rows[index] is not null)
                {
                    throw new BadImageFormatException();
                }

                rows[index] = parameter;
            }

            return rows;
        }

        private ForeignType ApplyNullability(ForeignType type, CustomAttributeHandleCollection? attributes, byte? contextFlag) =>
            NullabilityApplier.Apply(type, attributes is CustomAttributeHandleCollection own
                ? AttributeReader.NullableFlags(_reader, own, "NullableAttribute")
                : null, contextFlag, _detailed);

        private ForeignType ApplyFlow(ForeignType type, CustomAttributeHandleCollection attributes, string nullable, string nonNullable)
        {
            if (!type.IsValueType && AttributeReader.Has(_reader, attributes, "System.Diagnostics.CodeAnalysis", nullable))
            {
                return type with { Nullability = Nullability.MayBeNull };
            }

            return !type.IsValueType && AttributeReader.Has(_reader, attributes, "System.Diagnostics.CodeAnalysis", nonNullable)
                ? type with { Nullability = Nullability.NotNull }
                : type;
        }

        private byte? NullableContext(CustomAttributeHandleCollection? memberAttributes)
        {
            if (memberAttributes is CustomAttributeHandleCollection known && AttributeReader.NullableFlags(_reader, known, "NullableContextAttribute") is [byte own])
            {
                return own;
            }

            TypeDefinitionHandle current = _location.Handle;
            while (!current.IsNil)
            {
                TypeDefinition type = _reader.GetTypeDefinition(current);
                if (AttributeReader.NullableFlags(_reader, type.GetCustomAttributes(), "NullableContextAttribute") is [byte flag])
                {
                    return flag;
                }

                current = type.GetDeclaringType();
            }

            return _detailed
                && AttributeReader.NullableFlags(_reader, _reader.GetModuleDefinition().GetCustomAttributes(), "NullableContextAttribute") is [byte moduleFlag]
                ? moduleFlag
                : null;
        }

        private bool IsPublicAccessor(MethodDefinitionHandle handle) =>
            !handle.IsNil && IsPublic(_reader.GetMethodDefinition(handle));

        private static bool IsPublic(MethodDefinition method) =>
            (method.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Public;

        private ImmutableArray<string> GenericNames(GenericParameterHandleCollection handles) =>
            [.. handles.Select(handle => _reader.GetString(_reader.GetGenericParameter(handle).Name))];

        private static void AddAccessor(HashSet<MethodDefinitionHandle> accessors, MethodDefinitionHandle handle)
        {
            if (!handle.IsNil)
            {
                accessors.Add(handle);
            }
        }
    }
}
