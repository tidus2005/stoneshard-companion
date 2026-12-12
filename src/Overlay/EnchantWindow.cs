using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace StoneshardCompanion;

public sealed class EnchantWindow : Window
{
    private readonly MainWindow owner;
    private readonly bool previewMode;
    private LiveEnchantSnapshot? snapshot;
    private int? selectedItemId;
    private string? selectedAffixKey;
    private string poolFilter = "all";
    private bool working;

    private readonly Border safeBadge = new() { CornerRadius = new CornerRadius(4), Padding = new Thickness(9, 4, 9, 4), Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBlock safeBadgeText = new() { FontSize = 12, FontWeight = FontWeights.SemiBold };
    private readonly Border scrollBadge = new() { CornerRadius = new CornerRadius(4), Padding = new Thickness(9, 4, 9, 4), Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBlock scrollBadgeText = new() { FontSize = 12, FontWeight = FontWeights.SemiBold };
    private readonly Border lockBadge = new() { CornerRadius = new CornerRadius(4), Padding = new Thickness(9, 4, 9, 4), Visibility = Visibility.Collapsed };
    private readonly TextBlock lockBadgeText = new() { FontSize = 12, FontWeight = FontWeights.SemiBold };

    private readonly StackPanel itemList = new();
    private readonly TextBox searchBox = new() { Width = 200, Margin = new Thickness(0, 0, 10, 0), ToolTip = "按中文名或英文词条键搜索" };
    private readonly Dictionary<string, Button> poolButtons = [];
    private readonly Border blueWarningBanner = new()
    {
        Visibility = Visibility.Collapsed,
        Background = new SolidColorBrush(Color.FromRgb(64, 46, 22)),
        BorderBrush = new SolidColorBrush(Color.FromRgb(235, 179, 64)),
        BorderThickness = new Thickness(1.5),
        CornerRadius = new CornerRadius(5),
        Padding = new Thickness(12, 9, 12, 9),
        Margin = new Thickness(0, 0, 0, 10)
    };
    private readonly TextBlock blueWarningText = new() { TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(255, 217, 130)), FontSize = 12.5 };
    private readonly StackPanel affixSections = new();
    private readonly TextBlock selectionSummary = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Wheat, FontSize = 13 };
    private readonly TextBlock statusText = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Silver, FontSize = 12.5, Margin = new Thickness(0, 4, 0, 0) };
    private readonly Button preEnchantSnapshotButton = new() { Content = "附魔前快速快照（1卷轴手动SL）", Padding = new Thickness(12, 7, 12, 7) };
    private readonly Button refreshButton = new() { Content = "刷新装备", Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button applyButton = new() { Content = "确认定向附魔（消耗 2 卷轴）", Padding = new Thickness(16, 7, 16, 7), FontWeight = FontWeights.SemiBold };

    private static readonly Brush CardBg = new SolidColorBrush(Color.FromRgb(34, 31, 42));
    private static readonly Brush CardSelectedBg = new SolidColorBrush(Color.FromRgb(56, 48, 36));
    private static readonly Brush CardDisabledBg = new SolidColorBrush(Color.FromRgb(29, 27, 34));
    private static readonly Brush CardBorder = new SolidColorBrush(Color.FromRgb(76, 68, 90));
    private static readonly Brush CardSelectedBorder = new SolidColorBrush(Color.FromRgb(221, 201, 152));
    private static readonly Brush RareCardBg = new SolidColorBrush(Color.FromRgb(42, 34, 54));
    private static readonly Brush RareCardBorder = new SolidColorBrush(Color.FromRgb(138, 106, 178));
    private static readonly Brush CommonCardBg = new SolidColorBrush(Color.FromRgb(33, 35, 44));
    private static readonly Brush CommonCardBorder = new SolidColorBrush(Color.FromRgb(82, 88, 108));
    private static readonly Brush PillActiveBg = new SolidColorBrush(Color.FromRgb(74, 62, 42));
    private static readonly Brush PillActiveBorder = new SolidColorBrush(Color.FromRgb(221, 201, 152));
    private static readonly Brush PillIdleBg = new SolidColorBrush(Color.FromRgb(38, 35, 46));
    private static readonly Brush PillIdleBorder = new SolidColorBrush(Color.FromRgb(95, 88, 108));

    public EnchantWindow(MainWindow owner, LiveEnchantSnapshot? initialSnapshot = null)
    {
        this.owner = owner;
        previewMode = initialSnapshot is not null;
        snapshot = initialSnapshot;
        Title = $"定向附魔台 · 晶石助手 v{App.Version}";
        Width = 980;
        Height = 760;
        MinWidth = 820;
        MinHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(25, 23, 31));
        Foreground = Brushes.Gainsboro;
        FontFamily = new FontFamily("Microsoft YaHei UI");
        FontSize = 13;
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/StoneshardCompanion;component/PanelTheme.xaml", UriKind.Relative) });

        var root = new DockPanel { Margin = new Thickness(22) };
        Content = root;

        // Top Header
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var titleRow = new DockPanel();
        var titleBlock = new TextBlock { Text = "定向附魔台 · 原版规则保底", FontSize = 24, Foreground = Brushes.Wheat };
        titleRow.Children.Add(titleBlock);
        header.Children.Add(titleRow);

        var badges = new WrapPanel { Margin = new Thickness(0, 10, 0, 8) };
        safeBadge.Child = safeBadgeText;
        scrollBadge.Child = scrollBadgeText;
        lockBadge.Child = lockBadgeText;
        badges.Children.Add(safeBadge);
        badges.Children.Add(scrollBadge);
        badges.Children.Add(lockBadge);
        header.Children.Add(badges);

        var ruleBox = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(31, 29, 39)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(74, 66, 88)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(12, 8, 12, 8)
        };
        ruleBox.Child = new TextBlock
        {
            Text = "严格遵守原版附魔卷轴规则：仅从当前装备的原版合法词条池中定向抽取，保留原版数值区间，零诅咒风险、不污染独特装备。消耗 I 主背包 2 张附魔卷轴，自动执行「附魔前安全备份 → 事务加锁 → 定向附魔 → 校验 → 附魔后自动存档」。",
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.Silver,
            FontSize = 12,
            LineHeight = 19
        };
        header.Children.Add(ruleBox);

        // Bottom Footer
        var footer = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        var statusCard = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(30, 28, 37)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(72, 65, 86)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(12, 8, 12, 8)
        };
        var statusStack = new StackPanel();
        statusStack.Children.Add(selectionSummary);
        statusStack.Children.Add(new ScrollViewer { Content = statusText, MaxHeight = 76, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        statusCard.Child = statusStack;
        footer.Children.Add(statusCard);

        var actionBar = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        footer.Children.Add(actionBar);

        preEnchantSnapshotButton.ToolTip = "主背包只有 1 张卷轴、或想自行使用卷轴试运前，一键备份当前已落盘存档到「附魔前快照」分类，可随时回退。";
        AutomationProperties.SetName(preEnchantSnapshotButton, "附魔前快速快照");
        preEnchantSnapshotButton.Click += async (_, _) => await CreatePreEnchantSnapshotAsync();
        DockPanel.SetDock(preEnchantSnapshotButton, Dock.Left);
        actionBar.Children.Add(preEnchantSnapshotButton);

        var rightButtons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(rightButtons, Dock.Right);
        actionBar.Children.Add(rightButtons);

        refreshButton.Click += async (_, _) => await ReloadAsync();
        rightButtons.Children.Add(refreshButton);

        ToolTipService.SetShowOnDisabled(applyButton, true);
        AutomationProperties.SetName(applyButton, "确认定向附魔");
        applyButton.Click += async (_, _) => await ApplySelectedAsync();
        rightButtons.Children.Add(applyButton);

        // Main Split Area
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(340) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(body);

        // Left column: Equipment list
        var leftDock = new DockPanel();
        Grid.SetColumn(leftDock, 0);
        body.Children.Add(leftDock);

        var leftHeader = new TextBlock { Text = "1. 选择要附魔的装备（已装备 / I 主背包）", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.Wheat, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(leftHeader, Dock.Top);
        leftDock.Children.Add(leftHeader);

        leftDock.Children.Add(new ScrollViewer { Content = itemList, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });

        // Right column: Target Affixes grouped by Common 50% / Rare 50%
        var rightDock = new DockPanel();
        Grid.SetColumn(rightDock, 2);
        body.Children.Add(rightDock);

        var rightHeader = new TextBlock { Text = "2. 选择原版合法目标词条（按原版 50% / 50% 词条池分组）", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.Wheat, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(rightHeader, Dock.Top);
        rightDock.Children.Add(rightHeader);

        var filterRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(filterRow, Dock.Top);
        rightDock.Children.Add(filterRow);

        var searchHint = new Grid { Width = 200, Margin = new Thickness(0, 0, 10, 0) };
        searchBox.Width = 200;
        searchBox.Margin = new Thickness(0);
        var placeholder = new TextBlock { Text = "搜索词条（如 汲取 / 暴击 / 抗性）", Foreground = new SolidColorBrush(Color.FromRgb(135, 130, 150)), Margin = new Thickness(8, 5, 0, 0), IsHitTestVisible = false, FontSize = 12 };
        searchBox.TextChanged += (_, _) =>
        {
            placeholder.Visibility = string.IsNullOrEmpty(searchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            RenderAffixes();
        };
        searchHint.Children.Add(searchBox);
        searchHint.Children.Add(placeholder);
        filterRow.Children.Add(searchHint);

        foreach (var (key, label) in new[] { ("all", "全部合法"), ("rare", "稀有池 50%"), ("common", "常规池 50%") })
        {
            string k = key;
            var pill = new Button { Content = label, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0), FontSize = 12 };
            pill.Click += (_, _) => { poolFilter = k; UpdatePoolFilterVisuals(); RenderAffixes(); };
            poolButtons[k] = pill;
            filterRow.Children.Add(pill);
        }

        blueWarningBanner.Child = blueWarningText;
        DockPanel.SetDock(blueWarningBanner, Dock.Top);
        rightDock.Children.Add(blueWarningBanner);

        rightDock.Children.Add(new ScrollViewer { Content = affixSections, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });

        Closing += (_, e) => { if (working) e.Cancel = true; };
        UpdatePoolFilterVisuals();

        if (previewMode)
        {
            AutoSelectFirstEligible();
            statusText.Text = "已加载当前角色装备与原版合法附魔池。选择装备与目标词条后确认定向附魔。";
            RenderAll();
        }
        else
        {
            RenderAll();
            Loaded += async (_, _) => await ReloadAsync();
        }
    }

    public void SelectPreviewState(int? itemId, string? affixKey, string? statusOverride = null)
    {
        if (itemId.HasValue) selectedItemId = itemId;
        selectedAffixKey = affixKey;
        if (statusOverride is not null) statusText.Text = statusOverride;
        RenderAll();
    }

    private void AutoSelectFirstEligible()
    {
        if (snapshot is null) { selectedItemId = null; selectedAffixKey = null; return; }
        if (selectedItemId is int id && snapshot.Items.Any(x => x.Id == id)) return;
        var first = snapshot.Items.FirstOrDefault(x => x.Eligible && x.Equipped)
            ?? snapshot.Items.FirstOrDefault(x => x.Eligible)
            ?? snapshot.Items.FirstOrDefault();
        selectedItemId = first?.Id;
        selectedAffixKey = null;
    }

    private LiveEnchantItem? SelectedItem =>
        snapshot?.Items.FirstOrDefault(x => x.Id == selectedItemId);

    private void UpdatePoolFilterVisuals()
    {
        foreach (var (k, btn) in poolButtons)
        {
            bool active = k == poolFilter;
            btn.Background = active ? PillActiveBg : PillIdleBg;
            btn.BorderBrush = active ? PillActiveBorder : PillIdleBorder;
            btn.Foreground = active ? Brushes.Wheat : Brushes.Silver;
        }
    }

    private async Task ReloadAsync()
    {
        if (working || previewMode) return;
        working = true;
        refreshButton.IsEnabled = false;
        statusText.Foreground = Brushes.Silver;
        statusText.Text = "正在读取当前角色装备与附魔卷轴…";
        RenderAll();
        try
        {
            snapshot = await owner.ReadLiveEnchantAsync();
            AutoSelectFirstEligible();
            var item = SelectedItem;
            if (item is null || (selectedAffixKey is not null && !item.ResolvedLegalAffixes.Contains(selectedAffixKey, StringComparer.Ordinal)))
                selectedAffixKey = null;
            statusText.Foreground = Brushes.Silver;
            statusText.Text = $"已读取 {snapshot.Items.Length} 件装备（其中 {snapshot.Items.Count(x => x.Eligible)} 件符合原版附魔条件）。";
        }
        catch (Exception e)
        {
            snapshot = null;
            selectedItemId = null;
            selectedAffixKey = null;
            statusText.Foreground = Brushes.Tomato;
            statusText.Text = e.Message;
        }
        finally
        {
            working = false;
            refreshButton.IsEnabled = true;
            RenderAll();
        }
    }

    private async Task CreatePreEnchantSnapshotAsync()
    {
        if (working || previewMode) return;
        working = true;
        preEnchantSnapshotButton.IsEnabled = false;
        statusText.Foreground = Brushes.Wheat;
        statusText.Text = "正在创建「附魔前快速快照」…";
        try
        {
            var result = await owner.SnapshotPreEnchantAsync();
            statusText.Foreground = new SolidColorBrush(Color.FromRgb(132, 224, 160));
            statusText.Text = $"已保存附魔前快照：{System.IO.Path.GetFileName(result.Archive)}（{result.Files} 个文件校验通过）。如手动单卷轴附魔不满意，可在「存档管理 → 手动备份」一键回退。";
        }
        catch (Exception e)
        {
            statusText.Foreground = Brushes.Tomato;
            statusText.Text = "附魔前快照失败：" + e.Message;
        }
        finally
        {
            working = false;
            preEnchantSnapshotButton.IsEnabled = true;
            UpdateActionButtons();
        }
    }

    private async Task ApplySelectedAsync()
    {
        if (working || previewMode || snapshot is null) return;
        var before = snapshot;
        var item = SelectedItem;
        if (item is null || string.IsNullOrWhiteSpace(selectedAffixKey)) return;

        var request = new EnchantRequest(item.Id, selectedAffixKey);
        try { LiveEnchant.Validate(before, request); }
        catch (IOException e) { statusText.Foreground = Brushes.Tomato; statusText.Text = e.Message; return; }

        var info = LiveEnchant.FindAffix(selectedAffixKey);
        string affixLabel = info?.Display ?? LiveEnchant.AffixDisplayName(selectedAffixKey);
        string blueNotice = item.IsBlueRare
            ? "\n\n⚠ 特别警告：该装备为【蓝色稀有装备】！原版附魔会将其覆盖为绿色精良单词条装备，原有蓝色属性将被替换！"
            : "";

        var prompt = $"确认对「{item.CleanName}」执行定向附魔？\n\n" +
            $"目标词条：{affixLabel}\n" +
            $"原版数值：由游戏原版附魔函数生成，零诅咒风险\n" +
            $"消耗卷轴：{before.Cost} 张（{before.Scrolls} → {before.Scrolls - before.Cost}）\n" +
            $"安全闭环：先保存保险备份 → 事务加锁 → 定向附魔 → 校验 → 保存结果" +
            blueNotice;

        if (MessageBox.Show(this, prompt, item.IsBlueRare ? "蓝装覆盖二次确认 · 定向附魔" : "确认定向附魔",
            MessageBoxButton.YesNo, item.IsBlueRare ? MessageBoxImage.Warning : MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        working = true;
        refreshButton.IsEnabled = false;
        preEnchantSnapshotButton.IsEnabled = false;
        applyButton.IsEnabled = false;
        statusText.Foreground = Brushes.Gold;
        statusText.Text = "正在执行安全备份与定向附魔事务，请勿切出游戏或打开菜单…";
        try
        {
            string summary = await owner.ApplyLiveEnchantAsync(before, request);
            snapshot = await owner.ReadLiveEnchantAsync();
            AutoSelectFirstEligible();
            statusText.Foreground = new SolidColorBrush(Color.FromRgb(132, 224, 160));
            statusText.Text = summary;
        }
        catch (Exception e)
        {
            snapshot = null;
            statusText.Foreground = Brushes.Tomato;
            statusText.Text = e.Message;
        }
        finally
        {
            working = false;
            refreshButton.IsEnabled = true;
            preEnchantSnapshotButton.IsEnabled = true;
            RenderAll();
            Activate();
        }
    }

    private void RenderAll()
    {
        RenderBadges();
        RenderItems();
        RenderAffixes();
        UpdateActionButtons();
    }

    private void RenderBadges()
    {
        if (snapshot is null)
        {
            safeBadge.Background = new SolidColorBrush(Color.FromRgb(42, 39, 52));
            safeBadgeText.Foreground = Brushes.Silver;
            safeBadgeText.Text = "状态：等待读取运行中的角色";

            scrollBadge.Background = new SolidColorBrush(Color.FromRgb(42, 39, 52));
            scrollBadgeText.Foreground = Brushes.Silver;
            scrollBadgeText.Text = "附魔卷轴：—（定向需 2 张）";

            lockBadge.Visibility = Visibility.Collapsed;
            return;
        }

        if (snapshot.SafePlace)
        {
            safeBadge.Background = new SolidColorBrush(Color.FromRgb(26, 54, 40));
            safeBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(138, 232, 168));
            safeBadgeText.Text = string.IsNullOrWhiteSpace(snapshot.Place) ? "● 安全区 · 可附魔" : $"● 安全区 · {snapshot.Place}";
        }
        else
        {
            safeBadge.Background = new SolidColorBrush(Color.FromRgb(64, 30, 34));
            safeBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(255, 148, 140));
            safeBadgeText.Text = string.IsNullOrWhiteSpace(snapshot.Place) ? "▲ 非安全区 · 请回城镇或马车营地" : $"▲ 非安全区（{snapshot.Place}）· 请回城镇或马车营地";
        }

        bool enough = snapshot.Scrolls >= snapshot.Cost;
        scrollBadge.Background = enough ? new SolidColorBrush(Color.FromRgb(56, 48, 28)) : new SolidColorBrush(Color.FromRgb(64, 30, 34));
        scrollBadgeText.Foreground = enough ? new SolidColorBrush(Color.FromRgb(245, 212, 128)) : new SolidColorBrush(Color.FromRgb(255, 148, 140));
        scrollBadgeText.Text = $"附魔卷轴：{snapshot.Scrolls} 张（定向消耗 {snapshot.Cost} 张）";

        if (snapshot.Locked)
        {
            lockBadge.Visibility = Visibility.Visible;
            lockBadge.Background = new SolidColorBrush(Color.FromRgb(74, 24, 28));
            lockBadgeText.Foreground = Brushes.Tomato;
            lockBadgeText.Text = "■ 本次会话已锁定（上次异常）";
        }
        else
        {
            lockBadge.Visibility = Visibility.Collapsed;
        }
    }

    private void RenderItems()
    {
        itemList.Children.Clear();
        if (snapshot is null)
        {
            itemList.Children.Add(new TextBlock { Text = "请先进入游戏地图并连接助手，然后点击下方「刷新装备」。\n若只需 1 卷轴手动 SL，可直接点击左下角「附魔前快速快照」。", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Silver, Margin = new Thickness(4, 12, 4, 0) });
            return;
        }
        if (snapshot.Items.Length == 0)
        {
            itemList.Children.Add(new TextBlock { Text = "未在身上或 I 主背包检测到武器或护甲。", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Silver, Margin = new Thickness(4, 12, 4, 0) });
            return;
        }

        var ordered = snapshot.Items
            .OrderByDescending(x => x.Eligible)
            .ThenByDescending(x => x.Equipped)
            .ThenBy(x => x.Metatype, StringComparer.Ordinal)
            .ThenBy(x => x.CleanName, StringComparer.CurrentCulture);

        foreach (var item in ordered)
        {
            bool selected = item.Id == selectedItemId;
            var card = new Border
            {
                Background = !item.Eligible ? CardDisabledBg : selected ? CardSelectedBg : CardBg,
                BorderBrush = selected ? CardSelectedBorder : CardBorder,
                BorderThickness = new Thickness(selected ? 1.5 : 1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(11, 9, 11, 9),
                Margin = new Thickness(0, 0, 4, 8),
                Cursor = item.Eligible ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow,
                Opacity = item.Eligible ? 1.0 : 0.65
            };

            var stack = new StackPanel();
            var top = new DockPanel();
            var tagText = new TextBlock
            {
                Text = $"{(item.Equipped ? "已装备" : "主背包")} · {item.MetatypeLabel}",
                FontSize = 11,
                Foreground = item.Equipped ? new SolidColorBrush(Color.FromRgb(221, 201, 152)) : Brushes.Silver,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(tagText, Dock.Right);
            top.Children.Add(tagText);

            var nameColor = item.Quality switch
            {
                2 => new SolidColorBrush(Color.FromRgb(126, 224, 156)),
                3 => new SolidColorBrush(Color.FromRgb(120, 186, 255)),
                6 => new SolidColorBrush(Color.FromRgb(198, 144, 255)),
                _ => Brushes.Gainsboro
            };
            top.Children.Add(new TextBlock
            {
                Text = item.CleanName,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = nameColor,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            stack.Children.Add(top);

            string currentLine = string.IsNullOrWhiteSpace(item.CurrentAffix)
                ? $"品质：{item.QualityLabel} · 暂无附魔"
                : $"品质：{item.QualityLabel} · 当前：{LiveEnchant.FormatCurrentAffix(item.CurrentAffix, item.CurrentValue, item.CurrentSuffix)}";
            stack.Children.Add(new TextBlock { Text = currentLine, FontSize = 11.5, Foreground = Brushes.Silver, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap });

            if (!item.Eligible)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = "不可附魔：" + (string.IsNullOrWhiteSpace(item.Reason) ? "不符合原版条件" : item.Reason),
                    FontSize = 11.5,
                    Foreground = new SolidColorBrush(Color.FromRgb(235, 132, 128)),
                    Margin = new Thickness(0, 3, 0, 0),
                    TextWrapping = TextWrapping.Wrap
                });
            }
            else if (item.IsBlueRare)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = "⚠ 蓝装附魔后会覆盖为绿色单词条",
                    FontSize = 11.5,
                    Foreground = new SolidColorBrush(Color.FromRgb(245, 198, 92)),
                    Margin = new Thickness(0, 3, 0, 0)
                });
            }

            card.Child = stack;
            if (item.Eligible)
            {
                var captured = item;
                card.MouseLeftButtonDown += (_, _) =>
                {
                    if (working) return;
                    selectedItemId = captured.Id;
                    if (selectedAffixKey is not null && !captured.ResolvedLegalAffixes.Contains(selectedAffixKey, StringComparer.Ordinal))
                        selectedAffixKey = null;
                    RenderAll();
                };
            }
            itemList.Children.Add(card);
        }
    }

    private void RenderAffixes()
    {
        affixSections.Children.Clear();
        var item = SelectedItem;
        string? blueWarning = LiveEnchant.BlueItemWarning(item);
        if (blueWarning is not null)
        {
            blueWarningText.Text = blueWarning;
            blueWarningBanner.Visibility = Visibility.Visible;
        }
        else
        {
            blueWarningBanner.Visibility = Visibility.Collapsed;
        }

        if (snapshot is null || item is null)
        {
            affixSections.Children.Add(new TextBlock { Text = "请在左侧选择一件可附魔装备，查看其原版合法词条池。", Foreground = Brushes.Silver, Margin = new Thickness(4, 12, 4, 0) });
            return;
        }
        if (!item.Eligible)
        {
            affixSections.Children.Add(new TextBlock { Text = "当前所选装备不符合原版附魔条件：" + item.Reason, Foreground = Brushes.Tomato, Margin = new Thickness(4, 12, 4, 0), TextWrapping = TextWrapping.Wrap });
            return;
        }

        string query = searchBox.Text?.Trim() ?? "";
        var legalInfos = item.ResolvedLegalAffixes
            .Select(key => LiveEnchant.FindAffix(key) ?? new EnchantAffixInfo(key, LiveEnchant.AffixDisplayName(key), item.Metatype, false, 0, "", "其他"))
            .Where(a => string.IsNullOrEmpty(query) ||
                        a.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        a.Key.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        a.Category.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        var rarePool = legalInfos.Where(a => a.Rare).ToArray();
        var commonPool = legalInfos.Where(a => !a.Rare).ToArray();

        bool showRare = poolFilter is "all" or "rare";
        bool showCommon = poolFilter is "all" or "common";

        if (showRare && rarePool.Length > 0)
            AddAffixGroup($"稀有词条池（50% 总权重 · 单卷轴约 {LiveEnchant.VanillaRollChancePercent(item.Metatype, true):0.0}%）", rarePool, true, item);
        if (showCommon && commonPool.Length > 0)
            AddAffixGroup($"常规词条池（50% 总权重 · 单卷轴约 {LiveEnchant.VanillaRollChancePercent(item.Metatype, false):0.0}%）", commonPool, false, item);

        if (affixSections.Children.Count == 0)
            affixSections.Children.Add(new TextBlock { Text = "没有匹配的合法词条，请清空搜索关键词或切换词条池筛选。", Foreground = Brushes.Silver, Margin = new Thickness(4, 12, 4, 0) });
    }

    private void AddAffixGroup(string heading, EnchantAffixInfo[] affixes, bool rare, LiveEnchantItem item)
    {
        affixSections.Children.Add(new TextBlock
        {
            Text = heading,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = rare ? new SolidColorBrush(Color.FromRgb(218, 178, 255)) : new SolidColorBrush(Color.FromRgb(186, 206, 232)),
            Margin = new Thickness(0, affixSections.Children.Count == 0 ? 0 : 12, 0, 7)
        });

        var wrap = new WrapPanel();
        foreach (var affix in affixes)
        {
            bool selected = string.Equals(selectedAffixKey, affix.Key, StringComparison.Ordinal);
            bool isCurrent = string.Equals(item.CurrentAffix, affix.Key, StringComparison.Ordinal);
            var card = new Border
            {
                Width = 176,
                Margin = new Thickness(0, 0, 8, 8),
                Padding = new Thickness(10, 8, 10, 8),
                CornerRadius = new CornerRadius(5),
                Background = selected ? CardSelectedBg : rare ? RareCardBg : CommonCardBg,
                BorderBrush = selected ? CardSelectedBorder : rare ? RareCardBorder : CommonCardBorder,
                BorderThickness = new Thickness(selected ? 1.8 : 1),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = $"{affix.Name}（{affix.Key}）\n分类：{affix.Category}\n原版参考值：{affix.MagnitudeHint}\n权重分组：{affix.PoolLabel}"
            };

            var stack = new StackPanel();
            var top = new DockPanel();
            var valText = new TextBlock
            {
                Text = affix.MagnitudeHint,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = selected ? Brushes.Gold : rare ? new SolidColorBrush(Color.FromRgb(235, 198, 255)) : new SolidColorBrush(Color.FromRgb(166, 214, 186)),
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(valText, Dock.Right);
            top.Children.Add(valText);

            top.Children.Add(new TextBlock
            {
                Text = affix.Name,
                FontSize = 13,
                FontWeight = selected ? FontWeights.Bold : FontWeights.SemiBold,
                Foreground = selected ? Brushes.Wheat : Brushes.Gainsboro,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            stack.Children.Add(top);

            string sub = isCurrent ? $"{affix.Category} · 当前已有" : affix.Category;
            stack.Children.Add(new TextBlock
            {
                Text = sub,
                FontSize = 11,
                Foreground = isCurrent ? new SolidColorBrush(Color.FromRgb(245, 206, 110)) : Brushes.Silver,
                Margin = new Thickness(0, 3, 0, 0)
            });

            card.Child = stack;
            var capturedKey = affix.Key;
            card.MouseLeftButtonDown += (_, _) =>
            {
                if (working) return;
                selectedAffixKey = capturedKey;
                RenderAffixes();
                UpdateActionButtons();
            };
            wrap.Children.Add(card);
        }
        affixSections.Children.Add(wrap);
    }

    private void UpdateActionButtons()
    {
        int cost = snapshot?.Cost ?? LiveEnchant.DefaultScrollCost;
        applyButton.Content = $"确认定向附魔（消耗 {cost} 卷轴）";
        preEnchantSnapshotButton.IsEnabled = !working && !owner.Saves.Busy;

        var item = SelectedItem;
        if (snapshot is null)
        {
            selectionSummary.Text = "未读取装备数据 · 可先点击左侧「附魔前快速快照」备份当前进度";
            applyButton.IsEnabled = false;
            applyButton.ToolTip = "请先进入游戏地图并点击「刷新装备」";
            return;
        }

        if (item is null)
        {
            selectionSummary.Text = "请选择一件符合原版条件的装备";
            applyButton.IsEnabled = false;
            applyButton.ToolTip = "未选择装备";
            return;
        }

        if (string.IsNullOrWhiteSpace(selectedAffixKey))
        {
            selectionSummary.Text = $"已选装备：{item.CleanName}（{item.QualityLabel}） · 请在右侧选择目标词条";
            applyButton.IsEnabled = false;
            applyButton.ToolTip = "请先在右侧点选目标附魔词条";
            return;
        }

        var affixInfo = LiveEnchant.FindAffix(selectedAffixKey);
        string affixLabel = affixInfo?.Display ?? LiveEnchant.AffixDisplayName(selectedAffixKey);
        selectionSummary.Text = $"目标：{item.CleanName}  →  {affixLabel}（消耗 {snapshot.Cost} / 持有 {snapshot.Scrolls} 张附魔卷轴）";

        string? blockReason = null;
        if (working) blockReason = "操作正在进行中";
        else if (snapshot.Locked) blockReason = "本次游戏会话定向附魔已锁定，请先退出游戏并核对存档";
        else if (!snapshot.SafePlace) blockReason = "请回到城镇或马车营地再定向附魔";
        else if (snapshot.Scrolls < snapshot.Cost) blockReason = $"I 主背包附魔卷轴不足（当前 {snapshot.Scrolls}，需要 {snapshot.Cost}）；仅有 1 张卷轴时可使用左侧「附魔前快速快照」手动 SL";
        else if (!item.Eligible) blockReason = string.IsNullOrWhiteSpace(item.Reason) ? "该装备不可附魔" : item.Reason;
        else if (!item.ResolvedLegalAffixes.Contains(selectedAffixKey, StringComparer.Ordinal)) blockReason = "该词条不属于所选装备的合法词条池";

        applyButton.IsEnabled = blockReason is null;
        applyButton.ToolTip = blockReason ?? $"确认消耗 {snapshot.Cost} 张附魔卷轴，将「{item.CleanName}」定向附魔为「{affixLabel}」";
    }
}
