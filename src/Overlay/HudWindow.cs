using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace StoneshardCompanion;

public sealed class HudWindow : Window
{
    private readonly MainWindow coordinator;
    private readonly Border surface;
    private readonly UniformGrid actions=new();
    private readonly List<(Button Button,FrameworkElement Icon,TextBlock Label,uint Capability)> cells=[];
    private readonly TextBlock[] values=new TextBlock[4];
    private readonly TextBlock footer=new(){FontSize=10,Foreground=Brushes.Silver,TextTrimming=TextTrimming.CharacterEllipsis};
    private readonly Button speed,drink,torch,labels,autoVisor,autoForage,autoStow;
    private readonly JourneyEstimator estimator=new();
    private readonly TextBlock provisions=new(){FontSize=11,Foreground=Brushes.Wheat,TextTrimming=TextTrimming.CharacterEllipsis};
    private readonly TextBlock equipment=new(){FontSize=11,Foreground=Brushes.Silver,TextTrimming=TextTrimming.CharacterEllipsis};
    private readonly Button exit=new(){Content="退出助手",FontSize=11,Padding=new Thickness(5,0,5,0),Margin=new Thickness(4,0,0,0),Focusable=false};
    private readonly Button walkKeys=new(){FontSize=11,Padding=new Thickness(5,0,5,0),Focusable=false,MinWidth=132};
    private readonly List<(Button Button,int Direction)> navigation=[];
    private bool walking;
    private int speedShown;
    private bool hasObservedWalkState;
    private uint lastWalkState;
    private long lastAlertSoundTick;
    private string latestProvisionsTooltip="";
    private nint handle;
    private double dpi=1,viewportWidth=1920,viewportHeight=1080;
    private int originX,originY;
    private bool dragging;
    private int openMenus;
    public bool IsInteracting=>dragging||openMenus>0;
    private Native.Point dragMouse;
    private Native.Point mouseDownPoint;
    private bool hasMouseDownPoint;
    private HudRect placement,dragStart;
    private static readonly Brush Muted=new SolidColorBrush(Color.FromRgb(170,167,181));
    private static readonly Brush Active=new SolidColorBrush(Color.FromRgb(221,201,152));
    private static readonly Brush ToastBrush=new SolidColorBrush(Color.FromRgb(138,224,168));
    private static readonly Geometry EnchantGlyph=CreateEnchantGlyph();
    private static Geometry CreateEnchantGlyph()
    {
        var g=Geometry.Parse("M 12,1 L 14.8,8.5 L 22,12 L 14.8,15.5 L 12,23 L 9.2,15.5 L 2,12 L 9.2,8.5 Z M 19,2 L 20,4.5 L 22.5,5.5 L 20,6.5 L 19,9 L 18,6.5 L 15.5,5.5 L 18,4.5 Z");
        g.Freeze();
        return g;
    }
    public HudWindow(MainWindow owner)
    {
        coordinator=owner;Title="晶石助手 · 游戏增强";Width=HudGeometry.DefaultWidth;Height=HudGeometry.DefaultHeight;
        WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;AllowsTransparency=true;Background=Brushes.Transparent;
        Topmost=true;ShowInTaskbar=App.TestWindows;ShowActivated=false;FontFamily=new FontFamily("Microsoft YaHei UI");UseLayoutRounding=true;SnapsToDevicePixels=true;
        var root=new Grid();Content=root;
        var body=new Grid{Margin=new Thickness(10)};
        foreach(var h in new[]{new GridLength(HudGeometry.HeaderHeight),new GridLength(26),new GridLength(1,GridUnitType.Star),new GridLength(18),new GridLength(18),new GridLength(18)})body.RowDefinitions.Add(new RowDefinition{Height=h});
        surface=new Border{Child=body,BorderBrush=new SolidColorBrush(Color.FromRgb(109,96,116))};root.Children.Add(surface);ApplyAppearance();
        var grip=MakeThumb(HudCorner.Move,Cursors.SizeAll);
        grip.Template=TextThumbTemplate("⋮⋮   行旅辅助",false);grip.ToolTip="拖动此处移动面板；拖动四角改变大小";
        var settingsButton=new Button{Content="设置",FontSize=11,Padding=new Thickness(4,0,4,0),Focusable=false,ToolTip="打开总控设置：面板外观、自动功能与存档"};settingsButton.Click+=(_,_)=>owner.OpenSettings();AutomationProperties.SetName(settingsButton,"打开总控设置");
        var header=new DockPanel();DockPanel.SetDock(exit,Dock.Right);header.Children.Add(exit);DockPanel.SetDock(settingsButton,Dock.Right);header.Children.Add(settingsButton);DockPanel.SetDock(walkKeys,Dock.Right);header.Children.Add(walkKeys);header.Children.Add(grip);body.Children.Add(header);
        AutomationProperties.SetName(exit,"退出助手");exit.ToolTip="完全退出助手并停止辅助功能；存档操作中会等待完成后退出";exit.Click+=(_,_)=>owner.RequestExit();
        AutomationProperties.SetName(walkKeys,"方向键自动移动");walkKeys.Click+=(_,_)=>owner.ToggleWalkKeys();
        var stats=new UniformGrid{Columns=4};Grid.SetRow(stats,1);body.Children.Add(stats);
        string[] names=["饥饿","口渴","疼痛","迷醉"],icons=["meat","water-flask","broken-heart","poison-bottle"];
        for(int i=0;i<4;i++){
            var stat=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,ToolTip=names[i]};
            stat.Children.Add(HudIcon.Create(icons[i],16));values[i]=new TextBlock{Text="—",FontSize=12,Foreground=Muted,Margin=new Thickness(4,0,0,0)};stat.Children.Add(values[i]);stats.Children.Add(stat);
        }
        var actionArea=new Grid();Grid.SetRow(actionArea,2);body.Children.Add(actionArea);
        actionArea.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(HudGeometry.NavigationSize+HudGeometry.NavigationGap)});
        actionArea.ColumnDefinitions.Add(new ColumnDefinition());
        var compass=new Grid{Width=HudGeometry.NavigationSize,Height=HudGeometry.NavigationSize,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center};
        for(int i=0;i<3;i++){compass.RowDefinitions.Add(new RowDefinition());compass.ColumnDefinitions.Add(new ColumnDefinition());}
        foreach(var (direction,symbol,name,row,column) in new[]{(6,"↖","走到左上角",0,0),(1,"↑","向上跨图",0,1),(7,"↗","走到右上角",0,2),(3,"←","向左跨图",1,0),(5,"◎","走到地图中心",1,1),(4,"→","向右跨图",1,2),(8,"↙","走到左下角",2,0),(2,"↓","向下跨图",2,1),(9,"↘","走到右下角",2,2)}){
            var button=new Button{Content=symbol,FontSize=22,Padding=new Thickness(0),Margin=new Thickness(1),ToolTip=name};
            AutomationProperties.SetName(button,name);button.Click+=(_,_)=>coordinator.Walk(direction);
            Grid.SetRow(button,row);Grid.SetColumn(button,column);compass.Children.Add(button);navigation.Add((button,direction));
        }
        actionArea.Children.Add(compass);Grid.SetColumn(actions,1);actionArea.Children.Add(actions);
        Add("visored-helm","面甲","开合面甲 · Ctrl+Alt+H",4,()=>owner.RunAction(EngineCommand.Visor));
        autoVisor=Add("visored-helm","自动面罩","遇敌关闭，安全时打开；手动开合会关闭自动模式",4,owner.ToggleAutoVisor);
        drink=Add("water-flask","喝水","一键喝水 · 右键设置自动喝水",16,()=>owner.RunAction(EngineCommand.Drink));
        torch=Add("torch","火把","切换火把 · 右键设置自动保持点亮",32,()=>owner.RunAction(EngineCommand.Torch));
        labels=Add("eye-shield","常显","物品与容器常显 · Ctrl+Alt+L",0,owner.ToggleLabels);
        Add("eye-target","地图中心","人物走向中心；中心被挡时向外顺时针寻找可达空格 · Ctrl+Alt+Home",2,()=>owner.Walk(5));
        Add("crosshair","角色视角","镜头回到角色 · Ctrl+Alt+R",2,()=>owner.RunAction(EngineCommand.Player));
        speed=Add("speed-normal","1×","正常 → 加速 2× → 急速 3×，点击直接切换",0,()=>owner.ChooseSpeed(SpeedControl.Next(owner.PreferredSpeed)));
        Add("save-backup","快速备份","保留已落盘的存档，并记为快速读档目标；请先在游戏内保存",0,()=>owner.Backup(false));
        Add("save-history","存档","查看历史备份与还原",0,owner.OpenSaves);
        Add("gears","设置","设置与快捷键",0,owner.OpenSettings);
        Add("pause-button","停止","停止行走、加速、常显和自动补给 · Ctrl+Alt+S",0,owner.Reset);
        Add("return-arrow","收起","隐藏面板 · Ctrl+Alt+O 恢复",0,owner.ToggleFold);
        autoForage=Add("gears","自动采集","按配置自动拾取与采集 · 右键配置种类和共享数量",0,owner.ToggleAutoForage);
        var collectionMenu=new ContextMenu();var collectionSettings=new MenuItem{Header="采集与剥取配置"};collectionSettings.Click+=(_,_)=>owner.OpenFodder();collectionMenu.Items.Add(collectionSettings);autoForage.ContextMenu=collectionMenu;
        var fodder=Add("meat","饲料","一键制作勾选材料 · 右键选择材料",2,owner.MakeFodder);
        var fodderMenu=new ContextMenu();var configure=new MenuItem{Header="选择饲料材料"};configure.Click+=(_,_)=>owner.OpenFodder();fodderMenu.Items.Add(configure);fodder.ContextMenu=fodderMenu;
        AddSupplyMenu(drink,true);AddSupplyMenu(torch,false);
        Add("return-arrow","快速读档","还原最近一次手动备份；先查看目标与确认，不受 latest 快照影响",0,owner.QuickRestore);
        autoStow=Add("gears","自动收纳","打开 I 和装备的背包后自动收纳战利品",0,owner.ToggleAutoStow);
        Add("gears","逐点退回","消耗宝石与历练机会退回属性或技能点，再在原版界面重新分配",0,owner.OpenBuildEditor);
        Add("save-backup","立即存档","保存当前游戏进度 · Ctrl+Alt+F5；从游戏原版 Load → 自动存档读取",2,owner.SaveNow);
        AddCustom(new System.Windows.Shapes.Path{Data=EnchantGlyph,Fill=new SolidColorBrush(Color.FromRgb(212,188,238)),Stretch=Stretch.Uniform,Width=23,Height=23,IsHitTestVisible=false},"附魔","定向附魔台：消耗 2 张附魔卷轴按原版词条池定向附魔，支持 1 卷轴手动 SL 快速快照",0,owner.OpenEnchant);
        actions.Children.Clear();
        foreach(int i in new[]{18,13,16,0,1,2,3,4,5,6,7,8,15,9,14,17,19,10,11,12})actions.Children.Add(cells[i].Button);
        Grid.SetRow(provisions,3);body.Children.Add(provisions);Grid.SetRow(equipment,4);body.Children.Add(equipment);
        var footerRow=new DockPanel();Grid.SetRow(footerRow,5);body.Children.Add(footerRow);
        var version=new TextBlock{Text=$"v{App.Version}",FontSize=10,Foreground=Muted,Margin=new Thickness(8,0,0,0),VerticalAlignment=VerticalAlignment.Center};
        DockPanel.SetDock(version,Dock.Right);footerRow.Children.Add(version);footerRow.Children.Add(footer);
        foreach(var (corner,h,v,cursor) in new[]{
            (HudCorner.TopLeft,HorizontalAlignment.Left,VerticalAlignment.Top,Cursors.SizeNWSE),
            (HudCorner.TopRight,HorizontalAlignment.Right,VerticalAlignment.Top,Cursors.SizeNESW),
            (HudCorner.BottomLeft,HorizontalAlignment.Left,VerticalAlignment.Bottom,Cursors.SizeNESW),
            (HudCorner.BottomRight,HorizontalAlignment.Right,VerticalAlignment.Bottom,Cursors.SizeNWSE)}){
            var thumb=MakeThumb(corner,cursor);thumb.Width=14;thumb.Height=14;thumb.HorizontalAlignment=h;thumb.VerticalAlignment=v;
            thumb.Template=TextThumbTemplate("◆",true);thumb.ToolTip="拖动调整面板宽高，内容自动排列";root.Children.Add(thumb);
        }
        actions.SizeChanged+=(_,_)=>Reflow();
        SourceInitialized+=(_,_)=>{
            handle=new WindowInteropHelper(this).Handle;long style=Native.GetWindowLongPtr(handle,-20).ToInt64();
            Native.SetWindowLongPtr(handle,-20,(nint)(App.TestWindows?(style|0x08000000)&~0x80L:style|0x08000000|0x80));
            HwndSource.FromHwnd(handle).AddHook((nint h,int msg,nint w,nint l,ref bool done)=>{
                if(msg==0x201){
                    // Use the queued mouse-down coordinates, not the cursor's
                    // later position when WPF processes a fast drag.
                    mouseDownPoint=new Native.Point{X=(short)((long)l&0xffff),Y=(short)(((long)l>>16)&0xffff)};
                    hasMouseDownPoint=Native.ClientToScreen(h,ref mouseDownPoint);
                }
                if(msg==0x21){done=true;return 3;}return 0;
            });
        };
    }
    public void ApplyAppearance(){surface.Background=new SolidColorBrush(Color.FromArgb((byte)Math.Round(coordinator.Preferences.HudOpacity*255),24,23,30));surface.BorderThickness=new Thickness(coordinator.Preferences.HudBorder?2:0);}
    private static ControlTemplate TextThumbTemplate(string text,bool corner)
    {
        var border=new FrameworkElementFactory(typeof(Border));border.SetValue(Border.BackgroundProperty,Brushes.Transparent);
        var label=new FrameworkElementFactory(typeof(TextBlock));label.SetValue(TextBlock.TextProperty,text);label.SetValue(TextBlock.ForegroundProperty,Muted);label.SetValue(TextBlock.FontSizeProperty,corner?9.0:11.0);label.SetValue(TextBlock.VerticalAlignmentProperty,VerticalAlignment.Center);
        border.AppendChild(label);return new ControlTemplate(typeof(Thumb)){VisualTree=border};
    }
    private Thumb MakeThumb(HudCorner corner,Cursor cursor)
    {
        var thumb=new Thumb{Cursor=cursor,Focusable=false};
        thumb.DragStarted+=(_,_)=>{dragging=true;dragStart=placement;if(hasMouseDownPoint)dragMouse=mouseDownPoint;else Native.GetCursorPos(out dragMouse);hasMouseDownPoint=false;if(App.UiTestMode)UserPreferences.Log($"drag-start {corner} {placement}");};
        void ApplyDrag(){
            if(!Native.GetCursorPos(out var mouse))return;
            placement=HudGeometry.Drag(dragStart,corner,(mouse.X-dragMouse.X)/dpi,(mouse.Y-dragMouse.Y)/dpi,viewportWidth,viewportHeight);ApplyPlacement();
        }
        thumb.DragDelta+=(_,_)=>ApplyDrag();
        thumb.DragCompleted+=(_,e)=>{if(e.Canceled){placement=dragStart;ApplyPlacement();}else ApplyDrag();dragging=false;SavePlacement();if(App.UiTestMode)UserPreferences.Log($"drag-end {corner} {placement}");};
        return thumb;
    }
    private Button Add(string icon,string label,string tooltip,uint capability,Action callback)=>
        AddCustom(HudIcon.Create(icon,23),label,tooltip,capability,callback);
    private Button AddCustom(FrameworkElement visual,string label,string tooltip,uint capability,Action callback)
    {
        var content=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        var caption=new TextBlock{Text=label,Margin=new Thickness(5,0,0,0),VerticalAlignment=VerticalAlignment.Center};
        content.Children.Add(visual);content.Children.Add(caption);
        var button=new Button{Content=content,ToolTip=tooltip,Padding=new Thickness(1),Margin=new Thickness(1)};
        AutomationProperties.SetName(button,label);button.Click+=(_,_)=>callback();actions.Children.Add(button);cells.Add((button,visual,caption,capability));return button;
    }
    private void Reflow()
    {
        var grid=HudGeometry.Grid(actions.ActualWidth,actions.ActualHeight,cells.Count);actions.Columns=grid.Columns;actions.Rows=grid.Rows;
        foreach(var cell in cells){cell.Icon.Width=cell.Icon.Height=Math.Clamp(grid.CellHeight-18,12,30);cell.Label.Visibility=grid.CellWidth>=80?Visibility.Visible:Visibility.Collapsed;cell.Label.FontSize=grid.CellWidth<100?11:12;}
        cells.First(c=>c.Button==speed).Icon.Visibility=Visibility.Visible;
        var forageCell=cells.First(c=>c.Button==autoForage);
        forageCell.Icon.Visibility=Visibility.Collapsed;forageCell.Label.Visibility=Visibility.Visible;
        forageCell.Label.Margin=new Thickness(0);forageCell.Label.FontSize=11;
        var stowCell=cells.First(c=>c.Button==autoStow);
        stowCell.Icon.Visibility=Visibility.Collapsed;stowCell.Label.Visibility=Visibility.Visible;
        stowCell.Label.Margin=new Thickness(0);stowCell.Label.FontSize=11;
    }
    private void AddSupplyMenu(Button button,bool water)
    {
        var menu=new ContextMenu();var option=new MenuItem{Header=water?"自动喝水":"自动保持火把点亮",IsCheckable=true};
        menu.Opened+=(_,_)=>{openMenus++;option.IsChecked=water?coordinator.Preferences.AutoDrink:coordinator.Preferences.AutoTorch;};menu.Closed+=(_,_)=>openMenus=Math.Max(0,openMenus-1);
        option.Click+=(_,_)=>{if(water)coordinator.Preferences.AutoDrink=option.IsChecked;else coordinator.Preferences.AutoTorch=option.IsChecked;coordinator.SavePreferences();};menu.Items.Add(option);
        var settings=new MenuItem{Header="补给设置与阈值"};settings.Click+=(_,_)=>coordinator.OpenSettings();menu.Items.Add(settings);button.ContextMenu=menu;
    }
    private int estimatePid;
    public void Update(EngineState? state,bool foreground,int gamePid)
    {
        if(estimatePid!=gamePid){estimatePid=gamePid;estimator.Reset();}
        autoVisor.Background=coordinator.Preferences.AutoVisor?Active:Brushes.Transparent;
        ((System.Windows.Shapes.Path)cells.First(c=>c.Button==autoVisor).Icon).Fill=coordinator.Preferences.AutoVisor?Brushes.Black:Muted;
        autoVisor.ToolTip=$"自动面罩：{(coordinator.Preferences.AutoVisor?"开":"关")} · 遇敌关闭，安全时打开；手动开合会关闭自动模式";
        AutomationProperties.SetName(autoVisor,$"自动面罩：{(coordinator.Preferences.AutoVisor?"开":"关")}");
        exit.Content=coordinator.ExitRequested?"等待退出":"退出助手";exit.IsEnabled=!coordinator.ExitRequested;
        Native.GetWindowThreadProcessId(Native.GetForegroundWindow(),out var foregroundPid);
        bool ownedForeground=foregroundPid==Environment.ProcessId;
        bool usable=state is {Ready:true,Fresh:true,SceneReady:true,UiFlags:0}&&(foreground||ownedForeground);
        foreach(var cell in cells)cell.Button.IsEnabled=cell.Capability==0||usable&&(state!.Capabilities&cell.Capability)!=0;
        drink.IsEnabled=torch.IsEnabled=usable;
        bool current=state is {Ready:true,Fresh:true,SceneReady:true};
        bool keysWanted=coordinator.Preferences.AutoWalkKeys;
        bool keysActive=keysWanted&&state is {Ready:true,Fresh:true,SceneReady:true,WalkKeysEnabled:true}&&foreground&&(state.UiFlags&~8u)==0;
        walkKeys.Content=keysWanted?(keysActive?"方向键自动移动：开":"方向键自动移动：待命"):"方向键自动移动：关";
        walkKeys.Foreground=keysActive?Active:Muted;walkKeys.BorderBrush=keysWanted?Active:Muted;
        walkKeys.ToolTip="开启后轻按 ↑ ↓ ← →；同时按两方向键（例如 ↑＋←）斜向行走。到达边缘后自动点击相邻出口切图。\n途中再按方向键停步；长按不重复。仅游戏前台生效，面板内保留原按键操作。\n关闭开关会停止本模式的行走。";
        double[] readings=[state?.Hunger??double.NaN,state?.Thirst??double.NaN,state?.Pain??double.NaN,state?.Intoxication??double.NaN];
        for(int i=0;i<4;i++){bool valid=current&&(state!.VitalValid&(1u<<i))!=0&&double.IsFinite(readings[i]);values[i].Text=valid?$"{readings[i]:0}%":"—";}
        cells[0].Button.ToolTip=!current?"等待进入游戏":state!.VisorState<0?"当前头盔没有可开合面甲":state.VisorState==1?"面甲已打开 · 点击关闭":"面甲已关闭 · 点击打开";
        cells[2].Label.Text=current?$"水 {state!.WaterUses}":"喝水";cells[3].Label.Text=current?(state!.TorchState==1?"已点亮":$"火把 {state.TorchCount}"):"火把";
        drink.ToolTip=$"{(current?$"饮水剩余 {state!.WaterUses} 次":"等待进入游戏")}\n自动喝水：{(coordinator.Preferences.AutoDrink?"开启":"关闭")}，右键切换";
        torch.ToolTip=$"{(current?$"可用火把 {state!.TorchCount} 个":"等待进入游戏")}\n自动保持点亮：{(coordinator.Preferences.AutoTorch?"开启":"关闭")}，右键切换";
        drink.BorderBrush=coordinator.Preferences.AutoDrink?Active:Muted;torch.BorderBrush=coordinator.Preferences.AutoTorch?Active:Muted;
        autoForage.BorderBrush=coordinator.Preferences.AutoForage?Active:Muted;
        autoForage.Background=coordinator.Preferences.AutoForage?Active:Brushes.Transparent;
        var forageLabel=cells.First(c=>c.Button==autoForage).Label;
        forageLabel.Text=coordinator.Preferences.AutoForage?"采集：开":"采集：关";
        forageLabel.Foreground=coordinator.Preferences.AutoForage?Brushes.Black:Muted;
        autoForage.ToolTip="自动采集："+(coordinator.Preferences.AutoForage?"已开启，左键关闭":"已关闭，左键开启")+"\n连续采集视野内符合配置的物资，再继续原路线；右键仅配置种类和数量。";
        AutomationProperties.SetName(autoForage,coordinator.Preferences.AutoForage?"自动采集：开启，点击关闭":"自动采集：关闭，点击开启");
        var stowCell=cells.First(c=>c.Button==autoStow);
        stowCell.Icon.Visibility=Visibility.Collapsed;stowCell.Label.Visibility=Visibility.Visible;stowCell.Label.FontSize=11;stowCell.Label.Margin=new Thickness(0);
        stowCell.Label.Text=coordinator.Preferences.AutoStow?"收纳：开":"收纳：关";
        autoStow.Background=coordinator.Preferences.AutoStow?Active:Brushes.Transparent;
        stowCell.Label.Foreground=coordinator.Preferences.AutoStow?Brushes.Black:Muted;
        autoStow.ToolTip="自动收纳战利品：打开 I 和装备的背包，停手 1.2 秒后整理。小隔袋优先，常用补给保留。\n"+(coordinator.CharacterData.StowStatus switch{1=>"等待打开物品栏",2=>"请打开身上装备的背包",3=>"等待安全且空闲",4=>"正在整理",5=>"本轮整理结束；放不下的保留原处",6=>"转移未确认，已暂停；请检查背包",_=>"已关闭"})+$" · 已收纳 {coordinator.CharacterData.StowCount} 件";
        AutomationProperties.SetName(autoStow,coordinator.Preferences.AutoStow?"自动收纳：开启，点击关闭":"自动收纳：关闭，点击开启");
        labels.BorderBrush=coordinator.Preferences.ShowLabels?Active:Muted;
        labels.ToolTip=coordinator.Preferences.ShowLabels?(current&&state!.HighlightApplied?"物品与容器常显已开启":"物品与容器常显已记住，等待游戏恢复"):"开启物品与容器常显 · Ctrl+Alt+L";
        cells[7].Label.Visibility=Visibility.Visible;cells[7].Label.Text=$"{coordinator.PreferredSpeed}×";
        if(speedShown!=coordinator.PreferredSpeed){
            speedShown=coordinator.PreferredSpeed;
            ((System.Windows.Shapes.Path)cells[7].Icon).Data=((System.Windows.Shapes.Path)HudIcon.Create(SpeedControl.Icon(speedShown))).Data;
        }
        speed.ToolTip=$"当前：{SpeedControl.Name(speedShown)} {speedShown}×\n点击切换：{SpeedControl.Name(SpeedControl.Next(speedShown))} {SpeedControl.Next(speedShown)}×\n正常 → 加速 → 急速 → 正常，不弹出菜单";
        AutomationProperties.SetName(speed,$"速度：{SpeedControl.Name(speedShown)} {speedShown}倍");
        speed.Foreground=current&&state!.SuspendReasons==0&&Math.Abs(state.Multiplier-coordinator.PreferredSpeed)<.01?Active:Muted;
        cells[8].Button.IsEnabled=!coordinator.Saves.Busy;
        cells[15].Button.IsEnabled=!coordinator.Saves.Busy;
        walking=current&&state!.WalkState==1;
        foreach(var (button,direction) in navigation){
            button.IsEnabled=state is not null&&HudPolicy.CanWalk(state.Ready,state.Fresh,state.SceneReady,foreground||ownedForeground,state.UiFlags)&&(state.Capabilities&64)!=0;
            button.BorderBrush=walking&&(state!.WalkDirection==direction||state.WalkDirection==direction+10)?Active:Muted;
            button.ToolTip=walking?state!.WalkStatus+"\n点击任一方向停止 · Ctrl+Alt+End":direction==5?"角色走到地图中心 · Ctrl+Alt+Home":direction>=6?$"走到地图{EngineState.WalkDestinationName(direction)}后停下 · 遇敌停止":$"走到{EngineState.WalkDestinationName(direction)}并切入相邻地图 · 遇敌停止";
        }
        var telemetry=current?state!.Telemetry:new CharacterTelemetry();
        var estimate=estimator.Update(telemetry,readings[0],readings[1],coordinator.Preferences.HungerPerHour,coordinator.Preferences.ThirstPerHour);
        var carriedProvisions=current?telemetry.Journey.Provisions:[];
        var expiringFoods=GetExpiringFoods(carriedProvisions);
        provisions.Inlines.Clear();
        provisions.Inlines.Add(new Run($"食物 {JourneyEstimator.Duration(estimate.FoodHours)} · 水 {JourneyEstimator.Duration(estimate.WaterHours)}"){Foreground=Brushes.Wheat});
        if(expiringFoods.Length>0){
            double soonest=expiringFoods[0].FreshHours!.Value;
            string soonestLabel=soonest<=0?"已变质":$"{soonest:0.#}h";
            provisions.Inlines.Add(new Run(" · "){Foreground=Muted});
            provisions.Inlines.Add(new Run($"⚠ {expiringFoods.Length} 份食物临期（最短 {soonestLabel}）"){Foreground=soonest<4?Brushes.Tomato:Brushes.Gold});
        }
        latestProvisionsTooltip=BuildProvisionsTooltip(estimate,carriedProvisions);
        provisions.ToolTip=latestProvisionsTooltip;
        var gear=current?telemetry.Journey.Equipment:[];
        var warnings=gear.Where(g=>JourneyEstimator.Severity(g,coordinator.Preferences.DurabilityWarning)>0).OrderByDescending(g=>JourneyEstimator.Severity(g,coordinator.Preferences.DurabilityWarning)).ToArray();
        equipment.Text=!current?"装备：等待数据":warnings.Length>0?string.Join(" · ",warnings.Select(g=>$"{StatMechanics.CleanLabel(g.Name)} {(g.Current<=0?"已损坏":$"{g.Current/g.Maximum*100:0}%")}")):gear.Length>0?"装备耐久正常":"装备耐久：暂无数据";
        equipment.Foreground=Muted;
        if(warnings.Length>0){equipment.Inlines.Clear();foreach(var g in warnings){
            if(equipment.Inlines.Count>0)equipment.Inlines.Add(new Run(" · "));
            equipment.Inlines.Add(new Run($"{StatMechanics.CleanLabel(g.Name)} {(g.Current<=0?"已损坏":$"{g.Current/g.Maximum*100:0}%")}"){Foreground=g.Current<=0?Brushes.Tomato:Brushes.Gold});
        }}
        equipment.ToolTip=string.Join("\n",gear.Select(g=>$"{StatMechanics.CleanLabel(g.Name)}：{g.Current:0.#}/{g.Maximum:0.#}（{g.Current/g.Maximum*100:0.#}%）"));

        // Throttled subtle alert sound strictly once per transition into a hazard stop (threat/water/damage).
        uint observedWalkState=current?state!.WalkState:0u;
        if(current&&hasObservedWalkState&&observedWalkState!=lastWalkState&&state!.IsHazardWalkStop){
            long nowTick=Environment.TickCount64;
            if(coordinator.Preferences.DangerAlertSound&&!App.UiTestMode&&nowTick-lastAlertSoundTick>=1500){
                lastAlertSoundTick=nowTick;
                try{System.Media.SystemSounds.Exclamation.Play();}catch{}
            }
        }
        if(current){hasObservedWalkState=true;lastWalkState=observedWalkState;}
        else{hasObservedWalkState=false;lastWalkState=0;}

        // Severity-colored footer: Normal Silver / Warning Gold / Emergency Tomato.
        (string footerMessage,Brush footerBrush)=ResolveFooter(state,current);
        footer.Text=footerMessage;
        footer.Foreground=footerBrush;
        footer.ToolTip=footerMessage;
    }
    private (string Text,Brush Color) ResolveFooter(EngineState? state,bool current)
    {
        if(coordinator.ExitRequested)return("存档操作完成后自动退出助手…",Brushes.Gold);
        if(coordinator.Saves.Busy)return(coordinator.SaveStatus,Brushes.Gold);
        if(current&&state!.WalkHazardAlert is {} hazardAlert)return(hazardAlert,Brushes.Tomato);
        if(walking)return(state!.WalkStatus,Brushes.Silver);
        if(!current&&coordinator.ConnectionIssue!=ConnectionIssueKind.None){
            Brush issueBrush=coordinator.ConnectionIssue is ConnectionIssueKind.ElevationRequired or ConnectionIssueKind.RunningFromTempArchive or ConnectionIssueKind.StaleBridgeVersion?Brushes.Gold:Brushes.Tomato;
            return($"⚠ {coordinator.ConnectionHeadline} · 点击「设置」查看",issueBrush);
        }
        if(coordinator.GetActiveAutoBackupToast() is {} toast)return(toast.Message,toast.IsWarning?Brushes.Gold:ToastBrush);
        int reminderMinutes=coordinator.Preferences.UnsavedReminderMinutes;
        if(current&&reminderMinutes>0&&coordinator.MinutesSinceLastSave is double mins&&mins>=reminderMinutes)
            return($"⚠ 已 {(int)Math.Floor(mins)} 分钟未存档 · 按 Ctrl+Alt+F5 立即存档",Brushes.Gold);
        if(!current||coordinator.SaveStatus!="备份保存已落盘的进度")return(coordinator.SaveStatus,Brushes.Silver);
        if(state!.WalkState>1)return(state.WalkStatus,Brushes.Silver);
        if(coordinator.Preferences.AutoDrink||coordinator.Preferences.AutoTorch)return(coordinator.SupplyStatus,Brushes.Silver);
        return(coordinator.SaveStatus,Brushes.Silver);
    }
    public static Provision[] GetExpiringFoods(IReadOnlyList<Provision> items,double thresholdHours=12)=>
        items.Where(p=>!p.Water&&p.FreshHours is double fh&&double.IsFinite(fh)&&fh<thresholdHours)
            .OrderBy(p=>p.FreshHours!.Value)
            .ToArray();
    public static string BuildProvisionsTooltip(SupplyEstimate estimate,IReadOnlyList<Provision> items)
    {
        var foods=items.Where(p=>!p.Water).OrderBy(p=>p.FreshHours??double.PositiveInfinity).ToArray();
        var waters=items.Where(p=>p.Water).ToArray();
        if(foods.Length==0&&waters.Length==0)return estimate.Explanation;
        var b=new System.Text.StringBuilder();
        var expiring=GetExpiringFoods(items);
        if(expiring.Length>0){
            b.AppendLine($"⚠ 保鲜预警：有 {expiring.Length} 份随身食物不足 12 小时变质，建议优先食用！");
            b.AppendLine();
        }
        if(foods.Length>0){
            b.AppendLine("随身食物（按剩余保鲜时间升序）：");
            foreach(var p in foods){
                string fresh=p.FreshHours is not double fh||!double.IsFinite(fh)?"长期保存":fh<=0?"⚠ 已变质 (0h)":fh<12?$"⚠ 临期 {fh:0.#}h":$"保鲜 {fh:0.#}h";
                b.AppendLine($"• [{fresh}] {StatMechanics.CleanLabel(p.Name)} ×{p.Uses:0} · 饥饿 {CharacterTelemetry.Format(p.Hunger,"")} / 口渴 {CharacterTelemetry.Format(p.Thirst,"")}");
            }
        }
        if(waters.Length>0){
            if(b.Length>0)b.AppendLine();
            b.AppendLine("随身饮水：");
            foreach(var p in waters)
                b.AppendLine($"• {StatMechanics.CleanLabel(p.Name)} ×{p.Uses:0} · 口渴 {CharacterTelemetry.Format(p.Thirst,"")}");
        }
        int marker=estimate.Explanation.IndexOf("\n\n随身补给：",StringComparison.Ordinal);
        string summary=marker>=0?estimate.Explanation[..marker]:estimate.Explanation;
        if(!string.IsNullOrWhiteSpace(summary)){
            b.AppendLine();
            b.Append(summary);
        }
        return b.ToString().TrimEnd();
    }
    public FrameworkElement BuildProvisionsTooltipPreview()
    {
        var box=new Border{Background=new SolidColorBrush(Color.FromRgb(24,23,32)),BorderBrush=new SolidColorBrush(Color.FromRgb(113,103,128)),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(5),Padding=new Thickness(12)};
        box.Child=new TextBlock{Text=latestProvisionsTooltip,Foreground=new SolidColorBrush(Color.FromRgb(225,213,188)),FontFamily=new FontFamily("Microsoft YaHei UI"),FontSize=12,TextWrapping=TextWrapping.Wrap,LineHeight=19};
        return box;
    }
    public void Place(Native.Rect bounds,nint gameWindow)
    {
        if(handle==0)return;
        dpi=Math.Max(96,Native.GetDpiForWindow(gameWindow))/96.0;originX=bounds.Left;originY=bounds.Top;
        viewportWidth=Math.Max(1,(bounds.Right-bounds.Left)/dpi);viewportHeight=Math.Max(1,(bounds.Bottom-bounds.Top)/dpi);
        if(dragging)return;
        var p=coordinator.Preferences;
        placement=HudGeometry.Clamp(p.HasHudPlacement?new(p.HudX,p.HudY,p.HudWidth,p.HudHeight):new(16,viewportHeight*.8-HudGeometry.DefaultHeight,HudGeometry.DefaultWidth,HudGeometry.DefaultHeight),viewportWidth,viewportHeight);
        ApplyPlacement();
    }
    public void PlaceDesktop()
    {
        if(handle==0||dragging)return;
        var area=System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
        Place(new Native.Rect{Left=area.Left,Top=area.Top,Right=area.Right,Bottom=area.Bottom},handle);
    }
    private void ApplyPlacement()
    {
        if(handle==0)return;
        // Topmost is established once by WPF. Moving every poll must preserve
        // z-order so owned dialogs, context menus and tooltips remain above us.
        Native.SetWindowPos(handle,0,originX+(int)Math.Round(placement.X*dpi),originY+(int)Math.Round(placement.Y*dpi),(int)Math.Round(placement.Width*dpi),(int)Math.Round(placement.Height*dpi),0x14);
    }
    private void SavePlacement()
    {
        var p=coordinator.Preferences;p.HasHudPlacement=true;p.HudX=placement.X;p.HudY=placement.Y;p.HudWidth=placement.Width;p.HudHeight=placement.Height;coordinator.SavePreferences();
    }
}
