"""Owned supervisor child: build against the reviewed package, run service-only cases.
Never run directly, and never use a dirty donor package. No app windows/capture.
"""
import argparse,json,os,shutil,subprocess,sys,time,uuid
from pathlib import Path
import psutil
import candidate_pin as pin
import reviewed_candidate as review
from verify_library_h5 import require,load

HERE=Path(__file__).resolve().parent
SDK=pin.ROOT/"4. Shared/SDK"
DONOR=pin.EVIDENCE/"library-games-20261129/wave8-source-pin.json"
DONOR_SHA="6613BAE49B0B9824DA5B9ED174C55C3497A3A0ACFF331BDD27B31FBE69B983EA"
SOURCE_NAMES=("Program.cs","ServiceCases.cs","C18.csproj")

def write(path,obj):
    with path.open("x",encoding="utf8") as f:json.dump(obj,f,indent=2)
def inventory(package,manifest):
    files={}
    for item in manifest["files"]:
        rel=Path(item["path"]);p=pin.contained(package/"bin"/rel,package/"bin")
        require(rel not in files and pin.sha(p)==item["sha256"],"Package binary hash drift: "+str(rel))
        files[rel]=item["sha256"]
    require(len(files)==74,"Unreviewed package file count")
    return files

def launch(args,cwd,env,log,expected,timeout):
    started=time.time()
    with log.open("x",encoding="utf8") as f:
        p=subprocess.Popen([str(x) for x in args],cwd=cwd,env=env,stdout=f,stderr=subprocess.STDOUT)
        try:code=p.wait(timeout=timeout)
        except subprocess.TimeoutExpired:
            children=psutil.Process(p.pid).children(recursive=True)
            for c in reversed(children):
                try:c.kill()
                except psutil.NoSuchProcess:pass
            p.kill();p.wait(timeout=10)
            raise RuntimeError("C18 owned child timeout; first failure retained")
    result=dict(pid=p.pid,exit=code,expectedExit=expected,elapsedSeconds=time.time()-started,logSha256=pin.sha(log))
    write(log.with_suffix(".exit.json"),result)
    require(code==expected,"C18 child exit mismatch: "+str(log))
    return result

