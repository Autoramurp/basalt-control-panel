#Requires -Version 5.1
param(
    [string]$Version = '3.1.32',
    [string]$FileVersion = '3.1.32.0',
    [string[]]$Architectures = @('x64', 'arm64'),
    [switch]$SkipBuild,
    [string]$LauncherSha256 = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$launcher = Join-Path $root 'Basalt控制台.exe'
$dist = Join-Path $root 'dist'
$script = Join-Path $root 'installer\BasaltControlPanel.iss'

function Get-VersionQuad([string]$text, [string]$label) {
    if ($text -match '(\d+)\.(\d+)\.(\d+)\.(\d+)') {
        return [System.Version]::new(
            [int]$Matches[1], [int]$Matches[2], [int]$Matches[3], [int]$Matches[4])
    }
    throw "$label 不是四段版本号：$text"
}

if ($Version -notmatch '^\d+\.\d+\.\d+(?:[-+][0-9A-Za-z.-]+)?$') {
    throw "版本标签无效：$Version（需要形如 3.1.30 或 3.1.30-rc1，不能带 v 前缀）"
}
if ($FileVersion -notmatch '^\d+\.\d+\.\d+\.\d+$') {
    throw "文件版本号无效：$FileVersion（需要四段数字，例如 3.1.30.0）"
}
$baseVersion = ($Version -split '[-+]')[0]
if (-not $FileVersion.StartsWith($baseVersion + '.', [System.StringComparison]::Ordinal)) {
    throw "文件版本 $FileVersion 与发布版本 $Version 不一致"
}
$expectedFileVersion = Get-VersionQuad $FileVersion 'FileVersion'
$enteredHash = ''
if (-not [string]::IsNullOrWhiteSpace($LauncherSha256)) {
    $enteredHash = $LauncherSha256.Trim().ToLowerInvariant()
    if ($enteredHash -notmatch '^[0-9a-f]{64}$') {
        throw 'LauncherSha256 必须是 64 位十六进制 SHA-256。'
    }
}
if ($SkipBuild -and $enteredHash.Length -eq 0) {
    throw '使用 -SkipBuild 时必须提供 -LauncherSha256，以验证复用的是同一次构建并测试过的启动器。'
}

# Default behavior is intentionally a fresh build: a same-version stale EXE
# must never be packaged by accident. CI builds/tests once, records its hash,
# then reuses it explicitly with -SkipBuild -LauncherSha256.
if ($SkipBuild) {
    if (-not (Test-Path -LiteralPath $launcher)) {
        throw '缺少已编译的启动器：Basalt控制台.exe'
    }
} else {
    & (Join-Path $root 'build.ps1')
    if ($LASTEXITCODE -ne 0) { throw '启动器编译失败。' }
}
if (-not (Test-Path -LiteralPath $launcher)) {
    throw '缺少已编译的启动器：Basalt控制台.exe'
}
$launcherItem = Get-Item -LiteralPath $launcher
if ($launcherItem.Length -le 0) {
    throw '启动器文件为空：Basalt控制台.exe'
}

$requiredAssets = @(
    'README.md',
    'LICENSE',
    'THIRD_PARTY_NOTICES.md',
    'assets\guide.html',
    'assets\Basalt512.ico',
    'installer\BasaltControlPanel.iss',
    'installer\ChineseSimplified.isl'
)
$missing = New-Object System.Collections.Generic.List[string]
foreach ($relative in $requiredAssets) {
    $full = Join-Path $root $relative
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
        $missing.Add($relative)
    } elseif ((Get-Item -LiteralPath $full).Length -le 0) {
        $missing.Add("$relative（空文件）")
    }
}
$normalizedArchitectures = New-Object System.Collections.Generic.List[string]
foreach ($arch in $Architectures) {
    $normalized = "$arch".Trim().ToLowerInvariant()
    if ($normalized -ne 'x64' -and $normalized -ne 'arm64') {
        throw "不支持的安装包架构：$arch（仅支持 x64、arm64）"
    }
    if (-not $normalizedArchitectures.Contains($normalized)) {
        $normalizedArchitectures.Add($normalized)
    }
    $marker = "installer\install-arch-$normalized.txt"
    $markerFull = Join-Path $root $marker
    if (-not (Test-Path -LiteralPath $markerFull -PathType Leaf) -or
        (Get-Item -LiteralPath $markerFull).Length -le 0) {
        $missing.Add($marker)
    }
}
if ($missing.Count -gt 0) {
    throw ("缺少必需打包资产，已停止：" + ($missing -join ', '))
}
if ($normalizedArchitectures.Count -eq 0) {
    throw '未指定需要打包的架构（x64 / arm64）。'
}

