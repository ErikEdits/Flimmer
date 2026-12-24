using System.Globalization;
using System.Text.Json.Nodes;

namespace Flimmer.Core;

/// <summary>What SyncPlay steers: the video player in the app, a stand-in in the self test.</summary>
public interface ISyncTarget
{
    string? ItemId { get; }
    double Position { get; }
    bool Paused { get; }
    bool Ready { get; }
    Task LoadAsync(BaseItem item, long startTicks);
    void SetPaused(bool paused);
    void SeekTo(double seconds);
    void Stop();
}

public sealed class SyncGroup
{
    public string GroupId { get; set; } = "";
    public string GroupName { get; set; } = "";
    public string? State { get; set; }
    public List<string> Participants { get; set; } = new();
}

public sealed class ChatMessage
{
    public long Id { get; set; }
    public string GroupId { get; set; } = "";
    public string UserId { get; set; } = "";
    public string UserName { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTime Utc { get; set; }
}

/// <summary>
/// Watching together (Jellyfin SyncPlay): groups, a shared queue, pause/play/seek at the same moment
/// for everyone (server time), plus the chat of the Flimmer plugin.
/// </summary>
public static class SyncPlay
{
    private static TimeSpan _offset;            // server clock − local clock
    private static double _rttMs = 50;
    private static Timer? _ping, _chatPoll;
    private static long _chatSince;
    private static CancellationTokenSource? _pending; // scheduled pause/unpause

    public static SyncGroup? Group { get; private set; }
    public static bool InGroup => Group != null;
    public static string? State { get; private set; }
    public static List<(string PlaylistItemId, string ItemId)> Playlist { get; } = new();
    public static int PlayingIndex { get; private set; } = -1;
    public static string? PlaylistItemId => PlayingIndex >= 0 && PlayingIndex < Playlist.Count ? Playlist[PlayingIndex].PlaylistItemId : null;
    public static List<ChatMessage> Chat { get; } = new();
    public static string? LastCommand { get; private set; }

    /// <summary>Returns the target to steer (creates the player when needed).</summary>
    public static Func<ISyncTarget>? TargetFactory { get; set; }
    public static ISyncTarget? Target { get; private set; }

    public static event Action? Changed;
    public static event Action<ChatMessage>? ChatReceived;
    public static event Action<string>? Notice; // "Anna joined" etc.

    public static DateTime ServerNow => DateTime.UtcNow + _offset;

    public static void Init()
    {
        ServerSocket.Message -= OnMessage;
        ServerSocket.Message += OnMessage;
    }

    private static JellyfinApi Api => AppState.Api ?? throw new InvalidOperationException("offline");

    // ------------------------------------------------------------ time

    /// <summary>Estimates the server clock (like NTP): several samples, the fastest one counts.</summary>
    public static async Task SyncClockAsync()
    {
        var best = double.MaxValue;
        for (var i = 0; i < 4; i++)
        {
            var t0 = DateTime.UtcNow;
            var r = await Api.GetAsync<JsonObject>("/GetUtcTime");
            var t3 = DateTime.UtcNow;
            var t1 = ParseUtc((string?)r["RequestReceptionTime"]);
            var t2 = ParseUtc((string?)r["ResponseTransmissionTime"]);
            if (t1 == null || t2 == null) continue;
            var rtt = (t3 - t0).TotalMilliseconds - (t2.Value - t1.Value).TotalMilliseconds;
            if (rtt < best)
            {
                best = rtt;
                _offset = TimeSpan.FromTicks(((t1.Value - t0) + (t2.Value - t3)).Ticks / 2);
                _rttMs = Math.Max(1, rtt);
            }
        }
    }

    private static DateTime? ParseUtc(string? s) =>
        DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : null;

    private static string Iso(DateTime utc) => utc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------ groups

    public static async Task<List<SyncGroup>> ListAsync() => await Api.GetAsync<List<SyncGroup>>("/SyncPlay/List");

    public static async Task CreateAsync(string name)
    {
        await SyncClockAsync();
        await Api.PostAsync("/SyncPlay/New", new { GroupName = name });
    }

    public static async Task JoinAsync(string groupId)
    {
        await SyncClockAsync();
        await Api.PostAsync("/SyncPlay/Join", new { GroupId = groupId });
    }

    public static async Task LeaveAsync()
    {
        try { await Api.PostAsync("/SyncPlay/Leave"); }
        finally { Reset(); }
    }

    /// <summary>Starts items for the whole group (replaces the group's queue).</summary>
    public static Task StartAsync(IList<BaseItem> items, int start = 0, long startTicks = 0) =>
        Api.PostAsync("/SyncPlay/SetNewQueue", new { PlayingQueue = items.Select(i => i.Id).ToArray(), PlayingItemPosition = start, StartPositionTicks = startTicks });

