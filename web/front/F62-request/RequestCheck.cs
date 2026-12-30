using System.Globalization;
using System.Text;
using AgniWatch;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Primitives;

namespace AgniWeb.Front;

internal static class RequestCheck
{
    internal const string StrictLineEndings = "Microsoft.AspNetCore.Server.Kestrel.DisableHttp1LineFeedTerminators";

    private static readonly string[] SingleHeaders = ["Content-Length", "Content-Type", "Authorization", "Origin", "Transfer-Encoding"];
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly HashSet<string> PackedTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/gzip", "application/x-gzip", "application/zip", "application/x-zip-compressed",
        "application/zstd", "application/x-bzip2", "application/x-xz", "application/x-7z-compressed",
        "application/vnd.rar", "application/x-rar-compressed",
    };

    public static void SetUp(KestrelServerOptions options, Settings settings)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(settings);
        options.AddServerHeader = false;
        options.AllowSynchronousIO = false;
        options.ConfigureEndpointDefaults(static listen => listen.Protocols = HttpProtocols.Http1);
        options.Limits.MaxConcurrentUpgradedConnections = 0;
        options.Limits.MaxRequestLineSize = settings.AddressBytes;
        options.Limits.MaxRequestHeadersTotalSize = settings.HeaderBytes;
        options.Limits.MaxRequestHeaderCount = settings.HeaderCount;
    }

    public static Refusal? Judge(HttpContext context, int port)
    {
        ArgumentNullException.ThrowIfNull(context);
        HttpRequest request = context.Request;
        IHeaderDictionary headers = request.Headers;
        if (CanonicalHost(headers.Host, port, request.IsHttps) is null)
        {
            return new Refusal(421, "This site name is not accepted.", Events.UnknownSiteName, "site name", CloseConnection: true);
        }

        if (request.Protocol != "HTTP/1.1")
        {
            return Unclear("protocol");
        }

        if (!AllowedTarget(context.Features.Get<IHttpRequestFeature>()?.RawTarget))
        {
            return Unclear("request target");
        }

        if (request.Method is not ("GET" or "HEAD" or "POST" or "PUT" or "PATCH" or "DELETE"))
        {
            return Unclear("method");
        }

        return JudgeHeaders(request);
    }

    internal static string? CanonicalHost(StringValues host, int port, bool https)
    {
        if (host.Count != 1)
        {
            return null;
        }

        string suffix = port.ToString(CultureInfo.InvariantCulture);
        string local = "localhost:" + suffix;
        if (string.Equals(host[0], local, StringComparison.OrdinalIgnoreCase))
        {
            return local;
        }

        return !https && (host[0] == "127.0.0.1:" + suffix || host[0] == "[::1]:" + suffix) ? host[0] : null;
    }

    private static Refusal? JudgeHeaders(HttpRequest request)
    {
        IHeaderDictionary headers = request.Headers;
        foreach (string name in SingleHeaders)
        {
            StringValues values = headers[name];
            if (values.Count > 1 || (values.Count == 1 && HasListSeparator(values[0])))
            {
                return Unclear("repeated header");
            }
        }

        if (!OffersOnlyHttp2(headers) && (headers.ContainsKey("Upgrade") || headers.GetCommaSeparatedValues("Connection").Contains("upgrade", StringComparer.OrdinalIgnoreCase)))
        {
            return Unclear("upgrade");
        }

        if (headers.ContainsKey("Expect") && (headers.Expect.Count != 1 || !string.Equals(headers.Expect[0], "100-continue", StringComparison.OrdinalIgnoreCase)))
        {
            return Unclear("expectation");
        }

        if (headers.ContainsKey("Trailer"))
        {
            return Unclear("trailers");
        }

        if (headers.ContainsKey("Content-Encoding") || IsPacked(headers.ContentType))
        {
            return Packed();
        }

        if (headers.ContainsKey("Transfer-Encoding") && JudgeTransfer(headers) is { } wrongTransfer)
        {
            return wrongTransfer;
        }

        if (request.Method is "GET" or "HEAD" && (request.ContentLength > 0 || headers.ContainsKey("Transfer-Encoding")))
        {
            return Unclear("body on read request");
        }

        return null;
    }

    public static Refusal? JudgeEnd(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Features.Get<IHttpRequestTrailersFeature>() is { Available: true, Trailers.Count: > 0 } ? Unclear("trailers") : null;
    }

    private static bool OffersOnlyHttp2(IHeaderDictionary headers) =>
        headers.Upgrade.Count == 1 && string.Equals(headers.Upgrade[0], "h2c", StringComparison.OrdinalIgnoreCase);

    private static Refusal? JudgeTransfer(IHeaderDictionary headers)
    {
        if (headers.ContainsKey("Content-Length") || headers.ContainsKey("X-Content-Length"))
        {
            return Unclear("conflicting body lengths");
        }

        return string.Equals(headers.TransferEncoding[0], "chunked", StringComparison.OrdinalIgnoreCase)
            ? null
            : Packed();
    }

    private static bool IsPacked(StringValues contentType)
    {
        string? type = contentType.Count == 1 ? contentType[0] : null;
        if (type is null)
        {
            return false;
        }

        int parameters = type.IndexOf(';', StringComparison.Ordinal);
        return PackedTypes.Contains((parameters < 0 ? type : type[..parameters]).Trim());
    }

    private static bool HasListSeparator(string? value)
    {
        bool quoted = false;
        bool escaped = false;
        foreach (char character in value.AsSpan())
        {
            if (escaped)
            {
                escaped = false;
                continue;
            }

            if (character == '"')
            {
                quoted = !quoted;
            }
            else if (quoted && character == '\\')
            {
                escaped = true;
            }
            else if (!quoted && character == ',')
            {
                return true;
            }
        }

        return false;
    }

    private static bool AllowedTarget(string? target)
    {
        if (string.IsNullOrEmpty(target) || target[0] != '/')
        {
            return false;
        }

        int queryAt = target.IndexOf('?', StringComparison.Ordinal);
        ReadOnlySpan<char> path = queryAt < 0 ? target.AsSpan() : target.AsSpan(0, queryAt);
        return AllowedPath(path) && (queryAt < 0 || AllowedQuery(target.AsSpan(queryAt + 1)));
    }

    private static bool AllowedPath(ReadOnlySpan<char> path)
    {
        if (path.Contains("//", StringComparison.Ordinal))
        {
            return false;
        }

        byte[] decoded = new byte[path.Length];
        int length = 0;
        int segmentStart = 0;
        for (int i = 0; i < path.Length; i++)
        {
            char character = path[i];
            if (character == '/')
            {
                if (IsDotSegment(decoded.AsSpan(segmentStart, length - segmentStart)))
                {
                    return false;
                }

                decoded[length++] = (byte)'/';
                segmentStart = length;
                continue;
            }

            if (character > 0x7e || character is '#' or '\\' || char.IsControl(character))
            {
                return false;
            }

            int octet = character;
            if (character == '%')
            {
                octet = ReadEscape(path, ref i);
                if (IsBadEscape(octet) || octet is '/' or '\\')
                {
                    return false;
                }
            }

            decoded[length++] = (byte)octet;
        }

        return !IsDotSegment(decoded.AsSpan(segmentStart, length - segmentStart)) && IsUtf8(decoded.AsSpan(0, length));
    }

    private static bool IsDotSegment(ReadOnlySpan<byte> segment) => segment.SequenceEqual("."u8) || segment.SequenceEqual(".."u8);

    private static bool IsUtf8(ReadOnlySpan<byte> decoded)
    {
        try
        {
            _ = StrictUtf8.GetCharCount(decoded);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static bool AllowedQuery(ReadOnlySpan<char> query)
    {
        for (int i = 0; i < query.Length; i++)
        {
            char character = query[i];
            if (character == '#' || char.IsControl(character) || (character == '%' && ReadEscape(query, ref i) is var octet && IsBadEscape(octet) && octet is not ('\t' or '\n' or '\r')))
            {
                return false;
            }
        }

        return true;
    }

    private static int ReadEscape(ReadOnlySpan<char> text, ref int index)
    {
        if (text.Length - index < 3)
        {
            return -1;
        }

        int high = HexDigit(text[index + 1]);
        int low = HexDigit(text[index + 2]);
        index += 2;
        return high < 0 || low < 0 ? -1 : (high << 4) | low;
    }

    private static int HexDigit(char digit) => digit switch
    {
        >= '0' and <= '9' => digit - '0',
        >= 'A' and <= 'F' => digit - 'A' + 10,
        >= 'a' and <= 'f' => digit - 'a' + 10,
        _ => -1,
    };

    private static bool IsBadEscape(int octet) => octet < 0x20 || octet == 0x7f;

    private static Refusal Unclear(string detail) =>
        new(400, "The request was not clear.", Events.RequestNotClear, detail, CloseConnection: true);

    private static Refusal Packed() =>
        new(415, "Packed data is not accepted.", Events.RequestNotClear, "packed body", CloseConnection: true);
}
