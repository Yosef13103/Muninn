param()
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationCore,PresentationFramework,WindowsBase
$root=$PSScriptRoot
$svg=Join-Path $root 'svg'
$out=Join-Path $root 'raster'
New-Item -ItemType Directory -Path $out -Force|Out-Null
function Brush([string]$color) {
    if(!$color -or $color -eq 'none'){return $null}
    return [Windows.Media.SolidColorBrush]::new([Windows.Media.ColorConverter]::ConvertFromString($color))
}
function DrawNode($dc,$node,[string]$inherited) {
    if($node.NodeType -ne [Xml.XmlNodeType]::Element){return}
    $fill=$node.GetAttribute('fill');if(!$fill){$fill=$inherited}
    $b=Brush $fill
    $pen=$null
    if($node.HasAttribute('stroke')){$pen=[Windows.Media.Pen]::new((Brush $node.GetAttribute('stroke')),[double]$node.GetAttribute('stroke-width'))}
    $pushed=$false
    if($node.HasAttribute('transform')){
        $m=[Windows.Media.Matrix]::Identity
        foreach($t in [regex]::Matches($node.GetAttribute('transform'),'(?<name>translate|scale)\((?<values>[^)]+)\)')){
            $v=@($t.Groups['values'].Value.Trim() -split '[ ,]+'|ForEach-Object{[double]$_})
            $n=[Windows.Media.Matrix]::Identity
            if($t.Groups['name'].Value -eq 'translate'){$y=if($v.Count -gt 1){$v[1]}else{0};$n.Translate($v[0],$y)}
            else{$y=if($v.Count -gt 1){$v[1]}else{$v[0]};$n.Scale($v[0],$y)}
            $n.Append($m);$m=$n
        }
        $dc.PushTransform([Windows.Media.MatrixTransform]::new($m));$pushed=$true
    }
    switch($node.LocalName){
        'g' {foreach($child in $node.ChildNodes){DrawNode $dc $child $fill}}
        'svg' {foreach($child in $node.ChildNodes){DrawNode $dc $child $fill}}
        'rect' {$r=[Windows.Rect]::new([double]$node.GetAttribute('x'),[double]$node.GetAttribute('y'),[double]$node.GetAttribute('width'),[double]$node.GetAttribute('height'));$rx=[double]$node.GetAttribute('rx');$dc.DrawRoundedRectangle($b,$pen,$r,$rx,$rx)}
        'circle' {$r=[double]$node.GetAttribute('r');$dc.DrawEllipse($b,$pen,[Windows.Point]::new([double]$node.GetAttribute('cx'),[double]$node.GetAttribute('cy')),$r,$r)}
        'path' {$rule=if($node.GetAttribute('fill-rule') -eq 'evenodd'){'F0 '}else{'F1 '};$geom=[Windows.Media.Geometry]::Parse($rule+$node.GetAttribute('d'));$dc.DrawGeometry($b,$pen,$geom)}
        default {throw ('Unsupported element '+$node.LocalName)}
    }
    if($pushed){$dc.Pop()}
}
$sizes=16,20,24,32,40,48,64,128,256
$icons=@(Get-ChildItem $svg -Filter '*.svg'|Where-Object BaseName -match '^(app($|-)|state-|overlay-)')
foreach($f in $icons){
    [xml]$doc=[IO.File]::ReadAllText($f.FullName)
    $view=@($doc.DocumentElement.GetAttribute('viewBox') -split ' '|ForEach-Object{[double]$_})
    foreach($size in $sizes){
        $visual=[Windows.Media.DrawingVisual]::new();$dc=$visual.RenderOpen()
        $dc.PushTransform([Windows.Media.ScaleTransform]::new($size/$view[2],$size/$view[3]))
        DrawNode $dc $doc.DocumentElement '#000000'
        $dc.Pop();$dc.Close()
        $bmp=[Windows.Media.Imaging.RenderTargetBitmap]::new($size,$size,96,96,[Windows.Media.PixelFormats]::Pbgra32)
        $bmp.Render($visual)
        $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new();$encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp))
        $stream=[IO.File]::Open((Join-Path $out ($f.BaseName+'-'+$size+'.png')),[IO.FileMode]::Create)
        try{$encoder.Save($stream)}finally{$stream.Dispose()}
    }
}
'Rendered '+$icons.Count+' SVGs at nine sizes'
