using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.FlimmerTools.Configuration;

namespace Jellyfin.Plugin.FlimmerTools.Services;

/// <summary>
/// The "Auffangordner": many programs ignore the folder they run in and save into their own default folder
/// (usually the Downloads folder of the user Jellyfin runs as). Files that appear there during a run are moved
/// into the run's target folder afterwards.
/// </summary>
internal static class CatchFolderMover
{
    /// <summary>Files that are still being downloaded or written.</summary>
    private static readonly HashSet<string> Unfinished = new(StringComparer.OrdinalIgnoreCase)
    {
        ".part", ".tmp", ".temp", ".ytdl", ".crdownload", ".partial", ".download", ".aria2", ".!qb", ".opdownload"
    };

    private static readonly EnumerationOptions Walk = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
    };

    private const int MaxEntries = 50000;

    /// <summary>Gets how long a file must stay untouched before it is moved while other programs still run.</summary>
    internal static TimeSpan QuietTime { get; set; } = TimeSpan.FromSeconds(15);

    private static StringComparison Cmp => ToolScanner.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>
    /// The default: the Downloads folder of the user Jellyfin runs as (Linux/macOS, e.g. /var/lib/jellyfin/Downloads).
    /// None on Windows: Jellyfin often runs under the person's own account there, and their browser downloads would be moved.
    /// </summary>
    /// <returns>Path or null.</returns>
    public static string? DefaultPath()
    {
        if (ToolScanner.IsWindows)
        {
            return null;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrEmpty(home) || home == "/" ? null : Path.Combine(home, "Downloads");
    }

    /// <summary>The catch folder in use, or null when switched off or not set.</summary>
    /// <param name="cfg">Settings.</param>
    /// <returns>Full path or null.</returns>
    public static string? Effective(PluginConfiguration? cfg)
    {
        if (cfg == null || !cfg.UseCatchFolder)
        {
            return null;
        }

        var p = string.IsNullOrWhiteSpace(cfg.CatchFolder) ? DefaultPath() : cfg.CatchFolder.Trim();
        if (string.IsNullOrEmpty(p))
        {
            return null;
        }

        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(p));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Whether a path is the folder itself or lies inside it.</summary>
    /// <param name="path">Path.</param>
    /// <param name="folder">Folder.</param>
    /// <returns>True when inside.</returns>
    public static bool IsInside(string path, string folder)
    {
        var p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var f = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return string.Equals(p, f, Cmp) || p.StartsWith(f + Path.DirectorySeparatorChar, Cmp);
    }

    /// <summary>Remembers what is in the catch folder before a run.</summary>
    /// <param name="folder">Catch folder.</param>
    /// <returns>All files and folders, or null when there are too many to watch.</returns>
    public static HashSet<string>? Snapshot(string folder)
    {
        var set = new HashSet<string>(ToolScanner.IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        if (!Directory.Exists(folder))
        {
            return set;
        }

        foreach (var e in Directory.EnumerateFileSystemEntries(folder, "*", Walk))
        {
            set.Add(e);
            if (set.Count > MaxEntries)
            {
                return null;
            }
        }

        return set;
    }

    /// <summary>Finds the files that appeared in the catch folder during a run.</summary>
    /// <param name="folder">Catch folder.</param>
    /// <param name="before">Snapshot from the start of the run.</param>
    /// <param name="target">Target folder of the run (files already inside it are skipped).</param>
    /// <param name="othersRunning">Other programs still use the catch folder: recently written files may be theirs and unfinished.</param>
    /// <returns>Files to move and the number left behind.</returns>
    public static (List<string> Files, int Left) NewFiles(string folder, HashSet<string> before, string target, bool othersRunning)
    {
        var files = new List<string>();
        var left = 0;
        if (!Directory.Exists(folder))
        {
            return (files, 0);
        }

        foreach (var f in Directory.EnumerateFiles(folder, "*", Walk))
        {
            if (before.Contains(f) || IsInside(f, target))
            {
                continue;
            }

            if (Unfinished.Contains(Path.GetExtension(f))
                || (othersRunning && DateTime.UtcNow - File.GetLastWriteTimeUtc(f) < QuietTime))
            {
                left++;
                continue;
            }

            files.Add(f);
        }

        files.Sort(StringComparer.Ordinal);
        return (files, left);
    }

    /// <summary>Moves one file from the catch folder into the target folder, keeping its subfolders. Works across disks.</summary>
    /// <param name="file">File in the catch folder.</param>
    /// <param name="folder">Catch folder.</param>
    /// <param name="target">Target folder.</param>
    /// <returns>Path relative to the target folder.</returns>
    public static string MoveOne(string file, string folder, string target)
    {
        var rel = Path.GetRelativePath(folder, file);
        var dest = FreeName(Path.Combine(target, rel));
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.Move(file, dest);
        return Path.GetRelativePath(target, dest);
    }

    /// <summary>Removes folders the run created in the catch folder that are empty now.</summary>
    /// <param name="folder">Catch folder.</param>
    /// <param name="before">Snapshot from the start of the run.</param>
    public static void RemoveEmptyNewFolders(string folder, HashSet<string> before)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        foreach (var d in Directory.EnumerateDirectories(folder, "*", Walk).Where(d => !before.Contains(d)).OrderByDescending(d => d.Length).ToList())
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(d).Any())
                {
                    Directory.Delete(d);
                }
            }
            catch (Exception)
            {
                // leave it
            }
        }
    }

    private static string FreeName(string dest)
    {
        if (!File.Exists(dest) && !Directory.Exists(dest))
        {
            return dest;
        }

        var dir = Path.GetDirectoryName(dest) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(dest);
        var ext = Path.GetExtension(dest);
        for (var i = 2; ; i++)
        {
            var candidate = Path.Combine(dir, name + " (" + i + ")" + ext);
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                return candidate;
            }
        }
    }
}
