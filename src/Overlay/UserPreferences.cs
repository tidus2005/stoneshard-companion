using System.IO;
using System.Text.Json;

namespace StoneshardCompanion;

public sealed class UserPreferences
{
    public int ForageDefaultsVersion {get;set;}
    public double HudOpacity {get;set;}=.75;
    public double StatsOpacity {get;set;}=.55;
    public bool HudBorder {get;set;}
    public bool StatsBorder {get;set;}
    public double StatsWidth {get;set;}=290;
    public double StatsHeight {get;set;}=380;
    public double StatsFontSize {get;set;}=12;
    public double HungerPerHour {get;set;}
    public double ThirstPerHour {get;set;}
    public double DurabilityWarning {get;set;}=25;
    public bool ShowCombatPreview {get;set;}=true;
    public bool ShowStats {get;set;}=true;
    public bool StatsFavoritesOnly {get;set;}
    public HashSet<string> FavoriteStats {get;set;}=[];
    public HashSet<string> FodderMaterials {get;set;}=[];
    public bool StatsPlaced {get;set;}
    public double StatsX {get;set;}
    public double StatsY {get;set;}
    public bool AutoUpdate {get;set;}=true;
    public bool AutoCenter { get; set; }
    public bool RememberSpeed { get; set; }
    public int LastSpeed { get; set; } = 1;
    public double Scale { get; set; } = 1;
    public double BottomOffset { get; set; }
    public bool ShowLabels { get; set; }
    public bool AutoDrink {get;set;}
    public bool AutoTorch {get;set;}
    public bool AutoVisor {get;set;}
    public bool AutoForage {get;set;}
    public bool AutoStow {get;set;}
    public Dictionary<string,ForageRule> ForageRules {get;set;}=ForagePolicy.Normalize(null);
    public Dictionary<string,string> KnownFodderMaterials {get;set;}=[];
    public bool AutoWalkKeys {get;set;}
    public bool AutoBackupEnabled {get;set;}=true;
    public int AutoBackupKeepCount {get;set;}=SaveRetention.DefaultMaxArchives;
    public int UnsavedReminderMinutes {get;set;}=20;
    public int AutoLiveSaveMinutes {get;set;}=0;
    public bool DangerAlertSound {get;set;}=true;
    public string? BackupFolder {get;set;}
    public string? QuickRestoreArchive {get;set;}
    public double DrinkThreshold {get;set;}=25;
    public const string DefaultJourneyChecklist="饮水容器已补满\n口粮足够本次路程\n绷带、夹板与止血用品\n火把及备用火把\n装备耐久与修理\n任务道具和返程路线\n需要保留的采集材料\n离开旅店前正常存档";
    public string JourneyChecklist {get;set;}=DefaultJourneyChecklist;
    public bool HasHudPlacement {get;set;}
    public double HudX {get;set;}=16;
    public double HudY {get;set;}=16;
    public double HudWidth {get;set;}=HudGeometry.DefaultWidth;
    public double HudHeight {get;set;}=HudGeometry.DefaultHeight;
    public static string LegacyFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"StoneshardCompanion");
    private static readonly Lazy<string> sharedFolder=new(()=>GameConfiguration.DiscoverDirectory() is {} game?Path.Combine(game,"StoneshardCompanion"):LegacyFolder);
    public static string Folder => App.UiTestMode?Path.Combine(Path.GetTempPath(),"StoneshardCompanion-UiTest"):sharedFolder.Value;
    private static string FileName => Path.Combine(Folder,"preferences.json");
    public static UserPreferences Load()
    {
        if(!App.UiTestMode)GameConfiguration.MigratePreferences(LegacyFolder,Folder);
        return Read(FileName);
    }
    internal static UserPreferences Read(string fileName)
    {
        try {
            if(!File.Exists(fileName))return new UserPreferences{ForageDefaultsVersion=1};
            var p=JsonSerializer.Deserialize<UserPreferences>(File.ReadAllText(fileName))??new();
            static double Clamp(double v,double min,double max,double fallback)=>double.IsFinite(v)?Math.Clamp(v,min,max):fallback;
            p.HungerPerHour=Clamp(p.HungerPerHour,0,50,0);p.ThirstPerHour=Clamp(p.ThirstPerHour,0,50,0);
            p.HudOpacity=Clamp(p.HudOpacity,0,1,.75);p.StatsOpacity=Clamp(p.StatsOpacity,0,1,.55);
            p.StatsWidth=Clamp(p.StatsWidth,250,1800,290);p.StatsHeight=Clamp(p.StatsHeight,200,1400,380);
            p.ForageRules=ForagePolicy.Normalize(p.ForageRules);
            if(p.ForageDefaultsVersion<1){if(!File.Exists(fileName+".before-zero-defaults"))File.Copy(fileName,fileName+".before-zero-defaults");foreach(var rule in p.ForageRules.Values)rule.Keep=0;p.ForageDefaultsVersion=1;p.SaveTo(fileName);}
            p.StatsFontSize=Clamp(p.StatsFontSize,10,20,12);p.DurabilityWarning=Clamp(p.DurabilityWarning,0,100,25);
            p.FavoriteStats=(p.FavoriteStats??[]).Where(k=>StatsCatalog.All.Any(d=>d.Key==k)).ToHashSet(StringComparer.Ordinal);
            p.KnownFodderMaterials=(p.KnownFodderMaterials??[]).Where(k=>FodderPolicy.ValidKey(k.Key)&&!string.IsNullOrWhiteSpace(k.Value)&&k.Value.Length<=256).Take(256).ToDictionary(k=>k.Key,k=>k.Value);
            p.FodderMaterials=(p.FodderMaterials??[]).Where(FodderPolicy.ValidKey).Take(32).ToHashSet(StringComparer.Ordinal);
            if(!double.IsFinite(p.StatsX)||!double.IsFinite(p.StatsY))p.StatsPlaced=false;
            p.LastSpeed=Math.Clamp(p.LastSpeed,1,4);p.Scale=Math.Clamp(p.Scale,.75,1.35);p.BottomOffset=Math.Clamp(p.BottomOffset,-60,180);
            p.DrinkThreshold=double.IsFinite(p.DrinkThreshold)?Math.Clamp(p.DrinkThreshold,10,80):25;
            p.AutoBackupKeepCount=SaveRetention.ClampLimit(p.AutoBackupKeepCount);
            p.UnsavedReminderMinutes=p.UnsavedReminderMinutes<=0?0:Math.Clamp(p.UnsavedReminderMinutes,5,180);
            p.AutoLiveSaveMinutes=p.AutoLiveSaveMinutes<=0?0:Math.Clamp(p.AutoLiveSaveMinutes,5,180);
            p.JourneyChecklist=(p.JourneyChecklist??DefaultJourneyChecklist)[..Math.Min((p.JourneyChecklist??DefaultJourneyChecklist).Length,4000)];
            if(!double.IsFinite(p.HudX)||!double.IsFinite(p.HudY)||!double.IsFinite(p.HudWidth)||!double.IsFinite(p.HudHeight))p.HasHudPlacement=false;
            if(p.BackupFolder is not null){try{p.BackupFolder=Path.IsPathFullyQualified(p.BackupFolder)?Path.GetFullPath(p.BackupFolder):null;}catch(ArgumentException){p.BackupFolder=null;}}
            return p;
        } catch(IOException){return new();} catch(JsonException){return new();}
    }
    public void Save()=>SaveTo(FileName);
    private void SaveTo(string fileName)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(fileName)!);
        string temporary=fileName+"."+Guid.NewGuid().ToString("N")+".tmp";
        File.WriteAllText(temporary,JsonSerializer.Serialize(this,new JsonSerializerOptions{WriteIndented=true}));
        File.Move(temporary,fileName,true);
    }
    public static void Log(string text)
    {
        try {
            Directory.CreateDirectory(Folder);var path=Path.Combine(Folder,"session.log");
            if(File.Exists(path)&&new FileInfo(path).Length>2_000_000)File.Move(path,path+".previous",true);
            File.AppendAllText(path,$"{DateTimeOffset.Now:o} {text}{Environment.NewLine}");
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException){
            try{File.AppendAllText(Path.Combine(Path.GetTempPath(),"StoneshardCompanion-errors.log"),$"{DateTimeOffset.Now:o} {text} (primary log unavailable: {e.Message}){Environment.NewLine}");}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
}
