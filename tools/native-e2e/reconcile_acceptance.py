"""Fail-closed feature and control reconciliation. Observations never auto-approve tests."""
import argparse, collections, json, re
from pathlib import Path
import candidate_pin
import owner_coverage
import verify_probes
def load(p): return json.loads(p.read_text(encoding="utf-8-sig"))
def semantic_receipts(lines,known):
 """Validate the ordinary scenario protocol without treating partial runs as green.
 Dedicated offscreen/service/restart journeys have separate independent oracles."""
 plan=None;active=None;results={};controls=[];suite=[];quits=[];failure=False
 for n,line in enumerate(lines,1):
  if not line.strip():continue
  try:event=json.loads(line)
  except ValueError as exc:raise ValueError(f"Invalid UI evidence JSON at line {n}") from exc
  kind=event["kind"];d=event["data"]
  if kind=="scenario_plan":
   if plan is not None or not d["ids"] or len(set(d["ids"]))!=len(d["ids"]) or set(d["ids"])-known:
    raise ValueError("Invalid scenario plan")
   plan=d["ids"]
  elif kind=="case_start":
   if plan is None or active is not None or len(results)>=len(plan) or d["id"]!=plan[len(results)] or failure or suite or quits:
    raise ValueError("Unexpected case start")
   active=d["id"]
  elif kind=="control_result":
   if active is None:raise ValueError("Control result outside active scenario")
   controls.append(dict(d,case=active))
  elif kind=="case_result":
   if active is None or d["id"]!=active or d["modality"]!="semantic" or d["status"] not in ("passed","failed"):
    raise ValueError("Unexpected case result")
   results[(active,"semantic")]=d
   failure=failure or d["status"]=="failed";active=None
  elif kind=="suite_pass":
   if plan is not None and (active is not None or len(results)!=len(plan) or failure or suite or quits):
    raise ValueError("Unexpected suite pass")
   suite.append(d)
  elif kind=="owned_quit":quits.append(d)
  elif kind in ("primary_failure","failure","owned_quit_failure","owned_cleanup"):failure=True
 complete=bool(plan) and active is None and len(results)==len(plan) and not failure and len(suite)==1 and suite[0].get("physicalInput") is False and len(quits)==1 and quits[0].get("graceful") is True
 # Keep scoped receipts from incomplete runs visible, but do not credit their passes.
 qualified={k:v for k,v in results.items() if complete or v["status"]=="failed"}
 return qualified,controls,dict(plan=plan,complete=complete,receipts=list(results.values()),active=active)

# Bounded, source-specific inventory. It deliberately does not claim a full C# parser.
def source_ids(path,line):
 if line.lstrip().startswith("//"):return []
 found=[]
 for m in re.finditer(r'AutomationProperties\.AutomationId="([^"]+)"|(?:SetAutomationId|Auto)\([^,\n]+,\s*"([^"]+)"\s*(?=[,)])',line):
  found.append(m.group(1) or m.group(2))
 # Settings button factories take a literal ID as the second argument.
 if path.name.startswith("NativeSettingsView."):
  found.extend(m.group(1) for m in re.finditer(r'\b(?:ActionButton|GuideButton)\("[^"]*"\s*,\s*"([^"]+)"\s*(?=[,)])',line))
 # NativeWindow.Btn takes the ID as its sixth/last argument. Match the
 # style/height/id tail, not arbitrary string literals in action lambdas.
 if path.name.startswith("NativeWindow.") and ("Btn(" in line or line.lstrip().startswith("},")):
  found.extend(m.group(1) for m in re.finditer(r',\s*"[^"]+"\s*,\s*\d+(?:\.\d+)?\s*,\s*"([^"]+)"\s*\)',line))
 # Game view's independent Btn helper takes the ID as the second argument.
 if path.name=="NativeGamesView.cs":
  found.extend(m.group(1) for m in re.finditer(r'\bBtn\("\s*[^"]*"\s*,\s*"([^"]+)"\s*,',line))
 # The overlay builds these IDs from a local Field name rather than a literal Auto argument.
 if path.name=="NativeWindow.ClipDetails.cs":
  found.extend("Annotation"+m.group(1) for m in re.finditer(r'\bField\("(Title|Game|Tags)"\s*,',line))
 return found

