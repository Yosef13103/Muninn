"""Aggregate matched native-only runs; no cross-frontend claim."""
import argparse,json,statistics as st,re,math
from datetime import datetime
from pathlib import Path
import candidate_pin as pin
import verify_probes
def load(p):return json.loads(p.read_text(encoding="utf-8-sig"))
def events(p):return [json.loads(x) for x in p.read_text(encoding="utf-8-sig").splitlines()]
def stamp(x):return datetime.fromisoformat(x.replace("Z","+00:00"))
def quiet_evidence(ev, samples, owned):
    """Protocol 2: reviewed immutable roster, sampled from preflight through quit.
    A legacy phase-only receipt cannot qualify a new benchmark."""
    if any(e["kind"] in ("benchmark_contamination","resource_trace_error") for e in ev):
        return False, []
    phases=[(i,e["data"]) for i,e in enumerate(ev) if e["kind"]=="benchmark_quiet_check"]
    checks=[(i,e["data"]) for i,e in enumerate(ev) if e["kind"]=="benchmark_quiet_sample"]
    if not phases or not checks or not samples:
        return False, []
    try:
        first=checks[0][1]
        roster=first["infrastructure"]
        if len({x["pid"] for x in roster})!=len(roster) or any(x["cpuTicks"]<0 or x["startTicks"]<=0 for x in roster):
            return False, []
        if any(d["protocol"]!=2 or d["sequence"]!=n or d["infrastructure"]!=roster
               for n,(_,d) in enumerate(checks,1)):
            return False, []
        times=[d["elapsedMs"] for _,d in checks]
        if times[0]<0 or any(not 0<=b-a<=2000 for a,b in zip(times,times[1:])):
            return False, []
        ordered=["before-fixture","before-launch","after-workload","after-shutdown"]
        if [d["phase"] for _,d in phases if d["phase"]!="resource-sample"]!=ordered:
            return False, []
        phase_indices={d["phase"]:i for i,d in phases if d["phase"]!="resource-sample"}
        if sum(d["phase"]=="resource-sample" for _,d in phases)<len(samples):
            return False, []
        if any(not phase_indices["before-launch"]<i<phase_indices["after-shutdown"]
               for i,d in phases if d["phase"]=="resource-sample"):
            return False, []
        manifest_sha=phases[0][1]["manifestSha256"]
        if any(d["protocol"]!=2 or d["workers"]!=0 or d["cooperative"] is not True or
               d["infrastructure"]!=len(roster) or d["manifestSha256"]!=manifest_sha
               for _,d in phases):
            return False, []
        # Phase checks must each follow a fresh census; no detached end marker.
        j=0; previous_phase_sample=0
        for i,d in phases:
            while j+1<len(checks) and checks[j+1][0]<i:j+=1
            if d["sequence"]<=previous_phase_sample or checks[j][0]>=i or d["sequence"]!=checks[j][1]["sequence"] or d["elapsedMs"]!=checks[j][1]["elapsedMs"]:
                return False, []
            previous_phase_sample=d["sequence"]
        if phases[0][1]["elapsedMs"]-first["elapsedMs"]<2000 or checks[-1][0]>=phase_indices["after-shutdown"]:
            return False, []
        # Actual resource timestamps must lie in the monitored lifetime; the
        # shutdown receipt must precede final quiet check, never be inferred.
        shut=[i for i,e in enumerate(ev) if e["kind"]=="shutdown_latency"]
        start=[i for i,e in enumerate(ev) if e["kind"]=="startup_window"]
        if len(shut)!=1 or len(start)!=1 or not (phase_indices["before-launch"]<start[0]<phase_indices["after-workload"]<shut[0]<checks[-1][0]<phase_indices["after-shutdown"]):
            return False, []
        a,b=stamp(ev[checks[0][0]]["utc"]),stamp(ev[checks[-1][0]]["utc"])
        if any(not a<=stamp(s["utc"])<=b for s in samples):
            return False, []
        manifest=owned/"quiet-infrastructure.json"
        if roster:
            if not manifest.is_file() or pin.sha(manifest)!=manifest_sha:
                return False, []
            m={k.lower():v for k,v in load(manifest).items()}
            if m["schema"]!=1 or any(not isinstance(m[k],str) or not m[k].strip() for k in ("mainreview","qareview")):
                return False, []
            identities=[{k.lower():v for k,v in x.items()} for x in m["processes"]]
            approved=sorted((x["pid"],x["startticks"],x["role"]) for x in identities)
            actual=sorted((x["pid"],x["startTicks"],x["role"]) for x in roster)
            roles={"codex-app-server","codex-exec-server","codex-artifact-host","desk-gateway","desk-backend","repowise-dashboard","local-lighting-service"}
            if approved!=actual or any(x["role"] not in roles or not re.fullmatch("[A-Fa-f0-9]{64}",x["commandsha256"]) for x in identities):
                return False, []
        elif manifest_sha is not None or manifest.exists():
            return False, []
        return True, sorted(x["role"] for x in roster)
    except (KeyError,TypeError,ValueError,OSError):
        return False, []

