using System.Windows;
using System.Windows.Controls;
using Flimmer.Core;

namespace Flimmer.Views;

public partial class ProfilesPage : Page
{
    public sealed class Profile
    {
        public SavedServer Server { get; init; } = null!;
        public SavedUser User { get; init; } = null!;
        public string Name => User.Name;
        public string ServerName => Server.Name;
        public string Initial => User.Name.Length > 0 ? User.Name[..1].ToUpperInvariant() : "?";
        public string? ImageUrl => User.ImageTag == null ? null
            : $"{Server.LastWorkingAddress ?? Server.Addresses.FirstOrDefault()}/Users/{User.Id}/Images/Primary?quality=90&fillHeight=220&tag={User.ImageTag}";
    }

    public ProfilesPage()
    {
        InitializeComponent();
        Refresh();
    }

    private void Refresh()
    {
        List.ItemsSource = AppState.Store.Servers
            .SelectMany(s => s.Users.Select(u => new Profile { Server = s, User = u }))
            .OrderByDescending(p => p.User.LastUsed)
            .ToList();
    }

    private async void Profile_Click(object sender, RoutedEventArgs e)
    {
        var p = (Profile)((Button)sender).Tag;
        ErrorText.Text = "";
        if (p.User.PinHash != null)
        {
            var pin = PinDialog.Ask(Window.GetWindow(this)!, Loc.T("Pin.Enter"));
            if (pin == null) return;
            if (AppState.HashPin(pin) != p.User.PinHash)
            {
                ErrorText.Text = Loc.T("Pin.Wrong");
                return;
            }
        }
        IsEnabled = false;
        try
        {
            var conn = await AppState.ConnectAsync(p.Server);
            await AppState.ActivateAsync(p.Server, p.User, conn?.api);
        }
        catch (ApiException ex) when (ex.Status == System.Net.HttpStatusCode.Unauthorized)
        {
            ErrorText.Text = Loc.T("Profiles.Expired");
            NavigationService?.Navigate(new ConnectPage(p.Server));
        }
        catch (Exception ex)
        {
            ErrorText.Text = ex.Message;
        }
        finally
        {
            IsEnabled = true;
        }
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        var p = (Profile)((Button)sender).Tag;
        if (!Dialogs.Confirm(string.Format(Loc.T("Profiles.RemoveConfirm"), p.Name, p.ServerName))) return;
        p.Server.Users.Remove(p.User);
        if (p.Server.Users.Count == 0) AppState.Store.Servers.Remove(p.Server);
        AppState.Store.Save();
        Refresh();
        if (AppState.Store.Servers.Count == 0) NavigationService?.Navigate(new ConnectPage());
    }

    private void AddUser_Click(object sender, RoutedEventArgs e)
    {
        var server = AppState.Store.Servers.FirstOrDefault();
        NavigationService?.Navigate(new ConnectPage(server));
    }

    private void AddServer_Click(object sender, RoutedEventArgs e) => NavigationService?.Navigate(new ConnectPage());
}
