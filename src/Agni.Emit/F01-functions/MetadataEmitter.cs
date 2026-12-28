using System.Collections.Immutable;
using System.IO.Compression;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;

namespace Agni.Emit;

internal sealed partial class MetadataEmitter
{
    private const MethodImplAttributes RuntimeAsync = (MethodImplAttributes)0x2000;

    private readonly ProgramWriter _program;
    private readonly MetadataBuilder _metadata = new();
    private readonly MetadataBuilder _pdb = new();
    private readonly BlobBuilder _il = new();
    private readonly MethodBodyStreamEncoder _bodies;
    private readonly Dictionary<string, AssemblyReferenceHandle> _assemblyReferences = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EntityHandle> _types = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MemberReferenceHandle> _members = new(StringComparer.Ordinal);
    private readonly Dictionary<MethodWriter, MethodDefinitionHandle> _ownMethods = new(ReferenceEqualityComparer.Instance);
    private bool _runtimeAccess;

    public MetadataEmitter(ProgramWriter program)
    {
        _program = program;
        _bodies = new MethodBodyStreamEncoder(_il);
    }

    public ProgramImage Emit()
    {
        string name = _program.AssemblyName;
        ReservedBlob<GuidHandle> mvid = _metadata.ReserveGuid();
        _metadata.AddModule(0, _metadata.GetOrAddString(name + ".dll"), mvid.Handle, default, default);
        _metadata.AddAssembly(_metadata.GetOrAddString(name), _program.Version, default, default, 0, AssemblyHashAlgorithm.Sha1);
        _metadata.AddTypeDefinition(
            default, default, _metadata.GetOrAddString("<Module>"), default,
            MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));

        foreach (LibraryIdentity database in _program.DatabaseDependencies)
        {
            AssemblyReference(database);
        }

        foreach (SourceDocument document in _program.Documents)
        {
            DocumentHandle handle = _pdb.AddDocument(
                _pdb.GetOrAddDocumentName(document.Name),
                document.ContentHash.IsEmpty ? default : _pdb.GetOrAddGuid(AgniLanguage.Sha256HashAlgorithm),
                document.ContentHash.IsEmpty ? default : _pdb.GetOrAddBlob(document.ContentHash),
                _pdb.GetOrAddGuid(AgniLanguage.Id));
            if (!document.ContentHash.IsEmpty)
            {
                _pdb.AddCustomDebugInformation(handle, _pdb.GetOrAddGuid(AgniLanguage.EmbeddedSource), _pdb.GetOrAddBlob(EmbeddedSourceBlob(document.Content)));
            }
        }

        ImportScopeHandle rootScope = _pdb.AddImportScope(default, _pdb.GetOrAddBlob(ImmutableArray<byte>.Empty));

        int row = 1;
        foreach (MethodWriter method in _program.Classes.SelectMany(static c => c.Methods))
        {
            _ownMethods.Add(method, MetadataTokens.MethodDefinitionHandle(row++));
        }

        PlanData(_program.Classes.Count + 2, row);
        PlanKeepers();
        PlanSequences();
        PlanInterfaces();

        EntityHandle objectType = TypeReference("System.Object", "System", "Object");
        int nextMethodRow = 1;
        int parameterRow = 1;
        int localVariableRow = 1;
        foreach (ClassWriter type in _program.Classes)
        {
            _metadata.AddTypeDefinition(
                TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit | TypeAttributes.Class,
                type.Namespace.Length == 0 ? default : _metadata.GetOrAddString(type.Namespace),
                _metadata.GetOrAddString(type.Name),
                objectType,
                MetadataTokens.FieldDefinitionHandle(1),
                MetadataTokens.MethodDefinitionHandle(nextMethodRow));
            foreach (MethodWriter method in type.Methods)
            {
                EmitMethod(method, rootScope, ref parameterRow, ref localVariableRow);
                nextMethodRow++;
            }
        }

        EmitData(objectType, ref parameterRow);
        EmitKeepers(rootScope, ref parameterRow, ref localVariableRow);
        EmitSequences(rootScope, ref parameterRow, ref localVariableRow);
        EmitInterfaces(ref parameterRow);
        EmitOwnDelegates(ref parameterRow);
        EmitGenericParameters();

