using Agni.CheckedText;

namespace Agni.Semantics;

internal sealed record OpeningLibrary(string Package, IHandleOpening Declaration, HandleLibrary Handle, FunctionSymbol Function)
{
    private static readonly Lazy<OpeningLibrary[]> Known = new(() =>
        [.. TextLibraries.TrustedNames.Select(Load).OfType<OpeningLibrary>()]);

    public static OpeningLibrary? Of(string package) => Known.Value.FirstOrDefault(opening => opening.Package == package);

    public static OpeningLibrary? Named(string module) => Known.Value.FirstOrDefault(opening => opening.Declaration.ModuleName == module);

    public static OpeningLibrary? Owner(FunctionSymbol function) => Known.Value.FirstOrDefault(opening => ReferenceEquals(opening.Function, function));

    public static OpeningLibrary? ForSettings(HandleLibrary library, LibrarySettings settings) =>
        Known.Value.FirstOrDefault(opening => ReferenceEquals(opening.Handle, library)
            && opening.Declaration.RequiredSetting is { } required && settings.Values.GetValueOrDefault(required.Name) == required.Value);

    private static OpeningLibrary? Load(string package) =>
        TextLibraries.Load<IHandleOpening>(package) is { } declaration && HandleLibrary.Find(declaration.HandlePackage) is { } handle
            ? new OpeningLibrary(package, declaration, handle,
                HandleLibrary.Make(declaration.OpenName, BuiltInTypes.ResultOf(handle.Handle, handle.Error), waits: true, []))
            : null;
}
