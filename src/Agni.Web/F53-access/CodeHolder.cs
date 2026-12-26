namespace Agni.Web.Access;

internal sealed record CodeHolder(AccessAccount Person, CodeUse Use)
{
    internal bool HasPassword => Use is CodeUse.InvitationAgain or CodeUse.Phone;

    public override string ToString() => nameof(CodeHolder);
}
