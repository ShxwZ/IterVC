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
}
