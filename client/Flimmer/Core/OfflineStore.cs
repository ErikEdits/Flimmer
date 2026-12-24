using System.IO;

namespace Flimmer.Core;

public enum DownloadState { Queued, Downloading, Paused, Done, Failed }

public sealed class DownloadedSubtitle
{
    public int Index { get; set; }
    public string? Language { get; set; }
    public string? Title { get; set; }
    public string Format { get; set; } = "srt";
    public string Path { get; set; } = "";
    public bool IsDefault { get; set; }
    public bool IsForced { get; set; }
}

public sealed class DownloadEntry
{
    public string ItemId { get; set; } = "";
    public BaseItem Item { get; set; } = new();
    public string? MediaSourceId { get; set; }
    public string Quality { get; set; } = "original";
    public string FilePath { get; set; } = "";
    public long TotalBytes { get; set; }
    public long BytesDone { get; set; }
    public DownloadState State { get; set; } = DownloadState.Queued;
    public string? Error { get; set; }
    public int Order { get; set; }
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? DoneUtc { get; set; }
    public DateTime? NotBeforeLocal { get; set; } // scheduled download
    public string? PosterPath { get; set; }
    public string? BackdropPath { get; set; }
    public List<DownloadedSubtitle> Subtitles { get; set; } = new();

    public bool FileAvailable => State == DownloadState.Done && File.Exists(FilePath);
    public double Percent => TotalBytes > 0 ? Math.Min(100, 100.0 * BytesDone / TotalBytes) : 0;
}

public sealed class OfflineSeries
{
    public BaseItem Item { get; set; } = new();
    public string? PosterPath { get; set; }
    public string? BackdropPath { get; set; }
}

/// <summary>Progress watched while offline (or not yet confirmed by the server).</summary>
public sealed class LocalProgress
{
    public long PositionTicks { get; set; }
    public bool Played { get; set; }
    public DateTime LastPlayedUtc { get; set; }
    public bool Dirty { get; set; }
}

public sealed class OfflineSession
{
    public string ItemId { get; set; } = "";
    public DateTime StartedUtc { get; set; }
    public DateTime EndedUtc { get; set; }
    public long WatchedTicks { get; set; }
    public long PositionTicks { get; set; }
    public bool Played { get; set; }
}

public sealed class PendingUserData
{
    public bool? IsFavorite { get; set; }
    public double? Rating { get; set; }
    public bool ClearRating { get; set; }
    public DateTime ChangedUtc { get; set; }
}

public sealed class SyncLogEntry
{
    public DateTime Utc { get; set; }
    public string Text { get; set; } = "";
    public bool IsError { get; set; }
}

public sealed class OfflineData
{
    public Dictionary<string, DownloadEntry> Downloads { get; set; } = new();
    public Dictionary<string, OfflineSeries> Series { get; set; } = new();
    /// <summary>Album metadata of downloaded songs (key: album id).</summary>
    public Dictionary<string, OfflineSeries> Albums { get; set; } = new();
    public Dictionary<string, LocalProgress> Progress { get; set; } = new();
    public List<OfflineSession> Sessions { get; set; } = new();
    public Dictionary<string, PendingUserData> PendingUserData { get; set; } = new();
    public List<SyncLogEntry> SyncLog { get; set; } = new();
}

/// <summary>Everything the client keeps for offline use, per server+user, in one JSON file.</summary>
public static class OfflineStore
{
    private static readonly object Gate = new();
    private static string? _file;
    public static OfflineData Data { get; private set; } = new();

    public static event Action? Changed;

    public static string MediaDir(string serverId, string userId) => Paths.Ensure(Path.Combine(Paths.Offline, $"{serverId}_{userId}"));

