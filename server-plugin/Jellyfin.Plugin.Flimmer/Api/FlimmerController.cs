using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Mime;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.Flimmer.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Controller.SyncPlay;
using MediaBrowser.Model.Activity;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Session;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Flimmer.Api;

/// <summary>
/// REST API of the Flimmer Companion plugin. Every endpoint needs a logged-in Jellyfin user.
/// </summary>
[ApiController]
[Authorize]
[Route("Flimmer")]
public class FlimmerController : ControllerBase
{
    /// <summary>Largest accepted settings document.</summary>
    public const int MaxSettingsBytes = 64 * 1024;

    private const int MaxOfflineBytes = 2 * 1024 * 1024;
    private const int MaxCalendarDays = 90;
    private const int MaxChatBodyBytes = 16 * 1024;
    private const double TicksPerHour = TimeSpan.TicksPerHour;

    private readonly IUserManager _userManager;
    private readonly ILibraryManager _libraryManager;
    private readonly IUserDataManager _userDataManager;
    private readonly IActivityManager _activityManager;
    private readonly TmdbService _tmdb;
    private readonly FlimmerStore _store;
    private readonly ChatService _chat;
    private readonly TrailerDownloads _trailerFiles;
    private readonly ISessionManager _sessionManager;
    private readonly ISyncPlayManager _syncPlayManager;
    private readonly ILogger<FlimmerController> _logger;

    /// <summary>Initializes a new instance of the <see cref="FlimmerController"/> class.</summary>
    /// <param name="userManager">User manager.</param>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="userDataManager">User data manager.</param>
    /// <param name="activityManager">Activity log.</param>
    /// <param name="tmdb">TMDb service.</param>
    /// <param name="store">Plugin file store.</param>
    /// <param name="chat">SyncPlay chat store.</param>
    /// <param name="trailerFiles">Trailers downloaded to the server.</param>
    /// <param name="sessionManager">Session manager.</param>
    /// <param name="syncPlayManager">SyncPlay manager.</param>
    /// <param name="logger">Logger.</param>
    public FlimmerController(
        IUserManager userManager,
        ILibraryManager libraryManager,
        IUserDataManager userDataManager,
        IActivityManager activityManager,
        TmdbService tmdb,
        FlimmerStore store,
        ChatService chat,
        TrailerDownloads trailerFiles,
        ISessionManager sessionManager,
        ISyncPlayManager syncPlayManager,
        ILogger<FlimmerController> logger)
    {
        _userManager = userManager;
        _libraryManager = libraryManager;
        _userDataManager = userDataManager;
        _activityManager = activityManager;
        _tmdb = tmdb;
        _store = store;
        _chat = chat;
        _trailerFiles = trailerFiles;
        _sessionManager = sessionManager;
        _syncPlayManager = syncPlayManager;
        _logger = logger;
    }

    private static Configuration.PluginConfiguration Config => Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration();

    /// <summary>Plugin version, enabled features and client-relevant settings.</summary>
    /// <returns>Info object.</returns>
    [HttpGet("Info")]
    [Produces(MediaTypeNames.Application.Json)]
    public ActionResult GetInfo()
    {
        var c = Config;
        var features = new List<string> { "userSettings" };
        if (c.EnableTrailers)
        {
            features.Add("trailers");
            if (TrailerDownloads.Enabled)
            {
                features.Add("trailerFiles");
            }
        }

        if (c.EnableCalendar)
        {
            features.Add("calendar");
        }

        features.Add("publicImage");
        if (c.EnableStats)
        {
            features.Add("stats");
        }

        features.Add("offlinePlayback");
        if (c.EnableChat)
        {
            features.Add("chat");
        }

        var v = typeof(Plugin).Assembly.GetName().Version ?? new Version(1, 0, 0);
        return Json(new
        {
            version = v.ToString(3),
            features,
            discordClientId = string.IsNullOrWhiteSpace(c.DiscordClientId) ? Configuration.PluginConfiguration.DefaultDiscordClientId : c.DiscordClientId.Trim(),
            jellyseerrUrl = c.JellyseerrUrl ?? string.Empty
        });
    }