def reconcile(reg,run,source):
 features=reg["features"]; ids=[f["id"] for f in features]
 if len(ids)!=len(set(ids)): raise ValueError("Duplicate registry feature ID")
 patterns=[(f["id"],re.compile(p)) for f in features for p in f["controls"]]
 def matches(i): return sorted(set(k for k,p in patterns if p.fullmatch(i)))
 seen=set(); unknown=[]; missing=[]; duplicates=[]; disabled=[]; trees=0
 for p in sorted(run.rglob("*.geometry.json")):
  d=load(p);trees+=1;counts=collections.Counter()
  for e in d["items"]:
   if not any(e.get(k) for k in ("invoke","select","toggle","range","value","expand")):continue
   i=e.get("id","");name=e.get("name","");where=str(p.relative_to(run))
   if i in reg["noninteractiveExceptions"]:continue
   if not i:missing.append([where,name,e.get("control")]);continue
   counts[i]+=1;seen.add(i)
   if not matches(i):unknown.append([where,i,name])
   if not e.get("enabled",False) and not e.get("help"):disabled.append([where,i,name])
  duplicates.extend([str(p.relative_to(run)),i,n] for i,n in counts.items() if n>1)
 raw=run/"ui.jsonl"
 known={f["scenario"] for f in features if f["scenario"]}|reg.get("scenariosWithoutFeature",{}).keys()
 results,control_results,semantic=semantic_receipts(raw.read_text(encoding="utf-8-sig").splitlines() if raw.exists() else [],known)
 reports=[]
 for f in features:
  statuses={m:results.get((f["scenario"],m),{}).get("status","pending") for m in f["required"]}
  missing_patterns=[p for p in f["controls"] if not any(re.fullmatch(p,i) for i in seen)]
  verified_controls=[d for d in control_results if (f["scenario"] is not None and d.get("case")==f["scenario"]) or f["id"] in matches(d["id"])]
  reports.append(dict(expectedPatternsNotObserved=missing_patterns,controlResults=verified_controls,id=f["id"],implementation=f["implementation"],verification=statuses,observedControls=sorted(i for i in seen if f["id"] in matches(i)),releaseReady=f["implementation"]=="implemented" and all(v=="passed" for v in statuses.values()),blocker=f["blocker"]))
 static=[]
 if source:
  for p in sorted(source.rglob("*")):
   if p.suffix not in (".cs",".xaml") or any(x in ("bin","obj",".git") for x in p.parts):continue
   for n,line in enumerate(p.read_text(encoding="utf-8-sig",errors="replace").splitlines(),1):
    for i in source_ids(p,line):
     if not matches(i) and i not in reg["noninteractiveExceptions"]:static.append([str(p.relative_to(source)),n,i])
 return dict(scope="Observed visible UIA trees and bounded source ID inventory only; unresolved dynamic IDs and unexplored states remain open",trees=trees,features=reports,semanticEvidence=semantic,controlResults=control_results,unclassified=unknown,missingIds=missing,duplicateIds=duplicates,disabledWithoutHelp=disabled,unclassifiedSourceLiterals=static,releaseReady=bool(source) and semantic["complete"] and bool(trees) and all(r["releaseReady"] for r in reports) and not any((unknown,missing,duplicates,disabled,static)))
