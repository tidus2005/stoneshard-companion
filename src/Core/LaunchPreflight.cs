using System.Text.RegularExpressions;

namespace StoneshardCompanion;

public sealed record PreflightIssue(
    ConnectionIssueKind Kind,
    string Title,
    string Message,
    bool Blocking);

// Detects common packaging/extraction launch mistakes (running directly inside a
// ZIP preview temp folder or missing StoneshardBridge.dll due to partial extract / AV).
public static class LaunchPreflight
{
    private static readonly Regex TempArchivePattern = new(
        @"(^|[\\/])(Temp[0-9]+_.*\.zip|Rar\$|7z[0-9A-Za-z]{4,}|BNZ\.|WZSE[0-9]+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool IsTempArchivePath(string baseDirectory, string? tempPath = null)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory)) return false;
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDirectory));
        if (TempArchivePattern.IsMatch(full))
            return true;

        string temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(tempPath ?? Path.GetTempPath()));
        if (full.StartsWith(temp + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            string relative = full[(temp.Length + 1)..];
            if (relative.Contains(".zip", StringComparison.OrdinalIgnoreCase) ||
                relative.Contains(".rar", StringComparison.OrdinalIgnoreCase) ||
                relative.Contains(".7z", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static PreflightIssue? Check(string? baseDirectory = null, string bridgeFileName = "StoneshardBridge.dll", string? tempPath = null)
    {
        string dir = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
        if (IsTempArchivePath(dir, tempPath))
        {
            return new(
                ConnectionIssueKind.RunningFromTempArchive,
                "请先完整解压压缩包",
                $"检测到助手正在临时压缩包目录中运行：\n{dir}\n\n直接双击压缩包内的程序会导致缺少 StoneshardBridge.dll 或无法保存设置。请先右键压缩包“全部解压缩”到普通本地文件夹（例如 D:\\StoneshardCompanion），再运行文件夹内的 Start.cmd 或 StoneshardCompanion.exe。",
                Blocking: false);
        }

        if (!string.IsNullOrWhiteSpace(bridgeFileName))
        {
            string bridgePath = Path.Combine(dir, bridgeFileName);
            if (!File.Exists(bridgePath))
            {
                return new(
                    ConnectionIssueKind.MissingBridgeDll,
                    "缺少游戏连接组件",
                    $"在助手目录中找不到 {bridgeFileName}：\n{bridgePath}\n\n常见原因：\n1. 仅复制了主程序 EXE，未将整个压缩包完整解压；\n2. 安全软件（Windows Defender / 360 / 火绒）误隔离了 {bridgeFileName}。\n\n请重新完整解压到独立文件夹，并将该目录加入安全软件信任区。存档备份与历史管理功能仍可独立使用。",
                    Blocking: false);
            }
        }

        return null;
    }
}
