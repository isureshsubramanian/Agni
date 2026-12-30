namespace AgniWeb.Front;

internal sealed class ServicePause
{
    private readonly Lock gate = new();
    private readonly TimeProvider clock;
    private readonly int threshold;
    private readonly TimeSpan delay;
    private object generation = new();
    private bool probing;
    private bool paused;
    private long pausedAt;
    private int failures;

    public ServicePause(TimeProvider clock, int threshold, TimeSpan delay)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(threshold);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(delay, TimeSpan.Zero);
        this.clock = clock;
        this.threshold = threshold;
        this.delay = delay;
    }

    public Lease? TryBegin()
    {
        var now = clock.GetTimestamp();
        lock (gate)
        {
            if (!paused) return new Lease(this, generation);
            if (probing || clock.GetElapsedTime(pausedAt, now) < delay) return null;
            probing = true;
            return new Lease(this, generation);
        }
    }

    private void Complete(Lease lease, Outcome outcome)
    {
        var now = clock.GetTimestamp();
        lock (gate)
        {
            if (!ReferenceEquals(lease.Generation, generation)) return;
            probing = false;

            switch (outcome)
            {
                case Outcome.Success:
                    paused = false;
                    failures = 0;
                    break;
                case Outcome.Failure when paused || ++failures >= threshold:
                    paused = true;
                    pausedAt = now;
                    failures = 0;
                    generation = new object();
                    break;
            }
        }
    }

    private enum Outcome { Success, Failure, Cancelled }

    internal sealed class Lease : IDisposable
    {
        private readonly ServicePause owner;
        private int completed;

        internal Lease(ServicePause owner, object generation)
        {
            this.owner = owner;
            Generation = generation;
        }

        internal object Generation { get; }

        public void Success() => Finish(Outcome.Success);

        public void Failure() => Finish(Outcome.Failure);

        public void Dispose() => Finish(Outcome.Cancelled);

        private void Finish(Outcome outcome)
        {
            if (Interlocked.Exchange(ref completed, 1) == 0) owner.Complete(this, outcome);
        }
    }
}
