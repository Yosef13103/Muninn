using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using QuickClip.Discovery;

namespace QuickClip.NativeUi;

/// <summary>Profile-scoped artwork overrides, bounded frozen decoded images, no execution or network lookup.</summary>
internal sealed class NativeGameArtwork
{
    private const int Capacity=96,MaxImageBytes=16*1024*1024;
    private readonly string documentPath;
    private readonly bool sessionOnly;
    private readonly object gate=new();
    private readonly SemaphoreSlim decodeGate=new(2);
    private Dictionary<string,string> overrides;
    private bool readable=true;
    private readonly Dictionary<string,LinkedListNode<(string Key,BitmapSource Image)>> cache=new(StringComparer.Ordinal);
    private readonly LinkedList<(string Key,BitmapSource Image)> lru=new();
    private readonly string[] steamRoots;
    internal NativeGameArtwork(string settingsDirectory,bool sessionOnly)
    {
        documentPath=Path.Combine(settingsDirectory,"native-game-artwork-v1.json");
        this.sessionOnly=sessionOnly;
        overrides=Load();
        steamRoots=SteamRoots().Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToArray();
    }
    private Dictionary<string,string> Load()
    {
        try
        {
            using var stream=new FileStream(documentPath,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(stream.Length>1024*1024)throw new IOException("Artwork override document exceeds limit.");
            var doc=JsonSerializer.Deserialize<Dictionary<string,string>>(stream);
            if(doc==null||doc.Count>4096||doc.Any(x=>string.IsNullOrWhiteSpace(x.Key)||x.Key.Length>512||!AllowedExtension(x.Value)))throw new IOException("Invalid artwork override document.");
            return new(doc,StringComparer.Ordinal);
        }
        catch(FileNotFoundException){return new(StringComparer.Ordinal);}
        catch(DirectoryNotFoundException){return new(StringComparer.Ordinal);}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException){readable=false;return new(StringComparer.Ordinal);}
    }
    internal bool HasOverride(CatalogEntry entry){lock(gate)return Override(entry)!=null;}
    private string? Override(CatalogEntry entry)
    {
        if(overrides.TryGetValue(entry.Id,out var direct))return direct;
        var candidates=entry.AliasIds.Where(overrides.ContainsKey).Select(id=>overrides[id]).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        return candidates.Length==1?candidates[0]:null;
    }
    internal async Task SetAsync(CatalogEntry entry,string? path,CancellationToken ct)
    {
        if(path!=null)
        {
            if(!AllowedExtension(path)||SafeFile(path)==null)throw new IOException("Choose a supported ordinary local image, icon, executable or shortcut.");
            if(await GetFileAsync(path,64,ct)==null)throw new IOException("No usable image or icon found in selected file.");
        }
        ct.ThrowIfCancellationRequested();
        lock(gate)
        {
            if(!readable)throw new IOException("Artwork override document is invalid or inaccessible; it was not overwritten.");
            var next=new Dictionary<string,string>(overrides,StringComparer.Ordinal);
            if(path==null){next.Remove(entry.Id);foreach(var alias in entry.AliasIds)next.Remove(alias);}
            else next[entry.Id]=path;
            if(next.Count>4096)throw new IOException("Artwork override limit reached.");
            if(!sessionOnly)
            {
                var bytes=JsonSerializer.SerializeToUtf8Bytes(next);
                if(bytes.Length>1024*1024)throw new IOException("Artwork override document exceeds limit.");
                Directory.CreateDirectory(Path.GetDirectoryName(documentPath)!);
                var temporary=documentPath+"."+Guid.NewGuid().ToString("N")+".tmp";bool made=false;
                try
                {
                    using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){made=true;stream.Write(bytes);stream.Flush(true);}
                    File.Move(temporary,documentPath,true);made=false;
                }
                finally{if(made)try{File.Delete(temporary);}catch(IOException){}catch(UnauthorizedAccessException){}}
            }
            overrides=next;
        }
    }
    internal async Task<ImageSource?> GetAsync(CatalogEntry entry,int pixels,CancellationToken ct)
    {
        string? custom;lock(gate)custom=Override(entry);
        var paths=await Task.Run(()=>CandidatePaths(entry,custom,ct),ct).ConfigureAwait(false);
        foreach(var path in paths)
        {
            ct.ThrowIfCancellationRequested();
            var image=await GetFileAsync(path,pixels,ct).ConfigureAwait(false);
            if(image!=null)return image;
        }
        return null;
    }
    private string[] CandidatePaths(CatalogEntry entry,string? custom,CancellationToken ct)
    {
        var paths=new List<string>();
        if(custom!=null)paths.Add(custom);
        // Steam stores artwork locally. Other launchers may supply an explicit icon
        // path through a custom override; never crawl entire installation trees.
        foreach(var id in entry.AliasIds.Prepend(entry.Id).Where(s=>s.StartsWith("steam:",StringComparison.Ordinal)).Take(3))
        {
            if(!uint.TryParse(id.AsSpan(6),out var appId))continue;
            foreach(var root in steamRoots)
            {
                var cacheDir=Path.Combine(root,"appcache","librarycache");
                foreach(var file in new[]{"_header.jpg","_library_600x900.jpg","_logo.png"})paths.Add(Path.Combine(cacheDir,appId+file));
                var gameDir=Path.Combine(cacheDir,appId.ToString(System.Globalization.CultureInfo.InvariantCulture));
                if(SafeDirectory(gameDir))
                {
                    foreach(var file in new[]{"header.jpg","library_600x900.jpg","logo.png","icon.jpg"})paths.Add(Path.Combine(gameDir,file));
                    try{foreach(var child in Directory.EnumerateDirectories(gameDir).Take(12).Where(SafeDirectory))foreach(var file in new[]{"header.jpg","library_600x900.jpg","logo.png","icon.jpg"})paths.Add(Path.Combine(child,file));}catch(IOException){}catch(UnauthorizedAccessException){}
                }
            }
        }
        // GOG offline installers place an icon named for the product ID in its install root.
        // Probe only exact catalogue identities and bounded local roots.
        foreach(var id in entry.AliasIds.Prepend(entry.Id).Where(s=>s.StartsWith("gog:",StringComparison.Ordinal)).Take(3))
        {
            if(!long.TryParse(id.AsSpan(4),System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var productId)||productId<=0)continue;
            foreach(var root in entry.InstallDirectories.Take(4).Where(SafeDirectory))
                paths.Add(Path.Combine(root,"goggame-"+productId.ToString(System.Globalization.CultureInfo.InvariantCulture)+".ico"));
        }
        paths.AddRange((entry.RendererExecutables??entry.Executables).Take(12));
        paths.AddRange(entry.Executables.Take(12));
        foreach(var root in entry.InstallDirectories.Take(4))
        {
            if(CatalogPaths.SafeLeaf(entry.Name))paths.Add(Path.Combine(root,entry.Name+".lnk"));
        }
        ct.ThrowIfCancellationRequested();
        return paths.Distinct(StringComparer.OrdinalIgnoreCase).Take(220).ToArray();
    }
    private static bool AllowedExtension(string? path)=>path!=null&&Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp" or ".ico" or ".exe" or ".lnk";
    private static string? SafePath(string? value,bool directory)
    {
        try
        {
            var path=CatalogPaths.LocalPath(value);if(path==null)return null;
            var root=Path.GetPathRoot(path)!;
            if(new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.CDRom))return null;
            var parts=path[root.Length..].Split(Path.DirectorySeparatorChar,StringSplitOptions.RemoveEmptyEntries);
            var current=root;
            for(int i=0;i<parts.Length;i++)
            {
                current=Path.Combine(current,parts[i]);var attrs=File.GetAttributes(current);
                if((attrs&FileAttributes.ReparsePoint)!=0||((attrs&FileAttributes.Directory)!=0)!=(i<parts.Length-1||directory))return null;
            }
            if(parts.Length==0&&!directory)return null;
            return path;
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){return null;}
    }
    private static string? SafeFile(string? value)=>SafePath(value,false);
    private static bool SafeDirectory(string? value)=>SafePath(value,true)!=null;
    private static IEnumerable<string> SteamRoots()
    {
        foreach(var (hive,keyName) in new[]{(Registry.CurrentUser,@"Software\Valve\Steam"),(Registry.LocalMachine,@"Software\WOW6432Node\Valve\Steam"),(Registry.LocalMachine,@"Software\Valve\Steam")})
        {
            string? candidate=null;
            try{using var key=hive.OpenSubKey(keyName);candidate=(key?.GetValue("SteamPath")??key?.GetValue("InstallPath")) as string;}catch(UnauthorizedAccessException){}catch(System.Security.SecurityException){}
            if(SafePath(candidate,true) is {} path)yield return path;
        }
        var conventional=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"Steam");
        if(SafePath(conventional,true) is {} found)yield return found;
    }
    private async Task<BitmapSource?> GetFileAsync(string path,int pixels,CancellationToken ct)
    {
        pixels=Math.Clamp(pixels,24,320);
        await decodeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(()=>
            {
                ct.ThrowIfCancellationRequested();
                var local=SafeFile(path);if(local==null||!AllowedExtension(local))return null;
                var info=new FileInfo(local);var ext=info.Extension.ToLowerInvariant();
                // Resolve shortcut on each explicit access: shortcut icon target can change independently.
                if(ext==".lnk")return DecodeShortcut(local,pixels);
                var key=local.ToUpperInvariant()+"|"+info.Length+"|"+info.LastWriteTimeUtc.Ticks+"|"+pixels;
                lock(gate)if(cache.TryGetValue(key,out var node)){lru.Remove(node);lru.AddFirst(node);return node.Value.Image;}
                var image=ext==".exe"?Extract(local,0,pixels):DecodeImage(local,pixels);
                if(image==null)return null;
                ct.ThrowIfCancellationRequested();
                lock(gate)
                {
                    if(cache.TryGetValue(key,out var old)){lru.Remove(old);cache.Remove(key);}
                    cache[key]=lru.AddFirst((key,image));
                    while(cache.Count>Capacity||lru.Sum(n=>(long)n.Image.PixelWidth*n.Image.PixelHeight)>4_000_000){var last=lru.Last!;cache.Remove(last.Value.Key);lru.RemoveLast();}
                }
                return image;
            },ct).ConfigureAwait(false);
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException or COMException or System.Security.SecurityException){return null;}
        finally{decodeGate.Release();}
    }
    private static BitmapSource? DecodeImage(string path,int pixels)
    {
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if(stream.Length<=0||stream.Length>MaxImageBytes)return null;
        var decoder=BitmapDecoder.Create(stream,BitmapCreateOptions.DelayCreation|BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.None);
        if(decoder.Frames.Count==0||decoder.Frames.Count>256)return null;
        var frame=decoder.Frames.OrderBy(f=>Math.Abs(Math.Max(f.PixelWidth,f.PixelHeight)-pixels)).First();
        int w=frame.PixelWidth,h=frame.PixelHeight;
        if(w<=0||h<=0||w>8192||h>8192||(long)w*h>32_000_000)return null;
        if(Path.GetExtension(path).Equals(".ico",StringComparison.OrdinalIgnoreCase))
        {
            var ratio=Math.Min(1d,(double)pixels/Math.Max(w,h));
            var transformed=new TransformedBitmap(frame,new ScaleTransform(ratio,ratio));
            var copy=new WriteableBitmap(transformed);copy.Freeze();return copy;
        }
        stream.Position=0;
        var image=new BitmapImage();image.BeginInit();image.StreamSource=stream;image.CacheOption=BitmapCacheOption.OnLoad;image.CreateOptions=BitmapCreateOptions.PreservePixelFormat;
        if(w>=h)image.DecodePixelWidth=Math.Min(w,pixels);else image.DecodePixelHeight=Math.Min(h,pixels);
        image.EndInit();image.Freeze();return image;
    }
    private static BitmapSource? Extract(string path,int index,int pixels)
    {
        IntPtr[] large=new IntPtr[1],small=new IntPtr[1];
        try
        {
            if(ExtractIconEx(path,index,large,small,1)==0)return null;
            var handle=pixels<=32&&small[0]!=IntPtr.Zero?small[0]:large[0]!=IntPtr.Zero?large[0]:small[0];
            if(handle==IntPtr.Zero)return null;
            var image=Imaging.CreateBitmapSourceFromHIcon(handle,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
            var ratio=Math.Min(1d,(double)pixels/Math.Max(image.PixelWidth,image.PixelHeight));
            BitmapSource result=ratio<1?new TransformedBitmap(image,new ScaleTransform(ratio,ratio)):image;
            result.Freeze();return result;
        }
        finally{if(large[0]!=IntPtr.Zero)DestroyIcon(large[0]);if(small[0]!=IntPtr.Zero&&small[0]!=large[0])DestroyIcon(small[0]);}
    }
    private static BitmapSource? DecodeShortcut(string path,int pixels)
    {
        // Read stored icon location only; never Resolve, invoke shell or launch target.
        var link=(IShellLinkW)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"),true)!)!;
        try
        {
            ((IPersistFile)link).Load(path,0);
            var icon=new StringBuilder(32768);link.GetIconLocation(icon,icon.Capacity,out int index);
            if(SafeFile(Environment.ExpandEnvironmentVariables(icon.ToString())) is {} local)
            {
                var ext=Path.GetExtension(local).ToLowerInvariant();
                var found=ext is ".exe" or ".dll"?Extract(local,index,pixels):AllowedExtension(local)&&ext!=".lnk"?DecodeImage(local,pixels):null;
                if(found!=null)return found;
            }
        }
        finally{Marshal.FinalReleaseComObject(link);}
        var target=ManualGameInput.Read(path).Executable;
        return SafeFile(target) is {} exe?Extract(exe,0,pixels):null;
    }
    [DllImport("shell32.dll",EntryPoint="ExtractIconExW",CharSet=CharSet.Unicode)]private static extern uint ExtractIconEx(string file,int index,[Out]IntPtr[] large,[Out]IntPtr[] small,uint count);
    [DllImport("user32.dll")]private static extern bool DestroyIcon(IntPtr handle);
    [ComImport,Guid("000214F9-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out,MarshalAs(UnmanagedType.LPWStr)]StringBuilder path,int max,IntPtr data,uint flags);
        void GetIDList(out IntPtr list);void SetIDList(IntPtr list);
        void GetDescription([Out,MarshalAs(UnmanagedType.LPWStr)]StringBuilder text,int max);void SetDescription([MarshalAs(UnmanagedType.LPWStr)]string text);
        void GetWorkingDirectory([Out,MarshalAs(UnmanagedType.LPWStr)]StringBuilder text,int max);void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)]string text);
        void GetArguments([Out,MarshalAs(UnmanagedType.LPWStr)]StringBuilder text,int max);void SetArguments([MarshalAs(UnmanagedType.LPWStr)]string text);
        void GetHotkey(out short key);void SetHotkey(short key);void GetShowCmd(out int command);void SetShowCmd(int command);
        void GetIconLocation([Out,MarshalAs(UnmanagedType.LPWStr)]StringBuilder path,int max,out int index);
    }
}
