using System;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.FlimmerTools.Configuration;

/// <summary>Settings of Flimmer Werkzeuge.</summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Gets or sets the tools folder. Empty = "flimmer-werkzeuge" in Jellyfin's data folder.</summary>
    public string ToolsFolder { get; set; } = string.Empty;

    /// <summary>Gets or sets the folders a tool may run in (and write to).</summary>
    public TargetFolder[] Targets { get; set; } = Array.Empty<TargetFolder>();

    /// <summary>Gets or sets a value indicating whether the library is scanned after a run that ran in a library folder.</summary>
    public bool ScanLibraryAfterRun { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether files that programs save into the catch folder during a run
    /// are moved into the run's target folder afterwards.
    /// </summary>
    public bool UseCatchFolder { get; set; } = true;

    /// <summary>Gets or sets the catch folder. Empty = the Downloads folder of the user Jellyfin runs as (not on Windows).</summary>
    public string CatchFolder { get; set; } = string.Empty;
}

/// <summary>A folder a tool may run in.</summary>
public class TargetFolder
{
    /// <summary>Gets or sets the display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the absolute path on the server.</summary>
    public string Path { get; set; } = string.Empty;
}
