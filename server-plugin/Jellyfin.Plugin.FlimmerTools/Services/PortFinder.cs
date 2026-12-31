using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Jellyfin.Plugin.FlimmerTools.Services;

/// <summary>Finds the TCP ports a program (and the programs it started) listens on.</summary>
internal static class PortFinder
{
    public static IReadOnlyList<int> ListeningPorts(int rootPid)
    {
        if (rootPid <= 0)
        {
            return Array.Empty<int>();
        }

        try
        {
            if (ToolScanner.IsWindows)
            {
                return Windows(rootPid);
            }

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                return Linux(rootPid);
            }
        }
        catch (Exception)
        {
            // best effort; the port can always be typed in
        }

        return Array.Empty<int>();
    }

    private static HashSet<int> Tree(int root, IEnumerable<(int Pid, int Parent)> all)
    {
        var children = all.GroupBy(p => p.Parent).ToDictionary(g => g.Key, g => g.Select(x => x.Pid).ToList());
        var set = new HashSet<int> { root };
        var queue = new Queue<int>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var p = queue.Dequeue();
            if (children.TryGetValue(p, out var kids))
            {
                foreach (var k in kids)
                {
                    if (set.Add(k))
                    {
                        queue.Enqueue(k);
                    }
                }
            }
        }

        return set;
    }

    // ---------------------------------------------------------------- Linux

    private static List<int> Linux(int root)
    {
        var procs = new List<(int, int)>();
        foreach (var dir in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(dir), NumberStyles.None, CultureInfo.InvariantCulture, out var pid))
            {
                continue;
            }

            try
            {
                var stat = File.ReadAllText(Path.Combine(dir, "stat"));
                var close = stat.LastIndexOf(')');
                var fields = stat[(close + 2)..].Split(' ');
                procs.Add((pid, int.Parse(fields[1], CultureInfo.InvariantCulture)));
            }
            catch (Exception)
            {
                // process ended meanwhile
            }
        }

        var tree = Tree(root, procs);
        var inodes = new HashSet<string>();
        foreach (var pid in tree)
        {
            try
            {
                foreach (var fd in Directory.EnumerateFileSystemEntries("/proc/" + pid + "/fd"))
                {
                    var target = new FileInfo(fd).LinkTarget;
                    if (target != null && target.StartsWith("socket:[", StringComparison.Ordinal))
                    {
                        inodes.Add(target[8..^1]);
                    }
                }
            }
            catch (Exception)
            {
                // no access
            }
        }

        var ports = new SortedSet<int>();
        foreach (var file in new[] { "/proc/net/tcp", "/proc/net/tcp6" })
        {
            if (!File.Exists(file))
            {
                continue;
            }

            foreach (var line in File.ReadLines(file).Skip(1))
            {
                var f = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (f.Length < 10 || f[3] != "0A" || !inodes.Contains(f[9]))
                {
                    continue; // 0A = LISTEN
                }

                var local = f[1];
                var port = int.Parse(local[(local.LastIndexOf(':') + 1)..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                ports.Add(port);
            }
        }

        return ports.ToList();
    }

    // ---------------------------------------------------------------- Windows

    private static List<int> Windows(int root)
    {
        var tree = Tree(root, WindowsProcesses());
        var ports = new SortedSet<int>();
        foreach (var family in new[] { 2, 23 })
        {
            var size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, 3, 0); // TCP_TABLE_OWNER_PID_LISTENER
            if (size <= 0)
            {
                continue;
            }

            var buf = Marshal.AllocHGlobal(size);
            try
            {
                if (GetExtendedTcpTable(buf, ref size, false, family, 3, 0) != 0)
                {
                    continue;
                }

                var count = Marshal.ReadInt32(buf);
                var rowSize = family == 2 ? 24 : 56;
                for (var i = 0; i < count; i++)
                {
                    var row = buf + 4 + (i * rowSize);
                    int portRaw, pid;
                    if (family == 2)
                    {
                        portRaw = Marshal.ReadInt32(row, 8);
                        pid = Marshal.ReadInt32(row, 20);
                    }
                    else
                    {
                        portRaw = Marshal.ReadInt32(row, 20);
                        pid = Marshal.ReadInt32(row, 52);
                    }

                    if (tree.Contains(pid))
                    {
                        ports.Add(((portRaw & 0xFF) << 8) | ((portRaw >> 8) & 0xFF));
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }

        return ports.ToList();
    }

    private static List<(int, int)> WindowsProcesses()
    {
        var list = new List<(int, int)>();
        var snap = CreateToolhelp32Snapshot(2, 0); // TH32CS_SNAPPROCESS
        if (snap == IntPtr.Zero || snap == new IntPtr(-1))
        {
            return list;
        }

        try
        {
            var e = new ProcessEntry32 { dwSize = Marshal.SizeOf<ProcessEntry32>() };
            if (Process32FirstW(snap, ref e))
            {
                do
                {
                    list.Add((e.th32ProcessID, e.th32ParentProcessID));
                }
                while (Process32NextW(snap, ref e));
            }
        }
        finally
        {
            CloseHandle(snap);
        }

        return list;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public int dwSize;
        public int cntUsage;
        public int th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public int th32ModuleID;
        public int cntThreads;
        public int th32ParentProcessID;
        public int pcPriClassBase;
        public int dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr pTcpTable, ref int pdwSize, bool bOrder, int ulAf, int tableClass, uint reserved);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref ProcessEntry32 lppe);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref ProcessEntry32 lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
