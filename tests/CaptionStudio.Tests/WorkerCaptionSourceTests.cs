using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Workers;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Loopback protocol tests for <see cref="WorkerCaptionSource"/>. The fake
/// worker is an in-process TcpClient; no real worker or other system service
/// is started.
/// </summary>
public class WorkerCaptionSourceTests
{
    private const string WorkerId = "worker-1";
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(1);
    private static readonly DateTime ObservedAt = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

    private static TaskCompletionSource<T> Tcs<T>() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static TaskCompletionSource Signal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Fact]
    public void WorkerMessage_ParseRoundTripsAndRejectsInvalidLines()
    {
        var original = new WorkerMessage("caption", null, "hello é", ObservedAt);

        WorkerMessage? parsed = WorkerMessage.Parse(original.ToJson());

        Assert.Equal(original, parsed);
        Assert.Equal(original.ToJson() + "\n", original.ToJsonLine());
        Assert.Null(WorkerMessage.Parse("not json"));
        Assert.Null(WorkerMessage.Parse("{}"));
        Assert.Null(WorkerMessage.Parse("{\"Kind\":\"unknown\"}"));
        Assert.Null(WorkerMessage.Parse("{\"Kind\":\"caption\",\"Text\":42}"));
        Assert.Null(WorkerMessage.Parse("{\"Kind\":\"error\",\"Text\":\"\\ud800\"}"));
        Assert.Null(WorkerMessage.Parse("{\"Kind\":\"hello\",\"Token\":null}"));
        Assert.Null(WorkerMessage.Parse(new WorkerMessage(
            "caption", null, new string('x', WorkerMessage.MaxLineBytes), ObservedAt).ToJson()));
        Assert.Null(WorkerMessage.Parse(new WorkerMessage(
            "caption", null, new string('é', WorkerMessage.MaxLineBytes / 2 + 1), ObservedAt).ToJson()));
    }

    [Fact]
    public async Task StartAsync_LaunchesLoopbackWorkerAndRaisesCaption()
    {
        var observed = Tcs<CaptionSnapshot>();
        var worker = new FakeWorker(async (connection, _, _) =>
        {
            await connection.SendAsync(new WorkerMessage("hello", connection.Launch.Token), default);
            await connection.SendAsync(new WorkerMessage("ready"), default);
            await connection.SendAsync(new WorkerMessage("caption", null, "hello world", ObservedAt), default);
            await connection.ReadLineAsync(default); // wait for stop
        });
        WorkerCaptionSource source = worker.CreateSource();
        source.SnapshotObserved += (_, snapshot) => observed.TrySetResult(snapshot);

        try
        {
            await source.StartAsync();

            Assert.NotNull(worker.LastLaunch);
            Assert.InRange(worker.LastLaunch.Port, 1, 65535);
            Assert.Matches("^[0-9a-f]{64}$", worker.LastLaunch.Token);
            CaptionSnapshot snapshot = await observed.Task.WaitAsync(WaitTimeout);
            Assert.Equal(WorkerId, snapshot.WorkerId);
            Assert.Equal("hello world", snapshot.Text);
            Assert.Equal(ObservedAt, snapshot.ObservedAtUtc);

            await source.StopAsync();
            await worker.CompleteAsync();
        }
        finally
        {
            await source.DisposeAsync();
            await worker.DisposeAsync();
        }
    }

    [Fact]
    public async Task StartAsync_LaunchTaskMayOutliveReady()
    {
        Task? launchTask = null;

        async Task RunWorker(WorkerLaunch launch, CancellationToken cancellationToken)
        {
            using FakeConnection connection = await FakeConnection.ConnectAsync(launch, cancellationToken);
            await connection.SendAsync(new WorkerMessage("hello", launch.Token), cancellationToken);
            await connection.SendAsync(new WorkerMessage("ready"), cancellationToken);
            await connection.ReadLineAsync(cancellationToken); // wait for stop
        }

        var source = new WorkerCaptionSource(
            WorkerId,
            (launch, cancellationToken) => launchTask = RunWorker(launch, cancellationToken),
            StartTimeout,
            StopTimeout);

        try
        {
            await source.StartAsync().WaitAsync(WaitTimeout);
            await source.StopAsync();
            await launchTask!.WaitAsync(WaitTimeout);
        }
        finally
        {
            await source.DisposeAsync();
        }
    }

    [Fact]
    public async Task StartAsync_WhenAlreadyStarted_ThrowsWithoutStoppingWorker()
    {
        var worker = new FakeWorker(async (connection, _, ct) =>
        {
            await connection.SendAsync(new WorkerMessage("hello", connection.Launch.Token), ct);
            await connection.SendAsync(new WorkerMessage("ready"), ct);
            await connection.ReadLineAsync(ct); // wait for stop
        });
        WorkerCaptionSource source = worker.CreateSource();

        try
        {
            await source.StartAsync();
            InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => source.StartAsync());

            Assert.Equal(
                "The caption source is already started; stop it before starting it again.",
                exception.Message);
            await source.StopAsync();
            await worker.CompleteAsync();
        }
        finally
        {
            await source.DisposeAsync();
            await worker.DisposeAsync();
        }
    }

    [Fact]
    public async Task StartAsync_WrongOrMissingHello_IsClosedAndListenerKeepsWaiting()
    {
        var worker = new FakeWorker(async (first, _, ct) =>
        {
            WorkerLaunch launch = first.Launch;
            // A connection whose first message is not hello is rejected.
            await first.SendAsync(new WorkerMessage("ready"), ct);
            first.Dispose();

            using (FakeConnection wrongToken = await FakeConnection.ConnectAsync(launch, ct))
            {
                await wrongToken.SendAsync(new WorkerMessage("hello", "wrong-token"), ct);
            }

            using FakeConnection realWorker = await FakeConnection.ConnectAsync(launch, ct);
            await realWorker.SendAsync(new WorkerMessage("hello", launch.Token), ct);
            await realWorker.SendAsync(new WorkerMessage("ready"), ct);
            await realWorker.ReadLineAsync(ct); // wait for stop
        });
        WorkerCaptionSource source = worker.CreateSource();

        try
        {
            await source.StartAsync();
            await source.StopAsync();
            await worker.CompleteAsync();
        }
        finally
        {
            await source.DisposeAsync();
            await worker.DisposeAsync();
        }
    }

    [Fact]
    public async Task StartAsync_SilentCandidate_DoesNotBlockRealWorker()
    {
        var worker = new FakeWorker(async (silent, _, ct) =>
        {
            using FakeConnection realWorker = await FakeConnection.ConnectAsync(silent.Launch, ct);
            await realWorker.SendAsync(new WorkerMessage("hello", silent.Launch.Token), ct);
            await realWorker.SendAsync(new WorkerMessage("ready"), ct);
            await realWorker.ReadLineAsync(ct); // wait for stop
        });
        WorkerCaptionSource source = worker.CreateSource();

        try
        {
            await source.StartAsync().WaitAsync(WaitTimeout);
            await source.StopAsync();
            await worker.CompleteAsync();
        }
        finally
        {
            await source.DisposeAsync();
            await worker.DisposeAsync();
        }
    }

    [Fact]
    public async Task StartAsync_ErrorBeforeReady_ThrowsWorkerText()
    {
        var worker = new FakeWorker(async (connection, _, ct) =>
        {
            await connection.SendAsync(new WorkerMessage("hello", connection.Launch.Token), ct);
            await connection.SendAsync(new WorkerMessage("error", null, "engine failed"), ct);
        });
        WorkerCaptionSource source = worker.CreateSource();

        try
        {
            InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => source.StartAsync());

            Assert.Equal("engine failed", exception.Message);
            Assert.NotNull(worker.LastLaunch);
            Assert.DoesNotContain(worker.LastLaunch.Token, exception.Message);
        }
        finally
        {
            await source.DisposeAsync();
            await worker.DisposeAsync();
        }
    }

    [Fact]
    public async Task StartAsync_NoReadyWithinTimeout_ThrowsAndCloses()
    {
        var worker = new FakeWorker(async (connection, _, ct) =>
        {
            await connection.SendAsync(new WorkerMessage("hello", connection.Launch.Token), ct);
            await connection.ReadLineAsync(ct); // returns when the app closes on timeout
        });
        WorkerCaptionSource source = worker.CreateSource(startTimeout: TimeSpan.FromMilliseconds(100));

        try
        {
            TimeoutException exception = await Assert.ThrowsAsync<TimeoutException>(() => source.StartAsync());

            Assert.Equal("The caption worker did not answer in time.", exception.Message);
        }
        finally
        {
            await source.DisposeAsync();
            await worker.DisposeAsync();
        }
    }

    [Fact]
    public async Task StartAsync_LaunchThrows_ClosesListenerAndDoesNotExposeToken()
    {
        WorkerLaunch? launched = null;
        Func<WorkerLaunch, CancellationToken, Task> launch = (value, _) =>
        {
            launched = value;
            throw new InvalidOperationException($"launch failed: {value.Token}");
        };
        var source = new WorkerCaptionSource(WorkerId, launch, StartTimeout, StopTimeout);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => source.StartAsync());

        Assert.Equal("The caption worker could not be started.", exception.Message);
        Assert.NotNull(launched);
        Assert.DoesNotContain(launched.Token, exception.Message);

        // The listener must have been released by the failed start.
        var listener = new TcpListener(IPAddress.Loopback, launched.Port);
        listener.Start();
        listener.Stop();
        await source.StopAsync();
    }

    [Fact]
    public async Task StartAsync_LaunchThrowsSafeError_PropagatesSafeMessage()
    {
        WorkerLaunch? launched = null;
        var source = new WorkerCaptionSource(
            WorkerId,
            (value, _) =>
            {
                launched = value;
                throw new WorkerLaunchException("The caption helper could not be started.");
            },
            StartTimeout,
            StopTimeout);

        try
        {
            WorkerLaunchException exception = await Assert.ThrowsAsync<WorkerLaunchException>(
                () => source.StartAsync().WaitAsync(WaitTimeout));

            Assert.Equal("The caption helper could not be started.", exception.Message);
            Assert.NotNull(launched);
            Assert.DoesNotContain(launched.Token, exception.Message);
        }
        finally
        {
            await source.DisposeAsync();
        }
    }

    [Fact]
    public async Task StartAsync_LaunchTaskThrowsSafeErrorBeforeReady_PropagatesSafeMessage()
    {
        WorkerLaunch? launched = null;
        var source = new WorkerCaptionSource(
            WorkerId,
            (value, _) =>
            {
                launched = value;
                return Task.FromException(
                    new WorkerLaunchException("The sandbox could not be started."));
            },
            StartTimeout,
            StopTimeout);

        try
        {
            WorkerLaunchException exception = await Assert.ThrowsAsync<WorkerLaunchException>(
                () => source.StartAsync().WaitAsync(WaitTimeout));

            Assert.Equal("The sandbox could not be started.", exception.Message);
            Assert.NotNull(launched);
            Assert.DoesNotContain(launched.Token, exception.Message);
        }
        finally
        {
            await source.DisposeAsync();
        }
    }

    [Fact]
    public async Task StartAsync_LaunchTaskThrowsOtherErrorBeforeReady_HidesDetails()
    {
        WorkerLaunch? launched = null;
        var source = new WorkerCaptionSource(
            WorkerId,
            (value, _) =>
            {
                launched = value;
                return Task.FromException(new InvalidOperationException(
                    $"launch failed: {value.Token} C:\\Fake\\GreenCaptionStudio.exe"));
            },
            StartTimeout,
            StopTimeout);

        try
        {
            InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => source.StartAsync().WaitAsync(WaitTimeout));

            Assert.Equal("The caption worker could not be started.", exception.Message);
            Assert.NotNull(launched);
            Assert.DoesNotContain(launched.Token, exception.Message);
            Assert.DoesNotContain("C:\\Fake\\GreenCaptionStudio.exe", exception.Message);
        }
        finally
        {
            await source.DisposeAsync();
        }
    }

    [Fact]
    public async Task CaptionSubscriberException_DoesNotEndConnection()
    {
        var secondCaption = Tcs<CaptionSnapshot>();
        int subscriberCalls = 0;
        var worker = new FakeWorker(async (connection, _, ct) =>
        {
            await connection.SendAsync(new WorkerMessage("hello", connection.Launch.Token), ct);
            await connection.SendAsync(new WorkerMessage("ready"), ct);
            await connection.SendAsync(new WorkerMessage("caption", null, "one", ObservedAt), ct);
            await connection.SendAsync(new WorkerMessage("caption", null, "two", ObservedAt), ct);
            await connection.ReadLineAsync(ct); // wait for stop
        });
        WorkerCaptionSource source = worker.CreateSource();
        source.SnapshotObserved += (_, _) =>
        {
            Interlocked.Increment(ref subscriberCalls);
            throw new InvalidOperationException("subscriber failed");
        };
        source.SnapshotObserved += (_, snapshot) =>
        {
            if (snapshot.Text == "two")
            {
                secondCaption.TrySetResult(snapshot);
            }
        };

        try
        {
            await source.StartAsync();
            CaptionSnapshot second = await secondCaption.Task.WaitAsync(WaitTimeout);

            Assert.Equal("two", second.Text);
            Assert.Equal(2, subscriberCalls);
            await source.StopAsync();
            await worker.CompleteAsync();
        }
        finally
        {
            await source.DisposeAsync();
            await worker.DisposeAsync();
        }
    }

    [Fact]
    public async Task ErrorAfterReady_RaisesLostOnceWithWorkerText()
    {
        var lost = Tcs<string>();
        int lostCalls = 0;
        var worker = new FakeWorker(async (connection, _, ct) =>
        {
            await connection.SendAsync(new WorkerMessage("hello", connection.Launch.Token), ct);
            await connection.SendAsync(new WorkerMessage("ready"), ct);
            await connection.SendAsync(new WorkerMessage("error", null, "worker exploded"), ct);
        });
        WorkerCaptionSource source = worker.CreateSource();
        source.Lost += (_, text) =>
        {
            Interlocked.Increment(ref lostCalls);
            lost.TrySetResult(text);
        };

        try
        {
            await source.StartAsync();
            Assert.Equal("worker exploded", await lost.Task.WaitAsync(WaitTimeout));
            await source.StopAsync();
            Assert.Equal(1, lostCalls);
        }
        finally
        {
            await source.DisposeAsync();
            await worker.DisposeAsync();
        }
    }

    [Fact]
    public async Task ConnectionEndsWithoutStop_RaisesLostOnceWithGenericText()
    {
        var lost = Tcs<string>();
        int lostCalls = 0;
        var worker = new FakeWorker(async (connection, _, ct) =>
        {
            await connection.SendAsync(new WorkerMessage("hello", connection.Launch.Token), ct);
            await connection.SendAsync(new WorkerMessage("ready"), ct);
            // Returning closes the fake worker connection without stop.
        });
        WorkerCaptionSource source = worker.CreateSource();
        source.Lost += (_, text) =>
        {
            Interlocked.Increment(ref lostCalls);
            lost.TrySetResult(text);
        };

        try
        {
            await source.StartAsync();
            Assert.Equal("The caption worker ended unexpectedly.", await lost.Task.WaitAsync(WaitTimeout));
            await source.StopAsync();
            Assert.Equal(1, lostCalls);
        }
        finally
        {
            await source.DisposeAsync();
            await worker.DisposeAsync();
        }
    }

    [Fact]
    public async Task StopAsync_SendsStopAndSuppressesEventsAfterReturn()
    {
        var stopReceived = Tcs<string?>();
        int snapshots = 0;
        int lost = 0;
        var worker = new FakeWorker(async (connection, _, ct) =>
        {
            await connection.SendAsync(new WorkerMessage("hello", connection.Launch.Token), ct);
            await connection.SendAsync(new WorkerMessage("ready"), ct);
            string? line = await connection.ReadLineAsync(ct);
            stopReceived.TrySetResult(line);
            // This caption arrives after the app requested stop and must not
            // be forwarded after StopAsync returns.
            await connection.SendAsync(new WorkerMessage("caption", null, "too late", ObservedAt), ct);
        });
        WorkerCaptionSource source = worker.CreateSource();
        source.SnapshotObserved += (_, _) => Interlocked.Increment(ref snapshots);
        source.Lost += (_, _) => Interlocked.Increment(ref lost);

        try
        {
            await source.StartAsync();
            Task stopping = source.StopAsync();
            WorkerMessage? stop = WorkerMessage.Parse(
                await stopReceived.Task.WaitAsync(WaitTimeout));

            Assert.Equal("stop", stop?.Kind);
            Assert.Null(stop?.Token);
            await stopping.WaitAsync(WaitTimeout);
            await worker.CompleteAsync();
            Assert.Equal(0, snapshots);
            Assert.Equal(0, lost);
            await source.StopAsync(); // a second stop is harmless
        }
        finally
        {
            await source.DisposeAsync();
            await worker.DisposeAsync();
        }
    }

    [Fact]
    public async Task StopAsync_WorkerDoesNotClose_closesAfterStopTimeout()
    {
        var stopReceived = Signal();
        var releaseWorker = Signal();
        var worker = new FakeWorker(async (connection, _, ct) =>
        {
            await connection.SendAsync(new WorkerMessage("hello", connection.Launch.Token), ct);
            await connection.SendAsync(new WorkerMessage("ready"), ct);
            await connection.ReadLineAsync(ct);
            stopReceived.TrySetResult();
            await releaseWorker.Task.WaitAsync(ct);
        });
        WorkerCaptionSource source = worker.CreateSource(stopTimeout: TimeSpan.FromMilliseconds(100));

        try
        {
            await source.StartAsync();
            Task stopping = source.StopAsync();
            await stopReceived.Task.WaitAsync(WaitTimeout);
            await stopping.WaitAsync(WaitTimeout);
            releaseWorker.TrySetResult();
            await worker.CompleteAsync();
        }
        finally
        {
            releaseWorker.TrySetResult();
            await source.DisposeAsync();
            await worker.DisposeAsync();
        }
    }

    [Fact]
    public async Task StopAsync_BeforeStart_DoesNothing()
    {
        var source = new WorkerCaptionSource(
            WorkerId,
            (_, _) => throw new InvalidOperationException("must not launch"),
            StartTimeout,
            StopTimeout);

        await source.StopAsync();
        await source.StopAsync();
        await source.DisposeAsync();
    }

    [Fact]
    public async Task StartAsync_AfterStop_LaunchesANewWorker()
    {
        var secondCaption = Tcs<CaptionSnapshot>();
        var worker = new FakeWorker(async (connection, launchNumber, ct) =>
        {
            await connection.SendAsync(new WorkerMessage("hello", connection.Launch.Token), ct);
            await connection.SendAsync(new WorkerMessage("ready"), ct);
            if (launchNumber > 1)
            {
                await connection.SendAsync(new WorkerMessage("caption", null, "second", ObservedAt), ct);
            }

            await connection.ReadLineAsync(ct); // wait for this run's stop
        });
        WorkerCaptionSource source = worker.CreateSource();
        source.SnapshotObserved += (_, snapshot) => secondCaption.TrySetResult(snapshot);

        try
        {
            await source.StartAsync();
            await source.StopAsync();
            await source.StopAsync();

            await source.StartAsync();
            Assert.Equal("second", (await secondCaption.Task.WaitAsync(WaitTimeout)).Text);
            Assert.Equal(2, worker.LaunchCount);
            await source.StopAsync();
            await worker.CompleteAsync();
        }
        finally
        {
            await source.DisposeAsync();
            await worker.DisposeAsync();
        }
    }

    [Fact]
    public async Task DisposeAsync_StopsTheWorker()
    {
        var stopReceived = Signal();
        var worker = new FakeWorker(async (connection, _, ct) =>
        {
            await connection.SendAsync(new WorkerMessage("hello", connection.Launch.Token), ct);
            await connection.SendAsync(new WorkerMessage("ready"), ct);
            await connection.ReadLineAsync(ct);
            stopReceived.TrySetResult();
        });
        WorkerCaptionSource source = worker.CreateSource();

        await source.StartAsync();
        await source.DisposeAsync();
        await stopReceived.Task.WaitAsync(WaitTimeout);
        await worker.CompleteAsync();
        await worker.DisposeAsync();
    }

    [Fact]
    public async Task SetEngineHiddenAsync_BeforeStart_SendsRememberedHideAfterReady()
    {
        var received = Tcs<string?>();
        var worker = new FakeWorker(async (connection, _, ct) =>
        {
            await connection.SendAsync(new WorkerMessage("hello", connection.Launch.Token), ct);
            await connection.SendAsync(new WorkerMessage("ready"), ct);
            received.TrySetResult(await connection.ReadLineAsync(ct));
            await connection.ReadLineAsync(ct); // wait for stop
        });
        WorkerCaptionSource source = worker.CreateSource();

        try
        {
            await source.SetEngineHiddenAsync(true);
            await source.StartAsync();
            WorkerMessage? message = WorkerMessage.Parse(
                await received.Task.WaitAsync(WaitTimeout));
            Assert.Equal("hide", message?.Kind);
            await source.StopAsync();
            await worker.CompleteAsync();
        }
        finally
        {
            await source.DisposeAsync();
            await worker.DisposeAsync();
        }
    }

    [Fact]
    public async Task SetEngineHiddenAsync_WithoutARequest_SendsNoVisibilityMessage()
    {
        var received = Tcs<string?>();
        var worker = new FakeWorker(async (connection, _, ct) =>
        {
            await connection.SendAsync(new WorkerMessage("hello", connection.Launch.Token), ct);
            await connection.SendAsync(new WorkerMessage("ready"), ct);
            received.TrySetResult(await connection.ReadLineAsync(ct));
        });
        WorkerCaptionSource source = worker.CreateSource();

        try
        {
            await source.StartAsync();
            await source.StopAsync();
            WorkerMessage? message = WorkerMessage.Parse(
                await received.Task.WaitAsync(WaitTimeout));
            Assert.Equal("stop", message?.Kind);
            await worker.CompleteAsync();
        }
        finally
        {
            await source.DisposeAsync();
            await worker.DisposeAsync();
        }
    }

    [Fact]
    public async Task SetEngineHiddenAsync_WhileRunning_WritesHideShowAndStopInOrder()
    {
        var first = Tcs<string?>();
        var second = Tcs<string?>();
        var third = Tcs<string?>();
        var worker = new FakeWorker(async (connection, _, ct) =>
        {
            await connection.SendAsync(new WorkerMessage("hello", connection.Launch.Token), ct);
            await connection.SendAsync(new WorkerMessage("ready"), ct);
            first.TrySetResult(await connection.ReadLineAsync(ct));
            second.TrySetResult(await connection.ReadLineAsync(ct));
            third.TrySetResult(await connection.ReadLineAsync(ct));
        });
        WorkerCaptionSource source = worker.CreateSource();

        try
        {
            await source.StartAsync();
            Task hiding = source.SetEngineHiddenAsync(true);
            Task showing = source.SetEngineHiddenAsync(false);
            Task stopping = source.StopAsync();
            await Task.WhenAll(hiding, showing, stopping).WaitAsync(WaitTimeout);

            Assert.Equal("hide", WorkerMessage.Parse(
                await first.Task.WaitAsync(WaitTimeout))?.Kind);
            Assert.Equal("show", WorkerMessage.Parse(
                await second.Task.WaitAsync(WaitTimeout))?.Kind);
            Assert.Equal("stop", WorkerMessage.Parse(
                await third.Task.WaitAsync(WaitTimeout))?.Kind);
            await worker.CompleteAsync();
        }
        finally
        {
            await source.DisposeAsync();
            await worker.DisposeAsync();
        }
    }

    [Fact]
    public async Task SetEngineHiddenAsync_AfterRestart_SendsLatestRememberedValue()
    {
        var first = Tcs<string?>();
        var second = Tcs<string?>();
        var worker = new FakeWorker(async (connection, launchNumber, ct) =>
        {
            await connection.SendAsync(new WorkerMessage("hello", connection.Launch.Token), ct);
            await connection.SendAsync(new WorkerMessage("ready"), ct);
            string? line = await connection.ReadLineAsync(ct);
            if (launchNumber == 1)
            {
                first.TrySetResult(line);
            }
            else
            {
                second.TrySetResult(line);
            }

            await connection.ReadLineAsync(ct); // wait for stop
        });
        WorkerCaptionSource source = worker.CreateSource();

        try
        {
            await source.SetEngineHiddenAsync(true);
            await source.StartAsync();
            Assert.Equal("hide", WorkerMessage.Parse(
                await first.Task.WaitAsync(WaitTimeout))?.Kind);
            await source.StopAsync();

            await source.SetEngineHiddenAsync(false);
            await source.StartAsync();
            Assert.Equal("show", WorkerMessage.Parse(
                await second.Task.WaitAsync(WaitTimeout))?.Kind);
            await source.StopAsync();
            await worker.CompleteAsync();
        }
        finally
        {
            await source.DisposeAsync();
            await worker.DisposeAsync();
        }
    }

    [Fact]
    public async Task SetEngineHiddenAsync_DuringStop_OnlyRemembersForNextRun()
    {
        var stopReceived = Tcs<string?>();
        var releaseFirst = Signal();
        var second = Tcs<string?>();
        var worker = new FakeWorker(async (connection, launchNumber, ct) =>
        {
            await connection.SendAsync(new WorkerMessage("hello", connection.Launch.Token), ct);
            await connection.SendAsync(new WorkerMessage("ready"), ct);
            if (launchNumber == 1)
            {
                stopReceived.TrySetResult(await connection.ReadLineAsync(ct));
                await releaseFirst.Task.WaitAsync(ct);
                return;
            }

            second.TrySetResult(await connection.ReadLineAsync(ct));
            await connection.ReadLineAsync(ct); // wait for stop
        });
        WorkerCaptionSource source = worker.CreateSource();

        try
        {
            await source.StartAsync();
            Task stopping = source.StopAsync();
            await stopReceived.Task.WaitAsync(WaitTimeout);
            await source.SetEngineHiddenAsync(true);
            releaseFirst.TrySetResult();
            await stopping.WaitAsync(WaitTimeout);

            await source.StartAsync();
            Assert.Equal("hide", WorkerMessage.Parse(
                await second.Task.WaitAsync(WaitTimeout))?.Kind);
            await source.StopAsync();
            await worker.CompleteAsync();
        }
        finally
        {
            releaseFirst.TrySetResult();
            await source.DisposeAsync();
            await worker.DisposeAsync();
        }
    }

    [Fact]
    public async Task SetEngineHiddenAsync_WhenWorkerIsGone_DoesNotThrow()
    {
        var lost = Tcs<string>();
        var worker = new FakeWorker(async (connection, _, ct) =>
        {
            await connection.SendAsync(new WorkerMessage("hello", connection.Launch.Token), ct);
            await connection.SendAsync(new WorkerMessage("ready"), ct);
        });
        WorkerCaptionSource source = worker.CreateSource();
        source.Lost += (_, text) => lost.TrySetResult(text);

        try
        {
            await source.StartAsync();
            await lost.Task.WaitAsync(WaitTimeout);
            await source.SetEngineHiddenAsync(true).WaitAsync(WaitTimeout);
            await source.StopAsync();
        }
        finally
        {
            await source.DisposeAsync();
            await worker.DisposeAsync();
        }
    }

    [Fact]
    public async Task SetEngineHiddenAsync_WhenWorkerDoesNotRead_DoesNotWaitForResponse()
    {
        var releaseWorker = Signal();
        var worker = new FakeWorker(async (connection, _, ct) =>
        {
            await connection.SendAsync(new WorkerMessage("hello", connection.Launch.Token), ct);
            await connection.SendAsync(new WorkerMessage("ready"), ct);
            // Deliberately do not read hide/show/stop while the source is used.
            await releaseWorker.Task.WaitAsync(ct);
        });
        WorkerCaptionSource source = worker.CreateSource(
            stopTimeout: TimeSpan.FromMilliseconds(100));

        try
        {
            await source.StartAsync();
            await source.SetEngineHiddenAsync(true).WaitAsync(WaitTimeout);
            await source.StopAsync().WaitAsync(WaitTimeout);
        }
        finally
        {
            releaseWorker.TrySetResult();
            await source.DisposeAsync();
            await worker.DisposeAsync();
        }
    }

    [Fact]
    public async Task SetEngineHiddenAsync_PendingWrite_PreservesHideShowStopOrder()
    {
        var writeStarted = Signal();
        var releaseWrite = Signal();
        var stopWritten = Signal();
        var releaseWorker = Signal();
        var worker = new FakeWorker(async (connection, _, ct) =>
        {
            await connection.SendAsync(new WorkerMessage("hello", connection.Launch.Token), ct);
            await connection.SendAsync(new WorkerMessage("ready"), ct);
            await releaseWorker.Task.WaitAsync(ct);
        });
        WorkerCaptionSource source = worker.CreateSource(stopTimeout: TimeSpan.FromSeconds(2));

        try
        {
            await source.StartAsync();
            BlockingWriteStream stream = BlockFirstWrite(source, writeStarted, releaseWrite, stopWritten);
            Task hiding = source.SetEngineHiddenAsync(true);
            await writeStarted.Task.WaitAsync(WaitTimeout);
            Task showing = source.SetEngineHiddenAsync(false);
            Task stopping = source.StopAsync();

            // The first socket write is still pending; later calls must wait.
            Assert.Equal(new[] { "hide" }, stream.Kinds);
            releaseWrite.TrySetResult();
            await stopWritten.Task.WaitAsync(WaitTimeout);
            releaseWorker.TrySetResult();
            await Task.WhenAll(hiding, showing, stopping).WaitAsync(WaitTimeout);

            Assert.Equal(new[] { "hide", "show", "stop" }, stream.Kinds);
            await worker.CompleteAsync();
        }
        finally
        {
            releaseWrite.TrySetResult();
            releaseWorker.TrySetResult();
            await source.DisposeAsync();
            await worker.DisposeAsync();
        }
    }

    [Fact]
    public async Task SetEngineHiddenAsync_PendingWrite_StopTimeoutReleasesQueue()
    {
        var writeStarted = Signal();
        var releaseWrite = Signal();
        var stopWritten = Signal();
        var releaseWorker = Signal();
        var worker = new FakeWorker(async (connection, _, ct) =>
        {
            await connection.SendAsync(new WorkerMessage("hello", connection.Launch.Token), ct);
            await connection.SendAsync(new WorkerMessage("ready"), ct);
            await releaseWorker.Task.WaitAsync(ct);
        });
        WorkerCaptionSource source = worker.CreateSource(stopTimeout: TimeSpan.FromMilliseconds(100));

        try
        {
            await source.StartAsync();
            BlockingWriteStream stream = BlockFirstWrite(source, writeStarted, releaseWrite, stopWritten);
            Task hiding = source.SetEngineHiddenAsync(true);
            await writeStarted.Task.WaitAsync(WaitTimeout);
            Task showing = source.SetEngineHiddenAsync(false);
            Task stopping = source.StopAsync();

            // The stuck hide also bounds the queued show and stop. Cancellation
            // must prevent either later message from overtaking the hide.
            await stopping.WaitAsync(WaitTimeout);
            await Task.WhenAll(hiding, showing).WaitAsync(WaitTimeout);
            Assert.Equal(new[] { "hide" }, stream.Kinds);
            releaseWorker.TrySetResult();
            await worker.CompleteAsync();
        }
        finally
        {
            releaseWrite.TrySetResult();
            releaseWorker.TrySetResult();
            await source.DisposeAsync();
            await worker.DisposeAsync();
        }
    }

    private static BlockingWriteStream BlockFirstWrite(
        WorkerCaptionSource source,
        TaskCompletionSource writeStarted,
        TaskCompletionSource release,
        TaskCompletionSource stopWritten)
    {
        FieldInfo runField = typeof(WorkerCaptionSource).GetField(
            "_run", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Worker run field not found.");
        object run = runField.GetValue(source)
            ?? throw new InvalidOperationException("Worker run not found.");
        PropertyInfo streamProperty = run.GetType().GetProperty("Stream")
            ?? throw new InvalidOperationException("Worker stream property not found.");
        var stream = new BlockingWriteStream(writeStarted, release, stopWritten);
        streamProperty.SetValue(run, stream);
        return stream;
    }

    /// <summary>Records app writes and holds the first one until released or cancelled.</summary>
    private sealed class BlockingWriteStream : Stream
    {
        private readonly TaskCompletionSource _writeStarted;
        private readonly TaskCompletionSource _release;
        private readonly TaskCompletionSource _stopWritten;
        private readonly List<string> _kinds = [];
        private int _writeCount;

        public BlockingWriteStream(
            TaskCompletionSource writeStarted,
            TaskCompletionSource release,
            TaskCompletionSource stopWritten)
        {
            _writeStarted = writeStarted;
            _release = release;
            _stopWritten = stopWritten;
        }

        public string[] Kinds
        {
            get
            {
                lock (_kinds)
                {
                    return _kinds.ToArray();
                }
            }
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            string kind = WorkerMessage.Parse(Encoding.UTF8.GetString(buffer.Span))?.Kind ?? "invalid";
            lock (_kinds)
            {
                _kinds.Add(kind);
            }

            if (kind == "stop")
            {
                _stopWritten.TrySetResult();
            }

            if (Interlocked.Increment(ref _writeCount) == 1)
            {
                _writeStarted.TrySetResult();
                await _release.Task.WaitAsync(cancellationToken);
            }
        }

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>A scripted fake worker; each launch gets its own connection.</summary>
    private sealed class FakeWorker : IAsyncDisposable
    {
        private readonly Func<FakeConnection, int, CancellationToken, Task> _script;
        private readonly CancellationTokenSource _cancellation = new();
        private readonly List<Task> _tasks = [];
        private int _launchCount;

        public FakeWorker(Func<FakeConnection, int, CancellationToken, Task> script)
        {
            _script = script;
        }

        public WorkerLaunch? LastLaunch { get; private set; }

        public int LaunchCount => _launchCount;

        public WorkerCaptionSource CreateSource(
            TimeSpan? startTimeout = null,
            TimeSpan? stopTimeout = null) =>
            new(WorkerId, Launch, startTimeout ?? StartTimeout, stopTimeout ?? StopTimeout);

        public async Task CompleteAsync()
        {
            Task[] tasks;
            lock (_tasks)
            {
                tasks = _tasks.ToArray();
            }

            foreach (Task task in tasks)
            {
                await task.WaitAsync(WaitTimeout);
            }
        }

        public async ValueTask DisposeAsync()
        {
            _cancellation.Cancel();
            Task[] tasks;
            lock (_tasks)
            {
                tasks = _tasks.ToArray();
            }

            foreach (Task task in tasks)
            {
                try
                {
                    await task.WaitAsync(WaitTimeout);
                }
                catch
                {
                    // Cleanup after a failed assertion or startup is best effort.
                }
            }

            _cancellation.Dispose();
        }

        private Task Launch(WorkerLaunch launch, CancellationToken cancellationToken)
        {
            int launchNumber = Interlocked.Increment(ref _launchCount);
            LastLaunch = launch;
            Task task = Task.Run(() => RunOneAsync(launch, launchNumber), CancellationToken.None);
            lock (_tasks)
            {
                _tasks.Add(task);
            }

            return Task.CompletedTask;
        }

        private async Task RunOneAsync(WorkerLaunch launch, int launchNumber)
        {
            using FakeConnection connection = await FakeConnection.ConnectAsync(launch, _cancellation.Token);
            await _script(connection, launchNumber, _cancellation.Token);
        }
    }

    /// <summary>One fake worker socket with UTF-8 line I/O.</summary>
    private sealed class FakeConnection : IDisposable
    {
        private readonly TcpClient _client;
        private readonly StreamReader _reader;
        private readonly NetworkStream _stream;
        private int _disposed;

        private FakeConnection(TcpClient client, WorkerLaunch launch)
        {
            _client = client;
            Launch = launch;
            _stream = client.GetStream();
            _reader = new StreamReader(
                _stream,
                new UTF8Encoding(false, true),
                bufferSize: 1024,
                leaveOpen: true);
        }

        public WorkerLaunch Launch { get; }

        public static async Task<FakeConnection> ConnectAsync(
            WorkerLaunch launch,
            CancellationToken cancellationToken)
        {
            var client = new TcpClient();
            try
            {
                await client.ConnectAsync(IPAddress.Loopback, launch.Port, cancellationToken);
                return new FakeConnection(client, launch);
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }

        public Task SendAsync(WorkerMessage message, CancellationToken cancellationToken) =>
            SendRawAsync(message.ToJsonLine(), cancellationToken);

        public async Task SendRawAsync(string line, CancellationToken cancellationToken)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(line);
            await _stream.WriteAsync(bytes.AsMemory(), cancellationToken);
        }

        public async Task<string?> ReadLineAsync(CancellationToken cancellationToken) =>
            await _reader.ReadLineAsync(cancellationToken);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _reader.Dispose();
            _client.Dispose();
        }
    }
}
