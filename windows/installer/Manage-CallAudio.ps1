[CmdletBinding()]
param(
    [Parameter(Mandatory, ParameterSetName='Stage')][switch]$Stage,
    [Parameter(Mandatory, ParameterSetName='Register')][switch]$Register,
    [Parameter(Mandatory, ParameterSetName='Uninstall')][switch]$Uninstall,
    [Parameter(Mandatory, ParameterSetName='Register')]
    [Parameter(Mandatory, ParameterSetName='Uninstall')]
    [ValidatePattern('^S-1-[0-9-]+$')][string]$UserSid
)
$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Version.Build -lt 22000) { return }
$family = 'SkeinLink.CallAudio_1fdd0ybttv066'
if ($Stage) {
    $package = Join-Path $PSScriptRoot 'SkeinLink.CallAudio.msix'
    Add-AppxPackage -Stage -Path $package -AllowUnsigned -ForceUpdateFromAnyVersion
} elseif ($Uninstall) {
    $installed = Get-AppxPackage -User $UserSid -Name SkeinLink.CallAudio |
        Where-Object PackageFamilyName -eq $family
    if ($installed) { Remove-AppxPackage -Package $installed.PackageFullName -User $UserSid }
} else {
    if ([Security.Principal.WindowsIdentity]::GetCurrent().User.Value -ne $UserSid) {
        throw 'Unexpected Windows profile'
    }
    Add-AppxPackage -RegisterByFamilyName -MainPackage $family -ForceTargetApplicationShutdown
    if (!(Get-AppxPackage -Name SkeinLink.CallAudio | Where-Object PackageFamilyName -eq $family)) {
        throw 'Call audio package registration failed'
    }
}
