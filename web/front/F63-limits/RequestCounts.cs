namespace AgniWeb.Front;

internal sealed class RequestCounts(int most, int own, int shared, TimeProvider time)
{
    private const int StepSeconds = 5;
    private const int Steps = (60 / StepSeconds) + 1;

    private readonly Lock gate = new();
    private readonly Dictionary<Visitor, Count> counts = [];
    private readonly Count?[] sharedCounts = new Count?[shared];
    private readonly long begin = time.GetTimestamp();
    private long cleaned;

    public int Counters
    {
        get
        {
            lock (gate)
            {
                return counts.Count + sharedCounts.Count(static count => count is not null);
            }
        }
    }

    public int? Take(Visitor visitor)
    {
        double now = time.GetElapsedTime(begin).TotalSeconds;
        long step = (long)(now / StepSeconds);
        lock (gate)
        {
            Clean(step);
            Count count = Find(visitor);
            count.MoveTo(step);
            if (count.Total < most)
            {
                count.Add();
                return null;
            }

            return Math.Max(1, (int)Math.Ceiling((count.FreeAt * StepSeconds) - now));
        }
    }

    private Count Find(Visitor visitor)
    {
        if (counts.TryGetValue(visitor, out Count? count))
        {
            return count;
        }

        if (counts.Count < own)
        {
            return counts[visitor] = new Count();
        }

        return sharedCounts[(uint)visitor.GetHashCode() % (uint)shared] ??= new Count();
    }

    private void Clean(long step)
    {
        if (step == cleaned)
        {
            return;
        }

        cleaned = step;
        foreach ((Visitor visitor, Count count) in counts)
        {
            if (count.IsOver(step))
            {
                counts.Remove(visitor);
            }
        }

        for (int i = 0; i < sharedCounts.Length; i++)
        {
            if (sharedCounts[i]?.IsOver(step) == true)
            {
                sharedCounts[i] = null;
            }
        }
    }

    private sealed class Count
    {
        private readonly int[] steps = new int[Steps];
        private long last;

        public int Total { get; private set; }

        public long FreeAt
        {
            get
            {
                long step = last - Steps + 1;
                while (step < last && (step < 0 || steps[step % Steps] == 0))
                {
                    step++;
                }

                return step + Steps;
            }
        }

        public bool IsOver(long step) => step - last >= Steps;

        public void Add()
        {
            steps[last % Steps]++;
            Total++;
        }

        public void MoveTo(long step)
        {
            if (IsOver(step))
            {
                Array.Clear(steps);
                Total = 0;
                last = step;
            }

            while (last < step)
            {
                last++;
                Total -= steps[last % Steps];
                steps[last % Steps] = 0;
            }
        }
    }
}
