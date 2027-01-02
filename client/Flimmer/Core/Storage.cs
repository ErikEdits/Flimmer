using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Flimmer.Core;

public static class Paths
{
    // FLIMMER_HOME lets tests run with a throw-away profile.
    public static string Root { get; } = Environment.GetEnvironmentVariable("FLIMMER_HOME") is { Length: > 0 } h
        ? h
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Branding.AppName);

    public static string Cache => Ensure(Path.Combine(Root, "cache"));
    public static string ImageCache => Ensure(Path.Combine(Cache, "images"));
    public static string Logs => Ensure(Path.Combine(Root, "logs"));
    public static string Offline => Ensure(Path.Combine(Root, "offline"));
    public static string DefaultDownloads => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), Branding.AppName);
    public static string SettingsFile => Path.Combine(Ensure(Root), "settings.json");
    public static string ServersFile => Path.Combine(Ensure(Root), "servers.json");

    public static string Ensure(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    // Jellyfin expects PascalCase request bodies.
    public static readonly JsonSerializerOptions Pascal = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static T? Load<T>(string file) where T : class
    {
        try
        {
            if (!File.Exists(file)) return null;
            return JsonSerializer.Deserialize<T>(File.ReadAllText(file, Encoding.UTF8), Options);
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not read {file}: {ex.Message}");
            return null;
        }
    }

    public static void Save<T>(string file, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, Options), new UTF8Encoding(false));
        File.Move(tmp, file, true);
    }
}

/// <summary>Encrypts secrets (access tokens) with Windows DPAPI for the current Windows user.</summary>
public static class Secret
{
    public static string Protect(string plain)
    {
        if (string.IsNullOrEmpty(plain)) return "";
        var data = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(data);
    }

    public static string Unprotect(string cipher)
    {
        if (string.IsNullOrEmpty(cipher)) return "";
        try
        {
            var data = ProtectedData.Unprotect(Convert.FromBase64String(cipher), null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(data);
        }
        catch
        {
            return "";
        }
    }
}

public static class Log
{
    private static readonly object Gate = new();

    public static string File => Path.Combine(Paths.Logs, $"flimmer-{DateTime.Now:yyyy-MM-dd}.log");

    public static event Action<string>? Written;

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg, Exception? ex = null) => Write("ERROR", ex == null ? msg : $"{msg}: {ex}");

    private static void Write(string level, string msg)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} [{level}] {msg}";
        try
        {
            lock (Gate) System.IO.File.AppendAllText(File, line + Environment.NewLine);
        }
        catch { /* logging must never crash the app */ }
        Written?.Invoke(line);
    }
}
