using System.Collections.Frozen;

namespace Agni.Metadata.MayUse;

[Flags]
public enum Powers
{
    Nothing = 0,

    Files = 1,

    Internet = 2,

    OtherPrograms = 4,

    ComputerSettings = 8,

    Anything = 16,
}

public static class PowerTable
{
    private const string TextMark = "(text)";

    private const string Rules = """
        nothing: Microsoft.Extensions.Caching.Distributed Microsoft.Extensions.Caching.Hybrid Microsoft.Extensions.Caching.Memory
        nothing: Microsoft.Extensions.Configuration Microsoft.Extensions.DependencyInjection Microsoft.Extensions.DependencyInjection.Extensions
        nothing: Microsoft.Extensions.Diagnostics.Metrics Microsoft.Extensions.Diagnostics.Tracing Microsoft.Extensions.FileProviders
        nothing: Microsoft.Extensions.Hosting Microsoft.Extensions.Internal Microsoft.Extensions.Logging Microsoft.Extensions.Logging.Abstractions
        nothing: Microsoft.Extensions.Logging.Abstractions.Internal Microsoft.Extensions.Logging.Internal Microsoft.Extensions.Options Microsoft.Extensions.Primitives
        nothing: Microsoft.VisualBasic Microsoft.VisualBasic.CompilerServices Microsoft.Win32.SafeHandles
        nothing: System System.Buffers System.Buffers.Binary System.Buffers.Text System.CodeDom.Compiler
        nothing: System.Collections System.Collections.Concurrent System.Collections.Frozen System.Collections.Generic System.Collections.Immutable
        nothing: System.Collections.ObjectModel System.Collections.Specialized System.ComponentModel System.ComponentModel.DataAnnotations
        nothing: System.ComponentModel.DataAnnotations.Schema System.Configuration.Assemblies System.Data System.Data.Common System.Data.SqlTypes
        nothing: System.Diagnostics System.Diagnostics.CodeAnalysis System.Diagnostics.Contracts System.Diagnostics.Metrics System.Diagnostics.SymbolStore
        nothing: System.Diagnostics.Tracing System.Drawing System.Formats.Asn1 System.Globalization System.IO.Compression System.IO.Pipelines
        nothing: System.Linq System.Linq.Expressions System.Net.Cache System.Net.Http.Headers System.Net.Http.Metrics System.Net.Mail System.Net.Mime
        nothing: System.Net.Security System.Net.ServerSentEvents System.Numerics System.Numerics.Colors System.Reflection System.Reflection.Metadata
        nothing: System.Reflection.Metadata.Ecma335 System.Reflection.PortableExecutable System.Resources System.Runtime System.Runtime.CompilerServices
        nothing: System.Runtime.ConstrainedExecution System.Runtime.ExceptionServices System.Runtime.InteropServices System.Runtime.InteropServices.Marshalling
        nothing: System.Runtime.Intrinsics System.Runtime.Intrinsics.Arm System.Runtime.Intrinsics.Wasm System.Runtime.Intrinsics.X86 System.Runtime.Remoting
        nothing: System.Runtime.Serialization System.Runtime.Serialization.DataContracts System.Runtime.Serialization.Formatters
        nothing: System.Runtime.Serialization.Json System.Runtime.Versioning System.Security System.Security.Authentication
        nothing: System.Security.Authentication.ExtendedProtection System.Security.Claims System.Security.Cryptography
        nothing: System.Security.Cryptography.X509Certificates System.Security.Permissions System.Security.Policy System.Security.Principal
        nothing: System.Text System.Text.Encodings.Web System.Text.Json System.Text.Json.Nodes System.Text.Json.Schema System.Text.Json.Serialization
        nothing: System.Text.Json.Serialization.Metadata System.Text.RegularExpressions System.Text.Unicode System.Threading System.Threading.Channels
        nothing: System.Threading.Tasks System.Threading.Tasks.Dataflow System.Threading.Tasks.Sources System.Timers System.Transactions System.Web
        nothing: System.Windows.Input System.Windows.Markup System.Xml System.Xml.Linq System.Xml.Resolvers System.Xml.Schema System.Xml.Serialization
        nothing: System.Xml.XPath System.Xml.Xsl
        files: Microsoft.VisualBasic.FileIO System.Formats.Tar System.IO System.IO.Enumeration System.IO.IsolatedStorage System.IO.MemoryMappedFiles
        files: System.Security.AccessControl
        internet: System.Net System.Net.Http System.Net.Http.Json System.Net.NetworkInformation System.Net.Quic System.Net.Sockets System.Net.WebSockets
        programs: System.IO.Pipes
        settings: Microsoft.Win32
        anything: Microsoft.CSharp.RuntimeBinder System.ComponentModel.Design System.ComponentModel.Design.Serialization System.Dynamic
        anything: System.Reflection.Emit System.Runtime.InteropServices.ComTypes System.Runtime.InteropServices.Java
        anything: System.Runtime.InteropServices.JavaScript System.Runtime.InteropServices.ObjectiveC System.Runtime.InteropServices.Swift
        anything: System.Runtime.Loader System.Runtime.Serialization.Formatters.Binary

        files: Microsoft.VisualBasic / FileSystem
        anything: Microsoft.VisualBasic / Interaction
        anything: Microsoft.VisualBasic.CompilerServices / NewLateBinding LateBinding

        anything: System / AppDomain.CreateInstance AppDomain.CreateInstanceAndUnwrap AppDomain.CreateInstanceFrom AppDomain.CreateInstanceFromAndUnwrap
        anything: System / AppDomain.ExecuteAssembly AppDomain.ExecuteAssemblyByName AppDomain.Load
        anything: System / Activator.CreateInstance Activator.CreateInstanceFrom Delegate.CreateDelegate
        anything: System / Type.InvokeMember Type.GetTypeFromProgID Type.GetTypeFromCLSID
        settings: System / Environment.GetEnvironmentVariable Environment.GetEnvironmentVariables Environment.SetEnvironmentVariable
        settings: System / Environment.ExpandEnvironmentVariables Environment.GetFolderPath Environment.GetLogicalDrives Environment.set_CurrentDirectory
        settings: System / Environment.get_UserName Environment.get_UserDomainName Environment.get_MachineName Environment.get_SystemDirectory

        anything: System.ComponentModel / TypeDescriptor.CreateInstance TypeDescriptionProvider.CreateInstance PropertyDescriptor LicenseManager

        files+internet: System.Data / *.ReadXml(text) *.ReadXmlSchema(text) *.InferXmlSchema(text)
        files: System.Data / *.WriteXml(text) *.WriteXmlSchema(text)
        anything: System.Data.Common / DbProviderFactories

        programs: System.Diagnostics / Process ProcessStartInfo ProcessModule ProcessThread ProcessModuleCollection ProcessThreadCollection
        files: System.Diagnostics / FileVersionInfo DefaultTraceListener.set_LogFileName
        files: System.Diagnostics / TextWriterTraceListener..ctor(text) DelimitedListTraceListener..ctor(text) XmlWriterTraceListener..ctor(text)

        nothing: System.Dynamic / DynamicObject ExpandoObject

        nothing: System.IO / BinaryReader BinaryWriter BufferedStream MemoryStream Path Stream StreamReader StreamWriter StringReader StringWriter
        nothing: System.IO / TextReader TextWriter UnmanagedMemoryAccessor UnmanagedMemoryStream FileSystemEventArgs RenamedEventArgs ErrorEventArgs EnumerationOptions
        files: System.IO / Path.Exists Path.GetTempFileName StreamReader..ctor(text) StreamWriter..ctor(text)
        files: System.IO.Compression / ZipFile ZipFileExtensions
        nothing: System.IO.Enumeration / FileSystemName

        anything: System.Linq / EnumerableQuery EnumerableExecutor
        anything: System.Linq.Expressions / *.Compile *.CompileToMethod

        nothing: System.Net / AuthenticationManager Authorization Cookie CookieCollection CookieContainer CredentialCache DnsEndPoint EndPoint
        nothing: System.Net / GlobalProxySelection HttpVersion ICredentials ICredentialsByHost ICredentialPolicy IPAddress IPEndPoint IPNetwork IWebProxy
        nothing: System.Net / NetworkCredential SocketAddress WebHeaderCollection WebProxy WebUtility
        nothing: System.Net.Http / ByteArrayContent FormUrlEncodedContent HttpContent HttpMethod HttpProtocolException HttpRequestMessage HttpRequestOptions
        nothing: System.Net.Http / HttpRequestOptionsKey HttpResponseMessage MultipartContent MultipartFormDataContent ReadOnlyMemoryContent StreamContent StringContent
        nothing: System.Net.Http.Json / HttpContentJsonExtensions JsonContent
        internet: System.Net.Mail / SmtpClient
        files: System.Net.Mail / AttachmentBase..ctor(text) Attachment..ctor(text) AlternateView..ctor(text) LinkedResource..ctor(text)
        nothing: System.Net.NetworkInformation / PhysicalAddress

        anything: System.Reflection / *.Invoke *.InvokeMember *.InvokeWithSpan *.CreateDelegate *.CreateInstance *.GetValue *.GetValueDirect
        anything: System.Reflection / *.SetValue *.SetValueDirect *.Load *.LoadFile *.LoadFrom *.LoadModule *.LoadWithPartialName *.UnsafeLoadFrom
        files: System.Reflection / Assembly.GetFile Assembly.GetFiles AssemblyName.GetAssemblyName
        anything: System.Reflection.Metadata / MetadataUpdater

        files: System.Resources / *.CreateFileBasedResourceManager ResourceReader..ctor(text) ResourceSet..ctor(text) ResourceWriter..ctor(text)
        files: System.Runtime / ProfileOptimization

        anything: System.Runtime.InteropServices / NativeLibrary ComWrappers ICustomFactory UnixProcessStartArguments WindowsProcessStartArguments
        anything: System.Runtime.InteropServices / Marshal.BindToMoniker Marshal.GetActiveObject Marshal.GetDelegateForFunctionPointer
        anything: System.Runtime.InteropServices / Marshal.GetObjectForIUnknown Marshal.GetTypedObjectForIUnknown Marshal.GetUniqueObjectForIUnknown
        anything: System.Runtime.InteropServices / Marshal.CreateWrapperOfType Marshal.GetTypeFromCLSID

        settings: System.Security.Cryptography / CngKey CspKeyContainerInfo SafeEvpPKeyHandle
        settings: System.Security.Cryptography.X509Certificates / X509Store
        internet: System.Security.Cryptography.X509Certificates / X509Chain.Build
        files: System.Security.Cryptography.X509Certificates / *.CreateFromCertFile *.CreateFromSignedFile *.CreateFromPemFile *.CreateFromEncryptedPemFile
        files: System.Security.Cryptography.X509Certificates / *.ImportFromPemFile *.LoadCertificateFromFile *.LoadPkcs12FromFile *.LoadPkcs12CollectionFromFile
        files: System.Security.Cryptography.X509Certificates / X509Certificate..ctor(text) X509Certificate2..ctor(text) *.Import(text)

        files: System.Text.RegularExpressions / Regex.CompileToAssembly

        internet: System.Xml / XmlUrlResolver XmlSecureResolver
        files+internet: System.Xml / XmlReader.Create(text) XmlDocument.Load(text) XmlDataDocument.Load(text) XmlTextReader..ctor(text) XmlValidatingReader..ctor(text)
        files: System.Xml / XmlWriter.Create(text) XmlDocument.Save(text) XmlTextWriter..ctor(text)
        files+internet: System.Xml.Linq / *.Load(text)
        files: System.Xml.Linq / *.Save(text)
        files+internet: System.Xml.Schema / XmlSchemaSet.Add(text) XmlSchemaCollection.Add(text)
        files+internet: System.Xml.XPath / XPathDocument..ctor(text)
        files+internet: System.Xml.Xsl / *.Load(text) *.Transform(text)
        """;

