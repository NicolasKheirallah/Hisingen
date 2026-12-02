# Regenerates the tray glyph icons under src/Hisingen.App/Assets/Tray (dark taskbar) and
# Assets/Tray/Light (light taskbar). Run from the Windows folder:
#   pwsh -File scripts/generate-tray-icons.ps1 [-Preview <png path>]
# Each 16, 20, 24 and 32 px frame is drawn from the 16-unit vector at its own size.
param([string]$Preview)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Join-Path $PSScriptRoot '..\src\Hisingen.App\Assets\Tray'
$sizes = 16, 20, 24, 32
$keys = 'normal', 'plugged-in', 'climate-active', 'charging', 'fully-charged', 'remote-operation', 'warning', 'offline'

$themes = @{
    Dark  = @{ Ink = '#FFFFFF'; Amber = '#E8A93A'; Muted = '#A3A3A3'; Warn = '#FF8A65'; WarnMark = '#000000'; Dir = $root }
    Light = @{ Ink = '#000000'; Amber = '#B5770F'; Muted = '#666666'; Warn = '#C2410C'; WarnMark = '#FFFFFF'; Dir = (Join-Path $root 'Light') }
}

function P([double]$x, [double]$y) { [System.Drawing.PointF]::new($x, $y) }

function New-Line($x1, $y1, $x2, $y2) {
    $path = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $path.StartFigure()
    $path.AddLine((P $x1 $y1), (P $x2 $y2))
    $path
}

function New-Poly($points, [bool]$close) {
    $path = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $path.StartFigure()
    $path.AddLines([System.Drawing.PointF[]]$points)
    if ($close) { $path.CloseFigure() }
    $path
}

function New-Circle($cx, $cy, $r) {
    $path = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $path.AddEllipse([single]($cx - $r), [single]($cy - $r), [single](2 * $r), [single](2 * $r))
    $path
}

function Get-CarPaths {
    $body = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $body.StartFigure()
    $body.AddLines([System.Drawing.PointF[]]@((P 1.5 11.5), (P 1.5 9), (P 3.7 5.5), (P 10.3 5.5), (P 13 9), (P 14 9)))
    $body.AddArc([single]13, [single]9, [single]2, [single]2, [single]270, [single]90)
    $body.AddLine((P 15 10), (P 15 11.5))
    @($body, (New-Line 6 11.5 10 11.5), (New-Circle 4.5 11.5 1.5), (New-Circle 11.5 11.5 1.5))
}

function Get-FanPaths {
    $paths = @((New-Circle 8 8 1.5))
    foreach ($angle in 25, 115, 205, 295) {
        $blade = [System.Drawing.Drawing2D.GraphicsPath]::new()
        $blade.AddEllipse([single](8 - 1.7), [single](8 - 4.3 - 2.5), [single]3.4, [single]5)
        $m = [System.Drawing.Drawing2D.Matrix]::new()
        $m.RotateAt([single]$angle, (P 8 8))
        $blade.Transform($m)
        $paths += $blade
    }
    $paths
}

function Get-GlyphPaths([string]$key) {
    switch ($key) {
        'normal' { return Get-CarPaths }
        'offline' { return Get-CarPaths }
        'plugged-in' {
            $cup = [System.Drawing.Drawing2D.GraphicsPath]::new()
            $cup.StartFigure()
            $cup.AddLines([System.Drawing.PointF[]]@((P 4 4.5), (P 12 4.5), (P 12 7.5)))
            $cup.AddArc([single]4, [single]3.5, [single]8, [single]8, [single]0, [single]180)
            $cup.CloseFigure()
            return @((New-Line 6 1.5 6 4.5), (New-Line 10 1.5 10 4.5), $cup, (New-Line 8 11.5 8 14.5))
        }
        'charging' { return @(New-Poly @((P 9.5 1.5), (P 3.5 9.5), (P 7.5 9.5), (P 6.5 14.5), (P 12.5 6.5), (P 8.5 6.5)) $true) }
        'fully-charged' {
            $cell = [System.Drawing.Drawing2D.GraphicsPath]::new()
            $cell.AddRectangle([System.Drawing.RectangleF]::new(1.5, 4.5, 11, 7))
            return @($cell, (New-Line 14.5 6.5 14.5 9.5), (New-Poly @((P 4.5 8), (P 6.5 10), (P 10 6.5)) $false))
        }
        'climate-active' { return Get-FanPaths }
        'remote-operation' {
            $ring = [System.Drawing.Drawing2D.GraphicsPath]::new()
            $ring.StartFigure()
            $ring.AddArc([single]2.5, [single]2.5, [single]11, [single]11, [single]0, [single]315)
            return @($ring, (New-Poly @((P 12.5 1.5), (P 12.5 4.5), (P 9.5 4.5)) $false))
        }
    }
}

function Get-Colour([string]$hex) {
    [System.Drawing.ColorTranslator]::FromHtml($hex)
}

