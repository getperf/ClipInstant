[CmdletBinding()]
param()
# GitHub Releases 向けの ZIP（.NET 同梱・単一ファイル・署名なし）を作る。版は csproj の Version を使う。
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$project = Join-Path $repo 'src/ClipInstant/ClipInstant.csproj'
$version = ([xml](Get-Content $project -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (!$version) { throw 'Version is not set in ClipInstant.csproj.' }
$name = "ClipInstant-$version-win-x64"
$stage = Join-Path $repo "bin/zip-stage/$([guid]::NewGuid().ToString('N'))/$name"
$output = Join-Path $repo "artifacts/zip/$version"
New-Item -ItemType Directory -Force $stage, $output | Out-Null
& dotnet publish $project -c Release -r win-x64 --self-contained true -o $stage `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:PublishTrimmed=false `
    -p:DebugType=None -p:DebugSymbols=false
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }
Copy-Item (Join-Path $repo 'LICENSE') (Join-Path $stage 'LICENSE.txt')
$zip = Join-Path $output "$name.zip"
Compress-Archive -Path $stage -DestinationPath $zip -Force
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash
"$hash  $name.zip" | Set-Content (Join-Path $output 'SHA256SUMS.txt') -Encoding ascii
Get-ChildItem $stage | Select-Object Name, Length | Format-Table -AutoSize | Out-String | Write-Host
Write-Host "ZIP: $zip"
Write-Host "SHA256: $hash"
