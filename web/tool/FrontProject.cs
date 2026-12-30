namespace AgniWeb.Tool;

internal static class FrontProject
{
    public const string FileName = "native.csproj";

    public static IReadOnlyDictionary<string, string> Files(string system, string sdkVersion) => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [FileName] = Project(system),
        ["Directory.Build.props"] = "<Project />\n",
        ["Directory.Build.targets"] = "<Project />\n",
        ["Directory.Packages.props"] = "<Project />\n",
        ["Directory.Build.rsp"] = "",
        [".editorconfig"] = "root = true\n",
        ["global.json"] = $$"""{ "sdk": { "version": "{{sdkVersion}}", "rollForward": "disable", "allowPrerelease": false } }""",
        ["nuget.config"] = """
            <configuration>
              <packageSources><clear /><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /></packageSources>
              <fallbackPackageFolders><clear /></fallbackPackageFolders>
              <disabledPackageSources><clear /></disabledPackageSources>
            </configuration>
            """,
    };

    private static string Project(string system) =>
        $"""
        <Project>
          <PropertyGroup>
            <ImportDirectoryBuildProps>false</ImportDirectoryBuildProps>
            <ImportDirectoryBuildTargets>false</ImportDirectoryBuildTargets>
            <ImportDirectoryPackagesProps>false</ImportDirectoryPackagesProps>
            <ImportUserLocationsByWildcardBeforeMicrosoftCommonProps>false</ImportUserLocationsByWildcardBeforeMicrosoftCommonProps>
            <ImportUserLocationsByWildcardAfterMicrosoftCommonProps>false</ImportUserLocationsByWildcardAfterMicrosoftCommonProps>
            <ImportUserLocationsByWildcardBeforeMicrosoftCommonTargets>false</ImportUserLocationsByWildcardBeforeMicrosoftCommonTargets>
            <ImportUserLocationsByWildcardAfterMicrosoftCommonTargets>false</ImportUserLocationsByWildcardAfterMicrosoftCommonTargets>
            <ImportUserLocationsByWildcardBeforeMicrosoftCSharpTargets>false</ImportUserLocationsByWildcardBeforeMicrosoftCSharpTargets>
            <ImportUserLocationsByWildcardAfterMicrosoftCSharpTargets>false</ImportUserLocationsByWildcardAfterMicrosoftCSharpTargets>
          </PropertyGroup>
          <Import Project="Sdk.props" Sdk="Microsoft.NET.Sdk" />
          <PropertyGroup>
            <OutputType>Exe</OutputType>
            <TargetFramework>{DotnetSdk.Moniker}</TargetFramework>
            <RuntimeIdentifier>{system}</RuntimeIdentifier>
            <AssemblyName>agniweb-front</AssemblyName>
            <Deterministic>true</Deterministic>
            <EnableDefaultItems>false</EnableDefaultItems>
            <GenerateAssemblyInfo>false</GenerateAssemblyInfo>
            <GenerateTargetFrameworkAttribute>false</GenerateTargetFrameworkAttribute>
            <ProduceReferenceAssembly>false</ProduceReferenceAssembly>
            <UseAppHost>false</UseAppHost>
            <DebugType>none</DebugType>
            <DebugSymbols>false</DebugSymbols>
            <StripSymbols>false</StripSymbols>
            <SatelliteResourceLanguages>en</SatelliteResourceLanguages>
            <PublishAot>true</PublishAot>
            <InvariantGlobalization>true</InvariantGlobalization>
            <TrimmerSingleWarn>false</TrimmerSingleWarn>
            <SuppressTrimAnalysisWarnings>false</SuppressTrimAnalysisWarnings>
            <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
            <ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>
            <NuGetAudit>false</NuGetAudit>
            <RestoreConfigFile>$(MSBuildProjectDirectory)/nuget.config</RestoreConfigFile>
            <RestorePackagesWithLockFile>false</RestorePackagesWithLockFile>
            <ControlFlowGuard Condition="$(RuntimeIdentifier.StartsWith('win-'))">Guard</ControlFlowGuard>
          </PropertyGroup>
          <ItemGroup>
            <FrameworkReference Include="Microsoft.AspNetCore.App" />
            <Reference Include="AgniWeb.Core" HintPath="in/AgniWeb.Core.dll" />
            <Reference Include="Agni.Watch" HintPath="in/Agni.Watch.dll" />
          </ItemGroup>
          <Import Project="Sdk.targets" Sdk="Microsoft.NET.Sdk" />
          <Target Name="CoreCompile">
            <Copy SourceFiles="in/agniweb-front.dll" DestinationFiles="@(IntermediateAssembly)" />
          </Target>
          <Target Name="LinkSettings" BeforeTargets="LinkNative">
            <ItemGroup>
              <LinkerArg Condition="$(RuntimeIdentifier.StartsWith('linux-'))" Include="-Wl,-s" />
              <LinkerArg Condition="$(RuntimeIdentifier.StartsWith('osx-'))" Include="-Wl,-reproducible;-Wl,-S;-Wl,-x" />
              <LinkerArg Condition="$(RuntimeIdentifier.StartsWith('win-'))" Include="/Brepro;/DEPENDENTLOADFLAG:0x800" />
            </ItemGroup>
          </Target>
        </Project>
        """;
}
