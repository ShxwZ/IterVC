using System.Collections.Concurrent;
using IterVC.Core.Interfaces;
using IterVC.Core.Models;
using IterVC.Desktop.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace IterVC.Tests;

[TestClass]
public sealed class OscChatboxScrollTests
{
    [TestMethod]
    public async Task ScrollToken_MovesTheLongLineAndRestartsWhenTheSongChanges()
    {
        var sessions = new MediaSessions { Current = new MediaInfo { Title = "ABCDEFGHIJKLMNOP", TimeInfo = "01:00 / 03:00" } };
        var osc = new Osc();
        var worker = new OscChatboxWorker(sessions, osc, NullLogger<OscChatboxWorker>.Instance,
            TimeSpan.FromMilliseconds(15));
        worker.Configure(true, "🎵 {title} {scroll:10}\r\n{time}", true);

        await worker.StartAsync();
        try
        {
            await WaitUntilAsync(() => osc.Messages.Count >= 2);
            var first = osc.Messages.ElementAt(0).Split('\n');
            var second = osc.Messages.ElementAt(1).Split('\n');
            Assert.AreEqual("🎵 ABCDEFGH", first[0]);
            Assert.AreEqual("BCDEFGHIJK", second[0], "Each update moves the line by a few characters.");
            Assert.AreEqual("01:00 / 03:00", first[1], "Lines without the token are not touched.");

            sessions.Current = new MediaInfo { Title = "ZYXWVUTSRQPONMLK", TimeInfo = "00:01 / 02:00" };
            await WaitUntilAsync(() => osc.Messages.Any(message => message.Contains('Z')));
            var restarted = osc.Messages.First(message => message.Contains('Z')).Split('\n')[0];
            Assert.AreEqual("🎵 ZYXWVUTS", restarted, "A new song starts from its beginning.");
        }
        finally { await worker.StopAsync(); }
    }

    [TestMethod]
    public async Task ScrollToken_ShortLineIsSentAsIsWithoutTheToken()
    {
        var sessions = new MediaSessions { Current = new MediaInfo { Title = "Short", TimeInfo = "01:00 / 03:00" } };
        var osc = new Osc();
        var worker = new OscChatboxWorker(sessions, osc, NullLogger<OscChatboxWorker>.Instance,
            TimeSpan.FromMilliseconds(15));
        worker.Configure(true, "{scroll}{title}", true);

        await worker.StartAsync();
        try
        {
            await WaitUntilAsync(() => !osc.Messages.IsEmpty);
            Assert.AreEqual("Short", osc.Messages.First());
        }
        finally { await worker.StopAsync(); }
    }

    [TestMethod]
    public async Task PlainScrollToken_ScrollsOnlyPastTheDefaultWidth()
    {
        var sessions = new MediaSessions { Current = new MediaInfo { Title = "1234567890ABCDEFGHIJKLMNOPQRS", TimeInfo = "01:00 / 03:00" } };
        var osc = new Osc();
        var worker = new OscChatboxWorker(sessions, osc, NullLogger<OscChatboxWorker>.Instance,
            TimeSpan.FromMilliseconds(15));
        worker.Configure(true, "{scroll}{title}", true);

        await worker.StartAsync();
        try
        {
            await WaitUntilAsync(() => osc.Messages.Count >= 2);
            Assert.AreEqual(ChatboxMarquee.DefaultWidth, 28);
            Assert.AreEqual("1234567890ABCDEFGHIJKLMNOPQR", osc.Messages.ElementAt(0), "29 characters do not fit in 28.");
            Assert.AreEqual("4567890ABCDEFGHIJKLMNOPQRS  ", osc.Messages.ElementAt(1));
        }
        finally { await worker.StopAsync(); }
    }

    [TestMethod]
    public async Task ArtistAndSongTokens_SplitTheTitle()
    {
        var sessions = new MediaSessions
        {
            Current = new MediaInfo { Title = "Artist - Track", Artist = "Artist", Song = "Track", TimeInfo = "01:00 / 03:00" }
        };
        var osc = new Osc();
        var worker = new OscChatboxWorker(sessions, osc, NullLogger<OscChatboxWorker>.Instance,
            TimeSpan.FromMilliseconds(15));
        worker.Configure(true, "{song}\n{artist}|{title}", true);

        await worker.StartAsync();
        try
        {
            await WaitUntilAsync(() => !osc.Messages.IsEmpty);
            Assert.AreEqual("Track\nArtist|Artist - Track", osc.Messages.First());
        }
        finally { await worker.StopAsync(); }
    }

    [TestMethod]
    public async Task SongToken_CarriesThePauseMarkWhenTitleIsNotUsedAndNamesAreNotExpandedAgain()
    {
        var sessions = new MediaSessions
        {
            Current = new MediaInfo
            {
                Title = "{time} - {artist}", Artist = "{time}", Song = "{artist}", TimeInfo = "01:00 / 03:00", IsPaused = true
            }
        };
        var osc = new Osc();
        var worker = new OscChatboxWorker(sessions, osc, NullLogger<OscChatboxWorker>.Instance,
            TimeSpan.FromMilliseconds(15));
        worker.Configure(true, "{artist}|{song}", true);

        await worker.StartAsync();
        try
        {
            await WaitUntilAsync(() => !osc.Messages.IsEmpty);
            Assert.AreEqual("{time}|{artist} ⏸️", osc.Messages.First());
        }
        finally { await worker.StopAsync(); }
    }

    [TestMethod]
    public async Task SongToken_FallsBackToTheTitleAndArtistIsEmptyWithoutOne()
    {
        var sessions = new MediaSessions { Current = new MediaInfo { Title = "Podcast", TimeInfo = "01:00 / 03:00" } };
        var osc = new Osc();
        var worker = new OscChatboxWorker(sessions, osc, NullLogger<OscChatboxWorker>.Instance,
            TimeSpan.FromMilliseconds(15));
        worker.Configure(true, "[{artist}]{song}", true);

        await worker.StartAsync();
        try
        {
            await WaitUntilAsync(() => !osc.Messages.IsEmpty);
            Assert.AreEqual("[]Podcast", osc.Messages.First());
        }
        finally { await worker.StopAsync(); }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail("Condition not reached in time.");
            await Task.Delay(5);
        }
    }

    private sealed class MediaSessions : IMediaSessionService
    {
        private MediaInfo? _current;

        public MediaInfo? Current
        {
            get => Volatile.Read(ref _current);
            set => Volatile.Write(ref _current, value);
        }

        public Task<MediaInfo?> GetActiveMediaInfoAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Current);
    }

    private sealed class Osc : IOscMediaService
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        public void SendMessage(string message) => Messages.Enqueue(message);
        public void ClearChatbox() { }
    }
}
