$ErrorActionPreference = 'Stop'
$owners = 'SOFTWARE\Skein Link\InstallerUsers'
$registry = [Microsoft.Win32.Registry]::Users
$machine = [Microsoft.Win32.Registry]::LocalMachine
$reg = "$env:SystemRoot\System32\reg.exe"

function Open-ProfileHive($Name, $File) {
    $key = $registry.OpenSubKey($Name)
    if ($key) { $key.Close(); return $Name }
    if (!$File -or !(Test-Path -LiteralPath $File -PathType Leaf)) { return $Name }
    $mount = 'SkeinLink-' + [guid]::NewGuid().ToString('N')
    & $reg load "HKU\$mount" $File | Out-Null
    if ($LASTEXITCODE) { throw "Cannot load profile hive $Name" }
    $mounted.Add($mount)
    return $mount
}

function Remove-Settings($Sid, $Directory) {
    $profile = $machine.OpenSubKey("SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$Sid")
    $homeDir = $null
    if ($profile) {
        try { $homeDir = $profile.GetValue('ProfileImagePath') } finally { $profile.Close() }
    }
    $user = Open-ProfileHive $Sid $(if ($homeDir) { Join-Path $homeDir 'NTUSER.DAT' })
    $classes = Open-ProfileHive "${Sid}_Classes" $(if ($homeDir) {
        Join-Path $homeDir 'AppData\Local\Microsoft\Windows\UsrClass.dat'
    })
    $exe = Join-Path $Directory 'SkeinLink.App.exe'
    $run = $registry.OpenSubKey("$user\Software\Microsoft\Windows\CurrentVersion\Run", $true)
    if ($run) {
        try {
            if ($run.GetValue('SkeinLink') -eq ('"' + $exe + '" --autostart')) {
                $run.DeleteValue('SkeinLink', $false)
            }
        } finally { $run.Close() }
    }
    $menu = "$classes\*\shell\SkeinLink.Send"
    $command = $registry.OpenSubKey("$menu\command")
    if ($command) {
        try { $owned = $command.GetValue('') -eq ('"' + $exe + '" --share "%1"') }
        finally { $command.Close() }
        if ($owned) { $registry.DeleteSubKeyTree($menu, $false) }
    }
    & "$PSHOME\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PSScriptRoot\Unregister-Explorer.ps1" -UserSid $Sid -UserHive $user -ClassesHive $classes
    if ($LASTEXITCODE) { throw 'Explorer cleanup failed' }
}

$users = $machine.OpenSubKey($owners, $true)
if (!$users) { return }
$failed = $false
try {
    foreach ($sid in $users.GetValueNames()) {
        if ($sid -notmatch '^S-1-(5-21|12-1)(-\d+){4}\z') { continue }
        $mounted = [Collections.Generic.List[string]]::new()
        $ok = $true
        try { Remove-Settings $sid $users.GetValue($sid) }
        catch { Write-Warning $_; $ok = $false }
        finally {
            foreach ($mount in $mounted) {
                & $reg unload "HKU\$mount" | Out-Null
                if ($LASTEXITCODE) { $ok = $false }
            }
        }
        try {
            if (Test-Path -LiteralPath "$PSScriptRoot\Manage-CallAudio.ps1") {
                & "$PSScriptRoot\Manage-CallAudio.ps1" -Uninstall -UserSid $sid
            }
        } catch { Write-Warning $_; $ok = $false }
        if ($ok) { $users.DeleteValue($sid, $false) } else { $failed = $true }
    }
    $empty = $users.ValueCount -eq 0
} finally { $users.Close() }
if ($empty) { $machine.DeleteSubKey($owners, $false) }
if ($failed) { throw 'Profile cleanup incomplete' }
