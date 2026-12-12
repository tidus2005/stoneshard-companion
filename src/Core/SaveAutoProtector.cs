using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StoneshardCompanion;

public sealed record CrashRecoveryCandidate(
    SaveArchive Archive,
    string Reason,
    string? MissingExitsaveCharacter,
    DateTimeOffset? ArchiveSavedAt,
    string? ArchiveSlot);

public sealed record AutoProtectEvent(
    string Kind,
    string Message,
    SaveArchive? Archive = null,
    CrashRecoveryCandidate? Recovery = null);

// Automatic read-only safety backups + exitsave crash-loss detection.
// Never mutates live game saves or overrides QuickBackupSelection manual targets.
public sealed class SaveAutoProtector : IDisposable
{
    private readonly Func<SaveManagerService> serviceProvider;
    private readonly Func<bool> isEnabled;
    private readonly Func<int> maxArchives;
    private readonly Action<AutoProtectEvent>? onEvent;
    private readonly Action<string>? log;
    private readonly SemaphoreSlim runLock = new(1, 1);
    private readonly object watcherSync = new();

    private FileSystemWatcher? watcher;
    private Timer? debounceTimer;
    private string? watchedRoot;
    private string? pendingPrefix;
    private long lastAutoBackupTick;
    private int lastProtectedPid;
    private bool disposed;

    public TimeSpan DebounceDelay { get; set; } = TimeSpan.FromMilliseconds(2500);
    public TimeSpan MinCooldown { get; set; } = TimeSpan.FromSeconds(10);
    public string? LastTreeHash { get; private set; }
    public string? LastAutoArchive { get; private set; }
    public CrashRecoveryCandidate? LatestRecovery { get; private set; }

    public SaveAutoProtector(
        SaveManagerService service,
        Func<bool>? isEnabled = null,
        Func<int>? maxArchives = null,
        Action<AutoProtectEvent>? onEvent = null,
        Action<string>? log = null)
        : this(() => service, isEnabled, maxArchives, onEvent, log)
    {
    }

    public SaveAutoProtector(
        Func<SaveManagerService> serviceProvider,
        Func<bool>? isEnabled = null,
        Func<int>? maxArchives = null,
        Action<AutoProtectEvent>? onEvent = null,
        Action<string>? log = null)
    {
        this.serviceProvider = serviceProvider;
        this.isEnabled = isEnabled ?? (() => true);
        this.maxArchives = maxArchives ?? (() => SaveRetention.DefaultMaxArchives);
        this.onEvent = onEvent;
        this.log = log;
    }

