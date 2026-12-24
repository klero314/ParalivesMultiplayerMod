# Installs and uninstalls the newest dist\*-Setup.exe in made-up game folders. The real game is not touched.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$setup = (Get-ChildItem "$root\dist\*-Setup.exe" | Sort-Object LastWriteTime | Select-Object -Last 1).FullName
$t = Join-Path ([IO.Path]::GetTempPath()) 'ParalivesOnline installer test'
if (Test-Path $t) { Remove-Item $t -Recurse -Force }
$script:failed = 0
function Test-That($name, [bool]$ok) { "$(if ($ok) { 'PASS' } else { $script:failed++; 'FAIL' })  $name" }
function New-Game($dir) { New-Item -ItemType Directory -Force $dir | Out-Null; Set-Content "$dir\Paralives.exe" 'x'; $dir }
function Invoke-Setup([string[]]$more = @()) { (Start-Process $setup (@('/CURRENTUSER', '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/STEAM=`"$t\Steam`"") + $more) -Wait -PassThru).ExitCode }
function Invoke-Uninstall($g) {
    Start-Process "$g\BepInEx\plugins\ParalivesOnline\unins000.exe" '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -Wait
    for ($i = 0; $i -lt 20 -and (Test-Path "$g\BepInEx\plugins\ParalivesOnline"); $i++) { Start-Sleep -Milliseconds 250 }   # it deletes itself from a copy
}
$mod = 'BepInEx\plugins\ParalivesOnline\ParalivesOnline.dll'
$core = 'BepInEx\core\BepInEx.dll'

$lib = New-Game "$t\Segunda biblioteca ñ\steamapps\common\Paralives"
New-Item -ItemType Directory "$t\Steam\steamapps" | Out-Null
$vdf = "`"libraryfolders`"`n{`n`t`"0`"`n`t{`n`t`t`"path`"`t`t`"C:\\nothing here`"`n`t}`n`t`"1`"`n`t{`n`t`t`"path`"`t`t`"$("$t\Segunda biblioteca ñ".Replace('\', '\\'))`"`n`t}`n}`n"
[IO.File]::WriteAllText("$t\Steam\steamapps\libraryfolders.vdf", $vdf)
$code = Invoke-Setup
Test-That 'finds the game in a second Steam library' ($code -eq 0 -and (Test-Path "$lib\$mod"))
Test-That 'brings BepInEx' ((Test-Path "$lib\$core") -and (Test-Path "$lib\winhttp.dll") -and (Test-Path "$lib\doorstop_config.ini"))
$good = (Get-FileHash "$lib\$mod").Hash
Set-Content "$lib\$mod" 'an older version'; Set-Content "$lib\BepInEx\plugins\ParalivesOnline.dll" 'copied by hand'
$code = Invoke-Setup
Test-That 'replaces an earlier version' ($code -eq 0 -and (Get-FileHash "$lib\$mod").Hash -eq $good -and -not (Test-Path "$lib\BepInEx\plugins\ParalivesOnline.dll"))
Invoke-Uninstall $lib
Test-That 'uninstalling leaves the folder as it was' (((Get-ChildItem $lib -Recurse -Force).Name -join ',') -eq 'Paralives.exe')

$g = New-Game "$t\others\Paralives"
$null = Invoke-Setup "/DIR=`"$t\others`""
Test-That 'accepts the folder above' (Test-Path "$g\$mod")
Set-Content "$g\BepInEx\plugins\Other.dll" 'x'
Invoke-Uninstall $g
Test-That 'uninstalling keeps BepInEx for another mod' (-not (Test-Path "$g\$mod") -and (Test-Path "$g\$core") -and (Test-Path "$g\winhttp.dll") -and (Test-Path "$g\BepInEx\plugins\Other.dll"))

(Get-Content "$g\doorstop_config.ini") -replace '^enabled = true', 'enabled = false' | Set-Content "$g\doorstop_config.ini"
Set-Content "$g\BepInEx\core\BepInEx.xml" 'mine'
$null = Invoke-Setup "/DIR=`"$g`""
Test-That 'keeps an up-to-date BepInEx and switches it on' ((Get-Content "$g\BepInEx\core\BepInEx.xml") -eq 'mine' -and (Select-String -Quiet '^enabled\s*=\s*true' "$g\doorstop_config.ini"))
Remove-Item "$g\BepInEx\plugins\Other.dll"
Invoke-Uninstall $g
Test-That 'uninstalling keeps a BepInEx it did not bring' (Test-Path "$g\$core")

New-Item -ItemType Directory "$t\empty" | Out-Null
$code = Invoke-Setup "/DIR=`"$t\empty`""
Test-That 'refuses a folder without the game' ($code -ne 0 -and -not (Get-ChildItem "$t\empty"))

$six = New-Game "$t\six"; New-Item -ItemType Directory "$six\BepInEx\core" | Out-Null; Set-Content "$six\BepInEx\core\BepInEx.Core.dll" 'x'
$code = Invoke-Setup "/DIR=`"$six`""
Test-That 'refuses BepInEx 6' ($code -ne 0 -and -not (Test-Path "$six\$mod"))

$open = New-Game "$t\open"; Copy-Item "$env:SystemRoot\System32\PING.EXE" "$open\Paralives.exe" -Force
$p = Start-Process "$open\Paralives.exe" '-n 60 127.0.0.1' -WindowStyle Hidden -PassThru
$code = Invoke-Setup "/DIR=`"$open`""
Stop-Process -Id $p.Id -Force
Test-That 'refuses while the game is open' ($code -ne 0 -and -not (Test-Path "$open\$mod"))

Start-Sleep 1
Remove-Item $t -Recurse -Force
Test-That 'nothing left in the list of installed programs' (-not (Test-Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{6E0B7B0C-0A57-4C9B-9B4E-5B0E7C2C4D11}_is1'))
if ($script:failed) { throw "$script:failed failed" }
