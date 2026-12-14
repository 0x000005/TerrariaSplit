#requires -Version 7.0
[CmdletBinding()]
param(
    [ValidateSet('Auto', 'Windows', 'Linux', 'Both')]
    [string] $Platform = 'Auto',
    [ValidateSet('Default', 'Transport', 'Desktop', 'Overlay', 'Audio', 'Native', 'All')]
    [string] $Suite = 'Default',
    [string] $Distribution,
    [string] $LinuxGameDirectory,
    [string] $LinuxLibrary = '.build/linux/worldfilter/build/TerrariaSplit.WorldFilter.so'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if ($Platform -eq 'Auto') { $Platform = if ($IsWindows) { 'Windows' } else { 'Linux' } }
$windows = $Platform -in 'Windows', 'Both'
$linux = $Platform -in 'Linux', 'Both'
if ($windows -and !$IsWindows) { throw 'The Windows host requires Windows.' }
if ($linux -and !$IsWindows -and !$IsLinux) { throw 'The Linux suites require Linux or Windows with WSL.' }
if (!$linux -and $Suite -in 'Desktop', 'Audio') { throw 'Use -Platform Linux or Both to run the isolated Linux desktop suites.' }
if ($linux -and $Suite -in 'Native', 'All' -and !$LinuxGameDirectory) {
    throw 'Provide -LinuxGameDirectory with the native Linux Terraria installation (Linux path).'
}

$buildOptions = @('-m:1', '-v:q', '-p:UseSharedCompilation=false', '-p:NuGetAudit=false')
$wslOptions = if ($Distribution) { @('--distribution', $Distribution) } else { @() }
$published = @{}

function Invoke-Checked([string] $File, [string[]] $Arguments) {
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Exit $LASTEXITCODE running: $File $Arguments" }
}

function Invoke-Linux([string[]] $Arguments) {
    if ($IsWindows) {
        Invoke-Checked wsl.exe (@($wslOptions) + @('--exec') + $Arguments)
    } else {
        Invoke-Checked $Arguments[0] ($Arguments | Select-Object -Skip 1)
    }
}

function Invoke-HostProject([string] $Project, [string[]] $TestArguments = @()) {
    Write-Host "== $Project =="
    Invoke-Checked dotnet (@('build', $Project) + $buildOptions)
    Invoke-Checked dotnet (@('run', '--project', $Project, '--no-build', '--') + $TestArguments)
}

function Publish-LinuxTest([string] $Name) {
    if ($published.ContainsKey($Name)) { return }
    $projects = @(Get-ChildItem -LiteralPath "test/Linux$Name" -Filter '*.csproj' -File |
        Where-Object BaseName -NotLike '*.WindowsReference')
    if ($projects.Count -ne 1) { throw "Expected one Linux host under test/Linux$Name." }
    $project = $projects[0]
    Write-Host "== Linux $Name =="
    Invoke-Checked dotnet (@('publish', $project.FullName, '-c', 'Release', '-r', 'linux-x64', '--self-contained', 'true') + $buildOptions)
    $published[$Name] = ".build/publish/$($project.BaseName)/release_linux-x64/$($project.BaseName)"
}

function Invoke-Smoke([string] $Name, [string[]] $TestArguments = @(), [switch] $Display, [switch] $Native) {
    Publish-LinuxTest $Name
    $command = @('env', '-u', 'TERRARIA_SPLIT_TEST_SUITE', '-u', 'WAYLAND_DISPLAY', '-u', 'DBUS_SESSION_BUS_ADDRESS')
    if ($Native) { $command += @('TERRARIA_SPLIT_TEST_SUITE=Native', 'DOTNET_PROCESSOR_COUNT=6') }
    if ($Display) {
        $command += @('XDG_SESSION_TYPE=x11', 'xvfb-run', '-a', '-s', '-screen 0 1920x1080x24 -nolisten tcp')
    }
    Invoke-Linux ($command + @($published[$Name]) + $TestArguments)
}

$originalSuite = $env:TERRARIA_SPLIT_TEST_SUITE
$originalFilter = $env:TERRARIA_SPLIT_TEST_FILTER
$originalSounds = $env:TERRARIA_SPLIT_TEST_SOUND_DIRECTORY
Push-Location -LiteralPath $root
try {
    $env:TERRARIA_SPLIT_TEST_SUITE = $null
    $env:TERRARIA_SPLIT_TEST_FILTER = $null
    if ($Suite -in 'Default', 'All') {
        if ($windows) { Invoke-HostProject 'test/TerrariaSplit.Tests.csproj' }
        if ($linux) {
            foreach ($name in 'Automation', 'Compatibility', 'Observation', 'PoolPipeline', 'RaceImport', 'Update', 'Zenith') {
                Invoke-Smoke $name
            }
            Invoke-Smoke Foreground @('--logic')
        }
    }

    if ($Suite -in 'Transport', 'All') {
        # Runs once on the SDK host; the local server and both platform identities share loopback.
        Invoke-HostProject 'test/LinuxRaceIdentity/TerrariaSplit.Linux.RaceIdentity.Smoke.csproj'
    }

    if ($linux -and $Suite -in 'Desktop', 'All') {
        Invoke-Smoke Management -Display
        Invoke-Smoke VisualSettings @('--virtual-display') -Display
        Invoke-Smoke Race @('--panel') -Display
        foreach ($name in 'Foreground', 'Zenith', 'DesktopIntegration') { Publish-LinuxTest $name }
        Invoke-Linux @('sh', 'test/LinuxForeground/run-smoke.sh')
        Invoke-Linux @('sh', 'test/LinuxForeground/run-smoke.sh', '--wide-desktop')
        Invoke-Linux @('sh', 'test/LinuxZenith/run-x11.sh')
        Invoke-Linux @('sh', 'test/LinuxManagement/run-practice.sh')
        Invoke-Linux @('sh', 'test/LinuxManagement/run-practice.sh', '--route-x11')
        Invoke-Linux @('sh', 'test/LinuxManagement/run-practice.sh', '--exit-x11')
        Invoke-Linux @('sh', 'test/LinuxDesktopIntegration/run-x11.sh')
        foreach ($mode in 'grant', 'subset', 'deny', 'cancel', 'unregister-pending', 'revoke-pending', 'revoke', 'change') {
            Invoke-Linux @('env', "FAKE_PORTAL_MODE=$mode", 'sh', 'test/LinuxDesktopIntegration/run-portal.sh')
        }
    }

    if ($Suite -in 'Overlay', 'All') {
        $metrics = 'test/Results/LinuxOverlayParity'
        if ($IsWindows) {
            Invoke-HostProject 'test/LinuxOverlay/TerrariaSplit.LinuxOverlay.WindowsReference.csproj' @($metrics)
        }
        if ($linux) {
            if (!(Test-Path -LiteralPath "$metrics/windows-layout.json" -PathType Leaf)) {
                throw "Run -Platform Windows -Suite Overlay on Windows and copy $metrics/windows-layout.json first."
            }
            Invoke-Smoke Overlay @($metrics) -Display
        }
    }
    if ($linux -and $Suite -in 'Audio', 'All') {
        if (!(Test-Path -LiteralPath 'test/Temp/LinuxAudio/debian/root/usr/bin/paplay' -PathType Leaf)) {
            throw 'Prepare the private PulseAudio test tools with test/LinuxAudio/prepare-debian.sh as described in test/AGENTS.md.'
        }
        Invoke-Smoke Audio
        if ($windows) {
            $report = Get-Content -LiteralPath 'test/Results/LinuxAudio/last-run.json' -Raw -Encoding utf8 | ConvertFrom-Json
            $fixture = [IO.Path]::GetFileName($report.artifactDirectory)
            if ($report.status -ne 'passed' -or $fixture -notmatch '^[a-f0-9]{32}$') { throw 'Missing Linux audio fixtures.' }
            $env:TERRARIA_SPLIT_TEST_SOUND_DIRECTORY = Join-Path $root "test/Temp/LinuxAudio/$fixture"
            $env:TERRARIA_SPLIT_TEST_SUITE = 'Audio'
            Invoke-HostProject 'test/TerrariaSplit.Tests.csproj'
        }
    }
    if ($Suite -in 'Native', 'All') {
        if ($windows) {
            $env:TERRARIA_SPLIT_TEST_SUITE = 'Native'
            Invoke-HostProject 'test/TerrariaSplit.Tests.csproj'
        }
        if ($linux) {
            $server = "$LinuxGameDirectory/TerrariaServer.bin.x86_64"
            Invoke-Smoke Compatibility @('--native', "$LinuxGameDirectory/Terraria.exe") -Native
            Invoke-Smoke WorldFilter @($LinuxLibrary, 'test/Results/LinuxWorldFilter/managed-linux.json') -Native
            Invoke-Smoke Automation @($server) -Native
            Invoke-Smoke PoolPipeline @($LinuxLibrary, $server) -Native
        }
    }
    Write-Host "Passed: $Platform / $Suite"
} finally {
    Pop-Location
    $env:TERRARIA_SPLIT_TEST_SUITE = $originalSuite
    $env:TERRARIA_SPLIT_TEST_FILTER = $originalFilter
    $env:TERRARIA_SPLIT_TEST_SOUND_DIRECTORY = $originalSounds
}
