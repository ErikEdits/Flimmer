using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Flimmer.Core;

namespace Flimmer.Views;

/// <summary>Watching together: open groups on the server, creating, joining, leaving, members and chat.</summary>
public sealed class SyncPlayPage : MusicPage
{
    private readonly StackPanel _content = new();
    private readonly TextBlock _status = new() { Style = MusicUi.S("Muted"), Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
    private ChatPanel? _chat;

    public SyncPlayPage()
    {
        Body.Children.Add(H1(Loc.T("Sync.Title")));
        Body.Children.Add(Muted(Loc.T("Sync.Hint")));
        Body.Children.Add(_status);
        Body.Children.Add(_content);
        Loaded += async (_, _) => { SyncPlay.Changed += OnChanged; await BuildAsync(); };
        Unloaded += (_, _) => SyncPlay.Changed -= OnChanged;
    }

    private void OnChanged() => Dispatcher.BeginInvoke(() => _ = BuildAsync());

    private bool _building;

    private async Task BuildAsync()
    {
        if (_building) return;
        _building = true;
        try
        {
            _content.Children.Clear();
            if (!AppState.IsOnline || AppState.Api == null) { _content.Children.Add(Muted(Loc.T("Sync.Offline"))); return; }
            if (SyncPlay.Group is { } g) BuildGroup(g);
            else await BuildListAsync();
        }
        finally { _building = false; }
    }

    private void BuildGroup(SyncGroup g)
    {
        var head = new DockPanel { Margin = new Thickness(0, 18, 0, 0) };
        var leave = MusicUi.TextButton(Loc.T("Sync.Leave"), () => _ = Do(SyncPlay.LeaveAsync), glyph: "\uE89B");
        DockPanel.SetDock(leave, Dock.Right);
        head.Children.Add(leave);
        head.Children.Add(H2(g.GroupName));
        _content.Children.Add(head);
        _content.Children.Add(Muted(string.Format(Loc.T("Sync.Members"), string.Join(", ", g.Participants))));
        _content.Children.Add(Muted(Loc.T("Sync.HowTo")));
        if (SyncPlay.ChatAvailable)
        {
            _chat ??= new ChatPanel { Height = 360, Margin = new Thickness(0, 14, 0, 0), MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left };
            (_chat.Parent as Panel)?.Children.Remove(_chat);
            _content.Children.Add(_chat);
        }
        else _content.Children.Add(Muted(Loc.T("Sync.NoChat")));
    }

    private async Task BuildListAsync()
    {
        _chat = null;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0) };
        var name = new TextBox { MinWidth = 320, Padding = new Thickness(10, 7, 10, 7), Text = string.Format(Loc.T("Sync.DefaultName"), AppState.User?.Name) };
        row.Children.Add(name);
        row.Children.Add(MusicUi.TextButton(Loc.T("Sync.Create"), () => _ = Do(() => SyncPlay.CreateAsync(name.Text.Trim())), primary: true, glyph: "\uE710"));
        _content.Children.Add(row);

        _content.Children.Add(H2(Loc.T("Sync.Groups")));
        List<SyncGroup> groups;
        try { groups = await SyncPlay.ListAsync(); }
        catch (Exception ex) { _content.Children.Add(Muted(string.Format(Loc.T("Pod.Error"), ex.Message))); return; }
        if (groups.Count == 0) _content.Children.Add(Muted(Loc.T("Sync.NoGroups")));
        foreach (var gr in groups)
        {
            var line = new DockPanel { Margin = new Thickness(0, 4, 0, 4), MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left };
            var join = MusicUi.TextButton(Loc.T("Sync.Join"), () => _ = Do(() => SyncPlay.JoinAsync(gr.GroupId)), glyph: "\uE8FA");
            DockPanel.SetDock(join, Dock.Right);
            line.Children.Add(join);
            var t = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MinWidth = 420 };
            t.Children.Add(new TextBlock { Text = gr.GroupName, FontSize = 15, Foreground = (Brush)Application.Current.FindResource("Fg") });
            t.Children.Add(new TextBlock { Text = string.Join(", ", gr.Participants), Style = MusicUi.S("Muted") });
            line.Children.Add(t);
            _content.Children.Add(line);
        }
        var refresh = MusicUi.TextButton(Loc.T("Sync.Refresh"), () => _ = BuildAsync(), glyph: "\uE72C");
        refresh.HorizontalAlignment = HorizontalAlignment.Left;
        refresh.Margin = new Thickness(0, 10, 0, 0);
        _content.Children.Add(refresh);
    }

    private async Task Do(Func<Task> a)
    {
        _status.Text = "";
        try { await a(); }
        catch (Exception ex) { _status.Text = string.Format(Loc.T("Pod.Error"), ex.Message); }
        await Task.Delay(300);
        await BuildAsync();
    }
}

