using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PathDial.Core;
using PathDial.Windows;
using Button = Wpf.Ui.Controls.Button;

namespace PathDial.Desktop;

/// <summary>
/// Headless off-screen WPF renderer for UI visual verification without showing windows or stealing focus.
/// </summary>
internal static class SnapshotPreview
{
    internal static void Run(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        ThemeManager.Apply(ThemeManager.Graphite);
        RenderMainWindowPages(outputDirectory);
        RenderElement(BuildUpdateProgressCard(), 640, null, Path.Combine(outputDirectory, "win_update_progress.png"));
        RenderElement(BuildNodePickerPreview(), 580, null, Path.Combine(outputDirectory, "win_select_all.png"));
    }

    private static void RenderMainWindowPages(string outputDirectory)
    {
        var store = new SettingsStore();
        var demoSettings = new Settings() with
        {
            SubnetRules =
            [
                new("r1", "公司内网", "10.0.0.0/8", "以太网", SubnetRule.Pin, Enabled: true),
                new("r2", "实验室专网", "172.16.0.0/16", "WLAN", SubnetRule.Restrict, Enabled: false)
            ]
        };
        var model = new ViewModel(store, demoSettings, "界面演示 · 1,000 个模拟节点", Dispatcher.CurrentDispatcher, demo: true);
        if (model.Nodes.Count >= 5)
        {
            model.Nodes[0].Favorite = true;
            model.Nodes[0].Record(new(42, DateTimeOffset.UtcNow));
            model.Nodes[1].Favorite = true;
            model.Nodes[1].Record(new(68, DateTimeOffset.UtcNow));
            model.Nodes[2].Record(new(115, DateTimeOffset.UtcNow));
            model.Nodes[3].Record(new(null, DateTimeOffset.UtcNow));
        }
        var window = new MainWindow(model, demo: true, headless: true);
        window.ShowSampleUpdateProgress();

        var popupFrame = window.DetachPopupFrame();
        popupFrame.DataContext = model;
        System.Windows.Documents.TextElement.SetForeground(popupFrame, (Brush)Application.Current.FindResource("Ink"));
        System.Windows.Documents.TextElement.SetFontFamily(popupFrame, window.FontFamily);
        System.Windows.Documents.TextElement.SetFontSize(popupFrame, window.FontSize);
        RenderElement(popupFrame, 780, 360, Path.Combine(outputDirectory, "win_dashboard_popup.png"));

        var content = (FrameworkElement)window.Content;
        window.Content = null;

        var host = new Border
        {
            Background = (Brush)Application.Current.FindResource("Canvas"),
            DataContext = model,
            Child = content
        };
        System.Windows.Documents.TextElement.SetForeground(host, (Brush)Application.Current.FindResource("Ink"));
        System.Windows.Documents.TextElement.SetFontFamily(host, window.FontFamily);
        System.Windows.Documents.TextElement.SetFontSize(host, window.FontSize);

        var pages = new (int Index, string FileName)[]
        {
            (0, "win_page_dashboard.png"),
            (1, "win_page_nodes.png"),
            (2, "win_page_apps.png"),
            (3, "win_page_subnet.png"),
            (4, "win_page_settings.png")
        };

        foreach (var (index, fileName) in pages)
        {
            model.Page = index;
            if (index == 4)
            {
                host.Measure(new Size(1120, 740));
                host.Arrange(new Rect(0, 0, 1120, 740));
                host.UpdateLayout();
                foreach (var scroller in FindDescendants<ScrollViewer>(host))
                {
                    if (scroller.IsVisible && scroller.ScrollableHeight > 0)
                        scroller.ScrollToEnd();
                }
            }
            RenderElement(host, 1120, 740, Path.Combine(outputDirectory, fileName));
            if (index == 0)
                RenderElement(host, (int)window.MinWidth, (int)window.MinHeight, Path.Combine(outputDirectory, "win_dashboard_compact.png"));
        }

        // Render dashboard in all 3 built-in themes (fresh window per theme so DynamicResource resolves cleanly off-screen)
        foreach (var (themeKey, fileName) in new[]
        {
            (ThemeManager.Graphite, "win_theme_graphite.png"),
            (ThemeManager.Obsidian, "win_theme_obsidian.png"),
            (ThemeManager.Light, "win_theme_light.png")
        })
        {
            model.Theme = themeKey;
            ThemeManager.Apply(themeKey);
            model.Page = 0;
            var themedWindow = new MainWindow(model, demo: true, headless: true);
            var themedContent = (FrameworkElement)themedWindow.Content;
            themedWindow.Content = null;
            var themedHost = new Border
            {
                Background = (Brush)Application.Current.FindResource("Canvas"),
                DataContext = model,
                Child = themedContent
            };
            System.Windows.Documents.TextElement.SetForeground(themedHost, (Brush)Application.Current.FindResource("Ink"));
            System.Windows.Documents.TextElement.SetFontFamily(themedHost, themedWindow.FontFamily);
            System.Windows.Documents.TextElement.SetFontSize(themedHost, themedWindow.FontSize);
            RenderElement(themedHost, 1120, 740, Path.Combine(outputDirectory, fileName));
        }
        ThemeManager.Apply(ThemeManager.Graphite);
    }

