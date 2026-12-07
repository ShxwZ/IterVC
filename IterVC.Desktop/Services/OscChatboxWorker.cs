using System.Text;
using IterVC.Core.Interfaces;
using IterVC.Core.Models;
using Microsoft.Extensions.Logging;

namespace IterVC.Desktop.Services;

internal sealed class OscChatboxWorker : IOscChatboxWorker
{
    private const string WavePattern = "▁▂▄▆█▆▄▂▁▂▄▆█▆▄";
    private const string StoppedTitle = "⏹️";
    private const string StoppedTime = "00:00 / 00:00";

    // Seasonal easter egg. Like {wave}, every {snow} is a fixed-width bar, but instead of one frame
    // of a wave it shows one row of a snowfall. Put several on consecutive lines and the flakes
    // fall from the first row to the last, one line per update.
    private const string SnowToken = "{snow}";
    private const int SnowWidth = 15;        // Same width as WavePattern, so both bars line up.
    private const int MaxSnowRows = 9;       // 9 rows x 15 chars + 8 line breaks = 143 of the Chatbox's 144.
    private const double SnowDensity = 0.2;  // Share of cells that hold a flake.
    private const string SnowFlakes = "❄❅❆•·";
    private const char SnowBlank = ' ';
    private static readonly string EmptySnowRow = new(SnowBlank, SnowWidth);

    private sealed record ChatboxOptions(bool Enabled, string Template, bool KeepVisibleWhenPaused);

    private readonly IMediaSessionService _mediaSessions;
    private readonly IOscMediaService _oscMedia;
    private readonly ILogger<OscChatboxWorker> _logger;
    private readonly TimeSpan _interval;
    private readonly Random _random;
    private readonly object _gate = new();
    private readonly List<string> _snowRows = []; // Newest row first: the sky, as it looks right now.
    private CancellationTokenSource? _stopping;
    private Task? _runTask;
    private ChatboxOptions _options = new(false, "{title}", false);
    private bool _messageVisible;
    private int _waveFrameIndex;

    public OscChatboxWorker(IMediaSessionService mediaSessions, IOscMediaService oscMedia,
        ILogger<OscChatboxWorker> logger) : this(mediaSessions, oscMedia, logger, TimeSpan.FromSeconds(1)) { }

    internal OscChatboxWorker(IMediaSessionService mediaSessions, IOscMediaService oscMedia,
        ILogger<OscChatboxWorker> logger, TimeSpan interval, Random? random = null)
    {
        _mediaSessions = mediaSessions;
        _oscMedia = oscMedia;
        _logger = logger;
        _interval = interval;
        _random = random ?? new Random();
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
                _oscMedia.SendMessage(FormatMessage(media, options.Template));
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

        // Snow goes first so a song title that happens to contain "{snow}" is never turned into flakes.
        return RenderSnow(template)
            .Replace("{title}", title)
            .Replace("{time}", hasMedia ? media!.TimeInfo : StoppedTime)
            .Replace("{status}", string.Empty) // Backwards compatibility for imported templates.
            .Replace("{wave}", NextWaveFrame());
    }

    private void ClearIfVisible()
    {
        if (!_messageVisible) return;
        _oscMedia.ClearChatbox();
        _messageVisible = false;
    }

    private string NextWaveFrame()
    {
        var frame = WavePattern[_waveFrameIndex..] + WavePattern[.._waveFrameIndex];
        _waveFrameIndex = (_waveFrameIndex + 1) % WavePattern.Length;
        return frame;
    }

    /// <summary>
    /// Replaces each <c>{snow}</c> token with one row of the sky, in order of appearance: the first
    /// token shows the newest row and every following token the row one step older. Because the sky
    /// shifts down by one row on every update, a flake that appears in the first row is shown by the
    /// second token on the next update, and so on, which looks like snow falling.
    /// </summary>
    private string RenderSnow(string template)
    {
        var index = template.IndexOf(SnowToken, StringComparison.Ordinal);
        if (index < 0) return template;

        AdvanceSnowfall();

        var builder = new StringBuilder(template.Length + SnowWidth * 4);
        var row = 0;
        var position = 0;
        while (index >= 0)
        {
            builder.Append(template, position, index - position);
            builder.Append(row < _snowRows.Count ? _snowRows[row] : EmptySnowRow);
            row++;
            position = index + SnowToken.Length;
            index = template.IndexOf(SnowToken, position, StringComparison.Ordinal);
        }
        builder.Append(template, position, template.Length - position);
        return builder.ToString();
    }

    /// <summary>Drops the oldest row and adds a new one on top, so every flake moves down one row.</summary>
    private void AdvanceSnowfall()
    {
        // First use: fill the whole sky so the snow is already falling on the first frame.
        while (_snowRows.Count < MaxSnowRows - 1)
            _snowRows.Add(NewSnowRow());

        _snowRows.Insert(0, NewSnowRow());
        if (_snowRows.Count > MaxSnowRows)
            _snowRows.RemoveAt(_snowRows.Count - 1);
    }

    private string NewSnowRow()
    {
        var row = new char[SnowWidth];
        for (var column = 0; column < SnowWidth; column++)
            row[column] = _random.NextDouble() < SnowDensity
                ? SnowFlakes[_random.Next(SnowFlakes.Length)]
                : SnowBlank;
        return new string(row);
    }
}
