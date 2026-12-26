using Agni.Diagnostics;
using Agni.Runtime;
using SourceLocation = Agni.Diagnostics.SourceLocation;

namespace Agni.Semantics;

internal static class AccountRules
{
    private const string FallbackRole = "Manager";

    internal static void Check(CheckedFile[] files, (CheckedFile File, CheckedRoute Route)[] routes, AccessLine[] access, Dictionary<CheckedFile, List<Diagnostic>> found)
    {
        CheckedFile[] running = [.. files.Where(static file => !ProofCode.IsProofFile(file.Tree.File.Path))];
        (CheckedFile File, CheckedAccountsLine Line)[] lines = [.. running.SelectMany(static file => file.AccountsLines.Select(line => (file, line)))];
        foreach ((CheckedFile file, CheckedAccountsLine line) in lines.Skip(1))
        {
            found[file].Add(Error(AccountCodes.AccountsLineTwice, file, line.Span, "The program already has an accounts line; keep one.",
                [new RelatedLocation(new SourceLocation(lines[0].File.Tree.File, lines[0].Line.Span), "the first accounts line is here")]));
        }

        (CheckedFile File, CheckedAccountsLine Line)? accounts = lines.Length > 0 ? lines[0] : null;
        DataTypeSymbol? roles = RoleChoice(access) ?? accounts?.Line.Manager.Owner;
        CheckSignIn(access, routes, accounts, roles, found);
        CheckRoutes(routes, found);
        CheckRoleChoice(access, accounts, roles, found);
        CheckUserRoles(running, roles, found);
        CheckMessage(running, accounts, found);
        CheckServe(running, accounts, found);
    }

    private static DataTypeSymbol? RoleChoice(AccessLine[] access) =>
        access.SelectMany(static line => line.Access).FirstOrDefault(static term => term.Kind == WebAccessKind.Role && term.Case is not null)?.Case!.Owner;

    private static void CheckSignIn(AccessLine[] access, (CheckedFile File, CheckedRoute Route)[] routes, (CheckedFile File, CheckedAccountsLine Line)? accounts,
        DataTypeSymbol? roles, Dictionary<CheckedFile, List<Diagnostic>> found)
    {
        if (accounts is not null)
        {
            return;
        }

        bool keyRoles = roles is not null && access.SelectMany(static line => line.Access).Any(term => term.Kind == WebAccessKind.Key && ReferenceEquals(term.Case?.Owner, roles));
        string role = (keyRoles ? null : roles?.Cases.FirstOrDefault(static made => made.Fields.Count == 0)?.Name) ?? FallbackRole;
        foreach (AccessLine line in access.Where(static line => line.Access.Any(static term => term.Kind != WebAccessKind.Public)))
        {
            string nobody = routes.Any(pair => ReferenceEquals(pair.File, line.File) && pair.Route.Span == line.Span) ? "call this route" : "read these files";
            bool keysOnly = line.Access.All(static term => term.Kind == WebAccessKind.Key);
            found[line.File].Add(Error(AccountCodes.AccountsLineMissing, line.File, line.Span,
                $"Nobody can {(keysOnly ? "make a key for" : "sign in to")} this program, so nobody could {nobody}. Add the line 'accounts access {role} sign_up invited' at the top level of a file; {role} is the role that {(keysOnly ? "makes the keys" : "invites people and gives roles")}."));
        }
    }

    private static void CheckRoutes((CheckedFile File, CheckedRoute Route)[] routes, Dictionary<CheckedFile, List<Diagnostic>> found)
    {
        foreach ((CheckedFile file, CheckedRoute route) in routes)
        {
            bool open = route.Access.Any(static term => term.Kind is WebAccessKind.Public or WebAccessKind.Key);
            if (route.NeedsDevice)
            {
                found[file].Add(Error(AccountCodes.DeviceNotYet, file, route.Span,
                    "Security devices (passkeys) are not available yet, so no person could call this route. Remove 'device' after 'needs'; 'needs fresh' asks for the password and the phone code again."));
            }

            foreach (RouteInput input in route.Inputs.Where(static input => input.Source == WebInputSource.Service && AccountTypes.IsUser(input.ValueType)))
            {
                if (open)
                {
                    found[file].Add(Error(AccountCodes.UserOnOpenRoute, file, input.Parameter.NameSpan,
                        $"'{input.Parameter.Name}' is the signed-in person, but this route also lets in callers who are not signed in ('public' or 'key'). Let only signed_in or roles call it, or remove the parameter."));
                }
            }
        }
    }

