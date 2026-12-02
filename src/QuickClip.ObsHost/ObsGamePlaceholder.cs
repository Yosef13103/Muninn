using System.Runtime.InteropServices;

namespace QuickClip.ObsHost;

// Same visual treatment as the native Discord placeholder. Rasterize two small
// immutable graphics once; all per-frame rendering and scaling remain on the GPU.
internal sealed unsafe class ObsGamePlaceholder : IDisposable
{
    private readonly IntPtr _obs, _minimized, _unavailable;
    private const uint Width=768, Height=256;
    private IntPtr Export(string name)=>NativeLibrary.GetExport(_obs,name);
    internal ObsGamePlaceholder(IntPtr obs)
    {
        _obs=obs;
        _minimized=Create("Game is minimized");
        try { _unavailable=Create("Game video temporarily unavailable"); }
        catch { Destroy(_minimized); throw; }
    }
    internal void Draw(bool minimized,uint width,uint height)
    {
        var effect=((delegate* unmanaged[Cdecl]<int,IntPtr>)Export("obs_get_base_effect"))(0);
        if(effect==IntPtr.Zero)throw new InvalidOperationException("Placeholder effect unavailable");
        var tex=minimized?_minimized:_unavailable;
        var get=(delegate* unmanaged[Cdecl]<IntPtr,byte*,IntPtr>)Export("gs_effect_get_param_by_name");
        ReadOnlySpan<byte> image="image\0"u8;
        IntPtr parameter;
        fixed(byte* p=image) parameter=get(effect,p);
        if(parameter==IntPtr.Zero)throw new InvalidOperationException("Placeholder parameter unavailable");
        ((delegate* unmanaged[Cdecl]<IntPtr,IntPtr,void>)Export("gs_effect_set_texture"))(parameter,tex);
        float scale=Math.Min(width*.84f/Width,height*.45f/Height);
        uint w=Math.Max(1,(uint)(Width*scale)),h=Math.Max(1,(uint)(Height*scale));
        ((delegate* unmanaged[Cdecl]<void>)Export("gs_matrix_push"))();
        try
        {
            ((delegate* unmanaged[Cdecl]<float,float,float,void>)Export("gs_matrix_translate3f"))((width-w)*.5f,(height-h)*.5f,0);
            var loop=(delegate* unmanaged[Cdecl]<IntPtr,byte*,byte>)Export("gs_effect_loop");
            var sprite=(delegate* unmanaged[Cdecl]<IntPtr,uint,uint,uint,void>)Export("gs_draw_sprite");
            ReadOnlySpan<byte> technique="Draw\0"u8;
            fixed(byte* p=technique) while(loop(effect,p)!=0)sprite(tex,0,w,h);
        }
        finally { ((delegate* unmanaged[Cdecl]<void>)Export("gs_matrix_pop"))(); }
    }

