using Agni.Core;
using Agni.Runtime;
using Agni.Semantics;

namespace Agni.Emit;

internal static class AccountsWriter
{
    public static void Write(CodeGenContext context, ClassWriter type)
    {
        CoreProgram program = context.Program;
        if (program.Accounts is not { } accounts)
        {
            return;
        }

        MethodWriter method = type.DefineMethod(WebAccountsText.MethodName, ClrType.AgniText, []);
        method.LoadText(Text(accounts, program.Database?.Engine));
        method.Return();
    }

    public static string Text(CoreAccounts accounts, DatabaseEngine? engine)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        string kind = engine switch
        {
            DatabaseEngine.Postgres => WebAccountsText.Postgres,
            DatabaseEngine.SqlServer => WebAccountsText.SqlServer,
            DatabaseEngine.Sqlite => WebAccountsText.Sqlite,
            _ => string.Empty,
        };
        return new WebAccountsText(accounts.Manager, accounts.Roles, accounts.OpenSignUp, kind, accounts.MessageFunction ?? string.Empty).Write();
    }
}
