using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.Flimmer.Services;

/// <summary>
/// TMDb access with an API key the admin entered on the plugin page (v3 key or v4 read access token).
/// </summary>
public sealed class HttpTmdbSource : ITmdbSource
{
    private const string BaseUrl = "https://api.themoviedb.org/3/";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly string _apiKey;

    /// <summary>Initializes a new instance of the <see cref="HttpTmdbSource"/> class.</summary>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    /// <param name="apiKey">TMDb key.</param>
    public HttpTmdbSource(IHttpClientFactory httpClientFactory, string apiKey)
    {
        _httpClientFactory = httpClientFactory;
        _apiKey = apiKey.Trim();
    }

    /// <inheritdoc />
    public string SourceName => "own-key";

    /// <summary>Gets the key this source was built with (to notice config changes).</summary>
    public string ApiKey => _apiKey;

    /// <inheritdoc />
    public async Task<(TmdbTitle Title, IReadOnlyList<TmdbVideo> Videos)?> GetMovieAsync(int tmdbId, string language, string? country, CancellationToken ct)
    {
        using var doc = await GetAsync($"movie/{tmdbId}?append_to_response=videos&language={Lang(language, country)}", ct).ConfigureAwait(false);
        if (doc is null)
        {
            return null;
        }

        var r = doc.RootElement;
        var title = new TmdbTitle(tmdbId, Str(r, "title"), Str(r, "poster_path"), Str(r, "status"), null, null, null);
        return (title, Videos(r));
    }

    /// <inheritdoc />
    public async Task<(TmdbTitle Title, IReadOnlyList<TmdbVideo> Videos)?> GetTvAsync(int tmdbId, string language, string? country, CancellationToken ct)
    {
        using var doc = await GetAsync($"tv/{tmdbId}?append_to_response=videos&language={Lang(language, country)}", ct).ConfigureAwait(false);
        if (doc is null)
        {
            return null;
        }

        var r = doc.RootElement;
        int? lastSeason = r.TryGetProperty("last_episode_to_air", out var last) && last.ValueKind == JsonValueKind.Object ? Int(last, "season_number") : null;
        int? nextSeason = r.TryGetProperty("next_episode_to_air", out var next) && next.ValueKind == JsonValueKind.Object ? Int(next, "season_number") : null;
        var title = new TmdbTitle(tmdbId, Str(r, "name"), Str(r, "poster_path"), Str(r, "status"), Date(r, "last_air_date"), lastSeason, nextSeason);
        return (title, Videos(r));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TmdbEpisode>> GetSeasonAsync(int tmdbId, int season, string language, string? country, CancellationToken ct)
    {
        using var doc = await GetAsync($"tv/{tmdbId}/season/{season}?language={Lang(language, country)}", ct).ConfigureAwait(false);
        var list = new List<TmdbEpisode>();
        if (doc is null || !doc.RootElement.TryGetProperty("episodes", out var eps) || eps.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (var e in eps.EnumerateArray())
        {
            list.Add(new TmdbEpisode(Int(e, "season_number") ?? season, Int(e, "episode_number") ?? 0, Str(e, "name"), Str(e, "overview"), Date(e, "air_date")));
        }

        return list;
    }

    /// <inheritdoc />
    public async Task<int?> FindAsync(string externalId, bool imdb, bool tv, CancellationToken ct)
    {
        var source = imdb ? "imdb_id" : "tvdb_id";
        using var doc = await GetAsync($"find/{Uri.EscapeDataString(externalId)}?external_source={source}", ct).ConfigureAwait(false);
        if (doc is null || !doc.RootElement.TryGetProperty(tv ? "tv_results" : "movie_results", out var results) || results.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var x in results.EnumerateArray())
        {
            return Int(x, "id");
        }

        return null;
    }

    private static string Lang(string language, string? country)
    {
        var l = string.IsNullOrEmpty(country) || language.Contains('-', StringComparison.Ordinal) ? language : language + "-" + country.ToUpperInvariant();
        return Uri.EscapeDataString(l);
    }

    private async Task<JsonDocument?> GetAsync(string pathAndQuery, CancellationToken ct)
    {
        // v4 read access tokens are JWTs ("eyJ..."), v3 keys are 32 hex chars.
        var isBearer = _apiKey.StartsWith("eyJ", StringComparison.Ordinal);
        var url = BaseUrl + pathAndQuery;
        if (!isBearer)
        {
            url += (pathAndQuery.Contains('?', StringComparison.Ordinal) ? "&" : "?") + "api_key=" + Uri.EscapeDataString(_apiKey);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (isBearer)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        }

        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        var client = _httpClientFactory.CreateClient();
        using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            return await JsonDocument.ParseAsync(stream, default, ct).ConfigureAwait(false);
        }
    }

    private static IReadOnlyList<TmdbVideo> Videos(JsonElement root)
    {
        var list = new List<TmdbVideo>();
        if (!root.TryGetProperty("videos", out var v) || !v.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (var x in results.EnumerateArray())
        {
            var key = Str(x, "key");
            if (string.IsNullOrEmpty(key))
            {
                continue;
            }

            var official = x.TryGetProperty("official", out var o) && o.ValueKind == JsonValueKind.True;
            DateTime? published = null;
            if (x.TryGetProperty("published_at", out var p) && p.ValueKind == JsonValueKind.String
                && DateTime.TryParse(p.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d))
            {
                published = d;
            }

            list.Add(new TmdbVideo(Str(x, "name") ?? string.Empty, Str(x, "site") ?? string.Empty, key, Str(x, "type") ?? string.Empty, official, Str(x, "iso_639_1"), published));
        }

        return list;
    }

    private static string? Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? Int(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;

    private static DateTime? Date(JsonElement e, string name)
    {
        var s = Str(e, name);
        return DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    }
}
