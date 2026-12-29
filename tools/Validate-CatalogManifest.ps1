param(
    [Parameter(Mandatory = $true)]
    [string]$ManifestPath
)
$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $ManifestPath)) {
    throw "找不到清单文件: $ManifestPath"
}

$raw = Get-Content -LiteralPath $ManifestPath -Raw -Encoding utf8
$bytes = [System.Text.Encoding]::UTF8.GetByteCount($raw)
if ($bytes -le 0 -or $bytes -gt 2097152) {
    throw "清单大小异常: $bytes bytes (允许 1..2097152)"
}

$data = $raw | ConvertFrom-Json
if ([int]$data.schemaVersion -ne 1) {
    throw "不支持的 schemaVersion: $($data.schemaVersion)"
}
if ([long]$data.sequence -lt 1) {
    throw "sequence 必须 >= 1，当前: $($data.sequence)"
}
if (-not [string]::IsNullOrWhiteSpace([string]$data.minConsoleVersion)) {
    if ([string]$data.minConsoleVersion -notmatch '^[vV]?\d+\.\d+(\.\d+)?$') {
        throw "minConsoleVersion 格式无效: $($data.minConsoleVersion)"
    }
}

$packages = @($data.packages)
if ($packages.Count -eq 0) {
    throw 'packages 不能为空'
}

$seenIds = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
$seenFiles = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
$families = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
$baseModels = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
$officialCount = 0
$communityCount = 0

foreach ($pkg in $packages) {
    $id = ([string]$pkg.packageId).Trim()
    if ([string]::IsNullOrWhiteSpace($id) -or $id -notmatch '^[A-Za-z0-9._-]+$') {
        throw "packageId 无效: $id"
    }
    if (-not $seenIds.Add($id)) {
        throw "重复 packageId: $id"
    }

    $channel = ([string]$pkg.channel).Trim().ToLowerInvariant()
    if ($channel -eq 'official') { $officialCount++ }
    elseif ($channel -eq 'community') { $communityCount++ }
    else { throw "$id channel 必须为 official 或 community: $channel" }

    $repo = ([string]$pkg.repository).Trim()
    if ($repo -notmatch '^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$') {
        throw "$id repository 格式无效: $repo"
    }

    $rev = ([string]$pkg.revision).Trim()
    if ($rev -notmatch '^[0-9a-fA-F]{40}$') {
        throw "$id revision 必须为 40 位十六进制: $rev"
    }

    $lic = ([string]$pkg.licenseUrl).Trim()
    if (-not [string]::IsNullOrEmpty($lic) -and $lic -notmatch '^https://') {
        throw "$id licenseUrl 仅允许 https:// 链接: $lic"
    }

    $parts = @($pkg.parts)
    if ($parts.Count -eq 0) {
        throw "$id parts 不能为空"
    }
    foreach ($part in $parts) {
        $fn = ([string]$part.fileName).Trim()
        if ([string]::IsNullOrWhiteSpace($fn) -or $fn -notlike '*.basalt' -or
            $fn.Contains('..') -or $fn.Contains('/') -or $fn.Contains('\') -or $fn.Contains(':')) {
            throw "$id 分片文件名不安全: $fn"
        }
        if (-not $seenFiles.Add($fn)) {
            throw "重复文件名: $fn"
        }
        if ([long]$part.bytes -le 0) {
            throw "$id 分片大小无效: $fn"
        }
        if (([string]$part.sha256).Trim() -notmatch '^[0-9a-fA-F]{64}$') {
            throw "$id 分片 sha256 无效: $fn"
        }
    }

    if (-not [string]::IsNullOrWhiteSpace([string]$pkg.familyId)) {
        [void]$families.Add("$channel|$($pkg.publisher)|$($pkg.familyId)")
    } else {
        [void]$families.Add("$channel|$id")
    }
    if (-not [string]::IsNullOrWhiteSpace([string]$pkg.baseModel)) {
        [void]$baseModels.Add(([string]$pkg.baseModel).Trim())
    }
}

Write-Host "OK: 清单结构校验通过"
Write-Host "  sequence: $($data.sequence)"
Write-Host "  packages: $($packages.Count) (official=$officialCount, community=$communityCount)"
Write-Host "  families: $($families.Count)"
Write-Host "  baseModels: $($baseModels.Count)"
exit 0
