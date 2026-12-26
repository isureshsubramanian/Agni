using System.Globalization;

namespace Agni.Web.Access;

internal static class AccountMessageTexts
{
    public const string Invitation = "invitation";

    public const string Reset = "reset";

    public const string Phone = "phone";

    public const string Warning = "warning";

    public static OutgoingMessage Invited(string to, string code, TimeSpan valid) =>
        new(Invitation, to, "Your invitation",
            "You are invited to make an account. Your invitation code is " + code + ". Until your first sign-in it works again with the same password, within " +
            ((int)valid.TotalHours).ToString(CultureInfo.InvariantCulture) + " hours. If you did not expect it, ignore this message.");

    public static OutgoingMessage ResetCode(string to, string code) =>
        new(Reset, to, "Your code to choose a new password",
            "Your code to choose a new password is " + code + ". It works once, within 10 minutes. If you did not ask for it, ignore this message; your password stays as it is.");

    public static OutgoingMessage PhoneCode(string to, string code) =>
        new(Phone, to, "Your code to set up a new phone",
            "A manager restarted the phone setup of your account. Your code is " + code + ". It works once, within 10 minutes, together with your password. If you forgot the password, first choose a new one with a reset code, then ask the manager again. If you did not ask for a new phone, tell the people who run this site at once.");

    public static OutgoingMessage AlreadyKnown(string to) =>
        new(Warning, to, "Someone asked for an account with your address",
            "Someone asked to make an account with this address, and it already has one. If it was you, sign in, or choose a new password with a reset code. If you never signed in before, send your invitation code again with the same password, or ask a manager for a new invitation. If not, ignore this message.");

    public static OutgoingMessage Changed(AccessChange change) =>
        new(Warning, change.Account, "A change to your account", change.Kind switch
        {
            AccessChangeKind.PasswordChanged => "The password of your account was changed. If you did not do it, choose a new password with a reset code at once.",
            AccessChangeKind.PasswordReset => "The password of your account was set with a reset code. If you did not do it, tell the people who run this site at once.",
            AccessChangeKind.RecoveryCodesRenewed => "Your account has new recovery codes; the old ones no longer work. If you did not do it, choose a new password at once.",
            AccessChangeKind.PhoneRestarted => "The phone setup of your account was restarted: every session ended, and the old phone and recovery codes no longer work. If you did not ask for it, tell the people who run this site at once.",
            AccessChangeKind.ProgramKeyMade => "A key for a program was made in your name: " + change.KeyName + ". It works until " +
                (change.KeyEnds ?? change.At).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ". If you did not expect it, tell the people who run this site at once.",
            AccessChangeKind.ProgramKeyCancelled => "A key for a program in your name was cancelled: " + change.KeyName + ". Programs that use it are refused from now on.",
            _ => "A new phone was set up for the codes of your account. If you did not do it, choose a new password at once.",
        });
}
