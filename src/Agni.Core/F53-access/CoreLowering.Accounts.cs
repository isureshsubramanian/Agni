using Agni.Semantics;

namespace Agni.Core;

public static partial class CoreLowering
{
    internal static CoreAccounts? AccountsOf(IEnumerable<CheckedFile> files, CoreNames names)
    {
        CheckedFile[] all = [.. files];
        if (all.SelectMany(static file => file.AccountsLines).FirstOrDefault() is not { } line)
        {
            return null;
        }

        CheckedRoute? sender = all.Select(static file => file.AccountMessage).FirstOrDefault(static route => route is not null);
        return new CoreAccounts(
            line.Manager.Name,
            [.. line.Manager.Owner.Cases.Where(static made => made.Fields.Count == 0).Select(static made => made.Name)],
            line.OpenSignUp,
            sender is null ? null : names.Function(sender.Function));
    }
}
