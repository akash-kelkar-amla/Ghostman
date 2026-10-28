# Renders the Ghostman app icon with WPF and packs it into a multi-size .ico.
# Run with Windows PowerShell (STA by default):  powershell -File tools\make-icon.ps1
param([string]$Out = "$PSScriptRoot\..\src\Ghostman.App\Assets\Ghostman.ico")

Add-Type -AssemblyName PresentationCore, WindowsBase
$ErrorActionPreference = 'Stop'

# Drawn on a 256x256 canvas: teal circle, white ghost with "{ }" eyes.
$bg = New-Object Windows.Media.LinearGradientBrush(
    [Windows.Media.Color]::FromRgb(0x2E, 0xC4, 0xB6), [Windows.Media.Color]::FromRgb(0x0E, 0x7C, 0x86), 90)
$ghost = [Windows.Media.Geometry]::Parse(
    'M56,106 A72,72 0 0 1 200,106 L200,198 A24,24 0 0 1 152,198 A24,24 0 0 0 104,198 A24,24 0 0 1 56,198 Z')
$eye = New-Object Windows.Media.SolidColorBrush([Windows.Media.Color]::FromRgb(0x0E, 0x5E, 0x66))
$braces = [Windows.Media.FormattedText]::new('{ }', [Globalization.CultureInfo]::InvariantCulture, 'LeftToRight',
    [Windows.Media.Typeface]::new('Consolas'), 56, $eye, 1.0)
$braces.SetFontWeight([Windows.FontWeights]::Bold)

function Render([int]$size) {
    $visual = New-Object Windows.Media.DrawingVisual
    $dc = $visual.RenderOpen()
    $dc.PushTransform([Windows.Media.ScaleTransform]::new($size / 256.0, $size / 256.0))
    $dc.DrawEllipse($bg, $null, [Windows.Point]::new(128, 128), 128, 128)
    $dc.DrawGeometry([Windows.Media.Brushes]::White, $null, $ghost)
    if ($size -ge 32) {
        $dc.DrawText($braces, [Windows.Point]::new(128 - $braces.Width / 2, 112 - $braces.Height / 2))
    } else {
        # Braces blur below 32px; plain eyes keep the ghost readable.
        $dc.DrawEllipse($eye, $null, [Windows.Point]::new(104, 112), 15, 20)
        $dc.DrawEllipse($eye, $null, [Windows.Point]::new(152, 112), 15, 20)
    }
    $dc.Close()
    $bmp = New-Object Windows.Media.Imaging.RenderTargetBitmap($size, $size, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
    $bmp.Render($visual)
    $enc = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $enc.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp))
    $ms = New-Object IO.MemoryStream
    $enc.Save($ms)
    , $ms.ToArray()
}

# ICO = header + directory + PNG-encoded images (Windows Vista+ format).
$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$pngs = $sizes | ForEach-Object { , (Render $_) }
$file = New-Object IO.MemoryStream
$w = New-Object IO.BinaryWriter($file)
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i] % 256   # 0 means 256
    $w.Write([byte]$s); $w.Write([byte]$s); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
$pngs | ForEach-Object { $w.Write($_) }
$w.Flush()
[IO.File]::WriteAllBytes([IO.Path]::GetFullPath($Out), $file.ToArray())
[IO.File]::WriteAllBytes([IO.Path]::ChangeExtension([IO.Path]::GetFullPath($Out), '.png'), $pngs[-1])
"Wrote $Out ($($sizes -join ', ') px)"
