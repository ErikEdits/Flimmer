using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Flimmer.Core;
using Flimmer.Core.Cast;

namespace Flimmer.Views;

/// <summary>Device picker behind the cast button in the top bar: this PC, TVs (DLNA) and Chromecasts.</summary>
public static class CastDialog
{
    private static bool _searching;

    public static void Show(FrameworkElement anchor)
    {
        var m = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom, MinWidth = 300 };
        Fill(m, CastSession.LastFound);
        m.IsOpen = true;
        _ = SearchAsync(m);
    }

    private static async Task SearchAsync(ContextMenu m)
    {
        if (_searching) return;
        _searching = true;
        Fill(m, CastSession.LastFound, searching: true);
        try
        {
            var found = await CastSession.SearchAsync();
            if (m.IsOpen) Fill(m, found);
        }
        finally { _searching = false; }
    }

    private static void Fill(ContextMenu m, List<CastDevice> devices, bool searching = false)
    {
        m.Items.Clear();
        m.Items.Add(new MenuItem { Header = Loc.T("Cast.Title"), IsEnabled = false, FontWeight = FontWeights.SemiBold });
        Add(m, Loc.T("Cast.ThisPc"), "\uE7F8", CastSession.Device == null, () => _ = CastSession.SelectAsync(null));
        var current = CastSession.Device;
        // the chosen device stays in the list even when it did not answer this time
        var list = devices.ToList();
        if (current != null && list.All(d => d.Id != current.Id)) list.Insert(0, current);
        foreach (var d in list)
        {
            var dev = d;
            var kind = d.Kind == CastKind.Chromecast ? "Chromecast" : "DLNA";
            Add(m, $"{d.Name}   ·  {kind}{(d.Model != null && d.Model != d.Name ? " · " + d.Model : "")}", d.Kind == CastKind.Chromecast ? "\uEC15" : "\uE7F4",
                current?.Id == d.Id, () => _ = SelectAsync(dev));
        }
        if (searching) m.Items.Add(new MenuItem { Header = Loc.T("Cast.Searching"), IsEnabled = false });
        else if (list.Count == 0) m.Items.Add(new MenuItem { Header = Loc.T("Cast.NoneFound"), IsEnabled = false });
        m.Items.Add(new Separator());
        var again = new MenuItem { Header = Loc.T("Cast.SearchAgain"), StaysOpenOnClick = true, IsEnabled = !searching };
        again.Click += (_, _) => _ = SearchAsync(m);
        m.Items.Add(again);
        var convert = new MenuItem { Header = Loc.T("Cast.AlwaysConvert"), IsCheckable = true, IsChecked = AppState.Prefs.CastAlwaysConvert, StaysOpenOnClick = true, ToolTip = Loc.T("Cast.AlwaysConvertHint") };
        convert.Click += (_, _) => { AppState.Prefs.CastAlwaysConvert = convert.IsChecked; AppState.SavePrefs(); };
        m.Items.Add(convert);
    }

    private static void Add(ContextMenu m, string text, string glyph, bool check, Action click)
    {
        var mi = new MenuItem
        {
            Header = text, IsCheckable = true, IsChecked = check,
            Icon = new TextBlock { Text = glyph, FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets") },
        };
        mi.Click += (_, _) => click();
        m.Items.Add(mi);
    }

    private static async Task SelectAsync(CastDevice d)
    {
        await CastSession.SelectAsync(d);
    }
}
