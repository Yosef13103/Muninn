"""Explicit overlay-qualification package: verified HEAD plus exact binary patch and
untracked-source manifest, strictly built payload and archived Core38 seed fixtures.
Never presented as a historical exact-pin or clean-integrated candidate."""
import argparse,collections,json,os,re,shutil,subprocess
from pathlib import Path
from candidate_pin import ROOT,EVIDENCE,active_checkout,contained
from package_containment import require,sha,inventory
KIND="overlay-qualification"
SNAPSHOT=ROOT/"5. Data/Snapshots/Retired-Root-Fixtures-20261129"
SEEDS=(".quickclip-sources/shared-fixture.mkv","Practice Arena/Ultrawide sweep.mp4","Practice-2026-11-27.mp4",
       "Training Lab/Color calibration.mp4","Training Lab/Portrait framing.mp4","Vertical-2026-11-26.mp4","fixture-a.mp4","fixture-b.mp4")
RELEASE="src/QuickClip/bin/Release/net10.0-windows"
LAUNCHER=r"""param([switch]$VerifyOnly,[switch]$PrepareOnly,[switch]$Qualification)
$ErrorActionPreference='Stop'
if(!$VerifyOnly -and !$PrepareOnly){throw 'Use the owned QA runner.'}
Set-StrictMode -Version 3
# Overlay qualification package; disposable fixtures only. Never a historical exact pin.
$root=$PSScriptRoot
$workspace=$root
while($workspace -and !(Test-Path -LiteralPath (Join-Path $workspace 'WORKSPACE.md') -PathType Leaf)){$workspace=Split-Path -Parent $workspace}
if(!$workspace){throw 'Muninn workspace not found'}
function Assert-Ordinary([string]$path){for($p=$path;$p;$p=Split-Path -Parent $p){if((Get-Item -LiteralPath $p -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw "Reparse path: $p"}}}
# .NET hashing: script-module cmdlets such as Get-FileHash do not autoload when a PowerShell 7 parent leaks PSModulePath.
function Get-Sha256([string]$path){$s=[Security.Cryptography.SHA256]::Create();$f=[IO.File]::OpenRead($path);try{[BitConverter]::ToString($s.ComputeHash($f)).Replace('-','')}finally{$f.Dispose();$s.Dispose()}}
$manifestPath=Join-Path $root 'manifest.json'
if((Get-Sha256 $manifestPath) -cne '__MANIFEST_SHA256__'){throw 'Manifest hash mismatch'}
$manifest=[IO.File]::ReadAllText($manifestPath)|ConvertFrom-Json
if($manifest.sourceKind -cne 'overlay-qualification'){throw 'Not an overlay qualification package'}
$fixtures=Join-Path $root 'fixtures'
Assert-Ordinary $fixtures
if(@(Get-ChildItem -LiteralPath $fixtures -Recurse -Force|Where-Object{$_.Attributes -band [IO.FileAttributes]::ReparsePoint}).Count){throw 'Reparse point in fixtures'}
if(@(Get-ChildItem -LiteralPath $fixtures -Recurse -File -Force).Count -ne @($manifest.fixtures).Count){throw 'Fixture count mismatch'}
foreach($f in $manifest.fixtures){if((Get-Sha256 (Join-Path $fixtures ($f.path -replace '/','\'))) -cne $f.sha256){throw "Fixture hash mismatch: $($f.path)"}}
if($VerifyOnly){'Verified overlay qualification package.';return}
$fixtureRoot=Join-Path $workspace '5. Data\Fixtures'
$mediaRoot=Join-Path $fixtureRoot 'Media'
Assert-Ordinary $fixtureRoot;Assert-Ordinary $mediaRoot
$name='native-core-preview-'+[guid]::NewGuid().ToString('N')
$disposable=Join-Path $fixtureRoot $name
$media=Join-Path $mediaRoot $name
if((Test-Path -LiteralPath $disposable) -or (Test-Path -LiteralPath $media)){throw 'Disposable profile collision'}
[IO.Directory]::CreateDirectory((Join-Path $disposable 'settings'))|Out-Null
[IO.Directory]::CreateDirectory($media)|Out-Null
[IO.File]::WriteAllText((Join-Path $disposable 'native-preview.marker'),'muninn-native-disposable-v1')
[IO.File]::WriteAllText((Join-Path $disposable 'settings\settings.json'),'{"RecordingEnabled":false,"CheckForUpdates":false,"ClipsFolder":'+(ConvertTo-Json $media)+',"AdditionalClipSources":[]}')
foreach($f in $manifest.fixtures){
    $rel=$f.path -replace '/','\'
    $to=Join-Path $media $rel
    [IO.Directory]::CreateDirectory((Split-Path -Parent $to))|Out-Null
    [IO.File]::Copy((Join-Path $fixtures $rel),$to)
    if((Get-Sha256 $to) -cne $f.sha256){throw "Seed copy mismatch: $($f.path)"}
}
# Shared replay manifest bound to this profile's exact pool file identity, as the archived Core38 fixtures were.
Add-Type -TypeDefinition @'
using System;using System.IO;using System.Runtime.InteropServices;using Microsoft.Win32.SafeHandles;
public static class MuninnOverlayFileId{
    [StructLayout(LayoutKind.Sequential)] private struct Info{public ulong Volume;public ulong Low;public ulong High;}
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool GetFileInformationByHandleEx(SafeFileHandle h,int c,out Info i,int s);
    public static string Read(string path){
        using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){
            Info i;
            if(!GetFileInformationByHandleEx(f.SafeFileHandle,18,out i,24)||(i.Low==0&&i.High==0))throw new IOException("No file identity");
            return i.Volume.ToString("X16")+":"+i.Low.ToString("X16")+i.High.ToString("X16");
        }
    }
}
'@
$pool=Join-Path $media '.quickclip-sources\shared-fixture.mkv'
$file=Get-Item -LiteralPath $pool -Force
$slice=[ordered]@{Source=[guid]::NewGuid().ToString();RelativePath='.quickclip-sources/shared-fixture.mkv';Identity=[MuninnOverlayFileId]::Read($pool);
    CreatedTicks=$file.CreationTimeUtc.Ticks;ModifiedTicks=$file.LastWriteTimeUtc.Ticks;Bytes=$file.Length;
    SourceFirstUs=0;SourceLastUs=3000000;FirstUs=0;LastUs=3000000;Width=640;Height=360}
$replay=[ordered]@{Version=1;Id=[guid]::NewGuid().ToString();Session=[guid]::NewGuid().ToString();Epoch=1;
    CapturedAt=[DateTimeOffset]::UtcNow.ToString('o');Game='Synthetic shared replay';FirstUs=0;LastUs=3000000;IsCombined=$false;Slices=@($slice)}
[IO.File]::WriteAllText((Join-Path $media 'Shared replay.qclip'),(ConvertTo-Json $replay -Depth 4))
"Disposable profile: $disposable"
"Disposable media: $media"
"""

