using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace StoneshardCompanion;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromMilliseconds(75) };
    private readonly SpeedIntent intent = new();
    public UserPreferences Preferences { get; } = UserPreferences.Load();
    public int PreferredSpeed => intent.Multiplier;
    public string Status { get; private set; } = "等待游戏启动";
    public bool IsGameConnected { get; private set; }
    public ConnectionIssueKind ConnectionIssue { get; private set; } = ConnectionIssueKind.None;
    public string ConnectionHeadline { get; private set; } = "等待游戏启动";
    public string ConnectionDetail { get; private set; } = "游戏未连接 · 存档自动备份与历史管理无需连接游戏即可独立使用。";
    public string ConnectionActionHint { get; private set; } = "";
    public bool CanRelaunchElevated => ConnectionIssue == ConnectionIssueKind.ElevationRequired && !GameSession.IsCurrentProcessElevated();
    public double? MinutesSinceLastSave { get; private set; }

    private readonly HudWindow hud;
    private readonly StatsWindow stats;
    private readonly CombatPreviewWindow combatPreview = new();
    private CombatTelemetry latestCombat = new();
    private CombatInspectorWindow? combatInspector;
    private FodderWindow? fodderWindow;
    private BuildEditorWindow? buildEditorWindow;
    private EnchantWindow? enchantWindow;
    public CharacterTelemetry CharacterData { get; private set; } = new();
    private readonly SupplyPolicy supply = new();
    public SaveManagerService Saves { get; private set; } = null!;
    private readonly SaveAutoProtector autoProtector;
    public string SaveStatus { get; private set; } = "备份保存已落盘的进度";
    public bool ExitRequested { get; private set; }
    public AppUpdater Updater { get; }
    public bool CanInstallUpdate
    {
        get
        {
            if (closing || busy || Saves.Busy) return false;
            var games = Process.GetProcessesByName("StoneShard");
            bool idle = games.Length == 0;
            foreach (var game in games) game.Dispose();
            return idle;
        }
    }
    public void RefreshUpdateStatus() => settings?.RefreshUpdate(Updater.Status);
    public string SupplyStatus => supply.Status;
    private SaveWindow? savesWindow;
    private readonly Forms.NotifyIcon tray;
    private EngineBridge? bridge;
    private GameSession? session;
    private SettingsWindow? settings;
    private JourneyChecklistWindow? journeyChecklist;
    private nint hwnd;
    private bool liveSaving;
    private bool busy, closing, closed, folded, polling, keysRegistered, resetPending, walkStarting;
    private long nextDiscovery, nextConnect, nextSaveAgeRefresh, lastAutoLiveSaveAttempt;
    private int connectFailures;
    private string? automationSynced;
    private long automationSyncedAt;
    private string? unsupportedSession;
    private ulong lastScene, lastWindow;
    private uint lastObservedWalkState;
    private string? autoBackupToast;
    private long autoBackupToastUntil;
    private bool autoBackupToastWarning;
    private readonly Dictionary<int, (uint Key, Action Action)> shortcuts = [];

    public MainWindow()
    {
        Saves = App.UiTestMode
            ? new(saveRoot: Path.Combine(UserPreferences.Folder, "StoneShard"), backupRoot: Path.Combine(UserPreferences.Folder, "Backups"))
            : new(backupRoot: Preferences.BackupFolder);
        autoProtector = new SaveAutoProtector(
            () => Saves,
            () => Preferences.AutoBackupEnabled && !App.UiTestMode,
            () => Preferences.AutoBackupKeepCount,
            OnAutoProtectEvent,
            UserPreferences.Log);

        InitializeComponent();
        hud = new(this);
        stats = new(this);
        Updater = new(this);
        tray = new Forms.NotifyIcon { Text = "晶石助手 · 行旅辅助", Icon = System.Drawing.SystemIcons.Application, Visible = true };
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("设置与快捷键", null, (_, _) => Dispatcher.Invoke(OpenSettings));
        menu.Items.Add("定向附魔台", null, (_, _) => Dispatcher.Invoke(OpenEnchant));
        menu.Items.Add("马车饲料", null, (_, _) => Dispatcher.Invoke(OpenFodder));
        menu.Items.Add("一键备份存档", null, (_, _) => Dispatcher.Invoke(() => Backup(false)));
        menu.Items.Add("立即存档 · Ctrl+Alt+F5", null, (_, _) => Dispatcher.Invoke(SaveNow));
        menu.Items.Add("出发清单", null, (_, _) => Dispatcher.Invoke(OpenJourneyChecklist));
        menu.Items.Add("存档管理", null, (_, _) => Dispatcher.Invoke(OpenSaves));
        menu.Items.Add("显示 / 隐藏增强栏", null, (_, _) => Dispatcher.Invoke(ToggleFold));
        menu.Items.Add("停止并恢复正常", null, (_, _) => Dispatcher.Invoke(Reset));
        menu.Items.Add("退出助手", null, (_, _) => Dispatcher.Invoke(RequestExit));
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => Dispatcher.Invoke(OpenSettings);
        SourceInitialized += InitializeNative;
        Closing += OnClosing;
        poll.Tick += async (_, _) => await PollAsync();
        Loaded += async (_, _) =>
        {
            Hide();
            ApplyStartupPreflightNotice();
            if (!App.UiTestMode && Preferences.AutoBackupEnabled)
                autoProtector.StartWatching();
            RefreshSaveAgeAsync();
            OpenSettings();
            RefreshHud(null);
            poll.Start();
            Updater.Start();
            await PollAsync();
        };
    }

    private void ApplyStartupPreflightNotice()
    {
        var issue = EntryPoint.StartupPreflight;
        if (issue is null) return;
        SetConnectionState(false, issue.Kind, issue.Title, issue.Message,
            issue.Kind == ConnectionIssueKind.RunningFromTempArchive
                ? "请先右键压缩包“全部解压缩”到本地文件夹后运行 Start.cmd；存档管理仍可继续使用。"
                : "请检查是否已完整解压或被安全软件隔离了 StoneshardBridge.dll；存档管理仍可继续使用。");
        tray.BalloonTipTitle = "晶石助手 · " + issue.Title;
        tray.BalloonTipText = issue.Message.Length > 220 ? issue.Message[..220] + "…" : issue.Message;
        tray.ShowBalloonTip(5000);
    }

    public (string Message, bool IsWarning)? GetActiveAutoBackupToast() =>
        autoBackupToast is not null && Environment.TickCount64 < autoBackupToastUntil
            ? (autoBackupToast, autoBackupToastWarning)
            : null;

    private void SetAutoBackupToast(string message, bool isWarning = false, int durationMs = 6500)
    {
        autoBackupToast = message;
        autoBackupToastWarning = isWarning;
        autoBackupToastUntil = Environment.TickCount64 + durationMs;
    }

    private void OnAutoProtectEvent(AutoProtectEvent ev)
    {
        if (closing) return;
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (closing) return;
            if (ev.Kind == "backup-created")
            {
                SetAutoBackupToast(ev.Message, isWarning: false);
                RefreshSaveAgeAsync();
                RefreshSaveWindow(true);
            }
            else if (ev.Kind == "backup-failed")
            {
                SetAutoBackupToast(ev.Message, isWarning: true);
            }
        });
    }

    public void OnAutoBackupPreferenceChanged()
    {
        if (App.UiTestMode || closing) return;
        if (Preferences.AutoBackupEnabled)
            autoProtector.StartWatching();
        else
            autoProtector.StopWatching();
    }

    private void RefreshSaveAgeAsync()
    {
        if (App.UiTestMode || closing) return;
        _ = Task.Run(() => autoProtector.GetMinutesSinceLastSave()).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully && !closing)
                _ = Dispatcher.BeginInvoke(() => MinutesSinceLastSave = t.Result);
        }, TaskScheduler.Default);
    }

    private async Task HandleGameExitedAsync()
    {
        if (closing || App.UiTestMode) return;
        try
        {
            var candidate = await autoProtector.OnGameSessionExitedAsync();
            if (candidate is null || closing) return;
            _ = Dispatcher.BeginInvoke(() =>
            {
                if (closing) return;
                tray.BalloonTipTitle = "晶石助手 · 检测到异常退出或退出档丢失";
                tray.BalloonTipText = candidate.Reason;
                tray.ShowBalloonTip(6000);
                OpenSaves();
                savesWindow?.ShowCrashRecovery(candidate);
            });
        }
        catch (Exception e)
        {
            UserPreferences.Log("game-exit-recovery-check-failed " + e.Message);
        }
    }

    public void RelaunchAsAdministrator()
    {
        if (closing) return;
        if (GameSession.TryRelaunchElevated())
        {
            UserPreferences.Log("relaunch-elevated-started");
            RequestExit();
        }
        else
        {
            ShowError("未能以管理员身份重启助手（可能已取消权限授权提示）。");
        }
    }

    public string BuildDiagnosticReport()
    {
        string preflight = EntryPoint.StartupPreflight is { } p ? $"{p.Kind} ({p.Title})" : "正常";
        return string.Join(Environment.NewLine,
            $"晶石助手 v{App.Version}（Bridge v{EngineBridge.BridgeVersion}）",
            $"当前管理员权限：{(GameSession.IsCurrentProcessElevated() ? "是" : "否")}",
            $"程序目录：{AppContext.BaseDirectory}",
            $"配置目录：{UserPreferences.Folder}",
            $"启动自检：{preflight}",
            $"连接状态：{(IsGameConnected ? "已连接" : "未连接")} [{ConnectionIssue}]",
            $"状态标题：{ConnectionHeadline}",
            $"状态详情：{ConnectionDetail}",
            string.IsNullOrWhiteSpace(ConnectionActionHint) ? "建议操作：无" : $"建议操作：{ConnectionActionHint}",
            $"存档状态：{SaveStatus}",
            $"自动保险：{(Preferences.AutoBackupEnabled ? $"开启（保留 {Preferences.AutoBackupKeepCount} 份）" : "关闭")} · 未存档提醒：{Preferences.UnsavedReminderMinutes} 分钟 · 安全空闲自动存档：{Preferences.AutoLiveSaveMinutes} 分钟",
            "请补充：游戏商店来源、模组名称/版本、已开启功能及复现步骤。");
    }

    private void SetConnectionState(bool connected, ConnectionIssueKind issue, string headline, string detail, string actionHint)
    {
        IsGameConnected = connected;
        ConnectionIssue = issue;
        ConnectionHeadline = headline;
        ConnectionDetail = detail;
        ConnectionActionHint = actionHint;
        Status = string.IsNullOrWhiteSpace(detail) ? headline : detail;
        settings?.RefreshStatus(Status);
    }

    private static (ConnectionIssueKind Kind, string Headline, string Detail, string Hint) ClassifyConnectionFailure(Exception e, string bridgePath)
    {
        if (e is Win32Exception w32)
        {
            var diag = GameCompatibility.ClassifyWin32AccessError("连接游戏", w32.NativeErrorCode, GameSession.IsCurrentProcessElevated(), bridgePath);
            string headline = diag.Kind switch
            {
                ConnectionIssueKind.ElevationRequired => "需要管理员权限",
                ConnectionIssueKind.AntivirusOrAccessDenied => "系统或安全软件拦截访问",
                ConnectionIssueKind.MissingBridgeDll => "缺少游戏连接组件 StoneshardBridge.dll",
                _ => $"连接游戏失败（错误码 {w32.NativeErrorCode}）"
            };
            string[] lines = (w32.Message ?? "").Split('\n', 2, StringSplitOptions.TrimEntries);
            string detail = lines.Length > 0 && !string.IsNullOrWhiteSpace(lines[0]) ? lines[0] : diag.UserMessage;
            string hint = lines.Length > 1 && !string.IsNullOrWhiteSpace(lines[1]) ? lines[1] : diag.ActionHint;
            return (diag.Kind, headline, detail, hint);
        }
        if (e is FileNotFoundException)
        {
            var diag = GameCompatibility.ClassifyWin32AccessError("查找连接组件", 2, GameSession.IsCurrentProcessElevated(), bridgePath);
            return (ConnectionIssueKind.MissingBridgeDll, "缺少游戏连接组件 StoneshardBridge.dll", diag.UserMessage, diag.ActionHint);
        }
        if (e is NotSupportedException)
        {
            string msg = e.Message ?? "";
            if (msg.Contains("旧版助手组件", StringComparison.Ordinal))
                return (ConnectionIssueKind.StaleBridgeVersion, "游戏仍加载旧版助手组件", msg, "请在方便时正常退出游戏并重新启动一次，助手将自动连接 v27 组件。");
            if (msg.Contains("VM", StringComparison.OrdinalIgnoreCase) || msg.Contains("beta9425", StringComparison.OrdinalIgnoreCase) || msg.Contains("modbranch", StringComparison.OrdinalIgnoreCase))
                return (ConnectionIssueKind.VirtualMachineModBranch, "检测到 Mod / 测试分支（GameMaker VM）", msg, "如需切回正式原版：Steam 右键 Stoneshard → 属性 → 测试版 → 选择“无”（切分支前请先备份存档）；存档管理功能无需连接仍可独立使用。");
            if (msg.Contains("data.win", StringComparison.OrdinalIgnoreCase) || msg.Contains("数据包", StringComparison.Ordinal))
                return (ConnectionIssueKind.ModifiedGameData, "游戏数据包（data.win）与已适配版本不一致", msg, "Steam 原版用户可右键验证游戏完整性；存档自动备份与历史管理仍可独立使用。");
            return (ConnectionIssueKind.UnrecognizedExecutable, "游戏可执行文件与已适配 0.9.4.25 不一致", msg, "请点击「复制完整诊断信息」反馈游戏来源与版本号；存档管理仍可独立使用。");
        }
        return (ConnectionIssueKind.Unknown, "连接游戏暂未完成", e.Message, "请确认游戏已进入主菜单或地图；若持续失败请点击「复制完整诊断信息」反馈。");
    }

    public async void MakeFodder() { if (Preferences.FodderMaterials.Count == 0) { OpenFodder(); return; } SetStatus(await CraftFodder()); }
    public void OpenFodder()
    {
        if (fodderWindow is null) { fodderWindow = new(this) { Owner = this }; fodderWindow.Closed += (_, _) => fodderWindow = null; }
        fodderWindow.Show(); fodderWindow.Activate();
    }
    public async Task<string> CraftFodder()
    {
        if (busy || bridge is null || !CharacterData.Fresh(Environment.TickCount64) || !CharacterData.FoodsComplete) return "请等待有效游戏连接与新鲜背包数据。";
        var selected = Preferences.FodderMaterials.Where(k => CharacterData.Foods.Any(f => f.Key == k)).ToArray();
        if (selected.Length == 0) return "先勾选要转换的材料。";
        busy = true;
        try
        {
            var current = bridge; string payload = FodderPolicy.Selection(selected); ReturnToGame(); await Task.Delay(200);
            if (closing || current != bridge || session?.IsForeground != true) return "游戏状态变化，已取消制作。";
            var result = await current.SendAsync(EngineCommand.Fodder, payload: payload);
            return result.Detail;
        }
        catch (Exception ex) { return "制作未确认，不会重复执行：" + ex.Message; }
        finally { busy = false; }
    }
    private void InitializeNative(object? sender, EventArgs e)
    {
        hwnd = new WindowInteropHelper(this).Handle; HwndSource.FromHwnd(hwnd).AddHook(WndProc);
        for (int n = 1; n <= 4; n++) { int target = n; shortcuts[n] = ((uint)(0x30 + n), () => ChooseSpeed(target)); }
        shortcuts[5] = (0x48, () => RunAction(EngineCommand.Visor));
        shortcuts[22] = (0x49, OpenCombatInspector);
        shortcuts[6] = (0x43, () => RunAction(EngineCommand.Center)); shortcuts[7] = (0x52, () => RunAction(EngineCommand.Player));
        shortcuts[8] = (0x4C, ToggleLabels);
        uint[] arrows = [0x26, 0x28, 0x25, 0x27]; for (int n = 0; n < 4; n++) { int direction = n + 1; shortcuts[12 + n] = (arrows[n], () => Walk(direction)); }
        shortcuts[16] = (0x23, () => Walk(0));
        shortcuts[17] = (0x24, () => Walk(5));
        shortcuts[9] = (0x57, () => RunAction(EngineCommand.Drink)); shortcuts[10] = (0x54, () => RunAction(EngineCommand.Torch)); shortcuts[11] = (0x42, () => Backup(false));
        shortcuts[23] = (0x74, SaveNow);
        if (App.UiTestMode) return;
        bool stopKey = Native.RegisterHotKey(hwnd, 20, 0x4003, 0x53), foldKey = Native.RegisterHotKey(hwnd, 21, 0x4003, 0x4F);
        if (!stopKey || !foldKey) ShowError("恢复或隐藏快捷键被占用，请从系统托盘操作。");
    }
    private nint WndProc(nint h, int msg, nint wp, nint lp, ref bool handled)
    {
        if (msg == 0x312)
        {
            handled = true; int id = wp.ToInt32();
            if (id == 20) Reset(); else if (id == 21) ToggleFold(); else if (session?.IsForeground == true && shortcuts.TryGetValue(id, out var action)) action.Action();
        }
        return 0;
    }
    private void RegisterKeys(bool enabled)
    {
        if (keysRegistered == enabled) return;
        foreach (var (id, binding) in shortcuts) { if (enabled) { if (!Native.RegisterHotKey(hwnd, id, 0x4003, binding.Key)) UserPreferences.Log($"hotkey-unavailable {id}"); } else Native.UnregisterHotKey(hwnd, id); }
        keysRegistered = enabled;
    }
    private bool ProcessAlive()
    {
        if (session is null) return false;
        try { using var p = Process.GetProcessById(session.Pid); return !p.HasExited && p.StartTime.ToFileTimeUtc() == session.Started; }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    private async Task PollAsync()
    {
        if (closing || polling || liveSaving) return;
        polling = true;
        EngineState? observed = null;
        try
        {
            long now = Environment.TickCount64;
            if (now >= nextSaveAgeRefresh)
            {
                nextSaveAgeRefresh = now + 15_000;
                RefreshSaveAgeAsync();
            }

            if (now >= nextDiscovery)
            {
                nextDiscovery = now + 1000;
                bool hadSession = session is not null;
                if (!ProcessAlive())
                {
                    bridge?.Dispose();
                    bridge = null;
                    session = null;
                    supply.Reset();
                    lastObservedWalkState = 0;
                    if (hadSession)
                    {
                        IsGameConnected = false;
                        _ = HandleGameExitedAsync();
                    }
                }
                var discovered = App.UiTestMode ? Array.Empty<DiscoveredGame>() : GameSession.DiscoverDetailed();
                var games = discovered.Where(d => d.Session is not null).Select(d => d.Session!).ToList();
                if (session is null)
                {
                    var found = games.FirstOrDefault(g => g.IsForeground) ?? (games.Count == 1 ? games[0] : null);
                    if (found is not null)
                    {
                        session = found;
                        intent.BeginSession(found.Key, Preferences.RememberSpeed, Preferences.LastSpeed);
                        connectFailures = 0;
                        nextConnect = 0;
                        unsupportedSession = null;
                        resetPending = false;
                        lastScene = lastWindow = 0;
                        lastObservedWalkState = 0;
                        UserPreferences.Log($"session {found.Key}");
                        if (!App.UiTestMode && Preferences.AutoBackupEnabled)
                            _ = autoProtector.OnGameSessionStartedAsync(found.Pid);
                    }
                    else
                    {
                        var blocked = discovered.FirstOrDefault(d => d.AccessIssue != ProcessAccessIssue.None);
                        if (blocked is not null)
                        {
                            RegisterKeys(false);
                            var kind = blocked.AccessIssue == ProcessAccessIssue.ElevationRequired
                                ? ConnectionIssueKind.ElevationRequired
                                : ConnectionIssueKind.AntivirusOrAccessDenied;
                            string headline = kind == ConnectionIssueKind.ElevationRequired
                                ? $"检测到游戏（PID {blocked.Pid}）以管理员权限运行"
                                : $"无法访问游戏进程（PID {blocked.Pid}）";
                            string[] parts = (blocked.DiagnosticMessage ?? "").Split('\n', 2, StringSplitOptions.TrimEntries);
                            SetConnectionState(false, kind, headline,
                                parts.Length > 0 ? parts[0] : headline,
                                parts.Length > 1 ? parts[1] : "");
                            return;
                        }
                    }
                }
                else
                {
                    var current = games.FirstOrDefault(g => g.Key == session.Key);
                    if (current is not null) session = current;
                }
            }

            if (session is null)
            {
                RegisterKeys(false);
                if (EntryPoint.StartupPreflight is { } pre)
                {
                    SetConnectionState(false, pre.Kind, pre.Title, pre.Message,
                        pre.Kind == ConnectionIssueKind.RunningFromTempArchive
                            ? "请先右键压缩包“全部解压缩”到本地文件夹后再运行 Start.cmd；存档管理仍可独立使用。"
                            : "请重新完整解压压缩包，并将助手目录加入安全软件信任区；存档管理仍可独立使用。");
                }
                else
                {
                    SetConnectionState(false, ConnectionIssueKind.None, "等待游戏启动",
                        "游戏未连接 · 存档自动备份与历史管理无需连接游戏即可独立使用。", "");
                }
                return;
            }

            if (bridge is null && !busy && now >= nextConnect && unsupportedSession != session.Key)
            {
                busy = true;
                SetConnectionState(false, ConnectionIssueKind.None, "正在校验并连接游戏", "正在校验游戏版本并加载 v27 连接组件…", "");
                string bridgePath = Path.Combine(AppContext.BaseDirectory, "StoneshardBridge.dll");
                try
                {
                    bridge = await EngineBridge.ConnectAsync(session, bridgePath);
                    connectFailures = 0;
                    UserPreferences.Log("connected");
                }
                catch (Exception e)
                {
                    nextConnect = now + Math.Min(8000, 1000 * (1 << Math.Min(3, connectFailures++)));
                    if (e is NotSupportedException) unsupportedSession = session.Key;
                    var classified = ClassifyConnectionFailure(e, bridgePath);
                    SetConnectionState(false, classified.Kind, classified.Headline, classified.Detail, classified.Hint);
                    UserPreferences.Log($"connect-failed kind={classified.Kind} {e.Message}");
                }
                finally { busy = false; }
            }

            if (closing) { bridge?.Dispose(); bridge = null; return; }
            if (bridge is null) { RegisterKeys(false); return; }

            EngineState state;
            try { state = bridge.ReadState(); observed = state; }
            catch (IOException)
            {
                RegisterKeys(false);
                SetConnectionState(false, ConnectionIssueKind.None, "等待游戏更新状态", "等待游戏更新状态 · 存档管理可用", "");
                return;
            }

            if (state.SceneGeneration != lastScene || state.WindowGeneration != lastWindow)
            {
                UserPreferences.Log($"generation scene={state.SceneGeneration} window={state.WindowGeneration} selected={PreferredSpeed}");
                lastScene = state.SceneGeneration;
                lastWindow = state.WindowGeneration;
            }

            // Honor native emergency 1× speed fallback on hazard stop (threat/water/damage)
            // instead of immediately re-pushing the previous 2×/3× speed back into the game.
            if (state.Ready && state.Fresh && state.IsHazardWalkStop && lastObservedWalkState != state.WalkState)
            {
                if (Math.Abs(state.PreferredMultiplier - 1.0) < 0.01 && intent.Multiplier > 1)
                {
                    intent.Select(1);
                    Preferences.LastSpeed = 1;
                    UserPreferences.Log($"hazard-speed-fallback walkState={state.WalkState}");
                }
            }
            lastObservedWalkState = state.Ready && state.Fresh ? state.WalkState : 0u;

            bool front = session.IsForeground, usable = state.Ready && state.Fresh && state.SceneReady && state.UiFlags == 0;
            RegisterKeys(front && state.Ready && state.Fresh && state.SceneReady && state.SpeedUiAllowed && !busy);
            if (resetPending && !busy && state.Ready && state.Fresh) { if (await SendAsync(EngineCommand.Reset, 0, false)) resetPending = false; if (closing) return; state = bridge.ReadState(); }
            if (front && state.Ready && state.Fresh && state.SceneReady && state.SpeedUiAllowed && !busy && intent.NeedsApply(state.PreferredMultiplier))
            {
                await SendAsync(EngineCommand.Speed, PreferredSpeed, false); if (closing) return; state = bridge.ReadState();
            }
            if (state.Ready && state.Fresh && !busy && state.CombatEnabled != Preferences.ShowCombatPreview) await SendAsync(EngineCommand.CombatPreviewSet, Preferences.ShowCombatPreview ? 1 : 0, false);
            if (state.Ready && state.Fresh && !busy && state.AutoCenter != Preferences.AutoCenter) await SendAsync(EngineCommand.AutoCenter, Preferences.AutoCenter ? 1 : 0, false);
            if (state.Ready && state.Fresh && !busy && (state.HighlightState == 1) != Preferences.ShowLabels) await SendAsync(EngineCommand.HighlightSet, Preferences.ShowLabels ? 1 : 0, false);
            if (closing) return;
            if (state.Ready && state.Fresh && !busy && state.WalkKeysEnabled != Preferences.AutoWalkKeys) { await SendAsync(EngineCommand.WalkKeysSet, Preferences.AutoWalkKeys ? 1 : 0, false); if (closing) return; state = bridge.ReadState(); }
            if (closing) return;
            if (state.Ready && state.Fresh && !busy)
            {
                int flags = (Preferences.AutoVisor ? 1 : 0) | (Preferences.AutoForage ? 2 : 0) | (Preferences.AutoStow ? 4 : 0);
                string payload = ForagePolicy.Encode(Preferences.ForageRules);
                string sync = $"{session?.Key}:{flags}:{payload}";
                if (sync != automationSynced || (state.Telemetry.AutomationFlags != flags && Environment.TickCount64 - automationSyncedAt > 2500))
                {
                    busy = true;
                    try { var result = await bridge.SendAsync(EngineCommand.AutomationSet, flags, payload: payload); if (result.Error == 0) { automationSynced = sync; automationSyncedAt = Environment.TickCount64; } }
                    finally { busy = false; }
                }
            }
            if (!busy)
            {
                var observation = new SupplyObservation(Environment.TickCount64, state.SceneGeneration, usable, front, state.WalkState != 1 && (state.SupplyFlags & 2) != 0 && !Saves.Busy && !hud.IsInteracting, (state.SupplyFlags & 1) != 0, (state.VitalValid & 2) != 0 ? state.Thirst : double.NaN, state.WaterUses, state.TorchState, state.TorchCount, true);
                var action = supply.Evaluate(observation, Preferences.AutoDrink, Preferences.AutoTorch, Preferences.DrinkThreshold);
                if (action != SupplyAction.None)
                {
                    bool ok = await SendAsync(action == SupplyAction.Drink ? EngineCommand.Drink : EngineCommand.Torch, action == SupplyAction.Drink ? 1 : action == SupplyAction.TorchOn ? 17 : 18, true);
                    supply.Complete(action, ok, Environment.TickCount64); if (closing) return; state = bridge.ReadState();
                }
            }

            if (ShouldTriggerAutoLiveSave(state, front, now))
            {
                lastAutoLiveSaveAttempt = now;
                UserPreferences.Log($"auto-live-save triggered minutesSinceSave={MinutesSinceLastSave:0.1} threshold={Preferences.AutoLiveSaveMinutes}");
                _ = SaveNowInternalAsync(isAutoIdle: true);
            }

            string liveLine = !state.Ready ? "等待游戏窗口恢复" : !state.Fresh ? "等待游戏响应" : !state.SceneReady ? "正在进入地图" : !front ? $"游戏在后台 · 已记住 {PreferredSpeed}×" : !state.SpeedUiAllowed ? $"原版菜单打开 · 已记住 {PreferredSpeed}×" : $"已连接 · 所选 {PreferredSpeed}× / 当前 {state.Multiplier:0.##}×";
            SetConnectionState(true, ConnectionIssueKind.None, $"已连接游戏（Bridge v{EngineBridge.BridgeVersion}）", liveLine,
                Preferences.AutoBackupEnabled ? $"自动保险已开启（保留 {Preferences.AutoBackupKeepCount} 份）· 快捷键 Ctrl+Alt+F5 立即存档" : "提示：建议开启下方「存档自动保险」以防意外闪退丢档。");
            observed = state;
        }
        catch (Exception e) { if (!closing) ShowError(e.Message); }
        finally { polling = false; if (!closing) RefreshHud(observed); }
    }

    private bool ShouldTriggerAutoLiveSave(EngineState state, bool front, long now)
    {
        int interval = Preferences.AutoLiveSaveMinutes;
        if (interval <= 0 || App.UiTestMode || !front || busy || liveSaving || Saves.Busy || closing || ExitRequested || walkStarting || hud.IsInteracting)
            return false;
        if (now - lastAutoLiveSaveAttempt < 60_000)
            return false;
        if (MinutesSinceLastSave is not double mins || mins < interval)
            return false;
        if (!state.Ready || !state.Fresh || !state.SceneReady || state.UiFlags != 0)
            return false;
        if (state.WalkState == 1 || state.Telemetry.ForagePhase > 0)
            return false;
        // supply_flags bit 1 = turn_available==1 && movingIsDone==1 && !sleeping; bit 2 = !threat
        if ((state.SupplyFlags & 3u) != 3u)
            return false;
        if (!state.Telemetry.Fresh(now))
            return false;
        double? hp = state.Telemetry.Stats.FirstOrDefault(s => s.Key == "HP")?.Value;
        return hp is > 0 && double.IsFinite(hp.Value);
    }

    private void RefreshHud(EngineState? state)
    {
        CharacterData = state is { Ready: true, Fresh: true, SceneReady: true } ? state.Telemetry : new();
        stats.Refresh(CharacterData);
        latestCombat = state?.Combat ?? new();
        combatPreview.Update(state?.Combat ?? new(), CharacterData, state?.SceneGeneration ?? 0, Preferences.ShowCombatPreview && !folded && session?.IsForeground == true && state is { Ready: true, Fresh: true, SceneReady: true } && (state.UiFlags & ~8u) == 0);
        // Yield both overlays while the bridge prepares/sends its real click.
        if (state is { Ready: true, Fresh: true, WalkState: 1, WalkPhase: 1 or 2 }) { HideHud(); return; }
        if (!Preferences.ShowStats || !CharacterData.Fresh(Environment.TickCount64) || folded || !GameOrAssistantForeground() || (state!.UiFlags & ~8u) != 0) stats.Hide();
        else if (session is not null && Native.GetClientRect(session.Window, out var sr) && sr.Right > 0) { var sp = new Native.Point(); if (Native.ClientToScreen(session.Window, ref sp)) { sr.Left += sp.X; sr.Right += sp.X; sr.Top += sp.Y; sr.Bottom += sp.Y; if (!stats.IsVisible) stats.Show(); stats.Place(sr); } }
        if (!HudPolicy.Show(folded, state is { Ready: true, Fresh: true, SceneReady: true }, state?.UiFlags ?? 0)) { HideHud(); return; }
        hud.Update(state, session?.IsForeground == true, session?.Pid ?? 0);
        if (!hud.IsVisible) hud.Show();
        if (session is not null && Native.IsWindow(session.Window) && !Native.IsIconic(session.Window) && Native.GetClientRect(session.Window, out var rect) && rect.Right > 0 && rect.Bottom > 0)
        {
            var point = new Native.Point();
            if (Native.ClientToScreen(session.Window, ref point))
            {
                rect.Left += point.X; rect.Right += point.X; rect.Top += point.Y; rect.Bottom += point.Y; hud.Place(rect, session.Window); return;
            }
        }
        hud.PlaceDesktop();
    }
    private bool GameOrAssistantForeground() { Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out var pid); return session?.IsForeground == true || pid == Environment.ProcessId; }
    private void OpenCombatInspector()
    {
        if (!latestCombat.Fresh(Environment.TickCount64, lastScene)) { ShowError("请先将鼠标悬停在可见目标上，再按 Ctrl+Alt+I。"); return; }
        combatInspector?.Close(); combatInspector = new(latestCombat, CharacterData) { Owner = this, Topmost = true }; combatInspector.Show(); combatInspector.Activate();
    }
    private void HideHud() { hud.Hide(); stats.Hide(); combatPreview.Hide(); }
    private void SetStatus(string status) { Status = status; ConnectionDetail = status; settings?.RefreshStatus(status); }
    public void ChooseSpeed(int multiplier)
    {
        intent.Select(multiplier); Preferences.LastSpeed = multiplier; SavePreferences(); ReturnToGame();
        UserPreferences.Log($"speed-intent {multiplier} revision={intent.Revision}");
    }
    public void Reset()
    {
        intent.Stop(); Preferences.LastSpeed = 1; Preferences.AutoCenter = false; Preferences.ShowLabels = false; Preferences.AutoDrink = false; Preferences.AutoTorch = false; Preferences.AutoWalkKeys = false; Preferences.AutoVisor = false; Preferences.AutoForage = false; Preferences.AutoStow = false; supply.Reset(); SavePreferences(); resetPending = true;
        UserPreferences.Log("explicit-reset"); SetStatus("已选择正常速度，正在恢复");
    }
    public void ToggleLabels() { Preferences.ShowLabels = !Preferences.ShowLabels; SavePreferences(); ReturnToGame(); }
    public void ToggleAutoStow() { Preferences.AutoStow = !Preferences.AutoStow; SavePreferences(); ReturnToGame(); }
    public void ToggleAutoForage() { Preferences.AutoForage = !Preferences.AutoForage; SavePreferences(); ReturnToGame(); }
    public void ToggleAutoVisor() { Preferences.AutoVisor = !Preferences.AutoVisor; SavePreferences(); ReturnToGame(); }
    public void ToggleWalkKeys() { Preferences.AutoWalkKeys = !Preferences.AutoWalkKeys; SavePreferences(); ReturnToGame(); }
    private bool ReturnToGame()
    {
        if (session is null) return false;
        Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out uint pid);
        if (pid == Environment.ProcessId) Native.SetForegroundWindow(session.Window);
        return session.IsForeground;
    }
    public async void Walk(int direction)
    {
        if (walkStarting || closing || liveSaving) return;
        walkStarting = true;
        try
        {
            UserPreferences.Log($"walk-request direction={direction}");
            if (bridge is null || busy) { UserPreferences.Log("walk-skipped controller unavailable or busy"); return; }
            var requestedSession = session;
            if (!ReturnToGame()) await Task.Delay(100);
            if (closing || session != requestedSession || session?.IsForeground != true) { UserPreferences.Log("walk-skipped game did not regain foreground"); return; }
            if (bridge is null || busy) return;
            var state = bridge.ReadState(); if (!state.Ready || !state.Fresh) return;
            if (direction != 0 && (!state.SceneReady || (state.UiFlags & ~8u) != 0)) return;
            supply.ManualAction(Environment.TickCount64); await SendAsync(EngineCommand.Walk, direction, true);
        }
        catch (Exception e) { if (!closing) ShowError(e.Message); }
        finally { walkStarting = false; }
    }
    public async void SaveNow() => await SaveNowInternalAsync(isAutoIdle: false);

    private async Task SaveNowInternalAsync(bool isAutoIdle)
    {
        if (liveSaving || busy || Saves.Busy || closing || ExitRequested) return;
        if (bridge is null) { if (!isAutoIdle) ShowError("请先进入游戏地图并连接助手。"); return; }
        var target = bridge; var targetSession = session;
        liveSaving = true;
        string label = isAutoIdle ? "安全空闲自动存档" : "立即存档";
        SaveStatus = $"{label}：先保留旧存档…"; SetStatus(SaveStatus);
        UserPreferences.Log((isAutoIdle ? "auto-live-save" : "live-save") + " starting");
        try
        {
            var result = await Saves.SaveNowAsync(async () =>
            {
                if (bridge != target || session != targetSession || closing) throw new IOException("游戏会话已变化，未发起存档。");
                if (!isAutoIdle && !ReturnToGame()) await Task.Delay(100);
                if (session?.IsForeground != true) throw new IOException("请切回游戏后再存档。");
                var state = target.ReadState();
                if (!state.Ready || !state.Fresh || !state.SceneReady || state.UiFlags != 0) throw new IOException("请关闭游戏菜单，等待加载完成后再存档。");
                if (isAutoIdle && (state.WalkState == 1 || state.Telemetry.ForagePhase > 0 || (state.SupplyFlags & 3u) != 3u))
                    throw new IOException("当前非安全空闲状态，已取消自动存档。");
                SaveStatus = "正在写入当前进度，请等待…"; SetStatus(SaveStatus);
                supply.ManualAction(Environment.TickCount64);
                UserPreferences.Log("live-save native request");
                var accepted = await target.SendAsync(EngineCommand.SaveNow);
                if (accepted.Error != 0) throw new IOException("游戏未接受存档请求：" + accepted.Detail);
                UserPreferences.Log("live-save queued; awaiting disk verification");
            });
            MinutesSinceLastSave = 0;
            SaveStatus = $"{(isAutoIdle ? "空闲自动存档成功" : "存档成功")} · {DateTime.Now:HH:mm:ss} · 游戏 Load → 自动存档（{result.Receipt.Slot}）";
            if (!isAutoIdle && result.Archive is not null) RememberQuickBackup(result.Archive);
            if (result.BackupError is not null) SaveStatus += "；游戏存档已保存，但额外备份失败：" + result.BackupError;
            UserPreferences.Log($"live-save verified auto={isAutoIdle} character={result.Receipt.Character} slot={result.Receipt.Slot} archive={result.Archive} backupError={result.BackupError}");
            if (isAutoIdle)
                SetAutoBackupToast($"空闲自动存档已保存（{DateTime.Now:HH:mm:ss}）", isWarning: false);
            else
            {
                tray.BalloonTipTitle = "晶石助手 · 存档"; tray.BalloonTipText = SaveStatus; tray.ShowBalloonTip(3500);
            }
        }
        catch (Exception e)
        {
            if (isAutoIdle)
            {
                UserPreferences.Log("auto-live-save skipped " + e.Message);
                SaveStatus = "备份保存已落盘的进度";
            }
            else
            {
                SaveStatus = "立即存档未确认：" + e.Message;
                ShowError(SaveStatus);
            }
        }
        finally { liveSaving = false; SetStatus(SaveStatus); RefreshSaveWindow(); if (ExitRequested) RequestExit(); }
    }

    public async void RunAction(EngineCommand command)
    {
        try
        {
            if (bridge is null || busy || liveSaving || !ReturnToGame()) return;
            var state = bridge.ReadState(); if (!state.Ready || !state.Fresh || !state.SceneReady || state.UiFlags != 0) return;
            if (command == EngineCommand.Visor) { Preferences.AutoVisor = false; SavePreferences(); }
            if (command == EngineCommand.Torch) { Preferences.AutoTorch = false; SavePreferences(); }
            supply.ManualAction(Environment.TickCount64); await SendAsync(command, 0, true);
        }
        catch (Exception e) { if (!closing) ShowError(e.Message); }
    }
    private async Task<bool> SendAsync(EngineCommand command, double arg, bool notify)
    {
        if (bridge is null || busy || closing || liveSaving) return false; busy = true;
        try
        {
            var state = await bridge.SendAsync(command, arg);
            if (state.Error != 0) throw new InvalidOperationException(state.Error switch
            {
                3 => "操作已过期，请重新触发。",
                4 => "操作参数无效。",
                5 => "请先进入可操作的地图。",
                6 => "当前头盔没有可开合面甲。",
                7 => "当前状态或原版装备限制不允许操作。",
                8 => "请先切回游戏。",
                9 => "地图或窗口已改变，本次操作已取消。",
                20 => "随身物品中没有可用饮水。",
                21 => "随身物品中没有可用火把。",
                22 => "游戏未确认物品变化；不会自动重复使用。",
                _ => "此功能当前不可用。"
            });
            if (notify) UserPreferences.Log($"action {command} confirmed");
            return true;
        }
        catch (Exception e) { if (!closing) ShowError(e.Message); return false; }
        finally { busy = false; }
    }
    public void ToggleFold() { folded = !folded; if (folded) HideHud(); }
    public void SavePreferences() { try { Preferences.Save(); hud.ApplyAppearance(); stats.ApplyAppearance(); } catch (Exception e) { ShowError("设置保存失败：" + e.Message); } }
    public void OpenJourneyChecklist()
    {
        if (journeyChecklist is null) { journeyChecklist = new(this) { Owner = this }; journeyChecklist.Closed += (_, _) => journeyChecklist = null; }
        journeyChecklist.Show(); journeyChecklist.Activate();
    }
    public void ChangeBackupFolder(string folder)
    {
        if (Saves.Busy) throw new InvalidOperationException("请等待存档操作完成。");
        var selected = new SaveManagerService(backupRoot: folder);
        // Validate separation before writing even a small writeability probe.
        _ = new SaveEngine(selected.SaveRoot, selected.BackupRoot);
        Directory.CreateDirectory(selected.BackupRoot);
        string probe = Path.Combine(selected.BackupRoot, ".write-check-" + Guid.NewGuid().ToString("N"));
        using (var file = new FileStream(probe, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose)) { file.WriteByte(0); file.Flush(true); }
        string? previous = Preferences.BackupFolder; Preferences.BackupFolder = selected.BackupRoot;
        try { Preferences.Save(); } catch { Preferences.BackupFolder = previous; throw; }
        Saves = selected; SaveStatus = "备份目录已切换；原目录中的历史备份仍保留在原处。";
        if (!App.UiTestMode && Preferences.AutoBackupEnabled) autoProtector.StartWatching();
    }
    public void OpenSettings()
    {
        if (closing) return;
        if (settings is null) { settings = new SettingsWindow(this) { Owner = this, Topmost = true }; settings.Closed += (_, _) => settings = null; }
        if (settings.WindowState == WindowState.Minimized) settings.WindowState = WindowState.Normal;
        settings.RefreshStatus(Status);
        settings.Show(); settings.Activate();
        UserPreferences.Log("startup-settings-visible=" + settings.IsVisible);
    }
    public void ResetLayout() { Preferences.HasHudPlacement = false; SavePreferences(); }
    public void OpenRespec() => OpenBuildEditor();
    public void OpenEnchant()
    {
        if (closing) return;
        if (enchantWindow is null) { enchantWindow = new EnchantWindow(this) { Owner = this, Topmost = true }; enchantWindow.Closed += (_, _) => enchantWindow = null; enchantWindow.Show(); }
        else enchantWindow.Activate();
    }
    public async Task<LiveEnchantSnapshot> ReadLiveEnchantAsync()
    {
        if (bridge is null || busy || liveSaving || closing) throw new IOException("请先进入游戏地图并等待助手连接完成。");
        busy = true;
        try
        {
            var target = bridge;
            var result = await target.SendAsync(EngineCommand.EnchantRead);
            if (result.Error != 0) throw new IOException(result.Detail);
            return LiveEnchant.Parse(target.ReadBuildResponse());
        }
        finally { busy = false; }
    }
    public async Task<SaveResult> SnapshotPreEnchantAsync()
    {
        if (Saves.Busy || ExitRequested || closing || Updater.Installing)
            throw new InvalidOperationException("请等待当前存档操作完成。");
        UserPreferences.Log("pre-enchant-snapshot starting");
        var progress = new Progress<string>(message => { SaveStatus = message; RefreshSaveWindow(false); });
        SaveStatus = "正在保存附魔前快速快照…"; RefreshSaveWindow(false);
        try
        {
            var result = await Saves.SnapshotPreEnchantAsync(progress);
            SaveStatus = $"附魔前快照已保存 · {DateTime.Now:HH:mm:ss} · {result.Files} 个文件";
            SetAutoBackupToast($"附魔前快照已保存（{DateTime.Now:HH:mm:ss}）", isWarning: false);
            UserPreferences.Log($"pre-enchant-snapshot verified files={result.Files} archive={result.Archive}");
            return result;
        }
        catch (Exception e)
        {
            SaveStatus = "附魔前快照失败：" + e.Message;
            throw;
        }
        finally { RefreshSaveWindow(); }
    }
    public async Task<string> ApplyLiveEnchantAsync(LiveEnchantSnapshot before, EnchantRequest request)
    {
        LiveEnchant.Validate(before, request);
        var targetItem = before.Items.Single(x => x.Id == request.ItemId);
        if (bridge is null || busy || liveSaving || Saves.Busy || closing)
            throw new IOException("助手正在执行其他操作，请稍后重试。");

        var journal = new EnchantJournal(EnchantJournal.ForSession(bridge.Session.Key));
        journal.RequireClear();
        busy = liveSaving = true;
        var target = bridge;
        var targetSession = session;
        bool submitted = false, verified = false;
        string backup = "", stage = "准备保存附魔前保险备份";
        LiveEnchantSnapshot? after = null;
        EnchantApplyResponse? applyResp = null;

        async Task Ready()
        {
            ReturnToGame();
            int stable = 0;
            var timer = Stopwatch.StartNew();
            while (timer.Elapsed < TimeSpan.FromSeconds(10))
            {
                if (target != bridge || session != targetSession || closing) throw new IOException("游戏会话已变化。");
                await Task.Delay(150);
                var state = await target.SendAsync(EngineCommand.Refresh);
                if (state.Error == 0 && state.SceneReady && LiveEnchant.EnchantUiClear(state.UiFlags))
                {
                    if (++stable >= 2) return;
                }
                else stable = 0;
            }
            throw new IOException("游戏菜单或对话框尚未关闭，无法执行定向附魔。请关闭面板后重试。");
        }

        async Task Save()
        {
            if (target != bridge || session != targetSession || closing) throw new IOException("游戏会话已变化。");
            await Ready();
            var result = await target.SendAsync(EngineCommand.SaveNow);
            if (result.Error != 0) throw new IOException(result.Detail);
        }

        try
        {
            await target.SendAsync(EngineCommand.Reset);
            automationSynced = "";
            var safety = await Saves.SaveNowAsync(Save);
            backup = safety.Archive ?? throw new IOException("附魔前安全备份失败，未消耗卷轴。" + safety.BackupError);

            var read = await target.SendAsync(EngineCommand.EnchantRead);
            if (read.Error != 0) throw new IOException(read.Detail);
            var current = LiveEnchant.Parse(target.ReadBuildResponse());
            if (current.Token != before.Token)
                throw new IOException("背包装备或附魔卷轴已变化，请刷新后重新确认；本次未消耗卷轴。");

            await Ready();
            stage = "已提交定向附魔，等待结果核验";
            journal.Write(new(true, stage, backup, request.ItemId, targetItem.CleanName, request.TargetAffix, before.Scrolls, before.Cost));
            UserPreferences.Log($"live-enchant submitting itemId={request.ItemId} item={targetItem.Key} affix={request.TargetAffix} scrolls={before.Scrolls} cost={before.Cost} backup={backup}");

            submitted = true;
            var applied = await target.SendAsync(EngineCommand.EnchantApply, payload: request.Payload(before));
            applyResp = LiveEnchant.ParseApplyResponse(target.ReadBuildResponse());
            if (applied.Error != 0)
            {
                // Error 25 / standard gate errors (3/7/8/9) guarantee no mutation; Error 26 means post-mutation anomaly.
                submitted = applied.Error == 26 || (applyResp?.Mutated == true);
                string errText = !string.IsNullOrWhiteSpace(applyResp?.Error) ? applyResp.Error : applied.Detail;
                throw new IOException(errText);
            }

            var verifyRead = await target.SendAsync(EngineCommand.EnchantRead);
            if (verifyRead.Error != 0) throw new IOException(verifyRead.Detail);
            after = LiveEnchant.Parse(target.ReadBuildResponse());
            LiveEnchant.Verify(before, after, request, applyResp);
            verified = true;

            stage = "附魔结果已核验，等待保存存档";
            journal.Write(new(true, stage, backup, request.ItemId, targetItem.CleanName, request.TargetAffix, before.Scrolls, before.Cost, after.Scrolls, applyResp?.Affix ?? request.TargetAffix, applyResp?.Value, applyResp?.Tries));

            await Saves.SaveNowAsync(Save);
            MinutesSinceLastSave = 0;

            journal.Write(new(false, "已核验并保存", backup, request.ItemId, targetItem.CleanName, request.TargetAffix, before.Scrolls, before.Cost, after.Scrolls, applyResp?.Affix ?? request.TargetAffix, applyResp?.Value, applyResp?.Tries));
            journal.Release();

            var updatedItem = after.Items.Single(x => x.Id == request.ItemId);
            string appliedText = LiveEnchant.FormatCurrentAffix(updatedItem.CurrentAffix, updatedItem.CurrentValue, updatedItem.CurrentSuffix);
            string triesNote = applyResp is { Tries: > 0 } ? $"（原版抽取 {applyResp.Tries} 次命中）" : "";
            UserPreferences.Log($"live-enchant verified itemId={request.ItemId} affix={updatedItem.CurrentAffix} value={updatedItem.CurrentValue} tries={applyResp?.Tries} scrolls={before.Scrolls}->{after.Scrolls} backup={backup}");
            RefreshSaveWindow();
            return $"定向附魔成功并已保存！{triesNote}\n装备：{updatedItem.CleanName} → {appliedText}\n消耗附魔卷轴：{before.Cost} 张（剩余 {after.Scrolls} 张）\n附魔前保险备份：{backup}";
        }
        catch (Exception e)
        {
            if (submitted)
            {
                try
                {
                    journal.Write(new(true, stage, backup, request.ItemId, targetItem.CleanName, request.TargetAffix, before.Scrolls, before.Cost, after?.Scrolls, applyResp?.Affix, applyResp?.Value, applyResp?.Tries, e.Message));
                }
                catch (Exception logError) when (logError is IOException or UnauthorizedAccessException)
                {
                    UserPreferences.Log("live-enchant journal write failed " + logError.Message);
                }
            }
            else
            {
                journal.Release();
            }

            UserPreferences.Log($"live-enchant failed submitted={submitted} verified={verified} stage={stage} itemId={request.ItemId} affix={request.TargetAffix} backup={backup} " + e);
            string prefix = submitted
                ? (verified
                    ? "定向附魔已在游戏内核验，但后续保存未完成；本次游戏会话已加锁，请勿重复附魔。"
                    : "定向附魔已发生异常或待核对，本次游戏会话已加锁，请先退出游戏并从下方保险备份恢复：")
                : "本次附魔未执行，未消耗卷轴。";
            throw new IOException(prefix + "\n" + e.Message + (backup.Length > 0 ? "\n保险备份：" + backup : ""), e);
        }
        finally { busy = liveSaving = false; }
    }

    public async Task<LiveBuildSnapshot> ReadLiveBuildAsync()
    {
        if (bridge is null || busy || liveSaving || closing) throw new IOException("请进入游戏地图并等待助手连接完成。");
        busy = true; try { var target = bridge; var result = await target.SendAsync(EngineCommand.BuildRead); if (result.Error != 0) throw new IOException(result.Detail); return LiveBuild.Parse(target.ReadBuildResponse()); } finally { busy = false; }
    }
    public async Task<string> RefundPointAsync(LiveBuildSnapshot before, PointRefund refund)
    {
        LiveBuild.Validate(before, refund);
        refund = refund with { Materials = (int[])refund.Materials.Clone() };
        if (bridge is null || busy || liveSaving || Saves.Busy || closing) throw new IOException("助手正在执行其他操作，请稍后重试。");
        var journal = new RefundJournal(Path.Combine(UserPreferences.Folder, "RefundTransactions", bridge.Session.Key + ".json")); journal.RequireClear();
        busy = liveSaving = true; var target = bridge; var targetSession = session; bool submitted = false, pointsVerified = false; string backup = "", stage = "准备保存"; LiveBuildSnapshot? after = null;
        async Task Ready()
        {
            ReturnToGame(); int stable = 0; var timer = System.Diagnostics.Stopwatch.StartNew();
            while (timer.Elapsed < TimeSpan.FromSeconds(10))
            {
                if (target != bridge || session != targetSession || closing) throw new IOException("游戏会话已变化。");
                await Task.Delay(150); var state = await target.SendAsync(EngineCommand.Refresh);
                if (state.Error == 0 && state.SceneReady && LiveBuild.RefundUiClear(state.UiFlags)) { if (++stable >= 2) return; } else stable = 0;
            }
            throw new IOException("游戏保存界面尚未收起，或有菜单/对话框遮挡。请关闭游戏面板后重试。");
        }
        async Task Save()
        {
            if (target != bridge || session != targetSession || closing) throw new IOException("游戏会话已变化。");
            await Ready();
            var result = await target.SendAsync(EngineCommand.SaveNow); if (result.Error != 0) throw new IOException(result.Detail);
        }
        try
        {
            // Suspend walking, supply actions and automation for the transaction.
            await target.SendAsync(EngineCommand.Reset); automationSynced = "";
            var safety = await Saves.SaveNowAsync(Save); backup = safety.Archive ?? throw new IOException("当前进度备份失败，未消耗材料。" + safety.BackupError);
            var read = await target.SendAsync(EngineCommand.BuildRead); if (read.Error != 0) throw new IOException(read.Detail);
            var current = LiveBuild.Parse(target.ReadBuildResponse()); if (current.Token != before.Token) throw new IOException("角色、材料或历练已变化，请刷新后重新确认；未消耗材料。");
            await Ready(); stage = "已提交，等待点数和材料核验";
            journal.Write(new(true, stage, backup, before, refund));
            UserPreferences.Log($"gem-refund submitting id={refund.Id} key={(refund.Attribute ? BuildEditor.AttributeLabels[refund.Id] : before.Skills.Single(x => x.Id == refund.Id).Key)} AP={before.Attributes[5]} SP={before.Attributes[6]} materials={string.Join(",", refund.Materials)} backup={backup}");
            submitted = true;
            var applied = await target.SendAsync(EngineCommand.BuildRefund, payload: refund.Payload(before));
            if (applied.Error != 0) { submitted = applied.Error == 26; throw new IOException(applied.Detail); }
            var verifyRead = await target.SendAsync(EngineCommand.BuildRead); if (verifyRead.Error != 0) throw new IOException(verifyRead.Detail);
            after = LiveBuild.Parse(target.ReadBuildResponse()); LiveBuild.Verify(before, after, refund);
            pointsVerified = true;
            stage = "点数与材料已核验，等待保存"; journal.Write(new(true, stage, backup, before, refund, after));
            var saved = await Saves.SaveNowAsync(Save);
            var disk = await Task.Run(() => BuildEditor.Read(Saves.SaveRoot));
            if (disk.Slot != saved.Receipt.Character + "/" + saved.Receipt.Slot || !saved.Receipt.Fingerprint.StartsWith(disk.Fingerprint, StringComparison.Ordinal)) throw new IOException("存档槽位或内容在核验期间变化，请勿重复退点。");
            if (disk.Character != after.Character || disk.Crowns != after.Crowns || disk.AP != after.Attributes[5] || disk.SP != after.Attributes[6] || !disk.Attributes.SequenceEqual(after.Attributes.Take(5)) || after.Skills.Any(x => disk.Skills.SingleOrDefault(y => y.Key == x.Key)?.Learned != x.Learned)) throw new IOException("存档中的退点结果未通过核对。");
            LiveBuild.VerifySavedMaterials(disk.Path, after);
            journal.Write(new(false, "已核验并保存", backup, before, refund, after));
            UserPreferences.Log($"gem-refund verified type={refund.Attribute} id={refund.Id} materials={string.Join(",", refund.Materials)} value={LiveBuild.MaterialValue(refund.Materials)} credits={after.Credits} {LiveBuild.PointSummary(before, after)} slot={disk.Slot} backup={backup}");
            RefreshSaveWindow(); return $"已退回 1 点并保存。{LiveBuild.PointSummary(before, after)}。\n消耗 {LiveBuild.Cost(refund.Materials)} 和 1 次历练机会。按 C / S 重新分配。\n修改前保险备份：{backup}";
        }
        catch (Exception e)
        {
            try { journal.Write(new(submitted, stage, backup, before, refund, after, e.Message)); } catch (Exception logError) when (logError is IOException or UnauthorizedAccessException) { UserPreferences.Log("gem-refund journal failed " + logError.Message); }
            UserPreferences.Log($"gem-refund failed submitted={submitted} stage={stage} AP={before.Attributes[5]}->{after?.Attributes[5]} SP={before.Attributes[6]}->{after?.Attributes[6]} backup={backup} " + e);
            string outcome = submitted ? (pointsVerified ? "点数和材料已在游戏内核验，但后续保存核验未完成；本次游戏的退点已锁定，请勿重复操作。" : "退点请求已经提交，结果待核对；本次游戏的退点已锁定，请勿重复操作。 ") : "本次未消耗材料或历练机会。";
            throw new IOException(outcome + e.Message + (backup.Length > 0 ? "\n保险备份：" + backup : ""), e);
        }
        finally { busy = liveSaving = false; }
    }
    public void OpenBuildEditor()
    {
        if (closing) return;
        if (buildEditorWindow is null) { buildEditorWindow = new BuildEditorWindow(this) { Owner = this, Topmost = true }; buildEditorWindow.Closed += (_, _) => buildEditorWindow = null; buildEditorWindow.Show(); } else buildEditorWindow.Activate();
    }
    public void OpenSaves()
    {
        if (closing) return;
        if (savesWindow is null) { savesWindow = new SaveWindow(this) { Owner = this, Topmost = true }; savesWindow.Closed += (_, _) => savesWindow = null; savesWindow.Show(); } else savesWindow.Activate();
    }
    private void RefreshSaveWindow(bool reload = true)
    {
        try { savesWindow?.Refresh(reload); } catch (Exception e) { UserPreferences.Log("save-window-refresh-failed " + e); }
    }
    public async void Backup(bool latest) => await SaveAsync(latest ? SaveOperation.Latest : SaveOperation.Backup);
    public SaveArchive? ResolveQuickBackup(IReadOnlyList<SaveArchive> archives)
    {
        var target = QuickBackupSelection.Resolve(archives, Preferences.QuickRestoreArchive);
        if (target is not null && Preferences.QuickRestoreArchive is null) RememberQuickBackup(target.Path);
        return target;
    }
    private void RememberQuickBackup(string path)
    {
        Preferences.QuickRestoreArchive = path;
        try { Preferences.Save(); }
        catch (Exception e) { SaveStatus += "；快速读档目标仅本次有效，配置保存失败：" + e.Message; UserPreferences.Log("quick-backup-preference-failed " + e); }
    }
    public void QuickRestore()
    {
        if (Saves.Busy || closing || ExitRequested) return;
        OpenSaves(); savesWindow?.PrepareQuickRestore();
    }
    public async Task SaveAsync(SaveOperation operation, string? archive = null)
    {
        if (Saves.Busy || ExitRequested || closing || Updater.Installing) return;
        UserPreferences.Log($"save {operation} starting");
        var progress = new Progress<string>(message => { SaveStatus = message; RefreshSaveWindow(false); });
        SaveStatus = operation == SaveOperation.Restore ? "正在准备还原…" : "正在准备备份…"; RefreshSaveWindow();
        try
        {
            var result = await Saves.RunAsync(operation, archive, progress);
            SaveStatus = operation == SaveOperation.Restore ? $"文件还原完成 · {result.Files} 个文件校验通过；游戏读档尚需确认" : $"备份成功 · {DateTime.Now:HH:mm:ss} · {result.Files} 个文件";
            UserPreferences.Log($"save {operation} verified files={result.Files} archive={result.Archive}");
            if (operation == SaveOperation.Backup) RememberQuickBackup(result.Archive);
        }
        catch (Exception e) { SaveStatus = "存档操作失败：" + e.Message; ShowError(SaveStatus); }
        finally { RefreshSaveWindow(); if (ExitRequested) Close(); }
    }
    public void RequestExit()
    {
        if (closing) return;
        ExitRequested = true;
        if (Saves.Busy || liveSaving) { SetStatus("存档操作完成后自动退出助手…"); return; }
        Close();
    }
    public void ShowError(string error) { SetStatus(error); UserPreferences.Log("error " + error); tray.BalloonTipTitle = "晶石助手"; tray.BalloonTipText = error; tray.ShowBalloonTip(3500); }
    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (closed) return; e.Cancel = true; if (closing) return; if (Saves.Busy || liveSaving) { RequestExit(); return; } closing = true; poll.Stop(); RegisterKeys(false); HideHud();
        autoProtector.Dispose();
        Updater.Dispose(); intent.Stop();
        try { if (bridge is not null) await bridge.SendAsync(EngineCommand.Reset); } catch (Exception ex) { UserPreferences.Log("exit-reset " + ex.Message); }
        finally { bridge?.Dispose(); Native.UnregisterHotKey(hwnd, 20); Native.UnregisterHotKey(hwnd, 21); tray.Dispose(); settings?.Close(); savesWindow?.Close(); fodderWindow?.Close(); buildEditorWindow?.Close(); enchantWindow?.Close(); combatInspector?.Close(); stats.Close(); combatPreview.Close(); hud.Close(); closed = true; _ = Dispatcher.BeginInvoke(Close); }
    }
}
