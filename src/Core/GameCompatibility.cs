using System.Buffers.Binary;

namespace StoneshardCompanion;

public enum GameDataRuntime { Unknown, Native, VirtualMachine }

public enum ConnectionIssueKind
{
    None,
    ElevationRequired,
    AntivirusOrAccessDenied,
    VirtualMachineModBranch,
    UnrecognizedExecutable,
    ModifiedGameData,
    MissingBridgeDll,
    RunningFromTempArchive,
    StaleBridgeVersion,
    Unknown
}

public sealed record ExecutableFingerprint(
    bool ValidPe,
    bool IsAmd64,
    uint TimeDateStamp,
    uint SizeOfImage,
    uint EntryPoint,
    bool LayoutMatches09425,
    bool ProloguesMatch09425,
    string Summary);

public sealed record ConnectionDiagnostic(
    ConnectionIssueKind Kind,
    string UserMessage,
    string ActionHint);

public static class GameCompatibility
{
    public const string SupportedDataHash = "84034525FCDEF3C6FD9803628B8DE6C43FEA479C930E168A95906DE37A2AE19C";
    // Existing ShardTest0 copy: only the project/save namespace is redirected.
    public const string IsolatedDataHash = "53604DE8FE39EA37FEE143FBAE4415045F94BFD74B9D40B7B668660F10A53F85";

    private const uint ExpectedTimeDateStamp = 0x6a83243fu;
    private const uint ExpectedSizeOfImage = 0xa257000u;
    private const uint ExpectedEntryPoint = 0x548c014u;

    private static readonly (uint Rva, byte[] Bytes)[] Anchors09425 =
    [
        (0x51ec6b0u, [0x40, 0x53, 0x48, 0x83, 0xec, 0x20, 0xc7, 0x41, 0x0c, 0x00, 0x00, 0x00, 0x00]),
        (0x51ec720u, [0x48, 0x83, 0xec, 0x38, 0x48, 0x8b, 0x4c, 0x24, 0x60]),
        (0x51f14f0u, [0x48, 0x89, 0x5c, 0x24, 0x08, 0x48, 0x89, 0x6c, 0x24, 0x10, 0x48, 0x89, 0x74, 0x24, 0x18, 0x57, 0x41, 0x56, 0x41, 0x57]),
        (0xb55530u,  [0x55, 0x41, 0x57, 0x41, 0x56, 0x41, 0x55, 0x41, 0x54, 0x56, 0x57, 0x53, 0x48, 0x81, 0xec, 0x58, 0x01, 0x00, 0x00])
    ];

    // Inspect only the container structure. Do not execute or patch game data.
    public static GameDataRuntime InspectRuntime(Stream data)
    {
        if (!data.CanSeek || !data.CanRead) return GameDataRuntime.Unknown;
        long original = data.Position;
        try
        {
            data.Position = 0;
            Span<byte> header = stackalloc byte[8];
            data.ReadExactly(header);
            if (!header[..4].SequenceEqual("FORM"u8)) return GameDataRuntime.Unknown;
            long end = 8L + BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
            if (end != data.Length) return GameDataRuntime.Unknown;
            bool vm = false;
            while (data.Position < end)
            {
                if (end - data.Position < 8) return GameDataRuntime.Unknown;
                data.ReadExactly(header);
                uint size = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
                if (size > end - data.Position) return GameDataRuntime.Unknown;
                if (header[..4].SequenceEqual("CODE"u8) && size > 0) vm = true;
                data.Position += size;
            }
            return vm ? GameDataRuntime.VirtualMachine : GameDataRuntime.Native;
        }
        catch (IOException) { return GameDataRuntime.Unknown; }
        finally { data.Position = original; }
    }

