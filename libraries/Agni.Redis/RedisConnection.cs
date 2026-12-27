using System.Net.Sockets;

namespace Agni.Redis;

internal sealed class RedisConnection(Stream stream, RedisNetworkStream? network = null) : IDisposable
{
    internal RedisWire Wire { get; } = new(stream);

    internal Idle Observe(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new Idle(this, stream, network);
    }

    public void Dispose()
    {
        try
        {
            network?.Abort();
            stream.Dispose();
        }
        catch (Exception error) when (RedisProblem.IsExpected(error))
        {
        }
    }

    internal sealed class Idle : IDisposable
    {
        private readonly RedisNetworkStream? _network;
        private readonly long _received;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task<Observation> _read;

        internal Idle(RedisConnection connection, Stream stream, RedisNetworkStream? network)
        {
            Connection = connection;
            _network = network;
            _received = network?.Received ?? 0;
            _read = ObserveAsync(stream, _stop.Token);
        }

        internal RedisConnection Connection { get; }

        internal bool IsQuiet => !_read.IsCompleted && IsTransportQuiet;

        internal bool HasData => _read.IsCompletedSuccessfully && _read.Result == Observation.Data;

        private bool IsTransportQuiet => _network?.IsQuiet(_received) ?? true;

        internal async ValueTask<bool> ResumeAsync(CancellationToken cancellationToken)
        {
            if (!IsQuiet)
            {
                return false;
            }

            await _stop.CancelAsync().ConfigureAwait(false);
            Observation result = await _read.WaitAsync(cancellationToken).ConfigureAwait(false);
            return result == Observation.Stopped && IsTransportQuiet;
        }

        public void Dispose()
        {
            _stop.Cancel();
            _stop.Dispose();
        }

        private static async Task<Observation> ObserveAsync(Stream stream, CancellationToken cancellationToken)
        {
            try
            {
                int received = await stream.ReadAsync(new byte[1].AsMemory(), cancellationToken).ConfigureAwait(false);
                return received == 0 ? Observation.Closed : Observation.Data;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return Observation.Stopped;
            }
            catch (Exception error) when (RedisProblem.IsExpected(error))
            {
                return Observation.Closed;
            }
        }

        private enum Observation { Stopped, Closed, Data }
    }
}

internal sealed class RedisNetworkStream(Socket transport, bool tls) : NetworkStream(transport, ownsSocket: true)
{
    private readonly byte[] _header = new byte[5];
    private long _received;
    private int _headerBytes;
    private int _recordBytes;

    internal long Received => Interlocked.Read(ref _received);

    internal bool IsQuiet(long received)
    {
        try
        {
            return Received == received && _headerBytes == 0 && _recordBytes == 0 &&
                Socket.Connected && !Socket.Poll(0, SelectMode.SelectRead);
        }
        catch (Exception error) when (error is SocketException or ObjectDisposedException)
        {
            return false;
        }
    }

    internal void Abort() => Socket.Dispose();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        int count = await base.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        if (count != 0)
        {
            if (tls)
            {
                TrackRecords(buffer.Span[..count]);
            }

            Interlocked.Add(ref _received, count);
        }

        return count;
    }

    private void TrackRecords(ReadOnlySpan<byte> received)
    {
        while (!received.IsEmpty)
        {
            if (_recordBytes != 0)
            {
                int body = Math.Min(received.Length, _recordBytes);
                _recordBytes -= body;
                received = received[body..];
                continue;
            }

            int header = Math.Min(received.Length, _header.Length - _headerBytes);
            received[..header].CopyTo(_header.AsSpan(_headerBytes));
            received = received[header..];
            _headerBytes += header;
            if (_headerBytes == _header.Length)
            {
                _recordBytes = (_header[3] << 8) | _header[4];
                _headerBytes = 0;
            }
        }
    }
}
