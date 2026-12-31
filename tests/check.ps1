param(
    [switch]$Tray,
    [ValidateSet('All', 'Startup', 'Tuning', 'Engines', 'Offline', 'Updates')]
    [string]$Suite = 'All',
    [string]$LogPath
)
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$exe = Join-Path ([IO.Path]::GetTempPath()) ('basalt-check-' + [guid]::NewGuid().ToString('N') + '.exe')
$sources = @((Get-ChildItem -LiteralPath (Join-Path $root 'src') -Filter '*.cs' | ForEach-Object { $_.FullName })) +
    @(Join-Path $PSScriptRoot 'RuntimeChecks.cs')

if (-not [string]::IsNullOrWhiteSpace($LogPath)) {
    $logDir = Split-Path -Parent $LogPath
    if (-not [string]::IsNullOrWhiteSpace($logDir) -and -not (Test-Path -LiteralPath $logDir)) {
        New-Item -ItemType Directory -Force -Path $logDir | Out-Null
    }
}

function Get-CapturedTextEncoding {
    try {
        return [System.Text.Encoding]::GetEncoding(
            [System.Globalization.CultureInfo]::CurrentCulture.TextInfo.ANSICodePage)
    } catch {
        return [System.Text.Encoding]::UTF8
    }
}

$captureEncoding = Get-CapturedTextEncoding

function Convert-QuoteArg([string]$argument) {
    if ($null -eq $argument) { return '""' }
    if ($argument -notmatch '[\s"]') { return $argument }
    return '"' + ($argument -replace '"', '\"') + '"'
}

function Write-FullStream([System.IO.TextWriter]$writer, [string]$text) {
    if ([string]::IsNullOrEmpty($text)) { return }
    $writer.Write($text)
    if (-not $text.EndsWith("`n")) { $writer.WriteLine() }
}

function Add-CheckLog([string]$entry) {
    if ([string]::IsNullOrWhiteSpace($LogPath)) { return }
    Add-Content -LiteralPath $LogPath -Value $entry -Encoding utf8
}

function Invoke-Captured([string]$fileName, [string[]]$arguments, [string]$label) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $fileName
    $psi.Arguments = (($arguments | ForEach-Object { Convert-QuoteArg $_ }) -join ' ')
    $psi.UseShellExecute = $false
    $psi.WorkingDirectory = $root
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = $captureEncoding
    $psi.StandardErrorEncoding = $captureEncoding
    $proc = New-Object System.Diagnostics.Process
    $proc.StartInfo = $psi
    try {
        if (-not $proc.Start()) {
            throw "failed to start: $fileName"
        }
        $stdoutTask = $proc.StandardOutput.ReadToEndAsync()
        $stderrTask = $proc.StandardError.ReadToEndAsync()
        $proc.WaitForExit()
        $stdout = $stdoutTask.GetAwaiter().GetResult()
        $stderr = $stderrTask.GetAwaiter().GetResult()
        $code = $proc.ExitCode
        $commandLine = "$fileName $($psi.Arguments)"
        Write-FullStream ([Console]::Out) $stdout
        Write-FullStream ([Console]::Error) $stderr
        [Console]::Out.WriteLine("EXIT_CODE=$code")
        Add-CheckLog ("=== $label ===`nCOMMAND: $commandLine`nEXIT_CODE=$code`n--- STDOUT ---`n$stdout`n--- STDERR ---`n$stderr`n")
        return [pscustomobject]@{ ExitCode = $code; StdOut = $stdout; StdErr = $stderr; Command = $commandLine }
    } finally {
        $proc.Dispose()
    }
}

$exitCode = 0
$failure = ''
try {
    $compileArgs = @(
        '/nologo', '/codepage:65001', '/main:RuntimeChecks', '/platform:x64', "/out:$exe",
        '/r:System.Drawing.dll', '/r:System.Management.dll', '/r:System.Security.dll',
        '/r:System.Windows.Forms.dll', '/r:System.Web.Extensions.dll',
        '/r:System.Numerics.dll', '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll'
    ) + $sources
    $compile = Invoke-Captured $csc $compileArgs 'compile RuntimeChecks'
    if ($compile.ExitCode -ne 0) {
        $exitCode = if ($compile.ExitCode -eq 0) { 1 } else { $compile.ExitCode }
        $failure = "Test build failed (EXIT_CODE=$($compile.ExitCode))"
    } else {
        $runArgs = if ($Tray) { @('--tray') } elseif ($Suite -ne 'All') { @('--suite', $Suite) } else { @() }
        $run = Invoke-Captured $exe $runArgs 'run RuntimeChecks'
        $exitCode = $run.ExitCode
        if ($exitCode -ne 0) {
            $failure = "Runtime checks failed (EXIT_CODE=$exitCode)"
        }
    }
} catch {
    $details = $_.Exception.ToString()
    [Console]::Error.WriteLine($details)
    Add-CheckLog ("=== check.ps1 exception ===`n$details`n")
    if ($exitCode -eq 0) { $exitCode = 1 }
    if ([string]::IsNullOrEmpty($failure)) { $failure = 'check.ps1 exception' }
} finally {
    if (Test-Path -LiteralPath $exe) {
        try {
            Remove-Item -LiteralPath $exe -Force
        } catch {
            $cleanup = $_.Exception.ToString()
            [Console]::Error.WriteLine("CLEANUP_WARNING check.ps1: $cleanup")
            Add-CheckLog ("=== check.ps1 cleanup warning ===`n$cleanup`n")
        }
    }
}
if (-not [string]::IsNullOrEmpty($failure)) {
    [Console]::Error.WriteLine("$failure")
    Add-CheckLog ("=== FAILED ===`n$failure`n")
}
exit $exitCode
