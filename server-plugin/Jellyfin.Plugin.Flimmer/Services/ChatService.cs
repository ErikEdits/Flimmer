using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.Flimmer.Services;

/// <summary>
/// In-memory chat of SyncPlay groups (people watching together). Nothing is written to disk:
/// each group keeps at most <see cref="MaxMessagesPerGroup"/> messages, none older than <see cref="MaxAge"/>.
/// </summary>
public sealed class ChatService
{
    /// <summary>Messages kept per group.</summary>
    public const int MaxMessagesPerGroup = 200;

    /// <summary>Longest message text (characters).</summary>
    public const int MaxTextLength = 500;

    /// <summary>Messages older than this are dropped.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(12);

    private static readonly TimeSpan SweepInterval = TimeSpan.FromMinutes(10);

    private readonly object _lock = new();
    private readonly Dictionary<Guid, Queue<ChatMessage>> _groups = new();
    private DateTime _lastSweep = DateTime.UtcNow;

    // Ids start at the current Unix time in ms, so they keep growing across server restarts
    // (a client polling with an old "since" still gets the new messages).
    private long _lastId = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>Stores a message and returns it.</summary>
    /// <param name="groupId">SyncPlay group id.</param>
    /// <param name="userId">Sender id.</param>
    /// <param name="userName">Sender name.</param>
    /// <param name="text">Already cleaned text (see <see cref="CleanText"/>).</param>
    /// <returns>The stored message.</returns>
    public ChatMessage Add(Guid groupId, Guid userId, string userName, string text)
    {
        var now = DateTime.UtcNow;
        lock (_lock)
        {
            var msg = new ChatMessage(++_lastId, groupId.ToString("N"), userId.ToString("N"), userName, text, now);
            if (!_groups.TryGetValue(groupId, out var queue))
            {
                queue = new Queue<ChatMessage>();
                _groups[groupId] = queue;
            }

            queue.Enqueue(msg);
            while (queue.Count > MaxMessagesPerGroup)
            {
                queue.Dequeue();
            }

            if (now - _lastSweep > SweepInterval)
            {
                Sweep(now);
            }

            return msg;
        }
    }

    /// <summary>Messages of a group with an id greater than <paramref name="since"/>, oldest first.</summary>
    /// <param name="groupId">SyncPlay group id.</param>
    /// <param name="since">Last id the caller already has (0 = all).</param>
    /// <returns>Messages.</returns>
    public IReadOnlyList<ChatMessage> Get(Guid groupId, long since)
    {
        var now = DateTime.UtcNow;
        lock (_lock)
        {
            if (!_groups.TryGetValue(groupId, out var queue))
            {
                return Array.Empty<ChatMessage>();
            }

            DropOld(queue, now);
            if (queue.Count == 0)
            {
                _groups.Remove(groupId);
                return Array.Empty<ChatMessage>();
            }

            return queue.Where(m => m.Id > since).ToList();
        }
    }

    /// <summary>Trims the text, removes control characters (newlines stay) and cuts it to <see cref="MaxTextLength"/>.</summary>
    /// <param name="text">Raw text.</param>
    /// <returns>Clean text, empty if nothing is left.</returns>
    public static string CleanText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var chars = text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Where(c => c == '\n' || !char.IsControl(c))
            .ToArray();
        var clean = new string(chars).Trim();
        if (clean.Length > MaxTextLength)
        {
            var cut = MaxTextLength;
            if (char.IsHighSurrogate(clean[cut - 1]))
            {
                cut--;
            }

            clean = clean[..cut].TrimEnd();
        }

        return clean;
    }

    private static void DropOld(Queue<ChatMessage> queue, DateTime now)
    {
        while (queue.Count > 0 && now - queue.Peek().Utc > MaxAge)
        {
            queue.Dequeue();
        }
    }

    private void Sweep(DateTime now)
    {
        _lastSweep = now;
        foreach (var id in _groups.Keys.ToList())
        {
            var queue = _groups[id];
            DropOld(queue, now);
            if (queue.Count == 0)
            {
                _groups.Remove(id);
            }
        }
    }
}

/// <summary>One chat message.</summary>
/// <param name="Id">Increasing id.</param>
/// <param name="GroupId">SyncPlay group id (no dashes).</param>
/// <param name="UserId">Sender id (no dashes).</param>
/// <param name="UserName">Sender name.</param>
/// <param name="Text">Message text.</param>
/// <param name="Utc">Time the server received it (UTC).</param>
public sealed record ChatMessage(long Id, string GroupId, string UserId, string UserName, string Text, DateTime Utc);
