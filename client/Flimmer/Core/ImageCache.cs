using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Flimmer.Core;

/// <summary>Disk + memory cache for poster/backdrop images. Also accepts local file paths (offline library).</summary>
public static partial class ImageCache
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private static readonly ConcurrentDictionary<string, BitmapSource> Memory = new();
    private static readonly ConcurrentDictionary<string, Task<BitmapSource?>> InFlight = new();
    private static readonly SemaphoreSlim Throttle = new(6, 6);

    [GeneratedRegex(@"([?&])api_key=[^&]*")]
    private static partial Regex ApiKeyRx();

    public static async Task<BitmapSource?> GetAsync(string? url, int decodeWidth = 0)
    {
        if (string.IsNullOrEmpty(url)) return null;
        var key = ApiKeyRx().Replace(url, "$1") + "|" + decodeWidth;
        if (Memory.TryGetValue(key, out var hit)) return hit;
        var task = InFlight.GetOrAdd(key, _ => LoadAsync(url, decodeWidth));
        try
        {
            var bmp = await task;
            if (bmp != null)
            {
                if (Memory.Count > 600) Memory.Clear();
                Memory[key] = bmp;
            }
            return bmp;
        }
        finally
        {
            InFlight.TryRemove(key, out _);
        }
    }

    private static async Task<BitmapSource?> LoadAsync(string url, int decodeWidth)
    {
        await Throttle.WaitAsync();
        try
        {
            byte[]? bytes;
            if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                bytes = File.Exists(url) ? await File.ReadAllBytesAsync(url) : null;
            }
            else
            {
                var file = Path.Combine(Paths.ImageCache, Hash(ApiKeyRx().Replace(url, "$1")) + ".img");
                if (File.Exists(file))
                {
                    bytes = await File.ReadAllBytesAsync(file);
                    try { File.SetLastAccessTimeUtc(file, DateTime.UtcNow); } catch { }
                }
                else
                {
                    if (!AppState.IsOnline) return null;
                    bytes = await Http.GetByteArrayAsync(url);
                    await File.WriteAllBytesAsync(file, bytes);
                }
            }
            if (bytes == null || bytes.Length == 0) return null;
            return await Task.Run(() =>
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = new MemoryStream(bytes);
                if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
                bmp.EndInit();
                bmp.Freeze();
                return (BitmapSource)bmp;
            });
        }
        catch
        {
            return null;
        }
        finally
        {
            Throttle.Release();
        }
    }

    private static string Hash(string s) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s)));

    /// <summary>Deletes the least recently used files when the cache is larger than the limit.</summary>
    public static void Trim(long maxBytes)
    {
        try
        {
            var files = new DirectoryInfo(Paths.ImageCache).GetFiles("*.img").OrderByDescending(f => f.LastAccessTimeUtc).ToList();
            long total = 0;
            foreach (var f in files)
            {
                total += f.Length;
                if (total > maxBytes) f.Delete();
            }
        }
        catch (Exception ex) { Log.Warn("cache trim: " + ex.Message); }
    }

    public static long SizeBytes()
    {
        try { return new DirectoryInfo(Paths.ImageCache).GetFiles().Sum(f => f.Length); }
        catch { return 0; }
    }

    public static void Clear()
    {
        Memory.Clear();
        foreach (var f in Directory.GetFiles(Paths.ImageCache)) try { File.Delete(f); } catch { }
    }
}

/// <summary>Attached property: &lt;Image core:Img.Url="{Binding PosterUrl}"/&gt; loads through the cache.</summary>
public static class Img
{
    public static readonly DependencyProperty UrlProperty = DependencyProperty.RegisterAttached(
        "Url", typeof(string), typeof(Img), new PropertyMetadata(null, OnUrlChanged));

    public static readonly DependencyProperty DecodeWidthProperty = DependencyProperty.RegisterAttached(
        "DecodeWidth", typeof(int), typeof(Img), new PropertyMetadata(0));

    public static string? GetUrl(DependencyObject d) => (string?)d.GetValue(UrlProperty);
    public static void SetUrl(DependencyObject d, string? v) => d.SetValue(UrlProperty, v);
    public static int GetDecodeWidth(DependencyObject d) => (int)d.GetValue(DecodeWidthProperty);
    public static void SetDecodeWidth(DependencyObject d, int v) => d.SetValue(DecodeWidthProperty, v);

    private static async void OnUrlChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var url = e.NewValue as string;
        Set(d, null);
        if (string.IsNullOrEmpty(url)) return;
        var bmp = await ImageCache.GetAsync(url, GetDecodeWidth(d));
        if (GetUrl(d) == url) Set(d, bmp);
    }

    private static void Set(DependencyObject d, ImageSource? src)
    {
        switch (d)
        {
            case Image img: img.Source = src; break;
            case ImageBrush brush: brush.ImageSource = src; break;
        }
    }
}
