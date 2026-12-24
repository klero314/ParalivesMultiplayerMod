# Makes the installer's icon and pictures from the Paralives art that Steam keeps on this PC. Run it only to change them.
# That art belongs to the makers of Paralives: the badge and "FAN MOD" keep this from passing for the official game.
param([string]$Steam = 'C:\Program Files (x86)\Steam')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type 'using System;using System.Runtime.InteropServices;public class Icons{[DllImport("user32.dll",CharSet=CharSet.Unicode)]public static extern uint PrivateExtractIcons(string f,int i,int w,int h,IntPtr[] a,uint[] d,uint n,uint fl);}'
$handles = New-Object IntPtr[] 1
[void][Icons]::PrivateExtractIcons("$Steam\steamapps\common\Paralives\Paralives.exe", 0, 256, 256, $handles, (New-Object 'uint32[]' 1), 1, 0)
$dog = [Drawing.Icon]::FromHandle($handles[0]).ToBitmap()
$hero = [Drawing.Image]::FromFile((Get-ChildItem "$Steam\appcache\librarycache\1118520\*\library_hero.jpg" | Select-Object -First 1).FullName)
$navy = [Drawing.Color]::FromArgb(255, 18, 52, 86)

function New-Canvas([int]$w, [int]$h) {
    $script:b = New-Object Drawing.Bitmap $w, $h; $script:g = [Drawing.Graphics]::FromImage($b)
    $g.SmoothingMode = 'AntiAlias'; $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'; $g.TextRenderingHint = 'AntiAliasGridFit'
}
# The game's dog with a "two players" badge
function New-Tile([int]$s) {
    New-Canvas $s $s
    $d = $s * .36; $e = $s - $d; $p = New-Object Drawing.Drawing2D.GraphicsPath
    $p.AddArc(0, 0, $d, $d, 180, 90); $p.AddArc($e, 0, $d, $d, 270, 90); $p.AddArc($e, $e, $d, $d, 0, 90); $p.AddArc(0, $e, $d, $d, 90, 90); $p.CloseFigure()
    $scaled = New-Object Drawing.Bitmap $s, $s; $k = [Drawing.Graphics]::FromImage($scaled); $k.InterpolationMode = 'HighQualityBicubic'; $k.PixelOffsetMode = 'HighQuality'
    $k.DrawImage($dog, 0, 0, $s, $s); $k.Dispose()
    $g.FillPath((New-Object Drawing.TextureBrush $scaled), $p)
    $u = $s / 100; $r = 24; $c = 74; $cx = 26
    $g.FillEllipse([Drawing.Brushes]::White, ($cx - $r) * $u, ($c - $r) * $u, 2 * $r * $u, 2 * $r * $u)
    $g.FillEllipse((New-Object Drawing.SolidBrush $navy), ($cx - $r + 3) * $u, ($c - $r + 3) * $u, (2 * $r - 6) * $u, (2 * $r - 6) * $u)
    foreach ($f in @(@(-8, 255, 209, 102), @(8, 255, 138, 117))) {
        $q = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, $f[1], $f[2], $f[3])); $x = $cx + $f[0]
        $g.FillEllipse($q, ($x - 5.5) * $u, ($c - 13) * $u, 11 * $u, 11 * $u)
        $g.FillPie($q, ($x - 7.5) * $u, $c * $u, 15 * $u, 22 * $u, 180, 180)
    }
    $g.Dispose(); $b
}

New-Canvas 480 918
$g.Clear($navy)
$g.DrawImage($hero, (New-Object Drawing.Rectangle 0, 0, 480, 620), (New-Object Drawing.Rectangle 192, 0, 480, 620), 'Pixel')
$fade = New-Object Drawing.Rectangle 0, 439, 480, 182
$g.FillRectangle((New-Object Drawing.Drawing2D.LinearGradientBrush $fade, ([Drawing.Color]::FromArgb(0, $navy)), $navy, 90), 0, 440, 480, 180)
$mid = New-Object Drawing.StringFormat; $mid.Alignment = 'Center'
function Add-Text($text, $font, [int]$px, $style, $brush, [int]$y) { $g.DrawString($text, (New-Object Drawing.Font $font, $px, $style, 'Pixel'), $brush, (New-Object Drawing.RectangleF 0, $y, 480, ($px * 2)), $mid) }
Add-Text 'Paralives' 'Segoe UI' 84 'Bold' ([Drawing.Brushes]::White) 612
Add-Text 'ONLINE' 'Segoe UI' 62 'Bold' (New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 255, 209, 102))) 706
Add-Text ('FAN MOD  ' + [char]0xB7 + '  2-4') 'Segoe UI Semibold' 30 'Regular' (New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 176, 216, 236))) 806
$b.Save("$PSScriptRoot\side.png", 'Png'); $g.Dispose()
(New-Tile 160).Save("$PSScriptRoot\small.png", 'Png')
$sizes = 16, 24, 32, 48, 256
$pngs = foreach ($s in $sizes) { $m = New-Object IO.MemoryStream; (New-Tile $s).Save($m, 'Png'); , $m.ToArray() }
$o = New-Object IO.BinaryWriter ([IO.File]::Create("$PSScriptRoot\icon.ico"))
$o.Write([uint16]0); $o.Write([uint16]1); $o.Write([uint16]$sizes.Count); $at = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $o.Write([byte]($sizes[$i] % 256)); $o.Write([byte]($sizes[$i] % 256)); $o.Write([uint16]0); $o.Write([uint16]1); $o.Write([uint16]32)
    $o.Write([uint32]$pngs[$i].Length); $o.Write([uint32]$at); $at += $pngs[$i].Length
}
$pngs | ForEach-Object { $o.Write([byte[]]$_) }; $o.Close()
