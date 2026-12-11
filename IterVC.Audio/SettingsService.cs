using System.Text.Json;
using Microsoft.Extensions.Logging;
using IterVC.Core.Interfaces;
using IterVC.Core.Settings;

namespace IterVC.Audio;

/// <summary>
/// Persiste <see cref="AppSettings"/> en un archivo settings.json ubicado en
/// %AppData%/IterVC/settings.json.
/// </summary>
public sealed class SettingsService : ISettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _filePath;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly ILogger<SettingsService> _logger;

    public AppSettings Current { get; private set; } = new();

    public SettingsService(ILogger<SettingsService> logger, string? settingsFolderOverride = null)
    {
        _logger = logger;
        var folder = settingsFolderOverride ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "IterVC");
        Directory.CreateDirectory(folder);
        _filePath = Path.Combine(folder, "settings.json");
    }

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(_filePath))
            {
                Current = new AppSettings();
                return Current;
            }

            await using var stream = File.OpenRead(_filePath);
            var loaded = await JsonSerializer.DeserializeAsync<AppSettings>(stream, JsonOptions, cancellationToken);
            Current = loaded ?? new AppSettings();
            if (Current.SchemaVersion < 5)
            {
                // Remove the retired token while preserving users' other template customizations.
                Current.OscTemplate = (Current.OscTemplate ?? "{title}")
                    .Replace(" - {status}", string.Empty, StringComparison.Ordinal)
                    .Replace("{status}", string.Empty, StringComparison.Ordinal);
            }
            Current.SchemaVersion = 5;
            return Current;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "No se pudo cargar settings.json, se usará configuración por defecto");
            // The next save would overwrite the unreadable file with defaults: keep a copy first.
            TryBackupUnreadableFile();
            Current = new AppSettings();
            return Current;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            await SaveCoreAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "No se pudo guardar settings.json");
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task UpdateAsync(Action<AppSettings> mutate, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            mutate(Current);
            await SaveCoreAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "No se pudo actualizar settings.json");
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task SaveCoreAsync(CancellationToken cancellationToken)
    {
        var tmpPath = _filePath + ".tmp";
        await using (var stream = File.Create(tmpPath))
        {
            await JsonSerializer.SerializeAsync(stream, Current, JsonOptions, cancellationToken);
        }

        // Swap the finished temp file in one step so a crash mid-save can never leave
        // a truncated settings.json behind.
        try
        {
            if (File.Exists(_filePath))
                File.Replace(tmpPath, _filePath, destinationBackupFileName: null);
            else
                File.Move(tmpPath, _filePath);
        }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Atomic settings replacement failed; falling back to copy");
            File.Copy(tmpPath, _filePath, overwrite: true);
            File.Delete(tmpPath);
        }
    }

    private void TryBackupUnreadableFile()
    {
        try
        {
            if (!File.Exists(_filePath)) return;
            var backupPath = _filePath + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss");
            File.Copy(_filePath, backupPath, overwrite: false);
            _logger.LogWarning("Se guardó una copia del settings.json ilegible en {BackupPath}", backupPath);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "No se pudo crear la copia del settings.json ilegible");
        }
    }
}
