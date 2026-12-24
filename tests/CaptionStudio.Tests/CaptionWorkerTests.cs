using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Workers;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Loopback tests for <see cref="CaptionWorker"/>. Engines and windows are
/// fakes; the only real I/O is an in-process TCP connection.
/// </summary>
public sealed class CaptionWorkerTests
{
    private const string WorkerId = "worker-1";
    private const int ProcessId = 4242;
    private const string Token = "one-time-token";
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan WindowTimeout = TimeSpan.FromMilliseconds(200);
    private static readonly DateTime ObservedAt = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

    private static TaskCompletionSource<T> Tcs<T>() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static TaskCompletionSource Signal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static CaptionWorker NewWorker(
        FakeEngine engine,
        FakeWindowSource windows,
        TimeProvider? time = null,
        TimeSpan? pollInterval = null,
        TimeSpan? windowTimeout = null,
        FakeWindowControl? windowControl = null) =>
        new(
            WorkerId,
            engine,
            windows,
            time ?? TimeProvider.System,
            pollInterval ?? PollInterval,
            windowTimeout ?? WindowTimeout,
            windowControl ?? new FakeWindowControl());

    private static async Task<RunningWorker> StartWorkerAsync(
        FakeEngine engine,
        FakeWindowSource windows,
        TimeProvider? time = null,
        TimeSpan? pollInterval = null,
        TimeSpan? windowTimeout = null,
        FakeWindowControl? windowControl = null)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var cancellation = new CancellationTokenSource();
        CaptionWorker worker = NewWorker(engine, windows, time, pollInterval, windowTimeout, windowControl);
        Task<TcpClient> acceptTask = listener.AcceptTcpClientAsync();
        Task<int> runTask = worker.RunAsync(
            ((IPEndPoint)listener.LocalEndpoint).Port,
            Token,
            cancellation.Token);

        TcpClient client;
        try
        {
            client = await acceptTask.WaitAsync(WaitTimeout);
        }
        catch
        {
            listener.Stop();
            cancellation.Cancel();
            cancellation.Dispose();
            throw;
        }

