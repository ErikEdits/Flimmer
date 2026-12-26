using System.Text.Json.Serialization;

namespace Flimmer.Core;

// Subset of the Jellyfin API DTOs that the client uses. Property names match the server JSON (PascalCase).

public sealed class PublicSystemInfo
{
    public string? ServerName { get; set; }
    public string? Version { get; set; }
    public string? Id { get; set; }
    public string? LocalAddress { get; set; }
    public bool StartupWizardCompleted { get; set; }
}

public sealed class UserDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? ServerId { get; set; }
    public string? PrimaryImageTag { get; set; }
    public UserPolicy? Policy { get; set; }
}

public sealed class UserPolicy
{
    public bool IsAdministrator { get; set; }
    public bool EnableLiveTvManagement { get; set; }
    public bool EnableContentDownloading { get; set; } = true;
}

public sealed class AuthResult
{
    public UserDto? User { get; set; }
    public string? AccessToken { get; set; }
    public string? ServerId { get; set; }
}

public sealed class QuickConnectResult
{
    public bool Authenticated { get; set; }
    public string Secret { get; set; } = "";
    public string Code { get; set; } = "";
}

public sealed class ItemsResult
{
    public List<BaseItem> Items { get; set; } = new();
    public int TotalRecordCount { get; set; }
}

public sealed class UserItemData
{
    public long PlaybackPositionTicks { get; set; }
    public int PlayCount { get; set; }
    public bool IsFavorite { get; set; }
    public bool Played { get; set; }
    public double? PlayedPercentage { get; set; }
    public int? UnplayedItemCount { get; set; }
    public DateTime? LastPlayedDate { get; set; }
    public double? Rating { get; set; }
}

public sealed class NameIdPair
{
    public string Name { get; set; } = "";
    public string Id { get; set; } = "";
}

public sealed class PersonInfo
{
    public string Name { get; set; } = "";
    public string Id { get; set; } = "";
    public string? Role { get; set; }
    public string? Type { get; set; }
    public string? PrimaryImageTag { get; set; }
}

public sealed class ChapterInfo
{
    public long StartPositionTicks { get; set; }
    public string? Name { get; set; }
    public string? ImageTag { get; set; }
}

