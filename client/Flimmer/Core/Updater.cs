using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace Flimmer.Core;

/// <summary>Checks GitHub releases (ErikEdits/Flimmer) for a newer client and runs its installer.</summary>
public static class Updater
{
    private const string Repo = Branding.UpdateRepo;

    public static async Task CheckAsync(bool interactive)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Flimmer-Updater");
            var json = await http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest");
            using var doc = JsonDocument.Parse(json);
            var tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
            var ver = tag.TrimStart('v', 'V').Split('-')[0];
            if (!Version.TryParse(ver, out var latest) || !Version.TryParse(JellyfinApi.ClientVersion, out var mine) || latest <= mine)
            {
                if (interactive) Dialogs.Info(Loc.T("Update.None"));
                return;
            }
            string? setupUrl = null;
            foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
            {
                var name = a.GetProperty("name").GetString() ?? "";
                if (name.StartsWith(Branding.AppName + "-Setup", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    setupUrl = a.GetProperty("browser_download_url").GetString();
            }
            if (setupUrl == null || !Dialogs.Confirm(string.Format(Loc.T("Update.Available"), tag))) return;
            var file = Path.Combine(Path.GetTempPath(), $"{Branding.AppName}-Setup-{ver}.exe");
            await File.WriteAllBytesAsync(file, await http.GetByteArrayAsync(setupUrl));
            Process.Start(new ProcessStartInfo(file, "/SILENT /CLOSEAPPLICATIONS") { UseShellExecute = true });
            App.Quit();
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            if (interactive) Dialogs.Info(Loc.T("Update.None"));
        }
        catch (Exception ex)
        {
            Log.Warn("update check: " + ex.Message);
            if (interactive) Dialogs.Error(Loc.T("Update.Failed") + " " + ex.Message);
        }
    }
}
