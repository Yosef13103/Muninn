"""Run the pinned native test suite with owned-process boundaries and immutable evidence."""
import argparse, pathlib, sys, os, subprocess, json, psutil
import verify_backend as backend
import candidate_pin, reviewed_candidate
from verify_backend import profile_paths

HERE=pathlib.Path(__file__).resolve().parent
EXE=HERE/"bin/Release/net10.0-windows/MuninnNativeE2E.exe"
SDK=backend.ROOT/"4. Shared/SDK"
def run(args, logfile, timeout):
    env=os.environ.copy();env["DOTNET_ROOT"]=str(SDK);env["DOTNET_CLI_TELEMETRY_OPTOUT"]="1";env["PYTHONDONTWRITEBYTECODE"]="1"
    with logfile.open("x",encoding="utf8") as log:
        p=subprocess.Popen([str(x) for x in args],cwd=HERE,env=env,stdout=log,stderr=subprocess.STDOUT)
        try:return p.wait(timeout=timeout)
        except subprocess.TimeoutExpired:
            # Kill only descendants of this runner, never any existing preview.
            owner=psutil.Process(p.pid)
            children=owner.children(recursive=True)
            for child in reversed(children):
                try:child.terminate()
                except psutil.NoSuchProcess:pass
            _,alive=psutil.wait_procs(children,timeout=5)
            for child in alive:
                try:child.kill()
                except psutil.NoSuchProcess:pass
            p.kill();p.wait(timeout=10)
            raise RuntimeError("Owned test timed out; observed descendants stopped")
