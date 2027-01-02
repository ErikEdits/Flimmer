namespace Flimmer.Core;

/// <summary>
/// Name, creator and addresses of the app in one place. Whoever builds an own app or streaming platform on top of
/// Flimmer changes the values here (and the texts, icons and the installer, see the guide in the Flimmer-SDK repo).
/// AppName is also the data folder (%APPDATA%\AppName), the client name on the Jellyfin server, the single-instance
/// lock and the name of the installer the updater looks for (AppName-Setup-x.y.z.exe).
/// License (Apache 2.0): the NOTICE file ("based on Flimmer by ErikEdits") must be shipped with every copy.
/// Please also show it in the app: set BasedOn, it appears in Settings → Info.
/// </summary>
public static class Branding
{
    public const string AppName = "Flimmer";
    public const string Creator = "ErikEdits";
    public const string Website = "https://github.com/ErikEdits/Flimmer";

    /// <summary>GitHub repository whose releases the updater checks ("owner/name").</summary>
    public const string UpdateRepo = "ErikEdits/Flimmer";

    /// <summary>Everything developers need for plugins and own apps.</summary>
    public const string SdkWebsite = "https://github.com/ErikEdits/Flimmer-SDK";

    /// <summary>Required attribution for apps built on Flimmer (NOTICE file). Empty in Flimmer itself.</summary>
    public const string BasedOn = "";

    /// <summary>
    /// Plugin catalogs that are always there and cannot be removed. Flimmer itself has none: users add catalogs
    /// themselves (like plugin repositories in Jellyfin). An own app can put its catalog here.
    /// </summary>
    public static readonly string[] PluginRepositories = Array.Empty<string>();
}
