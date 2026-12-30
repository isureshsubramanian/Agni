using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using AgniWatch;
using Microsoft.AspNetCore.Http;

namespace AgniWeb.Front;

internal sealed class CopyPool(StartOrder order, IEventLog log) : IAsyncDisposable
{
    private const string FolderPrefix = "agniweb-door-";
    private const int WaitingForEachCopy = 4;
    public const string TooLarge = "the data is too large for a copy of the program";
    private const int MostContent = Frame.Most - 1024;
    private const int FewUnknown = 4;
    private const int FirstPauseMilliseconds = 100;
    private const int LongestPauseMilliseconds = 2000;

    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LongestStart = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ShortLife = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan OwnEnd = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ForcedEnd = TimeSpan.FromSeconds(10);

    private readonly StartGuard guard = new();
    private readonly CancellationTokenSource stop = new();
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<Task> work = [];
    private readonly ConcurrentDictionary<Copy, bool> running = new();
    private long answers;
    private WaitingLine line = new(0);
    private PrivateFolder? folder;
    private Door? door;
    private int disposed;

    public Task Ready => ready.Task;

    public Task GaveUp => guard.GaveUp;

    public string Place { get; private set; } = "";

    public long Answers => Interlocked.Read(ref answers);

    public int Free => line.Free;

    public int Waiting => line.Waiting;

    public int MostWaiting => line.MostWaiting;

    public long Memory => running.Keys.Sum(static copy => copy.Memory());

    public async Task OpenAsync(int copies, CancellationToken cancellationToken)
    {
        folder = PrivateFolder.Create(FolderPrefix);
        folder.RemoveLeftOver(FolderPrefix);
        Place = Path.Combine(folder.Place, "door");
        line = new WaitingLine(copies * WaitingForEachCopy);
        door = new Door(log, copies + FewUnknown);
        await door.OpenAsync(Place, cancellationToken).ConfigureAwait(false);
        Add(door.AcceptAsync(stop.Token));
        for (int i = 0; i < copies; i++)
        {
            Add(Task.Run(() => KeepAsync(door, stop.Token), CancellationToken.None));
        }
    }

    public async Task<Reply?> AskAsync(Question question, Func<bool> mayAsk, CancellationToken cancellationToken)
    {
        byte[] content = JsonSerializer.SerializeToUtf8Bytes(question, WireJson.Default.Question);
        if (content.Length > MostContent)
        {
            throw new BadHttpRequestException(TooLarge, StatusCodes.Status413PayloadTooLarge);
        }

        Copy copy = await TakeReadyAsync(cancellationToken).ConfigureAwait(false);
        string? wrong = "its connection failed";
        try
        {
            if (!mayAsk())
            {
                wrong = null;
                throw new LogUnusableException();
            }

            Reply reply = await copy.AskAsync(content, cancellationToken).ConfigureAwait(false);
            wrong = null;
            guard.CountAnswer();
            Interlocked.Increment(ref answers);
            return reply;
        }
        catch (Exception problem) when (problem is IOException or ObjectDisposedException)
        {
            return null;
        }
        catch (Exception problem) when (problem is InvalidDataException or JsonException)
        {
            wrong = "its answer was not clear";
            return null;
        }
        catch (OperationCanceledException)
        {
            wrong = "the visitor left or the time was over";
            throw;
        }
        finally
        {
            Return(copy, wrong);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 1)
        {
            return;
        }

        await stop.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(work).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        door?.Dispose();
        folder?.Dispose();
        stop.Dispose();
    }

    private void Add(Task task)
    {
        work.Add(task);
        _ = task.ContinueWith(Report, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
    }

    private void Report(Task task)
    {
        if (disposed == 0)
        {
            log.Write(new Happening(Events.ProgramFailed) { Detail = $"the copies cannot be looked after: {task.Exception?.InnerException?.GetType().Name}" });
            guard.GiveUp();
        }
    }

    private void Return(Copy copy, string? wrong)
    {
        if (wrong is null)
        {
            line.Give(copy);
            return;
        }

        copy.End(wrong);
    }

    private async Task<Copy> TakeReadyAsync(CancellationToken cancellationToken)
    {
        long begin = Stopwatch.GetTimestamp();
        bool again = false;
        while (true)
        {
            TimeSpan left = LongestWait - Stopwatch.GetElapsedTime(begin);
            Copy copy = await line.TakeAsync(again, left > TimeSpan.Zero ? left : TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
            if (copy.IsReady())
            {
                return copy;
            }

            copy.End("it closed its connection or spoke without a question");
            again = true;
        }
    }

    private async Task KeepAsync(Door at, CancellationToken cancellationToken)
    {
        int withoutAnswer = 0;
        while (!cancellationToken.IsCancellationRequested && !GaveUp.IsCompleted)
        {
            bool answered = await RunCopyAsync(at, cancellationToken).ConfigureAwait(false);
            withoutAnswer = answered ? 0 : withoutAnswer + 1;
            await Task.Delay(PauseAfter(withoutAnswer), cancellationToken).ConfigureAwait(false);
        }
    }

    private static int PauseAfter(int withoutAnswer) =>
        withoutAnswer == 0 ? 0 : Math.Min(LongestPauseMilliseconds, FirstPauseMilliseconds << Math.Min(withoutAnswer - 1, 10));

    private async Task<bool> RunCopyAsync(Door at, CancellationToken cancellationToken)
    {
        using Copy copy = new();
        long begin = Stopwatch.GetTimestamp();
        at.Expect(copy);
        try
        {
            copy.Start(order, Place);
            running[copy] = true;
            await FollowAsync(copy, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception problem) when (problem is Win32Exception or IOException or InvalidOperationException)
        {
            log.Write(new Happening(Events.CopyEnded) { Detail = "it could not be started" });
            guard.CountBadStart();
            return false;
        }
        finally
        {
            running.TryRemove(copy, out _);
            at.Forget(copy);
            line.Remove(copy);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        log.Write(new Happening(Events.CopyEnded) { Detail = copy.Tell() });
        if (!copy.WasAsked && (!copy.Connected.IsCompleted || Stopwatch.GetElapsedTime(begin) < ShortLife))
        {
            guard.CountBadStart();
        }

        return copy.HasAnswered;
    }

    private async Task FollowAsync(Copy copy, CancellationToken cancellationToken)
    {
        Task end = copy.WaitForEndAsync(CancellationToken.None);
        try
        {
            await Task.WhenAny(end, copy.Connected).WaitAsync(LongestStart, cancellationToken).ConfigureAwait(false);
            if (copy.Connected.IsCompleted)
            {
                ready.TrySetResult();
                line.Give(copy);
            }

            await Task.WhenAny(end, copy.Ended).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            copy.End("it did not connect in time");
        }
        catch (OperationCanceledException)
        {
            copy.CloseConnection();
            await end.WaitAsync(OwnEnd, CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        if (!end.IsCompleted)
        {
            copy.End("the website stops");
            await end.WaitAsync(ForcedEnd, CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}
