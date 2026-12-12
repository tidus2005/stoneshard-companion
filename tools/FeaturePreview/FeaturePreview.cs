using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;

namespace StoneshardCompanion;

// Inert host; never starts the real coordinator, game connection, input or personal saves.
public sealed class App : Application
{
    public static string Version => "0.3.37";
    public static bool UiTestMode => true;
    public static bool TestWindows => true;
}

public sealed class PreviewUpdater
{
    public string Status => "已是最新版本 v0.3.37（离线预览）";
    public Task CheckAsync(bool manual = false) => Task.CompletedTask;
}

public sealed class MainWindow : Window
{
    public UserPreferences Preferences { get; } = new() { ShowLabels = true, AutoWalkKeys = true, AutoDrink = true, AutoTorch = true, RememberSpeed = true, AutoBackupEnabled = true, AutoBackupKeepCount = 15, UnsavedReminderMinutes = 20, AutoLiveSaveMinutes = 0, DangerAlertSound = true };
    public CharacterTelemetry CharacterData { get; set; } = new();
    public SaveManagerService Saves { get; } = new(saveRoot: Path.Combine(Path.GetTempPath(), "Stoneshard-preview-absent", "StoneShard"), backupRoot: Path.Combine(Path.GetTempPath(), "Stoneshard-preview-absent", "Backups"));
    public PreviewUpdater Updater { get; } = new();
    public int PreferredSpeed { get; set; } = 2;
    public string Status { get; set; } = "已连接 · 所选 2× / 当前 2×";
    public bool IsGameConnected { get; set; } = true;
    public ConnectionIssueKind ConnectionIssue { get; set; } = ConnectionIssueKind.None;
    public string ConnectionHeadline { get; set; } = "已连接游戏（Bridge v27）";
    public string ConnectionDetail { get; set; } = "已连接 · 所选 2× / 当前 2×";
    public string ConnectionActionHint { get; set; } = "自动保险已开启（保留 15 份）· 快捷键 Ctrl+Alt+F5 立即存档";
    public bool CanRelaunchElevated => ConnectionIssue == ConnectionIssueKind.ElevationRequired;
    public double? MinutesSinceLastSave { get; set; }
    public string SaveStatus { get; set; } = "备份保存已落盘的进度";
    public string SupplyStatus { get; set; } = "饮水阈值 25% · 火把已点亮";
    public bool ExitRequested { get; set; }
    private (string Message, bool IsWarning)? toast;
    public void SetToast(string? message, bool isWarning = false) => toast = message is null ? null : (message, isWarning);
    public (string Message, bool IsWarning)? GetActiveAutoBackupToast() => toast;
    public string BuildDiagnosticReport() => $"晶石助手 v{App.Version} (Bridge v{EngineBridge.BridgeVersion})\n{ConnectionHeadline}\n{ConnectionDetail}\n{ConnectionActionHint}";
    public void Backup(bool latest) { }
    public SaveArchive? ResolveQuickBackup(IReadOnlyList<SaveArchive> archives) => QuickBackupSelection.Resolve(archives, Preferences.QuickRestoreArchive);
    public void ChangeBackupFolder(string folder) { }
    public Task SaveAsync(SaveOperation operation, string archive) => Task.CompletedTask;
    public void SavePreferences() { }
    public void OnAutoBackupPreferenceChanged() { }
    public void RelaunchAsAdministrator() { }
    public void OpenSettings() { }
    public void OpenSaves() { }
    public void OpenEnchant() { }
    public void OpenBuildEditor() { }
    public void OpenFodder() { }
    public void OpenJourneyChecklist() { }
    public void SaveNow() { }
    public void QuickRestore() { }
    public void Reset() { }
    public void ResetLayout() { }
    public void RequestExit() { }
    public void ToggleFold() { }
    public void ToggleLabels() { }
    public void ToggleWalkKeys() { }
    public void ToggleAutoVisor() { }
    public void ToggleAutoForage() { }
    public void ToggleAutoStow() { }
    public void ChooseSpeed(int speed) => PreferredSpeed = speed;
    public void Walk(int direction) { }
    public void RunAction(EngineCommand command) { }
    public void MakeFodder() { }
    public void ShowError(string message) { }
    public Task<string> CraftFodder() => Task.FromResult("离屏预览，不调用游戏");
    public Task<LiveEnchantSnapshot> ReadLiveEnchantAsync() => throw new IOException("离线预览模式");
    public Task<SaveResult> SnapshotPreEnchantAsync() => Task.FromResult(new SaveResult("Stoneshard-pre-enchant-preview.zip", 6, "0", null));
    public Task<string> ApplyLiveEnchantAsync(LiveEnchantSnapshot before, EnchantRequest request) => Task.FromResult("离线预览");
}

