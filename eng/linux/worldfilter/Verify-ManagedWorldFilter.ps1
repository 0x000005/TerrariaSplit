[CmdletBinding()]
param([string]$Distribution = 'Debian')

$ErrorActionPreference = 'Stop'
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$project = Join-Path $repository 'test/LinuxWorldFilter/TerrariaSplit.LinuxWorldFilter.Smoke.csproj'
$library = Join-Path $repository '.build/linux/worldfilter/build/TerrariaSplit.WorldFilter.so'
if (!(Test-Path -LiteralPath $library)) { throw "Build the real native library first: $library" }
& dotnet publish $project -c Release -r linux-x64 --self-contained true -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false
if ($LASTEXITCODE -ne 0) { throw 'Managed Linux world-filter smoke publication failed.' }
$executable = Join-Path $repository '.build/publish/TerrariaSplit.LinuxWorldFilter.Smoke/release_linux-x64/TerrariaSplit.LinuxWorldFilter.Smoke'
$report = Join-Path $repository 'test/Results/LinuxWorldFilter/managed-linux.json'
function ConvertTo-WslPath([string]$Path) {
    $converted = & wsl.exe --distribution $Distribution --exec wslpath -a -u $Path
    if ($LASTEXITCODE -ne 0) { throw "Could not convert path: $Path" }
    return ($converted | Out-String).Trim()
}
$linuxExecutable = ConvertTo-WslPath $executable
$linuxLibrary = ConvertTo-WslPath $library
$linuxReport = ConvertTo-WslPath $report
& wsl.exe --distribution $Distribution --exec chmod u+x $linuxExecutable
if ($LASTEXITCODE -ne 0) { throw 'Could not mark the self-contained smoke executable runnable.' }
# The probe exercises numeric/ordinal filtering only. Keep this override local
# to the probe; desktop runtime globalization remains unchanged.
& wsl.exe --distribution $Distribution --exec env DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 $linuxExecutable $linuxLibrary $linuxReport
if ($LASTEXITCODE -ne 0) { throw 'Managed Linux world-filter checks failed.' }