    public void StartWatching()
    {
        lock (watcherSync)
        {
            if (disposed) return;
            var service = serviceProvider();
            string root;
            try { root = SavePaths.ResolveDirectoryRoot(service.SaveRoot); }
            catch (IOException) { return; }
            if (!Directory.Exists(root)) return;
            if (watcher is not null && string.Equals(watchedRoot, root, StringComparison.OrdinalIgnoreCase))
                return;

            StopWatchingLocked();
            watchedRoot = root;
            debounceTimer = new Timer(_ => _ = FlushPendingWatcherBackupAsync(), null, Timeout.Infinite, Timeout.Infinite);
            watcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.DirectoryName,
                EnableRaisingEvents = true
            };
            watcher.Changed += OnFileEvent;
            watcher.Created += OnFileEvent;
            watcher.Renamed += OnRenameEvent;
            watcher.Deleted += OnFileEvent;
            watcher.Error += (_, e) => log?.Invoke("auto-backup-watcher-error " + e.GetException().Message);
        }
    }

    public void StopWatching()
    {
        lock (watcherSync) StopWatchingLocked();
    }

    private void StopWatchingLocked()
    {
        if (watcher is not null)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
            watcher = null;
        }
        debounceTimer?.Dispose();
        debounceTimer = null;
        watchedRoot = null;
        pendingPrefix = null;
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e) => ScheduleWatchEvent(e.FullPath, e.ChangeType == WatcherChangeTypes.Deleted);
    private void OnRenameEvent(object sender, RenamedEventArgs e) => ScheduleWatchEvent(e.FullPath, false);

    private void ScheduleWatchEvent(string fullPath, bool deleted)
    {
        if (disposed || !isEnabled()) return;
        string normalized = fullPath.Replace('\\', '/');
        if (!normalized.Contains("/characters_v1/", StringComparison.OrdinalIgnoreCase)) return;

        // Deletions alone (e.g. scr_slotLoad removing exitsave_1 on Continue) must NOT
        // immediately overwrite the protected exitsave snapshot; only new/updated saves trigger backup.
        if (deleted) return;

        // Only react to real save-slot writes (data.sav / save.map), NOT characters.map alone:
        // scr_slotLoad rewrites characters.map right after deleting exitsave_1 on Continue.
        string fileName = Path.GetFileName(fullPath);
        bool relevant = fileName.Equals("data.sav", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("save.map", StringComparison.OrdinalIgnoreCase);
        if (!relevant) return;

        bool isExitsave = normalized.Contains("/exitsave_1/", StringComparison.OrdinalIgnoreCase);
        lock (watcherSync)
        {
            if (disposed || debounceTimer is null) return;
            if (isExitsave || pendingPrefix is null)
                pendingPrefix = isExitsave ? SaveRetention.AutoExitsavePrefix : SaveRetention.AutoSessionPrefix;
            debounceTimer.Change(DebounceDelay, Timeout.InfiniteTimeSpan);
        }
    }

    private async Task FlushPendingWatcherBackupAsync()
    {
        string? prefix;
        lock (watcherSync)
        {
            if (disposed) return;
            prefix = pendingPrefix;
            pendingPrefix = null;
        }
        if (prefix is null || !isEnabled()) return;
        await CaptureIfChangedAsync(prefix, bypassCooldown: false);
    }

    // Trigger A — Pre-Session Launch Guard: capture BEFORE the player clicks Continue
    // and Stoneshard's scr_slotLoad deletes exitsave_1 from disk.
    public async Task<AutoBackupOutcome?> OnGameSessionStartedAsync(int pid, CancellationToken token = default)
    {
        if (disposed || !isEnabled()) return null;
        if (pid > 0 && pid == lastProtectedPid) return null;
        lastProtectedPid = pid;
        StartWatching();

        var service = serviceProvider();
        bool hasExitsave = HasAnyExitsave(service.SaveRoot);
        string prefix = hasExitsave ? SaveRetention.AutoExitsavePrefix : SaveRetention.AutoSessionPrefix;
        return await CaptureIfChangedAsync(prefix, bypassCooldown: true, token: token);
    }

    // Trigger C — Game Exit / Crash Detection: check after a brief settle window
    // whether exitsave_1 or an active character disappeared without a newer save.
    public async Task<CrashRecoveryCandidate?> OnGameSessionExitedAsync(int settleDelayMs = 500, CancellationToken token = default)
    {
        if (disposed) return null;
        if (settleDelayMs > 0)
            await Task.Delay(settleDelayMs, token);

        var candidate = await Task.Run(DetectCrashRecoveryCandidate, token);
        LatestRecovery = candidate;
        if (candidate is not null)
        {
            log?.Invoke($"auto-backup-crash-candidate archive={candidate.Archive.Name} char={candidate.MissingExitsaveCharacter ?? "-"} reason={candidate.Reason}");
            onEvent?.Invoke(new("crash-recovery", candidate.Reason, candidate.Archive, candidate));
        }
        return candidate;
    }

    public async Task<AutoBackupOutcome?> CaptureIfChangedAsync(string prefix, bool bypassCooldown = false, CancellationToken token = default)
    {
        if (disposed || !isEnabled()) return null;
        if (!SaveRetention.IsAutoManagedPrefix(prefix))
            throw new ArgumentException("不支持的自动保险前缀。", nameof(prefix));

        if (!await runLock.WaitAsync(0, token))
            return null;
        try
        {
            var service = serviceProvider();
            if (service.Busy || !Directory.Exists(service.SaveRoot))
                return null;

            long now = Environment.TickCount64;
            long minGapMs = (long)Math.Max(0, MinCooldown.TotalMilliseconds);
            if (!bypassCooldown && lastAutoBackupTick > 0 && now - lastAutoBackupTick < minGapMs)
            {
                // Reschedule once after the remaining AV-safe cooldown elapses.
                long waitMs = Math.Max(250, minGapMs - (now - lastAutoBackupTick) + 200);
                lock (watcherSync)
                {
                    if (!disposed && debounceTimer is not null)
                    {
                        pendingPrefix = prefix == SaveRetention.AutoExitsavePrefix ? prefix : (pendingPrefix ?? prefix);
                        debounceTimer.Change(TimeSpan.FromMilliseconds(waitMs), Timeout.InfiniteTimeSpan);
                    }
                }
                return null;
            }

            int limit = SaveRetention.ClampLimit(maxArchives());
            var outcome = await service.AutoBackupAsync(prefix, LastTreeHash, limit, skipIfBusy: true, token: token);
            if (!string.IsNullOrEmpty(outcome.TreeHash))
                LastTreeHash = outcome.TreeHash;

            if (!outcome.Skipped && outcome.Result is not null)
            {
                lastAutoBackupTick = Environment.TickCount64;
                LastAutoArchive = outcome.Result.Archive;
                var info = new FileInfo(outcome.Result.Archive);
                var archive = new SaveArchive(info.FullName, info.Name, info.LastWriteTime, info.Length, Safety: false, Latest: false);
                string message = $"自动保险已更新（{archive.Kind} · {DateTime.Now:HH:mm:ss}）";
                log?.Invoke($"auto-backup-ok prefix={prefix} files={outcome.Result.Files} pruned={outcome.Pruned} archive={archive.Name}");
                onEvent?.Invoke(new("backup-created", message, archive));
            }
            return outcome;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"auto-backup-failed prefix={prefix} {e.Message}");
            onEvent?.Invoke(new("backup-failed", "自动保险暂未完成：" + e.Message));
            return null;
        }
        finally
        {
            runLock.Release();
        }
    }

    public CrashRecoveryCandidate? DetectCrashRecoveryCandidate()
    {
        var service = serviceProvider();
        IReadOnlyList<SaveArchive> archives;
        try { archives = service.List(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        var candidate = DetectCrashRecoveryCandidate(service.SaveRoot, archives);
        LatestRecovery = candidate;
        return candidate;
    }

    public double? GetMinutesSinceLastSave(DateTime? utcNow = null) =>
        GetMinutesSinceLastSave(serviceProvider().SaveRoot, utcNow);

    public static bool HasAnyExitsave(string saveRoot)
    {
        try
        {
            string resolved = SavePaths.ResolveDirectoryRoot(saveRoot);
            string chars = Path.Combine(resolved, "characters_v1");
            if (!Directory.Exists(chars)) return false;
            foreach (string dir in Directory.EnumerateDirectories(chars, "character_*"))
            {
                if (File.Exists(Path.Combine(dir, "exitsave_1", "data.sav")))
                    return true;
            }
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static double? GetMinutesSinceLastSave(string saveRoot, DateTime? utcNow = null)
    {
        try
        {
            string resolved = SavePaths.ResolveDirectoryRoot(saveRoot);
            string chars = Path.Combine(resolved, "characters_v1");
            if (!Directory.Exists(chars)) return null;
            DateTime newest = DateTime.MinValue;
            foreach (string character in Directory.EnumerateDirectories(chars, "character_*"))
            {
                foreach (string slot in Directory.EnumerateDirectories(character))
                {
                    string sav = Path.Combine(slot, "data.sav");
                    if (!File.Exists(sav)) continue;
                    DateTime written = File.GetLastWriteTimeUtc(sav);
                    if (written > newest) newest = written;
                }
            }
            if (newest == DateTime.MinValue) return null;
            DateTime now = utcNow ?? DateTime.UtcNow;
            return Math.Max(0, (now - newest).TotalMinutes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static CrashRecoveryCandidate? DetectCrashRecoveryCandidate(string saveRoot, IReadOnlyList<SaveArchive> archives)
    {
        var autoArchives = archives
            .Where(a => a.Auto && File.Exists(a.Path))
            .OrderByDescending(a => a.Modified)
            .ToArray();
        if (autoArchives.Length == 0)
            return null;

        var newestAuto = autoArchives[0];
        string? resolvedSaveRoot = null;
        try { resolvedSaveRoot = SavePaths.ResolveDirectoryRoot(saveRoot); }
        catch (IOException) { }

        string? charsDir = resolvedSaveRoot is null ? null : Path.Combine(resolvedSaveRoot, "characters_v1");
        if (resolvedSaveRoot is null || !Directory.Exists(resolvedSaveRoot) || charsDir is null || !Directory.Exists(charsDir))
        {
            var meta = InspectArchiveSummary(newestAuto.Path);
            return new(
                newestAuto,
                "检测到当前游戏存档目录缺失或为空，可使用最近一次自动保险备份一键恢复。",
                null,
                meta.SavedAt ?? new DateTimeOffset(newestAuto.Modified),
                meta.Slot);
        }

        // Inspect newest auto archive first, plus newest exitsave auto-archive if different.
        var toInspect = new List<SaveArchive> { newestAuto };
        var newestExitsave = autoArchives.FirstOrDefault(a => a.AutoExitsave && !string.Equals(a.Path, newestAuto.Path, StringComparison.OrdinalIgnoreCase));
        if (newestExitsave is not null)
            toInspect.Add(newestExitsave);

        foreach (var archive in toInspect)
        {
            var candidate = InspectArchiveForLoss(archive, charsDir);
            if (candidate is not null)
                return candidate;
        }
        return null;
    }

    private static CrashRecoveryCandidate? InspectArchiveForLoss(SaveArchive archive, string charsDir)
    {
        try
        {
            using var zip = ZipFile.OpenRead(archive.Path);
            var archivedCharacters = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            var archivedExitsaves = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            string? archivedLastChar = ReadLastCharacterFromZip(zip);

            foreach (var entry in zip.Entries)
            {
                string norm = entry.FullName.Replace('\\', '/');
                var match = Regex.Match(norm, @"(?:^|/)characters_v1/(character_[0-9]+)/([^/]+)/data\.sav$", RegexOptions.IgnoreCase);
                if (!match.Success) continue;

                string character = match.Groups[1].Value;
                string slot = match.Groups[2].Value;
                DateTime entryTime = ReadSaveDateTimeFromZip(zip, norm) ?? entry.LastWriteTime.UtcDateTime;

                if (!archivedCharacters.TryGetValue(character, out var prevCharTime) || entryTime > prevCharTime)
                    archivedCharacters[character] = entryTime;

                if (slot.Equals("exitsave_1", StringComparison.OrdinalIgnoreCase))
                    archivedExitsaves[character] = entryTime;
            }

            // Priority 1: A character directory vanished completely (e.g. permadeath deletion or corrupted wipe).
            var orderedChars = archivedCharacters.Keys
                .OrderByDescending(c => string.Equals(c, archivedLastChar, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(c => archivedCharacters[c]);

            foreach (string character in orderedChars)
            {
                string liveCharDir = Path.Combine(charsDir, character);
                bool hasLiveSave = Directory.Exists(liveCharDir)
                    && Directory.EnumerateDirectories(liveCharDir).Any(slotDir => File.Exists(Path.Combine(slotDir, "data.sav")));
                if (!hasLiveSave)
                {
                    return new(
                        archive,
                        $"检测到角色 {character} 的本地存档已消失（可能因异常退出或铁人死亡），最近自动保险备份可一键恢复。",
                        character,
                        new DateTimeOffset(archivedCharacters[character], TimeSpan.Zero),
                        archivedExitsaves.ContainsKey(character) ? $"{character}/exitsave_1" : character);
                }
            }

            // Priority 2: exitsave_1 existed in the auto-backup, disappeared on disk (scr_slotLoad deletes
            // exitsave_1 on Continue), and no newer save slot was written afterwards (crash signature).
            var orderedExits = archivedExitsaves.Keys
                .OrderByDescending(c => string.Equals(c, archivedLastChar, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(c => archivedExitsaves[c]);

            foreach (string character in orderedExits)
            {
                string liveCharDir = Path.Combine(charsDir, character);
                string liveExitSav = Path.Combine(liveCharDir, "exitsave_1", "data.sav");
                if (File.Exists(liveExitSav))
                    continue;

                DateTime archivedExitUtc = archivedExitsaves[character];
                DateTime newestLiveSlotUtc = GetNewestLiveSlotTimeUtc(liveCharDir);
                // Allow a 2-second FAT/ZIP timestamp granularity margin.
                if (newestLiveSlotUtc <= archivedExitUtc.AddSeconds(2))
                {
                    return new(
                        archive,
                        $"检测到角色 {character} 的退出档（exitsave_1）在读档后消失且未生成更新存档（可能发生闪退），最近自动保险备份可一键恢复。",
                        character,
                        new DateTimeOffset(archivedExitUtc, TimeSpan.Zero),
                        $"{character}/exitsave_1");
                }
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            return null;
        }

        return null;
    }

    private static DateTime GetNewestLiveSlotTimeUtc(string liveCharDir)
    {
        DateTime newest = DateTime.MinValue;
        if (!Directory.Exists(liveCharDir)) return newest;
        foreach (string slotDir in Directory.EnumerateDirectories(liveCharDir))
        {
            string sav = Path.Combine(slotDir, "data.sav");
            if (!File.Exists(sav)) continue;
            DateTime t = ReadSaveDateTimeFromDisk(Path.Combine(slotDir, "save.map")) ?? File.GetLastWriteTimeUtc(sav);
            if (t > newest) newest = t;
        }
        return newest;
    }

    private static (DateTimeOffset? SavedAt, string? Slot) InspectArchiveSummary(string archivePath)
    {
        try
        {
            var preview = SavePreviews.ReadLatest(archivePath);
            if (preview is not null)
                return (preview.SavedAt, preview.Slot.Replace("/preview.png", "", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is IOException or InvalidDataException) { }
        return (null, null);
    }

    private static string? ReadLastCharacterFromZip(ZipArchive zip)
    {
        var entry = zip.GetEntry("StoneShard/characters_v1/characters.map")
            ?? zip.GetEntry("characters_v1/characters.map");
        if (entry is null || entry.Length > 65536) return null;
        using var doc = ReadCompressedMap(entry);
        if (doc?.RootElement.ValueKind == JsonValueKind.Object
            && doc.RootElement.TryGetProperty("lastCharacter", out var val)
            && val.ValueKind == JsonValueKind.String)
            return val.GetString();
        return null;
    }

    private static DateTime? ReadSaveDateTimeFromZip(ZipArchive zip, string dataSavEntryName)
    {
        string mapName = dataSavEntryName[..^"data.sav".Length] + "save.map";
        var entry = zip.GetEntry(mapName);
        if (entry is null || entry.Length > 65536) return null;
        using var doc = ReadCompressedMap(entry);
        return ExtractOaDateUtc(doc);
    }

    private static DateTime? ReadSaveDateTimeFromDisk(string saveMapPath)
    {
        if (!File.Exists(saveMapPath)) return null;
        try
        {
            var info = new FileInfo(saveMapPath);
            if (info.Length == 0 || info.Length > 65536) return null;
            using var fs = new FileStream(saveMapPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var z = new ZLibStream(fs, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buf = new byte[4096];
            int n;
            while ((n = z.Read(buf)) > 0)
            {
                if (output.Length + n > 65536) return null;
                output.Write(buf, 0, n);
            }
            var reader = new Utf8JsonReader(output.ToArray());
            using var doc = JsonDocument.ParseValue(ref reader);
            return ExtractOaDateUtc(doc);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException)
        {
            return null;
        }
    }

    private static JsonDocument? ReadCompressedMap(ZipArchiveEntry entry)
    {
        try
        {
            using var source = entry.Open();
            using var z = new ZLibStream(source, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buf = new byte[4096];
            int n;
            while ((n = z.Read(buf)) > 0)
            {
                if (output.Length + n > 65536) return null;
                output.Write(buf, 0, n);
            }
            var reader = new Utf8JsonReader(output.ToArray());
            return JsonDocument.ParseValue(ref reader);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException)
        {
            return null;
        }
    }

    private static DateTime? ExtractOaDateUtc(JsonDocument? doc)
    {
        if (doc?.RootElement.ValueKind == JsonValueKind.Object
            && doc.RootElement.TryGetProperty("dateTime", out var time)
            && time.ValueKind == JsonValueKind.Number
            && time.TryGetDouble(out double oa)
            && oa is > 0 and < 2958465)
            return DateTime.SpecifyKind(DateTime.FromOADate(oa), DateTimeKind.Utc);
        return null;
    }

    public void Dispose()
    {
        lock (watcherSync)
        {
            if (disposed) return;
            disposed = true;
            StopWatchingLocked();
        }
        runLock.Dispose();
    }
}
