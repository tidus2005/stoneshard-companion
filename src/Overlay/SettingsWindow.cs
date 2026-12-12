using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace StoneshardCompanion;

public sealed class SettingsWindow : Window
{
    private readonly MainWindow owner;
    private readonly Border statusCard = new()
    {
        CornerRadius = new CornerRadius(6),
        BorderThickness = new Thickness(1.5),
        Padding = new Thickness(14, 12, 14, 12),
        Margin = new Thickness(0, 0, 0, 12)
    };
    private readonly TextBlock statusBadge = new() { FontSize = 14, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Wheat, FontSize = 12.5, LineHeight = 19, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock statusHint = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Silver, FontSize = 12, LineHeight = 19, Margin = new Thickness(0, 5, 0, 0) };
    private readonly Button elevateButton = new()
    {
        Content = "以管理员身份重启助手",
        Padding = new Thickness(12, 6, 12, 6),
        Margin = new Thickness(0, 10, 8, 0),
        Background = new SolidColorBrush(Color.FromRgb(104, 78, 32)),
        BorderBrush = new SolidColorBrush(Color.FromRgb(235, 190, 92)),
        Foreground = Brushes.Wheat,
        FontWeight = FontWeights.SemiBold,
        Visibility = Visibility.Collapsed
    };
    private readonly Button copyDiagButton = new()
    {
        Content = "复制完整诊断信息",
        Padding = new Thickness(12, 6, 12, 6),
        Margin = new Thickness(0, 10, 8, 0)
    };
    private readonly TextBlock copyFeedback = new()
    {
        Foreground = new SolidColorBrush(Color.FromRgb(138, 224, 168)),
        FontSize = 12,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(4, 10, 0, 0),
        Visibility = Visibility.Collapsed
    };