    private static readonly (FrozenDictionary<string, Powers> Namespaces, FrozenDictionary<string, Powers> Parts) Table = Parse();

    public static IReadOnlyList<(Powers Power, string Word)> Words { get; } =
    [
        (Powers.Files, "files"),
        (Powers.Internet, "internet"),
        (Powers.OtherPrograms, "other programs"),
        (Powers.ComputerSettings, "computer settings"),
        (Powers.Anything, "anything"),
    ];

    public static bool KnowsNamespace(string name) => Table.Namespaces.ContainsKey(name);

    public static IEnumerable<string> NamedTypes => Table.Parts.Keys
        .Select(static key => (Key: key, Split: key.IndexOf('/', StringComparison.Ordinal)))
        .Where(static part => part.Key[part.Split + 1] != '*')
        .Select(static part => part.Key[..part.Split] + "." + part.Key[(part.Split + 1)..].Split('.')[0])
        .Distinct(StringComparer.Ordinal);

    public static Powers? Find(string space, string type, string member, bool takesText)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(member);
        if (!Table.Namespaces.TryGetValue(space, out Powers general))
        {
            return null;
        }

        string plain = OuterType(type);
        foreach (string owner in (string[])[plain, "*"])
        {
            string key = space + "/" + owner + "." + member;
            if (takesText && Table.Parts.TryGetValue(key + TextMark, out Powers withText))
            {
                return withText;
            }

            if (Table.Parts.TryGetValue(key, out Powers exact))
            {
                return exact;
            }
        }