$launcherHash = (Get-FileHash -LiteralPath $launcher -Algorithm SHA256).Hash.ToLowerInvariant()
if ($enteredHash.Length -gt 0 -and $launcherHash -ne $enteredHash) {
    throw "启动器 SHA-256 与流水线已构建/已测试版本不一致：实际 $launcherHash，期望 $enteredHash"
}
$launcherVersionText = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($launcher).FileVersion
$launcherVersion = Get-VersionQuad $launcherVersionText 'Basalt控制台.exe FileVersion'
if ($launcherVersion -ne $expectedFileVersion) {
    throw "Basalt控制台.exe 文件版本 $launcherVersionText 与要求 $FileVersion 不一致；请重新构建或修正版本标签。"
}
$launcherAsm = [System.Reflection.Assembly]::Load([System.IO.File]::ReadAllBytes($launcher))
$offlineModeType = $launcherAsm.GetType('BasaltLauncher.OfflineMode', $false)
if ($null -ne $offlineModeType) {
    $builderField = $offlineModeType.GetField('OfflineBundleBuilderEnabled', [System.Reflection.BindingFlags]'Static,NonPublic,Public')
    if ($null -ne $builderField -and [bool]$builderField.GetValue($null)) {
        throw 'Basalt控制台.exe 启用了离线包制作入口（ENABLE_OFFLINE_BUNDLE_BUILDER），严禁用于正式发布。请使用默认 .\build.ps1 重新编译正式版。'
    }
}
Write-Host "启动器 SHA-256：$launcherHash（文件版本 $FileVersion，正式发布版校验通过）"

$candidates = @(
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
    (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
    (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 7\ISCC.exe'),
    (Join-Path $env:ProgramFiles 'Inno Setup 7\ISCC.exe'),
    (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 7\ISCC.exe')
)
$iscc = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $iscc) {
    $iscc = (Get-Command ISCC.exe -ErrorAction SilentlyContinue | Select-Object -First 1).Source
}
if (-not $iscc) {
    throw '找不到 Inno Setup 6/7 的 ISCC.exe。请先安装 Inno Setup，或把 ISCC.exe 加入 PATH。'
}

New-Item -ItemType Directory -Path $dist -Force | Out-Null

# Each installer is compiled explicitly for one native architecture. The x64
# installer keeps the historical Setup name; the ARM64 installer uses the
# Install-...-arm64 name that old updaters never mistake for x64.
$outputs = New-Object System.Collections.Generic.List[string]
foreach ($normalized in $normalizedArchitectures) {
    $compiledAt = Get-Date
    & $iscc "/DMyAppVersion=$Version" "/DMyAppFileVersion=$FileVersion" "/DMyArch=$normalized" $script
    if ($LASTEXITCODE -ne 0) {
        throw "$normalized 安装包编译失败，退出码 $LASTEXITCODE"
    }
    $expectedName = if ($normalized -eq 'arm64') {
        "BasaltControlPanel-Install-$Version-arm64.exe"
    } else {
        "BasaltControlPanel-Setup-$Version.exe"
    }
    $output = Join-Path $dist $expectedName
    if (-not (Test-Path -LiteralPath $output -PathType Leaf)) {
        throw "安装包没有生成：$output"
    }
    $item = Get-Item -LiteralPath $output
    if ($item.Length -le 0) {
        throw "安装包为空：$output"
    }
    if ((Split-Path -Leaf $output) -ne $expectedName) {
        throw "安装包输出文件名不符合约定：$output（期望 $expectedName）"
    }
    if ($item.LastWriteTime -lt $compiledAt.AddSeconds(-2)) {
        throw "安装包未被本次编译更新：$output"
    }
    $installerVersionText = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($output).FileVersion
    $installerVersion = Get-VersionQuad $installerVersionText "$expectedName FileVersion"
    if ($installerVersion -ne $expectedFileVersion) {
        throw "安装包文件版本 $installerVersionText 与要求 $FileVersion 不一致：$output"
    }
    $outputs.Add($output)
}

$checksumLines = New-Object System.Collections.Generic.List[string]
$hashByName = @{}
foreach ($output in $outputs) {
    $hash = (Get-FileHash -LiteralPath $output -Algorithm SHA256).Hash.ToLowerInvariant()
    $name = Split-Path -Leaf $output
    $hashByName[$name] = $hash
    $checksumLines.Add("$hash  $name")
}
# SHA256SUMS.txt only lists artifacts produced by this run. Legacy portable
# files in dist are never added automatically because the release workflow
# does not publish them.
$checksum = Join-Path $dist 'SHA256SUMS.txt'
$checksumLines | Set-Content -LiteralPath $checksum -Encoding ascii
$writtenLines = @(Get-Content -LiteralPath $checksum | Where-Object { $_.Length -gt 0 })
if ($writtenLines.Count -ne $outputs.Count) {
    throw "SHA256SUMS.txt 条目数与本次产出不一致：$($writtenLines.Count) != $($outputs.Count)"
}
foreach ($output in $outputs) {
    $name = Split-Path -Leaf $output
    $actual = (Get-FileHash -LiteralPath $output -Algorithm SHA256).Hash.ToLowerInvariant()
    $expectedLine = "$actual  $name"
    if ($actual -ne $hashByName[$name] -or $writtenLines -notcontains $expectedLine) {
        throw "SHA256SUMS.txt 校验失败：$name"
    }
}

foreach ($output in $outputs) {
    Write-Host "已生成安装包：$output"
}
foreach ($line in $checksumLines) {
    Write-Host "SHA-256：$line"
}
Write-Host "校验文件：$checksum"