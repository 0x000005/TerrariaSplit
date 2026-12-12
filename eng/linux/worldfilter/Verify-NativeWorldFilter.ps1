[CmdletBinding()]
param(
    [string]$Distribution = 'Debian',
    [string]$WindowsLibrary = ''
)

$ErrorActionPreference = 'Stop'
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$nativeLibrary = Join-Path $repository '.build/linux/worldfilter/build/TerrariaSplit.WorldFilter.so'
if ([string]::IsNullOrWhiteSpace($WindowsLibrary)) {
    $WindowsLibrary = Join-Path $repository '../TerrariaResourceJudge/out/resourcejudge-release/abi8-current/TerrariaSplit.WorldFilter.dll'
}
$probe = Join-Path $PSScriptRoot 'Verify-WorldFilter.py'
$linuxReport = Join-Path $repository 'test/Results/LinuxWorldFilter/linux-native.json'
$windowsReport = Join-Path $repository 'test/Results/LinuxWorldFilter/windows-native.json'
foreach ($path in @($nativeLibrary, $WindowsLibrary)) {
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Required real ABI8 library was not found: $path" }
}
function ConvertTo-WslPath([string]$Path) {
    $converted = & wsl.exe --distribution $Distribution --exec wslpath -a -u $Path
    if ($LASTEXITCODE -ne 0) { throw "Could not convert path: $Path" }
    return ($converted | Out-String).Trim()
}
& python $probe --library $WindowsLibrary --output $windowsReport
if ($LASTEXITCODE -ne 0) { throw 'Windows ABI8 reference checks failed.' }
$linuxProbe = ConvertTo-WslPath $probe
$linuxLibrary = ConvertTo-WslPath $nativeLibrary
$linuxOutput = ConvertTo-WslPath $linuxReport
& wsl.exe --distribution $Distribution --exec python3 $linuxProbe --library $linuxLibrary --output $linuxOutput
if ($LASTEXITCODE -ne 0) { throw 'Linux ABI8 checks failed.' }
$linuxResults = Get-Content -LiteralPath $linuxReport -Raw -Encoding utf8 | ConvertFrom-Json
$windowsResults = Get-Content -LiteralPath $windowsReport -Raw -Encoding utf8 | ConvertFrom-Json
$fields = @('protocolVersion', 'compatibilityId', 'terrariaVersion', 'generationCompatibilityId',
    'status', 'seedText', 'decision', 'reason', 'plannedEndPass', 'checkpointPassIndex',
    'executionPath', 'earlyRejected', 'requestedThreads')
if ($windowsResults.results.Count -ne 4 -or $linuxResults.results.Count -ne 5) {
    throw 'Unexpected native verification result counts.'
}
for ($index = 0; $index -lt $windowsResults.results.Count; $index++) {
    foreach ($field in $fields) {
        if ($linuxResults.results[$index].$field -cne $windowsResults.results[$index].$field) {
            throw "Native parity mismatch: case=$index, field=$field"
        }
    }
}
Write-Output "PASS: 4 cross-platform full-P97 results matched on $($fields.Count) protocol/decision fields; single-CPU affinity degradation passed."
