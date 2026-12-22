// Derived from approved muninn-v2.css; SVG vector shapes, no raster UI.
using System.Windows; using System.Windows.Media; using System.Windows.Controls; using System.Globalization;
namespace Muninn.NativeUi;
public sealed class VIcon : FrameworkElement {
public static readonly DependencyProperty InkProperty=DependencyProperty.Register(nameof(Ink),typeof(Brush),typeof(VIcon),new FrameworkPropertyMetadata(Brushes.White,FrameworkPropertyMetadataOptions.AffectsRender));
public Brush Ink {get=>(Brush)GetValue(InkProperty);set=>SetValue(InkProperty,value);}
readonly string key; internal string TagKey()=>key; public VIcon(string key,double size=16){this.key=key;Width=Height=size;IsHitTestVisible=false;VerticalAlignment=VerticalAlignment.Center;}
record Shape(Geometry G,bool Fill,bool Stroke,double W);
static readonly Dictionary<string,Shape[]> Shapes=Create();
static Shape S(string kind,string data,bool fill,bool stroke,double w){Geometry g;if(kind=="path")g=Geometry.Parse(data);else{var n=data.Split(',').Select(x=>double.Parse(x,CultureInfo.InvariantCulture)).ToArray();g=kind switch {"rect"=>new RectangleGeometry(new Rect(n[0],n[1],n[2],n[3]),n[4],n[4]),"circle"=>new EllipseGeometry(new Point(n[0],n[1]),n[2],n[2]),"ellipse"=>new EllipseGeometry(new Point(n[0],n[1]),n[2],n[3]),"line"=>new LineGeometry(new Point(n[0],n[1]),new Point(n[2],n[3])),_=>Geometry.Empty};}g.Freeze();return new Shape(g,fill,stroke,w);}
static Dictionary<string,Shape[]> Create(){var d=new Dictionary<string,Shape[]>();
try{d["grid"]=[S("rect","2.5,2.5,4.5,4.5,1",false,true,1.5),S("rect","9,2.5,4.5,4.5,1",false,true,1.5),S("rect","2.5,9,4.5,4.5,1",false,true,1.5),S("rect","9,9,4.5,4.5,1",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon grid");}
try{d["play"]=[S("path","M4.8 3.2v9.6L12.8 8z",true,false,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon play");}
try{d["pause"]=[S("rect","4,3,2.8,10,.6",true,false,1.5),S("rect","9.2,3,2.8,10,.6",true,false,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon pause");}
try{d["scissors"]=[S("circle","4.5,4.5,2",false,true,1.5),S("circle","4.5,11.5,2",false,true,1.5),S("path","M6.2 5.6L13.5 12M6.2 10.4L13.5 4",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon scissors");}
try{d["record"]=[S("circle","8,8,5",true,false,0)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon record");}
try{d["stop"]=[S("rect","3.5,3.5,9,9,1.5",true,false,0)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon stop");}
try{d["gear"]=[S("circle","8,8,2",false,true,1.5),S("path","M8 1.5l1.2 1.8 2.1-.5.5 2.1 1.8 1.2-1 1.9 1 1.9-1.8 1.2-.5 2.1-2.1-.5L8 14.5l-1.2-1.8-2.1.5-.5-2.1-1.8-1.2 1-1.9-1-1.9 1.8-1.2.5-2.1 2.1.5z",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon gear");}
try{d["search"]=[S("circle","7,7,4.5",false,true,1.5),S("path","M10.4 10.4L14 14",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon search");}
try{d["star"]=[S("path","M8 1.8l1.9 3.9 4.3.6-3.1 3 .7 4.3L8 11.6l-3.8 2 .7-4.3-3.1-3 4.3-.6z",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon star");}
try{d["starf"]=[S("path","M8 1.8l1.9 3.9 4.3.6-3.1 3 .7 4.3L8 11.6l-3.8 2 .7-4.3-3.1-3 4.3-.6z",true,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon starf");}
try{d["check"]=[S("path","M3.5 8.5l3 3 6-7",false,true,2.0)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon check");}
try{d["folder"]=[S("path","M1.8 4.2c0-.6.4-1 1-1h3.3l1.5 1.6h5.6c.6 0 1 .4 1 1v6.9c0 .6-.4 1-1 1H2.8c-.6 0-1-.4-1-1z",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon folder");}
try{d["tag"]=[S("path","M2 2.8v4.4l6.8 6.8 5-5L7 2.2H2.6z",false,true,1.5),S("circle","5,5.2,1",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon tag");}
try{d["more"]=[S("circle","3.5,8,1.2",true,false,1.5),S("circle","8,8,1.2",true,false,1.5),S("circle","12.5,8,1.2",true,false,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon more");}
try{d["chevd"]=[S("path","M4 6l4 4 4-4",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon chevd");}
try{d["chevr"]=[S("path","M6 4l4 4-4 4",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon chevr");}
try{d["chevl"]=[S("path","M10 4L6 8l4 4",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon chevl");}
try{d["back"]=[S("path","M13 8H3M7 4L3 8l4 4",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon back");}
try{d["undo"]=[S("path","M5.5 3.5L2.5 6.5l3 3M2.5 6.5h7a3.5 3.5 0 0 1 0 7H7",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon undo");}
try{d["redo"]=[S("path","M10.5 3.5l3 3-3 3M13.5 6.5h-7a3.5 3.5 0 0 0 0 7H9",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon redo");}
try{d["skipstart"]=[S("path","M3.5 3v10",false,true,1.5),S("path","M13 3.5v9L6 8z",true,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon skipstart");}
try{d["skipend"]=[S("path","M12.5 3v10",false,true,1.5),S("path","M3 3.5v9L10 8z",true,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon skipend");}
try{d["volume"]=[S("path","M2.5 6h2.3L8 3.3v9.4L4.8 10H2.5z",false,true,1.5),S("path","M10.5 5.8a3 3 0 0 1 0 4.4M12.4 4a5.6 5.6 0 0 1 0 8",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon volume");}
try{d["loop"]=[S("path","M3 7.5V6a2 2 0 0 1 2-2h7.5M10.5 2l2 2-2 2M13 8.5V10a2 2 0 0 1 -2 2H3.5M5.5 14l-2-2 2-2",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon loop");}
try{d["expand"]=[S("path","M2.5 6V2.5H6M10 2.5h3.5V6M13.5 10v3.5H10M6 13.5H2.5V10",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon expand");}
try{d["export"]=[S("path","M8 10.5V2.5M5 5.5l3-3 3 3M2.5 10v3.5h11V10",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon export");}
try{d["share"]=[S("path","M9.5 2.5h4v4M13.5 2.5L8 8M12 9.5v4H2.5V4h4",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon share");}
try{d["trash"]=[S("path","M2.5 4.5h11M6.3 4.5V2.8h3.4v1.7M4 4.5l.7 9h6.6l.7-9",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon trash");}
try{d["plus"]=[S("path","M8 3v10M3 8h10",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon plus");}
try{d["x"]=[S("path","M4 4l8 8M12 4l-8 8",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon x");}
try{d["kbd"]=[S("rect","1.5,4,13,8,1.5",false,true,1.5),S("path","M4 6.8h.01M6.5 6.8h.01M9 6.8h.01M11.5 6.8h.01M5 9.4h6",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon kbd");}
try{d["layers"]=[S("path","M8 2l6 3.2-6 3.2-6-3.2z",false,true,1.5),S("path","M2 8.2l6 3.2 6-3.2",false,true,1.5),S("path","M2 11l6 3 6-3",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon layers");}
try{d["crop"]=[S("path","M4.5 1.5v10h10M1.5 4.5h10v10",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon crop");}
try{d["sidebar"]=[S("rect","1.5,2.5,13,11,1.5",false,true,1.5),S("path","M10 2.5v11",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon sidebar");}
try{d["mic"]=[S("rect","5.8,1.8,4.4,7.6,2.2",false,true,1.5),S("path","M3.5 7.8a4.5 4.5 0 0 0 9 0M8 12.3v2",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon mic");}
try{d["monitor"]=[S("rect","1.5,2.5,13,8.5,1",false,true,1.5),S("path","M5.5 13.5h5M8 11v2.5",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon monitor");}
try{d["pad"]=[S("path","M4.5 5h7a3 3 0 0 1 2.9 3.7l-.7 2.8a1.6 1.6 0 0 1 -2.8.6L9.6 10H6.4l-1.3 2.1a1.6 1.6 0 0 1 -2.8-.6l-.7-2.8A3 3 0 0 1 4.5 5z",false,true,1.5),S("path","M5 7v2M4 8h2",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon pad");}
try{d["bell"]=[S("path","M4 11V7a4 4 0 0 1 8 0v4l1.2 1.5H2.8zM6.5 14h3",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon bell");}
try{d["palette"]=[S("path","M8 2a6 6 0 1 0 0 12c1 0 1.4-.7 1.1-1.5-.4-1 .2-2 1.3-2H12a2.5 2.5 0 0 0 2.5-2.5C14.5 4.6 11.6 2 8 2z",false,true,1.5),S("circle","5,7,.8",true,true,1.5),S("circle","7.5,4.8,.8",true,true,1.5),S("circle","10.5,5.5,.8",true,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon palette");}
try{d["drive"]=[S("rect","1.5,4.5,13,7,1.5",false,true,1.5),S("path","M4 9h4",false,true,1.5),S("circle","11.5,8,.7",true,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon drive");}
try{d["code"]=[S("path","M5.5 4.5L2 8l3.5 3.5M10.5 4.5L14 8l-3.5 3.5",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon code");}
try{d["wave"]=[S("path","M2 8h.5M4.5 5.5v5M7 3v10M9.5 5v6M12 6.5v3M14 8h0",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon wave");}
try{d["sliders"]=[S("path","M2.5 4.5h6M11.5 4.5h2M2.5 11.5h2M7.5 11.5h6",false,true,1.5),S("circle","10,4.5,1.5",false,true,1.5),S("circle","6,11.5,1.5",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon sliders");}
try{d["info"]=[S("circle","8,8,6",false,true,1.5),S("path","M8 7.2V11M8 5v.1",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon info");}
try{d["warn"]=[S("path","M8 2.2L14.3 13H1.7z",false,true,1.5),S("path","M8 6.5v3M8 11.3v.1",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon warn");}
try{d["raven"]=[S("path","M1.6 12.8c2.3-.2 3.9-1.2 5.1-2.8L5.3 8.4l2.7.4 1.9-3.5c.6-1.2 1.8-2 3.1-2.2l1.5-.2-1.1 1.4 1 .6-1.8.4c-.5 1.7-1.5 3.1-2.7 4.2l1.4 2.8-2.4-1.6c-2 1.4-4.4 2.2-7.3 2.5z",true,false,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon raven");}
try{d["film"]=[S("rect","2,3,12,10,1",false,true,1.5),S("path","M5 3v10M11 3v10M2 6h3M2 10h3M11 6h3M11 10h3",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon film");}
try{d["clock"]=[S("circle","8,8,6",false,true,1.5),S("path","M8 4.8V8l2.2 1.4",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon clock");}
try{d["select"]=[S("rect","2.5,2.5,11,11,2",false,true,1.5),S("path","M5.5 8.2l1.8 1.8 3.4-3.8",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon select");}
try{d["sort"]=[S("path","M5 3v10M2.5 10.5L5 13l2.5-2.5M11 13V3M8.5 5.5L11 3l2.5 2.5",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon sort");}
try{d["edit"]=[S("path","M10.5 2.5l3 3-8 8h-3v-3z",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon edit");}
try{d["copy"]=[S("rect","5,5,8.5,8.5,1.2",false,true,1.5),S("path","M3 10.5V3.8c0-.7.6-1.3 1.3-1.3h6.2",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon copy");}
try{d["replace"]=[S("path","M2.5 6.5a5.5 5.5 0 0 1 9.8-2.3M13.5 9.5a5.5 5.5 0 0 1 -9.8 2.3M12.5 1.8v2.6H9.9M3.5 14.2v-2.6h2.6",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon replace");}
try{d["restore"]=[S("path","M3.5 8a4.5 4.5 0 1 0 4.5-4.5H4.5M6.5 1.5l-2 2 2 2",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon restore");}
try{d["filter"]=[S("path","M2 3h12l-4.5 5.5V13l-3-1.5v-3z",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon filter");}
try{d["min"]=[S("path","M3 8h10",false,true,1.0)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon min");}
try{d["max"]=[S("rect","3.5,3.5,9,9,1",false,true,1.0)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon max");}
try{d["windowrestore"]=[S("path","M6 5.5V3.5H12.5V10H10.5 M3.5 6H10V12.5H3.5Z",false,true,1.0)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon windowrestore");}
try{d["close"]=[S("path","M3.5 3.5l9 9M12.5 3.5l-9 9",false,true,1.0)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon close");}
try{d["bolt"]=[S("path","M9 1.5L3.5 9H8l-1 5.5L12.5 7H8z",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon bolt");}
try{d["target"]=[S("circle","8,8,5.5",false,true,1.5),S("circle","8,8,1.5",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon target");}
try{d["mute"]=[S("path","M2.5 6h2.3L8 3.3v9.4L4.8 10H2.5z",false,true,1.5),S("path","M10.5 6l3.5 4M14 6l-3.5 4",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon mute");}
try{d["camera"]=[S("rect","1.8,4,9,8,1.8",false,true,1.5),S("path","M10.8 7l3.4-2v6l-3.4-2",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon camera");}
try{d["display"]=[S("rect","1.5,2.5,13,8.5,1.5",false,true,1.5),S("path","M5.5 13.5h5M8 11v2.5",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon display");}
try{d["headset"]=[S("path","M2.5 10V8a5.5 5.5 0 0 1 11 0v2",false,true,1.5),S("rect","2,9,3,4.5,1",false,true,1.5),S("rect","11,9,3,4.5,1",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon headset");}
try{d["music"]=[S("path","M6 12V3.5l7-1.5V10.5",false,true,1.5),S("circle","4.3,12,1.8",false,true,1.5),S("circle","11.3,10.5,1.8",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon music");}
try{d["refresh"]=[S("path","M13.5 8 A5.5 5.5 0 1 1 8 2.5 A5.5 5.5 0 0 1 12.5 4.8 M12.5 1.5 V5 H9",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon refresh");}
try{d["import"]=[S("path","M8 2.5v8M5 7.5l3 3 3-3M2.5 10v3.5h11V10",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon import");}
try{d["help"]=[S("circle","8,8,6",false,true,1.5),S("path","M6.2 6.3a1.9 1.9 0 1 1 3 1.5c-.7.4-1.2.8-1.2 1.6M8 11.6v.1",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon help");}
try{d["sparkle"]=[S("path","M8 1.8l1.4 3.6 3.6 1.4-3.6 1.4L8 11.8 6.6 8.2 3 6.8l3.6-1.4z",false,true,1.5),S("path","M12.5 11.2l.6 1.4 1.4.6-1.4.6-.6 1.4-.6-1.4-1.4-.6 1.4-.6z",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon sparkle");}
try{d["shield"]=[S("path","M8 1.8l5 2v4.1c0 3-2.1 5.3-5 6.3-2.9-1-5-3.3-5-6.3V3.8z",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon shield");}
try{d["lock"]=[S("rect","3,7,10,7,1.5",false,true,1.5),S("path","M5.5 7V5a2.5 2.5 0 0 1 5 0v2",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon lock");}
try{d["eye"]=[S("path","M1.5 8S4 3.5 8 3.5 14.5 8 14.5 8 12 12.5 8 12.5 1.5 8 1.5 8z",false,true,1.5),S("circle","8,8,2",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon eye");}
try{d["pip"]=[S("rect","1.5,2.5,13,11,1.5",false,true,1.5),S("rect","8.5,8.5,4.5,3.5,.8",true,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon pip");}
try{d["aspect"]=[S("rect","1.5,3.5,13,9,1.5",false,true,1.5),S("path","M4 6v-.5h2M12 10v.5h-2",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon aspect");}
try{d["menu"]=[S("path","M2.5 4h11M2.5 8h11M2.5 12h11",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon menu");}
try{d["folderplus"]=[S("path","M1.8 4.2c0-.6.4-1 1-1h3.3l1.5 1.6h5.6c.6 0 1 .4 1 1v6.9c0 .6-.4 1-1 1H2.8c-.6 0-1-.4-1-1z",false,true,1.5),S("path","M8 7.3v3.4M6.3 9h3.4",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon folderplus");}
try{d["project"]=[S("rect","1.5,3,13,10,1.5",false,true,1.5),S("path","M1.5 6h13M5 3l1.5 3M9 3l1.5 3",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon project");}
try{d["session"]=[S("circle","8,8,6",false,true,1.5),S("path","M8 4.5V8l2.5 1.5",false,true,1.5),S("path","M3 2.5l1.5 1.5",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon session");}
try{d["checkc"]=[S("circle","8,8,6",false,true,1.5),S("path","M5.3 8.2l1.9 1.9 3.6-4",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon checkc");}
try{d["alert"]=[S("circle","8,8,6",false,true,1.5),S("path","M8 4.8v3.8M8 11v.1",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon alert");}
try{d["open"]=[S("path","M9.5 2.5h4v4M13.5 2.5L8 8M12 9.5v4H2.5V4h4",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon open");}
try{d["split"]=[S("path","M8 2v12M4 5L2 8l2 3M12 5l2 3-2 3",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon split");}
try{d["magnet"]=[S("path","M3.5 2.5v5a4.5 4.5 0 0 0 9 0v-5h-3v5a1.5 1.5 0 0 1 -3 0v-5z",false,true,1.5),S("path","M3.5 5h3M9.5 5h3",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon magnet");}
try{d["zoomin"]=[S("circle","7,7,4.5",false,true,1.5),S("path","M10.4 10.4L14 14M5 7h4M7 5v4",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon zoomin");}
try{d["zoomout"]=[S("circle","7,7,4.5",false,true,1.5),S("path","M10.4 10.4L14 14M5 7h4",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon zoomout");}
try{d["sun"]=[S("circle","8,8,2.8",false,true,1.5),S("path","M8 1.5v1.5M8 13v1.5M1.5 8H3M13 8h1.5M3.4 3.4l1 1M11.6 11.6l1 1M3.4 12.6l1-1M11.6 4.4l1-1",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon sun");}
try{d["store"]=[S("path","M2.5 6l1-3.5h9l1 3.5M2.5 6v7.5h11V6M2.5 6h11M6.5 13.5v-4h3v4",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon store");}
try{d["save"]=[S("path","M2.5 2.5h8.5l2.5 2.5v8.5h-11z",false,true,1.5),S("path","M5 2.5v3.5h5V2.5M5 13.5V9.5h6v4",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon save");}
try{d["chevu"]=[S("path","M4 10l4-4 4 4",false,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon chevu");}
try{d["dot"]=[S("circle","8,8,3",true,true,1.5)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon dot");}
try{d["pin"]=[S("path","M5 2.5h6M6 2.5v4.1L3.5 9h9L10 6.6V2.5M8 9v4.5",false,true,1.4)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon pin");}
try{var discord=Geometry.Parse("M20.317 4.3698A19.7913 19.7913 0 0 0 15.885 3.1l-.55 1.13a18.27 18.27 0 0 1 3.94 1.53 15.38 15.38 0 0 0-4.75-2.1 17.63 17.63 0 0 0-5.05 0 15.38 15.38 0 0 0-4.75 2.1 18.27 18.27 0 0 1 3.94-1.53L8.115 3.1A19.7913 19.7913 0 0 0 3.683 4.37C.877 8.55.117 12.62.497 16.63a19.9 19.9 0 0 0 6.11 3.08l1.31-2.13a12.86 12.86 0 0 1-2.07-1.03l.5-.39c3.98 1.85 8.29 1.85 12.22 0l.5.39a12.86 12.86 0 0 1-2.07 1.03l1.31 2.13a19.9 19.9 0 0 0 6.11-3.08c.45-4.65-.77-8.68-3.2-12.26ZM8.67 14.22c-1.22 0-2.21-1.11-2.21-2.47 0-1.36.97-2.47 2.21-2.47s2.23 1.11 2.21 2.47c0 1.36-.97 2.47-2.21 2.47Zm6.66 0c-1.22 0-2.21-1.11-2.21-2.47 0-1.36.97-2.47 2.21-2.47 1.24 0 2.23 1.11 2.21 2.47 0 1.36-.97 2.47-2.21 2.47Z").Clone();var bounds=discord.Bounds;double scale=14/Math.Max(bounds.Width,bounds.Height);var transform=new TransformGroup();transform.Children.Add(new TranslateTransform(-bounds.X,-bounds.Y));transform.Children.Add(new ScaleTransform(scale,scale));transform.Children.Add(new TranslateTransform((16-bounds.Width*scale)/2,(16-bounds.Height*scale)/2));discord.Transform=transform;discord.Freeze();d["discord"]=[new Shape(discord,true,false,0)];}catch(FormatException){System.Diagnostics.Debug.WriteLine("Invalid icon discord");}
return d;}
public static int Count=>Shapes.Count; public static bool Has(string key)=>Shapes.ContainsKey(key);
protected override void OnRender(DrawingContext dc){base.OnRender(dc);if(!Shapes.TryGetValue(key,out var a))return;dc.PushTransform(new ScaleTransform(ActualWidth/16,ActualHeight/16));foreach(var s in a){Pen? p=s.Stroke?new Pen(Ink,s.W){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round}:null;dc.DrawGeometry(s.Fill?Ink:null,p,s.G);}dc.Pop();}
}