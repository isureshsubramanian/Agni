using System.Collections;
using Agni.Runtime;
using Agni.TestRunner;

namespace Agni.Tests.Sequences;

internal static class SequenceRuntimeTests
{
    [Test]
    private static Task Sequence_runtime(CancellationToken cancellationToken) => CaseRows.RunAsync(
    [
        ("two loops restart", static _ =>
        {
            var sequence = new CountingSequence(3, static () => { });
            var first = new List<int>();
            foreach (int item in sequence)
            {
                first.Add(item);
            }

            var second = new List<int>();
            foreach (int item in sequence)
            {
                second.Add(item);
            }

            Check.Equal("0,1,2", string.Join(',', first), "first loop");
            Check.Equal("0,1,2", string.Join(',', second), "second loop");
            return Task.CompletedTask;
        }),
        ("interleaved enumerators have independent state", static _ =>
        {
            var sequence = new CountingSequence(3, static () => { });
            using IEnumerator<int> first = sequence.GetEnumerator();
            using IEnumerator<int> second = sequence.GetEnumerator();
            Check.True(first.MoveNext(), "first enumerator has its first item");
            Check.True(first.MoveNext(), "first enumerator has its second item");
            Check.Equal(1, first.Current, "first enumerator's current item");
            Check.True(second.MoveNext(), "second enumerator has its first item");
            Check.Equal(0, second.Current, "second enumerator's current item");
            Check.True(first.MoveNext(), "first enumerator can continue");
            Check.Equal(2, first.Current, "first enumerator's next item");
            return Task.CompletedTask;
        }),
        ("early exit produces only requested items", static _ =>
        {
            int produced = 0;
            var sequence = new CountingSequence(100, () => produced++);
            using (IEnumerator<int> unused = sequence.GetEnumerator())
            {
                Check.Equal(0, produced, "getting an enumerator produces no items");
            }

            foreach (int item in sequence)
            {
                if (item == 2)
                {
                    break;
                }
            }

            Check.Equal(3, produced, "items produced before the break");
            return Task.CompletedTask;
        }),
        ("ToList starts fresh and consumes the sequence once", static _ =>
        {
            int produced = 0;
            var sequence = new CountingSequence(3, () => produced++);
            using IEnumerator<int> partial = sequence.GetEnumerator();
            Check.True(partial.MoveNext(), "partial enumeration starts");

            AgniList<int> list = sequence.ToList();
            Check.Equal(3L, list.Length, "list length");
            Check.Equal(0, list.ItemAt(0), "first list item");
            Check.Equal(1, list.ItemAt(1), "second list item");
            Check.Equal(2, list.ItemAt(2), "third list item");
            Check.Equal(4, produced, "one partial item and three materialized items");
            return Task.CompletedTask;
        }),
        ("non-generic enumeration also restarts", static _ =>
        {
            IEnumerable sequence = new CountingSequence(2, static () => { });
            for (int pass = 0; pass < 2; pass++)
            {
                var items = new List<int>();
                foreach (int item in sequence)
                {
                    items.Add(item);
                }

                Check.Equal("0,1", string.Join(',', items), "non-generic loop");
            }

            return Task.CompletedTask;
        }),
    ], cancellationToken);

    private sealed class CountingSequence(int limit, Action onItem) : AgniSequence<int>
    {
        private int _next;

        protected override AgniSequence<int> Restart() => new CountingSequence(limit, onItem);

        protected override IEnumerator<int> CreateEnumerator()
        {
            while (_next < limit)
            {
                onItem();
                yield return _next++;
            }
        }
    }
}