    private readonly TextBlock updateStatus = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightGray, Margin = new Thickness(0, 8, 0, 0) };
    public void RefreshUpdate(string text) => updateStatus.Text = text;
    private readonly List<(CheckBox Control, Func<bool> Value)> checks = [];
    private readonly List<Action> optionRefreshers = [];

    private static readonly Brush GreenBg = new SolidColorBrush(Color.FromRgb(24, 48, 36));
    private static readonly Brush GreenBorder = new SolidColorBrush(Color.FromRgb(78, 186, 120));
    private static readonly Brush GreenBadge = new SolidColorBrush(Color.FromRgb(138, 232, 168));
    private static readonly Brush AmberBg = new SolidColorBrush(Color.FromRgb(56, 44, 22));
    private static readonly Brush AmberBorder = new SolidColorBrush(Color.FromRgb(230, 179, 75));
    private static readonly Brush AmberBadge = new SolidColorBrush(Color.FromRgb(255, 214, 120));
    private static readonly Brush RedBg = new SolidColorBrush(Color.FromRgb(58, 28, 32));
    private static readonly Brush RedBorder = new SolidColorBrush(Color.FromRgb(224, 98, 88));
    private static readonly Brush RedBadge = new SolidColorBrush(Color.FromRgb(255, 146, 138));
    private static readonly Brush IdleBg = new SolidColorBrush(Color.FromRgb(35, 33, 44));
    private static readonly Brush IdleBorder = new SolidColorBrush(Color.FromRgb(104, 96, 122));
    private static readonly Brush PillActiveBg = new SolidColorBrush(Color.FromRgb(74, 62, 42));
    private static readonly Brush PillActiveBorder = new SolidColorBrush(Color.FromRgb(221, 201, 152));
    private static readonly Brush PillIdleBg = new SolidColorBrush(Color.FromRgb(38, 35, 46));
    private static readonly Brush PillIdleBorder = new SolidColorBrush(Color.FromRgb(95, 88, 108));

    public void RefreshStatus(string text)
    {
        ApplyDiagnosticCard(
            owner.IsGameConnected,
            owner.ConnectionIssue,
            owner.ConnectionHeadline,
            string.IsNullOrWhiteSpace(owner.ConnectionDetail) ? text : owner.ConnectionDetail,
            owner.ConnectionActionHint,
            owner.CanRelaunchElevated);
        foreach (var c in checks) c.Control.IsChecked = c.Value();
        foreach (var refresh in optionRefreshers) refresh();
    }

    public void ApplyPreviewDiagnostic(
        bool connected,
        ConnectionIssueKind issue,
        string headline,
        string detail,
        string actionHint,
        bool showElevate = false)
    {
        ApplyDiagnosticCard(connected, issue, headline, detail, actionHint, showElevate);
    }

    private void ApplyDiagnosticCard(
        bool connected,
        ConnectionIssueKind issue,
        string headline,
        string detail,
        string actionHint,
        bool showElevate)
    {
        if (connected && issue == ConnectionIssueKind.None)
        {
            statusCard.Background = GreenBg;
            statusCard.BorderBrush = GreenBorder;
            statusBadge.Foreground = GreenBadge;
            statusBadge.Text = "● " + (string.IsNullOrWhiteSpace(headline) ? "已连接游戏" : headline);
        }
        else if (issue is ConnectionIssueKind.ElevationRequired or ConnectionIssueKind.RunningFromTempArchive or ConnectionIssueKind.StaleBridgeVersion)
        {
            statusCard.Background = AmberBg;
            statusCard.BorderBrush = AmberBorder;
            statusBadge.Foreground = AmberBadge;
            statusBadge.Text = "▲ " + (string.IsNullOrWhiteSpace(headline) ? "需要处理权限或启动方式" : headline);
        }
        else if (issue != ConnectionIssueKind.None)
        {
            statusCard.Background = RedBg;
            statusCard.BorderBrush = RedBorder;
            statusBadge.Foreground = RedBadge;
            statusBadge.Text = "■ " + (string.IsNullOrWhiteSpace(headline) ? "连接受阻" : headline);
        }
        else
        {
            statusCard.Background = IdleBg;
            statusCard.BorderBrush = IdleBorder;
            statusBadge.Foreground = Brushes.Wheat;
            statusBadge.Text = "◌ " + (string.IsNullOrWhiteSpace(headline) ? "等待游戏启动" : headline);
        }

        status.Text = detail;
        statusHint.Text = actionHint;
        statusHint.Visibility = string.IsNullOrWhiteSpace(actionHint) ? Visibility.Collapsed : Visibility.Visible;
        elevateButton.Visibility = showElevate || issue == ConnectionIssueKind.ElevationRequired ? Visibility.Visible : Visibility.Collapsed;
    }

    public SettingsWindow(MainWindow owner)
    {
        this.owner = owner;
        Title = $"晶石助手 v{App.Version} · 设置";
        Width = 600;
        Height = 820;
        MinWidth = 460;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(25, 23, 31));
        Foreground = Brushes.Wheat;
        FontFamily = new FontFamily("Microsoft YaHei UI");
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/StoneshardCompanion;component/PanelTheme.xaml", UriKind.Relative) });

        var panel = new StackPanel { Margin = new Thickness(24) };
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

        panel.Children.Add(new TextBlock { Text = $"行旅辅助 · v{App.Version}", FontSize = 24, Margin = new Thickness(0, 0, 0, 12) });

        // Top color-coded Connection Status Card
        var cardStack = new StackPanel();
        cardStack.Children.Add(statusBadge);
        cardStack.Children.Add(status);
        cardStack.Children.Add(statusHint);
        var cardActions = new WrapPanel();
        elevateButton.Click += (_, _) => owner.RelaunchAsAdministrator();
        copyDiagButton.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(owner.BuildDiagnosticReport());
                copyFeedback.Text = "已复制到剪贴板";
                copyFeedback.Visibility = Visibility.Visible;
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                owner.ShowError("剪贴板正在被占用，请稍后重试。");
            }
        };
        cardActions.Children.Add(elevateButton);
        cardActions.Children.Add(copyDiagButton);
        cardActions.Children.Add(copyFeedback);
        cardStack.Children.Add(cardActions);
        statusCard.Child = cardStack;
        panel.Children.Add(statusCard);

        // Quick Primary Actions
        var quickRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        AddQuick(quickRow, "立即存档 · Ctrl+Alt+F5", owner.SaveNow);
        AddQuick(quickRow, "存档管理", owner.OpenSaves);
        AddQuick(quickRow, "定向附魔台", owner.OpenEnchant);
        AddQuick(quickRow, "逐点退回", owner.OpenBuildEditor);
        AddQuick(quickRow, "出发清单", owner.OpenJourneyChecklist);
        panel.Children.Add(quickRow);

        // Save Safety & Hazard Alerts Section
        AddHeading("存档自动保险、未存档提醒与危险提示");
        Check("启用存档自动保险（启动游戏与每次存档变动后自动静默备份退出档/进度）",
            () => owner.Preferences.AutoBackupEnabled,
            v => { owner.Preferences.AutoBackupEnabled = v; owner.OnAutoBackupPreferenceChanged(); });
        Adjust("自动保险保留数量", SaveRetention.MinArchives, SaveRetention.MaxArchives, owner.Preferences.AutoBackupKeepCount,
            v => owner.Preferences.AutoBackupKeepCount = SaveRetention.ClampLimit((int)Math.Round(v)),
            " 份（超限时仅清理旧自动保险，绝不删除手动备份）");
        AddOptionPills(
            "未存档提醒阈值（超期在浮窗底部琥珀色提醒）",
            [(0, "关闭"), (10, "10 分钟"), (20, "20 分钟"), (30, "30 分钟"), (45, "45 分钟")],
            () => owner.Preferences.UnsavedReminderMinutes,
            v => owner.Preferences.UnsavedReminderMinutes = v);
        AddOptionPills(
            "安全空闲自动立即存档（默认关闭，需手动开启）",
            [(0, "关闭"), (10, "10 分钟"), (15, "15 分钟"), (20, "20 分钟"), (30, "30 分钟")],
            () => owner.Preferences.AutoLiveSaveMinutes,
            v => owner.Preferences.AutoLiveSaveMinutes = v);
        AddText("自动立即存档仅在「已进图、无菜单/对话框、非行走/采集、无敌对威胁、生命大于 0 且回合可用」时触发原版自动存档；战斗、移动或操作中绝不打断。", 12);
        Check("危险停步提示音（自动行走遇敌 / 检测到深水 / 生命下降紧急停步时响铃提示）",
            () => owner.Preferences.DangerAlertSound,
            v => owner.Preferences.DangerAlertSound = v);

        AddText("配置目录：" + UserPreferences.Folder, 12);
        AddHeading("定向附魔与逐点退回");
        Button("定向附魔台 · 2 卷轴原版词条池保底 / 1 卷轴手动 SL 快照", owner.OpenEnchant);
        Button("逐点退回 · 宝石与契约历练", owner.OpenBuildEditor);

        AddHeading("浮窗外观（即时生效）");
        Adjust("行旅辅助背景不透明度", 0, 100, owner.Preferences.HudOpacity * 100, v => owner.Preferences.HudOpacity = v / 100, "%");
        Check("行旅辅助显示边框", () => owner.Preferences.HudBorder, v => owner.Preferences.HudBorder = v);
        Adjust("属性面板背景不透明度", 0, 100, owner.Preferences.StatsOpacity * 100, v => owner.Preferences.StatsOpacity = v / 100, "%");
        Check("属性面板显示边框", () => owner.Preferences.StatsBorder, v => owner.Preferences.StatsBorder = v);
        Adjust("属性面板宽度", 250, 1800, owner.Preferences.StatsWidth, v => owner.Preferences.StatsWidth = v, " px");
        Adjust("属性面板高度", 200, 1400, owner.Preferences.StatsHeight, v => owner.Preferences.StatsHeight = v, " px");
        Adjust("属性文字大小", 10, 20, owner.Preferences.StatsFontSize, v => owner.Preferences.StatsFontSize = v, " px");
        AddText("0% 为透明背景，文字保持清晰；标题仍可拖动。全部／特别关注可进一步减少遮挡。");
        Adjust("装备耐久预警线", 0, 100, owner.Preferences.DurabilityWarning, v => owner.Preferences.DurabilityWarning = v, "%");
        Adjust("饥饿每游戏小时增长（0 = 实测）", 0, 20, owner.Preferences.HungerPerHour, v => owner.Preferences.HungerPerHour = v, " 个百分点");
        Adjust("口渴每游戏小时增长（0 = 实测）", 0, 20, owner.Preferences.ThirstPerHour, v => owner.Preferences.ThirstPerHour = v, " 个百分点");
        Check("自动更新（GitHub 正式版；游戏关闭后安装并重启）", () => owner.Preferences.AutoUpdate, v => owner.Preferences.AutoUpdate = v);
        updateStatus.Text = owner.Updater.Status;
        panel.Children.Add(updateStatus);
        Button("检查更新", () => _ = owner.Updater.CheckAsync(true));
        AddText("拖动面板顶部移动位置，拖动四角调整宽高，按钮随形状自动排列。位置与尺寸会保存；仅打开状态栏或物品栏时自动避让；主菜单、断线和退出游戏后仍保留备份入口。");
        Check("物品常显（移动、装备栏和切图后保持）", () => owner.Preferences.ShowLabels, v => owner.Preferences.ShowLabels = v);
        Check("方向键自动移动（沿人物所在行或列走到边缘）", () => owner.Preferences.AutoWalkKeys, v => owner.Preferences.AutoWalkKeys = v);
        AddText("九宫格的斜向键走到四个角点后停下，中心键走到地图中心。开启方向键自动移动后，轻按普通方向键沿人物当前行或列寻路到边缘；到达边缘后自动点击相邻出口切图。遇到敌人、深水海域或生命下降时自动急停并回落至 1× 速度。");
        Check("进入新地图时镜头自动居中", () => owner.Preferences.AutoCenter, v => owner.Preferences.AutoCenter = v);
        Check("下次启动游戏沿用倍率", () => owner.Preferences.RememberSpeed, v => { owner.Preferences.RememberSpeed = v; owner.Preferences.LastSpeed = owner.PreferredSpeed; });
        AddText("速度按钮点击即按正常 1× → 加速 2× → 急速 3× → 正常循环，不弹出菜单；三种图标对应三个档位。状态栏和背包打开时保持所选速度；暂停菜单、对话和大地图中暂回正常。");
        AddHeading("角色属性与饲料");
        AddText("战斗预览：鼠标悬停可见目标显示三栏信息，沿用原版攻击与技能快捷键。按住 Alt 展开；Ctrl+Alt+I 打开可滚动的完整数据快照。预测只适用于标明的普通近战模型，技能特效和部位伤害尚未适配。");
        Check("鼠标悬停目标时显示战斗预览（Alt 展开）", () => owner.Preferences.ShowCombatPreview, v => owner.Preferences.ShowCombatPreview = v);
        Check("左侧显示半透明角色属性面板", () => owner.Preferences.ShowStats, v => owner.Preferences.ShowStats = v);
        AddText("属性面板可拖动标题移动；全部／特别关注切换，悬停点星标保存关注。悬停数值查看原生基础值和来源；不可确认的来源不会伪造。打开游戏原生面板时自动避让。");
        Button("马车饲料：选择材料／一键制作", owner.OpenFodder);
        AddHeading("随时存档");
        AddText("不需要睡觉。停步并等待回合结算完成后，保存当前进度到原版自动存档；读档仍在游戏 Load 界面选择。保存前后保留备份，显示成功前会校验文件。自动存档槽位按游戏规则轮换。");
        AddHeading("战利品收纳");
        Check("自动收纳战利品到已装备背包", () => owner.Preferences.AutoStow, v => owner.Preferences.AutoStow = v);
        AddText("打开 I 物品栏及身上装备的背包后，停手约 1.2 秒开始整理。贵重战利品优先，小隔袋优先尝试，原版规则决定是否能放；食品、水、药品、医疗用品、任务物品及未识别物品保留在主物品栏。");
        AddHeading("自动补给");
        Check("自动喝水", () => owner.Preferences.AutoDrink, v => owner.Preferences.AutoDrink = v);
        var threshold = new TextBlock { Text = $"口渴达到 {owner.Preferences.DrinkThreshold:0}% 时喝水", Margin = new Thickness(0, 12, 0, 8) };
        panel.Children.Add(threshold);
        var slider = new Slider { Minimum = 10, Maximum = 80, TickFrequency = 5, IsSnapToTickEnabled = true, Value = owner.Preferences.DrinkThreshold };
        slider.ValueChanged += (_, _) => { owner.Preferences.DrinkThreshold = slider.Value; threshold.Text = $"口渴达到 {slider.Value:0}% 时喝水"; owner.SavePreferences(); };
        panel.Children.Add(slider);
        Check("自动火把：保持点亮，耗尽后选用随身备用火把", () => owner.Preferences.AutoTorch, v => owner.Preferences.AutoTorch = v);
        AddText("自动补给仅在前台、安全且空闲时执行；出现敌人、受伤、移动、菜单或加载时暂停。保留原版物品和回合消耗，操作未确认时暂停自动功能。");
        AddText("Ctrl + Alt + 1 / 2 / 3 / 4　选择速度\nCtrl + Alt + H　开合面甲\nCtrl + Alt + C / R　镜头居中 / 角色视角\nCtrl + Alt + L　物品常显\nCtrl + Alt + W / T　喝水 / 火把\nCtrl + Alt + 方向键　跨入对应方向的相邻地图\nCtrl + Alt + Home　角色走到地图中心\nCtrl + Alt + End　停止行走\nCtrl + Alt + F5　立即存档\nCtrl + Alt + B　一键备份已落盘进度\nCtrl + Alt + S　停止并恢复正常\nCtrl + Alt + O　隐藏 / 显示面板");
        Button("存档管理", owner.OpenSaves);
        Button("一键备份已落盘的存档", () => owner.Backup(false));
        Button("恢复默认面板位置与大小", owner.ResetLayout);
        Button("停止并恢复正常", owner.Reset);
        Button("退出助手", owner.RequestExit);
        AddText("图标：Game-icons.net · CC BY 3.0，作者与来源见随附 ATTRIBUTION.md。", 11);

        RefreshStatus(owner.Status);

        void AddHeading(string text) => panel.Children.Add(new TextBlock { Text = text, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Brushes.Wheat, Margin = new Thickness(0, 16, 0, 6) });
        void AddText(string text, int size = 13) => panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = size, LineHeight = 22, Margin = new Thickness(0, 8, 0, 6), Foreground = Brushes.LightGray });
        void Adjust(string label, double min, double max, double value, Action<double> change, string unit)
        {
            var caption = new TextBlock { Text = $"{label}：{value:0}{unit}", Margin = new Thickness(0, 10, 0, 4) };
            panel.Children.Add(caption);
            var control = new Slider { Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max), TickFrequency = 1, IsSnapToTickEnabled = true };
            panel.Children.Add(control);
            control.ValueChanged += (_, _) => { change(control.Value); caption.Text = $"{label}：{control.Value:0}{unit}"; owner.SavePreferences(); };
        }
        void AddOptionPills(string label, (int Value, string Label)[] options, Func<int> getValue, Action<int> setValue)
        {
            panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 12, 0, 6), Foreground = Brushes.Wheat });
            var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
            var pills = new List<(int Value, Button Button)>();
            void RefreshPills()
            {
                int current = getValue();
                foreach (var (val, btn) in pills)
                {
                    bool selected = val == current;
                    btn.Background = selected ? PillActiveBg : PillIdleBg;
                    btn.BorderBrush = selected ? PillActiveBorder : PillIdleBorder;
                    btn.Foreground = selected ? Brushes.Wheat : Brushes.Silver;
                }
            }
            foreach (var (val, text) in options)
            {
                int captured = val;
                var pill = new Button { Content = text, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 4), FontSize = 12 };
                pill.Click += (_, _) => { setValue(captured); owner.SavePreferences(); RefreshPills(); };
                pills.Add((captured, pill));
                row.Children.Add(pill);
            }
            optionRefreshers.Add(RefreshPills);
            RefreshPills();
            panel.Children.Add(row);
        }
        void AddQuick(Panel container, string title, Action action)
        {
            var b = new Button { Content = title, Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 6, 6) };
            b.Click += (_, _) => action();
            container.Children.Add(b);
        }
        void Button(string title, Action action)
        {
            var b = new Button { Content = title, Margin = new Thickness(0, 8, 0, 0) };
            b.Click += (_, _) => action();
            panel.Children.Add(b);
        }
        void Check(string text, Func<bool> value, Action<bool> change)
        {
            var check = new CheckBox { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, IsChecked = value(), Foreground = Brushes.Wheat, Margin = new Thickness(0, 10, 0, 0) };
            check.Click += (_, _) => { change(check.IsChecked == true); owner.SavePreferences(); };
            checks.Add((check, value));
            panel.Children.Add(check);
        }
    }
}
