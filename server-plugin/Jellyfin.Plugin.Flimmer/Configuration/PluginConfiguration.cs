using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.Flimmer.Configuration;

/// <summary>
/// Settings of the Flimmer Companion plugin (edited by an admin on the plugin page).
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Gets or sets an own TMDb API key (v3 key or v4 read token). Empty: Jellyfin's built-in TMDb access is used.</summary>
    public string TmdbApiKey { get; set; } = string.Empty;

    /// <summary>Gets or sets the Discord application client id that clients use for Rich Presence.</summary>
    public string DiscordClientId { get; set; } = string.Empty;

    /// <summary>Gets or sets the Jellyseerr URL shown to clients.</summary>
    public string JellyseerrUrl { get; set; } = string.Empty;

    /// <summary>Gets or sets how many days ahead the calendar looks by default.</summary>
    public int CalendarDaysAhead { get; set; } = 30;

    /// <summary>Gets or sets a value indicating whether the trailer endpoint is enabled.</summary>
    public bool EnableTrailers { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether the calendar endpoint is enabled.</summary>
    public bool EnableCalendar { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether the stats endpoint is enabled.</summary>
    public bool EnableStats { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether the SyncPlay chat is enabled.</summary>
    public bool EnableChat { get; set; } = true;
}
