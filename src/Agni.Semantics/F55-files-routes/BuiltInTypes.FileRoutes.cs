using Agni.Diagnostics;

namespace Agni.Semantics;

public static partial class BuiltInTypes
{
    public const string FileErrorName = "FileError";

    public const string FilesName = "Files";

    public const string UploadName = "Upload";

    public const string RedirectName = "Redirect";

    public const string RedirectOutName = "RedirectOut";

    public const string DownloadName = "Download";

    public const string ShownNameField = Agni.Runtime.FileAccessChecks.ShownNameField;

    public const string UploadNumberField = Agni.Runtime.FileAccessChecks.UploadNumberField;

    public const string ToField = "to";

    public const string FileField = "file";

    public const string ShownAsField = "shown_as";

    public const string TooLargeCase = "TooLarge";

    public const string WrongKindCase = "WrongKind";

    public const string NotStoredCase = "NotStored";

    public static IReadOnlyList<string> FileErrorCases { get; } = [TooLargeCase, WrongKindCase, NotStoredCase];

    public static AgniType FileError { get; } = MakeFileError();

    public static AgniType Files { get; } = MakeRecord(FilesName, []);

    public static AgniType Upload { get; } = MakeRecord(UploadName, [(ShownNameField, AgniType.Text), (UploadNumberField, AgniType.IntType)]);

    public static AgniType Redirect { get; } = MakeRecord(RedirectName, [(ToField, WebValueTypes.SitePath)]);

    public static AgniType RedirectOut { get; } = MakeRecord(RedirectOutName, [(ToField, WebValueTypes.WebAddress)]);

    public static AgniType Download { get; } = MakeRecord(DownloadName, [(FileField, WebValueTypes.FilePath), (ShownAsField, AgniType.Text)]);

    public static IReadOnlyList<AgniType> FileRouteTypes { get; } = [FileError, Files, Upload, Redirect, RedirectOut, Download];

    public static IReadOnlyList<AgniType> FileAnswers { get; } = [Redirect, RedirectOut, Download];

    public static bool IsFileError(AgniType type) => ReferenceEquals(type, FileError);

    public static bool IsFileRouteType(AgniType type) =>
        ReferenceEquals(type, FileError) || ReferenceEquals(type, Files) || ReferenceEquals(type, Upload)
        || ReferenceEquals(type, Redirect) || ReferenceEquals(type, RedirectOut) || ReferenceEquals(type, Download);

    public static bool IsFrameworkValue(AgniType type) => ReferenceEquals(type, Files) || ReferenceEquals(type, Upload);

    public static AgniType? FileRouteType(string name) => FileRouteTypes.FirstOrDefault(type => string.Equals(type.Name, name, StringComparison.Ordinal));

    private static AgniType MakeFileError()
    {
        AgniType type = AgniType.ForData(TypeKind.Choice, FileErrorName);
        var data = new DataTypeSymbol(FileErrorName, type, isPublic: true, declaration: null, default);
        for (int i = 0; i < FileErrorCases.Count; i++)
        {
            data.Add(new CaseSymbol(FileErrorCases[i], data, i, null, default));
        }

        return type;
    }

    private static AgniType MakeRecord(string name, IReadOnlyList<(string Name, AgniType Type)> fields)
    {
        AgniType type = AgniType.ForData(TypeKind.Record, name);
        var data = new DataTypeSymbol(name, type, isPublic: true, declaration: null, default(TextSpan));
        var made = new CaseSymbol(name, data, 0, null, default);
        for (int i = 0; i < fields.Count; i++)
        {
            made.Add(new FieldSymbol(fields[i].Name, fields[i].Type, made, i, null, default));
        }

        data.Add(made);
        return type;
    }
}