    // what the user does in the player goes to the group; the player follows the server's commands
    public static Task RequestPauseAsync() => Safe(() => Api.PostAsync("/SyncPlay/Pause"));
    public static Task RequestUnpauseAsync() => Safe(() => Api.PostAsync("/SyncPlay/Unpause"));
    public static Task RequestSeekAsync(double seconds) => Safe(() => Api.PostAsync("/SyncPlay/Seek", new { PositionTicks = (long)(Math.Max(0, seconds) * TimeSpan.TicksPerSecond) }));
    public static Task RequestNextAsync() => PlaylistItemId is { } p ? Safe(() => Api.PostAsync("/SyncPlay/NextItem", new { PlaylistItemId = p })) : Task.CompletedTask;

    private static async Task Safe(Func<Task> a)
    {
        try { await a(); }
        catch (Exception ex) { Log.Warn("syncplay: " + ex.Message); }
    }

    private static void Reset()
    {
        _pending?.Cancel();
        _ping?.Dispose();
        _chatPoll?.Dispose();
        _ping = _chatPoll = null;
        Group = null;
        State = null;
        Playlist.Clear();
        PlayingIndex = -1;
        Chat.Clear();
        _chatSince = 0;
        Target = null;
        Changed?.Invoke();
    }

    // ------------------------------------------------------------ server messages

    private static void OnMessage(string type, JsonNode? data)
    {
        if (type == "SyncPlayGroupUpdate") OnGroupUpdate(data);
        else if (type == "SyncPlayCommand") OnCommand(data);
    }

    private static void OnGroupUpdate(JsonNode? msg)
    {
        var kind = (string?)msg?["Type"];
        var data = msg?["Data"];
        switch (kind)
        {
            case "GroupJoined":
                Group = new SyncGroup
                {
                    GroupId = (string?)data?["GroupId"] ?? (string?)msg?["GroupId"] ?? "",
                    GroupName = (string?)data?["GroupName"] ?? "",
                    State = (string?)data?["State"],
                    Participants = data?["Participants"]?.AsArray().Select(p => (string?)p ?? "").ToList() ?? new(),
                };
                State = Group.State;
                Log.Info($"SyncPlay: joined {Group.GroupName}");
                _ping?.Dispose();
                _ping = new Timer(_ => _ = PingAsync(), null, TimeSpan.Zero, TimeSpan.FromSeconds(15));
                StartChat();
                break;
            case "UserJoined":
                if (Group != null && (string?)data is { } joined && !Group.Participants.Contains(joined)) Group.Participants.Add(joined);
                Notice?.Invoke(string.Format(Loc.T("Sync.UserJoined"), (string?)data));
                break;
            case "UserLeft":
                if (Group != null && (string?)data is { } left) Group.Participants.Remove(left);
                Notice?.Invoke(string.Format(Loc.T("Sync.UserLeft"), (string?)data));
                break;
            case "GroupLeft" or "NotInGroup" or "GroupDoesNotExist":
                Log.Info("SyncPlay: left the group (" + kind + ")");
                Reset();
                return;
            case "StateUpdate":
                State = (string?)data?["State"];
                if (Group != null) Group.State = State;
                break;
            case "PlayQueue":
                _ = OnPlayQueueAsync(data);
                break;
            case "LibraryAccessDenied":
                Notice?.Invoke(Loc.T("Sync.NoAccess"));
                break;
        }
        Changed?.Invoke();
    }

    private static async Task OnPlayQueueAsync(JsonNode? d)
    {
        var reason = (string?)d?["Reason"];
        var oldId = PlaylistItemId;
        Playlist.Clear();
        foreach (var p in d?["Playlist"]?.AsArray() ?? new JsonArray())
            Playlist.Add(((string?)p?["PlaylistItemId"] ?? "", (string?)p?["ItemId"] ?? ""));
        PlayingIndex = (int?)d?["PlayingItemIndex"] ?? -1;
        var start = (long?)d?["StartPositionTicks"] ?? 0;
        Changed?.Invoke();
        if (PlayingIndex < 0 || PlayingIndex >= Playlist.Count) return;
        // only a new item (or a restart of it) needs loading; reordering the queue does not
        if (reason is not ("NewPlaylist" or "SetCurrentItem" or "NextItem" or "PreviousItem") && oldId == PlaylistItemId) return;
        try
        {
            var item = await Api.GetItemAsync(Playlist[PlayingIndex].ItemId);
            var target = await OnUiAsync(() => TargetFactory?.Invoke());
            if (target == null) return;
            Target = target;
            await OnUiAsync(() => target.LoadAsync(item, start));
            // wait until the file is there, then tell the group we are ready
            for (var i = 0; i < 300 && !target.Ready; i++) await Task.Delay(100);
            await SendReadyAsync(isPlaying: false);
        }
        catch (Exception ex) { Log.Warn("syncplay queue: " + ex.Message); }
    }

