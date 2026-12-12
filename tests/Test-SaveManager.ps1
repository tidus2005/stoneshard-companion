#requires -Version 7.0
param()
$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path -Parent $PSScriptRoot) 'src\Overlay\Assets\SaveManager\Core.ps1') -LibraryOnly

$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('Stoneshard-manager-tests-' + [guid]::NewGuid().ToString('N'))
$SaveParent = Join-Path $testRoot 'local'
$SaveRoot = Join-Path $SaveParent 'StoneShard'
$BackupRoot = Join-Path $testRoot 'backups'
$LatestArchive = Join-Path $BackupRoot 'Stoneshard-latest.zip'
$gameBefore = @(Get-Process StoneShard -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Id)
$passed = [Collections.Generic.List[string]]::new()

function Assert-That([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw "ASSERTION FAILED: $Message" }
}
function Expect-Failure([scriptblock]$Action, [string]$Expected) {
    $failed = $false
    try { & $Action | Out-Null } catch {
        $failed = $true
        Assert-That ($_.Exception.Message -like "*$Expected*") "Unexpected error: $($_.Exception.Message)"
    }
    Assert-That $failed 'The operation should have refused the restore'
}

try {
    New-Item -ItemType Directory -Path (Join-Path $SaveRoot 'characters_v1\character_3\exitsave_1'),$BackupRoot -Force | Out-Null
    $dataFile = Join-Path $SaveRoot 'characters_v1\character_3\exitsave_1\data.sav'
    [IO.File]::WriteAllText($dataFile, 'ALIVE_01')
    [IO.File]::WriteAllText((Join-Path $SaveRoot 'characters_v1\characters.map'), 'CHARACTER_3')
    [IO.File]::WriteAllText((Join-Path $SaveRoot 'settings.ini'), 'settings')
    $hidden = Join-Path $SaveRoot 'hidden.sav'
    [IO.File]::WriteAllText($hidden, 'hidden-save')
    (Get-Item -LiteralPath $hidden).Attributes = [IO.FileAttributes]::Hidden
    $base = New-FullBackup -UpdateLatest
    Assert-That ($base.Files -eq 4) 'Hidden files must be included in the ZIP and verified'
    $passed.Add('Full backup including hidden file; ZIP extraction/hash validation; latest refresh')

    $oldTime = (Get-Item -LiteralPath $dataFile).LastWriteTimeUtc
    [IO.File]::WriteAllText($dataFile, 'DEAD__01')
    (Get-Item -LiteralPath $dataFile).LastWriteTimeUtc = $oldTime
    $extra = Join-Path $SaveRoot 'death-only.sav'
    [IO.File]::WriteAllText($extra, 'extra')
    $deadSignature = Get-TreeSignature $SaveRoot
    $directoryIdBefore = (& fsutil.exe file queryfileid $SaveRoot | Out-String).Trim()
    Assert-That ($LASTEXITCODE -eq 0) 'Can inspect original directory identity'
    $restore = Restore-SaveArchive -ArchivePath $base.Archive
    $directoryIdAfter = (& fsutil.exe file queryfileid $SaveRoot | Out-String).Trim()
    Assert-That ($directoryIdBefore -eq $directoryIdAfter) 'Running game must keep the same save directory identity'
    Assert-That (Test-SameTree $base.Signature (Get-TreeSignature $SaveRoot)) 'Full tree equality after restore'
    Assert-That (-not (Test-Path -LiteralPath $extra)) 'Extra files must not survive restore'
    Assert-That ((Get-FileHash -LiteralPath $base.Archive).Hash -eq $base.Hash) 'Original archive immutable'
    $safetyCheck = Join-Path $testRoot 'safety-check'
    Expand-Archive -LiteralPath $restore.SafetyArchive -DestinationPath $safetyCheck
    Assert-That (Test-SameTree $deadSignature (Get-TreeSignature (Join-Path $safetyCheck 'StoneShard'))) 'Pre-restore backup matches dead state'
    $passed.Add('Live file replacement preserving directory identity; same-size/same-time change; extra removal; safety backup')

    $ordered = @(Get-BackupArchives)
    Assert-That ($ordered[0].Name -notlike 'Stoneshard-before-restore-*') 'Safety backup must not be default'
    (Get-Item -LiteralPath $LatestArchive).LastWriteTimeUtc = [datetime]::UtcNow.AddDays(-2)
    $ordered = @(Get-BackupArchives)
    Assert-That ($ordered[0].Name -eq [IO.Path]::GetFileName($base.Archive)) 'Old latest alias must not outrank newer history'
    $passed.Add('Backup sorting excludes newest safety snapshot and stale latest alias from default selection')

    $beforeInvalid = Get-TreeSignature $SaveRoot
    $bad = Join-Path $BackupRoot 'Stoneshard-bad.zip'
    Copy-Item -LiteralPath $base.Archive -Destination $bad
    [IO.File]::WriteAllText("$bad.sha256", ('0' * 64))
    Expect-Failure { Restore-SaveArchive $bad } '校验失败'
    Assert-That (Test-SameTree $beforeInvalid (Get-TreeSignature $SaveRoot)) 'Corrupt backup must not touch live saves'
    $passed.Add('Checksum rejection leaves current save intact')

    $missingCopy = Join-Path $testRoot 'removed-save'
    [IO.Directory]::Move($SaveRoot, $missingCopy)
    $missingResult = Restore-SaveArchive -ArchivePath $base.Archive
    Assert-That (Test-SameTree $base.Signature (Get-TreeSignature $SaveRoot)) 'Restore when whole save directory is missing'
    Assert-That ($null -eq $missingResult.SafetyArchive) 'No fake safety backup for absent source'
    $passed.Add('Restore after complete save-directory deletion')

    # An active writer must prevent replacement rather than yield a mixed snapshot.
    $writerJob = Start-ThreadJob -ArgumentList $dataFile -ScriptBlock {
        param($File)
        for ($i = 0; $i -lt 160; $i++) {
            [IO.File]::WriteAllText($File, "WRITER_$i")
            Start-Sleep -Milliseconds 40
        }
    }
    try {
        Start-Sleep -Milliseconds 400
        Expect-Failure { Restore-SaveArchive -ArchivePath $base.Archive } '写入存档'
    } finally {
        Stop-Job $writerJob -ErrorAction SilentlyContinue
        Remove-Job $writerJob -Force -ErrorAction SilentlyContinue
    }
    $passed.Add('Concurrent writer detected before file replacement')

    $traversalZip = Join-Path $BackupRoot 'Stoneshard-traversal.zip'
    $zip = [IO.Compression.ZipFile]::Open($traversalZip, [IO.Compression.ZipArchiveMode]::Create)
    try { [void]$zip.CreateEntry('../outside.sav') } finally { $zip.Dispose() }
    Expect-Failure { Restore-SaveArchive $traversalZip } '不安全的路径'
    Assert-That (-not (Test-Path -LiteralPath (Join-Path $BackupRoot 'outside.sav'))) 'Path traversal must not extract'
    $passed.Add('Archive path traversal rejected before extraction')

    # A file opened without delete sharing prevents the old tree from moving.
    $handle = [IO.File]::Open($dataFile, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    $lockedBefore = Get-TreeSignature $SaveRoot
    try { Expect-Failure { Restore-SaveArchive $base.Archive } '占用' }
    finally { $handle.Dispose() }
    Assert-That (Test-SameTree $lockedBefore (Get-TreeSignature $SaveRoot)) 'Locked-file failure preserves original tree'
    $passed.Add('Locked file fails safely without closing game or changing saves')

    # --- Managed SaveAutoProtector, SaveRetention & Connection Diagnostics tests ---
    $repoRoot = Split-Path -Parent $PSScriptRoot
    $coreDll = Join-Path $repoRoot 'src\Core\bin\Release\net8.0-windows\StoneshardCompanion.Core.dll'
    if (-not (Test-Path -LiteralPath $coreDll)) {
        & dotnet build (Join-Path $repoRoot 'src\Core\StoneshardCompanion.Core.csproj') -c Release --nologo | Out-Null
        Assert-That ($LASTEXITCODE -eq 0) 'Core assembly built for managed save tests'
    }
    [void][System.Reflection.Assembly]::LoadFrom($coreDll)

    $mRoot = Join-Path $testRoot 'managed'
    $mSaves = Join-Path $mRoot 'StoneShard'
    $mBackups = Join-Path $mRoot 'Backups'
    $mChar3 = Join-Path $mSaves 'characters_v1\character_3'
    $mExitDir = Join-Path $mChar3 'exitsave_1'
    $mBedDir = Join-Path $mChar3 'save_1'
    New-Item -ItemType Directory -Path $mExitDir,$mBedDir,$mBackups -Force | Out-Null

    $mBedSav = Join-Path $mBedDir 'data.sav'
    $mExitSav = Join-Path $mExitDir 'data.sav'
    [IO.File]::WriteAllText($mBedSav, 'BED_SAVE_01')
    (Get-Item -LiteralPath $mBedSav).LastWriteTimeUtc = [datetime]::UtcNow.AddMinutes(-30)
    [IO.File]::WriteAllText($mExitSav, 'EXIT_SAVE_01')
    (Get-Item -LiteralPath $mExitSav).LastWriteTimeUtc = [datetime]::UtcNow.AddMinutes(-5)
    [IO.File]::WriteAllText((Join-Path $mSaves 'characters_v1\characters.map'), 'INDEX_CHAR3')

    $svc = [StoneshardCompanion.SaveManagerService]::new([NullString]::Value, $mSaves, $mBackups)
    $manualRes = $svc.RunAsync([StoneshardCompanion.SaveOperation]::Backup).GetAwaiter().GetResult()
    $latestRes = $svc.RunAsync([StoneshardCompanion.SaveOperation]::Latest).GetAwaiter().GetResult()
    $preEnchantRes = $svc.SnapshotPreEnchantAsync().GetAwaiter().GetResult()
    # Create a pre-restore safety archive explicitly to verify retention never deletes Safety archives.
    $beforeSafety = Join-Path $mBackups 'Stoneshard-before-restore-2026-01-01_00-00-00-000-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.zip'
    Copy-Item -LiteralPath $manualRes.Archive -Destination $beforeSafety
    Copy-Item -LiteralPath ($manualRes.Archive + '.sha256') -Destination ($beforeSafety + '.sha256')

    $protector = [StoneshardCompanion.SaveAutoProtector]::new($svc)
    $protector.MinCooldown = [TimeSpan]::Zero
    try {
        # 1) Pre-session launch guard captures exitsave_1 & deduplicates unchanged tree
        $auto1 = $protector.OnGameSessionStartedAsync(12345).GetAwaiter().GetResult()
        Assert-That ($null -ne $auto1 -and -not $auto1.Skipped -and $null -ne $auto1.Result) 'Pre-session guard creates auto-exitsave archive'
        Assert-That ([IO.Path]::GetFileName($auto1.Result.Archive) -like 'Stoneshard-auto-exitsave-*') 'Exitsave presence uses auto-exitsave prefix'

        $dedup = $protector.CaptureIfChangedAsync([StoneshardCompanion.SaveRetention]::AutoSessionPrefix, $true).GetAwaiter().GetResult()
        Assert-That ($null -ne $dedup -and $dedup.Skipped) 'Identical save tree deduplicated without writing duplicate ZIP'
        $passed.Add('Auto-backup pre-session launch guard and content-hash deduplication')

        # 2) Categorization, filters, and QuickBackupSelection manual-only isolation
        $listed = $svc.List()
        $manualItem = $listed | Where-Object { $_.Manual }
        $autoItem = $listed | Where-Object { $_.Auto }
        $preItem = $listed | Where-Object { $_.PreEnchant }
        $safetyItem = $listed | Where-Object { $_.Safety }
        Assert-That (@($manualItem).Count -eq 1 -and @($autoItem).Count -eq 1 -and @($preItem).Count -eq 1 -and @($safetyItem).Count -eq 1) 'Archive categories cleanly separated'
        Assert-That ($autoItem[0].AutoExitsave -and $autoItem[0].Kind -eq '自动保险 · 退出档') 'Auto-exitsave label matches'
        Assert-That ($preItem[0].Matches([StoneshardCompanion.SaveArchiveFilter]::Manual) -and -not $autoItem[0].Matches([StoneshardCompanion.SaveArchiveFilter]::Manual)) 'Filter matching separates manual vs auto'
        $quickTarget = [StoneshardCompanion.QuickBackupSelection]::Resolve($listed, [NullString]::Value)
        Assert-That ($null -ne $quickTarget -and $quickTarget.Path -eq $manualRes.Archive) 'QuickBackupSelection remains strictly pinned to manual backup'
        $passed.Add('Auto-backup archive categories, filters, and QuickBackupSelection isolation')

        # 3) Crash / missing-exitsave_1 & permadeath recovery candidate detection + unsaved minutes
        $mins = $protector.GetMinutesSinceLastSave()
        Assert-That ($null -ne $mins -and $mins -ge 4.0 -and $mins -le 7.0) "Minutes since last save accurate ($mins)"
        Assert-That ($null -eq $protector.DetectCrashRecoveryCandidate()) 'No false-positive crash candidate while exitsave_1 is intact'

        # Simulate scr_slotLoad deleting exitsave_1 on Continue followed by a crash (no newer save)
        Remove-Item -LiteralPath $mExitDir -Recurse -Force
        $crashCandidate = $protector.DetectCrashRecoveryCandidate()
        Assert-That ($null -ne $crashCandidate -and $crashCandidate.Archive.Path -eq $auto1.Result.Archive) 'Missing exitsave_1 after Continue triggers crash recovery candidate'
        Assert-That ($crashCandidate.MissingExitsaveCharacter -eq 'character_3' -and $crashCandidate.Reason -like '*exitsave_1*') 'Crash recovery candidate identifies character and exitsave_1'

        # Simulate normal subsequent bed save (newer than archived exitsave_1) -> clears candidate
        [IO.File]::WriteAllText($mBedSav, 'BED_SAVE_02_NEWER')
        (Get-Item -LiteralPath $mBedSav).LastWriteTimeUtc = [datetime]::UtcNow.AddMinutes(1)
        Assert-That ($null -eq $protector.DetectCrashRecoveryCandidate()) 'Newer bed save clears crash recovery banner (no false positive)'

        # Simulate permadeath character wipe -> triggers recovery candidate
        Remove-Item -LiteralPath $mChar3 -Recurse -Force
        $wipeCandidate = $protector.DetectCrashRecoveryCandidate()
        Assert-That ($null -ne $wipeCandidate -and $wipeCandidate.MissingExitsaveCharacter -eq 'character_3') 'Permadeath character wipe triggers crash recovery candidate'

        # Restore character_3 for retention test
        New-Item -ItemType Directory -Path $mExitDir -Force | Out-Null
        [IO.File]::WriteAllText($mExitSav, 'EXIT_SAVE_RESTORED')
        $passed.Add('Crash recovery candidate detection for missing exitsave_1, newer bed save clearance, permadeath wipe, and unsaved timer')

        # 4) Bounded retention: create 7 more auto-backups (total 8) capped at 5 -> oldest 3 auto deleted, manual/safety/pre-enchant/latest preserved
        for ($i = 1; $i -le 7; $i++) {
            [IO.File]::WriteAllText($mExitSav, "EXIT_SAVE_ROTATE_$i")
            $prefix = if ($i % 2 -eq 0) { [StoneshardCompanion.SaveRetention]::AutoExitsavePrefix } else { [StoneshardCompanion.SaveRetention]::AutoSessionPrefix }
            $res = $svc.AutoBackupAsync($prefix, [NullString]::Value, 5).GetAwaiter().GetResult()
            Assert-That (-not $res.Skipped -and $null -ne $res.Result) "Auto-backup round $i succeeded"
            Start-Sleep -Milliseconds 35
        }
        $afterList = $svc.List()
        $remainingAuto = @($afterList | Where-Object { $_.Auto })
        Assert-That ($remainingAuto.Count -eq 5) "Bounded retention keeps exactly 5 auto-backups (actual $($remainingAuto.Count))"
        Assert-That (-not (Test-Path -LiteralPath $auto1.Result.Archive) -and -not (Test-Path -LiteralPath ($auto1.Result.Archive + '.sha256'))) 'Oldest auto-backup and its .sha256 sidecar pruned'
        Assert-That (Test-Path -LiteralPath $manualRes.Archive) 'Manual backup NEVER pruned by auto retention'
        Assert-That (Test-Path -LiteralPath $latestRes.Archive) 'Latest current-state archive NEVER pruned by auto retention'
        Assert-That (Test-Path -LiteralPath (Join-Path $mBackups 'Stoneshard-latest.zip')) 'Stoneshard-latest.zip NEVER pruned by auto retention'
        Assert-That (Test-Path -LiteralPath $preEnchantRes.Archive) 'Pre-enchant snapshot NEVER pruned by auto retention'
        Assert-That (Test-Path -LiteralPath $beforeSafety) 'Pre-restore safety archive NEVER pruned by auto retention'
        $passed.Add('Bounded auto-backup retention prunes only excess auto archives+sidecars and preserves manual/safety/pre-enchant/latest')
    }
    finally {
        $protector.Dispose()
    }

    # 5) Connection diagnostics, Win32 classification, VM guidance & LaunchPreflight
    $tempRoot = [IO.Path]::GetTempPath()
    Assert-That ([StoneshardCompanion.LaunchPreflight]::IsTempArchivePath((Join-Path $tempRoot 'Temp1_StoneshardCompanion-0.3.37-win-x64.zip\StoneshardCompanion'), $tempRoot)) 'Explorer ZIP preview path detected'
    Assert-That ([StoneshardCompanion.LaunchPreflight]::IsTempArchivePath('C:\Users\Test\AppData\Local\Temp\Rar$EXa1234\StoneshardCompanion', 'C:\Users\Test\AppData\Local\Temp')) 'WinRAR temp extract path detected'
    Assert-That (-not [StoneshardCompanion.LaunchPreflight]::IsTempArchivePath('D:\Tools\StoneshardCompanion', $tempRoot)) 'Normal extracted local path allowed'
    $preflightDir = Join-Path $testRoot 'preflight-dir'
    New-Item -ItemType Directory -Path $preflightDir -Force | Out-Null
    $missingBridge = [StoneshardCompanion.LaunchPreflight]::Check($preflightDir, 'StoneshardBridge.dll', $tempRoot)
    Assert-That ($null -ne $missingBridge -and $missingBridge.Kind -eq [StoneshardCompanion.ConnectionIssueKind]::MissingBridgeDll) 'Missing StoneshardBridge.dll detected'
    [IO.File]::WriteAllText((Join-Path $preflightDir 'StoneshardBridge.dll'), 'stub')
    Assert-That ($null -eq [StoneshardCompanion.LaunchPreflight]::Check($preflightDir, 'StoneshardBridge.dll', $tempRoot)) 'Complete local directory passes preflight'

    $uacDiag = [StoneshardCompanion.GameCompatibility]::ClassifyWin32AccessError('OpenProcess', 5, $false)
    Assert-That ($uacDiag.Kind -eq [StoneshardCompanion.ConnectionIssueKind]::ElevationRequired) 'Un-elevated error 5 classified as ElevationRequired'
    $avDiag = [StoneshardCompanion.GameCompatibility]::ClassifyWin32AccessError('CreateRemoteThread', 5, $true)
    Assert-That ($avDiag.Kind -eq [StoneshardCompanion.ConnectionIssueKind]::AntivirusOrAccessDenied) 'Elevated error 5 classified as AntivirusOrAccessDenied'
    $vmMsg = [StoneshardCompanion.GameCompatibility]::Rejection('0.9.4.25', 'unknown', 'unknown', [StoneshardCompanion.GameDataRuntime]::VirtualMachine)
    Assert-That ($vmMsg -like '*beta9425*' -and $vmMsg -like '*modbranch*' -and $vmMsg -like '*测试版*') 'VM rejection includes beta9425/modbranch and Steam switch steps'
    $badPeStream = [IO.MemoryStream]::new([Text.Encoding]::ASCII.GetBytes('NOT_A_PE_FILE_AT_ALL'))
    $badPeStream.Position = 4
    $peInfo = [StoneshardCompanion.GameCompatibility]::InspectExecutable($badPeStream)
    Assert-That (-not $peInfo.ValidPe -and $badPeStream.Position -eq 4) 'InspectExecutable rejects non-PE cleanly and preserves stream position'
    $badPeStream.Dispose()
    $passed.Add('LaunchPreflight ZIP/missing-DLL checks, UAC vs AV classification, VM beta9425 guidance, and PE diagnostic safety')

    $gameAfter = @(Get-Process StoneShard -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Id)
    foreach ($gameId in $gameBefore) { Assert-That ($gameId -in $gameAfter) 'Existing game process must remain alive' }
    Assert-That (@(Get-ChildItem -LiteralPath $SaveParent -Force -Filter '.StoneShard-restore-*').Count -eq 0) 'No leaked restore work directories'
    Assert-That (@(Get-ChildItem -LiteralPath $BackupRoot -Force -Filter '.work-*').Count -eq 0) 'No leaked archive work directories'
    [pscustomobject]@{ Passed = $passed.Count; Checks = $passed.ToArray(); ExistingGameProcessesPreserved = $gameBefore; TestRoot = $testRoot } | ConvertTo-Json -Depth 4
}
finally {
    $tempParent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
    $resolvedTest = [IO.Path]::GetFullPath($testRoot)
    if ((Split-Path -Parent $resolvedTest) -ieq $tempParent -and
        (Split-Path -Leaf $resolvedTest) -match '^Stoneshard-manager-tests-[a-f0-9]{32}$' -and
        (Test-Path -LiteralPath $resolvedTest)) {
        Remove-Item -LiteralPath $resolvedTest -Recurse -Force
    }
}
