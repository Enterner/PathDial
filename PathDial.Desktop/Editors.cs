using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PathDial.Core;
using PathDial.Windows;
using Button = Wpf.Ui.Controls.Button;

namespace PathDial.Desktop;

internal static class Editors
{
    internal static SubscriptionProfile? EditSubscription(Window owner, SubscriptionProfile? profile)
    {
        var (dialog, panel) = Make(owner, profile is null ? "添加远程订阅" : "编辑订阅", 480);
        var name = Field(panel, "订阅名称（可选）", profile?.Name ?? "");
        var remote = profile?.Source.Remote ?? true;
        var address = new PasswordBox { Password = profile?.Source.Value ?? "" };
        if (remote)
        {
            panel.Children.Add(new Label { Content = "订阅 URL", Target = address, Margin = new(0, 5, 0, 0) });
            panel.Children.Add(address);
        }
        else
        {
            var path = Field(panel, "订阅文件", profile!.Source.Value);
            path.IsReadOnly = true;
        }
        AddButtons(dialog, panel, () =>
        {
            if (!remote || Subscription.TryWebUri(address.Password.Trim(), out _)) return true;
            MessageBox.Show(dialog, "请输入有效的 HTTP 或 HTTPS 订阅地址。", "订阅");
            return false;
        });
        if (dialog.ShowDialog() != true) return null;
        var source = remote ? new Subscription(address.Password.Trim(), true) : profile!.Source;
        return new(source, name.Text.Trim(), profile?.Node ?? "");
    }

    internal static AppProfile? EditApp(Window owner, AppProfile app)
    {
        var (dialog, panel) = Make(owner, "编辑代理应用", 520);
        var name = Field(panel, "显示名称", app.Name);
        var path = Field(panel, "EXE 完整路径", app.Path);
        var directory = Field(panel, "工作目录", app.Directory);
        var arguments = Field(panel, "启动参数", app.Arguments);
        var methods = new[] { new Choice("auto", "自动检测"), new Choice("chromium", "浏览器参数"), new Choice("env", "代理环境变量") };
        var method = Select(panel, "启动方式", methods, app.Method);
        var folder = new CheckBox { Content = "ProxiFyre 接管应用专用目录", IsChecked = app.MatchFolder, Margin = new(0, 12, 0, 0) };
        panel.Children.Add(folder);
        AddButtons(dialog, panel, () => !string.IsNullOrWhiteSpace(name.Text) && !string.IsNullOrWhiteSpace(path.Text));
        return dialog.ShowDialog() == true ? app with
        {
            Name = name.Text.Trim(), Path = path.Text.Trim(), Directory = directory.Text.Trim(),
            Arguments = arguments.Text, Method = (string?)method.SelectedValue ?? "auto", MatchFolder = folder.IsChecked == true
        } : null;
    }

    internal static SubnetRule? EditRule(Window owner, SubnetRule? existing, IReadOnlyList<Choice> adapters)
    {
        var (dialog, panel) = Make(owner, existing is null ? "添加网段规则" : "编辑网段规则", 480);
        var name = Field(panel, "名称", existing?.Name ?? "");
        var subnet = Field(panel, "IPv4 / IPv6 网段", existing?.Subnet ?? "");
        var adapterChoices = adapters.Where(adapter => adapter.Key.Length > 0).ToList();
        if (existing is { Interface.Length: > 0 } && adapterChoices.All(choice => choice.Key != existing.Interface))
            adapterChoices.Add(new(existing.Interface, existing.Interface + " · 离线"));
        var adapter = Select(panel, "物理网卡", adapterChoices, existing?.Interface);
        var mode = Select(panel, "策略",
            [new(SubnetRule.Pin, "网段强制绑定"), new(SubnetRule.Restrict, "网卡专网限制")],
            existing?.Mode ?? SubnetRule.Pin);
        AddButtons(dialog, panel, () =>
        {
            try
            {
                _ = SubnetRule.Normalize(subnet.Text);
                if (adapter.SelectedValue is null) throw new PathDialException("请选择网卡。");
                return true;
            }
            catch (PathDialException error)
            {
                MessageBox.Show(dialog, error.Message, "网段规则");
                return false;
            }
        });
        return dialog.ShowDialog() == true ? new(existing?.Id ?? Guid.NewGuid().ToString("N"),
            name.Text.Trim(), SubnetRule.Normalize(subnet.Text), (string)adapter.SelectedValue,
            (string)mode.SelectedValue, existing?.Enabled ?? true) : null;
    }

    internal static RunningApp? ChooseRunning(Window owner, IReadOnlyList<RunningApp> apps)
    {
        var (dialog, panel) = Make(owner, "添加运行中的应用", 625);
        var search = Field(panel, "搜索应用", "");
        var list = new ListBox { Height = 300, Margin = new(0, 10, 0, 0), DisplayMemberPath = nameof(RunningApp.Path), ItemsSource = apps };
        panel.Children.Add(list);
        search.TextChanged += (_, _) => list.ItemsSource = apps.Where(app =>
            app.Path.Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase));
        list.MouseDoubleClick += (_, _) => { if (list.SelectedItem is RunningApp) dialog.DialogResult = true; };
        AddButtons(dialog, panel, () => list.SelectedItem is RunningApp);
        return dialog.ShowDialog() == true ? list.SelectedItem as RunningApp : null;
    }

    private static (Window, StackPanel) Make(Window owner, string title, double width)
    {
        var panel = new StackPanel { Margin = new(22, 15, 22, 18) };
        var dialog = new Window
        {
            Owner = owner, Title = title, Width = width, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (Brush)owner.FindResource("Panel"), Foreground = (Brush)owner.FindResource("Ink"),
            FontFamily = owner.FontFamily, FontSize = owner.FontSize, Content = panel, ShowInTaskbar = false
        };
        return (dialog, panel);
    }

    private static TextBox Field(Panel panel, string label, string value)
    {
        var input = new TextBox { Text = value };
        panel.Children.Add(new Label { Content = label, Target = input, Margin = new(0, 5, 0, 0) });
        panel.Children.Add(input);
        return input;
    }

    private static ComboBox Select(Panel panel, string label, IReadOnlyList<Choice> choices, string? selected)
    {
        var input = new ComboBox
        {
            ItemsSource = choices, DisplayMemberPath = "Name", SelectedValuePath = "Key", SelectedValue = selected,
            Height = 36, Style = (Style)Application.Current.FindResource("FieldCombo")
        };
        panel.Children.Add(new Label { Content = label, Target = input, Margin = new(0, 5, 0, 0) });
        panel.Children.Add(input);
        return input;
    }

    private static void AddButtons(Window dialog, Panel body, Func<bool> valid)
    {
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new(0, 15, 0, 0) };
        var cancel = new Button { Content = "取消", IsCancel = true, Margin = new(0, 0, 8, 0) };
        var save = new Button { Content = "确定", IsDefault = true, Appearance = Wpf.Ui.Controls.ControlAppearance.Primary };
        save.Click += (_, _) => { if (valid()) dialog.DialogResult = true; };
        actions.Children.Add(cancel);
        actions.Children.Add(save);
        body.Children.Add(actions);
    }
}
