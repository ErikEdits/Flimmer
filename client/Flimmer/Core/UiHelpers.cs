using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;

namespace Flimmer.Core;

public sealed class BoolToVisibility : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object value, Type t, object p, CultureInfo c) => (value is true) ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class NullToVisibility : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) =>
        value == null || value is 0 || (value is string s && s.Length == 0) ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class PercentToWidth : IMultiValueConverter
{
    public object Convert(object[] values, Type t, object p, CultureInfo c)
    {
        var pct = values.Length > 0 && values[0] is double d ? d : 0;
        var w = values.Length > 1 && values[1] is double width ? width : 0;
        return Math.Max(0, Math.Min(w, w * pct / 100.0));
    }
    public object[] ConvertBack(object value, Type[] t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class Ratio : IValueConverter
{
    public static readonly Ratio Poster = new() { Factor = 1.5 };
    public double Factor { get; set; } = 1;
    public object Convert(object value, Type t, object p, CultureInfo c) => value is double d && !double.IsNaN(d) ? d * Factor : 240.0;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Shared, bindable UI size values (poster size setting, TV mode).</summary>
public sealed class UiScale : INotifyPropertyChanged
{
    public static UiScale Instance { get; } = new();
    private double _posterWidth = 160;
    public double PosterWidth
    {
        get => _posterWidth;
        set { _posterWidth = value; OnChanged(); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

/// <summary>{core:T Key} – localized text (language switches apply after restart).</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class T : MarkupExtension
{
    public string Key { get; set; }
    public T(string key) => Key = key;
    public override object ProvideValue(IServiceProvider sp) => Loc.T(Key);
}

public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _run;
    private readonly Func<object?, bool>? _can;
    public RelayCommand(Action<object?> run, Func<object?, bool>? can = null) { _run = run; _can = can; }
    public bool CanExecute(object? parameter) => _can?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) => _run(parameter);
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }
}

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    protected bool Set<TV>(ref TV field, TV value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<TV>.Default.Equals(field, value)) return false;
        field = value;
        OnChanged(name);
        return true;
    }
}

/// <summary>Fills client-side display fields of items (image urls, subtitle line, offline marks).</summary>
public static class Items
{
    public static BaseItem Decorate(BaseItem i)
    {
        var api = AppState.Api;
        var dl = OfflineStore.Get(i.Id);
        i.IsDownloaded = dl is { FileAvailable: true };
        OfflineStore.Overlay(i);

        if (api != null && AppState.IsOnline)
        {
            if (i.ImageTags.TryGetValue("Primary", out var p)) i.PosterUrl = api.ImageUrl(i.Id, "Primary", p, 480);
            else if (i.IsEpisode && i.SeriesId != null && i.SeriesPrimaryImageTag != null) i.PosterUrl = api.ImageUrl(i.SeriesId, "Primary", i.SeriesPrimaryImageTag, 480);
            else if (i.AlbumId != null && i.AlbumPrimaryImageTag != null) i.PosterUrl = api.ImageUrl(i.AlbumId, "Primary", i.AlbumPrimaryImageTag, 480);

            if (i.IsEpisode && i.ImageTags.TryGetValue("Primary", out var ep)) i.ThumbUrl = api.ImageUrl(i.Id, "Primary", ep, null, 560);
            else if (i.ImageTags.TryGetValue("Thumb", out var th)) i.ThumbUrl = api.ImageUrl(i.Id, "Thumb", th, null, 560);
            else if (i.ParentThumbItemId != null && i.ParentThumbImageTag != null) i.ThumbUrl = api.ImageUrl(i.ParentThumbItemId, "Thumb", i.ParentThumbImageTag, null, 560);
            else if (i.BackdropImageTags.Count > 0) i.ThumbUrl = api.ImageUrl(i.Id, "Backdrop", i.BackdropImageTags[0], null, 560);
            else if (i.ParentBackdropItemId != null && i.ParentBackdropImageTags is { Count: > 0 } pb) i.ThumbUrl = api.ImageUrl(i.ParentBackdropItemId, "Backdrop", pb[0], null, 560);
            else i.ThumbUrl = i.PosterUrl;

            if (i.BackdropImageTags.Count > 0) i.BackdropUrl = api.ImageUrl(i.Id, "Backdrop", i.BackdropImageTags[0], null, 1920);
            else if (i.ParentBackdropItemId != null && i.ParentBackdropImageTags is { Count: > 0 } pb2) i.BackdropUrl = api.ImageUrl(i.ParentBackdropItemId, "Backdrop", pb2[0], null, 1920);
        }
        else if (dl != null)
        {
            i.PosterUrl = dl.PosterPath;
            i.ThumbUrl = dl.BackdropPath ?? dl.PosterPath;
            i.BackdropUrl = dl.BackdropPath;
        }
        else if (OfflineStore.Data.Albums.TryGetValue(i.Id, out var al) || (i.AlbumId != null && OfflineStore.Data.Albums.TryGetValue(i.AlbumId, out al)))
        {
            i.PosterUrl = al.PosterPath;
            i.ThumbUrl = al.PosterPath;
        }
        else if (OfflineStore.Data.Series.TryGetValue(i.Id, out var s))
        {
            i.PosterUrl = s.PosterPath;
            i.ThumbUrl = s.BackdropPath ?? s.PosterPath;
            i.BackdropUrl = s.BackdropPath;
        }

        i.Subtitle = i.Type switch
        {
            "Episode" => $"{i.SeriesName} · {i.EpisodeLabel}",
            "Series" => i.ProductionYear is int y ? (i.Status == "Continuing" ? $"{y} – " : i.EndDate?.Year is int e && e != y ? $"{y} – {e}" : $"{y}") : "",
            "Season" => i.SeriesName ?? "",
            "MusicAlbum" => i.AlbumArtist ?? "",
            "Audio" => string.Join(", ", i.Artists ?? new()),
            _ => i.ProductionYear?.ToString() ?? "",
        };
        return i;
    }

    public static List<BaseItem> Decorate(IEnumerable<BaseItem> items) => items.Select(Decorate).ToList();
}

public sealed class WatchedText : IValueConverter
{
    public static readonly WatchedText Instance = new();
    public object Convert(object value, Type t, object p, CultureInfo c) => value is true ? "✓ " + Loc.T("Common.Watched") : "";
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class FirstLine : IValueConverter
{
    public static readonly FirstLine Instance = new();
    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        var s = value as string ?? "";
        s = s.Replace('\n', ' ');
        return s.Length > 110 ? s[..110].TrimEnd() + " …" : s;
    }
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}
