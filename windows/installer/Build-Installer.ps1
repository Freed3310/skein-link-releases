param(
    [string]$Version = '0.2.0',
    [string]$OutputName,
    [string]$CableArchive = '',
    [string]$RuntimeDir = '',
    [switch]$SkipPublish,
    [switch]$Standard,
    [switch]$Offline
)

$ErrorActionPreference = 'Stop'
if ($Standard -and $Offline) { throw 'Choose either -Standard or -Offline.' }
if (-not $PSBoundParameters.ContainsKey('OutputName')) {
    $edition = if ($Offline) { 'Offline' } else { 'Standard' }
    $OutputName = "Skein-Link-Windows-$Version-x64-$edition"
}
$webInstaller = if ($Offline) { 'web.exe' } else { 'bootstrap.exe' }
$webLink = if ($Offline) { '2124701' } else { '2124703' }
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$publishDir = Join-Path $repoRoot 'dist\publish\win-x64'
$outputDir = Join-Path $repoRoot 'dist\installer'
$issPath = Join-Path $PSScriptRoot 'SkeinLink.iss'
$csprojPath = Join-Path $repoRoot 'src\SkeinLink.App\SkeinLink.App.csproj'

if ($Version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+$') {
    throw "Version must be Major.Minor.Patch (e.g. 0.2.0). Got: $Version"
}

$isccCandidates = @(
    'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
    'C:\Program Files\Inno Setup 6\ISCC.exe',
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
)
$iscc = $isccCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $iscc) {
    $cmd = Get-Command 'iscc' -ErrorAction SilentlyContinue
    if ($cmd) { $iscc = $cmd.Source }
}
if (-not $iscc) {
    throw 'Inno Setup 6 compiler (ISCC.exe) not found. Install via: winget install --id JRSoftware.InnoSetup -e'
}

if (-not $SkipPublish) {
    if (Test-Path -LiteralPath $publishDir) {
        Remove-Item -LiteralPath $publishDir -Recurse -Force
    }
    New-Item -ItemType Directory -Force -Path $publishDir | Out-Null

    Write-Host "Publishing Release win-x64 self-contained v$Version..."
    & dotnet publish $csprojPath `
        -c Release `
        -p:Platform=x64 `
        -r win-x64 `
        --self-contained true `
        -p:AppVersion=$Version `
        -p:DebugType=None `
        "-p:PathMap=$repoRoot=/_/windows" `
        -p:DebugSymbols=false `
        -o $publishDir
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE"
    }
}

& (Join-Path $PSScriptRoot 'Build-CallAudio.ps1') -Version $Version
$requiredFiles = @(
    'SkeinLink.App.exe',
    'SkeinLink.Core.dll',
    'SkeinLink.Platform.Windows.dll',
    'SkeinLink.Transports.dll',
    'NAudio.Wasapi.dll',
    'NAudio.Core.dll',
    'coreclr.dll',
    'hostfxr.dll',
    'Microsoft.WindowsAppRuntime.dll',
    'Assets\AppIcon.ico',
    'Assets\AppIcon.png',
    'Licenses\LICENSE', 'Licenses\NOTICE'
)
foreach ($rel in $requiredFiles) {
    $full = Join-Path $publishDir $rel
    if (-not (Test-Path -LiteralPath $full)) {
        throw "Required payload file missing from publish output: $full"
    }
}
foreach ($setupScript in @('Install-AoaSwitch.ps1', 'AoaSwitch.cs', 'Manage-Firewall.ps1', 'Unregister-Explorer.ps1', 'Remove-Profiles.ps1')) {
    $scriptFull = Join-Path $PSScriptRoot $setupScript
    if (-not (Test-Path -LiteralPath $scriptFull)) {
        throw "Required installer script missing: $scriptFull"
    }
}

New-Item -ItemType Directory -Force -Path $outputDir | Out-Null
$stage = Join-Path ([IO.Path]::GetTempPath()) ("SkeinLink-Cable-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
try {
    $zip = Join-Path $stage 'VBCABLE_Driver_Pack46.zip'
    if ($CableArchive) {
        Copy-Item -LiteralPath $CableArchive -Destination $zip
    } else {
        Invoke-WebRequest -UseBasicParsing -Uri "https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack46.zip" -OutFile $zip
    }
    if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne 'BC44E8974191A5A2427D6C979E2DAB08DBB09925F3F435DFA2F0BA3E45B6EB90') {
        throw 'Unexpected VB-CABLE package hash'
    }
    $cableDir = Join-Path $stage 'VB-CABLE'
    Expand-Archive -LiteralPath $zip -DestinationPath $cableDir
    foreach ($file in 'VBCABLE_Setup_x64.exe', 'vbaudio_cable64_win10.cat') {
        if ((Get-AuthenticodeSignature (Join-Path $cableDir $file)).Status -ne 'Valid') {
            throw "Invalid signature: $file"
        }
    }

    if (-not $RuntimeDir) {
        $RuntimeDir = $stage
        Invoke-WebRequest -UseBasicParsing -Uri "https://go.microsoft.com/fwlink/p/?LinkId=$webLink" -OutFile "$stage\$webInstaller"
    }
    $RuntimeDir = (Resolve-Path $RuntimeDir).Path
    foreach ($file in $webInstaller) {
        $signature = Get-AuthenticodeSignature (Join-Path $RuntimeDir $file)
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'CN=Microsoft Corporation,') {
            throw "Invalid Microsoft signature: $file"
        }
    }

    & (Join-Path $repoRoot 'src\SkeinLink.Unlock\Build.ps1') -Output (Join-Path $repoRoot 'dist\unlock')
    Write-Host "Building installer with $iscc..."
    $terms = "$stage\MicrosoftTerms.txt"
    @('The following terms apply to Microsoft components only. Skein Link remains separately licensed under AGPL v3 with additional permissions.',
      (Get-Content -Raw -Encoding UTF8 "$repoRoot\..\licenses\windows\Microsoft.WindowsAppSDK-LICENSE.txt"),
      (Get-Content -Raw -Encoding UTF8 "$repoRoot\..\licenses\windows\Windows-SDK.txt")) | Set-Content -Encoding UTF8 $terms
    & $iscc `
        "/DTermsFile=$terms" `
        "/DMyAppVersion=$Version" `
        "/DRuntimeDir=$RuntimeDir" `
        "/DWebInstaller=$webInstaller" `
        "/DCableDir=$cableDir" `
        "/DPublishDir=$publishDir" `
        "/DOutputDir=$outputDir" `
        "/DOutputBaseName=$OutputName" `
        $issPath
    if ($LASTEXITCODE -ne 0) {
        throw "ISCC failed with exit code $LASTEXITCODE"
    }
} finally {
    Remove-Item -LiteralPath $stage -Recurse -Force
}

$installerPath = Join-Path $outputDir "$OutputName.exe"
$item = Get-Item -LiteralPath $installerPath
$hash = (Get-FileHash -LiteralPath $installerPath -Algorithm SHA256).Hash
$sig = Get-AuthenticodeSignature -LiteralPath $installerPath

[PSCustomObject]@{
    Path            = $item.FullName
    Version         = $Version
    SizeBytes       = $item.Length
    SizeMB          = [math]::Round($item.Length / 1MB, 2)
    SHA256          = $hash
    SignatureStatus = [string]$sig.Status
    Signer          = if ($sig.SignerCertificate) { $sig.SignerCertificate.Subject } else { $null }
} | Format-List