def git(at,*args,binary=False):
    out=subprocess.check_output(["git","-C",str(at),"-c","core.quotePath=false",*args])
    return out if binary else out.decode("utf-8").strip()

def source_state(work,head):
    require(git(work,"rev-parse","HEAD")==head,"Checkout HEAD drift")
    patch=git(work,"diff","--binary","HEAD",binary=True)
    untracked=[]
    for rel in sorted(x for x in git(work,"ls-files","--others","--exclude-standard","-z",binary=True).decode("utf-8").split("\0") if x):
        p=contained(work/rel,work)
        require(p.is_file(),"Untracked source is not a file "+rel)
        untracked.append(dict(path=rel,sha256=sha(p),bytes=p.stat().st_size))
    dirty=[x for x in git(work,"diff","--name-only","HEAD","-z",binary=True).decode("utf-8").split("\0") if x]
    return patch,untracked,dirty

def seed_rows():
    m=json.loads((SNAPSHOT/"manifest.json").read_text(encoding="utf-8-sig"))
    dirs=collections.defaultdict(dict)
    for r in m["files"]:
        d,rel=r["original"].split("\\",1)
        if re.fullmatch("native-core-preview-[a-f0-9]{32}",d):dirs[d][rel.replace("\\","/")]=r
    signatures=collections.Counter(tuple((s,rows[s]["sha256"],rows[s]["bytes"],rows[s]["mtime_ns"]) for s in SEEDS) for rows in dirs.values() if all(s in rows for s in SEEDS))
    require(len(signatures)==1,"Archived Core38 seed sets disagree")
    (signature,count),=signatures.items()
    return signature,count,sha(SNAPSHOT/"manifest.json")

