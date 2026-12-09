[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+\.\d+$')][string]$Version = '0.2.1.0',
    [string]$CertificateThumbprint,
    # Microsoft Store 提出用（Partner Center で予約した識別名、署名なし）。省略時は自己署名の検証用。
    [switch]$Store
)
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$sdkRoot = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10/bin'
$sdk = Get-ChildItem $sdkRoot -Directory | Where-Object {
    $_.Name -match '^10\.0\.\d+\.0$' -and (Test-Path (Join-Path $_.FullName 'x64/makeappx.exe')) -and
    (Test-Path (Join-Path $_.FullName 'x64/signtool.exe')) -and
    (Test-Path (Join-Path $_.FullName 'x64/makepri.exe'))
} | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$sdk) { throw 'Install the Windows SDK with MakeAppx, MakePri and SignTool.' }
$makeappx = Join-Path $sdk.FullName 'x64/makeappx.exe'
$signtool = Join-Path $sdk.FullName 'x64/signtool.exe'
$makepri = Join-Path $sdk.FullName 'x64/makepri.exe'
if ($Store) {
    $identityName = 'Getperf.ClipInstant'
    $publisher = 'CN=23AC604C-6803-421F-8152-B36628D2ED05'
    $publisherDisplayName = 'Getperf'
    if ($Version -notmatch '\.0$') { throw 'Store packages require the revision number 0 (e.g. 1.0.0.0).' }
} else {
    $identityName = 'ClipInstant.Preview'
    $publisher = 'CN=ClipInstant Development'
    $publisherDisplayName = 'ClipInstant Development'
}
if ($Store) {
    $certificate = $null
} elseif ($CertificateThumbprint) {
    $certificate = Get-Item "Cert:/CurrentUser/My/$CertificateThumbprint"
} else {
    $certificate = Get-ChildItem Cert:/CurrentUser/My | Where-Object {
        $_.Subject -eq $publisher -and $_.HasPrivateKey -and $_.NotAfter -gt (Get-Date).AddDays(7) -and
        (@($_.EnhancedKeyUsageList.ObjectId) -contains '1.3.6.1.5.5.7.3.3')
    } | Sort-Object NotAfter -Descending | Select-Object -First 1
    if (!$certificate) {
        $certificate = New-SelfSignedCertificate -Type Custom -Subject $publisher -FriendlyName 'ClipInstant Preview MSIX' `
            -CertStoreLocation 'Cert:/CurrentUser/My' -KeyAlgorithm RSA -KeyLength 2048 -HashAlgorithm SHA256 `
            -KeyUsage DigitalSignature -KeyExportPolicy NonExportable -NotAfter (Get-Date).AddYears(2) `
            -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3','2.5.29.19={text}')
    }
}
if (!$Store -and ($certificate.Subject -ne $publisher -or !$certificate.HasPrivateKey -or $certificate.NotAfter -le (Get-Date))) {
    throw 'A valid signing certificate matching the manifest Publisher is required.'
}
$stage = Join-Path $repo "bin/msix-stage/$Version/$([guid]::NewGuid().ToString('N'))"
$output = Join-Path $repo "artifacts/$(if ($Store) { 'msix-store' } else { 'msix' })/$Version"
New-Item -ItemType Directory -Force $stage, $output | Out-Null
& dotnet publish (Join-Path $repo 'src/ClipInstant/ClipInstant.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=false -p:PublishTrimmed=false -p:DebugType=None -p:DebugSymbols=false `
    "-p:Version=$Version" "-p:InformationalVersion=$(if ($Store) { $Version } else { "$Version-preview" })" -o $stage
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }
$assets = Join-Path $stage 'Assets'
New-Item -ItemType Directory -Force $assets | Out-Null
Copy-Item (Join-Path $repo 'src/ClipInstant/Resources/AppIcon/*.png') $assets -Exclude Source.png
[xml]$manifest = Get-Content (Join-Path $repo 'packaging/AppxManifest.xml') -Raw
$manifest.Package.Identity.SetAttribute('Version', $Version)
$manifest.Package.Identity.SetAttribute('Name', $identityName)
$manifest.Package.Identity.SetAttribute('Publisher', $publisher)
$manifest.Package.Properties.PublisherDisplayName = $publisherDisplayName
Copy-Item (Join-Path $repo 'LICENSE') (Join-Path $stage 'LICENSE.txt')
$manifest.Save((Join-Path $stage 'AppxManifest.xml'))
# Qualifier filenames alone are insufficient: the shell resolves variants through PRI.
$priConfig = Join-Path (Split-Path $stage) "pri-$([IO.Path]::GetFileName($stage)).xml"
& $makepri createconfig /cf $priConfig /dq 'lang-ja-JP' /o
if ($LASTEXITCODE -ne 0) { throw 'MakePri configuration failed.' }
[xml]$priSettings = Get-Content $priConfig -Raw
# Index only visual assets and keep every variant in the main package.
$null = $priSettings.resources.RemoveChild($priSettings.resources.packaging)
$resourceList = Join-Path $stage 'icon-assets.resfiles'
Get-ChildItem $assets -Filter '*.png' | Sort-Object Name | ForEach-Object { "Assets\$($_.Name)" } |
    Set-Content $resourceList -Encoding UTF8
$priSettings.resources.index.SetAttribute('startIndexAt', 'icon-assets.resfiles')
foreach ($indexer in @($priSettings.resources.index.'indexer-config')) {
    $null = $priSettings.resources.index.RemoveChild($indexer)
}
$resfilesIndexer = $priSettings.CreateElement('indexer-config')
$resfilesIndexer.SetAttribute('type', 'resfiles')
$resfilesIndexer.SetAttribute('qualifierDelimiter', '.')
$null = $priSettings.resources.index.AppendChild($resfilesIndexer)
$priSettings.Save($priConfig)
& $makepri new /pr $stage /cf $priConfig /of (Join-Path $stage 'resources.pri') /o
if ($LASTEXITCODE -ne 0) { throw 'MakePri resource indexing failed.' }
# Validate the logical resource path, not just the presence of qualifier strings.
$priDump = Join-Path (Split-Path $stage) "pri-$([IO.Path]::GetFileName($stage)).dump.xml"
& $makepri dump /if (Join-Path $stage 'resources.pri') /of $priDump /o
if ($LASTEXITCODE -ne 0) { throw 'MakePri resource inspection failed.' }
[xml]$indexedResources = Get-Content $priDump -Raw
$appIcon = $indexedResources.SelectSingleNode("//NamedResource[@uri='ms-resource://$identityName/Files/Assets/Square44x44Logo.png']")
if (!$appIcon) { throw 'Manifest icon path is missing from PRI.' }
foreach ($variant in @('UNPLATED', 'LIGHTUNPLATED')) {
    if (@($appIcon.Candidate | Where-Object { $_.qualifiers -match "AlternateForm-$variant(,|$)" }).Count -ne 14) {
        throw "PRI must contain all 14 $variant icon sizes."
    }
}
foreach ($logo in @('Square44x44Logo', 'Square150x150Logo', 'StoreLogo')) {
    $resource = $indexedResources.SelectSingleNode("//NamedResource[@uri='ms-resource://$identityName/Files/Assets/$logo.png']")
    if (!$resource -or @($resource.Candidate | Where-Object { $_.qualifiers -match 'Scale-' }).Count -ne 5) {
        throw "PRI must contain all five scale variants for $logo."
    }
}
Remove-Item -LiteralPath $resourceList
$packageName = "ClipInstant_${Version}_x64.msix"
$package = Join-Path $output $packageName
& $makeappx pack /d $stage /p $package /h SHA256 /o
if ($LASTEXITCODE -ne 0) { throw 'MakeAppx validation or packaging failed.' }
if ($Store) {
    # Storeが署名する。提出前にWACKを実行し、版・識別名・ハッシュを提出記録と対応させる。
    $hash = Get-FileHash -LiteralPath $package -Algorithm SHA256
    "$($hash.Hash)  $packageName" | Set-Content (Join-Path $output 'SHA256SUMS.txt') -Encoding UTF8
    Write-Output "Store package (unsigned): $package"
    Write-Output "SHA256: $($hash.Hash)"
    return
}
& $signtool sign /fd SHA256 /sha1 $certificate.Thumbprint /s My $package
if ($LASTEXITCODE -ne 0) { throw 'SignTool signing failed.' }
# Verify the signature against its explicit public certificate without trusting it on this PC.
$publicCertificate = Join-Path $output 'ClipInstant-Test.cer'
Export-Certificate -Cert $certificate -FilePath $publicCertificate -Force | Out-Null
& (Join-Path $PSScriptRoot 'Test-Msix.ps1') -PackagePath $package -CertificatePath $publicCertificate
Copy-Item (Join-Path $repo 'packaging/INSTALL-ja.txt') (Join-Path $output 'INSTALL-ja.txt')
$hashes = @($package, $publicCertificate) | ForEach-Object {
    $hash = Get-FileHash -LiteralPath $_ -Algorithm SHA256
    "$($hash.Hash)  $([IO.Path]::GetFileName($_))"
}
$hashes | Set-Content (Join-Path $output 'SHA256SUMS.txt') -Encoding UTF8
@("Version: $Version", "Certificate thumbprint: $($certificate.Thumbprint)",
  "Certificate expires: $($certificate.NotAfter.ToString('yyyy-MM-dd'))", 'No timestamp (private test distribution).') |
    Set-Content (Join-Path $output 'BUILD-INFO.txt') -Encoding UTF8
$zip = Join-Path (Split-Path $output) "ClipInstant_${Version}_x64.zip"
Compress-Archive -Path (Join-Path $output '*') -DestinationPath $zip -Force
Write-Output "Distribution folder: $output"
Write-Output "Copy to test PC: $zip"
