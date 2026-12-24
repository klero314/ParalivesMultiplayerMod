# Draws the installer's own icon and pictures (original artwork: nothing from the game). Run it only to change them.
Add-Type -AssemblyName System.Drawing
function New-Art([int]$w, [int]$h, [bool]$tile) {
    $b = New-Object Drawing.Bitmap $w, $h; $g = [Drawing.Graphics]::FromImage($b)
    $g.SmoothingMode = 'AntiAlias'
    $r = New-Object Drawing.Rectangle 0, 0, $w, $h
    $sky = New-Object Drawing.Drawing2D.LinearGradientBrush $r, ([Drawing.Color]::FromArgb(255, 38, 166, 154)), ([Drawing.Color]::FromArgb(255, 30, 74, 122)), 60
    if ($tile) {
        $d = [int]($w * .4); $p = New-Object Drawing.Drawing2D.GraphicsPath
        $p.AddArc(0, 0, $d, $d, 180, 90); $p.AddArc($w - $d - 1, 0, $d, $d, 270, 90); $p.AddArc($w - $d - 1, $h - $d - 1, $d, $d, 0, 90); $p.AddArc(0, $h - $d - 1, $d, $d, 90, 90); $p.CloseFigure()
        $g.FillPath($sky, $p)
    } else { $g.FillRectangle($sky, $r) }
    $u = $w / 100; $y = if ($tile) { 0 } else { $h * .36 }
    $roof = New-Object Drawing.Pen ([Drawing.Color]::White), (7 * $u); $roof.LineJoin = 'Round'; $roof.StartCap = 'Round'; $roof.EndCap = 'Round'
    $g.DrawLines($roof, [Drawing.PointF[]]@((New-Object Drawing.PointF (16 * $u), ($y + 42 * $u)), (New-Object Drawing.PointF (50 * $u), ($y + 16 * $u)), (New-Object Drawing.PointF (84 * $u), ($y + 42 * $u))))
    foreach ($f in @(@(35, 255, 209, 102), @(65, 255, 138, 117))) {
        $c = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, $f[1], $f[2], $f[3]))
        $g.FillEllipse($c, ($f[0] - 9) * $u, $y + 41 * $u, 18 * $u, 18 * $u)
        $g.FillPie($c, ($f[0] - 14) * $u, $y + 62 * $u, 28 * $u, 40 * $u, 180, 180)
    }
    $g.Dispose(); $b
}
(New-Art 480 918 $false).Save("$PSScriptRoot\side.png", 'Png')
(New-Art 160 160 $true).Save("$PSScriptRoot\small.png", 'Png')
$sizes = 16, 24, 32, 48, 256
$pngs = foreach ($s in $sizes) { $m = New-Object IO.MemoryStream; (New-Art $s $s $true).Save($m, 'Png'); , $m.ToArray() }
$o = New-Object IO.BinaryWriter ([IO.File]::Create("$PSScriptRoot\icon.ico"))
$o.Write([uint16]0); $o.Write([uint16]1); $o.Write([uint16]$sizes.Count); $at = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $o.Write([byte]($sizes[$i] % 256)); $o.Write([byte]($sizes[$i] % 256)); $o.Write([uint16]0); $o.Write([uint16]1); $o.Write([uint16]32)
    $o.Write([uint32]$pngs[$i].Length); $o.Write([uint32]$at); $at += $pngs[$i].Length
}
$pngs | ForEach-Object { $o.Write([byte[]]$_) }; $o.Close()
