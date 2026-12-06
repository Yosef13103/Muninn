"""Additional admission for Wave 8 journeys; no auto-selection or packaging."""
import re, subprocess, hashlib, json
from pathlib import Path
import candidate_pin as pin
import audit_skips

BASELINE="64c408ae10a59172a536d8a59455b5c2707b616b"
CANONICAL_CHECKPOINT="45b92be7129c8d78bef002cd411a1a3638e5bd7e"
LIBRARY_CASES=frozenset(("gallery.badge-cohorts","gallery.metadata-restart"))

# Reviewed d89f1c9 full applicable run (3340/0/65); registry-writing startup
# excluded. Pin the identities and opt-in reasons, not just the count.
# Evidence: x-fleet-integration-20261206/integrated-full-skip-audit.json.
MIN_APPLICABLE_PASSES=3340
REVIEWED_SKIP_COUNT=65
REVIEWED_SKIP_INVENTORY_SHA="520341BD5DC46CEF7D21E21ABFF4958BCD43D3F5BB3DAA42D98E0D7403F6AC43"

def inventory_sha(rows):
    identities=sorted([r["test"],r["gate"]] for r in rows)
    return hashlib.sha256(json.dumps(identities,separators=(",",":"),ensure_ascii=True).encode("ascii")).hexdigest().upper()

def require_regression(audit):
    if (audit["failed"] or audit["passed"]<MIN_APPLICABLE_PASSES
        or audit["skipped"]!=REVIEWED_SKIP_COUNT
        or audit["total"]!=audit["passed"]+audit["skipped"]
        or audit["gatedDeclared"]!=REVIEWED_SKIP_COUNT
        or audit["gatedNotSkipped"] or audit["unreviewedConditionalPasses"]
        or len(audit["tests"])!=REVIEWED_SKIP_COUNT
        or inventory_sha(audit["tests"])!=REVIEWED_SKIP_INVENTORY_SHA):
        raise ValueError("Strict regression inventory not satisfied; review changed tests and prerequisites explicitly")
    return dict(passed=audit["passed"],skipped=audit["skipped"],
                skipInventorySha256=REVIEWED_SKIP_INVENTORY_SHA,
                conditionalObservations=len(audit["conditionalPasses"]))

def verify_regression_log(head, log, expected_sha):
    log=pin.contained(Path(log),pin.EVIDENCE)
    if pin.sha(log)!=expected_sha:
        raise ValueError("Strict regression log hash differs")
    data=log.read_bytes()
    raw=data.decode("utf-16" if data.startswith((bytes([255,254]),bytes([254,255]))) else "utf-8-sig",errors="strict")
    if not re.search(r"^Build succeeded\.\s*$",raw,re.M) or not re.search(r"^\s*0 Error\(s\)\s*$",raw,re.M):
        raise ValueError("Strict build success missing")
    audited=audit_skips.audit(pin.ROOT/"2. Development",log,head)
    if audited["logSha256"]!=expected_sha:
        raise ValueError("Strict regression log drift during audit")
    return require_regression(audited)

def verify_receipt(receipt):
    # Post-exit verification reads immutable source objects; the branch may
    # have advanced. Pre-launch still requires exact clean canonical dev.
    results=verify_regression_log(receipt["head"],receipt["buildLog"],receipt["buildLogSha256"])
    if any(receipt.get(key)!=value for key,value in results.items()):
        raise ValueError("Reviewed regression receipt differs from exact log/source")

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
    results=verify_regression_log(head,log,manifest["buildLogSha256"])
    return dict(head=head,buildLog=str(log),buildLogSha256=manifest["buildLogSha256"],
                **results,scope="explicit owner-reviewed exact clean integrated pin; not release approval")
