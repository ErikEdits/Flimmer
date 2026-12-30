using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;

namespace Flimmer.Core;

/// <summary>Global state: settings, the logged-in server/user and the online/offline state.</summary>
public static class AppState
{
    public static DeviceSettings Device { get; private set; } = new();
    public static ServerStore Store { get; private set; } = new();
    public static SavedServer? Server { get; private set; }
    public static SavedUser? User { get; private set; }
    public static JellyfinApi? Api { get; private set; }
    public static UserPrefs Prefs { get; private set; } = new();
    public static FlimmerInfo? Plugin { get; private set; }
    public static bool IsAdmin => User?.IsAdmin == true;
    /// <summary>May schedule and cancel live TV recordings.</summary>
    public static bool CanRecord => User?.CanRecord == true || IsAdmin;

    private static bool _online;
    public static bool IsOnline => _online && !Device.ForceOffline;

    /// <summary>Raised on the UI thread when online/offline changes.</summary>
    public static event Action<bool>? OnlineChanged;
    public static event Action? SessionChanged;

    private static CancellationTokenSource? _monitor;

    public static void Init()
    {
        Device = DeviceSettings.Load();
        Store = ServerStore.Load();
        Loc.SetLanguage(Device.Language);
    }

    public static bool HasPlugin(string feature) => Plugin?.Features.Contains(feature) == true;

    // ------------------------------------------------------------ server / user handling

    /// <summary>Tries the server's addresses (last working first) and returns an api bound to the first that answers.</summary>
    public static async Task<(JellyfinApi api, PublicSystemInfo info)?> ConnectAsync(SavedServer server)
    {
        var order = new List<string>();
        if (server.LastWorkingAddress != null) order.Add(server.LastWorkingAddress);
        order.AddRange(server.Addresses.Where(a => a != server.LastWorkingAddress));
        foreach (var addr in order)
        {
            var api = new JellyfinApi(addr, Device.DeviceId, server.AllowInvalidCertificate);
            try
            {
                var info = await api.GetPublicInfoAsync();
                server.LastWorkingAddress = api.BaseUrl;
                return (api, info);
            }
            catch
            {
                api.Dispose();
            }
        }
        return null;
    }

    public static SavedServer RememberServer(PublicSystemInfo info, string address, bool allowInvalidCert)
    {
        var id = info.Id ?? address;
        var s = Store.Find(id);
        if (s == null)
        {
            s = new SavedServer { Id = id };
            Store.Servers.Add(s);
        }
        s.Name = info.ServerName ?? address;
        var norm = JellyfinApi.Normalize(address);
        if (!s.Addresses.Contains(norm)) s.Addresses.Insert(0, norm);
        if (info.LocalAddress is { Length: > 0 } local && !s.Addresses.Contains(JellyfinApi.Normalize(local)))
            s.Addresses.Insert(0, JellyfinApi.Normalize(local)); // LAN address first
        s.LastWorkingAddress = norm;
        s.AllowInvalidCertificate = allowInvalidCert;
        Store.Save();
        return s;
    }

    public static SavedUser RememberUser(SavedServer server, AuthResult auth)
    {
        var u = server.Users.FirstOrDefault(x => x.Id == auth.User!.Id);
        if (u == null)
        {
            u = new SavedUser { Id = auth.User!.Id };
            server.Users.Add(u);
        }
        u.Name = auth.User!.Name;
        u.ImageTag = auth.User.PrimaryImageTag;
        u.IsAdmin = auth.User.Policy?.IsAdministrator == true;
        u.CanRecord = u.IsAdmin || auth.User.Policy?.EnableLiveTvManagement == true;
        u.ProtectedToken = Secret.Protect(auth.AccessToken ?? "");
        u.LastUsed = DateTime.UtcNow;
        Store.Save();
        return u;
    }

    /// <summary>Activates a saved user. Works offline too (then only downloads are available).</summary>
    public static async Task ActivateAsync(SavedServer server, SavedUser user, JellyfinApi? api)
    {
        Api?.Dispose();
        Server = server;
        User = user;
        user.LastUsed = DateTime.UtcNow;
        Device.LastServerId = server.Id;
        Device.LastUserId = user.Id;
        Device.Save();
        Store.Save();

        Api = api ?? new JellyfinApi(server.LastWorkingAddress ?? server.Addresses.FirstOrDefault() ?? "http://localhost:8096", Device.DeviceId, server.AllowInvalidCertificate);
        Api.Token = Secret.Unprotect(user.ProtectedToken);
        Api.UserId = user.Id;

        Prefs = Json.Load<UserPrefs>(UserPrefs.FileFor(server.Id, user.Id)) ?? new UserPrefs();
        _online = api != null;
        if (_online)
        {
            try
            {
                var me = await Api.GetMeAsync();
                user.IsAdmin = me.Policy?.IsAdministrator == true;
                user.CanRecord = user.IsAdmin || me.Policy?.EnableLiveTvManagement == true;
                user.ImageTag = me.PrimaryImageTag;
                Store.Save();
            }
            catch (ApiException ex) when (ex.Status == System.Net.HttpStatusCode.Unauthorized)
            {
                throw;
            }
            catch { _online = false; }
        }
        if (_online) await LoadPluginAsync();
        SessionChanged?.Invoke();
        StartMonitor();
    }