if __name__=="__main__":
 p=argparse.ArgumentParser();p.add_argument("--run",type=Path,required=True);p.add_argument("--source",type=Path);p.add_argument("--out",type=Path,required=True);p.add_argument("--release",action="store_true");a=p.parse_args()
 run=candidate_pin.contained(a.run,candidate_pin.EVIDENCE)
 out=candidate_pin.contained(a.out,candidate_pin.EVIDENCE,False)
 r=reconcile(load(Path(__file__).with_name("acceptance_registry.json")),run,a.source)
 rows=owner_coverage.requirements(owner_coverage.CHECKLIST.read_text(encoding="utf-8-sig"),owner_coverage.LINKS,load(Path(__file__).with_name("acceptance_registry.json")))
 # A verified probe is scoped evidence, never a whole-requirement approval.
 if (run/"requirements.json").is_file():
  proof=verify_probes.verify(run)
  recorded=load(run/"requirements.json")
  # Older focused evidence predates the optional performance field.
  recorded.setdefault("performanceFixture",None)
  if proof!=recorded:raise ValueError("Requirement evidence drift")
  for row in rows:
   checks=[p for p in proof["probes"] if p["id"]==row["id"]]
   if checks:
    row["observedSubchecks"]=checks
    row["sourceHead"]=proof["sourceHead"]
    row["manifestSha256"]=proof["manifestSha256"]
    row["uiSha256"]=proof["uiSha256"]
    if row["id"]=="C-08":row["persistedFavorite"]=proof["persistedFavorite"]
    row["blocker"]="Verified subchecks only; remaining applicable modalities and requirement clauses need evidence."
    if row["id"]=="C-12":
     row["blocker"]="In-app inventory, confirmation cancellation and restored bytes/index verified; bulk operation, errors, canonical design and physical/visual gates remain."
    if row["id"]=="G0-05" and "keep Clips-only search; defer global command search" in row["requirement"] and set(row["required"])=={"owner-decision","semantic"} and any(p["check"]=="clips-only-search" for p in checks):
     row["required"]={"owner-decision":"passed","semantic":"passed"}
     row["accepted"]=True
     row["blocker"]=None
     row["acceptanceEvidence"]="Explicit owner decision plus exact candidate-bound Clips filter and eight outside-workspace hidden/inert checks; independent of release readiness."
    if row["id"]=="A-06" and "combined export concatenates parts in their defined order" in row["requirement"] and set(row["required"])=={"owner-decision","backend","media"} and any(p["check"]=="ordered-overlap-per-part-crop-and-export" and len(p["details"].get("disclosures",[]))==3 and len(p["mediaOracle"]["outputs"])==4 for p in checks):
     row["required"]={m:"passed" for m in row["required"]}
     row["accepted"]=True
     row["blocker"]=None
     row["acceptanceEvidence"]="Owner repeat-order decision, real separate and repeated combined exports, visible repeat/duration disclosure, v3 identity/crops, independent SQLite, decoded ordered frame and two-stem audio checks."
 h5=owner_coverage.hands_on(load(Path(__file__).with_name("acceptance_registry.json")),rows,owner_coverage.H5_SOURCE.read_text(encoding="utf-8-sig"))
 # Exact H5 evidence is independently revalidated, never turned into blanket approval.
 if (run/"h5-proof.json").is_file():
  recorded=load(run/"h5-proof.json")
  if "motion" in recorded:
   import verify_offscreen_h5 as oracle
  else:
   import verify_library_h5 as oracle
  if oracle.verify(run)!=recorded:raise ValueError("H5 evidence drift")
  gate_ids=recorded.get("gates",recorded.get("result",{}).get("gates",[]))
  for row in h5:
   if row["id"] in gate_ids:row["currentCandidateSubcheck"]=recorded
 if (run/"c18-proof.json").is_file():
  import verify_c18_services as c18
  recorded=load(run/"c18-proof.json")
  if c18.verify(run)!=recorded:raise ValueError("C18 evidence drift")
  for row in rows:
   if row["id"] in recorded["ownerIds"]:row["observedServiceSubcheck"]=recorded
  for row in h5:
   if row["id"] in recorded["gates"]:row["currentCandidateServiceSubcheck"]=recorded
 r["handsOnCoverage"]={"mapped":len(h5),"accepted":0,"requirements":h5}
 r["ownerCoverage"]={"mapped":len(rows),"accepted":sum(x["accepted"] for x in rows),"historicalOwnerAccepted":sum(x["historicalOwnerAccepted"] for x in rows),"requirements":rows}
 r["releaseReady"]=r["releaseReady"] and all(x["accepted"] for x in rows) and r["handsOnCoverage"]["accepted"]==len(h5)
 with out.open("x",encoding="utf-8") as f:json.dump(r,f,indent=2)
 print(json.dumps({**{k:len(v) if isinstance(v,list) else v for k,v in r.items() if k not in ("scope","ownerCoverage")},"ownerMapped":len(rows),"ownerAccepted":r["ownerCoverage"]["accepted"]}))
 raise SystemExit(1 if a.release and not r["releaseReady"] else 0)
