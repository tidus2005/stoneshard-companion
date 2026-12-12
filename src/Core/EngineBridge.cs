using System.ComponentModel;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;

namespace StoneshardCompanion;

public enum EngineCommand : uint { Refresh=1,Speed=2,Center=3,Player=4,Visor=5,Reset=6,Diagnostic=7,AutoCenter=8,Suspend=9,Inspect=10,Drink=11,Torch=12,Highlight=13,Walk=14,HighlightSet=15,WalkKeysSet=16,Fodder=17,AutomationSet=18,SaveNow=19,BuildRead=20,BuildRefund=21,CombatPreviewSet=22,EnchantRead=23,EnchantApply=24 }
public sealed record EngineState(int Error,uint Capabilities,double BaseSpeed,double TargetSpeed,double Multiplier,double CameraX,double CameraY,double CameraWidth,double CameraHeight,double MapWidth,double MapHeight,double PlayerX,double PlayerY,int CameraMode,int VisorState,ulong Samples,string Detail,string Diagnostic,bool AutoCenter,
    bool SceneReady,ulong SceneGeneration,ulong WindowGeneration,double PreferredMultiplier,uint SuspendReasons,uint UiFlags,double Hunger,double Thirst,double Pain,double Intoxication,double GuiWidth,double GuiHeight,uint VitalValid,int HighlightState,int TorchState,int WaterUses,long UpdatedAt,bool Ready)
{
    public bool Fresh => UpdatedAt>0 && Environment.TickCount64-UpdatedAt is >=0 and <2500;
    public uint SupplyFlags {get;init;}
    public int TorchCount {get;init;}
    public double TorchDuration {get;init;}
    public bool HighlightApplied {get;init;}
    public uint WalkState {get;init;}
    public int WalkDirection {get;init;}
    public uint WalkPhase {get;init;}
    public bool WalkKeysEnabled {get;init;}
    public bool LabelHookReady {get;init;}
    public double WalkX {get;init;}
    public double WalkY {get;init;}
    public ulong LabelDrawCalls {get;init;}
    public ulong LabelDrawOverrides {get;init;}
    public CombatTelemetry Combat {get;init;}=new();
    public bool CombatEnabled {get;init;}
    public CharacterTelemetry Telemetry {get;init;}=new();
    public bool SpeedUiAllowed => (UiFlags & (2u|4u|16u|32u)) == 0;
    public static string WalkDestinationName(int direction) => direction switch {
        1=>"上边缘",2=>"下边缘",3=>"左边缘",4=>"右边缘",5=>"地图中心",
        6=>"左上角",7=>"右上角",8=>"左下角",9=>"右下角",
        11=>"人物正上方边缘",12=>"人物正下方边缘",13=>"人物正左方边缘",14=>"人物正右方边缘",16=>"西北方向边缘",17=>"东北方向边缘",18=>"西南方向边缘",19=>"东南方向边缘",_=>"目标位置"
    };
    public string WalkStatus => Telemetry.ForagePhase>0?$"途中按配置采集 · {(Telemetry.ForagePhase==1?"前往材料":"采集与制作")} · 点击方向停步":WalkState switch {
        1=>WalkPhase==1?"正在跨入相邻地图 · 点击九宫格停步":$"正在前往{WalkDestinationName(WalkDirection)} · 点击九宫格停步",
        2=>$"已到达{WalkDestinationName(WalkDirection)}",3=>"行走已停止 · 手动接管",4=>"行走已停止 · 敌人或受伤",5=>"行走已停止 · 原版面板打开",
        6=>"地图变化或加载 · 本次行走结束",7=>"寻路中断、目标或出口不可达",8=>"行走已停止 · 游戏在后台",9=>"行走已停止 · 长时间无进展",
        10=>"行走已停止 · 检测到深水/海域，已自动停步",11=>"行走已停止 · 生命下降/受到伤害，已紧急停步",_=>"九宫格选择地图目标 · 方向键模式沿人物行列行走"
    };
    public bool IsHazardWalkStop => WalkState is 4 or 10 or 11;
    public string? WalkHazardAlert => WalkState switch {
        10=>"⚠ 检测到深水/海域，已自动停步！",
        11=>"⚠ 生命下降/受到伤害，已紧急停步！",
        4=>"⚠ 发现敌对威胁，已紧急停步！",
        _=>null
    };
}