    // Read-only PE64 layout & prologue fingerprint for precision diagnostics.
    // Never bypasses strict hash validation by itself.
    public static ExecutableFingerprint InspectExecutable(Stream exe)
    {
        if (!exe.CanSeek || !exe.CanRead)
            return new(false, false, 0, 0, 0, false, false, "无法读取 EXE 结构");
        long original = exe.Position;
        try
        {
            if (exe.Length < 0x100)
                return new(false, false, 0, 0, 0, false, false, "非有效 PE 文件");

            exe.Position = 0;
            Span<byte> dos = stackalloc byte[0x40];
            exe.ReadExactly(dos);
            if (dos[0] != (byte)'M' || dos[1] != (byte)'Z')
                return new(false, false, 0, 0, 0, false, false, "非有效 MZ/PE 头");

            uint peOffset = BinaryPrimitives.ReadUInt32LittleEndian(dos[0x3C..]);
            if (peOffset > exe.Length - 0x108)
                return new(false, false, 0, 0, 0, false, false, "PE 头偏移越界");

            exe.Position = peOffset;
            Span<byte> peHeader = stackalloc byte[24];
            exe.ReadExactly(peHeader);
            if (peHeader[0] != (byte)'P' || peHeader[1] != (byte)'E' || peHeader[2] != 0 || peHeader[3] != 0)
                return new(false, false, 0, 0, 0, false, false, "缺少 PE 签名");

            ushort machine = BinaryPrimitives.ReadUInt16LittleEndian(peHeader[4..]);
            ushort sectionCount = BinaryPrimitives.ReadUInt16LittleEndian(peHeader[6..]);
            uint timestamp = BinaryPrimitives.ReadUInt32LittleEndian(peHeader[8..]);
            ushort optSize = BinaryPrimitives.ReadUInt16LittleEndian(peHeader[20..]);
            bool amd64 = machine == 0x8664;
            if (!amd64 || optSize < 0x50 || peOffset + 24L + optSize + sectionCount * 40L > exe.Length)
                return new(true, amd64, timestamp, 0, 0, false, false, $"PE({(amd64 ? "x64" : $"0x{machine:X4}")}) TS=0x{timestamp:X8}");

            byte[] opt = new byte[optSize];
            exe.ReadExactly(opt);
            ushort magic = BinaryPrimitives.ReadUInt16LittleEndian(opt.AsSpan(0, 2));
            if (magic != 0x20B)
                return new(true, false, timestamp, 0, 0, false, false, $"非 PE32+ TS=0x{timestamp:X8}");

            uint entryPoint = BinaryPrimitives.ReadUInt32LittleEndian(opt.AsSpan(16, 4));
            uint sizeOfImage = BinaryPrimitives.ReadUInt32LittleEndian(opt.AsSpan(56, 4));
            bool layoutMatches = timestamp == ExpectedTimeDateStamp && sizeOfImage == ExpectedSizeOfImage && entryPoint == ExpectedEntryPoint;

            var sections = new (uint Va, uint RawPtr, uint RawSize)[sectionCount];
            Span<byte> sec = stackalloc byte[40];
            for (int i = 0; i < sectionCount; i++)
            {
                exe.ReadExactly(sec);
                uint va = BinaryPrimitives.ReadUInt32LittleEndian(sec[12..]);
                uint rawSize = BinaryPrimitives.ReadUInt32LittleEndian(sec[16..]);
                uint rawPtr = BinaryPrimitives.ReadUInt32LittleEndian(sec[20..]);
                sections[i] = (va, rawPtr, rawSize);
            }

            bool prologuesMatch = layoutMatches;
            if (prologuesMatch)
            {
                byte[] probe = new byte[32];
                foreach (var (rva, expected) in Anchors09425)
                {
                    long fileOff = RvaToFileOffset(sections, rva, expected.Length);
                    if (fileOff < 0 || fileOff + expected.Length > exe.Length) { prologuesMatch = false; break; }
                    exe.Position = fileOff;
                    exe.ReadExactly(probe.AsSpan(0, expected.Length));
                    if (!probe.AsSpan(0, expected.Length).SequenceEqual(expected)) { prologuesMatch = false; break; }
                }
            }

            string summary = layoutMatches
                ? $"PE64 TS=0x{timestamp:X8} Img=0x{sizeOfImage:X8} EP=0x{entryPoint:X}（结构与 0.9.4.25 一致，关键入口={(prologuesMatch ? "匹配" : "不匹配")}）"
                : $"PE64 TS=0x{timestamp:X8} Img=0x{sizeOfImage:X8} EP=0x{entryPoint:X}（结构与 Steam 原版 0.9.4.25 不同）";
            return new(true, true, timestamp, sizeOfImage, entryPoint, layoutMatches, prologuesMatch, summary);
        }
        catch (Exception e) when (e is IOException or EndOfStreamException)
        {
            return new(false, false, 0, 0, 0, false, false, "读取 EXE 结构失败");
        }
        finally
        {
            exe.Position = original;
        }
    }