    private static void CheckRoleChoice(AccessLine[] access, (CheckedFile File, CheckedAccountsLine Line)? accounts,
        DataTypeSymbol? roles, Dictionary<CheckedFile, List<Diagnostic>> found)
    {
        if (accounts is not { } given)
        {
            return;
        }

        CaseSymbol manager = given.Line.Manager;
        DataTypeSymbol? keys = access.SelectMany(static line => line.Access).FirstOrDefault(static term => term.Kind == WebAccessKind.Key && term.Case is not null)?.Case!.Owner;
        if (roles is not null && !ReferenceEquals(roles, manager.Owner) && !ReferenceEquals(roles, keys))
        {
            found[given.File].Add(Error(AccountCodes.AccountsRoleWrong, given.File, given.Line.Span,
                $"'{manager.Name}' is a case of {manager.Owner.Name}, but the route lines use the roles of {roles.Name}. Name a role of {roles.Name} after 'accounts access'."));
        }
        else if (keys is not null && ReferenceEquals(keys, manager.Owner))
        {
            found[given.File].Add(Error(AccountCodes.AccountsRoleWrong, given.File, given.Line.Span,
                $"{keys.Name} holds the keys of the routes, so '{manager.Name}' cannot be a role. Declare the roles in a choice of their own."));
        }
    }

    private static void CheckUserRoles(CheckedFile[] files, DataTypeSymbol? roles, Dictionary<CheckedFile, List<Diagnostic>> found)
    {
        foreach (CheckedFile file in files)
        {
            foreach (UserRoleCheck check in file.UserRoles.Where(check => roles is null || !ReferenceEquals(check.Role.Owner, roles)))
            {
                found[file].Add(Error(AccountCodes.UserHasWrong, file, check.Span, roles is null
                    ? $"The program has no roles yet: no route line names one and there is no accounts line, so '{check.Role.Name}' is never given to a person."
                    : $"'{check.Role.Name}' is a case of {check.Role.Owner.Name}, but the roles of the program are the cases of {roles.Name}."));
            }
        }
    }

    private static void CheckMessage(CheckedFile[] files, (CheckedFile File, CheckedAccountsLine Line)? accounts, Dictionary<CheckedFile, List<Diagnostic>> found)
    {
        (CheckedFile File, CheckedRoute Route)[] senders = [.. files.Where(static file => file.AccountMessage is not null).Select(static file => (file, file.AccountMessage!))];
        foreach ((CheckedFile file, CheckedRoute sender) in accounts is null ? senders : senders.Skip(1))
        {
            found[file].Add(Error(AccountCodes.AccountMessageWrong, file, sender.Span, accounts is null
                ? "'on account_message' sends the messages of the accounts line, and this program has none. Add 'accounts access Manager sign_up invited', or remove the function."
                : "The program already has a message function; keep one 'on account_message'.",
                accounts is null ? null : [new RelatedLocation(new SourceLocation(senders[0].File.Tree.File, senders[0].Route.Span), "the first one is here")]));
        }

        bool broken = files.Any(static file => file.Tree.Root.DescendantNodesAndSelf().Any(static node => node.Kind == Agni.Syntax.SyntaxKind.AccountMessageLine));
        if (accounts is { } given && senders.Length == 0 && !broken)
        {
            found[given.File].Add(Error(AccountCodes.AccountMessageMissing, given.File, given.Line.Span,
                "Invitations, reset codes and warnings need a way to reach people, and the program has none. Write 'on account_message' on the line directly above an async function such as 'async fn send(message: AccountMessage) -> Result<Nothing, MailError>'."));
        }
    }

    private static void CheckServe(CheckedFile[] files, (CheckedFile File, CheckedAccountsLine Line)? accounts, Dictionary<CheckedFile, List<Diagnostic>> found)
    {
        if (accounts is null || files.Select(static file => (file, file.Serve)).FirstOrDefault(static pair => pair.Serve is not null) is not ({ } file, { } serve))
        {
            return;
        }

        if (!serve.GivesDatabase)
        {
            found[file].Add(Error(AccountCodes.AccountsNeedDatabase, file, serve.Span,
                $"The accounts line keeps people, sessions and codes in the program's database, but 'serve' is not given it. Call {(serve.Settings is null ? "serve(db)" : "serve(db, settings)")} in main."));
        }

        foreach (CheckedRoute sender in files.Select(static each => each.AccountMessage).OfType<CheckedRoute>())
        {
            foreach (RouteInput input in sender.Inputs.Where(static input => input.Source == WebInputSource.Service))
            {
                bool given = input.Key == WebSiteNames.SettingsKey ? serve.Settings is not null && serve.Settings == input.ValueType : serve.GivesDatabase;
                if (!given)
                {
                    CheckedFile home = files.First(each => ReferenceEquals(each.AccountMessage, sender));
                    found[home].Add(Error(AccountCodes.AccountMessageWrong, home, input.Parameter.NameSpan,
                        $"'{sender.Function.Name}' asks for '{input.Parameter.Name}' ({input.ValueType}), but 'serve' is not given it. Give it to 'serve' in main, or take the parameter away."));
                }
            }
        }
    }

    private static Diagnostic Error(DiagnosticCodeInfo code, CheckedFile file, TextSpan span, string message, IReadOnlyList<RelatedLocation>? related = null) =>
        new(code.Code, Severity.Error, message, new SourceLocation(file.Tree.File, span), related, null);
}