function New-Frame([string]$key, [hashtable]$theme, [int]$size) {
    $bitmap = [System.Drawing.Bitmap]::new($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)
    $scale = [single]($size / 16.0)

    $colour = switch ($key) {
        { $_ -in 'charging', 'climate-active' } { $theme.Amber }
        'offline' { $theme.Muted }
        'warning' { $theme.Warn }
        default { $theme.Ink }
    }

    $scaleMatrix = [System.Drawing.Drawing2D.Matrix]::new()
    $scaleMatrix.Scale($scale, $scale)

    if ($key -eq 'warning') {
        $triangle = New-Poly @((P 8 1.5), (P 15 14.5), (P 1 14.5)) $true
        $triangle.Transform($scaleMatrix)
        $brush = [System.Drawing.SolidBrush]::new((Get-Colour $colour))
        $g.FillPath($brush, $triangle)
        $mark = [System.Drawing.SolidBrush]::new((Get-Colour $theme.WarnMark))
        $g.FillRectangle($mark, [single](7.25 * $scale), [single](6 * $scale), [single](1.5 * $scale), [single](4 * $scale))
        $g.FillRectangle($mark, [single](7.25 * $scale), [single](11 * $scale), [single](1.5 * $scale), [single](1.5 * $scale))
        $brush.Dispose(); $mark.Dispose(); $triangle.Dispose()
    }
    else {
        $pen = [System.Drawing.Pen]::new((Get-Colour $colour), [single](1.5 * $scale))
        $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Square
        $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Square
        $pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Miter
        foreach ($path in (Get-GlyphPaths $key)) {
            $path.Transform($scaleMatrix)
            $g.DrawPath($pen, $path)
            $path.Dispose()
        }
        if ($key -eq 'offline') {
            $strike = New-Line 2.5 2.5 13.5 13.5
            $strike.Transform($scaleMatrix)
            $g.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceCopy
            $gap = [System.Drawing.Pen]::new([System.Drawing.Color]::Transparent, [single](2.3 * $scale))
            $gap.StartCap = [System.Drawing.Drawing2D.LineCap]::Flat
            $gap.EndCap = [System.Drawing.Drawing2D.LineCap]::Flat
            $g.DrawPath($gap, $strike)
            $g.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceOver
            $g.DrawPath($pen, $strike)
            $gap.Dispose(); $strike.Dispose()
        }
        $pen.Dispose()
    }

    $g.Dispose()
    $bitmap
}

function Get-Png([System.Drawing.Bitmap]$bitmap) {
    $stream = [System.IO.MemoryStream]::new()
    $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    , $stream.ToArray()
}

function Write-Ico([string]$path, [System.Drawing.Bitmap[]]$frames) {
    $pngs = @($frames | ForEach-Object { , (Get-Png $_) })
    $stream = [System.IO.MemoryStream]::new()
    $w = [System.IO.BinaryWriter]::new($stream)
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$frames.Count)
    $offset = 6 + 16 * $frames.Count
    for ($i = 0; $i -lt $frames.Count; $i++) {
        $dim = $frames[$i].Width
        $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
        $w.Write([uint16]1); $w.Write([uint16]32)
        $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset)
        $offset += $pngs[$i].Length
    }
    foreach ($png in $pngs) { $w.Write([byte[]]$png) }
    $w.Flush()
    [System.IO.File]::WriteAllBytes($path, $stream.ToArray())
}

$previewFrames = @{}
foreach ($themeName in 'Dark', 'Light') {
    $theme = $themes[$themeName]
    New-Item -ItemType Directory -Force -Path $theme.Dir | Out-Null
    foreach ($key in $keys) {
        $frames = [System.Drawing.Bitmap[]]@($sizes | ForEach-Object { New-Frame $key $theme $_ })
        Write-Ico (Join-Path $theme.Dir "$key.ico") $frames
        $previewFrames["$themeName/$key"] = $frames
    }
}
Write-Host "Wrote $($keys.Count * 2) icons under $((Resolve-Path $root).Path)"

if ($Preview) {
    $zoom = 6
    $cell = 32 * $zoom + 16
    $rowHeight = $cell + 40
    $sheet = [System.Drawing.Bitmap]::new($cell * $keys.Count, $rowHeight * 2, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($sheet)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::NearestNeighbor
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::Half
    $rows = @(@('Dark', '#202020'), @('Light', '#F3F3F3'))
    for ($r = 0; $r -lt 2; $r++) {
        $name = $rows[$r][0]
        $bg = [System.Drawing.SolidBrush]::new((Get-Colour $rows[$r][1]))
        $g.FillRectangle($bg, 0, $r * $rowHeight, $sheet.Width, $rowHeight)
        for ($k = 0; $k -lt $keys.Count; $k++) {
            $x = $k * $cell + 8
            $y = $r * $rowHeight + 8
            $set = $previewFrames["$name/$($keys[$k])"]
            $g.DrawImage($set[3], $x, $y, 32 * $zoom, 32 * $zoom)
            $g.DrawImage($set[0], $x, $y + 32 * $zoom + 6, 16 * $zoom / 2, 16 * $zoom / 2)
            $g.DrawImage($set[0], $x + 16 * $zoom, $y + 32 * $zoom + 6, 16, 16)
        }
    }
    $g.Dispose()
    $sheet.Save($Preview, [System.Drawing.Imaging.ImageFormat]::Png)
    Write-Host "Preview: $Preview"
}
