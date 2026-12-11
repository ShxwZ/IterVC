using System.Text.RegularExpressions;
using IterVC.Core.Interfaces;
using IterVC.Core.Models;
using Microsoft.Extensions.Logging;

namespace IterVC.Desktop.Services;

internal sealed partial class OscChatboxWorker : IOscChatboxWorker
{
    [GeneratedRegex(@"\{(title|song|artist|album|app|time|position|duration|remaining|progress|status)\}",
        RegexOptions.CultureInvariant)]
    private static partial Regex MediaTokenPattern();

    private const string WavePattern = "▁▂▄▆█▆▄▂▁▂▄▆█▆▄";
    private const string StoppedTitle = "⏹️";
    private const string StoppedTime = "00:00 / 00:00";

    /// <summary>The VRChat Chatbox shows at most 144 characters; longer messages lose their end.</summary>
    internal const int ChatboxMaximumLength = 144;

    // {progress}: a 10-cell bar of single UTF-16 characters, so it costs 10 of the 144.
    internal const int ProgressCells = 10;
    private const char ProgressDone = '━';
    private const char ProgressLeft = '─';
    private const char ProgressKnob = '●';

    // Seasonal easter egg: {flakes} is a bar of snowflakes that scrolls one step per update, twice as
    // wide as {wave} (30 characters, one line, no spaces) because a full-width bar is how it is used.
    // Every character is a single UTF-16 unit, so it counts as one of the Chatbox's 144 characters.
    private const string FlakesPattern = "❄·•·❅·•·❆·•·❄·•❄·•·❅·•·❆·•·❄·•";

    private sealed record ChatboxOptions(bool Enabled, string Template, bool KeepVisibleWhenPaused);

    private readonly IMediaSessionService _mediaSessions;
    private readonly IOscMediaService _oscMedia;
    private readonly ILogger<OscChatboxWorker> _logger;
    private readonly TimeSpan _interval;
    private readonly object _gate = new();
    private CancellationTokenSource? _stopping;
    private Task? _runTask;
    private ChatboxOptions _options = new(false, "{title}", false);
    private bool _messageVisible;
    private int _waveFrameIndex;
    private int _flakesFrameIndex;
    private int _scrollTick;
    private string? _scrollContent;

    public OscChatboxWorker(IMediaSessionService mediaSessions, IOscMediaService oscMedia,
        ILogger<OscChatboxWorker> logger) : this(mediaSessions, oscMedia, logger, TimeSpan.FromSeconds(1)) { }

    internal OscChatboxWorker(IMediaSessionService mediaSessions, IOscMediaService oscMedia,
        ILogger<OscChatboxWorker> logger, TimeSpan interval)
    {
        _mediaSessions = mediaSessions;
        _oscMedia = oscMedia;
        _logger = logger;
        _interval = interval;
    }

