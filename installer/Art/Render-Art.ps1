# Regenerates the installer's PNG art from the brand paths. Run with Windows PowerShell -STA:
#   Render-Art.ps1 -Wordmark <branding/svg/wordmark-jakarta-dark.svg>
param([Parameter(Mandatory)][string]$Wordmark, [string]$Out)
$ErrorActionPreference = 'Stop'
if (!$Out) { $Out = $PSScriptRoot }
Add-Type -AssemblyName PresentationCore, WindowsBase

$ring = 'F1 M 69 18 A 37 37 0 0 0 18 69 L 25 65 A 29 29 0 0 1 66 25 L 60 31 L 81 31 L 76 12 Z M 87 58 A 38 38 0 0 1 43 88 L 47 80 A 30 30 0 0 0 79 58 Z'
$raven = 'F0 M 18 69 C 21 51 32 36 48 33 C 60 30 70 34 75 41 C 84 43 91 48 94 55 C 84 51 75 52 68 56 C 60 61 57 71 56 81 L 38 87 C 39 75 45 66 52 60 C 39 65 30 74 25 83 C 24 75 27 67 33 61 Z M 62 40 A 3.3 3.3 0 1 0 62 46.6 A 3.3 3.3 0 1 0 62 40 Z'

function Brush([string]$Color) { [Windows.Media.BrushConverter]::new().ConvertFromString($Color) }

function Save-Art([string]$Name, [int]$Width, [int]$Height, [scriptblock]$Draw) {
    $visual = [Windows.Media.DrawingVisual]::new()
    $context = $visual.RenderOpen()
    & $Draw $context
    $context.Close()
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($Width, $Height, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $png = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [IO.File]::Create((Join-Path $Out "$Name.png"))
    try { $png.Save($stream) } finally { $stream.Dispose() }
}

# The app mark on its tile, drawn in the 100-unit design space at twice the shown 104px.
function Save-Mark([string]$Name, [double]$Angle, [double]$Hop, [string]$Tile = '#7951D0') {
    Save-Art $Name 208 208 {
        param($dc)
        $dc.PushTransform([Windows.Media.ScaleTransform]::new(2.08, 2.08))
        $dc.DrawRoundedRectangle((Brush $Tile), $null, [Windows.Rect]::new(3, 3, 94, 94), 23, 23)
        $dc.PushTransform([Windows.Media.TranslateTransform]::new(10, 10))
        $dc.PushTransform([Windows.Media.ScaleTransform]::new(0.8, 0.8))
        $dc.PushTransform([Windows.Media.RotateTransform]::new($Angle, 53, 53))
        $dc.DrawGeometry((Brush '#F8F7FC'), $null, [Windows.Media.Geometry]::Parse($ring))
        $dc.Pop()
        $dc.PushTransform([Windows.Media.TranslateTransform]::new(0, $Hop))
        $dc.DrawGeometry((Brush '#F8F7FC'), $null, [Windows.Media.Geometry]::Parse($raven))
    }
}

# One turn of the replay ring, eased like cubic-bezier(.6,0,.4,1).
function Get-Eased([double]$Time) {
    $low = 0.0; $high = 1.0
    foreach ($step in 1..30) {
        $t = ($low + $high) / 2
        $x = 3 * (1 - $t) * (1 - $t) * $t * 0.6 + 3 * (1 - $t) * $t * $t * 0.4 + $t * $t * $t
        if ($x -lt $Time) { $low = $t } else { $high = $t }
    }
    return 3 * (1 - $t) * $t * $t + $t * $t * $t
}
foreach ($i in 0..23) { Save-Mark ('spin{0:00}' -f $i) (360 * (Get-Eased ($i / 24))) 0 }
$hops = 0, -3, -6, -7, -5, -2, 0
foreach ($i in 0..6) { Save-Mark "hop$i" 0 $hops[$i] }
Save-Mark 'failed' 0 0 '#4A4458'

foreach ($button in @{ install = 'Install Muninn'; open = 'Open Muninn'; retry = 'Try again' }.GetEnumerator()) {
    Save-Art "btn-$($button.Key)" 460 88 {
        param($dc)
        $dc.DrawRoundedRectangle((Brush '#7951D0'), $null, [Windows.Rect]::new(0, 0, 460, 88), 18, 18)
        $face = [Windows.Media.Typeface]::new([Windows.Media.FontFamily]::new('Segoe UI'), 'Normal', 'SemiBold', 'Normal')
        $text = [Windows.Media.FormattedText]::new($button.Value, [Globalization.CultureInfo]::InvariantCulture,
            'LeftToRight', $face, 28, (Brush '#F8F7FC'))
        $dc.DrawText($text, [Windows.Point]::new((460 - $text.Width) / 2, (88 - $text.Height) / 2))
    }
}

# Links are pictures of text so the dark style cannot repaint them in its own blue.
foreach ($link in @{ options = 'Options'; back = 'Back'; close = 'Close'; license = 'License' }.GetEnumerator()) {
    Save-Art "link-$($link.Key)" 120 40 {
        param($dc)
        $face = [Windows.Media.Typeface]::new('Segoe UI')
        $text = [Windows.Media.FormattedText]::new($link.Value, [Globalization.CultureInfo]::InvariantCulture,
            'LeftToRight', $face, 24, (Brush '#B59DF7'))
        $dc.DrawText($text, [Windows.Point]::new((120 - $text.Width) / 2, (40 - $text.Height) / 2))
    }
}

# The wordmark lockup is translate/scale groups of paths; walk them as they are.
[xml]$svg = Get-Content -LiteralPath $Wordmark -Raw
function Get-Transform([string]$Text) {
    $group = [Windows.Media.TransformGroup]::new()
    $parts = [regex]::Matches($Text, '(translate|scale)\(([^)]*)\)')
    for ($i = $parts.Count - 1; $i -ge 0; $i--) {
        $v = @($parts[$i].Groups[2].Value -split '[ ,]+' | ForEach-Object { [double]$_ })
        $second = if ($v.Count -gt 1) { $v[1] } elseif ($parts[$i].Groups[1].Value -eq 'scale') { $v[0] } else { 0 }
        if ($parts[$i].Groups[1].Value -eq 'scale') { $group.Children.Add([Windows.Media.ScaleTransform]::new($v[0], $second)) }
        else { $group.Children.Add([Windows.Media.TranslateTransform]::new($v[0], $second)) }
    }
    return $group
}
function Draw-Node($dc, $node, [string]$fill) {
    if ($node.NodeType -ne 'Element') { return }
    if ($node.HasAttribute('fill')) { $fill = $node.GetAttribute('fill') }
    $dc.PushTransform((Get-Transform $node.GetAttribute('transform')))
    if ($node.LocalName -eq 'path') {
        $rule = if ($node.GetAttribute('fill-rule') -eq 'evenodd') { 'F0 ' } else { 'F1 ' }
        $dc.DrawGeometry((Brush $fill), $null, [Windows.Media.Geometry]::Parse($rule + $node.GetAttribute('d')))
    }
    foreach ($child in $node.ChildNodes) { Draw-Node $dc $child $fill }
    $dc.Pop()
}
Save-Art 'wordmark' 910 270 {
    param($dc)
    $dc.PushTransform([Windows.Media.ScaleTransform]::new(2, 2))
    foreach ($child in $svg.DocumentElement.ChildNodes) { Draw-Node $dc $child '#F8F7FC' }
}
