using System.Text;
using System.Text.RegularExpressions;
using IterVC.Core.Interfaces;
using IterVC.Core.Models;
using Microsoft.Extensions.Logging;

namespace IterVC.Desktop.Services;

internal sealed class OscChatboxWorker : IOscChatboxWorker
{
    private const string WavePattern = "▁▂▄▆█▆▄▂▁▂▄▆█▆▄";
    private const string StoppedTitle = "⏹️";
    private const string StoppedTime = "00:00 / 00:00";

    // Seasonal easter egg: every {snow} token is one flake. Consecutive tokens form a row of
    // flakes that twinkle out of phase, so "{snow}{snow}{snow}{snow}" looks like falling snow.
    private const string SnowToken = "{snow}";
    private const int SnowColumnStride = 5; // Co-prime with the cycle length: neighbours differ.
    private static readonly string[] SnowCycle = ["·", "•", "❄", "❆", "❅", "•"];
    private static readonly Regex SnowTokens = new(@"\{snow\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);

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
    private int _snowFrameIndex;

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

        var message = template
            .Replace("{title}", title)
            .Replace("{time}", hasMedia ? media!.TimeInfo : StoppedTime)
            .Replace("{status}", string.Empty) // Backwards compatibility for imported templates.
            .Replace("{wave}", NextWaveFrame());

        return RenderSnow(message);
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
    /// Replaces each <c>{snow}</c> token with one flake of the current animation frame.
    /// Columns are numbered across the whole message so separated tokens stay out of phase too.
    /// </summary>
    private string RenderSnow(string message)
    {
        if (!message.Contains(SnowToken, StringComparison.Ordinal))
            return message;

        var frame = _snowFrameIndex;
        _snowFrameIndex = (_snowFrameIndex + 1) % SnowCycle.Length;

        var column = 0;
        return SnowTokens.Replace(message, _ =>
        {
            var flake = SnowCycle[(frame + column * SnowColumnStride) % SnowCycle.Length];
            column++;
            return flake;
        });
    }
}