    public void Configure(bool enabled, string template, bool keepVisibleWhenPaused)
    {
        Volatile.Write(ref _options, new ChatboxOptions(enabled, template, keepVisibleWhenPaused));
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_runTask is { IsCompleted: false }) return Task.CompletedTask;
            _stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _runTask = RunAsync(_stopping.Token);
        }
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        Task? runTask;
        lock (_gate) { _stopping?.Cancel(); runTask = _runTask; }
        if (runTask is not null) await runTask.ConfigureAwait(false);
        lock (_gate)
        {
            _stopping?.Dispose();
            _stopping = null;
            _runTask = null;
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        var failing = false;
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // A transient failure (media session or OSC socket) must not end the worker:
                // otherwise the VRChat chatbox stays frozen until the app is restarted.
                try
                {
                    await UpdateChatboxAsync(cancellationToken).ConfigureAwait(false);
                    if (failing)
                    {
                        _logger.LogInformation("OSC chatbox updates recovered");
                        failing = false;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    // Log only the first failure of a streak to avoid one entry per second.
                    if (!failing)
                    {
                        _logger.LogWarning(exception, "OSC chatbox update failed; retrying on the next interval");
                        failing = true;
                    }
                }

                await Task.Delay(_interval, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception) { _logger.LogError(exception, "OSC chatbox worker stopped unexpectedly"); }
    }

    private async Task UpdateChatboxAsync(CancellationToken cancellationToken)
    {
        var options = Volatile.Read(ref _options);
        if (options.Enabled)
        {
            var media = await _mediaSessions.GetActiveMediaInfoAsync(cancellationToken)
                .ConfigureAwait(false);
            var hasMedia = media is not null && !string.IsNullOrWhiteSpace(media.Title);

            if (hasMedia && media!.IsPaused && !options.KeepVisibleWhenPaused)
                ClearIfVisible();
            else
            {
                _oscMedia.SendMessage(LimitToChatbox(FormatMessage(media, options.Template)));
                _messageVisible = true;
            }
        }
        else
            ClearIfVisible();
    }

    private string FormatMessage(MediaInfo? media, string template)
    {
        var hasMedia = media is not null && !string.IsNullOrWhiteSpace(media.Title);
        var title = !hasMedia ? StoppedTitle :
            media!.IsPaused ? media.Title + " ⏸️" : media.Title;

        // {song} and {artist} split {title}. The pause mark goes on {song} only when {title} is not
        // used, so it never shows twice.
        var songText = !hasMedia ? StoppedTitle : string.IsNullOrWhiteSpace(media!.Song) ? media.Title : media.Song;
        if (hasMedia && media!.IsPaused && !template.Contains("{title}", StringComparison.Ordinal))
            songText += " ⏸️";
        var artistText = hasMedia ? media!.Artist ?? string.Empty : string.Empty;

        // The animated bars are rendered before {title} so a song title that contains one of the
        // tokens is never turned into an animation.
        var message = template;
        if (message.Contains("{wave}", StringComparison.Ordinal))
            message = message.Replace("{wave}", NextWaveFrame());
        if (message.Contains("{flakes}", StringComparison.Ordinal))
            message = message.Replace("{flakes}", NextFlakesFrame());

        // One pass over the template text, so a song or artist name that contains a token is never
        // expanded again.
        var timeText = hasMedia ? media!.TimeInfo : StoppedTime;
        var position = hasMedia ? media!.Position : null;
        var duration = hasMedia ? media!.Duration : null;
        string Fill(string text) => MediaTokenPattern().Replace(text, match => match.Groups[1].Value switch
        {
            "title" => title,
            "song" => songText,
            "artist" => artistText,
            "album" => hasMedia ? media!.Album ?? string.Empty : string.Empty,
            "app" => hasMedia ? media!.Application ?? string.Empty : string.Empty,
            "time" => timeText,
            "position" => FormatClock(position ?? TimeSpan.Zero),
            "duration" => FormatClock(duration ?? TimeSpan.Zero),
            "remaining" => "-" + FormatClock(duration is { } total && position is { } current && total > current
                ? total - current
                : TimeSpan.Zero),
            "progress" => ProgressBar(position, duration),
            _ => string.Empty // {status}: backwards compatibility for imported templates.
        });

        // {scroll} lines are found in the template, before {title} is filled in, for the same reason.
        return ChatboxMarquee.HasToken(message) ? FormatScrollingLines(message, Fill) : Fill(message);
    }

    /// <summary>Fills each template line and turns the {scroll} lines into a moving window of their text.</summary>
    private string FormatScrollingLines(string template, Func<string, string> fill)
    {
        var lines = ChatboxMarquee.ParseLines(template)
            .Select(line => (Text: fill(line.Line), line.Width))
            .ToList();

        // Start from the beginning whenever the scrolling text changes (a new song, for example).
        var content = string.Join("\n", lines.Where(line => line.Width is not null).Select(line => line.Text));
        if (!string.Equals(content, _scrollContent, StringComparison.Ordinal))
        {
            _scrollContent = content;
            _scrollTick = 0;
        }

        var tick = _scrollTick++;
        return string.Join("\n", lines.Select(line =>
            line.Width is { } width ? ChatboxMarquee.Window(line.Text, width, tick) : line.Text));
    }

    /// <summary>Minutes and seconds, like {time}: "03:07", or "75:12" past an hour.</summary>
    internal static string FormatClock(TimeSpan value)
    {
        if (value < TimeSpan.Zero) value = TimeSpan.Zero;
        return $"{(int)value.TotalMinutes:D2}:{value.Seconds:D2}";
    }

    /// <summary>"━━━━●─────": the knob marks the position; an empty bar when the length is unknown.</summary>
    internal static string ProgressBar(TimeSpan? position, TimeSpan? duration)
    {
        if (position is not { } current || duration is not { } total || total <= TimeSpan.Zero)
            return new string(ProgressLeft, ProgressCells);

        var fraction = Math.Clamp(current.TotalMilliseconds / total.TotalMilliseconds, 0, 1);
        var knob = (int)Math.Round(fraction * (ProgressCells - 1));
        return new string(ProgressDone, knob) + ProgressKnob + new string(ProgressLeft, ProgressCells - knob - 1);
    }

    /// <summary>
    /// Keeps the message within the Chatbox limit, cutting between characters so an emoji or an
    /// accented letter is never split.
    /// </summary>
    internal static string LimitToChatbox(string message)
    {
        if (message.Length <= ChatboxMaximumLength) return message;
        var enumerator = System.Globalization.StringInfo.GetTextElementEnumerator(message);
        var length = 0;
        while (enumerator.MoveNext())
        {
            var next = enumerator.GetTextElement().Length;
            if (length + next > ChatboxMaximumLength) break;
            length += next;
        }

        return message[..length];
    }

    private void ClearIfVisible()
    {
        if (!_messageVisible) return;
        _oscMedia.ClearChatbox();
        _messageVisible = false;
    }

    private string NextWaveFrame() => NextFrame(WavePattern, ref _waveFrameIndex);

    private string NextFlakesFrame() => NextFrame(FlakesPattern, ref _flakesFrameIndex);

    /// <summary>Returns the pattern rotated by the current index and advances it by one step.</summary>
    private static string NextFrame(string pattern, ref int index)
    {
        var frame = pattern[index..] + pattern[..index];
        index = (index + 1) % pattern.Length;
        return frame;
    }
}
