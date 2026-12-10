using IterVC.Desktop.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace IterVC.Tests;

[TestClass]
public sealed class ChatboxMarqueeTests
{
    [TestMethod]
    public void ParseLines_MarksOnlyTheLinesWithTheTokenAndRemovesIt()
    {
        var lines = ChatboxMarquee.ParseLines("🎵 {title} {scroll}\r\n{time}\n{scroll:20}{title}");

        Assert.AreEqual(3, lines.Count);
        Assert.AreEqual(("🎵 {title} ", (int?)ChatboxMarquee.DefaultWidth), lines[0]);
        Assert.AreEqual(("{time}", (int?)null), lines[1]);
        Assert.AreEqual(("{title}", (int?)20), lines[2]);
    }

    [TestMethod]
    public void ParseLines_ClampsTheWidth()
    {
        Assert.AreEqual(ChatboxMarquee.MinimumWidth, ChatboxMarquee.ParseLines("{scroll:1}x")[0].Width);
        Assert.AreEqual(ChatboxMarquee.MaximumWidth, ChatboxMarquee.ParseLines("{scroll:999}x")[0].Width);
    }

    [TestMethod]
    public void Window_LeavesShortTextAlone()
    {
        Assert.AreEqual("Short song", ChatboxMarquee.Window("  Short song ", 30, tick: 7));
    }

    [TestMethod]
    public void Window_ScrollsLongTextAndLoopsWithAGap()
    {
        const string text = "ABCDEFGHIJ";

        Assert.AreEqual("ABCDEF", ChatboxMarquee.Window(text, 6, 0));
        Assert.AreEqual("DEFGHI", ChatboxMarquee.Window(text, 6, 1));
        Assert.AreEqual("GHIJ  ", ChatboxMarquee.Window(text, 6, 2));
        Assert.AreEqual("J   AB", ChatboxMarquee.Window(text, 6, 3));

        var loop = text.Length + ChatboxMarquee.Gap.Length;
        Assert.AreEqual(ChatboxMarquee.Window(text, 6, 0), ChatboxMarquee.Window(text, 6, loop),
            "After a full loop the window is back at the start.");
    }

    [TestMethod]
    public void Window_NeverSplitsEmoji()
    {
        var window = ChatboxMarquee.Window("🎵🎶🎵🎶🎵🎶🎵🎶🎵🎶", 4, 1);

        Assert.AreEqual(4, new System.Globalization.StringInfo(window).LengthInTextElements);
        Assert.IsFalse(window.Any(char.IsSurrogate) && window.Length % 2 != 0);
    }
}
