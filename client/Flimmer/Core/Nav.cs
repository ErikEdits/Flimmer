using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Flimmer.Views;

namespace Flimmer.Core;

/// <summary>Navigation between pages and starting playback.</summary>
public static class Nav
{
    public static Frame? Frame { get; set; }

    public static ICommand OpenCommand { get; } = new RelayCommand(o => { if (o is BaseItem i) Open(i); });
    public static ICommand PlayCommand { get; } = new RelayCommand(o => { if (o is BaseItem i) Play(i); });

    public static event Action<Page>? Navigated;

    public static void Go(Page page)
    {
        if (Frame == null) return;
        page = PluginPage.MaybeReplace(page);
        Frame.Navigate(page);
        Navigated?.Invoke(page);
    }

    public static void Back()
    {
        if (Frame?.CanGoBack == true) Frame.GoBack();
    }

    public static void Open(BaseItem item)
    {
        switch (item.Type)
        {
            case "CollectionFolder" or "UserView" when item.CollectionType == "music":
                Go(new MusicLibraryPage(item));
                break;
            case "CollectionFolder" or "UserView" when item.CollectionType is "homevideos" or "photos":
            case "PhotoAlbum":
                Go(new PhotoLibraryPage(item));
                break;
            case "CollectionFolder" or "UserView" when item.CollectionType == "livetv":
                Go(new LiveTvPage(item));
                break;
            case "Photo":
                _ = PhotoViewer.OpenSingleAsync(item);
                break;
            case "Book":
                Go(new BookPage(item));
                break;
            case "TvChannel" or "Program":
                Go(new LiveTvPage(null));
                break;
            case "CollectionFolder":
            case "UserView":
            case "Folder":
                Go(new LibraryPage(item));
                break;
            case "MusicAlbum":
                Go(new AlbumPage(item));
                break;
            case "MusicArtist":
                Go(new ArtistPage(item));
                break;
            case "Audio" when item.AlbumId != null:
                Go(new AlbumPage(new BaseItem { Id = item.AlbumId, Type = "MusicAlbum", Name = item.Album ?? "" }));
                break;
            case "Audio":
                Play(item);
                break;
            case "PodcastEpisode" when item.PodcastFeed != null:
                Go(new PodcastPage(item.PodcastFeed));
                break;
            case "Person":
                Go(new LibraryPage(person: item));
                break;
            case "Genre":
                Go(new LibraryPage(genre: item));
                break;
            default:
                Go(new DetailsPage(item));
                break;
        }
    }

    public static async void Play(BaseItem item, bool fromStart = false)
    {
        try
        {
            switch (item.Type)
            {
                case "Audio": await Player.MusicPlayer.PlayAsync(new[] { item }); return;
                case "MusicAlbum": await Player.MusicPlayer.PlayAlbumAsync(item); return;
                case "MusicArtist": await Player.MusicPlayer.PlayAlbumAsync(item, shuffle: true); return;
                case "Book": BookReader.Open(item); return;
                case "Photo": await PhotoViewer.OpenSingleAsync(item); return;
            }
            if (item.Type is "BoxSet" or "CollectionFolder" or "Person")
            {
                Open(item);
                return;
            }
            await Player.PlayerLauncher.PlayAsync(item, fromStart);
        }
        catch (Exception ex)
        {
            Log.Error("play", ex);
            Dialogs.Error(ex.Message);
        }
    }
}

public static class Dialogs
{
    public static Window? Owner => Application.Current?.MainWindow;

    public static void Error(string text) =>
        MessageBox.Show(Owner!, text, Branding.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);

    public static void Info(string text) =>
        MessageBox.Show(Owner!, text, Branding.AppName, MessageBoxButton.OK, MessageBoxImage.Information);

    public static bool Confirm(string text) =>
        MessageBox.Show(Owner!, text, Branding.AppName, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
}