def run(out):
    out=pin.contained(out,pin.EVIDENCE,False);run=out.parent
    require(not out.exists(),"Fresh C18 evidence required")
    parent=psutil.Process(os.getpid()).parent()
    runner=load(run/"runner.json")
    exe=HERE/"bin/Release/net10.0-windows/MuninnNativeE2E.exe"
    require(parent is not None and str(parent.pid)==os.environ.get("MUNINN_QA_C18_SUPERVISOR_PID") and Path(parent.exe())==exe and pin.sha(exe)==runner["binarySha256"] and pin.sha(exe.with_suffix(".dll"))==runner["dllSha256"],"C18 must be child of exact owned runner")
    _,package,info=pin.load(run/"candidate.json")
    require(info["head"]==os.environ.get("MUNINN_QA_REVIEWED_INTEGRATED_HEAD"),"Reviewed pin mismatch")
    reviewed=load(run/"review.json")
    require(review.verify_review(info["head"],info,package,Path(reviewed["buildLog"]))==reviewed,"Clean integrated review changed before service launch")
    require(not out.is_relative_to(package),"Evidence inside immutable package")
    require(pin.sha(DONOR)==DONOR_SHA,"Historical Library source-pin drift")
    manifest=load(package/"manifest.json");files=inventory(package,manifest)
    out.mkdir();cases=pin.contained(pin.ROOT/"5. Data/Fixtures"/("c18-"+uuid.uuid4().hex),pin.ROOT/"5. Data/Fixtures",False);cases.mkdir();build=out/"build";build.mkdir();runtime=out/"bin";runtime.mkdir()
    for rel,digest in files.items():
        dest=pin.contained(runtime/rel,runtime,False);dest.parent.mkdir(parents=True,exist_ok=True)
        shutil.copyfile(package/"bin"/rel,dest)
        require(pin.sha(dest)==digest,"Copied package binary drift")
    source_files={}
    for name in SOURCE_NAMES:
        src=pin.contained(HERE/"c18-harness"/name,HERE)
        digest=pin.sha(src);require(runner["sourceFiles"]["c18-harness/"+name]==digest,"Harness source changed after runner pin")
        shutil.copyfile(src,build/name);source_files[name]=digest
    env=os.environ.copy()
    for k in ("QUICKCLIP_PERSONAL_DATA_DIR","MUNINN_DATA_DIR","QUICKCLIP_TEST_CAPTURE","QUICKCLIP_TEST_PROCESS_LOOPBACK","QUICKCLIP_TEST_OBS_GAME_BRIDGE","QUICKCLIP_TEST_OBS_HOST","QUICKCLIP_TEST_RECYCLE_BIN","QUICKCLIP_TEST_NOTIFICATION_WINDOW","QUICKCLIP_TEST_FRONTEND_WINDOWS","QUICKCLIP_TEST_SHARING_WINDOWS","QUICKCLIP_TEST_DIAGNOSTIC_BENCHMARK","QUICKCLIP_TEST_DISCOVERY_SYMLINK"):env.pop(k,None)
    # Existing short contained runner build temp; no first-use certificate or network restore.
    temp=pin.contained(pin.EVIDENCE/"qa-e2e-20261129/build-temp",pin.EVIDENCE)
    env.update(DOTNET_ROOT=str(SDK),DOTNET_CLI_HOME=str(temp/"cli"),NUGET_PACKAGES=str(temp/"packages"),TEMP=str(temp),TMP=str(temp),DOTNET_GENERATE_ASPNET_CERTIFICATE="false",DOTNET_CLI_TELEMETRY_OPTOUT="1",DOTNET_SKIP_FIRST_TIME_EXPERIENCE="1",MSBUILDDISABLENODEREUSE="1",QUICKCLIP_DEV_DIAGNOSTICS="0")
    sdk=SDK/"dotnet.exe"
    build_result=launch([sdk,"build",build/"C18.csproj","-c","Release","-warnaserror","-nodeReuse:false",f"-p:PackageBin={runtime}",f"-p:RestoreSources={pin.ROOT/'4. Shared/NuGet'}"],build,env,out/"build.log",0,120)
    harness=build/"bin/Release/net10.0-windows/QuickClip.Tests.dll"
    target=runtime/harness.name;require(not target.exists(),"Harness collides with package")
    shutil.copyfile(harness,target);harness_sha=pin.sha(target)
    app_sha=files[Path("Muninn.dll")]
    write(out/"service-pin.json",dict(sourceHead=info["head"],manifestSha256=info["manifestSha256"],historicalLibraryPinSha256=DONOR_SHA,appSha256=app_sha,harnessSha256=harness_sha,harnessSources=source_files,build=build_result,supervisorPid=parent.pid,fixtureRoot=str(cases),scope="service-only; no application UI or capture"))
    cmd=[sdk,"exec","--depsfile",runtime/"Muninn.deps.json","--runtimeconfig",runtime/"Muninn.runtimeconfig.json",target]
    def phase(mode,d,*extra,expected=0):
        require(pin.sha(runtime/"Muninn.dll")==app_sha and pin.sha(target)==harness_sha,"Service runtime binary drift")
        case_env=dict(env,MUNINN_DATA_DIR=str(d/"profile"),MUNINN_QA_C18_ROOT=str(cases),MUNINN_QA_C18_APP_SHA=app_sha)
        return launch([*cmd,mode,d,*extra],runtime,case_env,out/(d.name+"-"+mode+".log"),expected,240 if mode in ("montage","overlap") else 120)
    result=[]
    for restore in ("false","true"):
        for boundary in range(4):
            d=cases/f"w9-restart-{restore}-{boundary}"
            before=phase("interrupt",d,restore,str(boundary),expected=91)
            after=phase("reopen",d)
            result.append(dict(case=d.name,before=before,after=after,expectedSha256=pin.sha(d/"expected.json"),resultSha256=pin.sha(d/"result.json")))
    for name in ("montage","overlap"):
        d=cases/name;p=phase(name,d)
        result.append(dict(case=name,run=p,resultSha256=pin.sha(d/"result.json")))
    d=cases/"trash-v5"
    before=phase("trash-interrupt",d,expected=91)
    after=phase("trash-reopen",d)
    result.append(dict(case=d.name,before=before,after=after,expectedSha256=pin.sha(d/"expected.json"),resultSha256=pin.sha(d/"result.json")))
    require(all(pin.sha(runtime/rel)==digest for rel,digest in files.items()),"Package copy changed during service cases")
    write(out/"service-result.json",dict(matrixVersion=2,cases=result,sourceHead=info["head"],appSha256=app_sha,harnessSha256=harness_sha,fixtureRoot=str(cases),physicalInput=False,capture=False))
    print(json.dumps(dict(kind="c18_service_complete",cases=len(result),appSha256=app_sha,harnessSha256=harness_sha)))

if __name__=="__main__":
    p=argparse.ArgumentParser();p.add_argument("--owned",required=True,type=Path);a=p.parse_args()
    try:run(a.owned)
    except Exception as exc:print(json.dumps(dict(kind="c18_primary_failure",error=str(exc))),file=sys.stderr);sys.exit(1)
