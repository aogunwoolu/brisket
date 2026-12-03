# Draws Brisket's icons (three fanned slices, which also read as a stack of clipboard cards)
# and writes them to src/Brisket/Assets as .ico files. Run: pwsh tools/make-icons.ps1
# The tray and the app icon at 32px and under use a simpler stack; see "Small glyphs" below.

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

# --- Small glyphs ---------------------------------------------------------------------------------
# The full-size artwork turns to mush below ~32px: hairline cuts blur away and fine detail merges.
# The tray (and the app icon at 32px and under) uses a simpler glyph instead. Each one is a test of a
# point against the shape in pixel units, so cuts stay a whole pixel wide at every size; coverage is
# sampled 6x6 per pixel, so outer edges are still anti-aliased.

function Get-Coverage([int]$n, [scriptblock]$Inside) {
    $a = New-Object 'double[,]' $n, $n
    $ss = 6
    for ($y = 0; $y -lt $n; $y++) { for ($x = 0; $x -lt $n; $x++) {
        $hit = 0
        for ($j = 0; $j -lt $ss; $j++) { for ($i = 0; $i -lt $ss; $i++) {
            if (& $Inside ($x + ($i + 0.5) / $ss) ($y + ($j + 0.5) / $ss) $n) { $hit++ } } }
        $a[$x, $y] = $hit / ($ss * $ss)
    } }
    , $a
}

function Test-InRoundRect($px, $py, $x, $y, $w, $h, $r) {
    if ($px -lt $x -or $py -lt $y -or $px -gt $x + $w -or $py -gt $y + $h) { return $false }
    $cx = [Math]::Min([Math]::Max($px, $x + $r), $x + $w - $r)
    $cy = [Math]::Min([Math]::Max($py, $y + $r), $y + $h - $r)
    return (($px - $cx) * ($px - $cx) + ($py - $cy) * ($py - $cy)) -le $r * $r
}

# Paints a coverage map into $bmp at ($ox, $oy) in $Color; $Dim matches the full-size glyph's dimming.
function Add-Coverage($bmp, $cov, [int]$ox, [int]$oy, [System.Drawing.Color]$Color, [bool]$Dim) {
    $n = $cov.GetLength(0)
    $alpha = if ($Dim) { 115 } else { $Color.A }
    for ($y = 0; $y -lt $n; $y++) { for ($x = 0; $x -lt $n; $x++) {
        $a = [int][Math]::Round($alpha * $cov[$x, $y]); if ($a -le 0) { continue }
        $under = $bmp.GetPixel($ox + $x, $oy + $y)
        if ($under.A -eq 0) { $bmp.SetPixel($ox + $x, $oy + $y, [System.Drawing.Color]::FromArgb($a, $Color.R, $Color.G, $Color.B)); continue }
        # Over an opaque tile: blend.
        $f = $a / 255.0
        $bmp.SetPixel($ox + $x, $oy + $y, [System.Drawing.Color]::FromArgb($under.A,
            [int]($Color.R * $f + $under.R * (1 - $f)), [int]($Color.G * $f + $under.G * (1 - $f)), [int]($Color.B * $f + $under.B * (1 - $f))))
    } }
}

$script:coverageCache = @{}
function Get-SmallCoverage([int]$n) {
    if (-not $script:coverageCache.ContainsKey($n)) { $script:coverageCache[$n] = Get-Coverage $n ${function:Test-SmallGlyph} }
    , $script:coverageCache[$n]
}

# Small glyph: three upright slices stacked up and to the right, each with a 1px gap around it,
# the front one with its fat cap. Tilted slices with hairline gaps turn to noise at tray size.
function Test-SmallGlyph($x, $y, $n) {
    $step = [Math]::Round($n * 0.14)
    $w = $n - 2 * $step - [Math]::Round($n * 0.12); $h = [Math]::Round($n * 0.52)
    $x0 = [Math]::Round($n * 0.06); $y0 = $n - [Math]::Round($n * 0.08) - $h
    $r = [Math]::Max(1.5, $n * 0.12)
    for ($i = 0; $i -lt 3; $i++) {      # front to back
        $rx = $x0 + $step * $i; $ry = $y0 - $step * $i
        if (Test-InRoundRect $x $y $rx $ry $w $h $r) {
            if ($i -eq 0) {
                $fy = $ry + [Math]::Round($h * 0.28)
                if ($y -ge $fy -and $y -lt $fy + 1 -and $x -gt $rx + 1 -and $x -lt $rx + $w - 1) { return $false }
            }
            return $true
        }
        if (Test-InRoundRect $x $y ($rx - 1) ($ry - 1) ($w + 2) ($h + 2) ($r + 1)) { return $false }
    }
    return $false
}

function New-TrayBitmap([int]$Size, [System.Drawing.Color]$Color, [bool]$Dim) {
    $bmp, $g = New-Canvas $Size
    $g.Dispose()
    Add-Coverage $bmp (Get-SmallCoverage $Size) 0 0 $Color $Dim
    return $bmp
}

function New-AppBitmap([int]$Size) {
    $bmp, $g = New-Canvas $Size
    $s = [double]$Size
    $inset = [Math]::Max(0.5, $s * 0.03)
    $tile = New-RoundRect $inset $inset ($s - 2 * $inset) ($s - 2 * $inset) ($s * 0.115)
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 14, 14, 14))), $tile)
    $g.DrawPath((New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 58, 58, 58)), ([float][Math]::Max(1, $s / 128))), $tile)
    $fg = [System.Drawing.Color]::FromArgb(255, 245, 245, 245)
    if ($Size -le 32) {
        $g.Dispose()
        $n = [int][Math]::Round($s * 0.7); $o = [int][Math]::Floor(($Size - $n) / 2)
        Add-Coverage $bmp (Get-SmallCoverage $n) $o $o $fg $false
        return $bmp
    }
    $glyph, $gg = New-Canvas $Size
    Draw-Slices $gg ($s * 0.15) ($s * 0.15) ($s * 0.7) $fg $false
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
# Logos for the Microsoft Store package (packaging/store/make-msix.ps1 puts them in the package).
$storeAssets = Join-Path $PSScriptRoot '..\packaging\store\Assets'
New-Item -ItemType Directory -Force $storeAssets | Out-Null
$logos = [ordered]@{ 'StoreLogo.png' = 50; 'StoreLogo.scale-200.png' = 100; 'Square150x150Logo.png' = 150; 'Square150x150Logo.scale-200.png' = 300; 'Square44x44Logo.png' = 44; 'Square44x44Logo.scale-200.png' = 88 }
foreach ($t in 16, 24, 32, 48, 256) { $logos["Square44x44Logo.targetsize-$t.png"] = $t; $logos["Square44x44Logo.targetsize-${t}_altform-unplated.png"] = $t }
foreach ($l in $logos.GetEnumerator()) { (New-AppBitmap $l.Value).Save((Join-Path $storeAssets $l.Key)) }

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
