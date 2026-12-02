"""Offline phase coverage audit of 553955e JSONL; never qualifies a run."""
import argparse
import json
import math
from collections import defaultdict
from pathlib import Path

CONFIG = dict(cycles=3, liveSeconds=30, recoverySeconds=10, encoder="hevc_nvenc",
              backend="GameWindowGraphics", width=320, height=240, fps=30,
              videoKbps=2000, bufferSeconds=8, audio=False, cursor=False)

def audit(rows):
    issues, missing = [], []
    groups, events = defaultdict(list), defaultdict(list)
    if not rows or rows[0].get("kind") != "configuration":
        issues.append("missing initial configuration")
    elif any(rows[0].get(k) != v for k,v in CONFIG.items()):
        issues.append("configuration mismatch")
    identity, elapsed = None, -1
    for i, row in enumerate(rows):
        kind = row.get("kind")
        if kind == "configuration":
            if i: issues.append("duplicate configuration")
            continue
        if "elapsedSeconds" in row:
            t = row["elapsedSeconds"]
            if not isinstance(t, (int,float)) or not math.isfinite(t) or t < elapsed:
                issues.append("invalid or reversed elapsed time")
            else: elapsed = t
        if kind == "sample":
            ident = (row.get("pid"), row.get("startedUtc"), row.get("logicalProcessors"))
            if None in ident or (identity is not None and identity != ident):
                issues.append("sample identity drift")
            identity = ident
            groups[(row.get("phase"),row.get("cycle"))].append((i,row))
        else:
            events[(kind,row.get("cycle"))].append(i)
    if any(len(v)>1 for v in events.values()):
        issues.append("duplicate event")
    coverage, completed = {}, []
    def phase(name, cycle, seconds, running):
        data = [(i,r) for i,r in groups.get((name,cycle),[]) if r.get("tick") != 0]
        prev, valid = 0, True
        for _,r in data:
            tick = r.get("tick")
            if type(tick) is not int or not prev < tick <= seconds or r.get("missed") != tick-prev-1:
                issues.append(f"{name}:{cycle} invalid tick/gap")
                valid=False
                break
            prev=tick
            if r.get("stats",{}).get("Running") != running:
                issues.append(f"{name}:{cycle} unexpected running state")
                valid=False
        enough=valid and len(data)>=math.ceil(seconds*.8) and prev==seconds
        if not enough: missing.append(f"{name}:{cycle} incomplete coverage")
        coverage[f"{name}:{cycle}"]=dict(samples=len(data),expected=seconds,finalTick=prev,
            coverageComplete=enough,
            gpuAvailable=sum(r.get("gpu",{}).get("available") is True for _,r in data),
            ringAvailable=sum(r.get("ring") is not None for _,r in data))
        return enough,[i for i,_ in data]
    def event(kind,cycle=None):
        data=events.get((kind,cycle),[])
        if not data: missing.append(f"{kind}:{cycle} missing")
        return data
    def special(name,cycle):
        data=[i for i,r in groups.get((name,cycle),[]) if r.get("tick")==0]
        if len(data)!=1: missing.append(f"{name}:{cycle} missing single tick-zero sample")
        return data
    _,host=phase("host-before-window",0,5,0)
    _,window=phase("window-only",0,5,0)
    order=special("host-before-window",0)+host+window
    for cycle in range(1,4):
        start=event("start",cycle)
        cap,ci=phase("capture",cycle,30,1)
        diag=event("capture-diagnostics",cycle)
        order+=start+ci+diag
        if cycle==3:
            order+=special("before-save",cycle)+event("save",cycle)+special("after-save",cycle)
        stop=event("stop",cycle)
        stopped=special("stopped",cycle)
        rec,ri=phase("after-stop",cycle,10,0)
        order+=stop+stopped+ri
        if cap and rec and start and diag and stop and stopped: completed.append(cycle)
    _,close=phase("after-window-close",0,5,0)
    order+=close+event("saved-presentation-pacing")+event("complete")
    if order!=sorted(set(order)): issues.append("duplicate or out-of-order required records")
    if len(set(order))!=len(rows)-1:
        issues.append("unaccounted records (including possible abort markers)")
    return dict(scope="offline structural coverage only; not quiet, media, or performance acceptance",
        structuralComplete=not issues and not missing, qualification=False,
        observedCompletedCycles=completed,coverage=coverage,issues=issues,missing=missing)

def load(path):
    try:
        rows=[json.loads(line,parse_constant=lambda x: (_ for _ in ()).throw(ValueError(x)))
              for line in Path(path).read_text(encoding="utf-8-sig").splitlines()]
        if not all(isinstance(r,dict) for r in rows): raise ValueError("non-object JSONL row")
        return audit(rows)
    except (ValueError,TypeError,KeyError,AttributeError) as exc:
        return dict(structuralComplete=False,qualification=False,issues=[str(exc)])

if __name__=="__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("trace")
    result=load(parser.parse_args().trace)
    print(json.dumps(result,indent=2,allow_nan=False))
    raise SystemExit(0 if result["structuralComplete"] else 2)
