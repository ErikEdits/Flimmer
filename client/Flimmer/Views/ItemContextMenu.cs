using System.Windows;
using System.Windows.Controls;
using Flimmer.Core;

namespace Flimmer.Views;

/// <summary>Right-click menu for poster/wide cards (play, watched, favourite, download ...).</summary>
public static class ItemContextMenu
{
    public static void Attach(FrameworkElement host)
    {
        host.PreviewMouseRightButtonUp += (_, e) =>
        {
            var el = e.OriginalSource as DependencyObject;
            while (el != null && !(el is FrameworkElement { Tag: BaseItem })) el = System.Windows.Media.VisualTreeHelper.GetParent(el);
            if (el is FrameworkElement { Tag: BaseItem item } fe)
            {
                var menu = Build(item, () => Refresh(host));
                menu.PlacementTarget = fe;
                menu.IsOpen = true;
                e.Handled = true;
            }
        };
    }

    private static void Refresh(FrameworkElement host)
    {
        if (host is ItemsControl ic) ic.Items.Refresh();
    }

    public static ContextMenu Build(BaseItem item, Action? changed = null)
    {
        var m = new ContextMenu();
        void Add(string text, Action run, bool enabled = true)
        {
            var mi = new MenuItem { Header = text, IsEnabled = enabled };
            mi.Click += async (_, _) =>
            {
                try { run(); await Task.CompletedTask; }
                catch (Exception ex) { Dialogs.Error(ex.Message); }
            };
            m.Items.Add(mi);
        }
        var online = AppState.IsOnline;
        if (item.Type is "Audio" or "MusicAlbum" or "MusicArtist")
        {
            Add(Loc.T("Details.Play"), () => Nav.Play(item));
            Add(Loc.T("Music.PlayNext"), async () => Player.MusicPlayer.PlayNext(await Player.MusicPlayer.TracksOfAsync(item)));
            Add(Loc.T("Music.AddToQueue"), async () => Player.MusicPlayer.AddToQueue(await Player.MusicPlayer.TracksOfAsync(item)));
            Add(Loc.T("Music.StartRadio"), async () => await Player.MusicPlayer.PlayRadioAsync(item), online);
            if (item.Type == "Audio" && item.AlbumId != null)
                Add(Loc.T("Music.GoToAlbum"), () => Nav.Go(new AlbumPage(new BaseItem { Id = item.AlbumId, Type = "MusicAlbum", Name = item.Album ?? "" })));
            m.Items.Add(new Separator());
            Add(item.UserData?.IsFavorite == true ? Loc.T("Menu.Unfavorite") : Loc.T("Menu.Favorite"), async () =>
            {
                await ItemActions.ToggleFavoriteAsync(item);
                changed?.Invoke();
            });
            if (item.Type != "MusicArtist")
            {
                if (item.Type == "Audio" && OfflineStore.Get(item.Id) != null)
                    Add(Loc.T("Menu.RemoveDownload"), () => { DownloadManager.Remove(item.Id); changed?.Invoke(); });
                else
                    Add(Loc.T("Menu.Download"), async () => await ItemActions.DownloadAsync(item), online);
            }
            AddPluginActions(m, item);
            return m;
        }
        if (item.IsPlayable || item.IsSeries)
        {
            Add(Loc.T("Details.Play"), () => Nav.Play(item));
            if (item.HasProgress) Add(Loc.T("Details.FromStart"), () => Nav.Play(item, fromStart: true));
        }
        Add(Loc.T("Menu.Details"), () => Nav.Go(new DetailsPage(item)));
        if (item.IsEpisode && item.SeriesId != null)
            Add(Loc.T("Menu.GoToSeries"), () => Nav.Go(new DetailsPage(new BaseItem { Id = item.SeriesId, Type = "Series", Name = item.SeriesName ?? "" })));
        m.Items.Add(new Separator());
        Add(item.IsPlayed ? Loc.T("Menu.MarkUnplayed") : Loc.T("Menu.MarkPlayed"), async () =>
        {
            await ItemActions.TogglePlayedAsync(item);
            changed?.Invoke();
        }, online || OfflineStore.Get(item.Id) != null);
        Add(item.UserData?.IsFavorite == true ? Loc.T("Menu.Unfavorite") : Loc.T("Menu.Favorite"), async () =>
        {
            await ItemActions.ToggleFavoriteAsync(item);
            changed?.Invoke();
        });
        if (item.IsPlayable || item.IsSeries || item.Type == "Season")
        {
            var dl = OfflineStore.Get(item.Id);
            if (dl == null)
                Add(Loc.T("Menu.Download"), async () => await ItemActions.DownloadAsync(item), online);
            else
                Add(Loc.T("Menu.RemoveDownload"), () => { DownloadManager.Remove(item.Id); changed?.Invoke(); });
        }
        AddPluginActions(m, item);
        return m;
    }