    private IntPtr Create(string title)
    {
        IntPtr dc=CreateCompatibleDC(IntPtr.Zero),bitmap=IntPtr.Zero,font=IntPtr.Zero,small=IntPtr.Zero,oldBitmap=IntPtr.Zero,oldFont=IntPtr.Zero;
        if(dc==IntPtr.Zero)throw new InvalidOperationException("Placeholder surface unavailable");
        try
        {
            BitmapInfo info=new(){Size=40,Width=(int)Width,Height=-(int)Height,Planes=1,BitCount=32};
            bitmap=CreateDIBSection(dc,ref info,0,out var pixels,IntPtr.Zero,0);
            font=CreateFontW(-30,0,0,0,600,0,0,0,1,0,0,4,0,"Segoe UI");
            small=CreateFontW(-21,0,0,0,400,0,0,0,1,0,0,4,0,"Segoe UI");
            if(bitmap==IntPtr.Zero||pixels==IntPtr.Zero||font==IntPtr.Zero||small==IntPtr.Zero)
                throw new InvalidOperationException("Placeholder text allocation failed");
            oldBitmap=SelectObject(dc,bitmap);oldFont=SelectObject(dc,font);
            if(!PatBlt(dc,0,0,(int)Width,(int)Height,0x42))throw new InvalidOperationException("Placeholder clear failed");
            SelectObject(dc,GetStockObject(19));SelectObject(dc,GetStockObject(18));
            SetDCPenColor(dc,Color(70,73,112));SetDCBrushColor(dc,Color(27,29,47));
            if(!RoundRect(dc,85,54,683,202,32,32))throw new InvalidOperationException("Placeholder panel failed");
            SetDCPenColor(dc,Color(144,150,255));SetDCBrushColor(dc,Color(144,150,255));
            RoundRect(dc,346,78,422,84,6,6);
            SetBkMode(dc,1);SetTextColor(dc,Color(242,243,255));
            Rect bounds=new(){Left=90,Top=93,Right=678,Bottom=139};
            if(DrawTextW(dc,title,-1,ref bounds,0x25)<=0)throw new InvalidOperationException("Placeholder title failed");
            SelectObject(dc,small);SetTextColor(dc,Color(184,185,204));
            bounds=new(){Left=90,Top=141,Right=678,Bottom=180};
            if(DrawTextW(dc,"Recording continues",-1,ref bounds,0x25)<=0||!GdiFlush())throw new InvalidOperationException("Placeholder subtitle failed");
            var data=(byte*)pixels;
            for(int i=3;i<Width*Height*4;i+=4)data[i]=255;
            var tex=((delegate* unmanaged[Cdecl]<uint,uint,int,uint,byte**,uint,IntPtr>)Export("gs_texture_create"))
                (Width,Height,5,1,&data,0);
            if(tex==IntPtr.Zero)throw new InvalidOperationException("Placeholder texture unavailable");
            return tex;
        }
        finally
        {
            if(oldFont!=IntPtr.Zero)SelectObject(dc,oldFont);
            if(oldBitmap!=IntPtr.Zero)SelectObject(dc,oldBitmap);
            DeleteDC(dc);
            if(bitmap!=IntPtr.Zero)DeleteObject(bitmap);
            if(font!=IntPtr.Zero)DeleteObject(font);
            if(small!=IntPtr.Zero)DeleteObject(small);
        }
    }
    private void Destroy(IntPtr p) { if(p!=IntPtr.Zero)((delegate* unmanaged[Cdecl]<IntPtr,void>)Export("gs_texture_destroy"))(p); }
    public void Dispose(){Destroy(_unavailable);Destroy(_minimized);}
    private static uint Color(uint r,uint g,uint b)=>r|(g<<8)|(b<<16);
    [StructLayout(LayoutKind.Sequential)]private struct BitmapInfo{public uint Size;public int Width,Height;public ushort Planes,BitCount;public uint Compression,SizeImage;public int XPels,YPels;public uint Colors,Important;}
    [StructLayout(LayoutKind.Sequential)]private struct Rect{public int Left,Top,Right,Bottom;}
    [DllImport("gdi32.dll")]private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")]private static extern IntPtr CreateDIBSection(IntPtr dc,ref BitmapInfo info,uint usage,out IntPtr pixels,IntPtr section,uint offset);
    [DllImport("gdi32.dll",CharSet=CharSet.Unicode)]private static extern IntPtr CreateFontW(int height,int width,int escapement,int orientation,int weight,uint italic,uint underline,uint strike,uint charset,uint precision,uint clip,uint quality,uint pitch,string face);
    [DllImport("gdi32.dll")]private static extern IntPtr SelectObject(IntPtr dc,IntPtr obj);
    [DllImport("gdi32.dll")]private static extern IntPtr GetStockObject(int index);
    [DllImport("gdi32.dll")]private static extern bool PatBlt(IntPtr dc,int x,int y,int w,int h,uint rop);
    [DllImport("gdi32.dll")]private static extern uint SetDCPenColor(IntPtr dc,uint color);
    [DllImport("gdi32.dll")]private static extern uint SetDCBrushColor(IntPtr dc,uint color);
    [DllImport("gdi32.dll")]private static extern bool RoundRect(IntPtr dc,int l,int t,int r,int b,int w,int h);
    [DllImport("gdi32.dll")]private static extern int SetBkMode(IntPtr dc,int mode);
    [DllImport("gdi32.dll")]private static extern uint SetTextColor(IntPtr dc,uint color);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int DrawTextW(IntPtr dc,string text,int length,ref Rect rect,uint format);
    [DllImport("gdi32.dll")]private static extern bool GdiFlush();
    [DllImport("gdi32.dll")]private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")]private static extern bool DeleteObject(IntPtr obj);
}