    private static Task SendReadyAsync(bool isPlaying)
    {
        var t = Target;
        return Safe(() => Api.PostAsync("/SyncPlay/Ready", new
        {
            When = Iso(ServerNow),
            PositionTicks = (long)((t?.Position ?? 0) * TimeSpan.TicksPerSecond),
            IsPlaying = isPlaying,
            PlaylistItemId,
        }));
    }

    private static void OnCommand(JsonNode? d)
    {
        var cmd = (string?)d?["Command"];
        var when = ParseUtc((string?)d?["When"]) ?? ServerNow;
        var pos = ((long?)d?["PositionTicks"] ?? 0) / (double)TimeSpan.TicksPerSecond;
        LastCommand = cmd;
        Log.Info($"SyncPlay: {cmd} at {pos:0.0}s");
        var target = Target;
        if (target == null) return;
        _pending?.Cancel();
        var cts = _pending = new CancellationTokenSource();
        var localWhen = when - _offset;
        var delay = localWhen - DateTime.UtcNow;
        switch (cmd)
        {
            case "Unpause":
                _ = OnUiAsync(async () =>
                {
                    if (delay > TimeSpan.Zero)
                    {
                        target.SeekTo(pos);
                        try { await Task.Delay(delay, cts.Token); } catch { return; }
                        target.SetPaused(false);
                    }
                    else
                    {
                        // late: jump ahead by the time that already passed
                        target.SeekTo(pos - delay.TotalSeconds);
                        target.SetPaused(false);
                    }
                });
                break;
            case "Pause":
                _ = OnUiAsync(async () =>
                {
                    if (delay > TimeSpan.Zero) { try { await Task.Delay(delay, cts.Token); } catch { return; } }
                    target.SetPaused(true);
                    target.SeekTo(pos);
                });
                break;
            case "Seek":
                _ = OnUiAsync(async () =>
                {
                    target.SetPaused(true);
                    target.SeekTo(pos);
                    await Task.Delay(400);
                    for (var i = 0; i < 100 && !target.Ready; i++) await Task.Delay(100);
                    await SendReadyAsync(isPlaying: false);
                });
                break;
            case "Stop":
                _ = OnUiAsync(() => { target.Stop(); return 0; });
                break;
        }
        Changed?.Invoke();
    }

    /// <summary>The player reached the end: the group moves on.</summary>
    public static void OnTargetEnded()
    {
        if (InGroup && PlayingIndex < Playlist.Count - 1) _ = RequestNextAsync();
    }

    private static Task PingAsync() => Safe(() => Api.PostAsync("/SyncPlay/Ping", new { Ping = (long)_rttMs }));

    private static async Task<T> OnUiAsync<T>(Func<T> f)
    {
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d == null || d.CheckAccess()) return f();
        return await d.InvokeAsync(f);
    }

    private static async Task OnUiAsync(Func<Task> f)
    {
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d == null || d.CheckAccess()) { await f(); return; }
        await d.InvokeAsync(f).Task.Unwrap();
    }

    // ------------------------------------------------------------ chat (Flimmer plugin)

    public static bool ChatAvailable => AppState.HasPlugin("chat");

    private static void StartChat()
    {
        _chatPoll?.Dispose();
        Chat.Clear();
        _chatSince = 0;
        if (!ChatAvailable) return;
        _chatPoll = new Timer(_ => _ = PollChatAsync(), null, TimeSpan.Zero, TimeSpan.FromSeconds(2));
    }

    private static int _polling;

    public static async Task PollChatAsync()
    {
        if (Group == null || Interlocked.Exchange(ref _polling, 1) == 1) return;
        try
        {
            var list = await Api.GetAsync<List<ChatMessage>>($"/Flimmer/Chat/{Group.GroupId}?since={_chatSince}");
            foreach (var m in list.Where(m => m.Id > _chatSince))
            {
                _chatSince = m.Id;
                Chat.Add(m);
                if (Chat.Count > 300) Chat.RemoveAt(0);
                ChatReceived?.Invoke(m);
            }
        }
        catch (Exception ex) { Log.Warn("chat: " + ex.Message); }
        finally { Interlocked.Exchange(ref _polling, 0); }
    }

    public static async Task SendChatAsync(string text)
    {
        if (Group == null || string.IsNullOrWhiteSpace(text)) return;
        await Api.PostAsync("/Flimmer/Chat/" + Group.GroupId, new { text = text.Trim() });
        await PollChatAsync();
    }
}