public sealed class EngineBridge : IDisposable
{
    public const uint BridgeVersion=27;
    public const int MappingSize=131072;
    private readonly MemoryMappedFile mapping;
    private readonly MemoryMappedViewAccessor view;
    private readonly SemaphoreSlim commands=new(1,1);
    private readonly Timer heartbeat;
    private readonly FileStream lease;
    private int sequence;
    private bool disposed;
    public GameSession Session {get;}
    private EngineBridge(GameSession session,MemoryMappedFile map,FileStream ownership)
    {
        Session=session;mapping=map;lease=ownership;view=map.CreateViewAccessor(0,MappingSize);
        if(view.ReadUInt32(0)!=Native.Magic || view.ReadUInt32(4)!=BridgeVersion || view.ReadInt32(8)!=session.Pid || view.ReadInt64(16)!=session.Started){view.Dispose();throw new InvalidDataException("游戏连接校验失败。");}
        sequence=view.ReadInt32(32);
        Heartbeat();heartbeat=new Timer(_=>{try{Heartbeat();}catch(ObjectDisposedException){}},null,200,200);
    }
    private void Heartbeat(){lock(view){if(!disposed)view.Write(24,Environment.TickCount64);}}
    public static async Task<EngineBridge> ConnectAsync(GameSession session,string library,CancellationToken token=default)
    {
        string lockDir=System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"StoneshardCompanion","Locks");Directory.CreateDirectory(lockDir);
        FileStream ownership;
        try{ownership=new FileStream(System.IO.Path.Combine(lockDir,session.Key+".lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
        catch(IOException){throw new IOException("另一个控制器正在连接此游戏，请先关闭它。");}
        try{
        await session.ValidateAsync(token);
        string name=$"Local\\StoneshardCompanion.v{BridgeVersion}.{session.Pid}";
        foreach(int version in Enumerable.Range(1,(int)BridgeVersion-1))try{using var old=MemoryMappedFile.OpenExisting($"Local\\StoneshardCompanion.v{version}.{session.Pid}",MemoryMappedFileRights.Read);throw new NotSupportedException("游戏仍加载旧版助手组件，请在方便时正常退出游戏并重新启动一次。");}catch(FileNotFoundException){}
        MemoryMappedFile? map=null;
        try{map=MemoryMappedFile.OpenExisting(name,MemoryMappedFileRights.ReadWrite);}catch(FileNotFoundException){}
        if(map is null)
        {
            await Task.Run(()=>LoadBridge(session,System.IO.Path.GetFullPath(library)),token);
            for(int n=0;n<40 && map is null;n++){
                token.ThrowIfCancellationRequested();
                try{map=MemoryMappedFile.OpenExisting(name,MemoryMappedFileRights.ReadWrite);}catch(FileNotFoundException){await Task.Delay(50,token);}
            }
        }
        if(map is null)throw new IOException("游戏连接未建立。");
        try{return new EngineBridge(session,map,ownership);}catch{map.Dispose();throw;}
        }catch{ownership.Dispose();throw;}
    }
    public string ReadBuildResponse(){lock(view){var bytes=new byte[57344];view.ReadArray(63360,bytes,0,bytes.Length);int end=Array.IndexOf(bytes,(byte)0);return Encoding.UTF8.GetString(bytes,0,end<0?bytes.Length:end);}}
    public EngineState ReadState()
    {
        lock(view)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            for(int attempt=0;attempt<20;attempt++)
            {
                int first=view.ReadInt32(56);if((first&1)!=0){Thread.Sleep(1);continue;}
                byte[] bytes=new byte[SnapshotSize];view.ReadArray(0,bytes,0,bytes.Length);Thread.MemoryBarrier();
                if(first!=view.ReadInt32(56)){Thread.Sleep(1);continue;}
                return DecodeSnapshot(bytes);
            }
            throw new IOException("游戏状态正在更新，请稍后重试。");
        }
    }
    public const int SnapshotSize=128904;
    public static EngineState DecodeSnapshot(byte[] bytes)
    {
        if(bytes.Length<SnapshotSize)throw new InvalidDataException("游戏状态数据不完整。");
        double D(int at)=>BitConverter.ToDouble(bytes,at);
        int I(int at)=>BitConverter.ToInt32(bytes,at);
        string S(int at,int max){int end=Array.IndexOf(bytes,(byte)0,at,max);return Encoding.UTF8.GetString(bytes,at,(end<0?at+max:end)-at);}
        return new(I(64),BitConverter.ToUInt32(bytes,68),D(72),D(80),D(88),D(96),D(104),D(112),D(120),D(128),D(136),D(144),D(152),I(160),I(164),BitConverter.ToUInt64(bytes,176),S(184,512),S(696,3072),I(3768)==1,
            I(3772)==1,BitConverter.ToUInt64(bytes,3776),BitConverter.ToUInt64(bytes,3784),D(3792),(uint)I(3800),(uint)I(3804),D(3808),D(3816),D(3824),D(3832),D(3840),D(3848),(uint)I(3856),I(3860),I(3864),I(3868),BitConverter.ToInt64(bytes,3872),I(12)==1)
            {Combat=CombatTelemetry.Parse(S(120704,8192)),CombatEnabled=I(128896)==1,SupplyFlags=(uint)I(3896),TorchCount=I(3900),TorchDuration=D(3904),HighlightApplied=I(3912)==1,WalkState=(uint)I(3916),WalkDirection=I(3920),WalkPhase=(uint)I(3960),Telemetry=CharacterTelemetry.Parse(S(3968,57344)),WalkKeysEnabled=I(3964)==1,LabelHookReady=I(3924)==1,WalkX=D(3928),WalkY=D(3936),LabelDrawCalls=BitConverter.ToUInt64(bytes,3944),LabelDrawOverrides=BitConverter.ToUInt64(bytes,3952)};
    }
    public async Task<EngineState> SendAsync(EngineCommand command,double argument=0,CancellationToken token=default,string? payload=null)
    {
        await commands.WaitAsync(token);
        try
        {
            int seq;nint window;
            lock(view){
                ObjectDisposedException.ThrowIf(disposed,this);
                if(view.ReadUInt32(12)!=1)throw new IOException("游戏已断开。");
                window=(nint)view.ReadUInt64(168);Native.GetWindowThreadProcessId(window,out var pid);
                if(!Native.IsWindow(window)||pid!=Session.Pid)throw new IOException("游戏窗口正在恢复。");
                if(command is EngineCommand.Fodder or EngineCommand.AutomationSet or EngineCommand.BuildRefund or EngineCommand.EnchantApply){var data=Encoding.UTF8.GetBytes(payload??"");if(data.Length>=2048)throw new ArgumentException("材料选择过多");view.WriteArray(61312,new byte[2048],0,2048);view.WriteArray(61312,data,0,data.Length);}
                view.Write(36,(uint)command);view.Write(40,argument);view.Write(48,Environment.TickCount64+1500);
                view.Write(3880,view.ReadUInt64(3784));view.Write(3888,view.ReadUInt64(3776));
                seq=++sequence;Thread.MemoryBarrier();view.Write(32,seq);
            }
            if(!Native.PostMessage(window,Native.Message,Native.Magic,0))throw ClassifiedWin32("向游戏窗口发送指令",Marshal.GetLastWin32Error());
            var sw=Stopwatch.StartNew();
            while(sw.ElapsedMilliseconds<1800){
                token.ThrowIfCancellationRequested();
                lock(view){if(!disposed && view.ReadInt32(60)==seq)return ReadState();}
                await Task.Delay(15,token);
            }
            throw new TimeoutException("游戏未确认操作；不会自动重复执行。");
        }
        finally{commands.Release();}
    }
    private static Win32Exception ClassifiedWin32(string stage,int error,string? library=null)
    {
        var diag=GameCompatibility.ClassifyWin32AccessError(stage,error,GameSession.IsCurrentProcessElevated(),library);
        return new Win32Exception(error,diag.UserMessage+"\n"+diag.ActionHint);
    }
    private static ProcessModule[] ReadModules(Process process,string stage,string library)
    {
        try{return process.Modules.Cast<ProcessModule>().ToArray();}
        catch(Win32Exception e){throw ClassifiedWin32(stage,e.NativeErrorCode,library);}
    }
    private static void LoadBridge(GameSession session,string library)
    {
        if(!File.Exists(library)){
            var missing=GameCompatibility.ClassifyWin32AccessError("查找连接组件",2,GameSession.IsCurrentProcessElevated(),library);
            throw new FileNotFoundException(missing.UserMessage+"\n"+missing.ActionHint,library);
        }
        using var process=Process.GetProcessById(session.Pid);
        var handle=Native.OpenProcess(0x043A,false,session.Pid);
        if(handle==0)throw ClassifiedWin32("打开游戏进程",Marshal.GetLastWin32Error(),library);
        nint path=0;bool pathSafeToFree=true;
        try
        {
            var remoteModules=ReadModules(process,"枚举游戏进程模块",library);
            var module=remoteModules.FirstOrDefault(m=>string.Equals(m.FileName,library,StringComparison.OrdinalIgnoreCase));
            if(module is null)
            {
                var bytes=Encoding.Unicode.GetBytes(library+"\0");
                path=Native.VirtualAllocEx(handle,0,(nuint)bytes.Length,0x3000,4);
                if(path==0)throw ClassifiedWin32("申请远程内存",Marshal.GetLastWin32Error(),library);
                if(!Native.WriteProcessMemory(handle,path,bytes,(nuint)bytes.Length,out var written) || written!=(nuint)bytes.Length)throw ClassifiedWin32("写入组件路径",Marshal.GetLastWin32Error(),library);
                var localLoad=Native.GetProcAddress(Native.GetModuleHandle("kernel32.dll"),"LoadLibraryW");
                using var own=Process.GetCurrentProcess();
                var owner=ReadModules(own,"检查本进程模块",library).Single(m=>localLoad>=m.BaseAddress && localLoad<m.BaseAddress+m.ModuleMemorySize);
                var remoteOwner=remoteModules.Single(m=>string.Equals(m.ModuleName,owner.ModuleName,StringComparison.OrdinalIgnoreCase));
                try{RunThread(handle,remoteOwner.BaseAddress+(localLoad-owner.BaseAddress),path,"远程加载连接组件",library);}catch(TimeoutException){pathSafeToFree=false;throw;}
                process.Refresh();
                module=ReadModules(process,"确认游戏已加载连接组件",library).FirstOrDefault(m=>string.Equals(m.FileName,library,StringComparison.OrdinalIgnoreCase));
                if(module is null)throw new IOException("游戏未加载连接组件（可能被 Windows Defender / 360 / 火绒拦截，或组件文件不完整）。请检查安全软件拦截记录，将助手完整目录加入信任区后重试。");
            }
            var local=Native.LoadLibraryEx(library,0,1); // DONT_RESOLVE_DLL_REFERENCES: inspect export only.
            if(local==0)throw ClassifiedWin32("校验连接组件导出",Marshal.GetLastWin32Error(),library);
            try{
                var export=Native.GetProcAddress(local,"BridgeStart");if(export==0)throw new IOException("游戏组件版本不正确。");
                uint result=RunThread(handle,module.BaseAddress+(export-local),0,"启动游戏连接组件",library);
                if(result==15)throw new IOException("游戏引擎正在初始化，稍后自动连接。");
                if(result!=0)throw new IOException($"游戏连接检查失败（{result}），未启用功能。");
            }finally{Native.FreeLibrary(local);}
        }
        finally{if(path!=0&&pathSafeToFree)Native.VirtualFreeEx(handle,path,0,0x8000);Native.CloseHandle(handle);}
    }
    private static uint RunThread(nint process,nint start,nint arg,string stage,string library)
    {
        var thread=Native.CreateRemoteThread(process,0,0,start,arg,0,0);
        if(thread==0)throw ClassifiedWin32(stage,Marshal.GetLastWin32Error(),library);
        try{
            if(Native.WaitForSingleObject(thread,10000)!=0)throw new TimeoutException("游戏组件加载未完成，请勿重复连接。");
            if(!Native.GetExitCodeThread(thread,out var code))throw ClassifiedWin32(stage+"读取返回码",Marshal.GetLastWin32Error(),library);return code;
        }finally{Native.CloseHandle(thread);}
    }
    public void Dispose(){lock(view){if(disposed)return;disposed=true;heartbeat.Dispose();try{view.Write(24,0L);}finally{view.Dispose();mapping.Dispose();lease.Dispose();}}}
}
