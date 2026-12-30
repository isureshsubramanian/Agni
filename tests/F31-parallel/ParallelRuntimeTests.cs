using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using Agni.Runtime;
using Agni.TestRunner;
using Agni.Tests.Foundation;
using Agni.Tests.Foundation.Probes;

namespace Agni.Tests.Parallel;

internal static class ParallelRuntimeTests
{
    private static readonly ConstructorInfo LocationConstructor =
        typeof(SourceLocation).GetConstructor([typeof(string), typeof(int), typeof(int)])!;

    private static readonly MethodInfo StopMethod =
        typeof(ProgramStop).GetMethod(nameof(ProgramStop.Stop), [typeof(StopKind), typeof(SourceLocation), typeof(string)])!;

    [Test(Smoke = true)]
    private static Task Started_work_runs_and_first_stop_wins(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("local measurements keep the parent and omit program text", Measurements),
                ("sync work runs concurrently and returns results", Sync_work_runs_concurrently_and_returns_results),
                ("async work runs concurrently and unwraps tasks", Async_work_runs_concurrently_and_unwraps_tasks),
                ("first stop across threads prints once and blocks later callers", First_stop_across_threads_prints_once_and_blocks_later_callers),
                ("finished items are let go while the function runs", Finished_items_are_let_go),
                ("redirected stop keeps its per-call test behaviour", Redirected_stop_keeps_its_per_call_test_behaviour),
            ],
            cancellationToken);

    private static async Task Measurements(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using (var faulty = new MeterListener())
        {
            faulty.InstrumentPublished = static (instrument, listener) =>
            {
                if (instrument.Name == "agni.background.work.count")
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            bool called = false;
            faulty.SetMeasurementEventCallback<long>((_, _, _, _) =>
            {
                called = true;
                throw new InvalidOperationException("test observer failed");
            });
            faulty.Start();
            Check.Equal(7, await AgniParallel.Start(() => 7).ConfigureAwait(false));
            Check.True(called, "local observers cannot change a completed operation");
        }

        using var probe = new OperationProbe("Agni.Runtime");
        TextWriter previous = Console.Out;
        using var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        try
        {
            Console.SetOut(output);
            await AgniParallel.Start(() => ProgramOutput.Print("private value")).ConfigureAwait(false);
        }
        finally
        {
            Console.SetOut(previous);
        }

        Check.Equal("private value\n", output.ToString());
        var traces = probe.Traces.ToArray();
        Check.Equal(2, traces.Length);
        Check.Equal(traces[1].SpanId, traces[0].ParentSpanId);
        var parent = Activity.Current;
        Check.Equal(42, await AgniParallel.StartAsync(async () =>
        {
            await Task.Yield();
            return 42;
        }).ConfigureAwait(false));
        Check.True(ReferenceEquals(parent, Activity.Current), "the task leaves the caller's trace intact");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Func<Task>[] cancellations =
        [
            () => Task.FromCanceled(cancelled.Token),
            () => throw new OperationCanceledException(cancelled.Token),
        ];
        foreach (Func<Task> work in cancellations)
        {
            Task stopped = AgniParallel.StartAsync(work);
            try
            {
                await stopped.ConfigureAwait(false);
                Check.Fail("Expected cancellation.");
            }
            catch (OperationCanceledException exception)
            {
                Check.True(stopped.IsCanceled, "the task was cancelled");
                Check.Equal(cancelled.Token, exception.CancellationToken);
            }
        }

        var failure = new InvalidOperationException("private failure");
        try
        {
            await AgniParallel.Start<int>(() => throw failure).ConfigureAwait(false);
            Check.Fail("Expected failure.");
        }
        catch (InvalidOperationException error)
        {
            Check.True(ReferenceEquals(failure, error), "the original error is preserved");
        }

        probe.Expect(("console.write", "completed"), ("background.work", "completed"),
            ("background.work", "completed"), ("background.work", "cancelled"), ("background.work", "cancelled"),
            ("background.work", "failed"));
    }

    private static async Task Sync_work_runs_concurrently_and_returns_results(CancellationToken cancellationToken)
    {
        ExpectThrows<ArgumentNullException>(static () => _ = AgniParallel.Start<long>(null!));
        ExpectThrows<ArgumentNullException>(static () => _ = AgniParallel.Start((Action)null!));

        using var together = new Barrier(3);
        int sideEffect = 0;

        Task<long> left = AgniParallel.Start<long>(() =>
        {
            together.SignalAndWait(cancellationToken);
            return 19L;
        });
        Task<long> right = AgniParallel.Start<long>(() =>
        {
            together.SignalAndWait(cancellationToken);
            return 23L;
        });
        Task action = AgniParallel.Start(() =>
        {
            together.SignalAndWait(cancellationToken);
            Interlocked.Exchange(ref sideEffect, 7);
        });

        await Task.WhenAll(left, right, action).WaitAsync(cancellationToken).ConfigureAwait(false);
        Check.Equal(42L, await left.ConfigureAwait(false) + await right.ConfigureAwait(false), "combined sync results");
        Check.Equal(7, Volatile.Read(ref sideEffect), "void sync task completed");
    }

    private static async Task Async_work_runs_concurrently_and_unwraps_tasks(CancellationToken cancellationToken)
    {
        ExpectThrows<ArgumentNullException>(static () => _ = AgniParallel.StartAsync<string>(null!));
        ExpectThrows<ArgumentNullException>(static () => _ = AgniParallel.StartAsync((Func<Task>)null!));

        var firstReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int completedVoid = 0;

        Task<string> computed = AgniParallel.StartAsync<string>(async () =>
        {
            firstReady.SetResult();
            await secondReady.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return "parallel-ok";
        });
        Task sideWork = AgniParallel.StartAsync(async () =>
        {
            secondReady.SetResult();
            await firstReady.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            Interlocked.Exchange(ref completedVoid, 1);
        });

        await Task.WhenAll(computed, sideWork).WaitAsync(cancellationToken).ConfigureAwait(false);
        Check.Equal("parallel-ok", await computed.ConfigureAwait(false), "unwrapped async result");
        Check.Equal(1, Volatile.Read(ref completedVoid), "unwrapped async void task");
    }

    private static async Task First_stop_across_threads_prints_once_and_blocks_later_callers(CancellationToken cancellationToken)
    {
        ProcessResult deterministic = await RunEmittedAsync("first-stop-deterministic", EmitDeterministicFirstStop, cancellationToken).ConfigureAwait(false);
        Check.Equal(ProgramStop.ExitCode, deterministic.ExitCode, "deterministic stop exit code");
        Check.Equal(string.Empty, deterministic.Output, "blocked loser never returned");
        Check.Equal(
            "Agni stopped the program: assert failed in x > 0 at first.agni:3:7\n",
            deterministic.Error.Replace("\r\n", "\n", StringComparison.Ordinal),
            "only the first caller printed");

        ProcessResult race = await RunEmittedAsync("first-stop-race", EmitConcurrentStopRace, cancellationToken).ConfigureAwait(false);
        Check.Equal(ProgramStop.ExitCode, race.ExitCode, "race stop exit code");
        Check.Equal(string.Empty, race.Output, "no racing caller returned");
        string[] errorLines = race.Error.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        Check.Equal(1, errorLines.Length, "strictly one stop line printed across racing threads: " + race.Error);
        Check.Contains(ProgramStop.Prefix, errorLines[0]);
    }

    private static async Task Finished_items_are_let_go(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var guard = new AgniGuard();
        var slow = new TaskCompletionSource();
        AgniGuard.Started(slow.Task, guard);
        WeakReference[] results = [.. Enumerable.Range(0, 1000).Select(_ => StartFinished(guard))];
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        int held = results.Count(static result => result.IsAlive);
        Check.True(held < 100, held + " of 1000 finished results are still held");

        AgniGuard.Failed(new FormatException("late"), guard);
        Task settled = guard.Settle();
        Check.True(!settled.IsCompleted, "the item that still runs is waited for");
        slow.SetResult();
        FormatException? passed = null;
        try
        {
            await settled.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (FormatException error)
        {
            passed = error;
        }

        Check.Equal("late", passed?.Message, "the failure goes up");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference StartFinished(AgniGuard guard)
    {
        var result = new byte[100];
        AgniGuard.Started(Task.FromResult(result), guard);
        return new WeakReference(result);
    }

    private static async Task Redirected_stop_keeps_its_per_call_test_behaviour(CancellationToken cancellationToken)
    {
        var captured = new List<(string Message, int Code)>();
        using (ProgramStop.Redirected(
            message =>
            {
                lock (captured)
                {
                    captured.Add((message, ProgramStop.ExitCode));
                }
            },
            static code => throw new RedirectExitSignal(code)))
        {
            RedirectExitSignal first = ExpectThrows<RedirectExitSignal>(
                static () => ProgramStop.Stop(StopKind.DivisionByZero, new SourceLocation("a.agni", 1, 2), "4 / 0"));
            RedirectExitSignal second = ExpectThrows<RedirectExitSignal>(
                static () => ProgramStop.Stop(StopKind.AbsentValue, new SourceLocation("b.agni", 3, 4), string.Empty));

            Check.Equal(ProgramStop.ExitCode, first.Code, "first redirected exit code");
            Check.Equal(ProgramStop.ExitCode, second.Code, "second redirected exit code");

            Task<int> background = AgniParallel.Start<int>(() =>
            {
                RedirectExitSignal signal = ExpectThrows<RedirectExitSignal>(
                    static () => ProgramStop.Stop(StopKind.Overflow, new SourceLocation("c.agni", 5, 6), "1 + 2"));
                return signal.Code;
            });

            Check.Equal(ProgramStop.ExitCode, await background.WaitAsync(cancellationToken).ConfigureAwait(false), "redirect flowed to started task");
        }

        Check.Equal(3, captured.Count, "all three redirected stops ran without blocking");
    }

    private static MethodBuilder EmitDeterministicFirstStop(ModuleBuilder module)
    {
        ConstructorInfo eventCtor = typeof(ManualResetEventSlim).GetConstructor([typeof(bool)])!;
        MethodInfo eventSet = typeof(ManualResetEventSlim).GetMethod(nameof(ManualResetEventSlim.Set))!;
        MethodInfo eventWait = typeof(ManualResetEventSlim).GetMethod(nameof(ManualResetEventSlim.Wait), Type.EmptyTypes)!;

        TypeBuilder gateWriter = module.DefineType(
            "GateWriter",
            TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.Class,
            typeof(TextWriter));
        FieldBuilder innerField = gateWriter.DefineField("_inner", typeof(TextWriter), FieldAttributes.Private | FieldAttributes.InitOnly);
        FieldBuilder firstWritingField = gateWriter.DefineField("_firstWriting", typeof(ManualResetEventSlim), FieldAttributes.Private | FieldAttributes.InitOnly);
        FieldBuilder secondEnteringField = gateWriter.DefineField("_secondEntering", typeof(ManualResetEventSlim), FieldAttributes.Private | FieldAttributes.InitOnly);

        ConstructorBuilder gateCtor = gateWriter.DefineConstructor(
            MethodAttributes.Public | MethodAttributes.HideBySig,
            CallingConventions.Standard,
            [typeof(TextWriter), typeof(ManualResetEventSlim), typeof(ManualResetEventSlim)]);
        ILGenerator ctorIl = gateCtor.GetILGenerator();
        ctorIl.Emit(OpCodes.Ldarg_0);
        ctorIl.Emit(OpCodes.Call, typeof(TextWriter).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, [ ])!);
        ctorIl.Emit(OpCodes.Ldarg_0);
        ctorIl.Emit(OpCodes.Ldarg_1);
        ctorIl.Emit(OpCodes.Stfld, innerField);
        ctorIl.Emit(OpCodes.Ldarg_0);
        ctorIl.Emit(OpCodes.Ldarg_2);
        ctorIl.Emit(OpCodes.Stfld, firstWritingField);
        ctorIl.Emit(OpCodes.Ldarg_0);
        ctorIl.Emit(OpCodes.Ldarg_3);
        ctorIl.Emit(OpCodes.Stfld, secondEnteringField);
        ctorIl.Emit(OpCodes.Ret);

        MethodBuilder getEncoding = gateWriter.DefineMethod(
            "get_Encoding",
            MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.SpecialName,
            typeof(Encoding),
            Type.EmptyTypes);
        ILGenerator encodingIl = getEncoding.GetILGenerator();
        encodingIl.Emit(OpCodes.Call, typeof(Encoding).GetProperty(nameof(Encoding.UTF8))!.GetGetMethod()!);
        encodingIl.Emit(OpCodes.Ret);

        MethodBuilder writeString = gateWriter.DefineMethod(
            nameof(TextWriter.Write),
            MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig,
            typeof(void),
            [typeof(string)]);
        ILGenerator writeIl = writeString.GetILGenerator();
        writeIl.Emit(OpCodes.Ldarg_0);
        writeIl.Emit(OpCodes.Ldfld, innerField);
        writeIl.Emit(OpCodes.Ldarg_1);
        writeIl.Emit(OpCodes.Callvirt, typeof(TextWriter).GetMethod(nameof(TextWriter.Write), [typeof(string)])!);
        writeIl.Emit(OpCodes.Ldarg_0);
        writeIl.Emit(OpCodes.Ldfld, firstWritingField);
        writeIl.Emit(OpCodes.Callvirt, eventSet);
        writeIl.Emit(OpCodes.Ldarg_0);
        writeIl.Emit(OpCodes.Ldfld, secondEnteringField);
        writeIl.Emit(OpCodes.Callvirt, eventWait);
        writeIl.Emit(OpCodes.Ldc_I4, 50);
        writeIl.Emit(OpCodes.Call, typeof(Thread).GetMethod(nameof(Thread.Sleep), [typeof(int)])!);
        writeIl.Emit(OpCodes.Ret);

        gateWriter.CreateType();

        TypeBuilder program = module.DefineType("Program", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
        FieldBuilder staticFirstWriting = program.DefineField("s_firstWriting", typeof(ManualResetEventSlim), FieldAttributes.Private | FieldAttributes.Static);
        FieldBuilder staticSecondEntering = program.DefineField("s_secondEntering", typeof(ManualResetEventSlim), FieldAttributes.Private | FieldAttributes.Static);

        MethodBuilder firstWorker = program.DefineMethod("FirstWorker", MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig, typeof(void), Type.EmptyTypes);
        ILGenerator workerIl = firstWorker.GetILGenerator();
        EmitStopCall(workerIl, StopKind.AssertFailed, "first.agni", 3, 7, "x > 0");
        workerIl.Emit(OpCodes.Ret);

        MethodBuilder main = program.DefineMethod("Main", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, typeof(void), Type.EmptyTypes);
        ILGenerator mainIl = main.GetILGenerator();
        mainIl.Emit(OpCodes.Call, typeof(ProgramOutput).GetMethod(nameof(ProgramOutput.UseUtf8))!);
        mainIl.Emit(OpCodes.Ldc_I4_0);
        mainIl.Emit(OpCodes.Newobj, eventCtor);
        mainIl.Emit(OpCodes.Stsfld, staticFirstWriting);
        mainIl.Emit(OpCodes.Ldc_I4_0);
        mainIl.Emit(OpCodes.Newobj, eventCtor);
        mainIl.Emit(OpCodes.Stsfld, staticSecondEntering);

        mainIl.Emit(OpCodes.Call, typeof(Console).GetProperty(nameof(Console.Error))!.GetGetMethod()!);
        mainIl.Emit(OpCodes.Ldsfld, staticFirstWriting);
        mainIl.Emit(OpCodes.Ldsfld, staticSecondEntering);
        mainIl.Emit(OpCodes.Newobj, gateCtor);
        mainIl.Emit(OpCodes.Call, typeof(Console).GetMethod(nameof(Console.SetError), [typeof(TextWriter)])!);

        EmitStartAction(mainIl, firstWorker);

        mainIl.Emit(OpCodes.Ldsfld, staticFirstWriting);
        mainIl.Emit(OpCodes.Callvirt, eventWait);
        mainIl.Emit(OpCodes.Ldsfld, staticSecondEntering);
        mainIl.Emit(OpCodes.Callvirt, eventSet);

        EmitStopCall(mainIl, StopKind.Overflow, "second.agni", 8, 2, "1 + 1");
        mainIl.Emit(OpCodes.Ldstr, "second-returned");
        mainIl.Emit(OpCodes.Call, typeof(Console).GetMethod(nameof(Console.WriteLine), [typeof(string)])!);
        mainIl.Emit(OpCodes.Ret);

        program.CreateType();
        return main;
    }

    private static MethodBuilder EmitConcurrentStopRace(ModuleBuilder module)
    {
        const int WorkerCount = 4;
        ConstructorInfo eventCtor = typeof(ManualResetEventSlim).GetConstructor([typeof(bool)])!;
        MethodInfo eventSet = typeof(ManualResetEventSlim).GetMethod(nameof(ManualResetEventSlim.Set))!;
        MethodInfo eventWait = typeof(ManualResetEventSlim).GetMethod(nameof(ManualResetEventSlim.Wait), Type.EmptyTypes)!;

        TypeBuilder program = module.DefineType("Program", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
        FieldBuilder remaining = program.DefineField("s_remaining", typeof(int), FieldAttributes.Private | FieldAttributes.Static);
        FieldBuilder allReady = program.DefineField("s_allReady", typeof(ManualResetEventSlim), FieldAttributes.Private | FieldAttributes.Static);
        FieldBuilder go = program.DefineField("s_go", typeof(ManualResetEventSlim), FieldAttributes.Private | FieldAttributes.Static);

        MethodBuilder racer = program.DefineMethod("Racer", MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig, typeof(void), Type.EmptyTypes);
        ILGenerator racerIl = racer.GetILGenerator();
        Label waitGo = racerIl.DefineLabel();
        racerIl.Emit(OpCodes.Ldsflda, remaining);
        racerIl.Emit(OpCodes.Call, typeof(Interlocked).GetMethod(nameof(Interlocked.Decrement), [typeof(int).MakeByRefType()])!);
        racerIl.Emit(OpCodes.Brtrue, waitGo);
        racerIl.Emit(OpCodes.Ldsfld, allReady);
        racerIl.Emit(OpCodes.Callvirt, eventSet);
        racerIl.MarkLabel(waitGo);
        racerIl.Emit(OpCodes.Ldsfld, go);
        racerIl.Emit(OpCodes.Callvirt, eventWait);
        EmitStopCall(racerIl, StopKind.AssertFailed, "race.agni", 5, 3, "worker");
        racerIl.Emit(OpCodes.Ldstr, "worker-returned");
        racerIl.Emit(OpCodes.Call, typeof(Console).GetMethod(nameof(Console.WriteLine), [typeof(string)])!);
        racerIl.Emit(OpCodes.Ret);

        MethodBuilder main = program.DefineMethod("Main", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, typeof(void), Type.EmptyTypes);
        ILGenerator mainIl = main.GetILGenerator();
        mainIl.Emit(OpCodes.Call, typeof(ProgramOutput).GetMethod(nameof(ProgramOutput.UseUtf8))!);
        mainIl.Emit(OpCodes.Ldc_I4, WorkerCount);
        mainIl.Emit(OpCodes.Stsfld, remaining);
        mainIl.Emit(OpCodes.Ldc_I4_0);
        mainIl.Emit(OpCodes.Newobj, eventCtor);
        mainIl.Emit(OpCodes.Stsfld, allReady);
        mainIl.Emit(OpCodes.Ldc_I4_0);
        mainIl.Emit(OpCodes.Newobj, eventCtor);
        mainIl.Emit(OpCodes.Stsfld, go);

        for (int i = 0; i < WorkerCount; i++)
        {
            EmitStartAction(mainIl, racer);
        }

        mainIl.Emit(OpCodes.Ldsfld, allReady);
        mainIl.Emit(OpCodes.Callvirt, eventWait);
        mainIl.Emit(OpCodes.Ldsfld, go);
        mainIl.Emit(OpCodes.Callvirt, eventSet);

        EmitStopCall(mainIl, StopKind.DivisionByZero, "main.agni", 9, 1, "10 / 0");
        mainIl.Emit(OpCodes.Ldstr, "main-returned");
        mainIl.Emit(OpCodes.Call, typeof(Console).GetMethod(nameof(Console.WriteLine), [typeof(string)])!);
        mainIl.Emit(OpCodes.Ret);

        program.CreateType();
        return main;
    }

    private static void EmitStartAction(ILGenerator il, MethodInfo target)
    {
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Ldftn, target);
        il.Emit(OpCodes.Newobj, typeof(Action).GetConstructor([typeof(object), typeof(IntPtr)])!);
        il.Emit(OpCodes.Call, typeof(AgniParallel).GetMethod(nameof(AgniParallel.Start), [typeof(Action)])!);
        il.Emit(OpCodes.Pop);
    }

    private static void EmitStopCall(ILGenerator il, StopKind kind, string file, int line, int column, string details)
    {
        il.Emit(OpCodes.Ldc_I4, (int)kind);
        il.Emit(OpCodes.Ldstr, file);
        il.Emit(OpCodes.Ldc_I4, line);
        il.Emit(OpCodes.Ldc_I4, column);
        il.Emit(OpCodes.Newobj, LocationConstructor);
        il.Emit(OpCodes.Ldstr, details);
        il.Emit(OpCodes.Call, StopMethod);
    }

    private static async Task<ProcessResult> RunEmittedAsync(
        string name,
        Func<ModuleBuilder, MethodBuilder> emit,
        CancellationToken cancellationToken)
    {
        string folder = Repo.NewTempFolder(name);
        try
        {
            var assembly = new PersistedAssemblyBuilder(new AssemblyName(name), typeof(object).Assembly);
            ModuleBuilder module = assembly.DefineDynamicModule(name);
            MethodBuilder main = emit(module);
            await Emitted.SaveAsync(assembly, main, folder, name, cancellationToken).ConfigureAwait(false);
            File.Copy(typeof(ProgramStop).Assembly.Location, Path.Combine(folder, "Agni.Runtime.dll"));
            return await Emitted.RunAsync(folder, name, environment: null, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static TException ExpectThrows<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException expected)
        {
            return expected;
        }

        throw new CheckFailedException($"expected {typeof(TException).Name} to be thrown");
    }

    private sealed class RedirectExitSignal(int code) : Exception
    {
        public int Code { get; } = code;
    }
}
