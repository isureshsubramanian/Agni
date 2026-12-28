using System.Reflection.Metadata;

namespace Agni.Metadata.Foreign;

internal static class SignatureShape
{
    internal static void Validate(BlobReader blob, SignatureKind? kind)
    {
        switch (kind)
        {
            case SignatureKind.Method:
                ReadMethod(ref blob, 0, allowProperty: true);
                break;
            case SignatureKind.Field:
                if (blob.ReadSignatureHeader().Kind != SignatureKind.Field)
                {
                    throw new BadImageFormatException();
                }

                ReadType(ref blob, 0);
                break;
            default:
                ReadType(ref blob, 0);
                break;
        }
    }

    private static void ReadMethod(ref BlobReader blob, int depth, bool allowProperty)
    {
        SignatureHeader header = blob.ReadSignatureHeader();
        if (header.Kind != SignatureKind.Method && !(allowProperty && header.Kind == SignatureKind.Property))
        {
            throw new BadImageFormatException();
        }

        if (header.IsGeneric)
        {
            blob.ReadCompressedInteger();
        }

        int count = ReadCount(ref blob);
        ReadType(ref blob, depth);
        for (int i = 0; i < count; i++)
        {
            if (header.CallingConvention == SignatureCallingConvention.VarArgs
                && blob.RemainingBytes > 0 && blob.ReadByte() != (byte)SignatureTypeCode.Sentinel)
            {
                blob.Offset--;
            }

            ReadType(ref blob, depth);
        }
    }

    private static int ReadCount(ref BlobReader blob)
    {
        int count = blob.ReadCompressedInteger();
        if (count > blob.RemainingBytes)
        {
            throw new BadImageFormatException();
        }

        return count;
    }

    private static void ReadType(ref BlobReader blob, int depth)
    {
        if (depth >= 64)
        {
            throw new UnreadableSignatureException("the signature is nested too deeply");
        }

        switch (blob.ReadSignatureTypeCode())
        {
            case SignatureTypeCode.Pointer:
            case SignatureTypeCode.ByReference:
            case SignatureTypeCode.SZArray:
            case SignatureTypeCode.Pinned:
                ReadType(ref blob, depth + 1);
                break;
            case SignatureTypeCode.RequiredModifier:
            case SignatureTypeCode.OptionalModifier:
                ReadTypeHandle(ref blob);
                ReadType(ref blob, depth + 1);
                break;
            case SignatureTypeCode.GenericTypeParameter:
            case SignatureTypeCode.GenericMethodParameter:
                blob.ReadCompressedInteger();
                break;
            case SignatureTypeCode.TypeHandle:
                ReadTypeHandle(ref blob);
                break;
            case SignatureTypeCode.Array:
                ReadType(ref blob, depth + 1);
                int rank = blob.ReadCompressedInteger();
                if (rank is < 1 or > 32)
                {
                    throw new BadImageFormatException();
                }

                int sizes = ReadCount(ref blob);
                if (sizes > rank)
                {
                    throw new BadImageFormatException();
                }

                for (int i = 0; i < sizes; i++)
                {
                    blob.ReadCompressedInteger();
                }

                int bounds = ReadCount(ref blob);
                if (bounds > rank)
                {
                    throw new BadImageFormatException();
                }

                for (int i = 0; i < bounds; i++)
                {
                    blob.ReadCompressedSignedInteger();
                }

                break;
            case SignatureTypeCode.GenericTypeInstance:
                if (blob.ReadSignatureTypeCode() != SignatureTypeCode.TypeHandle)
                {
                    throw new BadImageFormatException();
                }

                ReadTypeHandle(ref blob);
                int arguments = ReadCount(ref blob);
                if (arguments == 0)
                {
                    throw new BadImageFormatException();
                }

                for (int i = 0; i < arguments; i++)
                {
                    ReadType(ref blob, depth + 1);
                }

                break;
            case SignatureTypeCode.FunctionPointer:
                ReadMethod(ref blob, depth + 1, allowProperty: false);
                break;
            case SignatureTypeCode.Void:
            case SignatureTypeCode.Boolean:
            case SignatureTypeCode.Char:
            case SignatureTypeCode.SByte:
            case SignatureTypeCode.Byte:
            case SignatureTypeCode.Int16:
            case SignatureTypeCode.UInt16:
            case SignatureTypeCode.Int32:
            case SignatureTypeCode.UInt32:
            case SignatureTypeCode.Int64:
            case SignatureTypeCode.UInt64:
            case SignatureTypeCode.Single:
            case SignatureTypeCode.Double:
            case SignatureTypeCode.String:
            case SignatureTypeCode.TypedReference:
            case SignatureTypeCode.IntPtr:
            case SignatureTypeCode.UIntPtr:
            case SignatureTypeCode.Object:
                break;
            default:
                throw new BadImageFormatException();
        }
    }

    private static void ReadTypeHandle(ref BlobReader blob)
    {
        if (blob.ReadTypeHandle().IsNil)
        {
            throw new BadImageFormatException();
        }
    }
}
