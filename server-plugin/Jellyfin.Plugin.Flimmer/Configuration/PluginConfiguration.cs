using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.Flimmer.Configuration;

/// <summary>
/// Settings of the Flimmer Companion plugin (edited by an admin on the plugin page).
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Gets or sets an own TMDb API key (v3 key or v4 read token). Empty: Jellyfin's built-in TMDb access is used.</summary>
    public string TmdbApiKey { get; set; } = string.Empty;

    /// <summary>The public Flimmer Discord application id. Clients get it when no own id is entered.</summary>
    public const string DefaultDiscordClientId = "1585780276112654368";

    /// <summary>Gets or sets an own Discord application client id for Rich Presence. Empty: the Flimmer application (<see cref="DefaultDiscordClientId"/>).</summary>
    public string DiscordClientId { get; set; } = string.Empty;

    /// <summary>Gets or sets the Jellyseerr URL shown to clients.</summary>
    public string JellyseerrUrl { get; set; } = string.Empty;

    /// <summary>Gets or sets how many days ahead the calendar looks by default.</summary>
    public int CalendarDaysAhead { get; set; } = 30;

    /// <summary>Gets or sets a value indicating whether the trailer endpoint is enabled.</summary>
    public bool EnableTrailers { get; set; } = true;

    /// <summary>Gets or sets how trailers reach the clients: "stream" (YouTube, nothing stored) or "download" (one trailer per title on the server).</summary>
    public string TrailerMode { get; set; } = "stream";

    /// <summary>Gets or sets the highest video height of downloaded trailers.</summary>
    public int TrailerMaxHeight { get; set; } = 1080;

    /// <summary>Gets or sets how many trailers the daily task downloads at most.</summary>
    public int TrailerMaxPerRun { get; set; } = 30;

    /// <summary>Gets or sets an own folder for downloaded trailers. Empty: the plugin's data folder.</summary>
    public string TrailerFolder { get; set; } = string.Empty;

    /// <summary>Gets or sets the path of yt-dlp. Empty: the plugin's own copy, else yt-dlp from PATH.</summary>
    public string YtDlpPath { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the calendar endpoint is enabled.</summary>
    public bool EnableCalendar { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether the stats endpoint is enabled.</summary>
    public bool EnableStats { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether the SyncPlay chat is enabled.</summary>
    public bool EnableChat { get; set; } = true;
}
