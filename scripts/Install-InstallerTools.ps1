#requires -Version 7.0
param([string]$PackageCache)
$ErrorActionPreference = 'Stop'
$env:PYTHONUTF8 = '1'
$env:PYTHONIOENCODING = 'utf-8'
$env:CI = 'true'

# Pinned Ubuntu 24.04 packages. Only extract under this checkout, without sudo.
$root = Split-Path -Parent $PSScriptRoot
if ($root -notmatch '^([A-Za-z]):\\(.*)$') { throw 'A drive path is required for WSL.' }
$wslPath = '/mnt/' + $Matches[1].ToLowerInvariant() + '/' + $Matches[2].Replace('\', '/')
$cd = "cd '" + $wslPath.Replace("'", "'\''") + "'"
if ($PackageCache) {
    $source = [IO.Path]::GetFullPath($PackageCache, $root)
    $target = Join-Path $root '.tools/nsis-packages'
    New-Item -ItemType Directory -Force -Path $target | Out-Null
    foreach ($deb in 'nsis_3.09-4ubuntu1_amd64.deb', 'nsis-common_3.09-4ubuntu1_all.deb') {
        Copy-Item -LiteralPath (Join-Path $source $deb) -Destination $target
    }
}
$steps = @(
    $cd
    'mkdir -p .tools/nsis-packages .tools/nsis-root'
    'cd .tools/nsis-packages'
    '(test -f nsis_3.09-4ubuntu1_amd64.deb || apt-get download nsis=3.09-4ubuntu1)'
    '(test -f nsis-common_3.09-4ubuntu1_all.deb || apt-get download nsis-common=3.09-4ubuntu1)'
    "echo '9e061bef1a8b611aeb2ea76d9a3bd7722b960ca1a9dff8e38d2ab51e5a8f5e5b  nsis_3.09-4ubuntu1_amd64.deb' | sha256sum -c -"
    "echo '49471b9debdee4751ebb4caf6b705cc4c678eebfaecefbe56362258893f85859  nsis-common_3.09-4ubuntu1_all.deb' | sha256sum -c -"
    'dpkg-deb -x nsis_3.09-4ubuntu1_amd64.deb ../nsis-root'
    'dpkg-deb -x nsis-common_3.09-4ubuntu1_all.deb ../nsis-root'
    'NSISDIR=../nsis-root/usr/share/nsis ../nsis-root/usr/bin/makensis -VERSION'
)
& wsl.exe bash -lc ($steps -join ' && ')
if ($LASTEXITCODE -ne 0) { throw 'NSIS setup failed. Check WSL Ubuntu 24.04 and the package cache.' }
