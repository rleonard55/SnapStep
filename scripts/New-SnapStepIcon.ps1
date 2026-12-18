# Build the original SnapStep app mark at Windows shell, title bar and high-DPI sizes.
# Run in Windows PowerShell with STA. Embed the ICO in the shell and a high-resolution PNG in WPF.
param([string]$Preview)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
function New-SnapStepGradient([string]$First, [string]$Last) {
    $a = [System.Windows.Media.ColorConverter]::ConvertFromString($First)
    $b = [System.Windows.Media.ColorConverter]::ConvertFromString($Last)
    return [System.Windows.Media.LinearGradientBrush]::new($a,$b,68.0)
}
function New-SnapStepFrame([int]$Size) {
    $visual = [System.Windows.Media.DrawingVisual]::new()
    $draw = $visual.RenderOpen()
    $draw.PushTransform([System.Windows.Media.ScaleTransform]::new($Size/256.0,$Size/256.0))
    $white = [System.Windows.Media.Brushes]::White
    $background = New-SnapStepGradient '#2A93FC' '#1238B6'
    $blue = New-SnapStepGradient '#2378F2' '#1835B7'
    $aqua = New-SnapStepGradient '#96FFF3' '#2ACFEA'
    $draw.DrawRoundedRectangle($background,$null,[System.Windows.Rect]::new(4,4,248,248),56,56)
    $draw.DrawRoundedRectangle($aqua,$null,[System.Windows.Rect]::new(61,44,161,124),23,23)
    $draw.DrawRoundedRectangle($background,$null,[System.Windows.Rect]::new(28,64,174,137),26,26)
    $draw.DrawRoundedRectangle($white,$null,[System.Windows.Rect]::new(33,71,162,125),22,22)
    $draw.DrawGeometry($blue,$null,[System.Windows.Media.Geometry]::Parse('M92 104 Q92 95 101 100 L146 127 Q155 133 146 139 L101 167 Q92 172 92 162 Z'))
    if ($Size -ge 24) {
        $outline = [System.Windows.Media.Pen]::new([System.Windows.Media.BrushConverter]::new().ConvertFromString('#1444C3'),10)
        $outline.LineJoin = [System.Windows.Media.PenLineJoin]::Round
        $draw.DrawGeometry($aqua,$outline,[System.Windows.Media.Geometry]::Parse('M160 149 L229 181 L201 190 L218 215 L200 227 L183 200 L164 220 Z'))
    }
    $draw.Pop()
    $draw.Close()
    $bitmap = [System.Windows.Media.Imaging.RenderTargetBitmap]::new($Size,$Size,96,96,[System.Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = [System.Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [System.IO.MemoryStream]::new()
    try {
        $encoder.Save($stream)
        return ,$stream.ToArray()
    } finally { $stream.Dispose() }
}

$directory = Join-Path $PSScriptRoot '..\src\SnapStep.Studio\Assets'
[void][System.IO.Directory]::CreateDirectory($directory)
$sizes = @(256,128,96,64,48,40,32,24,20,16)
$frames = @{}
foreach ($size in $sizes) { $frames[$size] = New-SnapStepFrame $size }
[System.IO.File]::WriteAllBytes((Join-Path $directory 'SnapStep.png'),$frames[96])
if ($Preview) { [System.IO.File]::WriteAllBytes($Preview,$frames[256]) }
$writer = [System.IO.BinaryWriter]::new([System.IO.File]::Create((Join-Path $directory 'SnapStep.ico')))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    foreach ($size in $sizes) {
        $writer.Write([byte]($size % 256))
        $writer.Write([byte]($size % 256))
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([int]$frames[$size].Length)
        $writer.Write([int]$offset)
        $offset += $frames[$size].Length
    }
    foreach ($size in $sizes) { $writer.Write([byte[]]$frames[$size]) }
} finally { $writer.Dispose() }
