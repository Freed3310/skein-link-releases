$ErrorActionPreference = 'Stop'
$file = Join-Path $PSScriptRoot 'vc_redist.x64.exe'
$signature = Get-AuthenticodeSignature -LiteralPath $file
if ($signature.Status -ne 'Valid' -or
    $signature.SignerCertificate.GetNameInfo('SimpleName', $false) -ne 'Microsoft Corporation' -or
    (Get-Item -LiteralPath $file).VersionInfo.ProductName -notmatch '^Microsoft Visual C\+\+ v14 Redistributable \(x64\) - 14\.') {
    exit 1
}
exit 0
