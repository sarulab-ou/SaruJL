#requires -Version 7.0
$ErrorActionPreference = 'Stop'
$env:PYTHONUTF8 = '1'
$env:PYTHONIOENCODING = 'utf-8'
$env:CI = 'true'
$root = Split-Path -Parent $PSScriptRoot
$payload = Join-Path $root 'artifacts/SaruJL'

Push-Location -LiteralPath $root
try {
    & dotnet publish src/SaruJL/SaruJL.csproj -c Release -r win-x64 --self-contained true --nologo `
        --disable-build-servers -o $payload '-p:DebugType=None' '-p:DebugSymbols=false'
    if ($LASTEXITCODE -ne 0) { throw 'Publishing SaruJL failed.' }
    if (Test-Path -LiteralPath 'README.md') {
        Copy-Item -LiteralPath 'README.md' -Destination $payload -Force
    }

    # Include notices from the actual runtime packs selected by the SDK.
    $assets = Get-Content -Raw -LiteralPath 'src/SaruJL/obj/project.assets.json' | ConvertFrom-Json -AsHashtable
    $runtime = Get-Content -Raw -LiteralPath "$payload/SaruJL.runtimeconfig.json" | ConvertFrom-Json
    foreach ($framework in $runtime.runtimeOptions.includedFrameworks) {
        $relative = "$($framework.name.ToLowerInvariant()).runtime.win-x64/$($framework.version)"
        $pack = $assets.packageFolders.Keys | ForEach-Object { Join-Path $_ $relative } |
            Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        if (!$pack) { throw "Runtime package not found: $relative" }
        foreach ($notice in Get-ChildItem -LiteralPath $pack -File | Where-Object Name -in @('LICENSE', 'LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT')) {
            Copy-Item -LiteralPath $notice.FullName -Destination "$payload/$($framework.name)-$($notice.BaseName).txt" -Force
        }
    }
    Write-Host "Published $payload/SaruJL.exe"
} finally {
    Pop-Location
}
