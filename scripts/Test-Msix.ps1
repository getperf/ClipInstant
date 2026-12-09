[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackagePath,
    [Parameter(Mandatory)][string]$CertificatePath
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.Security
$archive = [IO.Compression.ZipFile]::OpenRead([IO.Path]::GetFullPath($PackagePath))
function Read-Entry([string]$name) {
    $entry = $archive.GetEntry($name)
    if (!$entry) { throw "Missing package entry: $name" }
    $inputStream = $entry.Open()
    $outputStream = [IO.MemoryStream]::new()
    try { $inputStream.CopyTo($outputStream); return ,$outputStream.ToArray() }
    finally { $inputStream.Dispose(); $outputStream.Dispose() }
}
try {
    $signatureBytes = Read-Entry 'AppxSignature.p7x'
    if ([Text.Encoding]::ASCII.GetString($signatureBytes,0,4) -ne 'PKCX') { throw 'Invalid signature header.' }
    $cms = [Security.Cryptography.Pkcs.SignedCms]::new()
    $cms.Decode([byte[]]$signatureBytes[4..($signatureBytes.Length-1)])
    $cms.CheckSignature($true)
    $certificate = [Security.Cryptography.X509Certificates.X509Certificate2]::new([IO.Path]::GetFullPath($CertificatePath))
    try {
        if ($cms.SignerInfos.Count -ne 1 -or $cms.SignerInfos[0].Certificate.Thumbprint -ne $certificate.Thumbprint) {
            throw 'The package signer does not match the distributed certificate.'
        }
    } finally { $certificate.Dispose() }
    [xml]$blockMap = [Text.Encoding]::UTF8.GetString((Read-Entry 'AppxBlockMap.xml'))
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        foreach ($file in $blockMap.BlockMap.File) {
            $bytes = Read-Entry ($file.Name.Replace('\','/'))
            if ($bytes.Length -ne [long]$file.Size) { throw "Size mismatch: $($file.Name)" }
            $offset = 0
            foreach ($block in $file.Block) {
                $length = [Math]::Min(65536, $bytes.Length - $offset)
                $actual = [Convert]::ToBase64String($sha.ComputeHash($bytes, $offset, $length))
                if ($actual -ne $block.Hash) { throw "Hash mismatch: $($file.Name) at $offset" }
                $offset += $length
            }
            if ($offset -ne $bytes.Length) { throw "Incomplete block map: $($file.Name)" }
        }
    } finally { $sha.Dispose() }
    Write-Output 'CMS signature, signer certificate and payload block hashes verified. Device certificate trust and installation require a separate test.'
}
finally { $archive.Dispose() }
