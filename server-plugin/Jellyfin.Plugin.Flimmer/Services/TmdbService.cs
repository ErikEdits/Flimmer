using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Entities;
using MediaBrowser.Providers.Plugins.Tmdb;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Flimmer.Services;

/// <summary>A trailer returned by the API.</summary>
/// <param name="Name">Title.</param>
/// <param name="Site">Site (YouTube).</param>
/// <param name="Key">YouTube key.</param>
/// <param name="Url">Watch URL.</param>
/// <param name="Type">Trailer or Teaser.</param>
/// <param name="Official">Whether TMDb marks it as official.</param>
/// <param name="Language">ISO 639-1 language or null.</param>
public sealed record TrailerDto(string Name, string Site, string Key, string Url, string Type, bool Official, string? Language);

/// <summary>Calendar data of one series (cached).</summary>
/// <param name="Title">Series data.</param>
/// <param name="Episodes">Episodes of the last and next season.</param>
public sealed record SeriesSchedule(TmdbTitle Title, IReadOnlyList<TmdbEpisode> Episodes);

/// <summary>
/// TMDb lookups with caching. Uses the admin's own API key if one is set, otherwise Jellyfin's built-in TMDb client.
/// </summary>
public sealed class TmdbService
{
    /// <summary>Base URL for public TMDb poster images.</summary>
    public const string PosterBase = "https://image.tmdb.org/t/p/w500";

    private static readonly TimeSpan TrailerTtl = TimeSpan.FromHours(24);
    private static readonly TimeSpan ScheduleTtl = TimeSpan.FromHours(6);
    private static readonly TimeSpan TitleTtl = TimeSpan.FromHours(24);
    private static readonly TimeSpan FailureTtl = TimeSpan.FromMinutes(10);
    private const int MaxCacheEntries = 5000;

    private readonly IServiceProvider _services;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IServerConfigurationManager _config;
    private readonly ILogger<TmdbService> _logger;
    private readonly ConcurrentDictionary<string, (DateTime Expires, object? Value)> _cache = new(StringComparer.Ordinal);
    private readonly object _sourceLock = new();
    private HttpTmdbSource? _ownKeySource;
    private ITmdbSource? _jellyfinSource;
    private bool _jellyfinSourceChecked;

    /// <summary>Initializes a new instance of the <see cref="TmdbService"/> class.</summary>
    /// <param name="services">Service provider (to look up Jellyfin's TMDb client).</param>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    /// <param name="config">Server configuration.</param>
    /// <param name="logger">Logger.</param>
    public TmdbService(IServiceProvider services, IHttpClientFactory httpClientFactory, IServerConfigurationManager config, ILogger<TmdbService> logger)
    {
        _services = services;
        _httpClientFactory = httpClientFactory;
        _config = config;
        _logger = logger;
    }

    private string Language
    {
        get
        {
            var l = _config.Configuration.PreferredMetadataLanguage;
            return string.IsNullOrWhiteSpace(l) ? "en" : l.Trim();
        }
    }

    private string? Country
    {
        get
        {
            var c = _config.Configuration.MetadataCountryCode;
            return string.IsNullOrWhiteSpace(c) ? null : c.Trim();
        }
    }