    private static IEnumerable<T> FindDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in FindDescendants<T>(child)) yield return nested;
        }
    }

    private static FrameworkElement BuildUpdateProgressCard()
    {
        var app = Application.Current;
        return new Border
        {
            Background = (Brush)app.FindResource("Canvas"),
            Padding = new Thickness(24),
            Child = new Border
            {
                Style = (Style)app.FindResource("Surface"),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = "程序更新", Style = (Style)app.FindResource("SectionTitle"), Foreground = (Brush)app.FindResource("Ink") },
                        new TextBlock
                        {
                            Text = "正在下载 Windows 0.1.8 · 28.8 MB / 45.0 MB (64%)",
                            Style = (Style)app.FindResource("Caption"),
                            Margin = new Thickness(0, 8, 0, 10)
                        },
                        BuildProgressRow(64)
                    }
                }
            }
        };
    }

    private static Grid BuildProgressRow(double percent)
    {
        var app = Application.Current;
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var bar = new ProgressBar
        {
            Height = 7,
            Minimum = 0,
            Maximum = 100,
            Value = percent,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)app.FindResource("Mint"),
            Background = (Brush)app.FindResource("Field"),
            BorderThickness = new Thickness(0)
        };
        var pct = new TextBlock
        {
            Text = $"{percent:0}%",
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)app.FindResource("Mint"),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold
        };
        Grid.SetColumn(pct, 1);
        grid.Children.Add(bar);
        grid.Children.Add(pct);
        return grid;
    }

    private static FrameworkElement BuildNodePickerPreview()
    {
        var app = Application.Current;
        var profiles = new[]
        {
            new SubscriptionProfile(new("https://example.com/sub-a", true), "主力订阅", "", "sub-a"),
            new SubscriptionProfile(new("https://example.com/sub-b", true), "备用订阅", "", "sub-b")
        };
        var nodes = new[]
        {
            new Node("新加坡 01 | 推荐", "Shadowsocks", SubscriptionId: "sub-a"),
            new Node("香港 02 (高速)", "VLESS", SubscriptionId: "sub-a"),
            new Node("日本 01 【专线】", "Shadowsocks", SubscriptionId: "sub-a"),
            new Node("美国 03 优选", "Trojan", SubscriptionId: "sub-b"),
            new Node("台湾 01 - 原生", "VLESS", SubscriptionId: "sub-b")
        };
        var existing = new[]
        {
            new StrategyMember("sub-a", "新加坡 01 | 推荐"),
            new StrategyMember("sub-a", "香港 02 (高速)")
        };

        var panel = new StackPanel { Margin = new Thickness(22, 16, 22, 18) };
        panel.Children.Add(new TextBlock
        {
            Text = "跨订阅选择节点",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)app.FindResource("Ink"),
            Margin = new Thickness(0, 0, 0, 8)
        });
        Editors.BuildCrossSubNodePickerPanel(panel, profiles, nodes, existing, id => id == "sub-a" ? "主力订阅" : "备用订阅");

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 15, 0, 0)
        };
        actions.Children.Add(new Button { Content = "取消", Margin = new Thickness(0, 0, 8, 0) });
        actions.Children.Add(new Button { Content = "确定", Appearance = Wpf.Ui.Controls.ControlAppearance.Primary });
        panel.Children.Add(actions);

        return new Border
        {
            Background = (Brush)app.FindResource("Panel"),
            BorderBrush = (Brush)app.FindResource("Stroke"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Child = panel
        };
    }

    private static void RenderElement(FrameworkElement element, double width, double? fixedHeight, string path)
    {
        var scale = 1.25;
        element.Width = width;
        if (fixedHeight is double h) element.Height = h;
        else element.Height = double.NaN;
        element.Measure(new Size(width, fixedHeight ?? double.PositiveInfinity));
        var height = fixedHeight ?? Math.Max(1, Math.Ceiling(element.DesiredSize.Height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();

        var bmp = new RenderTargetBitmap(
            (int)Math.Ceiling(width * scale),
            (int)Math.Ceiling(height * scale),
            96 * scale,
            96 * scale,
            PixelFormats.Pbgra32);
        bmp.Render(element);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var output = File.Create(path);
        encoder.Save(output);
    }
}
