using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;
using IterVC.Core.Interfaces;
using IterVC.Core.Models;
using IterVC.Desktop.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace IterVC.Tests;

[TestClass]
public sealed class OscChatboxTokenTests
{
    [TestMethod]
    public async Task NewTokens_ShowAlbumAppClockValuesAndProgress()
    {
        var media = new MediaInfo
        {
            Title = "Artist - Song", TimeInfo = "01:15 / 03:20", Album = "Album", Application = "Spotify",
            Position = TimeSpan.FromSeconds(75), Duration = TimeSpan.FromSeconds(200)
        };

        var message = await FirstMessageAsync(media, "{album}|{app}|{position}|{duration}|{remaining}|{progress}");

        Assert.AreEqual("Album|Spotify|01:15|03:20|-02:05|━━━●──────", message);
    }

    [TestMethod]
    public async Task NewTokens_WithoutMediaOrUnknownLengthStayNeutral()
    {
        Assert.AreEqual("||00:00|00:00|-00:00|──────────",
            await FirstMessageAsync(null, "{album}|{app}|{position}|{duration}|{remaining}|{progress}"));

        var live = new MediaInfo { Title = "Live radio", TimeInfo = "00:00 / 00:00", Position = TimeSpan.FromSeconds(30) };
        Assert.AreEqual("──────────|-00:00", await FirstMessageAsync(live, "{progress}|{remaining}"));
    }

    [DataTestMethod]
    [DataRow(0, 100, "●─────────")]
    [DataRow(50, 100, "━━━━●─────")]
    [DataRow(100, 100, "━━━━━━━━━●")]
    [DataRow(250, 100, "━━━━━━━━━●")]
    public void ProgressBar_IsAlwaysTenCharactersWithTheKnobAtThePosition(int position, int duration, string expected)
    {
        var bar = OscChatboxWorker.ProgressBar(TimeSpan.FromSeconds(position), TimeSpan.FromSeconds(duration));

        Assert.AreEqual(expected, bar);
        Assert.AreEqual(OscChatboxWorker.ProgressCells, bar.Length);
    }

    [TestMethod]
    public void FormatClock_MatchesTheTimeToken()
    {
        Assert.AreEqual("03:07", OscChatboxWorker.FormatClock(TimeSpan.FromSeconds(187)));
        Assert.AreEqual("75:12", OscChatboxWorker.FormatClock(TimeSpan.FromSeconds(75 * 60 + 12)));
        Assert.AreEqual("00:00", OscChatboxWorker.FormatClock(TimeSpan.FromSeconds(-5)));
    }

    [TestMethod]
    public void LimitToChatbox_CutsAt144WithoutSplittingEmoji()
    {
        var shortMessage = new string('a', 144);
        Assert.AreSame(shortMessage, OscChatboxWorker.LimitToChatbox(shortMessage));

        var limited = OscChatboxWorker.LimitToChatbox(new string('a', 143) + "🎵🎵");
        Assert.AreEqual(new string('a', 143), limited, "Half an emoji is dropped, not sent.");
        Assert.AreEqual(144, OscChatboxWorker.LimitToChatbox(new string('b', 300)).Length);
    }

    [TestMethod]
    public async Task LongMessages_AreLimitedBeforeSending()
    {
        var media = new MediaInfo { Title = new string('x', 200), TimeInfo = "00:01 / 00:02" };
        Assert.AreEqual(144, (await FirstMessageAsync(media, "{title}")).Length);
    }

    [DataTestMethod]
    [DataRow("Spotify.exe", "Spotify")]
    [DataRow("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "Spotify")]
    [DataRow("chrome.exe", "Chrome")]
    [DataRow("MSEdge", "Edge")]
    [DataRow("308046B0AF4A39CB", "Firefox")]
    [DataRow("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", "Media Player")]
    [DataRow(@"C:\Tools\MyPlayer.exe", "MyPlayer")]
    [DataRow("Contoso.Player_abc!App", "App")]
    [DataRow("", null)]
    public void FriendlyApplicationName_GivesShortNames(string appId, string? expected)
    {
        Assert.AreEqual(expected, WindowsMediaSessionService.FriendlyApplicationName(appId));
    }

    [TestMethod]
    public void AimpReadField_ReadsTheAlbum()
    {
        var buffer = new byte[2048];
        var fields = new[] { "Álbum 日本", "Artist", "2024", "", "", "Song" };
        var offset = 88;
        for (var i = 0; i < fields.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(40 + i * 4), (uint)fields[i].Length);
            var bytes = Encoding.Unicode.GetBytes(fields[i]);
            bytes.CopyTo(buffer, offset);
            offset += bytes.Length;
        }

        Assert.AreEqual("Álbum 日本", AimpMediaSessionService.ReadField(buffer, 0));
        Assert.AreEqual("Song", AimpMediaSessionService.ReadField(buffer, 5));
        Assert.IsNull(AimpMediaSessionService.ReadField(buffer, 6));
        Assert.IsNull(AimpMediaSessionService.ReadField(new byte[10], 0));
    }

    private static async Task<string> FirstMessageAsync(MediaInfo? media, string template)
    {
        var osc = new Osc();
        var worker = new OscChatboxWorker(new MediaSessions(media), osc, NullLogger<OscChatboxWorker>.Instance,
            TimeSpan.FromMilliseconds(15));
        worker.Configure(true, template, true);
        await worker.StartAsync();
        try
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (osc.Messages.IsEmpty)
            {
                if (DateTime.UtcNow > deadline) Assert.Fail("No message was sent.");
                await Task.Delay(5);
            }

            return osc.Messages.First();
        }
        finally { await worker.StopAsync(); }
    }

    private sealed class MediaSessions(MediaInfo? media) : IMediaSessionService
    {
        public Task<MediaInfo?> GetActiveMediaInfoAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(media);
    }

    private sealed class Osc : IOscMediaService
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        public void SendMessage(string message) => Messages.Enqueue(message);
        public void ClearChatbox() { }
    }
}
