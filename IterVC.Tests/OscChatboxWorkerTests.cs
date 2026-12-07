using System.Collections.Concurrent;
using IterVC.Core.Interfaces;
using IterVC.Core.Models;
using IterVC.Desktop.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace IterVC.Tests;

[TestClass]
public sealed class OscChatboxWorkerTests
{
    // Every character a snow row can contain: the empty cell and the five flakes.
    private const string SnowAlphabet = " ❄❅❆•·";
    private const string ThreeSnowRows = "{snow}\n{snow}\n{snow}";

    [TestMethod]
    public async Task EnabledWorker_FormatsAndSendsActiveMedia()
    {
        var sessions = new FakeMediaSessionService(new MediaInfo
        {
            Title = "Artist - Track", TimeInfo = "01:02 / 03:04"
        });
        var osc = new FakeOscMediaService();
        var worker = CreateWorker(sessions, osc);
        worker.Configure(true, "{title}|{time}", true);

        await worker.StartAsync();
        try
        {
            Assert.AreEqual("Artist - Track|01:02 / 03:04",
                await osc.FirstMessage.WaitAsync(TimeSpan.FromSeconds(1)));
        }
        finally { await worker.StopAsync(); }

        await worker.StopAsync(); // Idempotent.
    }

    [TestMethod]
    public async Task NoActiveMedia_SendsStoppedPlaceholder()
    {
        var sessions = new FakeMediaSessionService(null);
        var osc = new FakeOscMediaService();
        var worker = CreateWorker(sessions, osc);
        worker.Configure(true, "{title}|{time}", true);

        await worker.StartAsync();
        try
        {
            Assert.AreEqual("⏹️|00:00 / 00:00",
                await osc.FirstMessage.WaitAsync(TimeSpan.FromSeconds(1)));
        }
        finally { await worker.StopAsync(); }
    }

    [TestMethod]
    public async Task LegacyStatusToken_DoesNotAppearInSentMessage()
    {
        var sessions = new FakeMediaSessionService(new MediaInfo
        {
            Title = "Artist - Track", TimeInfo = "01:02 / 03:04"
        });
        var osc = new FakeOscMediaService();
        var worker = CreateWorker(sessions, osc);
        worker.Configure(true, "{title}|{status}|{time}", true);

        await worker.StartAsync();
        try
        {
            var message = await osc.FirstMessage.WaitAsync(TimeSpan.FromSeconds(1));
            Assert.AreEqual("Artist - Track||01:02 / 03:04", message);
            Assert.IsFalse(message.Contains("{status}", StringComparison.Ordinal));
        }
        finally { await worker.StopAsync(); }
    }

    [TestMethod]
    public async Task WhitespaceOnlyTitle_IsTreatedAsNoActiveMedia()
    {
        var sessions = new FakeMediaSessionService(new MediaInfo
        {
            Title = "   ", TimeInfo = "01:02 / 03:04"
        });
        var osc = new FakeOscMediaService();
        var worker = CreateWorker(sessions, osc);
        worker.Configure(true, "{title}|{time}", true);

        await worker.StartAsync();
        try
        {
            Assert.AreEqual("⏹️|00:00 / 00:00",
                await osc.FirstMessage.WaitAsync(TimeSpan.FromSeconds(1)));
        }
        finally { await worker.StopAsync(); }
    }

    [TestMethod]
    public async Task PausedMedia_OptionEnabled_KeepsSongAndPausedIndicator()
    {
        var sessions = new FakeMediaSessionService(new MediaInfo
        {
            Title = "Artist - Track", TimeInfo = "01:02 / 03:04", IsPaused = true
        });
        var osc = new FakeOscMediaService();
        var worker = CreateWorker(sessions, osc);
        worker.Configure(true, "{title}|{time}", true);

        await worker.StartAsync();
        try
        {
            Assert.AreEqual("Artist - Track ⏸️|01:02 / 03:04",
                await osc.FirstMessage.WaitAsync(TimeSpan.FromSeconds(1)));
            Assert.AreEqual(0, osc.ClearCount);
        }
        finally { await worker.StopAsync(); }
    }

    [TestMethod]
    public async Task PausedMedia_OptionDisabled_ClearsOnceAndResumesPlayback()
    {
        var sessions = new FakeMediaSessionService(new MediaInfo
        {
            Title = "First track", TimeInfo = "01:02 / 03:04"
        });
        var osc = new FakeOscMediaService();
        var worker = CreateWorker(sessions, osc);
        worker.Configure(true, "{title}", false);

        await worker.StartAsync();
        try
        {
            Assert.AreEqual("First track",
                await osc.FirstMessage.WaitAsync(TimeSpan.FromSeconds(1)));

            sessions.Current = new MediaInfo
            {
                Title = "First track", TimeInfo = "01:02 / 03:04", IsPaused = true
            };
            await WaitUntilAsync(() => osc.ClearCount == 1);
            await Task.Delay(30);
            Assert.AreEqual(1, osc.ClearCount);
            sessions.Current = new MediaInfo
            {
                Title = "Resumed track", TimeInfo = "01:03 / 03:04"
            };
            await WaitUntilAsync(() => osc.Messages.Contains("Resumed track"));
        }
        finally { await worker.StopAsync(); }
    }

