using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Flimmer.Core;

namespace Flimmer.Views;

public partial class DownloadsPage : Page
{
    public sealed record QueueVm(string Id, string Title, string Status, double Percent, string? Poster, string PauseGlyph);
    public sealed record LogVm(string Time, string Text, Brush Color);

    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly bool _libraryOnly;

    public DownloadsPage(bool libraryOnly = false)
    {
        InitializeComponent();
        _libraryOnly = libraryOnly;
        if (libraryOnly) TitleText.Text = Loc.T("Nav.OfflineLibrary");
        ItemContextMenu.Attach(LibraryList);
        _refresh.Tick += (_, _) => RefreshQueue();
        Loaded += (_, _) => { Refresh(); _refresh.Start(); OfflineStore.Changed += OnChanged; };
        Unloaded += (_, _) => { _refresh.Stop(); OfflineStore.Changed -= OnChanged; };
    }

    private void OnChanged() => Dispatcher.BeginInvoke(Refresh);

    private void Refresh()
    {
        PauseAll.IsChecked = DownloadManager.Paused;
        ForceOffline.IsChecked = AppState.Device.ForceOffline;
        RefreshQueue();

        // offline library: series (grouped) + movies
        var done = OfflineStore.AllDownloads().Where(d => d.FileAvailable).ToList();
        var items = new List<BaseItem>();
        foreach (var s in OfflineStore.Data.Series.Values)
        {
            var copy = Items.Decorate(s.Item);
            var n = done.Count(d => d.Item.SeriesId == s.Item.Id);
            if (n == 0) continue;
            copy.Subtitle = $"{n} {Loc.T("Common.Episodes")}";
            items.Add(copy);
        }
        // albums of downloaded songs
        foreach (var album in MusicUi.OfflineAlbums())
        {
            var n = done.Count(d => d.Item.Type == "Audio" && d.Item.AlbumId == album.Id);
            album.Subtitle = string.Format(Loc.T("Music.TrackCount"), n);
            items.Add(album);
        }
        items.AddRange(done.Where(d => !d.Item.IsEpisode && d.Item.Type != "Audio").Select(d => Items.Decorate(d.Item)));
        // episodes whose series metadata is missing
        items.AddRange(done.Where(d => d.Item.IsEpisode && (d.Item.SeriesId == null || !OfflineStore.Data.Series.ContainsKey(d.Item.SeriesId))).Select(d => Items.Decorate(d.Item)));
        LibraryList.ItemsSource = items;
        LibraryEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var used = OfflineStore.UsedBytes();
        var limit = AppState.Device.DownloadLimitGb * 1024 * 1024 * 1024;
        StorageText.Text = (used < 1024L * 1024 * 1024 ? $"{used / 1024.0 / 1024:0} MB" : $"{used / 1024.0 / 1024 / 1024:0.0} GB") + $" / {AppState.Device.DownloadLimitGb:0} GB";
        StorageBar.Value = limit > 0 ? Math.Min(100, used * 100.0 / limit) : 0;
        var pending = OfflineStore.PendingCount;
        SyncState.Text = pending == 0 ? Loc.T("Dl.AllSynced") : string.Format(Loc.T("Sync.Pending"), pending);
        SyncNow.IsEnabled = AppState.IsOnline && pending > 0;

        LogList.ItemsSource = OfflineStore.Data.SyncLog.AsEnumerable().Reverse().Take(100)
            .Select(l => new LogVm(l.Utc.ToLocalTime().ToString("g"), l.Text, (Brush)FindResource(l.IsError ? "Danger" : "Fg2"))).ToList();
    }

    private void RefreshQueue()
    {
        var q = OfflineStore.AllDownloads().Where(d => d.State != DownloadState.Done).Select(d => new QueueVm(
            d.ItemId,
            d.Item.IsEpisode ? $"{d.Item.SeriesName} {d.Item.EpisodeLabel} · {d.Item.Name}" : d.Item.Name,
            Status(d),
            d.Percent,
            d.PosterPath,
            d.State is DownloadState.Paused or DownloadState.Failed ? "\uE768" : "\uE769")).ToList();
        QueueList.ItemsSource = q;
        QueuePanel.Visibility = q.Count > 0 && !_libraryOnly ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string Status(DownloadEntry d)
    {
        var size = d.TotalBytes > 0 ? $"{d.BytesDone / 1024.0 / 1024:0} / {d.TotalBytes / 1024.0 / 1024:0} MB" : $"{d.BytesDone / 1024.0 / 1024:0} MB";
        var q = d.Quality == "original" ? Loc.T("Dl.Original") : d.Quality;
        return d.State switch
        {
            DownloadState.Downloading => $"{Loc.T("Dl.Downloading")} · {size} · {q}",
            DownloadState.Queued when d.NotBeforeLocal > DateTime.Now => string.Format(Loc.T("Dl.Scheduled"), d.NotBeforeLocal.Value.ToString("g")),
            DownloadState.Queued => $"{Loc.T("Dl.Queued")} · {q}" + (!AppState.IsOnline ? " · " + Loc.T("Offline") : AppState.Device.SkipMeteredConnections && Net.IsMetered() ? " · " + Loc.T("Dl.Metered") : ""),
            DownloadState.Paused => $"{Loc.T("Dl.Paused")} · {size}" + (d.Error != null ? " · " + d.Error : ""),
            DownloadState.Failed => $"{Loc.T("Dl.Failed")}: {d.Error}",
            _ => "",
        };
    }

    private static string Id(object sender) => (string)((FrameworkElement)sender).Tag;
    private void Up_Click(object s, RoutedEventArgs e) => DownloadManager.Move(Id(s), -1);
    private void Down_Click(object s, RoutedEventArgs e) => DownloadManager.Move(Id(s), 1);

    private void Pause_Click(object s, RoutedEventArgs e)
    {
        var d = OfflineStore.Get(Id(s));
        if (d == null) return;
        if (d.State is DownloadState.Paused or DownloadState.Failed) DownloadManager.Resume(d.ItemId);
        else DownloadManager.Pause(d.ItemId);
    }

    private void Remove_Click(object s, RoutedEventArgs e)
    {
        if (Dialogs.Confirm(Loc.T("Dl.RemoveConfirm"))) DownloadManager.Remove(Id(s));
    }

    private async void SyncNow_Click(object s, RoutedEventArgs e)
    {
        SyncNow.IsEnabled = false;
        await SyncService.SyncAsync();
        Refresh();
    }

    private void PauseAll_Click(object s, RoutedEventArgs e)
    {
        DownloadManager.Paused = PauseAll.IsChecked == true;
        if (DownloadManager.Paused) DownloadManager.Stop(); else DownloadManager.Pump();
    }

    private void ForceOffline_Click(object s, RoutedEventArgs e) => AppState.SetForceOffline(ForceOffline.IsChecked == true);

    private void OpenFolder_Click(object s, RoutedEventArgs e)
    {
        var dir = Paths.Ensure(AppState.Device.DownloadFolder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }
}
