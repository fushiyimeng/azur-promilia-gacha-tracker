using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace GachaDesktop;

internal sealed class UpdateWindow : Window
{
    private static readonly Brush MutedBrush = new SolidColorBrush(Color.FromRgb(96, 113, 138));
    private static readonly Brush AccentBrush = new SolidColorBrush(Color.FromRgb(40, 101, 200));
    private static readonly Brush ErrorBrush = new SolidColorBrush(Color.FromRgb(179, 38, 30));
    private static readonly Brush CardBrush = new SolidColorBrush(Color.FromRgb(244, 247, 251));
    private static readonly Brush NoteBorderBrush = new SolidColorBrush(Color.FromRgb(224, 231, 240));

    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly Dictionary<string, TextBlock> editionSummaries = new();
    private readonly List<RadioButton> editionButtons = [];
    private readonly TextBlock currentText = new() { FontWeight = FontWeights.SemiBold };
    private readonly TextBlock latestText = new() { FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly TextBlock planText = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private readonly TextBlock statusText = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly ProgressBar progressBar = new() { Height = 12, Margin = new Thickness(0, 10, 0, 0), Minimum = 0, Maximum = 100 };
    private readonly TextBlock kindText = new() { FontWeight = FontWeights.SemiBold, Foreground = AccentBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
    private readonly Border notesCard = new() { Background = Brushes.White, BorderBrush = NoteBorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
    private readonly StackPanel notesPanel = new();
    private readonly Button checkButton = MakeButton(Lang.T("检查更新"));
    private readonly Button startButton = MakeButton(Lang.T("开始下载"), primary: true);
    private readonly Button pauseButton = MakeButton(Lang.T("暂停"));
    private readonly Button stopButton = MakeButton(Lang.T("停止并清理"));
    private readonly Button applyButton = MakeButton(Lang.T("立即重启更新"), primary: true);
    private readonly Button laterButton = MakeButton(Lang.T("暂不更新"));
    private readonly bool checkOnOpen;
    private bool syncingEditions;
    private bool stopRunning;
    private bool closed;
    private string notesSignature = "";

    internal UpdateWindow(bool checkOnOpen = false)
    {
        this.checkOnOpen = checkOnOpen;
        Title = Lang.T("软件更新");
        Width = 620;
        MaxHeight = Math.Max(480, SystemParameters.WorkArea.Height - 80);
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        FontFamily = Lang.Font;
        FontSize = 13;
        Background = Brushes.White;
        Foreground = new SolidColorBrush(Color.FromRgb(27, 41, 60));

        var panel = new StackPanel { Margin = new Thickness(24, 20, 24, 18) };
        panel.Children.Add(new TextBlock { Text = Lang.T("软件更新"), FontSize = 20, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = Lang.T("选择要更新的版本，下载在后台进行；关闭此窗口不会中断下载。"),
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = MutedBrush, Margin = new Thickness(0, 5, 0, 0)
        });

        var versionRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 14, 0, 0) };
        DockPanel.SetDock(latestText, Dock.Right);
        versionRow.Children.Add(latestText);
        versionRow.Children.Add(currentText);

        var versionCard = new Border { Background = CardBrush, CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 12, 0, 0) };
        var versionPanel = new StackPanel();
        versionPanel.Children.Add(kindText);
        versionPanel.Children.Add(versionRow);
        versionPanel.Children.Add(planText);
        versionPanel.Children.Add(statusText);
        versionPanel.Children.Add(progressBar);
        versionCard.Child = versionPanel;
        panel.Children.Add(versionCard);

        notesCard.Child = notesPanel;
        panel.Children.Add(notesCard);

        var editionCard = new Border { Background = CardBrush, CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 12, 14, 10), Margin = new Thickness(0, 12, 0, 0) };
        var editionPanel = new StackPanel();
        editionPanel.Children.Add(new TextBlock { Text = Lang.T("选择要更新的版本"), FontWeight = FontWeights.SemiBold });
        foreach (var choice in UpdateService.EditionChoices)
        {
            var label = new TextBlock { Text = Lang.T(choice.LabelKey), FontWeight = FontWeights.SemiBold };
            var description = new TextBlock
            {
                Text = Lang.T(EditionDescriptionKey(choice.Id)), TextWrapping = TextWrapping.Wrap,
                FontSize = 12, Foreground = MutedBrush, Margin = new Thickness(0, 2, 0, 0)
            };
            var summary = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0), Foreground = AccentBrush };
            editionSummaries[choice.Id] = summary;
            var content = new StackPanel();
            content.Children.Add(label);
            content.Children.Add(description);
            content.Children.Add(summary);
            var radio = new RadioButton
            {
                GroupName = "UpdateEdition", Tag = choice.Id, Content = content,
                Margin = new Thickness(0, 9, 0, 0), VerticalContentAlignment = VerticalAlignment.Top,
                IsChecked = choice.Id == UpdateManager.SelectedEdition
            };
            AutomationProperties.SetName(radio, Lang.T(choice.LabelKey));
            radio.Checked += (_, _) => EditionChecked(choice.Id);
            editionButtons.Add(radio);
            editionPanel.Children.Add(radio);
        }
        editionCard.Child = editionPanel;
        panel.Children.Add(editionCard);

        var buttons = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(checkButton);
        buttons.Children.Add(startButton);
        buttons.Children.Add(pauseButton);
        buttons.Children.Add(stopButton);
        buttons.Children.Add(applyButton);
        buttons.Children.Add(laterButton);
        panel.Children.Add(buttons);

        panel.Children.Add(new TextBlock
        {
            Text = Lang.T("下载在后台进行，关闭此窗口不会中断下载；重新打开「检查更新」可查看进度。\n切换版本会下载完整包；同一版本的小更新会按完整文件清单逐文件比对，只下载变更文件并自动合并替换。"),
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = MutedBrush, Margin = new Thickness(0, 4, 0, 0)
        });
        panel.Children.Add(new TextBlock
        {
            Text = Lang.T("更新完成后会自动重启软件，账号和设置会保留。"),
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = MutedBrush, Margin = new Thickness(0, 4, 0, 0)
        });

        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = panel
        };

        checkButton.Click += async (_, _) => await RunCheckAsync();
        startButton.Click += (_, _) => { UpdateManager.Start(); Refresh(); };
        pauseButton.Click += (_, _) =>
        {
            if (UpdateManager.Paused) UpdateManager.Resume();
            else UpdateManager.Pause();
            Refresh();
        };
        stopButton.Click += async (_, _) =>
        {
            if (stopRunning) return;
            stopRunning = true;
            Refresh();
            try { await UpdateManager.StopAsync(); }
            finally { stopRunning = false; Refresh(); }
        };
        applyButton.Click += (_, _) =>
        {
            if (UpdateManager.Apply())
            {
                Refresh();
                Application.Current.Shutdown();
            }
            else
            {
                Refresh();
            }
        };
        laterButton.Click += (_, _) => Close();

        timer.Tick += (_, _) => Refresh();
        Loaded += async (_, _) =>
        {
            timer.Start();
            Refresh();
            if (checkOnOpen) await RunCheckAsync();
        };
        Closed += (_, _) =>
        {
            closed = true;
            timer.Stop();
        };
    }

    internal void RequestCheck()
    {
        if (closed) return;
        Activate();
        if (UpdateManager.Phase is UpdatePhase.Idle or UpdatePhase.Failed) _ = RunCheckAsync();
    }

    private async Task RunCheckAsync()
    {
        if (closed || UpdateManager.Phase is not (UpdatePhase.Idle or UpdatePhase.Failed)) return;
        await UpdateManager.CheckLatestAsync();
        Refresh();
    }

    private void EditionChecked(string edition)
    {
        if (syncingEditions) return;
        UpdateManager.SelectEdition(edition);
        Refresh();
    }

    private void SyncEditions()
    {
        if (syncingEditions) return;
        syncingEditions = true;
        try
        {
            foreach (RadioButton radio in editionButtons)
            {
                bool selected = string.Equals(radio.Tag as string, UpdateManager.SelectedEdition, StringComparison.Ordinal);
                if (radio.IsChecked != selected) radio.IsChecked = selected;
            }
        }
        finally { syncingEditions = false; }
    }

    private void Refresh()
    {
        if (closed) return;
        UpdatePhase phase = UpdateManager.Phase;
        ReleaseInfo? latest = UpdateManager.Latest;
        bool active = phase is UpdatePhase.Downloading or UpdatePhase.Verifying or UpdatePhase.Extracting
            or UpdatePhase.Ready or UpdatePhase.Applying;
        UpdatePlan? plan = active ? UpdateManager.Plan : UpdateManager.CurrentPlan;
        bool selectedIsCurrent = string.Equals(UpdateManager.SelectedEdition, UpdateService.Edition, StringComparison.Ordinal);
        bool versionUpdate = latest?.IsNewer == true;
        bool sameVersion = latest is not null && latest.Version.CompareTo(UpdateService.CurrentVersion) == 0;
        int installedRevision = UpdateService.InstalledRevision();
        UpdateManifest? targetManifest = UpdateManager.LatestManifest;
        int targetRevision = targetManifest is null ? 1 : UpdateService.RevisionOf(targetManifest);
        bool hotfix = sameVersion && targetManifest is not null && targetRevision > installedRevision;
        bool planHotfix = IsHotfixPlan(plan, latest);
        bool hasUpdate = plan is not null || versionUpdate || (hotfix && selectedIsCurrent);

        currentText.Text = Lang.T("当前版本：{0}（{1}）", UpdateService.CurrentVersionText,
            Lang.T(UpdateService.EditionName(UpdateService.Edition)));
        latestText.Text = latest is null
            ? Lang.T("最新版本：未检查")
            : targetManifest is not null
                ? Lang.T("最新版本：v{0}（修订 {1}）", latest.VersionText, targetRevision)
                : Lang.T("最新版本：v{0}", latest.VersionText);

        string kind = "";
        if (latest is not null)
        {
            if (versionUpdate) kind = Lang.T("版本更新：v{0} → v{1}", UpdateService.CurrentVersionText, latest.VersionText);
            else if (hotfix) kind = Lang.T("修复更新（同版本热修）：v{0} 修订 {1} → 修订 {2}", UpdateService.CurrentVersionText, installedRevision, targetRevision);
            else if (!selectedIsCurrent && plan is not null) kind = Lang.T("版本切换：{0}", Lang.T(UpdateService.EditionName(UpdateManager.SelectedEdition)));
        }
        kindText.Text = kind;
        kindText.Visibility = kind.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        foreach (var choice in UpdateService.EditionChoices)
        {
            if (editionSummaries.TryGetValue(choice.Id, out TextBlock? summary))
                summary.Text = EditionSummary(latest, choice.Id);
        }
        SyncEditions();
        UpdateNotes(latest, versionUpdate, hotfix);

        string? planMessage = null;
        string startLabel = Lang.T("开始下载");
        if (plan is not null)
        {
            string planSize = Mb(plan.Asset.Size);
            long fullSize = UpdateService.FindFullAsset(plan.Release, plan.Edition)?.Size ?? 0;
            if (plan.Kind == UpdatePlanKind.Delta)
            {
                if (planHotfix)
                {
                    planMessage = fullSize > 0
                        ? Lang.T("修复更新：需下载 {0} 个文件，约 {1} MB（完整包约 {2} MB）", plan.FileCount, planSize, Mb(fullSize))
                        : Lang.T("修复更新：需下载 {0} 个文件，约 {1} MB", plan.FileCount, planSize);
                    startLabel = Lang.T("下载修复");
                }
                else
                {
                    planMessage = fullSize > 0
                        ? Lang.T("小更新：需下载 {0} 个文件，约 {1} MB（完整包约 {2} MB）", plan.FileCount, planSize, Mb(fullSize))
                        : Lang.T("小更新：需下载 {0} 个文件，约 {1} MB", plan.FileCount, planSize);
                    startLabel = Lang.T("下载小更新");
                }
            }
            else if (!selectedIsCurrent)
            {
                planMessage = Lang.T("切换版本：将下载完整包，约 {0} MB", planSize);
                startLabel = Lang.T("下载并切换版本");
            }
            else
            {
                planMessage = Lang.T("完整包：约 {0} MB", planSize);
                startLabel = Lang.T("下载完整包");
            }
        }
        else if (latest is not null && hotfix)
        {
            planMessage = Lang.T("发现修复更新，但当前无法直接应用；请检查本地文件或等待完整包。");
        }
        else if (latest is not null && (latest.IsNewer || !selectedIsCurrent))
        {
            planMessage = Lang.T("最新版本没有提供该版本的安装包（{0}）。", Lang.T(UpdateService.EditionName(UpdateManager.SelectedEdition)));
        }
        if (phase == UpdatePhase.Ready && planMessage is not null)
            planMessage += "\n" + Lang.T("已有准备好的更新；如需切换版本，请先点「停止并清理」。");
        planText.Text = planMessage ?? "";
        planText.Visibility = planMessage is null ? Visibility.Collapsed : Visibility.Visible;
        planText.Foreground = plan is null && planMessage is not null ? ErrorBrush : AccentBrush;
        startButton.Content = startLabel;

        switch (phase)
        {
            case UpdatePhase.Checking:
                statusText.Text = Lang.T("正在检查更新…");
                statusText.Foreground = MutedBrush;
                break;
            case UpdatePhase.Downloading:
                if (UpdateManager.Paused)
                    statusText.Text = Lang.T("已暂停（{0}%），点击「继续」恢复下载。", UpdateManager.Percent);
                else if (IsHotfixPlan(UpdateManager.Plan, latest))
                    statusText.Text = Lang.T("正在下载修复包… {0}%", UpdateManager.Percent);
                else if (UpdateManager.Plan?.Kind == UpdatePlanKind.Delta)
                    statusText.Text = Lang.T("正在下载小更新包… {0}%", UpdateManager.Percent);
                else
                    statusText.Text = Lang.T("正在下载更新包… {0}%", UpdateManager.Percent);
                statusText.Foreground = AccentBrush;
                break;
            case UpdatePhase.Verifying:
                statusText.Text = Lang.T("正在校验更新包…");
                statusText.Foreground = AccentBrush;
                break;
            case UpdatePhase.Extracting:
                statusText.Text = Lang.T("正在解压更新包…");
                statusText.Foreground = AccentBrush;
                break;
            case UpdatePhase.Ready:
                statusText.Text = planHotfix
                    ? Lang.T("修复更新已准备就绪。点击「立即重启更新」完成修复。")
                    : Lang.T("更新已准备就绪。点击「立即重启更新」完成安装。");
                statusText.Foreground = AccentBrush;
                break;
            case UpdatePhase.Applying:
                statusText.Text = Lang.T("正在准备更新，软件将自动关闭并重启…");
                statusText.Foreground = AccentBrush;
                break;
            case UpdatePhase.Failed:
                statusText.Text = UpdateManager.Error ?? Lang.T("更新失败：{0}", "?");
                statusText.Foreground = ErrorBrush;
                break;
            default:
                if (latest is null)
                {
                    statusText.Text = Lang.T("点击「检查更新」获取最新版本。");
                    statusText.Foreground = MutedBrush;
                }
                else if (versionUpdate)
                {
                    statusText.Text = Lang.T("发现新版本 {0}（当前 {1}）。", latest.Tag, UpdateService.CurrentVersionText);
                    statusText.Foreground = plan is null ? ErrorBrush : AccentBrush;
                }
                else if (hotfix && selectedIsCurrent && plan is not null)
                {
                    statusText.Text = Lang.T("发现修复更新，可只下载变更文件完成修复。");
                    statusText.Foreground = AccentBrush;
                }
                else if (plan is not null)
                {
                    statusText.Text = Lang.T("当前版本与最新版本相同，可直接切换版本。");
                    statusText.Foreground = AccentBrush;
                }
                else if (hotfix)
                {
                    statusText.Text = Lang.T("发现修复更新（修订 {0} → 修订 {1}）。", installedRevision, targetRevision);
                    statusText.Foreground = selectedIsCurrent ? ErrorBrush : MutedBrush;
                }
                else
                {
                    statusText.Text = Lang.T("当前已是最新版本（{0}）。", UpdateService.CurrentVersionText);
                    statusText.Foreground = MutedBrush;
                }
                break;
        }

        bool showProgress = active;
        progressBar.Visibility = showProgress ? Visibility.Visible : Visibility.Collapsed;
        progressBar.IsIndeterminate = phase is UpdatePhase.Verifying or UpdatePhase.Extracting or UpdatePhase.Applying;
        progressBar.Value = phase == UpdatePhase.Ready ? 100 : UpdateManager.Percent;

        checkButton.IsEnabled = phase is UpdatePhase.Idle or UpdatePhase.Failed;
        startButton.IsEnabled = phase is UpdatePhase.Idle or UpdatePhase.Failed && plan is not null && !stopRunning;
        pauseButton.IsEnabled = phase == UpdatePhase.Downloading && !stopRunning;
        pauseButton.Content = UpdateManager.Paused ? Lang.T("继续") : Lang.T("暂停");
        stopButton.IsEnabled = phase is UpdatePhase.Downloading or UpdatePhase.Verifying or UpdatePhase.Extracting or UpdatePhase.Ready && !stopRunning;
        applyButton.IsEnabled = phase == UpdatePhase.Ready;
        laterButton.Visibility = hasUpdate ? Visibility.Visible : Visibility.Collapsed;
        laterButton.IsEnabled = hasUpdate && phase is UpdatePhase.Idle or UpdatePhase.Failed or UpdatePhase.Checking or UpdatePhase.Ready;
        bool editionsEnabled = phase is UpdatePhase.Idle or UpdatePhase.Failed or UpdatePhase.Checking && !stopRunning;
        foreach (RadioButton radio in editionButtons) radio.IsEnabled = editionsEnabled;
    }

    private static bool IsHotfixPlan(UpdatePlan? plan, ReleaseInfo? latest) =>
        plan?.Manifest is { } manifest && latest is not null
        && latest.Version.CompareTo(UpdateService.CurrentVersion) == 0
        && UpdateService.RevisionOf(manifest) > UpdateService.InstalledRevision();

    private void UpdateNotes(ReleaseInfo? latest, bool versionUpdate, bool hotfix)
    {
        UpdateManifest? manifest = UpdateManager.LatestManifest;
        IReadOnlyList<string> fixes = manifest?.Fixes ?? [];
        IReadOnlyList<string> features = manifest?.Features ?? [];
        bool show = manifest is not null && latest is not null && (versionUpdate || hotfix) && (fixes.Count > 0 || features.Count > 0);
        if (!show)
        {
            notesCard.Visibility = Visibility.Collapsed;
            notesSignature = "";
            return;
        }
        string signature = string.Join("|", manifest!.Version, manifest.Revision.ToString(CultureInfo.InvariantCulture),
            versionUpdate ? "v" : "h", string.Join("\u001f", fixes), string.Join("\u001f", features));
        if (signature != notesSignature)
        {
            notesSignature = signature;
            notesPanel.Children.Clear();
            notesPanel.Children.Add(new TextBlock
            {
                Text = Lang.T(versionUpdate ? "本次版本更新" : "本次修复更新"),
                FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4)
            });
            AddNoteSection(Lang.T("修复内容"), fixes, first: true);
            AddNoteSection(Lang.T("更新内容"), features, first: fixes.Count == 0);
        }
        notesCard.Visibility = Visibility.Visible;
    }

    private void AddNoteSection(string heading, IReadOnlyList<string> items, bool first)
    {
        if (items.Count == 0) return;
        notesPanel.Children.Add(new TextBlock
        {
            Text = heading, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = MutedBrush,
            Margin = new Thickness(0, first ? 0 : 8, 0, 0)
        });
        foreach (string item in items)
            notesPanel.Children.Add(new TextBlock
            {
                Text = "• " + item, TextWrapping = TextWrapping.Wrap, FontSize = 12,
                Margin = new Thickness(6, 3, 0, 0), Foreground = new SolidColorBrush(Color.FromRgb(27, 41, 60))
            });
    }

    private static string EditionSummary(ReleaseInfo? latest, string edition)
    {
        if (latest is null) return Lang.T("尚未检查");
        UpdatePlan? plan = UpdateManager.PlanFor(edition);
        bool current = string.Equals(edition, UpdateService.Edition, StringComparison.Ordinal);
        if (plan is not null)
        {
            string size = Mb(plan.Asset.Size);
            if (plan.Kind == UpdatePlanKind.Delta)
                return IsHotfixPlan(plan, latest)
                    ? Lang.T("修复更新：{0} 个文件，约 {1} MB", plan.FileCount, size)
                    : Lang.T("小更新：{0} 个文件，约 {1} MB", plan.FileCount, size);
            if (!current) return Lang.T("切换版本：完整包约 {0} MB", size);
            return Lang.T("完整包约 {0} MB", size);
        }
        if (!current) return latest.IsNewer ? Lang.T("暂无可用更新包") : Lang.T("暂无可用安装包");
        return latest.IsNewer ? Lang.T("暂无可用更新包") : Lang.T("当前版本");
    }

    private static string EditionDescriptionKey(string edition) => edition switch
    {
        "full" => "自带 .NET 10、Python、OCR 与全部资源，下载即用",
        "lite" => "需自备 .NET 10 与 Python 3.13（含依赖）",
        _ => "仅网络获取；需系统已装 .NET 10（不含 OCR 与立绘）"
    };

    private static string Mb(long bytes) => bytes > 0
        ? (bytes / 1024.0 / 1024.0).ToString("0.0", CultureInfo.InvariantCulture)
        : "?";

    private static Button MakeButton(string text, bool primary = false)
    {
        var button = new Button
        {
            Content = text, Padding = new Thickness(13, 7, 13, 7), Margin = new Thickness(0, 0, 8, 8), MinWidth = 86
        };
        if (primary)
        {
            button.Background = AccentBrush;
            button.Foreground = Brushes.White;
            button.BorderBrush = AccentBrush;
            button.FontWeight = FontWeights.SemiBold;
        }
        return button;
    }
}