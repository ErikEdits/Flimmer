using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.Flimmer.Services;

/// <summary>A video (trailer, teaser, ...) as TMDb lists it.</summary>
/// <param name="Name">Video title.</param>
/// <param name="Site">Hosting site, e.g. YouTube.</param>
/// <param name="Key">Video key on the site.</param>
/// <param name="Type">TMDb type (Trailer, Teaser, Clip, ...).</param>
/// <param name="Official">Whether TMDb marks the video as official.</param>
/// <param name="Language">ISO 639-1 language.</param>
/// <param name="PublishedAt">Publish date.</param>
public sealed record TmdbVideo(string Name, string Site, string Key, string Type, bool Official, string? Language, DateTime? PublishedAt);

/// <summary>Basic data of a TMDb movie or tv show.</summary>
/// <param name="Id">TMDb id.</param>
/// <param name="Name">Title.</param>
/// <param name="PosterPath">Relative poster path (/abc.jpg).</param>
/// <param name="Status">TMDb status (Returning Series, Ended, Released, ...).</param>
/// <param name="LastAirDate">Last air date (tv only).</param>
/// <param name="LastEpisodeSeason">Season number of the last aired episode (tv only).</param>
/// <param name="NextEpisodeSeason">Season number of the next episode to air (tv only).</param>
public sealed record TmdbTitle(int Id, string? Name, string? PosterPath, string? Status, DateTime? LastAirDate, int? LastEpisodeSeason, int? NextEpisodeSeason);

/// <summary>An episode of a TMDb season.</summary>
/// <param name="SeasonNumber">Season number.</param>
/// <param name="EpisodeNumber">Episode number.</param>
/// <param name="Name">Episode title.</param>
/// <param name="Overview">Episode description.</param>
/// <param name="AirDate">Air date.</param>
public sealed record TmdbEpisode(int SeasonNumber, int EpisodeNumber, string? Name, string? Overview, DateTime? AirDate);

/// <summary>Access to the few TMDb calls the plugin needs.</summary>
public interface ITmdbSource
{
    /// <summary>Gets a short name for logs.</summary>
    string SourceName { get; }

    /// <summary>Gets a movie.</summary>
    /// <param name="tmdbId">TMDb id.</param>
    /// <param name="language">Language (de, en, ...).</param>
    /// <param name="country">Country code or null.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The title and its videos in that language, or null.</returns>
    Task<(TmdbTitle Title, IReadOnlyList<TmdbVideo> Videos)?> GetMovieAsync(int tmdbId, string language, string? country, CancellationToken ct);

    /// <summary>Gets a tv show.</summary>
    /// <param name="tmdbId">TMDb id.</param>
    /// <param name="language">Language.</param>
    /// <param name="country">Country code or null.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The title and its videos in that language, or null.</returns>
    Task<(TmdbTitle Title, IReadOnlyList<TmdbVideo> Videos)?> GetTvAsync(int tmdbId, string language, string? country, CancellationToken ct);

    /// <summary>Gets the episodes of one season.</summary>
    /// <param name="tmdbId">TMDb tv id.</param>
    /// <param name="season">Season number.</param>
    /// <param name="language">Language.</param>
    /// <param name="country">Country code or null.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The episodes (empty if unknown).</returns>
    Task<IReadOnlyList<TmdbEpisode>> GetSeasonAsync(int tmdbId, int season, string language, string? country, CancellationToken ct);

    /// <summary>Finds a TMDb id from an IMDb or TVDb id.</summary>
    /// <param name="externalId">External id.</param>
    /// <param name="imdb">True for IMDb, false for TVDb.</param>
    /// <param name="tv">True to look for a tv show, false for a movie.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The TMDb id or null.</returns>
    Task<int?> FindAsync(string externalId, bool imdb, bool tv, CancellationToken ct);
}
