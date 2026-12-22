using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using QuickMacro.Models;
using System;
using System.Linq;
using System.Numerics;

namespace QuickMacro.WinUI;

public sealed partial class MainWindow
{
    private static StackPanel NewPage(string title, string subtitle)
    {
        var panel = new StackPanel { Spacing = 14, MaxWidth = 1540, HorizontalAlignment = HorizontalAlignment.Stretch };
        var header = new Grid { ColumnSpacing = 14, Margin = new Thickness(0, 0, 0, 4) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var accent = title.Contains("Workspace", StringComparison.OrdinalIgnoreCase) ? new SolidColorBrush(ColorHelper.FromArgb(255, 154, 111, 255)) : title.Contains("Settings", StringComparison.OrdinalIgnoreCase) ? new SolidColorBrush(ColorHelper.FromArgb(255, 49, 184, 166)) : new SolidColorBrush(ColorHelper.FromArgb(255, 67, 126, 255));
        header.Children.Add(new Border { Background = accent, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 3, 0, 6) });
        var heading = new StackPanel { Spacing = 5 };
        heading.Children.Add(new TextBlock { Text = title, FontSize = 30, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        heading.Children.Add(new TextBlock { Text = subtitle, FontSize = 14, Opacity = .72 });
        Grid.SetColumn(heading, 1); header.Children.Add(heading); panel.Children.Add(header);
        return panel;
    }
    private static Brush TargetBrush(LauncherTargetType type) => type switch
    {
        LauncherTargetType.StoreApp => new SolidColorBrush(ColorHelper.FromArgb(255, 177, 130, 255)),
        LauncherTargetType.WebsiteUrl => new SolidColorBrush(ColorHelper.FromArgb(255, 50, 190, 169)),
        LauncherTargetType.BrowserAppShortcut => new SolidColorBrush(ColorHelper.FromArgb(255, 244, 170, 78)),
        _ => new SolidColorBrush(ColorHelper.FromArgb(255, 91, 150, 255))
    };
    private Grid TileGrid()
    {
        var grid = new Grid { ColumnSpacing = 16, RowSpacing = 16, HorizontalAlignment = HorizontalAlignment.Stretch };
        var columns = _appWindow.Size.Width >= 1300 ? 2 : 1;
        for (var i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.SizeChanged += (_, args) =>
        {
            var desired = args.NewSize.Width >= 1050 ? 2 : 1;
            if (desired == columns) return;
            columns = desired;
            grid.ColumnDefinitions.Clear();
            grid.RowDefinitions.Clear();
            for (var i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var children = grid.Children.OfType<FrameworkElement>().ToArray();
            for (var i = 0; i < children.Length; i++)
            {
                var row = i / columns;
                while (grid.RowDefinitions.Count <= row) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow(children[i], row);
                Grid.SetColumn(children[i], i % columns);
            }
        };
        return grid;
    }
    private static void AddTile(Grid grid, FrameworkElement element, int index)
    {
        if (element is Border card && card.Shadow is Microsoft.UI.Xaml.Media.ThemeShadow shadow) shadow.Receivers.Add(grid);
        var columns = Math.Max(1, grid.ColumnDefinitions.Count);
        var row = index / columns;
        while (grid.RowDefinitions.Count <= row) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(element, row); Grid.SetColumn(element, index % columns); grid.Children.Add(element);
    }
    private Border Card() => new() { Background = new SolidColorBrush(_darkTheme ? ColorHelper.FromArgb(255, 27, 36, 50) : Colors.White), BorderBrush = new SolidColorBrush(_darkTheme ? ColorHelper.FromArgb(255, 48, 62, 82) : ColorHelper.FromArgb(255, 226, 231, 239)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(18), Margin = new Thickness(0, 0, 0, 12), Shadow = new Microsoft.UI.Xaml.Media.ThemeShadow(), Translation = new Vector3(0, 0, 6) };
    private static ScrollViewer PageScroll(FrameworkElement page) => new() { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Disabled, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 18, 0) };
    private Border InfoCard(string title, string body) { var card = Card(); var stack = new StackPanel { Spacing = 7 }; stack.Children.Add(new TextBlock { Text = title, FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold }); stack.Children.Add(new TextBlock { Text = body, Opacity = .7 }); card.Child = stack; return card; }
    private static Button PrimaryButton(string text) => new() { Content = text, Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["AccentButtonStyle"], HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(16, 7, 16, 7) };
    private static string ActionLabel(LauncherEntry entry) => entry.ShortcutAction switch { ShortcutAction.Minimize when entry.MinimizeToSystemTray => "Minimize to tray", ShortcutAction.Minimize => "Minimize / restore", ShortcutAction.Close => "Close if open", _ => "Launch app" };
    private sealed record Choice<T>(string Label, T Value) { public override string ToString() => Label; }
}
