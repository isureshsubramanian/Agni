using System.Diagnostics.Metrics;

namespace AgniWeb.Front;

internal sealed class KestrelClosings : IDisposable
{
    private readonly Closings closings;
    private readonly MeterListener listener = new();

    public KestrelClosings(Closings closings)
    {
        this.closings = closings;
        listener.InstrumentPublished = static (instrument, listener) =>
        {
            if (instrument.Meter.Name == "Microsoft.AspNetCore.Server.Kestrel" && instrument.Name == "kestrel.connection.duration")
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<double>((_, _, tags, _) => Look(tags));
        listener.Start();
    }

    public void Dispose() => listener.Dispose();

    public static string? LimitOf(string? reason, bool silent) => reason switch
    {
        "request_headers_timeout" => "header time",
        "keep_alive_timeout" when silent => "no request sent",
        "min_request_body_data_rate" => "speed of sent data",
        "min_response_data_rate" => "speed of taken data",
        "max_concurrent_connections_exceeded" => "connections",
        "max_request_headers_total_size_exceeded" => "header size",
        "max_request_header_count_exceeded" => "header count",
        "invalid_request_line" or "invalid_request_headers" or "invalid_http_version" or "error_reading_headers" => "request not readable",
        _ => null,
    };

    private void Look(ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        string? reason = null;
        bool silent = false;
        foreach ((string name, object? value) in tags)
        {
            reason = name == "error.type" ? value as string : reason;
            silent |= name == ConnectionGuard.SilentTag;
        }

        if (LimitOf(reason, silent) is { } limit)
        {
            closings.Count(limit);
        }
    }
}