        listener.Stop();
        var running = new RunningWorker(listener, cancellation, new TestConnection(client), runTask);
        try
        {
            WorkerMessage hello = await running.ReadMessageAsync();
            Assert.Equal("hello", hello.Kind);
            Assert.Equal(Token, hello.Token);
            return running;
        }
        catch
        {
            await running.DisposeAsync();
            throw;
        }
    }

    [Fact]
    public async Task RunAsync_ConnectionFailure_DoesNotStartEngine()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var engine = new FakeEngine();
        var windows = new FakeWindowSource();
        CaptionWorker worker = NewWorker(engine, windows);

        int result = await worker.RunAsync(port, Token, CancellationToken.None).WaitAsync(WaitTimeout);

        Assert.Equal(1, result);
        Assert.Equal(0, engine.StartCount);
        Assert.Equal(0, engine.StopCount);
        Assert.Empty(windows.RequestedProcessIds);
    }

    [Fact]
    public async Task RunAsync_StartFailure_SendsMessageAndStopsOnce()
    {
        var engine = new FakeEngine
        {
            StartException = new InvalidOperationException("cannot start Live Captions"),
        };
        var windows = new FakeWindowSource();
        await using RunningWorker running = await StartWorkerAsync(engine, windows);

        WorkerMessage error = await running.ReadMessageAsync();

        Assert.Equal("error", error.Kind);
        Assert.Equal("cannot start Live Captions", error.Text);
        Assert.Equal(1, await running.Result);
        Assert.Equal(1, engine.StartCount);
        Assert.Equal(1, engine.StopCount);
        Assert.Equal(0, windows.SearchCount);
        Assert.Null(await running.ReadLineAsync());
    }

    [Fact]
    public async Task RunAsync_WindowTimeout_SendsExactErrorAndSearchesOnlyProcess()
    {
        var engine = new FakeEngine();
        var windows = new FakeWindowSource();
        await using RunningWorker running = await StartWorkerAsync(
            engine, windows, pollInterval: TimeSpan.FromMilliseconds(10), windowTimeout: TimeSpan.FromMilliseconds(80));

        WorkerMessage error = await running.ReadMessageAsync();

        Assert.Equal("error", error.Kind);
        Assert.Equal("Live Captions did not open its window in time.", error.Text);
        Assert.Equal(1, await running.Result);
        Assert.Equal(1, engine.StopCount);
        Assert.NotEmpty(windows.RequestedProcessIds);
        Assert.All(windows.RequestedProcessIds, id => Assert.Equal(ProcessId, id));
        Assert.Null(await running.ReadLineAsync());
    }

    [Fact]
    public async Task RunAsync_WindowSearchException_IsRetriedUntilWindowFound()
    {
        var engine = new FakeEngine();
        var window = new FakeWindow("caption after opening");
        var windows = new FakeWindowSource
        {
            OnFind = count =>
            {
                if (count == 1)
                {
                    throw new InvalidOperationException("window is opening");
                }

                return window;
            },
        };
        await using RunningWorker running = await StartWorkerAsync(
            engine, windows, pollInterval: TimeSpan.FromMilliseconds(10), windowTimeout: TimeSpan.FromSeconds(1));

        WorkerMessage ready = await running.ReadMessageAsync();
        await windows.SecondSearch.WaitAsync(WaitTimeout);
        WorkerMessage caption = await running.ReadMessageAsync();

        Assert.Equal("ready", ready.Kind);
        Assert.Equal("caption", caption.Kind);
        Assert.Equal("caption after opening", caption.Text);

        await running.SendAsync(new WorkerMessage("stop"));
        Assert.Equal(0, await running.Result);
    }

    [Fact]
    public async Task RunAsync_WindowSearchAlwaysThrows_SendsWindowTimeout()
    {
        var engine = new FakeEngine();
        var windows = new FakeWindowSource
        {
            OnFind = _ => throw new InvalidOperationException($"failed {Token}"),
        };
        await using RunningWorker running = await StartWorkerAsync(
            engine, windows, pollInterval: TimeSpan.FromMilliseconds(10), windowTimeout: TimeSpan.FromMilliseconds(200));

        await windows.SecondSearch.WaitAsync(WaitTimeout);
        WorkerMessage error = await running.ReadMessageAsync();

        Assert.Equal("error", error.Kind);
        Assert.Equal("Live Captions did not open its window in time.", error.Text);
        Assert.Equal(1, await running.Result);
        Assert.Equal(1, engine.StopCount);
        Assert.All(windows.RequestedProcessIds, id => Assert.Equal(ProcessId, id));
        Assert.Null(await running.ReadLineAsync());
    }

    [Fact]
    public async Task RunAsync_ForwardsSnapshotsInOrderWithUtcTime()
    {
        var engine = new FakeEngine();
        var window = new FakeWindow("first caption", "second caption");
        var windows = new FakeWindowSource { Window = window };
        var time = new FakeTimeProvider();
        await using RunningWorker running = await StartWorkerAsync(engine, windows, time);

        WorkerMessage ready = await running.ReadMessageAsync();
        WorkerMessage first = await running.ReadMessageAsync();
        WorkerMessage second = await running.ReadMessageAsync();

        Assert.Equal("ready", ready.Kind);
        Assert.Equal("caption", first.Kind);
        Assert.Equal("first caption", first.Text);
        Assert.Equal(ObservedAt, first.TimeUtc);
        Assert.Equal("caption", second.Kind);
        Assert.Equal("second caption", second.Text);
        Assert.Equal(ObservedAt, second.TimeUtc);
        Assert.All(windows.RequestedProcessIds, id => Assert.Equal(ProcessId, id));

        await running.SendAsync(new WorkerMessage("stop"));
        Assert.Equal(0, await running.Result);
        Assert.Equal(1, engine.StopCount);
    }

    [Fact]
    public async Task RunAsync_StopDuringWindowWait_ReturnsZeroAndStopsEngine()
    {
        var engine = new FakeEngine();
        var windows = new FakeWindowSource();
        await using RunningWorker running = await StartWorkerAsync(
            engine, windows, windowTimeout: TimeSpan.FromSeconds(10));
        await windows.FirstSearch.WaitAsync(WaitTimeout);

        await running.SendAsync(new WorkerMessage("stop"));

        Assert.Equal(0, await running.Result);
        Assert.Equal(1, engine.StopCount);
        Assert.Null(await running.ReadLineAsync());
        Assert.All(windows.RequestedProcessIds, id => Assert.Equal(ProcessId, id));
    }

    [Fact]
    public async Task RunAsync_ConnectionCloseDuringWindowWait_ReturnsZeroAndStopsEngine()
    {
        var engine = new FakeEngine();
        var windows = new FakeWindowSource();
        await using RunningWorker running = await StartWorkerAsync(
            engine, windows, windowTimeout: TimeSpan.FromSeconds(10));
        await windows.FirstSearch.WaitAsync(WaitTimeout);

        running.CloseConnection();

        Assert.Equal(0, await running.Result);
        Assert.Equal(1, engine.StopCount);
    }

    [Fact]
    public async Task RunAsync_CancellationDuringWindowWait_ReturnsZeroAndStopsEngine()
    {
        var engine = new FakeEngine();
        var windows = new FakeWindowSource();
        await using RunningWorker running = await StartWorkerAsync(
            engine, windows, windowTimeout: TimeSpan.FromSeconds(10));
        await windows.FirstSearch.WaitAsync(WaitTimeout);

        running.Cancel();

        Assert.Equal(0, await running.Result);
        Assert.Equal(1, engine.StopCount);
    }

    [Fact]
    public async Task RunAsync_EngineExitDuringWindowWait_SendsClosedError()
    {
        var engine = new FakeEngine();
        var windows = new FakeWindowSource();
        await using RunningWorker running = await StartWorkerAsync(
            engine, windows, windowTimeout: TimeSpan.FromSeconds(10));
        await windows.FirstSearch.WaitAsync(WaitTimeout);

        engine.Exit();

        WorkerMessage error = await running.ReadMessageAsync();
        Assert.Equal("error", error.Kind);
        Assert.Equal("Live Captions was closed.", error.Text);
        Assert.Equal(1, await running.Result);
        Assert.Equal(1, engine.StopCount);
    }

    [Fact]
    public async Task RunAsync_PollsEngineAndWindowUntilEngineExit()
    {
        var engine = new FakeEngine();
        var windows = new FakeWindowSource();
        await using RunningWorker running = await StartWorkerAsync(
            engine, windows, pollInterval: TimeSpan.FromMilliseconds(10), windowTimeout: TimeSpan.FromSeconds(10));

        await engine.SecondHasExitedRead.WaitAsync(WaitTimeout);
        await windows.SecondSearch.WaitAsync(WaitTimeout);
        engine.Exit();

        WorkerMessage error = await running.ReadMessageAsync();
        Assert.Equal("error", error.Kind);
        Assert.Equal("Live Captions was closed.", error.Text);
        Assert.Equal(1, await running.Result);
        Assert.Equal(1, engine.StopCount);
        Assert.All(windows.RequestedProcessIds, id => Assert.Equal(ProcessId, id));
    }

    [Fact]
    public async Task RunAsync_EngineExitCheckFailure_SendsGenericError()
    {
        var engine = new FakeEngine
        {
            HasExitedException = new InvalidOperationException($"failed {Token}"),
        };
        var windows = new FakeWindowSource();
        await using RunningWorker running = await StartWorkerAsync(engine, windows);

        WorkerMessage error = await running.ReadMessageAsync();

        Assert.Equal("error", error.Kind);
        Assert.Equal("The caption worker failed.", error.Text);
        Assert.DoesNotContain(Token, error.Text ?? string.Empty);
        Assert.Equal(1, await running.Result);
        Assert.Equal(1, engine.StopCount);
    }

    [Fact]
    public async Task RunAsync_StartNonInvalidFailure_SendsGenericErrorAndStopsOnce()
    {
        var engine = new FakeEngine
        {
            StartException = new ApplicationException($"failed {Token}"),
        };
        var windows = new FakeWindowSource();
        await using RunningWorker running = await StartWorkerAsync(engine, windows);

        WorkerMessage error = await running.ReadMessageAsync();

        Assert.Equal("error", error.Kind);
        Assert.Equal("The caption worker failed.", error.Text);
        Assert.DoesNotContain(Token, error.Text ?? string.Empty);
        Assert.Equal(1, await running.Result);
        Assert.Equal(1, engine.StartCount);
        Assert.Equal(1, engine.StopCount);
        Assert.Equal(0, windows.SearchCount);
    }

    [Fact]
    public async Task RunAsync_GenericFailure_SendsSafeExactError()
    {
        var engine = new FakeEngine
        {
            HasExitedException = new InvalidOperationException($"failed {Token} and secret caption"),
        };
        var windows = new FakeWindowSource();
        await using RunningWorker running = await StartWorkerAsync(engine, windows);

        WorkerMessage error = await running.ReadMessageAsync();

        Assert.Equal("error", error.Kind);
        string errorText = error.Text ?? string.Empty;
        Assert.Equal("The caption worker failed.", errorText);
        Assert.DoesNotContain(Token, errorText);
        Assert.DoesNotContain("secret caption", errorText);
        Assert.Equal(1, await running.Result);
        Assert.Equal(1, engine.StopCount);
    }

    [Fact]
    public async Task RunAsync_StartFailure_DoesNotExposeToken()
    {
        var engine = new FakeEngine
        {
            StartException = new InvalidOperationException($"cannot start {Token}"),
        };
        var windows = new FakeWindowSource();
        await using RunningWorker running = await StartWorkerAsync(engine, windows);

        WorkerMessage error = await running.ReadMessageAsync();

        Assert.Equal("error", error.Kind);
        Assert.Equal("cannot start [redacted]", error.Text);
        Assert.Equal(1, await running.Result);
        Assert.Equal(1, engine.StopCount);
    }

    [Fact]
    public async Task RunAsync_EngineExitAfterCaption_SendsClosedError()
    {
        var engine = new FakeEngine();
        var window = new FakeWindow("first caption");
        var windows = new FakeWindowSource { Window = window };
        await using RunningWorker running = await StartWorkerAsync(engine, windows);

        Assert.Equal("ready", (await running.ReadMessageAsync()).Kind);
        Assert.Equal("first caption", (await running.ReadMessageAsync()).Text);
        engine.Exit();

        WorkerMessage error = await running.ReadMessageAsync();
        Assert.Equal("error", error.Kind);
        Assert.Equal("Live Captions was closed.", error.Text);
        Assert.Equal(1, await running.Result);
        Assert.Equal(1, engine.StopCount);
    }

    [Fact]
    public async Task RunAsync_ConnectionCloseAfterReady_ReturnsZeroAndStopsEngine()
    {
        var engine = new FakeEngine();
        var window = new FakeWindow("caption");
        var windows = new FakeWindowSource { Window = window };
        await using RunningWorker running = await StartWorkerAsync(engine, windows);

        Assert.Equal("ready", (await running.ReadMessageAsync()).Kind);
        await window.FirstRead.WaitAsync(WaitTimeout);
        running.CloseConnection();

        Assert.Equal(0, await running.Result);
        Assert.Equal(1, engine.StopCount);
    }

    [Fact]
    public async Task RunAsync_CancellationAfterReady_ReturnsZeroAndStopsEngine()
    {
        var engine = new FakeEngine();
        var window = new FakeWindow("caption");
        var windows = new FakeWindowSource { Window = window };
        await using RunningWorker running = await StartWorkerAsync(engine, windows);

        Assert.Equal("ready", (await running.ReadMessageAsync()).Kind);
        await window.FirstRead.WaitAsync(WaitTimeout);
        running.Cancel();

        Assert.Equal(0, await running.Result);
        Assert.Equal(1, engine.StopCount);
    }

    [Fact]
    public async Task RunAsync_CleanupStopsSourceBeforeEngineAndClosesLast()
    {
        var engine = new FakeEngine();
        var window = new BlockingWindow();
        var windows = new FakeWindowSource { Window = window };
        await using RunningWorker running = await StartWorkerAsync(
            engine, windows, windowTimeout: TimeSpan.FromSeconds(10));

        Assert.Equal("ready", (await running.ReadMessageAsync()).Kind);
        await window.ReadStarted.WaitAsync(WaitTimeout);
        Task connectionEnded = ReadToEndAsync(running);
        bool readCompletedAtEngineStop = false;
        bool connectionOpenAtEngineStop = false;
        engine.OnStop = () =>
        {
            readCompletedAtEngineStop = window.ReadCompleted;
            connectionOpenAtEngineStop = !connectionEnded.IsCompleted;
        };

        try
        {
            await running.SendAsync(new WorkerMessage("stop"));
            window.ReleaseRead();

            Assert.Equal(0, await running.Result);
            await connectionEnded.WaitAsync(WaitTimeout);
        }
        finally
        {
            window.ReleaseRead();
        }

        Assert.True(readCompletedAtEngineStop);
        Assert.True(connectionOpenAtEngineStop);
        Assert.Equal(1, engine.StopCount);
    }

    [Fact]
    public async Task RunAsync_ThrowingEngineStopStillClosesConnection()
    {
        var engine = new FakeEngine
        {
            StopException = new InvalidOperationException("stop failed"),
        };
        var window = new FakeWindow("");
        var windows = new FakeWindowSource { Window = window };
        await using RunningWorker running = await StartWorkerAsync(engine, windows);

        Assert.Equal("ready", (await running.ReadMessageAsync()).Kind);
        await window.FirstRead.WaitAsync(WaitTimeout);
        await running.SendAsync(new WorkerMessage("stop"));

        Assert.Equal(0, await running.Result);
        Assert.Equal(1, engine.StopCount);
        Assert.Null(await running.ReadLineAsync());
    }

    [Fact]
    public async Task RunAsync_RealWorkerCaptionSource_StartsForwardsAndStops()
    {
        var engine = new FakeEngine();
        var window = new FakeWindow("integration caption");
        var windows = new FakeWindowSource { Window = window };
        var time = new FakeTimeProvider();
        var observed = Tcs<CaptionSnapshot>();
        Task<int>? run = null;
        var source = new WorkerCaptionSource(
            WorkerId,
            (launch, cancellationToken) =>
            {
                CaptionWorker worker = NewWorker(engine, windows, time);
                run = worker.RunAsync(launch.Port, launch.Token, cancellationToken);
                return run;
            },
            TimeSpan.FromSeconds(2),
            TimeSpan.FromSeconds(1));
        source.SnapshotObserved += (_, snapshot) => observed.TrySetResult(snapshot);

        try
        {
            await source.StartAsync().WaitAsync(WaitTimeout);
            CaptionSnapshot snapshot = await observed.Task.WaitAsync(WaitTimeout);

            Assert.Equal(WorkerId, snapshot.WorkerId);
            Assert.Equal("integration caption", snapshot.Text);
            Assert.Equal(ObservedAt, snapshot.ObservedAtUtc);

            await source.StopAsync().WaitAsync(WaitTimeout);
            Assert.Equal(0, await run!.WaitAsync(WaitTimeout));
            Assert.Equal(1, engine.StartCount);
            Assert.Equal(1, engine.StopCount);
        }
        finally
        {
            await source.DisposeAsync();
        }
    }

    [Fact]
    public async Task RunAsync_HideBeforeWindowFound_WaitsAndUsesStartedProcessId()
    {
        var engine = new FakeEngine();
        var windows = new FakeWindowSource();
        var control = new FakeWindowControl();
        await using RunningWorker running = await StartWorkerAsync(
            engine,
            windows,
            windowTimeout: TimeSpan.FromSeconds(10),
            windowControl: control);

        await running.SendAsync(new WorkerMessage("hide"));
        await windows.FirstSearch.WaitAsync(WaitTimeout);
        Assert.Equal(0, control.CallCount);

        windows.Window = new FakeWindow("caption");
        await control.WaitForCallCountAsync(1);
        Assert.Equal((ProcessId, true), control.Calls[0]);

        await running.SendAsync(new WorkerMessage("show"));
        await control.WaitForCallCountAsync(2);
        Assert.Equal((ProcessId, false), control.Calls[1]);

        await running.SendAsync(new WorkerMessage("stop"));
        Assert.Equal(0, await running.Result);
        Assert.Equal(2, control.CallCount);
        Assert.All(windows.RequestedProcessIds, id => Assert.Equal(ProcessId, id));
    }

    [Fact]
    public async Task RunAsync_NewestVisibilityWishSupersedesBlockedCall()
    {
        var engine = new FakeEngine();
        var windows = new FakeWindowSource { Window = new FakeWindow("caption") };
        var time = new FakeTimeProvider();
        var control = new FakeWindowControl();
        var firstCallStarted = Signal();
        var releaseFirstCall = Signal();
        control.OnSetHidden = (_, hidden) =>
        {
            if (hidden)
            {
                firstCallStarted.TrySetResult();
                releaseFirstCall.Task.GetAwaiter().GetResult();
                return false;
            }

            return true;
        };

        await using RunningWorker running = await StartWorkerAsync(
            engine,
            windows,
            time: time,
            windowTimeout: TimeSpan.FromSeconds(10),
            windowControl: control);
        Assert.Equal("ready", (await running.ReadMessageAsync()).Kind);

        try
        {
            await running.SendAsync(new WorkerMessage("hide"));
            await control.WaitForCallCountAsync(1);
            await firstCallStarted.Task.WaitAsync(WaitTimeout);
            await running.SendAsync(new WorkerMessage("show"));
            releaseFirstCall.TrySetResult();

            await control.WaitForCallCountAsync(2);
            await control.WaitForCompletedCallCountAsync(2);
            Assert.Equal(2, control.CallCount);
            Assert.Equal((ProcessId, true), control.Calls[0]);
            Assert.Equal((ProcessId, false), control.Calls[1]);
            Assert.Equal(1, control.MaxActiveCalls);
        }
        finally
        {
            releaseFirstCall.TrySetResult();
        }

        await running.SendAsync(new WorkerMessage("stop"));
        Assert.Equal(0, await running.Result);
    }

    [Fact]
    public async Task RunAsync_FailedVisibilityChange_RetriesAtMostTwentyTimes()
    {
        var engine = new FakeEngine();
        var windows = new FakeWindowSource { Window = new FakeWindow("caption") };
        var time = new FakeTimeProvider();
        var control = new FakeWindowControl { OnSetHidden = (_, _) => false };
        await using RunningWorker running = await StartWorkerAsync(
            engine,
            windows,
            time: time,
            windowTimeout: TimeSpan.FromSeconds(10),
            windowControl: control);
        Assert.Equal("ready", (await running.ReadMessageAsync()).Kind);

        await running.SendAsync(new WorkerMessage("hide"));
        await control.WaitForCompletedCallCountAsync(1);
        for (int retry = 1; retry <= 20; retry++)
        {
            await time.WaitForTimerCountAsync(retry);
            time.Advance(PollInterval);
            await control.WaitForCompletedCallCountAsync(retry + 1);
        }

        Assert.Equal(21, control.CallCount);
        Assert.All(control.Calls, call => Assert.True(call.Hidden));

        // A newer wish both ends the retry sequence and provides a barrier for
        // the final failed call without relying on a wall-clock delay.
        await running.SendAsync(new WorkerMessage("show"));
        await control.WaitForCompletedCallCountAsync(22);
        Assert.Equal((ProcessId, false), control.Calls[^1]);
        await running.SendAsync(new WorkerMessage("stop"));
        Assert.Equal(0, await running.Result);
    }

    [Fact]
    public async Task RunAsync_CleanupRestoresHiddenWindowBeforeEngineStop()
    {
        var engine = new FakeEngine();
        var windows = new FakeWindowSource { Window = new FakeWindow("caption") };
        var control = new FakeWindowControl();
        int callsAtStop = -1;
        bool? hiddenAtStop = null;
        engine.OnStop = () =>
        {
            callsAtStop = control.CallCount;
            hiddenAtStop = control.Calls[^1].Hidden;
        };
        await using RunningWorker running = await StartWorkerAsync(
            engine,
            windows,
            windowTimeout: TimeSpan.FromSeconds(10),
            windowControl: control);
        Assert.Equal("ready", (await running.ReadMessageAsync()).Kind);

        await running.SendAsync(new WorkerMessage("hide"));
        await control.WaitForCompletedCallCountAsync(1);
        await running.SendAsync(new WorkerMessage("stop"));

        Assert.Equal(0, await running.Result);
        Assert.Equal(1, engine.StopCount);
        Assert.Equal(2, callsAtStop);
        Assert.False(hiddenAtStop);
        Assert.Equal((ProcessId, true), control.Calls[0]);
        Assert.Equal((ProcessId, false), control.Calls[1]);
    }

    [Fact]
    public async Task RunAsync_CleanupTimeout_StopsEngineWhileRestoreIsBlocked()
    {
        var engine = new FakeEngine();
        var windows = new FakeWindowSource { Window = new FakeWindow("caption") };
        var time = new FakeTimeProvider();
        var control = new FakeWindowControl();
        var restoreStarted = Signal();
        var releaseRestore = Signal();
        control.OnSetHidden = (_, hidden) =>
        {
            if (!hidden)
            {
                restoreStarted.TrySetResult();
                releaseRestore.Task.GetAwaiter().GetResult();
            }

            return true;
        };
        int activeAtStop = -1;
        engine.OnStop = () => activeAtStop = control.ActiveCalls;
        await using RunningWorker running = await StartWorkerAsync(
            engine,
            windows,
            time: time,
            windowTimeout: TimeSpan.FromSeconds(10),
            windowControl: control);
        Assert.Equal("ready", (await running.ReadMessageAsync()).Kind);

        try
        {
            await running.SendAsync(new WorkerMessage("hide"));
            await control.WaitForCompletedCallCountAsync(1);
            await running.SendAsync(new WorkerMessage("stop"));
            await control.WaitForCallCountAsync(2);
            await restoreStarted.Task.WaitAsync(WaitTimeout);
            await time.WaitForTimerCountAsync(1);
            Assert.Equal(0, engine.StopCount);

            time.Advance(TimeSpan.FromSeconds(2));
            Assert.Equal(0, await running.Result);
            Assert.Equal(1, engine.StopCount);
            Assert.Equal(1, activeAtStop);
            Assert.Equal(2, control.CallCount);
        }
        finally
        {
            releaseRestore.TrySetResult();
        }

        await control.WaitForCompletedCallCountAsync(2);
    }

    [Fact]
    public async Task RunAsync_CleanupWithoutHiddenWish_DoesNotWaitForInflightShow()
    {
        var engine = new FakeEngine();
        var windows = new FakeWindowSource { Window = new FakeWindow("caption") };
        var time = new FakeTimeProvider();
        var control = new FakeWindowControl();
        var showStarted = Signal();
        var releaseShow = Signal();
        control.OnSetHidden = (_, hidden) =>
        {
            if (!hidden)
            {
                showStarted.TrySetResult();
                releaseShow.Task.GetAwaiter().GetResult();
            }

            return true;
        };
        await using RunningWorker running = await StartWorkerAsync(
            engine,
            windows,
            time: time,
            windowTimeout: TimeSpan.FromSeconds(10),
            windowControl: control);
        Assert.Equal("ready", (await running.ReadMessageAsync()).Kind);

        try
        {
            await running.SendAsync(new WorkerMessage("show"));
            await showStarted.Task.WaitAsync(WaitTimeout);
            await running.SendAsync(new WorkerMessage("stop"));

            Assert.Equal(0, await running.Result);
            Assert.Equal(1, engine.StopCount);
        }
        finally
        {
            releaseShow.TrySetResult();
        }

        await control.WaitForCompletedCallCountAsync(1);
    }

    [Fact]
    public async Task RunAsync_VisibilityControlException_DoesNotPreventCleanup()
    {
        var engine = new FakeEngine();
        var windows = new FakeWindowSource { Window = new FakeWindow("caption") };
        var time = new FakeTimeProvider();
        var control = new FakeWindowControl
        {
            OnSetHidden = (_, _) => throw new InvalidOperationException("visibility failed"),
        };
        await using RunningWorker running = await StartWorkerAsync(
            engine,
            windows,
            time: time,
            windowTimeout: TimeSpan.FromSeconds(10),
            windowControl: control);
        Assert.Equal("ready", (await running.ReadMessageAsync()).Kind);

        await running.SendAsync(new WorkerMessage("hide"));
        await control.WaitForCallCountAsync(1);
        await running.SendAsync(new WorkerMessage("stop"));

        Assert.Equal(0, await running.Result);
        Assert.Equal(1, engine.StopCount);
        Assert.Equal(2, control.CallCount);
    }

    private static async Task ReadToEndAsync(RunningWorker running)
    {
        while (await running.ReadLineAsync() is not null)
        {
            // Discard captions while waiting for the worker to close its side.
        }
    }

    /// <summary>Owns one worker run and its accepted app-side socket.</summary>
    private sealed class RunningWorker : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cancellation;
        private readonly TestConnection _connection;
        private readonly Task<int> _run;

        public RunningWorker(
            TcpListener listener,
            CancellationTokenSource cancellation,
            TestConnection connection,
            Task<int> run)
        {
            _listener = listener;
            _cancellation = cancellation;
            _connection = connection;
            _run = run;
        }

        public Task<int> Result => _run.WaitAsync(WaitTimeout);

        public async Task<WorkerMessage> ReadMessageAsync()
        {
            string? line = await _connection.ReadLineAsync();
            Assert.NotNull(line);
            WorkerMessage? message = WorkerMessage.Parse(line);
            Assert.NotNull(message);
            return message;
        }

        public Task SendAsync(WorkerMessage message) => _connection.SendAsync(message);

        public Task<string?> ReadLineAsync() => _connection.ReadLineAsync();

        public void CloseConnection() => _connection.Close();

        public void Cancel() => _cancellation.Cancel();

        public async ValueTask DisposeAsync()
        {
            try
            {
                _cancellation.Cancel();
            }
            catch
            {
                // The run may already have disposed its linked cancellation.
            }

            _connection.Close();
            _listener.Stop();
            try
            {
                await _run.WaitAsync(WaitTimeout);
            }
            catch
            {
                // A failed assertion must not leave a socket or worker behind.
            }

            _connection.Close();
            _cancellation.Dispose();
        }
    }

    /// <summary>One accepted app-side connection with newline-delimited JSON.</summary>
    private sealed class TestConnection : IDisposable
    {
        private readonly TcpClient _client;
        private readonly NetworkStream _stream;
        private readonly StreamReader _reader;
        private int _closed;

        public TestConnection(TcpClient client)
        {
            _client = client;
            _stream = client.GetStream();
            _reader = new StreamReader(
                _stream,
                new UTF8Encoding(false, true),
                bufferSize: 1024,
                leaveOpen: true);
        }

        public async Task SendAsync(WorkerMessage message)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(message.ToJsonLine());
            await _stream.WriteAsync(bytes.AsMemory()).AsTask().WaitAsync(WaitTimeout);
        }

        public async Task<string?> ReadLineAsync()
        {
            try
            {
                return await _reader.ReadLineAsync().WaitAsync(WaitTimeout);
            }
            catch (IOException)
            {
                return null;
            }
            catch (SocketException)
            {
                return null;
            }
            catch (ObjectDisposedException)
            {
                return null;
            }
        }

        public void Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0)
            {
                return;
            }

            try
            {
                _reader.Dispose();
            }
            catch
            {
                // Best-effort test cleanup.
            }

            try
            {
                _client.Dispose();
            }
            catch
            {
                // Best-effort test cleanup.
            }
        }

        public void Dispose() => Close();
    }

    /// <summary>Fake engine with controllable start, exit, and stop behavior.</summary>
    private sealed class FakeEngine : ICaptionEngine
    {
        private readonly TaskCompletionSource _secondHasExitedRead = Signal();
        private int _startCount;
        private int _stopCount;
        private int _hasExitedReadCount;
        private volatile bool _hasExited;
        private readonly TaskCompletionSource _startStarted = Signal();
        private TaskCompletionSource? _startRelease;

        public Exception? StartException { get; set; }

        public Exception? StopException { get; set; }

        public Exception? HasExitedException { get; set; }

        public Action? OnStop { get; set; }

        public int StartCount => Volatile.Read(ref _startCount);

        public int StopCount => Volatile.Read(ref _stopCount);

        public int HasExitedReadCount => Volatile.Read(ref _hasExitedReadCount);

        public Task SecondHasExitedRead => _secondHasExitedRead.Task;

        public Task StartStarted => _startStarted.Task;

        public void HoldStart() => _startRelease = Signal();

        public void ReleaseStart() => _startRelease?.TrySetResult();

        public bool HasExited
        {
            get
            {
                int count = Interlocked.Increment(ref _hasExitedReadCount);
                if (count >= 2)
                {
                    _secondHasExitedRead.TrySetResult();
                }

                if (HasExitedException is { } exception)
                {
                    throw exception;
                }

                return _hasExited;
            }
        }

        public int Start()
        {
            Interlocked.Increment(ref _startCount);
            _startStarted.TrySetResult();
            TaskCompletionSource? startRelease = _startRelease;
            if (startRelease is not null)
            {
                startRelease.Task.GetAwaiter().GetResult();
            }

            if (StartException is { } exception)
            {
                throw exception;
            }

            return ProcessId;
        }

        public void Stop()
        {
            Interlocked.Increment(ref _stopCount);
            OnStop?.Invoke();
            if (StopException is { } exception)
            {
                throw exception;
            }
        }

        public void Exit() => _hasExited = true;
    }

    /// <summary>Fake window source which records every process id searched.</summary>
    private sealed class FakeWindowSource : IUiaWindowSource
    {
        private readonly object _sync = new();
        private readonly List<int?> _requestedProcessIds = [];
        private readonly TaskCompletionSource _firstSearch = Signal();
        private readonly TaskCompletionSource _secondSearch = Signal();
        private readonly TaskCompletionSource _thirdSearch = Signal();
        private int _searchCount;

        public ICaptionWindow? Window { get; set; }

        public Func<int, ICaptionWindow?>? OnFind { get; set; }

        public int SearchCount => Volatile.Read(ref _searchCount);

        public Task FirstSearch => _firstSearch.Task;

        public Task SecondSearch => _secondSearch.Task;

        public Task ThirdSearch => _thirdSearch.Task;

        public int?[] RequestedProcessIds
        {
            get
            {
                lock (_sync)
                {
                    return _requestedProcessIds.ToArray();
                }
            }
        }

        public ICaptionWindow? FindCaptionWindow(int? processId)
        {
            int count;
            lock (_sync)
            {
                _requestedProcessIds.Add(processId);
                count = ++_searchCount;
            }

            switch (count)
            {
                case 1:
                    _firstSearch.TrySetResult();
                    break;
                case 2:
                    _secondSearch.TrySetResult();
                    break;
                case 3:
                    _thirdSearch.TrySetResult();
                    break;
            }

            return OnFind is null ? Window : OnFind(count);
        }
    }

    /// <summary>A fake window returning a sequence of visible caption texts.</summary>
    private sealed class FakeWindow : ICaptionWindow
    {
        private readonly string[] _texts;
        private readonly TaskCompletionSource _firstRead = Signal();
        private readonly TaskCompletionSource _secondRead = Signal();
        private int _readCount;

        public FakeWindow(params string[] texts) => _texts = texts.Length == 0 ? [""] : texts;

        public int ReadCount => Volatile.Read(ref _readCount);

        public Task FirstRead => _firstRead.Task;

        public Task SecondRead => _secondRead.Task;

        public CaptionReadResult ReadCaption()
        {
            int count = Interlocked.Increment(ref _readCount);
            if (count == 1)
            {
                _firstRead.TrySetResult();
            }
            else if (count == 2)
            {
                _secondRead.TrySetResult();
            }

            string text = _texts[Math.Min(count - 1, _texts.Length - 1)];
            return new CaptionReadResult(CaptionReadStatus.Text, text);
        }
    }

    /// <summary>A window whose first read can be held while cleanup is tested.</summary>
    private sealed class BlockingWindow : ICaptionWindow
    {
        private readonly TaskCompletionSource _readStarted = Signal();
        private readonly TaskCompletionSource _releaseRead = Signal();
        private volatile bool _readCompleted;

        public Task ReadStarted => _readStarted.Task;

        public bool ReadCompleted => _readCompleted;

        public CaptionReadResult ReadCaption()
        {
            _readStarted.TrySetResult();
            try
            {
                _releaseRead.Task.GetAwaiter().GetResult();
                return new CaptionReadResult(CaptionReadStatus.Text, "blocked caption");
            }
            finally
            {
                _readCompleted = true;
            }
        }

        public void ReleaseRead() => _releaseRead.TrySetResult();
    }

    /// <summary>Records visibility calls and can hold or fail them deterministically.</summary>
    private sealed class FakeWindowControl : IEngineWindowControl
    {
        private readonly object _sync = new();
        private readonly List<(int ProcessId, bool Hidden)> _calls = [];
        private TaskCompletionSource _callChanged = Signal();
        private int _activeCalls;
        private int _maxActiveCalls;
        private int _completedCalls;

        public Func<int, bool, bool>? OnSetHidden { get; set; }

        public int CallCount
        {
            get
            {
                lock (_sync)
                {
                    return _calls.Count;
                }
            }
        }

        public int ActiveCalls
        {
            get
            {
                lock (_sync)
                {
                    return _activeCalls;
                }
            }
        }

        public int MaxActiveCalls
        {
            get
            {
                lock (_sync)
                {
                    return _maxActiveCalls;
                }
            }
        }

        public int CompletedCallCount
        {
            get
            {
                lock (_sync)
                {
                    return _completedCalls;
                }
            }
        }

        public (int ProcessId, bool Hidden)[] Calls
        {
            get
            {
                lock (_sync)
                {
                    return _calls.ToArray();
                }
            }
        }

        public bool SetHidden(int processId, bool hidden)
        {
            Func<int, bool, bool>? handler;
            lock (_sync)
            {
                _calls.Add((processId, hidden));
                _activeCalls++;
                _maxActiveCalls = Math.Max(_maxActiveCalls, _activeCalls);
                TaskCompletionSource changed = _callChanged;
                _callChanged = Signal();
                changed.TrySetResult();
                handler = OnSetHidden;
            }

            try
            {
                return handler is null ? true : handler(processId, hidden);
            }
            finally
            {
                lock (_sync)
                {
                    _activeCalls--;
                    _completedCalls++;
                    TaskCompletionSource changed = _callChanged;
                    _callChanged = Signal();
                    changed.TrySetResult();
                }
            }
        }

        public Task WaitForCallCountAsync(int count) => WaitForAsync(() =>
        {
            lock (_sync)
            {
                return _calls.Count >= count;
            }
        });

        public Task WaitForCompletedCallCountAsync(int count) => WaitForAsync(() =>
        {
            lock (_sync)
            {
                return _completedCalls >= count;
            }
        });

        private async Task WaitForAsync(Func<bool> condition)
        {
            while (true)
            {
                Task changed;
                lock (_sync)
                {
                    if (condition())
                    {
                        return;
                    }

                    changed = _callChanged.Task;
                }

                await changed.WaitAsync(WaitTimeout);
            }
        }
    }

    /// <summary>A clock whose UTC value and timers are controlled by the test.</summary>
    private sealed class FakeTimeProvider : TimeProvider
    {
        private readonly object _sync = new();
        private readonly List<FakeTimer> _timers = [];
        private TaskCompletionSource _changed = Signal();
        private DateTimeOffset _utcNow = new(ObservedAt);
        private int _timerCount;

        public override DateTimeOffset GetUtcNow()
        {
            lock (_sync)
            {
                return _utcNow;
            }
        }

        public override ITimer CreateTimer(
            TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            FakeTimer timer = new(this, callback, state);
            lock (_sync)
            {
                timer.Change(dueTime, period);
                _timers.Add(timer);
                _timerCount++;
                SignalLocked();
            }

            return timer;
        }

        public void Advance(TimeSpan amount)
        {
            DateTimeOffset now;
            FakeTimer[] timers;
            lock (_sync)
            {
                _utcNow = _utcNow.Add(amount);
                now = _utcNow;
                timers = _timers.ToArray();
            }

            foreach (FakeTimer timer in timers)
            {
                if (timer.IsDue(now))
                {
                    timer.Fire(now);
                }
            }

            NotifyChanged();
        }

        public Task WaitForTimerCountAsync(int count) => WaitForAsync(() =>
        {
            lock (_sync)
            {
                return _timerCount >= count;
            }
        });

        public Task WaitForActiveTimerCountAsync(int count) => WaitForAsync(() =>
        {
            lock (_sync)
            {
                int active = 0;
                foreach (FakeTimer timer in _timers)
                {
                    if (!timer.IsDisposed)
                    {
                        active++;
                    }
                }

                return active <= count;
            }
        });

        private async Task WaitForAsync(Func<bool> condition)
        {
            while (true)
            {
                Task changed;
                lock (_sync)
                {
                    if (condition())
                    {
                        return;
                    }

                    changed = _changed.Task;
                }

                await changed.WaitAsync(WaitTimeout);
            }
        }

        private void NotifyChanged()
        {
            lock (_sync)
            {
                SignalLocked();
            }
        }

        private void SignalLocked()
        {
            TaskCompletionSource changed = _changed;
            _changed = Signal();
            changed.TrySetResult();
        }

        private sealed class FakeTimer : ITimer
        {
            private readonly FakeTimeProvider _time;
            private readonly TimerCallback _callback;
            private readonly object? _state;
            private readonly object _sync = new();
            private DateTimeOffset _due = DateTimeOffset.MaxValue;
            private TimeSpan _period = Timeout.InfiniteTimeSpan;
            private bool _disposed;

            public FakeTimer(FakeTimeProvider time, TimerCallback callback, object? state)
            {
                _time = time;
                _callback = callback;
                _state = state;
            }

            public bool IsDisposed
            {
                get
                {
                    lock (_sync)
                    {
                        return _disposed;
                    }
                }
            }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                if (dueTime < TimeSpan.Zero && dueTime != Timeout.InfiniteTimeSpan ||
                    period < TimeSpan.Zero && period != Timeout.InfiniteTimeSpan)
                {
                    throw new ArgumentOutOfRangeException();
                }

                DateTimeOffset now = _time.GetUtcNow();
                bool fireNow;
                lock (_sync)
                {
                    if (_disposed)
                    {
                        return false;
                    }

                    _due = dueTime == Timeout.InfiniteTimeSpan ? DateTimeOffset.MaxValue : now + dueTime;
                    _period = period;
                    fireNow = _due <= now;
                }

                _time.NotifyChanged();
                if (fireNow)
                {
                    ThreadPool.QueueUserWorkItem(_ => Fire(now));
                }

                return true;
            }

            public bool IsDue(DateTimeOffset now)
            {
                lock (_sync)
                {
                    return !_disposed && _due <= now;
                }
            }

            public void Fire(DateTimeOffset now)
            {
                lock (_sync)
                {
                    if (_disposed || _due > now)
                    {
                        return;
                    }

                    if (_period == Timeout.InfiniteTimeSpan)
                    {
                        _disposed = true;
                    }
                    else
                    {
                        _due = now + _period;
                    }
                }

                _time.NotifyChanged();
                _callback(_state);
            }

            public void Dispose()
            {
                lock (_sync)
                {
                    if (_disposed)
                    {
                        return;
                    }

                    _disposed = true;
                }

                _time.NotifyChanged();
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