def main():
    a=argparse.ArgumentParser()
    a.add_argument("--checkout",required=True);a.add_argument("--head",required=True)
    a.add_argument("--build-log",required=True);a.add_argument("--output",required=True)
    o=a.parse_args()
    require(re.fullmatch("[0-9a-f]{40}",o.head),"Invalid head")
    work=active_checkout(o.checkout)
    out=contained(o.output,EVIDENCE,must_exist=False)
    pin=out.with_name(out.name+".pin.json")
    require(not out.exists() and not pin.exists(),"New package directory required")
    log=contained(o.build_log,EVIDENCE)
    text=log.read_text(encoding="utf-8-sig")
    require("Build succeeded." in text and re.search(r"^\s*0 Error\(s\)\s*$",text,re.M) and str(work/RELEASE.replace("/","\\")/"Muninn.dll") in text,"Build log is not a successful build of this checkout")
    key=re.fullmatch(r"Native cache (?:HIT|MISS) ([A-F0-9]{64})",next(l for l in text.splitlines() if l.startswith("Native cache ")))
    require(key,"Build log lacks native cache key")
    patch,untracked,dirty=source_state(work,o.head)
    built=log.stat().st_mtime_ns
    stale=[r for r in dirty+[u["path"] for u in untracked] if r.startswith("src/") and (work/r).exists() and (work/r).stat().st_mtime_ns>built]
    require(not stale,"Source changed after the strict build: "+", ".join(stale))
    release=work/RELEASE
    bins={k:v for k,v in inventory(release).items() if Path(k).parts[0]!="win-x64"}
    excluded=sum(1 for p in (release/"win-x64").rglob("*") if p.is_file()) if (release/"win-x64").exists() else 0
    require(bins["Muninn.dll"]["sha256"]==sha(work/"src/QuickClip/obj/Release/net10.0-windows/Muninn.dll"),"Release payload is not the latest compiled app")
    native=ROOT/"4. Shared/NativeCache"/key.group(1)
    require(bins["QuickClipCapture.dll"]["sha256"]==sha(native/"QuickClipCapture.dll")==(native/"sha256.txt").read_text().strip()==sha(work/"src/QuickClip.Capture/bin/QuickClipCapture.dll"),"Native payload differs from the build's cache entry")
    for need in ("Muninn.exe","ffmpeg\\ffmpeg.exe","ffmpeg\\ffprobe.exe","libmpv-2.dll"):require(need in bins,"Missing payload "+need)
    signature,consensus,snapshot_sha=seed_rows()
    out.mkdir(parents=False)
    shutil.copytree(release,out/"bin",ignore=lambda d,names:["win-x64"] if Path(d)==release else [])
    seeds={}
    for rel,digest,size,mtime in signature:
        dst=out/"fixtures"/rel
        dst.parent.mkdir(parents=True,exist_ok=True)
        shutil.copyfile(contained(SNAPSHOT/"blobs"/digest,SNAPSHOT),dst)
        os.utime(dst,ns=(mtime,mtime))
        require(sha(dst)==digest.upper() and dst.stat().st_size==size,"Archived seed blob mismatch "+rel)
        seeds[rel]=dict(path=rel,sha256=digest.upper(),bytes=size)
    require(inventory(out/"bin")==bins and {k.replace("\\","/"):v["sha256"] for k,v in inventory(out/"fixtures").items()}=={k:v["sha256"] for k,v in seeds.items()},"Copied package drift")
    src=out/"source";src.mkdir()
    (src/"head.patch").write_bytes(patch)
    for u in untracked:
        dst=src/"untracked"/u["path"];dst.parent.mkdir(parents=True,exist_ok=True);shutil.copyfile(work/u["path"],dst)
        require(sha(dst)==u["sha256"],"Untracked copy drift "+u["path"])
    state=dict(head=o.head,patch=dict(path="source/head.patch",sha256=sha(src/"head.patch"),bytes=len(patch)),untracked=untracked,dirty=sorted(dirty))
    (src/"state.json").write_text(json.dumps(state,indent=2),encoding="utf-8")
    m=dict(head=o.head,sourceKind=KIND,sourcePinSha256=sha(src/"state.json"),buildLogSha256=sha(log),nativeCacheKey=key.group(1),
           excluded=dict(path="win-x64",files=excluded,reason="package.ps1 RID intermediate; not part of the framework-dependent payload"),
           seedSource=dict(snapshot=SNAPSHOT.relative_to(ROOT).as_posix(),manifestSha256=snapshot_sha,archivedCore38Profiles=consensus,
                           generated="Shared replay.qclip per disposable profile (file identity bound)"),
           files=sorted(bins.values(),key=lambda r:r["path"].lower()),fixtures=sorted(seeds.values(),key=lambda r:r["path"]))
    manifest=out/"manifest.json"
    manifest.write_text(json.dumps(m,indent=2),encoding="utf-8")
    launcher=out/"Prepare-Contained.ps1"
    launcher.write_text(LAUNCHER.replace("__MANIFEST_SHA256__",sha(manifest)),encoding="utf-8")
    # Fail closed if the source overlay moved while packaging.
    after=source_state(work,o.head)
    require(after[0]==patch and after[1]==untracked,"Source overlay drifted during packaging")
    data=dict(schema=1,package=out.relative_to(ROOT).as_posix(),head=o.head,manifestSha256=sha(manifest),launcherSha256=sha(launcher),
              sourceKind=KIND,sourcePinSha256=m["sourcePinSha256"])
    pin.write_text(json.dumps(data,indent=2),encoding="utf-8")
    print(json.dumps(dict(data,pin=str(pin),binaries=len(bins),fixtures=len(seeds),excludedWinX64=excluded,untracked=len(untracked),dirty=len(dirty))))
if __name__=="__main__":main()
