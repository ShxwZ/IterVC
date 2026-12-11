namespace IterVC.Core.Models;


public sealed record MediaInfo
{
    /// <summary>Artist and song together ("Artist - Song"), or only the song when there is no artist.</summary>
    public required string Title { get; init; }
    public required string TimeInfo { get; init; }
    public bool IsPaused { get; init; }

    /// <summary>Artist alone, or null when the player does not report one.</summary>
    public string? Artist { get; init; }

    /// <summary>Song title alone, or null when only <see cref="Title"/> is known.</summary>
    public string? Song { get; init; }

    /// <summary>Album title, or null when the player does not report one.</summary>
    public string? Album { get; init; }

    /// <summary>Playback position (frozen while paused), or null when unknown.</summary>
    public TimeSpan? Position { get; init; }

    /// <summary>Track length, or null when unknown (live streams, for example).</summary>
    public TimeSpan? Duration { get; init; }

    /// <summary>Friendly name of the playing application ("Spotify", "Chrome"...), or null when unknown.</summary>
    public string? Application { get; init; }
}
