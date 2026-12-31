param([Parameter(Mandatory=$true)][string]$Output)
$ErrorActionPreference='Stop'
$vs=& "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if(!$vs){throw 'Visual Studio C++ x64 tools not found'}
$dir=Join-Path $env:TEMP ('SkeinBuild-'+[guid]::NewGuid())
New-Item $dir -ItemType Directory | Out-Null
try {
    Push-Location $dir
    try {
        cmd.exe /d /c ('call "'+$vs+'\VC\Auxiliary\Build\vcvars64.bat" >nul && cl /nologo /utf-8 /W4 /WX /EHsc /std:c++17 /MD /O2 /guard:cf /LD "'+$PSScriptRoot+'\Provider.cpp" /link /DEF:"'+$PSScriptRoot+'\Provider.def" /DYNAMICBASE /NXCOMPAT /OUT:SkeinLink.Unlock.dll')
        if($LASTEXITCODE){throw 'Unlock module build failed'}
    } finally { Pop-Location }
    New-Item $Output -ItemType Directory -Force | Out-Null
    Copy-Item "$dir\SkeinLink.Unlock.dll" $Output -Force
} finally { Remove-Item -LiteralPath $dir -Force -Recurse }
