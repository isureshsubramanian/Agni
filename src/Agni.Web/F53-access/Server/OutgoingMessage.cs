namespace Agni.Web.Access;

internal sealed record OutgoingMessage(string Kind, string To, string Subject, string Text)
{
    public override string ToString() => nameof(OutgoingMessage) + " " + Kind;
}
