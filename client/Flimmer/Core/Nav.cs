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
            case "CollectionFolder":
            case "UserView":
            case "Folder":
                Go(new LibraryPage(item));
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
            if (item.Type is "BoxSet" or "MusicAlbum" or "CollectionFolder" or "Person")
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
        MessageBox.Show(Owner!, text, "Flimmer", MessageBoxButton.OK, MessageBoxImage.Warning);

    public static void Info(string text) =>
        MessageBox.Show(Owner!, text, "Flimmer", MessageBoxButton.OK, MessageBoxImage.Information);

    public static bool Confirm(string text) =>
        MessageBox.Show(Owner!, text, "Flimmer", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
}