    [TestMethod]
    public async Task NoMedia_WithPauseHidingDisabled_StillSendsStoppedPlaceholder()
    {
        var sessions = new FakeMediaSessionService(null);
        var osc = new FakeOscMediaService();
        var worker = CreateWorker(sessions, osc);
        worker.Configure(true, "{title}", false);

        await worker.StartAsync();
        try
        {
            Assert.AreEqual("⏹️",
                await osc.FirstMessage.WaitAsync(TimeSpan.FromSeconds(1)));
        }
        finally { await worker.StopAsync(); }
    }

    [TestMethod]
    public async Task DisabledWorker_DoesNotReadSessionsOrSendMessages()
    {
        var sessions = new FakeMediaSessionService(new MediaInfo
        {
            Title = "Artist - Track", TimeInfo = "01:02 / 03:04"
        });
        var osc = new FakeOscMediaService();
        var worker = CreateWorker(sessions, osc);
        worker.Configure(false, "{title}", true);

        await worker.StartAsync();
        try
        {
            await Task.Delay(25);
            Assert.AreEqual(0, sessions.CallCount);
            Assert.AreEqual(0, osc.Messages.Count);
            Assert.AreEqual(0, osc.ClearCount);
        }
        finally { await worker.StopAsync(); }
    }

    [TestMethod]
    public async Task TransientSessionFailures_DoNotStopTheWorker()
    {
        var sessions = new FakeMediaSessionService(new MediaInfo
        {
            Title = "Artist - Track", TimeInfo = "01:02 / 03:04"
        })
        { FailuresBeforeSuccess = 3 };
        var osc = new FakeOscMediaService();
        var worker = CreateWorker(sessions, osc);
        worker.Configure(true, "{title}", true);

        await worker.StartAsync();
        try
        {
            Assert.AreEqual("Artist - Track",
                await osc.FirstMessage.WaitAsync(TimeSpan.FromSeconds(1)));
            Assert.IsTrue(sessions.CallCount >= 4,
                "The worker should have retried after each failed read.");
        }
        finally { await worker.StopAsync(); }
    }

    [TestMethod]
    public async Task SnowRows_HaveTheSameWidthAsTheWaveBar()
    {
        var sessions = new FakeMediaSessionService(null);
        var osc = new FakeOscMediaService();
        var worker = CreateWorker(sessions, osc);
        worker.Configure(true, ThreeSnowRows, true);

        await worker.StartAsync();
        try
        {
            var rows = (await osc.FirstMessage.WaitAsync(TimeSpan.FromSeconds(1))).Split('\n');

            Assert.AreEqual(3, rows.Length);
            foreach (var row in rows)
            {
                Assert.AreEqual(15, row.Length, $"Row '{row}' should be as wide as the wave bar.");
                Assert.IsTrue(row.All(SnowAlphabet.Contains), $"Unexpected character in '{row}'.");
            }
        }
        finally { await worker.StopAsync(); }
    }

    [TestMethod]
    public async Task SnowRows_FallOneLineEveryUpdate()
    {
        var sessions = new FakeMediaSessionService(null);
        var osc = new FakeOscMediaService();
        var worker = CreateWorker(sessions, osc);
        worker.Configure(true, ThreeSnowRows, true);

        await worker.StartAsync();
        try { await WaitUntilAsync(() => osc.Messages.Count >= 8); }
        finally { await worker.StopAsync(); }

        var frames = osc.Messages.Select(message => message.Split('\n')).ToArray();
        for (var frame = 1; frame < frames.Length; frame++)
        {
            // What was in a row on the previous update is now one row lower.
            Assert.AreEqual(frames[frame - 1][0], frames[frame][1], $"Frame {frame}: row 1 should be the old row 0.");
            Assert.AreEqual(frames[frame - 1][1], frames[frame][2], $"Frame {frame}: row 2 should be the old row 1.");
        }
    }

