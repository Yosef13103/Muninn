"""Audit every observed xUnit skip against the exact source checkout.

No opt-in test is enabled here. A skip is not a passing test.
"""
import argparse, collections, json, re, subprocess
from pathlib import Path
import candidate_pin as pin

GATES={
 "QUICKCLIP_TEST_CAPTURE":("capture-hardware",["R-01","S-03"],"Explicit isolated capture lease, synthetic source, hardware and decoded output."),
 "QUICKCLIP_TEST_PROCESS_LOOPBACK":("capture-hardware",["R-01","S-04"],"Isolated generated process audio, compatible OS and explicit capture lease."),
 "QUICKCLIP_TEST_OBS_GAME_BRIDGE":("capture-hardware",["R-01"],"Isolated synthetic game texture, capture lease, pinned OBS runtime."),
 "QUICKCLIP_TEST_OBS_HOST":("obs-host",["R-01","R-02"],"Review exact child host and pinned OBS runtime; private isolated process test, no desktop capture."),
 "QUICKCLIP_TEST_OWNED_WINDOW":("capture-hardware",["R-01"],"Explicit capture lease, exact generated HWND and fresh contained output; native diagnostic, not the automatic game route."),
 "QUICKCLIP_TEST_OWNED_DESKTOP":("capture-hardware",["R-01","R-03"],"Explicit capture lease, authorized stationary display, generated window and tone children; gapless replay and stalled-display retirement."),
 "MUNINN_TEST_LIVE_AV_SYNC":("capture-hardware",["R-01","S-04"],"Idle physical display, Personal non-default data root and generated A/V and tone processes; decoded stems compared with fixture logs."),
 "MUNINN_TEST_GENERATED_HARDWARE":("capture-performance",["R-01","R-03"],"Exact owned synthetic window and pinned benchmark lab; hardware route calibration, no display capture."),
 "MUNINN_TEST_GODOT_MATRIX":("capture-performance",["R-01","R-03"],"Pinned independent Godot fixture window and native timing; no display capture, physical input or audio endpoint."),
 "MUNINN_TEST_GODOT_NATIVE_TIMING":("capture-performance",["R-01","R-03"],"Pinned independent Godot fixture window and native timing; no display capture, physical input or audio endpoint."),
 "MUNINN_TEST_OBS_HOOK_FOCUS":("capture-hardware",["R-01","R-02"],"Exact owned independent game fixture, pinned OBS hook and settled title identity; idle unlocked desktop."),
 "MUNINN_TEST_TRAY_DESKTOP":("window",["R-02"],"Isolated desktop for opening and restoring the tray window."),
 "MUNINN_TEST_CROSS_VOLUME":("physical-archive",["R-01","R-03"],"Disposable folder on a separate volume for staging selection and verification."),
 "MUNINN_TEST_PHYSICAL_SELECTED":("physical-archive",["R-01","R-03"],"Authorized SSD staging and HDD archive roots on separate volumes with disk counters and decoded output."),
 "MUNINN_TEST_PHYSICAL_ARCHIVE":("physical-archive",["R-01","R-03"],"Explicit physical destination authorization: real SSD-to-HDD placement and decode. Same-volume contained runs (MUNINN_PHYSICAL_ARCHIVE_CONTAINED=1) label their limits and are not an SSD-to-HDD measurement."),
 "MUNINN_TEST_PHYSICAL_ARCHIVE_KILL":("physical-archive",["R-01","R-03"],"Physical archive placement interrupted by a killed process; needs the same explicit destination authorization and manual runner."),
 "MUNINN_TEST_PHYSICAL_ARCHIVE_RESUME":("physical-archive",["R-01","R-03"],"New-process recovery after the killed placement; physical destination authorization and the manual runner."),
 "MUNINN_TEST_PHYSICAL_ARCHIVE_VERIFY":("physical-archive",["R-01","R-03"],"Decoded audio/video verification of recovered physical archive clips; physical destination authorization and the manual runner."),
 "MUNINN_TEST_OBS_OFFSETS_HELPER":("obs-host",["R-01","R-02"],"Bundled OBS offsets helper in this session: hidden 2x2 window and throwaway D3D9/D3D10 devices; no game, hook, file or setting."),
 "QUICKCLIP_TEST_OWNED_CAPTURE_PERF":("capture-performance",["R-01","R-03"],"Exclusive runtime lease, pinned native DLL, HEVC NVENC and quiet host; generated HWND only, not whole-application performance."),
 "QUICKCLIP_TEST_OBS_LAYOUT":("obs-host",["R-01","R-02"],"Pinned OBS runtime in a private child host; source-free mkdir layout diagnostic, no module, target or capture."),
 "QUICKCLIP_TEST_OBS_MODULE_LOCAL_INIT":("obs-host",["R-01","R-02"],"Exact pinned host/runtime, isolated graphical fixture and module-local initialization; no capture target."),
 "QUICKCLIP_TEST_BUNDLED_OBS_BASELINE":("capture-hardware",["R-01","R-03"],"Exclusive admission and runtime lease, pinned generated D3D11 window and authorized display; decoded recording required."),
 "QUICKCLIP_TEST_OWNER_PORTAL_OBS":("capture-hardware",["R-01"],"Exclusive admission and runtime lease, exact owned window, pinned OBS host and actual recording probe."),
 "QUICKCLIP_TEST_OWNER_PORTAL_MEMORY":("capture-performance",["R-01","R-03","R-05"],"Exclusive admission and runtime lease, generated portal window, controlled OBS preview/recording cycles and resource measurements."),
 "QUICKCLIP_TEST_WGC_REFERENCE_MEMORY":("capture-performance",["R-01","R-03","R-05"],"Exclusive admission and runtime lease, generated WGC source, replay and memory recovery under controlled workload."),
 "QUICKCLIP_TEST_STARTUP_REGISTRY":("registry",["S-01","R-02"],"Explicit permission for an isolated disposable HKCU test key. Never target the Windows Run key."),
 "QUICKCLIP_TEST_RECYCLE_BIN":("recycle-bin",["C-13","C-14"],"Explicit disposition and authorized Windows Recycle Bin fixture operation; no owner data."),
 "QUICKCLIP_TEST_DISCOVERY_SYMLINK":("reparse",["GM-10","R-04","G0-06"],"Contained disposable link target and existing Windows link privilege; no privilege/system change."),
 "QUICKCLIP_TEST_NOTIFICATION_WINDOW":("window",["S-08"],"Explicit isolated window/visual lease; verify fixture notification only."),
 "QUICKCLIP_TEST_FRONTEND_WINDOWS":("window",["R-02","S-07","S-08","A-02"],"Explicit isolated window/physical lease; verify original UI workflow applicability."),
 "QUICKCLIP_TEST_SHARING_WINDOWS":("window",["E-15","S-09"],"Explicit isolated window/physical lease and disposable profile."),
 "QUICKCLIP_TEST_DIAGNOSTIC_BENCHMARK":("diagnostics-benchmark",["R-03","R-02"],"Isolated profile and controlled host load; synthetic producer only, not application performance."),
 "VoiceFixtureFact":("voice-fixtures",["R-02","S-08"],"Pinned ONNX models and synthetic WAV fixtures; eval data for VoiceEvalFixtureTests; no private microphone."),
 "VoiceBundledFact":("voice-packaging",["R-04","R-02"],"Build with pinned bundled models and license texts; packaging qualification, no microphone."),
}
# Ordinary Facts that return before their assertions when a prerequisite is
# absent. xUnit counts them as PASSED, so they never appear in the skip total.
# Reviewed at d4804cd; a listing is not evidence that the test body executed.
CONDITIONAL_PASSES={
 "AppVolumeTests.Cached_notification_survives_temporary_STA_and_subscriber_failure":"STA initialization is asserted, but without a render session the mixer notification assertions do not run.",
 "AppVolumeTests.Level_and_mute_reach_the_mixer_and_mixer_changes_are_reported":"No render endpoint/session: no mixer assertion runs.",
 "AppVolumeTests.Apps_with_audio_are_listed":"No render endpoint/session: no assertion runs.",
 "AppVolumeTests.Preview_audio_is_listed_as_QuickClip_in_the_mixer":"No render endpoint/session: no assertion runs.",
 "CaptureEngineTests.Display_dimensions_use_physical_source_modes_and_report_all_apis":"No native capture DLL: live display assertions do not run.",
 "ClipFeedbackTests.Opt_in_chime_plays_on_an_active_render_endpoint":"QUICKCLIP_TEST_CHIME_OUTPUT unset: plays nothing, should be an explicit opt-in skip.",
 "CustomNotificationSoundTests.Bundled_pcm_can_be_decoded_as_custom_audio_without_writing_a_conversion_file":"No FFmpeg: no decode runs.",
 "NativeSharedRangeTests.Native_range_includes_previous_IDR_and_all_four_audio_video_stems":"No native capture DLL: no assertion runs.",
 "NativeSharedRangeTests.Native_range_respects_exclusive_after_end_bound_and_source_clear":"No native capture DLL: no assertion runs.",
 "NativeSharedRangeTests.Native_empty_or_inverted_range_cannot_become_a_source":"No native capture DLL: no assertion runs.",
 "SharedReplayExporterTests.Real_FFmpeg_two_resolution_two_audio_source_export_decodes_and_keeps_stems":"No FFmpeg: no export or decode runs.",
 "VoiceTapNativeTests.Without_a_recording_there_is_no_tap_to_open":"No native capture DLL: no assertion runs.",
 "WebmOverlayAnimationTests.Bundled_ffmpeg_decodes_a_real_alpha_webm_without_losing_transparency":"No FFmpeg/FFprobe: no decode runs.",
}
SKIP=re.compile(r"^\s{2}Skipped (?:Muninn|QuickClip)\.Tests\.(\w+)\.(\w+)(?:\([^\r\n]*\))?\s+\[.*\]\s*$",re.M)
GATE=re.compile(r'^\s*\[(?:(?:OptInFact|OptInTheory)\("([A-Z0-9_]+)"|(CaptureTheory|DesktopFact|VoiceFixtureFact|VoiceBundledFact)\b|((?:Fact|Theory)\(.*\bSkip\s*=))')
CLASS=re.compile(r"^\s*(?:(?:public|internal|private|file|sealed|static|abstract|partial)\s+)*class\s+(\w+)")
METHOD=re.compile(r"\bpublic\s+[^=;(]*?\b(\w+)\s*\(")
GUARD=re.compile(r"^\s*if\s*\((.*)\)\s*return;")
PREREQUISITE=re.compile(r"GetEnvironmentVariable|\.IsAvailable\b|\bDeps\.FF|\bAppVolume\.|\b(?:ffmpeg|encoder|monitor)\s*==\s*null")
TEST=re.compile(r"^\s*\[(?:Fact|Theory|OptInFact|OptInTheory|CaptureTheory|DesktopFact|VoiceFixtureFact|VoiceBundledFact)\b")

