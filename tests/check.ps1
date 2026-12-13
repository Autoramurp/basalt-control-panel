param([switch]$Tray)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$exe = Join-Path ([IO.Path]::GetTempPath()) ('basalt-check-' + [guid]::NewGuid().ToString('N') + '.exe')
$sources = (Get-ChildItem (Join-Path $root 'src') -Filter '*.cs').FullName
try {
    & $csc /nologo /codepage:65001 /main:RuntimeChecks "/out:$exe" /r:System.Drawing.dll /r:System.Management.dll /r:System.Security.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll $sources (Join-Path $PSScriptRoot 'RuntimeChecks.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Test build failed' }
    if ($Tray) { & $exe --tray } else { & $exe }
    if ($LASTEXITCODE -ne 0) { throw 'Runtime checks failed' }
} finally {
    if (Test-Path -LiteralPath $exe) { Remove-Item -LiteralPath $exe }
}
