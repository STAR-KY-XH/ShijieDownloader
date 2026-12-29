param(
    [string]$Src = Join-Path $PSScriptRoot 'icon-preview.png',
    [string]$Out = Join-Path $PSScriptRoot 'DafeiyuTube\icon.ico'
)
Add-Type -AssemblyName System.Drawing
$base = [System.Drawing.Image]::FromFile($Src)
$sizes = @(16, 24, 32, 48, 64, 128, 256)
$frames = @()
foreach ($s in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap($s, $s, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $g.DrawImage($base, 0, 0, $s, $s)
    $g.Dispose()

    if ($s -ge 128) {
        # 大尺寸用 PNG 帧（Vista+ 支持，体积小、半透明正确）
        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $frames += , @{ s = $s; bytes = $ms.ToArray() }
        $ms.Dispose()
    }
    else {
        # 小尺寸用 32bpp DIB（兼容性最好，老 shell 也认）
        $xor = [byte[]]::new($s * $s * 4)
        for ($y = 0; $y -lt $s; $y++) {
            for ($x = 0; $x -lt $s; $x++) {
                $c = $bmp.GetPixel($x, $s - 1 - $y)
                $i = (($y * $s) + $x) * 4
                $xor[$i] = $c.B; $xor[$i + 1] = $c.G; $xor[$i + 2] = $c.R; $xor[$i + 3] = $c.A
            }
        }
        $maskRow = [int]([Math]::Floor(($s + 31) / 32) * 4)
        $and = [byte[]]::new($maskRow * $s)
        $ms = New-Object System.IO.MemoryStream
        $bw = New-Object System.IO.BinaryWriter($ms)
        $bw.Write([int]40); $bw.Write([int]$s); $bw.Write([int]($s * 2))
        $bw.Write([int16]1); $bw.Write([int16]32)
        $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0)
        $bw.Write($xor)
        $bw.Write($and)
        $bw.Flush()
        $frames += , @{ s = $s; bytes = $ms.ToArray() }
        $bw.Dispose(); $ms.Dispose()
    }
    $bmp.Dispose()
}
$base.Dispose()

$fs = [System.IO.File]::Create($Out)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([int16]0)
$bw.Write([int16]1)
$bw.Write([int16]$frames.Count)
$offset = 6 + 16 * $frames.Count
foreach ($f in $frames) {
    $w = if ($f.s -ge 256) { 0 } else { $f.s }
    $h = $w
    $bw.Write([byte]$w); $bw.Write([byte]$h)
    $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([int16]1); $bw.Write([int16]32)
    $bw.Write([int]$f.bytes.Length)
    $bw.Write([int]$offset)
    $offset += $f.bytes.Length
}
foreach ($f in $frames) { $bw.Write($f.bytes) }
$bw.Flush(); $bw.Dispose(); $fs.Dispose()

$len = (Get-Item $Out).Length
"ICO written: $Out ($len bytes, $($frames.Count) frames: $($sizes -join '/'))"
# 自检：能被 System.Drawing 读回
$ic = New-Object System.Drawing.Icon($Out)
"Icon readback ok: $($ic.Width)x$($ic.Height)"
$ic.Dispose()
