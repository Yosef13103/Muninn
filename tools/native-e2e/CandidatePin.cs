using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MuninnE2E;

// A candidate pin is operator-supplied and reviewed; it never discovers or
// accepts the newest build automatically. The app SHA is distinct from runner SHA.
internal sealed record CandidatePin(string Package,string Head,string ManifestSha,string LauncherSha)
{
    internal static string FindWorkspace()
    {
        for(var d=new DirectoryInfo(AppContext.BaseDirectory);d!=null;d=d.Parent)
            if(File.Exists(Path.Combine(d.FullName,"WORKSPACE.md")))return d.FullName;
        throw new InvalidOperationException("Muninn workspace not found");
    }
    internal static string Contained(string path,string parent,bool exists=true)
    {
        string full=Path.GetFullPath(path);
        Check.That(full.StartsWith(Path.TrimEndingDirectorySeparator(parent)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"Path outside owned scope");
        for(string? p=full;p!=null;p=Path.GetDirectoryName(p))
        {
            try{Check.That((File.GetAttributes(p)&FileAttributes.ReparsePoint)==0,"Reparse path: "+p);}
            catch(FileNotFoundException) when(!exists){}
            catch(DirectoryNotFoundException) when(!exists){}
        }
        if(exists)Check.That(File.Exists(full)||Directory.Exists(full),"Missing path: "+full);
        return full;
    }
    internal static CandidatePin Load()
    {
        string root=FindWorkspace();
        string pin=Contained(Environment.GetEnvironmentVariable("MUNINN_QA_PIN")??Path.Combine(AppContext.BaseDirectory,"candidate-default.json"),root);
        using var d=JsonDocument.Parse(File.ReadAllText(pin));var o=d.RootElement;
        string head=o.GetProperty("head").GetString()!, manifest=o.GetProperty("manifestSha256").GetString()!, launcher=o.GetProperty("launcherSha256").GetString()!;
        Check.That(o.GetProperty("schema").GetInt32()==1&&Regex.IsMatch(head,"^[0-9a-f]{40}$")&&Regex.IsMatch(manifest,"^[A-F0-9]{64}$")&&Regex.IsMatch(launcher,"^[A-F0-9]{64}$"),"Invalid candidate pin");
        string rel=o.GetProperty("package").GetString()!;
        Check.That(!Path.IsPathRooted(rel)&&!rel.Split('/','\\').Contains(".."),"Package must be workspace-relative");
        string package=Contained(Path.Combine(root,rel),Path.Combine(root,"7. Evidence"));
        var m=Contained(Path.Combine(package,"manifest.json"),package);
        var l=Contained(Path.Combine(package,"Prepare-Contained.ps1"),package);
        Check.That(Core10.Sha(m)==manifest&&Core10.Sha(l)==launcher,"Candidate pin mismatch");
        using var doc=JsonDocument.Parse(File.ReadAllText(m));
        Check.That(doc.RootElement.GetProperty("head").GetString()==head,"Manifest/source mismatch");
        return new(package,head,manifest,launcher);
    }
}