def validate_resource_samples(samples, identities):
    """Reject corrupt or mixed-lifetime samples before computing resource deltas.
    Historical traces without a peer can remain diagnostic, never quiet-qualified.
    """
    if not samples:
        raise ValueError("Empty resource trace")
    def number(value):
        return type(value) in (int, float) and math.isfinite(value) and value >= 0
    first = samples[0]
    identity = tuple(first[k] for k in ("pid", "startedUtc", "logicalProcessors"))
    pid, started, logical = identity
    if type(pid) is not int or pid <= 0 or type(logical) is not int or logical <= 0:
        raise ValueError("Invalid resource identity")
    epoch = datetime.fromisoformat("0001-01-01T00:00:00+00:00")
    start = stamp(started)
    if start.tzinfo is None:
        raise ValueError("Resource start time must be timezone-aware")
    delta = start - epoch
    ticks = (delta.days * 86400 + delta.seconds) * 10000000 + delta.microseconds * 10
    # Python datetime truncates .NET\'s seventh fractional digit; retain it.
    fraction = re.search(r"\.(\d+)(?:Z|[+-]\d\d:\d\d)$", started)
    if fraction:
        digits = fraction.group(1)
        if len(digits) > 7:
            raise ValueError("Invalid resource start precision")
        if len(digits) == 7:
            ticks += int(digits[-1])
    if identities:
        if len(identities) != 1 or identities[0]["Pid"] != pid or identities[0]["StartTicks"] != ticks:
            raise ValueError("Wrong resource process lifetime")
    previous = None
    gaps = []
    for row in samples:
        if tuple(row[k] for k in ("pid", "startedUtc", "logicalProcessors")) != identity:
            raise ValueError("Resource identity drift")
        elapsed, cpu = row["elapsedSeconds"], row["cpuSeconds"]
        utc = stamp(row["utc"])
        if not number(elapsed) or not number(cpu) or utc < start:
            raise ValueError("Invalid resource time or CPU counter")
        for key in ("privateBytes", "workingSetBytes", "handles", "threads"):
            if type(row[key]) is not int or row[key] < 0:
                raise ValueError("Invalid resource counter: " + key)
        interval = row["intervalSeconds"]
        if previous is None:
            if interval is not None:
                raise ValueError("Unexpected first resource interval")
        else:
            gap = elapsed - previous["elapsedSeconds"]
            if gap <= 0 or cpu < previous["cpuSeconds"] or utc <= stamp(previous["utc"]):
                raise ValueError("Reversed or duplicate resource sample")
            if not number(interval) or not math.isclose(interval, gap, rel_tol=1e-9, abs_tol=1e-9):
                raise ValueError("Resource interval mismatch")
            gaps.append(gap)
        previous = row
    return dict(peerVerified=bool(identities), sampleCount=len(samples),
                spanSeconds=samples[-1]["elapsedSeconds"]-first["elapsedSeconds"],
                maxIntervalSeconds=max(gaps) if gaps else None)

