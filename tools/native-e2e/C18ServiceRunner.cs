using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace MuninnE2E;

// Service-only supervisor. Same existing exclusive runtime and per-worktree build
// lock, held across all restart phases. No UI, recorder or capture session.
internal static class C18ServiceRunner
{
    internal static int Run(string outdir)
    {
        LibraryHandsOnProbe.RequireReview();
        outdir=CandidatePin.Contained(outdir,Path.Combine(Core10.Workspace,"7. Evidence"),false);
        Check.That(!Directory.Exists(outdir)&&!File.Exists(outdir)&&!outdir.StartsWith(Core10.Package+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"Fresh C18 evidence required outside package");
        Core10.VerifyPackage();
        string here=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..",".."));
        CandidatePin.Contained(here,Path.Combine(Core10.Workspace,"3. Branches"));
        string work=Path.GetFullPath(Path.Combine(here,"..",".."));
        string key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(work.ToUpperInvariant())));
        string locks=Path.Combine(Core10.Workspace,"4. Shared","Locks");
        using var build=File.Open(CandidatePin.Contained(Path.Combine(locks,key+".lock"),locks,false),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        using var admission=RuntimeAdmission.Acquire(false);
        admission.EndNonAppAdmission();
        string python=Environment.GetEnvironmentVariable("MUNINN_QA_PYTHON")??throw new InvalidOperationException("Reviewed Python launcher required");
        string helper=CandidatePin.Contained(Path.Combine(here,"run_c18_services.py"),here);
        Check.Log("c18_supervisor",new{pid=Environment.ProcessId,sourceHead=Core10.SourceSha,physicalInput=false,capture=false,buildLock=key});
        using var child=Core10.Start(python,["-B",helper,"--owned",outdir],here,s=>{
            s.RedirectStandardOutput=true;s.RedirectStandardError=true;s.CreateNoWindow=true;
            s.Environment["MUNINN_QA_C18_SUPERVISOR_PID"]=Environment.ProcessId.ToString();
        });
        try
        {
            var stdout=child.StandardOutput.ReadToEndAsync();var stderr=child.StandardError.ReadToEndAsync();
            Check.That(child.WaitForExit(900000),"C18 service supervisor timed out");
            Console.Write(stdout.Result);Console.Error.Write(stderr.Result);
            Check.That(child.ExitCode==0,"C18 service run failed; evidence retained");
            return 0;
        }
        finally{if(!child.HasExited)Core10.StopOwned(child);}
    }
}
