#requires -Version 7.0
param([switch]$SkipPublish)
$ErrorActionPreference = 'Stop'
$env:PYTHONUTF8 = '1'
$env:PYTHONIOENCODING = 'utf-8'
$env:CI = 'true'
$root = Split-Path -Parent $PSScriptRoot
if (!$SkipPublish) { & "$PSScriptRoot/Publish.ps1" }

[xml]$project = Get-Content -LiteralPath "$root/src/SaruJL/SaruJL.csproj" -Raw
$version = $project.Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid release version.' }
$output = Join-Path $root 'artifacts/release'
$payload = Join-Path $root 'artifacts/SaruJL'
New-Item -ItemType Directory -Force -Path $output | Out-Null
$name = "SaruJL-$version-Update-x64.zip"
$package = Join-Path $output $name
$checksums = Join-Path $output "SaruJL-$version-Update-SHA256SUMS.txt"
foreach ($required in 'SaruJL.exe', 'SaruJL.dll', 'SaruJL.runtimeconfig.json', 'SaruJL.deps.json') {
    if (!(Test-Path -LiteralPath (Join-Path $payload $required) -PathType Leaf)) {
        throw "Missing $required. Run scripts/Publish.ps1 first."
    }
}

$items = Get-ChildItem -LiteralPath $payload -Force -Recurse | Sort-Object FullName
if ($items | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }) {
    throw 'The publish directory contains links.'
}

# Root-level executables make the same archive usable as a portable distribution.
$temporary = "$package.$([guid]::NewGuid().ToString('N')).tmp"
$utf8 = [Text.UTF8Encoding]::new($false)
$manifest = [ordered]@{ Product = 'SaruJL'; Version = $version; Files = [Collections.Generic.List[object]]::new() }
$zip = [IO.Compression.ZipFile]::Open($temporary, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in $items) {
        if ($file.PSIsContainer) { continue }
        $relative = [IO.Path]::GetRelativePath($payload, $file.FullName).Replace('\', '/')
        if ($relative -in 'Uninstall.exe', 'SaruJL.install.ini', 'update-manifest.json' -or
            $file.Extension -in '.jsonl', '.ndjson', '.pdb' -or
            $relative.StartsWith('../') -or [IO.Path]::IsPathRooted($relative)) {
            throw "Invalid package entry $relative"
        }
        $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        $manifest.Files.Add([ordered]@{ Path = $relative; Sha256 = $hash })
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file.FullName, $relative,
            [IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
    $entry = $zip.CreateEntry('update-manifest.json')
    $writer = [IO.StreamWriter]::new($entry.Open(), $utf8)
    try { $writer.Write(($manifest | ConvertTo-Json -Depth 5)) } finally { $writer.Dispose() }
} finally {
    $zip.Dispose()
}
[IO.File]::Move($temporary, $package, $true)
$hash = (Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText($checksums, "$hash  $name" + [char]10, $utf8)
Write-Output "$package  $hash"