    private static long RvaToFileOffset((uint Va, uint RawPtr, uint RawSize)[] sections, uint rva, int length)
    {
        foreach (var s in sections)
        {
            if (rva >= s.Va && (long)(rva - s.Va) + length <= s.RawSize)
                return s.RawPtr + (rva - s.Va);
        }
        return -1;
    }

    public static string? Rejection(string version, string executableHash, string dataHash, GameDataRuntime runtime) =>
        Rejection(version, executableHash, dataHash, runtime, null);

    public static string? Rejection(
        string version,
        string executableHash,
        string dataHash,
        GameDataRuntime runtime,
        ExecutableFingerprint? pe)
    {
        if (runtime == GameDataRuntime.VirtualMachine)
            return "检测到 GameMaker VM 数据包（非空 CODE，常见于 beta9425 / modbranch / MSL 模组版）。当前助手桥接仅适配 Steam 正式分支 0.9.4.25 的 YYC 原生版本，VM 分支运行机制不同无法直接连接；存档自动备份与历史管理无需连接游戏即可继续使用。如需切回原版：在 Steam 右键 Stoneshard → 属性 → 测试版 → 选择“无”（切分支前请先备份存档，勿手动替换 data.win）。请反馈模组名称、版本及下方指纹。";
        if (!string.Equals(executableHash, GameSession.SupportedHash, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(executableHash, GameSession.UncappedHash, StringComparison.OrdinalIgnoreCase))
        {
            string extra = pe is null ? "" : $"\nPE 诊断：{pe.Summary}";
            return $"当前游戏 {version} 的可执行文件与已适配的 Steam 原版 0.9.4.25 不一致（可能为非 Steam 打包版、旧版/新版或打过未知补丁），已停止连接以确保安全；存档自动备份与历史管理仍可独立使用。请反馈游戏版本、商店来源、模组名称及下方指纹。{extra}";
        }
        if (!string.Equals(dataHash, SupportedDataHash, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(dataHash, IsolatedDataHash, StringComparison.OrdinalIgnoreCase))
            return "游戏数据包（data.win）与已适配的 Steam 原版 0.9.4.25 不同，可能来自模组或其他版本，已停止连接；存档自动备份与历史管理仍可独立使用。Steam 原版用户可右键游戏验证文件完整性（注意：若打过突破 30 级补丁会一并还原）。请反馈模组名称、版本及下方指纹。";
        return null;
    }

    public static ConnectionDiagnostic ClassifyWin32AccessError(
        string stage,
        int win32Error,
        bool processElevated,
        string? bridgePath = null)
    {
        // ERROR_ACCESS_DENIED (5)
        if (win32Error == 5)
        {
            if (!processElevated)
            {
                return new(
                    ConnectionIssueKind.ElevationRequired,
                    $"连接游戏失败（{stage} 拒绝访问，错误码 5）：游戏可能正以管理员权限运行，当前助手权限不足。",
                    "请点击「以管理员身份重启助手」，或在游戏快捷方式属性中取消“以管理员身份运行”。");
            }
            return new(
                ConnectionIssueKind.AntivirusOrAccessDenied,
                $"连接游戏失败（{stage} 拒绝访问，错误码 5）：助手已是管理员权限，仍被系统或安全软件拦截。",
                "常见于 Windows Defender / 360 / 火绒拦截了进程连接或 StoneshardBridge.dll。请检查安全软件拦截记录并将助手完整目录加入信任区后重试。");
        }

        // ERROR_FILE_NOT_FOUND (2) / ERROR_PATH_NOT_FOUND (3) / ERROR_MOD_NOT_FOUND (126)
        if (win32Error is 2 or 3 or 126)
        {
            string target = string.IsNullOrWhiteSpace(bridgePath) ? "StoneshardBridge.dll" : bridgePath;
            return new(
                ConnectionIssueKind.MissingBridgeDll,
                $"连接组件加载失败（{stage}，错误码 {win32Error}）：找不到或无法加载 {target}。",
                "请确认已将压缩包完整解压到本地文件夹（不要直接在压缩包内运行），并检查安全软件是否隔离了 StoneshardBridge.dll。");
        }

        return new(
            ConnectionIssueKind.Unknown,
            $"连接游戏失败（{stage}，系统错误码 {win32Error}）。",
            "请确认游戏已进入主菜单或地图界面，若持续失败请点击“复制连接诊断”反馈。");
    }

    public static string Fingerprints(string executableHash, string dataHash) =>
        $"\nEXE SHA256: {executableHash}\ndata.win SHA256: {dataHash}";
}
