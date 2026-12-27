namespace Agni.CheckedText;

public interface IHandleOpening
{
    string ModuleName { get; }

    string OpenName { get; }

    string HandlePackage { get; }

    HandleSetting? RequiredSetting { get; }
}

public sealed record HandleSetting(string Name, string Value);