def indent(line):return len(line)-len(line.lstrip())

def owner_class(lines,i):
    # Nested helper classes are at least as deep as the member that follows.
    for line in reversed(lines[:i]):
        m=CLASS.match(line)
        if m and indent(line)<indent(lines[i]):return m.group(1)
    raise ValueError("Test declaration outside a class")

def gated(sources):
    """Every opt-in declaration, bound only to its own attribute block."""
    rows=[]
    for path,source in sources:
        lines=source.splitlines()
        for i,line in enumerate(lines):
            m=GATE.match(line)
            if not m:continue
            gate=m.group(1) or m.group(2) or "Fact(Skip)"
            if gate=="CaptureTheory":gate="QUICKCLIP_TEST_CAPTURE"
            if gate=="DesktopFact":gate="MUNINN_TEST_TRAY_DESKTOP"
            for j in range(i,len(lines)):
                text=lines[j].strip()
                method=METHOD.search(lines[j]) if j==i or not text.startswith(("[","//")) else None
                if method:break
                if j>i and text and not text.startswith(("[","//")):
                    raise ValueError(f"Gate without a test method: {path}:{i+1}")
            else:raise ValueError(f"Gate without a test method: {path}:{i+1}")
            rows.append(dict(test=owner_class(lines,i)+"."+method.group(1),source=str(path),line=j+1,gate=gate))
    return rows