def fixture_signature(entries):
    """Match all input media, including the actual editor source."""
    signature = []
    for entry in entries:
        path, sha, size = entry["path"], entry["sha256"], entry["bytes"]
        if not isinstance(path, str) or not path or not re.fullmatch("[A-Fa-f0-9]{64}", sha) or type(size) is not int or size <= 0:
            raise ValueError("Invalid seed manifest entry")
        signature.append((path, sha.upper(), size))
    if not signature or len({p.casefold() for p, _, _ in signature}) != len(signature):
        raise ValueError("Empty or duplicate seed manifest")
    return sorted(signature)

def summarize(run):
    r=pin.contained(run,pin.EVIDENCE)
    proof=load(r/"requirements.json"); manifest=load(r/"runner.json")
    if proof["uiSha256"]!=pin.sha(r/"ui.jsonl"):raise ValueError("UI log changed")
    if verify_probes.verify(r)!=proof:raise ValueError("Requirement evidence drift")
    fixture=proof["performanceFixture"]
    _,package,_=pin.load(r/"candidate.json")
    seed_signature=fixture_signature(load(package/"manifest.json")["fixtures"])
    if not fixture or fixture["indexed"]!=136 or not proof["settingsUnchanged"]:raise ValueError("Invalid benchmark fixture")
    ev=events(r/"ui.jsonl"); samples=events(r/"owned/resources.jsonl")
    if not samples or any(e["kind"]=="resource_trace_error" for e in ev):raise ValueError("Incomplete resource trace")
    identities=[e["data"] for e in ev if e["kind"]=="owned_identity"]
    coverage=validate_resource_samples(samples,identities)
    def metrics(s):
        m=dict(samples=len(s))
        if not s:return m
        for key in ("privateBytes","workingSetBytes","handles","threads","gdiObjects","userObjects"):
            values=[x[key] for x in s if x.get(key) is not None and (key not in ("gdiObjects","userObjects") or x[key]>0)]
            if values:m[key+"Median"]=st.median(values);m[key+"Peak"]=max(values)
        for key in ("dedicatedBytes","sharedBytes"):
            values=[x["gpu"][key] for x in s if x.get("gpu",{}).get(key) is not None]
            if values:m["gpu"+key[0].upper()+key[1:]+"Median"]=st.median(values);m["gpu"+key[0].upper()+key[1:]+"Peak"]=max(values)
        engines={}
        for row in s:
            for name,value in (row.get("gpu",{}).get("engines") or {}).items():
                key=re.sub(r"^pid_\d+_","",name)
                engines.setdefault(key,[]).append(value)
        if engines:m["gpuEngines"]={k:dict(samples=len(v),median=st.median(v),peak=max(v)) for k,v in engines.items()}
        m["gpuSamples"]=sum(bool(x.get("gpu",{}).get("available")) for x in s)
        if len(s)>1:
            dt=s[-1]["elapsedSeconds"]-s[0]["elapsedSeconds"]
            if dt>0:m["machineCpuPercent"]=100*(s[-1]["cpuSeconds"]-s[0]["cpuSeconds"])/dt/s[0]["logicalProcessors"]
        return m
    phases={};start={}
    for e in ev:
        d=e["data"];k=e["kind"]
        if k=="performance_phase_start":start[d["name"]]=stamp(e["utc"])
        if k=="performance_phase_end":
            a=start.pop(d["name"]);b=stamp(e["utc"])
            s=[x for x in samples if a<=stamp(x["utc"])<=b]
            m=dict(elapsedMs=d["elapsedMs"],**metrics(s))
            if d["name"].startswith("idle") and s:
                tail=[x for x in s if x["elapsedSeconds"]>=s[-1]["elapsedSeconds"]-10]
                m["last10s"]=metrics(tail)
            phases[d["name"]]=m
    if start:raise ValueError("Incomplete phases")
    def one(kind):
        x=[e["data"]["elapsedMs"] for e in ev if e["kind"]==kind]
        if len(x)!=1:raise ValueError(kind)
        return x[0]
    lat={}
    for e in ev:
        if e["kind"]=="performance_latency":
            d=e["data"];lat.setdefault(d["workload"],[]).append(d["ms"])
    window=[e for e in ev if e["kind"]=="startup_window"]
    usable=[e for e in ev if e["kind"]=="performance_usable"]
    usable_ms=None
    if usable:
        if len(usable)!=1 or len(window)!=1:raise ValueError("Ambiguous usable readiness")
        usable_ms=one("startup_window")+(stamp(usable[0]["utc"])-stamp(window[0]["utc"])).total_seconds()*1000
    cycles=[e["data"] for e in ev if e["kind"]=="retention_cycle"]
    if cycles and [x["iteration"] for x in cycles]!=list(range(1,13)):raise ValueError("Incomplete repeated workload")
    scroll=[e["data"] for e in ev if e["kind"]=="performance_scroll_unsettled"]
    qualified,roles=quiet_evidence(ev,samples,r/"owned")
    qualified=qualified and coverage["peerVerified"] and coverage["sampleCount"]>=2
    if not qualified:roles=[]
    return dict(seedSignature=seed_signature,resourceCoverage=coverage,quietHostQualified=qualified,quietHostMethod="protocol-2-sampled" if qualified else "unqualified",infrastructureRoles=roles,usableMs=usable_ms,cycles=cycles,unsettledScroll=scroll,run=r.name,head=proof["sourceHead"],manifest=proof["manifestSha256"],runner=manifest["dllSha256"],fixture=fixture,sourceFiles=manifest["sourceFiles"],startupMs=one("startup_window"),shutdownMs=one("shutdown_latency"),phases=phases,latencies=lat,resourceSha256=pin.sha(r/"owned/resources.jsonl"))
