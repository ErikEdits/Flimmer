using System.Windows;
using System.Windows.Controls;

namespace Flimmer.Views;

public sealed class LoadingPage : Page
{
    public LoadingPage(string text)
    {
        var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(new ProgressBar { IsIndeterminate = true, Width = 220, Height = 4, Margin = new Thickness(0, 0, 0, 14) });
        sp.Children.Add(new TextBlock { Text = text, HorizontalAlignment = HorizontalAlignment.Center, Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("Fg2") });
        Content = sp;
    }
}