def conditional_passes(sources):
    """Top-level prerequisite returns in test methods. A heuristic over single-line
    guards, not a call graph: nested guards and helper methods are not inspected."""
    rows=[]
    for path,source in sources:
        lines=source.splitlines()
        for i,line in enumerate(lines):
            m=GUARD.match(line)
            if not m or not PREREQUISITE.search(m.group(1)):continue
            j=i-1
            while j>=0 and (not lines[j].strip() or lines[j].strip()=="{" or indent(lines[j])>=indent(line)):j-=1
            method=METHOD.search(lines[j]) if j>=0 else None
            if not method:continue
            k=j-1
            while k>=0 and lines[k].strip().startswith(("[","//")) and not TEST.match(lines[k]):k-=1
            if k<0 or not TEST.match(lines[k]):continue
            enforced=".IsAvailable" in m.group(1) and any("QUICKCLIP_CI" in x for x in lines[j:i])
            test=owner_class(lines,j)+"."+method.group(1)
            rows.append(dict(test=test,source=str(path),line=i+1,condition=m.group(1),gated=bool(GATE.match(lines[k])),
                             strictCiEnforced=enforced,reason=CONDITIONAL_PASSES.get(test),disposition="not-evidence"))
    return rows

def classify(raw,sources):
    summary=re.findall(r"^\s*(Passed|Failed)!\s*-\s*Failed:\s*(\d+),\s*Passed:\s*(\d+),\s*Skipped:\s*(\d+),\s*Total:\s*(\d+)",raw,re.M)
    if len(summary)!=1:raise ValueError("Expected one completed test summary")
    outcome,*counts=summary[0]
    failed,passed,skipped,total=map(int,counts)
    if total<=0 or failed+passed+skipped!=total or (outcome=="Passed")!=(failed==0):
        raise ValueError("Inconsistent test summary")
    matches=list(SKIP.finditer(raw))
    if len(matches)!=skipped:raise ValueError(f"Skip display count {len(matches)} != summary {skipped}; inspect TRX")
    declared=gated(sources);rows=[]
    unknown=sorted({d["gate"] for d in declared}-GATES.keys())
    if unknown:raise ValueError("Unknown declared skip gates: "+str(unknown))
    if len({d["test"] for d in declared})!=len(declared):raise ValueError("Ambiguous gated source declarations")
    if len({m.group(0).strip().rsplit(" [",1)[0] for m in matches})!=len(matches):
        raise ValueError("Duplicate skip display names; inspect TRX")
    for m in matches:
        test=m.group(1)+"."+m.group(2)
        found=[d for d in declared if d["test"]==test]
        if len(found)!=1:raise ValueError(f"Cannot identify skip source: {test}: {found}")
        d=found[0]
        if d["gate"] not in GATES:raise ValueError("Unknown skip gate: "+d["gate"])
        category,owner_ids,blocker=GATES[d["gate"]]
        rows.append(dict(d,display=m.group(0).strip(),category=category,ownerIds=owner_ids,disposition="pending",blocker=blocker))
    observed={r["test"] for r in rows}
    passes=conditional_passes(sources)
    return dict(failed=failed,passed=passed,skipped=skipped,total=total,categories=dict(collections.Counter(r["category"] for r in rows)),tests=rows,
                # Executed, filtered out, or unreported: the log's skips alone cannot tell.
                gatedDeclared=len(declared),gatedNotSkipped=[d for d in declared if d["test"] not in observed],
                conditionalPasses=passes,
                unreviewedConditionalPasses=sorted({p["test"] for p in passes if not p["gated"] and not p["strictCiEnforced"] and not p["reason"]}))

