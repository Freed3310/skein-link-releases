param(
    [ValidateSet('Install', 'Uninstall', 'Status')]
    [string]$Action = 'Status',
    [string]$AppPath = ''
)

$ErrorActionPreference = 'Stop'
$TcpRuleName = 'SkeinLink-App-TCP-In'
$MdnsRuleName = 'SkeinLink-mDNS-UDP-In'
$RuleGroup = 'Skein Link'
$TcpPorts = @('57996', '57997', '57998', '58002', '58003')

switch ($Action) {
    'Install' {
        if ([string]::IsNullOrWhiteSpace($AppPath)) {
            throw 'AppPath is required for Firewall Install.'
        }
        $fullAppPath = [System.IO.Path]::GetFullPath($AppPath)
        if (-not [string]::Equals([System.IO.Path]::GetFileName($fullAppPath), 'SkeinLink.App.exe', [StringComparison]::OrdinalIgnoreCase)) {
            throw "AppPath must point to SkeinLink.App.exe: $fullAppPath"
        }

        Get-NetFirewallRule -Name $TcpRuleName -ErrorAction SilentlyContinue | Remove-NetFirewallRule
        Get-NetFirewallRule -Name $MdnsRuleName -ErrorAction SilentlyContinue | Remove-NetFirewallRule

        New-NetFirewallRule `
            -Name $TcpRuleName `
            -DisplayName 'Skein Link (LAN, Files, Mirror, Microphone, Pairing)' `
            -Group $RuleGroup `
            -Direction Inbound `
            -Action Allow `
            -Enabled True `
            -Protocol TCP `
            -LocalPort $TcpPorts `
            -Program $fullAppPath `
            -Profile @('Private', 'Public') `
            -RemoteAddress LocalSubnet | Out-Null

        New-NetFirewallRule `
            -Name $MdnsRuleName `
            -DisplayName 'Skein Link (mDNS Discovery)' `
            -Group $RuleGroup `
            -Direction Inbound `
            -Action Allow `
            -Enabled True `
            -Protocol UDP `
            -LocalPort '5353' `
            -Program '%SystemRoot%\system32\svchost.exe' `
            -Service dnscache `
            -Profile @('Private', 'Public') `
            -RemoteAddress LocalSubnet | Out-Null
    }

    'Uninstall' {
        Get-NetFirewallRule -Name $TcpRuleName -ErrorAction SilentlyContinue | Remove-NetFirewallRule
        Get-NetFirewallRule -Name $MdnsRuleName -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    }

    'Status' {
        $rules = foreach ($name in @($TcpRuleName, $MdnsRuleName)) {
            $r = Get-NetFirewallRule -Name $name -ErrorAction SilentlyContinue
            if ($r) {
                $pf = $r | Get-NetFirewallPortFilter
                $af = $r | Get-NetFirewallApplicationFilter
                $sf = $r | Get-NetFirewallServiceFilter
                $addr = $r | Get-NetFirewallAddressFilter
                [PSCustomObject]@{
                    Name          = $r.Name
                    DisplayName   = $r.DisplayName
                    Group         = $r.Group
                    Enabled       = [string]$r.Enabled
                    Direction     = [string]$r.Direction
                    Action        = [string]$r.Action
                    Profile       = [string]$r.Profile
                    Protocol      = [string]$pf.Protocol
                    LocalPort     = ($pf.LocalPort -join ',')
                    Program       = $af.Program
                    Service       = $sf.Service
                    RemoteAddress = ($addr.RemoteAddress -join ',')
                }
            }
        }
        @($rules) | ConvertTo-Json -Depth 3
    }
}
