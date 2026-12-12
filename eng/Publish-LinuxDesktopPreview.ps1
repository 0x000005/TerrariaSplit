[CmdletBinding()]
param(
    [switch]$Archive,
    [switch]$NoRestore,
    [string]$StagingRoot
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src/TerrariaSplit.Desktop/TerrariaSplit.Desktop.csproj'
$filter = Join-Path $root '.build/linux/worldfilter/build/TerrariaSplit.WorldFilter.so'
if (-not (Test-Path -LiteralPath $filter -PathType Leaf)) {
    throw 'Build the Linux ABI8 world filter before publishing the desktop preview.'
}

[xml]$props = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw -Encoding utf8
$version = $props.Project.PropertyGroup.TerrariaSplitProductVersion | Where-Object { $_ } | Select-Object -First 1
if ($version -cnotmatch '^\d+\.\d+\.\d+\.\d+(-beta)?$') { throw 'Invalid TerrariaSplitProductVersion.' }
$packageName = "TerrariaSplit-v$version-linux-x64"
if (!$StagingRoot) { $StagingRoot = Join-Path $root ('.build/linux/desktop-preview/' + [guid]::NewGuid().ToString('N')) }
$destination = Join-Path $StagingRoot $packageName
if (Test-Path -LiteralPath $destination) { throw "Refusing to overwrite $destination" }
$options = @()
if ($NoRestore) { $options += '--no-restore' }
dotnet publish $project -r linux-x64 -c Release --self-contained true -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false "-p:PublishDir=$destination" @options
if ($LASTEXITCODE -ne 0) { throw 'Linux desktop publish failed.' }
$requirements = Join-Path $root 'src/TerrariaSplit.Client/Updating/LinuxPackageFiles.txt'
foreach ($name in Get-Content -LiteralPath $requirements -Encoding utf8) {
    $path = Join-Path $destination $name
    if ($name.EndsWith('/')) {
        if (-not (Test-Path -LiteralPath $path -PathType Container) -or
            -not (Get-ChildItem -LiteralPath $path -File -Recurse -Force | Select-Object -First 1)) {
            throw "Missing or empty Linux resource directory: $name"
        }
    } elseif (-not (Test-Path -LiteralPath $path -PathType Leaf) -or (Get-Item -LiteralPath $path).Length -eq 0) {
        throw "Missing or empty Linux desktop artifact: $name"
    }
}
$names = @(Get-ChildItem -LiteralPath $destination -Force | Sort-Object Name | ForEach-Object Name)
if ($names | Where-Object { $_ -in @('Settings','Data','Worlds','terrariasplit.log','Terraria.exe') }) {
    throw 'The Linux package must not contain user data or game files.'
}
$manifest = [ordered]@{ schemaVersion = 1; managedRoots = $names }
$manifest | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $destination 'Runtime/terrariasplit-update-manifest.json') -Encoding utf8NoBOM
if ((Get-FileHash -LiteralPath $filter).Hash -ne (Get-FileHash -LiteralPath (Join-Path $destination 'TerrariaSplit.WorldFilter.so')).Hash) {
    throw 'Published native filter does not match the Linux build.'
}
if ($Archive) {
    $archivePath = "$destination.tar.gz"
    $output = [IO.File]::Open($archivePath, [IO.FileMode]::CreateNew)
    try {
        $gzip = [IO.Compression.GZipStream]::new($output, [IO.Compression.CompressionLevel]::Fastest, $true)
        $tar = [System.Formats.Tar.TarWriter]::new($gzip, $true)
        try {
            foreach ($file in Get-ChildItem -LiteralPath $destination -Recurse -File -Force) {
                if ($file.LinkType) { throw "Unexpected link: $($file.FullName)" }
                $relative = [IO.Path]::GetRelativePath($destination, $file.FullName).Replace('\', '/')
                $entry = [System.Formats.Tar.PaxTarEntry]::new([System.Formats.Tar.TarEntryType]::RegularFile, "$packageName/$relative")
                $entry.Mode = if ($relative -in 'TerrariaSplit.Desktop','createdump') { [IO.UnixFileMode]493 } else { [IO.UnixFileMode]420 }
                $data = $file.OpenRead()
                try {
                    $entry.DataStream = $data
                    $tar.WriteEntry($entry)
                } finally { $data.Dispose() }
            }
        } finally { $tar.Dispose(); $gzip.Dispose() }
    } finally { $output.Dispose() }
    Write-Output "Linux archive: $archivePath"
}
Write-Output "Linux desktop preview: $destination"