        MethodDefinitionHandle entry = _program.EntryPoint is null ? default : _ownMethods[_program.EntryPoint];
        BlobBuilder? resources = EmitResources();
        return Serialize(name, mvid, entry, resources);
    }

    private BlobBuilder? EmitResources()
    {
        if (_program.Resources.Count == 0)
        {
            return null;
        }

        var resources = new BlobBuilder();
        foreach (EmbeddedResource resource in _program.Resources)
        {
            int offset = resources.Count;
            resources.WriteInt32(resource.Content.Length);
            resources.WriteBytes(resource.Content);
            resources.Align(8);
            _metadata.AddManifestResource(ManifestResourceAttributes.Public, _metadata.GetOrAddString(resource.Name), default, (uint)offset);
        }

        return resources;
    }

    private ProgramImage Serialize(string name, ReservedBlob<GuidHandle> mvid, MethodDefinitionHandle entry, BlobBuilder? resources)
    {
        byte[] pdbChecksum = [];
        var pdbBuilder = new PortablePdbBuilder(_pdb, _metadata.GetRowCounts(), entry, blobs =>
        {
            pdbChecksum = HashOf(blobs);
            return BlobContentId.FromHash(pdbChecksum);
        });
        var pdbBlob = new BlobBuilder();
        BlobContentId pdbId = pdbBuilder.Serialize(pdbBlob);

        var debug = new DebugDirectoryBuilder();
        debug.AddCodeViewEntry(name + ".pdb", pdbId, pdbBuilder.FormatVersion);
        debug.AddPdbChecksumEntry("SHA256", [.. pdbChecksum]);
        debug.AddReproducibleEntry();

        var pe = new ManagedPEBuilder(
            entry.IsNil ? PEHeaderBuilder.CreateLibraryHeader() : PEHeaderBuilder.CreateExecutableHeader(),
            new MetadataRootBuilder(_metadata),
            _il,
            managedResources: resources,
            debugDirectoryBuilder: debug,
            entryPoint: entry,
            flags: CorFlags.ILOnly,
            deterministicIdProvider: static blobs => BlobContentId.FromHash(HashOf(blobs)));
        var peBlob = new BlobBuilder();
        BlobContentId peId = pe.Serialize(peBlob);
        new BlobWriter(mvid.Content).WriteGuid(peId.Guid);

        return new ProgramImage(name, [.. peBlob.ToArray()], [.. pdbBlob.ToArray()], RuntimeConfigWriter.Write(_program.Profile, _program.InvariantGlobalization, _program.OldestVersion));
    }

    private const int SmallSource = 200;

    private static byte[] EmbeddedSourceBlob(ImmutableArray<byte> content)
    {
        using var blob = new MemoryStream();
        Span<byte> length = stackalloc byte[4];
        if (content.Length <= SmallSource)
        {
            blob.Write(length);
            blob.Write(content.AsSpan());
            return blob.ToArray();
        }

        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(length, content.Length);
        blob.Write(length);
        using (var deflate = new DeflateStream(blob, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write(content.AsSpan());
        }

        return blob.ToArray();
    }

    private static byte[] HashOf(IEnumerable<Blob> blobs)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (Blob blob in blobs)
        {
            ArraySegment<byte> bytes = blob.GetBytes();
            hash.AppendData(bytes.AsSpan());
        }

        return hash.GetHashAndReset();
    }

    private void EmitMethod(MethodWriter method, ImportScopeHandle rootScope, ref int parameterRow, ref int localVariableRow)
    {
        StandaloneSignatureHandle localSignature = LocalSignature(method);
        var codeBuilder = new BlobBuilder();
        var flow = new ControlFlowBuilder();
        var encoder = new InstructionEncoder(codeBuilder, flow);
        List<(int Offset, SequencePointInstruction Point)> points = EncodeInstructions(method, encoder);
        int bodyOffset = _bodies.AddMethodBody(encoder, Math.Max(method.MaxStack, 1), localSignature, MethodBodyAttributes.InitLocals);

        ParameterHandle firstParameter = MetadataTokens.ParameterHandle(parameterRow);
        int receivers = method.ReceiverCount;
        for (int i = receivers; i < method.Parameters.Count; i++)
        {
            _metadata.AddParameter(ParameterAttributes.None, _metadata.GetOrAddString(method.Parameters[i].Name), i + 1 - receivers);
            parameterRow++;
        }

        var signature = new BlobBuilder();
        new BlobEncoder(signature)
            .MethodSignature(SignatureCallingConvention.Default, method.GenericParameterNames.Count, isInstanceMethod: method.Sequence is not null || method.Keeper is not null)
            .Parameters(method.Parameters.Count - receivers, out ReturnTypeEncoder returns, out ParametersEncoder parameters);
        EncodeReturn(returns, method.ReturnType);
        foreach (NamedParameter parameter in method.Parameters.Skip(receivers))
        {
            EncodeParameter(parameters.AddParameter(), parameter.Type);
        }

        MethodImplAttributes implementation = MethodImplAttributes.IL | MethodImplAttributes.Managed;
        if (method.IsRuntimeAsync)
        {
            implementation |= RuntimeAsync;
        }

        _metadata.AddMethodDefinition(
            method.Keeper is not null ? method.KeeperAttributes
            : method.Sequence is null
                ? (method.IsAssemblyOnly ? MethodAttributes.Assembly : MethodAttributes.Public) | MethodAttributes.Static | MethodAttributes.HideBySig
                : method.SequenceAttributes,
            implementation,
            _metadata.GetOrAddString(method.Name),
            _metadata.GetOrAddBlob(signature),
            bodyOffset,
            firstParameter);
        for (int i = 0; i < method.GenericParameterNames.Count; i++)
        {
            AddGenericParameter(_ownMethods[method], method.GenericParameterNames[i], i, method.GenericParameterLimits.ElementAtOrDefault(i));
        }

        _pdb.AddMethodDebugInformation(
            method.Document is null ? default : MetadataTokens.DocumentHandle(method.Document.Row),
            points.Count == 0 ? default : _pdb.GetOrAddBlob(SequencePoints(localSignature, points)));

        LocalVariableHandle firstLocal = MetadataTokens.LocalVariableHandle(localVariableRow);
        foreach (LocalSlot local in method.Locals.Where(static l => l.Name is not null))
        {
            _pdb.AddLocalVariable(LocalVariableAttributes.None, local.Index, _pdb.GetOrAddString(local.Name!));
            localVariableRow++;
        }

        _pdb.AddLocalScope(_ownMethods[method], rootScope, firstLocal, MetadataTokens.LocalConstantHandle(1), 0, codeBuilder.Count);
    }

    private List<(int Offset, SequencePointInstruction Point)> EncodeInstructions(MethodWriter method, InstructionEncoder encoder)
    {
        var labels = new Dictionary<CodeLabel, LabelHandle>(ReferenceEqualityComparer.Instance);
        LabelHandle LabelFor(CodeLabel label)
        {
            if (!labels.TryGetValue(label, out LabelHandle handle))
            {
                handle = encoder.DefineLabel();
                labels.Add(label, handle);
            }

            return handle;
        }

        var points = new List<(int Offset, SequencePointInstruction Point)>();
        foreach (Instruction instruction in method.Instructions)
        {
            switch (instruction)
            {
                case PlainInstruction plain:
                    encoder.OpCode(plain.Operation);
                    break;
                case Int32Instruction value:
                    encoder.LoadConstantI4(value.Value);
                    break;
                case Int64Instruction value:
                    encoder.LoadConstantI8(value.Value);
                    break;
                case DoubleInstruction value:
                    encoder.LoadConstantR8(value.Value);
                    break;
                case TextInstruction text:
                    encoder.LoadString(_metadata.GetOrAddUserString(text.Value));
                    break;
                case ArgumentInstruction argument when argument.Store:
                    encoder.StoreArgument(argument.Index);
                    break;
                case ArgumentInstruction argument:
                    encoder.LoadArgument(argument.Index);
                    break;
                case LocalInstruction local when local.Access == LocalAccess.Store:
                    encoder.StoreLocal(local.Index);
                    break;
                case LocalInstruction local when local.Access == LocalAccess.Address:
                    encoder.LoadLocalAddress(local.Index);
                    break;
                case LocalInstruction local:
                    encoder.LoadLocal(local.Index);
                    break;
                case BranchInstruction branch:
                    encoder.Branch(branch.Operation, LabelFor(branch.Target));
                    break;
                case MarkInstruction mark:
                    encoder.MarkLabel(LabelFor(mark.Label));
                    break;
                case CallOwnInstruction { TypeArguments.Count: > 0 } call:
                    encoder.Call(MethodSpecification(_ownMethods[call.Target], call.TypeArguments));
                    break;
                case CallOwnInstruction call:
                    encoder.Call(_ownMethods[call.Target]);
                    break;
                case CallExternalInstruction { Target.TypeArguments.Count: > 0 } call:
                    encoder.OpCode(call.Operation);
                    encoder.Token(MethodSpecification(MemberReference(call.Target), call.Target.TypeArguments));
                    break;
                case CallExternalInstruction call:
                    encoder.OpCode(call.Operation);
                    encoder.Token(MemberReference(call.Target));
                    break;
                case SequencePointInstruction point:
                    if (points.Count > 0 && points[^1].Offset == encoder.Offset)
                    {
                        points[^1] = (encoder.Offset, point);
                    }
                    else
                    {
                        points.Add((encoder.Offset, point));
                    }

                    break;
                default:
                    if (!EncodeDataInstruction(instruction, encoder) && !EncodeReferenceInstruction(instruction, encoder) && !EncodeKeeperInstruction(instruction, encoder)
                        && !EncodeSequenceInstruction(method, instruction, encoder, LabelFor))
                    {
                        throw new InvalidOperationException("Unknown instruction " + instruction + ".");
                    }

                    break;
            }
        }

        foreach (CatchRegion region in method.CatchRegions)
        {
            encoder.ControlFlowBuilder!.AddCatchRegion(
                LabelFor(region.TryStart), LabelFor(region.TryEnd), LabelFor(region.HandlerStart), LabelFor(region.HandlerEnd), TypeHandle(region.CatchType));
        }

        return points;
    }

    private static BlobBuilder SequencePoints(StandaloneSignatureHandle localSignature, List<(int Offset, SequencePointInstruction Point)> points)
    {
        var blob = new BlobBuilder();
        blob.WriteCompressedInteger(localSignature.IsNil ? 0 : MetadataTokens.GetRowNumber(localSignature));
        int previousOffset = 0;
        SourceSpan? previousVisible = null;
        for (int i = 0; i < points.Count; i++)
        {
            (int offset, SequencePointInstruction point) = points[i];
            blob.WriteCompressedInteger(i == 0 ? offset : offset - previousOffset);
            previousOffset = offset;
            if (point.Hidden)
            {
                blob.WriteCompressedInteger(0);
                blob.WriteCompressedInteger(0);
                continue;
            }

            SourceSpan span = point.Span;
            int deltaLines = span.EndLine - span.StartLine;
            int deltaColumns = span.EndColumn - span.StartColumn;
            blob.WriteCompressedInteger(deltaLines);
            if (deltaLines == 0)
            {
                blob.WriteCompressedInteger(deltaColumns);
            }
            else
            {
                blob.WriteCompressedSignedInteger(deltaColumns);
            }

            if (previousVisible is SourceSpan previous)
            {
                blob.WriteCompressedSignedInteger(span.StartLine - previous.StartLine);
                blob.WriteCompressedSignedInteger(span.StartColumn - previous.StartColumn);
            }
            else
            {
                blob.WriteCompressedInteger(span.StartLine);
                blob.WriteCompressedInteger(span.StartColumn);
            }

            previousVisible = span;
        }

        return blob;
    }

    private StandaloneSignatureHandle LocalSignature(MethodWriter method)
    {
        if (method.Locals.Count == 0)
        {
            return default;
        }

        var blob = new BlobBuilder();
        LocalVariablesEncoder locals = new BlobEncoder(blob).LocalVariableSignature(method.Locals.Count);
        foreach (LocalSlot local in method.Locals)
        {
            EncodeType(locals.AddVariable().Type(isByRef: false, isPinned: false), local.Type);
        }

        return _metadata.AddStandaloneSignature(_metadata.GetOrAddBlob(blob));
    }

    private MemberReferenceHandle MemberReference(MethodTarget target)
    {
        string key = (_sequenceInstance ? "sequence:" : string.Empty) + target.DeclaringType.Key + "::" + target.Name + "(" + string.Join(",", target.Parameters.Select(static p => p.Key)) + ")"
            + target.ReturnType.Key + (target.IsStatic ? "static" : "instance") + "`" + target.TypeArguments.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (_members.TryGetValue(key, out MemberReferenceHandle existing))
        {
            return existing;
        }

        EntityHandle parent = TypeHandle(target.DeclaringType);
        var signature = new BlobBuilder();
        new BlobEncoder(signature)
            .MethodSignature(SignatureCallingConvention.Default, target.TypeArguments.Count, isInstanceMethod: !target.IsStatic)
            .Parameters(target.Parameters.Count, out ReturnTypeEncoder returns, out ParametersEncoder parameters);
        EncodeReturn(returns, target.ReturnType);
        foreach (ClrType parameter in target.Parameters)
        {
            EncodeParameter(parameters.AddParameter(), parameter);
        }

        MemberReferenceHandle handle = _metadata.AddMemberReference(parent, _metadata.GetOrAddString(target.Name), _metadata.GetOrAddBlob(signature));
        _members.Add(key, handle);
        return handle;
    }

    private void EncodeReturn(ReturnTypeEncoder returns, ClrType type)
    {
        if (type.IsVoid)
        {
            returns.Void();
        }
        else if (type.Kind == ClrTypeKind.ByReference)
        {
            EncodeType(returns.Type(isByRef: true), type.Element!);
        }
        else
        {
            EncodeType(returns.Type(), type);
        }
    }

    private void EncodeParameter(ParameterTypeEncoder parameter, ClrType type)
    {
        if (type.Kind == ClrTypeKind.ByReference)
        {
            EncodeType(parameter.Type(isByRef: true), type.Element!);
        }
        else
        {
            EncodeType(parameter.Type(), type);
        }
    }

    private void EncodeType(SignatureTypeEncoder encoder, ClrType type)
    {
        switch (type.Kind)
        {
            case ClrTypeKind.Primitive when type.IsVoid:
                throw new InvalidOperationException("Void can only be a return type.");
            case ClrTypeKind.Primitive:
                encoder.PrimitiveType(type.Primitive);
                break;
            case ClrTypeKind.Named:
                encoder.Type(TypeHandle(type), type.IsValueType);
                break;
            case ClrTypeKind.GenericInstance:
                GenericTypeArgumentsEncoder arguments = encoder.GenericInstantiation(TypeHandle(type.Element!), type.Arguments.Count, type.IsValueType);
                foreach (ClrType argument in type.Arguments)
                {
                    EncodeType(arguments.AddArgument(), argument);
                }

                break;
            case ClrTypeKind.GenericTypeParameter:
                encoder.GenericTypeParameter(type.Position);
                break;
            case ClrTypeKind.GenericMethodParameter:
                if (_sequenceInstance)
                {
                    encoder.GenericTypeParameter(type.Position);
                }
                else
                {
                    encoder.GenericMethodTypeParameter(type.Position);
                }


                break;
            case ClrTypeKind.Array:
                EncodeType(encoder.SZArray(), type.Element!);
                break;
            case ClrTypeKind.Defined:
                encoder.Type(DataTypeHandle(type.Key), isValueType: false);
                break;
            default:
                throw new InvalidOperationException("The type " + type.Key + " cannot be written into a signature.");
        }
    }

    private EntityHandle TypeHandle(ClrType type)
    {
        if (_sequenceInstance)
        {
            type = SequenceWriter.InstanceType(type);
        }


        if (_types.TryGetValue(type.Key, out EntityHandle existing))
        {
            return existing;
        }

        EntityHandle handle;
        if (type.Kind is ClrTypeKind.GenericInstance or ClrTypeKind.GenericMethodParameter or ClrTypeKind.GenericTypeParameter)
        {
            var blob = new BlobBuilder();
            EncodeType(new BlobEncoder(blob).TypeSpecificationSignature(), type);
            handle = _metadata.AddTypeSpecification(_metadata.GetOrAddBlob(blob));
        }
        else if (type.Kind == ClrTypeKind.Defined && !OwnDelegates.IsDefinition(type))
        {
            handle = DataTypeHandle(type.Key);
        }
        else if (OwnDelegates.IsDefinition(type))
        {
            handle = OwnDelegateRow(type);
        }
        else if (type.Kind == ClrTypeKind.Named && type.Library is null)
        {
            handle = TypeReference(type.Key, type.Namespace, type.Name);
        }
        else if (type.Kind == ClrTypeKind.Named)
        {
            handle = TypeReference(type.Library!, type.Namespace, type.Name);
        }
        else if (type.Kind == ClrTypeKind.Primitive && !type.IsVoid)
        {
            int dot = type.Key.LastIndexOf('.');
            return TypeReference(type.Key, type.Key[..dot], type.Key[(dot + 1)..]);
        }
        else
        {
            throw new InvalidOperationException("The type " + type.Key + " has no metadata handle.");
        }

        _types[type.Key] = handle;
        return handle;
    }

    private void AddRuntimeAccess()
    {
        EntityHandle attribute = RuntimeOwnType("System.Runtime.CompilerServices", "IgnoresAccessChecksToAttribute");
        var signature = new BlobBuilder();
        new BlobEncoder(signature)
            .MethodSignature(SignatureCallingConvention.Default, 0, isInstanceMethod: true)
            .Parameters(1, static returns => returns.Void(), static parameters => parameters.AddParameter().Type().String());
        MemberReferenceHandle constructor = _metadata.AddMemberReference(attribute, _metadata.GetOrAddString(".ctor"), _metadata.GetOrAddBlob(signature));
        var value = new BlobBuilder();
        new BlobEncoder(value).CustomAttributeSignature(
            fixedArguments => fixedArguments.AddArgument().Scalar().Constant(RuntimeLibrary().Name),
            static namedArguments => namedArguments.Count(0));
        _metadata.AddCustomAttribute(EntityHandle.AssemblyDefinition, constructor, _metadata.GetOrAddBlob(value));
    }

    private EntityHandle AgniDataMarker()
    {
        EnsureRuntimeAccess();
        return RuntimeOwnType("Agni.Runtime", "IAgniData");
    }

    private void EnsureRuntimeAccess()
    {
        if (!_runtimeAccess)
        {
            _runtimeAccess = true;
            AddRuntimeAccess();
        }
    }

    private EntityHandle LibraryErrorMarker()
    {
        AgniDataMarker();
        return RuntimeOwnType("Agni.Runtime", "ILibraryError");
    }

    private LibraryIdentity RuntimeLibrary() =>
        _program.Libraries.LibraryDefining("Agni.Runtime.ProgramStop")
            ?? throw new InvalidOperationException("The reference libraries do not define Agni.Runtime.ProgramStop.");

    private EntityHandle RuntimeOwnType(string namespaceName, string name)
    {
        string key = "runtime:" + namespaceName + "." + name;
        if (_types.TryGetValue(key, out EntityHandle existing))
        {
            return existing;
        }

        EntityHandle handle = TypeReference(RuntimeLibrary(), namespaceName, name);
        _types[key] = handle;
        return handle;
    }

    private EntityHandle TypeReference(string fullName, string namespaceName, string name)
    {
        if (_types.TryGetValue(fullName, out EntityHandle existing))
        {
            return existing;
        }

        LibraryIdentity library = _program.Libraries.LibraryDefining(fullName)
            ?? throw new InvalidOperationException("The reference libraries do not define " + fullName + ".");
        EntityHandle handle = TypeReference(library, namespaceName, name);
        _types[fullName] = handle;
        return handle;
    }

    private TypeReferenceHandle TypeReference(LibraryIdentity library, string namespaceName, string name)
    {
        int nested = name.LastIndexOf('+');
        if (nested >= 0)
        {
            return _metadata.AddTypeReference(TypeReference(library, namespaceName, name[..nested]), default,
                _metadata.GetOrAddString(name[(nested + 1)..]));
        }

        return _metadata.AddTypeReference(AssemblyReference(library),
            namespaceName.Length == 0 ? default : _metadata.GetOrAddString(namespaceName), _metadata.GetOrAddString(name));
    }

    private AssemblyReferenceHandle AssemblyReference(LibraryIdentity library)
    {
        if (_assemblyReferences.TryGetValue(library.Name, out AssemblyReferenceHandle existing))
        {
            return existing;
        }

        AssemblyReferenceHandle handle = _metadata.AddAssemblyReference(
            _metadata.GetOrAddString(library.Name),
            library.Version,
            library.Culture.Length == 0 ? default : _metadata.GetOrAddString(library.Culture),
            library.PublicKeyToken.IsEmpty ? default : _metadata.GetOrAddBlob(library.PublicKeyToken),
            default,
            default);
        _assemblyReferences.Add(library.Name, handle);
        return handle;
    }
}
