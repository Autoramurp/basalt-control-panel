param(
    [switch]$EnableOfflineBuilder,
    [switch]$All,
    [string]$OutputPath = ''
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) {
    throw '找不到 .NET Framework 4.x 的 csc.exe，请安装 .NET Framework 4.8 后重试。'
}

$icon = Join-Path $root 'assets\Basalt512.ico'
$manifest = Join-Path $root 'src\BasaltControlPanel.manifest'
$windowIcon = Join-Path $root 'assets\basalt_icon_256.png'
$sources = @(Get-ChildItem -LiteralPath (Join-Path $root 'src') -Filter '*.cs' |
    Sort-Object Name |
    ForEach-Object { $_.FullName })

function Invoke-BasaltBuild([string]$outPath, [bool]$withOfflineBuilder) {
    $args = @(
        '/nologo'
        '/target:winexe'
        '/platform:anycpu'
        '/optimize+'
        '/codepage:65001'
        ('/out:' + $outPath)
        ('/win32icon:' + $icon)
        ('/win32manifest:' + $manifest)
        ('/resource:' + $windowIcon + ',BasaltLauncher.icon.png')
        ('/resource:' + (Join-Path $root 'assets\guide.html') + ',BasaltLauncher.guide.html')
        '/r:System.Web.Extensions.dll'
        '/r:System.Numerics.dll'
        '/r:System.Management.dll'
        '/r:System.Security.dll'
        '/r:System.Drawing.dll'
        '/r:System.Windows.Forms.dll'
        '/r:System.IO.Compression.dll'
        '/r:System.IO.Compression.FileSystem.dll'
    )
    if ($withOfflineBuilder) {
        $args += '/define:ENABLE_OFFLINE_BUNDLE_BUILDER'
    }
    $args += $sources

    & $csc $args
    if ($LASTEXITCODE -ne 0) {
        throw ('编译失败，退出码 ' + $LASTEXITCODE)
    }

    $tag = if ($withOfflineBuilder) { '（自用制作版：含制作+导入离线包）' } else { '（正式发布版：仅导入/使用离线包）' }
    Write-Host ('已生成：' + $outPath + ' ' + $tag)
}

if ($All) {
    Invoke-BasaltBuild (Join-Path $root 'Basalt控制台.exe') $false
    Invoke-BasaltBuild (Join-Path $root 'Basalt控制台-离线制作版.exe') $true
} elseif ($EnableOfflineBuilder) {
    $target = if ([string]::IsNullOrWhiteSpace($OutputPath)) { Join-Path $root 'Basalt控制台-离线制作版.exe' } else { $OutputPath }
    Invoke-BasaltBuild $target $true
} else {
    $target = if ([string]::IsNullOrWhiteSpace($OutputPath)) { Join-Path $root 'Basalt控制台.exe' } else { $OutputPath }
    Invoke-BasaltBuild $target $false
}
