namespace AgniWeb.Front;

internal static class StartEnvironment
{
    private static readonly HashSet<string> Hosting = new(StringComparer.OrdinalIgnoreCase)
    {
        "URLS", "SERVER.URLS", "HTTP_PORTS", "HTTPS_PORTS", "PREFERHOSTINGURLS",
        "FORWARDEDHEADERS_ENABLED", "HOSTINGSTARTUPASSEMBLIES", "HOSTINGSTARTUPEXCLUDEASSEMBLIES",
        "PREVENTHOSTINGSTARTUP", "APPLICATIONNAME", "CONTENTROOT", "WEBROOT", "CONFIGURATIONFILE",
    };

    private static readonly HashSet<string> Loaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "DOTNET_STARTUP_HOOKS", "DOTNET_ADDITIONAL_DEPS", "DOTNET_SHARED_STORE",
        "DOTNET_MODIFIABLE_ASSEMBLIES", "DOTNET_DiagnosticPorts", "COMPlus_DiagnosticPorts",
        "DOTNET_DefaultDiagnosticPortSuspend", "COMPlus_DefaultDiagnosticPortSuspend",
        "DOTNET_GCHeapHardLimit", "COMPlus_GCHeapHardLimit",
        "DOTNET_GCHeapHardLimitPercent", "COMPlus_GCHeapHardLimitPercent",
        "DOTNET_ROLL_FORWARD", "DOTNET_ROLL_FORWARD_ON_NO_CANDIDATE_FX", "DOTNET_ROLL_FORWARD_TO_PRERELEASE",
        "DOTNET_RUNTIME_ID", "DOTNET_MULTILEVEL_LOOKUP",
        "LD_PRELOAD", "LD_AUDIT", "LD_LIBRARY_PATH", "LD_ORIGIN_PATH",
        "DYLD_INSERT_LIBRARIES", "DYLD_LIBRARY_PATH", "DYLD_ROOT_PATH", "DYLD_IMAGE_SUFFIX", "DYLD_FORCE_FLAT_NAMESPACE",
        "DYLD_FRAMEWORK_PATH", "DYLD_FALLBACK_LIBRARY_PATH", "DYLD_FALLBACK_FRAMEWORK_PATH",
        "DYLD_VERSIONED_LIBRARY_PATH", "DYLD_VERSIONED_FRAMEWORK_PATH",
    };

    private static readonly string[] ProfilerPrefixes = ["CORECLR_", "COR_", "DOTNET_", "COMPlus_"];

    private static readonly HashSet<string> Diagnostics = new(StringComparer.OrdinalIgnoreCase)
    {
        "DOTNET_EnableDiagnostics", "DOTNET_EnableDiagnostics_Profiler", "DOTNET_EnableDiagnostics_IPC",
        "COMPlus_EnableDiagnostics", "COMPlus_EnableDiagnostics_Profiler", "COMPlus_EnableDiagnostics_IPC",
    };

    public static bool IsDangerous(string name, string value)
    {
        if (Loaders.Contains(name) || Diagnostics.Contains(name) && value != "0")
        {
            return true;
        }

        foreach (string prefix in ProfilerPrefixes)
        {
            if (StartsWith(name, prefix + "PROFILER") || name.Equals(prefix + "ENABLE_PROFILING", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        string setting = name;
        if (StartsWith(setting, "ASPNETCORE_"))
        {
            setting = setting["ASPNETCORE_".Length..];
        }
        else if (StartsWith(setting, "DOTNET_"))
        {
            setting = setting["DOTNET_".Length..];
        }

        setting = setting.Replace("__", ":", StringComparison.Ordinal);
        return Hosting.Contains(setting) ||
            StartsWith(setting, "Kestrel:") ||
            StartsWith(setting, "Kestrel_") ||
            StartsWith(setting, "Microsoft.AspNetCore.Server.Kestrel") ||
            StartsWith(setting, "Microsoft:AspNetCore:Server:Kestrel") ||
            StartsWith(setting, "Microsoft_AspNetCore_Server_Kestrel");
    }

    public static string DisplayName(string name)
    {
        int length = 0;
        while (length < name.Length && (char.IsAsciiLetterOrDigit(name[length]) || name[length] is '_' or '.' or ':'))
        {
            length++;
        }

        return length == name.Length ? name : name[..length] + "…";
    }

    private static bool StartsWith(string text, string prefix) => text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
}