def audit(checkout,log,head):
    checkout=pin.active_checkout(checkout)
    log=pin.contained(log,pin.EVIDENCE)
    def git(*a):return subprocess.check_output(["git","-C",str(checkout),*a],text=True,encoding="utf-8")
    if not re.fullmatch("[0-9a-f]{40}",head) or git("rev-parse",head+"^{commit}").strip()!=head:raise ValueError("Invalid source object")
    data=log.read_bytes()
    raw=data.decode("utf-16" if data.startswith((bytes([255,254]),bytes([254,255]))) else "utf-8-sig",errors="strict")
    # Read immutable Git objects, never the live checkout of another writer.
    paths=git("ls-tree","-r","--name-only",head,"tests/Muninn.Tests").splitlines()
    sources=[(Path(p),git("show",head+":"+p)) for p in paths if p.endswith(".cs") and not set(Path(p).parts)&{"obj","bin"}]
    return dict(sourceHead=head,logSha256=pin.sha(log),**classify(raw,sources))

def main():
    p=argparse.ArgumentParser();p.add_argument("--checkout",type=Path,required=True);p.add_argument("--log",type=Path,required=True)
    p.add_argument("--head",required=True);p.add_argument("--out",type=Path,required=True);a=p.parse_args()
    result=audit(a.checkout,a.log,a.head)
    out=pin.contained(a.out,pin.EVIDENCE,False)
    with out.open("x",encoding="utf8") as f:json.dump(result,f,indent=2)
    print(json.dumps({k:len(v) if k in ("gatedNotSkipped","conditionalPasses") else v for k,v in result.items() if k!="tests"}))
if __name__=="__main__":main()
