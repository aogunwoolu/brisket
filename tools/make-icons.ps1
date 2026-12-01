# Draws Brisket's icons (three fanned slices, which also read as a stack of clipboard cards)
# and writes them to src/Brisket/Assets as .ico files. Run: pwsh tools/make-icons.ps1

Add-Type -AssemblyName System.Drawing
$out = Join-Path $PSScriptRoot '..\src\Brisket\Assets'
New-Item -ItemType Directory -Force $out, (Join-Path $PSScriptRoot '..\docs') | Out-Null

function New-RoundRect([double]$x, [double]$y, [double]$w, [double]$h, [double]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = [float]($r * 2)
    $p.AddArc([float]$x, [float]$y, $d, $d, 180, 90)
    $p.AddArc([float]($x + $w - $d), [float]$y, $d, $d, 270, 90)
    $p.AddArc([float]($x + $w - $d), [float]($y + $h - $d), $d, $d, 0, 90)
    $p.AddArc([float]$x, [float]($y + $h - $d), $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

# Draws the glyph into $g inside the square ($x, $y, $s).
function Draw-Slices {
    param($g, [double]$x, [double]$y, [double]$s, [System.Drawing.Color]$Color, [bool]$Dim)
    if ($Dim) { $Color = [System.Drawing.Color]::FromArgb(115, $Color.R, $Color.G, $Color.B) }
    $brush = New-Object System.Drawing.SolidBrush $Color
    $clear = [System.Drawing.Color]::FromArgb(0, 0, 0, 0)

    $w = $s * 0.66; $h = $s * 0.27; $r = [Math]::Max(1.0, $s * 0.07)
    $gap = [Math]::Max(1.0, $s * 0.05)
    $fat = [Math]::Max(0.7, $s * 0.022)

    # Back slice first; each one in front cuts a thin gap around itself so they read as separate slices.
    for ($i = 0; $i -lt 3; $i++) {
        $sx = $x + $s * (0.1 + 0.07 * $i)
        $sy = $y + $s * (0.14 + 0.19 * $i)
        $state = $g.Save()
        $g.TranslateTransform([float]($sx + $w / 2), [float]($sy + $h / 2))
        $g.RotateTransform(-10)
        $path = New-RoundRect (-$w / 2) (-$h / 2) $w $h $r

        $old = $g.CompositingMode
        $g.CompositingMode = 'SourceCopy'
        $g.DrawPath((New-Object System.Drawing.Pen $clear, ([float]($gap * 2))), $path)
        $g.CompositingMode = $old
        $g.FillPath($brush, $path)

        # The fat cap: a thin cut just under the top edge of each slice.
        $g.CompositingMode = 'SourceCopy'
        $line = New-Object System.Drawing.Pen $clear, ([float]$fat)
        $g.DrawLine($line, [float](-$w / 2 + $r), [float](-$h / 2 + $h * 0.26), [float]($w / 2 - $r), [float](-$h / 2 + $h * 0.26))
        $g.CompositingMode = $old
        $g.Restore($state)
    }
}

function New-Canvas([int]$Size) {
    $bmp = New-Object System.Drawing.Bitmap $Size, $Size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    return $bmp, $g
}

function New-TrayBitmap([int]$Size, [System.Drawing.Color]$Color, [bool]$Dim) {
    $bmp, $g = New-Canvas $Size
    Draw-Slices $g 0 0 $Size $Color $Dim
    $g.Dispose(); return $bmp
}

function New-AppBitmap([int]$Size) {
    $bmp, $g = New-Canvas $Size
    $s = [double]$Size
    $inset = [Math]::Max(0.5, $s * 0.03)
    $tile = New-RoundRect $inset $inset ($s - 2 * $inset) ($s - 2 * $inset) ($s * 0.115)
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 14, 14, 14))), $tile)
    $g.DrawPath((New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 58, 58, 58)), ([float][Math]::Max(1, $s / 128))), $tile)
    $glyph, $gg = New-Canvas $Size
    Draw-Slices $gg ($s * 0.15) ($s * 0.15) ($s * 0.7) ([System.Drawing.Color]::FromArgb(255, 245, 245, 245)) $false
    $gg.Dispose()
    $g.DrawImage($glyph, 0, 0)
    $g.Dispose(); return $bmp
}

function Write-Ico([string]$Path, [System.Drawing.Bitmap[]]$Images) {
    $pngs = foreach ($img in $Images) { $ms = New-Object System.IO.MemoryStream; $img.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); , $ms.ToArray() }
    $w = New-Object System.IO.BinaryWriter ([System.IO.File]::Create($Path))
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$Images.Count)
    $offset = 6 + 16 * $Images.Count
    for ($i = 0; $i -lt $Images.Count; $i++) {
        $dim = $Images[$i].Width; $b = if ($dim -ge 256) { 0 } else { $dim }
        $w.Write([byte]$b); $w.Write([byte]$b); $w.Write([byte]0); $w.Write([byte]0)
        $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset)
        $offset += $pngs[$i].Length
    }
    foreach ($p in $pngs) { $w.Write([byte[]]$p) }
    $w.Close()
}

$white = [System.Drawing.Color]::FromArgb(255, 255, 255, 255)
$black = [System.Drawing.Color]::FromArgb(255, 18, 18, 18)
foreach ($v in @(@{ Name = 'white'; Color = $white }, @{ Name = 'black'; Color = $black })) {
    foreach ($state in 'on', 'off') {
        Write-Ico (Join-Path $out "tray-$($v.Name)-$state.ico") (16, 20, 24, 32, 40, 48 | % { New-TrayBitmap $_ $v.Color ($state -eq 'off') })
    }
}
Write-Ico (Join-Path $out 'brisket.ico') (16, 24, 32, 48, 64, 128, 256 | % { New-AppBitmap $_ })
(New-AppBitmap 256).Save((Join-Path $PSScriptRoot '..\docs\icon.png'))

$sheet = New-Object System.Drawing.Bitmap 360, 120
$sg = [System.Drawing.Graphics]::FromImage($sheet)
$sg.Clear([System.Drawing.Color]::FromArgb(255, 32, 32, 32))
$sg.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 238, 238, 238))), 180, 0, 180, 120)
$px = 10
foreach ($sz in 16, 24, 32) {
    $sg.DrawImage((New-TrayBitmap $sz $white $false), $px, 10); $sg.DrawImage((New-TrayBitmap $sz $white $true), $px, 60)
    $sg.DrawImage((New-TrayBitmap $sz $black $false), $px + 180, 10); $sg.DrawImage((New-TrayBitmap $sz $black $true), $px + 180, 60)
    $px += $sz + 14
}
$sg.DrawImage((New-AppBitmap 48), 120, 60)
$sheet.Save((Join-Path $env:TEMP 'brisket-icon-sheet.png'))
"done"