    /// <summary>Entries that plugins added (IPluginUi.AddItemAction).</summary>
    private static void AddPluginActions(ContextMenu m, BaseItem item)
    {
        var actions = Core.Plugins.PluginRegistry.Of<Core.Plugins.PluginRegistry.ItemAction>();
        if (actions.Count == 0) return;
        var mi = Core.Plugins.PluginHost.ToMediaItem(item);
        var shown = actions.Where(a => a.ShowFor == null || Core.Plugins.PluginManager.Guard(a.Owner, "AddItemAction showFor", () => a.ShowFor(mi), false)).ToList();
        if (shown.Count == 0) return;
        m.Items.Add(new Separator());
        foreach (var a in shown)
        {
            var action = a;
            var entry = new MenuItem { Header = a.Title };
            entry.Click += async (_, _) => await Core.Plugins.PluginManager.GuardAsync(action.Owner, "item action " + action.Title, () => action.Run(mi), tellUser: true);
            m.Items.Add(entry);
        }
    }
}

public static class ItemActions
{
    public static async Task TogglePlayedAsync(BaseItem item)
    {
        var played = !item.IsPlayed;
        item.UserData ??= new UserItemData();
        if (AppState.IsOnline && AppState.Api != null)
        {
            if (played) await AppState.Api.MarkPlayedAsync(item.Id);
            else await AppState.Api.MarkUnplayedAsync(item.Id);
        }
        else
        {
            OfflineStore.RecordProgress(item.Id, 0, played, dirty: true);
        }
        item.UserData.Played = played;
        item.UserData.PlaybackPositionTicks = 0;
        item.UserData.PlayedPercentage = played ? 100 : 0;
    }

    public static async Task ToggleFavoriteAsync(BaseItem item)
    {
        item.UserData ??= new UserItemData();
        var fav = !item.UserData.IsFavorite;
        if (AppState.IsOnline && AppState.Api != null) await AppState.Api.SetFavoriteAsync(item.Id, fav);
        else OfflineStore.SetPendingUserData(item.Id, p => p.IsFavorite = fav);
        item.UserData.IsFavorite = fav;
    }

    public static async Task SetRatingAsync(BaseItem item, double? rating)
    {
        item.UserData ??= new UserItemData();
        if (AppState.IsOnline && AppState.Api != null) await AppState.Api.SetRatingAsync(item.Id, rating);
        else OfflineStore.SetPendingUserData(item.Id, p => { p.Rating = rating; p.ClearRating = rating == null; });
        item.UserData.Rating = rating;
    }

    /// <summary>Downloads a movie/episode, or every episode of a series/season.</summary>
    public static async Task DownloadAsync(BaseItem item)
    {
        var api = AppState.Api;
        if (api == null || !AppState.IsOnline) return;
        var what = item.IsEpisode ? $"{item.SeriesName} {item.EpisodeLabel} · {item.Name}" : item.Name;
        List<BaseItem> targets;
        if (item.IsSeries) targets = await api.GetEpisodesAsync(item.Id);
        else if (item.Type == "Season") targets = await api.GetEpisodesAsync(item.SeriesId ?? item.ParentId ?? "", item.Id);
        else if (item.Type == "MusicAlbum")
        {
            // songs: always the original file, no quality question
            targets = (await api.GetAlbumTracksAsync(item.Id)).Where(t => OfflineStore.Get(t.Id) == null).ToList();
            await DownloadManager.EnqueueManyAsync(targets, "original");
            return;
        }
        else if (item.Type is "Audio" or "Book")
        {
            await DownloadManager.EnqueueAsync(item, "original");
            return;
        }
        else targets = new() { item };
        targets = targets.Where(t => t.LocationType != "Virtual").ToList();
        if (targets.Count > 1) what += $" ({targets.Count} {Loc.T("Common.Episodes")})";
        var choice = DownloadDialog.Ask(Application.Current.MainWindow!, what);
        if (choice == null) return;
        foreach (var t in targets)
        {
            try { await DownloadManager.EnqueueAsync(t, choice.Value.quality, choice.Value.when); }
            catch (Exception ex) { Log.Warn($"download {t.Name}: {ex.Message}"); }
        }
    }
}
