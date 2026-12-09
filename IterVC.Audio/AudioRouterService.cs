using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using Microsoft.Extensions.Logging;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using IterVC.Core.Interfaces;
using IterVC.Core.Models;
using IterVC.Audio.Buffers;
using IterVC.Audio.Diagnostics;

namespace IterVC.Audio;

public sealed class AudioRouterService : IAudioRouterService
{
    private const int SampleRate = 48000;
    private const int Channels = 2;
    private static readonly WaveFormat MixFormat = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, Channels);
    private static readonly TimeSpan MeterStaleAfter = TimeSpan.FromMilliseconds(200);

    private readonly ILogger<AudioRouterService> _logger;
    private readonly MMDeviceEnumerator _enumerator = new();

    private readonly RealtimeAudioBuffer _micBuffer;
    private readonly LevelMeterSampleProvider _microphoneInputMeter;
    private readonly VolumeSampleProvider _micVolume;
    private readonly LevelMeterSampleProvider _microphoneOutputMeter;
    private readonly NoiseGateSampleProvider _noiseGate;
    private readonly RealtimeAudioBuffer _routedMicrophoneBuffer;
    private readonly RealtimeAudioBuffer _monitorMicrophoneBuffer;
    private readonly CancellationTokenSource _microphoneProcessingCancellation = new();
    private readonly SemaphoreSlim _microphoneDataSignal = new(0, 1);
    private readonly Task _microphoneProcessingTask;
    private readonly AudioBufferDiagnosticsReporter _bufferDiagnostics;
    private readonly AudioSignalDiagnosticsReporter _signalDiagnostics;
    private readonly AudioProcessingMetrics _microphoneProcessingMetrics = new();
    private volatile bool _monitorMicRequested;
    private volatile bool _isRouting;

    private readonly ConcurrentDictionary<int, AppSource> _appSources = new();
    private readonly ConcurrentDictionary<int, SemaphoreSlim> _appSourceTransitions = new();
    private readonly MixingSampleProvider _applicationsMixer;
    private readonly LevelMeterSampleProvider _applicationsOutputMeter;
    private volatile float _appsVolume = 1.0f;
    private bool _applicationsMuted;
    private int _disposed;

    private MixingSampleProvider? _mainMixer;
    private LevelMeterSampleProvider? _routedOutputMeter;
    private PreProtectionDiagnosticsSampleProvider? _preProtectionDiagnostics;
    private OutputProtectionSampleProvider? _outputProtection;
    private IWavePlayer? _cableOutput;
    private IWavePlayer? _monitorOutput;

    public bool IsRouting => _isRouting;
    public AudioLevelSnapshot MicrophoneInputLevel => _microphoneInputMeter.GetSnapshot(MeterStaleAfter);
    public AudioLevelSnapshot MicrophoneOutputLevel => _microphoneOutputMeter.GetSnapshot(MeterStaleAfter);
    public AudioLevelSnapshot ApplicationsOutputLevel => _applicationsOutputMeter.GetSnapshot(MeterStaleAfter);
    public AudioLevelSnapshot RoutedOutputLevel => _routedOutputMeter?.GetSnapshot(MeterStaleAfter)
        ?? AudioLevelSnapshot.Silence;
    public float MicrophoneInputLevelDb => MicrophoneInputLevel.LevelDb;
    public float MicrophoneOutputLevelDb => MicrophoneOutputLevel.LevelDb;
    public float NoiseGateGain => _noiseGate.CurrentGain;
    public bool IsNoiseGateOpen => !_noiseGate.Enabled ||
        (MicrophoneInputLevel.HasRecentSamples && _noiseGate.IsOpen);
    public bool AreApplicationsMuted => Volatile.Read(ref _applicationsMuted);

    public AudioRouterService(ILogger<AudioRouterService> logger)
    {
        _logger = logger;

        _micBuffer = new RealtimeAudioBuffer(MixFormat, readFully: false, countUnderflows: false);
        _microphoneInputMeter = new LevelMeterSampleProvider(_micBuffer.ToSampleProvider());
        _noiseGate = new NoiseGateSampleProvider(_microphoneInputMeter, () => _microphoneInputMeter.LatestLevelDb);
        _micVolume = new VolumeSampleProvider(_noiseGate);
        _microphoneOutputMeter = new LevelMeterSampleProvider(_micVolume);
        _applicationsMixer = new MixingSampleProvider(MixFormat) { ReadFully = true };
        _applicationsOutputMeter = new LevelMeterSampleProvider(_applicationsMixer);
        _routedMicrophoneBuffer = CreateProcessedMicrophoneBuffer();
        _monitorMicrophoneBuffer = CreateProcessedMicrophoneBuffer();
        _bufferDiagnostics = new AudioBufferDiagnosticsReporter(logger);
        _bufferDiagnostics.Register("MicrophoneRaw", _micBuffer, _microphoneProcessingMetrics, 10);
        _bufferDiagnostics.Register("MicrophoneRouted", _routedMicrophoneBuffer);
        _bufferDiagnostics.Register("MicrophoneMonitor", _monitorMicrophoneBuffer);
        _signalDiagnostics = new AudioSignalDiagnosticsReporter(
            logger, () => _preProtectionDiagnostics, () => _outputProtection);
        _microphoneProcessingTask = Task.Run(() => ProcessMicrophoneAsync(_microphoneProcessingCancellation.Token));
    }

    private static RealtimeAudioBuffer CreateProcessedMicrophoneBuffer() =>
        new(MixFormat, readFully: true);

    public void FeedMicrophoneSamples(byte[] pcmBytes, int count)
    {
        _micBuffer.Write(pcmBytes, 0, count);
        SignalMicrophoneData();
    }

    /// <summary>
    /// Wakes the microphone worker without throwing on the capture callback thread.
    /// The signal is a binary semaphore (max count 1): when a wake-up is already pending
    /// it covers this packet too, because the worker drains the whole ring buffer on
    /// every wake. The data is always written to the ring before this method runs, so
    /// skipping the release can never lose samples.
    /// </summary>
    private void SignalMicrophoneData()
    {
        if (_microphoneDataSignal.CurrentCount != 0) return;

        try { _microphoneDataSignal.Release(); }
        catch (SemaphoreFullException) { /* Lost a benign race: a wake-up is already pending. */ }
    }

    public Task StartAsync(string vbCableDeviceId, CancellationToken cancellationToken = default)
    {
        StopCableOutput();

        Debug.WriteLine($"[Router] StartAsync — fuentes existentes: {_appSources.Count}");

        _routedMicrophoneBuffer.Clear();
        _mainMixer = new MixingSampleProvider(MixFormat) { ReadFully = true };
        _mainMixer.AddMixerInput(_routedMicrophoneBuffer.ToSampleProvider());

        foreach (var source in _appSources.Values)
        {
            // Application sources are already connected to the persistent submixer.
            Debug.WriteLine("[Router] Fuente de app añadida al mixer en StartAsync");
        }

        _mainMixer.AddMixerInput(_applicationsOutputMeter);
        _preProtectionDiagnostics = new PreProtectionDiagnosticsSampleProvider(_mainMixer);
        // The limiter turns gain above the ceiling into loudness; the soft clipper after it only
        // catches what slips through. Diagnostics stay before both to keep reporting raw overs.
        _outputProtection = new OutputProtectionSampleProvider(
            new BusLimiterSampleProvider(_preProtectionDiagnostics));
        _routedOutputMeter = new LevelMeterSampleProvider(_outputProtection);

        var device = _enumerator.GetDevice(vbCableDeviceId);
        _cableOutput = AudioLatencyPolicy.StartOutput(
            latency => new WasapiOut(device, AudioClientShareMode.Shared, useEventSync: true, latency),
            _routedOutputMeter.ToWaveProvider(),
            "VB-Cable",
            device.FriendlyName,
            AudioLatencyPolicy.PreferredCableLatencyMilliseconds,
            AudioLatencyPolicy.FallbackCableLatencyMilliseconds,
            _logger);

        Debug.WriteLine($"[Router] WasapiOut iniciado hacia '{device.FriendlyName}', estado: {_cableOutput.PlaybackState}");

        if (_monitorMicRequested)
            EnsureMonitorOutput();

        _isRouting = true;
        _logger.LogInformation("Enrutado de audio iniciado hacia '{Device}'", device.FriendlyName);
        return Task.CompletedTask;
    }

    public Task StopAsync()
    {
        StopCableOutput();
        return Task.CompletedTask;
    }

    public async Task SetTargetDeviceAsync(string vbCableDeviceId)
    {
        if (!IsRouting) return;
        await StartAsync(vbCableDeviceId);
    }

    public Task AddAppSourceAsync(int processId) => AddAppSourceAsync(processId, useRawAudio: false);

    public async Task AddAppSourceAsync(int processId, bool useRawAudio)
    {
        var transition = GetAppSourceTransition(processId);
        await transition.WaitAsync().ConfigureAwait(false);
        try
        {
            await AddAppSourceCoreAsync(processId, useRawAudio).ConfigureAwait(false);
        }
        finally
        {
            transition.Release();
        }
    }

    private async Task AddAppSourceCoreAsync(int processId, bool useRawAudio)
    {
        // Kept for public API compatibility. Process loopback is endpoint-independent
        // and does not support the endpoint RAW stream option.
        _ = useRawAudio;

        if (_appSources.ContainsKey(processId)) return;

        var capture = new ProcessLoopbackCapture();

        Debug.WriteLine($"[Router] AddAppSourceAsync {processId} — _mainMixer: {(_mainMixer == null ? "NULL" : "OK")}");

        // Keep the complete activation call on an STA caller. The inner thread
        // pumps the callback; this apartment preserves the COM proxy lifecycle.
        try
        {
            await RunOnStaThread(() => capture.StartAsync(processId, includeProcessTree: true, _logger));
            Debug.WriteLine($"[Router] Process-loopback capture started with format: {capture.WaveFormat}");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Router] ERROR capture.StartAsync proceso {processId}: {ex.Message}");
            _logger.LogError(ex, "No se pudo capturar el audio del proceso {ProcessId}", processId);
            capture.Dispose();
            throw;
        }

        var buffer = new RealtimeAudioBuffer(capture.WaveFormat, readFully: true);
        var processingMetrics = new AudioProcessingMetrics();
        var sourceLabel = $"Application:{GetProcessLabel(processId)}:PID={processId}";
        _bufferDiagnostics.Register(sourceLabel, buffer, processingMetrics, 10);

        var packetsReceived = 0;
        capture.DataAvailable += (_, data) =>
        {
            var started = Stopwatch.GetTimestamp();
            buffer.Write(data, 0, data.Length);
            processingMetrics.Record(started);
            var count = Interlocked.Increment(ref packetsReceived);
            if (count == 1)
                Debug.WriteLine($"[Router] Primer paquete proceso {processId}: {data.Length} bytes");
        };

        // resamplear y downmixear de forma limpia
        var adapted = AdaptToMixFormat(buffer.ToSampleProvider());
        if (capture.WaveFormat.Channels > Channels)
        {
            _logger.LogInformation(
                "IterVC-controlled downmix enabled for process {ProcessId}: {SourceChannels} channels to stereo",
                processId,
                capture.WaveFormat.Channels);
        }
        var volume = new VolumeSampleProvider(adapted) { Volume = GetEffectiveApplicationsGain() };
        var meter = new LevelMeterSampleProvider(volume);

        _appSources[processId] = new AppSource(capture, volume, meter, sourceLabel);
        // A volume or mute change between creating the provider and registering the source
        // only updated the sources already registered: apply the current gain again.
        volume.Volume = GetEffectiveApplicationsGain();
        _applicationsMixer.AddMixerInput(meter);

        Debug.WriteLine($"[Router] App {processId} añadida al mixer correctamente");
    }

    private static Task RunOnStaThread(Func<Task> action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(async () =>
        {
            try
            {
                await action();
                completion.TrySetResult();
            }
            catch (Exception exception)
            {
                completion.TrySetException(exception);
            }
        })
        {
            IsBackground = true,
            Name = "ProcessLoopbackCallerSTA"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    public async Task RemoveAppSourceAsync(int processId)
    {
        var transition = GetAppSourceTransition(processId);
        await transition.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_appSources.TryRemove(processId, out var source))
            {
                _applicationsMixer.RemoveMixerInput(source.Meter);
                _bufferDiagnostics.Remove(source.DiagnosticsKey);
                source.Capture.Dispose();
                Debug.WriteLine($"[Router] Proceso {processId} eliminado del mixer");
            }
        }
        finally
        {
            transition.Release();
        }
    }

    private SemaphoreSlim GetAppSourceTransition(int processId) =>
        _appSourceTransitions.GetOrAdd(processId, static _ => new SemaphoreSlim(1, 1));

    public void SetMonitorMicrophone(bool enabled)
    {
        _monitorMicRequested = enabled;
        if (enabled)
        {
            _monitorMicrophoneBuffer.Clear();
            EnsureMonitorOutput();
        }
        else
        {
            StopMonitorOutput();
        }
    }

    private void EnsureMonitorOutput()
    {
        if (_monitorOutput is not null) return;

        var defaultDevice = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        _monitorOutput = AudioLatencyPolicy.StartOutput(
            latency => new WasapiOut(defaultDevice, AudioClientShareMode.Shared, useEventSync: true, latency),
            _monitorMicrophoneBuffer,
            "MicrophoneMonitor",
            defaultDevice.FriendlyName,
            AudioLatencyPolicy.PreferredMonitorLatencyMilliseconds,
            AudioLatencyPolicy.FallbackMonitorLatencyMilliseconds,
            _logger);
    }

    private async Task ProcessMicrophoneAsync(CancellationToken cancellationToken)
    {
        var samples = new float[SampleRate * Channels / 100];
        var bytes = new byte[samples.Length * sizeof(float)];
        while (!cancellationToken.IsCancellationRequested)
        {
            await _microphoneDataSignal.WaitAsync(cancellationToken).ConfigureAwait(false);
            while (!cancellationToken.IsCancellationRequested)
            {
                var started = Stopwatch.GetTimestamp();
                var read = _microphoneOutputMeter.Read(samples, 0, samples.Length);
                if (read == 0) break;

                Buffer.BlockCopy(samples, 0, bytes, 0, read * sizeof(float));

                if (IsRouting)
                    _routedMicrophoneBuffer.Write(bytes, 0, read * sizeof(float));
                if (_monitorMicRequested)
                    _monitorMicrophoneBuffer.Write(bytes, 0, read * sizeof(float));
                _microphoneProcessingMetrics.Record(started);
            }
        }
    }

    public void SetAppsVolume(float volume)
    {
        _appsVolume = Math.Clamp(volume, 0f, 3f);
        ApplyApplicationsGain();
    }

    public AudioLevelSnapshot GetApplicationOutputLevel(int processId) =>
        _appSources.TryGetValue(processId, out var source)
            ? source.Meter.GetSnapshot(MeterStaleAfter)
            : AudioLevelSnapshot.Silence;

    public void SetApplicationsMuted(bool muted)
    {
        Volatile.Write(ref _applicationsMuted, muted);
        ApplyApplicationsGain();
    }

    private float GetEffectiveApplicationsGain() => AreApplicationsMuted ? 0f : _appsVolume;

    private void ApplyApplicationsGain()
    {
        var effectiveGain = GetEffectiveApplicationsGain();
        foreach (var source in _appSources.Values)
            source.Volume.Volume = effectiveGain;
    }

    private float _microphoneVolume = 1.0f;
    private float _microphoneBoost = 1.0f;

    /// <summary>Volumen base del micrófono (0.0 - 1.0). Se combina con el boost.</summary>
    public void SetMicrophoneVolume(float volume)
    {
        _microphoneVolume = Math.Clamp(volume, 0f, 1f);
        ApplyMicrophoneVolume();
    }

    /// <summary>
    /// Multiplicador extra encima del volumen base. 1.0 = sin boost (el comportamiento por defecto),
    /// 2.0 = el micro suena el doble de fuerte en la mezcla final hacia VB-Cable.
    /// </summary>
    public void SetMicrophoneBoost(float boost)
    {
        // Safety ceiling above the UI maximum (8x); the bus limiter handles the resulting level.
        _microphoneBoost = Math.Clamp(boost, 0f, 10f);
        ApplyMicrophoneVolume();
    }

    public void ConfigureNoiseGate(bool enabled, float thresholdDb, float attackMilliseconds, float releaseMilliseconds)
    {
        _noiseGate.Enabled = enabled;
        _noiseGate.ThresholdDb = Math.Clamp(thresholdDb, -80f, 0f);
        _noiseGate.AttackMilliseconds = Math.Clamp(attackMilliseconds, 0f, 1000f);
        _noiseGate.ReleaseMilliseconds = Math.Clamp(releaseMilliseconds, 0f, 5000f);
    }

    private void ApplyMicrophoneVolume()
    {
        
        _micVolume.Volume = _microphoneVolume * _microphoneBoost;
    }

    //private static ISampleProvider AdaptToMixFormat(ISampleProvider source)
    //{
    //    if (source.WaveFormat.SampleRate != SampleRate)
    //        source = new WdlResamplingSampleProvider(source, SampleRate);

    //    return source.WaveFormat.Channels switch
    //    {
    //        Channels => source,
    //        1 => new MonoToStereoSampleProvider(source),
    //        _ => new DownmixToStereoSampleProvider(source)
    //    };
    //}

    private static ISampleProvider AdaptToMixFormat(ISampleProvider source)
    {
        // Si el formato es exactamente el que necesitamos, devolvemos la fuente tal cual (cero procesamiento)
        if (source.WaveFormat.SampleRate == SampleRate && source.WaveFormat.Channels == Channels)
            return source;

        // Si solo necesitamos ajustar la frecuencia de muestreo
        var targetSource = source;
        if (source.WaveFormat.SampleRate != SampleRate)
            targetSource = new WdlResamplingSampleProvider(targetSource, SampleRate);

        // Adaptamos los canales si es necesario
        return targetSource.WaveFormat.Channels switch
        {
            Channels => targetSource,
            1 => new MonoToStereoSampleProvider(targetSource),
            _ => new DownmixToStereoSampleProvider(targetSource)
        };
    }

    private void StopCableOutput()
    {
        if (_cableOutput is not null)
            _signalDiagnostics.Report(final: true);
        _cableOutput?.Stop();
        _cableOutput?.Dispose();
        _cableOutput = null;
        _preProtectionDiagnostics = null;
        _outputProtection = null;
        _routedOutputMeter = null;

        _isRouting = false;
    }

    private void StopMonitorOutput()
    {
        _monitorOutput?.Stop();
        _monitorOutput?.Dispose();
        _monitorOutput = null;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        StopCableOutput();
        StopMonitorOutput();

        _microphoneProcessingCancellation.Cancel();
        try { _microphoneProcessingTask.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { }
        _microphoneProcessingCancellation.Dispose();
        _microphoneDataSignal.Dispose();
        _bufferDiagnostics.Dispose();
        _signalDiagnostics.Dispose();

        foreach (var source in _appSources.Values)
            source.Capture.Dispose();
        _appSources.Clear();

        _enumerator.Dispose();
    }

    private sealed record AppSource(
        ProcessLoopbackCapture Capture,
        VolumeSampleProvider Volume,
        LevelMeterSampleProvider Meter,
        string DiagnosticsKey);

    private static string GetProcessLabel(int processId)
    {
        try { return Process.GetProcessById(processId).ProcessName; }
        catch { return $"Process-{processId}"; }
    }

    //private sealed class DownmixToStereoSampleProvider : ISampleProvider
    //{
    //    private readonly ISampleProvider _source;
    //    private readonly int _sourceChannels;
    //    private float[] _sourceBuffer = Array.Empty<float>();

    //    public WaveFormat WaveFormat { get; }

    //    public DownmixToStereoSampleProvider(ISampleProvider source)
    //    {
    //        _source = source;
    //        _sourceChannels = source.WaveFormat.Channels;
    //        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, Channels);
    //    }

    //    public int Read(float[] buffer, int offset, int count)
    //    {
    //        var framesRequested = count / Channels;
    //        var sourceSamplesNeeded = framesRequested * _sourceChannels;

    //        if (_sourceBuffer.Length < sourceSamplesNeeded)
    //            _sourceBuffer = new float[sourceSamplesNeeded];

    //        var sourceSamplesRead = _source.Read(_sourceBuffer, 0, sourceSamplesNeeded);
    //        var framesRead = sourceSamplesRead / _sourceChannels;

    //        for (var frame = 0; frame < framesRead; frame++)
    //        {
    //            var sourceOffset = frame * _sourceChannels;
    //            buffer[offset + frame * Channels] = _sourceBuffer[sourceOffset];
    //            buffer[offset + frame * Channels + 1] = _sourceBuffer[sourceOffset + 1];
    //        }

    //        return framesRead * Channels;
    //    }
    //}

    /// <summary>
    /// Adaptador multicanal → estóreo que envuelve la fuente y delega la matemática
    /// pura en <see cref="IterVC.Core.Helpers.DownmixMath"/> (testable sin audio).
    /// 5.1 (FL/FR/FC/LFE/LS/RS) y 7.1 usan las fórmulas espaciales estándar;
    /// cualquier N desconocido cae a un fallback estable sin desfase.
    /// </summary>
    private sealed class DownmixToStereoSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly int _sourceChannels;
        private float[] _sourceBuffer = Array.Empty<float>();

        public WaveFormat WaveFormat { get; }

        public DownmixToStereoSampleProvider(ISampleProvider source)
        {
            _source = source;
            _sourceChannels = source.WaveFormat.Channels;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, Channels);
        }

        public int Read(float[] buffer, int offset, int count)
        {
            var framesRequested = count / Channels;
            var sourceSamplesNeeded = framesRequested * _sourceChannels;

            if (_sourceBuffer.Length < sourceSamplesNeeded)
                _sourceBuffer = new float[sourceSamplesNeeded];

            var sourceSamplesRead = _source.Read(_sourceBuffer, 0, sourceSamplesNeeded);
            var framesRead = sourceSamplesRead / _sourceChannels;
            if (framesRead == 0) return 0;

            for (var frame = 0; frame < framesRead; frame++)
            {
                var s = frame * _sourceChannels;
                var o = offset + frame * 2;
                ReadOnlySpan<float> slice = new(_sourceBuffer, s, _sourceChannels);
                var (l, r) = IterVC.Core.Helpers.DownmixMath.DownmixForChannels(slice);
                buffer[o] = l;
                buffer[o + 1] = r;
            }

            return framesRead * Channels;
        }
    }

}
