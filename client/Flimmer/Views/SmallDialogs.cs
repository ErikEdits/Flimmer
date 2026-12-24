using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Flimmer.Core;

namespace Flimmer.Views;

/// <summary>Base for small, code-built dark dialogs.</summary>
public class SmallDialog : Window
{
    protected readonly StackPanel Body = new() { Margin = new Thickness(24) };

    protected SmallDialog(Window owner, string title)
    {
        Owner = owner;
        Title = title;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.FindResource("Bg1");
        Foreground = (Brush)Application.Current.FindResource("Fg");
        ShowInTaskbar = false;
        MinWidth = 360;
        Content = Body;
    }

    protected TextBlock AddText(string text, string style = "Muted")
    {
        var t = new TextBlock { Text = text, Style = (Style)Application.Current.FindResource(style), MaxWidth = 460, Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap };
        Body.Children.Add(t);
        return t;
    }

    protected StackPanel AddButtons(params (string text, bool primary, Action click)[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        foreach (var (text, primary, click) in buttons)
        {
            var b = new Button { Content = text, Margin = new Thickness(8, 0, 0, 0), MinWidth = 90 };
            if (primary) { b.Style = (Style)Application.Current.FindResource("Primary"); b.IsDefault = true; }
            b.Click += (_, _) => click();
            row.Children.Add(b);
        }
        Body.Children.Add(row);
        return row;
    }
}

public sealed class PinDialog : SmallDialog
{
    private readonly PasswordBox _box = new() { Margin = new Thickness(0, 0, 0, 4) };
    private string? _result;

    private PinDialog(Window owner, string prompt) : base(owner, "PIN")
    {
        AddText(prompt, "H2");
        Body.Children.Add(_box);
        AddButtons((Loc.T("Common.Cancel"), false, Close), (Loc.T("Common.Ok"), true, () => { _result = _box.Password; Close(); }));
        Loaded += (_, _) => _box.Focus();
    }

    public static string? Ask(Window owner, string prompt)
    {
        var d = new PinDialog(owner, prompt);
        d.ShowDialog();
        return string.IsNullOrEmpty(d._result) ? null : d._result;
    }
}

/// <summary>Offline progress vs. server progress: which one to keep?</summary>
public sealed class ConflictDialog : SmallDialog
{
    private bool _keepLocal = true;

    private ConflictDialog(Window owner, SyncConflict c) : base(owner, Loc.T("Conflict.Title"))
    {
        AddText(Loc.T("Conflict.Title"), "H2");
        AddText(string.Format(Loc.T("Conflict.Text"), c.Title));
        AddText(Loc.T("Conflict.Local") + ": " + Describe(c.Local.Played, c.Local.PositionTicks, c.RunTimeTicks) + $"  ({c.Local.LastPlayedUtc.ToLocalTime():g})");
        AddText(Loc.T("Conflict.Server") + ": " + Describe(c.Server.Played, c.Server.PlaybackPositionTicks, c.RunTimeTicks) +
                (c.Server.LastPlayedDate is DateTime d ? $"  ({d.ToLocalTime():g})" : ""));
        AddButtons(
            (Loc.T("Conflict.KeepServer"), false, () => { _keepLocal = false; Close(); }),
            (Loc.T("Conflict.KeepLocal"), true, () => { _keepLocal = true; Close(); }));
    }

    private static string Describe(bool played, long pos, long? runtime) =>
        played ? Loc.T("Common.Watched")
        : TimeSpan.FromTicks(pos).ToString(@"h\:mm\:ss") + (runtime is long r && r > 0 ? $" / {TimeSpan.FromTicks(r):h\\:mm\\:ss}" : "");

    public static bool Ask(Window owner, SyncConflict c)
    {
        var d = new ConflictDialog(owner, c);
        d.ShowDialog();
        return d._keepLocal;
    }
}

/// <summary>"Are you still watching?" after several automatic episodes.</summary>
public sealed class StillWatchingDialog : SmallDialog
{
    private bool _yes;

    private StillWatchingDialog(Window owner) : base(owner, "Flimmer")
    {
        Topmost = true;
        AddText(Loc.T("Player.StillWatching"), "H2");
        AddButtons((Loc.T("Player.StopHere"), false, Close), (Loc.T("Player.KeepWatching"), true, () => { _yes = true; Close(); }));
    }

    public static bool Ask(Window owner)
    {
        var d = new StillWatchingDialog(owner);
        d.ShowDialog();
        return d._yes;
    }
}

/// <summary>Picks download quality (and an optional start time).</summary>
public sealed class DownloadDialog : SmallDialog
{
    private string? _quality;
    private DateTime? _when;

    private DownloadDialog(Window owner, string what) : base(owner, Loc.T("Dl.Title"))
    {
        AddText(Loc.T("Dl.Title"), "H2");
        AddText(what);
        var combo = new ComboBox { Margin = new Thickness(0, 0, 0, 10) };
        foreach (var (k, label) in new[] { ("original", Loc.T("Dl.Original")), ("1080p", "1080p (~8 Mbit/s)"), ("720p", "720p (~4 Mbit/s)"), ("480p", "480p (~1,5 Mbit/s)") })
            combo.Items.Add(new ComboBoxItem { Content = label, Tag = k, IsSelected = k == AppState.Prefs.DownloadQuality });
        if (combo.SelectedIndex < 0) combo.SelectedIndex = 0;
        Body.Children.Add(combo);
        var night = new CheckBox { Content = Loc.T("Dl.Tonight") };
        Body.Children.Add(night);
        AddButtons((Loc.T("Common.Cancel"), false, Close), (Loc.T("Dl.Start"), true, () =>
        {
            _quality = (string)((ComboBoxItem)combo.SelectedItem).Tag;
            if (night.IsChecked == true)
            {
                var t = DateTime.Today.AddHours(1);
                _when = t < DateTime.Now ? t.AddDays(1) : t;
            }
            Close();
        }));
    }

    public static (string quality, DateTime? when)? Ask(Window owner, string what)
    {
        var d = new DownloadDialog(owner, what);
        d.ShowDialog();
        return d._quality == null ? null : (d._quality, d._when);
    }
}