    /// <summary>Gets the calling user's stored client settings.</summary>
    /// <returns>The settings object, or {} if none are stored.</returns>
    [HttpGet("UserSettings")]
    [Produces(MediaTypeNames.Application.Json)]
    public async Task<ActionResult> GetUserSettings()
    {
        var user = CurrentUser();
        if (user is null)
        {
            return Unauthorized();
        }

        var json = await _store.ReadSettingsAsync(user.Id).ConfigureAwait(false);
        return Content(json, MediaTypeNames.Application.Json, Encoding.UTF8);
    }

    /// <summary>Stores the calling user's client settings (any JSON object, at most 64 KB).</summary>
    /// <returns>No content.</returns>
    [HttpPost("UserSettings")]
    public async Task<ActionResult> PostUserSettings()
    {
        var user = CurrentUser();
        if (user is null)
        {
            return Unauthorized();
        }

        var (body, tooLarge) = await ReadBodyAsync(MaxSettingsBytes).ConfigureAwait(false);
        if (tooLarge)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge, new { error = "Settings are larger than 64 KB." });
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return BadRequest(new { error = "Body must be a JSON object." });
            }
        }
        catch (JsonException)
        {
            return BadRequest(new { error = "Body is not valid JSON." });
        }

        await _store.WriteSettingsAsync(user.Id, body).ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>Official trailers and teasers (YouTube) of a movie or series from TMDb.</summary>
    /// <param name="itemId">Movie, series, season or episode id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>List of trailers.</returns>
    [HttpGet("Trailers/{itemId}")]
    [Produces(MediaTypeNames.Application.Json)]
    public async Task<ActionResult> GetTrailers([FromRoute] Guid itemId, CancellationToken ct)
    {
        if (!Config.EnableTrailers)
        {
            return FeatureDisabled("trailers");
        }

        var user = CurrentUser();
        if (user is null)
        {
            return Unauthorized();
        }

        var item = _libraryManager.GetItemById<BaseItem>(itemId, user);
        if (item is null)
        {
            return NotFound(new { error = "Item not found." });
        }

        var trailers = (await _tmdb.GetTrailersAsync(item, ct).ConfigureAwait(false)).ToList();
        var (root, _) = TmdbService.RootOf(item);
        if (TrailerDownloads.Enabled && root is not null && _trailerFiles.File(root.Id) is not null)
        {
            // the copy on the server comes first; "Url" is a path on this server (needs the normal Authorization header)
            var info = _trailerFiles.Info(root.Id);
            trailers.Insert(0, new TrailerDto(info?.Name ?? "Trailer", "Server", info?.Key ?? string.Empty, SignedTrailerPath(root.Id), "Trailer", true, null));
        }

        return Json(trailers);
    }

    private static readonly byte[] TrailerSecret = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);

    private static string TrailerSignature(Guid rootId, long exp)
    {
        var mac = System.Security.Cryptography.HMACSHA256.HashData(TrailerSecret, Encoding.UTF8.GetBytes($"{rootId:N}|{exp}"));
        return Convert.ToHexString(mac).ToLowerInvariant();
    }

    /// <summary>A link to the stored trailer that works without login for 6 hours (for players that cannot send headers).</summary>
    private static string SignedTrailerPath(Guid rootId)
    {
        var exp = DateTimeOffset.UtcNow.AddHours(6).ToUnixTimeSeconds();
        return $"/Flimmer/Trailers/{rootId:N}/Play?exp={exp}&sig={TrailerSignature(rootId, exp)}";
    }

    /// <summary>Plays a stored trailer through a signed link from the trailer list.</summary>
    /// <param name="rootId">Movie or series id.</param>
    /// <param name="exp">Expiry (Unix seconds).</param>
    /// <param name="sig">Signature.</param>
    /// <returns>The MP4 file (supports range requests).</returns>
    [HttpGet("Trailers/{rootId}/Play")]
    [AllowAnonymous]
    [Produces("video/mp4")]
    public ActionResult PlayTrailer([FromRoute] Guid rootId, [FromQuery] long exp, [FromQuery] string? sig)
    {
        if (!Config.EnableTrailers || exp < DateTimeOffset.UtcNow.ToUnixTimeSeconds() || sig is null
            || !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(sig), Encoding.ASCII.GetBytes(TrailerSignature(rootId, exp))))
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        var file = _trailerFiles.File(rootId);
        return file is null ? NotFound() : PhysicalFile(file, "video/mp4", enableRangeProcessing: true);
    }

    /// <summary>The trailer file stored on the server for a movie or series (when trailers are downloaded).</summary>
    /// <param name="itemId">Movie, series, season or episode id.</param>
    /// <returns>The MP4 file (supports range requests).</returns>
    [HttpGet("Trailers/{itemId}/File")]
    [Produces("video/mp4")]
    public ActionResult GetTrailerFile([FromRoute] Guid itemId)
    {
        if (!Config.EnableTrailers)
        {
            return FeatureDisabled("trailers");
        }

        var user = CurrentUser();
        if (user is null)
        {
            return Unauthorized();
        }

        var item = _libraryManager.GetItemById<BaseItem>(itemId, user);
        var (root, _) = item is null ? (null, false) : TmdbService.RootOf(item);
        var file = root is null ? null : _trailerFiles.File(root.Id);
        if (file is null)
        {
            return NotFound(new { error = "No trailer on the server." });
        }

        return PhysicalFile(file, "video/mp4", enableRangeProcessing: true);
    }

    /// <summary>State of the trailer downloads (admin page).</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Mode, yt-dlp version, count, size, folder and the latest problems.</returns>
    [HttpGet("Trailers/Status")]
    [Authorize(Policy = "RequiresElevation")]
    [Produces(MediaTypeNames.Application.Json)]
    public async Task<ActionResult> GetTrailerStatus(CancellationToken ct)
    {
        var (count, bytes) = _trailerFiles.Stats();
        var problems = Directory.EnumerateDirectories(_trailerFiles.Folder)
            .Select(d => Guid.TryParseExact(Path.GetFileName(d), "N", out var id) ? _trailerFiles.Info(id) : null)
            .Where(i => i?.Failed is not null)
            .OrderByDescending(i => i!.CheckedUtc)
            .Take(5)
            .Select(i => new { title = i!.Title, error = i.Failed });
        return Json(new
        {
            mode = Config.TrailerMode,
            ytDlp = await _trailerFiles.YtDlpVersionAsync(ct).ConfigureAwait(false),
            ytDlpPath = _trailerFiles.YtDlp(),
            deno = await _trailerFiles.DenoVersionAsync(ct).ConfigureAwait(false),
            installing = _trailerFiles.Installing,
            installError = _trailerFiles.InstallError,
            count,
            bytes,
            folder = _trailerFiles.Folder,
            problems,
        });
    }

    /// <summary>Starts downloading the official yt-dlp and deno into the plugin folder (admin button); progress via Trailers/Status.</summary>
    /// <returns>202 when started, 409 when a download is already running.</returns>
    [HttpPost("Trailers/YtDlp")]
    [Authorize(Policy = "RequiresElevation")]
    public ActionResult InstallYtDlp()
    {
        return _trailerFiles.StartInstall() ? Accepted() : Conflict(new { error = "Download already running." });
    }

    /// <summary>Loads the trailer of one title right away (admin, for testing).</summary>
    /// <param name="itemId">Movie or series id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Whether a trailer is there now, plus the stored info.</returns>
    [HttpPost("Trailers/{itemId}/Download")]
    [Authorize(Policy = "RequiresElevation")]
    [Produces(MediaTypeNames.Application.Json)]
    public async Task<ActionResult> DownloadTrailerNow([FromRoute] Guid itemId, CancellationToken ct)
    {
        if (!TrailerDownloads.Enabled)
        {
            return BadRequest(new { error = "Trailer mode is not \"download\"." });
        }

        var item = _libraryManager.GetItemById(itemId);
        var (root, _) = item is null ? (null, false) : TmdbService.RootOf(item);
        if (root is null)
        {
            return NotFound(new { error = "Item not found." });
        }

        // not tied to the request: a closed browser tab must not cut the download off
        _ = ct;
        await _trailerFiles.EnsureAsync(root, true, CancellationToken.None).ConfigureAwait(false);
        return Json(new { downloaded = _trailerFiles.File(root.Id) is not null, info = _trailerFiles.Info(root.Id) });
    }

    /// <summary>Recent and upcoming episodes of the series in the calling user's libraries.</summary>
    /// <param name="start">First day (yyyy-MM-dd), default today - 7.</param>
    /// <param name="end">Last day (yyyy-MM-dd), default today + configured days; at most 90 days after start.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>List of calendar entries.</returns>
    [HttpGet("Calendar")]
    [Produces(MediaTypeNames.Application.Json)]
    public async Task<ActionResult> GetCalendar([FromQuery] string? start, [FromQuery] string? end, CancellationToken ct)
    {
        var c = Config;
        if (!c.EnableCalendar)
        {
            return FeatureDisabled("calendar");
        }

        var user = CurrentUser();
        if (user is null)
        {
            return Unauthorized();
        }

        var today = DateTime.UtcNow.Date;
        var from = today.AddDays(-7);
        var to = today.AddDays(Math.Clamp(c.CalendarDaysAhead, 1, MaxCalendarDays));
        if (!string.IsNullOrEmpty(start))
        {
            if (!TryParseDay(start, out from))
            {
                return BadRequest(new { error = "start must be yyyy-MM-dd." });
            }

            if (string.IsNullOrEmpty(end))
            {
                to = from.AddDays(Math.Clamp(c.CalendarDaysAhead, 1, MaxCalendarDays) + 7);
            }
        }

        if (!string.IsNullOrEmpty(end) && !TryParseDay(end, out to))
        {
            return BadRequest(new { error = "end must be yyyy-MM-dd." });
        }

        if (to < from)
        {
            return BadRequest(new { error = "end is before start." });
        }

        if ((to - from).TotalDays > MaxCalendarDays)
        {
            to = from.AddDays(MaxCalendarDays);
        }

        var allSeries = _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = new[] { BaseItemKind.Series },
            Recursive = true,
            IsVirtualItem = false
        }).OfType<Series>().ToList();

        // Series that ended long before the range cannot have episodes in it: skip them without asking TMDb.
        var candidates = allSeries
            .Where(s => !(s.Status == SeriesStatus.Ended && s.EndDate.HasValue && s.EndDate.Value.Date < from))
            .ToList();

        var results = new List<CalendarEntry>();
        var resultLock = new object();
        using var gate = new SemaphoreSlim(4);
        var tasks = candidates.Select(async series =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var entries = await CalendarForSeriesAsync(series, user, from, to, ct).ConfigureAwait(false);
                lock (resultLock)
                {
                    results.AddRange(entries);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Flimmer: calendar for {Series} failed", series.Name);
            }
            finally
            {
                gate.Release();
            }
        });
        await Task.WhenAll(tasks).ConfigureAwait(false);

        var sorted = results
            .OrderBy(e => e.AirDate, StringComparer.Ordinal)
            .ThenBy(e => e.SeriesName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.SeasonNumber)
            .ThenBy(e => e.EpisodeNumber)
            .ToList();
        return Json(sorted);
    }

    /// <summary>Title, subtitle and a public poster URL of an item, for Discord Rich Presence.</summary>
    /// <param name="itemId">Item id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Public image info.</returns>
    [HttpGet("PublicImage/{itemId}")]
    [Produces(MediaTypeNames.Application.Json)]
    public async Task<ActionResult> GetPublicImage([FromRoute] Guid itemId, CancellationToken ct)
    {
        var user = CurrentUser();
        if (user is null)
        {
            return Unauthorized();
        }

        var item = _libraryManager.GetItemById<BaseItem>(itemId, user);
        if (item is null)
        {
            return NotFound(new { error = "Item not found." });
        }

        string title;
        string? subtitle;
        switch (item)
        {
            case Episode e:
                title = e.SeriesName ?? e.Series?.Name ?? e.Name;
                subtitle = EpisodeLabel(e);
                break;
            case Season s:
                title = s.SeriesName ?? s.Series?.Name ?? s.Name;
                subtitle = s.Name;
                break;
            default:
                title = item.Name;
                subtitle = item.ProductionYear?.ToString(CultureInfo.InvariantCulture);
                break;
        }

        string? posterUrl = null;
        try
        {
            posterUrl = await _tmdb.GetPosterUrlAsync(item, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Flimmer: poster lookup for {Item} failed", item.Name);
        }

        return Json(new
        {
            title,
            subtitle,
            posterUrl,
            type = item.GetBaseItemKind().ToString()
        });
    }

    /// <summary>Watch statistics of the calling user.</summary>
    /// <returns>Stats object.</returns>
    [HttpGet("Stats")]
    [Produces(MediaTypeNames.Application.Json)]
    public async Task<ActionResult> GetStats()
    {
        if (!Config.EnableStats)
        {
            return FeatureDisabled("stats");
        }

        var user = CurrentUser();
        if (user is null)
        {
            return Unauthorized();
        }

        var played = _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = new[] { BaseItemKind.Movie, BaseItemKind.Episode },
            Recursive = true,
            IsPlayed = true,
            IsVirtualItem = false
        });
        var userData = played.Count == 0 ? new Dictionary<Guid, UserItemData>() : _userDataManager.GetUserDataBatch(played, user);

        double totalHours = 0;
        int movies = 0, episodes = 0;
        var byGenre = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var byMonth = new SortedDictionary<string, double>(StringComparer.Ordinal);
        var bySeries = new Dictionary<Guid, (string Name, double Hours)>();
        var seriesCache = new Dictionary<Guid, BaseItem?>();

        foreach (var item in played)
        {
            userData.TryGetValue(item.Id, out var data);
            var count = Math.Max(data?.PlayCount ?? 1, 1);
            var hours = (item.RunTimeTicks ?? 0) * (double)count / TicksPerHour;
            totalHours += hours;

            string[] genres = item.Genres ?? Array.Empty<string>();
            if (item is Episode ep)
            {
                episodes++;
                if (!seriesCache.TryGetValue(ep.SeriesId, out var series))
                {
                    series = ep.SeriesId == Guid.Empty ? null : _libraryManager.GetItemById(ep.SeriesId);
                    seriesCache[ep.SeriesId] = series;
                }

                if (genres.Length == 0 && series is not null)
                {
                    genres = series.Genres ?? Array.Empty<string>();
                }

                if (ep.SeriesId != Guid.Empty)
                {
                    var name = series?.Name ?? ep.SeriesName ?? "?";
                    bySeries[ep.SeriesId] = bySeries.TryGetValue(ep.SeriesId, out var cur) ? (cur.Name, cur.Hours + hours) : (name, hours);
                }
            }
            else
            {
                movies++;
            }

            foreach (var g in genres.Where(g => !string.IsNullOrWhiteSpace(g)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                byGenre[g] = byGenre.GetValueOrDefault(g) + hours;
            }

            if (data?.LastPlayedDate is DateTime last)
            {
                var month = last.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                byMonth[month] = byMonth.GetValueOrDefault(month) + hours;
            }
        }

        var offline = await _store.ReadOfflineAsync(user.Id).ConfigureAwait(false);
        var offlineHours = offline.Sum(s => Math.Max(s.WatchedTicks, 0)) / TicksPerHour;

        return Json(new
        {
            totalHours = Round(totalHours),
            moviesWatched = movies,
            episodesWatched = episodes,
            byGenre = byGenre.OrderByDescending(kv => kv.Value).Select(kv => new { name = kv.Key, hours = Round(kv.Value) }),
            byMonth = byMonth.Select(kv => new { month = kv.Key, hours = Round(kv.Value) }),
            topSeries = bySeries.OrderByDescending(kv => kv.Value.Hours).Take(10)
                .Select(kv => new { id = kv.Key.ToString("N"), name = kv.Value.Name, hours = Round(kv.Value.Hours) }),
            offlineHours = Round(offlineHours),
            offlineSessions = offline.Count
        });
    }

    /// <summary>
    /// Records sessions the client watched while offline (for the activity log and stats).
    /// Does not change progress: the client reports progress itself through the normal Jellyfin API.
    /// </summary>
    /// <returns>How many sessions were new.</returns>
    [HttpPost("OfflinePlayback")]
    [Produces(MediaTypeNames.Application.Json)]
    public async Task<ActionResult> PostOfflinePlayback()
    {
        var user = CurrentUser();
        if (user is null)
        {
            return Unauthorized();
        }

        var (body, tooLarge) = await ReadBodyAsync(MaxOfflineBytes).ConfigureAwait(false);
        if (tooLarge)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge, new { error = "Too many sessions in one request." });
        }

        List<OfflineSession>? sessions;
        try
        {
            sessions = JsonSerializer.Deserialize<List<OfflineSession>>(body, FlimmerStore.JsonOptions);
        }
        catch (JsonException ex)
        {
            return BadRequest(new { error = "Body must be a JSON array of sessions: " + ex.Message });
        }

        if (sessions is null)
        {
            return BadRequest(new { error = "Body must be a JSON array of sessions." });
        }

        var valid = new List<OfflineSession>();
        foreach (var s in sessions)
        {
            if (s is null || s.ItemId == Guid.Empty || s.StartedUtc == default)
            {
                continue;
            }

            s.StartedUtc = AsUtc(s.StartedUtc);
            s.EndedUtc = s.EndedUtc == default ? s.StartedUtc : AsUtc(s.EndedUtc);
            if (s.EndedUtc < s.StartedUtc)
            {
                s.EndedUtc = s.StartedUtc;
            }

            s.WatchedTicks = Math.Max(0, s.WatchedTicks);
            s.PositionTicks = Math.Max(0, s.PositionTicks);
            valid.Add(s);
        }

        var added = await _store.AppendOfflineAsync(user.Id, valid).ConfigureAwait(false);
        foreach (var s in added)
        {
            var item = _libraryManager.GetItemById<BaseItem>(s.ItemId, user);
            var title = item is null ? "einen nicht mehr vorhandenen Titel" : DisplayTitle(item);
            var minutes = (int)Math.Round(s.WatchedTicks / (double)TimeSpan.TicksPerMinute);
            var name = $"{user.Username} hat offline {title} geschaut";
            if (name.Length > 500)
            {
                name = name[..500];
            }

            var log = new ActivityLog(name, "FlimmerOfflinePlayback", user.Id)
            {
                ItemId = s.ItemId.ToString("N"),
                ShortOverview = string.Format(
                    CultureInfo.GetCultureInfo("de-DE"),
                    "{0} Min. offline geschaut am {1:dd.MM.yyyy} um {1:HH:mm} Uhr{2}",
                    minutes,
                    s.StartedUtc.ToLocalTime(),
                    s.Played ? " (zu Ende)" : string.Empty),
                Overview = "Mit Flimmer offline geschaut und nachträglich mit dem Server abgeglichen."
            };
            try
            {
                await _activityManager.CreateAsync(log).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Flimmer: could not write activity log entry");
            }
        }

        return Json(new { accepted = added.Count });
    }

    /// <summary>Chat messages of a SyncPlay group the calling user is in.</summary>
    /// <param name="groupId">SyncPlay group id.</param>
    /// <param name="since">Only messages with a greater id (default 0 = all).</param>
    /// <returns>Messages, oldest first.</returns>
    [HttpGet("Chat/{groupId}")]
    [Produces(MediaTypeNames.Application.Json)]
    public ActionResult GetChat([FromRoute] Guid groupId, [FromQuery] long? since)
    {
        if (!Config.EnableChat)
        {
            return FeatureDisabled("chat");
        }

        var user = CurrentUser();
        if (user is null)
        {
            return Unauthorized();
        }

        var denied = CheckGroupMember(user, groupId, out _);
        if (denied is not null)
        {
            return denied;
        }

        return Json(_chat.Get(groupId, Math.Max(since ?? 0, 0)));
    }

    /// <summary>Posts a chat message to a SyncPlay group the calling user is in.</summary>
    /// <param name="groupId">SyncPlay group id.</param>
    /// <returns>The stored message.</returns>
    [HttpPost("Chat/{groupId}")]
    [Produces(MediaTypeNames.Application.Json)]
    public async Task<ActionResult> PostChat([FromRoute] Guid groupId)
    {
        if (!Config.EnableChat)
        {
            return FeatureDisabled("chat");
        }

        var user = CurrentUser();
        if (user is null)
        {
            return Unauthorized();
        }

        var (body, tooLarge) = await ReadBodyAsync(MaxChatBodyBytes).ConfigureAwait(false);
        if (tooLarge)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge, new { error = "Message is too large." });
        }

        string? raw = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return BadRequest(new { error = "Body must be a JSON object { \"text\": \"...\" }." });
            }

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (string.Equals(prop.Name, "text", StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.String)
                {
                    raw = prop.Value.GetString();
                }
            }
        }
        catch (JsonException)
        {
            return BadRequest(new { error = "Body is not valid JSON." });
        }

        var text = ChatService.CleanText(raw);
        if (text.Length == 0)
        {
            return BadRequest(new { error = "Text is empty." });
        }

        var denied = CheckGroupMember(user, groupId, out var group);
        if (denied is not null)
        {
            return denied;
        }

        var msg = _chat.Add(groupId, user.Id, user.Username, text);
        NotifyGroup(group!, user.Id, msg);
        return Json(msg);
    }

    private async Task<IReadOnlyList<CalendarEntry>> CalendarForSeriesAsync(Series series, User user, DateTime from, DateTime to, CancellationToken ct)
    {
        var schedule = await _tmdb.GetScheduleAsync(series, ct).ConfigureAwait(false);
        if (schedule is null)
        {
            return Array.Empty<CalendarEntry>();
        }

        var inRange = schedule.Episodes
            .Where(e => e.AirDate.HasValue && e.AirDate.Value.Date >= from && e.AirDate.Value.Date <= to)
            .ToList();
        if (inRange.Count == 0)
        {
            return Array.Empty<CalendarEntry>();
        }

        var local = _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = new[] { BaseItemKind.Episode },
            AncestorIds = new[] { series.Id },
            Recursive = true,
            IsVirtualItem = false
        }).OfType<Episode>();
        var localMap = new Dictionary<(int, int), Guid>();
        foreach (var e in local)
        {
            if (e.ParentIndexNumber is int s && e.IndexNumber is int n)
            {
                localMap.TryAdd((s, n), e.Id);
                if (e.IndexNumberEnd is int endN)
                {
                    for (var i = n + 1; i <= endN; i++)
                    {
                        localMap.TryAdd((s, i), e.Id);
                    }
                }
            }
        }

        var poster = string.IsNullOrEmpty(schedule.Title.PosterPath) ? null : TmdbService.PosterBase + schedule.Title.PosterPath;
        return inRange.Select(e =>
        {
            var has = localMap.TryGetValue((e.SeasonNumber, e.EpisodeNumber), out var localId);
            return new CalendarEntry(
                series.Id.ToString("N"),
                series.Name,
                e.SeasonNumber,
                e.EpisodeNumber,
                e.Name,
                e.AirDate!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                e.Overview,
                has,
                has ? localId.ToString("N") : null,
                poster);
        }).ToList();
    }

    private static string? EpisodeLabel(Episode e)
    {
        var name = e.Name;
        if (e.ParentIndexNumber is int s && e.IndexNumber is int n)
        {
            var num = string.Format(CultureInfo.InvariantCulture, "S{0}:E{1}", s, n);
            return string.IsNullOrEmpty(name) ? num : num + " · " + name;
        }

        return name;
    }

    private static string DisplayTitle(BaseItem item)
    {
        return item switch
        {
            Episode e => $"{e.SeriesName ?? e.Series?.Name} {EpisodeLabel(e)}".Trim(),
            _ => item.ProductionYear is int y && !item.Name.Contains($"({y})", StringComparison.Ordinal) ? $"{item.Name} ({y})" : item.Name
        };
    }

    private static bool TryParseDay(string s, out DateTime day)
        => DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);

    private static DateTime AsUtc(DateTime d)
        => d.Kind switch
        {
            DateTimeKind.Utc => d,
            DateTimeKind.Local => d.ToUniversalTime(),
            _ => DateTime.SpecifyKind(d, DateTimeKind.Utc)
        };

    private static double Round(double v) => Math.Round(v, 2);

    private static JsonResult Json(object value) => new(value, FlimmerStore.JsonOptions);

    private ObjectResult FeatureDisabled(string feature)
        => NotFound(new { error = $"Feature '{feature}' is disabled on this server." });

    /// <summary>Null if the user is a participant of the SyncPlay group, otherwise the error result.</summary>
    private ActionResult? CheckGroupMember(User user, Guid groupId, out MediaBrowser.Model.SyncPlay.GroupInfoDto? group)
    {
        group = null;
        var session = CurrentSession(user);
        if (session is not null)
        {
            group = _syncPlayManager.GetGroup(session, groupId);
        }

        if (group is null)
        {
            return NotFound(new { error = "SyncPlay group not found." });
        }

        if (!group.Participants.Contains(user.Username, StringComparer.OrdinalIgnoreCase))
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "You are not in this SyncPlay group." });
        }

        return null;
    }

    /// <summary>
    /// Best effort: shows the message as a Jellyfin "DisplayMessage" on the other sessions of the group's users
    /// (e.g. jellyfin-web, which has no chat of its own). Flimmer clients poll the chat anyway.
    /// </summary>
    private void NotifyGroup(MediaBrowser.Model.SyncPlay.GroupInfoDto group, Guid senderId, ChatMessage msg)
    {
        try
        {
            var names = new HashSet<string>(group.Participants, StringComparer.OrdinalIgnoreCase);
            var ownDevice = ClaimValue("Jellyfin-DeviceId");
            var targets = _sessionManager.Sessions
                .Where(s => s.IsActive && !s.UserId.Equals(Guid.Empty) && names.Contains(s.UserName ?? string.Empty))
                .Where(s => !(s.UserId.Equals(senderId) && string.Equals(s.DeviceId, ownDevice, StringComparison.Ordinal)))
                .Where(s => s.SessionControllers.Any(c => c.IsSessionActive))
                .Select(s => s.Id)
                .ToList();
            if (targets.Count == 0)
            {
                return;
            }

            var command = new MessageCommand
            {
                Header = msg.UserName,
                Text = msg.Text,
                TimeoutMs = 8000
            };
            foreach (var id in targets)
            {
                _ = SendQuietlyAsync(id, command);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Flimmer: chat notification failed");
        }
    }

    private async Task SendQuietlyAsync(string sessionId, MessageCommand command)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await _sessionManager.SendMessageCommand(null!, sessionId, command, cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Flimmer: chat notification to session {Session} failed", sessionId);
        }
    }

    /// <summary>The calling device's session (or any active session of the user).</summary>
    private SessionInfo? CurrentSession(User user)
    {
        var device = ClaimValue("Jellyfin-DeviceId");
        var mine = _sessionManager.Sessions.Where(s => s.UserId.Equals(user.Id)).ToList();
        return mine.FirstOrDefault(s => string.Equals(s.DeviceId, device, StringComparison.Ordinal))
            ?? mine.OrderByDescending(s => s.LastActivityDate).FirstOrDefault();
    }

    private string? ClaimValue(string type)
        => User.Claims.FirstOrDefault(c => string.Equals(c.Type, type, StringComparison.OrdinalIgnoreCase))?.Value;

    private User? CurrentUser()
    {
        var claim = User.Claims.FirstOrDefault(c => string.Equals(c.Type, "Jellyfin-UserId", StringComparison.OrdinalIgnoreCase))?.Value;
        return Guid.TryParse(claim, out var id) && id != Guid.Empty ? _userManager.GetUserById(id) : null;
    }

    private async Task<(string Body, bool TooLarge)> ReadBodyAsync(int maxBytes)
    {
        if (Request.ContentLength is long len && len > maxBytes)
        {
            return (string.Empty, true);
        }

        using var ms = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await Request.Body.ReadAsync(buffer, HttpContext.RequestAborted).ConfigureAwait(false)) > 0)
        {
            ms.Write(buffer, 0, read);
            if (ms.Length > maxBytes)
            {
                return (string.Empty, true);
            }
        }

        return (Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length), false);
    }

    /// <summary>One calendar row.</summary>
    /// <param name="SeriesId">Jellyfin series id.</param>
    /// <param name="SeriesName">Series name.</param>
    /// <param name="SeasonNumber">Season.</param>
    /// <param name="EpisodeNumber">Episode.</param>
    /// <param name="EpisodeName">Episode title.</param>
    /// <param name="AirDate">Air date (yyyy-MM-dd).</param>
    /// <param name="Overview">Description.</param>
    /// <param name="InLibrary">Whether the episode file exists.</param>
    /// <param name="EpisodeId">Jellyfin episode id if in the library.</param>
    /// <param name="PosterUrl">Public TMDb poster URL.</param>
    public sealed record CalendarEntry(
        string SeriesId,
        string SeriesName,
        int SeasonNumber,
        int EpisodeNumber,
        string? EpisodeName,
        string AirDate,
        string? Overview,
        bool InLibrary,
        string? EpisodeId,
        string? PosterUrl);
}
