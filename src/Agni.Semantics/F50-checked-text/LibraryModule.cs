namespace Agni.Semantics;

public sealed record LibraryModule(string Package, string Name, HandleLibrary Library, FunctionSymbol? Open, bool HoldsTypes)
{
    public static LibraryModule? Find(string package) =>
        OpeningLibrary.Of(package) is { } opening
            ? new LibraryModule(package, opening.Declaration.ModuleName, opening.Handle, opening.Function, HoldsTypes: false)
            : HandleLibrary.Find(package) is { } library
                ? new LibraryModule(package, library.Declaration.ModuleName, library, library.Open, HoldsTypes: true)
                : null;
}
