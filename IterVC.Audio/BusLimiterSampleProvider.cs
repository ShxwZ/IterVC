using NAudio.Wave;

namespace IterVC.Audio;

/// <summary>
/// Stereo-linked peak limiter for the final mix, placed before <see cref="OutputProtectionSampleProvider"/>.
/// Without it, any gain that pushes the mix past the ceiling (microphone boost, applications above 100 %,
/// or both summed) only reaches the per-sample soft clipper, which turns the extra gain into distortion
/// instead of loudness. Here the gain drops instantly on a peak and recovers smoothly, so raising a
/// slider makes the mix denser and louder while peaks stay below the protection threshold.
/// Signals below the threshold pass through untouched (gain exactly 1).
/// </summary>
internal sealed class BusLimiterSampleProvider : ISampleProvider
{
    // Slightly below the protection threshold (-1 dBFS) so the soft clipper only sees rare overs.
    internal const float Threshold = 0.84139514f; // -1.5 dBFS
    private const float ReleaseMilliseconds = 120f;

    private readonly ISampleProvider _source;
    private readonly int _channels;
    private readonly float _releaseCoefficient;
    private float _gain = 1f;
    private long _limitedBlocks;

    public BusLimiterSampleProvider(ISampleProvider source)
    {
        _source = source;
        _channels = Math.Max(1, source.WaveFormat.Channels);
        // One-pole release toward unity gain, evaluated once per frame.
        _releaseCoefficient = MathF.Exp(-1f / (source.WaveFormat.SampleRate * ReleaseMilliseconds / 1000f));
    }

    public WaveFormat WaveFormat => _source.WaveFormat;
    public long LimitedBlocks => Volatile.Read(ref _limitedBlocks);

    public int Read(float[] buffer, int offset, int count)
    {
        var read = _source.Read(buffer, offset, count);
        var limited = false;
        var gain = _gain;
        var end = offset + read - read % _channels;

        for (var frame = offset; frame < end; frame += _channels)
        {
            var peak = 0f;
            for (var channel = 0; channel < _channels; channel++)
            {
                var sample = buffer[frame + channel];
                if (float.IsFinite(sample))
                    peak = MathF.Max(peak, MathF.Abs(sample));
            }

            var required = peak > Threshold ? Threshold / peak : 1f;
            gain = required < gain
                ? required // Instant attack: never let a peak through.
                : 1f - (1f - gain) * _releaseCoefficient;
            if (gain > required) gain = required;
            if (gain > 0.99999f) gain = 1f; // Back to exact unity, so quiet audio is bit-transparent.

            if (gain >= 1f) continue;
            limited = true;
            for (var channel = 0; channel < _channels; channel++)
                buffer[frame + channel] *= gain;
        }

        _gain = gain;
        if (limited) Interlocked.Increment(ref _limitedBlocks);
        return read;
    }
}
