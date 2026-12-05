"""Additional admission for Wave 8 journeys; no auto-selection or packaging."""
import re, subprocess
from pathlib import Path
import candidate_pin as pin

BASELINE="64c408ae10a59172a536d8a59455b5c2707b616b"
CANONICAL_CHECKPOINT="45b92be7129c8d78bef002cd411a1a3638e5bd7e"
LIBRARY_CASES=frozenset(("gallery.badge-cohorts","gallery.metadata-restart"))

def verify_review(head, info, package, build_log):
    if info.get("sourceKind") not in (None,"clean-integrated") or "sourcePinSha256" in info:
        raise ValueError("Dirty or overlay application pin cannot qualify")
    if not head or not re.fullmatch("[0-9a-f]{40}",head) or head!=info["head"] or head==BASELINE:
        raise ValueError("Explicit future integrated application HEAD required")
    shared=pin.active_checkout(pin.ROOT/"2. Development")
    def git(*args):
        return subprocess.check_output(["git","-C",str(shared),*args],text=True).strip()
    if git("branch","--show-current")!="dev" or git("rev-parse","HEAD")!=head or git("status","--porcelain"):
        raise ValueError("Shared integrated checkout not exact and clean")
    if subprocess.run(["git","-C",str(shared),"merge-base","--is-ancestor",CANONICAL_CHECKPOINT,head],capture_output=True).returncode:
        raise ValueError("Candidate is not descended from reviewed baseline")
    if not build_log: raise ValueError("Exact clean integrated strict build log required")
    log=pin.contained(Path(build_log),pin.EVIDENCE)
    if any(part.lower() in ("arch-r1","arch-r2") for part in (*log.parts,*package.parts)):
        raise ValueError("Dirty architecture overlay is not an application pin")
    import json
    manifest=json.loads((package/"manifest.json").read_text(encoding="utf-8-sig"))
    if manifest.get("buildLogSha256")!=pin.sha(log):raise ValueError("Strict build log hash differs from manifest")
    data=log.read_bytes()
    raw=data.decode("utf-16" if data.startswith((bytes([255,254]),bytes([254,255]))) else "utf-8-sig",errors="strict")
    summaries=re.findall(r"Failed:\s*(\d+),\s*Passed:\s*(\d+),\s*Skipped:\s*(\d+),\s*Total:\s*(\d+)",raw)
    if len(summaries)!=1:raise ValueError("One strict product regression summary required")
    failed,passed,skipped,total=map(int,summaries[0])
    if failed or passed<2188 or skipped!=56 or total!=passed+skipped:raise ValueError("Strict regression gate not satisfied; review changed skip/test inventory explicitly")
    return dict(head=head,buildLog=str(log),buildLogSha256=pin.sha(log),passed=passed,skipped=skipped,scope="explicit owner-reviewed exact clean integrated pin; not release approval")
