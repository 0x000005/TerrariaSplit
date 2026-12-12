[CmdletBinding()]
param(
    [string]$Distribution = 'Debian',
    [string]$WindowsLibrary = '',
    [string]$LinuxLibrary = ''
)

$ErrorActionPreference = 'Stop'
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
if ([string]::IsNullOrWhiteSpace($WindowsLibrary)) {
    $WindowsLibrary = Join-Path $repository '../TerrariaResourceJudge/out/resourcejudge-release/abi8-current/TerrariaSplit.WorldFilter.dll'
}
if ([string]::IsNullOrWhiteSpace($LinuxLibrary)) {
    $LinuxLibrary = Join-Path $repository '.build/linux/worldfilter/build/TerrariaSplit.WorldFilter.so'
}
foreach ($library in @($WindowsLibrary, $LinuxLibrary)) {
    if (!(Test-Path -LiteralPath $library -PathType Leaf)) { throw "A real ABI8 library is required: $library" }
}
function ConvertTo-WslPath([string]$Path) {
    $converted = & wsl.exe --distribution $Distribution --exec wslpath -a -u ([IO.Path]::GetFullPath($Path))
    if ($LASTEXITCODE -ne 0) { throw "Could not convert WSL path: $Path" }
    return ($converted | Out-String).Trim()
}
$probe = Join-Path $PSScriptRoot 'NativeParity.py'
$results = Join-Path $repository 'test/Results/LinuxWorldFilter'
New-Item -ItemType Directory -Path $results -Force | Out-Null
$windowsReport = Join-Path $results 'parity-windows.json'
$linuxReport = Join-Path $results 'parity-linux.json'
$comparison = Join-Path $results 'parity-comparison.json'
$windowsExit = 0
$linuxExit = 0
& python $probe run --library $WindowsLibrary --output $windowsReport --cpu-limit 4
$windowsExit = $LASTEXITCODE
& wsl.exe --distribution $Distribution --exec python3 (ConvertTo-WslPath $probe) run --library (ConvertTo-WslPath $LinuxLibrary) --output (ConvertTo-WslPath $linuxReport) --cpu-limit 4
$linuxExit = $LASTEXITCODE
if (!(Test-Path -LiteralPath $windowsReport) -or !(Test-Path -LiteralPath $linuxReport)) {
    throw "Native parity report was not produced: Windows exit=$windowsExit; Linux exit=$linuxExit"
}
& python $probe compare --windows $windowsReport --linux $linuxReport --output $comparison
if ($LASTEXITCODE -ne 0 -or $windowsExit -ne 0 -or $linuxExit -ne 0) {
    throw "Native parity checks failed; report: $comparison"
}
Write-Output "PASS: real ABI8 native parity; report: $comparison"
