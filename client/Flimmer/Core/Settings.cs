using System.IO;

namespace Flimmer.Core;

/// <summary>Settings of this PC (not synced).</summary>
public sealed class DeviceSettings
{
    public string Language { get; set; } = "de";
    public string DeviceId { get; set; } = Guid.NewGuid().ToString("N");
    public bool MinimizeToTray { get; set; } = true;
    /// <summary>Start with Windows, hidden in the tray (so Discord also shows what is played in the browser).</summary>
    public bool StartWithWindows { get; set; } = true;
    public bool HardwareDecoding { get; set; } = true;
    public bool TvMode { get; set; }
    public int PosterSize { get; set; } = 160;
    public string LibraryView { get; set; } = "grid";
    public int ImageCacheMb { get; set; } = 500;
    public bool ForceOffline { get; set; }
    public string? DiscordClientId { get; set; }
    public string? JellyseerrUrl { get; set; }

    // Downloads
    public string DownloadFolder { get; set; } = Paths.DefaultDownloads;
    public double DownloadLimitGb { get; set; } = 100;
    public int MaxParallelDownloads { get; set; } = 2;
    public int BandwidthLimitKBs { get; set; } // 0 = unlimited
    public bool SkipMeteredConnections { get; set; } = true;
    public bool NotifyDownloadDone { get; set; } = true;

    // Sync
    /// <summary>"ask" = show a dialog on conflict, "furthest" = the further position wins.</summary>
    public string ConflictMode { get; set; } = "ask";
    public bool TrayHintShown { get; set; }

    public string? LastServerId { get; set; }
    public string? LastUserId { get; set; }
    public double WindowWidth { get; set; } = 1400;
    public double WindowHeight { get; set; } = 860;
    public bool WindowMaximized { get; set; }

    public static DeviceSettings Load() => Json.Load<DeviceSettings>(Paths.SettingsFile) ?? new DeviceSettings();
    public void Save() => Json.Save(Paths.SettingsFile, this);
}

/// <summary>Per-user preferences. Stored locally and synced to the server through the Flimmer Companion plugin.</summary>
public sealed class UserPrefs
{
    public long UpdatedUtcTicks { get; set; }

    // Languages / subtitles
    public string PreferredAudioLanguage { get; set; } = "";       // ISO 639-2, e.g. "jpn", "ger"; empty = server default
    public string PreferredSubtitleLanguage { get; set; } = "ger";
    public string SubtitleMode { get; set; } = "smart";             // smart, always, forced, none
    public int SubtitleSize { get; set; } = 46;
    public string SubtitleColor { get; set; } = "#FFFFFF";
    public string SubtitleBorderColor { get; set; } = "#000000";
    public double SubtitleBorderSize { get; set; } = 3;
    public bool SubtitleOverrideAssStyle { get; set; }

    // Buffering (the user's own wish: wait a bit before starting, then keep N seconds ahead)
    public int StartDelaySeconds { get; set; } = 5;
    public int BufferAheadSeconds { get; set; } = 120;
    public int BufferMaxMb { get; set; } = 1024;
    public bool PrefetchNextEpisode { get; set; } = true;
    /// <summary>Connections per streamed video (StreamBooster); 1 = one connection as before.</summary>
    public int StreamConnections { get; set; } = 4;

    // Playback
    public bool PreferDirectPlay { get; set; } = true;
    /// <summary>Cast: always let the server convert (for TVs that cannot play the original file).</summary>
    public bool CastAlwaysConvert { get; set; }
    public string? CastDeviceId { get; set; }
    public long MaxStreamingBitrate { get; set; } = 120_000_000;
    public bool AutoPlayNext { get; set; } = true;
    public int NextCountdownSeconds { get; set; } = 10;
    public string IntroMode { get; set; } = "button";               // button, auto, off
    public string CreditsMode { get; set; } = "button";             // button, auto, off
    public int StillWatchingAfter { get; set; } = 3;                 // episodes, 0 = off
    public double DefaultSpeed { get; set; } = 1.0;
    public int MaxVolume { get; set; } = 200;
    public bool NormalizeVolume { get; set; }
    public bool WheelVolume { get; set; } = true;
    public bool HdrToneMapping { get; set; } = true;
    public string AudioPassthrough { get; set; } = "";              // e.g. "ac3,eac3,dts-hd,truehd"
    public int AudioDelayMs { get; set; }
    public Dictionary<string, string> KeyBindings { get; set; } = new();

    // UI
    public List<string> HomeRows { get; set; } = new() { "resume", "nextup", "favorites", "latest" };
    public List<string> HiddenHomeRows { get; set; } = new();
    public bool ShowBackdrops { get; set; } = true;
    public bool AutoPlayTrailers { get; set; } = true;
    public bool PlayThemeMusic { get; set; } = true;
    public bool DiscordPresence { get; set; } = true;
    /// <summary>Discord status also for playback in other Jellyfin apps of this account (browser, TV, phone).</summary>
    public bool DiscordOtherDevices { get; set; } = true;
    public bool NotifyNewEpisodes { get; set; } = true;

    // Downloads
    public int AutoDownloadNext { get; set; }                        // 0 = off
    public string DownloadQuality { get; set; } = "original";       // original, 1080p, 720p, 480p
    public bool DownloadAllAudio { get; set; } = true;
    public bool DownloadSubtitles { get; set; } = true;

    // Music
    public int MusicVolume { get; set; } = 80;
    public int PhotoSlideSeconds { get; set; } = 5;
    public List<PodcastSub> Podcasts { get; set; } = new();
    public Dictionary<string, PodcastPos> PodcastProgress { get; set; } = new();
    public string ReaderTheme { get; set; } = "dark";
    public int ReaderFontSize { get; set; } = 19;
    public bool ReaderRightToLeft { get; set; }
    public bool ReaderTwoPages { get; set; }
    public bool MusicGapless { get; set; } = true;
    public bool MusicAutoRadio { get; set; }                         // keep playing similar songs when the queue ends
    public bool EqEnabled { get; set; }
    public double[] EqBands { get; set; } = new double[10];          // dB, 31 Hz … 16 kHz

    public static string FileFor(string serverId, string userId) =>
        Path.Combine(Paths.Ensure(Path.Combine(Paths.Root, "users")), $"{serverId}_{userId}.json");
}

public sealed class SavedServer
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Addresses in priority order (LAN first, then internet).</summary>
    public List<string> Addresses { get; set; } = new();
    public string? LastWorkingAddress { get; set; }
    public bool AllowInvalidCertificate { get; set; }
    public List<SavedUser> Users { get; set; } = new();
}

public sealed class SavedUser
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? ImageTag { get; set; }
    public string ProtectedToken { get; set; } = "";
    public bool IsAdmin { get; set; }
    public bool CanRecord { get; set; }
    /// <summary>Optional app PIN (SHA-256 hash), asked when switching to this profile.</summary>
    public string? PinHash { get; set; }
    public DateTime LastUsed { get; set; }
}

public sealed class ServerStore
{
    public List<SavedServer> Servers { get; set; } = new();

    public static ServerStore Load() => Json.Load<ServerStore>(Paths.ServersFile) ?? new ServerStore();
    public void Save() => Json.Save(Paths.ServersFile, this);

    public SavedServer? Find(string id) => Servers.FirstOrDefault(s => s.Id == id);
}
