using Agni.Runtime;
using Agni.TestRunner;

namespace Agni.Tests.Parallel;

internal static class SharingRuntimeTests
{
    private static readonly SourceLocation Here = new("sharing.agni", 1, 1);

    [Test(Smoke = true)]
    private static Task Deep_share_marks_every_reachable_collection(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("nested lists maps and sets", Nested_lists_maps_and_sets),
                ("shared parts chains and options", Shared_parts_chains_and_options),
                ("cycles through shared parts", Cycles_through_shared_parts),
                ("cycles through collections and parts", Cycles_through_collections_and_parts),
            ],
            cancellationToken);

    [Test]
    private static Task Threads_changing_copies_never_change_the_shared_original(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("eight threads five thousand pushes", Eight_threads_pushing_copies_leave_original_unchanged),
            ],
            cancellationToken);

    private static Task Nested_lists_maps_and_sets(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Check.Equal(42L, DeepShare.Mark(42L), "plain int");
        Check.Equal("tea", DeepShare.Mark("tea"), "plain text");
        Check.True(DeepShare.Mark<string?>(null) is null, "null reference");

        AgniList<long> innerFirst = new AgniList<long>(2).Add(1).Add(2);
        AgniList<long> innerUnderPreshared = new AgniList<long>(1).Add(3);
        AgniList<AgniList<long>> presharedMiddle = new AgniList<AgniList<long>>(1).Add(innerUnderPreshared).Share();
        AgniList<AgniList<AgniList<long>>> nestedLists = new AgniList<AgniList<AgniList<long>>>(2)
            .Add(new AgniList<AgniList<long>>(1).Add(innerFirst))
            .Add(presharedMiddle);

        AgniList<long> mapKeyList = new AgniList<long>(1).Add(7);
        AgniList<long> setPartList = new AgniList<long>(1).Add(9);
        var partInSet = new PartNode([setPartList]);
        var innerSet = new AgniSet<PartNode>(new AgniList<PartNode>(1).Add(partInSet));
        AgniMap<string, AgniSet<PartNode>> innerMap = new AgniMap<string, AgniSet<PartNode>>(1).Add("s", innerSet);
        AgniMap<AgniList<long>, AgniMap<string, AgniSet<PartNode>>> outerMap =
            new AgniMap<AgniList<long>, AgniMap<string, AgniSet<PartNode>>>(1).Add(mapKeyList, innerMap);

        AgniList<object> root = new AgniList<object>(2).Add(nestedLists).Add(outerMap);

        Check.Equal(false, root.IsShared, "root starts unshared");
        Check.Equal(false, innerFirst.IsShared, "innerFirst starts unshared");
        Check.Equal(false, innerUnderPreshared.IsShared, "inner under preshared starts unshared");
        Check.Equal(false, mapKeyList.IsShared, "map key list starts unshared");
        Check.Equal(false, innerMap.IsShared, "inner map starts unshared");
        Check.Equal(false, innerSet.IsShared, "inner set starts unshared");
        Check.Equal(false, setPartList.IsShared, "list inside set item starts unshared");

        AgniList<object> marked = DeepShare.Mark(root);
        Check.True(ReferenceEquals(root, marked), "returns same root");
        Check.Equal(true, root.IsShared, "root marked");
        Check.Equal(true, nestedLists.IsShared, "nestedLists marked");
        Check.Equal(true, nestedLists.Get(0, Here).IsShared, "first middle list marked");
        Check.Equal(true, innerFirst.IsShared, "innerFirst marked");
        Check.Equal(true, innerUnderPreshared.IsShared, "inner under preshared marked");
        Check.Equal(true, outerMap.IsShared, "outerMap marked");
        Check.Equal(true, mapKeyList.IsShared, "mapKeyList marked");
        Check.Equal(true, innerMap.IsShared, "innerMap marked");
        Check.Equal(true, innerSet.IsShared, "innerSet marked");
        Check.Equal(true, setPartList.IsShared, "setPartList marked");
        return Task.CompletedTask;
    }

    private static Task Shared_parts_chains_and_options(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        AgniList<long> leafList = new AgniList<long>(2).Add(10).Add(20);
        AgniMap<string, long> leafMap = new AgniMap<string, long>(1).Add("tea", 4);
        var leafSet = new AgniSet<long>(new AgniList<long>(2).Add(5).Add(6));
        AgniList<long> errList = new AgniList<long>(1).Add(99);
        AgniList<long> pairList = new AgniList<long>(1).Add(77);

        var pair = new PartPair(pairList, new AgniNone<AgniList<long>>());
        var child = new PartNode([
            null,
            new AgniSome<AgniList<long>>(leafList),
            new AgniOk<AgniMap<string, long>, string>(leafMap),
            new AgniErr<long, AgniSet<long>>(leafSet),
            new AgniErr<AgniList<long>>(errList),
            pair,
        ]);
        var parent = new PartNode([child, new EmptyParts()]);

        PartNode returned = DeepShare.Mark(parent);
        Check.True(ReferenceEquals(parent, returned), "returns same part root");
        Check.Equal(true, leafList.IsShared, "list inside Some marked");
        Check.Equal(true, leafMap.IsShared, "map inside Ok marked");
        Check.Equal(true, leafSet.IsShared, "set inside Err marked");
        Check.Equal(true, errList.IsShared, "list inside single-arg Err marked");
        Check.Equal(true, pairList.IsShared, "list inside struct ISharedParts marked");

        AgniList<long> grownList = leafList.Push(30);
        AgniMap<string, long> grownMap = leafMap.Set("cake", 5);
        AgniSet<long> grownSet = leafSet.Add(7);
        Check.True(!ReferenceEquals(leafList, grownList), "shared list copies on push");
        Check.Equal(2L, leafList.Length, "shared list unchanged");
        Check.Equal(3L, grownList.Length, "copied list grew");
        Check.Equal(false, grownList.IsShared, "fresh list copy starts unshared");
        Check.True(!ReferenceEquals(leafMap, grownMap), "shared map copies on set");
        Check.Equal(1L, leafMap.Length, "shared map unchanged");
        Check.Equal(2L, grownMap.Length, "copied map grew");
        Check.Equal(false, grownMap.IsShared, "fresh map copy starts unshared");
        Check.True(!ReferenceEquals(leafSet, grownSet), "shared set copies on add");
        Check.Equal(2L, leafSet.Length, "shared set unchanged");
        Check.Equal(3L, grownSet.Length, "copied set grew");
        Check.Equal(false, grownSet.IsShared, "fresh set copy starts unshared");
        return Task.CompletedTask;
    }

    private static Task Cycles_through_shared_parts(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        AgniList<long> firstList = new AgniList<long>(1).Add(1);
        AgniMap<string, long> secondMap = new AgniMap<string, long>(1).Add("k", 2);
        var selfSet = new AgniSet<long>(new AgniList<long>(1).Add(3));

        var first = new PartNode();
        var second = new PartNode();
        first.Parts = [second, firstList];
        second.Parts = [first, secondMap];

        var selfCycle = new PartNode();
        selfCycle.Parts = [selfCycle, first, selfSet];

        DeepShare.Mark(selfCycle);
        Check.Equal(true, firstList.IsShared, "firstList marked across part cycle");
        Check.Equal(true, secondMap.IsShared, "secondMap marked across part cycle");
        Check.Equal(true, selfSet.IsShared, "selfSet marked across self cycle");
        return Task.CompletedTask;
    }

    private static Task Cycles_through_collections_and_parts(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var cyclicList = new AgniList<object>(3);
        var cyclicMap = new AgniMap<string, object>(2);
        AgniList<long> deepLeaf = new AgniList<long>(1).Add(8);
        var backNode = new PartNode();
        var setOfNodes = new AgniSet<PartNode>(new AgniList<PartNode>(1).Add(backNode));

        backNode.Parts = [cyclicList, cyclicMap, deepLeaf];
        cyclicMap.Add("self", cyclicMap).Add("list", cyclicList);
        cyclicList.Add(cyclicList).Add(cyclicMap).Add(setOfNodes);

        DeepShare.Mark(cyclicList);
        Check.Equal(true, cyclicList.IsShared, "cyclicList marked");
        Check.Equal(true, cyclicMap.IsShared, "cyclicMap marked");
        Check.Equal(true, setOfNodes.IsShared, "setOfNodes marked");
        Check.Equal(true, deepLeaf.IsShared, "deepLeaf marked");
        return Task.CompletedTask;
    }

    private static async Task Eight_threads_pushing_copies_leave_original_unchanged(CancellationToken cancellationToken)
    {
        const int ThreadCount = 8;
        const int PushesPerThread = 5_000;

        AgniList<long> original = new AgniList<long>(3).Add(10).Add(20).Add(30);
        DeepShare.Mark(original);
        Check.Equal(true, original.IsShared, "original marked shared before threads start");

        var results = new AgniList<long>?[ThreadCount];
        var allReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var startGate = new ManualResetEventSlim(false);
        var workers = new Task[ThreadCount];
        int readyCount = 0;

        for (int t = 0; t < ThreadCount; t++)
        {
            int threadId = t;
            workers[threadId] = Task.Factory.StartNew(
                () =>
                {
                    if (Interlocked.Increment(ref readyCount) == ThreadCount)
                    {
                        allReady.TrySetResult();
                    }

                    startGate.Wait(cancellationToken);
                    long baseValue = (threadId + 1L) * 100_000L;
                    AgniList<long> copy = original;
                    for (int i = 0; i < PushesPerThread; i++)
                    {
                        copy = copy.Push(baseValue + i);
                        AgniList<long> directBranch = original.Push(i);
                        if (directBranch.Length != 4 || directBranch.Get(3, Here) != i)
                        {
                            throw new CheckFailedException("direct branch copy was corrupted");
                        }
                    }

                    results[threadId] = copy;
                },
                cancellationToken,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
        }

        await allReady.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        startGate.Set();
        await Task.WhenAll(workers).WaitAsync(cancellationToken).ConfigureAwait(false);

        Check.Equal(true, original.IsShared, "original stays marked shared");
        Check.Equal(3L, original.Length, "original length is unchanged");
        Check.Equal(10L, original.Get(0, Here), "original item 0");
        Check.Equal(20L, original.Get(1, Here), "original item 1");
        Check.Equal(30L, original.Get(2, Here), "original item 2");

        for (int t = 0; t < ThreadCount; t++)
        {
            AgniList<long> copy = results[t] ?? throw new CheckFailedException($"thread {t} produced no list");
            Check.True(!ReferenceEquals(original, copy), $"thread {t} has its own copy");
            Check.Equal(false, copy.IsShared, $"thread {t} copy stays unshared");
            Check.Equal(3L + PushesPerThread, copy.Length, $"thread {t} length");
            Check.Equal(10L, copy.Get(0, Here), $"thread {t} prefix 0");
            Check.Equal(20L, copy.Get(1, Here), $"thread {t} prefix 1");
            Check.Equal(30L, copy.Get(2, Here), $"thread {t} prefix 2");
            long baseValue = (t + 1L) * 100_000L;
            for (int i = 0; i < PushesPerThread; i++)
            {
                if (copy.Get(3 + i, Here) != baseValue + i)
                {
                    Check.Fail($"thread {t} item at {3 + i} expected {baseValue + i} but was {copy.Get(3 + i, Here)}");
                }
            }
        }
    }

    private sealed class PartNode : ISharedParts
    {
        public PartNode(object?[]? parts = null)
        {
            Parts = parts ?? [];
        }

        public object?[] Parts { get; set; }

        public object?[] SharedParts() => Parts;
    }

    private sealed class EmptyParts : ISharedParts
    {
        public object?[] SharedParts() => null!;
    }

    private readonly struct PartPair(object? first, object? second) : ISharedParts
    {
        public object?[] SharedParts() => [first, second];
    }
}
