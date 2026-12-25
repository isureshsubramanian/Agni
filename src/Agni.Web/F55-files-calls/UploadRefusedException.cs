namespace Agni.Web;

public sealed class UploadRefusedException : Exception
{
    internal UploadRefusedException(UploadFailure failure) : base(MessageFor(failure)) => Failure = failure;

    public UploadFailure Failure { get; }

    private static string MessageFor(UploadFailure failure) => failure switch
    {
        UploadFailure.TooLarge => "The upload is too large.",
        UploadFailure.BadPicture => "The upload is not an acceptable JPEG or PNG picture.",
        _ => "The upload was refused by the scanner.",
    };
}
