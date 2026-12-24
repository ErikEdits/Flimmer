using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Providers.Plugins.Tmdb;
using TMDbLib.Objects.Find;
using TMDbLib.Objects.General;

namespace Jellyfin.Plugin.Flimmer.Services;

/// <summary>
/// TMDb access through Jellyfin's own <see cref="TmdbClientManager"/> (same API key and cache as the server's metadata provider).
/// </summary>
public sealed class JellyfinTmdbSource : ITmdbSource
{
    private readonly TmdbClientManager _client;

    /// <summary>Initializes a new instance of the <see cref="JellyfinTmdbSource"/> class.</summary>
    /// <param name="client">Jellyfin's TMDb client.</param>
    public JellyfinTmdbSource(TmdbClientManager client)
    {
        _client = client;
    }

    /// <inheritdoc />
    public string SourceName => "jellyfin-tmdb";

    /// <inheritdoc />
    public async Task<(TmdbTitle Title, IReadOnlyList<TmdbVideo> Videos)?> GetMovieAsync(int tmdbId, string language, string? country, CancellationToken ct)
    {
        var movie = await _client.GetMovieAsync(tmdbId, language, null, country, ct).ConfigureAwait(false);
        if (movie is null)
        {
            return null;
        }

        var title = new TmdbTitle(movie.Id, movie.Title, movie.PosterPath, movie.Status, null, null, null);
        return (title, MapVideos(movie.Videos));
    }

    /// <inheritdoc />
    public async Task<(TmdbTitle Title, IReadOnlyList<TmdbVideo> Videos)?> GetTvAsync(int tmdbId, string language, string? country, CancellationToken ct)
    {
        var show = await _client.GetSeriesAsync(tmdbId, language, null, country, ct).ConfigureAwait(false);
        if (show is null)
        {
            return null;
        }

        var title = new TmdbTitle(
            show.Id,
            show.Name,
            show.PosterPath,
            show.Status,
            show.LastAirDate,
            show.LastEpisodeToAir?.SeasonNumber,
            show.NextEpisodeToAir?.SeasonNumber);
        return (title, MapVideos(show.Videos));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TmdbEpisode>> GetSeasonAsync(int tmdbId, int season, string language, string? country, CancellationToken ct)
    {
        var s = await _client.GetSeasonAsync(tmdbId, season, language, null, country, ct).ConfigureAwait(false);
        if (s?.Episodes is null)
        {
            return Array.Empty<TmdbEpisode>();
        }

        return s.Episodes
            .Select(e => new TmdbEpisode(e.SeasonNumber, (int)e.EpisodeNumber, e.Name, e.Overview, e.AirDate))
            .ToList();
    }

    /// <inheritdoc />
    public async Task<int?> FindAsync(string externalId, bool imdb, bool tv, CancellationToken ct)
    {
        var found = await _client.FindByExternalIdAsync(externalId, imdb ? FindExternalSource.Imdb : FindExternalSource.TvDb, "en", null, ct).ConfigureAwait(false);
        if (found is null)
        {
            return null;
        }

        if (tv)
        {
            return found.TvResults?.FirstOrDefault()?.Id;
        }

        return found.MovieResults?.FirstOrDefault()?.Id;
    }

    private static IReadOnlyList<TmdbVideo> MapVideos(ResultContainer<Video>? videos)
    {
        if (videos?.Results is null)
        {
            return Array.Empty<TmdbVideo>();
        }

        return videos.Results
            .Where(v => !string.IsNullOrEmpty(v.Key))
            .Select(v => new TmdbVideo(v.Name ?? string.Empty, v.Site ?? string.Empty, v.Key!, v.Type ?? string.Empty, v.Official, v.Iso_639_1, v.PublishedAt == default ? null : v.PublishedAt))
            .ToList();
    }
}
