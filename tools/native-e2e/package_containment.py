"""Package the already strictly tested containment build; never mutate donor binaries."""
import hashlib,json,shutil,subprocess
from pathlib import Path
HERE=Path(__file__).resolve().parent
ROOT=next(p for p in HERE.parents if (p/"WORKSPACE.md").is_file())
SOURCE=ROOT/"3. Branches/muninn-qa-containment"
HEAD="0d3a1354742b7b78e16f99428c3e3cf850c00f51"
OLD=ROOT/"6. Research/Native-Frontend-20261128/Evidence/native-core-preview-38"
E=ROOT/"7. Evidence/qa-e2e-20261129"
PKG=E/"qa-containment-0d3a135"
LOG=ROOT/"7. Evidence/qa-containment-strict-20261129/strict-test.log"
LAUNCHER=ROOT/"6. Research/ChatGPT-Project-20261129/Local-Only/Launch-NativeCore-38-Contained.ps1"
def require(x,msg):
    if not x: raise RuntimeError(msg)
def sha(p):
    with p.open("rb") as f:return hashlib.file_digest(f,"sha256").hexdigest().upper()
def git(*args):return subprocess.check_output(["git","-C",str(SOURCE),*args],text=True).strip()
def ordinary(p):
    require(not p.is_symlink() and not p.is_junction(),f"Reparse path {p}")
def inventory(root):
    for p in (root,*root.parents): ordinary(p)
    result={}
    for p in root.rglob("*"):
        ordinary(p)
        if p.is_file():result[str(p.relative_to(root))]=dict(path=str(p.relative_to(root)),sha256=sha(p),bytes=p.stat().st_size)
    return result
def main():
    require(git("rev-parse","HEAD")==HEAD and not git("status","--porcelain"),"Containment checkout drift")
    require(sha(LOG)=="D438117B4B3AC4985102EEAE50B4E9E07D1EA4695AFBCE1BFF33410C8DBE6BA6","Build log mismatch")
    require(sha(OLD/"manifest.json")=="100285C0D2821AA6DA63C5C81903454C30D4241F8962D54EBC2CA9C74EA2C114","Historical manifest mismatch")
    require(sha(LAUNCHER)=="0FE163E078E374BEC5429837605F53BD3AE2CC887709C54DC1667B10F5569212","Launcher template mismatch")
    old=json.loads((OLD/"manifest.json").read_text(encoding="utf-8-sig"))
    src=SOURCE/"src/QuickClip/bin/Release/net10.0-windows"
    bins=inventory(src); seeds=inventory(OLD/"fixtures")
    require(len(bins)==74 and len(seeds)==8,"Unexpected package counts")
    require(bins["Muninn.dll"]["sha256"]=="4F4613EA68B805A4ED6600E95B2D294258868D287A68DF042DD90B9A4774E8B5","App binary drift")
    require(bins["QuickClipCapture.dll"]["sha256"]=="28D9C74A646A689E50447CCAAD9F78B0F09C11AB37D72148DCF8F31EE0F02A6D","Capture binary drift")
    require({str(Path(x["path"])):x["sha256"] for x in old["fixtures"]}=={k:v["sha256"] for k,v in seeds.items()},"Seed drift")
    PKG.mkdir(exist_ok=False)
    shutil.copytree(src,PKG/"bin")
    shutil.copytree(OLD/"fixtures",PKG/"fixtures")
    require(inventory(PKG/"bin")==bins and inventory(PKG/"fixtures")==seeds,"Copied package drift")
    m=dict(head=HEAD,buildLogSha256=sha(LOG),files=list(bins.values()),fixtures=[dict(v,path=k.replace("\\","/")) for k,v in seeds.items()])
    manifest=PKG/"manifest.json"
    manifest.write_text(json.dumps(m,indent=2),encoding="utf8")
    template=LAUNCHER.read_text(encoding="utf-8-sig")
    # Relative package location; derive workspace by climbing from this known evidence layout.
    template=template.replace("$root='"+str(OLD)+"'","$root=$PSScriptRoot\n$workspace=(Get-Item -LiteralPath $root).Parent.Parent.Parent.FullName")
    require("$root=$PSScriptRoot" in template,"Launcher template changed")
    template=template.replace("100285C0D2821AA6DA63C5C81903454C30D4241F8962D54EBC2CA9C74EA2C114",sha(manifest))
    for sub in ("5. Data\\Fixtures\\Media","5. Data\\Fixtures","4. Shared\\SDK"):
        template=template.replace("'"+str(ROOT/sub)+"'","(Join-Path $workspace '"+sub+"')")
    # Never expose this launcher as an independent runtime entry point; runner owns process.
    template=template.replace("$ErrorActionPreference='Stop'","$ErrorActionPreference='Stop'\nif(!$VerifyOnly -and !$PrepareOnly){throw 'Use the owned QA runner.'}")
    launcher=PKG/"Prepare-Contained.ps1"
    launcher.write_text(template,encoding="utf8")
    print(json.dumps(dict(package=str(PKG),head=HEAD,manifest=sha(manifest),launcher=sha(launcher),binaries=len(bins),fixtures=len(seeds))))
if __name__=="__main__":main()