    /// <summary>Gets the TMDb source in use, or null if none is available.</summary>
    /// <returns>The source.</returns>
    public ITmdbSource? GetSource()
    {
        var key = Plugin.Instance?.Configuration.TmdbApiKey?.Trim();
        lock (_sourceLock)
        {
            if (!string.IsNullOrEmpty(key))
            {
                if (_ownKeySource is null || !string.Equals(_ownKeySource.ApiKey, key, StringComparison.Ordinal))
                {
                    _ownKeySource = new HttpTmdbSource(_httpClientFactory, key);
                    _cache.Clear();
                }

                return _ownKeySource;
            }

            if (!_jellyfinSourceChecked)
            {
                _jellyfinSourceChecked = true;
                try
                {
                    var manager = _services.GetService<TmdbClientManager>();
                    if (manager is not null)
                    {
                        _jellyfinSource = new JellyfinTmdbSource(manager);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Flimmer: Jellyfin's TMDb client is not usable");
                }

                if (_jellyfinSource is null)
                {
                    _logger.LogWarning("Flimmer: no TMDb access (no own API key and Jellyfin's TMDb client is not available)");
                }
            }

            return _jellyfinSource;
        }
    }

    /// <summary>Resolves the TMDb id of a movie or series.</summary>
    /// <param name="item">Movie or series.</param>
    /// <param name="tv">True for a series.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The TMDb id or null.</returns>
    public async Task<int?> ResolveTmdbIdAsync(BaseItem item, bool tv, CancellationToken ct)
    {
        if (item.TryGetProviderId(MetadataProvider.Tmdb, out var tmdb) && int.TryParse(tmdb, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
        {
            return id;
        }

        var source = GetSource();
        if (source is null)
        {
            return null;
        }

        string? ext = null;
        var imdb = true;
        if (item.TryGetProviderId(MetadataProvider.Imdb, out var imdbId))
        {
            ext = imdbId;
        }
        else if (tv && item.TryGetProviderId(MetadataProvider.Tvdb, out var tvdbId))
        {
            ext = tvdbId;
            imdb = false;
        }

        if (string.IsNullOrEmpty(ext))
        {
            return null;
        }

        return await Cached($"find:{(imdb ? "imdb" : "tvdb")}:{ext}:{tv}", TitleTtl, () => source.FindAsync(ext, imdb, tv, ct)).ConfigureAwait(false);
    }

    /// <summary>Gets the series of an episode or season, or the item itself.</summary>
    /// <param name="item">Item.</param>
    /// <returns>The series/movie the TMDb data belongs to and whether it is a tv show.</returns>
    public static (BaseItem? Root, bool Tv) RootOf(BaseItem item)
    {
        return item switch
        {
            Episode e => (e.Series, true),
            Season s => (s.Series, true),
            Series s => (s, true),
            Movie m => (m, false),
            Trailer t => (t, false),
            _ => (null, false)
        };
    }

    /// <summary>Gets the official trailers and teasers of an item.</summary>
    /// <param name="item">Movie, series, season or episode.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The trailers (may be empty).</returns>
    public async Task<IReadOnlyList<TrailerDto>> GetTrailersAsync(BaseItem item, CancellationToken ct)
    {
        var (root, tv) = RootOf(item);
        var result = new List<TrailerDto>();
        var source = GetSource();
        if (root is not null && source is not null)
        {
            var id = await ResolveTmdbIdAsync(root, tv, ct).ConfigureAwait(false);
            if (id is not null)
            {
                var language = Language;
                var key = $"trailers:{(tv ? "tv" : "movie")}:{id}:{language}";
                var list = await Cached(key, TrailerTtl, async () =>
                {
                    var found = await FetchOfficialAsync(source, id.Value, tv, language, Country, ct).ConfigureAwait(false);
                    if (found.Count == 0 && !language.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                    {
                        found = await FetchOfficialAsync(source, id.Value, tv, "en", null, ct).ConfigureAwait(false);
                    }

                    return found;
                }).ConfigureAwait(false);
                if (list is not null)
                {
                    result.AddRange(list);
                }
            }
        }

        if (result.Count == 0)
        {
            // Nothing official on TMDb: fall back to the trailers Jellyfin already stored for the item.
            foreach (var remote in (root ?? item).RemoteTrailers ?? Array.Empty<MediaUrl>())
            {
                var key = YouTubeKey(remote.Url);
                if (key is null)
                {
                    continue;
                }

                result.Add(new TrailerDto(string.IsNullOrEmpty(remote.Name) ? "Trailer" : remote.Name, "YouTube", key, "https://www.youtube.com/watch?v=" + key, "Trailer", false, null));
            }
        }

        return result;
    }

    /// <summary>Gets the public TMDb poster URL of the movie or series an item belongs to.</summary>
    /// <param name="item">Item.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The https URL or null.</returns>
    public async Task<string?> GetPosterUrlAsync(BaseItem item, CancellationToken ct)
    {
        var (root, tv) = RootOf(item);
        if (root is null)
        {
            return null;
        }

        var title = await GetTitleAsync(root, tv, ct).ConfigureAwait(false);
        return string.IsNullOrEmpty(title?.PosterPath) ? null : PosterBase + title.PosterPath;
    }

    /// <summary>Gets the basic TMDb data of a movie or series.</summary>
    /// <param name="root">Movie or series.</param>
    /// <param name="tv">True for a series.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The data or null.</returns>
    public async Task<TmdbTitle?> GetTitleAsync(BaseItem root, bool tv, CancellationToken ct)
    {
        var source = GetSource();
        if (source is null)
        {
            return null;
        }

        var id = await ResolveTmdbIdAsync(root, tv, ct).ConfigureAwait(false);
        if (id is null)
        {
            return null;
        }

        var language = Language;
        var country = Country;
        return await Cached($"title:{(tv ? "tv" : "movie")}:{id}:{language}", TitleTtl, async () =>
        {
            var r = tv
                ? await source.GetTvAsync(id.Value, language, country, ct).ConfigureAwait(false)
                : await source.GetMovieAsync(id.Value, language, country, ct).ConfigureAwait(false);
            return r?.Title;
        }).ConfigureAwait(false);
    }

    /// <summary>Gets the air schedule (last and next season) of a series, cached for 6 hours.</summary>
    /// <param name="series">Series.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The schedule or null.</returns>
    public async Task<SeriesSchedule?> GetScheduleAsync(Series series, CancellationToken ct)
    {
        var source = GetSource();
        if (source is null)
        {
            return null;
        }

        var id = await ResolveTmdbIdAsync(series, true, ct).ConfigureAwait(false);
        if (id is null)
        {
            return null;
        }

        var language = Language;
        var country = Country;
        return await Cached($"schedule:{id}:{language}", ScheduleTtl, async () =>
        {
            var show = await source.GetTvAsync(id.Value, language, country, ct).ConfigureAwait(false);
            if (show is null)
            {
                return null;
            }

            var title = show.Value.Title;
            var seasons = new SortedSet<int>();
            if (title.LastEpisodeSeason is int last)
            {
                seasons.Add(last);
            }

            if (title.NextEpisodeSeason is int next)
            {
                seasons.Add(next);
            }

            var episodes = new List<TmdbEpisode>();
            foreach (var season in seasons)
            {
                episodes.AddRange(await source.GetSeasonAsync(id.Value, season, language, country, ct).ConfigureAwait(false));
            }

            return new SeriesSchedule(title, episodes);
        }).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<TrailerDto>> FetchOfficialAsync(ITmdbSource source, int id, bool tv, string language, string? country, CancellationToken ct)
    {
        var r = tv
            ? await source.GetTvAsync(id, language, country, ct).ConfigureAwait(false)
            : await source.GetMovieAsync(id, language, country, ct).ConfigureAwait(false);
        if (r is null)
        {
            return Array.Empty<TrailerDto>();
        }

        return r.Value.Videos
            .Where(v => v.Official
                && string.Equals(v.Site, "YouTube", StringComparison.OrdinalIgnoreCase)
                && (string.Equals(v.Type, "Trailer", StringComparison.OrdinalIgnoreCase) || string.Equals(v.Type, "Teaser", StringComparison.OrdinalIgnoreCase)))
            .OrderBy(v => string.Equals(v.Type, "Trailer", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenByDescending(v => v.PublishedAt ?? DateTime.MinValue)
            .Select(v => new TrailerDto(
                v.Name,
                "YouTube",
                v.Key,
                "https://www.youtube.com/watch?v=" + Uri.EscapeDataString(v.Key),
                string.Equals(v.Type, "Teaser", StringComparison.OrdinalIgnoreCase) ? "Teaser" : "Trailer",
                true,
                v.Language))
            .ToList();
    }

    /// <summary>Extracts the video key from a YouTube URL.</summary>
    /// <param name="url">URL.</param>
    /// <returns>The key or null.</returns>
    public static string? YouTubeKey(string? url)
    {
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var host = uri.Host.ToLowerInvariant();
        if (host.EndsWith("youtu.be", StringComparison.Ordinal))
        {
            var k = uri.AbsolutePath.Trim('/');
            return k.Length > 0 ? k : null;
        }

        if (!host.Contains("youtube", StringComparison.Ordinal))
        {
            return null;
        }

        foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            if (kv.Length == 2 && kv[0] == "v" && kv[1].Length > 0)
            {
                return Uri.UnescapeDataString(kv[1]);
            }
        }

        var segs = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segs.Length == 2 && (segs[0] == "embed" || segs[0] == "shorts") ? segs[1] : null;
    }

    private async Task<T?> Cached<T>(string key, TimeSpan ttl, Func<Task<T?>> load)
    {
        var now = DateTime.UtcNow;
        if (_cache.TryGetValue(key, out var hit) && hit.Expires > now)
        {
            return (T?)hit.Value;
        }

        T? value;
        try
        {
            value = await load().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Flimmer: TMDb request {Key} failed", key);
            _cache[key] = (now + FailureTtl, default(T));
            return default;
        }

        if (_cache.Count > MaxCacheEntries)
        {
            foreach (var old in _cache.Where(e => e.Value.Expires <= now).Select(e => e.Key).ToList())
            {
                _cache.TryRemove(old, out _);
            }

            if (_cache.Count > MaxCacheEntries)
            {
                _cache.Clear();
            }
        }

        _cache[key] = (now + (value is null ? FailureTtl : ttl), value);
        return value;
    }
}
