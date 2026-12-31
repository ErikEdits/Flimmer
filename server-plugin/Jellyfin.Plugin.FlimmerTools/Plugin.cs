using System;
using System.Collections.Generic;
using System.Globalization;
using Jellyfin.Plugin.FlimmerTools.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.FlimmerTools;

/// <summary>
/// Flimmer Werkzeuge: runs programs and scripts from a tools folder on the server, shows their
/// console (and an optional web interface) in the Jellyfin dashboard. Admins only.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>The plugin id.</summary>
    public const string PluginGuid = "566f323a-8487-478a-87fa-44afea21cdef";

    /// <summary>Initializes a new instance of the <see cref="Plugin"/> class.</summary>
    /// <param name="applicationPaths">Application paths.</param>
    /// <param name="xmlSerializer">XML serializer.</param>
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
        DataPath = applicationPaths.DataPath;
    }

    /// <summary>Gets the running plugin instance.</summary>
    public static Plugin? Instance { get; private set; }

    /// <summary>Gets Jellyfin's data folder.</summary>
    public string DataPath { get; }

    /// <inheritdoc />
    public override string Name => "Flimmer Werkzeuge";

    /// <inheritdoc />
    public override Guid Id => Guid.Parse(PluginGuid);

    /// <inheritdoc />
    public override string Description =>
        "Startet Programme und Skripte aus einem Werkzeug-Ordner auf dem Server und zeigt ihre Konsole (und eine eigene Weboberfläche) im Jellyfin-Dashboard. Nur für Admins.";

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        return new[]
        {
            new PluginPageInfo
            {
                Name = "FlimmerWerkzeuge",
                DisplayName = "Werkzeuge",
                EnableInMainMenu = true,
                MenuIcon = "terminal",
                EmbeddedResourcePath = string.Format(CultureInfo.InvariantCulture, "{0}.Configuration.toolsPage.html", GetType().Namespace)
            }
        };
    }
}