def main():
    parser=argparse.ArgumentParser()
    group=parser.add_mutually_exclusive_group(required=True)
    group.add_argument("--self-test",action="store_true")
    group.add_argument("--owned",action="store_true")
    group.add_argument("--offscreen-continuity",action="store_true")
    group.add_argument("--library-c18",action="store_true")
    group.add_argument("--observe-pid",type=int)
    group.add_argument("--verify",action="store_true")
    parser.add_argument("--allow-preview-window",action="store_true")
    parser.add_argument("--coexist-core21-pid",type=int)
    parser.add_argument("--coexist-installed-owner",nargs=3,metavar=("PID","SHA256","UTC_TICKS"))
    parser.add_argument("--authorized-semantic-navigation",action="store_true")
    parser.add_argument("--suite",choices=("full","smoke","focused"),default="full")
    parser.add_argument("--case",dest="case_id")
    parser.add_argument("--semantic-plan",type=pathlib.Path,help="Allowlisted semantic steps for an exclusive pinned preview")
    parser.add_argument("--evidence",required=True,type=pathlib.Path)
    parser.add_argument("--core",type=int,choices=(10,11,13,15,16,17,18,19,20,21,22,24,25,26,29,30,31,32,33,36,37,38),default=38)
    parser.add_argument("--parallel-semantic",action="store_true",help="Reviewed concurrent semantic-only focused run")
    parser.add_argument("--trace-resources",action="store_true",help="Exploratory process-only resource trace")
    parser.add_argument("--candidate",type=pathlib.Path,help="Reviewed candidate pin JSON inside Muninn")
    parser.add_argument("--reviewed-integrated-head")
    parser.add_argument("--strict-build-log",type=pathlib.Path)
    a=parser.parse_args()
    os.environ.pop("MUNINN_QA_SEMANTIC_PLAN",None)
    plan=None
    if a.semantic_plan or a.case_id=="agent.semantic-plan":
        if not (a.semantic_plan and a.owned and a.candidate and a.suite=="focused" and a.case_id=="agent.semantic-plan" and not a.parallel_semantic and not a.trace_resources):parser.error("Semantic plan needs --owned --allow-preview-window --candidate --suite focused --case agent.semantic-plan --semantic-plan")
        plan=candidate_pin.contained(a.semantic_plan,candidate_pin.EVIDENCE)
        if not plan.is_file() or plan.stat().st_size>16384:parser.error("Semantic plan must be a bounded file")
    if a.library_c18 and a.allow_preview_window:parser.error("C18 service route does not authorize a window")
    if a.case_id=="gallery.c18-services":parser.error("Use --library-c18; never ordinary visible preview")
    if a.case_id=="editor.offscreen-continuity":parser.error("Use --offscreen-continuity; never ordinary visible preview")
    pin,_,info=candidate_pin.load(a.candidate);os.environ[candidate_pin.ENV]=str(pin);backend.select_core(a.core);PACKAGE=backend.PACKAGE
    library_journey=a.owned and a.case_id in reviewed_candidate.LIBRARY_CASES
    new_gate=library_journey or a.offscreen_continuity or a.library_c18
    review=None
    os.environ.pop("MUNINN_QA_REVIEWED_INTEGRATED_HEAD",None)
    os.environ.pop("MUNINN_QA_PYTHON",None)
    if new_gate:
        if not a.candidate or a.parallel_semantic or a.trace_resources:
            parser.error("New H5 journeys require explicit pin and exclusive runtime; no resource trace")
        review=reviewed_candidate.verify_review(a.reviewed_integrated_head,info,PACKAGE,a.strict_build_log)
        os.environ["MUNINN_QA_REVIEWED_INTEGRATED_HEAD"]=review["head"]
        os.environ["MUNINN_QA_PYTHON"]=sys.executable
    elif a.reviewed_integrated_head or a.strict_build_log:
        parser.error("Review options are for new H5 journeys only")

    if a.observe_pid or a.coexist_core21_pid or a.coexist_installed_owner or a.authorized_semantic_navigation:parser.error("Owned disposable runs only")
    if a.case_id in ("concurrent.isolation-a","concurrent.isolation-b") and not a.parallel_semantic:parser.error("Isolation probes require parallel semantic mode")
    if a.parallel_semantic and (not a.owned or not a.candidate or a.suite!="focused" or a.case_id not in ("concurrent.isolation-a","concurrent.isolation-b") or a.trace_resources):parser.error("Parallel mode requires explicit pin and allowlisted focused semantic case; no tracing")
    if a.trace_resources and not a.owned:parser.error("Resource trace requires owned mode")
    os.environ["MUNINN_QA_RESOURCE_TRACE"]="1" if a.trace_resources else "0"
    if a.suite!="full" and not a.owned:parser.error("Scenario selection requires owned mode")
    if (a.suite=="focused")!=bool(a.case_id):parser.error("Focused suite requires exactly one --case")
    if a.owned and not a.allow_preview_window:parser.error("Owned mode requires --allow-preview-window")
    if a.coexist_core21_pid and (not a.owned or a.core<22):parser.error("Explicit Core21 coexistence requires owned Core22+")
    if a.coexist_installed_owner and (not a.owned or a.core<33 or a.coexist_core21_pid):parser.error("Installed owner coexistence requires owned Core33+, one exclusion")
    if a.authorized_semantic_navigation and not a.observe_pid:parser.error("Navigation flag requires existing PID")
    if not EXE.is_file():raise RuntimeError("Build NativeE2E.csproj first")
    e=candidate_pin.contained(a.evidence,candidate_pin.EVIDENCE,must_exist=False)
    if e.is_relative_to(PACKAGE):parser.error("Evidence inside pinned package")
    e.mkdir(parents=True,exist_ok=False)
    (e/"candidate.json").write_text(json.dumps(info,indent=2),encoding="utf8")
    if plan:
        payload=plan.read_bytes()
        if len(payload)>16384:raise ValueError("Semantic plan grew")
        copy=e/"semantic-plan.json"
        with copy.open("xb") as f:f.write(payload)
        os.environ["MUNINN_QA_SEMANTIC_PLAN"]=str(copy)
    if review:(e/"review.json").write_text(json.dumps(review,indent=2),encoding="utf8")
    # Record both runner binary and exact authored files independently of app pin.
    files={p.name:candidate_pin.sha(p) for p in HERE.iterdir() if p.is_file() and p.suffix in (".cs",".csproj",".py",".json",".md")}
    files.update({"c18-harness/"+n:candidate_pin.sha(HERE/"c18-harness"/n) for n in ("Program.cs","ServiceCases.cs","C18.csproj")})
    runner={"head":subprocess.check_output(["git","-C",str(HERE),"rev-parse","HEAD"],text=True).strip(),"binarySha256":candidate_pin.sha(EXE),"dllSha256":candidate_pin.sha(EXE.with_suffix(".dll")),"sourceFiles":files}
    if a.offscreen_continuity:runner.update(offscreenFixtureOracle=1,offscreenSplitterOracle=1)
    (e/"runner.json").write_text(json.dumps(runner,indent=2),encoding="utf8")
    profile=None
    if a.owned:
        cmd=[EXE,"--owned-core10",e/"owned","--allow-preview-window"]
        if a.coexist_core21_pid:cmd+=["--coexist-core21-pid",str(a.coexist_core21_pid)]
        if a.coexist_installed_owner:cmd+=["--coexist-installed-owner",*a.coexist_installed_owner]
    elif a.observe_pid:
        p=psutil.Process(a.observe_pid)
        if pathlib.Path(p.exe()).resolve()!=(PACKAGE/"bin/Muninn.exe").resolve() or "--native-preview" not in p.cmdline() or "--native-preview-test" in p.cmdline():
            raise RuntimeError("Not the pinned normal Core10 preview")
        profile=p.environ().get("MUNINN_DATA_DIR")
        if not profile:raise RuntimeError("No explicit disposable profile")
        profile_paths(profile)
        cmd=[EXE,"--observe-core10",str(p.pid),profile]
        if a.authorized_semantic_navigation:cmd.append("--authorized-semantic-navigation")
    elif a.library_c18:cmd=[EXE,"--owned-c18-services",e/"owned"]
    elif a.offscreen_continuity:cmd=[EXE,"--owned-offscreen-h5",e/"owned"]
    else:cmd=[EXE,"--self-test" if a.self_test else "--verify-core10"]
    if a.owned:cmd=[cmd[0],"--suite",a.suite,*([a.case_id] if a.case_id else []),*cmd[1:]]
    if a.parallel_semantic:cmd=[cmd[0],"--parallel-semantic",*cmd[1:]]
    cmd=[cmd[0],"--core",str(a.core),*cmd[1:]]
    code=run(cmd,e/"ui.jsonl",960 if a.library_c18 else 600 if library_journey or a.offscreen_continuity or a.owned and a.suite=="full" else 480 if a.owned and a.case_id=="performance.native-retention" else 300 if a.owned else 120)
    if code:
        if a.offscreen_continuity:
            # A failed producer is never a pass. Preserve additional diagnostic
            # evidence, while retaining the original process exit and raw result.
            try:
                from verify_offscreen_h5 import diagnose_clock_bracket_failure
                result=e/"owned/result.json"
                if result.is_file():
                    diagnosis=diagnose_clock_bracket_failure(json.loads(result.read_text(encoding="utf-8-sig")))
                    if diagnosis is not None:
                        diagnosis["resultSha256"]=candidate_pin.sha(result)
                        with (e/"clock-bracket-failure.json").open("x",encoding="utf8") as f:
                            json.dump(diagnosis,f,indent=2)
            except Exception as ex:
                print(json.dumps({"clockBracketDiagnosticError":str(ex)}),file=sys.stderr)
        return code
    if a.library_c18:
        return run([sys.executable,HERE/"verify_c18_services.py","--run",e,"--out",e/"c18-proof.json"],e/"c18-oracle.log",180)
    if new_gate:
        script="verify_library_h5.py" if library_journey else "verify_offscreen_h5.py"
        return run([sys.executable,HERE/script,"--run",e,"--out",e/"h5-proof.json"],e/"h5-oracle.log",90)
    if a.owned:
        args=[sys.executable,HERE/"verify_probes.py","--run",e,"--out",e/"requirements.json"]
        code=run(args,e/"requirement-oracle.log",180 if a.case_id=="editor.v3-parts" else 45)
        if code:return code
    if a.parallel_semantic and a.case_id in ("concurrent.isolation-a","concurrent.isolation-b"):
        return run([sys.executable,HERE/"verify_concurrent.py","--run",e,"--out",e/"concurrent.json"],e/"concurrent-oracle.log",45)
    if a.owned and a.suite!="full":
        # The existing full oracle requires one watcher, one trash and one export
        # probe. Focused evidence must never inherit full-run backend acceptance.
        return 0
    if a.owned:
        args=[sys.executable,HERE/"verify_backend.py","--core",str(a.core),"--owned-result",e/"owned"]
        if a.core>=24:
            events=[json.loads(l) for l in (e/"ui.jsonl").read_text(encoding="utf8").splitlines()]
            probes=[x["data"]["prefix"] for x in events if x.get("kind")=="pass" and x.get("data",{}).get("test")=="GalleryWatcher"]
            if len(probes)!=1:raise RuntimeError("Missing or ambiguous successful watcher probe")
            args.extend(["--watcher-probe",probes[0]])
        return run(args,e/"backend.json",45)
    if profile:return run([sys.executable,HERE/"verify_backend.py","--core",str(a.core),"--baseline-profile",profile],e/"backend.json",30)
    return 0
if __name__=="__main__":
    try:sys.exit(main())
    except Exception as ex:print(json.dumps({"error":str(ex)}),file=sys.stderr);sys.exit(1)
