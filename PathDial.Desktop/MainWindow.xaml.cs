using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using PathDial.Core;
using PathDial.Windows;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;
using Forms = System.Windows.Forms;

namespace PathDial.Desktop;

public partial class MainWindow : FluentWindow
{
    private const double PopupRowHeight = 50;
    private readonly ViewModel model;
    private readonly DispatcherTimer? refresh;
    private readonly Forms.NotifyIcon? tray;
    private readonly Forms.ContextMenuStrip? trayMenu;
    private readonly System.Drawing.Icon? trayIcon;
    private int pollCounter;
    private bool deliberateExit;
    private bool canClose;
    private bool returnFocus;
    private long popupClosedAt;

    private void OnHeroSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Keep both chart strokes within the inside edge of the rounded card.
        ((FrameworkElement)sender).Clip = new RectangleGeometry(new Rect(e.NewSize), 23, 23);
    }

    private void OnNavigationChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || !SystemParameters.ClientAreaAnimation ||
            e.RemovedItems.Count != 1 || e.RemovedItems[0] is not ListBoxItem previous ||
            e.AddedItems.Count != 1 || e.AddedItems[0] is not ListBoxItem next ||
            !previous.IsVisible || !next.IsVisible ||
            next.Template?.FindName("NavBackground", next) is not Border pill) return;

        var offset = previous.TranslatePoint(new Point(), next).Y;
        var move = new DoubleAnimation(offset, 0, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        var stretch = new DoubleAnimation(1, 1.14, TimeSpan.FromMilliseconds(110))
        {
            AutoReverse = true, FillBehavior = FillBehavior.Stop
        };
        var scale = new ScaleTransform();
        var slide = new TranslateTransform();
        pill.RenderTransform = new TransformGroup { Children = { scale, slide } };
        slide.BeginAnimation(TranslateTransform.YProperty, move);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, stretch);
    }

    internal MainWindow(ViewModel model, bool demo, bool startHidden = false, bool headless = false)
    {
        this.model = model;
        InitializeComponent();
        if (startHidden)
        {
            ShowActivated = false;
            Opacity = 0;
        }
        // WPF initially decodes the smallest ICO frame, which blurs when scaled up in the sidebar.
        if (Icon is BitmapFrame { Decoder: IconBitmapDecoder decoder })
            Icon = decoder.Frames.MaxBy(frame => frame.PixelWidth);

        DataContext = model;
        UpdateStatus.Text = $"当前版本 {WindowsUpdate.VersionOf(Environment.ProcessPath)}";
        if (demo || !WindowsUpdate.IsPublished)
        {
            UpdateButtons.Visibility = Visibility.Collapsed;
            UpdateStatus.Text = "请在 Windows 安装版中使用更新功能。";
        }
        NodePopup.DataContext = model;
        NodePopup.CustomPopupPlacementCallback = PositionPopup;
        if (headless) return;
        if (!SystemParameters.HighContrast)
        {
            if (Wpf.Ui.Controls.WindowBackdrop.IsSupported(Wpf.Ui.Controls.WindowBackdropType.Acrylic))
                WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.Acrylic;
            else if (Wpf.Ui.Controls.WindowBackdrop.IsSupported(Wpf.Ui.Controls.WindowBackdropType.Mica))
                WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.Mica;
        }
        trayMenu = new Forms.ContextMenuStrip();
        trayMenu.Items.Add("打开 PathDial", null, (_, _) => Dispatcher.Invoke(ShowWindow));
        trayMenu.Items.Add("开启或断开代理", null, (_, _) => Dispatcher.Invoke(() =>
        { if (model.ToggleCommand.CanExecute(null)) model.ToggleCommand.Execute(null); }));
        trayMenu.Items.Add("恢复代理", null, (_, _) => Dispatcher.Invoke(() =>
        { if (model.RecoverCommand.CanExecute(null)) model.RecoverCommand.Execute(null); }));
        var routes = new Forms.ToolStripMenuItem("切换线路");
        var presets = new Forms.ToolStripMenuItem("切换预设");
        trayMenu.Items.Add(routes);
        trayMenu.Items.Add(presets);
        trayMenu.Opening += (_, _) =>
        {
            trayMenu.Items[1].Text = model.PowerLabel;
            trayMenu.Items[1].Enabled = model.ToggleCommand.CanExecute(null);
            trayMenu.Items[2].Enabled = model.RecoverCommand.CanExecute(null);
            routes.Enabled = model.CanManageSubscriptions && model.HasNodes;
            presets.Enabled = model.CanEditApps;
            ClearMenu(routes);
            ClearMenu(presets);
            foreach (var preset in model.AllPresets)
                presets.DropDownItems.Add(new Forms.ToolStripMenuItem(preset.Name.Replace("&", "&&"), null,
                    (_, _) => model.CurrentPresetId = preset.Id) { Checked = preset.Id == model.CurrentPresetId });
            foreach (var row in model.DropdownItems.Where(r => r.IsGroup || r.Favorite || r == model.SelectedRow)
                         .Concat(model.Nodes.Where(r => !r.Favorite && r != model.SelectedRow).Take(12)))
            {
                var title = (row.IsGroup ? "策略组 · " : row.Favorite ? "★ " : "") + row.Name;
                routes.DropDownItems.Add(new Forms.ToolStripMenuItem(title.Replace("&", "&&"), null,
                    async (_, _) => { if (model.DropdownItems.FirstOrDefault(r => r.GroupId == row.GroupId && (r.IsGroup || r == row)) is { } target) await model.ChooseNodeAsync(target); })
                    { Checked = row == model.SelectedDropdownRow });
            }
            routes.DropDownItems.Add("查看全部节点…", null, (_, _) => { ShowWindow(); model.Page = 1; });
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.F || Keyboard.Modifiers != ModifierKeys.Control) return;
            if (!model.AppsVisible) model.Page = 1;
            var input = model.AppsVisible ? AppSearchBox : NodeSearch;
            input.Focus();
            input.SelectAll();
            e.Handled = true;
        };
        trayMenu.Items.Add("退出 PathDial", null, async (_, _) => await ExitAsync());
        trayIcon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        tray = new Forms.NotifyIcon
        {
            Icon = trayIcon ?? System.Drawing.SystemIcons.Application,
            Text = demo ? "PathDial · 演示" : "PathDial · 按应用分流",
            ContextMenuStrip = trayMenu, Visible = true
        };
        tray.DoubleClick += (_, _) => Dispatcher.Invoke(ShowWindow);
        model.TrayNotice += (title, message) =>
        {
            tray.BalloonTipTitle = title; tray.BalloonTipText = message;
            tray.BalloonTipIcon = Forms.ToolTipIcon.Warning; tray.ShowBalloonTip(3000);
        };
        refresh = new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Background, (_, _) =>
        {
            if (++pollCounter % 3 == 0) model.Poll();
            UpdateViewport();
        }, Dispatcher);
        Loaded += async (_, _) =>
        {
            if (startHidden)
            {
                Hide();
                Opacity = 1;
                ShowActivated = true;
            }
            await model.InitializeAsync();
            if (!deliberateExit)
            {
                refresh.Start();
                if (!demo && WindowsUpdate.IsPublished) _ = WatchUpdatesAsync(updateLifetime.Token);
                UpdateViewport();
            }
        };
        Closing += OnClosing;
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized)
            {
                NodePopup.IsOpen = false;
                if (model.MinimizeToTray) Hide();
            }
            UpdateViewport();
        };
        LocationChanged += (_, _) => NodePopup.IsOpen = false;
        SizeChanged += (_, _) => NodePopup.IsOpen = false;
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ViewModel.Page)) NodePopup.IsOpen = false;
            if (args.PropertyName is nameof(ViewModel.Page) or nameof(ViewModel.FilteredNodes))
                _ = Dispatcher.InvokeAsync(UpdateViewport, DispatcherPriority.Loaded);
        };
    }

    private void ShowWindow()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        UpdateViewport();
    }

    private void OnClosing(object? sender, CancelEventArgs args)
    {
        if (canClose) return;
        args.Cancel = true;
        if (deliberateExit) return;
        if (model.MinimizeToTray)
        {
            NodePopup.IsOpen = false;
            Hide();
        }
        else _ = ExitAsync();
    }

    private Version? availableUpdate;
    private Version? notifiedVersion;
    private bool checkingUpdate;

    private void RefreshUpdateButton()
    {
        if (availableUpdate != null)
        {
            UpdateAction.Content = $"更新到 {availableUpdate}";
            UpdateAction.Appearance = Wpf.Ui.Controls.ControlAppearance.Primary;
        }
        else
        {
            UpdateAction.Content = checkingUpdate ? "正在检查…" : "检查更新";
            UpdateAction.Appearance = Wpf.Ui.Controls.ControlAppearance.Secondary;
        }
        UpdateAction.IsEnabled = !checkingUpdate;
    }

    private async Task WatchUpdatesAsync(CancellationToken token)
    {
        try
        {
            do
            {
                await CheckUpdateAsync(manual: false);
                await Task.Delay(TimeSpan.FromHours(6), token);
            } while (!token.IsCancellationRequested);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async void OnUpdateAction(object sender, RoutedEventArgs args)
    {
        if (availableUpdate != null) await ApplyUpdateAsync();
        else await CheckUpdateAsync(manual: true);
    }

    private async Task CheckUpdateAsync(bool manual)
    {
        if (checkingUpdate || UpdateButtons.Visibility != Visibility.Visible || deliberateExit) return;
        checkingUpdate = true;
        RefreshUpdateButton();
        if (manual) UpdateStatus.Text = "正在检查 GitHub Releases…";
        try
        {
            var latest = await WindowsUpdate.LatestAsync(updateLifetime.Token, model.ActiveProxyUrl);
            if (deliberateExit || UpdateButtons.Visibility != Visibility.Visible) return;
            var current = WindowsUpdate.VersionOf(Environment.ProcessPath);
            if (latest != null && latest > current)
            {
                availableUpdate = latest;
                UpdateStatus.Text = $"当前版本 {current} · 发现新版 {latest}";
                if (!manual && notifiedVersion != latest)
                {
                    notifiedVersion = latest;
                    tray?.ShowBalloonTip(4000, $"PathDial {latest} 可用", "可在「网络与设置 → 程序更新」一键升级。", Forms.ToolTipIcon.Info);
                }
            }
            else
            {
                availableUpdate = null;
                if (manual)
                    UpdateStatus.Text = latest == null ? "GitHub 暂无 Windows 正式包。" : $"当前已是最新版本 {current}。";
            }
        }
        catch (Exception)
        {
            if (manual && !deliberateExit && UpdateButtons.Visibility == Visibility.Visible)
                UpdateStatus.Text = "无法检查 GitHub Releases，请检查网络后重试。";
        }
        finally
        {
            checkingUpdate = false;
            RefreshUpdateButton();
        }
    }

    private readonly CancellationTokenSource updateLifetime = new();

    private async Task ApplyUpdateAsync()
    {
        UpdateButtons.Visibility = Visibility.Collapsed;
        UpdateProgressPanel.Visibility = Visibility.Visible;
        UpdateProgressBar.IsIndeterminate = true;
        UpdateProgressBar.Value = 0;
        UpdatePercentText.Visibility = Visibility.Collapsed;
        var token = updateLifetime.Token;
        var progress = new Progress<WindowsUpdate.UpdateProgress>(update =>
        {
            UpdateStatus.Text = update.Status;
            if (update.Fraction is double fraction)
            {
                var percent = Math.Clamp(fraction * 100.0, 0.0, 100.0);
                UpdateProgressBar.IsIndeterminate = false;
                UpdateProgressBar.Value = percent;
                UpdatePercentText.Text = $"{Math.Round(percent):0}%";
                UpdatePercentText.Visibility = Visibility.Visible;
            }
            else
            {
                UpdateProgressBar.IsIndeterminate = true;
                UpdatePercentText.Visibility = Visibility.Collapsed;
            }
        });
        try
        {
            var current = Environment.ProcessPath!;
            var proxyUrl = model.ActiveProxyUrl;
            UpdateStatus.Text = "正在准备更新…";
            using var update = await Task.Run(() => WindowsUpdate.PrepareAsync(current, progress, token, proxyUrl), token);
            if (deliberateExit) return;
            if (update == null)
            {
                availableUpdate = null;
                UpdateStatus.Text = $"当前已是最新版本 {WindowsUpdate.VersionOf(current)}。";
                return;
            }
            if (!model.CanManageSubscriptions) { UpdateStatus.Text = "请等待当前操作完成后重试。"; return; }
            await ExitAsync(update);
        }
        catch (OperationCanceledException) { UpdateStatus.Text = "更新已取消或请求超时。"; }
        catch (Exception error) { UpdateStatus.Text = "更新未完成：" + error.Message; }
        finally
        {
            UpdateProgressBar.IsIndeterminate = false;
            UpdateProgressPanel.Visibility = Visibility.Collapsed;
            UpdateButtons.Visibility = Visibility.Visible;
            RefreshUpdateButton();
        }
    }

    private async Task ExitAsync(PreparedUpdate? update = null)
    {
        if (deliberateExit) return;
        deliberateExit = true;
        updateLifetime.Cancel();
        refresh?.Stop();
        NodePopup.IsOpen = false;
        try { await model.DisposeAsync(); }
        catch (Exception error)
        {
            update = null;
            System.Windows.MessageBox.Show(this, error is PathDialException ? error.Message :
                "释放接管资源时发生 Windows 错误。", "PathDial", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            trayMenu?.Dispose();
            trayIcon?.Dispose();
            canClose = true;
            Close();
            if (update != null) ((App)Application.Current).FinishUpdate(update);
            else Application.Current.Shutdown();
        }
    }

    internal Border DetachPopupFrame()
    {
        var frame = PopupFrame;
        NodePopup.Child = null;
        return frame;
    }

    internal void ShowSampleUpdateProgress()
    {
        UpdateButtons.Visibility = Visibility.Collapsed;
        UpdateProgressPanel.Visibility = Visibility.Visible;
        UpdateProgressBar.IsIndeterminate = false;
        UpdateProgressBar.Value = 64;
        UpdatePercentText.Text = "64%";
        UpdatePercentText.Visibility = Visibility.Visible;
        UpdateStatus.Text = "正在下载 Windows 0.1.8 · 28.8 MB / 45.0 MB (64%)";
    }

    private async void OnEditSubscription(object sender, RoutedEventArgs args)
    {
        var previous = (sender as FrameworkElement)?.Tag as SubscriptionRow;
        if (Editors.EditSubscription(this, previous?.Profile) is { } profile)
            await model.SaveSubscriptionAsync(profile, previous?.Profile,
                previous is null ? "sub-add" : $"sub:{previous.Profile.EffectiveId}");
    }

    private async void OnBrowseSubscription(object sender, RoutedEventArgs args)
    {
        var selected = Browse("导入本地订阅", "订阅文件|*.yaml;*.yml;*.txt;*.conf|所有文件|*.*");
        if (selected is not null) await model.SaveSubscriptionAsync(new(new(selected, false)), tag: "sub-import");
    }

    private async void OnUseSubscription(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: SubscriptionRow row }) await model.UseSubscriptionAsync(row);
    }

    private async void OnRemoveSubscription(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement { Tag: SubscriptionRow row }) return;
        var note = row.Current && model.Subscriptions.Count() > 1 ? "将切换到列表中的下一个订阅。" : "";
        if (MessageBox.Show(this, $"移除订阅「{row.Title}」及其缓存？{note}", "移除订阅",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
            await model.RemoveSubscriptionAsync(row);
    }

    private async void OnBrowseMihomo(object sender, RoutedEventArgs args)
    {
        var selected = Browse("选择 Mihomo 内核", "可执行程序|*.exe");
        if (selected is not null) await model.SetExecutableAsync(selected, true);
    }

    private async void OnBrowseProxiFyre(object sender, RoutedEventArgs args)
    {
        var selected = Browse("选择 ProxiFyre", "可执行程序|*.exe");
        if (selected is not null) await model.SetExecutableAsync(selected, false);
    }

    private async void OnBrowseApp(object sender, RoutedEventArgs args)
    {
        var selected = Browse("选择代理应用", "可执行程序|*.exe");
        if (selected is not null)
            await model.SaveAppAsync(null, new(Path.GetFileNameWithoutExtension(selected), selected, Selected: false));
    }

    private async void OnRunningApp(object sender, RoutedEventArgs args)
    {
        if (model.IsLoadingRunningApps) return;
        model.IsLoadingRunningApps = true;
        IReadOnlyList<RunningApp> apps;
        try { apps = await Task.Run(ProcessCatalog.Apps); }
        finally { model.IsLoadingRunningApps = false; }
        if (deliberateExit) return;
        var selected = Editors.ChooseRunning(this, apps);
        if (selected is not null) await model.SaveAppAsync(null, new(selected.Name, selected.Path, Selected: false));
    }

    private async void OnAppRoute(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: AppRow row } &&
            Editors.PickAppRoute(this, row.App, model) is { } app && app != row.App)
            await model.SaveAppAsync(row, app);
    }

    private async void OnEditApp(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: AppRow row } && Editors.EditApp(this, row.App) is { } app)
            await model.SaveAppAsync(row, app);
    }

    private async void OnRemoveApp(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: AppRow row }) await model.SaveAppAsync(row, null);
    }

    private async void OnAddRule(object sender, RoutedEventArgs args)
    {
        if (Editors.EditRule(this, null, model.Adapters) is { } rule)
            await model.SaveRuleAsync(null, rule);
    }

    private async void OnEditRule(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: RuleRow row } && Editors.EditRule(this, row.Rule, model.Adapters) is { } rule)
            await model.SaveRuleAsync(row, rule);
    }

    private async void OnRemoveRule(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: RuleRow row }) await model.SaveRuleAsync(row, null);
    }

    private async void OnManagePresets(object sender, RoutedEventArgs args)
    {
        var action = Editors.ManagePresets(this, model.AllPresets, model.CurrentPresetId);
        if (action is null) return;
        switch (action.Value.Action)
        {
            case "switch": await model.SwitchPresetAsync(action.Value.Id); break;
            case "create": await model.CreatePresetAsync(action.Value.Name, action.Value.CopyCurrent, action.Value.SwitchNow); break;
            case "rename": await model.RenamePresetAsync(action.Value.Id, action.Value.Name); break;
            case "delete": await model.DeletePresetAsync(action.Value.Id); break;
        }
    }

    private async void OnAddStrategyGroup(object sender, RoutedEventArgs args)
    {
        if (Editors.EditStrategyGroup(this, null, model.AllSubscriptionProfiles, model.AllAvailableNodes, model.SubscriptionTitle) is { } created)
            await model.SaveStrategyGroupAsync(null, created);
    }

    private async void OnEditStrategyGroup(object sender, RoutedEventArgs args)
    {
        args.Handled = true;
        if (sender is FrameworkElement { Tag: StrategyGroupRow row } &&
            Editors.EditStrategyGroup(this, row.Group, model.AllSubscriptionProfiles, model.AllAvailableNodes, model.SubscriptionTitle) is { } updated)
            await model.SaveStrategyGroupAsync(row.Group, updated);
    }

    private async void OnDeleteStrategyGroup(object sender, RoutedEventArgs args)
    {
        args.Handled = true;
        if (sender is not FrameworkElement { Tag: StrategyGroupRow row }) return;
        if (MessageBox.Show(this, $"确定删除策略组「{row.Name}」？", "删除策略组",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
            await model.DeleteStrategyGroupAsync(row);
    }

    private async void OnImportStrategyGroup(object sender, RoutedEventArgs args)
    {
        var candidates = model.OtherPresetGroups;
        if (candidates.Count == 0) return;
        if (Editors.ImportStrategyGroup(this, candidates) is { } chosen)
            await model.ImportStrategyGroupAsync(chosen);
    }

    private async void OnSelectStrategyGroup(object sender, MouseButtonEventArgs args)
    {
        if (args.OriginalSource is DependencyObject source && FindAncestor<Button>(source) is not null) return;
        if (sender is FrameworkElement { Tag: StrategyGroupRow row })
            await model.ChooseStrategyGroupAsync(row);
    }

    private static T? FindAncestor<T>(DependencyObject current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match) return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private string? Browse(string title, string filter)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private void OnComboWheel(object sender, MouseWheelEventArgs args)
    {
        if (sender is not ComboBox { IsDropDownOpen: false } combo) return;
        args.Handled = true;
        if (combo.Parent is UIElement parent)
            parent.RaiseEvent(new MouseWheelEventArgs(args.MouseDevice, args.Timestamp, args.Delta)
            { RoutedEvent = MouseWheelEvent, Source = combo });
    }

    private void OnDropdown(object sender, RoutedEventArgs args)
    {
        if (NodePopup.IsOpen)
        {
            NodePopup.IsOpen = false;
            return;
        }
        // When StaysOpen="False", clicking the ToggleButton while open first light-dismisses
        // the popup on MouseDown, then fires Click. Suppress the immediate re-open.
        if (Environment.TickCount64 - popupClosedAt < 250)
        {
            NodeButton.IsChecked = false;
            return;
        }
        OpenDropdown();
    }

    private void OpenDropdown()
    {
        if (!model.HasNodes) return;
        var placement = GetPlacement();
        if (placement.Height < PopupRowHeight || placement.Width < 120) return;
        PopupFrame.Width = placement.Width;
        PopupFrame.Height = placement.Height;
        NodeButton.IsChecked = true;
        NodePopup.IsOpen = true;
    }

    private (double Width, double Height, double X, bool Above) GetPlacement()
    {
        var anchor = NodeButton.PointToScreen(new Point(0, 0));
        var center = NodeButton.PointToScreen(new Point(NodeButton.ActualWidth / 2, NodeButton.ActualHeight / 2));
        var buttonBottom = NodeButton.PointToScreen(new Point(0, NodeButton.ActualHeight)).Y;
        var contentStart = ContentArea.PointToScreen(new Point(0, 0));
        var contentEnd = ContentArea.PointToScreen(new Point(ContentArea.ActualWidth, ContentArea.ActualHeight));
        var screen = Forms.Screen.FromPoint(new System.Drawing.Point((int)center.X, (int)center.Y)).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(NodeButton);
        var left = Math.Max(contentStart.X, screen.Left);
        var right = Math.Min(contentEnd.X, screen.Right);
        var width = Math.Min(NodeButton.ActualWidth, Math.Max(0, right - left) / dpi.DpiScaleX);
        var x = right > left ? (Math.Clamp(anchor.X, left, Math.Max(left, right - width * dpi.DpiScaleX)) - anchor.X) /
            dpi.DpiScaleX : 0;
        var above = (anchor.Y - Math.Max(contentStart.Y, screen.Top)) / dpi.DpiScaleY - 4;
        var below = (Math.Min(contentEnd.Y, screen.Bottom) - buttonBottom) / dpi.DpiScaleY - 4;
        var wanted = Math.Min(8, model.DropdownItems.Count) * PopupRowHeight + 10;
        var up = below < wanted && above > below;
        var room = up ? above : below;
        var fit = Math.Floor(Math.Max(0, room - 10) / PopupRowHeight) * PopupRowHeight + 10;
        return (width, Math.Max(0, Math.Min(wanted, Math.Min(room, fit))), x, up);
    }

    private CustomPopupPlacement[] PositionPopup(Size popup, Size target, Point offset)
    {
        var placement = GetPlacement();
        return [new(new Point(offset.X + placement.X, offset.Y + (placement.Above ? -popup.Height - 4 : target.Height + 4)),
            PopupPrimaryAxis.Horizontal)];
    }

    private void OnDropdownOpened(object? sender, EventArgs args)
    {
        _ = Dispatcher.InvokeAsync(() =>
        {
            DropdownNodes.SelectedItem = model.SelectedDropdownRow;
            if (model.SelectedDropdownRow is { } selected)
            {
                DropdownNodes.ScrollIntoView(selected);
                DropdownNodes.UpdateLayout();
                if (DropdownNodes.ItemContainerGenerator.ContainerFromItem(selected) is ListBoxItem container)
                    container.Focus();
            }
            if (!DropdownNodes.IsKeyboardFocusWithin) DropdownNodes.Focus();
            UpdateViewport();
        }, DispatcherPriority.Loaded);
    }

    private void OnDropdownClosed(object? sender, EventArgs args)
    {
        popupClosedAt = Environment.TickCount64;
        NodeButton.IsChecked = false;
        if (returnFocus) NodeButton.Focus();
        returnFocus = false;
        UpdateViewport();
    }

    private void OnNodeButtonKey(object sender, System.Windows.Input.KeyEventArgs args)
    {
        if (args.Key is not (Key.Down or Key.Up or Key.F4)) return;
        args.Handled = true;
        OpenDropdown();
    }

    private async void OnDropdownKey(object sender, System.Windows.Input.KeyEventArgs args)
    {
        if (args.Key == Key.Enter && args.OriginalSource is DependencyObject source && FindAncestor<Button>(source) is not null) return;
        if (args.Key is not (Key.Escape or Key.Enter or Key.Tab)) return;
        if (args.Key != Key.Tab) args.Handled = true;
        var selected = DropdownNodes.SelectedItem as NodeRow;
        returnFocus = true;
        NodePopup.IsOpen = false;
        if (args.Key == Key.Enter && selected is not null) await model.ChooseNodeAsync(selected);
    }

    private async void OnNodeListKey(object sender, System.Windows.Input.KeyEventArgs args)
    {
        if (args.OriginalSource is DependencyObject source && FindAncestor<Button>(source) is not null) return;
        if (args.Key == Key.Enter && NodeList.SelectedItem is NodeRow row)
        {
            args.Handled = true;
            await model.ChooseNodeAsync(row);
        }
    }

    private async void OnNodeClick(object sender, MouseButtonEventArgs args)
    {
        if (sender is not ListBox list || args.OriginalSource is not DependencyObject source) return;
        if (FindAncestor<Button>(source) is not null) return;
        if (ItemsControl.ContainerFromElement(list, source) is not ListBoxItem { DataContext: NodeRow row }) return;
        if (list == DropdownNodes)
        {
            returnFocus = true;
            NodePopup.IsOpen = false;
        }
        await model.ChooseNodeAsync(row);
    }

    private static void ClearMenu(Forms.ToolStripMenuItem menu)
    {
        while (menu.DropDownItems.Count > 0)
        {
            var item = menu.DropDownItems[0];
            menu.DropDownItems.RemoveAt(0);
            item.Dispose();
        }
    }

    private void OnConnections(object sender, RoutedEventArgs args) => Editors.ShowConnections(this, model);

    private void OnFavorite(object sender, RoutedEventArgs args)
    {
        args.Handled = true;
        if (sender is FrameworkElement { Tag: NodeRow row }) model.ToggleFavorite(row);
    }

    private void OnLocateNode(object sender, RoutedEventArgs args)
    {
        if (model.LocateTarget is not { } selected) return;
        model.Search = "";
        model.FavoritesOnly = model.HideFailed = false;
        NodeList.ScrollIntoView(selected);
    }

    private async void OnUseCurrentVersion(object sender, RoutedEventArgs args) => await model.SetAutoStartAsync(true);

    private async void OnTestNode(object sender, RoutedEventArgs args)
    {
        args.Handled = true;
        if (sender is FrameworkElement { Tag: NodeRow row })
            await model.TestNodeAsync(row);
    }

    private void OnNodeScroll(object sender, ScrollChangedEventArgs args) =>
        _ = Dispatcher.InvokeAsync(UpdateViewport, DispatcherPriority.Background);

    private void OnAppsAddMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        var running = new MenuItem { Header = "添加运行中的应用" };
        running.Click += OnRunningApp;
        var browse = new MenuItem { Header = "选择本地 EXE" };
        browse.Click += OnBrowseApp;
        menu.Items.Add(running);
        menu.Items.Add(browse);
        menu.PlacementTarget = sender as UIElement;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnSubscriptionAddMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        var remote = new MenuItem { Header = "添加远程订阅" };
        remote.Click += OnEditSubscription;
        var local = new MenuItem { Header = "导入本地文件" };
        local.Click += OnBrowseSubscription;
        menu.Items.Add(remote);
        menu.Items.Add(local);
        menu.PlacementTarget = sender as UIElement;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnSelectTheme(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string theme })
            model.Theme = theme;
    }

    private void UpdateViewport()
    {
        if (deliberateExit || !IsLoaded) return;
        var visible = IsVisible && WindowState != WindowState.Minimized;
        var list = model.NodesVisible ? NodeList : NodePopup.IsOpen ? DropdownNodes : null;
        model.ScheduleLatency(list is null || !visible ? [] : VisibleRows(list), visible);
    }

    private static IEnumerable<NodeRow> VisibleRows(ListBox list)
    {
        var presenter = Descendants<ScrollContentPresenter>(list).FirstOrDefault();
        if (presenter is null || !presenter.IsVisible) yield break;
        var viewport = new Rect(0, 0, presenter.ActualWidth, presenter.ActualHeight);
        foreach (var container in Descendants<ListBoxItem>(presenter))
        {
            if (!container.IsVisible || container.DataContext is not NodeRow row) continue;
            var bounds = container.TransformToAncestor(presenter).TransformBounds(new Rect(container.RenderSize));
            if (bounds.IntersectsWith(viewport) && bounds.Bottom > 0 && bounds.Top < viewport.Bottom)
                yield return row;
        }
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }
}
