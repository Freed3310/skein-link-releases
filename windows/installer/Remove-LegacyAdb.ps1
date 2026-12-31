param([Parameter(Mandatory=$true)][string]$InstallDir)
$ErrorActionPreference = 'Stop'
$folder = Join-Path $InstallDir 'ADB'
if (!(Test-Path -LiteralPath $folder -PathType Container)) { return }
if ((Get-Item -LiteralPath $folder -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { return }

# Only remove files from the old Windows bundle.
$known = [ordered]@{
    'adb.exe' = 'BAE5CE98846B19CAA74A34900850CAA8B21D01976932B2AD83BAEB5DE5651AEE'
    'AdbWinApi.dll' = 'ED20ABFB8B423029A2278D3947C1A1235774AFD1B0E0E08405591E6F1D237A49'
    'AdbWinUsbApi.dll' = 'AC658211AC7991CE581F4F2EFFF86358ABDCA8EB1BC0F38D7686CBF4215F7C1F'
    'NOTICE.txt' = '50BA5419A9E1F9E1236DEC2AABB18C0A179D225E29155567C9B0BAF2FC94A302'
    'source.properties' = '360A713F5700C3A1B2D5BBB8ED01C6D1ADE768C3F7971DF668B7234C057561A9'
}
$matched = @()
foreach ($name in $known.Keys) {
    $file = Join-Path $folder $name
    if (!(Test-Path -LiteralPath $file)) { continue }
    $item = Get-Item -LiteralPath $file -Force
    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { return }
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $known[$name]) { return }
    $matched += $file
}
foreach ($file in $matched) { Remove-Item -LiteralPath $file -Force }
if (!(Get-ChildItem -LiteralPath $folder -Force)) { [IO.Directory]::Delete($folder) }
