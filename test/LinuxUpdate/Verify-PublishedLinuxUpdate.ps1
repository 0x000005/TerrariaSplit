[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ArchivePath,
    [string]$Distribution = 'Debian',
    [string]$User = 'HZR',
    [switch]$RequireLog
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$archive = [System.IO.Path]::GetFullPath($ArchivePath, $repositoryRoot)
if (-not (Test-Path -LiteralPath $archive -PathType Leaf)) {
    throw "Local published archive is missing: $archive"
}
$archiveName = [System.IO.Path]::GetFileName($archive)
if ($archiveName -notmatch '^(TerrariaSplit-v\d+\.\d+\.\d+\.\d+-linux-x64)\.tar\.gz$') {
    throw 'Choose a versioned Linux x64 client tar.gz archive.'
}
$packageRoot = $Matches[1]
$report = Join-Path $repositoryRoot ('test/Results/LinuxUpdate/Integration-' +
    [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $report)

function Convert-ToWslPath([string]$Path) {
    $value = & wsl.exe -d $Distribution -u $User -- wslpath -a $Path.Replace('\', '/')
    if ($LASTEXITCODE -ne 0) { throw "Could not convert the WSL test path: $Path" }
    return ($value | Out-String).Trim()
}

$scriptPath = Convert-ToWslPath (Join-Path $PSScriptRoot 'verify-published-linux-update.sh')
$wslArchive = Convert-ToWslPath $archive
$wslReport = Convert-ToWslPath $report
$arguments = @('-d', $Distribution, '-u', $User, '--', 'bash', $scriptPath, $wslArchive, $wslReport, $packageRoot)
if ($RequireLog) { $arguments += '--require-log' }
& wsl.exe @arguments
$testExitCode = $LASTEXITCODE
Write-Output "Linux update integration report: $report"
if ($testExitCode -ne 0) {
    throw "Published Linux update integration failed with exit code $testExitCode. See $report"
}
