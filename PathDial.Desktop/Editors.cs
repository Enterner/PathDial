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

    private record RouteOption(string Label, string GroupId = "", StrategyMember? Node = null);

    internal static AppProfile? PickAppRoute(Window owner, AppProfile app, ViewModel model)
    {
        var (dialog, panel) = Make(owner, $"{app.Name} · 代理线路", 500);
        var mode = Select(panel, "代理模式（关闭应用开关即可直连）",
            [new("all", "全局代理"), new("rule", "规则代理 · 国内及局域网直连")],
            app.RuleMode ? "rule" : "all");
        var search = Field(panel, "搜索策略组、订阅或节点", "");
        var choices = new List<RouteOption> { new("跟随全局（默认）") };
        choices.AddRange(model.StrategyGroups.Select(g => new RouteOption($"策略组  ·  {g.Name}  ·  {g.ModeLabel}", g.Id)));
        choices.AddRange(model.AllAvailableNodes.Select(n => new RouteOption(
            $"节点  ·  {model.SubscriptionTitle(n.SubscriptionId)}  /  {n.Name}", Node: new(n.SubscriptionId, n.Name))));
        var current = choices.FirstOrDefault(c => c.GroupId == app.RouteGroupId && c.Node == app.RouteNode);
        var list = new ListBox { Height = 300, DisplayMemberPath = "Label", Margin = new(0, 12, 0, 0),
            ItemsSource = choices, SelectedItem = current };
        panel.Children.Add(list);
        if (current != null) list.ScrollIntoView(current);
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is RouteOption choice) current = choice;
        };
        search.TextChanged += (_, _) =>
        {
            var term = search.Text.Trim();
            list.ItemsSource = choices.Where(c => c.Label.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
            list.SelectedItem = current;
        };
        list.MouseDoubleClick += (_, _) => { if (list.SelectedItem != null) dialog.DialogResult = true; };
        AddButtons(dialog, panel, () => list.SelectedItem != null);
        return dialog.ShowDialog() == true && list.SelectedItem is RouteOption selected
            ? app with { RouteGroupId = selected.GroupId, RouteNode = selected.Node, RuleMode = (string?)mode.SelectedValue == "rule" } : null;
    }

    internal static AppProfile? EditApp(Window owner, AppProfile app)
    {
        var (dialog, panel) = Make(owner, "编辑代理应用", 540);
        var name = Field(panel, "显示名称", app.Name);
        var path = Field(panel, "主程序 EXE 路径", app.Path);
        var folder = new CheckBox { Content = "接管主程序所在目录", IsChecked = app.MatchFolder, Margin = new(0, 12, 0, 0) };
        panel.Children.Add(folder);

        var extras = new List<string>(app.ExtraPaths);
        var header = new DockPanel { Margin = new(0, 14, 0, 6) };
        var browseExtra = new Button
        {
            Content = "浏览 EXE",
            Padding = new(10, 4, 10, 4),
            MinHeight = 30
        };
        var searchExtra = new Button
        {
            Content = "搜索关联 EXE",
            Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Search24),
            Appearance = Wpf.Ui.Controls.ControlAppearance.Primary,
            Padding = new(10, 4, 10, 4),
            MinHeight = 30,
            Margin = new(0, 0, 6, 0)
        };
        DockPanel.SetDock(browseExtra, Dock.Right);
        DockPanel.SetDock(searchExtra, Dock.Right);
        header.Children.Add(browseExtra);
        header.Children.Add(searchExtra);
        header.Children.Add(new TextBlock
        {
            Text = "关联程序（共用开关与线路）",
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)owner.FindResource("Muted")
        });
        panel.Children.Add(header);

        var extrasHost = new StackPanel();
        var extrasScroll = new ScrollViewer
        {
            MaxHeight = 170,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = (Brush)owner.FindResource("Field"),
            Padding = new(6),
            Content = extrasHost
        };
        panel.Children.Add(extrasScroll);

        void RenderExtras()
        {
            extrasHost.Children.Clear();
            if (extras.Count == 0)
            {
                extrasHost.Children.Add(new TextBlock
                {
                    Text = "未添加关联程序（可搜索同目录/运行中的 EXE 或手动浏览添加）",
                    Foreground = (Brush)owner.FindResource("Muted"),
                    FontSize = 12,
                    Margin = new(6, 10, 6, 10),
                    HorizontalAlignment = HorizontalAlignment.Center
                });
                return;
            }
            for (var i = 0; i < extras.Count; i++)
            {
                var idx = i;
                var itemPath = extras[i];
                var row = new Grid { Margin = new(4, 3, 4, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) };
                info.Children.Add(new TextBlock { Text = Path.GetFileName(itemPath), FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                info.Children.Add(new TextBlock { Text = itemPath, FontSize = 11, Foreground = (Brush)owner.FindResource("Muted"), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = itemPath });
                Grid.SetColumn(info, 0);
                row.Children.Add(info);

                var removeBtn = new Button { Content = "移除", Padding = new(8, 3, 8, 3), MinHeight = 28 };
                removeBtn.Click += (_, _) => { extras.RemoveAt(idx); RenderExtras(); };
                Grid.SetColumn(removeBtn, 1);
                row.Children.Add(removeBtn);

                extrasHost.Children.Add(new Border
                {
                    BorderBrush = (Brush)owner.FindResource("Stroke"),
                    BorderThickness = new(0, 0, 0, 1),
                    Padding = new(2, 4, 2, 5),
                    Child = row
                });
            }
        }

        searchExtra.Click += (_, _) =>
        {
            var picked = SearchCompanionExes(dialog, path.Text.Trim(), extras);
            if (picked is null) return;
            foreach (var file in picked)
            {
                if (string.Equals(file, path.Text.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                if (!extras.Any(e => string.Equals(e, file, StringComparison.OrdinalIgnoreCase)))
                    extras.Add(file);
            }
            RenderExtras();
        };

        browseExtra.Click += (_, _) =>
        {
            var picker = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择关联 EXE（可多选）",
                Filter = "可执行程序|*.exe",
                CheckFileExists = true,
                Multiselect = true
            };
            if (Directory.Exists(Path.GetDirectoryName(path.Text)))
                picker.InitialDirectory = Path.GetDirectoryName(path.Text);
            if (picker.ShowDialog(dialog) != true) return;
            foreach (var file in picker.FileNames)
            {
                if (string.Equals(file, path.Text.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                if (!extras.Any(e => string.Equals(e, file, StringComparison.OrdinalIgnoreCase)))
                    extras.Add(file);
            }
            RenderExtras();
        };

        RenderExtras();
        AddButtons(dialog, panel, () => !string.IsNullOrWhiteSpace(name.Text) && !string.IsNullOrWhiteSpace(path.Text));
        return dialog.ShowDialog() == true ? app with
        {
            Name = name.Text.Trim(),
            Path = path.Text.Trim(),
            MatchFolder = folder.IsChecked == true,
            ExtraPaths = extras.ToArray()
        } : null;
    }

    private static List<string>? SearchCompanionExes(Window owner, string mainPath, IReadOnlyList<string> existing)
    {
        var (dialog, panel) = Make(owner, "搜索关联 EXE", 580);
        var search = Field(panel, "按名称或路径搜索（已自动扫描软件安装目录及运行中进程）", "");

        var candidates = DiscoverCompanionExes(mainPath);
        var chosen = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
        var currentFiltered = Array.Empty<string>();

        var toolbar = new DockPanel { Margin = new(0, 10, 0, 0) };
        var toggleAllBtn = new Button { Content = "全选当前", Padding = new(10, 4, 10, 4), MinHeight = 30 };
        var countText = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)owner.FindResource("Muted"),
            FontSize = 12
        };
        DockPanel.SetDock(toggleAllBtn, Dock.Right);
        toolbar.Children.Add(toggleAllBtn);
        toolbar.Children.Add(countText);
        panel.Children.Add(toolbar);

        var listPanel = new StackPanel();
        var scroll = new ScrollViewer
        {
            Height = 290,
            Margin = new(0, 8, 0, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = (Brush)owner.FindResource("Field"),
            Padding = new(6),
            Content = listPanel
        };
        panel.Children.Add(scroll);

        bool AllSelected() => currentFiltered.Length > 0 && currentFiltered.All(f => chosen.Contains(f));
        void UpdateCount()
        {
            countText.Text = $"已选 {chosen.Count} 个 · 匹配 {currentFiltered.Length} / {candidates.Count} 个";
            toggleAllBtn.Content = AllSelected() ? "取消全选" : "全选当前";
            toggleAllBtn.IsEnabled = currentFiltered.Length > 0;
        }

        void RenderList()
        {
            listPanel.Children.Clear();
            var term = search.Text.Trim();
            currentFiltered = candidates.Where(p =>
                term.Length == 0 ||
                Path.GetFileName(p).Contains(term, StringComparison.OrdinalIgnoreCase) ||
                p.Contains(term, StringComparison.OrdinalIgnoreCase)).Take(200).ToArray();
            UpdateCount();
            if (currentFiltered.Length == 0)
            {
                listPanel.Children.Add(new TextBlock
                {
                    Text = "没有匹配的 EXE，可使用「浏览 EXE」手动选择。",
                    Foreground = (Brush)owner.FindResource("Muted"),
                    Margin = new(8, 16, 8, 8)
                });
                return;
            }
            foreach (var file in currentFiltered)
            {
                var cb = new CheckBox
                {
                    Content = $"{Path.GetFileName(file)}  ·  {file}",
                    ToolTip = file,
                    IsChecked = chosen.Contains(file),
                    Margin = new(4, 5, 4, 5)
                };
                cb.Checked += (_, _) => { chosen.Add(file); UpdateCount(); };
                cb.Unchecked += (_, _) => { chosen.Remove(file); UpdateCount(); };
                listPanel.Children.Add(cb);
            }
        }

        toggleAllBtn.Click += (_, _) =>
        {
            if (AllSelected()) foreach (var f in currentFiltered) chosen.Remove(f);
            else foreach (var f in currentFiltered) chosen.Add(f);
            RenderList();
        };
        search.TextChanged += (_, _) => RenderList();
        RenderList();

        AddButtons(dialog, panel, () => true);
        return dialog.ShowDialog() == true ? chosen.ToList() : null;
    }

    private static List<string> DiscoverCompanionExes(string mainPath)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var self = Environment.ProcessPath ?? "";
        string? scanRoot = null;
        if (Path.IsPathFullyQualified(mainPath))
        {
            var dir = Path.GetDirectoryName(mainPath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                scanRoot = dir;
                var parent = Directory.GetParent(dir);
                var folderName = Path.GetFileName(dir);
                var genericSubdir = folderName.Equals("bin", StringComparison.OrdinalIgnoreCase)
                    || folderName.Equals("cmd", StringComparison.OrdinalIgnoreCase)
                    || folderName.Equals("app", StringComparison.OrdinalIgnoreCase)
                    || folderName.Equals("scripts", StringComparison.OrdinalIgnoreCase);
                var blockedParents = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "Program Files", "Program Files (x86)", "Windows", "Users", "Local", "Roaming", "Programs", "Desktop", "Downloads", "Documents"
                };
                if (genericSubdir && parent is not null && parent.Parent is not null && !blockedParents.Contains(parent.Name))
                    scanRoot = parent.FullName;
            }
        }
        if (scanRoot is not null)
        {
            var queue = new Queue<(string Dir, int Depth)>();
            queue.Enqueue((scanRoot, 0));
            while (queue.Count > 0 && found.Count < 400)
            {
                var (dir, depth) = queue.Dequeue();
                try
                {
                    foreach (var file in Directory.EnumerateFiles(dir, "*.exe"))
                    {
                        if (!string.Equals(file, mainPath, StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(file, self, StringComparison.OrdinalIgnoreCase))
                            found.Add(file);
                        if (found.Count >= 400) break;
                    }
                    if (depth < 4)
                    {
                        foreach (var sub in Directory.EnumerateDirectories(dir))
                            queue.Enqueue((sub, depth + 1));
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        foreach (var running in ProcessCatalog.Apps())
        {
            if (!string.Equals(running.Path, mainPath, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(running.Path, self, StringComparison.OrdinalIgnoreCase))
                found.Add(running.Path);
        }
        return found.OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase).ToList();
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

    internal static StrategyGroup? EditStrategyGroup(
        Window owner,
        StrategyGroup? existing,
        IReadOnlyList<SubscriptionProfile> profiles,
        IReadOnlyList<Node> allNodes,
        Func<string, string> subTitle)
    {
        var (dialog, panel) = Make(owner, existing is null ? "新建策略组" : "编辑策略组", 560);
        var name = Field(panel, "策略组名称（如：AI 主备）", existing?.Name ?? "");
        var mode = Select(panel, "切换模式",
        [
            new(StrategyMode.Fallback, "故障转移（主节点固定，连续不可用时自动切备用）"),
            new(StrategyMode.UrlTest, "自动测速（定时测延迟，150ms 防抖选最快）")
        ], existing?.Mode ?? StrategyMode.Fallback);

        var members = new List<StrategyMember>(existing?.Members ?? []);
        var header = new DockPanel { Margin = new(0, 12, 0, 6) };
        var addBtn = new Button
        {
            Content = "添加节点",
            Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Add24),
            Appearance = Wpf.Ui.Controls.ControlAppearance.Primary
        };
        DockPanel.SetDock(addBtn, Dock.Right);
        header.Children.Add(addBtn);
        header.Children.Add(new TextBlock
        {
            Text = "候选节点（按优先级排序，第 1 项为主节点）",
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)owner.FindResource("Muted")
        });
        panel.Children.Add(header);

        var membersHost = new StackPanel();
        var membersScroll = new ScrollViewer
        {
            Height = 230,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = membersHost,
            Background = (Brush)owner.FindResource("Field"),
            Padding = new(6)
        };
        panel.Children.Add(membersScroll);

        void RenderMembers()
        {
            membersHost.Children.Clear();
            if (members.Count == 0)
            {
                membersHost.Children.Add(new TextBlock
                {
                    Text = "暂无候选节点",
                    Foreground = (Brush)owner.FindResource("Muted"),
                    Margin = new(8, 18, 8, 8),
                    HorizontalAlignment = HorizontalAlignment.Center
                });
                return;
            }
            for (var i = 0; i < members.Count; i++)
            {
                var idx = i;
                var m = members[i];
                var row = new Grid { Margin = new(4, 3, 4, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var badge = new TextBlock
                {
                    Text = idx == 0 ? "#1 主" : $"#{idx + 1}",
                    Foreground = (Brush)owner.FindResource(idx == 0 ? "Mint" : "Muted"),
                    FontWeight = idx == 0 ? FontWeights.SemiBold : FontWeights.Normal,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(badge, 0);
                row.Children.Add(badge);

                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new(4, 0, 8, 0) };
                info.Children.Add(new TextBlock { Text = m.NodeName, TextTrimming = TextTrimming.CharacterEllipsis });
                info.Children.Add(new TextBlock
                {
                    Text = subTitle(m.SubscriptionId),
                    FontSize = 12,
                    Foreground = (Brush)owner.FindResource("Muted"),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                Grid.SetColumn(info, 1);
                row.Children.Add(info);

                var ops = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var up = new Button
                {
                    Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.ArrowUp24),
                    Padding = new(7, 4, 7, 4),
                    Margin = new(0, 0, 4, 0),
                    ToolTip = "上移",
                    IsEnabled = idx > 0
                };
                up.Click += (_, _) => { (members[idx - 1], members[idx]) = (members[idx], members[idx - 1]); RenderMembers(); };
                var down = new Button
                {
                    Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.ArrowDown24),
                    Padding = new(7, 4, 7, 4),
                    Margin = new(0, 0, 4, 0),
                    ToolTip = "下移",
                    IsEnabled = idx < members.Count - 1
                };
                down.Click += (_, _) => { (members[idx + 1], members[idx]) = (members[idx], members[idx + 1]); RenderMembers(); };
                var del = new Button { Content = "移除", Padding = new(8, 3, 8, 3) };
                del.Click += (_, _) => { members.RemoveAt(idx); RenderMembers(); };
                ops.Children.Add(up);
                ops.Children.Add(down);
                ops.Children.Add(del);
                Grid.SetColumn(ops, 2);
                row.Children.Add(ops);

                membersHost.Children.Add(new Border
                {
                    BorderBrush = (Brush)owner.FindResource("Stroke"),
                    BorderThickness = new(0, 0, 0, 1),
                    Padding = new(2, 4, 2, 6),
                    Child = row
                });
            }
        }

        addBtn.Click += (_, _) =>
        {
            var picked = PickCrossSubNodes(dialog, profiles, allNodes, members, subTitle);
            if (picked is null) return;
            foreach (var item in picked)
                if (!members.Contains(item)) members.Add(item);
            RenderMembers();
        };

        RenderMembers();
        AddButtons(dialog, panel, () =>
        {
            if (string.IsNullOrWhiteSpace(name.Text))
            {
                MessageBox.Show(dialog, "请输入策略组名称。", "策略组");
                return false;
            }
            if (members.Count == 0)
            {
                MessageBox.Show(dialog, "请至少添加一个候选节点。", "策略组");
                return false;
            }
            return true;
        });

        if (dialog.ShowDialog() != true) return null;
        return new StrategyGroup(
            existing?.Id ?? Guid.NewGuid().ToString("N"),
            name.Text.Trim(),
            (string?)mode.SelectedValue ?? StrategyMode.Fallback,
            members.ToArray(),
            existing?.Interval ?? 60,
            existing?.Tolerance ?? 150);
    }

    private static List<StrategyMember>? PickCrossSubNodes(
        Window owner,
        IReadOnlyList<SubscriptionProfile> profiles,
        IReadOnlyList<Node> allNodes,
        IReadOnlyList<StrategyMember> existing,
        Func<string, string> subTitle)
    {
        var (dialog, panel) = Make(owner, "跨订阅选择节点", 560);
        var chosen = BuildCrossSubNodePickerPanel(panel, profiles, allNodes, existing, subTitle);
        AddButtons(dialog, panel, () => true);
        return dialog.ShowDialog() == true ? chosen.Where(m => !existing.Contains(m)).ToList() : null;
    }

    internal static HashSet<StrategyMember> BuildCrossSubNodePickerPanel(
        Panel panel,
        IReadOnlyList<SubscriptionProfile> profiles,
        IReadOnlyList<Node> allNodes,
        IReadOnlyList<StrategyMember> existing,
        Func<string, string> subTitle)
    {
        var subChoices = new List<Choice> { new("", "全部订阅") };
        foreach (var p in profiles) subChoices.Add(new(p.EffectiveId, subTitle(p.EffectiveId)));
        var subFilter = Select(panel, "按订阅筛选", subChoices, "");
        var search = Field(panel, "搜索节点", "");

        var chosen = new HashSet<StrategyMember>(existing);
        var currentFiltered = Array.Empty<Node>();
        var toolbar = new DockPanel { Margin = new(0, 10, 0, 0) };
        var toggleAllBtn = new Button { Content = "全选当前", Padding = new(10, 4, 10, 4), MinHeight = 30 };
        var countText = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)Application.Current.FindResource("Muted"),
            FontSize = 12
        };
        DockPanel.SetDock(toggleAllBtn, Dock.Right);
        toolbar.Children.Add(toggleAllBtn);
        toolbar.Children.Add(countText);
        panel.Children.Add(toolbar);

        var listPanel = new StackPanel();
        var scroll = new ScrollViewer
        {
            Height = 280,
            Margin = new(0, 8, 0, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = (Brush)Application.Current.FindResource("Field"),
            Padding = new(6),
            Content = listPanel
        };
        panel.Children.Add(scroll);

        bool AllSelected() => currentFiltered.Length > 0 &&
            currentFiltered.All(n => chosen.Contains(new(n.SubscriptionId, n.Name)));
        void UpdateCount()
        {
            countText.Text = $"已选 {chosen.Count} 个 · 当前显示 {currentFiltered.Length} 个";
            toggleAllBtn.Content = AllSelected() ? "取消全选" : "全选当前";
            toggleAllBtn.IsEnabled = currentFiltered.Length > 0;
        }

        void RenderList()
        {
            listPanel.Children.Clear();
            var selectedSub = (string?)subFilter.SelectedValue ?? "";
            var term = search.Text.Trim();
            currentFiltered = allNodes.Where(n =>
                (selectedSub.Length == 0 || n.SubscriptionId == selectedSub) &&
                (term.Length == 0 || n.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                 n.Protocol.Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray();
            UpdateCount();
            if (currentFiltered.Length == 0)
            {
                listPanel.Children.Add(new TextBlock
                {
                    Text = "没有匹配的可用节点（请先在「网络与设置」中加载订阅）。",
                    Foreground = (Brush)Application.Current.FindResource("Muted"),
                    Margin = new(8, 16, 8, 8)
                });
                return;
            }
            foreach (var node in currentFiltered)
            {
                var member = new StrategyMember(node.SubscriptionId, node.Name);
                var cb = new CheckBox
                {
                    Content = $"{subTitle(node.SubscriptionId)} · {node.Name}  ({node.Protocol})",
                    IsChecked = chosen.Contains(member),
                    Margin = new(4, 5, 4, 5)
                };
                cb.Checked += (_, _) => { chosen.Add(member); UpdateCount(); };
                cb.Unchecked += (_, _) => { chosen.Remove(member); UpdateCount(); };
                listPanel.Children.Add(cb);
            }
        }

        toggleAllBtn.Click += (_, _) =>
        {
            if (AllSelected()) foreach (var node in currentFiltered) chosen.Remove(new(node.SubscriptionId, node.Name));
            else foreach (var node in currentFiltered) chosen.Add(new(node.SubscriptionId, node.Name));
            RenderList();
        };

        subFilter.SelectionChanged += (_, _) => RenderList();
        search.TextChanged += (_, _) => RenderList();
        RenderList();
        return chosen;
    }

    internal static StrategyGroup? ImportStrategyGroup(Window owner, IReadOnlyList<(string PresetName, StrategyGroup Group)> candidates)
    {
        var (dialog, panel) = Make(owner, "从其他预设添加策略组（复制副本）", 520);
        panel.Children.Add(new TextBlock
        {
            Text = "选择要复制到当前预设的策略组，复制后彼此独立、互不影响：",
            Foreground = (Brush)owner.FindResource("Muted"),
            Margin = new(0, 0, 0, 8),
            TextWrapping = TextWrapping.Wrap
        });
        var items = candidates.Select(c => new
        {
            Label = $"[{c.PresetName}] {c.Group.Name}  ·  {StrategyMode.Label(c.Group.Mode)}  ·  {c.Group.Members.Count} 个节点",
            c.Group
        }).ToArray();
        var list = new ListBox { Height = 240, ItemsSource = items, DisplayMemberPath = "Label" };
        if (items.Length > 0) list.SelectedIndex = 0;
        list.MouseDoubleClick += (_, _) => { if (list.SelectedItem is not null) dialog.DialogResult = true; };
        panel.Children.Add(list);
        AddButtons(dialog, panel, () => list.SelectedItem is not null);
        if (dialog.ShowDialog() != true || list.SelectedIndex < 0) return null;
        return candidates[list.SelectedIndex].Group;
    }

    internal static (string Action, string Id, string Name, bool CopyCurrent, bool SwitchNow)? ManagePresets(
        Window owner, IReadOnlyList<AppPreset> presets, string currentPresetId)
    {
        var (dialog, panel) = Make(owner, "管理预设", 520);
        (string Action, string Id, string Name, bool CopyCurrent, bool SwitchNow)? result = null;

        panel.Children.Add(new TextBlock
        {
            Text = "每个预设独立管理代理应用与策略组，互不干扰。",
            Foreground = (Brush)owner.FindResource("Muted"),
            Margin = new(0, 0, 0, 10)
        });

        var listHost = new StackPanel();
        var scroll = new ScrollViewer
        {
            MaxHeight = 280,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = listHost
        };
        panel.Children.Add(scroll);

        foreach (var preset in presets)
        {
            var isCurrent = preset.Id == currentPresetId;
            var row = new Grid { Margin = new(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock
            {
                Text = preset.Name + (isCurrent ? "  ·  当前" : ""),
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)owner.FindResource(isCurrent ? "Mint" : "Ink")
            });
            info.Children.Add(new TextBlock
            {
                Text = $"{preset.Apps.Count(a => a.Selected)} 个应用 · {preset.Groups.Count} 个策略组",
                FontSize = 12,
                Foreground = (Brush)owner.FindResource("Muted")
            });
            Grid.SetColumn(info, 0);
            row.Children.Add(info);

            var ops = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (!isCurrent)
            {
                var useBtn = new Button { Content = "切换", Margin = new(0, 0, 6, 0) };
                useBtn.Click += (_, _) => { result = ("switch", preset.Id, preset.Name, false, false); dialog.DialogResult = true; };
                ops.Children.Add(useBtn);
            }
            var renameBtn = new Button { Content = "改名", Margin = new(0, 0, 6, 0) };
            renameBtn.Click += (_, _) =>
            {
                var nextName = PromptName(dialog, "重命名预设", preset.Name);
                if (nextName is not null) { result = ("rename", preset.Id, nextName, false, false); dialog.DialogResult = true; }
            };
            ops.Children.Add(renameBtn);
            if (presets.Count > 1)
            {
                var delBtn = new Button { Content = "删除" };
                delBtn.Click += (_, _) =>
                {
                    if (MessageBox.Show(dialog, $"确定删除预设「{preset.Name}」及其策略组？", "删除预设",
                            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
                    {
                        result = ("delete", preset.Id, preset.Name, false, false);
                        dialog.DialogResult = true;
                    }
                };
                ops.Children.Add(delBtn);
            }
            Grid.SetColumn(ops, 1);
            row.Children.Add(ops);

            listHost.Children.Add(new Border
            {
                BorderBrush = (Brush)owner.FindResource("Stroke"),
                BorderThickness = new(0, 0, 0, 1),
                Padding = new(4, 8, 4, 8),
                Child = row
            });
        }

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new(0, 14, 0, 0)
        };
        var createBtn = new Button
        {
            Content = "新建预设",
            Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Add24),
            Appearance = Wpf.Ui.Controls.ControlAppearance.Primary,
            Margin = new(0, 0, 8, 0)
        };
        createBtn.Click += (_, _) =>
        {
            var created = PromptCreatePreset(dialog, presets.First(p => p.Id == currentPresetId).Name);
            if (created is not null)
            {
                result = ("create", "", created.Value.Name, created.Value.Copy, created.Value.Switch);
                dialog.DialogResult = true;
            }
        };
        var closeBtn = new Button { Content = "关闭", IsCancel = true };
        footer.Children.Add(createBtn);
        footer.Children.Add(closeBtn);
        panel.Children.Add(footer);

        return dialog.ShowDialog() == true ? result : null;
    }

    private static string? PromptName(Window owner, string title, string initial)
    {
        var (dialog, panel) = Make(owner, title, 400);
        var name = Field(panel, "预设名称", initial);
        AddButtons(dialog, panel, () => !string.IsNullOrWhiteSpace(name.Text));
        return dialog.ShowDialog() == true ? name.Text.Trim() : null;
    }

    private static (string Name, bool Copy, bool Switch)? PromptCreatePreset(Window owner, string currentName)
    {
        var (dialog, panel) = Make(owner, "新建预设", 420);
        var name = Field(panel, "预设名称（如：办公、影音）", "");
        var copy = new CheckBox { Content = $"复制当前预设「{currentName}」的应用与策略组", IsChecked = true, Margin = new(0, 10, 0, 0) };
        var sw = new CheckBox { Content = "创建后立即切换", IsChecked = true, Margin = new(0, 6, 0, 0) };
        panel.Children.Add(copy);
        panel.Children.Add(sw);
        AddButtons(dialog, panel, () => !string.IsNullOrWhiteSpace(name.Text));
        return dialog.ShowDialog() == true ? (name.Text.Trim(), copy.IsChecked == true, sw.IsChecked == true) : null;
    }

    internal static void ShowConnections(Window owner, ViewModel model)
    {
        var (dialog, panel) = Make(owner, "活跃连接", Math.Min(720, owner.ActualWidth));
        var filter = Field(panel, "搜索应用、目标地址或节点", "");
        var summary = new TextBlock { Margin = new(0, 12, 0, 8), TextWrapping = TextWrapping.Wrap };
        var list = new ListBox { Height = Math.Min(330, owner.ActualHeight * 0.48) };
        var refresh = new Button { Content = "刷新", HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 10, 0, 0) };
        panel.Children.Add(summary);
        panel.Children.Add(list);
        panel.Children.Add(refresh);
        IReadOnlyList<ActiveConnection> snapshot = [];
        void Render()
        {
            var term = filter.Text.Trim();
            var matches = snapshot.Where(c => c.Application.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                c.Destination.Contains(term, StringComparison.OrdinalIgnoreCase) || c.Node.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
            summary.Text = $"{matches.Length} 条活跃连接 · 仅统计当前连接的流量，共享入口无法区分应用";
            var lines = new List<string>();
            foreach (var group in matches.GroupBy(c => c.Application))
            {
                lines.Add($"{group.Key}  ·  {group.Count()} 条    ↑ {ViewModel.FormatBytes(group.Sum(c => c.Upload))}    ↓ {ViewModel.FormatBytes(group.Sum(c => c.Download))}");
                foreach (var c in group)
                    lines.Add($"    {c.Network}   {c.Destination}  →  {c.Node}    ↑ {ViewModel.FormatBytes(c.Upload)}    ↓ {ViewModel.FormatBytes(c.Download)}");
            }
            list.ItemsSource = lines;
        }
        async Task Reload()
        {
            refresh.IsEnabled = false;
            try { snapshot = await model.ConnectionsAsync(); Render(); }
            catch (Exception) { snapshot = []; Render(); summary.Text = "读取连接失败，请检查代理状态后重试。"; }
            finally { refresh.IsEnabled = true; }
        }
        filter.TextChanged += (_, _) => Render();
        refresh.Click += async (_, _) => await Reload();
        dialog.Loaded += async (_, _) => await Reload();
        dialog.ShowDialog();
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
