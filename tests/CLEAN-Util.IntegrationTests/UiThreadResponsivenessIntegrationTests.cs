using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CLEAN_Util.Models;
using CLEAN_Util.Services;
using Xunit;

namespace CLEAN_Util.IntegrationTests;

/// <summary>
/// The GUI shows a loading dialog while a cleanup runs. If the executor uses
/// the caller's synchronization context (Avalonia's UI thread in the app), the
/// dialog stops repainting. These tests use a pumping context to reproduce a
/// single-threaded UI dispatcher and verify that cleanup stays off it.
/// </summary>
public class UiThreadResponsivenessIntegrationTests
{
    [Fact]
    public void CleanupKeepsTheCallerContextResponsive()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var sandbox = new TestSandbox();
        string cache = Path.Combine(sandbox.Home, ".cache", "pip");
        Directory.CreateDirectory(cache);

        // Enough entries that deletion takes measurable time, so a blocked
        // dispatcher cannot be mistaken for an instantly finished operation.
        for (int i = 0; i < 5_000; i++)
        {
            File.WriteAllText(Path.Combine(cache, $"f{i:D5}"), "data");
        }

        var item = new ScanItem
        {
            Id = "pip-cache",
            Category = "Development (pip)",
            TargetPathOrCommand = cache,
            EstimatedBytes = 1,
            Details = "Python downloads",
            Action = new DeleteContentsAction([cache], asRoot: false, "Clear pip cache")
        };

        var context = new PumpSynchronizationContext();
        Exception? failure = null;
        bool heartbeatSeenDuringWork = false;

        var uiThread = new Thread(() =>
        {
            try
            {
                SynchronizationContext.SetSynchronizationContext(context);

                var task = CleanupExecutor.ExecuteAsync(
                    item, new NoopProgress(), CancellationToken.None);

                using var heartbeat = new CancellationTokenSource();
                var heartbeatThread = new Thread(() =>
                {
                    while (!heartbeat.IsCancellationRequested)
                    {
                        context.PostHeartbeat();
                        Thread.Sleep(1);
                    }
                });
                heartbeatThread.Start();

                while (!task.IsCompleted)
                {
                    context.PumpOne(TimeSpan.FromMilliseconds(10));
                    if (!task.IsCompleted && context.Heartbeats > 0)
                    {
                        heartbeatSeenDuringWork = true;
                    }
                }

                heartbeat.Cancel();
                heartbeatThread.Join();
                context.Drain();
                task.GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        uiThread.Start();
        Assert.True(uiThread.Join(TimeSpan.FromSeconds(60)), "Cleanup blocked the caller thread.");
        Assert.Null(failure);
        Assert.True(heartbeatSeenDuringWork, "The caller's dispatcher was frozen during cleanup.");
        Assert.True(context.Posts == 0, "Cleanup marshalled work back to the caller's UI context.");
        Assert.Empty(Directory.EnumerateFileSystemEntries(cache));
    }

    private sealed class NoopProgress : IProgress<string>
    {
        public void Report(string value)
        {
        }
    }

    /// <summary>
    /// Minimal single-threaded dispatcher: callbacks are queued and only run
    /// when PumpOne/Drain is called on the owning thread.
    /// </summary>
    private sealed class PumpSynchronizationContext : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
        private int _heartbeats;
        private int _posts;

        public int Heartbeats => Volatile.Read(ref _heartbeats);

        public int Posts => Volatile.Read(ref _posts);

        public void RegisterHeartbeat() => Interlocked.Increment(ref _heartbeats);

        /// <summary>Heartbeats are test infrastructure, not cleanup work.</summary>
        public void PostHeartbeat() =>
            _queue.Add((_ => RegisterHeartbeat(), null));

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref _posts);
            _queue.Add((d, state));
        }

        public void PumpOne(TimeSpan timeout)
        {
            if (_queue.TryTake(out var work, (int)timeout.TotalMilliseconds))
            {
                work.Callback(work.State);
            }
        }

        public void Drain()
        {
            while (_queue.TryTake(out var work))
            {
                work.Callback(work.State);
            }
        }
    }
}
