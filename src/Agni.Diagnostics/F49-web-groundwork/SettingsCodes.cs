namespace Agni.Diagnostics;

public static class SettingsCodes
{
    public static readonly DiagnosticCodeInfo SettingsRecordUnknown = new(
        "AGNI3920", "Settings are not read into a record",
        "Write the record where the result is kept, as in 'let settings: ShopSettings = read_settings().unwrap()'. The record is your own and has no type parameters.");

    public static readonly DiagnosticCodeInfo SettingsFieldType = new(
        "AGNI3921", "Setting has a type it cannot hold",
        "A setting is Text, Int, Float, Bool, Byte, a type with a rule over one of them, Secret, Email, Date, Moment, FilePath, HeaderValue, SitePath, WebAddress, a choice whose cases have no fields, or one of these with '?'.");

    public static readonly DiagnosticCodeInfo SettingsNameTaken = new(
        "AGNI3922", "Setting name belongs to someone else",
        "DATABASE_URL belongs to the database, names that start with WEB_, DOTNET_, ASPNETCORE_ or AGNI_ belong to the framework, .NET and Agni, and PATH, HOME, USER, TEMP, TMP, PWD and SHELL are on every machine. Rename the field.");

    public static readonly DiagnosticCodeInfo SettingsNameTwice = new(
        "AGNI3923", "Two fields read one setting",
        "A field reads the setting named like the field in capitals. Give the two fields names that differ in more than capitals.");

    public static readonly DiagnosticCodeInfo SettingsInTest = new(
        "AGNI3924", "Test reads the machine's settings",
        "A test must pass on every machine. Write the settings record by hand, with test_secret(\"...\") for a Secret.");

    public static readonly DiagnosticCodeInfo SettingsErrorMade = new(
        "AGNI3925", "SettingsError made by hand",
        "A SettingsError is made only by read_settings(). For a failure of your own, declare a record or a choice.");

    public static readonly DiagnosticCodeInfo SettingsCallWrong = new(
        "AGNI3926", "read_settings takes nothing",
        "Call read_settings() without arguments; the record where the result is kept says what is read.");

    public static readonly DiagnosticCodeInfo SettingsErrorHidden = new(
        "AGNI3927", "Own SettingsError hides the built-in one",
        "read_settings() gives the built-in SettingsError, and this program has its own type of that name. Rename your type.");
}
