using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace GachaDesktop;

public partial class MainWindow : Window
{
    private readonly string appDirectory = AppContext.BaseDirectory;
    private readonly string stateDirectory = Path.Combine(AppContext.BaseDirectory, "local-state");
    private readonly string pythonSetting = Path.Combine(AppContext.BaseDirectory, "local-state", "python-path.txt");
    private readonly string profilePath = Path.Combine(AppContext.BaseDirectory, "local-state", "capture-profile.json");
    private readonly string selectedPoolsPath = Path.Combine(AppContext.BaseDirectory, "local-state", "selected-pools.json");
    private static Brush selectedBackground => Theme.SelectedBackground;
    private static Brush FilterSelectedForeground => Theme.SelectedForeground;
    private static Brush FilterSelectedBorder => Theme.SelectedBorder;
    private History? history;
    private CaptureProfile? defaultProfile;
    private CaptureProfile? captureProfile;
    private string? selectedPython;
    private CancellationTokenSource? cancellation;
    private OcrCaptureSession? ocrSession;
    private NetworkCapture? networkCapture;
    private DispatcherTimer? networkProgressTimer;
    private bool networkProgressBusy;
    private bool networkSaved;
    private bool networkAutoComplete;
    private static readonly (int Id, string Name)[] GachaOrder = [(1, "弦定观测"), (2, "羁点观测"), (8, "新手观测"), (9, "角色常驻"), (10, "灵子常驻")];
    private CancellationTokenSource? warmupStop;
    private Task? warmupTask;
    private bool closeWhenDone;
    private bool refreshingAccounts;
    private HistorySnapshot? currentSnapshot;
    private string? previewName;
    private readonly Dictionary<string, Button> artBackgroundButtons = new(StringComparer.OrdinalIgnoreCase);
    private bool uiSettingsSyncing;

    public MainWindow()
    {
        Lang.Initialize();
        UidPrivacy.Initialize();
        UpdateManager.Initialize();
        Theme.Initialize();
        WindowBackgrounds.Initialize();
        InitializeComponent();
        WindowBackgrounds.Apply(this);
        SourceInitialized += (_, _) => Theme.ApplyTitleBar(this);
        VersionLabel.Text = "v" + UpdateService.CurrentVersionText;
        System.Windows.Automation.AutomationProperties.SetName(VersionLabel, Lang.T("当前版本：{0}", UpdateService.CurrentVersionText));
        if (AppMode.NetworkOnly) ApplyNetworkOnlyMode();
        FontFamily = Lang.Font;
        Navigate(OverviewPage, OverviewNav);
        InitializeUiSettings();
        StarFilter.SelectedIndex = 0;
        InitializeCaptureProfile();
        try
        {
            if (File.Exists(pythonSetting)) selectedPython = File.ReadAllText(pythonSetting).Trim();
            history = new History(appDirectory, stateDirectory);
            CleanupOldRuns();
            string active = Path.Combine(stateDirectory, "active-uid.txt");
            string? uid = File.Exists(active) ? File.ReadAllText(active).Trim() : null;
            bool hasAccount = history.Accounts().Contains(uid);
            ApplyHistory(hasAccount ? history.LoadAccount(uid!) : history.Load());
            RefreshAccounts(hasAccount ? uid : null);
        }
        catch (Exception error)
        {
            SourceStatus.Text = Lang.T("读取失败");
            SourceTitle.Text = Lang.T("无法加载记录");
            SourceDetails.Text = error.Message;
            AppendLog(error.Message);
        }
        PythonLabel.Text = selectedPython ?? Lang.T("Python 环境将在开始时自动检测");
        Loaded += (_, _) =>
        {
            StartOcrWarmup();
            _ = StartNetworkCaptureAsync();
            networkProgressTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            networkProgressTimer.Tick += async (_, _) => await RefreshNetworkProgressAsync();
            networkProgressTimer.Start();
            _ = AutoCheckForUpdatesAsync();
        };
    }

    private void ApplyNetworkOnlyMode()
    {
        StartButton.Visibility = Visibility.Collapsed;
        PythonLabel.Visibility = Visibility.Collapsed;
        PoolCard.Visibility = Visibility.Collapsed;
        ManualUidPanel.Visibility = Visibility.Collapsed;
        CaptureIntro.Text = Lang.T("极简版（仅网络获取）：先打开本软件，再打开游戏并登录；登录约 10 秒后自动从网络获取抽卡历史，点「从网络获取」保存。此版本不包含 OCR 采集。");
    }

    private void StartOcrWarmup()
    {
        if (AppMode.NetworkOnly) return;
        if (captureProfile is not { KeepOcrLoaded: true, PreloadOcrOnStartup: true } || warmupTask is { IsCompleted: false }
            || ocrSession is { IsRunning: true }) return;
        ReleaseOcrSession();
        warmupStop = new CancellationTokenSource();
        warmupTask = PrepareOcrAsync(warmupStop.Token);
    }