    [TestMethod]
    public async Task SnowRows_ShowFlakesAndKeepChanging()
    {
        var sessions = new FakeMediaSessionService(null);
        var osc = new FakeOscMediaService();
        var worker = CreateWorker(sessions, osc);
        worker.Configure(true, ThreeSnowRows, true);

        await worker.StartAsync();
        try { await WaitUntilAsync(() => osc.Messages.Distinct().Count() >= 3); }
        finally { await worker.StopAsync(); }

        Assert.IsTrue(
            osc.Messages.Any(message => message.Any(character => "❄❅❆•·".Contains(character))),
            "The sky should contain at least one flake.");
        Assert.IsFalse(osc.Messages.Any(message => message.Contains("{snow}", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task SnowTokensBeyondTheLastRow_RenderAsBlankRows()
    {
        var sessions = new FakeMediaSessionService(null);
        var osc = new FakeOscMediaService();
        var worker = CreateWorker(sessions, osc);
        worker.Configure(true, string.Join("\n", Enumerable.Repeat("{snow}", 10)), true);

        await worker.StartAsync();
        try
        {
            var rows = (await osc.FirstMessage.WaitAsync(TimeSpan.FromSeconds(1))).Split('\n');

            Assert.AreEqual(10, rows.Length);
            Assert.AreEqual(new string(' ', 15), rows[9]);
        }
        finally { await worker.StopAsync(); }
    }

    [TestMethod]
    public async Task SnowRows_MixWithOtherTokensOnTheSameLine()
    {
        var sessions = new FakeMediaSessionService(new MediaInfo
        {
            Title = "Song", TimeInfo = "00:01 / 00:02"
        });
        var osc = new FakeOscMediaService();
        var worker = CreateWorker(sessions, osc);
        worker.Configure(true, "{snow}|{title}|{snow}", true);

        await worker.StartAsync();
        try
        {
            var parts = (await osc.FirstMessage.WaitAsync(TimeSpan.FromSeconds(1))).Split('|');

            Assert.AreEqual(3, parts.Length);
            Assert.AreEqual(15, parts[0].Length);
            Assert.AreEqual("Song", parts[1]);
            Assert.AreEqual(15, parts[2].Length);
        }
        finally { await worker.StopAsync(); }
    }

    [TestMethod]
    public async Task SnowToken_InsideASongTitle_IsNotTurnedIntoFlakes()
    {
        var sessions = new FakeMediaSessionService(new MediaInfo
        {
            Title = "Let it {snow}", TimeInfo = "00:01 / 00:02"
        });
        var osc = new FakeOscMediaService();
        var worker = CreateWorker(sessions, osc);
        worker.Configure(true, "{title}", true);

        await worker.StartAsync();
        try
        {
            Assert.AreEqual("Let it {snow}", await osc.FirstMessage.WaitAsync(TimeSpan.FromSeconds(1)));
        }
        finally { await worker.StopAsync(); }
    }

    // A fixed seed keeps every test reproducible; the snow tests check structure, not exact flakes.
    private static OscChatboxWorker CreateWorker(IMediaSessionService sessions, IOscMediaService osc) =>
        new(sessions, osc, NullLogger<OscChatboxWorker>.Instance, TimeSpan.FromMilliseconds(5), new Random(42));

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        var until = DateTime.UtcNow.AddSeconds(1);
        while (!predicate() && DateTime.UtcNow < until)
            await Task.Delay(5);
        Assert.IsTrue(predicate(), "The expected OSC state was not reached.");
    }

    private sealed class FakeMediaSessionService : IMediaSessionService
    {
        private MediaInfo? _current;
        private int _callCount;
        private int _failuresRemaining;

        public FakeMediaSessionService(MediaInfo? media) => _current = media;
        public MediaInfo? Current
        {
            get => Volatile.Read(ref _current);
            set => Volatile.Write(ref _current, value);
        }
        public int CallCount => Volatile.Read(ref _callCount);
        public int FailuresBeforeSuccess
        {
            init => _failuresRemaining = value;
        }

        public Task<MediaInfo?> GetActiveMediaInfoAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _callCount);
            if (Volatile.Read(ref _failuresRemaining) > 0 &&
                Interlocked.Decrement(ref _failuresRemaining) >= 0)
                throw new InvalidOperationException("Simulated transient media session failure.");
            return Task.FromResult(Current);
        }
    }

    private sealed class FakeOscMediaService : IOscMediaService
    {
        private readonly TaskCompletionSource<string> _firstMessage =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _clearCount;

        public ConcurrentQueue<string> Messages { get; } = new();
        public Task<string> FirstMessage => _firstMessage.Task;
        public int ClearCount => Volatile.Read(ref _clearCount);

        public void SendMessage(string message)
        {
            Messages.Enqueue(message);
            _firstMessage.TrySetResult(message);
        }

        public void ClearChatbox() => Interlocked.Increment(ref _clearCount);
    }
}
