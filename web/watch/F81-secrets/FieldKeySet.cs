using System.Diagnostics;

namespace AgniWatch;

public sealed record FieldKey(int Number, string Name);

public sealed record FieldKeyInfo(int Number, string Name, bool Active);

[DebuggerDisplay(Secret.Removed)]
public sealed class FieldKeySet : IDisposable
{
    private const string Place = "private-fields";
    private static readonly int MostKeys = (SecretSource.MostFileBytes + 1)
        / (SecretSource.Prefix.Length + "A=\n".Length + FieldCipher.KeyTextLength);
    private readonly Lock gate = new();
    private readonly SemaphoreSlim serial = new(1, 1);
    private int reloads;

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private Snapshot? state;

    private FieldKeySet(Snapshot initial) => state = initial;

    private Snapshot Current => state ?? throw new ObjectDisposedException(nameof(FieldKeySet));

    public static async Task<FieldKeySet> LoadAsync(string folder, FieldKey active, IReadOnlyList<FieldKey> older,
        CancellationToken cancellationToken)
    {
        try
        {
            Dictionary<string, SecretValue> environment = SecretSource.TakeEnvironment();
            cancellationToken.ThrowIfCancellationRequested();
            FieldKeyInfo[] fields = Declare(active, older);
            SecretStore store = await SecretStore.LoadAsync(folder, Needs(fields), TimeProvider.System, environment,
                cancellationToken).ConfigureAwait(false);
            Snapshot initial = new(store, fields);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                return new FieldKeySet(initial);
            }
            catch
            {
                initial.Release();
                throw;
            }
        }
        catch (SecretProblem problem)
        {
            throw new InvalidDataException(problem.Message);
        }
    }

    public async Task ReloadAsync(FieldKey active, IReadOnlyList<FieldKey> older, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        FieldKeyInfo[] fields = Declare(active, older);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(state is null, this);
            reloads++;
        }

        try
        {
            await serial.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await ReplaceAsync(fields, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                serial.Release();
            }
        }
        catch (SecretProblem problem)
        {
            throw new InvalidDataException(problem.Message);
        }
        finally
        {
            lock (gate)
            {
                if (--reloads == 0 && state is null)
                {
                    serial.Dispose();
                }
            }
        }
    }

    private async Task ReplaceAsync(FieldKeyInfo[] fields, CancellationToken cancellationToken)
    {
        SecretStore source;
        lock (gate)
        {
            source = Current.Store;
        }

        SecretStore store = await source.ReloadAsync(Needs(fields), cancellationToken).ConfigureAwait(false);
        Snapshot next = new(store, fields);
        Snapshot previous;
        try
        {
            lock (gate)
            {
                previous = Current;
                previous.Cipher.CheckReplacement(next.Cipher);
                cancellationToken.ThrowIfCancellationRequested();
                state = next;
            }
        }
        catch
        {
            next.Release();
            throw;
        }

        previous.Release();
    }

    public IReadOnlyList<FieldKeyInfo> Overview()
    {
        lock (gate)
        {
            return Current.Fields;
        }
    }

    internal string Seal(string purpose, string plain)
    {
        using Lease lease = Acquire();
        return lease.Seal(purpose, plain);
    }

    internal string Open(string purpose, string text)
    {
        using Lease lease = Acquire();
        return lease.Open(purpose, text);
    }

    internal Lease Acquire() => new(this);

    [DebuggerDisplay(Secret.Removed)]
    internal sealed class Lease : IDisposable
    {
        private readonly Lock gate = new();

        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        private Snapshot? held;

        internal Lease(FieldKeySet owner)
        {
            lock (owner.gate)
            {
                held = owner.Current;
                held.Retain();
            }
        }

        private FieldCipher Cipher => held?.Cipher ?? throw new ObjectDisposedException(nameof(Lease));

        internal string Seal(string purpose, string plain)
        {
            if (plain is null)
            {
                throw new InvalidDataException("The field could not be encrypted. Check its text.");
            }

            lock (gate)
            {
                try
                {
                    return Cipher.Seal(purpose, new SecretValue(plain));
                }
                catch (SecretProblem problem)
                {
                    throw new InvalidDataException(problem.Message);
                }
            }
        }

        internal string Open(string purpose, string text)
        {
            lock (gate)
            {
                return Cipher.TryOpen(purpose, text, out SecretValue? value, out string? problem)
                    ? value.Reveal()
                    : throw new InvalidDataException(problem);
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                held?.Release();
                held = null;
            }
        }

        public override string ToString() => Secret.Removed;
    }

    public void Dispose()
    {
        Snapshot? previous;
        lock (gate)
        {
            previous = state;
            state = null;
            if (previous is not null && reloads == 0)
            {
                serial.Dispose();
            }
        }

        previous?.Release();
    }

    private static FieldKeyInfo[] Declare(FieldKey active, IReadOnlyList<FieldKey> older)
    {
        int count = older?.Count ?? -1;
        if (older is null || count < 0 || count >= MostKeys)
        {
            throw new InvalidDataException($"Provide a list of at most {MostKeys - 1} older field keys.");
        }

        HashSet<int> numbers = [];
        HashSet<string> names = new(StringComparer.Ordinal);
        FieldKeyInfo[] fields = new FieldKeyInfo[count + 1];
        for (int i = 0; i < fields.Length; i++)
        {
            FieldKey key = i == 0 ? active : older[i - 1];
            if (key is null || key.Number <= 0 || !SecretSource.IsName(key.Name)
                || !numbers.Add(key.Number) || !names.Add(key.Name))
            {
                throw new InvalidDataException("Give each field key a distinct positive number and a distinct secret name.");
            }

            fields[i] = new FieldKeyInfo(key.Number, key.Name, i == 0);
        }

        return fields;
    }

    private static SecretNeed[] Needs(FieldKeyInfo[] fields) =>
        Array.ConvertAll(fields, key => new SecretNeed(key.Name, Place));

    public override string ToString() => Secret.Removed;

    private sealed class Snapshot(SecretStore store, FieldKeyInfo[] fields)
    {
        private int references = 1;

        public SecretStore Store { get; } = store;
        public IReadOnlyList<FieldKeyInfo> Fields { get; } = Array.AsReadOnly(fields);
        public FieldCipher Cipher { get; } = new(fields[0].Number, store.Ask(fields[0].Name, Place),
            [.. fields.Skip(1).Select(key => new FieldReadKey(key.Number, store.Ask(key.Name, Place)))]);

        public void Retain() => Interlocked.Increment(ref references);

        public void Release()
        {
            if (Interlocked.Decrement(ref references) == 0)
            {
                Cipher.Clear();
            }
        }
    }
}
