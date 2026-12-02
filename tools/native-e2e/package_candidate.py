"""Copy a reviewed, strictly built clean checkout to a new contained preview package.
Run in the feature/integration owner's transaction, after its strict build.
The supplied log hash and two core binary hashes must come from that build.
No build, launch, release or promotion is performed by this command.
"""
import argparse,json,shutil,subprocess
from pathlib import Path
import candidate_pin as pins
from package_containment import OLD,LAUNCHER,inventory,require,sha

def main():
    p=argparse.ArgumentParser()
    p.add_argument("--checkout",required=True,type=Path)
    p.add_argument("--head",required=True)
    p.add_argument("--build-log",required=True,type=Path)
    p.add_argument("--build-log-sha",required=True)
    p.add_argument("--app-sha",required=True)
    p.add_argument("--capture-sha",required=True)
    p.add_argument("--output",required=True,type=Path)
    a=p.parse_args()
    w=pins.contained(a.checkout,pins.ROOT/"3. Branches")
    out=pins.contained(a.output,pins.EVIDENCE,False)
    log=pins.contained(a.build_log,pins.EVIDENCE)
    def git(*args):return subprocess.check_output(["git","-C",str(w),*args],text=True).strip()
    require(Path(git("rev-parse","--show-toplevel"))==w and git("rev-parse","HEAD")==a.head and not git("status","--porcelain"),"Checkout/head drift")
    require(sha(log)==a.build_log_sha,"Build log mismatch")
    require(sha(OLD/"manifest.json")=="100285C0D2821AA6DA63C5C81903454C30D4241F8962D54EBC2CA9C74EA2C114","Historical fixture manifest mismatch")
    require(sha(LAUNCHER)=="0FE163E078E374BEC5429837605F53BD3AE2CC887709C54DC1667B10F5569212","Launcher template mismatch")
    old=json.loads((OLD/"manifest.json").read_text(encoding="utf-8-sig"))
    src=w/"src/QuickClip/bin/Release/net10.0-windows"
    bins=inventory(src); seeds=inventory(OLD/"fixtures")
    require(len(bins)==74 and len(seeds)==8,"Unexpected package counts; review changed dependencies")
    require(bins["Muninn.dll"]["sha256"]==a.app_sha and bins["QuickClipCapture.dll"]["sha256"]==a.capture_sha,"Build output drift")
    require({str(Path(x["path"])):x["sha256"] for x in old["fixtures"]}=={k:v["sha256"] for k,v in seeds.items()},"Seed drift")
    out.mkdir(exist_ok=False)
    shutil.copytree(src,out/"bin")
    shutil.copytree(OLD/"fixtures",out/"fixtures")
    require(inventory(out/"bin")==bins and inventory(out/"fixtures")==seeds,"Copy integrity failure")
    require(git("rev-parse","HEAD")==a.head and not git("status","--porcelain"),"Source drift while packaging")
    manifest=out/"manifest.json"
    m=dict(head=a.head,buildLogSha256=sha(log),files=[bins[k] for k in sorted(bins)],fixtures=[dict(seeds[k],path=k.replace("\\","/")) for k in sorted(seeds)])
    manifest.write_text(json.dumps(m,indent=2),encoding="utf8")
    s=LAUNCHER.read_text(encoding="utf-8-sig")
    s=s.replace("$root='"+str(OLD)+"'","$root=$PSScriptRoot\n$parent=Get-Item -LiteralPath $root\nwhile($parent -and !(Test-Path -LiteralPath (Join-Path $parent.FullName 'WORKSPACE.md'))){$parent=$parent.Parent}\nif(!$parent){throw 'Workspace not found'}\n$workspace=$parent.FullName")
    require("$root=$PSScriptRoot" in s,"Launcher template changed")
    s=s.replace("100285C0D2821AA6DA63C5C81903454C30D4241F8962D54EBC2CA9C74EA2C114",sha(manifest))
    for sub in ("5. Data\\Fixtures\\Media","5. Data\\Fixtures","4. Shared\\SDK"):
        s=s.replace("'"+str(pins.ROOT/sub)+"'","(Join-Path $workspace '"+sub+"')")
    s=s.replace("$ErrorActionPreference='Stop'","$ErrorActionPreference='Stop'\nif(!$VerifyOnly -and !$PrepareOnly){throw 'Use the owned QA runner.'}")
    # Check ancestors before any fixture writes (runner performs the same check).
    s=s.replace("$id=[Guid]::NewGuid().ToString('N')","foreach($base in @((Join-Path $workspace '5. Data\\Fixtures'),(Join-Path $workspace '5. Data\\Fixtures\\Media'))){for($d=Get-Item -LiteralPath $base;$d;$d=$d.Parent){if($d.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unsafe fixture ancestor'}}}\n$id=[Guid]::NewGuid().ToString('N')")
    launcher=out/"Prepare-Contained.ps1";launcher.write_text(s,encoding="utf8")
    pin=dict(schema=1,package=out.relative_to(pins.ROOT).as_posix(),head=a.head,manifestSha256=sha(manifest),launcherSha256=sha(launcher))
    (out/"candidate.json").write_text(json.dumps(pin,indent=2),encoding="utf8")
    print(json.dumps(pin))
if __name__=="__main__":main()