    public static void Load(string serverId, string userId)
    {
        lock (Gate)
        {
            _file = Path.Combine(MediaDir(serverId, userId), "library.json");
            Data = Json.Load<OfflineData>(_file) ?? new OfflineData();
            foreach (var d in Data.Downloads.Values)
                if (d.State == DownloadState.Downloading) d.State = DownloadState.Queued; // resume after restart
        }
        Changed?.Invoke();
    }

    public static void Save(bool notify = true)
    {
        lock (Gate)
        {
            if (_file == null) return;
            if (Data.SyncLog.Count > 300) Data.SyncLog.RemoveRange(0, Data.SyncLog.Count - 300);
            Json.Save(_file, Data);
        }
        if (notify) Changed?.Invoke();
    }

    public static void Mutate(Action<OfflineData> change, bool notify = true)
    {
        lock (Gate) change(Data);
        Save(notify);
    }

    public static DownloadEntry? Get(string itemId)
    {
        lock (Gate) return Data.Downloads.TryGetValue(itemId, out var d) ? d : null;
    }

    public static DownloadEntry? Playable(string itemId)
    {
        var d = Get(itemId);
        return d is { FileAvailable: true } ? d : null;
    }

    public static List<DownloadEntry> AllDownloads()
    {
        lock (Gate) return Data.Downloads.Values.OrderBy(d => d.Order).ToList();
    }

    public static long UsedBytes()
    {
        lock (Gate) return Data.Downloads.Values.Sum(d => d.State == DownloadState.Done ? d.TotalBytes : d.BytesDone);
    }

    /// <summary>Records playback progress locally. Dirty = must still be sent to the server.</summary>
    public static void RecordProgress(string itemId, long positionTicks, bool played, bool dirty)
    {
        Mutate(d =>
        {
            d.Progress[itemId] = new LocalProgress
            {
                PositionTicks = played ? 0 : positionTicks,
                Played = played,
                LastPlayedUtc = DateTime.UtcNow,
                Dirty = dirty || (d.Progress.TryGetValue(itemId, out var old) && old.Dirty),
            };
            if (d.Downloads.TryGetValue(itemId, out var dl))
            {
                dl.Item.UserData ??= new UserItemData();
                dl.Item.UserData.PlaybackPositionTicks = played ? 0 : positionTicks;
                dl.Item.UserData.Played = played;
                dl.Item.UserData.LastPlayedDate = DateTime.UtcNow;
                if (dl.Item.RunTimeTicks is long r && r > 0) dl.Item.UserData.PlayedPercentage = played ? 100 : 100.0 * positionTicks / r;
            }
        }, notify: false);
    }

    public static void AddSession(OfflineSession s) => Mutate(d => d.Sessions.Add(s), notify: false);

    public static void SetPendingUserData(string itemId, Action<PendingUserData> change) => Mutate(d =>
    {
        if (!d.PendingUserData.TryGetValue(itemId, out var p)) d.PendingUserData[itemId] = p = new PendingUserData();
        change(p);
        p.ChangedUtc = DateTime.UtcNow;
    });

    public static void AddLog(string text, bool error = false) =>
        Mutate(d => d.SyncLog.Add(new SyncLogEntry { Utc = DateTime.UtcNow, Text = text, IsError = error }));

    public static int PendingCount
    {
        get
        {
            lock (Gate) return Data.Progress.Count(p => p.Value.Dirty) + Data.PendingUserData.Count + Data.Sessions.Count;
        }
    }

    /// <summary>Applies local (newer) progress on top of items loaded from the server or the offline library.</summary>
    public static void Overlay(BaseItem item)
    {
        LocalProgress? p;
        lock (Gate) Data.Progress.TryGetValue(item.Id, out p);
        if (p is not { Dirty: true }) return;
        item.UserData ??= new UserItemData();
        item.UserData.PlaybackPositionTicks = p.PositionTicks;
        item.UserData.Played = p.Played;
        item.UserData.PlayedPercentage = item.RunTimeTicks is long r && r > 0 ? (p.Played ? 100 : 100.0 * p.PositionTicks / r) : null;
    }
}
