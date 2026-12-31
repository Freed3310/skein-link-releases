param(
    [string]$UserSid = '',
    [string]$UserHive = $UserSid,
    [string]$ClassesHive = "$($UserSid)_Classes",
    [switch]$WhatIf
)

$ErrorActionPreference = 'Stop'

$syncRootBase = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager'
if (-not (Test-Path -LiteralPath $syncRootBase)) {
    exit 0
}

$pattern = if ([string]::IsNullOrWhiteSpace($UserSid)) {
    '^SkeinLink!S-1-5-[0-9-]+!SkeinLink$'
} else {
    '^SkeinLink!' + [Regex]::Escape($UserSid) + '!SkeinLink$'
}

$matches = Get-ChildItem -LiteralPath $syncRootBase -ErrorAction SilentlyContinue |
    Where-Object { $_.PSChildName -match $pattern }

foreach ($entry in $matches) {
    $props = Get-ItemProperty -LiteralPath $entry.PSPath -ErrorAction SilentlyContinue
    $nsClsid = $props.NamespaceCLSID

    try {
        [void][Windows.Storage.Provider.StorageProviderSyncRootManager, Windows.Storage.Provider, ContentType = WindowsRuntime]
        if (-not $WhatIf) {
            [Windows.Storage.Provider.StorageProviderSyncRootManager]::Unregister($entry.PSChildName)
        }
    } catch {
    }

    if (Test-Path -LiteralPath $entry.PSPath) {
        if ($WhatIf) {
            Write-Host "WhatIf: Remove SyncRootManager key $($entry.PSChildName)"
        } else {
            Remove-Item -LiteralPath $entry.PSPath -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    if (-not [string]::IsNullOrWhiteSpace($nsClsid) -and $nsClsid -match '^\{[0-9A-Fa-f-]{36}\}$') {
        $sidFromName = ($entry.PSChildName -split '!')[1]
        if ($sidFromName -match '^S-1-(5-21|12-1)(-\d+){4}$') {
            if (!$UserSid) { $UserHive = $sidFromName; $ClassesHive = "${sidFromName}_Classes" }
            $nsPath = "Registry::HKEY_USERS\$UserHive\Software\Microsoft\Windows\CurrentVersion\Explorer\Desktop\NameSpace\$nsClsid"
            if (Test-Path -LiteralPath $nsPath) {
                if ($WhatIf) {
                    Write-Host "WhatIf: Remove NameSpace $nsPath"
                } else {
                    Remove-Item -LiteralPath $nsPath -Recurse -Force -ErrorAction SilentlyContinue
                }
            }
            $clsidPath = "Registry::HKEY_USERS\$ClassesHive\CLSID\$nsClsid"
            if (Test-Path -LiteralPath $clsidPath) {
                $clsidProps = Get-ItemProperty -LiteralPath $clsidPath -ErrorAction SilentlyContinue
                if ($clsidProps.'System.IsPinnedToNameSpaceTree' -ne $null -or (Test-Path -LiteralPath "$clsidPath\Instance")) {
                    if ($WhatIf) {
                        Write-Host "WhatIf: Remove user CLSID $clsidPath"
                    } else {
                        Remove-Item -LiteralPath $clsidPath -Recurse -Force -ErrorAction SilentlyContinue
                    }
                }
            }
        }
    }
}