def main():
    p=argparse.ArgumentParser();p.add_argument("--run",type=Path,action="append",required=True);p.add_argument("--out",type=Path,required=True);p.add_argument("--require-quiet",action="store_true");a=p.parse_args()
    rows=[summarize(r) for r in a.run]
    if a.require_quiet and not all(r["quietHostQualified"] for r in rows):raise ValueError("Missing coordinated quiet-host checks")
    if len({(r["runner"],json.dumps(r["fixture"],sort_keys=True),json.dumps(r["seedSignature"]),json.dumps(r["sourceFiles"],sort_keys=True)) for r in rows})!=1:raise ValueError("Unmatched runner or fixture")
    if a.require_quiet and len({tuple(r["infrastructureRoles"]) for r in rows})!=1:raise ValueError("Unmatched quiet infrastructure roles")
    if len({tuple(r["phases"]) for r in rows})!=1:raise ValueError("Unmatched phase sequences")
    groups={}
    for r in rows:groups.setdefault(r["head"],[]).append(r)
    summary={}
    for h,g in groups.items():
        result=dict(runs=len(g),startupMs=st.median(r["startupMs"] for r in g),shutdownMs=st.median(r["shutdownMs"] for r in g))
        if all(r["usableMs"] is not None for r in g):result["usableMs"]=st.median(r["usableMs"] for r in g)
        for phase in g[0]["phases"]:
            keys=set.intersection(*(set(r["phases"][phase]) for r in g))
            result[phase]={k:st.median(r["phases"][phase][k] for r in g) for k in sorted(keys) if isinstance(g[0]["phases"][phase][k],(int,float))}
            if all("last10s" in r["phases"][phase] for r in g):
                tails=[r["phases"][phase]["last10s"] for r in g];result[phase]["last10s"]={k:st.median(t[k] for t in tails) for k in sorted(set.intersection(*(set(t) for t in tails))) if isinstance(tails[0][k],(int,float))}
        result["latencyMedianMs"]={k:st.median(v for r in g for v in r["latencies"][k]) for k in set.intersection(*(set(r["latencies"]) for r in g))}
        result["unsettledScroll"]=sum(len(r["unsettledScroll"]) for r in g)
        summary[h]=result
    out=pin.contained(a.out,pin.EVIDENCE,False)
    with out.open("x",encoding="utf8") as f:json.dump(dict(scope="Native versus native only; sampled cooperative quiet checks, not proof against between-sample processes; UIA readback, not rendered frames; per-owned-PID GPU counters when available, no physical hover, cold-cache, presentation cadence or cross-frontend claim",quietHostQualified=all(r["quietHostQualified"] for r in rows),runs=rows,summary=summary),f,indent=2)
    print(json.dumps(summary))
if __name__=="__main__":main()