    public static async Task LoadPluginAsync()
    {
        Plugin = Api == null ? null : await Api.GetFlimmerInfoAsync();
        if (Plugin != null && HasPlugin("userSettings")) await PullPrefsAsync();
    }

    public static async Task LogoutAsync()
    {
        if (Api != null && IsOnline) await Api.LogoutAsync();
        if (Server != null && User != null)
        {
            Server.Users.Remove(User);
            Store.Save();
        }
        StopMonitor();
        Api?.Dispose();
        Api = null;
        User = null;
        Plugin = null;
        SessionChanged?.Invoke();
    }

    public static void SwitchUser()
    {
        StopMonitor();
        User = null;
        Plugin = null;
        SessionChanged?.Invoke();
    }

    public static string HashPin(string pin) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("flimmer-pin:" + pin)));

    // ------------------------------------------------------------ prefs sync (via plugin)

    public static void SavePrefs()
    {
        if (Server == null || User == null) return;
        Prefs.UpdatedUtcTicks = DateTime.UtcNow.Ticks;
        Json.Save(UserPrefs.FileFor(Server.Id, User.Id), Prefs);
        _ = PushPrefsAsync();
    }

    private static async Task PushPrefsAsync()
    {
        if (Api == null || !IsOnline || !HasPlugin("userSettings")) return;
        try
        {
            var node = JsonSerializer.SerializeToNode(Prefs, Json.Options)!;
            await Api.SaveFlimmerUserSettingsAsync(node);
        }
        catch (Exception ex) { Log.Warn("Prefs push failed: " + ex.Message); }
    }

    private static async Task PullPrefsAsync()
    {
        try
        {
            var text = await Api!.GetFlimmerUserSettingsAsync();
            var remote = JsonSerializer.Deserialize<UserPrefs>(text, Json.Options);
            if (remote != null && remote.UpdatedUtcTicks > Prefs.UpdatedUtcTicks)
            {
                Prefs = remote;
                Json.Save(UserPrefs.FileFor(Server!.Id, User!.Id), Prefs);
            }
            else if (remote == null || remote.UpdatedUtcTicks < Prefs.UpdatedUtcTicks)
            {
                await PushPrefsAsync();
            }
        }
        catch (Exception ex) { Log.Warn("Prefs pull failed: " + ex.Message); }
    }

    // ------------------------------------------------------------ connectivity

    public static void SetForceOffline(bool value)
    {
        Device.ForceOffline = value;
        Device.Save();
        RaiseOnline();
        if (!value) _ = CheckNowAsync();
    }

    private static void StartMonitor()
    {
        StopMonitor();
        _monitor = new CancellationTokenSource();
        var ct = _monitor.Token;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkChanged;
        NetworkChange.NetworkAddressChanged += OnAddressChanged;
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try { await Task.Delay(_online ? 30_000 : _serverStarting ? 3_000 : 10_000, ct); } catch { break; }
                await CheckNowAsync();
            }
        }, ct);
    }

    private static void StopMonitor()
    {
        _monitor?.Cancel();
        _monitor = null;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkChanged;
        NetworkChange.NetworkAddressChanged -= OnAddressChanged;
    }

    private static void OnNetworkChanged(object? s, NetworkAvailabilityEventArgs e) => _ = CheckNowAsync();
    private static void OnAddressChanged(object? s, EventArgs e) => _ = CheckNowAsync();

    private static readonly SemaphoreSlim CheckGate = new(1, 1);

    public static async Task CheckNowAsync()
    {
        if (Api == null || Server == null) return;
        if (!await CheckGate.WaitAsync(0)) return;
        try
        {
            var ok = await Api.PingAsync();
            if (!ok)
            {
                // LAN <-> internet switch: try the other addresses
                var res = await ConnectAsync(Server);
                if (res is { } r)
                {
                    Api.SetBaseUrl(r.api.BaseUrl);
                    r.api.Dispose();
                    Store.Save();
                    ok = true;
                }
            }
            // /System/Ping already answers while Jellyfin is still starting; the real api then returns 503 for a few
            // seconds. Only count as reachable once a request for the user works (else pages load with errors).
            if (ok && !_online) ok = await ReadyAsync();
            if (ok != _online)
            {
                _online = ok;
                Log.Info(ok ? "Server reachable again" : "Server not reachable -> offline");
                if (ok && Plugin == null) await LoadPluginAsync();
                RaiseOnline();
            }
        }
        finally
        {
            CheckGate.Release();
        }
    }

    /// <summary>True while the server answers but is still starting (503): it is checked again sooner.</summary>
    private static bool _serverStarting;

    private static async Task<bool> ReadyAsync()
    {
        try
        {
            await Api!.GetMeAsync();
            _serverStarting = false;
            return true;
        }
        catch (ApiException ex) when (ex.Status == System.Net.HttpStatusCode.ServiceUnavailable)
        {
            if (!_serverStarting) Log.Info("Server answers but is still starting – waiting");
            _serverStarting = true;
            return false;
        }
        catch (ApiException ex) when (ex.Status != null)
        {
            _serverStarting = false;
            return true; // answers properly (e.g. 401: the login page handles it)
        }
        catch
        {
            _serverStarting = false;
            return false;
        }
    }

    private static void RaiseOnline()
    {
        var v = IsOnline;
        Application.Current?.Dispatcher.BeginInvoke(() => OnlineChanged?.Invoke(v));
    }
}