public sealed class MediaStream
{
    public string? Codec { get; set; }
    public string? Language { get; set; }
    public string? DisplayTitle { get; set; }
    public string? Title { get; set; }
    public string Type { get; set; } = ""; // Video, Audio, Subtitle
    public int Index { get; set; }
    public bool IsDefault { get; set; }
    public bool IsForced { get; set; }
    public bool IsExternal { get; set; }
    public bool IsTextSubtitleStream { get; set; }
    public string? DeliveryUrl { get; set; }
    public string? DeliveryMethod { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public int? Channels { get; set; }
    public string? ChannelLayout { get; set; }
    public long? BitRate { get; set; }
    public string? VideoRange { get; set; }
    public string? VideoRangeType { get; set; }
    public string? Profile { get; set; }
}

public sealed class MediaSource
{
    public string Id { get; set; } = "";
    public string? Name { get; set; }
    public string? Path { get; set; }
    public string? Container { get; set; }
    public long? Size { get; set; }
    public long? Bitrate { get; set; }
    public long? RunTimeTicks { get; set; }
    public bool SupportsDirectPlay { get; set; }
    public bool SupportsDirectStream { get; set; }
    public bool SupportsTranscoding { get; set; }
    public string? TranscodingUrl { get; set; }
    public string? LiveStreamId { get; set; }
    public bool IsInfiniteStream { get; set; }
    public List<MediaStream> MediaStreams { get; set; } = new();
    public int? DefaultAudioStreamIndex { get; set; }
    public int? DefaultSubtitleStreamIndex { get; set; }
}

public sealed class PlaybackInfoResponse
{
    public List<MediaSource> MediaSources { get; set; } = new();
    public string? PlaySessionId { get; set; }
    public string? ErrorCode { get; set; }
}

public sealed class MediaSegment
{
    public string Id { get; set; } = "";
    public string ItemId { get; set; } = "";
    public string Type { get; set; } = ""; // Intro, Outro, Recap, Preview, Commercial
    public long StartTicks { get; set; }
    public long EndTicks { get; set; }
}

public sealed class MediaSegmentsResult
{
    public List<MediaSegment> Items { get; set; } = new();
}

public sealed class TrickplayInfo
{
    public int Width { get; set; }
    public int Height { get; set; }
    public int TileWidth { get; set; }
    public int TileHeight { get; set; }
    public int ThumbnailCount { get; set; }
    public int Interval { get; set; }
}

public sealed class BaseItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? ServerId { get; set; }
    public string Type { get; set; } = ""; // Movie, Series, Season, Episode, BoxSet, CollectionFolder, MusicAlbum, Audio, ...
    public string? CollectionType { get; set; }
    public string? Overview { get; set; }
    public string? OriginalTitle { get; set; }
    public int? ProductionYear { get; set; }
    public DateTime? PremiereDate { get; set; }
    public DateTime? DateCreated { get; set; }
    public DateTime? EndDate { get; set; }
    public string? OfficialRating { get; set; }
    public double? CommunityRating { get; set; }
    public double? CriticRating { get; set; }
    public long? RunTimeTicks { get; set; }
    public List<string> Genres { get; set; } = new();
    public List<string> Tags { get; set; } = new();
    public List<string> Taglines { get; set; } = new();
    public List<NameIdPair> Studios { get; set; } = new();
    public List<PersonInfo> People { get; set; } = new();
    public List<ChapterInfo> Chapters { get; set; } = new();
    public List<MediaSource> MediaSources { get; set; } = new();
    public List<MediaStream> MediaStreams { get; set; } = new();
    public Dictionary<string, string> ImageTags { get; set; } = new();
    public List<string> BackdropImageTags { get; set; } = new();
    public List<string>? ParentBackdropImageTags { get; set; }
    public string? ParentBackdropItemId { get; set; }
    public string? ParentThumbItemId { get; set; }
    public string? ParentThumbImageTag { get; set; }
    public string? SeriesPrimaryImageTag { get; set; }
    public Dictionary<string, string> ProviderIds { get; set; } = new();
    public List<MediaUrl>? RemoteTrailers { get; set; }
    public UserItemData? UserData { get; set; }
    public string? SeriesId { get; set; }
    public string? SeriesName { get; set; }
    public string? SeasonId { get; set; }
    public string? SeasonName { get; set; }
    public string? ParentId { get; set; }
    public int? IndexNumber { get; set; }
    public int? IndexNumberEnd { get; set; }
    public int? ParentIndexNumber { get; set; }
    public int? ChildCount { get; set; }
    public int? RecursiveItemCount { get; set; }
    public string? Status { get; set; }
    public string? Album { get; set; }
    public string? AlbumId { get; set; }
    public List<string>? Artists { get; set; }
    public string? AlbumArtist { get; set; }
    public string? AlbumPrimaryImageTag { get; set; }
    public List<NameIdPair>? ArtistItems { get; set; }
    public List<NameIdPair>? AlbumArtists { get; set; }
    public bool? HasLyrics { get; set; }
    public string? PodcastFeed { get; set; }
    // photos
    public string? CameraMake { get; set; }
    public string? CameraModel { get; set; }
    public double? ExposureTime { get; set; }
    public double? FocalLength { get; set; }
    public double? Aperture { get; set; }
    public int? IsoSpeedRating { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string? Path { get; set; }
    public string? Container { get; set; }
    public double? PrimaryImageAspectRatio { get; set; }
    // live TV
    public string? ChannelName { get; set; }
    public string? ChannelNumber { get; set; }
    public string? Number { get; set; }
    public string? ChannelPrimaryImageTag { get; set; }
    public BaseItem? CurrentProgram { get; set; }
    public DateTime? StartDate { get; set; }
    public string? EpisodeTitle { get; set; }
    public string? TimerId { get; set; }
    public string? SeriesTimerId { get; set; }
    public bool? IsLive { get; set; }
    public bool? IsNews { get; set; }
    public bool? IsKids { get; set; }
    public bool? IsSports { get; set; }
    public bool? IsMovie { get; set; }
    [JsonPropertyName("IsSeries")] public bool? IsSeriesProgram { get; set; }
    public string? ChannelId { get; set; }
    public bool? IsFolder { get; set; }
    public string? MediaType { get; set; }
    public string? LocationType { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public Dictionary<string, Dictionary<string, TrickplayInfo>>? Trickplay { get; set; }

    [JsonIgnore] public bool IsEpisode => Type == "Episode";
    [JsonIgnore] public bool IsSeries => Type == "Series";
    [JsonIgnore] public bool IsPlayable => Type is "Movie" or "Episode" or "Video" or "MusicVideo" or "Audio" or "Trailer" or "TvChannel" or "Recording";

    [JsonIgnore]
    public string EpisodeLabel => IsEpisode
        ? $"S{ParentIndexNumber ?? 0}:E{IndexNumber ?? 0}"
        : "";

    [JsonIgnore]
    public string RuntimeText
    {
        get
        {
            if (RunTimeTicks is not long t || t <= 0) return "";
            var ts = TimeSpan.FromTicks(t);
            return ts.TotalHours >= 1 ? $"{(int)ts.TotalHours} Std. {ts.Minutes} Min." : $"{Math.Max(1, ts.Minutes)} Min.";
        }
    }

    [JsonIgnore]
    public double ProgressPercent
    {
        get
        {
            if (UserData?.PlayedPercentage is double p) return p;
            if (UserData is { } u && RunTimeTicks is long r && r > 0) return 100.0 * u.PlaybackPositionTicks / r;
            return 0;
        }
    }

    [JsonIgnore] public bool HasProgress => ProgressPercent > 0.5 && UserData?.Played != true;
    [JsonIgnore] public bool IsPlayed => UserData?.Played == true;

    // Filled by the client (resolved image urls, offline paths)
    [JsonIgnore] public string? PosterUrl { get; set; }
    [JsonIgnore] public string? ThumbUrl { get; set; }
    [JsonIgnore] public string? BackdropUrl { get; set; }
    [JsonIgnore] public string? Subtitle { get; set; }
    [JsonIgnore] public bool IsDownloaded { get; set; }
}

public sealed class LyricsDto
{
    public List<LyricLine> Lyrics { get; set; } = new();
}

public sealed class LyricLine
{
    public string Text { get; set; } = "";
    /// <summary>Start in ticks; null for unsynced lyrics.</summary>
    public long? Start { get; set; }
}

public sealed class MediaUrl
{
    public string? Url { get; set; }
    public string? Name { get; set; }
}

public sealed class SearchHint
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public int? ProductionYear { get; set; }
    public string? PrimaryImageTag { get; set; }
    public string? Series { get; set; }
}

public sealed class SearchHintResult
{
    public List<SearchHint> SearchHints { get; set; } = new();
    public int TotalRecordCount { get; set; }
}

public sealed class SessionInfo
{
    public string Id { get; set; } = "";
    public string? UserId { get; set; }
    public string? UserName { get; set; }
    public string? Client { get; set; }
    public string? DeviceId { get; set; }
    public string? DeviceName { get; set; }
    public BaseItem? NowPlayingItem { get; set; }
    public PlayState? PlayState { get; set; }
    public DateTime? LastActivityDate { get; set; }
    public DateTime? LastPlaybackCheckIn { get; set; }
}

public sealed class PlayState
{
    public long? PositionTicks { get; set; }
    public bool IsPaused { get; set; }
}

// ---- Flimmer Companion plugin DTOs (camelCase on the wire; deserialised case-insensitively) ----

public sealed class FlimmerInfo
{
    public string Version { get; set; } = "";
    public List<string> Features { get; set; } = new();
    public string? DiscordClientId { get; set; }
    public string? JellyseerrUrl { get; set; }
}

public sealed class FlimmerTrailer
{
    public string Name { get; set; } = "";
    public string Site { get; set; } = "";
    public string Key { get; set; } = "";
    public string Url { get; set; } = "";
    public string? Type { get; set; }
    public bool Official { get; set; }
    public string? Language { get; set; }
}

public sealed class FlimmerCalendarEntry
{
    public string? SeriesId { get; set; }
    public string SeriesName { get; set; } = "";
    public int SeasonNumber { get; set; }
    public int EpisodeNumber { get; set; }
    public string? EpisodeName { get; set; }
    public DateTime? AirDate { get; set; }
    public string? Overview { get; set; }
    public bool InLibrary { get; set; }
    public string? EpisodeId { get; set; }
    public string? PosterUrl { get; set; }
}

public sealed class FlimmerPublicImage
{
    public string? Title { get; set; }
    public string? Subtitle { get; set; }
    public string? PosterUrl { get; set; }
    public string? Type { get; set; }
}

public sealed class FlimmerStats
{
    public double TotalHours { get; set; }
    public int MoviesWatched { get; set; }
    public int EpisodesWatched { get; set; }
    public double OfflineHours { get; set; }
    public List<NameHours> ByGenre { get; set; } = new();
    public List<MonthHours> ByMonth { get; set; } = new();
    public List<NameHours> TopSeries { get; set; } = new();
}

public sealed class NameHours
{
    public string? Id { get; set; }
    public string Name { get; set; } = "";
    public double Hours { get; set; }
}

public sealed class MonthHours
{
    public string Month { get; set; } = "";
    public double Hours { get; set; }
}