/// <summary>Chat of the watch-together group (Flimmer plugin). Used on the group page and over the video.</summary>
public sealed class ChatPanel : Border
{
    private readonly StackPanel _list = new();
    private readonly ScrollViewer _scroll;
    private readonly TextBox _box = new() { Padding = new Thickness(8, 6, 8, 6), MaxLength = 500 };

    public ChatPanel()
    {
        Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x16, 0x13, 0x1F));
        BorderBrush = (Brush)Application.Current.FindResource("Line");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(8);
        Padding = new Thickness(10);
        var dock = new DockPanel();
        var head = new TextBlock { Text = Loc.T("Sync.Chat"), FontWeight = FontWeights.SemiBold, Foreground = (Brush)Application.Current.FindResource("Fg"), Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(head, Dock.Top);
        dock.Children.Add(head);
        var send = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var btn = MusicUi.TextButton(Loc.T("Sync.Send"), () => _ = SendAsync(), primary: true);
        DockPanel.SetDock(btn, Dock.Right);
        send.Children.Add(btn);
        send.Children.Add(_box);
        DockPanel.SetDock(send, Dock.Bottom);
        dock.Children.Add(send);
        _scroll = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        dock.Children.Add(_scroll);
        Child = dock;
        _box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { _ = SendAsync(); e.Handled = true; } };
        // keys typed in the chat must not reach the player
        _box.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Keyboard.ClearFocus(); e.Handled = true; } };
        Loaded += (_, _) =>
        {
            _list.Children.Clear();
            foreach (var m in SyncPlay.Chat.ToList()) Add(m);
            SyncPlay.ChatReceived += OnMessage;
        };
        Unloaded += (_, _) => SyncPlay.ChatReceived -= OnMessage;
    }

    public void FocusInput() => Dispatcher.BeginInvoke(() => _box.Focus());

    private void OnMessage(ChatMessage m) => Dispatcher.BeginInvoke(() => Add(m));

    private void Add(ChatMessage m)
    {
        var mine = m.UserId == AppState.User?.Id;
        var t = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2), Foreground = (Brush)Application.Current.FindResource("Fg") };
        t.Inlines.Add(new System.Windows.Documents.Run(m.Utc.ToLocalTime().ToString("HH:mm") + "  ") { Foreground = (Brush)Application.Current.FindResource("Fg3") });
        t.Inlines.Add(new System.Windows.Documents.Run(m.UserName + ": ") { FontWeight = FontWeights.SemiBold, Foreground = (Brush)Application.Current.FindResource(mine ? "Teal" : "Accent") });
        t.Inlines.Add(new System.Windows.Documents.Run(m.Text));
        _list.Children.Add(t);
        while (_list.Children.Count > 300) _list.Children.RemoveAt(0);
        _scroll.ScrollToEnd();
    }

    private async Task SendAsync()
    {
        var text = _box.Text;
        if (string.IsNullOrWhiteSpace(text)) return;
        _box.Text = "";
        try { await SyncPlay.SendChatAsync(text); }
        catch (Exception ex) { _box.Text = text; Log.Warn("chat send: " + ex.Message); }
    }
}
