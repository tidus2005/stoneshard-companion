namespace StoneshardCompanion;

// Bounded pruning strictly for companion-managed automatic safety backups.
// Manual backups, pre-operation safety backups, pre-enchant snapshots,
// latest aliases and legacy archives are never eligible for pruning.
public static class SaveRetention
{
    public const int DefaultMaxArchives = 15;
    public const int MinArchives = 5;
    public const int MaxArchives = 50;

    public const string AutoExitsavePrefix = "Stoneshard-auto-exitsave";
    public const string AutoSessionPrefix = "Stoneshard-auto-session";
    public const string PreEnchantPrefix = "Stoneshard-pre-enchant";

    public static int ClampLimit(int maxArchives) => Math.Clamp(maxArchives, MinArchives, MaxArchives);

    public static bool IsAutoManagedPrefix(string prefix) =>
        string.Equals(prefix, AutoExitsavePrefix, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(prefix, AutoSessionPrefix, StringComparison.OrdinalIgnoreCase);

    public static bool IsAutoManagedArchiveName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || !fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return false;
        return fileName.StartsWith(AutoExitsavePrefix + "-", StringComparison.OrdinalIgnoreCase) ||
               fileName.StartsWith(AutoSessionPrefix + "-", StringComparison.OrdinalIgnoreCase);
    }

    public static int Prune(string backupRoot, int maxArchives = DefaultMaxArchives, string? protectArchive = null)
    {
        string resolved = SavePaths.ResolveDirectoryRoot(backupRoot);
        if (!Directory.Exists(resolved)) return 0;
        string lockPath = Path.Combine(resolved, ".manager.lock");
        SavePaths.AssertNotLink(lockPath);
        using var guard = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        return PruneLocked(resolved, maxArchives, protectArchive);
    }

    // Caller must already hold .manager.lock on resolvedBackupRoot.
    internal static int PruneLocked(string resolvedBackupRoot, int maxArchives, string? protectArchive = null)
    {
        int limit = ClampLimit(maxArchives);
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(resolvedBackupRoot));
        string? protectedPath = string.IsNullOrWhiteSpace(protectArchive) ? null : Path.GetFullPath(protectArchive);

        var candidates = new DirectoryInfo(root)
            .EnumerateFiles("Stoneshard-auto-*.zip")
            .Where(f => IsAutoManagedArchiveName(f.Name) && !SavePaths.IsLink(f.FullName))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ThenByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (candidates.Length <= limit) return 0;

        int kept = 0;
        int pruned = 0;
        foreach (var file in candidates)
        {
            string full = Path.GetFullPath(file.FullName);
            bool isProtected = protectedPath is not null && string.Equals(full, protectedPath, StringComparison.OrdinalIgnoreCase);
            if (isProtected || kept < limit)
            {
                kept++;
                continue;
            }
            if (!string.Equals(Path.GetDirectoryName(full), root, StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                SavePaths.AssertNotLink(full);
                File.SetAttributes(full, FileAttributes.Normal);
                File.Delete(full);
                pruned++;

                string sidecar = full + ".sha256";
                if (File.Exists(sidecar))
                {
                    SavePaths.AssertNotLink(sidecar);
                    File.SetAttributes(sidecar, FileAttributes.Normal);
                    File.Delete(sidecar);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Keep backup publication resilient if an older auto-archive is locked.
            }
        }
        return pruned;
    }
}
