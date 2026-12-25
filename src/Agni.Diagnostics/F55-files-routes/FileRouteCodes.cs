namespace Agni.Diagnostics;

public static class FileRouteCodes
{
    public static readonly DiagnosticCodeInfo LinkTargetNotRoute = new(
        "AGNI4000", "Link to a function that is not a route",
        "'link name(...)' gives the address of a route, so the function after 'link' has a route line above it. Write the route line, or link to another function.");

    public static readonly DiagnosticCodeInfo LinkArgumentsWrong = new(
        "AGNI4001", "Link given the wrong values",
        "A link names every value of the route's address, as in 'link get_item(id: 5)': each {name} of the path and each query value that is not 'T?'. Values that do not stand in the address, such as the body, are not given.");

    public static readonly DiagnosticCodeInfo LinkFileMissing = new(
        "AGNI4002", "Link to a file that is not served",
        "'link \"/app/thanks.html\"' names a file that a 'static' line serves, written as plain text. The file must be in that folder when the program is built.");

    public static readonly DiagnosticCodeInfo RedirectTargetWrong = new(
        "AGNI4003", "Redirect target written wrong",
        "Redirect(to: ...) takes a SitePath, best made with 'link', never a text. RedirectOut(to: ...) takes the address written as web\"https:" + new string('/', 2) + "...\" right there, and its site is in the calls list under [web].");

    public static readonly DiagnosticCodeInfo StaticLineWrong = new(
        "AGNI4004", "Static line written wrong",
        "Write 'static \"site\" at \"/app\" access public': a folder beside agni.toml in plain words, the address where its files are served, and who may read them (public, signed_in or roles).");

    public static readonly DiagnosticCodeInfo StaticFolderMissing = new(
        "AGNI4005", "Static folder cannot be served",
        "The folder of a 'static' line exists beside agni.toml when the program is built, is a real folder and not a link, and holds at most 10000 files of at most 100 MB together.");

    public static readonly DiagnosticCodeInfo StaticFilesLeftOut = new(
        "AGNI4006", "Files left out of a static folder",
        "Hidden files, links and files whose names have other characters than ASCII letters, digits and - _ . ~ are not served. Rename the files that should be served.");

    public static readonly DiagnosticCodeInfo StaticAddressClash = new(
        "AGNI4007", "Static files and a route share an address",
        "No request could tell them apart. Give the 'static' line an address that no route and no other 'static' line uses.");

    public static readonly DiagnosticCodeInfo StaticOutsideWebProgram = new(
        "AGNI4008", "Static line outside a web program",
        "A 'static' line stands at the top level of a file of a program whose agni.toml has a [web] part.");

    public static readonly DiagnosticCodeInfo UploadRouteWrong = new(
        "AGNI4009", "Upload in a route that cannot take it",
        "An Upload is the only body of a post or put route, and the route line states the largest body it takes, as in 'post \"/photos\" access signed_in with body: 5_000_000'.");

    public static readonly DiagnosticCodeInfo FrameworkValueMade = new(
        "AGNI4010", "Files or Upload made by the program",
        "A value of Files or Upload comes only from the framework, as a parameter of a route function. It cannot be made, read from JSON or settings, or written as JSON.");

    public static readonly DiagnosticCodeInfo FileCallWrong = new(
        "AGNI4011", "Files used the wrong way",
        "Write 'await files.keep(photo, kinds: [Jpeg, Png])', which gives Result<FilePath, FileError>, and 'files.remove(path)' with a FilePath.");

    public static readonly DiagnosticCodeInfo FileErrorHidden = new(
        "AGNI4012", "Own FileError hides the built-in one",
        "files.keep gives the built-in FileError, and this program has its own type of that name. Rename your type.");

    public static IReadOnlyList<DiagnosticCodeInfo> All { get; } =
    [
        LinkTargetNotRoute, LinkArgumentsWrong, LinkFileMissing, RedirectTargetWrong, StaticLineWrong, StaticFolderMissing, StaticFilesLeftOut,
        StaticAddressClash, StaticOutsideWebProgram, UploadRouteWrong, FrameworkValueMade, FileCallWrong, FileErrorHidden,
    ];
}
