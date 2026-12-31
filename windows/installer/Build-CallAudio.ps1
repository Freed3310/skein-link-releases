param([string]$Version = '0.2.0')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$project = Join-Path $root 'src\SkeinLink.CallAudio'
$stage = Join-Path $root 'dist\call-audio'
$package = Join-Path $root 'dist\SkeinLink.CallAudio.msix'
$makeAppx = Join-Path $HOME '.nuget\packages\microsoft.windows.sdk.buildtools\10.0.26100.1742\bin\10.0.26100.0\x64\makeappx.exe'
if (!(Test-Path $makeAppx)) { throw "Restore SkeinLink.App first. Missing $makeAppx" }
& dotnet publish $project -c Release -r win-x64 --self-contained true -p:DebugType=None "-p:PathMap=$root=/_/windows" -o $stage
if ($LASTEXITCODE) { throw 'Call audio publish failed' }
Copy-Item "$root\src\SkeinLink.App\Assets\AppIcon.png" $stage -Force
[xml]$manifest = Get-Content "$project\AppxManifest.xml" -Raw
$manifest.Package.Identity.Version = "$Version.0"
$legal = New-Item -ItemType Directory -Force "$stage\Licenses"
Copy-Item "$root\..\LICENSE","$root\..\NOTICE","$root\..\EXCEPTION.txt","$root\..\licenses\common\*.txt","$root\..\licenses\windows\*.txt" $legal.FullName
$manifest.Save("$stage\AppxManifest.xml")
& $makeAppx pack /d $stage /p $package /o | Select-Object -Last 3
if ($LASTEXITCODE) { throw 'Call audio packaging failed' }
