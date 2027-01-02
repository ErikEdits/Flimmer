namespace Flimmer.Plugins;

/// <summary>Berechtigungen, die ein Plugin in seiner plugin.json unter "permissions" angeben kann.</summary>
public static class Permissions
{
    /// <summary>Darf mit dem Konto des Nutzers auf den Jellyfin-Server zugreifen (<see cref="IFlimmerHost.Server"/>).</summary>
    public const string Server = "server";

    /// <summary>Darf sehen, was abgespielt wird, und den Video-Player steuern (<see cref="IFlimmerHost.Player"/>).</summary>
    public const string Player = "player";

    /// <summary>Alle bekannten Berechtigungen.</summary>
    public static readonly IReadOnlyList<string> All = new[] { Server, Player };
}

/// <summary>Wird geworfen, wenn ein Plugin etwas benutzt, für das es keine Berechtigung angegeben hat.</summary>
public sealed class PluginPermissionException : Exception
{
    public string Permission { get; }

    public PluginPermissionException(string permission)
        : base($"Dafür braucht das Plugin die Berechtigung \"{permission}\" in seiner plugin.json.") => Permission = permission;
}

/// <summary>Angaben aus der plugin.json.</summary>
public sealed record PluginInfo(
    string Id,
    string Name,
    string Version,
    string Author,
    string Description,
    string? Website,
    IReadOnlyList<string> Permissions);

/// <summary>Ein Titel vom Server (Film, Serie, Folge, Lied ...), vereinfacht.</summary>
public sealed class MediaItem
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";

    /// <summary>Jellyfin-Typ: "Movie", "Series", "Season", "Episode", "Audio", "MusicAlbum", "Book", "TvChannel" ...</summary>
    public string Type { get; init; } = "";

    public string? SeriesId { get; init; }
    public string? SeriesName { get; init; }
    public int? SeasonNumber { get; init; }
    public int? EpisodeNumber { get; init; }
    public int? Year { get; init; }
    public string? Overview { get; init; }
    public double? RunTimeSeconds { get; init; }
    public bool IsPlayed { get; init; }
    public bool IsFavorite { get; init; }
    public double? PlayedPercentage { get; init; }
    public IReadOnlyList<string> Genres { get; init; } = Array.Empty<string>();

    /// <summary>IDs bei anderen Diensten, z. B. "Tmdb", "Imdb", "Tvdb".</summary>
    public IReadOnlyDictionary<string, string> ProviderIds { get; init; } = new Dictionary<string, string>();

    /// <summary>true, wenn der Titel heruntergeladen ist und offline läuft.</summary>
    public bool IsDownloaded { get; init; }

    public override string ToString() =>
        Type == "Episode" ? $"{SeriesName} S{SeasonNumber:00}E{EpisodeNumber:00} {Name}" : Name;
}

/// <summary>Was der Player gerade spielt.</summary>
public sealed class PlaybackInfo
{
    public MediaItem Item { get; init; } = new();
    public double PositionSeconds { get; init; }
    public double DurationSeconds { get; init; }
    public bool IsPaused { get; init; }

    /// <summary>Nur bei <see cref="IPluginPlayer.Stopped"/>: true, wenn das Video (fast) ganz gesehen wurde.</summary>
    public bool Finished { get; init; }

    /// <summary>Live-TV.</summary>
    public bool IsLive { get; init; }

    /// <summary>Spielt eine heruntergeladene Datei.</summary>
    public bool IsLocalFile { get; init; }
}
