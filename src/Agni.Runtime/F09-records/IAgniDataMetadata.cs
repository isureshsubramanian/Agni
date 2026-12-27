using System.Diagnostics.CodeAnalysis;

namespace Agni.Runtime;

internal interface IAgniDataMetadata
{
    internal const DynamicallyAccessedMemberTypes Members =
        DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors
        | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.NonPublicFields
        | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicProperties;

    [return: DynamicallyAccessedMembers(Members)]
    Type DataType();
}

internal interface IAgniDataMetadata<[DynamicallyAccessedMembers(IAgniDataMetadata.Members)] T> : IAgniDataMetadata
{
    [return: DynamicallyAccessedMembers(IAgniDataMetadata.Members)]
    Type IAgniDataMetadata.DataType() => typeof(T);
}
