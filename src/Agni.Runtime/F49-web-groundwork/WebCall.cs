using System.Diagnostics.CodeAnalysis;

namespace Agni.Runtime;

public abstract class WebCall
{
    public abstract object? Input(int parameter);

    public abstract void Give(object? answer);

    public virtual WebCaller Caller => WebCaller.Nobody;

    public virtual string Text(int parameter) => throw new NotSupportedException("This call has no raw inputs.");

    public virtual void Check(int parameter, object? read) => throw new NotSupportedException("This call has no raw inputs.");

    public virtual void ReplyNothing() => throw new NotSupportedException("This call cannot reply.");

    public virtual void ReplyJson(object? written) => throw new NotSupportedException("This call cannot reply.");

    public virtual void ReplyText(string text) => throw new NotSupportedException("This call cannot reply.");

    public virtual void ReplyCreated(object? written, string at) => throw new NotSupportedException("This call cannot reply.");

    public virtual void ReplyFailure(long status, string title, string kind, string detail) => throw new NotSupportedException("This call cannot reply.");

    public virtual void ReplyRedirect(string address) => throw new NotSupportedException("This call cannot reply.");

    public virtual void ReplyRedirectOut(string address) => throw new NotSupportedException("This call cannot reply.");

    public virtual void ReplyDownload(string file, string shownAs) => throw new NotSupportedException("This call cannot reply.");

    [DoesNotReturn]
    public static void NoRoute(long route) => throw new ArgumentOutOfRangeException(nameof(route), route, "The program has no route with this number.");
}
