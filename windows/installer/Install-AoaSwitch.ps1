param(
    [ValidateSet('Install', 'Upgrade', 'Approve', 'Uninstall', 'Status')]
    [string]$Mode = 'Install',
    [string]$Serial = '',
    [string]$UserSid = '',
    [string]$HelperDir = (Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'Skein Link USB'),
    [string]$TaskName = 'SkeinLink-AoaPixel',
    [string]$SourceCs = (Join-Path $PSScriptRoot 'AoaSwitch.cs')
)

$ErrorActionPreference = 'Stop'
if (![Environment]::Is64BitProcess) { throw 'Expected an x64 elevated PowerShell process.' }
if ($Serial -and $Serial -cnotmatch '^[A-Z0-9]{6,64}\z') {
    throw 'Invalid device serial format. Expected 6-64 uppercase alphanumeric characters.'
}

$exePath = Join-Path $HelperDir 'AoaSwitch.exe'
$cfgPath = Join-Path $HelperDir 'approved.cfg'
$backupDir = Join-Path $HelperDir '.backup'
$cscPath = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'

function Resolve-UserSid {
    if ($UserSid) {
        if ($UserSid -notmatch '^S-1-(5-21|12-1)(-\d+){4}\z') { throw 'Invalid user SID' }
        return $UserSid
    }
    if ($Mode -in 'Approve','Upgrade') { throw 'Missing original user SID' }
    return [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
}

function Protect-Directory([string]$Path) {
    & "$env:windir\System32\icacls.exe" $Path /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Failed to protect directory ACL: $Path" }
}

function Assert-TaskOwnership {
    $existing = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
    if ($existing) {
        $actionExe = ($existing.Actions | Select-Object -First 1).Execute
        if (-not [string]::Equals($actionExe, $exePath, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Scheduled task '$TaskName' already exists and points to '$actionExe'. Refusing to overwrite."
        }
    }
    return $existing
}

function Read-ApprovedSerials([string]$FilePath) {
    $result = New-Object System.Collections.Generic.List[string]
    if (-not (Test-Path -LiteralPath $FilePath)) { return ,$result }
    foreach ($raw in Get-Content -LiteralPath $FilePath -ErrorAction SilentlyContinue) {
        $line = $raw.Trim()
        if ($line -and -not $line.StartsWith('#') -and ($line -cmatch '^[A-Z0-9]{6,64}\z')) {
            if (-not $result.Contains($line)) { $result.Add($line) }
        }
    }
    return ,$result
}

function Get-LegacyEmbeddedSerial([string]$BinaryPath) {
    if (-not (Test-Path -LiteralPath $BinaryPath)) { return $null }
    try {
        $bytes = [System.IO.File]::ReadAllBytes($BinaryPath)
        $text = [System.Text.Encoding]::Unicode.GetString($bytes)
        if ($text -match 'USB\\VID_18D1&PID_4EE1\\([A-Z0-9]{6,64})') {
            return $Matches[1].ToUpperInvariant()
        }
    } catch {}
    return $null
}

function Write-ApprovedConfig([string]$FilePath, [System.Collections.Generic.List[string]]$Serials) {
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add('# Skein Link approved Android USB serial numbers (managed by administrators only).')
    foreach ($s in $Serials) { $lines.Add($s) }
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllLines($FilePath, $lines, $utf8NoBom)
}

function Register-HelperTask([string]$Sid) {
    $svc = New-Object -ComObject Schedule.Service
    $svc.Connect()
    $task = $svc.NewTask(0)
    $task.Principal.UserId = 'SYSTEM'
    $task.Principal.LogonType = 5
    $task.Settings.DisallowStartIfOnBatteries = $false
    $task.Settings.StopIfGoingOnBatteries = $false
    $task.Settings.MultipleInstances = 2
    $task.Settings.ExecutionTimeLimit = 'PT2M'
    $action = $task.Actions.Create(0)
    $action.Path = $exePath
    $action.WorkingDirectory = $HelperDir
    $users = @($Sid)
    $profiles = Get-Item -LiteralPath 'HKLM:\SOFTWARE\Skein Link\InstallerUsers' -ErrorAction SilentlyContinue
    if ($profiles) {
        $users += $profiles.GetValueNames() | Where-Object { $_ -match '^S-1-(5-21|12-1)(-\d+){4}\z' }
    }
    $acl = 'D:P(A;;GA;;;SY)(A;;GA;;;BA)'
    foreach ($user in ($users | Sort-Object -Unique)) { $acl += "(A;;GRGX;;;$user)" }
    $svc.GetFolder('\').RegisterTaskDefinition($TaskName, $task, 6, 'SYSTEM', $null, 5, $acl) | Out-Null
}

function Restore-StockMtpForSerials([System.Collections.Generic.List[string]]$Serials) {
    $toRestore = New-Object System.Collections.Generic.List[string]
    foreach ($s in $Serials) {
        $id = "USB\VID_18D1&PID_4EE1\$s"
        $regPath = "HKLM:\SYSTEM\CurrentControlSet\Enum\$id"
        if (Test-Path -LiteralPath $regPath) {
            $svc = (Get-ItemProperty -LiteralPath $regPath -Name Service -ErrorAction SilentlyContinue).Service
            if ($svc -eq 'WinUSB') {
                $toRestore.Add($id)
            }
        }
    }
    if ($toRestore.Count -eq 0) { return }
    $code = @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
public static class MtpRestore {
    const int CompatibleDrivers = 2, EnumSingleInf = 0x10000, AllowExcluded = 0x800;
    [DllImport("setupapi", SetLastError = true)] static extern IntPtr SetupDiCreateDeviceInfoList(IntPtr guid, IntPtr hwnd);
    [DllImport("setupapi", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiOpenDeviceInfoW(IntPtr set, string id, IntPtr hwnd, int flags, IntPtr dev);
    [DllImport("setupapi")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("setupapi", SetLastError = true)] static extern bool SetupDiGetDeviceInstallParamsW(IntPtr set, IntPtr dev, IntPtr parameters);
    [DllImport("setupapi", SetLastError = true)] static extern bool SetupDiSetDeviceInstallParamsW(IntPtr set, IntPtr dev, IntPtr parameters);
    [DllImport("setupapi", SetLastError = true)] static extern bool SetupDiBuildDriverInfoList(IntPtr set, IntPtr dev, int type);
    [DllImport("setupapi", SetLastError = true)] static extern bool SetupDiEnumDriverInfoW(IntPtr set, IntPtr dev, int type, int index, IntPtr driver);
    [DllImport("setupapi", SetLastError = true)] static extern bool SetupDiGetDriverInfoDetailW(IntPtr set, IntPtr dev, IntPtr driver, IntPtr detail, int size, out int required);
    [DllImport("newdev", SetLastError = true)] static extern bool DiInstallDevice(IntPtr hwnd, IntPtr set, IntPtr dev, IntPtr driver, int flags, out bool reboot);
    static IntPtr Buf(int sz) { var p = Marshal.AllocHGlobal(sz); Marshal.Copy(new byte[sz], 0, p, sz); Marshal.WriteInt32(p, sz); return p; }
    public static void Restore(string id) {
        var set = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
        if (set == new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error());
        var dev = Buf(32); var prm = Buf(584); var drv = Buf(1568); var det = Buf(8192);
        try {
            if (!SetupDiOpenDeviceInfoW(set, id, IntPtr.Zero, 0, dev)) return;
            if (!SetupDiGetDeviceInstallParamsW(set, dev, prm)) return;
            Marshal.WriteInt32(prm, 4, Marshal.ReadInt32(prm, 4) | EnumSingleInf | 0x800000);
            Marshal.WriteInt32(prm, 8, AllowExcluded);
            var inf = (Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\INF\wpdmtp.inf" + "\0").ToCharArray();
            Marshal.Copy(inf, 0, IntPtr.Add(prm, 60), inf.Length);
            if (!SetupDiSetDeviceInstallParamsW(set, dev, prm)) return;
            if (!SetupDiBuildDriverInfoList(set, dev, CompatibleDrivers)) return;
            for (int i = 0; SetupDiEnumDriverInfoW(set, dev, CompatibleDrivers, i, drv); i++) {
                Marshal.WriteInt32(det, 1584); int req;
                if (!SetupDiGetDriverInfoDetailW(set, dev, drv, det, 8192, out req)) continue;
                var hw = Marshal.PtrToStringUni(IntPtr.Add(det, 1576));
                if (!String.Equals(hw, @"USB\MS_COMP_MTP", StringComparison.OrdinalIgnoreCase)) continue;
                bool reboot;
                DiInstallDevice(IntPtr.Zero, set, dev, drv, 0, out reboot);
                return;
            }
        } finally {
            SetupDiDestroyDeviceInfoList(set);
            Marshal.FreeHGlobal(dev); Marshal.FreeHGlobal(prm); Marshal.FreeHGlobal(drv); Marshal.FreeHGlobal(det);
        }
    }
}
'@
    Add-Type -TypeDefinition $code -Language CSharp | Out-Null
    foreach ($id in $toRestore) {
        try { [MtpRestore]::Restore($id) } catch {}
    }
}

switch ($Mode) {
    'Status' {
        $task = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
        $serials = Read-ApprovedSerials $cfgPath
        $legacy = if ($serials.Count -eq 0) { Get-LegacyEmbeddedSerial $exePath } else { $null }
        [PSCustomObject]@{
            TaskExists      = $null -ne $task
            TaskState       = if ($task) { [string]$task.State } else { $null }
            TaskExecute     = if ($task) { ($task.Actions | Select-Object -First 1).Execute } else { $null }
            HelperDir       = $HelperDir
            ExeExists       = Test-Path -LiteralPath $exePath
            CfgExists       = Test-Path -LiteralPath $cfgPath
            ApprovedSerials = @($serials)
            LegacySerial    = $legacy
        } | ConvertTo-Json -Depth 3
        return
    }

    'Uninstall' {
        $serials = Read-ApprovedSerials $cfgPath
        $legacy = Get-LegacyEmbeddedSerial $exePath
        if ($legacy -and -not $serials.Contains($legacy)) { $serials.Add($legacy) }
        Restore-StockMtpForSerials $serials

        $existing = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
        if ($existing) {
            $actionExe = ($existing.Actions | Select-Object -First 1).Execute
            if ([string]::Equals($actionExe, $exePath, [StringComparison]::OrdinalIgnoreCase)) {
                Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false
            }
        }
        foreach ($f in @($exePath, $cfgPath, (Join-Path $HelperDir 'AoaSwitch.exe.new'), (Join-Path $HelperDir 'approved.cfg.new'))) {
            if (Test-Path -LiteralPath $f) { Remove-Item -LiteralPath $f -Force }
        }
        if (Test-Path -LiteralPath $backupDir) { Remove-Item -LiteralPath $backupDir -Recurse -Force }
        if ((Test-Path -LiteralPath $HelperDir) -and ((Get-ChildItem -LiteralPath $HelperDir -Force).Count -eq 0)) {
            Remove-Item -LiteralPath $HelperDir -Force
        }
        return
    }

    default {
        if (-not (Test-Path -LiteralPath $SourceCs)) {
            throw "Helper source file not found: $SourceCs"
        }
        $existingTask = Assert-TaskOwnership
        $dirExisted = Test-Path -LiteralPath $HelperDir
        $exeExisted = Test-Path -LiteralPath $exePath
        $cfgExisted = Test-Path -LiteralPath $cfgPath
        $sid = Resolve-UserSid

        $serials = Read-ApprovedSerials $cfgPath
        if (-not $cfgExisted -and $exeExisted) {
            $legacy = Get-LegacyEmbeddedSerial $exePath
            if ($legacy -and -not $serials.Contains($legacy)) { $serials.Add($legacy) }
        }
        if ($Mode -eq 'Approve') {
            if (-not $Serial) {
                $candidates = Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue |
                    Where-Object { $_.InstanceId -match '^USB\\VID_18D1&PID_(4EE1|4EE7|2D00|2D01)\\([A-Z0-9]{6,64})$' } |
                    ForEach-Object { if ($_.InstanceId -match '\\([A-Z0-9]{6,64})$') { $Matches[1].ToUpperInvariant() } } |
                    Select-Object -Unique
                if (@($candidates).Count -eq 1) { $Serial = @($candidates)[0] }
                else { throw 'Specify -Serial for Approve mode when zero or multiple Pixel devices are connected.' }
            }
            if (-not $serials.Contains($Serial)) { $serials.Add($Serial) }
        }
        elseif ($Serial -and -not $serials.Contains($Serial)) {
            $serials.Add($Serial)
        }

        if (-not $dirExisted) {
            New-Item -ItemType Directory -Path $HelperDir | Out-Null
        }
        Protect-Directory $HelperDir

        if (Test-Path -LiteralPath $backupDir) { Remove-Item -LiteralPath $backupDir -Recurse -Force }
        New-Item -ItemType Directory -Path $backupDir | Out-Null
        $oldTaskXmlPath = Join-Path $backupDir 'task.xml'
        $oldExeBackup = Join-Path $backupDir 'AoaSwitch.exe'
        $oldCfgBackup = Join-Path $backupDir 'approved.cfg'
        $newExe = Join-Path $HelperDir 'AoaSwitch.exe.new'
        $newCfg = Join-Path $HelperDir 'approved.cfg.new'
        $committed = $false

        try {
            if ($existingTask) {
                Export-ScheduledTask -TaskName $TaskName | Set-Content -LiteralPath $oldTaskXmlPath -Encoding UTF8
            }
            if ($exeExisted) { Copy-Item -LiteralPath $exePath -Destination $oldExeBackup -Force }
            if ($cfgExisted) { Copy-Item -LiteralPath $cfgPath -Destination $oldCfgBackup -Force }

            & $cscPath /nologo /noconfig /reference:System.dll /platform:x64 /target:winexe "/out:$newExe" $SourceCs
            if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $newExe)) {
                throw "AoaSwitch.cs compilation failed with exit code $LASTEXITCODE"
            }
            Write-ApprovedConfig $newCfg $serials

            Move-Item -LiteralPath $newExe -Destination $exePath -Force
            Move-Item -LiteralPath $newCfg -Destination $cfgPath -Force
            Register-HelperTask $sid
            $committed = $true
        }
        catch {
            if (Test-Path -LiteralPath $newExe) { Remove-Item -LiteralPath $newExe -Force -ErrorAction SilentlyContinue }
            if (Test-Path -LiteralPath $newCfg) { Remove-Item -LiteralPath $newCfg -Force -ErrorAction SilentlyContinue }
            if ($exeExisted -and (Test-Path -LiteralPath $oldExeBackup)) {
                Copy-Item -LiteralPath $oldExeBackup -Destination $exePath -Force -ErrorAction SilentlyContinue
            } elseif (-not $exeExisted -and (Test-Path -LiteralPath $exePath)) {
                Remove-Item -LiteralPath $exePath -Force -ErrorAction SilentlyContinue
            }
            if ($cfgExisted -and (Test-Path -LiteralPath $oldCfgBackup)) {
                Copy-Item -LiteralPath $oldCfgBackup -Destination $cfgPath -Force -ErrorAction SilentlyContinue
            } elseif (-not $cfgExisted -and (Test-Path -LiteralPath $cfgPath)) {
                Remove-Item -LiteralPath $cfgPath -Force -ErrorAction SilentlyContinue
            }
            if ($existingTask -and (Test-Path -LiteralPath $oldTaskXmlPath)) {
                Register-ScheduledTask -TaskName $TaskName -Xml (Get-Content -Raw -LiteralPath $oldTaskXmlPath) -Force | Out-Null
            } elseif (-not $existingTask) {
                $t = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
                if ($t) { Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue }
            }
            if (-not $dirExisted -and (Test-Path -LiteralPath $HelperDir)) {
                Remove-Item -LiteralPath $backupDir -Recurse -Force -ErrorAction SilentlyContinue
                if ((Get-ChildItem -LiteralPath $HelperDir -Force).Count -eq 0) {
                    Remove-Item -LiteralPath $HelperDir -Force -ErrorAction SilentlyContinue
                }
            }
            throw
        }
        finally {
            if ($committed -and (Test-Path -LiteralPath $backupDir)) {
                Remove-Item -LiteralPath $backupDir -Recurse -Force -ErrorAction SilentlyContinue
            }
        }

        if ($Mode -eq 'Approve') {
            try { Start-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue } catch {}
        }
    }
}
