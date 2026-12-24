# Builds dist\ParalivesOnline-<version>.zip, laid out to be extracted over the game folder. With -Beta, the build that records sessions.
param([switch]$Beta, [string]$Game = 'C:\Program Files (x86)\Steam\steamapps\common\Paralives')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
dotnet build "$root\src\ParalivesOnline.csproj" -c Release -v q --nologo "-p:Beta=$($Beta.IsPresent.ToString().ToLower())" "-p:GameDir=$Game"
if ($LASTEXITCODE) { throw 'build failed' }
$version = [regex]::Match((Get-Content "$root\src\Plugin.cs" -Raw), 'BepInPlugin\("[^"]+", "[^"]+", "([^"]+)"').Groups[1].Value + $(if ($Beta) { '-beta' })
$stage = Join-Path ([IO.Path]::GetTempPath()) "ParalivesOnline-$version"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force "$stage\BepInEx\plugins\ParalivesOnline", "$root\dist" | Out-Null
Copy-Item "$root\src\bin\Release\netstandard2.1\ParalivesOnline.dll", "$root\docs\INSTALL.txt" "$stage\BepInEx\plugins\ParalivesOnline"
if ($Beta) { Copy-Item "$root\docs\BETA.txt" "$stage\BepInEx\plugins\ParalivesOnline" }
Compress-Archive "$stage\*" "$root\dist\ParalivesOnline-$version.zip" -Force
Remove-Item $stage -Recurse -Force
Get-Item "$root\dist\ParalivesOnline-$version.zip"
