# Starts isolated game instances on this PC. Nothing is written to the Steam install or to the real saves.
#   .\tools\testenv.ps1                 you play the host, a bot plays the second user
#   .\tools\testenv.ps1 -HostAuto       nobody at the keyboard: both sides are automatic
#   .\tools\testenv.ps1 -House same     the bot lives in the host's household
#   .\tools\testenv.ps1 -HostAuto -Test family   only the bot's "create a family and buy a house" test
#   .\tools\testenv.ps1 -Stop           closes the instances this script started
param([switch]$HostAuto, [switch]$Stop, [ValidateSet('other','same')][string]$House = 'other', [string]$Test = '', [string[]]$Roles = @('host','client'), [int]$Width = 960, [int]$Height = 540,
      [string]$Game = 'C:\Program Files (x86)\Steam\steamapps\common\Paralives')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
foreach ($f in Get-ChildItem "$root\testenv\*\pid.txt" -ErrorAction SilentlyContinue) {
    Get-Process -Id (Get-Content $f) -ErrorAction SilentlyContinue | Where-Object ProcessName -eq 'Paralives' | Stop-Process -Force
    Remove-Item $f
}
if ($Stop) { return }
Start-Sleep 1
dotnet build "$root\src\ParalivesOnline.csproj" -c Release -v q --nologo -p:Beta=true "-p:GameDir=$Game"
if ($LASTEXITCODE) { throw 'build failed' }
foreach ($r in $Roles) {
    $p = "$root\testenv\$r"
    New-Item -ItemType Directory -Force "$p\BepInEx\plugins", "$p\data" | Out-Null
    # results of the previous run must never pass for this one
    "$p\BepInEx\LogOutput.log", "$p\player.log", "$p\data\dump.csv", "$p\data\state.csv" | Where-Object { Test-Path $_ } | Remove-Item -Force
    Copy-Item "$Game\BepInEx\core" "$p\BepInEx" -Recurse -Force
    Copy-Item "$root\src\bin\Release\netstandard2.1\ParalivesOnline.dll" "$p\BepInEx\plugins" -Force
    $env:PMP_DATA = "$p\data" -replace '\\', '/'
    $env:PMP_AUTO = if ($r -eq 'client') { 'bot' } elseif ($HostAuto) { 'host' } else { '' }
    $env:PMP_HOUSE = $House; $env:PMP_TEST = $Test
    $env:SteamAppId = '1118520'; $env:SteamGameId = '1118520'
    $a = "--doorstop-enabled true --doorstop-target-assembly `"$p\BepInEx\core\BepInEx.Preloader.dll`" -screen-fullscreen 0 -screen-width $Width -screen-height $Height -logFile `"$p\player.log`""
    $proc = Start-Process "$Game\Paralives.exe" $a -WorkingDirectory $Game -PassThru
    $proc.Id | Set-Content "$p\pid.txt"
    "$r pid=$($proc.Id)"
}
