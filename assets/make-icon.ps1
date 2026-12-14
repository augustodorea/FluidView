# Gera FluidView.ico (16 a 256 px): quadrado arredondado em degrade azul-violeta
# com quatro janelas em grade, a ideia do app (as janelas se organizando).
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'
$out = Join-Path $PSScriptRoot '..\src\FluidView\FluidView.ico'
$preview = Join-Path $PSScriptRoot 'icon-256.png'

function New-RoundedPath([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = [Math]::Min($r * 2, [Math]::Min($w, $h))
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

function New-IconBitmap([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.Clear([System.Drawing.Color]::Transparent)

    # Fundo: menos margem e cantos mais fechados nos tamanhos pequenos, para continuar legivel.
    $m = if ($s -le 20) { 0 } else { [single]($s * 0.06) }
    $bg = New-RoundedPath $m $m ($s - 2 * $m) ($s - 2 * $m) ([single]($s * 0.22))
    $rect = New-Object System.Drawing.RectangleF $m, $m, ($s - 2 * $m), ($s - 2 * $m)
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 47, 107, 255)), ([System.Drawing.Color]::FromArgb(255, 139, 77, 255)), 45
    $g.FillPath($grad, $bg)
    # Brilho suave no topo.
    $shine = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(60, 255, 255, 255)), ([System.Drawing.Color]::FromArgb(0, 255, 255, 255)), 90
    $g.FillPath($shine, $bg)

    # Quatro janelas 2x2; a de cima a esquerda mais opaca (a janela "escolhida").
    $inner = ($s - 2 * $m)
    $pad = [single]($inner * $(if ($s -le 20) { 0.2 } else { 0.22 }))
    $gap = [single]($inner * $(if ($s -le 20) { 0.12 } else { 0.08 }))
    $tw = [single](($inner - 2 * $pad - $gap) / 2)
    $th = [single]($tw * 0.78)
    $gridH = 2 * $th + $gap
    $top = [single]($m + ($inner - $gridH) / 2)
    $alphas = 255, 175, 175, 175
    for ($i = 0; $i -lt 4; $i++) {
        $x = [single]($m + $pad + ($i % 2) * ($tw + $gap))
        $y = [single]($top + [Math]::Floor($i / 2) * ($th + $gap))
        $tile = New-RoundedPath $x $y $tw $th ([single]([Math]::Max(1, $tw * 0.16)))
        $b = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb($alphas[$i], 255, 255, 255))
        $g.FillPath($b, $tile)
        # Barra de titulo da janela, so onde ha espaco para ela.
        if ($s -ge 48) {
            $bar = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(70, 47, 107, 255))
            $g.FillRectangle($bar, $x + $tw * 0.14, $y + $th * 0.16, $tw * 0.42, [Math]::Max(1.5, $th * 0.1))
        }
    }
    $g.Dispose()
    return $bmp
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) {
    $bmp = New-IconBitmap $s
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    if ($s -eq 256) { $bmp.Save($preview, [System.Drawing.Imaging.ImageFormat]::Png) }
    $bmp.Dispose()
    , $ms.ToArray()
}

# Arquivo .ico com as imagens em PNG (aceito desde o Windows Vista).
$fs = [System.IO.File]::Create($out); $w = New-Object System.IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $len = $pngs[$i].Length
    $w.Write([byte]($s % 256)); $w.Write([byte]($s % 256)); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$len); $w.Write([uint32]$offset)
    $offset += $len
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Close()
"Gerado: $out ($((Get-Item $out).Length) bytes)"
