param([switch]$Publish,[string]$OutputRoot)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
Push-Location -LiteralPath $projectRoot
try {
    $zigCompiler = Join-Path $projectRoot '.tools\zig-windows-x86_64-0.13.0\zig.exe'
    if (-not (Test-Path -LiteralPath $zigCompiler)) {
        $zigCommand = Get-Command zig -ErrorAction SilentlyContinue
        if (-not $zigCommand) { throw 'Zig 0.13.0 is required. Place it in .tools or add zig to PATH.' }
        $zigCompiler = $zigCommand.Source
    }
    if ($OutputRoot) {
        if ($Publish) { throw 'Use OutputRoot for isolated development builds, without Publish.' }
        $devRoot = [IO.Path]::GetFullPath($OutputRoot, $projectRoot)
        $nativeOutput = Join-Path $devRoot 'native'
        New-Item -ItemType Directory -Force -Path $nativeOutput | Out-Null
        $bridgeOutput = Join-Path $nativeOutput 'StoneshardBridge.dll'
        & $zigCompiler cc -target x86_64-windows-gnu -shared -O2 native\Bridge\bridge.c -o $bridgeOutput -luser32 -lkernel32
        if ($LASTEXITCODE -ne 0) { throw 'Native bridge build failed.' }
        foreach ($entry in @(@('src/Probe/StoneshardCompanion.Probe.csproj','probe'),@('src/Overlay/StoneshardCompanion.csproj','app'))) {
            dotnet build $entry[0] -c Release --nologo --artifacts-path (Join-Path $devRoot 'build') -o (Join-Path $devRoot $entry[1]) "-p:BridgeLibrary=$bridgeOutput"
            if ($LASTEXITCODE -ne 0) { throw "Build failed: $($entry[0])" }
        }
        Write-Host "Development app ready: $devRoot\app\StoneshardCompanion.exe"
        return
    }
    New-Item -ItemType Directory -Force -Path 'artifacts\native' | Out-Null
    & $zigCompiler cc -target x86_64-windows-gnu -shared -O2 native\Bridge\bridge.c -o artifacts\native\StoneshardBridge.dll -luser32 -lkernel32
    if ($LASTEXITCODE -ne 0) { throw 'Native bridge build failed.' }
    dotnet build src\Probe\StoneshardCompanion.Probe.csproj -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Probe build failed.' }
    if ($Publish) {
        $version = ([xml](Get-Content -LiteralPath 'src\Overlay\StoneshardCompanion.csproj' -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
        $releaseFolder = Join-Path $projectRoot "artifacts\release\StoneshardCompanion-$version"
        dotnet publish src\Overlay\StoneshardCompanion.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o $releaseFolder --nologo
        if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
        $startCmd = @"
@echo off
chcp 65001 >nul
setlocal
if not exist "%~dp0StoneshardBridge.dll" (
    echo.
    echo [晶石助手] 缺少游戏连接组件：StoneshardBridge.dll
    echo.
    echo 常见原因：
    echo   1. 直接在压缩包内双击运行，未先“全部解压缩”到本地文件夹；
    echo   2. 仅复制了主程序，未保留同目录的 StoneshardBridge.dll；
    echo   3. 安全软件（Windows Defender / 360 / 火绒）误隔离了 StoneshardBridge.dll。
    echo.
    echo 解决方法：请先右键压缩包“全部解压缩”到普通文件夹（例如 D:\StoneshardCompanion），
    echo 并将该目录加入安全软件信任区后再双击 Start.cmd。
    echo.
    pause
    exit /b 1
)
start "" "%~dp0StoneshardCompanion.exe"
"@
        [IO.File]::WriteAllText((Join-Path $releaseFolder 'Start.cmd'), ($startCmd -replace "`r?`n", "`r`n") + "`r`n", [Text.UTF8Encoding]::new($false))
        Copy-Item -LiteralPath 'docs\使用说明.md' -Destination (Join-Path $releaseFolder '使用说明.md')
        foreach ($notice in @('LICENSE', 'THIRD_PARTY_NOTICES.md')) {
            Copy-Item -LiteralPath $notice -Destination (Join-Path $releaseFolder $notice)
        }
        $releaseHashes = [ordered]@{}
        foreach ($releaseFile in (Get-ChildItem -LiteralPath $releaseFolder -Recurse -File | Where-Object Name -ne 'SHA256.json' | Sort-Object FullName)) {
            $releaseRelative = [IO.Path]::GetRelativePath($releaseFolder, $releaseFile.FullName)
            $releaseHashes[$releaseRelative] = (Get-FileHash -LiteralPath $releaseFile.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        }
        $releaseHashes | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $releaseFolder 'SHA256.json') -Encoding utf8
        $zip = Join-Path $projectRoot "artifacts\release\StoneshardCompanion-$version-win-x64.zip"
        Compress-Archive -LiteralPath $releaseFolder -DestinationPath $zip -Force
        $zipHash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
        "$zipHash  $([IO.Path]::GetFileName($zip))" | Set-Content -LiteralPath ($zip + '.sha256') -Encoding ascii
        Write-Host "Ready: $releaseFolder\StoneshardCompanion.exe"
        Write-Host "Package: $zip"
    } else {
        dotnet build src\Overlay\StoneshardCompanion.csproj -c Release --nologo
        if ($LASTEXITCODE -ne 0) { throw 'Overlay build failed.' }
    }
} finally { Pop-Location }
