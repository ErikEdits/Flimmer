using System.Threading;
using System.Collections.ObjectModel;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Flimmer.Core;

namespace Flimmer.Views;

public partial class ConnectPage : Page
{
    public sealed record Found(string Name, string Address);

    private readonly ObservableCollection<Found> _found = new();
    private JellyfinApi? _api;
    private PublicSystemInfo? _info;
    private CancellationTokenSource? _quickCts;

    public ConnectPage(SavedServer? server = null)
    {
        InitializeComponent();
        Discovered.ItemsSource = _found;
        CancelButton.Visibility = AppState.Store.Servers.Any(s => s.Users.Count > 0) ? Visibility.Visible : Visibility.Collapsed;
        Loaded += async (_, _) =>
        {
            if (server != null)
            {
                Address.Text = server.LastWorkingAddress ?? server.Addresses.FirstOrDefault() ?? "";
                AllowInvalidCert.IsChecked = server.AllowInvalidCertificate;
                await ConnectAsync();
            }
            else
            {
                Address.Focus();
                await DiscoverAsync();
            }
        };
        Unloaded += (_, _) => _quickCts?.Cancel();
    }

    // ------------------------------------------------------------ LAN discovery (Jellyfin UDP 7359)

    private async Task DiscoverAsync()
    {
        DiscoverState.Text = Loc.T("Connect.Searching");
        try
        {
            using var udp = new UdpClient { EnableBroadcast = true };
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
            var msg = Encoding.UTF8.GetBytes("Who is JellyfinServer?");
            await udp.SendAsync(msg, msg.Length, new IPEndPoint(IPAddress.Broadcast, 7359));
            // the receive is cancelled after 3 s (an abandoned receive used to fail later as an "unobserved task")
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            while (true)
            {
                UdpReceiveResult res;
                try { res = await udp.ReceiveAsync(cts.Token); }
                catch (OperationCanceledException) { break; }
                try
                {
                    using var doc = JsonDocument.Parse(res.Buffer);
                    var name = doc.RootElement.GetProperty("Name").GetString() ?? "Jellyfin";
                    var addr = doc.RootElement.GetProperty("Address").GetString() ?? "";
                    if (addr.Length > 0 && _found.All(f => f.Address != addr)) _found.Add(new Found(name, addr));
                }
                catch { }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("discovery: " + ex.Message);
        }
        DiscoverState.Text = _found.Count == 0 ? Loc.T("Connect.NoneFound") : "";
    }

    private async void Discovered_Click(object sender, RoutedEventArgs e)
    {
        Address.Text = (string)((Button)sender).Tag;
        await ConnectAsync();
    }

    // ------------------------------------------------------------ connect

    private async void Connect_Click(object sender, RoutedEventArgs e) => await ConnectAsync();

    private async void Address_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) await ConnectAsync();
    }

    private async Task ConnectAsync()
    {
        ErrorText.Text = "";
        if (string.IsNullOrWhiteSpace(Address.Text))
        {
            ErrorText.Text = Loc.T("Connect.EnterAddress");
            return;
        }
        ConnectButton.IsEnabled = false;
        try
        {
            _api?.Dispose();
            _api = new JellyfinApi(Address.Text, AppState.Device.DeviceId, AllowInvalidCert.IsChecked == true);
            _info = await _api.GetPublicInfoAsync();
            if (!_info.StartupWizardCompleted)
            {
                ErrorText.Text = Loc.T("Connect.WizardMissing");
                return;
            }
            ServerStep.Visibility = Visibility.Collapsed;
            LoginStep.Visibility = Visibility.Visible;
            LoginTitle.Text = string.Format(Loc.T("Login.Title"), _info.ServerName);
            QuickConnectBox.Visibility = await _api.QuickConnectEnabledAsync() ? Visibility.Visible : Visibility.Collapsed;
            UserBox.Focus();
        }
        catch (Exception ex)
        {
            ErrorText.Text = Loc.T("Connect.Failed") + " " + ex.Message;
        }
        finally
        {
            ConnectButton.IsEnabled = true;
        }
    }

    // ------------------------------------------------------------ login

    private async void Login_Click(object sender, RoutedEventArgs e) => await LoginAsync();

    private async void Pass_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) await LoginAsync();
    }

    private async Task LoginAsync()
    {
        if (_api == null || _info == null) return;
        ErrorText.Text = "";
        if (string.IsNullOrWhiteSpace(UserBox.Text))
        {
            ErrorText.Text = Loc.T("Login.EnterUser");
            return;
        }
        LoginButton.IsEnabled = false;
        try
        {
            var auth = await _api.AuthenticateAsync(UserBox.Text.Trim(), PassBox.Password);
            await FinishAsync(auth);
        }
        catch (Exception ex)
        {
            ErrorText.Text = ex is ApiException { Status: HttpStatusCode.Unauthorized } ? Loc.T("Login.Wrong") : ex.Message;
        }
        finally
        {
            LoginButton.IsEnabled = true;
        }
    }

    private async void Quick_Click(object sender, RoutedEventArgs e)
    {
        if (_api == null) return;
        ErrorText.Text = "";
        _quickCts?.Cancel();
        _quickCts = new CancellationTokenSource();
        var ct = _quickCts.Token;
        try
        {
            var qc = await _api.QuickConnectInitiateAsync(ct);
            QuickCode.Text = qc.Code;
            QuickCode.Visibility = Visibility.Visible;
            QuickButton.Visibility = Visibility.Collapsed;
            var until = DateTime.UtcNow.AddMinutes(10);
            while (!ct.IsCancellationRequested && DateTime.UtcNow < until)
            {
                await Task.Delay(2000, ct);
                var state = await _api.QuickConnectStateAsync(qc.Secret, ct);
                if (state.Authenticated)
                {
                    var auth = await _api.QuickConnectAuthenticateAsync(qc.Secret, ct);
                    await FinishAsync(auth);
                    return;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ErrorText.Text = ex.Message;
        }
        QuickCode.Visibility = Visibility.Collapsed;
        QuickButton.Visibility = Visibility.Visible;
    }

    private async Task FinishAsync(AuthResult auth)
    {
        _quickCts?.Cancel();
        var server = AppState.RememberServer(_info!, _api!.BaseUrl, AllowInvalidCert.IsChecked == true);
        var user = AppState.RememberUser(server, auth);
        var api = _api;
        _api = null; // handed over
        await AppState.ActivateAsync(server, user, api);
    }

    private void OtherServer_Click(object sender, RoutedEventArgs e)
    {
        _quickCts?.Cancel();
        LoginStep.Visibility = Visibility.Collapsed;
        ServerStep.Visibility = Visibility.Visible;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => NavigationService?.Navigate(new ProfilesPage());
}
