using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Flimmer.Services;

/// <summary>One playback session the client recorded while offline.</summary>
public sealed class OfflineSession
{
    /// <summary>Gets or sets the item id.</summary>
    public Guid ItemId { get; set; }

    /// <summary>Gets or sets when watching started (UTC).</summary>
    public DateTime StartedUtc { get; set; }

    /// <summary>Gets or sets when watching ended (UTC).</summary>
    public DateTime EndedUtc { get; set; }

    /// <summary>Gets or sets how much was actually watched, in ticks.</summary>
    public long WatchedTicks { get; set; }

    /// <summary>Gets or sets the last position, in ticks.</summary>
    public long PositionTicks { get; set; }

    /// <summary>Gets or sets a value indicating whether the item was watched to the end.</summary>
    public bool Played { get; set; }

    /// <summary>Gets or sets when the server received the session (UTC).</summary>
    public DateTime? ReceivedUtc { get; set; }
}

/// <summary>
/// Files of the plugin: per-user settings JSON and offline sessions (JSON lines), under &lt;DataPath&gt;/flimmer.
/// </summary>
public sealed class FlimmerStore
{
    /// <summary>JSON options used everywhere in the plugin (camelCase).</summary>
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new FlexibleGuidConverter() }
    };

    private readonly string _root;
    private readonly ILogger<FlimmerStore> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly SemaphoreSlim _appendLock = new(1, 1);

    /// <summary>Initializes a new instance of the <see cref="FlimmerStore"/> class.</summary>
    /// <param name="paths">Application paths.</param>
    /// <param name="logger">Logger.</param>
    public FlimmerStore(IApplicationPaths paths, ILogger<FlimmerStore> logger)
    {
        _root = Path.Combine(paths.DataPath, "flimmer");
        _logger = logger;
    }

    private string UserFile(Guid userId) => Path.Combine(_root, "users", userId.ToString("N") + ".json");

    private string OfflineFile(Guid userId) => Path.Combine(_root, "offline", userId.ToString("N") + ".jsonl");

    /// <summary>Reads the stored settings JSON of a user.</summary>
    /// <param name="userId">User id.</param>
    /// <returns>The JSON text ("{}" if none).</returns>
    public async Task<string> ReadSettingsAsync(Guid userId)
    {
        var file = UserFile(userId);
        if (!File.Exists(file))
        {
            return "{}";
        }

        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            return await File.ReadAllTextAsync(file, Encoding.UTF8).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Stores the settings JSON of a user (atomic replace).</summary>
    /// <param name="userId">User id.</param>
    /// <param name="json">Validated JSON object text.</param>
    /// <returns>A task.</returns>
    public async Task WriteSettingsAsync(Guid userId, string json)
    {
        var file = UserFile(userId);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            var tmp = file + ".tmp";
            await File.WriteAllTextAsync(tmp, json, new UTF8Encoding(false)).ConfigureAwait(false);
            File.Move(tmp, file, true);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Reads all offline sessions of a user.</summary>
    /// <param name="userId">User id.</param>
    /// <returns>The sessions.</returns>
    public async Task<List<OfflineSession>> ReadOfflineAsync(Guid userId)
    {
        var file = OfflineFile(userId);
        var list = new List<OfflineSession>();
        if (!File.Exists(file))
        {
            return list;
        }

        string[] lines;
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            lines = await File.ReadAllLinesAsync(file, Encoding.UTF8).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }

        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                var s = JsonSerializer.Deserialize<OfflineSession>(line, JsonOptions);
                if (s is not null)
                {
                    list.Add(s);
                }
            }
            catch (JsonException ex)
            {
                _logger.LogWarning(ex, "Flimmer: skipping broken line in {File}", file);
            }
        }

        return list;
    }

    /// <summary>Appends offline sessions that are not stored yet (dedupe by item id + start time).</summary>
    /// <param name="userId">User id.</param>
    /// <param name="sessions">Sessions from the client.</param>
    /// <returns>The sessions that were new and got stored.</returns>
    public async Task<List<OfflineSession>> AppendOfflineAsync(Guid userId, IEnumerable<OfflineSession> sessions)
    {
        await _appendLock.WaitAsync().ConfigureAwait(false);
        try
        {
            return await AppendOfflineCoreAsync(userId, sessions).ConfigureAwait(false);
        }
        finally
        {
            _appendLock.Release();
        }
    }

    private async Task<List<OfflineSession>> AppendOfflineCoreAsync(Guid userId, IEnumerable<OfflineSession> sessions)
    {
        var existing = await ReadOfflineAsync(userId).ConfigureAwait(false);
        var keys = new HashSet<string>(existing.Select(Key), StringComparer.Ordinal);
        var added = new List<OfflineSession>();
        foreach (var s in sessions)
        {
            if (keys.Add(Key(s)))
            {
                s.ReceivedUtc = DateTime.UtcNow;
                added.Add(s);
            }
        }

        if (added.Count == 0)
        {
            return added;
        }

        var file = OfflineFile(userId);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var sb = new StringBuilder();
        foreach (var s in added)
        {
            sb.Append(JsonSerializer.Serialize(s, JsonOptions)).Append('\n');
        }

        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            await File.AppendAllTextAsync(file, sb.ToString(), new UTF8Encoding(false)).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }

        return added;
    }

    private static string Key(OfflineSession s)
        => s.ItemId.ToString("N") + "|" + s.StartedUtc.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>Reads GUIDs in any format (Jellyfin ids come without dashes) and writes them without dashes like Jellyfin.</summary>
public sealed class FlexibleGuidConverter : System.Text.Json.Serialization.JsonConverter<Guid>
{
    /// <inheritdoc />
    public override Guid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String && Guid.TryParse(reader.GetString(), out var g))
        {
            return g;
        }

        if (reader.TokenType == JsonTokenType.Null)
        {
            return Guid.Empty;
        }

        throw new JsonException("Expected a GUID string.");
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToString("N"));
}