public static class FeaturePreview
{
    [STAThread]
    public static void Main(string[] args)
    {
        var app = new App();
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

        // Load Overlay App.xaml button/tooltip resources so HudWindow renders with authentic dark styling.
        string projectRoot = FindProjectRoot();
        string appXamlPath = Path.Combine(projectRoot, "src", "Overlay", "App.xaml");
        if (File.Exists(appXamlPath))
        {
            var source = XDocument.Load(appXamlPath);
            XNamespace ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
            var resources = new XElement(ns + "ResourceDictionary",
                new XAttribute(XNamespace.Xmlns + "x", "http://schemas.microsoft.com/winfx/2006/xaml"),
                source.Root!.Element(ns + "Application.Resources")!.Elements());
            app.Resources = (ResourceDictionary)XamlReader.Parse(resources.ToString());
        }

        string output = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine(projectRoot, "artifacts", "previews-v0337"));
        Directory.CreateDirectory(output);
        var owner = new MainWindow();

        // === Existing regression checks & previews ===
        var checklist = new JourneyChecklistWindow(owner); Export(checklist, "journey-checklist.png", 466, 650);
        var checklistChecks = Descendants((DependencyObject)checklist.Content).OfType<CheckBox>().ToArray();
        if (checklistChecks.Length != 8 || checklistChecks.Any(c => c.IsChecked == true)) throw new Exception("Fresh journey must require manual confirmation");
        checklistChecks[0].IsChecked = true;
        Descendants((DependencyObject)checklist.Content).OfType<Button>().Single(b => Equals(b.Content, "重新检查本次行旅")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        if (Descendants((DependencyObject)checklist.Content).OfType<CheckBox>().Any(c => c.IsChecked == true)) throw new Exception("Journey reset retained a stale confirmation");
        owner.Preferences.JourneyChecklist = "水源旁逐个补满饮水容器，保留每个原版操作的回合消耗\n为本次长途出行保留食材，不将珍贵食材误转成饲料";
        var customChecklist = new JourneyChecklistWindow(owner); Export(customChecklist, "journey-checklist-narrow.png", 340, 580);
        if (Descendants((DependencyObject)customChecklist.Content).OfType<CheckBox>().Count() != 2) throw new Exception("Custom checklist not reflected");

        owner.CharacterData = new()
        {
            At = Environment.TickCount64, Player = 123, FoodsComplete = true,
            Foods = [new("o_inv_blueberry", "蓝莓", 3, 7), new("o_inv_morel", "羊肚菌", 0, 2)],
            Stats = StatsCatalog.All.Select((d, i) => new StatReading(d.Key, i == 0 ? 15 : i == 10 ? 112.5 : 10 + i * .25, i == 10 ? 100 : null)).ToArray()
        };
        var stats = new StatsWindow(owner); stats.Refresh(owner.CharacterData); Export(stats, "stats-tall.png", 300, 850);
        var buttons = Descendants((DependencyObject)stats.Content).OfType<Button>().ToArray();
        buttons.Single(b => Equals(b.Content, "设为基线")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        owner.CharacterData.Stats = owner.CharacterData.Stats.Select(s => s with { Value = s.Key == "STR" ? s.Value - 2 : s.Value + 1.5 }).ToArray();
        stats.Refresh(owner.CharacterData);
        Export(stats, "stats-wide.png", 1000, 390); Export(stats, "stats-small.png", 250, 250);
        if (Descendants((DependencyObject)stats.Content).OfType<ComboBox>().Any()) throw new Exception("Unexpected category dropdown");
        if (Descendants((DependencyObject)stats.Content).OfType<Thumb>().Count(t => t.ToolTip?.ToString() == "拖动此角调整宽高") != 4) throw new Exception("Missing resize corners");
        if (!Descendants((DependencyObject)stats.Content).OfType<TextBlock>().Any(t => t.Text == "13（-2）")) throw new Exception("Baseline comparison not shown");
        var strengthText = Descendants((DependencyObject)stats.Content).OfType<TextBlock>().Single(t => t.Text == "13（-2）");
        if (((SolidColorBrush)strengthText.Inlines.OfType<System.Windows.Documents.Run>().Last().Foreground).Color != Color.FromRgb(255, 132, 135)) throw new Exception("Worse baseline delta must be red");
        owner.CharacterData.Stats = owner.CharacterData.Stats.Select(s => s with { Value = s.Key == "FMB" ? s.Value - 3 : s.Value }).ToArray();
        owner.CharacterData.Sources = [new("Weapon_Damage", 10, 1, "装备效果"), new("Weapon_Damage", -5, 2, "受伤状态")];
        owner.CharacterData.SourcesAvailable = true; stats.Refresh(owner.CharacterData);
        var fmb = Descendants((DependencyObject)stats.Content).OfType<TextBlock>().Single(t => t.Text.EndsWith("（-1.5 pp）"));
        if (((SolidColorBrush)fmb.Inlines.OfType<System.Windows.Documents.Run>().Last().Foreground).Color != Color.FromRgb(112, 220, 155)) throw new Exception("Lower fumble chance must be green");
        Export(stats, "stats-colored.png", 1000, 650);
        Export(new Window { Content = stats.BuildExplanation(StatsCatalog.All.Single(s => s.Key == "Weapon_Damage")) }, "stats-tooltip.png", 390, 460);

        var forage = new FodderWindow(owner); Export(forage, "forage-top.png", 754, 700);
        var groupRow = Descendants((DependencyObject)forage.Content).OfType<Grid>().Single(g => g.Children.OfType<CheckBox>().Any(c => c.ToolTip?.ToString() == "@edible_mushrooms"));
        if (groupRow.Children.OfType<TextBlock>().Single().Text != "2") throw new Exception("Shared mushroom count must sum edible inventory");
        var plus = Descendants(groupRow).OfType<RepeatButton>().Single(b => Equals(b.Content, "▲")); plus.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        if (owner.Preferences.ForageRules["@edible_mushrooms"].Keep != 1) throw new Exception("Quantity increment must save immediately");
        var minus = Descendants(groupRow).OfType<RepeatButton>().Single(b => Equals(b.Content, "▼")); minus.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); minus.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        if (owner.Preferences.ForageRules["@edible_mushrooms"].Keep != 0) throw new Exception("Quantity cannot go below zero");

        // Preferences backwards-compatibility & clamping checks (including v0.3.37 fields!)
        string configFixture = Path.Combine(Path.GetTempPath(), "Stoneshard-config-fixture-" + Guid.NewGuid().ToString("N"));
        try
        {
            string legacy = Path.Combine(configFixture, "old"), shared = Path.Combine(configFixture, "game", "StoneshardCompanion");
            Directory.CreateDirectory(legacy);
            File.WriteAllText(Path.Combine(legacy, "preferences.json"), "original");
            GameConfiguration.MigratePreferences(legacy, shared);
            if (File.ReadAllText(Path.Combine(shared, "preferences.json")) != "original") throw new Exception("Config migration failed");
            File.WriteAllText(Path.Combine(legacy, "preferences.json"), "old-version-change");
            GameConfiguration.MigratePreferences(legacy, shared);
            if (File.ReadAllText(Path.Combine(shared, "preferences.json")) != "original") throw new Exception("Existing shared config must win");
            string settingsFixture = Path.Combine(configFixture, "range.json");
            foreach (int threshold in new[] { 0, 80, 100 })
            {
                File.WriteAllText(settingsFixture, "{\"ForageDefaultsVersion\":1,\"DurabilityWarning\":" + threshold + "}");
                if (UserPreferences.Read(settingsFixture).DurabilityWarning != threshold) throw new Exception("Durability warning must preserve 0, 80 and 100 on reload");
            }
            File.WriteAllText(settingsFixture, "{\"ForageRules\":{\"o_inv_morel\":{\"Enabled\":true,\"Keep\":8}}}");
            if (UserPreferences.Read(settingsFixture).ForageRules["o_inv_morel"].Keep != 0 || !File.Exists(settingsFixture + ".before-zero-defaults")) throw new Exception("Initial reserve migration needs a backup and zero defaults");
            File.WriteAllText(settingsFixture, "{\"ForageDefaultsVersion\":1,\"ForageRules\":{\"o_inv_morel\":{\"Enabled\":true,\"Keep\":8}}}");
            var loaded = UserPreferences.Read(settingsFixture);
            if (loaded.ForageRules["o_inv_morel"].Keep != 8) throw new Exception("Later custom reserve must survive restart");
            if (!loaded.AutoBackupEnabled || loaded.AutoBackupKeepCount != 15 || loaded.UnsavedReminderMinutes != 20 || loaded.AutoLiveSaveMinutes != 0 || !loaded.DangerAlertSound)
                throw new Exception("v0.3.37 preferences backwards-compat defaults failed");
            File.WriteAllText(settingsFixture, "{\"ForageDefaultsVersion\":1,\"AutoBackupEnabled\":false,\"AutoBackupKeepCount\":999,\"UnsavedReminderMinutes\":-5,\"AutoLiveSaveMinutes\":15,\"DangerAlertSound\":false}");
            var clamped = UserPreferences.Read(settingsFixture);
            if (clamped.AutoBackupEnabled || clamped.AutoBackupKeepCount != 50 || clamped.UnsavedReminderMinutes != 0 || clamped.AutoLiveSaveMinutes != 15 || clamped.DangerAlertSound)
                throw new Exception("v0.3.37 preferences clamping failed");
        }
        finally
        {
            if (Directory.Exists(configFixture)) Directory.Delete(configFixture, true);
        }

        var scroll = Descendants((DependencyObject)forage.Content).OfType<ScrollViewer>().First();
        scroll.ScrollToVerticalOffset(520); Export(forage, "forage-middle.png", 754, 700);

        var save = new SaveWindow(owner);
        var list = Descendants((DependencyObject)save.Content).OfType<ListBox>().Single();
        var demoArchives = new SaveArchive[]
        {
            new("preview-auto-exit", "Stoneshard-auto-exitsave-2026-12-12_15-42-10.zip", new(2026, 12, 12, 15, 42, 10), 1245184, false, false),
            new("preview-pre-enchant", "Stoneshard-pre-enchant-2026-12-12_15-30-05.zip", new(2026, 12, 12, 15, 30, 5), 1241088, false, false),
            new("preview-manual-1", "Stoneshard-manual-2026-12-12_15-10-00.zip", new(2026, 12, 12, 15, 10, 0), 1236992, false, false),
            new("preview-auto-sess", "Stoneshard-auto-session-2026-12-12_14-55-00.zip", new(2026, 12, 12, 14, 55, 0), 1228800, false, false),
            new("preview-safety-1", "Stoneshard-before-restore-2026-12-12_14-20-00.zip", new(2026, 12, 12, 14, 20, 0), 1220608, true, false)
        };
        list.ItemsSource = demoArchives; list.SelectedIndex = 0;
        Export(save, "save-list.png", 860, 720);
        var restore = Descendants((DependencyObject)save.Content).OfType<Button>().Single(b => Equals(b.Content, "还原选中的备份")); restore.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Export(save, "save-confirm.png", 860, 720);
        var confirm = Descendants((DependencyObject)save.Content).OfType<Button>().Single(b => Equals(b.Content, "确认还原此备份"));
        if (confirm.TranslatePoint(new Point(), (UIElement)save.Content).Y >= list.TranslatePoint(new Point(), (UIElement)save.Content).Y) throw new Exception("Restore confirmation must stay above scrolling list");
        list.SelectAll(); Descendants((DependencyObject)save.Content).OfType<Button>().Single(b => Equals(b.Content, "删除所选…")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Export(save, "save-delete-check.png", 860, 720);
        if (!save.Topmost || !forage.Topmost) throw new Exception("Configuration must remain topmost");

        // === NEW v0.3.37 1080p-ready (2x DPI) Offscreen Visual Previews ===

        // 1. SaveWindow Crash Recovery Banner + Category Filter Pills
        var crashSave = new SaveWindow(owner);
        // Let the initial async ReloadHistory() finish on the absent preview directory before injecting demo state
        var settleDeadline = DateTime.UtcNow.AddSeconds(2);
        var loadingField = typeof(SaveWindow).GetField("loadingHistory", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        while ((bool)loadingField.GetValue(crashSave)! && DateTime.UtcNow < settleDeadline)
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Thread.Sleep(15);
        }
        var crashCandidate = new CrashRecoveryCandidate(
            demoArchives[0],
            "检测到角色 character_2 的退出档（exitsave_1）在读档后消失且未生成更新存档（可能发生闪退），最近自动保险备份可一键恢复。",
            "character_2",
            new DateTimeOffset(2026, 12, 12, 15, 42, 10, TimeSpan.FromHours(8)),
            "character_2/exitsave_1");
        var allArchivesField = typeof(SaveWindow).GetField("allArchives", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        allArchivesField.SetValue(crashSave, demoArchives);
        typeof(SaveWindow).GetMethod("ApplyFilter", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(crashSave, [demoArchives[0]]);
        // Cancel any in-flight async LoadPreview for synthetic paths so demo metadata stays clean.
        var previewGenField = typeof(SaveWindow).GetField("previewGeneration", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        previewGenField.SetValue(crashSave, (int)previewGenField.GetValue(crashSave)! + 1);
        var latestBlock = (TextBlock)typeof(SaveWindow).GetField("latest", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(crashSave)!;
        latestBlock.Text = $"最近备份：{demoArchives[0].Modified:yyyy-MM-dd HH:mm:ss} · [{demoArchives[0].Kind}] · {demoArchives[0].Name}";
        var quickBlock = (TextBlock)typeof(SaveWindow).GetField("quickTarget", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(crashSave)!;
        quickBlock.Text = $"★ 快速读档目标 · 手动备份 {demoArchives[2].Modified:yyyy-MM-dd HH:mm:ss}\n{demoArchives[2].Name}";
        var previewInfoBlock = (TextBlock)typeof(SaveWindow).GetField("previewInfo", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(crashSave)!;
        previewInfoBlock.Text = $"{demoArchives[0].Kind}\n游戏存档时间\n{demoArchives[0].Modified:MM-dd HH:mm:ss}\ncharacter_2/exitsave_1\nSHA256 校验完整，可随时安全还原。";
        typeof(SaveWindow).GetMethod("UpdateRecoveryBanner", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(crashSave, [crashCandidate]);
        ExportHiRes(crashSave, "save-crash-recovery.png", 920, 760);

        // 2. EnchantWindow: Weapon Lifesteal, Blue-Item Warning, and Armor HP
        string[] weaponAffixes = LiveEnchant.PoolForMetatype("Weapon").Select(a => a.Key).ToArray();
        string[] armorAffixes = LiveEnchant.PoolForMetatype("Armor").Select(a => a.Key).ToArray();
        var enchantSnap = new LiveEnchantSnapshot(
            "0123456789abcdef", true, "奥斯布鲁克 · 旅店", 5, 2, false,
            [
                new(104523, "精钢长剑", "o_inv_sword_steel", true, "Weapon", 2, "CRT", "精准", 3, true, "", weaponAffixes),
                new(104524, "骑士巨剑", "o_inv_greatsword_knight", false, "Weapon", 3, "Weapon_Damage", "残暴", 6, true, "", weaponAffixes),
                new(104525, "锁子重甲", "o_inv_armor_brigandine", true, "Armor", 1, "", "", 0, true, "", armorAffixes),
                new(104526, "猩红战斧（独特）", "o_inv_unique_axe", false, "Weapon", 6, "", "", 0, false, "独特装备不可附魔（原版规则）", [])
            ]);

        var enchantWeapon = new EnchantWindow(owner, enchantSnap);
        enchantWeapon.SelectPreviewState(104523, "Lifesteal", "已就绪：点击「确认定向附魔」将自动备份存档并消耗 2 张卷轴定向抽取「生命汲取 (+5%)」。");
        ExportHiRes(enchantWeapon, "enchant-weapon-lifesteal.png", 980, 760);

        var enchantBlue = new EnchantWindow(owner, enchantSnap);
        enchantBlue.SelectPreviewState(104524, "Lifesteal", "⚠ 注意：所选为蓝色稀有装备，定向附魔前请仔细阅读上方琥珀色覆盖警告。");
        ExportHiRes(enchantBlue, "enchant-blue-warning.png", 980, 760);

        var enchantArmor = new EnchantWindow(owner, enchantSnap);
        enchantArmor.SelectPreviewState(104525, "HP", "已就绪：护甲稀有池（50%/4 = 12.5%）支持生命上限、精力上限、生命恢复与能量恢复。");
        ExportHiRes(enchantArmor, "enchant-armor-hp.png", 980, 760);

        // 3. SettingsWindow: Elevation Required (Amber) + ModBranch VM (Red)
        var settingsElev = new SettingsWindow(owner);
        settingsElev.ApplyPreviewDiagnostic(
            connected: false,
            issue: ConnectionIssueKind.ElevationRequired,
            headline: "检测到游戏（PID 14820）以管理员权限运行",
            detail: "连接游戏失败（打开游戏进程 拒绝访问，错误码 5）：游戏可能正以管理员权限运行，当前助手权限不足。",
            actionHint: "请点击下方「以管理员身份重启助手」，或在游戏快捷方式属性中取消“以管理员身份运行”。",
            showElevate: true);
        ExportHiRes(settingsElev, "settings-elevation.png", 640, 820);

        var settingsMod = new SettingsWindow(owner);
        settingsMod.ApplyPreviewDiagnostic(
            connected: false,
            issue: ConnectionIssueKind.VirtualMachineModBranch,
            headline: "检测到 Mod / 测试分支（GameMaker VM）",
            detail: "检测到 GameMaker VM 数据包（非空 CODE，常见于 beta9425 / modbranch / MSL 模组版）。当前助手桥接仅适配 Steam 正式分支 0.9.4.25 的 YYC 原生版本，VM 分支运行机制不同无法直接连接；存档自动备份与历史管理无需连接游戏即可继续使用。",
            actionHint: "如需切回正式原版：在 Steam 右键 Stoneshard → 属性 → 测试版 → 选择“无”（切分支前请先备份存档，勿手动替换 data.win）。",
            showElevate: false);
        ExportHiRes(settingsMod, "settings-modbranch.png", 640, 820);

        // 4. HudWindow: Water Alert, Damage Alert, Unsaved Reminder, and Food Expiring (<12h)
        long now = Environment.TickCount64;
        CharacterTelemetry MakeTelemetry(Provision[] items) => new()
        {
            At = now, Player = 777,
            Stats = [new("HP", 92, 100), new("Hunger", 18, null), new("Thirsty", 14, null)],
            Journey = new()
            {
                Minutes = 420, Complete = true,
                Provisions = items,
                Equipment = [new("精钢长剑", 88, 100), new("锁子重甲", 76, 100)]
            }
        };
        Provision[] normalSupplies = [new("风干熏肉", 3, -18, 8, 42.0, false), new("皮水囊", 4, null, -25, null, true)];
        Provision[] expiringSupplies =
        [
            new("烤鹿肉串", 1, -24, 4, 2.5, false),
            new("鲜莓果派", 2, -16, -2, 8.0, false),
            new("风干熏肉", 3, -18, 8, 42.0, false),
            new("皮水囊", 4, null, -25, null, true)
        ];
        var normalTelemetry = MakeTelemetry(normalSupplies);
        var expiringTelemetry = MakeTelemetry(expiringSupplies);
        var baseState = new EngineState(0, 127, 60, 120, 2, 0, 0, 1920, 1080, 2600, 2600, 1300, 1300, 0, 1, 100, "", "", false, true, 1, 1, 2, 0, 0, 18, 14, 0, 0, 1920, 1080, 15, 1, 1, 4, now, true)
        {
            TorchCount = 2, WalkKeysEnabled = true, HighlightApplied = true, Telemetry = normalTelemetry
        };

        owner.Preferences.HungerPerHour = 4;
        owner.Preferences.ThirstPerHour = 5;

        var hudWater = new HudWindow(owner);
        owner.MinutesSinceLastSave = 4;
        hudWater.Update(baseState with { WalkState = 10, Multiplier = 1, PreferredMultiplier = 1, Telemetry = normalTelemetry }, true, 1001);
        ExportHiRes(hudWater, "hud-water-alert.png", 760, 268);

        var hudDamage = new HudWindow(owner);
        hudDamage.Update(baseState with { WalkState = 11, Multiplier = 1, PreferredMultiplier = 1, Telemetry = normalTelemetry }, true, 1002);
        ExportHiRes(hudDamage, "hud-damage-alert.png", 760, 268);

        var hudReminder = new HudWindow(owner);
        owner.MinutesSinceLastSave = 25.4;
        hudReminder.Update(baseState with { WalkState = 0, Telemetry = normalTelemetry }, true, 1003);
        ExportHiRes(hudReminder, "hud-unsaved-reminder.png", 760, 268);

        var hudFood = new HudWindow(owner);
        owner.MinutesSinceLastSave = 5;
        hudFood.Update(baseState with { WalkState = 0, Telemetry = expiringTelemetry }, true, 1004);
        // Verify expiring food sorting & <12h marking
        string foodTip = HudWindow.BuildProvisionsTooltip(
            new JourneyEstimator().Update(expiringTelemetry, 18, 14, 4, 5),
            expiringTelemetry.Journey.Provisions);
        if (!foodTip.Contains("保鲜预警") || foodTip.IndexOf("烤鹿肉串", StringComparison.Ordinal) > foodTip.IndexOf("鲜莓果派", StringComparison.Ordinal) || foodTip.IndexOf("鲜莓果派", StringComparison.Ordinal) > foodTip.IndexOf("风干熏肉", StringComparison.Ordinal))
            throw new Exception("Food expiry tooltip sorting or <12h warning check failed");
        // Composite HUD + Provisions Tooltip for a single crisp 1080p-ready showcase image
        var foodHudRoot = (FrameworkElement)hudFood.Content;
        hudFood.Content = null;
        var foodComposite = new StackPanel { Margin = new Thickness(14) };
        foodHudRoot.Height = 268;
        foodComposite.Children.Add(foodHudRoot);
        var tipBox = hudFood.BuildProvisionsTooltipPreview();
        tipBox.Margin = new Thickness(0, 12, 0, 0);
        foodComposite.Children.Add(tipBox);
        ExportHiRes(new Window { Content = foodComposite }, "hud-food-expiring.png", 790, 650);

        Console.WriteLine($"Offscreen previews (legacy + 10 new v0.3.37 hi-res states) exported to: {output}");

        void Export(Window window, string name, double w, double h) => RenderPng(window, name, w, h, scale: 1);
        void ExportHiRes(Window window, string name, double w, double h) => RenderPng(window, name, w, h, scale: 2);
        void RenderPng(Window window, string name, double w, double h, int scale)
        {
            var root = (FrameworkElement)window.Content;
            // Let Arrange inset root.Margin inside (0,0,w,h) without overflowing right/bottom edges.
            root.ClearValue(FrameworkElement.WidthProperty);
            root.ClearValue(FrameworkElement.HeightProperty);
            var host = new Grid { Width = w, Height = h, Background = new SolidColorBrush(Color.FromRgb(25, 23, 31)), Resources = window.Resources };
            if (window.FontFamily is not null) System.Windows.Documents.TextElement.SetFontFamily(host, window.FontFamily);
            if (window.Foreground is not null) System.Windows.Documents.TextElement.SetForeground(host, window.Foreground);
            System.Windows.Documents.TextElement.SetFontSize(host, window.FontSize);
            window.Content = null;
            host.Children.Add(root);
            host.Measure(new Size(w, h));
            host.Arrange(new Rect(0, 0, w, h));
            host.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Render);
            host.UpdateLayout();

            var canvas = new DrawingVisual();
            using (var d = canvas.RenderOpen())
            {
                d.DrawRectangle(new SolidColorBrush(Color.FromRgb(25, 23, 31)), null, new Rect(0, 0, w, h));
                d.DrawRectangle(new VisualBrush(host) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, w, h));
            }
            var image = new RenderTargetBitmap((int)(w * scale), (int)(h * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            image.Render(canvas);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using var f = File.Create(Path.Combine(output, name));
            png.Save(f);

            host.Children.Remove(root);
            window.Content = root;
        }
    }

    private static string FindProjectRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "Overlay", "App.xaml"))) return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var item in Descendants(VisualTreeHelper.GetChild(root, i))) yield return item;
    }
}