        return Table.Parts.TryGetValue(space + "/" + plain, out Powers whole) ? whole
            : plain.EndsWith("Exception", StringComparison.Ordinal) || plain.EndsWith("Attribute", StringComparison.Ordinal) ? Powers.Nothing
            : general;
    }

    private static string OuterType(string type)
    {
        string outer = type.Split('+')[0];
        int arity = outer.IndexOf('`', StringComparison.Ordinal);
        return arity < 0 ? outer : outer[..arity];
    }

    private static (FrozenDictionary<string, Powers> Namespaces, FrozenDictionary<string, Powers> Parts) Parse()
    {
        var namespaces = new Dictionary<string, Powers>(StringComparer.Ordinal);
        var parts = new Dictionary<string, Powers>(StringComparer.Ordinal);
        foreach (string line in Rules.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int colon = line.IndexOf(':', StringComparison.Ordinal);
            Powers power = line[..colon].Split('+').Aggregate(Powers.Nothing, static (all, word) => all | PowerOf(word));
            string[] names = line[(colon + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (names is [string space, "/", .. string[] owned])
            {
                foreach (string part in owned)
                {
                    parts.Add(space + "/" + part, power);
                }
            }
            else
            {
                foreach (string name in names)
                {
                    namespaces.Add(name, power);
                }
            }
        }

        return (namespaces.ToFrozenDictionary(StringComparer.Ordinal), parts.ToFrozenDictionary(StringComparer.Ordinal));
    }

    private static Powers PowerOf(string word) => word switch
    {
        "nothing" => Powers.Nothing,
        "files" => Powers.Files,
        "internet" => Powers.Internet,
        "programs" => Powers.OtherPrograms,
        "settings" => Powers.ComputerSettings,
        "anything" => Powers.Anything,
        _ => throw new InvalidOperationException($"The word '{word}' is not in the table."),
    };
}
