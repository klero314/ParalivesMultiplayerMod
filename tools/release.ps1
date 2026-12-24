# Builds dist\ParalivesOnline-<version>-Setup.exe and the .zip for installing by hand. With -Beta, the build that records sessions.
param([switch]$Beta, [string]$Game = 'C:\Program Files (x86)\Steam\steamapps\common\Paralives')
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path $PSScriptRoot

# Third-party downloads, kept in .cache and accepted only with the expected contents
function Get-Pinned($name, $url, $sha) {
    $dir = "$root\.cache\$name"
    if (Test-Path $dir) { return $dir }
    New-Item -ItemType Directory -Force "$root\.cache" | Out-Null
    $zip = "$root\.cache\$name.zip"
    Invoke-WebRequest $url -OutFile $zip -UseBasicParsing
    if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne $sha) { Remove-Item $zip; throw "$name does not have the expected contents" }
    Expand-Archive $zip "$dir.part"; Rename-Item "$dir.part" $dir; Remove-Item $zip
    $dir
}
$bep = Get-Pinned 'BepInEx-5.4.23.5' 'https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.5/BepInEx_win_x64_5.4.23.5.zip' '82f9878551030f54657792c0740d9d51a09500eeae1fba21106b0c441e6732c4'
$inno = Get-Pinned 'InnoSetup-6.7.3' 'https://api.nuget.org/v3-flatcontainer/tools.innosetup/6.7.3/tools.innosetup.6.7.3.nupkg' 'f780898e402ff80612cc8d9fcb8c6e02932bd1cb4c900ffdaa31f9341cfb49f4'

dotnet build "$root\src\ParalivesOnline.csproj" -c Release -v q --nologo --no-incremental "-p:Beta=$($Beta.IsPresent.ToString().ToLower())" "-p:GameDir=$Game"
if ($LASTEXITCODE) { throw 'build failed' }
$dll = "$root\src\bin\Release\netstandard2.1\ParalivesOnline.dll"
if ([Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($dll)).Contains($env:USERNAME)) { throw 'the DLL contains your Windows user name' }
$number = [regex]::Match((Get-Content "$root\src\Plugin.cs" -Raw), 'Version = "([^"]+)"').Groups[1].Value
$version = $number + $(if ($Beta) { '-beta' })
$stage = Join-Path ([IO.Path]::GetTempPath()) "ParalivesOnline-$version"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
$plugin = "$stage\BepInEx\plugins\ParalivesOnline"
New-Item -ItemType Directory -Force $plugin, "$root\dist" | Out-Null
Copy-Item $dll, "$root\docs\INSTALL.txt" $plugin
if ($Beta) { Copy-Item "$root\docs\BETA.txt" $plugin }
Compress-Archive "$stage\*" "$root\dist\ParalivesOnline-$version.zip" -Force
$defines = @("/DVersion=$version", "/DVersionNumber=$number", "/DStage=$plugin", "/DBepInEx=$bep") + $(if ($Beta) { '/DBeta' })
& "$inno\tools\ISCC.exe" /Q $defines "/O$root\dist" "$root\installer\setup.iss"
if ($LASTEXITCODE) { throw 'installer failed' }
Remove-Item $stage -Recurse -Force
Get-Item "$root\dist\ParalivesOnline-$version*"
