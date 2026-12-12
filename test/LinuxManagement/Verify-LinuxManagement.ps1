[CmdletBinding()]
param(
    [string]$Distribution = 'Debian',
    [switch]$Render
)

$ErrorActionPreference = 'Stop'
$repository = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$project = Join-Path $PSScriptRoot 'TerrariaSplit.Linux.Management.Smoke.csproj'
& dotnet publish $project -c Release -r linux-x64 --self-contained true -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false
if ($LASTEXITCODE -ne 0) { throw 'Linux management test publication failed.' }

$linuxRepository = (& wsl.exe --distribution $Distribution --exec wslpath -a $repository).Trim()
if ($LASTEXITCODE -ne 0) { throw 'Could not resolve the repository path in WSL.' }
$temporary = Join-Path $repository 'test/Temp/LinuxManagement'
New-Item -ItemType Directory -Path $temporary -Force | Out-Null
$executable = "$linuxRepository/.build/publish/TerrariaSplit.Linux.Management.Smoke/release_linux-x64/TerrariaSplit.Linux.Management.Smoke"
$arguments = @(
    '--distribution', $Distribution, '--cd', $linuxRepository, '--exec',
    '/usr/bin/env', '-u', 'WAYLAND_DISPLAY', 'XDG_SESSION_TYPE=x11',
    'xvfb-run', '--auto-servernum', '--server-num=151',
    "--error-file=$linuxRepository/test/Temp/LinuxManagement/xvfb.log",
    '--server-args', '-screen 0 1280x900x24 -nolisten tcp', $executable
)
if ($Render) { $arguments += '--render' }
& wsl.exe @arguments
if ($LASTEXITCODE -ne 0) { throw "Linux management test failed with exit code $LASTEXITCODE." }
