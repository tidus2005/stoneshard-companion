using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace StoneshardCompanion;

public enum ProcessAccessIssue { None, ElevationRequired, AccessDenied }

public sealed record DiscoveredGame(
    GameSession? Session,
    int Pid,
    string? Path,
    nint Window,
    ProcessAccessIssue AccessIssue,
    string? DiagnosticMessage);

public sealed record GameSession(int Pid, long Started, nint Window, string Path, string Version)
{
    public const string SupportedHash = "D45797505F04B9112C5FBB8E85C0F8CDA2FA60AEE954B4E108BAD8A0DC514AFA";
    public const string UncappedHash = "2154985DEAB44A615C333173FACC10335D4328E6D1FE90C08AAFD82255BD71EC";
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint BridgeAccessMask = 0x043A;

    public string Key => $"{Pid}-{Started}";

    public bool IsForeground
    {
        get
        {
            var h = Native.GetForegroundWindow();
            Native.GetWindowThreadProcessId(h, out var pid);
            return h != 0 && pid == Pid && !Native.IsIconic(Window);
        }
    }

    public static bool IsCurrentProcessElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    public static bool TryRelaunchElevated(string[]? extraArgs = null)
    {
        string? host = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(host) || !File.Exists(host))
            return false;

        var start = new ProcessStartInfo(host)
        {
            UseShellExecute = true,
            Verb = "runas",
            WorkingDirectory = AppContext.BaseDirectory
        };
        if (System.IO.Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            var entryDll = System.IO.Path.Combine(AppContext.BaseDirectory, System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name + ".dll");
            if (File.Exists(entryDll))
                start.ArgumentList.Add(entryDll);
        }
        if (extraArgs is not null)
        {
            foreach (string arg in extraArgs)
                start.ArgumentList.Add(arg);
        }
        try
        {
            using var started = Process.Start(start);
            return started is not null;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) // ERROR_CANCELLED (user declined UAC)
        {
            return false;
        }
    }

    public static IReadOnlyList<GameSession> Discover() =>
        DiscoverDetailed()
            .Where(d => d.Session is not null)
            .Select(d => d.Session!)
            .ToList();

    public static IReadOnlyList<DiscoveredGame> DiscoverDetailed()
    {
        var result = new List<DiscoveredGame>();
        bool elevated = IsCurrentProcessElevated();
        foreach (var p in Process.GetProcessesByName("StoneShard"))
        using (p)
        {
            int pid;
            try { pid = p.Id; }
            catch (InvalidOperationException) { continue; }

            nint window = 0;
            try { window = p.MainWindowHandle; }
            catch (Win32Exception) { }
            catch (InvalidOperationException) { continue; }

            string? path = TryReadProcessPath(p, pid);
            // Verify whether we hold the access mask required by EngineBridge.LoadBridge.
            nint bridgeHandle = Native.OpenProcess(BridgeAccessMask, false, pid);
            if (bridgeHandle == 0)
            {
                int err = Marshal.GetLastWin32Error();
                if (err == 5) // ERROR_ACCESS_DENIED
                {
                    var diag = GameCompatibility.ClassifyWin32AccessError("打开游戏进程", err, elevated);
                    var issue = elevated ? ProcessAccessIssue.AccessDenied : ProcessAccessIssue.ElevationRequired;
                    result.Add(new(null, pid, path, window, issue, diag.UserMessage + "\n" + diag.ActionHint));
                }
                continue;
            }
            Native.CloseHandle(bridgeHandle);

            if (path is null || window == 0) continue;
            try
            {
                long started = p.StartTime.ToFileTimeUtc();
                string version = FileVersionInfo.GetVersionInfo(path).FileVersion ?? "未知";
                var session = new GameSession(pid, started, window, path, version);
                result.Add(new(session, pid, path, window, ProcessAccessIssue.None, null));
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 5)
            {
                var diag = GameCompatibility.ClassifyWin32AccessError("读取游戏信息", 5, elevated);
                var issue = elevated ? ProcessAccessIssue.AccessDenied : ProcessAccessIssue.ElevationRequired;
                result.Add(new(null, pid, path, window, issue, diag.UserMessage + "\n" + diag.ActionHint));
            }
            catch (Win32Exception) { }
            catch (InvalidOperationException) { }
        }
        return result;
    }

    private static string? TryReadProcessPath(Process p, int pid)
    {
        try
        {
            var direct = p.MainModule?.FileName;
            if (!string.IsNullOrWhiteSpace(direct)) return direct;
        }
        catch (Win32Exception) { }
        catch (InvalidOperationException) { return null; }

        // Fallback works across UAC elevation boundaries using PROCESS_QUERY_LIMITED_INFORMATION.
        nint limited = Native.OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (limited == 0) return null;
        try
        {
            var buffer = new StringBuilder(1024);
            uint size = (uint)buffer.Capacity;
            return QueryFullProcessImageNameW(limited, 0, buffer, ref size) ? buffer.ToString() : null;
        }
        finally
        {
            Native.CloseHandle(limited);
        }
    }

    public async Task ValidateAsync(CancellationToken token = default)
    {
        using var p = Process.GetProcessById(Pid);
        long actualStart;
        string? actualPath;
        try
        {
            actualStart = p.StartTime.ToFileTimeUtc();
            actualPath = TryReadProcessPath(p, Pid);
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 5)
        {
            var diag = GameCompatibility.ClassifyWin32AccessError("校验游戏进程", 5, IsCurrentProcessElevated());
            throw new Win32Exception(5, diag.UserMessage + "\n" + diag.ActionHint);
        }

        if (actualStart != Started || !string.Equals(actualPath, Path, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("游戏会话已改变，请重新连接。");

        await using var file = File.OpenRead(Path);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(file, token));
        var pe = GameCompatibility.InspectExecutable(file);
        string dataPath = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path)!, "data.win");
        if (!File.Exists(dataPath))
            throw new NotSupportedException($"游戏目录缺少 data.win，无法校验兼容性：{dataPath}");

        await using var data = File.OpenRead(dataPath);
        var dataHash = Convert.ToHexString(await SHA256.HashDataAsync(data, token));
        string? rejection = GameCompatibility.Rejection(Version, hash, dataHash, GameCompatibility.InspectRuntime(data), pe);
        if (rejection is not null)
            throw new NotSupportedException(rejection + GameCompatibility.Fingerprints(hash, dataHash));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(nint process, uint flags, StringBuilder exeName, ref uint size);
}
