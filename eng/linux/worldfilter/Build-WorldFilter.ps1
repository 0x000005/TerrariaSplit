[CmdletBinding()]
param(
    [string]$ResourceJudgeSource = '',
    [string]$Distribution = 'Debian',
    [string]$CMake = 'cmake',
    [ValidateRange(1, 64)][int]$Jobs = 4
)

$ErrorActionPreference = 'Stop'
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
if ([string]::IsNullOrWhiteSpace($ResourceJudgeSource)) {
    $ResourceJudgeSource = Join-Path $repository '../TerrariaResourceJudge'
}
$ResourceJudgeSource = (Resolve-Path -LiteralPath $ResourceJudgeSource).Path
$workspace = Join-Path $repository '.build/linux/worldfilter'
$sourceCopy = Join-Path $workspace 'source'
$build = Join-Path $workspace 'build-bookworm'
$output = Join-Path $workspace 'build/TerrariaSplit.WorldFilter.so'
$toolchain = Join-Path $workspace 'toolchain-bookworm'
$archives = Join-Path $toolchain 'archives'
$sysroot = Join-Path $toolchain 'root'
$patch = Join-Path $PSScriptRoot 'linux-abi8.patch'
New-Item -ItemType Directory -Path $sourceCopy, $archives, $sysroot -Force | Out-Null
foreach ($entry in @('src', 'include', 'cmake', 'CMakeLists.txt')) {
    Copy-Item -LiteralPath (Join-Path $ResourceJudgeSource $entry) -Destination $sourceCopy -Recurse -Force
}

function Invoke-Wsl([string[]]$Arguments) {
    & wsl.exe --distribution $Distribution --exec @Arguments
    if ($LASTEXITCODE -ne 0) { throw "WSL command failed (exit $LASTEXITCODE): $($Arguments -join ' ')" }
}
function ConvertTo-WslPath([string]$Path) {
    $result = & wsl.exe --distribution $Distribution --exec wslpath -a -u $Path
    if ($LASTEXITCODE -ne 0) { throw "Could not convert path: $Path" }
    return ($result | Out-String).Trim()
}

$linuxSource = ConvertTo-WslPath $sourceCopy
$linuxBuild = ConvertTo-WslPath $build
$linuxArchives = ConvertTo-WslPath $archives
$linuxSysroot = ConvertTo-WslPath $sysroot
$linuxPatch = ConvertTo-WslPath $patch
# Use Debian 12's official compiler, headers and static runtimes without installing
# packages into WSL. A newer host libstdc++.a can import GLIBC_2.38 even when static.
if (!(Test-Path -LiteralPath (Join-Path $toolchain 'ready')) -or
    !(Test-Path -LiteralPath (Join-Path $sysroot 'lib/x86_64-linux-gnu/libgcc_s.so.1'))) {
    $packages = @('g++-12', 'gcc-12', 'cpp-12', 'gcc-12-base', 'libstdc++-12-dev',
        'libgcc-12-dev', 'libgcc-s1', 'libstdc++6', 'libc6-dev', 'libc6', 'linux-libc-dev')
    & wsl.exe --distribution $Distribution --cd $linuxArchives --exec apt-get download @($packages | ForEach-Object { "$_/bookworm" })
    if ($LASTEXITCODE -ne 0) { throw 'Could not download the Debian bookworm build toolchain.' }
    foreach ($archive in Get-ChildItem -LiteralPath $archives -Filter '*.deb' -File) {
        Invoke-Wsl -Arguments @('dpkg-deb', '--extract', (ConvertTo-WslPath $archive.FullName), $linuxSysroot)
    }
    New-Item -ItemType File -Path (Join-Path $toolchain 'ready') -Force | Out-Null
}
# Relocate the package's absolute loader symlink so ld stays inside this sysroot.
Invoke-Wsl -Arguments @('ln', '-sfn', '../lib/x86_64-linux-gnu/ld-linux-x86-64.so.2',
    "$linuxSysroot/lib64/ld-linux-x86-64.so.2")
$compiler = "$linuxSysroot/usr/bin/g++-12"
Invoke-Wsl -Arguments @($compiler, '--version')
$gitEnvironment = "GIT_CEILING_DIRECTORIES=$(ConvertTo-WslPath $workspace)"
Invoke-Wsl -Arguments @('env', $gitEnvironment, 'git', '-C', $linuxSource, 'apply', '--recount', '--ignore-space-change', '--check', $linuxPatch)
Invoke-Wsl -Arguments @('env', $gitEnvironment, 'git', '-C', $linuxSource, 'apply', '--recount', '--ignore-space-change', $linuxPatch)
if (!(Select-String -LiteralPath (Join-Path $sourceCopy 'src/judge/WorldFilterApi.cpp') -SimpleMatch 'RESOURCEJUDGE_EXPORT' -Quiet)) {
    throw 'Linux portability patch was not applied to the isolated source copy.'
}
Invoke-Wsl -Arguments @($CMake, '-S', $linuxSource, '-B', $linuxBuild, '-G', 'Unix Makefiles',
    "-DCMAKE_CXX_COMPILER=$compiler", "-DCMAKE_SYSROOT=$linuxSysroot",
    '-DCMAKE_BUILD_TYPE=Release', '-DBUILD_TESTING=OFF', '-DWORLDGEN_ENABLE_IPO=OFF',
    '-DCMAKE_SHARED_LINKER_FLAGS=-static-libstdc++ -static-libgcc -Wl,--exclude-libs,ALL -Wl,--gc-sections',
    '-DWORLDGEN_PGO_PHASE=OFF', '-DRESOURCEJUDGE_PGO_PHASE=OFF', '-DWORLDGEN_CPU_TARGET=portable')
Invoke-Wsl -Arguments @($CMake, '--build', $linuxBuild, '--target', 'TerrariaSplitWorldFilter', '--parallel', "$Jobs")
$library = Join-Path $build 'TerrariaSplit.WorldFilter.so'
if (!(Test-Path -LiteralPath $library -PathType Leaf)) { throw "Linux library missing: $library" }
$linuxLibrary = ConvertTo-WslPath $library
$versions = & wsl.exe --distribution $Distribution --exec readelf --version-info $linuxLibrary
if ($LASTEXITCODE -ne 0) { throw 'Could not inspect the Linux library symbol requirements.' }
$glibcVersions = @([regex]::Matches(($versions -join "`n"), 'Name: GLIBC_(\d+(?:\.\d+)+)') |
    ForEach-Object { [version]$_.Groups[1].Value } | Sort-Object -Unique)
if ($glibcVersions.Count -eq 0 -or $glibcVersions[-1] -gt [version]'2.35' -or
    ($versions -match 'GLIBCXX_|CXXABI_')) {
    throw 'Linux library exceeds the GLIBC_2.35 baseline or requires a shared C++ runtime; existing output was preserved.'
}
Invoke-Wsl -Arguments @('python3', '-c',
    'import ctypes, sys; native = ctypes.CDLL(sys.argv[1]); assert native.TerrariaSplitWorldFilterGetAbiVersion() == 8', $linuxLibrary)
New-Item -ItemType Directory -Path (Split-Path -Parent $output) -Force | Out-Null
Copy-Item -LiteralPath $library -Destination $output -Force
Get-FileHash -LiteralPath $output -Algorithm SHA256
Write-Output "Linux ABI8 library: $output (maximum GLIBC_$($glibcVersions[-1]))"