    private async Task PrepareOcrAsync(CancellationToken token)
    {
        try
        {
            string collector = Path.Combine(appDirectory, "collector");
            string? selected = selectedPython;
            var python = await Task.Run(() => CaptureProcess.FindPython(selected, collector, token), token);
            token.ThrowIfCancellationRequested();
            PythonLabel.Text = python.Executable;
            // Only the parent directories are used to locate the shared model cache.
            ocrSession = new OcrCaptureSession(python, collector, Path.Combine(stateDirectory, "runs", "warmup"),
                line => Dispatcher.BeginInvoke(() => { if (!token.IsCancellationRequested) ReportCollectorLine(line); }));
            AppendLog(Lang.T("已启动后台 OCR 预热，可直接开始采集。"));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested) AppendLog(Lang.T("OCR 预热启动失败，采集时将重试。{0}", error.Message));
        }
    }

    private bool networkAttempting;
    private int[] gamePidsAtStartup = [];
    private bool gamePidsCaptured;

    private async Task<bool> TryCaptureFromNetworkAsync(int waitSeconds)
    {
        if (networkAttempting) return false;
        networkAttempting = true;
        while (networkProgressBusy) await Task.Delay(50);
        try
        {
            if (networkCapture is null || !networkCapture.IsRunning)
                await StartNetworkCaptureAsync();
            if (networkCapture is null || !networkCapture.IsRunning)
                return false;

            DateTime deadline = DateTime.UtcNow.AddSeconds(waitSeconds);
            int[] gamePids = NetworkCapture.GameProcessIds();
            bool gameSeen = gamePids.Length > 0;
            if (gameSeen && gamePidsAtStartup.Length > 0 && gamePids.Intersect(gamePidsAtStartup).Any())
            {
                // A complete capture is still usable even when the game process was not recognized at startup.
                if (await TrySaveNetworkHistoryAsync()) return true;
                ShowGameAlreadyRunningWarning();
                return false;
            }

            NetworkStatus.Text = gameSeen
                ? Lang.T("正在等待网络数据（请先打开游戏并登录）…")
                : Lang.T("网络获取已加载就绪，等待游戏启动…（请先打开游戏并登录）");
            bool sawHistory = false;
            while (true)
            {
                string hist = Path.Combine(networkCapture.NetDir, "history_ntf.jsonl");
                if (File.Exists(hist) && new FileInfo(hist).Length > 0) sawHistory = true;
                if (await TrySaveNetworkHistoryAsync()) return true;

                if (!gameSeen)
                {
                    gamePids = NetworkCapture.GameProcessIds();
                    if (gamePids.Length > 0)
                    {
                        gameSeen = true;
                        if (gamePidsAtStartup.Length > 0 && gamePids.Intersect(gamePidsAtStartup).Any())
                        {
                            if (await TrySaveNetworkHistoryAsync()) return true;
                            ShowGameAlreadyRunningWarning();
                            return false;
                        }
                        NetworkStatus.Text = Lang.T("正在等待网络数据（请先打开游戏并登录）…");
                    }
                }

                if (DateTime.UtcNow >= deadline) break;
                await Task.Delay(600);
            }

            if (!gameSeen && !sawHistory)
            {
                NetworkStatus.Text = Lang.T("未检测到游戏启动，也未收到网络数据。请先打开本软件，再打开游戏并登录；如果游戏已经在运行，请完全退出游戏（包括启动器）后重试。");
                AppendLog(NetworkStatus.Text);
                return false;
            }
            NetworkStatus.Text = Lang.T("仍未获取到网络数据。请等待游戏完全加载完成后再点击「从网络获取」；如果仍然失败，请提交问题，并改用「OCR采集」模式。");
            AppendLog(NetworkStatus.Text);
            return false;
        }
        catch (Exception error)
        {
            AppendLog(error.Message);
            return false;
        }
        finally { networkAttempting = false; }
    }

    private void ShowGameAlreadyRunningWarning()
    {
        string warning = Lang.T("检测到游戏已在运行：网络获取无法接管已建立的连接。请完全退出游戏（包括游戏启动器），再打开本软件并进入游戏；游戏加载完成后再点「从网络获取」，或改用「OCR采集」。");
        NetworkStatus.Text = warning;
        AppendLog(warning);
        SystemSounds.Exclamation.Play();
    }

    private async Task<bool> TrySaveNetworkHistoryAsync()
    {
        if (networkCapture is null) return false;
        string hist = Path.Combine(networkCapture.NetDir, "history_ntf.jsonl");
        if (!File.Exists(hist) || new FileInfo(hist).Length == 0) return false;
        string path = await networkCapture.ImportAsync();
        bool complete = false;
        using (var doc = JsonDocument.Parse(File.ReadAllText(path)))
        {
            complete = doc.RootElement.TryGetProperty("complete", out var comp) && comp.ValueKind == JsonValueKind.True;
            if (!complete)
            {
                string? progress = NetworkProgressText(doc.RootElement);
                if (progress is not null) NetworkStatus.Text = progress;
            }
        }
        if (!complete) return false;
        HistorySnapshot snapshot = CaptureSettings.Read<HistorySnapshot>(path);
        // JP UID does not follow the CN (3<<32)+player_id formula; the running game's
        // session log contains the real roleUid. Fall back to the parsed UID if unavailable.
        string? gameUid = GameUidReader.TryReadUid();
        if (gameUid is not null && gameUid != snapshot.Uid)
            snapshot = snapshot with { Uid = gameUid };
        if (!History.ValidUid(snapshot.Uid) || snapshot.Pools.Count == 0) return false;
        string uid = snapshot.Uid!;
        int total = snapshot.Pools.Values.Sum(rows => rows.Length);
        SaveToAccount(snapshot, uid, snapshot.Pools.Keys);
        networkSaved = true;
        networkAutoComplete = true;
        string done = Lang.T("网络获取完成：{0} 个卡池、{1} 条记录，已保存到 UID {2}。", snapshot.Pools.Count, total, UidPrivacy.Display(uid));
        CaptureStatus.Text = done;
        NetworkStatus.Text = done;
        return true;
    }

    private async void GetFromNetwork(object sender, RoutedEventArgs e)
    {
        if (cancellation is not null || networkAttempting) return;
        bool ok = await TryCaptureFromNetworkAsync(20);
        if (!ok && cancellation is null) CaptureStatus.Text = NetworkStatus.Text;
    }

    private async void QuickCapture(object sender, RoutedEventArgs e)
    {
        if (cancellation is not null || networkAttempting) return;
        Navigate(CapturePage, CaptureNav);
        await TryCaptureFromNetworkAsync(20);
        if (cancellation is null && !networkAttempting) CaptureStatus.Text = NetworkStatus.Text;
    }

    private async Task RefreshNetworkProgressAsync()
    {
        if (networkProgressBusy || networkAttempting || networkSaved || networkAutoComplete || cancellation is not null) return;
        if (networkCapture is null || !networkCapture.IsRunning) return;
        string hist = Path.Combine(networkCapture.NetDir, "history_ntf.jsonl");
        if (!File.Exists(hist) || new FileInfo(hist).Length == 0) return;
        networkProgressBusy = true;
        try
        {
            string path = await networkCapture.ImportAsync(quiet: true);
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            bool complete = doc.RootElement.TryGetProperty("complete", out var comp) && comp.ValueKind == JsonValueKind.True;
            if (complete)
            {
                networkAutoComplete = true;
                int pools = doc.RootElement.GetProperty("pools").EnumerateObject().Count();
                int total = doc.RootElement.GetProperty("counts").EnumerateObject().Sum(x => x.Value.GetInt32());
                NetworkStatus.Text = Lang.T("网络获取已完成：{0} 个卡池、{1} 条记录。请点击「从网络获取」保存到账号。", pools, total);
                return;
            }
            string? progress = NetworkProgressText(doc.RootElement);
            if (progress is not null) NetworkStatus.Text = progress;
        }
        catch (Exception) { }
        finally { networkProgressBusy = false; }
    }

    private string? NetworkProgressText(JsonElement root)
    {
        if (!root.TryGetProperty("counts", out var counts) || !root.TryGetProperty("expected", out var expected)) return null;
        int totalGot = 0, totalExpected = 0;
        foreach (var (id, name) in GachaOrder)
        {
            if (counts.TryGetProperty(name, out var gotElement)) totalGot += gotElement.GetInt32();
            if (expected.TryGetProperty(id.ToString(), out var expectElement)) totalExpected += expectElement.GetInt32();
        }
        if (totalExpected <= 0) return null;
        int currentId = 0;
        if (root.TryGetProperty("current", out var cur) && cur.ValueKind == JsonValueKind.Number) currentId = cur.GetInt32();
        string currentName = ""; int currentGot = 0, currentExpected = 0;
        foreach (var (id, name) in GachaOrder)
        {
            if (id != currentId) continue;
            currentName = name;
            if (counts.TryGetProperty(name, out var cg)) currentGot = cg.GetInt32();
            if (expected.TryGetProperty(id.ToString(), out var ce)) currentExpected = ce.GetInt32();
            break;
        }
        if (currentName == "")
        {
            foreach (var (id, name) in GachaOrder)
            {
                int got = counts.TryGetProperty(name, out var cg) ? cg.GetInt32() : 0;
                int exp = expected.TryGetProperty(id.ToString(), out var ce) ? ce.GetInt32() : 0;
                if (got < exp) { currentName = name; currentGot = got; currentExpected = exp; break; }
            }
        }
        if (currentName == "") return null;
        int percent = (int)Math.Round(100.0 * totalGot / totalExpected);
        return Lang.T("正在获取，进度：{0} - {1}/{2}，总进度 {3}%", currentName, currentGot, currentExpected, percent);
    }

    private async Task StartNetworkCaptureAsync()
    {
        if (networkCapture is { IsRunning: true }) return;
        if (!gamePidsCaptured) { gamePidsAtStartup = NetworkCapture.GameProcessIds(); gamePidsCaptured = true; }
        try
        {
            if (networkCapture is null)
            {
                networkCapture = new NetworkCapture(stateDirectory, Path.Combine(appDirectory, "collector"),
                    line => Dispatcher.BeginInvoke(() => AppendLog(line)));
                networkCapture.ResetState();
            }
            await networkCapture.EnsureStartedAsync(selectedPython);
            if (networkCapture.IsRunning)
            {
                if (gamePidsAtStartup.Length > 0 && NetworkCapture.IsGameRunning())
                {
                    string warning = Lang.T("检测到游戏已在运行：网络获取无法接管已建立的连接。请完全退出游戏（包括游戏启动器），再打开本软件并进入游戏；游戏加载完成后再点「从网络获取」，或改用「OCR采集」。");
                    NetworkStatus.Text = warning;
                    AppendLog(warning);
                    SystemSounds.Exclamation.Play();
                }
                else NetworkStatus.Text = Lang.T("网络获取已加载就绪，等待游戏启动…（请先打开游戏并登录）");
            }
            else
                NetworkStatus.Text = Lang.T("网络获取启动失败：{0}", "process exited");
        }
        catch (Exception error)
        {
            NetworkStatus.Text = Lang.T("网络获取启动失败：{0}", error.Message);
            AppendLog(Lang.T("网络获取启动失败：{0}", error.Message));
        }
    }

    private void InitializeCaptureProfile()
    {
        try
        {
            defaultProfile = CaptureSettings.Read<CaptureProfile>(Path.Combine(appDirectory, "collector", "data", "capture-defaults.json"));
            captureProfile = defaultProfile;
            var savedPools = LoadCapturePoolSelection();
            foreach (string pool in defaultProfile.Pools.Keys)
            {
                var check = new CheckBox
                {
                    Tag = pool, Content = Lang.T(pool), IsChecked = savedPools.Contains(pool),
                    Margin = new Thickness(0, 2, 15, 3)
                };
                check.Click += (_, _) => SaveCapturePoolSelection();
                PoolChecks.Children.Add(check);
            }
            if (File.Exists(profilePath))
            {
                var saved = CaptureSettings.Read<CaptureProfile>(profilePath);
                captureProfile = new CaptureProfile(
                    new(defaultProfile.Delays.Concat(saved.Delays).GroupBy(pair => pair.Key).ToDictionary(group => group.Key, group => group.Last().Value)),
                    new(defaultProfile.Points.Concat(saved.Points).GroupBy(pair => pair.Key).ToDictionary(group => group.Key, group => group.Last().Value)),
                    new(defaultProfile.Pools.Concat(saved.Pools).GroupBy(pair => pair.Key).ToDictionary(group => group.Key, group => group.Last().Value)),
                    saved.KeepOcrLoaded, saved.KeepOcrLoaded && (saved.PreloadOcrOnStartup ?? defaultProfile.PreloadOcrOnStartup) == true);
            }
        }
        catch (Exception error)
        {
            CaptureStatus.Text = Lang.T("读取采集设置失败");
            AppendLog(error.Message);
        }
    }

    private void ApplyHistory(HistorySnapshot snapshot)
    {
        currentSnapshot = snapshot;
        PoolView[] pools = history!.MakeViews(snapshot);
        int total = pools.Sum(pool => pool.Draws.Length);
        int gold = pools.Sum(pool => pool.GoldCount);
        double expected = pools.Sum(pool => pool.ExpectedGold);
        TotalValue.Text = total.ToString("N0");
        GoldValue.Text = gold.ToString("N0");
        AverageValue.Text = History.Average(pools.Sum(pool => pool.CompletedPulls), gold);
        ValueTotal.Text = ((long)total * 160).ToString("N0");
        LuckValue.Text = History.Luck(total, gold, expected);
        LuckValue.ToolTip = Lang.T("按卡池综合五星概率估算期望 {0:F1} 金，实际获得 {1} 金。欧皇降世为实际达到期望的 145% 或以上。", expected, gold);
        PoolScope[] scopes = [new(Lang.T("全部卡池"), pools), .. pools.Select(pool => new PoolScope(pool.Name, [pool]))];
        SetPoolScopes(PoolFilter, scopes);
        RefreshCollection(pools);
        BuildAnalysisFilters(scopes);
        SourceStatus.Text = total > 0 ? Lang.T("已加载") : Lang.T("暂无记录");
        SourceTitle.Text = previewName ?? (snapshot.Uid is string uid ? Lang.T("本地账号 UID {0}", UidPrivacy.Display(uid)) : total > 0 ? Lang.T("本地历史记录") : Lang.T("导入 JSON 或开始采集"));
        string date = snapshot.CapturedAt == default ? Lang.T("本地 JSON 数据") : $"{snapshot.CapturedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}";
        SourceDetails.Text = Lang.T("{0} · 已获取 {1} 个卡池", date, pools.Length);
    }

    private static void SetPoolScopes(ComboBox filter, PoolScope[] scopes)
    {
        string? selected = (filter.SelectedItem as PoolScope)?.Name;
        filter.ItemsSource = scopes;
        filter.SelectedItem = scopes.FirstOrDefault(scope => scope.Name == selected) ?? scopes[0];
    }

    private void RefreshCollection(PoolView[] pools)
    {
        int gold = pools.Sum(pool => pool.GoldCount);
        int limited = pools.Where(pool => pool.Type.EndsWith("_limited", StringComparison.Ordinal)).Sum(pool => pool.GoldCount);
        CollectionSummary.Text = gold == 0 ? Lang.T("暂无五星") : Lang.T("共 {0} 金 · 限定池 {1} 金 · 其他池 {2} 金", gold, limited, gold - limited);
        CollectionList.ItemsSource = history!.Collection(pools);
    }

    private void BuildAnalysisFilters(PoolScope[] scopes)
    {
        PoolAnalysisFilterBar.Children.Clear();
        foreach (PoolScope scope in scopes)
        {
            var button = new Button
            {
                Content = scope.DisplayName,
                Tag = scope,
                Style = (Style)Application.Current.Resources["PoolFilterButton"]
            };
            button.Click += (_, _) => SelectAnalysisScope(scope);
            PoolAnalysisFilterBar.Children.Add(button);
        }
        SelectAnalysisScope(scopes[0]);
    }

    private void SelectAnalysisScope(PoolScope scope)
    {
        PoolList.ItemsSource = scope.Pools;
        foreach (Button button in PoolAnalysisFilterBar.Children)
        {
            bool active = ReferenceEquals(button.Tag, scope);
            if (active)
            {
                button.Background = selectedBackground;
                button.Foreground = FilterSelectedForeground;
                button.BorderBrush = FilterSelectedBorder;
                button.FontWeight = FontWeights.SemiBold;
            }
            else
            {
                button.ClearValue(Control.BackgroundProperty);
                button.ClearValue(Control.ForegroundProperty);
                button.ClearValue(Control.BorderBrushProperty);
                button.ClearValue(Control.FontWeightProperty);
            }
        }
    }

    private void ShowArtwork(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is not CollectionItem { ArtPath: string path } item) return;
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri(path);
        image.DecodePixelHeight = 950;
        image.EndInit();
        var preview = new Window
        {
            Owner = this, Title = Lang.T("{0} · 立绘", Lang.Item(item.Name)), Width = 680, Height = 720,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Theme.WindowBackground,
            Content = new Image { Source = image, Stretch = Stretch.Uniform, Margin = new Thickness(12) },
        };
        preview.SourceInitialized += (_, _) => Theme.ApplyTitleBar(preview);
        preview.ShowDialog();
    }

    private void ShowOverview(object sender, RoutedEventArgs e) => Navigate(OverviewPage, OverviewNav);
    private void ShowCapture(object sender, RoutedEventArgs e) => Navigate(CapturePage, CaptureNav);
    private void ShowRecords(object sender, RoutedEventArgs e) => Navigate(RecordsPage, RecordsNav);
    private void ShowUiSettings(object sender, RoutedEventArgs e) => Navigate(UiSettingsPage, UiSettingsNav);

    private void ShowPoolRecords(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is PoolView pool)
            PoolFilter.SelectedItem = PoolFilter.Items.Cast<PoolScope>().First(scope => scope.Name == pool.Name);
        OpenRecordPage();
    }

    private void ShowCollectionRecords(object sender, RoutedEventArgs e)
    {
        if (PoolFilter.Items.Count > 0) PoolFilter.SelectedIndex = 0;
        OpenRecordPage();
    }

    private void OpenRecordPage()
    {
        StarFilter.SelectedIndex = 0;
        NameFilter.Clear();
        Navigate(RecordsPage, RecordsNav);
    }

    private void Navigate(UIElement page, Button item)
    {
        foreach (UIElement candidate in new UIElement[] { OverviewPage, CapturePage, RecordsPage, UiSettingsPage })
            candidate.Visibility = candidate == page ? Visibility.Visible : Visibility.Collapsed;
        foreach (Button button in new[] { OverviewNav, CaptureNav, RecordsNav, UiSettingsNav })
            button.Background = button == item ? selectedBackground : Brushes.Transparent;
    }

    /// <summary>Re-applies brushes that are set in code (selected navigation/filter buttons) after a theme
    /// or debug background change. XAML colors update themselves through DynamicResource.</summary>
    internal void ApplyThemeBrushes()
    {
        foreach (Button button in PoolAnalysisFilterBar.Children)
        {
            if (button.FontWeight != FontWeights.SemiBold) continue;
            button.Background = selectedBackground;
            button.Foreground = FilterSelectedForeground;
            button.BorderBrush = FilterSelectedBorder;
        }
        foreach (Button button in new[] { OverviewNav, CaptureNav, RecordsNav, UiSettingsNav })
        {
            UIElement page = button == OverviewNav ? OverviewPage
                : button == CaptureNav ? CapturePage
                : button == RecordsNav ? RecordsPage
                : UiSettingsPage;
            button.Background = page.Visibility == Visibility.Visible ? selectedBackground : Brushes.Transparent;
        }
        WindowBackgrounds.Apply(this);
        Theme.ApplyTitleBar(this);
        RefreshUiSettingsPage();
    }

    private void InitializeUiSettings()
    {
        BuildArtworkBackgrounds();
        RefreshUiSettingsPage();
    }

    internal void ReloadUiSettingsText()
    {
        BuildArtworkBackgrounds();
        RefreshUiSettingsPage();
    }

    private void RefreshUiSettingsPage()
    {
        uiSettingsSyncing = true;
        try
        {
            LightThemeOption.IsChecked = !Theme.IsDark;
            DarkThemeOption.IsChecked = Theme.IsDark;
            double opacity = Math.Clamp(WindowBackgrounds.Settings.Opacity, 0.0, 1.0);
            BackgroundOpacity.Value = Math.Round(opacity * 100);
            BackgroundOpacityValue.Text = Lang.T("背景不透明度：{0}%", (int)Math.Round(opacity * 100));
            WindowBackgroundSettings settings = WindowBackgrounds.Settings;
            string provider = settings.Provider ?? "theme";
            string? path = WindowBackgrounds.ResolvePath(settings.Path);
            string? activeArtwork = null;
            if (path is not null && provider.Equals("image", StringComparison.OrdinalIgnoreCase))
                BackgroundStatus.Text = Lang.T("当前背景：图片 · {0}", Path.GetFileName(path));
            else if (path is not null && provider.Equals("art", StringComparison.OrdinalIgnoreCase))
            {
                activeArtwork = path;
                BackgroundStatus.Text = Lang.T("当前背景：立绘 · {0}", Lang.Item(Path.GetFileNameWithoutExtension(path)));
            }
            else
                BackgroundStatus.Text = Lang.T("未设置（使用主题背景）");
            foreach (var entry in artBackgroundButtons)
            {
                bool active = activeArtwork is not null && string.Equals(entry.Key, activeArtwork, StringComparison.OrdinalIgnoreCase);
                entry.Value.Background = active ? Theme.SelectedBackground : Theme.Card;
                entry.Value.BorderBrush = active ? Theme.SelectedBorder : Theme.CardBorder;
                entry.Value.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }
        finally { uiSettingsSyncing = false; }
    }

    private void LightThemeChecked(object sender, RoutedEventArgs e)
    {
        if (uiSettingsSyncing) return;
        Theme.Save("light");
        ApplyThemeBrushes();
    }

    private void DarkThemeChecked(object sender, RoutedEventArgs e)
    {
        if (uiSettingsSyncing) return;
        Theme.Save("dark");
        ApplyThemeBrushes();
    }

    private void BackgroundOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (uiSettingsSyncing || BackgroundOpacityValue is null) return;
        int percent = (int)Math.Round(e.NewValue);
        WindowBackgrounds.SetOpacity(percent / 100.0);
        BackgroundOpacityValue.Text = Lang.T("背景不透明度：{0}%", percent);
        ApplyThemeBrushes();
    }

    private void ChooseBackgroundImage(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog
        {
            Title = Lang.T("选择界面背景图片"),
            Filter = Lang.T("图片文件|*.png;*.jpg;*.jpeg;*.bmp;*.webp")
        };
        if (picker.ShowDialog(this) != true) return;
        WindowBackgrounds.SetCustomImage(picker.FileName);
        ApplyThemeBrushes();
    }

    private void ResetBackground(object sender, RoutedEventArgs e)
    {
        WindowBackgrounds.Clear();
        ApplyThemeBrushes();
    }

    private void BuildArtworkBackgrounds()
    {
        artBackgroundButtons.Clear();
        ArtBackgroundList.Children.Clear();
        string directory = Path.Combine(appDirectory, "resources", "art");
        string[] extensions = [".png", ".jpg", ".jpeg", ".webp", ".bmp"];
        FileInfo[] files = Directory.Exists(directory)
            ? new DirectoryInfo(directory).GetFiles()
                .Where(file => extensions.Contains(file.Extension, StringComparer.OrdinalIgnoreCase))
                .OrderBy(file => Lang.Item(Path.GetFileNameWithoutExtension(file.Name)), StringComparer.CurrentCulture)
                .ToArray()
            : [];
        var displayNames = files.ToDictionary(file => file.FullName,
            file => Lang.Item(Path.GetFileNameWithoutExtension(file.Name)), StringComparer.OrdinalIgnoreCase);
        var ambiguous = displayNames.Values.GroupBy(name => name, StringComparer.CurrentCultureIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        foreach (FileInfo file in files)
        {
            ImageSource? thumbnail = LoadBackgroundThumbnail(file.FullName);
            if (thumbnail is null) continue;
            string display = displayNames[file.FullName];
            if (ambiguous.Contains(display)) display += $" ({file.Extension.TrimStart('.').ToUpperInvariant()})";
            var content = new StackPanel { Width = 96 };
            content.Children.Add(new Image { Source = thumbnail, Width = 96, Height = 82, Stretch = Stretch.UniformToFill });
            content.Children.Add(new TextBlock { Text = display, FontSize = 11, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0) });
            var button = new Button
            {
                Content = content,
                Tag = file.FullName,
                Style = Application.Current.Resources["ArtBackgroundButton"] as Style,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(6),
                Margin = new Thickness(0, 0, 8, 8)
            };
            System.Windows.Automation.AutomationProperties.SetName(button, Lang.T("立绘背景") + " " + display);
            button.Click += SelectArtworkBackground;
            ArtBackgroundList.Children.Add(button);
            artBackgroundButtons[file.FullName] = button;
        }
        if (artBackgroundButtons.Count == 0)
            ArtBackgroundList.Children.Add(new TextBlock { Text = Lang.T("未找到立绘文件。"), Margin = new Thickness(0, 6, 0, 0), Foreground = Theme.Muted });
    }

    private static ImageSource? LoadBackgroundThumbnail(string path)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 160;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception error) when (error is IOException or NotSupportedException or UriFormatException or UnauthorizedAccessException) { return null; }
    }

    private void SelectArtworkBackground(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is not string path) return;
        WindowBackgrounds.SetArtwork(path);
        ApplyThemeBrushes();
    }

    private void FilterRecords(object sender, RoutedEventArgs e)
    {
        if (RecordTable is null || PoolFilter?.SelectedItem is not PoolScope scope) return;
        string? star = (StarFilter.SelectedItem as ComboBoxItem)?.Tag as string;
        string search = NameFilter.Text.Trim();
        var rows = scope.Pools.SelectMany(pool => pool.Draws.Select((draw, index) => (pool.Name, Draw: draw, Index: index + 1)))
            .Where(row => (star is null || (row.Draw.Star?.ToString() ?? "?") == star) &&
                (row.Draw.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || Lang.Item(row.Draw.Name).Contains(search, StringComparison.OrdinalIgnoreCase)))
            .Select(row => new RecordRow(row.Name, row.Index, row.Draw.Name, row.Draw.Star))
            .ToArray();
        RecordTable.ItemsSource = rows;
        MatchingCount.Text = Lang.T("{0} 条记录", rows.Length);
    }

    private void SelectAllCapturePools(object sender, RoutedEventArgs e) => SetCapturePoolChecks(true);
    private void ClearCapturePools(object sender, RoutedEventArgs e) => SetCapturePoolChecks(false);

    private void SetCapturePoolChecks(bool selected)
    {
        foreach (CheckBox check in PoolChecks.Children) check.IsChecked = selected;
        SaveCapturePoolSelection();
    }

    private HashSet<string> LoadCapturePoolSelection()
    {
        try
        {
            if (File.Exists(selectedPoolsPath))
                return CaptureSettings.Read<string[]>(selectedPoolsPath).ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception error) when (error is IOException or InvalidDataException
            or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            AppendLog(Lang.T("读取采集设置失败") + " " + error.Message);
        }
        return new HashSet<string>(StringComparer.Ordinal);
    }

    private string[] SelectedCapturePools() => PoolChecks.Children.Cast<CheckBox>()
        .Where(check => check.IsChecked == true).Select(check => (string)check.Tag).ToArray();

    private void SaveCapturePoolSelection()
    {
        try
        {
            CaptureSettings.Write(selectedPoolsPath, SelectedCapturePools());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            CaptureStatus.Text = Lang.T("采集参数保存失败。");
            AppendLog(error.Message);
        }
    }

    private void EditCaptureProfile(object sender, RoutedEventArgs e)
    {
        if (captureProfile is null || defaultProfile is null) return;
        var editor = new DeveloperWindow(sender as Window ?? this, captureProfile, defaultProfile, Path.Combine(stateDirectory, "positions.json"));
        if (editor.ShowDialog() != true || editor.Result is null) return;
        try
        {
            CaptureSettings.Write(profilePath, editor.Result);
            captureProfile = editor.Result;
            if (!captureProfile.KeepOcrLoaded) ReleaseOcrSession();
            else StartOcrWarmup();
            CaptureStatus.Text = Lang.T("已保存采集参数。");
        }
        catch (Exception error)
        {
            CaptureStatus.Text = Lang.T("采集参数保存失败。");
            AppendLog(error.Message);
        }
    }

    private void SelectPython(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = Lang.T("选择原采集环境的 Python"), Filter = Lang.T("Python (python.exe)|python.exe|可执行文件 (*.exe)|*.exe") };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            Directory.CreateDirectory(stateDirectory);
            File.WriteAllText(pythonSetting, picker.FileName);
            if (selectedPython != picker.FileName) ReleaseOcrSession();
            selectedPython = picker.FileName;
            PythonLabel.Text = selectedPython;
            StartOcrWarmup();
        }
        catch (Exception error)
        {
            CaptureStatus.Text = Lang.T("保存 Python 路径失败");
            AppendLog(error.Message);
        }
    }

    private async void StartCapture(object sender, RoutedEventArgs e)
    {
        if (AppMode.NetworkOnly) { CaptureStatus.Text = Lang.T("极简版仅支持从网络获取。"); return; }
        if (cancellation is not null) return;
        Navigate(CapturePage, CaptureNav);
        string[] selectedPools = SelectedCapturePools();
        if (captureProfile is null || selectedPools.Length == 0)
        {
            CaptureStatus.Text = captureProfile is null ? Lang.T("采集设置未加载。") : Lang.T("请至少勾选一个卡池。");
            return;
        }
        var request = new CaptureRequest(captureProfile, selectedPools);
        string fallbackUid = ManualUid.Text.Trim();
        using var stop = new CancellationTokenSource();
        cancellation = stop;
        SetRunning(true);
        CaptureLog.Clear();
        CaptureStatus.Text = Lang.T("正在检测 Python 采集环境…");
        try
        {
            Directory.CreateDirectory(stateDirectory);
            using var captureLock = new FileStream(Path.Combine(stateDirectory, "capture.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            history ??= new History(appDirectory, stateDirectory);
            string collector = Path.Combine(appDirectory, "collector");
            if (warmupTask is not null) await warmupTask.WaitAsync(stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            if (ocrSession is { IsRunning: false }) ReleaseOcrSession();
            PythonCommand python = ocrSession?.Python ?? await CaptureProcess.FindPython(selectedPython, collector, stop.Token);
            PythonLabel.Text = python.Executable;
            string runDirectory = Path.Combine(stateDirectory, "runs", $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(runDirectory);
            CleanupOldRuns(runDirectory);
            CaptureSettings.Write(Path.Combine(runDirectory, "request.json"), request);
            AppendLog(Lang.T("本次采集卡池") + "  " + string.Join(", ", selectedPools.Select(s => Lang.T(s))));
            AppendLog(Lang.T("本次采集目录  {0}", runDirectory));
            CaptureStatus.Text = Lang.T("正在启动采集，请将游戏窗口置于前台。");
            void Output(string line) => Dispatcher.BeginInvoke(() => ReportCollectorLine(line));
            int code;
            if (request.Profile.KeepOcrLoaded)
            {
                if (ocrSession is not null) AppendLog(Lang.T("复用常驻 OCR 进程。"));
                ocrSession ??= new OcrCaptureSession(python, collector, runDirectory, Output);
                code = await ocrSession.Collect(runDirectory, Output, stop.Token);
            }
            else
            {
                code = await CaptureProcess.Collect(python, collector, runDirectory, Output, stop.Token);
            }
            if (code == 2)
            {
                CaptureStatus.Text = Lang.T("采集已停止，已有记录已保留。");
                return;
            }
            if (code != 0) throw new InvalidOperationException(Lang.T("采集结束，退出代码 {0}。请查看下方日志。", code));
            stop.Token.ThrowIfCancellationRequested();
            var (snapshot, result) = history.ReadCapture(runDirectory, selectedPools);
            string skipped = Lang.T("空池 {0} 个，识别失败 {1} 个。", result.Empty.Length, result.Failed.Length);
            if (result.Completed.Length == 0)
            {
                CaptureStatus.Text = Lang.T("本次没有可更新的记录。{0}已有记录已保留。", skipped);
                return;
            }
            string uidFile = Path.Combine(runDirectory, "uid.txt");
            string? uid = File.Exists(uidFile) ? File.ReadAllText(uidFile).Trim() : null;
            if (!History.ValidUid(uid))
                uid = History.ValidUid(fallbackUid) ? fallbackUid : PromptUid(Lang.T("未识别到 UID，请输入本次采集的账号 UID。"), fallbackUid);
            if (uid is null)
            {
                previewName = Lang.T("本次采集 · 待保存到账号");
                ApplyHistory(snapshot);
                RefreshAccounts(null, preview: true);
                CaptureStatus.Text = Lang.T("采集完成。{0}可用「保存到本地记录」补填 UID。", skipped);
                return;
            }
            SaveToAccount(snapshot, uid, result.Completed);
            CaptureStatus.Text = Lang.T("已保存至 UID {0}，更新 {1} 个卡池、{2} 条记录。{3}", UidPrivacy.Display(uid), result.Completed.Length, snapshot.Pools.Values.Sum(rows => rows.Length), skipped);
        }
        catch (OperationCanceledException)
        {
            CaptureStatus.Text = Lang.T("采集已停止。");
        }
        catch (Exception error)
        {
            CaptureStatus.Text = Lang.T("采集未完成。");
            AppendLog(error.Message);
        }
        finally
        {
            cancellation = null;
            SetRunning(false);
            if (closeWhenDone) Close();
        }
    }

    private void ReportCollectorLine(string line)
    {
        AppendLog(line);
        if (cancellation is null || cancellation.IsCancellationRequested) return;
        if (line.Contains("请在游戏里按 F3", StringComparison.Ordinal))
        {
            CaptureStatus.Text = Lang.T("等待游戏中的 F3（限时 120 秒），OCR 在后台准备。");
            SystemSounds.Asterisk.Play();
        }
        else if (line.Contains("F3 已暂停采集", StringComparison.Ordinal))
            CaptureStatus.Text = Lang.T("采集已暂停。在游戏中按 F3 继续，F4 停止。");
        else if (line.Contains("正在判断游戏页面", StringComparison.Ordinal))
            CaptureStatus.Text = Lang.T("正在判断游戏页面，F4 可停止。");
        else if (line.Contains("等待可采集页面", StringComparison.Ordinal))
            CaptureStatus.Text = Lang.T("等待可采集页面，请在游戏中打开观测或历史记录。");
        else if (line.Contains("开始自动流程", StringComparison.Ordinal) || line.Contains("F3 已继续采集", StringComparison.Ordinal)
                 || line.Contains("采集快捷键", StringComparison.Ordinal))
            CaptureStatus.Text = Lang.T("正在采集，F3 暂停，F4 停止。");
        else if (line.Contains("名称截图完成，等待剩余卡池整理", StringComparison.Ordinal))
            CaptureStatus.Text = Lang.T("截图已完成，正在等待剩余卡池整理。");
        else if (line.Contains("[阶段", StringComparison.Ordinal))
            CaptureStatus.Text = Lang.T(line[line.IndexOf("[阶段", StringComparison.Ordinal)..]);
    }

    private void AppendLog(string line)
    {
        CaptureLog.AppendText(UidPrivacy.MaskText(line, currentSnapshot?.Uid) + Environment.NewLine);
        CaptureLog.ScrollToEnd();
    }

    private void CleanupOldRuns(string? keepDirectory = null)
    {
        try
        {
            string runs = Path.Combine(stateDirectory, "runs");
            if (!Directory.Exists(runs)) return;
            string? keepFull = keepDirectory is null ? null : Path.GetFullPath(keepDirectory);
            DirectoryInfo[] directories = new DirectoryInfo(runs).GetDirectories()
                .OrderByDescending(directory => directory.LastWriteTimeUtc).ToArray();
            for (int i = 0; i < directories.Length; i++)
            {
                if (keepFull is not null)
                {
                    if (string.Equals(directories[i].FullName, keepFull, StringComparison.OrdinalIgnoreCase)) continue;
                }
                else if (i == 0) continue;
                try { directories[i].Delete(recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (Exception) { }
    }

    private void SetRunning(bool running)
    {
        StartButton.IsEnabled = !running;
        QuickStart.IsEnabled = !running;
        NetworkButton.IsEnabled = !running;
        SettingsButton.IsEnabled = !running;
        PoolChecks.IsEnabled = !running;
        SelectAllPoolsButton.IsEnabled = !running;
        ClearPoolsButton.IsEnabled = !running;
        ImportButton.IsEnabled = !running;
        SaveAccountButton.IsEnabled = !running;
        AccountPicker.IsEnabled = !running;
        ManualUid.IsEnabled = !running;
        CancelButton.IsEnabled = running;
        CaptureProgress.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CancelCapture(object sender, RoutedEventArgs e)
    {
        CaptureStatus.Text = Lang.T("正在停止采集…");
        CancelButton.IsEnabled = false;
        cancellation?.Cancel();
    }

    private void WindowClosing(object? sender, CancelEventArgs e)
    {
        networkProgressTimer?.Stop();
        networkCapture?.Stop();
        if (UpdateManager.Phase == UpdatePhase.Applying)
        {
            UpdateManager.CancelForExit();
            ReleaseOcrSession();
            return;
        }
        UpdateManager.CancelForExit();
        if (cancellation is null)
        {
            ReleaseOcrSession();
            return;
        }
        e.Cancel = true;
        closeWhenDone = true;
        cancellation.Cancel();
        ocrSession?.Stop();
    }

    private void ReleaseOcrSession()
    {
        warmupStop?.Cancel();
        warmupStop?.Dispose();
        warmupStop = null;
        warmupTask = null;
        ocrSession?.Dispose();
        ocrSession = null;
    }
}
